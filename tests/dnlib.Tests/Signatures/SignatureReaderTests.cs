// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.IO;
using dnlib.Tests.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Signatures {
	/// <summary>
	/// <see cref="SignatureReader"/> reads the signature blobs of ECMA-335 II.23.2 (the types of fields, methods,
	/// locals etc). The tests give it the bytes of a signature and check what it returns. Invalid signatures
	/// are read like the CLR reads them where the CLR accepts them.
	/// </summary>
	public class SignatureReaderTests : IDisposable {
		// The element types and calling conventions that are used below, see ECMA-335 II.23.1.16 and II.23.2.3
		const byte Void = 0x01, I4 = 0x08, String = 0x0E, Ptr = 0x0F, ByRef = 0x10, ValueType = 0x11, Class = 0x12,
			Var = 0x13, Array = 0x14, GenericInst = 0x15, FnPtr = 0x1B, SZArray = 0x1D, MVar = 0x1E, CModReqd = 0x1F,
			CModOpt = 0x20, Internal = 0x21, CModInternal = 0x22, VarZapSig = 0x3B, NativeValueTypeZapSig = 0x3D, CanonZapSig = 0x3E, Module = 0x3F, Sentinel = 0x41, Pinned = 0x45, ValueArray = 0x17;
		const byte DefaultCall = 0x00, VarArgCall = 0x05, FieldCall = 0x06, LocalCall = 0x07, PropertyCall = 0x08,
			GenericInstCall = 0x0A, AsyncCall = 0x0C, GenericFlag = 0x10, HasThisFlag = 0x20;

		readonly ModuleDefMD module;
		// Coded TypeDefOrRef tokens (ECMA-335 II.23.2.8) of a class and a struct in the module
		readonly byte classToken;
		readonly byte structToken;

		public SignatureReaderTests() {
			module = ModuleDefMD.Load(CSharpCompiler.Compile("public class MyClass { } public struct MyStruct { }").Image);
			classToken = GetCodedToken("MyClass");
			structToken = GetCodedToken("MyStruct");
		}

		public void Dispose() => module.Dispose();

		byte GetCodedToken(string typeName) {
			var type = module.Find(typeName, isReflectionName: true)!;
			Assert.True(CodedToken.TypeDefOrRef.Encode(type.MDToken, out uint codedToken));
			// One byte when it's compressed
			Assert.True(codedToken < 0x80);
			return (byte)codedToken;
		}

		TypeSig ReadType(params byte[] signature) => SignatureReader.ReadTypeSig(module, signature);
		// A type that can't be read is the invalid type, it's never null
		static void AssertInvalid(TypeSig? type) => Assert.True(type is not null && type.IsInvalid, "Expected the invalid type");
		CallingConventionSig? ReadSig(params byte[] signature) => SignatureReader.ReadSig(module, signature);

		[Fact]
		public void PrimitiveType() {
			var type = Assert.IsType<CorLibTypeSig>(ReadType(I4));

			Assert.Equal(ElementType.I4, type.ElementType);
			Assert.Equal("System.Int32", type.FullName);
		}

		[Fact]
		public void ClassAndValueType() {
			Assert.Equal("MyClass", Assert.IsType<ClassSig>(ReadType(Class, classToken)).FullName);
			Assert.Equal("MyStruct", Assert.IsType<ValueTypeSig>(ReadType(ValueType, structToken)).FullName);
		}

		[Fact]
		public void TypesMadeOfAnotherType() {
			Assert.Equal("System.Int32[]", Assert.IsType<SZArraySig>(ReadType(SZArray, I4)).FullName);
			Assert.Equal("System.Int32*", Assert.IsType<PtrSig>(ReadType(Ptr, I4)).FullName);
			Assert.Equal("System.Int32&", Assert.IsType<ByRefSig>(ReadType(ByRef, I4)).FullName);
			Assert.Equal("System.Int32", Assert.IsType<PinnedSig>(ReadType(Pinned, I4)).Next?.FullName);
			Assert.Equal("System.String[][]", ReadType(SZArray, SZArray, String)?.FullName);
		}

		[Fact]
		public void GenericParameters() {
			Assert.Equal(3U, Assert.IsType<GenericVar>(ReadType(Var, 3)).Number);
			Assert.Equal(4U, Assert.IsType<GenericMVar>(ReadType(MVar, 4)).Number);
		}

		[Fact]
		public void CustomModifiers() {
			var required = Assert.IsType<CModReqdSig>(ReadType(CModReqd, classToken, I4));
			Assert.Equal("MyClass", required.Modifier?.FullName);
			Assert.Equal("System.Int32", required.Next?.FullName);

			var optional = Assert.IsType<CModOptSig>(ReadType(CModOpt, structToken, String));
			Assert.Equal("MyStruct", optional.Modifier?.FullName);
		}

		[Fact]
		public void GenericInstance() {
			// MyClass<int, string>
			var type = Assert.IsType<GenericInstSig>(ReadType(GenericInst, Class, classToken, 2, I4, String));

			Assert.Equal("MyClass", Assert.IsType<ClassSig>(type.GenericType).FullName);
			Assert.Equal(new[] { "System.Int32", "System.String" }, type.GenericArguments.Select(a => a?.FullName).ToArray());
		}

		// Fixed in 0910a498: the CLR reads a token after the byte after GENERICINST, whatever the byte is. dnlib
		// read a whole type there, returned a generic instance without a generic type and misread the rest.
		// The type is a value type, see GenericInstanceWithAnotherByteThanClassOrValueTypeIsAValueType().
		[Fact]
		public void GenericInstanceWhoseTypeDoesNotStartWithClassOrValueType() {
			var type = Assert.IsType<GenericInstSig>(ReadType(GenericInst, Ptr, structToken, 1, I4));

			Assert.Equal("MyStruct", Assert.IsType<ValueTypeSig>(type.GenericType).FullName);
			Assert.Equal("System.Int32", Assert.Single(type.GenericArguments)?.FullName);
		}

		// The CLR skips modifiers before CLASS or VALUETYPE. dnlib read a generic instance without a generic type and
		// misread the rest.
		[Fact]
		public void ModifiersBeforeTheTypeOfAGenericInstanceAreSkipped() {
			var type = Assert.IsType<GenericInstSig>(ReadType(GenericInst, CModOpt, structToken, CModReqd, structToken, Class, classToken, 1, I4));
			Assert.Equal("MyClass", Assert.IsType<ClassSig>(type.GenericType).FullName);
			Assert.Equal("System.Int32", Assert.Single(type.GenericArguments).FullName);

			type = Assert.IsType<GenericInstSig>(ReadType([GenericInst, CModInternal, 1, .. new byte[IntPtr.Size], ValueType, structToken, 1, I4]));
			Assert.Equal("MyStruct", Assert.IsType<ValueTypeSig>(type.GenericType).FullName);

			// Any other byte than CLASS is a value type, also after a modifier
			type = Assert.IsType<GenericInstSig>(ReadType(GenericInst, CModOpt, classToken, Ptr, structToken, 1, I4));
			Assert.Equal("MyStruct", Assert.IsType<ValueTypeSig>(type.GenericType).FullName);

			// The next parameter is also read
			var methodSig = Assert.IsType<MethodSig>(ReadSig(DefaultCall, 2, Void, GenericInst, CModOpt, structToken, Class, classToken, 1, I4, String));
			Assert.Equal("MyClass<System.Int32>", methodSig.Params[0].FullName);
			Assert.Equal("System.String", methodSig.Params[1].FullName);

			AssertInvalid(ReadType(GenericInst, CModOpt));
			AssertInvalid(ReadType(GenericInst, CModOpt, structToken));
		}

		// The core library types are shared by every signature, but a TypeSig has the row id of its TypeSpec
		[Fact]
		public void TypeSpecOfACoreLibraryTypeDoesNotChangeTheSharedType() {
			var created = new CreatedModule();
			created.AddMethod("Method", OpCodes.Ldtoken.ToInstruction((ITypeDefOrRef)new TypeSpecUser(created.Module.CorLibTypes.Int32)), OpCodes.Pop.ToInstruction(),
				OpCodes.Ldtoken.ToInstruction((ITypeDefOrRef)new TypeSpecUser(new SZArraySig(created.Module.CorLibTypes.Int32))), OpCodes.Pop.ToInstruction(), OpCodes.Ret.ToInstruction());
			using var readModule = created.WriteAndRead();
			var int32 = readModule.CorLibTypes.Int32;
			uint rid = int32.Rid;

			Assert.Same(int32, readModule.ResolveTypeSpec(1)!.TypeSig);
			Assert.Equal(rid, int32.Rid);
			// Other types aren't shared
			Assert.Equal(2U, readModule.ResolveTypeSpec(2)!.TypeSig.Rid);
		}

		[Fact]
		public void MultiDimensionalArray() {
			// int[,] with a size of 3 for the first dimension and lower bounds 0 and -1 (compressed signed: 0x7F)
			var type = Assert.IsType<ArraySig>(ReadType(Array, I4, 2, 1, 3, 2, 0, 0x7F));

			Assert.Equal(2U, type.Rank);
			Assert.Equal(new uint[] { 3 }, type.Sizes);
			Assert.Equal(new[] { 0, -1 }, type.LowerBounds);
			Assert.Equal("System.Int32", type.Next?.FullName);
		}

		// Fixed in 908bc407: the CLR only reads the element type and the rank. dnlib returned null.
		[Fact]
		public void ArrayWithTruncatedLowerBoundsIsStillAnArray() {
			// Rank 3, no sizes, 3 lower bounds but only one is there
			var type = Assert.IsType<ArraySig>(ReadType(Array, I4, 3, 0, 3, 0));

			Assert.Equal(3U, type.Rank);
			Assert.Equal("System.Int32", type.Next?.FullName);
			Assert.Equal(new[] { 0 }, type.LowerBounds);
		}

		[Fact]
		public void ArrayWithTruncatedSizesIsStillAnArray() {
			// Rank 2, 2 sizes but only one is there
			var type = Assert.IsType<ArraySig>(ReadType(Array, I4, 2, 2, 5));

			Assert.Equal(2U, type.Rank);
			Assert.Equal(new uint[] { 5 }, type.Sizes);
		}

		// Fixed in 87be1cdc: the CLR doesn't compare the counts with the rank
		[Fact]
		public void ArrayWithMoreSizesAndLowerBoundsThanDimensions() {
			var type = Assert.IsType<ArraySig>(ReadType(Array, I4, 1, 2, 3, 4, 2, 0, 2));

			Assert.Equal(1U, type.Rank);
			Assert.Equal(new uint[] { 3, 4 }, type.Sizes);
			Assert.Equal(new[] { 0, 1 }, type.LowerBounds);
		}

		[Fact]
		public void FunctionPointer() {
			// static void(int)
			var type = Assert.IsType<FnPtrSig>(ReadType(FnPtr, DefaultCall, 1, Void, I4));

			var signature = Assert.IsType<MethodSig>(type.MethodSig);
			Assert.Equal("System.Void", signature.RetType?.FullName);
			Assert.Equal("System.Int32", Assert.Single(signature.Params)?.FullName);
		}

		// Fixed in e0ecf4be: the CLR skips one sentinel before any type (SigParser::SkipAnyVASentinel())
		[Fact]
		public void SentinelBeforeATypeIsSkipped() =>
			Assert.Equal("System.Int32", Assert.IsType<CorLibTypeSig>(ReadType(Sentinel, I4)).FullName);

		// Fixed in 9f903b57: a modifier that is a pointer to a runtime type. It can't be converted to a type
		// when a file is read, so it's ignored like the CLR does.
		[Fact]
		public void InternalModifierIsIgnored() {
			var signature = new byte[2 + IntPtr.Size + 1];
			signature[0] = CModInternal;
			// 1 = required modifier, then the pointer (zeros), then the type
			signature[1] = 1;
			signature[signature.Length - 1] = I4;

			Assert.Equal("System.Int32", Assert.IsType<CorLibTypeSig>(ReadType(signature)).FullName);
		}

		[Theory]
		[InlineData(new byte[0])]
		[InlineData(new byte[] { SZArray })]
		[InlineData(new byte[] { GenericInst, Class })]
		[InlineData(new byte[] { FnPtr })]
		// An element type that doesn't exist
		[InlineData(new byte[] { 0x7E })]
		public void TruncatedOrUnknownTypeIsInvalid(byte[] signature) =>
			AssertInvalid(ReadType(signature));

		[Fact]
		public void ClassWithoutATokenHasNoType() {
			var type = Assert.IsType<ClassSig>(ReadType(Class));

			// It has the invalid type reference
			Assert.True(type.TypeDefOrRef.IsInvalid());
			Assert.Null(type.TypeDef);
			Assert.Null(type.TypeRef);
			Assert.Null(type.TypeSpec);
		}

		// Fixed in 03599a1c: there's a limit on how deeply types can be nested. Only the type at the limit is
		// the invalid type, the types around it are still read.
		[Fact]
		public void TypeNestedTooDeeplyIsInvalidAtTheLimit() {
			// 1000 times "array of", then int
			var signature = Enumerable.Repeat(SZArray, 1000).Concat(new[] { I4 }).ToArray();

			var type = ReadType(signature);

			int arrays = 0;
			for (; type is SZArraySig; type = type.Next)
				arrays++;
			AssertInvalid(type);
			Assert.InRange(arrays, 10, 999);
		}

		// The types that can be at the end of the too deeply nested type of the next test
		public static TheoryData<string, byte[]> InnermostTypes() {
			var data = new TheoryData<string, byte[]>();
			const byte classToken = 0x08;   // TypeDef 2 as a coded token
			data.Add("int", [I4]);
			data.Add("class", [Class, classToken]);
			data.Add("generic instance", [GenericInst, Class, classToken, 2, I4, String]);
			// int[,] with one size (3) and one lower bound (0)
			data.Add("array", [Array, I4, 2, 1, 3, 1, 0]);
			// static void(int, string)
			data.Add("function pointer", [FnPtr, DefaultCall, 2, Void, I4, String]);
			// A generic function pointer has the number of generic parameters before the number of parameters
			data.Add("generic function pointer", [FnPtr, GenericFlag, 1, 1, Void, I4]);
			data.Add("modifier", [CModOpt, classToken, CModReqd, classToken, I4]);
			data.Add("pointer", [Ptr, Void]);
			data.Add("by reference", [ByRef, I4]);
			data.Add("generic parameters", [GenericInst, Class, classToken, 2, Var, 0, MVar, 1]);
			data.Add("pinned", [Pinned, I4]);
			// The types that only the runtime uses: a fixed size array (type, size), a type of another module
			// (module number, type), and a type or a modifier that's the address of the runtime's own type
			data.Add("value array", [ValueArray, I4, 0x81, 0x00]);
			data.Add("module", [Module, 0x81, 0x00, I4]);
			// A generic parameter by the rid of its row, the native view of a type, System.__Canon
			data.Add("generic parameter row", [VarZapSig, 0x81, 0x00]);
			data.Add("native view", [NativeValueTypeZapSig, I4]);
			data.Add("canonical type", [CanonZapSig]);
			data.Add("internal", [Internal, .. new byte[IntPtr.Size]]);
			data.Add("internal modifier", [CModInternal, 1, .. new byte[IntPtr.Size], I4]);
			// The byte before the generic type's token isn't CLASS or VALUETYPE (the CLR ignores it)
			data.Add("generic instance of an int", [GenericInst, I4, classToken, 1, I4]);
			data.Add("generic instance with modifiers", [GenericInst, CModOpt, classToken, CModReqd, classToken, Class, classToken, 1, I4]);
			data.Add("generic instance with an internal modifier", [GenericInst, CModInternal, 1, .. new byte[IntPtr.Size], Class, classToken, 1, I4]);
			data.Add("array without dimensions", [Array, I4, 0]);
			return data;
		}

		// A type that's nested too deeply isn't read, but the reader must still know where it ends: the types
		// that follow it in the signature are read. The method is 'static void(TooDeep, string)'.
		[Theory]
		[MemberData(nameof(InnermostTypes))]
		public void TypeAfterATypeThatIsNestedTooDeeplyIsRead(string description, byte[] innermostType) {
			Assert.NotEmpty(description);
			var signature = new List<byte> { DefaultCall, 2, Void };
			signature.AddRange(Enumerable.Repeat(SZArray, 300));
			signature.AddRange(innermostType);
			signature.Add(String);

			var methodSig = Assert.IsType<MethodSig>(ReadSig([.. signature]));

			Assert.Equal(2, methodSig.Params.Count);
			Assert.Equal(ElementType.String, methodSig.Params[1].ElementType);
			// The first parameter is arrays of arrays of ... of nothing
			var type = methodSig.Params[0];
			while (type is SZArraySig)
				type = type.Next;
			AssertInvalid(type);
		}

		// Fixed in this commit: these three element types weren't read. The runtime uses them in its own
		// signatures, but it also reads them in a method signature of a file. The type was null and the bytes
		// of a generic parameter's rid or of the native view's type were read as the next parameter.
		[Fact]
		public void ElementTypesOfTheRuntimesOwnSignaturesAreRead() {
			// static void(native int, generic parameter row 0x81, System.__Canon, string)
			var signature = Assert.IsType<MethodSig>(ReadSig(DefaultCall, 4, Void, NativeValueTypeZapSig, I4, VarZapSig, 0x80, 0x81, CanonZapSig, String));

			Assert.Equal(4, signature.Params.Count);
			var native = Assert.IsType<NativeValueTypeZapSig>(signature.Params[0]);
			Assert.Equal(ElementType.NativeValueTypeZapSig, native.ElementType);
			Assert.Equal(ElementType.I4, native.Next.ElementType);
			var genericParam = Assert.IsType<VarZapSig>(signature.Params[1]);
			Assert.Equal(ElementType.VarZapSig, genericParam.ElementType);
			Assert.Equal(0x81U, genericParam.GenericParamRid);
			Assert.Null(genericParam.Next);
			var canon = Assert.IsType<CanonZapSig>(signature.Params[2]);
			Assert.Equal(ElementType.CanonZapSig, canon.ElementType);
			Assert.Null(canon.Next);
			Assert.Equal(ElementType.String, signature.Params[3].ElementType);
		}

		[Fact]
		public void NativeViewCanBeNestedAndBeTheElementOfOtherTypes() {
			// native native int*[]
			var type = ReadType(SZArray, Ptr, NativeValueTypeZapSig, NativeValueTypeZapSig, I4);

			var native = Assert.IsType<NativeValueTypeZapSig>(Assert.IsType<PtrSig>(Assert.IsType<SZArraySig>(type).Next).Next);
			Assert.Equal(ElementType.I4, Assert.IsType<NativeValueTypeZapSig>(native.Next).Next.ElementType);
		}

		[Fact]
		public void GenericParameterRowWithoutItsRidIsNotRead() {
			AssertInvalid(ReadType(VarZapSig));
			// The rid is a compressed number: 0x80 needs a second byte
			AssertInvalid(ReadType(VarZapSig, 0x80));
		}

		// Fixed in this commit: it was read as a class, so TypeSig.IsValueType was false and CLASS was written
		// (which the CLR doesn't load if the type is a value type). The CLR only checks whether the byte before
		// the generic type's token is CLASS: with any other byte, the type must be a value type.
		[Fact]
		public void GenericInstanceWithAnotherByteThanClassOrValueTypeIsAValueType() {
			// MyStruct<int>, with "int" where VALUETYPE should be
			var type = Assert.IsType<GenericInstSig>(ReadType(GenericInst, I4, structToken, 1, I4));

			Assert.IsType<ValueTypeSig>(type.GenericType);
			Assert.Equal("MyStruct", type.GenericType.TypeName);
			Assert.True(type.IsValueType);
			Assert.Equal(ElementType.I4, type.GenericArguments.Single().ElementType);
			// The normal forms
			Assert.True(ReadType(GenericInst, ValueType, structToken, 1, I4).IsValueType);
			Assert.False(ReadType(GenericInst, Class, classToken, 1, I4).IsValueType);
		}

		[Fact]
		public void StaticMethodSignature() {
			// static string(int, MyClass)
			var signature = Assert.IsType<MethodSig>(ReadSig(DefaultCall, 2, String, I4, Class, classToken));

			Assert.False(signature.HasThis);
			Assert.Equal("System.String", signature.RetType?.FullName);
			Assert.Equal(new[] { "System.Int32", "MyClass" }, signature.Params.Select(a => a?.FullName).ToArray());
			Assert.Null(signature.ParamsAfterSentinel);
		}

		[Fact]
		public void InstanceMethodSignature() {
			var signature = Assert.IsType<MethodSig>(ReadSig(HasThisFlag, 0, Void));

			Assert.True(signature.HasThis);
			Assert.Empty(signature.Params);
		}

		[Fact]
		public void GenericMethodSignature() {
			// 2 generic parameters: !!1 M<,>(!!0)
			var signature = Assert.IsType<MethodSig>(ReadSig(GenericFlag, 2, 1, MVar, 1, MVar, 0));

			Assert.True(signature.Generic);
			Assert.Equal(2U, signature.GenParamCount);
			Assert.IsType<GenericMVar>(signature.RetType);
		}

		[Fact]
		public void VarArgCallSiteSignatureHasTheParametersAfterTheSentinel() {
			// void(int, ..., string, int)
			var signature = Assert.IsType<MethodSig>(ReadSig(VarArgCall, 3, Void, I4, Sentinel, String, I4));

			Assert.Equal("System.Int32", Assert.Single(signature.Params)?.FullName);
			Assert.NotNull(signature.ParamsAfterSentinel);
			Assert.Equal(new[] { "System.String", "System.Int32" }, signature.ParamsAfterSentinel.Select(a => a?.FullName).ToArray());
		}

		// Fixed in 1c386599: the calling convention of runtime async methods, added in .NET 10
		[Fact]
		public void AsyncCallingConventionIsAMethodSignature() {
			var signature = Assert.IsType<MethodSig>(ReadSig(AsyncCall, 1, Void, I4));

			Assert.Equal((CallingConvention)AsyncCall, signature.CallingConvention & CallingConvention.Mask);
			Assert.Equal("System.Int32", Assert.Single(signature.Params)?.FullName);
		}

		[Fact]
		public void FieldSignature() =>
			Assert.Equal("System.Int32[]", Assert.IsType<FieldSig>(ReadSig(FieldCall, SZArray, I4)).Type?.FullName);

		[Fact]
		public void PropertySignature() {
			// An indexer: instance string this[int]
			var signature = Assert.IsType<PropertySig>(ReadSig(PropertyCall | HasThisFlag, 1, String, I4));

			Assert.True(signature.HasThis);
			Assert.Equal("System.String", signature.RetType?.FullName);
			Assert.Equal("System.Int32", Assert.Single(signature.Params)?.FullName);
		}

		[Fact]
		public void LocalSignature() {
			var signature = Assert.IsType<LocalSig>(ReadSig(LocalCall, 2, I4, Pinned, String));

			Assert.Equal(2, signature.Locals.Count);
			Assert.Equal("System.Int32", signature.Locals[0]?.FullName);
			Assert.IsType<PinnedSig>(signature.Locals[1]);
		}

		[Fact]
		public void GenericMethodInstantiationSignature() {
			var signature = Assert.IsType<GenericInstMethodSig>(ReadSig(GenericInstCall, 2, I4, String));

			Assert.Equal(new[] { "System.Int32", "System.String" }, signature.GenericArguments.Select(a => a?.FullName).ToArray());
		}

		// Fixed in this commit: the signature couldn't be read if its generic parameter count was bigger than 0xFFFF.
		// The CLR ignores the count (see GenericParameterCountTests). 0x1FFFFFFF is the biggest compressed integer.
		[Theory]
		[InlineData(new byte[] { 0xC0, 0x00, 0xFF, 0xFF }, 0xFFFF)]
		[InlineData(new byte[] { 0xC0, 0x01, 0x00, 0x00 }, 0x10000)]
		[InlineData(new byte[] { 0xDF, 0xFF, 0xFF, 0xFF }, 0x1FFFFFFF)]
		public void SignatureCanHaveAnyGenericParameterCount(byte[] compressedCount, int count) {
			byte[] Sig(byte callingConvention) => [(byte)(callingConvention | GenericFlag), .. compressedCount, 1, I4, String];
			void Check(MethodBaseSig? signature) {
				Assert.NotNull(signature);
				Assert.Equal((uint)count, signature.GenParamCount);
				Assert.Equal("System.Int32", signature.RetType.FullName);
				Assert.Equal("System.String", Assert.Single(signature.Params).FullName);
			}

			Check(ReadSig(Sig(DefaultCall)) as MethodSig);
			Check(ReadSig(Sig(PropertyCall)) as PropertySig);
			var fnPtr = Assert.IsType<FnPtrSig>(ReadType([FnPtr, .. Sig(DefaultCall)]));
			Check(fnPtr.MethodSig);
		}

		// Fixed in 6c76fd18: the CLR's limit. The count is the compressed integer 0x10000.
		[Fact]
		public void MethodSignatureWithMoreThan65535ParametersIsNull() =>
			Assert.Null(ReadSig(DefaultCall, 0xC0, 0x01, 0x00, 0x00, Void));

		// Found by mutation testing: 0xFFFF elements is the most a signature can have, also if the signature has the
		// bytes of more elements. Counts are compressed integers: C0 00 FF FF is 0xFFFF and C0 01 00 00 is 0x10000.
		[Theory]
		[InlineData(DefaultCall, true)]
		[InlineData(PropertyCall, true)]
		[InlineData(LocalCall, false)]
		[InlineData(GenericInstCall, false)]
		public void SignatureCanHaveUpTo65535Elements(byte callingConvention, bool hasReturnType) {
			byte[] Sig(int count, params byte[] compressedCount) {
				var signature = new List<byte> { callingConvention };
				signature.AddRange(compressedCount);
				if (hasReturnType)
					signature.Add(Void);
				signature.AddRange(Enumerable.Repeat(I4, count));
				return [.. signature];
			}
			static IList<TypeSig> GetElements(CallingConventionSig? signature) => signature switch {
				MethodBaseSig methodBaseSig => methodBaseSig.Params,
				LocalSig localSig => localSig.Locals,
				GenericInstMethodSig genericInstMethodSig => genericInstMethodSig.GenericArguments,
				_ => throw new InvalidOperationException(),
			};

			var elements = GetElements(ReadSig(Sig(0xFFFF, 0xC0, 0x00, 0xFF, 0xFF)));
			Assert.Equal(0xFFFF, elements.Count);
			Assert.All(elements, a => Assert.Equal(ElementType.I4, a.ElementType));
			// All 0x10000 elements are there, but it's more than the CLR allows
			Assert.Null(ReadSig(Sig(0x10000, 0xC0, 0x01, 0x00, 0x00)));
		}

		// Found by mutation testing: nothing checked a sentinel after the last parameter. There are no parameters
		// after it, but the list isn't null so the sentinel is written again.
		[Fact]
		public void SentinelAfterTheLastParameterIsAnEmptyList() {
			var signature = Assert.IsType<MethodSig>(ReadSig(VarArgCall, 1, Void, I4, Sentinel));

			Assert.Equal("System.Int32", Assert.Single(signature.Params)?.FullName);
			Assert.NotNull(signature.ParamsAfterSentinel);
			Assert.Empty(signature.ParamsAfterSentinel);
			Assert.Null(signature.ExtraData);
		}

		// The signature of a function pointer ends after its last parameter (the CLR's SigParser::SkipSignature()),
		// so a sentinel after it is the sentinel of the signature that has the function pointer
		[Fact]
		public void SentinelAfterAFunctionPointerBelongsToTheOuterSignature() {
			// vararg void(method void *(), ..., int32)
			var signature = Assert.IsType<MethodSig>(ReadSig(VarArgCall, 2, Void, FnPtr, DefaultCall, 0, Void, Sentinel, I4));

			var fnPtr = Assert.IsType<FnPtrSig>(Assert.Single(signature.Params));
			Assert.Null(fnPtr.MethodSig.ParamsAfterSentinel);
			Assert.NotNull(signature.ParamsAfterSentinel);
			Assert.Equal("System.Int32", Assert.Single(signature.ParamsAfterSentinel)?.FullName);
		}

		// Found by mutation testing: the signature of a calli instruction is always a method signature. A method's
		// calling convention is kept with its flags (0x20 = has this, 0x40 = explicit this). Any other one (a field,
		// locals, a property, a generic method instantiation, 0x0D-0x0F) is the default calling convention with the
		// same flags. DynamicMethodBodyReader reads its calli signatures this way.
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
			var signature = SignatureReader.ReadCalliSig(module, module.CorLibTypes, [callingConvention, 2, Void, I4, String], new GenericParamContext());

			Assert.NotNull(signature);
			Assert.Equal((CallingConvention)expected, signature.CallingConvention);
			Assert.Equal(ElementType.Void, signature.RetType.ElementType);
			Assert.Equal(new[] { "System.Int32", "System.String" }, signature.Params.Select(a => a.FullName).ToArray());
			Assert.Null(signature.ExtraData);
		}

		[Fact]
		public void EmptyOrTruncatedCalliSignatureIsNull() {
			Assert.Null(SignatureReader.ReadCalliSig(module, module.CorLibTypes, [], new GenericParamContext()));
			Assert.Null(SignatureReader.ReadCalliSig(module, module.CorLibTypes, [DefaultCall], new GenericParamContext()));
		}

		// A property whose signature is a field signature is a property without parameters whose type is the field's type,
		// like in the CLR. It's not if the calling convention has other bits: the CLR has no type then.
		[Theory]
		[InlineData(FieldCall, true)]
		[InlineData(FieldCall | HasThisFlag, false)]
		public void PropertyWithAFieldSignature(byte callingConvention, bool isValid) {
			var image = CSharpCompiler.Compile("public class C { public int this[int a] => 0; }").Image;
			var patcher = new MetadataPatcher(image);
			uint rid = patcher.FindRow(Table.Property, "Name", "Item");
			uint blobOffset = patcher.GetCell(Table.Property, rid, "Type");
			long fileOffset = patcher.GetStreamFileOffset("#Blob") + blobOffset;
			// The length, then: instance property, 1 parameter, int32, int32
			Assert.Equal(new byte[] { 4, PropertyCall | HasThisFlag, 1, I4, I4 }, image.Skip((int)fileOffset).Take(5).ToArray());
			// A field of type int32. The 2 bytes after it would be the signature 'property int32()'.
			patcher.SetBytes(fileOffset + 1, callingConvention, I4, 0, I4);
			using var patched = ModuleDefMD.Load(patcher.ToArray());

			var property = patched.Find("C", isReflectionName: true)!.Properties.Single();
			Assert.Equal(!isValid, property.PropertySig.IsInvalid);
			if (!isValid)
				return;
			Assert.Equal(CallingConvention.Property, property.PropertySig.CallingConvention);
			Assert.Equal("System.Int32", property.PropertySig.RetType.FullName);
			Assert.Empty(property.PropertySig.Params);
			Assert.Equal(new byte[] { 0, I4 }, property.PropertySig.ExtraData);

			// It's written as a property signature
			var stream = new System.IO.MemoryStream();
			patched.Write(stream);
			using var written = ModuleDefMD.Load(stream.ToArray());
			var writtenSig = written.Find("C", isReflectionName: true)!.Properties.Single().PropertySig;
			Assert.Equal(CallingConvention.Property, writtenSig.CallingConvention);
			Assert.Equal("System.Int32", writtenSig.RetType.FullName);
			Assert.Empty(writtenSig.Params);
		}

		[Theory]
		[InlineData(new byte[0])]
		[InlineData(new byte[] { DefaultCall })]
		[InlineData(new byte[] { DefaultCall, 1 })]
		[InlineData(new byte[] { FieldCall })]
		public void TruncatedSignatureIsNull(byte[] signature) =>
			Assert.Null(ReadSig(signature));

		[Fact]
		public void MethodSignatureWithAMissingParameterHasAnInvalidParameter() {
			// 2 parameters, but only one is there
			var signature = ReadSig(DefaultCall, 2, Void, I4);

			// dnlib keeps what it could read: the caller sees which parameter is invalid
			if (signature is MethodSig methodSig) {
				Assert.Equal(2, methodSig.Params.Count);
				Assert.Equal("System.Int32", methodSig.Params[0].FullName);
				Assert.True(methodSig.Params[1].IsInvalid);
			}
		}

		// A function pointer whose signature has a function pointer ... nested too deeply: the reader skips the
		// signature at the limit, so the parameters after it are still read. Every kind of signature can be at
		// the limit.
		public static TheoryData<string, byte[]> InnermostSignatures => new() {
			{ "method", new byte[] { DefaultCall, 2, Void, I4, String } },
			{ "generic method", new byte[] { GenericFlag, 1, 1, Void, MVar, 0 } },
			{ "generic method with more than 65535 generic parameters", new byte[] { GenericFlag, 0xC0, 0x01, 0x00, 0x00, 1, Void, MVar, 0 } },
			{ "method with this", new byte[] { HasThisFlag, 0, Void } },
			{ "vararg method", new byte[] { VarArgCall, 2, Void, I4, Sentinel, String } },
			{ "field", new byte[] { FieldCall, I4 } },
			{ "property", new byte[] { PropertyCall, 1, I4, String } },
			// A function pointer with the calling convention of a local signature, a generic method instance or an
			// unknown one (0x0D-0x0F) is read as a method signature, like the CLR (1077720e)
			{ "local", new byte[] { LocalCall, 2, Void, I4, String } },
			{ "generic method instance", new byte[] { GenericInstCall, 1, Void, I4 } },
			{ "unknown calling convention 0x0D", new byte[] { 0x0D, 1, Void, I4 } },
			{ "unknown calling convention 0x0E", new byte[] { 0x0E, 0, Void } },
			{ "unknown calling convention 0x0F", new byte[] { 0x0F, 2, I4, String, I4 } },
		};

		[Theory, MemberData(nameof(InnermostSignatures))]
		public void ParameterAfterAFunctionPointerThatIsNestedTooDeeplyIsRead(string description, byte[] innermostSignature) {
			Assert.NotEmpty(description);
			// static void(FnPtr(static void(FnPtr(...))), string)
			var signature = new List<byte> { DefaultCall, 2, Void };
			for (int i = 0; i < 150; i++)
				signature.AddRange(new byte[] { FnPtr, DefaultCall, 1, Void });
			signature.Add(FnPtr);
			signature.AddRange(innermostSignature);
			signature.Add(String);

			var methodSig = Assert.IsType<MethodSig>(ReadSig([.. signature]));

			Assert.Equal(2, methodSig.Params.Count);
			Assert.Equal(ElementType.String, methodSig.Params[1].ElementType);
		}

		// A truncated type or signature at the limit is skipped up to the end of the signature without reading
		// past it: the last parameter is the arrays of nothing, like any type at the limit
		public static TheoryData<string, byte[]> TruncatedInnermostTypes => new() {
			{ "module without its number", new byte[] { Module } },
			{ "array without a rank", new byte[] { Array, I4 } },
			{ "array without the number of sizes", new byte[] { Array, I4, 2 } },
			{ "array with fewer sizes than their number", new byte[] { Array, I4, 2, 3 } },
			// 0x80 is the first byte of a two-byte compressed number
			{ "array with a truncated size", new byte[] { Array, I4, 2, 1, 0x80 } },
			{ "array without the number of lower bounds", new byte[] { Array, I4, 2, 0 } },
			{ "array with a truncated lower bound", new byte[] { Array, I4, 2, 0, 1, 0x80 } },
			{ "generic function pointer without the number of generic parameters", new byte[] { FnPtr, GenericFlag } },
			{ "function pointer without the number of parameters", new byte[] { FnPtr, GenericFlag, 1 } },
			{ "function pointer with a local signature without its count", new byte[] { FnPtr, LocalCall } },
		};

		[Theory, MemberData(nameof(TruncatedInnermostTypes))]
		public void TruncatedTypeThatIsNestedTooDeeplyIsSkipped(string description, byte[] innermostType) {
			Assert.NotEmpty(description);
			// static void(int, TooDeep)
			var signature = new List<byte> { DefaultCall, 2, Void, I4 };
			signature.AddRange(Enumerable.Repeat(SZArray, 300));

			var methodSig = Assert.IsType<MethodSig>(ReadSig([.. signature, .. innermostType]));

			Assert.Equal(2, methodSig.Params.Count);
			Assert.Equal(ElementType.I4, methodSig.Params[0].ElementType);
			var type = methodSig.Params[1];
			int arrays = 0;
			for (; type is SZArraySig; type = type.Next)
				arrays++;
			AssertInvalid(type);
			Assert.InRange(arrays, 10, 299);
		}

		// Arrays whose sizes or lower bounds are truncated before the end of the signature: the reader reads up to
		// the end, so nothing can follow them
		public static TheoryData<string, byte[]> ArraysTruncatedBeforeTheEnd => new() {
			{ "more sizes than bytes left", new byte[] { Array, I4, 2, 5 } },
			{ "more lower bounds than bytes left", new byte[] { Array, I4, 2, 0, 5 } },
			// 0xE0 starts a compressed unsigned number (the CLR treats it as 0xC0) but not a signed one
			{ "lower bound that isn't a signed number", new byte[] { Array, I4, 2, 0, 1, 0xE0, 0, 0, 0 } },
		};

		// The type after such an array is read the same way if the array is nested too deeply: it isn't there.
		// Fixed: the code that skips too deeply nested types read the next type after the count, so the
		// signature was valid with a string parameter.
		[Theory, MemberData(nameof(ArraysTruncatedBeforeTheEnd))]
		public void TypeAfterATruncatedArrayIsTheSameAtTheLimit(string description, byte[] array) {
			Assert.NotEmpty(description);
			// static void(T, string), T = the array or 300 times "array of" the array
			var normal = new List<byte> { DefaultCall, 2, Void };
			normal.AddRange(array);
			normal.Add(String);
			var nested = new List<byte> { DefaultCall, 2, Void };
			nested.AddRange(Enumerable.Repeat(SZArray, 300));
			nested.AddRange(array);
			nested.Add(String);

			// The signature has a parameter less than its count: it's invalid in both cases
			Assert.Null(ReadSig([.. normal]));
			Assert.Null(ReadSig([.. nested]));
		}

		// An element type that doesn't start a type (END) is skipped as one byte at the limit, like the CLR's
		// SigParser::SkipExactlyOne() does
		[Fact]
		public void EndElementTypeThatIsNestedTooDeeplyIsOneByte() {
			var signature = new List<byte> { DefaultCall, 2, Void };
			signature.AddRange(Enumerable.Repeat(SZArray, 300));
			signature.Add(0x00);
			signature.Add(String);

			var methodSig = Assert.IsType<MethodSig>(ReadSig([.. signature]));

			Assert.Equal(ElementType.String, methodSig.Params[1].ElementType);
		}

		// The overloads that read a signature from a blob of the module, from a DataReader, or with a helper that
		// isn't a module all read the same signature
		[Fact]
		public void EveryOverloadReadsTheSameSignature() {
			byte[] methodSig = [DefaultCall, 1, Void, I4];
			byte[] typeSig = [SZArray, String];
			var gpContext = new GenericParamContext();
			var corLib = module.CorLibTypes;
			var sigs = new[] {
				SignatureReader.ReadSig(module, methodSig, gpContext),
				SignatureReader.ReadSig(module, ByteArrayDataReaderFactory.CreateReader(methodSig)),
				SignatureReader.ReadSig(module, ByteArrayDataReaderFactory.CreateReader(methodSig), gpContext),
				SignatureReader.ReadSig(module, corLib, methodSig),
				SignatureReader.ReadSig(module, corLib, ByteArrayDataReaderFactory.CreateReader(methodSig)),
			};
			Assert.All(sigs, a => Assert.Equal("System.Void (System.Int32)", Assert.IsType<MethodSig>(a).ToString()));
			var types = new[] {
				SignatureReader.ReadTypeSig(module, typeSig, gpContext),
				SignatureReader.ReadTypeSig(module, ByteArrayDataReaderFactory.CreateReader(typeSig)),
				SignatureReader.ReadTypeSig(module, ByteArrayDataReaderFactory.CreateReader(typeSig), gpContext),
				SignatureReader.ReadTypeSig(module, corLib, typeSig),
				SignatureReader.ReadTypeSig(module, corLib, ByteArrayDataReaderFactory.CreateReader(typeSig)),
				SignatureReader.ReadTypeSig(module, corLib, typeSig, gpContext, out _),
			};
			Assert.All(types, a => Assert.Equal("System.String[]", a.FullName));
		}

		// The blobs of the module: the signature of a field, of a method and of a type spec
		[Fact]
		public void SignaturesAreReadFromTheBlobsOfTheModule() {
			var type = module.Find("MyClass", isReflectionName: true)!;
			var constructor = type.FindDefaultConstructor()!;
			Assert.True(module.TablesStream.TryReadMethodRow(constructor.Rid, out var row));

			Assert.IsType<MethodSig>(SignatureReader.ReadSig(module, row.Signature));
			Assert.IsType<MethodSig>(module.ReadSignature(row.Signature));
			// A method signature isn't a type: the reader reads the calling convention byte as an element type
			AssertInvalid(SignatureReader.ReadTypeSig(module, uint.MaxValue));
			AssertInvalid(SignatureReader.ReadTypeSig(module, uint.MaxValue, out var extraData));
			Assert.Null(extraData);
			AssertInvalid(module.ReadTypeSignature(uint.MaxValue));
			AssertInvalid(module.ReadTypeSignature(uint.MaxValue, new GenericParamContext()));
			AssertInvalid(module.ReadTypeSignature(uint.MaxValue, out _));
			AssertInvalid(module.ReadTypeSignature(uint.MaxValue, new GenericParamContext(), out _));
		}

		// Converts the address 0x1234 of a runtime type to System.Int64
		sealed class AddressHelper : ISignatureReaderHelper {
			readonly ModuleDefMD module;
			public AddressHelper(ModuleDefMD module) => this.module = module;
			public ITypeDefOrRef? ResolveTypeDefOrRef(uint codedToken, GenericParamContext gpContext) => module.ResolveTypeDefOrRef(codedToken, gpContext);
			public TypeSig? ConvertRTInternalAddress(IntPtr address) => address == new IntPtr(0x1234) ? module.CorLibTypes.Int64 : null;
		}

		// The runtime writes the address as a pointer: it has the byte order of the CPU, unlike the rest of a signature
		static byte[] Address(int value) => IntPtr.Size == 4 ? BitConverter.GetBytes(value) : BitConverter.GetBytes((long)value);

		// The runtime's own signatures can have the address of a type. A helper that knows the runtime converts it.
		[Fact]
		public void TheAddressOfARuntimeTypeIsConvertedByTheHelper() {
			var helper = new AddressHelper(module);
			var corLib = module.CorLibTypes;

			Assert.Equal("System.Int64", SignatureReader.ReadTypeSig(helper, corLib, [Internal, .. Address(0x1234)]).FullName);
			var required = SignatureReader.ReadTypeSig(helper, corLib, [CModInternal, 1, .. Address(0x1234), I4]);
			Assert.Equal("System.Int64", Assert.IsType<CModReqdSig>(required).Modifier.FullName);
			var optional = SignatureReader.ReadTypeSig(helper, corLib, [CModInternal, 0, .. Address(0x1234), I4]);
			Assert.Equal("System.Int64", Assert.IsType<CModOptSig>(optional).Modifier.FullName);
			// An address that the helper doesn't know
			AssertInvalid(SignatureReader.ReadTypeSig(helper, corLib, [Internal, .. Address(0x4321)]));
		}

		sealed class ThrowingHelper : ISignatureReaderHelper {
			public ITypeDefOrRef? ResolveTypeDefOrRef(uint codedToken, GenericParamContext gpContext) => throw new InvalidOperationException("Can't resolve");
			public TypeSig? ConvertRTInternalAddress(IntPtr address) => throw new InvalidOperationException("Can't convert");
		}

		// An exception that the helper throws while a type is read makes the whole type the invalid type
		[Fact]
		public void TypeIsInvalidIfTheHelperThrows() {
			var reader = ByteArrayDataReaderFactory.CreateReader([SZArray, Class, classToken]);

			var type = SignatureReader.ReadTypeSig(new ThrowingHelper(), module.CorLibTypes, reader, new GenericParamContext(), out var extraData);

			AssertInvalid(type);
			Assert.Null(extraData);
		}
	}
}
