// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using dnlib.DotNet.MD;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Preserves metadata tokens
	/// </summary>
	sealed class PreserveTokensMetadata : Metadata {
		readonly ModuleDefMD mod;
		readonly Rows<TypeRef> typeRefInfos = new();
		readonly Dictionary<TypeDef, uint> typeToRid = [];
		MemberDefDict<FieldDef> fieldDefInfos = null!;
		MemberDefDict<MethodDef> methodDefInfos = null!;
		MemberDefDict<ParamDef> paramDefInfos = null!;
		readonly Rows<MemberRef> memberRefInfos = new();
		readonly Rows<StandAloneSig> standAloneSigInfos = new();
		MemberDefDict<EventDef> eventDefInfos = null!;
		MemberDefDict<PropertyDef> propertyDefInfos = null!;
		readonly Rows<TypeSpec> typeSpecInfos = new();
		readonly Rows<MethodSpec> methodSpecInfos = new();
		readonly Dictionary<uint, uint> callConvTokenToSignature = [];

		[DebuggerDisplay("{Rid} -> {NewRid} {Def}")]
		sealed class MemberDefInfo<T> where T : IMDTokenProvider {
			public readonly T Def;

			/// <summary>
			/// Its real rid
			/// </summary>
			public uint Rid;

			/// <summary>
			/// Its logical rid or real rid. If the ptr table exists (eg. MethodPtr), then it's
			/// an index into it, else it's the real rid.
			/// </summary>
			public uint NewRid;

			// Position in its collection (eg. the index of a method in its type's methods)
			public int CollectionPosition;

			// New rid of the owner (the type of a field, method, event or property, the method of a
			// param) or 0 if it has none. Only valid while MemberDefDict<T>.Sort() sorts the defs.
			public uint OwnerRid;

			public MemberDefInfo(T def, uint rid, int collectionPosition) {
				Def = def;
				Rid = rid;
				NewRid = rid;
				CollectionPosition = collectionPosition;
			}
		}

		[DebuggerDisplay("Count = {Count}")]
		sealed class MemberDefDict<T> where T : IMDTokenProvider {
			readonly Func<T, bool> isOriginalDef;
			uint userRid = 0x01000000;
			uint newRid = 1;
			int numDefMDs;
			bool wasSorted;
			readonly bool preserveRids;
			readonly bool enableRidToInfo;
			readonly Dictionary<T, MemberDefInfo<T>> defToInfo;
			Dictionary<uint, MemberDefInfo<T>>? ridToInfo;
			readonly List<MemberDefInfo<T>> defs;
			List<MemberDefInfo<T>> sortedDefs = null!;

			/// <summary>
			/// Gets total number of defs in the list. It does <c>not</c> necessarily return
			/// the table size. Use <see cref="TableSize"/> for that.
			/// </summary>
			public int Count => defs.Count;

			/// <summary>
			/// Gets the number of rows that need to be created in the table
			/// </summary>
			public int TableSize { get; private set; }

			/// <summary>
			/// Returns <c>true</c> if the ptr table (eg. <c>MethodPtr</c>) is needed
			/// </summary>
			public bool NeedPtrTable => preserveRids && !wasSorted;

			/// <param name="isOriginalDef">Returns <c>true</c> if the def was read from the module being written</param>
			/// <param name="preserveRids">Preserve rids</param>
			/// <param name="capacity">Number of rows of the original module</param>
			public MemberDefDict(Func<T, bool> isOriginalDef, bool preserveRids, uint capacity)
				: this(isOriginalDef, preserveRids, false, capacity) {
			}

			// capacity: the number of rows of the original module, there are usually about as many now
			public MemberDefDict(Func<T, bool> isOriginalDef, bool preserveRids, bool enableRidToInfo, uint capacity) {
				defToInfo = new((int)capacity);
				defs = new((int)capacity);
				this.isOriginalDef = isOriginalDef;
				this.preserveRids = preserveRids;
				this.enableRidToInfo = enableRidToInfo;
			}

			public uint Rid(T def) => defToInfo[def].Rid;

			public bool TryGetRid(T def, out uint rid) {
				if (def == null || !defToInfo.TryGetValue(def, out var info)) {
					rid = 0;
					return false;
				}
				rid = info.Rid;
				return true;
			}

			/// <summary>
			/// Sorts the table by owner and then by position in the owner's collection
			/// </summary>
			/// <param name="getOwnerRid">Returns the new rid of the owner of a def (eg. the type of a method)
			/// or 0 if it has none. It's called once for every def and not by every comparison: it's
			/// a dictionary lookup.</param>
			/// <param name="mustBeSortedByRid">Returns <c>true</c> if a def must be sorted by rid instead of by position,
			/// can be <c>null</c>. All defs with the same owner must have the same value.</param>
			public void Sort(Func<T, uint> getOwnerRid, Func<T, bool>? mustBeSortedByRid = null) {
				if (!preserveRids) {
					// It's already sorted
					sortedDefs = defs;
					return;
				}

				sortedDefs = [.. defs];
				for (int i = 0; i < sortedDefs.Count; i++) {
					var info = sortedDefs[i];
					info.OwnerRid = getOwnerRid(info.Def);
					if (mustBeSortedByRid?.Invoke(info.Def) == true)
						info.CollectionPosition = (int)info.Rid;
				}
				sortedDefs.Sort(static (a, b) => {
					uint ownerA = a.OwnerRid, ownerB = b.OwnerRid;
					if (ownerA == 0 || ownerB == 0)
						return a.Rid.CompareTo(b.Rid);
					if (ownerA != ownerB)
						return ownerA.CompareTo(ownerB);
					return a.CollectionPosition.CompareTo(b.CollectionPosition);
				});
				wasSorted = true;
				for (int i = 0; i < sortedDefs.Count; i++) {
					var def = sortedDefs[i];
					uint newRid = (uint)i + 1;
					def.NewRid = newRid;
					if (def.Rid != newRid)
						wasSorted = false;
				}
			}

			public MemberDefInfo<T> Get(int i) => defs[i];
			public MemberDefInfo<T> GetSorted(int i) => sortedDefs[i];

			public MemberDefInfo<T>? GetByRid(uint rid) {
				ridToInfo!.TryGetValue(rid, out var info);
				return info;
			}

			/// <summary>
			/// Adds a def. <see cref="SortDefs()"/> must be called after adding the last def.
			/// </summary>
			/// <param name="def">The def</param>
			/// <param name="collPos">Collection position</param>
			public void Add(T def, int collPos) {
				uint rid;
				if (isOriginalDef(def)) {
					numDefMDs++;
					rid = preserveRids ? def.Rid : newRid++;
				}
				else {
					rid = preserveRids ? userRid++ : newRid++;
				}

				var info = new MemberDefInfo<T>(def, rid, collPos);
				// Throws if it has already been added
				defToInfo.Add(def, info);
				defs.Add(info);
			}

			/// <summary>
			/// Must be called after <see cref="Add"/>'ing the last def
			/// </summary>
			public void SortDefs() {
				// It's already sorted if we don't preserve rids
				if (preserveRids) {
					// Sort all def MDs before user defs
					defs.Sort((a, b) => a.Rid.CompareTo(b.Rid));

					// Fix user created defs' rids
					uint newRid = numDefMDs == 0 ? 1 : defs[numDefMDs - 1].Rid + 1;
					for (int i = numDefMDs; i < defs.Count; i++)
						defs[i].Rid = newRid++;

					// Now we know total table size
					TableSize = (int)newRid - 1;
				}
				else
					TableSize = defs.Count;

				if (enableRidToInfo) {
					ridToInfo = new(defs.Count);
					foreach (var info in defs)
						ridToInfo.Add(info.Rid, info);
				}
				// A table with more than 0xFFFFFF rows is a logged error, see Metadata.CheckTableSizes()
			}
		}

		protected override int NumberOfMethods => methodDefInfos.Count;

		public PreserveTokensMetadata(ModuleDef module, UniqueChunkList<ByteArrayChunk> constants, MethodBodyChunks methodBodies, NetResources netResources, MetadataOptions? options, DebugMetadataKind debugKind, bool isStandaloneDebugMetadata)
			: base(module, constants, methodBodies, netResources, options, debugKind, isStandaloneDebugMetadata) =>
				mod = module as ModuleDefMD ?? throw new ModuleWriterException("Not a ModuleDefMD");

		/// <inheritdoc/>
		public override uint GetRid(TypeRef tr) {
			typeRefInfos.TryGetRid(tr, out uint rid);
			return rid;
		}

		/// <inheritdoc/>
		public override uint GetRid(TypeDef? td) {
			if (td is null) {
				Error("TypeDef is null");
				return 0;
			}
			if (typeToRid.TryGetValue(td, out uint rid))
				return rid;
			Error("TypeDef '{0}' (0x{1:X8}) is not defined in this module '{2}'. A type was removed that is still referenced by this module.", td, td.MDToken.Raw, module);
			return 0;
		}

		/// <inheritdoc/>
		public override uint GetRid(FieldDef fd) {
			if (fieldDefInfos.TryGetRid(fd, out uint rid))
				return rid;
			if (fd is null)
				Error("Field is null");
			else
				Error("Field '{0}' (0x{1:X8}) is not defined in this module '{2}'. A field was removed that is still referenced by this module.", fd, fd.MDToken.Raw, module);
			return 0;
		}

		/// <inheritdoc/>
		public override uint GetRid(MethodDef md) {
			if (methodDefInfos.TryGetRid(md, out uint rid))
				return rid;
			if (md is null)
				Error("Method is null");
			else
				Error("Method '{0}' (0x{1:X8}) is not defined in this module '{2}'. A method was removed that is still referenced by this module.", md, md.MDToken.Raw, module);
			return 0;
		}

		/// <inheritdoc/>
		public override uint GetRid(ParamDef pd) {
			if (paramDefInfos.TryGetRid(pd, out uint rid))
				return rid;
			if (pd is null)
				Error("Param is null");
			else
				Error("Param '{0}' (0x{1:X8}) is not defined in this module '{2}'. A parameter was removed that is still referenced by this module.", pd, pd.MDToken.Raw, module);
			return 0;
		}

		/// <inheritdoc/>
		public override uint GetRid(MemberRef mr) {
			memberRefInfos.TryGetRid(mr, out uint rid);
			return rid;
		}

		/// <inheritdoc/>
		public override uint GetRid(StandAloneSig sas) {
			standAloneSigInfos.TryGetRid(sas, out uint rid);
			return rid;
		}

		/// <inheritdoc/>
		public override uint GetRid(EventDef ed) {
			if (eventDefInfos.TryGetRid(ed, out uint rid))
				return rid;
			if (ed is null)
				Error("Event is null");
			else
				Error("Event '{0}' (0x{1:X8}) is not defined in this module '{2}'. An event was removed that is still referenced by this module.", ed, ed.MDToken.Raw, module);
			return 0;
		}

		/// <inheritdoc/>
		public override uint GetRid(PropertyDef pd) {
			if (propertyDefInfos.TryGetRid(pd, out uint rid))
				return rid;
			if (pd is null)
				Error("Property is null");
			else
				Error("Property '{0}' (0x{1:X8}) is not defined in this module '{2}'. A property was removed that is still referenced by this module.", pd, pd.MDToken.Raw, module);
			return 0;
		}

		/// <inheritdoc/>
		public override uint GetRid(TypeSpec ts) {
			typeSpecInfos.TryGetRid(ts, out uint rid);
			return rid;
		}

		/// <inheritdoc/>
		public override uint GetRid(MethodSpec ms) {
			methodSpecInfos.TryGetRid(ms, out uint rid);
			return rid;
		}

		/// <inheritdoc/>
		protected override void Initialize() {
			// Only defs read from this module have rids that can be preserved. A *DefMD that was
			// moved here from another module is treated like a user created def.
			fieldDefInfos = new MemberDefDict<FieldDef>(a => a is FieldDefMD md && md.ReaderModule == mod, PreserveFieldRids, mod.TablesStream.FieldTable.Rows);
			methodDefInfos = new MemberDefDict<MethodDef>(a => a is MethodDefMD md && md.ReaderModule == mod, PreserveMethodRids, true, mod.TablesStream.MethodTable.Rows);
			paramDefInfos = new MemberDefDict<ParamDef>(a => a is ParamDefMD md && md.ReaderModule == mod, PreserveParamRids, mod.TablesStream.ParamTable.Rows);
			eventDefInfos = new MemberDefDict<EventDef>(a => a is EventDefMD md && md.ReaderModule == mod, PreserveEventRids, mod.TablesStream.EventTable.Rows);
			propertyDefInfos = new MemberDefDict<PropertyDef>(a => a is PropertyDefMD md && md.ReaderModule == mod, PreservePropertyRids, mod.TablesStream.PropertyTable.Rows);

			CreateEmptyTableRows();
		}

		/// <inheritdoc/>
		protected override TypeDef[] GetAllTypeDefs() {
			if (!PreserveTypeDefRids) {
				var types2 = module.GetTypes().ToArray();
				if (!module.IsManifestModule)
					NormalMetadata.SortNetmoduleTypes(types2, mod);
				InitializeTypeToRid(types2);
				return types2;
			}

			var typeToIndex = new Dictionary<TypeDef, uint>();
			var types = new List<TypeDef>();
			uint index = 0;
			const uint IS_TYPEDEFMD = 0x80000000;
			const uint INDEX_BITS = 0x00FFFFFF;
			foreach (var type in module.GetTypes()) {
				if (type is null)
					continue;
				types.Add(type);
				uint val = (uint)index++;
				if (IsOriginalTypeDef(type) && CanKeepRid(type))
					val |= IS_TYPEDEFMD;
				typeToIndex[type] = val;
			}

			// The CLR can't load an assembly if a nested type is before its enclosing type. A type that was moved to a new type or
			// to a type with a higher rid gets a new rid. (An enclosing type is always before its nested types in GetTypes().)
			// Rid 1 is always the first type's rid: the original <Module> type gets a new rid if it isn't the first type anymore.
			bool CanKeepRid(TypeDef type) {
				if (type.Rid <= 1 && type != types[0])
					return false;
				if (type.DeclaringType is not { } declaringType)
					return true;
				if (!typeToIndex.TryGetValue(declaringType, out uint declaringTypeIndex) || (declaringTypeIndex & IS_TYPEDEFMD) == 0)
					return false;
				return declaringType.Rid < type.Rid ||
					// Keep the rids of a file that has this order. Not all runtimes reject it.
					(mod.TablesStream.TryReadNestedClassRow(mod.Metadata.GetNestedClassRid(type.Rid), out var row) && row.EnclosingClass == declaringType.Rid);
			}

			// No types (an error that has been reported)
			if (types.Count == 0) {
				InitializeTypeToRid([]);
				return [];
			}

			var globalType = types[0];
			types.Sort((a, b) => {
				if (a == b)
					return 0;
				// Make sure the global <Module> type is always sorted first, even if it's
				// a TypeDefUser
				if (a == globalType)
					return -1;
				if (b == globalType)
					return 1;

				// Sort all TypeDefMDs before all TypeDefUsers
				uint ai = typeToIndex[a];
				uint bi = typeToIndex[b];
				bool amd = (ai & IS_TYPEDEFMD) != 0;
				bool bmd = (bi & IS_TYPEDEFMD) != 0;
				if (amd == bmd) {   // Both are TypeDefMDs or both are TypeDefUsers
									// If TypeDefMDs, only compare rids since rids are preserved
					if (amd)
						return a.Rid.CompareTo(b.Rid);

					// If TypeDefUsers, rids aren't preserved so compare by index
					return (ai & INDEX_BITS).CompareTo(bi & INDEX_BITS);
				}
				if (amd)
					return -1;
				return 1;
			});

			// Some of the original types may have been removed. Create dummy types
			// so TypeDef rids can be preserved.
			var newTypes = new List<TypeDef>(types.Count);
			uint prevRid = 1;
			newTypes.Add(globalType);
			for (int i = 1; i < types.Count; i++) {
				var type = types[i];

				// TypeDefUsers (and types that don't keep their rids) were sorted last so when we reach one, we can stop
				if ((typeToIndex[type] & IS_TYPEDEFMD) == 0) {
					while (i < types.Count)
						newTypes.Add(types[i++]);
					break;
				}

				uint currRid = type.Rid;
				int extraTypes = (int)(currRid - prevRid - 1);
				if (extraTypes != 0) { // always >= 0 since currRid > prevRid
									   // At least one type has been removed. Create dummy types.
					for (int j = 0; j < extraTypes; j++)
						newTypes.Add(new TypeDefUser("dummy", GetDummyTypeName(prevRid + 1 + (uint)j), module.CorLibTypes.Object.TypeDefOrRef));
				}
				newTypes.Add(type);
				prevRid = currRid;
			}

			var newTypesArray = newTypes.ToArray();
			InitializeTypeToRid(newTypesArray);
			return newTypesArray;
		}

		bool IsOriginalTypeDef(TypeDef type) => type is TypeDefMD md && md.ReaderModule == mod;

		void InitializeTypeToRid(TypeDef[] types) {
			uint rid = 1;
			foreach (var type in types) {
				if (type is null)
					continue;
				if (typeToRid.ContainsKey(type))
					continue;
				typeToRid[type] = rid++;
			}
		}

		/// <inheritdoc/>
		protected override void AllocateTypeDefRids() {
			foreach (var type in allTypeDefs) {
				if (type is null)
					continue;
				uint rid = tablesHeap.TypeDefTable.Create(new RawTypeDefRow());
				if (typeToRid[type] != rid)
					throw new ModuleWriterException("Got a different rid than expected");
			}
		}

		/// <summary>
		/// Reserves rows in <c>TypeRef</c>, <c>MemberRef</c>, <c>StandAloneSig</c>,
		/// <c>TypeSpec</c> and <c>MethodSpec</c> where we will store the original rows
		/// to make sure they get the same rid. Any user created rows will be stored at
		/// the end of each table.
		/// </summary>
		void CreateEmptyTableRows() {
			uint rows;

			if (PreserveTypeRefRids) {
				rows = mod.TablesStream.TypeRefTable.Rows;
				for (uint i = 0; i < rows; i++)
					tablesHeap.TypeRefTable.Create(new RawTypeRefRow());
			}

			if (PreserveMemberRefRids) {
				rows = mod.TablesStream.MemberRefTable.Rows;
				for (uint i = 0; i < rows; i++)
					tablesHeap.MemberRefTable.Create(new RawMemberRefRow());
			}

			if (PreserveStandAloneSigRids) {
				rows = mod.TablesStream.StandAloneSigTable.Rows;
				for (uint i = 0; i < rows; i++)
					tablesHeap.StandAloneSigTable.Create(new RawStandAloneSigRow());
			}

			if (PreserveTypeSpecRids) {
				rows = mod.TablesStream.TypeSpecTable.Rows;
				for (uint i = 0; i < rows; i++)
					tablesHeap.TypeSpecTable.Create(new RawTypeSpecRow());
			}

			if (PreserveMethodSpecRids) {
				rows = mod.TablesStream.MethodSpecTable.Rows;
				for (uint i = 0; i < rows; i++)
					tablesHeap.MethodSpecTable.Create(new RawMethodSpecRow());
			}
		}

		/// <summary>
		/// Adds any non-referenced rows that haven't been added yet but are present in
		/// the original file. If there are any non-referenced rows, it's usually a sign
		/// that an obfuscator has encrypted one or more methods or that it has added
		/// some rows it uses to decrypt something.
		/// </summary>
		void InitializeUninitializedTableRows() {
			InitializeTypeRefTableRows();
			InitializeMemberRefTableRows();
			InitializeStandAloneSigTableRows();
			InitializeTypeSpecTableRows();
			InitializeMethodSpecTableRows();
		}

		// An unused row can mention a type or a member that was removed with everything that used it, or it was already
		// invalid in the original file. That's not an error, an empty row is written. Some tables are initialized before the
		// code etc that could use the rows, so it's an error if the row is used later (see UseRow()), else a warning: code
		// that dnlib can't see (eg. encrypted methods) could use it.
		// The same is true for a row that is only added because such a row uses it (it can be nested).
		readonly struct SavedRowError(bool isCreating, string? error) {
			public readonly bool IsCreating = isCreating;
			public readonly string? Error = error;
		}
		// The TypeSpecs, MemberRefs, etc whose row is empty and why it's empty, or null if the error has already been reported.
		// The key isn't the token: another instance of the same row can be valid, eg. if the user changed the operand of an
		// instruction in a generic method, and then it's written to the empty row.
		readonly Dictionary<IMDTokenProvider, KeyValuePair<MDToken, string?>> emptyRows = [];
		// The empty rows that aren't empty anymore
		readonly HashSet<MDToken> reusedEmptyRows = [];

		// Called before the columns of a row are created. isPreserved is true if it's only written because the rids of the
		// table are preserved.
		SavedRowError BeginRowColumns(bool isPreserved) {
			var saved = new SavedRowError(isCreatingPreservedRow, preservedRowError);
			isCreatingPreservedRow |= isPreserved;
			preservedRowError = null;
			return saved;
		}

		// Called when the columns have been created. The errors of the row's custom attributes are normal errors. Returns
		// the first error, or null if there was no error or if it has been logged.
		string? EndRowColumns(SavedRowError saved) {
			// It's the end of another message, which gets a period
			var error = preservedRowError?.TrimEnd('.');
			isCreatingPreservedRow = saved.IsCreating;
			// The row that uses this one is invalid too
			preservedRowError = saved.IsCreating ? saved.Error ?? error : null;
			return error;
		}

		// Called when something uses a row that has already been added
		uint UseRow(IMDTokenProvider row, Table table, uint rid) {
			if (emptyRows.Count != 0 && emptyRows.TryGetValue(row, out var info) && info.Value is string error) {
				// If it's used by another row that could be unused, that one is empty too
				if (!isCreatingPreservedRow)
					emptyRows[row] = new(info.Key, null);
				Error("Row 0x{0:X8} ({1}) can't be written: {2}", new MDToken(table, rid).Raw, table, error);
			}
			return rid;
		}

		void WarnAboutEmptyRows() {
			foreach (var kv in emptyRows) {
				var token = kv.Value.Key;
				if (kv.Value.Value is string error && !reusedEmptyRows.Contains(token))
					Warning("Row 0x{0:X8} ({1}) isn't used and can't be written, an empty row is written: {2}", token.Raw, token.Table, error);
			}
		}

		bool initdTypeRef;
		void InitializeTypeRefTableRows() {
			if (!PreserveTypeRefRids || initdTypeRef)
				return;
			initdTypeRef = true;

			uint rows = mod.TablesStream.TypeRefTable.Rows;
			for (uint rid = 1; rid <= rows; rid++)
				AddTypeRef(mod.ResolveTypeRef(rid));
			tablesHeap.TypeRefTable.ReAddRows();
		}

		bool initdMemberRef;
		void InitializeMemberRefTableRows() {
			if (!PreserveMemberRefRids || initdMemberRef)
				return;
			initdMemberRef = true;

			uint rows = mod.TablesStream.MemberRefTable.Rows;
			for (uint rid = 1; rid <= rows; rid++) {
				if (tablesHeap.MemberRefTable[rid].Class != 0)
					continue;
				AddMemberRef(mod.ResolveMemberRef(rid), true);
			}
			tablesHeap.MemberRefTable.ReAddRows();
		}

		bool initdStandAloneSig;
		void InitializeStandAloneSigTableRows() {
			if (!PreserveStandAloneSigRids || initdStandAloneSig)
				return;
			initdStandAloneSig = true;

			uint rows = mod.TablesStream.StandAloneSigTable.Rows;
			for (uint rid = 1; rid <= rows; rid++) {
				if (tablesHeap.StandAloneSigTable[rid].Signature != 0)
					continue;
				AddStandAloneSig(mod.ResolveStandAloneSig(rid), true);
			}
			tablesHeap.StandAloneSigTable.ReAddRows();
		}

		bool initdTypeSpec;
		void InitializeTypeSpecTableRows() {
			if (!PreserveTypeSpecRids || initdTypeSpec)
				return;
			initdTypeSpec = true;

			uint rows = mod.TablesStream.TypeSpecTable.Rows;
			for (uint rid = 1; rid <= rows; rid++) {
				if (tablesHeap.TypeSpecTable[rid].Signature != 0)
					continue;
				AddTypeSpec(mod.ResolveTypeSpec(rid), true);
			}
			tablesHeap.TypeSpecTable.ReAddRows();
		}

		bool initdMethodSpec;
		void InitializeMethodSpecTableRows() {
			if (!PreserveMethodSpecRids || initdMethodSpec)
				return;
			initdMethodSpec = true;

			uint rows = mod.TablesStream.MethodSpecTable.Rows;
			for (uint rid = 1; rid <= rows; rid++) {
				if (tablesHeap.MethodSpecTable[rid].Method != 0)
					continue;
				AddMethodSpec(mod.ResolveMethodSpec(rid), true);
			}
			tablesHeap.MethodSpecTable.ReAddRows();
		}

		/// <inheritdoc/>
		protected override void AllocateMemberDefRids() {
			FindMemberDefs();

			const int numEvents = 5;
			RaiseProgress(Writer.MetadataEvent.AllocateMemberDefRids, 0.0 / numEvents);

			for (int i = 1; i <= fieldDefInfos.TableSize; i++) {
				if ((uint)i != tablesHeap.FieldTable.Create(new RawFieldRow()))
					throw new ModuleWriterException("Invalid field rid");
			}

			for (int i = 1; i <= methodDefInfos.TableSize; i++) {
				if ((uint)i != tablesHeap.MethodTable.Create(new RawMethodRow()))
					throw new ModuleWriterException("Invalid method rid");
			}

			for (int i = 1; i <= paramDefInfos.TableSize; i++) {
				if ((uint)i != tablesHeap.ParamTable.Create(new RawParamRow()))
					throw new ModuleWriterException("Invalid param rid");
			}

			for (int i = 1; i <= eventDefInfos.TableSize; i++) {
				if ((uint)i != tablesHeap.EventTable.Create(new RawEventRow()))
					throw new ModuleWriterException("Invalid event rid");
			}

			for (int i = 1; i <= propertyDefInfos.TableSize; i++) {
				if ((uint)i != tablesHeap.PropertyTable.Create(new RawPropertyRow()))
					throw new ModuleWriterException("Invalid property rid");
			}

			SortFields();
			SortMethods();
			SortParameters();
			SortEvents();
			SortProperties();

			RaiseProgress(Writer.MetadataEvent.AllocateMemberDefRids, 1.0 / numEvents);

			if (fieldDefInfos.NeedPtrTable) {
				for (int i = 0; i < fieldDefInfos.Count; i++) {
					var info = fieldDefInfos.GetSorted(i);
					if ((uint)i + 1 != tablesHeap.FieldPtrTable.Add(new RawFieldPtrRow(info.Rid)))
						throw new ModuleWriterException("Invalid field ptr rid");
				}
				ReUseDeletedFieldRows();
			}

			if (methodDefInfos.NeedPtrTable) {
				for (int i = 0; i < methodDefInfos.Count; i++) {
					var info = methodDefInfos.GetSorted(i);
					if ((uint)i + 1 != tablesHeap.MethodPtrTable.Add(new RawMethodPtrRow(info.Rid)))
						throw new ModuleWriterException("Invalid method ptr rid");
				}
				ReUseDeletedMethodRows();
			}

			if (paramDefInfos.NeedPtrTable) {
				// NOTE: peverify does not support the ParamPtr table. It's a bug.
				for (int i = 0; i < paramDefInfos.Count; i++) {
					var info = paramDefInfos.GetSorted(i);
					if ((uint)i + 1 != tablesHeap.ParamPtrTable.Add(new RawParamPtrRow(info.Rid)))
						throw new ModuleWriterException("Invalid param ptr rid");
				}
				ReUseDeletedParamRows();
			}

			if (eventDefInfos.NeedPtrTable) {
				for (int i = 0; i < eventDefInfos.Count; i++) {
					var info = eventDefInfos.GetSorted(i);
					if ((uint)i + 1 != tablesHeap.EventPtrTable.Add(new RawEventPtrRow(info.Rid)))
						throw new ModuleWriterException("Invalid event ptr rid");
				}
			}

			if (propertyDefInfos.NeedPtrTable) {
				for (int i = 0; i < propertyDefInfos.Count; i++) {
					var info = propertyDefInfos.GetSorted(i);
					if ((uint)i + 1 != tablesHeap.PropertyPtrTable.Add(new RawPropertyPtrRow(info.Rid)))
						throw new ModuleWriterException("Invalid property ptr rid");
				}
			}

			RaiseProgress(Writer.MetadataEvent.AllocateMemberDefRids, 2.0 / numEvents);

			InitializeMethodAndFieldList();
			InitializeParamList();
			InitializeEventMap();
			InitializePropertyMap();

			RaiseProgress(Writer.MetadataEvent.AllocateMemberDefRids, 3.0 / numEvents);

			// We must re-use deleted event/property rows after we've initialized
			// the event/prop map tables.
			if (eventDefInfos.NeedPtrTable)
				ReUseDeletedEventRows();
			if (propertyDefInfos.NeedPtrTable)
				ReUseDeletedPropertyRows();

			RaiseProgress(Writer.MetadataEvent.AllocateMemberDefRids, 4.0 / numEvents);

			InitializeTypeRefTableRows();
			InitializeTypeSpecTableRows();
			InitializeMemberRefTableRows();
			InitializeMethodSpecTableRows();
		}

		/// <summary>
		/// Re-uses all <c>Field</c> rows which aren't owned by any type due to the fields
		/// having been deleted by the user. The reason we must do this is that the
		/// <c>FieldPtr</c> and <c>Field</c> tables must be the same size.
		/// </summary>
		void ReUseDeletedFieldRows() {
			if (tablesHeap.FieldPtrTable.IsEmpty)
				return;
			if (fieldDefInfos.TableSize == tablesHeap.FieldPtrTable.Rows)
				return;

			var hasOwner = new bool[fieldDefInfos.TableSize];
			for (int i = 0; i < fieldDefInfos.Count; i++)
				hasOwner[(int)fieldDefInfos.Get(i).Rid - 1] = true;

			CreateDummyPtrTableType();

			uint fieldSig = GetSignature(new FieldSig(module.CorLibTypes.Byte));
			for (int i = 0; i < hasOwner.Length; i++) {
				if (hasOwner[i])
					continue;
				uint frid = (uint)i + 1;

				var frow = new RawFieldRow((ushort)(FieldAttributes.Public | FieldAttributes.Static), stringsHeap.Add($"f{frid:X6}"), fieldSig);
				tablesHeap.FieldTable[frid] = frow;
				tablesHeap.FieldPtrTable.Create(new RawFieldPtrRow(frid));
			}

			if (fieldDefInfos.TableSize != tablesHeap.FieldPtrTable.Rows)
				throw new ModuleWriterException("Didn't create all dummy fields");
		}

		/// <summary>
		/// Re-uses all <c>Method</c> rows which aren't owned by any type due to the methods
		/// having been deleted by the user. The reason we must do this is that the
		/// <c>MethodPtr</c> and <c>Method</c> tables must be the same size.
		/// </summary>
		void ReUseDeletedMethodRows() {
			if (tablesHeap.MethodPtrTable.IsEmpty)
				return;
			if (methodDefInfos.TableSize == tablesHeap.MethodPtrTable.Rows)
				return;

			var hasOwner = new bool[methodDefInfos.TableSize];
			for (int i = 0; i < methodDefInfos.Count; i++)
				hasOwner[(int)methodDefInfos.Get(i).Rid - 1] = true;

			CreateDummyPtrTableType();

			uint methodSig = GetSignature(MethodSig.CreateInstance(module.CorLibTypes.Void));
			for (int i = 0; i < hasOwner.Length; i++) {
				if (hasOwner[i])
					continue;
				uint mrid = (uint)i + 1;

				var mrow = new RawMethodRow(0, (ushort)(MethodImplAttributes.IL | MethodImplAttributes.Managed),
					(ushort)(MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.NewSlot | MethodAttributes.Abstract),
					stringsHeap.Add($"m{mrid:X6}"), methodSig, (uint)paramDefInfos.Count);
				tablesHeap.MethodTable[mrid] = mrow;
				tablesHeap.MethodPtrTable.Create(new RawMethodPtrRow(mrid));
			}

			if (methodDefInfos.TableSize != tablesHeap.MethodPtrTable.Rows)
				throw new ModuleWriterException("Didn't create all dummy methods");
		}

		/// <summary>
		/// Re-uses all <c>Param</c> rows which aren't owned by any type due to the params
		/// having been deleted by the user. The reason we must do this is that the
		/// <c>ParamPtr</c> and <c>Param</c> tables must be the same size.
		/// This method must be called after <see cref="ReUseDeletedMethodRows()"/> since
		/// this method will create more methods at the end of the <c>Method</c> table.
		/// </summary>
		void ReUseDeletedParamRows() {
			if (tablesHeap.ParamPtrTable.IsEmpty)
				return;
			if (paramDefInfos.TableSize == tablesHeap.ParamPtrTable.Rows)
				return;

			var hasOwner = new bool[paramDefInfos.TableSize];
			for (int i = 0; i < paramDefInfos.Count; i++)
				hasOwner[(int)paramDefInfos.Get(i).Rid - 1] = true;

			CreateDummyPtrTableType();

			// For each param, attach it to a new method. Another alternative would be to create
			// one (or a few) methods with tons of parameters.
			uint methodSig = GetSignature(MethodSig.CreateInstance(module.CorLibTypes.Void));
			for (int i = 0; i < hasOwner.Length; i++) {
				if (hasOwner[i])
					continue;
				uint prid = (uint)i + 1;

				var prow = new RawParamRow(0, 0, stringsHeap.Add($"p{prid:X6}"));
				tablesHeap.ParamTable[prid] = prow;
				uint ptrRid = tablesHeap.ParamPtrTable.Create(new RawParamPtrRow(prid));

				var mrow = new RawMethodRow(0,
					(ushort)(MethodImplAttributes.IL | MethodImplAttributes.Managed),
					(ushort)(MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.NewSlot | MethodAttributes.Abstract),
					stringsHeap.Add($"mp{prid:X6}"),
					methodSig,
					ptrRid);
				uint mrid = tablesHeap.MethodTable.Create(mrow);
				if (tablesHeap.MethodPtrTable.Rows > 0)
					tablesHeap.MethodPtrTable.Create(new RawMethodPtrRow(mrid));
			}

			if (paramDefInfos.TableSize != tablesHeap.ParamPtrTable.Rows)
				throw new ModuleWriterException("Didn't create all dummy params");
		}

		/// <summary>
		/// Re-uses all <c>Event</c> rows which aren't owned by any type due to the events
		/// having been deleted by the user. The reason we must do this is that the
		/// <c>EventPtr</c> and <c>Event</c> tables must be the same size.
		/// </summary>
		void ReUseDeletedEventRows() {
			if (tablesHeap.EventPtrTable.IsEmpty)
				return;
			if (eventDefInfos.TableSize == tablesHeap.EventPtrTable.Rows)
				return;

			var hasOwner = new bool[eventDefInfos.TableSize];
			for (int i = 0; i < eventDefInfos.Count; i++)
				hasOwner[(int)eventDefInfos.Get(i).Rid - 1] = true;

			uint typeRid = CreateDummyPtrTableType();
			tablesHeap.EventMapTable.Create(new RawEventMapRow(typeRid, (uint)tablesHeap.EventPtrTable.Rows + 1));

			uint eventType = AddTypeDefOrRef(module.CorLibTypes.Object.TypeDefOrRef);
			for (int i = 0; i < hasOwner.Length; i++) {
				if (hasOwner[i])
					continue;
				uint erid = (uint)i + 1;

				var frow = new RawEventRow(0, stringsHeap.Add($"E{erid:X6}"), eventType);
				tablesHeap.EventTable[erid] = frow;
				tablesHeap.EventPtrTable.Create(new RawEventPtrRow(erid));
			}

			if (eventDefInfos.TableSize != tablesHeap.EventPtrTable.Rows)
				throw new ModuleWriterException("Didn't create all dummy events");
		}

		/// <summary>
		/// Re-uses all <c>Property</c> rows which aren't owned by any type due to the properties
		/// having been deleted by the user. The reason we must do this is that the
		/// <c>PropertyPtr</c> and <c>Property</c> tables must be the same size.
		/// </summary>
		void ReUseDeletedPropertyRows() {
			if (tablesHeap.PropertyPtrTable.IsEmpty)
				return;
			if (propertyDefInfos.TableSize == tablesHeap.PropertyPtrTable.Rows)
				return;

			var hasOwner = new bool[propertyDefInfos.TableSize];
			for (int i = 0; i < propertyDefInfos.Count; i++)
				hasOwner[(int)propertyDefInfos.Get(i).Rid - 1] = true;

			uint typeRid = CreateDummyPtrTableType();
			tablesHeap.PropertyMapTable.Create(new RawPropertyMapRow(typeRid, (uint)tablesHeap.PropertyPtrTable.Rows + 1));

			uint propertySig = GetSignature(PropertySig.CreateStatic(module.CorLibTypes.Object));
			for (int i = 0; i < hasOwner.Length; i++) {
				if (hasOwner[i])
					continue;
				uint prid = (uint)i + 1;

				var frow = new RawPropertyRow(0, stringsHeap.Add($"P{prid:X6}"), propertySig);
				tablesHeap.PropertyTable[prid] = frow;
				tablesHeap.PropertyPtrTable.Create(new RawPropertyPtrRow(prid));
			}

			if (propertyDefInfos.TableSize != tablesHeap.PropertyPtrTable.Rows)
				throw new ModuleWriterException("Didn't create all dummy properties");
		}

		// A name-based GUID (RFC 4122 version 5, SHA-1) of the module's MVID, the dummy type's rid (0 = the dummy ptr
		// type) and a counter. It's not random, so the output is deterministic, and it won't clash with a real type's name.
		string GetDummyTypeName(uint rid) {
			if (usedDummyTypeNames is null) {
				usedDummyTypeNames = new(StringComparer.Ordinal);
				foreach (var type in module.GetTypes()) {
					if (type is not null)
						usedDummyTypeNames.Add(UTF8String.ToSystemStringOrEmpty(type.Name));
				}
			}
			for (uint counter = 0; ; counter++) {
				var name = CreateDummyTypeName(rid, counter);
				if (usedDummyTypeNames.Add(name))
					return name;
			}
		}
		HashSet<string>? usedDummyTypeNames;

		string CreateDummyTypeName(uint rid, uint counter) {
			var name = new byte[24];
			Array.Copy((module.Mvid ?? Guid.Empty).ToByteArray(), name, 16);
			WriteUInt32(name, 16, rid);
			WriteUInt32(name, 20, counter);
			var data = new byte[dummyTypeNamespaceGuid.Length + name.Length];
			Array.Copy(dummyTypeNamespaceGuid, data, dummyTypeNamespaceGuid.Length);
			Array.Copy(name, 0, data, dummyTypeNamespaceGuid.Length, name.Length);
			byte[] hash;
			using (var sha1 = System.Security.Cryptography.SHA1.Create())
				hash = sha1.ComputeHash(data);
			var g = new byte[16];
			Array.Copy(hash, g, 16);
			g[6] = (byte)((g[6] & 0x0F) | 0x50);
			g[8] = (byte)((g[8] & 0x3F) | 0x80);
			// The hash is in network byte order, Guid(byte[]) wants the first three fields in little endian order
			Array.Reverse(g, 0, 4);
			Array.Reverse(g, 4, 2);
			Array.Reverse(g, 6, 2);
			return new Guid(g).ToString("B");

			static void WriteUInt32(byte[] data, int index, uint value) {
				data[index] = unchecked((byte)value);
				data[index + 1] = unchecked((byte)(value >> 8));
				data[index + 2] = unchecked((byte)(value >> 16));
				data[index + 3] = unchecked((byte)(value >> 24));
			}
		}

		// The namespace of the dummy type names (network byte order): {5b6a1e4c-0d0f-4c3a-9a8e-7f2d6c1b3e95}
		static readonly byte[] dummyTypeNamespaceGuid = [0x5B, 0x6A, 0x1E, 0x4C, 0x0D, 0x0F, 0x4C, 0x3A, 0x9A, 0x8E, 0x7F, 0x2D, 0x6C, 0x1B, 0x3E, 0x95];

		/// <summary>
		/// Creates a dummy <c>TypeDef</c> at the end of the <c>TypeDef</c> table that will own
		/// dummy methods and fields. These dummy methods and fields are only created if the size
		/// of the ptr table is less than the size of the non-ptr table (eg. size MethodPtr table
		/// is less than size Method table). The only reason the ptr table would be smaller than
		/// the non-ptr table is when some field/method has been deleted and we must preserve
		/// all method/field rids.
		/// </summary>
		uint CreateDummyPtrTableType() {
			if (dummyPtrTableTypeRid != 0)
				return dummyPtrTableTypeRid;

			var flags = TypeAttributes.NotPublic | TypeAttributes.AutoLayout |
				TypeAttributes.Class | TypeAttributes.Abstract | TypeAttributes.AnsiClass;
			int numFields = fieldDefInfos.NeedPtrTable ? fieldDefInfos.Count : fieldDefInfos.TableSize;
			int numMethods = methodDefInfos.NeedPtrTable ? methodDefInfos.Count : methodDefInfos.TableSize;
			var row = new RawTypeDefRow((uint)flags,
						stringsHeap.Add(GetDummyTypeName(0)),
						stringsHeap.Add("dummy_ptr"),
						AddTypeDefOrRef(module.CorLibTypes.Object.TypeDefOrRef),
						(uint)numFields + 1,
						(uint)numMethods + 1);
			dummyPtrTableTypeRid = tablesHeap.TypeDefTable.Create(row);
			if (dummyPtrTableTypeRid == 1)
				throw new ModuleWriterException("Dummy ptr type is the first type");
			return dummyPtrTableTypeRid;
		}
		uint dummyPtrTableTypeRid;

		void FindMemberDefs() {
			int count;
			var added = new Dictionary<object, bool>();
			int pos;
			foreach (var type in allTypeDefs) {
				if (type is null)
					continue;

				pos = 0;
				var fields = type.Fields;
				count = fields.Count;
				for (int i = 0; i < count; i++) {
					var field = fields[i];
					if (field is null)
						continue;
					fieldDefInfos.Add(field, pos++);
				}

				pos = 0;
				var methods = type.Methods;
				count = methods.Count;
				for (int i = 0; i < count; i++) {
					var method = methods[i];
					if (method is null)
						continue;
					methodDefInfos.Add(method, pos++);
				}

				pos = 0;
				var events = type.Events;
				count = events.Count;
				for (int i = 0; i < count; i++) {
					var evt = events[i];
					if (evt is null || added.ContainsKey(evt))
						continue;
					added[evt] = true;
					eventDefInfos.Add(evt, pos++);
				}

				pos = 0;
				var properties = type.Properties;
				count = properties.Count;
				for (int i = 0; i < count; i++) {
					var prop = properties[i];
					if (prop is null || added.ContainsKey(prop))
						continue;
					added[prop] = true;
					propertyDefInfos.Add(prop, pos++);
				}
			}

			fieldDefInfos.SortDefs();
			methodDefInfos.SortDefs();
			eventDefInfos.SortDefs();
			propertyDefInfos.SortDefs();

			for (int i = 0; i < methodDefInfos.Count; i++) {
				var method = methodDefInfos.Get(i).Def;
				pos = 0;
				foreach (var param in GetSortedParamDefs(method.ParamDefs)) {
					if (param is null)
						continue;
					paramDefInfos.Add(param, pos++);
				}
			}
			paramDefInfos.SortDefs();
		}

		// The CLR only finds the offsets of the fields of a type with an explicit layout if their tokens are sorted. If
		// they aren't, it can't load the type. The order of these fields isn't important.
		void SortFields() =>
			fieldDefInfos.Sort(a => a.DeclaringType is { } declaringType ? typeToRid[declaringType] : 0, a => a.DeclaringType?.IsExplicitLayout == true);

		void SortMethods() =>
			methodDefInfos.Sort(a => a.DeclaringType is { } declaringType ? typeToRid[declaringType] : 0);

		void SortParameters() =>
			paramDefInfos.Sort(a => a.DeclaringMethod is { } declaringMethod ? methodDefInfos.Rid(declaringMethod) : 0);

		void SortEvents() =>
			eventDefInfos.Sort(a => a.DeclaringType is { } declaringType ? typeToRid[declaringType] : 0);

		void SortProperties() =>
			propertyDefInfos.Sort(a => a.DeclaringType is { } declaringType ? typeToRid[declaringType] : 0);

		void InitializeMethodAndFieldList() {
			uint fieldList = 1, methodList = 1;
			foreach (var type in allTypeDefs) {
				if (type is null)
					continue;
				uint index = typeToRid[type];
				var typeRow = tablesHeap.TypeDefTable[index];
				typeRow = new RawTypeDefRow(typeRow.Flags, typeRow.Name, typeRow.Namespace, typeRow.Extends, fieldList, methodList);
				tablesHeap.TypeDefTable[index] = typeRow;
				// Null entries were skipped by FindMemberDefs() so don't count them
				fieldList += CountNonNull(type.Fields);
				methodList += CountNonNull(type.Methods);
			}
		}

		static uint CountNonNull<T>(IList<T> list) where T : class {
			uint count = 0;
			int listCount = list.Count;
			for (int i = 0; i < listCount; i++) {
				if (list[i] is not null)
					count++;
			}
			return count;
		}

		void InitializeParamList() {
			uint ridList = 1;
			for (uint methodRid = 1; methodRid <= (uint)methodDefInfos.TableSize; methodRid++) {
				var methodInfo = methodDefInfos.GetByRid(methodRid);
				var row = tablesHeap.MethodTable[methodRid];
				row = new RawMethodRow(row.RVA, row.ImplFlags, row.Flags, row.Name, row.Signature, ridList);
				tablesHeap.MethodTable[methodRid] = row;
				if (methodInfo is not null)
					ridList += CountNonNull(methodInfo.Def.ParamDefs);
			}
		}

		void InitializeEventMap() {
			if (!tablesHeap.EventMapTable.IsEmpty)
				throw new ModuleWriterException("EventMap table isn't empty");
			TypeDef? type = null;
			for (int i = 0; i < eventDefInfos.Count; i++) {
				var info = eventDefInfos.GetSorted(i);
				if (type == info.Def.DeclaringType)
					continue;
				type = info.Def.DeclaringType!;
				var row = new RawEventMapRow(typeToRid[type], info.NewRid);
				uint eventMapRid = tablesHeap.EventMapTable.Create(row);
				eventMapInfos.Add(type, eventMapRid);
			}
		}

		void InitializePropertyMap() {
			if (!tablesHeap.PropertyMapTable.IsEmpty)
				throw new ModuleWriterException("PropertyMap table isn't empty");
			TypeDef? type = null;
			for (int i = 0; i < propertyDefInfos.Count; i++) {
				var info = propertyDefInfos.GetSorted(i);
				if (type == info.Def.DeclaringType)
					continue;
				type = info.Def.DeclaringType!;
				var row = new RawPropertyMapRow(typeToRid[type], info.NewRid);
				uint propertyMapRid = tablesHeap.PropertyMapTable.Create(row);
				propertyMapInfos.Add(type, propertyMapRid);
			}
		}

		/// <inheritdoc/>
		protected override uint AddTypeRef(TypeRef? tr) {
			if (tr is null) {
				Error("TypeRef is null");
				return 0;
			}
			if (typeRefInfos.TryGetRid(tr, out uint rid))
				return rid;

			// Add the TypeRefs in the ResolutionScope chain without recursing, outermost first,
			// or a long chain could overflow the stack. The rows are added in the same order
			// as if we had recursed.
			var scopes = GetTypeRefScopesToAdd(tr, typeRefInfos, out bool isLoop);
			if (isLoop)
				Error("TypeRef 0x{0:X8} has an infinite ResolutionScope loop.", tr.MDToken.Raw);
			if (scopes is not null) {
				for (int i = scopes.Count - 1; i >= 0; i--)
					AddTypeRefRow(scopes[i], isLoop && i == scopes.Count - 1);
			}
			return AddTypeRefRow(tr, isLoop && scopes is null);
		}

		// isLoopEnd is true if its ResolutionScope closes an infinite loop, it gets an invalid ResolutionScope
		uint AddTypeRefRow(TypeRef tr, bool isLoopEnd) {
			// These are always errors: other rows can use the TypeRef, and it's not known that it's invalid
			bool wasCreating = isCreatingPreservedRow;
			isCreatingPreservedRow = false;
			uint resolutionScope = isLoopEnd ? InvalidTypeRefResolutionScope : AddResolutionScope(tr.ResolutionScope);
			isCreatingPreservedRow = wasCreating;
			// Adding the ResolutionScope (or an enclosing TypeRef) also adds its custom attributes and they
			// can reference this TypeRef
			if (typeRefInfos.TryGetRid(tr, out uint rid))
				return rid;
			bool isOld = PreserveTypeRefRids && mod.ResolveTypeRef(tr.Rid) == tr;
			var row = new RawTypeRefRow(resolutionScope, stringsHeap.Add(tr.Name), stringsHeap.Add(tr.Namespace));
			if (isOld) {
				rid = tr.Rid;
				tablesHeap.TypeRefTable[tr.Rid] = row;
			}
			else
				rid = tablesHeap.TypeRefTable.Add(row);
			typeRefInfos.Add(tr, rid);
			AddCustomAttributes(Table.TypeRef, rid, tr);
			AddCustomDebugInformationList(Table.TypeRef, rid, tr);
			return rid;
		}

		// TypeSpecs that were added again while their signatures were being written
		HashSet<TypeSpec>? reenteredTypeSpecs;

		/// <inheritdoc/>
		protected override uint AddTypeSpec(TypeSpec? ts) => AddTypeSpec(ts, false);

		uint AddTypeSpec(TypeSpec? ts, bool forceIsOld) {
			if (ts is null) {
				Error("TypeSpec is null");
				return 0;
			}
			if (typeSpecInfos.TryGetRid(ts, out uint rid)) {
				if (rid != 0)
					return UseRow(ts, Table.TypeSpec, rid);
				// Its signature is being written. It's not a loop if we got here through a custom attribute
				// of a type in its signature: try to add it now, its caller will use the same rid.
				reenteredTypeSpecs ??= [];
				if (!reenteredTypeSpecs.Add(ts)) {
					Error("TypeSpec 0x{0:X8} has an infinite TypeSig loop.", ts.MDToken.Raw);
					return 0;
				}
			}
			else
				typeSpecInfos.Add(ts, 0);   // Prevent inf recursion

			bool isOld = forceIsOld || (PreserveTypeSpecRids && IsOriginalTypeSpec(ts));
			var savedError = BeginRowColumns(forceIsOld);
			var row = new RawTypeSpecRow(GetSignature(ts.TypeSig, ts.ExtraData));
			var rowError = EndRowColumns(savedError);
			if (rowError is not null)
				row = default;
			// Writing the signature can recursively add this TypeSpec through a custom attribute.
			if (typeSpecInfos.TryGetRid(ts, out rid) && rid != 0)
				return rid;
			if (isOld && !forceIsOld) {
				// The original row could already have been written by another instance of the same row (from a
				// different generic param context). Only share it if it's identical.
				var oldSig = tablesHeap.TypeSpecTable[ts.Rid].Signature;
				if (oldSig != 0 && oldSig != row.Signature)
					isOld = false;
			}
			if (isOld) {
				rid = ts.Rid;
				tablesHeap.TypeSpecTable[ts.Rid] = row;
			}
			else
				rid = tablesHeap.TypeSpecTable.Add(row);
			typeSpecInfos.SetRid(ts, rid);
			if (rowError is not null)
				emptyRows[ts] = new(new MDToken(Table.TypeSpec, rid), rowError);
			else if (isOld && emptyRows.Count != 0)
				reusedEmptyRows.Add(new MDToken(Table.TypeSpec, rid));
			AddCustomAttributes(Table.TypeSpec, rid, ts);
			AddCustomDebugInformationList(Table.TypeSpec, rid, ts);
			return rid;
		}

		// Checks if a TypeSpec, MemberRef or MethodSpec is the original row in the original module. Rows with generic
		// parameters aren't cached, so there can be one instance per generic param context. All of them represent
		// the original row. If they weren't the original row, they'd get the rid of the first row with the same
		// columns, which is another rid if the table has duplicate rows (eg. files of Mono's C# compiler).

		bool IsOriginalTypeSpec(TypeSpec ts) {
			if (ts is TypeSpecMD tsMD && tsMD.ReaderModule == mod)
				return tsMD.OrigRid == ts.Rid && mod.TablesStream.TypeSpecTable.IsValidRID(ts.Rid);
			return mod.ResolveTypeSpec(ts.Rid) == ts;
		}

		bool IsOriginalMemberRef(MemberRef mr) {
			if (mr is MemberRefMD mrMD && mrMD.ReaderModule == mod)
				return mrMD.OrigRid == mr.Rid && mod.TablesStream.MemberRefTable.IsValidRID(mr.Rid);
			return mod.ResolveMemberRef(mr.Rid) == mr;
		}

		bool IsOriginalMethodSpec(MethodSpec ms) {
			if (ms is MethodSpecMD msMD && msMD.ReaderModule == mod)
				return msMD.OrigRid == ms.Rid && mod.TablesStream.MethodSpecTable.IsValidRID(ms.Rid);
			return mod.ResolveMethodSpec(ms.Rid) == ms;
		}

		/// <inheritdoc/>
		protected override uint AddMemberRef(MemberRef? mr) => AddMemberRef(mr, false);

		uint AddMemberRef(MemberRef? mr, bool forceIsOld) {
			if (mr is null) {
				Error("MemberRef is null");
				return 0;
			}
			if (memberRefInfos.TryGetRid(mr, out uint rid))
				return UseRow(mr, Table.MemberRef, rid);

			bool isOld = forceIsOld || (PreserveMemberRefRids && IsOriginalMemberRef(mr));
			var savedError = BeginRowColumns(forceIsOld);
			var row = new RawMemberRefRow(AddMemberRefParent(mr.Class), stringsHeap.Add(mr.Name), GetSignature(mr.Signature));
			var rowError = EndRowColumns(savedError);
			if (rowError is not null)
				row = default;
			// Importing the parent can recursively add this member through a custom attribute.
			if (memberRefInfos.TryGetRid(mr, out rid))
				return rid;
			if (isOld && !forceIsOld) {
				// See AddTypeSpec()
				var oldRow = tablesHeap.MemberRefTable[mr.Rid];
				if (oldRow.Class != 0 && (oldRow.Class != row.Class || oldRow.Name != row.Name || oldRow.Signature != row.Signature))
					isOld = false;
			}
			if (isOld) {
				rid = mr.Rid;
				tablesHeap.MemberRefTable[mr.Rid] = row;
			}
			else
				rid = tablesHeap.MemberRefTable.Add(row);
			memberRefInfos.Add(mr, rid);
			if (rowError is not null)
				emptyRows[mr] = new(new MDToken(Table.MemberRef, rid), rowError);
			else if (isOld && emptyRows.Count != 0)
				reusedEmptyRows.Add(new MDToken(Table.MemberRef, rid));
			AddCustomAttributes(Table.MemberRef, rid, mr);
			AddCustomDebugInformationList(Table.MemberRef, rid, mr);
			return rid;
		}

		/// <inheritdoc/>
		protected override uint AddStandAloneSig(StandAloneSig? sas) => AddStandAloneSig(sas, false);

		// signatureOffset: the #Blob offset of the signature to write instead of sas.Signature. The module's
		// StandAloneSig is never changed, not even temporarily: other threads could be reading it.
		uint AddStandAloneSig(StandAloneSig? sas, bool forceIsOld, uint? signatureOffset = null) {
			if (sas is null) {
				Error("StandAloneSig is null");
				return 0;
			}
			if (standAloneSigInfos.TryGetRid(sas, out uint rid))
				return UseRow(sas, Table.StandAloneSig, rid);

			bool isOld = forceIsOld || (PreserveStandAloneSigRids && IsOriginalStandAloneSig(sas));
			var savedError = BeginRowColumns(forceIsOld && signatureOffset is null);
			var row = new RawStandAloneSigRow(signatureOffset ?? GetSignature(sas.Signature));
			var rowError = EndRowColumns(savedError);
			if (rowError is not null)
				row = default;
			if (isOld && !forceIsOld) {
				// The original row could already have been written by another instance of the same row (eg. from
				// a different generic param context) or by a method's locals/calli sig. Only share it if it's identical.
				var oldSig = tablesHeap.StandAloneSigTable[sas.Rid].Signature;
				if (oldSig != 0 && oldSig != row.Signature)
					isOld = false;
			}
			if (isOld) {
				rid = sas.Rid;
				tablesHeap.StandAloneSigTable[sas.Rid] = row;
			}
			else
				rid = tablesHeap.StandAloneSigTable.Add(row);
			standAloneSigInfos.Add(sas, rid);
			if (rowError is not null)
				emptyRows[sas] = new(new MDToken(Table.StandAloneSig, rid), rowError);
			else if (isOld && emptyRows.Count != 0)
				reusedEmptyRows.Add(new MDToken(Table.StandAloneSig, rid));
			AddCustomAttributes(Table.StandAloneSig, rid, sas);
			AddCustomDebugInformationList(Table.StandAloneSig, rid, sas);
			return rid;
		}

		/// <summary>
		/// Checks if <paramref name="sas"/> is the original <c>StandAloneSig</c> row in the original module. Rows with
		/// generic parameters aren't cached, so there can be one instance per generic param context. All of them
		/// represent the original row.
		/// </summary>
		/// <param name="sas">StandAloneSig</param>
		bool IsOriginalStandAloneSig(StandAloneSig sas) {
			if (sas is StandAloneSigMD sasMD && sasMD.ReaderModule == mod)
				return sasMD.OrigRid == sas.Rid && mod.TablesStream.StandAloneSigTable.IsValidRID(sas.Rid);
			return mod.ResolveStandAloneSig(sas.Rid) == sas;
		}

		/// <inheritdoc/>
		public override MDToken GetToken(IList<TypeSig>? locals, uint origToken) {
			if (!PreserveStandAloneSigRids || !IsValidStandAloneSigToken(origToken))
				return base.GetToken(locals, origToken);

			uint rid = AddStandAloneSig(new LocalSig(locals!, false), origToken);
			if (rid == 0)
				return base.GetToken(locals, origToken);
			return new MDToken(Table.StandAloneSig, rid);
		}

		/// <inheritdoc/>
		protected override uint AddStandAloneSig(MethodSig? methodSig, uint origToken) {
			if (!PreserveStandAloneSigRids || !IsValidStandAloneSigToken(origToken))
				return base.AddStandAloneSig(methodSig, origToken);

			uint rid = AddStandAloneSig(methodSig, origToken);
			if (rid == 0)
				return base.AddStandAloneSig(methodSig, origToken);
			return rid;
		}

		/// <inheritdoc/>
		protected override uint AddStandAloneSig(FieldSig? fieldSig, uint origToken) {
			if (!PreserveStandAloneSigRids || !IsValidStandAloneSigToken(origToken))
				return base.AddStandAloneSig(fieldSig, origToken);

			uint rid = AddStandAloneSig(fieldSig, origToken);
			if (rid == 0)
				return base.AddStandAloneSig(fieldSig, origToken);
			return rid;
		}

		uint AddStandAloneSig(CallingConventionSig? callConvSig, uint origToken) {
			uint sig = GetSignature(callConvSig);
			if (callConvTokenToSignature.TryGetValue(origToken, out uint otherSig)) {
				if (sig == otherSig)
					return MDToken.ToRID(origToken);
				Warning("Could not preserve StandAloneSig token 0x{0:X8}", origToken);
				return 0;
			}

			uint rid = MDToken.ToRID(origToken);
			var sas = mod.ResolveStandAloneSig(rid)!;
			if (standAloneSigInfos.Exists(sas)) {
				Warning("StandAloneSig 0x{0:X8} already exists", origToken);
				return 0;
			}
			// Another instance of the same row (eg. from a different generic param context) could've already been added
			uint existingSig = tablesHeap.StandAloneSigTable[rid].Signature;
			if (existingSig != 0) {
				if (existingSig != sig) {
					Warning("Could not preserve StandAloneSig token 0x{0:X8}", origToken);
					return 0;
				}
				callConvTokenToSignature.Add(origToken, sig);
				return rid;
			}

			// Make sure it uses the updated sig
			AddStandAloneSig(sas, true, sig);

			callConvTokenToSignature.Add(origToken, sig);
			return MDToken.ToRID(origToken);
		}

		bool IsValidStandAloneSigToken(uint token) {
			if (MDToken.ToTable(token) != Table.StandAloneSig)
				return false;
			uint rid = MDToken.ToRID(token);
			return mod.TablesStream.StandAloneSigTable.IsValidRID(rid);
		}

		/// <inheritdoc/>
		protected override uint AddMethodSpec(MethodSpec? ms) => AddMethodSpec(ms, false);

		uint AddMethodSpec(MethodSpec? ms, bool forceIsOld) {
			if (ms is null) {
				Error("MethodSpec is null");
				return 0;
			}
			if (methodSpecInfos.TryGetRid(ms, out uint rid))
				return UseRow(ms, Table.MethodSpec, rid);

			bool isOld = forceIsOld || (PreserveMethodSpecRids && IsOriginalMethodSpec(ms));
			var savedError = BeginRowColumns(forceIsOld);
			var row = new RawMethodSpecRow(AddMethodDefOrRef(ms.Method), GetSignature(ms.GenericInstMethodSig));
			var rowError = EndRowColumns(savedError);
			if (rowError is not null)
				row = default;
			if (isOld && !forceIsOld) {
				// See AddTypeSpec()
				var oldRow = tablesHeap.MethodSpecTable[ms.Rid];
				if (oldRow.Method != 0 && (oldRow.Method != row.Method || oldRow.Instantiation != row.Instantiation))
					isOld = false;
			}
			if (isOld) {
				rid = ms.Rid;
				tablesHeap.MethodSpecTable[ms.Rid] = row;
			}
			else
				rid = tablesHeap.MethodSpecTable.Add(row);
			methodSpecInfos.Add(ms, rid);
			if (rowError is not null)
				emptyRows[ms] = new(new MDToken(Table.MethodSpec, rid), rowError);
			else if (isOld && emptyRows.Count != 0)
				reusedEmptyRows.Add(new MDToken(Table.MethodSpec, rid));
			AddCustomAttributes(Table.MethodSpec, rid, ms);
			AddCustomDebugInformationList(Table.MethodSpec, rid, ms);
			return rid;
		}

		/// <inheritdoc/>
		protected override void BeforeSortingCustomAttributes() {
			InitializeUninitializedTableRows();
			WarnAboutEmptyRows();
		}
	}
}
