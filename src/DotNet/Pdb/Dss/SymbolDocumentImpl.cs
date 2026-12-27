// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet.Pdb.Symbols;

namespace dnlib.DotNet.Pdb.Dss {
	sealed class SymbolDocumentImpl : SymbolDocument {
		public ISymUnmanagedDocument SymUnmanagedDocument { get; }
		// The same document with a checksum, or SymUnmanagedDocument
		readonly ISymUnmanagedDocument checkSumDocument;

		public SymbolDocumentImpl(ISymUnmanagedDocument document)
			: this(document, document) {
		}

		public SymbolDocumentImpl(ISymUnmanagedDocument document, ISymUnmanagedDocument checkSumDocument) {
			SymUnmanagedDocument = document;
			this.checkSumDocument = checkSumDocument;
		}

		public override Guid CheckSumAlgorithmId {
			get {
				checkSumDocument.GetCheckSumAlgorithmId(out var guid);
				// The native reader doesn't know the type of the SHA-256 checksums that the C++ compiler writes, and the native
				// writer doesn't write a checksum without an algorithm
				if (guid == Guid.Empty) {
					checkSumDocument.GetCheckSum(0, out uint size, null);
					if (size == 32)
						return PdbDocumentConstants.HashSHA256;
				}
				return guid;
			}
		}

		public override Guid DocumentType {
			get {
				SymUnmanagedDocument.GetDocumentType(out var guid);
				return guid;
			}
		}

		public override Guid Language {
			get {
				SymUnmanagedDocument.GetLanguage(out var guid);
				return guid;
			}
		}

		public override Guid LanguageVendor {
			get {
				SymUnmanagedDocument.GetLanguageVendor(out var guid);
				return guid;
			}
		}

		public override string URL {
			get {
				SymUnmanagedDocument.GetURL(0, out uint count, null);
				var chars = new char[count];
				SymUnmanagedDocument.GetURL((uint)chars.Length, out _, chars);
				if (chars.Length == 0)
					return string.Empty;
				return new string(chars, 0, chars.Length - 1);
			}
		}

		public override byte[] CheckSum {
			get {
				checkSumDocument.GetCheckSum(0, out uint bufSize, null);
				var buffer = new byte[bufSize];
				checkSumDocument.GetCheckSum((uint)buffer.Length, out _, buffer);
				return buffer;
			}
		}

		byte[]? SourceCode {
			get {
				int hr = SymUnmanagedDocument.GetSourceLength(out int size);
				if (hr < 0)
					return null;
				if (size <= 0)
					return null;
				var sourceCode = new byte[size];
				hr = SymUnmanagedDocument.GetSourceRange(0, 0, int.MaxValue, int.MaxValue, size, out var bytesRead, sourceCode);
				if (hr < 0)
					return null;
				if (bytesRead <= 0)
					return null;
				if (bytesRead != sourceCode.Length)
					Array.Resize(ref sourceCode, bytesRead);
				return sourceCode;
			}
		}

		public override PdbCustomDebugInfo[] CustomDebugInfos {
			get {
				if (customDebugInfos is null) {
					var sourceCode = SourceCode;
					if (sourceCode is not null)
						customDebugInfos = [new PdbEmbeddedSourceCustomDebugInfo(sourceCode)];
					else
						customDebugInfos = Array2.Empty<PdbCustomDebugInfo>();
				}
				return customDebugInfos;
			}
		}
		PdbCustomDebugInfo[]? customDebugInfos;

		public override MDToken? MDToken => null;
	}
}
