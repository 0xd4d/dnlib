// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using Xunit;
using dnlib.TestUtils;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// How method bodies are written: the header (tiny or fat), the instructions and the exception handlers
	/// </summary>
	public class MethodBodyWriterTests {
		const int TinyHeaderSize = 1;
		const int FatHeaderSize = 12;

		static CilBody WriteAndReadBody(CreatedModule created, string methodName, out ModuleDefMD module) {
			module = created.WriteAndRead();
			var body = CreatedModule.GetType(module).FindMethod(methodName)!.Body;
			Assert.NotNull(body);
			return body;
		}

		[Fact]
		public void SmallMethodHasATinyHeader() {
			var created = new CreatedModule();
			created.AddMethod("M", OpCodes.Ret.ToInstruction());

			var body = WriteAndReadBody(created, "M", out var module);
			using (module) {
				Assert.Equal(TinyHeaderSize, body.HeaderSize);
				Assert.Equal(Code.Ret, Assert.Single(body.Instructions).OpCode.Code);
			}
		}

		[Fact]
		public void MethodWithLocalsHasAFatHeader() {
			var created = new CreatedModule();
			var method = created.AddMethod("M", OpCodes.Ret.ToInstruction());
			method.Body!.Variables.Add(new Local(created.Module.CorLibTypes.Int32));
			method.Body.InitLocals = true;

			var body = WriteAndReadBody(created, "M", out var module);
			using (module) {
				Assert.Equal(FatHeaderSize, body.HeaderSize);
				Assert.True(body.InitLocals);
				Assert.Equal("System.Int32", Assert.Single(body.Variables).Type?.FullName);
			}
		}

		[Fact]
		public void MethodWith64BytesOfCodeHasAFatHeader() {
			// A tiny header stores the code size in 6 bits
			var created = new CreatedModule();
			var instructions = new Instruction[64];
			for (int i = 0; i < 63; i++)
				instructions[i] = OpCodes.Nop.ToInstruction();
			instructions[63] = OpCodes.Ret.ToInstruction();
			created.AddMethod("Size64", instructions);
			var shorter = new Instruction[63];
			System.Array.Copy(instructions, 1, shorter, 0, 63);
			var created63 = new CreatedModule();
			for (int i = 0; i < shorter.Length; i++)
				shorter[i] = new Instruction(shorter[i].OpCode);
			created63.AddMethod("Size63", shorter);

			var body64 = WriteAndReadBody(created, "Size64", out var module64);
			var body63 = WriteAndReadBody(created63, "Size63", out var module63);
			using (module64)
			using (module63) {
				Assert.Equal(FatHeaderSize, body64.HeaderSize);
				Assert.Equal(TinyHeaderSize, body63.HeaderSize);
			}
		}

		// Fixed in 49bff1ff: a body without instructions wasn't written, the method lost its body
		[Fact]
		public void EmptyBodyIsWritten() {
			var created = new CreatedModule();
			created.AddMethod("Empty");

			using var module = created.WriteAndRead();
			var method = CreatedModule.GetType(module).FindMethod("Empty")!;

			Assert.NotEqual(0U, (uint)method.RVA);
			Assert.NotNull(method.Body);
			Assert.Empty(method.Body.Instructions);
		}

		[Fact]
		public void MethodWithoutBodyHasNoRva() {
			var created = new CreatedModule();
			var method = created.AddMethod("NoBody");
			method.Body = null;

			using var module = created.WriteAndRead();
			var written = CreatedModule.GetType(module).FindMethod("NoBody")!;

			Assert.Equal(0U, (uint)written.RVA);
			Assert.Null(written.Body);
		}

		// Fixed in da49fdd2: a tiny header has no InitLocals bit, so the localloc memory wasn't zeroed anymore
		[Fact]
		public void MethodWithInitLocalsAndLocallocKeepsAFatHeader() {
			var created = new CreatedModule();
			var method = created.AddMethod("M",
				Instruction.CreateLdcI4(16), OpCodes.Conv_U.ToInstruction(), OpCodes.Localloc.ToInstruction(), OpCodes.Pop.ToInstruction(), OpCodes.Ret.ToInstruction());
			method.Body!.InitLocals = true;

			var body = WriteAndReadBody(created, "M", out var module);
			using (module) {
				Assert.Equal(FatHeaderSize, body.HeaderSize);
				Assert.True(body.InitLocals);
			}
		}

		[Fact]
		public void MethodWithLocallocButWithoutInitLocalsHasATinyHeader() {
			var created = new CreatedModule();
			var method = created.AddMethod("M",
				Instruction.CreateLdcI4(16), OpCodes.Conv_U.ToInstruction(), OpCodes.Localloc.ToInstruction(), OpCodes.Pop.ToInstruction(), OpCodes.Ret.ToInstruction());
			method.Body!.InitLocals = false;

			var body = WriteAndReadBody(created, "M", out var module);
			using (module) {
				Assert.Equal(TinyHeaderSize, body.HeaderSize);
				// The reader knows that a tiny method with a localloc can't have InitLocals
				Assert.False(body.InitLocals);
			}
		}

		// A method with a try/finally: nop; try { nop; leave } finally { endfinally }; ret
		static MethodDefUser AddMethodWithHandler(CreatedModule created, out ExceptionHandler handler) {
			var ret = OpCodes.Ret.ToInstruction();
			var tryStart = OpCodes.Nop.ToInstruction();
			var handlerStart = OpCodes.Endfinally.ToInstruction();
			var method = created.AddMethod("M", OpCodes.Nop.ToInstruction(), tryStart, OpCodes.Leave.ToInstruction(ret), handlerStart, ret);
			handler = new ExceptionHandler(ExceptionHandlerType.Finally) {
				TryStart = tryStart,
				TryEnd = handlerStart,
				HandlerStart = handlerStart,
				HandlerEnd = ret,
			};
			method.Body!.ExceptionHandlers.Add(handler);
			return method;
		}

		[Fact]
		public void ExceptionHandlerIsWritten() {
			var created = new CreatedModule();
			AddMethodWithHandler(created, out _);

			var body = WriteAndReadBody(created, "M", out var module);
			using (module) {
				var handler = Assert.Single(body.ExceptionHandlers);
				Assert.Equal(ExceptionHandlerType.Finally, handler.HandlerType);
				Assert.Same(body.Instructions[1], handler.TryStart);
				Assert.Same(body.Instructions[3], handler.TryEnd);
				Assert.Same(body.Instructions[3], handler.HandlerStart);
				Assert.Same(body.Instructions[4], handler.HandlerEnd);
			}
		}

		// Null in the list of exception handlers is an error. If it's ignored, the other handlers are written.
		[Fact]
		public void OtherExceptionHandlersAreWrittenIfANullHandlerIsIgnored() {
			var created = new CreatedModule();
			var method = AddMethodWithHandler(created, out _);
			method.Body!.ExceptionHandlers.Insert(0, null!);

			Assert.Contains("Exception handler is null", Assert.Throws<ModuleWriterException>(() => created.Write()).Message, StringComparison.Ordinal);
			var stream = new MemoryStream();
			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = DummyLogger.NoThrowInstance });
			using var module = ModuleDefMD.Load(stream.ToArray());
			var handler = Assert.Single(CreatedModule.GetType(module).FindMethod("M")!.Body!.ExceptionHandlers);
			Assert.Equal(ExceptionHandlerType.Finally, handler.HandlerType);
		}

		// Fixed in this commit: the CLR (and the reader) only uses the low 16 bits of the number of handlers, but the
		// writer wrote up to 699049 handlers without an error: 65536 handlers were read back as 0 handlers. It's now an
		// error, and the first 65535 handlers are written.
		[Fact]
		public void MoreThan65535ExceptionHandlersIsAnError() {
			var created = new CreatedModule();
			var method = AddMethodWithHandler(created, out var handler);
			for (int i = 0; i < ushort.MaxValue; i++)
				method.Body!.ExceptionHandlers.Add(handler);

			Assert.Contains("Too many exception handlers", Assert.Throws<ModuleWriterException>(() => created.Write()).Message, StringComparison.Ordinal);
			var stream = new MemoryStream();
			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = DummyLogger.NoThrowInstance });
			using var module = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(ushort.MaxValue, CreatedModule.GetType(module).FindMethod("M")!.Body!.ExceptionHandlers.Count);
		}

		// Fixed in 2f821c55: a small exception clause has 16-bit flags, the upper bits were lost
		[Fact]
		public void ExceptionHandlerWithFlagsThatNeedMoreThan16BitsIsWritten() {
			var created = new CreatedModule();
			AddMethodWithHandler(created, out var handler);
			handler.HandlerType = ExceptionHandlerType.Finally | (ExceptionHandlerType)0x10000;

			var body = WriteAndReadBody(created, "M", out var module);
			using (module)
				Assert.Equal(ExceptionHandlerType.Finally | (ExceptionHandlerType)0x10000, Assert.Single(body.ExceptionHandlers).HandlerType);
		}

		// Fixed in bb8408d9: null means the end of the method, but such a handler looked empty and was dropped
		[Fact]
		public void ExceptionHandlerThatEndsAtTheEndOfTheMethodIsWritten() {
			var created = new CreatedModule();
			// try { nop; leave } finally { endfinally } with nothing after the handler
			var tryStart = OpCodes.Nop.ToInstruction();
			var handlerStart = OpCodes.Endfinally.ToInstruction();
			var method = created.AddMethod("M", tryStart, OpCodes.Leave.ToInstruction(tryStart), handlerStart);
			method.Body!.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally) {
				TryStart = tryStart,
				TryEnd = handlerStart,
				HandlerStart = handlerStart,
				HandlerEnd = null,
			});

			var body = WriteAndReadBody(created, "M", out var module);
			using (module) {
				var handler = Assert.Single(body.ExceptionHandlers);
				Assert.Same(body.Instructions[2], handler.HandlerStart);
				Assert.Null(handler.HandlerEnd);
			}
		}

		// Adds: nops; try { nops; leave } finally { nops; endfinally }. The leave has 5 bytes, the endfinally 1.
		static void AddTryFinally(List<Instruction> instructions, List<ExceptionHandler> handlers, int nopsBefore, int tryLength, int handlerLength) {
			Instruction Nop() {
				var nop = OpCodes.Nop.ToInstruction();
				instructions.Add(nop);
				return nop;
			}
			for (int i = 0; i < nopsBefore; i++)
				Nop();
			var after = OpCodes.Nop.ToInstruction();
			var leave = OpCodes.Leave.ToInstruction(after);
			var tryStart = tryLength == 5 ? leave : Nop();
			for (int i = 1; i < tryLength - 5; i++)
				Nop();
			instructions.Add(leave);
			var endfinally = OpCodes.Endfinally.ToInstruction();
			var handlerStart = handlerLength == 1 ? endfinally : Nop();
			for (int i = 1; i < handlerLength - 1; i++)
				Nop();
			instructions.Add(endfinally);
			instructions.Add(after);
			handlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally) { TryStart = tryStart, TryEnd = handlerStart, HandlerStart = handlerStart, HandlerEnd = after });
		}

		// The first byte of the exception handler section of a method with a fat header: 0x01 = it has the
		// exception handlers, 0x40 = they're in the big format
		static bool HasFatExceptionClauses(byte[] image, MethodDef method) {
			using var peImage = new dnlib.PE.PEImage(image);
			int offset = (int)peImage.ToFileOffset(method.RVA);
			Assert.Equal(0x3003, dnlib.TestUtils.LittleEndian.ToUInt16(image, offset) & 0xF003);
			int codeSize = dnlib.TestUtils.LittleEndian.ToInt32(image, offset + 4);
			int sectionOffset = (offset + FatHeaderSize + codeSize + 3) & ~3;
			Assert.Equal(1, image[sectionOffset] & 0x3F);
			return (image[sectionOffset] & 0x40) != 0;
		}

		// An exception handler is written in the small format (12 bytes) or in the big one (24 bytes). All
		// handlers of a method have the same format. The small one has 2 bytes for an offset, 1 byte for a
		// length, and its section has 1 byte for its size: that's enough for 20 handlers.
		[Theory]
		[InlineData(1, 0, 5, 1, false)]
		[InlineData(20, 0, 5, 1, false)]
		[InlineData(21, 0, 5, 1, true)]
		[InlineData(1, 0, 0xFF, 1, false)]          // the length of the try block
		[InlineData(1, 0, 0x100, 1, true)]
		[InlineData(1, 0, 5, 0xFF, false)]          // the length of the handler
		[InlineData(1, 0, 5, 0x100, true)]
		[InlineData(1, 0xFFFF, 5, 1, true)]         // the offset of the try block is 0xFFFF, of the handler 0x10004
		[InlineData(1, 0xFFFF - 5, 5, 1, false)]    // 0xFFFA and 0xFFFF
		[InlineData(1, 0xFFFF - 4, 5, 1, true)]     // 0xFFFB and 0x10000
		[InlineData(1, 0x10000, 5, 1, true)]
		[InlineData(20, 0x100, 0xFF, 0xFF, false)]
		public void ExceptionHandlersAreSmallIfTheirOffsetsLengthsAndCountAllowIt(int handlerCount, int nopsBefore, int tryLength, int handlerLength, bool fat) {
			var created = new CreatedModule();
			var instructions = new List<Instruction>();
			var handlers = new List<ExceptionHandler>();
			for (int i = 0; i < handlerCount; i++)
				AddTryFinally(instructions, handlers, i == 0 ? nopsBefore : 0, tryLength, handlerLength);
			instructions.Add(OpCodes.Ret.ToInstruction());
			var method = created.AddMethod("M", [.. instructions]);
			foreach (var handler in handlers)
				method.Body!.ExceptionHandlers.Add(handler);

			var image = created.Write();

			using var module = ModuleDefMD.Load(image);
			var written = CreatedModule.GetType(module).FindMethod("M")!;
			Assert.Equal(fat, HasFatExceptionClauses(image, written));
			var body = written.Body!;
			Assert.Equal(handlerCount, body.ExceptionHandlers.Count);
			body.UpdateInstructionOffsets();
			method.Body!.UpdateInstructionOffsets();
			for (int i = 0; i < handlerCount; i++) {
				var expected = method.Body.ExceptionHandlers[i];
				var actual = body.ExceptionHandlers[i];
				Assert.Equal(ExceptionHandlerType.Finally, actual.HandlerType);
				Assert.Equal((expected.TryStart!.Offset, expected.TryEnd!.Offset, expected.HandlerStart!.Offset, expected.HandlerEnd!.Offset),
					(actual.TryStart!.Offset, actual.TryEnd!.Offset, actual.HandlerStart!.Offset, actual.HandlerEnd!.Offset));
			}
			Assert.Equal((uint)nopsBefore, body.ExceptionHandlers[0].TryStart!.Offset);
			Assert.Equal((uint)tryLength, body.ExceptionHandlers[0].TryEnd!.Offset - body.ExceptionHandlers[0].TryStart!.Offset);
			Assert.Equal((uint)handlerLength, body.ExceptionHandlers[0].HandlerEnd!.Offset - body.ExceptionHandlers[0].HandlerStart!.Offset);
		}

		// The writer finds a branch target with Instruction.Offset if the instructions are sorted by it,
		// else with a dictionary. The offsets can be anything: they're only correct if the method was
		// read from a file and hasn't been changed.
		[Theory]
		[InlineData("zero")]
		[InlineData("correct")]
		[InlineData("sorted but wrong")]
		[InlineData("reversed")]
		[InlineData("pairs with the same offset")]
		[InlineData("one zero in the middle")]
		[InlineData("first two are swapped")]
		public void BranchTargetsAreFoundWhateverTheInstructionOffsetsAre(string offsets) {
			var created = new CreatedModule();
			var instructions = new Instruction[7];
			instructions[1] = OpCodes.Nop.ToInstruction();
			instructions[3] = OpCodes.Ldc_I4_0.ToInstruction();
			instructions[5] = OpCodes.Nop.ToInstruction();
			instructions[6] = OpCodes.Ret.ToInstruction();
			instructions[0] = OpCodes.Br.ToInstruction(instructions[3]);
			instructions[2] = OpCodes.Br.ToInstruction(instructions[6]);
			instructions[4] = OpCodes.Switch.ToInstruction(new[] { instructions[1], instructions[6], instructions[5] });
			var method = created.AddMethod("M", instructions);
			method.Body!.UpdateInstructionOffsets();
			for (int i = 0; i < instructions.Length; i++) {
				var instr = instructions[i];
				switch (offsets) {
				case "zero": instr.Offset = 0; break;
				case "correct": break;
				case "sorted but wrong": instr.Offset = (uint)i * 1000 + 5; break;
				case "reversed": instr.Offset = (uint)(instructions.Length - i); break;
				case "pairs with the same offset": instr.Offset = (uint)i / 2; break;
				case "one zero in the middle": if (i == 5) instr.Offset = 0; break;
				case "first two are swapped": if (i < 2) instr.Offset = i == 0 ? 5U : 0; break;
				default: throw new ArgumentException(offsets);
				}
			}

			var body = WriteAndReadBody(created, "M", out var module);
			using (module) {
				var read = body.Instructions;
				Assert.Equal(instructions.Select(a => a.OpCode.Code), read.Select(a => a.OpCode.Code));
				Assert.Same(read[3], read[0].Operand);
				Assert.Same(read[6], read[2].Operand);
				Assert.Equal([read[1], read[6], read[5]], Assert.IsType<Instruction[]>(read[4].Operand, exactMatch: false));
			}
		}

		[Fact]
		public void BranchToAnInstructionThatIsInTheMethodTwiceUsesTheLastOne() {
			var created = new CreatedModule();
			var nop = OpCodes.Nop.ToInstruction();
			created.AddMethod("M", OpCodes.Br.ToInstruction(nop), nop, OpCodes.Nop.ToInstruction(), nop, OpCodes.Ret.ToInstruction());

			var body = WriteAndReadBody(created, "M", out var module);
			using (module)
				Assert.Same(body.Instructions[3], body.Instructions[0].Operand);
		}

		// The writer reuses its instruction offset tables, but not the ones of a huge method
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void MethodsAfterAHugeMethodAreWritten(bool sortedOffsets) {
			var created = new CreatedModule();
			for (int methodIndex = 0; methodIndex < 4; methodIndex++) {
				int count = methodIndex == 1 ? 0x10000 + 100 : 10 + methodIndex;
				var instructions = new Instruction[count];
				for (int i = 1; i < count - 1; i++)
					instructions[i] = OpCodes.Nop.ToInstruction();
				instructions[count - 1] = OpCodes.Ret.ToInstruction();
				instructions[0] = OpCodes.Br.ToInstruction(instructions[count - 2 - methodIndex]);
				var method = created.AddMethod("M" + methodIndex, instructions);
				if (sortedOffsets)
					method.Body!.UpdateInstructionOffsets();
			}

			using var module = created.WriteAndRead();
			for (int methodIndex = 0; methodIndex < 4; methodIndex++) {
				var read = CreatedModule.GetType(module).FindMethod("M" + methodIndex)!.Body!.Instructions;
				Assert.Equal(methodIndex == 1 ? 0x10000 + 100 : 10 + methodIndex, read.Count);
				Assert.Same(read[read.Count - 2 - methodIndex], read[0].Operand);
			}
		}

		[Fact]
		public void BranchToAnInstructionThatIsNotInTheMethodIsAnError() {
			var created = new CreatedModule();
			created.AddMethod("M", OpCodes.Br.ToInstruction(OpCodes.Nop.ToInstruction()), OpCodes.Ret.ToInstruction());

			Assert.Throws<ModuleWriterException>(() => created.Write());
		}

		// Found by mutation testing: a branch to an instruction of a method that was written before (by the same
		// writer) wasn't tested; the offsets of the other method must be forgotten. The new instructions all
		// have offset 0, so the writer finds the offsets in a dictionary.
		[Fact]
		public void BranchToAnInstructionOfAMethodThatWasWrittenBeforeIsAnError() {
			var created = new CreatedModule();
			var otherMethodsNop = OpCodes.Nop.ToInstruction();
			created.AddMethod("First", OpCodes.Nop.ToInstruction(), otherMethodsNop, OpCodes.Ret.ToInstruction());
			created.AddMethod("Second", OpCodes.Br.ToInstruction(otherMethodsNop), OpCodes.Ret.ToInstruction());

			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains("Found some other method's instruction or a removed instruction", exception.Message, StringComparison.Ordinal);
			Assert.Contains("Second", exception.Message, StringComparison.Ordinal);
		}

		// The instructions of a method that can't be written: the operand isn't what the instruction needs
		static Instruction[] CreateInvalidInstructions(ModuleDef module, string what) {
			var ret = OpCodes.Ret.ToInstruction();
			var pop = OpCodes.Pop.ToInstruction();
			// A local that isn't a local of the method, with any index
			Local LocalWithIndex(int index) => new(module.CorLibTypes.Int32, null, index);
			switch (what) {
			case "ldc.i4 with a string": return [new Instruction(OpCodes.Ldc_I4, "text"), pop, ret];
			case "ldc.i8 with an int": return [new Instruction(OpCodes.Ldc_I8, 5), pop, ret];
			case "ldc.r4 with a double": return [new Instruction(OpCodes.Ldc_R4, 1.5), pop, ret];
			case "ldc.r8 with a float": return [new Instruction(OpCodes.Ldc_R8, 1.5f), pop, ret];
			case "ldloc with a number": return [new Instruction(OpCodes.Ldloc, 0), pop, ret];
			case "ldloc.s with a number": return [new Instruction(OpCodes.Ldloc_S, (byte)0), pop, ret];
			case "ldloc.s with local 256": return [new Instruction(OpCodes.Ldloc_S, LocalWithIndex(256)), pop, ret];
			case "ldloc with local 65536": return [new Instruction(OpCodes.Ldloc, LocalWithIndex(65536)), pop, ret];
			case "switch with one instruction": return [OpCodes.Ldc_I4_0.ToInstruction(), new Instruction(OpCodes.Switch, ret), ret];
			case "branch without a target": return [new Instruction(OpCodes.Br, null), ret];
			case "unaligned. with a string": return [new Instruction(OpCodes.Unaligned, "text"), OpCodes.Ldnull.ToInstruction(), OpCodes.Ldind_I4.ToInstruction(), pop, ret];
			case "opcode with an unknown operand type": return [new Instruction(new OpCode("bad", 0xF0, 0x01, (OperandType)99, FlowControl.Next, StackBehaviour.Push0, StackBehaviour.Pop0)), ret];
			case "jmp with a value on the stack": {
				var target = new MemberRefUser(module, "Target", MethodSig.CreateStatic(module.CorLibTypes.Void), module.CorLibTypes.Object.TypeDefOrRef);
				return [OpCodes.Ldnull.ToInstruction(), new Instruction(OpCodes.Jmp, target), ret];
			}
			case "short branch to an instruction that is 200 bytes away": {
				var instructions = new List<Instruction> { new(OpCodes.Br_S, ret) };
				instructions.AddRange(Enumerable.Range(0, 200).Select(a => OpCodes.Nop.ToInstruction()));
				instructions.Add(ret);
				return [.. instructions];
			}
			default: throw new ArgumentException(what);
			}
		}

		[Theory]
		[InlineData("ldc.i4 with a string", "Operand is not an Int32")]
		[InlineData("ldc.i8 with an int", "Operand is not an Int64")]
		[InlineData("ldc.r4 with a double", "Operand is not a Single")]
		[InlineData("ldc.r8 with a float", "Operand is not a Double")]
		[InlineData("ldloc with a number", "Operand is not a local/arg")]
		[InlineData("ldloc.s with a number", "Operand is not a local/arg")]
		[InlineData("ldloc.s with local 256", "Local/arg index doesn't fit in a Byte")]
		[InlineData("ldloc with local 65536", "Local/arg index doesn't fit in a UInt16")]
		[InlineData("switch with one instruction", "switch operand is not a list of instructions")]
		// The first error is that the size of the stack can't be calculated
		[InlineData("branch without a target", "Error calculating max stack value")]
		// The stack must be empty at a jmp
		[InlineData("jmp with a value on the stack", "Error calculating max stack value")]
		[InlineData("unaligned. with a string", "Operand is not a Byte or a SByte")]
		[InlineData("opcode with an unknown operand type", "Unknown operand type")]
		[InlineData("short branch to an instruction that is 200 bytes away", "Target instruction is too far away for a short branch")]
		public void InstructionWithAnOperandItCanNotHaveIsAnError(string what, string expectedError) {
			var created = new CreatedModule();
			created.AddMethod("M", CreateInvalidInstructions(created.Module, what));

			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains(expectedError, exception.Message, StringComparison.Ordinal);

			// With a logger that doesn't throw, the method is written with some other operand
			var stream = new MemoryStream();
			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = DummyLogger.NoThrowInstance });
			using var module = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(Code.Ret, CreatedModule.GetType(module).FindMethod("M")!.Body!.Instructions.Last().OpCode.Code);
		}

		sealed class RecordingLogger : ILogger {
			public readonly List<string> Warnings = [];

			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				var message = string.Format(CultureInfo.InvariantCulture, format, args);
				if (loggerEvent == LoggerEvent.Error)
					throw new ModuleWriterException(message);
				if (loggerEvent == LoggerEvent.Warning)
					Warnings.Add(message);
			}

			public bool IgnoresEvent(LoggerEvent loggerEvent) => false;
		}

		static readonly OpCode[] opCodesOfUnreadableOperands = [
			OpCodes.Call, OpCodes.Newobj, OpCodes.Ldsfld, OpCodes.Ldtoken, OpCodes.Newarr, OpCodes.Castclass, OpCodes.Calli, OpCodes.Ldloc,
			OpCodes.Ldloc_S, OpCodes.Ldarg, OpCodes.Ldarga_S, OpCodes.Br, OpCodes.Br_S, OpCodes.Beq, OpCodes.Beq_S, OpCodes.Leave_S, OpCodes.Switch,
		];
		public static TheoryData<Code> OpCodesOfUnreadableOperands => [.. opCodesOfUnreadableOperands.Select(a => a.Code)];

		static CreatedModule CreateIntMethod(params Instruction[] instructions) {
			var created = new CreatedModule();
			created.AddMethod("M", instructions).ReturnType = created.Module.CorLibTypes.Int32;
			return created;
		}

		// Obfuscators add code that is never executed and has invalid tokens, indexes and branches: the reader returns null.
		// It was an error, so the file couldn't be written.
		[Theory]
		[MemberData(nameof(OpCodesOfUnreadableOperands))]
		public void InstructionWithoutAnOperandIsAWarningIfItCanNotBeReached(Code code) {
			var created = CreateIntMethod(OpCodes.Ldc_I4_5.ToInstruction(), OpCodes.Ret.ToInstruction(), new Instruction(opCodesOfUnreadableOperands.Single(a => a.Code == code), null), OpCodes.Ldnull.ToInstruction(), OpCodes.Throw.ToInstruction());
			var logger = new RecordingLogger();
			var stream = new MemoryStream();
			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = logger });

			Assert.Contains("can't be reached", Assert.Single(logger.Warnings), StringComparison.Ordinal);
			using (var module = ModuleDefMD.Load(stream.ToArray())) {
				var body = CreatedModule.GetType(module).FindMethod("M")!.Body!;
				Assert.Equal([Code.Ldc_I4_5, Code.Ret, code, Code.Ldnull, Code.Throw], body.Instructions.Select(a => a.OpCode.Code).ToArray());
			}
			// The JIT checks the index of all ldarga instructions, also those that can't be reached: it also rejects the
			// method that was read
			if (code == Code.Ldarga_S)
				return;
			using var loaded = new LoadedAssembly(stream.ToArray());
			Assert.Equal(5, loaded.Assembly.GetType("Ns.Type")!.GetMethod("M")!.Invoke(null, null));
		}

		[Fact]
		public void SwitchWithAnInvalidTargetIsAWarningIfItCanNotBeReached() {
			var ret = OpCodes.Ret.ToInstruction();
			var created = CreateIntMethod(OpCodes.Ldc_I4_5.ToInstruction(), ret, new Instruction(OpCodes.Switch, new Instruction?[] { null, ret, null }), OpCodes.Ldnull.ToInstruction(), OpCodes.Throw.ToInstruction());
			var logger = new RecordingLogger();
			var stream = new MemoryStream();
			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = logger });

			Assert.Single(logger.Warnings);
			using (var module = ModuleDefMD.Load(stream.ToArray())) {
				var instructions = CreatedModule.GetType(module).FindMethod("M")!.Body!.Instructions;
				Assert.Equal([instructions[2], instructions[1], instructions[2]], Assert.IsType<Instruction[]>(instructions[2].Operand));
			}
			using var loaded = new LoadedAssembly(stream.ToArray());
			Assert.Equal(5, loaded.Assembly.GetType("Ns.Type")!.GetMethod("M")!.Invoke(null, null));
		}

		[Fact]
		public void OnlyOneWarningPerMethodWithInstructionsThatCanNotBeReached() {
			var created = new CreatedModule();
			for (int i = 0; i < 2; i++)
				created.AddMethod("M" + i, OpCodes.Ret.ToInstruction(), new Instruction(OpCodes.Ldsfld, null), new Instruction(OpCodes.Switch, new Instruction?[] { null }), new Instruction(OpCodes.Br, null));
			var logger = new RecordingLogger();
			created.Module.Write(new MemoryStream(), new ModuleWriterOptions(created.Module) { Logger = logger });

			Assert.Equal(2, logger.Warnings.Count);
		}

		// Every way to reach an instruction: it's still an error if it has no operand
		[Theory]
		[InlineData("fall through")]
		[InlineData("branch")]
		[InlineData("conditional branch")]
		[InlineData("switch")]
		[InlineData("handler")]
		[InlineData("filter")]
		[InlineData("handler of a try block that can't be reached")]
		public void InstructionWithoutAnOperandIsAnErrorIfItCanBeReached(string how) {
			var bad = new Instruction(OpCodes.Ldsfld, null);
			var ret = OpCodes.Ret.ToInstruction();
			Instruction[] end = [bad, OpCodes.Pop.ToInstruction(), ret];
			Instruction[] start = how switch {
				"fall through" => [OpCodes.Nop.ToInstruction()],
				"branch" => [OpCodes.Br.ToInstruction(bad), OpCodes.Ret.ToInstruction()],
				"conditional branch" => [OpCodes.Ldc_I4_0.ToInstruction(), OpCodes.Brtrue.ToInstruction(bad), OpCodes.Ret.ToInstruction()],
				"switch" => [OpCodes.Ldc_I4_0.ToInstruction(), OpCodes.Switch.ToInstruction(new[] { bad }), OpCodes.Ret.ToInstruction()],
				"handler of a try block that can't be reached" => [OpCodes.Ret.ToInstruction(), OpCodes.Nop.ToInstruction(), OpCodes.Ret.ToInstruction()],
				_ => [OpCodes.Nop.ToInstruction(), OpCodes.Ret.ToInstruction()],
			};
			var created = new CreatedModule();
			var body = created.AddMethod("M", [.. start, .. end]).Body!;
			body.KeepOldMaxStack = true;
			if (how == "filter")
				body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Filter) { TryStart = start[0], TryEnd = start[1], FilterStart = bad, HandlerStart = ret });
			else if (how.StartsWith("handler", StringComparison.Ordinal))
				body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally) { TryStart = start[start.Length - 2], TryEnd = start[start.Length - 1], HandlerStart = bad });

			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains("Instruction operand is null", exception.Message, StringComparison.Ordinal);
		}

		// ldtoken [.module Other.netmodule] in ilasm. .NET Framework loads it: it's the <Module> type of that module. The
		// operand was null, and the method couldn't be written.
		[Fact]
		public void OperandOfLdtokenCanBeAModuleRef() {
			var created = new CreatedModule();
			var moduleRef = new ModuleRefUser(created.Module, "Other.netmodule");
			created.AddMethod("M", OpCodes.Ldtoken.ToInstruction(moduleRef), OpCodes.Pop.ToInstruction(), OpCodes.Ret.ToInstruction());
			// Not the other instructions with a type operand
			created.AddMethod("Isinst", OpCodes.Ldnull.ToInstruction(), new Instruction(OpCodes.Isinst, moduleRef), OpCodes.Pop.ToInstruction(), OpCodes.Ret.ToInstruction());

			using var module = created.WriteAndRead();
			var type = CreatedModule.GetType(module);
			Assert.Null(type.FindMethod("Isinst")!.Body!.Instructions[1].Operand);
			type.Methods.Remove(type.FindMethod("Isinst")!);
			var stream = new MemoryStream();
			module.Write(stream);
			using var written = ModuleDefMD.Load(stream.ToArray());
			foreach (var m in new[] { module, written }) {
				var instruction = CreatedModule.GetType(m).FindMethod("M")!.Body!.Instructions[0];
				Assert.Equal("Other.netmodule", Assert.IsType<ModuleRef>(instruction.Operand, exactMatch: false).Name);
				Assert.Equal("IL_0000: ldtoken Other.netmodule", instruction.ToString());
				new MemberFinder().FindAll(m);
			}
		}

		// An experimental opcode (0xF0-0xFB followed by a byte) is written; one with an InlinePhi operand
		// has no operand bytes. The byte operand of unaligned. is written too (it can be a byte or an sbyte).
		[Fact]
		public void ExperimentalOpcodesAndAByteOperandAreWritten() {
			var created = new CreatedModule();
			var phi = new OpCode("phi", 0xF0, 0x01, OperandType.InlinePhi, FlowControl.Phi, StackBehaviour.Push0, StackBehaviour.Pop0);
			created.AddMethod("M", new Instruction(phi), OpCodes.Ldnull.ToInstruction(), new Instruction(OpCodes.Unaligned, (byte)2), OpCodes.Ldind_I4.ToInstruction(), OpCodes.Pop.ToInstruction(), OpCodes.Ret.ToInstruction());

			var data = created.Write();
			using var module = ModuleDefMD.Load(data);
			var method = CreatedModule.GetType(module).FindMethod("M")!;
			var reader = module.Metadata.PEImage.CreateReader(method.RVA);
			Assert.Equal(1 + 8, reader.ReadByte() >> 2);
			Assert.Equal(new byte[] { 0xF0, 0x01, 0x14, 0xFE, 0x12, 0x02, 0x4A, 0x26, 0x2A }, reader.ReadBytes(9));
		}

		// A two-byte opcode must be 0xF0-0xFB or 0xFE followed by a byte. Another one is an error; if errors are
		// ignored it's written as two nops. Fixed in this commit: it was written as one nop, so the instructions
		// after it were one byte before their offsets (a branch to them went to the wrong instruction).
		[Fact]
		public void UnknownOpcodeIsAnError() {
			var created = new CreatedModule();
			var bad = new OpCode("bad", 0xFD, 0x00, OperandType.InlineNone, FlowControl.Next, StackBehaviour.Push0, StackBehaviour.Pop0);
			created.AddMethod("M", new Instruction(bad), OpCodes.Ret.ToInstruction());
			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains("Unknown instruction", exception.Message, StringComparison.Ordinal);

			var stream = new MemoryStream();
			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = DummyLogger.NoThrowInstance });
			using var module = ModuleDefMD.Load(stream.ToArray());
			var codes = CreatedModule.GetType(module).FindMethod("M")!.Body!.Instructions.Select(a => a.OpCode.Code).ToArray();
			Assert.Equal([Code.Nop, Code.Nop, Code.Ret], codes);
		}

		// The max stack is a 16-bit value in the fat header; a bigger value is an error and is written as 0xFFFF
		[Fact]
		public void MaxStackThatDoesNotFitIn16BitsIsAnError() {
			var created = new CreatedModule();
			var instructions = new List<Instruction>();
			for (int i = 0; i < 0x10000; i++)
				instructions.Add(OpCodes.Ldnull.ToInstruction());
			for (int i = 0; i < 0x10000; i++)
				instructions.Add(OpCodes.Pop.ToInstruction());
			instructions.Add(OpCodes.Ret.ToInstruction());
			created.AddMethod("M", [.. instructions]);

			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains("MaxStack is too big", exception.Message, StringComparison.Ordinal);

			var stream = new MemoryStream();
			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = DummyLogger.NoThrowInstance });
			using var module = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(0xFFFF, CreatedModule.GetType(module).FindMethod("M")!.Body!.MaxStack);
		}

		// A try block or a handler block that ends before it starts is an error (the length would be negative)
		[Theory]
		[InlineData(false, "Exception handler: TryEnd <= TryStart")]
		[InlineData(true, "Exception handler: HandlerEnd <= HandlerStart")]
		public void ExceptionHandlerThatEndsBeforeItStartsIsAnError(bool reverseHandler, string expectedError) {
			var created = new CreatedModule();
			AddMethodWithHandler(created, out var handler);
			if (reverseHandler)
				(handler.HandlerStart, handler.HandlerEnd) = (handler.HandlerEnd, handler.HandlerStart);
			else
				(handler.TryStart, handler.TryEnd) = (handler.TryEnd, handler.TryStart);

			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains(expectedError, exception.Message, StringComparison.Ordinal);
		}

		// A filter must start somewhere: a null FilterStart would be written as the end of the method
		[Fact]
		public void FilterWithoutAStartIsAnError() {
			var created = new CreatedModule();
			AddMethodWithHandler(created, out var handler);
			handler.HandlerType = ExceptionHandlerType.Filter;
			handler.FilterStart = null;

			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains("Exception handler: FilterStart is null", exception.Message, StringComparison.Ordinal);
		}

		// The operand of an instruction can be a signature: it's written as a row of the StandAloneSig table.
		// A method signature is the one of a calli instruction, a field signature is only used by obfuscated code:
		// dnlib reads no operand for it.
		[Theory]
		[InlineData(false, false)]
		[InlineData(true, false)]
		[InlineData(false, true)]
		[InlineData(true, true)]
		public void SignatureOperandIsARowOfTheStandAloneSigTable(bool isFieldSignature, bool preserveTokens) {
			var created = new CreatedModule();
			var types = created.Module.CorLibTypes;
			CallingConventionSig signature = isFieldSignature ? new FieldSig(types.String) : MethodSig.CreateStatic(types.Int32, types.String);
			created.AddMethod("Method", OpCodes.Ldnull.ToInstruction(), OpCodes.Ldnull.ToInstruction(), new Instruction(OpCodes.Calli, signature), OpCodes.Pop.ToInstruction(), OpCodes.Ret.ToInstruction());
			var stream = new MemoryStream();
			var options = new ModuleWriterOptions(created.Module);
			if (preserveTokens)
				options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;

			created.Module.Write(stream, options);

			using var module = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(1U, module.TablesStream.StandAloneSigTable.Rows);
			var standAloneSig = module.ResolveStandAloneSig(1)!;
			Assert.Equal(isFieldSignature ? "System.String" : "System.Int32 (System.String)", isFieldSignature ? (standAloneSig.Signature as FieldSig)?.Type?.FullName : standAloneSig.MethodSig?.ToString());
			var instruction = CreatedModule.GetType(module).FindMethod("Method")!.Body!.Instructions[2];
			// The operand of the instruction is the signature of that row if it's a method signature
			if (isFieldSignature)
				Assert.Null(instruction.Operand);
			else
				Assert.True(new SigComparer().Equals(signature, instruction.Operand as CallingConventionSig), $"The operand is {instruction.Operand}");
		}

		// The no. prefix (FE 19) has two forms: ECMA-335's with a 1-byte operand (OpCodes.No, what Mono reads) and the
		// CLR's without an operand (OpCodes.NoWithoutOperand, what a module is read with by default). The writer writes
		// both, and each is read again by the reader that reads that form.
		//
		// Fixed in this commit: Instruction.Create(OpCodes.No, byte) threw "Opcode does not have a byte operand".
		[Fact]
		public void BothFormsOfTheNoPrefixAreWritten() {
			Assert.Throws<ArgumentException>(() => Instruction.Create(OpCodes.NoWithoutOperand, (byte)1));
			Assert.Throws<ArgumentException>(() => Instruction.Create(OpCodes.Ldc_I4_S, (byte)1));
			Assert.Equal((byte)2, Instruction.Create(OpCodes.Unaligned, (byte)2).Operand);
			var created = new CreatedModule();
			// Not reachable: the CLR doesn't allow the prefix in code that can run
			var ret = OpCodes.Ret.ToInstruction();
			created.AddMethod("WithOperand", OpCodes.Br_S.ToInstruction(ret), Instruction.Create(OpCodes.No, (byte)0x1F), OpCodes.Nop.ToInstruction(), ret);
			ret = OpCodes.Ret.ToInstruction();
			created.AddMethod("WithoutOperand", OpCodes.Br_S.ToInstruction(ret), OpCodes.NoWithoutOperand.ToInstruction(), OpCodes.Nop.ToInstruction(), ret);
			var stream = new MemoryStream();
			created.Module.Write(stream);
			var image = stream.ToArray();

			static string Read(ModuleDefMD module, string name) => string.Join("; ", CreatedModule.GetType(module).FindMethod(name)!.Body!.Instructions);
			using (var module = ModuleDefMD.Load(image)) {
				Assert.Equal("IL_0000: br.s IL_0005; IL_0002: no.; IL_0004: nop; IL_0005: ret", Read(module, "WithoutOperand"));
				Assert.Same(OpCodes.NoWithoutOperand, CreatedModule.GetType(module).FindMethod("WithoutOperand")!.Body!.Instructions[1].OpCode);
				// The operand byte (1F = ldc.i4.s) is the next instruction for this reader
				Assert.Equal("IL_0000: br.s IL_0006; IL_0002: no.; IL_0004: ldc.i4.s 0; IL_0006: ret", Read(module, "WithOperand"));
			}
			using (var module = ModuleDefMD.Load(image, new ModuleCreationOptions(CLRRuntimeReaderKind.Mono))) {
				Assert.Equal("IL_0000: br.s IL_0006; IL_0002: no. 31; IL_0005: nop; IL_0006: ret", Read(module, "WithOperand"));
				Assert.Same(OpCodes.No, CreatedModule.GetType(module).FindMethod("WithOperand")!.Body!.Instructions[1].OpCode);

				// A module that was read like that is written with the operand again
				var stream2 = new MemoryStream();
				module.Write(stream2);
				using var module2 = ModuleDefMD.Load(stream2.ToArray(), new ModuleCreationOptions(CLRRuntimeReaderKind.Mono));
				Assert.Equal("IL_0000: br.s IL_0006; IL_0002: no. 31; IL_0005: nop; IL_0006: ret", Read(module2, "WithOperand"));
			}
		}

		// The end of a block is before its start (eg. the user removed the instruction, its offset is 0): an error. If it's ignored,
		// the length wraps around. It was an OverflowException in a checked build.
		[Theory, InlineData(false), InlineData(true)]
		public void ExceptionHandlerThatEndsBeforeItsStart(bool isTry) {
			var created = new CreatedModule();
			AddMethodWithHandler(created, out var handler);
			if (isTry)
				handler.TryEnd = OpCodes.Nop.ToInstruction();
			else
				handler.HandlerEnd = OpCodes.Nop.ToInstruction();

			Assert.Throws<ModuleWriterException>(() => created.Write());
			var stream = new MemoryStream();
			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = DummyLogger.NoThrowInstance });
			using var module = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(5, CreatedModule.GetType(module).FindMethod("M")!.Body!.Instructions.Count);
		}
	}
}
