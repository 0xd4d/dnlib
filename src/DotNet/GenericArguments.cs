// dnlib: See LICENSE.txt for more info

using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;

namespace dnlib.DotNet {
	readonly struct GenericArgumentsStack {
		readonly List<IList<TypeSig>> argsStack;
		readonly bool isTypeVar;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="isTypeVar"><c>true</c> if it's for generic types, <c>false</c> if generic methods</param>
		public GenericArgumentsStack(bool isTypeVar) {
			argsStack = [];
			this.isTypeVar = isTypeVar;
		}

		/// <summary>
		/// Pushes generic arguments
		/// </summary>
		/// <param name="args">The generic arguments</param>
		public void Push(IList<TypeSig> args) => argsStack.Add(args);

		/// <summary>
		/// Pops generic arguments
		/// </summary>
		/// <returns>The popped generic arguments</returns>
		public IList<TypeSig> Pop() {
			int index = argsStack.Count - 1;
			var result = argsStack[index];
			argsStack.RemoveAt(index);
			return result;
		}

		/// <summary>
		/// Resolves a generic argument
		/// </summary>
		/// <param name="number">Generic variable number</param>
		/// <returns>A <see cref="TypeSig"/> or <c>null</c> if none was found</returns>
		public TypeSig? Resolve(uint number) {
			TypeSig? result = null;
			for (int i = argsStack.Count - 1; i >= 0; i--) {
				var args = argsStack[i];
				if (number >= (uint)args.Count)
					return null;
				var typeSig = args[(int)number];
				if (typeSig is not GenericSig gvar || gvar.IsTypeVar != isTypeVar)
					return typeSig;
				result = gvar;
				number = gvar.Number;
			}
			return result;
		}
	}

	/// <summary>
	/// Replaces generic type/method var with its generic argument
	/// </summary>
	sealed class GenericArguments {
		readonly GenericArgumentsStack typeArgsStack = new(true);
		readonly GenericArgumentsStack methodArgsStack = new(false);

		/// <summary>
		/// Pushes generic arguments
		/// </summary>
		/// <param name="typeArgs">The generic arguments</param>
		public void PushTypeArgs(IList<TypeSig> typeArgs) => typeArgsStack.Push(typeArgs);

		/// <summary>
		/// Pops generic arguments
		/// </summary>
		/// <returns>The popped generic arguments</returns>
		public IList<TypeSig> PopTypeArgs() => typeArgsStack.Pop();

		/// <summary>
		/// Pushes generic arguments
		/// </summary>
		/// <param name="methodArgs">The generic arguments</param>
		public void PushMethodArgs(IList<TypeSig> methodArgs) => methodArgsStack.Push(methodArgs);

		/// <summary>
		/// Pops generic arguments
		/// </summary>
		/// <returns>The popped generic arguments</returns>
		public IList<TypeSig> PopMethodArgs() => methodArgsStack.Pop();

		/// <summary>
		/// Replaces a generic type/method var with its generic argument (if any). If
		/// <paramref name="typeSig"/> isn't a generic type/method var or if it can't
		/// be resolved, it itself is returned. Else the resolved type is returned.
		/// </summary>
		/// <param name="typeSig">Type signature</param>
		/// <returns>New <see cref="TypeSig"/> which is never <c>null</c> unless
		/// <paramref name="typeSig"/> is <c>null</c></returns>
		[return: NotNullIfNotNull(nameof(typeSig))]
		public TypeSig? Resolve(TypeSig? typeSig) {
			if (typeSig is null)
				return null;

			var sig = typeSig;

			if (sig is GenericMVar genericMVar) {
				var newSig = methodArgsStack.Resolve(genericMVar.Number);
				// An invalid generic argument is like no generic argument
				if (newSig is null || newSig.IsInvalid || newSig == sig)
					return sig;
				return newSig;
			}

			if (sig is GenericVar genericVar) {
				var newSig = typeArgsStack.Resolve(genericVar.Number);
				// An invalid generic argument is like no generic argument
				if (newSig is null || newSig.IsInvalid || newSig == sig)
					return sig;
				return newSig;
			}

			return sig;
		}
	}

	/// <summary>
	/// Creates copies of signatures where generic type vars (<c>!n</c>) have been replaced with
	/// generic arguments. Generic method vars (<c>!!n</c>) are left as is.
	/// </summary>
	struct GenericTypeArgsSubstitutor {
		readonly IList<TypeSig> typeArgs;
		RecursionCounter recursionCounter;
		// Number of times the recursion limit was hit
		int limitHits;
		// The new types of the modifiers. Signatures can share TypeSpecs (eg. every TypeSpec has two modopts that both
		// reference the next TypeSpec): without it, that takes exponential time.
		Dictionary<TypeSpec, CreatedModifier>? createdModifiers;

		readonly struct CreatedModifier {
			public readonly ITypeDefOrRef Type;
			// 0 if all of it was created. If the recursion limit was hit, it's the recursion depth it was created at: at a
			// smaller depth, more of it can be created.
			public readonly int Depth;

			public CreatedModifier(ITypeDefOrRef type, int depth) {
				Type = type;
				Depth = depth;
			}
		}

		GenericTypeArgsSubstitutor(IList<TypeSig> typeArgs) {
			this.typeArgs = typeArgs;
			recursionCounter = new RecursionCounter();
			limitHits = 0;
			createdModifiers = null;
		}

		[return: NotNullIfNotNull(nameof(sig))]
		public static MethodSig? Substitute(MethodSig? sig, IList<TypeSig>? typeArgs) {
			if (sig is null || typeArgs is null || !TypeHelper.ContainsGenericParameter(sig))
				return sig;
			return new GenericTypeArgsSubstitutor(typeArgs).Create(sig);
		}

		[return: NotNullIfNotNull(nameof(sig))]
		public static FieldSig? Substitute(FieldSig? sig, IList<TypeSig>? typeArgs) {
			if (sig is null || typeArgs is null || !TypeHelper.ContainsGenericParameter(sig))
				return sig;
			return new GenericTypeArgsSubstitutor(typeArgs).Create(sig);
		}

		[return: NotNullIfNotNull(nameof(sig))]
		public static PropertySig? Substitute(PropertySig? sig, IList<TypeSig>? typeArgs) {
			if (sig is null || typeArgs is null || !TypeHelper.ContainsGenericParameter(sig))
				return sig;
			return new GenericTypeArgsSubstitutor(typeArgs).Create(sig);
		}

		[return: NotNullIfNotNull(nameof(sig))]
		public static CallingConventionSig? Substitute(CallingConventionSig? sig, IList<TypeSig>? typeArgs) {
			if (sig is null || typeArgs is null || !TypeHelper.ContainsGenericParameter(sig))
				return sig;
			return new GenericTypeArgsSubstitutor(typeArgs).Create(sig);
		}

		[return: NotNullIfNotNull(nameof(sig))]
		public static TypeSig? Substitute(TypeSig? sig, IList<TypeSig>? typeArgs) {
			if (sig is null || typeArgs is null || !TypeHelper.ContainsGenericParameter(sig))
				return sig;
			return new GenericTypeArgsSubstitutor(typeArgs).Create(sig);
		}

		[return: NotNullIfNotNull(nameof(sigs))]
		public static IList<TypeSig>? Substitute(IList<TypeSig>? sigs, IList<TypeSig>? typeArgs) {
			if (sigs is null || typeArgs is null)
				return sigs;
			return new GenericTypeArgsSubstitutor(typeArgs).Create(sigs);
		}

		[return: NotNullIfNotNull(nameof(sig))]
		CallingConventionSig? Create(CallingConventionSig? sig) =>
			sig switch {
				MethodSig ms => Create(ms),
				FieldSig fs => Create(fs),
				PropertySig ps => Create(ps),
				_ => sig,
			};

		MethodSig Create(MethodSig sig) {
			var paramsAfterSentinel = sig.ParamsAfterSentinel;
			var newSig = new MethodSig(sig.CallingConvention, sig.GenParamCount, Create(sig.RetType), Create(sig.Params),
				paramsAfterSentinel is null ? null : Create(paramsAfterSentinel));
			newSig.OriginalToken = sig.OriginalToken;
			newSig.ExtraData = sig.ExtraData;
			return CallingConventionSig.CopyInvalid(newSig, sig);
		}

		PropertySig Create(PropertySig sig) {
			var paramsAfterSentinel = sig.ParamsAfterSentinel;
			var newSig = new PropertySig(sig.CallingConvention, sig.GenParamCount, Create(sig.RetType), Create(sig.Params),
				paramsAfterSentinel is null ? null : Create(paramsAfterSentinel));
			newSig.ExtraData = sig.ExtraData;
			return CallingConventionSig.CopyInvalid(newSig, sig);
		}

		FieldSig Create(FieldSig sig) {
			var newSig = new FieldSig(sig.GetCallingConvention(), Create(sig.Type));
			newSig.ExtraData = sig.ExtraData;
			return CallingConventionSig.CopyInvalid(newSig, sig);
		}

		List<TypeSig> Create(IList<TypeSig> sigs) {
			var list = new List<TypeSig>(sigs.Count);
			for (int i = 0; i < sigs.Count; i++)
				list.Add(Create(sigs[i]));
			return list;
		}

		[return: NotNullIfNotNull(nameof(sig))]
		TypeSig? Create(TypeSig? sig) {
			if (sig is null)
				return null;
			if (!recursionCounter.Increment()) {
				limitHits++;
				return sig;
			}

			TypeSig result;
			switch (sig) {
			case GenericVar gv:
				result = sig;
				// An invalid generic argument is like no generic argument
				if (gv.Number < (uint)typeArgs.Count && typeArgs[(int)gv.Number] is TypeSig typeArg && !typeArg.IsInvalid)
					result = typeArg;
				break;
			case GenericInstSig gis:
				var genericType = Create(gis.GenericType) as ClassOrValueTypeSig ?? gis.GenericType;
				result = new GenericInstSig(genericType, Create(gis.GenericArguments));
				break;
			case FnPtrSig fnPtr:
				result = new FnPtrSig(Create(fnPtr.MethodSig));
				break;
			case PtrSig ptr:
				result = new PtrSig(Create(ptr.Next));
				break;
			case ByRefSig byRef:
				result = new ByRefSig(Create(byRef.Next));
				break;
			case SZArraySig szArray:
				result = new SZArraySig(Create(szArray.Next));
				break;
			case ArraySig array:
				result = new ArraySig(Create(array.Next), array.Rank, array.Sizes, array.LowerBounds);
				break;
			case CModReqdSig cmodReqd:
				result = new CModReqdSig(CreateModifier(cmodReqd.Modifier), Create(cmodReqd.Next));
				break;
			case CModOptSig cmodOpt:
				result = new CModOptSig(CreateModifier(cmodOpt.Modifier), Create(cmodOpt.Next));
				break;
			case PinnedSig pinned:
				result = new PinnedSig(Create(pinned.Next));
				break;
			case ValueArraySig valueArray:
				result = new ValueArraySig(Create(valueArray.Next), valueArray.Size);
				break;
			case ModuleSig moduleSig:
				result = new ModuleSig(moduleSig.Index, Create(moduleSig.Next));
				break;
			case NativeValueTypeZapSig nativeValueType:
				result = new NativeValueTypeZapSig(Create(nativeValueType.Next));
				break;
			default:
				result = sig;
				break;
			}

			recursionCounter.Decrement();
			return result;
		}

		// The type of a modifier can be a TypeSpec with generic parameters, eg. modopt(Action<!0>)
		ITypeDefOrRef CreateModifier(ITypeDefOrRef modifier) {
			if (modifier is not TypeSpec { TypeSig: TypeSig typeSig } typeSpec)
				return modifier;
			int depth = recursionCounter.Counter;
			if (createdModifiers is not null && createdModifiers.TryGetValue(typeSpec, out var created) && depth >= created.Depth) {
				// A limited result makes the results of all TypeSpecs that are being created limited too
				if (created.Depth != 0)
					limitHits++;
				return created.Type;
			}
			if (!TypeHelper.ContainsGenericParameter(typeSig))
				return modifier;
			int oldLimitHits = limitHits;
			var result = Create(typeSig).ToTypeDefOrRef() ?? modifier;
			(createdModifiers ??= [])[typeSpec] = new CreatedModifier(result, limitHits == oldLimitHits ? 0 : depth);
			return result;
		}
	}
}
