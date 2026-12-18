// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using dnlib.IO;

namespace dnlib.DotNet.Pdb.Portable {
	struct LocalConstantSigBlobReader {
		readonly ModuleDef module;
		DataReader reader;
		readonly GenericParamContext gpContext;
		RecursionCounter recursionCounter;

		public LocalConstantSigBlobReader(ModuleDef module, ref DataReader reader, GenericParamContext gpContext) {
			this.module = module;
			this.reader = reader;
			this.gpContext = gpContext;
			recursionCounter = default;
		}

		public bool Read(out TypeSig? type, out object? value) {
			bool b = ReadCatch(out type, out value);
			Debug2.AssertInput(!b || reader.Position == reader.Length);
			return b;
		}

		bool ReadCatch(out TypeSig? type, out object? value) {
			try {
				return ReadCore(out type, out value);
			}
			catch {
			}
			type = null;
			value = null;
			return false;
		}

		bool ReadCore(out TypeSig? type, out object? value) {
			if (!recursionCounter.Increment()) {
				type = null;
				value = null;
				return false;
			}

			bool res;
			ITypeDefOrRef? tdr;
			var et = (ElementType)reader.ReadByte();
			switch (et) {
			case ElementType.Boolean:
				type = module.CorLibTypes.Boolean;
				value = reader.ReadBoolean();
				if (reader.Position < reader.Length)
					type = ReadEnumTypeSig(type);
				res = true;
				break;

			case ElementType.Char:
				type = module.CorLibTypes.Char;
				value = reader.ReadChar();
				if (reader.Position < reader.Length)
					type = ReadEnumTypeSig(type);
				res = true;
				break;

			case ElementType.I1:
				type = module.CorLibTypes.SByte;
				value = reader.ReadSByte();
				if (reader.Position < reader.Length)
					type = ReadEnumTypeSig(type);
				res = true;
				break;

			case ElementType.U1:
				type = module.CorLibTypes.Byte;
				value = reader.ReadByte();
				if (reader.Position < reader.Length)
					type = ReadEnumTypeSig(type);
				res = true;
				break;

			case ElementType.I2:
				type = module.CorLibTypes.Int16;
				value = reader.ReadInt16();
				if (reader.Position < reader.Length)
					type = ReadEnumTypeSig(type);
				res = true;
				break;

			case ElementType.U2:
				type = module.CorLibTypes.UInt16;
				value = reader.ReadUInt16();
				if (reader.Position < reader.Length)
					type = ReadEnumTypeSig(type);
				res = true;
				break;

			case ElementType.I4:
				type = module.CorLibTypes.Int32;
				value = reader.ReadInt32();
				if (reader.Position < reader.Length)
					type = ReadEnumTypeSig(type);
				res = true;
				break;

			case ElementType.U4:
				type = module.CorLibTypes.UInt32;
				value = reader.ReadUInt32();
				if (reader.Position < reader.Length)
					type = ReadEnumTypeSig(type);
				res = true;
				break;

			case ElementType.I8:
				type = module.CorLibTypes.Int64;
				value = reader.ReadInt64();
				if (reader.Position < reader.Length)
					type = ReadEnumTypeSig(type);
				res = true;
				break;

			case ElementType.U8:
				type = module.CorLibTypes.UInt64;
				value = reader.ReadUInt64();
				if (reader.Position < reader.Length)
					type = ReadEnumTypeSig(type);
				res = true;
				break;

			case ElementType.R4:
				type = module.CorLibTypes.Single;
				value = reader.ReadSingle();
				res = true;
				break;

			case ElementType.R8:
				type = module.CorLibTypes.Double;
				value = reader.ReadDouble();
				res = true;
				break;

			case ElementType.String:
				type = module.CorLibTypes.String;
				value = ReadString();
				res = true;
				break;

			case ElementType.Ptr:
				res = ReadCatch(out type, out value);
				if (res)
					type = type is null ? null : new PtrSig(type);
				break;

			case ElementType.ByRef:
				res = ReadCatch(out type, out value);
				if (res)
					type = type is null ? null : new ByRefSig(type);
				break;

			case ElementType.Object:
				type = module.CorLibTypes.Object;
				value = null;
				res = true;
				break;

			case ElementType.ValueType:
				tdr = ReadTypeDefOrRef();
				// Don't use ToTypeSig() since it creates a ClassSig if it can't resolve the type
				type = tdr is null ? null : (TypeSig?)module.CorLibTypes.GetCorLibTypeSig(tdr) ?? GetTypeSpecSig(tdr) ?? new ValueTypeSig(tdr);
				value = null;
				if (GetName(tdr, out var ns, out var name) && ns == stringSystem && tdr.DefinitionAssembly.IsCorLib()) {
					if (name == stringDecimal) {
						if (reader.Length - reader.Position != 13)
							goto default;
						try {
							byte b = reader.ReadByte();
							value = new Decimal(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), (b & 0x80) != 0, (byte)(b & 0x7F));
						}
						catch {
							goto default;
						}
					}
					else if (name == stringDateTime) {
						if (reader.Length - reader.Position != 8)
							goto default;
						try {
							value = new DateTime(reader.ReadInt64());
						}
						catch {
							goto default;
						}
					}
				}
				if (value is null && reader.Position != reader.Length)
					value = reader.ReadRemainingBytes();
				res = true;
				break;

			case ElementType.Class:
				tdr = ReadTypeDefOrRef();
				type = GetTypeSpecSig(tdr) ?? new ClassSig(tdr);
				value = reader.Position == reader.Length ? null : reader.ReadRemainingBytes();
				res = true;
				break;

			case ElementType.CModReqd:
				tdr = ReadTypeDefOrRef();
				res = ReadCatch(out type, out value);
				if (res)
					type = type is null ? null : new CModReqdSig(tdr, type);
				break;

			case ElementType.CModOpt:
				tdr = ReadTypeDefOrRef();
				res = ReadCatch(out type, out value);
				if (res)
					type = type is null ? null : new CModOptSig(tdr, type);
				break;

			case ElementType.Var:
			case ElementType.Array:
			case ElementType.GenericInst:
			case ElementType.TypedByRef:
			case ElementType.I:
			case ElementType.U:
			case ElementType.FnPtr:
			case ElementType.SZArray:
			case ElementType.MVar:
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
				Debug2.FailInput($"Unsupported element type in LocalConstant sig blob: {et}");
				res = false;
				type = null;
				value = null;
				break;
			}

			recursionCounter.Decrement();
			return res;
		}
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

		// A primitive value followed by a TypeDefOrRefOrSpec is an enum constant. Don't
		// resolve the type to check if it's a value type since resolving can fail, and
		// that would create a ClassSig.
		// Returns the type of the value if the type is known to not be an enum (eg. System.String, an array), and null if
		// the type can't be read.
		TypeSig? ReadEnumTypeSig(TypeSig valueType) {
			if (!reader.TryReadCompressedUInt32(out uint codedToken))
				return null;
			ISignatureReaderHelper helper = module;
			var tdr = helper.ResolveTypeDefOrRef(codedToken, gpContext);
			if (tdr is null)
				return null;
			TypeSig? type = module.CorLibTypes.GetCorLibTypeSig(tdr);
			// A constant has no type if the TypeSpec's signature can't be read
			if (type is null && tdr is TypeSpec ts && (type = InvalidTypeSig.ToNull(ts.TypeSig)) is null)
				return null;
			type ??= new ValueTypeSig(tdr);
			return CanBeEnumOrNativeInt(type) ? type : valueType;
		}

		// A TypeDef or TypeRef that isn't an enum isn't checked, see ReadEnumTypeSig(). The writer can write it.
		static bool CanBeEnumOrNativeInt(TypeSig type) =>
			type switch {
				CorLibTypeSig => type.ElementType is ElementType.I or ElementType.U,
				ValueTypeSig valueType => !IsDecimalOrDateTime(valueType.TypeDefOrRef),
				GenericInstSig gis => gis.GenericType is ValueTypeSig,
				_ => false,
			};

		static bool IsDecimalOrDateTime(ITypeDefOrRef? tdr) =>
			GetName(tdr, out var ns, out var name) && ns == stringSystem && (name == stringDecimal || name == stringDateTime) &&
			tdr.DefinitionAssembly.IsCorLib();

		// Roslyn writes constants of types such as arrays, pointers and generic instances as (CLASS|VALUETYPE) TypeSpec.
		// Use the TypeSpec's type, eg. an SZArraySig, instead of a ClassSig/ValueTypeSig that has a TypeSpec.
		static TypeSig? GetTypeSpecSig(ITypeDefOrRef? tdr) => InvalidTypeSig.ToNull((tdr as TypeSpec)?.TypeSig);

		ITypeDefOrRef? ReadTypeDefOrRef() {
			if (!reader.TryReadCompressedUInt32(out uint codedToken))
				return null;
			ISignatureReaderHelper helper = module;
			var tdr = helper.ResolveTypeDefOrRef(codedToken, gpContext);
			var corType = module.CorLibTypes.GetCorLibTypeSig(tdr);
			if (corType is not null)
				return corType.TypeDefOrRef;
			return tdr;
		}

		string? ReadString() {
			if (reader.Position == reader.Length)
				return string.Empty;
			byte b = reader.ReadByte();
			if (b == 0xFF && reader.Position == reader.Length)
				return null;
			reader.Position--;
			Debug2.AssertInput((reader.BytesLeft & 1) == 0);
			return reader.ReadUtf16String((int)(reader.BytesLeft / 2));
		}
	}
}
