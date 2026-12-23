// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.SymbolStore;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using dnlib.DotNet.Pdb.WindowsPdb;
using dnlib.DotNet.Writer;
using dnlib.IO;

namespace dnlib.DotNet.Pdb.Dss {
#if NETCOREAPP
	[SupportedOSPlatform("windows")]
#endif
	sealed class SymbolWriterImpl : SymbolWriter {
		readonly ISymUnmanagedWriter2 writer;
		readonly ISymUnmanagedAsyncMethodPropertiesWriter? asyncMethodWriter;
		readonly string pdbFileName;
		// The stream the COM writer writes to. It's a MemoryStream if userPdbStream is not null.
		readonly Stream pdbStream;
		// The user's stream if it can't be used directly
		readonly Stream? userPdbStream;
		readonly bool ownsStream;
		readonly bool isDeterministic;
		// The native writer uses its documents when it's closed but doesn't keep them alive, so they must not be
		// released (by the garbage collector) before the writer
		readonly List<ISymUnmanagedDocumentWriter> documents = [];
		StreamIStream? pdbIStream;
		bool closeCalled;

		public override bool IsDeterministic => isDeterministic;
		public override bool SupportsAsyncMethods => asyncMethodWriter is not null;

		public SymbolWriterImpl(ISymUnmanagedWriter2 writer, string pdbFileName, Stream pdbStream, PdbWriterOptions options, bool ownsStream) {
			this.writer = writer ?? throw new ArgumentNullException(nameof(writer));
			asyncMethodWriter = writer as ISymUnmanagedAsyncMethodPropertiesWriter;
			if (pdbStream is null)
				throw new ArgumentNullException(nameof(pdbStream));
			// The COM writer seeks, reads and writes. If the user's stream can't do that, write the
			// PDB to memory first.
			if (!ownsStream && !(pdbStream.CanSeek && pdbStream.CanRead && pdbStream.CanWrite)) {
				userPdbStream = pdbStream;
				pdbStream = new MemoryStream();
			}
			this.pdbStream = pdbStream;
			this.pdbFileName = pdbFileName;
			this.ownsStream = ownsStream;
			isDeterministic = (options & PdbWriterOptions.Deterministic) != 0 && writer is ISymUnmanagedWriter6;
		}

		public override void Close() {
			if (closeCalled)
				return;
			closeCalled = true;
			writer.Close();

			if (pdbIStream is not null) {
				// Leave the position at the end of the PDB
				pdbStream.Position = pdbIStream.BaseOffset + pdbIStream.Length;
				if (userPdbStream is not null) {
					((MemoryStream)pdbStream).WriteTo(userPdbStream);
					if (userPdbStream.CanSeek && userPdbStream.Length != userPdbStream.Position)
						userPdbStream.SetLength(userPdbStream.Position);
				}
			}
		}

		public override byte[]? GetPdbChecksum(ChecksumAlgorithm pdbChecksumAlgorithm) {
			if (!closeCalled || pdbIStream is null)
				return null;
			// The COM writer can't calculate it, so it's calculated from the file it wrote
			long length = pdbIStream.Length;
			if (length is <= 0 or > int.MaxValue)
				return null;
			var pdbData = new byte[(int)length];
			var oldPos = pdbStream.Position;
			try {
				pdbStream.Position = pdbIStream.BaseOffset;
				int offset = 0;
				while (offset < pdbData.Length) {
					int read = pdbStream.Read(pdbData, offset, pdbData.Length - offset);
					if (read <= 0)
						return null;
					offset += read;
				}
			}
			finally {
				pdbStream.Position = oldPos;
			}
			return PdbChecksumValidator.TryComputeWindowsPdbChecksum(ByteArrayDataReaderFactory.CreateReader(pdbData), pdbChecksumAlgorithm);
		}

		public override void CloseMethod() => writer.CloseMethod();
		public override void CloseScope(int endOffset) => writer.CloseScope(unchecked((uint)endOffset));

		public override void DefineAsyncStepInfo(uint[] yieldOffsets, uint[] breakpointOffset, uint[] breakpointMethod) {
			if (asyncMethodWriter is null)
				throw new InvalidOperationException();
			if (yieldOffsets.Length != breakpointOffset.Length || yieldOffsets.Length != breakpointMethod.Length)
				throw new ArgumentException("The arrays must have the same length", nameof(breakpointOffset));
			asyncMethodWriter.DefineAsyncStepInfo((uint)yieldOffsets.Length, yieldOffsets, breakpointOffset, breakpointMethod);
		}

		public override void DefineCatchHandlerILOffset(uint catchHandlerOffset) {
			if (asyncMethodWriter is null)
				throw new InvalidOperationException();
			asyncMethodWriter.DefineCatchHandlerILOffset(catchHandlerOffset);
		}

		public override void DefineConstant(string? name, object value, uint sigToken) {
			// A DateTime constant is a VT_DATE with the tick count (not an OLE Automation date: the marshaler's VT_DATE)
			if (value is DateTime dateTime)
				((ISymUnmanagedWriter2Variant)writer).DefineConstant2(name, new VariantStructure(VT_DATE, dateTime.Ticks), sigToken);
			// A char is a VT_UI2, which is what the marshalers of .NET and .NET Framework make of it. Mono's marshaler
			// throws an InvalidCastException.
			else if (value is char c)
				((ISymUnmanagedWriter2Variant)writer).DefineConstant2(name, new VariantStructure(VT_UI2, c), sigToken);
			else
				writer.DefineConstant2(name, value, sigToken);
		}
		const ushort VT_DATE = 7;
		const ushort VT_UI2 = 18;

		public override ISymbolDocumentWriter? DefineDocument(string? url, Guid language, Guid languageVendor, Guid documentType) {
			writer.DefineDocument(url, ref language, ref languageVendor, ref documentType, out var unDocWriter);
			if (unDocWriter is null)
				return null;
			documents.Add(unDocWriter);
			return new SymbolDocumentWriter(unDocWriter);
		}

		public override void DefineKickoffMethod(uint kickoffMethod) {
			if (asyncMethodWriter is null)
				throw new InvalidOperationException();
			asyncMethodWriter.DefineKickoffMethod(kickoffMethod);
		}

		public override void DefineSequencePoints(ISymbolDocumentWriter document, uint arraySize, int[] offsets, int[] lines, int[] columns, int[] endLines, int[] endColumns) {
			if (document is not SymbolDocumentWriter doc)
				throw new ArgumentException("document isn't a non-null SymbolDocumentWriter instance");
			writer.DefineSequencePoints(doc.SymUnmanagedDocumentWriter, arraySize, offsets, lines, columns, endLines, endColumns);
		}

		public override void OpenMethod(MDToken method) => writer.OpenMethod(method.Raw);

		public override int OpenScope(int startOffset) {
			writer.OpenScope((uint)startOffset, out uint result);
			// It's the scope's ID, .NET Framework's diasymreader.dll can return any value
			return unchecked((int)result);
		}

		public override void SetSymAttribute(MDToken parent, string name, byte[] data) => writer.SetSymAttribute(parent.Raw, name, (uint)data.Length, data);
		public override void SetUserEntryPoint(MDToken entryMethod) => writer.SetUserEntryPoint(entryMethod.Raw);
		public override void UsingNamespace(string fullName) => writer.UsingNamespace(fullName);

		public override unsafe bool GetDebugInfo(ChecksumAlgorithm pdbChecksumAlgorithm, ref uint pdbAge, out Guid guid, out uint stamp, out IMAGE_DEBUG_DIRECTORY pIDD, out byte[]? codeViewData) {
			pIDD = default;
			codeViewData = null;

			if (isDeterministic) {
				((ISymUnmanagedWriter3)writer).Commit();
				var oldPos = pdbStream.Position;
				pdbStream.Position = pdbIStream!.BaseOffset;
				var checksumBytes = Hasher.Hash(pdbChecksumAlgorithm, pdbStream, pdbIStream.Length);
				pdbStream.Position = oldPos;
				if (writer is ISymUnmanagedWriter8 writer8) {
					RoslynContentIdProvider.GetContentId(checksumBytes, out guid, out stamp);
					writer8.UpdateSignature(guid, stamp, pdbAge);
					return true;
				}
				else if (writer is ISymUnmanagedWriter7 writer7) {
					fixed (byte* p = checksumBytes)
						writer7.UpdateSignatureByHashingContent(new IntPtr(p), (uint)checksumBytes.Length);
				}
			}

			writer.GetDebugInfo(out pIDD, 0, out uint size, null);
			codeViewData = new byte[size];
			writer.GetDebugInfo(out pIDD, size, out size, codeViewData);

			if (writer is IPdbWriter comPdbWriter) {
				var guidBytes = new byte[16];
				Array.Copy(codeViewData, 4, guidBytes, 0, 16);
				guid = new Guid(guidBytes);
				comPdbWriter.GetSignatureAge(out stamp, out uint age);
				Debug2.Assert(age == pdbAge);
				pdbAge = age;
				return true;
			}

			Debug.Fail($"COM PDB writer doesn't impl {nameof(IPdbWriter)}");
			guid = default;
			stamp = 0;
			return false;
		}

		public override void DefineLocalVariable(string name, uint attributes, uint sigToken, uint addrKind, uint addr1, uint addr2, uint addr3, uint startOffset, uint endOffset) =>
			writer.DefineLocalVariable2(name, attributes, sigToken, addrKind, addr1, addr2, addr3, startOffset, endOffset);

		public override void Initialize(Metadata metadata) {
			// The PDB is written at the stream's current position. The COM writer must see an empty
			// stream or it tries to read the old data as a PDB, so any old data after the position
			// is removed. It would also be hashed and left in unused pages.
			pdbIStream = StreamIStream.CreateEmpty(pdbStream);
			if (isDeterministic)
				((ISymUnmanagedWriter6)writer).InitializeDeterministic(new MDEmitter(metadata), pdbIStream);
			else
				writer.Initialize(new MDEmitter(metadata), pdbFileName, pdbIStream, true);
		}

		public override unsafe void SetSourceServerData(byte[] data) {
			if (data is null)
				return;
			if (writer is ISymUnmanagedWriter8 writer8) {
				fixed (void* p = data)
					writer8.SetSourceServerData(new IntPtr(p), (uint)data.Length);
			}
		}

		public override unsafe void SetSourceLinkData(byte[] data) {
			if (data is null)
				return;
			if (writer is ISymUnmanagedWriter8 writer8) {
				fixed (void* p = data)
					writer8.SetSourceLinkData(new IntPtr(p), (uint)data.Length);
			}
		}

		public override void Dispose() {
			try {
				Marshal.FinalReleaseComObject(writer);
				GC.KeepAlive(documents);
			}
			finally {
				if (ownsStream)
					pdbStream.Dispose();
			}
		}
	}
}
