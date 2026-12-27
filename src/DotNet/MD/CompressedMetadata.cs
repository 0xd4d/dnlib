// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.MD {
	/// <summary>
	/// Used when a #~ stream is present in the metadata
	/// </summary>
	sealed class CompressedMetadata : MetadataBase {
		readonly CLRRuntimeReaderKind runtime;

		/// <inheritdoc/>
		public override bool IsCompressed => true;

		/// <inheritdoc/>
		public CompressedMetadata(IPEImage peImage, ImageCor20Header cor20Header, MetadataHeader mdHeader, CLRRuntimeReaderKind runtime)
			: base(peImage, cor20Header, mdHeader) => this.runtime = runtime;

		/// <inheritdoc/>
		internal CompressedMetadata(MetadataHeader mdHeader, bool isStandalonePortablePdb, CLRRuntimeReaderKind runtime)
			: base(mdHeader, isStandalonePortablePdb) => this.runtime = runtime;

		/// <inheritdoc/>
		protected override void InitializeInternal(DataReaderFactory mdReaderFactory, uint metadataBaseOffset) {
			DotNetStream? dns = null;
			var newAllStreams = new List<DotNetStream>(allStreams);
			bool forceAllBig = false;
			try {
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
						if (runtime == CLRRuntimeReaderKind.Mono) {
							forceAllBig = true;
							continue;
						}
						break;
					}
					dns = new CustomDotNetStream(mdReaderFactory, metadataBaseOffset, sh);
					newAllStreams.Add(dns);
					dns = null;
				}
			}
			finally {
				dns?.Dispose();
				newAllStreams.Reverse();
				allStreams = newAllStreams;
			}

			if (tablesStream is null)
				throw new BadImageFormatException("Missing MD stream");

			if (pdbStream is not null)
				tablesStream.Initialize(pdbStream.TypeSystemTableRows, forceAllBig);
			else
				tablesStream.Initialize(null, forceAllBig);
		}

		/// <inheritdoc/>
		public override RidList GetFieldRidList(uint typeDefRid) => GetRidList(tablesStream.TypeDefTable, typeDefRid, 4, tablesStream.FieldTable);

		/// <inheritdoc/>
		public override RidList GetMethodRidList(uint typeDefRid) => GetRidList(tablesStream.TypeDefTable, typeDefRid, 5, tablesStream.MethodTable);

		/// <inheritdoc/>
		public override RidList GetParamRidList(uint methodRid) => GetRidList(tablesStream.MethodTable, methodRid, 5, tablesStream.ParamTable);

		/// <inheritdoc/>
		public override RidList GetEventRidList(uint eventMapRid) => GetRidList(tablesStream.EventMapTable, eventMapRid, 1, tablesStream.EventTable, isEventOrPropertyList: true);

		/// <inheritdoc/>
		public override RidList GetPropertyRidList(uint propertyMapRid) => GetRidList(tablesStream.PropertyMapTable, propertyMapRid, 1, tablesStream.PropertyTable, isEventOrPropertyList: true);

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
		/// <returns>A new <see cref="RidList"/> instance</returns>
		RidList GetRidList(MDTable tableSource, uint tableSourceRid, int colIndex, MDTable tableDest, bool isEventOrPropertyList = false) {
			var column = tableSource.TableInfo.Columns[colIndex];
			if (!tablesStream.TryReadColumn24(tableSource, tableSourceRid, column, out uint startRid))
				return RidList.Empty;
			bool hasNext = tablesStream.TryReadColumn24(tableSource, tableSourceRid + 1, column, out uint nextListRid);
			// The CLR ORs the rids and the table bits. It doesn't read event and property lists with such rids.
			if (!isEventOrPropertyList && runtime == CLRRuntimeReaderKind.CLR) {
				startRid = CodedToken.GetTokenRid(tableDest.Table, startRid);
				nextListRid = CodedToken.GetTokenRid(tableDest.Table, nextListRid);
			}
			uint lastRid = tableDest.Rows + 1;
			// The CLR uses 1 if the event/property list is 0. Mono doesn't (it returns no rows).
			// See coreclr: md/runtime/mdinternalro.cpp / MDInternalRO::EnumInit()
			bool startWasZero = false;
			if (startRid == 0 && isEventOrPropertyList && runtime == CLRRuntimeReaderKind.CLR) {
				startRid = 1;
				startWasZero = true;
			}
			if (startRid == 0 || startRid >= lastRid)
				return RidList.Empty;
			// If the start was 0, the CLR uses the next row's value (0) as the end so the list is empty.
			uint endRid = !hasNext || (nextListRid == 0 && tableDest.Rows == 0xFFFF && !startWasZero) ? lastRid : nextListRid;
			if (endRid < startRid)
				endRid = startRid;
			if (endRid > lastRid)
				endRid = lastRid;
			return RidList.Create(startRid, endRid - startRid);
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
			if (runtime == CLRRuntimeReaderKind.Mono)
				return MonoBinarySearch(tableSource, keyColIndex, key);
			return base.FindRowUnsorted(tableSource, keyColIndex, key);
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

			return 0;
		}
	}
}
