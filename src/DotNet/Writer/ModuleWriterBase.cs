// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading;
using dnlib.IO;
using dnlib.DotNet.Pdb;
using dnlib.PE;
using dnlib.W32Resources;
using dnlib.DotNet.MD;
using System.Diagnostics;
using dnlib.DotNet.Pdb.WindowsPdb;
using System.Text;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Module writer event args
	/// </summary>
	public readonly struct ModuleWriterEventArgs {
		/// <summary>
		/// Gets the writer (<see cref="ModuleWriter"/> or <see cref="NativeModuleWriter"/>)
		/// </summary>
		public ModuleWriterBase Writer { get; }

		/// <summary>
		/// Gets the event
		/// </summary>
		public ModuleWriterEvent Event { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="writer">Writer</param>
		/// <param name="event">Event</param>
		public ModuleWriterEventArgs(ModuleWriterBase writer, ModuleWriterEvent @event) {
			Writer = writer ?? throw new ArgumentNullException(nameof(writer));
			Event = @event;
		}
	}

	/// <summary>
	/// Module writer progress event args
	/// </summary>
	public readonly struct ModuleWriterProgressEventArgs {
		/// <summary>
		/// Gets the writer (<see cref="ModuleWriter"/> or <see cref="NativeModuleWriter"/>)
		/// </summary>
		public ModuleWriterBase Writer { get; }

		/// <summary>
		/// Gets the progress, 0.0 - 1.0
		/// </summary>
		public double Progress { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="writer">Writer</param>
		/// <param name="progress">Progress, 0.0 - 1.0</param>
		public ModuleWriterProgressEventArgs(ModuleWriterBase writer, double progress) {
			if (progress is < 0 or > 1)
				throw new ArgumentOutOfRangeException(nameof(progress));
			Writer = writer ?? throw new ArgumentNullException(nameof(writer));
			Progress = progress;
		}
	}

	/// <summary>
	/// Content ID
	/// </summary>
	public readonly struct ContentId {
		/// <summary>
		/// Gets the GUID
		/// </summary>
		public readonly Guid Guid;

		/// <summary>
		/// Gets the timestamp
		/// </summary>
		public readonly uint Timestamp;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="guid">Guid</param>
		/// <param name="timestamp">Timestamp</param>
		public ContentId(Guid guid, uint timestamp) {
			Guid = guid;
			Timestamp = timestamp;
		}
	}

	/// <summary>
	/// Event handler
	/// </summary>
	/// <typeparam name="TEventArgs">Event args type</typeparam>
	/// <param name="sender">Sender</param>
	/// <param name="e">Event args</param>
	public delegate void EventHandler2<TEventArgs>(object sender, TEventArgs e);

	/// <summary>
	/// PDB writer options
	/// </summary>
	[Flags]
	public enum PdbWriterOptions {
		/// <summary>
		/// No bit is set
		/// </summary>
		None                        = 0,

		/// <summary>
		/// Don't use Microsoft.DiaSymReader.Native. This is a NuGet package with an updated Windows PDB reader/writer implementation,
		/// and if it's available at runtime, dnlib will try to use it. If this option is set, dnlib won't use it.
		/// You have to add a reference to the NuGet package if you want to use it, dnlib has no reference to the NuGet package.
		///
		/// This is only used if it's a Windows PDB file.
		/// </summary>
		NoDiaSymReader          = 0x00000001,

		/// <summary>
		/// Don't use diasymreader.dll's PDB writer that is shipped with .NET Framework.
		///
		/// This is only used if it's a Windows PDB file.
		/// </summary>
		NoOldDiaSymReader       = 0x00000002,

		/// <summary>
		/// Create a deterministic PE file and PDB file and add a <see cref="ImageDebugType.Reproducible"/> debug directory
		/// entry to the PE file. The entry is also added if no PDB file is written.
		///
		/// The PE file's TimeDateStamp (and the export directory's TimeDateStamp) is calculated from a hash of the PE file,
		/// so <see cref="PEHeadersOptions.TimeDateStamp"/> is ignored. The new value is written after the
		/// <see cref="ModuleWriterEvent.BeginStrongNameSign"/> event and before the file is strong name signed.
		///
		/// It's ignored if the Windows PDB writer doesn't support deterministic PDB files. The PE file isn't
		/// deterministic in that case.
		/// </summary>
		Deterministic           = 0x00000004,

		/// <summary>
		/// Hash the PDB file and add a PDB checksum debug directory entry to the PE file.
		///
		/// It's ignored if the PDB writer doesn't support it.
		/// </summary>
		PdbChecksum             = 0x00000008,
	}

	/// <summary>
	/// Common module writer options base class
	/// </summary>
	public class ModuleWriterOptionsBase {

		/// <summary>
		/// Raised at various times when writing the file. The listener has a chance to modify
		/// the file, eg. add extra metadata, encrypt methods, etc.
		/// </summary>
		public event EventHandler2<ModuleWriterEventArgs>? WriterEvent;
		internal bool HasWriterEventHandler => WriterEvent is not null;
		internal void RaiseEvent(object sender, ModuleWriterEventArgs e) => WriterEvent?.Invoke(sender, e);

		/// <summary>
		/// Raised when the progress is updated
		/// </summary>
		public event EventHandler2<ModuleWriterProgressEventArgs>? ProgressUpdated;
		internal bool HasProgressHandler => ProgressUpdated is not null;
		internal void RaiseEvent(object sender, ModuleWriterProgressEventArgs e) => ProgressUpdated?.Invoke(sender, e);

		/// <summary>
		/// Gets/sets the logger. If this is <c>null</c>, any errors result in a
		/// <see cref="ModuleWriterException"/> being thrown. To disable this behavior, either
		/// create your own logger or use <see cref="DummyLogger.NoThrowInstance"/>.
		/// </summary>
		/// <remarks>If the logger doesn't throw when it gets a <see cref="LoggerEvent.Error"/>, the writer ignores the error and tries to
		/// write the file, but the file is probably invalid: the runtime may not be able to load or execute it, and data that couldn't
		/// be written can be missing. Tools (eg. a decompiler) may still be able to read it. The writer can still throw if it's not
		/// possible to continue.</remarks>
		public ILogger? Logger { get; set; }

		/// <summary>
		/// Gets/sets the <see cref="Metadata"/> writer logger. If this is <c>null</c>, use
		/// <see cref="Logger"/>. The remarks of <see cref="Logger"/> about errors that are ignored are also true for this logger.
		/// </summary>
		public ILogger? MetadataLogger { get; set; }

		PEHeadersOptions? peHeadersOptions;
		Cor20HeaderOptions? cor20HeaderOptions;
		MetadataOptions? metadataOptions;

		/// <summary>
		/// Gets/sets the <see cref="PEHeaders"/> options. This is never <c>null</c>.
		/// </summary>
		[AllowNull]
		public PEHeadersOptions PEHeadersOptions {
			get => peHeadersOptions ??= new PEHeadersOptions();
			set => peHeadersOptions = value;
		}

		/// <summary>
		/// Gets/sets the <see cref="ImageCor20Header"/> options. This is never <c>null</c>.
		/// </summary>
		[AllowNull]
		public Cor20HeaderOptions Cor20HeaderOptions {
			get => cor20HeaderOptions ??= new Cor20HeaderOptions();
			set => cor20HeaderOptions = value;
		}

		/// <summary>
		/// Gets/sets the <see cref="Metadata"/> options. This is never <c>null</c>.
		/// </summary>
		[AllowNull]
		public MetadataOptions MetadataOptions {
			get => metadataOptions ??= new MetadataOptions();
			set => metadataOptions = value;
		}

		/// <summary>
		/// If <c>true</c>, Win32 resources aren't written to the output
		/// </summary>
		public bool NoWin32Resources { get; set; }

		/// <summary>
		/// Gets/sets the Win32 resources. If this is <c>null</c>, use the module's
		/// Win32 resources if any.
		/// </summary>
		public Win32Resources? Win32Resources { get; set; }

		/// <summary>
		/// true to delay sign the assembly. Initialize <see cref="StrongNamePublicKey"/> to the
		/// public key to use, and don't initialize <see cref="StrongNameKey"/>. To generate the
		/// public key from your strong name key file, execute <c>sn -p mykey.snk mypublickey.snk</c>
		/// </summary>
		public bool DelaySign { get; set; }

		/// <summary>
		/// Gets/sets the strong name key. When you enhance strong name sign an assembly,
		/// this instance's HashAlgorithm must be initialized to its public key's HashAlgorithm.
		/// You should call <see cref="InitializeStrongNameSigning(ModuleDef,StrongNameKey)"/>
		/// to initialize this property if you use normal strong name signing.
		/// You should call <see cref="InitializeEnhancedStrongNameSigning(ModuleDef,StrongNameKey,StrongNamePublicKey)"/>
		/// or <see cref="InitializeEnhancedStrongNameSigning(ModuleDef,StrongNameKey,StrongNamePublicKey,StrongNameKey,StrongNamePublicKey)"/>
		/// to initialize this property if you use enhanced strong name signing.
		/// </summary>
		public StrongNameKey? StrongNameKey { get; set; }

		/// <summary>
		/// Gets/sets the new public key that should be used. If this is <c>null</c>, use
		/// the public key generated from <see cref="StrongNameKey"/>. If it is also <c>null</c>,
		/// use the module's Assembly's public key.
		/// You should call <see cref="InitializeEnhancedStrongNameSigning(ModuleDef,StrongNameKey,StrongNamePublicKey)"/>
		/// or <see cref="InitializeEnhancedStrongNameSigning(ModuleDef,StrongNameKey,StrongNamePublicKey,StrongNameKey,StrongNamePublicKey)"/>
		/// to initialize this property if you use enhanced strong name signing.
		/// </summary>
		public StrongNamePublicKey? StrongNamePublicKey { get; set; }

		/// <summary>
		/// <c>true</c> if method bodies can be shared (two or more method bodies can share the
		/// same RVA), <c>false</c> if method bodies can't be shared. Don't enable it if there
		/// must be a 1:1 relationship with method bodies and their RVAs.
		/// This is enabled by default and results in smaller files.
		/// </summary>
		public bool ShareMethodBodies { get; set; }

		/// <summary>
		/// <c>true</c> if the writer doesn't keep the method bodies that it reads. It needs all method bodies, but the module
		/// only keeps those that were used before the module was written. The others are read again when they're needed.
		/// This is enabled by default: the writer needs less memory.
		/// <br/>
		/// <br/>
		/// Set it to <c>false</c> if you use the method bodies after the module has been disposed, or if you write the same
		/// module more than once and the speed is more important than the memory usage. Also set it to <c>false</c> if you use
		/// <see cref="ModuleWriterBase.Metadata"/> after the module was written, eg. to get the token of an instruction's operand: a
		/// body that is read again can have other operand objects, and the writer doesn't know them.
		/// <br/>
		/// <br/>
		/// It's ignored, and the module keeps all method bodies, if a PDB is written (<see cref="WritePdb"/>) or if there's a
		/// <see cref="WriterEvent"/> or <see cref="MetadataOptions.MetadataHeapsAdded"/> handler.
		/// </summary>
		public bool FreeMethodBodies { get; set; } = true;

		/// <summary>
		/// <c>true</c> if the PE header CheckSum field should be updated, <c>false</c> if the
		/// CheckSum field isn't updated.
		/// </summary>
		public bool AddCheckSum { get; set; }

		/// <summary>
		/// <c>true</c> if it's a 64-bit module, <c>false</c> if it's a 32-bit or AnyCPU module.
		/// </summary>
		public bool Is64Bit {
			get {
				if (!PEHeadersOptions.Machine.HasValue)
					return false;
				return PEHeadersOptions.Machine.Value.Is64Bit();
			}
		}

		/// <summary>
		/// Gets/sets the module kind. The subsystem isn't updated if the kind is changed: if it's changed from
		/// <see cref="ModuleKind.Console"/> to <see cref="ModuleKind.Windows"/> or the other way around, also set
		/// <see cref="PEHeadersOptions.Subsystem"/> in <see cref="PEHeadersOptions"/>.
		/// </summary>
		public ModuleKind ModuleKind { get; set; }

		/// <summary>
		/// <c>true</c> if it should be written as an EXE file, <c>false</c> if it should be
		/// written as a DLL file.
		/// </summary>
		public bool IsExeFile => ModuleKind is not ModuleKind.Dll and not ModuleKind.NetModule;

		/// <summary>
		/// Set it to <c>true</c> to enable writing a PDB file. Default is <c>false</c> (a PDB file
		/// won't be written to disk). If it's <c>true</c>, <see cref="PdbFileName"/> or <see cref="PdbStream"/> must be set
		/// unless the PDB is embedded (<see cref="PdbFileKind.EmbeddedPortablePDB"/>) or the module has no debug info.
		/// </summary>
		public bool WritePdb { get; set; }

		/// <summary>
		/// PDB writer options. This property is ignored if <see cref="WritePdb"/> is false.
		/// </summary>
		public PdbWriterOptions PdbOptions { get; set; }

		/// <summary>
		/// PDB file name. If the file exists, it will be overwritten. <see cref="WritePdb"/> must be <c>true</c> or this
		/// property is ignored.
		/// <br/>
		/// <br/>
		/// There's no default name: an <see cref="InvalidOperationException"/> is thrown before anything is written if
		/// <see cref="WritePdb"/> is <c>true</c> and neither this property nor <see cref="PdbStream"/> is set, unless the PDB
		/// is embedded or the module has no debug info.
		/// </summary>
		public string? PdbFileName { get; set; }

		/// <summary>
		/// PDB file name stored in the debug directory, or null to use <see cref="PdbFileName"/>
		/// </summary>
		public string? PdbFileNameInDebugDirectory { get; set; }

		/// <summary>
		/// PDB stream. If this is initialized, then you should also set <see cref="PdbFileName"/>
		/// to the name of the PDB file since the file name must be written to the PE debug directory.
		/// <see cref="WritePdb"/> must be <c>true</c> or this property is ignored.
		/// A portable PDB is written at the stream's current position. Any data after the written PDB
		/// is removed if the stream is seekable, and the position is the end of the PDB when the module
		/// has been written.
		/// </summary>
		public Stream? PdbStream { get; set; }

		/// <summary>
		/// Gets the PDB content id (portable PDBs). The <see cref="Stream"/> argument is the PDB stream with the PDB ID zeroed out,
		/// and the 2nd <see cref="uint"/> argument is the default timestamp. The stream's position is the start of the PDB
		/// and the PDB is the last data in the stream. The PDB doesn't start at offset 0 if <see cref="PdbStream"/> wasn't at
		/// position 0 when the module was written.
		/// This property is ignored if a deterministic PDB file is created or if the PDB checksum is calculated.
		/// </summary>
		public Func<Stream, uint, ContentId>? GetPdbContentId { get; set; }

		const ChecksumAlgorithm DefaultPdbChecksumAlgorithm = ChecksumAlgorithm.SHA256;

		/// <summary>
		/// PDB checksum algorithm
		/// </summary>
		public ChecksumAlgorithm PdbChecksumAlgorithm { get; set; } = DefaultPdbChecksumAlgorithm;

		/// <summary>
		/// true if an <c>.mvid</c> section should be added to the assembly. Not used by native module writer: it updates the
		/// section if the original file has it.
		/// </summary>
		public bool AddMvidSection { get; set; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">The module</param>
		protected ModuleWriterOptionsBase(ModuleDef module) {
			ShareMethodBodies = true;
			MetadataOptions.MetadataHeaderOptions.VersionString = module.RuntimeVersion;
			var moduleKind = module.Kind;
			ModuleKind = moduleKind;
			PEHeadersOptions.Machine = module.Machine;
			PEHeadersOptions.Characteristics = module.Characteristics;
			PEHeadersOptions.DllCharacteristics = module.DllCharacteristics;
			if (moduleKind == ModuleKind.Windows)
				PEHeadersOptions.Subsystem = Subsystem.WindowsGui;
			else
				PEHeadersOptions.Subsystem = Subsystem.WindowsCui;
			PEHeadersOptions.NumberOfRvaAndSizes = 0x10;
			Cor20HeaderOptions.Flags = module.Cor20HeaderFlags;

			// These properties are read once: another thread could write to them
			if (module.Cor20HeaderRuntimeVersion is uint cor20HeaderRuntimeVersion) {
				Cor20HeaderOptions.MajorRuntimeVersion = (ushort)(cor20HeaderRuntimeVersion >> 16);
				Cor20HeaderOptions.MinorRuntimeVersion = unchecked((ushort)cor20HeaderRuntimeVersion);
			}
			else if (module.IsClr1x) {
				Cor20HeaderOptions.MajorRuntimeVersion = 2;
				Cor20HeaderOptions.MinorRuntimeVersion = 0;
			}
			else {
				Cor20HeaderOptions.MajorRuntimeVersion = 2;
				Cor20HeaderOptions.MinorRuntimeVersion = 5;
			}

			if (module.TablesHeaderVersion is ushort tablesHeaderVersion) {
				MetadataOptions.TablesHeapOptions.MajorVersion = (byte)(tablesHeaderVersion >> 8);
				MetadataOptions.TablesHeapOptions.MinorVersion = unchecked((byte)tablesHeaderVersion);
			}
			else if (module.IsClr1x) {
				// Generics aren't supported
				MetadataOptions.TablesHeapOptions.MajorVersion = 1;
				MetadataOptions.TablesHeapOptions.MinorVersion = 0;
			}
			else {
				// Generics are supported
				MetadataOptions.TablesHeapOptions.MajorVersion = 2;
				MetadataOptions.TablesHeapOptions.MinorVersion = 0;
			}

			// Some tools crash if #GUID is missing so always create it by default
			MetadataOptions.Flags |= MetadataFlags.AlwaysCreateGuidHeap;

			var modDefMD = module as ModuleDefMD;
			if (modDefMD is not null) {
				var ntHeaders = modDefMD.Metadata.PEImage.ImageNTHeaders;
				PEHeadersOptions.TimeDateStamp = ntHeaders.FileHeader.TimeDateStamp;
				PEHeadersOptions.MajorLinkerVersion = ntHeaders.OptionalHeader.MajorLinkerVersion;
				PEHeadersOptions.MinorLinkerVersion = ntHeaders.OptionalHeader.MinorLinkerVersion;
				PEHeadersOptions.ImageBase = ntHeaders.OptionalHeader.ImageBase;
				PEHeadersOptions.MajorOperatingSystemVersion = ntHeaders.OptionalHeader.MajorOperatingSystemVersion;
				PEHeadersOptions.MinorOperatingSystemVersion = ntHeaders.OptionalHeader.MinorOperatingSystemVersion;
				PEHeadersOptions.MajorImageVersion = ntHeaders.OptionalHeader.MajorImageVersion;
				PEHeadersOptions.MinorImageVersion = ntHeaders.OptionalHeader.MinorImageVersion;
				PEHeadersOptions.MajorSubsystemVersion = ntHeaders.OptionalHeader.MajorSubsystemVersion;
				PEHeadersOptions.MinorSubsystemVersion = ntHeaders.OptionalHeader.MinorSubsystemVersion;
				PEHeadersOptions.Win32VersionValue = ntHeaders.OptionalHeader.Win32VersionValue;
				// The module kind only knows the GUI and CUI subsystems of an EXE file
				if (moduleKind == modDefMD.GetKind())
					PEHeadersOptions.Subsystem = ntHeaders.OptionalHeader.Subsystem;
				// Eg. changed with editbin /STACK. Don't set a default size, it's not the same in 32-bit and 64-bit files.
				bool is64BitFile = ntHeaders.OptionalHeader is ImageOptionalHeader64;
				if (ntHeaders.OptionalHeader.SizeOfStackReserve != PEHeaders.GetDefaultSizeOfStackReserve(is64BitFile))
					PEHeadersOptions.SizeOfStackReserve = ntHeaders.OptionalHeader.SizeOfStackReserve;
				if (ntHeaders.OptionalHeader.SizeOfStackCommit != PEHeaders.GetDefaultSizeOfStackCommit(is64BitFile))
					PEHeadersOptions.SizeOfStackCommit = ntHeaders.OptionalHeader.SizeOfStackCommit;
				if (ntHeaders.OptionalHeader.SizeOfHeapReserve != PEHeaders.DefaultSizeOfHeapReserve)
					PEHeadersOptions.SizeOfHeapReserve = ntHeaders.OptionalHeader.SizeOfHeapReserve;
				if (ntHeaders.OptionalHeader.SizeOfHeapCommit != PEHeaders.GetDefaultSizeOfHeapCommit(is64BitFile))
					PEHeadersOptions.SizeOfHeapCommit = ntHeaders.OptionalHeader.SizeOfHeapCommit;
				AddCheckSum = ntHeaders.OptionalHeader.CheckSum != 0;
				AddMvidSection = HasMvidSection(modDefMD.Metadata.PEImage.ImageSectionHeaders);
				if (HasDebugDirectoryEntry(modDefMD.Metadata.PEImage.ImageDebugDirectories, ImageDebugType.Reproducible))
					PdbOptions |= PdbWriterOptions.Deterministic;
				if (HasDebugDirectoryEntry(modDefMD.Metadata.PEImage.ImageDebugDirectories, ImageDebugType.PdbChecksum))
					PdbOptions |= PdbWriterOptions.PdbChecksum;
				if (TryGetPdbChecksumAlgorithm(modDefMD.Metadata.PEImage, modDefMD.Metadata.PEImage.ImageDebugDirectories, out var pdbChecksumAlgorithm))
					PdbChecksumAlgorithm = pdbChecksumAlgorithm;
				MetadataOptions.TablesHeapOptions.Log2Rid = modDefMD.TablesStream.Log2Rid;
			}

			if (Is64Bit) {
				PEHeadersOptions.Characteristics &= ~Characteristics.Bit32Machine;
				PEHeadersOptions.Characteristics |= Characteristics.LargeAddressAware;
			}
			else if (modDefMD is null)
				PEHeadersOptions.Characteristics |= Characteristics.Bit32Machine;
		}

		static bool HasMvidSection(IList<ImageSectionHeader> sections) {
			int count = sections.Count;
			for (int i = 0; i < count; i++) {
				if (IsMvidSection(sections[i]))
					return true;
			}
			return false;
		}

		internal static bool IsMvidSection(ImageSectionHeader section) {
			if (section.VirtualSize != 16)
				return false;
			var name = section.Name;
			// Roslyn ignores the last 2 bytes
			return name[0] == '.' && name[1] == 'm' && name[2] == 'v' && name[3] == 'i' && name[4] == 'd' && name[5] == 0;
		}

		static bool HasDebugDirectoryEntry(IList<ImageDebugDirectory> debugDirs, ImageDebugType type) {
			int count = debugDirs.Count;
			for (int i = 0; i < count; i++) {
				if (debugDirs[i].Type == type)
					return true;
			}
			return false;
		}

		static bool TryGetPdbChecksumAlgorithm(IPEImage peImage, IList<ImageDebugDirectory> debugDirs, out ChecksumAlgorithm pdbChecksumAlgorithm) {
			int count = debugDirs.Count;
			for (int i = 0; i < count; i++) {
				var dir = debugDirs[i];
				if (dir.Type == ImageDebugType.PdbChecksum && dir.SizeOfData <= Hasher.MaxPdbChecksumEntrySize) {
					var reader = new Pdb.PdbReaderContext(peImage, 0).CreateReader(dir, a => TryGetPdbChecksumAlgorithm(ref a, out _));
					if (TryGetPdbChecksumAlgorithm(ref reader, out pdbChecksumAlgorithm))
						return true;
				}
			}

			pdbChecksumAlgorithm = DefaultPdbChecksumAlgorithm;
			return false;
		}

		static bool TryGetPdbChecksumAlgorithm(ref DataReader reader, out ChecksumAlgorithm pdbChecksumAlgorithm) {
			try {
				var checksumName = reader.TryReadZeroTerminatedUtf8String();
				if (Hasher.TryGetChecksumAlgorithm(checksumName, out pdbChecksumAlgorithm, out int checksumSize) && (uint)checksumSize == reader.BytesLeft)
					return true;
			}
			catch (Exception ex) when (ex is IOException or ArgumentException) {
			}

			pdbChecksumAlgorithm = DefaultPdbChecksumAlgorithm;
			return false;
		}

		/// <summary>
		/// Initializes <see cref="StrongNameKey"/> and <see cref="StrongNamePublicKey"/>
		/// for normal strong name signing.
		/// </summary>
		/// <param name="module">Module</param>
		/// <param name="signatureKey">Signature strong name key pair</param>
		public void InitializeStrongNameSigning(ModuleDef module, StrongNameKey? signatureKey) {
			StrongNameKey = signatureKey;
			StrongNamePublicKey = null;
			module.Assembly?.CustomAttributes.RemoveAll("System.Reflection.AssemblySignatureKeyAttribute");
		}

		/// <summary>
		/// Initializes <see cref="StrongNameKey"/> and <see cref="StrongNamePublicKey"/>
		/// for enhanced strong name signing (without key migration). See
		/// http://msdn.microsoft.com/en-us/library/hh415055.aspx
		/// </summary>
		/// <param name="module">Module</param>
		/// <param name="signatureKey">Signature strong name key pair</param>
		/// <param name="signaturePubKey">Signature public key</param>
		public void InitializeEnhancedStrongNameSigning(ModuleDef module, StrongNameKey signatureKey, StrongNamePublicKey signaturePubKey) {
			InitializeStrongNameSigning(module, signatureKey);
			StrongNameKey = StrongNameKey!.WithHashAlgorithm(signaturePubKey.HashAlgorithm);
		}

		/// <summary>
		/// Initializes <see cref="StrongNameKey"/> and <see cref="StrongNamePublicKey"/>
		/// for enhanced strong name signing (with key migration). See
		/// http://msdn.microsoft.com/en-us/library/hh415055.aspx
		/// </summary>
		/// <param name="module">Module</param>
		/// <param name="signatureKey">Signature strong name key pair</param>
		/// <param name="signaturePubKey">Signature public key</param>
		/// <param name="identityKey">Identity strong name key pair</param>
		/// <param name="identityPubKey">Identity public key</param>
		public void InitializeEnhancedStrongNameSigning(ModuleDef module, StrongNameKey signatureKey, StrongNamePublicKey signaturePubKey, StrongNameKey identityKey, StrongNamePublicKey identityPubKey) {
			StrongNameKey = signatureKey.WithHashAlgorithm(signaturePubKey.HashAlgorithm);
			StrongNamePublicKey = identityPubKey;
			module.Assembly?.CreateAssemblySignatureKeyAttribute(identityPubKey, identityKey, signaturePubKey);
		}
	}

	/// <summary>
	/// Module writer base class
	/// </summary>
	public abstract class ModuleWriterBase : ILogger {
		/// <summary>Default alignment of all constants</summary>
		protected internal const uint DEFAULT_CONSTANTS_ALIGNMENT = 8;
		/// <summary>Default alignment of all method bodies</summary>
		protected const uint DEFAULT_METHODBODIES_ALIGNMENT = 4;
		/// <summary>Default alignment of all .NET resources</summary>
		protected const uint DEFAULT_NETRESOURCES_ALIGNMENT = 4;
		/// <summary>Default alignment of the .NET metadata</summary>
		protected const uint DEFAULT_METADATA_ALIGNMENT = 4;
		/// <summary>Default Win32 resources alignment</summary>
		protected internal const uint DEFAULT_WIN32_RESOURCES_ALIGNMENT = Win32ResourcesChunk.DefaultAlignment;
		/// <summary>Default strong name signature alignment</summary>
		protected const uint DEFAULT_STRONGNAMESIG_ALIGNMENT = 4;
		/// <summary>Default COR20 header alignment</summary>
		protected const uint DEFAULT_COR20HEADER_ALIGNMENT = 4;

		/// <summary>See <see cref="DestinationStream"/></summary>
		protected Stream destStream = null!;
		/// <summary>See <see cref="Constants"/></summary>
		protected UniqueChunkList<ByteArrayChunk> constants = null!;
		/// <summary>See <see cref="MethodBodies"/></summary>
		protected MethodBodyChunks methodBodies = null!;
		/// <summary>See <see cref="NetResources"/></summary>
		protected NetResources netResources = null!;
		/// <summary>See <see cref="Metadata"/></summary>
		protected Metadata metadata = null!;
		/// <summary>See <see cref="Win32Resources"/></summary>
		protected Win32ResourcesChunk? win32Resources;
		/// <summary>Offset where the module is written. Usually 0.</summary>
		protected long destStreamBaseOffset;
		// The stream passed to Write(). destStream is a MemoryStream if this stream can't be read or seeked.
		Stream? userDestStream;
		/// <summary>Debug directory</summary>
		protected DebugDirectory? debugDirectory;

		string? createdPdbFileName;

		/// <summary>
		/// Strong name signature
		/// </summary>
		protected StrongNameSignature? strongNameSignature;

		/// <summary>
		/// Returns the module writer options
		/// </summary>
		public abstract ModuleWriterOptionsBase TheOptions { get; }

		/// <summary>
		/// Gets the destination stream. If the user's stream can't seek, or if it can't be read and the file is deterministic,
		/// gets a checksum or is signed, this is a temporary <see cref="MemoryStream"/> until the file has been written, and
		/// the user's stream after it has been written (<see cref="ModuleWriterEvent.End"/>).
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public Stream DestinationStream => ModuleWriterBase.ThrowIfNotCreated(destStream, nameof(DestinationStream));

		/// <summary>
		/// Gets the constants
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public UniqueChunkList<ByteArrayChunk> Constants => ModuleWriterBase.ThrowIfNotCreated(constants, nameof(Constants));

		/// <summary>
		/// Gets the method bodies
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public MethodBodyChunks MethodBodies => ModuleWriterBase.ThrowIfNotCreated(methodBodies, nameof(MethodBodies));

		/// <summary>
		/// Gets the .NET resources
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public NetResources NetResources => ModuleWriterBase.ThrowIfNotCreated(netResources, nameof(NetResources));

		/// <summary>
		/// Gets the .NET metadata
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public Metadata Metadata => ModuleWriterBase.ThrowIfNotCreated(metadata, nameof(Metadata));

		/// <summary>
		/// Gets the Win32 resources or <c>null</c> if there's none
		/// </summary>
		public Win32ResourcesChunk? Win32Resources => win32Resources;

		/// <summary>
		/// Gets the strong name signature or <c>null</c> if there's none
		/// </summary>
		public StrongNameSignature? StrongNameSignature => strongNameSignature;

		/// <summary>
		/// Gets all <see cref="PESection"/>s. The reloc section must be the last section, so use <see cref="AddSection(PESection)"/> if you need to append a section
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public abstract List<PESection> Sections { get; }

		/// <summary>
		/// Adds <paramref name="section"/> to the sections list, but before the reloc section which must be last
		/// </summary>
		/// <param name="section">New section to add to the list</param>
		/// <exception cref="InvalidOperationException">The sections haven't been created yet</exception>
		public virtual void AddSection(PESection section) => Sections.Add(section);

		/// <summary>
		/// Gets the <c>.text</c> section
		/// </summary>
		/// <exception cref="InvalidOperationException"><see cref="ModuleWriterBase.Write(System.IO.Stream)"/> hasn't been called successfully yet. In a <see cref="ModuleWriterOptionsBase.WriterEvent"/> handler, it throws until the writer has created it.</exception>
		public abstract PESection TextSection { get; }

		/// <summary>
		/// Gets the <c>.rsrc</c> section or <c>null</c> if there's none
		/// </summary>
		public abstract PESection? RsrcSection { get; }

		/// <summary>
		/// Gets the debug directory or <c>null</c> if there's none
		/// </summary>
		public DebugDirectory? DebugDirectory => debugDirectory;

		/// <summary>
		/// <c>true</c> if <c>this</c> is a <see cref="NativeModuleWriter"/>, <c>false</c> if
		/// <c>this</c> is a <see cref="ModuleWriter"/>.
		/// </summary>
		public bool IsNativeWriter => this is NativeModuleWriter;

		/// <summary>
		/// null if we're not writing a PDB
		/// </summary>
		PdbState? pdbState;

		/// <summary>
		/// Writes the module to a file
		/// </summary>
		/// <param name="fileName">File name. The file will be truncated if it exists.</param>
		/// <exception cref="IOException">The module was memory mapped from <paramref name="fileName"/></exception>
		/// <exception cref="InvalidOperationException">This writer has already been used to write the module, or
		/// <see cref="ModuleWriterOptionsBase.WritePdb"/> is <c>true</c> and there's no PDB file name or stream (see
		/// <see cref="ModuleWriterOptionsBase.PdbFileName"/>)</exception>
		public void Write(string fileName) {
			// A second write throws before the file is truncated. The writer is only used up once the file is
			// opened, so it can still write to another file if this one can't be written (eg. it's memory mapped).
			ThrowIfWritten();
			ThrowIfNoPdbFileNameOrStream();
			ThrowIfModuleIsMemoryMappedFrom(fileName);
			using var dest = new FileStream(fileName, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
			SetWritten();
			dest.SetLength(0);
			try {
				WriteCore(dest);
			}
			catch {
				// Writing failed. Delete the file since it's useless.
				dest.Close();
				DeleteFileNoThrow(fileName);
				throw;
			}
		}

		/// <summary>
		/// Throws if <paramref name="fileName"/> is memory mapped, eg. the module was loaded from it, or a type or resource
		/// that was moved to the module is from a module that was loaded from it. The file is truncated before it's
		/// written, and reading the mapped memory after that (this thread or any other thread reading any module) crashes
		/// the process (Unix: SIGBUS), or the truncation fails (Windows).
		/// </summary>
		static void ThrowIfModuleIsMemoryMappedFrom(string fileName) {
			var mappedFileNames = MemoryMappedDataReaderFactory.GetMappedFilenames();
			if (mappedFileNames.Count == 0)
				return;
			var fullName = TryGetFullPathOfExistingFile(fileName);
			// If it doesn't exist, it's not truncated (eg. the mapped file was deleted or renamed)
			if (fullName is null)
				return;
			foreach (var mappedFileName in mappedFileNames) {
				if (IsSameFile(mappedFileName, fullName))
					throw new IOException($"Can't overwrite {fileName} since it's memory mapped: a module that was loaded from that file is still used. Load the module from a byte[] or write it to another file.");
			}
		}

		static string? TryGetFullPathOfExistingFile(string fileName) {
			if (String2.IsNullOrEmpty(fileName))
				return null;
			try {
				fileName = GetFullPathOfFile(fileName);
				return File2.Exists(fileName) ? fileName : null;
			}
			catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException) {
				return null;
			}
		}

		static bool IsSameFile(string mappedFileName, string fullName) {
			try {
				// If the names only differ in case, it's the same file if the file system is case insensitive,
				// or it's another file in a case sensitive file system. Assume it's the same file since the
				// other case requires two files whose names only differ in case.
				return StringComparer.OrdinalIgnoreCase.Equals(GetFullPathOfFile(mappedFileName), fullName);
			}
			catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException) {
				return false;
			}
		}

		static string GetFullPathOfFile(string fileName) {
			fileName = Path.GetFullPath(fileName);
			// Unix: every symbolic link in the path, also a link to one of its directories (.NET has no method
			// that does it: File.ResolveLinkTarget() only resolves a link to the file itself). On Windows,
			// truncating the mapped file fails, but on Unix the process would crash.
			if (Path.DirectorySeparatorChar == '/' && RegularFile.GetRealPath(fileName) is string realPath)
				return realPath;
#if NET6_0_OR_GREATER
			// Resolve a symbolic link to the file
			try {
				if (File.ResolveLinkTarget(fileName, returnFinalTarget: true) is FileSystemInfo target)
					fileName = Path.GetFullPath(target.FullName);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			}
#endif
			return fileName;
		}

		static void DeleteFileNoThrow(string? fileName) {
			if (String2.IsNullOrEmpty(fileName))
				return;
			try {
				File.Delete(fileName);
			}
			catch {
			}
		}

		/// <summary>
		/// Writes the module to a <see cref="Stream"/>
		/// </summary>
		/// <param name="dest">Destination stream</param>
		/// <exception cref="InvalidOperationException">This writer has already been used to write the module, or
		/// <see cref="ModuleWriterOptionsBase.WritePdb"/> is <c>true</c> and there's no PDB file name or stream (see
		/// <see cref="ModuleWriterOptionsBase.PdbFileName"/>)</exception>
		public void Write(Stream dest) {
			ThrowIfWritten();
			ThrowIfNoPdbFileNameOrStream();
			SetWritten();
			WriteCore(dest);
		}

		// dnlib doesn't guess the name of a PDB file, it could overwrite a file that the user wants to keep. It's always an
		// exception: a logger could ignore an error. It's checked before the module's file is opened (and truncated).
		void ThrowIfNoPdbFileNameOrStream() {
			if (TheOptions.WritePdb && Module.PdbState is { PdbFileKind: PdbFileKind.PortablePDB or PdbFileKind.WindowsPDB } &&
				TheOptions.PdbStream is null && String2.IsNullOrEmpty(TheOptions.PdbFileName))
				throw new InvalidOperationException("WritePdb is true but there's no PDB file name or stream. Set PdbFileName or PdbStream.");
		}

		/// <summary>
		/// A writer writes the module once. The chunks and other state of a write aren't reset, so create a new
		/// writer to write the module again. A write that failed counts too.
		/// </summary>
		void SetWritten() {
			if (Interlocked.Exchange(ref written, 1) != 0)
				ThrowWritten();
		}

		void ThrowIfWritten() {
			if (Interlocked.CompareExchange(ref written, 0, 0) != 0)
				ThrowWritten();
		}

		[DoesNotReturn]
		static void ThrowWritten() =>
			throw new InvalidOperationException("This writer has already been used to write the module. Create a new writer to write it again.");
		int written;

		/// <summary>
		/// <c>true</c> if the derived class reads data that it has written to <see cref="destStream"/>
		/// </summary>
		private protected virtual bool ReadsWrittenFile => false;

		void WriteCore(Stream dest) {
			pdbState = TheOptions.WritePdb && Module.PdbState is not null ? Module.PdbState : null;
			if (TheOptions.DelaySign) {
				if (TheOptions.StrongNamePublicKey is null)
					Error("Options.StrongNamePublicKey must be initialized when delay signing the assembly");
				if (TheOptions.StrongNameKey is not null)
					Error("Options.StrongNameKey must be null when delay signing the assembly");
			}

			// The writer seeks, and it reads the written file if it's deterministic, gets a checksum or is signed. If the
			// user's stream can't do that, write the file to memory first. Don't do it if it's not needed: the file can be
			// too big for a MemoryStream.
			userDestStream = dest;
			bool isRead = ReadsWrittenFile || TheOptions.AddCheckSum || TheOptions.StrongNameKey is not null ||
				(TheOptions.PdbOptions & PdbWriterOptions.Deterministic) != 0;
			bool isBuffered = !dest.CanSeek || (isRead && !dest.CanRead);
			destStream = isBuffered ? new MemoryStream() : dest;
			destStreamBaseOffset = destStream.Position;
			try {
				OnWriterEvent(ModuleWriterEvent.Begin);
				var imageLength = WriteImpl();
				destStream.Position = destStreamBaseOffset + imageLength;
				if (isBuffered) {
					((MemoryStream)destStream).WriteTo(dest);
					destStream = dest;
					destStreamBaseOffset = dest.CanSeek ? dest.Position - imageLength : 0;
				}
				OnWriterEvent(ModuleWriterEvent.End);
			}
			catch {
				// The PDB was created for this module so it's useless if writing the module failed
				DeleteFileNoThrow(createdPdbFileName);
				throw;
			}
		}

		/// <summary>
		/// Returns the module that is written
		/// </summary>
		public abstract ModuleDef Module { get; }

		/// <summary>
		/// Writes the module to <see cref="destStream"/>. Event listeners and
		/// <see cref="destStream"/> have been initialized when this method is called.
		/// </summary>
		/// <returns>Number of bytes written</returns>
		protected abstract long WriteImpl();

		/// <summary>
		/// <c>false</c> if it's a module of an assembly but not its manifest module. It has no <c>Assembly</c> row so
		/// it has no strong name signature, only the manifest module is signed.
		/// </summary>
		internal bool CanHaveStrongNameSignature => Module.Assembly is null || Module.IsManifestModule;

		/// <summary>
		/// Updates the <see cref="ComImageFlags.StrongNameSigned"/> bit. It's only set if the assembly
		/// is signed (<see cref="ModuleWriterOptionsBase.StrongNameKey"/>) and cleared if it's delay
		/// signed. Otherwise the flags aren't changed, eg. if the assembly has a public key but
		/// isn't signed, the bit isn't set since the signature would be all zeros.
		/// The key takes precedence over <see cref="ModuleWriterOptionsBase.DelaySign"/> since the
		/// assembly is signed if there's a key (it's an error but the logger can ignore it).
		/// It's also cleared if it's not the manifest module of its assembly since it's never signed.
		/// The options aren't updated since they can be used to write the module again.
		/// </summary>
		/// <param name="flags">Flags</param>
		/// <returns></returns>
		protected ComImageFlags UpdateStrongNameSignedFlag(ComImageFlags flags) {
			if (!CanHaveStrongNameSignature)
				return flags & ~ComImageFlags.StrongNameSigned;
			if (TheOptions.StrongNameKey is not null)
				return flags | ComImageFlags.StrongNameSigned;
			if (TheOptions.DelaySign)
				return flags & ~ComImageFlags.StrongNameSigned;
			return flags;
		}

		/// <summary>
		/// Creates the strong name signature if the module has one of the strong name flags
		/// set or wants to sign the assembly. Only the manifest module of an assembly has a signature.
		/// </summary>
		protected void CreateStrongNameSignature() {
			if (!CanHaveStrongNameSignature)
				return;
			// The key is checked first since the assembly is signed if there's a key, even if DelaySign is true
			if (TheOptions.StrongNameKey is not null)
				strongNameSignature = new StrongNameSignature(TheOptions.StrongNameKey.SignatureSize);
			// StrongNamePublicKey is the new public key of the assembly even if it isn't delay signed
			else if (TheOptions.StrongNamePublicKey is not null && (TheOptions.DelaySign || Module.Assembly is not null))
				strongNameSignature = new StrongNameSignature(GetEmptySignatureSize(TheOptions.StrongNamePublicKey.CreatePublicKey()));
			else if (Module.Assembly is not null && !Module.Assembly.PublicKey.IsNullOrEmpty)
				strongNameSignature = new StrongNameSignature(GetEmptySignatureSize(Module.Assembly.PublicKey.Data));
			else if (((TheOptions.Cor20HeaderOptions.Flags ?? Module.Cor20HeaderFlags) & ComImageFlags.StrongNameSigned) != 0)
				strongNameSignature = new StrongNameSignature(0x80);
		}

		// Gets the size of a signature that is created later, eg. by sn.exe
		int GetEmptySignatureSize(byte[] publicKey) {
			int len = GetSignatureKeySize();
			if (len <= 0)
				len = publicKey.Length - 0x20;
			return len > 0 ? len : 0x80;
		}

		// If the assembly's key was migrated, the file is signed with the key in this attribute, not with the assembly's key.
		// The new key is usually bigger. Returns 0 if there's no attribute or if its key is invalid.
		int GetSignatureKeySize() {
			var attribute = Module.Assembly?.CustomAttributes.Find("System.Reflection.AssemblySignatureKeyAttribute");
			if (attribute is null || attribute.ConstructorArguments.Count == 0)
				return 0;
			var hexKey = attribute.ConstructorArguments[0].Value switch {
				UTF8String utf8 => UTF8String.ToSystemString(utf8),
				string str => str,
				_ => null,
			};
			if (hexKey is null || Utils.ParseBytes(hexKey) is not byte[] key)
				return 0;
			try {
				return new StrongNamePublicKey(key).Modulus.Length;
			}
			catch (InvalidKeyException) {
				return 0;
			}
		}

		/// <summary>
		/// Creates the .NET metadata chunks (constants, method bodies, .NET resources,
		/// the metadata, and Win32 resources)
		/// </summary>
		/// <param name="module"></param>
		protected void CreateMetadataChunks(ModuleDef module) {
			constants = new UniqueChunkList<ByteArrayChunk>();
			methodBodies = new MethodBodyChunks(TheOptions.ShareMethodBodies);
			netResources = new NetResources(DEFAULT_NETRESOURCES_ALIGNMENT);

			DebugMetadataKind debugKind;
			if (pdbState is not null && (pdbState.PdbFileKind == PdbFileKind.PortablePDB || pdbState.PdbFileKind == PdbFileKind.EmbeddedPortablePDB))
				debugKind = DebugMetadataKind.Standalone;
			else
				debugKind = DebugMetadataKind.None;
			metadata = Metadata.Create(module, constants, methodBodies, netResources, TheOptions.MetadataOptions, debugKind);
			// An event handler can use the bodies and get the tokens of their operands. The operands must be the objects that were written.
			metadata.FreeMethodBodies = TheOptions.FreeMethodBodies && pdbState is null && !TheOptions.HasWriterEventHandler &&
				!TheOptions.MetadataOptions.HasUserMetadataHeapsAddedHandler;
			metadata.Logger = TheOptions.MetadataLogger ?? this;
			metadata.MetadataEvent += Metadata_MetadataEvent;
			metadata.ProgressUpdated += Metadata_ProgressUpdated;

			// StrongNamePublicKey is used if the user wants to override the assembly's
			// public key or when enhanced strong naming the assembly.
			var pk = TheOptions.StrongNamePublicKey;
			if (pk is not null)
				metadata.AssemblyPublicKey = pk.CreatePublicKey();
			else if (TheOptions.StrongNameKey is not null)
				metadata.AssemblyPublicKey = TheOptions.StrongNameKey.PublicKey;

			var w32Resources = GetWin32Resources();
			if (w32Resources is not null)
				win32Resources = new(w32Resources) { ErrorHandler = message => Error("{0}", message), WarningHandler = message => Warning("{0}", message) };
		}

		/// <summary>
		/// Gets the Win32 resources that should be written to the new image or <c>null</c> if none
		/// </summary>
		protected abstract Win32Resources? GetWin32Resources();

		/// <summary>
		/// Calculates <see cref="RVA"/> and <see cref="FileOffset"/> of all <see cref="IChunk"/>s
		/// </summary>
		/// <param name="chunks">All chunks</param>
		/// <param name="offset">Starting file offset</param>
		/// <param name="rva">Starting RVA</param>
		/// <param name="fileAlignment">File alignment</param>
		/// <param name="sectionAlignment">Section alignment</param>
		protected void CalculateRvasAndFileOffsets(List<IChunk> chunks, FileOffset offset, RVA rva, uint fileAlignment, uint sectionAlignment) =>
			CalculateRvasAndFileOffsets(chunks, offset, rva, fileAlignment, sectionAlignment, null, null);

		/// <summary>
		/// Calculates <see cref="RVA"/> and <see cref="FileOffset"/> of all <see cref="IChunk"/>s
		/// </summary>
		/// <param name="chunks">All chunks</param>
		/// <param name="offset">Starting file offset</param>
		/// <param name="rva">Starting RVA</param>
		/// <param name="fileAlignment">File alignment</param>
		/// <param name="sectionAlignment">Section alignment</param>
		/// <param name="getRequiredRva">Returns the RVA a chunk must have or null. If the next free
		/// RVA (the highest end of the previous chunks) is smaller, there's a gap before the chunk. If
		/// it's bigger, <paramref name="overlaps"/> decides.</param>
		/// <param name="overlaps">Called with the chunk, its required RVA and the next free RVA if the
		/// required RVA is less than the next free RVA. If it returns true, the chunk gets the required RVA
		/// (it overlaps a previous chunk in memory), else it gets the next free RVA.</param>
		internal void CalculateRvasAndFileOffsets(List<IChunk> chunks, FileOffset offset, RVA rva, uint fileAlignment, uint sectionAlignment, Func<IChunk, RVA?>? getRequiredRva, Func<IChunk, RVA, RVA, bool>? overlaps) {
			int count = chunks.Count;
			// The chunks are aligned by RVA (see ChunkListBase.SetOffset()), so the alignment can be bigger than the
			// file alignment
			var maxAlignment = sectionAlignment;
			// The highest end of the chunks so far. A chunk with a required RVA can be before the end of the
			// previous chunk, so the next chunk can overlap any chunk before it.
			var nextFreeRva = rva;
			for (int i = 0; i < count; i++) {
				var chunk = chunks[i];
				// We don't need to align to result of CalculateAlignment as all the chunks in `chunks` either
				// don't need a specific alignment or align themselves.
				var alignment = chunk.CalculateAlignment();
				if (alignment > maxAlignment)
					Error("Chunk alignment is too big. Chunk: {0}, alignment: {1:X4}", chunk, alignment);

				if (getRequiredRva?.Invoke(chunk) is RVA requiredRva) {
					if (requiredRva >= nextFreeRva || (overlaps is not null && overlaps(chunk, requiredRva, nextFreeRva)))
						rva = requiredRva;
					else
						rva = nextFreeRva;
				}
				chunk.SetOffset(offset, rva);
				// If it has zero size, it's not present in the file (eg. a section that wasn't needed)
				if (chunk.GetVirtualSize() != 0) {
					offset = OffsetUtils.AlignUp(OffsetUtils.Add(offset, chunk.GetFileLength()), fileAlignment);
					rva = OffsetUtils.AlignUp(OffsetUtils.Add(rva, chunk.GetVirtualSize()), sectionAlignment);
				}
				if (rva > nextFreeRva)
					nextFreeRva = rva;
			}
		}

		/// <summary>
		/// Writes all chunks to <paramref name="writer"/>
		/// </summary>
		/// <param name="writer">The writer</param>
		/// <param name="chunks">All chunks</param>
		/// <param name="offset">File offset of first chunk</param>
		/// <param name="fileAlignment">File alignment</param>
		protected void WriteChunks(DataWriter writer, List<IChunk> chunks, FileOffset offset, uint fileAlignment) {
			int count = chunks.Count;
			for (int i = 0; i < count; i++) {
				var chunk = chunks[i];
				chunk.VerifyWriteTo(writer);
				// If it has zero size, it's not present in the file (eg. a section that wasn't needed)
				if (chunk.GetVirtualSize() != 0) {
					offset += chunk.GetFileLength();
					var newOffset = offset.AlignUp(fileAlignment);
					writer.WriteZeros((int)(newOffset - offset));
					offset = newOffset;
				}
			}
		}

		/// <summary>
		/// Strong name sign the assembly
		/// </summary>
		/// <param name="snSigOffset">Strong name signature offset</param>
		protected void StrongNameSign(long snSigOffset) {
			var snSigner = new StrongNameSigner(destStream, destStreamBaseOffset);
			snSigner.WriteSignature(TheOptions.StrongNameKey!, snSigOffset);
		}

		bool CanWritePdb() => pdbState is not null;

		internal static T ThrowIfNotCreated<T>(T? value, string name) where T : class {
			if (value is null)
				ThrowNotCreated(name);
			return value;
		}

		[DoesNotReturn]
		static void ThrowNotCreated(string name) =>
			throw new InvalidOperationException($"{name} isn't available until Write() has created it");

		/// <summary>
		/// Creates the debug directory if a PDB file should be written or if the file is deterministic
		/// </summary>
		protected void CreateDebugDirectory() {
			// A deterministic file always has a Reproducible entry, even if there's no PDB file
			if (CanWritePdb() || (TheOptions.PdbOptions & PdbWriterOptions.Deterministic) != 0)
				debugDirectory = new DebugDirectory();
		}

		/// <summary>
		/// Write the PDB file. The caller should send the PDB events before and after calling this
		/// method.
		/// </summary>
		protected void WritePdbFile() {
			if (!CanWritePdb()) {
				if ((TheOptions.PdbOptions & PdbWriterOptions.Deterministic) != 0 && debugDirectory is not null)
					AddReproduciblePdbDebugDirectoryEntry();
				return;
			}
			if (debugDirectory is null)
				throw new InvalidOperationException("debugDirectory is null but WritePdb is true");

			if (pdbState is null) {
				Error("TheOptions.WritePdb is true but module has no PdbState");
				return;
			}

			switch (pdbState.PdbFileKind) {
			case PdbFileKind.WindowsPDB:
			case PdbFileKind.PortablePDB:
			case PdbFileKind.EmbeddedPortablePDB:
				break;
			default:
				Error("Invalid PDB file kind {0}", pdbState.PdbFileKind);
				return;
			}

			if (!TryGetPdbFileNames(pdbState.PdbFileKind, out var fileToCreate, out var codeViewName)) {
				// The error has been logged and ignored. Same as not writing a PDB.
				if ((TheOptions.PdbOptions & PdbWriterOptions.Deterministic) != 0)
					AddReproduciblePdbDebugDirectoryEntry();
				return;
			}

			try {
				switch (pdbState.PdbFileKind) {
				case PdbFileKind.WindowsPDB:
					WriteWindowsPdb(pdbState, fileToCreate, codeViewName);
					break;

				case PdbFileKind.PortablePDB:
					WritePortablePdb(pdbState, false, fileToCreate, codeViewName);
					break;

				case PdbFileKind.EmbeddedPortablePDB:
					WritePortablePdb(pdbState, true, null, codeViewName);
					break;

				default:
					throw new InvalidOperationException();
				}
			}
			catch {
				DeleteFileNoThrow(createdPdbFileName);
				throw;
			}
		}

		/// <summary>
		/// Gets the PDB file names before anything is created. Returns false (after logging an error) if a
		/// name is needed but it can't be guessed. Then no PDB is written.
		/// </summary>
		/// <param name="kind">PDB kind</param>
		/// <param name="fileToCreate">The PDB file to create or null if <see cref="ModuleWriterOptionsBase.PdbStream"/>
		/// is used or if the PDB is embedded</param>
		/// <param name="codeViewName">Name stored in the CodeView debug directory entry</param>
		bool TryGetPdbFileNames(PdbFileKind kind, out string? fileToCreate, out string codeViewName) {
			fileToCreate = null;
			codeViewName = string.Empty;
			if (kind == PdbFileKind.EmbeddedPortablePDB) {
				// No file is created and the PDB is found anyway, so the name isn't required
				codeViewName = TheOptions.PdbFileNameInDebugDirectory ??
					GetFileName(NullIfEmpty(TheOptions.PdbFileName) ?? TryGetDefaultPdbFileName() ?? string.Empty);
				return true;
			}

			string? name;
			if (TheOptions.PdbStream is not null) {
				// The name is only stored in the CodeView entry
				name = TheOptions.PdbFileNameInDebugDirectory ?? NullIfEmpty(TheOptions.PdbFileName) ??
					GetStreamName(TheOptions.PdbStream) ?? TryGetDefaultPdbFileName();
			}
			else {
				// WriterEvent handlers can change the options, so it's checked again
				ThrowIfNoPdbFileNameOrStream();
				name = fileToCreate = TheOptions.PdbFileName;
			}
			if (name is null) {
				Error("TheOptions.WritePdb is true but it's not possible to guess the default PDB file name. Set PdbFileName to the name of the PDB file.");
				return false;
			}
			codeViewName = TheOptions.PdbFileNameInDebugDirectory ?? name;
			return true;
		}

		static string? NullIfEmpty(string? s) => String2.IsNullOrEmpty(s) ? null : s;

		void AddReproduciblePdbDebugDirectoryEntry() {
			debugDirectory!.Add(Array2.Empty<byte>(), type: ImageDebugType.Reproducible, majorVersion: 0, minorVersion: 0, timeDateStamp: 0);
			IsDeterministic = true;
		}

		/// <summary>
		/// <c>true</c> if the PE file is deterministic. It's only valid after the PDB file has been written.
		/// </summary>
		internal bool IsDeterministic { get; private set; }

		/// <summary>
		/// Calculates the deterministic PE timestamp from a hash of the PE file and writes it to all
		/// <paramref name="timeDateStampOffsets"/>. The PE checksum and the strong name signature must
		/// still be zero. Same as Roslyn: the hash is calculated with all timestamps set to 0.
		/// </summary>
		/// <param name="writer">Writer</param>
		/// <param name="imageLength">Length of the PE file</param>
		/// <param name="timeDateStampOffsets">Stream offsets (not relative to the start of the PE file) of all PE timestamps</param>
		internal void WriteDeterministicTimeDateStamp(DataWriter writer, long imageLength, List<long> timeDateStampOffsets) {
			Debug2.Assert(IsDeterministic);
			var pos = writer.Position;
			foreach (var offset in timeDateStampOffsets) {
				writer.Position = offset;
				writer.WriteUInt32(0);
			}
			destStream.Position = destStreamBaseOffset;
			var hash = Hasher.Hash(ChecksumAlgorithm.SHA256, destStream, imageLength);
			RoslynContentIdProvider.GetContentId(hash, out _, out uint timestamp);
			foreach (var offset in timeDateStampOffsets) {
				writer.Position = offset;
				writer.WriteUInt32(timestamp);
			}
			writer.Position = pos;
		}

		void AddPdbChecksumDebugDirectoryEntry(byte[] checksumBytes, ChecksumAlgorithm checksumAlgorithm) {
			var stream = new MemoryStream();
			var writer = new DataWriter(stream);
			var checksumName = Hasher.GetChecksumName(checksumAlgorithm);
			writer.WriteBytes(Encoding.UTF8.GetBytes(checksumName));
			writer.WriteByte(0);
			writer.WriteBytes(checksumBytes);
			var blob = stream.ToArray();
			debugDirectory!.Add(blob, ImageDebugType.PdbChecksum, majorVersion: 1, minorVersion: 0, timeDateStamp: 0);
		}

		const uint PdbAge = 1;
		void WriteWindowsPdb(PdbState pdbState, string? fileToCreate, string codeViewName) {
			bool addPdbChecksumDebugDirectoryEntry = (TheOptions.PdbOptions & PdbWriterOptions.PdbChecksum) != 0;
			var symWriter = GetWindowsPdbSymbolWriter(TheOptions.PdbOptions, fileToCreate, codeViewName);
			if (symWriter is null) {
				Error("Could not create a PDB symbol writer. A Windows OS might be required.");
				return;
			}

			using var pdbWriter = new WindowsPdbWriter(symWriter, pdbState, metadata);
			pdbWriter.Logger = TheOptions.Logger;
			pdbWriter.Write();

			var pdbAge = PdbAge;
			bool hasContentId = pdbWriter.GetDebugInfo(TheOptions.PdbChecksumAlgorithm, ref pdbAge, out var pdbGuid, out uint stamp, out var idd, out var codeViewData);
			if (hasContentId) {
				debugDirectory!.Add(GetCodeViewData(pdbGuid, pdbAge, codeViewName),
					type: ImageDebugType.CodeView,
					majorVersion: 0,
					minorVersion: 0,
					timeDateStamp: stamp);
			}
			else {
				Debug.Fail("Failed to get the PDB content ID");
				if (codeViewData is null)
					throw new InvalidOperationException();
				var entry = debugDirectory!.Add(codeViewData);
				entry.DebugDirectory = idd;
				entry.DebugDirectory.TimeDateStamp = GetTimeDateStamp();
			}

			// Same order as the entries of a file with a portable PDB: CodeView, PDB checksum, reproducible.
			// The checksum is of the whole file (without its GUID and timestamp), so the PDB is closed first.
			if (addPdbChecksumDebugDirectoryEntry) {
				var checksumBytes = pdbWriter.CloseAndGetPdbChecksum(TheOptions.PdbChecksumAlgorithm);
				if (checksumBytes is not null)
					AddPdbChecksumDebugDirectoryEntry(checksumBytes, TheOptions.PdbChecksumAlgorithm);
				else
					Error("Could not calculate the checksum of the PDB file");
			}
			if (symWriter.IsDeterministic)
				AddReproduciblePdbDebugDirectoryEntry();
		}

		/// <summary>
		/// Gets the timestamp stored in the PE header
		/// </summary>
		/// <returns></returns>
		protected uint GetTimeDateStamp() {
			var td = TheOptions.PEHeadersOptions.TimeDateStamp;
			if (td.HasValue)
				return td.GetValueOrDefault();
			// The options aren't updated since they can be used by another writer
			createdTimeDateStamp ??= PEHeadersOptions.CreateNewTimeDateStamp();
			return createdTimeDateStamp.GetValueOrDefault();
		}

		/// <summary>
		/// The timestamp that <see cref="GetTimeDateStamp"/> created since <see cref="PEHeadersOptions.TimeDateStamp"/>
		/// is null, or null if it hasn't created one
		/// </summary>
		private protected uint? createdTimeDateStamp;

		SymbolWriter? GetWindowsPdbSymbolWriter(PdbWriterOptions options, string? fileToCreate, string codeViewName) {
			// The COM symbol writer only exists on Windows
#if NETSTANDARD || NETCOREAPP
			bool isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
#else
			bool isWindows = Path.DirectorySeparatorChar == '\\';
#endif
			if (!isWindows)
				return null;
			if (TheOptions.PdbStream is not null)
				return Pdb.Dss.SymbolReaderWriterFactory.Create(options, TheOptions.PdbStream, codeViewName);

			Debug2.Assert(fileToCreate is not null);
			var symWriter = Pdb.Dss.SymbolReaderWriterFactory.Create(options, fileToCreate);
			// Only delete the file on failure if we created it. It's not created if there's no COM writer.
			if (symWriter is not null)
				createdPdbFileName = fileToCreate;
			return symWriter;
		}

		// The full path of a FileStream's file, or null if it isn't known: if the stream was created from a handle, the name
		// can be "[Unknown]"
		static string? GetStreamName(Stream? stream) {
			if (stream is not FileStream fileStream)
				return null;
			var name = fileStream.Name;
			try {
				return Path.IsPathRooted(name) ? name : null;
			}
			catch (ArgumentException) {
				// Invalid path chars (.NET Framework)
				return null;
			}
		}

		// The DLL name in the export directory. Like ilasm and native linkers, it's the output file name (w/o path).
		// If the output isn't a file, it's the module's name, which a compiler sets to the output file name.
		private protected string GetExportDllName() {
			var fileName = GetStreamName(userDestStream);
			if (fileName is not null) {
				try {
					fileName = Path.GetFileName(fileName);
				}
				catch (ArgumentException) {
					// Invalid path chars (.NET Framework)
					fileName = null;
				}
				if (!String2.IsNullOrEmpty(fileName))
					return fileName;
			}
			return UTF8String.ToSystemStringOrEmpty(Module.Name);
		}

		static readonly char[] moduleNameSeparators = ['/', '\\', ':'];

		static string? GetModuleName(ModuleDef module) {
			var name = module.Name?.String ?? string.Empty;
			// The name is read from the module so it can't be trusted. Only use the file name, not eg. '../' or an
			// absolute path.
			// All OSes use the same separators so the result doesn't depend on the OS.
			name = name.Substring(name.LastIndexOfAny(moduleNameSeparators) + 1);
			if (name.Length == 0 || name == "." || name == "..")
				return null;
			if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".netmodule", StringComparison.OrdinalIgnoreCase))
				return name;
			return name + ".pdb";
		}

		// The name in the debug directory. It must not be the name of a file that is created, see TryGetPdbFileNames().
		string? TryGetDefaultPdbFileName() {
			var destFileName = GetStreamName(userDestStream ?? destStream) ?? GetModuleName(Module);
			return String2.IsNullOrEmpty(destFileName) ? null : ChangeExtensionToPdb(destFileName);
		}

		// Path.ChangeExtension() and Path.GetFileName() throw on .NET Framework if the path has a char like '<', '|' or
		// '"', and the module's name is read from the file. These do the same without checking the chars.
		static bool IsPathSeparator(char c) => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar || c == Path.VolumeSeparatorChar;

		static string ChangeExtensionToPdb(string path) {
			for (int i = path.Length - 1; i >= 0; i--) {
				char c = path[i];
				if (c == '.')
					return path.Substring(0, i) + ".pdb";
				if (IsPathSeparator(c))
					break;
			}
			return path + ".pdb";
		}

		static string GetFileName(string path) {
			for (int i = path.Length - 1; i >= 0; i--) {
				if (IsPathSeparator(path[i]))
					return path.Substring(i + 1);
			}
			return path;
		}

		void WritePortablePdb(PdbState pdbState, bool isEmbeddedPortablePdb, string? fileToCreate, string codeViewName) {
			bool ownsStream = false;
			// The stream the PDB ends up in. pdbStream is a temporary stream if the PDB is buffered.
			Stream? destPdbStream = null;
			try {
				MemoryStream? embeddedMemoryStream = null;
				if (isEmbeddedPortablePdb) {
					destPdbStream = embeddedMemoryStream = new MemoryStream();
					ownsStream = true;
				}
				else {
					destPdbStream = GetStandalonePortablePdbStream(fileToCreate, out ownsStream);
				}
				var pdbStream = destPdbStream;

				// The PDB ID is written after the rest of the PDB, and the PDB is usually hashed too, so
				// the stream must be seekable and readable. If the user's stream isn't, write the PDB to
				// memory first.
				bool isBuffered = !isEmbeddedPortablePdb && !(pdbStream.CanSeek && pdbStream.CanRead);
				if (isBuffered)
					pdbStream = new MemoryStream();
				// The user's stream doesn't have to be empty or at position 0
				long pdbBaseOffset = pdbStream.Position;

				// The token must be 0 if there's no entry point, also if it isn't in the module (that's an error)
				uint entryPointRid = pdbState.UserEntryPoint is null ? 0 : metadata.GetRid(pdbState.UserEntryPoint);
				uint entryPointToken = entryPointRid == 0 ? 0 : new MDToken(Table.Method, entryPointRid).Raw;

				metadata.WritePortablePdb(pdbStream, entryPointToken, out var pdbIdOffset);
				long pdbLength = pdbStream.Position - pdbBaseOffset;
				// Remove any old data after the PDB. It's not part of the PDB but it would be hashed by
				// everyone verifying the PDB checksum.
				if (pdbStream.Length != pdbBaseOffset + pdbLength)
					pdbStream.SetLength(pdbBaseOffset + pdbLength);

				Guid pdbGuid;
				var pdbId = new byte[20];
				var pdbIdWriter = new ArrayWriter(pdbId);
				uint codeViewTimestamp;
				byte[]? checksumBytes;
				if ((TheOptions.PdbOptions & PdbWriterOptions.Deterministic) != 0 ||
					(TheOptions.PdbOptions & PdbWriterOptions.PdbChecksum) != 0 ||
					TheOptions.GetPdbContentId is null) {
					pdbStream.Position = pdbBaseOffset;
					checksumBytes = Hasher.Hash(TheOptions.PdbChecksumAlgorithm, pdbStream, pdbLength);
					if (checksumBytes.Length < 20)
						throw new ModuleWriterException("Checksum bytes length < 20");
					RoslynContentIdProvider.GetContentId(checksumBytes, out pdbGuid, out codeViewTimestamp);
				}
				else {
					pdbStream.Position = pdbBaseOffset;
					var contentId = TheOptions.GetPdbContentId(pdbStream, GetTimeDateStamp());
					codeViewTimestamp = contentId.Timestamp;
					pdbGuid = contentId.Guid;
					checksumBytes = null;
				}
				pdbIdWriter.WriteBytes(pdbGuid.ToByteArray());
				pdbIdWriter.WriteUInt32(codeViewTimestamp);
				Debug2.Assert(pdbIdWriter.Position == pdbId.Length);
				pdbStream.Position = pdbBaseOffset + pdbIdOffset;
				pdbStream.Write(pdbId, 0, pdbId.Length);
				pdbStream.Position = pdbBaseOffset + pdbLength;
				if (isBuffered) {
					((MemoryStream)pdbStream).WriteTo(destPdbStream);
					pdbStream = destPdbStream;
					if (pdbStream.CanSeek && pdbStream.Length != pdbStream.Position)
						pdbStream.SetLength(pdbStream.Position);
				}

				// NOTE: We add these directory entries in the same order as Roslyn seems to do:
				//	- CodeView
				//	- PdbChecksum
				//	- Reproducible
				//	- EmbeddedPortablePdb

				debugDirectory!.Add(GetCodeViewData(pdbGuid, PdbAge, codeViewName),
					type: ImageDebugType.CodeView,
					majorVersion: PortablePdbConstants.FormatVersion,
					minorVersion: PortablePdbConstants.PortableCodeViewVersionMagic,
					timeDateStamp: codeViewTimestamp);

				if (checksumBytes is not null)
					AddPdbChecksumDebugDirectoryEntry(checksumBytes, TheOptions.PdbChecksumAlgorithm);

				if ((TheOptions.PdbOptions & PdbWriterOptions.Deterministic) != 0)
					AddReproduciblePdbDebugDirectoryEntry();

				if (isEmbeddedPortablePdb) {
					Debug2.Assert(embeddedMemoryStream is not null);
					debugDirectory.Add(CreateEmbeddedPortablePdbBlob(embeddedMemoryStream),
						type: ImageDebugType.EmbeddedPortablePdb,
						majorVersion: PortablePdbConstants.FormatVersion,
						minorVersion: PortablePdbConstants.EmbeddedVersion,
						timeDateStamp: 0);
				}
			}
			finally {
				if (ownsStream && destPdbStream is not null)
					destPdbStream.Dispose();
			}
		}

		static DataReaderChunk CreateEmbeddedPortablePdbBlob(MemoryStream portablePdbStream) {
			// The PDB can be big (eg. embedded source files), so don't copy it or the compressed data.
			// The output buffer starts at about the worst case compressed size (zlib's deflateBound())
			// so it doesn't grow by doubling.
			int pdbLength = checked((int)portablePdbStream.Length);
			long capacity = 4 + 4 + (long)pdbLength + (pdbLength >> 12) + (pdbLength >> 14) + (pdbLength >> 25) + 13 + 0x100;
			// A PDB that is almost 2 GB still fits if it compresses
			var destStream = new MemoryStream((int)Math.Min(capacity, Metadata.MaxByteArrayLength));
			var writer = new DataWriter(destStream);
			writer.WriteInt32(0x4244504D);//"MPDB"
			writer.WriteUInt32((uint)pdbLength);
			using (var deflate = new DeflateStream(destStream, CompressionMode.Compress, leaveOpen: true))
				deflate.Write(portablePdbStream.GetBuffer(), 0, pdbLength);
			var data = ByteArrayDataReaderFactory.CreateReader(destStream.GetBuffer()).Slice(0, checked((uint)destStream.Length));
			return new DataReaderChunk(data);
		}

		static byte[] GetCodeViewData(Guid guid, uint age, string filename) {
			var stream = new MemoryStream();
			var writer = new DataWriter(stream);
			writer.WriteInt32(0x53445352);
			writer.WriteBytes(guid.ToByteArray());
			writer.WriteUInt32(age);
			writer.WriteBytes(WriterUtils.GetUTF8BytesKeepUnpairedSurrogates(filename));
			writer.WriteByte(0);
			return stream.ToArray();
		}

		Stream GetStandalonePortablePdbStream(string? fileToCreate, out bool ownsStream) {
			if (TheOptions.PdbStream is not null) {
				ownsStream = false;
				return TheOptions.PdbStream;
			}

			Debug2.Assert(fileToCreate is not null);
			var stream = File.Create(fileToCreate);
			// Only delete the file on failure if we created it
			createdPdbFileName = fileToCreate;
			ownsStream = true;
			return stream;
		}

		void Metadata_MetadataEvent(object sender, MetadataWriterEventArgs e) {
			switch (e.Event) {
			case MetadataEvent.BeginCreateTables:
				OnWriterEvent(ModuleWriterEvent.MDBeginCreateTables);
				break;

			case MetadataEvent.AllocateTypeDefRids:
				OnWriterEvent(ModuleWriterEvent.MDAllocateTypeDefRids);
				break;

			case MetadataEvent.AllocateMemberDefRids:
				OnWriterEvent(ModuleWriterEvent.MDAllocateMemberDefRids);
				break;

			case MetadataEvent.MemberDefRidsAllocated:
				OnWriterEvent(ModuleWriterEvent.MDMemberDefRidsAllocated);
				break;

			case MetadataEvent.MemberDefsInitialized:
				OnWriterEvent(ModuleWriterEvent.MDMemberDefsInitialized);
				break;

			case MetadataEvent.BeforeSortTables:
				OnWriterEvent(ModuleWriterEvent.MDBeforeSortTables);
				break;

			case MetadataEvent.MostTablesSorted:
				OnWriterEvent(ModuleWriterEvent.MDMostTablesSorted);
				break;

			case MetadataEvent.MemberDefCustomAttributesWritten:
				OnWriterEvent(ModuleWriterEvent.MDMemberDefCustomAttributesWritten);
				break;

			case MetadataEvent.BeginAddResources:
				OnWriterEvent(ModuleWriterEvent.MDBeginAddResources);
				break;

			case MetadataEvent.EndAddResources:
				OnWriterEvent(ModuleWriterEvent.MDEndAddResources);
				break;

			case MetadataEvent.BeginWriteMethodBodies:
				OnWriterEvent(ModuleWriterEvent.MDBeginWriteMethodBodies);
				break;

			case MetadataEvent.EndWriteMethodBodies:
				OnWriterEvent(ModuleWriterEvent.MDEndWriteMethodBodies);
				break;

			case MetadataEvent.OnAllTablesSorted:
				OnWriterEvent(ModuleWriterEvent.MDOnAllTablesSorted);
				break;

			case MetadataEvent.EndCreateTables:
				OnWriterEvent(ModuleWriterEvent.MDEndCreateTables);
				break;

			default:
				Debug.Fail($"Unknown MD event: {e.Event}");
				break;
			}
		}

		// The event handlers can have changed anything
		private protected virtual void OnWriterEventRaised() { }

		void Metadata_ProgressUpdated(object sender, MetadataProgressEventArgs e) =>
			RaiseProgress(ModuleWriterEvent.MDBeginCreateTables, ModuleWriterEvent.MDEndCreateTables + 1, e.Progress);

		/// <summary>
		/// Raises a writer event
		/// </summary>
		/// <param name="evt">Event</param>
		protected void OnWriterEvent(ModuleWriterEvent evt) {
			RaiseProgress(evt, 0);
			TheOptions.RaiseEvent(this, new ModuleWriterEventArgs(this, evt));
			OnWriterEventRaised();
		}

#pragma warning disable IDE0300 // The compiler checks the number of elements
		static readonly double[] eventToProgress = new double[(int)ModuleWriterEvent.End - (int)ModuleWriterEvent.Begin + 1 + 1] {
			0,					// Begin
			0.00128048488389907,// PESectionsCreated
			0.0524625293056615,	// ChunksCreated
			0.0531036610555682,	// ChunksAddedToSections
			0.0535679983835939,	// MDBeginCreateTables
			0.0547784058004697,	// MDAllocateTypeDefRids
			0.0558606342971218,	// MDAllocateMemberDefRids
			0.120553993799033,	// MDMemberDefRidsAllocated
			0.226210300699921,	// MDMemberDefsInitialized
			0.236002648477671,	// MDBeforeSortTables
			0.291089703426468,	// MDMostTablesSorted
			0.449919748849947,	// MDMemberDefCustomAttributesWritten
			0.449919985998736,	// MDBeginAddResources
			0.452716444513587,	// MDEndAddResources
			0.452716681662375,	// MDBeginWriteMethodBodies
			0.924922132195272,	// MDEndWriteMethodBodies
			0.931410404476231,	// MDOnAllTablesSorted
			0.931425463424305,	// MDEndCreateTables
			0.932072998191503,	// BeginWritePdb
			0.932175327893773,	// EndWritePdb
			0.932175446468167,	// BeginCalculateRvasAndFileOffsets
			0.954646479929387,	// EndCalculateRvasAndFileOffsets
			0.95492263969368,	// BeginWriteChunks
			0.980563166714175,	// EndWriteChunks
			0.980563403862964,	// BeginStrongNameSign
			0.980563403862964,	// EndStrongNameSign
			0.980563522437358,	// BeginWritePEChecksum
			0.999975573674777,	// EndWritePEChecksum
			1,					// End
			1,// An extra one so we can get the next base progress without checking the index
		};
#pragma warning restore IDE0300

		void RaiseProgress(ModuleWriterEvent evt, double subProgress) => RaiseProgress(evt, evt + 1, subProgress);

		void RaiseProgress(ModuleWriterEvent evt, ModuleWriterEvent nextEvt, double subProgress) {
			subProgress = Math.Min(1, Math.Max(0, subProgress));
			var baseProgress = eventToProgress[(int)evt];
			var nextProgress = eventToProgress[(int)nextEvt];
			var progress = baseProgress + (nextProgress - baseProgress) * subProgress;
			progress = Math.Min(1, Math.Max(0, progress));
			// The progress of the metadata writer is mapped to a range of this writer's progress, and the two
			// tables aren't exactly the same: never report less than what was already reported
			if (evt == ModuleWriterEvent.Begin)
				lastProgress = 0;
			progress = Math.Max(progress, lastProgress);
			lastProgress = progress;
			if (TheOptions.HasProgressHandler) {
				TheOptions.RaiseEvent(this, new ModuleWriterProgressEventArgs(this, progress));
				OnWriterEventRaised();
			}
		}
		double lastProgress;

		ILogger GetLogger() => TheOptions.Logger ?? DummyLogger.ThrowModuleWriterExceptionOnErrorInstance;

		/// <inheritdoc/>
		void ILogger.Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) =>
			GetLogger().Log(this, loggerEvent, format, args);

		/// <inheritdoc/>
		bool ILogger.IgnoresEvent(LoggerEvent loggerEvent) => GetLogger().IgnoresEvent(loggerEvent);

		/// <summary>
		/// Logs an error message
		/// </summary>
		/// <param name="format">Format</param>
		/// <param name="args">Format args</param>
		protected void Error(string format, params object?[] args) =>
			GetLogger().Log(this, LoggerEvent.Error, format, args);

		/// <summary>
		/// Logs a warning message
		/// </summary>
		/// <param name="format">Format</param>
		/// <param name="args">Format args</param>
		protected void Warning(string format, params object?[] args) =>
			GetLogger().Log(this, LoggerEvent.Warning, format, args);
	}
}
