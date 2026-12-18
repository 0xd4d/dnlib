// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Writes data
	/// </summary>
	public unsafe struct ArrayWriter {
		/// <summary>
		/// Gets the current position
		/// </summary>
		public int Position { readonly get; set; }

		readonly byte[] data;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="data">Destination array</param>
		public ArrayWriter(byte[] data) {
			this.data = data;
			Position = 0;
		}

		/// <summary>
		/// Writes a <see cref="sbyte"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteSByte(sbyte value) => data[Position++] = unchecked((byte)value);

		/// <summary>
		/// Writes a <see cref="byte"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteByte(byte value) => data[Position++] = value;

		/// <summary>
		/// Writes a <see cref="short"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteInt16(short value) {
			data[Position++] = unchecked((byte)value);
			data[Position++] = unchecked((byte)(value >> 8));
		}

		/// <summary>
		/// Writes a <see cref="ushort"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteUInt16(ushort value) {
			data[Position++] = unchecked((byte)value);
			data[Position++] = unchecked((byte)(value >> 8));
		}

		/// <summary>
		/// Writes a <see cref="int"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteInt32(int value) {
			Debug2.Assert(Position + 4 <= this.data.Length);
			var data = this.data;
			int position = Position;
			data[position] = unchecked((byte)value);
			data[position + 1] = unchecked((byte)(value >> 8));
			data[position + 2] = unchecked((byte)(value >> 16));
			data[position + 3] = unchecked((byte)(value >> 24));
			Position = position + 4;
		}

		/// <summary>
		/// Writes a <see cref="uint"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteUInt32(uint value) {
			Debug2.Assert(Position + 4 <= this.data.Length);
			var data = this.data;
			int position = Position;
			data[position] = unchecked((byte)value);
			data[position + 1] = unchecked((byte)(value >> 8));
			data[position + 2] = unchecked((byte)(value >> 16));
			data[position + 3] = unchecked((byte)(value >> 24));
			Position = position + 4;
		}

		/// <summary>
		/// Writes a <see cref="long"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteInt64(long value) {
			Debug2.Assert(Position + 8 <= this.data.Length);
			var data = this.data;
			int position = Position;
			data[position] = unchecked((byte)value);
			data[position + 1] = unchecked((byte)(value >> 8));
			data[position + 2] = unchecked((byte)(value >> 16));
			data[position + 3] = unchecked((byte)(value >> 24));
			data[position + 4] = unchecked((byte)(value >> 32));
			data[position + 5] = unchecked((byte)(value >> 40));
			data[position + 6] = unchecked((byte)(value >> 48));
			data[position + 7] = unchecked((byte)(value >> 56));
			Position = position + 8;
		}

		/// <summary>
		/// Writes a <see cref="ulong"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteUInt64(ulong value) {
			Debug2.Assert(Position + 8 <= this.data.Length);
			var data = this.data;
			int position = Position;
			data[position] = unchecked((byte)value);
			data[position + 1] = unchecked((byte)(value >> 8));
			data[position + 2] = unchecked((byte)(value >> 16));
			data[position + 3] = unchecked((byte)(value >> 24));
			data[position + 4] = unchecked((byte)(value >> 32));
			data[position + 5] = unchecked((byte)(value >> 40));
			data[position + 6] = unchecked((byte)(value >> 48));
			data[position + 7] = unchecked((byte)(value >> 56));
			Position = position + 8;
		}

		/// <summary>
		/// Writes a <see cref="float"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteSingle(float value) {
			Debug2.Assert(Position + 4 <= this.data.Length);
			uint tmp = *(uint*)&value;
			var data = this.data;
			int position = Position;
			data[position] = unchecked((byte)tmp);
			data[position + 1] = unchecked((byte)(tmp >> 8));
			data[position + 2] = unchecked((byte)(tmp >> 16));
			data[position + 3] = unchecked((byte)(tmp >> 24));
			Position = position + 4;
		}

		/// <summary>
		/// Writes a <see cref="double"/>
		/// </summary>
		/// <param name="value">Value</param>
		public void WriteDouble(double value) {
			Debug2.Assert(Position + 8 <= this.data.Length);
			ulong tmp = *(ulong*)&value;
			var data = this.data;
			int position = Position;
			data[position] = unchecked((byte)tmp);
			data[position + 1] = unchecked((byte)(tmp >> 8));
			data[position + 2] = unchecked((byte)(tmp >> 16));
			data[position + 3] = unchecked((byte)(tmp >> 24));
			data[position + 4] = unchecked((byte)(tmp >> 32));
			data[position + 5] = unchecked((byte)(tmp >> 40));
			data[position + 6] = unchecked((byte)(tmp >> 48));
			data[position + 7] = unchecked((byte)(tmp >> 56));
			Position = position + 8;
		}

		/// <summary>
		/// Writes bytes
		/// </summary>
		/// <param name="source">Bytes</param>
		public void WriteBytes(byte[] source) => WriteBytes(source, 0, source.Length);

		/// <summary>
		/// Writes bytes
		/// </summary>
		/// <param name="source">Bytes</param>
		/// <param name="index">Source index</param>
		/// <param name="length">Number of bytes to write</param>
		public void WriteBytes(byte[] source, int index, int length) {
			Array.Copy(source, index, data, Position, length);
			Position += length;
		}
	}
}
