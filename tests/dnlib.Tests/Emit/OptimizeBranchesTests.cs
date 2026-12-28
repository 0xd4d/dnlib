// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using dnlib.DotNet.Emit;
using Xunit;

namespace dnlib.Tests.Emit {
	/// <summary>
	/// <see cref="MethodUtils.OptimizeBranches"/> uses the short form of every branch whose target is near enough. A
	/// branch can only fit after other branches between it and its target were shortened. The short branches must
	/// be the same as with the old algorithm, which shortened all the branches that fit in a pass over all the
	/// instructions until a pass didn't shorten any.
	/// </summary>
	public class OptimizeBranchesTests {
		static readonly OpCode[] longBranches = [
			OpCodes.Beq, OpCodes.Bge, OpCodes.Bge_Un, OpCodes.Bgt, OpCodes.Bgt_Un, OpCodes.Ble, OpCodes.Ble_Un,
			OpCodes.Blt, OpCodes.Blt_Un, OpCodes.Bne_Un, OpCodes.Br, OpCodes.Brfalse, OpCodes.Brtrue, OpCodes.Leave,
		];

		// The old algorithm
		static void OptimizeBranchesOnePassAtATime(IList<Instruction> instructions) {
			while (true) {
				instructions.UpdateInstructionOffsets();
				bool modified = false;
				foreach (var instr in instructions) {
					int index = Array.IndexOf(longBranches, instr.OpCode);
					if (index < 0 || instr.Operand is not Instruction target)
						continue;
					var shortOpCode = ShortBranch(longBranches[index]);
					int afterShortInstr = target.Offset >= instr.Offset ? (int)instr.Offset + instr.GetSize() : (int)instr.Offset + shortOpCode.Size + 1;
					int displ = (int)target.Offset - afterShortInstr;
					if (displ is >= sbyte.MinValue and <= sbyte.MaxValue) {
						instr.OpCode = shortOpCode;
						modified = true;
					}
				}
				if (!modified)
					return;
			}
		}

		static readonly OpCode[] shortBranches = [
			OpCodes.Beq_S, OpCodes.Bge_S, OpCodes.Bge_Un_S, OpCodes.Bgt_S, OpCodes.Bgt_Un_S, OpCodes.Ble_S, OpCodes.Ble_Un_S,
			OpCodes.Blt_S, OpCodes.Blt_Un_S, OpCodes.Bne_Un_S, OpCodes.Br_S, OpCodes.Brfalse_S, OpCodes.Brtrue_S, OpCodes.Leave_S,
		];

		static OpCode ShortBranch(OpCode opCode) => shortBranches[Array.IndexOf(longBranches, opCode)];

		static string Describe(IList<Instruction> instructions) =>
			string.Join(" ", instructions.Select(a => $"{a.Offset}:{a.OpCode.Name}"));

		// Creates the same instructions twice, optimizes them with both algorithms and compares the result. A small method
		// still uses the old algorithm, so it's also tested with more instructions at the end, which no branch spans.
		static void AssertSameAsOldAlgorithm(Func<List<Instruction>> create) {
			foreach (int extraCount in new[] { 0, 200 }) {
				var expected = create();
				var actual = create();
				for (int i = 0; i < extraCount; i++) {
					expected.Add(new Instruction(OpCodes.Nop));
					actual.Add(new Instruction(OpCodes.Nop));
				}
				OptimizeBranchesOnePassAtATime(expected);
				Assert.Same(actual, actual.OptimizeBranches());
				Assert.Equal(Describe(expected), Describe(actual));
			}
		}

		// Branch i jumps over 123 bytes and branch i + 1, so it only fits after branch i + 1 is shortened
		static List<Instruction> ForwardChain(int count) {
			var list = new List<Instruction>();
			var branches = new List<Instruction>();
			var targets = new List<Instruction>();
			for (int i = 0; i < count; i++) {
				var branch = new Instruction(OpCodes.Br, null);
				list.Add(branch);
				branches.Add(branch);
				var pad = new Instruction(OpCodes.Nop);
				targets.Add(pad);
				list.Add(pad);
				for (int j = 1; j < 123; j++)
					list.Add(new Instruction(OpCodes.Nop));
			}
			var ret = new Instruction(OpCodes.Ret);
			list.Add(ret);
			for (int i = 0; i < count; i++)
				branches[i].Operand = i + 1 < count ? targets[i + 1] : ret;
			return list;
		}

		// The same backwards: branch i jumps back over 123 bytes and branch i - 1
		static List<Instruction> BackwardChain(int count) {
			var list = new List<Instruction> { new(OpCodes.Nop) };
			var branches = new List<Instruction>();
			var targets = new List<Instruction> { list[0] };
			for (int i = 0; i < count; i++) {
				for (int j = 0; j < 122; j++)
					list.Add(new Instruction(OpCodes.Nop));
				var pad = new Instruction(OpCodes.Nop);
				list.Add(pad);
				var branch = new Instruction(OpCodes.Brtrue, null);
				list.Add(branch);
				branches.Add(branch);
				targets.Add(pad);
			}
			for (int i = 0; i < count; i++)
				branches[i].Operand = targets[i];
			list.Add(new Instruction(OpCodes.Ret));
			return list;
		}

		[Fact]
		public void ChainOfForwardBranches() {
			AssertSameAsOldAlgorithm(() => ForwardChain(200));
			var list = ForwardChain(200);
			list.OptimizeBranches();
			Assert.All(list.Where(a => a.OpCode.FlowControl == FlowControl.Branch), a => Assert.Equal(Code.Br_S, a.OpCode.Code));
		}

		[Fact]
		public void ChainOfBackwardBranches() {
			AssertSameAsOldAlgorithm(() => BackwardChain(200));
			var list = BackwardChain(200);
			list.OptimizeBranches();
			Assert.All(list.Where(a => a.OpCode.FlowControl == FlowControl.Cond_Branch), a => Assert.Equal(Code.Brtrue_S, a.OpCode.Code));
		}

		// The old algorithm took seconds for these chains, one pass for each branch
		[Fact]
		public void LongChainsAreFast() {
			var forward = ForwardChain(4000);
			var backward = BackwardChain(4000);
			var sw = Stopwatch.StartNew();
			forward.OptimizeBranches();
			backward.OptimizeBranches();
			sw.Stop();
			// Not on Mono: its GC stops all threads most of the time when the whole test suite runs
			if (!Reading.ClrReaderComparison.IsMono)
				Assert.True(sw.ElapsedMilliseconds < 2000, $"{sw.ElapsedMilliseconds} ms");
			Assert.Equal(4000, forward.Count(a => a.OpCode.Code == Code.Br_S));
			Assert.Equal(4000, backward.Count(a => a.OpCode.Code == Code.Brtrue_S));
		}

		// Branches that span each other, a forward branch that only fits after a backward branch is shortened and
		// the other way around, branches to themselves and to the next instruction
		[Theory]
		[InlineData(0)]
		[InlineData(1)]
		[InlineData(2)]
		[InlineData(3)]
		public void SmallLayouts(int layout) {
			AssertSameAsOldAlgorithm(() => {
				var list = new List<Instruction>();
				Instruction Nops(int count) {
					var first = new Instruction(OpCodes.Nop);
					list.Add(first);
					for (int i = 1; i < count; i++)
						list.Add(new Instruction(OpCodes.Nop));
					return first;
				}
				switch (layout) {
				case 0: {
					// Nested: each outer branch spans all the inner ones
					var branches = new List<Instruction>();
					for (int i = 0; i < 20; i++) {
						var branch = new Instruction(OpCodes.Br, null);
						list.Add(branch);
						branches.Add(branch);
					}
					Nops(60);
					for (int i = branches.Count - 1; i >= 0; i--) {
						branches[i].Operand = Nops(1);
					}
					break;
				}
				case 1: {
					// Zig-zag: F1 spans B1, which spans F2, which spans B2...
					var start = Nops(1);
					var forward = new Instruction(OpCodes.Br, null);
					list.Add(forward);
					var back = Nops(100);
					var backward = new Instruction(OpCodes.Brfalse, back);
					list.Add(backward);
					var forward2 = new Instruction(OpCodes.Leave, null);
					list.Add(forward2);
					Nops(20);
					// The forward branch only fits after the backward branch is shortened. forward2 stays long.
					forward.Operand = Nops(1);
					Nops(130);
					forward2.Operand = Nops(1);
					list.Add(new Instruction(OpCodes.Br, start));
					break;
				}
				case 2: {
					var self = new Instruction(OpCodes.Br, null);
					self.Operand = self;
					list.Add(self);
					var next = new Instruction(OpCodes.Beq, null);
					list.Add(next);
					next.Operand = Nops(1);
					break;
				}
				case 3: {
					// Exactly at the limits: 127 bytes forward, 128 bytes back from the end of the short branch
					var forward = new Instruction(OpCodes.Br, null);
					list.Add(forward);
					Nops(127);
					forward.Operand = Nops(1);
					var target = Nops(126);
					list.Add(new Instruction(OpCodes.Br, target));
					var forward2 = new Instruction(OpCodes.Br, null);
					list.Add(forward2);
					Nops(128);
					forward2.Operand = Nops(1);
					var target2 = Nops(127);
					list.Add(new Instruction(OpCodes.Br, target2));
					break;
				}
				}
				list.Add(new Instruction(OpCodes.Ret));
				return list;
			});
		}

		// Random instructions of different sizes and random branches near the limits, with every branch opcode, short
		// branches that are too far away (they stay as they are) and branches to the instruction after the last one
		[Fact]
		public void RandomLayouts() {
			var random = new Random(12345);
			for (int iteration = 0; iteration < 500; iteration++) {
				int seed = random.Next();
				AssertSameAsOldAlgorithm(() => CreateRandom(new Random(seed)));
			}
		}

		static List<Instruction> CreateRandom(Random random) {
			int count = random.Next(1, 400);
			var list = new List<Instruction>();
			var branches = new List<(Instruction branch, int index)>();
			for (int i = 0; i < count; i++) {
				switch (random.Next(6)) {
				case 0:
				case 1:
					list.Add(new Instruction(OpCodes.Nop));
					break;
				case 2:
					list.Add(Instruction.CreateLdcI4(1000));
					break;
				case 3:
					list.Add(new Instruction(OpCodes.Switch, new Instruction[random.Next(4)]));
					break;
				default:
					var opCode = longBranches[random.Next(longBranches.Length)];
					if (random.Next(10) == 0)
						opCode = ShortBranch(opCode);
					var branch = new Instruction(opCode, null);
					list.Add(branch);
					branches.Add((branch, i));
					break;
				}
			}
			var end = new Instruction(OpCodes.Ret);
			list.Add(end);
			foreach (var (branch, index) in branches) {
				int target = random.Next(10) == 0 ? index : index + random.Next(-90, 91);
				branch.Operand = list[Math.Max(0, Math.Min(list.Count - 1, target))];
			}
			return list;
		}

		// Fixed in this commit: a null instruction made OptimizeBranches() (its fallback for null), OptimizeMacros(),
		// SimplifyMacros(), SimplifyBranches() and UpdateInstructionOffsets() throw a NullReferenceException. The method
		// body writer leaves it out: it has no size, and the other instructions are changed as if it wasn't there.
		[Theory, InlineData(0), InlineData(200)]
		public void NullInstructionIsSkipped(int extraCount) {
			var ret = new Instruction(OpCodes.Ret);
			var list = new List<Instruction> { new(OpCodes.Br, ret), new(OpCodes.Ldc_I4, 2), null!, new(OpCodes.Pop), ret };
			for (int i = 0; i < extraCount; i++)
				list.Add(new Instruction(OpCodes.Nop));

			list.SimplifyMacros([], []);
			list.SimplifyBranches();
			list.OptimizeMacros();
			list.OptimizeBranches();
			Assert.Equal(OpCodes.Br_S, list[0].OpCode);
			Assert.Equal(OpCodes.Ldc_I4_2, list[1].OpCode);
			Assert.Null(list[2]);
			Assert.Equal(new uint[] { 0, 2, 3, 4 }, new[] { list[0], list[1], list[3], list[4] }.Select(a => a.Offset).ToArray());
			Assert.Equal(5U + (uint)extraCount, list.UpdateInstructionOffsets());
		}

		// An instruction without an opcode isn't written by the method body writer either (it's a writer error).
		// Fixed in this commit: it made all of these methods except UpdateInstructionOffsets() throw a
		// NullReferenceException.
		[Theory, InlineData(0), InlineData(200)]
		public void InstructionWithoutAnOpCodeIsSkipped(int extraCount) {
			var ret = new Instruction(OpCodes.Ret);
			var noOpCode = new Instruction(OpCodes.Nop) { OpCode = null! };
			var list = new List<Instruction> { new(OpCodes.Br, ret), new(OpCodes.Ldc_I4, 2), noOpCode, new(OpCodes.Pop), ret };
			for (int i = 0; i < extraCount; i++)
				list.Add(new Instruction(OpCodes.Nop));

			list.SimplifyMacros([], []);
			list.SimplifyBranches();
			list.OptimizeMacros();
			list.OptimizeBranches();
			Assert.Equal(OpCodes.Br_S, list[0].OpCode);
			Assert.Equal(OpCodes.Ldc_I4_2, list[1].OpCode);
			Assert.Null(list[2].OpCode);
			Assert.Equal(new uint[] { 0, 2, 3, 3, 4 }, list.Take(5).Select(a => a.Offset).ToArray());
			Assert.Equal(5U + (uint)extraCount, list.UpdateInstructionOffsets());
		}

		// The old algorithm is still used for these lists
		[Fact]
		public void InstructionInTheListTwiceOrTargetNotInTheList() {
			AssertSameAsOldAlgorithm(() => {
				var list = ForwardChain(5);
				list.Insert(3, list[1]);
				return list;
			});
			AssertSameAsOldAlgorithm(() => {
				var list = ForwardChain(5);
				var outside = new Instruction(OpCodes.Nop) { Offset = 300 };
				list.Insert(0, new Instruction(OpCodes.Br, outside));
				return list;
			});
		}

		// The offset was an int: an OverflowException in a checked build, and uint.MaxValue was -1, which is near the
		// first instruction, so the branch got the short form
		[Theory]
		[InlineData(0x80000000U)]
		[InlineData(uint.MaxValue)]
		public void TargetNotInTheListWithABigOffset(uint offset) {
			var branch = new Instruction(OpCodes.Br, new Instruction(OpCodes.Nop) { Offset = offset });
			new List<Instruction> { branch, new(OpCodes.Ret) }.OptimizeBranches();

			Assert.Equal(OpCodes.Br, branch.OpCode);
		}
	}
}
