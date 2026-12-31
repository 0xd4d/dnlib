// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Threading;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The <see cref="ExportedType"/> rows of a module with many rows (eg. netstandard.dll) are found with an index of their names.
	/// The rows can be changed at any time, and the last row with the name must be found, like without an index.
	/// </summary>
	public class ExportedTypeIndexTests {
		static ModuleDefUser CreateModule() {
			var module = new ModuleDefUser("Facade.dll");
			new AssemblyDefUser("Facade", new Version(1, 0, 0, 0)).Modules.Add(module);
			return module;
		}

		static ExportedType? FindRow(ModuleDef module, TypeRef typeRef) => Resolver.FindExportedTypeRow([module], typeRef, out _);

		static ExportedType? FindForwarder(ModuleDef module, TypeRef typeRef) {
			Assert.Null(module.Assembly!.Find(typeRef, false, out var forwarder));
			return forwarder;
		}

		// All rows are compared
		static ExportedType? FindRowSlow(ModuleDef module, TypeRef typeRef) {
			for (int i = module.ExportedTypes.Count - 1; i >= 0; i--) {
				if (new SigComparer(SigComparerOptions.DontCompareTypeScope).Equals(module.ExportedTypes[i], typeRef))
					return module.ExportedTypes[i];
			}
			return null;
		}

		// Few names, so there are rows with the same name, and rows with the same name and another namespace. An index can't be used
		// if there's a WinMD type (Windows.Foundation.DateTime is System.DateTimeOffset).
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void TheLastRowIsFoundAfterEveryChange(bool winMDTypes) {
			int found = 0, notFound = 0, indexes = 0, projected = 0;
			for (int seed = 0; seed < 30; seed++) {
				var random = new Random(seed);
				var module = CreateModule();
				// The rows and references are only projected if it's a Windows Runtime assembly
				var other = new AssemblyRefUser("Other", new Version(1, 0, 0, 0)) { Attributes = winMDTypes ? AssemblyAttributes.ContentType_WindowsRuntime : AssemblyAttributes.None };
				(string, string) GetName() => winMDTypes && random.Next(100) == 0 ? ("Windows.Foundation", "DateTime") : ("Ns" + random.Next(2), "Type" + random.Next(60));
				ExportedTypeUser Create() {
					var (ns, name) = GetName();
					return new(module, 0, ns, name, TypeAttributes.Public | TypeAttributes.Forwarder, other);
				}
				var rows = module.ExportedTypes;
				// The index is only used if there are enough rows, and rows are added and removed
				for (int i = 0; i < 40; i++)
					rows.Add(Create());
				for (int i = 0; i < 300; i++) {
					int index = random.Next(rows.Count);
					switch (random.Next(9)) {
					case 0:
						rows.Add(Create());
						break;
					case 1:
						rows.Insert(index, Create());
						break;
					case 2 or 3:
						if (rows.Count > 20)
							rows.RemoveAt(index);
						break;
					case 4:
						rows[index] = Create();
						break;
					case 5:
						if (random.Next(2) == 0)
							rows[index].TypeName = GetName().Item2;
						else
							rows[index].Name = GetName().Item2;
						break;
					case 6:
						(rows[index].TypeNamespace, rows[index].TypeName) = GetName();
						break;
					// The names of the rows are the same, but it's another type
					case 7:
						if (winMDTypes)
							(rows[index].TypeNamespace, rows[index].TypeName) = ("Ns0", "DateTime");
						break;
					// Nothing is changed
					default:
						break;
					}

					// The index is only used if there's more than one search
					for (int j = 0; j < 8; j++) {
						var (ns, name) = j >= 6 && winMDTypes ? ("System", "DateTimeOffset") : GetName();
						var typeRef = new TypeRefUser(module, ns, name, other);
						var expected = FindRowSlow(module, typeRef);
						Assert.Same(expected, FindRow(module, typeRef));
						Assert.Same(expected, FindForwarder(module, typeRef));
						if (ns == "System" && expected is not null)
							projected++;
						if (expected is null)
							notFound++;
						else
							found++;
					}
					if (module.exportedTypeIndex is { HasNames: true })
						indexes++;
				}
			}
			Assert.True(found > 1000);
			Assert.True(notFound > 1000);
			Assert.True(indexes > 1000);
			Assert.Equal(winMDTypes, projected > 100);
		}

		[Theory]
		[InlineData("Name")]
		[InlineData("TypeName")]
		[InlineData("TypeNamespace")]
		public void ARowIsFoundByItsNewName(string property) {
			var module = CreateModule();
			var other = new AssemblyRefUser("Other", new Version(1, 0, 0, 0));
			for (int i = 0; i < 100; i++)
				module.ExportedTypes.Add(new ExportedTypeUser(module, 0, "Ns", "Type" + i, TypeAttributes.Public | TypeAttributes.Forwarder, other));
			var row = module.ExportedTypes[50];
			var oldName = new TypeRefUser(module, "Ns", "Type50", other);
			for (int i = 0; i < 20; i++)
				Assert.Same(row, FindRow(module, oldName));
			Assert.True(module.exportedTypeIndex!.HasNames);
			switch (property) {
			case "Name":
				row.Name = "New";
				break;
			case "TypeName":
				row.TypeName = "New";
				break;
			case "TypeNamespace":
				row.TypeNamespace = "New";
				break;
			}
			var newName = new TypeRefUser(module, row.TypeNamespace, row.TypeName, other);
			for (int i = 0; i < 20; i++) {
				Assert.Same(row, FindRow(module, newName));
				Assert.Null(FindRow(module, oldName));
			}
		}

		// All rows are candidates. Every row must be returned once, and a search must not start at the last row for every candidate.
		[Fact]
		public void ManyRowsWithTheSameName() {
			var module = CreateModule();
			var other = new AssemblyRefUser("Other", new Version(1, 0, 0, 0));
			const int count = 50000;
			for (int i = 0; i < count; i++)
				module.ExportedTypes.Add(new ExportedTypeUser(module, 0, "Ns" + i, "Type", TypeAttributes.Public | TypeAttributes.Forwarder, other));
			// Creates the index
			for (int i = 0; i < 20; i++)
				Assert.Same(module.ExportedTypes[count - 1], FindRow(module, new TypeRefUser(module, "Ns" + (count - 1), "Type", other)));
			Assert.True(module.exportedTypeIndex!.HasNames);

			int index = module.ExportedTypes.Count;
			for (int i = count - 1; i >= 0; i--) {
				Assert.Same(module.ExportedTypes[i], ExportedType.FindPreviousRow(module, ref index, "Type"));
				Assert.Equal(i, index);
			}
			Assert.Null(ExportedType.FindPreviousRow(module, ref index, "Type"));

			// 20 searches took 23 seconds if they were quadratic
			var stopwatch = System.Diagnostics.Stopwatch.StartNew();
			for (int i = 0; i < 20; i++)
				Assert.Null(FindRow(module, new TypeRefUser(module, "Other", "Type", other)));
			Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), stopwatch.Elapsed.ToString());
		}

		[Fact]
		public void AFewRowsHaveNoIndex() {
			var module = CreateModule();
			var other = new AssemblyRefUser("Other", new Version(1, 0, 0, 0));
			for (int i = 0; i < 10; i++)
				module.ExportedTypes.Add(new ExportedTypeUser(module, 0, "Ns", "Type" + i, TypeAttributes.Public | TypeAttributes.Forwarder, other));
			for (int i = 0; i < 100; i++)
				Assert.Same(module.ExportedTypes[3], FindRow(module, new TypeRefUser(module, "Ns", "Type3", other)));
			Assert.Null(module.exportedTypeIndex);
		}

		// Creating an index is slow if the module has many rows
		[Fact]
		public void NoIndexIsCreatedIfTheRowsAreChangedBetweenTheSearches() {
			var module = CreateModule();
			var other = new AssemblyRefUser("Other", new Version(1, 0, 0, 0));
			for (int i = 0; i < 100; i++)
				module.ExportedTypes.Add(new ExportedTypeUser(module, 0, "Ns", "Type" + i, TypeAttributes.Public | TypeAttributes.Forwarder, other));
			for (int i = 0; i < 100; i++) {
				module.ExportedTypes[i].TypeName = "New" + i;
				Assert.Same(module.ExportedTypes[i], FindRow(module, new TypeRefUser(module, "Ns", "New" + i, other)));
				Assert.Null(FindRow(module, new TypeRefUser(module, "Ns", "Type" + i, other)));
				Assert.False(module.exportedTypeIndex!.HasNames);
			}
			for (int i = 0; i < 100; i++) {
				// It's the same name
				module.ExportedTypes[i].TypeName = "New" + i;
				Assert.Same(module.ExportedTypes[i], FindRow(module, new TypeRefUser(module, "Ns", "New" + i, other)));
			}
			Assert.True(module.exportedTypeIndex!.HasNames);
			// Only the namespace is changed: Windows.Foundation.DateTime is System.DateTimeOffset
			other.Attributes = AssemblyAttributes.ContentType_WindowsRuntime;
			module.ExportedTypes[5].TypeName = "DateTime";
			var typeRef = new TypeRefUser(module, "System", "DateTimeOffset", other);
			for (int i = 0; i < 20; i++)
				Assert.Null(FindRow(module, typeRef));
			module.ExportedTypes[5].TypeNamespace = "Windows.Foundation";
			for (int i = 0; i < 20; i++)
				Assert.Same(module.ExportedTypes[5], FindRow(module, typeRef));
		}

		// A row that isn't changed is found while other threads change the other rows
		[Fact]
		public void RowsCanBeFoundWhileOtherRowsAreChanged() {
			var module = CreateModule();
			var other = new AssemblyRefUser("Other", new Version(1, 0, 0, 0));
			ExportedTypeUser Create(string name) => new(module, 0, "Ns", name, TypeAttributes.Public | TypeAttributes.Forwarder, other);
			for (int i = 0; i < 100; i++)
				module.ExportedTypes.Add(Create("Type" + i));
			var expected = module.ExportedTypes[50];
			var errors = new List<Exception>();
			bool stop = false;
			Thread Start(Action action) {
				var thread = new Thread(() => {
					try {
						action();
					}
					catch (Exception ex) {
						lock (errors)
							errors.Add(ex);
					}
				}) { IsBackground = true };
				thread.Start();
				return thread;
			}
			var writer = Start(() => {
				for (int i = 0; !Volatile.Read(ref stop); i++) {
					module.ExportedTypes.Insert(0, Create("New" + i));
					module.ExportedTypes[0].TypeName = "Renamed" + i;
					module.ExportedTypes.RemoveAt(0);
				}
			});
			var readers = new Thread[3];
			for (int i = 0; i < readers.Length; i++) {
				readers[i] = Start(() => {
					var typeRef = new TypeRefUser(module, "Ns", "Type50", other);
					for (int j = 0; j < 5000; j++)
						Assert.Same(expected, FindRow(module, typeRef));
				});
			}
			foreach (var reader in readers)
				Assert.True(reader.Join(TimeSpan.FromSeconds(60)));
			Volatile.Write(ref stop, true);
			Assert.True(writer.Join(TimeSpan.FromSeconds(60)));
			Assert.Empty(errors);
		}
	}
}
