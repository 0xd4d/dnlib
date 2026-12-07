// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics.SymbolStore;

namespace dnlib.DotNet.Pdb.Dss {
	sealed class SymbolDocumentWriter : ISymbolDocumentWriter {
		public ISymUnmanagedDocumentWriter SymUnmanagedDocumentWriter { get; }
		public SymbolDocumentWriter(ISymUnmanagedDocumentWriter writer) => SymUnmanagedDocumentWriter = writer;
		public void SetCheckSum(Guid algorithmId, byte[]? checkSum) {
			if (checkSum is not null && checkSum.Length != 0 && algorithmId != Guid.Empty)
				SymUnmanagedDocumentWriter.SetCheckSum(algorithmId, (uint)checkSum.Length, checkSum);
		}
		public void SetSource(byte[] source) => SymUnmanagedDocumentWriter.SetSource((uint)source.Length, source);
	}
}
