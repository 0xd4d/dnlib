// dnlib: See LICENSE.txt for more info

using System;
using System.IO;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Helps <see cref="SignatureWriter"/> map <see cref="ITypeDefOrRef"/>s to tokens
	/// </summary>
	public interface ISignatureWriterHelper : IWriterError {
		/// <summary>
		/// Returns a <c>TypeDefOrRef</c> encoded token
		/// </summary>
		/// <param name="typeDefOrRef">A <c>TypeDefOrRef</c> type</param>
		uint ToEncodedToken(ITypeDefOrRef typeDefOrRef);
	}

	/// <summary>
	/// Writes signatures
	/// </summary>
	public struct SignatureWriter : IDisposable {
		readonly ISignatureWriterHelper helper;
		RecursionCounter recursionCounter;
		readonly MemoryStream outStream;
		readonly DataWriter writer;
		readonly bool disposeStream;
		bool isFieldSig;

		/// <summary>
		/// Write a <see cref="TypeSig"/> signature
		/// </summary>
		/// <param name="helper">Helper</param>
		/// <param name="typeSig">The type</param>
		/// <returns>The signature as a byte array</returns>
		public static byte[] Write(ISignatureWriterHelper helper, TypeSig? typeSig) {
			using var writer = new SignatureWriter(helper);
			writer.Write(typeSig);
			return writer.GetResult();
		}

		internal static byte[] Write(ISignatureWriterHelper helper, TypeSig? typeSig, DataWriterContext context) {
			using var writer = new SignatureWriter(helper, context);
			writer.Write(typeSig);
			return writer.GetResult();
		}

		/// <summary>
		/// Write a <see cref="CallingConventionSig"/> signature
		/// </summary>
		/// <param name="helper">Helper</param>
		/// <param name="sig">The signature</param>
		/// <returns>The signature as a byte array</returns>
		public static byte[] Write(ISignatureWriterHelper helper, CallingConventionSig? sig) {
			using var writer = new SignatureWriter(helper);
			writer.Write(sig);
			return writer.GetResult();
		}

		internal static byte[] Write(ISignatureWriterHelper helper, CallingConventionSig? sig, DataWriterContext context) {
			using var writer = new SignatureWriter(helper, context);
			writer.Write(sig);
			return writer.GetResult();
		}

		SignatureWriter(ISignatureWriterHelper helper) {
			this.helper = helper;
			recursionCounter = new RecursionCounter();
			outStream = new MemoryStream();
			writer = new DataWriter(outStream);
			disposeStream = true;
		}

		SignatureWriter(ISignatureWriterHelper helper, DataWriterContext context) {
			this.helper = helper;
			recursionCounter = new RecursionCounter();
			outStream = context.OutStream;
			writer = context.Writer;
			disposeStream = false;
			outStream.SetLength(0);
			outStream.Position = 0;
		}

		readonly byte[] GetResult() => outStream.ToArray();
		readonly uint WriteCompressedUInt32(uint value) => writer.WriteCompressedUInt32(helper, value);
		readonly int WriteCompressedInt32(int value) => writer.WriteCompressedInt32(helper, value);

		void Write(TypeSig? typeSig) {
			const ElementType DEFAULT_ELEMENT_TYPE = ElementType.Boolean;
			if (typeSig is null) {
				helper.Error("TypeSig is null");
				writer.WriteByte((byte)DEFAULT_ELEMENT_TYPE);
				return;
			}
			if (typeSig.IsInvalid) {
				// It couldn't be read (invalid metadata) or the user passed in null
				helper.Error("TypeSig is invalid");
				writer.WriteByte((byte)DEFAULT_ELEMENT_TYPE);
				return;
			}
			if (!recursionCounter.Increment()) {
				helper.Error("Infinite recursion");
				writer.WriteByte((byte)DEFAULT_ELEMENT_TYPE);
				return;
			}

			uint count;
			switch (typeSig.ElementType) {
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
			case ElementType.Sentinel:
			case ElementType.CanonZapSig:
				writer.WriteByte((byte)typeSig.ElementType);
				break;

			case ElementType.Ptr:
			case ElementType.ByRef:
			case ElementType.SZArray:
			case ElementType.Pinned:
			case ElementType.NativeValueTypeZapSig:
				writer.WriteByte((byte)typeSig.ElementType);
				Write(typeSig.Next);
				break;

			case ElementType.VarZapSig:
				writer.WriteByte((byte)typeSig.ElementType);
				WriteCompressedUInt32(((VarZapSig)typeSig).GenericParamRid);
				break;

			case ElementType.ValueType:
			case ElementType.Class:
				writer.WriteByte((byte)typeSig.ElementType);
				var tdr = ((TypeDefOrRefSig)typeSig).TypeDefOrRef;
				// The CLR throws a BadImageFormatException and SignatureReader reads a null type
				if (tdr is TypeSpec)
					helper.Error("A ClassSig/ValueTypeSig can't have a TypeSpec, only a TypeDef or a TypeRef. Use the TypeSpec's TypeSig.");
				Write(tdr);
				break;

			case ElementType.Var:
			case ElementType.MVar:
				writer.WriteByte((byte)typeSig.ElementType);
				WriteCompressedUInt32(((GenericSig)typeSig).Number);
				break;

			case ElementType.Array:
				writer.WriteByte((byte)typeSig.ElementType);
				var ary = (ArraySig)typeSig;
				Write(ary.Next);
				WriteCompressedUInt32(ary.Rank);
				if (ary.Rank == 0)
					break;
				count = WriteCompressedUInt32((uint)ary.Sizes.Count);
				for (uint i = 0; i < count; i++)
					WriteCompressedUInt32(ary.Sizes[(int)i]);
				count = WriteCompressedUInt32((uint)ary.LowerBounds.Count);
				for (uint i = 0; i < count; i++)
					WriteCompressedInt32(ary.LowerBounds[(int)i]);
				break;

			case ElementType.GenericInst:
				writer.WriteByte((byte)typeSig.ElementType);
				var gis = (GenericInstSig)typeSig;
				Write(gis.GenericType);
				count = WriteCompressedUInt32((uint)gis.GenericArguments.Count);
				for (uint i = 0; i < count; i++)
					Write(gis.GenericArguments[(int)i]);
				break;

			case ElementType.ValueArray:
				writer.WriteByte((byte)typeSig.ElementType);
				Write(typeSig.Next);
				WriteCompressedUInt32(((ValueArraySig)typeSig).Size);
				break;

			case ElementType.FnPtr:
				writer.WriteByte((byte)typeSig.ElementType);
				Write(((FnPtrSig)typeSig).MethodSig);
				break;

			case ElementType.CModReqd:
			case ElementType.CModOpt:
				writer.WriteByte((byte)typeSig.ElementType);
				WriteModifier(((ModifierSig)typeSig).Modifier);
				Write(typeSig.Next);
				break;

			case ElementType.Module:
				writer.WriteByte((byte)typeSig.ElementType);
				WriteCompressedUInt32(((ModuleSig)typeSig).Index);
				Write(typeSig.Next);
				break;

			case ElementType.End:
			case ElementType.R:
			case ElementType.Internal:
			case ElementType.CModInternal:
			default:
				helper.Error("Unknown or unsupported element type");
				writer.WriteByte((byte)DEFAULT_ELEMENT_TYPE);
				break;
			}

			recursionCounter.Decrement();
		}

		readonly void WriteModifier(ITypeDefOrRef modifier) {
			// The runtime skips a modifier in most signatures, it doesn't matter if its type exists (eg. in an obfuscated
			// file). It reads the modifiers of a field, so it's an error there, and if the helper can't be warned.
			if (modifier.IsInvalid() && !isFieldSig && helper is IWriterWarning warning) {
				warning.Warning("The type of a custom modifier is invalid, token 0 is written");
				WriteCompressedUInt32(0);
				return;
			}
			Write(modifier);
		}

		readonly void Write(ITypeDefOrRef? tdr) {
			if (tdr is null) {
				helper.Error("TypeDefOrRef is null");
				WriteCompressedUInt32(0);
				return;
			}
			if (tdr.IsInvalid()) {
				// It couldn't be read (invalid metadata) or the user passed in null
				helper.Error("TypeDefOrRef is invalid");
				WriteCompressedUInt32(0);
				return;
			}

			uint encodedToken = helper.ToEncodedToken(tdr);
			if (encodedToken > 0x1FFFFFFF) {
				helper.Error("Encoded token doesn't fit in 29 bits");
				encodedToken = 0;
			}
			WriteCompressedUInt32(encodedToken);
		}

		void Write(CallingConventionSig? sig) {
			if (sig is null) {
				helper.Error("sig is null");
				return;
			}
			if (sig.IsInvalid) {
				// It couldn't be read (invalid metadata) or the user passed in null
				helper.Error("sig is invalid");
				return;
			}
			// Don't increment recursionCounter here. This method only dispatches to the
			// typed Write() overloads which increment it. Counting here too would count each
			// sig twice and the writer would fail on sigs the reader (one count per sig) can read.

			MethodBaseSig? mbs;
			FieldSig? fs;
			LocalSig? ls;
			GenericInstMethodSig? gim;

			if ((mbs = sig as MethodBaseSig) is not null)
				Write(mbs);
			else if ((fs = sig as FieldSig) is not null)
				Write(fs);
			else if ((ls = sig as LocalSig) is not null)
				Write(ls);
			else if ((gim = sig as GenericInstMethodSig) is not null)
				Write(gim);
			else {
				helper.Error("Unknown calling convention sig");
				writer.WriteByte((byte)sig.GetCallingConvention());
			}
		}

		void Write(MethodBaseSig? sig) {
			if (sig is null) {
				helper.Error("sig is null");
				return;
			}
			if (sig.IsInvalid) {
				// It couldn't be read (invalid metadata) or the user passed in null
				helper.Error("sig is invalid");
				return;
			}
			if (!recursionCounter.Increment()) {
				helper.Error("Infinite recursion");
				return;
			}

			writer.WriteByte((byte)sig.GetCallingConvention());
			if (sig.Generic)
				WriteCompressedUInt32(sig.GenParamCount);

			uint numParams = (uint)sig.Params.Count;
			if (sig.ParamsAfterSentinel is not null)
				numParams += (uint)sig.ParamsAfterSentinel.Count;

			uint count = WriteCompressedUInt32(numParams);
			Write(sig.RetType);
			for (uint i = 0; i < count && i < (uint)sig.Params.Count; i++)
				Write(sig.Params[(int)i]);

			// Like the reader: a sentinel if the list isn't null, even if it's empty
			if (sig.ParamsAfterSentinel is not null) {
				writer.WriteByte((byte)ElementType.Sentinel);
				for (uint i = 0, j = (uint)sig.Params.Count; i < (uint)sig.ParamsAfterSentinel.Count && j < count; i++, j++)
					Write(sig.ParamsAfterSentinel[(int)i]);
			}

			recursionCounter.Decrement();
		}

		// Only called by Write(CallingConventionSig): sig is valid and it's not in another signature, but it's counted
		// like the reader counts it
		void Write(FieldSig sig) {
			recursionCounter.Increment();

			writer.WriteByte((byte)sig.GetCallingConvention());
			isFieldSig = true;
			Write(sig.Type);
			isFieldSig = false;

			recursionCounter.Decrement();
		}

		// Only called by Write(CallingConventionSig): sig is valid and it's not in another signature, but it's counted
		// like the reader counts it
		void Write(LocalSig sig) {
			recursionCounter.Increment();

			writer.WriteByte((byte)sig.GetCallingConvention());
			uint count = WriteCompressedUInt32((uint)sig.Locals.Count);
			if (count >= 0x10000) {
				// The CLR throws if the count doesn't fit in 16 bits (so ldloc 0xFFFF is always invalid, see the
				// ldloc documentation)
				helper.Error("Too many locals, max number of locals is 65535 (0xFFFF)");
			}
			for (uint i = 0; i < count; i++)
				Write(sig.Locals[(int)i]);

			recursionCounter.Decrement();
		}

		// Only called by Write(CallingConventionSig): sig is valid and it's not in another signature, but it's counted
		// like the reader counts it
		void Write(GenericInstMethodSig sig) {
			recursionCounter.Increment();

			writer.WriteByte((byte)sig.GetCallingConvention());
			uint count = WriteCompressedUInt32((uint)sig.GenericArguments.Count);
			for (uint i = 0; i < count; i++)
				Write(sig.GenericArguments[(int)i]);

			recursionCounter.Decrement();
		}

		/// <inheritdoc/>
		public readonly void Dispose() {
			if (!disposeStream)
				return;
			outStream?.Dispose();
		}
	}
}
