// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.Dss;
using dnlib.TestUtils;
using Xunit;
using static dnlib.Tests.Pdb.CraftedWindowsPdb;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The C++ compiler writes no document streams ("/src/files/..."). The checksum of a source file is in the file info of
	/// the modules that use it, and its language is the language of the module.
	/// Fixed in this commit: the documents had no checksum and were always C++ files. The native reader returns both.
	/// </summary>
	public class WindowsPdbModuleDocumentInfoTests {
		const uint MethodToken = 0x06000001;

		static byte[] CheckSum(int size) => [.. Enumerable.Range(1, size).Select(a => (byte)a)];

		static byte[] CreatePdb(byte[] symbols, Func<uint, byte[]> createFileInfo) {
			var strings = new Strings();
			var lines = Concat(createFileInfo(strings.Add("a.cpp")), Lines(0, 2, [(0U, 0U, (uint)OneMethodLine)]));
			return Create(Encoding.ASCII.GetBytes("/names\0"), [new NamedStream(0, StringTableStream)], strings.ToTable(),
				Concat(symbols, Function(MethodToken, 0, 2, 4 + symbols.Length)), lines);
		}

		static PdbDocument ReadDocument(byte[] pdb) {
			using var module = LoadOneMethodModule(pdb);
			var document = GetOneMethodSequencePoint(module)!.Document;
			Assert.Same(document, Assert.Single(module.PdbState!.Documents));
			return document;
		}

		[Theory]
		[InlineData(1, 16, "406EA660-64CF-4C82-B6F0-42D48172A799")]// MD5
		[InlineData(2, 20, "FF1816EC-AA5E-4D10-87F7-6F4963833460")]// SHA-1
		[InlineData(3, 32, "8829D00F-11B8-4213-878B-770E8597AC16")]// SHA-256
		[InlineData(9, 5, "00000000-0000-0000-0000-000000000000")]// An unknown type
		[InlineData(0, 0, "00000000-0000-0000-0000-000000000000")]// No checksum
		public void CheckSumOfTheFileInfoIsRead(byte type, int size, string algorithm) {
			var document = ReadDocument(CreatePdb([], id => FileInfo((id, type, CheckSum(size)))));
			Assert.Equal("a.cpp", document.Url);
			Assert.Equal(CheckSum(size), document.CheckSum);
			Assert.Equal(new Guid(algorithm), document.CheckSumAlgorithmId);
			Assert.Equal(PdbDocumentConstants.LanguageCPlusPlus, document.Language);
		}

		// Many modules use the source file of a precompiled header but only one has its checksum
		[Fact]
		public void FirstCheckSumOfAFileIsUsed() {
			var document = ReadDocument(CreatePdb([], id => FileInfo((id, 0, []), (id, 1, CheckSum(16)), (id, 2, CheckSum(20)))));
			Assert.Equal(CheckSum(16), document.CheckSum);
			Assert.Equal(new Guid("406EA660-64CF-4C82-B6F0-42D48172A799"), document.CheckSumAlgorithmId);
		}

		// The file is still known
		[Fact]
		public void CheckSumThatIsBiggerThanTheFileInfoIsIgnored() {
			var document = ReadDocument(CreatePdb([], id => {
				var info = FileInfo((id, 1, CheckSum(16)));
				// The type and size of the subsection, the name id, the size of the checksum
				info[8 + 4] = 40;
				return info;
			}));
			Assert.Empty(document.CheckSum);
			Assert.Equal(default, document.CheckSumAlgorithmId);
		}

		[Theory]
		[InlineData(0, "63A08714-FC37-11D2-904C-00C04FA302A1")]// C
		[InlineData(1, "3A12D0B7-C26C-11D0-B442-00A0244A1DD2")]// C++
		[InlineData(3, "3A12D0B7-C26C-11D0-B442-00A0244A1DD2")]// MASM: C++, like the native reader
		[InlineData(4, "AF046CD2-D0E1-11D2-977C-00A0C9B4D50C")]// Pascal
		[InlineData(6, "AF046CD1-D0E1-11D2-977C-00A0C9B4D50C")]// Cobol
		[InlineData(10, "3F5162F8-07C6-11D3-9053-00C04FA302A1")]// C# (a netmodule that was linked by link.exe)
		[InlineData(11, "3A12D0B8-C26C-11D0-B442-00A0244A1DD2")]// Visual Basic
		[InlineData(12, "AF046CD3-D0E1-11D2-977C-00A0C9B4D50C")]// IL
		[InlineData(13, "3A12D0B4-C26C-11D0-B442-00A0244A1DD2")]// Java
		[InlineData(14, "3A12D0B6-C26C-11D0-B442-00A0244A1DD2")]// JScript
		public void LanguageOfTheModuleIsUsed(byte language, string expected) {
			foreach (ushort type in new ushort[] { 0x0001, 0x1116, 0x113C })
				Assert.Equal(new Guid(expected), ReadDocument(CreatePdb(Compiler(type, language), id => FileInfo([id]))).Language);
		}

		[Fact]
		public void FirstLanguageOfAModuleIsUsed() =>
			Assert.Equal(PdbDocumentConstants.LanguageCSharp, ReadDocument(CreatePdb(Concat(Compiler(0x113C, 10), Compiler(0x1116, 11)), id => FileInfo([id]))).Language);

		// Fixed in this commit: the native reader returns an empty algorithm for a SHA-256 checksum of the C++ compiler
		[Theory]
		[InlineData(32, "00000000-0000-0000-0000-000000000000", "8829D00F-11B8-4213-878B-770E8597AC16")]
		[InlineData(5, "00000000-0000-0000-0000-000000000000", "00000000-0000-0000-0000-000000000000")]
		[InlineData(0, "00000000-0000-0000-0000-000000000000", "00000000-0000-0000-0000-000000000000")]
		[InlineData(20, "FF1816EC-AA5E-4D10-87F7-6F4963833460", "FF1816EC-AA5E-4D10-87F7-6F4963833460")]
		public void ComReaderKnowsSHA256(int size, string algorithm, string expected) {
			var document = new SymbolDocumentImpl(new FakeComDocument("a.cpp", new Guid(algorithm), CheckSum(size)));
			Assert.Equal(new Guid(expected), document.CheckSumAlgorithmId);
			Assert.Equal(CheckSum(size), document.CheckSum);
		}

		// The document stream has the info of the file, the module isn't used
		[Fact]
		public void DocumentStreamIsUsedIfThereIsOne() {
			var checkSum = CheckSum(20);
			var stream = new MemoryStream();
			var writer = new BinaryWriter(stream);
			writer.Write(PdbDocumentConstants.LanguageVisualBasic.ToByteArray());
			writer.Write(PdbDocumentConstants.LanguageVendorMicrosoft.ToByteArray());
			writer.Write(PdbDocumentConstants.DocumentTypeText.ToByteArray());
			writer.Write(new byte[16]);
			// No checksum and no source code
			writer.Write(0);
			writer.Write(0);

			var strings = new Strings();
			var lines = Concat(FileInfo((strings.Add("a.vb"), 2, checkSum)), Lines(0, 2, [(0U, 0U, (uint)OneMethodLine)]));
			var symbols = Compiler(0x113C, 10);
			var document = ReadDocument(Create(Encoding.ASCII.GetBytes("/names\0/src/files/a.vb\0"),
				[new NamedStream(0, StringTableStream), new NamedStream(7, ModuleStream + 1)], strings.ToTable(),
				Concat(symbols, Function(MethodToken, 0, 2, 4 + symbols.Length)), lines, stream.ToArray()));
			Assert.Equal(PdbDocumentConstants.LanguageVisualBasic, document.Language);
			Assert.Empty(document.CheckSum);
			Assert.Equal(default, document.CheckSumAlgorithmId);
		}

		// "url checksum size language" of all documents, sorted by URL
		static string[] ReadDocuments(byte[] pdb) {
			using var module = LoadOneMethodModule(pdb);
			Assert.Equal(OneMethodLine, GetOneMethodSequencePoint(module)!.StartLine);
			return [.. module.PdbState!.Documents.Select(a => $"{a.Url} {a.CheckSum!.Length} {GetLanguage(a.Language)}").OrderBy(a => a, StringComparer.Ordinal)];
		}

		static string GetLanguage(Guid language) =>
			language == PdbDocumentConstants.LanguageCPlusPlus ? "C++" : language == PdbDocumentConstants.LanguageCSharp ? "C#" : language.ToString();

		// Fixed in this commit: only the documents of modules with managed methods were read
		[Fact]
		public void DocumentsOfNativeModulesAreRead() {
			var strings = new Strings();
			uint managed = strings.Add("managed.cpp"), shared = strings.Add("shared.h"), native = strings.Add("native.cpp"), c = strings.Add("c.c"), noSymbols = strings.Add("nosymbols.cpp");
			var cppCompiler = Compiler(0x113C, 1);
			var pdb = CreateWithModuleStreams(strings,
				// The managed module isn't the first one but its checksum of shared.h is used
				(cppCompiler, FileInfo((native, 2, CheckSum(20)), (shared, 2, CheckSum(20)))),
				(Concat(cppCompiler, Function(MethodToken, 0, 2, 4 + cppCompiler.Length)),
					Concat(FileInfo((managed, 1, CheckSum(16)), (shared, 1, CheckSum(16))), Lines(0, 2, [(0U, 0U, (uint)OneMethodLine)]))),
				(Compiler(0x113C, 0), FileInfo((c, 3, CheckSum(32)), (native, 1, CheckSum(16)))),
				(null, FileInfo((noSymbols, 0, []))));
			Assert.Equal(["c.c 32 63a08714-fc37-11d2-904c-00c04fa302a1", "managed.cpp 16 C++", "native.cpp 20 C++", "nosymbols.cpp 0 C++", "shared.h 16 C++"], ReadDocuments(pdb));
		}

		[Fact]
		public void InvalidNativeModuleIsIgnored() {
			var strings = new Strings();
			uint managed = strings.Add("managed.cpp"), native = strings.Add("native.cpp"), last = strings.Add("last.cpp");
			var invalid = FileInfo((native, 1, CheckSum(16)));
			// The size of the subsection
			invalid[7] = 0x7F;
			var pdb = CreateWithModuleStreams(strings,
				([], invalid),
				(Function(MethodToken, 0, 2, 4), Concat(FileInfo([managed]), Lines(0, 2, [(0U, 0U, (uint)OneMethodLine)]))),
				([], FileInfo([last, 0x01000000])));
			Assert.Equal(["last.cpp 0 C++", "managed.cpp 0 C++"], ReadDocuments(pdb));
		}

		// Fixed in this commit: the document without a checksum removed the checksum of the managed module's document
		[Fact]
		public void DocumentOfANativeModuleDoesNotRemoveTheCheckSum() {
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "A Windows PDB can only be created on Windows");
			var strings = new Strings();
			uint managed = strings.Add(@"C:\x\a.cpp"), native = strings.Add(@"c:\x\a.cpp");
			using var module = LoadOneMethodModule(CreateWithModuleStreams(strings,
				([], FileInfo((native, 0, []))),
				(Function(MethodToken, 0, 2, 4), Concat(FileInfo((managed, 1, CheckSum(16))), Lines(0, 2, [(0U, 0U, (uint)OneMethodLine)])))));
			Assert.Equal([16, 0], module.PdbState!.Documents.Select(a => a.CheckSum!.Length));
			// It writes the kind of PDB that was read
			var written = RoundTrip.WriteWithPortablePdb(module);
			using var writtenModule = RoundTrip.LoadWithPdb(written.Image, written.Pdb!);
			Assert.Equal(PdbFileKind.WindowsPDB, writtenModule.PdbState!.PdbFileKind);
			Assert.Equal([@"C:\x\a.cpp", @"c:\x\a.cpp"], writtenModule.PdbState.Documents.Select(a => a.Url).OrderBy(a => a, StringComparer.Ordinal));
			Assert.All(writtenModule.PdbState.Documents, a => Assert.Equal(CheckSum(16), a.CheckSum));
		}
	}
}
