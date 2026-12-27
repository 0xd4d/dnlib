// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using dnlib.IO;
using dnlib.Tests.Writer;
using Xunit;

namespace dnlib.Tests.Emit {
	/// <summary>
	/// <see cref="MethodBodyReaderBase"/> is the base class of the readers that turn IL bytes into instructions.
	/// Other programs derive from it to read code that isn't in the normal place or format (eg. a deobfuscator
	/// that has decrypted a method): the class reads the instructions, the derived class says what the tokens
	/// are and adds the locals and the exception handlers. The tests use such a derived class.
	/// </summary>
	public class CustomMethodBodyReaderTests {
		/// <summary>
		/// Reads IL code that has no header. Every token in the code is the index of an object in a list.
		/// </summary>
		sealed class ListTokenReader : MethodBodyReaderBase {
			readonly IList<object> operands;

			public ListTokenReader(byte[] code, IList<object> operands, IList<Parameter>? parameters = null, ModuleContext? context = null)
				: base(ByteArrayDataReaderFactory.CreateReader(code), parameters, context) => this.operands = operands;

			object? GetOperand(uint token) => token < (uint)operands.Count ? operands[(int)token] : null;

			protected override IField? ReadInlineField(Instruction instr) => GetOperand(reader.ReadUInt32()) as IField;
			protected override IMethod? ReadInlineMethod(Instruction instr) => GetOperand(reader.ReadUInt32()) as IMethod;
			protected override MethodSig? ReadInlineSig(Instruction instr) => GetOperand(reader.ReadUInt32()) as MethodSig;
			protected override string ReadInlineString(Instruction instr) => GetOperand(reader.ReadUInt32()) as string ?? string.Empty;
			protected override ITokenOperand? ReadInlineTok(Instruction instr) => GetOperand(reader.ReadUInt32()) as ITokenOperand;
			protected override ITypeDefOrRef? ReadInlineType(Instruction instr) => GetOperand(reader.ReadUInt32()) as ITypeDefOrRef;

			public void ReadCode(int codeSize) => ReadInstructionsNumBytes((uint)codeSize);
			public void ReadSomeInstructions(int count) => ReadInstructions(count);
			public void SetLocalTypes(IList<TypeSig>? types) => SetLocals(types);
			public void CopyLocals(IList<Local>? locals) => SetLocals(locals);
			public Instruction? FindInstruction(uint offset) => GetInstruction(offset);
			public Instruction FindInstructionOrThrow(uint offset) => GetInstructionOrThrow(offset);
			public bool AddHandler(ExceptionHandler handler) => Add(handler);
		}

		readonly ModuleDefUser module = new("Test.dll");
		ICorLibTypes Types => module.CorLibTypes;

		const byte nop = 0x00, ldloc1 = 0x07, ldstr = 0x72, call = 0x28, pop = 0x26, brS = 0x2B, ret = 0x2A;

		[Fact]
		public void InstructionsAreReadWithTheOperandsOfTheDerivedClass() {
			var method = new MemberRefUser(module, "Method", MethodSig.CreateStatic(Types.Void, Types.String), Types.GetTypeRef("System", "Console"));
			// ldstr (token 0); call (token 1); ldloc.1; pop; br.s to the ret; nop; ret
			var code = new byte[] { ldstr, 0, 0, 0, 0, call, 1, 0, 0, 0, ldloc1, pop, brS, 1, nop, ret };
			var reader = new ListTokenReader(code, new object[] { "text", method });
			reader.SetLocalTypes(new TypeSig[] { Types.Int32, Types.String });

			reader.ReadCode(code.Length);

			var instructions = reader.Instructions;
			Assert.Equal([Code.Ldstr, Code.Call, Code.Ldloc_1, Code.Pop, Code.Br_S, Code.Nop, Code.Ret], instructions.Select(a => a.OpCode.Code).ToArray());
			Assert.Equal(new uint[] { 0, 5, 10, 11, 12, 14, 15 }, instructions.Select(a => a.Offset));
			Assert.Equal("text", instructions[0].Operand);
			Assert.Same(method, instructions[1].Operand);
			// The target of a branch is the instruction, not its offset
			Assert.Same(instructions[6], instructions[4].Operand);
			Assert.Equal(new[] { "System.Int32", "System.String" }, reader.Locals.Select(a => a.Type.FullName));
			Assert.Same(instructions[2], reader.FindInstruction(10));
			Assert.Same(instructions[2], reader.FindInstructionOrThrow(10));
			// Offset 6 is in the middle of the call instruction
			Assert.Null(reader.FindInstruction(6));
			Assert.Null(reader.FindInstruction(100));
			Assert.Throws<InvalidOperationException>(() => reader.FindInstructionOrThrow(6));
		}

		// The opcodes 0xF0xx - 0xFBxx are experimental opcodes. They're only read if the context knows them, else
		// the first byte is an unknown one byte opcode.
		[Fact]
		public void ExperimentalOpCodesAreReadIfTheContextKnowsThem() {
			var context = new ModuleContext();
			var experimental = new OpCode("experimental", 0xF1, 0x02, OperandType.InlineNone, FlowControl.Next, StackBehaviour.Push0, StackBehaviour.Pop0);
			// An operand type of the phi instruction that the runtime doesn't have: it has no operand
			var phi = new OpCode("phi", 0xF1, 0x05, OperandType.InlinePhi, FlowControl.Next, StackBehaviour.Push0, StackBehaviour.Pop0);
			context.RegisterExperimentalOpCode(experimental);
			context.RegisterExperimentalOpCode(phi);
			// experimental; phi; unknown opcode 0xF1 and ldarg.1 (0xF103 isn't known); ret
			var code = new byte[] { 0xF1, 0x02, 0xF1, 0x05, 0xF1, 0x03, ret };
			var reader = new ListTokenReader(code, new object[0], context: context);

			reader.ReadCode(code.Length);

			var instructions = reader.Instructions;
			Assert.Equal(new[] { experimental, phi, OpCodes.OneByteOpCodes[0xF1], OpCodes.Ldarg_1, OpCodes.Ret }, instructions.Select(a => a.OpCode));
			Assert.Null(instructions[1].Operand);
			// Without the context, they're all unknown one byte opcodes followed by the second byte
			var readerWithoutContext = new ListTokenReader(code, new object[0]);
			readerWithoutContext.ReadCode(code.Length);
			Assert.Equal(new[] { OpCodes.OneByteOpCodes[0xF1], OpCodes.Ldarg_0, OpCodes.OneByteOpCodes[0xF1], OpCodes.Ldarg_3, OpCodes.OneByteOpCodes[0xF1], OpCodes.Ldarg_1, OpCodes.Ret }, readerWithoutContext.Instructions.Select(a => a.OpCode));
		}

		// An experimental opcode can have a switch operand: the instructions after it have the right offsets.
		// Fixed: only the switch opcode counted its targets, the next offsets were 4 bytes per target too small.
		[Fact]
		public void ExperimentalOpCodeWithASwitchOperandIsRead() {
			var context = new ModuleContext();
			var experimentalSwitch = new OpCode("expswitch", 0xF1, 0x02, OperandType.InlineSwitch, FlowControl.Cond_Branch, StackBehaviour.Push0, StackBehaviour.Popi);
			context.RegisterExperimentalOpCode(experimentalSwitch);
			// ldarg.0; expswitch (2 targets: nop, ret); nop; ret
			var code = new byte[] { 0x02, 0xF1, 0x02, 2, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, nop, ret };
			var reader = new ListTokenReader(code, new object[0], context: context);

			reader.ReadCode(code.Length);

			var instructions = reader.Instructions;
			Assert.Equal(new[] { OpCodes.Ldarg_0, experimentalSwitch, OpCodes.Nop, OpCodes.Ret }, instructions.Select(a => a.OpCode));
			Assert.Equal(new uint[] { 0, 1, 15, 16 }, instructions.Select(a => a.Offset));
			Assert.Equal(new[] { instructions[2], instructions[3] }, Assert.IsType<IList<Instruction?>>(instructions[1].Operand, exactMatch: false));
			// Its targets have the stack height of the switch: max stack is 1
			Assert.True(MaxStackCalculator.GetMaxStack(instructions, Array.Empty<ExceptionHandler>(), out uint maxStack));
			Assert.Equal(1U, maxStack);
		}

		// An experimental opcode with an operand type that doesn't exist can't be read
		[Fact]
		public void AnOpCodeWithAnInvalidOperandTypeCanNotBeRead() {
			var context = new ModuleContext();
			context.RegisterExperimentalOpCode(new OpCode("invalid", 0xF1, 0x02, (OperandType)0x7F, FlowControl.Next, StackBehaviour.Push0, StackBehaviour.Pop0));
			var reader = new ListTokenReader([0xF1, 0x02, ret], new object[0], context: context);

			Assert.Throws<InvalidOperationException>(() => reader.ReadCode(3));
		}

		// A reader that has read no instructions doesn't add an exception handler: its offsets are all 0
		[Fact]
		public void NoHandlerIsAddedIfThereAreNoInstructions() {
			var reader = new ListTokenReader([], new object[0]);
			Assert.False(reader.AddHandler(new ExceptionHandler(ExceptionHandlerType.Finally)));
			Assert.Empty(reader.ExceptionHandlers);
		}

		// The end of the code wrapped around in the check: it was an OverflowException in a checked build
		[Theory]
		[InlineData(4)]
		[InlineData(-1)]
		public void CodeSizeThatIsTooBigIsInvalid(int codeSize) {
			var reader = new ListTokenReader([nop, nop, nop, ret], new object[0]);
			reader.ReadCode(1);
			// The reader's position is 1 now
			Assert.Throws<InvalidMethodException>(() => reader.ReadCode(codeSize));
		}

		[Fact]
		public void NumberOfInstructionsCanBeGivenInsteadOfTheSizeOfTheCode() {
			var code = new byte[] { nop, nop, nop, ret, nop };
			var reader = new ListTokenReader(code, new object[0]);

			reader.ReadSomeInstructions(4);

			Assert.Equal([Code.Nop, Code.Nop, Code.Nop, Code.Ret], reader.Instructions.Select(a => a.OpCode.Code).ToArray());
			// More instructions than the code has: the reader stops at the end of the code
			var readerOfAll = new ListTokenReader(code, new object[0]);
			readerOfAll.ReadSomeInstructions(100);
			Assert.Equal(5, readerOfAll.Instructions.Count);
		}

		[Fact]
		public void LocalsAreCopiedOrCreatedFromTypes() {
			var reader = new ListTokenReader([ret], new object[0]);
			var original = new Local(Types.Int32, "named");

			reader.CopyLocals(new[] { original });
			var copy = Assert.Single(reader.Locals);
			Assert.NotSame(original, copy);
			Assert.Same(Types.Int32, copy.Type);

			reader.SetLocalTypes(new TypeSig[] { Types.String, null! });
			Assert.Equal(2, reader.Locals.Count);
			Assert.True(reader.Locals[1].Type.IsInvalid);
			reader.SetLocalTypes(null);
			Assert.Empty(reader.Locals);
			reader.CopyLocals(null);
			Assert.Empty(reader.Locals);
		}

		// The base class only adds an exception handler that can be valid: the protected code and the handler
		// aren't empty and don't overlap, and a filter starts before its handler
		[Theory]
		[InlineData(0, 2, 2, 4, -1, true)]      // try 0-2, handler 2-4
		[InlineData(0, 2, 4, 6, 2, true)]       // with a filter at 2
		[InlineData(2, 2, 3, 4, -1, false)]     // empty try
		[InlineData(3, 2, 4, 5, -1, false)]     // try ends before it starts
		[InlineData(0, 2, 3, 3, -1, false)]     // empty handler
		[InlineData(1, 3, 0, 2, -1, false)]     // the handler contains the start of the try
		[InlineData(0, 2, 1, 3, -1, false)]     // the handler contains the end of the try
		[InlineData(0, 4, 1, 2, -1, false)]     // the try contains the handler
		[InlineData(0, 3, 2, 5, -1, false)]     // the try contains the start of the handler
		[InlineData(0, 2, 4, 6, 4, false)]      // the filter doesn't start before the handler
		public void OnlyHandlersThatCanBeValidAreAdded(int tryStart, int tryEnd, int handlerStart, int handlerEnd, int filterStart, bool isAdded) {
			var reader = new ListTokenReader([nop, nop, nop, nop, nop, nop, ret], new object[0]);
			reader.ReadCode(7);
			var instructions = reader.Instructions;
			var handler = new ExceptionHandler(filterStart >= 0 ? ExceptionHandlerType.Filter : ExceptionHandlerType.Finally) {
				TryStart = instructions[tryStart],
				TryEnd = instructions[tryEnd],
				HandlerStart = instructions[handlerStart],
				HandlerEnd = instructions[handlerEnd],
				FilterStart = filterStart >= 0 ? instructions[filterStart] : null,
			};

			Assert.Equal(isAdded, reader.AddHandler(handler));

			Assert.Equal(isAdded ? 1 : 0, reader.ExceptionHandlers.Count);
		}

		[Fact]
		public void FilterWithoutAStartAndHandlerUpToTheEndOfTheCode() {
			var reader = new ListTokenReader([nop, nop, nop, ret], new object[0]);
			reader.ReadCode(4);
			var instructions = reader.Instructions;

			Assert.False(reader.AddHandler(new ExceptionHandler(ExceptionHandlerType.Filter) {
				TryStart = instructions[0],
				TryEnd = instructions[1],
				HandlerStart = instructions[2],
				HandlerEnd = instructions[3],
			}));
			// No end instruction: the handler ends at the end of the code
			Assert.True(reader.AddHandler(new ExceptionHandler(ExceptionHandlerType.Finally) {
				TryStart = instructions[0],
				TryEnd = instructions[2],
				HandlerStart = instructions[2],
				HandlerEnd = null,
			}));
		}

		// What was read replaces the body of a method
		[Fact]
		public void ReadBodyCanBePutIntoAMethod() {
			var created = new CreatedModule();
			var method = created.AddMethod("M", OpCodes.Ldc_I4_0.ToInstruction(), OpCodes.Pop.ToInstruction(), OpCodes.Ret.ToInstruction());
			method.Body!.Variables.Add(new Local(created.Module.CorLibTypes.Int64));
			var reader = new ListTokenReader([nop, nop, nop, ret], new object[0]);
			reader.SetLocalTypes(new TypeSig[] { created.Module.CorLibTypes.Int32 });
			reader.ReadCode(4);
			Assert.True(reader.AddHandler(new ExceptionHandler(ExceptionHandlerType.Finally) {
				TryStart = reader.Instructions[0],
				TryEnd = reader.Instructions[1],
				HandlerStart = reader.Instructions[1],
				HandlerEnd = reader.Instructions[2],
			}));

			reader.RestoreMethod(method);

			Assert.Equal([Code.Nop, Code.Nop, Code.Nop, Code.Ret], method.Body.Instructions.Select(a => a.OpCode.Code).ToArray());
			Assert.Equal("System.Int32", Assert.Single(method.Body.Variables).Type.FullName);
			Assert.Single(method.Body.ExceptionHandlers);
			// A method without a body can't get one this way
			var noBody = new MethodDefUser("NoBody", MethodSig.CreateStatic(created.Module.CorLibTypes.Void));
			Assert.ThrowsAny<Exception>(() => reader.RestoreMethod(noBody));
		}

		[Fact]
		public void ArgumentInstructionsUseTheParametersThatTheReaderGot() {
			var methodDef = new MethodDefUser("M", MethodSig.CreateStatic(Types.Void, Types.Int32, Types.String), MethodAttributes.Static);
			const byte ldarg1 = 0x03, ldargS = 0x0E;
			var reader = new ListTokenReader([ldarg1, pop, ldargS, 0, pop, ldargS, 9, pop, ret], new object[0], methodDef.Parameters);

			reader.ReadCode(9);

			Assert.Same(methodDef.Parameters, reader.Parameters);
			Assert.Same(methodDef.Parameters[0], reader.Instructions[2].Operand);
			// There's no parameter 9
			Assert.Null(reader.Instructions[5].Operand);
		}

		/// <summary>
		/// A reader that uses the other constructors of the base class. It has no tokens.
		/// </summary>
		sealed class OtherConstructorsReader : MethodBodyReaderBase {
			// The reader is set by the derived class
			public OtherConstructorsReader(byte[] code) => reader = ByteArrayDataReaderFactory.CreateReader(code);
			public OtherConstructorsReader(DataReader reader) : base(reader) { }
			public OtherConstructorsReader(DataReader reader, IList<Parameter> parameters) : base(reader, parameters) { }

			protected override IField? ReadInlineField(Instruction instr) => null;
			protected override IMethod? ReadInlineMethod(Instruction instr) => null;
			protected override MethodSig? ReadInlineSig(Instruction instr) => null;
			protected override string ReadInlineString(Instruction instr) => string.Empty;
			protected override ITokenOperand? ReadInlineTok(Instruction instr) => null;
			protected override ITypeDefOrRef? ReadInlineType(Instruction instr) => null;

			public void ReadCode(int codeSize) => ReadInstructionsNumBytes((uint)codeSize);
#pragma warning disable CS0618 // Type or member is obsolete
			public Instruction FindInstructionWithTheOldMethod(uint offset) => GetInstructionThrow(offset);
#pragma warning restore CS0618 // Type or member is obsolete
		}

		// A reader created without a module context or without parameters reads the same instructions. Without
		// parameters, an argument operand is null.
		[Fact]
		public void ReadersCreatedWithTheOtherConstructors() {
			const byte ldargS = 0x0E;
			var code = new byte[] { ldargS, 0, ret };
			var method = new MethodDefUser("M", MethodSig.CreateStatic(Types.Void, Types.Int32));
			var readers = new[] {
				new OtherConstructorsReader(code),
				new OtherConstructorsReader(ByteArrayDataReaderFactory.CreateReader(code)),
				new OtherConstructorsReader(ByteArrayDataReaderFactory.CreateReader(code), method.Parameters),
			};

			foreach (var reader in readers) {
				reader.ReadCode(code.Length);
				Assert.Equal([Code.Ldarg_S, Code.Ret], reader.Instructions.Select(a => a.OpCode.Code).ToArray());
				Assert.Same(reader.Instructions[1], reader.FindInstructionWithTheOldMethod(2));
				Assert.Throws<InvalidOperationException>(() => reader.FindInstructionWithTheOldMethod(1));
			}
			Assert.Null(readers[0].Instructions[0].Operand);
			Assert.Null(readers[1].Instructions[0].Operand);
			Assert.Same(method.Parameters[0], readers[2].Instructions[0].Operand);
		}
	}
}
