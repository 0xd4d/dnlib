// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using dnlib.DotNet;
using dnlib.IO;
using dnlib.Utils;
using dnlib.W32Resources;
using dnlib.Threading;

namespace dnlib.PE {
	/// <summary>
	/// Image layout
	/// </summary>
	public enum ImageLayout {
		/// <summary>
		/// Use this if the PE file has a normal structure (eg. it's been read from a file on disk)
		/// </summary>
		File,

		/// <summary>
		/// Use this if the PE file has been loaded into memory by the OS PE file loader
		/// </summary>
		Memory,
	}

	/// <summary>
	/// Accesses a PE file. It can also read a Webcil file, see <see cref="IsWebcil"/>.
	/// </summary>
	public sealed class PEImage : IInternalPEImage {
		static readonly IPEType MemoryLayout = new MemoryPEType();
		static readonly IPEType FileLayout = new FilePEType();
		IPEType peType;
		PEInfo peInfo;
		UserValue<Win32Resources?> win32Resources;
		readonly NonRecursiveLock theLock = NonRecursiveLock.Create();

		sealed class FilePEType : IPEType {
			public RVA ToRVA(PEInfo peInfo, FileOffset offset) => peInfo.ToRVA(offset);
			public FileOffset ToFileOffset(PEInfo peInfo, RVA rva) => peInfo.ToFileOffset(rva);
		}

		sealed class MemoryPEType : IPEType {
			public RVA ToRVA(PEInfo peInfo, FileOffset offset) => (RVA)offset;
			public FileOffset ToFileOffset(PEInfo peInfo, RVA rva) => (FileOffset)rva;
		}

		/// <inheritdoc/>
		public bool IsFileImageLayout => peType is FilePEType;

		/// <inheritdoc/>
		public bool MayHaveInvalidAddresses => !IsFileImageLayout;

		/// <summary>
		/// <c>true</c> if it's a Webcil file and not a PE file: eg. an assembly of a Blazor WebAssembly app (<c>.wasm</c>). It has
		/// no PE headers, so <see cref="ImageDosHeader"/> and <see cref="ImageNTHeaders"/> were created by dnlib and their file
		/// offsets (<see cref="IFileSection.StartOffset"/>) aren't offsets in the file. The machine is always
		/// <see cref="Machine.I386"/>, and it's an EXE if it has an entry point. The file offsets of the sections and their data
		/// are offsets in the <c>.wasm</c> file. A Webcil file is only detected if the image has the file layout
		/// and if its length is known, ie. not if it's created by <see cref="LoadUnsafe(IntPtr, ImageLayout, bool)"/>.
		/// </summary>
		public bool IsWebcil => peInfo.IsWebcil;

		/// <inheritdoc cref="PEInfo.IsWebcilMemory64"/>
		internal bool IsWebcilMemory64 => peInfo.IsWebcilMemory64;

		/// <inheritdoc cref="PEInfo.WebcilPayloadOffset"/>
		internal uint WebcilPayloadOffset => peInfo.WebcilPayloadOffset;

		/// <summary>
		/// <c>true</c> if it's a file that a runtime maps: zeros follow the data of a section up to its virtual size. A Webcil file
		/// isn't mapped.
		/// </summary>
		internal bool HasZerosAfterSectionData => IsFileImageLayout && !IsWebcil;

		/// <inheritdoc/>
		public string? Filename => DataReaderFactory.Filename;

		/// <inheritdoc/>
		public ImageDosHeader ImageDosHeader => peInfo.ImageDosHeader;

		/// <inheritdoc/>
		public ImageNTHeaders ImageNTHeaders => peInfo.ImageNTHeaders;

		/// <inheritdoc/>
		public IList<ImageSectionHeader> ImageSectionHeaders => peInfo.ImageSectionHeaders;

		/// <inheritdoc/>
		public IList<ImageDebugDirectory> ImageDebugDirectories {
			get {
				imageDebugDirectories ??= ReadImageDebugDirectories();
				return imageDebugDirectories;
			}
		}
		ImageDebugDirectory[]? imageDebugDirectories;

		/// <inheritdoc/>
		public DataReaderFactory DataReaderFactory { get; private set; }

		/// <inheritdoc/>
		public Win32Resources? Win32Resources {
			get => win32Resources.Value;
			set {
				Win32Resources? origValue = null;
				if (win32Resources.IsValueInitialized) {
					origValue = win32Resources.Value;
					if (origValue == value)
						return;
				}
				win32Resources.Value = value;

				origValue?.Dispose();
			}
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="dataReaderFactory">Data reader factory</param>
		/// <param name="imageLayout">Image layout</param>
		/// <param name="verify">Verify PE file data</param>
		public PEImage(DataReaderFactory dataReaderFactory, ImageLayout imageLayout, bool verify)
			: this(dataReaderFactory, imageLayout, verify, isLengthKnown: true) {
		}

		PEImage(DataReaderFactory dataReaderFactory, ImageLayout imageLayout, bool verify, bool isLengthKnown) {
			try {
				DataReaderFactory = dataReaderFactory;
				peType = ConvertImageLayout(imageLayout);
				var reader = dataReaderFactory.CreateReader();
				// If the length isn't known, it's not a file
				bool isWebcil = imageLayout == ImageLayout.File && isLengthKnown && WebcilFile.IsWebcilOrWebAssembly(reader);
				try {
					if (isWebcil)
						peInfo = new(reader, WebcilFile.FindPayload(reader));
					else
						peInfo = new(ref reader, verify, imageLayout == ImageLayout.Memory, isLengthKnown);
				}
				catch (DataReaderException ex) when (isWebcil) {
					throw new BadImageFormatException($"Invalid Webcil file: {ex.Message}", ex);
				}
				catch (DataReaderException ex) {
					// Truncated or invalid PE headers
					throw new BadImageFormatException($"Invalid PE file: {ex.Message}", ex);
				}
				Initialize();
			}
			catch {
				Dispose();
				throw;
			}
		}

		void Initialize() {
			win32Resources.ReadOriginalValue = () => {
				var dataDir = peInfo.ImageNTHeaders.OptionalHeader.DataDirectories[2];
				// Windows ignores the size
				if (dataDir.VirtualAddress == 0)
					return null;
				return new Win32ResourcesPE(this);
			};
			win32Resources.Lock = theLock;
		}

		static IPEType ConvertImageLayout(ImageLayout imageLayout) =>
			imageLayout switch {
				ImageLayout.File => FileLayout,
				ImageLayout.Memory => MemoryLayout,
				_ => throw new ArgumentOutOfRangeException(nameof(imageLayout)),
			};

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="filename">Name of the file</param>
		/// <param name="verify">Verify PE file data</param>
		public PEImage(string filename, bool verify)
			: this(DataReaderFactoryFactory.Create(filename), ImageLayout.File, verify) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="filename">Name of the file</param>
		public PEImage(string filename)
			: this(filename, true) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="data">The PE file data</param>
		/// <param name="filename">Filename or null</param>
		/// <param name="imageLayout">Image layout</param>
		/// <param name="verify">Verify PE file data</param>
		public PEImage(byte[] data, string? filename, ImageLayout imageLayout, bool verify)
			: this(ByteArrayDataReaderFactory.Create(data, filename), imageLayout, verify) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="data">The PE file data</param>
		/// <param name="imageLayout">Image layout</param>
		/// <param name="verify">Verify PE file data</param>
		public PEImage(byte[] data, ImageLayout imageLayout, bool verify)
			: this(data, null, imageLayout, verify) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="data">The PE file data</param>
		/// <param name="verify">Verify PE file data</param>
		public PEImage(byte[] data, bool verify)
			: this(data, null, ImageLayout.File, verify) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="data">The PE file data</param>
		/// <param name="filename">Filename or null</param>
		/// <param name="verify">Verify PE file data</param>
		public PEImage(byte[] data, string? filename, bool verify)
			: this(data, filename, ImageLayout.File, verify) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="data">The PE file data</param>
		public PEImage(byte[] data)
			: this(data, null, true) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="data">The PE file data</param>
		/// <param name="filename">Filename or null</param>
		public PEImage(byte[] data, string? filename)
			: this(data, filename, true) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="baseAddr">Address of PE image</param>
		/// <param name="length">Length of PE image. All of this memory must be readable until the image is disposed.</param>
		/// <param name="imageLayout">Image layout</param>
		/// <param name="verify">Verify PE file data</param>
		public unsafe PEImage(IntPtr baseAddr, uint length, ImageLayout imageLayout, bool verify)
			: this(NativeMemoryDataReaderFactory.Create(unchecked((byte*)baseAddr), length, filename: null), imageLayout, verify) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="baseAddr">Address of PE image</param>
		/// <param name="length">Length of PE image. All of this memory must be readable until the image is disposed.</param>
		/// <param name="verify">Verify PE file data</param>
		public PEImage(IntPtr baseAddr, uint length, bool verify)
			: this(baseAddr, length, ImageLayout.Memory, verify) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="baseAddr">Address of PE image</param>
		/// <param name="length">Length of PE image. All of this memory must be readable until the image is disposed.</param>
		public PEImage(IntPtr baseAddr, uint length)
			: this(baseAddr, length, true) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="baseAddr">Address of PE image</param>
		/// <param name="imageLayout">Image layout</param>
		/// <param name="verify">Verify PE file data</param>
		[Obsolete(ObsoleteMessage)]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public unsafe PEImage(IntPtr baseAddr, ImageLayout imageLayout, bool verify)
			: this(NativeMemoryDataReaderFactory.Create(unchecked((byte*)baseAddr), HeadersLength, filename: null), imageLayout, verify, isLengthKnown: false) =>
			SetLengthFromHeaders(imageLayout);

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="baseAddr">Address of PE image</param>
		/// <param name="verify">Verify PE file data</param>
		[Obsolete(ObsoleteMessage)]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public PEImage(IntPtr baseAddr, bool verify)
			: this(baseAddr, ImageLayout.Memory, verify) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="baseAddr">Address of PE image</param>
		[Obsolete(ObsoleteMessage)]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public PEImage(IntPtr baseAddr)
			: this(baseAddr, true) {
		}

		const string ObsoleteMessage = "Use LoadUnsafe() or a constructor with a length instead. LoadUnsafe() terminates the process if it reads memory that isn't mapped.";

		// The length of the image isn't known until the headers have been read
		const uint HeadersLength = 0x10000;

		void SetLengthFromHeaders(ImageLayout imageLayout) {
			try {
				uint length = peInfo.GetImageSize();
				// The data of a section can be after SizeOfImage in the file
				if (imageLayout == ImageLayout.File)
					length = Math.Max(length, peInfo.GetFileSize());
				((NativeMemoryDataReaderFactory)DataReaderFactory).SetLength(length);
			}
			catch {
				Dispose();
				throw;
			}
		}

		/// <summary>
		/// Creates a PE image from a memory location. The image has the memory layout, and the PE file data is verified.
		/// </summary>
		/// <remarks>This is unsafe, see <see cref="LoadUnsafe(IntPtr, ImageLayout, bool)"/>.</remarks>
		/// <param name="baseAddr">Address of PE image</param>
		/// <returns>A new <see cref="PEImage"/> instance</returns>
		public static unsafe PEImage LoadUnsafe(IntPtr baseAddr) => LoadUnsafe(baseAddr, true);

		/// <summary>
		/// Creates a PE image from a memory location. The image has the memory layout.
		/// </summary>
		/// <remarks>This is unsafe, see <see cref="LoadUnsafe(IntPtr, ImageLayout, bool)"/>.</remarks>
		/// <param name="baseAddr">Address of PE image</param>
		/// <param name="verify">Verify PE file data</param>
		/// <returns>A new <see cref="PEImage"/> instance</returns>
		public static unsafe PEImage LoadUnsafe(IntPtr baseAddr, bool verify) => LoadUnsafe(baseAddr, ImageLayout.Memory, verify);

		/// <summary>
		/// Creates a PE image from a memory location
		/// </summary>
		/// <remarks>This is unsafe: the memory is read with a pointer, and the size of the image is calculated from its headers. If dnlib
		/// reads memory that isn't mapped, that's an access violation, which can't be caught: it terminates the process. This can
		/// happen if
		/// <list type="bullet">
		/// <item><description><paramref name="imageLayout"/> is wrong</description></item>
		/// <item><description>the PE headers are invalid, eg. they were changed or erased after the image was loaded</description></item>
		/// <item><description>the memory is unmapped or freed before the image is disposed: it's read lazily</description></item>
		/// </list>
		/// If you know the size of the memory, use a constructor with a length instead.</remarks>
		/// <param name="baseAddr">Address of PE image</param>
		/// <param name="imageLayout">Image layout</param>
		/// <param name="verify">Verify PE file data</param>
		/// <returns>A new <see cref="PEImage"/> instance</returns>
		public static unsafe PEImage LoadUnsafe(IntPtr baseAddr, ImageLayout imageLayout, bool verify) {
			var peImage = new PEImage(NativeMemoryDataReaderFactory.Create(unchecked((byte*)baseAddr), HeadersLength, filename: null), imageLayout, verify, isLengthKnown: false);
			peImage.SetLengthFromHeaders(imageLayout);
			return peImage;
		}

		/// <inheritdoc/>
		public RVA ToRVA(FileOffset offset) => peType.ToRVA(peInfo, offset);

		/// <inheritdoc/>
		public FileOffset ToFileOffset(RVA rva) => peType.ToFileOffset(peInfo, rva);

		/// <summary>
		/// Returns the section containing <paramref name="rva"/> (aligned virtual size or raw data) or null
		/// </summary>
		internal ImageSectionHeader? ToImageSectionHeader(RVA rva) => peInfo.ToImageSectionHeader(rva);

		/// <inheritdoc cref="PEInfo.InitializeWebcilRuntime(CLRRuntimeReaderKind?, DataReader)"/>
		internal void InitializeWebcilRuntime(CLRRuntimeReaderKind? runtime) {
			peInfo.InitializeWebcilRuntime(runtime, DataReaderFactory.CreateReader());
			// The other rule could've been used
			imageDebugDirectories = null;
		}

		/// <inheritdoc cref="PEInfo.HasSectionDataOutsideMemory"/>
		internal bool HasSectionDataOutsideMemory => IsFileImageLayout && peInfo.HasSectionDataOutsideMemory;

		/// <inheritdoc cref="PEInfo.IgnoreSectionDataOutsideMemory"/>
		internal bool IgnoreSectionDataOutsideMemory {
			get => peInfo.IgnoreSectionDataOutsideMemory;
			set => peInfo.IgnoreSectionDataOutsideMemory = value;
		}

		/// <inheritdoc cref="PEInfo.GetSectionsWithRawData(ulong, ulong, ulong)"/>
		internal List<int>? GetSectionsWithRawData(ulong start, ulong end, ulong maxBytes) => peInfo.GetSectionsWithRawData(start, end, maxBytes);

		/// <inheritdoc cref="PEInfo.IsInFile(uint, uint)"/>
		internal bool IsInFile(uint offset, uint size) => peInfo.IsInFile(offset, size);

		/// <inheritdoc cref="PEInfo.IsInLoadedImage(uint, uint)"/>
		internal bool IsInLoadedImage(uint rva, uint size) => peInfo.IsInLoadedImage(rva, size);

		/// <summary>
		/// Checks whether data can be read if its address could be wrong. If the image is a module that was loaded by Windows, there's
		/// memory between the sections that isn't mapped: reading it terminates the process.
		/// </summary>
		internal static bool CanRead(IPEImage peImage, RVA rva, uint size) =>
			peImage is not PEImage { IsFileImageLayout: false, DataReaderFactory: NativeMemoryDataReaderFactory } loadedImage || loadedImage.IsInLoadedImage((uint)rva, size);

		// Don't allow huge allocations from tiny files
		const uint maxZeros = 0x10000;

		/// <summary>
		/// Reads data whose end isn't in the file: if the virtual size of a section is bigger than its data in the file, the
		/// data is followed by zeros when Windows maps the file, so the zeros at the end of the last structure in the section
		/// can be missing in the file. <see cref="CreateReader(RVA, uint)"/> reads the next section's data, or nothing if it's
		/// the end of the file.
		/// </summary>
		/// <param name="rva">RVA of the data</param>
		/// <param name="size">Size of the data</param>
		/// <param name="keepFileOffset"><c>true</c> if the reader's offset must be the file offset of the data. It allocates as
		/// many bytes as the offset, so it should only be used if it's called once.</param>
		/// <param name="reader">Updated with the reader</param>
		/// <returns><c>false</c> if the end of the data isn't in such zeros</returns>
		internal bool TryCreateReaderWithZeros(RVA rva, uint size, bool keepFileOffset, out DataReader reader) {
			if (TryCreateReaderFactoryWithZeros(rva, size, keepFileOffset, out var factory, out uint offset)) {
				reader = factory.CreateReader(offset, size);
				return true;
			}
			reader = default;
			return false;
		}

		/// <summary>
		/// Checks whether the end of the data is in the zeros after a section's data, see
		/// <see cref="TryCreateReaderWithZeros"/>. Nothing is allocated.
		/// </summary>
		internal bool EndsInZeros(RVA rva, uint size) => EndsInZeros(rva, size, out _, out _);

		bool EndsInZeros(RVA rva, uint size, out uint fileOffset, out uint rawLength) {
			fileOffset = 0;
			rawLength = 0;
			if (!HasZerosAfterSectionData || ToImageSectionHeader(rva) is not ImageSectionHeader section)
				return false;
			uint offset = rva - section.VirtualAddress;
			uint rawSize = section.SizeOfRawData;
			ulong end = (ulong)offset + size;
			uint virtualSize = PEInfo.AlignUpWrap(section.LoadedVirtualSize, ImageNTHeaders.OptionalHeader.SectionAlignment);
			if (offset >= rawSize || end <= rawSize || end > virtualSize || end - rawSize > maxZeros)
				return false;
			if ((ulong)section.PointerToRawData + rawSize > DataReaderFactory.Length)
				return false;
			fileOffset = section.PointerToRawData + offset;
			rawLength = rawSize - offset;
			return true;
		}

		internal bool TryCreateReaderFactoryWithZeros(RVA rva, uint size, bool keepFileOffset, [NotNullWhen(true)] out DataReaderFactory? factory, out uint readerOffset) {
			factory = null;
			readerOffset = 0;
			if (!EndsInZeros(rva, size, out uint fileOffset, out uint rawLength))
				return false;
			if (keepFileOffset)
				readerOffset = fileOffset;
			ulong length = (ulong)readerOffset + size;
			if (length > int.MaxValue)
				return false;
			var data = new byte[length];
			CreateReader((FileOffset)fileOffset, rawLength).ReadBytes(data, (int)readerOffset, (int)rawLength);
			factory = ByteArrayDataReaderFactory.Create(data, Filename);
			return true;
		}

		/// <inheritdoc/>
		public void Dispose() {
			Win32Resources? id;
			if (win32Resources.IsValueInitialized && (id = win32Resources.Value) is not null)
				id.Dispose();
			DataReaderFactory?.Dispose();
			win32Resources.Value = null;
			DataReaderFactory = null!;
			peType = null!;
			peInfo = null!;
		}

		/// <inheritdoc/>
		public DataReader CreateReader(FileOffset offset) =>
			DataReaderFactory.CreateReader((uint)offset, unchecked(DataReaderFactory.Length - (uint)offset));

		/// <inheritdoc/>
		public DataReader CreateReader(FileOffset offset, uint length) =>
			DataReaderFactory.CreateReader((uint)offset, length);

		/// <inheritdoc/>
		public DataReader CreateReader(RVA rva) => CreateReader(rva, uint.MaxValue);

		/// <inheritdoc/>
		public DataReader CreateReader(RVA rva, uint length) {
			if (!IsFileImageLayout)
				return CreateReader(ToFileOffset(rva), length);
			// ToFileOffset() returns 0 if there's no data in the file, but that's also the offset of the DOS header
			if (!peInfo.TryToFileOffset(rva, out var offset) && (rva != 0 || IsWebcil))
				return CreateReader((FileOffset)DataReaderFactory.Length, 0);
			if (IsWebcil) {
				// Only Mono uses the section data after the end of the segment
				uint end = peInfo.WebcilPayloadOffset + peInfo.WebcilPayloadLength;
				length = (uint)offset < end ? Math.Min(length, end - (uint)offset) : 0;
			}
			return CreateReader(offset, length);
		}

		/// <inheritdoc/>
		public DataReader CreateReader() => DataReaderFactory.CreateReader();

		/// <summary>
		/// Creates a reader that starts at file offset 0 and ends at the end of the data that the runtime loads: a Webcil payload
		/// can be followed by other data
		/// </summary>
		internal static DataReader CreateImageReader(IPEImage peImage) =>
			peImage is PEImage { IsWebcil: true } pe ? pe.DataReaderFactory.CreateReader(0U, pe.peInfo.WebcilPayloadOffset + pe.peInfo.WebcilPayloadLength) : peImage.CreateReader();

		void IInternalPEImage.UnsafeDisableMemoryMappedIO() {
			if (DataReaderFactory is MemoryMappedDataReaderFactory creator)
				creator.UnsafeDisableMemoryMappedIO();
		}

		bool IInternalPEImage.IsMemoryMappedIO => DataReaderFactory is MemoryMappedDataReaderFactory creator && creator.IsMemoryMappedIO;

		ImageDebugDirectory[] ReadImageDebugDirectories() {
			try {
				var dataDir = ImageNTHeaders.OptionalHeader.DataDirectories[6];
				if (dataDir.VirtualAddress == 0)
					return Array2.Empty<ImageDebugDirectory>();
				int count = (int)(dataDir.Size / 0x1C);
				if (count == 0 || !CanRead(this, dataDir.VirtualAddress, dataDir.Size))
					return Array2.Empty<ImageDebugDirectory>();
				if (!TryCreateReaderWithZeros(dataDir.VirtualAddress, dataDir.Size, keepFileOffset: true, out var reader)) {
					reader = CreateImageReader(this);
					if (dataDir.Size > reader.Length)
						return Array2.Empty<ImageDebugDirectory>();
					// ToFileOffset() returns 0 if the RVA is invalid (it's not 0)
					var offset = ToFileOffset(dataDir.VirtualAddress);
					if (offset == 0)
						return Array2.Empty<ImageDebugDirectory>();
					reader.CurrentOffset = (uint)offset;
					if ((ulong)reader.CurrentOffset + dataDir.Size > reader.Length)
						return Array2.Empty<ImageDebugDirectory>();
				}
				var res = new ImageDebugDirectory[count];
				for (int i = 0; i < res.Length; i++)
					res[i] = IsWebcil ? new(ref reader, peInfo.WebcilPayloadOffset, peInfo.WebcilPayloadLength) : new(ref reader, true);
				return res;
			}
			catch (IOException) {
			}
			return Array2.Empty<ImageDebugDirectory>();
		}
	}
}
