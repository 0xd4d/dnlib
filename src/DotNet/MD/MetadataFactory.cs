// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.MD {
	/// <summary>
	/// Low level access to a .NET file's metadata
	/// </summary>
	public static class MetadataFactory {
		enum MetadataType {
			Unknown,
			Compressed, // #~ (normal)
			ENC,        // #- (edit and continue)
		}

		internal static MetadataBase Load(string fileName, CLRRuntimeReaderKind? runtime, MetadataReaderOptions options = MetadataReaderOptions.None) {
			PEImage? peImage = null;
			try {
				return Load(peImage = new PEImage(fileName), runtime, options);
			}
			catch {
				peImage?.Dispose();
				throw;
			}
		}

		internal static MetadataBase Load(byte[] data, CLRRuntimeReaderKind? runtime, MetadataReaderOptions options = MetadataReaderOptions.None) {
			PEImage? peImage = null;
			try {
				return Load(peImage = new PEImage(data), runtime, options);
			}
			catch {
				peImage?.Dispose();
				throw;
			}
		}

		internal static MetadataBase Load(IntPtr addr, CLRRuntimeReaderKind? runtime, MetadataReaderOptions options = MetadataReaderOptions.None) {
			// We don't know what layout it is. Don't try the other one if it fails: the RVAs of an image with the file layout can be
			// after its end, the file offsets of a loaded image can be in pages without memory, and an access violation can't be caught.
			return Load(addr, ImageLayoutDetector.GetImageLayout(addr, canHaveHoles: true), runtime, options);
		}

		internal static MetadataBase Load(IntPtr addr, ImageLayout imageLayout, CLRRuntimeReaderKind? runtime, MetadataReaderOptions options = MetadataReaderOptions.None) {
			PEImage? peImage = null;
			try {
				return Load(peImage = PEImage.LoadUnsafe(addr, imageLayout, true), runtime, options);
			}
			catch {
				peImage?.Dispose();
				throw;
			}
		}

		internal static MetadataBase Load(IPEImage peImage, CLRRuntimeReaderKind? runtime, MetadataReaderOptions options = MetadataReaderOptions.None) => Create(peImage, runtime, true, options);

		/// <summary>
		/// Create a <see cref="Metadata"/> instance
		/// </summary>
		/// <param name="peImage">The PE image</param>
		/// <returns>A new <see cref="Metadata"/> instance</returns>
		public static Metadata CreateMetadata(IPEImage peImage) => Create(peImage, null, true);

		/// <summary>
		/// Create a <see cref="Metadata"/> instance
		/// </summary>
		/// <param name="peImage">The PE image</param>
		/// <param name="runtime">Runtime reader kind</param>
		/// <returns>A new <see cref="Metadata"/> instance</returns>
		public static Metadata CreateMetadata(IPEImage peImage, CLRRuntimeReaderKind runtime) => Create(peImage, runtime, true);

		/// <summary>
		/// Create a <see cref="Metadata"/> instance
		/// </summary>
		/// <param name="peImage">The PE image</param>
		/// <param name="verify"><c>true</c> if we should verify that it's a .NET PE file</param>
		/// <returns>A new <see cref="Metadata"/> instance</returns>
		public static Metadata CreateMetadata(IPEImage peImage, bool verify) => Create(peImage, null, verify);

		/// <summary>
		/// Create a <see cref="Metadata"/> instance
		/// </summary>
		/// <param name="peImage">The PE image</param>
		/// <param name="runtime">Runtime reader kind</param>
		/// <param name="verify"><c>true</c> if we should verify that it's a .NET PE file</param>
		/// <returns>A new <see cref="Metadata"/> instance</returns>
		public static Metadata CreateMetadata(IPEImage peImage, CLRRuntimeReaderKind runtime, bool verify) => Create(peImage, runtime, verify);

		/// <summary>
		/// Create a <see cref="MetadataBase"/> instance
		/// </summary>
		/// <param name="peImage">The PE image</param>
		/// <param name="specifiedRuntime">Runtime reader kind or <c>null</c> if the caller didn't specify it, see <see cref="ModuleCreationOptions.Runtime"/></param>
		/// <param name="verify"><c>true</c> if we should verify that it's a .NET PE file</param>
		/// <param name="options">Metadata reader options</param>
		/// <returns>A new <see cref="MetadataBase"/> instance</returns>
		static MetadataBase Create(IPEImage peImage, CLRRuntimeReaderKind? specifiedRuntime, bool verify, MetadataReaderOptions options = MetadataReaderOptions.None) {
			var runtime = specifiedRuntime ?? CLRRuntimeReaderKind.CLR;
			// It must be called before any data is read
			if (peImage is PEImage { IsWebcil: true } webcilPEImage)
				webcilPEImage.InitializeWebcilRuntime(specifiedRuntime);
			if (runtime == CLRRuntimeReaderKind.CLR && peImage is PEImage { HasSectionDataOutsideMemory: true } filePEImage)
				InitializeIgnoreSectionDataOutsideMemory(filePEImage);
			MetadataBase? md = null;
			try {
				var dotNetDir = peImage.ImageNTHeaders.OptionalHeader.DataDirectories[14];
				// Mono doesn't check if the RVA is 0: a section of a Webcil file can start there.
				// See mono: metadata/image.c / mono_image_load_cli_header(), load_metadata_ptrs()
				bool canRvaBeZero = runtime == CLRRuntimeReaderKind.Mono && peImage is PEImage { IsWebcil: true };
				// Mono doesn't check that the Size field is >= 0x48
				if (dotNetDir.VirtualAddress == 0 && !canRvaBeZero)
					throw new BadImageFormatException(".NET data directory RVA is 0");
				// ToFileOffset() returns 0 if the RVA is invalid
				if (peImage.ToFileOffset(dotNetDir.VirtualAddress) == 0)
					throw new BadImageFormatException("Invalid .NET data directory RVA");
				if (IsReadFromFile(peImage, runtime, dotNetDir.VirtualAddress, 0x48) || peImage is not PEImage pe || !pe.TryCreateReaderWithZeros(dotNetDir.VirtualAddress, 0x48, keepFileOffset: true, out var cor20HeaderReader))
					cor20HeaderReader = peImage.CreateReader(dotNetDir.VirtualAddress, 0x48);
				var cor20Header = new ImageCor20Header(ref cor20HeaderReader, verify && runtime == CLRRuntimeReaderKind.CLR);
				if (cor20Header.Metadata.VirtualAddress == 0 && !canRvaBeZero)
					throw new BadImageFormatException(".NET metadata RVA is 0");
				var mdRva = cor20Header.Metadata.VirtualAddress;
				if (peImage.ToFileOffset(mdRva) == 0)
					throw new BadImageFormatException("Invalid .NET metadata RVA");
				// Don't use the size field, Mono ignores it. Create a reader that can read to EOF.
				var mdReaderFactory = IsReadFromFile(peImage, runtime, mdRva, cor20Header.Metadata.Size) ? null : CreateReaderFactoryWithZeros(peImage, cor20Header.Metadata);
				var mdHeaderReader = mdReaderFactory is null ? peImage.CreateReader(mdRva) : CreateReader(mdReaderFactory, (uint)peImage.ToFileOffset(mdRva));
				var mdHeader = new MetadataHeader(ref mdHeaderReader, runtime, verify);
				if (verify) {
					foreach (var sh in mdHeader.StreamHeaders) {
						// Same check as in MetadataHeader, see the comment there
						if ((ulong)sh.Offset + sh.StreamSize > mdHeaderReader.EndOffset)
							throw new BadImageFormatException("Invalid stream header");
					}
				}

				md = GetMetadataType(mdHeader.StreamHeaders, runtime) switch {
					MetadataType.Compressed => new CompressedMetadata(peImage, cor20Header, mdHeader, runtime),
					MetadataType.ENC => new ENCMetadata(peImage, cor20Header, mdHeader, runtime, options),
					_ => throw new BadImageFormatException("No #~ or #- stream found"),
				};
				md.Initialize(mdReaderFactory);

				return md;
			}
			catch (DataReaderException ex) {
				// Truncated or invalid .NET header, metadata header, stream headers or tables header
				md?.Dispose();
				throw new BadImageFormatException($"Invalid .NET metadata: {ex.Message}", ex);
			}
			catch {
				md?.Dispose();
				throw;
			}
		}

		// The CLR rejects a file if a section has data that isn't in the section's memory. Mono uses that data. If the metadata isn't
		// there, it can be at the file offset that is the RVA: that's what an RVA is if it's not in a section.
		static void InitializeIgnoreSectionDataOutsideMemory(PEImage peImage) {
			if (peImage.IgnoreSectionDataOutsideMemory || HasMetadataSignature(peImage))
				return;
			peImage.IgnoreSectionDataOutsideMemory = true;
			if (!HasMetadataSignature(peImage))
				peImage.IgnoreSectionDataOutsideMemory = false;
		}

		static bool HasMetadataSignature(PEImage peImage) {
			var offset = peImage.ToFileOffset(peImage.ImageNTHeaders.OptionalHeader.DataDirectories[14].VirtualAddress);
			// The .NET header has the RVA of the metadata at offset 8
			if (offset == 0 || !TryReadUInt32(peImage, (ulong)offset + 8, out uint rva))
				return false;
			offset = peImage.ToFileOffset((RVA)rva);
			return offset != 0 && TryReadUInt32(peImage, (ulong)offset, out uint signature) && signature == 0x424A5342;
		}

		static bool TryReadUInt32(PEImage peImage, ulong offset, out uint value) {
			value = 0;
			if (offset + 4 > peImage.DataReaderFactory.Length)
				return false;
			value = peImage.CreateReader((FileOffset)offset, 4).ReadUInt32();
			return true;
		}

		static DataReader CreateReader(DataReaderFactory factory, uint offset) => factory.CreateReader(offset, factory.Length - offset);

		// Mono reads the data that is in the file, also after the end of the section's data. There are no zeros like in a file that
		// Windows maps. It doesn't load the file if the data ends after the end of the file.
		// See mono: metadata/image.c / load_cli_header(), load_metadata_ptrs()
		static bool IsReadFromFile(IPEImage peImage, CLRRuntimeReaderKind runtime, RVA rva, uint size) =>
			runtime == CLRRuntimeReaderKind.Mono && (ulong)peImage.ToFileOffset(rva) + size <= peImage.DataReaderFactory.Length;

		// If the end of the metadata isn't in the section's data in the file, it's in the zeros that follow it in memory
		// (Windows maps a file). Returns the file up to the end of the section's data and the zeros, or null if all of the
		// metadata is in the file. The file offsets don't change.
		static ByteArrayDataReaderFactory? CreateReaderFactoryWithZeros(IPEImage peImage, ImageDataDirectory directory) {
			if (peImage is not PEImage pe || !pe.HasZerosAfterSectionData || pe.ToImageSectionHeader(directory.VirtualAddress) is not ImageSectionHeader section)
				return null;
			ulong end = (ulong)(directory.VirtualAddress - section.VirtualAddress) + directory.Size;
			if (end <= section.SizeOfRawData || end > section.VirtualSize)
				return null;
			ulong dataEnd = (ulong)section.PointerToRawData + section.SizeOfRawData;
			// Don't allow huge allocations from tiny files
			const uint maxZeros = 0x10000;
			ulong zeros = end - section.SizeOfRawData;
			if (dataEnd > peImage.DataReaderFactory.Length || zeros > maxZeros || dataEnd + zeros > int.MaxValue)
				return null;
			var data = new byte[dataEnd + zeros];
			peImage.CreateReader((FileOffset)0, (uint)dataEnd).ReadBytes(data, 0, (int)dataEnd);
			return ByteArrayDataReaderFactory.Create(data, peImage.Filename);
		}

		/// <summary>
		/// Create a standalone portable PDB <see cref="MetadataBase"/> instance
		/// </summary>
		/// <param name="mdReaderFactory">Metadata stream</param>
		/// <param name="verify"><c>true</c> if we should verify that it's a .NET PE file</param>
		/// <returns>A new <see cref="MetadataBase"/> instance</returns>
		internal static MetadataBase CreateStandalonePortablePDB(DataReaderFactory mdReaderFactory, bool verify) {
			const CLRRuntimeReaderKind runtime = CLRRuntimeReaderKind.CLR;
			MetadataBase? md = null;
			try {
				var reader = mdReaderFactory.CreateReader();
				var mdHeader = new MetadataHeader(ref reader, runtime, verify);
				if (verify) {
					foreach (var sh in mdHeader.StreamHeaders) {
						if (sh.Offset + sh.StreamSize < sh.Offset || sh.Offset + sh.StreamSize > reader.Length)
							throw new BadImageFormatException("Invalid stream header");
					}
				}

				md = GetMetadataType(mdHeader.StreamHeaders, runtime) switch {
					MetadataType.Compressed => new CompressedMetadata(mdHeader, true, runtime),
					MetadataType.ENC => new ENCMetadata(mdHeader, true, runtime),
					_ => throw new BadImageFormatException("No #~ or #- stream found"),
				};
				md.Initialize(mdReaderFactory);

				return md;
			}
			catch (DataReaderException ex) {
				md?.Dispose();
				throw new BadImageFormatException($"Invalid .NET metadata: {ex.Message}", ex);
			}
			catch {
				md?.Dispose();
				throw;
			}
		}

		static MetadataType GetMetadataType(IList<StreamHeader> streamHeaders, CLRRuntimeReaderKind runtime) {
			MetadataType? mdType = null;
			if (runtime == CLRRuntimeReaderKind.CLR) {
				foreach (var sh in streamHeaders) {
					if (mdType is null) {
						if (sh.Name == "#~")
							mdType = MetadataType.Compressed;
						else if (sh.Name == "#-")
							mdType = MetadataType.ENC;
					}
					if (sh.Name == "#Schema")
						mdType = MetadataType.ENC;
				}
			}
			else if (runtime == CLRRuntimeReaderKind.Mono) {
				foreach (var sh in streamHeaders) {
					if (sh.Name == "#~")
						mdType = MetadataType.Compressed;
					else if (sh.Name == "#-") {
						mdType = MetadataType.ENC;
						break;
					}
				}
			}
			else
				throw new ArgumentOutOfRangeException(nameof(runtime));
			if (mdType is null)
				return MetadataType.Unknown;
			return mdType.Value;
		}
	}
}
