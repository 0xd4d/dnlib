// dnlib: See LICENSE.txt for more info

using System;
using System.Collections;
using System.Linq;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// Small parts of the API: the hash algorithms that have a .NET name, the element type of a constant that's
	/// created from a value, which ITypes contain a generic parameter, the vtables of a module, and the constructors
	/// and helpers of a few small classes and structs.
	/// </summary>
	public class SmallApiTests {
		// Only the algorithms that .NET has are named
		[Theory]
		[InlineData(AssemblyHashAlgorithm.MD5, "MD5")]
		[InlineData(AssemblyHashAlgorithm.SHA1, "SHA1")]
		[InlineData(AssemblyHashAlgorithm.SHA_256, "SHA256")]
		[InlineData(AssemblyHashAlgorithm.MD2, null)]
		[InlineData(AssemblyHashAlgorithm.MD4, null)]
		[InlineData(AssemblyHashAlgorithm.MAC, null)]
		[InlineData(AssemblyHashAlgorithm.SSL3_SHAMD5, null)]
		[InlineData(AssemblyHashAlgorithm.HMAC, null)]
		[InlineData(AssemblyHashAlgorithm.TLS1PRF, null)]
		[InlineData(AssemblyHashAlgorithm.HASH_REPLACE_OWF, null)]
		public void HashAlgorithmsHaveTheirDotNetNames(AssemblyHashAlgorithm algorithm, string? expectedName) =>
			Assert.Equal(expectedName, algorithm.GetName());

		[Theory]
		[InlineData(true, ElementType.Boolean)]
		[InlineData('c', ElementType.Char)]
		[InlineData((sbyte)1, ElementType.I1)]
		[InlineData((byte)1, ElementType.U1)]
		[InlineData((short)1, ElementType.I2)]
		[InlineData((ushort)1, ElementType.U2)]
		[InlineData(1, ElementType.I4)]
		[InlineData(1U, ElementType.U4)]
		[InlineData(1L, ElementType.I8)]
		[InlineData(1UL, ElementType.U8)]
		[InlineData(1.5f, ElementType.R4)]
		[InlineData(1.5, ElementType.R8)]
		[InlineData("text", ElementType.String)]
		[InlineData(null, ElementType.Class)]
		public void AConstantHasTheElementTypeOfItsValue(object? value, ElementType expected) {
			var constant = new ConstantUser(value);

			Assert.Equal(expected, constant.Type);
			Assert.Equal(value, constant.Value);
		}

		[Fact]
		public void AConstantOfAnotherTypeIsVoid() {
			Assert.Equal(ElementType.Void, new ConstantUser(DateTime.MinValue).Type);
			Assert.Equal(ElementType.End, new ConstantUser().Type);
		}

		[Fact]
		public void EveryKindOfITypeIsCheckedForGenericParameters() {
			var module = new ModuleDefUser("Test.dll");
			var exported = new ExportedTypeUser(module, 0, "Ns", "Exported", TypeAttributes.Public, new AssemblyRefUser("Other"));

			Assert.True(TypeHelper.ContainsGenericParameter((IType)new GenericVar(0)));
			Assert.True(TypeHelper.ContainsGenericParameter((IType)new TypeSpecUser(new GenericMVar(0))));
			Assert.False(TypeHelper.ContainsGenericParameter((IType)exported));
			Assert.False(TypeHelper.ContainsGenericParameter(exported));
			Assert.True(TypeHelper.ContainsGenericParameter((CallingConventionSig)new FieldSig(new GenericVar(0))));
			Assert.True(TypeHelper.ContainsGenericParameter((CallingConventionSig)new LocalSig(new GenericVar(0))));
			Assert.True(TypeHelper.ContainsGenericParameter((CallingConventionSig)new GenericInstMethodSig(new GenericMVar(0))));
			Assert.False(TypeHelper.ContainsGenericParameter((CallingConventionSig)new LocalSig(module.CorLibTypes.Int32)));
		}

		// A function pointer's signature is searched for generic parameters
		[Fact]
		public void SignatureOfAFunctionPointerIsCheckedForGenericParameters() {
			var int32 = new ModuleDefUser("Test.dll").CorLibTypes.Int32;

			Assert.True(TypeHelper.ContainsGenericParameter(new FnPtrSig(MethodSig.CreateStatic(int32, new GenericMVar(0)))));
			Assert.False(TypeHelper.ContainsGenericParameter(new FnPtrSig(MethodSig.CreateStatic(int32, int32))));
			Assert.False(TypeHelper.ContainsGenericParameter(new FnPtrSig(null)));
		}

		// null contains no generic parameter
		[Fact]
		public void NullContainsNoGenericParameter() {
			Assert.False(TypeHelper.ContainsGenericParameter((CallingConventionSig?)null));
			Assert.False(TypeHelper.ContainsGenericParameter((FieldSig?)null));
			Assert.False(TypeHelper.ContainsGenericParameter((MethodBaseSig?)null));
			Assert.False(TypeHelper.ContainsGenericParameter((LocalSig?)null));
			Assert.False(TypeHelper.ContainsGenericParameter((GenericInstMethodSig?)null));
			Assert.False(TypeHelper.ContainsGenericParameter((IType?)null));
			Assert.False(TypeHelper.ContainsGenericParameter((TypeSpec?)null));
			Assert.False(TypeHelper.ContainsGenericParameter((TypeSig?)null));
		}

		// A generic parameter that's deeper in a signature than the recursion limit isn't found (an invalid file
		// can have a signature that contains itself)
		[Fact]
		public void GenericParameterIsOnlyFoundUpToTheRecursionLimit() {
			var int32 = new ModuleDefUser("Test.dll").CorLibTypes.Int32;
			var genericType = new ClassSig(new TypeRefUser(null, "Ns", "Generic`1"));
			static TypeSig Wrap(TypeSig sig, int depth) {
				for (int i = 0; i < depth; i++)
					sig = new SZArraySig(sig);
				return sig;
			}

			foreach (var leaf in new TypeSig[] { new FnPtrSig(MethodSig.CreateStatic(int32, new GenericMVar(0))), new GenericInstSig(genericType, new GenericMVar(0)) }) {
				Assert.True(TypeHelper.ContainsGenericParameter(Wrap(leaf, 10)));
				// The limit is reached in each method that checks a part of the signature
				for (int depth = RecursionCounter.MAX_RECURSION_COUNT - 5; depth <= RecursionCounter.MAX_RECURSION_COUNT; depth++)
					TypeHelper.ContainsGenericParameter(Wrap(leaf, depth));
				Assert.False(TypeHelper.ContainsGenericParameter(Wrap(leaf, RecursionCounter.MAX_RECURSION_COUNT + 5)));
			}
		}

		// A module can get vtables (the methods that native code calls) created with the API
		[Fact]
		public void VTablesAreCreatedWithTheirFlags() {
			var vtables = new VTableFixups();
			var vtable = new VTable(VTableFlags.Bit64 | VTableFlags.FromUnmanaged);
			vtable.Methods.Add(null);
			vtables.VTables.Add(vtable);
			vtables.VTables.Add(new VTable());

			Assert.Equal(2, vtables.VTables.Count);
			Assert.Same(vtable, ((IEnumerable)vtables).Cast<VTable>().First());
			Assert.Equal(VTableFlags.Bit64 | VTableFlags.FromUnmanaged, vtable.Flags);
			Assert.True(vtable.Is64Bit);
			Assert.Null(((IEnumerable)vtable).Cast<IMethod?>().Single());
			Assert.Empty(vtables.VTables[1].Methods);
			Assert.NotNull(vtable.ToString());
		}

		// The constructors with fewer arguments set the other values to their defaults
		[Fact]
		public void ConstructorsWithFewerArgumentsUseDefaults() {
			Assert.Equal(3U, new GenericVar(3U).Number);
			Assert.Equal(4U, new GenericMVar(4U).Number);
			Assert.True(new GenericVar(3U).IsTypeVar);
			Assert.True(new GenericMVar(4U).IsMethodVar);

			var layout = new ClassLayoutUser();
			Assert.Equal(0, layout.PackingSize);
			Assert.Equal(0U, layout.ClassSize);
			var param = new ParamDefUser();
			Assert.Equal(0, param.Sequence);
			Assert.True(UTF8String.IsNullOrEmpty(param.Name));
			var methodSig = MethodSig.CreateStatic(new ModuleDefUser().CorLibTypes.Void);
			Assert.Same(methodSig, new StandAloneSigUser(methodSig).MethodSig);
			var nativeBody = new dnlib.DotNet.Emit.NativeMethodBody();
			Assert.Equal((dnlib.PE.RVA)0, nativeBody.RVA);
			nativeBody.RVA = (dnlib.PE.RVA)0x2000;
			Assert.Equal((dnlib.PE.RVA)0x2000, nativeBody.RVA);
			var withImplFlags = new MethodDefUser("M", methodSig, MethodImplAttributes.Native);
			Assert.Same(methodSig, withImplFlags.MethodSig);
			Assert.Equal(MethodImplAttributes.Native, withImplFlags.ImplAttributes);
			Assert.Equal((MethodAttributes)0, withImplFlags.Attributes);

			var context = new ModuleContext();
			var options = new ModuleCreationOptions(context, CLRRuntimeReaderKind.Mono);
			Assert.Same(context, options.Context);
			Assert.Equal(CLRRuntimeReaderKind.Mono, options.Runtime);

			var method = new MethodDefUser("M");
			var type = new TypeDefUser("T");
			type.Methods.Add(method);
			var withoutType = new GenericParamContext(method);
			Assert.Null(withoutType.Type);
			Assert.Same(method, withoutType.Method);
			Assert.Same(type, GenericParamContext.Create(method).Type);
			Assert.True(GenericParamContext.Create((MethodDef?)null).IsEmpty);
		}

		// A context with only an assembly resolver gets a resolver that uses it; one with only a resolver has no
		// assembly resolver
		[Fact]
		public void ModuleContextCreatesAResolverForItsAssemblyResolver() {
			var assemblyResolver = new AssemblyResolver();
			var resolver = new Resolver(assemblyResolver);

			Assert.IsType<Resolver>(new ModuleContext(assemblyResolver, null).Resolver);
			var withResolver = new ModuleContext(resolver);
			Assert.Same(resolver, withResolver.Resolver);
			Assert.IsType<NullResolver>(withResolver.AssemblyResolver);
		}

		// The element type of a CorLibTypeSig is one of the corlib types'. Fixed in this commit: any element type was
		// accepted, and eg. Array or Class threw an InvalidCastException in the signature writer, SigComparer and
		// the Importer, which cast a TypeSig to the class of its element type.
		[Fact]
		public void CorLibTypeSigOnlyAcceptsTheElementTypeOfACorLibType() {
			var corLib = new ModuleDefUser().CorLibTypes;
			var type = corLib.Object.TypeDefOrRef;
			var valid = new[] {
				ElementType.Void, ElementType.Boolean, ElementType.Char, ElementType.I1, ElementType.U1, ElementType.I2,
				ElementType.U2, ElementType.I4, ElementType.U4, ElementType.I8, ElementType.U8, ElementType.R4, ElementType.R8,
				ElementType.String, ElementType.TypedByRef, ElementType.I, ElementType.U, ElementType.Object,
			};
			for (int i = 0; i <= 0xFF; i++) {
				var elementType = (ElementType)i;
				if (Array.IndexOf(valid, elementType) >= 0)
					Assert.Equal(elementType, new CorLibTypeSig(type, elementType).ElementType);
				else
					Assert.Throws<ArgumentException>(() => new CorLibTypeSig(type, elementType));
			}
		}

		// A CorLibTypeSig is a TypeDef or a TypeRef. IsValueType is false for a signature that has no type.
		[Fact]
		public void SignaturesWithoutATypeAreNotValueTypes() {
			var corLib = new ModuleDefUser().CorLibTypes;
			Assert.Throws<ArgumentException>(() => new CorLibTypeSig(new TypeSpecUser(corLib.Int32), ElementType.I4));
			Assert.False(new PinnedSig(null).IsValueType);
			Assert.False(new GenericInstSig(null).IsValueType);
			Assert.True(new PinnedSig(corLib.Int32).IsValueType);
			IFullName name = corLib.Int32;
			Assert.Equal("Int32", name.Name.String);
			Assert.Throws<NotSupportedException>(() => name.Name = "Other");
		}

		// The type of the core library that a primitive type is
		[Fact]
		public void CorLibTypeOfAType() {
			var corLibModule = new ModuleDefUser("mscorlib.dll");
			new AssemblyDefUser("mscorlib").Modules.Add(corLibModule);
			var uintPtr = new TypeDefUser("System", "UIntPtr");
			corLibModule.Types.Add(uintPtr);
			var corLib = corLibModule.CorLibTypes;

			Assert.Same(corLib.UIntPtr, corLib.GetCorLibTypeSig(uintPtr));
			Assert.Same(corLib.Int32, corLib.GetCorLibTypeSig(corLib.Int32.TypeDefOrRef));
			Assert.Null(corLib.GetCorLibTypeSig(new TypeDefUser("System", "UIntPtr")));
		}

		// The non-nested scope type of a nested TypeRef is the outermost TypeRef, of other types it's their scope type
		[Fact]
		public void NonNestedScopeTypeOfATypeRefIsTheOutermostTypeRef() {
			var module = new ModuleDefUser("Test.dll");
			var outer = new TypeRefUser(module, "Ns", "Outer", module);
			var inner = new TypeRefUser(module, "", "Inner", new TypeRefUser(module, "", "Middle", outer));
			var definition = new TypeDefUser("Ns", "Type");

			Assert.Same(outer, inner.GetNonNestedTypeRefScope());
			Assert.Same(outer, new TypeSpecUser(new ClassSig(inner)).GetNonNestedTypeRefScope());
			Assert.Same(definition, definition.GetNonNestedTypeRefScope());
			Assert.Null(((IType?)null).GetNonNestedTypeRefScope());
		}

		// A vtable without methods, and the non-generic enumerator of a vtable and of the vtables of a module
		[Fact]
		public void VTableWithoutMethods() {
			var vtable = new VTable((dnlib.PE.RVA)0x1234, VTableFlags.Bit32, 0);
			Assert.Equal("0 00001234", vtable.ToString());
			Assert.False(((IEnumerable)vtable).GetEnumerator().MoveNext());
			var fixups = new VTableFixups();
			fixups.VTables.Add(vtable);
			var enumerator = ((IEnumerable)fixups).GetEnumerator();
			Assert.True(enumerator.MoveNext());
			Assert.Same(vtable, enumerator.Current);
		}

		// A MethodSpec's signature (as an IMethod) is the one of its generic method, and setting it sets the
		// method's. Without a method there's nothing to set.
		[Fact]
		public void SignatureOfAMethodSpecIsTheOneOfItsMethod() {
			var corLib = new ModuleDefUser().CorLibTypes;
			var method = new MethodDefUser("M", MethodSig.CreateStaticGeneric(1, corLib.Void));
			IMethod spec = new MethodSpecUser(method, new GenericInstMethodSig(corLib.Int32));
			var newSig = MethodSig.CreateStaticGeneric(1, corLib.Int32);

			spec.MethodSig = newSig;

			Assert.Same(newSig, method.MethodSig);
			IMethod noMethod = new MethodSpecUser();
			noMethod.MethodSig = newSig;
			// Without a method it has the invalid method reference, whose signature is an invalid signature that can't be set
			Assert.True(noMethod.MethodSig.IsInvalid);
		}

		// The module that a ModuleRef names: the module itself if it has its name (in any case), else another
		// module of its assembly. Without a module, a ModuleRef or a TypeRef has nothing to look in.
		[Fact]
		public void DefinitionModuleOfAModuleRef() {
			var module = new ModuleDefUser("Asm.dll");
			var other = new ModuleDefUser("Other.netmodule");
			var assembly = new AssemblyDefUser("Asm");
			assembly.Modules.Add(module);
			assembly.Modules.Add(other);

			Assert.Same(module, new ModuleRefUser(module, "ASM.DLL").DefinitionModule);
			Assert.Same(other, new ModuleRefUser(module, "Other.netmodule").DefinitionModule);
			Assert.Null(new ModuleRefUser(null, "Asm.dll").DefinitionModule);
			Assert.Null(new TypeRefUser(null, "Ns", "Type").Resolve());
		}

		// The ResolveToken() extension method of an ITokenResolver uses an empty generic parameter context
		[Fact]
		public void ResolveTokenWithoutAGenericParameterContext() {
			using (var module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image)) {
				ITokenResolver resolver = module;
				var type = module.Types[1];
				Assert.Same(type, resolver.ResolveToken(type.MDToken.Raw));
			}
		}
	}
}
