// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// <see cref="MaxStackCalculator"/> follows the control flow like the CLR: the stack height of an instruction
	/// comes from the code that jumps to it or falls through to it, and not from its position in the method
	/// (ECMA-335's backward branch constraints were removed from the spec, see Ecma-335-Augments.md in
	/// dotnet/runtime). Code that can't be reached is ignored.
	/// </summary>
	public class MaxStackCalculatorTests {
		/// <summary>
		/// How the instructions are passed to the calculator. It finds branch targets with
		/// <see cref="Instruction.Offset"/> if the offsets are valid and with a hash table if not, and has a fast
		/// path for <see cref="List{T}"/>: every kind must give the same result.
		/// </summary>
		public enum Kind {
			// New instructions: all offsets are 0
			NoOffsets,
			// Like a method that was read from a file
			ValidOffsets,
			// Like a method whose instructions were moved after it was read
			ReversedOffsets,
			// Not a List<T>
			Array,
		}

		public static TheoryData<Kind> Kinds => [Kind.NoOffsets, Kind.ValidOffsets, Kind.ReversedOffsets, Kind.Array];

		static IList<Instruction> Prepare(Kind kind, Instruction[] instructions) {
			var list = new List<Instruction>(instructions);
			switch (kind) {
			case Kind.ValidOffsets:
				uint offset = 0;
				foreach (var instr in instructions) {
					if (instr is null)
						continue;
					instr.Offset = offset;
					offset += (uint)instr.GetSize();
				}
				break;
			case Kind.ReversedOffsets:
				for (int i = 0; i < instructions.Length; i++) {
					if (instructions[i] is not null)
						instructions[i].Offset = (uint)(instructions.Length - i) * 3;
				}
				break;
			case Kind.Array:
				return instructions;
			}
			return list;
		}

		static (bool ok, uint maxStack) Calculate(Kind kind, Instruction[] instructions, params ExceptionHandler[] handlers) {
			bool ok = MaxStackCalculator.GetMaxStack(Prepare(kind, instructions), handlers, out uint maxStack);
			Assert.Equal(maxStack, MaxStackCalculator.GetMaxStack(Prepare(kind, instructions), handlers));
			return (ok, maxStack);
		}

		static Instruction Op(OpCode opCode) => opCode.ToInstruction();
		static Instruction Push() => OpCodes.Ldnull.ToInstruction();
		static Instruction Pop() => OpCodes.Pop.ToInstruction();
		static Instruction Ret() => OpCodes.Ret.ToInstruction();

		static Instruction[] Repeat(int count, Func<Instruction> create) {
			var instructions = new Instruction[count];
			for (int i = 0; i < count; i++)
				instructions[i] = create();
			return instructions;
		}

		static Instruction[] Concat(params object[] parts) {
			var list = new List<Instruction>();
			foreach (var part in parts) {
				if (part is Instruction[] instructions)
					list.AddRange(instructions);
				else
					list.Add((Instruction)part);
			}
			return [.. list];
		}

		[Theory, MemberData(nameof(Kinds))]
		public void CodeWithoutBranches(Kind kind) {
			Assert.Equal((true, 3U), Calculate(kind, Concat(Repeat(3, Push), Repeat(3, Pop), Ret())));
			Assert.Equal((true, 0U), Calculate(kind, [Ret()]));
			Assert.Equal((true, 0U), Calculate(kind, []));
		}

		[Theory, MemberData(nameof(Kinds))]
		public void BothPathsOfAConditionalBranchAreFollowed(Kind kind) {
			// push; brtrue L; 4 pushes, 4 pops; L: 2 pushes, 2 pops; ret
			var label = Push();
			var instructions = Concat(Push(), OpCodes.Brtrue.ToInstruction(label), Repeat(4, Push), Repeat(4, Pop), label, Push(), Pop(), Pop(), Ret());
			Assert.Equal((true, 4U), Calculate(kind, instructions));
		}

		[Theory, MemberData(nameof(Kinds))]
		public void LoopWithValuesOnTheStack(Kind kind) {
			// push; L: push; pop; push; brtrue L; pop; ret
			var label = Push();
			var instructions = Concat(Push(), label, Pop(), Push(), OpCodes.Brtrue.ToInstruction(label), Pop(), Ret());
			Assert.Equal((true, 2U), Calculate(kind, instructions));
		}

		[Theory, MemberData(nameof(Kinds))]
		public void AllSwitchTargetsAreFollowed(Kind kind) {
			var case0 = Push();
			var case1 = Push();
			var end = Ret();
			var instructions = Concat(
				Push(), OpCodes.Switch.ToInstruction(new[] { case0, case1, case1, end }), OpCodes.Br.ToInstruction(end),
				case0, Push(), Pop(), Pop(), OpCodes.Br.ToInstruction(end),
				case1, Repeat(4, Push), Repeat(5, Pop), end);
			Assert.Equal((true, 5U), Calculate(kind, instructions));
		}

		// The instruction after an unconditional branch gets its stack height from the code that jumps to it, even
		// if that code is later in the method. ECMA-335 III.1.7.5 said its stack is empty; the old calculator
		// followed that rule and reported an error.
		[Theory, MemberData(nameof(Kinds))]
		public void CodeAfterAnUnconditionalBranchThatIsOnlyReachedByABackwardBranch(Kind kind) {
			// br L2; L1: pop; pop; ret; L2: push; push; br L1
			var label1 = Pop();
			var label2 = Push();
			var instructions = Concat(OpCodes.Br.ToInstruction(label2), label1, Pop(), Ret(), label2, Push(), OpCodes.Br.ToInstruction(label1));
			Assert.Equal((true, 2U), Calculate(kind, instructions));
		}

		// Blocks in the wrong order (like some obfuscators write them), each one is entered with 1 more value
		[Theory, MemberData(nameof(Kinds))]
		public void BlocksInReverseOrder(Kind kind) {
			const int blocks = 50;
			var starts = Repeat(blocks, Push);
			var list = new List<Instruction> { OpCodes.Br.ToInstruction(starts[0]) };
			// The last block is first in the method
			var end = Ret();
			for (int i = blocks - 1; i >= 0; i--) {
				list.Add(starts[i]);
				list.Add(i + 1 < blocks ? OpCodes.Br.ToInstruction(starts[i + 1]) : OpCodes.Br.ToInstruction(end));
			}
			list.Add(end);
			Assert.Equal((true, (uint)blocks), Calculate(kind, [.. list]));
		}

		[Theory, MemberData(nameof(Kinds))]
		public void CatchHandlersAndFiltersStartWithTheException(Kind kind) {
			// try { leave } filter { pop; push; endfilter } { pop; leave } ret
			var tryStart = Op(OpCodes.Nop);
			var filterStart = Pop();
			var handlerStart = Pop();
			var end = Ret();
			var instructions = Concat(tryStart, OpCodes.Leave.ToInstruction(end), filterStart, Op(OpCodes.Ldc_I4_1), Op(OpCodes.Endfilter),
				handlerStart, OpCodes.Leave.ToInstruction(end), end);
			var filter = new ExceptionHandler(ExceptionHandlerType.Filter) {
				TryStart = tryStart,
				TryEnd = filterStart,
				FilterStart = filterStart,
				HandlerStart = handlerStart,
				HandlerEnd = end,
			};
			Assert.Equal((true, 1U), Calculate(kind, instructions, filter));

			// try { leave } catch { 2 pushes, 3 pops; leave } ret
			handlerStart = Push();
			instructions = Concat(tryStart, OpCodes.Leave.ToInstruction(end), handlerStart, Push(), Repeat(3, Pop), OpCodes.Leave.ToInstruction(end), end);
			var catchHandler = new ExceptionHandler(ExceptionHandlerType.Catch) { TryStart = tryStart, TryEnd = handlerStart, HandlerStart = handlerStart, HandlerEnd = end };
			Assert.Equal((true, 3U), Calculate(kind, instructions, catchHandler));
		}

		[Theory, MemberData(nameof(Kinds))]
		public void FinallyHandlersStartWithAnEmptyStack(Kind kind) {
			// try { leave } finally { push; pop; endfinally } ret
			var tryStart = Op(OpCodes.Nop);
			var handlerStart = Push();
			var end = Ret();
			var instructions = Concat(tryStart, OpCodes.Leave.ToInstruction(end), handlerStart, Pop(), Op(OpCodes.Endfinally), end);
			var handler = new ExceptionHandler(ExceptionHandlerType.Finally) { TryStart = tryStart, TryEnd = handlerStart, HandlerStart = handlerStart, HandlerEnd = end };
			Assert.Equal((true, 1U), Calculate(kind, instructions, handler));

			// A pop is an error in a finally handler but not in a catch handler
			instructions = Concat(tryStart, OpCodes.Leave.ToInstruction(end), Pop(), Op(OpCodes.Endfinally), end);
			handler.TryEnd = handler.HandlerStart = instructions[2];
			Assert.False(Calculate(kind, instructions, handler).ok);
			handler.HandlerType = ExceptionHandlerType.Catch;
			Assert.Equal((true, 1U), Calculate(kind, instructions, handler));
		}

		// leave and endfinally empty the stack
		[Theory, MemberData(nameof(Kinds))]
		public void LeaveEmptiesTheStack(Kind kind) {
			var end = Pop();
			Assert.False(Calculate(kind, Concat(Push(), Push(), OpCodes.Leave.ToInstruction(end), end, Ret())).ok);
			end = Ret();
			Assert.Equal((true, 2U), Calculate(kind, Concat(Push(), Push(), OpCodes.Leave.ToInstruction(end), end)));
		}

		[Theory, MemberData(nameof(Kinds))]
		public void TryBlockThatIsEnteredWithANonEmptyStackIsAnError(Kind kind) {
			// push; try { pop; leave } finally { endfinally } ret
			var tryStart = Pop();
			var handlerStart = Op(OpCodes.Endfinally);
			var end = Ret();
			var instructions = Concat(Push(), tryStart, OpCodes.Leave.ToInstruction(end), handlerStart, end);
			var handler = new ExceptionHandler(ExceptionHandlerType.Finally) { TryStart = tryStart, TryEnd = handlerStart, HandlerStart = handlerStart, HandlerEnd = end };
			Assert.Equal((false, 1U), Calculate(kind, instructions, handler));
		}

		// The CLR never looks at code that can't be reached: it doesn't raise the max stack value (an obfuscator
		// could use it to make the value too big, eg. so the method can't be inlined) and its errors are ignored
		[Theory, MemberData(nameof(Kinds))]
		public void UnreachableCodeIsIgnored(Kind kind) {
			Assert.Equal((true, 0U), Calculate(kind, Concat(Ret(), Repeat(5, Push), Repeat(5, Pop), Ret())));
			Assert.Equal((true, 1U), Calculate(kind, Concat(Push(), OpCodes.Throw.ToInstruction(), Repeat(5, Push), Repeat(5, Pop), Ret())));
			// Stack underflow
			Assert.Equal((true, 2U), Calculate(kind, Concat(Push(), Push(), Pop(), Pop(), Ret(), Pop(), Pop(), Ret())));
			// It jumps to the first instruction and to other reachable code with another stack height, and it has
			// a branch without a target
			var first = Push();
			var end = Ret();
			Assert.Equal((true, 1U), Calculate(kind, Concat(first, Pop(), end,
				Repeat(3, Push), OpCodes.Brtrue.ToInstruction(end), OpCodes.Brtrue.ToInstruction(first), new Instruction(OpCodes.Br, null))));
		}

		// Code that is only reached from code that can't be reached
		[Theory, MemberData(nameof(Kinds))]
		public void UnreachableCodeThatJumpsToAHandlerDoesNotChangeTheHandler(Kind kind) {
			// try { leave } catch { pop; leave } ret; 3 pushes; br handler
			var tryStart = Op(OpCodes.Nop);
			var handlerStart = Pop();
			var end = Ret();
			var instructions = Concat(tryStart, OpCodes.Leave.ToInstruction(end), handlerStart, OpCodes.Leave.ToInstruction(end), end,
				Repeat(3, Push), OpCodes.Br.ToInstruction(handlerStart));
			var handler = new ExceptionHandler(ExceptionHandlerType.Catch) { TryStart = tryStart, TryEnd = handlerStart, HandlerStart = handlerStart, HandlerEnd = end };
			Assert.Equal((true, 1U), Calculate(kind, instructions, handler));
		}

		// The handler of a try block that can't be reached is still followed
		[Theory, MemberData(nameof(Kinds))]
		public void HandlerOfAnUnreachableTryBlock(Kind kind) {
			var tryStart = Op(OpCodes.Nop);
			var handlerStart = Pop();
			var end = Ret();
			var instructions = Concat(Ret(), tryStart, OpCodes.Leave.ToInstruction(end), handlerStart, Repeat(20, Push), Repeat(20, Pop), OpCodes.Leave.ToInstruction(end), end);
			var handler = new ExceptionHandler(ExceptionHandlerType.Catch) { TryStart = tryStart, TryEnd = handlerStart, HandlerStart = handlerStart, HandlerEnd = end };
			Assert.Equal((true, 20U), Calculate(kind, instructions, handler));
		}

		[Theory, MemberData(nameof(Kinds))]
		public void PopFromAnEmptyStackIsAnError(Kind kind) {
			Assert.False(Calculate(kind, [Pop(), Ret()]).ok);
			// The rest of the method is still checked
			Assert.Equal((false, 20U), Calculate(kind, Concat(Pop(), Repeat(20, Push), Repeat(20, Pop), Ret())));
		}

		[Theory, MemberData(nameof(Kinds))]
		public void DifferentStackHeightsAtTheSameInstructionIsAnError(Kind kind) {
			// push; brtrue L; push; L: pop; ret: L is reached with 0 and with 1 values
			var label = Pop();
			Assert.False(Calculate(kind, Concat(Push(), OpCodes.Brtrue.ToInstruction(label), Push(), label, Ret())).ok);
			// The rest of the method is still checked
			label = Pop();
			var result = Calculate(kind, Concat(Push(), OpCodes.Brtrue.ToInstruction(label), Push(), label, Repeat(20, Push), Repeat(20, Pop), Ret()));
			Assert.False(result.ok);
			Assert.True(result.maxStack >= 20);
		}

		[Theory, MemberData(nameof(Kinds))]
		public void BranchWithoutATargetIsAnError(Kind kind) {
			Assert.Equal((false, 0U), Calculate(kind, [new Instruction(OpCodes.Br, null), Ret()]));
			Assert.Equal((false, 1U), Calculate(kind, [Push(), new Instruction(OpCodes.Brtrue, 123), Ret()]));
			var end = Ret();
			Assert.Equal((false, 1U), Calculate(kind, [Push(), new Instruction(OpCodes.Switch, new Instruction?[] { end, null }), end]));
		}

		// The writer reports these when it writes the operand, with an error message that says what's wrong.
		// The calculator ignores the target.
		[Theory, MemberData(nameof(Kinds))]
		public void BranchToAnInstructionOfAnotherMethodIsNotAStackError(Kind kind) {
			var notInMethod = Ret();
			Assert.Equal((true, 0U), Calculate(kind, [OpCodes.Br.ToInstruction(notInMethod), Ret()]));
			Assert.Equal((true, 1U), Calculate(kind, [Push(), OpCodes.Brtrue.ToInstruction(notInMethod), Ret()]));
			var end = Ret();
			Assert.Equal((true, 1U), Calculate(kind, [Push(), OpCodes.Switch.ToInstruction(new[] { end, notInMethod }), end]));
			// Not a list of instructions
			Assert.Equal((true, 1U), Calculate(kind, [Push(), new Instruction(OpCodes.Switch, null), end]));
			Assert.Equal((true, 1U), Calculate(kind, [Push(), new Instruction(OpCodes.Switch, end), end]));
		}

		[Theory, MemberData(nameof(Kinds))]
		public void JmpNeedsAnEmptyStack(Kind kind) {
			var module = new ModuleDefUser("Test.dll");
			var target = new MemberRefUser(module, "M", MethodSig.CreateStatic(module.CorLibTypes.Void));
			Assert.Equal((true, 1U), Calculate(kind, [Push(), Pop(), OpCodes.Jmp.ToInstruction(target)]));
			Assert.Equal((false, 1U), Calculate(kind, [Push(), OpCodes.Jmp.ToInstruction(target)]));
			// Nothing after it is executed
			Assert.Equal((true, 0U), Calculate(kind, [OpCodes.Jmp.ToInstruction(target), Pop(), Ret()]));
		}

		[Theory, MemberData(nameof(Kinds))]
		public void CallsPopTheArgumentsAndPushTheReturnValue(Kind kind) {
			var module = new ModuleDefUser("Test.dll");
			var int32 = module.CorLibTypes.Int32;
			var staticMethod = new MemberRefUser(module, "M", MethodSig.CreateStatic(int32, int32, int32, int32));
			var instanceMethod = new MemberRefUser(module, "M", MethodSig.CreateInstance(module.CorLibTypes.Void, int32));
			var ctor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, int32, int32));
			var instructions = Concat(
				Repeat(3, Push), OpCodes.Call.ToInstruction(staticMethod),      // 1
				Push(), OpCodes.Newobj.ToInstruction(ctor),                     // 1
				Push(), OpCodes.Callvirt.ToInstruction(instanceMethod),         // 0
				Ret());
			Assert.Equal((true, 3U), Calculate(kind, instructions));
		}

		// null instructions and null handlers are errors of the writer, the calculator ignores them
		// The writer accepts a StandAloneSig as the operand of calli too
		[Theory, MemberData(nameof(Kinds))]
		public void CalliPopsTheArgumentsOfItsSignature(Kind kind) {
			var int32 = new ModuleDefUser("Test.dll").CorLibTypes.Int32;
			var sig = MethodSig.CreateStatic(int32, int32, int32);
			foreach (var operand in new object[] { sig, new StandAloneSigUser(sig) }) {
				var instructions = Concat(Repeat(3, Push), new Instruction(OpCodes.Calli, operand), Repeat(2, Push), Repeat(3, Pop), Ret());
				Assert.Equal((true, 3U), Calculate(kind, instructions));
			}
		}

		[Theory, MemberData(nameof(Kinds))]
		public void NullInstructionsAndHandlersAreIgnored(Kind kind) {
			var first = Push();
			var handlers = new ExceptionHandler[] {
				null!,
				new(ExceptionHandlerType.Catch),
				new(ExceptionHandlerType.Catch) { TryStart = Ret(), HandlerStart = Ret() },
				new(ExceptionHandlerType.Finally) { TryStart = first },
			};
			Assert.Equal((true, 1U), Calculate(kind, [first, null!, Pop(), null!, Ret(), null!], handlers));
		}

		// The writer uses the offset of the last one
		[Theory, MemberData(nameof(Kinds))]
		public void SameInstructionMoreThanOnce(Kind kind) {
			var push = Push();
			var pop = Pop();
			Assert.Equal((true, 2U), Calculate(kind, [push, push, pop, pop, Ret()]));
			var end = Ret();
			Assert.Equal((true, 1U), Calculate(kind, [push, OpCodes.Brtrue.ToInstruction(end), end, push, pop, end]));
		}

		// Found by mutation testing: a branch to an instruction that is in the list twice, where the code after the
		// two copies is different, wasn't tested. The branch goes to the last one, like the writer's offset.
		[Theory, MemberData(nameof(Kinds))]
		public void BranchToTheSameInstructionMoreThanOnceGoesToTheLastOne(Kind kind) {
			// br L; L: nop; ret; L: nop; ldnull; ldnull; pop; pop; ret
			var label = Op(OpCodes.Nop);
			Assert.Equal((true, 2U), Calculate(kind, [OpCodes.Br.ToInstruction(label), label, Ret(), label, Push(), Push(), Pop(), Pop(), Ret()]));
		}

		// Many branches: the pending list and the hash table must grow
		[Theory, MemberData(nameof(Kinds))]
		public void BigMethodWithManyBranchTargets(Kind kind) {
			const int count = 100_000;
			var targets = Repeat(count, () => Op(OpCodes.Nop));
			var list = new List<Instruction>();
			// Every conditional branch has a new target that isn't followed until the end
			for (int i = 0; i < count; i++) {
				list.Add(Push());
				list.Add(OpCodes.Brtrue.ToInstruction(targets[i]));
			}
			list.Add(Ret());
			var end = Ret();
			for (int i = 0; i < count; i++) {
				list.Add(targets[i]);
				list.Add(Push());
				list.Add(Push());
				list.Add(Pop());
				list.Add(Pop());
				list.Add(OpCodes.Br.ToInstruction(end));
			}
			list.Add(end);
			Assert.Equal((true, 2U), Calculate(kind, [.. list]));
		}

		static CilBody CreateBody(Instruction[] instructions) {
			var body = new CilBody();
			foreach (var instr in instructions)
				body.Instructions.Add(instr);
			return body;
		}

		// The writer uses one calculator for all methods of a module: a method's result doesn't depend on the
		// methods that were written before it
		[Fact]
		public void TheWriterGetsTheSameValuesForEveryMethodOfAModule() {
			var created = new CreatedModule();
			var expected = new List<uint>();
			var random = new Random(1234);
			for (int i = 0; i < 300; i++) {
				// Methods with and without branches and with very different sizes
				int depth = i % 7 == 0 ? random.Next(1, 3000) : random.Next(1, 30);
				Instruction[] instructions;
				if (i % 3 == 0)
					instructions = Concat(Repeat(depth, Push), Repeat(depth, Pop), Ret());
				else {
					// br L2; L1: N pops; ret; L2: N pushes; br L1
					var label1 = Pop();
					var label2 = Push();
					instructions = Concat(OpCodes.Br.ToInstruction(label2), label1, Repeat(depth - 1, Pop), Ret(), label2, Repeat(depth - 1, Push), OpCodes.Br.ToInstruction(label1));
				}
				created.AddMethod("M" + i, instructions);
				expected.Add((uint)depth);
			}

			using var module = created.WriteAndRead();
			var type = CreatedModule.GetType(module);
			for (int i = 0; i < expected.Count; i++) {
				var body = type.FindMethod("M" + i)!.Body!;
				// A method with a tiny header has no max stack field
				Assert.Equal(body.HeaderSize == 1 ? 8U : expected[i], (uint)body.MaxStack);
			}
		}

		// The CLR runs a method whose blocks aren't in the order of ECMA-335's deleted backward branch constraints,
		// and the writer writes it without an error and with a max stack value that isn't too small
		[Fact]
		public void MethodThatDoesNotFollowTheBackwardBranchConstraintsCanBeWrittenAndExecuted() {
			Assert.SkipWhen(Reading.ClrReaderComparison.IsMono, "Mono still enforces the backward branch constraints");

			var module = new ModuleDefUser("Run.exe") { Kind = ModuleKind.Console };
			new AssemblyDefUser("Run", new Version(1, 0, 0, 0)).Modules.Add(module);
			var type = new TypeDefUser("Ns", "Program", module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(type);
			var main = new MethodDefUser("Main", MethodSig.CreateStatic(module.CorLibTypes.Int32), MethodImplAttributes.IL, MethodAttributes.Public | MethodAttributes.Static);
			type.Methods.Add(main);
			module.EntryPoint = main;

			//     br L2
			// L1: 10 x add          entered with 11 values, only by the backward branch
			//     ldc.i4 -55; add; ret
			// L2: ldc.i4 1 ... ldc.i4 10; ldc.i4.0
			//     br L1
			const int count = 10;
			var label1 = Op(OpCodes.Add);
			var label2 = Instruction.CreateLdcI4(1);
			var list = new List<Instruction> { OpCodes.Br.ToInstruction(label2), label1 };
			list.AddRange(Repeat(count - 1, () => Op(OpCodes.Add)));
			list.Add(Instruction.CreateLdcI4(-55));
			list.Add(Op(OpCodes.Add));
			list.Add(Ret());
			list.Add(label2);
			for (int i = 2; i <= count; i++)
				list.Add(Instruction.CreateLdcI4(i));
			list.Add(Instruction.CreateLdcI4(0));
			list.Add(OpCodes.Br.ToInstruction(label1));
			main.Body = CreateBody([.. list]);

			var stream = new MemoryStream();
			module.Write(stream);
			using (var written = ModuleDefMD.Load(stream.ToArray()))
				Assert.Equal(count + 1, written.EntryPoint!.Body!.MaxStack);
			Assert.Equal(0, AssemblyRunner.RunEntryPoint(stream.ToArray()));
		}
	}
}
