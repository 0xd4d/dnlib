// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.Dss;
using dnlib.DotNet.Writer;
using dnlib.PE;
using dnlib.TestUtils;
using dnlib.Tests.Writer;
using Xunit;
using static dnlib.Tests.Pdb.CraftedWindowsPdb;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// Several sequence points with the same offset in a Windows PDB (the F# compiler writes a visible and a hidden one). An
	/// instruction only has one sequence point.
	/// Fixed in this commit: it was always the last one, so the line of the visible one was lost if the last one was hidden.
	/// A portable PDB can't have them: an offset delta of 0 is a document record.
	/// </summary>
	public class WindowsPdbSameOffsetTests {
		const int Hidden = 0xFEEFEE;

		public static TheoryData<int[], int> SequencePointLines => new() {
			{ [7, Hidden], 7 },
			{ [Hidden, 7], 7 },
			{ [Hidden, Hidden, 7, Hidden, Hidden], 7 },
			{ [Hidden, Hidden], Hidden },
			// The last visible one
			{ [7, 8], 8 },
			{ [7, Hidden, 8, Hidden], 8 },
		};

		[Theory, MemberData(nameof(SequencePointLines))]
		public void VisibleSequencePointIsUsed(int[] lines, int expected) {
			// Every sequence point is in its own block. The last ones have another document.
			using var module = LoadOneMethodModule(CreateWithOneMethod(strings =>
				Concat(FileInfo([strings.Add("a.fs"), strings.Add("b.fs")]), Lines(0, 2, lines.Select((line, i) => (i < 2 ? 0U : 8U, 0U, (uint)line))))));
			Assert.Equal(expected, GetOneMethodSequencePoint(module)!.StartLine);
		}

		[Theory, MemberData(nameof(SequencePointLines))]
		public void BothReadersReturnTheSame(int[] lines, int expected) {
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "A Windows PDB can only be created on Windows");
			var written = WriteFileAndPdb(lines);
			foreach (var options in new[] { PdbReaderOptions.None, PdbReaderOptions.MicrosoftComReader }) {
				using var module = ModuleDefMD.Load(written.Image, new ModuleCreationOptions {
					PdbFileOrData = written.Pdb,
					PdbOptions = options,
					TryToLoadPdbFromDisk = false,
				});
				Assert.NotNull(module.PdbState);
				Assert.Equal(expected, GetOneMethodSequencePoint(module)!.StartLine);
			}
		}

		// dnlib's writer can't write them: the PDB is created by calling the native writer
		static CompiledAssembly WriteFileAndPdb(int[] lines) {
			var image = new MemoryStream();
			var pdb = new MemoryStream();
			var created = new CreatedModule();
			created.AddMethod("M1", OpCodes.Nop.ToInstruction(), OpCodes.Ret.ToInstruction());
			using (var module = ModuleDefMD.Load(created.Write())) {
				var options = new ModuleWriterOptions(module) { PdbOptions = PdbWriterOptions.Deterministic };
				options.WriterEvent += (sender, e) => {
					if (e.Event != ModuleWriterEvent.BeginWritePdb)
						return;
					// The test skips itself if this isn't Windows
#pragma warning disable CA1416
					using var symbolWriter = SymbolReaderWriterFactory.Create(PdbWriterOptions.None, pdb, "test.pdb")!;
#pragma warning restore CA1416
					symbolWriter.Initialize(e.Writer.Metadata);
					var document = symbolWriter.DefineDocument("test.fs", PdbDocumentConstants.LanguageFSharp, PdbDocumentConstants.LanguageVendorMicrosoft, PdbDocumentConstants.DocumentTypeText)!;
					symbolWriter.OpenMethod(new MDToken(dnlib.DotNet.MD.Table.Method, e.Writer.Metadata.GetRid(CreatedModule.GetType(module).FindMethod("M1")!)));
					symbolWriter.OpenScope(0);
					var ones = Enumerable.Repeat(1, lines.Length).ToArray();
					symbolWriter.DefineSequencePoints(document, (uint)lines.Length, offsets: new int[lines.Length], lines: lines, columns: ones, endLines: lines, endColumns: ones);
					symbolWriter.CloseScope(2);
					symbolWriter.CloseMethod();
					uint age = 1;
					symbolWriter.GetDebugInfo(ChecksumAlgorithm.SHA256, ref age, out _, out uint timeDateStamp, out _, out var codeViewData);
					e.Writer.DebugDirectory!.Add(codeViewData!, ImageDebugType.CodeView, majorVersion: 0, minorVersion: 0, timeDateStamp);
					symbolWriter.Close();
				};
				module.Write(image, options);
			}
			return new CompiledAssembly(image.ToArray(), pdb.ToArray());
		}
	}
}
