// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb.Symbols;
using dnlib.DotNet.Pdb.WindowsPdb;
using dnlib.IO;

namespace dnlib.DotNet.Pdb.Dss {
#if NETCOREAPP
	[SupportedOSPlatform("windows")]
#endif
	sealed class SymbolReaderImpl : SymbolReader {
		ISymUnmanagedReader reader;
		object[] objsToKeepAlive;

		const int E_FAIL = unchecked((int)0x80004005);

		public SymbolReaderImpl(ISymUnmanagedReader reader, object[] objsToKeepAlive) {
			this.reader = reader ?? throw new ArgumentNullException(nameof(reader));
			this.objsToKeepAlive = objsToKeepAlive ?? throw new ArgumentNullException(nameof(objsToKeepAlive));
		}

		~SymbolReaderImpl() => Dispose(false);

		public override PdbFileKind PdbFileKind => PdbFileKind.WindowsPDB;

		internal override bool IsReadError(Exception ex) => IsComReaderError(ex);

		/// <summary>
		/// <c>true</c> if the COM reader failed: a failing HRESULT is thrown as a <see cref="COMException"/> or as the
		/// exception the runtime maps it to (eg. E_INVALIDARG is an <see cref="ArgumentException"/>, E_OUTOFMEMORY an
		/// <see cref="OutOfMemoryException"/>), and a native exception (eg. of a corrupt PDB file) as an
		/// <see cref="SEHException"/>. It's an <see cref="OverflowException"/> if it returned an invalid array size.
		/// </summary>
		internal static bool IsComReaderError(Exception ex) =>
			ex is ExternalException or ArgumentException or OutOfMemoryException or NotImplementedException or
			InvalidCastException or OverflowException or System.IO.IOException;

		public override int UserEntryPoint {
			get {
				int hr = reader.GetUserEntryPoint(out uint token);
				if (hr == E_FAIL)
					token = 0;
				else
					Marshal.ThrowExceptionForHR(hr);
				return unchecked((int)token);
			}
		}

		public override IList<SymbolDocument> Documents {
			get {
				if (documents is null) {
					reader.GetDocuments(0, out uint numDocs, null);
					var unDocs = new ISymUnmanagedDocument[numDocs];
					reader.GetDocuments((uint)unDocs.Length, out numDocs, unDocs);
					var docs = new SymbolDocumentImpl[numDocs];
					for (uint i = 0; i < numDocs; i++)
						docs[i] = new SymbolDocumentImpl(unDocs[i]);
					AddCheckSums(docs);
					documents = docs;
				}
				return documents;
			}
		}
		volatile SymbolDocument[]? documents;

		// C++/CLI documents that got a checksum from a sequence point's document, by URL
		Dictionary<string, SymbolDocumentImpl>? checkSumDocuments;

		// The C++ compiler writes no document streams, and the native reader's documents don't have the checksum of such a
		// document. Only the documents of the sequence points have it, so all methods must be read to find them. The native
		// reader has a method that returns the methods of a document but it's very slow.
		void AddCheckSums(SymbolDocumentImpl[] docs) {
			// Only C++/CLI files have C++ documents. Many documents of other compilers have no checksum at all.
			if (!Array.Exists(docs, a => a.Language == PdbDocumentConstants.LanguageCPlusPlus && a.CheckSum.Length == 0))
				return;
			var indexes = new Dictionary<string, int>(StringComparer.Ordinal);
			for (int i = 0; i < docs.Length; i++) {
				var url = docs[i].URL;
				if (docs[i].CheckSum.Length == 0 && !indexes.ContainsKey(url))
					indexes.Add(url, i);
			}
			var result = new Dictionary<string, SymbolDocumentImpl>(StringComparer.Ordinal);
			var checkedDocs = new HashSet<ISymUnmanagedDocument>();
			for (uint rid = 1; rid <= methodCount; rid++) {
				try {
					if (reader.GetMethodByVersion(new MDToken(Table.Method, rid).Raw, 1, out var unMethod) < 0 || unMethod is null)
						continue;
					foreach (var sequencePoint in new SymbolMethodImpl(this, unMethod).SequencePoints) {
						var doc = (SymbolDocumentImpl)sequencePoint.Document;
						if (!checkedDocs.Add(doc.SymUnmanagedDocument) || doc.CheckSum.Length == 0)
							continue;
						// The first checksum is used if modules have different ones, like in the managed reader
						var url = doc.URL;
						if (indexes.TryGetValue(url, out int index) && !result.ContainsKey(url))
							result.Add(url, docs[index] = new SymbolDocumentImpl(docs[index].SymUnmanagedDocument, doc.SymUnmanagedDocument));
					}
				}
				catch (Exception ex) when (IsComReaderError(ex)) {
					// Only this method can't be read
				}
			}
			checkSumDocuments = result;
		}

		/// <summary>
		/// Gets the document of a sequence point. If it's a C++/CLI document, it's the one in <see cref="Documents"/>: some
		/// modules don't have its checksum, and the documents wouldn't be equal.
		/// </summary>
		internal SymbolDocumentImpl GetDocument(ISymUnmanagedDocument document) {
			var result = new SymbolDocumentImpl(document);
			return checkSumDocuments is not null && checkSumDocuments.TryGetValue(result.URL, out var doc) ? doc : result;
		}

		public override void Initialize(ModuleDef module) =>
			methodCount = module is ModuleDefMD moduleMD ? moduleMD.Metadata.TablesStream.MethodTable.Rows : 0;
		uint methodCount;

		public override SymbolMethod? GetMethod(MethodDef method, int version) {
			int hr = reader.GetMethodByVersion(PdbUtils.GetOriginalToken(method).Raw, version, out var unMethod);
			if (hr == E_FAIL)
				return null;
			Marshal.ThrowExceptionForHR(hr);
			return unMethod is null ? null : new SymbolMethodImpl(this, unMethod);
		}

		internal bool TryGetCustomDebugInfos(SymbolMethodImpl symMethod, MethodDef method, CilBody? body, bool canReadOtherBodies, IList<PdbCustomDebugInfo> result) {
			var asyncMethod = PseudoCustomDebugInfoFactory.TryCreateAsyncMethod(PdbUtils.GetOriginalModule(method), method, body, symMethod.AsyncKickoffMethod, symMethod.AsyncStepInfos!, symMethod.AsyncCatchHandlerILOffset, canReadOtherBodies, out bool needsOtherBody);
			if (needsOtherBody)
				return false;
			if (asyncMethod is not null)
				result.Add(asyncMethod);

			const string CDI_NAME = "MD2";
			reader.GetSymAttribute(PdbUtils.GetOriginalToken(method).Raw, CDI_NAME, 0, out uint bufSize, null);
			if (bufSize == 0)
				return true;
			var cdiData = new byte[bufSize];
			reader.GetSymAttribute(PdbUtils.GetOriginalToken(method).Raw, CDI_NAME, (uint)cdiData.Length, out _, cdiData);
			PdbCustomDebugInfoReader.Read(method, body, result, cdiData);
			return true;
		}

		public override void GetCustomDebugInfos(int token, GenericParamContext gpContext, IList<PdbCustomDebugInfo> result) {
			if (token == 0x00000001)
				GetCustomDebugInfos_ModuleDef(result);
		}

		void GetCustomDebugInfos_ModuleDef(IList<PdbCustomDebugInfo> result) {
			var sourceLinkData = GetSourceLinkData();
			if (sourceLinkData is not null)
				result.Add(new PdbSourceLinkCustomDebugInfo(sourceLinkData));
			var sourceServerData = GetSourceServerData();
			if (sourceServerData is not null)
				result.Add(new PdbSourceServerCustomDebugInfo(sourceServerData));
		}

		byte[]? GetSourceLinkData() {
			if (reader is ISymUnmanagedReader4 reader4) {
				// It returns data that it owns. The data is freed once its Destroy() method is called
				Debug2.Assert(reader is ISymUnmanagedDispose);
				// Despite its name, it seems to only return source link data, and not source server data
				if (reader4.GetSourceServerData(out var srcLinkData, out int sizeData) == 0) {
					if (sizeData == 0)
						return Array2.Empty<byte>();
					var data = new byte[sizeData];
					Marshal.Copy(srcLinkData, data, 0, data.Length);
					return data;
				}
			}
			return null;
		}

		byte[]? GetSourceServerData() {
			if (reader is ISymUnmanagedSourceServerModule srcSrvModule) {
				var srcSrvData = IntPtr.Zero;
				try {
					// This method only returns source server data, not source link data
					if (srcSrvModule.GetSourceServerData(out int sizeData, out srcSrvData) == 0) {
						if (sizeData == 0)
							return Array2.Empty<byte>();
						var data = new byte[sizeData];
						Marshal.Copy(srcSrvData, data, 0, data.Length);
						return data;
					}
				}
				finally {
					if (srcSrvData != IntPtr.Zero)
						Marshal.FreeCoTaskMem(srcSrvData);
				}
			}
			return null;
		}

		public override void Dispose() {
			Dispose(true);
			GC.SuppressFinalize(this);
		}

		void Dispose(bool disposing) {
			if (disposing)
				(reader as ISymUnmanagedDispose)?.Destroy();
			else {
				// The runtime may already have released the COM reader's runtime callable wrapper when
				// the finalizer runs (finalizers run in any order). Using it then throws, and an
				// exception on the finalizer thread kills the process.
				try {
					(reader as ISymUnmanagedDispose)?.Destroy();
				}
				catch {
				}
			}
			var o = objsToKeepAlive;
			if (o is not null) {
				foreach (var obj in o)
					(obj as IDisposable)?.Dispose();
			}
			reader = null!;
			objsToKeepAlive = null!;
		}

		public bool MatchesModule(Guid pdbId, uint stamp, uint age, DataReader pdbData) {
			if (reader is ISymUnmanagedReader4 reader4) {
				int hr = reader4.MatchesModule(pdbId, stamp, age, out bool result);
				if (hr < 0)
					return false;
				return result;
			}

			// diasymreader.dll of .NET Framework has no ISymUnmanagedReader4 and no other method that checks the
			// PDB, so compare the GUID and age in the PDB info stream like the managed reader. If they can't be
			// read, the PDB is used.
			if (PdbChecksumValidator.TryGetWindowsPdbGuidAndAge(pdbData, out var pdbGuid, out uint pdbAge))
				return pdbGuid == pdbId && pdbAge == age;
			return true;
		}
	}
}
