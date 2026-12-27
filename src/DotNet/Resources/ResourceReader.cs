// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;
using dnlib.IO;

namespace dnlib.DotNet.Resources {
	/// <summary>
	/// Thrown by <see cref="ResourceReader"/>
	/// </summary>
	public sealed class ResourceReaderException : Exception {
		/// <summary>
		/// Constructor
		/// </summary>
		public ResourceReaderException() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="msg">Message</param>
		public ResourceReaderException(string msg)
			: base(msg) {
		}
	}

	/// <summary>
	/// Gets called to create a <see cref="IResourceData"/> from serialized data. Returns <c>null</c>
	/// if a default <see cref="IResourceData"/> instance should be created.
	/// </summary>
	/// <param name="resourceDataFactory">ResourceDataFactory</param>
	/// <param name="type">Serialized type</param>
	/// <param name="serializedData">Serialized data</param>
	/// <param name="format">Format of the serialized data</param>
	/// <returns></returns>
	public delegate IResourceData? CreateResourceDataDelegate(ResourceDataFactory resourceDataFactory, UserResourceType type, byte[] serializedData, SerializationFormat format);

	/// <summary>
	/// Reads .NET resources
	/// </summary>
	public struct ResourceReader {
		DataReader reader;
		readonly uint baseFileOffset;
		readonly ResourceDataFactory resourceDataFactory;
		readonly CreateResourceDataDelegate? createResourceDataDelegate;

		ResourceReader(ResourceDataFactory resourceDataFactory, ref DataReader reader, CreateResourceDataDelegate? createResourceDataDelegate) {
			// The resources file starts at the current position, and its offsets are relative to that
			this.reader = reader.Slice(reader.Position);
			this.resourceDataFactory = resourceDataFactory;
			this.createResourceDataDelegate = createResourceDataDelegate;
			baseFileOffset = this.reader.StartOffset;
		}

		/// <summary>
		/// Returns true if it's possibly resources file data
		/// </summary>
		/// <param name="reader">Reader</param>
		/// <returns></returns>
		public static bool CouldBeResourcesFile(DataReader reader) =>
			reader.CanRead(4U) && reader.ReadUInt32() == 0xBEEFCACE;

		/// <summary>
		/// Reads a .NET resource
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="reader">Data of resource</param>
		/// <returns></returns>
		/// <exception cref="ResourceReaderException">The data is not a valid resources file</exception>
		public static ResourceElementSet Read(ModuleDef module, DataReader reader) => Read(module, reader, null);

		/// <summary>
		/// Reads a .NET resource
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="reader">Data of resource</param>
		/// <param name="createResourceDataDelegate">Call back that gets called to create a <see cref="IResourceData"/> instance. Can be null.</param>
		/// <returns></returns>
		/// <exception cref="ResourceReaderException">The data is not a valid resources file</exception>
		public static ResourceElementSet Read(ModuleDef module, DataReader reader, CreateResourceDataDelegate? createResourceDataDelegate) =>
			Read(new ResourceDataFactory(module), reader, createResourceDataDelegate);

		/// <summary>
		/// Reads a .NET resource
		/// </summary>
		/// <param name="resourceDataFactory">User type resource data factory</param>
		/// <param name="reader">Data of resource</param>
		/// <param name="createResourceDataDelegate">Call back that gets called to create a <see cref="IResourceData"/> instance. Can be null.</param>
		/// <returns></returns>
		/// <exception cref="ResourceReaderException">The data is not a valid resources file</exception>
		public static ResourceElementSet Read(ResourceDataFactory resourceDataFactory, DataReader reader, CreateResourceDataDelegate? createResourceDataDelegate) {
			try {
				return new ResourceReader(resourceDataFactory, ref reader, createResourceDataDelegate).Read();
			}
			catch (DataReaderException ex) {
				// Truncated or invalid data, eg. an offset or length past the end of the data
				throw new ResourceReaderException($"Invalid resources file: {ex.Message}");
			}
		}

		ResourceElementSet Read() {
			uint sig = reader.ReadUInt32();
			if (sig != 0xBEEFCACE)
				throw new ResourceReaderException($"Invalid resource sig: {sig:X8}");
			var resources = ReadHeader() ?? throw new ResourceReaderException("Invalid resource reader");
			resources.FormatVersion = reader.ReadInt32();
			if (resources.FormatVersion is not 2 and not 1)
				throw new ResourceReaderException($"Invalid resource version: {resources.FormatVersion}");
			int numResources = reader.ReadInt32();
			if (numResources < 0)
				throw new ResourceReaderException($"Invalid number of resources: {numResources}");
			int numUserTypes = reader.ReadInt32();
			if (numUserTypes < 0)
				throw new ResourceReaderException($"Invalid number of user types: {numUserTypes}");

			var userTypes = new List<UserResourceType>();
			for (int i = 0; i < numUserTypes; i++)
				userTypes.Add(new UserResourceType(reader.ReadSerializedString(), ResourceTypeCode.UserTypes + i));
			reader.Position = (reader.Position + 7) & ~7U;

			// Each resource has a 4-byte hash and a 4-byte name offset
			if ((uint)numResources > reader.BytesLeft / 8)
				throw new ResourceReaderException($"Invalid number of resources: {numResources}");
			var hashes = new int[numResources];
			for (int i = 0; i < numResources; i++)
				hashes[i] = reader.ReadInt32();
			var offsets = new int[numResources];
			for (int i = 0; i < numResources; i++)
				offsets[i] = reader.ReadInt32();

			// The CLR's ResourceReader can't read a file with one of these offsets (it throws when it reads the header),
			// so they're errors here too. Without the checks, an offset could wrap around to some other position in the
			// file.
			int dataSectionOffset = reader.ReadInt32();
			uint nameBaseOffset = reader.Position;
			if (dataSectionOffset < 0 || (uint)dataSectionOffset < nameBaseOffset)
				throw new ResourceReaderException($"Invalid data section offset: {dataSectionOffset}");
			uint dataBaseOffset = (uint)dataSectionOffset;
			long end = reader.Length;

			var infos = new List<ResourceInfo>(numResources);

			// Valid writers don't make names and data overlap, though the CLR tolerates it, so limit them
			// to the size of the file. A small file could otherwise use many GBs since all entries could
			// use the same data.
			ulong totalBytes = 0;
			// A name can be used more than once. The CLR's ResourceManager searches the table (sorted by the hashes of the
			// names) for the name's hash and uses the first resource with that hash and name, so that's the one that is
			// kept. If no resource has the correct hash, ResourceManager doesn't find the name: the first one is kept.
			var names = new Dictionary<string, ResourceInfo>(StringComparer.Ordinal);
			for (int i = 0; i < numResources; i++) {
				// The CLR only throws when it reads this resource, it can read the other resources
				// (an invalid resource's name isn't read, so it isn't added to totalBytes)
				if (!TryReadNameAndDataOffset(offsets[i], nameBaseOffset, dataBaseOffset, out var name, out bool isValidName, out uint dataOffset)) {
					resources.HasInvalidResources = true;
					continue;
				}
				totalBytes += (uint)name.Length * 2;
				if (totalBytes > reader.Length)
					throw new ResourceReaderException("Resource names and data use more bytes than the file has");
				var info = new ResourceInfo(name, dataOffset, hasCorrectHash: isValidName && hashes[i] == unchecked((int)ResourceWriter.Hash(name)));
				if (!names.TryGetValue(name, out var firstInfo))
					names.Add(name, info);
				else if (!firstInfo.hasCorrectHash && info.hasCorrectHash) {
					firstInfo.isDuplicate = true;
					names[name] = info;
				}
				else
					info.isDuplicate = true;
				infos.Add(info);
			}

			// A stable sort (List<T>.Sort() isn't): resources that use the same data keep their order
			infos = [.. infos.OrderBy(a => a.offset)];
			var dataOffsets = new DataOffsets([.. infos.Select(a => (long)a.offset)], end);
			for (int i = 0; i < infos.Count; i++) {
				var info = infos[i];
				// It's still in the list since its offset is where the previous data ends
				if (info.isDuplicate)
					continue;
				var element = new ResourceElement();
				element.Name = info.name;
				reader.Position = info.offset;
				try {
					element.ResourceData = resources.FormatVersion == 1
						? ReadResourceDataV1(userTypes, resources.ReaderType, dataOffsets)
						: ReadResourceDataV2(userTypes, resources.ReaderType, dataOffsets);
				}
				catch (Exception ex) when (ex is DataReaderException or ResourceReaderException) {
					// The CLR can read the other resources
					resources.HasInvalidResources = true;
					// Data can have been read before it failed, and many resources can use the same data
					totalBytes += reader.Position - info.offset;
					if (totalBytes > reader.Length)
						throw new ResourceReaderException("Resource names and data use more bytes than the file has");
					continue;
				}
				totalBytes += reader.Position - info.offset;
				if (totalBytes > reader.Length)
					throw new ResourceReaderException("Resource names and data use more bytes than the file has");
				element.ResourceData.StartOffset = baseFileOffset + (FileOffset)info.offset;
				element.ResourceData.EndOffset = baseFileOffset + (FileOffset)reader.Position;

				resources.Add(element);
			}

			return resources;
		}

		// Returns false if the resource is invalid. dataOffset is the position of its data in the file. isValidName is false
		// if the name has an odd number of bytes: the CLR doesn't find it in an embedded resource.
		bool TryReadNameAndDataOffset(int nameOffset, uint nameBaseOffset, uint dataBaseOffset, [NotNullWhen(true)] out string? name, out bool isValidName, out uint dataOffset) {
			name = null;
			isValidName = false;
			dataOffset = 0;
			// The name is before the data section
			if (nameOffset < 0 || (uint)nameOffset > dataBaseOffset - nameBaseOffset)
				return false;
			try {
				reader.Position = nameBaseOffset + (uint)nameOffset;
				int nameLength = reader.Read7BitEncodedInt32();
				// The data offset is after the name
				if (nameLength < 0 || (ulong)(uint)nameLength + 4 > reader.BytesLeft)
					return false;
				// Read the data offset first: many invalid resources can use the same long name
				uint namePosition = reader.Position;
				reader.Position += (uint)nameLength;
				int offset = reader.ReadInt32();
				if (offset < 0 || offset >= (long)reader.Length - dataBaseOffset)
					return false;
				reader.Position = namePosition;
				// Not Encoding.Unicode: it replaces unpaired surrogates, and names with different ones would be the same name
				name = reader.ReadUtf16String(nameLength / 2);
				isValidName = nameLength % 2 == 0;
				dataOffset = dataBaseOffset + (uint)offset;
				return true;
			}
			catch (DataReaderException) {
				return false;
			}
		}

		sealed class ResourceInfo {
			public readonly string name;
			public readonly uint offset;
			public readonly bool hasCorrectHash;
			public bool isDuplicate;
			public ResourceInfo(string name, uint offset, bool hasCorrectHash) {
				this.name = name;
				this.offset = offset;
				this.hasCorrectHash = hasCorrectHash;
			}
			public override string ToString() => $"{offset:X8} - {name}";
		}

		// The data offsets of all resources, sorted
		readonly struct DataOffsets {
			readonly long[] offsets;
			readonly long end;

			public DataOffsets(long[] offsets, long end) {
				this.offsets = offsets;
				this.end = end;
			}

			// Returns the first data offset that isn't before position, or the end of the data if there's none.
			// The size of a user type's serialized data isn't stored: it ends where the next resource's data starts.
			// Resources can use the same data or start inside other data, eg. inside a 2-byte type code. The CLR
			// doesn't care since it deserializes the object from the stream without a size (only GetResourceData()
			// throws), so the data ends at the first offset that isn't before the end of the type code. An offset
			// at the end of the type code is the end too: the data is empty.
			public long GetEndOfData(long position) {
				int lo = 0, hi = offsets.Length - 1;
				while (lo <= hi) {
					int mid = lo + ((hi - lo) >> 1);
					if (offsets[mid] < position)
						lo = mid + 1;
					else
						hi = mid - 1;
				}
				return lo < offsets.Length ? offsets[lo] : end;
			}
		}

		IResourceData ReadResourceDataV2(List<UserResourceType> userTypes, ResourceReaderType readerType, DataOffsets dataOffsets) {
			uint code = reader.Read7BitEncodedUInt32();
			switch (unchecked((ResourceTypeCode)code)) {
			case ResourceTypeCode.Null: return resourceDataFactory.CreateNull();
			case ResourceTypeCode.String: return resourceDataFactory.Create(reader.ReadSerializedString());
			case ResourceTypeCode.Boolean: return resourceDataFactory.Create(reader.ReadBoolean());
			case ResourceTypeCode.Char: return resourceDataFactory.Create(reader.ReadChar());
			case ResourceTypeCode.Byte: return resourceDataFactory.Create(reader.ReadByte());
			case ResourceTypeCode.SByte: return resourceDataFactory.Create(reader.ReadSByte());
			case ResourceTypeCode.Int16: return resourceDataFactory.Create(reader.ReadInt16());
			case ResourceTypeCode.UInt16: return resourceDataFactory.Create(reader.ReadUInt16());
			case ResourceTypeCode.Int32: return resourceDataFactory.Create(reader.ReadInt32());
			case ResourceTypeCode.UInt32: return resourceDataFactory.Create(reader.ReadUInt32());
			case ResourceTypeCode.Int64: return resourceDataFactory.Create(reader.ReadInt64());
			case ResourceTypeCode.UInt64: return resourceDataFactory.Create(reader.ReadUInt64());
			case ResourceTypeCode.Single: return resourceDataFactory.Create(reader.ReadSingle());
			case ResourceTypeCode.Double: return resourceDataFactory.Create(reader.ReadDouble());
			case ResourceTypeCode.Decimal: return resourceDataFactory.Create(reader.ReadDecimal());
			case ResourceTypeCode.DateTime: return resourceDataFactory.Create(ReadDateTimeV2());
			case ResourceTypeCode.TimeSpan: return resourceDataFactory.Create(new TimeSpan(reader.ReadInt64()));
			case ResourceTypeCode.ByteArray: return resourceDataFactory.Create(reader.ReadBytes(reader.ReadInt32()));
			case ResourceTypeCode.Stream: return resourceDataFactory.CreateStream(reader.ReadBytes(reader.ReadInt32()));
			default:
				int userTypeIndex = unchecked((int)(code - (uint)ResourceTypeCode.UserTypes));
				if (userTypeIndex < 0 || userTypeIndex >= userTypes.Count)
					throw new ResourceReaderException($"Invalid resource data code: {code}");
				return ReadSerializedObject(dataOffsets, readerType, userTypes[userTypeIndex]);
			}
		}

		IResourceData ReadResourceDataV1(List<UserResourceType> userTypes, ResourceReaderType readerType, DataOffsets dataOffsets) {
			int typeIndex = reader.Read7BitEncodedInt32();
			if (typeIndex == -1)
				return resourceDataFactory.CreateNull();
			if (typeIndex < 0 || typeIndex >= userTypes.Count)
				throw new ResourceReaderException($"Invalid resource type index: {typeIndex}");
			var type = userTypes[typeIndex];
			var commaIndex = type.Name.IndexOf(',');
			// Type.GetType() ignores white space before the name
			string actualName = (commaIndex == -1 ? type.Name : type.Name.Remove(commaIndex)).TrimStart();
			return actualName switch {
				"System.String" => resourceDataFactory.Create(reader.ReadSerializedString()),
				"System.Int32" => resourceDataFactory.Create(reader.ReadInt32()),
				"System.Byte" => resourceDataFactory.Create(reader.ReadByte()),
				"System.SByte" => resourceDataFactory.Create(reader.ReadSByte()),
				"System.Int16" => resourceDataFactory.Create(reader.ReadInt16()),
				"System.Int64" => resourceDataFactory.Create(reader.ReadInt64()),
				"System.UInt16" => resourceDataFactory.Create(reader.ReadUInt16()),
				"System.UInt32" => resourceDataFactory.Create(reader.ReadUInt32()),
				"System.UInt64" => resourceDataFactory.Create(reader.ReadUInt64()),
				"System.Single" => resourceDataFactory.Create(reader.ReadSingle()),
				"System.Double" => resourceDataFactory.Create(reader.ReadDouble()),
				"System.DateTime" => resourceDataFactory.Create(ReadDateTimeV1()),
				"System.TimeSpan" => resourceDataFactory.Create(new TimeSpan(reader.ReadInt64())),
				"System.Decimal" => resourceDataFactory.Create(reader.ReadDecimal()),
				_ => ReadSerializedObject(dataOffsets, readerType, type),
			};
		}

		DateTime ReadDateTimeV2() {
			long value = reader.ReadInt64();
			try {
				return DateTime.FromBinary(value);
			}
			catch (ArgumentException) {
				throw new ResourceReaderException($"Invalid DateTime value: {value:X16}");
			}
		}

		DateTime ReadDateTimeV1() {
			long value = reader.ReadInt64();
			try {
				return new DateTime(value);
			}
			catch (ArgumentException) {
				throw new ResourceReaderException($"Invalid DateTime value: {value:X16}");
			}
		}

		IResourceData ReadSerializedObject(DataOffsets dataOffsets, ResourceReaderType readerType, UserResourceType type) {
			byte[] serializedData;
			IResourceData? res;
			switch (readerType) {
			case ResourceReaderType.ResourceReader:
				long serializedLength = dataOffsets.GetEndOfData(reader.Position) - reader.Position;
				if (serializedLength > int.MaxValue)
					throw new ResourceReaderException($"Invalid length of serialized data: {serializedLength:X}");
				serializedData = reader.ReadBytes((int)serializedLength);
				res = createResourceDataDelegate?.Invoke(resourceDataFactory, type, serializedData, SerializationFormat.BinaryFormatter);
				return res ?? resourceDataFactory.CreateSerialized(serializedData, SerializationFormat.BinaryFormatter, type);
			case ResourceReaderType.DeserializingResourceReader: {
				var format = (SerializationFormat)reader.Read7BitEncodedInt32();
				if (format is < SerializationFormat.BinaryFormatter or > SerializationFormat.ActivatorStream)
					throw new ResourceReaderException($"Invalid serialization format: {format}");
				int length = reader.Read7BitEncodedInt32();
				Debug2.AssertInput(length == dataOffsets.GetEndOfData(reader.Position) - reader.Position);
				serializedData = reader.ReadBytes(length);
				res = createResourceDataDelegate?.Invoke(resourceDataFactory, type, serializedData, format);
				return res ?? resourceDataFactory.CreateSerialized(serializedData, format, type);
			}
			default:
				throw new ResourceReaderException($"Invalid reader type: {readerType}");
			}
		}

		ResourceElementSet? ReadHeader() {
			int headerVersion = reader.ReadInt32();
			if (headerVersion < 0)
				throw new ResourceReaderException($"Invalid header version: {headerVersion}");
			int headerSize = reader.ReadInt32();
			if (headerSize < 0)
				throw new ResourceReaderException($"Invalid header size: {headerSize:X8}");
			// The CLR's reader skips a newer header. The ResourceManager also reads the two names in it, and it creates
			// the DeserializingResourceReader if it's that name. The data then has another format. Else the resources are
			// read with the CLR's reader. The writer writes a version 1 header.
			if (headerVersion > 1) {
				if ((uint)headerSize > reader.BytesLeft)
					throw new ResourceReaderException($"Invalid header size: {headerSize:X8}");
				var namesReader = reader;
				reader.Position += (uint)headerSize;
				if (ReadDeserializingReaderNames(ref namesReader) is ResourceElementSet deserializingResources)
					return deserializingResources;
				var defaultResources = ResourceElementSet.CreateForResourceReader(new Version(4, 0, 0, 0));
				return new ResourceElementSet(defaultResources.ResourceReaderTypeName, defaultResources.ResourceSetTypeName, ResourceReaderType.ResourceReader);
			}

			string resourceReaderTypeName = reader.ReadSerializedString();
			string resourceSetTypeName = reader.ReadSerializedString();

			var readerType = ResourceElementSet.GetReaderType(resourceReaderTypeName);
			if (readerType is null)
				return null;

			return new ResourceElementSet(resourceReaderTypeName, resourceSetTypeName, readerType.Value);
		}

		static ResourceElementSet? ReadDeserializingReaderNames(ref DataReader reader) {
			try {
				string resourceReaderTypeName = reader.ReadSerializedString();
				if (ResourceElementSet.GetReaderType(resourceReaderTypeName) != ResourceReaderType.DeserializingResourceReader)
					return null;
				return new ResourceElementSet(resourceReaderTypeName, reader.ReadSerializedString(), ResourceReaderType.DeserializingResourceReader);
			}
			catch (IOException) {
				// A newer header doesn't have to have the names
				return null;
			}
		}
	}
}
