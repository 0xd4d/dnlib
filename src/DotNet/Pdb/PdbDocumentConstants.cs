// dnlib: See LICENSE.txt for more info

using System;

namespace dnlib.DotNet.Pdb {
	/// <summary>
	/// PDB document constants
	/// </summary>
	public static class PdbDocumentConstants {
#pragma warning disable 1591 // Missing XML comment for publicly visible type or member
		public static readonly Guid LanguageCSharp = new("3F5162F8-07C6-11D3-9053-00C04FA302A1");
		public static readonly Guid LanguageVisualBasic = new("3A12D0B8-C26C-11D0-B442-00A0244A1DD2");
		public static readonly Guid LanguageCPlusPlus = new("3A12D0B7-C26C-11D0-B442-00A0244A1DD2");
		public static readonly Guid LanguageFSharp = new("AB4F38C9-B6E6-43BA-BE3B-58080B2CCCE3");
		public static readonly Guid LanguageC = new("63A08714-FC37-11D2-904C-00C04FA302A1");
		public static readonly Guid LanguagePascal = new("AF046CD2-D0E1-11D2-977C-00A0C9B4D50C");
		public static readonly Guid LanguageCobol = new("AF046CD1-D0E1-11D2-977C-00A0C9B4D50C");
		public static readonly Guid LanguageIL = new("AF046CD3-D0E1-11D2-977C-00A0C9B4D50C");
		public static readonly Guid LanguageJava = new("3A12D0B4-C26C-11D0-B442-00A0244A1DD2");
		public static readonly Guid LanguageJScript = new("3A12D0B6-C26C-11D0-B442-00A0244A1DD2");

		public static readonly Guid HashMD5 = new("406EA660-64CF-4C82-B6F0-42D48172A799");
		public static readonly Guid HashSHA1 = new("FF1816EC-AA5E-4D10-87F7-6F4963833460");
		public static readonly Guid HashSHA256 = new("8829D00F-11B8-4213-878B-770E8597AC16");
		public static readonly Guid HashSHA384 = new("D99CFEB1-8C43-444A-8A6C-B61269D2A0BF");
		public static readonly Guid HashSHA512 = new("EF2D1AFC-6550-46D6-B14B-D70AFE9A5566");

		public static readonly Guid LanguageVendorMicrosoft = new("994B45C4-E6E9-11D2-903F-00C04FA302A1");

		public static readonly Guid DocumentTypeText = new("5A869D0B-6611-11D3-BD2A-0000F80849BD");
#pragma warning restore 1591 // Missing XML comment for publicly visible type or member
	}
}
