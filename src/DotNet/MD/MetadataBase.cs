// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.MD {
	/// <summary>
	/// Common base class for #~ and #- metadata classes
	/// </summary>
	abstract class MetadataBase : Metadata {
		/// <summary>
		/// The PE image
		/// </summary>
		protected IPEImage? peImage;

		/// <summary>
		/// The .NET header
		/// </summary>
		protected ImageCor20Header? cor20Header;

		/// <summary>
		/// The MD header
		/// </summary>
		protected MetadataHeader mdHeader;

		/// <summary>
		/// The #Strings stream
		/// </summary>
		protected StringsStream stringsStream = null!;

		/// <summary>
		/// The #US stream
		/// </summary>
		protected USStream usStream = null!;

		/// <summary>
		/// The #Blob stream
		/// </summary>
		protected BlobStream blobStream = null!;

		/// <summary>
		/// The #GUID stream
		/// </summary>
		protected GuidStream guidStream = null!;

		/// <summary>
		/// The #~ or #- stream
		/// </summary>
		protected TablesStream tablesStream = null!;

		/// <summary>
		/// The #Pdb stream
		/// </summary>
		protected PdbStream? pdbStream;

		/// <summary>
		/// All the streams that are present in the PE image
		/// </summary>
		protected IList<DotNetStream> allStreams;

		public override bool IsStandalonePortablePdb => isStandalonePortablePdb;
		/// <summary><c>true</c> if this is standalone Portable PDB metadata</summary>
		protected readonly bool isStandalonePortablePdb;
		/// <summary>The runtime whose rules are used to read the metadata</summary>
		private protected readonly CLRRuntimeReaderKind runtime;

		uint[]? fieldRidToTypeDefRid;
		uint[]? methodRidToTypeDefRid;
		uint[]? eventRidToTypeDefRid;
		uint[]? propertyRidToTypeDefRid;
		GenericParamOwners? gpOwners;
		uint[]? gpcRidToOwnerRid;
		uint[]? paramRidToOwnerRid;
		Dictionary<uint, List<uint>>? typeDefRidToNestedClasses;
		StrongBox<RidList>? nonNestedTypes;

		DataReaderFactory? mdReaderFactoryToDisposeLater;

		/// <summary>
		/// Sorts a table by key column
		/// </summary>
		protected sealed class SortedTable {
			RowInfo[] rows = null!;

			/// <summary>
			/// Remembers <c>rid</c> and key
			/// </summary>
			[DebuggerDisplay("{rid} {key}")]
			readonly struct RowInfo : IComparable<RowInfo> {
				public readonly uint rid;
				public readonly uint key;

				/// <summary>
				/// Constructor
				/// </summary>
				/// <param name="rid">Row ID</param>
				/// <param name="key">Key</param>
				public RowInfo(uint rid, uint key) {
					this.rid = rid;
					this.key = key;
				}

				public int CompareTo(RowInfo other) {
					if (key < other.key)
						return -1;
					if (key > other.key)
						return 1;
					return rid.CompareTo(other.rid);
				}
			}

			/// <summary>
			/// Constructor
			/// </summary>
			/// <param name="tablesStream">Tables stream</param>
			/// <param name="mdTable">The MD table</param>
			/// <param name="keyColIndex">Index of key column</param>
			/// <param name="getKey">Converts a value of the key column to the key, or <c>null</c> if it's the key</param>
			public SortedTable(TablesStream tablesStream, MDTable mdTable, int keyColIndex, Func<uint, uint>? getKey = null) {
				InitializeKeys(tablesStream, mdTable, keyColIndex, getKey);
				Array.Sort(rows);
			}

			void InitializeKeys(TablesStream tablesStream, MDTable mdTable, int keyColIndex, Func<uint, uint>? getKey) {
				var keyColumn = mdTable.TableInfo.Columns[keyColIndex];
				Debug2.Assert(keyColumn.Size is 2 or 4);
				rows = new RowInfo[mdTable.Rows + 1];
				if (mdTable.Rows == 0)
					return;
				if (tablesStream.ColumnReader is not null) {
					for (uint i = 1; i <= mdTable.Rows; i++) {
						bool b = tablesStream.TryReadColumn24(mdTable, i, keyColumn, out uint value);
						Debug.Assert(b);
						rows[i] = new RowInfo(i, getKey is null ? value : getKey(value));
					}
					return;
				}
				var reader = mdTable.DataReader;
				reader.Position = (uint)keyColumn.Offset;
				uint increment = (uint)(mdTable.TableInfo.RowSize - keyColumn.Size);
				for (uint i = 1; i <= mdTable.Rows; i++) {
					uint value = keyColumn.Unsafe_Read24(ref reader);
					rows[i] = new RowInfo(i, getKey is null ? value : getKey(value));
					if (i < mdTable.Rows)
						reader.Position += increment;
				}
			}

			/// <summary>
			/// Binary searches for a row with a certain key
			/// </summary>
			/// <param name="key">The key</param>
			/// <returns>The row or 0 if not found</returns>
			int BinarySearch(uint key) {
				int lo = 1, hi = rows.Length - 1;
				while (lo <= hi && hi != -1) {
					int curr = lo + (hi - lo) / 2;
					uint key2 = rows[curr].key;
					if (key == key2)
						return curr;
					if (key2 > key)
						hi = curr - 1;
					else
						lo = curr + 1;
				}

				return 0;
			}

			/// <summary>
			/// Find all rids that contain <paramref name="key"/>
			/// </summary>
			/// <param name="key">The key</param>
			/// <returns>A new <see cref="RidList"/> instance</returns>
			public RidList FindAllRows(uint key) {
				int startIndex = BinarySearch(key);
				if (startIndex == 0)
					return RidList.Empty;
				int endIndex = startIndex + 1;
				for (; startIndex > 1; startIndex--) {
					if (key != rows[startIndex - 1].key)
						break;
				}
				for (; endIndex < rows.Length; endIndex++) {
					if (key != rows[endIndex].key)
						break;
				}
				var list = new List<uint>(endIndex - startIndex);
				for (int i = startIndex; i < endIndex; i++)
					list.Add(rows[i].rid);
				return RidList.Create(list);
			}
		}
		SortedTable? eventMapSortedTable;
		SortedTable? propertyMapSortedTable;
		SortedTable? monoConstraintSortedTable;

		// peImage and cor20Header are only null in standalone portable PDB metadata, which is only used
		// internally by the portable PDB reader and is never returned to the caller
		public override ImageCor20Header ImageCor20Header => cor20Header!;
		public override uint Version => ((uint)mdHeader.MajorVersion << 16) | mdHeader.MinorVersion;
		public override string VersionString => mdHeader.VersionString;
		public override IPEImage PEImage => peImage!;
		public override MetadataHeader MetadataHeader => mdHeader;
		public override StringsStream StringsStream => stringsStream;
		public override USStream USStream => usStream;
		public override BlobStream BlobStream => blobStream;
		public override GuidStream GuidStream => guidStream;
		public override TablesStream TablesStream => tablesStream;
		public override PdbStream? PdbStream => pdbStream;
		public override IList<DotNetStream> AllStreams => allStreams;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="peImage">The PE image</param>
		/// <param name="cor20Header">The .NET header</param>
		/// <param name="mdHeader">The MD header</param>
		/// <param name="runtime">The runtime whose rules are used to read the metadata</param>
		protected MetadataBase(IPEImage peImage, ImageCor20Header cor20Header, MetadataHeader mdHeader, CLRRuntimeReaderKind runtime) {
			try {
				allStreams = [];
				this.peImage = peImage;
				this.cor20Header = cor20Header;
				this.mdHeader = mdHeader;
				this.runtime = runtime;
				isStandalonePortablePdb = false;
			}
			catch {
				peImage?.Dispose();
				throw;
			}
		}

		internal MetadataBase(MetadataHeader mdHeader, bool isStandalonePortablePdb, CLRRuntimeReaderKind runtime) {
			allStreams = [];
			peImage = null;
			cor20Header = null;
			this.mdHeader = mdHeader;
			this.isStandalonePortablePdb = isStandalonePortablePdb;
			this.runtime = runtime;
		}

		/// <summary>
		/// Initializes the metadata, tables, streams
		/// </summary>
		public void Initialize(DataReaderFactory? mdReaderFactory) {
			mdReaderFactoryToDisposeLater = mdReaderFactory;
			uint metadataBaseOffset;
			if (peImage is not null) {
				Debug2.Assert(cor20Header is not null);
				metadataBaseOffset = (uint)peImage.ToFileOffset(cor20Header.Metadata.VirtualAddress);
				// It's not null if the end of the metadata isn't in the file
				mdReaderFactory ??= peImage.DataReaderFactory;
			}
			else {
				Debug2.Assert(mdReaderFactory is not null);
				metadataBaseOffset = 0;
			}
			InitializeInternal(mdReaderFactory, metadataBaseOffset);

			if (tablesStream is null)
				throw new BadImageFormatException("Missing MD stream");
			if (isStandalonePortablePdb && pdbStream is null)
				throw new BadImageFormatException("Missing #Pdb stream");
			InitializeNonExistentHeaps();
		}

		/// <summary>
		/// Creates empty heap objects if they're not present in the metadata
		/// </summary>
		protected void InitializeNonExistentHeaps() {
			stringsStream ??= new StringsStream();
			usStream ??= new USStream();
			blobStream ??= new BlobStream();
			guidStream ??= new GuidStream();
		}

		/// <summary>
		/// Called by <see cref="Initialize(DataReaderFactory)"/>
		/// </summary>
		protected abstract void InitializeInternal(DataReaderFactory mdReaderFactory, uint metadataBaseOffset);

		public override RidList GetTypeDefRidList() => RidList.Create(1, tablesStream.TypeDefTable.Rows);
		public override RidList GetExportedTypeRidList() => RidList.Create(1, tablesStream.ExportedTypeTable.Rows);

		/// <summary>
		/// Binary searches the table for a <c>rid</c> whose key column at index
		/// <paramref name="keyColIndex"/> is equal to <paramref name="key"/>.
		/// </summary>
		/// <param name="tableSource">Table to search</param>
		/// <param name="keyColIndex">Key column index</param>
		/// <param name="key">Key</param>
		/// <returns>The <c>rid</c> of the found row, or 0 if none found</returns>
		protected abstract uint BinarySearch(MDTable tableSource, int keyColIndex, uint key);

		/// <summary>
		/// Finds all rows owned by <paramref name="key"/> in table <paramref name="tableSource"/>
		/// whose index is <paramref name="keyColIndex"/>
		/// </summary>
		/// <param name="tableSource">Table to search</param>
		/// <param name="keyColIndex">Key column index</param>
		/// <param name="key">Key</param>
		/// <returns>A <see cref="RidList"/> instance</returns>
		protected RidList FindAllRows(MDTable tableSource, int keyColIndex, uint key) {
			uint startRid = BinarySearch(tableSource, keyColIndex, key);
			if (tableSource.IsInvalidRID(startRid))
				return RidList.Empty;
			uint endRid = startRid + 1;
			var column = tableSource.TableInfo.Columns[keyColIndex];
			for (; startRid > 1; startRid--) {
				if (!tablesStream.TryReadColumn24(tableSource, startRid - 1, column, out uint key2))
					break;  // Should never happen since startRid is valid
				if (key != key2)
					break;
			}
			for (; endRid <= tableSource.Rows; endRid++) {
				if (!tablesStream.TryReadColumn24(tableSource, endRid, column, out uint key2))
					break;  // Should never happen since endRid is valid
				if (key != key2)
					break;
			}
			return RidList.Create(startRid, endRid - startRid);
		}

		/// <summary>
		/// Finds all rows owned by <paramref name="key"/> in table <paramref name="tableSource"/>
		/// whose index is <paramref name="keyColIndex"/>. Should be called if <paramref name="tableSource"/>
		/// could be unsorted.
		/// </summary>
		/// <param name="tableSource">Table to search</param>
		/// <param name="keyColIndex">Key column index</param>
		/// <param name="key">Key</param>
		/// <returns>A <see cref="RidList"/> instance</returns>
		protected virtual RidList FindAllRowsUnsorted(MDTable tableSource, int keyColIndex, uint key) => FindAllRows(tableSource, keyColIndex, key);

		/// <summary>
		/// Finds a row owned by <paramref name="key"/> in table <paramref name="tableSource"/>
		/// whose index is <paramref name="keyColIndex"/>. Should be called if <paramref name="tableSource"/>
		/// could be unsorted. If there are duplicate rows, the same row that the runtime would use is returned,
		/// which isn't necessarily the first one.
		/// </summary>
		/// <param name="tableSource">Table to search</param>
		/// <param name="keyColIndex">Key column index</param>
		/// <param name="key">Key</param>
		/// <returns>The <c>rid</c> of the found row, or 0 if none found</returns>
		protected virtual uint FindRowUnsorted(MDTable tableSource, int keyColIndex, uint key) {
			// The CLR does a binary search and returns the first matching row it finds. It doesn't
			// look for the first matching row if there are duplicates.
			uint rid = BinarySearch(tableSource, keyColIndex, key);
			return tableSource.IsInvalidRID(rid) ? 0 : rid;
		}

		/// <summary>
		/// Binary searches the table for a <c>rid</c> whose key column at index <paramref name="keyColIndex"/>
		/// is equal to <paramref name="key"/>. The same algorithm as Mono's binary search is used, so the
		/// same row is returned if there are duplicate rows, which isn't necessarily the first one or the
		/// one the CLR would return. Mono uses it even if the table isn't sorted.
		/// See mono: mono/utils/bsearch.c / mono_binary_search()
		/// </summary>
		/// <param name="tableSource">Table to search</param>
		/// <param name="keyColIndex">Key column index</param>
		/// <param name="key">Key</param>
		/// <returns>The <c>rid</c> of the found row, or 0 if none found</returns>
		protected uint MonoBinarySearch(MDTable tableSource, int keyColIndex, uint key) {
			var keyColumn = tableSource.TableInfo.Columns[keyColIndex];
			uint baseIndex = 0;
			for (uint lim = tableSource.Rows; lim != 0; lim >>= 1) {
				uint index = baseIndex + (lim >> 1);
				if (!tablesStream.TryReadColumn24(tableSource, index + 1, keyColumn, out uint key2))
					break;  // Never happens since rid is valid
				if (key == key2)
					return index + 1;
				if (key > key2) {
					baseIndex = index + 1;
					lim--;
				}
			}
			return 0;
		}

		public override RidList GetInterfaceImplRidList(uint typeDefRid) => FindAllRowsUnsorted(tablesStream.InterfaceImplTable, 0, typeDefRid);

		public override RidList GetGenericParamRidList(Table table, uint rid) {
			if (!CodedToken.TypeOrMethodDef.Encode(new MDToken(table, rid), out uint codedToken))
				return RidList.Empty;
			return FindAllRowsUnsorted(tablesStream.GenericParamTable, 2, codedToken);
		}

		public override RidList GetGenericParamConstraintRidList(uint genericParamRid) =>
			runtime == CLRRuntimeReaderKind.Mono ? MonoGetGenericParamConstraintRidList(genericParamRid) :
			FindAllRowsUnsorted(tablesStream.GenericParamConstraintTable, 0, genericParamRid);

		/// <summary>
		/// Finds the constraints of a generic parameter like Mono does: it reads the whole table and uses the first block
		/// of rows of the parameter. Only .NET's version of Mono does a binary search, like in the other tables. That finds
		/// the same rows or none, unless a parameter has two blocks.
		/// See mono: metadata/metadata.c / get_constraints()
		/// </summary>
		/// <param name="genericParamRid"><c>GenericParam</c> rid</param>
		RidList MonoGetGenericParamConstraintRidList(uint genericParamRid) {
			if (monoConstraintSortedTable is null)
				Interlocked.CompareExchange(ref monoConstraintSortedTable, new SortedTable(tablesStream, tablesStream.GenericParamConstraintTable, 0), null);
			var list = monoConstraintSortedTable.FindAllRows(genericParamRid);
			if (list.Count == 0)
				return list;
			int count = 1;
			while (count < list.Count && list[count] == list[count - 1] + 1)
				count++;
			return RidList.Create(list[0], (uint)count);
		}

		public override RidList GetCustomAttributeRidList(Table table, uint rid) {
			if (!CodedToken.HasCustomAttribute.Encode(new MDToken(table, rid), out uint codedToken))
				return RidList.Empty;
			return FindAllRowsUnsorted(tablesStream.CustomAttributeTable, 0, codedToken);
		}

		public override RidList GetDeclSecurityRidList(Table table, uint rid) {
			if (!CodedToken.HasDeclSecurity.Encode(new MDToken(table, rid), out uint codedToken))
				return RidList.Empty;
			return FindAllRowsUnsorted(tablesStream.DeclSecurityTable, 1, codedToken);
		}

		public override RidList GetMethodSemanticsRidList(Table table, uint rid) {
			if (!CodedToken.HasSemantic.Encode(new MDToken(table, rid), out uint codedToken))
				return RidList.Empty;
			return FindAllRowsUnsorted(tablesStream.MethodSemanticsTable, 2, codedToken);
		}

		public override RidList GetMethodImplRidList(uint typeDefRid) => FindAllRowsUnsorted(tablesStream.MethodImplTable, 0, typeDefRid);

		public override uint GetClassLayoutRid(uint typeDefRid) => FindRowUnsorted(tablesStream.ClassLayoutTable, 2, typeDefRid);

		public override uint GetFieldLayoutRid(uint fieldRid) => FindRowUnsorted(tablesStream.FieldLayoutTable, 1, fieldRid);

		public override uint GetFieldMarshalRid(Table table, uint rid) {
			if (!CodedToken.HasFieldMarshal.Encode(new MDToken(table, rid), out uint codedToken))
				return 0;
			return FindRowUnsorted(tablesStream.FieldMarshalTable, 0, codedToken);
		}

		public override uint GetFieldRVARid(uint fieldRid) => FindRowUnsorted(tablesStream.FieldRVATable, 1, fieldRid);

		public override uint GetImplMapRid(Table table, uint rid) {
			if (!CodedToken.MemberForwarded.Encode(new MDToken(table, rid), out uint codedToken))
				return 0;
			return FindRowUnsorted(tablesStream.ImplMapTable, 1, codedToken);
		}

		public override uint GetNestedClassRid(uint typeDefRid) => FindRowUnsorted(tablesStream.NestedClassTable, 0, typeDefRid);

		public override uint GetEventMapRid(uint typeDefRid) {
			// Mono does a binary search in the EventMap and the PropertyMap table too. The CLR doesn't: it uses the
			// first row of a type.
			// See mono: metadata/metadata.c / mono_metadata_events_from_typedef(), mono_metadata_properties_from_typedef()
			if (runtime == CLRRuntimeReaderKind.Mono)
				return MonoBinarySearch(tablesStream.EventMapTable, 0, typeDefRid);
			// The EventMap and PropertyMap tables can only be trusted to be sorted if it's
			// an NGen image and it's the normal #- stream. The IsSorted bit must not be used
			// to check whether the tables are sorted. See coreclr: md/inc/metamodel.h / IsVerified()
			if (eventMapSortedTable is null)
				Interlocked.CompareExchange(ref eventMapSortedTable, new SortedTable(tablesStream, tablesStream.EventMapTable, 0), null);
			var list = eventMapSortedTable.FindAllRows(typeDefRid);
			return list.Count == 0 ? 0 : list[0];
		}

		public override uint GetPropertyMapRid(uint typeDefRid) {
			if (runtime == CLRRuntimeReaderKind.Mono)
				return MonoBinarySearch(tablesStream.PropertyMapTable, 0, typeDefRid);
			// Always unsorted, see comment in GetEventMapRid() above
			if (propertyMapSortedTable is null)
				Interlocked.CompareExchange(ref propertyMapSortedTable, new SortedTable(tablesStream, tablesStream.PropertyMapTable, 0), null);
			var list = propertyMapSortedTable.FindAllRows(typeDefRid);
			return list.Count == 0 ? 0 : list[0];
		}

		public override uint GetConstantRid(Table table, uint rid) {
			if (!CodedToken.HasConstant.Encode(new MDToken(table, rid), out uint codedToken))
				return 0;
			return FindRowUnsorted(tablesStream.ConstantTable, 2, codedToken);
		}

		public override uint GetOwnerTypeOfField(uint fieldRid) {
			if (fieldRidToTypeDefRid is null)
				InitializeInverseFieldOwnerRidList();
			uint index = unchecked(fieldRid - 1);
			if (index >= (uint)fieldRidToTypeDefRid.Length)
				return 0;
			return fieldRidToTypeDefRid[index];
		}

		[MemberNotNull(nameof(fieldRidToTypeDefRid))]
		void InitializeInverseFieldOwnerRidList() {
			if (fieldRidToTypeDefRid is not null)
				return;
			var newFieldRidToTypeDefRid = new uint[tablesStream.FieldTable.Rows];
			var ownerList = GetTypeDefRidList();
			for (int i = 0; i < ownerList.Count; i++) {
				var ownerRid = ownerList[i];
				var fieldList = GetFieldRidList(ownerRid);
				for (int j = 0; j < fieldList.Count; j++) {
					uint ridIndex = fieldList[j] - 1;
					if (newFieldRidToTypeDefRid[ridIndex] != 0)
						continue;
					newFieldRidToTypeDefRid[ridIndex] = ownerRid;
				}
			}
			Interlocked.CompareExchange(ref fieldRidToTypeDefRid, newFieldRidToTypeDefRid, null);
		}

		public override uint GetOwnerTypeOfMethod(uint methodRid) {
			if (methodRidToTypeDefRid is null)
				InitializeInverseMethodOwnerRidList();
			uint index = unchecked(methodRid - 1);
			if (index >= (uint)methodRidToTypeDefRid.Length)
				return 0;
			return methodRidToTypeDefRid[index];
		}

		[MemberNotNull(nameof(methodRidToTypeDefRid))]
		void InitializeInverseMethodOwnerRidList() {
			if (methodRidToTypeDefRid is not null)
				return;
			var newMethodRidToTypeDefRid = new uint[tablesStream.MethodTable.Rows];
			var ownerList = GetTypeDefRidList();
			for (int i = 0; i < ownerList.Count; i++) {
				var ownerRid = ownerList[i];
				var methodList = GetMethodRidList(ownerRid);
				for (int j = 0; j < methodList.Count; j++) {
					uint ridIndex = methodList[j] - 1;
					if (newMethodRidToTypeDefRid[ridIndex] != 0)
						continue;
					newMethodRidToTypeDefRid[ridIndex] = ownerRid;
				}
			}
			Interlocked.CompareExchange(ref methodRidToTypeDefRid, newMethodRidToTypeDefRid, null);
		}

		public override uint GetOwnerTypeOfEvent(uint eventRid) {
			if (eventRidToTypeDefRid is null)
				InitializeInverseEventOwnerRidList();
			uint index = unchecked(eventRid - 1);
			if (index >= (uint)eventRidToTypeDefRid.Length)
				return 0;
			return eventRidToTypeDefRid[index];
		}

		[MemberNotNull(nameof(eventRidToTypeDefRid))]
		void InitializeInverseEventOwnerRidList() {
			if (eventRidToTypeDefRid is not null)
				return;
			var newEventRidToTypeDefRid = new uint[tablesStream.EventTable.Rows];
			var ownerList = GetTypeDefRidList();
			for (int i = 0; i < ownerList.Count; i++) {
				var ownerRid = ownerList[i];
				var eventList = GetEventRidList(GetEventMapRid(ownerRid));
				for (int j = 0; j < eventList.Count; j++) {
					uint ridIndex = eventList[j] - 1;
					if (newEventRidToTypeDefRid[ridIndex] != 0)
						continue;
					newEventRidToTypeDefRid[ridIndex] = ownerRid;
				}
			}
			Interlocked.CompareExchange(ref eventRidToTypeDefRid, newEventRidToTypeDefRid, null);
		}

		public override uint GetOwnerTypeOfProperty(uint propertyRid) {
			if (propertyRidToTypeDefRid is null)
				InitializeInversePropertyOwnerRidList();
			uint index = unchecked(propertyRid - 1);
			if (index >= (uint)propertyRidToTypeDefRid.Length)
				return 0;
			return propertyRidToTypeDefRid[index];
		}

		[MemberNotNull(nameof(propertyRidToTypeDefRid))]
		void InitializeInversePropertyOwnerRidList() {
			if (propertyRidToTypeDefRid is not null)
				return;
			var newPropertyRidToTypeDefRid = new uint[tablesStream.PropertyTable.Rows];
			var ownerList = GetTypeDefRidList();
			for (int i = 0; i < ownerList.Count; i++) {
				var ownerRid = ownerList[i];
				var propertyList = GetPropertyRidList(GetPropertyMapRid(ownerRid));
				for (int j = 0; j < propertyList.Count; j++) {
					uint ridIndex = propertyList[j] - 1;
					if (newPropertyRidToTypeDefRid[ridIndex] != 0)
						continue;
					newPropertyRidToTypeDefRid[ridIndex] = ownerRid;
				}
			}
			Interlocked.CompareExchange(ref propertyRidToTypeDefRid, newPropertyRidToTypeDefRid, null);
		}

		// The owner of each generic param and its index in the owner's rows. They're created together and
		// published with one CompareExchange so a thread never sees the owners of one list and the indexes
		// of another one.
		sealed class GenericParamOwners {
			// No index: the param has no owner or its index is too big (the CLR doesn't load an owner with
			// more than 0xFFFF generic params, so 0xFFFF is never the index of a param that's used)
			public const ushort NoIndex = ushort.MaxValue;
			public readonly uint[] OwnerRids;
			public readonly ushort[] Indexes;
			public GenericParamOwners(uint[] ownerRids, ushort[] indexes) {
				OwnerRids = ownerRids;
				Indexes = indexes;
			}
		}

		public override uint GetOwnerOfGenericParam(uint gpRid) {
			// Don't use GenericParam.Owner column. If the GP table is sorted, it's
			// possible to have two blocks of GPs with the same owner. Only one of the
			// blocks is the "real" generic params for the owner. Of course, rarely
			// if ever will this occur, but could happen if some obfuscator has
			// added it.

			var ownerRids = (gpOwners ?? InitializeGenericParamOwners()).OwnerRids;
			uint index = unchecked(gpRid - 1);
			if (index >= (uint)ownerRids.Length)
				return 0;
			return ownerRids[index];
		}

		/// <summary>
		/// Gets the index of a generic param in the rows of its owner (see <see cref="GetOwnerOfGenericParam(uint)"/>).
		/// The CLR uses it as the number of the generic param, not the <c>Number</c> column.
		/// </summary>
		/// <param name="gpRid">A <c>GenericParam</c> rid</param>
		/// <param name="gpIndex">Updated with the index</param>
		/// <returns><c>false</c> if <paramref name="gpRid"/> is invalid, if it has no owner or if
		/// its index is 0xFFFF or more</returns>
		internal bool TryGetGenericParamIndex(uint gpRid, out ushort gpIndex) {
			var indexes = (gpOwners ?? InitializeGenericParamOwners()).Indexes;
			uint index = unchecked(gpRid - 1);
			if (index >= (uint)indexes.Length || indexes[index] == GenericParamOwners.NoIndex) {
				gpIndex = 0;
				return false;
			}
			gpIndex = indexes[index];
			return true;
		}

		GenericParamOwners InitializeGenericParamOwners() {
			var gpTable = tablesStream.GenericParamTable;
			var newGpRidToOwnerRid = new uint[gpTable.Rows];
			var newIndexes = new ushort[gpTable.Rows];
			for (int i = 0; i < newIndexes.Length; i++)
				newIndexes[i] = GenericParamOwners.NoIndex;

			// Find all owners by reading the GenericParam.Owner column
			var ownerCol = gpTable.TableInfo.Columns[2];
			var ownersDict = new Dictionary<uint, bool>();
			for (uint rid = 1; rid <= gpTable.Rows; rid++) {
				if (!tablesStream.TryReadColumn24(gpTable, rid, ownerCol, out uint owner))
					continue;
				ownersDict[owner] = true;
			}

			// Now that we have the owners, find all the generic params they own. An obfuscated
			// module could have 2+ owners pointing to the same generic param row.
			var owners = new List<uint>(ownersDict.Keys);
			owners.Sort();
			for (int i = 0; i < owners.Count; i++) {
				if (!CodedToken.TypeOrMethodDef.Decode(owners[i], out uint ownerToken))
					continue;
				var ridList = GetGenericParamRidList(MDToken.ToTable(ownerToken), MDToken.ToRID(ownerToken));
				for (int j = 0; j < ridList.Count; j++) {
					uint ridIndex = ridList[j] - 1;
					if (newGpRidToOwnerRid[ridIndex] != 0)
						continue;
					newGpRidToOwnerRid[ridIndex] = owners[i];
					if (j < GenericParamOwners.NoIndex)
						newIndexes[ridIndex] = (ushort)j;
				}
			}
			var newOwners = new GenericParamOwners(newGpRidToOwnerRid, newIndexes);
			return Interlocked.CompareExchange(ref gpOwners, newOwners, null) ?? newOwners;
		}

		public override uint GetOwnerOfGenericParamConstraint(uint gpcRid) {
			// Don't use GenericParamConstraint.Owner column for the same reason
			// as described in GetOwnerOfGenericParam().

			if (gpcRidToOwnerRid is null)
				InitializeInverseGenericParamConstraintOwnerRidList();
			uint index = unchecked(gpcRid - 1);
			if (index >= (uint)gpcRidToOwnerRid.Length)
				return 0;
			return gpcRidToOwnerRid[index];
		}

		[MemberNotNull(nameof(gpcRidToOwnerRid))]
		void InitializeInverseGenericParamConstraintOwnerRidList() {
			if (gpcRidToOwnerRid is not null)
				return;
			var gpcTable = tablesStream.GenericParamConstraintTable;
			var newGpcRidToOwnerRid = new uint[gpcTable.Rows];

			var ownerCol = gpcTable.TableInfo.Columns[0];
			var ownersDict = new Dictionary<uint, bool>();
			for (uint rid = 1; rid <= gpcTable.Rows; rid++) {
				if (!tablesStream.TryReadColumn24(gpcTable, rid, ownerCol, out uint owner))
					continue;
				ownersDict[owner] = true;
			}

			var owners = new List<uint>(ownersDict.Keys);
			owners.Sort();
			for (int i = 0; i < owners.Count; i++) {
				uint ownerToken = owners[i];
				var ridList = GetGenericParamConstraintRidList(ownerToken);
				for (int j = 0; j < ridList.Count; j++) {
					uint ridIndex = ridList[j] - 1;
					if (newGpcRidToOwnerRid[ridIndex] != 0)
						continue;
					newGpcRidToOwnerRid[ridIndex] = ownerToken;
				}
			}
			Interlocked.CompareExchange(ref gpcRidToOwnerRid, newGpcRidToOwnerRid, null);
		}

		public override uint GetOwnerOfParam(uint paramRid) {
			if (paramRidToOwnerRid is null)
				InitializeInverseParamOwnerRidList();
			uint index = unchecked(paramRid - 1);
			if (index >= (uint)paramRidToOwnerRid.Length)
				return 0;
			return paramRidToOwnerRid[index];
		}

		[MemberNotNull(nameof(paramRidToOwnerRid))]
		void InitializeInverseParamOwnerRidList() {
			if (paramRidToOwnerRid is not null)
				return;

			var newParamRidToOwnerRid = new uint[tablesStream.ParamTable.Rows];
			var table = tablesStream.MethodTable;
			for (uint rid = 1; rid <= table.Rows; rid++) {
				var ridList = GetParamRidList(rid);
				for (int j = 0; j < ridList.Count; j++) {
					uint ridIndex = ridList[j] - 1;
					if (newParamRidToOwnerRid[ridIndex] != 0)
						continue;
					newParamRidToOwnerRid[ridIndex] = rid;
				}
			}
			Interlocked.CompareExchange(ref paramRidToOwnerRid, newParamRidToOwnerRid, null);
		}

		public override RidList GetNestedClassRidList(uint typeDefRid) {
			if (typeDefRidToNestedClasses is null)
				InitializeNestedClassesDictionary();
			if (typeDefRidToNestedClasses.TryGetValue(typeDefRid, out var ridList))
				return RidList.Create(ridList);
			return RidList.Empty;
		}

		[MemberNotNull(nameof(typeDefRidToNestedClasses))]
		void InitializeNestedClassesDictionary() {
			var table = tablesStream.NestedClassTable;
			var destTable = tablesStream.TypeDefTable;

			Dictionary<uint, bool>? validTypeDefRids = null;
			var typeDefRidList = GetTypeDefRidList();
			if ((uint)typeDefRidList.Count != destTable.Rows) {
				validTypeDefRids = new Dictionary<uint, bool>(typeDefRidList.Count);
				for (int i = 0; i < typeDefRidList.Count; i++)
					validTypeDefRids[typeDefRidList[i]] = true;
			}

			var nestedRidsDict = new Dictionary<uint, bool>((int)table.Rows);
			var nestedRids = new List<uint>((int)table.Rows);   // Need it so we add the rids in correct order
			for (uint rid = 1; rid <= table.Rows; rid++) {
				if (!tablesStream.TryReadNestedClassRow(rid, out var row))
					continue;   // Should never happen since rid is valid
				uint enclosingClass = CodedToken.GetTokenRid(Table.TypeDef, row.EnclosingClass);
				if (!destTable.IsValidRID(row.NestedClass) || !destTable.IsValidRID(enclosingClass))
					continue;
				// A deleted nested type isn't in any list, like a deleted top-level type. The CLR's GetTypes() and
				// lookups by name skip it too (only Reflection's GetNestedTypes() lists it).
				if (validTypeDefRids is not null && !validTypeDefRids.ContainsKey(row.NestedClass))
					continue;
				// The global type (rid 1) is always the module type, also if a row makes it a nested type (the CLR
				// accepts it if it has a nested visibility). It must stay the first top-level type.
				if (row.NestedClass == 1)
					continue;
				if (nestedRidsDict.ContainsKey(row.NestedClass))
					continue;
				// If the table isn't sorted, the CLR's binary search doesn't find all rows and those
				// types aren't nested types. They'd be in no list at all if they were added here.
				if (GetNestedClassRid(row.NestedClass) == 0)
					continue;
				nestedRidsDict[row.NestedClass] = true;
				nestedRids.Add(row.NestedClass);
			}

			var newTypeDefRidToNestedClasses = new Dictionary<uint, List<uint>>();
			int count = nestedRids.Count;
			for (int i = 0; i < count; i++) {
				var nestedRid = nestedRids[i];
				if (!tablesStream.TryReadNestedClassRow(GetNestedClassRid(nestedRid), out var row))
					continue;
				uint enclosingClass = CodedToken.GetTokenRid(Table.TypeDef, row.EnclosingClass);
				if (!newTypeDefRidToNestedClasses.TryGetValue(enclosingClass, out var ridList))
					newTypeDefRidToNestedClasses[enclosingClass] = ridList = [];
				ridList.Add(nestedRid);
			}

			var newNonNestedTypes = new List<uint>((int)(destTable.Rows - nestedRidsDict.Count));
			for (uint rid = 1; rid <= destTable.Rows; rid++) {
				if (validTypeDefRids is not null && !validTypeDefRids.ContainsKey(rid))
					continue;
				if (nestedRidsDict.ContainsKey(rid))
					continue;
				newNonNestedTypes.Add(rid);
			}

			Interlocked.CompareExchange(ref nonNestedTypes, new StrongBox<RidList>(RidList.Create(newNonNestedTypes)), null);

			// Initialize this one last since it's tested by the callers of this method
			Interlocked.CompareExchange(ref typeDefRidToNestedClasses, newTypeDefRidToNestedClasses, null);
		}

		public override RidList GetNonNestedClassRidList() {
			// Read the field that's returned: if another field were checked first, the CPU could read this one
			// before that one (eg. on ARM64) and get null
			var list = nonNestedTypes;
			if (list is null) {
				InitializeNestedClassesDictionary();
				list = nonNestedTypes!;
			}
			return list.Value;
		}

		// The tables of a portable PDB aren't read by the CLR. System.Reflection.Metadata doesn't read a PDB whose
		// LocalScope, StateMachineMethod or CustomDebugInformation table has rows and isn't marked as sorted. We find
		// all rows of such a table (in the #- stream), like in the other tables that can be unsorted.
		public override RidList GetLocalScopeRidList(uint methodRid) => FindAllRowsUnsorted(tablesStream.LocalScopeTable, 0, methodRid);

		public override uint GetStateMachineMethodRid(uint methodRid) {
			var list = FindAllRowsUnsorted(tablesStream.StateMachineMethodTable, 0, methodRid);
			return list.Count == 0 ? 0 : list[0];
		}

		public override RidList GetCustomDebugInformationRidList(Table table, uint rid) {
			if (!CodedToken.HasCustomDebugInformation.Encode(new MDToken(table, rid), out uint codedToken))
				return RidList.Empty;
			return FindAllRowsUnsorted(tablesStream.CustomDebugInformationTable, 0, codedToken);
		}

		public override void Dispose() {
			Dispose(true);
			GC.SuppressFinalize(this);
		}

		/// <summary>
		/// Dispose method
		/// </summary>
		/// <param name="disposing"><c>true</c> if called by <see cref="Dispose()"/></param>
		protected virtual void Dispose(bool disposing) {
			if (!disposing)
				return;
			peImage?.Dispose();
			stringsStream?.Dispose();
			usStream?.Dispose();
			blobStream?.Dispose();
			guidStream?.Dispose();
			tablesStream?.Dispose();
			var as2 = allStreams;
			if (as2 is not null) {
				foreach (var stream in as2)
					stream?.Dispose();
			}
			mdReaderFactoryToDisposeLater?.Dispose();
			peImage = null;
			cor20Header = null;
			mdHeader = null!;
			stringsStream = null!;
			usStream = null!;
			blobStream = null!;
			guidStream = null!;
			tablesStream = null!;
			allStreams = null!;
			fieldRidToTypeDefRid = null;
			methodRidToTypeDefRid = null;
			typeDefRidToNestedClasses = null;
			mdReaderFactoryToDisposeLater = null;
		}
	}
}
