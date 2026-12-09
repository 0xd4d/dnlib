// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using dnlib.DotNet.Pdb.Portable;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The portable PDB reader reuses one list per element type. The cache is static, so a list that grew very
	/// big (eg. the sequence points of one huge method) isn't kept: it would keep its memory as long as the
	/// process runs. Fixed: every list was kept.
	/// </summary>
	public class PdbListCacheTests {
		// Each test has its own element type: the cache is per type and other tests read PDBs in parallel
		sealed class SmallListElement { }
		sealed class BigListElement { }

		[Fact]
		public void SmallListIsReusedEmpty() {
			var list = ListCache<SmallListElement>.AllocList();
			list.Add(new SmallListElement());
			var cached = list;
			ListCache<SmallListElement>.Free(ref list);

			var next = ListCache<SmallListElement>.AllocList();
			Assert.Same(cached, next);
			Assert.Empty(next);
		}

		[Fact]
		public void BigListIsNotKept() {
			var list = ListCache<BigListElement>.AllocList();
			for (int i = 0; i <= ListCache<BigListElement>.MaxCachedCapacity; i++)
				list.Add(new BigListElement());
			var big = list;
			var array = ListCache<BigListElement>.FreeAndToArray(ref list);
			Assert.Equal(ListCache<BigListElement>.MaxCachedCapacity + 1, array.Length);

			var next = ListCache<BigListElement>.AllocList();
			Assert.NotSame(big, next);
			Assert.Equal(0, next.Capacity);
		}
	}
}
