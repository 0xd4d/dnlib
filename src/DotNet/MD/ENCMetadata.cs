// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics;
using dnlib.IO;
using dnlib.PE;
using dnlib.Threading;

namespace dnlib.DotNet.MD {
	/// <summary>
	/// Used when a #- stream is present in the metadata
	/// </summary>
	sealed class ENCMetadata : MetadataBase {
		static readonly UTF8String DeletedName = "_Deleted";
		bool hasMethodPtr, hasFieldPtr, hasParamPtr, hasEventPtr, hasPropertyPtr;
		bool hasDeletedFields;
		bool hasDeletedNonFields;
		readonly CLRRuntimeReaderKind runtime;
		readonly MetadataReaderOptions options;
		readonly Dictionary<Table, SortedTable> sortedTables = [];
		readonly Dictionary<Table, Dictionary<uint, uint>> clrTokenToRidTables = [];
		readonly NonRecursiveLock theLock = NonRecursiveLock.Create();

		/// <inheritdoc/>
		public override bool IsCompressed => false;

		/// <inheritdoc/>
		public ENCMetadata(IPEImage peImage, ImageCor20Header cor20Header, MetadataHeader mdHeader, CLRRuntimeReaderKind runtime, MetadataReaderOptions options)
			: base(peImage, cor20Header, mdHeader) {
			this.runtime = runtime;
			this.options = options;
		}

		/// <inheritdoc/>
		internal ENCMetadata(MetadataHeader mdHeader, bool isStandalonePortablePdb, CLRRuntimeReaderKind runtime)
			: base(mdHeader, isStandalonePortablePdb) => this.runtime = runtime;

		/// <inheritdoc/>
		protected override void InitializeInternal(DataReaderFactory mdReaderFactory, uint metadataBaseOffset) {
			DotNetStream? dns = null;
			bool forceAllBig = false;
			try {
				if (runtime == CLRRuntimeReaderKind.Mono) {
					var newAllStreams = new List<DotNetStream>(allStreams);
					for (int i = mdHeader.StreamHeaders.Count - 1; i >= 0; i--) {
						var sh = mdHeader.StreamHeaders[i];
						switch (sh.Name) {
						case "#Strings":
							if (stringsStream is null) {
								stringsStream = new StringsStream(mdReaderFactory, metadataBaseOffset, sh);
								newAllStreams.Add(stringsStream);
								continue;
							}
							break;

						case "#US":
							if (usStream is null) {
								usStream = new USStream(mdReaderFactory, metadataBaseOffset, sh);
								newAllStreams.Add(usStream);
								continue;
							}
							break;

						case "#Blob":
							if (blobStream is null) {
								blobStream = new BlobStream(mdReaderFactory, metadataBaseOffset, sh);
								newAllStreams.Add(blobStream);
								continue;
							}
							break;

						case "#GUID":
							if (guidStream is null) {
								guidStream = new GuidStream(mdReaderFactory, metadataBaseOffset, sh);
								newAllStreams.Add(guidStream);
								continue;
							}
							break;

						case "#~":
						case "#-":
							if (tablesStream is null) {
								tablesStream = new TablesStream(mdReaderFactory, metadataBaseOffset, sh, runtime);
								newAllStreams.Add(tablesStream);
								continue;
							}
							break;

						case "#Pdb":
							if (isStandalonePortablePdb && pdbStream is null) {
								pdbStream = new PdbStream(mdReaderFactory, metadataBaseOffset, sh);
								newAllStreams.Add(pdbStream);
								continue;
							}
							break;

						case "#JTD":
							forceAllBig = true;
							continue;
						}
						dns = new CustomDotNetStream(mdReaderFactory, metadataBaseOffset, sh);
						newAllStreams.Add(dns);
						dns = null;
					}
					newAllStreams.Reverse();
					allStreams = newAllStreams;
				}
				else {
					Debug2.Assert(runtime == CLRRuntimeReaderKind.CLR);
					foreach (var sh in mdHeader.StreamHeaders) {
						switch (sh.Name.ToUpperInvariant()) {
						case "#STRINGS":
							if (stringsStream is null) {
								stringsStream = new StringsStream(mdReaderFactory, metadataBaseOffset, sh);
								allStreams.Add(stringsStream);
								continue;
							}
							break;

						case "#US":
							if (usStream is null) {
								usStream = new USStream(mdReaderFactory, metadataBaseOffset, sh);
								allStreams.Add(usStream);
								continue;
							}
							break;

						case "#BLOB":
							if (blobStream is null) {
								blobStream = new BlobStream(mdReaderFactory, metadataBaseOffset, sh);
								allStreams.Add(blobStream);
								continue;
							}
							break;

						case "#GUID":
							if (guidStream is null) {
								guidStream = new GuidStream(mdReaderFactory, metadataBaseOffset, sh);
								allStreams.Add(guidStream);
								continue;
							}
							break;

						case "#~":  // Only if #Schema is used
						case "#-":
							if (tablesStream is null) {
								tablesStream = new TablesStream(mdReaderFactory, metadataBaseOffset, sh, runtime);
								allStreams.Add(tablesStream);
								continue;
							}
							break;

						case "#PDB":
							// Case sensitive comparison since it's a stream that's not read by the CLR,
							// only by other libraries eg. System.Reflection.Metadata.
							if (isStandalonePortablePdb && pdbStream is null && sh.Name == "#Pdb") {
								pdbStream = new PdbStream(mdReaderFactory, metadataBaseOffset, sh);
								allStreams.Add(pdbStream);
								continue;
							}
							break;

						case "#JTD":
							forceAllBig = true;
							continue;
						}
						dns = new CustomDotNetStream(mdReaderFactory, metadataBaseOffset, sh);
						allStreams.Add(dns);
						dns = null;
					}
				}
			}
			finally {
				dns?.Dispose();
			}

			if (tablesStream is null)
				throw new BadImageFormatException("Missing MD stream");

			if (pdbStream is not null)
				tablesStream.Initialize(pdbStream.TypeSystemTableRows, forceAllBig);
			else
				tablesStream.Initialize(null, forceAllBig);

			// The CLR reads all blob columns as 4 bytes if there's a #JTD stream but it forgets to
			// update the blob index mask so only the low 16 bits are used if BigBlob isn't set.
			// See coreclr: md/enc/metamodelrw.cpp / CMiniMdRW::InitWithLargeTables()
			if (runtime == CLRRuntimeReaderKind.CLR && forceAllBig && !tablesStream.HasBigBlob)
				blobStream?.SetOffsetMask(0xFFFF);

			// The pointer tables are used iff row count != 0
			hasFieldPtr = !tablesStream.FieldPtrTable.IsEmpty;
			hasMethodPtr = !tablesStream.MethodPtrTable.IsEmpty;
			hasParamPtr = !tablesStream.ParamPtrTable.IsEmpty;
			hasEventPtr = !tablesStream.EventPtrTable.IsEmpty;
			hasPropertyPtr = !tablesStream.PropertyPtrTable.IsEmpty;

			switch (runtime) {
			case CLRRuntimeReaderKind.CLR:
				hasDeletedFields = tablesStream.HasDelete;
				hasDeletedNonFields = tablesStream.HasDelete;
				break;

			case CLRRuntimeReaderKind.Mono:
				hasDeletedFields = true;
				hasDeletedNonFields = false;
				break;

			default:
				throw new InvalidOperationException();
			}

			if ((options & MetadataReaderOptions.ShowDeletedRows) != 0)
				hasDeletedFields = hasDeletedNonFields = false;
		}

		/// <inheritdoc/>
		public override RidList GetTypeDefRidList() {
			if (!hasDeletedNonFields)
				return base.GetTypeDefRidList();
			uint rows = tablesStream.TypeDefTable.Rows;
			var list = new List<uint>((int)rows);
			for (uint rid = 1; rid <= rows; rid++) {
				if (!tablesStream.TryReadTypeDefRow(rid, out var row))
					continue;   // Should never happen since rid is valid

				// RTSpecialName is ignored by the CLR. It's only the name that indicates
				// whether it's been deleted.
				// It's not possible to delete the global type (<Module>)
				if (rid != 1 && stringsStream.ReadNoNull(row.Name).StartsWith(DeletedName, StringComparison.Ordinal))
					continue;   // ignore this deleted row
				list.Add(rid);
			}
			return RidList.Create(list);
		}

		/// <inheritdoc/>
		public override RidList GetExportedTypeRidList() {
			if (!hasDeletedNonFields)
				return base.GetExportedTypeRidList();
			uint rows = tablesStream.ExportedTypeTable.Rows;
			var list = new List<uint>((int)rows);
			for (uint rid = 1; rid <= rows; rid++) {
				if (!tablesStream.TryReadExportedTypeRow(rid, out var row))
					continue;   // Should never happen since rid is valid

				// RTSpecialName is ignored by the CLR. It's only the name that indicates
				// whether it's been deleted.
				if (stringsStream.ReadNoNull(row.TypeName).StartsWith(DeletedName, StringComparison.Ordinal))
					continue;   // ignore this deleted row
				list.Add(rid);
			}
			return RidList.Create(list);
		}

		/// <summary>
		/// Reads the rid in a row of a pointer table. A 4-byte column can have a value with more than 24 bits: the CLR ORs it
		/// and the bits of the table, see <see cref="CodedToken.GetTokenRid"/>. If the token isn't a token of the table, it
		/// only finds events and properties, it uses the low 24 bits.
		/// See coreclr: md/enc/mdinternalrw.cpp / MDInternalRW::EnumInit(), MDInternalRW::GetEventProps()
		/// </summary>
		uint ReadPtrRow(MDTable ptrTable, uint listRid, Table table) {
			if (!tablesStream.TryReadColumn24(ptrTable, listRid, 0, out uint rid))
				return 0;
			if (runtime != CLRRuntimeReaderKind.CLR)
				return rid;
			return table is Table.Event or Table.Property ? rid & MDToken.RID_MASK : CodedToken.GetTokenRid(table, rid);
		}

		/// <summary>
		/// Converts a logical <c>Field</c> rid to a physical <c>Field</c> rid
		/// </summary>
		/// <param name="listRid">A valid rid</param>
		/// <returns>Converted rid or any invalid rid value if <paramref name="listRid"/> is invalid</returns>
		uint ToFieldRid(uint listRid) {
			if (!hasFieldPtr)
				return listRid;
			return ReadPtrRow(tablesStream.FieldPtrTable, listRid, Table.Field);
		}

		/// <summary>
		/// Converts a logical <c>Method</c> rid to a physical <c>Method</c> rid
		/// </summary>
		/// <param name="listRid">A valid rid</param>
		/// <returns>Converted rid or any invalid rid value if <paramref name="listRid"/> is invalid</returns>
		uint ToMethodRid(uint listRid) {
			if (!hasMethodPtr)
				return listRid;
			return ReadPtrRow(tablesStream.MethodPtrTable, listRid, Table.Method);
		}

		/// <summary>
		/// Converts a logical <c>Param</c> rid to a physical <c>Param</c> rid
		/// </summary>
		/// <param name="listRid">A valid rid</param>
		/// <returns>Converted rid or any invalid rid value if <paramref name="listRid"/> is invalid</returns>
		uint ToParamRid(uint listRid) {
			if (!hasParamPtr)
				return listRid;
			return ReadPtrRow(tablesStream.ParamPtrTable, listRid, Table.Param);
		}

		/// <summary>
		/// Converts a logical <c>Event</c> rid to a physical <c>Event</c> rid
		/// </summary>
		/// <param name="listRid">A valid rid</param>
		/// <returns>Converted rid or any invalid rid value if <paramref name="listRid"/> is invalid</returns>
		uint ToEventRid(uint listRid) {
			if (!hasEventPtr)
				return listRid;
			return ReadPtrRow(tablesStream.EventPtrTable, listRid, Table.Event);
		}

		/// <summary>
		/// Converts a logical <c>Property</c> rid to a physical <c>Property</c> rid
		/// </summary>
		/// <param name="listRid">A valid rid</param>
		/// <returns>Converted rid or any invalid rid value if <paramref name="listRid"/> is invalid</returns>
		uint ToPropertyRid(uint listRid) {
			if (!hasPropertyPtr)
				return listRid;
			return ReadPtrRow(tablesStream.PropertyPtrTable, listRid, Table.Property);
		}

		/// <inheritdoc/>
		public override RidList GetFieldRidList(uint typeDefRid) {
			var list = GetRidList(tablesStream.TypeDefTable, typeDefRid, 4, tablesStream.FieldTable, ptrTable: hasFieldPtr ? tablesStream.FieldPtrTable : null);
			if (list.Count == 0 || (!hasFieldPtr && !hasDeletedFields))
				return list;

			var destTable = tablesStream.FieldTable;
			var newList = new List<uint>(list.Count);
			var seen = new HashSet<uint>();
			for (int i = 0; i < list.Count; i++) {
				var rid = ToFieldRid(list[i]);
				if (destTable.IsInvalidRID(rid))
					continue;
				if (hasDeletedFields) {
					// It's a deleted row if RTSpecialName is set and name is "_Deleted".
					// The CLR reads the Field row at the list index instead of the FieldPtr row's
					// Field rid, so use the same row as the CLR.
					// See coreclr: md/enc/mdinternalrw.cpp / MDInternalRW::EnumInit() (mdtFieldDef)
					uint deletedCheckRid = runtime == CLRRuntimeReaderKind.CLR ? list[i] : rid;
					if (!tablesStream.TryReadFieldRow(deletedCheckRid, out var row))
						continue;
					if (runtime == CLRRuntimeReaderKind.CLR) {
						if ((row.Flags & (uint)FieldAttributes.RTSpecialName) != 0) {
							if (stringsStream.ReadNoNull(row.Name).StartsWith(DeletedName, StringComparison.Ordinal))
								continue;   // ignore this deleted row
						}
					}
					else {
						if ((row.Flags & (uint)(FieldAttributes.SpecialName | FieldAttributes.RTSpecialName)) == (uint)(FieldAttributes.SpecialName | FieldAttributes.RTSpecialName)) {
							if (stringsStream.ReadNoNull(row.Name) == DeletedName)
								continue;   // ignore this deleted row
						}
					}
				}
				// It's a valid non-deleted rid so add it
				// A Ptr table could map more than one list index to the same row. Only use the first one so the
				// same instance isn't added more than once to the owner's list (eg. TypeDef.Methods).
				if (seen.Add(rid))
					newList.Add(rid);
			}
			return RidList.Create(newList);
		}

		/// <inheritdoc/>
		public override RidList GetMethodRidList(uint typeDefRid) {
			var list = GetRidList(tablesStream.TypeDefTable, typeDefRid, 5, tablesStream.MethodTable, ptrTable: hasMethodPtr ? tablesStream.MethodPtrTable : null);
			if (list.Count == 0 || (!hasMethodPtr && !hasDeletedNonFields))
				return list;

			var destTable = tablesStream.MethodTable;
			var newList = new List<uint>(list.Count);
			var seen = new HashSet<uint>();
			for (int i = 0; i < list.Count; i++) {
				var rid = ToMethodRid(list[i]);
				if (destTable.IsInvalidRID(rid))
					continue;
				if (hasDeletedNonFields) {
					// It's a deleted row if RTSpecialName is set and name is "_Deleted"
					if (!tablesStream.TryReadMethodRow(rid, out var row))
						continue;   // Should never happen since rid is valid
					if ((row.Flags & (uint)MethodAttributes.RTSpecialName) != 0) {
						if (stringsStream.ReadNoNull(row.Name).StartsWith(DeletedName, StringComparison.Ordinal))
							continue;   // ignore this deleted row
					}
				}
				// It's a valid non-deleted rid so add it
				// A Ptr table could map more than one list index to the same row. Only use the first one so the
				// same instance isn't added more than once to the owner's list (eg. TypeDef.Methods).
				if (seen.Add(rid))
					newList.Add(rid);
			}
			return RidList.Create(newList);
		}

		/// <inheritdoc/>
		public override RidList GetParamRidList(uint methodRid) {
			var list = GetRidList(tablesStream.MethodTable, methodRid, 5, tablesStream.ParamTable, ptrTable: hasParamPtr ? tablesStream.ParamPtrTable : null);
			if (list.Count == 0 || !hasParamPtr)
				return list;

			var destTable = tablesStream.ParamTable;
			var newList = new List<uint>(list.Count);
			var seen = new HashSet<uint>();
			for (int i = 0; i < list.Count; i++) {
				var rid = ToParamRid(list[i]);
				if (destTable.IsInvalidRID(rid))
					continue;
				// A Ptr table could map more than one list index to the same row. Only use the first one so the
				// same instance isn't added more than once to the owner's list (eg. TypeDef.Methods).
				if (seen.Add(rid))
					newList.Add(rid);
			}
			return RidList.Create(newList);
		}

		/// <inheritdoc/>
		public override RidList GetEventRidList(uint eventMapRid) {
			var list = GetRidList(tablesStream.EventMapTable, eventMapRid, 1, tablesStream.EventTable, isEventOrPropertyList: true);
			if (list.Count == 0 || (!hasEventPtr && !hasDeletedNonFields))
				return list;

			var destTable = tablesStream.EventTable;
			var newList = new List<uint>(list.Count);
			var seen = new HashSet<uint>();
			for (int i = 0; i < list.Count; i++) {
				var rid = ToEventRid(list[i]);
				if (destTable.IsInvalidRID(rid))
					continue;
				if (hasDeletedNonFields) {
					// It's a deleted row if RTSpecialName is set and name is "_Deleted"
					if (!tablesStream.TryReadEventRow(rid, out var row))
						continue;   // Should never happen since rid is valid
					if ((row.EventFlags & (uint)EventAttributes.RTSpecialName) != 0) {
						if (stringsStream.ReadNoNull(row.Name).StartsWith(DeletedName, StringComparison.Ordinal))
							continue;   // ignore this deleted row
					}
				}
				// It's a valid non-deleted rid so add it
				// A Ptr table could map more than one list index to the same row. Only use the first one so the
				// same instance isn't added more than once to the owner's list (eg. TypeDef.Methods).
				if (seen.Add(rid))
					newList.Add(rid);
			}
			return RidList.Create(newList);
		}

		/// <inheritdoc/>
		public override RidList GetPropertyRidList(uint propertyMapRid) {
			var list = GetRidList(tablesStream.PropertyMapTable, propertyMapRid, 1, tablesStream.PropertyTable, isEventOrPropertyList: true);
			if (list.Count == 0 || (!hasPropertyPtr && !hasDeletedNonFields))
				return list;

			var destTable = tablesStream.PropertyTable;
			var newList = new List<uint>(list.Count);
			var seen = new HashSet<uint>();
			for (int i = 0; i < list.Count; i++) {
				var rid = ToPropertyRid(list[i]);
				if (destTable.IsInvalidRID(rid))
					continue;
				if (hasDeletedNonFields) {
					// It's a deleted row if RTSpecialName is set and name is "_Deleted"
					if (!tablesStream.TryReadPropertyRow(rid, out var row))
						continue;   // Should never happen since rid is valid
					if ((row.PropFlags & (uint)PropertyAttributes.RTSpecialName) != 0) {
						if (stringsStream.ReadNoNull(row.Name).StartsWith(DeletedName, StringComparison.Ordinal))
							continue;   // ignore this deleted row
					}
				}
				// It's a valid non-deleted rid so add it
				// A Ptr table could map more than one list index to the same row. Only use the first one so the
				// same instance isn't added more than once to the owner's list (eg. TypeDef.Methods).
				if (seen.Add(rid))
					newList.Add(rid);
			}
			return RidList.Create(newList);
		}

		/// <inheritdoc/>
		public override RidList GetLocalVariableRidList(uint localScopeRid) => GetRidList(tablesStream.LocalScopeTable, localScopeRid, 2, tablesStream.LocalVariableTable);

		/// <inheritdoc/>
		public override RidList GetLocalConstantRidList(uint localScopeRid) => GetRidList(tablesStream.LocalScopeTable, localScopeRid, 3, tablesStream.LocalConstantTable);

		/// <summary>
		/// Gets a rid list (eg. field list)
		/// </summary>
		/// <param name="tableSource">Source table, eg. <c>TypeDef</c></param>
		/// <param name="tableSourceRid">Row ID in <paramref name="tableSource"/></param>
		/// <param name="colIndex">Column index in <paramref name="tableSource"/>, eg. 4 for <c>TypeDef.FieldList</c></param>
		/// <param name="tableDest">Destination table, eg. <c>Field</c></param>
		/// <param name="isEventOrPropertyList"><c>true</c> if it's an event or property list</param>
		/// <param name="ptrTable">The pointer table of <paramref name="tableDest"/>, eg. <c>FieldPtr</c>, or <c>null</c>
		/// if it has none or if it's an event or property list (they always end at the last row of <paramref name="tableDest"/>)</param>
		/// <returns>A new <see cref="RidList"/> instance</returns>
		RidList GetRidList(MDTable tableSource, uint tableSourceRid, int colIndex, MDTable tableDest, bool isEventOrPropertyList = false, MDTable? ptrTable = null) {
			var column = tableSource.TableInfo.Columns[colIndex];
			if (!tablesStream.TryReadColumn24(tableSource, tableSourceRid, column, out uint startRid))
				return RidList.Empty;
			bool hasNext = tablesStream.TryReadColumn24(tableSource, tableSourceRid + 1, column, out uint nextListRid);
			// The CLR ORs the rids and the table bits. It doesn't read event and property lists with such rids.
			if (!isEventOrPropertyList && runtime == CLRRuntimeReaderKind.CLR) {
				// The offset of a row in the pointer table is 32 bits: (rid - 1) * 4. The 2 high bits of the rid are lost.
				// See coreclr: md/runtime/recordpool.cpp / RecordPool::GetRecord()
				if (ptrTable is not null && startRid >> 30 == nextListRid >> 30) {
					startRid &= 0x3FFFFFFF;
					nextListRid &= 0x3FFFFFFF;
				}
				startRid = CodedToken.GetTokenRid(tableDest.Table, startRid);
				nextListRid = CodedToken.GetTokenRid(tableDest.Table, nextListRid);
			}
			uint lastRid = tableDest.Rows + 1;
			// The CLR uses 1 if the event/property list is 0. If it's the last row or if the next row's
			// list is 0 (END_OF_TABLE), the end rid is 0 so the list is empty. Mono doesn't (it returns no rows).
			// See coreclr: md/enc/mdinternalrw.cpp / MDInternalRW::EnumInit() and
			// md/enc/metamodelrw.cpp / CMiniMdRW::Impl_GetEndRidForColumn()
			if (startRid == 0 && isEventOrPropertyList && runtime == CLRRuntimeReaderKind.CLR && hasNext && nextListRid != 0)
				startRid = 1;
			// If there's a pointer table, the list has rows of the pointer table, which can have more rows than
			// tableDest. The CLR reads all pointer rows up to the next row's list. Only the list of the last row (or
			// of a row before an END_OF_TABLE list) ends after the last row of tableDest, see
			// Impl_GetEndRidForColumn(). The CLR fails if the next row's list is after the last pointer row, we
			// return the rows that exist.
			// Event and property lists have no ptrTable here: MDInternalRW::EnumInit() ends them at the last row of
			// the Event/Property table (ulMax), also if there's a pointer table.
			uint maxRid = lastRid;
			if (ptrTable is not null && runtime == CLRRuntimeReaderKind.CLR && ptrTable.Rows + 1 > maxRid)
				maxRid = ptrTable.Rows + 1;
			if (startRid == 0 || startRid >= maxRid)
				return RidList.Empty;
			uint endRid = hasNext && nextListRid != 0 ? nextListRid : lastRid;
			if (endRid < startRid)
				endRid = startRid;
			if (endRid > maxRid)
				endRid = maxRid;
			return RidList.Create(startRid, endRid - startRid);
		}

		/// <inheritdoc/>
		protected override uint BinarySearch(MDTable tableSource, int keyColIndex, uint key) {
			// If the table isn't sorted, it finds other rows than the CLR's search
			if (runtime == CLRRuntimeReaderKind.Mono)
				return MonoBinarySearch(tableSource, keyColIndex, key);
			var keyColumn = tableSource.TableInfo.Columns[keyColIndex];
			uint ridLo = 1, ridHi = tableSource.Rows;
			while (ridLo <= ridHi) {
				uint rid = ridLo + (ridHi - ridLo) / 2;
				if (!tablesStream.TryReadColumn24(tableSource, rid, keyColumn, out uint key2))
					break;  // Never happens since rid is valid
				if (key == key2)
					return rid;
				if (key2 > key)
					ridHi = rid - 1;
				else
					ridLo = rid + 1;
			}

			if (tableSource.Table == Table.GenericParam && !tablesStream.IsSorted(tableSource))
				return LinearSearch(tableSource, keyColIndex, key);

			return 0;
		}

		uint LinearSearch(MDTable tableSource, int keyColIndex, uint key) {
			if (tableSource is null)
				return 0;
			var keyColumn = tableSource.TableInfo.Columns[keyColIndex];
			for (uint rid = 1; rid <= tableSource.Rows; rid++) {
				if (!tablesStream.TryReadColumn24(tableSource, rid, keyColumn, out uint key2))
					break;  // Never happens since rid is valid
				if (key == key2)
					return rid;
			}
			return 0;
		}

		/// <inheritdoc/>
		protected override RidList FindAllRowsUnsorted(MDTable tableSource, int keyColIndex, uint key) {
			// The CLR doesn't handle an unsorted GenericParam table like the other tables: it finds one row of the owner and
			// only uses the rows of the owner that are next to it.
			// See coreclr: md/inc/metamodel.h / CMiniMdTemplate<>::SearchTableForMultipleRows()
			if (tablesStream.IsSorted(tableSource) || (tableSource.Table == Table.GenericParam && runtime == CLRRuntimeReaderKind.CLR))
				return FindAllRows(tableSource, keyColIndex, key);
			// The CLR compares the tokens in these tables, not the values of the column
			// See coreclr: md/enc/metamodelrw.cpp / CMiniMdRW::FindMethodSemanticsHelper(), CMiniMdRW::FindMethodImplHelper()
			Func<uint, uint>? getKey = null;
			if (runtime == CLRRuntimeReaderKind.CLR && tableSource.Table is Table.MethodSemantics or Table.MethodImpl) {
				var columnSize = tableSource.TableInfo.Columns[keyColIndex].ColumnSize;
				getKey = value => GetClrToken(columnSize, value);
				key = getKey(key);
			}
			SortedTable? sortedTable;
			theLock.Enter();
			try {
				sortedTables.TryGetValue(tableSource.Table, out sortedTable);
			}
			finally {
				theLock.Exit();
			}
			if (sortedTable is null) {
				// Not in the lock: it can call the user's IColumnReader, which can call this class
				sortedTable = new SortedTable(tablesStream, tableSource, keyColIndex, getKey);
				theLock.Enter();
				try {
					sortedTables[tableSource.Table] = sortedTable;
				}
				finally {
					theLock.Exit();
				}
			}
			return sortedTable.FindAllRows(key);
		}

		// Mono does a binary search in the EventMap and the PropertyMap table too. The CLR doesn't: it uses the
		// first row of a type.
		// See mono: metadata/metadata.c / mono_metadata_events_from_typedef(), mono_metadata_properties_from_typedef()
		/// <inheritdoc/>
		public override uint GetEventMapRid(uint typeDefRid) =>
			runtime == CLRRuntimeReaderKind.Mono ? MonoBinarySearch(tablesStream.EventMapTable, 0, typeDefRid) : base.GetEventMapRid(typeDefRid);

		/// <inheritdoc/>
		public override uint GetPropertyMapRid(uint typeDefRid) =>
			runtime == CLRRuntimeReaderKind.Mono ? MonoBinarySearch(tablesStream.PropertyMapTable, 0, typeDefRid) : base.GetPropertyMapRid(typeDefRid);

		/// <inheritdoc/>
		public override RidList GetGenericParamConstraintRidList(uint genericParamRid) =>
			runtime == CLRRuntimeReaderKind.Mono ? MonoGetGenericParamConstraintRidList(genericParamRid) : base.GetGenericParamConstraintRidList(genericParamRid);

		/// <inheritdoc/>
		protected override uint FindRowUnsorted(MDTable tableSource, int keyColIndex, uint key) {
			// Mono always does a binary search, even if it's the #- stream and the table isn't sorted
			if (runtime == CLRRuntimeReaderKind.Mono)
				return MonoBinarySearch(tableSource, keyColIndex, key);
			if (!tablesStream.IsSorted(tableSource) && UsesHashLookupIfUnsorted(tableSource.Table))
				return GenericFindWithHash(tableSource, keyColIndex, key);
			var list = FindAllRowsUnsorted(tableSource, keyColIndex, key);
			if (list.Count == 0)
				return 0;
			return list[0];
		}

		// If the table isn't sorted, the CLR does a linear search if there are less than 25 rows,
		// else it creates a hash table and returns the last matching row. The rows are added to the
		// front of the hash chains so the matching row with the highest rid is found first.
		// It doesn't compare the raw column values, it compares the tokens returned by
		// CMiniMdRW::GetToken() so different column values can match the same token.
		// See coreclr: md/enc/metamodelrw.cpp / CMiniMdRW::GenericFindWithHash()
		uint GenericFindWithHash(MDTable tableSource, int keyColIndex, uint key) {
			var column = tableSource.TableInfo.Columns[keyColIndex];
			Dictionary<uint, uint>? tokenToRid;
			theLock.Enter();
			try {
				clrTokenToRidTables.TryGetValue(tableSource.Table, out tokenToRid);
			}
			finally {
				theLock.Exit();
			}
			if (tokenToRid is null) {
				// Not in the lock, see FindAllRowsUnsorted()
				tokenToRid = CreateClrTokenToRidTable(tableSource, column);
				theLock.Enter();
				try {
					clrTokenToRidTables[tableSource.Table] = tokenToRid;
				}
				finally {
					theLock.Exit();
				}
			}
			return tokenToRid.TryGetValue(GetClrToken(column.ColumnSize, key), out uint rid) ? rid : 0;
		}

		Dictionary<uint, uint> CreateClrTokenToRidTable(MDTable tableSource, ColumnInfo column) {
			bool useLastMatch = tableSource.Rows >= HashLookupRowCountThreshold;
			var tokenToRid = new Dictionary<uint, uint>();
			for (uint rid = 1; rid <= tableSource.Rows; rid++) {
				if (!tablesStream.TryReadColumn24(tableSource, rid, column, out uint value))
					break;  // Never happens since rid is valid
				uint token = GetClrToken(column.ColumnSize, value);
				if (useLastMatch || !tokenToRid.ContainsKey(token))
					tokenToRid[token] = rid;
			}
			return tokenToRid;
		}

		// Converts a column value to a token like coreclr: md/enc/metamodelrw.cpp / CMiniMdRW::GetToken().
		// The rid isn't masked so its high bits are ORed with the table bits.
		static uint GetClrToken(ColumnSize columnSize, uint value) {
			if (columnSize is >= ColumnSize.Module and <= ColumnSize.CustomDebugInformation)
				return value | ((uint)(columnSize - ColumnSize.Module) << 24);
			var codedToken = columnSize switch {
				ColumnSize.HasConstant => CodedToken.HasConstant,
				ColumnSize.HasFieldMarshal => CodedToken.HasFieldMarshal,
				ColumnSize.MemberForwarded => CodedToken.MemberForwarded,
				ColumnSize.HasSemantic => CodedToken.HasSemantic,
				_ => throw new InvalidOperationException($"Unexpected ColumnSize: {columnSize}"),
			};
			// coreclr: md/inc/metamodel.h / CMiniMdBase::decodeToken()
			var tableTypes = codedToken.TableTypes;
			uint tag = value & ((1U << codedToken.Bits) - 1);
			if (tag >= (uint)tableTypes.Length)
				return (uint)tableTypes[0] << 24;
			return (value >> codedToken.Bits) | ((uint)tableTypes[tag] << 24);
		}

		// coreclr: md/enc/metamodelrw.cpp / INDEX_ROW_COUNT_THRESHOLD
		const uint HashLookupRowCountThreshold = 25;

		// The CLR uses CMiniMdRW::GenericFindWithHash() to find a row in these tables if the table
		// isn't sorted. The NestedClass table isn't included since the CLR uses a virtual sort
		// table (which returns the matching row with the lowest rid) to find its rows.
		static bool UsesHashLookupIfUnsorted(Table table) => table switch {
			Table.Constant or Table.FieldMarshal or Table.ClassLayout or Table.FieldLayout or Table.ImplMap or Table.FieldRVA => true,
			_ => false,
		};
	}
}
