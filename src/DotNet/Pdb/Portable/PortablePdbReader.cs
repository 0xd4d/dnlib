// dnlib: See LICENSE.txt for more info

// https://github.com/dotnet/runtime/blob/main/docs/design/specs/PortablePdb-Metadata.md

using System;
using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb.Symbols;
using dnlib.IO;

namespace dnlib.DotNet.Pdb.Portable {
	sealed class PortablePdbReader : SymbolReader {
		readonly PdbFileKind pdbFileKind;
		ModuleDef module = null!;
		readonly Metadata pdbMetadata;
		SymbolDocument[] documents = null!;

		public override PdbFileKind PdbFileKind => pdbFileKind;
		public override int UserEntryPoint => pdbMetadata.PdbStream!.EntryPoint.ToInt32();
		public override IList<SymbolDocument> Documents => documents;

		public PortablePdbReader(DataReaderFactory pdbStream, PdbFileKind pdbFileKind) {
			this.pdbFileKind = pdbFileKind;
			pdbMetadata = MetadataFactory.CreateStandalonePortablePDB(pdbStream, true);
		}

		/// <summary>
		/// <c>true</c> if it has a #Pdb stream
		/// </summary>
		internal bool HasPdbStream => pdbMetadata.PdbStream is not null;

		/// <summary>
		/// Offset of the 20-byte PDB ID in the PDB file. Only valid if <see cref="HasPdbStream"/> is <c>true</c>.
		/// </summary>
		internal uint PdbIdOffset => (uint)pdbMetadata.PdbStream!.StartOffset;

		internal bool MatchesModule(Guid pdbGuid, uint timestamp, uint age) {
			if (pdbMetadata.PdbStream is PdbStream pdbStream) {
				var pdbGuidArray = pdbStream.Id;
				Array.Resize(ref pdbGuidArray, 16);
				if (new Guid(pdbGuidArray) != pdbGuid)
					return false;
				if (Utils.ReadUInt32LittleEndian(pdbStream.Id, 16) != timestamp)
					return false;
				if (age != 1)
					return false;

				return true;
			}
			return false;
		}

		public override void Initialize(ModuleDef module) {
			this.module = module;
			CheckCustomDebugInfoSize();
			CheckImportScopeSize();
			documents = ReadDocuments();
		}

		// Each row parses its own copy of its blob, and many rows can use the same blob, so memory
		// could grow with rows * blob size. Blobs that don't overlap can't add up to more than the
		// heap. Compilers share identical blobs, such as several embedded copies of one file, so a
		// fixed amount is allowed too, to keep those files loading.
		const long MinBlobSizeLimit = 16 * 1024 * 1024;

		long GetBlobSizeLimit() => Math.Max((long)pdbMetadata.BlobStream.StreamLength * 2, MinBlobSizeLimit);

		void CheckCustomDebugInfoSize() {
			var tablesStream = pdbMetadata.TablesStream;
			var blobStream = pdbMetadata.BlobStream;
			long maxSize = GetBlobSizeLimit();
			long size = 0;
			uint rows = tablesStream.CustomDebugInformationTable.Rows;
			for (uint rid = 1; rid <= rows; rid++) {
				if (!tablesStream.TryReadCustomDebugInformationRow(rid, out var row))
					continue;
				if (!blobStream.TryCreateReader(row.Value, out var reader))
					continue;
				size += reader.Length;
				if (size > maxSize)
					throw new IOException("Custom debug info rows share too much blob data");
			}
		}

		// The same problem as above: each ImportScope row parses its own copy of its imports blob, and
		// each import decodes its own copy of its strings, so rows can share an imports blob and
		// imports can share a string blob. Rows are counted even if no method uses them, so the result
		// doesn't depend on which method bodies are read.
		void CheckImportScopeSize() {
			var tablesStream = pdbMetadata.TablesStream;
			var importScopeBlobReader = new ImportScopeBlobReader(module, pdbMetadata.BlobStream);
			long maxSize = GetBlobSizeLimit();
			long size = 0;
			uint rows = tablesStream.ImportScopeTable.Rows;
			for (uint rid = 1; rid <= rows; rid++) {
				if (!tablesStream.TryReadImportScopeRow(rid, out var row))
					continue;
				size += importScopeBlobReader.GetSize(row.Imports);
				if (size > maxSize)
					throw new IOException("Import scope rows share too much blob data");
			}
		}

		static Guid GetLanguageVendor(Guid language) {
			if (language == PdbDocumentConstants.LanguageCSharp || language == PdbDocumentConstants.LanguageVisualBasic || language == PdbDocumentConstants.LanguageFSharp)
				return PdbDocumentConstants.LanguageVendorMicrosoft;
			return Guid.Empty;
		}

		SymbolDocument[] ReadDocuments() {
			Debug2.Assert(module is not null);
			var docTbl = pdbMetadata.TablesStream.DocumentTable;
			var docs = new SymbolDocument[docTbl.Rows];
			var nameReader = new DocumentNameReader(pdbMetadata.BlobStream);
			var urls = new Dictionary<uint, string>();
			long maxUrlsSize = GetBlobSizeLimit();
			long urlsSize = 0;
			var custInfos = ListCache<PdbCustomDebugInfo>.AllocList();
			var gpContext = new GenericParamContext();
			for (int i = 0; i < docs.Length; i++) {
				uint rid = (uint)i + 1;
				bool b = pdbMetadata.TablesStream.TryReadDocumentRow(rid, out var row);
				Debug2.AssertInput(b);
				// A name is built from parts that can each be shared, so a few bytes can make a name of up to 64K
				// chars. Rows that use the same name blob share the string, and the total size of all other
				// names has the same limit as the custom debug info and import blobs.
				if (!urls.TryGetValue(row.Name, out var url)) {
					url = nameReader.ReadDocumentName(row.Name);
					urlsSize += url.Length;
					if (urlsSize > maxUrlsSize)
						throw new IOException("Document rows share too much blob data");
					urls.Add(row.Name, url);
				}
				var language = pdbMetadata.GuidStream.Read(row.Language) ?? Guid.Empty;
				var languageVendor = GetLanguageVendor(language);
				var documentType = PdbDocumentConstants.DocumentTypeText;
				var checkSumAlgorithmId = pdbMetadata.GuidStream.Read(row.HashAlgorithm) ?? Guid.Empty;
				var checkSum = pdbMetadata.BlobStream.ReadNoNull(row.Hash);

				var mdToken = new MDToken(Table.Document, rid);
				var token = mdToken.ToInt32();
				custInfos.Clear();
				GetCustomDebugInfos(token, gpContext, custInfos);
				var custInfosArray = custInfos.Count == 0 ? Array2.Empty<PdbCustomDebugInfo>() : [.. custInfos];

				docs[i] = new SymbolDocumentImpl(url, language, languageVendor, documentType, checkSumAlgorithmId, checkSum, custInfosArray, mdToken);
			}
			ListCache<PdbCustomDebugInfo>.Free(ref custInfos);
			return docs;
		}

		bool TryGetSymbolDocument(uint rid, [NotNullWhen(true)] out SymbolDocument? document) {
			if (rid == 0 || rid > (uint)documents.Length) {
				Debug2.FailInput($"Couldn't find document with rid 0x{rid:X6}");
				document = null;
				return false;
			}
			document = documents[(int)rid - 1];
			return true;
		}

		public override SymbolMethod? GetMethod(MethodDef method, int version) {
			if (version != 1)
				return null;
			var mdTable = pdbMetadata.TablesStream.MethodDebugInformationTable;
			var methodToken = PdbUtils.GetOriginalToken(method);
			uint methodRid = methodToken.Rid;
			// The table is either empty or has one row per method. It can be empty if no method has sequence
			// points, but the methods can still have scopes and custom debug infos.
			if (methodRid == 0 || (!mdTable.IsEmpty && !mdTable.IsValidRID(methodRid)))
				return null;

			var sequencePoints = ReadSequencePoints(methodRid) ?? Array2.Empty<SymbolSequencePoint>();
			var gpContext = GenericParamContext.Create(method);
			var rootScope = ReadScope(methodRid, gpContext);

			var kickoffMethod = GetKickoffMethod(methodRid);
			var symbolMethod = new SymbolMethodImpl(this, methodToken.ToInt32(), rootScope, sequencePoints, kickoffMethod);
			rootScope.method = symbolMethod;
			return symbolMethod;
		}

		int GetKickoffMethod(uint methodRid) {
			uint rid = pdbMetadata.GetStateMachineMethodRid(methodRid);
			if (rid == 0)
				return 0;
			if (!pdbMetadata.TablesStream.TryReadStateMachineMethodRow(rid, out var row))
				return 0;
			// Not a rid (System.Reflection.Metadata throws a BadImageFormatException): no kickoff method
			if (row.KickoffMethod > MDToken.RID_MAX)
				return 0;
			return new MDToken(Table.Method, row.KickoffMethod).ToInt32();
		}

		SymbolSequencePoint[]? ReadSequencePoints(uint methodRid) {
			if (!pdbMetadata.TablesStream.MethodDebugInformationTable.IsValidRID(methodRid))
				return null;
			if (!pdbMetadata.TablesStream.TryReadMethodDebugInformationRow(methodRid, out var row))
				return null;
			if (row.SequencePoints == 0)
				return null;
			uint documentRid = row.Document;

			if (!pdbMetadata.BlobStream.TryCreateReader(row.SequencePoints, out var seqPointsReader))
				return null;
			try {
				return ReadSequencePoints(ref seqPointsReader, documentRid);
			}
			catch (IOException) {
				// A corrupt blob loses this method's sequence points, like the invalid data checks below
				return null;
			}
		}

		SymbolSequencePoint[]? ReadSequencePoints(ref DataReader seqPointsReader, uint documentRid) {
			var seqPointsBuilder = ListCache<SymbolSequencePoint>.AllocList();
			_ = seqPointsReader.ReadCompressedUInt32(); // LocalSignature
			if (documentRid == 0)
				documentRid = seqPointsReader.ReadCompressedUInt32();

			TryGetSymbolDocument(documentRid, out var document);

			uint ilOffset = uint.MaxValue;
			int line = -1, column = 0;
			bool canReadDocumentRecord = false;
			while (seqPointsReader.Position < seqPointsReader.Length) {
				uint data = seqPointsReader.ReadCompressedUInt32();
				if (data == 0 && canReadDocumentRecord) {
					// document-record

					documentRid = seqPointsReader.ReadCompressedUInt32();
					TryGetSymbolDocument(documentRid, out document);
				}
				else {
					// SequencePointRecord

					Debug2.AssertInput(document is not null);
					if (document is null)
						return null;

					var symSeqPoint = new SymbolSequencePoint {
						Document = document,
					};

					if (ilOffset == uint.MaxValue)
						ilOffset = data;
					else {
						Debug2.AssertInput(data != 0);
						if (data == 0)
							return null;
						// An offset that doesn't fit in an int is invalid. System.Reflection.Metadata throws.
						if (data > int.MaxValue - ilOffset)
							return null;
						ilOffset += data;
					}
					symSeqPoint.Offset = (int)ilOffset;

					uint dlines = seqPointsReader.ReadCompressedUInt32();
					int dcolumns = dlines == 0 ? (int)seqPointsReader.ReadCompressedUInt32() : seqPointsReader.ReadCompressedInt32();

					if (dlines == 0 && dcolumns == 0) {
						// hidden-sequence-point-record

						symSeqPoint.Line = SequencePointConstants.HIDDEN_LINE;
						symSeqPoint.EndLine = SequencePointConstants.HIDDEN_LINE;
						symSeqPoint.Column = SequencePointConstants.HIDDEN_COLUMN;
						symSeqPoint.EndColumn = SequencePointConstants.HIDDEN_COLUMN;
					}
					else {
						// sequence-point-record

						if (line < 0) {
							line = (int)seqPointsReader.ReadCompressedUInt32();
							column = (int)seqPointsReader.ReadCompressedUInt32();
						}
						else {
							line += seqPointsReader.ReadCompressedInt32();
							column += seqPointsReader.ReadCompressedInt32();
						}

						// The deltas are 29-bit values, so nothing can overflow
						int endLine = line + (int)dlines;
						int endColumn = column + dcolumns;
						if (!IsValidLine(line) || !IsValidLine(endLine) || !IsValidColumn(column) || !IsValidColumn(endColumn))
							return null;

						symSeqPoint.Line = line;
						symSeqPoint.EndLine = endLine;
						symSeqPoint.Column = column;
						symSeqPoint.EndColumn = endColumn;
					}

					seqPointsBuilder.Add(symSeqPoint);
				}

				canReadDocumentRecord = true;
			}
			Debug2.AssertInput(seqPointsReader.Position == seqPointsReader.Length);

			return ListCache<SymbolSequencePoint>.FreeAndToArray(ref seqPointsBuilder);
		}

		// The same checks as System.Reflection.Metadata: a line is in [0, 0x20000000) and isn't the line of a hidden
		// sequence point (a reader couldn't tell them apart), a column is in [0, 0x10000). If a value is out of
		// range, it also reads no sequence point of the method.
		static bool IsValidLine(int line) => unchecked((uint)line) <= 0x1FFFFFFF && line != SequencePointConstants.HIDDEN_LINE;
		static bool IsValidColumn(int column) => unchecked((uint)column) <= ushort.MaxValue;

		SymbolScopeImpl ReadScope(uint methodRid, GenericParamContext gpContext) {
			var scopesRidList = pdbMetadata.GetLocalScopeRidList(methodRid);
			// The code below needs the order that the table must have. If the table isn't marked as sorted, the
			// rows of the method can be in any order.
			if (scopesRidList.Count > 1 && !pdbMetadata.TablesStream.IsSorted(pdbMetadata.TablesStream.LocalScopeTable))
				scopesRidList = SortScopes(scopesRidList);
			SymbolScopeImpl? rootScopeOrNull = null;
			if (scopesRidList.Count != 0) {
				var custInfos = ListCache<PdbCustomDebugInfo>.AllocList();
				var stack = ListCache<SymbolScopeImpl>.AllocList();
				// The scopes are sorted by start offset and then by length, longest first, so the first scope is
				// the root if it contains all other scopes. If it doesn't, there are several top-level scopes. Do
				// what Roslyn does when it writes them: add a root scope without locals that contains them all and
				// that uses the same import scope.
				if (NeedsRootScope(scopesRidList, out uint rootEnd, out uint rootImportScope)) {
					rootScopeOrNull = new(this, null, 0, (int)rootEnd, Array2.Empty<PdbCustomDebugInfo>());
					rootScopeOrNull.importScope = GetPdbImportScope(rootImportScope);
					stack.Add(rootScopeOrNull);
				}
				for (int i = 0; i < scopesRidList.Count; i++) {
					var rid = scopesRidList[i];
					int token = new MDToken(Table.LocalScope, rid).ToInt32();
					bool b = pdbMetadata.TablesStream.TryReadLocalScopeRow(rid, out var row);
					Debug2.AssertInput(b);
					if (!IsValidScopeRange(row.StartOffset, row.Length))
						continue;
					uint startOffset = row.StartOffset;
					uint endOffset = startOffset + row.Length;

					SymbolScopeImpl? parent = null;
					while (stack.Count > 0) {
						var nextParent = stack[stack.Count - 1];
						if (startOffset >= nextParent.StartOffset && endOffset <= nextParent.EndOffset) {
							parent = nextParent;
							break;
						}
						stack.RemoveAt(stack.Count - 1);
					}

					Debug2.Assert(parent is not null || rootScopeOrNull is null);
					custInfos.Clear();
					GetCustomDebugInfos(token, gpContext, custInfos);
					var customDebugInfos = custInfos.Count == 0 ? Array2.Empty<PdbCustomDebugInfo>() : [.. custInfos];
					var scope = new SymbolScopeImpl(this, parent, (int)startOffset, (int)endOffset, customDebugInfos);
					rootScopeOrNull ??= scope;
					stack.Add(scope);
					parent?.childrenList.Add(scope);

					scope.importScope = GetPdbImportScope(row.ImportScope);
					ReadVariables(scope, gpContext, pdbMetadata.GetLocalVariableRidList(rid));
					ReadConstants(scope, pdbMetadata.GetLocalConstantRidList(rid));
				}

				ListCache<SymbolScopeImpl>.Free(ref stack);
				ListCache<PdbCustomDebugInfo>.Free(ref custInfos);
			}
			return rootScopeOrNull ?? new SymbolScopeImpl(this, null, 0, int.MaxValue, Array2.Empty<PdbCustomDebugInfo>());
		}

		// Sorts the scopes of a method by start offset and then by length, longest first. Scopes with the same
		// range keep their order.
		RidList SortScopes(RidList scopesRidList) {
			int count = scopesRidList.Count;
			var rids = new uint[count];
			var startOffsets = new uint[count];
			var lengths = new uint[count];
			var order = new int[count];
			for (int i = 0; i < count; i++) {
				rids[i] = scopesRidList[i];
				pdbMetadata.TablesStream.TryReadLocalScopeRow(rids[i], out var row);
				startOffsets[i] = row.StartOffset;
				lengths[i] = row.Length;
				order[i] = i;
			}
			Array.Sort(order, (a, b) => {
				int c = startOffsets[a].CompareTo(startOffsets[b]);
				if (c == 0)
					c = lengths[b].CompareTo(lengths[a]);
				return c != 0 ? c : a.CompareTo(b);
			});
			var sorted = new List<uint>(count);
			foreach (int index in order)
				sorted.Add(rids[index]);
			return RidList.Create(sorted);
		}

		bool NeedsRootScope(RidList scopesRidList, out uint rootEnd, out uint rootImportScope) {
			rootEnd = 0;
			rootImportScope = 0;
			// The first scope that isn't ignored
			int first = 0;
			RawLocalScopeRow firstRow = default;
			for (; first < scopesRidList.Count; first++) {
				if (pdbMetadata.TablesStream.TryReadLocalScopeRow(scopesRidList[first], out firstRow) && IsValidScopeRange(firstRow.StartOffset, firstRow.Length))
					break;
			}
			if (first >= scopesRidList.Count)
				return false;
			uint firstStart = firstRow.StartOffset;
			uint firstEnd = firstStart + firstRow.Length;
			bool needsRoot = false;
			uint maxEnd = firstEnd;
			for (int i = first + 1; i < scopesRidList.Count; i++) {
				if (!pdbMetadata.TablesStream.TryReadLocalScopeRow(scopesRidList[i], out var row))
					continue;
				if (!IsValidScopeRange(row.StartOffset, row.Length))
					continue;
				uint end = row.StartOffset + row.Length;
				if (row.StartOffset < firstStart || end > firstEnd)
					needsRoot = true;
				if (end > maxEnd)
					maxEnd = end;
			}
			if (!needsRoot)
				return false;
			rootEnd = maxEnd;
			rootImportScope = firstRow.ImportScope;
			return true;
		}

		// The start and the end of a scope are in [0, 0x80000000). A scope that's outside of that range is ignored,
		// its offsets can't be the offsets of instructions and they don't fit in an int.
		static bool IsValidScopeRange(uint startOffset, uint length) => (ulong)startOffset + length <= int.MaxValue;

		// Many LocalScopes, in one method or in many, can use the same ImportScope rows, and each row
		// can have a long Parent chain. Each row is read once, and every scope that uses it gets the
		// same PdbImportScope. Reading the whole chain again for each LocalScope used memory and time
		// proportional to LocalScopes * chain length * blob sizes.
		// importScopes[rid] is the row's scope once created. importScopeChainLengths[rid] is the
		// number of rows in its chain, InvalidImportScopeChainLength if the chain is too long, has a
		// loop or has a row that can't be read, or 0 if not known yet. Both only ever change from
		// their default to a final value that doesn't depend on the order rows are read in, so
		// threads reading different methods can share them without a lock.
		const int MaxImportScopeChainLength = 1000;
		const int InvalidImportScopeChainLength = MaxImportScopeChainLength + 1;
		PdbImportScope?[]? importScopes;
		int[]? importScopeChainLengths;

		static T[] GetOrCreateArray<T>(ref T[]? array, uint length) =>
			array ?? Interlocked.CompareExchange(ref array, new T[length], null) ?? array;

		PdbImportScope? GetPdbImportScope(uint importScope) {
			if (importScope == 0)
				return null;
			uint rows = pdbMetadata.TablesStream.ImportScopeTable.Rows;
			if (importScope > rows)
				return null;
			if (GetImportScopeChainLength(importScope, rows) > MaxImportScopeChainLength)
				return null;
			return CreatePdbImportScope(importScope, rows);
		}

		int GetImportScopeChainLength(uint importScope, uint rows) {
			var lengths = GetOrCreateArray(ref importScopeChainLengths, rows + 1);
			int length = lengths[importScope];
			if (length != 0)
				return length;

			// Usually the parent is 0 or its length is already known, so don't allocate a path
			if (pdbMetadata.TablesStream.TryReadImportScopeRow(importScope, out var firstRow)) {
				uint parent = firstRow.Parent;
				int parentLength = parent == 0 ? 0 :
					parent > rows || parent == importScope ? InvalidImportScopeChainLength : lengths[parent];
				if (parent == 0 || parentLength != 0) {
					length = parentLength < InvalidImportScopeChainLength ? parentLength + 1 : InvalidImportScopeChainLength;
					lengths[importScope] = length;
					return length;
				}
			}

			// Find the rows whose length isn't known yet. Each row is added to a path at most once
			// (besides threads racing), so all calls together take time proportional to the rows.
			// A row that's already in the path is a loop, and all rows in the path lead to it.
			var path = new List<uint>();
			var inPath = new HashSet<uint>();
			uint rid = importScope;
			while (true) {
				if (rid == 0) {
					length = 0;
					break;
				}
				if (rid > rows) {
					length = InvalidImportScopeChainLength;
					break;
				}
				length = lengths[rid];
				if (length != 0)
					break;
				if (!inPath.Add(rid) || !pdbMetadata.TablesStream.TryReadImportScopeRow(rid, out var row)) {
					length = InvalidImportScopeChainLength;
					break;
				}
				path.Add(rid);
				rid = row.Parent;
			}

			for (int i = path.Count - 1; i >= 0; i--) {
				if (length < InvalidImportScopeChainLength)
					length++;
				lengths[path[i]] = length;
			}
			return lengths[importScope];
		}

		// The caller has checked that the chain is valid, so it has at most MaxImportScopeChainLength rows
		PdbImportScope? CreatePdbImportScope(uint importScope, uint rows) {
			var scopes = GetOrCreateArray(ref importScopes, rows + 1);
			var result = scopes[importScope];
			if (result is not null)
				return result;

			var path = new List<uint>();
			PdbImportScope? parent = null;
			for (uint rid = importScope; rid != 0;) {
				parent = scopes[rid];
				if (parent is not null)
					break;
				path.Add(rid);
				bool b = pdbMetadata.TablesStream.TryReadImportScopeRow(rid, out var row);
				Debug2.AssertInput(b);
				rid = row.Parent;
			}

			// The scopes are shared by all methods, so no method's generic context is used. Import scope
			// custom debug info doesn't use it.
			var gpContext = new GenericParamContext();
			var importScopeBlobReader = new ImportScopeBlobReader(module, pdbMetadata.BlobStream);
			for (int i = path.Count - 1; i >= 0; i--) {
				uint rid = path[i];
				bool b = pdbMetadata.TablesStream.TryReadImportScopeRow(rid, out var row);
				Debug2.AssertInput(b);
				var scope = new PdbImportScope();
				GetCustomDebugInfos(new MDToken(Table.ImportScope, rid).ToInt32(), gpContext, scope.CustomDebugInfos);
				importScopeBlobReader.Read(row.Imports, scope.Imports);
				scope.Parent = parent;
				// Another thread could have created it first. Use one object so all scopes share it.
				parent = Interlocked.CompareExchange(ref scopes[rid], scope, null) ?? scope;
			}
			return parent;
		}

		void ReadVariables(SymbolScopeImpl scope, GenericParamContext gpContext, RidList rids) {
			if (rids.Count == 0)
				return;
			var custInfos = ListCache<PdbCustomDebugInfo>.AllocList();
			for (int i = 0; i < rids.Count; i++) {
				var rid = rids[i];
				int token = new MDToken(Table.LocalVariable, rid).ToInt32();
				custInfos.Clear();
				GetCustomDebugInfos(token, gpContext, custInfos);
				var customDebugInfos = custInfos.Count == 0 ? Array2.Empty<PdbCustomDebugInfo>() : [.. custInfos];
				bool b = pdbMetadata.TablesStream.TryReadLocalVariableRow(rid, out var row);
				Debug2.AssertInput(b);
				var name = pdbMetadata.StringsStream.Read(row.Name);
				// All bits are kept, also the ones that have no meaning yet, so they're written again
				scope.localsList.Add(new SymbolVariableImpl(name, (PdbLocalAttributes)row.Attributes, row.Index, customDebugInfos));
			}
			ListCache<PdbCustomDebugInfo>.Free(ref custInfos);
		}

		void ReadConstants(SymbolScopeImpl scope, RidList rids) {
			if (rids.Count == 0)
				return;
			scope.SetConstants(pdbMetadata, rids);
		}

		internal bool TryGetCustomDebugInfos(SymbolMethodImpl symMethod, MethodDef method, CilBody? body, bool canReadOtherBodies, IList<PdbCustomDebugInfo> result) {
			if (!TryGetCustomDebugInfos(PdbUtils.GetOriginalToken(method).ToInt32(), GenericParamContext.Create(method), result, body, canReadOtherBodies, out var asyncStepInfo))
				return false;
			if (asyncStepInfo is not null) {
				var asyncMethod = TryCreateAsyncMethod(module, symMethod.KickoffMethod, asyncStepInfo.AsyncStepInfos, asyncStepInfo.CatchHandler);
				Debug2.AssertInput(asyncMethod is not null);
				if (asyncMethod is not null)
					result.Add(asyncMethod);
			}
			else if (symMethod.KickoffMethod != 0) {
				var iteratorMethod = TryCreateIteratorMethod(module, symMethod.KickoffMethod);
				Debug2.AssertInput(iteratorMethod is not null);
				if (iteratorMethod is not null)
					result.Add(iteratorMethod);
			}
			return true;
		}

		static PdbAsyncMethodCustomDebugInfo? TryCreateAsyncMethod(ModuleDef module, int asyncKickoffMethod, IList<PdbAsyncStepInfo> asyncStepInfos, Instruction? asyncCatchHandler) {
			var kickoffToken = new MDToken(asyncKickoffMethod);
			if (kickoffToken.Table != Table.Method)
				return null;

			if (module.ResolveToken(kickoffToken) is not MethodDef kickoffMethod)
				return null;

			var asyncMethod = new PdbAsyncMethodCustomDebugInfo(kickoffMethod, asyncStepInfos.Count);
			asyncMethod.CatchHandlerInstruction = asyncCatchHandler;
			int count = asyncStepInfos.Count;
			for (int i = 0; i < count; i++)
				asyncMethod.StepInfos.Add(asyncStepInfos[i]);
			return asyncMethod;
		}

		static PdbIteratorMethodCustomDebugInfo? TryCreateIteratorMethod(ModuleDef module, int iteratorKickoffMethod) {
			var kickoffToken = new MDToken(iteratorKickoffMethod);
			if (kickoffToken.Table != Table.Method)
				return null;
			if (module.ResolveToken(kickoffToken) is not MethodDef kickoffMethod)
				return null;
			return new PdbIteratorMethodCustomDebugInfo(kickoffMethod);
		}

		public override void GetCustomDebugInfos(int token, GenericParamContext gpContext, IList<PdbCustomDebugInfo> result) {
			TryGetCustomDebugInfos(token, gpContext, result, null, true, out var asyncStepInfo);
			Debug2.AssertInput(asyncStepInfo is null);
		}

		bool TryGetCustomDebugInfos(int token, GenericParamContext gpContext, IList<PdbCustomDebugInfo> result, CilBody? bodyOpt, bool canReadOtherBodies, out PdbAsyncMethodSteppingInformationCustomDebugInfo? asyncStepInfo) {
			asyncStepInfo = null;
			var mdToken = new MDToken(token);
			var ridList = pdbMetadata.GetCustomDebugInformationRidList(mdToken.Table, mdToken.Rid);
			if (ridList.Count == 0)
				return true;
			for (int i = 0; i < ridList.Count; i++) {
				var rid = ridList[i];
				if (!pdbMetadata.TablesStream.TryReadCustomDebugInformationRow(rid, out var row))
					continue;
				var guid = pdbMetadata.GuidStream.Read(row.Kind);
				if (!pdbMetadata.BlobStream.TryCreateReader(row.Value, out var reader))
					continue;
				Debug2.AssertInput(guid is not null);
				if (guid is null)
					continue;
				var cdi = PortablePdbCustomDebugInfoReader.Read(module, bodyOpt, gpContext, guid.Value, ref reader, canReadOtherBodies, out bool needsOtherBody);
				if (needsOtherBody)
					return false;
				Debug2.AssertInput(cdi is not null);
				if (cdi is not null) {
					if (cdi is PdbAsyncMethodSteppingInformationCustomDebugInfo asyncStepInfoTmp) {
						Debug2.AssertInput(asyncStepInfo is null);
						asyncStepInfo = asyncStepInfoTmp;
					}
					else
						result.Add(cdi);
				}
			}
			return true;
		}

		public override void Dispose() => pdbMetadata.Dispose();
	}
}
