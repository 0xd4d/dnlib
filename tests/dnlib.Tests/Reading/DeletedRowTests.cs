// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;
using FieldAttributes = dnlib.DotNet.FieldAttributes;
using MethodAttributes = dnlib.DotNet.MethodAttributes;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// Edit-and-continue metadata (<c>#-</c>) can't remove a row, so a deleted type or member keeps its row and
	/// gets a name that starts with <c>_Deleted</c>. A flag in the header of the tables says that there are
	/// such rows. The CLR and dnlib then skip them when the types and the members of a type are listed.
	/// Members also need the RTSpecialName flag to be deleted.
	///
	/// The tests rename things with dnlib, and write uncompressed metadata with the flag.
	/// </summary>
	public class DeletedRowTests {
		const string Source = @"
public class Kept {
	public int KeptField;
	public int _DeletedField;
	public int _DeletedFieldWithoutTheFlag;
	public void KeptMethod() { }
	public void _DeletedMethod() { }
	public void _DeletedMethodWithoutTheFlag() { }
}
public class _DeletedType { }
";

		static byte[] CreateImage(bool hasDeletedRows, Action<TypeDef>? changeKeptType = null) {
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image)) {
				var kept = module.Find("Kept", isReflectionName: true)!;
				kept.FindField("_DeletedField")!.Attributes |= FieldAttributes.RTSpecialName;
				kept.FindMethod("_DeletedMethod")!.Attributes |= MethodAttributes.RTSpecialName;
				changeKeptType?.Invoke(kept);

				var options = new ModuleWriterOptions(module);
				options.MetadataOptions.TablesHeapOptions.UseENC = true;
				options.MetadataOptions.TablesHeapOptions.HasDeletedRows = hasDeletedRows;
				var stream = new MemoryStream();
				module.Write(stream, options);
				return stream.ToArray();
			}
		}

		static string[] GetTypeNames(ModuleDef module) => module.Types.Select(a => a.Name.String).ToArray();
		static string[] GetFieldNames(ModuleDef module) => module.Find("Kept", isReflectionName: true)!.Fields.Select(a => a.Name.String).ToArray();
		static string[] GetMethodNames(ModuleDef module) => module.Find("Kept", isReflectionName: true)!.Methods.Select(a => a.Name.String).ToArray();

		[Fact]
		public void DeletedTypesAndMembersAreNotInTheLists() {
			using (var module = ModuleDefMD.Load(CreateImage(hasDeletedRows: true))) {
				Assert.False(module.Metadata.IsCompressed);
				Assert.True(module.TablesStream.HasDelete);

				// With .NET Framework references, the compiler adds types for attributes it needs
				Assert.Contains("Kept", GetTypeNames(module));
				Assert.DoesNotContain("_DeletedType", GetTypeNames(module));
				Assert.Equal(new[] { "KeptField", "_DeletedFieldWithoutTheFlag" }, GetFieldNames(module));
				Assert.Equal(new[] { "KeptMethod", "_DeletedMethodWithoutTheFlag", ".ctor" }, GetMethodNames(module));
			}
		}

		// Events and properties are deleted like methods (the name and RTSpecialName), and an exported type only by
		// its name: the CLR ignores the flag of an exported type
		[Fact]
		public void DeletedEventsPropertiesAndExportedTypesAreNotInTheLists() {
			var image = CreateImage(hasDeletedRows: true, kept => {
				var module = kept.Module!;
				var handler = module.CorLibTypes.GetTypeRef("System", "EventHandler");
				kept.Events.Add(new EventDefUser("KeptEvent", handler));
				kept.Events.Add(new EventDefUser("_DeletedEvent", handler, dnlib.DotNet.EventAttributes.RTSpecialName));
				kept.Events.Add(new EventDefUser("_DeletedEventWithoutTheFlag", handler));
				var propertySig = PropertySig.CreateInstance(module.CorLibTypes.Int32);
				kept.Properties.Add(new PropertyDefUser("KeptProperty", propertySig));
				kept.Properties.Add(new PropertyDefUser("_DeletedProperty", propertySig, dnlib.DotNet.PropertyAttributes.RTSpecialName));
				kept.Properties.Add(new PropertyDefUser("_DeletedPropertyWithoutTheFlag", propertySig));
				var other = new AssemblyRefUser("Other", new Version(1, 0, 0, 0));
				module.ExportedTypes.Add(new ExportedTypeUser(module, 0, "Ns", "KeptExported", dnlib.DotNet.TypeAttributes.Public, other));
				module.ExportedTypes.Add(new ExportedTypeUser(module, 0, "Ns", "_DeletedExported", dnlib.DotNet.TypeAttributes.Public, other));
			});

			using (var module = ModuleDefMD.Load(image)) {
				var kept = module.Find("Kept", isReflectionName: true)!;
				Assert.Equal(new[] { "KeptEvent", "_DeletedEventWithoutTheFlag" }, kept.Events.Select(a => a.Name.String));
				Assert.Equal(new[] { "KeptProperty", "_DeletedPropertyWithoutTheFlag" }, kept.Properties.Select(a => a.Name.String));
				Assert.Equal(new[] { "KeptExported" }, module.ExportedTypes.Select(a => a.TypeName.String));
			}
		}

		// Found by mutation testing: the last row of the ExportedType table was only tested as a deleted row
		[Fact]
		public void LastExportedTypeIsInTheListIfItIsNotDeleted() {
			var image = CreateImage(hasDeletedRows: true, kept => {
				var module = kept.Module!;
				var other = new AssemblyRefUser("Other", new Version(1, 0, 0, 0));
				module.ExportedTypes.Add(new ExportedTypeUser(module, 0, "Ns", "_DeletedExported", dnlib.DotNet.TypeAttributes.Public, other));
				module.ExportedTypes.Add(new ExportedTypeUser(module, 0, "Ns", "LastExported", dnlib.DotNet.TypeAttributes.Public, other));
			});

			using (var module = ModuleDefMD.Load(image)) {
				Assert.Equal(2U, module.TablesStream.ExportedTypeTable.Rows);
				Assert.Equal(new[] { "LastExported" }, module.ExportedTypes.Select(a => a.TypeName.String));
			}
		}

		// The Field table has the rows 1 f1, 2 f2, 3 s1, 4 s2 but the class Second is written first, so there's a
		// FieldPtr table: its rows 1-2 are the fields of Second (Field rows 3-4) and its rows 3-4 the fields of
		// First (Field rows 1-2). The field f1 (Field row 1) is renamed to a deleted field.
		static byte[] CreateImageWithFieldPtrTableAndDeletedField() {
			const string source = @"
public class First { public int f1, f2; }
public class Second { public int s1, s2; }
";
			// The compiler can add types with fields (attributes that the target framework doesn't have)
			var withoutOtherTypes = new MemoryStream();
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile(source).Image)) {
				foreach (var type in module.Types.Where(a => !a.IsGlobalModuleType && a.Name != "First" && a.Name != "Second").ToArray())
					module.Types.Remove(type);
				module.CustomAttributes.Clear();
				module.Write(withoutOtherTypes);
			}
			using (var module = ModuleDefMD.Load(withoutOtherTypes.ToArray())) {
				var first = module.Find("First", isReflectionName: true)!;
				var second = module.Find("Second", isReflectionName: true)!;
				Assert.Equal(new uint[] { 1, 2, 3, 4 }, first.Fields.Concat(second.Fields).Select(a => a.Rid));
				module.Types.Remove(second);
				module.Types.Insert(1, second);
				var deleted = first.FindField("f1")!;
				deleted.Name = "_Deleted";
				deleted.Attributes |= FieldAttributes.SpecialName | FieldAttributes.RTSpecialName;

				var options = new ModuleWriterOptions(module);
				options.MetadataOptions.Flags |= MetadataFlags.PreserveFieldRids;
				options.MetadataOptions.TablesHeapOptions.UseENC = true;
				options.MetadataOptions.TablesHeapOptions.HasDeletedRows = true;
				var stream = new MemoryStream();
				module.Write(stream, options);
				return stream.ToArray();
			}
		}

		static string GetFieldNames(ModuleDef module, string typeName) =>
			string.Join(" ", module.Find(typeName, isReflectionName: true)!.Fields.Select(a => a.Name.String));

		// Found by mutation testing: if there's a FieldPtr table, the CLR doesn't look at the Field row that the
		// FieldPtr row points to when it checks whether a field is deleted. It looks at the Field row with the number
		// of the FieldPtr row. Here that's the first field of the other class. Mono looks at the field itself.
		[Fact]
		public void DeletedFieldCheckWithAFieldPtrTable() {
			var image = CreateImageWithFieldPtrTableAndDeletedField();

			using (var module = ModuleDefMD.Load(image)) {
				var tables = module.TablesStream;
				Assert.Equal(new uint[] { 3, 4, 1, 2 }, Enumerable.Range(1, 4).Select(a => { Assert.True(tables.TryReadFieldPtrRow((uint)a, out var row)); return row.Field; }));
				Assert.Equal("s2", GetFieldNames(module, "Second"));
				Assert.Equal("_Deleted f2", GetFieldNames(module, "First"));
			}
			using (var module = ModuleDefMD.Load(image, new ModuleCreationOptions(CLRRuntimeReaderKind.Mono))) {
				Assert.Equal("s1 s2", GetFieldNames(module, "Second"));
				Assert.Equal("f2", GetFieldNames(module, "First"));
			}

			// The runtime skips the same field. Only up to .NET 11: .NET 12 no longer skips deleted members at all
			// (dotnet/runtime PR 137789, which isn't in .NET 10 or 11), so it has all fields of both classes.
			if (!TestRuntime.IsMono && Environment.Version.Major < 12) {
				using (var loaded = new LoadedAssembly(image)) {
					const BindingFlags declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
					Assert.Equal(new[] { "s2" }, loaded.Assembly.GetType("Second", throwOnError: true)!.GetFields(declared).Select(a => a.Name));
					Assert.Equal(new[] { "_Deleted", "f2" }, loaded.Assembly.GetType("First", throwOnError: true)!.GetFields(declared).Select(a => a.Name).OrderBy(a => a, StringComparer.Ordinal));
				}
			}
		}

		// The rows are still there and can be read by their tokens
		[Fact]
		public void DeletedRowsAreStillResolvedByToken() {
			using (var module = ModuleDefMD.Load(CreateImage(hasDeletedRows: true))) {
				Assert.Contains(Enumerable.Range(1, (int)module.TablesStream.TypeDefTable.Rows), rid => module.ResolveTypeDef((uint)rid)!.Name == "_DeletedType");
				Assert.Contains(Enumerable.Range(1, (int)module.TablesStream.FieldTable.Rows), rid => module.ResolveField((uint)rid)!.Name == "_DeletedField");
			}
		}

		// AUD-14: the NestedClass row number was checked instead of the nested type, so the row with the same number as
		// a deleted type was skipped (In2 became a top-level type), and a deleted nested type was a nested type.
		// The CLR's GetTypes() and lookups by name also skip a deleted nested type.
		[Fact]
		public void NestedTypesWithDeletedTypes() {
			// TypeDef rids: 1 <Module>, 2 _DeletedType, 3 Outer, 4 In1, 5 In2, 6 _DeletedNested, 7 _DeletedOuter, 8 Inner.
			// NestedClass rows: 1 In1, 2 In2, 3 _DeletedNested, 4 Inner.
			var module = new ModuleDefUser("Test.dll", Guid.NewGuid(), AssemblyRefUser.CreateMscorlibReferenceCLR40());
			new AssemblyDefUser("Test").Modules.Add(module);
			TypeDef Create(string name) => new TypeDefUser("", name, module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(Create("_DeletedType"));
			var outer = Create("Outer");
			module.Types.Add(outer);
			foreach (var name in new[] { "In1", "In2", "_DeletedNested" })
				outer.NestedTypes.Add(Create(name));
			var deletedOuter = Create("_DeletedOuter");
			module.Types.Add(deletedOuter);
			deletedOuter.NestedTypes.Add(Create("Inner"));
			var options = new ModuleWriterOptions(module);
			options.MetadataOptions.Flags |= MetadataFlags.PreserveRids;
			options.MetadataOptions.TablesHeapOptions.UseENC = true;
			options.MetadataOptions.TablesHeapOptions.HasDeletedRows = true;
			var stream = new MemoryStream();
			module.Write(stream, options);

			using (var read = ModuleDefMD.Load(stream.ToArray())) {
				Assert.Equal(4U, read.TablesStream.NestedClassTable.Rows);
				Assert.Equal(new[] { "<Module>", "Outer" }, GetTypeNames(read));
				var readOuter = read.Types[1];
				Assert.Equal(new[] { "In1", "In2" }, readOuter.NestedTypes.Select(a => a.Name.String));
				Assert.All(readOuter.NestedTypes, a => Assert.Same(readOuter, a.DeclaringType));
				// The rows can still be read by their tokens
				var deletedNested = read.ResolveTypeDef(6)!;
				Assert.Equal("_DeletedNested", deletedNested.Name);
				Assert.Same(readOuter, deletedNested.DeclaringType);
				// A type nested in a deleted type stays nested in it (dnlib only: .NET 10 doesn't load such a file)
				var inner = read.ResolveTypeDef(8)!;
				Assert.Equal("_DeletedOuter", inner.DeclaringType!.Name);
				Assert.Equal(new[] { "Inner" }, inner.DeclaringType.NestedTypes.Select(a => a.Name.String));
			}
		}

		// The fast search by name (used when the type cache isn't enabled) found a deleted type, the normal search
		// didn't.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void DeletedTypeIsNotFoundByItsReflectionName(bool enableTypeDefFindCache) {
			using (var module = ModuleDefMD.Load(CreateImage(hasDeletedRows: true))) {
				module.EnableTypeDefFindCache = enableTypeDefFindCache;
				var assemblyName = module.Assembly!.FullName;

				Assert.Same(module.Find("Kept", isReflectionName: true), TypeNameParser.ParseReflection(module, "Kept, " + assemblyName, null));
				Assert.Null(module.Find("_DeletedType", isReflectionName: true));
				Assert.False(TypeNameParser.ParseReflection(module, "_DeletedType, " + assemblyName, null) is TypeDef);
			}
		}

		// AUD-18: the name was compared with the current culture, which ignores some characters (eg. a soft hyphen),
		// so a type whose name doesn't start with _Deleted was deleted. The CLR compares the bytes.
		[Fact]
		public void DeletedNameIsComparedOrdinally() {
			const string name = "_\u00ADDeletedType";
			var image = CreateImage(hasDeletedRows: true, kept => kept.Module!.Find("_DeletedType", isReflectionName: true)!.Name = name);

			using (var module = ModuleDefMD.Load(image))
				Assert.Contains(name, GetTypeNames(module));
			if (!TestRuntime.IsMono) {
				using (var loaded = new LoadedAssembly(image))
					Assert.Contains(name, loaded.Assembly.GetTypes().Select(a => a.Name));
			}
		}

		[Fact]
		public void NothingIsDeletedIfTheHeaderFlagIsNotSet() {
			using (var module = ModuleDefMD.Load(CreateImage(hasDeletedRows: false))) {
				Assert.False(module.TablesStream.HasDelete);

				Assert.Contains("_DeletedType", GetTypeNames(module));
				Assert.Contains("_DeletedField", GetFieldNames(module));
				Assert.Contains("_DeletedMethod", GetMethodNames(module));
			}
		}

		// Mono doesn't use the header flag. It only skips a field whose name is exactly _Deleted and that has
		// the SpecialName and RTSpecialName flags.
		[Fact]
		public void MonoOnlyDeletesFieldsThatAreNamedDeleted() {
			var image = CreateImage(hasDeletedRows: false, kept => {
				var field = kept.FindField("KeptField")!;
				field.Name = "_Deleted";
				field.Attributes |= FieldAttributes.SpecialName | FieldAttributes.RTSpecialName;
			});

			using (var module = ModuleDefMD.Load(image, new ModuleCreationOptions(CLRRuntimeReaderKind.Mono))) {
				Assert.Contains("_DeletedType", GetTypeNames(module));
				Assert.Equal(new[] { "_DeletedField", "_DeletedFieldWithoutTheFlag" }, GetFieldNames(module));
				Assert.Contains("_DeletedMethod", GetMethodNames(module));
			}
		}

		// .NET 12 removed the special case for these names
		[Theory]
		[InlineData(CLRRuntimeReaderKind.CLR)]
		[InlineData(CLRRuntimeReaderKind.Mono)]
		public void DeletedRowsAreInTheListsIfTheyShouldBeShown(CLRRuntimeReaderKind runtime) {
			var image = CreateImage(hasDeletedRows: true);
			var options = new ModuleCreationOptions(runtime) { MetadataReaderOptions = MetadataReaderOptions.ShowDeletedRows };
			using (var expected = ModuleDefMD.Load(CreateImage(hasDeletedRows: false)))
			using (var module = ModuleDefMD.Load(image, options)) {
				Assert.Contains("_DeletedType", GetTypeNames(module));
				Assert.Contains("_DeletedMethod", GetMethodNames(module));
				Assert.Equal(GetTypeNames(expected), GetTypeNames(module));
				Assert.Equal(GetFieldNames(expected), GetFieldNames(module));
				Assert.Equal(GetMethodNames(expected), GetMethodNames(module));
			}
		}

		// What the runtime that runs the tests does with the same file
		[Fact]
		public void RuntimeSkipsTheSameRows() {
			Assert.SkipWhen(TestRuntime.IsMono, "Mono has other rules, see MonoOnlyDeletesFieldsThatAreNamedDeleted");
			using (var loaded = new LoadedAssembly(CreateImage(hasDeletedRows: true))) {
				var kept = loaded.Assembly.GetType("Kept", throwOnError: true)!;
				const BindingFlags declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

				Assert.Equal(new[] { "KeptField", "_DeletedFieldWithoutTheFlag" }, kept.GetFields(declared).Select(a => a.Name).OrderBy(a => a, StringComparer.Ordinal));
				Assert.Equal(new[] { "KeptMethod", "_DeletedMethodWithoutTheFlag" }, kept.GetMethods(declared).Select(a => a.Name).OrderBy(a => a, StringComparer.Ordinal));
				Assert.DoesNotContain("_DeletedType", loaded.Assembly.GetTypes().Select(a => a.Name));
			}
		}
	}
}
