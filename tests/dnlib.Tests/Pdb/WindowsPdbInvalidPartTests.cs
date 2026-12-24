// dnlib: See LICENSE.txt for more info

using System.IO;
using System.Linq;
using System.Text;
using dnlib.DotNet.Pdb.Managed;
using dnlib.TestUtils;
using Xunit;
using static dnlib.Tests.Pdb.CraftedWindowsPdb;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// Invalid or unusual data in one part of a Windows PDB that no writer creates. The managed reader threw, so
	/// the whole PDB wasn't used. Now only the invalid part is ignored.
	/// </summary>
	public class WindowsPdbInvalidPartTests {
		const uint MethodToken = 0x06000001;
		// The size of CraftedWindowsPdb.Function()'s record
		const int FunctionSize = 43;

		static void AssertSequencePointIsRead(byte[] pdb, int line = OneMethodLine, string url = "a.cs") {
			using (var module = LoadOneMethodModule(pdb)) {
				var sequencePoint = GetOneMethodSequencePoint(module)!;
				Assert.Equal(line, sequencePoint.StartLine);
				Assert.Equal(url, sequencePoint.Document.Url);
			}
		}

		// Two functions have the method's token: the first one is the method's function
		[Fact]
		public void FirstFunctionWithATokenIsUsed() {
			var strings = new Strings();
			var lines = Concat(FileInfo(new[] { strings.Add("a.cs") }),
				Lines(0, 2, new[] { (0U, 0U, (uint)OneMethodLine) }),
				Lines(2, 2, new[] { (0U, 0U, OneMethodLine + 1U) }));
			var symbols = Concat(Function(MethodToken, 0, 2, 4), Function(MethodToken, 2, 2, 4 + FunctionSize));
			var names = new[] { new NamedStream(0, StringTableStream) };
			AssertSequencePointIsRead(Create(Encoding.ASCII.GetBytes("/names\0"), names, strings.ToTable(), symbols, lines));
		}

		// Adds a debug header with a token map stream, and a symbol record stream with the entry point
		static byte[] AddTokenMapAndEntryPoint(byte[] pdb, uint[] map, uint entryPoint = MethodToken) {
			var file = new WindowsPdbFile(pdb);
			var mapData = new byte[map.Length * 4];
			for (int i = 0; i < map.Length; i++)
				WindowsPdbFile.WriteUInt32(mapData, i * 4, map[i]);
			int mapStream = file.AddStream(mapData);

			var symbols = new MemoryStream();
			var writer = new BinaryWriter(symbols);
			var name = Encoding.ASCII.GetBytes("COM+_Entry_Point\0");
			writer.Write((ushort)(2 + 10 + name.Length));
			writer.Write(WindowsPdbFile.S_PUB32);
			writer.Write(0);                // flags
			writer.Write(entryPoint);
			writer.Write((ushort)1);        // section
			writer.Write(name);
			int symbolStream = file.AddStream(symbols.ToArray());

			// The debug header is the last substream: 7 stream indexes, the last one is the token map
			var dbi = file.Streams[WindowsPdbFile.DbiStream]!;
			const int DebugHeaderSizeOffset = 48;
			Assert.Equal(0U, WindowsPdbFile.ReadUInt32(dbi, DebugHeaderSizeOffset));
			Assert.Equal(dbi.Length, file.GetDbiDebugHeaderOffset());
			var debugHeader = new byte[7 * 2];
			for (int i = 0; i < 6; i++)
				WindowsPdbFile.WriteUInt16(debugHeader, i * 2, 0xFFFF);
			WindowsPdbFile.WriteUInt16(debugHeader, 6 * 2, (ushort)mapStream);
			dbi = Concat(dbi, debugHeader);
			WindowsPdbFile.WriteUInt32(dbi, DebugHeaderSizeOffset, (uint)debugHeader.Length);
			WindowsPdbFile.WriteUInt16(dbi, WindowsPdbFile.DbiSymRecordStreamOffset, (ushort)symbolStream);
			file.Streams[WindowsPdbFile.DbiStream] = dbi;
			return file.ToArray();
		}

		// Fixed in this commit: an overflow in a checked build, and the PDB wasn't loaded
		[Fact]
		public void InvalidTokensWithTheHighBitSetAreIgnored() {
			var strings = new Strings();
			var lines = OneMethodLines(strings);
			var symbols = Concat(Function(MethodToken, 0, 2, 4), Function(0x86000001, 2, 2, 4 + FunctionSize));
			var names = new[] { new NamedStream(0, StringTableStream) };
			var pdb = AddTokenMapAndEntryPoint(Create(Encoding.ASCII.GetBytes("/names\0"), names, strings.ToTable(), symbols, lines), new uint[] { 0, 1 }, 0x86000001);
			AssertSequencePointIsRead(pdb);
			using (var module = LoadOneMethodModule(pdb))
				Assert.Null(module.PdbState!.UserEntryPoint);
		}

		// The token map has the real row of every row of the PDB. A token whose row isn't in the map isn't changed.
		[Theory]
		[InlineData(0)]
		[InlineData(1)]
		public void TokenThatIsNotInTheTokenMapIsNotChanged(int mapSize) {
			using (var module = LoadOneMethodModule(AddTokenMapAndEntryPoint(CreateWithOneMethod(), new uint[mapSize]))) {
				Assert.Equal(OneMethodLine, GetOneMethodSequencePoint(module)!.StartLine);
				Assert.Equal("M1", module.PdbState!.UserEntryPoint!.Name);
			}

			// The map is used if the row is in it: no method has row 2
			using (var module = LoadOneMethodModule(AddTokenMapAndEntryPoint(CreateWithOneMethod(), new uint[] { 0, 2 }))) {
				Assert.Null(GetOneMethodSequencePoint(module));
				// Its token isn't mapped
				Assert.Equal("M1", module.PdbState!.UserEntryPoint!.Name);
			}
		}

		// Only symbols with the C13 signature (4) are read: a module with another signature has no methods
		[Theory]
		[InlineData(1)]// CV_SIGNATURE_C7
		[InlineData(2)]// CV_SIGNATURE_C11
		[InlineData(0x12345678)]
		public void ModuleWithAnotherSymbolsSignatureHasNoMethods(uint signature) {
			var file = new WindowsPdbFile(CreateWithOneMethod());
			var stream = file.Streams[ModuleStream]!;
			Assert.Equal(4U, WindowsPdbFile.ReadUInt32(stream, 0));
			AssertSequencePointIsRead(file.ToArray());
			WindowsPdbFile.WriteUInt32(stream, 0, signature);
			using (var module = LoadOneMethodModule(file.ToArray()))
				Assert.Null(GetOneMethodSequencePoint(module));
		}

		// A module has one file info subsection. If there are more, only the first one is read: a file id is the
		// offset of the file in its subsection.
		[Fact]
		public void OnlyTheFirstFileInfoSubsectionIsRead() {
			byte[] CreatePdb(uint fileId) => CreateWithOneMethod(strings => {
				uint a = strings.Add("a.cs");
				uint b = strings.Add("b.cs");
				return Concat(FileInfo(new[] { a }), FileInfo(new[] { b, b }), Lines(0, 2, new[] { (fileId, 0U, (uint)OneMethodLine) }));
			});
			AssertSequencePointIsRead(CreatePdb(0));
			// The second file of the second subsection isn't a file
			AssertMethodHasNoSequencePoint(CreatePdb(8));
		}

		// Name id 0 is no string (niNil), so it's not the name of a file with sequence points
		[Fact]
		public void NameIdZeroIsNotAFileName() {
			var pdb = CreateWithOneMethod(strings => {
				strings.Add("a.cs");
				return Concat(FileInfo(new[] { 0U }), Lines(0, 2, new[] { (0U, 0U, (uint)OneMethodLine) }));
			});
			AssertMethodHasNoSequencePoint(pdb);
		}

		// A "/src/headerblock" stream: a 64-byte header and a map whose values (SrcHeaderOut, 40 bytes) have the
		// name ids of all files
		static byte[] SourceHeader(uint[] nameIds) {
			var ms = new MemoryStream();
			var writer = new BinaryWriter(ms);
			writer.Write(new byte[64]);
			writer.Write(nameIds.Length);       // count
			writer.Write(nameIds.Length);       // capacity
			int words = (nameIds.Length + 31) / 32;
			writer.Write(words);
			var present = new byte[words * 4];
			for (int i = 0; i < nameIds.Length; i++)
				present[i >> 3] |= (byte)(1 << (i & 7));
			writer.Write(present);
			writer.Write(0);                    // deleted words
			foreach (uint nameId in nameIds) {
				writer.Write(nameId);           // key
				writer.Write(40);               // size
				writer.Write(new byte[12]);
				writer.Write(nameId);           // file
				writer.Write(new byte[20]);
			}
			return ms.ToArray();
		}

		// The source header has the name ids of all files, also those without sequence points. It's optional, so
		// invalid data in it is ignored. The strings that are read can't be bigger than the string table (every id
		// could be a position in the same long string): a header id whose string doesn't fit is ignored too.
		[Fact]
		public void SourceHeaderNameIdsWhoseStringsAreTooBigAreIgnored() {
			const int length = 1000;
			var strings = new Strings();
			var lines = OneMethodLines(strings);
			uint longId = strings.Add(new string('b', length));
			var nameData = Encoding.ASCII.GetBytes("/names\0/src/headerblock\0");
			var names = new[] { new NamedStream(0, StringTableStream), new NamedStream(7, ModuleStream + 1) };
			// Name id 0 is no file, the next ones are in the long string, and the last one isn't in the table
			var nameIds = new uint[] { 0 }.Concat(Enumerable.Range(1, 20).Select(i => longId + (uint)i)).Concat(new[] { 0x10000000U }).ToArray();
			var pdb = Create(nameData, names, strings.ToTable(), Function(MethodToken, 0, 2, 4), lines, SourceHeader(nameIds));

			using (var module = LoadOneMethodModule(pdb)) {
				Assert.Equal("a.cs", GetOneMethodSequencePoint(module)!.Document.Url);
				// Only the first string in the long string fits
				Assert.Equal(new[] { new string('b', length - 1), "a.cs" }, module.PdbState!.Documents.Select(a => a.Url).ToArray());
			}
		}
	}
}
