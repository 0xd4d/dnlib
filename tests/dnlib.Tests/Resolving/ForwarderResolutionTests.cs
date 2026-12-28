// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// A type can move to another assembly: the old assembly keeps an entry in its ExportedType table that says
	/// where the type is now (a "type forwarder"), and the new assembly can forward it again. A reference to the
	/// type in the old assembly must resolve to the type's definition. The tests create the assemblies in memory.
	/// </summary>
	public class ForwarderResolutionTests {
		// Finds the assemblies that a test has created, by their name
		sealed class CreatedAssemblyResolver : IAssemblyResolver {
			public readonly Dictionary<string, AssemblyDef> Assemblies = [];

			public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) =>
				assembly is not null && Assemblies.TryGetValue(assembly.Name, out var found) ? found : null;
		}

		readonly CreatedAssemblyResolver assemblyResolver = new();
		readonly ModuleContext context;

		public ForwarderResolutionTests() {
			context = new ModuleContext(assemblyResolver);
			context.Resolver = new Resolver(assemblyResolver);
		}

		ModuleDefUser CreateAssembly(string name) {
			var module = new ModuleDefUser(name + ".dll") { Context = context };
			var assembly = new AssemblyDefUser(name, new Version(1, 0, 0, 0));
			assembly.Modules.Add(module);
			assemblyResolver.Assemblies.Add(name, assembly);
			return module;
		}

		static TypeDefUser AddType(ModuleDef module, string name) {
			var type = new TypeDefUser("Ns", name, module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(type);
			return type;
		}

		static ExportedTypeUser AddForwarder(ModuleDef module, string typeName, string targetAssembly) {
			var forwarder = new ExportedTypeUser(module, 0, "Ns", typeName, TypeAttributes.Public | TypeAttributes.Forwarder, new AssemblyRefUser(targetAssembly, new Version(1, 0, 0, 0)));
			module.ExportedTypes.Add(forwarder);
			return forwarder;
		}

		// A reference from a new assembly "User" to a type in another assembly
		TypeRefUser CreateReference(string typeName, string assemblyName) {
			var user = assemblyResolver.Assemblies.TryGetValue("User", out var existing) ? existing.ManifestModule : CreateAssembly("User");
			return new TypeRefUser(user, "Ns", typeName, new AssemblyRefUser(assemblyName, new Version(1, 0, 0, 0)));
		}

		// The CLR (.NET 10 and 11) finds the forwarder and not the type, whatever the scope of the reference is. .NET 8 rejects
		// the file.
		// Fixed in this commit: the type was found if the scope is the module
		[Theory]
		[InlineData("module")]
		[InlineData("assembly")]
		[InlineData("none")]
		public void ForwarderIsFoundBeforeATypeWithTheSameName(string scope) {
			var moved = AddType(CreateAssembly("New"), "Moved");
			var module = CreateAssembly("Old");
			AddType(module, "Moved");
			AddForwarder(module, "Moved", "New");
			var other = AddType(module, "Other");
			IResolutionScope? resolutionScope = scope switch {
				"module" => module,
				"assembly" => new AssemblyRefUser("Old", new Version(1, 0, 0, 0)),
				_ => null,
			};

			Assert.Same(moved, new TypeRefUser(module, "Ns", "Moved", resolutionScope).Resolve());
			Assert.Same(other, new TypeRefUser(module, "Ns", "Other", resolutionScope).Resolve());
		}

		[Fact]
		public void ReferenceToAForwardedTypeResolvesToItsDefinition() {
			var moved = AddType(CreateAssembly("New"), "Moved");
			var forwarder = AddForwarder(CreateAssembly("Old"), "Moved", "New");

			Assert.Same(moved, CreateReference("Moved", "Old").Resolve());
			Assert.Same(moved, forwarder.Resolve());
			// The reference to the new assembly needs no forwarder
			Assert.Same(moved, CreateReference("Moved", "New").Resolve());
		}

		// Two types with the same full name: the namespace of one of them is a part of the other one's name. The CLR compares
		// the namespace and the name.
		// Fixed in this commit: ExportedType.Resolve() searched for the full name, both rows resolved to the same type
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ForwardersOfTypesWithTheSameFullNameResolveToTheirOwnType(bool forwardedTwice) {
			var module = CreateAssembly("New");
			var type1 = new TypeDefUser("A.B", "C", module.CorLibTypes.Object.TypeDefOrRef);
			var type2 = new TypeDefUser("A", "B.C", module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(type1);
			module.Types.Add(type2);
			Assert.Equal(type1.FullName, type2.FullName);
			static ExportedTypeUser[] AddForwarders(ModuleDef from, string targetAssembly) {
				var target = new AssemblyRefUser(targetAssembly, new Version(1, 0, 0, 0));
				var forwarder1 = new ExportedTypeUser(from, 0, "A.B", "C", TypeAttributes.Public | TypeAttributes.Forwarder, target);
				var forwarder2 = new ExportedTypeUser(from, 0, "A", "B.C", TypeAttributes.Public | TypeAttributes.Forwarder, target);
				from.ExportedTypes.Add(forwarder1);
				from.ExportedTypes.Add(forwarder2);
				return [forwarder1, forwarder2];
			}
			if (forwardedTwice)
				AddForwarders(CreateAssembly("Newer"), "New");

			var forwarders = AddForwarders(CreateAssembly("Old"), forwardedTwice ? "Newer" : "New");

			Assert.Same(type1, forwarders[0].Resolve());
			Assert.Same(type2, forwarders[1].Resolve());
			Assert.Same(type1, forwarders[0].ToTypeRef().Resolve());
			Assert.Same(type2, forwarders[1].ToTypeRef().Resolve());
		}

		[Fact]
		public void TypeThatWasForwardedTwiceResolves() {
			var moved = AddType(CreateAssembly("Newest"), "Moved");
			AddForwarder(CreateAssembly("Newer"), "Moved", "Newest");
			AddForwarder(CreateAssembly("Old"), "Moved", "Newer");

			Assert.Same(moved, CreateReference("Moved", "Old").Resolve());
			Assert.Same(moved, CreateReference("Moved", "Newer").Resolve());
		}

		// Fixed in this commit: if two forwarders have the name, the CLR uses the last one (the newest entry of its
		// type hash table, clsload.cpp), dnlib used the first one
		[Fact]
		public void LastForwarderIsUsedIfThereAreTwo() {
			AddType(CreateAssembly("First"), "Moved");
			var last = AddType(CreateAssembly("Last"), "Moved");
			var old = CreateAssembly("Old");
			AddForwarder(old, "Moved", "First");
			var lastForwarder = AddForwarder(old, "Moved", "Last");
			Assert.Same(last, CreateReference("Moved", "Old").Resolve());
			Assert.Same(last, lastForwarder.Resolve());
		}

		// The rows are searched for the type's simple name first
		[Theory]
		[InlineData("Ns", "Moved")]
		[InlineData("", "Moved")]
		[InlineData("Ns", "")]
		public void LastForwarderWithTheNameAndNamespaceIsUsed(string @namespace, string name) {
			var last = new TypeDefUser(@namespace, name);
			CreateAssembly("Last").Types.Add(last);
			CreateAssembly("First").Types.Add(new TypeDefUser(@namespace, name));
			CreateAssembly("Wrong").Types.Add(new TypeDefUser(@namespace, name));
			var old = CreateAssembly("Old");
			void Add(string rowNamespace, string rowName, string target) =>
				old.ExportedTypes.Add(new ExportedTypeUser(old, 0, rowNamespace, rowName, TypeAttributes.Forwarder, new AssemblyRefUser(target, new Version(1, 0, 0, 0))));
			Add(@namespace, name, "First");
			Add(@namespace, name, "Last");
			Add("Other", name, "Wrong");
			Add(@namespace, "Other", "Wrong");
			// A nested type with the same name
			old.ExportedTypes.Add(new ExportedTypeUser(old, 0, @namespace, name, TypeAttributes.NestedPublic, old.ExportedTypes[3]));

			var reference = new TypeRefUser(CreateAssembly("User"), @namespace, name, new AssemblyRefUser("Old", new Version(1, 0, 0, 0)));

			Assert.Same(last, reference.Resolve());
		}

		// Two enclosing types have a nested type with the same name
		[Fact]
		public void ForwarderOfANestedTypeIsFoundByItsEnclosingType() {
			var old = CreateAssembly("Old");
			var user = CreateAssembly("User");
			var nestedTypes = new List<TypeDef>();
			foreach (string name in new[] { "A", "B" }) {
				var type = AddType(CreateAssembly("New" + name), name);
				var nested = new TypeDefUser("", "Nested") { Attributes = TypeAttributes.NestedPublic };
				type.NestedTypes.Add(nested);
				nestedTypes.Add(nested);
				old.ExportedTypes.Add(new ExportedTypeUser(old, 0, "", "Nested", TypeAttributes.NestedPublic, AddForwarder(old, name, "New" + name)));
			}

			Assert.Same(nestedTypes[0], new TypeRefUser(user, "", "Nested", CreateReference("A", "Old")).Resolve());
			Assert.Same(nestedTypes[1], new TypeRefUser(user, "", "Nested", CreateReference("B", "Old")).Resolve());
		}

		// An edited table is searched again, also if the type cache is enabled
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ForwarderThatIsChangedAfterALookupIsFound(bool enableTypeDefFindCache) {
			var first = CreateAssembly("First");
			var last = CreateAssembly("Last");
			var firstType = AddType(first, "Moved");
			var lastType = AddType(last, "Moved");
			var renamedType = AddType(last, "Renamed");
			var created = CreateAssembly("Old");
			AddForwarder(created, "Moved", "First");
			AddForwarder(created, "Moved", "Last");
			var stream = new System.IO.MemoryStream();
			created.Write(stream);
			using var old = ModuleDefMD.Load(stream.ToArray(), context);
			old.EnableTypeDefFindCache = enableTypeDefFindCache;
			assemblyResolver.Assemblies["Old"] = old.Assembly!;
			var moved = CreateReference("Moved", "Old");
			var renamed = CreateReference("Renamed", "Old");
			Assert.Same(lastType, moved.Resolve());
			Assert.Null(renamed.Resolve());

			old.ExportedTypes[1].TypeName = "Renamed";
			Assert.Same(firstType, moved.Resolve());
			Assert.Same(renamedType, renamed.Resolve());

			old.ExportedTypes.RemoveAt(1);
			Assert.Null(renamed.Resolve());

			AddForwarder(old, "Moved", "Last");
			Assert.Same(lastType, moved.Resolve());

			old.ExportedTypes.Clear();
			Assert.Null(moved.Resolve());
		}

		sealed class ModuleWithOtherList : ModuleDefUser {
			public ModuleWithOtherList(IList<ExportedType> list) : base("Old.dll") => exportedTypes = list;
		}

		// A subclass can use any list, and it can have null elements
		[Fact]
		public void ForwarderInAListOfASubclassIsFound() {
			var moved = AddType(CreateAssembly("New"), "Moved");
			var list = new List<ExportedType> { null! };
			var old = new ModuleWithOtherList(list) { Context = context };
			var assembly = new AssemblyDefUser("Old", new Version(1, 0, 0, 0));
			assembly.Modules.Add(old);
			assemblyResolver.Assemblies.Add("Old", assembly);
			Assert.Null(CreateReference("Moved", "Old").Resolve());

			AddForwarder(old, "Moved", "New");
			list.Add(null!);

			Assert.Same(moved, CreateReference("Moved", "Old").Resolve());
			Assert.Null(CreateReference("Missing", "Old").Resolve());
		}

		// The CLR name of a WinMD type is compared, it can have another simple name (eg. Windows.Foundation.DateTime is
		// System.DateTimeOffset)
		[Fact]
		public void ForwarderOfEveryProjectedWinMDTypeIsFoundByItsClrName() {
			var windows = CreateAssembly("Windows");
			var old = CreateAssembly("Old");
			var windowsRef = new AssemblyRefUser("Windows", new Version(255, 255, 255, 255)) { ContentType = AssemblyAttributes.ContentType_WindowsRuntime };
			var projectedClasses = (System.Collections.IDictionary)typeof(WinMDHelpers).GetField("winMDToCLR", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
			var types = new List<TypeDef>();
			foreach (var key in projectedClasses.Keys) {
				string fullName = key.ToString()!;
				int dot = fullName.LastIndexOf('.');
				var row = new ExportedTypeUser(old, 0, fullName.Substring(0, dot), fullName.Substring(dot + 1), TypeAttributes.Public, windowsRef);
				old.ExportedTypes.Add(row);
				var clrType = WinMDHelpers.ToCLR(old, row)!;
				var type = new TypeDefUser(clrType.TypeNamespace, clrType.TypeName);
				windows.Types.Add(type);
				types.Add(type);
			}
			var user = CreateAssembly("User");

			Assert.NotEmpty(types);
			foreach (var type in types)
				Assert.Same(type, new TypeRefUser(user, type.Namespace, type.Name, new AssemblyRefUser("Old", new Version(1, 0, 0, 0))).Resolve());
		}

		// The other direction: the reference has the WinMD name and the row has the CLR name (if the resolver doesn't project it)
		[Fact]
		public void ForwarderWithTheClrNameIsFoundByAWinMDReference() {
			context.Resolver = new Resolver(assemblyResolver) { ProjectWinMDRefs = false };
			var type = new TypeDefUser("Windows.Foundation", "DateTime");
			CreateAssembly("New").Types.Add(type);
			var old = CreateAssembly("Old");
			old.ExportedTypes.Add(new ExportedTypeUser(old, 0, "System", "DateTimeOffset", TypeAttributes.Forwarder, new AssemblyRefUser("New", new Version(1, 0, 0, 0))));
			var winMDRef = new AssemblyRefUser("Old", new Version(1, 0, 0, 0)) { ContentType = AssemblyAttributes.ContentType_WindowsRuntime };

			Assert.Same(type, new TypeRefUser(CreateAssembly("User"), "Windows.Foundation", "DateTime", winMDRef).Resolve());
		}

		// Fixed in this commit: if an assembly has a type and a forwarder with the same name, the CLR uses the forwarder
		// (clsload.cpp adds the manifest module's types to its type hash table, then the ExportedType rows, and a lookup
		// returns the newest entry), dnlib used the type
		[Fact]
		public void ForwarderIsFoundBeforeADefinition() {
			var old = CreateAssembly("Old");
			var oldAssembly = old.Assembly!;
			var definition = AddType(old, "Moved");
			AddForwarder(old, "Moved", "New");
			var moved = AddType(CreateAssembly("New"), "Moved");

			Assert.Same(moved, CreateReference("Moved", "Old").Resolve());
			// The type isn't a type of the assembly, also when it's found by its name
			Assert.Null(oldAssembly.Find(CreateReference("Moved", "Old")));
			Assert.Null(oldAssembly.Find("Ns.Moved", isReflectionName: false));
			Assert.Null(oldAssembly.Find("Ns.Moved", isReflectionName: true));
			// A name with chars that are escaped in a reflection name
			AddType(old, "A,B");
			AddForwarder(old, "A,B", "New");
			Assert.Null(oldAssembly.Find("Ns.A\\,B", isReflectionName: true));
			Assert.Null(oldAssembly.Find("Ns.A,B", isReflectionName: false));
			// A type without a forwarder is found
			var stays = AddType(old, "Stays");
			Assert.Same(stays, CreateReference("Stays", "Old").Resolve());
			Assert.Same(stays, oldAssembly.Find("Ns.Stays", isReflectionName: true));
			Assert.NotNull(definition);
		}

		// Fixed in this commit: TypeNameParser finds a type of its module's assembly without checking all types if the
		// type cache is disabled, and that search didn't check the ExportedType rows, so the name was parsed as the
		// type with the cache disabled and as a reference to the forwarded type with it enabled
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void TypeNameOfAForwardedTypeIsNotParsedAsADefinitionWithTheSameName(bool enableTypeDefFindCache) {
			var created = CreateAssembly("Old");
			AddType(created, "Moved");
			AddForwarder(created, "Moved", "New");
			AddType(created, "Stays");
			var stream = new System.IO.MemoryStream();
			created.Write(stream);
			using var module = ModuleDefMD.Load(stream.ToArray(), context);
			module.EnableTypeDefFindCache = enableTypeDefFindCache;

			var moved = TypeNameParser.ParseReflection(module, "Ns.Moved, Old, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null", null);
			Assert.IsType<TypeRefUser>(moved);
			Assert.Null(module.Assembly!.Find((TypeRef)moved));
			var stays = TypeNameParser.ParseReflection(module, "Ns.Stays, Old, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null", null);
			Assert.Same(module.Find("Ns.Stays", isReflectionName: true), stays);
		}

		[Fact]
		public void NestedTypeOfAForwardedTypeResolves() {
			var moved = AddType(CreateAssembly("New"), "Moved");
			var nested = new TypeDefUser("", "Nested", moved.Module!.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.NestedPublic };
			moved.NestedTypes.Add(nested);
			var old = CreateAssembly("Old");
			var forwarder = AddForwarder(old, "Moved", "New");
			old.ExportedTypes.Add(new ExportedTypeUser(old, 0, "", "Nested", TypeAttributes.NestedPublic, forwarder));

			var reference = new TypeRefUser(CreateAssembly("User"), "", "Nested", CreateReference("Moved", "Old"));

			Assert.Same(nested, reference.Resolve());
		}

		// A tool (eg. ilasm) can write a forwarder of the enclosing type only. .NET and .NET Framework find the nested type by
		// its name (eg. Type.GetType()), Mono also finds it if it's a TypeRef.
		// Fixed in this commit: it wasn't found
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void NestedTypeWithoutAForwarderResolvesIfItsEnclosingTypeIsForwarded(bool forwardedTwice) {
			var moved = AddType(CreateAssembly("New"), "Moved");
			var nested = new TypeDefUser("", "Nested", moved.Module!.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.NestedPublic };
			moved.NestedTypes.Add(nested);
			var nested2 = new TypeDefUser("", "Nested2", moved.Module!.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.NestedPublic };
			nested.NestedTypes.Add(nested2);
			var first = CreateAssembly("Old");
			var forwarder = AddForwarder(first, "Moved", forwardedTwice ? "Newer" : "New");
			if (forwardedTwice)
				AddForwarder(CreateAssembly("Newer"), "Moved", "New");
			var user = CreateAssembly("User");

			var reference = new TypeRefUser(user, "", "Nested", CreateReference("Moved", "Old"));
			Assert.Same(nested, reference.Resolve());
			Assert.Same(nested2, new TypeRefUser(user, "", "Nested2", reference).Resolve());
			Assert.Null(new TypeRefUser(user, "", "Missing", CreateReference("Moved", "Old")).Resolve());
			Assert.Same(nested, ((TypeRef?)TypeNameParser.ParseReflection(user, "Ns.Moved+Nested, Old, Version=1.0.0.0", null))?.Resolve());
			// The nested type has a row, but maybe not in the next assembly
			Assert.Same(nested, new ExportedTypeUser(first, 0, "", "Nested", TypeAttributes.NestedPublic, forwarder).Resolve());
		}

		// The forwarder of the enclosing type can be a part of a cycle too
		[Fact]
		public void NestedTypeWithoutAForwarderInACycleOfForwardersDoesNotResolve() {
			AddForwarder(CreateAssembly("First"), "Moved", "Second");
			AddForwarder(CreateAssembly("Second"), "Moved", "First");

			Assert.Null(new TypeRefUser(CreateAssembly("User"), "", "Nested", CreateReference("Moved", "First")).Resolve());
		}

		[Fact]
		public void ForwarderToAnAssemblyThatIsNotFoundDoesNotResolve() {
			var forwarder = AddForwarder(CreateAssembly("Old"), "Moved", "Missing");

			Assert.Null(CreateReference("Moved", "Old").Resolve());
			Assert.Null(forwarder.Resolve());
		}

		[Fact]
		public void ForwarderToAnAssemblyThatDoesNotHaveTheTypeDoesNotResolve() {
			AddType(CreateAssembly("New"), "AnotherType");
			AddForwarder(CreateAssembly("Old"), "Moved", "New");

			Assert.Null(CreateReference("Moved", "Old").Resolve());
		}

		// Two assemblies that forward the type to each other: the resolver gives up
		[Fact]
		public void ForwardersThatFormACycleDoNotResolveAndDoNotHang() {
			AddForwarder(CreateAssembly("First"), "Moved", "Second");
			AddForwarder(CreateAssembly("Second"), "Moved", "First");
			AddForwarder(CreateAssembly("Self"), "Moved", "Self");

			Assert.Null(CreateReference("Moved", "First").Resolve());
			Assert.Null(CreateReference("Moved", "Self").Resolve());
		}

		// Returns a new assembly for each reference, like a resolver that doesn't cache
		sealed class NoCacheResolver : IAssemblyResolver {
			public readonly Dictionary<string, Func<AssemblyDef>> Creators = [];
			public int Calls;

			public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) {
				Calls++;
				return assembly is not null && Creators.TryGetValue(assembly.Name, out var create) ? create() : null;
			}
		}

		// Up to 1024 forwarders are followed, but a cycle is found long before that: each step searches all ExportedType
		// rows of an assembly
		[Theory]
		[InlineData(1, true)]
		[InlineData(2, true)]
		[InlineData(7, true)]
		[InlineData(1, false)]
		[InlineData(2, false)]
		[InlineData(7, false)]
		public void ACycleOfForwardersIsFoundQuickly(int length, bool cached) {
			var resolver = new NoCacheResolver();
			var context = new ModuleContext(resolver);
			context.Resolver = new Resolver(resolver);
			for (int i = 0; i < length; i++) {
				string name = "A" + i, next = "A" + (i + 1) % length;
				AssemblyDef Create() {
					var module = new ModuleDefUser(name + ".dll") { Context = context };
					var assembly = new AssemblyDefUser(name, new Version(1, 0, 0, 0));
					assembly.Modules.Add(module);
					AddForwarder(module, "Moved", next);
					return assembly;
				}
				var cachedAssembly = Create();
				resolver.Creators.Add(name, cached ? () => cachedAssembly : Create);
			}
			var user = new ModuleDefUser("User.dll") { Context = context };

			Assert.Null(new TypeRefUser(user, "Ns", "Moved", new AssemblyRefUser("A0", new Version(1, 0, 0, 0))).Resolve());

			Assert.InRange(resolver.Calls, 1, 3 * length + 2);

			// ExportedType.Resolve() follows the forwarders too: it stopped after 50, also if it wasn't a cycle
			resolver.Calls = 0;
			Assert.Null(new ExportedTypeUser(user, 0, "Ns", "Moved", TypeAttributes.Forwarder, new AssemblyRefUser("A0", new Version(1, 0, 0, 0))).Resolve());

			Assert.InRange(resolver.Calls, 1, 3 * length + 3);
		}

		sealed class OneAssemblyResolver : IAssemblyResolver {
			public AssemblyDef? Assembly;
			public int Calls;

			public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) {
				Calls++;
				return Assembly;
			}
		}

		// An ExportedType row without a valid Implementation has no assembly reference (null). If the resolver returns an
		// assembly for it, it can be a cycle too: it was only found after 1024 steps (found by the fuzzer).
		[Fact]
		public void ACycleOfForwardersWithoutAnAssemblyReferenceIsFoundQuickly() {
			var resolver = new OneAssemblyResolver();
			var context = new ModuleContext(resolver);
			context.Resolver = new Resolver(resolver);
			var module = new ModuleDefUser("A.dll") { Context = context };
			resolver.Assembly = new AssemblyDefUser("A", new Version(1, 0, 0, 0));
			resolver.Assembly.Modules.Add(module);
			var forwarder = new ExportedTypeUser(module, 0, "Ns", "Moved", TypeAttributes.Forwarder, null);
			module.ExportedTypes.Add(forwarder);
			Assert.Null(forwarder.DefinitionAssembly);

			Assert.Null(new TypeRefUser(module, "Ns", "Moved", new AssemblyRefUser("A", new Version(1, 0, 0, 0))).Resolve());

			Assert.InRange(resolver.Calls, 1, 5);

			resolver.Calls = 0;
			Assert.Null(forwarder.Resolve());
			Assert.InRange(resolver.Calls, 1, 5);
		}

		// A TypeRef and an ExportedType follow the same number of forwarders (1024, like the CLR)
		[Theory]
		[InlineData(51)]
		[InlineData(1000)]
		public void ALongChainOfForwardersResolves(int length) {
			var assemblies = new List<AssemblyDef>();
			var context = new ModuleContext(new VersionResolver(assemblies));
			context.Resolver = new Resolver(context.AssemblyResolver);
			for (int i = 0; i <= length; i++) {
				var module = new ModuleDefUser("A.dll") { Context = context };
				var assembly = new AssemblyDefUser("A", new Version(i, 0, 0, 0));
				assembly.Modules.Add(module);
				assemblies.Add(assembly);
				if (i < length)
					module.ExportedTypes.Add(new ExportedTypeUser(module, 0, "Ns", "Moved", TypeAttributes.Forwarder, new AssemblyRefUser("A", new Version(i + 1, 0, 0, 0))));
				else
					AddType(module, "Moved");
			}
			var type = assemblies[length].ManifestModule!.Find("Ns.Moved", isReflectionName: true)!;
			var user = new ModuleDefUser("User.dll") { Context = context };

			Assert.Same(type, new TypeRefUser(user, "Ns", "Moved", new AssemblyRefUser("A", new Version(0, 0, 0, 0))).Resolve());
			Assert.Same(type, assemblies[0].ManifestModule!.ExportedTypes[0].Resolve());
		}

		// The same assembly name with another version isn't a cycle
		[Fact]
		public void AForwarderToAnotherVersionOfTheAssemblyIsNotACycle() {
			var assemblies = new List<AssemblyDef>();
			var resolver = new VersionResolver(assemblies);
			var context = new ModuleContext(resolver);
			context.Resolver = new Resolver(resolver);
			for (int i = 0; i < 10; i++) {
				var module = new ModuleDefUser("A.dll") { Context = context };
				var assembly = new AssemblyDefUser("A", new Version(i, 0, 0, 0));
				assembly.Modules.Add(module);
				assemblies.Add(assembly);
				if (i < 9)
					module.ExportedTypes.Add(new ExportedTypeUser(module, 0, "Ns", "Moved", TypeAttributes.Forwarder, new AssemblyRefUser("A", new Version(i + 1, 0, 0, 0))));
				else
					AddType(module, "Moved");
			}
			var user = new ModuleDefUser("User.dll") { Context = context };

			var type = new TypeRefUser(user, "Ns", "Moved", new AssemblyRefUser("A", new Version(0, 0, 0, 0))).Resolve();

			Assert.Same(assemblies[9], type?.Module?.Assembly);
		}

		sealed class VersionResolver : IAssemblyResolver {
			readonly List<AssemblyDef> assemblies;
			public VersionResolver(List<AssemblyDef> assemblies) => this.assemblies = assemblies;
			public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) => assemblies.Find(a => a.Version == assembly?.Version);
		}

		// A global method or field of another module of the assembly is referenced through a ModuleRef
		[Fact]
		public void MemberReferenceInAModuleRefResolvesToTheGlobalMemberOfThatModule() {
			var manifestModule = CreateAssembly("Asm");
			var otherModule = new ModuleDefUser("other.netmodule") { Context = context };
			manifestModule.Assembly!.Modules.Add(otherModule);
			static MethodDefUser AddGlobalMethod(ModuleDef module) {
				var method = new MethodDefUser("Global", MethodSig.CreateStatic(module.CorLibTypes.Void), MethodAttributes.Static | MethodAttributes.Public);
				module.GlobalType!.Methods.Add(method);
				return method;
			}
			var ownMethod = AddGlobalMethod(manifestModule);
			var otherMethod = AddGlobalMethod(otherModule);
			var signature = MethodSig.CreateStatic(manifestModule.CorLibTypes.Void);

			var toOwnModule = new MemberRefUser(manifestModule, "Global", signature, new ModuleRefUser(manifestModule, "Asm.dll"));
			var toOtherModule = new MemberRefUser(manifestModule, "Global", signature, new ModuleRefUser(manifestModule, "other.netmodule"));
			var toMissingModule = new MemberRefUser(manifestModule, "Global", signature, new ModuleRefUser(manifestModule, "missing.netmodule"));
			// A call of a method with a variable number of arguments references the method itself
			var toMethod = new MemberRefUser(manifestModule, "Global", signature, ownMethod);

			Assert.Same(ownMethod, toOwnModule.ResolveMethod());
			Assert.Same(otherMethod, toOtherModule.ResolveMethod());
			Assert.Null(toMissingModule.ResolveMethod());
			Assert.Same(ownMethod, toMethod.ResolveMethod());
		}

		[Fact]
		public void TypeReferenceInAModuleRefResolvesToTheTypeOfThatModule() {
			var manifestModule = CreateAssembly("Asm");
			var type = AddType(manifestModule, "InManifestModule");

			Assert.Same(type, new TypeRefUser(manifestModule, "Ns", "InManifestModule", new ModuleRefUser(manifestModule, "Asm.dll")).Resolve());
			Assert.Null(new TypeRefUser(manifestModule, "Ns", "InManifestModule", new ModuleRefUser(manifestModule, "missing.netmodule")).Resolve());
		}
	}
}
