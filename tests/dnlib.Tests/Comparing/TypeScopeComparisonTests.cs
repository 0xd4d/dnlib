// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using dnlib.Tests.Model;
using Xunit;
using FileAttributes = dnlib.DotNet.FileAttributes;

namespace dnlib.Tests.Comparing {
	/// <summary>
	/// A reference to a type says where the type is. A <see cref="TypeRef"/> has a resolution scope: another
	/// assembly (AssemblyRef), another module of the same assembly (ModuleRef) or its own module. An
	/// <see cref="ExportedType"/> has an implementation: a file of its assembly (FileDef) or another assembly
	/// (AssemblyRef). <see cref="SigComparer"/> must see that two of them mean the same place.
	///
	/// The type in these tests is <c>Ns.Type</c> in <c>Lib2.netmodule</c>, a module of the assembly
	/// <c>Lib</c> whose main module is <c>Lib.dll</c>.
	/// </summary>
	public class TypeScopeComparisonTests {
		readonly ModuleDefUser libMain = new ModuleDefUser("Lib.dll");
		readonly ModuleDefUser libSecond = new ModuleDefUser("Lib2.netmodule");
		readonly ModuleDefUser app = CreateAssembly("App");
		readonly ModuleDefUser facade = CreateAssembly("Facade");

		public TypeScopeComparisonTests() {
			var lib = new AssemblyDefUser("Lib", new Version(1, 0, 0, 0));
			lib.Modules.Add(libMain);
			lib.Modules.Add(libSecond);
		}

		static ModuleDefUser CreateAssembly(string name) {
			var module = new ModuleDefUser(name + ".dll");
			new AssemblyDefUser(name, new Version(1, 0, 0, 0)).Modules.Add(module);
			return module;
		}

		static AssemblyRefUser AssemblyReference(string name) => new AssemblyRefUser(name, new Version(1, 0, 0, 0));

		// The references to Ns.Type
		TypeRef FromAnotherAssembly => new TypeRefUser(app, "Ns", "Type", AssemblyReference("Lib"));
		TypeRef FromTheMainModule => new TypeRefUser(libMain, "Ns", "Type", new ModuleRefUser(libMain, "Lib2.netmodule"));
		TypeRef FromItsOwnModule => new TypeRefUser(libSecond, "Ns", "Type", libSecond);
		ExportedType ExportedByTheMainModule => new ExportedTypeUser(libMain, 0, "Ns", "Type", TypeAttributes.Public, new FileDefUser("Lib2.netmodule", FileAttributes.ContainsMetadata, null));
		ExportedType ForwardedByAnotherAssembly => new ExportedTypeUser(facade, 0, "Ns", "Type", TypeAttributes.Public, AssemblyReference("Lib"));

		static void AssertEqual(bool expected, IType a, IType b) {
			Assert.Equal(expected, new SigComparer().Equals(a, b));
			Assert.Equal(expected, new SigComparer().Equals(b, a));
			if (expected)
				Assert.Equal(new SigComparer().GetHashCode(a), new SigComparer().GetHashCode(b));
			// The names are the same, so they're always equal if the scope isn't compared
			Assert.True(new SigComparer(SigComparerOptions.DontCompareTypeScope).Equals(a, b));
		}

		[Fact]
		public void TypeRefsWithDifferentKindsOfScopesAreEqual() {
			AssertEqual(true, FromAnotherAssembly, FromTheMainModule);
			AssertEqual(true, FromAnotherAssembly, FromItsOwnModule);
			AssertEqual(true, FromTheMainModule, FromItsOwnModule);
			AssertEqual(true, FromTheMainModule, FromTheMainModule);
			AssertEqual(true, FromItsOwnModule, FromItsOwnModule);
		}

		[Fact]
		public void TypeRefsToAnotherModuleOrAssemblyAreNotEqual() {
			var toAnotherModule = new TypeRefUser(libMain, "Ns", "Type", new ModuleRefUser(libMain, "Lib3.netmodule"));
			var toAModuleOfAnotherAssembly = new TypeRefUser(app, "Ns", "Type", new ModuleRefUser(app, "Lib2.netmodule"));
			var toAnotherAssembly = new TypeRefUser(app, "Ns", "Type", AssemblyReference("Other"));

			AssertEqual(false, toAnotherModule, FromTheMainModule);
			AssertEqual(false, toAnotherModule, FromItsOwnModule);
			AssertEqual(false, toAModuleOfAnotherAssembly, FromAnotherAssembly);
			AssertEqual(false, toAModuleOfAnotherAssembly, FromItsOwnModule);
			AssertEqual(false, toAnotherAssembly, FromAnotherAssembly);
			AssertEqual(false, toAnotherAssembly, FromTheMainModule);
			AssertEqual(false, toAnotherAssembly, FromItsOwnModule);
		}

		[Fact]
		public void ExportedTypesWithDifferentKindsOfImplementationsAreEqual() {
			AssertEqual(true, ExportedByTheMainModule, ForwardedByAnotherAssembly);
			AssertEqual(true, ExportedByTheMainModule, ExportedByTheMainModule);
			AssertEqual(true, ForwardedByAnotherAssembly, ForwardedByAnotherAssembly);
		}

		[Fact]
		public void ExportedTypesInAnotherFileOrAssemblyAreNotEqual() {
			var inAnotherFile = new ExportedTypeUser(libMain, 0, "Ns", "Type", TypeAttributes.Public, new FileDefUser("Lib3.netmodule", FileAttributes.ContainsMetadata, null));
			var inAFileOfAnotherAssembly = new ExportedTypeUser(app, 0, "Ns", "Type", TypeAttributes.Public, new FileDefUser("Lib2.netmodule", FileAttributes.ContainsMetadata, null));
			var forwardedToAnotherAssembly = new ExportedTypeUser(facade, 0, "Ns", "Type", TypeAttributes.Public, AssemblyReference("Other"));

			AssertEqual(false, inAnotherFile, ExportedByTheMainModule);
			AssertEqual(false, inAFileOfAnotherAssembly, ForwardedByAnotherAssembly);
			AssertEqual(false, forwardedToAnotherAssembly, ForwardedByAnotherAssembly);
			AssertEqual(false, forwardedToAnotherAssembly, ExportedByTheMainModule);
		}

		[Fact]
		public void TypeRefsAndExportedTypesAreEqual() {
			foreach (var typeRef in new[] { FromAnotherAssembly, FromTheMainModule, FromItsOwnModule }) {
				AssertEqual(true, typeRef, ExportedByTheMainModule);
				AssertEqual(true, typeRef, ForwardedByAnotherAssembly);
			}
		}

		[Fact]
		public void TypeRefAndExportedTypeInAnotherPlaceAreNotEqual() {
			var forwardedToAnotherAssembly = new ExportedTypeUser(facade, 0, "Ns", "Type", TypeAttributes.Public, AssemblyReference("Other"));
			var inAnotherFile = new ExportedTypeUser(libMain, 0, "Ns", "Type", TypeAttributes.Public, new FileDefUser("Lib3.netmodule", FileAttributes.ContainsMetadata, null));

			foreach (var typeRef in new[] { FromAnotherAssembly, FromTheMainModule, FromItsOwnModule })
				AssertEqual(false, typeRef, forwardedToAnotherAssembly);
			AssertEqual(false, FromTheMainModule, inAnotherFile);
			AssertEqual(false, FromItsOwnModule, inAnotherFile);
		}

		// A nested type has its enclosing type as scope / implementation
		[Fact]
		public void NestedTypeRefAndNestedExportedTypeAreEqual() {
			var nestedRef = new TypeRefUser(app, "", "Nested", FromAnotherAssembly);
			var nestedInOtherRef = new TypeRefUser(app, "", "Nested", new TypeRefUser(app, "Ns", "OtherType", AssemblyReference("Lib")));
			var nestedExported = new ExportedTypeUser(libMain, 0, "", "Nested", TypeAttributes.NestedPublic, ExportedByTheMainModule);
			var nestedForwarded = new ExportedTypeUser(facade, 0, "", "Nested", TypeAttributes.NestedPublic, ForwardedByAnotherAssembly);
			var notNested = new ExportedTypeUser(facade, 0, "", "Nested", TypeAttributes.Public, AssemblyReference("Lib"));

			AssertEqual(true, nestedRef, nestedExported);
			AssertEqual(true, nestedRef, nestedForwarded);
			AssertEqual(true, nestedExported, nestedForwarded);
			Assert.False(new SigComparer().Equals(nestedInOtherRef, nestedExported));
			Assert.False(new SigComparer().Equals(nestedRef, notNested));
			Assert.False(new SigComparer().Equals(notNested, nestedExported));
		}

		// References to another assembly that forwards the type (a facade) are the same type as references to the
		// type's assembly if both resolve to the same type
		[Fact]
		public void ReferencesThatResolveToTheSameTypeAreEqual() {
			var type = new TypeDefUser("Ns", "Type", libSecond.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public };
			libSecond.Types.Add(type);
			libMain.ExportedTypes.Add(ExportedByTheMainModule);
			facade.ExportedTypes.Add(ForwardedByAnotherAssembly);
			var resolver = new AssemblyResolver { UseGAC = false };
			resolver.AddToCache(libMain);
			resolver.AddToCache(facade);
			// The forwarder in the facade is resolved with the facade's context
			foreach (var module in new[] { app, facade, libMain, libSecond })
				module.Context = new ModuleContext(resolver);
			var throughTheFacade = new TypeRefUser(app, "Ns", "Type", AssemblyReference("Facade"));
			var exportedThroughTheFacade = new ExportedTypeUser(app, 0, "Ns", "Type", TypeAttributes.Public, AssemblyReference("Facade"));
			var exportedFromLib = new ExportedTypeUser(app, 0, "Ns", "Type", TypeAttributes.Public, AssemblyReference("Lib"));
			Assert.Same(type, throughTheFacade.Resolve());

			Assert.True(new SigComparer().Equals(throughTheFacade, FromAnotherAssembly));
			Assert.True(new SigComparer().Equals(exportedThroughTheFacade, exportedFromLib));
			Assert.True(new SigComparer().Equals(throughTheFacade, exportedFromLib));
		}

		// The type definition in Lib2.netmodule
		TypeDefUser AddTheType() {
			var type = new TypeDefUser("Ns", "Type", libSecond.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public };
			libSecond.Types.Add(type);
			return type;
		}

		// An exported type is the type definition if its file is the type's module or its assembly is the type's
		// assembly
		[Fact]
		public void TypeDefEqualsExportedTypesOfIt() {
			var type = AddTheType();
			var inAnotherFile = new ExportedTypeUser(libMain, 0, "Ns", "Type", TypeAttributes.Public, new FileDefUser("Lib3.netmodule", FileAttributes.ContainsMetadata, null));
			var withoutAnImplementation = new ExportedTypeUser(libMain, 0, "Ns", "Type", TypeAttributes.Public, null);

			AssertEqual(true, type, ExportedByTheMainModule);
			AssertEqual(true, type, ForwardedByAnotherAssembly);
			Assert.False(new SigComparer().Equals(type, inAnotherFile));
			Assert.False(new SigComparer().Equals(inAnotherFile, type));
			Assert.False(new SigComparer().Equals(type, withoutAnImplementation));
			Assert.True(new SigComparer(SigComparerOptions.DontCompareTypeScope).Equals(type, withoutAnImplementation));
		}

		// A nested type definition isn't an exported type that isn't nested
		[Fact]
		public void NestedTypeDefDoesNotEqualAnExportedTypeThatIsNotNested() {
			var type = AddTheType();
			var nested = new TypeDefUser("", "Nested", libSecond.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.NestedPublic };
			type.NestedTypes.Add(nested);
			var nestedExported = new ExportedTypeUser(libMain, 0, "", "Nested", TypeAttributes.NestedPublic, ExportedByTheMainModule);
			var notNested = new ExportedTypeUser(libMain, 0, "", "Nested", TypeAttributes.Public, new FileDefUser("Lib2.netmodule", FileAttributes.ContainsMetadata, null));

			AssertEqual(true, nested, nestedExported);
			Assert.False(new SigComparer().Equals(nested, notNested));
			Assert.False(new SigComparer(SigComparerOptions.DontCompareTypeScope).Equals(nested, notNested));
		}

		// A type definition is also the same type as an exported type or a reference that's somewhere else but
		// resolves to it: a type forwarded by a facade, or a reference in the main module that the main module
		// exports from its other file
		[Fact]
		public void TypeDefEqualsReferencesThatResolveToIt() {
			var type = AddTheType();
			libMain.ExportedTypes.Add(ExportedByTheMainModule);
			facade.ExportedTypes.Add(ForwardedByAnotherAssembly);
			var resolver = new AssemblyResolver { UseGAC = false };
			resolver.AddToCache(libMain);
			resolver.AddToCache(facade);
			foreach (var module in new[] { app, facade, libMain, libSecond })
				module.Context = new ModuleContext(resolver);
			var exportedThroughTheFacade = new ExportedTypeUser(app, 0, "Ns", "Type", TypeAttributes.Public, AssemblyReference("Facade"));
			var throughTheFacade = new TypeRefUser(app, "Ns", "Type", AssemblyReference("Facade"));
			var inTheMainModule = new TypeRefUser(libMain, "Ns", "Type", libMain);
			Assert.Same(type, exportedThroughTheFacade.Resolve());
			Assert.Same(type, inTheMainModule.Resolve());

			Assert.True(new SigComparer().Equals(type, exportedThroughTheFacade));
			Assert.True(new SigComparer().Equals(type, throughTheFacade));
			Assert.True(new SigComparer().Equals(type, inTheMainModule));
		}

		// Without DontCompareTypeScope a missing scope isn't the scope of another reference. With it, it's
		// equal unless the other one is nested.
		[Fact]
		public void MissingScopeOfAnExportedTypeEqualsAnyScopeWithDontCompareTypeScope() {
			var withoutAnImplementation = new ExportedTypeUser(libMain, 0, "Ns", "Type", TypeAttributes.Public, null);
			var withoutAScope = new TypeRefUser(app, "Ns", "Type", null);
			var nestedWithoutAnImplementation = new ExportedTypeUser(libMain, 0, "", "Nested", TypeAttributes.NestedPublic, null);
			var nestedExported = new ExportedTypeUser(libMain, 0, "", "Nested", TypeAttributes.NestedPublic, ExportedByTheMainModule);
			var nestedRef = new TypeRefUser(app, "", "Nested", FromAnotherAssembly);
			var scopeIgnored = new SigComparer(SigComparerOptions.DontCompareTypeScope);

			Assert.False(new SigComparer().Equals(withoutAnImplementation, ExportedByTheMainModule));
			Assert.False(new SigComparer().Equals(withoutAScope, ExportedByTheMainModule));
			Assert.True(scopeIgnored.Equals(withoutAnImplementation, ExportedByTheMainModule));
			Assert.True(scopeIgnored.Equals(withoutAnImplementation, FromAnotherAssembly));
			Assert.True(scopeIgnored.Equals(withoutAScope, ExportedByTheMainModule));
			Assert.False(scopeIgnored.Equals(nestedWithoutAnImplementation, nestedExported));
			Assert.False(scopeIgnored.Equals(nestedWithoutAnImplementation, nestedRef));
		}

		// A TypeRef without a scope that isn't in a module has no place, and an ExportedType whose implementation
		// is invalid (null) has none either: they're only equal to a type with their name if the scope isn't
		// compared
		[Fact]
		public void ReferencesWithoutAPlaceOnlyEqualTypesWithTheirNameIfTheScopeIsIgnored() {
			var type = AddTheType();
			var withoutAModule = new TypeRefUser(null, "Ns", "Type");
			var withoutAnImplementation = new ExportedTypeUser(libMain, 0, "Ns", "Type", TypeAttributes.Public, null);
			var scopeIgnored = new SigComparer(SigComparerOptions.DontCompareTypeScope);

			Assert.False(new SigComparer().Equals(type, withoutAModule));
			Assert.False(new SigComparer().Equals(withoutAModule, FromAnotherAssembly));
			Assert.False(new SigComparer().Equals(FromAnotherAssembly, withoutAModule));
			Assert.False(new SigComparer().Equals(withoutAModule, ExportedByTheMainModule));
			Assert.False(new SigComparer().Equals(FromTheMainModule, withoutAnImplementation));
			Assert.False(new SigComparer().Equals(FromAnotherAssembly, withoutAnImplementation));
			Assert.True(scopeIgnored.Equals(withoutAModule, FromAnotherAssembly));
			Assert.True(scopeIgnored.Equals(withoutAModule, ExportedByTheMainModule));
			Assert.True(scopeIgnored.Equals(FromTheMainModule, withoutAnImplementation));
			// A nested reference has its enclosing type as scope, so it's never equal to one without a place
			var nestedRef = new TypeRefUser(app, "", "Type", FromAnotherAssembly);
			var nestedExported = new ExportedTypeUser(libMain, 0, "", "Type", TypeAttributes.NestedPublic, ExportedByTheMainModule);
			Assert.False(scopeIgnored.Equals(withoutAModule, nestedRef));
			Assert.False(scopeIgnored.Equals(nestedRef, withoutAModule));
			Assert.False(scopeIgnored.Equals(withoutAModule, nestedExported));
		}

		// Two references that use the same scope / implementation object are in the same place
		[Fact]
		public void ReferencesWithTheSameScopeObjectAreEqual() {
			var lib = AssemblyReference("Lib");
			var file = new FileDefUser("Lib2.netmodule", FileAttributes.ContainsMetadata, null);

			AssertEqual(true, new ExportedTypeUser(facade, 0, "Ns", "Type", TypeAttributes.Public, lib), new ExportedTypeUser(app, 0, "Ns", "Type", TypeAttributes.Public, lib));
			AssertEqual(true, new ExportedTypeUser(libMain, 0, "Ns", "Type", TypeAttributes.Public, file), new ExportedTypeUser(libMain, 0, "Ns", "Type", TypeAttributes.Public, file));
			AssertEqual(true, new TypeRefUser(app, "Ns", "Type", lib), new ExportedTypeUser(app, 0, "Ns", "Type", TypeAttributes.Public, lib));
		}

		// A type that isn't in a module, or whose module isn't in an assembly, isn't in the place of a reference
		// to another module of an assembly
		[Fact]
		public void TypeWithoutAModuleOrAssemblyIsNotInAnotherModule() {
			var withoutAModule = new TypeDefUser("Ns", "Type");
			var moduleWithoutAnAssembly = new ModuleDefUser("Lib2.netmodule");
			var withoutAnAssembly = new TypeDefUser("Ns", "Type");
			moduleWithoutAnAssembly.Types.Add(withoutAnAssembly);

			Assert.False(new SigComparer().Equals(withoutAModule, FromTheMainModule));
			Assert.False(new SigComparer().Equals(withoutAnAssembly, FromTheMainModule));
			Assert.False(new SigComparer().Equals(withoutAModule, ExportedByTheMainModule));
			Assert.False(new SigComparer().Equals(withoutAnAssembly, ExportedByTheMainModule));
			Assert.True(new SigComparer().Equals(AddTheType(), FromTheMainModule));
		}

		// All corlib modules are the same module (unless MscorlibIsNotSpecial is set): a type of one corlib is
		// the type with its name in another corlib
		[Fact]
		public void TypesOfTwoCorLibsAreEqual() {
			ModuleDefUser CorLib(string name) {
				var module = new ModuleDefUser(name + ".dll");
				new AssemblyDefUser(name, new Version(4, 0, 0, 0)).Modules.Add(module);
				return module;
			}
			var mscorlib = CorLib("mscorlib");
			var coreLib = CorLib("System.Private.CoreLib");
			var type = new TypeDefUser("System", "Tuple");
			mscorlib.Types.Add(type);
			var typeInCoreLib = new TypeDefUser("System", "Tuple");
			coreLib.Types.Add(typeInCoreLib);
			var refInCoreLib = new TypeRefUser(coreLib, "System", "Tuple", coreLib);

			Assert.True(new SigComparer().Equals(type, typeInCoreLib));
			Assert.True(new SigComparer().Equals(type, refInCoreLib));
			Assert.False(new SigComparer(SigComparerOptions.MscorlibIsNotSpecial).Equals(type, typeInCoreLib));
			Assert.False(new SigComparer(SigComparerOptions.MscorlibIsNotSpecial).Equals(type, refInCoreLib));
			// Only if both are corlibs
			var other = CreateAssembly("Other");
			var typeInOther = new TypeDefUser("System", "Tuple");
			other.Types.Add(typeInOther);
			var refInOther = new TypeRefUser(other, "System", "Tuple", other);
			Assert.False(new SigComparer().Equals(type, typeInOther));
			Assert.False(new SigComparer().Equals(typeInOther, type));
			Assert.False(new SigComparer().Equals(type, refInOther));
			Assert.False(new SigComparer().Equals(refInOther, type));
			Assert.False(new SigComparer().Equals(refInCoreLib, refInOther));
			Assert.False(new SigComparer().Equals(refInOther, refInCoreLib));
			var refToCoreLib = new TypeRefUser(app, "System", "Tuple", AssemblyReference("mscorlib"));
			var refToOther = new TypeRefUser(app, "System", "Tuple", AssemblyReference("Other"));
			Assert.True(new SigComparer().Equals(refToCoreLib, new TypeRefUser(app, "System", "Tuple", AssemblyReference("System.Runtime"))));
			Assert.False(new SigComparer().Equals(refToCoreLib, refToOther));
			Assert.False(new SigComparer().Equals(refToOther, refToCoreLib));
			// A reflection type
			Assert.True(new SigComparer().Equals(new TypeRefUser(app, "System", "Object", AssemblyReference("mscorlib")), typeof(object)));
			Assert.False(new SigComparer().Equals(new TypeRefUser(app, "System", "Object", AssemblyReference("Other")), typeof(object)));
			Assert.False(new SigComparer().Equals(new TypeRefUser(app, "System", "Uri", AssemblyReference("mscorlib")), typeof(Uri)));
		}

		// Only the assembly names are compared unless the options say that the public key token, version or
		// culture are compared too. It's the same with a reflection assembly.
		[Fact]
		public void AssemblyVersionCultureAndPublicKeyTokenAreComparedIfTheOptionsSaySo() {
			var token = new PublicKeyToken("0123456789abcdef");
			TypeRef Reference(string name, Version version, string culture, PublicKeyToken? publicKeyToken) =>
				new TypeRefUser(app, "Ns", "Type", new AssemblyRefUser(name, version, publicKeyToken, culture));
			var reference = Reference("Lib", new Version(1, 0, 0, 0), "", token);
			var otherVersion = Reference("Lib", new Version(2, 0, 0, 0), "", token);
			var otherCulture = Reference("Lib", new Version(1, 0, 0, 0), "sv", token);
			var otherToken = Reference("Lib", new Version(1, 0, 0, 0), "", new PublicKeyToken("fedcba9876543210"));
			var options = new[] { SigComparerOptions.CompareAssemblyVersion, SigComparerOptions.CompareAssemblyLocale, SigComparerOptions.CompareAssemblyPublicKeyToken };
			var others = new[] { otherVersion, otherCulture, otherToken };
			var all = SigComparerOptions.CompareAssemblyVersion | SigComparerOptions.CompareAssemblyLocale | SigComparerOptions.CompareAssemblyPublicKeyToken;

			Assert.True(new SigComparer(all).Equals(reference, Reference("LIB", new Version(1, 0, 0, 0), "", token)));
			for (int i = 0; i < options.Length; i++) {
				Assert.True(new SigComparer().Equals(reference, others[i]));
				Assert.False(new SigComparer(options[i]).Equals(reference, others[i]));
				for (int j = 0; j < others.Length; j++) {
					if (i != j)
						Assert.True(new SigComparer(options[i]).Equals(reference, others[j]));
				}
			}

			var uri = typeof(Uri);
			var name = uri.Assembly.GetName();
			TypeRef ReflectionReference(Version version, string culture, PublicKeyToken? publicKeyToken) =>
				new TypeRefUser(app, uri.Namespace, uri.Name, new AssemblyRefUser(name.Name!, version, publicKeyToken, culture));
			var sameToken = new PublicKeyToken(name.GetPublicKeyToken());
			Assert.True(new SigComparer(all).Equals(ReflectionReference(name.Version!, "", sameToken), uri));
			Assert.True(new SigComparer().Equals(ReflectionReference(new Version(1, 2, 3, 4), "sv", token), uri));
			Assert.False(new SigComparer(SigComparerOptions.CompareAssemblyVersion).Equals(ReflectionReference(new Version(1, 2, 3, 4), "", sameToken), uri));
			Assert.False(new SigComparer(SigComparerOptions.CompareAssemblyLocale).Equals(ReflectionReference(name.Version!, "sv", sameToken), uri));
			Assert.False(new SigComparer(SigComparerOptions.CompareAssemblyPublicKeyToken).Equals(ReflectionReference(name.Version!, "", token), uri));
		}

		// A File row or a ModuleRef has a file name. A module's name in its metadata can differ from its file name,
		// eg. if the file was renamed, so the module's file name (from Location) is what they're compared with.
		[Fact]
		public void FileAndModuleRefAreComparedWithTheFileNameOfARenamedModule() {
			var main = new ModuleDefUser("Lib.dll");
			var renamed = new ModuleDefUser("Old.netmodule") { Location = Path.Combine(Path.GetTempPath(), "Lib2.netmodule") };
			var lib = new AssemblyDefUser("Lib", new Version(1, 0, 0, 0));
			lib.Modules.Add(main);
			lib.Modules.Add(renamed);
			var type = new TypeDefUser("Ns", "Type");
			renamed.Types.Add(type);

			var fromItsOwnModule = new TypeRefUser(renamed, "Ns", "Type", renamed);
			ExportedType Exported(string fileName) =>
				new ExportedTypeUser(main, 0, "Ns", "Type", TypeAttributes.Public, new FileDefUser(fileName, FileAttributes.ContainsMetadata, null));
			TypeRef FromTheMainModule(string fileName) => new TypeRefUser(main, "Ns", "Type", new ModuleRefUser(main, fileName));

			// Module vs File
			AssertEqual(true, fromItsOwnModule, Exported("Lib2.netmodule"));
			AssertEqual(false, fromItsOwnModule, Exported("Old.netmodule"));
			// Module vs ModuleRef
			AssertEqual(true, fromItsOwnModule, FromTheMainModule("Lib2.netmodule"));
			AssertEqual(false, fromItsOwnModule, FromTheMainModule("Old.netmodule"));
			Assert.True(new SigComparer().Equals(type, FromTheMainModule("Lib2.netmodule")));
			Assert.False(new SigComparer().Equals(type, FromTheMainModule("Old.netmodule")));
			// Two modules are still compared by their names in the metadata
			Assert.True(new SigComparer().Equals(fromItsOwnModule, new TypeRefUser(renamed, "Ns", "Type", renamed)));

			// The manifest module has no File row: a ModuleRef uses the name in its metadata, not its file name
			main.Location = Path.Combine(Path.GetTempPath(), "MainFile.dll");
			var inTheMainModule = new TypeRefUser(main, "Ns", "Type", main);
			AssertEqual(true, inTheMainModule, new TypeRefUser(renamed, "Ns", "Type", new ModuleRefUser(renamed, "Lib.dll")));
			AssertEqual(false, inTheMainModule, new TypeRefUser(renamed, "Ns", "Type", new ModuleRefUser(renamed, "MainFile.dll")));

			// Without a location, the module's name is its file name
			renamed.Location = null;
			AssertEqual(true, fromItsOwnModule, Exported("Old.netmodule"));
			AssertEqual(true, fromItsOwnModule, FromTheMainModule("Old.netmodule"));
			AssertEqual(false, fromItsOwnModule, FromTheMainModule("Lib2.netmodule"));
		}

		// A ModuleRef has a file name, so it's compared with a reflection module's file name (Module.Name) and
		// not with the name in its metadata (Module.ScopeName). The manifest module has no File row, so a ModuleRef
		// uses the name in its metadata, like .NET Framework.
		[Fact]
		public void ModuleRefIsComparedWithTheNameOfAReflectionModule() {
			using var dir = new TempDirectory();
			var asmName = "ScopeTest" + Guid.NewGuid().ToString("N");
			var mainFile = MultiModuleAssembly.Write(dir, asmName);
			var mainType = System.Reflection.Assembly.LoadFile(mainFile).GetType("Ns.Main", throwOnError: true)!;
			Assert.Equal("Main.dll", mainType.Module.Name);
			Assert.Equal("MainMeta.dll", mainType.Module.ScopeName);

			var refModule = new ModuleDefUser("Other.netmodule");
			new AssemblyDefUser(asmName, new Version(1, 0, 0, 0)).Modules.Add(refModule);
			TypeRef FromAModuleRef(string name, string typeName) => new TypeRefUser(refModule, "Ns", typeName, new ModuleRefUser(refModule, name));

			Assert.True(new SigComparer().Equals(FromAModuleRef("MainMeta.dll", "Main"), mainType));
			Assert.True(new SigComparer().Equals(FromAModuleRef("MAINMETA.DLL", "Main"), mainType));
			Assert.False(new SigComparer().Equals(FromAModuleRef("Main.dll", "Main"), mainType));
			// A module is compared with the name in the reflection module's metadata
			var module = new ModuleDefUser("MainMeta.dll");
			new AssemblyDefUser(asmName, new Version(1, 0, 0, 0)).Modules.Add(module);
			Assert.True(new SigComparer().Equals(new TypeRefUser(module, "Ns", "Main", module), mainType));

			// A module loaded from a byte array: the manifest module uses the name in its metadata too
			var typeFromBytes = System.Reflection.Assembly.Load(File.ReadAllBytes(mainFile)).GetType("Ns.Main", throwOnError: true)!;
			Assert.True(new SigComparer().Equals(FromAModuleRef("MainMeta.dll", "Main"), typeFromBytes));
			Assert.False(new SigComparer().Equals(FromAModuleRef("Main.dll", "Main"), typeFromBytes));

#if NETFRAMEWORK
			// Only .NET Framework and Mono load the other modules of an assembly
			var type = mainType.Assembly.GetType("Ns.Type", throwOnError: true)!;
			Assert.Equal("New.netmodule", type.Module.Name);
			Assert.Equal("Old.netmodule", type.Module.ScopeName);
			Assert.True(new SigComparer().Equals(FromAModuleRef("New.netmodule", "Type"), type));
			Assert.True(new SigComparer().Equals(FromAModuleRef("NEW.NETMODULE", "Type"), type));
			Assert.False(new SigComparer().Equals(FromAModuleRef("Old.netmodule", "Type"), type));
			// A File row has the file name
			ExportedType Exported(string fileName) =>
				new ExportedTypeUser(refModule, 0, "Ns", "Type", TypeAttributes.Public, new FileDefUser(fileName, FileAttributes.ContainsMetadata, null));
			Assert.True(new SigComparer().Equals(Exported("New.netmodule"), type));
			Assert.False(new SigComparer().Equals(Exported("Old.netmodule"), type));
#endif
		}
	}
}
