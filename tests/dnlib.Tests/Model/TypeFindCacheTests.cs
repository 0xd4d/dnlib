// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.Utils;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// <see cref="ModuleDef.Find(string, bool)"/> looks at every type until it finds the name. With
	/// <see cref="ModuleDef.EnableTypeDefFindCache"/>, the module remembers the names of the types it has seen
	/// so the next search is fast. The cache doesn't notice new, removed or renamed types: the caller must call
	/// <see cref="ModuleDef.ResetTypeDefFindCache"/>.
	/// </summary>
	public sealed class TypeFindCacheTests : IDisposable {
		readonly ModuleDefMD module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);

		public void Dispose() => module.Dispose();

		[Theory, InlineData(false), InlineData(true)]
		public void EveryTypeIsFoundByBothKindsOfNames(bool useCache) {
			module.EnableTypeDefFindCache = useCache;
			Assert.Equal(useCache, module.EnableTypeDefFindCache);
			var types = module.GetTypes().ToList();
			Assert.Contains(types, a => a.IsNested);

			// Twice: the second time, a cache has all the names
			for (int i = 0; i < 2; i++) {
				foreach (var type in types) {
					// A nested type is "Outer/Inner", and "Outer+Inner" as a reflection name
					Assert.Same(type, module.Find(type.FullName, isReflectionName: false));
					Assert.Same(type, module.Find(type.ReflectionFullName, isReflectionName: true));
				}
				Assert.Null(module.Find("No.Such.Type", isReflectionName: false));
				Assert.Null(module.Find("No.Such.Type", isReflectionName: true));
			}
		}

		[Fact]
		public void CacheMustBeResetAfterATypeIsRenamedOrAdded() {
			module.EnableTypeDefFindCache = true;
			var type = module.Find("Features.Program", isReflectionName: true)!;
			Assert.Null(module.Find("Features.Renamed", isReflectionName: true));

			type.Name = "Renamed";
			var added = new TypeDefUser("Features", "Added", module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(added);
			module.ResetTypeDefFindCache();

			Assert.True(module.EnableTypeDefFindCache);
			Assert.Same(type, module.Find("Features.Renamed", isReflectionName: true));
			Assert.Same(type, module.Find("Features.Renamed", isReflectionName: false));
			Assert.Null(module.Find("Features.Program", isReflectionName: true));
			Assert.Same(added, module.Find("Features.Added", isReflectionName: true));
		}

		[Fact]
		public void WithoutTheCacheChangesAreSeenAtOnce() {
			var type = module.Find("Features.Program", isReflectionName: true)!;

			type.Name = "Renamed";

			Assert.Same(type, module.Find("Features.Renamed", isReflectionName: true));
			Assert.Null(module.Find("Features.Program", isReflectionName: true));
		}

		// Turning the cache off and on forgets the names
		[Fact]
		public void DisablingTheCacheClearsIt() {
			module.EnableTypeDefFindCache = true;
			var type = module.Find("Features.Program", isReflectionName: true)!;
			type.Name = "Renamed";

			module.EnableTypeDefFindCache = false;
			module.EnableTypeDefFindCache = true;

			Assert.Null(module.Find("Features.Program", isReflectionName: true));
			Assert.Same(type, module.Find("Features.Renamed", isReflectionName: true));
		}

		// Finds the type like Find(TypeRef) should: the last type that SigComparer says is equal, and a type after its nested types
		static TypeDef? FindLastEqualType(ModuleDef module, TypeRef typeRef) =>
			AllTypesHelper.TypesReverse(module.Types).FirstOrDefault(a => new SigComparer(TypeDefFinder.TypeComparerOptions).Equals(a, typeRef));

		static TypeRef CreateTypeRef(ModuleDef module, TypeDef type) =>
			new TypeRefUser(module, type.Namespace, type.Name, type.DeclaringType is TypeDef declaringType ? CreateTypeRef(module, declaringType) : module);

		// The search by TypeRef without the cache only compares the names of most types. Many types have the same name (also
		// empty names, names of the global type and names of projected WinMD types), and types are renamed, removed and added
		// between the searches.
		[Fact]
		public void SearchByTypeRefFindsTheLastTypeThatIsEqual() {
			var names = new[] { "A", "B", "a", "", "<Module>", "DateTime", "DateTimeOffset", "Uri" };
			var namespaces = new[] { "", "N", "Windows.Foundation", "System" };
			int found = 0, foundNested = 0;
			for (int seed = 0; seed < 100; seed++) {
				var random = new Random(seed);
				string Pick(string[] values) => values[random.Next(values.Length)];
				ModuleDef module = new ModuleDefUser("Test.dll");
				var types = new List<TypeDef>();
				void Add() {
					var type = new TypeDefUser(Pick(namespaces), Pick(names));
					if (types.Count > 0 && random.Next(2) == 0)
						types[random.Next(types.Count)].NestedTypes.Add(type);
					else
						module.Types.Add(type);
					types.Add(type);
				}
				for (int i = random.Next(40); i >= 0; i--)
					Add();
				if (seed % 2 == 0) {
					// The types are then read when they're searched
					var stream = new MemoryStream();
					module.Write(stream, new ModuleWriterOptions(module) { Logger = DummyLogger.NoThrowInstance });
					module = ModuleDefMD.Load(stream.ToArray());
				}
				for (int i = 0; i < 200; i++) {
					TypeRef typeRef;
					if (random.Next(2) == 0)
						typeRef = CreateTypeRef(module, types[random.Next(types.Count)]);
					else {
						typeRef = new TypeRefUser(module, Pick(namespaces), Pick(names), module);
						if (random.Next(2) == 0)
							typeRef = new TypeRefUser(module, Pick(namespaces), Pick(names), typeRef);
					}

					var type = module.Find(typeRef);

					Assert.Same(FindLastEqualType(module, typeRef), type);
					found += type is null ? 0 : 1;
					foundNested += type?.DeclaringType is null ? 0 : 1;
					if (i % 20 == 19) {
						types = [.. module.GetTypes()];
						var changed = types[random.Next(types.Count)];
						if (random.Next(2) == 0)
							changed.Name = random.Next(4) == 0 ? null : Pick(names);
						else if (changed.DeclaringType is TypeDef declaringType)
							declaringType.NestedTypes.Remove(changed);
						else
							module.Types.Remove(changed);
						types = [.. module.GetTypes()];
						Add();
					}
				}
			}
			Assert.True(found > 5000 && foundNested > 2000, $"{found}, {foundNested}");
		}

		// A reference with more enclosing types than the fast search supports
		[Theory, InlineData(50), InlineData(51), InlineData(70)]
		public void DeeplyNestedTypeIsFoundByTypeRef(int levels) {
			var type = new TypeDefUser("", "A");
			module.Types.Add(type);
			TypeRef typeRef = new TypeRefUser(module, "", "A", module);
			for (int i = 1; i < levels; i++) {
				var nestedType = new TypeDefUser("", "A");
				type.NestedTypes.Add(nestedType);
				type = nestedType;
				typeRef = new TypeRefUser(module, "", "A", typeRef);
			}

			Assert.Same(type, module.Find(typeRef));
			Assert.Null(module.Find(new TypeRefUser(module, "", "A", typeRef)));
		}

		// Its nested types are read after the last type with the name was found and before the next one is searched
		sealed class TypeWithCallback : TypeDefUser {
			readonly Action callback;

			public TypeWithCallback(string name, Action callback) : base(name) {
				this.callback = callback;
				nestedTypes = null;
			}

			protected override void InitializeNestedTypes() {
				callback();
				base.InitializeNestedTypes();
			}
		}

		// Another thread can remove types during the search. It used to throw an ArgumentOutOfRangeException. A subclass can use
		// any list of types, and it can have null elements.
		[Theory, InlineData(false), InlineData(true)]
		public void TypesCanBeRemovedDuringASearchByTypeRef(bool lazyList) {
			IList<TypeDef> types = lazyList ? new LazyList<TypeDef>() : new List<TypeDef> { null! };
			var first = new TypeDefUser("A");
			var nested = new TypeDefUser("Nested");
			first.NestedTypes.Add(nested);
			types.Add(first);
			for (int i = 0; i < 10; i++)
				types.Add(new TypeDefUser("Other" + i));
			types.Add(new TypeWithCallback("A", () => {
				while (types[types.Count - 1] != first)
					types.RemoveAt(types.Count - 1);
			}));
			using var finder = new TypeDefFinder(types);

			Assert.Same(nested, finder.Find(new TypeRefUser(module, "", "Nested", new TypeRefUser(module, "", "A", module))));
			Assert.Same(first, types[types.Count - 1]);
		}
	}
}
