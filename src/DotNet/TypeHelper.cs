// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace dnlib.DotNet {
	/// <summary>
	/// Various helper methods for <see cref="IType"/> classes to prevent infinite recursion
	/// </summary>
	struct TypeHelper {
		RecursionCounter recursionCounter;
		// true if a TypeSpecMD's ContainsGenericParameterWhenRead is used instead of checking its signature
		bool useValueWhenRead;
		// Number of TypeSpecs whose signatures are being checked
		int typeSpecDepth;
		// Number of times the recursion limit was hit
		int limitHits;
		// TypeSpecs that are referenced by another TypeSpec's signature and that contain no generic
		// parameters. Signatures can share TypeSpecs (eg. every TypeSpec has two modopts that both
		// reference the next TypeSpec), so without it, the same TypeSpecs would be checked again and
		// again (exponential time).
		// The value is 0 if the whole TypeSpec was checked. If the recursion limit was hit, it's the
		// recursion depth the TypeSpec was checked at: a check at the same or a greater depth sees less
		// of it and can't find a generic parameter either, but a check at a smaller depth sees more of
		// it and must check it again.
		Dictionary<TypeSpec, int>? checkedTypeSpecs;

		bool Increment() {
			if (recursionCounter.Increment())
				return true;
			limitHits++;
			return false;
		}

		/// <summary>
		/// Checks whether <paramref name="type"/>, the signature of a <see cref="TypeSpecMD"/> that has just
		/// been read, contains a <see cref="GenericVar"/> or a <see cref="GenericMVar"/>. It doesn't check
		/// the signatures of the <see cref="TypeSpecMD"/>s it references, they were checked when they were read.
		/// </summary>
		/// <param name="type">Type</param>
		internal static bool ContainsGenericParameterWhenRead(TypeSig? type) =>
			new TypeHelper { useValueWhenRead = true }.ContainsGenericParameterInternal(type);

		internal static bool ContainsGenericParameter([NotNullWhen(true)] StandAloneSig? ss) => ss is not null && TypeHelper.ContainsGenericParameter(ss.Signature);
		internal static bool ContainsGenericParameter([NotNullWhen(true)] InterfaceImpl? ii) => ii is not null && TypeHelper.ContainsGenericParameter(ii.Interface);
		internal static bool ContainsGenericParameter([NotNullWhen(true)] GenericParamConstraint? gpc) => gpc is not null && ContainsGenericParameter(gpc.Constraint);

		internal static bool ContainsGenericParameter([NotNullWhen(true)] MethodSpec? ms) => ms is not null && ContainsGenericParameter(ms.GenericInstMethodSig);

		internal static bool ContainsGenericParameter([NotNullWhen(true)] MemberRef? mr) {
			if (mr is null)
				return false;

			if (ContainsGenericParameter(mr.Signature))
				return true;

			var cl = mr.Class;

			if (cl is ITypeDefOrRef tdr)
				return tdr.ContainsGenericParameter;

			if (cl is MethodDef md)
				return TypeHelper.ContainsGenericParameter(md.MethodSig);

			return false;
		}

		/// <summary>
		/// Checks whether <paramref name="callConv"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.
		/// </summary>
		/// <param name="callConv">Calling convention signature</param>
		/// <returns><c>true</c> if <paramref name="callConv"/> contains a <see cref="GenericVar"/>
		/// or a <see cref="GenericMVar"/>.</returns>
		public static bool ContainsGenericParameter([NotNullWhen(true)] CallingConventionSig? callConv) {
			if (callConv is FieldSig fs)
				return ContainsGenericParameter(fs);

			if (callConv is MethodBaseSig mbs)
				return ContainsGenericParameter(mbs);

			if (callConv is LocalSig ls)
				return ContainsGenericParameter(ls);

			if (callConv is GenericInstMethodSig gim)
				return ContainsGenericParameter(gim);

			return false;
		}

		/// <summary>
		/// Checks whether <paramref name="fieldSig"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.
		/// </summary>
		/// <param name="fieldSig">Field signature</param>
		/// <returns><c>true</c> if <paramref name="fieldSig"/> contains a <see cref="GenericVar"/>
		/// or a <see cref="GenericMVar"/>.</returns>
		public static bool ContainsGenericParameter([NotNullWhen(true)] FieldSig? fieldSig) => new TypeHelper().ContainsGenericParameterInternal(fieldSig);

		/// <summary>
		/// Checks whether <paramref name="methodSig"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.
		/// </summary>
		/// <param name="methodSig">Method or property signature</param>
		/// <returns><c>true</c> if <paramref name="methodSig"/> contains a <see cref="GenericVar"/>
		/// or a <see cref="GenericMVar"/>.</returns>
		public static bool ContainsGenericParameter([NotNullWhen(true)] MethodBaseSig? methodSig) => new TypeHelper().ContainsGenericParameterInternal(methodSig);

		/// <summary>
		/// Checks whether <paramref name="localSig"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.
		/// </summary>
		/// <param name="localSig">Local signature</param>
		/// <returns><c>true</c> if <paramref name="localSig"/> contains a <see cref="GenericVar"/>
		/// or a <see cref="GenericMVar"/>.</returns>
		public static bool ContainsGenericParameter([NotNullWhen(true)] LocalSig? localSig) => new TypeHelper().ContainsGenericParameterInternal(localSig);

		/// <summary>
		/// Checks whether <paramref name="gim"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.
		/// </summary>
		/// <param name="gim">Generic method signature</param>
		/// <returns><c>true</c> if <paramref name="gim"/> contains a <see cref="GenericVar"/>
		/// or a <see cref="GenericMVar"/>.</returns>
		public static bool ContainsGenericParameter([NotNullWhen(true)] GenericInstMethodSig? gim) => new TypeHelper().ContainsGenericParameterInternal(gim);

		/// <summary>
		/// Checks whether <paramref name="type"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.
		/// </summary>
		/// <param name="type">Type</param>
		/// <returns><c>true</c> if <paramref name="type"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.</returns>
		public static bool ContainsGenericParameter([NotNullWhen(true)] IType? type) {
			if (type is TypeDef td)
				return ContainsGenericParameter(td);

			if (type is TypeRef tr)
				return ContainsGenericParameter(tr);

			if (type is TypeSpec ts)
				return ContainsGenericParameter(ts);

			if (type is TypeSig sig)
				return ContainsGenericParameter(sig);

			if (type is ExportedType et)
				return ContainsGenericParameter(et);

			return false;
		}

		/// <summary>
		/// Checks whether <paramref name="type"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.
		/// </summary>
		/// <param name="type">Type</param>
		/// <returns><c>true</c> if <paramref name="type"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.</returns>
		public static bool ContainsGenericParameter([NotNullWhen(true)] TypeDef? type) => new TypeHelper().ContainsGenericParameterInternal(type);

		/// <summary>
		/// Checks whether <paramref name="type"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.
		/// </summary>
		/// <param name="type">Type</param>
		/// <returns><c>true</c> if <paramref name="type"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.</returns>
		public static bool ContainsGenericParameter([NotNullWhen(true)] TypeRef? type) => new TypeHelper().ContainsGenericParameterInternal(type);

		/// <summary>
		/// Checks whether <paramref name="type"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.
		/// </summary>
		/// <param name="type">Type</param>
		/// <returns><c>true</c> if <paramref name="type"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.</returns>
		public static bool ContainsGenericParameter([NotNullWhen(true)] TypeSpec? type) => new TypeHelper().ContainsGenericParameterInternal(type);

		/// <summary>
		/// Checks whether <paramref name="type"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.
		/// </summary>
		/// <param name="type">Type</param>
		/// <returns><c>true</c> if <paramref name="type"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.</returns>
		public static bool ContainsGenericParameter([NotNullWhen(true)] TypeSig? type) => new TypeHelper().ContainsGenericParameterInternal(type);

		/// <summary>
		/// Checks whether <paramref name="type"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.
		/// </summary>
		/// <param name="type">Type</param>
		/// <returns><c>true</c> if <paramref name="type"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.</returns>
		public static bool ContainsGenericParameter([NotNullWhen(true)] ExportedType? type) => new TypeHelper().ContainsGenericParameterInternal(type);

		readonly bool ContainsGenericParameterInternal([NotNullWhen(true)] TypeDef? type) => false;

		readonly bool ContainsGenericParameterInternal([NotNullWhen(true)] TypeRef? type) => false;

		bool ContainsGenericParameterInternal([NotNullWhen(true)] TypeSpec? type) {
			if (type is null)
				return false;
			if (useValueWhenRead && type is TypeSpecMD typeSpecMD)
				return typeSpecMD.ContainsGenericParameterWhenRead;
			int depth = recursionCounter.Counter;
			if (checkedTypeSpecs is not null && checkedTypeSpecs.TryGetValue(type, out int checkedDepth) && depth >= checkedDepth) {
				// A limited result makes the results of all TypeSpecs that are being checked limited too
				if (checkedDepth != 0)
					limitHits++;
				return false;
			}
			if (!Increment())
				return false;

			int oldLimitHits = limitHits;
			typeSpecDepth++;
			bool res = ContainsGenericParameterInternal(type.TypeSig);
			typeSpecDepth--;
			// If it's true, we're done: all callers return true too. Most TypeSpecs aren't referenced by
			// other TypeSpecs: no allocation.
			if (!res && typeSpecDepth != 0)
				(checkedTypeSpecs ??= [])[type] = limitHits == oldLimitHits ? 0 : depth;

			recursionCounter.Decrement();
			return res;
		}

		bool ContainsGenericParameterInternal([NotNullWhen(true)] ITypeDefOrRef? tdr) {
			if (tdr is null)
				return false;
			// TypeDef and TypeRef contain no generic parameters
			return ContainsGenericParameterInternal(tdr as TypeSpec);
		}

		bool ContainsGenericParameterInternal([NotNullWhen(true)] TypeSig? type) {
			if (type is null)
				return false;
			if (!Increment())
				return false;

			bool res;
			switch (type.ElementType) {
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
			case ElementType.ValueType:
			case ElementType.Class:
			case ElementType.TypedByRef:
			case ElementType.I:
			case ElementType.U:
			case ElementType.Object:
				res = ContainsGenericParameterInternal(((TypeDefOrRefSig)type).TypeDefOrRef);
				break;

			case ElementType.Var:
			case ElementType.MVar:
			case ElementType.VarZapSig:
				res = true;
				break;

			case ElementType.FnPtr:
				res = ContainsGenericParameterInternal(((FnPtrSig)type).MethodSig);
				break;

			case ElementType.GenericInst:
				var gi = (GenericInstSig)type;
				res = ContainsGenericParameterInternal(gi.GenericType) ||
					ContainsGenericParameter(gi.GenericArguments);
				break;

			case ElementType.Ptr:
			case ElementType.ByRef:
			case ElementType.Array:
			case ElementType.SZArray:
			case ElementType.Pinned:
			case ElementType.ValueArray:
			case ElementType.NativeValueTypeZapSig:
			case ElementType.Module:
				res = ContainsGenericParameterInternal(((NonLeafSig)type).Next);
				break;

			case ElementType.CModReqd:
			case ElementType.CModOpt:
				res = ContainsGenericParameterInternal(((ModifierSig)type).Modifier) ||
					ContainsGenericParameterInternal(((NonLeafSig)type).Next);
				break;

			case ElementType.End:
			case ElementType.R:
			case ElementType.Internal:
			case ElementType.CModInternal:
			case ElementType.CanonZapSig:
			case ElementType.Sentinel:
			default:
				res = false;
				break;
			}

			recursionCounter.Decrement();
			return res;
		}

		readonly bool ContainsGenericParameterInternal([NotNullWhen(true)] ExportedType? type) => false;

		bool ContainsGenericParameterInternal([NotNullWhen(true)] CallingConventionSig? callConv) {
			if (callConv is FieldSig fs)
				return ContainsGenericParameterInternal(fs);

			if (callConv is MethodBaseSig mbs)
				return ContainsGenericParameterInternal(mbs);

			if (callConv is LocalSig ls)
				return ContainsGenericParameterInternal(ls);

			if (callConv is GenericInstMethodSig gim)
				return ContainsGenericParameterInternal(gim);

			return false;
		}

		bool ContainsGenericParameterInternal([NotNullWhen(true)] FieldSig? fs) {
			if (fs is null)
				return false;
			if (!Increment())
				return false;

			bool res = ContainsGenericParameterInternal(fs.Type);

			recursionCounter.Decrement();
			return res;
		}

		bool ContainsGenericParameterInternal([NotNullWhen(true)] MethodBaseSig? mbs) {
			if (mbs is null)
				return false;
			if (!Increment())
				return false;

			bool res = ContainsGenericParameterInternal(mbs.RetType) ||
				ContainsGenericParameter(mbs.Params) ||
				ContainsGenericParameter(mbs.ParamsAfterSentinel);

			recursionCounter.Decrement();
			return res;
		}

		bool ContainsGenericParameterInternal([NotNullWhen(true)] LocalSig? ls) {
			if (ls is null)
				return false;
			if (!Increment())
				return false;

			bool res = ContainsGenericParameter(ls.Locals);

			recursionCounter.Decrement();
			return res;
		}

		bool ContainsGenericParameterInternal([NotNullWhen(true)] GenericInstMethodSig? gim) {
			if (gim is null)
				return false;
			if (!Increment())
				return false;

			bool res = ContainsGenericParameter(gim.GenericArguments);

			recursionCounter.Decrement();
			return res;
		}

		bool ContainsGenericParameter(IList<TypeSig>? types) {
			if (types is null)
				return false;
			if (!Increment())
				return false;

			bool res = false;
			int count = types.Count;
			for (int i = 0; i < count; i++) {
				var type = types[i];
				if (ContainsGenericParameterInternal(type)) {
					res = true;
					break;
				}
			}
			recursionCounter.Decrement();
			return res;
		}
	}
}
