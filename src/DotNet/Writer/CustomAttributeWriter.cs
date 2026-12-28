// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Helps <see cref="CustomAttributeWriter"/> write custom attributes
	/// </summary>
	public interface ICustomAttributeWriterHelper : IWriterError, IFullNameFactoryHelper {
	}

	/// <summary>
	/// Writes <see cref="CustomAttribute"/>s
	/// </summary>
	public struct CustomAttributeWriter : IDisposable {
		readonly ICustomAttributeWriterHelper helper;
		RecursionCounter recursionCounter;
		readonly StringBuilder sb;
		readonly MemoryStream outStream;
		readonly DataWriter writer;
		readonly bool disposeStream;
		GenericArguments? genericArguments;

		/// <summary>
		/// Writes a custom attribute
		/// </summary>
		/// <param name="helper">Helper class</param>
		/// <param name="ca">The custom attribute</param>
		/// <returns>Custom attribute blob</returns>
		public static byte[] Write(ICustomAttributeWriterHelper helper, CustomAttribute? ca) {
			using var writer = new CustomAttributeWriter(helper);
			writer.Write(ca);
			return writer.GetResult();
		}

		internal static byte[] Write(ICustomAttributeWriterHelper helper, CustomAttribute? ca, DataWriterContext context) {
			using var writer = new CustomAttributeWriter(helper, context);
			writer.Write(ca);
			return writer.GetResult();
		}

		/// <summary>
		/// Writes custom attribute named arguments
		/// </summary>
		/// <param name="helper">Helper class</param>
		/// <param name="namedArgs">Named arguments</param>
		/// <returns>The named args blob</returns>
		internal static byte[] Write(ICustomAttributeWriterHelper helper, IList<CANamedArgument>? namedArgs) {
			using var writer = new CustomAttributeWriter(helper);
			writer.Write(namedArgs);
			return writer.GetResult();
		}

		internal static byte[] Write(ICustomAttributeWriterHelper helper, IList<CANamedArgument>? namedArgs, DataWriterContext context) {
			using var writer = new CustomAttributeWriter(helper, context);
			writer.Write(namedArgs);
			return writer.GetResult();
		}

		CustomAttributeWriter(ICustomAttributeWriterHelper helper) {
			this.helper = helper;
			recursionCounter = new RecursionCounter();
			sb = new StringBuilder();
			outStream = new MemoryStream();
			writer = new DataWriter(outStream);
			genericArguments = null;
			disposeStream = true;
		}

		CustomAttributeWriter(ICustomAttributeWriterHelper helper, DataWriterContext context) {
			this.helper = helper;
			recursionCounter = new RecursionCounter();
			// A new StringBuilder for every custom attribute was a lot of garbage (and most custom
			// attributes have no type name to write)
			sb = context.StringBuilder;
			outStream = context.OutStream;
			writer = context.Writer;
			genericArguments = null;
			disposeStream = false;
			outStream.SetLength(0);
			outStream.Position = 0;
		}

		readonly byte[] GetResult() => outStream.ToArray();

		void Write(CustomAttribute? ca) {
			if (ca is null) {
				helper.Error("The custom attribute is null");
				return;
			}

			// Check whether it's raw first. If it is, we don't care whether the ctor is
			// invalid. Just use the raw data.
			if (ca.IsRawBlob) {
				if ((ca.ConstructorArguments is not null && ca.ConstructorArguments.Count > 0) || (ca.NamedArguments is not null && ca.NamedArguments.Count > 0))
					helper.Error("Raw custom attribute contains arguments and/or named arguments");
				writer.WriteBytes(ca.RawData);
				return;
			}

			if (ca.Constructor.IsInvalid()) {
				// It couldn't be read (invalid metadata) or the user passed in null
				helper.Error("Custom attribute ctor is invalid");
				return;
			}

			var methodSig = GetMethodSig(ca.Constructor);
			if (methodSig is null || methodSig.IsInvalid) {
				helper.Error("Custom attribute ctor's method signature is invalid");
				return;
			}

			if (ca.ConstructorArguments.Count != methodSig.Params.Count)
				helper.Error("Custom attribute arguments count != method sig arguments count");
			if (methodSig.ParamsAfterSentinel is not null && methodSig.ParamsAfterSentinel.Count > 0)
				helper.Error("Custom attribute ctor has parameters after the sentinel");
			if (ca.NamedArguments.Count > ushort.MaxValue)
				helper.Error("Custom attribute has too many named arguments");

			if (ca.Constructor is MemberRef mrCtor && mrCtor.Class is TypeSpec owner && owner.TypeSig.RemovePinnedAndModifiers() is GenericInstSig gis) {
				genericArguments = new GenericArguments();
				genericArguments.PushTypeArgs(gis.GenericArguments);
			}

			writer.WriteUInt16((ushort)1);

			int numArgs = Math.Min(methodSig.Params.Count, ca.ConstructorArguments.Count);
			for (int i = 0; i < numArgs; i++)
				WriteValue(FixTypeSig(methodSig.Params[i]), ca.ConstructorArguments[i]);

			int numNamedArgs = Math.Min((int)ushort.MaxValue, ca.NamedArguments.Count);
			writer.WriteUInt16((ushort)numNamedArgs);
			for (int i = 0; i < numNamedArgs; i++)
				Write(ca.NamedArguments[i]);
		}

		void Write(IList<CANamedArgument>? namedArgs) {
			if (namedArgs is null || namedArgs.Count > 0x1FFFFFFF) {
				helper.Error("Too many custom attribute named arguments");
				namedArgs = Array2.Empty<CANamedArgument>();
			}
			writer.WriteCompressedUInt32((uint)namedArgs.Count);
			for (int i = 0; i < namedArgs.Count; i++)
				Write(namedArgs[i]);
		}

		readonly TypeSig? FixTypeSig(TypeSig? type) => SubstituteGenericParameter(type.RemovePinnedAndModifiers()).RemovePinnedAndModifiers();

		readonly TypeSig? SubstituteGenericParameter(TypeSig? type) {
			if (genericArguments is null)
				return type;
			return genericArguments.Resolve(type);
		}

		void WriteValue(TypeSig? argType, CAArgument value) {
			if (argType is null) {
				helper.Error("Custom attribute argument type is null");
				return;
			}
			if (argType.IsInvalid || value.Type.IsInvalid) {
				helper.Error("Custom attribute argument type is invalid");
				return;
			}
			if (!recursionCounter.Increment()) {
				helper.Error("Infinite recursion");
				return;
			}

			// Reflection reads a multi-dimensional array argument like a single-dimensional array of its element type
			if (argType is ArraySigBase arrayType)
				WriteArrayValue(arrayType, value);
			else
				WriteElem(argType, value);

			recursionCounter.Decrement();
		}

		void WriteArrayValue(ArraySigBase arrayType, CAArgument value) {
			var args = value.Value as IList<CAArgument>;
			if (args is null && value.Value is not null)
				helper.Error("CAArgument.Value is not null or an array");

			if (args is null)
				writer.WriteUInt32(uint.MaxValue);
			else {
				writer.WriteUInt32((uint)args.Count);
				var arrayElementType = FixTypeSig(arrayType.Next);
				for (int i = 0; i < args.Count; i++)
					WriteValue(arrayElementType, args[i]);
			}
		}

		readonly bool VerifyTypeAndValue(CAArgument value, ElementType etype) {
			if (!VerifyType(value.Type, etype)) {
				helper.Error("Custom attribute arg type != value.Type");
				return false;
			}
			if (!VerifyValue(value.Value, etype)) {
				helper.Error("Custom attribute value.Value's type != value.Type");
				return false;
			}
			return true;
		}

		static bool VerifyType(TypeSig? type, ElementType etype) {
			type = type.RemoveModifiers();
			// Assume it's an enum if it's a ValueType or a GenericInst (an enum nested in a generic type)
			return type is not null && (etype == type.ElementType || type.ElementType == ElementType.ValueType || type.ElementType == ElementType.GenericInst ||
				type.ElementType == ElementType.Class && GetEnumTypeDef(type) is not null);
		}

		static bool VerifyValue(object? o, ElementType etype) {
			if (o is null)
				return false;

			return Type.GetTypeCode(o.GetType()) switch {
				TypeCode.Boolean => etype == ElementType.Boolean,
				TypeCode.Char => etype == ElementType.Char,
				TypeCode.SByte => etype == ElementType.I1,
				TypeCode.Byte => etype == ElementType.U1,
				TypeCode.Int16 => etype == ElementType.I2,
				TypeCode.UInt16 => etype == ElementType.U2,
				TypeCode.Int32 => etype == ElementType.I4,
				TypeCode.UInt32 => etype == ElementType.U4,
				TypeCode.Int64 => etype == ElementType.I8,
				TypeCode.UInt64 => etype == ElementType.U8,
				TypeCode.Single => etype == ElementType.R4,
				TypeCode.Double => etype == ElementType.R8,
				_ => false,
			};
		}

		static ulong ToUInt64(object? o) {
			ToUInt64(o, out ulong result);
			return result;
		}

		static bool ToUInt64(object? o, out ulong result) {
			if (o is null) {
				result = 0;
				return false;
			}

			switch (Type.GetTypeCode(o.GetType())) {
			case TypeCode.Boolean:
				result = (bool)o ? 1UL : 0UL;
				return true;

			case TypeCode.Char:
				result = (ushort)(char)o;
				return true;

			case TypeCode.SByte:
				result = unchecked((ulong)(sbyte)o);
				return true;

			case TypeCode.Byte:
				result = (byte)o;
				return true;

			case TypeCode.Int16:
				result = unchecked((ulong)(short)o);
				return true;

			case TypeCode.UInt16:
				result = (ushort)o;
				return true;

			case TypeCode.Int32:
				result = unchecked((ulong)(int)o);
				return true;

			case TypeCode.UInt32:
				result = (uint)o;
				return true;

			case TypeCode.Int64:
				result = unchecked((ulong)(long)o);
				return true;

			case TypeCode.UInt64:
				result = (ulong)o;
				return true;

			case TypeCode.Single:
				result = unchecked((ulong)(float)o);
				return true;

			case TypeCode.Double:
				result = unchecked((ulong)(double)o);
				return true;
			}

			result = 0;
			return false;
		}

		static double ToDouble(object? o) {
			ToDouble(o, out double result);
			return result;
		}

		static bool ToDouble(object? o, out double result) {
			if (o is null) {
				result = double.NaN;
				return false;
			}

			switch (Type.GetTypeCode(o.GetType())) {
			case TypeCode.Boolean:
				result = (bool)o ? 1 : 0;
				return true;

			case TypeCode.Char:
				result = (ushort)(char)o;
				return true;

			case TypeCode.SByte:
				result = (sbyte)o;
				return true;

			case TypeCode.Byte:
				result = (byte)o;
				return true;

			case TypeCode.Int16:
				result = (short)o;
				return true;

			case TypeCode.UInt16:
				result = (ushort)o;
				return true;

			case TypeCode.Int32:
				result = (int)o;
				return true;

			case TypeCode.UInt32:
				result = (uint)o;
				return true;

			case TypeCode.Int64:
				result = (long)o;
				return true;

			case TypeCode.UInt64:
				result = (ulong)o;
				return true;

			case TypeCode.Single:
				result = (float)o;
				return true;

			case TypeCode.Double:
				result = (double)o;
				return true;
			}

			result = double.NaN;
			return false;
		}

		/// <summary>
		/// Write a value
		/// </summary>
		/// <param name="argType">The ctor arg type, field type, or property type</param>
		/// <param name="value">The value to write</param>
		void WriteElem(TypeSig? argType, CAArgument value) {
			if (argType is null) {
				helper.Error("Custom attribute: Arg type is null");
				argType = value.Type;
				if (argType.IsInvalid)
					return;
			}
			if (!recursionCounter.Increment()) {
				helper.Error("Infinite recursion");
				return;
			}

			TypeSig? underlyingType;
			ITypeDefOrRef? tdr;
			switch (argType.ElementType) {
			case ElementType.Boolean:
				if (!VerifyTypeAndValue(value, ElementType.Boolean))
					writer.WriteBoolean(ToUInt64(value.Value) != 0);
				else
					writer.WriteBoolean((bool)value.Value!);
				break;

			case ElementType.Char:
				if (!VerifyTypeAndValue(value, ElementType.Char))
					writer.WriteUInt16(unchecked((ushort)ToUInt64(value.Value)));
				else
					writer.WriteUInt16((ushort)(char)value.Value!);
				break;

			case ElementType.I1:
				if (!VerifyTypeAndValue(value, ElementType.I1))
					writer.WriteSByte(unchecked((sbyte)ToUInt64(value.Value)));
				else
					writer.WriteSByte((sbyte)value.Value!);
				break;

			case ElementType.U1:
				if (!VerifyTypeAndValue(value, ElementType.U1))
					writer.WriteByte(unchecked((byte)ToUInt64(value.Value)));
				else
					writer.WriteByte((byte)value.Value!);
				break;

			case ElementType.I2:
				if (!VerifyTypeAndValue(value, ElementType.I2))
					writer.WriteInt16(unchecked((short)ToUInt64(value.Value)));
				else
					writer.WriteInt16((short)value.Value!);
				break;

			case ElementType.U2:
				if (!VerifyTypeAndValue(value, ElementType.U2))
					writer.WriteUInt16(unchecked((ushort)ToUInt64(value.Value)));
				else
					writer.WriteUInt16((ushort)value.Value!);
				break;

			case ElementType.I4:
				if (!VerifyTypeAndValue(value, ElementType.I4))
					writer.WriteInt32(unchecked((int)ToUInt64(value.Value)));
				else
					writer.WriteInt32((int)value.Value!);
				break;

			case ElementType.U4:
				if (!VerifyTypeAndValue(value, ElementType.U4))
					writer.WriteUInt32(unchecked((uint)ToUInt64(value.Value)));
				else
					writer.WriteUInt32((uint)value.Value!);
				break;

			case ElementType.I8:
				if (!VerifyTypeAndValue(value, ElementType.I8))
					writer.WriteInt64(unchecked((long)ToUInt64(value.Value)));
				else
					writer.WriteInt64((long)value.Value!);
				break;

			case ElementType.U8:
				if (!VerifyTypeAndValue(value, ElementType.U8))
					writer.WriteUInt64(ToUInt64(value.Value));
				else
					writer.WriteUInt64((ulong)value.Value!);
				break;

			case ElementType.R4:
				if (!VerifyTypeAndValue(value, ElementType.R4))
					writer.WriteSingle((float)ToDouble(value.Value));
				else
					writer.WriteSingle((float)value.Value!);
				break;

			case ElementType.R8:
				if (!VerifyTypeAndValue(value, ElementType.R8))
					writer.WriteDouble(ToDouble(value.Value));
				else
					writer.WriteDouble((double)value.Value!);
				break;

			case ElementType.String:
				WriteStringValue(value);
				break;

			case ElementType.ValueType:
				tdr = ((TypeDefOrRefSig)argType).TypeDefOrRef;
				underlyingType = GetEnumUnderlyingType(argType);
				if (underlyingType is not null)
					WriteElem(underlyingType, value);
				else if (IsClass(argType) && !(tdr is TypeRef && IsUnboxedNumber(argType, value))) {
					// A class, see CustomAttributeReader.ReadValue()
					goto case ElementType.Class;
				}
				else if ((tdr is TypeRef || GetEnumTypeDef(argType)?.GetEnumFieldType() is not null) && TryWriteEnumUnderlyingTypeValue(value.Value)) {
					// No error. Assume it's an enum that couldn't be resolved, or its underlying type is one.
				}
				else
					helper.Error("Custom attribute value is not an enum");
				break;

			case ElementType.Class:
				tdr = ((TypeDefOrRefSig)argType).TypeDefOrRef;
				if (CheckCorLibType(argType, "Type")) {
					if (CheckCorLibType(value.Type, "Type")) {
						if (value.Value is TypeSig ts)
							WriteType(ts);
						else if (value.Value is null)
							WriteUTF8String(null);
						else {
							helper.Error("Custom attribute value is not a type");
							WriteUTF8String(UTF8String.Empty);
						}
					}
					else {
						helper.Error("Custom attribute value type is not System.Type");
						WriteUTF8String(UTF8String.Empty);
					}
					break;
				}
				// CLASS System.String instead of STRING. The CLR reads it like a string argument.
				if (CheckCorLibType(argType, "String")) {
					WriteStringValue(value);
					break;
				}
				// The CLR reads an argument whose type is any other class or interface like a System.Object argument.
				// System.Object (CLASS System.Object instead of OBJECT) doesn't have to be resolved.
				if (CheckCorLibType(argType, "Object") || GetTypeDef(argType) is TypeDef { IsValueType: false }) {
					if (IsBoxedType(value.Type)) {
						WriteBoxedValue(value);
						break;
					}
					// If it has the parameter's type, it's the value of an enum that was changed to another type after the
					// value was read. It wasn't boxed.
					if (!new SigComparer().Equals(value.Type, argType))
						goto default;
				}
				if ((tdr is TypeRef || tdr is TypeDef primitiveType && CustomAttributeReader.GetPrimitiveType(primitiveType) is not null) &&
					TryWriteEnumUnderlyingTypeValue(value.Value)) {
					// No error. Assume it's an enum that couldn't be resolved.
					break;
				}
				// The CLR doesn't check that it's a class if the metadata version is 1.x
				if (GetEnumTypeDef(argType) is not null)
					goto case ElementType.ValueType;
				goto default;

			case ElementType.SZArray:
			case ElementType.Array:
				// Not WriteValue(): it would count the array twice, and the writer would fail on nested arrays the reader
				// can read
				WriteArrayValue((ArraySigBase)argType, value);
				break;

			case ElementType.Object:
				WriteBoxedValue(value);
				break;

			// The CLR loads a class for these types of its own signatures and reads the argument like a System.Object
			// argument
			case ElementType.VarZapSig:
			case ElementType.NativeValueTypeZapSig:
			case ElementType.CanonZapSig:
				if (IsBoxedType(value.Type)) {
					WriteBoxedValue(value);
					break;
				}
				goto default;

			// Reflection reads an argument whose type is a pointer, a function pointer or a by-ref type like a
			// System.Object argument. The type of the value can't be one of these types.
			case ElementType.Ptr:
			case ElementType.ByRef:
			case ElementType.FnPtr:
				if (value.Type.RemoveModifiers() is not (PtrSig or ByRefSig or FnPtrSig) && IsBoxedType(value.Type)) {
					WriteBoxedValue(value);
					break;
				}
				goto default;

			case ElementType.GenericInst:
				if (argType is GenericInstSig) {
					var genericTypeDef = GetTypeDef(argType);
					if (genericTypeDef is null) {
						// No error. Assume it's an enum (nested in a generic type) that couldn't be resolved.
						if (TryWriteEnumUnderlyingTypeValue(value.Value))
							break;
					}
					else if (genericTypeDef.IsEnum) {
						// An enum nested in a generic type
						var genericUnderlyingType = genericTypeDef.GetEnumUnderlyingType();
						if (genericUnderlyingType is null && genericTypeDef.GetEnumFieldType() is not null && TryWriteEnumUnderlyingTypeValue(value.Value))
							break;
						WriteElem(genericUnderlyingType, value);
						break;
					}
					// The CLR also reads an argument whose type is a generic instance of a class or interface like a
					// System.Object argument
					else if (!genericTypeDef.IsValueType && IsBoxedType(value.Type)) {
						WriteBoxedValue(value);
						break;
					}
				}
				goto default;

			case ElementType.End:
			case ElementType.Void:
			case ElementType.Var:
			case ElementType.TypedByRef:
			case ElementType.ValueArray:
			case ElementType.I:
			case ElementType.U:
			case ElementType.R:
			case ElementType.MVar:
			case ElementType.CModReqd:
			case ElementType.CModOpt:
			case ElementType.Internal:
			case ElementType.CModInternal:
			case ElementType.Module:
			case ElementType.Sentinel:
			case ElementType.Pinned:
			default:
				helper.Error("Invalid or unsupported element type in custom attribute");
				break;
			}

			recursionCounter.Decrement();
		}

		void WriteStringValue(CAArgument value) {
			// The type of the value can also be CLASS System.String
			if (!VerifyType(value.Type, ElementType.String) && !CheckCorLibType(value.Type.RemoveModifiers(), "String")) {
				helper.Error("Custom attribute arg type != value.Type");
				WriteUTF8String(UTF8String.Empty);
			}
			else if (value.Value is null)
				WriteUTF8String(null);
			else if (value.Value is UTF8String utf8String)
				WriteUTF8String(utf8String);
			else if (value.Value is string s)
				WriteString(s);
			else {
				helper.Error("Custom attribute value.Value's type != value.Type");
				WriteUTF8String(UTF8String.Empty);
			}
		}

		// Writes a value like a System.Object argument: its type, and then the value
		void WriteBoxedValue(CAArgument value) {
			var type = value.Type.RemoveModifiers();
			if (type.GetElementType() != ElementType.Object && !CheckCorLibType(type, "Object")) {
				WriteFieldOrPropType(value.Type);
				WriteElem(value.Type, value);
			}
			else if (value.Value is CAArgument boxed) {
				// A boxed value whose type is System.Object is followed by another boxed value
				WriteFieldOrPropType(type);
				WriteElem(type, boxed);
			}
			else {
				// Writing it as a System.Object value again would never end
				helper.Error($"Custom attribute: an argument of type System.Object has a value of type {(value.Value is null ? "null" : value.Value.GetType().FullName)}: use the type of the boxed value, eg. CAArgument(Int32, 1), or CAArgument(String, null) for null");
				writer.WriteByte((byte)SerializationType.String);
				WriteUTF8String(null);
			}
		}

		// The type of a value that's written like a System.Object argument (the type of the boxed value): it can't be
		// a class (except System.Type, System.String and System.Object) or a generic instance of one, those are the
		// types of the arguments that are boxed. An enum that can't be resolved can be a ClassSig: the type name parser
		// doesn't know that it's an enum.
		static bool IsBoxedType(TypeSig? type) {
			if (type is null)
				return false;
			if (type.ElementType is not (ElementType.Class or ElementType.GenericInst))
				return true;
			if (CheckCorLibType(type, "Type") || CheckCorLibType(type, "String") || CheckCorLibType(type, "Object"))
				return true;
			return GetTypeDef(type) is TypeDef td ? td.IsEnum : IsTypeRef(type);
		}

		static bool IsClass(TypeSig type) =>
			CheckCorLibType(type, "Type") || CheckCorLibType(type, "String") || CheckCorLibType(type, "Object") ||
			GetTypeDef(type) is TypeDef td && CustomAttributeReader.IsClass(td);

		// true if it's a number that can't be written like an argument whose type is the class: the class is System.String
		// or System.Type, or the type of the value isn't the type of the number. It's then written like the value of an
		// enum that couldn't be resolved.
		static bool IsUnboxedNumber(TypeSig classType, CAArgument value) {
			if (value.Value is null || Type.GetTypeCode(value.Value.GetType()) is < TypeCode.Boolean or > TypeCode.Double)
				return false;
			if (CheckCorLibType(classType, "Type") || CheckCorLibType(classType, "String"))
				return true;
			var type = value.Type;
			if (type is CorLibTypeSig)
				return !VerifyValue(value.Value, type.ElementType);
			if (type is not (ClassOrValueTypeSig or GenericInstSig) || type is ClassSig { TypeDef: not null } || IsClass(type))
				return true;
			// If it couldn't be resolved, assume it's an enum
			return GetTypeDef(type) is not null && !(GetEnumUnderlyingType(type) is TypeSig underlyingType && VerifyValue(value.Value, underlyingType.ElementType));
		}

		static bool IsTypeRef(TypeSig type) =>
			((type as GenericInstSig)?.GenericType ?? type as TypeDefOrRefSig)?.TypeRef is not null;

		readonly bool TryWriteEnumUnderlyingTypeValue(object? o) {
			if (o is null)
				return false;
			switch (Type.GetTypeCode(o.GetType())) {
			case TypeCode.Boolean: writer.WriteBoolean((bool)o); break;
			case TypeCode.Char: writer.WriteUInt16((ushort)(char)o); break;
			case TypeCode.SByte: writer.WriteSByte((sbyte)o); break;
			case TypeCode.Byte: writer.WriteByte((byte)o); break;
			case TypeCode.Int16: writer.WriteInt16((short)o); break;
			case TypeCode.UInt16: writer.WriteUInt16((ushort)o); break;
			case TypeCode.Int32: writer.WriteInt32((int)o); break;
			case TypeCode.UInt32: writer.WriteUInt32((uint)o); break;
			case TypeCode.Int64: writer.WriteInt64((long)o); break;
			case TypeCode.UInt64: writer.WriteUInt64((ulong)o); break;
			case TypeCode.Single: writer.WriteSingle((float)o); break;
			case TypeCode.Double: writer.WriteDouble((double)o); break;
			default: return false;
			}
			return true;
		}

		/// <summary>
		/// Gets the enum's underlying type
		/// </summary>
		/// <param name="type">An enum type</param>
		/// <returns>The underlying type or <c>null</c> if we couldn't resolve the type ref</returns>
		static TypeSig? GetEnumUnderlyingType(TypeSig? type) {
			var td = GetEnumTypeDef(type);
			if (td is null)
				return null;
			return td.GetEnumUnderlyingType();
		}

		static TypeDef? GetEnumTypeDef(TypeSig? type) {
			if (type is null)
				return null;
			var td = GetTypeDef(type);
			if (td is null)
				return null;
			if (!td.IsEnum)
				return null;
			return td;
		}

		/// <summary>
		/// Converts <paramref name="type"/> to a <see cref="TypeDef"/>, possibly resolving
		/// a <see cref="TypeRef"/>. If it's a generic instance type, its generic type is used.
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>A <see cref="TypeDef"/> or <c>null</c> if we couldn't resolve the
		/// <see cref="TypeRef"/> or if <paramref name="type"/> is some other type spec</returns>
		static TypeDef? GetTypeDef(TypeSig? type) {
			if (type is GenericInstSig gis)
				type = gis.GenericType;
			if (type is TypeDefOrRefSig tdr) {
				var td = tdr.TypeDef;
				if (td is not null)
					return td;

				var tr = tdr.TypeRef;
				if (tr is not null)
					return tr.Resolve();
			}

			return null;
		}

		void Write(CANamedArgument? namedArg) {
			if (namedArg is null) {
				helper.Error("Custom attribute named arg is null");
				return;
			}
			// Don't increment recursionCounter here. It's not called recursively, and the reader doesn't count it.

			if (namedArg.IsProperty)
				writer.WriteByte((byte)SerializationType.Property);
			else
				writer.WriteByte((byte)SerializationType.Field);

			WriteFieldOrPropType(namedArg.Type);
			WriteUTF8String(namedArg.Name);
			WriteValue(namedArg.Type, namedArg.Argument);
		}

		void WriteFieldOrPropType(TypeSig? type) {
			type = type.RemoveModifiers();
			if (type is null) {
				helper.Error("Custom attribute: Field/property type is null");
				return;
			}
			if (type.IsInvalid) {
				helper.Error("Custom attribute: Field/property type is invalid");
				return;
			}
			if (!recursionCounter.Increment()) {
				helper.Error("Infinite recursion");
				return;
			}

			ITypeDefOrRef? tdr;
			switch (type.ElementType) {
			case ElementType.Boolean: writer.WriteByte((byte)SerializationType.Boolean); break;
			case ElementType.Char: writer.WriteByte((byte)SerializationType.Char); break;
			case ElementType.I1: writer.WriteByte((byte)SerializationType.I1); break;
			case ElementType.U1: writer.WriteByte((byte)SerializationType.U1); break;
			case ElementType.I2: writer.WriteByte((byte)SerializationType.I2); break;
			case ElementType.U2: writer.WriteByte((byte)SerializationType.U2); break;
			case ElementType.I4: writer.WriteByte((byte)SerializationType.I4); break;
			case ElementType.U4: writer.WriteByte((byte)SerializationType.U4); break;
			case ElementType.I8: writer.WriteByte((byte)SerializationType.I8); break;
			case ElementType.U8: writer.WriteByte((byte)SerializationType.U8); break;
			case ElementType.R4: writer.WriteByte((byte)SerializationType.R4); break;
			case ElementType.R8: writer.WriteByte((byte)SerializationType.R8); break;
			case ElementType.String: writer.WriteByte((byte)SerializationType.String); break;
			case ElementType.Object: writer.WriteByte((byte)SerializationType.TaggedObject); break;

			case ElementType.SZArray:
				writer.WriteByte((byte)SerializationType.SZArray);
				WriteFieldOrPropType(type.Next);
				break;

			case ElementType.Class:
				tdr = ((TypeDefOrRefSig)type).TypeDefOrRef;
				if (CheckCorLibType(type, "Type"))
					writer.WriteByte((byte)SerializationType.Type);
				// CLASS System.String and CLASS System.Object aren't enums, see WriteElem()
				else if (CheckCorLibType(type, "String"))
					writer.WriteByte((byte)SerializationType.String);
				else if (CheckCorLibType(type, "Object"))
					writer.WriteByte((byte)SerializationType.TaggedObject);
				else if (tdr is TypeRef) {
					// Could be an enum TypeRef that couldn't be resolved, so the code
					// assumed it's a class and created a ClassSig.
					writer.WriteByte((byte)SerializationType.Enum);
					WriteType(tdr);
				}
				else
					goto default;
				break;

			case ElementType.ValueType:
				tdr = ((TypeDefOrRefSig)type).TypeDefOrRef;
				var enumType = GetEnumTypeDef(type);
				// If TypeRef => assume it's an enum that couldn't be resolved
				if (enumType is not null || tdr is TypeRef) {
					writer.WriteByte((byte)SerializationType.Enum);
					WriteType(tdr);
				}
				else {
					helper.Error("Custom attribute type doesn't seem to be an enum.");
					writer.WriteByte((byte)SerializationType.Enum);
					WriteType(tdr);
				}
				break;

			case ElementType.GenericInst:
				// An enum nested in a generic type. If it couldn't be resolved, assume it's an enum.
				if (GetTypeDef(type) is TypeDef genericTypeDef && !genericTypeDef.IsEnum)
					helper.Error("Custom attribute type doesn't seem to be an enum.");
				writer.WriteByte((byte)SerializationType.Enum);
				WriteType(type);
				break;

			default:
				helper.Error("Custom attribute: Invalid type");
				writer.WriteByte((byte)0xFF);
				break;
			}

			recursionCounter.Decrement();
		}

		readonly void WriteType(IType? type) {
			if (type is null) {
				helper.Error("Custom attribute: Type is null");
				WriteUTF8String(UTF8String.Empty);
			}
			else {
				sb.Length = 0;
				var name = FullNameFactory.AssemblyQualifiedName(type, helper, sb, out bool hasError);
				if (hasError)
					helper.Error("Custom attribute: Type has a null value or is too deeply nested");
				WriteString(name);
			}
		}

		static bool CheckCorLibType(TypeSig? ts, string name) {
			if (ts is not TypeDefOrRefSig tdrs)
				return false;
			return CheckCorLibType(tdrs.TypeDefOrRef, name);
		}

		static bool CheckCorLibType(ITypeDefOrRef? tdr, string name) {
			if (tdr is null)
				return false;
			if (tdr is TypeSpec)
				return false;
			return tdr.TypeName == name && tdr.Namespace == "System" && CustomAttributeReader.IsCorLibClass(tdr);
		}

		static MethodSig? GetMethodSig(ICustomAttributeType? ctor) => ctor?.MethodSig;

		// Like Roslyn, an unpaired surrogate is written like any other char, it's not replaced with U+FFFD
		readonly void WriteString(string s) => WriteUTF8String(WriterUtils.ToUTF8StringKeepUnpairedSurrogates(s));

		readonly void WriteUTF8String(UTF8String? s) {
			if (s is null || s.Data is null)
				writer.WriteByte((byte)0xFF);
			else if ((uint)s.Data.Length > 0x1FFFFFFF) {
				// The length is a compressed UInt32
				helper.Error($"String is too long: {s.Data.Length} bytes, max is 0x1FFFFFFF");
				writer.WriteByte((byte)0xFF);
			}
			else {
				writer.WriteCompressedUInt32((uint)s.Data.Length);
				writer.WriteBytes(s.Data);
			}
		}

		/// <inheritdoc/>
		public readonly void Dispose() {
			if (!disposeStream)
				return;
			outStream?.Dispose();
		}
	}
}
