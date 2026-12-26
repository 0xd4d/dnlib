// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics;
using System.Diagnostics.SymbolStore;
using dnlib.DotNet.Pdb.Symbols;
using dnlib.IO;

namespace dnlib.DotNet.Pdb.Managed {
	sealed class DbiDocument : SymbolDocument {
		readonly string url;
		Guid language;
		Guid languageVendor;
		Guid documentType;
		Guid checkSumAlgorithmId;
		byte[] checkSum = Array2.Empty<byte>();

		public override string URL => url;
		public override Guid Language => language;
		public override Guid LanguageVendor => languageVendor;
		public override Guid DocumentType => documentType;
		public override Guid CheckSumAlgorithmId => checkSumAlgorithmId;
		public override byte[] CheckSum => checkSum;
		byte[]? SourceCode { get; set; }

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

		public DbiDocument(string url) {
			this.url = url;
			documentType = SymDocumentType.Text;
			// The C++ compiler writes no document info, and the native reader returns this if there's none
			language = PdbDocumentConstants.LanguageCPlusPlus;
			languageVendor = PdbDocumentConstants.LanguageVendorMicrosoft;
		}

		/// <summary>
		/// Gets the info of a document that has the same stream. The arrays aren't copied.
		/// </summary>
		public void CopyInfoFrom(DbiDocument other) {
			language = other.language;
			languageVendor = other.languageVendor;
			documentType = other.documentType;
			checkSumAlgorithmId = other.checkSumAlgorithmId;
			checkSum = other.checkSum;
			SourceCode = other.SourceCode;
		}

		public void Read(ref DataReader reader) {
			reader.Position = 0;
			language = reader.ReadGuid();
			languageVendor = reader.ReadGuid();
			documentType = reader.ReadGuid();
			checkSumAlgorithmId = reader.ReadGuid();
			int checkSumLen = reader.ReadInt32();
			int sourceLen = reader.ReadInt32();
			checkSum = reader.ReadBytes(checkSumLen);
			SourceCode = sourceLen == 0 ? null : reader.ReadBytes(sourceLen);
			Debug2.AssertInput(reader.BytesLeft == 0);
		}
	}
}
