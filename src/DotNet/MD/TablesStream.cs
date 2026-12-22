// dnlib: See LICENSE.txt for more info

using System;
using dnlib.IO;

namespace dnlib.DotNet.MD {
	/// <summary>
	/// .NET metadata tables stream
	/// </summary>
	/// <remarks>
	/// The tables (<see cref="MDTables"/>, <see cref="ModuleTable"/> etc) are <see langword="null"/> until
	/// <see cref="Initialize(uint[])"/> has been called. A <see cref="TablesStream"/> returned by
	/// <see cref="Metadata.TablesStream"/> has already been initialized.
	/// </remarks>
	public sealed partial class TablesStream : DotNetStream {
		bool initialized;
		byte majorVersion;
		byte minorVersion;
		uint mdTablesPos;
		bool tablesCanEndAfterStream;
		// Row counts used to calculate the location of each table. These can be bigger than MDTable.Rows.
		uint[] tableLayoutRows = null!;
		readonly CLRRuntimeReaderKind runtime;

#pragma warning disable 1591  // XML doc comment                      
		public MDTable ModuleTable { get; private set; } = null!;
		public MDTable TypeRefTable { get; private set; } = null!;
		public MDTable TypeDefTable { get; private set; } = null!;
		public MDTable FieldPtrTable { get; private set; } = null!;
		public MDTable FieldTable { get; private set; } = null!;
		public MDTable MethodPtrTable { get; private set; } = null!;
		public MDTable MethodTable { get; private set; } = null!;
		public MDTable ParamPtrTable { get; private set; } = null!;
		public MDTable ParamTable { get; private set; } = null!;
		public MDTable InterfaceImplTable { get; private set; } = null!;
		public MDTable MemberRefTable { get; private set; } = null!;
		public MDTable ConstantTable { get; private set; } = null!;
		public MDTable CustomAttributeTable { get; private set; } = null!;
		public MDTable FieldMarshalTable { get; private set; } = null!;
		public MDTable DeclSecurityTable { get; private set; } = null!;
		public MDTable ClassLayoutTable { get; private set; } = null!;
		public MDTable FieldLayoutTable { get; private set; } = null!;
		public MDTable StandAloneSigTable { get; private set; } = null!;
		public MDTable EventMapTable { get; private set; } = null!;
		public MDTable EventPtrTable { get; private set; } = null!;
		public MDTable EventTable { get; private set; } = null!;
		public MDTable PropertyMapTable { get; private set; } = null!;
		public MDTable PropertyPtrTable { get; private set; } = null!;
		public MDTable PropertyTable { get; private set; } = null!;
		public MDTable MethodSemanticsTable { get; private set; } = null!;
		public MDTable MethodImplTable { get; private set; } = null!;
		public MDTable ModuleRefTable { get; private set; } = null!;
		public MDTable TypeSpecTable { get; private set; } = null!;
		public MDTable ImplMapTable { get; private set; } = null!;
		public MDTable FieldRVATable { get; private set; } = null!;
		public MDTable ENCLogTable { get; private set; } = null!;
		public MDTable ENCMapTable { get; private set; } = null!;
		public MDTable AssemblyTable { get; private set; } = null!;
		public MDTable AssemblyProcessorTable { get; private set; } = null!;
		public MDTable AssemblyOSTable { get; private set; } = null!;
		public MDTable AssemblyRefTable { get; private set; } = null!;
		public MDTable AssemblyRefProcessorTable { get; private set; } = null!;
		public MDTable AssemblyRefOSTable { get; private set; } = null!;
		public MDTable FileTable { get; private set; } = null!;
		public MDTable ExportedTypeTable { get; private set; } = null!;
		public MDTable ManifestResourceTable { get; private set; } = null!;
		public MDTable NestedClassTable { get; private set; } = null!;
		public MDTable GenericParamTable { get; private set; } = null!;
		public MDTable MethodSpecTable { get; private set; } = null!;
		public MDTable GenericParamConstraintTable { get; private set; } = null!;
		public MDTable DocumentTable { get; private set; } = null!;
		public MDTable MethodDebugInformationTable { get; private set; } = null!;
		public MDTable LocalScopeTable { get; private set; } = null!;
		public MDTable LocalVariableTable { get; private set; } = null!;
		public MDTable LocalConstantTable { get; private set; } = null!;
		public MDTable ImportScopeTable { get; private set; } = null!;
		public MDTable StateMachineMethodTable { get; private set; } = null!;
		public MDTable CustomDebugInformationTable { get; private set; } = null!;
#pragma warning restore

		/// <summary>
		/// Gets/sets the column reader
		/// </summary>
		public IColumnReader? ColumnReader { get; set; }

		/// <summary>
		/// Gets/sets the <c>Method</c> table reader
		/// </summary>
		public IRowReader<RawMethodRow>? MethodRowReader { get; set; }

		/// <summary>
		/// Gets the reserved field
		/// </summary>
		public uint Reserved1 { get; private set; }

		/// <summary>
		/// Gets the version. The major version is in the upper 8 bits, and the minor version
		/// is in the lower 8 bits.
		/// </summary>
		public ushort Version => (ushort)((majorVersion << 8) | minorVersion);

		/// <summary>
		/// Gets <see cref="MDStreamFlags"/>
		/// </summary>
		public MDStreamFlags Flags { get; private set; }

		/// <summary>
		/// Gets the reserved log2 rid field
		/// </summary>
		public byte Log2Rid { get; private set; }

		/// <summary>
		/// Gets the valid mask
		/// </summary>
		public ulong ValidMask { get; private set; }

		/// <summary>
		/// Gets the sorted mask
		/// </summary>
		public ulong SortedMask { get; private set; }

		/// <summary>
		/// Gets the extra data
		/// </summary>
		public uint ExtraData { get; private set; }

		/// <summary>
		/// Gets the MD tables
		/// </summary>
		public MDTable[] MDTables { get; private set; } = null!;

		/// <summary>
		/// Gets the <see cref="MDStreamFlags.BigStrings"/> bit
		/// </summary>
		public bool HasBigStrings => (Flags & MDStreamFlags.BigStrings) != 0;

		/// <summary>
		/// Gets the <see cref="MDStreamFlags.BigGUID"/> bit
		/// </summary>
		public bool HasBigGUID => (Flags & MDStreamFlags.BigGUID) != 0;

		/// <summary>
		/// Gets the <see cref="MDStreamFlags.BigBlob"/> bit
		/// </summary>
		public bool HasBigBlob => (Flags & MDStreamFlags.BigBlob) != 0;

		/// <summary>
		/// Gets the <see cref="MDStreamFlags.Padding"/> bit
		/// </summary>
		public bool HasPadding => runtime == CLRRuntimeReaderKind.CLR && (Flags & MDStreamFlags.Padding) != 0;

		/// <summary>
		/// Gets the <see cref="MDStreamFlags.DeltaOnly"/> bit
		/// </summary>
		public bool HasDeltaOnly => runtime == CLRRuntimeReaderKind.CLR && (Flags & MDStreamFlags.DeltaOnly) != 0;

		/// <summary>
		/// Gets the <see cref="MDStreamFlags.ExtraData"/> bit
		/// </summary>
		public bool HasExtraData => runtime == CLRRuntimeReaderKind.CLR && (Flags & MDStreamFlags.ExtraData) != 0;

		/// <summary>
		/// Gets the <see cref="MDStreamFlags.HasDelete"/> bit
		/// </summary>
		public bool HasDelete => runtime == CLRRuntimeReaderKind.CLR && (Flags & MDStreamFlags.HasDelete) != 0;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="mdReaderFactory"><see cref="DataReader"/> factory</param>
		/// <param name="metadataBaseOffset">Offset of metadata</param>
		/// <param name="streamHeader">Stream header</param>
		public TablesStream(DataReaderFactory mdReaderFactory, uint metadataBaseOffset, StreamHeader streamHeader)
			: this(mdReaderFactory, metadataBaseOffset, streamHeader, CLRRuntimeReaderKind.CLR) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="mdReaderFactory"><see cref="DataReader"/> factory</param>
		/// <param name="metadataBaseOffset">Offset of metadata</param>
		/// <param name="streamHeader">Stream header</param>
		/// <param name="runtime">Runtime kind</param>
		public TablesStream(DataReaderFactory mdReaderFactory, uint metadataBaseOffset, StreamHeader streamHeader, CLRRuntimeReaderKind runtime)
			: base(mdReaderFactory, metadataBaseOffset, streamHeader) => this.runtime = runtime;

		/// <summary>
		/// Initializes MD tables. Must be called once before the tables are used.
		/// </summary>
		/// <param name="typeSystemTableRows">Type system table rows (from #Pdb stream)</param>
		public void Initialize(uint[]? typeSystemTableRows) =>
			Initialize(typeSystemTableRows, false);

		/// <summary>
		/// Initializes MD tables
		/// </summary>
		/// <param name="typeSystemTableRows">Type system table rows (from #Pdb stream)</param>
		/// <param name="forceAllBig">Force all columns to 4 bytes instead of 2 or 4 bytes</param>
		internal void Initialize(uint[]? typeSystemTableRows, bool forceAllBig) {
			if (initialized)
				throw new Exception("Initialize() has already been called");
			initialized = true;

			var reader = dataReader;
			Reserved1 = reader.ReadUInt32();
			majorVersion = reader.ReadByte();
			minorVersion = reader.ReadByte();
			Flags = (MDStreamFlags)reader.ReadByte();
			Log2Rid = reader.ReadByte();
			ValidMask = reader.ReadUInt64();
			SortedMask = reader.ReadUInt64();
			// Mono assumes everything is sorted
			if (runtime == CLRRuntimeReaderKind.Mono)
				SortedMask = ulong.MaxValue;

			var dnTableSizes = new DotNetTableSizes();
			byte tmpMajor = majorVersion, tmpMinor = minorVersion;
			// It ignores the version so use 2.0
			if (runtime == CLRRuntimeReaderKind.Mono) {
				tmpMajor = 2;
				tmpMinor = 0;
			}
			var tableInfos = dnTableSizes.CreateTables(tmpMajor, tmpMinor, out int maxPresentTables);
			if (typeSystemTableRows is not null)
				maxPresentTables = DotNetTableSizes.normalMaxTables;
			else if (runtime == CLRRuntimeReaderKind.CLR && maxPresentTables > (int)Table.GenericParamConstraint + 1) {
				// Not a portable PDB. The CLR doesn't know about the portable PDB tables (its TBL_COUNT is
				// GenericParamConstraint + 1). Their row counts are skipped but the tables are treated as empty.
				// See coreclr: inc/metamodelpub.h (TBL_COUNT) and md/runtime/metamodel.cpp / CMiniMdSchema::LoadFrom()
				maxPresentTables = (int)Table.GenericParamConstraint + 1;
			}
			MDTables = new MDTable[tableInfos.Length];

			ulong valid = ValidMask;
			var sizes = new uint[64];
			bool hasHighByte = false;
			for (int i = 0; i < 64; valid >>= 1, i++) {
				uint rows = (valid & 1) == 0 ? 0 : reader.ReadUInt32();
				// Mono ignores the high byte. The CLR uses all 32 bits when calculating column sizes
				// and the location of each table.
				// See coreclr: md/runtime/metamodel.cpp / CMiniMdSchema::LoadFrom()
				if (runtime == CLRRuntimeReaderKind.Mono)
					rows &= 0x00FFFFFF;
				if (i >= maxPresentTables)
					rows = 0;
				sizes[i] = rows;
				hasHighByte |= rows > 0x00FFFFFF;
			}

			if (HasExtraData)
				ExtraData = reader.ReadUInt32();
			mdTablesPos = reader.Position;
			tablesCanEndAfterStream = forceAllBig && runtime == CLRRuntimeReaderKind.CLR;

			InitializeSizes(dnTableSizes, sizes, typeSystemTableRows, forceAllBig);
			// If the tables don't fit in the stream when all 32 bits are used, the CLR fails to load the
			// file. Ignore the high byte like Mono (and dnlib v4.5.0 and earlier) so files that only
			// Mono can load are also read without having to use CLRRuntimeReaderKind.Mono.
			if (hasHighByte && !TablesFitInStream(tableInfos, sizes)) {
				for (int i = 0; i < sizes.Length; i++)
					sizes[i] &= 0x00FFFFFF;
				InitializeSizes(dnTableSizes, sizes, typeSystemTableRows, forceAllBig);
			}

			tableLayoutRows = new uint[MDTables.Length];
			for (int i = 0; i < MDTables.Length; i++) {
				uint rows = sizes[i];
				tableLayoutRows[i] = rows;
				// A token's rid is 24 bits so rows above that can't be referenced. Don't make
				// the visible row count bigger than that.
				if (rows > 0x00FFFFFF)
					rows = 0x00FFFFFF;
				MDTables[i] = new MDTable((Table)i, rows, tableInfos[i]);
			}

			InitializeMdTableReaders();
			InitializeTables();
		}

		void InitializeSizes(DotNetTableSizes dnTableSizes, uint[] sizes, uint[]? typeSystemTableRows, bool forceAllBig) {
			var debugSizes = sizes;
			if (typeSystemTableRows is not null) {
				debugSizes = new uint[sizes.Length];
				for (int i = 0; i < 64; i++) {
					if (DotNetTableSizes.IsSystemTable((Table)i))
						debugSizes[i] = typeSystemTableRows[i];
					else
						debugSizes[i] = sizes[i];
				}
			}

			dnTableSizes.InitializeSizes(HasBigStrings, HasBigGUID, HasBigBlob, sizes, debugSizes, forceAllBig);
		}

		// If there's a #JTD stream, the CLR compares the size of the tables with the size of the stream before it
		// makes all columns 4 bytes, and never again: the tables can end after the end of the stream.
		// See coreclr: md/enc/metamodelrw.cpp / CMiniMdRW::InitOnMem()
		DataReader CreateTablesReader() => tablesCanEndAfterStream ? CreateReaderToEndOfFile() : dataReader;

		bool TablesFitInStream(TableInfo[] tableInfos, uint[] sizes) {
			ulong end = mdTablesPos;
			for (int i = 0; i < tableInfos.Length; i++)
				end += (ulong)(uint)tableInfos[i].RowSize * sizes[i];
			return end <= CreateTablesReader().Length;
		}

		/// <inheritdoc/>
		protected override void OnReaderRecreated() => InitializeMdTableReaders();

		void InitializeMdTableReaders() {
			var reader = CreateTablesReader();
			reader.Position = mdTablesPos;
			var currentPos = reader.Position;
			for (int i = 0; i < MDTables.Length; i++) {
				var mdTable = MDTables[i];
				ulong fullDataLen = (ulong)(uint)mdTable.TableInfo.RowSize * tableLayoutRows[i];
				if (currentPos > reader.Length)
					currentPos = reader.Length;
				uint dataLen;
				if ((ulong)currentPos + fullDataLen > reader.Length) {
					dataLen = reader.Length - currentPos;
					// Only rows that are completely inside the stream (or the file if there's a #JTD stream) exist. The column sizes
					// have already been calculated from the row counts in the file. Rows is
					// already limited to what a token can reference, so it can only get smaller.
					mdTable.Rows = Math.Min(mdTable.Rows, dataLen / (uint)mdTable.TableInfo.RowSize);
				}
				else
					dataLen = (uint)fullDataLen;
				mdTable.DataReader = reader.Slice(currentPos, dataLen);
				var newPos = currentPos + dataLen;
				if (newPos < currentPos)
					throw new BadImageFormatException("Too big MD table");
				currentPos = newPos;
			}
		}

		void InitializeTables() {
			ModuleTable = MDTables[(int)Table.Module];
			TypeRefTable = MDTables[(int)Table.TypeRef];
			TypeDefTable = MDTables[(int)Table.TypeDef];
			FieldPtrTable = MDTables[(int)Table.FieldPtr];
			FieldTable = MDTables[(int)Table.Field];
			MethodPtrTable = MDTables[(int)Table.MethodPtr];
			MethodTable = MDTables[(int)Table.Method];
			ParamPtrTable = MDTables[(int)Table.ParamPtr];
			ParamTable = MDTables[(int)Table.Param];
			InterfaceImplTable = MDTables[(int)Table.InterfaceImpl];
			MemberRefTable = MDTables[(int)Table.MemberRef];
			ConstantTable = MDTables[(int)Table.Constant];
			CustomAttributeTable = MDTables[(int)Table.CustomAttribute];
			FieldMarshalTable = MDTables[(int)Table.FieldMarshal];
			DeclSecurityTable = MDTables[(int)Table.DeclSecurity];
			ClassLayoutTable = MDTables[(int)Table.ClassLayout];
			FieldLayoutTable = MDTables[(int)Table.FieldLayout];
			StandAloneSigTable = MDTables[(int)Table.StandAloneSig];
			EventMapTable = MDTables[(int)Table.EventMap];
			EventPtrTable = MDTables[(int)Table.EventPtr];
			EventTable = MDTables[(int)Table.Event];
			PropertyMapTable = MDTables[(int)Table.PropertyMap];
			PropertyPtrTable = MDTables[(int)Table.PropertyPtr];
			PropertyTable = MDTables[(int)Table.Property];
			MethodSemanticsTable = MDTables[(int)Table.MethodSemantics];
			MethodImplTable = MDTables[(int)Table.MethodImpl];
			ModuleRefTable = MDTables[(int)Table.ModuleRef];
			TypeSpecTable = MDTables[(int)Table.TypeSpec];
			ImplMapTable = MDTables[(int)Table.ImplMap];
			FieldRVATable = MDTables[(int)Table.FieldRVA];
			ENCLogTable = MDTables[(int)Table.ENCLog];
			ENCMapTable = MDTables[(int)Table.ENCMap];
			AssemblyTable = MDTables[(int)Table.Assembly];
			AssemblyProcessorTable = MDTables[(int)Table.AssemblyProcessor];
			AssemblyOSTable = MDTables[(int)Table.AssemblyOS];
			AssemblyRefTable = MDTables[(int)Table.AssemblyRef];
			AssemblyRefProcessorTable = MDTables[(int)Table.AssemblyRefProcessor];
			AssemblyRefOSTable = MDTables[(int)Table.AssemblyRefOS];
			FileTable = MDTables[(int)Table.File];
			ExportedTypeTable = MDTables[(int)Table.ExportedType];
			ManifestResourceTable = MDTables[(int)Table.ManifestResource];
			NestedClassTable = MDTables[(int)Table.NestedClass];
			GenericParamTable = MDTables[(int)Table.GenericParam];
			MethodSpecTable = MDTables[(int)Table.MethodSpec];
			GenericParamConstraintTable = MDTables[(int)Table.GenericParamConstraint];
			DocumentTable = MDTables[(int)Table.Document];
			MethodDebugInformationTable = MDTables[(int)Table.MethodDebugInformation];
			LocalScopeTable = MDTables[(int)Table.LocalScope];
			LocalVariableTable = MDTables[(int)Table.LocalVariable];
			LocalConstantTable = MDTables[(int)Table.LocalConstant];
			ImportScopeTable = MDTables[(int)Table.ImportScope];
			StateMachineMethodTable = MDTables[(int)Table.StateMachineMethod];
			CustomDebugInformationTable = MDTables[(int)Table.CustomDebugInformation];
		}

		/// <inheritdoc/>
		protected override void Dispose(bool disposing) {
			if (disposing) {
				var mt = MDTables;
				if (mt is not null) {
					foreach (var mdTable in mt) {
						mdTable?.Dispose();
					}
					MDTables = null!;
				}
			}
			base.Dispose(disposing);
		}

		/// <summary>
		/// Returns a MD table
		/// </summary>
		/// <param name="table">The table type</param>
		/// <returns>A <see cref="MDTable"/> or <c>null</c> if table doesn't exist</returns>
		public MDTable? Get(Table table) {
			int index = (int)table;
			if (unchecked((uint)index) >= (uint)MDTables.Length)
				return null;
			return MDTables[index];
		}

		/// <summary>
		/// Checks whether a table exists
		/// </summary>
		/// <param name="table">The table type</param>
		/// <returns><c>true</c> if the table exists</returns>
		public bool HasTable(Table table) => (uint)table < (uint)MDTables.Length;

		/// <summary>
		/// Checks whether table <paramref name="table"/> is sorted
		/// </summary>
		/// <param name="table">The table</param>
		public bool IsSorted(MDTable table) {
			int index = (int)table.Table;
			if ((uint)index >= 64)
				return false;
			return (SortedMask & (1UL << index)) != 0;
		}
	}
}
