// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using dnlib.IO;

namespace dnlib.PE {
	/// <summary>
	/// Finds out if an image in memory has the file layout or the memory layout
	/// </summary>
	static class ImageLayoutDetector {
		/// <summary>
		/// Gets the layout of a .NET image in memory: <see cref="ImageLayout.File"/> if its .NET header and metadata
		/// are at their file offsets, else <see cref="ImageLayout.Memory"/>. The memory is read with a pointer and an
		/// access violation can't be caught, so it only reads what's in the image whatever its layout is: usually the file
		/// offsets are (in the file, and before the RVA if it's loaded), but the RVA of an image with the file layout can be
		/// after its end.
		/// </summary>
		/// <param name="addr">Address of the image</param>
		/// <param name="canHaveHoles"><c>true</c> if the image could've been loaded by the OS loader: there can be pages without
		/// memory between the headers and the sections. If nothing can be read safely, the result is
		/// <see cref="ImageLayout.Memory"/>. <c>false</c> if all memory up to the image's size (or the file's size if it has the
		/// file layout) is readable.</param>
		public static ImageLayout GetImageLayout(IntPtr addr, bool canHaveHoles) {
			try {
				using var peImage = PEImage.LoadUnsafe(addr, ImageLayout.File, verify: true);
				var dataDirs = peImage.ImageNTHeaders.OptionalHeader.DataDirectories;
				if (dataDirs.Length <= 14 || dataDirs[14].VirtualAddress == 0)
					return ImageLayout.Memory;
				const uint headerSize = 0x48;
				var cor20Rva = dataDirs[14].VirtualAddress;
				var cor20Offset = peImage.ToFileOffset(cor20Rva);
				if (cor20Offset == 0)
					return ImageLayout.Memory;

				if (canHaveHoles && !peImage.IsInLoadedImage((uint)cor20Offset, headerSize)) {
					// It's only in memory if it's the file layout. Check if it's at the RVA.
					if (!peImage.IsInFile((uint)cor20Rva, headerSize))
						return ImageLayout.Memory;
					return IsDotNetHeader(peImage, (FileOffset)(uint)cor20Rva) ? ImageLayout.Memory : ImageLayout.File;
				}

				var reader = peImage.CreateReader(cor20Offset, headerSize);
				// Its size field isn't checked, Mono ignores it
				reader.Position = 8;
				var metadataRva = (RVA)reader.ReadUInt32();
				var metadataOffset = peImage.ToFileOffset(metadataRva);
				if (metadataOffset == 0)
					return ImageLayout.Memory;
				// The same positions in both layouts. The sections after them can still have different positions (C++/CLI files).
				if ((uint)cor20Offset == (uint)cor20Rva && (uint)metadataOffset == (uint)metadataRva)
					return GetImageLayoutFromNativeData(peImage, canHaveHoles);
				if (canHaveHoles && !peImage.IsInLoadedImage((uint)metadataOffset, 4)) {
					// It's only in memory if it's the file layout. Check which header is valid.
					if ((uint)cor20Offset == (uint)cor20Rva)
						return ImageLayout.Memory;
					bool isFile = IsDotNetHeader(peImage, cor20Offset) ||
							(peImage.IsInFile((uint)cor20Rva, headerSize) && !HasMetadataAddress(peImage, (FileOffset)(uint)cor20Rva));
					return isFile ? ImageLayout.File : ImageLayout.Memory;
				}
				// "BSJB"
				return peImage.CreateReader(metadataOffset, 4).ReadUInt32() == 0x424A5342 ? ImageLayout.File : ImageLayout.Memory;
			}
			catch (Exception ex) when (ex is BadImageFormatException or IOException or ArgumentException) {
				// Not valid at the file offsets
				return ImageLayout.Memory;
			}
		}

		// Checks where the Win32 resources or the relocations are
		static ImageLayout GetImageLayoutFromNativeData(PEImage peImage, bool canHaveHoles) {
			const int resourceDirectory = 2, relocationDirectory = 5;
			var dataDirs = peImage.ImageNTHeaders.OptionalHeader.DataDirectories;
			foreach (int index in new[] { resourceDirectory, relocationDirectory }) {
				var rva = dataDirs[index].VirtualAddress;
				var offset = peImage.ToFileOffset(rva);
				uint size = index == resourceDirectory ? 0x18U : 8;
				if (rva == 0 || offset == 0 || (uint)offset == (uint)rva)
					continue;
				bool IsValid(uint position) => index == resourceDirectory ? IsResourceDirectory(peImage, position, size) : IsRelocationBlock(peImage, position, size);
				// Only read what's in the image whatever its layout is
				if (peImage.IsInFile((uint)offset, size) && (!canHaveHoles || peImage.IsInLoadedImage((uint)offset, size)) && IsValid((uint)offset))
					return ImageLayout.File;
				if (peImage.IsInFile((uint)rva, size) && IsValid((uint)rva))
					return ImageLayout.Memory;
			}
			return ImageLayout.Memory;
		}

		// The root directory: at least one entry, and the first one is a type whose directory is after the root directory
		static bool IsResourceDirectory(PEImage peImage, uint position, uint size) {
			var reader = peImage.CreateReader((FileOffset)position, size);
			reader.Position = 12;
			int count = reader.ReadUInt16() + reader.ReadUInt16();
			reader.Position += 4;
			uint directory = reader.ReadUInt32();
			return count != 0 && (directory & 0x80000000) != 0 && (directory & 0x7FFFFFFF) >= 16 + (uint)count * 8 &&
				(directory & 0x7FFFFFFF) < peImage.ImageNTHeaders.OptionalHeader.SizeOfImage;
		}

		static bool IsRelocationBlock(PEImage peImage, uint position, uint size) {
			var reader = peImage.CreateReader((FileOffset)position, size);
			uint page = reader.ReadUInt32(), blockSize = reader.ReadUInt32();
			uint imageSize = peImage.ImageNTHeaders.OptionalHeader.SizeOfImage;
			return page != 0 && (page & 0xFFF) == 0 && page < imageSize && blockSize > 8 && (blockSize & 3) == 0 && blockSize <= 8 + 0x1000 * 2;
		}

		static bool IsDotNetHeader(PEImage peImage, FileOffset offset) {
			var reader = peImage.CreateReader(offset, 0x48);
			return reader.ReadUInt32() == 0x48 && HasMetadataAddress(peImage, offset);
		}

		static bool HasMetadataAddress(PEImage peImage, FileOffset offset) {
			var reader = peImage.CreateReader(offset, 0x48);
			reader.Position = 8;
			return peImage.ToFileOffset((RVA)reader.ReadUInt32()) != 0;
		}
	}
}
