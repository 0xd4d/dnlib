// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.IO;
using dnlib.TestUtils;
using dnlib.TestUtils.Dumping;
using dnlib.Tests.Reading;
using dnlib.Tests.Writer;
using Xunit;

namespace dnlib.Tests.Emit {
	/// <summary>
	/// Reads method bodies from bytes that the tests create: the header (tiny or fat), the IL code and the
	/// exception handler table. The cases are the ones a compiler doesn't create but the CLR reads.
	/// </summary>
	public class MethodBodyReaderTests {
		// Any module: the test bodies have no tokens except the ones that are meant to be invalid
		static readonly Lazy<ModuleDefMD> module = new(() => ModuleDefMD.Load(CSharpCompiler.Compile("public class C { }").Image));

		const byte nop = 0x00;
		const byte ret = 0x2A;
		static readonly byte[] sixNopsAndRet = [nop, nop, nop, nop, nop, nop, ret];

		static CilBody Read(byte[] body, MethodBodyReaderOptions options = MethodBodyReaderOptions.None, uint startOffset = 0) {
			var reader = ByteArrayDataReaderFactory.CreateReader(body);
			reader.Position = startOffset;
			return MethodBodyReader.CreateCilBody(module.Value, reader, null, [], new GenericParamContext(), null, options);
		}

		static readonly Lazy<ModuleDefMD> monoModule = new(() => ModuleDefMD.Load(CSharpCompiler.Compile("public class C { }").Image, new ModuleCreationOptions(CLRRuntimeReaderKind.Mono)));

		static CilBody ReadLikeMono(byte[] body) =>
			MethodBodyReader.CreateCilBody(monoModule.Value, ByteArrayDataReaderFactory.CreateReader(body), null, [], new GenericParamContext(), null, MethodBodyReaderOptions.None);

		static byte[] Concat(params byte[][] parts) => [.. parts.SelectMany(a => a)];

		static byte[] UInt16(int value) => LittleEndian.GetBytes((ushort)value);
		static byte[] UInt32(uint value) => LittleEndian.GetBytes(value);

		// A fat header: flags and the header's size in dwords (in the 4 high bits), max stack, code size and
		// the token of the locals' signature
		static byte[] FatHeader(int codeSize, int headerDwords = 3, bool hasMoreSections = false, bool initLocals = false, int maxStack = 5) {
			const int fatFormat = 3, moreSections = 8, initLocalsFlag = 0x10;
			int flags = fatFormat | (hasMoreSections ? moreSections : 0) | (initLocals ? initLocalsFlag : 0) | (headerDwords << 12);
			return Concat(UInt16(flags), UInt16(maxStack), UInt32((uint)codeSize), UInt32(0));
		}

		// The code is followed by zeros up to the next multiple of 4, then by the exception handler table
		static byte[] FatBodyWithHandlers(byte[] code, byte[] handlerTable) {
			var header = FatHeader(code.Length, hasMoreSections: true);
			int padding = (4 - (header.Length + code.Length) % 4) % 4;
			return Concat(header, code, new byte[padding], handlerTable);
		}

		// A fat exception handler table: its kind, its size in 3 bytes, and 24 bytes for every handler
		static byte[] FatHandlerTable(uint sizeInHeader, params byte[][] handlers) {
			const uint exceptionTable = 1, fatFormat = 0x40;
			return Concat(UInt32(exceptionTable | fatFormat | (sizeInHeader << 8)), Concat(handlers));
		}

		static byte[] FatHandler(ExceptionHandlerType type, uint tryStart, uint tryLength, uint handlerStart, uint handlerLength, uint tokenOrFilterStart = 0) =>
			Concat(UInt32((uint)type), UInt32(tryStart), UInt32(tryLength), UInt32(handlerStart), UInt32(handlerLength), UInt32(tokenOrFilterStart));

		// A small exception handler table: its kind, its size in 1 byte, 2 unused bytes, and 12 bytes for every handler
		static byte[] SmallHandlerTable(params byte[][] handlers) {
			const byte exceptionTable = 1;
			return Concat([exceptionTable, (byte)(4 + 12 * handlers.Length), 0, 0], Concat(handlers));
		}

		static byte[] SmallHandler(ExceptionHandlerType type, int tryStart, byte tryLength, int handlerStart, byte handlerLength, uint tokenOrFilterStart = 0) =>
			Concat(UInt16((int)type), UInt16(tryStart), [tryLength], UInt16(handlerStart), [handlerLength], UInt32(tokenOrFilterStart));

		[Fact]
		public void TinyHeader() {
			// A tiny header is one byte: the code size and the 2 bits that say it's tiny
			const int tinyFormat = 2;
			var body = Read([(2 << 2) | tinyFormat, nop, ret]);

			Assert.Equal(new[] { OpCodes.Nop, OpCodes.Ret }, body.Instructions.Select(a => a.OpCode));
			Assert.Equal(8, body.MaxStack);
			Assert.Empty(body.Variables);
			Assert.Empty(body.ExceptionHandlers);
		}

		[Fact]
		public void FatHeaderWithoutExceptionHandlers() {
			var body = Read(Concat(FatHeader(2, initLocals: true, maxStack: 3), [nop, ret]));

			Assert.Equal(new[] { OpCodes.Nop, OpCodes.Ret }, body.Instructions.Select(a => a.OpCode));
			Assert.Equal(3, body.MaxStack);
			Assert.True(body.InitLocals);
		}

		[Fact]
		public void FatExceptionHandlers() {
			var body = Read(FatBodyWithHandlers(sixNopsAndRet, FatHandlerTable(4 + 2 * 24,
				FatHandler(ExceptionHandlerType.Finally, 0, 2, 2, 2),
				FatHandler(ExceptionHandlerType.Filter, 0, 1, 3, 2, tokenOrFilterStart: 1))));

			var instructions = body.Instructions;
			Assert.Equal(7, instructions.Count);
			Assert.Equal(2, body.ExceptionHandlers.Count);
			var finallyHandler = body.ExceptionHandlers[0];
			Assert.Equal(ExceptionHandlerType.Finally, finallyHandler.HandlerType);
			Assert.Same(instructions[0], finallyHandler.TryStart);
			Assert.Same(instructions[2], finallyHandler.TryEnd);
			Assert.Same(instructions[2], finallyHandler.HandlerStart);
			Assert.Same(instructions[4], finallyHandler.HandlerEnd);
			var filterHandler = body.ExceptionHandlers[1];
			Assert.Equal(ExceptionHandlerType.Filter, filterHandler.HandlerType);
			Assert.Same(instructions[1], filterHandler.FilterStart);
			Assert.Same(instructions[3], filterHandler.HandlerStart);
			Assert.Same(instructions[5], filterHandler.HandlerEnd);
		}

		[Fact]
		public void SmallExceptionHandlers() {
			var header = FatHeader(sixNopsAndRet.Length, hasMoreSections: true);
			var table = SmallHandlerTable(
				SmallHandler(ExceptionHandlerType.Fault, 0, 2, 2, 2),
				SmallHandler(ExceptionHandlerType.Filter, 0, 1, 3, 2, tokenOrFilterStart: 1));
			var body = Read(Concat(header, sixNopsAndRet, new byte[1], table));

			var instructions = body.Instructions;
			Assert.Equal(2, body.ExceptionHandlers.Count);
			Assert.Equal(ExceptionHandlerType.Fault, body.ExceptionHandlers[0].HandlerType);
			Assert.Same(instructions[4], body.ExceptionHandlers[0].HandlerEnd);
			Assert.Same(instructions[1], body.ExceptionHandlers[1].FilterStart);
		}

		// A handler that ends at the end of the code has no end instruction
		[Fact]
		public void HandlerThatEndsAtTheEndOfTheCodeHasANullEnd() {
			var body = Read(FatBodyWithHandlers(sixNopsAndRet, FatHandlerTable(4 + 24, FatHandler(ExceptionHandlerType.Finally, 0, 2, 2, 5))));

			var handler = Assert.Single(body.ExceptionHandlers);
			Assert.Same(body.Instructions[2], handler.HandlerStart);
			Assert.Null(handler.HandlerEnd);
		}

		// An end offset after the code isn't the end of the method: the handler would cover code that it doesn't cover in
		// the file. The JIT rejects it, and like the other invalid handlers, it's left out.
		[Theory]
		// The handler ends after the code (offset 9, the code ends at 8)
		[InlineData(0, 1, 6, 3, false, 0)]
		[InlineData(0, 1, 6, 3, true, 0)]
		// The handler ends at the end of the code: it's valid
		[InlineData(0, 1, 6, 2, false, 1)]
		[InlineData(0, 1, 6, 2, true, 1)]
		public void HandlerThatEndsAfterTheCodeIsLeftOut(uint tryStart, uint tryLength, uint handlerStart, uint handlerLength, bool small, int expectedHandlers) {
			var body = ReadHandler(tryStart, tryLength, handlerStart, handlerLength, small);

			Assert.Equal(4, body.Instructions.Count);
			Assert.Equal(expectedHandlers, body.ExceptionHandlers.Count);
		}

		// nop (offset 0), ldc.i4 1 (5 bytes: offsets 1-5), pop (6), ret (7)
		static CilBody ReadHandler(uint tryStart, uint tryLength, uint handlerStart, uint handlerLength, bool small) {
			byte[] code = [nop, 0x20, 1, 0, 0, 0, 0x26, ret];
			var table = small ?
				SmallHandlerTable(SmallHandler(ExceptionHandlerType.Finally, (int)tryStart, (byte)tryLength, (int)handlerStart, (byte)handlerLength)) :
				FatHandlerTable(4 + 24, FatHandler(ExceptionHandlerType.Finally, tryStart, tryLength, handlerStart, handlerLength));
			return Read(FatBodyWithHandlers(code, table));
		}

		// .NET Framework's old 64-bit JIT (JIT64) runs a method with an end inside an instruction: it's the end of that
		// instruction, not the end of the method. All other JITs reject the method.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void EndInsideAnInstructionIsTheEndOfTheInstruction(bool small) {
			var body = ReadHandler(1, 3, 0, 1, small);
			Assert.Same(body.Instructions[2], Assert.Single(body.ExceptionHandlers).TryEnd);

			body = ReadHandler(0, 1, 1, 1, small);
			Assert.Same(body.Instructions[2], Assert.Single(body.ExceptionHandlers).HandlerEnd);

			// The last instruction: ldc.i4 (offsets 1-5)
			var table = small ? SmallHandlerTable(SmallHandler(ExceptionHandlerType.Finally, 0, 1, 1, 4)) : FatHandlerTable(4 + 24, FatHandler(ExceptionHandlerType.Finally, 0, 1, 1, 4));
			body = Read(FatBodyWithHandlers([nop, 0x20, 1, 0, 0, 0], table));
			Assert.Null(Assert.Single(body.ExceptionHandlers).HandlerEnd);
		}

		// Such a handler is left out if the module couldn't be written because of it: it has no catch type, or its try block
		// starts with a value on the stack
		[Fact]
		public void HandlerThatEndsInsideAnInstructionIsLeftOutIfItCanNotBeWritten() {
			// nop; ldc.i4 1; pop; ret
			byte[] code = [nop, 0x20, 1, 0, 0, 0, 0x26, ret];
			CilBody ReadWithHandler(byte[] handler) => Read(FatBodyWithHandlers(code, FatHandlerTable(4 + 24, handler)));

			Assert.Empty(ReadWithHandler(FatHandler(ExceptionHandlerType.Catch, 0, 1, 1, 2)).ExceptionHandlers);
			Assert.Empty(ReadWithHandler(FatHandler(ExceptionHandlerType.Finally, 6, 1, 0, 2)).ExceptionHandlers);
			// It's not left out if its end is an instruction
			Assert.Single(ReadWithHandler(FatHandler(ExceptionHandlerType.Catch, 0, 1, 1, 5)).ExceptionHandlers);
			Assert.Single(ReadWithHandler(FatHandler(ExceptionHandlerType.Finally, 6, 1, 0, 1)).ExceptionHandlers);
		}

		// Only the handler that is the reason is left out
		[Fact]
		public void InvalidHandlerThatEndsInsideAnInstructionDoesNotRemoveTheOtherOnes() {
			// nop; ldc.i4 1; pop; ret
			byte[] code = [nop, 0x20, 1, 0, 0, 0, 0x26, ret];
			var good = FatHandler(ExceptionHandlerType.Finally, 0, 1, 1, 2);
			var bad = FatHandler(ExceptionHandlerType.Finally, 6, 1, 0, 2);

			foreach (var handlers in new[] { new[] { good, bad }, [bad, good], [bad, good, bad, good] }) {
				var body = Read(FatBodyWithHandlers(code, FatHandlerTable((uint)(4 + 24 * handlers.Length), handlers)));

				Assert.Equal(handlers.Count(a => a == good), body.ExceptionHandlers.Count);
				Assert.All(body.ExceptionHandlers, a => {
					Assert.Same(body.Instructions[0], a.TryStart);
					Assert.Same(body.Instructions[2], a.HandlerEnd);
				});
			}
		}

		// The catch type is a TypeSpec that can't be written: the handler is left out if its end is inside an instruction.
		// It's not left out if the end is an instruction: that is an error like before.
		[Theory]
		// An unknown element type
		[InlineData(new byte[] { 0x40 }, false)]
		// class, invalid token
		[InlineData(new byte[] { 0x12, 0xDF, 0xFF, 0xFF, 0xFC }, false)]
		// class[], invalid token
		[InlineData(new byte[] { 0x1D, 0x12, 0xDF, 0xFF, 0xFF, 0xFC }, false)]
		// fnptr, vararg, void (int, ..., invalid type)
		[InlineData(new byte[] { 0x1B, 5, 2, 1, 8, 0x41, 0x12, 0xDF, 0xFF, 0xFF, 0xFC }, false)]
		// cmod_opt TypeSpec 1 (itself) int
		[InlineData(new byte[] { 0x20, 6, 8 }, false)]
		[InlineData(new byte[] { 0x1D, 8 }, true)]
		public void HandlerThatEndsInsideAnInstructionIsLeftOutIfItsCatchTypeCanNotBeWritten(byte[] typeSpec, bool isValid) {
			using var module = CreateModuleWithTypeSpec(typeSpec);
			var method = module.Find("C", isReflectionName: true)!.FindMethod("M")!;
			// nop; ldc.i4 1; pop; ret
			byte[] code = [nop, 0x20, 1, 0, 0, 0, 0x26, ret];
			var data = FatBodyWithHandlers(code, FatHandlerTable(4 + 24, FatHandler(ExceptionHandlerType.Catch, 0, 1, 6, 1, 0x1B000001)));
			Assert.Single(ReadBody().ExceptionHandlers);

			// The try block now ends inside the ldc.i4
			data = FatBodyWithHandlers(code, FatHandlerTable(4 + 24, FatHandler(ExceptionHandlerType.Catch, 0, 2, 6, 1, 0x1B000001)));
			method.Body = ReadBody();
			Assert.Equal(isValid ? 1 : 0, method.Body.ExceptionHandlers.Count);
			module.Write(new MemoryStream());

			CilBody ReadBody() => MethodBodyReader.CreateCilBody(module, ByteArrayDataReaderFactory.CreateReader(data), method);
		}

		// The locals are ignored if they can't be written, like before
		[Theory]
		[InlineData(new byte[] { 7, 1, 8 }, 1)]
		// fnptr, vararg, void (int, ..., int)
		[InlineData(new byte[] { 7, 1, 0x1B, 5, 2, 1, 8, 0x41, 8 }, 1)]
		// fnptr, vararg, void (int, ..., invalid type)
		[InlineData(new byte[] { 7, 1, 0x1B, 5, 2, 1, 8, 0x41, 0x12, 0xDF, 0xFF, 0xFF, 0xFC }, 0)]
		// fnptr, void (invalid type)
		[InlineData(new byte[] { 7, 1, 0x1B, 0, 1, 1, 0x12, 0xDF, 0xFF, 0xFF, 0xFC }, 0)]
		// Unknown element type, cmod_opt with an invalid type, internal type (a pointer)
		[InlineData(new byte[] { 7, 1, 0x40 }, 0)]
		[InlineData(new byte[] { 7, 1, 0x20, 0xDF, 0xFF, 0xFF, 0xFC, 8 }, 0)]
		[InlineData(new byte[] { 7, 1, 0x21, 1, 2, 3, 4, 5, 6, 7, 8 }, 0)]
		public void LocalsOfATypeSpecTokenAreIgnoredIfTheyCanNotBeWritten(byte[] typeSpec, int expectedLocals) {
			using var module = CreateModuleWithTypeSpec(typeSpec);
			var method = module.Find("C", isReflectionName: true)!.FindMethod("M")!;
			var data = Concat(FatHeader(1), [ret]);
			LittleEndian.GetBytes(0x1B000001U).CopyTo(data, 8);
			method.Body = MethodBodyReader.CreateCilBody(module, ByteArrayDataReaderFactory.CreateReader(data), method);

			Assert.Equal(expectedLocals, method.Body.Variables.Count);
			module.Write(new MemoryStream());
		}

		// A module with one TypeSpec row and the method C.M
		static ModuleDefMD CreateModuleWithTypeSpec(byte[] signature) {
			var image = ClrReaderComparison.CreateBaseImage(@"
public class G<T> { public static int F; }
public class C { public static void M() { G<int>.F = 1; } }");
			var patcher = new MetadataPatcher(image);
			Assert.Equal(1U, patcher.GetRowCount(Table.TypeSpec));
			int heapLength = new MetadataBlock(image).GetStream("#Blob").Data.Length;
			var block = new MetadataBlock(patcher.SetCell(Table.TypeSpec, 1, "Signature", (uint)heapLength).ToArray());
			block.RemoveStream(ClrReaderComparison.PaddingStreamName);
			var heap = block.GetStream("#Blob");
			heap.Data = [.. heap.Data, (byte)signature.Length, .. signature];
			return ModuleDefMD.Load(block.Write());
		}

		// A catch handler whose token isn't a type has no catch type
		[Fact]
		public void CatchHandlerWithAnInvalidTypeToken() {
			var body = Read(FatBodyWithHandlers(sixNopsAndRet, FatHandlerTable(4 + 24, FatHandler(ExceptionHandlerType.Catch, 0, 2, 2, 2, tokenOrFilterStart: 0x02FFFFFF))));

			var handler = Assert.Single(body.ExceptionHandlers);
			Assert.Equal(ExceptionHandlerType.Catch, handler.HandlerType);
			Assert.Null(handler.CatchType);
		}

		// Fixed in 1e6f772f: the number of handlers is the table's size / 24, and the CLR only uses the low
		// 16 bits of that number. 0x10001 handlers are 1 handler.
		[Fact]
		public void OnlyTheLow16BitsOfTheHandlerCountAreUsed() {
			uint sizeOf0x10001Handlers = 4 + 0x10001 * 24;
			var body = Read(FatBodyWithHandlers(sixNopsAndRet, FatHandlerTable(sizeOf0x10001Handlers, FatHandler(ExceptionHandlerType.Finally, 0, 2, 2, 2))));

			Assert.Single(body.ExceptionHandlers);
			Assert.Equal(7, body.Instructions.Count);
		}

		// Fixed in 2a25d94e: the reader threw InvalidMethodException. Now it's like every other method body that
		// can't be read: the body is empty.
		[Fact]
		public void HandlerTableWithMoreHandlersThanTheDataHasIsAnEmptyBody() {
			var tableOfThreeHandlersWithTwo = FatHandlerTable(4 + 3 * 24,
				FatHandler(ExceptionHandlerType.Finally, 0, 2, 2, 2),
				FatHandler(ExceptionHandlerType.Fault, 0, 1, 3, 2));
			var body = Read(FatBodyWithHandlers(sixNopsAndRet, tableOfThreeHandlersWithTwo));

			Assert.Empty(body.Instructions);
			Assert.Empty(body.ExceptionHandlers);
		}

		// Fixed in 124487e6: a fat header with a size of less than 3 dwords. The CLR rejects it in a file but
		// reads it if the IL comes from somewhere else (eg. a profiler): the code starts inside the 12 bytes of
		// the header, and there's no exception handler table. dnlib reads it by default.
		[Fact]
		public void CodeCanStartInsideTheFatHeader() {
			// The header says it's 2 dwords (8 bytes), so the 2 bytes of code are where the locals' token would be
			var bytes = Concat([.. FatHeader(2, headerDwords: 2, hasMoreSections: true).Take(8)], [nop, ret, 0, 0]);

			var body = Read(bytes);
			Assert.Equal(new[] { OpCodes.Nop, OpCodes.Ret }, body.Instructions.Select(a => a.OpCode));
			Assert.Empty(body.ExceptionHandlers);

			var rejected = Read(bytes, MethodBodyReaderOptions.DontAllowCodeInsideFatHeader);
			Assert.Empty(rejected.Instructions);
		}

		// Fixed in 124487e6: a fat header must start at an offset that's a multiple of 4. The 32-bit CLR and
		// Mono read it anyway, and so does dnlib by default.
		[Fact]
		public void FatHeaderThatIsNotAlignedIsRead() {
			var bytes = Concat(new byte[1], FatHeader(2), [nop, ret]);

			var body = Read(bytes, startOffset: 1);
			Assert.Equal(new[] { OpCodes.Nop, OpCodes.Ret }, body.Instructions.Select(a => a.OpCode));

			var rejected = Read(bytes, MethodBodyReaderOptions.DontAllowUnalignedFatHeader, startOffset: 1);
			Assert.Empty(rejected.Instructions);
		}

		[Fact]
		public void BodyWithMoreCodeThanDataIsEmpty() {
			var body = Read(Concat(FatHeader(100), [nop, ret]));

			Assert.Empty(body.Instructions);
		}

		[Fact]
		public void UnknownHeaderFormatIsAnEmptyBody() {
			// The 2 low bits are 0 or 1: neither tiny nor fat
			Assert.Empty(Read([0x00, nop, ret]).Instructions);
			Assert.Empty(Read([0x01, nop, ret]).Instructions);
			Assert.Empty(Read([]).Instructions);
		}

		// Fixed in e36ac476: the operand of calli is a StandAloneSig row. The CLR reads its signature as a
		// method signature even if the first byte says it's something else (here: a field signature), dnlib
		// returned null and wrote an invalid token.
		[Fact]
		public void CalliSignatureWithAnotherCallingConventionIsReadAsAMethodSignature() {
			var created = new CreatedModule();
			var int64 = created.Module.CorLibTypes.Int64;
			var signature = MethodSig.CreateStatic(int64, int64, int64, int64);
			created.AddMethod("Method",
				OpCodes.Ldc_I8.ToInstruction(1L),
				OpCodes.Ldc_I8.ToInstruction(2L),
				OpCodes.Ldc_I8.ToInstruction(3L),
				// The address of the function that's called. This code is only read, it never runs.
				OpCodes.Ldc_I4_0.ToInstruction(),
				OpCodes.Conv_I.ToInstruction(),
				OpCodes.Calli.ToInstruction(signature),
				OpCodes.Pop.ToInstruction(),
				OpCodes.Ret.ToInstruction());
			var image = created.Write();

			// The signature in the #Blob heap: its length, the calling convention (0 = default), 3 parameters,
			// then the return type and the parameter types (0x0A = int64)
			var signatureBlob = new byte[] { 6, 0, 3, 0x0A, 0x0A, 0x0A, 0x0A };
			int offset = FindOnlyMatch(image, signatureBlob);
			const byte fieldCallingConvention = 6;
			image[offset + 1] = fieldCallingConvention;

			using var module = ModuleDefMD.Load(image);
			var method = CreatedModule.GetType(module).FindMethod("Method")!;
			var calli = method.Body!.Instructions.Single(a => a.OpCode == OpCodes.Calli);
			var operand = Assert.IsType<MethodSig>(calli.Operand);
			Assert.Equal(3, operand.Params.Count);
			Assert.Equal(ElementType.I8, operand.RetType.ElementType);
		}

		// FE 19 is the no. prefix with a 1-byte operand in ECMA-335 and Mono, but an unused opcode without an operand in the
		// CLR. The JIT rejects a method that can reach it, but it decodes code that isn't reachable: the instructions after it
		// were read from the wrong offset.
		[Theory]
		[InlineData(CLRRuntimeReaderKind.CLR)]
		[InlineData(CLRRuntimeReaderKind.Mono)]
		public void NoPrefixHasNoOperandInTheClr(CLRRuntimeReaderKind runtime) {
			var image = CSharpCompiler.Compile("public static class C { public static int M() => 0x11223344; }").Image;
			// A tiny header (6 bytes), ldc.i4 and ret -> br.s to the ldc.i4.s after FE 19, ldc.i4.s 77, ret (7 bytes)
			int offset = FindOnlyMatch(image, [6 << 2 | 2, 0x20, 0x44, 0x33, 0x22, 0x11, 0x2A]);
			Assert.Equal(0, image[offset + 7]);
			new byte[] { 7 << 2 | 2, 0x2B, 2, 0xFE, 0x19, 0x1F, 77, 0x2A }.CopyTo(image, offset);

			string Read(byte[] file) {
				using var module = ModuleDefMD.Load(file, new ModuleCreationOptions(runtime));
				return string.Join("; ", module.Find("C", isReflectionName: true)!.FindMethod("M")!.Body!.Instructions);
			}
			if (runtime == CLRRuntimeReaderKind.Mono) {
				Assert.Equal("IL_0000: br.s null; IL_0002: no. 31; IL_0005: ldind.i; IL_0006: ret", Read(image));
				return;
			}
			const string Expected = "IL_0000: br.s IL_0004; IL_0002: no.; IL_0004: ldc.i4.s 77; IL_0006: ret";
			Assert.Equal(Expected, Read(image));
			using (var module = ModuleDefMD.Load(image)) {
				Assert.Same(OpCodes.NoWithoutOperand, module.Find("C", isReflectionName: true)!.FindMethod("M")!.Body!.Instructions[1].OpCode);
				var stream = new MemoryStream();
				module.Write(stream);
				Assert.Equal(Expected, Read(stream.ToArray()));
			}
			if (TestRuntime.IsCoreClr) {
				using var loaded = new LoadedAssembly(image);
				Assert.Equal(77, loaded.Assembly.GetType("C")!.GetMethod("M")!.Invoke(null, null));
			}
		}

		// ldc.i4.s 43; starg index; ldloc.s 2; ret. The method returns 43 if starg stores to local 2. It has 3 locals.
		static byte[] CreateImageWithStarg(int parameterCount, bool isInstance, bool isShort, int index) =>
			CreateImageWithCode(parameterCount, isInstance, [0x1F, 43, .. isShort ? new byte[] { 0x10, (byte)index } : [0xFE, 0x0B, (byte)index, 0], 0x11, 2, ret]);

		// A method with 3 int locals. The code is patched: the writer doesn't write a parameter or local that doesn't exist.
		static byte[] CreateImageWithCode(int parameterCount, bool isInstance, byte[] code) {
			var module = new ModuleDefUser("Starg.dll") { Kind = ModuleKind.Dll };
			new AssemblyDefUser("Starg", new Version(1, 0, 0, 0)).Modules.Add(module);
			var type = new TypeDefUser("", "C", module.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public };
			module.Types.Add(type);
			var constructorSig = MethodSig.CreateInstance(module.CorLibTypes.Void);
			var constructor = new MethodDefUser(".ctor", constructorSig, MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);
			type.Methods.Add(constructor);
			constructor.Body = new CilBody();
			constructor.Body.Instructions.Add(OpCodes.Ldarg_0.ToInstruction());
			constructor.Body.Instructions.Add(OpCodes.Call.ToInstruction(new MemberRefUser(module, ".ctor", constructorSig, type.BaseType)));
			constructor.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
			var int32 = module.CorLibTypes.Int32;
			var parameterTypes = Enumerable.Repeat<TypeSig>(int32, parameterCount).ToArray();
			var method = new MethodDefUser("M", isInstance ? MethodSig.CreateInstance(int32, parameterTypes) : MethodSig.CreateStatic(int32, parameterTypes),
				MethodAttributes.Public | (isInstance ? 0 : MethodAttributes.Static));
			type.Methods.Add(method);
			var body = method.Body = new CilBody();
			body.InitLocals = true;
			for (int i = 0; i < 3; i++)
				body.Variables.Add(new Local(int32));
			byte[] placeholder = [0x1F, 43, .. new byte[code.Length - 3], ret];
			body.Instructions.Add(OpCodes.Ldc_I4_S.ToInstruction((sbyte)43));
			for (int i = 0; i < code.Length - 3; i++)
				body.Instructions.Add(OpCodes.Nop.ToInstruction());
			body.Instructions.Add(OpCodes.Ret.ToInstruction());
			var stream = new MemoryStream();
			module.Write(stream);
			var image = stream.ToArray();
			code.CopyTo(image, FindOnlyMatch(image, placeholder));
			return image;
		}

		static string ReadStarg(byte[] image, ModuleCreationOptions? options = null) {
			using var module = ModuleDefMD.Load(image, options ?? new ModuleCreationOptions());
			return module.Find("C", isReflectionName: true)!.FindMethod("M")!.Body!.Instructions[1].ToString();
		}

		static string CallStarg(byte[] image) {
			using var loaded = new LoadedAssembly(image);
			var method = loaded.Assembly.GetType("C")!.GetMethod("M")!;
			var instance = method.IsStatic ? null : Activator.CreateInstance(method.DeclaringType!);
			try {
				return method.Invoke(instance, [.. Enumerable.Repeat<object>(7, method.GetParameters().Length)])!.ToString()!;
			}
			catch (System.Reflection.TargetInvocationException ex) {
				return ex.InnerException!.GetType().Name;
			}
		}

		// The JIT doesn't check the index of starg. The locals are after the parameters: with 2 parameters, starg 4 stores to
		// local 2. The operand was null, so the method couldn't be written.
		[Theory]
		[InlineData(0, false, true, 2, "stloc.s V_2", "43")]
		[InlineData(2, false, true, 4, "stloc.s V_2", "43")]
		[InlineData(2, false, false, 4, "stloc V_2", "43")]
		// The instance is the first parameter
		[InlineData(0, true, true, 3, "stloc.s V_2", "43")]
		[InlineData(2, true, false, 5, "stloc V_2", "43")]
		// Another local, a parameter and an index after the last local
		[InlineData(2, false, true, 3, "stloc.s V_1", "0")]
		[InlineData(2, false, true, 2, "stloc.s V_0", "0")]
		[InlineData(2, false, true, 1, "starg.s A_1", "0")]
		[InlineData(2, false, true, 5, "starg.s null", "InvalidProgramException")]
		[InlineData(2, false, false, 5, "starg null", "InvalidProgramException")]
		[InlineData(0, false, true, 3, "starg.s null", "InvalidProgramException")]
		public void StargAfterTheLastParameterStoresToALocal(int parameterCount, bool isInstance, bool isShort, int index, string expected, string expectedResult) {
			var image = CreateImageWithStarg(parameterCount, isInstance, isShort, index);

			Assert.Equal("IL_0002: " + expected, ReadStarg(image));
			if (TestRuntime.IsCoreClr)
				Assert.Equal(expectedResult, CallStarg(image));
			if (!expected.EndsWith("null", StringComparison.Ordinal)) {
				using var module = ModuleDefMD.Load(image);
				var stream = new MemoryStream();
				module.Write(stream);
				var written = stream.ToArray();
				Assert.Equal("IL_0002: " + expected, ReadStarg(written));
				// Every runtime can call the method that was written: it's stloc now
				Assert.Equal(expectedResult, CallStarg(written));
			}
		}

		// The x86 JIT of .NET Framework 2.0-3.5 doesn't check the index of ldarg either
		[Theory]
		[InlineData(2, false, new byte[] { 0x0E, 4 }, "ldloc.s V_2")]
		[InlineData(2, false, new byte[] { 0xFE, 0x09, 4, 0 }, "ldloc V_2")]
		[InlineData(1, true, new byte[] { 0x0E, 4 }, "ldloc.s V_2")]
		[InlineData(0, false, new byte[] { 0x04 }, "ldloc.2")]
		[InlineData(1, false, new byte[] { 0x05 }, "ldloc.2")]
		[InlineData(0, true, new byte[] { 0x05 }, "ldloc.2")]
		// A parameter and an index after the last local
		[InlineData(2, false, new byte[] { 0x03 }, "ldarg.1")]
		[InlineData(2, false, new byte[] { 0x0E, 1 }, "ldarg.s A_1")]
		[InlineData(2, false, new byte[] { 0x0E, 5 }, "ldarg.s null")]
		[InlineData(0, false, new byte[] { 0x05 }, "ldarg.3")]
		// The index of ldarga is always checked
		[InlineData(2, false, new byte[] { 0x0F, 4 }, "ldarga.s null")]
		public void LdargAfterTheLastParameterLoadsALocal(int parameterCount, bool isInstance, byte[] ldarg, string expected) {
			// ldc.i4.s 43; stloc.2; ldarg; ret
			var image = CreateImageWithCode(parameterCount, isInstance, [0x1F, 43, 0x0C, .. ldarg, ret]);

			using (var module = ModuleDefMD.Load(image)) {
				var body = module.Find("C", isReflectionName: true)!.FindMethod("M")!.Body!;
				Assert.Equal([Code.Ldc_I4_S, Code.Stloc_2, Code.Ret], body.Instructions.Where((_, i) => i != 2).Select(a => a.OpCode.Code).ToArray());
				Assert.Equal("IL_0003: " + expected, body.Instructions[2].ToString());
				if (expected.StartsWith("ldloc", StringComparison.Ordinal)) {
					var stream = new MemoryStream();
					module.Write(stream);
					// Every runtime can call the method that was written
					Assert.Equal("43", CallStarg(stream.ToArray()));
				}
			}

			foreach (var options in new[] { new ModuleCreationOptions(CLRRuntimeReaderKind.Mono), new ModuleCreationOptions { MethodBodyReaderOptions = MethodBodyReaderOptions.DontReadStargAsStloc } }) {
				using var module = ModuleDefMD.Load(image, options);
				Assert.StartsWith("IL_0003: ldarg", module.Find("C", isReflectionName: true)!.FindMethod("M")!.Body!.Instructions[2].ToString(), StringComparison.Ordinal);
			}
		}

		[Fact]
		public void StargIsNotReadAsStlocIfItIsDisabled() {
			var image = CreateImageWithStarg(2, isInstance: false, isShort: true, 4);

			Assert.Equal("IL_0002: starg.s null", ReadStarg(image, new ModuleCreationOptions { MethodBodyReaderOptions = MethodBodyReaderOptions.DontReadStargAsStloc }));
			Assert.Equal("IL_0002: starg.s null", ReadStarg(image, new ModuleCreationOptions(CLRRuntimeReaderKind.Mono)));
		}

		// The number of parameters isn't known: ldarg.0 isn't local 0
		[Fact]
		public void LdargIsNotReadAsLdlocIfTheSignatureOfTheMethodIsInvalid() {
			var patcher = new MetadataPatcher(CreateImageWithCode(1, isInstance: false, [0x1F, 43, 0x0C, 0x02, ret]));
			patcher.SetCell(Table.Method, patcher.FindRow(Table.Method, "Name", "M"), "Signature", 0);

			using var module = ModuleDefMD.Load(patcher.ToArray());
			var method = module.Find("C", isReflectionName: true)!.FindMethod("M")!;
			Assert.True(method.MethodSig.IsInvalid);
			Assert.Equal(3, method.Body!.Variables.Count);
			Assert.Equal(Code.Ldarg_0, method.Body.Instructions[2].OpCode.Code);
		}

		// The code has the indexes of the original parameters. If the user changes them before the body is read, the result must be
		// what it is if the body is read first: a local is still the same local, and a parameter isn't a local.
		[Theory]
		[InlineData("nothing")]
		[InlineData("remove first")]
		[InlineData("remove all")]
		[InlineData("add")]
		[InlineData("add two")]
		[InlineData("make instance")]
		[InlineData("new signature")]
		[InlineData("make instance, remove first")]
		[InlineData("invalid signature")]
		public void ParametersCanBeChangedBeforeTheBodyIsRead(string edit) {
			// Parameters: 0-1, locals: 2-4
			byte[] code = [0x1F, 43, 0x0C, .. new byte[] { 0x02, 0x03, 0x04, 0x05, 0x0E, 1, 0x0E, 2, 0xFE, 0x09, 4, 0, 0x10, 1, 0x10, 2, 0xFE, 0x0B, 4, 0, 0x0E, 5, 0x0F, 3 }, ret];
			using var module = ModuleDefMD.Load(CreateImageWithCode(2, isInstance: false, code));
			var method = module.Find("C", isReflectionName: true)!.FindMethod("M")!;
			var sig = method.MethodSig;
			var int32 = module.CorLibTypes.Int32;
			if (edit.StartsWith("make instance", StringComparison.Ordinal))
				sig.HasThis = true;
			if (edit.EndsWith("remove first", StringComparison.Ordinal))
				sig.Params.RemoveAt(0);
			else if (edit == "remove all")
				sig.Params.Clear();
			else if (edit.StartsWith("add", StringComparison.Ordinal)) {
				sig.Params.Add(int32);
				if (edit == "add two")
					sig.Params.Add(int32);
			}
			else if (edit == "new signature")
				method.MethodSig = MethodSig.CreateStatic(int32, module.CorLibTypes.String, int32, int32, int32, int32);
			else if (edit == "invalid signature")
				method.MethodSig = null!;
			method.Parameters.UpdateParameterTypes();

			var instrs = method.Body!.Instructions;
			Assert.Equal(["ldarg.0", "ldarg.1", "ldloc.0", "ldloc.1", "ldarg.s", "ldloc.s", "ldloc", "starg.s", "stloc.s", "stloc", "ldarg.s", "ldarga.s"],
				instrs.Skip(2).Take(instrs.Count - 3).Select(a => a.OpCode.Name));
			var locals = method.Body.Variables;
			Assert.Equal([locals[0], locals[2], locals[0], locals[2]], instrs.Select(a => a.Operand).OfType<Local>());
			// A parameter that doesn't exist anymore is still an error in the writer, it's not a local
			var parameter1 = method.Parameters.Count > 1 ? method.Parameters[1] : null;
			Assert.Same(parameter1, instrs[6].Operand);
			Assert.Same(parameter1, instrs[9].Operand);
		}

		// The same if the original signature is invalid and the user sets a valid one: the original count isn't known
		[Fact]
		public void LdargIsNotReadAsLdlocIfTheOriginalSignatureIsInvalid() {
			var patcher = new MetadataPatcher(CreateImageWithCode(1, isInstance: false, [0x1F, 43, 0x0C, 0x02, ret]));
			patcher.SetCell(Table.Method, patcher.FindRow(Table.Method, "Name", "M"), "Signature", 0);

			using var module = ModuleDefMD.Load(patcher.ToArray());
			var method = module.Find("C", isReflectionName: true)!.FindMethod("M")!;
			method.MethodSig = MethodSig.CreateStatic(module.CorLibTypes.Int32);
			Assert.Equal(Code.Ldarg_0, method.Body!.Instructions[2].OpCode.Code);
		}

		// If the user has the code, it's not known if it uses the old or the new parameters
		[Fact]
		public void LdargIsNotReadAsLdlocIfTheParametersWereChangedAndTheUserHasTheCode() {
			var image = CreateImageWithCode(2, isInstance: false, [0x1F, 43, 0x0C, 0x0E, 4, ret]);
			using var module = ModuleDefMD.Load(image);
			var method = module.Find("C", isReflectionName: true)!.FindMethod("M")!;
			Assert.Equal("ldloc.s V_2", Read());
			method.MethodSig.Params.RemoveAt(0);
			method.Parameters.UpdateParameterTypes();
			Assert.Equal("ldarg.s null", Read());

			string Read() => module.ReadCilBody(method.Parameters, method.RVA).Instructions[2].ToString().Substring("IL_0003: ".Length);
		}

		// If the parameters aren't known, starg 0 can be a parameter
		[Fact]
		public void StargIsNotReadAsStlocIfTheParametersAreNotKnown() {
			var image = CreateImageWithStarg(2, isInstance: false, isShort: true, 1);
			using var module = ModuleDefMD.Load(image);
			var reader = module.Metadata.PEImage.CreateReader(module.Find("C", isReflectionName: true)!.FindMethod("M")!.RVA);
			var body = MethodBodyReader.CreateCilBody(module, reader, (IList<Parameter>)null!);
			Assert.Equal(3, body.Variables.Count);
			Assert.Equal("IL_0002: starg.s null", body.Instructions[1].ToString());
		}

		// The CLR reads the signature of any row that has one. dnlib returned null.
		[Theory]
		[InlineData(Table.Method)]
		[InlineData(Table.TypeSpec)]
		[InlineData(Table.Field)]
		public void CalliTokenCanBeATokenOfAnotherTableWithASignature(Table table) {
			var compiled = CSharpCompiler.Compile(@"
public class G<T> { public static int F; }
public static class C {
	static int field;
	public static long Target(int a, string b) => field + G<int>.F;
	public static unsafe long Caller(delegate*<long, long> f) => f(1);
}").Image;
			var patcher = new MetadataPatcher(compiled);
			uint targetRid = patcher.FindRow(Table.Method, "Name", "Target");
			uint rid = table == Table.Method ? targetRid : 1;
			patcher.SetCell(table, rid, "Signature", patcher.GetCell(Table.Method, targetRid, "Signature"));
			var image = patcher.ToArray();
			// calli and the token of its StandAloneSig row
			uint standAloneSigToken;
			using (var module = ModuleDefMD.Load(compiled)) {
				var calli = module.Find("C", isReflectionName: true)!.FindMethod("Caller")!.Body!.Instructions.Single(a => a.OpCode == OpCodes.Calli);
				standAloneSigToken = ((MethodSig)calli.Operand!).OriginalToken;
			}
			int offset = FindOnlyMatch(image, [0x29, .. LittleEndian.GetBytes(standAloneSigToken)]);
			LittleEndian.GetBytes(new MDToken(table, rid).Raw).CopyTo(image, offset + 1);

			using (var module = ModuleDefMD.Load(image)) {
				var calli = module.Find("C", isReflectionName: true)!.FindMethod("Caller")!.Body!.Instructions.Single(a => a.OpCode == OpCodes.Calli);
				Assert.Equal("System.Int64 (System.Int32,System.String)", Assert.IsType<MethodSig>(calli.Operand).ToString());
				Assert.Equal("System.Int64 (System.Int32,System.String)", module.ReadCalliSig(new MDToken(table, rid).Raw, new GenericParamContext())!.ToString());
				Assert.Equal("System.Int64 (System.Int64)", module.ReadCalliSig(standAloneSigToken, new GenericParamContext())!.ToString());
				Assert.Null(module.ReadCalliSig(new MDToken(table, 0x00FFFFFF).Raw, new GenericParamContext()));
				Assert.Null(module.ReadCalliSig(new MDToken(Table.MemberRef, 1).Raw, new GenericParamContext()));
			}
		}

		// The locals are ignored if they have an invalid type: Mono can't use them and the module couldn't be written
		[Fact]
		public void MonoLocalsWithAnInvalidTypeAreIgnored() {
			var image = CreateImageWithLocalsToken(0x11000001, (patcher, signatureRid) =>
				patcher.SetBytes(patcher.GetStreamFileOffset("#Blob") + patcher.GetCell(Table.StandAloneSig, signatureRid, "Signature") + 1, 0, 2, 0x08, 0x40));

			Assert.Empty(ReadMarkerMethod(image, CLRRuntimeReaderKind.Mono).Variables);
		}

		static CilBody ReadMarkerMethod(byte[] image, CLRRuntimeReaderKind runtime = CLRRuntimeReaderKind.CLR) {
			using var module = ModuleDefMD.Load(image, new ModuleCreationOptions(runtime));
			return module.Find("Marker", isReflectionName: true)!.FindMethod("Method")!.Body!;
		}

		// A method with the locals int and string. setSignature gets the row of their signature, and the new token of the
		// method's locals is written to its header.
		static byte[] CreateImageWithLocalsToken(uint newToken, Action<MetadataPatcher, uint> setSignature) {
			var compiled = CSharpCompiler.Compile(@"
public class G<T> { public static int F; }
public static class Marker {
	static int field;
	public static string Method() {
		int number;
		string text;
		Fill(out number, out text);
		return text + number;
	}
	static void Fill(out int number, out string text) {
		number = G<int>.F + field;
		text = null;
	}
}").Image;
			uint token;
			int bodyOffset;
			using (var module = ModuleDefMD.Load(compiled)) {
				var method = module.Find("Marker", isReflectionName: true)!.FindMethod("Method")!;
				Assert.Equal(2, method.Body!.Variables.Count);
				token = method.Body.LocalVarSigTok;
				bodyOffset = (int)module.Metadata.PEImage.ToFileOffset(method.RVA);
			}
			var patcher = new MetadataPatcher(compiled);
			setSignature(patcher, new MDToken(token).Rid);
			var image = patcher.ToArray();
			Assert.Equal(token, LittleEndian.ToUInt32(image, bodyOffset + 8));
			LittleEndian.GetBytes(newToken == 0 ? new MDToken(token).Rid : newToken).CopyTo(image, bodyOffset + 8);
			return image;
		}

		static void AssertHasIntAndStringLocals(CilBody body) {
			Assert.Equal(new[] { "System.Int32", "System.String" }, body.Variables.Select(a => a.Type.FullName));
			Assert.All(body.Instructions.Where(a => a.OpCode.OperandType is OperandType.ShortInlineVar or OperandType.InlineVar), a => Assert.IsType<Local>(a.Operand));
		}

		// The CLR doesn't check the table of the locals' token if it inlines the method: it uses the signature of the row.
		// There were no locals, and the operands of the instructions that use them were null.
		[Theory]
		[InlineData(Table.TypeSpec)]
		[InlineData(Table.Field)]
		public void TokenOfTheLocalsCanBeATokenOfAnotherTableWithASignature(Table table) {
			var image = CreateImageWithLocalsToken(new MDToken(table, 1).Raw, (patcher, signatureRid) =>
				patcher.SetCell(table, 1, "Signature", patcher.GetCell(Table.StandAloneSig, signatureRid, "Signature")));

			AssertHasIntAndStringLocals(ReadMarkerMethod(image));
		}

		// Mono ignores the table of the token
		[Fact]
		public void MonoOnlyUsesTheRowNumberOfTheLocalsToken() {
			var image = CreateImageWithLocalsToken(0, (_, _) => { });

			AssertHasIntAndStringLocals(ReadMarkerMethod(image, CLRRuntimeReaderKind.Mono));
			Assert.Empty(ReadMarkerMethod(image).Variables);
		}

		// Mono ignores the first byte of the signature, it's 7 (locals)
		[Theory]
		[InlineData(0x00)]
		[InlineData(0x06)]
		[InlineData(0x0F)]
		[InlineData(0x17)]
		public void MonoIgnoresTheFirstByteOfTheLocalsSignature(byte firstByte) {
			var image = CreateImageWithLocalsToken(0x11000001, (patcher, signatureRid) => {
				Assert.Equal(1U, signatureRid);
				// The first byte is after the blob's size
				patcher.SetBytes(patcher.GetStreamFileOffset("#Blob") + patcher.GetCell(Table.StandAloneSig, signatureRid, "Signature") + 1, firstByte);
			});

			AssertHasIntAndStringLocals(ReadMarkerMethod(image, CLRRuntimeReaderKind.Mono));
		}

		// Mono: the code always starts after the 12 bytes of the fat header, the size in the header is ignored. The CLR
		// rejects a size less than 3 dwords, and with a bigger one it's where the code starts.
		[Theory]
		[InlineData(0)]
		[InlineData(2)]
		[InlineData(3)]
		[InlineData(4)]
		public void MonoIgnoresTheSizeOfTheHeader(int headerDwords) {
			byte[] code = [0x16, 0x26, nop, nop, ret, nop];
			byte[] data = Concat(FatHeader(code.Length, headerDwords, hasMoreSections: true), code, new byte[2],
				FatHandlerTable(4 + 24, FatHandler(ExceptionHandlerType.Finally, 0, 2, 2, 1)));

			var body = ReadLikeMono(data);

			Assert.Equal([Code.Ldc_I4_0, Code.Pop, Code.Nop, Code.Nop, Code.Ret, Code.Nop], body.Instructions.Select(a => a.OpCode.Code).ToArray());
			Assert.Equal(12, body.HeaderSize);
			Assert.Single(body.ExceptionHandlers);
		}

		// Mono reads all sections. The CLR only reads the first one, and only if its kind is 1 (exception handlers).
		[Fact]
		public void MonoUsesTheLastSectionWithExceptionHandlers() {
			const byte otherKind = 2, moreSections = 0x80;
			static byte[] SetKind(byte[] section, int kind) => [(byte)kind, .. section.Skip(1)];
			var small = SmallHandlerTable(SmallHandler(ExceptionHandlerType.Finally, 0, 1, 1, 1));
			var fat = FatHandlerTable(4 + 24, FatHandler(ExceptionHandlerType.Fault, 0, 2, 2, 2));
			byte[] smallOther = [otherKind | moreSections, 8, 0, 0, 1, 2, 3, 4];
			byte[] fatOther = [otherKind | 0x40 | moreSections, 8, 0, 0, 1, 2, 3, 4];

			static void Check(ExceptionHandlerType expected, params byte[][] sections) {
				var body = ReadLikeMono(FatBodyWithHandlers(sixNopsAndRet, Concat(sections)));
				Assert.Equal(expected, Assert.Single(body.ExceptionHandlers).HandlerType);
			}
			Check(ExceptionHandlerType.Finally, small);
			Check(ExceptionHandlerType.Finally, smallOther, small);
			Check(ExceptionHandlerType.Fault, fatOther, smallOther, fat);
			Check(ExceptionHandlerType.Fault, SetKind(small, 1 | moreSections), fat);
			Check(ExceptionHandlerType.Finally, SetKind(fat, 1 | 0x40 | moreSections), small);
			Check(ExceptionHandlerType.Finally, SetKind(small, 5));
			// The last section with handlers isn't the last section
			Check(ExceptionHandlerType.Finally, SetKind(small, 1 | moreSections), SetKind(smallOther, otherKind));

			// No other section
			Assert.Empty(ReadLikeMono(FatBodyWithHandlers(sixNopsAndRet, smallOther)).ExceptionHandlers);
			Assert.Empty(Read(FatBodyWithHandlers(sixNopsAndRet, Concat(smallOther, small))).ExceptionHandlers);
		}

		// The CLR uses the low 16 bits of the number of handlers. Mono uses all of them, but only 0xFFFF can be written.
		[Fact]
		public void MonoHandlersThatCanNotBeWrittenAreIgnored() {
			const int count = 0x10002;
			var handler = FatHandler(ExceptionHandlerType.Finally, 0, 1, 1, 1);
			var data = FatBodyWithHandlers(sixNopsAndRet, FatHandlerTable(4 + 24 * count, [.. Enumerable.Repeat(handler, count)]));

			Assert.Equal(0xFFFF, ReadLikeMono(data).ExceptionHandlers.Count);
			Assert.Equal(2, Read(data).ExceptionHandlers.Count);
		}

		// Mono doesn't check the ranges of a handler: it's used if it overlaps its try block or ends after the code
		[Theory]
		[InlineData(2, 2, 0, 6, 6)]
		[InlineData(0, 4, 2, 2, 4)]
		[InlineData(0, 2, 2, 100, null)]
		public void MonoUsesHandlersWithInvalidRanges(uint tryStart, uint tryLength, uint handlerStart, uint handlerLength, int? expectedEnd) {
			var data = FatBodyWithHandlers(sixNopsAndRet, FatHandlerTable(4 + 24, FatHandler(ExceptionHandlerType.Finally, tryStart, tryLength, handlerStart, handlerLength)));

			var body = ReadLikeMono(data);
			var handler = Assert.Single(body.ExceptionHandlers);
			Assert.Same(body.Instructions[(int)tryStart], handler.TryStart);
			Assert.Same(body.Instructions[(int)handlerStart], handler.HandlerStart);
			Assert.Same(expectedEnd is null ? null : body.Instructions[expectedEnd.Value], handler.HandlerEnd);
			Assert.Empty(Read(data).ExceptionHandlers);

			// It's left out if the module couldn't be written because of it (it has no catch type)
			data = FatBodyWithHandlers(sixNopsAndRet, FatHandlerTable(4 + 24, FatHandler(ExceptionHandlerType.Catch, tryStart, tryLength, handlerStart, handlerLength)));
			Assert.Empty(ReadLikeMono(data).ExceptionHandlers);

			// An empty handler can't be written
			data = FatBodyWithHandlers(sixNopsAndRet, FatHandlerTable(4 + 24, FatHandler(ExceptionHandlerType.Finally, tryStart, tryLength, handlerStart, 0)));
			Assert.Empty(ReadLikeMono(data).ExceptionHandlers);
		}

		// ldnull; calli method 0x06000001; ret
		static readonly byte[] calliMethodToken = [7 << 2 | 2, 0x14, 0x29, 1, 0, 0, 0x06, 0x2A];

		class OperandResolver : IInstructionOperandResolver {
			public IMDTokenProvider? ResolveToken(uint token, GenericParamContext gpContext) => null;
			public string ReadUserString(uint token) => "";
		}

		sealed class OperandResolver2 : OperandResolver, ITokenResolver2 {
			public readonly MethodSig Signature = MethodSig.CreateStatic(new ModuleDefUser("Test.dll").CorLibTypes.Void);
			public MethodSig? ReadCalliSig(uint token, GenericParamContext gpContext) => token == 0x06000001 ? Signature : null;
		}

		// ITokenResolver2 is optional: without it, the operand is null
		[Fact]
		public void AnOperandResolverCanReadCalliSignatures() {
			static object? ReadCalliOperand(IInstructionOperandResolver resolver) {
				var instructions = MethodBodyReader.CreateCilBody(resolver, ByteArrayDataReaderFactory.CreateReader(calliMethodToken), Array.Empty<Parameter>()).Instructions;
				Assert.Equal("Ldnull Calli Ret", string.Join(" ", instructions.Select(a => a.OpCode.Code)));
				return instructions[1].Operand;
			}
			var resolver2 = new OperandResolver2();

			Assert.Same(resolver2.Signature, ReadCalliOperand(resolver2));
			Assert.Null(ReadCalliOperand(new OperandResolver()));
		}

		// Found by mutation testing: nothing checked the calling convention of a calli signature. A method's calling
		// convention is kept, with its flags (0x20 = has this, 0x40 = explicit this). Any other one (a field, locals,
		// a property, a generic method instantiation, 0x0D-0x0F) is the default calling convention with the same flags.
		[Theory]
		[InlineData(0x00, 0x00)]
		[InlineData(0x01, 0x01)]
		[InlineData(0x02, 0x02)]
		[InlineData(0x03, 0x03)]
		[InlineData(0x04, 0x04)]
		[InlineData(0x05, 0x05)]
		[InlineData(0x09, 0x09)]
		[InlineData(0x0B, 0x0B)]
		[InlineData(0x0C, 0x0C)]
		[InlineData(0x22, 0x22)]
		[InlineData(0x63, 0x63)]
		[InlineData(0x06, 0x00)]
		[InlineData(0x07, 0x00)]
		[InlineData(0x08, 0x00)]
		[InlineData(0x0A, 0x00)]
		[InlineData(0x0D, 0x00)]
		[InlineData(0x0E, 0x00)]
		[InlineData(0x0F, 0x00)]
		[InlineData(0x28, 0x20)]
		[InlineData(0x66, 0x60)]
		public void CalliSignatureKeepsTheCallingConventionOfAMethod(byte callingConvention, byte expected) {
			var created = new CreatedModule();
			var int64 = created.Module.CorLibTypes.Int64;
			created.AddMethod("Method",
				OpCodes.Ldc_I8.ToInstruction(1L),
				OpCodes.Ldc_I8.ToInstruction(2L),
				OpCodes.Ldc_I8.ToInstruction(3L),
				OpCodes.Ldc_I4_0.ToInstruction(),
				OpCodes.Conv_I.ToInstruction(),
				OpCodes.Calli.ToInstruction(MethodSig.CreateStatic(int64, int64, int64, int64)),
				OpCodes.Pop.ToInstruction(),
				OpCodes.Ret.ToInstruction());
			var image = created.Write();
			// The length, the calling convention, 3 parameters, the return type and the parameter types (int64)
			int offset = FindOnlyMatch(image, [6, 0, 3, 0x0A, 0x0A, 0x0A, 0x0A]);
			image[offset + 1] = callingConvention;

			using var module = ModuleDefMD.Load(image);
			var method = CreatedModule.GetType(module).FindMethod("Method")!;
			var operand = Assert.IsType<MethodSig>(method.Body!.Instructions.Single(a => a.OpCode == OpCodes.Calli).Operand);
			Assert.Equal((CallingConvention)expected, operand.CallingConvention);
			Assert.Equal(3, operand.Params.Count);
			Assert.Null(operand.ExtraData);
		}

		static int FindOnlyMatch(byte[] data, byte[] pattern) {
			var matches = new List<int>();
			for (int i = 0; i + pattern.Length <= data.Length; i++) {
				if (data.Skip(i).Take(pattern.Length).SequenceEqual(pattern))
					matches.Add(i);
			}
			return Assert.Single(matches);
		}

		// Every overload reads the same body: from the whole body (header, code, exception handlers), with a reader
		// or a byte array and with the exception handlers in another array, or from the code with the values of a
		// header
		[Fact]
		public void EveryOverloadReadsTheSameBody() {
			var opResolver = module.Value;
			var method = new MethodDefUser("M", MethodSig.CreateStatic(opResolver.CorLibTypes.Void));
			var parameters = method.Parameters;
			var gpContext = new GenericParamContext();
			// A tiny header (code size 7)
			var body = Concat([(7 << 2) | 2], sixNopsAndRet);
			DataReader Reader() => ByteArrayDataReaderFactory.CreateReader(body);

			var bodies = new[] {
				MethodBodyReader.CreateCilBody(opResolver, Reader(), method),
				MethodBodyReader.CreateCilBody(opResolver, Reader(), method, gpContext),
				MethodBodyReader.CreateCilBody(opResolver, Reader(), parameters),
				MethodBodyReader.CreateCilBody(opResolver, Reader(), parameters, gpContext),
				MethodBodyReader.CreateCilBody(opResolver, Reader(), parameters, gpContext, null),
				MethodBodyReader.CreateCilBody(opResolver, body, null, parameters),
				MethodBodyReader.CreateCilBody(opResolver, Reader(), null, parameters),
				MethodBodyReader.CreateCilBody(opResolver, Reader(), null, parameters, gpContext),
				MethodBodyReader.CreateCilBody(opResolver, Reader(), null, parameters, gpContext, null),
				MethodBodyReader.CreateCilBody(opResolver, sixNopsAndRet, null, parameters, 0x0013, 8, 7, 0),
				MethodBodyReader.CreateCilBody(opResolver, sixNopsAndRet, null, parameters, 0x0013, 8, 7, 0, gpContext),
			};
			Assert.All(bodies, a => Assert.Equal(7, a.Instructions.Count));

			var readers = new[] {
				new MethodBodyReader(opResolver, Reader(), method),
				new MethodBodyReader(opResolver, Reader(), method, gpContext),
				new MethodBodyReader(opResolver, Reader(), parameters),
				new MethodBodyReader(opResolver, Reader(), parameters, gpContext),
				new MethodBodyReader(opResolver, Reader(), null, parameters),
				new MethodBodyReader(opResolver, Reader(), null, parameters, gpContext),
			};
			foreach (var reader in readers) {
				Assert.True(reader.Read());
				Assert.Equal(7, reader.CreateCilBody().Instructions.Count);
			}
			// Code with more bytes than a method can have is an empty body
			Assert.Empty(MethodBodyReader.CreateCilBody(opResolver, sixNopsAndRet, null, parameters, 0x0013, 8, 0x40000000, 0).Instructions);
			// A token is resolved without a generic context too
			Assert.Null(((IInstructionOperandResolver)opResolver).ResolveToken(0x70FFFFFF));
		}

		// A header that isn't a method header can't be read
		[Fact]
		public void ABodyThatIsNotAMethodBodyIsNotRead() {
			var reader = new MethodBodyReader(module.Value, ByteArrayDataReaderFactory.CreateReader([0]), []);

			Assert.False(reader.Read());
		}

		// ldarg with a 2-byte index (the long form, InlineVar), and the 'unaligned.' prefix with its 1-byte operand
		[Fact]
		public void LongArgumentIndexAndUnalignedPrefixAreRead() {
			// ldarg 0, unaligned. 1, ldind.i1, pop, ret
			var code = new byte[] { 0xFE, 0x09, 0x00, 0x00, 0xFE, 0x12, 0x01, 0x46, 0x26, 0x2A };
			var body = Concat([(byte)((code.Length << 2) | 2)], code);
			var method = new MethodDefUser("M", MethodSig.CreateStatic(module.Value.CorLibTypes.Void, new PtrSig(module.Value.CorLibTypes.SByte)));

			var read = MethodBodyReader.CreateCilBody(module.Value, ByteArrayDataReaderFactory.CreateReader(body), method.Parameters);

			Assert.Equal([Code.Ldarg, Code.Unaligned, Code.Ldind_I1, Code.Pop, Code.Ret], read.Instructions.Select(a => a.OpCode.Code).ToArray());
			Assert.Same(method.Parameters[0], read.Instructions[0].Operand);
			Assert.Equal((byte)1, read.Instructions[1].Operand);
		}

		// Methods with exception handlers and code sizes that are different mod 4
		const string handlersSource = @"
public static class Handlers {
	static int Parse(string s) => int.Parse(s);
	public static int A(string s) { try { return Parse(s); } catch (System.FormatException) { return 1; } }
	public static int B(string s) { int i = 0; try { i = Parse(s); } catch { i++; } return i; }
	public static int C(string s) { int i = 100000; try { i += Parse(s); } finally { i ^= 3; } return i; }
	public static int D(string s) { int i = 5; try { i *= Parse(s); } catch (System.Exception ex) when (ex.Message.Length > 2) { i--; } finally { i++; } return i; }
}
";

		static void AssertBodiesAreEqual(ModuleDefMD expected, ModuleDefMD module) {
			Assert.Equal(4, module.Find("Handlers", isReflectionName: true)!.Methods.Count(a => a.Body!.HasExceptionHandlers));
			ModuleComparer.AssertEqual(expected, module, new ModuleDumpOptions { MaxStack = true });
		}

		// Returns the difference (mod 4) of the file offset and the RVA of the method bodies
		static uint GetAlignmentDifference(ModuleDefMD module) {
			var rva = module.Find("Handlers", isReflectionName: true)!.FindMethod("A")!.RVA;
			return ((uint)module.Metadata.PEImage.ToFileOffset(rva) - (uint)rva) & 3;
		}

		// The file data of all sections is moved and FileAlignment is 1
		static byte[] MoveSectionData(byte[] original, int extraBytes) {
			var image = (byte[])original.Clone();
			using var peReader = new PEReader(ImmutableArray.Create(original));
			var headers = peReader.PEHeaders;
			const int fileAlignmentOffset = 36;
			LittleEndian.GetBytes(1U).CopyTo(image, headers.PEHeaderStartOffset + fileAlignmentOffset);
			int sectionHeaders = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader;
			for (int i = 0; i < headers.SectionHeaders.Length; i++)
				LittleEndian.GetBytes((uint)(headers.SectionHeaders[i].PointerToRawData + extraBytes)).CopyTo(image, sectionHeaders + i * 0x28 + 0x14);
			int dataStart = headers.SectionHeaders[0].PointerToRawData;
			return [.. image.Take(dataStart), .. new byte[extraBytes], .. image.Skip(dataStart)];
		}

		// Fixed in this commit: the exception handler table is aligned by RVA but its position was calculated with the
		// file offset. If they're different mod 4 (FileAlignment is less than 4), the exception handlers were lost.
		[Theory]
		[InlineData(0)]
		[InlineData(1)]
		[InlineData(2)]
		[InlineData(3)]
		public void ExceptionHandlersAreReadIfTheFileOffsetIsNotAlignedLikeTheRva(int extraBytes) {
			var image = CSharpCompiler.Compile(handlersSource).Image;
			// A fat header is also aligned if its RVA is
			var options = new ModuleCreationOptions { MethodBodyReaderOptions = MethodBodyReaderOptions.DontAllowUnalignedFatHeader };
			using var original = ModuleDefMD.Load(image);
			using var moved = ModuleDefMD.Load(MoveSectionData(image, extraBytes), options);
			Assert.Equal((uint)extraBytes, GetAlignmentDifference(moved));
			AssertBodiesAreEqual(original, moved);

			// dnlib can write such files: the bodies are in a new section after the original file data
			var stream = new MemoryStream();
			moved.NativeWrite(stream, new NativeModuleWriterOptions(moved, optimizeImageSize: false));
			using var written = ModuleDefMD.Load(stream.ToArray(), options);
			Assert.NotEqual(moved.Find("Handlers", isReflectionName: true)!.FindMethod("A")!.RVA, written.Find("Handlers", isReflectionName: true)!.FindMethod("A")!.RVA);
			Assert.Equal((uint)extraBytes, GetAlignmentDifference(written));
			AssertBodiesAreEqual(original, written);
		}
	}
}
