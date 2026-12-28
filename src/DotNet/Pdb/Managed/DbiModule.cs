// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet.Pdb.Symbols;
using dnlib.IO;

namespace dnlib.DotNet.Pdb.Managed {
	sealed class DbiModule {
		public DbiModule() {
			Functions = [];
			Documents = [];
		}

		public ushort StreamId { get; private set; }
		uint cbSyms;
		uint cbOldLines;
		uint cbLines;

		public string ModuleName { get; private set; } = null!;
		public string ObjectName { get; private set; } = null!;

		public List<DbiFunction> Functions { get; private set; }
		public List<DbiDocument> Documents { get; private set; }

		// The language of the module's source code or null if it's unknown
		Guid? language;

		public void Read(ref DataReader reader) {
			reader.Position += 34;
			StreamId = reader.ReadUInt16();
			cbSyms = reader.ReadUInt32();
			cbOldLines = reader.ReadUInt32();
			cbLines = reader.ReadUInt32();
			reader.Position += 16;

			if (unchecked((int)cbSyms) < 0)
				cbSyms = 0;
			if (unchecked((int)cbOldLines) < 0)
				cbOldLines = 0;
			if (unchecked((int)cbLines) < 0)
				cbLines = 0;

			ModuleName = PdbReader.ReadCString(ref reader);
			ObjectName = PdbReader.ReadCString(ref reader);

			reader.Position = (reader.Position + 3) & (~3U);
		}

		public void LoadFunctions(PdbReader pdbReader, ref DataReader reader) {
			reader.Position = 0;
			// A module can have no symbols, not even the signature
			if (cbSyms == 0)
				return;
			try {
				ReadFunctions(reader.Slice(reader.Position, cbSyms));
			}
			catch (Exception ex) when (PdbReader.IsInvalidDataException(ex)) {
				// The functions before the invalid data are valid
			}

			if (Functions.Count > 0) {
				reader.Position += cbSyms + cbOldLines;
				ReadLines(pdbReader, reader.Slice(reader.Position, cbLines));
			}
		}

		/// <summary>
		/// Reads the files of a module without managed functions. Must be called after <see cref="LoadFunctions"/>.
		/// </summary>
		public void LoadDocuments(PdbReader pdbReader, ref DataReader reader) {
			reader.Position = cbSyms + cbOldLines;
			ReadFiles(pdbReader, null, reader.Slice(reader.Position, cbLines));
		}

		void ReadFunctions(DataReader reader) {
			// Only C13 symbols (CV_SIGNATURE_C13) are read. A module with older symbols (written by old tools)
			// or with an unknown signature has no methods, the other modules are still read.
			if (reader.ReadUInt32() != 4)
				return;

			while (reader.Position < reader.Length) {
				var size = reader.ReadUInt16();
				var begin = reader.Position;
				var end = begin + size;

				var type = (SymbolType)reader.ReadUInt16();
				switch (type) {
				case SymbolType.S_GMANPROC:
				case SymbolType.S_LMANPROC:
					var func = new DbiFunction();
					func.Read(ref reader, end);
					Functions.Add(func);
					break;
				case SymbolType.S_COMPILE:
				case SymbolType.S_COMPILE2:
				case SymbolType.S_COMPILE3:
					// The native reader uses the first record
					if (language is null) {
						// S_COMPILE has the machine before the language
						if (type == SymbolType.S_COMPILE)
							reader.Position++;
						if (reader.Position < end)
							language = GetLanguage(reader.ReadByte());
					}
					reader.Position = end;
					break;
				default:
					reader.Position = end;
					break;
				}
			}
		}

		// The same languages as the native reader. All other values (CV_CFL_LANG) are C++, the default language of a document.
		// The GUIDs are in corsym.h.
		static Guid GetLanguage(byte language) =>
			language switch {
				0 => new Guid("63A08714-FC37-11D2-904C-00C04FA302A1"),// C
				4 => new Guid("AF046CD2-D0E1-11D2-977C-00A0C9B4D50C"),// Pascal
				6 => new Guid("AF046CD1-D0E1-11D2-977C-00A0C9B4D50C"),// Cobol
				10 => PdbDocumentConstants.LanguageCSharp,
				11 => PdbDocumentConstants.LanguageVisualBasic,
				12 => new Guid("AF046CD3-D0E1-11D2-977C-00A0C9B4D50C"),// IL
				13 => new Guid("3A12D0B4-C26C-11D0-B442-00A0244A1DD2"),// Java
				14 => new Guid("3A12D0B6-C26C-11D0-B442-00A0244A1DD2"),// JScript
				_ => PdbDocumentConstants.LanguageCPlusPlus,
			};

		void ReadLines(PdbReader pdbReader, DataReader reader) {
			var docs = new Dictionary<uint, DbiDocument>();
			ReadFiles(pdbReader, docs, reader);

			// A stable sort (Array.Sort() isn't): functions with the same address and size keep the order of the symbols
			var sortedFuncs = Functions.OrderBy(a => a.Address).ThenBy(a => a.Size).ToArray();
			Dictionary<int, int>? nextFuncs = null;

			reader.Position = 0;
			while (reader.Position < reader.Length) {
				var sig = (ModuleStreamType)reader.ReadUInt32();
				var size = reader.ReadUInt32();
				var begin = reader.Position;
				var end = GetEnd(ref reader, begin, size);

				if (sig == ModuleStreamType.Lines)
					ReadLines(sortedFuncs, ref nextFuncs, docs, ref reader, end);

				reader.Position = GetNextSubsection(ref reader, end);
			}
		}

		// A big size could wrap around to an earlier position and the caller would loop forever
		static uint GetEnd(ref DataReader reader, uint begin, uint size) {
			ulong end = (ulong)begin + size;
			if (end > reader.Length)
				throw new PdbException("Invalid size");
			return (uint)end;
		}

		// A subsection's size doesn't include the padding that aligns the next subsection
		static uint GetNextSubsection(ref DataReader reader, uint end) =>
			(uint)Math.Min(((ulong)end + 3) & ~3UL, reader.Length);

		void ReadFiles(PdbReader pdbReader, Dictionary<uint, DbiDocument>? documents, DataReader reader) {
			reader.Position = 0;
			while (reader.Position < reader.Length) {
				var sig = (ModuleStreamType)reader.ReadUInt32();
				var size = reader.ReadUInt32();
				var begin = reader.Position;
				var end = GetEnd(ref reader, begin, size);

				// A module has one file info subsection. If there are more, only the first one is read.
				if (sig == ModuleStreamType.FileInfo) {
					ReadFiles(pdbReader, documents, ref reader, end);
					break;
				}

				reader.Position = GetNextSubsection(ref reader, end);
			}
		}

		// documents: updated with the offset and document of every file, or null if the module has no sequence points to read
		void ReadFiles(PdbReader pdbReader, Dictionary<uint, DbiDocument>? documents, ref DataReader reader, uint end) {
			var begin = reader.Position;
			while (reader.Position < end) {
				var id = reader.Position - begin;

				var nameId = reader.ReadUInt32();
				var len = reader.ReadByte();
				var type = reader.ReadByte();
				// The sequence points that use an invalid file are ignored
				var doc = pdbReader.TryGetDocument(nameId);
				if (doc is not null)
					documents?.Add(id, doc);

				var checkSumPos = reader.Position;
				if (doc is not null && checkSumPos <= end && len <= end - checkSumPos)
					doc.SetModuleInfo(language, type, doc.NeedsCheckSum ? reader.ReadBytes(len) : Array2.Empty<byte>());

				reader.Position = checkSumPos + len;
				reader.Position = (reader.Position + 3) & (~3U);
			}
		}

		// Finds the first function with this address and size, or the next function if there's none
		static int FindFunction(DbiFunction[] funcs, PdbAddress address, uint size) {
			int first = 0;
			int last = funcs.Length - 1;
			while (first <= last) {
				var index = first + ((last - first) >> 1);
				var func = funcs[index];
				if (func.Address < address || (func.Address == address && func.Size < size))
					first = index + 1;
				else
					last = index - 1;
			}
			return first;
		}

		// A line block only has the address and the size of its function. Normally every function has its own address, but
		// if several functions have the same one (the size of a function without code is 0, and C++'s linker merges equal
		// functions), it's the block of a function with the same size. If there are several of them, the 1st block is the
		// 1st function's block, the 2nd block is the 2nd function's, etc. If no function has that size, it's the block of
		// the next function with that address.
		// nextFuncs has the index of the next function of a group. The key is the index of the group's first function (its
		// complement if it's the group of all functions with that address).
		static DbiFunction? GetFunctionWithoutLines(DbiFunction[] funcs, ref Dictionary<int, int>? nextFuncs, PdbAddress address, uint size) {
			int first = FindFunction(funcs, address, size);
			if (first < funcs.Length && funcs[first].Address == address && funcs[first].Size == size)
				return GetNextFunction(funcs, ref nextFuncs, first, first, sameSize: true);
			first = FindFunction(funcs, address, 0);
			return first < funcs.Length && funcs[first].Address == address ? GetNextFunction(funcs, ref nextFuncs, first, ~first, sameSize: false) : null;
		}

		static DbiFunction? GetNextFunction(DbiFunction[] funcs, ref Dictionary<int, int>? nextFuncs, int first, int key, bool sameSize) {
			var address = funcs[first].Address;
			uint size = funcs[first].Size;
			// The common case: no other function has this address
			if (first + 1 == funcs.Length || funcs[first + 1].Address != address)
				return funcs[first].Lines is null ? funcs[first] : null;

			nextFuncs ??= [];
			if (!nextFuncs.TryGetValue(key, out int index))
				index = first;
			DbiFunction? result = null;
			while (result is null && index < funcs.Length && funcs[index].Address == address && (!sameSize || funcs[index].Size == size)) {
				if (funcs[index].Lines is null)
					result = funcs[index];
				index++;
			}
			nextFuncs[key] = index;
			return result;
		}

		static void ReadLines(DbiFunction[] funcs, ref Dictionary<int, int>? nextFuncs, Dictionary<uint, DbiDocument> documents, ref DataReader reader, uint end) {
			var address = PdbAddress.ReadAddress(ref reader);
			var flags = reader.ReadUInt16();
			var func = GetFunctionWithoutLines(funcs, ref nextFuncs, address, reader.ReadUInt32());
			if (func is null)
				return;
			func.Lines = [];

			while (reader.Position < end) {
				bool isValidDocument = documents.TryGetValue(reader.ReadUInt32(), out var document);
				var count = reader.ReadUInt32();
				reader.Position += 4;

				const int LINE_ENTRY_SIZE = 8;
				const int COL_ENTRY_SIZE = 4;
				var lineTablePos = reader.Position;
				// The line and column tables must end before 'end', or the positions below could wrap around and
				// a big count would add billions of sequence points
				ulong tablesSize = (ulong)count * (uint)((flags & 1) != 0 ? LINE_ENTRY_SIZE + COL_ENTRY_SIZE : LINE_ENTRY_SIZE);
				if (lineTablePos > end || tablesSize > end - lineTablePos)
					return;
				if (!isValidDocument) {
					reader.Position = lineTablePos + (uint)tablesSize;
					continue;
				}
				var colTablePos = reader.Position + count * LINE_ENTRY_SIZE;

				for (uint i = 0; i < count; i++) {
					reader.Position = lineTablePos + i * LINE_ENTRY_SIZE;

					var line = new SymbolSequencePoint {
						Document = document!
					};
					line.Offset = reader.ReadInt32();
					var lineFlags = reader.ReadUInt32();

					line.Line = (int)(lineFlags & 0x00ffffff);
					line.EndLine = line.Line + (int)((lineFlags >> 24) & 0x7F);
					if ((flags & 1) != 0) {
						reader.Position = colTablePos + i * COL_ENTRY_SIZE;
						line.Column = reader.ReadUInt16();
						line.EndColumn = reader.ReadUInt16();
					}

					func.Lines.Add(line);
				}
			}
		}
	}
}
