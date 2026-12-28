// dnlib: See LICENSE.txt for more info

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb.Symbols;
using dnlib.DotNet.Pdb.WindowsPdb;
using dnlib.IO;

namespace dnlib.DotNet.Pdb.Managed {
	/// <summary>
	/// A managed PDB reader implementation for .NET modules.
	/// </summary>
	sealed class PdbReader : SymbolReader {
		MsfStream?[] streams = null!;
		// All named streams except the document streams, see TryGetNamedStream()
		Dictionary<string, uint> names = null!;
		Dictionary<string, uint> namesIgnoreCase = null!;
		// The names of the document streams ("/src/files/...") by their lower case names, see TryGetDocumentStream()
		Dictionary<string, List<KeyValuePair<string, uint>>> documentStreamNames = null!;
		// The string table's strings that have been read (key = name id, the position of the string)
		Dictionary<uint, string> strings = null!;
		DataReader stringData;
		uint totalStringSize;
		bool stringsAreTooBig;
		List<DbiModule> modules = null!;

		const int STREAM_NAMES = 1;
		const int STREAM_DBI = 3;
		const ushort STREAM_INVALID_INDEX = ushort.MaxValue;

		Dictionary<string, DbiDocument> documents = null!;
		Dictionary<uint, DbiDocument> documentsByNameId = null!;
		Dictionary<uint, DbiDocument> documentStreams = null!;
		Dictionary<int, DbiFunction> functions = null!;
		readonly List<byte[]> sourcelinkData = [];
		byte[]? srcsrvData;
		uint entryPt;

		public override PdbFileKind PdbFileKind => PdbFileKind.WindowsPDB;

		uint Age { get; set; }
		Guid Guid { get; set; }

		internal bool MatchesModule { get; private set; }
		readonly Guid expectedGuid;
		readonly uint expectedAge;

		public PdbReader(Guid expectedGuid, uint expectedAge) {
			this.expectedGuid = expectedGuid;
			this.expectedAge = expectedAge;
		}

		public override void Initialize(ModuleDef module) { }

		/// <summary>
		/// Read the PDB in the specified stream.
		/// </summary>
		/// <param name="reader">PDB file data reader</param>
		public void Read(DataReader reader) {
			try {
				ReadInternal(ref reader);
			}
			catch (Exception ex) {
				if (ex is PdbException)
					throw;
				throw new PdbException(ex);
			}
			finally {
				streams = null!;
				names = null!;
				namesIgnoreCase = null!;
				documentStreamNames = null!;
				strings = null!;
				stringData = default;
				modules = null!;
				documentStreams = null!;
				longNamePrefixes = null;
				documentsByNameId = null!;
			}
		}

		/// <summary>
		/// <c>true</c> if it's an exception that is thrown if the data is invalid
		/// </summary>
		internal static bool IsInvalidDataException(Exception ex) => ex is PdbException or IOException or ArgumentException or IndexOutOfRangeException;

		static uint RoundUpDiv(uint value, uint divisor) => (uint)(((ulong)value + divisor - 1) / divisor);

		void ReadInternal(ref DataReader reader) {
			string sig = reader.ReadString(30, Encoding.ASCII);
			if (sig != "Microsoft C/C++ MSF 7.00\r\n\u001ADS\0")
				throw new PdbException("Invalid signature");
			reader.Position += 2;

			uint pageSize = reader.ReadUInt32();
			/*uint fpm = */
			reader.ReadUInt32();
			uint pageCount = reader.ReadUInt32();
			uint rootSize = reader.ReadUInt32();
			reader.ReadUInt32();
			// Valid page sizes are 512, 1024, 2048, 4096, 8192, 16384 and 32768. A tiny page size
			// would make the page arrays many times bigger than the file.
			if (pageSize < 0x200 || pageSize > 0x8000 || (pageSize & (pageSize - 1)) != 0)
				throw new PdbException("Invalid page size");
			var numOfRootPages = RoundUpDiv(rootSize, pageSize);
			var numOfPtrPages = RoundUpDiv(numOfRootPages * 4, pageSize);
			// The native reader doesn't compare the sizes, so there can be more data after the last page, or pages can be missing.
			// It's only an error if a missing page is used.
			pageCount = Math.Min(pageCount, reader.Length / pageSize);
			if (numOfRootPages > pageCount || rootSize > int.MaxValue)
				throw new PdbException("Invalid root stream size");

			var pages = new DataReader[pageCount];
			uint offset = 0;
			for (uint i = 0; i < pageCount; i++) {
				pages[i] = reader.Slice(offset, pageSize);
				offset += pageSize;
			}

			var rootPages = new DataReader[numOfRootPages];
			int pageIndex = 0;
			for (int i = 0; (uint)i < numOfPtrPages && (uint)pageIndex < numOfRootPages; i++) {
				var ptrPage = pages[reader.ReadUInt32()];
				ptrPage.Position = 0;
				for (; ptrPage.Position < ptrPage.Length && (uint)pageIndex < numOfRootPages; pageIndex++)
					rootPages[pageIndex] = pages[ptrPage.ReadUInt32()];
			}

			ReadRootDirectory(new MsfStream(rootPages, rootSize), pages, pageSize);

			ReadNames();
			MatchesModule = IsMatch();
			if (!MatchesModule)
				return;
			ReadStringTable();
			var tokenMapStream = ReadModules();

			// Case sensitive, like the native reader: A.cs and a.cs are two documents (they have the same stream)
			documents = new(StringComparer.Ordinal);
			documentsByNameId = [];
			documentStreams = [];
			// Writers don't make modules share a stream. A small file could otherwise use many GBs since each module creates all
			// functions in its stream.
			var moduleStreams = new HashSet<ushort>();
			var nativeModules = new List<DbiModule>();
			foreach (var module in modules) {
				// Invalid data in one module doesn't make the PDB invalid, the native reader still reads the other modules
				try {
					if (IsValidStreamIndex(module.StreamId) && moduleStreams.Add(module.StreamId)) {
						module.LoadFunctions(this, ref GetStreamContent(module.StreamId));
						if (module.Functions.Count == 0)
							nativeModules.Add(module);
					}
				}
				catch (Exception ex) when (IsInvalidDataException(ex)) {
				}
			}
			// The native reader also returns the documents of the native modules of a C++/CLI file. They're read last: if a managed
			// module uses the same file, its language and checksum are used.
			foreach (var module in nativeModules) {
				try {
					module.LoadDocuments(this, ref GetStreamContent(module.StreamId));
				}
				catch (Exception ex) when (IsInvalidDataException(ex)) {
				}
			}

			documentsResult = CreateDocumentList();

			if (tokenMapStream is ushort tokenMapStreamIndex && IsValidStreamIndex(tokenMapStreamIndex))
				ApplyRidMap(ref GetStreamContent(tokenMapStreamIndex));

			functions = [];
			List<DbiFunction>? unmappedFunctions = null;
			foreach (var module in modules) {
				foreach (var func in module.Functions) {
					func.reader = this;
					// The first function with a token is the method's function
					if (func.isUnmapped)
						(unmappedFunctions ??= []).Add(func);
					else if (!functions.ContainsKey(func.Token))
						functions.Add(func.Token, func);
				}
			}
			// Another function can be mapped to the token that such a function has kept. That one is the method's function.
			if (unmappedFunctions is not null) {
				foreach (var func in unmappedFunctions) {
					if (!functions.ContainsKey(func.Token))
						functions.Add(func.Token, func);
				}
			}

			// Microsoft's linker (C++/CLI) writes "sourcelink$1", "sourcelink$2", etc: one for each /SOURCELINK option, and an
			// empty one after the last one. The native reader only returns the first one.
			if (TryGetRawFileData("sourcelink") is byte[] data)
				sourcelinkData.Add(data);
			else {
				// The linker doesn't use the same stream twice. A small file could otherwise use many GBs since each name gets its
				// own copy of the data.
				var usedStreams = new HashSet<uint>();
				for (int i = 1; ; i++) {
					var name = "sourcelink$" + i.ToString(CultureInfo.InvariantCulture);
					if (!TryGetNamedStream(name, out uint streamId) || !usedStreams.Add(streamId) || TryGetRawFileData(name) is not { Length: > 0 } linkerData)
						break;
					sourcelinkData.Add(linkerData);
				}
			}
			srcsrvData = TryGetRawFileData("srcsrv");
		}

		// The age of the PDB info stream is incremented every time the PDB is opened for writing (eg. to add a
		// srcsrv stream), but the age of the DBI stream is only changed by the linker or compiler. The module has
		// the DBI age. The DBI age must match unless it's 0 (old PDBs) or there's no DBI stream data.
		// See microsoft-pdb: PDB/dbi/pdb.cpp / PDB1::OpenValidate4()
		bool IsMatch() {
			if (expectedGuid != Guid || expectedAge > Age)
				return false;
			ref var stream = ref GetStreamContent(STREAM_DBI);
			if (stream.Length == 0)
				return true;
			stream.Position = 8;
			uint dbiAge = stream.ReadUInt32();
			return dbiAge == 0 || dbiAge == expectedAge;
		}

		byte[]? TryGetRawFileData(string name) {
			if (!TryGetNamedStream(name, out uint streamId))
				return null;
			if (streamId > ushort.MaxValue || !IsValidStreamIndex((ushort)streamId))
				return null;
			return GetStreamContent(streamId).ToArray();
		}

		// Used for optional streams: an invalid index and a deleted stream (size 0xFFFFFFFF) both mean that there's no stream
		bool IsValidStreamIndex(ushort index) => index != STREAM_INVALID_INDEX && index < streams.Length && streams[index] is not null;

		// Used for required streams and for streams that have been checked by IsValidStreamIndex()
		ref DataReader GetStreamContent(uint index) {
			if (index >= (uint)streams.Length || streams[index] is not MsfStream stream)
				throw new PdbException($"Stream {index} doesn't exist");
			return ref stream.Content;
		}

		void ReadRootDirectory(MsfStream stream, DataReader[] pages, uint pageSize) {
			uint streamNum = stream.Content.ReadUInt32();
			if (streamNum > stream.Content.BytesLeft / 4)
				throw new PdbException("Invalid number of streams");
			var streamSizes = new uint[streamNum];
			for (int i = 0; i < streamSizes.Length; i++)
				streamSizes[i] = stream.Content.ReadUInt32();

			// Writers don't make streams share pages so limit their total size to the size of the
			// file. A small file could otherwise use many GBs since all streams could use the same pages.
			ulong fileSize = (ulong)pages.Length * pageSize;
			ulong totalStreamSize = 0;
			streams = new MsfStream[streamNum];
			for (int i = 0; i < streamSizes.Length; i++) {
				if (streamSizes[i] == 0xffffffff) {
					streams[i] = null;
					continue;
				}
				totalStreamSize += streamSizes[i];
				if (totalStreamSize > fileSize)
					throw new PdbException("Stream sizes are bigger than the file");
				var pageCount = RoundUpDiv(streamSizes[i], pageSize);
				var streamPages = new DataReader[pageCount];
				bool isValid = streamSizes[i] <= int.MaxValue;
				for (int j = 0; j < streamPages.Length; j++) {
					uint pageIndex = stream.Content.ReadUInt32();
					if (pageIndex < (uint)pages.Length)
						streamPages[j] = pages[pageIndex];
					else
						isValid = false;
				}
				// A stream with an invalid page or with more than 2 GB can't be read, that's only an error if it's a required stream
				streams[i] = isValid ? new MsfStream(streamPages, streamSizes[i]) : null;
			}
		}

		void ReadNames() {
			ref var stream = ref GetStreamContent(STREAM_NAMES);
			stream.Position = 8;
			Age = stream.ReadUInt32();
			Guid = stream.ReadGuid();

			uint nameSize = stream.ReadUInt32();
			var nameData = stream.Slice(stream.Position, nameSize);
			stream.Position += nameSize;

			/*uint entryCount = */
			stream.ReadUInt32();
			uint entryCapacity = stream.ReadUInt32();
			int entryOkWords = stream.ReadInt32();
			if (unchecked((uint)entryOkWords) > stream.BytesLeft / 4)
				throw new PdbException("Invalid bit vector size");
			var entryOk = new BitArray(stream.ReadBytes(entryOkWords * 4));
			// The bits of the deleted entries (set if a named stream has been removed). Only the present
			// entries are stored.
			uint deletedWords = stream.ReadUInt32();
			if (deletedWords > stream.BytesLeft / 4)
				throw new PdbException("Invalid bit vector size");
			stream.Position += deletedWords * 4;

			// Many entries can use the same long name, so names isn't updated per entry: hashing the
			// name every time would take quadratic time. Every name is read and hashed once. The last
			// entry with a name wins, so the names are added in the order of their last entries.
			var namesByPos = new Dictionary<uint, int>();
			var nameEntries = new List<NameEntry>();
			uint totalSize = 0;
			entryCapacity = Math.Min(entryCapacity, (uint)entryOk.Count);
			for (int i = 0; (uint)i < entryCapacity; i++) {
				if (!entryOk[i])
					continue;

				var pos = stream.ReadUInt32();
				var streamId = stream.ReadUInt32();
				if (namesByPos.TryGetValue(pos, out int index)) {
					var entry = nameEntries[index];
					entry.StreamId = streamId;
					entry.LastIndex = i;
					nameEntries[index] = entry;
				}
				else {
					namesByPos.Add(pos, nameEntries.Count);
					nameEntries.Add(new NameEntry(ReadCString(ref nameData, pos, ref totalSize), streamId, i));
				}
			}
			nameEntries.Sort((a, b) => a.LastIndex.CompareTo(b.LastIndex));
			names = new(StringComparer.Ordinal);
			namesIgnoreCase = new(StringComparer.OrdinalIgnoreCase);
			documentStreamNames = new(StringComparer.Ordinal);
			foreach (var entry in nameEntries) {
				if (!entry.Name.StartsWith(DocumentStreamNamePrefix, StringComparison.Ordinal)) {
					names[entry.Name] = entry.StreamId;
					namesIgnoreCase[entry.Name] = entry.StreamId;
					continue;
				}
				var lowerCaseName = entry.Name.ToLowerInvariant();
				if (!documentStreamNames.TryGetValue(lowerCaseName, out var list))
					documentStreamNames.Add(lowerCaseName, list = new(1));
				// The last one is used if a name is there twice
				int index = list.FindIndex(a => a.Key == entry.Name);
				if (index >= 0)
					list.RemoveAt(index);
				// The native writer only makes a few names with the same lower case name (eg. 3 for sigma: U+03C3, U+03C2
				// and U+03F2). The rest is ignored: every list is searched for every name and for every document, which
				// is quadratic time if thousands of names only differ in case.
				else if (list.Count >= MaxDocumentStreamNamesWithSameLowerCaseName)
					continue;
				list.Add(new(entry.Name, entry.StreamId));
			}
		}

		// The names are case sensitive in the native reader. If there's no such name, a name that only differs in case is used.
		bool TryGetNamedStream(string name, out uint streamId) =>
			names.TryGetValue(name, out streamId) || namesIgnoreCase.TryGetValue(name, out streamId);

		const string DocumentStreamNamePrefix = "/src/files/";
		const int MaxDocumentStreamNamesWithSameLowerCaseName = 16;

		// Gets the stream of a document. The native writer names it with the lower case name of the document, but it
		// doesn't change every char that .NET changes (eg. not U+212A KELVIN SIGN, which is k for .NET, and not U+01C5).
		// And names that are the same if the case is ignored can be different lower case names with a stream each
		// (eg. U+03C3 and U+03C2, both are U+03A3 in upper case). So every char of the stream's name must be the
		// document's char or its lower case char, and if there are several such streams, it's the one with the most
		// chars that weren't changed (eg. the kelvin sign's stream and not k's). If there's no such stream, it's a
		// stream whose lower case name is the document's lower case name.
		// name: the name of the document with '\\' instead of '/'
		bool TryGetDocumentStream(string name, out uint streamId) {
			streamId = 0;
			var streamName = DocumentStreamNamePrefix + name;
			var lowerCaseName = streamName.ToLowerInvariant();
			if (lowerCaseName.Length != streamName.Length || !documentStreamNames.TryGetValue(lowerCaseName, out var list))
				return false;
			int bestCount = -1;
			foreach (var kv in list) {
				var candidate = kv.Key;
				if (candidate.Length != streamName.Length)
					continue;
				int count = 0;
				// The prefix is always lower case in the PDB
				int i = DocumentStreamNamePrefix.Length;
				for (; i < candidate.Length; i++) {
					char c = candidate[i];
					if (c == streamName[i])
						count++;
					else if (c != lowerCaseName[i])
						break;
				}
				if (i == candidate.Length && count > bestCount) {
					bestCount = count;
					streamId = kv.Value;
				}
			}
			if (bestCount >= 0)
				return true;
			// Not the native writer's name (it has an upper case char that the document's name doesn't have): the
			// names are the same if the case is ignored
			streamId = list[list.Count - 1].Value;
			return true;
		}

		struct NameEntry {
			public readonly string Name;
			public uint StreamId;
			public int LastIndex;
			public NameEntry(string name, uint streamId, int lastIndex) {
				Name = name;
				StreamId = streamId;
				LastIndex = lastIndex;
			}
		}

		void ReadStringTable() {
			strings = [];
			totalStringSize = 0;
			stringsAreTooBig = false;
			// Without the strings, there are no file names and no sequence points, but the scopes can still be read
			if (!TryGetNamedStream("/names", out uint streamId) || streamId > ushort.MaxValue || !IsValidStreamIndex((ushort)streamId)) {
				stringData = default;
				return;
			}

			ref var stream = ref GetStreamContent(streamId);
			const uint HeaderSize = 12;
			if (stream.Length < HeaderSize) {
				stringData = default;
				return;
			}
			stream.Position = 8;

			// If the table is cut off, the strings that are there can still be read, but not a last string without an end
			uint strSize = Math.Min(stream.ReadUInt32(), stream.BytesLeft);
			// Every name id could be in a last string that has no end, and all of them would search for it
			uint strPos = stream.Position;
			for (; strSize != 0; strSize--) {
				stream.Position = strPos + strSize - 1;
				if (stream.ReadByte() == 0)
					break;
			}
			stringData = stream.Slice(strPos, strSize);
		}

		// A name id is the position of the string in the string table. The hash table that follows the strings
		// is only needed to find the id of a string, so it's not read and the strings are read when they're used.
		// See microsoft-pdb: PDB/include/nmt.h / NMT::isValidNi(), NMT::szForNi()
		// Id 0 (niNil) is no string, and the native reader has no string for it either (NMT::szForNiInternal()).
		// Writers don't make strings share bytes so the total size of all strings that are read is limited to
		// the size of the table, see ReadCString(). Once they're bigger, no other string is read.
		bool TryGetString(uint nameId, [NotNullWhen(true)] out string? value) {
			if (strings.TryGetValue(nameId, out value))
				return true;
			if (nameId == 0 || nameId >= stringData.Length || stringsAreTooBig)
				return false;
			stringData.Position = nameId;
			var s = ReadCString(ref stringData);
			uint size = stringData.Position - nameId;
			if (size > stringData.Length - totalStringSize) {
				stringsAreTooBig = true;
				return false;
			}
			totalStringSize += size;
			strings.Add(nameId, value = s);
			return true;
		}

		// Reads a string from a string table. Writers don't make strings share bytes so the total size of
		// all strings read from a table is limited to the size of the table. A small file could otherwise
		// use many GBs since every string could be a suffix of the same big string.
		static string ReadCString(ref DataReader table, uint pos, ref uint totalSize) {
			table.Position = pos;
			var s = ReadCString(ref table);
			totalSize += table.Position - pos;
			if (totalSize > table.Length)
				throw new PdbException("Strings are bigger than the string table");
			return s;
		}

		static uint ReadSizeField(ref DataReader reader) {
			int size = reader.ReadInt32();
			return size <= 0 ? 0 : (uint)size;
		}

		ushort? ReadModules() {
			ref var stream = ref GetStreamContent(STREAM_DBI);
			modules = [];
			if (stream.Length == 0)
				return null;
			stream.Position = 20;
			ushort symrecStream = stream.ReadUInt16();
			stream.Position += 2;
			uint gpmodiSize = ReadSizeField(ref stream); // gpmodiSize
			ulong otherSize = 0;
			otherSize += ReadSizeField(ref stream); // secconSize
			otherSize += ReadSizeField(ref stream); // secmapSize
			otherSize += ReadSizeField(ref stream); // filinfSize
			otherSize += ReadSizeField(ref stream); // tsmapSize
			stream.ReadUInt32(); // mfcIndex
			uint dbghdrSize = ReadSizeField(ref stream);
			otherSize += ReadSizeField(ref stream); // ecinfoSize
			stream.Position += 8;

			var moduleStream = stream.Slice(stream.Position, gpmodiSize);
			while (moduleStream.Position < moduleStream.Length) {
				var module = new DbiModule();
				module.Read(ref moduleStream);
				modules.Add(module);
			}

			if (IsValidStreamIndex(symrecStream)) {
				try {
					ReadGlobalSymbols(ref GetStreamContent(symrecStream));
				}
				catch (Exception ex) when (IsInvalidDataException(ex)) {
					// Only the entry point is needed: if it's before the invalid data, it has been read
				}
			}

			// The debug header is an array of stream indexes and older PDBs have fewer of them
			const uint tokenMapStreamIndexOffset = 6 * 2;
			if (dbghdrSize >= tokenMapStreamIndexOffset + 2) {
				ulong position = stream.Position + (ulong)gpmodiSize + otherSize + tokenMapStreamIndexOffset;
				if (position > stream.Length)
					throw new PdbException("Invalid DBI stream");
				stream.Position = (uint)position;
				return stream.ReadUInt16();
			}
			return null;
		}

		// The native reader returns every document that was defined, also those that no sequence point uses (eg. a
		// file with only enums or interfaces). They're in the source header stream and it returns them in the order
		// of their names in the string table (the order in which they were defined). The documents of the
		// sequence points are already in 'documents'. Those that aren't in the header (it's optional) are last.
		SymbolDocument[] CreateDocumentList() {
			var list = new List<SymbolDocument>(documents.Count);
			var added = new HashSet<DbiDocument>();
			uint prevNameId = 0;
			foreach (uint nameId in ReadSourceHeaderFileNameIds()) {
				// The ids are sorted. Skip duplicates, the name can be long and would be hashed again.
				if (nameId == prevNameId)
					continue;
				prevNameId = nameId;
				// Id 0 is no file. An id that isn't in the string table is ignored, and so is a string that
				// would make the strings bigger than the table: the header can't make the PDB invalid.
				if (!TryGetString(nameId, out var name))
					continue;
				var doc = GetDocument(name, ignoreIfStreamIsShared: true);
				if (doc is not null && added.Add(doc))
					list.Add(doc);
			}
			foreach (var kv in documents) {
				if (added.Add(kv.Value))
					list.Add(kv.Value);
			}
			return [.. list];
		}

		// Reads the name ids (SrcHeaderOut.niFile) of all files in the "/src/headerblock" stream: a SrcHeaderBlock
		// (64 bytes) and a map (count, capacity, 'present' bits, 'deleted' bits, then a key and a SrcHeaderOut for
		// every present entry). Nothing is returned if there's no such stream, and an invalid stream is read up to
		// the invalid data: the documents of the sequence points can still be used.
		// See microsoft-pdb: langapi/include/pdb.h / SrcHeaderBlock, SrcHeaderOut
		List<uint> ReadSourceHeaderFileNameIds() {
			var list = new List<uint>();
			if (!TryGetNamedStream("/src/headerblock", out uint streamId) || streamId > ushort.MaxValue || !IsValidStreamIndex((ushort)streamId))
				return list;
			var reader = GetStreamContent(streamId);
			const uint SrcHeaderBlockSize = 64;
			// Up to and including SrcHeaderOut.niVirt
			const uint MinSrcHeaderOutSize = 28;
			if (reader.Length < SrcHeaderBlockSize + 12)
				return list;
			reader.Position = SrcHeaderBlockSize;
			reader.ReadUInt32(); // count
			uint capacity = reader.ReadUInt32();
			uint presentWords = reader.ReadUInt32();
			if (presentWords > reader.BytesLeft / 4)
				return list;
			var present = new BitArray(reader.ReadBytes((int)presentWords * 4));
			if (!reader.CanRead(4U))
				return list;
			uint deletedWords = reader.ReadUInt32();
			if (deletedWords > reader.BytesLeft / 4)
				return list;
			reader.Position += deletedWords * 4;
			capacity = Math.Min(capacity, (uint)present.Count);
			for (int i = 0; (uint)i < capacity; i++) {
				if (!present[i])
					continue;
				if (!reader.CanRead(4 + MinSrcHeaderOutSize))
					break;
				reader.Position += 4; // key (niVirt)
				uint pos = reader.Position;
				uint size = reader.ReadUInt32();
				if (size < MinSrcHeaderOutSize || size > reader.Length - pos)
					break;
				reader.Position = pos + 16;
				list.Add(reader.ReadUInt32());
				reader.Position = pos + size;
			}
			list.Sort();
			return list;
		}

		// Many line blocks can use the same long name, so documents are also found by name id. Looking
		// up the name every time would hash it every time.
		internal DbiDocument? TryGetDocument(uint nameId) {
			if (!documentsByNameId.TryGetValue(nameId, out var doc)) {
				if (!TryGetString(nameId, out var name))
					return null;
				doc = GetDocument(name, ignoreIfStreamIsShared: false)!;
				documentsByNameId.Add(nameId, doc);
			}
			return doc;
		}

		DbiDocument? GetDocument(string name, bool ignoreIfStreamIsShared) {
			if (!documents.TryGetValue(name, out var doc)) {
				doc = new DbiDocument(name);

				// The writer lowercases the stream name and replaces '/' with '\\'.
				// A deleted stream or an invalid index means that there's no stream, like the other optional streams.
				if ((TryGetDocumentStream(name, out uint streamId) ||
					(name.IndexOf('/') >= 0 && TryGetDocumentStream(name.Replace('/', '\\'), out streamId)) ||
					TryGetStreamOfLongName(name, out streamId)) &&
					streamId <= ushort.MaxValue && IsValidStreamIndex((ushort)streamId)) {
					// Every stream is read by only one document. A small file could otherwise use many GBs since
					// every document makes its own copy of the embedded source code and all of them could use the
					// same big stream.
					if (documentStreams.TryGetValue(streamId, out var streamDocument)) {
						// The writer names the stream with the lower case name: the documents whose names only differ
						// in case (or in '/' and '\\') have the same stream. They're different documents with the
						// same language, checksum and source code, like the native reader's.
						if (IsSameStreamName(streamDocument.URL, name))
							doc.CopyInfoFrom(streamDocument);
						else if (ignoreIfStreamIsShared)
							return null;
						// else it has no language, checksum and source code
					}
					else {
						documentStreams.Add(streamId, doc);
						try {
							doc.Read(ref GetStreamContent(streamId));
						}
						catch (Exception ex) when (IsInvalidDataException(ex)) {
							// The name is known, and what was read before the invalid data
						}
					}
				}
				documents.Add(name, doc);
			}
			return doc;
		}

		// true if the writer gives the documents with these names the same stream: the names only differ in case, or
		// in '/' and '\\'
		static bool IsSameStreamName(string a, string b) {
			if (a.Length != b.Length)
				return false;
			if (StringComparer.OrdinalIgnoreCase.Equals(a, b))
				return true;
			a = a.Replace('/', '\\');
			b = b.Replace('/', '\\');
			if (StringComparer.OrdinalIgnoreCase.Equals(a, b))
				return true;
			// The streams are found with the lower case names, see TryGetDocumentStream(). On .NET Framework, they can be
			// equal when the names aren't if the case is ignored (it doesn't ignore the case of chars that are surrogate
			// pairs, eg. U+10400 and U+10428).
			string lowerCaseA = a.ToLowerInvariant(), lowerCaseB = b.ToLowerInvariant();
			return StringComparer.Ordinal.Equals(lowerCaseA, lowerCaseB);
		}

		// The native writer only uses the first 268 chars (UTF-16 code units) of a document's name for the name of
		// its stream, so the documents whose names start with the same 268 chars have the same stream and it has
		// the info of one of them. The stream is used if no other name in the string table starts with these
		// chars: a wrong checksum is worse than no checksum, a debugger doesn't use a source file that doesn't
		// match it. (The native reader has no language and checksum for a name with 260 or more chars.)
		// The string table also has a lower case copy of every document name, so names that only differ in case
		// are one name, like for the stream names.
		const int MaxDocumentStreamNameLength = 268;
		Dictionary<string, string?>? longNamePrefixes;

		bool TryGetStreamOfLongName(string name, out uint streamId) {
			streamId = 0;
			// A surrogate pair that was cut in two isn't a valid string
			if (name.Length <= MaxDocumentStreamNameLength || char.IsHighSurrogate(name[MaxDocumentStreamNameLength - 1]))
				return false;
			longNamePrefixes ??= ReadLongNamePrefixes();
			name = name.Replace('/', '\\');
			var prefix = name.Substring(0, MaxDocumentStreamNameLength);
			if (!longNamePrefixes.TryGetValue(prefix, out var onlyName) || !StringComparer.OrdinalIgnoreCase.Equals(onlyName, name))
				return false;
			return TryGetDocumentStream(prefix, out streamId);
		}

		// The first 268 chars of every longer string in the string table, and the only name that starts with them
		// or null if there are several
		Dictionary<string, string?> ReadLongNamePrefixes() {
			var prefixes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
			var reader = stringData;
			reader.Position = 0;
			while (reader.Position < reader.Length) {
				uint start = reader.Position;
				while (reader.Position < reader.Length && reader.ReadByte() != 0) {
				}
				// A char is at least one byte
				if (reader.Position - start <= MaxDocumentStreamNameLength)
					continue;
				uint end = reader.Position;
				reader.Position = start;
				var s = ReadCString(ref reader);
				reader.Position = end;
				if (s.Length <= MaxDocumentStreamNameLength)
					continue;
				s = s.Replace('/', '\\');
				var prefix = s.Substring(0, MaxDocumentStreamNameLength);
				if (!prefixes.TryGetValue(prefix, out var other))
					prefixes[prefix] = s;
				else if (!StringComparer.OrdinalIgnoreCase.Equals(other, s))
					prefixes[prefix] = null;
			}
			return prefixes;
		}

		void ReadGlobalSymbols(ref DataReader reader) {
			reader.Position = 0;
			while (reader.Position < reader.Length) {
				var size = reader.ReadUInt16();
				var begin = reader.Position;
				var end = begin + size;

				if ((SymbolType)reader.ReadUInt16() == SymbolType.S_PUB32) {
					reader.Position += 4;
					var offset = reader.ReadUInt32();
					reader.Position += 2;
					var name = ReadCString(ref reader, end);

					// If the entry point was set more than once (JScript's compiler does it), the native writer appends a record and
					// only the last one is in the hash table of the public symbols
					if (name == "COM+_Entry_Point")
						entryPt = offset;
				}

				reader.Position = end;
			}
		}

		void ApplyRidMap(ref DataReader reader) {
			reader.Position = 0;
			var map = new uint[reader.Length / 4];
			for (int i = 0; i < map.Length; i++)
				map[i] = reader.ReadUInt32();
			ridMap = map;

			foreach (var module in modules) {
				foreach (var func in module.Functions) {
					uint token = unchecked((uint)func.Token);
					func.isUnmapped = !IsMapped(token);
					func.token = unchecked((int)MapToken(token));
				}
			}
			// The entry point is written after the tokens are known, it isn't mapped
		}
		// The compiler assigned other method tokens when it wrote the debug info, index = old rid
		uint[]? ridMap;

		/// <summary>
		/// Gets the real token of a method. All method tokens in the PDB must be mapped, also the tokens in the async method
		/// info and in the custom debug info. A token whose row isn't in the map isn't changed, and neither is a token that's
		/// mapped to row 0, which is no method.
		/// </summary>
		internal uint MapToken(uint token) {
			return IsMapped(token) ? (token & 0xff000000) | ridMap[token & 0x00ffffff] : token;
		}

		[MemberNotNullWhen(true, nameof(ridMap))]
		bool IsMapped(uint token) {
			uint rid = token & 0x00ffffff;
			return ridMap is not null && rid < (uint)ridMap.Length && ridMap[rid] != 0;
		}

		internal static string ReadCString(ref DataReader reader) => reader.TryReadZeroTerminatedUtf8StringKeepUnpairedSurrogates() ?? string.Empty;

		// Reads a name that must end before 'end', the end of its symbol record, so it can't come from later records
		internal static string ReadCString(ref DataReader reader, uint end) {
			var pos = reader.Position;
			if (end > reader.Length)
				end = reader.Length;
			if (pos >= end)
				return string.Empty;
			var nameReader = reader.Slice(pos, end - pos);
			var name = nameReader.TryReadZeroTerminatedUtf8StringKeepUnpairedSurrogates();
			if (name is null) {
				reader.Position = end;
				return string.Empty;
			}
			reader.Position = pos + nameReader.Position;
			return name;
		}

		public override SymbolMethod? GetMethod(MethodDef method, int version) {
			if (version != 1)
				return null;
			if (functions.TryGetValue(PdbUtils.GetOriginalToken(method).ToInt32(), out var symMethod))
				return symMethod;
			return null;
		}

		public override IList<SymbolDocument> Documents => documentsResult;
		SymbolDocument[] documentsResult = Array2.Empty<SymbolDocument>();

		public override int UserEntryPoint => unchecked((int)entryPt);

		internal static bool TryGetCustomDebugInfos(DbiFunction symMethod, MethodDef method, CilBody? body, bool canReadOtherBodies, IList<PdbCustomDebugInfo> result) {
			const string CDI_NAME = "MD2";
			var asyncMethod = PseudoCustomDebugInfoFactory.TryCreateAsyncMethod(PdbUtils.GetOriginalModule(method), method, body, symMethod.AsyncKickoffMethod, symMethod.AsyncStepInfos, symMethod.AsyncCatchHandlerILOffset, canReadOtherBodies, out bool needsOtherBody);
			if (needsOtherBody)
				return false;
			if (asyncMethod is not null)
				result.Add(asyncMethod);

			var cdiData = symMethod.Root.GetSymAttribute(CDI_NAME);
			if (cdiData is null)
				return true;
			PdbCustomDebugInfoReader.Read(method, body, result, cdiData, symMethod.reader);
			return true;
		}

		public override void GetCustomDebugInfos(int token, GenericParamContext gpContext, IList<PdbCustomDebugInfo> result) {
			if (token == 0x00000001)
				GetCustomDebugInfos_ModuleDef(result);
		}

		void GetCustomDebugInfos_ModuleDef(IList<PdbCustomDebugInfo> result) {
			foreach (var data in sourcelinkData)
				result.Add(new PdbSourceLinkCustomDebugInfo(data));
			if (srcsrvData is not null)
				result.Add(new PdbSourceServerCustomDebugInfo(srcsrvData));
		}
	}
}
