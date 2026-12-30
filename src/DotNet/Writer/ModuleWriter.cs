// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using dnlib.DotNet.MD;
using dnlib.PE;
using dnlib.W32Resources;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// <see cref="ModuleWriter"/> options
	/// </summary>
	public sealed class ModuleWriterOptions : ModuleWriterOptionsBase {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">The module</param>
		public ModuleWriterOptions(ModuleDef module) : base(module) {
			// A ReadyToRun file has IL code and native code compiled from it, and its machine can be specific to an OS. This
			// writer only writes the IL code, so write a normal IL only file. The runtime can't load it with the old values.
			if (module is ModuleDefMD { IsReadyToRun: true }) {
				if (Cor20HeaderOptions.Flags is ComImageFlags flags)
					Cor20HeaderOptions.Flags = (flags & ~ComImageFlags.ILLibrary) | ComImageFlags.ILOnly;
				if (PEHeadersOptions.Machine is Machine machine)
					PEHeadersOptions.Machine = machine.RemoveOS();
			}
		}
	}

	/// <summary>
	/// Writes a .NET PE file. See also <see cref="NativeModuleWriter"/>
	/// </summary>
	public sealed class ModuleWriter : ModuleWriterBase {
		const uint DEFAULT_RELOC_ALIGNMENT = 4;
		const uint MVID_ALIGNMENT = 1;

		readonly ModuleDef module;
		List<PESection> sections = null!;
		PESection? mvidSection;
		PESection textSection = null!;
		PESection sdataSection = null!;
		PESection? rsrcSection;
		PESection relocSection = null!;

		PEHeaders peHeaders = null!;
		ImportAddressTable importAddressTable = null!;
		ImageCor20Header imageCor20Header = null!;
		ImportDirectory importDirectory = null!;
		StartupStub startupStub = null!;
		RelocDirectory relocDirectory = null!;
		ManagedExportsWriter managedExportsWriter = null!;
		bool needStartupStub;

		/// <inheritdoc/>
		public override ModuleDef Module => module;

		/// <inheritdoc/>
		public override ModuleWriterOptionsBase TheOptions => Options;

		/// <summary>
		/// Gets/sets the writer options. This is never <c>null</c>
		/// </summary>
		[AllowNull]
		public ModuleWriterOptions Options {
			get => field ??= new ModuleWriterOptions(module);
			set;
		}

		/// <summary>
		/// Gets all <see cref="PESection"/>s. The reloc section must be the last section, so use <see cref="AddSection(PESection)"/> if you need to append a section
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public override List<PESection> Sections => ModuleWriterBase.ThrowIfNotCreated(sections, nameof(Sections));

		/// <summary>
		/// Adds <paramref name="section"/> to the sections list, but before the reloc section which must be last
		/// </summary>
		/// <param name="section">New section to add to the list</param>
		public override void AddSection(PESection section) {
			var sections = Sections;
			if (sections.Count > 0 && sections[sections.Count - 1] == relocSection)
				sections.Insert(sections.Count - 1, section);
			else
				sections.Add(section);
		}

		/// <summary>
		/// Gets the <c>.text</c> section
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public override PESection TextSection => ModuleWriterBase.ThrowIfNotCreated(textSection, nameof(TextSection));

		/// <summary>
		/// Gets the <c>.rsrc</c> section or null if none
		/// </summary>
		public override PESection? RsrcSection => rsrcSection;

		/// <summary>
		/// Gets the <c>.reloc</c> section
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public PESection RelocSection => ModuleWriterBase.ThrowIfNotCreated(relocSection, nameof(RelocSection));

		/// <summary>
		/// Gets the PE headers
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public PEHeaders PEHeaders => ModuleWriterBase.ThrowIfNotCreated(peHeaders, nameof(PEHeaders));

		/// <summary>
		/// Gets the IAT
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public ImportAddressTable ImportAddressTable => ModuleWriterBase.ThrowIfNotCreated(importAddressTable, nameof(ImportAddressTable));

		/// <summary>
		/// Gets the .NET header
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public ImageCor20Header ImageCor20Header => ModuleWriterBase.ThrowIfNotCreated(imageCor20Header, nameof(ImageCor20Header));

		/// <summary>
		/// Gets the import directory
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public ImportDirectory ImportDirectory => ModuleWriterBase.ThrowIfNotCreated(importDirectory, nameof(ImportDirectory));

		/// <summary>
		/// Gets the startup stub
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public StartupStub StartupStub => ModuleWriterBase.ThrowIfNotCreated(startupStub, nameof(StartupStub));

		/// <summary>
		/// Gets the reloc directory
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public RelocDirectory RelocDirectory => ModuleWriterBase.ThrowIfNotCreated(relocDirectory, nameof(RelocDirectory));

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">The module</param>
		public ModuleWriter(ModuleDef module)
			: this(module, null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">The module</param>
		/// <param name="options">Options or <c>null</c></param>
		public ModuleWriter(ModuleDef module, ModuleWriterOptions? options) {
			this.module = module;
			Options = options;
		}

		/// <inheritdoc/>
		protected override long WriteImpl() {
			if (module is ModuleDefMD { HasStrippedILBodies: true })
				Warning("This is a ReadyToRun file and the IL code of compiled methods may have been removed (crossgen2 --strip-il-bodies). The written file doesn't use the native code, so methods without IL code can't be executed.");
			bool hasCppInitializers = HasCppInitializers();
			if (hasCppInitializers)
				Warning("This is a C++/CLI file and its C++ initializers won't be run: the C++ startup code needs the original location of the fields with initial values. Use NativeWrite().");
			Initialize();
			metadata.CreateTables();
			// A C++/CLI file has all of this data, and NativeWrite() was already recommended
			if (!hasCppInitializers)
				WarnAboutLostNativeData();
			return WriteFile();
		}

		void WarnAboutLostNativeData() {
			if (LostNativeData.HasNativeBodies(module, metadata))
				Warning("The module has methods with native code. The code isn't written and the methods still have their old RVAs. Use NativeWrite().");
			if (LostNativeData.HasVTableSlotsOfMethodsThatAreNotExported(module))
				Warning("The module has vtable fixups with methods that aren't exported and they aren't written. Use NativeWrite(), or export the methods (MethodDef.ExportInfo).");
			if (module is not ModuleDefMD moduleMD)
				return;
			if (LostNativeData.HasFieldDataWithAddresses(moduleMD, metadata))
				Warning("The initial value of a field has the address of other data in the original file. The address isn't updated. Use NativeWrite().");
			if (LostNativeData.HasSharedWritableFieldData(moduleMD, metadata))
				Warning("Two or more fields share the same writable data in the original file. Each field gets its own copy of the data. Use NativeWrite().");
		}

		// The C++ startup code calls all methods in a table that starts at the address of field __xc_ma_a and ends at field
		// __xc_ma_z. Each method token in it is the initial value of a field. This writer moves the fields, and all fields with
		// the same value have the same address, so the table is empty. A /clr:pure file has this table too, and it's an IL-only file.
		bool HasCppInitializers() {
			if (module.GlobalType is not TypeDef globalType)
				return false;
			foreach (var field in globalType.Fields) {
				if (field is not null && field.HasFieldRVA && field.Name == "__xc_ma_a")
					return true;
			}
			return false;
		}

		void Initialize() {
			CreateSections();
			OnWriterEvent(ModuleWriterEvent.PESectionsCreated);

			CreateChunks();
			OnWriterEvent(ModuleWriterEvent.ChunksCreated);

			AddChunksToSections();
			OnWriterEvent(ModuleWriterEvent.ChunksAddedToSections);
		}

		/// <inheritdoc/>
		protected override Win32Resources? GetWin32Resources() {
			if (Options.NoWin32Resources)
				return null;
			return Options.Win32Resources ?? module.Win32Resources;
		}

		void CreateSections() {
			sections = [];
			if (TheOptions.AddMvidSection)
				sections.Add(mvidSection = new PESection(".mvid", 0x42000040));
			sections.Add(textSection = new PESection(".text", 0x60000020));
			sections.Add(sdataSection = new PESection(".sdata", 0xC0000040));
			if (GetWin32Resources() is not null)
				sections.Add(rsrcSection = new PESection(".rsrc", 0x40000040));
			// Should be last so any data in a previous section can add relocations
			sections.Add(relocSection = new PESection(".reloc", 0x42000040));
		}

		void CreateChunks() {
			peHeaders = new PEHeaders(Options.PEHeadersOptions, (format, args) => Error(format, args));

			var machine = Options.PEHeadersOptions.Machine ?? Machine.I386;
			bool is64bit = machine.Is64Bit();
			relocDirectory = new RelocDirectory(machine);
			if (machine.IsI386())
				needStartupStub = true;

			importAddressTable = new ImportAddressTable(is64bit);
			importDirectory = new ImportDirectory(is64bit);
			startupStub = new StartupStub(relocDirectory, machine, (format, args) => Error(format, args));

			CreateStrongNameSignature();

			imageCor20Header = new ImageCor20Header(Options.Cor20HeaderOptions);
			CreateMetadataChunks(module);
			if (((Options.Cor20HeaderOptions.Flags ?? ComImageFlags.ILOnly) & ComImageFlags.ILOnly) != 0)
				metadata.ThreadLocalDataError = "An IL-only file can't have thread-local data, all threads would share the data. Clear ComImageFlags.ILOnly.";
			managedExportsWriter = new ManagedExportsWriter(GetExportDllName(), machine, relocDirectory, metadata, peHeaders, (format, args) => Error(format, args));

			CreateDebugDirectory();

			importDirectory.IsExeFile = Options.IsExeFile;
			peHeaders.IsExeFile = Options.IsExeFile;
		}

		void AddChunksToSections() {
			var machine = Options.PEHeadersOptions.Machine ?? Machine.I386;
			bool is64bit = machine.Is64Bit();
			uint pointerAlignment = is64bit ? 8U : 4;

			mvidSection?.Add(new ByteArrayChunk((module.Mvid ?? Guid.Empty).ToByteArray()), MVID_ALIGNMENT);
			textSection.Add(importAddressTable, pointerAlignment);
			textSection.Add(imageCor20Header, DEFAULT_COR20HEADER_ALIGNMENT);
			textSection.Add(strongNameSignature, DEFAULT_STRONGNAMESIG_ALIGNMENT);
			managedExportsWriter.AddTextChunks(textSection);
			textSection.Add(constants, DEFAULT_CONSTANTS_ALIGNMENT);
			textSection.Add(methodBodies, DEFAULT_METHODBODIES_ALIGNMENT);
			textSection.Add(netResources, DEFAULT_NETRESOURCES_ALIGNMENT);
			textSection.Add(metadata, DEFAULT_METADATA_ALIGNMENT);
			textSection.Add(debugDirectory, DebugDirectory.DEFAULT_DEBUGDIRECTORY_ALIGNMENT);
			textSection.Add(importDirectory, pointerAlignment);
			textSection.Add(startupStub, startupStub.Alignment);
			managedExportsWriter.AddSdataChunks(sdataSection);
			sdataSection.Add(metadata.WritableConstants, DEFAULT_CONSTANTS_ALIGNMENT);
			if (GetWin32Resources() is not null)
				rsrcSection!.Add(win32Resources, DEFAULT_WIN32_RESOURCES_ALIGNMENT);
			relocSection.Add(relocDirectory, DEFAULT_RELOC_ALIGNMENT);
		}

		long WriteFile() {
			// The PDB is written first since it decides if the file is deterministic. The exports'
			// timestamp is then calculated with the rest of the file.
			OnWriterEvent(ModuleWriterEvent.BeginWritePdb);
			WritePdbFile();
			OnWriterEvent(ModuleWriterEvent.EndWritePdb);

			managedExportsWriter.AddExportedMethods(metadata.ExportedMethods, IsDeterministic ? 0 : GetTimeDateStamp());
			if (managedExportsWriter.HasExports)
				needStartupStub = true;

			if (!metadata.ThreadLocalConstants.IsEmpty)
				AddThreadLocalData();

			metadata.OnBeforeSetOffset();
			OnWriterEvent(ModuleWriterEvent.BeginCalculateRvasAndFileOffsets);
			var chunks = new List<IChunk> {
				peHeaders
			};
			if (!managedExportsWriter.HasExports && metadata.WritableConstants.IsEmpty)
				sections.Remove(sdataSection);
			// The relocs of the exports' stubs have already been added, the startup stub adds its relocs later.
			// The ARM64 stubs have no relocs, and a section can't be empty.
			if (!(relocDirectory.NeedsRelocSection || (needStartupStub && startupStub.HasRelocs)))
				sections.Remove(relocSection);

			importAddressTable.Enable = needStartupStub;
			importDirectory.Enable = needStartupStub;
			startupStub.Enable = needStartupStub;

			foreach (var section in sections)
				chunks.Add(section);
			peHeaders.PESections = sections;
			int relocIndex = sections.IndexOf(relocSection);
			peHeaders.HasRelocSection = relocIndex >= 0;
			if (relocIndex >= 0 && relocIndex != sections.Count - 1)
				throw new InvalidOperationException("Reloc section must be the last section, use AddSection() to add a section");
			CalculateRvasAndFileOffsets(chunks, 0, 0, peHeaders.FileAlignment, peHeaders.SectionAlignment);
			// The metadata has read the RVAs, but the chunks after it (eg. writable field data) had none yet
			metadata.UpdateMethodAndFieldRvas();
			OnWriterEvent(ModuleWriterEvent.EndCalculateRvasAndFileOffsets);

			InitializeChunkProperties();

			OnWriterEvent(ModuleWriterEvent.BeginWriteChunks);
			var writer = new DataWriter(destStream);
			WriteChunks(writer, chunks, 0, peHeaders.FileAlignment);
			long imageLength = writer.Position - destStreamBaseOffset;
			OnWriterEvent(ModuleWriterEvent.EndWriteChunks);

			OnWriterEvent(ModuleWriterEvent.BeginStrongNameSign);
			// After the event since listeners can still change the file
			if (IsDeterministic) {
				var timeDateStampOffsets = new List<long> { peHeaders.TimeDateStampOffset };
				if (managedExportsWriter.HasExports)
					timeDateStampOffsets.Add(destStreamBaseOffset + (long)managedExportsWriter.ExportDirTimeDateStampOffset);
				WriteDeterministicTimeDateStamp(writer, imageLength, timeDateStampOffsets);
			}
			if (Options.StrongNameKey is not null && CanHaveStrongNameSignature)
				StrongNameSign((long)strongNameSignature!.FileOffset);
			OnWriterEvent(ModuleWriterEvent.EndStrongNameSign);

			OnWriterEvent(ModuleWriterEvent.BeginWritePEChecksum);
			if (Options.AddCheckSum)
				peHeaders.WriteCheckSum(writer, imageLength);
			OnWriterEvent(ModuleWriterEvent.EndWritePEChecksum);

			return imageLength;
		}

		void AddThreadLocalData() {
			var machine = Options.PEHeadersOptions.Machine ?? Machine.I386;
			// It's not an IL-only file, so the OS loader needs an entry point that calls the runtime
			needStartupStub = true;
			var tlsSection = new PESection(".tls", 0xC0000040);
			AddSection(tlsSection);
			var tlsDirectory = new ThreadLocalStorageDirectory(metadata.ThreadLocalConstants, peHeaders, machine.Is64Bit());
			tlsDirectory.AddTo(tlsSection, relocDirectory);
			peHeaders.TlsDirectory = tlsDirectory;
		}

		void InitializeChunkProperties() {
			// The PE header, the exports and the debug directory use the same timestamp unless a listener of the
			// writer's events sets PEHeadersOptions.TimeDateStamp later
			peHeaders.TimeDateStamp = GetTimeDateStamp();
			imageCor20Header.EntryPoint = GetEntryPoint();
			var cor20Flags = UpdateStrongNameSignedFlag(Options.Cor20HeaderOptions.Flags ?? ComImageFlags.ILOnly);
			imageCor20Header.Flags = cor20Flags;
			if (managedExportsWriter.HasExports && (cor20Flags & ComImageFlags.ILOnly) != 0)
				Warning("The module has exported methods but it's an IL-only file. .NET doesn't load it or the program crashes when an exported method is called. Clear ComImageFlags.ILOnly in Cor20HeaderOptions.Flags.");
			// If Bit32Preferred is also set, it's an AnyCPU file and it can be loaded
			if ((Options.PEHeadersOptions.Machine ?? Machine.I386).Is64Bit() && (cor20Flags & (ComImageFlags.Bit32Required | ComImageFlags.Bit32Preferred)) == ComImageFlags.Bit32Required)
				Warning("It's a 64-bit file but ComImageFlags.Bit32Required is set. The runtime doesn't load it. Clear the flag in Cor20HeaderOptions.Flags.");

			importAddressTable.ImportDirectory = importDirectory;
			importDirectory.ImportAddressTable = importAddressTable;
			startupStub.ImportDirectory = importDirectory;
			startupStub.PEHeaders = peHeaders;
			peHeaders.StartupStub = startupStub;
			peHeaders.ImageCor20Header = imageCor20Header;
			peHeaders.ImportAddressTable = importAddressTable;
			peHeaders.ImportDirectory = importDirectory;
			peHeaders.Win32Resources = win32Resources;
			peHeaders.RelocDirectory = relocDirectory;
			peHeaders.DebugDirectory = debugDirectory;
			imageCor20Header.Metadata = metadata;
			imageCor20Header.NetResources = netResources;
			imageCor20Header.StrongNameSignature = strongNameSignature;
			managedExportsWriter.InitializeChunkProperties();
		}

		uint GetEntryPoint() {
			var ep = Options.Cor20HeaderOptions.EntryPoint;
			if (ep is not null)
				return ep.Value;

			if (module.ManagedEntryPoint is MethodDef methodEntryPoint)
				return new MDToken(Table.Method, metadata.GetRid(methodEntryPoint)).Raw;

			if (module.ManagedEntryPoint is FileDef fileEntryPoint)
				return new MDToken(Table.File, metadata.GetRid(fileEntryPoint)).Raw;

			uint nativeEntryPoint = (uint)module.NativeEntryPoint;
			if (nativeEntryPoint != 0)
				return nativeEntryPoint;

			return 0;
		}
	}
}
