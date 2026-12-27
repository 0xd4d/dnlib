// dnlib: See LICENSE.txt for more info

using System;
using System.Runtime.InteropServices;
using System.Text;

namespace dnlib.IO {
	// Only for little endian CPUs: the values are read with the byte order of the CPU, see DataStreamFactory
	sealed unsafe class UnalignedNativeMemoryDataStream : DataStream {
		readonly byte* data;
#pragma warning disable IDE0052 // It's never read, it only keeps the owner alive
		// Frees the memory when it's finalized, or null. A DataReader has a reference to this instance, so the owner isn't
		// garbage collected before its last reader. The methods that don't only read one value call GC.KeepAlive(this):
		// this instance could otherwise be collected while the last read is still reading.
		readonly object? owner;
#pragma warning restore IDE0052

		public UnalignedNativeMemoryDataStream(byte* data, object? owner) {
			this.data = data;
			this.owner = owner;
		}

		public override void ReadBytes(uint offset, void* destination, int length) {
			var ps = data + offset;
			var pd = (byte*)destination;
			int count = length / 4;
			length %= 4;
			for (int i = 0; i < count; i++) {
				*(uint*)pd = *(uint*)ps;
				pd += 4;
				ps += 4;
			}
			for (int i = 0; i < length; i++, ps++, pd++)
				*pd = *ps;
			GC.KeepAlive(this);
		}

		public override void ReadBytes(uint offset, byte[] destination, int destinationIndex, int length) {
			Marshal.Copy(unchecked((IntPtr)(data + offset)), destination, destinationIndex, length);
			GC.KeepAlive(this);
		}

		public override byte ReadByte(uint offset) => *(data + offset);
		public override ushort ReadUInt16(uint offset) => *(ushort*)(data + offset);
		public override uint ReadUInt32(uint offset) => *(uint*)(data + offset);
		public override ulong ReadUInt64(uint offset) => *(ulong*)(data + offset);
		public override float ReadSingle(uint offset) => *(float*)(data + offset);
		public override double ReadDouble(uint offset) => *(double*)(data + offset);
		public override Guid ReadGuid(uint offset) => *(Guid*)(data + offset);
#pragma warning disable RS0030 // This class is only used if the CPU is little endian
		public override string ReadUtf16String(uint offset, int chars) {
			var s = new string((char*)(data + offset), 0, chars);
			GC.KeepAlive(this);
			return s;
		}
#pragma warning restore RS0030
		public override string ReadString(uint offset, int length, Encoding encoding) {
			var s = new string((sbyte*)(data + offset), 0, length, encoding);
			GC.KeepAlive(this);
			return s;
		}

		public override bool TryGetOffsetOf(uint offset, uint endOffset, byte value, out uint valueOffset) {
			bool found = TryGetOffsetOf(data, offset, endOffset, value, out valueOffset);
			GC.KeepAlive(this);
			return found;
		}

		static bool TryGetOffsetOf(byte* pd, uint offset, uint endOffset, byte value, out uint valueOffset) {
			// If this code gets updated, also update the other DataStream implementations

			byte* p = pd + offset;

			uint count = (endOffset - offset) / 4;
			for (uint i = 0; i < count; i++) {
				if (*p == value) {
					valueOffset = (uint)(p - pd);
					return true;
				}
				p++;
				if (*p == value) {
					valueOffset = (uint)(p - pd);
					return true;
				}
				p++;
				if (*p == value) {
					valueOffset = (uint)(p - pd);
					return true;
				}
				p++;
				if (*p == value) {
					valueOffset = (uint)(p - pd);
					return true;
				}
				p++;
			}

			byte* pe = pd + endOffset;
			while (p != pe) {
				if (*p == value) {
					valueOffset = (uint)(p - pd);
					return true;
				}
				p++;
			}
			valueOffset = 0;
			return false;
		}
	}
}
