// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.IO;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// The bytes that the writer's heaps (<see cref="StringsHeap"/>, <see cref="USHeap"/>, <see cref="BlobHeap"/>,
	/// <see cref="GuidHeap"/>) write, the offsets of the values they get from a populated (original) heap, and the
	/// raw data that replaces the bytes of a value.
	/// </summary>
	public class HeapBytesTests {
		static StringsStream StringsStreamOf(params byte[] data) =>
			new(ByteArrayDataReaderFactory.Create(data, null), 0, new StreamHeader(0, (uint)data.Length, "#Strings"));

		static USStream USStreamOf(params byte[] data) =>
			new(ByteArrayDataReaderFactory.Create(data, null), 0, new StreamHeader(0, (uint)data.Length, "#US"));

		static BlobStream BlobStreamOf(params byte[] data) =>
			new(ByteArrayDataReaderFactory.Create(data, null), 0, new StreamHeader(0, (uint)data.Length, "#Blob"));

		// The bytes of the heap without the padding that aligns it to 4 bytes
		static byte[] GetBytes(HeapBase heap) {
			heap.SetReadOnly();
			var stream = new MemoryStream();
			heap.WriteTo(new DataWriter(stream));
			return [.. stream.ToArray().Take((int)heap.GetRawLength())];
		}

		static byte[] Concat(params byte[][] arrays) => [.. arrays.SelectMany(a => a)];

		// A user string: its length (2 bytes per char + 1), its UTF-16 chars and the byte that says if it has special chars
		static byte[] UserString(string s, byte last = 0) => Concat([(byte)(s.Length * 2 + 1)], Encoding.Unicode.GetBytes(s), [last]);

		// Found by mutation testing: the offsets of the GUIDs and replaced raw data of GUIDs after the first one weren't tested.
		[Fact]
		public void TheOffsetOfAGuidIsItsIndexTimes16() {
			var guids = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
			var heap = new GuidHeap();
			foreach (var guid in guids)
				heap.Add(guid);
			Assert.Equal(new uint[] { 0, 16, 32 }, heap.GetAllRawData().Select(a => a.Key).ToArray());
			Assert.Equal(guids.Select(a => a.ToByteArray()).ToArray(), [.. heap.GetAllRawData().Select(a => a.Value)]);

			var second = Guid.NewGuid();
			var third = Guid.NewGuid();
			heap.SetRawData(16, second.ToByteArray());
			heap.SetRawData(32, third.ToByteArray());
			Assert.Equal(Concat(guids[0].ToByteArray(), second.ToByteArray(), third.ToByteArray()), GetBytes(heap));
		}

		// Found by mutation testing: Reserve() (called before anything is added) wasn't tested with values that were
		// already added or with a count that isn't positive.
		[Fact]
		public void ReserveKeepsTheValuesThatWereAdded() {
			var blob = new BlobHeap();
			uint blobOffset = blob.Add([1, 2]);
			blob.Reserve(100);
			Assert.Equal(blobOffset, blob.Add([1, 2]));

			var strings = new StringsHeap();
			uint id = strings.Add("Added");
			strings.Reserve(100);
			Assert.Equal(id, strings.Add("Added"));

			var strings2 = new StringsHeap();
			uint offset = strings2.Create("Created");
			strings2.Reserve(100);
			Assert.Equal(offset, strings2.Add("Created"));

			// Nothing to reserve
			var blob2 = new BlobHeap();
			blob2.Reserve(0);
			blob2.Reserve(-1);
			Assert.Equal(1U, blob2.Add([1]));
			var strings3 = new StringsHeap();
			strings3.Reserve(0);
			strings3.Reserve(-1);
			Assert.Equal(1U, strings3.Create("a"));
		}

		// Found by mutation testing: a second Populate() wasn't tested with an original heap that only has its zero
		// byte (nothing seems to have been added then).
		[Fact]
		public void PopulateCanNotBeCalledTwiceIfTheHeapIsOnlyAZeroByte() {
			var strings = new StringsHeap();
			strings.Populate(StringsStreamOf(0));
			Assert.Throws<InvalidOperationException>(() => strings.Populate(StringsStreamOf(0)));

			var us = new USHeap();
			us.Populate(USStreamOf(0));
			Assert.Throws<InvalidOperationException>(() => us.Populate(USStreamOf(0)));

			var blob = new BlobHeap();
			blob.Populate(BlobStreamOf(0));
			Assert.Throws<InvalidOperationException>(() => blob.Populate(BlobStreamOf(0)));
		}

		// Found by mutation testing: blobs at the end of a populated heap weren't tested (the last one ends at the
		// end of the heap, or its length is more than the bytes that are left).
		[Fact]
		public void ABlobAtTheEndOfAPopulatedHeapIsFoundIfItEndsInTheHeap() {
			var blob = new BlobHeap();
			blob.Populate(BlobStreamOf(0, 1, 0x42, 2, 0xAA, 0xBB));
			Assert.Equal(1U, blob.Add([0x42]));
			Assert.Equal(3U, blob.Add([0xAA, 0xBB]));
			Assert.Equal(6U, blob.GetRawLength());

			// 5 bytes but only one is left: it's skipped, the next byte is read as a length
			var blob2 = new BlobHeap();
			blob2.Populate(BlobStreamOf(0, 1, 0x42, 5, 1));
			Assert.Equal(1U, blob2.Add([0x42]));
			Assert.Equal(5U, blob2.Add([1, 2]));
		}

		// Found by mutation testing: the bytes of a blob or user string added with Create() weren't tested.
		[Fact]
		public void CreateWritesTheValue() {
			var blob = new BlobHeap();
			Assert.Equal(1U, blob.Create([0xAA, 0xBB]));
			Assert.Equal(new byte[] { 0, 2, 0xAA, 0xBB }, GetBytes(blob));

			var us = new USHeap();
			Assert.Equal(1U, us.Create("ab"));
			Assert.Equal(Concat([0], UserString("ab")), GetBytes(us));
		}

		// Found by mutation testing: replacing the raw data of more than one blob wasn't tested.
		[Fact]
		public void RawDataOfTwoBlobsIsReplaced() {
			var blob = new BlobHeap();
			Assert.Equal(1U, blob.Add([1]));
			Assert.Equal(3U, blob.Add([2, 3]));
			blob.SetRawData(1, [1, 9]);
			blob.SetRawData(3, [2, 8, 7]);
			Assert.Equal(new byte[] { 0, 1, 9, 2, 8, 7 }, GetBytes(blob));
		}

		// The original #US heap: "a", a zero byte (no string), "b" without its last byte (even length), "'" (its
		// last byte is 1) and "c" that ends at the end of the heap
		static readonly byte[] OriginalUSHeap = Concat(
			[0],
			UserString("a"),
			[0],
			[2, (byte)'b', 0],
			UserString("'", 1),
			UserString("c"));

		// Found by mutation testing: reading the strings of a populated #US heap wasn't tested with an even length,
		// a zero length, a last byte that is 1, or a string that ends at the end of the heap.
		[Fact]
		public void APopulatedUSHeapReturnsTheOffsetsOfItsStrings() {
			Assert.Equal(17, OriginalUSHeap.Length);
			var us = new USHeap();
			us.Populate(USStreamOf(OriginalUSHeap));
			Assert.Equal(1U, us.Add("a"));
			Assert.Equal(6U, us.Add("b"));
			Assert.Equal(9U, us.Add("'"));
			Assert.Equal(13U, us.Add("c"));
			// A zero length isn't the empty string: it has a last byte
			Assert.Equal(17U, us.Add(""));
			Assert.Equal(Concat(OriginalUSHeap, UserString("")), GetBytes(us));
		}

		// Found by mutation testing: the offsets and the replaced raw data of the user strings added to a populated
		// heap weren't tested, and neither was GetAllRawData() with a short string after a long one.
		[Fact]
		public void RawDataOfUserStringsAddedToAPopulatedHeap() {
			var us = new USHeap();
			us.Populate(USStreamOf(OriginalUSHeap));
			Assert.Equal(17U, us.Add("long"));
			Assert.Equal(27U, us.Add("x"));
			var allRawData = us.GetAllRawData().ToArray();
			Assert.Equal(new uint[] { 17, 27 }, allRawData.Select(a => a.Key).ToArray());
			Assert.Equal([UserString("long"), UserString("x")], allRawData.Select(a => a.Value).ToArray());

			us.SetRawData(17, UserString("LONG"));
			us.SetRawData(27, UserString("X"));
			Assert.Equal(Concat(OriginalUSHeap, UserString("LONG"), UserString("X")), GetBytes(us));
		}

		// Found by mutation testing: the chars that make the last byte of a user string 1 weren't tested at their
		// limits. ECMA-335 II.24.2.4: it's 1 if a char is greater than 0xFF or is 0x01-0x08, 0x0E-0x1F, 0x27, 0x2D
		// or 0x7F.
		[Theory]
		[InlineData(0x00, 0)]
		[InlineData(0x01, 1)]
		[InlineData(0x08, 1)]
		[InlineData(0x09, 0)]
		[InlineData(0x0D, 0)]
		[InlineData(0x0E, 1)]
		[InlineData(0x1F, 1)]
		[InlineData(0x20, 0)]
		[InlineData(0x26, 0)]
		[InlineData(0x27, 1)]
		[InlineData(0x2D, 1)]
		[InlineData(0x41, 0)]
		[InlineData(0x7E, 0)]
		[InlineData(0x7F, 1)]
		[InlineData(0x80, 0)]
		[InlineData(0xFF, 0)]
		[InlineData(0x100, 1)]
		[InlineData(0xFFFF, 1)]
		public void TheLastByteOfAUserStringSaysIfItHasASpecialChar(int c, byte last) {
			var s = "a" + (char)c + "a";
			var us = new USHeap();
			us.Add(s);
			Assert.Equal(Concat([0], UserString(s, last)), GetBytes(us));
		}

		// Found by mutation testing: a user string at offset 0xFFFFFF (the biggest offset in a token) wasn't tested.
		[Fact]
		public void AUserStringCanBeAtOffset0xFFFFFF() {
			var us = new USHeap();
			// 4 + 2 * n + 1 bytes and 2 + 2 * 100 + 1 bytes after the zero byte at offset 0
			const int n = 0x7FFFFB - 100;
			Assert.Equal(1U, us.Add(new string('a', n)));
			us.Add(new string('b', 100));
			Assert.Equal(0xFFFFFFU, us.GetRawLength());
			Assert.Equal(0xFFFFFFU, us.Add("c"));
			Assert.Throws<ModuleWriterException>(() => us.Add("d"));
		}

		// Found by mutation testing: a populated #Strings heap whose first byte isn't a zero byte wasn't tested with
		// the heap itself: the empty string is at the first zero byte, or is added if there's none.
		[Fact]
		public void TheEmptyStringIsAtTheFirstZeroByteOfAPopulatedStringsHeap() {
			var strings = new StringsHeap();
			strings.Populate(StringsStreamOf((byte)'a', (byte)'b', 0, (byte)'c', 0));
			Assert.Equal(2U, strings.Add(""));
			Assert.Equal(2U, strings.Add(null));
			Assert.Equal(5U, strings.GetRawLength());

			var strings2 = new StringsHeap();
			strings2.Populate(StringsStreamOf((byte)'a', (byte)'b'));
			Assert.Equal(2U, strings2.Add(""));
			strings2.AddOptimizedStringsAndSetReadOnly();
			Assert.Equal(new byte[] { (byte)'a', (byte)'b', 0 }, GetBytes(strings2));
		}

		// Found by mutation testing: a populated #Strings heap whose last string has no zero byte wasn't tested.
		[Fact]
		public void TheLastStringOfAPopulatedStringsHeapNeedsAZeroByte() {
			var strings = new StringsHeap();
			strings.Populate(StringsStreamOf(0, (byte)'a', 0, (byte)'b', (byte)'c'));
			Assert.Equal(1U, strings.Add("a"));
			uint id = strings.Add("bc");
			strings.AddOptimizedStringsAndSetReadOnly();
			Assert.Equal(5U, strings.GetOffset(id));
		}

		// Found by mutation testing: a string that is both added with Add() and with Create() wasn't tested: it's
		// stored once, where Create() put it.
		[Fact]
		public void AnAddedStringUsesTheSameStringThatWasCreated() {
			var strings = new StringsHeap();
			uint id = strings.Add("Name");
			uint offset = strings.Create("Name");
			strings.AddOptimizedStringsAndSetReadOnly();
			Assert.Equal(offset, strings.GetOffset(id));
			Assert.Equal(Encoding.UTF8.GetBytes("\0Name\0"), GetBytes(strings));
		}

		// Found by mutation testing: many strings that are both added and created weren't tested (the order of the
		// sorted strings with the same value).
		[Fact]
		public void ManyAddedStringsUseTheSameStringsThatWereCreated() {
			var names = Enumerable.Range(0, 100).Select(a => "Name" + a.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
			var strings = new StringsHeap();
			var ids = names.Select(a => strings.Add(a)).ToArray();
			var offsets = names.Select(a => strings.Create(a)).ToArray();
			uint length = strings.GetRawLength();
			strings.AddOptimizedStringsAndSetReadOnly();
			Assert.Equal(offsets, ids.Select(a => strings.GetOffset(a)).ToArray());
			Assert.Equal(length, strings.GetRawLength());
		}

		// Found by mutation testing: a string that starts with a NUL byte wasn't tested (it's the empty string to a
		// reader).
		[Fact]
		public void AStringThatStartsWithANulByteCanNotBeAddedToTheStringsHeap() {
			var strings = new StringsHeap();
			Assert.Throws<ArgumentException>(() => strings.Add("\0abc"));
			Assert.Throws<ArgumentException>(() => strings.Create("\0abc"));
		}

		// Found by mutation testing: the writer finishing the #Strings heap twice wasn't tested.
		[Fact]
		public void TheStringsHeapIsFinishedOnce() {
			var strings = new StringsHeap();
			strings.Add("a");
			strings.AddOptimizedStringsAndSetReadOnly();
			Assert.Throws<ModuleWriterException>(() => strings.AddOptimizedStringsAndSetReadOnly());
		}

		// Found by mutation testing: replacing the raw data of strings added to a populated #Strings heap wasn't tested.
		[Fact]
		public void RawDataOfStringsAddedToAPopulatedHeap() {
			var strings = new StringsHeap();
			strings.Populate(StringsStreamOf(0, (byte)'a', 0));
			Assert.Equal(3U, strings.Create("xy"));
			Assert.Equal(6U, strings.Create("z"));
			strings.SetRawData(3, Encoding.UTF8.GetBytes("XY\0"));
			strings.SetRawData(6, Encoding.UTF8.GetBytes("Z\0"));
			strings.AddOptimizedStringsAndSetReadOnly();
			Assert.Equal(Encoding.UTF8.GetBytes("\0a\0XY\0Z\0"), GetBytes(strings));
		}

		// A token only has room for the low 24 bits of an offset. A string of the original heap with a bigger offset was used
		// without an error: the token was the token of another string.
		[Fact]
		public void AStringOfAPopulatedUSHeapWithATooBigOffsetIsNotUsed() {
			var data = new byte[0x01000010];
			UserString("B").CopyTo(data, 0x00FFFFFF - 4);
			UserString("C").CopyTo(data, 0x00FFFFFF);
			UserString("D").CopyTo(data, 0x01000004);
			var us = new USHeap();
			us.Populate(USStreamOf(data));

			Assert.Equal(0x00FFFFFFU - 4, us.Add("B"));
			Assert.Equal(0x00FFFFFFU, us.Add("C"));
			Assert.Throws<ModuleWriterException>(() => us.Add("D"));
		}
	}
}
