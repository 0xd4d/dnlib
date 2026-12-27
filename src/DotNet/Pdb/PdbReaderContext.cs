// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using dnlib.DotNet.Writer;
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
			CodeViewDebugDirectory = GetCodeViewDebugDirectory();
		}

		// There can be more than one CodeView entry: NGEN and crossgen2 add an entry for the PDB of the native code
		// (eg. System.Linq.ni.pdb), and it's before the entry of the module's PDB. System.Reflection.Metadata uses the
		// first entry that is marked as a portable PDB. If there's none, use the last valid entry like the CLR does.
		ImageDebugDirectory? GetCodeViewDebugDirectory() {
			var entries = GetDebugDirectoryEntries(ImageDebugType.CodeView);
			if (entries.Count <= 1)
				return entries.Count == 0 ? null : entries[0];
			foreach (var entry in entries) {
				if (entry.MinorVersion == PortablePdbConstants.PortableCodeViewVersionMagic)
					return entry;
			}
			for (int i = entries.Count - 1; i >= 0; i--) {
				if (IsCodeViewData(CreateReader(entries[i], IsCodeViewData)))
					return entries[i];
			}
			return entries[entries.Count - 1];
		}

		// "RSDS"
		const uint CodeViewSignature = 0x53445352;
		// signature, guid, age. It's followed by a zero-terminated string.
		const uint MinCodeViewDataSize = 4 + 16 + 4;

		static bool IsCodeViewData(DataReader reader) => reader.Length >= MinCodeViewDataSize && reader.ReadUInt32() == CodeViewSignature;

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
			if (!IsCodeViewData(reader))
				return false;
			_ = reader.ReadUInt32(); // signature
			guid = reader.ReadGuid();
			age = reader.ReadUInt32();
			// Like System.Reflection.Metadata: the string ends at the first zero, the data after it is padding.
			// If there's no zero, the string ends where the data ends.
			pdbFilename = reader.TryReadZeroTerminatedUtf8StringKeepUnpairedSurrogates();
			if (pdbFilename is null) {
				// More than 2 GB isn't a filename
				if (reader.BytesLeft > int.MaxValue)
					return false;
				pdbFilename = reader.ReadUtf8StringKeepUnpairedSurrogates((int)reader.BytesLeft);
			}
			return true;
		}

		DataReader GetCodeViewDataReader() {
			if (CodeViewDebugDirectory is null)
				return default;
			return CreateReader(CodeViewDebugDirectory, IsCodeViewData);
		}

		// The CLR and System.Reflection.Metadata read the data of a file from PointerToRawData. Some compilers don't write
		// AddressOfRawData, and some tools move the sections in the file but don't update PointerToRawData: AddressOfRawData is
		// used if the data at the file offset isn't valid.
		public DataReader CreateReader(ImageDebugDirectory directory, Func<DataReader, bool> isValidData) {
			uint offset = (uint)directory.PointerToRawData, size = directory.SizeOfData;
			DataReader reader = default;
			if (peImage is PEImage { IsFileImageLayout: true } && offset != 0 && size != 0 && (ulong)offset + size <= peImage.DataReaderFactory.Length) {
				reader = peImage.CreateReader((FileOffset)offset, size);
				if (isValidData(reader))
					return reader;
			}
			var rvaReader = CreateReader(directory.AddressOfRawData, size);
			return reader.Length == 0 || isValidData(rvaReader) ? rvaReader : reader;
		}

		public DataReader CreateReader(RVA rva, uint size) {
			if (rva == 0 || size == 0)
				return default;
			// ToFileOffset() returns 0 if the RVA is invalid
			if (peImage.ToFileOffset(rva) == 0 || !PEImage.CanRead(peImage, rva, size))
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
