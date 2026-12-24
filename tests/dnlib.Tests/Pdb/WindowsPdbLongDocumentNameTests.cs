// dnlib: See LICENSE.txt for more info

using System;
using System.Linq;
using System.Text;
using dnlib.DotNet.Pdb;
using Xunit;
using static dnlib.Tests.Pdb.CraftedWindowsPdb;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// A document's language and checksum are in the stream <c>/src/files/</c> + its name. The native writer
	/// (Microsoft.DiaSymReader.Native, measured on Windows) only uses the first 268 chars of the name for the
	/// stream's name, so documents with longer names that start with the same 268 chars have the same stream.
	/// The managed reader uses that stream if only one name in the string table starts with these chars.
	/// </summary>
	public class WindowsPdbLongDocumentNameTests {
		const int MaxStreamNameLength = 268;

		static string Name(int length, string end = ".cs") => @"C:\src\" + new string('a', length - 7 - end.Length) + end;

		// A PDB whose method has a sequence point in the document documentName. The string table also has
		// otherNames, and there's one document stream (C#) with the name "/src/files/" + streamName.
		static byte[] CreatePdb(string documentName, string[] otherNames, string streamName) {
			var strings = new Strings();
			var lines = OneMethodLines(strings, documentName);
			foreach (var name in otherNames)
				strings.Add(name);
			// Language, vendor, type and checksum algorithm, no checksum and no source code
			var document = Concat(PdbDocumentConstants.LanguageCSharp.ToByteArray(), PdbDocumentConstants.LanguageVendorMicrosoft.ToByteArray(), new byte[16 + 16 + 4 + 4]);
			var nameData = Encoding.UTF8.GetBytes("/names\0/src/files/" + streamName + "\0");
			return Create(nameData, new[] { new NamedStream(0, StringTableStream), new NamedStream(7, 6) }, strings.ToTable(), Function(0x06000001, 0, 2, 4), lines, document);
		}

		static bool IsCSharp(byte[] pdb, string expectedName) {
			using (var module = LoadOneMethodModule(pdb)) {
				var document = GetOneMethodSequencePoint(module)!.Document;
				Assert.Equal(expectedName, document.Url);
				if (document.Language == PdbDocumentConstants.LanguageCSharp)
					return true;
				// What a document without a stream has
				Assert.Equal(PdbDocumentConstants.LanguageCPlusPlus, document.Language);
				return false;
			}
		}

		// The native writer's stream name: lower case, '\' instead of '/', at most 268 chars of the name
		static string StreamName(string documentName) {
			var name = documentName.ToLowerInvariant().Replace('/', '\\');
			return name.Length <= MaxStreamNameLength ? name : name.Substring(0, MaxStreamNameLength);
		}

		// Fixed in this commit: the stream of a name with more than 268 chars wasn't found, so the document had no
		// language, no checksum and no source code
		[Theory]
		[InlineData(100)]
		[InlineData(268)]
		[InlineData(269)]
		[InlineData(300)]
		[InlineData(2000)]
		public void DocumentWithALongNameHasItsLanguage(int length) {
			var name = Name(length);
			Assert.Equal(length, name.Length);

			// The native writer also adds the lower case name to the string table
			Assert.True(IsCSharp(CreatePdb(name, new[] { name.ToLowerInvariant() }, StreamName(name)), name));
			Assert.True(IsCSharp(CreatePdb(name, Array.Empty<string>(), StreamName(name)), name));
		}

		[Fact]
		public void LongNameWithOtherSeparatorsAndCaseHasItsLanguage() {
			var name = "/SRC/" + new string('A', 290) + "/File.CS";

			Assert.True(IsCSharp(CreatePdb(name, new[] { name.ToLowerInvariant() }, StreamName(name)), name));
			// A string that only differs in case or in the separators is the same name
			Assert.True(IsCSharp(CreatePdb(name, new[] { name.Replace('/', '\\'), name.ToUpperInvariant() }, StreamName(name)), name));
		}

		// A stream with the whole name (not what the native writer writes) is still found first
		[Fact]
		public void StreamWithTheWholeLongNameIsUsed() {
			var name = Name(300);
			var other = Name(300, "2.cs");
			Assert.Equal(name.Substring(0, MaxStreamNameLength), other.Substring(0, MaxStreamNameLength));

			Assert.True(IsCSharp(CreatePdb(name, new[] { other }, name.ToLowerInvariant()), name));
		}

		// The stream has the info of one of the documents, and nothing says which one: a wrong checksum would be
		// worse than no checksum
		[Fact]
		public void StreamOfTwoLongNamesIsNotUsed() {
			var first = Name(MaxStreamNameLength) + @"\first.cs";
			var second = Name(MaxStreamNameLength) + @"\second.cs";

			Assert.False(IsCSharp(CreatePdb(first, new[] { second }, StreamName(first)), first));
			Assert.False(IsCSharp(CreatePdb(second, new[] { first }, StreamName(first)), second));
			// Any other string in the string table could be a document
			Assert.False(IsCSharp(CreatePdb(first, new[] { first + "x" }, StreamName(first)), first));
			// Without the other name it's used
			Assert.True(IsCSharp(CreatePdb(first, new[] { first.ToLowerInvariant() }, StreamName(first)), first));
		}

		// Only the first 268 chars count: a name that differs before that has another stream
		[Fact]
		public void NamesThatDifferInTheirFirst268CharsHaveTheirOwnStreams() {
			var first = Name(MaxStreamNameLength - 1) + "1.cs";
			var second = Name(MaxStreamNameLength - 1) + "2.cs";
			Assert.NotEqual(StreamName(first), StreamName(second));

			Assert.True(IsCSharp(CreatePdb(first, new[] { second }, StreamName(first)), first));
			Assert.False(IsCSharp(CreatePdb(first, new[] { second }, StreamName(second)), first));
		}

		// The native writer cuts a surrogate pair in two if it's at the limit. The stream's name isn't a valid
		// string then, and it isn't looked for.
		[Fact]
		public void StreamOfANameWithASurrogatePairAtTheLimitIsNotUsed() {
			var name = Name(MaxStreamNameLength - 1, "") + "\U0001F600.cs";
			Assert.True(char.IsHighSurrogate(name[MaxStreamNameLength - 1]));

			Assert.False(IsCSharp(CreatePdb(name, Array.Empty<string>(), name.ToLowerInvariant().Substring(0, MaxStreamNameLength - 1)), name));
			// One char earlier, the whole pair is in the stream's name
			var name2 = Name(MaxStreamNameLength - 2, "") + "\U0001F600.cs";
			Assert.True(IsCSharp(CreatePdb(name2, Array.Empty<string>(), StreamName(name2)), name2));
		}
	}
}
