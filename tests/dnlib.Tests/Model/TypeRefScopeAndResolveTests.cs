// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The resolution scope of a <see cref="TypeRef"/>, which module its resolver gets, and a few small members
	/// </summary>
	public class TypeRefScopeAndResolveTests {
		// Found by mutation testing: ReflectionName escapes the chars that have a meaning in a reflection type name.
		[Fact]
		public void ReflectionNameIsEscaped() {
			var typeRef = new TypeRefUser(null, "Ns", "A+B");

			Assert.Equal("A+B", typeRef.Name);
			Assert.Equal(@"A\+B", typeRef.ReflectionName);
		}

		// Found by mutation testing: the setter of ResolutionScope releases its lock, so it can be set again.
		[Fact]
		public void ResolutionScopeCanBeSetMoreThanOnce() {
			var typeRef = new TypeRefUser(null, "Ns", "Type");
			var first = new AssemblyRefUser("First");
			var second = new AssemblyRefUser("Second");

			typeRef.ResolutionScope = first;
			Assert.Same(first, typeRef.ResolutionScope);
			typeRef.ResolutionScope = second;
			Assert.Same(second, typeRef.ResolutionScope);
		}

		sealed class TypeRefWithALazyScope : TypeRef {
			public int Calls;

			protected override IResolutionScope? GetResolutionScope_NoLock() {
				Calls++;
				return new AssemblyRefUser("Lazy");
			}
		}

		// Found by mutation testing: a subclass is asked for the scope once, the first time it's needed.
		[Fact]
		public void SubclassIsAskedForTheResolutionScopeOnce() {
			var typeRef = new TypeRefWithALazyScope();
			Assert.Equal(0, typeRef.Calls);

			var scope = typeRef.ResolutionScope;

			Assert.Equal("Lazy", Assert.IsType<AssemblyRefUser>(scope).Name);
			Assert.Same(scope, typeRef.ResolutionScope);
			Assert.Equal(1, typeRef.Calls);
		}

		// Found by mutation testing: HasCustomAttributes and HasCustomDebugInfos are true if there's one.
		[Fact]
		public void HasCustomAttributesAndDebugInfosAreTrueIfThereIsOne() {
			var typeRef = new TypeRefUser(null, "Ns", "Type");
			Assert.False(typeRef.HasCustomAttributes);
			Assert.False(typeRef.HasCustomDebugInfos);

			typeRef.CustomAttributes.Add(new CustomAttribute(null));
			typeRef.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(Guid.NewGuid(), new byte[] { 1 }));

			Assert.True(typeRef.HasCustomAttributes);
			Assert.True(typeRef.HasCustomDebugInfos);
		}

		sealed class RecordingResolver : IResolver {
			public ModuleDef? SourceModule;
			public bool ProjectWinMDRefs { get; set; }
			public bool TypeRefCanReferenceGlobalType { get; set; }

			public TypeDef? Resolve(TypeRef? typeRef, ModuleDef? sourceModule) {
				SourceModule = sourceModule;
				return null;
			}

			public IMemberForwarded? Resolve(MemberRef? memberRef) => null;
		}

		// Found by mutation testing: Resolve(sourceModule) gives the resolver that module, and the TypeRef's own
		// module only if it's null.
		[Fact]
		public void ResolverGetsTheSourceModule() {
			var resolver = new RecordingResolver();
			var context = new ModuleContext(new AssemblyResolver(), resolver);
			var module = new ModuleDefUser("Main.dll") { Context = context };
			var sourceModule = new ModuleDefUser("Source.dll");
			var typeRef = new TypeRefUser(module, "Ns", "Type", new AssemblyRefUser("Other"));

			Assert.Null(typeRef.Resolve(sourceModule));
			Assert.Same(sourceModule, resolver.SourceModule);

			Assert.Null(typeRef.Resolve());
			Assert.Same(module, resolver.SourceModule);

			Assert.Throws<TypeResolveException>(() => typeRef.ResolveOrThrow(sourceModule));
			Assert.Same(sourceModule, resolver.SourceModule);
		}
	}
}
