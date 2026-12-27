// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.Managed;
using dnlib.IO;
using dnlib.TestUtils;
using Xunit;
using static dnlib.Tests.Pdb.CraftedWindowsPdb;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// Windows PDBs that the native reader (microsoft-pdb) reads.
	/// Fixed in this commit: dnlib's managed reader didn't read them, or ignored the constant.
	/// </summary>
	public class WindowsPdbLenientReaderTests {
		static void AssertSequencePointIsRead(byte[] pdb) {
			using var module = LoadOneMethodModule(pdb);
			var sequencePoint = GetOneMethodSequencePoint(module)!;
			Assert.Equal(OneMethodLine, sequencePoint.StartLine);
			Assert.Equal("a.cs", sequencePoint.Document.Url);
		}

		// A name id is the position of the string in the string table (NMT::szForNi()). The hash table after
		// the strings is only used to find the id of a string.
		[Fact]
		public void NameIdDoesNotNeedToBeInTheHashTableOfTheStringTable() =>
			AssertSequencePointIsRead(CreateWithOneMethod(hashTable: false));

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void NameIdThatIsNotInTheStringTableIsInvalid(bool hashTable) {
			// The strings are "\0a.cs\0": 6 bytes
			foreach (uint nameId in new uint[] { 6, 7, 0x10000000, uint.MaxValue }) {
				var pdb = CreateWithOneMethod(strings => {
					strings.Add("a.cs");
					return Concat(FileInfo(new[] { nameId }), Lines(0, 2, new[] { (0U, 0U, (uint)OneMethodLine) }));
				}, hashTable);
				// The other debug info is still read, like the native reader does
				AssertMethodHasNoSequencePoint(pdb);
			}
		}

		// Every name id can be a position in the same long string, and every document would get its own copy of
		// the rest of that string. The strings that are read can't be bigger than the string table.
		[Fact]
		public void StringsThatAreReadCanNotBeBiggerThanTheStringTable() {
			const int length = 1000;
			byte[] CreatePdb(int documents) => CreateWithOneMethod(strings => {
				uint id = strings.Add(new string('a', length));
				var fileInfo = FileInfo(Enumerable.Range(0, documents).Select(i => id + (uint)i));
				return Concat(fileInfo, Lines(0, 2, new[] { (0U, 0U, (uint)OneMethodLine) }));
			});

			using (var module = LoadOneMethodModule(CreatePdb(1)))
				Assert.Equal(new string('a', length), GetOneMethodSequencePoint(module)!.Document.Url);
			// The other strings aren't read
			foreach (int documents in new[] { 2, length }) {
				using var module = LoadOneMethodModule(CreatePdb(documents));
				Assert.Equal(new string('a', length), GetOneMethodSequencePoint(module)!.Document.Url);
				Assert.Single(module.PdbState!.Documents);
			}
		}

		// The debug header at the end of the DBI stream is an array of stream indexes. The token map stream is at
		// index 6, and a shorter header has no token map (DBI1::fInit() reads the indexes that are there).
		[Theory]
		[InlineData(2)]
		[InlineData(12)]
		[InlineData(13)]
		public void DebugHeaderCanBeTooShortForATokenMapStream(int size) {
			const int DebugHeaderSizeOffset = 48;
			var file = new WindowsPdbFile(CreateWithOneMethod());
			var dbi = Concat(file.Streams[WindowsPdbFile.DbiStream]!, [.. Enumerable.Repeat((byte)0xFF, size)]);
			WindowsPdbFile.WriteUInt32(dbi, DebugHeaderSizeOffset, (uint)size);
			file.Streams[WindowsPdbFile.DbiStream] = dbi;
			AssertSequencePointIsRead(file.ToArray());
		}

		// A module's symbols start with a signature, but a module can have a stream and no symbols at all
		[Fact]
		public void ModuleWithAStreamAndNoSymbolsHasNoMethods() {
			// The module infos follow the DBI header (64 bytes), the size of the symbols is at offset 36
			const int SymbolsSizeOffset = 64 + 36;
			var file = new WindowsPdbFile(CreateWithOneMethod());
			var dbi = file.Streams[WindowsPdbFile.DbiStream]!;
			Assert.Equal(4 + 43U, WindowsPdbFile.ReadUInt32(dbi, SymbolsSizeOffset));
			WindowsPdbFile.WriteUInt32(dbi, SymbolsSizeOffset, 0);
			using var module = LoadOneMethodModule(file.ToArray());
			Assert.NotNull(module.PdbState);
			Assert.Null(GetOneMethodSequencePoint(module));
		}

		// The file has a page count, and the native reader doesn't compare it with the size of the file
		[Theory]
		[InlineData(1)]
		[InlineData(4096)]
		[InlineData(10000)]
		public void DataAfterTheLastPageIsIgnored(int size) =>
			AssertSequencePointIsRead(Concat(CreateWithOneMethod(), [.. Enumerable.Repeat((byte)0xFF, size)]));

		[Fact]
		public void FileWithoutItsLastPageIsInvalid() {
			var pdb = CreateWithOneMethod();
			Assert.Throws<PdbException>(() => Read([.. pdb.Take(pdb.Length - 1)]));
			Assert.Throws<PdbException>(() => Read([.. pdb.Take(pdb.Length - 4096)]));
		}

		// LF_UTF8STRING (0x801B) is a numeric leaf with a zero-terminated UTF-8 string (see cvdump)
		[Fact]
		public void SymbolsAndLinesBeforeInvalidDataAreRead() {
			// Fixed in this commit: invalid data in one module made the PDB invalid. The native reader loses only the invalid part.
			var strings = new Strings();
			var lines = OneMethodLines(strings);
			var names = new[] { new NamedStream(0, StringTableStream) };
			byte[] CreatePdb(byte[] symbolsAfter, byte[] linesAfter) => Create(Encoding.ASCII.GetBytes("/names\0"), names, strings.ToTable(),
				Concat(Function(0x06000001, 0, 2, 4), symbolsAfter), Concat(lines, linesAfter));

			// A record that is cut off
			AssertSequencePointIsRead(CreatePdb([0xFF, 0x7F, 0x2A, 0x11], Array.Empty<byte>()));
			// A subsection that is bigger than the rest of the data
			AssertSequencePointIsRead(CreatePdb(Array.Empty<byte>(), Concat(LittleEndian.GetBytes(0xF2), LittleEndian.GetBytes(0x7FFFFFFF))));
			// A line block with a count that is too big
			var block = Lines(0x10, 2, new[] { (0U, 0U, 1U) });
			LittleEndian.GetBytes(0x10000000).CopyTo(block, 8 + 12 + 4);
			AssertSequencePointIsRead(CreatePdb(Array.Empty<byte>(), block));
		}

		[Fact]
		public void PdbWithoutAStringTableHasNoSequencePoints() {
			// Fixed in this commit: no debug info was read
			var strings = new Strings();
			var lines = OneMethodLines(strings);
			AssertMethodHasNoSequencePoint(Create(Encoding.ASCII.GetBytes("/other\0"), [new NamedStream(0, StringTableStream)], strings.ToTable(), Function(0x06000001, 0, 2, 4), lines));
		}

		[Fact]
		public void PageCountCanBeBiggerThanTheFile() {
			// Fixed in this commit: it was invalid. The native reader doesn't compare the sizes.
			var pdb = CreateWithOneMethod();
			// The page count is at offset 40
			LittleEndian.GetBytes(LittleEndian.ToInt32(pdb, 40) + 5).CopyTo(pdb, 40);
			AssertSequencePointIsRead(pdb);
		}

		[Fact]
		public void UnpairedSurrogatesInAFileNameAreKept() {
			// Fixed in this commit: U+D800 is ED A0 80 in the file and was read as U+FFFD. The native reader and writer keep it.
			var pdb = CreateWithOneMethod(strings => OneMethodLines(strings, "a###b.cs"));
			var pattern = Encoding.ASCII.GetBytes("a###b.cs");
			int index = Enumerable.Range(0, pdb.Length - pattern.Length).Single(a => pdb.Skip(a).Take(pattern.Length).SequenceEqual(pattern));
			new byte[] { 0xED, 0xA0, 0x80 }.CopyTo(pdb, index + 1);
			using var module = LoadOneMethodModule(pdb);
			Assert.Equal("a\uD800b.cs", GetOneMethodSequencePoint(module)!.Document.Url);
		}

		[Fact]
		public void SourceLinkStreamOfTheLinkerIsRead() {
			var strings = new Strings();
			var lines = OneMethodLines(strings);
			var data = new byte[] { 1, 2, 3 };
			// Fixed in this commit: only "sourcelink" was read. Microsoft's linker adds a number, and an empty stream after the last one.
			const string name1 = "/names\0", name2 = "sourcelink$1\0", name3 = "sourcelink$2\0";
			var names = new[] { new NamedStream(0, StringTableStream), new NamedStream((uint)name1.Length, 6), new NamedStream((uint)(name1.Length + name2.Length), 7) };
			var pdb = Create(Encoding.ASCII.GetBytes(name1 + name2 + name3), names, strings.ToTable(), Function(0x06000001, 0, 2, 4), lines, data, Array.Empty<byte>());
			using (var module = LoadOneMethodModule(pdb))
				Assert.Equal(data, Assert.Single(module.CustomDebugInfos.OfType<PdbSourceLinkCustomDebugInfo>()).FileBlob);

			// Fixed in this commit: only the first one was read. link.exe /SOURCELINK:a.json /SOURCELINK:b.json writes two and an empty one.
			const string name4 = "sourcelink$3\0";
			names = [.. names, new NamedStream((uint)(name1.Length + name2.Length + name3.Length), 8)];
			var data2 = new byte[] { 4, 5 };
			pdb = Create(Encoding.ASCII.GetBytes(name1 + name2 + name3 + name4), names, strings.ToTable(), Function(0x06000001, 0, 2, 4), lines, data, data2, Array.Empty<byte>());
			using (var module = LoadOneMethodModule(pdb))
				Assert.Equal(new[] { data, data2 }, module.CustomDebugInfos.OfType<PdbSourceLinkCustomDebugInfo>().Select(a => a.FileBlob));
		}

		// The names of the streams are case sensitive in the native reader.
		// Fixed in this commit: the last stream was used if the names only differ in case
		[Theory]
		[InlineData("srcsrv", "SRCSRV", 1)]
		[InlineData("SRCSRV", "srcsrv", 2)]
		[InlineData("other", "SRCSRV", 2)]
		public void StreamWithTheExactNameIsUsed(string name1, string name2, byte expected) {
			var strings = new Strings();
			var lines = OneMethodLines(strings);
			var names = new[] { new NamedStream(0, StringTableStream), new NamedStream(7, 6), new NamedStream((uint)(7 + name1.Length + 1), 7) };
			var pdb = Create(Encoding.ASCII.GetBytes("/names\0" + name1 + "\0" + name2 + "\0"), names, strings.ToTable(), Function(0x06000001, 0, 2, 4), lines, [1], [2]);
			using var module = LoadOneMethodModule(pdb);
			Assert.Equal(new[] { expected }, Assert.Single(module.CustomDebugInfos.OfType<PdbSourceServerCustomDebugInfo>()).FileBlob);
		}

		// Fixed in this commit: each module created all functions in the stream, so a small file could use many GBs
		[Fact]
		public void StreamOfAModuleIsOnlyReadOnce() {
			const int functionCount = 1000;
			var strings = new Strings();
			var lines = OneMethodLines(strings);
			var symbols = new List<byte[]>();
			int offset = 4;
			for (int i = 0; i < functionCount; i++) {
				symbols.Add(Function(0x06000001 + (uint)i, (uint)i * 2, 2, offset));
				offset += symbols[i].Length;
			}
			var pdb = CreateWithModules(1000, Encoding.ASCII.GetBytes("/names\0"), [new NamedStream(0, StringTableStream)], strings.ToTable(), Concat([.. symbols]), lines);
			AssertSequencePointIsRead(pdb);
#if !NETFRAMEWORK
			long allocated = GC.GetAllocatedBytesForCurrentThread();
			Read(pdb);
			Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 10_000_000);
#endif
		}

		// Fixed in this commit: each name got its own copy of the stream, so a small file could use many GBs
		[Fact]
		public void SourceLinkStreamIsOnlyReadOnce() {
			var strings = new Strings();
			var lines = OneMethodLines(strings);
			var data = new byte[] { 1, 2, 3 };
			var nameData = new StringBuilder("/names\0");
			var names = new List<NamedStream> { new(0, StringTableStream) };
			for (int i = 1; i <= 5; i++) {
				names.Add(new NamedStream((uint)nameData.Length, 6));
				nameData.Append("sourcelink$").Append(i.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('\0');
			}
			var pdb = Create(Encoding.ASCII.GetBytes(nameData.ToString()), [.. names], strings.ToTable(), Function(0x06000001, 0, 2, 4), lines, data);
			using var module = LoadOneMethodModule(pdb);
			Assert.Equal(data, Assert.Single(module.CustomDebugInfos.OfType<PdbSourceLinkCustomDebugInfo>()).FileBlob);
		}

		[Fact]
		public void Utf8StringConstantIsRead() {
			var value = Encoding.UTF8.GetBytes("h\u00E4l\0");
			var data = Concat(LittleEndian.GetBytes((ushort)0x801B), value, Encoding.ASCII.GetBytes("name\0"));
			var reader = ByteArrayDataReaderFactory.CreateReader(data);
			Assert.True(NumericReader.TryReadNumeric(ref reader, (ulong)data.Length, out var result));
			Assert.Equal("h\u00E4l", result);
			// The constant's name is next
			Assert.Equal(2U + (uint)value.Length, reader.Position);

			reader = ByteArrayDataReaderFactory.CreateReader(Concat(LittleEndian.GetBytes((ushort)0x801B), [0]));
			Assert.True(NumericReader.TryReadNumeric(ref reader, 3, out result));
			Assert.Equal("", result);
			Assert.Equal(3U, reader.Position);
		}

		// The string must end in the record (at 'end'), or the constant is ignored
		[Theory]
		[InlineData(2)]
		[InlineData(3)]
		[InlineData(6)]
		public void Utf8StringConstantWithoutItsEndIsIgnored(int end) {
			var data = Concat(LittleEndian.GetBytes((ushort)0x801B), Encoding.ASCII.GetBytes("abcd\0"));
			var reader = ByteArrayDataReaderFactory.CreateReader(data);
			Assert.False(NumericReader.TryReadNumeric(ref reader, (ulong)end, out var result));
			Assert.Null(result);
		}

		// 'end' can be after the end of the data if the record's size is invalid
		[Fact]
		public void Utf8StringConstantIsNotReadPastTheEndOfTheData() {
			var data = Concat(LittleEndian.GetBytes((ushort)0x801B), Encoding.ASCII.GetBytes("abcd"));
			var reader = ByteArrayDataReaderFactory.CreateReader(data);
			Assert.False(NumericReader.TryReadNumeric(ref reader, 100, out _));
		}
	}
}
