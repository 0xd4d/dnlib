// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The PDB readers find the instruction at an IL offset (eg. a yield or a scope start in custom debug info)
	/// with a binary search over the method's instructions. The custom debug info is read when it's first used,
	/// and the user may have added a null instruction to the body before that.
	/// </summary>
	public class PdbInstructionLookupTests {
		static Instruction? FindLinearly(IList<Instruction> instructions, uint offset) =>
			instructions.FirstOrDefault(a => a is not null && a.Offset == offset);

		// Fixed in this commit: a null instruction threw a NullReferenceException
		[Fact]
		public void InstructionIsFoundEvenIfTheListHasNullInstructions() {
			var random = new Random(1);
			for (int test = 0; test < 2000; test++) {
				var instructions = new List<Instruction>();
				uint offset = 0;
				int count = random.Next(0, 20);
				for (int i = 0; i < count; i++) {
					if (random.Next(3) == 0)
						instructions.Add(null!);
					else {
						instructions.Add(new Instruction(OpCodes.Nop) { Offset = offset });
						offset += (uint)random.Next(1, 4);
					}
				}

				int sorted = 0;
				for (uint o = 0; o <= offset + 1; o++)
					Assert.Same(FindLinearly(instructions, o), PdbUtils.GetInstruction(instructions, o, ref sorted));
				Assert.NotEqual(2, sorted);
			}
		}

		// A body from an IMethodDecrypter can have instructions that aren't sorted by offset.
		// Fixed in this commit: only a binary search was used, which didn't find every instruction.
		[Fact]
		public void InstructionIsFoundEvenIfTheOffsetsAreNotSorted() {
			var random = new Random(2);
			for (int test = 0; test < 2000; test++) {
				var instructions = new List<Instruction>();
				uint offset = 0;
				int count = random.Next(2, 20);
				for (int i = 0; i < count; i++) {
					instructions.Add(new Instruction(OpCodes.Nop) { Offset = offset });
					offset += (uint)random.Next(1, 4);
				}
				// Move an instruction, then add null instructions
				int from = random.Next(count);
				var moved = instructions[from];
				instructions.RemoveAt(from);
				int to = random.Next(count - 1);
				if (to >= from)
					to++;
				instructions.Insert(to, moved);
				for (int i = random.Next(3); i > 0; i--)
					instructions.Insert(random.Next(instructions.Count + 1), null!);

				int sorted = 0;
				for (uint o = 0; o <= offset + 1; o++)
					Assert.Same(FindLinearly(instructions, o), PdbUtils.GetInstruction(instructions, o, ref sorted));
			}
		}

		// The start and the end of a scope is the first instruction at or after the offset
		[Theory, InlineData(true), InlineData(false)]
		public void ScopeInstructionIsTheNextInstructionIfTheOffsetIsInAnInstruction(bool isSorted) {
			var random = new Random(3);
			for (int test = 0; test < 2000; test++) {
				var instructions = new List<Instruction>();
				uint offset = 0;
				for (int i = random.Next(1, 20); i > 0; i--) {
					instructions.Add(new Instruction(OpCodes.Nop) { Offset = offset });
					offset += (uint)random.Next(1, 6);
				}
				if (!isSorted)
					instructions = [.. instructions.OrderBy(a => random.Next())];

				int index = 0;
				for (int o = -1; o <= offset + 1; o++) {
					var expected = o < 0 ? null : instructions.Where(a => a.Offset >= o).OrderBy(a => a.Offset).FirstOrDefault();
					Assert.Same(expected, PdbState.GetInstructionOrNext(instructions, isSorted, o, ref index));
				}
			}
		}

		[Fact]
		public void ListWithOnlyNullInstructionsHasNoInstruction() {
			int sorted = 0;
			Assert.Null(PdbUtils.GetInstruction(new Instruction[] { null!, null!, null! }, 0, ref sorted));
		}
	}
}
