// dnlib: See LICENSE.txt for more info

using System;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Stores a byte array
	/// </summary>
	public sealed class ByteArrayChunk : IReuseChunk {
		readonly uint alignment;

		/// <inheritdoc/>
		public FileOffset FileOffset { get; private set; }

		/// <inheritdoc/>
		public RVA RVA { get; private set; }

		/// <summary>
		/// Gets the data
		/// </summary>
		public byte[] Data { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="array">The data. It will be owned by this instance and can't be modified by
		/// other code if this instance is inserted as a <c>key</c> in a dictionary (because
		/// <see cref="GetHashCode"/> return value will be different if you modify the array). If
		/// it's never inserted as a <c>key</c> in a dictionary, then the contents can be modified,
		/// but shouldn't be resized after <see cref="SetOffset"/> has been called.</param>
		/// <param name="alignment">The alignment of the data</param>
		public ByteArrayChunk(byte[] array, uint alignment = 0) {
			Data = array ?? Array2.Empty<byte>();
			this.alignment = alignment;
		}

		bool IReuseChunk.CanReuse(RVA origRva, uint origSize) => (uint)Data.Length <= origSize;

		/// <inheritdoc/>
		public void SetOffset(FileOffset offset, RVA rva) {
			FileOffset = offset;
			RVA = rva;
		}

		/// <inheritdoc/>
		public uint GetFileLength() => (uint)Data.Length;

		/// <inheritdoc/>
		public uint GetVirtualSize() => GetFileLength();

		/// <inheritdoc/>
		public uint CalculateAlignment() => alignment;

		/// <inheritdoc/>
		public void WriteTo(DataWriter writer) => writer.WriteBytes(Data);

		/// <inheritdoc/>
		public override int GetHashCode() => Utils.GetHashCode(Data);

		/// <inheritdoc/>
		public override bool Equals(object? obj) {
			var other = obj as ByteArrayChunk;
			return other is not null && Utils.Equals(Data, other.Data);
		}
	}
}
