// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.IO;
using dnlib.DotNet.MD;
using System.Diagnostics;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// #Strings heap
	/// </summary>
	public sealed class StringsHeap : HeapBase, IOffsetHeap<UTF8String> {
		Dictionary<UTF8String, uint> cachedDict = new(UTF8StringEqualityComparer.Instance);
		readonly List<UTF8String> cached = [];
		uint nextOffset = 1;
		// The offset of the empty string: 0, or the offset of a zero byte if the first byte of the original heap
		// isn't zero (the string at offset 0 isn't empty then)
		uint emptyStringOffset;
		byte[]? originalData;
		Dictionary<uint, byte[]>? userRawData;
		Dictionary<UTF8String, StringsOffsetInfo> toStringsOffsetInfo = new(UTF8StringEqualityComparer.Instance);
		Dictionary<uint, StringsOffsetInfo> offsetIdToInfo = [];

		// Makes room for about this many strings, if nothing has been added yet
		internal void Reserve(int strings) {
			if (strings <= 0 || cachedDict.Count != 0 || toStringsOffsetInfo.Count != 0 || offsetIdToInfo.Count != 0)
				return;
			cachedDict = new Dictionary<UTF8String, uint>(strings, UTF8StringEqualityComparer.Instance);
			toStringsOffsetInfo = new Dictionary<UTF8String, StringsOffsetInfo>(strings, UTF8StringEqualityComparer.Instance);
			offsetIdToInfo = new Dictionary<uint, StringsOffsetInfo>(strings);
		}
		readonly List<StringsOffsetInfo> stringsOffsetInfos = [];
		const uint STRINGS_ID_FLAG = 0x80000000;
		uint stringsId = STRINGS_ID_FLAG | 0;

		sealed class StringsOffsetInfo {
			public StringsOffsetInfo(UTF8String value, uint stringsId) {
				Value = value;
				StringsId = stringsId;
				Debug2.Assert((stringsId & STRINGS_ID_FLAG) != 0);
			}
			public readonly UTF8String Value;
			public readonly uint StringsId;
			public uint StringsOffset;
			public override string ToString() => $"{StringsId:X8} {StringsOffset:X4} {Value.String}";
		}

		/// <inheritdoc/>
		public override string Name => "#Strings";

		/// <summary>
		/// Populates strings from an existing <see cref="StringsStream"/> (eg. to preserve
		/// string offsets)
		/// </summary>
		/// <param name="stringsStream">The #Strings stream with the original content</param>
		public void Populate(StringsStream? stringsStream) {
			if (isReadOnly)
				throw new ModuleWriterException("Trying to modify #Strings when it's read-only");
			if (originalData is not null)
				throw new InvalidOperationException("Can't call method twice");
			if (nextOffset != 1)
				throw new InvalidOperationException("Add() has already been called");
			if (stringsStream is null || stringsStream.StreamLength == 0)
				return;

			var reader = stringsStream.CreateReader();
			originalData = reader.ToArray();
			nextOffset = (uint)originalData.Length;
			Populate(ref reader);
			if (originalData[0] != 0) {
				int zeroIndex = Array.IndexOf(originalData, (byte)0);
				emptyStringOffset = zeroIndex >= 0 ? (uint)zeroIndex : AddToCache(UTF8String.Empty);
			}
		}

		void Populate(ref DataReader reader) {
			reader.Position = 1;
			while (reader.Position < reader.Length) {
				uint offset = (uint)reader.Position;
				var bytes = reader.TryReadBytesUntil(0);
				if (bytes is null)
					break;

				reader.ReadByte();  // terminating zero
				if (bytes.Length == 0)
					continue;

				var s = new UTF8String(bytes);
				if (!cachedDict.ContainsKey(s))
					cachedDict[s] = offset;
			}
		}

		internal void AddOptimizedStringsAndSetReadOnly() {
			if (isReadOnly)
				throw new ModuleWriterException("Trying to modify #Strings when it's read-only");
			SetReadOnly();

			// A string that's the end of another string isn't stored, it uses the end of the other string. Sorted
			// by their bytes read from the end, a string comes right after the strings that end with it. The
			// strings that already have an offset (those of the original heap if Populate() was called, and the
			// ones added by Create()) are sorted with the new strings so their ends are used too.
			var sortedStrings = new List<SortedString>(cachedDict.Count + stringsOffsetInfos.Count);
			foreach (var kv in cachedDict)
				sortedStrings.Add(new SortedString(kv.Key, kv.Value, null));
			foreach (var info in stringsOffsetInfos)
				sortedStrings.Add(new SortedString(info.Value, 0, info));
			sortedStrings.Sort(Comparison_SortedStringSorter);

			UTF8String? prevValue = null;
			uint prevOffset = 0;
			foreach (var sortedString in sortedStrings) {
				uint offset = sortedString.Offset;
				var info = sortedString.Info;
				if (info is not null) {
					if (prevValue is not null && EndsWith(prevValue, info.Value))
						offset = prevOffset + (uint)(prevValue.Data.Length - info.Value.Data.Length);
					else
						offset = AddToCache(info.Value);
					info.StringsOffset = offset;
				}
				prevValue = sortedString.Value;
				prevOffset = offset;
			}
		}

		// A string that has an offset in the heap (Info is null) or a new string that needs one
		readonly struct SortedString {
			public SortedString(UTF8String value, uint offset, StringsOffsetInfo? info) {
				Value = value;
				Offset = offset;
				Info = info;
			}
			public readonly UTF8String Value;
			public readonly uint Offset;
			public readonly StringsOffsetInfo? Info;
		}

		static bool EndsWith(UTF8String s, UTF8String value) {
			var d = s.Data;
			var vd = value.Data;
			int i = d.Length - vd.Length;
			if (i < 0)
				return false;
			for (int vi = 0; vi < vd.Length; vi++) {
				if (d[i] != vd[vi])
					return false;
				i++;
			}
			return true;
		}

		static readonly Comparison<SortedString> Comparison_SortedStringSorter = SortedStringSorter;
		static int SortedStringSorter(SortedString a, SortedString b) {
			var da = a.Value.Data;
			var db = b.Value.Data;
			int ai = da.Length - 1;
			int bi = db.Length - 1;
			int len = Math.Min(da.Length, db.Length);
			while (len > 0) {
				int c = da[ai] - db[bi];
				if (c != 0)
					return c;
				ai--;
				bi--;
				len--;
			}
			if (da.Length != db.Length)
				return db.Length - da.Length;
			// The same string: the one that has an offset is first so the new one uses it
			return (a.Info is null ? 0 : 1) - (b.Info is null ? 0 : 1);
		}

		/// <summary>
		/// Adds a string to the #Strings heap. The returned value is not necessarily an offset in
		/// the #Strings heap. Call <see cref="GetOffset(uint)"/> to get the offset.
		/// </summary>
		/// <param name="s">The string</param>
		/// <returns>The offset id. This is not a #Strings offset. Call <see cref="GetOffset(uint)"/> to get the #Strings offset</returns>
		public uint Add(UTF8String? s) {
			if (isReadOnly)
				throw new ModuleWriterException("Trying to modify #Strings when it's read-only");
			if (UTF8String.IsNullOrEmpty(s))
				return emptyStringOffset;

			if (toStringsOffsetInfo.TryGetValue(s, out var info))
				return info.StringsId;
			if (cachedDict.TryGetValue(s, out uint offset))
				return offset;

			int nulIndex = Array.IndexOf(s.Data, (byte)0);
			if (nulIndex >= 0)
				return Add(RemoveNul(s, nulIndex));
			info = new StringsOffsetInfo(s, stringsId++);
			Debug2.Assert(!toStringsOffsetInfo.ContainsKey(s));
			Debug2.Assert(!offsetIdToInfo.ContainsKey(info.StringsId));
			toStringsOffsetInfo[s] = info;
			offsetIdToInfo[info.StringsId] = info;
			stringsOffsetInfos.Add(info);
			return info.StringsId;
		}

		/// <summary>
		/// Gets the offset of a string in the #Strings heap. This method can only be called after
		/// all strings have been added.
		/// </summary>
		/// <param name="offsetId">Offset id returned by <see cref="Add(UTF8String)"/></param>
		/// <returns></returns>
		public uint GetOffset(uint offsetId) {
			if (!isReadOnly)
				throw new ModuleWriterException("This method can only be called after all strings have been added and this heap is read-only");
			if ((offsetId & STRINGS_ID_FLAG) == 0)
				return offsetId;
			if (offsetIdToInfo.TryGetValue(offsetId, out var info)) {
				Debug2.Assert(info.StringsOffset != 0);
				return info.StringsOffset;
			}
			throw new ArgumentOutOfRangeException(nameof(offsetId));
		}

		/// <summary>
		/// Adds a string to the #Strings heap, but does not re-use an existing position
		/// </summary>
		/// <param name="s">The string</param>
		/// <returns>The offset of the string in the #Strings heap</returns>
		public uint Create(UTF8String? s) {
			if (isReadOnly)
				throw new ModuleWriterException("Trying to modify #Strings when it's read-only");
			if (UTF8String.IsNullOrEmpty(s))
				s = UTF8String.Empty;
			int nulIndex = Array.IndexOf(s.Data, (byte)0);
			if (nulIndex >= 0)
				s = RemoveNul(s, nulIndex);
			return AddToCache(s);
		}

		/// <summary>
		/// Called if a string has a NUL byte. If it's <c>null</c>, an <see cref="ArgumentException"/>
		/// is thrown, else the string is truncated at the first NUL byte (that's what a reader sees)
		/// after this has been called.
		/// </summary>
		internal Action<UTF8String>? InvalidStringError { get; set; }

		UTF8String RemoveNul(UTF8String s, int nulIndex) {
			var error = InvalidStringError ?? throw new ArgumentException("Strings in the #Strings heap can't contain NUL bytes");
			error(s);
			var data = new byte[nulIndex];
			Array.Copy(s.Data, data, data.Length);
			return new UTF8String(data);
		}

		uint AddToCache(UTF8String s) {
			uint offset;
			cached.Add(s);
			cachedDict[s] = offset = nextOffset;
			nextOffset = OffsetUtils.Add(nextOffset, (uint)s.Data.Length, 1);
			return offset;
		}

		/// <inheritdoc/>
		public override uint GetRawLength() => nextOffset;

		/// <inheritdoc/>
		protected override void WriteToImpl(DataWriter writer) {
			if (originalData is not null)
				writer.WriteBytes(originalData);
			else
				writer.WriteByte(0);

			uint offset = originalData is not null ? (uint)originalData.Length : 1;
			foreach (var s in cached) {
				if (userRawData is not null && userRawData.TryGetValue(offset, out var rawData)) {
					if (rawData.Length != s.Data.Length + 1)
						throw new InvalidOperationException("Invalid length of raw data");
					writer.WriteBytes(rawData);
				}
				else {
					writer.WriteBytes(s.Data);
					writer.WriteByte(0);
				}
				offset += (uint)s.Data.Length + 1;
			}
		}

		/// <inheritdoc/>
		public int GetRawDataSize(UTF8String data) => data.Data.Length + 1;

		/// <inheritdoc/>
		public void SetRawData(uint offset, byte[] rawData) {
			userRawData ??= [];
			userRawData[offset] = rawData ?? throw new ArgumentNullException(nameof(rawData));
		}

		/// <inheritdoc/>
		public IEnumerable<KeyValuePair<uint, byte[]>> GetAllRawData() {
			uint offset = originalData is not null ? (uint)originalData.Length : 1;
			foreach (var s in cached) {
				var rawData = new byte[s.Data.Length + 1];
				Array.Copy(s.Data, rawData, s.Data.Length);
				yield return new KeyValuePair<uint, byte[]>(offset, rawData);
				offset += (uint)rawData.Length;
			}
		}
	}
}
