// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using dnlib.DotNet.MD;
using dnlib.IO;

namespace dnlib.DotNet {
	/// <summary>
	/// Helps <see cref="SignatureReader"/> resolve types
	/// </summary>
	public interface ISignatureReaderHelper {
		/// <summary>
		/// Resolves a <see cref="ITypeDefOrRef"/>
		/// </summary>
		/// <param name="codedToken">A <c>TypeDefOrRef</c> coded token</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A <see cref="ITypeDefOrRef"/> or <c>null</c> if <paramref name="codedToken"/>
		/// is invalid</returns>
		ITypeDefOrRef? ResolveTypeDefOrRef(uint codedToken, GenericParamContext gpContext);

		/// <summary>
		/// Converts the address of a <see cref="Type"/> to a <see cref="TypeSig"/>
		/// </summary>
		/// <seealso cref="Emit.MethodTableToTypeConverter"/>
		/// <param name="address">Address of <see cref="Type"/>. This is also known as the
		/// method table and has the same value as <see cref="RuntimeTypeHandle.Value"/></param>
		/// <returns>A <see cref="TypeSig"/> or <c>null</c> if not supported</returns>
		TypeSig? ConvertRTInternalAddress(IntPtr address);
	}

	/// <summary>
	/// Implemented by a <see cref="ISignatureReaderHelper"/> if the tokens of custom modifiers aren't resolved like the tokens
	/// of classes and value types
	/// </summary>
	interface ICustomModifierResolver {
		/// <summary>
		/// Resolves the type of a custom modifier
		/// </summary>
		/// <param name="codedToken">A <c>TypeDefOrRef</c> coded token</param>
		/// <returns>The type or <c>null</c> if <paramref name="codedToken"/> is invalid</returns>
		ITypeDefOrRef? ResolveCustomModifier(uint codedToken);
	}

	/// <summary>
	/// Reads signatures from the #Blob stream
	/// </summary>
	public struct SignatureReader {
		// .NET Core and .NET Framework limit arrays to 32 dimensions. Use a bigger limit
		// so it's possible to read some bad MD, but not big enough to allocate a ton of mem.
		const uint MaxArrayRank = 64;

		readonly ISignatureReaderHelper helper;
		readonly ICorLibTypes corLibTypes;
		DataReader reader;
		readonly GenericParamContext gpContext;
		RecursionCounter recursionCounter;
		// The blob that has the signature, or null if it's not in a #Blob stream
		readonly BlobStream? blobStream;
		readonly uint blobOffset;

		[Flags]
		enum ReadSigFlags {
			None = 0,
			/// <summary>It's the signature of a function pointer</summary>
			FnPtr = 1,
			/// <summary>It's the signature of a row in the <c>Method</c> table</summary>
			MethodDef = 2,
		}

		/// <summary>
		/// Reads a signature from the #Blob stream
		/// </summary>
		/// <param name="readerModule">Reader module</param>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <returns>A new <see cref="CallingConventionSig"/> instance or <c>null</c> if
		/// <paramref name="sig"/> is invalid.</returns>
		public static CallingConventionSig? ReadSig(ModuleDefMD readerModule, uint sig) =>
			ReadSig(readerModule, sig, new GenericParamContext());

		/// <summary>
		/// Reads a signature from the #Blob stream
		/// </summary>
		/// <param name="readerModule">Reader module</param>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="CallingConventionSig"/> instance or <c>null</c> if
		/// <paramref name="sig"/> is invalid.</returns>
		public static CallingConventionSig? ReadSig(ModuleDefMD readerModule, uint sig, GenericParamContext gpContext) {
			try {
				var reader = new SignatureReader(readerModule, sig, gpContext);
				if (reader.reader.Length == 0)
					return null;
				var csig = reader.ReadSig();
				csig?.ExtraData = reader.GetExtraData();
				return csig;
			}
			catch {
				return null;
			}
		}

		/// <summary>
		/// Reads the signature of a method definition. The CLR doesn't check that the blob has the last parameter.
		/// </summary>
		/// <param name="readerModule">Reader module</param>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="CallingConventionSig"/> instance or <c>null</c> if
		/// <paramref name="sig"/> is invalid.</returns>
		internal static CallingConventionSig? ReadMethodDefSig(ModuleDefMD readerModule, uint sig, GenericParamContext gpContext) {
			try {
				var reader = new SignatureReader(readerModule, sig, gpContext);
				if (reader.reader.Length == 0)
					return null;
				var csig = reader.ReadSig(ReadSigFlags.MethodDef);
				csig?.ExtraData = reader.GetExtraData();
				return csig;
			}
			catch {
				return null;
			}
		}

		/// <summary>
		/// Reads the signature of a property. The CLR reads it as a property signature whatever its calling
		/// convention is, so this method does the same. If it's a field signature, the CLR uses the field's type as the
		/// type of a property without parameters (coreclr: <c>Signature_Init()</c>), but only if the calling convention has
		/// no other bits.
		/// </summary>
		/// <param name="readerModule">Reader module</param>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="CallingConventionSig"/> instance or <c>null</c> if
		/// <paramref name="sig"/> is invalid.</returns>
		internal static CallingConventionSig? ReadPropertySig(ModuleDefMD readerModule, uint sig, GenericParamContext gpContext) {
			try {
				var reader = new SignatureReader(readerModule, sig, gpContext);
				if (reader.reader.Length == 0)
					return null;
				CallingConventionSig? csig;
				var callingConvention = (CallingConvention)reader.reader.ReadByte();
				if ((callingConvention & CallingConvention.Mask) == CallingConvention.Field) {
					reader.reader.Position--;
					csig = reader.ReadSig();
					if (callingConvention == CallingConvention.Field && csig is FieldSig { Type.IsInvalid: false } fieldSig)
						csig = new PropertySig(false, fieldSig.Type);
				}
				else
					csig = reader.ReadProperty(callingConvention);
				csig?.ExtraData = reader.GetExtraData();
				return csig;
			}
			catch {
				return null;
			}
		}

		/// <summary>
		/// Reads a <see cref="CallingConventionSig"/> signature
		/// </summary>
		/// <param name="module">The module where the signature is located in</param>
		/// <param name="signature">The signature data</param>
		/// <returns>A new <see cref="CallingConventionSig"/> instance or <c>null</c> if
		/// <paramref name="signature"/> is invalid.</returns>
		public static CallingConventionSig? ReadSig(ModuleDefMD module, byte[] signature) =>
			ReadSig(module, module.CorLibTypes, ByteArrayDataReaderFactory.CreateReader(signature), new GenericParamContext());

		/// <summary>
		/// Reads a <see cref="CallingConventionSig"/> signature
		/// </summary>
		/// <param name="module">The module where the signature is located in</param>
		/// <param name="signature">The signature data</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="CallingConventionSig"/> instance or <c>null</c> if
		/// <paramref name="signature"/> is invalid.</returns>
		public static CallingConventionSig? ReadSig(ModuleDefMD module, byte[] signature, GenericParamContext gpContext) =>
			ReadSig(module, module.CorLibTypes, ByteArrayDataReaderFactory.CreateReader(signature), gpContext);

		/// <summary>
		/// Reads a <see cref="CallingConventionSig"/> signature
		/// </summary>
		/// <param name="module">The module where the signature is located in</param>
		/// <param name="signature">The signature reader</param>
		/// <returns>A new <see cref="CallingConventionSig"/> instance or <c>null</c> if
		/// <paramref name="signature"/> is invalid.</returns>
		public static CallingConventionSig? ReadSig(ModuleDefMD module, DataReader signature) =>
			ReadSig(module, module.CorLibTypes, signature, new GenericParamContext());

		/// <summary>
		/// Reads a <see cref="CallingConventionSig"/> signature
		/// </summary>
		/// <param name="module">The module where the signature is located in</param>
		/// <param name="signature">The signature reader</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="CallingConventionSig"/> instance or <c>null</c> if
		/// <paramref name="signature"/> is invalid.</returns>
		public static CallingConventionSig? ReadSig(ModuleDefMD module, DataReader signature, GenericParamContext gpContext) =>
			ReadSig(module, module.CorLibTypes, signature, gpContext);

		/// <summary>
		/// Reads a <see cref="CallingConventionSig"/> signature
		/// </summary>
		/// <param name="helper">Token resolver</param>
		/// <param name="corLibTypes">A <see cref="ICorLibTypes"/> instance</param>
		/// <param name="signature">The signature data</param>
		/// <returns>A new <see cref="CallingConventionSig"/> instance or <c>null</c> if
		/// <paramref name="signature"/> is invalid.</returns>
		public static CallingConventionSig? ReadSig(ISignatureReaderHelper helper, ICorLibTypes corLibTypes, byte[] signature) =>
			ReadSig(helper, corLibTypes, ByteArrayDataReaderFactory.CreateReader(signature), new GenericParamContext());

		/// <summary>
		/// Reads a <see cref="CallingConventionSig"/> signature
		/// </summary>
		/// <param name="helper">Token resolver</param>
		/// <param name="corLibTypes">A <see cref="ICorLibTypes"/> instance</param>
		/// <param name="signature">The signature data</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="CallingConventionSig"/> instance or <c>null</c> if
		/// <paramref name="signature"/> is invalid.</returns>
		public static CallingConventionSig? ReadSig(ISignatureReaderHelper helper, ICorLibTypes corLibTypes, byte[] signature, GenericParamContext gpContext) =>
			ReadSig(helper, corLibTypes, ByteArrayDataReaderFactory.CreateReader(signature), gpContext);

		/// <summary>
		/// Reads a <see cref="CallingConventionSig"/> signature
		/// </summary>
		/// <param name="helper">Token resolver</param>
		/// <param name="corLibTypes">A <see cref="ICorLibTypes"/> instance</param>
		/// <param name="signature">The signature reader</param>
		/// <returns>A new <see cref="CallingConventionSig"/> instance or <c>null</c> if
		/// <paramref name="signature"/> is invalid.</returns>
		public static CallingConventionSig? ReadSig(ISignatureReaderHelper helper, ICorLibTypes corLibTypes, DataReader signature) =>
			ReadSig(helper, corLibTypes, signature, new GenericParamContext());

		/// <summary>
		/// Reads a <see cref="CallingConventionSig"/> signature
		/// </summary>
		/// <param name="helper">Token resolver</param>
		/// <param name="corLibTypes">A <see cref="ICorLibTypes"/> instance</param>
		/// <param name="signature">The signature reader</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="CallingConventionSig"/> instance or <c>null</c> if
		/// <paramref name="signature"/> is invalid.</returns>
		public static CallingConventionSig? ReadSig(ISignatureReaderHelper helper, ICorLibTypes corLibTypes, DataReader signature, GenericParamContext gpContext) {
			try {
				var reader = new SignatureReader(helper, corLibTypes, ref signature, gpContext);
				if (reader.reader.Length == 0)
					return null;
				return reader.ReadSig();
			}
			catch {
				return null;
			}
		}

		/// <summary>
		/// Reads a type signature from the #Blob stream
		/// </summary>
		/// <param name="readerModule">Reader module</param>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="sig"/> is invalid.</returns>
		public static TypeSig ReadTypeSig(ModuleDefMD readerModule, uint sig) =>
			ReadTypeSig(readerModule, sig, new GenericParamContext());

		/// <summary>
		/// Reads a type signature from the #Blob stream
		/// </summary>
		/// <param name="readerModule">Reader module</param>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="sig"/> is invalid.</returns>
		public static TypeSig ReadTypeSig(ModuleDefMD readerModule, uint sig, GenericParamContext gpContext) {
			try {
				var reader = new SignatureReader(readerModule, sig, gpContext);
				return reader.ReadType();
			}
			catch {
				return InvalidTypeSig.Instance;
			}
		}

		/// <summary>
		/// Reads a type signature from the #Blob stream
		/// </summary>
		/// <param name="readerModule">Reader module</param>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <param name="extraData">If there's any extra data after the signature, it's saved
		/// here, else this will be <c>null</c></param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="sig"/> is invalid.</returns>
		public static TypeSig ReadTypeSig(ModuleDefMD readerModule, uint sig, out byte[]? extraData) =>
			ReadTypeSig(readerModule, sig, new GenericParamContext(), out extraData);

		/// <summary>
		/// Reads a type signature from the #Blob stream
		/// </summary>
		/// <param name="readerModule">Reader module</param>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <param name="extraData">If there's any extra data after the signature, it's saved
		/// here, else this will be <c>null</c></param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="sig"/> is invalid.</returns>
		public static TypeSig ReadTypeSig(ModuleDefMD readerModule, uint sig, GenericParamContext gpContext, out byte[]? extraData) =>
			ReadTypeSig(readerModule, sig, gpContext, 0, out extraData);

		/// <summary>
		/// Reads a type signature from the #Blob stream
		/// </summary>
		/// <param name="readerModule">Reader module</param>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <param name="recursionDepth">Initial recursion depth. It's not 0 if this signature is read while another
		/// signature is being read (a <c>TypeSpec</c> token in a signature), so all nested signatures share one
		/// recursion limit.</param>
		/// <param name="extraData">If there's any extra data after the signature, it's saved
		/// here, else this will be <c>null</c></param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="sig"/> is invalid.</returns>
		internal static TypeSig ReadTypeSig(ModuleDefMD readerModule, uint sig, GenericParamContext gpContext, int recursionDepth, out byte[]? extraData) {
			try {
				var reader = new SignatureReader(readerModule, sig, gpContext);
				reader.recursionCounter = new RecursionCounter(recursionDepth);
				TypeSig ts;
				try {
					ts = reader.ReadType();
				}
				catch (IOException) {
					reader.reader.Position = 0;
					ts = InvalidTypeSig.Instance;
				}
				extraData = reader.GetExtraData();
				return ts;
			}
			catch {
				extraData = null;
				return InvalidTypeSig.Instance;
			}
		}

		/// <summary>
		/// Reads a <see cref="TypeSig"/> signature
		/// </summary>
		/// <param name="module">The module where the signature is located in</param>
		/// <param name="signature">The signature data</param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="signature"/> is invalid.</returns>
		public static TypeSig ReadTypeSig(ModuleDefMD module, byte[] signature) =>
			ReadTypeSig(module, module.CorLibTypes, ByteArrayDataReaderFactory.CreateReader(signature), new GenericParamContext());

		/// <summary>
		/// Reads a <see cref="TypeSig"/> signature
		/// </summary>
		/// <param name="module">The module where the signature is located in</param>
		/// <param name="signature">The signature data</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="signature"/> is invalid.</returns>
		public static TypeSig ReadTypeSig(ModuleDefMD module, byte[] signature, GenericParamContext gpContext) =>
			ReadTypeSig(module, module.CorLibTypes, ByteArrayDataReaderFactory.CreateReader(signature), gpContext);

		/// <summary>
		/// Reads a <see cref="TypeSig"/> signature
		/// </summary>
		/// <param name="module">The module where the signature is located in</param>
		/// <param name="signature">The signature reader</param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="signature"/> is invalid.</returns>
		public static TypeSig ReadTypeSig(ModuleDefMD module, DataReader signature) =>
			ReadTypeSig(module, module.CorLibTypes, signature, new GenericParamContext());

		/// <summary>
		/// Reads a <see cref="TypeSig"/> signature
		/// </summary>
		/// <param name="module">The module where the signature is located in</param>
		/// <param name="signature">The signature reader</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="signature"/> is invalid.</returns>
		public static TypeSig ReadTypeSig(ModuleDefMD module, DataReader signature, GenericParamContext gpContext) =>
			ReadTypeSig(module, module.CorLibTypes, signature, gpContext);

		/// <summary>
		/// Reads a <see cref="TypeSig"/> signature
		/// </summary>
		/// <param name="helper">Token resolver</param>
		/// <param name="corLibTypes">A <see cref="ICorLibTypes"/> instance</param>
		/// <param name="signature">The signature data</param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="signature"/> is invalid.</returns>
		public static TypeSig ReadTypeSig(ISignatureReaderHelper helper, ICorLibTypes corLibTypes, byte[] signature) =>
			ReadTypeSig(helper, corLibTypes, ByteArrayDataReaderFactory.CreateReader(signature), new GenericParamContext());

		/// <summary>
		/// Reads a <see cref="TypeSig"/> signature
		/// </summary>
		/// <param name="helper">Token resolver</param>
		/// <param name="corLibTypes">A <see cref="ICorLibTypes"/> instance</param>
		/// <param name="signature">The signature data</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="signature"/> is invalid.</returns>
		public static TypeSig ReadTypeSig(ISignatureReaderHelper helper, ICorLibTypes corLibTypes, byte[] signature, GenericParamContext gpContext) =>
			ReadTypeSig(helper, corLibTypes, ByteArrayDataReaderFactory.CreateReader(signature), gpContext);

		/// <summary>
		/// Reads a <see cref="TypeSig"/> signature
		/// </summary>
		/// <param name="helper">Token resolver</param>
		/// <param name="corLibTypes">A <see cref="ICorLibTypes"/> instance</param>
		/// <param name="signature">The signature reader</param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="signature"/> is invalid.</returns>
		public static TypeSig ReadTypeSig(ISignatureReaderHelper helper, ICorLibTypes corLibTypes, DataReader signature) =>
			ReadTypeSig(helper, corLibTypes, signature, new GenericParamContext());

		/// <summary>
		/// Reads a <see cref="TypeSig"/> signature
		/// </summary>
		/// <param name="helper">Token resolver</param>
		/// <param name="corLibTypes">A <see cref="ICorLibTypes"/> instance</param>
		/// <param name="signature">The signature reader</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="signature"/> is invalid.</returns>
		public static TypeSig ReadTypeSig(ISignatureReaderHelper helper, ICorLibTypes corLibTypes, DataReader signature, GenericParamContext gpContext) =>
			ReadTypeSig(helper, corLibTypes, signature, gpContext, out _);

		/// <summary>
		/// Reads a <see cref="TypeSig"/> signature
		/// </summary>
		/// <param name="helper">Token resolver</param>
		/// <param name="corLibTypes">A <see cref="ICorLibTypes"/> instance</param>
		/// <param name="signature">The signature data</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <param name="extraData">If there's any extra data after the signature, it's saved
		/// here, else this will be <c>null</c></param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="signature"/> is invalid.</returns>
		public static TypeSig ReadTypeSig(ISignatureReaderHelper helper, ICorLibTypes corLibTypes, byte[] signature, GenericParamContext gpContext, out byte[]? extraData) =>
			ReadTypeSig(helper, corLibTypes, ByteArrayDataReaderFactory.CreateReader(signature), gpContext, out extraData);

		/// <summary>
		/// Reads a <see cref="TypeSig"/> signature
		/// </summary>
		/// <param name="helper">Token resolver</param>
		/// <param name="corLibTypes">A <see cref="ICorLibTypes"/> instance</param>
		/// <param name="signature">The signature reader</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <param name="extraData">If there's any extra data after the signature, it's saved
		/// here, else this will be <c>null</c></param>
		/// <returns>A new <see cref="TypeSig"/> instance or the invalid type (see <see cref="TypeSig.IsInvalid"/>) if
		/// <paramref name="signature"/> is invalid.</returns>
		public static TypeSig ReadTypeSig(ISignatureReaderHelper helper, ICorLibTypes corLibTypes, DataReader signature, GenericParamContext gpContext, out byte[]? extraData) {
			try {
				uint startPosition = signature.Position;
				var reader = new SignatureReader(helper, corLibTypes, ref signature, gpContext);
				TypeSig ts;
				try {
					ts = reader.ReadType();
				}
				catch (IOException) {
					reader.reader.Position = startPosition;
					ts = InvalidTypeSig.Instance;
				}
				extraData = reader.GetExtraData();
				return ts;
			}
			catch {
				extraData = null;
				return InvalidTypeSig.Instance;
			}
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="readerModule">Reader module</param>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <param name="gpContext">Generic parameter context</param>
		SignatureReader(ModuleDefMD readerModule, uint sig, GenericParamContext gpContext) {
			helper = readerModule;
			corLibTypes = readerModule.CorLibTypes;
			blobStream = readerModule.BlobStream;
			blobOffset = sig;
			reader = blobStream.CreateReader(sig);
			this.gpContext = gpContext;
			recursionCounter = new RecursionCounter();
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="helper">Token resolver</param>
		/// <param name="corLibTypes">A <see cref="ICorLibTypes"/> instance</param>
		/// <param name="reader">The signature data</param>
		/// <param name="gpContext">Generic parameter context</param>
		SignatureReader(ISignatureReaderHelper helper, ICorLibTypes corLibTypes, ref DataReader reader, GenericParamContext gpContext) {
			this.helper = helper;
			this.corLibTypes = corLibTypes;
			this.reader = reader;
			this.gpContext = gpContext;
			recursionCounter = new RecursionCounter();
		}

		/// <summary>
		/// Reads a <c>calli</c> signature. The CLR reads it as a method signature whatever its calling
		/// convention is, and calling conventions that aren't method calling conventions are treated
		/// like <see cref="CallingConvention.Default"/>.
		/// </summary>
		/// <param name="readerModule">Reader module</param>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="MethodSig"/> instance or <c>null</c> if <paramref name="sig"/> is invalid</returns>
		internal static MethodSig? ReadCalliSig(ModuleDefMD readerModule, uint sig, GenericParamContext gpContext) {
			try {
				return new SignatureReader(readerModule, sig, gpContext).ReadCalliSig();
			}
			catch {
				return null;
			}
		}

		/// <summary>
		/// Reads a <c>calli</c> signature. See <see cref="ReadCalliSig(ModuleDefMD, uint, GenericParamContext)"/>
		/// </summary>
		/// <param name="helper">Token resolver</param>
		/// <param name="corLibTypes">A <see cref="ICorLibTypes"/> instance</param>
		/// <param name="signature">The signature data</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="MethodSig"/> instance or <c>null</c> if <paramref name="signature"/> is invalid</returns>
		internal static MethodSig? ReadCalliSig(ISignatureReaderHelper helper, ICorLibTypes corLibTypes, byte[] signature, GenericParamContext gpContext) {
			try {
				var reader = ByteArrayDataReaderFactory.CreateReader(signature);
				return new SignatureReader(helper, corLibTypes, ref reader, gpContext).ReadCalliSig();
			}
			catch {
				return null;
			}
		}

		/// <summary>
		/// Reads the signature of a method's locals like Mono: the first byte is ignored
		/// </summary>
		/// <param name="readerModule">Reader module</param>
		/// <param name="sig">#Blob stream offset of signature</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A new <see cref="LocalSig"/> instance or <c>null</c> if <paramref name="sig"/> is invalid</returns>
		internal static LocalSig? ReadMonoLocalSig(ModuleDefMD readerModule, uint sig, GenericParamContext gpContext) {
			try {
				var reader = new SignatureReader(readerModule, sig, gpContext);
				reader.reader.ReadByte();
				return reader.ReadLocalSig(CallingConvention.LocalSig);
			}
			catch {
				return null;
			}
		}

		MethodSig? ReadCalliSig() {
			if (reader.Length == 0)
				return null;
			var callingConvention = (CallingConvention)reader.ReadByte();
			switch (callingConvention & CallingConvention.Mask) {
			case CallingConvention.Default:
			case CallingConvention.C:
			case CallingConvention.StdCall:
			case CallingConvention.ThisCall:
			case CallingConvention.FastCall:
			case CallingConvention.VarArg:
			case CallingConvention.Unmanaged:
			case CallingConvention.NativeVarArg:
			case CallingConvention.Async:
				break;
			default:
				// The JIT treats them like the default calling convention (it rejects LocalSig but we allow it)
				callingConvention &= ~CallingConvention.Mask;
				break;
			}
			var sig = ReadSig(new MethodSig(callingConvention), ReadSigFlags.None);
			sig?.ExtraData = GetExtraData();
			return sig;
		}

		/// <summary>
		/// Lets <see cref="reader"/> read the data after the signature's blob, up to the end of the #Blob stream.
		/// The JIT only has a pointer to the types of the parameters and local variables, it doesn't know the length of
		/// the signature, so it also reads types that aren't in the blob.
		/// See coreclr: vm/jitinterface.cpp / ConvToJitSig(), CEEInfo::getArgType(), CEEInfo::getArgNext()
		/// </summary>
		/// <param name="signature">The old reader, see <see cref="StopReadingPastTheEnd"/></param>
		void StartReadingPastTheEnd(out DataReader signature) {
			signature = reader;
			if (blobStream is not null && blobStream.TryCreateReaderToEndOfHeap(blobOffset, out var heapReader)) {
				heapReader.Position = reader.Position;
				reader = heapReader;
			}
		}

		void StopReadingPastTheEnd(DataReader signature) {
			signature.Position = Math.Min(reader.Position, signature.Length);
			reader = signature;
		}

		byte[]? GetExtraData() {
			if (reader.Position == reader.Length)
				return null;
			return reader.ReadRemainingBytes();
		}

		/// <summary>
		/// Reads the signature
		/// </summary>
		/// <param name="flags">Flags</param>
		/// <returns>A new <see cref="CallingConventionSig"/> instance or <c>null</c> if invalid signature</returns>
		CallingConventionSig? ReadSig(ReadSigFlags flags = ReadSigFlags.None) {
			if (!recursionCounter.Increment()) {
				// Skip it so the rest of the signature is read from the correct position
				SkipSig(flags);
				return null;
			}

			var callingConvention = (CallingConvention)reader.ReadByte();
			var kind = callingConvention & CallingConvention.Mask;
			// The signature of a function pointer is a method signature whatever its calling convention is, except
			// Field without other bits (SigParser::SkipMethodHeaderSignature() compares the whole byte): the CLR reads
			// it if it's the one of a property or of a generic method instantiation, and in a method's signature also
			// if it's 0x0D-0x0F or Field or LocalSig with other bits set (the method can be called; the same function
			// pointer as the type of a field isn't loaded, but dnlib may read more than the CLR)
			if ((flags & ReadSigFlags.FnPtr) != 0 && callingConvention != CallingConvention.Field)
				kind = CallingConvention.Default;
			CallingConventionSig? result = kind switch {
				CallingConvention.Default or CallingConvention.C or CallingConvention.StdCall or CallingConvention.ThisCall or
					CallingConvention.FastCall or CallingConvention.VarArg or CallingConvention.Unmanaged or CallingConvention.NativeVarArg or
					CallingConvention.Async => ReadMethod(callingConvention, flags),
				CallingConvention.Field => ReadField(callingConvention),
				CallingConvention.LocalSig => ReadLocalSig(callingConvention),
				CallingConvention.Property => ReadProperty(callingConvention),
				CallingConvention.GenericInst => ReadGenericInstMethod(callingConvention),
				_ => null,
			};
			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Reads a <see cref="FieldSig"/>
		/// </summary>
		/// <param name="callingConvention">First byte of signature</param>
		/// <returns>A new <see cref="FieldSig"/> instance</returns>
		FieldSig ReadField(CallingConvention callingConvention) => new(callingConvention, ReadType());

		/// <summary>
		/// Reads a <see cref="MethodSig"/>
		/// </summary>
		/// <param name="callingConvention">First byte of signature</param>
		/// <param name="flags">Flags</param>
		/// <returns>A new <see cref="MethodSig"/> instance</returns>
		MethodSig? ReadMethod(CallingConvention callingConvention, ReadSigFlags flags) => ReadSig(new MethodSig(callingConvention), flags);

		/// <summary>
		/// Reads a <see cref="PropertySig"/>
		/// </summary>
		/// <param name="callingConvention">First byte of signature</param>
		/// <returns>A new <see cref="PropertySig"/> instance</returns>
		PropertySig? ReadProperty(CallingConvention callingConvention) => ReadSig(new PropertySig(callingConvention), ReadSigFlags.None);

		T? ReadSig<T>(T methodSig, ReadSigFlags flags) where T : MethodBaseSig {
			if (methodSig.Generic) {
				// Any count is allowed (max 0x1FFFFFFF, a compressed integer). The CLR doesn't check it, it uses the
				// number of GenericParam rows (max 0xFFFF): a method with another count here can be called.
				if (!reader.TryReadCompressedUInt32(out uint count))
					return null;
				methodSig.GenParamCount = count;
			}

			// The CLR only allows up to 0xFFFF parameters
			if (!reader.TryReadCompressedUInt32(out uint numParams) || numParams > 0xFFFF || numParams > reader.BytesLeft)
				return null;

			methodSig.RetType = ReadType();

			var parameters = methodSig.Params;
			for (uint i = 0; i < numParams; i++) {
				// The CLR checks the return type and all params except the last one of a method definition, so the last
				// one can be after the end of the signature (the method can be called)
				// See coreclr: utilcode/util.cpp / validateTokenSig() (ulArgCount doesn't include the return type)
				bool canBeAfterTheEnd = (flags & ReadSigFlags.MethodDef) != 0 && i + 1 == numParams;
				var signature = reader;
				if (canBeAfterTheEnd)
					StartReadingPastTheEnd(out signature);
				// A sentinel is part of the next param, ReadType() skips it
				if (methodSig.ParamsAfterSentinel is null && PeekIsSentinel())
					methodSig.ParamsAfterSentinel = parameters = new List<TypeSig>((int)(numParams - i));
				parameters.Add(ReadType());
				if (canBeAfterTheEnd)
					StopReadingPastTheEnd(signature);
			}
			// A sentinel after the last param: no params after the sentinel (an empty list, not null, so it's written
			// again). Not in the signature of a function pointer: like the CLR (SigParser::SkipSignature()), it ends
			// after its last param, so a sentinel after it is the sentinel of the signature that has the function
			// pointer, eg. vararg void(method void *(), ..., int32).
			if ((flags & ReadSigFlags.FnPtr) == 0 && methodSig.ParamsAfterSentinel is null && PeekIsSentinel()) {
				reader.ReadByte();
				methodSig.ParamsAfterSentinel = new List<TypeSig>();
			}

			return methodSig;
		}

		/// <summary>
		/// Reads a <see cref="LocalSig"/>
		/// </summary>
		/// <param name="callingConvention">First byte of signature</param>
		/// <returns>A new <see cref="LocalSig"/> instance</returns>
		LocalSig? ReadLocalSig(CallingConvention callingConvention) {
			// The CLR only allows up to 0xFFFF locals
			if (!reader.TryReadCompressedUInt32(out uint count) || count > 0xFFFF)
				return null;
			// Only the number of locals must be in the signature, the types can be after its end
			StartReadingPastTheEnd(out var signature);
			if (count > reader.BytesLeft)
				return null;
			var sig = new LocalSig(callingConvention, count);
			var locals = sig.Locals;
			for (uint i = 0; i < count; i++)
				locals.Add(ReadType());
			StopReadingPastTheEnd(signature);
			return sig;
		}

		/// <summary>
		/// Reads a <see cref="GenericInstMethodSig"/>
		/// </summary>
		/// <param name="callingConvention">First byte of signature</param>
		/// <returns>A new <see cref="GenericInstMethodSig"/> instance</returns>
		GenericInstMethodSig? ReadGenericInstMethod(CallingConvention callingConvention) {
			// The CLR only allows up to 0xFFFF generic arguments
			if (!reader.TryReadCompressedUInt32(out uint count) || count > 0xFFFF || count > reader.BytesLeft)
				return null;
			var sig = new GenericInstMethodSig(callingConvention, count);
			var args = sig.GenericArguments;
			for (uint i = 0; i < count; i++)
				args.Add(ReadType());
			return sig;
		}

		/// <summary>
		/// Reads the address of a runtime type (<see cref="ElementType.Internal"/>, <see cref="ElementType.CModInternal"/>).
		/// It's not data of a file: the runtime wrote a pointer, so it has the size and the byte order of this process.
		/// </summary>
		IntPtr ReadAddress() {
			if (BitConverter.IsLittleEndian)
				return IntPtr.Size == 4 ? new IntPtr(reader.ReadInt32()) : new IntPtr(reader.ReadInt64());
			ulong value = 0;
			for (int i = 0; i < IntPtr.Size; i++)
				value = (value << 8) | reader.ReadByte();
			return IntPtr.Size == 4 ? new IntPtr(unchecked((int)value)) : new IntPtr(unchecked((long)value));
		}

		/// <summary>
		/// Reads the next type
		/// </summary>
		/// <param name="allowTypeSpec"><c>true</c> if a <c>TypeSpec</c> is allowed if the next type is a class/value-type</param>
		/// <returns>A <see cref="TypeSig"/> instance or the invalid type if it can't be read</returns>
		TypeSig ReadType(bool allowTypeSpec = false) {
			if (!recursionCounter.Increment()) {
				// Skip it so the rest of the signature is read from the correct position
				SkipType();
				return InvalidTypeSig.Instance;
			}

			uint num, i;
			TypeSig nextType;
			TypeSig? result = null;
			var etype = (ElementType)reader.ReadByte();
			// The CLR ignores one sentinel before any type (SigParser::SkipAnyVASentinel())
			if (etype == ElementType.Sentinel)
				etype = (ElementType)reader.ReadByte();
			switch (etype) {
			case ElementType.Void: result = corLibTypes.Void; break;
			case ElementType.Boolean: result = corLibTypes.Boolean; break;
			case ElementType.Char: result = corLibTypes.Char; break;
			case ElementType.I1: result = corLibTypes.SByte; break;
			case ElementType.U1: result = corLibTypes.Byte; break;
			case ElementType.I2: result = corLibTypes.Int16; break;
			case ElementType.U2: result = corLibTypes.UInt16; break;
			case ElementType.I4: result = corLibTypes.Int32; break;
			case ElementType.U4: result = corLibTypes.UInt32; break;
			case ElementType.I8: result = corLibTypes.Int64; break;
			case ElementType.U8: result = corLibTypes.UInt64; break;
			case ElementType.R4: result = corLibTypes.Single; break;
			case ElementType.R8: result = corLibTypes.Double; break;
			case ElementType.String: result = corLibTypes.String; break;
			case ElementType.TypedByRef: result = corLibTypes.TypedReference; break;
			case ElementType.I: result = corLibTypes.IntPtr; break;
			case ElementType.U: result = corLibTypes.UIntPtr; break;
			case ElementType.Object: result = corLibTypes.Object; break;

			case ElementType.Ptr: result = new PtrSig(ReadType()); break;
			case ElementType.ByRef: result = new ByRefSig(ReadType()); break;
			case ElementType.ValueType: result = new ValueTypeSig(ReadTypeDefOrRef(allowTypeSpec)); break;
			case ElementType.Class: result = new ClassSig(ReadTypeDefOrRef(allowTypeSpec)); break;
			// It's an invalid signature if it can't be read or if it's not a method signature
			case ElementType.FnPtr: result = new FnPtrSig(ReadSig(ReadSigFlags.FnPtr) as MethodSig); break;
			case ElementType.SZArray: result = new SZArraySig(ReadType()); break;
			case ElementType.CModReqd: result = new CModReqdSig(ReadModifierType(), ReadType()); break;
			case ElementType.CModOpt: result = new CModOptSig(ReadModifierType(), ReadType()); break;
			case ElementType.Pinned: result = new PinnedSig(ReadType()); break;

			case ElementType.Var:
				if (!reader.TryReadCompressedUInt32(out num))
					break;
				result = new GenericVar(num, gpContext.Type);
				break;

			case ElementType.MVar:
				if (!reader.TryReadCompressedUInt32(out num))
					break;
				result = new GenericMVar(num, gpContext.Method);
				break;

			case ElementType.ValueArray:
				nextType = ReadType();
				if (!reader.TryReadCompressedUInt32(out num))
					break;
				result = new ValueArraySig(nextType, num);
				break;

			case ElementType.Module:
				if (!reader.TryReadCompressedUInt32(out num))
					break;
				result = new ModuleSig(num, ReadType());
				break;

			// The CLR uses the next three in its own signatures, but it also reads them in a method signature
			// of a file (not in a field signature)
			case ElementType.VarZapSig:
				if (!reader.TryReadCompressedUInt32(out num))
					break;
				// The generic parameter is found when it's needed: its owner could be the method whose signature this is.
				// The module is the one that is read, or the module of the reader's core library types.
				if ((helper as ModuleDef ?? corLibTypes.Object.TypeDefOrRef?.Module) is ModuleDef ownerModule)
					result = new VarZapSig(num, ownerModule);
				break;

			case ElementType.NativeValueTypeZapSig: result = new NativeValueTypeZapSig(ReadType()); break;
			case ElementType.CanonZapSig:
				// The module is found like the one of a VarZapSig
				if ((helper as ModuleDef ?? corLibTypes.Object.TypeDefOrRef?.Module) is ModuleDef canonOwnerModule)
					result = new CanonZapSig(canonOwnerModule);
				break;

			case ElementType.GenericInst:
				// The CLR only loads the generic instance if the byte is CLASS and the type is a class, or if it's
				// any other byte and the type is a value type
				if (IsGenericInstTypeKindIgnored())
					nextType = new ValueTypeSig(ReadTypeDefOrRef(false));
				else
					nextType = ReadType();
				// The CLR only allows up to 0xFFFF generic arguments
				if (!reader.TryReadCompressedUInt32(out num) || num > 0xFFFF || num > reader.BytesLeft)
					break;
				var genericInstSig = new GenericInstSig(nextType as ClassOrValueTypeSig, num);
				var args = genericInstSig.GenericArguments;
				for (i = 0; i < num; i++)
					args.Add(ReadType());
				result = genericInstSig;
				break;

			case ElementType.Array:
				nextType = ReadType();
				uint rank;
				if (!reader.TryReadCompressedUInt32(out rank))
					break;
				if (rank > MaxArrayRank)
					break;
				if (rank == 0) {
					result = new ArraySig(nextType, rank);
					break;
				}
				// The CLR only reads the rank when it loads the type, so an array at the end of a signature whose
				// sizes or lower bounds are truncated is still an array: keep the values that could be read.
				// It doesn't compare the number of sizes or lower bounds with the rank either.
				var sizes = new List<uint>();
				var lowerBounds = new List<int>();
				bool truncated = !reader.TryReadCompressedUInt32(out num);
				for (i = 0; !truncated && i < num; i++) {
					if (reader.TryReadCompressedUInt32(out uint size))
						sizes.Add(size);
					else
						truncated = true;
				}
				truncated = truncated || !reader.TryReadCompressedUInt32(out num);
				for (i = 0; !truncated && i < num; i++) {
					if (reader.TryReadCompressedInt32(out int lowerBound))
						lowerBounds.Add(lowerBound);
					else
						truncated = true;
				}
				// A value is only truncated at the end of the signature: nothing can follow the array
				if (truncated)
					reader.Position = reader.Length;
				result = new ArraySig(nextType, rank, sizes, lowerBounds);
				break;

			case ElementType.Internal:
				var address = ReadAddress();
				result = helper.ConvertRTInternalAddress(address);
				break;

			case ElementType.CModInternal:
				// The CLR allows this even in metadata signatures
				bool isRequired = reader.ReadByte() != 0;
				address = ReadAddress();
				var modifier = helper.ConvertRTInternalAddress(address).ToTypeDefOrRef();
				nextType = ReadType();
				// If the address can't be converted (always the case when reading a file), ignore the
				// modifier like the CLR does in most cases. When it doesn't, it reads the memory at
				// the address (eg. reflection, unmanaged calling conventions) and will likely crash.
				if (modifier is null)
					result = nextType;
				else if (isRequired)
					result = new CModReqdSig(modifier, nextType);
				else
					result = new CModOptSig(modifier, nextType);
				break;

			case ElementType.End:
			case ElementType.R:
			case ElementType.Sentinel:
			default:
				result = null;
				break;
			}
			recursionCounter.Decrement();
			return result ?? InvalidTypeSig.Instance;
		}

		enum SkipKind : byte {
			Types,
			GenericInstArgs,
			ArrayShape,
			CompressedUInt32,
		}

		readonly struct SkipItem {
			public readonly SkipKind Kind;
			public readonly uint Count;
			public SkipItem(SkipKind kind, uint count) {
				Kind = kind;
				Count = count;
			}
		}

		/// <summary>
		/// Skips a type without using recursion. Called when the recursion limit has been reached.
		/// It accepts the same data as <see cref="ReadType(bool)"/>.
		/// </summary>
		void SkipType() {
			var stack = new List<SkipItem> {
				new(SkipKind.Types, 1)
			};
			SkipItems(stack);
		}

		/// <summary>
		/// Skips a signature without using recursion. Called when the recursion limit has been reached.
		/// It accepts the same data as <see cref="ReadSig(ReadSigFlags)"/>.
		/// </summary>
		/// <param name="flags">Flags</param>
		void SkipSig(ReadSigFlags flags) {
			var stack = new List<SkipItem>();
			SkipSigHeader(stack, flags);
			SkipItems(stack);
		}

		/// <summary>
		/// Skips everything in <paramref name="stack"/>. If an item is invalid, it's treated like
		/// <see cref="ReadType(bool)"/> treats it: only that item (and its unread children) is
		/// abandoned, the remaining items are still skipped so the same bytes are consumed.
		/// </summary>
		/// <param name="stack">Things to skip, the last element is skipped first</param>
		void SkipItems(List<SkipItem> stack) {
			while (stack.Count > 0) {
				int index = stack.Count - 1;
				var item = stack[index];
				stack.RemoveAt(index);
				switch (item.Kind) {
				case SkipKind.Types:
					if (item.Count == 0)
						break;
					if (item.Count > 1)
						stack.Add(new SkipItem(SkipKind.Types, item.Count - 1));
					SkipOneType(stack);
					break;

				case SkipKind.GenericInstArgs:
					// Same checks as ReadType()
					if (reader.TryReadCompressedUInt32(out uint num) && num <= 0xFFFF && num <= reader.BytesLeft)
						stack.Add(new SkipItem(SkipKind.Types, num));
					break;

				case SkipKind.ArrayShape:
					SkipArrayShape();
					break;

				case SkipKind.CompressedUInt32:
					reader.TryReadCompressedUInt32(out _);
					break;

				default:
					throw new InvalidOperationException();
				}
			}
		}

		/// <summary>
		/// Reads the element type and its data, and pushes the things that must be skipped after it.
		/// If it's invalid, nothing is pushed so only this type is abandoned, like in <see cref="ReadType(bool)"/>.
		/// </summary>
		/// <param name="stack">Things to skip, the last element is skipped first</param>
		void SkipOneType(List<SkipItem> stack) {
			var etype = (ElementType)reader.ReadByte();
			// The CLR ignores one sentinel before any type (SigParser::SkipAnyVASentinel())
			if (etype == ElementType.Sentinel)
				etype = (ElementType)reader.ReadByte();
			switch (etype) {
			case ElementType.Void:
			case ElementType.Boolean:
			case ElementType.Char:
			case ElementType.I1:
			case ElementType.U1:
			case ElementType.I2:
			case ElementType.U2:
			case ElementType.I4:
			case ElementType.U4:
			case ElementType.I8:
			case ElementType.U8:
			case ElementType.R4:
			case ElementType.R8:
			case ElementType.String:
			case ElementType.TypedByRef:
			case ElementType.I:
			case ElementType.U:
			case ElementType.Object:
			case ElementType.CanonZapSig:
				return;

			case ElementType.Ptr:
			case ElementType.ByRef:
			case ElementType.SZArray:
			case ElementType.Pinned:
			case ElementType.NativeValueTypeZapSig:
				stack.Add(new SkipItem(SkipKind.Types, 1));
				return;

			case ElementType.ValueType:
			case ElementType.Class:
			case ElementType.Var:
			case ElementType.MVar:
			case ElementType.VarZapSig:
				reader.TryReadCompressedUInt32(out _);
				return;

			// ReadType() reads the next type even if the token is invalid
			case ElementType.CModReqd:
			case ElementType.CModOpt:
				reader.TryReadCompressedUInt32(out _);
				stack.Add(new SkipItem(SkipKind.Types, 1));
				return;

			case ElementType.Module:
				if (!reader.TryReadCompressedUInt32(out _))
					return;
				stack.Add(new SkipItem(SkipKind.Types, 1));
				return;

			case ElementType.FnPtr:
				SkipSigHeader(stack, ReadSigFlags.FnPtr);
				return;

			// The next type comes first so it's pushed last
			case ElementType.ValueArray:
				stack.Add(new SkipItem(SkipKind.CompressedUInt32, 0));
				stack.Add(new SkipItem(SkipKind.Types, 1));
				return;

			case ElementType.GenericInst:
				stack.Add(new SkipItem(SkipKind.GenericInstArgs, 0));
				if (IsGenericInstTypeKindIgnored())
					reader.TryReadCompressedUInt32(out _);
				else
					stack.Add(new SkipItem(SkipKind.Types, 1));
				return;

			case ElementType.Array:
				stack.Add(new SkipItem(SkipKind.ArrayShape, 0));
				stack.Add(new SkipItem(SkipKind.Types, 1));
				return;

			case ElementType.Internal:
				SkipInternalAddress();
				return;

			case ElementType.CModInternal:
				reader.ReadByte();
				SkipInternalAddress();
				stack.Add(new SkipItem(SkipKind.Types, 1));
				return;

			case ElementType.End:
			case ElementType.R:
			case ElementType.Sentinel:
			default:
				return;
			}
		}

		/// <summary>
		/// The generic type of a generic instance is <c>CLASS</c> or <c>VALUETYPE</c> followed by a token. The CLR
		/// reads that byte and only checks whether it's <c>CLASS</c> (<c>SigPointer::GetGenericInstType()</c>): any
		/// other byte followed by a token is a generic value type. If the next byte is such a byte (not
		/// <c>CLASS</c>, not <c>VALUETYPE</c>), it's read and <c>true</c> is returned. Custom modifiers before the
		/// byte are skipped, like the CLR does (<c>SigParser::GetElemType()</c>).
		/// </summary>
		bool IsGenericInstTypeKindIgnored() {
			ElementType kind;
			while (true) {
				if (reader.BytesLeft == 0)
					return false;
				kind = (ElementType)reader.ReadByte();
				if (kind is ElementType.CModReqd or ElementType.CModOpt)
					reader.TryReadCompressedUInt32(out _);
				else if (kind == ElementType.CModInternal) {
					reader.ReadByte();
					SkipInternalAddress();
				}
				else
					break;
			}
			if (kind is ElementType.Class or ElementType.ValueType or ElementType.Internal) {
				reader.Position--;
				return false;
			}
			return true;
		}

		void SkipInternalAddress() {
			// Same size as in ReadType()
			if (IntPtr.Size == 4)
				reader.ReadInt32();
			else
				reader.ReadInt64();
		}

		/// <summary>
		/// Skips the array rank, sizes and lower bounds. Same checks as <see cref="ReadType(bool)"/>
		/// </summary>
		void SkipArrayShape() {
			if (!reader.TryReadCompressedUInt32(out uint rank) || rank > MaxArrayRank)
				return;
			if (rank == 0)
				return;
			// Like ReadType(), truncated sizes or lower bounds are at the end of the signature. Each value is at
			// least one byte, so more values than bytes left are truncated.
			if (!SkipCompressedValues(signed: false) || !SkipCompressedValues(signed: true))
				reader.Position = reader.Length;
		}

		// The signed reader doesn't allow the same first bytes as the unsigned reader
		bool SkipCompressedValues(bool signed) {
			if (!reader.TryReadCompressedUInt32(out uint num) || num > reader.BytesLeft)
				return false;
			for (uint i = 0; i < num; i++) {
				if (signed ? !reader.TryReadCompressedInt32(out _) : !reader.TryReadCompressedUInt32(out _))
					return false;
			}
			return true;
		}

		/// <summary>
		/// Reads the calling convention and counts of a signature, and pushes the types that must
		/// be skipped. Same checks as <see cref="ReadSig(ReadSigFlags)"/>. If it's invalid, nothing is pushed.
		/// </summary>
		/// <param name="stack">Things to skip, the last element is skipped first</param>
		/// <param name="flags">Flags</param>
		void SkipSigHeader(List<SkipItem> stack, ReadSigFlags flags) {
			var callingConvention = (CallingConvention)reader.ReadByte();
			uint count;
			var kind = callingConvention & CallingConvention.Mask;
			// Like ReadSig(): it's a method signature
			if ((flags & ReadSigFlags.FnPtr) != 0 && callingConvention != CallingConvention.Field)
				kind = CallingConvention.Default;
			switch (kind) {
			case CallingConvention.Default:
			case CallingConvention.C:
			case CallingConvention.StdCall:
			case CallingConvention.ThisCall:
			case CallingConvention.FastCall:
			case CallingConvention.VarArg:
			case CallingConvention.Unmanaged:
			case CallingConvention.NativeVarArg:
			case CallingConvention.Async:
			case CallingConvention.Property:
				if ((callingConvention & CallingConvention.Generic) != 0) {
					if (!reader.TryReadCompressedUInt32(out _))
						return;
				}
				if (!reader.TryReadCompressedUInt32(out count) || count > 0xFFFF || count > reader.BytesLeft)
					return;
				// Return type + params
				stack.Add(new SkipItem(SkipKind.Types, count + 1));
				return;

			case CallingConvention.Field:
				stack.Add(new SkipItem(SkipKind.Types, 1));
				return;

			case CallingConvention.LocalSig:
			case CallingConvention.GenericInst:
				if (!reader.TryReadCompressedUInt32(out count) || count > 0xFFFF || count > reader.BytesLeft)
					return;
				stack.Add(new SkipItem(SkipKind.Types, count));
				return;

			default:
				return;
			}
		}

		bool PeekIsSentinel() {
			if (reader.BytesLeft == 0)
				return false;
			var pos = reader.Position;
			var etype = (ElementType)reader.ReadByte();
			reader.Position = pos;
			return etype == ElementType.Sentinel;
		}

		// Returns the invalid type reference if it can't be read
		ITypeDefOrRef ReadModifierType() {
			if (helper is not ICustomModifierResolver resolver)
				return ReadTypeDefOrRef(true);
			if (!reader.TryReadCompressedUInt32(out uint codedToken))
				return InvalidTypeDefOrRef.Instance;
			return InvalidTypeDefOrRef.IfNull(resolver.ResolveCustomModifier(codedToken));
		}

		ITypeDefOrRef ReadTypeDefOrRef(bool allowTypeSpec) {
			if (!reader.TryReadCompressedUInt32(out uint codedToken))
				return InvalidTypeDefOrRef.Instance;
			if (CodedToken.TypeDefOrRef.Decode2(codedToken).Table == Table.TypeSpec) {
				if (!allowTypeSpec)
					return InvalidTypeDefOrRef.Instance;
				// If the TypeSpec hasn't been read yet, its signature is read now, while this signature
				// is being read. It continues at our recursion depth, see TypeSpecMD.Create().
				TypeSpecMD.SetOuterSignatureDepth(recursionCounter.Counter);
			}
			return InvalidTypeDefOrRef.IfNull(helper.ResolveTypeDefOrRef(codedToken, default));
		}
	}
}
