// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.Serialization;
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
			var resources = ReadHeader();
			if (resources is null)
				throw new ResourceReaderException("Invalid resource reader");
			resources.FormatVersion = reader.ReadInt32();
			if (resources.FormatVersion != 2 && resources.FormatVersion != 1)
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

			long baseOffset = reader.Position;
			long dataBaseOffset = reader.ReadInt32();
			long nameBaseOffset = reader.Position;
			long end = reader.Length;

			var infos = new List<ResourceInfo>(numResources);

			// Valid writers don't make names and data overlap, though the CLR tolerates it, so limit them
			// to the size of the file. A small file could otherwise use many GBs since all entries could
			// use the same data.
			ulong totalBytes = 0;
			// A name can be used more than once. The CLR's ResourceManager uses the first one in the table (sorted by the
			// hashes of the names), so that's the one that is kept.
			var names = new HashSet<string>(StringComparer.Ordinal);
			for (int i = 0; i < numResources; i++) {
				reader.Position = (uint)(nameBaseOffset + offsets[i]);
				int nameLength = reader.Read7BitEncodedInt32();
				if (nameLength < 0)
					throw new ResourceReaderException($"Invalid resource name length: {nameLength}");
				totalBytes += (uint)nameLength;
				if (totalBytes > reader.Length)
					throw new ResourceReaderException("Resource names and data use more bytes than the file has");
				var name = reader.ReadString(nameLength, Encoding.Unicode);
				long offset = dataBaseOffset + reader.ReadInt32();
				infos.Add(new ResourceInfo(name, offset, isDuplicate: !names.Add(name)));
			}

			// A stable sort (List<T>.Sort() isn't): resources that use the same data keep their order
			infos = infos.OrderBy(a => a.offset).ToList();
			// The data ends where the next data starts. Resources that use the same data have the same
			// offset, so it's the next offset that is different.
			var nextDataOffsets = new long[infos.Count];
			for (int i = infos.Count - 1; i >= 0; i--) {
				if (i == infos.Count - 1)
					nextDataOffsets[i] = end;
				else
					nextDataOffsets[i] = infos[i + 1].offset != infos[i].offset ? infos[i + 1].offset : nextDataOffsets[i + 1];
			}
			for (int i = 0; i < infos.Count; i++) {
				var info = infos[i];
				// It's still in the list since its offset is where the previous data ends
				if (info.isDuplicate)
					continue;
				var element = new ResourceElement();
				element.Name = info.name;
				reader.Position = (uint)info.offset;
				int size = (int)(nextDataOffsets[i] - info.offset);
				element.ResourceData = resources.FormatVersion == 1
					? ReadResourceDataV1(userTypes, resources.ReaderType, size)
					: ReadResourceDataV2(userTypes, resources.ReaderType, size);
				totalBytes += reader.Position - (uint)info.offset;
				if (totalBytes > reader.Length)
					throw new ResourceReaderException("Resource names and data use more bytes than the file has");
				element.ResourceData.StartOffset = baseFileOffset + (FileOffset)info.offset;
				element.ResourceData.EndOffset = baseFileOffset + (FileOffset)reader.Position;

				resources.Add(element);
			}

			return resources;
		}

		sealed class ResourceInfo {
			public readonly string name;
			public readonly long offset;
			public readonly bool isDuplicate;
			public ResourceInfo(string name, long offset, bool isDuplicate) {
				this.name = name;
				this.offset = offset;
				this.isDuplicate = isDuplicate;
			}
			public override string ToString() => $"{offset:X8} - {name}";
		}

		IResourceData ReadResourceDataV2(List<UserResourceType> userTypes, ResourceReaderType readerType, int size) {
			uint endPos = reader.Position + (uint)size;
			uint code = reader.Read7BitEncodedUInt32();
			switch ((ResourceTypeCode)code) {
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
				int userTypeIndex = (int)(code - (uint)ResourceTypeCode.UserTypes);
				if (userTypeIndex < 0 || userTypeIndex >= userTypes.Count)
					throw new ResourceReaderException($"Invalid resource data code: {code}");
				return ReadSerializedObject(endPos, readerType, userTypes[userTypeIndex]);
			}
		}

		IResourceData ReadResourceDataV1(List<UserResourceType> userTypes, ResourceReaderType readerType, int size) {
			uint endPos = reader.Position + (uint)size;
			int typeIndex = reader.Read7BitEncodedInt32();
			if (typeIndex == -1)
				return resourceDataFactory.CreateNull();
			if (typeIndex < 0 || typeIndex >= userTypes.Count)
				throw new ResourceReaderException($"Invalid resource type index: {typeIndex}");
			var type = userTypes[typeIndex];
			var commaIndex = type.Name.IndexOf(',');
			string actualName = commaIndex == -1 ? type.Name : type.Name.Remove(commaIndex);
			switch (actualName) {
			case "System.String": return resourceDataFactory.Create(reader.ReadSerializedString());
			case "System.Int32": return resourceDataFactory.Create(reader.ReadInt32());
			case "System.Byte": return resourceDataFactory.Create(reader.ReadByte());
			case "System.SByte": return resourceDataFactory.Create(reader.ReadSByte());
			case "System.Int16": return resourceDataFactory.Create(reader.ReadInt16());
			case "System.Int64": return resourceDataFactory.Create(reader.ReadInt64());
			case "System.UInt16": return resourceDataFactory.Create(reader.ReadUInt16());
			case "System.UInt32": return resourceDataFactory.Create(reader.ReadUInt32());
			case "System.UInt64": return resourceDataFactory.Create(reader.ReadUInt64());
			case "System.Single": return resourceDataFactory.Create(reader.ReadSingle());
			case "System.Double": return resourceDataFactory.Create(reader.ReadDouble());
			case "System.DateTime": return resourceDataFactory.Create(ReadDateTimeV1());
			case "System.TimeSpan": return resourceDataFactory.Create(new TimeSpan(reader.ReadInt64()));
			case "System.Decimal": return resourceDataFactory.Create(reader.ReadDecimal());
			default:
				return ReadSerializedObject(endPos, readerType, type);
			}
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

		IResourceData ReadSerializedObject(uint endPos, ResourceReaderType readerType, UserResourceType type) {
			byte[] serializedData;
			IResourceData? res;
			switch (readerType) {
			case ResourceReaderType.ResourceReader:
				serializedData = reader.ReadBytes((int)(endPos - reader.Position));
				res = createResourceDataDelegate?.Invoke(resourceDataFactory, type, serializedData, SerializationFormat.BinaryFormatter);
				return res ?? resourceDataFactory.CreateSerialized(serializedData, SerializationFormat.BinaryFormatter, type);
			case ResourceReaderType.DeserializingResourceReader: {
				var format = (SerializationFormat)reader.Read7BitEncodedInt32();
				if (format < SerializationFormat.BinaryFormatter || format > SerializationFormat.ActivatorStream)
					throw new ResourceReaderException($"Invalid serialization format: {format}");
				int length = reader.Read7BitEncodedInt32();
				Debug2.Assert(length == (int)(endPos - reader.Position));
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
			// The CLR skips a newer header (it has no reader type) and reads the resources with its own reader. The writer
			// writes a version 1 header with the names of the CLR's reader and resource set.
			if (headerVersion > 1) {
				if ((uint)headerSize > reader.BytesLeft)
					throw new ResourceReaderException($"Invalid header size: {headerSize:X8}");
				reader.Position += (uint)headerSize;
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
	}
}
