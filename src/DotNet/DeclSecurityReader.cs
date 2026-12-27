// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.IO;

namespace dnlib.DotNet {
	/// <summary>
	/// Reads <c>DeclSecurity</c> blobs
	/// </summary>
	public struct DeclSecurityReader {
		DataReader reader;
		readonly ModuleDef module;
		readonly GenericParamContext gpContext;
		// true if the blob is in the module's metadata: its type names are the names the types had when the module was loaded
		readonly bool isOriginalData;

		/// <summary>
		/// Reads a <c>DeclSecurity</c> blob
		/// </summary>
		/// <param name="module">Module that will own the returned list</param>
		/// <param name="sig"><c>#Blob</c> offset of <c>DeclSecurity</c> signature</param>
		/// <returns>A list of <see cref="SecurityAttribute"/>s</returns>
		public static IList<SecurityAttribute> Read(ModuleDefMD module, uint sig) => Read(module, sig, new GenericParamContext());

		/// <summary>
		/// Reads a <c>DeclSecurity</c> blob
		/// </summary>
		/// <param name="module">Module that will own the returned list</param>
		/// <param name="sig"><c>#Blob</c> offset of <c>DeclSecurity</c> signature</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A list of <see cref="SecurityAttribute"/>s</returns>
		public static IList<SecurityAttribute> Read(ModuleDefMD module, uint sig, GenericParamContext gpContext) =>
			TryRead(module, module.BlobStream.CreateReader(sig), gpContext, isOriginalData: true) ?? [];

		/// <summary>
		/// Reads a <c>DeclSecurity</c> blob
		/// </summary>
		/// <param name="module">Module that will own the returned list</param>
		/// <param name="blob"><c>DeclSecurity</c> blob</param>
		/// <returns>A list of <see cref="SecurityAttribute"/>s</returns>
		public static IList<SecurityAttribute> Read(ModuleDef module, byte[] blob) => Read(module, ByteArrayDataReaderFactory.CreateReader(blob), new GenericParamContext());

		/// <summary>
		/// Reads a <c>DeclSecurity</c> blob
		/// </summary>
		/// <param name="module">Module that will own the returned list</param>
		/// <param name="blob"><c>DeclSecurity</c> blob</param>
		/// <param name="gpContext">Generic parameter context</param>/// 
		/// <returns>A list of <see cref="SecurityAttribute"/>s</returns>
		public static IList<SecurityAttribute> Read(ModuleDef module, byte[] blob, GenericParamContext gpContext) => Read(module, ByteArrayDataReaderFactory.CreateReader(blob), gpContext);

		/// <summary>
		/// Reads a <c>DeclSecurity</c> blob
		/// </summary>
		/// <param name="module">Module that will own the returned list</param>
		/// <param name="signature"><c>DeclSecurity</c> stream that will be owned by us</param>
		/// <returns>A list of <see cref="SecurityAttribute"/>s</returns>
		public static IList<SecurityAttribute> Read(ModuleDef module, DataReader signature) => Read(module, signature, new GenericParamContext());

		/// <summary>
		/// Reads a <c>DeclSecurity</c> blob
		/// </summary>
		/// <param name="module">Module that will own the returned list</param>
		/// <param name="signature"><c>DeclSecurity</c> stream that will be owned by us</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A list of <see cref="SecurityAttribute"/>s</returns>
		public static IList<SecurityAttribute> Read(ModuleDef module, DataReader signature, GenericParamContext gpContext) =>
			TryRead(module, signature, gpContext) ?? [];

		/// <summary>
		/// Reads a <c>DeclSecurity</c> blob, returns <c>null</c> if it's invalid
		/// </summary>
		internal static IList<SecurityAttribute>? TryRead(ModuleDef module, DataReader signature, GenericParamContext gpContext, bool isOriginalData = false) {
			var reader = new DeclSecurityReader(module, signature, gpContext, isOriginalData);
			return reader.Read();
		}

		DeclSecurityReader(ModuleDef module, DataReader reader, GenericParamContext gpContext, bool isOriginalData) {
			this.isOriginalData = isOriginalData;
			this.reader = reader;
			this.module = module;
			this.gpContext = gpContext;
		}

		IList<SecurityAttribute>? Read() {
			try {
				if (reader.Position >= reader.Length)
					return [];

				if (reader.ReadByte() == '.')
					return ReadBinaryFormat();
				reader.Position--;
				return ReadXmlFormat();
			}
			catch {
				return null;
			}
		}

		/// <summary>
		/// Reads the new (.NET Framework 2.0+) DeclSecurity blob format
		/// </summary>
		/// <returns></returns>
		List<SecurityAttribute> ReadBinaryFormat() {
			int numAttrs = (int)reader.ReadCompressedUInt32();
			// Each attribute needs at least 3 bytes: name length, blob length, number of named args
			if ((uint)numAttrs > reader.BytesLeft / 3)
				throw new ApplicationException("Invalid number of attributes");
			var list = new List<SecurityAttribute>(numAttrs);

			for (int i = 0; i < numAttrs; i++) {
				var name = ReadUTF8String();
				// Use CA search rules. Some tools don't write the fully qualified name.
				var attrRef = TypeNameParser.ParseClrTypeName(module, UTF8String.ToSystemStringOrEmpty(name), new CAAssemblyRefFinder(module, isOriginalData), gpContext)
					?? throw new ApplicationException("Invalid attribute type name");
				uint blobLength = reader.ReadCompressedUInt32();
				if (blobLength > reader.BytesLeft)
					throw new ApplicationException("Invalid attribute blob length");
				// The named arguments must be inside the attribute's blob. The CLR reads the next attribute at the end
				// of this one, and the length says where that is: there can be more bytes after the named arguments.
				var attrReader = reader.Slice(reader.Position, blobLength);
				reader.Position += blobLength;
				int numNamedArgs = (int)attrReader.ReadCompressedUInt32();
				var namedArgs = CustomAttributeReader.ReadNamedArguments(module, ref attrReader, numNamedArgs, gpContext, isOriginalData)
					?? throw new ApplicationException("Could not read named arguments");
				list.Add(new SecurityAttribute(attrRef, namedArgs) { IsNet1xXml = false });
			}

			return list;
		}

		/// <summary>
		/// Reads the old (.NET Framework 1.x) DeclSecurity blob format
		/// </summary>
		/// <returns></returns>
		IList<SecurityAttribute> ReadXmlFormat() {
			var xml = reader.ReadUtf16String((int)(reader.BytesLeft / 2));
			var sa = SecurityAttribute.CreateFromXml(module, xml);
			return [sa];
		}

		UTF8String ReadUTF8String() {
			uint len = reader.ReadCompressedUInt32();
			return len == 0 ? UTF8String.Empty : new UTF8String(reader.ReadBytes((int)len));
		}
	}
}
