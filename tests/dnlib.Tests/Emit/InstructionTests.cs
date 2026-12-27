// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using Xunit;

namespace dnlib.Tests.Emit {
	/// <summary>
	/// <see cref="Instruction"/>: creating instructions, their size, what they do to the evaluation stack, and
	/// the helper methods that find the local or parameter an instruction uses
	/// </summary>
	public class InstructionTests {
		static readonly ModuleDefUser module = new("Test.dll");
		static ICorLibTypes CorLibTypes => module.CorLibTypes;

		// The size of the operand of every operand type, ECMA-335 III.1.2 - III.1.9
		static int GetOperandSize(OperandType operandType) {
			return operandType switch {
				OperandType.InlineNone => 0,
				OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
				OperandType.InlineVar => 2,
				OperandType.InlineI8 or OperandType.InlineR => 8,
				_ => 4, // A 32-bit number or branch offset, a float, or a token
			};
		}

		// Without the entries of the tables that aren't opcodes (unused values and prefix bytes)
		static IEnumerable<OpCode> GetAllOpCodes() =>
			OpCodes.OneByteOpCodes.Concat(OpCodes.TwoByteOpCodes).Where(a => a.OpCodeType != OpCodeType.Nternal);

		[Fact]
		public void SizeIsTheOpCodeAndItsOperand() {
			int count = 0;
			foreach (var opCode in GetAllOpCodes()) {
				// A switch has a variable size, see below
				if (opCode.OperandType is OperandType.InlineSwitch or OperandType.InlinePhi)
					continue;
				var instruction = new Instruction(opCode);

				Assert.Equal(opCode.Size + GetOperandSize(opCode.OperandType), instruction.GetSize());
				count++;
			}
			Assert.True(count >= 200, $"Only {count} opcodes were checked");
		}

		[Fact]
		public void SizeOfASwitchDependsOnItsTargets() {
			var target = OpCodes.Nop.ToInstruction();

			// The opcode, the number of targets and 4 bytes for each target
			Assert.Equal(1 + 4, Instruction.Create(OpCodes.Switch, []).GetSize());
			Assert.Equal(1 + 4 + 3 * 4, Instruction.Create(OpCodes.Switch, new[] { target, target, target }).GetSize());
			Assert.Equal(1 + 4, new Instruction(OpCodes.Switch, null).GetSize());
		}

		[Fact]
		public void CreateChecksTheOperandType() {
			Assert.Equal(5, Instruction.Create(OpCodes.Ldc_I4, 5).Operand);
			Assert.Equal((sbyte)-5, Instruction.Create(OpCodes.Ldc_I4_S, (sbyte)-5).Operand);
			Assert.Equal(5L, Instruction.Create(OpCodes.Ldc_I8, 5L).Operand);
			Assert.Equal(1.5f, Instruction.Create(OpCodes.Ldc_R4, 1.5f).Operand);
			Assert.Equal(1.5, Instruction.Create(OpCodes.Ldc_R8, 1.5).Operand);
			Assert.Equal("text", Instruction.Create(OpCodes.Ldstr, "text").Operand);
			Assert.Null(Instruction.Create(OpCodes.Ret).Operand);

			// An operand of another type than the opcode's
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Ldc_I4));
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Ret, 5));
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Ldc_I4, 5L));
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Ldstr, 1.5));
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Ldc_I4, "text"));
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Br, []));
		}

		// The same for the operands that are a part of a module: types, members, signatures, locals, parameters
		// and other instructions
		[Fact]
		public void CreateChecksTheOperandTypeOfMetadataOperands() {
			var module = new ModuleDefUser("Test.dll");
			var typeRef = new TypeRefUser(module, "Ns", "Type", module);
			var methodSig = MethodSig.CreateStatic(module.CorLibTypes.Void, module.CorLibTypes.Int32);
			var methodRef = new MemberRefUser(module, "Method", methodSig, typeRef);
			var fieldRef = new MemberRefUser(module, "Field", new FieldSig(module.CorLibTypes.Int32), typeRef);
			var field = new FieldDefUser("Field", new FieldSig(module.CorLibTypes.Int32));
			var method = new MethodDefUser("Method", methodSig, dnlib.DotNet.MethodAttributes.Static);
			var local = new Local(module.CorLibTypes.Int32);
			var target = OpCodes.Nop.ToInstruction();
			var targets = new List<Instruction> { target };

			Assert.Equal((byte)1, Instruction.Create(OpCodes.Unaligned, (byte)1).Operand);
			Assert.Same(target, Instruction.Create(OpCodes.Br, target).Operand);
			Assert.Same(target, Instruction.Create(OpCodes.Br_S, target).Operand);
			Assert.Same(targets, Instruction.Create(OpCodes.Switch, targets).Operand);
			Assert.Same(typeRef, Instruction.Create(OpCodes.Castclass, typeRef).Operand);
			Assert.Same(module.CorLibTypes.Int32.TypeDefOrRef, Instruction.Create(OpCodes.Box, module.CorLibTypes.Int32).Operand);
			Assert.Same(fieldRef, Instruction.Create(OpCodes.Ldsfld, fieldRef).Operand);
			Assert.Same(methodRef, Instruction.Create(OpCodes.Call, methodRef).Operand);
			Assert.Same(field, Instruction.Create(OpCodes.Ldsfld, (IField)field).Operand);
			Assert.Same(method, Instruction.Create(OpCodes.Call, (IMethod)method).Operand);
			Assert.Same(typeRef, Instruction.Create(OpCodes.Ldtoken, (ITokenOperand)typeRef).Operand);
			Assert.Same(methodSig, Instruction.Create(OpCodes.Calli, methodSig).Operand);
			Assert.Same(method.Parameters[0], Instruction.Create(OpCodes.Ldarg, method.Parameters[0]).Operand);
			Assert.Same(method.Parameters[0], Instruction.Create(OpCodes.Starg_S, method.Parameters[0]).Operand);
			Assert.Same(local, Instruction.Create(OpCodes.Ldloc, local).Operand);
			Assert.Same(local, Instruction.Create(OpCodes.Stloc_S, local).Operand);

			// An opcode that has no operand, or an operand of another kind
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Nop, (byte)1));
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Nop, (sbyte)1));
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Nop, 1.5f));
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Nop, target));
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Call, typeRef));
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Nop, module.CorLibTypes.Int32));
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Castclass, fieldRef));
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Ldsfld, (IMethod)method));
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Call, (IField)field));
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Call, (ITokenOperand)typeRef));
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Call, methodSig));
			// Only the kind of operand is checked: a parameter is accepted where a local is needed
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Nop, method.Parameters[0]));
			Assert.Throws<System.ArgumentException>(() => Instruction.Create(OpCodes.Nop, local));
		}

		// The type of the argument that an ldarg instruction loads. In an instance method, argument 0 is 'this':
		// the declaring type, or a reference to it if it's a struct.
		[Fact]
		public void TypeOfTheArgumentOfAnLdargInstruction() {
			var module = new ModuleDefUser("Test.dll");
			var types = module.CorLibTypes;
			var classType = new TypeDefUser("Ns", "Class", types.Object.TypeDefOrRef);
			var structType = new TypeDefUser("Ns", "Struct", types.GetTypeRef("System", "ValueType"));
			var genericType = new TypeDefUser("Ns", "Generic`1", types.Object.TypeDefOrRef);
			genericType.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			module.Types.Add(classType);
			module.Types.Add(structType);
			module.Types.Add(genericType);
			var staticSig = MethodSig.CreateStatic(types.Void, types.Int32, types.String);
			var instanceSig = MethodSig.CreateInstance(types.Void, types.Int32);

			Assert.Same(types.Int32, OpCodes.Ldarg_0.ToInstruction().GetArgumentType(staticSig, classType));
			Assert.Same(types.String, OpCodes.Ldarg_1.ToInstruction().GetArgumentType(staticSig, classType));
			Assert.Null(OpCodes.Ldarg_2.ToInstruction().GetArgumentType(staticSig, classType));

			Assert.Equal("Ns.Class", OpCodes.Ldarg_0.ToInstruction().GetArgumentType(instanceSig, classType)!.FullName);
			Assert.Same(types.Int32, OpCodes.Ldarg_1.ToInstruction().GetArgumentType(instanceSig, classType));
			Assert.Null(OpCodes.Ldarg_2.ToInstruction().GetArgumentType(instanceSig, classType));
			// 'this' of a struct is a reference, and 'this' of a generic type has the type's own generic parameters
			Assert.Equal("Ns.Struct&", OpCodes.Ldarg_0.ToInstruction().GetArgumentType(instanceSig, structType)!.FullName);
			Assert.Equal("Ns.Generic`1<T>", OpCodes.Ldarg_0.ToInstruction().GetArgumentType(instanceSig, genericType)!.FullName);
			// The declaring type of a method reference can be an instantiated generic type
			var instantiated = new TypeSpecUser(new GenericInstSig(new ClassSig(genericType), types.Int32));
			Assert.Equal("Ns.Generic`1<System.Int32>", OpCodes.Ldarg_0.ToInstruction().GetArgumentType(instanceSig, instantiated)!.FullName);

			// 'this' of a type in another assembly that can't be resolved is a class of that type
			var typeRef = new TypeRefUser(module, "Other", "Type", new AssemblyRefUser("Other"));
			Assert.Equal("Other.Type", OpCodes.Ldarg_0.ToInstruction().GetArgumentType(instanceSig, typeRef)!.FullName);

			// Nothing is known without a signature, and 'this' has no type without a declaring type
			Assert.Null(OpCodes.Ldarg_0.ToInstruction().GetArgumentType(null, classType));
			Assert.Null(OpCodes.Ldarg_0.ToInstruction().GetArgumentType(instanceSig, null));
			Assert.Null(OpCodes.Ldarg_0.ToInstruction().GetArgumentType(instanceSig, new TypeSpecUser()));
			// An instruction that isn't an ldarg has no argument
			Assert.Null(OpCodes.Nop.ToInstruction().GetArgumentType(staticSig, classType));
		}

		[Theory]
		[InlineData(-1, Code.Ldc_I4_M1)]
		[InlineData(0, Code.Ldc_I4_0)]
		[InlineData(1, Code.Ldc_I4_1)]
		[InlineData(2, Code.Ldc_I4_2)]
		[InlineData(3, Code.Ldc_I4_3)]
		[InlineData(4, Code.Ldc_I4_4)]
		[InlineData(5, Code.Ldc_I4_5)]
		[InlineData(6, Code.Ldc_I4_6)]
		[InlineData(7, Code.Ldc_I4_7)]
		[InlineData(8, Code.Ldc_I4_8)]
		[InlineData(9, Code.Ldc_I4_S)]
		[InlineData(-2, Code.Ldc_I4_S)]
		[InlineData(127, Code.Ldc_I4_S)]
		[InlineData(-128, Code.Ldc_I4_S)]
		[InlineData(128, Code.Ldc_I4)]
		[InlineData(-129, Code.Ldc_I4)]
		[InlineData(int.MaxValue, Code.Ldc_I4)]
		public void CreateLdcI4UsesTheShortestInstruction(int value, Code expectedCode) {
			var instruction = Instruction.CreateLdcI4(value);

			Assert.Equal(expectedCode, instruction.OpCode.Code);
			Assert.True(instruction.IsLdcI4());
			Assert.Equal(value, instruction.GetLdcI4Value());
		}

		// The writer writes a Byte operand of ldc.i4.s as it is: its value is that byte as an SByte
		[Theory]
		[InlineData((byte)5, 5)]
		[InlineData((byte)0xFE, -2)]
		public void LdcI4SWithAByteOperandIsTheSameByte(byte operand, int expectedValue) {
			var instruction = new Instruction(OpCodes.Ldc_I4_S, operand);

			Assert.Equal(expectedValue, instruction.GetLdcI4Value());

			var body = new CilBody();
			body.Instructions.Add(instruction);
			body.SimplifyMacros([]);
			Assert.Equal(Code.Ldc_I4, instruction.OpCode.Code);
			Assert.Equal(expectedValue, instruction.Operand);

			// OptimizeMacros() uses the shortest form for it
			var optimized = new Instruction(OpCodes.Ldc_I4_S, operand);
			body.Instructions.Clear();
			body.Instructions.Add(optimized);
			body.OptimizeMacros();
			Assert.Equal(expectedValue, optimized.GetLdcI4Value());
			Assert.Equal(expectedValue == 5 ? Code.Ldc_I4_5 : Code.Ldc_I4_S, optimized.OpCode.Code);
		}

		// The number of values an instruction removes from the stack and puts on it
		static (int pushes, int pops) GetStackUsage(Instruction instruction, bool methodHasReturnValue = false) {
			instruction.CalculateStackUsage(methodHasReturnValue, out int pushes, out int pops);
			return (pushes, pops);
		}

		[Fact]
		public void StackUsageOfSimpleInstructions() {
			Assert.Equal((0, 0), GetStackUsage(OpCodes.Nop.ToInstruction()));
			Assert.Equal((1, 0), GetStackUsage(OpCodes.Ldc_I4_0.ToInstruction()));
			Assert.Equal((1, 2), GetStackUsage(OpCodes.Add.ToInstruction()));
			Assert.Equal((2, 1), GetStackUsage(OpCodes.Dup.ToInstruction()));
			Assert.Equal((0, 1), GetStackUsage(OpCodes.Pop.ToInstruction()));
			Assert.Equal((0, 3), GetStackUsage(OpCodes.Stelem_I4.ToInstruction()));
			Assert.Equal((0, 2), GetStackUsage(OpCodes.Beq.ToInstruction(OpCodes.Nop.ToInstruction())));
			// A push or pop value that isn't a push or pop (an opcode that someone created) is 0
			var odd = new OpCode("odd", 0xF1, 0x02, OperandType.InlineNone, FlowControl.Next, StackBehaviour.Pop1, StackBehaviour.Push1);
			Assert.Equal((0, 0), GetStackUsage(new Instruction(odd)));
		}

		[Fact]
		public void StackUsageOfRetDependsOnTheMethod() {
			Assert.Equal((0, 0), GetStackUsage(OpCodes.Ret.ToInstruction(), methodHasReturnValue: false));
			Assert.Equal((0, 1), GetStackUsage(OpCodes.Ret.ToInstruction(), methodHasReturnValue: true));
		}

		// -1 means: the instruction removes everything from the stack
		[Fact]
		public void LeaveAndEndfinallyEmptyTheStack() {
			Assert.Equal((0, -1), GetStackUsage(OpCodes.Leave.ToInstruction(OpCodes.Nop.ToInstruction())));
			Assert.Equal((0, -1), GetStackUsage(OpCodes.Endfinally.ToInstruction()));

			int stack = 5;
			OpCodes.Leave.ToInstruction(OpCodes.Nop.ToInstruction()).UpdateStack(ref stack);
			Assert.Equal(0, stack);
		}

		static MemberRefUser CreateMethodRef(MethodSig signature) =>
			new(module, "Method", signature, CorLibTypes.GetTypeRef("System", "Console"));

		// A call removes the arguments (and the object of an instance method) and puts the return value on the stack
		[Fact]
		public void StackUsageOfCallsDependsOnTheSignature() {
			var staticVoid = CreateMethodRef(MethodSig.CreateStatic(CorLibTypes.Void, CorLibTypes.Int32, CorLibTypes.String));
			var instanceWithResult = CreateMethodRef(MethodSig.CreateInstance(CorLibTypes.Int32, CorLibTypes.Int32));

			Assert.Equal((0, 2), GetStackUsage(OpCodes.Call.ToInstruction(staticVoid)));
			Assert.Equal((1, 2), GetStackUsage(OpCodes.Call.ToInstruction(instanceWithResult)));
			Assert.Equal((1, 2), GetStackUsage(OpCodes.Callvirt.ToInstruction(instanceWithResult)));
			// newobj creates the object: it isn't an argument, and it's the result
			Assert.Equal((1, 1), GetStackUsage(OpCodes.Newobj.ToInstruction(instanceWithResult)));
			// calli also removes the address of the function
			Assert.Equal((0, 3), GetStackUsage(OpCodes.Calli.ToInstruction(staticVoid.MethodSig!)));
			// No signature: nothing is known
			Assert.Equal((0, 0), GetStackUsage(new Instruction(OpCodes.Call, null)));
			// jmp uses the arguments of the current method, the stack must be empty
			Assert.Equal((0, 0), GetStackUsage(OpCodes.Jmp.ToInstruction(staticVoid)));
		}

		// The CLR also treats valuetype System.Void (a token instead of the element type) as void
		[Fact]
		public void ValueTypeSystemVoidIsVoid() {
			var systemVoid = new ValueTypeSig(CorLibTypes.GetTypeRef("System", "Void"));
			var modifier = CorLibTypes.GetTypeRef("System", "Int32");

			foreach (var type in new TypeSig[] { systemVoid, new CModOptSig(modifier, systemVoid) }) {
				var method = CreateMethodRef(MethodSig.CreateStatic(type, CorLibTypes.Int32));
				Assert.Equal((0, 1), GetStackUsage(OpCodes.Call.ToInstruction(method)));
				Assert.False(new MethodDefUser("M", method.MethodSig).HasReturnType);
			}

			// Other types, eg. a type with the same name in another assembly
			var other = new TypeRefUser(module, "System", "Void", new AssemblyRefUser("Other"));
			var nested = new TypeRefUser(module, "System", "Void", CorLibTypes.GetTypeRef("System", "Console"));
			foreach (var type in new TypeSig[] { new PtrSig(systemVoid), new ValueTypeSig(other), new ValueTypeSig(nested), new ValueTypeSig(modifier) }) {
				var method = CreateMethodRef(MethodSig.CreateStatic(type));
				Assert.Equal((1, 0), GetStackUsage(OpCodes.Call.ToInstruction(method)));
				Assert.True(new MethodDefUser("M", method.MethodSig).HasReturnType);
			}
		}

		[Fact]
		public void UpdateStackAddsPushesAndRemovesPops() {
			int stack = 0;
			OpCodes.Ldc_I4_1.ToInstruction().UpdateStack(ref stack);
			OpCodes.Ldc_I4_2.ToInstruction().UpdateStack(ref stack);
			Assert.Equal(2, stack);
			OpCodes.Add.ToInstruction().UpdateStack(ref stack);
			Assert.Equal(1, stack);
			OpCodes.Ret.ToInstruction().UpdateStack(ref stack, methodHasReturnValue: true);
			Assert.Equal(0, stack);
		}

		[Fact]
		public void BranchKinds() {
			var target = OpCodes.Nop.ToInstruction();

			Assert.True(OpCodes.Br.ToInstruction(target).IsBr());
			Assert.True(OpCodes.Br_S.ToInstruction(target).IsBr());
			Assert.False(OpCodes.Brtrue.ToInstruction(target).IsBr());
			Assert.True(OpCodes.Brtrue_S.ToInstruction(target).IsBrtrue());
			Assert.True(OpCodes.Brfalse.ToInstruction(target).IsBrfalse());
			Assert.True(OpCodes.Leave_S.ToInstruction(target).IsLeave());
			Assert.True(OpCodes.Blt_Un.ToInstruction(target).IsConditionalBranch());
			Assert.True(OpCodes.Brtrue.ToInstruction(target).IsConditionalBranch());
			Assert.False(OpCodes.Br.ToInstruction(target).IsConditionalBranch());
			Assert.False(OpCodes.Leave.ToInstruction(target).IsConditionalBranch());
			Assert.False(OpCodes.Switch.ToInstruction(new[] { target }).IsConditionalBranch());
		}

		[Fact]
		public void LocalOfLdlocAndStlocInstructions() {
			var locals = new LocalList();
			for (int i = 0; i < 6; i++)
				locals.Add(new Local(CorLibTypes.Int32));

			Assert.Same(locals[0], OpCodes.Ldloc_0.ToInstruction().GetLocal(locals));
			Assert.Same(locals[3], OpCodes.Stloc_3.ToInstruction().GetLocal(locals));
			Assert.Same(locals[5], OpCodes.Ldloc_S.ToInstruction(locals[5]).GetLocal(locals));
			Assert.Same(locals[4], OpCodes.Ldloca.ToInstruction(locals[4]).GetLocal(locals));
			Assert.Null(OpCodes.Ldarg_0.ToInstruction().GetLocal(locals));
			// The method has fewer locals than the instruction needs
			Assert.Null(OpCodes.Ldloc_3.ToInstruction().GetLocal(new LocalList()));

			Assert.True(OpCodes.Ldloc_1.ToInstruction().IsLdloc());
			Assert.True(OpCodes.Ldloc.ToInstruction(locals[0]).IsLdloc());
			Assert.False(OpCodes.Ldloca.ToInstruction(locals[0]).IsLdloc());
			Assert.True(OpCodes.Stloc_S.ToInstruction(locals[0]).IsStloc());
			Assert.False(OpCodes.Ldloc_0.ToInstruction().IsStloc());
		}

		[Fact]
		public void ParameterOfLdargAndStargInstructions() {
			// An instance method: parameter 0 is 'this'
			var method = new MethodDefUser("Method", MethodSig.CreateInstance(CorLibTypes.Void, CorLibTypes.Int32, CorLibTypes.String));
			var type = new TypeDefUser("Ns", "Type");
			type.Methods.Add(method);
			var parameters = method.Parameters;
			Assert.Equal(3, parameters.Count);

			Assert.Same(parameters[0], OpCodes.Ldarg_0.ToInstruction().GetParameter(parameters));
			Assert.Same(parameters[2], OpCodes.Ldarg_2.ToInstruction().GetParameter(parameters));
			Assert.Same(parameters[1], OpCodes.Starg.ToInstruction(parameters[1]).GetParameter(parameters));
			Assert.Null(OpCodes.Ldarg_3.ToInstruction().GetParameter(parameters));
			Assert.Null(OpCodes.Ldloc_0.ToInstruction().GetParameter(parameters));

			Assert.Equal(2, OpCodes.Ldarg_2.ToInstruction().GetParameterIndex());
			Assert.Equal(1, OpCodes.Ldarga_S.ToInstruction(parameters[1]).GetParameterIndex());
			Assert.Equal(-1, OpCodes.Nop.ToInstruction().GetParameterIndex());

			Assert.True(OpCodes.Ldarg_1.ToInstruction().IsLdarg());
			Assert.True(OpCodes.Ldarg_S.ToInstruction(parameters[1]).IsLdarg());
			Assert.True(OpCodes.Starg_S.ToInstruction(parameters[1]).IsStarg());
			Assert.False(OpCodes.Ldarga.ToInstruction(parameters[1]).IsLdarg());
			Assert.False(OpCodes.Ldarg_0.ToInstruction().IsStarg());

			// The type of the argument: 'this' is the declaring type, the others are in the signature
			Assert.Equal("System.String", OpCodes.Ldarg_2.ToInstruction().GetArgumentType(method.MethodSig, type)!.FullName);
			Assert.Equal("Ns.Type", OpCodes.Ldarg_0.ToInstruction().GetArgumentType(method.MethodSig, type)!.FullName);
			Assert.Null(OpCodes.Ldarg_3.ToInstruction().GetArgumentType(method.MethodSig, type));
		}

		[Fact]
		public void ExtensionMethodsAcceptNull() {
			Instruction? none = null;

			Assert.Same(OpCodes.Nop, none.GetOpCode());
			Assert.Null(none.GetOperand());
			Assert.Equal(0U, none.GetOffset());
			Assert.Null(new CilBody().GetSequencePoint(none));
		}

		[Fact]
		public void TextOfAnInstruction() {
			var target = OpCodes.Nop.ToInstruction();
			target.Offset = 0x1A;
			var method = CreateMethodRef(MethodSig.CreateStatic(CorLibTypes.Void, CorLibTypes.String));

			Assert.Equal("IL_001A: nop", target.ToString());
			Assert.Equal("IL_0000: br IL_001A", OpCodes.Br.ToInstruction(target).ToString());
			Assert.Equal("IL_0000: ldc.i4 123", OpCodes.Ldc_I4.ToInstruction(123).ToString());
			Assert.Equal("IL_0000: ldstr \"a\\tb\"", OpCodes.Ldstr.ToInstruction("a\tb").ToString());
			Assert.Equal("IL_0000: call System.Void System.Console::Method(System.String)", OpCodes.Call.ToInstruction(method).ToString());
			Assert.Equal("IL_0000: switch (IL_001A,null)", new Instruction(OpCodes.Switch, new Instruction?[] { target, null }).ToString());
		}

		// The text of the operand of every kind of instruction, also if the operand is missing or of another kind
		[Fact]
		public void TextOfEveryKindOfOperand() {
			var types = CorLibTypes;
			var field = new MemberRefUser(module, "Field", new FieldSig(types.Int32), types.GetTypeRef("System", "Console"));
			var local = new Local(types.Int32, "count");
			var unnamedLocal = new Local(types.Int32, null, 3);
			static string Operand(OpCode opCode, object? operand) => InstructionPrinter.GetOperandString(new Instruction(opCode, operand));

			Assert.Equal("", Operand(OpCodes.Nop, null));
			Assert.Equal("System.Int32 System.Console::Field", Operand(OpCodes.Ldsfld, field));
			Assert.Equal("System.Console", Operand(OpCodes.Castclass, types.GetTypeRef("System", "Console")));
			Assert.Equal("System.Int32 System.Console::Field", Operand(OpCodes.Ldtoken, field));
			Assert.Equal("5", Operand(OpCodes.Ldc_I4_S, (sbyte)5));
			Assert.Equal("5", Operand(OpCodes.Ldc_I8, 5L));
			Assert.Equal("1.5", Operand(OpCodes.Ldc_R4, 1.5f));
			Assert.Equal("2.5", Operand(OpCodes.Ldc_R8, 2.5));
			Assert.Equal("System.Void (System.Int32)", Operand(OpCodes.Calli, MethodSig.CreateStatic(types.Void, types.Int32)));
			Assert.Equal("count", Operand(OpCodes.Ldloc, local));
			Assert.Equal("V_3", Operand(OpCodes.Ldloc_S, unnamedLocal));

			// No operand, or an operand that isn't what the instruction needs
			Assert.Equal("null", Operand(OpCodes.Br, null));
			Assert.Equal("null", Operand(OpCodes.Br_S, "not an instruction"));
			Assert.Equal("null", Operand(OpCodes.Call, null));
			Assert.Equal("not a method", Operand(OpCodes.Call, "not a method"));
			Assert.Equal("null", Operand(OpCodes.Ldstr, null));
			Assert.Equal("null", Operand(OpCodes.Switch, null));
			Assert.Equal("null", Operand(OpCodes.Ldloc, null));
			Assert.Equal("", Operand(OpCodes.Ldc_I4, null));

			// The whole instruction, and no instruction
			Assert.Equal("", InstructionPrinter.ToString(null));
			var builder = new System.Text.StringBuilder("load");
			InstructionPrinter.AddOperandString(builder, new Instruction(OpCodes.Ldloc, local));
			InstructionPrinter.AddOperandString(builder, new Instruction(OpCodes.Ldloc, local), " and ");
			Assert.Equal("loadcount and count", builder.ToString());
		}

		// Chars of a string that can't be shown are written like in C#
		[Theory]
		[InlineData("plain", "\"plain\"")]
		[InlineData("", "\"\"")]
		[InlineData("a\"b\\c", "\"a\\\"b\\\\c\"")]
		[InlineData("\a\b\f\n\r\t\v", "\"\\a\\b\\f\\n\\r\\t\\v\"")]
		[InlineData("\u0001\u001F", "\"\\u0001\\u001F\"")]
		public void TextOfAStringOperandHasEscapedChars(string value, string expectedText) =>
			Assert.Equal(expectedText, InstructionPrinter.GetOperandString(new Instruction(OpCodes.Ldstr, value)));

		// An instruction stores a number and not a reference to its opcode: every OpCode instance is the
		// same instance again when it's read, also opcodes that aren't in OpCodes and lots of them
		[Fact]
		public void TheOpCodeOfAnInstructionIsTheInstanceThatWasStored() {
			foreach (var opCode in OpCodes.OneByteOpCodes.Concat(OpCodes.TwoByteOpCodes).Distinct())
				Assert.Same(opCode, new Instruction(opCode).OpCode);
			Assert.Same(OpCodes.Nop, new Instruction().OpCode);

			var created = new List<OpCode>();
			for (int i = 0; i < 2000; i++)
				created.Add(new OpCode("created" + i, 0xF1, (byte)i, OperandType.InlineNone, FlowControl.Next, StackBehaviour.Push0, StackBehaviour.Pop0));
			var instructions = created.Select(a => new Instruction(a)).ToList();
			for (int i = 0; i < created.Count; i++)
				Assert.Same(created[i], instructions[i].OpCode);
			var instruction = instructions[0];
			instruction.OpCode = created[1999];
			Assert.Same(created[1999], instruction.OpCode);
			instruction.OpCode = OpCodes.Ret;
			Assert.Same(OpCodes.Ret, instruction.OpCode);

			// No opcode: it was a null field before, it's still null
			instruction.OpCode = null!;
			Assert.Null(instruction.OpCode);
			Assert.Null(new Instruction(null!).OpCode);
			Assert.Equal(0, instruction.GetSize());
			// Fixed in this commit: ToString() threw a NullReferenceException
			instruction.Offset = 0x12;
			Assert.Equal("IL_0012: ", instruction.ToString());
		}

		[Fact]
		public void CloneCopiesEverythingButSharesTheOperand() {
			var original = OpCodes.Ldstr.ToInstruction("text");
			original.Offset = 12;

			var clone = original.Clone();

			Assert.NotSame(original, clone);
			Assert.Same(original.OpCode, clone.OpCode);
			Assert.Same(original.Operand, clone.Operand);
			Assert.Equal(12U, clone.Offset);
		}

		// An instruction that doesn't load an Int32 constant has no Int32 value
		[Fact]
		public void OnlyLdcI4InstructionsHaveAnInt32Value() =>
			Assert.Throws<System.InvalidOperationException>(() => OpCodes.Ldc_I8.ToInstruction(1L).GetLdcI4Value());

		// The ToInstruction() overloads of an opcode create an instruction with that operand
		[Fact]
		public void ToInstructionCreatesAnInstructionWithTheOperand() {
			Assert.Equal((byte)5, OpCodes.Unaligned.ToInstruction((byte)5).Operand);
			Assert.Equal((sbyte)-5, OpCodes.Ldc_I4_S.ToInstruction((sbyte)-5).Operand);
			Assert.Equal(1.5f, OpCodes.Ldc_R4.ToInstruction(1.5f).Operand);
			Assert.Equal(2.5, OpCodes.Ldc_R8.ToInstruction(2.5).Operand);
			ITokenOperand token = CorLibTypes.Int32.TypeDefOrRef;
			var ldtoken = OpCodes.Ldtoken.ToInstruction(token);
			Assert.Same(OpCodes.Ldtoken, ldtoken.OpCode);
			Assert.Same(token, ldtoken.Operand);
			Assert.Equal("ldc.i4.s", OpCodes.Ldc_I4_S.ToString());
		}
	}
}
