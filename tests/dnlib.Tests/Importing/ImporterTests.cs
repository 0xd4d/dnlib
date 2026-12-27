// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.TestUtils;
using Xunit;
using FieldAttributes = dnlib.DotNet.FieldAttributes;
using MethodImplAttributes = dnlib.DotNet.MethodImplAttributes;
using TypeAttributes = dnlib.DotNet.TypeAttributes;

namespace dnlib.Tests.Importing {
	/// <summary>
	/// <see cref="Importer"/> creates references in one module to types and members of another module (or of
	/// System.Reflection), so they can be used in the first module's code.
	/// </summary>
	public class ImporterTests {
		static ModuleDefUser CreateModule(string assemblyName) {
			var module = new ModuleDefUser(assemblyName + ".dll");
			new AssemblyDefUser(assemblyName, new Version(1, 2, 3, 4)).Modules.Add(module);
			return module;
		}

		// A module with a class Ns.Source that has a static method and a static field
		static ModuleDefUser CreateSourceModule(out TypeDefUser type, out MethodDefUser method, out FieldDefUser field) {
			var module = CreateModule("Source");
			type = new TypeDefUser("Ns", "Source", module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(type);
			method = new MethodDefUser("Method", MethodSig.CreateStatic(module.CorLibTypes.Int32, module.CorLibTypes.String));
			type.Methods.Add(method);
			field = new FieldDefUser("Field", new FieldSig(module.CorLibTypes.Int64), FieldAttributes.Public | FieldAttributes.Static);
			type.Fields.Add(field);
			return module;
		}

		[Fact]
		public void TypeDefOfAnotherModuleBecomesATypeRefToItsAssembly() {
			CreateSourceModule(out var type, out _, out _);
			var target = CreateModule("Target");

			var imported = Assert.IsType<TypeRef>(new Importer(target).ImportOrNull(type), exactMatch: false);

			Assert.Equal("Ns.Source", imported.FullName);
			Assert.Same(target, imported.Module);
			var scope = Assert.IsType<AssemblyRef>(imported.ResolutionScope, exactMatch: false);
			Assert.Equal("Source", scope.Name);
			Assert.Equal(new Version(1, 2, 3, 4), scope.Version);
		}

		[Fact]
		public void NestedTypeDefBecomesATypeRefInATypeRef() {
			CreateSourceModule(out var type, out _, out _);
			var nested = new TypeDefUser("Nested");
			type.NestedTypes.Add(nested);

			var imported = Assert.IsType<TypeRef>(new Importer(CreateModule("Target")).ImportOrNull(nested), exactMatch: false);

			Assert.Equal("Nested", imported.Name);
			var declaringType = Assert.IsType<TypeRef>(imported.ResolutionScope, exactMatch: false);
			Assert.Equal("Ns.Source", declaringType.FullName);
			Assert.IsType<AssemblyRef>(declaringType.ResolutionScope, exactMatch: false);
		}

		// AUD-20: nested types are imported without recursion. The recursion limit (100) stopped at a deep declaring
		// type, and the outermost TypeRef had no resolution scope.
		const int DeepNesting = 150;

		static TypeDefUser CreateDeeplyNestedType(ModuleDef module) {
			TypeDefUser type = new TypeDefUser("Ns", "Outer", module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(type);
			for (int i = 0; i < DeepNesting; i++) {
				var nested = new TypeDefUser("", "Nested" + i, module.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.NestedPublic };
				type.NestedTypes.Add(nested);
				type = nested;
			}
			return type;
		}

		// Returns the outermost type of the TypeRef chain and checks the names on the way
		static TypeRef GetOutermostTypeRef(ITypeDefOrRef? imported) {
			var typeRef = Assert.IsType<TypeRef>(imported, exactMatch: false);
			for (int i = DeepNesting - 1; i >= 0; i--) {
				Assert.Equal("Nested" + i, typeRef.Name);
				typeRef = Assert.IsType<TypeRef>(typeRef.ResolutionScope, exactMatch: false);
			}
			Assert.Equal("Ns.Outer", typeRef.FullName);
			return typeRef;
		}

		[Fact]
		public void DeeplyNestedTypeDefIsImported() {
			CreateSourceModule(out var type, out _, out _);
			var nested = CreateDeeplyNestedType(type.Module!);

			var outer = GetOutermostTypeRef(new Importer(CreateModule("Target")).ImportOrNull(nested));

			Assert.Equal("Source", Assert.IsType<AssemblyRef>(outer.ResolutionScope, exactMatch: false).Name);
		}

		[Fact]
		public void DeeplyNestedTypeRefIsImported() {
			var source = CreateModule("Source");
			IResolutionScope scope = new AssemblyRefUser("Lib");
			var typeRef = new TypeRefUser(source, "Ns", "Outer", scope);
			for (int i = 0; i < DeepNesting; i++)
				typeRef = new TypeRefUser(source, "", "Nested" + i, typeRef);

			var outer = GetOutermostTypeRef(new Importer(CreateModule("Target")).ImportOrNull(typeRef));

			Assert.Equal("Lib", Assert.IsType<AssemblyRef>(outer.ResolutionScope, exactMatch: false).Name);
		}

		[Fact]
		public void DeeplyNestedReflectionTypeIsImported() {
			var module = CreateModule("DeepLib");
			module.Kind = ModuleKind.Dll;
			module.RuntimeVersion = dnlib.DotNet.MD.MDHeaderRuntimeVersion.MS_CLR_40;
			CreateDeeplyNestedType(module);
			var stream = new System.IO.MemoryStream();
			module.Write(stream);

			using var loaded = new LoadedAssembly(stream.ToArray());
			var type = loaded.Assembly.GetTypes().Single(a => a.Name == "Nested" + (DeepNesting - 1));

			var outer = GetOutermostTypeRef(new Importer(CreateModule("Target")).Import(type));

			Assert.Equal("DeepLib", Assert.IsType<AssemblyRef>(outer.ResolutionScope, exactMatch: false).Name);
		}

		// A TypeRef whose resolution scope is a cycle of TypeRefs (invalid metadata) can't be imported
		[Fact]
		public void TypeRefThatIsNestedInItselfIsNotImported() {
			var source = CreateModule("Source");
			var a = new TypeRefUser(source, "", "A");
			var b = new TypeRefUser(source, "", "B", a);
			a.ResolutionScope = b;

			Assert.Null(new Importer(CreateModule("Target")).ImportOrNull(a));
		}

		// AUD-20: an exception (here from a mapper) left the recursion counter incremented, so a reused Importer
		// returned null for everything after enough exceptions
		sealed class ThrowingMapper : ImportMapper {
			public override ITypeDefOrRef? Map(ITypeDefOrRef source) => source.Name == "Throws" ? throw new InvalidOperationException() : null;
		}

		[Fact]
		public void ExceptionDoesNotBreakTheImporter() {
			var source = CreateModule("Source");
			var throws = new TypeDefUser("Ns", "Throws", source.CorLibTypes.Object.TypeDefOrRef);
			source.Types.Add(throws);
			var sig = new SZArraySig(new SZArraySig(new ClassSig(throws)));
			var importer = new Importer(CreateModule("Target"), 0, new GenericParamContext(), new ThrowingMapper());

			for (int i = 0; i < 200; i++)
				Assert.Throws<InvalidOperationException>(() => importer.Import(sig));

			Assert.NotNull(importer.Import(new SZArraySig(source.CorLibTypes.Int32)));
		}

		[Fact]
		public void MethodDefBecomesAMemberRef() {
			CreateSourceModule(out _, out var method, out _);

			var imported = Assert.IsType<MemberRef>(new Importer(CreateModule("Target")).ImportOrNull(method), exactMatch: false);

			Assert.Equal("Method", imported.Name);
			Assert.True(imported.IsMethodRef);
			Assert.Equal("System.Int32 Ns.Source::Method(System.String)", imported.FullName);
			Assert.IsType<TypeRef>(imported.Class, exactMatch: false);
		}

		[Fact]
		public void FieldDefBecomesAMemberRef() {
			CreateSourceModule(out _, out _, out var field);

			var imported = Assert.IsType<MemberRef>(new Importer(CreateModule("Target")).ImportOrNull(field), exactMatch: false);

			Assert.True(imported.IsFieldRef);
			Assert.Equal("System.Int64 Ns.Source::Field", imported.FullName);
		}

		[Fact]
		public void DefsOfTheTargetModuleAreUsedIfTheOptionIsSet() {
			var module = CreateSourceModule(out var type, out var method, out var field);

			var importer = new Importer(module, ImporterOptions.TryToUseDefs);

			Assert.Same(type, importer.ImportOrNull(type));
			Assert.Same(method, importer.ImportOrNull(method));
			Assert.Same(field, importer.ImportOrNull(field));
		}

		// The source module with an assembly resolver that knows its assembly: the importer resolves a
		// reference to find the definition
		static ModuleDefUser CreateSourceModuleThatResolvesItself(out TypeDefUser type, out MethodDefUser method, out FieldDefUser field) {
			var module = CreateSourceModule(out type, out method, out field);
			var resolver = new AssemblyResolver();
			module.Context = new ModuleContext(resolver, new Resolver(resolver));
			resolver.AddToCache(module);
			return module;
		}

		// References in another module to the things in the target module: a reference to the class Ns.Source,
		// and references to its method and its field
		static void CreateReferencesToTheSourceModule(Version assemblyVersion, out TypeRefUser typeRef, out MemberRefUser methodRef, out MemberRefUser fieldRef) {
			var user = CreateModule("User");
			typeRef = new TypeRefUser(user, "Ns", "Source", new AssemblyRefUser("Source", assemblyVersion));
			methodRef = new MemberRefUser(user, "Method", MethodSig.CreateStatic(user.CorLibTypes.Int32, user.CorLibTypes.String), typeRef);
			fieldRef = new MemberRefUser(user, "Field", new FieldSig(user.CorLibTypes.Int64), typeRef);
		}

		// References to a type of the target module and to its members become the definitions
		[Fact]
		public void ReferencesToTheTargetModuleBecomeItsDefsIfTheOptionIsSet() {
			var module = CreateSourceModuleThatResolvesItself(out var type, out var method, out var field);
			CreateReferencesToTheSourceModule(new Version(1, 2, 3, 4), out var typeRef, out var methodRef, out var fieldRef);

			var importer = new Importer(module, ImporterOptions.TryToUseDefs);

			Assert.Same(type, importer.ImportOrNull(typeRef));
			Assert.Same(method, importer.ImportOrNull((IMethod)methodRef));
			Assert.Same(field, importer.ImportOrNull((IField)fieldRef));
			// Also in a signature
			var signature = Assert.IsType<ClassSig>(importer.ImportOrNull(new ClassSig(typeRef)));
			Assert.Same(type, signature.TypeDefOrRef);
		}

		// A call of a vararg method with extra arguments references the method with a MemberRef whose signature has the
		// types of the extra arguments after the sentinel. The definition doesn't have them, so it's not used.
		[Fact]
		public void VarargCallSiteReferenceDoesNotBecomeTheDef() {
			var module = CreateSourceModuleThatResolvesItself(out var type, out _, out _);
			var corLib = module.CorLibTypes;
			var varargMethod = new MethodDefUser("Vararg", new MethodSig(CallingConvention.VarArg, 0, corLib.Void, corLib.Int32));
			type.Methods.Add(varargMethod);
			var user = CreateModule("User");
			var typeRef = new TypeRefUser(user, "Ns", "Source", new AssemblyRefUser("Source", new Version(1, 2, 3, 4)));
			var callSiteSig = new MethodSig(CallingConvention.VarArg, 0, user.CorLibTypes.Void, user.CorLibTypes.Int32) {
				ParamsAfterSentinel = [user.CorLibTypes.String, user.CorLibTypes.Int64],
			};
			var importer = new Importer(module, ImporterOptions.TryToUseDefs);

			foreach (var parent in new IMemberRefParent[] { typeRef, type }) {
				var imported = Assert.IsType<MemberRef>(importer.ImportOrNull((IMethod)new MemberRefUser(user, "Vararg", callSiteSig, parent)), exactMatch: false);
				Assert.Equal(new[] { "System.String", "System.Int64" }, imported.MethodSig!.ParamsAfterSentinel!.Select(a => a.FullName));
			}
			// A call without extra arguments can use the definition
			Assert.Same(varargMethod, importer.ImportOrNull((IMethod)new MemberRefUser(user, "Vararg", new MethodSig(CallingConvention.VarArg, 0, user.CorLibTypes.Void, user.CorLibTypes.Int32), typeRef)));
		}

		// The compilers reference a vararg method of the same module through its MethodDef. In another module, it's the
		// method's type (or the module, if it's a global method). It wasn't imported.
		[Fact]
		public void VarargCallSiteReferenceToAMethodDefOfAnotherModuleIsImported() {
			var source = CreateSourceModule(out var type, out _, out _);
			var corLib = source.CorLibTypes;
			var varargMethod = new MethodDefUser("Vararg", new MethodSig(CallingConvention.VarArg, 0, corLib.Void, corLib.Int32));
			type.Methods.Add(varargMethod);
			var globalMethod = new MethodDefUser("Global", new MethodSig(CallingConvention.VarArg, 0, corLib.Void, corLib.Int32));
			source.GlobalType!.Methods.Add(globalMethod);
			var callSiteSig = new MethodSig(CallingConvention.VarArg, 0, corLib.Void, corLib.Int32) { ParamsAfterSentinel = [corLib.String] };
			var importer = new Importer(CreateModule("Target"));

			var callSite = new MemberRefUser(source, "Vararg", callSiteSig, varargMethod);
			var imported = importer.Import(callSite);
			Assert.Equal("Ns.Source", Assert.IsType<TypeRef>(imported.Class, exactMatch: false).FullName);
			Assert.Equal("Source", imported.DeclaringType!.DefinitionAssembly!.Name);
			Assert.Equal("System.String", Assert.Single(imported.MethodSig!.ParamsAfterSentinel!).FullName);
			Assert.True(new SigComparer(SigComparerOptions.CompareDeclaringTypes).Equals(callSite, imported));

			var global = importer.Import(new MemberRefUser(source, "Global", callSiteSig, globalMethod));
			Assert.Equal("Source.dll", Assert.IsType<ModuleRef>(global.Class, exactMatch: false).Name);
		}

		// The overload that takes a MemberRef returns a MemberRef, so it can't return the definition
		[Fact]
		public void MemberRefOverloadReturnsAMemberRefOfTheTypeDef() {
			var module = CreateSourceModuleThatResolvesItself(out var type, out _, out _);
			CreateReferencesToTheSourceModule(new Version(1, 2, 3, 4), out _, out var methodRef, out var fieldRef);

			var importer = new Importer(module, ImporterOptions.TryToUseDefs);

			Assert.Same(type, importer.ImportOrNull(methodRef)!.Class);
			Assert.Same(type, importer.ImportOrNull(fieldRef)!.Class);
		}

		[Fact]
		public void ReferencesToTheTargetModuleStayReferencesWithoutTheOption() {
			var module = CreateSourceModuleThatResolvesItself(out _, out _, out _);
			CreateReferencesToTheSourceModule(new Version(1, 2, 3, 4), out var typeRef, out var methodRef, out var fieldRef);

			var importer = new Importer(module);

			var imported = Assert.IsType<TypeRef>(importer.ImportOrNull(typeRef), exactMatch: false);
			// The reference is to the module itself
			Assert.Same(module, imported.ResolutionScope);
			Assert.IsType<TypeRef>(Assert.IsType<MemberRef>(importer.ImportOrNull((IMethod)methodRef), exactMatch: false).Class, exactMatch: false);
			Assert.IsType<TypeRef>(Assert.IsType<MemberRef>(importer.ImportOrNull((IField)fieldRef), exactMatch: false).Class, exactMatch: false);
		}

		// Each option is for one kind of definition. Q11 of the test notes: a MemberRef wasn't replaced at
		// all, and the reflection imports only replaced a member if TryToUseTypeDefs was set too.
		[Theory]
		[InlineData(ImporterOptions.TryToUseTypeDefs, true, false, false)]
		[InlineData(ImporterOptions.TryToUseMethodDefs, false, true, false)]
		[InlineData(ImporterOptions.TryToUseFieldDefs, false, false, true)]
		public void OnlyTheKindOfDefOfTheOptionIsUsed(ImporterOptions options, bool typeDef, bool methodDef, bool fieldDef) {
			var module = CreateSourceModuleThatResolvesItself(out _, out _, out _);
			CreateReferencesToTheSourceModule(new Version(1, 2, 3, 4), out var typeRef, out var methodRef, out var fieldRef);

			var importer = new Importer(module, options);

			Assert.Equal(typeDef, importer.ImportOrNull(typeRef) is TypeDef);
			Assert.Equal(methodDef, importer.ImportOrNull((IMethod)methodRef) is MethodDef);
			Assert.Equal(fieldDef, importer.ImportOrNull((IField)fieldRef) is FieldDef);
		}

		[Fact]
		public void ReferenceToAMemberThatTheTypeDoesNotHaveStaysAReference() {
			var module = CreateSourceModuleThatResolvesItself(out var type, out _, out _);
			CreateReferencesToTheSourceModule(new Version(1, 2, 3, 4), out var typeRef, out _, out _);
			var otherSignature = new MemberRefUser(typeRef.Module, "Method", MethodSig.CreateStatic(module.CorLibTypes.Void), typeRef);
			var otherName = new MemberRefUser(typeRef.Module, "OtherField", new FieldSig(module.CorLibTypes.Int64), typeRef);

			var importer = new Importer(module, ImporterOptions.TryToUseDefs);

			var importedMethod = Assert.IsType<MemberRef>(importer.ImportOrNull((IMethod)otherSignature), exactMatch: false);
			Assert.Same(type, importedMethod.Class);
			Assert.IsType<MemberRef>(importer.ImportOrNull((IField)otherName), exactMatch: false);
		}

		// A reference through a derived type to a method of its base type isn't replaced by the method of
		// the base type: it would be a reference with another class
		[Fact]
		public void ReferenceToAnInheritedMethodStaysAReference() {
			var module = CreateSourceModuleThatResolvesItself(out var type, out _, out _);
			var derived = new TypeDefUser("Ns", "Derived", type);
			module.Types.Add(derived);
			CreateReferencesToTheSourceModule(new Version(1, 2, 3, 4), out var typeRef, out var methodRef, out _);
			var derivedRef = new TypeRefUser(typeRef.Module, "Ns", "Derived", typeRef.ResolutionScope);
			var throughDerived = new MemberRefUser(typeRef.Module, "Method", methodRef.MethodSig, derivedRef);

			var imported = new Importer(module, ImporterOptions.TryToUseDefs).ImportOrNull((IMethod)throughDerived);

			Assert.Same(derived, Assert.IsType<MemberRef>(imported, exactMatch: false).Class);
		}

		// A member of an instantiated generic type must stay a MemberRef: a definition has no generic arguments
		[Fact]
		public void ReferenceToAMemberOfAGenericInstanceStaysAReference() {
			var module = CreateSourceModuleThatResolvesItself(out var type, out _, out _);
			type.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			type.Name = "Source`1";
			var user = CreateModule("User");
			var typeRef = new TypeRefUser(user, "Ns", "Source`1", new AssemblyRefUser("Source", new Version(1, 2, 3, 4)));
			var instance = new TypeSpecUser(new GenericInstSig(new ClassSig(typeRef), user.CorLibTypes.Int32));
			var methodRef = new MemberRefUser(user, "Method", MethodSig.CreateStatic(user.CorLibTypes.Int32, user.CorLibTypes.String), instance);

			var imported = Assert.IsType<MemberRef>(new Importer(module, ImporterOptions.TryToUseDefs).ImportOrNull((IMethod)methodRef), exactMatch: false);

			var importedInstance = Assert.IsType<GenericInstSig>(Assert.IsType<TypeSpec>(imported.Class, exactMatch: false).TypeSig);
			Assert.Same(type, importedInstance.GenericType.TypeDefOrRef);
		}

		// An instantiated generic method: the MethodSpec is of the MethodDef
		[Fact]
		public void MethodSpecOfAReferenceToTheTargetModuleIsAMethodSpecOfTheDef() {
			var module = CreateSourceModuleThatResolvesItself(out var type, out _, out _);
			var genericMethod = new MethodDefUser("Generic", MethodSig.CreateStaticGeneric(1, module.CorLibTypes.Void, new GenericMVar(0)));
			genericMethod.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			type.Methods.Add(genericMethod);
			CreateReferencesToTheSourceModule(new Version(1, 2, 3, 4), out var typeRef, out _, out _);
			var user = typeRef.Module!;
			var reference = new MemberRefUser(user, "Generic", MethodSig.CreateStaticGeneric(1, user.CorLibTypes.Void, new GenericMVar(0)), typeRef);
			var methodSpec = new MethodSpecUser(reference, new GenericInstMethodSig(user.CorLibTypes.Int32));

			var imported = Assert.IsType<MethodSpec>(new Importer(module, ImporterOptions.TryToUseDefs).ImportOrNull((IMethod)methodSpec), exactMatch: false);

			Assert.Same(genericMethod, imported.Method);
			Assert.Equal("System.Int32", Assert.Single(imported.GenericInstMethodSig.GenericArguments).FullName);
		}

		// A global method is referenced through a ModuleRef with the name of its module
		[Fact]
		public void ReferenceToAGlobalMethodOfTheTargetModuleBecomesItsDef() {
			var module = CreateSourceModuleThatResolvesItself(out _, out _, out _);
			var globalMethod = new MethodDefUser("Global", MethodSig.CreateStatic(module.CorLibTypes.Void), dnlib.DotNet.MethodAttributes.Public | dnlib.DotNet.MethodAttributes.Static);
			module.GlobalType!.Methods.Add(globalMethod);
			// Another module of the same assembly
			var otherModule = new ModuleDefUser("Other.netmodule");
			module.Assembly!.Modules.Add(otherModule);
			var reference = new MemberRefUser(otherModule, "Global", MethodSig.CreateStatic(otherModule.CorLibTypes.Void), new ModuleRefUser(otherModule, "Source.dll"));
			var toAnotherModule = new MemberRefUser(otherModule, "Global", MethodSig.CreateStatic(otherModule.CorLibTypes.Void), new ModuleRefUser(otherModule, "Third.netmodule"));

			var importer = new Importer(module, ImporterOptions.TryToUseDefs);

			Assert.Same(globalMethod, importer.ImportOrNull((IMethod)reference));
			var imported = Assert.IsType<MemberRef>(importer.ImportOrNull((IMethod)toAnotherModule), exactMatch: false);
			Assert.Equal("Third.netmodule", Assert.IsType<ModuleRef>(imported.Class, exactMatch: false).Name);
		}

		// Fixed in this commit: the name of the ModuleRef was compared case sensitively with the target module's
		// name, so the global method stayed a MemberRef. The runtime and SigComparer compare module names case
		// insensitively. The assembly of the ModuleRef is also compared like the rest of the importer does it: an
		// assembly with the name of the target's assembly (case insensitive) is the target's assembly.
		[Theory]
		[InlineData("Source.dll", "Source", "1.2.3.4")]
		[InlineData("SOURCE.DLL", "Source", "1.2.3.4")]
		[InlineData("Source.dll", "SOURCE", "1.2.3.4")]
		[InlineData("Source.dll", "Source", "9.9.9.9")]
		public void ReferenceToAGlobalMethodThroughAModuleRefWithAnotherCaseBecomesItsDef(string moduleRefName, string assemblyName, string assemblyVersion) {
			var module = CreateSourceModuleThatResolvesItself(out _, out _, out _);
			var globalMethod = new MethodDefUser("Global", MethodSig.CreateStatic(module.CorLibTypes.Void), dnlib.DotNet.MethodAttributes.Public | dnlib.DotNet.MethodAttributes.Static);
			module.GlobalType!.Methods.Add(globalMethod);
			// Another module of an assembly with the name of the target's assembly (another instance)
			var otherModule = new ModuleDefUser("Other.netmodule");
			new AssemblyDefUser(assemblyName, new Version(assemblyVersion)).Modules.Add(otherModule);
			var reference = new MemberRefUser(otherModule, "Global", MethodSig.CreateStatic(otherModule.CorLibTypes.Void), new ModuleRefUser(otherModule, moduleRefName));

			Assert.Same(globalMethod, new Importer(module, ImporterOptions.TryToUseDefs).ImportOrNull((IMethod)reference));
		}

		// The target module can't reference another version of its own assembly: an assembly with its name is
		// the assembly itself
		[Fact]
		public void ReferenceToAnotherVersionOfTheTargetAssemblyIsAReferenceToTheTargetAssembly() {
			var module = CreateSourceModuleThatResolvesItself(out var type, out _, out _);
			CreateReferencesToTheSourceModule(new Version(9, 9, 9, 9), out var typeRef, out _, out _);

			Assert.Same(type, new Importer(module, ImporterOptions.TryToUseDefs).ImportOrNull(typeRef));
		}

		// The resolver is needed: the definition is found by resolving the reference
		[Fact]
		public void ReferenceStaysAReferenceIfItCanNotBeResolved() {
			var module = CreateSourceModule(out _, out _, out _);
			CreateReferencesToTheSourceModule(new Version(1, 2, 3, 4), out var typeRef, out _, out _);

			Assert.IsType<TypeRef>(new Importer(module, ImporterOptions.TryToUseDefs).ImportOrNull(typeRef), exactMatch: false);
		}

		[Fact]
		public void ReferenceToANestedTypeOfTheTargetModuleBecomesItsDef() {
			var module = CreateSourceModuleThatResolvesItself(out var type, out _, out _);
			var nested = new TypeDefUser("", "Nested", module.CorLibTypes.Object.TypeDefOrRef) { Attributes = dnlib.DotNet.TypeAttributes.NestedPublic };
			type.NestedTypes.Add(nested);
			CreateReferencesToTheSourceModule(new Version(1, 2, 3, 4), out var typeRef, out _, out _);
			var nestedRef = new TypeRefUser(typeRef.Module, "", "Nested", typeRef);

			Assert.Same(nested, new Importer(module, ImporterOptions.TryToUseDefs).ImportOrNull(nestedRef));
		}

		// The types of the core library are the target module's own instances of them
		[Fact]
		public void CoreLibraryTypeSigBecomesTheOneOfTheTargetModule() {
			var source = CreateModule("Source");
			var target = CreateModule("Target");
			var importer = new Importer(target);
			ICorLibTypes from = source.CorLibTypes, to = target.CorLibTypes;
			var types = new CorLibTypeSig[][] {
				[from.Void, to.Void], [from.Boolean, to.Boolean], [from.Char, to.Char],
				[from.SByte, to.SByte], [from.Byte, to.Byte], [from.Int16, to.Int16],
				[from.UInt16, to.UInt16], [from.Int32, to.Int32], [from.UInt32, to.UInt32],
				[from.Int64, to.Int64], [from.UInt64, to.UInt64], [from.Single, to.Single],
				[from.Double, to.Double], [from.String, to.String], [from.TypedReference, to.TypedReference],
				[from.IntPtr, to.IntPtr], [from.UIntPtr, to.UIntPtr], [from.Object, to.Object],
			};

			foreach (var type in types) {
				Assert.NotSame(type[0], type[1]);
				Assert.Same(type[1], importer.ImportOrNull((TypeSig)type[0]));
				// Also inside another type
				var array = Assert.IsType<SZArraySig>(importer.ImportOrNull(new SZArraySig(type[0])));
				Assert.Same(type[1], array.Next);
			}
		}

		// The class of a reference to a global method of the target module itself is its global type: .NET and Mono can't load
		// a ModuleRef to the module itself, only .NET Framework can
		[Fact]
		public void ReferenceToAGlobalMethodOfTheTargetModuleIsInItsGlobalType() {
			var module = CreateModule("Global");
			var types = module.CorLibTypes;
			var globalMethod = new MethodDefUser("GlobalMethod", MethodSig.CreateStatic(types.Int32), MethodImplAttributes.IL, dnlib.DotNet.MethodAttributes.Public | dnlib.DotNet.MethodAttributes.Static) { Body = new CilBody() };
			globalMethod.Body.Instructions.Add(OpCodes.Ldc_I4_7.ToInstruction());
			globalMethod.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
			module.GlobalType!.Methods.Add(globalMethod);
			var type = new TypeDefUser("Ns", "Caller", types.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public };
			module.Types.Add(type);
			var importer = new Importer(module);
			var references = new[] {
				importer.Import((IMethod)globalMethod),
				importer.Import(new MemberRefUser(module, "GlobalMethod", globalMethod.MethodSig, module.GlobalType)),
				importer.Import(new MemberRefUser(module, "GlobalMethod", globalMethod.MethodSig, new ModuleRefUser(module, "Global.dll"))),
			};
			for (int i = 0; i < references.Length; i++) {
				Assert.Same(module.GlobalType, Assert.IsType<MemberRef>(references[i], exactMatch: false).Class);
				var caller = new MethodDefUser("Call" + i, MethodSig.CreateStatic(types.Int32), MethodImplAttributes.IL, dnlib.DotNet.MethodAttributes.Public | dnlib.DotNet.MethodAttributes.Static) { Body = new CilBody() };
				caller.Body.Instructions.Add(OpCodes.Call.ToInstruction(references[i]));
				caller.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
				type.Methods.Add(caller);
			}

			var stream = new MemoryStream();
			module.Write(stream);
			using var loaded = new LoadedAssembly(stream.ToArray());
			for (int i = 0; i < references.Length; i++)
				Assert.Equal(7, loaded.Assembly.GetType("Ns.Caller")!.GetMethod("Call" + i)!.Invoke(null, null));

			// A module of another assembly can have the same name
			var other = new ModuleDefUser("Global.dll");
			new AssemblyDefUser("Other").Modules.Add(other);
			Assert.IsType<ModuleRef>(Assert.IsType<MemberRef>(new Importer(other).Import((IMethod)globalMethod), exactMatch: false).Class, exactMatch: false);
		}

		// A MemberRef is in a type, but it can also be in a ModuleRef (a global method or field of another module
		// of the assembly) or in a MethodDef (a call of a method with a variable number of arguments, in the
		// method's own module)
		[Fact]
		public void MemberRefKeepsTheKindOfItsParent() {
			var source = CreateSourceModule(out _, out _, out _);
			var target = CreateModule("Target");
			var targetType = new TypeDefUser("Ns", "Target", target.CorLibTypes.Object.TypeDefOrRef);
			target.Types.Add(targetType);
			var targetMethod = new MethodDefUser("Method", MethodSig.CreateStatic(target.CorLibTypes.Void), dnlib.DotNet.MethodAttributes.Static);
			targetType.Methods.Add(targetMethod);
			var signature = MethodSig.CreateStatic(source.CorLibTypes.Void);
			var importer = new Importer(target);

			var inModuleRef = importer.ImportOrNull(new MemberRefUser(source, "Global", signature, new ModuleRefUser(source, "Other.netmodule")));
			var moduleRef = Assert.IsType<ModuleRef>(inModuleRef!.Class, exactMatch: false);
			Assert.Equal("Other.netmodule", moduleRef.Name);
			Assert.Same(target, moduleRef.Module);

			// A global method of the source module, through the module's global type
			var inGlobalType = importer.ImportOrNull(new MemberRefUser(source, "Global", signature, source.GlobalType));
			Assert.Equal("Source.dll", Assert.IsType<ModuleRef>(inGlobalType!.Class, exactMatch: false).Name);

			var inMethodOfTheTarget = importer.ImportOrNull(new MemberRefUser(target, "Method", signature, targetMethod));
			Assert.Same(targetMethod, inMethodOfTheTarget!.Class);

			// There must be a parent
			Assert.Null(importer.ImportOrNull(new MemberRefUser(source, "Method", signature)));
			Assert.Null(importer.ImportOrNull(new MemberRefUser(source, "Method", signature, new MethodDefUser("Loose", signature))));
		}

		[Fact]
		public void NullIsImportedAsNull() {
			var importer = new Importer(CreateModule("Target"));

			Assert.Null(importer.ImportOrNull((TypeDef?)null));
			Assert.Null(importer.ImportOrNull((TypeRef?)null));
			Assert.Null(importer.ImportOrNull((TypeSpec?)null));
			Assert.Null(importer.ImportOrNull((MethodDef?)null));
			Assert.Null(importer.ImportOrNull((FieldDef?)null));
			Assert.Null(importer.ImportOrNull((MemberRef?)null));
			Assert.Null(importer.ImportOrNull((MethodSpec?)null));
			Assert.Null(importer.ImportOrNull((TypeSig?)null));
			Assert.Null(importer.ImportOrNull((Type?)null));
			Assert.Null(importer.ImportOrNull((MethodBase?)null));
			Assert.Null(importer.ImportOrNull((FieldInfo?)null));
			Assert.Null(importer.ImportOrNull((CallingConventionSig?)null));
			Assert.Null(importer.ImportOrNull((FieldSig?)null));
			Assert.Null(importer.ImportOrNull((MethodSig?)null));
			Assert.Null(importer.ImportOrNull((PropertySig?)null));
			Assert.Null(importer.ImportOrNull((LocalSig?)null));
			Assert.Null(importer.ImportOrNull((GenericInstMethodSig?)null));
			Assert.Null(importer.ImportOrNull((IField?)null));
			Assert.Null(importer.ImportOrNull((IMethod?)null));
			Assert.Null(importer.Import((Type?)null, null, null));
			Assert.Null(importer.ImportAsTypeSig((Type?)null, null, null));
		}

		// Fixed in 0c607eef: the scope was created from the module the TypeRef is in, not from its own scope
		[Fact]
		public void ImportedTypeRefKeepsItsAssembly() {
			var source = CreateModule("Source");
			var typeRef = new TypeRefUser(source, "Ns", "Type", new AssemblyRefUser("Other", new Version(5, 6, 7, 8)));

			var imported = Assert.IsType<TypeRef>(new Importer(CreateModule("Target")).ImportOrNull(typeRef), exactMatch: false);

			var scope = Assert.IsType<AssemblyRef>(imported.ResolutionScope, exactMatch: false);
			Assert.Equal("Other", scope.Name);
			Assert.Equal(new Version(5, 6, 7, 8), scope.Version);
		}

		// A ModuleRef scope means the type is in another module of the same assembly (a multi-module assembly)
		[Fact]
		public void TypeRefToAnotherModuleOfTheAssemblyKeepsItsModuleRefInTheSameAssembly() {
			var source = CreateModule("Source");
			var typeRef = new TypeRefUser(source, "Ns", "Type", new ModuleRefUser(source, "other.netmodule"));
			// A second module of the same assembly
			var target = new ModuleDefUser("target.netmodule");
			source.Assembly!.Modules.Add(target);

			var imported = Assert.IsType<TypeRef>(new Importer(target).ImportOrNull(typeRef), exactMatch: false);

			var scope = Assert.IsType<ModuleRef>(imported.ResolutionScope, exactMatch: false);
			Assert.Equal("other.netmodule", scope.Name);
		}

		[Fact]
		public void TypeRefToAnotherModuleOfTheAssemblyBecomesAReferenceToTheAssemblyInAnotherAssembly() {
			var source = CreateModule("Source");
			var typeRef = new TypeRefUser(source, "Ns", "Type", new ModuleRefUser(source, "other.netmodule"));

			var imported = Assert.IsType<TypeRef>(new Importer(CreateModule("Target")).ImportOrNull(typeRef), exactMatch: false);

			var scope = Assert.IsType<AssemblyRef>(imported.ResolutionScope, exactMatch: false);
			Assert.Equal("Source", scope.Name);
		}

		// Fixed in 5cfc6641: the parameters after the sentinel ("...") of a call to a vararg method were dropped
		[Fact]
		public void ImportedMethodSigKeepsTheParametersAfterTheSentinel() {
			var source = CreateModule("Source");
			var signature = MethodSig.CreateStatic(source.CorLibTypes.Void, source.CorLibTypes.Int32);
			signature.CallingConvention |= CallingConvention.VarArg;
			signature.ParamsAfterSentinel = [source.CorLibTypes.String, source.CorLibTypes.Double];

			var imported = new Importer(CreateModule("Target")).ImportOrNull(signature);

			Assert.NotNull(imported);
			Assert.Equal("System.Int32", Assert.Single(imported.Params)?.FullName);
			Assert.NotNull(imported.ParamsAfterSentinel);
			Assert.Equal(new[] { "System.String", "System.Double" }, imported.ParamsAfterSentinel.Select(a => a?.FullName).ToArray());
		}

		// Fixed in acc2a910: a TypeSpec with a null signature was returned
		[Fact]
		public void TypeSpecWhoseSignatureCanNotBeImportedIsNotImported() {
			var importer = new Importer(CreateModule("Target"));
			var typeSpec = new TypeSpecUser();

			Assert.Null(importer.ImportOrNull(typeSpec));
			Assert.Throws<ImportException>(() => importer.Import(typeSpec));
		}

		public static class GenericMethods {
			public static T Create<T>() => default!;
		}

		public class GenericOwner<TOwner> { }

		// Fixed in 79efe381: the generic arguments were dropped and the generic method itself was returned
		[Fact]
		public void MethodInstantiatedWithAGenericParameterIsAMethodSpec() {
			var ownerParameter = typeof(GenericOwner<>).GetGenericArguments()[0];
			var method = typeof(GenericMethods).GetMethod(nameof(GenericMethods.Create))!.MakeGenericMethod(ownerParameter);

			var imported = Assert.IsType<MethodSpec>(new Importer(CreateModule("Target")).ImportOrNull(method), exactMatch: false);

			var argument = Assert.Single(imported.GenericInstMethodSig.GenericArguments);
			Assert.IsType<GenericVar>(argument);
			Assert.Equal("Create", imported.Method?.Name);
		}

		[Fact]
		public void GenericMethodDefinitionIsNotAMethodSpec() {
			var method = typeof(GenericMethods).GetMethod(nameof(GenericMethods.Create));

			var imported = new Importer(CreateModule("Target")).ImportOrNull(method);

			Assert.IsType<MemberRef>(imported, exactMatch: false);
		}

		// A mapper that doesn't replace anything: the base class's methods return null, so everything is imported
		sealed class MapperThatMapsNothing : ImportMapper {
		}

		[Fact]
		public void AMapperThatReturnsNullChangesNothing() {
			var source = CreateSourceModule(out var type, out var method, out var field);
			var target = CreateModule("Target");
			var importer = new Importer(target, 0, new GenericParamContext(), new MapperThatMapsNothing());
			var memberRef = new MemberRefUser(source, "Method", method.MethodSig, new TypeRefUser(source, "Ns", "Source", source));

			Assert.Equal("Ns.Source", importer.Import(type).FullName);
			Assert.Equal(method.FullName, importer.Import(method).FullName);
			Assert.Equal(field.FullName, importer.Import(field).FullName);
			Assert.Equal(memberRef.FullName, importer.Import(memberRef).FullName);
			Assert.Equal("System.Uri", importer.Import(typeof(Uri)).FullName);
			Assert.Equal("System.Uri", importer.Import((ITypeDefOrRef)new TypeRefUser(source, "System", "Uri", source.CorLibTypes.AssemblyRef)).FullName);
		}

		// The other ways to import a System.Type
		[Fact]
		public void TheOverloadsThatImportASystemType() {
			var target = CreateModule("Target");
			var importer = new Importer(target, new GenericParamContext());

			Assert.Equal("System.Uri", importer.ImportOrNull(typeof(Uri))!.FullName);
			Assert.Null(importer.ImportOrNull((Type?)null));
			var withModifier = importer.ImportOrNull(typeof(int), new[] { typeof(System.Runtime.CompilerServices.IsVolatile) }, null)!;
			Assert.Equal("System.Int32 modreq(System.Runtime.CompilerServices.IsVolatile)", withModifier.FullName);
			Assert.Null(importer.ImportAsTypeSigOrNull((Type?)null));
		}

		// The types of the runtime's own signatures and a sentinel are copied
		[Fact]
		public void TheRuntimesOwnSignatureTypesAreImported() {
			var source = CreateModule("Source");
			var importer = new Importer(CreateModule("Target"));

			var valueArray = Assert.IsType<ValueArraySig>(importer.Import(new ValueArraySig(source.CorLibTypes.Int32, 4)));
			Assert.Equal(4U, valueArray.Size);
			var moduleSig = Assert.IsType<ModuleSig>(importer.Import(new ModuleSig(3, source.CorLibTypes.Int32)));
			Assert.Equal(3U, moduleSig.Index);
			Assert.IsType<SentinelSig>(importer.Import(new SentinelSig()));
		}

		// An IType can be any kind of type
		[Fact]
		public void AnITypeOfEveryKindIsImported() {
			CreateSourceModule(out var type, out _, out _);
			var importer = new Importer(CreateModule("Target"));

			Assert.Equal("Ns.Source", importer.ImportOrNull((IType)type)!.FullName);
			Assert.Equal("Ns.Source[]", importer.ImportOrNull((IType)new SZArraySig(new ClassSig(type)))!.FullName);
			Assert.Null(importer.ImportOrNull((IType?)null));
		}

		// A TypeRef whose scope is the module that has it is a reference to that module's assembly
		[Fact]
		public void ATypeRefToItsOwnModuleIsAReferenceToTheModulesAssembly() {
			var source = CreateModule("Source");
			var typeRef = new TypeRefUser(source, "Ns", "InSource", source);

			var imported = Assert.IsType<TypeRef>(new Importer(CreateModule("Target")).Import(typeRef), exactMatch: false);

			Assert.Equal("Source", Assert.IsType<AssemblyRef>(imported.ResolutionScope, exactMatch: false).Name);
		}

		// A field or a method that isn't in a type has no parent. A global method (in <Module>) of another module
		// is in a ModuleRef with the name of its module.
		[Fact]
		public void ParentOfAnImportedFieldOrMethodIsItsTypeOrItsModule() {
			var source = CreateModule("Source");
			var looseField = new FieldDefUser("Loose", new FieldSig(source.CorLibTypes.Int32), FieldAttributes.Public | FieldAttributes.Static);
			var looseMethod = new MethodDefUser("Loose", MethodSig.CreateStatic(source.CorLibTypes.Void));
			var globalMethod = new MethodDefUser("Global", MethodSig.CreateStatic(source.CorLibTypes.Void), dnlib.DotNet.MethodAttributes.Public | dnlib.DotNet.MethodAttributes.Static);
			source.GlobalType!.Methods.Add(globalMethod);
			var importer = new Importer(CreateModule("Target"));

			var field = Assert.IsType<MemberRef>(importer.Import(looseField), exactMatch: false);
			Assert.Equal("Loose", field.Name);
			// No class: it's the invalid type reference
			Assert.True(field.Class.IsInvalid());
			Assert.True(Assert.IsType<MemberRef>(importer.Import(looseMethod), exactMatch: false).Class.IsInvalid());
			var global = Assert.IsType<MemberRef>(importer.Import(globalMethod), exactMatch: false);
			Assert.Equal("Source.dll", Assert.IsType<ModuleRef>(global.Class, exactMatch: false).Name);
		}

		// A type that isn't in a module isn't in an assembly: its reference has no scope
		[Fact]
		public void TypeDefThatIsNotInAModuleBecomesATypeRefWithoutAScope() {
			var imported = Assert.IsType<TypeRef>(new Importer(CreateModule("Target")).Import(new TypeDefUser("Ns", "Loose")), exactMatch: false);

			Assert.Equal("Ns.Loose", imported.FullName);
			Assert.Null(imported.ResolutionScope);
		}

		// A netmodule that isn't opened with its manifest module has no assembly: its types are referenced through its name, like
		// its global methods. They had no scope, and the CLR doesn't find a nested type if its enclosing type has no scope.
		[Fact]
		public void TypeOfANetmoduleWithoutAnAssemblyIsReferencedThroughItsModule() {
			var source = new ModuleDefUser("Source.netmodule");
			var type = new TypeDefUser("Ns", "Outer", source.CorLibTypes.Object.TypeDefOrRef);
			var nested = new TypeDefUser("Nested");
			type.NestedTypes.Add(nested);
			source.Types.Add(type);

			foreach (var target in new[] { CreateModule("Target"), new ModuleDefUser("Target.netmodule") }) {
				foreach (var toImport in new ITypeDefOrRef[] { nested, new TypeRefUser(source, "", "Nested", new TypeRefUser(source, "Ns", "Outer", source)) }) {
					var imported = Assert.IsType<TypeRef>(new Importer(target).Import(toImport), exactMatch: false);
					Assert.Equal("Ns.Outer/Nested", imported.FullName);
					Assert.Equal("Source.netmodule", Assert.IsType<ModuleRef>(imported.DeclaringType!.ResolutionScope, exactMatch: false).Name);
				}
			}
			// The module itself
			var self = Assert.IsType<TypeRef>(new Importer(source).Import(type), exactMatch: false);
			Assert.Same(source, self.ResolutionScope);
		}

		// With TryToUseExistingAssemblyRefs, a reference to the type's assembly that the target module already has
		// (in its AssemblyRef table) is the scope of the imported type, also if it's another version
		[Fact]
		public void ExistingAssemblyRefIsTheScopeOfAnImportedTypeDefWithTheOption() {
			using var target = ModuleDefMD.Load(CSharpCompiler.Compile("public class C { }").Image);
			var existing = target.GetAssemblyRefs().First();
			var source = new ModuleDefUser(existing.Name + ".dll");
			new AssemblyDefUser(existing.Name, new Version(1, 2, 3, 4)).Modules.Add(source);
			var type = new TypeDefUser("Ns", "InSource", source.CorLibTypes.Object.TypeDefOrRef);
			source.Types.Add(type);

			var imported = Assert.IsType<TypeRef>(new Importer(target, ImporterOptions.TryToUseExistingAssemblyRefs).Import(type), exactMatch: false);
			Assert.Same(existing, imported.ResolutionScope);
			var withoutTheOption = Assert.IsType<TypeRef>(new Importer(target).Import(type), exactMatch: false);
			Assert.NotSame(existing, withoutTheOption.ResolutionScope);
			Assert.Equal(new Version(1, 2, 3, 4), ((AssemblyRef)withoutTheOption.ResolutionScope!).Version);
		}

		// A TypeRef without a scope is a type of its own assembly, in any of its modules (like the CLR): imported into
		// another assembly, the reference is to that assembly. Imported into a module of the same assembly, it stays
		// without a scope, which means the same thing there. It used to be a reference to the TypeRef's module, but
		// the type could be in another module.
		[Fact]
		public void TypeRefWithoutAScopeBecomesAReferenceToTheAssemblyOfItsModule() {
			var source = CreateModule("Source");
			var typeRef = new TypeRefUser(source, "Ns", "NoScope", null);

			var imported = Assert.IsType<TypeRef>(new Importer(CreateModule("Target")).Import(typeRef), exactMatch: false);

			Assert.Equal("Source", Assert.IsType<AssemblyRef>(imported.ResolutionScope, exactMatch: false).Name);
			var sameAssembly = new ModuleDefUser("Second.netmodule");
			source.Assembly!.Modules.Add(sameAssembly);
			Assert.Null(Assert.IsType<TypeRef>(new Importer(sameAssembly).Import(typeRef), exactMatch: false).ResolutionScope);
			Assert.Null(Assert.IsType<TypeRef>(new Importer(source).Import(typeRef), exactMatch: false).ResolutionScope);
			// A TypeRef that isn't in a module stays without a scope
			Assert.Null(Assert.IsType<TypeRef>(new Importer(sameAssembly).Import(new TypeRefUser(null, "Ns", "NoScope", null)), exactMatch: false).ResolutionScope);
		}

		// A TypeRef without a scope to a type of the target module becomes the TypeDef with TryToUseTypeDefs, like a
		// TypeRef whose scope is the module, also though the imported TypeRef has no scope
		[Fact]
		public void TypeRefWithoutAScopeToATypeOfTheTargetModuleBecomesItsTypeDef() {
			var target = CreateModule("Target");
			var type = new TypeDefUser("Ns", "InTarget", target.CorLibTypes.Object.TypeDefOrRef);
			target.Types.Add(type);
			target.Context = ModuleDef.CreateModuleContext();

			var method = new MethodDefUser("M", MethodSig.CreateStatic(target.CorLibTypes.Void), dnlib.DotNet.MethodAttributes.Public | dnlib.DotNet.MethodAttributes.Static);
			type.Methods.Add(method);
			var importer = new Importer(target, ImporterOptions.TryToUseDefs);

			Assert.Same(type, importer.Import(new TypeRefUser(target, "Ns", "InTarget", null)));
			// Also the class of a member ref
			var memberRef = new MemberRefUser(target, "M", MethodSig.CreateStatic(target.CorLibTypes.Void), new TypeRefUser(target, "Ns", "InTarget", null));
			Assert.Same(method, importer.Import((IMethod)memberRef));
		}

		// A class or value type signature of a core library type (the long form, eg. 'valuetype System.Int32')
		// becomes the target module's core library type signature
		[Fact]
		public void LongFormOfACoreLibraryTypeBecomesTheCoreLibraryTypeSig() {
			var source = CreateModule("Source");
			var target = CreateModule("Target");
			var int32 = new TypeRefUser(source, "System", "Int32", source.CorLibTypes.AssemblyRef);
			var importer = new Importer(target);

			Assert.Same(target.CorLibTypes.Int32, importer.Import(new ValueTypeSig(int32)));
			Assert.Same(target.CorLibTypes.String, importer.Import(new ClassSig(new TypeRefUser(source, "System", "String", source.CorLibTypes.AssemblyRef))));
		}

		// The modifiers of a System.Type are added in the order of the lists: the required ones first
		[Fact]
		public void RequiredAndOptionalModifiersOfASystemType() {
			var importer = new Importer(CreateModule("Target"));
			var required = new[] { typeof(System.Runtime.CompilerServices.IsVolatile) };
			var optional = new[] { typeof(System.Runtime.CompilerServices.IsConst) };

			Assert.Equal("System.Int32 modreq(System.Runtime.CompilerServices.IsVolatile) modopt(System.Runtime.CompilerServices.IsConst)",
				importer.ImportAsTypeSig(typeof(int), required, optional).FullName);
			Assert.Equal("System.Int32 modopt(System.Runtime.CompilerServices.IsConst)", importer.Import(typeof(int), null, optional).FullName);
		}

		// An exported type isn't imported as an IType: only types, references and signatures are
		[Fact]
		public void ExportedTypeIsNotImportedAsAType() {
			var importer = new Importer(CreateModule("Target"));
			var exported = new ExportedTypeUser(CreateModule("Source"), 0, "Ns", "Type", dnlib.DotNet.TypeAttributes.Public, new AssemblyRefUser("Other"));

			Assert.Null(importer.ImportOrNull((IType)exported));
		}

		// With TryToUseDefs, a reference whose signature is of the other kind (a field signature in a method
		// reference, a method signature in a field reference) stays a reference
		[Fact]
		public void ReferenceWithASignatureOfTheOtherKindStaysAReference() {
			var module = CreateSourceModuleThatResolvesItself(out _, out _, out _);
			CreateReferencesToTheSourceModule(new Version(1, 2, 3, 4), out var typeRef, out var methodRef, out var fieldRef);
			var methodWithAFieldSig = new MemberRefUser(methodRef.Module, "Method", new FieldSig(module.CorLibTypes.Int64), typeRef);
			var fieldWithAMethodSig = new MemberRefUser(fieldRef.Module, "Field", MethodSig.CreateStatic(module.CorLibTypes.Int32, module.CorLibTypes.String), typeRef);
			var importer = new Importer(module, ImporterOptions.TryToUseDefs);

			var importedMethod = Assert.IsType<MemberRef>(importer.ImportOrNull((IMethod)methodWithAFieldSig), exactMatch: false);
			var importedField = Assert.IsType<MemberRef>(importer.ImportOrNull((IField)fieldWithAMethodSig), exactMatch: false);

			Assert.True(importedMethod.IsFieldRef);
			Assert.True(importedField.IsMethodRef);
		}
	}
}
