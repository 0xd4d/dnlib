// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using dnlib.DotNet.Writer;
using dnlib.IO;

namespace dnlib.PE {
	/// <summary>
	/// Webcil is another container of a .NET module: a small header and section headers instead of the PE headers. The payload
	/// is usually the second data segment of a WebAssembly module (Blazor WebAssembly apps), .NET 8 previews wrote it to a
	/// file without a WebAssembly module (<c>.webcil</c>).
	/// <para>
	/// The format is described in runtime: docs/design/features/webcil.md, but these are the real readers:
	/// src/coreclr/utilcode/webcildecoder.cpp (CLR) and src/mono/mono/metadata/webcil-loader.c (Mono).
	/// </para>
	/// </summary>
	static class WebcilFile {
		// "WbIL"
		const uint PayloadMagic = 0x4C496257;
		// "WbIB": a file with several assemblies (.NET 12)
		const uint BundleMagic = 0x42496257;

		/// <summary>
		/// Checks if it's a Webcil payload or a WebAssembly module, which can have a Webcil payload
		/// </summary>
		public static bool IsWebcilOrWebAssembly(DataReader reader) =>
			reader.CanRead(4U) && reader.ReadUInt32() is PayloadMagic or WebAssemblyModule.Magic;

		/// <summary>
		/// Finds the Webcil payload. Throws if there's none, or if there's more than one: it's not known which one is used.
		/// </summary>
		/// <param name="reader">Reader of the whole file</param>
		public static WebcilPayload FindPayload(DataReader reader) {
			if (reader.ReadUInt32() == PayloadMagic)
				return new WebcilPayload(0, reader.Length, ulong.MaxValue, canMonoLoadIt: true);

			WebcilPayload? payload = null;
			bool isBundle = false;
			// The address of the active segments
			DataReader? address = null;
			// true if it's not known if the payload is in the memory that the runtime reads
			bool isUnknownPayload = false;
			if (WebAssemblyModule.TryFindDataSegments(reader, out var segments)) {
				bool isMonoLayout = segments.Count == 2;
				for (uint i = 0; ; i++) {
					try {
						if (!segments.MoveNext())
							break;
					}
					// The other segments of a truncated file are missing. Mono always uses segment 1.
					catch (DataReaderException) when (payload is not null && !isMonoLayout) {
						break;
					}
					isMonoLayout &= segments.IsPassive;
					// The engine writes the active segments to memory, one after the other. If the payload is one of them, only the
					// segments before it that have the same address (in the same memory) don't matter: the payload overwrites them. The
					// other ones can change it, or they are the real payload. The latter is also possible if the payload is in a passive segment.
					if (!segments.IsPassive && segments.Size != 0) {
						isUnknownPayload |= payload is not null || (address is DataReader other && !IsSameData(other, segments.Address));
						address ??= segments.Address;
					}
					// Mono only reads a file with two passive segments, and it only uses the start of segment 1: the payload ends at
					// the end of the file. See mono: metadata/webcil-loader.c / webcil_in_wasm_section_visitor(), do_load_header().
					// CoreCLR's host runs the module's code: any segment can have the payload.
					bool isMonoPayload = isMonoLayout && i == 1;
					uint bytesLeft = reader.Length - segments.Offset;
					uint length = isMonoPayload ? bytesLeft : Math.Min(segments.Size, bytesLeft);
					if (length < 4)
						continue;
					reader.Position = segments.Offset;
					uint magic = reader.ReadUInt32();
					isBundle |= magic == BundleMagic;
					if (magic != PayloadMagic)
						continue;
					if (payload is not null)
						throw new BadImageFormatException("It's a WebAssembly module with more than one Webcil payload: it's not known which one is used. Remove the other ones or load a memory dump of the payload.");
					// The end of the payload is missing if the file is truncated
					bool canHaveMoreData = segments.Size > bytesLeft || (isMonoPayload && (ulong)segments.Offset + segments.Size != segments.SectionEnd);
					payload = new WebcilPayload(segments.Offset, length, canHaveMoreData ? ulong.MaxValue : segments.Size, isMonoPayload);
					isUnknownPayload |= segments.IsPassive && address is not null;
				}
			}
			if (payload is WebcilPayload p && isUnknownPayload)
				payload = new WebcilPayload(p.Offset, p.Length, p.MaxDataEnd, p.CanMonoLoadIt, canOtherSegmentsChangeIt: true);
			return payload ?? throw new BadImageFormatException(isBundle ?
				"It's a Webcil bundle with several assemblies, which isn't supported" :
				"It's a WebAssembly module without a .NET module");
		}

		static bool IsSameData(DataReader a, DataReader b) {
			if (a.Length != b.Length)
				return false;
			while (a.CanRead(1U)) {
				if (a.ReadByte() != b.ReadByte())
					return false;
			}
			return true;
		}

		/// <summary>
		/// Creates PE headers with the values that the Webcil headers have. Values that a Webcil file doesn't have are the
		/// same as in a file created by the C# compiler. The file offsets of the headers are relative to the created headers.
		/// </summary>
		public static void CreatePEHeaders(in WebcilHeader header, ImageSectionHeader[] sections, bool isExe, out ImageDosHeader dosHeader, out ImageNTHeaders ntHeaders) {
			const uint ntHeadersOffset = 0x40;
			const ushort sizeOfOptionalHeader = 0xE0;

			ulong sizeOfImage = 0;
			foreach (var section in sections)
				sizeOfImage = Math.Max(sizeOfImage, (ulong)section.VirtualAddress + section.LoadedVirtualSize);

			var stream = new MemoryStream();
			var writer = new DataWriter(stream);
			writer.WriteUInt16(0x5A4D);
			writer.WriteZeros(0x3A);
			writer.WriteUInt32(ntHeadersOffset);

			writer.WriteUInt32(0x00004550);
			// The CLR also uses I386, see WebcilDecoder::GetPEKindAndMachine()
			writer.WriteUInt16((ushort)Machine.I386);
			writer.WriteUInt16((ushort)sections.Length);
			writer.WriteUInt32(0);              // TimeDateStamp
			writer.WriteUInt32(0);              // PointerToSymbolTable
			writer.WriteUInt32(0);              // NumberOfSymbols
			writer.WriteUInt16(sizeOfOptionalHeader);
			writer.WriteUInt16((ushort)(Characteristics.ExecutableImage | Characteristics.LargeAddressAware | (isExe ? 0 : Characteristics.Dll)));

			writer.WriteUInt16(0x010B);         // Magic (PE32)
			writer.WriteByte(0x30);             // MajorLinkerVersion
			writer.WriteByte(0);                // MinorLinkerVersion
			writer.WriteUInt32(0);              // SizeOfCode
			writer.WriteUInt32(0);              // SizeOfInitializedData
			writer.WriteUInt32(0);              // SizeOfUninitializedData
			writer.WriteUInt32(0);              // AddressOfEntryPoint
			writer.WriteUInt32(0);              // BaseOfCode
			writer.WriteUInt32(0);              // BaseOfData
			writer.WriteUInt32(isExe ? 0x00400000U : 0x10000000);   // ImageBase
			writer.WriteUInt32(1);              // SectionAlignment, the CLR doesn't align a section's size: WebcilDecoder::RvaToSection()
			writer.WriteUInt32(0x200);          // FileAlignment
			writer.WriteUInt16(4);              // MajorOperatingSystemVersion
			writer.WriteUInt16(0);              // MinorOperatingSystemVersion
			writer.WriteUInt16(0);              // MajorImageVersion
			writer.WriteUInt16(0);              // MinorImageVersion
			writer.WriteUInt16(4);              // MajorSubsystemVersion
			writer.WriteUInt16(0);              // MinorSubsystemVersion
			writer.WriteUInt32(0);              // Win32VersionValue
			writer.WriteUInt32((uint)Math.Min(sizeOfImage, uint.MaxValue));
			writer.WriteUInt32(0x200);          // SizeOfHeaders
			writer.WriteUInt32(0);              // CheckSum
			writer.WriteUInt16((ushort)Subsystem.WindowsCui);
			writer.WriteUInt16((ushort)(DllCharacteristics.HighEntropyVA | DllCharacteristics.DynamicBase | DllCharacteristics.NxCompat | DllCharacteristics.NoSeh | DllCharacteristics.TerminalServerAware));
			writer.WriteUInt32(PEHeaders.GetDefaultSizeOfStackReserve(is64Bit: false));
			writer.WriteUInt32(PEHeaders.GetDefaultSizeOfStackCommit(is64Bit: false));
			writer.WriteUInt32(PEHeaders.DefaultSizeOfHeapReserve);
			writer.WriteUInt32(PEHeaders.GetDefaultSizeOfHeapCommit(is64Bit: false));
			writer.WriteUInt32(0);              // LoaderFlags
			writer.WriteUInt32(16);             // NumberOfRvaAndSizes
			for (int i = 0; i < 16; i++) {
				uint rva = 0, size = 0;
				if (i == 5 && header.RelocSection is ushort relocSection and not 0 && relocSection <= sections.Length) {
					// It's a 1-based index, see WebcilDecoder::GetDirectoryEntryData()
					rva = (uint)sections[relocSection - 1].VirtualAddress;
					size = sections[relocSection - 1].SizeOfRawData;
				}
				else if (i == 6) {
					rva = header.DebugDirectoryRva;
					size = header.DebugDirectorySize;
				}
				else if (i == 14) {
					rva = header.CliHeaderRva;
					size = header.CliHeaderSize;
				}
				writer.WriteUInt32(rva);
				writer.WriteUInt32(size);
			}

			var reader = ByteArrayDataReaderFactory.CreateReader(stream.ToArray());
			dosHeader = new ImageDosHeader(ref reader, verify: true);
			reader.Position = ntHeadersOffset;
			ntHeaders = new ImageNTHeaders(ref reader, verify: true);
		}
	}

	/// <summary>
	/// The location of a Webcil payload
	/// </summary>
	readonly struct WebcilPayload {
		/// <summary>
		/// File offset of the payload
		/// </summary>
		public readonly uint Offset;

		/// <summary>
		/// Length of the payload
		/// </summary>
		public readonly uint Length;

		/// <summary>
		/// If a section's data ends after it, the payload isn't complete: the module's code creates it, or only Mono can load it.
		/// It's relative to the start of the payload.
		/// </summary>
		public readonly ulong MaxDataEnd;

		/// <summary>
		/// <c>false</c> if only CoreCLR can load the file
		/// </summary>
		public readonly bool CanMonoLoadIt;

		/// <summary>
		/// <c>true</c> if the engine writes other data segments to memory that can change the payload, or that can be the real one
		/// </summary>
		public readonly bool CanOtherSegmentsChangeIt;

		public WebcilPayload(uint offset, uint length, ulong maxDataEnd, bool canMonoLoadIt, bool canOtherSegmentsChangeIt = false) {
			Offset = offset;
			Length = length;
			MaxDataEnd = maxDataEnd;
			CanMonoLoadIt = canMonoLoadIt;
			CanOtherSegmentsChangeIt = canOtherSegmentsChangeIt;
		}
	}

	/// <summary>
	/// The header of a Webcil payload
	/// </summary>
	readonly struct WebcilHeader {
		public readonly ushort NumberOfSections;
		public readonly ushort RelocSection;
		public readonly uint CliHeaderRva;
		public readonly uint CliHeaderSize;
		public readonly uint DebugDirectoryRva;
		public readonly uint DebugDirectorySize;

		public WebcilHeader(ref DataReader reader) {
			reader.ReadUInt32();    // Magic
			ushort majorVersion = reader.ReadUInt16();
			ushort minorVersion = reader.ReadUInt16();
			// The CLR and Mono don't read other versions. The size of the header isn't known.
			if (majorVersion > 1 || minorVersion != 0)
				throw new BadImageFormatException($"Unknown Webcil version: {majorVersion}.{minorVersion}");
			NumberOfSections = reader.ReadUInt16();
			RelocSection = reader.ReadUInt16();
			CliHeaderRva = reader.ReadUInt32();
			CliHeaderSize = reader.ReadUInt32();
			DebugDirectoryRva = reader.ReadUInt32();
			DebugDirectorySize = reader.ReadUInt32();
			// Function table index, the host updates it when it loads the file
			if (majorVersion >= 1)
				reader.ReadUInt32();
		}
	}
}
