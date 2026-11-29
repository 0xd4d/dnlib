// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The streams of a Windows PDB file (an MSF file), so that a test can change them and create a new file.
	/// An MSF file is made of pages. The header (page 0) says where the root directory is, and the root
	/// directory has the size of every stream and the numbers of its pages. Stream 1 is the PDB info stream
	/// (GUID, age and the names of the named streams), stream 3 is the DBI stream (the modules), and every
	/// module has a stream with its symbol records and its line numbers.
	/// </summary>
	sealed class WindowsPdbFile {
		const string Signature = "Microsoft C/C++ MSF 7.00\r\n\u001ADS\0";

		public const int PdbInfoStream = 1;
		public const int DbiStream = 3;

		public const ushort S_END = 0x0006;
		public const ushort S_BLOCK32 = 0x1103;
		public const ushort S_PUB32 = 0x110E;
		public const ushort S_MANSLOT = 0x1120;
		public const ushort S_UNAMESPACE = 0x1124;
		public const ushort S_GMANPROC = 0x112A;
		public const ushort S_MANCONSTANT = 0x112D;

		public readonly uint PageSize;

		/// <summary>
		/// The content of every stream, null if it's deleted (its size is 0xFFFFFFFF)
		/// </summary>
		public readonly List<byte[]?> Streams = new List<byte[]?>();

		public WindowsPdbFile(byte[] pdb) {
			Assert.Equal(Signature, Encoding.ASCII.GetString(pdb, 0, Signature.Length));
			PageSize = ReadUInt32(pdb, 0x20);
			uint rootSize = ReadUInt32(pdb, 0x2C);
			uint rootPageCount = (rootSize + PageSize - 1) / PageSize;
			var rootPages = new List<uint>();
			for (uint ptrIndex = 0; rootPages.Count < rootPageCount; ptrIndex++) {
				uint ptrPage = ReadUInt32(pdb, 0x34 + (int)ptrIndex * 4);
				for (uint i = 0; i < PageSize / 4 && rootPages.Count < rootPageCount; i++)
					rootPages.Add(ReadUInt32(pdb, (int)(ptrPage * PageSize + i * 4)));
			}
			var root = ReadPages(pdb, rootPages, rootSize);

			int streamCount = (int)ReadUInt32(root, 0);
			int pos = 4 + streamCount * 4;
			for (int i = 0; i < streamCount; i++) {
				uint size = ReadUInt32(root, 4 + i * 4);
				if (size == uint.MaxValue) {
					Streams.Add(null);
					continue;
				}
				var pages = new List<uint>();
				for (uint j = 0; j < (size + PageSize - 1) / PageSize; j++, pos += 4)
					pages.Add(ReadUInt32(root, pos));
				Streams.Add(ReadPages(pdb, pages, size));
			}
		}

		byte[] ReadPages(byte[] pdb, List<uint> pages, uint size) {
			var data = new byte[size];
			for (int i = 0; i < pages.Count; i++) {
				int offset = i * (int)PageSize;
				Array.Copy(pdb, pages[i] * PageSize, data, offset, Math.Min(PageSize, size - offset));
			}
			return data;
		}

		/// <summary>
		/// Creates the PDB file: the header, two pages for the free page map (which the readers don't read), the
		/// streams, the root directory and the page with the numbers of the root directory's pages
		/// </summary>
		public byte[] ToArray() {
			var pages = new List<byte[]>();
			pages.Add(new byte[PageSize]);
			pages.Add(new byte[PageSize]);
			pages.Add(new byte[PageSize]);

			var root = new MemoryStream();
			var rootWriter = new BinaryWriter(root);
			rootWriter.Write(Streams.Count);
			foreach (var stream in Streams)
				rootWriter.Write(stream is null ? uint.MaxValue : (uint)stream.Length);
			foreach (var stream in Streams) {
				if (stream is null)
					continue;
				foreach (int page in AddPages(pages, stream))
					rootWriter.Write(page);
			}
			var rootPages = AddPages(pages, root.ToArray());
			var ptrPageData = new byte[PageSize];
			Assert.True(rootPages.Count <= PageSize / 4);
			for (int i = 0; i < rootPages.Count; i++)
				WriteUInt32(ptrPageData, i * 4, (uint)rootPages[i]);
			int ptrPage = AddPages(pages, ptrPageData)[0];

			var header = pages[0];
			Encoding.ASCII.GetBytes(Signature, 0, Signature.Length, header, 0);
			WriteUInt32(header, 0x20, PageSize);
			WriteUInt32(header, 0x24, 1);
			WriteUInt32(header, 0x28, (uint)pages.Count);
			WriteUInt32(header, 0x2C, (uint)root.Length);
			WriteUInt32(header, 0x34, (uint)ptrPage);

			var result = new byte[pages.Count * PageSize];
			for (int i = 0; i < pages.Count; i++)
				Array.Copy(pages[i], 0, result, i * PageSize, PageSize);
			return result;
		}

		/// <summary>
		/// Changes the number of streams in the root directory of a file that <see cref="ToArray"/> created
		/// </summary>
		public static void SetStreamCount(byte[] pdb, uint count) {
			uint pageSize = ReadUInt32(pdb, 0x20);
			uint ptrPage = ReadUInt32(pdb, 0x34);
			uint rootPage = ReadUInt32(pdb, (int)(ptrPage * pageSize));
			WriteUInt32(pdb, (int)(rootPage * pageSize), count);
		}

		List<int> AddPages(List<byte[]> pages, byte[] data) {
			var numbers = new List<int>();
			for (int offset = 0; offset < data.Length; offset += (int)PageSize) {
				var page = new byte[PageSize];
				Array.Copy(data, offset, page, 0, Math.Min((int)PageSize, data.Length - offset));
				numbers.Add(pages.Count);
				pages.Add(page);
			}
			return numbers;
		}

		/// <summary>
		/// Adds a stream, returns its index
		/// </summary>
		public int AddStream(byte[] data) {
			Streams.Add(data);
			return Streams.Count - 1;
		}

		/// <summary>
		/// The offset of the name map in the PDB info stream: uint version, uint timestamp, uint age, Guid guid,
		/// uint size of the names, the names (zero-terminated)
		/// </summary>
		public const int NamesSizeOffset = 28;

		/// <summary>
		/// The named streams: the offset in the PDB info stream of the entry's stream index, by the name
		/// </summary>
		public Dictionary<string, int> GetNamedStreamEntries() {
			var info = Streams[PdbInfoStream]!;
			int namesSize = (int)ReadUInt32(info, NamesSizeOffset);
			int names = NamesSizeOffset + 4;
			int pos = names + namesSize;
			/*uint count = */
			ReadUInt32(info, pos);
			uint capacity = ReadUInt32(info, pos + 4);
			int presentWords = (int)ReadUInt32(info, pos + 8);
			var present = new System.Collections.BitArray(Sub(info, pos + 12, presentWords * 4));
			pos += 12 + presentWords * 4;
			int deletedWords = (int)ReadUInt32(info, pos);
			pos += 4 + deletedWords * 4;
			var result = new Dictionary<string, int>();
			for (int i = 0; i < capacity; i++) {
				if (i >= present.Count || !present[i])
					continue;
				int nameOffset = (int)ReadUInt32(info, pos);
				result.Add(ReadCString(info, names + nameOffset), pos + 4);
				pos += 8;
			}
			return result;
		}

		/// <summary>
		/// The offset in the PDB info stream of the word count of the bit vector of the present entries of the name map
		/// </summary>
		public int GetPresentWordsOffset() => NamesSizeOffset + 4 + (int)ReadUInt32(Streams[PdbInfoStream]!, NamesSizeOffset) + 8;

		public int GetNamedStream(string name) => (int)ReadUInt32(Streams[PdbInfoStream]!, GetNamedStreamEntries()[name]);

		public void SetNamedStream(string name, uint index) => WriteUInt32(Streams[PdbInfoStream]!, GetNamedStreamEntries()[name], index);

		/// <summary>
		/// A module of the DBI stream: the offset of its entry in the DBI stream, its stream and the sizes of
		/// its symbols, its old line numbers and its line numbers
		/// </summary>
		public sealed class DbiModule {
			public int EntryOffset;
			public int Stream;
			public int SymbolsSize;
			public int LinesSize;
			public string Name = null!;
			public const int StreamOffset = 34;
			public const int SymbolsSizeOffset = 36;
			public const int OldLinesSizeOffset = 40;
			public const int LinesSizeOffset = 44;
		}

		public const int DbiHeaderSize = 64;
		public const int DbiModulesSizeOffset = 24;
		public const int DbiSymRecordStreamOffset = 20;

		public List<DbiModule> GetModules() {
			var dbi = Streams[DbiStream]!;
			int size = (int)ReadUInt32(dbi, DbiModulesSizeOffset);
			var modules = new List<DbiModule>();
			for (int pos = DbiHeaderSize; pos < DbiHeaderSize + size;) {
				var module = new DbiModule {
					EntryOffset = pos,
					Stream = ReadUInt16(dbi, pos + DbiModule.StreamOffset),
					SymbolsSize = (int)ReadUInt32(dbi, pos + DbiModule.SymbolsSizeOffset),
					LinesSize = (int)ReadUInt32(dbi, pos + DbiModule.LinesSizeOffset),
				};
				pos += 64;
				module.Name = ReadCString(dbi, pos);
				pos += Encoding.UTF8.GetByteCount(module.Name) + 1;
				pos += Encoding.UTF8.GetByteCount(ReadCString(dbi, pos)) + 1;
				pos = (pos + 3) & ~3;
				modules.Add(module);
			}
			return modules;
		}

		/// <summary>
		/// The only module that has symbols (the compiler's module)
		/// </summary>
		public DbiModule GetCodeModule() => GetModules().Find(a => a.Stream != 0xFFFF && a.SymbolsSize > 4)!;

		/// <summary>
		/// The offset in the DBI stream of the optional debug header, an array of stream indexes. Index 6 is
		/// the token map stream.
		/// </summary>
		public int GetDbiDebugHeaderOffset() {
			var dbi = Streams[DbiStream]!;
			int pos = DbiHeaderSize;
			// Module info, section contributions, section map, file info, type server map and EC substreams
			foreach (int offset in new[] { 24, 28, 32, 36, 40, 52 })
				pos += (int)ReadUInt32(dbi, offset);
			return pos;
		}

		/// <summary>
		/// A symbol record: its offset (of its size field) in its stream, its size (with the size field) and its type
		/// </summary>
		public readonly struct SymbolRecord {
			public readonly int Offset;
			public readonly int Size;
			public readonly ushort Type;
			public SymbolRecord(int offset, int size, ushort type) {
				Offset = offset;
				Size = size;
				Type = type;
			}
		}

		public static List<SymbolRecord> GetSymbolRecords(byte[] stream, int start, int end) {
			var records = new List<SymbolRecord>();
			for (int pos = start; pos < end;) {
				int size = ReadUInt16(stream, pos) + 2;
				records.Add(new SymbolRecord(pos, size, ReadUInt16(stream, pos + 2)));
				pos += size;
			}
			return records;
		}

		/// <summary>
		/// The symbol records of the code module (after the signature 4)
		/// </summary>
		public List<SymbolRecord> GetCodeModuleSymbols() {
			var module = GetCodeModule();
			return GetSymbolRecords(Streams[module.Stream]!, 4, module.SymbolsSize);
		}

		/// <summary>
		/// The S_MANCONSTANT record of a constant. Its name follows the numeric leaf (at offset 8) of the value.
		/// </summary>
		public SymbolRecord GetConstant(string name) {
			var stream = Streams[GetCodeModule().Stream]!;
			foreach (var record in GetCodeModuleSymbols()) {
				if (record.Type != S_MANCONSTANT)
					continue;
				if (ReadCString(stream, record.Offset + GetConstantNameOffset(stream, record)) == name)
					return record;
			}
			throw new InvalidOperationException($"No constant {name}");
		}

		/// <summary>
		/// The offset of the name in an S_MANCONSTANT record
		/// </summary>
		public static int GetConstantNameOffset(byte[] stream, SymbolRecord record) => 8 + GetNumericLeafSize(stream, record.Offset + 8);

		static int GetNumericLeafSize(byte[] data, int offset) {
			ushort leaf = ReadUInt16(data, offset);
			if (leaf < 0x8000)
				return 2;
			switch (leaf) {
			case 0x8000: return 3;// LF_CHAR
			case 0x8001: case 0x8002: return 4;// LF_SHORT, LF_USHORT
			case 0x8003: case 0x8004: case 0x8005: return 6;// LF_LONG, LF_ULONG, LF_REAL32
			case 0x8006: case 0x8009: case 0x800A: case 0x801A: return 10;// LF_REAL64, LF_QUADWORD, LF_UQUADWORD, LF_DATE
			case 0x8010: return 4 + ReadUInt16(data, offset + 2);// LF_VARSTRING
			case 0x8019: return 18;// LF_VARIANT
			default: throw new InvalidOperationException($"Unknown numeric leaf 0x{leaf:X4}");
			}
		}

		/// <summary>
		/// The S_GMANPROC records of the code module by the token of their method (at offset 28)
		/// </summary>
		public Dictionary<uint, SymbolRecord> GetFunctions() {
			var stream = Streams[GetCodeModule().Stream]!;
			var result = new Dictionary<uint, SymbolRecord>();
			foreach (var record in GetCodeModuleSymbols()) {
				if (record.Type == S_GMANPROC)
					result.Add(ReadUInt32(stream, record.Offset + FunctionTokenOffset), record);
			}
			return result;
		}

		public const int FunctionTokenOffset = 28;

		public static string ReadCString(byte[] data, int offset) {
			int end = Array.IndexOf(data, (byte)0, offset);
			return Encoding.UTF8.GetString(data, offset, end - offset);
		}

		static byte[] Sub(byte[] data, int offset, int length) {
			var result = new byte[length];
			Array.Copy(data, offset, result, 0, length);
			return result;
		}

		public static ushort ReadUInt16(byte[] data, int offset) => (ushort)(data[offset] | (data[offset + 1] << 8));
		public static uint ReadUInt32(byte[] data, int offset) => (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));
		public static void WriteUInt16(byte[] data, int offset, ushort value) {
			data[offset] = (byte)value;
			data[offset + 1] = (byte)(value >> 8);
		}
		public static void WriteUInt32(byte[] data, int offset, uint value) {
			data[offset] = (byte)value;
			data[offset + 1] = (byte)(value >> 8);
			data[offset + 2] = (byte)(value >> 16);
			data[offset + 3] = (byte)(value >> 24);
		}
	}
}
