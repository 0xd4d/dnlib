// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text;
using dnlib.IO;

namespace dnlib.DotNet.Resources {
	/// <summary>
	/// Creates resource data
	/// </summary>
	public class ResourceDataFactory {
		readonly ModuleDef module;
		readonly ModuleDefMD? moduleMD;
		// Each type is added with its original name and its real name (see GetRealTypeFullName())
		readonly Dictionary<string, UserResourceType> dict = new Dictionary<string, UserResourceType>(StringComparer.Ordinal);
		readonly List<UserResourceType> types = new List<UserResourceType>();
		readonly Dictionary<string, string?> asmNameToAsmFullName = new Dictionary<string, string?>(StringComparer.Ordinal);

		/// <summary>
		/// Gets the owner module
		/// </summary>
		protected ModuleDef Module => module;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">Owner module</param>
		public ResourceDataFactory(ModuleDef module) {
			this.module = module;
			moduleMD = module as ModuleDefMD;
		}

		/// <summary>
		/// Gets number of user data types
		/// </summary>
		public int Count => types.Count;

		/// <summary>
		/// Create null data
		/// </summary>
		/// <returns></returns>
		public BuiltInResourceData CreateNull() => new BuiltInResourceData(ResourceTypeCode.Null, null);

		/// <summary>
		/// Creates <see cref="string"/> data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData Create(string value) => new BuiltInResourceData(ResourceTypeCode.String, value);

		/// <summary>
		/// Creates <see cref="bool"/> data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData Create(bool value) => new BuiltInResourceData(ResourceTypeCode.Boolean, value);

		/// <summary>
		/// Creates <see cref="char"/> data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData Create(char value) => new BuiltInResourceData(ResourceTypeCode.Char, value);

		/// <summary>
		/// Creates <see cref="byte"/> data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData Create(byte value) => new BuiltInResourceData(ResourceTypeCode.Byte, value);

		/// <summary>
		/// Creates <see cref="sbyte"/> data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData Create(sbyte value) => new BuiltInResourceData(ResourceTypeCode.SByte, value);

		/// <summary>
		/// Creates <see cref="short"/> data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData Create(short value) => new BuiltInResourceData(ResourceTypeCode.Int16, value);

		/// <summary>
		/// Creates <see cref="ushort"/> data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData Create(ushort value) => new BuiltInResourceData(ResourceTypeCode.UInt16, value);

		/// <summary>
		/// Creates <see cref="int"/> data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData Create(int value) => new BuiltInResourceData(ResourceTypeCode.Int32, value);

		/// <summary>
		/// Creates <see cref="uint"/> data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData Create(uint value) => new BuiltInResourceData(ResourceTypeCode.UInt32, value);

		/// <summary>
		/// Creates <see cref="long"/> data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData Create(long value) => new BuiltInResourceData(ResourceTypeCode.Int64, value);

		/// <summary>
		/// Creates <see cref="ulong"/> data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData Create(ulong value) => new BuiltInResourceData(ResourceTypeCode.UInt64, value);

		/// <summary>
		/// Creates <see cref="float"/> data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData Create(float value) => new BuiltInResourceData(ResourceTypeCode.Single, value);

		/// <summary>
		/// Creates <see cref="double"/> data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData Create(double value) => new BuiltInResourceData(ResourceTypeCode.Double, value);

		/// <summary>
		/// Creates <see cref="decimal"/> data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData Create(decimal value) => new BuiltInResourceData(ResourceTypeCode.Decimal, value);

		/// <summary>
		/// Creates <see cref="DateTime"/> data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData Create(DateTime value) => new BuiltInResourceData(ResourceTypeCode.DateTime, value);

		/// <summary>
		/// Creates <see cref="TimeSpan"/> data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData Create(TimeSpan value) => new BuiltInResourceData(ResourceTypeCode.TimeSpan, value);

		/// <summary>
		/// Creates <see cref="byte"/> array data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData Create(byte[] value) => new BuiltInResourceData(ResourceTypeCode.ByteArray, value);

		/// <summary>
		/// Creates <see cref="Stream"/> data
		/// </summary>
		/// <param name="value">Value</param>
		/// <returns></returns>
		public BuiltInResourceData CreateStream(byte[] value) => new BuiltInResourceData(ResourceTypeCode.Stream, value);

		/// <summary>
		/// Creates serialized data
		/// </summary>
		/// <param name="value">Serialized data</param>
		/// <param name="format">Format of the serialized data</param>
		/// <param name="type">Type of serialized data</param>
		/// <returns></returns>
		public BinaryResourceData CreateSerialized(byte[] value, SerializationFormat format, UserResourceType type) => new BinaryResourceData(CreateUserResourceType(type.Name, true), value, format);

		/// <summary>
		/// Creates serialized data. The type is the type of the root object in the BinaryFormatter data. Some objects
		/// are serialized as another type that creates them when they're deserialized, eg. <see cref="Type"/>,
		/// <c>DBNull</c>, <c>Missing</c>, delegates and <c>MemberInfo</c>s (<c>System.UnitySerializationHolder</c>,
		/// <c>System.DelegateSerializationHolder</c>, <c>System.Reflection.MemberInfoSerializationHolder</c>).
		/// Then the type is the serialized type, and <c>System.Resources.ResourceReader</c> can't read the resource since
		/// it requires the type of the deserialized object. Use
		/// <see cref="CreateSerialized(byte[], SerializationFormat, UserResourceType)"/> with that type.
		/// </summary>
		/// <param name="value">Serialized data</param>
		/// <returns></returns>
		/// <exception cref="ApplicationException">The root type isn't found, eg. the data isn't valid BinaryFormatter data</exception>
		public BinaryResourceData CreateBinaryFormatterSerialized(byte[] value) {
			if (!GetSerializedTypeAndAssemblyName(value, out var assemblyName, out var typeName))
				throw new ApplicationException("Could not get serialized type name");
			string fullName = $"{typeName}, {assemblyName}";
			return new BinaryResourceData(CreateUserResourceType(fullName), value, SerializationFormat.BinaryFormatter);
		}

		// The assembly name that BinaryFormatter uses for the types it knows (SystemClass*, primitive types, string, object)
		const string SystemAssemblyName = "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
		// BinaryFormatter throws if a string isn't valid UTF-8
		static readonly UTF8Encoding strictUTF8 = new UTF8Encoding(false, true);
		// Index = PrimitiveTypeEnumeration. 4 (Currency) has no type, 17 (Null) and 18 (String) are only used by remoting messages.
		static readonly string?[] primitiveTypeNames = new string?[] {
			null, "System.Boolean", "System.Byte", "System.Char", null, "System.Decimal", "System.Double", "System.Int16",
			"System.Int32", "System.Int64", "System.SByte", "System.Single", "System.TimeSpan", "System.DateTime",
			"System.UInt16", "System.UInt32", "System.UInt64",
		};

		static string? GetPrimitiveTypeName(byte primitiveType) =>
			primitiveType < primitiveTypeNames.Length ? primitiveTypeNames[primitiveType] : null;

		// Reads the type and assembly name of the root object in the BinaryFormatter data ([MS-NRBF]). BinaryFormatter
		// writes it first, with the header's root id. BinaryFormatter finds it by id, so data with another object first
		// isn't supported. Nothing is deserialized. The other rules are the ones of .NET Framework's BinaryFormatter.
		static bool GetSerializedTypeAndAssemblyName(byte[] value, [NotNullWhen(true)] out string? assemblyName, [NotNullWhen(true)] out string? typeName) {
			assemblyName = null;
			typeName = null;
			try {
				var reader = ByteArrayDataReaderFactory.CreateReader(value);
				var decoder = strictUTF8.GetDecoder();
				// SerializedStreamHeader: RecordType, RootId, HeaderId, MajorVersion, MinorVersion.
				// Like BinaryFormatter, only a major version > 1 is rejected.
				reader.Position = 1;
				int rootId = reader.ReadInt32();
				reader.Position = 9;
				if (reader.ReadInt32() > 1)
					return false;
				reader.ReadInt32();

				Dictionary<int, string>? libraries = null;
				while (true) {
					byte recordType = reader.ReadByte();
					switch (recordType) {
					case 12: // BinaryLibrary: LibraryId, LibraryName
						int libraryId = reader.ReadInt32();
						(libraries ??= new Dictionary<int, string>())[libraryId] = ReadString(ref reader, decoder);
						break;

					case 2: // SystemClassWithMembers: ClassInfo
					case 3: // ClassWithMembers: ClassInfo, LibraryId
					case 4: // SystemClassWithMembersAndTypes: ClassInfo, MemberTypeInfo
					case 5: // ClassWithMembersAndTypes: ClassInfo, MemberTypeInfo, LibraryId
						if (!IsRootId(reader.ReadInt32(), rootId)) // ClassInfo: ObjectId, Name, MemberCount, MemberNames
							return false;
						string name = ReadString(ref reader, decoder);
						int memberCount = reader.ReadInt32();
						if (memberCount < 0)
							return false;
						for (int i = 0; i < memberCount; i++)
							ReadString(ref reader, decoder);
						if (recordType >= 4 && !SkipMemberTypeInfo(ref reader, decoder, memberCount))
							return false;
						if (recordType == 2 || recordType == 4) {
							assemblyName = SystemAssemblyName;
							typeName = name;
							return true;
						}
						if (!TryGetLibrary(libraries, reader.ReadInt32(), out assemblyName))
							return false;
						typeName = name;
						return true;

					case 6: // BinaryObjectString: ObjectId, Value
						if (!IsRootId(reader.ReadInt32(), rootId))
							return false;
						ReadString(ref reader, decoder);
						assemblyName = SystemAssemblyName;
						typeName = "System.String";
						return true;

					case 15: // ArraySinglePrimitive: ObjectId, Length, PrimitiveTypeEnum
					case 16: // ArraySingleObject: ObjectId, Length
					case 17: // ArraySingleString: ObjectId, Length
						if (!IsRootId(reader.ReadInt32(), rootId) || reader.ReadInt32() < 0)
							return false;
						string? elementTypeName = recordType switch {
							15 => GetPrimitiveTypeName(reader.ReadByte()),
							16 => "System.Object",
							_ => "System.String",
						};
						if (elementTypeName is null)
							return false;
						assemblyName = SystemAssemblyName;
						typeName = elementTypeName + "[]";
						return true;

					case 7: // BinaryArray
						return ReadBinaryArrayType(ref reader, decoder, libraries, rootId, out assemblyName, out typeName);

					// All other records can't be the first object record: 0 (header), 1 (ClassWithId, needs an earlier
					// class record), 8 (MemberPrimitiveTyped, .NET Framework's BinaryFormatter can't read it as the root),
					// 9 (MemberReference), 10/13/14 (null), 11 (MessageEnd), 18/19/20 (cross-AppDomain only),
					// 21/22 (remoting MethodCall/MethodReturn, BinaryFormatter doesn't read them in a stream)
					default:
						return false;
					}
				}
			}
			catch (DataReaderException) {
			}
			catch (DecoderFallbackException) {
			}
			assemblyName = null;
			typeName = null;
			return false;
		}

		// Reads a string like BinaryFormatter's BinaryReader.ReadString(): it uses one decoder for all strings, and
		// it doesn't flush it, so an incomplete UTF-8 sequence at the end of a string is continued by the next string.
		static string ReadString(ref DataReader reader, Decoder decoder) {
			int length = reader.Read7BitEncodedInt32();
			if (length < 0 || !reader.CanRead(length))
				throw new DataReaderException("Invalid string length");
			if (length == 0)
				return string.Empty;
			var bytes = reader.ReadBytes(length);
			var chars = new char[decoder.GetCharCount(bytes, 0, bytes.Length, false)];
			int charCount = decoder.GetChars(bytes, 0, bytes.Length, chars, 0, false);
			return new string(chars, 0, charCount);
		}

		// BinaryFormatter maps the id of an object record: a positive id stays, -1 is int.MaxValue - 1 (its first id in
		// the "old format"), other ids are negated. The header's root id isn't mapped, so a negative root id is never found.
		static bool IsRootId(int objectId, int rootId) {
			long mappedId = objectId > 0 ? objectId : objectId == -1 ? int.MaxValue - 1 : -(long)objectId;
			return mappedId == rootId;
		}

		// Checks the arguments of Array.CreateInstance(Type, int[] lengths[, int[] lowerBounds])
		static bool IsValidArray(int[] lengths, int[]? lowerBounds) {
			// At most 32 dimensions
			if (lengths.Length > 32)
				return false;
			for (int i = 0; i < lengths.Length; i++) {
				if (lengths[i] < 0)
					return false;
				// CLR 4 (.NET Framework 4.x): lower bound + length must be <= int.MaxValue (CLR 2 and .NET Core allow one more)
				if (lowerBounds is not null && (long)lowerBounds[i] + lengths[i] > int.MaxValue)
					return false;
			}
			return true;
		}

		// A library id of a class or array record must be > 0, a library record can have any id
		static bool TryGetLibrary(Dictionary<int, string>? libraries, int libraryId, [NotNullWhen(true)] out string? assemblyName) {
			assemblyName = null;
			return libraryId > 0 && libraries is not null && libraries.TryGetValue(libraryId, out assemblyName);
		}

		// BinaryArray: ObjectId, BinaryArrayTypeEnum, Rank, Lengths, LowerBounds (only *Offset), TypeEnum, AdditionalTypeInfo
		static bool ReadBinaryArrayType(ref DataReader reader, Decoder decoder, Dictionary<int, string>? libraries, int rootId, [NotNullWhen(true)] out string? assemblyName, [NotNullWhen(true)] out string? typeName) {
			assemblyName = null;
			typeName = null;
			if (!IsRootId(reader.ReadInt32(), rootId))
				return false;
			byte arrayType = reader.ReadByte();
			// Single, Jagged, Rectangular, SingleOffset, JaggedOffset, RectangularOffset
			if (arrayType > 5)
				return false;
			int rank = reader.ReadInt32();
			bool hasLowerBounds = arrayType >= 3;
			if (rank < 1 || (ulong)rank * (hasLowerBounds ? 8U : 4U) > reader.BytesLeft)
				return false;
			var lengths = new int[rank];
			for (int i = 0; i < rank; i++)
				lengths[i] = reader.ReadInt32();
			var lowerBounds = new int[rank];
			if (hasLowerBounds) {
				for (int i = 0; i < rank; i++)
					lowerBounds[i] = reader.ReadInt32();
			}

			string? elementTypeName;
			string? elementAssemblyName = SystemAssemblyName;
			switch (reader.ReadByte()) {
			case 0: // Primitive: PrimitiveTypeEnumeration
				elementTypeName = GetPrimitiveTypeName(reader.ReadByte());
				break;
			case 1: elementTypeName = "System.String"; break;
			case 2: elementTypeName = "System.Object"; break;
			case 3: // SystemClass: class name
				elementTypeName = ReadString(ref reader, decoder);
				break;
			case 4: // Class: ClassTypeInfo (TypeName, LibraryId)
				elementTypeName = ReadString(ref reader, decoder);
				if (!TryGetLibrary(libraries, reader.ReadInt32(), out elementAssemblyName))
					return false;
				break;
			case 5: elementTypeName = "System.Object[]"; break;
			case 6: elementTypeName = "System.String[]"; break;
			case 7: // PrimitiveArray: PrimitiveTypeEnumeration
				elementTypeName = GetPrimitiveTypeName(reader.ReadByte());
				if (elementTypeName is not null)
					elementTypeName += "[]";
				break;
			default:
				return false;
			}
			if (elementTypeName is null)
				return false;

			// BinaryFormatter creates a single or jagged array with lower bound 0 as an SZ array: it only uses the first
			// length. Else it calls Array.CreateInstance() with all lengths, and with the lower bounds if one of them
			// isn't 0. Rank 1 with a lower bound that isn't 0 is "[*]".
			bool isSingleOrJagged = arrayType != 2 && arrayType != 5;
			string arraySuffix;
			if (isSingleOrJagged && lowerBounds[0] == 0) {
				if (lengths[0] < 0)
					return false;
				arraySuffix = "[]";
			}
			else {
				bool useLowerBounds = false;
				foreach (var lowerBound in lowerBounds)
					useLowerBounds |= lowerBound != 0;
				if (!IsValidArray(lengths, useLowerBounds ? lowerBounds : null))
					return false;
				if (rank == 1)
					arraySuffix = useLowerBounds ? "[*]" : "[]";
				else
					arraySuffix = "[" + new string(',', rank - 1) + "]"; // rank <= 32 (IsValidArray)
			}
			assemblyName = elementAssemblyName;
			typeName = elementTypeName + arraySuffix;
			return true;
		}

		// MemberTypeInfo: a BinaryTypeEnumeration byte per member, then each member's additional info
		static bool SkipMemberTypeInfo(ref DataReader reader, Decoder decoder, int memberCount) {
			if (!reader.CanRead(memberCount))
				return false;
			var binaryTypes = reader.ReadBytes(memberCount);
			foreach (var binaryType in binaryTypes) {
				switch (binaryType) {
				case 0: // Primitive: PrimitiveTypeEnumeration
				case 7: // PrimitiveArray: PrimitiveTypeEnumeration
					reader.ReadByte();
					break;
				case 1: // String
				case 2: // Object
				case 5: // ObjectArray
				case 6: // StringArray
					break;
				case 3: // SystemClass: class name
					ReadString(ref reader, decoder);
					break;
				case 4: // Class: ClassTypeInfo (TypeName, LibraryId)
					ReadString(ref reader, decoder);
					reader.ReadInt32();
					break;
				default:
					return false;
				}
			}
			return true;
		}

		/// <summary>
		///	Creates a user type for a built-in resource type code.
		/// Useful when writing V1 resources.
		/// </summary>
		/// <param name="typeCode">The built-in resource type code</param>
		/// <returns>The user type or null if not supported</returns>
		public UserResourceType? CreateBuiltinResourceType(ResourceTypeCode typeCode) {
			// Boolean and Char aren't supported: V1 readers only read these types directly,
			// everything else is expected to be BinaryFormatter data
			string? typeName = typeCode switch {
				ResourceTypeCode.String => "System.String",
				ResourceTypeCode.Byte => "System.Byte",
				ResourceTypeCode.SByte => "System.SByte",
				ResourceTypeCode.Int16 => "System.Int16",
				ResourceTypeCode.UInt16 => "System.UInt16",
				ResourceTypeCode.Int32 => "System.Int32",
				ResourceTypeCode.UInt32 => "System.UInt32",
				ResourceTypeCode.Int64 => "System.Int64",
				ResourceTypeCode.UInt64 => "System.UInt64",
				ResourceTypeCode.Single => "System.Single",
				ResourceTypeCode.Double => "System.Double",
				ResourceTypeCode.Decimal => "System.Decimal",
				ResourceTypeCode.DateTime => "System.DateTime",
				ResourceTypeCode.TimeSpan => "System.TimeSpan",
				_ => null
			};
			if (typeName is null)
				return null;

			return CreateUserResourceType($"{typeName}, {module.CorLibTypes.AssemblyRef.FullName}", true);
		}

		/// <summary>
		/// Creates a user type. If the type already exists, the existing value is returned.
		/// </summary>
		/// <param name="fullName">Full name of type</param>
		/// <returns></returns>
		public UserResourceType CreateUserResourceType(string fullName) => CreateUserResourceType(fullName, false);

		/// <summary>
		/// Creates a user type. If the type already exists, the existing value is returned.
		/// </summary>
		/// <param name="fullName">Full name of type</param>
		/// <param name="useFullName">Use <paramref name="fullName"/> without converting it to a
		/// type in an existing assembly reference</param>
		/// <returns></returns>
		UserResourceType CreateUserResourceType(string fullName, bool useFullName) {
			if (dict.TryGetValue(fullName, out var type))
				return type;

			var newFullName = useFullName ? fullName : GetRealTypeFullName(fullName);
			// Another name could have the same real name
			if (!dict.TryGetValue(newFullName, out type)) {
				type = new UserResourceType(newFullName, ResourceTypeCode.UserTypes + types.Count);
				types.Add(type);
				dict[newFullName] = type;
			}
			dict[fullName] = type;
			return type;
		}

		string GetRealTypeFullName(string fullName) {
			var tr = TypeNameParser.ParseReflection(module, fullName, null);
			if (tr is null)
				return fullName;
			var asmRef = tr.DefinitionAssembly;
			if (asmRef is null)
				return fullName;

			var newFullName = fullName;

			string? assemblyName = GetRealAssemblyName(asmRef);
			if (!String2.IsNullOrEmpty(assemblyName))
				newFullName = $"{tr.ReflectionFullName}, {assemblyName}";

			return newFullName;
		}

		string? GetRealAssemblyName(IAssembly asm) {
			string assemblyName = asm.FullName;
			if (!asmNameToAsmFullName.TryGetValue(assemblyName, out var newAsmName))
				asmNameToAsmFullName[assemblyName] = newAsmName = TryGetRealAssemblyName(asm);
			return newAsmName;
		}

		string? TryGetRealAssemblyName(IAssembly asm) {
			var simpleName = asm.Name;
			if (simpleName == module.CorLibTypes.AssemblyRef.Name)
				return module.CorLibTypes.AssemblyRef.FullName;

			if (moduleMD is not null) {
				var asmRef = moduleMD.GetAssemblyRef(simpleName);
				if (asmRef is not null)
					return asmRef.FullName;
			}

			return GetAssemblyFullName(simpleName);
		}

		/// <summary>
		/// Converts an assembly simple name (eg. mscorlib) to the full name of the assembly,
		/// which includes the version, public key token, etc. Returns <c>null</c> if it's
		/// unknown.
		/// </summary>
		/// <param name="simpleName">Simple name of assembly</param>
		/// <returns></returns>
		protected virtual string? GetAssemblyFullName(string simpleName) => null;

		/// <summary>
		/// Gets all types sorted by <see cref="UserResourceType"/>
		/// </summary>
		/// <returns></returns>
		public List<UserResourceType> GetSortedTypes() {
			// It's already sorted by Code
			return new List<UserResourceType>(types);
		}
	}
}
