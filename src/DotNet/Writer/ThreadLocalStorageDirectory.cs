// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet.MD;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// The TLS directory (<c>IMAGE_TLS_DIRECTORY</c>). The OS creates a copy of the data for each thread. The data of a field
	/// (<c>FieldRVA</c> table) in it is thread-local, eg. <c>.data tls</c> in ilasm. Only .NET on Windows supports it.
	/// </summary>
	sealed class ThreadLocalStorageDirectory : IChunk {
		const int TlsDirectoryIndex = 9;
		const uint Alignment = 8;

		readonly ChunkList<ByteArrayChunk> data;
		readonly ByteArrayChunk index = new(new byte[4], 4);
		readonly PEHeaders peHeaders;
		readonly bool is64bit;
		uint dataAlignment;

		/// <inheritdoc/>
		public FileOffset FileOffset { get; private set; }

		/// <inheritdoc/>
		public RVA RVA { get; private set; }

		public ThreadLocalStorageDirectory(ChunkList<ByteArrayChunk> data, PEHeaders peHeaders, bool is64bit) {
			this.data = data;
			this.peHeaders = peHeaders;
			this.is64bit = is64bit;
		}

		/// <summary>
		/// Adds the data, the directory and the index to a writable section, and the relocations of the directory
		/// </summary>
		public void AddTo(PESection section, RelocDirectory relocDirectory) {
			// The offsets in each thread's copy are the same as in the file, so both must be aligned
			dataAlignment = Math.Max(Alignment, data.CalculateAlignment());
			section.Add(data, dataAlignment);
			section.Add(this, Alignment);
			// The OS writes to it
			section.Add(index, Alignment);
			// The start and end of the data and the address of the index
			uint pointerSize = is64bit ? 8U : 4;
			for (uint i = 0; i < 3; i++)
				relocDirectory.Add(this, i * pointerSize);
		}

		/// <inheritdoc/>
		public void SetOffset(FileOffset offset, RVA rva) {
			FileOffset = offset;
			RVA = rva;
		}

		/// <inheritdoc/>
		public uint GetFileLength() => is64bit ? 40U : 24;

		/// <inheritdoc/>
		public uint GetVirtualSize() => GetFileLength();

		/// <inheritdoc/>
		public uint CalculateAlignment() => 0;

		/// <inheritdoc/>
		public void WriteTo(DataWriter writer) {
			WritePointer(writer, (uint)data.RVA);
			WritePointer(writer, (uint)data.RVA + data.GetVirtualSize());
			WritePointer(writer, (uint)index.RVA);
			// No callbacks
			if (is64bit)
				writer.WriteUInt64(0);
			else
				writer.WriteUInt32(0);
			// Size of zero fill
			writer.WriteUInt32(0);
			// Bits 20-23 of the characteristics are the alignment of each thread's copy: 1 = 1 byte, 2 = 2 bytes, 3 = 4 bytes, etc
			uint alignmentBits = 1;
			for (uint alignment = dataAlignment; alignment > 1; alignment >>= 1)
				alignmentBits++;
			writer.WriteUInt32(alignmentBits << 20);
		}

		void WritePointer(DataWriter writer, uint rva) {
			// The image base can be anything, it's the original file's
			ulong address = unchecked(peHeaders.ImageBase + rva);
			if (is64bit)
				writer.WriteUInt64(address);
			else
				writer.WriteUInt32(unchecked((uint)address));
		}

		/// <summary>
		/// Checks whether the data at an RVA of a file is thread-local. It's the same check as in the CLR (<c>PEAssembly::IsRvaFieldTls()</c>).
		/// </summary>
		public static bool IsThreadLocalData(MD.Metadata metadata, uint rva) {
			// The CLR ignores the directory of an IL-only file
			if ((metadata.ImageCor20Header.Flags & ComImageFlags.ILOnly) != 0)
				return false;
			var peImage = metadata.PEImage;
			var optionalHeader = peImage.ImageNTHeaders.OptionalHeader;
			var directory = optionalHeader.DataDirectories[TlsDirectoryIndex];
			if (directory.VirtualAddress == 0)
				return false;
			bool is64bit = optionalHeader is ImageOptionalHeader64;
			uint size = is64bit ? 16U : 8;
			var reader = peImage.CreateReader(directory.VirtualAddress, size);
			if (reader.Length < size)
				return false;
			ulong start = is64bit ? reader.ReadUInt64() : reader.ReadUInt32();
			ulong end = is64bit ? reader.ReadUInt64() : reader.ReadUInt32();
			if (end <= start)
				return false;
			// The addresses can wrap around if the image base is too high
			ulong startRva = unchecked(start - optionalHeader.ImageBase);
			if (!is64bit)
				startRva = (uint)(startRva & uint.MaxValue);
			return rva >= startRva && rva - startRva < end - start;
		}
	}
}
