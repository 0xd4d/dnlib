// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using dnlib.DotNet;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// A module that was read from a file can find one of its types by name without looking at all its types
	/// (<see cref="ModuleDefMD.FindTypeDefFast"/>, used eg. for the type names in custom attributes). It uses the
	/// names in the file, so it only returns a type that still has that name and is still where it was. If it
	/// finds nothing, the caller does the normal search.
	/// </summary>
	public sealed class FastTypeLookupTests : IDisposable {
		const string Source = @"
namespace Ns {
	public class Outer {
		public class First { public class Inner { } }
		public class Second { public class Inner { public class Deepest { } } }
	}
	public class Other { }
}";
		static readonly byte[] image = CSharpCompiler.Compile(Source).Image;
		readonly ModuleDefMD module = ModuleDefMD.Load(image);

		public void Dispose() => module.Dispose();

		// A reference to a type of the module: "Ns.Outer", "Second", "Inner" is Ns.Outer+Second+Inner
		TypeRef Reference(string fullName, params string[] nestedNames) {
			int dot = fullName.LastIndexOf('.');
			TypeRef reference = new TypeRefUser(module, fullName.Substring(0, dot), fullName.Substring(dot + 1), module);
			foreach (var name in nestedNames)
				reference = new TypeRefUser(module, string.Empty, name, reference);
			return reference;
		}

		TypeDef Find(string reflectionName) => module.Find(reflectionName, isReflectionName: true)!;

		// Found by mutation testing: without an assembly, it's a type of this module
		[Fact]
		public void TypeOfTheModuleIsFoundWithAndWithoutItsAssembly() {
			Assert.Same(Find("Ns.Other"), module.FindTypeDefFast(Reference("Ns.Other"), null));
			Assert.Same(Find("Ns.Other"), module.FindTypeDefFast(Reference("Ns.Other"), module.Assembly));
			Assert.Null(module.FindTypeDefFast(Reference("Ns.DoesNotExist"), null));
			Assert.Null(module.FindTypeDefFast(null, null));
		}

		// Found by mutation testing: the type must be in the assembly that is searched
		[Fact]
		public void TypeIsNotFoundInAnotherAssembly() {
			var otherAssembly = new AssemblyDefUser("OtherAssembly", new Version(1, 0, 0, 0));
			otherAssembly.Modules.Add(new ModuleDefUser("OtherAssembly.dll"));

			Assert.Null(module.FindTypeDefFast(Reference("Ns.Other"), otherAssembly));
		}

		// Found by mutation testing: the first nested type of a type, and nested types with the same name in
		// two types
		[Fact]
		public void NestedTypesAreFound() {
			Assert.Same(Find("Ns.Outer+First"), module.FindTypeDefFast(Reference("Ns.Outer", "First"), module.Assembly));
			Assert.Same(Find("Ns.Outer+First+Inner"), module.FindTypeDefFast(Reference("Ns.Outer", "First", "Inner"), module.Assembly));
			Assert.Same(Find("Ns.Outer+Second+Inner"), module.FindTypeDefFast(Reference("Ns.Outer", "Second", "Inner"), module.Assembly));
			Assert.Same(Find("Ns.Outer+Second+Inner+Deepest"), module.FindTypeDefFast(Reference("Ns.Outer", "Second", "Inner", "Deepest"), module.Assembly));
			Assert.Null(module.FindTypeDefFast(Reference("Ns.Outer", "First", "Inner", "Deepest"), module.Assembly));
			Assert.Null(module.FindTypeDefFast(Reference("Ns.Outer", "Inner"), module.Assembly));
		}

		// Found by mutation testing: the type that has the name in the file was renamed, so no type has the name
		[Fact]
		public void RenamedTypeIsNotFoundByItsOldName() {
			Find("Ns.Other").Name = "Renamed";

			Assert.Null(module.FindTypeDefFast(Reference("Ns.Other"), module.Assembly));
			Assert.Null(module.Find(Reference("Ns.Other")));
			Assert.NotNull(module.Find(Reference("Ns.Renamed")));
		}

		// Found by mutation testing: a type that was moved to another module isn't a type of this module anymore
		[Fact]
		public void TypeThatWasMovedToAnotherModuleIsNotFound() {
			var other = Find("Ns.Other");
			var otherModule = new ModuleDefUser("OtherModule.netmodule");
			module.Assembly!.Modules.Add(otherModule);
			module.Types.Remove(other);
			otherModule.Types.Add(other);

			Assert.Null(module.FindTypeDefFast(Reference("Ns.Other"), null));
			// But it's still a type of the assembly
			Assert.Same(other, module.FindTypeDefFast(Reference("Ns.Other"), module.Assembly));
		}

		// Found by mutation testing: a type that is now a nested type isn't found by its old name
		[Fact]
		public void TypeThatWasMovedIntoAnotherTypeIsNotFound() {
			var other = Find("Ns.Other");
			module.Types.Remove(other);
			Find("Ns.Outer").NestedTypes.Add(other);

			Assert.Null(module.FindTypeDefFast(Reference("Ns.Other"), module.Assembly));
		}

		// Found by mutation testing: the fast search finds a type in up to 50 types (the type and the types it's
		// nested in), the normal search finds the others
		[Fact]
		public void TypeThatIsNestedMoreThan50LevelsDeepIsOnlyFoundByTheNormalSearch() {
			var created = new ModuleDefUser("Deep.dll");
			new AssemblyDefUser("Deep", new Version(1, 0, 0, 0)).Modules.Add(created);
			var type = new TypeDefUser("Ns", "Level1", created.CorLibTypes.Object.TypeDefOrRef);
			created.Types.Add(type);
			for (int level = 2; level <= 51; level++) {
				var nested = new TypeDefUser(string.Empty, "Level" + level, created.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.NestedPublic };
				type.NestedTypes.Add(nested);
				type = nested;
			}
			var stream = new MemoryStream();
			created.Write(stream);

			using (var deep = ModuleDefMD.Load(stream.ToArray())) {
				TypeRef reference = new TypeRefUser(deep, "Ns", "Level1", deep);
				for (int level = 2; level <= 50; level++)
					reference = new TypeRefUser(deep, string.Empty, "Level" + level, reference);
				var level50 = deep.FindTypeDefFast(reference, deep.Assembly);
				Assert.Equal("Level50", level50!.Name);
				Assert.Same(level50, deep.Find(reference));

				reference = new TypeRefUser(deep, string.Empty, "Level51", reference);
				Assert.Null(deep.FindTypeDefFast(reference, deep.Assembly));
				Assert.Equal("Level51", deep.Find(reference)!.Name);
			}
		}
	}
}
