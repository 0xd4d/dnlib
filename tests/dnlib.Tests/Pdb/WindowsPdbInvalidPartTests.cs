// dnlib: See LICENSE.txt for more info

using System.IO;
using System.Text;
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
		static byte[] AddTokenMapAndEntryPoint(byte[] pdb, uint[] map) {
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
			writer.Write(MethodToken);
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
				Assert.Null(module.PdbState!.UserEntryPoint);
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

		// A module has one file info subsection. The files of the first one are used if there are more.
		[Fact]
		public void FirstFileInfoSubsectionIsUsed() =>
			AssertSequencePointIsRead(CreateWithOneMethod(strings => {
				uint a = strings.Add("a.cs");
				uint b = strings.Add("b.cs");
				return Concat(FileInfo(new[] { a }), FileInfo(new[] { b, a }), Lines(0, 2, new[] { (0U, 0U, (uint)OneMethodLine) }));
			}));
	}
}
