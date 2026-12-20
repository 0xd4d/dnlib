// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// <see cref="ModuleDef.GetTypes()"/> returns a type and then its nested types. <see cref="ModuleDef.Find(string, bool)"/>
	/// searches the same types from the end (<c>AllTypesHelper.TypesReverse</c>) since the CLR uses the last type if
	/// several have the same name.
	/// </summary>
	public class AllTypesHelperTests {
		const string Source = @"
namespace Ns {
	public class A {
		public class B {
			public class C { }
		}
		public class D { }
	}
	public class E {
		public class F { }
	}
	public class G { }
}";

		static string Names(IEnumerable<TypeDef> types) => string.Join(",", types.Select(a => a.Name.String));

		[Fact]
		public void TypesReturnsATypeBeforeItsNestedTypesAndTypesReverseTheOtherWayAround() {
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image)) {
				var types = module.Types.Where(a => a.IsGlobalModuleType || a.Namespace == "Ns").ToList();
				Assert.Equal("<Module>,A,B,C,D,E,F,G", Names(AllTypesHelper.Types(types)));
				Assert.Equal("G,F,E,D,C,B,A,<Module>", Names(AllTypesHelper.TypesReverse(types)));
				Assert.Equal(module.GetTypes().Reverse(), AllTypesHelper.TypesReverse(module.Types));
				var a = module.Find("Ns.A", isReflectionName: false)!;
				Assert.Equal("B,C,D", Names(a.GetTypes()));
				Assert.Equal("D,C,B", Names(AllTypesHelper.TypesReverse(a.NestedTypes)));
			}
		}

		[Fact]
		public void EmptyList() {
			Assert.Empty(AllTypesHelper.Types(new List<TypeDef>()));
			Assert.Empty(AllTypesHelper.TypesReverse(new List<TypeDef>()));
		}

		// More nested types than the depth where the walk starts to check for a cycle
		[Fact]
		public void DeeplyNestedTypes() {
			var module = new ModuleDefUser("deep.dll");
			var outer = new TypeDefUser("Ns", "T0");
			module.Types.Add(outer);
			var all = new List<TypeDef> { outer };
			for (int i = 1; i <= 200; i++) {
				var nested = new TypeDefUser("T" + i);
				all[all.Count - 1].NestedTypes.Add(nested);
				all.Add(nested);
				// A type without nested types at every level too
				all[all.Count - 2].NestedTypes.Add(new TypeDefUser("Leaf" + i));
			}
			var types = module.GetTypes().ToList();
			// <Module>, T0, T1 .. T200 and Leaf1 .. Leaf200
			Assert.Equal(402, types.Count);
			Assert.Equal(types.Count, types.Distinct().Count());
			Assert.Equal(types.AsEnumerable().Reverse(), AllTypesHelper.TypesReverse(module.Types));
			// Full names stop at 100 nested types, so look up one that isn't that deep
			Assert.Same(all[50], module.Find("Ns.T0/" + string.Join("/", Enumerable.Range(1, 50).Select(a => "T" + a)), isReflectionName: false));
		}

		// Every type deeper than 64 used to search all the types on the stack, which took seconds for this chain
		[Fact]
		public void LongChainOfNestedTypes() {
			const int count = 100000;
			var module = new ModuleDefUser("chain.dll");
			TypeDef type = new TypeDefUser("Ns", "T0");
			module.Types.Add(type);
			var all = new List<TypeDef> { module.GlobalTypeOrThrow, type };
			for (int i = 1; i < count; i++) {
				var nested = new TypeDefUser("T" + i.ToString(CultureInfo.InvariantCulture));
				type.NestedTypes.Add(nested);
				all.Add(nested);
				type = nested;
			}
			Assert.Equal(all, module.GetTypes());
			all.Reverse();
			Assert.Equal(all, AllTypesHelper.TypesReverse(module.Types));
		}

		// A corrupt file can have a nested type that's its own declaring type. It's not one of the module's types,
		// but its GetTypes() must end.
		[Fact]
		public void TypeThatIsNestedInItself() {
			byte[] image;
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class Outer { public class Inner { } }").Image)) {
				var stream = new MemoryStream();
				module.Write(stream);
				image = stream.ToArray();
			}
			var patcher = new MetadataPatcher(image);
			uint inner = patcher.FindRow(Table.TypeDef, "Name", "Inner");
			uint nestedClassRow = Enumerable.Range(1, (int)patcher.GetRowCount(Table.NestedClass)).Select(a => (uint)a).Single(a => patcher.GetCell(Table.NestedClass, a, "NestedClass") == inner);
			patcher.SetCell(Table.NestedClass, nestedClassRow, "EnclosingClass", inner);
			using (var module = ModuleDefMD.Load(patcher.ToArray())) {
				Assert.DoesNotContain(module.GetTypes(), a => a.Name == "Inner");
				Assert.DoesNotContain(AllTypesHelper.TypesReverse(module.Types), a => a.Name == "Inner");
				var type = module.ResolveTypeDef(inner)!;
				Assert.Same(type, Assert.Single(type.NestedTypes));
				var types = type.GetTypes().ToList();
				Assert.NotEmpty(types);
				Assert.All(types, a => Assert.Same(type, a));
				var reverse = AllTypesHelper.TypesReverse(type.NestedTypes).ToList();
				Assert.NotEmpty(reverse);
				Assert.All(reverse, a => Assert.Same(type, a));
			}
		}

		// A type added to a list while the types are enumerated is returned or not, but the walk doesn't break
		[Fact]
		public void TypeAddedDuringTheWalk() {
			var module = new ModuleDefUser("add.dll");
			module.Types.Add(new TypeDefUser("Ns", "A"));
			module.Types.Add(new TypeDefUser("Ns", "B"));
			var seen = new List<string>();
			foreach (var type in module.GetTypes()) {
				seen.Add(type.Name);
				if (type.Name == "A") {
					type.NestedTypes.Add(new TypeDefUser("AddedNested"));
					module.Types.Add(new TypeDefUser("Ns", "AddedTopLevel"));
				}
			}
			Assert.Equal("<Module>,A,B", string.Join(",", seen));
			Assert.Equal("<Module>,A,AddedNested,B,AddedTopLevel", Names(module.GetTypes()));
		}

		// Types that code adds, with the same name: Find() returns the last one in GetTypes() order, like the CLR
		// does with the rows of a file
		[Theory, InlineData(false), InlineData(true)]
		public void FindReturnsTheLastTypeWithTheName(bool useCache) {
			var module = new ModuleDefUser("dup.dll");
			var types = Enumerable.Range(1, 3).Select(a => new TypeDefUser("Ns", "T")).ToArray();
			var outers = Enumerable.Range(1, 2).Select(a => new TypeDefUser("Ns", "Outer")).ToArray();
			module.Types.Add(types[0]);
			module.Types.Add(outers[0]);
			module.Types.Add(types[1]);
			module.Types.Add(types[2]);
			module.Types.Add(outers[1]);
			var nested = Enumerable.Range(1, 2).Select(a => new TypeDefUser("N")).ToArray();
			outers[0].NestedTypes.Add(nested[0]);
			outers[0].NestedTypes.Add(nested[1]);
			// Only in the first Outer: a search of all types finds it there
			var onlyInFirst = new TypeDefUser("OnlyInFirst");
			outers[0].NestedTypes.Add(onlyInFirst);
			module.EnableTypeDefFindCache = useCache;

			Assert.Same(types[2], module.Find("Ns.T", isReflectionName: false));
			Assert.Same(types[2], module.Find("Ns.T", isReflectionName: true));
			Assert.Same(types[2], module.Find(new TypeRefUser(module, "Ns", "T")));
			Assert.Same(outers[1], module.Find("Ns.Outer", isReflectionName: false));
			Assert.Same(nested[1], module.Find("Ns.Outer/N", isReflectionName: false));
			Assert.Same(nested[1], module.Find("Ns.Outer+N", isReflectionName: true));
			Assert.Same(nested[1], module.Find(new TypeRefUser(module, string.Empty, "N", new TypeRefUser(module, "Ns", "Outer"))));
			Assert.Same(onlyInFirst, module.Find("Ns.Outer/OnlyInFirst", isReflectionName: false));
		}

		// A type that code adds with the name of one of the module's types: a type name with the assembly (eg. a
		// custom attribute's typeof()) finds the same type as Find(), the added one, with and without the cache.
		// Without the cache, the type name parser can't use its fast search, which only knows the original types.
		[Theory, InlineData(false), InlineData(true)]
		public void TypeNameFindsTheTypeThatCodeAddedWithTheNameOfAnOriginalType(bool useCache) {
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image)) {
				module.EnableTypeDefFindCache = useCache;
				var original = module.Find("Ns.G", isReflectionName: true)!;
				string withAssembly = "Ns.G, " + module.Assembly!.FullName;
				Assert.Same(original, TypeNameParser.ParseReflection(module, withAssembly, null));

				var added = new TypeDefUser("Ns", "G");
				module.Types.Add(added);
				module.ResetTypeDefFindCache();
				Assert.Same(added, module.Find("Ns.G", isReflectionName: true));
				Assert.Same(added, TypeNameParser.ParseReflection(module, withAssembly, null));
				Assert.Same(added, module.Find(new TypeRefUser(module, "Ns", "G")));
			}
		}
	}
}
