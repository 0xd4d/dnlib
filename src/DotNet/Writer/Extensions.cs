// dnlib: See LICENSE.txt for more info

using System;
using System.ComponentModel;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Extension methods
	/// </summary>
	static partial class Extensions {
		/// <summary>
		/// Write zeros
		/// </summary>
		/// <param name="writer">this</param>
		/// <param name="count">Number of zeros</param>
		public static void WriteZeros(this DataWriter writer, int count) {
			while (count >= 8) {
				writer.WriteUInt64(0);
				count -= 8;
			}
			for (int i = 0; i < count; i++)
				writer.WriteByte(0);
		}

		/// <summary>
		/// Write zeros. There can be more than 2 GB, eg. if a chunk's virtual size is much bigger than its data.
		/// </summary>
		/// <param name="writer">this</param>
		/// <param name="count">Number of zeros</param>
		internal static void WriteZeros(this DataWriter writer, uint count) {
			const int BufferSize = 0x10000;
			if (count >= BufferSize) {
				var zeros = new byte[BufferSize];
				for (; count >= BufferSize; count -= BufferSize)
					writer.WriteBytes(zeros);
			}
			writer.WriteZeros((int)count);
		}

		/// <summary>
		/// Write zeros
		/// </summary>
		/// <param name="writer">this</param>
		/// <param name="count">Number of zeros</param>
		[Obsolete("Use " + nameof(WriteZeros) + "() instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static void WriteZeroes(this DataWriter writer, int count) => writer.WriteZeros(count);
	}
}
