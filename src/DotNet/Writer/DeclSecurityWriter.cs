// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Writes <c>DeclSecurity</c> blobs
	/// </summary>
	public readonly struct DeclSecurityWriter : ICustomAttributeWriterHelper {
		readonly ModuleDef module;
		readonly IWriterError helper;
		readonly DataWriterContext? context;
		readonly bool optimizeCustomAttributeSerializedTypeNames;

		/// <summary>
		/// Creates a <c>DeclSecurity</c> blob from <paramref name="secAttrs"/>
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="secAttrs">List of <see cref="SecurityAttribute"/>s</param>
		/// <param name="helper">Helps this class</param>
		/// <returns>A <c>DeclSecurity</c> blob</returns>
		public static byte[] Write(ModuleDef module, IList<SecurityAttribute>? secAttrs, IWriterError helper) =>
			Write(module, secAttrs, helper, false);

		/// <summary>
		/// Creates a <c>DeclSecurity</c> blob from <paramref name="secAttrs"/>
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="secAttrs">List of <see cref="SecurityAttribute"/>s</param>
		/// <param name="helper">Helps this class</param>
		/// <param name="optimizeCustomAttributeSerializedTypeNames">Optimize serialized type strings in custom attributes.
		/// For more info, see <see cref="MetadataFlags.OptimizeCustomAttributeSerializedTypeNames"/></param>
		/// <returns>A <c>DeclSecurity</c> blob</returns>
		public static byte[] Write(ModuleDef module, IList<SecurityAttribute>? secAttrs, IWriterError helper, bool optimizeCustomAttributeSerializedTypeNames) =>
			new DeclSecurityWriter(module, helper, optimizeCustomAttributeSerializedTypeNames, null).Write(secAttrs);

		internal static byte[] Write(ModuleDef module, IList<SecurityAttribute>? secAttrs, IWriterError helper, bool optimizeCustomAttributeSerializedTypeNames, DataWriterContext context) =>
			new DeclSecurityWriter(module, helper, optimizeCustomAttributeSerializedTypeNames, context).Write(secAttrs);

		DeclSecurityWriter(ModuleDef module, IWriterError helper, bool optimizeCustomAttributeSerializedTypeNames, DataWriterContext? context) {
			this.module = module;
			this.helper = helper;
			this.context = context;
			this.optimizeCustomAttributeSerializedTypeNames = optimizeCustomAttributeSerializedTypeNames;
		}

		byte[] Write(IList<SecurityAttribute>? secAttrs) {
			secAttrs ??= Array2.Empty<SecurityAttribute>();

			// CLR 1.x can only read the XML format
			var xml = DeclSecurity.GetNet1xXmlStringInternal(secAttrs, isNet1xXmlIfUnknown: module?.IsClr1x == true);
			// The XML format can't be used if the blob wouldn't be read as XML: an empty blob has no attributes, and a
			// blob that starts with a '.' byte is the binary format (eg. the UTF-16 char '.' or U+012E). The binary
			// format has the same attribute (PermissionSetAttribute with an XML property).
			if (xml is not null && xml.Length != 0 && unchecked((byte)xml[0]) != (byte)'.')
				return WriteFormat1(xml);
			return WriteFormat2(secAttrs);
		}

		static byte[] WriteFormat1(string xml) => Utils.GetUtf16Bytes(xml);

		byte[] WriteFormat2(IList<SecurityAttribute> secAttrs) {
			var sb = new StringBuilder();
			var stream = new MemoryStream();
			var writer = new DataWriter(stream);
			writer.WriteByte((byte)'.');
			WriteCompressedUInt32(writer, (uint)secAttrs.Count);

			int count = secAttrs.Count;
			for (int i = 0; i < count; i++) {
				var sa = secAttrs[i];
				if (sa is null) {
					helper.Error("SecurityAttribute is null");
					Write(writer, UTF8String.Empty);
					WriteCompressedUInt32(writer, 1);
					WriteCompressedUInt32(writer, 0);
					continue;
				}
				var attrType = sa.AttributeType;
				string fqn;
				if (attrType.IsInvalid()) {
					// Its name couldn't be read (invalid metadata) or the user passed in null
					helper.Error("SecurityAttribute attribute type is invalid");
					fqn = string.Empty;
				}
				else {
					sb.Length = 0;
					fqn = FullNameFactory.AssemblyQualifiedName(attrType, null, sb, out bool hasError);
					if (hasError)
						helper.Error("SecurityAttribute attribute type has a null value or is too deeply nested");
				}
				Write(writer, WriterUtils.ToUTF8StringKeepUnpairedSurrogates(fqn));

				var namedArgsBlob = context is null ?
					CustomAttributeWriter.Write(this, sa.NamedArguments) :
					CustomAttributeWriter.Write(this, sa.NamedArguments, context);
				if (namedArgsBlob.Length > 0x1FFFFFFF) {
					helper.Error("Named arguments blob size doesn't fit in 29 bits");
					namedArgsBlob = Array2.Empty<byte>();
				}
				WriteCompressedUInt32(writer, (uint)namedArgsBlob.Length);
				writer.WriteBytes(namedArgsBlob);
			}

			return stream.ToArray();
		}

		uint WriteCompressedUInt32(DataWriter writer, uint value) => writer.WriteCompressedUInt32(helper, value);
		void Write(DataWriter writer, UTF8String s) => writer.Write(helper, s);
		void IWriterError.Error(string message) => helper.Error(message);
		bool IFullNameFactoryHelper.MustUseAssemblyName(IType? type) =>
			FullNameFactory.MustUseAssemblyName(module, type, optimizeCustomAttributeSerializedTypeNames);
	}
}
