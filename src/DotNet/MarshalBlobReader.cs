// dnlib: See LICENSE.txt for more info

using dnlib.IO;

namespace dnlib.DotNet {
	/// <summary>
	/// Reads <see cref="MarshalType"/>s
	/// </summary>
	public struct MarshalBlobReader {
		readonly ModuleDef module;
		DataReader reader;
		readonly uint startPosition;
		readonly GenericParamContext gpContext;
		// true if the blob is in the module's metadata: its type names are the names the types had when the module was loaded
		readonly bool isOriginalData;

		/// <summary>
		/// Reads a <see cref="MarshalType"/> from the <c>#Blob</c> heap
		/// </summary>
		/// <param name="module">Module</param>
		/// <param name="sig">Blob offset</param>
		/// <returns>A new <see cref="MarshalType"/> instance</returns>
		public static MarshalType Read(ModuleDefMD module, uint sig) => Read(module, sig, new GenericParamContext());

		/// <summary>
		/// Reads a <see cref="MarshalType"/> from the <c>#Blob</c> heap
		/// </summary>
		/// <param name="module">Module</param>
		/// <param name="sig">Blob offset</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="MarshalType"/> instance</returns>
		public static MarshalType Read(ModuleDefMD module, uint sig, GenericParamContext gpContext) {
			var reader = module.BlobStream.CreateReader(sig);
			return new MarshalBlobReader(module, ref reader, gpContext, isOriginalData: true).Read();
		}

		/// <summary>
		/// Reads a <see cref="MarshalType"/> from <paramref name="data"/>
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="data">Marshal data</param>
		/// <returns>A new <see cref="MarshalType"/> instance</returns>
		public static MarshalType Read(ModuleDef module, byte[] data) => Read(module, ByteArrayDataReaderFactory.CreateReader(data), new GenericParamContext());

		/// <summary>
		/// Reads a <see cref="MarshalType"/> from <paramref name="data"/>
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="data">Marshal data</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="MarshalType"/> instance</returns>
		public static MarshalType Read(ModuleDef module, byte[] data, GenericParamContext gpContext) => Read(module, ByteArrayDataReaderFactory.CreateReader(data), gpContext);

		/// <summary>
		/// Reads a <see cref="MarshalType"/> from <see cref="reader"/>
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="reader">A reader that will be owned by us</param>
		/// <returns>A new <see cref="MarshalType"/> instance</returns>
		public static MarshalType Read(ModuleDef module, DataReader reader) => Read(module, reader, new GenericParamContext());

		/// <summary>
		/// Reads a <see cref="MarshalType"/> from <see cref="reader"/>
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="reader">A reader that will be owned by us</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="MarshalType"/> instance</returns>
		public static MarshalType Read(ModuleDef module, DataReader reader, GenericParamContext gpContext) {
			var marshalReader = new MarshalBlobReader(module, ref reader, gpContext);
			return marshalReader.Read();
		}

		MarshalBlobReader(ModuleDef module, ref DataReader reader, GenericParamContext gpContext, bool isOriginalData = false) {
			this.isOriginalData = isOriginalData;
			this.module = module;
			this.reader = reader;
			startPosition = reader.Position;
			this.gpContext = gpContext;
		}

		MarshalType Read() {
			MarshalType returnValue;
			try {
				var nativeType = (NativeType)reader.ReadByte();
				NativeType nt;
				int size;
				switch (nativeType) {
				case NativeType.FixedSysString:
					size = CanRead() ? (int)reader.ReadCompressedUInt32() : -1;
					returnValue = new FixedSysStringMarshalType(size);
					break;

				case NativeType.SafeArray:
					// .NET Framework ignores an invalid variant type or name. The variant type has 16 bits.
					var vt = reader.TryReadCompressedUInt32(out uint variantType) ? (VariantType)unchecked((ushort)variantType) : VariantType.NotInitialized;
					var udtName = reader.TryReadCompressedUInt32(out uint nameLength) && nameLength <= reader.BytesLeft ?
						(nameLength == 0 ? UTF8String.Empty : new UTF8String(reader.ReadBytes((int)nameLength))) : null;
					var udtRef = udtName is null ? null : TypeNameParser.ParseClrTypeName(module, UTF8String.ToSystemStringOrEmpty(udtName), new CAAssemblyRefFinder(module, isOriginalData), gpContext);
					returnValue = new SafeArrayMarshalType(vt, udtRef) {
						// Keep a name that can't be parsed, so it's written again
						UserDefinedSubTypeName = udtRef is null ? udtName : null,
					};
					break;

				case NativeType.FixedArray:
					size = CanRead() ? (int)reader.ReadCompressedUInt32() : -1;
					nt = reader.TryReadCompressedUInt32(out uint elementType) ? (NativeType)elementType : NativeType.NotInitialized;
					returnValue = new FixedArrayMarshalType(size, nt);
					break;

				case NativeType.Array:
					nt = CanRead() ? (NativeType)reader.ReadCompressedUInt32() : NativeType.NotInitialized;
					// The CLR only uses 16 bits
					int paramNum = CanRead() ? unchecked((ushort)reader.ReadCompressedUInt32()) : -1;
					size = CanRead() ? (int)reader.ReadCompressedUInt32() : -1;
					int flags = CanRead() ? (int)reader.ReadCompressedUInt32() : -1;
					returnValue = new ArrayMarshalType(nt, paramNum, size, flags);
					break;

				case NativeType.CustomMarshaler:
					var guid = ReadUTF8String();
					var nativeTypeName = ReadUTF8String();
					var custMarshalerName = ReadUTF8String();
					var cmRef = custMarshalerName.DataLength == 0 ? null : TypeNameParser.ParseClrTypeName(module, UTF8String.ToSystemStringOrEmpty(custMarshalerName), new CAAssemblyRefFinder(module, isOriginalData), gpContext);
					var cookie = ReadUTF8String();
					returnValue = new CustomMarshalType(guid, nativeTypeName, custMarshalerName, cmRef, cookie);
					break;

				case NativeType.IUnknown:
				case NativeType.IDispatch:
				case NativeType.IntF:
					// The CLR ignores the index if it can't be read, like the element type of a fixed array
					int iidParamIndex = reader.TryReadCompressedUInt32(out uint paramIndex) ? (int)paramIndex : -1;
					return new InterfaceMarshalType(nativeType, iidParamIndex);

				default:
					returnValue = new MarshalType(nativeType);
					break;
				}
			}
			catch {
				returnValue = new RawMarshalType(GetRawBlob());
			}

			return returnValue;
		}

		// The caller's reader can have other data before the blob
		readonly byte[] GetRawBlob() {
			var blobReader = reader;
			blobReader.Position = startPosition;
			return blobReader.ReadRemainingBytes();
		}

		readonly bool CanRead() => reader.Position < reader.Length;

		UTF8String ReadUTF8String() {
			uint len = reader.ReadCompressedUInt32();
			return len == 0 ? UTF8String.Empty : new UTF8String(reader.ReadBytes((int)len));
		}
	}
}
