// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// A token has 24 bits for the rid, so a table can have at most 0xFFFFFF rows. More rows used to be
	/// written without an error, and the tokens of the rows after that were tokens of other rows.
	/// </summary>
	public class TableRowLimitTests {
		const int MaxRows = 0x00FFFFFF;

		// Adds rows to a table after all tables were created by the writer, before they're checked
		static ModuleWriterOptions CreateOptions(ModuleDef module, Func<ModuleWriterBase, Action> getAddRow, int rows) {
			var options = new ModuleWriterOptions(module);
			options.WriterEvent += (sender, e) => {
				if (e.Event == ModuleWriterEvent.MDEndWriteMethodBodies) {
					var addRow = getAddRow(e.Writer);
					for (int i = 0; i < rows; i++)
						addRow();
				}
			};
			return options;
		}

		static Action AddModuleRefRow(ModuleWriterBase writer) {
			var table = writer.Metadata.TablesHeap.ModuleRefTable;
			var name = writer.Metadata.StringsHeap.Add("a.dll");
			return () => table.Create(new RawModuleRefRow(name));
		}

		[Fact]
		public void TableWithTheMaxNumberOfRowsIsWritten() {
			var created = new CreatedModule();
			var stream = new MemoryStream();
			created.Module.Write(stream, CreateOptions(created.Module, AddModuleRefRow, MaxRows));
			using var module = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal((uint)MaxRows, module.TablesStream.ModuleRefTable.Rows);
		}

		[Fact]
		public void TableWithMoreRowsIsAnError() {
			var created = new CreatedModule();
			var e = Assert.Throws<ModuleWriterException>(() => created.Module.Write(new MemoryStream(), CreateOptions(created.Module, AddModuleRefRow, MaxRows + 1)));
			Assert.Contains("Table ModuleRef has too many rows", e.Message, StringComparison.Ordinal);
		}

		[Fact]
		public void PortablePdbTableWithMoreRowsIsAnError() {
			var created = new CreatedModule();
			created.Module.CreatePdbState(dnlib.DotNet.Pdb.PdbFileKind.PortablePDB);
			var options = CreateOptions(created.Module, writer => {
				var table = writer.Metadata.DebugTablesHeap!.LocalVariableTable;
				return () => table.Create(new RawLocalVariableRow(0, 0, 0));
			}, MaxRows + 1);
			options.WritePdb = true;
			options.PdbFileName = "a.pdb";
			options.PdbStream = new MemoryStream();
			var e = Assert.Throws<ModuleWriterException>(() => created.Module.Write(new MemoryStream(), options));
			Assert.Contains("Table LocalVariable has too many rows", e.Message, StringComparison.Ordinal);
		}
	}
}
