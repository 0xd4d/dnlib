// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics.CodeAnalysis;
using dnlib.DotNet.Writer;

namespace dnlib.DotNet.Pdb.Portable {
	readonly struct LocalConstantSigBlobWriter {
		readonly IWriterError helper;
		readonly Metadata systemMetadata;
		readonly Action<string> warning;
		readonly bool isOriginal;

		LocalConstantSigBlobWriter(IWriterError helper, Metadata systemMetadata, Action<string> warning, bool isOriginal) {
			this.warning = warning;
			this.isOriginal = isOriginal;
			this.helper = helper;
			this.systemMetadata = systemMetadata;
		}

		// isOriginal: true if the constant was read from a file and wasn't changed. Only lost data is reported.
		public static void Write(IWriterError helper, Metadata systemMetadata, DataWriter writer, TypeSig? type, object? value, Action<string> warning, bool isOriginal) {
			var sigWriter = new LocalConstantSigBlobWriter(helper, systemMetadata, warning, isOriginal);
			sigWriter.Write(writer, type, value);
		}

		void Write(DataWriter writer, TypeSig? type, object? value) {
			for (; ; type = type.Next) {
				if (type is null)
					return;

				var et = type.ElementType;
				if (type is CorLibTypeSig corLibType && IsGeneralConstant(et, value)) {
					// Roslyn's expression evaluator ignores such a constant and all constants after it
					if (!isOriginal && IsNullPrimitiveConstant(type, value))
						warning(GetNullPrimitiveConstantMessage(type));
					writer.WriteByte((byte)ElementType.ValueType);
					WriteTypeDefOrRef(writer, corLibType.TypeDefOrRef);
					WriteValueTypeValue(writer, value);
					return;
				}
				writer.WriteByte((byte)et);
				switch (et) {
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
					WritePrimitiveValue(writer, et, value);
					return;

				case ElementType.R4:
					if (value is float r4)
						writer.WriteSingle(r4);
					else {
						helper.Error("Expected a Single constant");
						writer.WriteSingle(0);
					}
					return;

				case ElementType.R8:
					if (value is double r8)
						writer.WriteDouble(r8);
					else {
						helper.Error("Expected a Double constant");
						writer.WriteDouble(0);
					}
					return;

				case ElementType.String:
					if (value is null)
						writer.WriteByte((byte)0xFF);
					else if (value is string s)
						writer.WriteBytes(Utils.GetUtf16Bytes(s));
					else
						helper.Error("Expected a String constant");
					return;

				case ElementType.Ptr:
				case ElementType.ByRef:
					// The reader can read a pointer or by-ref type in front of a type and its value. The format doesn't
					// allow it, and it's only written if there's a value.
					if (value is not (null or byte[]))
						break;
					goto case ElementType.FnPtr;

				case ElementType.FnPtr:
				case ElementType.Array:
				case ElementType.SZArray:
					// Only PrimitiveConstant, EnumConstant and GeneralConstant are allowed at the top level of
					// the blob, so like Roslyn, other types are a (CLASS|VALUETYPE) TypeSpec. These aren't value
					// types (Roslyn uses CLASS for pointers too) and the value is null.
					WriteGeneralConstant(writer, false, new TypeSpecUser(type), value);
					return;

				case ElementType.Var:
				case ElementType.MVar:
					WriteGeneralConstant(writer, IsValueType((GenericSig)type), new TypeSpecUser(type), value);
					return;

				case ElementType.TypedByRef:
					WriteGeneralConstant(writer, true, ((CorLibTypeSig)type).TypeDefOrRef, value);
					return;

				case ElementType.I:
				case ElementType.U:
					// Like Roslyn, a native int constant is written as its value's primitive type, eg. I4. A
					// constant without a value is the default value of the type.
					var valueEt = GetPrimitiveElementType(value);
					if (valueEt != ElementType.End) {
						writer.Position--;
						writer.WriteByte((byte)valueEt);
						WritePrimitiveValue(writer, valueEt, value);
					}
					else
						WriteGeneralConstant(writer, true, ((CorLibTypeSig)type).TypeDefOrRef, value);
					return;

				case ElementType.Object:
					// OBJECT has no value, it's a null reference
					if (value is not null)
						helper.Error("Expected a null constant");
					return;

				case ElementType.ValueType:
					var tdr = ((ValueTypeSig)type).TypeDefOrRef;
					// Check for Decimal/DateTime before resolving the type since resolving can fail
					if (GetName(tdr, out var ns, out var name) && ns == stringSystem && tdr.DefinitionAssembly.IsCorLib()) {
						if (name == stringDecimal) {
							WriteTypeDefOrRef(writer, tdr);
							if (value is decimal d) {
								var bits = decimal.GetBits(d);
								writer.WriteByte((byte)(((unchecked((uint)bits[3]) >> 31) << 7) | ((unchecked((uint)bits[3]) >> 16) & 0x7F)));
								writer.WriteInt32(bits[0]);
								writer.WriteInt32(bits[1]);
								writer.WriteInt32(bits[2]);
							}
							else {
								helper.Error("Expected a Decimal constant");
								writer.WriteBytes(new byte[13]);
							}
							return;
						}
						if (name == stringDateTime) {
							WriteTypeDefOrRef(writer, tdr);
							if (value is DateTime dateTime)
								writer.WriteInt64(dateTime.Ticks);
							else {
								helper.Error("Expected a DateTime constant");
								writer.WriteInt64(0);
							}
							return;
						}
					}

					// An enum constant without a value or with a byte[] is written like a struct, see IsGeneralConstant()
					if (value is not (null or byte[]) && TryWriteEnumConstant(writer, tdr, tdr, value))
						return;

					WriteTypeDefOrRef(writer, tdr);
					WriteValueTypeValue(writer, value);
					return;

				case ElementType.GenericInst:
					// GENERICINST isn't allowed at the top level of the blob. An enum (eg. one nested in
					// a generic type) is an EnumConstant, anything else is (CLASS|VALUETYPE) TypeSpec.
					var gis = (GenericInstSig)type;
					bool isValueType = gis.GenericType is ValueTypeSig;
					var gisTypeSpec = new TypeSpecUser(gis);
					if (isValueType && value is not (null or byte[]) && TryWriteEnumConstant(writer, gis.GenericType?.TypeDefOrRef, gisTypeSpec, value))
						return;

					writer.Position--;
					writer.WriteByte((byte)(isValueType ? ElementType.ValueType : ElementType.Class));
					WriteTypeDefOrRef(writer, gisTypeSpec);
					if (isValueType)
						WriteValueTypeValue(writer, value);
					else
						WriteClassValue(writer, value);
					return;

				case ElementType.Class:
					WriteTypeDefOrRef(writer, ((ClassSig)type).TypeDefOrRef);
					WriteClassValue(writer, value);
					return;

				case ElementType.CModReqd:
				case ElementType.CModOpt:
					WriteTypeDefOrRef(writer, ((ModifierSig)type).Modifier);
					break;

				case ElementType.End:
				case ElementType.Void:
				case ElementType.ValueArray:
				case ElementType.R:
				case ElementType.Internal:
				case ElementType.CModInternal:
				case ElementType.VarZapSig:
				case ElementType.NativeValueTypeZapSig:
				case ElementType.CanonZapSig:
				case ElementType.Module:
				case ElementType.Sentinel:
				case ElementType.Pinned:
				default:
					helper.Error2("Unsupported element type in LocalConstant sig blob: {0}.", et);
					return;
				}
			}
		}

		/// <summary>
		/// Writes an EnumConstant: the type code of the value, the value and the enum type. The element type byte has
		/// already been written.
		/// </summary>
		/// <param name="writer">Writer</param>
		/// <param name="tdr">The enum, or the generic type if it's a generic instance</param>
		/// <param name="enumType">The type to write</param>
		/// <param name="value">Value</param>
		/// <returns><c>false</c> if it's not an enum constant and nothing was written</returns>
		bool TryWriteEnumConstant(DataWriter writer, ITypeDefOrRef? tdr, ITypeDefOrRef? enumType, object? value) {
			var td = tdr.ResolveTypeDef();
			bool isEnum = td is not null && td.IsEnum;
			var underlyingEt = isEnum ? td!.GetEnumUnderlyingType().RemovePinnedAndModifiers().GetElementType() : ElementType.End;
			// A Windows PDB stores a small enum value as an Int16 or UInt16. PdbState converts the value when it reads the PDB, but
			// it doesn't resolve types, so it can't convert the value of an enum that's defined in another assembly.
			value = PdbState.FixWindowsPdbEnumValue(underlyingEt, value);
			// The CLR allows enums with a floating point type, but an EnumConstant can only have an integer, a Boolean or a Char
			if (value is float or double && ((td is null && tdr is TypeRef) || (isEnum && underlyingEt is ElementType.R4 or ElementType.R8 or ElementType.End))) {
				warning($"A portable PDB can't store a floating point value of an enum. The type {enumType?.FullName} isn't written, only the value");
				writer.Position--;
				if (value is float r4) {
					writer.WriteByte((byte)ElementType.R4);
					writer.WriteSingle(r4);
				}
				else {
					writer.WriteByte((byte)ElementType.R8);
					writer.WriteDouble((double)value);
				}
				return true;
			}
			// The value says what the type code is, also if the type can be resolved and has another underlying type or
			// isn't an enum: the reader doesn't resolve the type, so it can read such a constant
			var et = GetPrimitiveElementType(value);
			if (et == ElementType.End) {
				if (!isEnum)
					return false;
				if (!IsPrimitive(underlyingEt)) {
					helper.Error("Invalid enum underlying type");
					return true;
				}
				// It's an error, the value isn't an integer
				et = underlyingEt;
			}
			else if (!isOriginal && et != underlyingEt && IsPrimitive(underlyingEt)) {
				// Roslyn's expression evaluator ignores such a constant and all constants after it
				warning($"The type of the value is {et}, but the underlying type of the enum is {underlyingEt}");
			}
			writer.Position--;
			writer.WriteByte((byte)et);
			WritePrimitiveValue(writer, et, value);
			WriteTypeDefOrRef(writer, enumType);
			return true;
		}

		// true if a constant of a core library type is a GeneralConstant: VALUETYPE, the type and optional bytes. The
		// reader reads the type as eg. I4, and the value is null if there are no bytes, else it's a byte[].
		// A constant without a value is the default value of its type (a primitive type code must have a value). Bytes
		// have no meaning if the type isn't Decimal or DateTime, they're only kept so they can be written again.
		static bool IsGeneralConstant(ElementType et, object? value) =>
			value is byte[] || (value is null && (IsPrimitive(et) || et is ElementType.R4 or ElementType.R8 or ElementType.Void));

		/// <summary>
		/// Checks whether it's a constant without a value, but its type is a primitive type. No compiler writes it.
		/// </summary>
		public static bool IsNullPrimitiveConstant(TypeSig? type, object? value) =>
			value is null && type.RemovePinnedAndModifiers().GetElementType() is var et && (IsPrimitive(et) || et is ElementType.R4 or ElementType.R8);

		public static string GetNullPrimitiveConstantMessage(TypeSig type) =>
			$"The value is null, but the type is {type.RemovePinnedAndModifiers().GetElementType()}. A constant of a primitive type must have a value";

		// The element type byte has already been written
		void WriteGeneralConstant(DataWriter writer, bool isValueType, ITypeDefOrRef? tdr, object? value) {
			writer.Position--;
			writer.WriteByte((byte)(isValueType ? ElementType.ValueType : ElementType.Class));
			WriteTypeDefOrRef(writer, tdr);
			if (isValueType)
				WriteValueTypeValue(writer, value);
			else
				WriteClassValue(writer, value);
		}

		// A generic parameter is a value type if it has the struct constraint. Its constraints are only known
		// if the signature has an owner.
		static bool IsValueType(GenericSig sig) => sig.GenericParam?.HasNotNullableValueTypeConstraint == true;

		void WriteValueTypeValue(DataWriter writer, object? value) {
			if (value is byte[] data)
				writer.WriteBytes(data);
			else if (value is not null)
				helper.Error2("Unsupported constant: {0}.", value.GetType().FullName);
		}

		void WriteClassValue(DataWriter writer, object? value) {
			if (value is byte[] data)
				writer.WriteBytes(data);
			else if (value is not null)
				helper.Error("Expected a null constant");
		}

		static bool IsPrimitive(ElementType et) => et switch {
			ElementType.Boolean or ElementType.Char or ElementType.I1 or ElementType.U1 or ElementType.I2 or ElementType.U2 or ElementType.I4 or
				ElementType.U4 or ElementType.I8 or ElementType.U8 => true,
			_ => false,
		};

		static ElementType GetPrimitiveElementType(object? value) =>
			value switch {
				bool => ElementType.Boolean,
				char => ElementType.Char,
				sbyte => ElementType.I1,
				byte => ElementType.U1,
				short => ElementType.I2,
				ushort => ElementType.U2,
				int => ElementType.I4,
				uint => ElementType.U4,
				long => ElementType.I8,
				ulong => ElementType.U8,
				_ => ElementType.End,
			};

		static readonly UTF8String stringSystem = new("System");
		static readonly UTF8String stringDecimal = new("Decimal");
		static readonly UTF8String stringDateTime = new("DateTime");

		static bool GetName([NotNullWhen(true)] ITypeDefOrRef? tdr, [NotNullWhen(true)] out UTF8String? @namespace, [NotNullWhen(true)] out UTF8String? name) {
			if (tdr is TypeRef tr) {
				@namespace = tr.Namespace;
				name = tr.Name;
				return true;
			}

			if (tdr is TypeDef td) {
				@namespace = td.Namespace;
				name = td.Name;
				return true;
			}

			@namespace = null;
			name = null;
			return false;
		}

		void WritePrimitiveValue(DataWriter writer, ElementType et, object? value) {
			switch (et) {
			case ElementType.Boolean:
				if (value is bool b)
					writer.WriteBoolean(b);
				else {
					helper.Error("Expected a Boolean constant");
					writer.WriteBoolean(false);
				}
				break;

			case ElementType.Char:
				if (value is char c)
					writer.WriteUInt16(c);
				else {
					helper.Error("Expected a Char constant");
					writer.WriteUInt16(0);
				}
				break;

			case ElementType.I1:
				if (value is sbyte i1)
					writer.WriteSByte(i1);
				else {
					helper.Error("Expected a SByte constant");
					writer.WriteSByte(0);
				}
				break;

			case ElementType.U1:
				if (value is byte u1)
					writer.WriteByte(u1);
				else {
					helper.Error("Expected a Byte constant");
					writer.WriteByte(0);
				}
				break;

			case ElementType.I2:
				if (value is short i2)
					writer.WriteInt16(i2);
				else {
					helper.Error("Expected an Int16 constant");
					writer.WriteInt16(0);
				}
				break;

			case ElementType.U2:
				if (value is ushort u2)
					writer.WriteUInt16(u2);
				else {
					helper.Error("Expected a UInt16 constant");
					writer.WriteUInt16(0);
				}
				break;

			case ElementType.I4:
				if (value is int i4)
					writer.WriteInt32(i4);
				else {
					helper.Error("Expected an Int32 constant");
					writer.WriteInt32(0);
				}
				break;

			case ElementType.U4:
				if (value is uint u4)
					writer.WriteUInt32(u4);
				else {
					helper.Error("Expected a UInt32 constant");
					writer.WriteUInt32(0);
				}
				break;

			case ElementType.I8:
				if (value is long i8)
					writer.WriteInt64(i8);
				else {
					helper.Error("Expected an Int64 constant");
					writer.WriteInt64(0);
				}
				break;

			case ElementType.U8:
				if (value is ulong u8)
					writer.WriteUInt64(u8);
				else {
					helper.Error("Expected a UInt64 constant");
					writer.WriteUInt64(0);
				}
				break;

			default:
				throw new InvalidOperationException();
			}
		}

		void WriteTypeDefOrRef(DataWriter writer, ITypeDefOrRef? tdr) {
			if (!MD.CodedToken.TypeDefOrRef.Encode(systemMetadata.GetToken(tdr), out uint codedToken)) {
				helper.Error("Couldn't encode a TypeDefOrRef");
				return;
			}
			writer.WriteCompressedUInt32(codedToken);
		}
	}
}
