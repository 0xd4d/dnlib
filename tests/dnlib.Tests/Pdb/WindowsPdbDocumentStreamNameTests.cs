// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.Linq;
using System.Text;
using dnlib.DotNet.Pdb;
using dnlib.Tests.Writer;
using Xunit;
using static dnlib.Tests.Pdb.CraftedWindowsPdb;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The managed Windows PDB reader finds the stream of a document (language, checksum, source code) with the
	/// document's name. The native writer names the stream with the lower case name, but two names that are the
	/// same if the case is ignored can be two lower case names with a stream each, and it doesn't change every
	/// char that .NET changes. What the native writer does was checked on Windows with
	/// Microsoft.DiaSymReader.Native and with .NET Framework's diasymreader.dll.
	/// </summary>
	public class WindowsPdbDocumentStreamNameTests {
		static byte[] Checksum(int value) => [.. Enumerable.Repeat((byte)value, 32)];

		// A PDB whose method ('nop; ret') has a sequence point in firstName (nop) and one in secondName (ret).
		// The document streams have the names "/src/files/" + streamNames[i], and their checksum is 32 bytes
		// with the value i + 1.
		static byte[] CreatePdb(string firstName, string secondName, params string[] streamNames) {
			var strings = new Strings();
			var lines = Concat(FileInfo(new[] { strings.Add(firstName), strings.Add(secondName) }),
				Lines(0, 2, new[] { (0U, 0U, 10U), (8U, 1U, 20U) }));
			var nameData = new List<byte>(Encoding.UTF8.GetBytes("/names\0"));
			var namedStreams = new List<NamedStream> { new(0, StringTableStream) };
			var documents = new List<byte[]>();
			for (int i = 0; i < streamNames.Length; i++) {
				namedStreams.Add(new((uint)nameData.Count, (uint)(6 + i)));
				nameData.AddRange(Encoding.UTF8.GetBytes("/src/files/" + streamNames[i] + "\0"));
				documents.Add(Concat(PdbDocumentConstants.LanguageCSharp.ToByteArray(), PdbDocumentConstants.LanguageVendorMicrosoft.ToByteArray(),
					PdbDocumentConstants.DocumentTypeText.ToByteArray(), PdbDocumentConstants.HashSHA256.ToByteArray(),
					[32, 0, 0, 0], new byte[4], Checksum(i + 1)));
			}
			return Create([.. nameData], [.. namedStreams], strings.ToTable(), Function(0x06000001, 0, 2, 4), lines, [.. documents]);
		}

		// The first byte of the checksums of the two documents, 0 if a document has no checksum
		static (int first, int second) ReadChecksums(byte[] pdb, string firstName, string secondName) {
			using var module = LoadOneMethodModule(pdb);
			var body = CreatedModule.GetType(module).FindMethod("M1")!.Body!;
			var first = body.GetSequencePoint(body.Instructions[0])!.Document;
			var second = body.GetSequencePoint(body.Instructions[1])!.Document;
			Assert.Equal(firstName, first.Url);
			Assert.Equal(secondName, second.Url);
			return (first.CheckSum.Length == 0 ? 0 : first.CheckSum[0], second.CheckSum.Length == 0 ? 0 : second.CheckSum[0]);
		}

		// Fixed in this commit: the names of the streams were compared without case, so both documents got the
		// stream (the checksum) of one of them
		[Theory]
		// Small sigma and final sigma: both are capital sigma in upper case
		[InlineData("\u03C3.cs", "\u03C2.cs")]
		[InlineData("\u03C2.cs", "\u03C3.cs")]
		// Micro sign and small mu: both are capital mu in upper case
		[InlineData("\u00B5.cs", "\u03BC.cs")]
		// The native writer doesn't change U+01C5 (capital D with small z with caron), U+01C6 is its lower case char
		[InlineData("\u01C5.cs", "\u01C6.cs")]
		// The native writer doesn't change the kelvin sign, .NET's lower case char is k
		[InlineData("\u212A.cs", "k.cs")]
		[InlineData("k.cs", "\u212A.cs")]
		// It doesn't change capital theta symbol (.NET: small theta) and capital sharp s (.NET: small sharp s)
		[InlineData("\u03F4.cs", "\u03B8.cs")]
		[InlineData("\u1E9E.cs", "\u00DF.cs")]
		public void LowerCaseNamesThatAreEqualWithoutCaseHaveTheirOwnStreams(string firstName, string secondName) {
			var pdb = CreatePdb(firstName, secondName, firstName, secondName);

			Assert.Equal((1, 2), ReadChecksums(pdb, firstName, secondName));
			// The other order of the streams
			pdb = CreatePdb(firstName, secondName, secondName, firstName);
			Assert.Equal((2, 1), ReadChecksums(pdb, firstName, secondName));

			// With chars that the writer changes: the stream names are lower case
			string first = @"C:\Src\" + firstName, second = @"C:\Src\" + secondName;
			pdb = CreatePdb(first, second, @"c:\src\" + firstName, @"c:\src\" + secondName);
			Assert.Equal((1, 2), ReadChecksums(pdb, first, second));
			pdb = CreatePdb(first, second, @"c:\src\" + secondName, @"c:\src\" + firstName);
			Assert.Equal((2, 1), ReadChecksums(pdb, first, second));
		}

		[Theory]
		// Capital sigma is small sigma in lower case, not final sigma
		[InlineData("\u03A3.cs", "\u03C2.cs", "\u03C3.cs", "\u03C2.cs")]
		// Capital mu is small mu in lower case, not the micro sign
		[InlineData("\u039C.cs", "\u00B5.cs", "\u03BC.cs", "\u00B5.cs")]
		// U+01C4 (capital DZ with caron) is U+01C6 in lower case, U+01C5 isn't changed
		[InlineData("\u01C4.cs", "\u01C5.cs", "\u01C6.cs", "\u01C5.cs")]
		// K is k in lower case, the kelvin sign isn't changed
		[InlineData("K.cs", "\u212A.cs", "k.cs", "\u212A.cs")]
		[InlineData(@"C:\Src\K.cs", "C:\\Src\\\u212A.cs", @"c:\src\k.cs", "c:\\src\\\u212A.cs")]
		[InlineData("\u0398.cs", "\u03F4.cs", "\u03B8.cs", "\u03F4.cs")]
		[InlineData(@"C:\Src\A.cs", @"C:\Src\B.cs", @"c:\src\a.cs", @"c:\src\b.cs")]
		[InlineData("C:/Src/A.cs", "C:/Src/B.cs", @"c:\src\a.cs", @"c:\src\b.cs")]
		public void UpperCaseNameHasTheStreamOfItsLowerCaseName(string firstName, string secondName, string firstStream, string secondStream) {
			Assert.Equal((1, 2), ReadChecksums(CreatePdb(firstName, secondName, firstStream, secondStream), firstName, secondName));
			Assert.Equal((2, 1), ReadChecksums(CreatePdb(firstName, secondName, secondStream, firstStream), firstName, secondName));
		}

		[Theory]
		// Final sigma has no stream: it doesn't get small sigma's
		[InlineData("\u03C3.cs", "\u03C2.cs", "\u03C3.cs")]
		[InlineData("\u03BC.cs", "\u00B5.cs", "\u03BC.cs")]
		public void DocumentWithoutAStreamDoesNotGetAnotherLowerCaseNamesStream(string firstName, string secondName, string stream) {
			Assert.Equal((1, 0), ReadChecksums(CreatePdb(firstName, secondName, stream), firstName, secondName));
		}

		// "abcdefghijklmnop.cs" with the letters whose bits are set in upper case: 65536 names that only differ in case
		static string CaseVariant(int upperCaseLetters) {
			var chars = "abcdefghijklmnop.cs".ToCharArray();
			for (int i = 0; i < 16; i++) {
				if ((upperCaseLetters & (1 << i)) != 0)
					chars[i] = char.ToUpperInvariant(chars[i]);
			}
			return new string(chars);
		}

		// A PDB with a document stream for every name (the checksum of stream i is 32 bytes with the value
		// i % 250 + 1), and a method whose first instruction has a line block in every document: the last one is
		// the instruction's sequence point, and all documents are read.
		static byte[] CreatePdbWithManyNames(string[] streamNames, string[] documentNames) {
			var strings = new Strings();
			var nameIds = documentNames.Select(strings.Add).ToArray();
			var lines = Concat(FileInfo(nameIds), Lines(0, 2, Enumerable.Range(0, nameIds.Length).Select(i => ((uint)(i * 8), 0U, (uint)(i + 1)))));
			var nameData = new List<byte>(Encoding.UTF8.GetBytes("/names\0"));
			var namedStreams = new List<NamedStream> { new(0, StringTableStream) };
			var documents = new byte[streamNames.Length][];
			var documentsByChecksum = new Dictionary<int, byte[]>();
			for (int i = 0; i < streamNames.Length; i++) {
				namedStreams.Add(new((uint)nameData.Count, (uint)(6 + i)));
				nameData.AddRange(Encoding.UTF8.GetBytes("/src/files/" + streamNames[i] + "\0"));
				int checksum = i % 250 + 1;
				if (!documentsByChecksum.TryGetValue(checksum, out var document)) {
					document = Concat(PdbDocumentConstants.LanguageCSharp.ToByteArray(), PdbDocumentConstants.LanguageVendorMicrosoft.ToByteArray(),
						PdbDocumentConstants.DocumentTypeText.ToByteArray(), PdbDocumentConstants.HashSHA256.ToByteArray(),
						[32, 0, 0, 0], new byte[4], Checksum(checksum));
					documentsByChecksum.Add(checksum, document);
				}
				documents[i] = document;
			}
			return Create([.. nameData], [.. namedStreams], strings.ToTable(), Function(0x06000001, 0, 2, 4), lines, documents);
		}

		// The names of the documents and the first byte of their checksums (0 if a document has none)
		static Dictionary<string, int> ReadAllChecksums(byte[] pdb) {
			using var module = LoadOneMethodModule(pdb);
			return module.PdbState!.Documents.ToDictionary(a => a.Url, a => a.CheckSum.Length == 0 ? 0 : a.CheckSum[0]);
		}

		// Found in a review: every name was compared with all names that have the same lower case name, which is
		// quadratic time. Only the first 16 names with the same lower case name are used.
		[Fact]
		public void ManyStreamNamesThatOnlyDifferInCaseAndOneDocument() {
			const int count = 20000;
			// The document's name is lower case: only the first stream's name has no other char
			string[] documentNames = [CaseVariant(0)];
			var streamNames = Enumerable.Range(0, count).Select(CaseVariant).ToArray();
			var checksums = ReadAllChecksums(CreatePdbWithManyNames(streamNames, documentNames));
			Assert.Equal(1, Assert.Single(checksums).Value);

			// It's one of the first 16
			streamNames = [.. Enumerable.Range(1, 15).Select(CaseVariant), CaseVariant(0), .. Enumerable.Range(16, count).Select(CaseVariant)];
			checksums = ReadAllChecksums(CreatePdbWithManyNames(streamNames, documentNames));
			Assert.Equal(16, Assert.Single(checksums).Value);

			// It's after the first 16: the last one of them is used, it has the same lower case name
			streamNames = [.. Enumerable.Range(1, count).Select(CaseVariant), CaseVariant(0)];
			checksums = ReadAllChecksums(CreatePdbWithManyNames(streamNames, documentNames));
			Assert.Equal(16, Assert.Single(checksums).Value);

			// A name with upper case chars: the stream with the most chars that weren't changed, of the first 16
			streamNames = [.. Enumerable.Range(0, count).Select(CaseVariant)];
			checksums = ReadAllChecksums(CreatePdbWithManyNames(streamNames, [CaseVariant(0xFFFF)]));
			Assert.Equal(16, Assert.Single(checksums).Value);
		}

		[Fact]
		public void ManyStreamNamesThatOnlyDifferInCaseAndManyDocuments() {
			const int count = 20000;
			var names = Enumerable.Range(0, count).Select(CaseVariant).ToArray();
			var checksums = ReadAllChecksums(CreatePdbWithManyNames(names, names));

			Assert.Equal(count, checksums.Count);
			// The first 16 names have their own streams
			for (int i = 0; i < 16; i++)
				Assert.Equal(i + 1, checksums[names[i]]);
			// The other documents have one of these streams
			Assert.All(checksums.Values, a => Assert.InRange(a, 1, 16));
		}

		[Fact]
		public void NameThatIsThereAgainHasItsLastStream() {
			// Also if it's there again after more than 16 names with the same lower case name
			string[] streamNames = [CaseVariant(0), .. Enumerable.Range(1, 40).Select(CaseVariant), CaseVariant(0)];
			var checksums = ReadAllChecksums(CreatePdbWithManyNames(streamNames, [CaseVariant(0)]));
			Assert.Equal(42, Assert.Single(checksums).Value);

			streamNames = [CaseVariant(0), CaseVariant(0)];
			checksums = ReadAllChecksums(CreatePdbWithManyNames(streamNames, [CaseVariant(0xFFFF)]));
			Assert.Equal(2, Assert.Single(checksums).Value);
		}

		[Fact]
		public void StreamNameThatIsNotLowerCaseIsFound() {
			// Not what the native writer writes
			Assert.Equal((1, 2), ReadChecksums(CreatePdb(@"C:\Src\A.cs", @"c:\src\b.cs", @"C:\SRC\A.CS", @"C:\Src\B.cs"), @"C:\Src\A.cs", @"c:\src\b.cs"));
			// The lower case stream name is the writer's
			Assert.Equal((2, 0), ReadChecksums(CreatePdb(@"C:\Src\A.cs", @"C:\Src\B.cs", @"C:\SRC\A.CS", @"c:\src\a.cs"), @"C:\Src\A.cs", @"C:\Src\B.cs"));
			Assert.Equal((1, 0), ReadChecksums(CreatePdb(@"C:\Src\A.cs", @"C:\Src\B.cs", @"c:\src\a.cs", @"C:\SRC\A.CS"), @"C:\Src\A.cs", @"C:\Src\B.cs"));
		}
	}
}
