// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Writer;
using dnlib.IO;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// The writer's tables heap: when its tables can't be changed anymore, which tables versions can hold
	/// generics, and what it tells a portable PDB about the tables of the module.
	/// </summary>
	public class TablesHeapTests {
		// Found by mutation testing: CalculateLength() wasn't tested to make every table read-only, as documented.
		[Fact]
		public void CalculatingTheLengthMakesEveryTableReadOnly() {
			var created = new CreatedModule();
			created.AddMethod("M", Instruction.Create(OpCodes.Ret));
			var options = new ModuleWriterOptions(created.Module);
			TablesHeap? tablesHeap = null;
			options.WriterEvent += (sender, e) => {
				if (e.Event != ModuleWriterEvent.MDEndCreateTables)
					return;
				tablesHeap = e.Writer.Metadata.TablesHeap;
				Assert.DoesNotContain(tablesHeap.Tables, table => table.IsReadOnly);
				tablesHeap.CalculateLength();
				Assert.All(tablesHeap.Tables, table => Assert.True(table.IsReadOnly, table.Table.ToString()));
			};
			created.Module.Write(new MemoryStream(), options);

			// Rows can't be added after the module has been written
			Assert.NotNull(tablesHeap);
			Assert.All(tablesHeap!.Tables, table => Assert.True(table.IsReadOnly, table.Table.ToString()));
			Assert.Throws<ModuleWriterException>(() => tablesHeap.ModuleRefTable.Create(new RawModuleRefRow(0)));
			Assert.Throws<ModuleWriterException>(() => tablesHeap.TypeDefTable.Add(new RawTypeDefRow(0, 0, 0, 0, 1, 1)));
		}

		public enum GenericRows {
			None,
			// A generic type: GenericParam rows
			GenericType,
			// A call of a generic method of another assembly: only a MethodSpec row
			GenericMethodCall,
		}

		static CreatedModule CreateModule(GenericRows genericRows) {
			var created = new CreatedModule();
			var module = created.Module;
			switch (genericRows) {
			case GenericRows.GenericType:
				var type = new TypeDefUser("Ns", "Generic`1", module.CorLibTypes.Object.TypeDefOrRef);
				type.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
				module.Types.Add(type);
				break;
			case GenericRows.GenericMethodCall:
				// System.Activator.CreateInstance<object>()
				var activator = new TypeRefUser(module, "System", "Activator", module.CorLibTypes.AssemblyRef);
				var createInstance = new MemberRefUser(module, "CreateInstance", MethodSig.CreateStaticGeneric(1, new GenericMVar(0)), activator);
				var methodSpec = new MethodSpecUser(createInstance, new GenericInstMethodSig(module.CorLibTypes.Object));
				created.AddMethod("M", Instruction.Create(OpCodes.Call, methodSpec), Instruction.Create(OpCodes.Pop), Instruction.Create(OpCodes.Ret));
				break;
			}
			return created;
		}

		static byte[] Write(ModuleDef module, byte major, byte minor) {
			var options = new ModuleWriterOptions(module);
			options.MetadataOptions.TablesHeapOptions.MajorVersion = major;
			options.MetadataOptions.TablesHeapOptions.MinorVersion = minor;
			var stream = new MemoryStream();
			module.Write(stream, options);
			return stream.ToArray();
		}

		// Found by mutation testing: it wasn't tested that tables v1.0 (and older) can't have generic rows, also
		// when the only generic row is a MethodSpec row.
		[Theory]
		[InlineData(GenericRows.GenericType, 1, 0)]
		[InlineData(GenericRows.GenericMethodCall, 1, 0)]
		[InlineData(GenericRows.GenericType, 0, 9)]
		public void TablesWithoutGenericsCantHaveGenericRows(GenericRows genericRows, byte major, byte minor) {
			var created = CreateModule(genericRows);
			var e = Assert.Throws<ModuleWriterException>(() => Write(created.Module, major, minor));
			Assert.Contains("generic", e.Message, StringComparison.Ordinal);
		}

		// Generics are supported since v1.1
		[Theory]
		[InlineData(GenericRows.None, 1, 0)]
		[InlineData(GenericRows.GenericType, 1, 1)]
		[InlineData(GenericRows.GenericMethodCall, 1, 1)]
		[InlineData(GenericRows.GenericType, 2, 0)]
		public void TablesWithGenericsCanHaveGenericRows(GenericRows genericRows, byte major, byte minor) {
			var created = CreateModule(genericRows);
			using (var module = ModuleDefMD.Load(Write(created.Module, major, minor))) {
				Assert.Equal((ushort)((major << 8) | minor), module.TablesStream.Version);
				Assert.Equal(genericRows == GenericRows.GenericType ? 1U : 0, module.TablesStream.GenericParamTable.Rows);
				Assert.Equal(genericRows == GenericRows.GenericMethodCall ? 1U : 0, module.TablesStream.MethodSpecTable.Rows);
			}
		}

		static byte[] WriteWithPortablePdb(ModuleDef module, out byte[] pdb) {
			module.CreatePdbState(PdbFileKind.PortablePDB);
			var options = new ModuleWriterOptions(module) {
				WritePdb = true,
				PdbFileName = "Created.pdb",
				PdbStream = new MemoryStream(),
			};
			var stream = new MemoryStream();
			module.Write(stream, options);
			pdb = ((MemoryStream)options.PdbStream).ToArray();
			return stream.ToArray();
		}

		static dnlib.DotNet.MD.Metadata ReadPdbMetadata(byte[] pdb) =>
			MetadataFactory.CreateStandalonePortablePDB(ByteArrayDataReaderFactory.Create(pdb, filename: null), verify: true);

		// Found by mutation testing: the #Pdb stream wasn't tested to list every table of the module and its
		// number of rows (a reader needs them to know the size of the columns that refer to the module's rows).
		[Fact]
		public void PortablePdbListsTheTablesOfTheModule() {
			var created = new CreatedModule();
			created.AddField("F", created.Module.CorLibTypes.Int32);
			created.AddMethod("M1", Instruction.Create(OpCodes.Ret));
			created.AddMethod("M2", Instruction.Create(OpCodes.Ret));
			var image = WriteWithPortablePdb(created.Module, out var pdb);

			using (var module = ModuleDefMD.Load(image))
			using (var pdbMetadata = ReadPdbMetadata(pdb)) {
				var tables = module.TablesStream;
				var pdbStream = pdbMetadata.PdbStream!;
				Assert.Equal(tables.ValidMask, pdbStream.ReferencedTypeSystemTables);
				// Module, TypeRef, TypeDef, Field, Method, MemberRef (the constructor of an attribute), Assembly and AssemblyRef
				Assert.True(tables.ValidMask is not 0 and not 1);
				for (int i = 0; i < 0x40; i++) {
					var table = tables.Get((Table)i);
					Assert.Equal(table?.Rows ?? 0, pdbStream.TypeSystemTableRows[i]);
				}
				Assert.Equal(2U, pdbStream.TypeSystemTableRows[(int)Table.Method]);
			}
		}

		// Found by mutation testing: it wasn't tested that the columns of a portable PDB that refer to rows of the
		// module are 4 bytes if the module has many rows. CustomDebugInformation.Parent is a coded index with 5 tag
		// bits, so 2048 fields make it 4 bytes.
		[Fact]
		public void ColumnsOfAPortablePdbThatReferToManyRowsOfTheModuleAreBig() {
			var created = new CreatedModule();
			for (int i = 0; i < 2048; i++)
				created.AddField("F" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), created.Module.CorLibTypes.Int32);
			var sourceLink = Encoding.UTF8.GetBytes("{\"documents\":{\"/_/*\":\"https://example.com/*\"}}");
			created.Module.CustomDebugInfos.Add(new PdbSourceLinkCustomDebugInfo(sourceLink));
			var image = WriteWithPortablePdb(created.Module, out var pdb);

			using (var pdbMetadata = ReadPdbMetadata(pdb)) {
				var cdiTable = pdbMetadata.TablesStream.CustomDebugInformationTable;
				Assert.Equal(1U, cdiTable.Rows);
				Assert.Equal(4, cdiTable.TableInfo.Columns[0].Size);
			}
			using (var module = ModuleDefMD.Load(image, new ModuleCreationOptions { PdbFileOrData = pdb })) {
				Assert.Equal(2048, CreatedModule.GetType(module).Fields.Count);
				var info = Assert.Single(module.CustomDebugInfos);
				Assert.Equal(sourceLink, Assert.IsType<PdbSourceLinkCustomDebugInfo>(info).FileBlob);
			}
		}
	}
}
