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
		bool hasStream;
		bool hasModuleLanguage;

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
			// The native reader returns this if there's no document stream and the module has no language
			language = PdbDocumentConstants.LanguageCPlusPlus;
			languageVendor = PdbDocumentConstants.LanguageVendorMicrosoft;
		}

		/// <summary>
		/// Gets the info of a document that has the same stream. The arrays aren't copied.
		/// </summary>
		public void CopyInfoFrom(DbiDocument other) {
			hasStream = other.hasStream;
			language = other.language;
			languageVendor = other.languageVendor;
			documentType = other.documentType;
			checkSumAlgorithmId = other.checkSumAlgorithmId;
			checkSum = other.checkSum;
			SourceCode = other.SourceCode;
		}

		/// <summary>
		/// <c>true</c> if <see cref="SetModuleInfo"/> would use a checksum
		/// </summary>
		public bool NeedsCheckSum => !hasStream && checkSum.Length == 0;

		/// <summary>
		/// Updates the info of a document that has no stream: the C++ compiler writes no document streams, only a checksum
		/// in the file info of every module that uses the file. A module can use a file without having its checksum (eg. the
		/// source file of a precompiled header), so the first checksum is used.
		/// </summary>
		/// <param name="language">Language of the module or <c>null</c> if it's unknown</param>
		/// <param name="checkSumType">Type of the checksum (CV_SourceChksum_t)</param>
		/// <param name="checkSum">Checksum or an empty array if there's none</param>
		public void SetModuleInfo(Guid? language, byte checkSumType, byte[] checkSum) {
			if (hasStream)
				return;
			if (!hasModuleLanguage && language is Guid moduleLanguage) {
				this.language = moduleLanguage;
				hasModuleLanguage = true;
			}
			if (this.checkSum.Length == 0 && checkSum.Length != 0) {
				this.checkSum = checkSum;
				checkSumAlgorithmId = checkSumType switch {
					1 => HashMD5,
					2 => PdbDocumentConstants.HashSHA1,
					// The native reader returns an empty GUID, it doesn't know this type
					3 => PdbDocumentConstants.HashSHA256,
					_ => Guid.Empty,
				};
			}
		}
		static readonly Guid HashMD5 = new("406EA660-64CF-4C82-B6F0-42D48172A799");

		public void Read(ref DataReader reader) {
			hasStream = true;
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
