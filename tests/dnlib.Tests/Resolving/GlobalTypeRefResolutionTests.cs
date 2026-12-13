// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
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
