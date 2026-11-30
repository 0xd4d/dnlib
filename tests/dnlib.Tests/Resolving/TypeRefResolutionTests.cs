// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// Finding the type that a <see cref="TypeRef"/> refers to, in assemblies that are created with the API
	/// (nothing is loaded from disk)
	/// </summary>
	public class TypeRefResolutionTests {
		// An assembly with two modules. Each module has one type.
		static AssemblyDefUser CreateTwoModuleAssembly(out ModuleDefUser manifestModule, out ModuleDefUser otherModule) {
			var assembly = new AssemblyDefUser("Asm", new Version(1, 0, 0, 0));
			manifestModule = new ModuleDefUser("Asm.dll");
			otherModule = new ModuleDefUser("other.netmodule");
			assembly.Modules.Add(manifestModule);
			assembly.Modules.Add(otherModule);
			manifestModule.Types.Add(new TypeDefUser("Ns", "InManifestModule", manifestModule.CorLibTypes.Object.TypeDefOrRef));
			otherModule.Types.Add(new TypeDefUser("Ns", "InOtherModule", otherModule.CorLibTypes.Object.TypeDefOrRef));
			// Nothing is loaded from disk: every assembly is unknown except the ones the tests create
			var context = new ModuleContext(new NullAssemblyResolver());
			context.Resolver = new Resolver(context.AssemblyResolver);
			manifestModule.Context = context;
			otherModule.Context = context;
			return assembly;
		}

		sealed class NullAssemblyResolver : IAssemblyResolver {
			public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) => null;
		}

		[Fact]
		public void TypeRefToTheModuleItselfResolves() {
			CreateTwoModuleAssembly(out var manifestModule, out _);
			var typeRef = new TypeRefUser(manifestModule, "Ns", "InManifestModule", manifestModule);

			Assert.Same(manifestModule.Types[1], typeRef.Resolve());
		}

		[Fact]
		public void TypeRefToAnotherModuleOfTheAssemblyResolves() {
			CreateTwoModuleAssembly(out var manifestModule, out var otherModule);
			var typeRef = new TypeRefUser(manifestModule, "Ns", "InOtherModule", new ModuleRefUser(manifestModule, "other.netmodule"));

			Assert.Same(otherModule.Types[1], typeRef.Resolve());
		}

		// Fixed in 218242e8: the CLR looks for a TypeRef without a scope in all modules of the assembly. Only the
		// TypeRef's own module was searched.
		[Fact]
		public void TypeRefWithoutAScopeIsFoundInAnyModuleOfTheAssembly() {
			CreateTwoModuleAssembly(out var manifestModule, out var otherModule);
			var inOwnModule = new TypeRefUser(otherModule, "Ns", "InOtherModule");
			var inAnotherModule = new TypeRefUser(otherModule, "Ns", "InManifestModule");

			Assert.Same(otherModule.Types[1], inOwnModule.Resolve());
			Assert.Same(manifestModule.Types[1], inAnotherModule.Resolve());
		}

		[Fact]
		public void TypeRefToATypeThatDoesNotExistDoesNotResolve() {
			CreateTwoModuleAssembly(out var manifestModule, out _);
			var typeRef = new TypeRefUser(manifestModule, "Ns", "NoSuchType", manifestModule);

			Assert.Null(typeRef.Resolve());
			Assert.Throws<TypeResolveException>(() => typeRef.ResolveOrThrow());
		}

		[Fact]
		public void TypeRefToAnUnknownAssemblyDoesNotResolve() {
			CreateTwoModuleAssembly(out var manifestModule, out _);
			var typeRef = new TypeRefUser(manifestModule, "Ns", "Type", new AssemblyRefUser("Unknown"));

			Assert.Null(typeRef.Resolve());
		}

		[Fact]
		public void NestedTypeRefResolvesThroughItsDeclaringType() {
			CreateTwoModuleAssembly(out var manifestModule, out _);
			var nested = new TypeDefUser("Nested");
			manifestModule.Types[1].NestedTypes.Add(nested);
			var declaringTypeRef = new TypeRefUser(manifestModule, "Ns", "InManifestModule", manifestModule);
			var nestedRef = new TypeRefUser(manifestModule, "", "Nested", declaringTypeRef);

			Assert.Same(nested, nestedRef.Resolve());
		}

		// Fixed in this commit: the CLR ignores the enclosing types of a nested TypeRef if the outermost one has no
		// scope, it looks for a non-nested type with the nested TypeRef's namespace and name (measured on .NET 10:
		// "A/B" is the non-nested B). dnlib resolved it to the nested type.
		[Fact]
		public void NestedTypeRefWhoseDeclaringTypeHasNoScopeIsANonNestedType() {
			CreateTwoModuleAssembly(out var manifestModule, out var otherModule);
			var nested = new TypeDefUser("Ns", "InOtherModule");
			manifestModule.Types[1].NestedTypes.Add(nested);
			var declaringTypeRef = new TypeRefUser(manifestModule, "Ns", "InManifestModule");
			var nestedRef = new TypeRefUser(manifestModule, "Ns", "InOtherModule", declaringTypeRef);

			Assert.Same(otherModule.Types[1], nestedRef.Resolve());
			// With a scope it's the nested type
			declaringTypeRef.ResolutionScope = manifestModule;
			Assert.Same(nested, nestedRef.Resolve());
		}

		// The CLR doesn't find a type if there's no such non-nested type. dnlib reads more: it's the nested type.
		[Fact]
		public void NestedTypeRefWhoseDeclaringTypeHasNoScopeIsTheNestedTypeIfThereIsNoNonNestedType() {
			CreateTwoModuleAssembly(out var manifestModule, out _);
			var nested = new TypeDefUser("Nested");
			manifestModule.Types[1].NestedTypes.Add(nested);
			var declaringTypeRef = new TypeRefUser(manifestModule, "Ns", "InManifestModule");
			var nestedRef = new TypeRefUser(manifestModule, "", "Nested", declaringTypeRef);

			Assert.Same(nested, nestedRef.Resolve());
		}

		// Resolves the assemblies that a test added
		sealed class ListAssemblyResolver : IAssemblyResolver {
			readonly AssemblyDef[] assemblies;
			public ListAssemblyResolver(params AssemblyDef[] assemblies) => this.assemblies = assemblies;
			public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) =>
				Array.Find(assemblies, a => a.Name == assembly?.Name);
		}

		// A TypeRef without a module can't be resolved if its scope is a module reference or if it has no scope:
		// the module or the assembly that has the type is unknown
		[Fact]
		public void TypeRefWithoutAModuleDoesNotResolveIfItHasNoAssemblyScope() {
			var resolver = new Resolver(new NullAssemblyResolver());

			Assert.Null(resolver.Resolve(new TypeRefUser(null, "Ns", "InOtherModule", new ModuleRefUser(null, "other.netmodule")), null));
			Assert.Null(resolver.Resolve(new TypeRefUser(null, "Ns", "InOtherModule"), null));
		}

		// Another module is only found through the assembly of the TypeRef's module
		[Fact]
		public void TypeRefToAnotherModuleDoesNotResolveIfItsModuleHasNoAssembly() {
			var module = new ModuleDefUser("Asm.dll");
			var typeRef = new TypeRefUser(module, "Ns", "InOtherModule", new ModuleRefUser(module, "other.netmodule"));

			Assert.Null(new Resolver(new NullAssemblyResolver()).Resolve(typeRef, null));
		}

		// A module without an assembly can forward a type that it doesn't have to another assembly
		[Fact]
		public void TypeRefWithoutAScopeIsFoundThroughTheExportedTypesOfAModuleWithoutAnAssembly() {
			var target = new AssemblyDefUser("Target");
			var targetModule = new ModuleDefUser("Target.dll");
			target.Modules.Add(targetModule);
			var forwarded = new TypeDefUser("Ns", "Forwarded", targetModule.CorLibTypes.Object.TypeDefOrRef);
			targetModule.Types.Add(forwarded);
			var module = new ModuleDefUser("NoAssembly.netmodule");
			module.Context = new ModuleContext(new ListAssemblyResolver(target));
			module.ExportedTypes.Add(new ExportedTypeUser(module, 0, "Ns", "Forwarded", TypeAttributes.Public, new AssemblyRefUser("Target")));
			var typeRef = new TypeRefUser(module, "Ns", "Forwarded");

			Assert.Same(forwarded, new Resolver(module.Context.AssemblyResolver).Resolve(typeRef, null));
			Assert.Null(new Resolver(module.Context.AssemblyResolver).Resolve(new TypeRefUser(module, "Ns", "NotExported"), null));
		}
	}
}
