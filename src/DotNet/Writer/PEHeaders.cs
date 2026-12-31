// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// <see cref="PEHeaders"/> options
	/// </summary>
	public sealed class PEHeadersOptions {
		/// <summary>
		/// Default DLL characteristics
		/// </summary>
		public const DllCharacteristics DefaultDllCharacteristics = dnlib.PE.DllCharacteristics.TerminalServerAware | dnlib.PE.DllCharacteristics.NoSeh | dnlib.PE.DllCharacteristics.NxCompat | dnlib.PE.DllCharacteristics.DynamicBase;

		/// <summary>
		/// Default subsystem value
		/// </summary>
		public const Subsystem DEFAULT_SUBSYSTEM = dnlib.PE.Subsystem.WindowsGui;

		/// <summary>
		/// Default major linker version. Roslyn C# defaults to 0x30, and Roslyn VB defaults to 0x50.
		/// </summary>
		public const byte DEFAULT_MAJOR_LINKER_VERSION = 11;

		/// <summary>
		/// Default minor linker version
		/// </summary>
		public const byte DEFAULT_MINOR_LINKER_VERSION = 0;

		/// <summary>
		/// IMAGE_FILE_HEADER.Machine value
		/// </summary>
		public Machine? Machine;

		/// <summary>
		/// IMAGE_FILE_HEADER.TimeDateStamp value. It's ignored if a deterministic file is written
		/// (<see cref="PdbWriterOptions.Deterministic"/>), the timestamp is calculated from a hash of the file.
		/// </summary>
		public uint? TimeDateStamp;

		/// <summary>
		/// IMAGE_FILE_HEADER.PointerToSymbolTable value
		/// </summary>
		public uint? PointerToSymbolTable;

		/// <summary>
		/// IMAGE_FILE_HEADER.NumberOfSymbols value
		/// </summary>
		public uint? NumberOfSymbols;

		/// <summary>
		/// IMAGE_FILE_HEADER.Characteristics value. <see cref="dnlib.PE.Characteristics.Dll"/> bit
		/// is ignored and set/cleared depending on whether it's a EXE or a DLL file.
		/// </summary>
		public Characteristics? Characteristics;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.MajorLinkerVersion value
		/// </summary>
		public byte? MajorLinkerVersion;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.MinorLinkerVersion value
		/// </summary>
		public byte? MinorLinkerVersion;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.ImageBase value
		/// </summary>
		public ulong? ImageBase;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.SectionAlignment value. <see cref="NativeModuleWriter"/> always uses the original value.
		/// </summary>
		public uint? SectionAlignment;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.FileAlignment value. <see cref="NativeModuleWriter"/> always uses the original value.
		/// </summary>
		public uint? FileAlignment;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.MajorOperatingSystemVersion value
		/// </summary>
		public ushort? MajorOperatingSystemVersion;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.MinorOperatingSystemVersion value
		/// </summary>
		public ushort? MinorOperatingSystemVersion;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.MajorImageVersion value
		/// </summary>
		public ushort? MajorImageVersion;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.MinorImageVersion value
		/// </summary>
		public ushort? MinorImageVersion;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.MajorSubsystemVersion value
		/// </summary>
		public ushort? MajorSubsystemVersion;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.MinorSubsystemVersion value
		/// </summary>
		public ushort? MinorSubsystemVersion;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.Win32VersionValue value
		/// </summary>
		public uint? Win32VersionValue;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.Subsystem value. The writer options initialize it from the module, it isn't updated if
		/// <see cref="ModuleWriterOptionsBase.ModuleKind"/> is changed. Set it to <see cref="dnlib.PE.Subsystem.WindowsCui"/>
		/// (console program) or <see cref="dnlib.PE.Subsystem.WindowsGui"/> too.
		/// </summary>
		public Subsystem? Subsystem;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.DllCharacteristics value
		/// </summary>
		public DllCharacteristics? DllCharacteristics;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.SizeOfStackReserve value
		/// </summary>
		public ulong? SizeOfStackReserve;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.SizeOfStackCommit value
		/// </summary>
		public ulong? SizeOfStackCommit;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.SizeOfHeapReserve value
		/// </summary>
		public ulong? SizeOfHeapReserve;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.SizeOfHeapCommit value
		/// </summary>
		public ulong? SizeOfHeapCommit;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.LoaderFlags value
		/// </summary>
		public uint? LoaderFlags;

		/// <summary>
		/// IMAGE_OPTIONAL_HEADER.NumberOfRvaAndSizes value. Any value is written as is, and there are always 16 data directories.
		/// If it's <c>null</c>, <see cref="ModuleWriter"/> writes 16 and <see cref="NativeModuleWriter"/> keeps the original value
		/// (the default).
		/// <br/>
		/// <br/>
		/// The CLR can load a file if it's at most 16, and Mono ignores it. Windows doesn't see the .NET header if it's less than 15:
		/// it can't start a 64-bit program, and .NET (Core) can't load an AnyCPU assembly on Windows.
		/// </summary>
		public uint? NumberOfRvaAndSizes;

		/// <summary>
		/// Creates a new time date stamp using current time
		/// </summary>
		/// <returns>A new time date stamp</returns>
		public static uint CreateNewTimeDateStamp() => (uint)(DateTime.UtcNow - Epoch).TotalSeconds;
		static readonly DateTime Epoch = new(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
	}

	/// <summary>
	/// DOS and PE headers
	/// </summary>
	public sealed class PEHeaders : IChunk {
		readonly PEHeadersOptions options;
		uint length;
		long startOffset;
		long checkSumOffset;

#pragma warning disable IDE0300 // The compiler checks the number of elements
		// Copied from Partition II.25.2.1
		static readonly byte[] dosHeader = new byte[0x80] {
			0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00,
			0x04, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0x00, 0x00,
			0xB8, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
			0x40, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
			0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
			0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
			0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
			0x00, 0x00, 0x00, 0x00, 0x80, 0x00, 0x00, 0x00,
			0x0E, 0x1F, 0xBA, 0x0E, 0x00, 0xB4, 0x09, 0xCD,
			0x21, 0xB8, 0x01, 0x4C, 0xCD, 0x21, 0x54, 0x68,
			0x69, 0x73, 0x20, 0x70, 0x72, 0x6F, 0x67, 0x72,
			0x61, 0x6D, 0x20, 0x63, 0x61, 0x6E, 0x6E, 0x6F,
			0x74, 0x20, 0x62, 0x65, 0x20, 0x72, 0x75, 0x6E,
			0x20, 0x69, 0x6E, 0x20, 0x44, 0x4F, 0x53, 0x20,
			0x6D, 0x6F, 0x64, 0x65, 0x2E, 0x0D, 0x0D, 0x0A,
			0x24, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
		};
#pragma warning restore IDE0300

		/// <summary>
		/// Gets/sets the native entry point
		/// </summary>
		public StartupStub? StartupStub { get; set; }

		/// <summary>
		/// Gets/sets the COR20 header
		/// </summary>
		public ImageCor20Header? ImageCor20Header { get; set; }

		/// <summary>
		/// Gets/sets the IAT
		/// </summary>
		public ImportAddressTable? ImportAddressTable { get; set; }

		/// <summary>
		/// Gets/sets the <see cref="ImportDirectory"/>
		/// </summary>
		public ImportDirectory? ImportDirectory { get; set; }

		/// <summary>
		/// Gets/sets the Win32 resources
		/// </summary>
		public Win32ResourcesChunk? Win32Resources { get; set; }

		/// <summary>
		/// Gets/sets the relocation directory
		/// </summary>
		public RelocDirectory? RelocDirectory { get; set; }

		/// <summary>
		/// <c>true</c> if the file has a <c>.reloc</c> section
		/// </summary>
		internal bool HasRelocSection { get; set; }

		/// <summary>
		/// Gets/sets the debug directory
		/// </summary>
		public DebugDirectory? DebugDirectory { get; set; }

		internal IChunk? ExportDirectory { get; set; }

		internal ThreadLocalStorageDirectory? TlsDirectory { get; set; }

		/// <summary>
		/// Gets the image base
		/// </summary>
		public ulong ImageBase { get; private set; }

		/// <summary>
		/// Gets/sets a value indicating whether this is a EXE or a DLL file
		/// </summary>
		public bool IsExeFile { get; set; }

		/// <inheritdoc/>
		public FileOffset FileOffset { get; private set; }

		/// <inheritdoc/>
		public RVA RVA { get; private set; }

		/// <summary>
		/// Gets the section alignment
		/// </summary>
		public uint SectionAlignment { get; }

		/// <summary>
		/// Gets the file alignment
		/// </summary>
		public uint FileAlignment { get; }

		/// <summary>
		/// Gets/sets the <see cref="PESection"/>s
		/// </summary>
		public IList<PESection> PESections { get; set; } = null!;

		/// <summary>
		/// Default constructor
		/// </summary>
		public PEHeaders()
			: this(new PEHeadersOptions()) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="options">Options</param>
		public PEHeaders(PEHeadersOptions? options)
			: this(options, null) {
		}

		internal PEHeaders(PEHeadersOptions? options, Action<string, object[]>? logError) {
			this.options = options ?? new PEHeadersOptions();
			SectionAlignment = this.options.SectionAlignment ?? DEFAULT_SECTION_ALIGNMENT;
			FileAlignment = this.options.FileAlignment ?? DEFAULT_FILE_ALIGNMENT;
			logError ??= (format, args) => throw new ModuleWriterException(string.Format(CultureInfo.InvariantCulture, format, args));
			if (!IsPowerOfTwo(SectionAlignment) || !IsPowerOfTwo(FileAlignment) || FileAlignment > SectionAlignment) {
				logError("Invalid PE alignment: SectionAlignment = 0x{0:X}, FileAlignment = 0x{1:X}. Both must be powers of two and FileAlignment <= SectionAlignment.",
					[SectionAlignment, FileAlignment]);
				// The logger didn't throw, use the defaults
				SectionAlignment = DEFAULT_SECTION_ALIGNMENT;
				FileAlignment = DEFAULT_FILE_ALIGNMENT;
			}
		}
		const uint DEFAULT_SECTION_ALIGNMENT = 0x2000;
		const uint DEFAULT_FILE_ALIGNMENT = 0x200;

		static bool IsPowerOfTwo(uint v) => v != 0 && (v & (v - 1)) == 0;

		/// <inheritdoc/>
		public void SetOffset(FileOffset offset, RVA rva) {
			FileOffset = offset;
			RVA = rva;

			length = (uint)dosHeader.Length;
			length += 4 + 0x14;
			length += Use32BitOptionalHeader() ? 0xE0U : 0xF0;
			length += (uint)PESections.Count * 0x28;

			if (Use32BitOptionalHeader()) {
				// The image base of a 64-bit file (the writer options have the original file's image base) doesn't
				// fit in a 32-bit header when the file is written as a 32-bit file: it gets the default image base
				ImageBase = options.ImageBase is ulong imageBase && imageBase <= uint.MaxValue ? imageBase : (IsExeFile ? 0x00400000UL : 0x10000000);
			}
			else
				ImageBase = options.ImageBase ?? (IsExeFile ? 0x0000000140000000UL : 0x0000000180000000);
		}

		int SectionsCount {
			get {
				int count = 0;
				foreach (var section in PESections) {
					if (section.GetVirtualSize() != 0)
						count++;
				}
				return count;
			}
		}

		/// <inheritdoc/>
		public uint GetFileLength() => length;

		/// <inheritdoc/>
		public uint GetVirtualSize() => GetFileLength();

		/// <inheritdoc/>
		public uint CalculateAlignment() => 0;

		IEnumerable<SectionSizeInfo> GetSectionSizeInfos() {
			foreach (var section in PESections) {
				uint virtSize = section.GetVirtualSize();
				if (virtSize != 0)
					yield return new SectionSizeInfo(virtSize, section.Characteristics);
			}
		}

		/// <inheritdoc/>
		public void WriteTo(DataWriter writer) {
			startOffset = writer.Position;

			// DOS header
			writer.WriteBytes(dosHeader);

			// PE magic
			writer.WriteInt32(0x00004550);

			// Image file header
			writer.WriteUInt16((ushort)GetMachine());
			writer.WriteUInt16((ushort)SectionsCount);
			Debug2.AssertInput(SectionsCount == PESections.Count, "One or more sections are empty! The PE file could be bigger than it should be. Empty sections should be removed.");
			TimeDateStampOffset = writer.Position;
			// The options first: a listener of the writer's events can still set the value
			writer.WriteUInt32(options.TimeDateStamp ?? TimeDateStamp ?? PEHeadersOptions.CreateNewTimeDateStamp());
			writer.WriteUInt32(options.PointerToSymbolTable ?? 0);
			writer.WriteUInt32(options.NumberOfSymbols ?? 0);
			writer.WriteUInt16((ushort)(Use32BitOptionalHeader() ? 0xE0U : 0xF0));
			writer.WriteUInt16((ushort)GetCharacteristics());

			var sectionSizes = new SectionSizes(FileAlignment, SectionAlignment, length, () => GetSectionSizeInfos());

			bool is64Bit = !Use32BitOptionalHeader();
			GetSizes(options.SizeOfStackReserve, options.SizeOfStackCommit, GetDefaultSizeOfStackReserve(is64Bit), GetDefaultSizeOfStackCommit(is64Bit), StackGuardSize, is64Bit, out ulong stackReserve, out ulong stackCommit);
			GetSizes(options.SizeOfHeapReserve, options.SizeOfHeapCommit, DefaultSizeOfHeapReserve, GetDefaultSizeOfHeapCommit(is64Bit), 0, is64Bit, out ulong heapReserve, out ulong heapCommit);

			// Image optional header
			uint ep = StartupStub is null || !StartupStub.Enable ? 0 : (uint)StartupStub.EntryPointRVA;
			if (Use32BitOptionalHeader()) {
				writer.WriteUInt16((ushort)0x010B);
				writer.WriteByte(options.MajorLinkerVersion ?? PEHeadersOptions.DEFAULT_MAJOR_LINKER_VERSION);
				writer.WriteByte(options.MinorLinkerVersion ?? PEHeadersOptions.DEFAULT_MINOR_LINKER_VERSION);
				writer.WriteUInt32(sectionSizes.SizeOfCode);
				writer.WriteUInt32(sectionSizes.SizeOfInitdData);
				writer.WriteUInt32(sectionSizes.SizeOfUninitdData);
				writer.WriteUInt32(ep);
				writer.WriteUInt32(sectionSizes.BaseOfCode);
				writer.WriteUInt32(sectionSizes.BaseOfData);
				writer.WriteUInt32((uint)ImageBase);
				writer.WriteUInt32(SectionAlignment);
				writer.WriteUInt32(FileAlignment);
				writer.WriteUInt16(options.MajorOperatingSystemVersion ?? 4);
				writer.WriteUInt16(options.MinorOperatingSystemVersion ?? 0);
				writer.WriteUInt16(options.MajorImageVersion ?? 0);
				writer.WriteUInt16(options.MinorImageVersion ?? 0);
				writer.WriteUInt16(options.MajorSubsystemVersion ?? 4);
				writer.WriteUInt16(options.MinorSubsystemVersion ?? 0);
				writer.WriteUInt32(options.Win32VersionValue ?? 0);
				writer.WriteUInt32(sectionSizes.SizeOfImage);
				writer.WriteUInt32(sectionSizes.SizeOfHeaders);
				checkSumOffset = writer.Position;
				writer.WriteInt32(0);   // CheckSum
				writer.WriteUInt16((ushort)(options.Subsystem ?? PEHeadersOptions.DEFAULT_SUBSYSTEM));
				writer.WriteUInt16((ushort)(options.DllCharacteristics ?? PEHeadersOptions.DefaultDllCharacteristics));
				writer.WriteUInt32((uint)stackReserve);
				writer.WriteUInt32((uint)stackCommit);
				writer.WriteUInt32((uint)heapReserve);
				writer.WriteUInt32((uint)heapCommit);
				writer.WriteUInt32(options.LoaderFlags ?? 0x00000000);
				writer.WriteUInt32(options.NumberOfRvaAndSizes ?? 0x00000010);
			}
			else {
				writer.WriteUInt16((ushort)0x020B);
				writer.WriteByte(options.MajorLinkerVersion ?? PEHeadersOptions.DEFAULT_MAJOR_LINKER_VERSION);
				writer.WriteByte(options.MinorLinkerVersion ?? PEHeadersOptions.DEFAULT_MINOR_LINKER_VERSION);
				writer.WriteUInt32(sectionSizes.SizeOfCode);
				writer.WriteUInt32(sectionSizes.SizeOfInitdData);
				writer.WriteUInt32(sectionSizes.SizeOfUninitdData);
				writer.WriteUInt32(ep);
				writer.WriteUInt32(sectionSizes.BaseOfCode);
				writer.WriteUInt64(ImageBase);
				writer.WriteUInt32(SectionAlignment);
				writer.WriteUInt32(FileAlignment);
				writer.WriteUInt16(options.MajorOperatingSystemVersion ?? 4);
				writer.WriteUInt16(options.MinorOperatingSystemVersion ?? 0);
				writer.WriteUInt16(options.MajorImageVersion ?? 0);
				writer.WriteUInt16(options.MinorImageVersion ?? 0);
				writer.WriteUInt16(options.MajorSubsystemVersion ?? 4);
				writer.WriteUInt16(options.MinorSubsystemVersion ?? 0);
				writer.WriteUInt32(options.Win32VersionValue ?? 0);
				writer.WriteUInt32(sectionSizes.SizeOfImage);
				writer.WriteUInt32(sectionSizes.SizeOfHeaders);
				checkSumOffset = writer.Position;
				writer.WriteInt32(0);   // CheckSum
				writer.WriteUInt16((ushort)(options.Subsystem ?? PEHeadersOptions.DEFAULT_SUBSYSTEM));
				writer.WriteUInt16((ushort)(options.DllCharacteristics ?? PEHeadersOptions.DefaultDllCharacteristics));
				writer.WriteUInt64(stackReserve);
				writer.WriteUInt64(stackCommit);
				writer.WriteUInt64(heapReserve);
				writer.WriteUInt64(heapCommit);
				writer.WriteUInt32(options.LoaderFlags ?? 0x00000000);
				writer.WriteUInt32(options.NumberOfRvaAndSizes ?? 0x00000010);
			}

			writer.WriteDataDirectory(ExportDirectory);
			writer.WriteDataDirectory(ImportDirectory);
			writer.WriteDataDirectory(Win32Resources);
			writer.WriteDataDirectory(null);    // Exception table
			writer.WriteDataDirectory(null);    // Certificate table
			writer.WriteDataDirectory(RelocDirectory);
			DebugDirectory.WriteDataDirectory(writer, DebugDirectory);
			writer.WriteDataDirectory(null);    // Architecture-specific data
			writer.WriteDataDirectory(null);    // Global pointer register RVA
			writer.WriteDataDirectory(TlsDirectory);
			writer.WriteDataDirectory(null);    // Load configuration table
			writer.WriteDataDirectory(null);    // Bound import table
			writer.WriteDataDirectory(ImportAddressTable);
			writer.WriteDataDirectory(null);    // Delay import descriptor
			writer.WriteDataDirectory(ImageCor20Header);
			writer.WriteDataDirectory(null);    // Reserved

			// Sections
			uint rva = Utils.AlignUp(sectionSizes.SizeOfHeaders, SectionAlignment);
			int emptySections = 0;
			foreach (var section in PESections) {
				if (section.GetVirtualSize() != 0)
					rva += section.WriteHeaderTo(writer, FileAlignment, SectionAlignment, rva);
				else
					emptySections++;
			}
			// Zero the unused header slots, the stream could already have data here
			if (emptySections != 0)
				writer.WriteZeros(emptySections * 0x28);
		}

		/// <summary>
		/// IMAGE_FILE_HEADER.TimeDateStamp value if <see cref="PEHeadersOptions.TimeDateStamp"/> is null, eg. a new
		/// timestamp that the module writer created and also used elsewhere
		/// </summary>
		internal uint? TimeDateStamp { get; set; }

		/// <summary>
		/// Stream offset of IMAGE_FILE_HEADER.TimeDateStamp. It's valid after the headers have been written.
		/// </summary>
		internal long TimeDateStampOffset { get; private set; }

		/// <summary>
		/// Calculates the PE checksum and writes it to the checksum field
		/// </summary>
		/// <param name="writer">Writer</param>
		/// <param name="length">Length of PE file</param>
		public void WriteCheckSum(DataWriter writer, long length) {
			writer.Position = startOffset;
			uint checkSum = writer.InternalStream.CalculatePECheckSum(length, checkSumOffset);
			writer.Position = checkSumOffset;
			writer.WriteUInt32(checkSum);
		}

		Machine GetMachine() => options.Machine ?? Machine.I386;

		bool Use32BitOptionalHeader() => !GetMachine().Is64Bit();

		internal static uint GetDefaultSizeOfStackReserve(bool is64Bit) => is64Bit ? 0x00400000U : 0x00100000;
		internal static uint GetDefaultSizeOfStackCommit(bool is64Bit) => is64Bit ? 0x00004000U : 0x00001000;
		// The same in 32-bit and 64-bit files
		internal const uint DefaultSizeOfHeapReserve = 0x00100000;
		internal static uint GetDefaultSizeOfHeapCommit(bool is64Bit) => is64Bit ? 0x00002000U : 0x00001000;

		// Free space that the stack needs for its guard pages. 16 KB is enough, 4 KB isn't.
		const uint StackGuardSize = 0x8000;

		static void GetSizes(ulong? reserveOption, ulong? commitOption, uint defaultReserve, uint defaultCommit, uint minFreeSize, bool is64Bit, out ulong reserve, out ulong commit) {
			// A size that doesn't fit in a 32-bit header is replaced by the default size, like the image base
			ulong maxSize = is64Bit ? ulong.MaxValue : uint.MaxValue;
			if (!is64Bit) {
				if (reserveOption > uint.MaxValue)
					reserveOption = null;
				if (commitOption > uint.MaxValue)
					commitOption = null;
			}
			// Windows doesn't start a program that commits more than it reserves. That's possible if only one size is set, eg. a
			// 64-bit file that commits 2 MB and has the default reserve size (4 MB) is written as a 32-bit file (1 MB).
			reserve = reserveOption ?? defaultReserve;
			commit = commitOption ?? Math.Min(defaultCommit, reserve);
			if (reserveOption is null && commit > defaultReserve - minFreeSize)
				reserve = Math.Min(commit, maxSize - defaultReserve) + defaultReserve;
		}

		Characteristics GetCharacteristics() {
			var chr = options.Characteristics ?? GetDefaultCharacteristics();
			if (IsExeFile)
				chr &= ~Characteristics.Dll;
			else
				chr |= Characteristics.Dll;
			// The CLR rejects a file with relocations and this flag
			if (HasRelocSection)
				chr &= ~Characteristics.RelocsStripped;
			// The options have the flags of a 32-bit file but Options.Machine was changed. Without LargeAddressAware, the
			// 64-bit program could only use 2 GB of memory. A 64-bit file without both flags is valid.
			if (!Use32BitOptionalHeader() && (chr & Characteristics.Bit32Machine) != 0)
				chr = (chr & ~Characteristics.Bit32Machine) | Characteristics.LargeAddressAware;
			return chr;
		}

		Characteristics GetDefaultCharacteristics() {
			if (Use32BitOptionalHeader())
				return Characteristics.Bit32Machine | Characteristics.ExecutableImage;
			return Characteristics.ExecutableImage | Characteristics.LargeAddressAware;
		}
	}
}
