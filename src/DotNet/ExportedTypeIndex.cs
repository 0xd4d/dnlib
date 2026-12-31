// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.Threading;
using dnlib.Utils;

namespace dnlib.DotNet {
	/// <summary>
	/// The names of a module's <see cref="ExportedType"/> rows. A facade (eg. netstandard.dll) has thousands of rows and they're
	/// searched every time a type is resolved. An index is never updated: it isn't used anymore after the list or the name of a row
	/// was changed, and a new one is created.
	/// </summary>
	sealed class ExportedTypeIndex {
		// Searching a few rows is fast enough
		const int MinRows = 32;

		// Reading the names of all rows is slower than a few searches, so it's only done if the rows weren't changed for this many
		// searches. Else code that changes a row and then resolves a type, in a loop, would read all names every time.
		const int MinSearches = 8;

		// The number of times a row's name was changed (any row of any module: a row doesn't know the lists it's in)
		static int nameChanges;

		/// <summary>
		/// Must be called after the name or namespace of a row was changed
		/// </summary>
		public static void OnNameChanged() => Interlocked.Increment(ref nameChanges);

		sealed class RowNames(Dictionary<UTF8String, int>? lastRows, int[] previousRows) {
			// Name -> index of the last row with the name. It's null if a row has the name of a WinMD type: SigComparer compares its
			// CLR name, so it can be a type with another name.
			public readonly Dictionary<UTF8String, int>? LastRows = lastRows;
			// The index of the previous row with the same name, or -1
			public readonly int[] PreviousRows = previousRows;
		}

		readonly LazyList<ExportedType> list;
		readonly int listVersion;
		readonly int indexNameChanges;
		int searches;
		volatile RowNames? names;

		ExportedTypeIndex(LazyList<ExportedType> list) {
			this.list = list;
			listVersion = list.Version_NoLock;
			indexNameChanges = Interlocked.CompareExchange(ref nameChanges, 0, 0);
		}

		/// <summary>
		/// <c>true</c> if the names have been read
		/// </summary>
		internal bool HasNames => names is not null;

		bool IsValid(LazyList<ExportedType> list) =>
			this.list == list && listVersion == list.Version_NoLock && indexNameChanges == Interlocked.CompareExchange(ref nameChanges, 0, 0);

		// Returns null if the list was changed. If a name is changed now, this index isn't valid anymore.
		RowNames? ReadNames() {
			list.EnterLock();
			try {
				if (listVersion != list.Version_NoLock)
					return null;
				int count = list.Count_NoLock;
				var previousRows = new int[count];
				var lastRows = new Dictionary<UTF8String, int>(count, UTF8StringEqualityComparer.Instance);
				for (int i = 0; i < count; i++) {
					var row = list.Get_NoLock(i);
					var name = row.TypeName;
					if (WinMDHelpers.IsWinMDName(row.TypeNamespace, name))
						return new(null, []);
					previousRows[i] = lastRows.TryGetValue(name, out int previousRow) ? previousRow : -1;
					lastRows[name] = i;
				}
				return new(lastRows, previousRows);
			}
			finally {
				list.ExitLock();
			}
		}

		/// <summary>
		/// Finds the last row before <paramref name="index"/> with the name, see <see cref="ExportedType.FindPreviousRow(ModuleDef, ref int, UTF8String)"/>
		/// </summary>
		/// <param name="cachedIndex">The module's index. It's updated if a new one is created.</param>
		/// <param name="list">The module's rows</param>
		/// <param name="index">Updated with the index of the returned row</param>
		/// <param name="name">Name</param>
		/// <param name="row">The row or <c>null</c> if there are no more</param>
		/// <returns><c>false</c> if the rows must be searched without an index. <paramref name="index"/> isn't changed.</returns>
		public static bool TryFindPreviousRow(ref ExportedTypeIndex? cachedIndex, LazyList<ExportedType> list, ref int index, UTF8String name, out ExportedType? row) {
			row = null;
			if (list.Count < MinRows)
				return false;
			var rows = Interlocked.CompareExchange(ref cachedIndex, null, null);
			if (rows is null || !rows.IsValid(list))
				Interlocked.Exchange(ref cachedIndex, rows = new(list));
			var names = rows.names;
			if (names is null) {
				if (Interlocked.Increment(ref rows.searches) < MinSearches)
					return false;
				rows.names = names = rows.ReadNames();
			}
			if (names?.LastRows is null)
				return false;

			list.EnterLock();
			try {
				// Another thread could've changed the list
				if (rows.listVersion != list.Version_NoLock)
					return false;
				int i;
				// It's the previous call's row if this isn't the first call of a search. Don't start at the last row again: every row can
				// have the same name (an obfuscated file).
				if ((uint)index < (uint)names.PreviousRows.Length && UTF8String.Equals(list.Get_NoLock(index).TypeName, name))
					i = names.PreviousRows[index];
				else {
					if (!names.LastRows.TryGetValue(name, out i))
						i = -1;
					while (i >= index)
						i = names.PreviousRows[i];
				}
				if (i >= 0)
					row = list.Get_NoLock(i);
				index = i;
				return true;
			}
			finally {
				list.ExitLock();
			}
		}
	}
}
