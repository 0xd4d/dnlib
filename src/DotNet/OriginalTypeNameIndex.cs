// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using dnlib.DotNet.MD;

namespace dnlib.DotNet {
	/// <summary>
	/// Finds the rows of a <c>TypeDef</c> or <c>ExportedType</c> table by name. Only the file is used, so changed names
	/// and changed enclosing types aren't seen. All types with the same full name share one entry, so a lookup is fast
	/// even if thousands of types have the same name.
	/// </summary>
	sealed class OriginalTypeNameIndex {
		struct Entry {
			// The last type with the name, it's the one the normal search finds
			public uint Rid;
			// Entry of the enclosing type or 0
			public int Parent;
			// Next entry with the same hash or 0
			public int Next;
		}

		readonly ModuleDefMD module;
		readonly bool isExportedType;
		// Hash -> first entry with that hash. The first entry isn't used, 0 means no entry.
		readonly Dictionary<int, int> firstEntry = [];
		Entry[] entries = new Entry[16];
		int count = 1;

		/// <summary>
		/// Creates the index of the <c>TypeDef</c> table. The global type and the types nested in it aren't in it, like in
		/// the normal search.
		/// </summary>
		public static OriginalTypeNameIndex CreateTypeDefIndex(ModuleDefMD module) {
			var index = new OriginalTypeNameIndex(module, false);
			var metadata = module.Metadata;
			bool hasNestedTypes = module.TablesStream.NestedClassTable.Rows != 0;
			// The enclosing types are added before their nested types. If types have the same name, the normal search
			// returns the last one: the rows of each nesting level are in that order.
			var queue = new Queue<KeyValuePair<uint, int>>();
			var list = metadata.GetNonNestedClassRidList();
			for (int i = 0; i < list.Count; i++) {
				if (list[i] != 1)
					index.Add(list[i], 0, hasNestedTypes ? queue : null);
			}
			while (queue.Count != 0) {
				var enclosing = queue.Dequeue();
				list = metadata.GetNestedClassRidList(enclosing.Key);
				for (int i = 0; i < list.Count; i++)
					index.Add(list[i], enclosing.Value, queue);
			}
			return index;
		}

		/// <summary>
		/// Creates the index of the <c>ExportedType</c> table
		/// </summary>
		public static OriginalTypeNameIndex CreateExportedTypeIndex(ModuleDefMD module) {
			var index = new OriginalTypeNameIndex(module, true);
			uint rows = module.TablesStream.ExportedTypeTable.Rows;
			var queue = new Queue<KeyValuePair<uint, int>>();
			// Enclosing type -> its nested types
			var nestedTypes = new Dictionary<uint, List<uint>>();
			for (uint rid = 1; rid <= rows; rid++) {
				if (!module.TablesStream.TryReadExportedTypeRow(rid, out var row))
					continue;
				if (CodedToken.Implementation.Decode(row.Implementation, out MDToken token) && token.Table == Table.ExportedType) {
					if (!nestedTypes.TryGetValue(token.Rid, out var nested))
						nestedTypes[token.Rid] = nested = [];
					nested.Add(rid);
				}
				else
					index.Add(rid, 0, queue);
			}
			while (queue.Count != 0) {
				var enclosing = queue.Dequeue();
				if (nestedTypes.TryGetValue(enclosing.Key, out var nested)) {
					foreach (uint rid in nested)
						index.Add(rid, enclosing.Value, queue);
				}
			}
			return index;
		}

		OriginalTypeNameIndex(ModuleDefMD module, bool isExportedType) {
			this.module = module;
			this.isExportedType = isExportedType;
		}

		/// <summary>
		/// Finds a type
		/// </summary>
		/// <param name="typeRefs">The type and its enclosing types, starting with the non-nested type</param>
		/// <returns>Its rid or 0 if it wasn't found</returns>
		public uint Find(TypeRef[] typeRefs) {
			int entry = 0;
			foreach (var typeRef in typeRefs) {
				entry = Find(entry, UTF8String.EmptyIfNull(typeRef.Namespace), UTF8String.EmptyIfNull(typeRef.Name), out _);
				if (entry == 0)
					return 0;
			}
			return entries[entry].Rid;
		}

		void Add(uint rid, int parent, Queue<KeyValuePair<uint, int>>? queue) {
			if (!TryGetName(rid, out var @namespace, out var name))
				return;
			int entry = Find(parent, @namespace, name, out int hash);
			if (entry == 0) {
				if (count == entries.Length)
					System.Array.Resize(ref entries, count * 2);
				entry = count++;
				firstEntry.TryGetValue(hash, out int next);
				entries[entry].Parent = parent;
				entries[entry].Next = next;
				firstEntry[hash] = entry;
			}
			entries[entry].Rid = rid;
			queue?.Enqueue(new KeyValuePair<uint, int>(rid, entry));
		}

		int Find(int parent, UTF8String @namespace, UTF8String name, out int hash) {
			hash = unchecked((parent * 31 + UTF8String.GetHashCode(@namespace)) * 31 + UTF8String.GetHashCode(name));
			firstEntry.TryGetValue(hash, out int entry);
			while (entry != 0) {
				if (entries[entry].Parent == parent && TryGetName(entries[entry].Rid, out var ns2, out var name2) && UTF8String.Equals(name, name2) && UTF8String.Equals(@namespace, ns2))
					return entry;
				entry = entries[entry].Next;
			}
			return 0;
		}

		bool TryGetName(uint rid, out UTF8String @namespace, out UTF8String name) {
			uint namespaceOffset, nameOffset;
			if (isExportedType) {
				if (!module.TablesStream.TryReadExportedTypeRow(rid, out var row)) {
					@namespace = name = UTF8String.Empty;
					return false;
				}
				namespaceOffset = row.TypeNamespace;
				nameOffset = row.TypeName;
			}
			else {
				if (!module.TablesStream.TryReadTypeDefRow(rid, out var row)) {
					@namespace = name = UTF8String.Empty;
					return false;
				}
				namespaceOffset = row.Namespace;
				nameOffset = row.Name;
			}
			@namespace = module.StringsStream.ReadNoNull(namespaceOffset);
			name = module.StringsStream.ReadNoNull(nameOffset);
			return true;
		}
	}
}
