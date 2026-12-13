// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// A <see cref="TypeRef"/> to a module's global type (<c>&lt;Module&gt;</c>) or a type nested in it. The CLR doesn't
	/// find them (its type hash table doesn't have them), except in a ReadyToRun image in .NET, so dnlib finds them
	/// only if <see cref="Resolver.TypeRefCanReferenceGlobalType"/> is <c>true</c>.
	/// </summary>
	public class GlobalTypeRefResolutionTests {
		sealed class TestAssemblyResolver : IAssemblyResolver {
			readonly AssemblyDef[] assemblies;
			public TestAssemblyResolver(params AssemblyDef[] assemblies) => this.assemblies = assemblies;
			public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) =>
				Array.Find(assemblies, a => a.Name == assembly?.Name);
		}

		// Assembly Asm: Asm.dll (with type NormalType) + other.netmodule; assembly Other: Other.dll.
		// Each module's global type has a nested type named Nested.
		sealed class Assemblies {
			public readonly ModuleDefUser Manifest = new("Asm.dll");
			public readonly ModuleDefUser OtherModule = new("other.netmodule");
			public readonly ModuleDefUser OtherAsmModule = new("Other.dll");
			public readonly Resolver Resolver;

			public Assemblies() {
				var asm = new AssemblyDefUser("Asm", new Version(1, 0, 0, 0));
				asm.Modules.Add(Manifest);
				asm.Modules.Add(OtherModule);
				var otherAsm = new AssemblyDefUser("Other", new Version(1, 0, 0, 0));
				otherAsm.Modules.Add(OtherAsmModule);
				Manifest.Types.Add(new TypeDefUser("Ns", "NormalType", Manifest.CorLibTypes.Object.TypeDefOrRef));
				var context = new ModuleContext(new TestAssemblyResolver(asm, otherAsm));
				context.Resolver = Resolver = new Resolver(context.AssemblyResolver);
				foreach (var module in new[] { Manifest, OtherModule, OtherAsmModule }) {
					module.Context = context;
					module.GlobalType!.NestedTypes.Add(new TypeDefUser("", "Nested"));
				}
			}

			// Each TypeRef in Asm.dll to "<Module>" and the global type the CLR resolves it to in a ReadyToRun image
			// (a ModuleRef scope is never resolved by the CLR, but dnlib resolves it like the other scopes)
			public IEnumerable<(string scope, TypeRef typeRef, TypeDef globalType)> GlobalTypeRefs() {
				var m = Manifest;
				yield return ("Module", new TypeRefUser(m, "", "<Module>", m), m.GlobalType!);
				yield return ("null", new TypeRefUser(m, "", "<Module>"), m.GlobalType!);
				yield return ("ModuleRef to itself", new TypeRefUser(m, "", "<Module>", new ModuleRefUser(m, "Asm.dll")), m.GlobalType!);
				yield return ("ModuleRef", new TypeRefUser(m, "", "<Module>", new ModuleRefUser(m, "other.netmodule")), OtherModule.GlobalType!);
				yield return ("AssemblyRef to itself", new TypeRefUser(m, "", "<Module>", new AssemblyRefUser("Asm", new Version(1, 0, 0, 0))), m.GlobalType!);
				yield return ("AssemblyRef", new TypeRefUser(m, "", "<Module>", new AssemblyRefUser("Other", new Version(1, 0, 0, 0))), OtherAsmModule.GlobalType!);
			}
		}

		static TypeRef NestedIn(TypeRef globalTypeRef) => new TypeRefUser(globalTypeRef.Module, "", "Nested", globalTypeRef);

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void GlobalTypeIsFoundByItsName(bool cache) {
			var a = new Assemblies();
			a.Manifest.EnableTypeDefFindCache = cache;

			Assert.Same(a.Manifest.GlobalType, a.Manifest.Find("<Module>", false));
			Assert.Same(a.Manifest.GlobalType, a.Manifest.Find("<Module>", true));
			Assert.Same(a.Manifest.GlobalType!.NestedTypes[0], a.Manifest.Find("<Module>/Nested", false));
			Assert.Same(a.Manifest.GlobalType!.NestedTypes[0], a.Manifest.Find("<Module>+Nested", true));
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void GlobalTypeIsNotFoundByATypeRef(bool cache) {
			var a = new Assemblies();
			a.Manifest.EnableTypeDefFindCache = cache;
			a.OtherModule.EnableTypeDefFindCache = cache;
			a.OtherAsmModule.EnableTypeDefFindCache = cache;

			foreach (var (scope, typeRef, globalType) in a.GlobalTypeRefs()) {
				// Find() ignores the scope, so check the module that has the global type too
				Assert.True(a.Manifest.Find(typeRef) is null, scope);
				Assert.True(globalType.Module!.Find(typeRef) is null, scope);
				Assert.True(globalType.Module!.Find(NestedIn(typeRef)) is null, scope);
				Assert.True(a.Manifest.Assembly!.Find(typeRef) is null, scope);
			}
			// A normal type is still found
			Assert.Same(a.Manifest.Types[1], a.Manifest.Find(new TypeRefUser(a.Manifest, "Ns", "NormalType", a.Manifest)));
		}

		[Fact]
		public void ResolverDoesNotResolveATypeRefToTheGlobalTypeByDefault() {
			var a = new Assemblies();
			Assert.False(a.Resolver.TypeRefCanReferenceGlobalType);

			foreach (var (scope, typeRef, _) in a.GlobalTypeRefs()) {
				Assert.True(typeRef.Resolve() is null, scope);
				Assert.True(NestedIn(typeRef).Resolve() is null, scope);
			}
		}

		[Fact]
		public void ResolverResolvesATypeRefToTheGlobalTypeIfEnabled() {
			var a = new Assemblies();
			a.Resolver.TypeRefCanReferenceGlobalType = true;

			foreach (var (scope, typeRef, globalType) in a.GlobalTypeRefs()) {
				Assert.True(typeRef.Resolve() == globalType, scope);
				Assert.True(NestedIn(typeRef).Resolve() == globalType.NestedTypes[0], scope);
			}
			// A normal type is still found, and a type that doesn't exist isn't
			Assert.Same(a.Manifest.Types[1], new TypeRefUser(a.Manifest, "Ns", "NormalType", a.Manifest).Resolve());
			Assert.Null(new TypeRefUser(a.Manifest, "", "NoSuchType", a.Manifest).Resolve());
		}

		// The Resolver and SigComparer agree: the resolved type is the same type as the TypeRef (with
		// TypeRefCanReferenceGlobalType set on both), and a type that isn't resolved isn't the same type
		[Fact]
		public void ResolverAndSigComparerAgree() {
			var a = new Assemblies();
			foreach (var (scope, typeRef, globalType) in a.GlobalTypeRefs()) {
				foreach (var tr in new[] { typeRef, NestedIn(typeRef) }) {
					var td = tr == typeRef ? globalType : globalType.NestedTypes[0];
					a.Resolver.TypeRefCanReferenceGlobalType = false;
					Assert.True(tr.Resolve() is null, scope);
					Assert.False(new SigComparer().Equals(tr, td), scope);
					a.Resolver.TypeRefCanReferenceGlobalType = true;
					Assert.True(tr.Resolve() == td, scope);
					Assert.True(new SigComparer(SigComparerOptions.TypeRefCanReferenceGlobalType).Equals(tr, td), scope);
				}
			}
		}

		// Assembly Asm: manifest Asm.dll (an AssemblyDefUser) + x.netmodule (read from a file). The manifest exports
		// x.netmodule's "<Module>" and "<Module>/Nested" (TypeDefId: the token or 0). .NET Framework resolves a TypeRef to
		// the assembly's "<Module>" to x.netmodule's global type then.
		static (ModuleDefUser manifest, ModuleDefMD netModule, Resolver resolver) CreateExportedGlobalType(bool useTypeDefId) {
			var written = new ModuleDefUser("x.netmodule") { Kind = ModuleKind.NetModule };
			written.GlobalType!.NestedTypes.Add(new TypeDefUser("", "Nested") { Attributes = TypeAttributes.NestedPublic });
			var stream = new MemoryStream();
			written.Write(stream);
			var netModule = ModuleDefMD.Load(stream.ToArray());
			var manifest = new ModuleDefUser("Asm.dll");
			var asm = new AssemblyDefUser("Asm", new Version(1, 0, 0, 0));
			asm.Modules.Add(manifest);
			asm.Modules.Add(netModule);
			var file = new FileDefUser("x.netmodule", dnlib.DotNet.FileAttributes.ContainsMetadata, []);
			var globalType = new ExportedTypeUser(manifest, useTypeDefId ? 0x02000001U : 0, "", "<Module>", TypeAttributes.Public, file);
			manifest.ExportedTypes.Add(globalType);
			manifest.ExportedTypes.Add(new ExportedTypeUser(manifest, useTypeDefId ? 0x02000002U : 0, "", "Nested", TypeAttributes.NestedPublic, globalType));
			var context = new ModuleContext(new TestAssemblyResolver(asm));
			var resolver = new Resolver(context.AssemblyResolver);
			context.Resolver = resolver;
			manifest.Context = context;
			netModule.Context = context;
			return (manifest, netModule, resolver);
		}

		// Fixed: with a TypeDefId, the exported global type was found although TypeRefCanReferenceGlobalType was false, and
		// ExportedType.Resolve() always found it
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ExportedGlobalTypeIsResolvedOnlyIfEnabled(bool useTypeDefId) {
			var (manifest, netModule, resolver) = CreateExportedGlobalType(useTypeDefId);
			var typeRef = new TypeRefUser(manifest, "", "<Module>", new AssemblyRefUser("Asm", new Version(1, 0, 0, 0)));
			var nestedTypeRef = NestedIn(typeRef);
			var globalType = netModule.GlobalType!;
			var nestedType = globalType.NestedTypes[0];

			Assert.Null(typeRef.Resolve());
			Assert.Null(nestedTypeRef.Resolve());
			Assert.Null(manifest.Assembly!.Find(typeRef));
			Assert.Null(manifest.Assembly!.Find(nestedTypeRef));
			Assert.False(new SigComparer().Equals(typeRef, globalType));
			Assert.False(new SigComparer().Equals(nestedTypeRef, nestedType));
			// An ExportedType is like a TypeRef
			var exportedGlobalType = manifest.ExportedTypes[0];
			var exportedNestedType = manifest.ExportedTypes[1];
			Assert.Null(exportedGlobalType.Resolve());
			Assert.Null(exportedNestedType.Resolve());
			Assert.False(new SigComparer().Equals(globalType, exportedGlobalType));
			Assert.False(new SigComparer().Equals(nestedType, exportedNestedType));
			// A search by name finds them
			Assert.Same(globalType, manifest.Assembly!.Find("<Module>", false));

			resolver.TypeRefCanReferenceGlobalType = true;
			Assert.Same(globalType, typeRef.Resolve());
			Assert.Same(nestedType, nestedTypeRef.Resolve());
			Assert.Same(globalType, exportedGlobalType.Resolve());
			Assert.Same(nestedType, exportedNestedType.Resolve());
			var comparer = new SigComparer(SigComparerOptions.TypeRefCanReferenceGlobalType);
			Assert.True(comparer.Equals(typeRef, globalType));
			Assert.True(comparer.Equals(nestedTypeRef, nestedType));
			Assert.True(comparer.Equals(globalType, exportedGlobalType));
			Assert.True(comparer.Equals(nestedType, exportedNestedType));
		}

		// The CLR finds the class of a MethodImpl body that is a MemberRef by a search of the TypeDef table
		// (MDInternalRO::FindTypeDef()), not its type hash table, so it's found if it's the global type or a type nested
		// in it, whatever TypeRefCanReferenceGlobalType is (checked on .NET Framework 4.8 and .NET 10: a class nested in
		// <Module> implements IFormattable.ToString() with such a MethodImpl).
		// Fixed: the MethodImpl row was dropped unless the module's Resolver had TypeRefCanReferenceGlobalType
		[Theory]
		[InlineData(false, false)]
		[InlineData(false, true)]
		[InlineData(true, false)]
		[InlineData(true, true)]
		public void MethodImplBodyMemberRefToGlobalTypeOrNestedTypeIsFound(bool nested, bool canReferenceGlobalType) {
			var module = new ModuleDefUser("Asm.dll") { Kind = ModuleKind.Dll };
			new AssemblyDefUser("Asm", new Version(1, 0, 0, 0)).Modules.Add(module);
			var type = module.GlobalType!;
			ITypeDefOrRef typeRef = new TypeRefUser(module, "", "<Module>", module);
			if (nested) {
				type = new TypeDefUser("", "N", module.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.NestedPublic };
				module.GlobalType!.NestedTypes.Add(type);
				typeRef = new TypeRefUser(module, "", "N", (TypeRef)typeRef);
			}
			var iface = new TypeRefUser(module, "System", "IDisposable", module.CorLibTypes.AssemblyRef);
			type.Interfaces.Add(new InterfaceImplUser(iface));
			var method = new MethodDefUser("MyDispose", MethodSig.CreateInstance(module.CorLibTypes.Void),
				MethodAttributes.Private | MethodAttributes.Final | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.NewSlot);
			type.Methods.Add(method);
			var body = new MemberRefUser(module, "MyDispose", MethodSig.CreateInstance(module.CorLibTypes.Void), typeRef);
			var decl = new MemberRefUser(module, "Dispose", MethodSig.CreateInstance(module.CorLibTypes.Void), iface);
			method.Overrides.Add(new MethodOverride(body, decl));
			var stream = new MemoryStream();
			module.Write(stream);

			var context = new ModuleContext();
			context.Resolver = new Resolver(context.AssemblyResolver) { TypeRefCanReferenceGlobalType = canReferenceGlobalType };
			using var read = ModuleDefMD.Load(stream.ToArray(), context);
			var readType = nested ? read.GlobalType!.NestedTypes[0] : read.GlobalType!;
			var readOverride = Assert.Single(readType.FindMethod("MyDispose")!.Overrides);
			Assert.Equal("Dispose", readOverride.MethodDeclaration.Name);
		}

		// Any IResolver can let ExportedType.Resolve() return the global type
		[Fact]
		public void ExportedGlobalTypeIsResolvedIfACustomResolverAllowsIt() {
			var (manifest, netModule, _) = CreateExportedGlobalType(useTypeDefId: false);
			var resolver = new CustomResolver();
			manifest.Context.Resolver = resolver;

			Assert.Null(manifest.ExportedTypes[0].Resolve());
			resolver.TypeRefCanReferenceGlobalType = true;
			Assert.Same(netModule.GlobalType, manifest.ExportedTypes[0].Resolve());
		}

		sealed class CustomResolver : IResolver {
			public bool ProjectWinMDRefs { get; set; }
			public bool TypeRefCanReferenceGlobalType { get; set; }
			public TypeDef? Resolve(TypeRef? typeRef, ModuleDef? sourceModule) => null;
			public IMemberForwarded? Resolve(MemberRef? memberRef) => null;
		}

		// NullResolver.Instance is shared: its options can't be changed
		[Fact]
		public void NullResolverOptionsAreAlwaysFalse() {
			IResolver resolver = NullResolver.Instance;
			resolver.TypeRefCanReferenceGlobalType = true;
			resolver.ProjectWinMDRefs = true;

			Assert.False(resolver.TypeRefCanReferenceGlobalType);
			Assert.False(resolver.ProjectWinMDRefs);
		}

		// A custom attribute's type name of a corlib type with the name of this module's global type includes the
		// assembly name: else it could be resolved to the global type
		[Fact]
		public void TypeNameOfCorLibTypeNamedLikeTheGlobalTypeHasTheAssemblyName() {
			var a = new Assemblies();
			var typeRef = new TypeRefUser(a.Manifest, "", "<Module>", a.Manifest.CorLibTypes.AssemblyRef);

			Assert.True(FullNameFactory.MustUseAssemblyName(a.Manifest, typeRef, true));
		}
	}
}
