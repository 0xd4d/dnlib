// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.IO;
using dnlib.TestUtils;
using dnlib.TestUtils.Dumping;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// Some tables are sorted by the row that their rows belong to (eg. the Constant table by the field,
	/// parameter or property that has the constant), so a reader finds a row with a binary search. In
	/// "uncompressed" metadata (the <c>#-</c> stream, see <see cref="UncompressedMetadataTests"/>) a table doesn't
	/// have to be sorted: the tables header has a bit for every table that says if it is. The tests reverse the
	/// rows of a table and clear its bit.
	/// </summary>
	public class UnsortedTableTests {
		static byte[] ValidImage => Fixtures.Fixtures.Features.Image;

		// The tables that are sorted in a normal file (the test input has no DeclSecurity rows)
		public static TheoryData<Table> SortedTables => new TheoryData<Table> {
			Table.InterfaceImpl, Table.Constant, Table.CustomAttribute, Table.FieldMarshal, Table.ClassLayout,
			Table.FieldLayout, Table.MethodSemantics, Table.MethodImpl, Table.ImplMap, Table.FieldRVA,
			Table.NestedClass, Table.GenericParam, Table.GenericParamConstraint,
		};

		// The same without GenericParam: other rows have the numbers of its rows (the constraints and the custom
		// attributes of a generic parameter), so the rows can't be moved without changing the module
		public static TheoryData<Table> TablesWhoseRowsCanBeMoved {
			get {
				var tables = new TheoryData<Table>();
				foreach (var table in SortedTables.Select(a => a.Data).Where(a => a != Table.GenericParam))
					tables.Add(table);
				return tables;
			}
		}

		static byte[] UncompressedImage => new MetadataPatcher(ValidImage).RenameStream("#~", "#-").ToArray();

		// Clears the bit of a table in the header of the tables stream that says that the table is sorted
		static byte[] ClearSortedBit(byte[] image, Table table) {
			var patcher = new MetadataPatcher(image);
			// The header is 24 bytes, the last 8 are the bits of the sorted tables
			long sortedBitsOffset = patcher.GetStreamFileOffset("#-") + 16;
			ulong sortedBits = LittleEndian.ToUInt64(image, (int)sortedBitsOffset);
			Assert.True((sortedBits & (1UL << (int)table)) != 0, $"{table} isn't a sorted table");
			sortedBits &= ~(1UL << (int)table);
			return patcher.SetBytes(sortedBitsOffset, LittleEndian.GetBytes(sortedBits)).ToArray();
		}

		static byte[] CreateImageWithReversedTable(Table table) => ClearSortedBit(ReverseRows(UncompressedImage, table), table);

		// Writes the rows of a table in the opposite order
		static byte[] ReverseRows(byte[] image, Table table) {
			var original = new MetadataPatcher(image);
			var patcher = new MetadataPatcher(image);
			uint rows = original.GetRowCount(table);
			Assert.True(rows >= 2, $"The test input has no {table} rows to reverse");
			foreach (var column in original.GetColumnNames(table)) {
				for (uint rid = 1; rid <= rows; rid++)
					patcher.SetCell(table, rid, column, original.GetCell(table, rows + 1 - rid, column));
			}
			return patcher.ToArray();
		}

		// The reader can't use a binary search anymore, but it finds the same rows
		[Theory, MemberData(nameof(SortedTables))]
		public void TableThatIsNotMarkedAsSortedIsRead(Table table) {
			var image = ClearSortedBit(UncompressedImage, table);

			using (var module = ModuleDefMD.Load(image)) {
				Assert.False(module.TablesStream.IsSorted(module.TablesStream.Get(table)!));
				using (var original = ModuleDefMD.Load(ValidImage))
					ModuleComparer.AssertEqual(original, module);
			}
			if (!TestRuntime.IsMono)
				Assert.Equal(0, AssemblyRunner.RunEntryPoint(image));
		}

		// Found by mutation testing: a table that isn't marked as sorted and has no rows. Nothing has a row in it.
		// MethodSemantics has the methods of the properties and events, and the class has none.
		[Fact]
		public void TableWithoutRowsThatIsNotMarkedAsSortedIsRead() {
			var compiled = CSharpCompiler.Compile("public class C { public void M() { } }").Image;
			var image = ClearSortedBit(new MetadataPatcher(compiled).RenameStream("#~", "#-").ToArray(), Table.MethodSemantics);

			using (var module = ModuleDefMD.Load(image)) {
				var table = module.TablesStream.MethodSemanticsTable;
				Assert.Equal(0U, table.Rows);
				Assert.False(module.TablesStream.IsSorted(table));
				Assert.Equal(0, module.Metadata.GetMethodSemanticsRidList(Table.Property, 1).Count);
				Assert.Equal(0, module.Metadata.GetMethodSemanticsRidList(Table.Event, 1).Count);
				Assert.Equal("M", module.Find("C", isReflectionName: true)!.Methods.Single(a => !a.IsConstructor).Name);
			}
		}

		// Mono ignores the bits: it always does a binary search. dnlib can read a file like Mono does, and finds
		// the same rows if the table is in fact sorted.
		[Theory, MemberData(nameof(SortedTables))]
		public void TableThatIsNotMarkedAsSortedIsReadLikeMonoReadsIt(Table table) {
			var image = ClearSortedBit(UncompressedImage, table);

			using (var module = ModuleDefMD.Load(image, new ModuleCreationOptions { Runtime = CLRRuntimeReaderKind.Mono }))
			using (var original = ModuleDefMD.Load(ValidImage, new ModuleCreationOptions { Runtime = CLRRuntimeReaderKind.Mono }))
				ModuleComparer.AssertEqual(original, module);
		}

		// A binary search in a table that isn't sorted doesn't find every row: the module isn't the same, but
		// reading everything works
		[Theory, MemberData(nameof(TablesWhoseRowsCanBeMoved))]
		public void TableWithItsRowsInTheOppositeOrderCanBeReadLikeMonoReadsIt(Table table) {
			var image = CreateImageWithReversedTable(table);

			using (var module = ModuleDefMD.Load(image, new ModuleCreationOptions { Runtime = CLRRuntimeReaderKind.Mono }))
				Assert.NotEmpty(ModuleDumper.Dump(module));
		}

		// The lines of a module's dump in alphabetical order
		static string[] GetSortedDumpLines(ModuleDef module) {
			var lines = ModuleDumper.Dump(module).Split('\n');
			Array.Sort(lines, StringComparer.Ordinal);
			return lines;
		}

		// It's the same module, but the interfaces, custom attributes, nested types etc of a type are in the
		// order of their rows, which is now the opposite order: the dumps have the same lines in another order.
		[Theory, MemberData(nameof(TablesWhoseRowsCanBeMoved))]
		public void TableWithItsRowsInTheOppositeOrderIsRead(Table table) {
			var image = CreateImageWithReversedTable(table);

			using (var module = ModuleDefMD.Load(image))
			using (var original = ModuleDefMD.Load(ValidImage))
				Assert.Equal(GetSortedDumpLines(original), GetSortedDumpLines(module));
		}

		// The CLR reads such a file too
		[Theory, MemberData(nameof(TablesWhoseRowsCanBeMoved))]
		public void ProgramWithATableInTheOppositeOrderRuns(Table table) {
			Assert.SkipWhen(TestRuntime.IsMono, "Mono doesn't support unsorted tables");

			Assert.Equal(0, AssemblyRunner.RunEntryPoint(CreateImageWithReversedTable(table)));
		}

		// A class with 'count' constants: Constants.C0 = 100, C1 = 101, ...
		static byte[] CompileConstants(int count) {
			var fields = string.Join(" ", Enumerable.Range(0, count).Select(i => $"public const int C{i} = {100 + i};"));
			return CSharpCompiler.Compile("public class Constants { " + fields + " }").Image;
		}

		// An unsorted table can have two rows for the same owner, here two values of the constant C0: its own row
		// (the first one) and the row of the last constant. The CLR uses the first one if the table has less than
		// 25 rows. With more rows it creates a hash table, and finds the last one. The runtime's reflection tells
		// the tests which one it is.
		[Theory]
		[InlineData(24, 100)]
		[InlineData(25, 124)]
		[InlineData(60, 159)]
		public void RowThatTheClrFindsIsUsedIfTwoRowsHaveTheSameOwner(int constantCount, int expectedValue) {
			var image = new MetadataPatcher(CompileConstants(constantCount)).RenameStream("#~", "#-").ToArray();
			var patcher = new MetadataPatcher(image);
			Assert.Equal((uint)constantCount, patcher.GetRowCount(Table.Constant));
			patcher.SetCell(Table.Constant, (uint)constantCount, "Parent", patcher.GetCell(Table.Constant, 1, "Parent"));
			image = ClearSortedBit(patcher.ToArray(), Table.Constant);

			using (var module = ModuleDefMD.Load(image)) {
				var constants = module.Find("Constants", isReflectionName: true)!;
				Assert.Equal(expectedValue, constants.FindField("C0")!.Constant!.Value);
				Assert.Equal(101, constants.FindField("C1")!.Constant!.Value);
				// Its row is now a row of C0
				Assert.Null(constants.FindField("C" + (constantCount - 1))!.Constant);
			}

			if (!TestRuntime.IsMono) {
				using (var loaded = new LoadedAssembly(image))
					Assert.Equal(expectedValue, loaded.Assembly.GetType("Constants")!.GetField("C0")!.GetRawConstantValue());
			}
		}

		static int[] GetGenericParameterCounts(byte[] image) {
			using (var module = ModuleDefMD.Load(image))
				return module.Types.Where(a => a.Name.StartsWith("G")).OrderBy(a => a.Name.String, StringComparer.Ordinal).Select(a => a.GenericParameters.Count).ToArray();
		}

		// Found by mutation testing: if the header says that a table is sorted, the reader believes it and does a
		// binary search, also in uncompressed metadata. Here the GenericParam table has its 7 rows in the opposite
		// order: the search only finds the row in the middle. Without the bit all rows are found.
		[Fact]
		public void TableThatIsMarkedAsSortedIsSearchedWithABinarySearch() {
			var source = string.Join(" ", Enumerable.Range(1, 7).Select(i => $"public class G{i}<T> {{ }}"));
			var image = new MetadataPatcher(CSharpCompiler.Compile(source).Image).RenameStream("#~", "#-").ToArray();
			Assert.Equal(7U, new MetadataPatcher(image).GetRowCount(Table.GenericParam));
			image = ReverseRows(image, Table.GenericParam);

			Assert.Equal(new[] { 0, 0, 0, 1, 0, 0, 0 }, GetGenericParameterCounts(image));
			Assert.Equal(new[] { 1, 1, 1, 1, 1, 1, 1 }, GetGenericParameterCounts(ClearSortedBit(image, Table.GenericParam)));
		}

		// Found by mutation testing: the hash table with the last matching row is only used for some tables (see
		// RowThatTheClrFindsIsUsedIfTwoRowsHaveTheSameOwner), not for the NestedClass table. If a nested type has two
		// rows, the first one is used, with any number of rows. Here the type N0 has its own row (it's nested in
		// Outer) and the last row of the table, which says that it's nested in Other.
		[Theory]
		[InlineData(24)]
		[InlineData(25)]
		[InlineData(60)]
		public void FirstRowIsUsedIfANestedTypeHasTwoRowsInAnUnsortedTable(int rowCount) {
			var nestedTypes = string.Join(" ", Enumerable.Range(0, rowCount - 1).Select(i => $"public class N{i} {{ }}"));
			var compiled = CSharpCompiler.Compile("public class Outer { " + nestedTypes + " } public class Other { public class Last { } }").Image;
			var patcher = new MetadataPatcher(new MetadataPatcher(compiled).RenameStream("#~", "#-").ToArray());
			uint rows = patcher.GetRowCount(Table.NestedClass);
			Assert.Equal((uint)rowCount, rows);
			uint n0 = patcher.FindRow(Table.TypeDef, "Name", "N0");
			Assert.Equal(patcher.FindRow(Table.TypeDef, "Name", "Last"), patcher.GetCell(Table.NestedClass, rows, "NestedClass"));
			Assert.Equal(n0, patcher.GetCell(Table.NestedClass, 1, "NestedClass"));
			patcher.SetCell(Table.NestedClass, rows, "NestedClass", n0);
			var image = ClearSortedBit(patcher.ToArray(), Table.NestedClass);

			using (var module = ModuleDefMD.Load(image))
				Assert.Equal("Outer", module.ResolveTypeDef(n0)!.DeclaringType!.Name);

			if (!TestRuntime.IsMono) {
				using (var loaded = new LoadedAssembly(image))
					Assert.Equal("Outer", loaded.Assembly.GetType("Outer+N0", throwOnError: true)!.DeclaringType!.Name);
			}
		}

		// Found by mutation testing: the owner of a constant is a row number and a tag that says which table it is
		// (0-2: Field, Param, Property). A row with the tag 3 is the constant of nothing, and the other rows of the
		// unsorted table are still found.
		[Fact]
		public void ConstantRowWhoseOwnerHasAnInvalidTagIsNotUsed() {
			var patcher = new MetadataPatcher(new MetadataPatcher(CompileConstants(3)).RenameStream("#~", "#-").ToArray());
			uint parent = patcher.GetCell(Table.Constant, 3, "Parent");
			Assert.Equal(0U, parent & 3);
			patcher.SetCell(Table.Constant, 3, "Parent", parent | 3);
			var image = ClearSortedBit(patcher.ToArray(), Table.Constant);

			using (var module = ModuleDefMD.Load(image)) {
				var constants = module.Find("Constants", isReflectionName: true)!;
				Assert.Equal(100, constants.FindField("C0")!.Constant!.Value);
				Assert.Equal(101, constants.FindField("C1")!.Constant!.Value);
				Assert.Null(constants.FindField("C2")!.Constant);
			}

			if (!TestRuntime.IsMono) {
				using (var loaded = new LoadedAssembly(image))
					Assert.Equal(101, loaded.Assembly.GetType("Constants")!.GetField("C1")!.GetRawConstantValue());
			}
		}

		const string BigColumnsSource = @"
using System.Runtime.InteropServices;
[StructLayout(LayoutKind.Explicit)]
public struct Layout {
	[FieldOffset(4)] public int F4;
	[FieldOffset(8)] public int F8;
}
public class Constants {
	public const int C0 = 100;
	public const int C1 = 101;
	public const int C2 = 102;
}
";

		// Uncompressed metadata with a #JTD stream: every row number in the tables is 4 bytes
		static byte[] CreateImageWithBigColumns(string source, Action<ModuleDefMD>? changeOrder = null) {
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile(source).Image)) {
				var options = new ModuleWriterOptions(module);
				if (changeOrder is not null) {
					// The rows stay where they are, so the writer creates the pointer tables
					changeOrder(module);
					options.MetadataOptions.Flags |= MetadataFlags.PreserveRids;
				}
				options.MetadataOptions.TablesHeapOptions.UseENC = true;
				options.MetadataOptions.TablesHeapOptions.ForceBigColumns = true;
				options.MetadataOptions.CustomHeaps.Add(new DataReaderHeap("#JTD", ByteArrayDataReaderFactory.CreateReader(new byte[4])));
				var stream = new MemoryStream();
				module.Write(stream, options);
				return stream.ToArray();
			}
		}

		// The first row of a table with a certain value in a column
		static uint FindRow(MetadataPatcher patcher, Table table, string column, uint value) {
			for (uint rid = 1; rid <= patcher.GetRowCount(table); rid++) {
				if (patcher.GetCell(table, rid, column) == value)
					return rid;
			}
			throw new ArgumentException($"No {table} row has {column} == {value}");
		}

		const string HighBitsSource = @"
public interface IFace { }
public class Base { }
public class Outer { public class Nested { } }
public class Derived : Base, IFace {
	public int Property { get { return 5; } }
	public static void Method(int first, string second) { }
}
";

		// The CLR ORs a row number and the bits of the table: a row number whose high bits are bits of the table that
		// it references is the same token, eg. 0x02000004 is TypeDef 4. dnlib had no base type, no nested type, no
		// parameters, ... Only 4-byte columns can have such a value.
		[Theory]
		[InlineData("nothing")]
		[InlineData("TypeDef.Extends")]
		[InlineData("TypeDef.MethodList")]
		[InlineData("Method.ParamList")]
		[InlineData("InterfaceImpl.Interface")]
		[InlineData("NestedClass.EnclosingClass")]
		[InlineData("MethodSemantics.Method")]
		[InlineData("MemberRef.Class")]
		[InlineData("TypeRef.ResolutionScope")]
		public void HighBitsOfARowNumberThatAreBitsOfItsTableAreIgnored(string column) {
			var patcher = new MetadataPatcher(CreateImageWithBigColumns(HighBitsSource));
			if (column != "nothing") {
				var table = (Table)Enum.Parse(typeof(Table), column.Substring(0, column.IndexOf('.')));
				var name = column.Substring(column.IndexOf('.') + 1);
				var codedToken = name switch {
					"Extends" or "Interface" => CodedToken.TypeDefOrRef,
					"Class" => CodedToken.MemberRefParent,
					"ResolutionScope" => CodedToken.ResolutionScope,
					_ => null,
				};
				for (uint rid = 1; rid <= patcher.GetRowCount(table); rid++) {
					uint value = patcher.GetCell(table, rid, name);
					if (codedToken is not null) {
						if (!codedToken.Decode(value, out MDToken token) || token.Rid == 0)
							continue;
						value |= (uint)token.Table << 24 << codedToken.Bits;
					}
					else
						value |= (uint)(name switch {
							"EnclosingClass" => Table.TypeDef,
							"ParamList" => Table.Param,
							_ => Table.Method,
						}) << 24;
					patcher.SetCell(table, rid, name, value);
				}
			}
			var image = patcher.ToArray();

			const string Expected = "Base IFace Outer+Nested get_Property first,second";
			string dnlib;
			using (var module = ModuleDefMD.Load(image)) {
				var type = module.Find("Derived", isReflectionName: true)!;
				dnlib = $"{type.BaseType?.FullName} {type.Interfaces.Single().Interface?.FullName} {module.Find("Outer", isReflectionName: true)!.NestedTypes.SingleOrDefault()?.ReflectionFullName} " +
					$"{type.FindProperty("Property")!.GetMethod?.Name} {string.Join(",", type.FindMethod("Method")!.ParamDefs.Select(a => a.Name.String))}";
				Assert.All(module.GetTypeRefs(), a => Assert.NotNull(a.ResolutionScope));
				Assert.All(module.GetMemberRefs(), a => Assert.NotNull(a.Class));
			}
			// The CLR doesn't load the type of the last TypeDef row if it's in the method list
			string expectedRuntime = column == "TypeDef.MethodList" ? Expected + "|throws TypeLoadException" : Expected;
			ClrReaderComparison.AssertReadAskOnlyDotNet(Expected, dnlib, expectedRuntime, () => {
				using (var loaded = new LoadedAssembly(image)) {
					var type = loaded.Assembly.GetType("Derived", throwOnError: true)!;
					return $"{type.BaseType} {type.GetInterfaces().Single()} {loaded.Assembly.GetType("Outer", throwOnError: true)!.GetNestedTypes().Single()} " +
						$"{type.GetProperty("Property")!.GetGetMethod()!.Name} {string.Join(",", type.GetMethod("Method")!.GetParameters().Select(a => a.Name))}";
				}
			});
		}

		const string PointerTableSource = @"
public class First { public int A; public static void M(int x) { } }
public class Members {
	public int Field1;
	public string Field2;
	public static void Method(int param1, string param2) { }
	public int Property1 { get { return 1; } }
	public int Property2 { get { return 2; } }
	public event System.Action Event1 { add { } remove { } }
	public event System.Action Event2 { add { } remove { } }
}
public class Last { }
";

		// Fields, methods, parameters, properties and events
		static string ReadMembersWithDnlib(byte[] image) {
			using (var module = ModuleDefMD.Load(image)) {
				var type = module.Find("Members", isReflectionName: true)!;
				string Join(System.Collections.Generic.IEnumerable<string?> names) => string.Join(",", names.OrderBy(a => a, StringComparer.Ordinal));
				return $"{Join(type.Fields.Select(a => a.Name.String))} {Join(type.Methods.Where(a => !a.IsConstructor).Select(a => a.Name.String))} " +
					$"{string.Join(",", type.FindMethod("Method")?.ParamDefs.OrderBy(a => a.Sequence).Select(a => a.Name.String) ?? new string[0])} " +
					$"{Join(type.Properties.Select(a => a.Name + ":" + a.GetMethod?.Name))} {Join(type.Events.Select(a => a.Name + ":" + a.AddMethod?.Name))}";
			}
		}

		static string ReadMembersWithTheRuntime(byte[] image) {
			using (var loaded = new LoadedAssembly(image)) {
				var type = loaded.Assembly.GetType("Members", throwOnError: true)!;
				string Join(System.Collections.Generic.IEnumerable<string?> names) => string.Join(",", names.OrderBy(a => a, StringComparer.Ordinal));
				const System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly;
				return $"{Join(type.GetFields(Flags).Select(a => a.Name))} {Join(type.GetMethods(Flags).Select(a => a.Name))} " +
					$"{string.Join(",", type.GetMethod("Method")!.GetParameters().Select(a => a.Name))} " +
					$"{Join(type.GetProperties(Flags).Select(a => a.Name + ":" + a.GetGetMethod()?.Name))} {Join(type.GetEvents(Flags).Select(a => a.Name + ":" + a.GetAddMethod()?.Name))}";
			}
		}

		const string PointerTableMembers = "Field1,Field2 Method,add_Event1,add_Event2,get_Property1,get_Property2,remove_Event1,remove_Event2 param1,param2 " +
			"Property1:get_Property1,Property2:get_Property2 Event1:add_Event1,Event2:add_Event2";

		// High bits in the pointer tables and in the lists that have rows of a pointer table. dnlib had no members.
		[Theory]
		[InlineData("nothing", 0U)]
		// The CLR ORs the row number and the table
		[InlineData("FieldPtr.Field", (uint)Table.Field << 24)]
		[InlineData("ParamPtr.Param", (uint)Table.Param << 24)]
		[InlineData("EventPtr.Event", (uint)Table.Event << 24)]
		[InlineData("PropertyPtr.Property", (uint)Table.Property << 24)]
		// The offset of a row in the pointer table is 32 bits, so the 2 high bits of a row number are ignored
		[InlineData("TypeDef.FieldList", 0x40000000U)]
		[InlineData("TypeDef.FieldList", 0x80000000U)]
		[InlineData("TypeDef.FieldList", 0xC0000000U)]
		[InlineData("TypeDef.MethodList", 0x80000000U)]
		[InlineData("Method.ParamList", 0x80000000U)]
		public void HighBitsInPointerTablesAndTheirLists(string column, uint highBits) {
			var baseImage = CreateImageWithBigColumns(PointerTableSource, module => {
				var type = module.Find("Members", isReflectionName: true)!;
				void MoveFirstToEnd<T>(System.Collections.Generic.IList<T> list) {
					var first = list[0];
					list.RemoveAt(0);
					list.Add(first);
				}
				MoveFirstToEnd(type.Fields);
				MoveFirstToEnd(type.Methods);
				MoveFirstToEnd(type.Properties);
				MoveFirstToEnd(type.Events);
				var parameters = type.FindMethod("Method")!.ParamDefs;
				(parameters[0].Name, parameters[1].Name) = (parameters[1].Name, parameters[0].Name);
				(parameters[0].Sequence, parameters[1].Sequence) = (parameters[1].Sequence, parameters[0].Sequence);
			});
			var patcher = new MetadataPatcher(baseImage);
			foreach (var table in new[] { Table.FieldPtr, Table.MethodPtr, Table.ParamPtr, Table.EventPtr, Table.PropertyPtr })
				Assert.NotEqual(0U, patcher.GetRowCount(table));
			if (column != "nothing") {
				var table = (Table)Enum.Parse(typeof(Table), column.Substring(0, column.IndexOf('.')));
				var name = column.Substring(column.IndexOf('.') + 1);
				for (uint rid = 1; rid <= patcher.GetRowCount(table); rid++)
					patcher.SetCell(table, rid, name, patcher.GetCell(table, rid, name) | highBits);
			}
			var image = patcher.ToArray();

			ClrReaderComparison.AssertReadAskOnlyDotNet(PointerTableMembers, ReadMembersWithDnlib(image), PointerTableMembers, () => ReadMembersWithTheRuntime(image));
		}

		// The CLR compares the tokens in an unsorted MethodSemantics and MethodImpl table, not the values of the column
		[Theory]
		[InlineData(Table.MethodSemantics)]
		[InlineData(Table.MethodImpl)]
		public void HighBitsOfTheKeyOfAnUnsortedTable(Table table) {
			var baseImage = CreateImageWithBigColumns(@"
public interface IFace { int Method(); }
public class Type1 : IFace {
	int IFace.Method() { return 44; }
	public int Property { get { return 1; } }
}
");
			var patcher = new MetadataPatcher(ClearSortedBit(baseImage, table));
			for (uint rid = 1; rid <= patcher.GetRowCount(table); rid++) {
				if (table == Table.MethodImpl)
					patcher.SetCell(table, rid, "Class", patcher.GetCell(table, rid, "Class") | (uint)Table.TypeDef << 24);
				else {
					uint association = patcher.GetCell(table, rid, "Association");
					patcher.SetCell(table, rid, "Association", association | (uint)CodedToken.HasSemantic.Decode2(association).Table << 24 << CodedToken.HasSemantic.Bits);
				}
			}
			var image = patcher.ToArray();

			string dnlib;
			using (var module = ModuleDefMD.Load(image)) {
				var type = module.Find("Type1", isReflectionName: true)!;
				dnlib = $"{type.FindProperty("Property")!.GetMethod?.Name} {type.Methods.SelectMany(a => a.Overrides).SingleOrDefault().MethodDeclaration?.Name}";
			}
			Assert.Equal("get_Property Method", dnlib);
			if (TestRuntime.IsCoreClr) {
				using (var loaded = new LoadedAssembly(image)) {
					var type = loaded.Assembly.GetType("Type1", throwOnError: true)!;
					Assert.Equal("get_Property", type.GetProperty("Property")!.GetGetMethod()?.Name);
					Assert.Equal(44, loaded.Assembly.GetType("IFace", throwOnError: true)!.GetMethod("Method")!.Invoke(Activator.CreateInstance(type), null));
				}
			}
		}

		// The CLR ORs the row number and the table of a coded token, so it can be a row of another table: TypeDef (02) with
		// the row number 0x0A000001 is MemberRef 1
		[Fact]
		public void HighBitsOfTheRowNumberOfACodedTokenCanChangeItsTable() {
			var baseImage = CreateImageWithBigColumns("[System.Obsolete(\"text\")] public class Type1 { }");
			uint typeToken;
			using (var module = ModuleDefMD.Load(baseImage))
				typeToken = CodedToken.HasCustomAttribute.Encode(module.Find("Type1", isReflectionName: true)!.MDToken);
			var patcher = new MetadataPatcher(baseImage);
			uint attributeRid = FindRow(patcher, Table.CustomAttribute, "Parent", typeToken);
			var constructor = CodedToken.CustomAttributeType.Decode2(patcher.GetCell(Table.CustomAttribute, attributeRid, "Type"));
			Assert.Equal(Table.MemberRef, constructor.Table);
			// The tag 1 is the TypeDef table
			patcher.SetCell(Table.CustomAttribute, attributeRid, "Type", constructor.Raw << CodedToken.CustomAttributeType.Bits | 1);
			var image = patcher.ToArray();

			string dnlib;
			using (var module = ModuleDefMD.Load(image)) {
				var attribute = module.Find("Type1", isReflectionName: true)!.CustomAttributes.Single();
				dnlib = $"{attribute.TypeFullName} {attribute.ConstructorArguments.Single().Value}";
			}
			ClrReaderComparison.AssertReadAskOnlyDotNet("System.ObsoleteAttribute text", dnlib, "System.ObsoleteAttribute text", () => {
				using (var loaded = new LoadedAssembly(image)) {
					var attribute = loaded.Assembly.GetType("Type1", throwOnError: true)!.GetCustomAttributesData().Single(a => a.Constructor.DeclaringType!.Name == "ObsoleteAttribute");
					return $"{attribute.Constructor.DeclaringType} {attribute.ConstructorArguments.Single().Value}";
				}
			});
		}

		// Uncompressed metadata: the CLR only uses the low 24 bits of the row number of the DLL's name, the other bits
		// can have any value
		[Theory]
		[InlineData(0x00000000U)]
		[InlineData(0x1A000000U)]
		[InlineData(0x50000000U)]
		public void HighBitsOfTheModuleOfAPInvokeMethodAreIgnored(uint highBits) {
			var patcher = new MetadataPatcher(CreateImageWithBigColumns(@"
public static class PInvoke {
	[System.Runtime.InteropServices.DllImport(""some-library"")]
	public static extern void Method();
}
"));
			patcher.SetCell(Table.ImplMap, 1, "ImportScope", patcher.GetCell(Table.ImplMap, 1, "ImportScope") | highBits);
			var image = patcher.ToArray();

			string? dnlib;
			using (var module = ModuleDefMD.Load(image))
				dnlib = module.Find("PInvoke", isReflectionName: true)!.FindMethod("Method")!.ImplMap!.Module?.Name;
			ClrReaderComparison.AssertReadAskOnlyDotNet("some-library", dnlib ?? "null", "some-library", () => {
				using (var loaded = new LoadedAssembly(image)) {
					var method = loaded.Assembly.GetType("PInvoke", throwOnError: true)!.GetMethod("Method")!;
					return ((System.Runtime.InteropServices.DllImportAttribute)method.GetCustomAttributes(typeof(System.Runtime.InteropServices.DllImportAttribute), false).Single()).Value;
				}
			});
		}

		// The CLR finds one row of the owner in an unsorted GenericParam table and only uses the rows next to it. dnlib
		// used all rows of the owner.
		[Fact]
		public void OnlyAdjacentRowsOfAnUnsortedGenericParamTableAreUsed() {
			var compiled = CSharpCompiler.Compile("public class G1<A> { } public class G2<B> { } public class G3<C> { }").Image;
			var patcher = new MetadataPatcher(compiled).RenameStream("#~", "#-");
			Assert.Equal(3U, patcher.GetRowCount(Table.GenericParam));
			// The rows of G3, G2 and G3
			patcher.SetCell(Table.GenericParam, 1, "Owner", patcher.GetCell(Table.GenericParam, 3, "Owner"));
			var image = ClearSortedBit(patcher.ToArray(), Table.GenericParam);

			string dnlib;
			using (var module = ModuleDefMD.Load(image))
				dnlib = string.Join(",", module.Find("G3`1", isReflectionName: true)!.GenericParameters.Select(a => a.Name.String));
			ClrReaderComparison.AssertReadAskOnlyDotNet("C", dnlib, "C", () => {
				using (var loaded = new LoadedAssembly(image))
					return string.Join(",", loaded.Assembly.GetType("G3`1", throwOnError: true)!.GetGenericArguments().Select(a => a.Name));
			});
		}

		// Found by mutation testing: when the CLR searches an unsorted table, it doesn't compare the owner column of
		// a row with the owner it's looking for. It converts both to a token (the table in the top 8 bits and the
		// row number) and doesn't remove the high bits of a row number first, they are ORed with the table. So a row
		// number with extra bits that the table of the token has too is the same owner: 0x04000000 for a field
		// (the Field table is table 4). With other bits it's another owner.
		[Fact]
		public void HighBitsOfAnOwnerThatAreBitsOfItsTableAreIgnoredIfTheTableIsNotSorted() {
			var patcher = new MetadataPatcher(CreateImageWithBigColumns(BigColumnsSource));
			uint f4 = patcher.FindRow(Table.Field, "Name", "F4");
			uint c0 = patcher.FindRow(Table.Field, "Name", "C0");
			uint c1 = patcher.FindRow(Table.Field, "Name", "C1");
			// FieldLayout.Field is a row number
			patcher.SetCell(Table.FieldLayout, FindRow(patcher, Table.FieldLayout, "Field", f4), "Field", 0x04000000 | f4);
			// Constant.Parent is a row number and a tag in the low 2 bits (0 is a field)
			patcher.SetCell(Table.Constant, FindRow(patcher, Table.Constant, "Parent", c0 << 2), "Parent", (0x04000000 | c0) << 2);
			patcher.SetCell(Table.Constant, FindRow(patcher, Table.Constant, "Parent", c1 << 2), "Parent", (0x01000000 | c1) << 2);
			var image = ClearSortedBit(ClearSortedBit(patcher.ToArray(), Table.FieldLayout), Table.Constant);

			using (var module = ModuleDefMD.Load(image)) {
				var layout = module.Find("Layout", isReflectionName: true)!;
				Assert.Equal(4U, layout.FindField("F4")!.FieldOffset);
				Assert.Equal(8U, layout.FindField("F8")!.FieldOffset);
				var constants = module.Find("Constants", isReflectionName: true)!;
				Assert.Equal(100, constants.FindField("C0")!.Constant!.Value);
				Assert.Null(constants.FindField("C1")!.Constant);
				Assert.Equal(102, constants.FindField("C2")!.Constant!.Value);
			}

			// The runtime finds the same rows
			if (!TestRuntime.IsMono) {
				using (var loaded = new LoadedAssembly(image)) {
					var layout = loaded.Assembly.GetType("Layout", throwOnError: true)!;
					Assert.Equal(4, System.Runtime.InteropServices.Marshal.OffsetOf(layout, "F4").ToInt32());
					Assert.Equal(100, loaded.Assembly.GetType("Constants")!.GetField("C0")!.GetRawConstantValue());
				}
			}
		}
	}
}
