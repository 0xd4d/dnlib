// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;

namespace dnlib.DotNet.Resources {
	/// <summary>
	/// Writes .NET resources
	/// </summary>
	public sealed class ResourceWriter {
		readonly BinaryWriter writer;
		readonly ResourceElementSet resources;
		List<ResourceElement> elements = [];
		readonly ResourceDataFactory typeCreator;
		readonly Dictionary<IResourceData, UserResourceType> dataToNewType = [];

		ResourceWriter(ResourceDataFactory typeCreator, Stream stream, ResourceElementSet resources) {
			this.typeCreator = typeCreator;
			writer = new BinaryWriter(stream, ResourceBinaryWriter.StringEncoding);
			this.resources = resources;
		}

		/// <summary>
		/// Write .NET resources
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="stream">Output stream</param>
		/// <param name="resources">.NET resources</param>
		public static void Write(ModuleDef module, Stream stream, ResourceElementSet resources) =>
			new ResourceWriter(new ResourceDataFactory(module), stream, resources).Write();

		/// <summary>
		/// Write .NET resources
		/// </summary>
		/// <param name="typeCreator">User type factory</param>
		/// <param name="stream">Output stream</param>
		/// <param name="resources">.NET resources</param>
		public static void Write(ResourceDataFactory typeCreator, Stream stream, ResourceElementSet resources) =>
			new ResourceWriter(typeCreator, stream, resources).Write();

		/// <summary>
		/// Write .NET resources
		/// </summary>
		/// <param name="module">Not used</param>
		/// <param name="typeCreator">User type factory</param>
		/// <param name="stream">Output stream</param>
		/// <param name="resources">.NET resources</param>
		[Obsolete("Use " + nameof(Write) + "(ResourceDataFactory, Stream, ResourceElementSet) instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static void Write(ModuleDef module, ResourceDataFactory typeCreator, Stream stream, ResourceElementSet resources) =>
			Write(typeCreator, stream, resources);

		// An element can be renamed after it was added to the set. If there are elements with the same name, only the last
		// one is written, as if it had replaced the others: .NET's ResourceSet can't read a file with both, and
		// ResourceManager would find any of them.
		static List<ResourceElement> GetElements(ResourceElementSet resources) {
			var elements = new List<ResourceElement>(resources.Count);
			var nameToIndex = new Dictionary<string, int>(resources.Count, StringComparer.Ordinal);
			foreach (var info in resources.ResourceElements) {
				if (nameToIndex.TryGetValue(info.Name, out int index))
					elements[index] = info;
				else {
					nameToIndex.Add(info.Name, elements.Count);
					elements.Add(info);
				}
			}
			return elements;
		}

		void Write() {
			if (resources.FormatVersion is not 1 and not 2)
				throw new ArgumentException($"Invalid format version: {resources.FormatVersion}", nameof(resources));

			elements = GetElements(resources);
			InitializeUserTypes(resources.FormatVersion);

			// The padding and the data section offset are relative to the start of the resources, which isn't the start
			// of the stream if the caller has already written something to it
			long startPosition = writer.BaseStream.Position;
			writer.Write(0xBEEFCACE);
			writer.Write(1);
			WriteReaderType();
			writer.Write(resources.FormatVersion);
			writer.Write(elements.Count);
			writer.Write(typeCreator.Count);
			foreach (var userType in typeCreator.GetSortedTypes())
				writer.Write(userType.Name);
			int extraBytes = 8 - ((int)(writer.BaseStream.Position - startPosition) & 7);
			if (extraBytes != 8) {
				for (int i = 0; i < extraBytes; i++)
					writer.Write((byte)'X');
			}

			var nameOffsetStream = new MemoryStream();
			var nameOffsetWriter = new ResourceBinaryWriter(nameOffsetStream);
			var dataStream = new MemoryStream();
			var dataWriter = new ResourceBinaryWriter(dataStream) {
				FormatVersion = resources.FormatVersion,
				ReaderType = resources.ReaderType,
			};
			var hashes = new int[elements.Count];
			var offsets = new int[elements.Count];
			int index = 0;
			foreach (var info in elements) {
				offsets[index] = (int)nameOffsetWriter.BaseStream.Position;
				hashes[index] = unchecked((int)Hash(info.Name));
				index++;
				// Encoding.Unicode replaces unpaired surrogates, and names with different ones would be the same name
				nameOffsetWriter.Write7BitEncodedInt(checked(info.Name.Length * 2));
				foreach (var c in info.Name)
					nameOffsetWriter.Write((ushort)c);
				nameOffsetWriter.Write((int)dataWriter.BaseStream.Position);
				WriteData(dataWriter, info);
			}

			Array.Sort(hashes, offsets);
			foreach (var hash in hashes)
				writer.Write(hash);
			foreach (var offset in offsets)
				writer.Write(offset);
			writer.Write((int)(writer.BaseStream.Position - startPosition) + (int)nameOffsetStream.Length + 4);
			writer.Write(nameOffsetStream.ToArray());
			writer.Write(dataStream.ToArray());
		}

		void WriteData(ResourceBinaryWriter writer, ResourceElement info) {
			var code = GetResourceType(info.ResourceData, writer.FormatVersion);
			writer.Write7BitEncodedInt((int)code);
			info.ResourceData.WriteData(writer);
		}

		ResourceTypeCode GetResourceType(IResourceData data, int formatVersion) {
			if (formatVersion == 1) {
				if (data.Code == ResourceTypeCode.Null)
					return (ResourceTypeCode)(-1);
				return (ResourceTypeCode)(dataToNewType[data].Code - ResourceTypeCode.UserTypes);
			}

			if (data is BuiltInResourceData)
				return data.Code;

			return dataToNewType[data].Code;
		}

		internal static uint Hash(string key) {
			uint val = 0x1505;
			foreach (var c in key)
				val = unchecked((val << 5) + val) ^ (uint)c;
			return val;
		}

		void InitializeUserTypes(int formatVersion) {
			foreach (var resource in elements) {
				UserResourceType? newType;
				if (formatVersion == 1 && resource.ResourceData is BuiltInResourceData builtinData) {
					// V1 writes null as type index -1, which has no entry in the type table
					if (builtinData.Code == ResourceTypeCode.Null)
						continue;
					newType = typeCreator.CreateBuiltinResourceType(builtinData.Code);
					if (newType is null)
						throw new NotSupportedException($"Unsupported resource type: {builtinData.Code} in format version 1 resource");
				}
				else if (resource.ResourceData is UserResourceData userData)
					newType = typeCreator.CreateUserResourceType(userData.TypeName);
				else
					continue;
				dataToNewType[resource.ResourceData] = newType;
			}
		}

		void WriteReaderType() {
			var memStream = new MemoryStream();
			var headerWriter = new BinaryWriter(memStream, ResourceBinaryWriter.StringEncoding);
			// Both names are always set: see the factory methods of ResourceElementSet
			headerWriter.Write(resources.ResourceReaderTypeName);
			headerWriter.Write(resources.ResourceSetTypeName);
			writer.Write((int)memStream.Position);
			writer.Write(memStream.ToArray());
		}
	}
}
