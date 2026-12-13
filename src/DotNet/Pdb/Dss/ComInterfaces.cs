// dnlib: See LICENSE.txt for more info

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

// Dss = Diagnostics Symbol Store = http://msdn.microsoft.com/en-us/library/ms404519.aspx
namespace dnlib.DotNet.Pdb.Dss {
	[ComVisible(true),
	ComImport,
	Guid("969708D2-05E5-4861-A3B0-96E473CDF63F"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedDispose {
		[PreserveSig]
		int Destroy();
	}

	[ComVisible(true),
	ComImport,
	Guid("997DD0CC-A76F-4c82-8D79-EA87559D27AD"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedSourceServerModule {
		[PreserveSig]
		int GetSourceServerData(out int pDataByteCount, out IntPtr ppData);
	}

	[ComVisible(true),
	ComImport,
	Guid("B4CE6286-2A6B-3712-A3B7-1EE1DAD467B5"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedReader {
		void GetDocument([In, MarshalAs(UnmanagedType.LPWStr)] string url, [In] Guid language, [In] Guid languageVendor, [In] Guid documentType, [Out] out ISymUnmanagedDocument pRetVal);
		void GetDocuments([In] uint cDocs, [Out] out uint pcDocs, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] ISymUnmanagedDocument[]? pDocs);
		[PreserveSig]
		int GetUserEntryPoint([Out] out uint pToken);
		void GetMethod([In] uint token, [Out] out ISymUnmanagedMethod retVal);
		[PreserveSig]
		int GetMethodByVersion([In] uint token, [In] int version, [Out] out ISymUnmanagedMethod pRetVal);
		void GetVariables([In] uint parent, [In] uint cVars, [Out] out uint pcVars, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] ISymUnmanagedVariable[]? pVars);
		void GetGlobalVariables([In] uint cVars, [Out] out uint pcVars, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] ISymUnmanagedVariable[]? pVars);
		void GetMethodFromDocumentPosition([In] ISymUnmanagedDocument document, [In] uint line, [In] uint column, [Out] out ISymUnmanagedMethod pRetVal);
		void GetSymAttribute([In] uint parent, [In, MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint cBuffer, [Out] out uint pcBuffer, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[]? buffer);
		void GetNamespaces([In] uint cNameSpaces, [Out] out uint pcNameSpaces, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] ISymUnmanagedNamespace[]? namespaces);
		[PreserveSig]
		int Initialize([In, MarshalAs(UnmanagedType.IUnknown)] object importer, [In, MarshalAs(UnmanagedType.LPWStr)] string? filename, [In, MarshalAs(UnmanagedType.LPWStr)] string? searchPath, [In] IStream pIStream);
		void UpdateSymbolStore([In, MarshalAs(UnmanagedType.LPWStr)] string filename, [In] IStream pIStream);
		void ReplaceSymbolStore([In, MarshalAs(UnmanagedType.LPWStr)] string filename, [In] IStream pIStream);
		void GetSymbolStoreFileName([In] uint cchName, [Out] out uint pcchName, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] char[]? szName);
		void GetMethodsFromDocumentPosition([In] ISymUnmanagedDocument document, [In] uint line, [In] uint column, [In] uint cMethod, [Out] out uint pcMethod, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 3)] ISymUnmanagedMethod[]? pRetVal);
		void GetDocumentVersion([In] ISymUnmanagedDocument pDoc, [Out] out int version, [Out][MarshalAs(UnmanagedType.Bool)] out bool pbCurrent);
		void GetMethodVersion([In] ISymUnmanagedMethod pMethod, [Out] out int version);
	}

	[ComVisible(true),
	ComImport,
	Guid("A09E53B2-2A57-4cca-8F63-B84F7C35D4AA"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedReader2 : ISymUnmanagedReader {
		void _VtblGap1_17();
		void GetMethodByVersionPreRemap(uint token, uint version, [MarshalAs(UnmanagedType.Interface)] out ISymUnmanagedMethod pRetVal);
		void GetSymAttributePreRemap(uint parent, [In, MarshalAs(UnmanagedType.LPWStr)] string name, uint cBuffer, out uint pcBuffer, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[]? buffer);
		void GetMethodsInDocument(ISymUnmanagedDocument document, uint bufferLength, out uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)][In][Out] ISymUnmanagedMethod[]? methods);
	}

	[ComVisible(true),
	ComImport,
	Guid("6151CAD9-E1EE-437A-A808-F64838C0D046"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedReader3 : ISymUnmanagedReader2 {
		void _VtblGap1_20();
		void GetSymAttributeByVersion(uint token, uint version, [MarshalAs(UnmanagedType.LPWStr)] string name, uint cBuffer, out uint pcBuffer, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 3)] byte[]? buffer);
		void GetSymAttributeByVersionPreRemap(int methodToken, int version, [MarshalAs(UnmanagedType.LPWStr)] string name, int cBuffer, out int pcBuffer, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 3)] byte[]? buffer);
	}

	[ComVisible(true),
	ComImport,
	Guid("E65C58B7-2948-434D-8A6D-481740A00C16"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedReader4 : ISymUnmanagedReader3 {
		void _VtblGap1_22();
		[PreserveSig]
		int MatchesModule(Guid guid, uint stamp, uint age, [MarshalAs(UnmanagedType.Bool)] out bool result);
		void GetPortableDebugMetadata(out IntPtr pMetadata, out uint pcMetadata);
		[PreserveSig]
		int GetSourceServerData(out IntPtr data, out int pcData);
	}

	[ComVisible(true),
	ComImport,
	Guid("6576C987-7E8D-4298-A6E1-6F9783165F07"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedReader5 : ISymUnmanagedReader4 {
		void _VtblGap1_25();
		void GetPortableDebugMetadataByVersion(uint version, out IntPtr pMetadata, out uint pcMetadata);
	}

	[ComVisible(true),
	ComImport,
	Guid("40DE4037-7C81-3E1E-B022-AE1ABFF2CA08"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedDocument {
		void GetURL([In] uint cchUrl, [Out] out uint pcchUrl, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] char[]? szUrl);
		void GetDocumentType([Out] out Guid pRetVal);
		void GetLanguage([Out] out Guid pRetVal);
		void GetLanguageVendor([Out] out Guid pRetVal);
		void GetCheckSumAlgorithmId([Out] out Guid pRetVal);
		void GetCheckSum([In] uint cData, [Out] out uint pcData, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] byte[]? data);
		void FindClosestLine([In] uint line, [Out] out uint pRetVal);
		void HasEmbeddedSource([Out][MarshalAs(UnmanagedType.Bool)] out bool pRetVal);
		[PreserveSig]
		int GetSourceLength([Out] out int pRetVal);
		[PreserveSig]
		int GetSourceRange([In] uint startLine, [In] uint startColumn, [In] uint endLine, [In] uint endColumn, [In] int cSourceBytes, [Out] out int pcSourceBytes, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 4)] byte[]? source);
	}

	[ComVisible(true),
	ComImport,
	Guid("B62B923C-B500-3158-A543-24F307A8B7E1"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedMethod {
		void GetToken([Out] out uint pToken);
		[PreserveSig]
		int GetSequencePointCount([Out] out uint pRetVal);
		void GetRootScope([Out] out ISymUnmanagedScope pRetVal);
		void GetScopeFromOffset([In] uint offset, [Out] out ISymUnmanagedScope pRetVal);
		void GetOffset([In] ISymUnmanagedDocument document, [In] uint line, [In] uint column, [Out] out uint pRetVal);
		void GetRanges([In] ISymUnmanagedDocument document, [In] uint line, [In] uint column, [In] uint cRanges, [Out] out uint pcRanges, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 3)] int[]? ranges);
		void GetParameters([In] uint cParams, [Out] out uint pcParams, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] ISymUnmanagedVariable[]? parameters);
		void GetNamespace([Out] out ISymUnmanagedNamespace pRetVal);
		void GetSourceStartEnd([In, MarshalAs(UnmanagedType.LPArray)] ISymUnmanagedDocument[/*2*/] docs, [In, MarshalAs(UnmanagedType.LPArray)] int[/*2*/] lines, [In, MarshalAs(UnmanagedType.LPArray)] int[/*2*/] columns, [Out][MarshalAs(UnmanagedType.Bool)] out bool pRetVal);
		[PreserveSig]
		int GetSequencePoints([In] uint cPoints, [Out] out uint pcPoints, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] int[]? offsets, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] ISymUnmanagedDocument[]? documents, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] int[]? lines, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] int[]? columns, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] int[]? endLines, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] int[]? endColumns);
	}

	[ComVisible(true),
	ComImport,
	Guid("5DA320C8-9C2C-4E5A-B823-027E0677B359"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedMethod2 : ISymUnmanagedMethod {
		void _VtblGap1_10();
		void GetLocalSignatureToken(out uint token);
	}

	[ComVisible(true),
	ComImport,
	Guid("B20D55B3-532E-4906-87E7-25BD5734ABD2"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedAsyncMethod {
		[return: MarshalAs(UnmanagedType.Bool)]
		bool IsAsyncMethod();
		uint GetKickoffMethod();
		[return: MarshalAs(UnmanagedType.Bool)]
		bool HasCatchHandlerILOffset();
		uint GetCatchHandlerILOffset();
		uint GetAsyncStepInfoCount();
		void GetAsyncStepInfo([In] uint cStepInfo, [Out] out uint pcStepInfo, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] uint[]? yieldOffsets, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] uint[]? breakpointOffset, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] uint[]? breakpointMethod);
	}

	[ComVisible(true),
	ComImport,
	Guid("9F60EEBE-2D9A-3F7C-BF58-80BC991C60BB"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedVariable {
		void GetName([In] uint cchName, [Out] out uint pcchName, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] char[]? szName);
		void GetAttributes([Out] out uint pRetVal);
		void GetSignature([In] uint cSig, [Out] out uint pcSig, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] byte[]? sig);
		void GetAddressKind([Out] out uint pRetVal);
		void GetAddressField1([Out] out uint pRetVal);
		void GetAddressField2([Out] out uint pRetVal);
		void GetAddressField3([Out] out uint pRetVal);
		void GetStartOffset([Out] out uint pRetVal);
		void GetEndOffset([Out] out uint pRetVal);
	}

	[ComVisible(true),
	ComImport,
	Guid("0DFF7289-54F8-11D3-BD28-0000F80849BD"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedNamespace {
		void GetName([In] uint cchName, [Out] out uint pcchName, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] char[]? szName);
		void GetNamespaces([In] uint cNameSpaces, [Out] out uint pcNameSpaces, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] ISymUnmanagedNamespace[]? namespaces);
		void GetVariables([In] uint cVars, [Out] out uint pcVars, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] ISymUnmanagedVariable[]? pVars);
	}

	[ComVisible(true),
	ComImport,
	Guid("68005D0F-B8E0-3B01-84D5-A11A94154942"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedScope {
		void GetMethod([Out] out ISymUnmanagedMethod pRetVal);
		void GetParent([Out] out ISymUnmanagedScope pRetVal);
		void GetChildren([In] uint cChildren, [Out] out uint pcChildren, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] ISymUnmanagedScope[]? children);
		void GetStartOffset([Out] out uint pRetVal);
		void GetEndOffset([Out] out uint pRetVal);
		void GetLocalCount([Out] out uint pRetVal);
		void GetLocals([In] uint cLocals, [Out] out uint pcLocals, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] ISymUnmanagedVariable[]? locals);
		void GetNamespaces([In] uint cNameSpaces, [Out] out uint pcNameSpaces, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] ISymUnmanagedNamespace[]? namespaces);
	}

	[ComVisible(true),
	ComImport,
	Guid("AE932FBA-3FD8-4dba-8232-30A2309B02DB"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedScope2 : ISymUnmanagedScope {
#pragma warning disable 0108
		void GetMethod([Out] out ISymUnmanagedMethod pRetVal);
		void GetParent([Out] out ISymUnmanagedScope pRetVal);
		void GetChildren([In] uint cChildren, [Out] out uint pcChildren, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] ISymUnmanagedScope[]? children);
		void GetStartOffset([Out] out uint pRetVal);
		void GetEndOffset([Out] out uint pRetVal);
		void GetLocalCount([Out] out uint pRetVal);
		void GetLocals([In] uint cLocals, [Out] out uint pcLocals, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] ISymUnmanagedVariable[]? locals);
		void GetNamespaces([In] uint cNameSpaces, [Out] out uint pcNameSpaces, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] ISymUnmanagedNamespace[]? namespaces);
#pragma warning restore 0108

		uint GetConstantCount();
		void GetConstants([In] uint cConstants, [Out] out uint pcConstants, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] ISymUnmanagedConstant[]? constants);
	}

	[ComVisible(true),
	ComImport,
	Guid("48B25ED8-5BAD-41bc-9CEE-CD62FABC74E9"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedConstant {
		void GetName([In] uint cchName, [Out] out uint pcchName, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] char[]? szName);
		// pValue is a VARIANT*, see SymbolScopeImpl.GetValue()
		[PreserveSig]
		int GetValue([In] IntPtr pValue);
		[PreserveSig]
		int GetSignature([In] uint cSig, [Out] out uint pcSig, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] byte[]? sig);
	}

	[ComVisible(true),
	ComImport,
	Guid("7DAC8207-D3AE-4C75-9B67-92801A497D44"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	unsafe interface IMetaDataImport {
		[PreserveSig]
		void CloseEnum(IntPtr hEnum);
		void CountEnum(IntPtr hEnum, out uint pulCount);
		void ResetEnum(IntPtr hEnum, uint ulPos);
		void EnumTypeDefs(ref IntPtr phEnum, [MarshalAs(UnmanagedType.LPArray)] uint[] rTypeDefs, uint cMax, out uint pcTypeDefs);
		void EnumInterfaceImpls(ref IntPtr phEnum, uint td, [MarshalAs(UnmanagedType.LPArray)] uint[] rImpls, uint cMax, out uint pcImpls);
		void EnumTypeRefs(ref IntPtr phEnum, [MarshalAs(UnmanagedType.LPArray)] uint[] rTypeRefs, uint cMax, out uint pcTypeRefs);
		void FindTypeDefByName([In, MarshalAs(UnmanagedType.LPWStr)] string szTypeDef, [In] uint tkEnclosingClass, [Out] out uint ptd);
		void GetScopeProps([Out] IntPtr szName, [In] uint cchName, [Out] out uint pchName, [Out] out Guid pmvid);
		void GetModuleFromScope([Out] out uint pmd);
		void GetTypeDefProps([In] uint td, [In] ushort* szTypeDef, [In] uint cchTypeDef, [Out] uint* pchTypeDef, [Out] uint* pdwTypeDefFlags, [Out] uint* ptkExtends);
		void GetInterfaceImplProps([In] uint iiImpl, [Out] out uint pClass, [Out] out uint ptkIface);
		void GetTypeRefProps([In] uint tr, [Out] uint* ptkResolutionScope, [Out] ushort* szName, [In] uint cchName, [Out] uint* pchName);
		void ResolveTypeRef(uint tr, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppIScope, out uint ptd);
		void EnumMembers([In, Out] ref IntPtr phEnum, [In] uint cl, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rMembers, [In] uint cMax, [Out] out uint pcTokens);
		void EnumMembersWithName([In, Out] ref IntPtr phEnum, [In] uint cl, [In][MarshalAs(UnmanagedType.LPWStr)] string szName, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rMembers, [In] uint cMax, [Out] out uint pcTokens);
		void EnumMethods([In, Out] ref IntPtr phEnum, [In] uint cl, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rMethods, [In] uint cMax, [Out] out uint pcTokens);
		void EnumMethodsWithName([In, Out] ref IntPtr phEnum, [In] uint cl, [In][MarshalAs(UnmanagedType.LPWStr)] string szName, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rMethods, [In] uint cMax, [Out] out uint pcTokens);
		void EnumFields([In, Out] ref IntPtr phEnum, [In] uint cl, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rFields, [In] uint cMax, [Out] out uint pcTokens);
		void EnumFieldsWithName([In, Out] ref IntPtr phEnum, [In] uint cl, [In][MarshalAs(UnmanagedType.LPWStr)] string szName, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rFields, [In] uint cMax, [Out] out uint pcTokens);
		void EnumParams([In, Out] ref IntPtr phEnum, [In] uint mb, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rParams, [In] uint cMax, [Out] out uint pcTokens);
		void EnumMemberRefs([In, Out] ref IntPtr phEnum, [In] uint tkParent, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rMemberRefs, [In] uint cMax, [Out] out uint pcTokens);
		void EnumMethodImpls([In, Out] ref IntPtr phEnum, [In] uint td, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rMethodBody, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rMethodDecl, [In] uint cMax, [Out] out uint pcTokens);
		void EnumPermissionSets([In, Out] ref IntPtr phEnum, [In] uint tk, [In] uint dwActions, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rPermission, [In] uint cMax, [Out] out uint pcTokens);
		void FindMember([In] uint td, [In][MarshalAs(UnmanagedType.LPWStr)] string szName, [In] IntPtr pvSigBlob, [In] uint cbSigBlob, [Out] out uint pmb);
		void FindMethod([In] uint td, [In][MarshalAs(UnmanagedType.LPWStr)] string szName, [In] IntPtr pvSigBlob, [In] uint cbSigBlob, [Out] out uint pmb);
		void FindField([In] uint td, [In][MarshalAs(UnmanagedType.LPWStr)] string szName, [In] IntPtr pvSigBlob, [In] uint cbSigBlob, [Out] out uint pmb);
		void FindMemberRef([In] uint td, [In][MarshalAs(UnmanagedType.LPWStr)] string szName, [In] IntPtr pvSigBlob, [In] uint cbSigBlob, [Out] out uint pmr);
		void GetMethodProps(uint mb, uint* pClass, [In] ushort* szMethod, uint cchMethod, uint* pchMethod, uint* pdwAttr, [Out] IntPtr* ppvSigBlob, [Out] uint* pcbSigBlob, [Out] uint* pulCodeRVA, [Out] uint* pdwImplFlags);
		void GetMemberRefProps([In] uint mr, [Out] out uint ptk, [Out] IntPtr szMember, [In] uint cchMember, [Out] out uint pchMember, [Out] out IntPtr ppvSigBlob, [Out] out uint pbSig);
		void EnumProperties([In, Out] ref IntPtr phEnum, [In] uint td, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rProperties, [In] uint cMax, [Out] out uint pcProperties);
		void EnumEvents([In, Out] ref IntPtr phEnum, [In] uint td, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rEvents, [In] uint cMax, [Out] out uint pcEvents);
		void GetEventProps([In] uint ev, [Out] out uint pClass, IntPtr szEvent, [In] uint cchEvent, [Out] out uint pchEvent, [Out] out uint pdwEventFlags, [Out] out uint ptkEventType, [Out] out uint pmdAddOn, [Out] out uint pmdRemoveOn, [Out] out uint pmdFire, [In, Out][MarshalAs(UnmanagedType.LPArray)] uint[] rmdOtherMethod, [In] uint cMax, [Out] out uint pcOtherMethod);
		void EnumMethodSemantics([In, Out] ref IntPtr phEnum, [In] uint mb, [In, Out][MarshalAs(UnmanagedType.LPArray)] uint[] rEventProp, [In] uint cMax, [Out] out uint pcEventProp);
		void GetMethodSemantics([In] uint mb, [In] uint tkEventProp, [Out] out uint pdwSemanticsFlags);
		void GetClassLayout([In] uint td, [Out] out uint pdwPackSize, IntPtr rFieldOffset, [In] uint cMax, [Out] out uint pcFieldOffset, [Out] out uint pulClassSize);
		void GetFieldMarshal([In] uint tk, [Out] out IntPtr ppvNativeType, [Out] out uint pcbNativeType);
		void GetRVA(uint tk, out uint pulCodeRVA, out uint pdwImplFlags);
		void GetPermissionSetProps([In] uint pm, [Out] out uint pdwAction, [Out] out IntPtr ppvPermission, [Out] out uint pcbPermission);
		void GetSigFromToken([In] uint mdSig, [Out] byte** ppvSig, [Out] uint* pcbSig);
		void GetModuleRefProps([In] uint mur, [Out] IntPtr szName, [In] uint cchName, [Out] out uint pchName);
		void EnumModuleRefs([In, Out] ref IntPtr phEnum, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rModuleRefs, [In] uint cmax, [Out] out uint pcModuleRefs);
		void GetTypeSpecFromToken([In] uint typespec, [Out] out IntPtr ppvSig, [Out] out uint pcbSig);
		void GetNameFromToken([In] uint tk, [Out] out IntPtr pszUtf8NamePtr);
		void EnumUnresolvedMethods([In, Out] ref IntPtr phEnum, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rMethods, [In] uint cMax, [Out] out uint pcTokens);
		void GetUserString([In] uint stk, [Out] IntPtr szString, [In] uint cchString, [Out] out uint pchString);
		void GetPinvokeMap([In] uint tk, [Out] out uint pdwMappingFlags, [Out] IntPtr szImportName, [In] uint cchImportName, [Out] out uint pchImportName, [Out] out uint pmrImportDLL);
		void EnumSignatures([In, Out] ref IntPtr phEnum, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rSignatures, [In] uint cmax, [Out] out uint pcSignatures);
		void EnumTypeSpecs([In, Out] ref IntPtr phEnum, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rTypeSpecs, [In] uint cmax, [Out] out uint pcTypeSpecs);
		void EnumUserStrings([In, Out] ref IntPtr phEnum, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rStrings, [In] uint cmax, [Out] out uint pcStrings);
		void GetParamForMethodIndex([In] uint md, [In] uint ulParamSeq, [Out] out uint ppd);
		void EnumCustomAttributes([In, Out] ref IntPtr phEnum, [In] uint tk, [In] uint tkType, [Out][MarshalAs(UnmanagedType.LPArray)] uint[] rCustomAttributes, [In] uint cMax, [Out] out uint pcCustomAttributes);
		void GetCustomAttributeProps([In] uint cv, [Out] out uint ptkObj, [Out] out uint ptkType, [Out] out IntPtr ppBlob, [Out] out uint pcbSize);
		void FindTypeRef([In] uint tkResolutionScope, [In][MarshalAs(UnmanagedType.LPWStr)] string szName, [Out] out uint ptr);
		void GetMemberProps(uint mb, out uint pClass, IntPtr szMember, uint cchMember, out uint pchMember, out uint pdwAttr, [Out] out IntPtr ppvSigBlob, [Out] out uint pcbSigBlob, [Out] out uint pulCodeRVA, [Out] out uint pdwImplFlags, [Out] out uint pdwCPlusTypeFlag, [Out] out IntPtr ppValue, [Out] out uint pcchValue);
		void GetFieldProps(uint mb, out uint pClass, IntPtr szField, uint cchField, out uint pchField, out uint pdwAttr, [Out] out IntPtr ppvSigBlob, [Out] out uint pcbSigBlob, [Out] out uint pdwCPlusTypeFlag, [Out] out IntPtr ppValue, [Out] out uint pcchValue);
		void GetPropertyProps([In] uint prop, [Out] out uint pClass, [Out] IntPtr szProperty, [In] uint cchProperty, [Out] out uint pchProperty, [Out] out uint pdwPropFlags, [Out] out IntPtr ppvSig, [Out] out uint pbSig, [Out] out uint pdwCPlusTypeFlag, [Out] out IntPtr ppDefaultValue, [Out] out uint pcchDefaultValue, [Out] out uint pmdSetter, [Out] out uint pmdGetter, [In, Out][MarshalAs(UnmanagedType.LPArray)] uint[] rmdOtherMethod, [In] uint cMax, [Out] out uint pcOtherMethod);
		void GetParamProps([In] uint tk, [Out] out uint pmd, [Out] out uint pulSequence, [Out] IntPtr szName, uint cchName, [Out] out uint pchName, [Out] out uint pdwAttr, [Out] out uint pdwCPlusTypeFlag, [Out] out IntPtr ppValue, [Out] out uint pcchValue);
		void GetCustomAttributeByName([In] uint tkObj, [In][MarshalAs(UnmanagedType.LPWStr)] string szName, [Out] out IntPtr ppData, [Out] out uint pcbData);
		[PreserveSig]
		[return: MarshalAs(UnmanagedType.Bool)]
		bool IsValidToken([In] uint tk);
		void GetNestedClassProps([In] uint tdNestedClass, [Out] uint* ptdEnclosingClass);
		void GetNativeCallConvFromSig([In] IntPtr pvSig, [In] uint cbSig, [Out] out uint pCallConv);
		void IsGlobal([In] uint pd, [Out] out int pbGlobal);
	}

	[ComVisible(true),
	ComImport,
	Guid("BA3FEE4C-ECB9-4E41-83B7-183FA41CD859"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface IMetaDataEmit {
		void SetModuleProps([In][MarshalAs(UnmanagedType.LPWStr)] string szName);
		void Save([In][MarshalAs(UnmanagedType.LPWStr)] string szFile, [In] uint dwSaveFlags);
		void SaveToStream([In] IStream pIStream, [In] uint dwSaveFlags);
		void GetSaveSize([In] int fSave, [Out] out uint pdwSaveSize);
		void DefineTypeDef([In][MarshalAs(UnmanagedType.LPWStr)] string szTypeDef, [In] uint dwTypeDefFlags, [In] uint tkExtends, [In][MarshalAs(UnmanagedType.LPArray)] uint[] rtkImplements, [Out] out uint ptd);
		void DefineNestedType([In][MarshalAs(UnmanagedType.LPWStr)] string szTypeDef, [In] uint dwTypeDefFlags, [In] uint tkExtends, [In][MarshalAs(UnmanagedType.LPArray)] uint[] rtkImplements, [In] uint tdEncloser, [Out] out uint ptd);
		void SetHandler([In, MarshalAs(UnmanagedType.IUnknown)] object pUnk);
		void DefineMethod(uint td, [MarshalAs(UnmanagedType.LPWStr)] string szName, uint dwMethodFlags, [In] IntPtr pvSigBlob, [In] uint cbSigBlob, uint ulCodeRVA, uint dwImplFlags, out uint pmd);
		void DefineMethodImpl([In] uint td, [In] uint tkBody, [In] uint tkDecl);
		void DefineTypeRefByName([In] uint tkResolutionScope, [In][MarshalAs(UnmanagedType.LPWStr)] string szName, [Out] out uint ptr);
		void DefineImportType([In] IntPtr pAssemImport, [In] IntPtr pbHashValue, [In] uint cbHashValue, [In] IMetaDataImport pImport, [In] uint tdImport, [In] IntPtr pAssemEmit, [Out] out uint ptr);
		void DefineMemberRef([In] uint tkImport, [In][MarshalAs(UnmanagedType.LPWStr)] string szName, [In] IntPtr pvSigBlob, [In] uint cbSigBlob, [Out] out uint pmr);
		void DefineImportMember([In] IntPtr pAssemImport, [In] IntPtr pbHashValue, [In] uint cbHashValue, [In] IMetaDataImport pImport, [In] uint mbMember, [In] IntPtr pAssemEmit, [In] uint tkParent, [Out] out uint pmr);
		void DefineEvent([In] uint td, [In][MarshalAs(UnmanagedType.LPWStr)] string szEvent, [In] uint dwEventFlags, [In] uint tkEventType, [In] uint mdAddOn, [In] uint mdRemoveOn, [In] uint mdFire, [In][MarshalAs(UnmanagedType.LPArray)] uint[] rmdOtherMethods, [Out] out uint pmdEvent);
		void SetClassLayout([In] uint td, [In] uint dwPackSize, [In] IntPtr rFieldOffsets, [In] uint ulClassSize);
		void DeleteClassLayout([In] uint td);
		void SetFieldMarshal([In] uint tk, [In] IntPtr pvNativeType, [In] uint cbNativeType);
		void DeleteFieldMarshal([In] uint tk);
		void DefinePermissionSet([In] uint tk, [In] uint dwAction, [In] IntPtr pvPermission, [In] uint cbPermission, [Out] out uint ppm);
		void SetRVA([In] uint md, [In] uint ulRVA);
		void GetTokenFromSig([In] IntPtr pvSig, [In] uint cbSig, [Out] out uint pmsig);
		void DefineModuleRef([In][MarshalAs(UnmanagedType.LPWStr)] string szName, [Out] out uint pmur);
		void SetParent([In] uint mr, [In] uint tk);
		void GetTokenFromTypeSpec([In] IntPtr pvSig, [In] uint cbSig, [Out] out uint ptypespec);
		void SaveToMemory(IntPtr pbData, [In] uint cbData);
		void DefineUserString([In][MarshalAs(UnmanagedType.LPWStr)] string szString, [In] uint cchString, [Out] out uint pstk);
		void DeleteToken([In] uint tkObj);
		void SetMethodProps([In] uint md, [In] uint dwMethodFlags, [In] uint ulCodeRVA, [In] uint dwImplFlags);
		void SetTypeDefProps([In] uint td, [In] uint dwTypeDefFlags, [In] uint tkExtends, [In][MarshalAs(UnmanagedType.LPArray)] uint[] rtkImplements);
		void SetEventProps([In] uint ev, [In] uint dwEventFlags, [In] uint tkEventType, [In] uint mdAddOn, [In] uint mdRemoveOn, [In] uint mdFire, [In][MarshalAs(UnmanagedType.LPArray)] uint[] rmdOtherMethods);
		void SetPermissionSetProps([In] uint tk, [In] uint dwAction, [In] IntPtr pvPermission, [In] uint cbPermission, [Out] out uint ppm);
		void DefinePinvokeMap([In] uint tk, [In] uint dwMappingFlags, [In][MarshalAs(UnmanagedType.LPWStr)] string szImportName, [In] uint mrImportDLL);
		void SetPinvokeMap([In] uint tk, [In] uint dwMappingFlags, [In][MarshalAs(UnmanagedType.LPWStr)] string szImportName, [In] uint mrImportDLL);
		void DeletePinvokeMap([In] uint tk);
		void DefineCustomAttribute([In] uint tkOwner, [In] uint tkCtor, [In] IntPtr pCustomAttribute, [In] uint cbCustomAttribute, [Out] out uint pcv);
		void SetCustomAttributeValue([In] uint pcv, [In] IntPtr pCustomAttribute, [In] uint cbCustomAttribute);
		void DefineField(uint td, [MarshalAs(UnmanagedType.LPWStr)] string szName, uint dwFieldFlags, [In] IntPtr pvSigBlob, [In] uint cbSigBlob, [In] uint dwCPlusTypeFlag, [In] IntPtr pValue, [In] uint cchValue, [Out] out uint pmd);
		void DefineProperty([In] uint td, [In][MarshalAs(UnmanagedType.LPWStr)] string szProperty, [In] uint dwPropFlags, [In] IntPtr pvSig, [In] uint cbSig, [In] uint dwCPlusTypeFlag, [In] IntPtr pValue, [In] uint cchValue, [In] uint mdSetter, [In] uint mdGetter, [In][MarshalAs(UnmanagedType.LPArray)] uint[] rmdOtherMethods, [Out] out uint pmdProp);
		void DefineParam([In] uint md, [In] uint ulParamSeq, [In][MarshalAs(UnmanagedType.LPWStr)] string szName, [In] uint dwParamFlags, [In] uint dwCPlusTypeFlag, [In] IntPtr pValue, [In] uint cchValue, [Out] out uint ppd);
		void SetFieldProps([In] uint fd, [In] uint dwFieldFlags, [In] uint dwCPlusTypeFlag, [In] IntPtr pValue, [In] uint cchValue);
		void SetPropertyProps([In] uint pr, [In] uint dwPropFlags, [In] uint dwCPlusTypeFlag, [In] IntPtr pValue, [In] uint cchValue, [In] uint mdSetter, [In] uint mdGetter, [In][MarshalAs(UnmanagedType.LPArray)] uint[] rmdOtherMethods);
		void SetParamProps([In] uint pd, [In][MarshalAs(UnmanagedType.LPWStr)] string szName, [In] uint dwParamFlags, [In] uint dwCPlusTypeFlag, [In] IntPtr pValue, [In] uint cchValue);
		void DefineSecurityAttributeSet([In] uint tkObj, [In] IntPtr rSecAttrs, [In] uint cSecAttrs, [Out] out uint pulErrorAttr);
		void ApplyEditAndContinue([In, MarshalAs(UnmanagedType.IUnknown)] object pImport);
		void TranslateSigWithScope([In] IntPtr pAssemImport, [In] IntPtr pbHashValue, [In] uint cbHashValue, [In] IMetaDataImport import, [In] IntPtr pbSigBlob, [In] uint cbSigBlob, [In] IntPtr pAssemEmit, [In] IMetaDataEmit emit, [Out] IntPtr pvTranslatedSig, uint cbTranslatedSigMax, [Out] out uint pcbTranslatedSig);
		void SetMethodImplFlags([In] uint md, uint dwImplFlags);
		void SetFieldRVA([In] uint fd, [In] uint ulRVA);
		void Merge([In] IMetaDataImport pImport, [In] IntPtr pHostMapToken, [In, MarshalAs(UnmanagedType.IUnknown)] object pHandler);
		void MergeEnd();
	}

	[ComVisible(true),
	ComImport,
	Guid("ED14AA72-78E2-4884-84E2-334293AE5214"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedWriter {
		void DefineDocument([In][MarshalAs(UnmanagedType.LPWStr)] string? url, [In] ref Guid language, [In] ref Guid languageVendor, [In] ref Guid documentType, [Out] out ISymUnmanagedDocumentWriter pRetVal);
		void SetUserEntryPoint([In] uint entryMethod);
		void OpenMethod([In] uint method);
		void CloseMethod();
		void OpenScope([In] uint startOffset, [Out] out uint pRetVal);
		void CloseScope([In] uint endOffset);
		void SetScopeRange([In] uint scopeID, [In] uint startOffset, [In] uint endOffset);
		void DefineLocalVariable([In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint attributes, [In] uint cSig, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] signature, [In] uint addrKind, [In] uint addr1, [In] uint addr2, [In] uint addr3, [In] uint startOffset, [In] uint endOffset);
		void DefineParameter([In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint attributes, [In] uint sequence, [In] uint addrKind, [In] uint addr1, [In] uint addr2, [In] uint addr3);
		void DefineField([In] uint parent, [In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint attributes, [In] uint cSig, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 3)] byte[] signature, [In] uint addrKind, [In] uint addr1, [In] uint addr2, [In] uint addr3);
		void DefineGlobalVariable([In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint attributes, [In] uint cSig, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] signature, [In] uint addrKind, [In] uint addr1, [In] uint addr2, [In] uint addr3);
		void Close();
		void SetSymAttribute([In] uint parent, [In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint cData, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] data);
		void OpenNamespace([In][MarshalAs(UnmanagedType.LPWStr)] string name);
		void CloseNamespace();
		void UsingNamespace([In][MarshalAs(UnmanagedType.LPWStr)] string fullName);
		void SetMethodSourceRange([In] ISymUnmanagedDocumentWriter startDoc, [In] uint startLine, [In] uint startColumn, [In] ISymUnmanagedDocumentWriter endDoc, [In] uint endLine, [In] uint endColumn);
		void Initialize([In] IntPtr emitter, [In][MarshalAs(UnmanagedType.LPWStr)] string filename, [In] IStream pIStream, [In][MarshalAs(UnmanagedType.Bool)] bool fFullBuild);
		void GetDebugInfo([Out] out IMAGE_DEBUG_DIRECTORY pIDD, [In] uint cData, [Out] out uint pcData, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] byte[]? data);
		void DefineSequencePoints([In] ISymUnmanagedDocumentWriter document, [In] uint spCount, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] offsets, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] lines, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] columns, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] endLines, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] endColumns);
		void RemapToken([In] uint oldToken, [In] uint newToken);
		void Initialize2([In, MarshalAs(UnmanagedType.IUnknown)] object emitter, [In][MarshalAs(UnmanagedType.LPWStr)] string tempfilename, [In] IStream pIStream, [In][MarshalAs(UnmanagedType.Bool)] bool fFullBuild, [In][MarshalAs(UnmanagedType.LPWStr)] string finalfilename);
		void DefineConstant([In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] object value, [In] uint cSig, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] signature);
		void Abort();
	}

	[ComVisible(true),
	ComImport,
	Guid("0B97726E-9E6D-4F05-9A26-424022093CAA"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedWriter2 {
		void DefineDocument([In][MarshalAs(UnmanagedType.LPWStr)] string? url, [In] ref Guid language, [In] ref Guid languageVendor, [In] ref Guid documentType, [Out] out ISymUnmanagedDocumentWriter pRetVal);
		void SetUserEntryPoint([In] uint entryMethod);
		void OpenMethod([In] uint method);
		void CloseMethod();
		void OpenScope([In] uint startOffset, [Out] out uint pRetVal);
		void CloseScope([In] uint endOffset);
		void SetScopeRange([In] uint scopeID, [In] uint startOffset, [In] uint endOffset);
		void DefineLocalVariable([In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint attributes, [In] uint cSig, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] signature, [In] uint addrKind, [In] uint addr1, [In] uint addr2, [In] uint addr3, [In] uint startOffset, [In] uint endOffset);
		void DefineParameter([In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint attributes, [In] uint sequence, [In] uint addrKind, [In] uint addr1, [In] uint addr2, [In] uint addr3);
		void DefineField([In] uint parent, [In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint attributes, [In] uint cSig, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 3)] byte[] signature, [In] uint addrKind, [In] uint addr1, [In] uint addr2, [In] uint addr3);
		void DefineGlobalVariable([In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint attributes, [In] uint cSig, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] signature, [In] uint addrKind, [In] uint addr1, [In] uint addr2, [In] uint addr3);
		void Close();
		void SetSymAttribute([In] uint parent, [In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint cData, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] data);
		void OpenNamespace([In][MarshalAs(UnmanagedType.LPWStr)] string name);
		void CloseNamespace();
		void UsingNamespace([In][MarshalAs(UnmanagedType.LPWStr)] string fullName);
		void SetMethodSourceRange([In] ISymUnmanagedDocumentWriter startDoc, [In] uint startLine, [In] uint startColumn, [In] ISymUnmanagedDocumentWriter endDoc, [In] uint endLine, [In] uint endColumn);
		void Initialize([In, MarshalAs(UnmanagedType.IUnknown)] object emitter, [In][MarshalAs(UnmanagedType.LPWStr)] string filename, [In] IStream pIStream, [In][MarshalAs(UnmanagedType.Bool)] bool fFullBuild);
		void GetDebugInfo([Out] out IMAGE_DEBUG_DIRECTORY pIDD, [In] uint cData, [Out] out uint pcData, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] byte[]? data);
		void DefineSequencePoints([In] ISymUnmanagedDocumentWriter document, [In] uint spCount, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] offsets, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] lines, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] columns, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] endLines, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] endColumns);
		void RemapToken([In] uint oldToken, [In] uint newToken);
		void Initialize2([In, MarshalAs(UnmanagedType.IUnknown)] object emitter, [In][MarshalAs(UnmanagedType.LPWStr)] string tempfilename, [In] IStream pIStream, [In][MarshalAs(UnmanagedType.Bool)] bool fFullBuild, [In][MarshalAs(UnmanagedType.LPWStr)] string finalfilename);
		void DefineConstant([In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] object value, [In] uint cSig, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] signature);
		void Abort();
		void DefineLocalVariable2([In, MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint attributes, [In] uint sigToken, [In] uint addrKind, [In] uint addr1, [In] uint addr2, [In] uint addr3, [In] uint startOffset, [In] uint endOffset);
		void DefineGlobalVariable2([In, MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint attributes, [In] uint sigToken, [In] uint addrKind, [In] uint addr1, [In] uint addr2, [In] uint addr3);
		void DefineConstant2([In, MarshalAs(UnmanagedType.LPWStr)] string? name, [In] object value, [In] uint sigToken);
	}

	// ISymUnmanagedWriter2 (the same IID) with a DefineConstant2() that takes the VARIANT as a struct. The marshaler converts a
	// DateTime to a VT_DATE with an OLE Automation date, but a DateTime constant in a Windows PDB is a VT_DATE whose 8 bytes
	// are the tick count (the VB compiler and Roslyn write it like this, and the readers read it like this).
	[ComVisible(true),
	ComImport,
	Guid("0B97726E-9E6D-4F05-9A26-424022093CAA"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedWriter2Variant {
		void DefineDocument([In][MarshalAs(UnmanagedType.LPWStr)] string? url, [In] ref Guid language, [In] ref Guid languageVendor, [In] ref Guid documentType, [Out] out ISymUnmanagedDocumentWriter pRetVal);
		void SetUserEntryPoint([In] uint entryMethod);
		void OpenMethod([In] uint method);
		void CloseMethod();
		void OpenScope([In] uint startOffset, [Out] out uint pRetVal);
		void CloseScope([In] uint endOffset);
		void SetScopeRange([In] uint scopeID, [In] uint startOffset, [In] uint endOffset);
		void DefineLocalVariable([In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint attributes, [In] uint cSig, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] signature, [In] uint addrKind, [In] uint addr1, [In] uint addr2, [In] uint addr3, [In] uint startOffset, [In] uint endOffset);
		void DefineParameter([In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint attributes, [In] uint sequence, [In] uint addrKind, [In] uint addr1, [In] uint addr2, [In] uint addr3);
		void DefineField([In] uint parent, [In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint attributes, [In] uint cSig, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 3)] byte[] signature, [In] uint addrKind, [In] uint addr1, [In] uint addr2, [In] uint addr3);
		void DefineGlobalVariable([In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint attributes, [In] uint cSig, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] signature, [In] uint addrKind, [In] uint addr1, [In] uint addr2, [In] uint addr3);
		void Close();
		void SetSymAttribute([In] uint parent, [In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint cData, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] data);
		void OpenNamespace([In][MarshalAs(UnmanagedType.LPWStr)] string name);
		void CloseNamespace();
		void UsingNamespace([In][MarshalAs(UnmanagedType.LPWStr)] string fullName);
		void SetMethodSourceRange([In] ISymUnmanagedDocumentWriter startDoc, [In] uint startLine, [In] uint startColumn, [In] ISymUnmanagedDocumentWriter endDoc, [In] uint endLine, [In] uint endColumn);
		void Initialize([In, MarshalAs(UnmanagedType.IUnknown)] object emitter, [In][MarshalAs(UnmanagedType.LPWStr)] string filename, [In] IStream pIStream, [In][MarshalAs(UnmanagedType.Bool)] bool fFullBuild);
		void GetDebugInfo([Out] out IMAGE_DEBUG_DIRECTORY pIDD, [In] uint cData, [Out] out uint pcData, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] byte[]? data);
		void DefineSequencePoints([In] ISymUnmanagedDocumentWriter document, [In] uint spCount, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] offsets, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] lines, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] columns, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] endLines, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] endColumns);
		void RemapToken([In] uint oldToken, [In] uint newToken);
		void Initialize2([In, MarshalAs(UnmanagedType.IUnknown)] object emitter, [In][MarshalAs(UnmanagedType.LPWStr)] string tempfilename, [In] IStream pIStream, [In][MarshalAs(UnmanagedType.Bool)] bool fFullBuild, [In][MarshalAs(UnmanagedType.LPWStr)] string finalfilename);
		void DefineConstant([In][MarshalAs(UnmanagedType.LPWStr)] string name, [In] object value, [In] uint cSig, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] signature);
		void Abort();
		void DefineLocalVariable2([In, MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint attributes, [In] uint sigToken, [In] uint addrKind, [In] uint addr1, [In] uint addr2, [In] uint addr3, [In] uint startOffset, [In] uint endOffset);
		void DefineGlobalVariable2([In, MarshalAs(UnmanagedType.LPWStr)] string name, [In] uint attributes, [In] uint sigToken, [In] uint addrKind, [In] uint addr1, [In] uint addr2, [In] uint addr3);
		void DefineConstant2([In, MarshalAs(UnmanagedType.LPWStr)] string? name, [In] VariantStructure value, [In] uint sigToken);
	}

	// A VARIANT: the type at offset 0 and the data at offset 8. It's 16 bytes in a 32-bit process and 24 bytes in a
	// 64-bit process (the size of 2 pointers after the first 8 bytes).
	[StructLayout(LayoutKind.Explicit)]
	struct VariantStructure {
		[FieldOffset(0)]
		public ushort VarType;
		[FieldOffset(8)]
		public long Data;
		[FieldOffset(8)]
		VariantPadding padding;

		public VariantStructure(ushort varType, long data) : this() {
			VarType = varType;
			Data = data;
		}
	}

	[StructLayout(LayoutKind.Sequential)]
	struct VariantPadding {
		IntPtr Data2;
		IntPtr Data3;
	}

	[ComVisible(true),
	ComImport,
	Guid("12F1E02C-1E05-4B0E-9468-EBC9D1BB040F"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedWriter3 : ISymUnmanagedWriter2 {
		void _VtblGap1_27();
		void OpenMethod2(uint method, uint isect, uint offset);
		void Commit();
	}

	[ComVisible(true),
	ComImport,
	Guid("BC7E3F53-F458-4C23-9DBD-A189E6E96594"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedWriter4 : ISymUnmanagedWriter3 {
		void _VtblGap1_29();
		void GetDebugInfoWithPadding([In][Out] ref IMAGE_DEBUG_DIRECTORY pIDD, uint cData, out uint pcData, IntPtr data);
	}

	[ComVisible(true),
	ComImport,
	Guid("DCF7780D-BDE9-45DF-ACFE-21731A32000C"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedWriter5 : ISymUnmanagedWriter4 {
		void _VtblGap1_30();
		void OpenMapTokensToSourceSpans();
		void CloseMapTokensToSourceSpans();
		void MapTokenToSourceSpan(uint token, ISymUnmanagedDocumentWriter document, uint line, uint column, uint endLine, uint endColumn);
	}

	[ComVisible(true),
	ComImport,
	Guid("CA6C2ED9-103D-46A9-B03B-05446485848B"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedWriter6 : ISymUnmanagedWriter5 {
		void _VtblGap1_33();
		void InitializeDeterministic([MarshalAs(UnmanagedType.IUnknown)] object emitter, [MarshalAs(UnmanagedType.IUnknown)] object stream);
	}

	[ComVisible(true),
	ComImport,
	Guid("22DAEAF2-70F6-4EF1-B0C3-984F0BF27BFD"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedWriter7 : ISymUnmanagedWriter6 {
		void _VtblGap1_34();
		void UpdateSignatureByHashingContent(IntPtr buffer, uint cData);
	}

	[ComVisible(true),
	ComImport,
	Guid("5BA52F3B-6BF8-40FC-B476-D39C529B331E"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedWriter8 : ISymUnmanagedWriter7 {
		void _VtblGap1_35();
		void UpdateSignature(Guid pdbId, uint stamp, uint age);
		void SetSourceServerData(IntPtr data, uint cData);
		void SetSourceLinkData(IntPtr data, uint cData);
	}

	[ComVisible(true),
	ComImport,
	Guid("98ECEE1E-752D-11d3-8D56-00C04F680B2B"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface IPdbWriter {
		void _VtblGap1_4();
		void GetSignatureAge(out uint sig, out uint age);
	}

	[ComVisible(true),
	ComImport,
	Guid("B01FAFEB-C450-3A4D-BEEC-B4CEEC01E006"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedDocumentWriter {
		void SetSource([In] uint sourceSize, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] byte[] source);
		void SetCheckSum([In] Guid algorithmId, [In] uint checkSumSize, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] byte[] checkSum);
	}

	[ComVisible(true),
	ComImport,
	Guid("FC073774-1739-4232-BD56-A027294BEC15"),
	InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	interface ISymUnmanagedAsyncMethodPropertiesWriter {
		void DefineKickoffMethod([In] uint kickoffMethod);
		void DefineCatchHandlerILOffset([In] uint catchHandlerOffset);
		void DefineAsyncStepInfo([In] uint count, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] uint[] yieldOffsets, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] uint[] breakpointOffset, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] uint[] breakpointMethod);
	}
}
