// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.Threading;

namespace dnlib.DotNet.Pdb.Portable {
	static class ListCache<T> {
		// A bigger list isn't kept: the cache is static, so it would keep its memory as long as the process runs
		// (eg. the sequence points of one huge method)
		internal const int MaxCachedCapacity = 1024;

		static volatile List<T>? cachedList;
		public static List<T> AllocList() => Interlocked.Exchange(ref cachedList, null) ?? [];
		public static void Free(ref List<T> list) {
			if (list.Capacity > MaxCachedCapacity)
				return;
			list.Clear();
			cachedList = list;
		}
		public static T[] FreeAndToArray(ref List<T> list) {
			var res = list.ToArray();
			Free(ref list);
			return res;
		}
	}
}
