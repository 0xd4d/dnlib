// dnlib: See LICENSE.txt for more info

using dnlib.IO;
using dnlib.PE;
using dnlib.DotNet.MD;
using System;
using System.Collections.Generic;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// <see cref="TablesHeap"/> options
	/// </summary>
	public sealed class TablesHeapOptions {
		/// <summary>
		/// Should be 0
		/// </summary>
		public uint? Reserved1;

		/// <summary>
		/// Major version number. Default is 2. Valid versions are v1.0 (no generics),
		/// v1.1 (generics are supported, only loaded by .NET Framework), or v2.0 (recommended).
		/// </summary>
		public byte? MajorVersion;

		/// <summary>
		/// Minor version number. Default is 0.
		/// </summary>
		public byte? MinorVersion;

		/// <summary>
		/// Force #- or #~ stream. Default value is <c>null</c> and recommended because the correct
		/// tables stream will be used. <c>true</c> will force <c>#-</c> (Edit N' Continue)
		/// stream, and <c>false</c> will force <c>#~</c> (normal compressed) stream.
		/// </summary>
		public bool? UseENC;

		/// <summary>
		/// All columns that can be 2 or 4 bytes are forced to be 4 bytes.
		/// Set this to <c>true</c> if you add a <c>#JTD</c> heap and (if CLR) a <c>#-</c> tables heap is used
		/// or (if Mono/Unity) a <c>#~</c> or <c>#-</c> tables heap is used.
		/// dnlib won't try to auto detect this from your added heaps since the CLR/CoreCLR vs Mono/Unity behavior
		/// is a little bit different. You may need to set <see cref="UseENC"/> to <c>true</c> if you target CLR/CoreCLR.
		/// It's ignored if it's a portable PDB: custom heaps can't be added to it.
		/// </summary>
		public bool? ForceBigColumns;

		/// <summary>
		/// Extra data to write
		/// </summary>
		public uint? ExtraData;

		/// <summary>
		/// Log2Rid to write
		/// </summary>
		public byte? Log2Rid;

		/// <summary>
		/// <c>true</c> if there are deleted <see cref="TypeDef"/>s, <see cref="ExportedType"/>s,
		/// <see cref="FieldDef"/>s, <see cref="MethodDef"/>s, <see cref="EventDef"/>s and/or
		/// <see cref="PropertyDef"/>s.
		/// </summary>
		public bool? HasDeletedRows;

		/// <summary>
		/// Creates portable PDB v1.0 options
		/// </summary>
		/// <returns></returns>
		public static TablesHeapOptions CreatePortablePdbV1_0() =>
			new() {
				Reserved1 = 0,
				MajorVersion = 2,
				MinorVersion = 0,
				UseENC = null,
				ExtraData = null,
				Log2Rid = null,
				HasDeletedRows = null,
			};
	}

	/// <summary>
	/// Contains all .NET tables
	/// </summary>
	public sealed class TablesHeap : IHeap {
		uint length;
		byte majorVersion;
		byte minorVersion;
		readonly Metadata metadata;
		readonly TablesHeapOptions options;

		/// <inheritdoc/>
		public FileOffset FileOffset { get; private set; }

		/// <inheritdoc/>
		public RVA RVA { get; private set; }

#pragma warning disable 1591  // XML doc comment                      
		public readonly MDTable<RawModuleRow> ModuleTable = new(Table.Module, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawTypeRefRow> TypeRefTable = new(Table.TypeRef, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawTypeDefRow> TypeDefTable = new(Table.TypeDef, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawFieldPtrRow> FieldPtrTable = new(Table.FieldPtr, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawFieldRow> FieldTable = new(Table.Field, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawMethodPtrRow> MethodPtrTable = new(Table.MethodPtr, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawMethodRow> MethodTable = new(Table.Method, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawParamPtrRow> ParamPtrTable = new(Table.ParamPtr, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawParamRow> ParamTable = new(Table.Param, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawInterfaceImplRow> InterfaceImplTable = new(Table.InterfaceImpl, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawMemberRefRow> MemberRefTable = new(Table.MemberRef, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawConstantRow> ConstantTable = new(Table.Constant, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawCustomAttributeRow> CustomAttributeTable = new(Table.CustomAttribute, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawFieldMarshalRow> FieldMarshalTable = new(Table.FieldMarshal, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawDeclSecurityRow> DeclSecurityTable = new(Table.DeclSecurity, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawClassLayoutRow> ClassLayoutTable = new(Table.ClassLayout, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawFieldLayoutRow> FieldLayoutTable = new(Table.FieldLayout, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawStandAloneSigRow> StandAloneSigTable = new(Table.StandAloneSig, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawEventMapRow> EventMapTable = new(Table.EventMap, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawEventPtrRow> EventPtrTable = new(Table.EventPtr, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawEventRow> EventTable = new(Table.Event, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawPropertyMapRow> PropertyMapTable = new(Table.PropertyMap, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawPropertyPtrRow> PropertyPtrTable = new(Table.PropertyPtr, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawPropertyRow> PropertyTable = new(Table.Property, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawMethodSemanticsRow> MethodSemanticsTable = new(Table.MethodSemantics, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawMethodImplRow> MethodImplTable = new(Table.MethodImpl, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawModuleRefRow> ModuleRefTable = new(Table.ModuleRef, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawTypeSpecRow> TypeSpecTable = new(Table.TypeSpec, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawImplMapRow> ImplMapTable = new(Table.ImplMap, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawFieldRVARow> FieldRVATable = new(Table.FieldRVA, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawENCLogRow> ENCLogTable = new(Table.ENCLog, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawENCMapRow> ENCMapTable = new(Table.ENCMap, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawAssemblyRow> AssemblyTable = new(Table.Assembly, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawAssemblyProcessorRow> AssemblyProcessorTable = new(Table.AssemblyProcessor, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawAssemblyOSRow> AssemblyOSTable = new(Table.AssemblyOS, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawAssemblyRefRow> AssemblyRefTable = new(Table.AssemblyRef, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawAssemblyRefProcessorRow> AssemblyRefProcessorTable = new(Table.AssemblyRefProcessor, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawAssemblyRefOSRow> AssemblyRefOSTable = new(Table.AssemblyRefOS, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawFileRow> FileTable = new(Table.File, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawExportedTypeRow> ExportedTypeTable = new(Table.ExportedType, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawManifestResourceRow> ManifestResourceTable = new(Table.ManifestResource, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawNestedClassRow> NestedClassTable = new(Table.NestedClass, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawGenericParamRow> GenericParamTable = new(Table.GenericParam, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawMethodSpecRow> MethodSpecTable = new(Table.MethodSpec, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawGenericParamConstraintRow> GenericParamConstraintTable = new(Table.GenericParamConstraint, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawDocumentRow> DocumentTable = new(Table.Document, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawMethodDebugInformationRow> MethodDebugInformationTable = new(Table.MethodDebugInformation, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawLocalScopeRow> LocalScopeTable = new(Table.LocalScope, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawLocalVariableRow> LocalVariableTable = new(Table.LocalVariable, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawLocalConstantRow> LocalConstantTable = new(Table.LocalConstant, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawImportScopeRow> ImportScopeTable = new(Table.ImportScope, RawRowEqualityComparer.Instance);
		public readonly MDTable<RawStateMachineMethodRow> StateMachineMethodTable = new(Table.StateMachineMethod, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
		public readonly MDTable<RawCustomDebugInformationRow> CustomDebugInformationTable = new(Table.CustomDebugInformation, RawRowEqualityComparer.Instance, createDictionaryWhenUsed: true);
#pragma warning restore

		/// <summary>
		/// All tables
		/// </summary>
		public readonly IMDTable[] Tables;

		/// <inheritdoc/>
		public string Name => IsENC ? "#-" : "#~";

		/// <inheritdoc/>
		public bool IsEmpty => false;

		/// <summary>
		/// <c>true</c> if the Edit 'N Continue name will be used (#-)
		/// </summary>
		public bool IsENC {
			get {
				if (options.UseENC.HasValue)
					return options.UseENC.Value;
				return HasDeletedRows ||
						!FieldPtrTable.IsEmpty ||
						!MethodPtrTable.IsEmpty ||
						!ParamPtrTable.IsEmpty ||
						!EventPtrTable.IsEmpty ||
						!PropertyPtrTable.IsEmpty ||
						// Only used by EnC, and System.Reflection.Metadata doesn't accept it in a #~ heap
						!ENCMapTable.IsEmpty ||
						!(InterfaceImplTable.IsEmpty || InterfaceImplTable.IsSorted) ||
						!(ConstantTable.IsEmpty || ConstantTable.IsSorted) ||
						!(CustomAttributeTable.IsEmpty || CustomAttributeTable.IsSorted) ||
						!(FieldMarshalTable.IsEmpty || FieldMarshalTable.IsSorted) ||
						!(DeclSecurityTable.IsEmpty || DeclSecurityTable.IsSorted) ||
						!(ClassLayoutTable.IsEmpty || ClassLayoutTable.IsSorted) ||
						!(FieldLayoutTable.IsEmpty || FieldLayoutTable.IsSorted) ||
						!(EventMapTable.IsEmpty || EventMapTable.IsSorted) ||
						!(PropertyMapTable.IsEmpty || PropertyMapTable.IsSorted) ||
						!(MethodSemanticsTable.IsEmpty || MethodSemanticsTable.IsSorted) ||
						!(MethodImplTable.IsEmpty || MethodImplTable.IsSorted) ||
						!(ImplMapTable.IsEmpty || ImplMapTable.IsSorted) ||
						!(FieldRVATable.IsEmpty || FieldRVATable.IsSorted) ||
						!(NestedClassTable.IsEmpty || NestedClassTable.IsSorted) ||
						!(GenericParamTable.IsEmpty || GenericParamTable.IsSorted) ||
						!(GenericParamConstraintTable.IsEmpty || GenericParamConstraintTable.IsSorted);
			}
		}

		/// <summary>
		/// <c>true</c> if any rows have been deleted (eg. a deleted TypeDef, Method, Field, etc.
		/// Its name has been renamed to _Deleted).
		/// </summary>
		public bool HasDeletedRows { get; set; }

		// Nothing can read a portable PDB with big columns: that needs a #JTD heap
		bool ForceBigColumns => (options.ForceBigColumns ?? false) && !metadata.IsStandaloneDebugMetadata;

		/// <summary>
		/// <c>true</c> if #Strings heap size > <c>0xFFFF</c>
		/// </summary>
		public bool BigStrings { get; set; }

		/// <summary>
		/// <c>true</c> if #GUID heap size > <c>0xFFFF</c>
		/// </summary>
		public bool BigGuid { get; set; }

		/// <summary>
		/// <c>true</c> if #Blob heap size > <c>0xFFFF</c>
		/// </summary>
		public bool BigBlob { get; set; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="metadata">Metadata owner</param>
		/// <param name="options">Options</param>
		public TablesHeap(Metadata metadata, TablesHeapOptions? options) {
			this.metadata = metadata;
			this.options = options ?? new TablesHeapOptions();
			HasDeletedRows = this.options.HasDeletedRows ?? false;
			Tables = [
				ModuleTable,
				TypeRefTable,
				TypeDefTable,
				FieldPtrTable,
				FieldTable,
				MethodPtrTable,
				MethodTable,
				ParamPtrTable,
				ParamTable,
				InterfaceImplTable,
				MemberRefTable,
				ConstantTable,
				CustomAttributeTable,
				FieldMarshalTable,
				DeclSecurityTable,
				ClassLayoutTable,
				FieldLayoutTable,
				StandAloneSigTable,
				EventMapTable,
				EventPtrTable,
				EventTable,
				PropertyMapTable,
				PropertyPtrTable,
				PropertyTable,
				MethodSemanticsTable,
				MethodImplTable,
				ModuleRefTable,
				TypeSpecTable,
				ImplMapTable,
				FieldRVATable,
				ENCLogTable,
				ENCMapTable,
				AssemblyTable,
				AssemblyProcessorTable,
				AssemblyOSTable,
				AssemblyRefTable,
				AssemblyRefProcessorTable,
				AssemblyRefOSTable,
				FileTable,
				ExportedTypeTable,
				ManifestResourceTable,
				NestedClassTable,
				GenericParamTable,
				MethodSpecTable,
				GenericParamConstraintTable,
				new MDTable<RawDummyRow>((Table)0x2D, RawDummyRow.Comparer),
				new MDTable<RawDummyRow>((Table)0x2E, RawDummyRow.Comparer),
				new MDTable<RawDummyRow>((Table)0x2F, RawDummyRow.Comparer),
				DocumentTable,
				MethodDebugInformationTable,
				LocalScopeTable,
				LocalVariableTable,
				LocalConstantTable,
				ImportScopeTable,
				StateMachineMethodTable,
				CustomDebugInformationTable,
			];
		}

		readonly struct RawDummyRow {
			public static readonly IEqualityComparer<RawDummyRow> Comparer = new RawDummyRowEqualityComparer();
			sealed class RawDummyRowEqualityComparer : IEqualityComparer<RawDummyRow> {
				public bool Equals(RawDummyRow x, RawDummyRow y) => throw new NotSupportedException();
				public int GetHashCode(RawDummyRow obj) => throw new NotSupportedException();
			}
		}

		/// <inheritdoc/>
		public void SetReadOnly() {
			foreach (var mdt in Tables)
				mdt.SetReadOnly();
		}

		/// <inheritdoc/>
		public void SetOffset(FileOffset offset, RVA rva) {
			FileOffset = offset;
			RVA = rva;

			// NOTE: This method can be called twice by NativeModuleWriter, see Metadata.SetOffset() for more info
		}

		/// <inheritdoc/>
		public uint GetFileLength() {
			if (length == 0)
				CalculateLength();
			return OffsetUtils.AlignUp(length, HeapBase.ALIGNMENT);
		}

		/// <inheritdoc/>
		public uint GetVirtualSize() => GetFileLength();

		/// <inheritdoc/>
		public uint CalculateAlignment() => 0;

		/// <summary>
		/// Calculates the length. This will set all MD tables to read-only.
		/// </summary>
		public void CalculateLength() {
			if (length != 0)
				return;
			SetReadOnly();

			majorVersion = options.MajorVersion ?? 2;
			minorVersion = options.MinorVersion ?? 0;

			if (((majorVersion << 8) | minorVersion) <= 0x100) {
				if (!GenericParamTable.IsEmpty || !MethodSpecTable.IsEmpty || !GenericParamConstraintTable.IsEmpty)
					throw new ModuleWriterException("Tables heap version <= v1.0 but generic tables are not empty");
			}

			var dnTableSizes = new DotNetTableSizes();
			var tableInfos = dnTableSizes.CreateTables(majorVersion, minorVersion);
			var rowCounts = GetRowCounts();

			var debugSizes = rowCounts;
			if (systemTables is not null) {
				debugSizes = new uint[rowCounts.Length];
				for (int i = 0; i < rowCounts.Length; i++) {
					if (DotNetTableSizes.IsSystemTable((Table)i))
						debugSizes[i] = systemTables[i];
					else
						debugSizes[i] = rowCounts[i];
				}
			}

			dnTableSizes.InitializeSizes(BigStrings, BigGuid, BigBlob, rowCounts, debugSizes, ForceBigColumns);
			for (int i = 0; i < Tables.Length; i++)
				Tables[i].TableInfo = tableInfos[i];

			length = 24;
			foreach (var mdt in Tables) {
				if (mdt.IsEmpty)
					continue;
				length = OffsetUtils.Add(length, 4, OffsetUtils.Multiply((uint)mdt.TableInfo.RowSize, (uint)mdt.Rows));
			}
			if (options.ExtraData.HasValue)
				length = OffsetUtils.Add(length, 4);
		}

		uint[] GetRowCounts() {
			var sizes = new uint[Tables.Length];
			for (int i = 0; i < sizes.Length; i++)
				sizes[i] = (uint)Tables[i].Rows;
			return sizes;
		}

		internal void GetSystemTableRows(out ulong mask, uint[] tables) {
			if (tables.Length != 0x40)
				throw new InvalidOperationException();
			var tablesMask = GetValidMask();
			ulong bit = 1;
			mask = 0;
			for (int i = 0; i < 0x40; i++, bit <<= 1) {
				var table = (Table)i;
				if (DotNetTableSizes.IsPdbReferencedTable(table)) {
					if ((tablesMask & bit) != 0) {
						tables[i] = (uint)Tables[i].Rows;
						mask |= bit;
					}
					else
						tables[i] = 0;
				}
				else
					tables[i] = 0;
			}
		}

		internal void SetSystemTableRows(uint[] systemTables) => this.systemTables = (uint[])systemTables.Clone();
		uint[]? systemTables;

		/// <inheritdoc/>
		public void WriteTo(DataWriter writer) {
			writer.WriteUInt32(options.Reserved1 ?? 0);
			writer.WriteByte(majorVersion);
			writer.WriteByte(minorVersion);
			writer.WriteByte((byte)GetMDStreamFlags());
			writer.WriteByte(GetLog2Rid());
			writer.WriteUInt64(GetValidMask());
			writer.WriteUInt64(GetSortedMask());
			foreach (var mdt in Tables) {
				if (!mdt.IsEmpty)
					writer.WriteInt32(mdt.Rows);
			}
			if (options.ExtraData.HasValue)
				writer.WriteUInt32(options.ExtraData.Value);

			writer.Write(metadata, ModuleTable);
			writer.Write(metadata, TypeRefTable);
			writer.Write(metadata, TypeDefTable);
			writer.Write(metadata, FieldPtrTable);
			writer.Write(metadata, FieldTable);
			writer.Write(metadata, MethodPtrTable);
			writer.Write(metadata, MethodTable);
			writer.Write(metadata, ParamPtrTable);
			writer.Write(metadata, ParamTable);
			writer.Write(metadata, InterfaceImplTable);
			writer.Write(metadata, MemberRefTable);
			writer.Write(metadata, ConstantTable);
			writer.Write(metadata, CustomAttributeTable);
			writer.Write(metadata, FieldMarshalTable);
			writer.Write(metadata, DeclSecurityTable);
			writer.Write(metadata, ClassLayoutTable);
			writer.Write(metadata, FieldLayoutTable);
			writer.Write(metadata, StandAloneSigTable);
			writer.Write(metadata, EventMapTable);
			writer.Write(metadata, EventPtrTable);
			writer.Write(metadata, EventTable);
			writer.Write(metadata, PropertyMapTable);
			writer.Write(metadata, PropertyPtrTable);
			writer.Write(metadata, PropertyTable);
			writer.Write(metadata, MethodSemanticsTable);
			writer.Write(metadata, MethodImplTable);
			writer.Write(metadata, ModuleRefTable);
			writer.Write(metadata, TypeSpecTable);
			writer.Write(metadata, ImplMapTable);
			writer.Write(metadata, FieldRVATable);
			writer.Write(metadata, ENCLogTable);
			writer.Write(metadata, ENCMapTable);
			writer.Write(metadata, AssemblyTable);
			writer.Write(metadata, AssemblyProcessorTable);
			writer.Write(metadata, AssemblyOSTable);
			writer.Write(metadata, AssemblyRefTable);
			writer.Write(metadata, AssemblyRefProcessorTable);
			writer.Write(metadata, AssemblyRefOSTable);
			writer.Write(metadata, FileTable);
			writer.Write(metadata, ExportedTypeTable);
			writer.Write(metadata, ManifestResourceTable);
			writer.Write(metadata, NestedClassTable);
			writer.Write(metadata, GenericParamTable);
			writer.Write(metadata, MethodSpecTable);
			writer.Write(metadata, GenericParamConstraintTable);
			writer.Write(metadata, DocumentTable);
			writer.Write(metadata, MethodDebugInformationTable);
			writer.Write(metadata, LocalScopeTable);
			writer.Write(metadata, LocalVariableTable);
			writer.Write(metadata, LocalConstantTable);
			writer.Write(metadata, ImportScopeTable);
			writer.Write(metadata, StateMachineMethodTable);
			writer.Write(metadata, CustomDebugInformationTable);
			writer.WriteZeros((int)(Utils.AlignUp(length, HeapBase.ALIGNMENT) - length));
		}

		MDStreamFlags GetMDStreamFlags() {
			var flags = MDStreamFlags.None;
			// The CLR ignores the flags if there's a #JTD heap, but System.Reflection.Metadata only ignores the row counts
			if (BigStrings || ForceBigColumns)
				flags |= MDStreamFlags.BigStrings;
			if (BigGuid || ForceBigColumns)
				flags |= MDStreamFlags.BigGUID;
			if (BigBlob || ForceBigColumns)
				flags |= MDStreamFlags.BigBlob;
			if (options.ExtraData.HasValue)
				flags |= MDStreamFlags.ExtraData;
			if (HasDeletedRows)
				flags |= MDStreamFlags.HasDelete;
			return flags;
		}

		byte GetLog2Rid() {
			// Reserved, always 1 (ECMA-335). The native metadata writer writes 16 when it uses 4-byte
			// columns everywhere. No reader uses it.
			return options.Log2Rid ?? 1;
		}

		ulong GetValidMask() {
			ulong mask = 0;
			foreach (var mdt in Tables) {
				if (!mdt.IsEmpty)
					mask |= 1UL << (int)mdt.Table;
			}
			return mask;
		}

		ulong GetSortedMask() {
			ulong mask = 0;
			foreach (var mdt in Tables) {
				if (mdt.IsSorted)
					mask |= 1UL << (int)mdt.Table;
			}
			return mask;
		}

		/// <inheritdoc/>
		public override string ToString() => Name;
	}
}
