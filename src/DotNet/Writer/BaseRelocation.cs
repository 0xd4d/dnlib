// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.PE;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// The location of an address in a PE file. The address must be updated if the image base is changed.
	/// </summary>
	readonly struct BaseRelocation {
		/// <summary>IMAGE_REL_BASED_ABSOLUTE: it's not an address, it's padding</summary>
		const uint ABSOLUTE = 0;
		/// <summary>IMAGE_REL_BASED_HIGHLOW: a 32-bit address</summary>
		public const uint HIGHLOW = 3;
		/// <summary>IMAGE_REL_BASED_DIR64: a 64-bit address</summary>
		public const uint DIR64 = 10;

		/// <summary>RVA of the address. It's bigger than 32 bits if the relocation is invalid.</summary>
		public readonly ulong Rva;
		/// <summary>Type of the relocation</summary>
		public readonly uint Type;

		BaseRelocation(ulong rva, uint type) {
			Rva = rva;
			Type = type;
		}

		/// <summary>
		/// Reads all relocations of a file. There are none if their address is wrong.
		/// </summary>
		public static IEnumerable<BaseRelocation> Read(IPEImage peImage) {
			var directory = peImage.ImageNTHeaders.OptionalHeader.DataDirectories[5];
			if (directory.VirtualAddress == 0 || directory.Size == 0 || !PEImage.CanRead(peImage, directory.VirtualAddress, directory.Size))
				yield break;
			var reader = peImage.CreateReader(directory.VirtualAddress, directory.Size);
			while (reader.CanRead(8U)) {
				uint pageRva = reader.ReadUInt32();
				uint blockSize = reader.ReadUInt32();
				if (blockSize < 8)
					break;
				uint entries = Math.Min(blockSize - 8, reader.BytesLeft) / 2;
				for (uint i = 0; i < entries; i++) {
					uint entry = reader.ReadUInt16();
					if (entry >> 12 != ABSOLUTE)
						yield return new BaseRelocation((ulong)pageRva + (entry & 0xFFF), entry >> 12);
				}
			}
		}
	}
}
