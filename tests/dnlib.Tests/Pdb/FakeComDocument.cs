// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.Dss;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// A document of the native PDB reader, for tests that also run on other OSes than Windows. It's a C++ file.
	/// </summary>
	sealed class FakeComDocument : ISymUnmanagedDocument {
		readonly string url;
		readonly Guid algorithm;
		readonly byte[] checkSum;

		public FakeComDocument(string url, Guid algorithm, byte[] checkSum) {
			this.url = url;
			this.algorithm = algorithm;
			this.checkSum = checkSum;
		}

		public void GetURL(uint cchUrl, out uint pcchUrl, char[]? szUrl) {
			pcchUrl = (uint)url.Length + 1;
			if (szUrl is not null)
				url.CopyTo(0, szUrl, 0, url.Length);
		}

		public void GetCheckSum(uint cData, out uint pcData, byte[]? data) {
			pcData = (uint)checkSum.Length;
			if (data is not null)
				checkSum.CopyTo(data, 0);
		}

		public void GetCheckSumAlgorithmId(out Guid pRetVal) => pRetVal = algorithm;
		public void GetDocumentType(out Guid pRetVal) => pRetVal = PdbDocumentConstants.DocumentTypeText;
		public void GetLanguage(out Guid pRetVal) => pRetVal = PdbDocumentConstants.LanguageCPlusPlus;
		public void GetLanguageVendor(out Guid pRetVal) => pRetVal = PdbDocumentConstants.LanguageVendorMicrosoft;
		public void FindClosestLine(uint line, out uint pRetVal) => throw new NotImplementedException();
		public void HasEmbeddedSource(out bool pRetVal) => pRetVal = false;

		public int GetSourceLength(out int pRetVal) {
			pRetVal = 0;
			return 0;
		}

		public int GetSourceRange(uint startLine, uint startColumn, uint endLine, uint endColumn, int cSourceBytes, out int pcSourceBytes, byte[]? source) => throw new NotImplementedException();
	}
}
