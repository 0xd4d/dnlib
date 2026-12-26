// dnlib: See LICENSE.txt for more info

using System.Linq;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.Tests.Writer;
using Xunit;
using static dnlib.Tests.Pdb.CraftedWindowsPdb;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The managed Windows PDB reader and documents whose names only differ in case (eg. A.cs and a.cs). The native
	/// writer names a document's stream (language, checksum, source code) with the lower case name, so they have
	/// the same stream. The native reader returns them as different documents with the same info (checked on
	/// Windows with Microsoft.DiaSymReader.Native and with .NET Framework's diasymreader.dll).
	/// </summary>
	public class WindowsPdbDocumentNameCaseTests {
		static readonly byte[] checksum = [.. Enumerable.Range(1, 32).Select(a => (byte)a)];

		// A PDB whose method ('nop; ret') has a sequence point in firstName (nop) and one in secondName (ret).
		// There's one document stream (C#, a SHA-256 checksum) with the name "/src/files/" + streamName.
		static byte[] CreatePdb(string firstName, string secondName, string streamName) {
			var strings = new Strings();
			var lines = Concat(FileInfo(new[] { strings.Add(firstName), strings.Add(secondName) }),
				Lines(0, 2, new[] { (0U, 0U, 10U), (8U, 1U, 20U) }));
			// The native writer also adds the lower case name to the string table
			strings.Add(streamName);
			var document = Concat(PdbDocumentConstants.LanguageCSharp.ToByteArray(), PdbDocumentConstants.LanguageVendorMicrosoft.ToByteArray(),
				PdbDocumentConstants.DocumentTypeText.ToByteArray(), PdbDocumentConstants.HashSHA256.ToByteArray(),
				[(byte)checksum.Length, 0, 0, 0], new byte[4], checksum);
			var nameData = Encoding.UTF8.GetBytes("/names\0/src/files/" + streamName + "\0");
			return Create(nameData, [new NamedStream(0, StringTableStream), new NamedStream(7, 6)], strings.ToTable(), Function(0x06000001, 0, 2, 4), lines, document);
		}

		static (PdbDocument first, PdbDocument second, PdbDocument[] all) Read(byte[] pdb) {
			using var module = LoadOneMethodModule(pdb);
			var body = CreatedModule.GetType(module).FindMethod("M1")!.Body!;
			var first = body.GetSequencePoint(body.Instructions[0])!;
			var second = body.GetSequencePoint(body.Instructions[1])!;
			Assert.Equal(10, first.StartLine);
			Assert.Equal(20, second.StartLine);
			return (first.Document, second.Document, [.. module.PdbState!.Documents]);
		}

		static void AssertHasTheInfoOfTheStream(PdbDocument document) {
			Assert.Equal(PdbDocumentConstants.LanguageCSharp, document.Language);
			Assert.Equal(PdbDocumentConstants.LanguageVendorMicrosoft, document.LanguageVendor);
			Assert.Equal(PdbDocumentConstants.DocumentTypeText, document.DocumentType);
			Assert.Equal(PdbDocumentConstants.HashSHA256, document.CheckSumAlgorithmId);
			Assert.Equal(checksum, document.CheckSum);
		}

		// Fixed in this commit: they were one document with the name that was read first
		[Theory]
		[InlineData(@"C:\src\A.cs", @"C:\src\a.cs")]
		[InlineData(@"C:\src\a.cs", @"C:\src\A.cs")]
		[InlineData(@"C:\src\A.cs", @"C:\SRC\a.CS")]
		// The name of the stream
		[InlineData(@"c:\src\a.cs", @"C:\src\A.cs")]
		[InlineData(@"C:\src\A.cs", @"c:\src\a.cs")]
		// The writer also replaces '/' in the name of the stream
		[InlineData(@"C:\src\A.cs", "C:/src/A.cs")]
		[InlineData("C:/src/a.cs", @"C:\src\A.cs")]
		public void NamesThatOnlyDifferInCaseAreDifferentDocuments(string firstName, string secondName) =>
			AssertAreDifferentDocumentsWithTheSameInfo(firstName, secondName, @"c:\src\a.cs");

		// Deseret capital and small letter long I: surrogate pairs. .NET Framework's OrdinalIgnoreCase doesn't
		// ignore their case, but ToLowerInvariant() changes the capital letter (found in a review: the second
		// document had no checksum on .NET Framework).
		[Theory]
		[InlineData("\uD801\uDC00.cs", "\uD801\uDC28.cs")]
		[InlineData("\uD801\uDC28.cs", "\uD801\uDC00.cs")]
		public void SurrogatePairsThatOnlyDifferInCaseAreDifferentDocuments(string firstName, string secondName) {
			// Not if the runtime doesn't change the case of surrogate pairs at all: then the capital letter's name
			// isn't the stream's name
			if ("\uD801\uDC00".ToLowerInvariant() != "\uD801\uDC28")
				return;
			AssertAreDifferentDocumentsWithTheSameInfo(firstName, secondName, "\uD801\uDC28.cs");
		}

		static void AssertAreDifferentDocumentsWithTheSameInfo(string firstName, string secondName, string streamName) {
			var (first, second, all) = Read(CreatePdb(firstName, secondName, streamName));

			Assert.Equal(firstName, first.Url);
			Assert.Equal(secondName, second.Url);
			Assert.NotSame(first, second);
			// They have the same stream: the same language and checksum
			AssertHasTheInfoOfTheStream(first);
			AssertHasTheInfoOfTheStream(second);
			Assert.Equal(new[] { firstName, secondName }.OrderBy(a => a, System.StringComparer.Ordinal),
				all.Select(a => a.Url).OrderBy(a => a, System.StringComparer.Ordinal));
		}

		[Fact]
		public void SameNameIsOneDocument() {
			var (first, second, all) = Read(CreatePdb(@"C:\src\A.cs", @"C:\src\A.cs", @"c:\src\a.cs"));

			Assert.Same(first, second);
			AssertHasTheInfoOfTheStream(first);
			Assert.Equal(@"C:\src\A.cs", Assert.Single(all).Url);
		}

		[Fact]
		public void OtherNameDoesNotGetTheStream() {
			// B.cs has no stream: it doesn't get the info of another document
			var (first, second, all) = Read(CreatePdb(@"C:\src\A.cs", @"C:\src\B.cs", @"c:\src\a.cs"));

			Assert.Equal(@"C:\src\A.cs", first.Url);
			AssertHasTheInfoOfTheStream(first);
			Assert.Equal(@"C:\src\B.cs", second.Url);
			Assert.NotEqual(PdbDocumentConstants.LanguageCSharp, second.Language);
			Assert.Empty(second.CheckSum);
			Assert.Equal(2, all.Length);
		}
	}
}
