// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using dnlib.TestUtils;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.Managed;
using dnlib.IO;
using dnlib.Tests.Writer;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// Creates a small Windows PDB from scratch, so tests that need a Windows PDB with unusual data
	/// also run on other OSes than Windows. Only what dnlib's managed reader reads is written.
	/// </summary>
	static class CraftedWindowsPdb {
		public static readonly Guid Guid = new("11111111-2222-3333-4444-555555555555");
		public const uint Age = 1;

		// Streams 0..3 are the old directory, the PDB info stream, TPI and DBI
		public const int StringTableStream = 4;
		public const int ModuleStream = 5;

		/// <summary>
		/// A named stream of the PDB info stream: <see cref="Name"/> is the name's position in the
		/// name data, and every entry is present
		/// </summary>
		public readonly struct NamedStream {
			public readonly uint Name;
			public readonly uint Stream;
			public NamedStream(uint name, uint stream) {
				Name = name;
				Stream = stream;
			}
		}

		/// <summary>
		/// Creates a PDB. Stream 1 has the named streams, stream 3 is a DBI stream with one module whose symbols
		/// and lines are <paramref name="moduleSymbols"/> and <paramref name="moduleLines"/> (if it's not null),
		/// stream 4 is a string table with <paramref name="strings"/>, stream 5 is the module, and
		/// <paramref name="extraStreams"/> are streams 6 and later.
		/// </summary>
		/// <param name="nameData">Name data of the PDB info stream</param>
		/// <param name="namedStreams">Named streams, eg. "/names" (the string table, normally stream 4)</param>
		/// <param name="strings">The string table's string data, and the positions of the strings in it</param>
		/// <param name="moduleSymbols">Symbol records of the module, or null if there's no module</param>
		/// <param name="moduleLines">Line subsections of the module</param>
		/// <param name="extraStreams">More streams</param>
		public static byte[] Create(byte[] nameData, NamedStream[] namedStreams, (byte[] data, uint[] positions) strings,
			byte[]? moduleSymbols = null, byte[]? moduleLines = null, params byte[][] extraStreams) =>
			CreateWithModules(1, nameData, namedStreams, strings, moduleSymbols, moduleLines, extraStreams);

		/// <summary>
		/// Same as <see cref="Create"/> but with more than one module. All of them use the same stream, which isn't valid.
		/// </summary>
		public static byte[] CreateWithModules(int moduleCount, byte[] nameData, NamedStream[] namedStreams, (byte[] data, uint[] positions) strings,
			byte[]? moduleSymbols, byte[]? moduleLines, params byte[][] extraStreams) {
			var dbi = Array.Empty<byte>();
			var module = Array.Empty<byte>();
			if (moduleSymbols is not null) {
				var lines = moduleLines ?? Array.Empty<byte>();
				var symbols = Concat(LittleEndian.GetBytes(4), moduleSymbols);
				module = Concat(symbols, lines);
				dbi = CreateDbi([.. Enumerable.Repeat((ModuleStream, symbols.Length, lines.Length), moduleCount)]);
			}
			var streams = new List<byte[]> {
				Array.Empty<byte>(),
				CreatePdbInfo(nameData, namedStreams),
				Array.Empty<byte>(),
				dbi,
				CreateStringTable(strings.data, strings.positions),
				module,
			};
			streams.AddRange(extraStreams);
			return CreateMsf(streams);
		}

		/// <summary>
		/// Creates a PDB with several modules that have a stream each. The string table is the only named stream.
		/// </summary>
		/// <param name="strings">String table</param>
		/// <param name="modules">The symbol records (<c>null</c> if the module has no symbols, not even the signature) and the
		/// line subsections of every module</param>
		public static byte[] CreateWithModuleStreams(Strings strings, params (byte[]? symbols, byte[] lines)[] modules) {
			var table = strings.ToTable();
			var infos = modules.Select((a, i) => (ModuleStream + i, a.symbols is null ? 0 : 4 + a.symbols.Length, a.lines.Length)).ToArray();
			return CreateMsf([
				[],
				CreatePdbInfo(Encoding.ASCII.GetBytes("/names\0"), [new NamedStream(0, StringTableStream)]),
				[],
				CreateDbi(infos),
				CreateStringTable(table.data, table.positions),
				.. modules.Select(a => a.symbols is null ? a.lines : Concat(LittleEndian.GetBytes(4), a.symbols, a.lines)),
			]);
		}

		/// <summary>
		/// The line of the only sequence point of <see cref="CreateWithOneMethod"/>'s method
		/// </summary>
		public const int OneMethodLine = 7;

		/// <summary>
		/// Creates a PDB with one method (token 0x06000001, 'nop; ret') that has one sequence point: line
		/// <see cref="OneMethodLine"/> of a.cs. The string table is the only named stream.
		/// </summary>
		/// <param name="createLines">Creates the line subsections, or null to use <see cref="OneMethodLines"/>.
		/// It can add more strings.</param>
		/// <param name="hashTable">false if the string table's hash table is empty</param>
		public static byte[] CreateWithOneMethod(Func<Strings, byte[]>? createLines = null, bool hashTable = true) {
			var strings = new Strings();
			var lines = (createLines ?? OneMethodLines)(strings);
			var table = strings.ToTable();
			if (!hashTable)
				table = (table.data, Array.Empty<uint>());
			var names = new[] { new NamedStream(0, StringTableStream) };
			return Create(Encoding.ASCII.GetBytes("/names\0"), names, table, Function(0x06000001, 0, 2, 4), lines);
		}

		/// <summary>
		/// The line subsections of <see cref="CreateWithOneMethod"/>: a file info subsection with a.cs and
		/// a lines subsection
		/// </summary>
		public static byte[] OneMethodLines(Strings strings) => OneMethodLines(strings, "a.cs");

		public static byte[] OneMethodLines(Strings strings, string fileName) =>
			Concat(FileInfo(new[] { strings.Add(fileName) }), Lines(0, 2, new[] { (0U, 0U, (uint)OneMethodLine) }));

		/// <summary>
		/// Loads a module with one method ('nop; ret') and <paramref name="pdb"/>
		/// </summary>
		public static ModuleDefMD LoadOneMethodModule(byte[] pdb) {
			var created = new CreatedModule();
			created.AddMethod("M1", OpCodes.Nop.ToInstruction(), OpCodes.Ret.ToInstruction());
			var module = ModuleDefMD.Load(created.Write());
			module.LoadPdb(Read(pdb));
			return module;
		}

		/// <summary>
		/// The sequence point of the first instruction of the method of <see cref="LoadOneMethodModule"/>,
		/// or null if it has none
		/// </summary>
		public static SequencePoint? GetOneMethodSequencePoint(ModuleDef module) {
			var body = CreatedModule.GetType(module).FindMethod("M1")!.Body!;
			return body.GetSequencePoint(body.Instructions[0]);
		}

		/// <summary>
		/// The method of <see cref="LoadOneMethodModule"/> is read but it has no sequence point
		/// </summary>
		public static void AssertMethodHasNoSequencePoint(byte[] pdb) {
			using var module = LoadOneMethodModule(pdb);
			Assert.Null(GetOneMethodSequencePoint(module));
			Assert.NotNull(CreatedModule.GetType(module).FindMethod("M1")!.Body!.PdbMethod);
		}

		public static PdbReader Read(byte[] pdb) {
			var reader = new PdbReader(Guid, Age);
			reader.Read(ByteArrayDataReaderFactory.CreateReader(pdb));
			return reader;
		}

		/// <summary>
		/// A string table that can be written to a PDB. <see cref="Add(string)"/> returns the
		/// position of the string.
		/// </summary>
		public sealed class Strings {
			readonly MemoryStream data = new();
			readonly List<uint> positions = [];

			public Strings() => data.WriteByte(0);

			public uint Add(string s) {
				uint pos = (uint)data.Length;
				var bytes = Encoding.UTF8.GetBytes(s + "\0");
				data.Write(bytes, 0, bytes.Length);
				positions.Add(pos);
				return pos;
			}

			public (byte[] data, uint[] positions) ToTable() => (data.ToArray(), positions.ToArray());
		}

		/// <summary>
		/// A S_GMANPROC record of a method whose code starts at <paramref name="offset"/> in section 1.
		/// <paramref name="recordOffset"/> is the record's offset in the module stream.
		/// <paramref name="records"/> are the symbol records in the method's scope.
		/// </summary>
		public static byte[] Function(uint token, uint offset, uint codeSize, int recordOffset, params byte[][] records) {
			var scopeData = Concat(records);
			var ms = new MemoryStream();
			var writer = new BinaryWriter(ms);
			writer.Write((ushort)41);
			writer.Write((ushort)0x112A);
			writer.Write(0);                        // parent
			writer.Write(recordOffset + 2 + 41 + scopeData.Length); // end
			writer.Write(0);                        // next
			writer.Write(codeSize);
			writer.Write(0L);                       // debug start, debug end
			writer.Write(token);
			writer.Write(offset);
			writer.Write((ushort)1);                // section
			writer.Write(new byte[3]);              // flags, return register
			writer.Write((byte)'f');
			writer.Write((byte)0);
			writer.Write(scopeData);
			return ms.ToArray();
		}

		/// <summary>
		/// A S_BLOCK32 record: a scope whose records end at offset <paramref name="end"/> in the module stream
		/// </summary>
		public static byte[] Block(int end, uint offset, uint codeSize) =>
			Concat(LittleEndian.GetBytes((ushort)21), LittleEndian.GetBytes((ushort)0x1103), LittleEndian.GetBytes(0), LittleEndian.GetBytes(end), LittleEndian.GetBytes(codeSize),
				LittleEndian.GetBytes(offset), LittleEndian.GetBytes((ushort)1), new byte[1]);
		public const int BlockSize = 23;

		/// <summary>
		/// A S_MANSLOT record: a local
		/// </summary>
		public static byte[] Local(string name, int index) {
			var record = Concat(LittleEndian.GetBytes((ushort)0x1120), LittleEndian.GetBytes(index), new byte[12], Encoding.UTF8.GetBytes(name + "\0"));
			return Concat(LittleEndian.GetBytes((ushort)record.Length), record);
		}

		/// <summary>
		/// A S_OEM record with an attribute of a method (ISymUnmanagedWriter.SetSymAttribute())
		/// </summary>
		public static byte[] Attribute(string name, byte[] data) {
			var record = Concat(LittleEndian.GetBytes((ushort)0x0404), new Guid("C6EA3FC9-59B3-49D6-BC25-0902BBABB460").ToByteArray(), LittleEndian.GetBytes(0), Encoding.Unicode.GetBytes(name + "\0"), data);
			return Concat(LittleEndian.GetBytes((ushort)record.Length), record);
		}

		/// <summary>
		/// A file info subsection. Its entries are at offsets 0, 8, 16, ...
		/// </summary>
		public static byte[] FileInfo(IEnumerable<uint> nameIds) {
			var entries = new MemoryStream();
			var writer = new BinaryWriter(entries);
			foreach (var nameId in nameIds) {
				writer.Write(nameId);
				writer.Write(0);    // checksum size, checksum type, padding
			}
			return Subsection(0xF4, entries.ToArray());
		}

		/// <summary>
		/// A file info subsection whose files have checksums. The first entry is at offset 0, the next one at the next multiple
		/// of 4 after the 6 bytes of the entry and its checksum.
		/// </summary>
		public static byte[] FileInfo(params (uint nameId, byte checkSumType, byte[] checkSum)[] files) {
			var entries = new MemoryStream();
			var writer = new BinaryWriter(entries);
			foreach (var (nameId, checkSumType, checkSum) in files) {
				writer.Write(nameId);
				writer.Write((byte)checkSum.Length);
				writer.Write(checkSumType);
				writer.Write(checkSum);
				while (entries.Length % 4 != 0)
					writer.Write((byte)0);
			}
			return Subsection(0xF4, entries.ToArray());
		}

		/// <summary>
		/// The record with the language (CV_CFL_LANG) of a module: S_COMPILE (0x0001), S_COMPILE2 (0x1116) or S_COMPILE3 (0x113C)
		/// </summary>
		public static byte[] Compiler(ushort type, byte language) {
			// S_COMPILE: machine, language, 2 bytes of flags. The others: language, 3 bytes of flags, machine and versions
			byte[] data = type == 1 ? [0xD0, language, 0, 0, 0] : [language, 0, 0, 0, 0xD0, .. new byte[17]];
			var record = Concat(LittleEndian.GetBytes(type), data, new byte[1]);
			return Concat(LittleEndian.GetBytes((ushort)record.Length), record);
		}

		/// <summary>
		/// A lines subsection of the function at <paramref name="offset"/> in section 1. Every block
		/// has one sequence point: the file info entry, IL offset and line.
		/// </summary>
		public static byte[] Lines(uint offset, uint codeSize, IEnumerable<(uint fileId, uint ilOffset, uint line)> blocks) {
			var ms = new MemoryStream();
			var writer = new BinaryWriter(ms);
			writer.Write(offset);
			writer.Write((ushort)1);    // section
			writer.Write((ushort)0);    // flags
			writer.Write(codeSize);
			foreach (var (fileId, ilOffset, line) in blocks) {
				writer.Write(fileId);
				writer.Write(1);        // count
				writer.Write(20);       // size of block
				writer.Write(ilOffset);
				writer.Write(line);
			}
			return Subsection(0xF2, ms.ToArray());
		}

		static byte[] Subsection(uint type, byte[] data) {
			var ms = new MemoryStream();
			var writer = new BinaryWriter(ms);
			writer.Write(type);
			writer.Write(data.Length);
			writer.Write(data);
			while (ms.Length % 4 != 0)
				writer.Write((byte)0);
			return ms.ToArray();
		}

		public static byte[] Concat(params byte[][] arrays) => [.. arrays.SelectMany(a => a)];

		static byte[] CreatePdbInfo(byte[] nameData, NamedStream[] namedStreams) {
			var ms = new MemoryStream();
			var writer = new BinaryWriter(ms);
			writer.Write(20000404);
			writer.Write(0x12345678);
			writer.Write(Age);
			writer.Write(Guid.ToByteArray());
			writer.Write(nameData.Length);
			writer.Write(nameData);
			int words = (namedStreams.Length + 31) / 32;
			writer.Write(namedStreams.Length);
			writer.Write(namedStreams.Length);
			writer.Write(words);
			var present = new byte[words * 4];
			for (int i = 0; i < namedStreams.Length; i++)
				present[i >> 3] |= (byte)(1 << (i & 7));
			writer.Write(present);
			writer.Write(0);    // deleted words
			foreach (var namedStream in namedStreams) {
				writer.Write(namedStream.Name);
				writer.Write(namedStream.Stream);
			}
			return ms.ToArray();
		}

		static byte[] CreateStringTable(byte[] data, uint[] positions) {
			var ms = new MemoryStream();
			var writer = new BinaryWriter(ms);
			writer.Write(0xEFFEEFFE);
			writer.Write(1);
			writer.Write(data.Length);
			writer.Write(data);
			writer.Write(positions.Length);
			foreach (var pos in positions)
				writer.Write(pos);
			writer.Write(positions.Length);
			return ms.ToArray();
		}

		/// <summary>
		/// Creates a PDB without modules that has a symbol record stream
		/// </summary>
		public static byte[] CreateWithSymbolRecords(byte[] records) {
			var strings = new Strings().ToTable();
			var streams = new List<byte[]> {
				Array.Empty<byte>(),
				CreatePdbInfo(Encoding.ASCII.GetBytes("/names\0"), [new NamedStream(0, StringTableStream)]),
				Array.Empty<byte>(),
				CreateDbi([], symbolRecordStream: 5),
				CreateStringTable(strings.data, strings.positions),
				records,
			};
			return CreateMsf(streams);
		}

		static byte[] CreateDbi((int stream, int symbolsSize, int linesSize)[] moduleInfos, ushort symbolRecordStream = 0xFFFF) {
			var modules = new MemoryStream();
			var mw = new BinaryWriter(modules);
			foreach (var (moduleStream, symbolsSize, linesSize) in moduleInfos) {
				mw.Write(new byte[34]);
				mw.Write((ushort)moduleStream);
				mw.Write(symbolsSize);
				mw.Write(0);                // old lines
				mw.Write(linesSize);
				mw.Write(new byte[16]);
				mw.Write(Encoding.ASCII.GetBytes("m\0o\0"));
				while (modules.Length % 4 != 0)
					mw.Write((byte)0);
			}

			var ms = new MemoryStream();
			var writer = new BinaryWriter(ms);
			writer.Write(new byte[20]);
			writer.Write(symbolRecordStream);   // 0xFFFF if there's none
			writer.Write((ushort)0);
			writer.Write((int)modules.Length);
			writer.Write(new byte[36]);     // other sizes, no debug header
			writer.Write(modules.ToArray());
			return ms.ToArray();
		}

		static byte[] CreateMsf(List<byte[]> streams) {
			const int pageSize = 4096;
			static int Pages(long size) => (int)((size + pageSize - 1) / pageSize);
			int rootSize = 4 + 4 * streams.Count + 4 * streams.Sum(a => Pages(a.Length));
			int rootPageCount = Pages(rootSize);
			int ptrPageCount = Pages(rootPageCount * 4L);
			int headerPages = Pages(52 + 4L * ptrPageCount);
			int nextPage = headerPages;
			var body = new MemoryStream();
			int[] AddPages(byte[] data) {
				int count = Pages(data.Length);
				var pages = Enumerable.Range(nextPage, count).ToArray();
				nextPage += count;
				body.Write(data, 0, data.Length);
				var padding = new byte[(long)count * pageSize - data.Length];
				body.Write(padding, 0, padding.Length);
				return pages;
			}
			var streamPages = streams.Select(AddPages).ToList();
			var root = new MemoryStream();
			var rw = new BinaryWriter(root);
			rw.Write(streams.Count);
			foreach (var stream in streams)
				rw.Write(stream.Length);
			foreach (var pages in streamPages) {
				foreach (var page in pages)
					rw.Write(page);
			}
			var rootPages = AddPages(root.ToArray());
			var ptr = new MemoryStream();
			var pw = new BinaryWriter(ptr);
			foreach (var page in rootPages)
				pw.Write(page);
			var ptrPages = AddPages(ptr.ToArray());

			var header = new MemoryStream();
			var hw = new BinaryWriter(header);
			hw.Write(Encoding.ASCII.GetBytes("Microsoft C/C++ MSF 7.00\r\n\u001ADS\0"));
			hw.Write((short)0);
			hw.Write(pageSize);
			hw.Write(1);                // free page map
			hw.Write(nextPage);         // page count
			hw.Write((int)root.Length);
			hw.Write(0);
			foreach (var page in ptrPages)
				hw.Write(page);
			hw.Write(new byte[(long)headerPages * pageSize - header.Length]);
			return Concat(header.ToArray(), body.ToArray());
		}
	}
}
