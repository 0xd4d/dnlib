// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection.Metadata;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The documents (source files) of a <see cref="PdbState"/>. dnlib reads the debug info of a method when
	/// its body is read for the first time, and the sequence points must then get the documents that the
	/// <see cref="PdbState"/> already has, even if the user has changed them.
	/// </summary>
	public class PdbDocumentTests {
		static PdbDocument CreateDocument(string url) =>
			new PdbDocument(url, PdbDocumentConstants.LanguageCSharp, PdbDocumentConstants.LanguageVendorMicrosoft, PdbDocumentConstants.DocumentTypeText, Guid.Empty, Array.Empty<byte>());

		static IEnumerable<PdbDocument> GetDocumentsOfSequencePoints(ModuleDef module) =>
			module.GetTypes().SelectMany(a => a.Methods).SelectMany(a => a.Body!.Instructions).Select(a => a.SequencePoint?.Document).OfType<PdbDocument>().Distinct();

		static List<string> ReadDocumentNamesWithSrm(byte[] pdb) {
			using (var provider = MetadataReaderProvider.FromPortablePdbImage(ImmutableArray.Create(pdb))) {
				var reader = provider.GetMetadataReader();
				return reader.Documents.Select(a => reader.GetString(reader.GetDocument(a).Name)).ToList();
			}
		}

		[Fact]
		public void SequencePointsUseTheDocumentOfThePdbState() {
			using (var module = DebugInfoSource.Load()) {
				var document = module.PdbState!.Documents.Single();
				Assert.Equal("DebugInfo.cs", document.Url);

				Assert.Same(document, GetDocumentsOfSequencePoints(module).Single());
			}
		}

		// Fixed in 1d1885e0 (issue 566): the method bodies looked for their document by its name. If the name
		// was changed before the bodies were read, a second document with the old name was added, and the
		// writer threw.
		[Fact]
		public void DocumentCanBeRenamedBeforeTheMethodBodiesAreRead() {
			using (var module = DebugInfoSource.Load()) {
				var document = module.PdbState!.Documents.Single();
				document.Url = "Renamed.cs";

				Assert.Same(document, GetDocumentsOfSequencePoints(module).Single());
				Assert.Same(document, module.PdbState.Documents.Single());
				var written = RoundTrip.WriteWithPortablePdb(module);
				Assert.Equal(new[] { "Renamed.cs" }, ReadDocumentNamesWithSrm(written.Pdb!));
			}
		}

		// Fixed in 690f4cff: the documents were keys of a dictionary, and the key is the name, the language and
		// the checksum. A document that was changed wasn't found anymore.
		[Fact]
		public void ChangedDocumentIsStillFound() {
			using (var module = DebugInfoSource.Load()) {
				var pdbState = module.PdbState!;
				var document = pdbState.Documents.Single();
				document.Url = "Renamed.cs";
				document.Language = PdbDocumentConstants.LanguageVisualBasic;
				document.CheckSum = new byte[] { 1, 2, 3 };

				Assert.Same(document, pdbState.GetExisting(document));
				Assert.Same(document, pdbState.Add(document));
				Assert.Same(document, pdbState.Documents.Single());
				Assert.True(pdbState.Remove(document));
				Assert.False(pdbState.HasDocuments);
				Assert.False(pdbState.Remove(document));
			}
		}

		// Fixed in bd7e8856: the removed document was a new document for the PdbState when it was added again,
		// so the method bodies created another one with the old name
		[Fact]
		public void DocumentCanBeRemovedChangedAndAddedAgain() {
			using (var module = DebugInfoSource.Load()) {
				var pdbState = module.PdbState!;
				var document = pdbState.Documents.Single();
				Assert.True(pdbState.Remove(document));
				document.Url = "Renamed.cs";
				pdbState.Add(document);

				Assert.Same(document, GetDocumentsOfSequencePoints(module).Single());
				Assert.Same(document, pdbState.Documents.Single());
			}
		}

		// If the document of the PDB file was removed and the user added an equal document (another instance),
		// the method bodies that are read later use the user's document
		[Fact]
		public void RemovedDocumentIsReplacedByAnEqualDocumentThatWasAdded() {
			using (var module = DebugInfoSource.Load()) {
				var pdbState = module.PdbState!;
				var document = pdbState.Documents.Single();
				Assert.True(pdbState.Remove(document));
				var copy = new PdbDocument(document.Url, document.Language, document.LanguageVendor, document.DocumentType, document.CheckSumAlgorithmId, document.CheckSum);
				Assert.Same(copy, pdbState.Add(copy));

				Assert.Same(copy, GetDocumentsOfSequencePoints(module).Single());
				Assert.Same(copy, pdbState.Documents.Single());
			}
		}

		// Fixed in 586b5d2b: only the names were compared, and the case of the letters was ignored. Two
		// documents with other checksums or languages are two rows in the PDB file.
		[Fact]
		public void DocumentsAreEqualIfNameLanguageAndChecksumAreEqual() {
			var document = CreateDocument("File.cs");

			Assert.Equal(document, CreateDocument("File.cs"));
			Assert.Equal(document.GetHashCode(), CreateDocument("File.cs").GetHashCode());
			Assert.NotEqual(document, CreateDocument("file.cs"));

			var otherLanguage = CreateDocument("File.cs");
			otherLanguage.Language = PdbDocumentConstants.LanguageVisualBasic;
			Assert.NotEqual(document, otherLanguage);

			var otherChecksum = CreateDocument("File.cs");
			otherChecksum.CheckSum = new byte[] { 1 };
			Assert.NotEqual(document, otherChecksum);

			var otherChecksumAlgorithm = CreateDocument("File.cs");
			otherChecksumAlgorithm.CheckSumAlgorithmId = PdbDocumentConstants.HashSHA256;
			Assert.NotEqual(document, otherChecksumAlgorithm);
		}

		[Fact]
		public void AddingAnEqualDocumentReturnsTheExistingOne() {
			using (var module = DebugInfoSource.Load()) {
				var pdbState = module.PdbState!;
				var document = pdbState.Add(CreateDocument("New.cs"));

				Assert.Same(document, pdbState.Add(CreateDocument("New.cs")));
				Assert.Same(document, pdbState.GetExisting(CreateDocument("New.cs")));
				Assert.Null(pdbState.GetExisting(CreateDocument("new.cs")));
				Assert.NotSame(document, pdbState.Add(CreateDocument("new.cs")));
				Assert.Equal(new[] { "DebugInfo.cs", "New.cs", "new.cs" }, pdbState.Documents.Select(a => a.Url).OrderBy(a => a, StringComparer.Ordinal));
			}
		}

		// Documents that only differ in the case of their names are all written
		[Fact]
		public void DocumentsWithNamesThatOnlyDifferInCaseAreAllWritten() {
			using (var module = DebugInfoSource.Load()) {
				var sequencePoints = DebugInfoSource.GetMethod(module, "Sum").Body!.Instructions.Select(a => a.SequencePoint).OfType<dnlib.DotNet.Pdb.SequencePoint>().ToList();
				sequencePoints[0].Document = module.PdbState!.Add(CreateDocument("debuginfo.cs"));
				sequencePoints[1].Document = module.PdbState.Add(CreateDocument("DEBUGINFO.cs"));

				var written = RoundTrip.WriteWithPortablePdb(module);

				Assert.Equal(new[] { "DEBUGINFO.cs", "DebugInfo.cs", "debuginfo.cs" }, ReadDocumentNamesWithSrm(written.Pdb!).OrderBy(a => a, StringComparer.Ordinal));
			}
		}

		// A document that a sequence point uses is written even if it was removed from the list of documents
		[Fact]
		public void AllDocumentsCanBeRemovedButTheOnesOfSequencePointsAreStillWritten() {
			using (var module = DebugInfoSource.Load()) {
				var state = module.PdbState!;
				state.Add(CreateDocument("Unused.cs"));

				var removed = state.RemoveAllDocuments(returnDocs: true)!;

				Assert.Equal(new[] { "DebugInfo.cs", "Unused.cs" }, removed.Select(a => a.Url).OrderBy(a => a, StringComparer.Ordinal));
				Assert.Empty(state.Documents);
				Assert.Null(state.RemoveAllDocuments(returnDocs: false));
				var written = RoundTrip.WriteWithPortablePdb(module);
				Assert.Equal(new[] { "DebugInfo.cs" }, ReadDocumentNamesWithSrm(written.Pdb!));
			}
		}

		[Fact]
		public void NoDocumentIsWrittenIfTheSequencePointsAreRemovedToo() {
			using (var module = DebugInfoSource.Load()) {
				foreach (var instruction in module.GetTypes().SelectMany(a => a.Methods).SelectMany(a => a.Body!.Instructions))
					instruction.SequencePoint = null;
				module.PdbState!.RemoveAllDocuments();

				var written = RoundTrip.WriteWithPortablePdb(module);

				Assert.Empty(ReadDocumentNamesWithSrm(written.Pdb!));
			}
		}

		// A document created without values has an empty URL and checksum, and isn't equal to something else
		[Fact]
		public void ANewDocumentIsEmpty() {
			var document = new PdbDocument();

			Assert.Equal(string.Empty, document.Url);
			Assert.Empty(document.CheckSum);
			Assert.Empty(document.CustomDebugInfos);
			Assert.False(document.Equals("not a document"));
		}

		// A document that was changed after it was added is found by its new values. Another document with its
		// old values is then a new document.
		[Fact]
		public void DocumentIsFoundByTheValuesItHasNow() {
			var pdbState = new PdbState(new ModuleDefUser("Module"), PdbFileKind.PortablePDB);
			var first = pdbState.Add(CreateDocument("a.cs"));
			var second = pdbState.Add(CreateDocument("b.cs"));
			first.Url = "c.cs";
			// Now second has the values of first
			second.Url = "c.cs";

			var newA = pdbState.Add(CreateDocument("a.cs"));
			Assert.NotSame(first, newA);
			Assert.Equal("a.cs", newA.Url);
			var newB = pdbState.Add(CreateDocument("b.cs"));
			Assert.NotSame(second, newB);
			Assert.Same(first, pdbState.GetExisting(CreateDocument("c.cs")));

			Assert.True(pdbState.Remove(second));
			Assert.True(pdbState.Remove(first));
			Assert.Null(pdbState.GetExisting(CreateDocument("c.cs")));
			Assert.Equal(new[] { "a.cs", "b.cs" }, pdbState.Documents.Select(a => a.Url).OrderBy(a => a, StringComparer.Ordinal));
		}

		[Fact]
		public void NullArgumentsThrow() {
			var module = new ModuleDefUser("Module");
			Assert.Throws<ArgumentNullException>(() => new PdbState(null!, PdbFileKind.PortablePDB));
			Assert.Throws<ArgumentNullException>(() => new PdbState(null!, null!));
			Assert.Throws<ArgumentNullException>(() => new PdbDocument((dnlib.DotNet.Pdb.Symbols.SymbolDocument)null!));
			var pdbState = new PdbState(module, PdbFileKind.PortablePDB);
			Assert.Throws<ArgumentNullException>(() => pdbState.Add(null!));
			Assert.Throws<ArgumentNullException>(() => pdbState.GetExisting(null!));
			Assert.Throws<ArgumentNullException>(() => pdbState.Remove(null!));
		}

		// A sequence point created with only a document has no lines. A clone has the same document and lines.
		[Fact]
		public void SequencePointCanBeCreatedWithADocumentAndCloned() {
			var document = CreateDocument("a.cs");
			var sequencePoint = new dnlib.DotNet.Pdb.SequencePoint(document);
			Assert.Same(document, sequencePoint.Document);
			Assert.Equal(0, sequencePoint.StartLine);

			sequencePoint.StartLine = 1;
			sequencePoint.StartColumn = 2;
			sequencePoint.EndLine = 3;
			sequencePoint.EndColumn = 4;
			var clone = sequencePoint.Clone();
			Assert.NotSame(sequencePoint, clone);
			Assert.Same(document, clone.Document);
			Assert.Equal((1, 2, 3, 4), (clone.StartLine, clone.StartColumn, clone.EndLine, clone.EndColumn));
		}
	}
}
