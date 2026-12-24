// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Threading;
using dnlib.Utils;
using dnlib.IO;
using dnlib.PE;
using dnlib.Threading;

namespace dnlib.W32Resources {
	/// <summary>
	/// Win32 resources base class
	/// </summary>
	public abstract class Win32Resources : IDisposable {
		/// <summary>
		/// Gets/sets the root directory
		/// </summary>
		public abstract ResourceDirectory? Root { get; set; }

		/// <summary>
		/// Finds a <see cref="ResourceDirectory"/>
		/// </summary>
		/// <param name="type">Type</param>
		/// <returns>The <see cref="ResourceDirectory"/> or <c>null</c> if none found</returns>
		public ResourceDirectory? Find(ResourceName type) {
			var dir = Root;
			if (dir is null)
				return null;
			return dir.FindDirectory(type);
		}

		/// <summary>
		/// Finds a <see cref="ResourceDirectory"/>
		/// </summary>
		/// <param name="type">Type</param>
		/// <param name="name">Name</param>
		/// <returns>The <see cref="ResourceDirectory"/> or <c>null</c> if none found</returns>
		public ResourceDirectory? Find(ResourceName type, ResourceName name) {
			var dir = Find(type);
			if (dir is null)
				return null;
			return dir.FindDirectory(name);
		}

		/// <summary>
		/// Finds a <see cref="ResourceData"/>
		/// </summary>
		/// <param name="type">Type</param>
		/// <param name="name">Name</param>
		/// <param name="langId">Language ID</param>
		/// <returns>The <see cref="ResourceData"/> or <c>null</c> if none found</returns>
		public ResourceData? Find(ResourceName type, ResourceName name, ResourceName langId) {
			var dir = Find(type, name);
			if (dir is null)
				return null;
			return dir.FindData(langId);
		}

		/// <inheritdoc/>
		public void Dispose() {
			Dispose(true);
			GC.SuppressFinalize(this);
		}

		/// <summary>
		/// Dispose method
		/// </summary>
		/// <param name="disposing"><c>true</c> if called by <see cref="Dispose()"/></param>
		protected virtual void Dispose(bool disposing) {
			if (!disposing)
				return;
			Root = null;    // Property handler will call Dispose()
		}
	}

	/// <summary>
	/// Win32 resources class created by the user
	/// </summary>
	public class Win32ResourcesUser : Win32Resources {
		ResourceDirectory? root = new ResourceDirectoryUser(new ResourceName("root"));

		/// <inheritdoc/>
		public override ResourceDirectory? Root {
			get => root;
			set => Interlocked.Exchange(ref root, value);
		}
	}

	/// <summary>
	/// Win32 resources class created from a PE file
	/// </summary>
	public sealed class Win32ResourcesPE : Win32Resources {
		/// <summary>
		/// Converts data RVAs to file offsets in <see cref="dataReader_factory"/>
		/// </summary>
		readonly IRvaFileOffsetConverter rvaConverter;

		/// <summary>
		/// This reader only reads the raw data. The data RVA is found in the data header and
		/// it's first converted to a file offset using <see cref="rvaConverter"/>. This file
		/// offset is where we'll read from using this reader.
		/// </summary>
		DataReaderFactory dataReader_factory;
		readonly uint dataReader_offset;
		readonly uint dataReader_length;
		readonly bool owns_dataReader_factory;

		/// <summary>
		/// This reader only reads the directory entries and data headers. The data is read
		/// by <see cref="dataReader_factory"/>
		/// </summary>
		DataReaderFactory rsrcReader_factory;
		readonly uint rsrcReader_offset;
		readonly uint rsrcReader_length;
		readonly bool owns_rsrcReader_factory;

		UserValue<ResourceDirectory?> root;

		readonly NonRecursiveLock theLock = NonRecursiveLock.Create();
		// Protects usedBudget and names. It's a different lock because the directories are
		// read while theLock or a list's lock is held and the locks aren't recursive.
		readonly NonRecursiveLock budgetLock = NonRecursiveLock.Create();

		/// <summary>
		/// Size of all read directories and names. Entries can point to the same directory or
		/// name so a small file could otherwise create a huge tree. Every directory and name
		/// of a normal file has its own bytes in the resource section so their total size is
		/// less than the size of the section.
		/// </summary>
		ulong usedBudget;

		/// <summary>
		/// All names that have been read, the key is the offset of the name
		/// </summary>
		readonly Dictionary<uint, string?> names = [];

		ulong MaxBudget => (ulong)rsrcReader_length * 2;

		/// <summary>
		/// Called before a directory or a name is read to check that it's not too much data
		/// </summary>
		/// <param name="size">Size in bytes of the directory or name</param>
		/// <returns><c>true</c> if it can be read, <c>false</c> if too much has already been read</returns>
		internal bool TryUseBudget(uint size) {
			budgetLock.Enter();
			try {
				return TryUseBudget_NoLock(size);
			}
			finally {
				budgetLock.Exit();
			}
		}

		bool TryUseBudget_NoLock(uint size) {
			if (usedBudget + size > MaxBudget)
				return false;
			usedBudget += size;
			return true;
		}

		/// <summary>
		/// Reads a name. A name that's used by many entries is only read once.
		/// </summary>
		/// <param name="reader">Resource reader</param>
		/// <param name="offset">Offset of name</param>
		/// <returns>The name or <c>null</c> if we could not read it</returns>
		internal string? ReadName(ref DataReader reader, uint offset) {
			budgetLock.Enter();
			try {
				if (names.TryGetValue(offset, out var name))
					return name;
				name = ReadName_NoLock(ref reader, offset);
				names[offset] = name;
				return name;
			}
			finally {
				budgetLock.Exit();
			}
		}

		string? ReadName_NoLock(ref DataReader reader, uint offset) {
			if (offset > reader.Length)
				return null;
			reader.Position = offset;
			if (!reader.CanRead(2U))
				return null;
			int size = reader.ReadUInt16();
			int sizeInBytes = size * 2;
			if (!reader.CanRead((uint)sizeInBytes))
				return null;
			if (!TryUseBudget_NoLock(2 + (uint)sizeInBytes))
				return null;
			try {
				return reader.ReadUtf16String(size);
			}
			catch {
				return null;
			}
		}

		/// <inheritdoc/>
		public override ResourceDirectory? Root {
			get => root.Value;
			set {
				if (root.IsValueInitialized) {
					var origValue = root.Value;
					if (origValue == value)
						return;
				}
				root.Value = value;
			}
		}

		/// <summary>
		/// Gets the resource reader
		/// </summary>
		internal DataReader GetResourceReader() => rsrcReader_factory.CreateReader(rsrcReader_offset, rsrcReader_length);

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="rvaConverter"><see cref="RVA"/>/<see cref="FileOffset"/> converter</param>
		/// <param name="rsrcReader_factory">Reader for the whole Win32 resources section (usually
		/// the .rsrc section). It's used to read <see cref="ResourceDirectory"/>'s and
		/// <see cref="ResourceData"/>'s but not the actual data blob.</param>
		/// <param name="rsrcReader_offset">Offset of resource section</param>
		/// <param name="rsrcReader_length">Length of resource section</param>
		/// <param name="owns_rsrcReader_factory">true if this instance can dispose of <paramref name="rsrcReader_factory"/></param>
		/// <param name="dataReader_factory">Data reader (it's used after converting an <see cref="RVA"/>
		/// to a <see cref="FileOffset"/>)</param>
		/// <param name="dataReader_offset">Offset of the PE image in <paramref name="dataReader_factory"/>. The converted
		/// <see cref="FileOffset"/>s are relative to this offset.</param>
		/// <param name="dataReader_length">Length of the PE image</param>
		/// <param name="owns_dataReader_factory">true if this instance can dispose of <paramref name="dataReader_factory"/></param>
		public Win32ResourcesPE(IRvaFileOffsetConverter rvaConverter, DataReaderFactory rsrcReader_factory, uint rsrcReader_offset, uint rsrcReader_length, bool owns_rsrcReader_factory, DataReaderFactory dataReader_factory, uint dataReader_offset, uint dataReader_length, bool owns_dataReader_factory) {
			this.rvaConverter = rvaConverter ?? throw new ArgumentNullException(nameof(rvaConverter));
			this.rsrcReader_factory = rsrcReader_factory ?? throw new ArgumentNullException(nameof(rsrcReader_factory));
			this.rsrcReader_offset = rsrcReader_offset;
			this.rsrcReader_length = rsrcReader_length;
			this.owns_rsrcReader_factory = owns_rsrcReader_factory;
			this.dataReader_factory = dataReader_factory ?? throw new ArgumentNullException(nameof(dataReader_factory));
			this.dataReader_offset = dataReader_offset;
			this.dataReader_length = dataReader_length;
			this.owns_dataReader_factory = owns_dataReader_factory;
			Initialize();
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="peImage">The PE image</param>
		public Win32ResourcesPE(IPEImage peImage)
			: this(peImage, null, 0, 0, false) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="peImage">The PE image</param>
		/// <param name="rsrcReader_factory">Reader for the whole Win32 resources section (usually
		/// the .rsrc section) or <c>null</c> if we should create one from the resource data
		/// directory in the optional header</param>
		/// <param name="rsrcReader_offset">Offset of resource section</param>
		/// <param name="rsrcReader_length">Length of resource section</param>
		/// <param name="owns_rsrcReader_factory">true if this instance can dispose of <paramref name="rsrcReader_factory"/></param>
		public Win32ResourcesPE(IPEImage peImage, DataReaderFactory? rsrcReader_factory, uint rsrcReader_offset, uint rsrcReader_length, bool owns_rsrcReader_factory) {
			rvaConverter = peImage ?? throw new ArgumentNullException(nameof(peImage));
			dataReader_factory = peImage.DataReaderFactory;
			dataReader_offset = 0;
			dataReader_length = dataReader_factory.Length;
			if (rsrcReader_factory is not null) {
				this.rsrcReader_factory = rsrcReader_factory;
				this.rsrcReader_offset = rsrcReader_offset;
				this.rsrcReader_length = rsrcReader_length;
				this.owns_rsrcReader_factory = owns_rsrcReader_factory;
			}
			else {
				var dataDir = peImage.ImageNTHeaders.OptionalHeader.DataDirectories[2];
				// ToFileOffset() returns 0 if the RVA is invalid
				if (dataDir.VirtualAddress != 0 && peImage.ToFileOffset(dataDir.VirtualAddress) != 0) {
					// Windows ignores the size, also if it's 0 or too small: read up to the end of the section
					uint size = dataDir.Size;
					foreach (var section in peImage.ImageSectionHeaders) {
						uint offset = unchecked(dataDir.VirtualAddress - section.VirtualAddress);
						uint sectionSize = peImage.IsFileImageLayout ? section.SizeOfRawData : section.LoadedVirtualSize;
						if (dataDir.VirtualAddress >= section.VirtualAddress && offset < sectionSize) {
							size = Math.Max(size, sectionSize - offset);
							break;
						}
					}
					var reader = peImage.CreateReader(dataDir.VirtualAddress, size);
					this.rsrcReader_factory = peImage.DataReaderFactory;
					this.rsrcReader_offset = reader.StartOffset;
					this.rsrcReader_length = reader.Length;
				}
				else {
					this.rsrcReader_factory = ByteArrayDataReaderFactory.Create(Array2.Empty<byte>(), filename: null);
					this.rsrcReader_offset = 0;
					this.rsrcReader_length = 0;
				}
			}
			Initialize();
		}

		void Initialize() {
			root.ReadOriginalValue = () => {
				var rsrcReader_factory = this.rsrcReader_factory;
				if (rsrcReader_factory is null)
					return null;    // It's disposed
				var reader = rsrcReader_factory.CreateReader(rsrcReader_offset, rsrcReader_length);
				return new ResourceDirectoryPE(0, new ResourceName("root"), this, ref reader);
			};
			root.Lock = theLock;
		}

		/// <summary>
		/// Creates a new data reader
		/// </summary>
		/// <param name="rva">RVA of data</param>
		/// <param name="size">Size of data</param>
		/// <returns></returns>
		public DataReader CreateReader(RVA rva, uint size) {
			// The total size isn't limited: this instance doesn't keep the data, and the same data can be read many times
			GetDataReaderInfo(rva, size, limitTotalSize: false, out var dataReaderFactory, out uint dataOffset, out uint dataLength);
			return dataReaderFactory.CreateReader(dataOffset, dataLength);
		}

		const uint maxDataWithZeros = 16 * 1024 * 1024;
		long totalDataWithZeros;

		internal void GetDataReaderInfo(RVA rva, uint size, out DataReaderFactory dataReaderFactory, out uint dataOffset, out uint dataLength) =>
			GetDataReaderInfo(rva, size, limitTotalSize: true, out dataReaderFactory, out dataOffset, out dataLength);

		void GetDataReaderInfo(RVA rva, uint size, bool limitTotalSize, out DataReaderFactory dataReaderFactory, out uint dataOffset, out uint dataLength) {
			// The end of the data can be in the zeros after the section's data (Windows maps the file). The total size is limited:
			// many entries of a small file can have the same data.
			if (rvaConverter is PEImage peImage && peImage.DataReaderFactory == dataReader_factory && size <= maxDataWithZeros &&
				peImage.EndsInZeros(rva, size) && (!limitTotalSize || Interlocked.Add(ref totalDataWithZeros, size) <= maxDataWithZeros) &&
				peImage.TryCreateReaderFactoryWithZeros(rva, size, keepFileOffset: false, out var factoryWithZeros, out dataOffset)) {
				dataReaderFactory = factoryWithZeros;
				dataLength = size;
				return;
			}
			// The file offset is relative to the start of the PE image, which is at dataReader_offset in dataReader_factory
			// ToFileOffset() returns 0 if the RVA is invalid. Resource data is never at RVA 0 (the DOS header).
			uint fileOffset = (uint)rvaConverter.ToFileOffset(rva);
			if (fileOffset != 0 && (ulong)fileOffset + size <= dataReader_length && (ulong)dataReader_offset + fileOffset + size <= dataReader_factory.Length) {
				dataReaderFactory = dataReader_factory;
				dataOffset = dataReader_offset + fileOffset;
				dataLength = size;
				return;
			}
			else {
				dataReaderFactory = ByteArrayDataReaderFactory.Create(Array2.Empty<byte>(), filename: null);
				dataOffset = 0;
				dataLength = 0;
			}
		}

		/// <inheritdoc/>
		protected override void Dispose(bool disposing) {
			if (!disposing)
				return;
			if (owns_dataReader_factory)
				dataReader_factory?.Dispose();
			if (owns_rsrcReader_factory)
				rsrcReader_factory?.Dispose();
			dataReader_factory = null!;
			rsrcReader_factory = null!;
			base.Dispose(disposing);
		}
	}
}
