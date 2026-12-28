// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;
using System.Diagnostics;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb.Portable;
using dnlib.DotNet.Pdb.Symbols;
using dnlib.DotNet.Pdb.WindowsPdb;
using dnlib.Threading;

namespace dnlib.DotNet.Pdb {
	/// <summary>
	/// PDB state for a <see cref="ModuleDef"/>
	/// </summary>
	public sealed class PdbState {
		readonly SymbolReader? reader;
		// PdbDocument's Equals()/GetHashCode() use properties the user can change at any time, so a
		// PdbDocument is never used as a dictionary key by value here:
		//	- docs: the inserted documents, compared by reference. Add(), Remove() and GetExisting()
		//	  always find an inserted instance, no matter how it's been edited.
		//	- valueIndex: finds an inserted document that's equal to some other instance. The keys are
		//	  immutable copies of the compared values. An entry can be stale if the document was
		//	  edited after it was indexed, so a hit is always checked against the current values.
		//	- readerIndex: finds the document that was created from a SymbolDocument. The keys are
		//	  the original values in the PDB file and don't change when the document is edited.
		readonly Dictionary<PdbDocument, DocumentInfo> docs = new(ReferenceComparer.Instance);
		readonly Dictionary<DocumentKey, PdbDocument> valueIndex = [];
		readonly Dictionary<DocumentKey, PdbDocument> readerIndex = [];
		readonly Dictionary<MDToken, PdbDocument> tokenToDocument = [];

		/// <summary>
		/// The kind of the PDB that was read. <see cref="PdbFileKind"/> is the kind that's written.
		/// </summary>
		internal PdbFileKind OriginalPdbFileKind { get; }
		readonly object readerOriginOwner = new();

		sealed class ReferenceComparer : IEqualityComparer<PdbDocument> {
			public static readonly ReferenceComparer Instance = new();
			public bool Equals(PdbDocument? x, PdbDocument? y) => (object?)x == y;
			public int GetHashCode(PdbDocument obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
		}

		sealed class DocumentInfo {
			public DocumentKey ValueKey;
			public bool HasValueKey;
			public DocumentKey ReaderKey;
			public bool HasReaderKey;
		}

		// Stored in a PdbDocument that was created from the PDB file. Neither field ever changes.
		// Owner is the PdbState's readerOriginOwner and not the PdbState itself, so a document that's
		// moved to another module doesn't keep this PdbState, its reader and its module alive.
		sealed class ReaderOrigin {
			public readonly object Owner;
			public readonly DocumentKey Key;
			public ReaderOrigin(object owner, DocumentKey key) {
				Owner = owner;
				Key = key;
			}
		}

		/// <summary>
		/// The values that <see cref="PdbDocument.Equals(object)"/> compares. It must match that method.
		/// </summary>
		readonly struct DocumentKey : IEquatable<DocumentKey> {
			readonly string url;
			readonly Guid language;
			readonly Guid checkSumAlgorithmId;
			readonly byte[]? checkSum;
			readonly int hashCode;

			public DocumentKey(PdbDocument doc)
				: this(doc.Url, doc.Language, doc.CheckSumAlgorithmId, doc.CheckSum) {
			}

			public DocumentKey(SymbolDocument symDoc)
				: this(symDoc.URL, symDoc.Language, symDoc.CheckSumAlgorithmId, symDoc.CheckSum) {
			}

			DocumentKey(string? url, Guid language, Guid checkSumAlgorithmId, byte[]? checkSum) {
				// null and empty are equal, see PdbDocument.Equals()
				this.url = url ?? string.Empty;
				this.language = language;
				this.checkSumAlgorithmId = checkSumAlgorithmId;
				this.checkSum = checkSum is null || checkSum.Length == 0 ? null : checkSum;
				unchecked {
					hashCode = StringComparer.Ordinal.GetHashCode(this.url) + checkSumAlgorithmId.GetHashCode() +
							Utils.GetHashCode(this.checkSum) + language.GetHashCode();
				}
			}

			/// <summary>
			/// Returns a key that doesn't change if the caller writes to the checksum array. Keys
			/// stored in a dictionary must be created by this method.
			/// </summary>
			public DocumentKey ToImmutable() =>
				checkSum is null ? this : new DocumentKey(url, language, checkSumAlgorithmId, (byte[])checkSum.Clone());

			public bool Equals(DocumentKey other) =>
				hashCode == other.hashCode &&
				StringComparer.Ordinal.Equals(url, other.url) &&
				checkSumAlgorithmId == other.checkSumAlgorithmId &&
				Utils.Equals(checkSum, other.checkSum) &&
				language == other.language;

			public override bool Equals(object? obj) => obj is DocumentKey other && Equals(other);
			public override int GetHashCode() => hashCode;
		}

		readonly NonRecursiveLock theLock = NonRecursiveLock.Create();

		/// <summary>
		/// Gets/sets the PDB file kind. You can change it from portable PDB to embedded portable PDB
		/// and vice versa, and from portable PDB to Windows PDB. Converting a Windows PDB to a portable PDB
		/// isn't supported.
		/// </summary>
		public PdbFileKind PdbFileKind { get; set; }

		/// <summary>
		/// Gets/sets the user entry point method.
		/// </summary>
		public MethodDef? UserEntryPoint { get; set; }

		/// <summary>
		/// Gets all PDB documents
		/// </summary>
		public IEnumerable<PdbDocument> Documents {
			get {
				theLock.Enter();
				try {
					return new List<PdbDocument>(docs.Keys);
				}
				finally {
					theLock.Exit();
				}
			}
		}

		/// <summary>
		/// <c>true</c> if <see cref="Documents"/> is not empty
		/// </summary>
		public bool HasDocuments {
			get {
				theLock.Enter();
				try {
					return docs.Count > 0;
				}
				finally {
					theLock.Exit();
				}

			}
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">Module</param>
		/// <param name="pdbFileKind">PDB file kind</param>
		public PdbState(ModuleDef module, PdbFileKind pdbFileKind) {
			if (module is null)
				throw new ArgumentNullException(nameof(module));
			Compiler = Compiler.Other;
			PdbFileKind = pdbFileKind;
			OriginalPdbFileKind = pdbFileKind;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="reader">A <see cref="SymbolReader"/> instance</param>
		/// <param name="module">Owner module</param>
		public PdbState(SymbolReader reader, ModuleDefMD module) {
			if (module is null)
				throw new ArgumentNullException(nameof(module));
			this.reader = reader ?? throw new ArgumentNullException(nameof(reader));
			reader.Initialize(module);
			PdbFileKind = reader.PdbFileKind;
			OriginalPdbFileKind = reader.PdbFileKind;

			UserEntryPoint = module.ResolveToken(reader.UserEntryPoint) as MethodDef;

			var documents = reader.Documents;
			int count = documents.Count;
			for (int i = 0; i < count; i++)
				Add_NoLock(documents[i]);
			Compiler = CalculateCompiler(module, docs.Keys);
			if (Compiler != Compiler.Other) {
				isClr1x = module.IsClr1x;
				foreach (var doc in docs.Keys)
					hasSeveralCompilers |= GetCompiler(doc.Language, isClr1x, Compiler) != Compiler;
			}
		}

		/// <summary>
		/// Adds <paramref name="doc"/>
		/// </summary>
		/// <param name="doc">New document</param>
		/// <returns><paramref name="doc"/> if it wasn't inserted, or the already existing document
		/// if it was already inserted.</returns>
		/// <remarks>An equal document (see <see cref="PdbDocument.Equals(object)"/>) that was changed
		/// after it was inserted isn't always found. <paramref name="doc"/> is then inserted too, and
		/// equal documents are written as one document when the PDB file is saved.</remarks>
		public PdbDocument Add(PdbDocument doc) {
			theLock.Enter();
			try {
				return Add_NoLock(doc);
			}
			finally {
				theLock.Exit();
			}
		}

		PdbDocument Add_NoLock(PdbDocument doc) {
			if (doc is null)
				throw new ArgumentNullException(nameof(doc));
			if (docs.ContainsKey(doc))
				return doc;
			var key = new DocumentKey(doc);
			var existing = FindEqual_NoLock(key);
			if (existing is not null)
				return existing;
			Insert_NoLock(doc, key);
			return doc;
		}

		/// <summary>
		/// Gets the document that was read from the PDB file's <c>Document</c> row
		/// </summary>
		/// <param name="token">Token of the <c>Document</c> row</param>
		/// <param name="document">Updated with the document</param>
		/// <returns><c>false</c> if there's no such document, eg. if it was removed</returns>
		internal bool TryGetDocument(MDToken token, [NotNullWhen(true)] out PdbDocument? document) {
			theLock.Enter();
			try {
				if (tokenToDocument.TryGetValue(token, out document))
					return true;
				// Equal documents of the PDB are one document here, the one that was added first. A document that was removed isn't
				// added again: its name could then be written to the PDB file, but nothing else uses it.
				if (reader is null)
					return false;
				var documents = reader.Documents;
				int index = unchecked((int)token.Rid - 1);
				if (unchecked((uint)index) >= (uint)documents.Count || documents[index].MDToken != token)
					return false;
				var key = new DocumentKey(documents[index]);
				if (!readerIndex.TryGetValue(key, out document))
					document = FindEqual_NoLock(key);
				return document is not null;
			}
			finally {
				theLock.Exit();
			}
		}

		PdbDocument Add_NoLock(SymbolDocument symDoc) {
			// A document read from a Portable PDB is identified by its Document row. Look it up by
			// token first, so that editing its Url after loading doesn't make the lazy lookup from
			// AddSequencePoints miss it and add the same row a second time (see #566).
			if (symDoc.MDToken.HasValue && tokenToDocument.TryGetValue(symDoc.MDToken.Value, out var existing))
				return existing;
			// Windows PDB documents don't have a token and the reader can return a new instance every
			// time, so they're found by their original values. Editing the document doesn't change this key.
			// Creating the key hashes the name and checksum, which can be long. Every sequence point
			// that uses another document than the previous one looks up its document, so remember
			// the result in the symbol document. It's the same document that readerIndex returns
			// if it's still inserted and found by its original values (they're the values of symDoc).
			bool useCache = !symDoc.MDToken.HasValue;
			if (useCache && symDoc.cachedPdbDocument?.Target is PdbDocument cached &&
				docs.TryGetValue(cached, out var cachedInfo) && cachedInfo.HasReaderKey)
				return cached;
			var key = new DocumentKey(symDoc);
			if (readerIndex.TryGetValue(key, out existing)) {
				if (useCache)
					SetCachedDocument(symDoc, existing);
				return existing;
			}
			// The document was removed, or it's the first time we see it. Use an equal document if the
			// user has added one.
			existing = FindEqual_NoLock(key);
			if (existing is not null)
				return existing;
			// Expensive part, can read source code etc
			var doc = new PdbDocument(symDoc);
			doc.readerOrigin = new ReaderOrigin(readerOriginOwner, key.ToImmutable());
			Insert_NoLock(doc, key);
			if (useCache)
				SetCachedDocument(symDoc, doc);
			return doc;
		}

		static void SetCachedDocument(SymbolDocument symDoc, PdbDocument doc) {
			if (symDoc.cachedPdbDocument is WeakReference weakRef)
				weakRef.Target = doc;
			else
				symDoc.cachedPdbDocument = new WeakReference(doc);
		}

		void Insert_NoLock(PdbDocument doc, DocumentKey key) {
			var info = new DocumentInfo();
			docs.Add(doc, info);
			AddToValueIndex_NoLock(doc, info, key.ToImmutable());
			// Only documents created from this module's PDB are found by their original values and
			// by token, including when they're removed and added back. Any other document can be from
			// another module, and its token is then some other document in this PDB.
			if (doc.readerOrigin is ReaderOrigin origin && origin.Owner == readerOriginOwner) {
				// Not free if the method bodies were read while the document was removed
				if (!readerIndex.ContainsKey(origin.Key)) {
					readerIndex.Add(origin.Key, doc);
					info.ReaderKey = origin.Key;
					info.HasReaderKey = true;
				}
				if (doc.MDToken.HasValue && !tokenToDocument.ContainsKey(doc.MDToken.Value))
					tokenToDocument.Add(doc.MDToken.Value, doc);
			}
		}

		void AddToValueIndex_NoLock(PdbDocument doc, DocumentInfo info, DocumentKey immutableKey) {
			// If another inserted document has the same values, that one stays in the index
			if (valueIndex.ContainsKey(immutableKey))
				return;
			valueIndex.Add(immutableKey, doc);
			info.ValueKey = immutableKey;
			info.HasValueKey = true;
		}

		void RemoveFromValueIndex_NoLock(DocumentInfo info) {
			if (!info.HasValueKey)
				return;
			valueIndex.Remove(info.ValueKey);
			info.ValueKey = default;
			info.HasValueKey = false;
		}

		/// <summary>
		/// Finds an inserted document whose current values equal <paramref name="key"/>
		/// </summary>
		PdbDocument? FindEqual_NoLock(DocumentKey key) {
			if (!valueIndex.TryGetValue(key, out var doc))
				return null;
			var currentKey = new DocumentKey(doc);
			if (currentKey.Equals(key))
				return doc;
			// The document was edited after it was indexed. Index its current values instead.
			var info = docs[doc];
			RemoveFromValueIndex_NoLock(info);
			AddToValueIndex_NoLock(doc, info, currentKey.ToImmutable());
			return null;
		}

		/// <summary>
		/// Removes <paramref name="doc"/>
		/// </summary>
		/// <param name="doc">Document</param>
		/// <returns><c>true</c> if it was removed, <c>false</c> if it wasn't inserted.</returns>
		/// <remarks>This doesn't remove the document from the PDB file. A document that's still used by
		/// a sequence point is written anyway, including one that's created again from the PDB file when
		/// a method body is read after this call. To remove a document from the PDB file, also remove the
		/// sequence points that use it.</remarks>
		public bool Remove(PdbDocument doc) {
			theLock.Enter();
			try {
				// doc may be an equal copy of the stored document
				var stored = GetExisting_NoLock(doc);
				if (stored is null)
					return false;
				var info = docs[stored];
				docs.Remove(stored);
				RemoveFromValueIndex_NoLock(info);
				if (info.HasReaderKey)
					readerIndex.Remove(info.ReaderKey);
				if (stored.MDToken.HasValue && tokenToDocument.TryGetValue(stored.MDToken.Value, out var tokenDoc) && tokenDoc == (object)stored)
					tokenToDocument.Remove(stored.MDToken.Value);
				return true;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>
		/// Returns an inserted <see cref="PdbDocument"/> instance or <c>null</c> if it's not been
		/// inserted yet.
		/// </summary>
		/// <param name="doc">A PDB document</param>
		/// <returns>The existing <see cref="PdbDocument"/> or <c>null</c> if it doesn't exist.</returns>
		/// <remarks>An inserted instance is always found. An equal document (see
		/// <see cref="PdbDocument.Equals(object)"/>) that was changed after it was inserted isn't
		/// always found.</remarks>
		public PdbDocument? GetExisting(PdbDocument doc) {
			theLock.Enter();
			try {
				return GetExisting_NoLock(doc);
			}
			finally {
				theLock.Exit();
			}
		}

		PdbDocument? GetExisting_NoLock(PdbDocument doc) {
			if (doc is null)
				throw new ArgumentNullException(nameof(doc));
			if (docs.ContainsKey(doc))
				return doc;
			return FindEqual_NoLock(new DocumentKey(doc));
		}

		/// <summary>
		/// Removes all documents
		/// </summary>
		/// <returns></returns>
		/// <remarks>This doesn't remove the documents from the PDB file. A document that's still used by
		/// a sequence point is written anyway, including one that's created again from the PDB file when
		/// a method body is read after this call. To remove a document from the PDB file, also remove the
		/// sequence points that use it.</remarks>
		public void RemoveAllDocuments() => RemoveAllDocuments(false);

		/// <summary>
		/// Removes all documents and optionally returns them
		/// </summary>
		/// <param name="returnDocs"><c>true</c> if all the original <see cref="PdbDocument"/>s
		/// should be returned.</param>
		/// <returns>All <see cref="PdbDocument"/>s if <paramref name="returnDocs"/> is <c>true</c>
		/// or <c>null</c> if <paramref name="returnDocs"/> is <c>false</c>.</returns>
		/// <remarks>This doesn't remove the documents from the PDB file. A document that's still used by
		/// a sequence point is written anyway, including one that's created again from the PDB file when
		/// a method body is read after this call. To remove a document from the PDB file, also remove the
		/// sequence points that use it.</remarks>
		public List<PdbDocument>? RemoveAllDocuments(bool returnDocs) {
			theLock.Enter();
			try {
				var result = returnDocs ? new List<PdbDocument>(docs.Keys) : null;
				tokenToDocument.Clear();
				valueIndex.Clear();
				readerIndex.Clear();
				docs.Clear();
				return result;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>
		/// The compiler that created the PDB file that was read. The methods can be from other compilers, see
		/// <see cref="GetCompiler(CilBody, bool, Compiler)"/>.
		/// </summary>
		internal Compiler Compiler { get; }
		readonly bool hasSeveralCompilers;
		readonly bool isClr1x;

		/// <summary>
		/// The compiler according to the documents that will be written. A PDB writer uses it: a reader of
		/// the written file only has its documents.
		/// </summary>
		/// <param name="module">Module</param>
		/// <param name="documents">All documents that will be written</param>
		internal static Compiler GetCompilerOfDocuments(ModuleDef module, IEnumerable<PdbDocument> documents) => CalculateCompiler(module, documents);

		// Every method can be from another compiler, eg. if link.exe links a VB netmodule into a C++/CLI file, or if types were
		// moved to another module. The language of its source file says which one it is.
		static Compiler GetCompiler(Guid language, bool isClr1x, Compiler moduleCompiler) {
			if (language == Guid.Empty)
				return moduleCompiler;
			if (language == PdbDocumentConstants.LanguageVisualBasic)
				return Compiler.VisualBasic;
			return isClr1x && language == PdbDocumentConstants.LanguageCSharp ? Compiler.CSharp1 : Compiler.Other;
		}

		/// <summary>
		/// The compiler of a method. A PDB writer uses it, and it must be the same compiler that <see cref="GetCompiler(SymbolMethod)"/>
		/// returns when the written file is read.
		/// </summary>
		/// <param name="body">The method's body</param>
		/// <param name="isClr1x"><see cref="ModuleDef.IsClr1x"/> of the written module</param>
		/// <param name="moduleCompiler">See <see cref="GetCompilerOfDocuments"/>, it's used if the method has no sequence points</param>
		internal static Compiler GetCompiler(CilBody body, bool isClr1x, Compiler moduleCompiler) =>
			moduleCompiler == Compiler.Other ? Compiler.Other : GetCompiler(PdbUtils.GetLanguage(body), isClr1x, moduleCompiler);

		// The symbol method is used and not the body: the user could've changed the body's sequence points
		Compiler GetCompiler(SymbolMethod method) {
			if (!hasSeveralCompilers)
				return Compiler;
			var language = Guid.Empty;
			int offset = int.MaxValue;
			SymbolDocument? lastDoc = null;
			var lastLanguage = Guid.Empty;
			var sequencePoints = method.SequencePoints;
			int count = sequencePoints.Count;
			for (int i = 0; i < count; i++) {
				var sp = sequencePoints[i];
				if (sp.Offset >= offset)
					continue;
				if (lastDoc is null || sp.Document != lastDoc) {
					lastDoc = sp.Document;
					lastLanguage = lastDoc.Language;
				}
				if (lastLanguage != Guid.Empty) {
					language = lastLanguage;
					offset = sp.Offset;
				}
			}
			return GetCompiler(language, isClr1x, Compiler);
		}

		/// <summary>
		/// Initializes a body that was just read. The caller holds the lock of the method's body.
		/// </summary>
		/// <param name="module">Module</param>
		/// <param name="ownerMethod">Method</param>
		/// <param name="body">Body</param>
		/// <param name="readCustomDebugInfos"><c>true</c> to also read the method's custom debug infos</param>
		/// <returns>The method's custom debug infos or <c>null</c> if they weren't read</returns>
		internal IList<PdbCustomDebugInfo>? InitializeMethodBody(ModuleDefMD module, MethodDef ownerMethod, CilBody body, bool readCustomDebugInfos) {
			var reader = this.reader;
			if (reader is null)
				return null;

			SymbolMethod? method;
			try {
				method = reader.GetMethod(ownerMethod, 1);
				if (method is not null) {
					var pdbMethod = new PdbMethod();
					bool sorted = AreOffsetsSorted(body.Instructions);
					pdbMethod.Scope = CreateScope(module, GenericParamContext.Create(ownerMethod), body, sorted, method.RootScope, PdbUtils.IsEndInclusive(OriginalPdbFileKind, GetCompiler(method)));
					AddSequencePoints(body, sorted, method);
					body.PdbMethod = pdbMethod;
				}
			}
			catch (Exception ex) when (reader.IsReadError(ex)) {
				// The method's PDB info can't be read (eg. the COM reader failed): the method has none
				body.PdbMethod = null;
				body.ClearSequencePoints();
				return null;
			}

			if (!readCustomDebugInfos)
				return null;
			if (method is null)
				return Array2.Empty<PdbCustomDebugInfo>();
			var customDebugInfos = new MethodCustomDebugInfos();
			try {
				// Reading the body of another method could deadlock: another thread could read it, and it could need this body
				if (!method.TryGetCustomDebugInfos(ownerMethod, body, false, customDebugInfos))
					return null;
				AddVisualBasicHoistedLocals(method, body, customDebugInfos);
			}
			catch (Exception ex) when (reader.IsReadError(ex)) {
				return Array2.Empty<PdbCustomDebugInfo>();
			}
			if (customDebugInfos.Count == 0)
				return Array2.Empty<PdbCustomDebugInfo>();
			customDebugInfos.SetOriginalBody(body);
			return customDebugInfos;
		}

		internal void InitializeCustomDebugInfos(MethodDef ownerMethod, CilBody? body, IList<PdbCustomDebugInfo> customDebugInfos) {
			var reader = this.reader;
			if (reader is null)
				return;

			int count = customDebugInfos.Count;
			try {
				var method = reader.GetMethod(ownerMethod, 1);
				if (method is not null) {
					method.TryGetCustomDebugInfos(ownerMethod, body, true, customDebugInfos);
					AddVisualBasicHoistedLocals(method, body, customDebugInfos);
				}
			}
			catch (Exception ex) when (reader.IsReadError(ex)) {
				RemoveAddedCustomDebugInfos(customDebugInfos, count);
			}
		}

		// A portable PDB and a C# Windows PDB have a record with the scopes of the hoisted locals, it has already been read
		void AddVisualBasicHoistedLocals(SymbolMethod method, CilBody? body, IList<PdbCustomDebugInfo> customDebugInfos) {
			if (OriginalPdbFileKind != PdbFileKind.WindowsPDB || Compiler != Compiler.VisualBasic || body is null || method.RootScope is not SymbolScope rootScope)
				return;
			int count = customDebugInfos.Count;
			for (int i = 0; i < count; i++) {
				if (customDebugInfos[i] is PdbStateMachineHoistedLocalScopesCustomDebugInfo)
					return;
			}
			var info = VisualBasicHoistedLocals.Read(rootScope, body, PdbUtils.IsEndInclusive(OriginalPdbFileKind, GetCompiler(method)));
			if (info is not null)
				customDebugInfos.Add(info);
		}

		// The custom debug infos can't be read (eg. the COM reader failed): the ones that were added are removed
		static void RemoveAddedCustomDebugInfos(IList<PdbCustomDebugInfo> customDebugInfos, int count) {
			while (customDebugInfos.Count > count)
				customDebugInfos.RemoveAt(customDebugInfos.Count - 1);
		}

		// The language of the documents says which compiler it was: Roslyn writes Visual Basic's PDB files in another
		// way (GenerateVisualBasicStylePdb) and Microsoft's PDB converter (Pdb2Pdb) also checks the documents.
		// A reference to the Visual Basic runtime says nothing: the runtime can be embedded in a Visual Basic
		// assembly, and code in any language can use it.
		static Compiler CalculateCompiler(ModuleDef module, IEnumerable<PdbDocument> documents) {
			bool isCSharp = false;
			foreach (var document in documents) {
				if (document.Language == PdbDocumentConstants.LanguageVisualBasic)
					return Compiler.VisualBasic;
				isCSharp |= document.Language == PdbDocumentConstants.LanguageCSharp;
			}
			// No newer compiler can create such a file
			return isCSharp && module.IsClr1x ? Compiler.CSharp1 : Compiler.Other;
		}

		void AddSequencePoints(CilBody body, bool sorted, SymbolMethod method) {
			int instrIndex = 0;
			var sequencePoints = method.SequencePoints;
			int count = sequencePoints.Count;
			body.ReserveSequencePoints(count);
			// The sequence points of a method usually have the same document, so it's only looked up when it changes
			SymbolDocument? lastSymDoc = null;
			PdbDocument? lastDoc = null;
			for (int i = 0; i < count; i++) {
				var sp = sequencePoints[i];
				var instr = GetInstruction(body.Instructions, sorted, sp.Offset, ref instrIndex);
				if (instr is null)
					continue;
				// The F# compiler can write a visible and a hidden sequence point with the same offset, but an instruction only
				// has one. Debuggers need the visible one. If there are several visible ones, the last one is used.
				if (sp.Line == SequencePointConstants.HIDDEN_LINE && body.GetSequencePoint(instr) is { StartLine: not SequencePointConstants.HIDDEN_LINE })
					continue;
				var symDoc = sp.Document;
				if (lastDoc is null || symDoc != lastSymDoc) {
					lastDoc = AddDocument(symDoc);
					lastSymDoc = symDoc;
				}
				body.SetSequencePoint(instr, new SequencePoint(lastDoc, sp.Line, sp.Column, sp.EndLine, sp.EndColumn));
			}
		}

		// Bodies of different methods can be read at the same time, and the user can add or remove documents
		PdbDocument AddDocument(SymbolDocument symDoc) {
			theLock.Enter();
			try {
				return Add_NoLock(symDoc);
			}
			finally {
				theLock.Exit();
			}
		}

		struct CreateScopeState {
			public SymbolScope SymScope;
			public PdbScope PdbScope;
			public IList<SymbolScope> Children;
			public int ChildrenIndex;
		}

		PdbScope? CreateScope(ModuleDefMD module, GenericParamContext gpContext, CilBody body, bool sorted, SymbolScope? symScope, bool isEndInclusive) {
			if (symScope is null)
				return null;

			// Don't use recursive calls
			var stack = new Stack<CreateScopeState>();
			var state = new CreateScopeState() { SymScope = symScope };
			int endIsInclusiveValue = isEndInclusive ? 1 : 0;
recursive_call:
			int instrIndex = 0;
			state.PdbScope = new PdbScope() {
				Start = GetInstructionOrNext(body.Instructions, sorted, state.SymScope.StartOffset, ref instrIndex),
				End = GetInstructionOrNext(body.Instructions, sorted, GetExclusiveEndOffset(state.SymScope.EndOffset, endIsInclusiveValue), ref instrIndex),
			};
			state.PdbScope.HasNoInstructions = state.PdbScope.Start is null;
			var cdis = state.SymScope.CustomDebugInfos;
			int count = cdis.Count;
			for (int i = 0; i < count; i++)
				state.PdbScope.CustomDebugInfos.Add(cdis[i]);

			var locals = state.SymScope.Locals;
			count = locals.Count;
			for (int i = 0; i < count; i++) {
				var symLocal = locals[i];
				int localIndex = symLocal.Index;
				if (unchecked((uint)localIndex) >= (uint)body.Variables.Count) {
					// VB sometimes creates a PDB local without a metadata local
					continue;
				}
				var local = body.Variables[localIndex];
				var name = symLocal.Name;
				local.SetName(name);
				var attributes = symLocal.Attributes;
				local.SetAttributes(attributes);
				var pdbLocal = new PdbLocal(local, name, attributes);
				cdis = symLocal.CustomDebugInfos;
				int count2 = cdis.Count;
				for (int j = 0; j < count2; j++)
					pdbLocal.CustomDebugInfos.Add(cdis[j]);
				state.PdbScope.Variables.Add(pdbLocal);
			}

			var namespaces = state.SymScope.Namespaces;
			count = namespaces.Count;
			for (int i = 0; i < count; i++)
				state.PdbScope.Namespaces.Add(namespaces[i].Name);
			state.PdbScope.ImportScope = state.SymScope.ImportScope;

			var constants = state.SymScope.GetConstants(module, gpContext);
			for (int i = 0; i < constants.Count; i++) {
				var constant = constants[i];
				var type = constant.Type.RemovePinnedAndModifiers();
				if (type is not null) {
					// Fix a few values since they're stored as some other type in the PDB
					switch (type.ElementType) {
					case ElementType.Boolean:
						if (constant.Value is short b)
							constant.Value = b != 0;
						break;
					case ElementType.Char:
						if (constant.Value is ushort c)
							constant.Value = (char)c;
						break;
					case ElementType.I1:
						if (constant.Value is short i1)
							constant.Value = unchecked((sbyte)i1);
						break;
					case ElementType.U1:
						if (constant.Value is short u1)
							constant.Value = unchecked((byte)u1);
						break;
					case ElementType.I2:
					case ElementType.U2:
					case ElementType.I4:
					case ElementType.U4:
					case ElementType.I8:
					case ElementType.U8:
					case ElementType.R4:
					case ElementType.R8:
					case ElementType.Void:
					case ElementType.TypedByRef:
					// A native int's value is a number: 0 is 0 (eg. Roslyn's const nint x = 0)
					case ElementType.I:
					case ElementType.U:
						break;
					// A pointer constant has no value (like in a portable PDB), and null is stored as (int)0
					case ElementType.Ptr:
					case ElementType.ByRef:
					case ElementType.FnPtr:
						if (constant.Value is 0)
							constant.Value = null;
						break;
					case ElementType.ValueType:
						// Microsoft.DiaSymReader.Native returns a DateTime constant as a VT_DATE, whose 8 bytes are
						// the tick count (written by Roslyn). Our COM reader returns those bytes as a double.
						if (constant.Value is double r8 && IsSystemDateTime(((ValueTypeSig)type).TypeDefOrRef)) {
							long ticks = BitConverter.DoubleToInt64Bits(r8);
							if (unchecked((ulong)ticks) <= (ulong)DateTime.MaxValue.Ticks)
								constant.Value = new DateTime(ticks);
						}
						// An enum constant is stored like a constant of its underlying type. Only an enum in
						// this module is checked, an enum in another assembly would have to be resolved.
						else if (((ValueTypeSig)type).TypeDefOrRef is TypeDef enumType && enumType.IsEnum)
							constant.Value = FixWindowsPdbEnumValue(enumType, constant.Value);
						break;
					case ElementType.String:
						// Use the kind of the PDB that was read, PdbFileKind can be changed to write another kind
						if (OriginalPdbFileKind == PdbFileKind.WindowsPDB) {
							// "" is stored as null, and null is stored as (int)0
							if (constant.Value is 0)
								constant.Value = null;
							else
								constant.Value ??= string.Empty;
						}
						else
							Debug2.Assert(OriginalPdbFileKind is PdbFileKind.PortablePDB or PdbFileKind.EmbeddedPortablePDB);
						break;
					case ElementType.Object:
					case ElementType.Class:
					case ElementType.SZArray:
					case ElementType.Array:
					default:
						if (constant.Value is 0)
							constant.Value = null;
						break;
					case ElementType.GenericInst:
						var gis = (GenericInstSig)type;
						if (gis.GenericType is ValueTypeSig genericValueType) {
							// An enum that's nested in a generic type
							if (genericValueType.TypeDefOrRef is TypeDef genericEnumType && genericEnumType.IsEnum)
								constant.Value = FixWindowsPdbEnumValue(genericEnumType, constant.Value);
							break;
						}
						goto case ElementType.Class;
					case ElementType.Var:
					case ElementType.MVar:
						var gp = ((GenericSig)type).GenericParam;
						if (gp is not null) {
							if (gp.HasNotNullableValueTypeConstraint)
								break;
							if (gp.HasReferenceTypeConstraint)
								goto case ElementType.Class;
						}
						break;
					}
				}
				constant.IsOriginal = true;
				state.PdbScope.Constants.Add(constant);
			}

			// Here's the now somewhat obfuscated for loop
			state.ChildrenIndex = 0;
			state.Children = state.SymScope.Children;
do_return:
			if (state.ChildrenIndex < state.Children.Count) {
				var child = state.Children[state.ChildrenIndex];
				stack.Push(state);
				state = new CreateScopeState() { SymScope = child };
				goto recursive_call;
			}

			if (stack.Count == 0)
				return state.PdbScope;

			// Return from recursive call, and execute the last part of the for loop
			var newPdbScope = state.PdbScope;
			state = stack.Pop();
			state.PdbScope.Scopes.Add(newPdbScope);
			state.ChildrenIndex++;
			goto do_return;
		}

		static bool AreOffsetsSorted(IList<Instruction> instrs) {
			int count = instrs.Count;
			for (int i = 1; i < count; i++) {
				if (instrs[i - 1].Offset >= instrs[i].Offset)
					return false;
			}
			return true;
		}

		// No instruction has offset -1
		static int GetExclusiveEndOffset(int endOffset, int endIsInclusiveValue) =>
			endOffset == int.MaxValue ? -1 : endOffset + endIsInclusiveValue;

		// Gets the first instruction at or after the offset. An invalid scope can start inside of an instruction. The end is the
		// first instruction that isn't in the scope. Its offset can be inside of the scope's last instruction: the
		// end is inclusive in VB files, and old VB compilers write the offset of the last instruction (eg. a leave.s) and not
		// the offset of its last byte. Returns null if it's the end of the method.
		internal static Instruction? GetInstructionOrNext(IList<Instruction> instrs, bool sorted, int offset, ref int index) {
			var instr = GetInstruction(instrs, sorted, offset, ref index);
			if (instr is not null || offset < 0)
				return instr;
			uint endOffset = (uint)offset;
			int count = instrs.Count;
			if (sorted) {
				int lo = 0, hi = count - 1;
				while (lo <= hi) {
					int i = lo + (hi - lo) / 2;
					if (instrs[i].Offset < endOffset)
						lo = i + 1;
					else
						hi = i - 1;
				}
				return lo < count ? instrs[lo] : null;
			}
			for (int i = 0; i < count; i++) {
				var next = instrs[i];
				if (next.Offset > endOffset && (instr is null || next.Offset < instr.Offset))
					instr = next;
			}
			return instr;
		}

		static Instruction? GetInstruction(IList<Instruction> instrs, bool sorted, int offset, ref int index) {
			// No instruction has a negative offset
			if (offset < 0)
				return null;
			uint instrOffset = (uint)offset;
			// A body read from the file has sorted offsets, but a body from an IMethodDecrypter might not.
			// Use a binary search when they're sorted so a method with many scopes or out of order
			// sequence points doesn't scan the whole body for each one.
			if (sorted) {
				int lo = 0, hi = instrs.Count - 1;
				while (lo <= hi) {
					int i = lo + (hi - lo) / 2;
					var instr = instrs[i];
					if (instr.Offset == instrOffset)
						return instr;
					if (instrOffset < instr.Offset)
						hi = i - 1;
					else
						lo = i + 1;
				}
				return null;
			}

			// The offsets aren't sorted: check every instruction, starting with the last one that was found (the next
			// offset is usually after it), and then from the start
			int count = instrs.Count;
			if (unchecked((uint)index) >= (uint)count)
				index = 0;
			for (int n = 0, i = index; n < count; n++, i = i + 1 == count ? 0 : i + 1) {
				if (instrs[i].Offset == instrOffset) {
					index = i;
					return instrs[i];
				}
			}
			return null;
		}

		internal void InitializeCustomDebugInfos(MDToken token, GenericParamContext gpContext, IList<PdbCustomDebugInfo> result) {
			Debug2.Assert(token.Table != Table.Method, "Methods get initialized when reading the method bodies");
			var reader = this.reader;
			if (reader is null)
				return;
			int count = result.Count;
			try {
				reader.GetCustomDebugInfos(token.ToInt32(), gpContext, result);
			}
			catch (Exception ex) when (reader.IsReadError(ex)) {
				RemoveAddedCustomDebugInfos(result, count);
			}
		}

		internal void Dispose() => reader?.Dispose();

		internal bool IsReader(SymbolReader symbolReader) => ReferenceEquals(reader, symbolReader);

		// A Windows PDB stores a Boolean, Char, SByte or Byte constant as an Int16 or UInt16
		static object? FixWindowsPdbEnumValue(TypeDef enumType, object? value) =>
			FixWindowsPdbEnumValue(enumType.GetEnumUnderlyingType().RemovePinnedAndModifiers().GetElementType(), value);

		// A value that is too big for the type (an invalid PDB) is truncated
		internal static object? FixWindowsPdbEnumValue(ElementType underlyingType, object? value) {
			switch (underlyingType) {
			case ElementType.Boolean:
				if (value is short b)
					return b != 0;
				break;
			case ElementType.Char:
				if (value is ushort c)
					return (char)c;
				break;
			case ElementType.I1:
				if (value is short i1)
					return unchecked((sbyte)i1);
				break;
			case ElementType.U1:
				if (value is short u1)
					return unchecked((byte)u1);
				break;
			}
			return value;
		}

		static bool IsSystemDateTime(ITypeDefOrRef? tdr) =>
			tdr is not null && tdr.Name == "DateTime" && tdr.Namespace == "System" && tdr.DefinitionAssembly.IsCorLib();
	}

	enum Compiler {
		Other,
		VisualBasic,
		/// <summary>The C# compiler of .NET Framework 1.0 and 1.1</summary>
		CSharp1,
	}
}
