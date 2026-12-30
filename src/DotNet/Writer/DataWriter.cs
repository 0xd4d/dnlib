// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Writes data
	/// </summary>
	public sealed class DataWriter {
		readonly byte[] buffer;
		const int BUFFER_LEN = 8;

		internal Stream InternalStream { get; }

		/// <summary>
		/// Gets/sets the position of the stream. The stream must be seekable.
		/// </summary>
		public long Position {
			get => InternalStream.Position;
			set => InternalStream.Position = value;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="stream">Destination stream. It must be writable. It must also be seekable (<see cref="Stream.CanSeek"/>) if
		/// <see cref="Position"/> is used. A lot of code that gets a <see cref="DataWriter"/> uses it, eg.
		/// <see cref="IChunk.WriteTo(DataWriter)"/>. The stream isn't read, and it doesn't have to be at position 0: data is
		/// written at its current position. This class has no buffer, and it never flushes or closes the stream.</param>
		/// <exception cref="ArgumentNullException"><paramref name="stream"/> is <c>null</c></exception>
		public DataWriter(Stream stream) {
			if (stream is null)
				ThrowArgumentNullException(nameof(stream));
			InternalStream = stream;
			buffer = new byte[BUFFER_LEN];
		}

		[DoesNotReturn]
		static void ThrowArgumentNullException(string paramName) => throw new ArgumentNullException(paramName);
		static void ThrowArgumentOutOfRangeException(string message) => throw new ArgumentOutOfRangeException(message);

		/// <summary>
		/// Writes a <see cref="bool"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteBoolean(bool value) => InternalStream.WriteByte(value ? unchecked((byte)1) : unchecked((byte)0));

		/// <summary>
		/// Writes a <see cref="sbyte"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteSByte(sbyte value) => InternalStream.WriteByte(unchecked((byte)value));

		/// <summary>
		/// Writes a <see cref="byte"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteByte(byte value) => InternalStream.WriteByte(value);

		/// <summary>
		/// Writes a <see cref="short"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteInt16(short value) {
			var buffer = this.buffer;
			buffer[0] = unchecked((byte)value);
			buffer[1] = unchecked((byte)(value >> 8));
			InternalStream.Write(buffer, 0, 2);
		}

		/// <summary>
		/// Writes a <see cref="ushort"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteUInt16(ushort value) {
			var buffer = this.buffer;
			buffer[0] = unchecked((byte)value);
			buffer[1] = unchecked((byte)(value >> 8));
			InternalStream.Write(buffer, 0, 2);
		}

		/// <summary>
		/// Writes a <see cref="int"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteInt32(int value) {
			var buffer = this.buffer;
			buffer[0] = unchecked((byte)value);
			buffer[1] = unchecked((byte)(value >> 8));
			buffer[2] = unchecked((byte)(value >> 16));
			buffer[3] = unchecked((byte)(value >> 24));
			InternalStream.Write(buffer, 0, 4);
		}

		/// <summary>
		/// Writes a <see cref="uint"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteUInt32(uint value) {
			var buffer = this.buffer;
			buffer[0] = unchecked((byte)value);
			buffer[1] = unchecked((byte)(value >> 8));
			buffer[2] = unchecked((byte)(value >> 16));
			buffer[3] = unchecked((byte)(value >> 24));
			InternalStream.Write(buffer, 0, 4);
		}

		/// <summary>
		/// Writes a <see cref="long"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteInt64(long value) {
			var buffer = this.buffer;
			buffer[0] = unchecked((byte)value);
			buffer[1] = unchecked((byte)(value >> 8));
			buffer[2] = unchecked((byte)(value >> 16));
			buffer[3] = unchecked((byte)(value >> 24));
			buffer[4] = unchecked((byte)(value >> 32));
			buffer[5] = unchecked((byte)(value >> 40));
			buffer[6] = unchecked((byte)(value >> 48));
			buffer[7] = unchecked((byte)(value >> 56));
			InternalStream.Write(buffer, 0, 8);
		}

		/// <summary>
		/// Writes a <see cref="ulong"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteUInt64(ulong value) {
			var buffer = this.buffer;
			buffer[0] = unchecked((byte)value);
			buffer[1] = unchecked((byte)(value >> 8));
			buffer[2] = unchecked((byte)(value >> 16));
			buffer[3] = unchecked((byte)(value >> 24));
			buffer[4] = unchecked((byte)(value >> 32));
			buffer[5] = unchecked((byte)(value >> 40));
			buffer[6] = unchecked((byte)(value >> 48));
			buffer[7] = unchecked((byte)(value >> 56));
			InternalStream.Write(buffer, 0, 8);
		}

		/// <summary>
		/// Writes a <see cref="float"/>
		/// </summary>
		/// <param name="value">Value</param>
		public unsafe void WriteSingle(float value) {
			uint tmp = *(uint*)&value;
			var buffer = this.buffer;
			buffer[0] = unchecked((byte)tmp);
			buffer[1] = unchecked((byte)(tmp >> 8));
			buffer[2] = unchecked((byte)(tmp >> 16));
			buffer[3] = unchecked((byte)(tmp >> 24));
			InternalStream.Write(buffer, 0, 4);
		}

		/// <summary>
		/// Writes a <see cref="double"/>
		/// </summary>
		/// <param name="value">Value</param>
		public unsafe void WriteDouble(double value) {
			ulong tmp = *(ulong*)&value;
			var buffer = this.buffer;
			buffer[0] = unchecked((byte)tmp);
			buffer[1] = unchecked((byte)(tmp >> 8));
			buffer[2] = unchecked((byte)(tmp >> 16));
			buffer[3] = unchecked((byte)(tmp >> 24));
			buffer[4] = unchecked((byte)(tmp >> 32));
			buffer[5] = unchecked((byte)(tmp >> 40));
			buffer[6] = unchecked((byte)(tmp >> 48));
			buffer[7] = unchecked((byte)(tmp >> 56));
			InternalStream.Write(buffer, 0, 8);
		}

		/// <summary>
		/// Writes bytes
		/// </summary>
		/// <param name="source">Bytes to write</param>
		public void WriteBytes(byte[] source) => InternalStream.Write(source, 0, source.Length);

		/// <summary>
		/// Writes bytes
		/// </summary>
		/// <param name="source">Bytes to write</param>
		/// <param name="index">Index to start copying from</param>
		/// <param name="length">Number of bytes to copy</param>
		public void WriteBytes(byte[] source, int index, int length) => InternalStream.Write(source, index, length);

		/// <summary>
		/// Writes a compressed <see cref="uint"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteCompressedUInt32(uint value) {
			var stream = InternalStream;
			if (value <= 0x7F)
				stream.WriteByte(unchecked((byte)value));
			else if (value <= 0x3FFF) {
				stream.WriteByte(unchecked((byte)((value >> 8) | 0x80)));
				stream.WriteByte(unchecked((byte)value));
			}
			else if (value <= 0x1FFFFFFF) {
				var buffer = this.buffer;
				buffer[0] = unchecked((byte)((value >> 24) | 0xC0));
				buffer[1] = unchecked((byte)(value >> 16));
				buffer[2] = unchecked((byte)(value >> 8));
				buffer[3] = unchecked((byte)value);
				stream.Write(buffer, 0, 4);
			}
			else
				ThrowArgumentOutOfRangeException("UInt32 value can't be compressed");
		}

		/// <summary>
		/// Writes a compressed <see cref="int"/>
		/// </summary>
		/// <param name="value"></param>
		public void WriteCompressedInt32(int value) {
			var stream = InternalStream;
			// This is almost identical to compressing a UInt32, except that we first
			// recode value so the sign bit is in bit 0. Then we compress it the same
			// way a UInt32 is compressed.
			uint sign = unchecked((uint)value) >> 31;
			if (value is >= -0x40 and <= 0x3F) {
				uint v = (uint)((value & 0x3F) << 1) | sign;
				stream.WriteByte(unchecked((byte)v));
			}
			else if (value is >= -0x2000 and <= 0x1FFF) {
				uint v = ((uint)(value & 0x1FFF) << 1) | sign;
				stream.WriteByte(unchecked((byte)((v >> 8) | 0x80)));
				stream.WriteByte(unchecked((byte)v));
			}
			else if (value is >= -0x10000000 and <= 0x0FFFFFFF) {
				uint v = ((uint)(value & 0x0FFFFFFF) << 1) | sign;
				var buffer = this.buffer;
				buffer[0] = unchecked((byte)((v >> 24) | 0xC0));
				buffer[1] = unchecked((byte)(v >> 16));
				buffer[2] = unchecked((byte)(v >> 8));
				buffer[3] = unchecked((byte)v);
				stream.Write(buffer, 0, 4);
			}
			else
				ThrowArgumentOutOfRangeException("Int32 value can't be compressed");
		}

		/// <summary>
		/// Gets the size of a compressed <see cref="uint"/>, see <see cref="WriteCompressedUInt32(uint)"/>
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public static int GetCompressedUInt32Length(uint value) {
			if (value <= 0x7F)
				return 1;
			if (value <= 0x3FFF)
				return 2;
			if (value <= 0x1FFFFFFF)
				return 4;
			ThrowArgumentOutOfRangeException("UInt32 value can't be compressed");
			return 0;
		}
	}
}
