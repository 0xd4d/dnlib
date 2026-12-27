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

		// The list of the last type is empty, and the rid after the last of 0xFFFF fields doesn't fit in 2 bytes
		[Theory]
		[InlineData(0xFFFE, false)]
		[InlineData(0xFFFF, true)]
		[InlineData(0x10000, false)]
		public void AnEmptyListAfter65535RowsIsAnError(int count, bool isError) {
			var created = new CreatedModule();
			for (int i = 0; i < count; i++)
				created.AddField("F", created.Module.CorLibTypes.Int32);
			var last = new TypeDefUser("Ns", "Last", created.Module.CorLibTypes.Object.TypeDefOrRef);
			created.Module.Types.Add(last);
			if (isError)
				Assert.Contains("UseENC", Assert.Throws<ModuleWriterException>(() => created.Write()).Message, StringComparison.Ordinal);
			else
				created.Write();

			if (isError) {
				var options = new ModuleWriterOptions(created.Module);
				options.MetadataOptions.TablesHeapOptions.UseENC = true;
				created.Module.Write(new MemoryStream(), options);
				// The last type isn't empty
				created.Type.Fields.RemoveAt(0);
				last.Fields.Add(new FieldDefUser("F", new FieldSig(created.Module.CorLibTypes.Int32), FieldAttributes.Public));
				created.Write();
			}
		}

		sealed class WarningCounter : ILogger {
			public int Count;
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				Assert.NotEqual(LoggerEvent.Error, loggerEvent);
				if (loggerEvent == LoggerEvent.Warning)
					Count++;
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent > LoggerEvent.Warning;
		}

		// The same with the locals of a portable PDB. The module works, so it's a warning.
		[Theory]
		[InlineData(0xFFFE, false, 0)]
		[InlineData(0xFFFF, false, 1)]
		[InlineData(0xFFFF, true, 0)]
		[InlineData(0x10000, false, 0)]
		public void AnEmptyScopeAfter65535PdbConstantsIsAWarning(int count, bool lastHasAConstant, int warnings) {
			var created = new CreatedModule();
			created.Module.SetPdbState(new dnlib.DotNet.Pdb.PdbState(created.Module, dnlib.DotNet.Pdb.PdbFileKind.PortablePDB));
			var int32 = created.Module.CorLibTypes.Int32;
			for (int i = 0; i < 2; i++) {
				var body = created.AddMethod("Method" + i, dnlib.DotNet.Emit.OpCodes.Ret.ToInstruction()).Body!;
				var scope = new dnlib.DotNet.Pdb.PdbScope { Start = body.Instructions[0] };
				int constants = i == 0 ? count - (lastHasAConstant ? 1 : 0) : lastHasAConstant ? 1 : 0;
				for (int j = 0; j < constants; j++)
					scope.Constants.Add(new dnlib.DotNet.Pdb.PdbConstant("C", int32, 1));
				// The root scope isn't written if it's empty, a scope with a namespace or a local is
				if (constants == 0) {
					var local = new dnlib.DotNet.Emit.Local(int32, "local");
					body.Variables.Add(local);
					scope.Variables.Add(new dnlib.DotNet.Pdb.PdbLocal(local, "local", 0));
				}
				body.PdbMethod = new dnlib.DotNet.Pdb.PdbMethod { Scope = scope };
			}
			var logger = new WarningCounter();
			var options = new ModuleWriterOptions(created.Module) { WritePdb = true, PdbStream = new MemoryStream(), PdbFileName = "Created.pdb", Logger = logger, MetadataLogger = logger };
			created.Module.Write(new MemoryStream(), options);
			Assert.Equal(warnings, logger.Count);
		}
	}
}
