// dnlib: See LICENSE.txt for more info

using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Strong name signature chunk
	/// </summary>
	public sealed class StrongNameSignature : IReuseChunk {
		readonly int size;

		/// <inheritdoc/>
		public FileOffset FileOffset { get; private set; }

		/// <inheritdoc/>
		public RVA RVA { get; private set; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="size">Size of strong name signature</param>
		public StrongNameSignature(int size) => this.size = size;

		bool IReuseChunk.CanReuse(RVA origRva, uint origSize) => (uint)size <= origSize;

		/// <inheritdoc/>
		public void SetOffset(FileOffset offset, RVA rva) {
			FileOffset = offset;
			RVA = rva;
		}

		/// <inheritdoc/>
		public uint GetFileLength() => (uint)size;

		/// <inheritdoc/>
		public uint GetVirtualSize() => GetFileLength();

		/// <inheritdoc/>
		public uint CalculateAlignment() => 0;

		/// <inheritdoc/>
		public void WriteTo(DataWriter writer) => writer.WriteZeros(size);
	}
}
