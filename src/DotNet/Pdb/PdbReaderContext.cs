// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.Pdb {
	readonly struct PdbReaderContext {
		readonly IPEImage peImage;

		public bool HasDebugInfo => CodeViewDebugDirectory is not null;
		public ImageDebugDirectory? CodeViewDebugDirectory { get; }
		public PdbReaderOptions Options { get; }

		public PdbReaderContext(IPEImage peImage, PdbReaderOptions options) {
			this.peImage = peImage;
			Options = options;
			CodeViewDebugDirectory = TryGetDebugDirectoryEntry(peImage, ImageDebugType.CodeView);
		}

		public ImageDebugDirectory? TryGetDebugDirectoryEntry(ImageDebugType imageDebugType) =>
			TryGetDebugDirectoryEntry(peImage, imageDebugType);

		public List<ImageDebugDirectory> GetDebugDirectoryEntries(ImageDebugType imageDebugType) {
			var result = new List<ImageDebugDirectory>();
			var list = peImage.ImageDebugDirectories;
			int count = list.Count;
			for (int i = 0; i < count; i++) {
				var entry = list[i];
				if (entry.Type == imageDebugType)
					result.Add(entry);
			}
			return result;
		}

		static ImageDebugDirectory? TryGetDebugDirectoryEntry(IPEImage peImage, ImageDebugType imageDebugType) {
			var list = peImage.ImageDebugDirectories;
			int count = list.Count;
			for (int i = 0; i < count; i++) {
				var entry = list[i];
				if (entry.Type == imageDebugType)
					return entry;
			}
			return null;
		}

		public bool TryGetCodeViewData(out Guid guid, out uint age) => TryGetCodeViewData(out guid, out age, out _);

		public bool TryGetCodeViewData(out Guid guid, out uint age, [NotNullWhen(true)] out string? pdbFilename) {
			guid = Guid.Empty;
			age = 0;
			pdbFilename = null;
			var reader = GetCodeViewDataReader();
			// magic, guid, age, zero-terminated string
			if (reader.Length < 4 + 16 + 4)
				return false;
			if (reader.ReadUInt32() != 0x53445352)
				return false;
			guid = reader.ReadGuid();
			age = reader.ReadUInt32();
			// Like System.Reflection.Metadata: the string ends at the first zero, the data after it is padding.
			// If there's no zero, the string ends where the data ends.
			pdbFilename = reader.TryReadZeroTerminatedUtf8StringKeepUnpairedSurrogates() ??
				reader.ReadUtf8StringKeepUnpairedSurrogates((int)reader.BytesLeft);
			return true;
		}

		DataReader GetCodeViewDataReader() {
			if (CodeViewDebugDirectory is null)
				return default;
			return CreateReader(CodeViewDebugDirectory);
		}

		// Some compilers only write PointerToRawData. The CLR and System.Reflection.Metadata read the data from there.
		public DataReader CreateReader(ImageDebugDirectory directory) {
			if (directory.AddressOfRawData != 0 || peImage is not PEImage { IsFileImageLayout: true })
				return CreateReader(directory.AddressOfRawData, directory.SizeOfData);
			uint offset = (uint)directory.PointerToRawData, size = directory.SizeOfData;
			if (offset == 0 || size == 0 || (ulong)offset + size > peImage.DataReaderFactory.Length)
				return default;
			return peImage.CreateReader((FileOffset)offset, size);
		}

		public DataReader CreateReader(RVA rva, uint size) {
			if (rva == 0 || size == 0)
				return default;
			// ToFileOffset() returns 0 if the RVA is invalid
			if (peImage.ToFileOffset(rva) == 0)
				return default;
			if (peImage is PEImage pe && pe.TryCreateReaderWithZeros(rva, size, keepFileOffset: false, out var readerWithZeros))
				return readerWithZeros;
			var reader = peImage.CreateReader(rva, size);
			if (reader.Length != size)
				return default;
			return reader;
		}
	}
}
