// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.Tests.InvalidMetadata;
using dnlib.TestUtils;
using dnlib.TestUtils.Dumping;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// Normally the fields of a type are rows of the Field table that follow each other, in the order of the
	/// types (the same for methods and parameters). "Uncompressed" metadata (<c>#-</c>) can have pointer tables
	/// instead: the type has a range of rows in the FieldPtr table, and each of those rows has the number of a
	/// Field row. dnlib writes such metadata if the fields must keep their row numbers but the types have
	/// another order, and that's how the tests create it.
	/// </summary>
	public class PointerTableTests {
		// The fixture with its types in another order, and fields, methods and parameters that keep their rows
		static readonly Lazy<byte[]> imageWithPointerTables = new Lazy<byte[]>(() => {
			using (var module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image)) {
				MoveLastTypeToTheFront(module);
				var options = new ModuleWriterOptions(module);
				options.MetadataOptions.Flags |= MetadataFlags.PreserveFieldRids | MetadataFlags.PreserveMethodRids | MetadataFlags.PreserveParamRids;
				var stream = new MemoryStream();
				module.Write(stream, options);
				return stream.ToArray();
			}
		});

		// Index 0 is the <Module> type, which must stay the first one
		static void MoveLastTypeToTheFront(ModuleDef module) {
			var last = module.Types[module.Types.Count - 1];
			module.Types.RemoveAt(module.Types.Count - 1);
			module.Types.Insert(1, last);
		}

		[Fact]
		public void WrittenFileHasPointerTables() {
			using (var module = ModuleDefMD.Load(imageWithPointerTables.Value)) {
				Assert.False(module.Metadata.IsCompressed);
				var tables = module.TablesStream;
				Assert.Equal(tables.FieldTable.Rows, tables.FieldPtrTable.Rows);
				Assert.Equal(tables.MethodTable.Rows, tables.MethodPtrTable.Rows);
				// The parameters are still in the order of their methods, so they need no pointer table
				Assert.Equal(0U, tables.ParamPtrTable.Rows);
				Assert.True(tables.FieldPtrTable.Rows > 10);

				// The raw rows of the pointer tables can be read: each points to a row of the member table
				Assert.True(tables.TryReadFieldPtrRow(1, out var fieldPtr));
				Assert.InRange(fieldPtr.Field, 1U, tables.FieldTable.Rows);
				Assert.True(tables.TryReadMethodPtrRow(tables.MethodPtrTable.Rows, out var methodPtr));
				Assert.InRange(methodPtr.Method, 1U, tables.MethodTable.Rows);
				Assert.False(tables.TryReadFieldPtrRow(0, out _));
				Assert.False(tables.TryReadMethodPtrRow(tables.MethodPtrTable.Rows + 1, out _));
			}
		}

		[Fact]
		public void ModuleWithPointerTablesIsTheSameModule() {
			using (var expected = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image))
			using (var module = ModuleDefMD.Load(imageWithPointerTables.Value)) {
				MoveLastTypeToTheFront(expected);

				ModuleComparer.AssertEqual(expected, module);
			}
		}

		// The members kept their row numbers
		[Fact]
		public void MembersHaveTheirOriginalTokens() {
			using (var original = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image))
			using (var module = ModuleDefMD.Load(imageWithPointerTables.Value)) {
				var originalMethods = original.GetTypes().SelectMany(a => a.Methods).ToDictionary(a => a.FullName, a => a.MDToken);
				var originalFields = original.GetTypes().SelectMany(a => a.Fields).ToDictionary(a => a.FullName, a => a.MDToken);

				foreach (var method in module.GetTypes().SelectMany(a => a.Methods))
					Assert.Equal(originalMethods[method.FullName], method.MDToken);
				foreach (var field in module.GetTypes().SelectMany(a => a.Fields))
					Assert.Equal(originalFields[field.FullName], field.MDToken);
			}
		}

		[Fact]
		public void ModuleWithPointerTablesSurvivesAWrite() {
			var written = RoundTrip.CheckWithNewMetadata(imageWithPointerTables.Value);
			RoundTrip.CheckWithPreservedMetadata(imageWithPointerTables.Value);

			// With the default options, the writer creates normal metadata without pointer tables
			using (var module = ModuleDefMD.Load(written)) {
				Assert.True(module.Metadata.IsCompressed);
				Assert.Equal(0U, module.TablesStream.FieldPtrTable.Rows);
			}
		}

		// The same for parameters, events and properties: they keep their rows but the methods and the types
		// don't, so the file gets a ParamPtr, an EventPtr and a PropertyPtr table
		static readonly Lazy<byte[]> imageWithOtherPointerTables = new Lazy<byte[]>(() => {
			using (var module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image)) {
				MoveLastTypeToTheFront(module);
				// The methods of every type in the opposite order: the parameters aren't in the order of their methods
				foreach (var type in module.GetTypes()) {
					var methods = type.Methods.Reverse().ToList();
					type.Methods.Clear();
					foreach (var method in methods)
						type.Methods.Add(method);
					// And its events, so they aren't in the order of their rows anymore
					var events = type.Events.Reverse().ToList();
					type.Events.Clear();
					foreach (var eventDef in events)
						type.Events.Add(eventDef);
				}
				var options = new ModuleWriterOptions(module);
				options.MetadataOptions.Flags |= MetadataFlags.PreserveParamRids | MetadataFlags.PreserveEventRids | MetadataFlags.PreservePropertyRids;
				var stream = new MemoryStream();
				module.Write(stream, options);
				return stream.ToArray();
			}
		});

		[Fact]
		public void ParametersEventsAndPropertiesCanHavePointerTablesToo() {
			using (var original = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image))
			using (var module = ModuleDefMD.Load(imageWithOtherPointerTables.Value)) {
				var tables = module.TablesStream;
				Assert.False(module.Metadata.IsCompressed);
				Assert.Equal(tables.ParamTable.Rows, tables.ParamPtrTable.Rows);
				Assert.Equal(tables.EventTable.Rows, tables.EventPtrTable.Rows);
				Assert.Equal(tables.PropertyTable.Rows, tables.PropertyPtrTable.Rows);
				Assert.True(tables.EventPtrTable.Rows > 0 && tables.PropertyPtrTable.Rows > 10 && tables.ParamPtrTable.Rows > 10);

				// The members are the members of the same types, with the row numbers they had
				string Key(IMemberDef member) => member.DeclaringType!.FullName + "::" + member.Name;
				var originalProperties = original.GetTypes().SelectMany(a => a.Properties).ToDictionary(Key, a => a.MDToken);
				var originalEvents = original.GetTypes().SelectMany(a => a.Events).ToDictionary(Key, a => a.MDToken);
				Assert.Equal(originalProperties, module.GetTypes().SelectMany(a => a.Properties).ToDictionary(Key, a => a.MDToken));
				Assert.Equal(originalEvents, module.GetTypes().SelectMany(a => a.Events).ToDictionary(Key, a => a.MDToken));
				var originalParameters = original.GetTypes().SelectMany(a => a.Methods).SelectMany(a => a.ParamDefs.Select(p => new { Name = a.FullName + " " + p.Sequence, p.MDToken })).ToDictionary(a => a.Name, a => a.MDToken);
				var parameters = module.GetTypes().SelectMany(a => a.Methods).SelectMany(a => a.ParamDefs.Select(p => new { Name = a.FullName + " " + p.Sequence, p.MDToken })).ToDictionary(a => a.Name, a => a.MDToken);
				Assert.Equal(originalParameters, parameters);

				// The raw rows of the pointer tables can be read
				Assert.True(tables.TryReadParamPtrRow(1, out var paramPtr));
				Assert.InRange(paramPtr.Param, 1U, tables.ParamTable.Rows);
				Assert.True(tables.TryReadEventPtrRow(1, out var eventPtr));
				Assert.InRange(eventPtr.Event, 1U, tables.EventTable.Rows);
				Assert.True(tables.TryReadPropertyPtrRow(1, out var propertyPtr));
				Assert.InRange(propertyPtr.Property, 1U, tables.PropertyTable.Rows);
			}
			RoundTrip.CheckWithNewMetadata(imageWithOtherPointerTables.Value);
			if (!TestRuntime.IsMono)
				Assert.Equal(0, AssemblyRunner.RunEntryPoint(imageWithOtherPointerTables.Value));
		}

		// Found by mutation testing: every row of every pointer table is read, not only the first one. The method
		// that reads a row of one table returns the value that the method that reads any column of any table returns.
		[Fact]
		public void EveryRowOfAPointerTableIsRead() {
			using (var module = ModuleDefMD.Load(imageWithPointerTables.Value))
			using (var otherModule = ModuleDefMD.Load(imageWithOtherPointerTables.Value)) {
				var tables = module.TablesStream;
				var otherTables = otherModule.TablesStream;
				uint Expected(TablesStream stream, MDTable table, uint rid) {
					Assert.True(stream.TryReadColumn(table, rid, 0, out uint value));
					return value;
				}

				for (uint rid = 1; rid <= tables.FieldPtrTable.Rows; rid++) {
					Assert.True(tables.TryReadFieldPtrRow(rid, out var row));
					Assert.Equal(Expected(tables, tables.FieldPtrTable, rid), row.Field);
				}
				for (uint rid = 1; rid <= tables.MethodPtrTable.Rows; rid++) {
					Assert.True(tables.TryReadMethodPtrRow(rid, out var row));
					Assert.Equal(Expected(tables, tables.MethodPtrTable, rid), row.Method);
				}
				for (uint rid = 1; rid <= otherTables.ParamPtrTable.Rows; rid++) {
					Assert.True(otherTables.TryReadParamPtrRow(rid, out var row));
					Assert.Equal(Expected(otherTables, otherTables.ParamPtrTable, rid), row.Param);
				}
				for (uint rid = 1; rid <= otherTables.EventPtrTable.Rows; rid++) {
					Assert.True(otherTables.TryReadEventPtrRow(rid, out var row));
					Assert.Equal(Expected(otherTables, otherTables.EventPtrTable, rid), row.Event);
				}
				for (uint rid = 1; rid <= otherTables.PropertyPtrTable.Rows; rid++) {
					Assert.True(otherTables.TryReadPropertyPtrRow(rid, out var row));
					Assert.Equal(Expected(otherTables, otherTables.PropertyPtrTable, rid), row.Property);
				}
				// The pointers aren't just the numbers of their own rows, or the test would show nothing
				Assert.Contains(Enumerable.Range(1, (int)tables.FieldPtrTable.Rows), rid => Expected(tables, tables.FieldPtrTable, (uint)rid) != rid);
				Assert.Contains(Enumerable.Range(1, (int)otherTables.ParamPtrTable.Rows), rid => Expected(otherTables, otherTables.ParamPtrTable, (uint)rid) != rid);
			}
		}

		// The CLR loads a file with pointer tables. Mono doesn't.
		[Fact]
		public void ProgramWithPointerTablesRuns() {
			Assert.SkipWhen(TestRuntime.IsMono, "Mono doesn't load metadata with pointer tables");

			Assert.Equal(0, AssemblyRunner.RunEntryPoint(imageWithPointerTables.Value));
		}

		// Invalid pointer tables: every cell gets the values 0, a row that exists and one that doesn't. A row
		// number that's used twice must not add a member to two types or twice to one type (fixed in 832c6d24).
		[Theory]
		[InlineData(Table.FieldPtr, "Field")]
		[InlineData(Table.MethodPtr, "Method")]
		public void InvalidPointerTableCells(Table table, string column) {
			var valid = imageWithPointerTables.Value;
			var patcher = new MetadataPatcher(valid);
			uint rows = patcher.GetRowCount(table);
			uint step = Math.Max(1, rows / 12);
			for (uint rid = 1; rid <= rows; rid += step) {
				foreach (uint value in new uint[] { 0, 1, rows, rows + 1, 0xFFFF }) {
					if (patcher.GetCell(table, rid, column) == value)
						continue;
					var image = new MetadataPatcher(valid).SetCell(table, rid, column, value).ToArray();
					InvalidFileChecker.ReadAndWrite(valid, image, $"{table} row {rid}: {column} = {value}");
				}
			}
		}

		// Every row number in the lists of all methods (ParamPtr), or of all rows of the EventMap or the PropertyMap
		// table
		static List<uint> GetAllListedRids(dnlib.DotNet.MD.Metadata metadata, Table pointerTable) {
			var tables = metadata.TablesStream;
			var rids = new List<uint>();
			switch (pointerTable) {
			case Table.ParamPtr:
				for (uint rid = 1; rid <= tables.MethodTable.Rows; rid++)
					rids.AddRange(metadata.GetParamRidList(rid));
				break;
			case Table.EventPtr:
				for (uint rid = 1; rid <= tables.EventMapTable.Rows; rid++)
					rids.AddRange(metadata.GetEventRidList(rid));
				break;
			case Table.PropertyPtr:
				for (uint rid = 1; rid <= tables.PropertyMapTable.Rows; rid++)
					rids.AddRange(metadata.GetPropertyRidList(rid));
				break;
			default:
				throw new ArgumentException(pointerTable.ToString());
			}
			return rids;
		}

		// Found by mutation testing: a row of the ParamPtr, EventPtr or PropertyPtr table that points to row 0 or to
		// a row that doesn't exist. Its owner then has one member less: the list has no invalid row number.
		[Theory]
		[InlineData(Table.ParamPtr, "Param", false)]
		[InlineData(Table.ParamPtr, "Param", true)]
		[InlineData(Table.EventPtr, "Event", false)]
		[InlineData(Table.EventPtr, "Event", true)]
		[InlineData(Table.PropertyPtr, "Property", false)]
		[InlineData(Table.PropertyPtr, "Property", true)]
		public void PointerRowThatPointsToNoRowIsNotInTheListOfItsOwner(Table table, string column, bool pointsAfterLastRow) {
			var patcher = new MetadataPatcher(imageWithOtherPointerTables.Value);
			uint rows = patcher.GetRowCount(table);
			uint member = patcher.GetCell(table, 1, column);
			var image = patcher.SetCell(table, 1, column, pointsAfterLastRow ? rows + 1 : 0).ToArray();

			using (var module = ModuleDefMD.Load(image)) {
				var expected = Enumerable.Range(1, (int)rows).Select(a => (uint)a).Where(a => a != member);
				Assert.Equal(expected, GetAllListedRids(module.Metadata, table).OrderBy(a => a));
			}
		}

		[Fact]
		public void MemberThatTwoPointerRowsUseIsOnlyInOneType() {
			var valid = imageWithPointerTables.Value;
			var patcher = new MetadataPatcher(valid);
			// The last pointer row now points at the first method
			uint rows = patcher.GetRowCount(Table.MethodPtr);
			uint firstMethod = patcher.GetCell(Table.MethodPtr, 1, "Method");
			var image = patcher.SetCell(Table.MethodPtr, rows, "Method", firstMethod).ToArray();

			using (var module = ModuleDefMD.Load(image)) {
				var methods = module.GetTypes().SelectMany(a => a.Methods).ToList();
				Assert.Equal(methods.Count, methods.Distinct().Count());
				Assert.All(methods, a => Assert.Contains(a, a.DeclaringType!.Methods));
			}
		}

		// Found by mutation testing: a method or an event that the pointer rows of two types use is a member of
		// the first of the two types, the one it's a member of without the second pointer
		[Fact]
		public void MemberThatPointerRowsOfTwoTypesUseIsInTheFirstType() {
			// The last method pointer, a method of the last type with methods, now points at the first method
			var valid = imageWithPointerTables.Value;
			var patcher = new MetadataPatcher(valid);
			uint firstMethod = patcher.GetCell(Table.MethodPtr, 1, "Method");
			uint lastMethod = patcher.GetCell(Table.MethodPtr, patcher.GetRowCount(Table.MethodPtr), "Method");
			uint methodOwner;
			using (var module = ModuleDefMD.Load(valid)) {
				methodOwner = module.ResolveMethod(firstMethod)!.DeclaringType!.Rid;
				Assert.True(methodOwner < module.ResolveMethod(lastMethod)!.DeclaringType!.Rid);
			}
			var image = patcher.SetCell(Table.MethodPtr, patcher.GetRowCount(Table.MethodPtr), "Method", firstMethod).ToArray();

			using (var module = ModuleDefMD.Load(image)) {
				Assert.Equal(methodOwner, module.Metadata.GetOwnerTypeOfMethod(firstMethod));
				Assert.Equal(methodOwner, module.ResolveMethod(firstMethod)!.DeclaringType!.Rid);
			}

			// The same with the first event of the first type with events and the last type with events
			valid = imageWithOtherPointerTables.Value;
			patcher = new MetadataPatcher(valid);
			uint firstEvent, lastEvent, eventOwner;
			using (var module = ModuleDefMD.Load(valid)) {
				var typesWithEvents = module.GetTypes().Where(a => a.Events.Count > 0).OrderBy(a => a.Rid).ToList();
				var firstType = typesWithEvents[0];
				var lastType = typesWithEvents[typesWithEvents.Count - 1];
				Assert.NotSame(firstType, lastType);
				firstEvent = firstType.Events[0].Rid;
				lastEvent = lastType.Events[0].Rid;
				eventOwner = firstType.Rid;
			}
			uint lastEventPointer = Enumerable.Range(1, (int)patcher.GetRowCount(Table.EventPtr)).Select(a => (uint)a).First(a => patcher.GetCell(Table.EventPtr, a, "Event") == lastEvent);
			image = patcher.SetCell(Table.EventPtr, lastEventPointer, "Event", firstEvent).ToArray();

			using (var module = ModuleDefMD.Load(image)) {
				Assert.Equal(eventOwner, module.Metadata.GetOwnerTypeOfEvent(firstEvent));
				Assert.Equal(eventOwner, module.ResolveEvent(firstEvent)!.DeclaringType!.Rid);
			}
		}

		// Fixed in this commit: a pointer table with more rows than its member table. The list of a type has rows of
		// the pointer table, and the CLR reads all of them up to the next type's list, also the ones after the number
		// of Field rows. dnlib ended every list at the last Field row, so the field of the last pointer row was in no
		// type. Only the list of the last type ends at the last Field row, also for the CLR.
		[Theory]
		[InlineData(false, "A:a1,a2 B:b1,c1,c2,c3 C:", "A:a1,a2 B:b1,c1,c2,c2,c3 C:")]
		[InlineData(true, "A:a1,a2 B:b1 C:c1,c2", "A:a1,a2 B:b1 C:c1,c2,c2")]
		public void PointerTableWithMoreRowsThanItsMemberTable(bool lastTypeHasTheRows, string expected, string expectedRuntime) {
			const string source = @"
public class A { public int a1; public int a2; }
public class B { public int b1; }
public class C { public int c1; public int c2; public int c3; }
public class Z { public int z1; }
";
			// The types in the file: <Module>, Z, A, B, C (and what the compiler adds). C is the last type and its
			// fields have the last 3 pointer rows.
			var image = ClrReaderComparison.CreateBaseImage(source, options => {
				options.MetadataOptions.Flags |= MetadataFlags.PreserveFieldRids;
				options.WriterEvent += (sender, e) => {
					if (e.Event == ModuleWriterEvent.Begin)
						MoveLastTypeToTheFront(e.Writer.Module);
				};
			});
			var patcher = new MetadataPatcher(image);
			uint rows = patcher.GetRowCount(Table.FieldPtr);
			uint lastType = patcher.GetRowCount(Table.TypeDef);
			Assert.Equal(patcher.GetRowCount(Table.Field), rows);
			Assert.Equal(lastType, patcher.FindRow(Table.TypeDef, "Name", "C"));
			Assert.Equal(rows - 2, patcher.GetCell(Table.TypeDef, lastType, "FieldList"));
			// One more pointer row with the last field (c3), and the row before it now has c2 like the row before
			// that one: only the new row has c3
			image = MetadataPatcher.AddCopyOfRow(image, Table.FieldPtr, rows, ClrReaderComparison.PaddingStreamName);
			patcher = new MetadataPatcher(image);
			patcher.SetCell(Table.FieldPtr, rows, "Field", patcher.GetCell(Table.FieldPtr, rows - 1, "Field"));
			// The list of B ends where the list of C starts: after the new pointer row (B has its row and the 4
			// last rows, C has none), or it isn't changed (C is the last type: its list ends at the last row
			// number of the Field table, and no type has the new row)
			if (!lastTypeHasTheRows)
				patcher.SetCell(Table.TypeDef, lastType, "FieldList", rows + 2);
			image = patcher.ToArray();

			string dnlib;
			using (var module = ModuleDefMD.Load(image))
				dnlib = string.Join(" ", module.Types.Where(a => a.Name.String.Length == 1 && a.Name != "Z").Select(a => a.Name + ":" + string.Join(",", a.Fields.Select(b => b.Name.String))));
			// dnlib has a field only once in a type, the CLR has it once for every pointer row
			ClrReaderComparison.AssertRead(expected, dnlib, expectedRuntime, () => {
				using (var loaded = new LoadedAssembly(image)) {
					const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly;
					return string.Join(" ", new[] { "A", "B", "C" }.Select(a => a + ":" + string.Join(",", loaded.Assembly.GetType(a, throwOnError: true)!.GetFields(flags).Select(b => b.Name))));
				}
			});
		}

		// Event and property lists are different: the CLR ends them at the last row number of the Event/Property
		// table, so it never reads the pointer rows after that (MDInternalRW::EnumInit()). Here the last member of B
		// only has such a pointer row.
		[Theory]
		[InlineData(Table.Event)]
		[InlineData(Table.Property)]
		public void PointerRowsAfterTheLastEventOrPropertyRowAreNotRead(Table table) {
			bool isEvent = table == Table.Event;
			var pointerTable = isEvent ? Table.EventPtr : Table.PropertyPtr;
			var mapTable = isEvent ? Table.EventMap : Table.PropertyMap;
			string column = isEvent ? "Event" : "Property";
			string listColumn = isEvent ? "EventList" : "PropertyList";
			string Members(params string[] names) =>
				string.Join(" ", names.Select(a => isEvent ? $"public event System.Action {a} {{ add {{ }} remove {{ }} }}" : $"public int {a} => 0;"));
			var source = $"public class A {{ {Members("a1", "a2")} }} public class B {{ {Members("b1", "b2", "b3")} }} public class C {{ {Members("c1")} }} public class Z {{ {Members("z1")} }}";
			var image = ClrReaderComparison.CreateBaseImage(source, options => {
				options.MetadataOptions.Flags |= MetadataFlags.PreserveEventRids | MetadataFlags.PreservePropertyRids;
				options.WriterEvent += (sender, e) => {
					if (e.Event == ModuleWriterEvent.Begin)
						MoveLastTypeToTheFront(e.Writer.Module);
				};
			});
			Assert.Equal(7U, new MetadataPatcher(image).GetRowCount(table));
			Assert.Equal(7U, new MetadataPatcher(image).GetRowCount(pointerTable));
			image = MetadataPatcher.AddCopyOfRow(image, pointerTable, 7, ClrReaderComparison.PaddingStreamName);

			// 8 pointer rows but 7 members: Z has the rows 1-3, A 4-5, B 6-8 and C none
			var patcher = new MetadataPatcher(image);
			var members = new[] { "z1", "z1", "z1", "a1", "a2", "b1", "b2", "b3" };
			for (int i = 0; i < members.Length; i++)
				patcher.SetCell(pointerTable, (uint)i + 1, column, patcher.FindRow(table, "Name", members[i]));
			var types = new[] { "Z", "A", "B", "C" };
			var lists = new uint[] { 1, 4, 6, 9 };
			Assert.Equal((uint)types.Length, patcher.GetRowCount(mapTable));
			for (int i = 0; i < types.Length; i++) {
				Assert.Equal(patcher.FindRow(Table.TypeDef, "Name", types[i]), patcher.GetCell(mapTable, (uint)i + 1, "Parent"));
				patcher.SetCell(mapTable, (uint)i + 1, listColumn, lists[i]);
			}
			image = patcher.ToArray();

			string ToText(Func<string, IEnumerable<string>> getNames) =>
				string.Join(" ", new[] { "A", "B", "C" }.Select(a => a + ":" + string.Join(",", getNames(a).OrderBy(b => b, StringComparer.Ordinal))));
			string dnlib;
			using (var module = ModuleDefMD.Load(image))
				dnlib = ToText(a => {
					var type = module.Find(a, isReflectionName: true)!;
					return isEvent ? type.Events.Select(b => b.Name.String) : type.Properties.Select(b => b.Name.String);
				});
			const string expected = "A:a1,a2 B:b1,b2 C:";
			ClrReaderComparison.AssertRead(expected, dnlib, expected, () => {
				using (var loaded = new LoadedAssembly(image))
					return ToText(a => {
						var type = loaded.Assembly.GetType(a, throwOnError: true)!;
						return isEvent ? type.GetEvents().Select(b => b.Name) : type.GetProperties().Select(b => b.Name);
					});
			});
		}
	}
}
