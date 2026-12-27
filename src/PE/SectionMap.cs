// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;

namespace dnlib.PE {
	/// <summary>
	/// The RVAs or file offsets of a section. They're 64-bit since a section can end past 4 GB.
	/// </summary>
	readonly struct SectionRange {
		public readonly ulong Start;
		/// <summary>
		/// End (exclusive). It isn't less than <see cref="Start"/>.
		/// </summary>
		public readonly ulong End;

		public SectionRange(ulong start, ulong end) {
			Start = start;
			End = end;
		}
	}

	/// <summary>
	/// Finds the first section (in the order of the section headers) that contains an RVA or a file offset without checking every section. A file
	/// can have 65535 sections and they can overlap (invalid, but it can be read).
	/// </summary>
	sealed class SectionMap {
		/// <summary>
		/// A normal file only has a few sections: it's faster to check all of them
		/// </summary>
		public const int MaxLinearSearchSections = 32;

		// Sorted. Range i is from starts[i] to the start of the next range. All addresses in a range are in the same sections.
		readonly ulong[] starts;
		// The index of the first section that contains the range or -1 if there's none
		readonly int[] sectionIndexes;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="sections">The RVAs or file offsets of each section</param>
		public SectionMap(SectionRange[] sections) {
			var bounds = new ulong[sections.Length * 2];
			for (int i = 0; i < sections.Length; i++) {
				bounds[i * 2] = sections[i].Start;
				bounds[i * 2 + 1] = sections[i].End;
			}
			Array.Sort(bounds);
			int count = 0;
			for (int i = 0; i < bounds.Length; i++) {
				if (i == 0 || bounds[i] != bounds[i - 1])
					bounds[count++] = bounds[i];
			}
			Array.Resize(ref bounds, count);
			starts = bounds;

			sectionIndexes = new int[count];
			// nextFree[i] is i if range i has no section yet, else a range after it. Every range is only set once.
			var nextFree = new int[count + 1];
			for (int i = 0; i < count; i++) {
				sectionIndexes[i] = -1;
				nextFree[i] = i;
			}
			nextFree[count] = count;
			for (int i = 0; i < sections.Length; i++) {
				int end = Array.BinarySearch(starts, sections[i].End);
				for (int range = Find(nextFree, Array.BinarySearch(starts, sections[i].Start)); range < end; range = Find(nextFree, range)) {
					sectionIndexes[range] = i;
					nextFree[range] = range + 1;
				}
			}
		}

		static int Find(int[] nextFree, int range) {
			while (nextFree[range] != range) {
				// Make the path shorter for the next call
				nextFree[range] = nextFree[nextFree[range]];
				range = nextFree[range];
			}
			return range;
		}

		/// <summary>
		/// Gets the index of the first section that contains <paramref name="address"/> or -1 if there's none
		/// </summary>
		/// <param name="address">RVA or file offset</param>
		public int GetSectionIndex(uint address) {
			int index = Array.BinarySearch(starts, (ulong)address);
			if (index < 0)
				index = ~index - 1;
			return index < 0 ? -1 : sectionIndexes[index];
		}
	}

	/// <summary>
	/// Finds all sections that have data in a range without checking every section
	/// </summary>
	sealed class SectionRangeFinder {
		// Sorted by start. It has no empty ranges.
		readonly SectionRange[] ranges;
		readonly int[] sectionIndexes;
		// The ranges are a binary tree: the root of ranges lo..hi-1 is the range in the middle. This is the highest end in the tree.
		readonly ulong[] maxEnds;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="sections">The range of each section, it can be empty</param>
		public SectionRangeFinder(SectionRange[] sections) {
			ranges = Array.FindAll(sections, a => a.Start < a.End);
			sectionIndexes = new int[ranges.Length];
			for (int i = 0, j = 0; i < sections.Length; i++) {
				if (sections[i].Start < sections[i].End)
					sectionIndexes[j++] = i;
			}
			var starts = new ulong[ranges.Length];
			for (int i = 0; i < starts.Length; i++)
				starts[i] = ranges[i].Start;
			Array.Sort(starts, sectionIndexes);
			for (int i = 0; i < ranges.Length; i++)
				ranges[i] = sections[sectionIndexes[i]];
			maxEnds = new ulong[ranges.Length];
			InitializeMaxEnds(0, ranges.Length);
		}

		ulong InitializeMaxEnds(int lo, int hi) {
			if (lo >= hi)
				return 0;
			int mid = lo + (hi - lo) / 2;
			return maxEnds[mid] = Math.Max(ranges[mid].End, Math.Max(InitializeMaxEnds(lo, mid), InitializeMaxEnds(mid + 1, hi)));
		}

		/// <summary>
		/// Gets the indexes of the sections that have at least one byte in a range, in the order of the section headers
		/// </summary>
		/// <param name="start">Start of the range</param>
		/// <param name="end">End of the range (exclusive)</param>
		/// <param name="maxBytes">Max total number of bytes that the sections have in the range. It's more than the size of the range if
		/// sections overlap.</param>
		/// <returns>The indexes or <c>null</c> if the sections have more than <paramref name="maxBytes"/> bytes in the range. The search
		/// stops as soon as that's known: all sections could have the whole range.</returns>
		public List<int>? Find(ulong start, ulong end, ulong maxBytes) {
			var result = new List<int>();
			if (start >= end)
				return result;
			if (!Find(0, ranges.Length, start, end, ref maxBytes, result))
				return null;
			result.Sort();
			return result;
		}

		bool Find(int lo, int hi, ulong start, ulong end, ref ulong bytesLeft, List<int> result) {
			while (lo < hi) {
				int mid = lo + (hi - lo) / 2;
				if (maxEnds[mid] <= start)
					break;
				if (!Find(lo, mid, start, end, ref bytesLeft, result))
					return false;
				if (ranges[mid].Start >= end)
					break;
				if (ranges[mid].End > start) {
					ulong length = Math.Min(end, ranges[mid].End) - Math.Max(start, ranges[mid].Start);
					if (length > bytesLeft)
						return false;
					bytesLeft -= length;
					result.Add(sectionIndexes[mid]);
				}
				lo = mid + 1;
			}
			return true;
		}
	}
}
