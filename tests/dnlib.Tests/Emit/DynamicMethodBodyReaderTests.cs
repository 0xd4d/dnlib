// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.IO;
using Xunit;
using OpCodes = dnlib.DotNet.Emit.OpCodes;
using ReflectionOpCodes = System.Reflection.Emit.OpCodes;
using dnlib.TestUtils;

namespace dnlib.Tests.Emit {
	/// <summary>
	/// <see cref="DynamicMethodBodyReader"/> reads the code of a <see cref="DynamicMethod"/>: a method that a
	/// running program created with <see cref="ILGenerator"/>. It has no metadata, the reader gets the
	/// code and the objects its tokens stand for from private fields of the runtime's classes.
	/// </summary>
	public class DynamicMethodBodyReaderTests {
		// A module whose core library is the core library of the runtime that runs the tests
		static ModuleDefUser CreateModule() {
			var coreLibrary = new AssemblyRefUser(typeof(object).Assembly.GetName());
			var module = new ModuleDefUser("Test.dll", null, coreLibrary);
			new AssemblyDefUser("Test").Modules.Add(module);
			return module;
		}

		// The reader knows the private fields of .NET and .NET Framework, Mono's classes are different
		static void SkipOnMono() =>
			Assert.SkipWhen(TestRuntime.IsMono, "DynamicMethodBodyReader doesn't support Mono");

		static MethodDef Read(Delegate compiledMethod) {
			SkipOnMono();
			var reader = new DynamicMethodBodyReader(CreateModule(), compiledMethod);
			Assert.True(reader.Read());
			return reader.GetMethod();
		}

		static Code[] GetCodes(MethodDef method) => [.. method.Body!.Instructions.Select(a => a.OpCode.Code)];

		[Fact]
		public void ArgumentsAndArithmetic() {
			var dynamicMethod = new DynamicMethod("Add", typeof(int), [typeof(int), typeof(int)]);
			var il = dynamicMethod.GetILGenerator();
			il.Emit(ReflectionOpCodes.Ldarg_0);
			il.Emit(ReflectionOpCodes.Ldarg_1);
			il.Emit(ReflectionOpCodes.Add);
			il.Emit(ReflectionOpCodes.Ret);
			var add = (Func<int, int, int>)dynamicMethod.CreateDelegate(typeof(Func<int, int, int>));
			Assert.Equal(5, add(2, 3));

			var method = Read(add);

			Assert.Equal([Code.Ldarg_0, Code.Ldarg_1, Code.Add, Code.Ret], GetCodes(method));
			Assert.True(method.IsStatic);
			Assert.Equal("System.Int32", method.MethodSig.RetType.FullName);
			Assert.Equal(new[] { "System.Int32", "System.Int32" }, method.MethodSig.Params.Select(a => a.FullName));
			Assert.Same(method.Parameters[0], method.Body!.Instructions[0].GetParameter(method.Parameters));
		}

		public static int StaticField = 7;
		public static int Twice(int value) => value * 2;

		// Every kind of operand that's a token in a normal method: here it's an index into the dynamic
		// method's list of objects
		[Fact]
		public void MethodFieldTypeAndStringOperands() {
			var dynamicMethod = new DynamicMethod("Operands", typeof(string), Type.EmptyTypes, typeof(DynamicMethodBodyReaderTests).Module);
			var il = dynamicMethod.GetILGenerator();
			il.DeclareLocal(typeof(int));
			il.DeclareLocal(typeof(string[]));
			il.Emit(ReflectionOpCodes.Ldsfld, typeof(DynamicMethodBodyReaderTests).GetField(nameof(StaticField))!);
			il.Emit(ReflectionOpCodes.Call, typeof(DynamicMethodBodyReaderTests).GetMethod(nameof(Twice))!);
			il.Emit(ReflectionOpCodes.Stloc_0);
			il.Emit(ReflectionOpCodes.Ldc_I4_1);
			il.Emit(ReflectionOpCodes.Newarr, typeof(string));
			il.Emit(ReflectionOpCodes.Stloc_1);
			il.Emit(ReflectionOpCodes.Ldstr, "text");
			il.Emit(ReflectionOpCodes.Ldloca_S, (byte)0);
			il.Emit(ReflectionOpCodes.Call, typeof(int).GetMethod(nameof(int.ToString), Type.EmptyTypes)!);
			il.Emit(ReflectionOpCodes.Call, typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string)])!);
			il.Emit(ReflectionOpCodes.Ret);
			var operands = (Func<string>)dynamicMethod.CreateDelegate(typeof(Func<string>));
			Assert.Equal("text14", operands());

			var method = Read(operands);
			var instructions = method.Body!.Instructions;

			Assert.Equal(new[] { "System.Int32", "System.String[]" }, method.Body.Variables.Select(a => a.Type.FullName));
			var field = Assert.IsType<IField>(instructions[0].Operand, exactMatch: false);
			Assert.Equal("System.Int32 dnlib.Tests.Emit.DynamicMethodBodyReaderTests::StaticField", field.FullName);
			var calledMethod = Assert.IsType<IMethod>(instructions[1].Operand, exactMatch: false);
			Assert.Equal("System.Int32 dnlib.Tests.Emit.DynamicMethodBodyReaderTests::Twice(System.Int32)", calledMethod.FullName);
			var elementType = Assert.IsType<ITypeDefOrRef>(instructions.Single(a => a.OpCode == OpCodes.Newarr).Operand, exactMatch: false);
			Assert.Equal("System.String", elementType.FullName);
			Assert.Equal("text", instructions.Single(a => a.OpCode == OpCodes.Ldstr).Operand);
			Assert.Same(method.Body.Variables[0], instructions.Single(a => a.OpCode == OpCodes.Ldloca_S).Operand);
		}

		// The ILGenerator of a DynamicMethod can't create a filter on .NET Framework (NotSupportedException)
#if NET
		static readonly bool hasFilter = true;
#else
		static readonly bool hasFilter = false;
#endif

		// try { throw } filter { ... } handler { ... } / try { } catch (Exception) { } / try { } finally { }
		// Without a filter, the first handler is catch (InvalidOperationException).
		static Func<int, int> CreateMethodWithExceptionHandlers() {
			var dynamicMethod = new DynamicMethod("Handlers", typeof(int), [typeof(int)]);
			var il = dynamicMethod.GetILGenerator();
			var result = il.DeclareLocal(typeof(int));

			il.BeginExceptionBlock();
			il.BeginExceptionBlock();
			il.BeginExceptionBlock();
			il.Emit(ReflectionOpCodes.Ldarg_0);
			il.Emit(ReflectionOpCodes.Ldc_I4_1);
			var noThrow = il.DefineLabel();
			il.Emit(ReflectionOpCodes.Bne_Un_S, noThrow);
			il.Emit(ReflectionOpCodes.Newobj, typeof(InvalidOperationException).GetConstructor(Type.EmptyTypes)!);
			il.Emit(ReflectionOpCodes.Throw);
			il.MarkLabel(noThrow);
			if (hasFilter) {
				// The filter handles the exception if the argument is 1 (it always is when there's an exception)
				il.BeginExceptFilterBlock();
				il.Emit(ReflectionOpCodes.Pop);
				il.Emit(ReflectionOpCodes.Ldarg_0);
				il.Emit(ReflectionOpCodes.Ldc_I4_1);
				il.Emit(ReflectionOpCodes.Ceq);
				il.BeginCatchBlock(null);
			}
			else
				il.BeginCatchBlock(typeof(InvalidOperationException));
			il.Emit(ReflectionOpCodes.Pop);
			il.Emit(ReflectionOpCodes.Ldc_I4, 100);
			il.Emit(ReflectionOpCodes.Stloc, result);
			il.EndExceptionBlock();
			il.BeginCatchBlock(typeof(Exception));
			il.Emit(ReflectionOpCodes.Pop);
			il.EndExceptionBlock();
			il.BeginFinallyBlock();
			il.Emit(ReflectionOpCodes.Ldloc, result);
			il.Emit(ReflectionOpCodes.Ldc_I4_1);
			il.Emit(ReflectionOpCodes.Add);
			il.Emit(ReflectionOpCodes.Stloc, result);
			il.EndExceptionBlock();
			il.Emit(ReflectionOpCodes.Ldloc, result);
			il.Emit(ReflectionOpCodes.Ret);
			return (Func<int, int>)dynamicMethod.CreateDelegate(typeof(Func<int, int>));
		}

		[Fact]
		public void ExceptionHandlers() {
			var handlers = CreateMethodWithExceptionHandlers();
			Assert.Equal(1, handlers(0));
			Assert.Equal(101, handlers(1));

			var method = Read(handlers);
			var body = method.Body!;

			var firstHandlerType = hasFilter ? ExceptionHandlerType.Filter : ExceptionHandlerType.Catch;
			Assert.Equal(new[] { firstHandlerType, ExceptionHandlerType.Catch, ExceptionHandlerType.Finally }, body.ExceptionHandlers.Select(a => a.HandlerType));
			var filter = body.ExceptionHandlers[0];
			var catchHandler = body.ExceptionHandlers[1];
			var finallyHandler = body.ExceptionHandlers[2];
			Assert.Equal("System.Exception", catchHandler.CatchType!.FullName);
			if (hasFilter) {
				// Fixed in c58fd04b: the filter's start wasn't read. The filter is between the try block and its handler.
				Assert.NotNull(filter.FilterStart);
				Assert.Same(filter.TryEnd, filter.FilterStart);
				Assert.Equal(Code.Pop, filter.FilterStart.OpCode.Code);
				Assert.Equal(Code.Endfilter, body.Instructions[body.Instructions.IndexOf(filter.HandlerStart!) - 1].OpCode.Code);
			}
			else
				Assert.Equal("System.InvalidOperationException", filter.CatchType!.FullName);
			// The 3 try blocks start at the same instruction, and each one contains the one before it
			Assert.Same(body.Instructions[0], filter.TryStart);
			Assert.Same(filter.TryStart, catchHandler.TryStart);
			Assert.Same(filter.TryStart, finallyHandler.TryStart);
			Assert.True(filter.HandlerEnd!.Offset <= catchHandler.TryEnd!.Offset);
			Assert.True(catchHandler.HandlerEnd!.Offset <= finallyHandler.TryEnd!.Offset);
		}

		// The method that was read can be added to a module, written to a file and run
		[Fact]
		public void MethodThatWasReadRunsInAnAssembly() {
			SkipOnMono();
			var module = CreateModule();
			var reader = new DynamicMethodBodyReader(module, CreateMethodWithExceptionHandlers());
			Assert.True(reader.Read());
			var method = reader.GetMethod();
			method.Name = "Handlers";
			method.Attributes = MethodAttributes.Public | MethodAttributes.Static;
			var type = new TypeDefUser("Ns", "Type", module.CorLibTypes.Object.TypeDefOrRef);
			type.Attributes = TypeAttributes.Public;
			module.Types.Add(type);
			type.Methods.Add(method);
			var stream = new System.IO.MemoryStream();
			module.Write(stream);

			using var loaded = new dnlib.TestUtils.LoadedAssembly(stream.ToArray());
			var runtimeMethod = loaded.Assembly.GetType("Ns.Type")!.GetMethod("Handlers")!;
			Assert.Equal(1, runtimeMethod.Invoke(null, [0]));
			Assert.Equal(101, runtimeMethod.Invoke(null, [1]));
		}

		public class GenericHolder<T> {
			public static T Value = default!;
			public static T Echo(T value) => value;
		}

		// The locals of a dynamic method aren't stored with tokens: a class is stored as the address of the
		// runtime's own data about the type, which the reader converts back to the type
		[Fact]
		public void LocalsOfClassAndStructTypes() {
			var dynamicMethod = new DynamicMethod("Locals", typeof(void), Type.EmptyTypes);
			var il = dynamicMethod.GetILGenerator();
			il.DeclareLocal(typeof(Guid));
			il.DeclareLocal(typeof(System.Text.StringBuilder));
			il.DeclareLocal(typeof(System.Collections.Generic.List<string>));
			il.DeclareLocal(typeof(DynamicMethodBodyReaderTests));
			il.DeclareLocal(typeof(GenericHolder<int>[]));
			il.Emit(ReflectionOpCodes.Ret);
			var locals = (Action)dynamicMethod.CreateDelegate(typeof(Action));
			locals();

			var method = Read(locals);

			Assert.Equal(new[] {
				"System.Guid",
				"System.Text.StringBuilder",
				"System.Collections.Generic.List`1<System.String>",
				"dnlib.Tests.Emit.DynamicMethodBodyReaderTests",
				"dnlib.Tests.Emit.DynamicMethodBodyReaderTests/GenericHolder`1<System.Int32>[]",
			}, method.Body!.Variables.Select(a => a.Type.FullName));
			Assert.True(method.Body.Variables[0].Type.IsValueType);
			Assert.False(method.Body.Variables[1].Type.IsValueType);
		}

		// A member of an instantiated generic type is stored with its type
		[Fact]
		public void MembersOfAGenericType() {
			var dynamicMethod = new DynamicMethod("Generic", typeof(int), Type.EmptyTypes, typeof(DynamicMethodBodyReaderTests).Module);
			var il = dynamicMethod.GetILGenerator();
			il.Emit(ReflectionOpCodes.Ldc_I4_3);
			il.Emit(ReflectionOpCodes.Stsfld, typeof(GenericHolder<int>).GetField(nameof(GenericHolder<>.Value))!);
			il.Emit(ReflectionOpCodes.Ldsfld, typeof(GenericHolder<int>).GetField(nameof(GenericHolder<>.Value))!);
			il.Emit(ReflectionOpCodes.Call, typeof(GenericHolder<int>).GetMethod(nameof(GenericHolder<>.Echo))!);
			il.Emit(ReflectionOpCodes.Ret);
			var generic = (Func<int>)dynamicMethod.CreateDelegate(typeof(Func<int>));
			Assert.Equal(3, generic());

			var instructions = Read(generic).Body!.Instructions;

			const string holder = "dnlib.Tests.Emit.DynamicMethodBodyReaderTests/GenericHolder`1<System.Int32>";
			var field = Assert.IsType<MemberRef>(instructions[1].Operand, exactMatch: false);
			Assert.Equal(holder, field.DeclaringType!.FullName);
			Assert.Equal("Value", field.Name);
			// The signature is the one of the definition: the field's type is the generic parameter T
			Assert.Equal(ElementType.Var, field.FieldSig!.Type.ElementType);
			var calledMethod = Assert.IsType<MemberRef>(instructions[3].Operand, exactMatch: false);
			Assert.Equal(holder, calledMethod.DeclaringType!.FullName);
			Assert.Equal("Echo", calledMethod.Name);
			Assert.Equal(ElementType.Var, calledMethod.MethodSig!.RetType.ElementType);
		}

		// ldtoken of a type, a method and a field, and a call of an instantiated generic method
		[Fact]
		public void TokenOperandsAndAGenericMethod() {
			var dynamicMethod = new DynamicMethod("Tokens", typeof(int[]), Type.EmptyTypes, typeof(DynamicMethodBodyReaderTests).Module);
			var il = dynamicMethod.GetILGenerator();
			il.Emit(ReflectionOpCodes.Ldtoken, typeof(Guid));
			il.Emit(ReflectionOpCodes.Pop);
			il.Emit(ReflectionOpCodes.Ldtoken, typeof(DynamicMethodBodyReaderTests).GetMethod(nameof(Twice))!);
			il.Emit(ReflectionOpCodes.Pop);
			il.Emit(ReflectionOpCodes.Ldtoken, typeof(DynamicMethodBodyReaderTests).GetField(nameof(StaticField))!);
			il.Emit(ReflectionOpCodes.Pop);
			il.Emit(ReflectionOpCodes.Call, typeof(Array).GetMethod(nameof(Array.Empty))!.MakeGenericMethod(typeof(int)));
			il.Emit(ReflectionOpCodes.Ret);
			var tokens = (Func<int[]>)dynamicMethod.CreateDelegate(typeof(Func<int[]>));
			Assert.Empty(tokens());

			var instructions = Read(tokens).Body!.Instructions;

			Assert.Equal("System.Guid", Assert.IsType<ITypeDefOrRef>(instructions[0].Operand, exactMatch: false).FullName);
			Assert.Equal("System.Int32 dnlib.Tests.Emit.DynamicMethodBodyReaderTests::Twice(System.Int32)", Assert.IsType<IMethod>(instructions[2].Operand, exactMatch: false).FullName);
			Assert.Equal("System.Int32 dnlib.Tests.Emit.DynamicMethodBodyReaderTests::StaticField", Assert.IsType<IField>(instructions[4].Operand, exactMatch: false).FullName);
			var emptyArray = Assert.IsType<MethodSpec>(instructions[6].Operand, exactMatch: false);
			Assert.Equal("System.Array", emptyArray.DeclaringType!.FullName);
			Assert.Equal("System.Int32", Assert.Single(emptyArray.GenericInstMethodSig.GenericArguments).FullName);
		}

		// An indirect call has the signature of the called method as its operand
		[Fact]
		public void IndirectCallHasASignature() {
			var dynamicMethod = new DynamicMethod("Indirect", typeof(int), Type.EmptyTypes, typeof(DynamicMethodBodyReaderTests).Module);
			var il = dynamicMethod.GetILGenerator();
			il.Emit(ReflectionOpCodes.Ldc_I4, 21);
			il.Emit(ReflectionOpCodes.Ldftn, typeof(DynamicMethodBodyReaderTests).GetMethod(nameof(Twice))!);
			il.EmitCalli(ReflectionOpCodes.Calli, System.Reflection.CallingConventions.Standard, typeof(int), [typeof(int)], null);
			il.Emit(ReflectionOpCodes.Ret);
			var indirect = (Func<int>)dynamicMethod.CreateDelegate(typeof(Func<int>));
			Assert.Equal(42, indirect());

			var instructions = Read(indirect).Body!.Instructions;

			Assert.Equal(Code.Calli, instructions[2].OpCode.Code);
			var signature = Assert.IsType<MethodSig>(instructions[2].Operand);
			Assert.Equal("System.Int32", signature.RetType.FullName);
			Assert.Equal("System.Int32", Assert.Single(signature.Params).FullName);
			Assert.False(signature.HasThis);
		}

		// The code of a method that's created with DynamicILInfo is a byte array, and so are its exception
		// handlers, in the format of a method body in a file: "small" (12 bytes per handler) or "fat" (24).
		//
		//   IL_0000: nop           try {
		//   IL_0001: leave.s IL_0006
		//   IL_0003: pop           } catch (Exception) {
		//   IL_0004: leave.s IL_0006   }
		//   IL_0006: ldc.i4.5
		//   IL_0007: ret
		static Func<int> CreateMethodFromBytes(bool fatExceptionHandlers) {
			var dynamicMethod = new DynamicMethod("FromBytes", typeof(int), Type.EmptyTypes);
			var info = dynamicMethod.GetDynamicILInfo();
			info.SetCode([0x00, 0xDE, 0x03, 0x26, 0xDE, 0x00, 0x1B, 0x2A], 1);
			info.SetLocalSignature(SignatureHelper.GetLocalVarSigHelper().GetSignature());
			var exceptionToken = LittleEndian.GetBytes(info.GetTokenFor(typeof(Exception).TypeHandle));
			byte[] handlers;
			if (fatExceptionHandlers) {
				handlers = [
					0x41, 28, 0, 0,                 // fat exception handlers, 4 + 24 bytes
					0, 0, 0, 0,                     // catch
					0, 0, 0, 0, 3, 0, 0, 0,         // try: offset 0, 3 bytes
					3, 0, 0, 0, 3, 0, 0, 0,
					.. exceptionToken,         // handler: offset 3, 3 bytes
				];
			}
			else {
				handlers = [
					0x01, 16, 0, 0,                 // exception handlers, 4 + 12 bytes
					0, 0,                           // catch
					0, 0, 3,                        // try: offset 0, 3 bytes
					3, 0, 3,
					.. exceptionToken,                        // handler: offset 3, 3 bytes
				];
			}
			info.SetExceptions(handlers);
			return (Func<int>)dynamicMethod.CreateDelegate(typeof(Func<int>));
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ExceptionHandlersOfAMethodThatWasCreatedFromBytes(bool fatExceptionHandlers) {
			// Mono can't create such a method
			SkipOnMono();
			var fromBytes = CreateMethodFromBytes(fatExceptionHandlers);
			Assert.Equal(5, fromBytes());

			var body = Read(fromBytes).Body!;

			Assert.Equal(new[] { Code.Nop, Code.Leave_S, Code.Pop, Code.Leave_S, Code.Ldc_I4_5, Code.Ret }, body.Instructions.Select(a => a.OpCode.Code));
			var handler = Assert.Single(body.ExceptionHandlers);
			Assert.Equal(ExceptionHandlerType.Catch, handler.HandlerType);
			Assert.Equal("System.Exception", handler.CatchType!.FullName);
			Assert.Same(body.Instructions[0], handler.TryStart);
			Assert.Same(body.Instructions[2], handler.TryEnd);
			Assert.Same(body.Instructions[2], handler.HandlerStart);
			Assert.Same(body.Instructions[4], handler.HandlerEnd);
		}

		// The runtime calculates the number of fat handlers as (size - 4) / 24 with signed integers: a size less
		// than 4 is no handler, whatever follows the header. Fixed in this commit: dnlib used unsigned integers,
		// got 43690 handlers and read the bytes after the header as handlers (here it threw
		// InvalidOperationException since no instruction is at offset 0x100).
		[Theory]
		[InlineData(0)]
		[InlineData(3)]
		public void FatExceptionHandlersWithASizeLessThan4AreNoHandlers(byte size) {
			SkipOnMono();
			var dynamicMethod = new DynamicMethod("NoHandlers", typeof(int), Type.EmptyTypes);
			var info = dynamicMethod.GetDynamicILInfo();
			info.SetCode([0x1B, 0x2A], 1);     // ldc.i4.5, ret
			info.SetLocalSignature(SignatureHelper.GetLocalVarSigHelper().GetSignature());
			info.SetExceptions([
				0x41, size, 0, 0,               // fat exception handlers
				2, 0, 0, 0,                     // finally
				0, 1, 0, 0, 3, 0, 0, 0,         // try: offset 0x100, 3 bytes
				3, 1, 0, 0, 3, 0, 0, 0,         // handler: offset 0x103, 3 bytes
				0, 0, 0, 0,
			]);
			var noHandlers = (Func<int>)dynamicMethod.CreateDelegate(typeof(Func<int>));
			// The runtime doesn't see a handler: the JIT compiler would reject one that's outside the code
			Assert.Equal(5, noHandlers());

			var body = Read(noHandlers).Body!;

			Assert.Equal(new[] { Code.Ldc_I4_5, Code.Ret }, body.Instructions.Select(a => a.OpCode.Code));
			Assert.Empty(body.ExceptionHandlers);
		}

		// Reads a method with the code ldc.i4.5, ret that isn't compiled: the runtime would reject the values below
		static CilBody ReadUncompiled(int maxStack, byte[]? exceptionHandlers) => ReadUncompiled([0x1B, 0x2A], maxStack, exceptionHandlers);

		static CilBody ReadUncompiled(byte[] code, int maxStack, byte[]? exceptionHandlers) {
			SkipOnMono();
			var dynamicMethod = new DynamicMethod("Uncompiled", typeof(int), Type.EmptyTypes);
			var info = dynamicMethod.GetDynamicILInfo();
			info.SetCode(code, maxStack);
			info.SetLocalSignature(SignatureHelper.GetLocalVarSigHelper().GetSignature());
			if (exceptionHandlers is not null)
				info.SetExceptions(exceptionHandlers);
			var reader = new DynamicMethodBodyReader(CreateModule(), dynamicMethod);
			Assert.True(reader.Read());
			var body = reader.GetMethod().Body!;
			// The same value is used when it's restored
			var other = new MethodDefUser("Other", MethodSig.CreateStatic(CreateModule().CorLibTypes.Int32)) { Body = new CilBody() };
			reader.RestoreMethod(other);
			Assert.Equal(body.MaxStack, other.Body.MaxStack);
			return body;
		}

		// DynamicILInfo.SetCode() accepts any value. It was an OverflowException in a checked build if it was negative, and
		// the low 16 bits in a release build.
		[Theory]
		[InlineData(5, 5)]
		[InlineData(0x10000, 0xFFFF)]
		[InlineData(-1, 0xFFFF)]
		[InlineData(-0x10000, 0xFFFF)]
		[InlineData(int.MinValue, 0xFFFF)]
		public void MaxStackThatDoesNotFitIsTheMaxValue(int maxStack, int expected) =>
			Assert.Equal(expected, ReadUncompiled(maxStack, null).MaxStack);

		// The number of handlers is 16 bits like in the runtime, and the end of a block can wrap around. Both were an
		// OverflowException in a checked build.
		[Theory]
		[InlineData(28U, 1U, 1U)]
		// 699050 handlers
		[InlineData(0xFFFFFFU, 1U, 1U)]
		[InlineData(28U, 0xFFFFFFFFU, 1U)]
		[InlineData(28U, 1U, 0xFFFFFFFFU)]
		public void FatExceptionHandlerWithABigSizeOrLength(uint size, uint tryLength, uint handlerLength) {
			var body = ReadUncompiled(1, [
				.. LittleEndian.GetBytes(0x41 | size << 8),     // fat exception handlers
				2, 0, 0, 0,                                     // finally
				1, 0, 0, 0, .. LittleEndian.GetBytes(tryLength),
				1, 0, 0, 0, .. LittleEndian.GetBytes(handlerLength),
				0, 0, 0, 0,
			]);

			var handler = Assert.Single(body.ExceptionHandlers);
			Assert.Same(body.Instructions[1], handler.TryStart);
			Assert.Same(body.Instructions[1], handler.HandlerStart);
			// 1 + 0xFFFFFFFF is 0
			Assert.Same(tryLength == 1 ? null : body.Instructions[0], handler.TryEnd);
			Assert.Same(handlerLength == 1 ? null : body.Instructions[0], handler.HandlerEnd);
		}

		// See MethodBodyReaderTests.EndInsideAnInstructionIsTheEndOfTheInstruction
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void EndInsideAnInstructionIsTheEndOfTheInstruction(bool fat) {
			// ldc.i4 1 (offset 0); ldc.i4 2 (offset 5); pop (offset 10); ret. The try block ends at 2, the handler at 7.
			var body = ReadUncompiled([0x20, 1, 0, 0, 0, 0x20, 2, 0, 0, 0, 0x26, 0x2A], 8, fat ?
				[0x41, 28, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 5, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0] :
				[0x01, 16, 0, 0, 2, 0, 0, 0, 2, 5, 0, 2, 0, 0, 0, 0]);

			var handler = Assert.Single(body.ExceptionHandlers);
			Assert.Same(body.Instructions[1], handler.TryEnd);
			Assert.Same(body.Instructions[2], handler.HandlerEnd);
		}

		// Fixed in e19fba56: the reader gets the code from private fields of two runtime classes, one for methods
		// created with ILGenerator and one for DynamicILInfo. Both have fields with the same names (eg. m_code),
		// and the reader kept the field of the class it saw first: reading a method of the other kind threw.
		[Fact]
		public void BothKindsOfDynamicMethodsAreReadInAnyOrder() {
			// Mono can't create a method with DynamicILInfo
			SkipOnMono();
			var dynamicMethod = new DynamicMethod("Seven", typeof(int), Type.EmptyTypes);
			var il = dynamicMethod.GetILGenerator();
			il.Emit(ReflectionOpCodes.Ldc_I4_7);
			il.Emit(ReflectionOpCodes.Ret);
			var fromILGenerator = (Func<int>)dynamicMethod.CreateDelegate(typeof(Func<int>));
			var fromBytes = CreateMethodFromBytes(fatExceptionHandlers: false);

			for (int i = 0; i < 2; i++) {
				Assert.Equal([Code.Ldc_I4_7, Code.Ret], GetCodes(Read(fromILGenerator)));
				Assert.Equal([Code.Nop, Code.Leave_S, Code.Pop, Code.Leave_S, Code.Ldc_I4_5, Code.Ret], GetCodes(Read(fromBytes)));
			}
		}

		// The same method read with the option that lets the runtime find the declaring type of a member handle
		[Fact]
		public void MembersAreReadWithTheOptionThatGuessesTheirDeclaringType() {
			SkipOnMono();
			var dynamicMethod = new DynamicMethod("Guess", typeof(int), Type.EmptyTypes, typeof(DynamicMethodBodyReaderTests).Module);
			var il = dynamicMethod.GetILGenerator();
			il.Emit(ReflectionOpCodes.Ldsfld, typeof(DynamicMethodBodyReaderTests).GetField(nameof(StaticField))!);
			il.Emit(ReflectionOpCodes.Call, typeof(DynamicMethodBodyReaderTests).GetMethod(nameof(Twice))!);
			il.Emit(ReflectionOpCodes.Ret);
			var guess = (Func<int>)dynamicMethod.CreateDelegate(typeof(Func<int>));
			var module = CreateModule();

			var reader = new DynamicMethodBodyReader(module, guess, new Importer(module, ImporterOptions.TryToUseDefs), DynamicMethodBodyReaderOptions.GuessDeclaringType);
			Assert.True(reader.Read());
			var instructions = reader.GetMethod().Body!.Instructions;

			Assert.Equal("System.Int32 dnlib.Tests.Emit.DynamicMethodBodyReaderTests::StaticField", Assert.IsType<IField>(instructions[0].Operand, exactMatch: false).FullName);
			Assert.Equal("System.Int32 dnlib.Tests.Emit.DynamicMethodBodyReaderTests::Twice(System.Int32)", Assert.IsType<IMethod>(instructions[1].Operand, exactMatch: false).FullName);
		}

		// The constructor with an importer, and RestoreMethod() that puts the code into a method of a module
		[Fact]
		public void TheBodyIsRestoredIntoAMethod() {
			SkipOnMono();
			var dynamicMethod = new DynamicMethod("Seven", typeof(int), Type.EmptyTypes);
			var il = dynamicMethod.GetILGenerator();
			il.Emit(ReflectionOpCodes.Ldc_I4_7);
			il.Emit(ReflectionOpCodes.Ret);
			var seven = (Func<int>)dynamicMethod.CreateDelegate(typeof(Func<int>));
			var module = CreateModule();
			// The instructions, locals and exception handlers are put into the body that the method has
			var method = new MethodDefUser("Seven", MethodSig.CreateStatic(module.CorLibTypes.Int32)) { Body = new CilBody() };

			var reader = new DynamicMethodBodyReader(module, seven, new Importer(module));
			Assert.True(reader.Read());
			reader.RestoreMethod(method);

			Assert.Equal([Code.Ldc_I4_7, Code.Ret], GetCodes(method));
			Assert.True(method.Body.InitLocals);
			Assert.True(method.Body.MaxStack >= 1);
		}

		// The parameter operands are the parameters of the method the body is restored into, not of the reader's method
		[Fact]
		public void RestoredParameterOperandsAreTheParametersOfTheMethod() {
			SkipOnMono();
			var dynamicMethod = new DynamicMethod("Second", typeof(int), [typeof(int), typeof(int)]);
			var il = dynamicMethod.GetILGenerator();
			// ldarg.s has a Parameter operand (ldarg.1 has none)
			il.Emit(ReflectionOpCodes.Ldarg_S, (byte)1);
			il.Emit(ReflectionOpCodes.Ret);
			var second = (Func<int, int, int>)dynamicMethod.CreateDelegate(typeof(Func<int, int, int>));
			var module = CreateModule();
			var method = new MethodDefUser("Second", MethodSig.CreateStatic(module.CorLibTypes.Int32, module.CorLibTypes.Int32, module.CorLibTypes.Int32)) { Body = new CilBody() };

			var reader = new DynamicMethodBodyReader(module, second, new Importer(module));
			Assert.True(reader.Read());
			reader.RestoreMethod(method);

			var parameter = Assert.IsType<Parameter>(method.Body.Instructions[0].Operand);
			Assert.Same(method.Parameters[1], parameter);
			Assert.Same(method, parameter.Method);
		}

		// The reader only reads a dynamic method or a delegate of one
		[Fact]
		public void OnlyADynamicMethodIsRead() {
			SkipOnMono();
			var module = CreateModule();

			Assert.Throws<ArgumentNullException>(() => new DynamicMethodBodyReader(module, null!));
			Assert.ThrowsAny<Exception>(() => new DynamicMethodBodyReader(module, "not a method"));
			Assert.ThrowsAny<Exception>(() => new DynamicMethodBodyReader(module, (Func<int>)(() => 1)));
		}

		// A dynamic method that calls another dynamic method: the other method has no token, the reader can't read it
		[Fact]
		public void ACallOfAnotherDynamicMethodIsNotRead() {
			SkipOnMono();
			var callee = new DynamicMethod("Callee", typeof(int), Type.EmptyTypes);
			var calleeIL = callee.GetILGenerator();
			calleeIL.Emit(ReflectionOpCodes.Ldc_I4_1);
			calleeIL.Emit(ReflectionOpCodes.Ret);
			var caller = new DynamicMethod("Caller", typeof(int), Type.EmptyTypes);
			var il = caller.GetILGenerator();
			il.Emit(ReflectionOpCodes.Call, callee);
			il.Emit(ReflectionOpCodes.Ret);
			var callerDelegate = (Func<int>)caller.CreateDelegate(typeof(Func<int>));
			Assert.Equal(1, callerDelegate());

			var reader = new DynamicMethodBodyReader(CreateModule(), callerDelegate);

			Assert.ThrowsAny<Exception>(() => reader.Read());
		}

		public static int VarArgs(__arglist) => new ArgIterator(__arglist).GetRemainingCount();

		// A call of a method with a variable number of arguments has the types of the extra arguments: the operand
		// is a reference to the method with those types after the sentinel. The method isn't called, the runtime
		// supports such calls only on Windows.
		// Fixed in this commit: the operand was the method itself, without the types of the extra arguments, so the
		// call didn't match the arguments on the stack.
		[Fact]
		public void CallOfAVarArgMethodHasTheTypesOfTheExtraArguments() {
			SkipOnMono();
			var dynamicMethod = new DynamicMethod("CallVarArgs", typeof(int), Type.EmptyTypes, typeof(DynamicMethodBodyReaderTests).Module);
			var il = dynamicMethod.GetILGenerator();
			il.Emit(ReflectionOpCodes.Ldc_I4_1);
			il.Emit(ReflectionOpCodes.Ldstr, "text");
			il.EmitCall(ReflectionOpCodes.Call, typeof(DynamicMethodBodyReaderTests).GetMethod(nameof(VarArgs))!, [typeof(int), typeof(string)]);
			il.Emit(ReflectionOpCodes.Ret);
			var callVarArgs = (Func<int>)dynamicMethod.CreateDelegate(typeof(Func<int>));

			var call = Read(callVarArgs).Body!.Instructions.Single(a => a.OpCode.Code == Code.Call);

			var method = Assert.IsType<MemberRef>(call.Operand, exactMatch: false);
			Assert.Equal("VarArgs", method.Name);
			Assert.Equal("dnlib.Tests.Emit.DynamicMethodBodyReaderTests", method.DeclaringType!.FullName);
			Assert.Empty(method.MethodSig!.Params);
			Assert.Equal(dnlib.DotNet.CallingConvention.VarArg, method.MethodSig.CallingConvention & dnlib.DotNet.CallingConvention.Mask);
			Assert.Equal(new[] { "System.Int32", "System.String" }, method.MethodSig.ParamsAfterSentinel!.Select(a => a.FullName));
		}

		public class EmitCallTarget<T> {
			public static T Get(T value) => value;
		}
		public interface IWithInParameter {
			int Get(in int value);
		}
		sealed class WithInParameter : IWithInParameter {
			public int Get(in int value) => value + 1;
		}
		static int refReadonlyValue = 8;
		public static ref readonly int GetRefReadonly() => ref refReadonlyValue;

		// ILGenerator.EmitCall() stores the call's signature with every method, not only with vararg methods. The CLR ignores it:
		// the operand must be the same as the operand of Emit().
		// Fixed in this commit: the operand had the signature of the call (type arguments, no modifiers, or a random type of the
		// module as the modifier), which isn't the signature of any method.
		[Theory]
		[InlineData("generic")]
		[InlineData("in")]
		[InlineData("ref readonly")]
		public void EmitCallAndEmitHaveTheSameOperand(string kind) {
			SkipOnMono();
			IMethod ReadOperand(bool useEmitCall) {
				var parameters = kind == "in" ? [typeof(IWithInParameter)] : Type.EmptyTypes;
				var dynamicMethod = new DynamicMethod("EmitCall", typeof(int), parameters, typeof(DynamicMethodBodyReaderTests).Module, skipVisibility: true);
				var il = dynamicMethod.GetILGenerator();
				var target = kind switch {
					"generic" => typeof(EmitCallTarget<int>).GetMethod("Get")!,
					"in" => typeof(IWithInParameter).GetMethod("Get")!,
					_ => typeof(DynamicMethodBodyReaderTests).GetMethod(nameof(GetRefReadonly))!,
				};
				if (kind == "generic")
					il.Emit(ReflectionOpCodes.Ldc_I4_8);
				else if (kind == "in") {
					il.Emit(ReflectionOpCodes.Ldarg_0);
					il.Emit(ReflectionOpCodes.Ldsflda, typeof(DynamicMethodBodyReaderTests).GetField(nameof(refReadonlyValue), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!);
				}
				var opCode = kind == "in" ? ReflectionOpCodes.Callvirt : ReflectionOpCodes.Call;
				if (useEmitCall)
					il.EmitCall(opCode, target, null);
				else
					il.Emit(opCode, target);
				if (kind == "ref readonly")
					il.Emit(ReflectionOpCodes.Ldind_I4);
				il.Emit(ReflectionOpCodes.Ret);
				Delegate compiled;
				if (kind == "in") {
					compiled = dynamicMethod.CreateDelegate(typeof(Func<IWithInParameter, int>));
					Assert.Equal(9, ((Func<IWithInParameter, int>)compiled)(new WithInParameter()));
				}
				else {
					compiled = dynamicMethod.CreateDelegate(typeof(Func<int>));
					Assert.Equal(8, ((Func<int>)compiled)());
				}
				return Assert.IsType<IMethod>(Read(compiled).Body!.Instructions.Single(a => a.OpCode.Code is Code.Call or Code.Callvirt).Operand, exactMatch: false);
			}

			var expected = ReadOperand(useEmitCall: false);
			var actual = ReadOperand(useEmitCall: true);

			Assert.Equal(expected.FullName, actual.FullName);
			Assert.True(new SigComparer().Equals(expected, actual));
		}

		// A modifier in a signature is a token of the dynamic method's own list of objects, not of a module.
		// Fixed in this commit: it was a random type of the module.
		[Fact]
		public void CustomModifierOfACalliSignature() {
			SkipOnMono();
			var dynamicMethod = new DynamicMethod("CalliWithModifier", typeof(void), Type.EmptyTypes);
			var info = dynamicMethod.GetDynamicILInfo();
			int modifier = info.GetTokenFor(typeof(System.Runtime.CompilerServices.IsVolatile).TypeHandle);
			// default, 0 params, modopt(IsVolatile) int32. The coded token fits in one byte.
			byte codedToken = checked((byte)((modifier & 0x00FFFFFF) << 2));
			Assert.InRange(codedToken, 4, 0x7F);
			var sigToken = LittleEndian.GetBytes(info.GetTokenFor([0x00, 0x00, 0x20, codedToken, 0x08]));
			info.SetCode([0x14, 0x29, .. sigToken, 0x26, 0x2A], 1);
			info.SetLocalSignature(SignatureHelper.GetLocalVarSigHelper().GetSignature());

			var reader = new DynamicMethodBodyReader(CreateModule(), dynamicMethod);
			Assert.True(reader.Read());

			var sig = Assert.IsType<MethodSig>(reader.GetMethod().Body!.Instructions[1].Operand);
			Assert.Equal("System.Runtime.CompilerServices.IsVolatile", Assert.IsType<CModOptSig>(sig.RetType).Modifier.FullName);
		}

		// The kind of the object decides what a token of a dynamic method is, and the CLR accepts other tables too
		[Fact]
		public void TablesOfTokensOfAMethodCreatedFromBytes() {
			SkipOnMono();
			var dynamicMethod = new DynamicMethod("Tables", typeof(int), Type.EmptyTypes, typeof(DynamicMethodBodyReaderTests).Module, skipVisibility: true);
			var info = dynamicMethod.GetDynamicILInfo();
			static byte[] WithTable(int token, int table) => LittleEndian.GetBytes((token & 0x00FFFFFF) | table << 24);
			var fieldToken = WithTable(info.GetTokenFor(typeof(DynamicMethodBodyReaderTests).GetField(nameof(StaticField))!.FieldHandle), 0x0A);
			var stringToken = WithTable(info.GetTokenFor("hello"), 0x06);
			var typeToken = WithTable(info.GetTokenFor(typeof(long).TypeHandle), 0x01);
			// ldsfld StaticField; ldstr "hello"; pop; sizeof int64; add; ret
			info.SetCode([0x7E, .. fieldToken, 0x72, .. stringToken, 0x26, 0xFE, 0x1C, .. typeToken, 0x58, 0x2A], 2);
			info.SetLocalSignature(SignatureHelper.GetLocalVarSigHelper().GetSignature());
			var compiled = (Func<int>)dynamicMethod.CreateDelegate(typeof(Func<int>));
			if (TestRuntime.IsCoreClr)
				Assert.Equal(StaticField + 8, compiled());

			var instructions = Read(compiled).Body!.Instructions;

			Assert.Equal("StaticField", Assert.IsType<IField>(instructions[0].Operand, exactMatch: false).Name);
			Assert.Equal("hello", instructions[1].Operand);
			Assert.Equal("System.Int64", Assert.IsType<ITypeDefOrRef>(instructions[3].Operand, exactMatch: false).FullName);
		}

		// Exception handlers with a filter and a finally block, in the bytes of a method created with DynamicILInfo
		//
		//   IL_0000: nop           try {
		//   IL_0001: leave.s IL_000A
		//   IL_0003: pop           } filter {
		//   IL_0004: ldc.i4.1
		//   IL_0005: endfilter     } {
		//   IL_0007: pop
		//   IL_0008: leave.s IL_000A }
		//   IL_000A: nop           try {
		//   IL_000B: leave.s IL_000E
		//   IL_000D: endfinally    } finally { }
		//   IL_000E: ldc.i4.5
		//   IL_000F: ret
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void FilterAndFinallyHandlersOfAMethodThatWasCreatedFromBytes(bool fatExceptionHandlers) {
			SkipOnMono();
			var dynamicMethod = new DynamicMethod("FilterAndFinally", typeof(int), Type.EmptyTypes);
			var info = dynamicMethod.GetDynamicILInfo();
			info.SetCode([0x00, 0xDE, 0x07, 0x26, 0x17, 0xFE, 0x11, 0x26, 0xDE, 0x00, 0x00, 0xDE, 0x01, 0xDC, 0x1B, 0x2A], 2);
			info.SetLocalSignature(SignatureHelper.GetLocalVarSigHelper().GetSignature());
			byte[] handlers;
			if (fatExceptionHandlers) {
				handlers = [
					0x41, 52, 0, 0,                 // fat exception handlers, 4 + 2 * 24 bytes
					1, 0, 0, 0,                     // filter
					0, 0, 0, 0, 3, 0, 0, 0,         // try: offset 0, 3 bytes
					7, 0, 0, 0, 3, 0, 0, 0,         // handler: offset 7, 3 bytes
					3, 0, 0, 0,                     // filter: offset 3
					2, 0, 0, 0,                     // finally
					10, 0, 0, 0, 3, 0, 0, 0,        // try: offset 10, 3 bytes
					13, 0, 0, 0, 1, 0, 0, 0,        // handler: offset 13, 1 byte
					0, 0, 0, 0,
				];
			}
			else {
				handlers = [
					0x01, 28, 0, 0,                 // exception handlers, 4 + 2 * 12 bytes
					1, 0,                           // filter
					0, 0, 3,                        // try: offset 0, 3 bytes
					7, 0, 3,                        // handler: offset 7, 3 bytes
					3, 0, 0, 0,                     // filter: offset 3
					2, 0,                           // finally
					10, 0, 3,                       // try: offset 10, 3 bytes
					13, 0, 1,                       // handler: offset 13, 1 byte
					0, 0, 0, 0,
				];
			}
			info.SetExceptions(handlers);
			var fromBytes = (Func<int>)dynamicMethod.CreateDelegate(typeof(Func<int>));
			Assert.Equal(5, fromBytes());

			var body = Read(fromBytes).Body!;

			Assert.Equal(2, body.ExceptionHandlers.Count);
			var filter = body.ExceptionHandlers[0];
			Assert.Equal(ExceptionHandlerType.Filter, filter.HandlerType);
			Assert.Same(body.Instructions[2], filter.FilterStart);
			Assert.Same(body.Instructions[5], filter.HandlerStart);
			var finallyHandler = body.ExceptionHandlers[1];
			Assert.Equal(ExceptionHandlerType.Finally, finallyHandler.HandlerType);
			Assert.Equal(Code.Endfinally, finallyHandler.HandlerStart!.OpCode.Code);
		}

		// A signature of a dynamic method can have the address of a runtime type (ELEMENT_TYPE_INTERNAL). The type
		// at the address is found by creating a method in a dynamic assembly whose local has that type.
		[Fact]
		public void TheTypeAtTheAddressOfARuntimeTypeIsFound() {
			SkipOnMono();
			var address = typeof(Uri).TypeHandle.Value;

			Assert.Same(typeof(Uri), MethodTableToTypeConverter.Convert(address));
			// The second time, it's the type that was found the first time
			Assert.Same(typeof(Uri), MethodTableToTypeConverter.Convert(address));
		}

		// DynamicILInfo stores the handle of a field or a method for its token (ILGenerator stores more info).
		// The member of the handle is read, with or without the option that lets the runtime guess the declaring type.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void HandlesOfAMethodCreatedFromBytesAreRead(bool guessDeclaringType) {
			// Mono can't create a method with DynamicILInfo
			SkipOnMono();
			var dynamicMethod = new DynamicMethod("Handles", typeof(int), Type.EmptyTypes, typeof(DynamicMethodBodyReaderTests).Module);
			var info = dynamicMethod.GetDynamicILInfo();
			var fieldToken = LittleEndian.GetBytes(info.GetTokenFor(typeof(DynamicMethodBodyReaderTests).GetField(nameof(StaticField))!.FieldHandle));
			var methodToken = LittleEndian.GetBytes(info.GetTokenFor(typeof(DynamicMethodBodyReaderTests).GetMethod(nameof(Twice))!.MethodHandle));
			// ldsfld StaticField; call Twice; ret
			info.SetCode([0x7E, .. fieldToken, 0x28, .. methodToken, 0x2A], 1);
			info.SetLocalSignature(SignatureHelper.GetLocalVarSigHelper().GetSignature());
			var handles = (Func<int>)dynamicMethod.CreateDelegate(typeof(Func<int>));
			Assert.Equal(StaticField * 2, handles());
			var module = CreateModule();
			var options = guessDeclaringType ? DynamicMethodBodyReaderOptions.GuessDeclaringType : DynamicMethodBodyReaderOptions.None;

			var reader = new DynamicMethodBodyReader(module, handles, new Importer(module, ImporterOptions.TryToUseDefs), options);
			Assert.True(reader.Read());
			var instructions = reader.GetMethod().Body!.Instructions;

			Assert.Equal("System.Int32 dnlib.Tests.Emit.DynamicMethodBodyReaderTests::StaticField", Assert.IsType<IField>(instructions[0].Operand, exactMatch: false).FullName);
			Assert.Equal("System.Int32 dnlib.Tests.Emit.DynamicMethodBodyReaderTests::Twice(System.Int32)", Assert.IsType<IMethod>(instructions[1].Operand, exactMatch: false).FullName);
		}

		// FE 19 has no operand in the CLR (see MethodBodyReaderTests.NoPrefixHasNoOperandInTheClr). A method can only have it
		// in code that isn't reachable. The method that's read and the same bytes read by MethodBodyReader have the same
		// instructions.
		[Theory]
		// br.s to the ldc.i4.s after FE 19; ldc.i4.s 77; ret
		[InlineData(new byte[] { 0x2B, 2, 0xFE, 0x19, 0x1F, 77, 0x2A }, "br.s IL_0004; no.; ldc.i4.s 77; ret")]
		// Two of them, and one after the last instruction that is executed
		[InlineData(new byte[] { 0x2B, 4, 0xFE, 0x19, 0xFE, 0x19, 0x1F, 77, 0x2A, 0xFE, 0x19, 0x2A }, "br.s IL_0006; no.; no.; ldc.i4.s 77; ret; no.; ret")]
		public void NoPrefixHasNoOperand(byte[] code, string expected) {
			SkipOnMono();
			var dynamicMethod = new DynamicMethod("NoPrefix", typeof(int), Type.EmptyTypes);
			var info = dynamicMethod.GetDynamicILInfo();
			info.SetCode(code, 8);
			info.SetLocalSignature(SignatureHelper.GetLocalVarSigHelper().GetSignature());
			var module = CreateModule();

			string Read(object obj) {
				var reader = new DynamicMethodBodyReader(module, obj);
				Assert.True(reader.Read());
				var instructions = reader.GetMethod().Body!.Instructions;
				Assert.All(instructions.Where(a => a.OpCode.Code == Code.No), a => {
					Assert.Same(OpCodes.NoWithoutOperand, a.OpCode);
					Assert.Null(a.Operand);
				});
				return Describe(instructions);
			}
			// Before it's compiled
			Assert.Equal(expected, Read(dynamicMethod));
			var compiled = (Func<int>)dynamicMethod.CreateDelegate(typeof(Func<int>));
			Assert.Equal(77, compiled());
			Assert.Equal(expected, Read(compiled));

			// A tiny header and the same code
			using var loadedModule = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			var body = MethodBodyReader.CreateCilBody(loadedModule, ByteArrayDataReaderFactory.CreateReader([(byte)(code.Length << 2 | 2), .. code]), null,
				Array.Empty<Parameter>(), new GenericParamContext(), null, MethodBodyReaderOptions.NoPrefixHasNoOperand);
			Assert.Equal(expected, Describe(body.Instructions));

			string Describe(IList<Instruction> instructions) =>
				string.Join("; ", instructions.Select(a => a.ToString().Substring("IL_0000: ".Length)));
		}

		// See MethodBodyReaderTests.StargAfterTheLastParameterStoresToALocal
		[Theory]
		// ldc.i4.s 43; starg; ldloc.s 2; ret. The method has 2 parameters and 3 locals.
		[InlineData(new byte[] { 0x1F, 43, 0x10, 4, 0x11, 2, 0x2A }, "stloc.s V_2", "starg.s null", 43)]
		[InlineData(new byte[] { 0x1F, 43, 0xFE, 0x0B, 4, 0, 0x11, 2, 0x2A }, "stloc V_2", "starg null", 43)]
		[InlineData(new byte[] { 0x1F, 43, 0x10, 2, 0x11, 2, 0x2A }, "stloc.s V_0", "starg.s null", 0)]
		[InlineData(new byte[] { 0x1F, 43, 0x10, 1, 0x11, 2, 0x2A }, "starg.s A_1", "starg.s A_1", 0)]
		// After the last local
		[InlineData(new byte[] { 0x1F, 43, 0x10, 5, 0x11, 2, 0x2A }, "starg.s null", "starg.s null", null)]
		public void StargAfterTheLastParameterStoresToALocal(byte[] code, string expected, string expectedDisabled, int? expectedResult) {
			SkipOnMono();
			var dynamicMethod = new DynamicMethod("Starg", typeof(int), [typeof(int), typeof(int)]);
			var locals = SignatureHelper.GetLocalVarSigHelper();
			for (int i = 0; i < 3; i++)
				locals.AddArgument(typeof(int));
			var info = dynamicMethod.GetDynamicILInfo();
			info.SetCode(code, 8);
			info.SetLocalSignature(locals.GetSignature());
			var module = CreateModule();

			string Read(object obj, DynamicMethodBodyReaderOptions options) {
				var reader = new DynamicMethodBodyReader(module, obj, new Importer(module, ImporterOptions.TryToUseDefs), options);
				Assert.True(reader.Read());
				var body = reader.GetMethod().Body!;
				if (body.Instructions[1].Operand is Local local)
					Assert.Contains(local, body.Variables);
				return body.Instructions[1].ToString();
			}
			Assert.Equal("IL_0002: " + expected, Read(dynamicMethod, DynamicMethodBodyReaderOptions.None));
			Assert.Equal("IL_0002: " + expectedDisabled, Read(dynamicMethod, DynamicMethodBodyReaderOptions.DontReadStargAsStloc));
			if (!TestRuntime.IsCoreClr)
				return;
			var compiled = (Func<int, int, int>)dynamicMethod.CreateDelegate(typeof(Func<int, int, int>));
			if (expectedResult is null)
				Assert.Throws<InvalidProgramException>(() => compiled(7, 7));
			else {
				Assert.Equal(expectedResult, compiled(7, 7));
				Assert.Equal("IL_0002: " + expected, Read(compiled, DynamicMethodBodyReaderOptions.None));
			}
		}

		// The operand of calli is read as a method signature even if its calling convention isn't a method's (the
		// CLR does the same), and it's null if the token isn't a signature. A method created with DynamicILInfo can
		// be read before it's compiled: the code and the exception handlers are still in the DynamicILInfo.
		[Fact]
		public void CalliSignaturesOfAMethodCreatedFromBytesThatIsNotCompiled() {
			SkipOnMono();
			var dynamicMethod = new DynamicMethod("Calli", typeof(void), Type.EmptyTypes);
			var info = dynamicMethod.GetDynamicILInfo();
			// LOCAL_SIG callconv, 0 params, int32
			var sigToken = LittleEndian.GetBytes(info.GetTokenFor([0x07, 0x00, 0x08]));
			var badToken = LittleEndian.GetBytes(0x11000000 | 0x123456);
			// try { ldnull; calli sig; pop; ldnull; calli bad; leave } catch (Exception) { pop; leave } ret
			var code = new byte[] { 0x14, 0x29 }.Concat(sigToken).Concat(new byte[] { 0x26, 0x14, 0x29 }).Concat(badToken)
				.Concat(new byte[] { 0xDE, 0x03, 0x26, 0xDE, 0x00, 0x2A }).ToArray();
			info.SetCode(code, 2);
			info.SetLocalSignature(SignatureHelper.GetLocalVarSigHelper().GetSignature());
			var exceptionToken = LittleEndian.GetBytes(info.GetTokenFor(typeof(Exception).TypeHandle));
			info.SetExceptions([
				0x01, 16, 0, 0,     // exception handlers, 4 + 12 bytes
				0, 0,               // catch
				0, 0, 15,           // try: offset 0, 15 bytes
				15, 0, 3,
				.. exceptionToken,           // handler: offset 15, 3 bytes
			]);
			var module = CreateModule();

			var reader = new DynamicMethodBodyReader(module, dynamicMethod);
			Assert.True(reader.Read());
			var body = reader.GetMethod().Body!;

			Assert.Equal(new[] { Code.Ldnull, Code.Calli, Code.Pop, Code.Ldnull, Code.Calli, Code.Leave_S, Code.Pop, Code.Leave_S, Code.Ret }, body.Instructions.Select(a => a.OpCode.Code));
			var sig = Assert.IsType<MethodSig>(body.Instructions[1].Operand);
			Assert.Equal(CallingConvention.Default, sig.CallingConvention);
			Assert.Equal("System.Int32", sig.RetType.FullName);
			Assert.Empty(sig.Params);
			Assert.Null(body.Instructions[4].Operand);
			var handler = Assert.Single(body.ExceptionHandlers);
			Assert.Equal("System.Exception", handler.CatchType!.FullName);
			Assert.Same(body.Instructions[6], handler.HandlerStart);
		}

		// Finally handlers in the bytes of a method created with DynamicILInfo: handler i has the try block
		// nop at offset 2 * i and the handler nop at offset 2 * i + 1.
		static byte[] CreateFinallyHandlers(bool fat, int size, int numHandlers) {
			var bytes = new System.Collections.Generic.List<byte>();
			if (fat)
				bytes.AddRange(new byte[] { 0x41, (byte)size, (byte)(size >> 8), (byte)(size >> 16) });
			else
				bytes.AddRange(new byte[] { 0x01, (byte)size, 0, 0 });
			for (int i = 0; i < numHandlers; i++) {
				if (fat) {
					bytes.AddRange(LittleEndian.GetBytes(2));               // finally
					bytes.AddRange(LittleEndian.GetBytes(2 * i));           // try: offset 2 * i, 1 byte
					bytes.AddRange(LittleEndian.GetBytes(1));
					bytes.AddRange(LittleEndian.GetBytes(2 * i + 1));       // handler: offset 2 * i + 1, 1 byte
					bytes.AddRange(LittleEndian.GetBytes(1));
				}
				else {
					bytes.AddRange(LittleEndian.GetBytes((ushort)2));       // finally
					bytes.AddRange(LittleEndian.GetBytes((ushort)(2 * i))); // try: offset 2 * i, 1 byte
					bytes.Add(1);
					bytes.AddRange(LittleEndian.GetBytes((ushort)(2 * i + 1))); // handler: offset 2 * i + 1, 1 byte
					bytes.Add(1);
				}
				bytes.AddRange(LittleEndian.GetBytes(0));
			}
			return [.. bytes];
		}

		// The number of exception handlers is calculated from the size in the header like the runtime does it:
		// (size - 2) / 12 small handlers or (size - 4) / 24 fat handlers. More handlers after them aren't read, and
		// if the header has a size that's bigger than the bytes, only the handlers that are there are read. The
		// method isn't compiled: the runtime would read past the end of the bytes.
		// Found by mutation testing: the calculation of the number of small handlers, that the reader stops after
		// that number of handlers, and that it stops at the end of the bytes.
		[Theory]
		[InlineData(false, 10, 1, 0)]
		[InlineData(false, 16, 2, 1)]
		[InlineData(false, 28, 1, 1)]
		[InlineData(true, 27, 1, 0)]
		[InlineData(true, 28, 2, 1)]
		[InlineData(true, 52, 1, 1)]
		public void TheNumberOfExceptionHandlersIsReadFromTheHeader(bool fat, int size, int handlersInBytes, int expectedHandlers) {
			SkipOnMono();
			var dynamicMethod = new DynamicMethod("Handlers", typeof(int), Type.EmptyTypes);
			var info = dynamicMethod.GetDynamicILInfo();
			// nop * 4, ldc.i4.5, ret
			info.SetCode([0x00, 0x00, 0x00, 0x00, 0x1B, 0x2A], 1);
			info.SetLocalSignature(SignatureHelper.GetLocalVarSigHelper().GetSignature());
			info.SetExceptions(CreateFinallyHandlers(fat, size, handlersInBytes));

			var reader = new DynamicMethodBodyReader(CreateModule(), dynamicMethod);
			Assert.True(reader.Read());
			var body = reader.GetMethod().Body!;

			Assert.Equal(expectedHandlers, body.ExceptionHandlers.Count);
			for (int i = 0; i < expectedHandlers; i++) {
				var handler = body.ExceptionHandlers[i];
				Assert.Equal(ExceptionHandlerType.Finally, handler.HandlerType);
				Assert.Same(body.Instructions[2 * i], handler.TryStart);
				Assert.Same(body.Instructions[2 * i + 1], handler.HandlerStart);
			}
		}

		// The operand of ldstr is an empty string if the token isn't a string of the dynamic method.
		// Found by mutation testing: the operand is an empty string, not null or another string.
		[Fact]
		public void LdstrWithATokenThatIsNotAStringHasAnEmptyString() {
			SkipOnMono();
			var dynamicMethod = new DynamicMethod("Strings", typeof(void), Type.EmptyTypes);
			var info = dynamicMethod.GetDynamicILInfo();
			var stringToken = LittleEndian.GetBytes(info.GetTokenFor("text"));
			var badToken = LittleEndian.GetBytes(0x70000000 | 0x123456);
			// ldstr "text"; pop; ldstr bad; pop; ret
			info.SetCode([0x72, .. stringToken, 0x26, 0x72, .. badToken, 0x26, 0x2A], 1);
			info.SetLocalSignature(SignatureHelper.GetLocalVarSigHelper().GetSignature());

			var reader = new DynamicMethodBodyReader(CreateModule(), dynamicMethod);
			Assert.True(reader.Read());
			var instructions = reader.GetMethod().Body!.Instructions;

			Assert.Equal("text", instructions[0].Operand);
			Assert.Equal(string.Empty, instructions[2].Operand);
		}

		// DynamicILInfo can store the handle of a field of a generic type without the type. The runtime can't get
		// the field from the handle alone (ArgumentException), the option lets it guess the declaring type.
		// Found by mutation testing: the declaring type is only guessed if the option is used.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void TheDeclaringTypeOfAFieldHandleIsOnlyGuessedWithTheOption(bool guessDeclaringType) {
			SkipOnMono();
			var dynamicMethod = new DynamicMethod("FieldHandle", typeof(int), Type.EmptyTypes, typeof(DynamicMethodBodyReaderTests).Module);
			var info = dynamicMethod.GetDynamicILInfo();
			var fieldToken = LittleEndian.GetBytes(info.GetTokenFor(typeof(GenericHolder<int>).GetField(nameof(GenericHolder<>.Value))!.FieldHandle));
			// ldsfld GenericHolder<int>.Value; ret
			info.SetCode([0x7E, .. fieldToken, 0x2A], 1);
			info.SetLocalSignature(SignatureHelper.GetLocalVarSigHelper().GetSignature());
			var module = CreateModule();
			var options = guessDeclaringType ? DynamicMethodBodyReaderOptions.GuessDeclaringType : DynamicMethodBodyReaderOptions.None;
			var reader = new DynamicMethodBodyReader(module, dynamicMethod, new Importer(module, ImporterOptions.TryToUseDefs), options);

			if (!guessDeclaringType) {
				Assert.Throws<ArgumentException>(() => reader.Read());
				return;
			}
			Assert.True(reader.Read());
			var field = Assert.IsType<MemberRef>(reader.GetMethod().Body!.Instructions[0].Operand, exactMatch: false);
			Assert.Equal("dnlib.Tests.Emit.DynamicMethodBodyReaderTests/GenericHolder`1<System.Int32>", field.DeclaringType!.FullName);
			Assert.Equal("Value", field.Name);
		}

		// ILGenerator.EmitCall() stores a call of a dynamic method like a call of a method with a variable number of
		// arguments, with the dynamic method in another field. It's a call of another dynamic method too.
		// Found by mutation testing: the dynamic method of such a call is found.
		[Fact]
		public void EmitCallOfAnotherDynamicMethodIsNotRead() {
			SkipOnMono();
			var callee = new DynamicMethod("Callee", typeof(int), Type.EmptyTypes);
			var calleeIL = callee.GetILGenerator();
			calleeIL.Emit(ReflectionOpCodes.Ldc_I4_1);
			calleeIL.Emit(ReflectionOpCodes.Ret);
			var caller = new DynamicMethod("Caller", typeof(int), Type.EmptyTypes);
			var il = caller.GetILGenerator();
			il.EmitCall(ReflectionOpCodes.Call, callee, null);
			il.Emit(ReflectionOpCodes.Ret);
			var callerDelegate = (Func<int>)caller.CreateDelegate(typeof(Func<int>));

			var reader = new DynamicMethodBodyReader(CreateModule(), callerDelegate);

			Assert.ThrowsAny<Exception>(() => reader.Read());
		}
	}
}
