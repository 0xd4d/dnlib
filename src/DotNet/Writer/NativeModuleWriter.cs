// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using dnlib.IO;
using dnlib.PE;
using dnlib.W32Resources;
using dnlib.DotNet.MD;
using System.Diagnostics;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// <see cref="NativeModuleWriter"/> options
	/// </summary>
	public sealed class NativeModuleWriterOptions : ModuleWriterOptionsBase {
		/// <summary>
		/// If <c>true</c>, any extra data after the PE data in the original file is also saved
		/// at the end of the new file (nothing is written after it). It's ignored if the original
		/// image has the memory layout. Enable this option if some protector has written data to
		/// the end of the file and uses it at runtime.
		/// </summary>
		public bool KeepExtraPEData { get; set; }

		/// <summary>
		/// If <c>true</c>, keep the original Win32 resources. This takes precedence over
		/// <see cref="ModuleWriterOptionsBase.NoWin32Resources"/> and <see cref="ModuleWriterOptionsBase.Win32Resources"/>.
		/// </summary>
		public bool KeepWin32Resources { get; set; }

		internal bool OptimizeImageSize { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">Module</param>
		/// <param name="optimizeImageSize">true (default) to optimize the image size so it's as small as possible.
		/// Since the file can contain native methods and other native data, we re-use the
		/// original file when writing the new file. If <paramref name="optimizeImageSize"/> is true,
		/// we'll try to re-use the old method body locations in the original file and
		/// also try to fit the new metadata in the old metadata location.</param>
		public NativeModuleWriterOptions(ModuleDefMD module, bool optimizeImageSize = true) : base(module) {
			// C++ .NET mixed mode assemblies sometimes/often call Module.ResolveMethod(),
			// so method metadata tokens must be preserved.
			MetadataOptions.Flags |= MetadataFlags.PreserveAllMethodRids;
			// The types must also keep their order or the methods of a type don't have consecutive rids. The file then needs a MethodPtr
			// table, and Mono can't load every type if there's a MethodPtr table.
			MetadataOptions.Flags |= MetadataFlags.PreserveTypeDefRids;

			// Keep the original value. The base class sets it to 16 but the original headers are reused.
			PEHeadersOptions.NumberOfRvaAndSizes = null;

			if (optimizeImageSize) {
				OptimizeImageSize = true;

				// Prevent the #Blob heap from getting bigger. Encoded TypeDefOrRef tokens are stored there (in
				// typesigs and callingconvsigs) so we must preserve TypeDefOrRef tokens (or the #Blob heap could
				// grow in size and new MD won't fit in old location)
				MetadataOptions.Flags |= MetadataFlags.PreserveTypeRefRids | MetadataFlags.PreserveTypeSpecRids;
			}
		}
	}

	/// <summary>
	/// A module writer that supports saving mixed-mode modules (modules with native code).
	/// The original image will be re-used. See also <see cref="ModuleWriter"/>
	/// </summary>
	/// <remarks>
	/// <para>Exported methods (<see cref="MethodDef.ExportInfo"/>): the native stubs, the vtables and the relocations of the
	/// original image are kept, so only the methods that the original image exports can be exported.</para>
	/// <para>Supported: change the name or the ordinal of an exported method, and don't export it anymore (set
	/// <see cref="MethodDef.ExportInfo"/> to <c>null</c>). A method without an ordinal keeps its old ordinal. If a
	/// method is exported more than once, <see cref="MethodDef.ExportInfo"/> is its last export: a new name or ordinal only changes that
	/// one, but <c>null</c> removes all of them. The exported native functions aren't changed.</para>
	/// <para>Not supported: export a method that the original image doesn't export, and change <see cref="MethodExportInfo.Options"/>.
	/// It's ignored and a warning is logged.</para>
	/// </remarks>
	public sealed class NativeModuleWriter : ModuleWriterBase {

		/// <summary>
		/// Any extra data found at the end of the original file. This is <c>null</c> if there's
		/// no extra data or if <see cref="NativeModuleWriterOptions.KeepExtraPEData"/> is
		/// <c>false</c>.
		/// </summary>
		DataReaderChunk? extraData;

		/// <summary>The original PE sections and their data</summary>
		List<OrigSection> origSections = null!;

		// The file and section alignments that are used to lay out the new file. They're the original image's
		// alignments unless those aren't powers of two.
		uint fileAlignment, sectionAlignment;
		bool writeAlignments;

		readonly struct ReusedChunkInfo {
			public IReuseChunk Chunk { get; }
			public RVA RVA { get; }
			public ReusedChunkInfo(IReuseChunk chunk, RVA rva) {
				Chunk = chunk;
				RVA = rva;
			}
		}

		readonly List<ReusedChunkInfo> reusedChunks;

		/// <summary>Original PE image</summary>
		readonly IPEImage peImage;

		/// <summary>New sections we've added and their data</summary>
		List<PESection> sections = null!;

		/// <summary>New .text section where we put some stuff, eg. .NET metadata</summary>
		PESection textSection = null!;
		PESection sdataSection = null!;

		/// <summary>The new COR20 header</summary>
		ByteArrayChunk imageCor20Header = null!;

		/// <summary>
		/// New .rsrc section where we put the new Win32 resources. This is <c>null</c> if there
		/// are no Win32 resources or if <see cref="NativeModuleWriterOptions.KeepWin32Resources"/>
		/// is <c>true</c>
		/// </summary>
		PESection? rsrcSection;

		/// <summary>
		/// Offset in <see cref="ModuleWriterBase.destStream"/> of the PE checksum field.
		/// </summary>
		long checkSumOffset;
		long timeDateStampOffset;

		/// <summary>
		/// Original PE section
		/// </summary>
		public sealed class OrigSection : IDisposable {
			/// <summary>PE section</summary>
			public ImageSectionHeader PESection;
			/// <summary>PE section data</summary>
			public DataReaderChunk Chunk = null!;
			// The size of the section in memory. It's the original size unless the section would end past 4 GB.
			internal uint VirtualSize;
			internal bool VirtualSizeChanged;
			// The section of a memory layout image whose written SizeOfRawData is the size of its chunk: it has data
			// past its SizeOfRawData and all of it is written, its SizeOfRawData isn't aligned, or the image is cut
			// off inside its data
			internal bool HasDataPastRawData;
			// The file could have too many sections with the new ones, and this section isn't written then: nothing in it is reused
			internal bool CanBeRemoved;

			/// <summary>
			/// Constructor
			/// </summary>
			/// <param name="peSection">PE section</param>
			public OrigSection(ImageSectionHeader peSection) =>
				PESection = peSection;

			/// <inheritdoc/>
			public void Dispose() {
				Chunk = null!;
				PESection = null!;
			}

			/// <inheritdoc/>
			public override string ToString() {
				uint offs = Chunk.CreateReader().StartOffset;
				return $"{PESection.DisplayName} FO:{offs:X8} L:{Chunk.CreateReader().Length:X8}";
			}
		}

		/// <summary>
		/// Gets the module
		/// </summary>
		public ModuleDefMD ModuleDefMD { get; }

		/// <inheritdoc/>
		public override ModuleDef Module => ModuleDefMD;

		/// <inheritdoc/>
		public override ModuleWriterOptionsBase TheOptions => Options;

		/// <summary>
		/// Gets/sets the writer options. This is never <c>null</c>
		/// </summary>
		[AllowNull]
		public NativeModuleWriterOptions Options { get => field ??= new(ModuleDefMD, optimizeImageSize: true); set; }

		/// <summary>
		/// Gets all <see cref="PESection"/>s
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public override List<PESection> Sections => ModuleWriterBase.ThrowIfNotCreated(sections, nameof(Sections));

		/// <summary>
		/// Gets the original PE sections and their data
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public List<OrigSection> OrigSections => ModuleWriterBase.ThrowIfNotCreated(origSections, nameof(OrigSections));

		/// <summary>
		/// Gets the <c>.text</c> section
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public override PESection TextSection => ModuleWriterBase.ThrowIfNotCreated(textSection, nameof(TextSection));

		/// <summary>
		/// Gets the <c>.rsrc</c> section or <c>null</c> if there's none
		/// </summary>
		public override PESection? RsrcSection => rsrcSection;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">The module</param>
		/// <param name="options">Options or <c>null</c></param>
		/// <exception cref="NotSupportedException">The module was read from a Webcil file (<see cref="PEImage.IsWebcil"/>), which has no
		/// PE headers to keep. Use <see cref="ModuleWriter"/>.</exception>
		public NativeModuleWriter(ModuleDefMD module, NativeModuleWriterOptions? options) {
			if (module.Metadata.PEImage is PEImage { IsWebcil: true })
				throw new NotSupportedException("The module was read from a Webcil file. Use Write() and not NativeWrite(): it writes a PE file.");
			ModuleDefMD = module;
			Options = options;
			peImage = module.Metadata.PEImage;
			reusedChunks = [];
		}

		/// <inheritdoc/>
		protected override long WriteImpl() {
			// It's not known if the user changed anything, but it's likely
			if (ModuleDefMD.IsReadyToRun)
				Warning("This is a ReadyToRun file. The runtime still uses the old native code of changed methods and can't find new types by name." +
					(ModuleDefMD.HasStrippedILBodies ? string.Empty : " Use Write() to write a file with only IL code."));
			try {
				return Write();
			}
			finally {
				if (origSections is not null) {
					foreach (var section in origSections)
						section.Dispose();
				}
			}
		}

		long Write() {
			InitializeAlignments();

			Initialize();

			// Native code can use the data of the fields, so re-use all Field RVAs. A new field.InitialValue is written
			// over the old value if it isn't bigger. The user can force a new RVA by setting field.RVA = 0.
			metadata.KeepFieldRVA = true;
			metadata.CanUpdateData = IsReusableLocation;
			metadata.ThreadLocalDataError = "NativeModuleWriter can't add thread-local data to the file, all threads would share the data.";

			WarnAboutChangedNativeData();
			metadata.CreateTables();
			return WriteFile();
		}

		// When the CLR loads a file with vtables, it replaces the tokens in them with addresses. The C++ startup code changes the
		// data of a C++/CLI file. The original data isn't in the memory anymore.
		void WarnAboutChangedNativeData() {
			if (peImage.IsFileImageLayout || ModuleDefMD.VTableFixups is not VTableFixups vtableFixups)
				return;
			foreach (var vtable in vtableFixups) {
				foreach (var method in vtable) {
					if (method is null) {
						Warning("The image was changed when the runtime loaded it: the methods in the vtables aren't known, and native data can have other values. The new file probably can't be loaded. Read the module from its file.");
						return;
					}
				}
			}
		}

		/// <summary>
		/// The original image's alignments are used to lay out the new file. If one of them isn't a power of two,
		/// it's an error and the file gets new alignments.
		/// </summary>
		void InitializeAlignments() {
			var optHdr = peImage.ImageNTHeaders.OptionalHeader;
			fileAlignment = optHdr.FileAlignment;
			sectionAlignment = optHdr.SectionAlignment;
			writeAlignments = false;
			var peOptions = Options.PEHeadersOptions;
			if ((peOptions.SectionAlignment ?? sectionAlignment) != sectionAlignment || (peOptions.FileAlignment ?? fileAlignment) != fileAlignment)
				Warning("PEHeadersOptions.SectionAlignment and FileAlignment are ignored: the new file has the original alignments. Use Write().");
			if (IsPowerOfTwo(sectionAlignment) && IsPowerOfTwo(fileAlignment))
				return;
			Error("Invalid PE alignment: SectionAlignment = 0x{0:X}, FileAlignment = 0x{1:X}. Both must be powers of two.", sectionAlignment, fileAlignment);
			// The original sections keep their RVAs, and their file offsets are new, so any alignments can be used.
			// FileAlignment can't be bigger than SectionAlignment.
			if (!IsPowerOfTwo(sectionAlignment))
				sectionAlignment = IsPowerOfTwo(fileAlignment) ? Math.Max(0x1000, fileAlignment) : 0x1000;
			if (!IsPowerOfTwo(fileAlignment))
				fileAlignment = Math.Min(0x200, sectionAlignment);
			writeAlignments = true;
		}

		void Initialize() {
			CreateSections();
			OnWriterEvent(ModuleWriterEvent.PESectionsCreated);

			CreateChunks();
			OnWriterEvent(ModuleWriterEvent.ChunksCreated);

			AddChunksToSections();
			OnWriterEvent(ModuleWriterEvent.ChunksAddedToSections);
		}

		// The number of sections has 16 bits
		const int MaxSections = ushort.MaxValue;

		/// <summary>
		/// Removes the last original sections if there are too many sections. The new sections are needed, eg. they have the metadata.
		/// </summary>
		void RemoveExtraSections() {
			int count = origSections.Count + sections.Count;
			if (count <= MaxSections)
				return;
			Error("The file has too many sections: {0}. The max is {1}, the last original sections aren't written.", count, MaxSections);
			int newCount = MaxSections - sections.Count;
			if (newCount < 0)
				throw new ModuleWriterException("Too many new sections");
			for (int i = newCount; i < origSections.Count; i++)
				origSections[i].Dispose();
			origSections.RemoveRange(newCount, origSections.Count - newCount);
			origSectionsMap = null;
		}

		void CreateSections() {
			CreatePESections();
			CreateRawSections();
			CreateExtraData();
		}

		void CreateChunks() {
			CreateMetadataChunks(ModuleDefMD);
			methodBodies.CanReuseOldBodyLocation = Options.OptimizeImageSize;
			methodBodies.IsReusableLocation = IsInOneSectionsFileData;

			CreateDebugDirectory();
			// Its entry is added after the PDB's entries
			if (GetExDllCharacteristics() is not null)
				debugDirectory ??= new();

			imageCor20Header = new(new byte[0x48]);
			CreateStrongNameSignature();
		}

		void AddChunksToSections() {
			textSection.Add(imageCor20Header, DEFAULT_COR20HEADER_ALIGNMENT);
			textSection.Add(strongNameSignature, DEFAULT_STRONGNAMESIG_ALIGNMENT);
			textSection.Add(constants, DEFAULT_CONSTANTS_ALIGNMENT);
			textSection.Add(methodBodies, DEFAULT_METHODBODIES_ALIGNMENT);
			textSection.Add(netResources, DEFAULT_NETRESOURCES_ALIGNMENT);
			textSection.Add(metadata, DEFAULT_METADATA_ALIGNMENT);
			textSection.Add(debugDirectory, DebugDirectory.DEFAULT_DEBUGDIRECTORY_ALIGNMENT);
			sdataSection.Add(metadata.WritableConstants, DEFAULT_CONSTANTS_ALIGNMENT);
			rsrcSection?.Add(win32Resources, DEFAULT_WIN32_RESOURCES_ALIGNMENT);
		}

		/// <inheritdoc/>
		protected override Win32Resources? GetWin32Resources() {
			if (Options.KeepWin32Resources)
				return null;
			if (Options.NoWin32Resources)
				return null;
			return Options.Win32Resources ?? ModuleDefMD.Win32Resources;
		}

		void CreatePESections() {
			sections = [textSection = new(".text", 0x60000020), sdataSection = new PESection(".sdata", 0xC0000040)];
			if (GetWin32Resources() is not null)
				sections.Add(rsrcSection = new(".rsrc", 0x40000040));
		}

		/// <summary>
		/// Gets the raw section data of the image. The sections are saved in
		/// <see cref="origSections"/>.
		/// </summary>
		void CreateRawSections() {
			origSections = new(peImage.ImageSectionHeaders.Count);
			var memorySizes = peImage.IsFileImageLayout ? null : GetMemorySectionSizes();

			for (int i = 0; i < peImage.ImageSectionHeaders.Count; i++) {
				var peSection = peImage.ImageSectionHeaders[i];
				var newSection = new OrigSection(peSection);
				origSections.Add(newSection);
				// Sections without file data (SizeOfRawData == 0) get an empty chunk. If PointerToRawData is 0 but
				// SizeOfRawData isn't, the data starts at file offset 0 (Mono loads such files, the CLR doesn't).
				uint sectionSize = PEInfo.AlignUpWrap(peSection.SizeOfRawData, fileAlignment);
				// A bogus SizeOfRawData (eg. 0xFFFFFFFF) can wrap around to 0. The reader reads the data that is in the file.
				if (sectionSize < peSection.SizeOfRawData)
					sectionSize = peSection.SizeOfRawData;
				if (memorySizes is not null && IsNativeMemory)
					sectionSize = Math.Min(sectionSize, memorySizes[i].MaxSize);
				uint paddingSize = 0;
				var data = peImage.CreateReader(peSection.VirtualAddress, sectionSize);
				if (memorySizes is not null) {
					// The reader reads a memory layout image's data wherever it is in the section's memory. What is
					// copied, what can be reused (GetFileDataSize()) and the written SizeOfRawData must be the same
					// size, or the written file doesn't have data that the reader read (eg. the .NET header).
					uint rawDataSize = Math.Min(peSection.SizeOfRawData, data.Length);
					uint maxSize = memorySizes[i].MaxSize;
					uint memorySize = Math.Max(rawDataSize, memorySizes[i].DataSize);
					// The CLR checks that SizeOfRawData is aligned
					uint alignedSize = PEInfo.AlignUpWrap(memorySize, fileAlignment);
					// Also if the image is cut off inside the section's raw data: it's padded
					if ((alignedSize != peSection.SizeOfRawData || data.Length < alignedSize) && alignedSize >= memorySize && alignedSize != 0) {
						var alignedData = peImage.CreateReader(peSection.VirtualAddress, alignedSize);
						// The padding must be zeros: not the next section's data, and the image can be cut off
						if (alignedSize <= Math.Max(maxSize, rawDataSize) && alignedData.Length == alignedSize)
							data = alignedData;
						else {
							data = peImage.CreateReader(peSection.VirtualAddress, memorySize);
							// Not if FileAlignment is invalid (the max is 64 KB): it could be GBs of zeros per section.
							// SizeOfRawData isn't aligned then.
							if (fileAlignment <= 0x10000)
								paddingSize = alignedSize - data.Length;
						}
						newSection.HasDataPastRawData = true;
					}
				}
				else if (data.Length != 0 && data.Length < sectionSize && fileAlignment <= 0x10000) {
					// The file is cut off, eg. it doesn't have the zeros at its end. Windows can load it from disk, but SizeOfRawData
					// must be aligned.
					paddingSize = PEInfo.AlignUpWrap(data.Length, fileAlignment) - data.Length;
				}
				newSection.VirtualSize = peSection.LoadedVirtualSize;
				// Eg. a bogus VirtualSize (or SizeOfRawData if VirtualSize is 0): nothing can be added after the section.
				// The data that the file has is all that the section can have (SizeOfRawData can be bogus too).
				if ((ulong)peSection.VirtualAddress + (((ulong)newSection.VirtualSize + sectionAlignment - 1) & ~(ulong)(sectionAlignment - 1)) > uint.MaxValue) {
					Error("Section {0} (RVA {1:X8}, VirtualSize {2:X8}) ends past 4 GB in memory", peSection.DisplayName, (uint)peSection.VirtualAddress, newSection.VirtualSize);
					newSection.VirtualSize = data.Length + paddingSize;
					newSection.VirtualSizeChanged = true;
				}
				newSection.Chunk = new DataReaderChunk(ref data, newSection.VirtualSize, paddingSize);
			}
		}

		// Sizes of a section of a memory layout image
		struct MemorySectionSize {
			// Size of the section's memory. It ends at the start of the next section.
			public uint MaxSize;
			// Size of the data in the section's memory, up to the last byte that isn't 0. It can be less than the real size
			// if the data ends inside the section's raw data.
			public uint DataSize;
		}

		// The image could be the memory of a module that was loaded by Windows. It only maps the pages that have data of a
		// section: there's a gap that can't be read if the next section starts at a later page (SectionAlignment is usually
		// 0x2000 in C# files). Reading it is an access violation, which terminates the process.
		bool IsNativeMemory => !peImage.IsFileImageLayout && peImage.DataReaderFactory is NativeMemoryDataReaderFactory;
		const uint PAGE_SIZE = 0x1000;

		/// <summary>
		/// Gets the sizes of the data of all sections of a memory layout image. In memory, a section can have data past
		/// its SizeOfRawData: the image was changed after it was loaded (eg. it was unpacked, or its section headers
		/// were changed) and then dumped. The reader reads that data (eg. the .NET header or the metadata can be
		/// there), so it must be written too or the written file doesn't have it. The data ends at the last byte
		/// that isn't 0 (memory past SizeOfRawData is 0 if nothing was written to it, and it's 0 again when the
		/// written file is loaded), at the end of the section's memory and at the start of the next section.
		/// </summary>
		/// <returns>The sizes, in the same order as the section headers</returns>
		MemorySectionSize[] GetMemorySectionSizes() {
			var headers = peImage.ImageSectionHeaders;
			var sizes = new MemorySectionSize[headers.Count];
			var sorted = new int[sizes.Length];
			uint alignment = IsNativeMemory ? Math.Min(sectionAlignment, PAGE_SIZE) : sectionAlignment;
			for (int i = 0; i < sizes.Length; i++) {
				sorted[i] = i;
				// The reader finds the section of an RVA with its aligned virtual size
				uint size = headers[i].LoadedVirtualSize;
				sizes[i].MaxSize = Math.Max(size, PEInfo.AlignUpWrap(size, alignment));
			}
			// There can be 65535 sections and all of them can have the same RVA. They're sorted by RVA and size so no memory is
			// read more than once.
			Array.Sort(sorted, (a, b) => {
				int c = ((uint)headers[a].VirtualAddress).CompareTo((uint)headers[b].VirtualAddress);
				return c != 0 ? c : sizes[a].MaxSize.CompareTo(sizes[b].MaxSize);
			});

			uint nextRva = 0;
			for (int i = sorted.Length - 2; i >= 0; i--) {
				uint rva = (uint)headers[sorted[i]].VirtualAddress;
				uint followingRva = (uint)headers[sorted[i + 1]].VirtualAddress;
				if (followingRva != rva)
					nextRva = followingRva;
				// It's 0 if there's no section with a bigger RVA
				if (nextRva != 0)
					sizes[sorted[i]].MaxSize = Math.Min(sizes[sorted[i]].MaxSize, nextRva - rva);
			}

			byte[]? buffer = null;
			uint checkedSize = 0, dataSize = 0;
			for (int i = 0; i < sorted.Length; i++) {
				int index = sorted[i];
				var peSection = headers[index];
				if (i == 0 || headers[sorted[i - 1]].VirtualAddress != peSection.VirtualAddress)
					checkedSize = dataSize = 0;
				uint maxSize = sizes[index].MaxSize;
				// If all of the memory is raw data, it's written anyway
				if (maxSize > peSection.SizeOfRawData && maxSize > checkedSize) {
					// The sections with the same RVA are sorted by size: the start of the memory has been checked
					buffer ??= new byte[0x10000];
					uint size = GetDataSize(peImage.CreateReader(peSection.VirtualAddress, maxSize), checkedSize, buffer);
					if (size != 0)
						dataSize = size;
					checkedSize = maxSize;
				}
				sizes[index].DataSize = dataSize;
			}
			return sizes;
		}

		// Gets the end of the last byte that isn't 0 at or after `start`, or 0 if there's none
		static uint GetDataSize(DataReader reader, uint start, byte[] buffer) {
			uint end = reader.Length;
			while (end > start) {
				int count = (int)Math.Min(end - start, (uint)buffer.Length);
				reader.Position = end - (uint)count;
				reader.ReadBytes(buffer, 0, count);
				for (int i = count - 1; i >= 0; i--) {
					if (buffer[i] != 0)
						return end - (uint)count + (uint)i + 1;
				}
				end -= (uint)count;
			}
			return 0;
		}

		/// <summary>
		/// Creates the PE header "section"
		/// </summary>
		PaddedChunk CreateHeaderSection() {
			uint afterLastSectHeader = OffsetUtils.Add(GetOffsetAfterLastSectionHeader(), (uint)sections.Count * 0x28);
			uint firstRawOffset = GetFirstRawDataFileOffset();
			// No section has data in the file or it's past the end of the file: there's no data that must keep its offset.
			// SectionAlignment can be 2 GB, so don't add that many zeros to the headers.
			if (firstRawOffset >= peImage.DataReaderFactory.Length)
				firstRawOffset = 0;
			firstRawOffset = Math.Min(firstRawOffset, sectionAlignment);
			uint headerLen = afterLastSectHeader;
			if (firstRawOffset > headerLen)
				headerLen = firstRawOffset;
			headerLen = PEInfo.AlignUpWrap(headerLen, fileAlignment);
			if (headerLen <= sectionAlignment) {
				// The new section headers are written after the original headers. The original headers can be smaller than headerLen,
				// also if SizeOfHeaders isn't (it can be past the end of the file): the rest is zeros. FileAlignment can be
				// 2 GB, so don't allocate them.
				var headers = peImage.CreateReader((FileOffset)0, Math.Min(headerLen, GetOriginalHeadersLength()));
				if (headerLen - headers.Length > int.MaxValue)
					throw new ModuleWriterException("Could not create header");
				return new(new DataReaderChunk(headers), headerLen, headerLen);
			}

			// The headers don't fit in SectionAlignment bytes. That's OK if they don't overlap the first section in memory,
			// eg. crossgen2 images: SectionAlignment is 0x200 but the first section's RVA is 0x10200.
			// All sections are moved in the file by a multiple of 64KB: crossgen2 places sections so that
			// (RVA - file offset) is a multiple of 64KB (so the image can be mapped with 64KB pages) and this keeps it that way.
			uint firstRawDataOffset = GetFirstRawDataFileOffset();
			if (firstRawDataOffset == uint.MaxValue || GetFirstSectionRva() < (ulong)PEInfo.AlignUpWrap(headerLen, sectionAlignment))
				throw new ModuleWriterException("Could not create header");
			uint headersFileLength = firstRawDataOffset;
			if (headerLen > firstRawDataOffset) {
				uint moveAlignment = Math.Max(SECTION_MOVE_ALIGNMENT, fileAlignment);
				headersFileLength = OffsetUtils.Add(firstRawDataOffset, OffsetUtils.AlignUp(headerLen - firstRawDataOffset, moveAlignment));
			}
			// A section's raw data could start before the end of the section headers (invalid or a tiny PE file) but
			// the original headers must include all section headers
			uint origHeadersLength = Math.Max(firstRawDataOffset, GetOffsetAfterLastSectionHeader());
			var origHeaders = peImage.CreateReader((FileOffset)0, origHeadersLength);
			if (origHeaders.Length != origHeadersLength)
				throw new ModuleWriterException("Could not create header");
			return new(new DataReaderChunk(origHeaders), headerLen, headersFileLength);
		}
		const uint SECTION_MOVE_ALIGNMENT = 0x10000;

		static bool IsPowerOfTwo(uint v) => v != 0 && (v & (v - 1)) == 0;

		RVA GetFirstNewSectionRva() {
			uint rva = 0;
			foreach (var section in origSections) {
				var end = OffsetUtils.Add((uint)section.PESection.VirtualAddress, OffsetUtils.AlignUp(Math.Max(section.VirtualSize, section.Chunk.GetFileLength()), sectionAlignment));
				rva = Math.Max(rva, end);
			}
			return (RVA)OffsetUtils.AlignUp(rva, sectionAlignment);
		}

		ulong GetFirstSectionRva() {
			ulong rva = ulong.MaxValue;
			foreach (var section in peImage.ImageSectionHeaders)
				rva = Math.Min(rva, (uint)section.VirtualAddress);
			return rva;
		}

		/// <summary>
		/// A chunk followed by zeros in the file. The virtual size isn't changed.
		/// </summary>
		sealed class PaddedChunk : IChunk {
			readonly IChunk chunk;
			readonly uint virtualSize;
			readonly uint fileLength;

			public FileOffset FileOffset => chunk.FileOffset;
			public RVA RVA => chunk.RVA;

			public PaddedChunk(IChunk chunk, uint virtualSize, uint fileLength) {
				if (fileLength < chunk.GetFileLength())
					throw new ArgumentOutOfRangeException(nameof(fileLength));
				this.chunk = chunk;
				this.virtualSize = virtualSize;
				this.fileLength = fileLength;
			}

			public void SetOffset(FileOffset offset, RVA rva) => chunk.SetOffset(offset, rva);
			public uint GetFileLength() => fileLength;
			public uint GetVirtualSize() => virtualSize;
			public uint CalculateAlignment() => 0;

			public void WriteTo(DataWriter writer) {
				chunk.VerifyWriteTo(writer);
				writer.WriteZeros((int)(fileLength - chunk.GetFileLength()));
			}
		}

		/// <summary>
		/// Gets the length of the original headers. SizeOfHeaders could be smaller than the real headers
		/// (eg. 0) so the headers always include everything up to the end of the last section header.
		/// </summary>
		uint GetOriginalHeadersLength() =>
			Math.Max(peImage.ImageNTHeaders.OptionalHeader.SizeOfHeaders, GetOffsetAfterLastSectionHeader());

		uint GetOffsetAfterLastSectionHeader() {
			var sectionHeaders = peImage.ImageSectionHeaders;
			if (sectionHeaders.Count == 0)
				return (uint)peImage.ImageNTHeaders.OptionalHeader.StartOffset + peImage.ImageNTHeaders.FileHeader.SizeOfOptionalHeader;
			return (uint)sectionHeaders[sectionHeaders.Count - 1].EndOffset;
		}

		uint GetFirstRawDataFileOffset() {
			uint len = uint.MaxValue;
			foreach (var section in peImage.ImageSectionHeaders) {
				if (section.SizeOfRawData != 0)
					len = Math.Min(len, section.PointerToRawData);
			}
			return len;
		}

		/// <summary>
		/// Saves any data that is appended to the original PE file
		/// </summary>
		void CreateExtraData() {
			// The data isn't mapped, so an image with the memory layout doesn't have it
			if (!Options.KeepExtraPEData || !peImage.IsFileImageLayout)
				return;
			var lastOffs = GetLastFileSectionOffset();
			extraData = new(peImage.CreateReader((FileOffset)lastOffs));
			if (extraData.CreateReader().Length == 0)
				extraData = null;
		}

		uint GetLastFileSectionOffset() {
			// Section chunks include the padding up to the file alignment, so the extra data starts after it.
			// A memory layout image has no file offsets so it uses RVAs.
			bool isFileLayout = peImage.IsFileImageLayout;
			ulong end = GetOriginalHeadersLength();
			foreach (var sect in origSections) {
				var section = sect.PESection;
				if (section.SizeOfRawData == 0 && !sect.HasDataPastRawData)
					continue;
				ulong sectEnd = isFileLayout ?
					(ulong)section.PointerToRawData + sect.Chunk.GetFileLength() :
					(ulong)section.VirtualAddress + (sect.HasDataPastRawData ? sect.Chunk.GetFileLength() : section.SizeOfRawData);
				end = Math.Max(end, sectEnd);
			}
			return (uint)Math.Min(end, peImage.CreateReader().Length);
		}

		void ReuseIfPossible(PESection section, IReuseChunk? chunk, RVA origRva, uint origSize, uint requiredAlignment) {
			if (origRva == 0 || origSize == 0)
				return;
			if (chunk is null)
				return;
			if (!chunk.CanReuse(origRva, origSize))
				return;
			if (((uint)origRva & (requiredAlignment - 1)) != 0)
				return;
			if (!IsReusableLocation(origRva, origSize))
				return;

			// 64 bits: the data can end at 4 GB
			ulong origEnd = (ulong)origRva + origSize;
			foreach (var reusedChunk in reusedChunks) {
				if ((ulong)origRva < (ulong)reusedChunk.RVA + reusedChunk.Chunk.GetVirtualSize() && origEnd > (ulong)reusedChunk.RVA)
					return;
			}
			if (methodBodies.OverlapsReusedBody(origRva, origSize))
				return;
			if (OverlapsInPlaceUpdatedRange(origRva, origSize))
				return;

			if (section.Remove(chunk) is null)
				throw new InvalidOperationException();
			reusedChunks.Add(new ReusedChunkInfo(chunk, origRva));
		}

		/// <summary>
		/// Returns the section whose data in the output file contains <paramref name="rva"/>, or null.
		/// RVAs without file data (eg. .bss, or past SizeOfRawData) aren't matched, see <see cref="GetFileDataSize(OrigSection)"/>.
		/// </summary>
		OrigSection? GetOrigSectionWithFileData(RVA rva) {
			// It's called for every method body
			if (origSections.Count > SectionMap.MaxLinearSearchSections) {
				int index = (origSectionsMap ??= CreateOrigSectionsMap()).GetSectionIndex((uint)rva);
				return index < 0 ? null : origSections[index];
			}
			foreach (var sect in origSections) {
				var section = sect.PESection;
				if (section.VirtualAddress <= rva && (uint)rva < (ulong)section.VirtualAddress + GetFileDataSize(sect))
					return sect;
			}
			return null;
		}

		SectionMap? origSectionsMap;

		SectionMap CreateOrigSectionsMap() {
			var ranges = new SectionRange[origSections.Count];
			for (int i = 0; i < ranges.Length; i++) {
				ulong start = (uint)origSections[i].PESection.VirtualAddress;
				ranges[i] = new(start, start + GetFileDataSize(origSections[i]));
			}
			return new(ranges);
		}

		// The sections are public, an event handler can change them
		private protected override void OnWriterEventRaised() => origSectionsMap = null;

		/// <summary>
		/// Gets the number of bytes, starting at the section's RVA, that have data in the output file. Raw data
		/// past the section's aligned virtual size isn't loaded and could overlap the next section's RVAs.
		/// </summary>
		uint GetFileDataSize(OrigSection sect) =>
			Math.Min(sect.Chunk.GetFileLength(), PEInfo.AlignUpWrap(sect.VirtualSize, sectionAlignment));

		/// <summary>
		/// Checks if the whole range is in one section's file data. Only such a range can be reused,
		/// anything else would overwrite other data in the output file.
		/// </summary>
		bool IsInOneSectionsFileData(RVA rva, uint size) => IsInFileData(GetOrigSectionWithFileData(rva), rva, size);

		bool IsInFileData(OrigSection? sect, RVA rva, uint size) =>
			sect is not null && (ulong)rva + size <= (ulong)sect.PESection.VirtualAddress + GetFileDataSize(sect);

		bool IsReusableLocation(RVA rva, uint size) => GetOrigSectionWithFileData(rva) is { CanBeRemoved: false } sect && IsInFileData(sect, rva, size);

		FileOffset GetNewFileOffset(RVA rva) {
			// All reused locations have been checked by IsReusableLocation()
			var sect = GetOrigSectionWithFileData(rva) ?? throw new ModuleWriterException("Invalid reused RVA");
			return sect.Chunk.FileOffset + (rva - sect.PESection.VirtualAddress);
		}

		// IMAGE_DEBUG_TYPE_EX_DLLCHARACTERISTICS: a 32-bit value with more DllCharacteristics flags
		const ImageDebugType EX_DLL_CHARACTERISTICS = (ImageDebugType)20;
		const uint EX_DLL_CHARACTERISTICS_SIZE = 4;

		/// <summary>
		/// Gets the original debug directory entry with flags that Windows uses, eg. if the native code is compatible with CET
		/// shadow stacks (link /CETCOMPAT). The other entries are only used by tools and describe the old file.
		/// </summary>
		ImageDebugDirectory? GetExDllCharacteristics() {
			foreach (var dir in peImage.ImageDebugDirectories) {
				if (dir.Type == EX_DLL_CHARACTERISTICS && dir.SizeOfData == EX_DLL_CHARACTERISTICS_SIZE && dir.AddressOfRawData != 0 &&
					PEImage.CanRead(peImage, dir.AddressOfRawData, EX_DLL_CHARACTERISTICS_SIZE) &&
					peImage.CreateReader(dir.AddressOfRawData, EX_DLL_CHARACTERISTICS_SIZE).Length == EX_DLL_CHARACTERISTICS_SIZE)
					return dir;
			}
			return null;
		}

		const uint DEFAULT_EXPORT_DIRECTORY_ALIGNMENT = 4;
		// The new export directory, or null to use the original one
		NativeExportDirectory? exportDirectory;

		long WriteFile() {
			bool entryPointIsManagedOrNoEntryPoint = GetEntryPoint(out uint entryPointToken);

			OnWriterEvent(ModuleWriterEvent.BeginWritePdb);
			WritePdbFile();
			if (GetExDllCharacteristics() is ImageDebugDirectory exDllCharacteristics)
				debugDirectory!.Add(peImage.CreateReader(exDllCharacteristics.AddressOfRawData, EX_DLL_CHARACTERISTICS_SIZE).ToArray(),
					exDllCharacteristics.Type, exDllCharacteristics.MajorVersion, exDllCharacteristics.MinorVersion, exDllCharacteristics.TimeDateStamp);
			OnWriterEvent(ModuleWriterEvent.EndWritePdb);

			exportDirectory = NativeExportDirectory.Create(ModuleDefMD, metadata.ExportedMethods, (format, args) => Error(format, args), (format, args) => Warning(format, args));
			if (exportDirectory is { IsEmpty: false })
				textSection.Add(exportDirectory, DEFAULT_EXPORT_DIRECTORY_ALIGNMENT);

			metadata.OnBeforeSetOffset();
			OnWriterEvent(ModuleWriterEvent.BeginCalculateRvasAndFileOffsets);

			if (Options.OptimizeImageSize) {
				// The vtable fixups, the vtables (see UpdateVTableFixups()) and the fields with new values are updated in
				// place so nothing can be reused if it overlaps them (invalid images only), else it would be overwritten.
				inPlaceUpdatedRanges = GetInPlaceUpdatedRanges();

				// There can be too many sections, see RemoveExtraSections(). No event handler can add more sections after this. Some of
				// the new sections could be empty and aren't written, so it's not known yet if there are too many.
				for (int i = Math.Max(0, MaxSections - sections.Count); i < origSections.Count; i++)
					origSections[i].CanBeRemoved = true;

				// Method bodies have already been added. Make sure no reused body overwrites another one and that none of them is in
				// a section that isn't written. The chunks below aren't reused if they overlap a reused body.
				methodBodies.RemoveOverlappingReusedBodies((rva, size) => OverlapsInPlaceUpdatedRange(rva, size) || !IsReusableLocation(rva, size));

				// Check if we can reuse the old MD location for the new MD.
				// If we can't reuse it, it could be due to several reasons:
				//	- TypeDefOrRef tokens weren't preserved resulting in a new #Blob heap that's bigger than the old #Blob heap
				//	- New MD was added or existing MD was modified (eg. types were renamed) by the user so it's
				//	  now bigger and doesn't fit in the old location
				//	- The original location wasn't aligned properly
				//	- The new MD is bigger because the other MD writer was slightly better at optimizing the MD.
				//	  This should be considered a bug.
				var mdDataDir = ModuleDefMD.Metadata.ImageCor20Header.Metadata;
				// The heaps are aligned relative to the RVA so the length depends on the RVA's alignment.
				// An unaligned location is never reused and the length must be the same in the final
				// SetOffset() call, so only try the old location if it's aligned.
				if (((uint)mdDataDir.VirtualAddress & (DEFAULT_METADATA_ALIGNMENT - 1)) == 0) {
					metadata.SetOffset(peImage.ToFileOffset(mdDataDir.VirtualAddress), mdDataDir.VirtualAddress);
					ReuseIfPossible(textSection, metadata, mdDataDir.VirtualAddress, mdDataDir.Size, DEFAULT_METADATA_ALIGNMENT);
				}

				var resourceDataDir = peImage.ImageNTHeaders.OptionalHeader.DataDirectories[2];
				if (win32Resources is not null && resourceDataDir.VirtualAddress != 0 && resourceDataDir.Size != 0) {
					if (Win32ResourcesChunk.CheckValidRva(resourceDataDir.VirtualAddress)) {
						win32Resources.SetOffset(peImage.ToFileOffset(resourceDataDir.VirtualAddress), resourceDataDir.VirtualAddress);
						ReuseIfPossible(rsrcSection!, win32Resources, resourceDataDir.VirtualAddress, resourceDataDir.Size, DEFAULT_WIN32_RESOURCES_ALIGNMENT);
					}
				}

				ReuseIfPossible(textSection, imageCor20Header, ModuleDefMD.Metadata.PEImage.ImageNTHeaders.OptionalHeader.DataDirectories[14].VirtualAddress, ModuleDefMD.Metadata.PEImage.ImageNTHeaders.OptionalHeader.DataDirectories[14].Size, DEFAULT_COR20HEADER_ALIGNMENT);
				if ((ModuleDefMD.Metadata.ImageCor20Header.Flags & ComImageFlags.StrongNameSigned) != 0)
					ReuseIfPossible(textSection, strongNameSignature, ModuleDefMD.Metadata.ImageCor20Header.StrongNameSignature.VirtualAddress, ModuleDefMD.Metadata.ImageCor20Header.StrongNameSignature.Size, DEFAULT_STRONGNAMESIG_ALIGNMENT);
				ReuseIfPossible(textSection, netResources, ModuleDefMD.Metadata.ImageCor20Header.Resources.VirtualAddress, ModuleDefMD.Metadata.ImageCor20Header.Resources.Size, DEFAULT_NETRESOURCES_ALIGNMENT);
				if (methodBodies.ReusedAllMethodBodyLocations)
					textSection.Remove(methodBodies);

				var debugDataDir = peImage.ImageNTHeaders.OptionalHeader.DataDirectories[6];
				if (debugDataDir.VirtualAddress != 0 && debugDataDir.Size != 0 && TryGetRealDebugDirectorySize(peImage, out uint realDebugDirSize))
					ReuseIfPossible(textSection, debugDirectory, debugDataDir.VirtualAddress, realDebugDirSize, DebugDirectory.DEFAULT_DEBUGDIRECTORY_ALIGNMENT);
			}

			if (constants.IsEmpty)
				textSection.Remove(constants);
			if (netResources.IsEmpty)
				textSection.Remove(netResources);
			if (textSection.IsEmpty)
				sections.Remove(textSection);
			if (metadata.WritableConstants.IsEmpty)
				sections.Remove(sdataSection);
			if (rsrcSection is not null && rsrcSection.IsEmpty) {
				sections.Remove(rsrcSection);
				rsrcSection = null;
			}

			// The new sections are added after the original sections. The reader (and the CLR) find the section that contains
			// an RVA by aligning its virtual size, not its end, so start the new sections after that: if a section's RVA
			// isn't aligned (invalid but readable), AlignUp(RVA + VirtualSize) could be inside it.
			// Only the first new section needs it, the following chunks are after it.
			// It's also after the sections that aren't written: RVAs of data in them (eg. field RVAs) must not be in a new section.
			var newSectionsRva = GetFirstNewSectionRva();
			RemoveExtraSections();
			var headerSection = CreateHeaderSection();
			var chunks = new List<IChunk> { headerSection };
			uint headerLen = headerSection.GetVirtualSize();
			foreach (var origSection in origSections)
				chunks.Add(origSection.Chunk);
			foreach (var section in sections)
				chunks.Add(section);
			if (extraData is not null)
				chunks.Add(extraData);

			// The original sections keep their RVAs. There can be gaps between them, eg. crossgen2 places
			// sections so that (RVA - file offset) is a multiple of 64KB even if SectionAlignment is smaller.
			var origSectionsByChunk = new Dictionary<IChunk, OrigSection>(origSections.Count);
			foreach (var origSection in origSections)
				origSectionsByChunk[origSection.Chunk] = origSection;
			var firstNewSection = sections.Count > 0 ? sections[0] : null;
			CalculateRvasAndFileOffsets(chunks, 0, 0, fileAlignment, sectionAlignment,
				chunk => origSectionsByChunk.TryGetValue(chunk, out var origSection) ? origSection.PESection.VirtualAddress : chunk == firstNewSection ? newSectionsRva : null,
				OriginalSectionOverlaps);

			// An original section that overlaps the headers or another section in memory or isn't sorted by RVA (invalid
			// images). It keeps its RVA so the RVAs of the data in it stay correct. A new section is moved.
			bool OriginalSectionOverlaps(IChunk chunk, RVA rva, RVA nextFreeRva) {
				if (!origSectionsByChunk.TryGetValue(chunk, out var origSection))
					return false;
				Error("Section {0} (RVA {1:X8}) overlaps the headers or another section in memory, the previous data ends at RVA {2:X8}",
					origSection.PESection.DisplayName, (uint)rva, (uint)nextFreeRva);
				return true;
			}

			if (reusedChunks.Count > 0 || methodBodies.HasReusedMethods) {
				methodBodies.InitializeReusedMethodBodies(GetNewFileOffset);
				foreach (var info in reusedChunks) {
					var offset = GetNewFileOffset(info.RVA);
					info.Chunk.SetOffset(offset, info.RVA);
				}
			}
			metadata.UpdateMethodAndFieldRvas();
			OnWriterEvent(ModuleWriterEvent.EndCalculateRvasAndFileOffsets);

			OnWriterEvent(ModuleWriterEvent.BeginWriteChunks);
			var writer = new DataWriter(destStream);
			if (extraData is not null)
				chunks.RemoveAt(chunks.Count - 1);
			WriteChunks(writer, chunks, 0, fileAlignment);
			// It's not padded: it can be found with an offset from the end of the file
			extraData?.VerifyWriteTo(writer);
			long imageLength = writer.Position - destStreamBaseOffset;
			if (reusedChunks.Count > 0 || methodBodies.HasReusedMethods) {
				var pos = writer.Position;
				foreach (var info in reusedChunks) {
					Debug2.Assert(info.Chunk.RVA == info.RVA);
					if (info.Chunk.RVA != info.RVA)
						throw new InvalidOperationException();
					writer.Position = destStreamBaseOffset + (uint)info.Chunk.FileOffset;
					info.Chunk.VerifyWriteTo(writer);
				}
				methodBodies.WriteReusedMethodBodies(writer, destStreamBaseOffset);
				writer.Position = pos;
			}
			UpdateFieldData(writer);
			UpdateMvidSection(writer);
			var newImageBase = UpdateAddresses(writer);
			var sectionSizes = new SectionSizes(fileAlignment, sectionAlignment, headerLen, GetSectionSizeInfos);
			UpdateHeaderFields(writer, entryPointIsManagedOrNoEntryPoint, entryPointToken, ref sectionSizes, newImageBase);
			OnWriterEvent(ModuleWriterEvent.EndWriteChunks);

			OnWriterEvent(ModuleWriterEvent.BeginStrongNameSign);
			// After the event since listeners can still change the file. Only the PE header's timestamp is
			// updated. The original sections (eg. an export directory) are input data.
			if (IsDeterministic)
				WriteDeterministicTimeDateStamp(writer, imageLength, [timeDateStampOffset]);
			// The NT headers of tiny files can start in the DOS header: e_lfanew is then also one of the updated fields, eg. SizeOfCode
			if (peImage.ImageDosHeader.NTHeadersOffset < 0x40) {
				writer.Position = destStreamBaseOffset + 0x3C;
				writer.WriteUInt32(peImage.ImageDosHeader.NTHeadersOffset);
			}
			if (Options.StrongNameKey is not null && CanHaveStrongNameSignature)
				StrongNameSign((long)strongNameSignature!.FileOffset);
			OnWriterEvent(ModuleWriterEvent.EndStrongNameSign);

			OnWriterEvent(ModuleWriterEvent.BeginWritePEChecksum);
			if (Options.AddCheckSum) {
				destStream.Position = destStreamBaseOffset;
				uint newCheckSum = destStream.CalculatePECheckSum(imageLength, checkSumOffset);
				writer.Position = checkSumOffset;
				writer.WriteUInt32(newCheckSum);
			}
			OnWriterEvent(ModuleWriterEvent.EndWritePEChecksum);

			return imageLength;
		}

		// Writes the new values of the fields over the old values
		void UpdateFieldData(DataWriter writer) {
			if (metadata.UpdatedFieldData.Count == 0)
				return;
			var pos = writer.Position;
			foreach (var kv in metadata.UpdatedFieldData) {
				// The section isn't written if there are too many sections
				if (!IsInOneSectionsFileData(kv.Key, (uint)kv.Value.Length))
					continue;
				writer.Position = ToWriterOffset(kv.Key);
				writer.WriteBytes(kv.Value);
			}
			writer.Position = pos;

			if (ModuleDefMD.VTableFixups is not VTableFixups vtableFixups)
				return;
			var vtables = new List<OrigVTableInfo>();
			foreach (var vtable in vtableFixups)
				vtables.Add(new(vtable.RVA, unchecked((uint)vtable.Methods.Count * (vtable.Is64Bit ? 8U : 4))));
			var ranges = new RvaRanges(vtables);
			foreach (var kv in metadata.UpdatedFieldData) {
				if (ranges.Overlaps(kv.Key, (uint)kv.Value.Length))
					Warning("The new initial value of a field (RVA {0:X8}) is overwritten by a vtable: the field is a slot in the vtable. Use ModuleDef.VTableFixups.", (uint)kv.Key);
			}
		}

		// The addresses are read from the new file
		private protected override bool ReadsWrittenFile => GetNewImageBase() is not null;

		// Gets the new image base, or null if it isn't changed. The file keeps its image base if the new one doesn't fit in the header.
		ulong? GetNewImageBase() =>
			Options.PEHeadersOptions.ImageBase is ulong imageBase && imageBase != peImage.ImageNTHeaders.OptionalHeader.ImageBase &&
			(Is64Bit() || imageBase <= uint.MaxValue) ? imageBase : null;

		/// <summary>
		/// Updates all addresses in the original sections if the user changed the image base. It's called after everything has been written
		/// since the addresses can be in the new data.
		/// </summary>
		/// <returns>The new image base, or <c>null</c> if the file must keep its image base</returns>
		ulong? UpdateAddresses(DataWriter writer) {
			if (GetNewImageBase() is not ulong imageBase)
				return null;

			// An event listener could've changed the option after the file was created
			if (!destStream.CanRead) {
				Warning("The image base isn't changed: the new file can't be read. Set the image base before the module is written.");
				return null;
			}

			var relocations = new List<BaseRelocation>(BaseRelocation.Read(peImage));
			var optionalHeader = peImage.ImageNTHeaders.OptionalHeader;
			// A 32-bit IL-only file also has native code (its entry point)
			if (relocations.Count == 0 && ((ModuleDefMD.Metadata.ImageCor20Header.Flags & ComImageFlags.ILOnly) == 0 || optionalHeader.AddressOfEntryPoint != 0)) {
				Warning("The image base isn't changed: the file has native code and no base relocations");
				return null;
			}
			foreach (var relocation in relocations) {
				if (relocation.Type is not (BaseRelocation.HIGHLOW or BaseRelocation.DIR64)) {
					Warning("The image base isn't changed: unsupported base relocation type {0}", relocation.Type);
					return null;
				}
			}

			ulong difference = unchecked(imageBase - optionalHeader.ImageBase);
			var pos = writer.Position;
			var buffer = new byte[8];
			foreach (var relocation in relocations) {
				int size = relocation.Type == BaseRelocation.HIGHLOW ? 4 : 8;
				// Ignore invalid relocations
				if (relocation.Rva > uint.MaxValue || !IsInOneSectionsFileData((RVA)relocation.Rva, (uint)size))
					continue;
				long offset = ToWriterOffset((RVA)relocation.Rva);
				destStream.Position = offset;
				StreamUtils.ReadAll(destStream, buffer, 0, size);
				ulong address = 0;
				for (int i = 0; i < size; i++)
					address |= (ulong)buffer[i] << (i * 8);
				address = unchecked(address + difference);
				writer.Position = offset;
				if (size == 4)
					writer.WriteUInt32(unchecked((uint)address));
				else
					writer.WriteUInt64(address);
			}
			writer.Position = pos;
			return imageBase;
		}

		// The .mvid section has a copy of the module version ID so tools can read it without reading the metadata
		void UpdateMvidSection(DataWriter writer) {
			foreach (var section in origSections) {
				if (!ModuleWriterOptionsBase.IsMvidSection(section.PESection) || section.Chunk.GetFileLength() < 16)
					continue;
				var pos = writer.Position;
				writer.Position = destStreamBaseOffset + (uint)section.Chunk.FileOffset;
				writer.WriteBytes((ModuleDefMD.Mvid ?? Guid.Empty).ToByteArray());
				writer.Position = pos;
			}
		}

		static bool TryGetRealDebugDirectorySize(IPEImage peImage, out uint realSize) {
			realSize = 0;
			if (peImage.ImageDebugDirectories.Count == 0)
				return false;
			var dirs = new List<ImageDebugDirectory>(peImage.ImageDebugDirectories);
			dirs.Sort((a, b) => a.AddressOfRawData.CompareTo(b.AddressOfRawData));
			var debugDataDir = peImage.ImageNTHeaders.OptionalHeader.DataDirectories[6];
			// 64-bit math: SizeOfData can be any value
			ulong prevEnd = (ulong)debugDataDir.VirtualAddress + debugDataDir.Size;
			for (int i = 0; i < dirs.Count; i++) {
				ulong prevEndAligned = (prevEnd + 3) & ~3UL;
				var dir = dirs[i];
				if (dir.AddressOfRawData == 0 || dir.SizeOfData == 0)
					continue;
				if (!(prevEnd <= (uint)dir.AddressOfRawData && (uint)dir.AddressOfRawData <= prevEndAligned))
					return false;
				prevEnd = (ulong)dir.AddressOfRawData + dir.SizeOfData;
			}
			if (prevEnd > uint.MaxValue)
				return false;

			realSize = (uint)prevEnd - (uint)debugDataDir.VirtualAddress;
			return true;
		}

		/// <summary>
		/// <c>true</c> if image is 64-bit
		/// </summary>
		bool Is64Bit() => peImage.ImageNTHeaders.OptionalHeader is ImageOptionalHeader64;

		/// <summary>
		/// The original optional header is updated and not replaced, so a 32-bit file can't become a 64-bit file or vice versa
		/// </summary>
		Machine GetMachine() {
			var machine = Options.PEHeadersOptions.Machine ?? ModuleDefMD.Machine;
			var origMachine = peImage.ImageNTHeaders.FileHeader.Machine;
			if (machine != origMachine && NeedsOtherHeader(machine)) {
				Warning("The machine isn't changed to {0}: it needs a {1}-bit PE header but the original file has a {2}-bit header. Use Write().", machine, Is64Bit() ? 32 : 64, Is64Bit() ? 64 : 32);
				machine = origMachine;
			}
			// The Windows loader does this if a 64-bit process loads an AnyCPU file. It doesn't change the machine.
			if (!peImage.IsFileImageLayout && NeedsOtherHeader(machine))
				Error("Windows changed the 32-bit PE header of this AnyCPU module to a 64-bit header when it was loaded into memory. The file can't be started if it has that header. Use Write().");
			return machine;

			// It's not known what other machines need
			bool NeedsOtherHeader(Machine machine) => Is64Bit() ? machine.IsI386() || machine.IsARMNT() : machine.Is64Bit();
		}

		Characteristics GetCharacteristics() {
			var ch = Options.PEHeadersOptions.Characteristics ?? (Is64Bit() ?
				ModuleDefMD.Characteristics & ~Characteristics.Bit32Machine :
				ModuleDefMD.Characteristics | Characteristics.Bit32Machine);
			// Same as Write(): the module kind decides if it's a DLL
			if (Options.IsExeFile)
				ch &= ~Characteristics.Dll;
			// A netmodule doesn't always have the flag, some compilers don't set it
			else if (Options.ModuleKind != ModuleKind.NetModule || ModuleDefMD.GetKind() != ModuleKind.NetModule)
				ch |= Characteristics.Dll;
			return ch;
		}

		/// <summary>
		/// Updates the PE header and COR20 header fields that need updating. All sections are
		/// also updated, and the new ones are added.
		/// </summary>
		void UpdateHeaderFields(DataWriter writer, bool entryPointIsManagedOrNoEntryPoint, uint entryPointToken, ref SectionSizes sectionSizes, ulong? newImageBase) {
			long fileHeaderOffset = destStreamBaseOffset + (long)peImage.ImageNTHeaders.FileHeader.StartOffset;
			long optionalHeaderOffset = destStreamBaseOffset + (long)peImage.ImageNTHeaders.OptionalHeader.StartOffset;
			// Same offset as the first section header (if any), the image could have no sections
			long sectionsOffset = optionalHeaderOffset + peImage.ImageNTHeaders.FileHeader.SizeOfOptionalHeader;
			bool is32BitOptionalHeader = peImage.ImageNTHeaders.OptionalHeader is ImageOptionalHeader32;
			// The data directories are at a fixed offset in the optional header. Don't use its end offset,
			// SizeOfOptionalHeader can be bigger than the standard size.
			long dataDirOffset = optionalHeaderOffset + (is32BitOptionalHeader ? 0x60 : 0x70);
			long cor20Offset = destStreamBaseOffset + (long)imageCor20Header.FileOffset;

			// Update PE file header
			var peOptions = Options.PEHeadersOptions;
			writer.Position = fileHeaderOffset;
			writer.WriteUInt16((ushort)GetMachine());
			writer.WriteUInt16((ushort)(origSections.Count + sections.Count));
			timeDateStampOffset = writer.Position;
			// Null keeps the original value unless a new timestamp was created, eg. for the debug directory
			WriteUInt32(writer, peOptions.TimeDateStamp ?? createdTimeDateStamp);
			WriteUInt32(writer, peOptions.PointerToSymbolTable);
			WriteUInt32(writer, peOptions.NumberOfSymbols);
			writer.Position += 2;    // sizeof(SizeOfOptionalHeader)
			writer.WriteUInt16((ushort)GetCharacteristics());

			// Update optional header
			writer.Position = optionalHeaderOffset;
			if (is32BitOptionalHeader) {
				writer.Position += 2;
				WriteByte(writer, peOptions.MajorLinkerVersion);
				WriteByte(writer, peOptions.MinorLinkerVersion);
				writer.WriteUInt32(sectionSizes.SizeOfCode);
				writer.WriteUInt32(sectionSizes.SizeOfInitdData);
				writer.WriteUInt32(sectionSizes.SizeOfUninitdData);
				writer.Position += 4;   // EntryPoint
				writer.WriteUInt32(sectionSizes.BaseOfCode);
				writer.WriteUInt32(sectionSizes.BaseOfData);
				WriteUInt32(writer, newImageBase);
				WriteAlignments(writer);
				WriteUInt16(writer, peOptions.MajorOperatingSystemVersion);
				WriteUInt16(writer, peOptions.MinorOperatingSystemVersion);
				WriteUInt16(writer, peOptions.MajorImageVersion);
				WriteUInt16(writer, peOptions.MinorImageVersion);
				WriteUInt16(writer, peOptions.MajorSubsystemVersion);
				WriteUInt16(writer, peOptions.MinorSubsystemVersion);
				WriteUInt32(writer, peOptions.Win32VersionValue);
				writer.WriteUInt32(sectionSizes.SizeOfImage);
				writer.WriteUInt32(sectionSizes.SizeOfHeaders);
				checkSumOffset = writer.Position;
				writer.WriteInt32(0);   // CheckSum
				WriteUInt16(writer, peOptions.Subsystem);
				WriteUInt16(writer, peOptions.DllCharacteristics);
				WriteUInt32(writer, peOptions.SizeOfStackReserve);
				WriteUInt32(writer, peOptions.SizeOfStackCommit);
				WriteUInt32(writer, peOptions.SizeOfHeapReserve);
				WriteUInt32(writer, peOptions.SizeOfHeapCommit);
				WriteUInt32(writer, peOptions.LoaderFlags);
				WriteUInt32(writer, peOptions.NumberOfRvaAndSizes);
			}
			else {
				writer.Position += 2;
				WriteByte(writer, peOptions.MajorLinkerVersion);
				WriteByte(writer, peOptions.MinorLinkerVersion);
				writer.WriteUInt32(sectionSizes.SizeOfCode);
				writer.WriteUInt32(sectionSizes.SizeOfInitdData);
				writer.WriteUInt32(sectionSizes.SizeOfUninitdData);
				writer.Position += 4;   // EntryPoint
				writer.WriteUInt32(sectionSizes.BaseOfCode);
				WriteUInt64(writer, newImageBase);
				WriteAlignments(writer);
				WriteUInt16(writer, peOptions.MajorOperatingSystemVersion);
				WriteUInt16(writer, peOptions.MinorOperatingSystemVersion);
				WriteUInt16(writer, peOptions.MajorImageVersion);
				WriteUInt16(writer, peOptions.MinorImageVersion);
				WriteUInt16(writer, peOptions.MajorSubsystemVersion);
				WriteUInt16(writer, peOptions.MinorSubsystemVersion);
				WriteUInt32(writer, peOptions.Win32VersionValue);
				writer.WriteUInt32(sectionSizes.SizeOfImage);
				writer.WriteUInt32(sectionSizes.SizeOfHeaders);
				checkSumOffset = writer.Position;
				writer.WriteInt32(0);   // CheckSum
				WriteUInt16(writer, peOptions.Subsystem);
				WriteUInt16(writer, peOptions.DllCharacteristics ?? ModuleDefMD.DllCharacteristics);
				WriteUInt64(writer, peOptions.SizeOfStackReserve);
				WriteUInt64(writer, peOptions.SizeOfStackCommit);
				WriteUInt64(writer, peOptions.SizeOfHeapReserve);
				WriteUInt64(writer, peOptions.SizeOfHeapCommit);
				WriteUInt32(writer, peOptions.LoaderFlags);
				WriteUInt32(writer, peOptions.NumberOfRvaAndSizes);
			}

			// Keep the original export directory if no export was changed
			if (exportDirectory is not null) {
				writer.Position = dataDirOffset;
				writer.WriteDataDirectory(exportDirectory.IsEmpty ? null : exportDirectory);
			}

			// Update Win32 resources data directory, if we wrote a new one, or clear it if
			// the user doesn't want any Win32 resources or removed them (ModuleDef.Win32Resources is
			// null). Otherwise keep the original one.
			if (win32Resources is not null) {
				writer.Position = dataDirOffset + 2 * 8;
				writer.WriteDataDirectory(win32Resources);
			}
			else if (!Options.KeepWin32Resources) {
				writer.Position = dataDirOffset + 2 * 8;
				writer.WriteDataDirectory(null);
			}

			// Clear the security descriptor directory
			writer.Position = dataDirOffset + 4 * 8;
			writer.WriteDataDirectory(null);

			// Write a new debug directory
			writer.Position = dataDirOffset + 6 * 8;
			DebugDirectory.WriteDataDirectory(writer, debugDirectory);

			// The bound import directory follows the section headers. Clear it if the new section headers overwrite it. It has
			// the addresses of the imported functions if all DLLs have the expected versions, and Windows doesn't need it.
			uint boundImportOffset = (uint)peImage.ImageNTHeaders.OptionalHeader.DataDirectories[11].VirtualAddress;
			if (boundImportOffset != 0 && destStreamBaseOffset + boundImportOffset < sectionsOffset + (origSections.Count + sections.Count) * 0x28) {
				writer.Position = dataDirOffset + 11 * 8;
				writer.WriteDataDirectory(null);
			}

			// Write a new Metadata data directory
			writer.Position = dataDirOffset + 14 * 8;
			writer.WriteDataDirectory(imageCor20Header);

			// Update old sections, and add new sections
			writer.Position = sectionsOffset;
			foreach (var section in origSections) {
				writer.Position += 8;
				if (section.VirtualSizeChanged)
					writer.WriteUInt32(section.VirtualSize);    // VirtualSize
				else
					writer.Position += 4;
				writer.Position += 4;
				// The raw data past the end of the input file isn't written: SizeOfRawData is the size of the data that
				// is written, or it would overlap the next section's raw data. The file can still be written (eg. a
				// malformed file that was deobfuscated).
				// A section of a memory layout image with data past its SizeOfRawData: all of its data is written,
				// and the size is aligned.
				uint sizeOfRawData = section.HasDataPastRawData ? section.Chunk.GetFileLength() :
					Math.Min(section.PESection.SizeOfRawData, section.Chunk.GetFileLength());
				writer.WriteUInt32(sizeOfRawData);   // SizeOfRawData

				// Keep 0 if the section has no file data
				bool hasNoFileData = section.PESection.PointerToRawData == 0 && section.PESection.SizeOfRawData == 0 && !section.HasDataPastRawData;
				writer.WriteUInt32(hasNoFileData ? 0 : (uint)section.Chunk.FileOffset);   // PointerToRawData
				writer.Position += 0x10;
			}
			foreach (var section in sections)
				section.WriteHeaderTo(writer, fileAlignment, sectionAlignment, (uint)section.RVA);

			// Write the .NET header
			writer.Position = cor20Offset;
			writer.WriteInt32(0x48);        // cb

			// It's a new header: null must also write the original value
			writer.WriteUInt16(Options.Cor20HeaderOptions.MajorRuntimeVersion ?? ModuleDefMD.Metadata.ImageCor20Header.MajorRuntimeVersion);
			writer.WriteUInt16(Options.Cor20HeaderOptions.MinorRuntimeVersion ?? ModuleDefMD.Metadata.ImageCor20Header.MinorRuntimeVersion);
			writer.WriteDataDirectory(metadata);
			writer.WriteUInt32((uint)GetComImageFlags(entryPointIsManagedOrNoEntryPoint));
			writer.WriteUInt32(entryPointToken);
			writer.WriteDataDirectory(netResources);
			writer.WriteDataDirectory(strongNameSignature);
			WriteDataDirectory(writer, ModuleDefMD.Metadata.ImageCor20Header.CodeManagerTable);
			long vtableFixupsDirOffset = writer.Position;
			WriteDataDirectory(writer, ModuleDefMD.Metadata.ImageCor20Header.VTableFixups);
			WriteDataDirectory(writer, ModuleDefMD.Metadata.ImageCor20Header.ExportAddressTableJumps);
			WriteDataDirectory(writer, ModuleDefMD.Metadata.ImageCor20Header.ManagedNativeHeader);

			UpdateVTableFixups(writer, vtableFixupsDirOffset);
		}

		static void WriteDataDirectory(DataWriter writer, ImageDataDirectory dataDir) {
			writer.WriteUInt32((uint)dataDir.VirtualAddress);
			writer.WriteUInt32(dataDir.Size);
		}

		static void WriteByte(DataWriter writer, byte? value) {
			if (value is null)
				writer.Position++;
			else
				writer.WriteByte(value.Value);
		}

		static void WriteUInt16(DataWriter writer, ushort? value) {
			if (value is null)
				writer.Position += 2;
			else
				writer.WriteUInt16(value.Value);
		}

		static void WriteUInt16(DataWriter writer, Subsystem? value) {
			if (value is null)
				writer.Position += 2;
			else
				writer.WriteUInt16((ushort)value.Value);
		}

		static void WriteUInt16(DataWriter writer, DllCharacteristics? value) {
			if (value is null)
				writer.Position += 2;
			else
				writer.WriteUInt16((ushort)value.Value);
		}

		static void WriteUInt32(DataWriter writer, uint? value) {
			if (value is null)
				writer.Position += 4;
			else
				writer.WriteUInt32(value.Value);
		}

		// A 64-bit option of a 32-bit header. A value that doesn't fit isn't written: the file keeps its value.
		static void WriteUInt32(DataWriter writer, ulong? value) {
			if (value is null || value.Value > uint.MaxValue)
				writer.Position += 4;
			else
				writer.WriteUInt32((uint)value.Value);
		}

		static void WriteUInt64(DataWriter writer, ulong? value) {
			if (value is null)
				writer.Position += 8;
			else
				writer.WriteUInt64(value.Value);
		}

		ComImageFlags GetComImageFlags(bool isManagedEntryPoint) {
			var flags = UpdateStrongNameSignedFlag(Options.Cor20HeaderOptions.Flags ?? ModuleDefMD.Cor20HeaderFlags);
			if (Options.Cor20HeaderOptions.EntryPoint is not null)
				return flags;
			if (isManagedEntryPoint)
				return flags & ~ComImageFlags.NativeEntryPoint;
			return flags | ComImageFlags.NativeEntryPoint;
		}

		/// <summary>
		/// Converts <paramref name="rva"/> to a file offset in the destination stream
		/// </summary>
		/// <param name="rva">RVA</param>
		long ToWriterOffset(RVA rva) {
			if (rva == 0)
				return 0;
			var sect = GetOrigSectionWithFileData(rva);
			if (sect is not null)
				return destStreamBaseOffset + (long)sect.Chunk.FileOffset + (rva - sect.PESection.VirtualAddress);
			return 0;
		}

		IEnumerable<SectionSizeInfo> GetSectionSizeInfos() {
			foreach (var section in origSections)
				yield return new((uint)section.Chunk.RVA, section.Chunk.GetVirtualSize(), section.PESection.Characteristics);
			foreach (var section in sections)
				yield return new((uint)section.RVA, section.GetVirtualSize(), section.Characteristics);
		}

		readonly struct OrigVTableInfo {
			public readonly RVA RVA;
			public readonly uint Size;
			public OrigVTableInfo(RVA rva, uint size) {
				RVA = rva;
				Size = size;
			}
		}

		/// <summary>
		/// Reads the location and size of each vtable in the original file
		/// </summary>
		List<OrigVTableInfo> ReadOriginalVTables(ImageDataDirectory dir) {
			var list = new List<OrigVTableInfo>();
			if (dir.VirtualAddress == 0 || dir.Size == 0)
				return list;
			var offset = peImage.ToFileOffset(dir.VirtualAddress);
			var reader = peImage.CreateReader();
			if (offset == 0 || (uint)offset > reader.Length)
				return list;
			reader.Position = (uint)offset;
			ulong endPos = (ulong)reader.Position + dir.Size;
			while ((ulong)reader.Position + 8 <= endPos && reader.CanRead(8U)) {
				var rva = (RVA)reader.ReadUInt32();
				uint numSlots = reader.ReadUInt16();
				var flags = (VTableFlags)reader.ReadUInt16();
				uint slotSize = (flags & VTableFlags.Bit64) != 0 ? 8U : 4;
				list.Add(new(rva, numSlots * slotSize));
			}
			return list;
		}

		/// <summary>
		/// Sorted, non-overlapping RVA ranges. Overlapping and adjacent ranges are merged so lookups are fast,
		/// eg. a C++/CLI image can have many vtables and many reused method bodies.
		/// </summary>
		sealed class RvaRanges {
			readonly ulong[] starts;
			readonly ulong[] ends;

			public RvaRanges(List<OrigVTableInfo> ranges) {
				var sorted = new List<OrigVTableInfo>(ranges.Count);
				foreach (var range in ranges) {
					if (range.Size != 0)
						sorted.Add(range);
				}
				sorted.Sort((a, b) => ((uint)a.RVA).CompareTo((uint)b.RVA));
				var starts = new List<ulong>(sorted.Count);
				var ends = new List<ulong>(sorted.Count);
				foreach (var range in sorted) {
					ulong start = (uint)range.RVA;
					ulong end = start + range.Size;
					int last = ends.Count - 1;
					if (last >= 0 && start <= ends[last]) {
						if (end > ends[last])
							ends[last] = end;
					}
					else {
						starts.Add(start);
						ends.Add(end);
					}
				}
				this.starts = [.. starts];
				this.ends = [.. ends];
			}

			// Returns the index of the last range that starts at or before rva, or -1
			int FindLastStartingAtOrBefore(ulong rva) {
				int lo = 0, hi = starts.Length - 1, result = -1;
				while (lo <= hi) {
					int mid = lo + (hi - lo) / 2;
					if (starts[mid] <= rva) {
						result = mid;
						lo = mid + 1;
					}
					else
						hi = mid - 1;
				}
				return result;
			}

			/// <summary>
			/// Checks if any byte in [rva, rva + size) is in a range
			/// </summary>
			public bool Overlaps(RVA rva, ulong size) {
				if (size == 0)
					return false;
				ulong start = (uint)rva;
				ulong end = start + size;
				// The ranges don't overlap so only the last range starting before end can overlap
				int index = FindLastStartingAtOrBefore(end - 1);
				return index >= 0 && ends[index] > start;
			}

			/// <summary>
			/// Checks if [rva, rva + size) is inside a range
			/// </summary>
			public bool Contains(RVA rva, ulong size) {
				ulong start = (uint)rva;
				int index = FindLastStartingAtOrBefore(start);
				return index >= 0 && start + size <= ends[index];
			}
		}

		RvaRanges? inPlaceUpdatedRanges;

		RvaRanges GetInPlaceUpdatedRanges() {
			var origDir = ModuleDefMD.Metadata.ImageCor20Header.VTableFixups;
			var list = ReadOriginalVTables(origDir);
			if (origDir.VirtualAddress != 0 && origDir.Size != 0)
				list.Add(new(origDir.VirtualAddress, origDir.Size));
			foreach (var kv in metadata.UpdatedFieldData)
				list.Add(new(kv.Key, (uint)kv.Value.Length));
			return new(list);
		}

		bool OverlapsInPlaceUpdatedRange(RVA rva, uint size) =>
			inPlaceUpdatedRanges is not null && inPlaceUpdatedRanges.Overlaps(rva, size);

		static bool IsInRange(RVA rva, ulong size, RVA rangeRva, ulong rangeSize) =>
			rva >= rangeRva && (ulong)rva + size <= (ulong)rangeRva + rangeSize;

		/// <summary>
		/// The vtable fixups and vtables are written over the original data so they can't be moved or grow
		/// past their original locations. Returns false if any of them doesn't fit.
		/// </summary>
		bool CanUpdateVTableFixups(VTableFixups vtableFixups, ImageDataDirectory origDir, RvaRanges origVTables) {
			var vtables = vtableFixups.VTables;
			ulong headersSize = (ulong)vtables.Count * 8;
			if (!IsInRange(vtableFixups.RVA, headersSize, origDir.VirtualAddress, origDir.Size) || !IsInOneSectionsFileData(vtableFixups.RVA, (uint)headersSize)) {
				Error("VTable fixups don't fit in the original vtable fixups location (RVA {0:X8})", (uint)origDir.VirtualAddress);
				return false;
			}
			foreach (var vtable in vtables) {
				int count = vtable.Methods.Count;
				if (count > ushort.MaxValue) {
					// The number of slots is a 16-bit field
					Error("VTable (RVA {0:X8}) has {1} slots, more than 65535", (uint)vtable.RVA, count);
					return false;
				}
				if (count == 0)
					continue;
				ulong size = (ulong)count * (vtable.Is64Bit ? 8U : 4);
				// Adjacent original vtables are merged so a vtable can use more than one of them (eg. if one of them was
				// removed). It's still written inside the original vtables.
				if (!origVTables.Contains(vtable.RVA, size) || !IsInOneSectionsFileData(vtable.RVA, (uint)size)) {
					Error("VTable (RVA {0:X8}, {1} slots) doesn't fit in an original vtable location", (uint)vtable.RVA, count);
					return false;
				}
			}
			WarnAboutOverwrittenVTableSlots(vtables);
			return true;
		}

		// A vtable overwrites slots of another vtable eg. if it got another method and the next vtable follows it. If two
		// vtables have the same slot with the same method, there's nothing wrong.
		void WarnAboutOverwrittenVTableSlots(IList<VTable> vtables) {
			if (vtables.Count <= 1)
				return;
			var slots = new Dictionary<uint, uint>();
			foreach (var vtable in vtables) {
				uint rva = (uint)vtable.RVA;
				foreach (var method in vtable.Methods) {
					if (IsOverwritten(rva, GetMethodToken(method)) || (vtable.Is64Bit && IsOverwritten(rva + 4, 0))) {
						Warning("VTable (RVA {0:X8}, {1} slots) overlaps another vtable: one of them has a wrong method", (uint)vtable.RVA, vtable.Methods.Count);
						return;
					}
					rva += vtable.Is64Bit ? 8U : 4;
				}
			}

			bool IsOverwritten(uint rva, uint value) {
				if (slots.TryGetValue(rva, out uint otherValue))
					return value != otherValue;
				slots.Add(rva, value);
				return false;
			}
		}

		void UpdateVTableFixups(DataWriter writer, long vtableFixupsDirOffset) {
			var vtableFixups = ModuleDefMD.VTableFixups;
			var origDir = ModuleDefMD.Metadata.ImageCor20Header.VTableFixups;
			if (vtableFixups is null || vtableFixups.VTables.Count == 0) {
				// All vtables were removed. Clear the data directory so the loader doesn't use the old vtable fixups.
				if (origDir.VirtualAddress != 0 || origDir.Size != 0) {
					writer.Position = vtableFixupsDirOffset;
					writer.WriteUInt32(0);
					writer.WriteUInt32(0);
				}
				return;
			}

			// Check everything first, if something doesn't fit, nothing is updated (the logger might not throw)
			if (!CanUpdateVTableFixups(vtableFixups, origDir, new(ReadOriginalVTables(origDir))))
				return;

			// The original size isn't always a multiple of 8 (MSVC), so only update the data directory if needed
			uint headersSize = (uint)vtableFixups.VTables.Count * 8;
			if (vtableFixups.RVA != origDir.VirtualAddress || headersSize != (origDir.Size & ~7U)) {
				writer.Position = vtableFixupsDirOffset;
				writer.WriteUInt32((uint)vtableFixups.RVA);
				writer.WriteUInt32(headersSize);
			}

			writer.Position = ToWriterOffset(vtableFixups.RVA);
			foreach (var vtable in vtableFixups) {
				writer.WriteUInt32((uint)vtable.RVA);
				writer.WriteUInt16((ushort)vtable.Methods.Count);
				writer.WriteUInt16((ushort)vtable.Flags);

				var methods = vtable.Methods;
				int count = methods.Count;
				if (count == 0)
					continue;
				long pos = writer.Position;
				writer.Position = ToWriterOffset(vtable.RVA);
				for (int i = 0; i < count; i++) {
					var method = methods[i];
					writer.WriteUInt32(GetMethodToken(method));
					if (vtable.Is64Bit)
						writer.WriteInt32(0);
				}
				writer.Position = pos;
			}
		}

		void WriteAlignments(DataWriter writer) {
			if (writeAlignments) {
				writer.WriteUInt32(sectionAlignment);
				writer.WriteUInt32(fileAlignment);
			}
			else
				writer.Position += 8;
		}

		uint GetMethodToken(IMethod? method) {
			if (method is MethodDef md)
				return new MDToken(Table.Method, metadata.GetRid(md)).Raw;

			if (method is MemberRef mr)
				return new MDToken(Table.MemberRef, metadata.GetRid(mr)).Raw;

			if (method is MethodSpec ms)
				return new MDToken(Table.MethodSpec, metadata.GetRid(ms)).Raw;

			if (method is null)
				return 0;

			Error("Invalid VTable method type: {0}", method.GetType());
			return 0;
		}

		/// <summary>
		/// Gets the entry point
		/// </summary>
		/// <param name="ep">Updated with entry point (either a token or RVA of native method)</param>
		/// <returns><c>true</c> if it's a managed entry point or there's no entry point,
		/// <c>false</c> if it's a native entry point</returns>
		bool GetEntryPoint(out uint ep) {
			var tok = Options.Cor20HeaderOptions.EntryPoint;
			if (tok is not null) {
				ep = tok.Value;
				return ep == 0 || ((Options.Cor20HeaderOptions.Flags ?? 0) & ComImageFlags.NativeEntryPoint) == 0;
			}

			if (ModuleDefMD.ManagedEntryPoint is MethodDef epMethod) {
				ep = new MDToken(Table.Method, metadata.GetRid(epMethod)).Raw;
				return true;
			}
			if (ModuleDefMD.ManagedEntryPoint is FileDef file) {
				ep = new MDToken(Table.File, metadata.GetRid(file)).Raw;
				return true;
			}
			ep = (uint)ModuleDefMD.NativeEntryPoint;
			return ep == 0;
		}
	}
}
