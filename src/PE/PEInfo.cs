// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.IO;

namespace dnlib.PE {
	/// <summary>
	/// Reads all PE sections from a PE stream, for more information see https://docs.microsoft.com/en-us/windows/win32/debug/pe-format
	/// </summary>
	sealed class PEInfo {
		/// <summary>
		/// Returns the DOS header
		/// </summary>
		public ImageDosHeader ImageDosHeader { get; private set; }

		/// <summary>
		/// Returns the NT headers
		/// </summary>
		public ImageNTHeaders ImageNTHeaders { get; private set; }

		/// <summary>
		/// Returns the section headers
		/// </summary>
		public ImageSectionHeader[] ImageSectionHeaders { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="reader">PE file reader pointing to the start of this section</param>
		/// <param name="verify">Verify sections</param>
		/// <param name="isMemoryLayout"><c>true</c> if the image was loaded by the OS</param>
		/// <param name="isLengthKnown"><c>false</c> if it's not known how many bytes of <paramref name="reader"/> can be read</param>
		/// <exception cref="BadImageFormatException">Thrown if verification fails</exception>
		public PEInfo(ref DataReader reader, bool verify, bool isMemoryLayout, bool isLengthKnown = true) {
			reader.Position = 0;
			ImageDosHeader = new(ref reader, verify);

			if (verify && ImageDosHeader.NTHeadersOffset == 0)
				throw new BadImageFormatException("Invalid NT headers offset");
			reader.Position = ImageDosHeader.NTHeadersOffset;
			ImageNTHeaders = new(ref reader, verify);

			reader.CurrentOffset = (uint)ImageNTHeaders.OptionalHeader.StartOffset + ImageNTHeaders.FileHeader.SizeOfOptionalHeader;
			int numSections = ImageNTHeaders.FileHeader.NumberOfSections;
			var sections = new List<ImageSectionHeader>(Math.Min(numSections, 0x20));
			// Mono doesn't verify the section count: if it's too big, stop at the data of the first section that
			// has data. Not at a section without data: the CLR allows any PointerToRawData, eg. an offset in the
			// section headers.
			uint? endOffset = null;
			for (int i = 0; i < numSections; i++) {
				ulong headerEnd = (ulong)reader.CurrentOffset + 0x28;
				bool isAfterEnd = headerEnd > endOffset;
				// The section headers can overlap the data: the CLR only checks that they end at most SizeOfHeaders bytes after the
				// start of the NT headers. If the length isn't known, that memory may not be mapped (SizeOfHeaders can be wrong).
				// Windows doesn't load such a file, so an image in memory doesn't need it.
				if (isAfterEnd && (!isLengthKnown || headerEnd > Math.Min((ulong)ImageDosHeader.NTHeadersOffset + ImageNTHeaders.OptionalHeader.SizeOfHeaders, reader.EndOffset)))
					break;
				var section = new ImageSectionHeader(ref reader, verify);
				// It's data and not a header if the section count is too big
				if (isAfterEnd && !IsValidNextSection(sections[sections.Count - 1], section, isMemoryLayout ? uint.MaxValue : reader.EndOffset))
					break;
				sections.Add(section);
				if (endOffset is null && section.SizeOfRawData != 0 && section.PointerToRawData >= reader.CurrentOffset)
					// 64-bit Windows changes the PE32 headers of an IL-only image to PE32+ headers in memory. They're 0x10
					// bytes bigger and the section headers can then end after PointerToRawData (see the comment in
					// coreclr: utilcode/pedecoder.cpp / PEDecoder::CheckNTHeaders()).
					endOffset = isMemoryLayout ? Math.Min(section.PointerToRawData, uint.MaxValue - 0x10) + 0x10 : section.PointerToRawData;
			}
			ImageSectionHeaders = [.. sections];

			endOfData = ImageNTHeaders.OptionalHeader.SizeOfHeaders;
			foreach (var section in ImageSectionHeaders) {
				if (section.SizeOfRawData != 0)
					endOfData = Math.Max(endOfData, (ulong)section.PointerToRawData + section.SizeOfRawData);
			}
		}

		/// <summary>
		/// Constructor. Reads the headers of a Webcil payload.
		/// </summary>
		/// <param name="reader">Reader of the whole file</param>
		/// <param name="payload">The payload</param>
		public PEInfo(DataReader reader, WebcilPayload payload) {
			IsWebcil = true;
			WebcilPayloadOffset = payload.Offset;
			webcilPayload = payload;
			InitializeWebcilPayloadLength();
			IsWebcilMemory64 = WebAssemblyModule.HasMemory64(reader);

			var headerReader = reader.Slice(payload.Offset, payload.Length);
			webcilHeader = new(ref headerReader);
			// The CLR only allows 16 sections, Mono doesn't check it
			var sections = new List<ImageSectionHeader>(Math.Min((int)webcilHeader.NumberOfSections, 0x20));
			for (int i = 0; i < webcilHeader.NumberOfSections; i++)
				sections.Add(new(ref headerReader, payload.Offset, payload.Length));
			ImageSectionHeaders = [.. sections];
			webcilClrSections = new(CreateRanges(a => (uint)a.VirtualAddress, a => Math.Min(a.VirtualSize, a.WebcilSizeOfRawData)));
			webcilMonoSections = new(CreateRanges(a => (uint)a.VirtualAddress, a => a.IsIgnoredByMono ? 0 : a.WebcilSizeOfRawData));
			canMonoLoadWebcil = payload.CanMonoLoadIt;
			foreach (var section in ImageSectionHeaders) {
				isWebcilIncomplete |= section.WebcilDataEnd > payload.MaxDataEnd;
				// The address of the data wraps around (32 bits) and is before the payload
				if (section.WebcilDataEnd > int.MaxValue && !section.IsIgnoredByMono)
					throw new BadImageFormatException("Invalid Webcil file: invalid address of a section's data");
			}
			CreateWebcilPEHeaders(reader);
		}

		[MemberNotNull(nameof(ImageDosHeader), nameof(ImageNTHeaders))]
		void CreateWebcilPEHeaders(DataReader reader) {
			WebcilFile.CreatePEHeaders(webcilHeader, ImageSectionHeaders, HasManagedEntryPoint(reader, (RVA)webcilHeader.CliHeaderRva), out var dosHeader, out var ntHeaders);
			ImageDosHeader = dosHeader;
			ImageNTHeaders = ntHeaders;
		}

		// A Webcil file has no flag that says that it's an EXE
		bool HasManagedEntryPoint(DataReader reader, RVA cliHeaderRva) {
			if (!TryToFileOffset(cliHeaderRva, out var offset) || (ulong)offset + 0x18 > reader.Length)
				return false;
			reader.Position = (uint)offset + 0x10;
			var flags = (ComImageFlags)reader.ReadUInt32();
			return (flags & ComImageFlags.NativeEntryPoint) == 0 && reader.ReadUInt32() != 0;
		}

		/// <summary>
		/// <c>true</c> if it's a Webcil file. The PE headers were created by dnlib.
		/// </summary>
		public bool IsWebcil { get; }

		/// <summary>
		/// <c>true</c> if it's a Webcil file in a WebAssembly module with a 64-bit memory (memory64): a pointer has 8 bytes
		/// </summary>
		public bool IsWebcilMemory64 { get; }

		/// <summary>
		/// File offset of the Webcil payload
		/// </summary>
		public uint WebcilPayloadOffset { get; }

		/// <summary>
		/// Length of the Webcil payload
		/// </summary>
		public uint WebcilPayloadLength { get; private set; }

		// Only Mono uses the bytes after the segment
		void InitializeWebcilPayloadLength() =>
			WebcilPayloadLength = useMonoSections ? webcilPayload.Length : (uint)Math.Min(webcilPayload.Length, webcilPayload.MaxDataEnd);

		// The same checks as in the CLR: the section is after the previous one, in SizeOfImage, and its data is in its memory and in
		// the file. See coreclr: utilcode/pedecoder.cpp / PEDecoder::CheckSection()
		bool IsValidNextSection(ImageSectionHeader previous, ImageSectionHeader section, uint fileLength) {
			ulong end = GetSectionEnd(section);
			if ((uint)section.VirtualAddress < GetSectionEnd(previous) || end > ImageNTHeaders.OptionalHeader.SizeOfImage)
				return false;
			if (section.SizeOfRawData == 0)
				return true;
			return section.SizeOfRawData <= end - (uint)section.VirtualAddress &&
				section.PointerToRawData >= (ulong)previous.PointerToRawData + previous.SizeOfRawData &&
				(ulong)section.PointerToRawData + section.SizeOfRawData <= fileLength;
		}

		// The end of the headers and of the sections' data in the file. It can be past 4 GB (invalid).
		readonly ulong endOfData;

		/// <summary>
		/// Returns the first <see cref="ImageSectionHeader"/> that has data at file offset
		/// <paramref name="offset"/>
		/// </summary>
		/// <param name="offset">The file offset</param>
		/// <returns></returns>
		public ImageSectionHeader? ToImageSectionHeader(FileOffset offset) {
			var sections = ImageSectionHeaders;
			if (sections.Length > SectionMap.MaxLinearSearchSections) {
				int index = (sectionFileOffsetMap ??= new(CreateRawDataRanges(a => a.PointerToRawData))).GetSectionIndex((uint)offset);
				return index < 0 ? null : sections[index];
			}
			foreach (var section in sections) {
				// 64-bit math: a bogus PointerToRawData + SizeOfRawData can be past 4 GB
				if ((uint)offset >= section.PointerToRawData && (uint)offset < (ulong)section.PointerToRawData + section.SizeOfRawData)
					return section;
			}
			return null;
		}

		/// <summary>
		/// Returns the <see cref="ImageSectionHeader"/> that has data at RVA
		/// <paramref name="rva"/>
		/// </summary>
		/// <param name="rva">The RVA</param>
		/// <returns></returns>
		public ImageSectionHeader? ToImageSectionHeader(RVA rva) {
			if (IsWebcil)
				return ToWebcilSectionHeader(rva);
			var section = FindSectionInMemory(rva);
			if (section is not null && rva - section.VirtualAddress < section.SizeOfRawData)
				return section;
			// Mono only uses SizeOfRawData, it ignores VirtualSize, SectionAlignment and SizeOfImage. (If the RVA is also in the
			// data of an earlier section, Mono uses that one, but the section above is what Windows uses.) The CLR rejects a file if
			// a section's raw data isn't in its aligned VirtualSize, so nothing is found here if the CLR can load the file.
			// See mono: metadata/image.c / mono_cli_rva_image_map()
			return (IgnoreSectionDataOutsideMemory ? null : FindSectionWithRawData(rva)) ?? section;
		}

		// The file isn't mapped: there are no zeros after the data of a section
		ImageSectionHeader? ToWebcilSectionHeader(RVA rva) {
			int index = useMonoSections ? -1 : webcilClrSections!.GetSectionIndex((uint)rva);
			// Mono ignores the virtual size
			if (index < 0 && (useMonoSections || canMonoLoadWebcil))
				index = webcilMonoSections!.GetSectionIndex((uint)rva);
			return index < 0 ? null : ImageSectionHeaders[index];
		}

		readonly WebcilPayload webcilPayload;
		readonly WebcilHeader webcilHeader;
		// The first section with the RVA is used if they overlap.
		// See coreclr: utilcode/webcildecoder.cpp / WebcilDecoder::RvaToSection()
		readonly SectionMap? webcilClrSections;
		// See mono: metadata/image.c / mono_cli_rva_image_map()
		readonly SectionMap? webcilMonoSections;
		// false if only CoreCLR can load the file
		readonly bool canMonoLoadWebcil;
		// true if a section has data after the end of the payload
		readonly bool isWebcilIncomplete;
		bool useMonoSections;

		/// <summary>
		/// Sets the runtime whose rule is used to find the section of an RVA in a Webcil file. By default, it's the CLR's rule.
		/// It's better to throw than to read other data than the runtime.
		/// </summary>
		/// <param name="runtime">The runtime or <c>null</c> if it's not known. It throws if both can load the file but use different data.</param>
		/// <param name="reader">Reader of the whole file</param>
		/// <exception cref="BadImageFormatException">It's not known which data is used</exception>
		internal void InitializeWebcilRuntime(CLRRuntimeReaderKind? runtime, DataReader reader) {
			const string runtimeProperty = nameof(ModuleCreationOptions) + "." + nameof(ModuleCreationOptions.Runtime);
			const string monoRuntime = nameof(CLRRuntimeReaderKind) + "." + nameof(CLRRuntimeReaderKind.Mono);
			// Mono reads the bytes after the segment, but CoreCLR's host runs the module's code
			if (isWebcilIncomplete && !(canMonoLoadWebcil && runtime == CLRRuntimeReaderKind.Mono))
				throw new BadImageFormatException("The Webcil payload isn't complete: it's split, or the WebAssembly module's code creates it. Fix the file or load a memory dump of the payload" +
					(canMonoLoadWebcil ? $", or set {runtimeProperty} to {monoRuntime} if the app uses Mono." : "."));
			if (webcilPayload.CanOtherSegmentsChangeIt)
				throw new BadImageFormatException("Other data segments of the WebAssembly module can change or replace the Webcil payload. Load a memory dump of the payload.");
			if (runtime is null && canMonoLoadWebcil) {
				// The result of a rule only changes at these addresses
				foreach (var section in ImageSectionHeaders) {
					if (UseSameWebcilData((uint)section.VirtualAddress) && UseSameWebcilData((ulong)section.VirtualAddress + section.VirtualSize) && UseSameWebcilData((ulong)section.VirtualAddress + section.WebcilSizeOfRawData))
						continue;
					throw new BadImageFormatException($"The sections of the Webcil file overlap, and CoreCLR and Mono don't use the same data. Set {runtimeProperty} to {nameof(CLRRuntimeReaderKind)}.{nameof(CLRRuntimeReaderKind.CLR)} or {monoRuntime}: the runtime that the app uses.");
				}
			}
			useMonoSections = runtime == CLRRuntimeReaderKind.Mono;
			InitializeWebcilPayloadLength();
			CreateWebcilPEHeaders(reader);
		}

		bool UseSameWebcilData(ulong rva) {
			if (rva > uint.MaxValue)
				return true;
			int clrIndex = webcilClrSections!.GetSectionIndex((uint)rva), monoIndex = webcilMonoSections!.GetSectionIndex((uint)rva);
			if (clrIndex < 0 || monoIndex < 0 || clrIndex == monoIndex)
				return true;
			ImageSectionHeader clrSection = ImageSectionHeaders[clrIndex], monoSection = ImageSectionHeaders[monoIndex];
			return (long)clrSection.PointerToRawData - (uint)clrSection.VirtualAddress == (long)monoSection.PointerToRawData - (uint)monoSection.VirtualAddress;
		}

		/// <summary>
		/// <c>true</c> if an RVA is only in a section if it's in the section's memory. If it's in no section, it's the file offset.
		/// </summary>
		internal bool IgnoreSectionDataOutsideMemory { get; set; }

		/// <summary>
		/// <c>true</c> if a section has data in the file that isn't in its memory (the CLR rejects the file)
		/// </summary>
		internal bool HasSectionDataOutsideMemory {
			get {
				foreach (var section in ImageSectionHeaders) {
					if ((ulong)section.VirtualAddress + section.SizeOfRawData > GetSectionEnd(section))
						return true;
				}
				return false;
			}
		}

		// Finds the first section whose aligned virtual size contains the RVA
		ImageSectionHeader? FindSectionInMemory(RVA rva) {
			var sections = ImageSectionHeaders;
			if (sections.Length > SectionMap.MaxLinearSearchSections) {
				int index = (sectionRvaMap ??= CreateSectionMap()).GetSectionIndex((uint)rva);
				return index < 0 ? null : sections[index];
			}
			foreach (var section in sections) {
				if (rva >= section.VirtualAddress && (uint)rva < GetSectionEnd(section))
					return section;
			}
			return null;
		}

		// Finds the first section that has data in the file at the RVA
		ImageSectionHeader? FindSectionWithRawData(RVA rva) {
			var sections = ImageSectionHeaders;
			if (sections.Length > SectionMap.MaxLinearSearchSections) {
				int index = (sectionRawDataMap ??= new(CreateRawDataRanges(a => (uint)a.VirtualAddress))).GetSectionIndex((uint)rva);
				return index < 0 ? null : sections[index];
			}
			foreach (var section in sections) {
				if (rva >= section.VirtualAddress && rva - section.VirtualAddress < section.SizeOfRawData)
					return section;
			}
			return null;
		}

		// Only created if they're needed. They don't change, so it's not a problem if two threads create them.
		volatile SectionMap? sectionRvaMap;
		volatile SectionMap? sectionRawDataMap;
		volatile SectionMap? sectionFileOffsetMap;
		volatile SectionRangeFinder? rawDataFinder;

		SectionRange[] CreateRawDataRanges(Func<ImageSectionHeader, uint> getStart) => CreateRanges(getStart, a => a.SizeOfRawData);

		SectionRange[] CreateRanges(Func<ImageSectionHeader, uint> getStart, Func<ImageSectionHeader, uint> getSize) {
			var ranges = new SectionRange[ImageSectionHeaders.Length];
			for (int i = 0; i < ranges.Length; i++) {
				ulong start = getStart(ImageSectionHeaders[i]);
				ranges[i] = new(start, start + getSize(ImageSectionHeaders[i]));
			}
			return ranges;
		}

		/// <summary>
		/// Gets the indexes of the sections whose raw data has at least one byte in a range of RVAs, in the order of the section headers
		/// </summary>
		/// <param name="start">Start RVA</param>
		/// <param name="end">End RVA (exclusive)</param>
		/// <param name="maxBytes">Max total number of bytes that the sections have in the range</param>
		/// <returns>The indexes or <c>null</c> if the sections have more than <paramref name="maxBytes"/> bytes in the range</returns>
		internal List<int>? GetSectionsWithRawData(ulong start, ulong end, ulong maxBytes) =>
			(rawDataFinder ??= new(CreateRawDataRanges(a => (uint)a.VirtualAddress))).Find(start, end, maxBytes);

		SectionMap CreateSectionMap() {
			var ranges = new SectionRange[ImageSectionHeaders.Length];
			for (int i = 0; i < ranges.Length; i++) {
				var section = ImageSectionHeaders[i];
				ranges[i] = new((uint)section.VirtualAddress, GetSectionEnd(section));
			}
			return new(ranges);
		}

		// 64-bit math: a section can end past 4 GB (eg. a bogus VirtualSize)
		ulong GetSectionEnd(ImageSectionHeader section) {
			uint alignment = ImageNTHeaders.OptionalHeader.SectionAlignment;
			ulong size = AlignUpWrap(section.LoadedVirtualSize, alignment);
			if (size < section.LoadedVirtualSize)
				size = AlignUp(section.LoadedVirtualSize, alignment);
			return (ulong)section.VirtualAddress + size;
		}

		/// <summary>
		/// Converts a <see cref="FileOffset"/> to an <see cref="RVA"/>, returns 0 if out of range
		/// </summary>
		/// <param name="offset">The file offset to convert</param>
		/// <returns>The RVA</returns>
		public RVA ToRVA(FileOffset offset) {
			// In pe headers
			if (ImageSectionHeaders.Length == 0 && !IsWebcil)
				return (RVA)offset;

			// In a section
			var section = ToImageSectionHeader(offset);
			if (section is not null) {
				// A bogus VirtualAddress can put the data past 4 GB: no RVA, it isn't wrapped to a small RVA (other data)
				ulong rva = (ulong)section.VirtualAddress + (uint)(offset - section.PointerToRawData);
				if (rva > uint.MaxValue)
					return 0;
				// The CLR doesn't use the data of a Webcil section that is after its virtual size, eg. padding
				if (IsWebcil && ToFileOffset((RVA)rva) != offset)
					return 0;
				return (RVA)rva;
			}

			// The headers of a Webcil file have no RVA
			if (IsWebcil)
				return 0;

			// In pe additional data, like digital signature, won't be loaded into memory
			// The last section header isn't necessarily the one with the last file data (eg. it could be .bss)
			if ((uint)offset >= endOfData)
				return 0;

			// In pe headers
			return (RVA)offset;
		}

		/// <summary>
		/// Converts an <see cref="RVA"/> to a <see cref="FileOffset"/>, returns 0 if out of range
		/// </summary>
		/// <param name="rva">The RVA to convert</param>
		/// <returns>The file offset</returns>
		public FileOffset ToFileOffset(RVA rva) => TryToFileOffset(rva, out var offset) ? offset : 0;

		/// <summary>
		/// Converts an <see cref="RVA"/> to a <see cref="FileOffset"/>. It can be 0 if a section's data is at the start of the file.
		/// </summary>
		/// <param name="rva">The RVA to convert</param>
		/// <param name="offset">Updated with the file offset or 0 if out of range</param>
		/// <returns><c>false</c> if out of range</returns>
		public bool TryToFileOffset(RVA rva, out FileOffset offset) {
			offset = 0;
			var section = ToImageSectionHeader(rva);
			if (section is not null) {
				uint sectionOffset = rva - section.VirtualAddress;
				// Virtual size may be bigger than raw size and there may be no corresponding file offset to rva
				if (sectionOffset < section.SizeOfRawData) {
					// A bogus PointerToRawData can put the data past 4 GB (the CLR rejects such a section): no file
					// offset, it isn't wrapped to a small offset (other data)
					ulong fileOffset = (ulong)section.PointerToRawData + sectionOffset;
					if (fileOffset > uint.MaxValue)
						return false;
					offset = (FileOffset)fileOffset;
					return true;
				}
				return false;
			}

			// Check if rva is larger than memory layout size. The headers of a Webcil file have no RVA.
			if (IsWebcil || (uint)rva >= ImageNTHeaders.OptionalHeader.SizeOfImage)
				return false;

			// If not in any section, rva is in pe headers and don't convert it
			offset = (FileOffset)rva;
			return true;
		}

		static ulong AlignUp(ulong val, uint alignment) => unchecked((val + alignment - 1) & ~(ulong)(alignment - 1));

		// Aligns a value that was read from a file: any value and any alignment (also 0), the result wraps around.
		// The caller checks the result.
		internal static uint AlignUpWrap(uint val, uint alignment) => unchecked((val + alignment - 1) & ~(alignment - 1));

		/// <summary>
		/// Returns size of image rounded up to <see cref="IImageOptionalHeader.SectionAlignment"/>
		/// </summary>
		/// <remarks>It calculates the size itself, and does not return <see cref="IImageOptionalHeader.SizeOfImage"/></remarks>
		/// <returns>Size of image in bytes</returns>
		public uint GetImageSize() {
			var optHdr = ImageNTHeaders.OptionalHeader;
			uint alignment = optHdr.SectionAlignment;
			if (ImageSectionHeaders.Length == 0)
				return alignment == 0 ? optHdr.SizeOfHeaders : (uint)Math.Min(AlignUp(optHdr.SizeOfHeaders, alignment), uint.MaxValue);

			// Section headers must be in ascending order and adjacent
			var section = ImageSectionHeaders[ImageSectionHeaders.Length - 1];
			return (uint)Math.Min(AlignUp((ulong)section.VirtualAddress + section.LoadedVirtualSize, alignment), uint.MaxValue);
		}

		/// <summary>
		/// Returns the end of the headers and of the sections' data in the file. The file can be bigger, eg. a certificate
		/// isn't in a section.
		/// </summary>
		internal uint GetFileSize() => (uint)Math.Min(endOfData, uint.MaxValue);

		/// <summary>
		/// Checks if data is in memory if the image has the file layout: it's in the headers or a section's data
		/// </summary>
		internal bool IsInFile(uint offset, uint size) => (ulong)offset + size <= GetFileSize();

		/// <summary>
		/// Checks if data is in memory if the image has the memory layout: it's in the headers or in a section. There can be
		/// addresses without memory between them.
		/// </summary>
		internal bool IsInLoadedImage(uint rva, uint size) {
			// The smallest page size
			const uint pageSize = 0x1000;
			ulong end = (ulong)rva + size;
			if (end <= AlignUp(ImageNTHeaders.OptionalHeader.SizeOfHeaders, pageSize))
				return true;
			foreach (var section in ImageSectionHeaders) {
				if (rva >= (uint)section.VirtualAddress && end <= AlignUp((ulong)section.VirtualAddress + section.LoadedVirtualSize, pageSize))
					return true;
			}
			return false;
		}
	}
}
