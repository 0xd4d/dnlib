// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.ComTypes;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.Dss;
using dnlib.Tests.Writer;
using dnlib.TestUtils;
using Xunit;

#pragma warning disable CA1416 // No COM class is created: .NET classes are used, so the tests run on every OS

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The native reader's list of documents has no checksums if it's a C++/CLI file, only the documents of the sequence
	/// points have them. dnlib added a second document with the checksum when a method body was read.
	/// Fixed in this commit: the documents have the checksums before a method body is read.
	/// </summary>
	public class ComReaderCheckSumTests {
		static readonly Guid MD5 = new("406EA660-64CF-4C82-B6F0-42D48172A799");
		static readonly byte[] checkSum = [.. Enumerable.Range(1, 16).Select(a => (byte)a)];

		static FakeComDocument CreateDocument(byte[] checkSum) => new("a.cpp", checkSum.Length == 0 ? default : MD5, checkSum);

		// The document of method N is sequencePointCheckSums[N]. It has no debug info if it's null.
		sealed class FakeComReader : ISymUnmanagedReader {
			readonly byte[]?[] sequencePointCheckSums;
			public FakeComReader(byte[]?[] sequencePointCheckSums) => this.sequencePointCheckSums = sequencePointCheckSums;

			public void GetDocuments(uint cDocs, out uint pcDocs, ISymUnmanagedDocument[]? pDocs) {
				pcDocs = 1;
				if (pDocs is { Length: > 0 })
					pDocs[0] = CreateDocument([]);
			}

			public int GetUserEntryPoint(out uint pToken) {
				pToken = 0;
				return 0;
			}

			public int GetMethodByVersion(uint token, int version, out ISymUnmanagedMethod pRetVal) {
				uint index = (token & 0x00FFFFFF) - 1;
				pRetVal = null!;
				if (index >= sequencePointCheckSums.Length || sequencePointCheckSums[index] is not byte[] checkSum)
					return unchecked((int)0x80004005);
				pRetVal = new FakeComMethod(CreateDocument(checkSum));
				return 0;
			}

			public void GetSymAttribute(uint parent, string name, uint cBuffer, out uint pcBuffer, byte[]? buffer) => pcBuffer = 0;
			public void GetDocument(string url, Guid language, Guid languageVendor, Guid documentType, out ISymUnmanagedDocument pRetVal) => throw new NotImplementedException();
			public void GetMethod(uint token, out ISymUnmanagedMethod retVal) => throw new NotImplementedException();
			public void GetVariables(uint parent, uint cVars, out uint pcVars, ISymUnmanagedVariable[]? pVars) => throw new NotImplementedException();
			public void GetGlobalVariables(uint cVars, out uint pcVars, ISymUnmanagedVariable[]? pVars) => throw new NotImplementedException();
			public void GetMethodFromDocumentPosition(ISymUnmanagedDocument document, uint line, uint column, out ISymUnmanagedMethod pRetVal) => throw new NotImplementedException();
			public void GetNamespaces(uint cNameSpaces, out uint pcNameSpaces, ISymUnmanagedNamespace[]? namespaces) => throw new NotImplementedException();
			public int Initialize(object importer, string? filename, string? searchPath, IStream pIStream) => throw new NotImplementedException();
			public void UpdateSymbolStore(string filename, IStream pIStream) => throw new NotImplementedException();
			public void ReplaceSymbolStore(string filename, IStream pIStream) => throw new NotImplementedException();
			public void GetSymbolStoreFileName(uint cchName, out uint pcchName, char[]? szName) => throw new NotImplementedException();
			public void GetMethodsFromDocumentPosition(ISymUnmanagedDocument document, uint line, uint column, uint cMethod, out uint pcMethod, ISymUnmanagedMethod[]? pRetVal) => throw new NotImplementedException();
			public void GetDocumentVersion(ISymUnmanagedDocument pDoc, out int version, out bool pbCurrent) => throw new NotImplementedException();
			public void GetMethodVersion(ISymUnmanagedMethod pMethod, out int version) => throw new NotImplementedException();
		}

		// It has one sequence point
		sealed class FakeComMethod : ISymUnmanagedMethod {
			readonly ISymUnmanagedDocument document;
			public FakeComMethod(ISymUnmanagedDocument document) => this.document = document;

			public int GetSequencePointCount(out uint pRetVal) {
				pRetVal = 1;
				return 0;
			}

			public int GetSequencePoints(uint cPoints, out uint pcPoints, int[]? offsets, ISymUnmanagedDocument[]? documents, int[]? lines, int[]? columns, int[]? endLines, int[]? endColumns) {
				pcPoints = 1;
				documents![0] = document;
				lines![0] = endLines![0] = 1;
				return 0;
			}

			public void GetRootScope(out ISymUnmanagedScope pRetVal) => pRetVal = null!;
			public void GetToken(out uint pToken) => throw new NotImplementedException();
			public void GetScopeFromOffset(uint offset, out ISymUnmanagedScope pRetVal) => throw new NotImplementedException();
			public void GetOffset(ISymUnmanagedDocument document, uint line, uint column, out uint pRetVal) => throw new NotImplementedException();
			public void GetRanges(ISymUnmanagedDocument document, uint line, uint column, uint cRanges, out uint pcRanges, int[]? ranges) => throw new NotImplementedException();
			public void GetParameters(uint cParams, out uint pcParams, ISymUnmanagedVariable[]? parameters) => throw new NotImplementedException();
			public void GetNamespace(out ISymUnmanagedNamespace pRetVal) => throw new NotImplementedException();
			public void GetSourceStartEnd(ISymUnmanagedDocument[] docs, int[] lines, int[] columns, out bool pRetVal) => throw new NotImplementedException();
		}

		static ModuleDefMD LoadModule(params byte[]?[] sequencePointCheckSums) {
			var created = new CreatedModule();
			for (int i = 0; i < sequencePointCheckSums.Length; i++)
				created.AddMethod("M" + (char)('0' + i), OpCodes.Nop.ToInstruction(), OpCodes.Ret.ToInstruction());
			var module = ModuleDefMD.Load(created.Write());
			module.LoadPdb(new SymbolReaderImpl(new FakeComReader(sequencePointCheckSums), []));
			return module;
		}

		static IEnumerable<PdbDocument> GetDocumentsOfSequencePoints(ModuleDef module) =>
			CreatedModule.GetType(module).Methods.Select(a => a.Body!.GetSequencePoint(a.Body.Instructions[0])?.Document).OfType<PdbDocument>();

		// A module can use a file without having its checksum
		[Fact]
		public void DocumentHasTheFirstCheckSumOfTheSequencePoints() {
			using var module = LoadModule(null, [], checkSum, [9]);
			var document = Assert.Single(module.PdbState!.Documents);
			Assert.Equal(checkSum, document.CheckSum);
			Assert.Equal(MD5, document.CheckSumAlgorithmId);

			var documents = GetDocumentsOfSequencePoints(module).ToList();
			Assert.Equal(3, documents.Count);
			Assert.All(documents, a => Assert.Same(document, a));
			Assert.Same(document, Assert.Single(module.PdbState.Documents));
		}

		[Fact]
		public void DocumentWithoutAnyCheckSumHasNone() {
			using var module = LoadModule([], []);
			var document = Assert.Single(module.PdbState!.Documents);
			Assert.All(GetDocumentsOfSequencePoints(module), a => Assert.Same(document, a));
			Assert.Empty(document.CheckSum);
		}

		// Reading a body doesn't change the document
		[Fact]
		public void CheckSumThatTheUserRemovedIsNotAddedAgain() {
			using var module = LoadModule(checkSum, checkSum);
			var document = Assert.Single(module.PdbState!.Documents);
			var methods = CreatedModule.GetType(module).Methods;
			Assert.NotNull(methods[0].Body);
			document.CheckSum = [];
			document.CheckSumAlgorithmId = default;
			Assert.NotNull(methods[1].Body);
			Assert.Empty(document.CheckSum);
			Assert.Equal(default, document.CheckSumAlgorithmId);
			Assert.All(GetDocumentsOfSequencePoints(module), a => Assert.Same(document, a));
		}

		// The writer adds the documents before it reads the bodies
		[Fact]
		public void DocumentIsWrittenOnceIfNoBodyWasRead() {
			using var module = LoadModule(checkSum, checkSum);
			module.PdbState!.PdbFileKind = PdbFileKind.PortablePDB;
			var written = RoundTrip.WriteWithPortablePdb(module);
			using var module2 = ModuleDefMD.Load(written.Image, new ModuleCreationOptions { PdbFileOrData = written.Pdb });
			Assert.Equal(checkSum, Assert.Single(module2.PdbState!.Documents).CheckSum);
		}
	}
}
