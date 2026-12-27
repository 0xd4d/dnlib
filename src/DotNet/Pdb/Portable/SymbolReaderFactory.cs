// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb.Symbols;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.Pdb.Portable {
	static class SymbolReaderFactory {
		public static SymbolReader? TryCreate(PdbReaderContext pdbContext, DataReaderFactory? pdbStream, bool isEmbeddedPortablePdb) {
			bool disposePdbStream = true;
			try {
				if (pdbStream is null)
					return null;
				if (pdbStream.Length < 4)
					return null;
				if (pdbStream.CreateReader().ReadUInt32() != 0x424A5342)
					return null;

				PortablePdbReader reader;
				if (isEmbeddedPortablePdb) {
					// It's in the module's file, so it's the module's PDB. Like System.Reflection.Metadata, it doesn't need a
					// CodeView entry and its ID isn't checked.
					reader = new PortablePdbReader(pdbStream, PdbFileKind.EmbeddedPortablePDB);
					if (!reader.HasPdbStream)
						return null;
				}
				else {
					var debugDir = pdbContext.CodeViewDebugDirectory;
					if (debugDir is null)
						return null;
					// Don't check that debugDir.MinorVersion == PortablePdbConstants.PortableCodeViewVersionMagic
					// and debugDir.MajorVersion == PortablePdbConstants.FormatVersion since it could be a converted
					// WindowsPDB file: https://github.com/dotnet/runtime/blob/main/docs/design/specs/PE-COFF.md#codeview-debug-directory-entry-type-2
					if (!pdbContext.TryGetCodeViewData(out var pdbGuid, out uint age))
						return null;

					reader = new PortablePdbReader(pdbStream, PdbFileKind.PortablePDB);
					if (!reader.MatchesModule(pdbGuid, debugDir.TimeDateStamp, age))
						return null;
				}
				if (!PdbChecksumValidator.IsValidPortablePdb(pdbContext, pdbStream.CreateReader(), reader.PdbIdOffset))
					return null;
				disposePdbStream = false;
				return reader;
			}
			catch (Exception ex) when (ex is IOException or BadImageFormatException) {
			}
			finally {
				if (disposePdbStream)
					pdbStream?.Dispose();
			}
			return null;
		}

		// "MPDB" = 0x4244504D
		static bool IsEmbeddedPdbData(DataReader reader) => reader.Length >= 8 && reader.ReadUInt32() == 0x4244504D;

		public static SymbolReader? TryCreateEmbeddedPortablePdbReader(PdbReaderContext pdbContext, Metadata metadata) {
			if (metadata is null)
				return null;
			try {
				var embeddedDir = pdbContext.TryGetDebugDirectoryEntry(ImageDebugType.EmbeddedPortablePdb);
				if (embeddedDir is null)
					return null;
				var reader = pdbContext.CreateReader(embeddedDir, IsEmbeddedPdbData);
				if (!IsEmbeddedPdbData(reader))
					return null;
				_ = reader.ReadUInt32(); // signature
				uint uncompressedSize = reader.ReadUInt32();
				// If this fails, see the (hopefully) updated spec:
				//		https://github.com/dotnet/runtime/blob/main/docs/design/specs/PE-COFF.md#embedded-portable-pdb-debug-directory-entry-type-17
				bool newVersion = (uncompressedSize & 0x80000000) != 0;
				Debug2.AssertInput(!newVersion);
				if (newVersion)
					return null;
				// Largest size of a byte[]
				if (uncompressedSize > 0x7FFFFFC7)
					return null;
				// Deflate can't compress data more than 1032:1
				if (uncompressedSize > (ulong)reader.BytesLeft * 1032)
					return null;
				// The size could be wrong, so only allocate all of it once some data has been decompressed
				var decompressedBytes = new byte[Math.Min(uncompressedSize, (ulong)reader.BytesLeft * 4)];
				using var deflateStream = new DeflateStream(reader.AsStream(), CompressionMode.Decompress);
				int pos = 0;
				while ((uint)pos < uncompressedSize) {
					if (pos == decompressedBytes.Length)
						Array.Resize(ref decompressedBytes, (int)uncompressedSize);
					int read = deflateStream.Read(decompressedBytes, pos, decompressedBytes.Length - pos);
					if (read == 0)
						break;
					pos += read;
				}
				if ((uint)pos != uncompressedSize)
					return null;
				// The size is wrong if there's more data, the PDB would be cut off
				if (deflateStream.ReadByte() != -1)
					return null;
				var stream = ByteArrayDataReaderFactory.Create(decompressedBytes, filename: null);
				return TryCreate(pdbContext, stream, isEmbeddedPortablePdb: true);
			}
			catch (Exception ex) when (ex is IOException or InvalidDataException or OutOfMemoryException) {
			}
			return null;
		}
	}
}
