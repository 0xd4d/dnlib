// dnlib: See LICENSE.txt for more info

using System;
using dnlib.IO;

namespace dnlib.DotNet.MD {
	/// <summary>
	/// Represents the #Blob stream
	/// </summary>
	public sealed class BlobStream : HeapStream {
		// All offsets are ANDed with this value before they're used. The CLR only uses the low
		// 16 bits if it's a #- stream with a #JTD stream and the BigBlob bit isn't set.
		// See coreclr: md/enc/metamodelrw.cpp / CMiniMdRW::InitWithLargeTables() (m_iBlobsMask isn't updated)
		uint offsetMask = uint.MaxValue;

		internal void SetOffsetMask(uint mask) => offsetMask = mask;

		/// <inheritdoc/>
		public BlobStream() {
		}

		/// <inheritdoc/>
		public BlobStream(DataReaderFactory mdReaderFactory, uint metadataBaseOffset, StreamHeader streamHeader)
			: base(mdReaderFactory, metadataBaseOffset, streamHeader) {
		}

		/// <summary>
		/// Reads data
		/// </summary>
		/// <param name="offset">Offset of data</param>
		/// <returns>The data or <c>null</c> if invalid offset</returns>
		public byte[]? Read(uint offset) {
			offset &= offsetMask;
			// The CLR has a special check for offset 0. It always interprets it as
			// 0-length data, even if that first byte isn't 0 at all.
			if (offset == 0)
				return Array2.Empty<byte>();
			if (!TryCreateReader(offset, out var reader))
				return null;
			return reader.ToArray();
		}

		/// <summary>
		/// Reads data just like <see cref="Read"/>, but returns an empty array if
		/// offset is invalid
		/// </summary>
		/// <param name="offset">Offset of data</param>
		/// <returns>The data</returns>
		public byte[] ReadNoNull(uint offset) => Read(offset) ?? Array2.Empty<byte>();

		/// <summary>
		/// Creates a reader that can access a blob
		/// </summary>
		/// <param name="offset">Offset of blob</param>
		/// <returns>A new stream</returns>
		public DataReader CreateReader(uint offset) {
			if (TryCreateReader(offset, out var reader))
				return reader;
			return default;
		}

		/// <summary>
		/// Creates a reader that can access a blob or returns false on failure
		/// </summary>
		/// <param name="offset">Offset of blob</param>
		/// <param name="reader">Updated with the reader</param>
		/// <returns></returns>
		public bool TryCreateReader(uint offset, out DataReader reader) {
			offset &= offsetMask;
			// The CLR has a special check for offset 0. It always interprets it as
			// 0-length data, even if that first byte isn't 0 at all.
			if (offset == 0) {
				reader = dataReader.Slice(0, 0);
				return true;
			}
			reader = dataReader;
			if (!IsValidOffset(offset))
				return false;
			reader.Position = offset;
			if (!reader.TryReadCompressedUInt32(out uint length))
				return false;
			if (!reader.CanRead(length))
				return false;
			reader = reader.Slice(reader.Position, length);
			return true;
		}

		/// <summary>
		/// Creates a reader that starts at the data of a blob but ends at the end of the heap, not at the end of the blob
		/// </summary>
		/// <param name="offset">Offset of blob</param>
		/// <param name="reader">Updated with the reader</param>
		/// <returns><c>false</c> if there's no blob at <paramref name="offset"/></returns>
		internal bool TryCreateReaderToEndOfHeap(uint offset, out DataReader reader) {
			if (!TryCreateReader(offset, out reader) || (offset & offsetMask) == 0)
				return false;
			reader = dataReader;
			reader.Position = offset & offsetMask;
			if (!reader.TryReadCompressedUInt32(out _))
				return false;
			reader = reader.Slice(reader.Position);
			return true;
		}
	}
}
