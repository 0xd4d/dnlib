// dnlib: See LICENSE.txt for more info

using System;
using System.Text;
using dnlib.IO;

namespace dnlib.Tests.IO {
	/// <summary>
	/// A reader factory whose data can have up to 4 GB without using memory: every byte is the same, except the bytes of the
	/// parts that the test passes. It tests files that have more than 2 GB without creating them.
	/// </summary>
	sealed class HugeDataReaderFactory : DataReaderFactory {
		readonly HugeDataStream stream;

		public HugeDataReaderFactory(uint length, byte fill, params (uint offset, byte[] data)[] parts) {
			Length = length;
			stream = new HugeDataStream(fill, parts);
		}

		public override string? Filename => null;
		public override uint Length { get; }
		public override DataReader CreateReader(uint offset, uint length) => CreateReader(stream, offset, length);
		public override void Dispose() { }

		sealed class HugeDataStream : DataStream {
			readonly byte fill;
			readonly (uint offset, byte[] data)[] parts;

			public HugeDataStream(byte fill, (uint offset, byte[] data)[] parts) {
				this.fill = fill;
				this.parts = parts;
			}

			byte[] Read(uint offset, int length) {
				var bytes = new byte[length];
				ReadBytes(offset, bytes, 0, length);
				return bytes;
			}

			public override unsafe void ReadBytes(uint offset, void* destination, int length) {
				var bytes = Read(offset, length);
				for (int i = 0; i < length; i++)
					((byte*)destination)[i] = bytes[i];
			}

			public override void ReadBytes(uint offset, byte[] destination, int destinationIndex, int length) {
				for (int i = 0; i < length; i++)
					destination[destinationIndex + i] = fill;
				foreach (var (partOffset, data) in parts) {
					long start = Math.Max(partOffset, offset);
					long end = Math.Min((long)partOffset + data.Length, (long)offset + length);
					if (start < end)
						Array.Copy(data, start - partOffset, destination, destinationIndex + (start - offset), end - start);
				}
			}

			ulong ReadNumber(uint offset, int size) {
				var bytes = Read(offset, size);
				ulong value = 0;
				for (int i = size - 1; i >= 0; i--)
					value = value << 8 | bytes[i];
				return value;
			}

			public override byte ReadByte(uint offset) => (byte)ReadNumber(offset, 1);
			public override ushort ReadUInt16(uint offset) => (ushort)ReadNumber(offset, 2);
			public override uint ReadUInt32(uint offset) => (uint)ReadNumber(offset, 4);
			public override ulong ReadUInt64(uint offset) => ReadNumber(offset, 8);
			public override float ReadSingle(uint offset) => throw new NotSupportedException();
			public override double ReadDouble(uint offset) => throw new NotSupportedException();
			public override string ReadUtf16String(uint offset, int chars) => Encoding.Unicode.GetString(Read(offset, chars * 2));
			public override string ReadString(uint offset, int length, Encoding encoding) => encoding.GetString(Read(offset, length));

			public override bool TryGetOffsetOf(uint offset, uint endOffset, byte value, out uint valueOffset) {
				ulong found = ulong.MaxValue;
				foreach (var (partOffset, data) in parts) {
					for (int i = 0; i < data.Length; i++) {
						if (data[i] == value && (ulong)partOffset + (uint)i >= offset)
							found = Math.Min(found, (ulong)partOffset + (uint)i);
					}
				}
				if (fill == value) {
					ulong position = offset;
					while (position < Math.Min(found, endOffset) && ReadByte((uint)position) != value)
						position++;
					found = Math.Min(found, position);
				}
				valueOffset = (uint)Math.Min(found, endOffset);
				return found < endOffset;
			}
		}
	}
}
