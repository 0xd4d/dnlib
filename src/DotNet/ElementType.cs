// dnlib: See LICENSE.txt for more info

namespace dnlib.DotNet {
	/// <summary>
	/// See CorHdr.h/CorElementType
	/// </summary>
	public enum ElementType : byte {
		/// <summary/>
		End         = 0x00,
		/// <summary>System.Void</summary>
		Void        = 0x01,
		/// <summary>System.Boolean</summary>
		Boolean     = 0x02,
		/// <summary>System.Char</summary>
		Char        = 0x03,
		/// <summary>System.SByte</summary>
		I1          = 0x04,
		/// <summary>System.Byte</summary>
		U1          = 0x05,
		/// <summary>System.Int16</summary>
		I2          = 0x06,
		/// <summary>System.UInt16</summary>
		U2          = 0x07,
		/// <summary>System.Int32</summary>
		I4          = 0x08,
		/// <summary>System.UInt32</summary>
		U4          = 0x09,
		/// <summary>System.Int64</summary>
		I8          = 0x0A,
		/// <summary>System.UInt64</summary>
		U8          = 0x0B,
		/// <summary>System.Single</summary>
		R4          = 0x0C,
		/// <summary>System.Double</summary>
		R8          = 0x0D,
		/// <summary>System.String</summary>
		String      = 0x0E,
		/// <summary>Pointer type (*)</summary>
		Ptr         = 0x0F,
		/// <summary>ByRef type (&amp;)</summary>
		ByRef       = 0x10,
		/// <summary>Value type</summary>
		ValueType   = 0x11,
		/// <summary>Reference type</summary>
		Class       = 0x12,
		/// <summary>Type generic parameter</summary>
		Var         = 0x13,
		/// <summary>Multidimensional array ([*], [,], [,,], ...)</summary>
		Array       = 0x14,
		/// <summary>Generic instance type</summary>
		GenericInst = 0x15,
		/// <summary>Typed byref</summary>
		TypedByRef  = 0x16,
		/// <summary>Value array (don't use)</summary>
		ValueArray  = 0x17,
		/// <summary>System.IntPtr</summary>
		I           = 0x18,
		/// <summary>System.UIntPtr</summary>
		U           = 0x19,
		/// <summary>native real (don't use)</summary>
		R           = 0x1A,
		/// <summary>Function pointer</summary>
		FnPtr       = 0x1B,
		/// <summary>System.Object</summary>
		Object      = 0x1C,
		/// <summary>Single-dimension, zero lower bound array ([])</summary>
		SZArray     = 0x1D,
		/// <summary>Method generic parameter</summary>
		MVar        = 0x1E,
		/// <summary>Required C modifier</summary>
		CModReqd    = 0x1F,
		/// <summary>Optional C modifier</summary>
		CModOpt     = 0x20,
		/// <summary>Used internally by the CLR (don't use)</summary>
		Internal    = 0x21,
		/// <summary>Custom modifier with a type handle, used internally by the CLR (don't use)</summary>
		CModInternal = 0x22,
		/// <summary>A generic parameter that is referenced by the rid of its <c>GenericParam</c> row, used
		/// internally by the CLR (don't use). The CLR also reads it in a method signature of a file.</summary>
		VarZapSig   = 0x3B,
		/// <summary>The native (unmanaged) view of the next type, used internally by the CLR (don't use).
		/// The CLR also reads it in a method signature of a file.</summary>
		NativeValueTypeZapSig = 0x3D,
		/// <summary><c>System.__Canon</c>, used internally by the CLR (don't use). The CLR also reads it
		/// in a method signature of a file.</summary>
		CanonZapSig = 0x3E,
		/// <summary>Module (don't use)</summary>
		Module      = 0x3F,
		/// <summary>Sentinel (method sigs only)</summary>
		Sentinel    = 0x41,
		/// <summary>Pinned type (locals only)</summary>
		Pinned      = 0x45,
	}

	public static partial class Extensions {
		/// <summary>
		/// Returns <c>true</c> if it's an integer or a floating point type
		/// </summary>
		/// <param name="etype">Element type</param>
		/// <returns></returns>
		public static bool IsPrimitive(this ElementType etype) {
			return etype switch {
				ElementType.Boolean or ElementType.Char or ElementType.I1 or ElementType.U1 or ElementType.I2 or ElementType.U2 or ElementType.I4 or
					ElementType.U4 or ElementType.I8 or ElementType.U8 or ElementType.R4 or ElementType.R8 or ElementType.I or ElementType.U or
					ElementType.R => true,
				_ => false,
			};
		}

		/// <summary>
		/// Returns the size of the element type in bytes or <c>-1</c> if it's unknown
		/// </summary>
		/// <param name="etype">Element type</param>
		/// <param name="ptrSize">Size of a pointer</param>
		/// <returns></returns>
		public static int GetPrimitiveSize(this ElementType etype, int ptrSize = -1) {
			return etype switch {
				ElementType.Boolean or ElementType.I1 or ElementType.U1 => 1,
				ElementType.Char or ElementType.I2 or ElementType.U2 => 2,
				ElementType.I4 or ElementType.U4 or ElementType.R4 => 4,
				ElementType.I8 or ElementType.U8 or ElementType.R8 => 8,
				ElementType.Ptr or ElementType.FnPtr or ElementType.I or ElementType.U => ptrSize,
				_ => -1,
			};
		}

		/// <summary>
		/// Checks whether it's a value type
		/// </summary>
		/// <param name="etype">this</param>
		/// <returns><c>true</c> if it's a value type, <c>false</c> if it's not a value type or
		/// if we couldn't determine whether it's a value type. Eg., it could be a generic
		/// instance type.</returns>
		public static bool IsValueType(this ElementType etype) {
			return etype switch {
				ElementType.Void or ElementType.Boolean or ElementType.Char or ElementType.I1 or ElementType.U1 or ElementType.I2 or ElementType.U2 or
					ElementType.I4 or ElementType.U4 or ElementType.I8 or ElementType.U8 or ElementType.R4 or ElementType.R8 or
					ElementType.ValueType or ElementType.TypedByRef or ElementType.ValueArray or ElementType.I or ElementType.U or ElementType.R
					=> true,
				ElementType.GenericInst => false,// We don't have enough info to determine whether this is a value type
				_ => false,
			};
		}
	}
}
