// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using dnlib.DotNet.MD;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// MD table interface
	/// </summary>
	public interface IMDTable {
		/// <summary>
		/// Gets the table type
		/// </summary>
		Table Table { get; }

		/// <summary>
		/// <c>true</c> if the table is empty
		/// </summary>
		bool IsEmpty { get; }

		/// <summary>
		/// Gets the number of rows in this table
		/// </summary>
		int Rows { get; }

		/// <summary>
		/// Gets/sets a value indicating whether it's sorted
		/// </summary>
		bool IsSorted { get; set; }

		/// <summary>
		/// <c>true</c> if <see cref="SetReadOnly()"/> has been called
		/// </summary>
		bool IsReadOnly { get; }

		/// <summary>
		/// Gets/sets the <see cref="TableInfo"/>
		/// </summary>
		TableInfo TableInfo { get; set; }

		/// <summary>
		/// Called when the table can't be modified any more
		/// </summary>
		void SetReadOnly();
	}

	/// <summary>
	/// Creates rows in a table. Rows can optionally be shared to create a compact table.
	/// </summary>
	/// <typeparam name="TRow">The raw row type</typeparam>
	public sealed class MDTable<TRow> : IMDTable where TRow : struct {
		// Row -> rid (of the first row if there's more than one), only used by Add(). The rows are the ones
		// that were passed to Create(), or the current rows when ReAddRows() was called: a row that is
		// changed later with the indexer isn't found by its new value (the writer depends on it).
		//
		// If createDictionaryWhenUsed is true, it's null until the first Add() call, which then creates it
		// from the current rows: most rows are in tables that the writer only writes with Create() (eg.
		// Method, Param, CustomAttribute), and hashing all those rows and growing their dictionaries was
		// only a cost.
		Dictionary<TRow, uint>? cachedDict;
		readonly bool createDictionaryWhenUsed;
		readonly IEqualityComparer<TRow> equalityComparer;
		readonly List<TRow> cached;

		/// <inheritdoc/>
		public Table Table { get; }

		/// <inheritdoc/>
		public bool IsEmpty => cached.Count == 0;

		/// <inheritdoc/>
		public int Rows => cached.Count;

		/// <inheritdoc/>
		public bool IsSorted { get; set; }

		/// <inheritdoc/>
		public bool IsReadOnly { get; private set; }

		/// <inheritdoc/>
		public TableInfo TableInfo { get; set; } = null!;

		/// <summary>
		/// Gets the value with rid <paramref name="rid"/>
		/// </summary>
		/// <param name="rid">The row ID</param>
		public TRow this[uint rid] {
			get => cached[(int)rid - 1];
			set => cached[(int)rid - 1] = value;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="table">The table type</param>
		/// <param name="equalityComparer">Equality comparer</param>
		public MDTable(Table table, IEqualityComparer<TRow> equalityComparer) {
			Table = table;
			this.equalityComparer = equalityComparer;
			cachedDict = new Dictionary<TRow, uint>(equalityComparer);
			cached = [];
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="table">The table type</param>
		/// <param name="equalityComparer">Equality comparer</param>
		/// <param name="createDictionaryWhenUsed"><c>true</c> if the writer never calls <see cref="Add(TRow)"/>:
		/// the dictionary it needs is then only created if someone else calls it</param>
		internal MDTable(Table table, IEqualityComparer<TRow> equalityComparer, bool createDictionaryWhenUsed)
			: this(table, equalityComparer) {
			this.createDictionaryWhenUsed = createDictionaryWhenUsed;
			if (createDictionaryWhenUsed)
				cachedDict = null;
		}

		/// <inheritdoc/>
		public void SetReadOnly() => IsReadOnly = true;

		/// <summary>
		/// Adds a row. If the row already exists, returns a rid to the existing one, else
		/// it's created and a new rid is returned.
		/// </summary>
		/// <param name="row">The row. It's now owned by us and must NOT be modified by the caller.</param>
		/// <returns>The RID (row ID) of the row</returns>
		public uint Add(TRow row) {
			if (IsReadOnly)
				throw new ModuleWriterException($"Trying to modify table {Table} after it's been set to read-only");
			if ((cachedDict ?? CreateDictionary()).TryGetValue(row, out uint rid))
				return rid;
			return Create(row);
		}

		/// <summary>
		/// Creates a new row even if this row already exists.
		/// </summary>
		/// <param name="row">The row. It's now owned by us and must NOT be modified by the caller.</param>
		/// <returns>The RID (row ID) of the row</returns>
		public uint Create(TRow row) {
			if (IsReadOnly)
				throw new ModuleWriterException($"Trying to modify table {Table} after it's been set to read-only");
			uint rid = (uint)cached.Count + 1;
			var cachedDict = this.cachedDict;
			if (cachedDict is not null && !cachedDict.ContainsKey(row))
				cachedDict[row] = rid;
			cached.Add(row);
			return rid;
		}

		/// <summary>
		/// Re-adds all added rows. Should be called if rows have been modified after being
		/// inserted.
		/// </summary>
		public void ReAddRows() {
			if (IsReadOnly)
				throw new ModuleWriterException($"Trying to modify table {Table} after it's been set to read-only");
			if (createDictionaryWhenUsed)
				cachedDict = null;
			else
				CreateDictionary();
		}

		Dictionary<TRow, uint> CreateDictionary() {
			var cached = this.cached;
			var dict = cachedDict;
			if (dict is null)
				dict = new Dictionary<TRow, uint>(cached.Count, equalityComparer);
			else
				dict.Clear();
			for (int i = 0; i < cached.Count; i++) {
				var row = cached[i];
				if (!dict.ContainsKey(row))
					dict[row] = (uint)i + 1;
			}
			return cachedDict = dict;
		}

		/// <summary>
		/// Reset the table.
		/// </summary>
		public void Reset() {
			if (IsReadOnly)
				throw new ModuleWriterException($"Trying to modify table {Table} after it's been set to read-only");
			if (createDictionaryWhenUsed)
				cachedDict = null;
			else
				cachedDict?.Clear();
			cached.Clear();
		}
	}
}
