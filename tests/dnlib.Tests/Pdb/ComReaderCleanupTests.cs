// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.Dss;
using dnlib.IO;
using Xunit;

#pragma warning disable CA1416 // No COM class is created: the tests replace it with a .NET class, so they run on every OS

namespace dnlib.Tests.Pdb {
	// These tests replace the COM class that the COM PDB reader creates, so no other test may read a PDB at the same time
	[CollectionDefinition(Name, DisableParallelization = true)]
	public class ComReaderCleanupCollection {
		public const string Name = "ComReaderCleanup";
	}

	/// <summary>
	/// If the COM reader can't read the PDB, <see cref="SymbolReaderWriterFactory"/> destroys the reader and disposes
	/// the objects it gave to it: the PDB stream and the metadata importer (it owns native memory that the COM reader can
	/// have pointers to). The COM reader must be destroyed first. The native readers don't show in which order that
	/// happens, so <see cref="FakeComReader"/> is used instead of diasymreader.dll.
	/// </summary>
	[Collection(ComReaderCleanupCollection.Name)]
	public unsafe class ComReaderCleanupTests {
		const int E_FAIL = unchecked((int)0x80004005);

		// What the fake COM reader does and the events of the current test
		static Func<int> initialize = () => 0;
		static readonly List<string> events = new List<string>();

		sealed class PdbStream : DataReaderFactory {
			readonly DataReaderFactory factory;
			public PdbStream(byte[] data) => factory = ByteArrayDataReaderFactory.Create(data, filename: null);
			public override string? Filename => null;
			public override uint Length => factory.Length;
			public override DataReader CreateReader(uint offset, uint length) => factory.CreateReader(offset, length);
			public override void Dispose() {
				events.Add("PDB stream disposed");
				factory.Dispose();
			}
		}

		sealed class FakeComReader : ISymUnmanagedReader, ISymUnmanagedDispose {
			ReaderMetaDataImport? importer;

			public int Initialize(object importer, string? filename, string? searchPath, IStream pIStream) {
				this.importer = (ReaderMetaDataImport)importer;
				Assert.True(IsImporterAlive());
				return initialize();
			}

			// It throws if it has been disposed
			bool IsImporterAlive() =>
				Record.Exception(() => importer!.GetSigFromToken(new MDToken(Table.StandAloneSig, 1).Raw, null, null)) is null;

			public int Destroy() {
				// Like the native readers: only the first call does something
				if (importer is not null)
					events.Add(IsImporterAlive() ? "COM reader destroyed" : "COM reader destroyed after the importer was disposed");
				importer = null;
				return 0;
			}

			public void GetDocument(string url, Guid language, Guid languageVendor, Guid documentType, out ISymUnmanagedDocument pRetVal) => throw new NotImplementedException();
			public void GetDocuments(uint cDocs, out uint pcDocs, ISymUnmanagedDocument[]? pDocs) => throw new NotImplementedException();
			public int GetUserEntryPoint(out uint pToken) => throw new NotImplementedException();
			public void GetMethod(uint token, out ISymUnmanagedMethod retVal) => throw new NotImplementedException();
			public int GetMethodByVersion(uint token, int version, out ISymUnmanagedMethod pRetVal) => throw new NotImplementedException();
			public void GetVariables(uint parent, uint cVars, out uint pcVars, ISymUnmanagedVariable[]? pVars) => throw new NotImplementedException();
			public void GetGlobalVariables(uint cVars, out uint pcVars, ISymUnmanagedVariable[]? pVars) => throw new NotImplementedException();
			public void GetMethodFromDocumentPosition(ISymUnmanagedDocument document, uint line, uint column, out ISymUnmanagedMethod pRetVal) => throw new NotImplementedException();
			public void GetSymAttribute(uint parent, string name, uint cBuffer, out uint pcBuffer, byte[]? buffer) => throw new NotImplementedException();
			public void GetNamespaces(uint cNameSpaces, out uint pcNameSpaces, ISymUnmanagedNamespace[]? namespaces) => throw new NotImplementedException();
			public void UpdateSymbolStore(string filename, IStream pIStream) => throw new NotImplementedException();
			public void ReplaceSymbolStore(string filename, IStream pIStream) => throw new NotImplementedException();
			public void GetSymbolStoreFileName(uint cchName, out uint pcchName, char[]? szName) => throw new NotImplementedException();
			public void GetMethodsFromDocumentPosition(ISymUnmanagedDocument document, uint line, uint column, uint cMethod, out uint pcMethod, ISymUnmanagedMethod[]? pRetVal) => throw new NotImplementedException();
			public void GetDocumentVersion(ISymUnmanagedDocument pDoc, out int version, out bool pbCurrent) => throw new NotImplementedException();
			public void GetMethodVersion(ISymUnmanagedMethod pMethod, out int version) => throw new NotImplementedException();
		}

		// Reads a Windows PDB with the fake COM reader and returns what was destroyed and disposed, in order
		static string[] ReadPdb(Func<int> initializeComReader) {
			// The PDB of another module: its GUID isn't the one in the PE file
			var pdb = CraftedWindowsPdb.Create(new byte[] { 0 }, Array.Empty<CraftedWindowsPdb.NamedStream>(), (new byte[] { 0 }, Array.Empty<uint>()));
			var comClass = typeof(SymbolReaderWriterFactory).GetField("CorSymReader_Type", BindingFlags.Static | BindingFlags.NonPublic)!;
			var oldComClass = comClass.GetValue(null);
			events.Clear();
			initialize = initializeComReader;
			comClass.SetValue(null, typeof(FakeComReader));
			try {
				using (var module = ModuleDefMD.Load(DebugInfoSource.Compiled.Image, new ModuleCreationOptions { TryToLoadPdbFromDisk = false })) {
					var context = new PdbReaderContext(module.Metadata.PEImage, PdbReaderOptions.MicrosoftComReader | PdbReaderOptions.NoDiaSymReader);
					Assert.True(context.HasDebugInfo);
					Assert.Null(SymbolReaderWriterFactory.Create(context, module.Metadata, new PdbStream(pdb), out bool noComReader));
					Assert.False(noComReader);
				}
				return events.ToArray();
			}
			finally {
				comClass.SetValue(null, oldComClass);
			}
		}

		static void CheckOrder(string[] events) {
			Assert.Equal("COM reader destroyed", events[0]);
			Assert.Contains("PDB stream disposed", events);
			Assert.DoesNotContain("COM reader destroyed after the importer was disposed", events);
		}

		// Fixed in this commit: the PDB stream and the metadata importer were disposed before the COM reader was destroyed
		[Fact]
		public void ComReaderIsDestroyedFirstIfItCanNotReadThePdb() =>
			CheckOrder(ReadPdb(() => E_FAIL));

		// Fixed in this commit: the PDB stream and the metadata importer were disposed before the COM reader was destroyed
		[Fact]
		public void ComReaderIsDestroyedFirstIfItThrows() =>
			CheckOrder(ReadPdb(() => throw new COMException("Invalid PDB", E_FAIL)));

		// Fixed in this commit: the PDB stream was disposed before the COM reader was destroyed
		[Fact]
		public void ComReaderIsDestroyedFirstIfThePdbIsOfAnotherModule() =>
			CheckOrder(ReadPdb(() => 0));
	}
}
