// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace dnlib.DotNet {
	/// <summary>
	/// Compares types
	/// </summary>
	public sealed class TypeEqualityComparer : IEqualityComparer<IType>, IEqualityComparer<ITypeDefOrRef>, IEqualityComparer<TypeRef>, IEqualityComparer<TypeDef>, IEqualityComparer<TypeSpec>, IEqualityComparer<TypeSig>, IEqualityComparer<ExportedType> {
		readonly SigComparerOptions options;

		/// <summary>
		/// Default instance
		/// </summary>
		public static readonly TypeEqualityComparer Instance = new(0);

		/// <summary>
		/// Case insensitive names
		/// </summary>
		public static readonly TypeEqualityComparer CaseInsensitive = new(SigComparerOptions.CaseInsensitiveAll);

		/// <summary>
		/// Compares definitions in same module using reference comparison instead of comparing them by name, signature, etc.
		/// </summary>
		public static readonly TypeEqualityComparer CompareReferenceInSameModule = new(SigComparerOptions.ReferenceCompareForMemberDefsInSameModule);

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="options">Comparison options</param>
		public TypeEqualityComparer(SigComparerOptions options) => this.options = options;

		/// <inheritdoc/>
		public bool Equals(IType? x, IType? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(IType? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(ITypeDefOrRef? x, ITypeDefOrRef? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(ITypeDefOrRef? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(TypeRef? x, TypeRef? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(TypeRef? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(TypeDef? x, TypeDef? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(TypeDef? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(TypeSpec? x, TypeSpec? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(TypeSpec? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(TypeSig? x, TypeSig? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(TypeSig? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(ExportedType? x, ExportedType? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(ExportedType? obj) => new SigComparer(options).GetHashCode(obj);
	}

	/// <summary>
	/// Compares fields
	/// </summary>
	public sealed class FieldEqualityComparer : IEqualityComparer<IField>, IEqualityComparer<FieldDef>, IEqualityComparer<MemberRef> {
		readonly SigComparerOptions options;

		/// <summary>
		/// Compares the declaring types
		/// </summary>
		public static readonly FieldEqualityComparer CompareDeclaringTypes = new(SigComparerOptions.CompareMethodFieldDeclaringType);

		/// <summary>
		/// Doesn't compare the declaring types
		/// </summary>
		public static readonly FieldEqualityComparer DontCompareDeclaringTypes = new(0);

		/// <summary>
		/// Compares the declaring types, case insensitive names
		/// </summary>
		public static readonly FieldEqualityComparer CaseInsensitiveCompareDeclaringTypes = new(SigComparerOptions.CompareMethodFieldDeclaringType | SigComparerOptions.CaseInsensitiveAll);

		/// <summary>
		/// Doesn't compare the declaring types, case insensitive names
		/// </summary>
		public static readonly FieldEqualityComparer CaseInsensitiveDontCompareDeclaringTypes = new(SigComparerOptions.CaseInsensitiveAll);

		/// <summary>
		/// Compares definitions in same module using reference comparison instead of comparing them by name, signature, etc.
		/// </summary>
		public static readonly FieldEqualityComparer CompareReferenceInSameModule = new(SigComparerOptions.ReferenceCompareForMemberDefsInSameModule);

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="options">Comparison options</param>
		public FieldEqualityComparer(SigComparerOptions options) => this.options = options;

		/// <inheritdoc/>
		public bool Equals(IField? x, IField? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(IField? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(FieldDef? x, FieldDef? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(FieldDef? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(MemberRef? x, MemberRef? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(MemberRef? obj) => new SigComparer(options).GetHashCode(obj);
	}

	/// <summary>
	/// Compares methods
	/// </summary>
	public sealed class MethodEqualityComparer : IEqualityComparer<IMethod>, IEqualityComparer<IMethodDefOrRef>, IEqualityComparer<MethodDef>, IEqualityComparer<MemberRef>, IEqualityComparer<MethodSpec> {
		readonly SigComparerOptions options;

		/// <summary>
		/// Compares the declaring types
		/// </summary>
		public static readonly MethodEqualityComparer CompareDeclaringTypes = new(SigComparerOptions.CompareMethodFieldDeclaringType);

		/// <summary>
		/// Doesn't compare the declaring types
		/// </summary>
		public static readonly MethodEqualityComparer DontCompareDeclaringTypes = new(0);

		/// <summary>
		/// Compares the declaring types, case insensitive names
		/// </summary>
		public static readonly MethodEqualityComparer CaseInsensitiveCompareDeclaringTypes = new(SigComparerOptions.CompareMethodFieldDeclaringType | SigComparerOptions.CaseInsensitiveAll);

		/// <summary>
		/// Doesn't compare the declaring types, case insensitive names
		/// </summary>
		public static readonly MethodEqualityComparer CaseInsensitiveDontCompareDeclaringTypes = new(SigComparerOptions.CaseInsensitiveAll);

		/// <summary>
		/// Compares definitions in same module using reference comparison instead of comparing them by name, signature, etc.
		/// </summary>
		public static readonly MethodEqualityComparer CompareReferenceInSameModule = new(SigComparerOptions.ReferenceCompareForMemberDefsInSameModule);

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="options">Comparison options</param>
		public MethodEqualityComparer(SigComparerOptions options) => this.options = options;

		/// <inheritdoc/>
		public bool Equals(IMethod? x, IMethod? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(IMethod? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(IMethodDefOrRef? x, IMethodDefOrRef? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(IMethodDefOrRef? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(MethodDef? x, MethodDef? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(MethodDef? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(MemberRef? x, MemberRef? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(MemberRef? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(MethodSpec? x, MethodSpec? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(MethodSpec? obj) => new SigComparer(options).GetHashCode(obj);
	}

	/// <summary>
	/// Compares properties
	/// </summary>
	public sealed class PropertyEqualityComparer : IEqualityComparer<PropertyDef> {
		readonly SigComparerOptions options;

		/// <summary>
		/// Compares the declaring types
		/// </summary>
		public static readonly PropertyEqualityComparer CompareDeclaringTypes = new(SigComparerOptions.ComparePropertyDeclaringType);

		/// <summary>
		/// Doesn't compare the declaring types
		/// </summary>
		public static readonly PropertyEqualityComparer DontCompareDeclaringTypes = new(0);

		/// <summary>
		/// Compares the declaring types, case insensitive names
		/// </summary>
		public static readonly PropertyEqualityComparer CaseInsensitiveCompareDeclaringTypes = new(SigComparerOptions.ComparePropertyDeclaringType | SigComparerOptions.CaseInsensitiveAll);

		/// <summary>
		/// Doesn't compare the declaring types, case insensitive names
		/// </summary>
		public static readonly PropertyEqualityComparer CaseInsensitiveDontCompareDeclaringTypes = new(SigComparerOptions.CaseInsensitiveAll);

		/// <summary>
		/// Compares definitions in same module using reference comparison instead of comparing them by name, signature, etc.
		/// </summary>
		public static readonly PropertyEqualityComparer CompareReferenceInSameModule = new(SigComparerOptions.ReferenceCompareForMemberDefsInSameModule);

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="options">Comparison options</param>
		public PropertyEqualityComparer(SigComparerOptions options) => this.options = options;

		/// <inheritdoc/>
		public bool Equals(PropertyDef? x, PropertyDef? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(PropertyDef? obj) => new SigComparer(options).GetHashCode(obj);
	}

	/// <summary>
	/// Compares events
	/// </summary>
	public sealed class EventEqualityComparer : IEqualityComparer<EventDef> {
		readonly SigComparerOptions options;

		/// <summary>
		/// Compares the declaring types
		/// </summary>
		public static readonly EventEqualityComparer CompareDeclaringTypes = new(SigComparerOptions.CompareEventDeclaringType);

		/// <summary>
		/// Doesn't compare the declaring types
		/// </summary>
		public static readonly EventEqualityComparer DontCompareDeclaringTypes = new(0);

		/// <summary>
		/// Compares the declaring types, case insensitive names
		/// </summary>
		public static readonly EventEqualityComparer CaseInsensitiveCompareDeclaringTypes = new(SigComparerOptions.CompareEventDeclaringType | SigComparerOptions.CaseInsensitiveAll);

		/// <summary>
		/// Doesn't compare the declaring types, case insensitive names
		/// </summary>
		public static readonly EventEqualityComparer CaseInsensitiveDontCompareDeclaringTypes = new(SigComparerOptions.CaseInsensitiveAll);

		/// <summary>
		/// Compares definitions in same module using reference comparison instead of comparing them by name, signature, etc.
		/// </summary>
		public static readonly EventEqualityComparer CompareReferenceInSameModule = new(SigComparerOptions.ReferenceCompareForMemberDefsInSameModule);

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="options">Comparison options</param>
		public EventEqualityComparer(SigComparerOptions options) => this.options = options;

		/// <inheritdoc/>
		public bool Equals(EventDef? x, EventDef? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(EventDef? obj) => new SigComparer(options).GetHashCode(obj);
	}

	/// <summary>
	/// Compares calling convention signatures
	/// </summary>
	public sealed class SignatureEqualityComparer : IEqualityComparer<CallingConventionSig>, IEqualityComparer<MethodBaseSig>, IEqualityComparer<MethodSig>, IEqualityComparer<PropertySig>, IEqualityComparer<FieldSig>, IEqualityComparer<LocalSig>, IEqualityComparer<GenericInstMethodSig> {
		readonly SigComparerOptions options;

		/// <summary>
		/// Default instance
		/// </summary>
		public static readonly SignatureEqualityComparer Instance = new(0);

		/// <summary>
		/// Case insensitive names
		/// </summary>
		public static readonly SignatureEqualityComparer CaseInsensitive = new(SigComparerOptions.CaseInsensitiveAll);

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="options">Comparison options</param>
		public SignatureEqualityComparer(SigComparerOptions options) => this.options = options;

		/// <inheritdoc/>
		public bool Equals(CallingConventionSig? x, CallingConventionSig? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(CallingConventionSig? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(MethodBaseSig? x, MethodBaseSig? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(MethodBaseSig? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(MethodSig? x, MethodSig? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(MethodSig? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(PropertySig? x, PropertySig? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(PropertySig? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(FieldSig? x, FieldSig? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(FieldSig? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(LocalSig? x, LocalSig? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(LocalSig? obj) => new SigComparer(options).GetHashCode(obj);

		/// <inheritdoc/>
		public bool Equals(GenericInstMethodSig? x, GenericInstMethodSig? y) => new SigComparer(options).Equals(x, y);

		/// <inheritdoc/>
		public int GetHashCode(GenericInstMethodSig? obj) => new SigComparer(options).GetHashCode(obj);
	}

	/// <summary>
	/// Decides how to compare types, sigs, etc
	/// </summary>
	[Flags]
	public enum SigComparerOptions : uint {
		/// <summary>
		/// No option is set
		/// </summary>
		None = 0,

		/// <summary>
		/// Don't compare a type's (assembly/module) scope
		/// </summary>
		DontCompareTypeScope = 1,

		/// <summary>
		/// Compares a method/field's declaring type.
		/// </summary>
		CompareMethodFieldDeclaringType = 2,

		/// <summary>
		/// Compares a property's declaring type
		/// </summary>
		ComparePropertyDeclaringType = 4,

		/// <summary>
		/// Compares an event's declaring type
		/// </summary>
		CompareEventDeclaringType = 8,

		/// <summary>
		/// Compares method / field / property / event declaring types
		/// </summary>
		CompareDeclaringTypes = CompareMethodFieldDeclaringType | ComparePropertyDeclaringType | CompareEventDeclaringType,

		/// <summary>
		/// Compares parameters after a sentinel in method sigs. Should not be enabled when
		/// comparing <see cref="MethodSig"/>s against <see cref="MethodInfo"/>s since it's
		/// not possible to get those sentinel params from a <see cref="MethodInfo"/>.
		/// </summary>
		CompareSentinelParams = 0x10,

		/// <summary>
		/// Compares assembly public key token
		/// </summary>
		CompareAssemblyPublicKeyToken = 0x20,

		/// <summary>
		/// Compares assembly version
		/// </summary>
		CompareAssemblyVersion = 0x40,

		/// <summary>
		/// Compares assembly locale
		/// </summary>
		CompareAssemblyLocale = 0x80,

		/// <summary>
		/// If set, a <see cref="TypeRef"/> and an <see cref="ExportedType"/> can reference the
		/// global <c>&lt;Module&gt;</c> type.
		/// </summary>
		TypeRefCanReferenceGlobalType = 0x100,

		/// <summary>
		/// Don't compare a method/property's return type
		/// </summary>
		DontCompareReturnType = 0x200,

		// Internal only
		//SubstituteGenericParameters = 0x400,

		/// <summary>
		/// Type namespaces are case insensitive
		/// </summary>
		CaseInsensitiveTypeNamespaces = 0x800,

		/// <summary>
		/// Type names (not namespaces) are case insensitive
		/// </summary>
		CaseInsensitiveTypeNames = 0x1000,

		/// <summary>
		/// Type names and namespaces are case insensitive
		/// </summary>
		CaseInsensitiveTypes = CaseInsensitiveTypeNamespaces | CaseInsensitiveTypeNames,

		/// <summary>
		/// Method and field names are case insensitive
		/// </summary>
		CaseInsensitiveMethodFieldNames = 0x2000,

		/// <summary>
		/// Property names are case insensitive
		/// </summary>
		CaseInsensitivePropertyNames = 0x4000,

		/// <summary>
		/// Event names are case insensitive
		/// </summary>
		CaseInsensitiveEventNames = 0x8000,

		/// <summary>
		/// Type namespaces, type names, method names, field names, property names
		/// and event names are all case insensitive
		/// </summary>
		CaseInsensitiveAll = CaseInsensitiveTypeNamespaces | CaseInsensitiveTypeNames |
						CaseInsensitiveMethodFieldNames | CaseInsensitivePropertyNames |
						CaseInsensitiveEventNames,

		/// <summary>
		/// A field that is <see cref="FieldAttributes.PrivateScope"/> can compare equal to
		/// a <see cref="MemberRef"/>
		/// </summary>
		PrivateScopeFieldIsComparable = 0x10000,

		/// <summary>
		/// A method that is <see cref="MethodAttributes.PrivateScope"/> can compare equal to
		/// a <see cref="MemberRef"/>
		/// </summary>
		PrivateScopeMethodIsComparable = 0x20000,

		/// <summary>
		/// A field that is <see cref="FieldAttributes.PrivateScope"/> and a method that is
		/// <see cref="MethodAttributes.PrivateScope"/> can compare equal to a <see cref="MemberRef"/>
		/// </summary>
		PrivateScopeIsComparable = PrivateScopeFieldIsComparable | PrivateScopeMethodIsComparable,

		/// <summary>
		/// Raw (bit by bit) comparison of signatures. This matches what the CLR does when it
		/// compares signatures. This means that metadata tokens will be compared.
		/// </summary>
		RawSignatureCompare = 0x40000,

		/// <summary>
		/// Ignore required and optional modifiers when comparing <see cref="TypeSig"/>s.
		/// They're already ignored when comparing eg. a <see cref="TypeSig"/> with a
		/// <see cref="TypeRef"/>. Function pointer calling conventions
		/// <see cref="CallingConvention.C"/>, <see cref="CallingConvention.StdCall"/>,
		/// <see cref="CallingConvention.ThisCall"/>, <see cref="CallingConvention.FastCall"/> and
		/// <see cref="CallingConvention.Unmanaged"/> are also equal, since an unmanaged calling convention
		/// can be encoded as <c>modopt(CallConvXXX)</c> modifiers on the return type, in any order.
		/// <para>
		/// This is the CLR's type identity: two types are the same runtime type if they only differ in
		/// modifiers or unmanaged calling conventions. Without this flag, modifiers and calling conventions
		/// must match exactly (in the same order), like the CLR's signature matching when it binds a
		/// member reference to a member or matches overrides.
		/// </para>
		/// <para>
		/// The modifiers of a System.Reflection member are also compared. The modifiers inside another type, eg. in the
		/// pointer type of a C++/CLI <c>const char*</c> parameter, are only compared on .NET 8 and later (not if it uses the
		/// Mono VM). Other runtimes don't have them: overloads that only differ in such a modifier are equal there.
		/// </para>
		/// </summary>
		IgnoreModifiers = 0x80000,

		/// <summary>
		/// By default, all module and assembly compares when they're both the system library
		/// (eg. mscorlib or System.Runtime.dll) return true, even if they're really different,
		/// eg. mscorlib (.NET Framework 2.0) vs mscorlib (Windows CE). If this flag is set, the system
		/// library is compared just like any other module/assembly.
		/// </summary>
		MscorlibIsNotSpecial = 0x100000,

		/// <summary>
		/// Don't project CLR compatible WinMD references back to the original CLR type/method before comparing
		/// </summary>
		DontProjectWinMDRefs = 0x200000,

		/// <summary>
		/// Don't check type equivalence when comparing types. Starting with .NET Framework 4.0, two different
		/// types can be considered equivalent if eg. a TypeIdentifierAttribute is used.
		/// </summary>
		DontCheckTypeEquivalence = 0x400000,

		/// <summary>
		/// When comparing types, don't compare a multi-dimensional array's lower bounds and sizes
		/// </summary>
		IgnoreMultiDimensionalArrayLowerBoundsAndSizes = 0x800000,

		/// <summary>
		/// When comparing MemberDefs in same module, use regular reference comparison instead
		/// comparing the signature, name, and other properties.
		/// </summary>
		ReferenceCompareForMemberDefsInSameModule = 0x1000000,
	}

	/// <summary>
	/// Compares types, signatures, methods, fields, properties, events
	/// </summary>
	/// <remarks>
	/// Types and members can also be compared with System.Reflection's types and members. What reflection knows depends on the
	/// runtime, see <see cref="SigComparerOptions.IgnoreModifiers"/>.
	/// </remarks>
	public struct SigComparer {
		const SigComparerOptions SigComparerOptions_DontSubstituteGenericParameters = (SigComparerOptions)0x400;

		const int HASHCODE_MAGIC_GLOBAL_TYPE = 1654396648;
		const int HASHCODE_MAGIC_NESTED_TYPE = -1049070942;
		const int HASHCODE_ENCLOSING_TYPE_MULTIPLIER = 31;
		const int HASHCODE_MAGIC_ET_MODULE = -299744851;
		const int HASHCODE_MAGIC_ET_VARZAPSIG = 1620149107;
		const int HASHCODE_MAGIC_ET_NATIVEVALUETYPEZAPSIG = -1183408423;
		const int HASHCODE_MAGIC_ET_VALUEARRAY = -674970533;
		const int HASHCODE_MAGIC_ET_GENERICINST = -2050514639;
		const int HASHCODE_MAGIC_ET_VAR = 1288450097;
		const int HASHCODE_MAGIC_ET_MVAR = -990598495;
		const int HASHCODE_MAGIC_ET_ARRAY = -96331531;
		const int HASHCODE_MAGIC_ET_SZARRAY = 871833535;
		const int HASHCODE_MAGIC_ET_BYREF = -634749586;
		const int HASHCODE_MAGIC_ET_PTR = 1976400808;
		const int HASHCODE_MAGIC_ET_SENTINEL = 68439620;

		RecursionCounter recursionCounter;
		SigComparerOptions options;
		GenericArguments? genericArguments;
		// Generic type and method args that replace the generic params when hashing reflection types, see GetHashCode_MethodSig(MethodBase)
		Type[]? reflectionTypeArgs;
		Type[]? reflectionMethodArgs;
		readonly ModuleDef? sourceModule;
		// Type pairs that are currently being compared for type equivalence
		internal TIAHelper.TypeDefPairList? typeEquivalenceVisited;
		// Type pairs proven equivalent during the outermost type equivalence compare
		internal TIAHelper.TypeDefPairSet? typeEquivalenceCache;
		// TypeSpecs of modifiers that are equal, and the state after they were compared. It's only used while the TypeSpec of
		// a modifier is being compared. Signatures can share TypeSpecs (eg. every TypeSpec has two modopts that both
		// reference the next TypeSpec): without it, that takes exponential time. If two TypeSpecs aren't equal, we're done.
		Dictionary<ModifierPair, StateFlags>? equalModifiers;
		StateFlags stateFlags;
		bool isComparingModifier;

		readonly struct ModifierPair : IEquatable<ModifierPair> {
			readonly TypeSpec a, b;
			readonly SigComparerOptions options;
			readonly StateFlags stateFlags;

			public ModifierPair(TypeSpec a, TypeSpec b, SigComparerOptions options, StateFlags stateFlags) {
				this.a = a;
				this.b = b;
				this.options = options;
				this.stateFlags = stateFlags;
			}

			public bool Equals(ModifierPair other) => a == other.a && b == other.b && options == other.options && stateFlags == other.stateFlags;
			public override bool Equals(object? obj) => obj is ModifierPair other && Equals(other);
			public override int GetHashCode() => unchecked(RuntimeHelpers.GetHashCode(a) * 31 + RuntimeHelpers.GetHashCode(b));
		}

		[Flags]
		enum StateFlags : byte {
			None                            = 0,
			// Set when type equivalence was used to compare two types
			UsedTypeEquivalence             = 0x01,
			// Set if we're comparing a TypeSig element (eg. a param type or a field type)
			InTypeSigElement                = 0x02,
			// Set if we're comparing a TypeSig element a 2nd time, emulating the CLR's 'type equivalence
			// forbidden' state (see TokenPairList). This is only done if type equivalence was used the 1st time.
			TypeEquivalenceStrict           = 0x04,
			// Only used if TypeEquivalenceStrict is set: set if type equivalence isn't allowed
			TypeEquivalenceForbidden        = 0x08,
			// Only used if TypeEquivalenceStrict isn't set: set if a function pointer or generic instance type
			// has been seen in this TypeSig element so type equivalence might not be allowed
			TypeEquivalenceMaybeForbidden   = 0x10,
			// Set if type equivalence was used when TypeEquivalenceMaybeForbidden was set
			NeedStrictTypeEquivalence       = 0x20,
		}

		readonly bool GetFlag(StateFlags flag) => (stateFlags & flag) != 0;
		void SetFlag(StateFlags flag, bool value) {
			if (value)
				stateFlags |= flag;
			else
				stateFlags &= ~flag;
		}

		bool usedTypeEquivalence {
			readonly get => GetFlag(StateFlags.UsedTypeEquivalence);
			set => SetFlag(StateFlags.UsedTypeEquivalence, value);
		}
		bool inTypeSigElement {
			readonly get => GetFlag(StateFlags.InTypeSigElement);
			set => SetFlag(StateFlags.InTypeSigElement, value);
		}
		bool typeEquivalenceStrict {
			readonly get => GetFlag(StateFlags.TypeEquivalenceStrict);
			set => SetFlag(StateFlags.TypeEquivalenceStrict, value);
		}
		bool typeEquivalenceForbidden {
			readonly get => GetFlag(StateFlags.TypeEquivalenceForbidden);
			set => SetFlag(StateFlags.TypeEquivalenceForbidden, value);
		}
		bool typeEquivalenceMaybeForbidden {
			readonly get => GetFlag(StateFlags.TypeEquivalenceMaybeForbidden);
			set => SetFlag(StateFlags.TypeEquivalenceMaybeForbidden, value);
		}
		bool needStrictTypeEquivalence {
			readonly get => GetFlag(StateFlags.NeedStrictTypeEquivalence);
			set => SetFlag(StateFlags.NeedStrictTypeEquivalence, value);
		}

		readonly bool DontCompareTypeScope => (options & SigComparerOptions.DontCompareTypeScope) != 0;
		readonly bool CompareMethodFieldDeclaringType => (options & SigComparerOptions.CompareMethodFieldDeclaringType) != 0;
		// A method/field's declaring type isn't hashed if TypeRefCanReferenceGlobalType is set: a global method/field is
		// then equal to a MemberRef whose parent is a TypeRef (hashed by name), a ModuleRef (no name) or the global TypeDef,
		// and to a reflection method/field (null declaring type), and the global type can have any name.
		readonly bool HashMethodFieldDeclaringType => CompareMethodFieldDeclaringType && !TypeRefCanReferenceGlobalType;
		readonly bool ComparePropertyDeclaringType => (options & SigComparerOptions.ComparePropertyDeclaringType) != 0;
		readonly bool CompareEventDeclaringType => (options & SigComparerOptions.CompareEventDeclaringType) != 0;
		// Same as HashMethodFieldDeclaringType: the global type is then equal to any type with its name (hashed by name)
		// and a global property/event has a null reflection declaring type.
		readonly bool HashPropertyDeclaringType => ComparePropertyDeclaringType && !TypeRefCanReferenceGlobalType;
		readonly bool HashEventDeclaringType => CompareEventDeclaringType && !TypeRefCanReferenceGlobalType;
		readonly bool CompareSentinelParams => (options & SigComparerOptions.CompareSentinelParams) != 0;
		readonly bool CompareAssemblyPublicKeyToken => (options & SigComparerOptions.CompareAssemblyPublicKeyToken) != 0;
		readonly bool CompareAssemblyVersion => (options & SigComparerOptions.CompareAssemblyVersion) != 0;
		readonly bool CompareAssemblyLocale => (options & SigComparerOptions.CompareAssemblyLocale) != 0;
		readonly bool TypeRefCanReferenceGlobalType => (options & SigComparerOptions.TypeRefCanReferenceGlobalType) != 0;
		readonly bool DontCompareReturnType => (options & SigComparerOptions.DontCompareReturnType) != 0;
		readonly bool DontSubstituteGenericParameters => (options & SigComparerOptions_DontSubstituteGenericParameters) != 0;
		readonly bool CaseInsensitiveTypeNamespaces => (options & SigComparerOptions.CaseInsensitiveTypeNamespaces) != 0;
		readonly bool CaseInsensitiveTypeNames => (options & SigComparerOptions.CaseInsensitiveTypeNames) != 0;
		readonly bool CaseInsensitiveMethodFieldNames => (options & SigComparerOptions.CaseInsensitiveMethodFieldNames) != 0;
		readonly bool CaseInsensitivePropertyNames => (options & SigComparerOptions.CaseInsensitivePropertyNames) != 0;
		readonly bool CaseInsensitiveEventNames => (options & SigComparerOptions.CaseInsensitiveEventNames) != 0;
		readonly bool PrivateScopeFieldIsComparable => (options & SigComparerOptions.PrivateScopeFieldIsComparable) != 0;
		readonly bool PrivateScopeMethodIsComparable => (options & SigComparerOptions.PrivateScopeMethodIsComparable) != 0;
		readonly bool RawSignatureCompare => (options & SigComparerOptions.RawSignatureCompare) != 0;
		readonly bool IgnoreModifiers => (options & SigComparerOptions.IgnoreModifiers) != 0;
		readonly bool MscorlibIsNotSpecial => (options & SigComparerOptions.MscorlibIsNotSpecial) != 0;
		readonly bool DontProjectWinMDRefs => (options & SigComparerOptions.DontProjectWinMDRefs) != 0;
		readonly bool DontCheckTypeEquivalence => (options & SigComparerOptions.DontCheckTypeEquivalence) != 0;
		readonly bool IgnoreMultiDimensionalArrayLowerBoundsAndSizes =>
			(options & SigComparerOptions.IgnoreMultiDimensionalArrayLowerBoundsAndSizes) != 0;
		readonly bool ReferenceCompareForMemberDefsInSameModule => (options & SigComparerOptions.ReferenceCompareForMemberDefsInSameModule) != 0;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="options">Comparison options</param>
		public SigComparer(SigComparerOptions options)
			: this(options, null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="options">Comparison options</param>
		/// <param name="sourceModule">The module which the comparison take place in.</param>
		public SigComparer(SigComparerOptions options, ModuleDef? sourceModule) {
			recursionCounter = new RecursionCounter();
			this.options = options;
			genericArguments = null;
			this.sourceModule = sourceModule;
			typeEquivalenceVisited = null;
			typeEquivalenceCache = null;
			equalModifiers = null;
			isComparingModifier = false;
			stateFlags = StateFlags.None;
		}

		/// <summary>
		/// <see cref="ElementType.FnPtr"/> is mapped to <see cref="System.IntPtr"/>, so use
		/// the same hash code for both
		/// </summary>
		readonly int GetHashCode_FnPtr_SystemIntPtr() {
			// ********************************************
			// IMPORTANT: This must match GetHashCode(TYPE)
			// ********************************************

			return unchecked(GetHashCode_TypeNamespace("System") +
					GetHashCode_TypeName("IntPtr"));
		}

		internal static bool Equals_Names(bool caseInsensitive, UTF8String? a, UTF8String? b) {
			if (caseInsensitive)
				return UTF8String.ToSystemStringOrEmpty(a).Equals(UTF8String.ToSystemStringOrEmpty(b), StringComparison.OrdinalIgnoreCase);
			// A null name is the same as an empty name, like in the case insensitive compare, the string overload
			// and the hash code. Names read from metadata are never null but names of user created types can be.
			return UTF8String.Equals(UTF8String.IsNull(a) ? UTF8String.Empty : a, UTF8String.IsNull(b) ? UTF8String.Empty : b);
		}

		static bool Equals_Names(bool caseInsensitive, string? a, string? b) {
			if (caseInsensitive)
				return (a ?? string.Empty).Equals(b ?? string.Empty, StringComparison.OrdinalIgnoreCase);
			return (a ?? string.Empty) == (b ?? string.Empty);
		}

		static int GetHashCode_Name(bool caseInsensitive, string? a) {
			if (caseInsensitive)
				return (a ?? string.Empty).ToUpperInvariant().GetHashCode();
			return (a ?? string.Empty).GetHashCode();
		}

		readonly bool Equals_TypeNamespaces(UTF8String a, UTF8String b) => Equals_Names(CaseInsensitiveTypeNamespaces, a, b);
		readonly bool Equals_TypeNamespaces(UTF8String a, string? b) => Equals_Names(CaseInsensitiveTypeNamespaces, UTF8String.ToSystemStringOrEmpty(a), b);
		readonly int GetHashCode_TypeNamespace(UTF8String a) => GetHashCode_Name(CaseInsensitiveTypeNamespaces, UTF8String.ToSystemStringOrEmpty(a));
		readonly int GetHashCode_TypeNamespace(string? a) => GetHashCode_Name(CaseInsensitiveTypeNamespaces, a);
		readonly bool Equals_TypeNames(UTF8String a, UTF8String b) => Equals_Names(CaseInsensitiveTypeNames, a, b);
		readonly bool Equals_TypeNames(UTF8String a, string? b) => Equals_Names(CaseInsensitiveTypeNames, UTF8String.ToSystemStringOrEmpty(a), b);
		readonly int GetHashCode_TypeName(UTF8String a) => GetHashCode_Name(CaseInsensitiveTypeNames, UTF8String.ToSystemStringOrEmpty(a));
		readonly int GetHashCode_TypeName(string? a) => GetHashCode_Name(CaseInsensitiveTypeNames, a);
		readonly bool Equals_MethodFieldNames(UTF8String a, UTF8String b) => Equals_Names(CaseInsensitiveMethodFieldNames, a, b);
		readonly bool Equals_MethodFieldNames(UTF8String a, string? b) => Equals_Names(CaseInsensitiveMethodFieldNames, UTF8String.ToSystemStringOrEmpty(a), b);
		readonly int GetHashCode_MethodFieldName(UTF8String a) => GetHashCode_Name(CaseInsensitiveMethodFieldNames, UTF8String.ToSystemStringOrEmpty(a));
		readonly int GetHashCode_MethodFieldName(string? a) => GetHashCode_Name(CaseInsensitiveMethodFieldNames, a);
		readonly bool Equals_PropertyNames(UTF8String a, UTF8String b) => Equals_Names(CaseInsensitivePropertyNames, a, b);
		readonly bool Equals_PropertyNames(UTF8String a, string? b) => Equals_Names(CaseInsensitivePropertyNames, UTF8String.ToSystemStringOrEmpty(a), b);
		readonly int GetHashCode_PropertyName(UTF8String a) => GetHashCode_Name(CaseInsensitivePropertyNames, UTF8String.ToSystemStringOrEmpty(a));
		readonly int GetHashCode_PropertyName(string? a) => GetHashCode_Name(CaseInsensitivePropertyNames, a);
		readonly bool Equals_EventNames(UTF8String a, UTF8String b) => Equals_Names(CaseInsensitiveEventNames, a, b);
		readonly bool Equals_EventNames(UTF8String a, string? b) => Equals_Names(CaseInsensitiveEventNames, UTF8String.ToSystemStringOrEmpty(a), b);
		readonly int GetHashCode_EventName(UTF8String a) => GetHashCode_Name(CaseInsensitiveEventNames, UTF8String.ToSystemStringOrEmpty(a));
		readonly int GetHashCode_EventName(string? a) => GetHashCode_Name(CaseInsensitiveEventNames, a);

		SigComparerOptions ClearOptions(SigComparerOptions flags) {
			var old = options;
			options &= ~flags;
			return old;
		}

		SigComparerOptions SetOptions(SigComparerOptions flags) {
			var old = options;
			options |= flags;
			return old;
		}

		void RestoreOptions(SigComparerOptions oldFlags) => options = oldFlags;

		[MemberNotNull(nameof(genericArguments))]
		void InitializeGenericArguments() {
			genericArguments ??= new GenericArguments();
		}

		static GenericInstSig? GetGenericInstanceType(IMemberRefParent? parent) {
			// The limit stops TypeSpec loops
			for (int i = 0; i < 100 && parent is TypeSpec ts; i++) {
				var sig = ts.TypeSig.RemovePinnedAndModifiers();
				if (sig is GenericInstSig gis)
					return gis;
				// CLASS or VALUETYPE with a TypeSpec isn't valid, but Equals(TypeSig, Type) compares the TypeSpec's type
				parent = (sig as TypeDefOrRefSig)?.TypeDefOrRef;
			}
			return null;
		}

		// The CLR resolves a TypeRef with a nil ResolutionScope by name in the TypeRef's own
		// module's assembly (its TypeDefs and ExportedTypes), so treat it as the owner module.
		static IResolutionScope? GetResolutionScope(TypeRef tr) => tr.ResolutionScope ?? tr.Module;

		bool Equals(IAssembly? aAsm, IAssembly? bAsm, TypeRef b) {
			if (Equals(aAsm, bAsm))
				return true;

			// Could be an exported type. Resolve it and check again.

			var td = b.Resolve(sourceModule);
			return td is not null && Equals(aAsm, td.Module?.Assembly);
		}

		bool Equals(IAssembly? aAsm, IAssembly? bAsm, ExportedType b) {
			if (Equals(aAsm, bAsm))
				return true;

			var td = b.Resolve();
			return td is not null && Equals(aAsm, td.Module?.Assembly);
		}

		bool Equals(IAssembly? aAsm, TypeRef a, IAssembly? bAsm, TypeRef b) {
			if (Equals(aAsm, bAsm))
				return true;

			// Could be exported types. Resolve them and check again.

			var tda = a.Resolve(sourceModule);
			var tdb = b.Resolve(sourceModule);
			return tda is not null && tdb is not null && Equals(tda.Module?.Assembly, tdb.Module?.Assembly);
		}

		bool Equals(IAssembly? aAsm, ExportedType a, IAssembly? bAsm, ExportedType b) {
			if (Equals(aAsm, bAsm))
				return true;

			var tda = a.Resolve();
			var tdb = b.Resolve();
			return tda is not null && tdb is not null && Equals(tda.Module?.Assembly, tdb.Module?.Assembly);
		}

		bool Equals(IAssembly? aAsm, TypeRef a, IAssembly? bAsm, ExportedType b) {
			if (Equals(aAsm, bAsm))
				return true;

			// Could be an exported type. Resolve it and check again.

			var tda = a.Resolve(sourceModule);
			var tdb = b.Resolve();
			return tda is not null && tdb is not null && Equals(tda.Module?.Assembly, tdb.Module?.Assembly);
		}

		bool Equals(TypeDef a, IModule? bMod, TypeRef b) {
			if (Equals(a.Module, bMod) && Equals(a.DefinitionAssembly, b.DefinitionAssembly))
				return true;

			// Could be an exported type. Resolve it and check again.

			var td = b.Resolve(sourceModule);
			if (td is null)
				return false;
			if (Equals(a.Module, td.Module) && Equals(a.DefinitionAssembly, td.DefinitionAssembly))
				return true;
			return TypeDefsEquivalent(a, td);
		}

		bool Equals(TypeDef a, FileDef? bFile, ExportedType b) {
			if (Equals(a.Module, bFile) && Equals(a.DefinitionAssembly, b.DefinitionAssembly))
				return true;

			var td = b.Resolve();
			return td is not null && Equals(a.Module, td.Module) && Equals(a.DefinitionAssembly, td.DefinitionAssembly);
		}

		bool TypeDefScopeEquals(TypeDef? a, TypeDef? b) {
			if (a is null || b is null)
				return false;
			if (Equals(a.Module, b.Module))
				return true;
			return TypeDefsEquivalent(a, b);
		}

		bool TypeDefsEquivalent(TypeDef? a, TypeDef? b) {
			if (DontCheckTypeEquivalence)
				return false;
			if (a == b)
				return true;
			if (typeEquivalenceStrict) {
				if (typeEquivalenceForbidden)
					return false;
			}
			else if (typeEquivalenceMaybeForbidden)
				needStrictTypeEquivalence = true;
			bool oldUsedTypeEquivalence = usedTypeEquivalence;
			bool result = TIAHelper.Equivalent(ref this, a, b);
			usedTypeEquivalence = oldUsedTypeEquivalence || result;
			return result;
		}

		/// <summary>
		/// Called after comparing the enclosing types of two nested types. If the enclosing types
		/// are only equal because of type equivalence, the nested types must also be equivalent.
		/// </summary>
		bool CheckNestedTypesEquivalent(bool enclosingTypesEqual, bool oldUsedTypeEquivalence, ITypeDefOrRef? a, ITypeDefOrRef? b) =>
			CheckNestedTypesEquivalent(enclosingTypesEqual, oldUsedTypeEquivalence, a, b, null, null);

		bool CheckNestedTypesEquivalent(bool enclosingTypesEqual, bool oldUsedTypeEquivalence, ITypeDefOrRef? a, ExportedType? b) =>
			CheckNestedTypesEquivalent(enclosingTypesEqual, oldUsedTypeEquivalence, a, null, null, b);

		bool CheckNestedTypesEquivalent(bool enclosingTypesEqual, bool oldUsedTypeEquivalence, ExportedType? a, ExportedType? b) =>
			CheckNestedTypesEquivalent(enclosingTypesEqual, oldUsedTypeEquivalence, null, null, a, b);

		bool CheckNestedTypesEquivalent(bool enclosingTypesEqual, bool oldUsedTypeEquivalence, ITypeDefOrRef? a, ITypeDefOrRef? b, ExportedType? ea, ExportedType? eb) {
			bool result = enclosingTypesEqual;
			if (result && usedTypeEquivalence) {
				var td1 = a is not null ? Resolve(a) : ea?.Resolve();
				var td2 = b is not null ? Resolve(b) : eb?.Resolve();
				if (td1 is null || td2 is null)
					result = false;
				else if (td1 != td2 && !Equals(td1.Module, td2.Module))
					result = TypeDefsEquivalent(td1, td2);
			}
			usedTypeEquivalence |= oldUsedTypeEquivalence;
			return result;
		}

		readonly TypeDef? Resolve(ITypeDefOrRef? tdr) => tdr is TypeRef tr ? tr.Resolve(sourceModule) : tdr.ResolveTypeDef();

		/// <summary>
		/// Compares the delegate Invoke method sigs or field sigs of two types that are being compared for
		/// type equivalence. Generic parameters aren't substituted and return types are always compared.
		/// </summary>
		internal bool EqualsForTypeEquivalence(CallingConventionSig? a, CallingConventionSig? b) {
			var oldGenericArguments = genericArguments;
			genericArguments = null;
			// Each param / field type is a new TypeSig element with a new 'type equivalence forbidden' state
			// (UsedTypeEquivalence isn't saved/restored)
			var oldStateFlags = stateFlags;
			stateFlags &= StateFlags.UsedTypeEquivalence;
			var oldOptions = ClearOptions(SigComparerOptions.DontCompareReturnType);
			bool result;
			if (a is FieldSig fa)
				result = b is FieldSig fb && Equals(fa, fb);
			else if (a is MethodBaseSig ma)
				result = b is MethodBaseSig mb && Equals(ma, mb);
			else
				result = false;
			RestoreOptions(oldOptions);
			stateFlags = (oldStateFlags & ~StateFlags.UsedTypeEquivalence) | (stateFlags & StateFlags.UsedTypeEquivalence);
			genericArguments = oldGenericArguments;
			return result;
		}

		// See coreclr's TokenPairList::AdjustForTypeSpec(): only generic arguments of interfaces can be equivalent
		readonly bool IsInterface(ClassOrValueTypeSig? sig) {
			if (sig is not ClassSig)
				return false;
			var tdr = sig.TypeDefOrRef;
			var td = tdr is null ? null : Resolve(tdr);
			return td is not null && td.IsInterface;
		}

		bool Equals(TypeRef a, IModule? ma, TypeRef b, IModule? mb) {
			if (Equals(ma, mb) && Equals(a.DefinitionAssembly, b.DefinitionAssembly))
				return true;

			// Could be exported types. Resolve them and check again.

			var tda = a.Resolve(sourceModule);
			var tdb = b.Resolve(sourceModule);
			return tda is not null && tdb is not null &&
				Equals(tda.Module, tdb.Module) && Equals(tda.DefinitionAssembly, tdb.DefinitionAssembly);
		}

		bool Equals(TypeRef a, IModule? ma, ExportedType b, FileDef? fb) {
			if (Equals(ma, fb) && Equals(a.DefinitionAssembly, b.DefinitionAssembly))
				return true;

			// Could be an exported type. Resolve it and check again.

			var tda = a.Resolve(sourceModule);
			var tdb = b.Resolve();
			return tda is not null && tdb is not null &&
				Equals(tda.Module, tdb.Module) && Equals(tda.DefinitionAssembly, tdb.DefinitionAssembly);
		}

		bool Equals(Assembly? aAsm, IAssembly? bAsm, TypeRef b) {
			if (Equals(bAsm, aAsm))
				return true;

			// Could be an exported type. Resolve it and check again.

			var td = b.Resolve(sourceModule);
			return td is not null && Equals(td.Module?.Assembly, aAsm);
		}

		bool Equals(Assembly? aAsm, IAssembly? bAsm, ExportedType b) {
			if (Equals(bAsm, aAsm))
				return true;

			var td = b.Resolve();
			return td is not null && Equals(td.Module?.Assembly, aAsm);
		}

		bool Equals(Type a, IModule? bMod, TypeRef b) {
			if (Equals(bMod, a.Module) && Equals(b.DefinitionAssembly, a.Assembly))
				return true;

			// Could be an exported type. Resolve it and check again.

			var td = b.Resolve(sourceModule);
			return td is not null && Equals(td.Module, a.Module) && Equals(td.DefinitionAssembly, a.Assembly);
		}

		bool Equals(Type a, FileDef? bFile, ExportedType b) {
			if (Equals(bFile, a.Module) && Equals(b.DefinitionAssembly, a.Assembly))
				return true;

			var td = b.Resolve();
			return td is not null && Equals(td.Module, a.Module) && Equals(td.DefinitionAssembly, a.Assembly);
		}

		/// <summary>
		/// Compare members
		/// </summary>
		/// <param name="a">Member #1</param>
		/// <param name="b">Member #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(IMemberRef? a, IMemberRef? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			IType? ta, tb;
			IField? fa, fb;
			IMethod? ma, mb;
			PropertyDef? pa, pb;
			EventDef? ea, eb;

			if ((ta = a as IType) is not null && (tb = b as IType) is not null)
				result = Equals(ta, tb);
			else if ((fa = a as IField) is not null && (fb = b as IField) is not null && fa.IsField && fb.IsField)
				result = Equals(fa, fb);
			else if ((ma = a as IMethod) is not null && (mb = b as IMethod) is not null)
				result = Equals(ma, mb);
			else if ((pa = a as PropertyDef) is not null && (pb = b as PropertyDef) is not null)
				result = Equals(pa, pb);
			else if ((ea = a as EventDef) is not null && (eb = b as EventDef) is not null)
				result = Equals(ea, eb);
			else
				result = false;

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a member
		/// </summary>
		/// <param name="a">The member</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(IMemberRef? a) {
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;

			int result;
			IType? ta;
			IField? fa;
			IMethod? ma;
			PropertyDef? pa;
			EventDef? ea;

			if ((ta = a as IType) is not null)
				result = GetHashCode(ta);
			else if ((fa = a as IField) is not null)
				result = GetHashCode(fa);
			else if ((ma = a as IMethod) is not null)
				result = GetHashCode(ma);
			else if ((pa = a as PropertyDef) is not null)
				result = GetHashCode(pa);
			else if ((ea = a as EventDef) is not null)
				result = GetHashCode(ea);
			else
				result = 0;     // Should never be reached

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(ITypeDefOrRef? a, ITypeDefOrRef? b) => Equals((IType?)a, (IType?)b);

		/// <summary>
		/// Gets the hash code of a type
		/// </summary>
		/// <param name="a">The type</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(ITypeDefOrRef? a) => GetHashCode((IType?)a);

		// true if it's the invalid type reference or the invalid type
		static bool IsInvalidType(IType type) => type is InvalidTypeDefOrRef || (type is TypeSig sig && sig.IsInvalid);

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(IType? a, IType? b) {
			// In strict mode, identical sigs must still be compared since they can change the 'type equivalence forbidden' state
			if (a == b && (a is null || !typeEquivalenceStrict))
				return true;
			if (a is null || b is null)
				return false;
			// The invalid type reference and the invalid type are only equal to each other, like null
			bool invalidA = IsInvalidType(a), invalidB = IsInvalidType(b);
			if (invalidA || invalidB)
				return invalidA && invalidB;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			TypeDef? tda, tdb;
			TypeRef? tra, trb;
			TypeSpec? tsa, tsb;
			TypeSig? sa, sb;
			ExportedType? eta, etb;

			if ((tda = a as TypeDef) is not null & (tdb = b as TypeDef) is not null)
				result = Equals(tda, tdb);
			else if ((tra = a as TypeRef) is not null & (trb = b as TypeRef) is not null)
				result = Equals(tra, trb);
			else if ((tsa = a as TypeSpec) is not null & (tsb = b as TypeSpec) is not null)
				result = Equals(tsa, tsb);
			else if ((sa = a as TypeSig) is not null & (sb = b as TypeSig) is not null)
				result = Equals(sa, sb);
			else if ((eta = a as ExportedType) is not null & (etb = b as ExportedType) is not null)
				result = Equals(eta, etb);
			else if (tda is not null && trb is not null)
				result = Equals(tda, trb);      // TypeDef vs TypeRef
			else if (tra is not null && tdb is not null)
				result = Equals(tdb, tra);      // TypeDef vs TypeRef
			else if (tda is not null && tsb is not null)
				result = Equals(tda, tsb);      // TypeDef vs TypeSpec
			else if (tsa is not null && tdb is not null)
				result = Equals(tdb, tsa);      // TypeDef vs TypeSpec
			else if (tda is not null && sb is not null)
				result = Equals(tda, sb);       // TypeDef vs TypeSig
			else if (sa is not null && tdb is not null)
				result = Equals(tdb, sa);       // TypeDef vs TypeSig
			else if (tda is not null && etb is not null)
				result = Equals(tda, etb);      // TypeDef vs ExportedType
			else if (eta is not null && tdb is not null)
				result = Equals(tdb, eta);      // TypeDef vs ExportedType
			else if (tra is not null && tsb is not null)
				result = Equals(tra, tsb);      // TypeRef vs TypeSpec
			else if (tsa is not null && trb is not null)
				result = Equals(trb, tsa);      // TypeRef vs TypeSpec
			else if (tra is not null && sb is not null)
				result = Equals(tra, sb);       // TypeRef vs TypeSig
			else if (sa is not null && trb is not null)
				result = Equals(trb, sa);       // TypeRef vs TypeSig
			else if (tra is not null && etb is not null)
				result = Equals(tra, etb);      // TypeRef vs ExportedType
			else if (eta is not null && trb is not null)
				result = Equals(trb, eta);      // TypeRef vs ExportedType
			else if (tsa is not null && sb is not null)
				result = Equals(tsa, sb);       // TypeSpec vs TypeSig
			else if (sa is not null && tsb is not null)
				result = Equals(tsb, sa);       // TypeSpec vs TypeSig
			else if (tsa is not null && etb is not null)
				result = Equals(tsa, etb);      // TypeSpec vs ExportedType
			else if (eta is not null && tsb is not null)
				result = Equals(tsb, eta);      // TypeSpec vs ExportedType
			else if (sa is not null && etb is not null)
				result = Equals(sa, etb);       // TypeSig vs ExportedType
			else if (eta is not null && sb is not null)
				result = Equals(sb, eta);       // TypeSig vs ExportedType
			else
				result = false; // Should never be reached

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a type
		/// </summary>
		/// <param name="a">The type</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(IType? a) {
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;

			int hash;
			TypeDef? td;
			TypeRef? tr;
			TypeSpec? ts;
			TypeSig? sig;
			ExportedType? et;

			if ((td = a as TypeDef) is not null)
				hash = GetHashCode(td);
			else if ((tr = a as TypeRef) is not null)
				hash = GetHashCode(tr);
			else if ((ts = a as TypeSpec) is not null)
				hash = GetHashCode(ts);
			else if ((sig = a as TypeSig) is not null)
				hash = GetHashCode(sig);
			else if ((et = a as ExportedType) is not null)
				hash = GetHashCode(et);
			else
				hash = 0;   // Should never be reached

			recursionCounter.Decrement();
			return hash;
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeRef? a, TypeDef? b) => Equals(b, a);

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeDef? a, TypeRef? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			IModule? bMod;
			AssemblyRef? bAsm;
			TypeRef? dtb;

			if (!DontProjectWinMDRefs) {
				var tra = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a);
				b = WinMDHelpers.ToCLR(b.Module ?? sourceModule, b) ?? b;
				if (tra is not null) {
					result = Equals(tra, b);
					goto exit;
				}
			}

			var scope = GetResolutionScope(b);

			if (!Equals_TypeNames(a.Name, b.Name) || !Equals_TypeNamespaces(a.Namespace, b.Namespace))
				result = false;
			else if ((dtb = scope as TypeRef) is not null) {    // nested type
				bool oldUsedTypeEquivalence = usedTypeEquivalence;
				usedTypeEquivalence = false;
				result = Equals(a.DeclaringType, dtb);  // Compare enclosing types
				result = CheckNestedTypesEquivalent(result, oldUsedTypeEquivalence, a, b);
			}
			else if (a.DeclaringType is not null) {
				// a is nested, b isn't
				result = false;
			}
			else if (DontCompareTypeScope)
				result = true;
			else if ((bMod = scope as IModule) is not null) // 'b' is defined in the same assembly as 'a'
				result = Equals(a, bMod, b);
			else if ((bAsm = scope as AssemblyRef) is not null) {
				var aMod = a.Module;
				result = aMod is not null && Equals(aMod.Assembly, bAsm, b);
				if (!result) {
					if (!DontCheckTypeEquivalence) {
						var tdb = b.Resolve();
						result = TypeDefScopeEquals(a, tdb);
					}
				}
			}
			else
				result = false;

			if (result && !TypeRefCanReferenceGlobalType && a.IsGlobalModuleType)
				result = false;
exit:;
			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(ExportedType? a, TypeDef? b) => Equals(b, a);

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeDef? a, ExportedType? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			ExportedType? dtb;
			FileDef? bFile;
			AssemblyRef? bAsm;
			if (!DontProjectWinMDRefs) {
				var tra = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a);
				b = WinMDHelpers.ToCLR(b.Module ?? sourceModule, b) ?? b;
				if (tra is not null) {
					result = Equals(tra, b);
					goto exit;
				}
			}

			var scope = b.Implementation;

			if (!Equals_TypeNames(a.Name, b.TypeName) || !Equals_TypeNamespaces(a.Namespace, b.TypeNamespace))
				result = false;
			else if ((dtb = scope as ExportedType) is not null) {   // nested type
				bool oldUsedTypeEquivalence = usedTypeEquivalence;
				usedTypeEquivalence = false;
				result = Equals(a.DeclaringType, dtb);  // Compare enclosing types
				result = CheckNestedTypesEquivalent(result, oldUsedTypeEquivalence, a, b);
			}
			else if (a.DeclaringType is not null) {
				result = false; // a is nested, b isn't
			}
			else if (DontCompareTypeScope)
				result = true;
			else {
				if ((bFile = scope as FileDef) is not null)
					result = Equals(a, bFile, b);
				else if ((bAsm = scope as AssemblyRef) is not null) {
					var aMod = a.Module;
					result = aMod is not null && Equals(aMod.Assembly, bAsm, b);
				}
				else
					result = false;
				if (!result && !DontCheckTypeEquivalence) {
					var tdb = b.Resolve();
					result = TypeDefScopeEquals(a, tdb);
				}
			}

			if (result && !TypeRefCanReferenceGlobalType && a.IsGlobalModuleType)
				result = false;
exit:;
			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeSpec? a, TypeDef? b) => Equals(b, a);

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeDef? a, TypeSpec? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			return Equals(a, b.TypeSig);
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeSig? a, TypeDef? b) => Equals(b, a);

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeDef? a, TypeSig? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;
			bool result;

			//*************************************************************
			// If this code gets updated, update GetHashCode(TypeSig),
			// Equals(TypeRef,TypeSig) and Equals(TypeSig,ExportedType) too
			//*************************************************************
			if (b is TypeDefOrRefSig b2)
				result = Equals(a, (IType?)b2.TypeDefOrRef);
			else if (b is ModifierSig or PinnedSig)
				result = Equals(a, b.Next);
			else
				result = false;

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeSpec? a, TypeRef? b) => Equals(b, a);

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeRef? a, TypeSpec? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			return Equals(a, b.TypeSig);
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(ExportedType? a, TypeRef? b) => Equals(b, a);

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeRef? a, ExportedType? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			if (!DontProjectWinMDRefs) {
				a = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a) ?? a;
				b = WinMDHelpers.ToCLR(b.Module ?? sourceModule, b) ?? b;
			}
			bool result = Equals_TypeNames(a.Name, b.TypeName) &&
					Equals_TypeNamespaces(a.Namespace, b.TypeNamespace) &&
					EqualsScope(a, b);

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeSig? a, TypeRef? b) => Equals(b, a);

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeRef? a, TypeSig? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;
			bool result;

			//*************************************************************
			// If this code gets updated, update GetHashCode(TypeSig),
			// Equals(TypeRef,TypeSig) and Equals(TypeSig,ExportedType) too
			//*************************************************************
			if (b is TypeDefOrRefSig b2)
				result = Equals(a, (IType?)b2.TypeDefOrRef);
			else if (b is ModifierSig or PinnedSig)
				result = Equals(a, b.Next);
			else
				result = false;

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeSig? a, TypeSpec? b) => Equals(b, a);

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeSpec? a, TypeSig? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			return Equals(a.TypeSig, b);
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(ExportedType? a, TypeSpec? b) => Equals(b, a);

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeSpec? a, ExportedType? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			return Equals(a.TypeSig, b);
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(ExportedType? a, TypeSig? b) => Equals(b, a);

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeSig? a, ExportedType? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;
			bool result;

			//*************************************************************
			// If this code gets updated, update GetHashCode(TypeSig),
			// Equals(TypeRef,TypeSig) and Equals(TypeSig,ExportedType) too
			//*************************************************************
			if (a is TypeDefOrRefSig a2)
				result = Equals(a2.TypeDefOrRef, b);
			else if (a is ModifierSig or PinnedSig)
				result = Equals(a.Next, b);
			else
				result = false;

			recursionCounter.Decrement();
			return result;
		}

		// Hashes a member's declaring type. The global type always uses GetHashCodeGlobalType()
		// so it matches members referenced via a ModuleRef or a null reflection declaring type.
		int GetHashCode_DeclaringType(TypeDef? a) {
			if (a is null || a.IsGlobalModuleType)
				return GetHashCodeGlobalType();
			return GetHashCode(a);
		}

		// Hashes the declaring type of a reflection member, see GetHashCode(IMemberRefParent)
		int GetHashCode_DeclaringType(Type? a) {
			// A global method's or field's (or property's or event's) reflection DeclaringType is null
			if (a is null)
				return GetHashCodeGlobalType();
			if (a.IsGenericType && !a.IsGenericTypeDefinition) {
				var args = a.GetGenericArguments();
				return unchecked(GetHashCode(a.GetGenericTypeDefinition()) + GetHashCode(args) - GetHashCode_OwnGenericParameters(args.Length));
			}
			return GetHashCode(a);
		}

		// The hash code of the generic arguments of a type instantiated with its own generic parameters (!0, !1, ...)
		static int GetHashCode_OwnGenericParameters(int count) {
			//************************************************************************
			// IMPORTANT: This code must match any other GetHashCode(IList<SOME_TYPE>)
			//************************************************************************
			uint hash = 0;
			for (int i = 0; i < count; i++) {
				hash = unchecked(hash + (uint)(HASHCODE_MAGIC_ET_VAR + i));
				hash = (hash << 13) | (hash >> 19);
			}
			return unchecked((int)hash);
		}

		// The hash code of a nested type includes its enclosing types. If it didn't, all nested types
		// with the same name (eg. compiler generated types) would get the same hash code.
		// All four methods must return the same value for the same enclosing type.
		int GetHashCode_EnclosingType(TypeDef? a) {
			if (!recursionCounter.Increment())
				return 0;
			int hash = GetHashCode(a);
			recursionCounter.Decrement();
			return unchecked(hash * HASHCODE_ENCLOSING_TYPE_MULTIPLIER);
		}

		int GetHashCode_EnclosingType(TypeRef? a) {
			if (!recursionCounter.Increment())
				return 0;
			int hash = GetHashCode(a);
			recursionCounter.Decrement();
			return unchecked(hash * HASHCODE_ENCLOSING_TYPE_MULTIPLIER);
		}

		int GetHashCode_EnclosingType(ExportedType? a) {
			if (!recursionCounter.Increment())
				return 0;
			int hash = GetHashCode(a);
			recursionCounter.Decrement();
			return unchecked(hash * HASHCODE_ENCLOSING_TYPE_MULTIPLIER);
		}

		int GetHashCode_EnclosingType(Type? a) {
			if (a is null || !recursionCounter.Increment())
				return 0;
			int hash = GetHashCode_TypeDef(a);
			recursionCounter.Decrement();
			return unchecked(hash * HASHCODE_ENCLOSING_TYPE_MULTIPLIER);
		}

		// A reflection type that is a module's global type (<Module>): the first TypeDef row, the CLR's
		// COR_GLOBAL_PARENT_TOKEN. Reflection doesn't return it from Module.GetTypes(), but it's the DeclaringType of a
		// type nested in it. In .NET, an array, pointer or byref type has token 0x02000000 and a generic parameter a
		// GenericParam token, but in Mono a byref type has its element type's token.
		static bool IsGlobalModuleType(Type t) {
			if (t.HasElementType)
				return false;
			if (t.TryGetMetadataToken(out int token))
				return token == 0x02000001;
			// NativeAOT has no metadata tokens: use the name (another type can have the name, but only if the
			// metadata is invalid)
			return t.DeclaringType is null && string.IsNullOrEmpty(t.Namespace) && t.Name == "<Module>";
		}

		static int GetHashCodeGlobalType() {
			// We don't always know the name+namespace of the global type, eg. when it's
			// referenced by a ModuleRef. Use the same hash for all global types.
			return HASHCODE_MAGIC_GLOBAL_TYPE;
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeRef? a, TypeRef? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			if (!DontProjectWinMDRefs) {
				a = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a) ?? a;
				b = WinMDHelpers.ToCLR(b.Module ?? sourceModule, b) ?? b;
			}
			bool result = Equals_TypeNames(a.Name, b.Name) &&
					Equals_TypeNamespaces(a.Namespace, b.Namespace) &&
					EqualsResolutionScope(a, b);

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a type
		/// </summary>
		/// <param name="a">The type</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(TypeRef? a) {
			// ************************************************************************************
			// IMPORTANT: This hash code must match the Type/TypeRef/TypeDef/ExportedType
			// hash code and GetHashCode_FnPtr_SystemIntPtr() method
			// ************************************************************************************

			// A null type isn't a type (like a null TypeDef, see GetHashCode(TypeDef))
			if (a is null)
				return 0;
			if (!DontProjectWinMDRefs)
				a = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a) ?? a;

			int hash;
			hash = GetHashCode_TypeName(a.Name);
			if (a.ResolutionScope is TypeRef enclosingType)
				hash = unchecked(hash + HASHCODE_MAGIC_NESTED_TYPE + GetHashCode_EnclosingType(enclosingType));
			else
				hash = unchecked(hash + GetHashCode_TypeNamespace(a.Namespace));
			return hash;
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(ExportedType? a, ExportedType? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			if (!DontProjectWinMDRefs) {
				a = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a) ?? a;
				b = WinMDHelpers.ToCLR(b.Module ?? sourceModule, b) ?? b;
			}
			bool result = Equals_TypeNames(a.TypeName, b.TypeName) &&
					Equals_TypeNamespaces(a.TypeNamespace, b.TypeNamespace) &&
					EqualsImplementation(a, b);

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a type
		/// </summary>
		/// <param name="a">The type</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(ExportedType? a) {
			// ************************************************************************************
			// IMPORTANT: This hash code must match the Type/TypeRef/TypeDef/ExportedType
			// hash code and GetHashCode_FnPtr_SystemIntPtr() method
			// ************************************************************************************

			// A null type isn't a type (like a null TypeDef, see GetHashCode(TypeDef))
			if (a is null)
				return 0;
			if (!DontProjectWinMDRefs)
				a = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a) ?? a;
			int hash;
			hash = GetHashCode_TypeName(a.TypeName);
			if (a.Implementation is ExportedType enclosingType)
				hash = unchecked(hash + HASHCODE_MAGIC_NESTED_TYPE + GetHashCode_EnclosingType(enclosingType));
			else
				hash = unchecked(hash + GetHashCode_TypeNamespace(a.TypeNamespace));
			return hash;
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeDef? a, TypeDef? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (ReferenceCompareForMemberDefsInSameModule && InSameModule(a, b))
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result;

			if (!DontProjectWinMDRefs) {
				var tra = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a);
				var trb = WinMDHelpers.ToCLR(b.Module ?? sourceModule, b);
				if (tra is not null || trb is not null) {
					result = Equals((IType?)tra ?? a, (IType?)trb ?? b);
					goto exit;
				}
			}
			result = Equals_TypeNames(a.Name, b.Name) &&
					Equals_TypeNamespaces(a.Namespace, b.Namespace) &&
					Equals(a.DeclaringType, b.DeclaringType) &&
					(DontCompareTypeScope || TypeDefScopeEquals(a, b)) &&
					// The global type has its own hash code (see GetHashCode(TypeDef)) and isn't equal to a
					// TypeRef/ExportedType with its name, so it's not equal to another type with its name either
					(TypeRefCanReferenceGlobalType || a.IsGlobalModuleType == b.IsGlobalModuleType);

exit:;
			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a type
		/// </summary>
		/// <param name="a">The type</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(TypeDef? a) {
			// ************************************************************************************
			// IMPORTANT: This hash code must match the Type/TypeRef/TypeDef/ExportedType
			// hash code and GetHashCode_FnPtr_SystemIntPtr() method
			// ************************************************************************************

			// A null type isn't a type (a null declaring type is the global type, see GetHashCode_DeclaringType(TypeDef))
			if (a is null)
				return 0;
			// If a TypeRef/ExportedType can reference the global type, the global type must
			// hash like a normal type since TypeRefs/ExportedTypes are hashed by name.
			if (a.IsGlobalModuleType && !TypeRefCanReferenceGlobalType)
				return GetHashCodeGlobalType();
			if (!DontProjectWinMDRefs) {
				var tra = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a);
				if (tra is not null)
					return GetHashCode(tra);
			}

			int hash;
			hash = GetHashCode_TypeName(a.Name);
			if (a.DeclaringType is TypeDef enclosingType)
				hash = unchecked(hash + HASHCODE_MAGIC_NESTED_TYPE + GetHashCode_EnclosingType(enclosingType));
			else
				hash = unchecked(hash + GetHashCode_TypeNamespace(a.Namespace));
			return hash;
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeSpec? a, TypeSpec? b) {
			// In strict mode, identical sigs must still be compared since they can change the 'type equivalence forbidden' state
			if (a == b && (a is null || !typeEquivalenceStrict))
				return true;
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result = Equals(a.TypeSig, b.TypeSig);

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a type
		/// </summary>
		/// <param name="a">The type</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(TypeSpec? a) {
			if (a is null)
				return 0;
			return GetHashCode(a.TypeSig);
		}

		/// <summary>
		/// Compares resolution scopes
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		bool EqualsResolutionScope(TypeRef? a, TypeRef? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			var ra = GetResolutionScope(a);
			var rb = GetResolutionScope(b);
			if (ra == rb)
				return true;
			if (ra is null || rb is null)
				return DontCompareTypeScope && ra is not TypeRef && rb is not TypeRef;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			TypeRef? ea, eb;
			IModule? ma, mb;
			AssemblyRef? aa, ab;
			ModuleDef? modDef;
			bool resolveCheck = true;

			// if one of them is a TypeRef, the other one must be too
			if ((ea = ra as TypeRef) is not null | (eb = rb as TypeRef) is not null) {
				bool oldUsedTypeEquivalence = usedTypeEquivalence;
				usedTypeEquivalence = false;
				result = Equals(ea, eb);
				result = CheckNestedTypesEquivalent(result, oldUsedTypeEquivalence, a, b);
				resolveCheck = false;
			}
			else if (DontCompareTypeScope)
				result = true;
			// only compare if both are modules
			else if ((ma = ra as IModule) is not null & (mb = rb as IModule) is not null)
				result = Equals(a, ma, b, mb);
			// only compare if both are assemblies
			else if ((aa = ra as AssemblyRef) is not null & (ab = rb as AssemblyRef) is not null)
				result = Equals(aa, a, ab, b);
			else if (aa is not null && rb is ModuleRef) {
				var bMod = b.Module;
				result = bMod is not null && Equals(bMod.Assembly, b, aa, a);
			}
			else if (ab is not null && ra is ModuleRef) {
				var aMod = a.Module;
				result = aMod is not null && Equals(aMod.Assembly, a, ab, b);
			}
			else if (aa is not null && (modDef = rb as ModuleDef) is not null)
				result = Equals(modDef.Assembly, aa, a);
			else if (ab is not null && (modDef = ra as ModuleDef) is not null)
				result = Equals(modDef.Assembly, ab, b);
			else {
				result = false;
				resolveCheck = false;
			}
			if (!result && resolveCheck) {
				if (!DontCheckTypeEquivalence) {
					var td1 = a.Resolve();
					var td2 = b.Resolve();
					if (td1 is not null && td2 is not null)
						result = TypeDefScopeEquals(td1, td2);
				}
			}

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares implementation
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		bool EqualsImplementation(ExportedType? a, ExportedType? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			var ia = a.Implementation;
			var ib = b.Implementation;
			if (ia == ib)
				return true;
			if (ia is null || ib is null)
				return DontCompareTypeScope && ia is not ExportedType && ib is not ExportedType;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			ExportedType? ea, eb;
			FileDef? fa, fb;
			AssemblyRef? aa, ab;
			bool checkResolve = true;

			// if one of them is an ExportedType, the other one must be too
			if ((ea = ia as ExportedType) is not null | (eb = ib as ExportedType) is not null) {
				bool oldUsedTypeEquivalence = usedTypeEquivalence;
				usedTypeEquivalence = false;
				result = Equals(ea, eb);
				result = CheckNestedTypesEquivalent(result, oldUsedTypeEquivalence, a, b);
				checkResolve = false;
			}
			else if (DontCompareTypeScope)
				result = true;
			// only compare if both are files
			else if ((fa = ia as FileDef) is not null & (fb = ib as FileDef) is not null)
				result = Equals(fa, fb);
			// only compare if both are assemblies
			else if ((aa = ia as AssemblyRef) is not null & (ab = ib as AssemblyRef) is not null)
				result = Equals(aa, a, ab, b);
			else if (fa is not null && ab is not null)
				result = Equals(a.DefinitionAssembly, ab, b);
			else if (fb is not null && aa is not null)
				result = Equals(b.DefinitionAssembly, aa, a);
			else {
				result = false;
				checkResolve = false;
			}
			if (!result && checkResolve && !DontCheckTypeEquivalence) {
				var td1 = a.Resolve();
				var td2 = b.Resolve();
				if (td1 is not null && td2 is not null)
					result = TypeDefScopeEquals(td1, td2);
			}

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares resolution scope and implementation
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		bool EqualsScope(TypeRef? a, ExportedType? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			var ra = GetResolutionScope(a);
			var ib = b.Implementation;
			if (ra == ib)
				return true;
			if (ra is null || ib is null)
				return DontCompareTypeScope && ra is not TypeRef && ib is not ExportedType;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			TypeRef? ea;
			ExportedType? eb;
			IModule? ma;
			FileDef? fb;
			AssemblyRef? aa, ab;
			bool checkResolve = true;

			// If one is a nested type, the other one must be too
			if ((ea = ra as TypeRef) is not null | (eb = ib as ExportedType) is not null) {
				bool oldUsedTypeEquivalence = usedTypeEquivalence;
				usedTypeEquivalence = false;
				result = Equals(ea, eb);
				result = CheckNestedTypesEquivalent(result, oldUsedTypeEquivalence, a, b);
				checkResolve = false;
			}
			else if (DontCompareTypeScope)
				result = true;
			else if ((ma = ra as IModule) is not null & (fb = ib as FileDef) is not null)
				result = Equals(a, ma, b, fb);
			else if ((aa = ra as AssemblyRef) is not null & (ab = ib as AssemblyRef) is not null)
				result = Equals(aa, a, ab, b);
			else if (ma is not null && ab is not null)
				result = Equals(a.DefinitionAssembly, ab, b);
			else if (fb is not null && aa is not null)
				result = Equals(b.DefinitionAssembly, aa, a);
			else {
				checkResolve = false;
				result = false;
			}
			if (!result && checkResolve && !DontCheckTypeEquivalence) {
				var td1 = a.Resolve();
				var td2 = b.Resolve();
				if (td1 is not null && td2 is not null)
					result = TypeDefScopeEquals(td1, td2);
			}

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares files
		/// </summary>
		/// <param name="a">File #1</param>
		/// <param name="b">File #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		static bool Equals(FileDef? a, FileDef? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;

			return UTF8String.CaseInsensitiveEquals(a.Name, b.Name);
		}

		/// <summary>
		/// Compares a module with a file
		/// </summary>
		/// <param name="a">Module</param>
		/// <param name="b">File</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		static bool Equals(IModule? a, FileDef? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;

			return StringComparer.OrdinalIgnoreCase.Equals(GetFileName(a), UTF8String.ToSystemStringOrEmpty(b.Name));
		}

		// A ModuleRef's name is a file name. A ModuleDef's name is the name in its metadata which can differ
		// from its file name, eg. if the file was renamed.
		static string GetFileName(IModule a) =>
			a is ModuleDef mod ? mod.GetFileName() : UTF8String.ToSystemStringOrEmpty(a.Name);

		// The name that module refs use for a module: the file name, or the name in the manifest module's metadata
		static string GetModuleRefName(IModule a) =>
			a is ModuleDef mod ? mod.GetModuleRefName() : UTF8String.ToSystemStringOrEmpty(a.Name);

		/// <summary>
		/// Compares modules
		/// </summary>
		/// <param name="a">Module #1</param>
		/// <param name="b">Module #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		internal readonly bool Equals(IModule? a, IModule? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (!MscorlibIsNotSpecial && IsCorLib(a) && IsCorLib(b))
				return true;

			// A module and a module ref: compare the module ref's name with the name that module refs use for the module
			if ((a is ModuleRef) != (b is ModuleRef))
				return StringComparer.OrdinalIgnoreCase.Equals(GetModuleRefName(a), GetModuleRefName(b));
			return UTF8String.CaseInsensitiveEquals(a.Name, b.Name);
		}

		static bool IsCorLib(ModuleDef? a) => a is not null && a.IsManifestModule && a.Assembly.IsCorLib();

		static bool IsCorLib(IModule? a) {
			var mod = a as ModuleDef;
			return mod is not null && mod.IsManifestModule && mod.Assembly.IsCorLib();
		}

		static bool IsCorLib(Module? a) => a is not null && a.Assembly.ManifestModule == a && a.Assembly.IsCoreLibrary();
		static bool IsCorLib(IAssembly? a) => a.IsCorLib();
		static bool IsCorLib(Assembly? a) => a.IsCoreLibrary();

		/// <summary>
		/// Compares modules
		/// </summary>
		/// <param name="a">Module #1</param>
		/// <param name="b">Module #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		bool Equals(ModuleDef? a, ModuleDef? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (!MscorlibIsNotSpecial && IsCorLib(a) && IsCorLib(b))
				return true;
			if (!recursionCounter.Increment())
				return false;

			bool result = Equals((IModule?)a, (IModule?)b) && Equals(a.Assembly, b.Assembly);

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares assemblies
		/// </summary>
		/// <param name="a">Assembly #1</param>
		/// <param name="b">Assembly #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		bool Equals(IAssembly? a, IAssembly? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (!MscorlibIsNotSpecial && IsCorLib(a) && IsCorLib(b))
				return true;
			if (!recursionCounter.Increment())
				return false;

			bool result = UTF8String.CaseInsensitiveEquals(a.Name, b.Name) &&
				(!CompareAssemblyPublicKeyToken || PublicKeyBase.TokenEquals(a.PublicKeyOrToken, b.PublicKeyOrToken)) &&
				(!CompareAssemblyVersion || Utils.Equals(a.Version, b.Version)) &&
				(!CompareAssemblyLocale || LocaleUtils.Equals(a.Culture, b.Culture));

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeSig? a, TypeSig? b) {
			if (inTypeSigElement)
				return EqualsCore(a, b);

			// This is a new TypeSig element (eg. a param or field type). The CLR doesn't allow type
			// equivalence after it has seen a function pointer or a generic instance type (except
			// generic args of interfaces) in the same element (see coreclr's CompareElementType()).
			// This is rare so only emulate it (which resolves generic types) if type equivalence was used
			// after a function pointer or generic instance type.
			inTypeSigElement = true;
			typeEquivalenceMaybeForbidden = false;
			needStrictTypeEquivalence = false;
			bool result = EqualsCore(a, b);
			if (result && needStrictTypeEquivalence) {
				typeEquivalenceStrict = true;
				typeEquivalenceForbidden = false;
				result = EqualsCore(a, b);
				typeEquivalenceStrict = false;
				typeEquivalenceForbidden = false;
			}
			typeEquivalenceMaybeForbidden = false;
			needStrictTypeEquivalence = false;
			inTypeSigElement = false;
			return result;
		}

		bool ModifierTypeEquals(ITypeDefOrRef? a, ITypeDefOrRef? b) {
			if (a is not TypeSpec tsa || b is not TypeSpec tsb)
				return Equals((IType?)a, (IType?)b);
			if (!isComparingModifier) {
				isComparingModifier = true;
				bool isEqual = Equals((IType)tsa, (IType)tsb);
				isComparingModifier = false;
				equalModifiers = null;
				return isEqual;
			}

			var key = new ModifierPair(tsa, tsb, options, stateFlags);
			if (equalModifiers is not null && equalModifiers.TryGetValue(key, out var newStateFlags)) {
				stateFlags = newStateFlags;
				return true;
			}
			bool result = Equals((IType)tsa, (IType)tsb);
			if (result)
				(equalModifiers ??= [])[key] = stateFlags;
			return result;
		}

		/// <summary>
		/// Compares two function pointer calling conventions. With <see cref="SigComparerOptions.IgnoreModifiers"/>,
		/// C/StdCall/ThisCall/FastCall are treated as <see cref="CallingConvention.Unmanaged"/> since the specific
		/// unmanaged calling convention can also be encoded as <c>modopt(CallConvXXX)</c> modifiers on the
		/// return type, which are ignored (same as the CLR's NormalizeFnPtrCallingConvention()).
		/// </summary>
		readonly bool FnPtrCallingConventionEquals(CallingConvention a, CallingConvention b) {
			if (a == b)
				return true;
			if (!IgnoreModifiers)
				return false;
			return NormalizeFnPtrCallingConvention(a) == NormalizeFnPtrCallingConvention(b);
		}

		static CallingConvention NormalizeFnPtrCallingConvention(CallingConvention cc) => (cc & CallingConvention.Mask) switch {
			CallingConvention.C or CallingConvention.StdCall or CallingConvention.ThisCall or CallingConvention.FastCall
				=> (cc & ~CallingConvention.Mask) | CallingConvention.Unmanaged,
			_ => cc,
		};

		bool EqualsCore(TypeSig? a, TypeSig? b) {
			if (IgnoreModifiers) {
				a = a.RemoveModifiers();
				b = b.RemoveModifiers();
			}
			// In strict mode, identical sigs must still be compared since they can change the 'type equivalence forbidden' state
			// The invalid type is only equal to itself, like null
			if (a == b && (a is null || a.IsInvalid || !typeEquivalenceStrict))
				return true;
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;
			bool result;

			if (!DontProjectWinMDRefs) {
				a = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a) ?? a;
				b = WinMDHelpers.ToCLR(b.Module ?? sourceModule, b) ?? b;
			}

			if (a.ElementType != b.ElementType) {
				// Signatures must be identical. It's possible to have a U4 in a sig (short form
				// of System.UInt32), or a ValueType + System.UInt32 TypeRef (long form), but these
				// should not match in a sig (also the long form is invalid).
				result = false;
			}
			else {
				switch (a.ElementType) {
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
					result = true;
					break;

				case ElementType.Ptr:
				case ElementType.ByRef:
				case ElementType.SZArray:
				case ElementType.Pinned:
					result = Equals(a.Next, b.Next);
					break;

				case ElementType.Array:
					ArraySig ara = (ArraySig)a, arb = (ArraySig)b;
					result = ara.Rank == arb.Rank &&
							(IgnoreMultiDimensionalArrayLowerBoundsAndSizes ||
							(Equals(ara.Sizes, arb.Sizes) &&
							Equals(ara.LowerBounds, arb.LowerBounds))) &&
							Equals(a.Next, b.Next);
					break;

				case ElementType.ValueType:
				case ElementType.Class:
					if (RawSignatureCompare)
						result = TokenEquals(((ClassOrValueTypeSig)a).TypeDefOrRef, ((ClassOrValueTypeSig)b).TypeDefOrRef);
					else
						result = Equals((IType?)((ClassOrValueTypeSig)a).TypeDefOrRef, (IType?)((ClassOrValueTypeSig)b).TypeDefOrRef);
					break;

				case ElementType.Var:
				case ElementType.MVar:
					result = ((GenericSig)a).Number == ((GenericSig)b).Number;
					break;

				case ElementType.GenericInst:
					var gia = (GenericInstSig)a;
					var gib = (GenericInstSig)b;
					if (RawSignatureCompare) {
						var gt1 = gia.GenericType;
						var gt2 = gib.GenericType;
						result = TokenEquals(gt1?.TypeDefOrRef, gt2?.TypeDefOrRef) &&
								Equals(gia.GenericArguments, gib.GenericArguments);
					}
					else if (typeEquivalenceStrict) {
						// The CLR never allows type equivalence for the generic type, and only allows it for the
						// generic arguments if the generic type is an interface. The state isn't restored afterwards.
						bool entryForbidden = typeEquivalenceForbidden;
						typeEquivalenceForbidden = true;
						result = Equals(gia.GenericType, gib.GenericType);
						typeEquivalenceForbidden = entryForbidden || !IsInterface(gia.GenericType);
						result = result && Equals(gia.GenericArguments, gib.GenericArguments);
					}
					else {
						typeEquivalenceMaybeForbidden = true;
						result = Equals(gia.GenericType, gib.GenericType) &&
								Equals(gia.GenericArguments, gib.GenericArguments);
					}
					break;

				case ElementType.FnPtr:
					// The CLR compares the fnptr calling convention byte exactly (incl. bit 0x80), unless
					// modifiers are ignored, see FnPtrCallingConventionEquals()
					var fpa = ((FnPtrSig)a).MethodSig;
					var fpb = ((FnPtrSig)b).MethodSig;
					// The CLR doesn't allow type equivalence inside (and after) function pointers. The state isn't restored afterwards.
					if (typeEquivalenceStrict)
						typeEquivalenceForbidden = true;
					else
						typeEquivalenceMaybeForbidden = true;
					// The CLR always compares all fnptr params, incl. the ones after the sentinel, and the return
					// type (DontCompareReturnType only applies to the method/property sig being compared)
					var oldFnPtrOptions = ClearOptions(SigComparerOptions.DontCompareReturnType);
					if (fpa is MethodBaseSig mfpa && fpb is MethodBaseSig mfpb)
						result = Equals(mfpa, mfpb, isFnPtr: true);
					else if (fpa is null || fpb is null)
						result = fpa == fpb;
					else
						result = FnPtrCallingConventionEquals(fpa.GetCallingConvention(), fpb.GetCallingConvention()) && Equals(fpa, fpb);
					RestoreOptions(oldFnPtrOptions);
					break;

				case ElementType.CModReqd:
				case ElementType.CModOpt:
					if (RawSignatureCompare)
						result = TokenEquals(((ModifierSig)a).Modifier, ((ModifierSig)b).Modifier) &&
								Equals(a.Next, b.Next);
					else {
						var moda = ((ModifierSig)a).Modifier;
						// A TypeSpec modifier (eg. a generic instance) can forbid type equivalence in the rest of this
						// TypeSig element. Mark it here since the modifier compare returns early if moda == modb.
						if (!typeEquivalenceStrict && moda is TypeSpec)
							typeEquivalenceMaybeForbidden = true;
						result = ModifierTypeEquals(moda, ((ModifierSig)b).Modifier) &&
								Equals(a.Next, b.Next);
					}
					break;

				case ElementType.ValueArray:
					result = ((ValueArraySig)a).Size == ((ValueArraySig)b).Size && Equals(a.Next, b.Next);
					break;

				case ElementType.Module:
					result = ((ModuleSig)a).Index == ((ModuleSig)b).Index && Equals(a.Next, b.Next);
					break;

				case ElementType.VarZapSig:
					// It's never equal to a GenericVar/GenericMVar, also in the CLR. The CLR can't compare two of
					// them (bad image), dnlib says that they're equal if it's the same GenericParam row: the
					// same rid in the same module. The modules are compared like the scope of a type (eg. the same
					// file loaded twice is the same module), like Equals(TypeSig, Type) does.
					result = ((VarZapSig)a).GenericParamRid == ((VarZapSig)b).GenericParamRid &&
							(DontCompareTypeScope || Equals((IModule)((VarZapSig)a).OwnerModule, (IModule)((VarZapSig)b).OwnerModule));
					break;

				case ElementType.NativeValueTypeZapSig:
					result = Equals(a.Next, b.Next);
					break;

				case ElementType.End:
				case ElementType.R:
				case ElementType.Internal:
				case ElementType.CModInternal:
				default:
					result = false;
					break;
				}
			}

			recursionCounter.Decrement();
			return result;
		}

		static bool TokenEquals(ITypeDefOrRef? a, ITypeDefOrRef? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			// Like the CLR (CompareTypeTokens()), tokens are only comparable if they're from the same
			// module. A rid of 0 means the type hasn't been written to metadata yet so its token is
			// meaningless (all such types would share the same token).
			if (a.Rid == 0 || b.Rid == 0)
				return false;
			var module = a.Module;
			if (module is null || module != b.Module)
				return false;
			return a.MDToken == b.MDToken;
		}

		/// <summary>
		/// Gets the hash code of a type
		/// </summary>
		/// <param name="a">The type</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(TypeSig? a) => GetHashCode(a, true);

		int GetHashCode(TypeSig? a, bool substituteGenericParameters) {
			// ********************************************
			// IMPORTANT: This must match GetHashCode(Type)
			// ********************************************
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;
			int hash;

			if (substituteGenericParameters && genericArguments is not null) {
				var t = a;
				a = genericArguments.Resolve(a);
				substituteGenericParameters = t == a;
			}

			switch (a.ElementType) {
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
			case ElementType.ValueType:
			case ElementType.Class:
				// When comparing an ExportedType/TypeDef/TypeRef to a TypeDefOrRefSig/Class/ValueType,
				// the ET is ignored, so we must ignore it when calculating the hash.
				var tdr = ((TypeDefOrRefSig)a).TypeDefOrRef;
				// A TypeSpec's TypeSig is hashed in the same context: the generic vars of a generic arg aren't
				// replaced again (Equals(TypeSig, Type) doesn't replace them either)
				if (!substituteGenericParameters && tdr is TypeSpec tdrSpec)
					hash = GetHashCode(tdrSpec.TypeSig, false);
				else
					hash = GetHashCode((IType?)tdr);
				break;

			case ElementType.Sentinel:
				hash = HASHCODE_MAGIC_ET_SENTINEL;
				break;

			case ElementType.Ptr:
				hash = unchecked(HASHCODE_MAGIC_ET_PTR + GetHashCode(a.Next, substituteGenericParameters));
				break;

			case ElementType.ByRef:
				hash = unchecked(HASHCODE_MAGIC_ET_BYREF + GetHashCode(a.Next, substituteGenericParameters));
				break;

			case ElementType.SZArray:
				hash = unchecked(HASHCODE_MAGIC_ET_SZARRAY + GetHashCode(a.Next, substituteGenericParameters));
				break;

			case ElementType.CModReqd:
			case ElementType.CModOpt:
			case ElementType.Pinned:
				// When comparing an ExportedType/TypeDef/TypeRef to a ModifierSig/PinnedSig,
				// the ET is ignored, so we must ignore it when calculating the hash.
				hash = GetHashCode(a.Next, substituteGenericParameters);
				break;

			case ElementType.Array:
				// Don't include sizes and lower bounds since GetHashCode(Type) doesn't (and can't).
				// Also, if IgnoreMultiDimensionArrayLowerBoundsAndSizes is set, we shouldn't include them either.
				var ara = (ArraySig)a;
				hash = unchecked(HASHCODE_MAGIC_ET_ARRAY + (int)ara.Rank + GetHashCode(ara.Next, substituteGenericParameters));
				break;

			case ElementType.Var:
				hash = unchecked(HASHCODE_MAGIC_ET_VAR + (int)((GenericVar)a).Number);
				break;

			case ElementType.MVar:
				hash = unchecked(HASHCODE_MAGIC_ET_MVAR + (int)((GenericMVar)a).Number);
				break;

			case ElementType.GenericInst:
				var gia = (GenericInstSig)a;
				hash = HASHCODE_MAGIC_ET_GENERICINST;
				hash = unchecked(hash + GetHashCode(gia.GenericType, substituteGenericParameters));
				hash = unchecked(hash + GetHashCode(gia.GenericArguments, substituteGenericParameters));
				break;

			case ElementType.FnPtr:
				hash = GetHashCode_FnPtr_SystemIntPtr();
				break;

			case ElementType.ValueArray:
				hash = unchecked(HASHCODE_MAGIC_ET_VALUEARRAY + (int)((ValueArraySig)a).Size + GetHashCode(a.Next, substituteGenericParameters));
				break;

			case ElementType.Module:
				hash = unchecked(HASHCODE_MAGIC_ET_MODULE + (int)((ModuleSig)a).Index + GetHashCode(a.Next, substituteGenericParameters));
				break;

			case ElementType.VarZapSig:
				// It's the hash code of the generic parameter's System.Type (which it's equal to) if the generic
				// parameter is known
				if (((VarZapSig)a).GenericParam is GenericParam zapGenericParam)
					hash = unchecked((zapGenericParam.Owner is MethodDef ? HASHCODE_MAGIC_ET_MVAR : HASHCODE_MAGIC_ET_VAR) + zapGenericParam.Number);
				else
					hash = unchecked(HASHCODE_MAGIC_ET_VARZAPSIG + (int)((VarZapSig)a).GenericParamRid);
				break;

			case ElementType.NativeValueTypeZapSig:
				hash = unchecked(HASHCODE_MAGIC_ET_NATIVEVALUETYPEZAPSIG + GetHashCode(a.Next, substituteGenericParameters));
				break;

			case ElementType.CanonZapSig:
				// The hash code of the System.Type System.__Canon (which it's equal to), see GetHashCode_TypeDef(Type)
				hash = unchecked(GetHashCode_TypeName("__Canon") + GetHashCode_TypeNamespace("System"));
				break;

			case ElementType.End:
			case ElementType.R:
			case ElementType.Internal:
			case ElementType.CModInternal:
			default:
				hash = 0;
				break;
			}

			recursionCounter.Decrement();
			return hash;
		}

		/// <summary>
		/// Compares type lists
		/// </summary>
		/// <param name="a">Type list #1</param>
		/// <param name="b">Type list #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(IList<TypeSig>? a, IList<TypeSig>? b) {
			// In strict mode, identical sigs must still be compared since they can change the 'type equivalence forbidden' state
			if (a == b && (a is null || !typeEquivalenceStrict))
				return true;
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;
			bool result;

			if (a.Count != b.Count)
				result = false;
			else {
				int i;
				for (i = 0; i < a.Count; i++) {
					if (!Equals(a[i], b[i]))
						break;
				}
				result = i == a.Count;
			}

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a type list
		/// </summary>
		/// <param name="a">The type list</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(IList<TypeSig>? a) => GetHashCode(a, true);

		int GetHashCode(IList<TypeSig>? a, bool substituteGenericParameters) {
			//************************************************************************
			// IMPORTANT: This code must match any other GetHashCode(IList<SOME_TYPE>)
			//************************************************************************
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;
			uint hash = 0;
			for (int i = 0; i < a.Count; i++) {
				hash = unchecked(hash + (uint)GetHashCode(a[i], substituteGenericParameters));
				hash = (hash << 13) | (hash >> 19);
			}
			recursionCounter.Decrement();
			return unchecked((int)hash);
		}

		static bool Equals(IList<uint>? a, IList<uint>? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (a.Count != b.Count)
				return false;
			for (int i = 0; i < a.Count; i++) {
				if (a[i] != b[i])
					return false;
			}
			return true;
		}

		static bool Equals(IList<int>? a, IList<int>? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (a.Count != b.Count)
				return false;
			for (int i = 0; i < a.Count; i++) {
				if (a[i] != b[i])
					return false;
			}
			return true;
		}

		/// <summary>
		/// Compares signatures
		/// </summary>
		/// <param name="a">Sig #1</param>
		/// <param name="b">Sig #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(CallingConventionSig? a, CallingConventionSig? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			// An invalid signature is only equal to another invalid signature, like null
			if (a.IsInvalid || b.IsInvalid)
				return a.IsInvalid && b.IsInvalid;
			if (!recursionCounter.Increment())
				return false;
			bool result;

			if (!EqualsIgnoreReservedByCLR(a.GetCallingConvention(), b.GetCallingConvention()))
				result = false;
			else {
				switch (a.GetCallingConvention() & CallingConvention.Mask) {
				case CallingConvention.Default:
				case CallingConvention.C:
				case CallingConvention.StdCall:
				case CallingConvention.ThisCall:
				case CallingConvention.FastCall:
				case CallingConvention.VarArg:
				case CallingConvention.Property:
				case CallingConvention.NativeVarArg:
				case CallingConvention.Unmanaged:
				case CallingConvention.Async:
					MethodBaseSig? ma = a as MethodBaseSig, mb = b as MethodBaseSig;
					result = ma is not null && mb is not null && Equals(ma, mb);
					break;

				// The reader creates a PropertySig whatever the calling convention is (except Field): such a sig is
				// compared like it is by Equals(MethodBaseSig, MethodBaseSig)
				case CallingConvention.Field:
					FieldSig? fa = a as FieldSig, fb = b as FieldSig;
					result = fa is not null && fb is not null ? Equals(fa, fb) : MethodBaseSigsEquals(a, b);
					break;

				case CallingConvention.LocalSig:
					LocalSig? la = a as LocalSig, lb = b as LocalSig;
					result = la is not null && lb is not null ? Equals(la, lb) : MethodBaseSigsEquals(a, b);
					break;

				case CallingConvention.GenericInst:
					GenericInstMethodSig? ga = a as GenericInstMethodSig, gb = b as GenericInstMethodSig;
					result = ga is not null && gb is not null ? Equals(ga, gb) : MethodBaseSigsEquals(a, b);
					break;

				// The calling conventions 0x0D-0x0F don't exist. Like the CLR (MetaSig::CompareMethodSigs() compares the
				// calling convention bytes and then the rest of the signatures), the sigs are still compared.
				default:
					result = MethodBaseSigsEquals(a, b);
					break;
				}
			}

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a sig
		/// </summary>
		/// <param name="a">The sig</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(CallingConventionSig? a) {
			// An invalid signature has the hash code of null
			if (a is null || a.IsInvalid)
				return 0;
			if (!recursionCounter.Increment())
				return 0;
			var hash = (a.GetCallingConvention() & CallingConvention.Mask) switch {
				CallingConvention.Default or CallingConvention.C or CallingConvention.StdCall or CallingConvention.ThisCall or
					CallingConvention.FastCall or CallingConvention.VarArg or CallingConvention.Property or CallingConvention.NativeVarArg or
					CallingConvention.Unmanaged or CallingConvention.Async => a is not MethodBaseSig ma ? 0 : GetHashCode(ma),
				// A PropertySig can have any calling convention (see Equals(CallingConventionSig, CallingConventionSig))
				CallingConvention.Field => a is FieldSig fa ? GetHashCode(fa) : a is MethodBaseSig fma ? GetHashCode(fma) : 0,
				CallingConvention.LocalSig => a is LocalSig la ? GetHashCode(la) : a is MethodBaseSig lma ? GetHashCode(lma) : 0,
				CallingConvention.GenericInst => a is GenericInstMethodSig ga ? GetHashCode(ga) : a is MethodBaseSig gma ? GetHashCode(gma) : 0,
				_ => a is MethodBaseSig uma ? GetHashCode(uma) : GetHashCode_CallingConvention(a),
			};
			recursionCounter.Decrement();
			return hash;
		}

		/// <summary>
		/// Compares method/property sigs
		/// </summary>
		/// <param name="a">Method/property #1</param>
		/// <param name="b">Method/property #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(MethodBaseSig? a, MethodBaseSig? b) => Equals(a, b, isFnPtr: false);

		bool MethodBaseSigsEquals(CallingConventionSig a, CallingConventionSig b) =>
			a is MethodBaseSig ma && b is MethodBaseSig mb && Equals(ma, mb);

		/// <param name="a">Method/property #1</param>
		/// <param name="b">Method/property #2</param>
		/// <param name="isFnPtr"><c>true</c> if they're function pointer sigs: the calling convention is
		/// compared like the CLR compares fnptr calling conventions and sentinel params are always compared</param>
		bool Equals(MethodBaseSig? a, MethodBaseSig? b, bool isFnPtr) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			// An invalid signature is only equal to another invalid signature, like null
			if (a.IsInvalid || b.IsInvalid)
				return a.IsInvalid && b.IsInvalid;
			if (!recursionCounter.Increment())
				return false;

			bool callConvEquals = isFnPtr ?
				FnPtrCallingConventionEquals(a.GetCallingConvention(), b.GetCallingConvention()) :
				EqualsIgnoreReservedByCLR(a.GetCallingConvention(), b.GetCallingConvention());
			bool result = callConvEquals &&
					(DontCompareReturnType || Equals(a.RetType, b.RetType)) &&
					Equals(a.Params, b.Params) &&
					(!a.Generic || a.GenParamCount == b.GenParamCount) &&
					((!isFnPtr && !CompareSentinelParams) || SentinelParamsEquals(a.ParamsAfterSentinel, b.ParamsAfterSentinel));

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a method/property sig
		/// </summary>
		/// <param name="a">The method/property sig</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(MethodBaseSig? a) {
			// An invalid signature has the hash code of null
			if (a is null || a.IsInvalid)
				return 0;
			if (!recursionCounter.Increment())
				return 0;
			int hash;

			hash = unchecked(GetHashCode_CallingConvention(a) +
					GetHashCode(a.Params));
			if (!DontCompareReturnType)
				hash = unchecked(hash + GetHashCode(a.RetType));
			if (a.Generic)
				hash = unchecked(hash + GetHashCode_ElementType_MVar(a.GenParamCount));
			if (CompareSentinelParams)
				hash = unchecked(hash + GetHashCode(a.ParamsAfterSentinel));

			recursionCounter.Decrement();
			return hash;
		}

		// null and empty are the same (no params after the sentinel). GetHashCode(IList<TypeSig>) returns 0 for both.
		bool SentinelParamsEquals(IList<TypeSig>? a, IList<TypeSig>? b) {
			if ((a is null || a.Count == 0) && (b is null || b.Count == 0))
				return true;
			return Equals(a, b);
		}

		// The CLR ignores bit 0x80 (CORINFO_CALLCONV_PARAMTYPE) when comparing method sigs (MetaSig::CompareMethodSigs)
		static bool EqualsIgnoreReservedByCLR(CallingConvention a, CallingConvention b) =>
			(a & ~CallingConvention.ReservedByCLR) == (b & ~CallingConvention.ReservedByCLR);

		static int GetHashCode_CallingConvention(CallingConventionSig a) => GetHashCode(a.GetCallingConvention());

		static int GetHashCode(CallingConvention a) {
			//*******************************************************************
			// IMPORTANT: This hash must match the Reflection call conv hash code
			//*******************************************************************

			return (a & CallingConvention.Mask) switch {
				CallingConvention.Default or CallingConvention.C or CallingConvention.StdCall or CallingConvention.ThisCall or
					CallingConvention.FastCall or CallingConvention.VarArg or CallingConvention.Property or CallingConvention.GenericInst or
					CallingConvention.Unmanaged or CallingConvention.NativeVarArg or CallingConvention.Async or CallingConvention.Field
					=> (int)(a & (CallingConvention.Generic | CallingConvention.HasThis | CallingConvention.ExplicitThis)),
				// Equals() ignores the bit that is reserved by the CLR
				_ => (int)(a & ~CallingConvention.ReservedByCLR),
			};
		}

		/// <summary>
		/// Compares field sigs
		/// </summary>
		/// <param name="a">Field sig #1</param>
		/// <param name="b">Field sig #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(FieldSig? a, FieldSig? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			// An invalid signature is only equal to another invalid signature, like null
			if (a.IsInvalid || b.IsInvalid)
				return a.IsInvalid && b.IsInvalid;
			if (!recursionCounter.Increment())
				return false;

			bool result = a.GetCallingConvention() == b.GetCallingConvention() && Equals(a.Type, b.Type);

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a field sig
		/// </summary>
		/// <param name="a">The field sig</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(FieldSig? a) {
			// An invalid signature has the hash code of null
			if (a is null || a.IsInvalid)
				return 0;
			if (!recursionCounter.Increment())
				return 0;
			int hash;

			hash = unchecked(GetHashCode_CallingConvention(a) + GetHashCode(a.Type));

			recursionCounter.Decrement();
			return hash;
		}

		/// <summary>
		/// Compares local sigs
		/// </summary>
		/// <param name="a">Local sig #1</param>
		/// <param name="b">Local sig #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(LocalSig? a, LocalSig? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			// An invalid signature is only equal to another invalid signature, like null
			if (a.IsInvalid || b.IsInvalid)
				return a.IsInvalid && b.IsInvalid;
			if (!recursionCounter.Increment())
				return false;

			bool result = a.GetCallingConvention() == b.GetCallingConvention() && Equals(a.Locals, b.Locals);

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a local sig
		/// </summary>
		/// <param name="a">The local sig</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(LocalSig? a) {
			// An invalid signature has the hash code of null
			if (a is null || a.IsInvalid)
				return 0;
			if (!recursionCounter.Increment())
				return 0;
			int hash;

			hash = unchecked(GetHashCode_CallingConvention(a) + GetHashCode(a.Locals));

			recursionCounter.Decrement();
			return hash;
		}

		/// <summary>
		/// Compares generic method instance sigs
		/// </summary>
		/// <param name="a">Generic inst method #1</param>
		/// <param name="b">Generic inst method #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(GenericInstMethodSig? a, GenericInstMethodSig? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			// An invalid signature is only equal to another invalid signature, like null
			if (a.IsInvalid || b.IsInvalid)
				return a.IsInvalid && b.IsInvalid;
			if (!recursionCounter.Increment())
				return false;

			bool result = a.GetCallingConvention() == b.GetCallingConvention() && Equals(a.GenericArguments, b.GenericArguments);

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a generic instance method sig
		/// </summary>
		/// <param name="a">The generic inst method sig</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(GenericInstMethodSig? a) {
			// An invalid signature has the hash code of null
			if (a is null || a.IsInvalid)
				return 0;
			if (!recursionCounter.Increment())
				return 0;
			int hash;

			hash = unchecked(GetHashCode_CallingConvention(a) + GetHashCode(a.GenericArguments));

			recursionCounter.Decrement();
			return hash;
		}

		/// <summary>
		/// Compares methods
		/// </summary>
		/// <param name="a">Method #1</param>
		/// <param name="b">Method #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(IMethod? a, IMethod? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			MethodDef? mda, mdb;
			MemberRef? mra, mrb;
			MethodSpec? msa, msb;

			if ((mda = a as MethodDef) is not null & (mdb = b as MethodDef) is not null)
				result = Equals(mda, mdb);
			else if ((mra = a as MemberRef) is not null & (mrb = b as MemberRef) is not null)
				result = Equals(mra, mrb);
			else if ((msa = a as MethodSpec) is not null && (msb = b as MethodSpec) is not null)
				result = Equals(msa, msb);
			else if (mda is not null && mrb is not null)
				result = Equals(mda, mrb);
			else if (mra is not null && mdb is not null)
				result = Equals(mdb, mra);
			else
				result = false;

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a method
		/// </summary>
		/// <param name="a">The method</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(IMethod? a) {
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;

			int hash;
			MethodDef? mda;
			MemberRef? mra;
			MethodSpec? msa;

			if ((mda = a as MethodDef) is not null)
				hash = GetHashCode(mda);
			else if ((mra = a as MemberRef) is not null)
				hash = GetHashCode(mra);
			else if ((msa = a as MethodSpec) is not null)
				hash = GetHashCode(msa);
			else
				hash = 0;

			recursionCounter.Decrement();
			return hash;
		}

		/// <summary>
		/// Compares methods
		/// </summary>
		/// <param name="a">Method #1</param>
		/// <param name="b">Method #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(MemberRef? a, MethodDef? b) => Equals(b, a);

		/// <summary>
		/// Compares methods
		/// </summary>
		/// <param name="a">Method #1</param>
		/// <param name="b">Method #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(MethodDef? a, MemberRef? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			if (!DontProjectWinMDRefs) {
				var mra = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a);
				b = WinMDHelpers.ToCLR(b.Module ?? sourceModule, b) ?? b;
				if (mra is not null) {
					result = Equals(mra, b);
					goto exit;
				}
			}
			result = (PrivateScopeMethodIsComparable || !a.IsPrivateScope) &&
					Equals_MethodFieldNames(a.Name, b.Name) &&
					Equals(a.MethodSig, b.Signature) &&
					(!CompareMethodFieldDeclaringType || Equals(a.DeclaringType, b.Class));

exit:;
			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares methods
		/// </summary>
		/// <param name="a">Method #1</param>
		/// <param name="b">Method #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(MethodDef? a, MethodDef? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (ReferenceCompareForMemberDefsInSameModule && InSameModule(a, b))
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			if (!DontProjectWinMDRefs) {
				var mra = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a);
				var mrb = WinMDHelpers.ToCLR(b.Module ?? sourceModule, b);
				if (mra is not null || mrb is not null) {
					result = Equals((IMethod?)mra ?? a, (IMethod?)mrb ?? b);
					goto exit;
				}
			}
			result = Equals_MethodFieldNames(a.Name, b.Name) &&
					Equals(a.MethodSig, b.MethodSig) &&
					(!CompareMethodFieldDeclaringType || Equals(a.DeclaringType, b.DeclaringType));

exit:;
			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a method
		/// </summary>
		/// <param name="a">The method</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(MethodDef? a) {
			// ***********************************************************************
			// IMPORTANT: This hash code must match the MemberRef/MethodBase hash code
			// ***********************************************************************
			if (a is null)
				return 0;
			if (!DontProjectWinMDRefs) {
				var mra = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a);
				if (mra is not null)
					return GetHashCode(mra);
			}

			if (!recursionCounter.Increment())
				return 0;

			int hash = unchecked(GetHashCode_MethodFieldName(a.Name) +
					GetHashCode(a.MethodSig));
			if (HashMethodFieldDeclaringType)
				hash = unchecked(hash + GetHashCode_DeclaringType(a.DeclaringType));

			recursionCounter.Decrement();
			return hash;
		}

		/// <summary>
		/// Compares <c>MemberRef</c>s
		/// </summary>
		/// <param name="a"><c>MemberRef</c> #1</param>
		/// <param name="b"><c>MemberRef</c> #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(MemberRef? a, MemberRef? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			if (!DontProjectWinMDRefs) {
				a = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a) ?? a;
				b = WinMDHelpers.ToCLR(b.Module ?? sourceModule, b) ?? b;
			}
			bool result = Equals_MethodFieldNames(a.Name, b.Name) &&
					Equals(a.Signature, b.Signature) &&
					(!CompareMethodFieldDeclaringType || Equals(a.Class, b.Class));

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a <c>MemberRef</c>
		/// </summary>
		/// <param name="a">The <c>MemberRef</c></param>
		/// <returns>The hash code</returns>
		public int GetHashCode(MemberRef? a) => GetHashCode(a, null);

		// methodArgs are the generic arguments of a MethodSpec. They're only used to substitute the
		// signature, not the declaring type (eg. the !!0 in G<!!0> is the caller's method generic
		// parameter, see Equals(MethodSpec, MethodBase)).
		int GetHashCode(MemberRef? a, IList<TypeSig>? methodArgs) {
			// ********************************************************************************
			// IMPORTANT: This hash code must match the MethodDef/FieldDef/MethodBase hash code
			// ********************************************************************************
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;

			if (!DontProjectWinMDRefs)
				a = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a) ?? a;

			int hash = GetHashCode_MethodFieldName(a.Name);
			if (methodArgs is not null) {
				InitializeGenericArguments();
				genericArguments.PushMethodArgs(methodArgs);
			}
			GenericInstSig? git;
			if (CompareMethodFieldDeclaringType && !DontSubstituteGenericParameters && (git = GetGenericInstanceType(a.Class)) is not null) {
				InitializeGenericArguments();
				genericArguments.PushTypeArgs(git.GenericArguments);
				hash = unchecked(hash + GetHashCode(a.Signature));
				genericArguments.PopTypeArgs();
			}
			else
				hash = unchecked(hash + GetHashCode(a.Signature));
			if (methodArgs is not null)
				genericArguments!.PopMethodArgs();
			if (HashMethodFieldDeclaringType)
				hash = unchecked(hash + GetHashCode(a.Class));

			recursionCounter.Decrement();
			return hash;
		}

		/// <summary>
		/// Compares <c>MethodSpec</c>s
		/// </summary>
		/// <param name="a"><c>MethodSpec</c> #1</param>
		/// <param name="b"><c>MethodSpec</c> #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(MethodSpec? a, MethodSpec? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result = Equals(a.Method, b.Method) && Equals(a.GenericInstMethodSig, b.GenericInstMethodSig);

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a <c>MethodSpec</c>
		/// </summary>
		/// <param name="a">The <c>MethodSpec</c></param>
		/// <returns>The hash code</returns>
		public int GetHashCode(MethodSpec? a) {
			// *************************************************************
			// IMPORTANT: This hash code must match the MethodBase hash code
			// *************************************************************
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;

			var methodArgs = a.GenericInstMethodSig?.GenericArguments;
			// See AreAllMethodGenericParameters()
			if (AreAllMethodGenericParameters(methodArgs))
				methodArgs = null;
			int hash;
			if (a.Method is MemberRef mr)
				hash = GetHashCode(mr, methodArgs);
			else {
				// A MethodDef's declaring type is a TypeDef, so it's not affected by the method args
				if (methodArgs is not null) {
					InitializeGenericArguments();
					genericArguments.PushMethodArgs(methodArgs);
				}
				hash = GetHashCode(a.Method);
				if (methodArgs is not null)
					genericArguments!.PopMethodArgs();
			}
			// Same context as Equals(MethodSpec, MethodSpec) and Equals(MethodSpec, MethodBase)
			if (methodArgs is not null)
				hash = unchecked(hash + GetHashCode(methodArgs));

			recursionCounter.Decrement();
			return hash;
		}

		// A MemberRef equals a MethodBase generic method instance if all its generic arguments are
		// method generic parameters (in any order), and such a MethodBase can also equal a MethodSpec,
		// so the generic arguments are only hashed (and only replace the generic parameters in the method's signature) if at
		// least one of them isn't a method generic parameter.
		// This must match AreAllMethodGenericParameters(IList<Type>): a TypeSig is a method generic parameter
		// here if Equals(TypeSig, Type) can be true for a Type that's a method generic parameter.
		readonly bool AreAllMethodGenericParameters(IList<TypeSig>? a) {
			if (a is null)
				return true;
			for (int i = 0; i < a.Count; i++) {
				if (!IsMethodGenericParameter(a[i]))
					return false;
			}
			return true;
		}

		readonly bool IsMethodGenericParameter(TypeSig? a) {
			bool resolve = genericArguments is not null;
			// The limit stops TypeSpec loops
			for (int i = 0; i < 100 && a is not null; i++) {
				// Same as Equals(TypeSig, Type): generic vars in a generic arg aren't replaced
				if (resolve) {
					var origA = a;
					a = genericArguments!.Resolve(a);
					resolve = a == origA;
				}
				switch (a.ElementType) {
				case ElementType.MVar:
					return true;
				case ElementType.VarZapSig:
					return ((VarZapSig)a).GenericParam?.Owner is MethodDef;
				case ElementType.Pinned:
				case ElementType.CModReqd:
				case ElementType.CModOpt:
					a = a.Next;
					break;
				default:
					// Equals(TypeSig, Type) compares a TypeSpec's TypeSig
					if (a is TypeDefOrRefSig tdrs && tdrs.TypeDefOrRef is TypeSpec ts) {
						a = ts.TypeSig;
						break;
					}
					return false;
				}
			}
			return false;
		}

		static bool AreAllMethodGenericParameters(Type[] a) {
			for (int i = 0; i < a.Length; i++) {
				if (a[i].GetElementType2() != ElementType.MVar)
					return false;
			}
			return true;
		}

		/// <summary>
		/// Compares <c>MemberRefParent</c>s
		/// </summary>
		/// <param name="a"><c>MemberRefParent</c> #1</param>
		/// <param name="b"><c>MemberRefParent</c> #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		bool Equals(IMemberRefParent? a, IMemberRefParent? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			ITypeDefOrRef? ita, itb;
			ModuleRef? moda, modb;
			MethodDef? ma, mb;
			TypeDef? td;

			if ((ita = a as ITypeDefOrRef) is not null && (itb = b as ITypeDefOrRef) is not null)
				result = Equals((IType?)ita, (IType?)itb);
			else if ((moda = a as ModuleRef) is not null & (modb = b as ModuleRef) is not null) {
				ModuleDef? omoda = moda!.Module, omodb = modb!.Module;
				result = Equals((IModule?)moda, (IModule?)modb) &&
						Equals(omoda?.Assembly, omodb?.Assembly);
			}
			else if ((ma = a as MethodDef) is not null && (mb = b as MethodDef) is not null)
				result = Equals(ma, mb);
			else if (modb is not null && (td = a as TypeDef) is not null)
				result = EqualsGlobal(td, modb);
			else if (moda is not null && (td = b as TypeDef) is not null)
				result = EqualsGlobal(td, moda);
			// A MethodDef parent (vararg call site) is the same as its declaring type, see
			// GetHashCode(IMemberRefParent) and Equals(IMemberRefParent, Type, Module)
			else if (a is MethodDef ma2)
				result = Equals((IMemberRefParent?)ma2.DeclaringType, b);
			else if (b is MethodDef mb2)
				result = Equals(a, (IMemberRefParent?)mb2.DeclaringType);
			else
				result = false;

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a <c>MemberRefParent</c>
		/// </summary>
		/// <param name="a">The <c>MemberRefParent</c></param>
		/// <returns>The hash code</returns>
		int GetHashCode(IMemberRefParent? a) {
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;

			int hash;
			ITypeDefOrRef? ita;
			MethodDef? ma;

			if (a is TypeDef td)
				hash = GetHashCode_DeclaringType(td);
			// A generic type instantiated with its own generic parameters (the code of a generic type uses its own members
			// like that) must have the hash code of the generic type: it's equal to the generic type definition, which is
			// the declaring type of the reflection member. See Equals(IMemberRefParent, Type, Module).
			else if (GetGenericInstanceType(a) is GenericInstSig gis)
				hash = unchecked(GetHashCode((IType?)gis.GenericType?.TypeDefOrRef) + GetHashCode(gis.GenericArguments) - GetHashCode_OwnGenericParameters(gis.GenericArguments.Count));
			else if ((ita = a as ITypeDefOrRef) is not null)
				hash = GetHashCode((IType?)ita);
			else if (a is ModuleRef)
				hash = GetHashCodeGlobalType();
			else if ((ma = a as MethodDef) is not null) {
				// Only use the declaring type so we get the same hash code when hashing a MethodBase.
				hash = GetHashCode_DeclaringType(ma.DeclaringType);
			}
			else
				hash = 0;

			recursionCounter.Decrement();
			return hash;
		}

		/// <summary>
		/// Compares fields
		/// </summary>
		/// <param name="a">Field #1</param>
		/// <param name="b">Field #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(IField? a, IField? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			FieldDef? fa, fb;
			MemberRef? ma, mb;

			if ((fa = a as FieldDef) is not null & (fb = b as FieldDef) is not null)
				result = Equals(fa, fb);
			else if ((ma = a as MemberRef) is not null & (mb = b as MemberRef) is not null)
				result = Equals(ma, mb);
			else if (fa is not null && mb is not null)
				result = Equals(fa, mb);
			else if (fb is not null && ma is not null)
				result = Equals(fb, ma);
			else
				result = false;

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a field
		/// </summary>
		/// <param name="a">The field</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(IField? a) {
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;

			int hash;
			FieldDef? fa;
			MemberRef? ma;

			if ((fa = a as FieldDef) is not null)
				hash = GetHashCode(fa);
			else if ((ma = a as MemberRef) is not null)
				hash = GetHashCode(ma);
			else
				hash = 0;

			recursionCounter.Decrement();
			return hash;
		}

		/// <summary>
		/// Compares fields
		/// </summary>
		/// <param name="a">Field #1</param>
		/// <param name="b">Field #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(MemberRef? a, FieldDef? b) => Equals(b, a);

		/// <summary>
		/// Compares fields
		/// </summary>
		/// <param name="a">Field #1</param>
		/// <param name="b">Field #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(FieldDef? a, MemberRef? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result = (PrivateScopeFieldIsComparable || !a.IsPrivateScope) &&
					Equals_MethodFieldNames(a.Name, b.Name) &&
					Equals(a.FieldSig, b.Signature) &&
					(!CompareMethodFieldDeclaringType || Equals(a.DeclaringType, b.Class));

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares fields
		/// </summary>
		/// <param name="a">Field #1</param>
		/// <param name="b">Field #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(FieldDef? a, FieldDef? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (ReferenceCompareForMemberDefsInSameModule && InSameModule(a, b))
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result = Equals_MethodFieldNames(a.Name, b.Name) &&
					Equals(a.FieldSig, b.FieldSig) &&
					(!CompareMethodFieldDeclaringType || Equals(a.DeclaringType, b.DeclaringType));

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a field
		/// </summary>
		/// <param name="a">The field</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(FieldDef? a) {
			// **********************************************************************
			// IMPORTANT: This hash code must match the MemberRef/FieldInfo hash code
			// **********************************************************************
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;

			int hash = unchecked(GetHashCode_MethodFieldName(a.Name) +
					GetHashCode(a.FieldSig));
			if (HashMethodFieldDeclaringType)
				hash = unchecked(hash + GetHashCode_DeclaringType(a.DeclaringType));

			recursionCounter.Decrement();
			return hash;
		}

		/// <summary>
		/// Compares properties
		/// </summary>
		/// <param name="a">Property #1</param>
		/// <param name="b">Property #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(PropertyDef? a, PropertyDef? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (ReferenceCompareForMemberDefsInSameModule && InSameModule(a, b))
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result = Equals_PropertyNames(a.Name, b.Name) &&
					Equals(a.PropertySig, b.PropertySig) &&
					(!ComparePropertyDeclaringType || Equals(a.DeclaringType, b.DeclaringType));

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a property
		/// </summary>
		/// <param name="a">The property</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(PropertyDef? a) {
			// ***************************************************************
			// IMPORTANT: This hash code must match the PropertyInfo hash code
			// ***************************************************************
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;

			var sig = a.PropertySig;
			int hash = GetHashCode_PropertyName(a.Name);
			// Equals() doesn't compare the property type if DontCompareReturnType is used
			if (!DontCompareReturnType)
				hash = unchecked(hash + GetHashCode(sig?.RetType));
			if (HashPropertyDeclaringType)
				hash = unchecked(hash + GetHashCode_DeclaringType(a.DeclaringType));

			recursionCounter.Decrement();
			return hash;
		}

		/// <summary>
		/// Compares events
		/// </summary>
		/// <param name="a">Event #1</param>
		/// <param name="b">Event #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(EventDef? a, EventDef? b) {
			if (a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (ReferenceCompareForMemberDefsInSameModule && InSameModule(a, b))
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result = Equals_EventNames(a.Name, b.Name) &&
					Equals((IType?)a.EventType, (IType?)b.EventType) &&
					(!CompareEventDeclaringType || Equals(a.DeclaringType, b.DeclaringType));

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of an event
		/// </summary>
		/// <param name="a">The event</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(EventDef? a) {
			// ************************************************************
			// IMPORTANT: This hash code must match the EventInfo hash code
			// ************************************************************
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;

			int hash = unchecked(GetHashCode_EventName(a.Name) +
					GetHashCode((IType?)a.EventType));
			if (HashEventDeclaringType)
				hash = unchecked(hash + GetHashCode_DeclaringType(a.DeclaringType));

			recursionCounter.Decrement();
			return hash;
		}

		// Compares a with b, and a must be the global type
		bool EqualsGlobal(TypeDef? a, ModuleRef? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result = a.IsGlobalModuleType &&
				Equals((IModule?)a.Module, (IModule?)b) &&
				Equals(a.DefinitionAssembly, GetAssembly(b.Module));

			recursionCounter.Decrement();
			return result;
		}

		static AssemblyDef? GetAssembly(ModuleDef? module) => module?.Assembly;

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(Type? a, IType? b) => Equals(b, a);

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(IType? a, Type? b) {
			// A null Type isn't a type (the null declaring type of a global member is compared by Equals_DeclaringType())
			if (a is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			TypeDef? td;
			TypeRef? tr;
			TypeSpec? ts;
			TypeSig? sig;
			ExportedType? et;

			if ((td = a as TypeDef) is not null)
				result = Equals(td, b);
			else if ((tr = a as TypeRef) is not null)
				result = Equals(tr, b);
			else if ((ts = a as TypeSpec) is not null)
				result = Equals(ts, b);
			else if ((sig = a as TypeSig) is not null)
				result = Equals(sig, b);
			else if ((et = a as ExportedType) is not null)
				result = Equals(et, b);
			else
				result = false;

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(Type? a, TypeDef? b) => Equals(b, a);

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeDef? a, Type? b) {
			// A null type isn't equal to any type. (The null DeclaringType of a reflection member is the global type, see
			// Equals_DeclaringType().)
			if (a is null || b is null)
				return false;
			// Modifiers are ignored, same as when comparing with a ModifierSig
			b = GetUnmodifiedType(b, out _);
			if (!recursionCounter.Increment())
				return false;

			bool result;

			if (!DontProjectWinMDRefs) {
				var tra = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a);
				if (tra is not null) {
					result = Equals(tra, b);
					goto exit;
				}
			}
			// Same check as Equals(TypeRef, Type): b can't be a generic instance or a generic parameter.
			// Their hash codes differ from a TypeDef's hash code.
			result = b.IsTypeDef() &&
					Equals_TypeNames(a.Name, ReflectionExtensions.Unescape(b.Name)) &&
					Equals_TypeNamespaces(a.Namespace, b) &&
					EnclosingTypeEquals(a.DeclaringType, b.DeclaringType) &&
					(DontCompareTypeScope || Equals(a.Module, b.Module));

exit:;
			recursionCounter.Decrement();
			return result;
		}

		bool EnclosingTypeEquals(TypeDef? a, Type? b) {
			// b is null doesn't mean that b is the global type
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			return Equals(a, b);
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(Type? a, TypeRef? b) => Equals(b, a);

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="b">Type #1</param>
		/// <param name="a">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeRef? a, Type? b) {
			// A null Type isn't a type (the null declaring type of a global member is compared by Equals_DeclaringType())
			if (a is null)
				return false;
			if (b is null)
				return false;   // Must use a ModuleRef to reference the global type, so always fail

			// Modifiers are ignored, same as when comparing with a ModifierSig
			b = GetUnmodifiedType(b, out _);
			if (!recursionCounter.Increment())
				return false;

			bool result;
			TypeRef? dta;
			IModule? aMod;
			AssemblyRef? aAsm;
			if (!DontProjectWinMDRefs)
				a = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a) ?? a;

			var scope = GetResolutionScope(a);

			if (!b.IsTypeDef())
				result = false;
			else if (!Equals_TypeNames(a.Name, ReflectionExtensions.Unescape(b.Name)) || !Equals_TypeNamespaces(a.Namespace, b))
				result = false;
			else if ((dta = scope as TypeRef) is not null)  // nested type
				result = Equals(dta, b.DeclaringType);  // Compare enclosing types
			else if (b.IsNested)
				result = false; // b is nested, a isn't
			else if (DontCompareTypeScope)
				result = true;
			else if ((aMod = scope as IModule) is not null) // 'a' is defined in the same assembly as 'b'
				result = Equals(b, aMod, a);
			else if ((aAsm = scope as AssemblyRef) is not null)
				result = Equals(b.Assembly, aAsm, a);
			else
				result = false;

			// Like a TypeRef and the global TypeDef (see Equals(TypeDef, TypeRef)), and the same hash code
			if (result && !TypeRefCanReferenceGlobalType && IsGlobalModuleType(b))
				result = false;

			recursionCounter.Decrement();
			return result;
		}

		readonly bool Equals_TypeNamespaces(UTF8String a, Type b) {
			if (b.IsNested)
				return true;
			return Equals_TypeNamespaces(a, b.GetNamespace2());
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(Type? a, TypeSpec? b) => Equals(b, a);

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeSpec? a, Type? b) {
			// A null Type isn't a type (the null declaring type of a global member is compared by Equals_DeclaringType())
			if (a is null)
				return false;
			if (b is null)
				return false;   // Must use a ModuleRef to reference the global type, so always fail
			return Equals(a.TypeSig, b);
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(Type? a, TypeSig? b) => Equals(b, a);

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(TypeSig? a, Type? b) {
			b = GetUnmodifiedType(b, out var modifiedB);
			if (modifiedB is null)
				return Equals(a, b, false);
			// Same as when comparing a field's type: compare the modifiers, then the unmodified type. A modified type is
			// created from a signature, see ReflectionExtensions.IsGenericInstTypeInSignature().
			if (!recursionCounter.Increment())
				return false;
			bool result = ModifiersEquals(a, modifiedB.GetRequiredCustomModifiers2(), modifiedB.GetOptionalCustomModifiers2(), out var a2) &&
				Equals(a2, b, b!.IsGenericTypeDefinition, modifiedB) &&
				InnerModifiersEqual(a2, modifiedB);
			recursionCounter.Decrement();
			return result;
		}

		// A .NET 8+ modified type (eg. from FieldInfo.GetModifiedFieldType()) doesn't support most members. Returns the
		// unmodified type and the modified type in modifiedB, or b and null if it's not a modified type.
		[return: NotNullIfNotNull(nameof(b))]
		static Type? GetUnmodifiedType(Type? b, out Type? modifiedB) {
			if (b is not null && b.IsModifiedType()) {
				modifiedB = b;
				return b.UnderlyingSystemType;
			}
			modifiedB = null;
			return b;
		}

		bool Equals(ITypeDefOrRef? a, Type? b, bool treatAsGenericInst) {
			if (a is TypeSpec ts)
				return Equals(ts.TypeSig, b, treatAsGenericInst);
			// Must match the hash code: a generic instance type isn't equal to its generic type definition
			return !treatAsGenericInst && Equals(a, b);
		}

		/// <summary>
		/// Checks whether it's FnPtr&amp;, FnPtr*, FnPtr[], or FnPtr[...]
		/// </summary>
		/// <param name="a">The type</param>
		static bool IsFnPtrElementType(Type a) {
			if (a is null || !a.HasElementType)
				return false;
			var et = a.GetElementType();
			if (et is null || et.HasElementType)
				return false;
			if (et != typeof(IntPtr))   // FnPtr is mapped to System.IntPtr
				return false;
			if (!a.FullName!.StartsWith("(fnptr)", StringComparison.Ordinal))
				return false;

			return true;
		}

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <param name="treatAsGenericInst"><c>true</c> if we should treat <paramref name="b"/>
		/// as a generic instance type</param>
		/// <param name="modifiedB">The .NET 8+ modified type of <paramref name="b"/> or <c>null</c>.
		/// It's only used to compare function pointer calling conventions and modifiers.</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		bool Equals(TypeSig? a, Type? b, bool treatAsGenericInst, Type? modifiedB = null) {
			// A null Type isn't a type (the null declaring type of a global member is compared by Equals_DeclaringType())
			if (a is null)
				return false;
			if (b is null)
				return false;   // Must use a ModuleRef to reference the global type, so always fail
			if (!recursionCounter.Increment())
				return false;
			bool result;

			// Like GetHashCode(TypeSig, bool): if a generic var is replaced with a generic arg, the generic vars in the generic arg
			// (eg. !0 in IEnumerator`1<KeyValuePair`2<!0,!1>>::get_Current()) are from another context so they aren't replaced.
			var oldGenericArguments = genericArguments;
			if (genericArguments is not null) {
				var origA = a;
				a = genericArguments.Resolve(a);
				if (a != origA) {
					genericArguments = null;
					// The member's sig has a generic param here so its modified type has no modifiers or calling convention
					// (and .NET 10 can return garbage modifiers, eg. Action`14<delegate*<ref int, ref int>[], ...>::Invoke()'s params)
					modifiedB = null;
				}
			}

			switch (a.ElementType) {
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
				result = Equals(((TypeDefOrRefSig)a).TypeDefOrRef, b, treatAsGenericInst);
				break;

			case ElementType.Ptr:
				if (!b.IsPointer)
					result = false;
				else if (IsFnPtrElementType(b)) {
					a = a.Next.RemoveModifiers();
					result = a is not null && a.ElementType == ElementType.FnPtr;
				}
				else
					result = SigPartEquals(a.Next, b.GetElementType(), modifiedB?.GetElementType());
				break;

			case ElementType.ByRef:
				if (!b.IsByRef)
					result = false;
				else if (IsFnPtrElementType(b)) {
					a = a.Next.RemoveModifiers();
					result = a is not null && a.ElementType == ElementType.FnPtr;
				}
				else
					result = SigPartEquals(a.Next, b.GetElementType(), modifiedB?.GetElementType());
				break;

			case ElementType.SZArray:
				if (!b.IsArray || !b.IsSZArray())
					result = false;
				else if (IsFnPtrElementType(b)) {
					a = a.Next.RemoveModifiers();
					result = a is not null && a.ElementType == ElementType.FnPtr;
				}
				else
					result = SigPartEquals(a.Next, b.GetElementType(), modifiedB?.GetElementType());
				break;

			case ElementType.Pinned:
				result = Equals(a.Next, b, treatAsGenericInst, modifiedB);
				break;

			case ElementType.Array:
				if (!b.IsArray || b.IsSZArray())
					result = false;
				else {
					var ara = (ArraySig)a;
					result = ara.Rank == (uint)b.GetArrayRank() &&
						(IsFnPtrElementType(b) ?
								(a = ara.Next.RemoveModifiers()) is not null && a.ElementType == ElementType.FnPtr :
								SigPartEquals(a.Next, b.GetElementType(), modifiedB?.GetElementType()));
				}
				break;

			case ElementType.ValueType:
			case ElementType.Class:
				result = Equals(((ClassOrValueTypeSig)a).TypeDefOrRef, b, treatAsGenericInst);
				break;

			case ElementType.Var:
				result = b.IsGenericParameter &&
						(uint)b.GenericParameterPosition == ((GenericSig)a).Number &&
						!b.IsGenericMethodParameter2();
				break;

			case ElementType.MVar:
				result = b.IsGenericParameter &&
						(uint)b.GenericParameterPosition == ((GenericSig)a).Number &&
						b.IsGenericMethodParameter2();
				break;

			case ElementType.GenericInst:
				if (!(b.IsGenericType && !b.IsGenericTypeDefinition) && !treatAsGenericInst) {
					result = false;
					break;
				}
				var gia = (GenericInstSig)a;
				result = Equals(gia.GenericType, b.GetGenericTypeDefinition(), false);
				var bGenArgs = b.GetGenericArguments();
				result = result && Equals(gia.GenericArguments, bGenArgs, modifiedB.GetModifiedGenericArguments(bGenArgs));
				break;

			case ElementType.CModReqd:
			case ElementType.CModOpt:
				result = Equals(a.Next, b, treatAsGenericInst, modifiedB);
				break;

			case ElementType.FnPtr:
				if (b.IsFunctionPointer2())
					result = Equals(((FnPtrSig)a).MethodSig, b, modifiedB);
				else {
					// Older runtimes (before .NET 8) map function pointers to System.IntPtr
					result = !ReflectionExtensions.SupportsFunctionPointerTypes && b == typeof(IntPtr);
				}
				break;

			// The types of the CLR's own signatures aren't the normal types when signatures are compared, but
			// the CLR loads the same type: the generic parameter itself (also if the owner is instantiated),
			// System.__Canon, and its native view of a type.
			case ElementType.VarZapSig:
				result = ((VarZapSig)a).GenericParam is not null &&
						b.IsGenericParameter &&
						b.TryGetMetadataToken(out int bToken) && bToken == (int)new MDToken(MD.Table.GenericParam, ((VarZapSig)a).GenericParamRid).Raw &&
						(DontCompareTypeScope || Equals(((VarZapSig)a).OwnerModule, b.Module));
				break;

			case ElementType.NativeValueTypeZapSig:
				result = b.IsNativeValueType2() && SigPartEquals(a.Next, b.GetElementType(), null);
				break;

			case ElementType.CanonZapSig:
				result = b.IsTypeDef() && !b.IsNested && b.Name == "__Canon" && b.Namespace == "System";
				break;

			case ElementType.Sentinel:
			case ElementType.ValueArray:
			case ElementType.Module:
			case ElementType.End:
			case ElementType.R:
			case ElementType.Internal:
			case ElementType.CModInternal:
			default:
				result = false;
				break;
			}

			genericArguments = oldGenericArguments;
			recursionCounter.Decrement();
			return result;
		}

		// Compares a type in a signature, eg. the type of a field or parameter, an element type or a generic argument
		bool SigPartEquals(TypeSig? a, Type? b, Type? modifiedB) {
			// The element type of a MetadataLoadContext's type can be a modified type
			b = GetUnmodifiedType(b, out var modifiedB2);
			return Equals(a, b, b.IsGenericInstTypeInSignature(), modifiedB ?? modifiedB2);
		}

		/// <summary>
		/// Compares a function pointer signature with a .NET 8+ function pointer type
		/// </summary>
		/// <param name="a">Function pointer method sig</param>
		/// <param name="b">Function pointer type</param>
		/// <param name="modifiedB">Modified type of <paramref name="b"/> or <c>null</c></param>
		bool Equals(MethodSig? a, Type b, Type? modifiedB) {
			// An invalid signature isn't equal to anything that exists, like null
			if (a is null || a.IsInvalid)
				return false;
			if (modifiedB is not null && !modifiedB.IsFunctionPointer2())
				modifiedB = null;
			// Reflection only tells us whether it's a managed or an unmanaged function pointer
			// unless it's a modified type.
			if (IsUnmanagedCallingConvention(a.CallingConvention) != b.IsUnmanagedFunctionPointer2())
				return false;
			// Reflection doesn't have the other calling convention bits (HasThis, ExplicitThis, Generic) and
			// it can't tell Default from VarArg so they're not compared.
			// With IgnoreModifiers, all unmanaged calling conventions are equal, see FnPtrCallingConventionEquals()
			var cc = ReflectionExtensions.GetFunctionPointerCallingConvention(b, modifiedB, out var ccAlt);
			if (cc is not null && !IgnoreModifiers) {
				var aCC = a.CallingConvention & CallingConvention.Mask;
				if (aCC != cc.Value && (ccAlt is null || aCC != ccAlt.Value))
					return false;
			}
			// The CLR ignores a sentinel in the signature of a function pointer (SigParser::SkipAnyVASentinel()):
			// the params after it are params of the function pointer type
			var aParams = a.Params;
			if (a.ParamsAfterSentinel is { Count: > 0 } aParamsAfterSentinel) {
				var allParams = new List<TypeSig>(aParams.Count + aParamsAfterSentinel.Count);
				allParams.AddRange(aParams);
				allParams.AddRange(aParamsAfterSentinel);
				aParams = allParams;
			}
			var bParams = b.GetFunctionPointerParameterTypes2();
			var modBParams = modifiedB?.GetFunctionPointerParameterTypes2();
			if (modBParams is not null && modBParams.Length != bParams.Length)
				modBParams = null;
			if (!FnPtrPartEquals(a.RetType, b.GetFunctionPointerReturnType2(), modBParams is null ? null : modifiedB!.GetFunctionPointerReturnType2()))
				return false;
			if (aParams.Count != bParams.Length)
				return false;
			for (int i = 0; i < bParams.Length; i++) {
				if (!FnPtrPartEquals(aParams[i], bParams[i], modBParams?[i]))
					return false;
			}
			return true;
		}

		bool FnPtrPartEquals(TypeSig? a, Type? b, Type? modifiedB) {
			if (modifiedB is null)
				return SigPartEquals(a, b, null);
			if (!modifiedB.CanReadInnerModifiers(isFnPtrPart: true))
				return SigPartEquals(a, b, modifiedB);
			return ModifiersEquals(a, modifiedB.GetRequiredCustomModifiers2(), modifiedB.GetOptionalCustomModifiers2(), out var a2) &&
				SigPartEquals(a2, b, modifiedB);
		}

		static bool IsUnmanagedCallingConvention(CallingConvention cc) => (cc & CallingConvention.Mask) switch {
			CallingConvention.C or CallingConvention.StdCall or CallingConvention.ThisCall or CallingConvention.FastCall or
				CallingConvention.Unmanaged => true,
			_ => false,
		};

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="a">Type #1</param>
		/// <param name="b">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(Type? a, ExportedType? b) => Equals(b, a);

		/// <summary>
		/// Compares types
		/// </summary>
		/// <param name="b">Type #1</param>
		/// <param name="a">Type #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(ExportedType? a, Type? b) {
			// A null Type isn't a type (the null declaring type of a global member is compared by Equals_DeclaringType())
			if (a is null)
				return false;
			if (b is null)
				return false;   // Must use a ModuleRef to reference the global type, so always fail

			// Modifiers are ignored, same as when comparing with a ModifierSig
			b = GetUnmodifiedType(b, out _);
			if (!recursionCounter.Increment())
				return false;

			bool result;
			ExportedType? dta;
			FileDef? aFile;
			AssemblyRef? aAsm;
			if (!DontProjectWinMDRefs)
				a = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a) ?? a;

			var scope = a.Implementation;

			if (!b.IsTypeDef())
				result = false;
			else if (!Equals_TypeNames(a.TypeName, ReflectionExtensions.Unescape(b.Name)) || !Equals_TypeNamespaces(a.TypeNamespace, b))
				result = false;
			else if ((dta = scope as ExportedType) is not null) // nested type
				result = Equals(dta, b.DeclaringType);  // Compare enclosing types
			else if (b.IsNested)
				result = false; // b is nested, a isn't
			else if (DontCompareTypeScope)
				result = true;
			else if ((aFile = scope as FileDef) is not null)
				result = Equals(b, aFile, a);
			else if ((aAsm = scope as AssemblyRef) is not null)
				result = Equals(b.Assembly, aAsm, a);
			else
				result = false;

			// Like an ExportedType and the global TypeDef (see Equals(TypeDef, ExportedType)), and the same hash code
			if (result && !TypeRefCanReferenceGlobalType && IsGlobalModuleType(b))
				result = false;

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a type
		/// </summary>
		/// <param name="a">The type</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(Type? a) => GetHashCode(a, false);

		/// <summary>
		/// Gets the hash code of a type
		/// </summary>
		/// <param name="a">The type</param>
		/// <param name="treatAsGenericInst"><c>true</c> if we should treat <paramref name="a"/>
		/// as a generic instance type</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(Type? a, bool treatAsGenericInst) {
			// TypeSig hash codes don't include modifiers, so a modified type has the same hash code as its unmodified type
			a = GetUnmodifiedType(a, out var modifiedA);
			// See Equals(TypeSig, Type)
			if (modifiedA is not null)
				treatAsGenericInst |= a!.IsGenericTypeDefinition;
			return GetHashCode_Type(a, treatAsGenericInst);
		}

		// Hashes a type in a signature, eg. the type of a field or parameter, an element type or a generic argument
		int GetHashCode_SigPart(Type? a) {
			// Same as SigPartEquals()
			a = GetUnmodifiedType(a, out _);
			return GetHashCode_Type(a, a.IsGenericInstTypeInSignature());
		}

		int GetHashCode_Type(Type? a, bool treatAsGenericInst) {
			// **************************************************************************
			// IMPORTANT: This hash code must match the TypeSig/TypeDef/TypeRef hash code
			// **************************************************************************
			// A null Type isn't a type (the null declaring type of a global member is hashed by GetHashCode_DeclaringType())
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;
			int hash;

			switch (treatAsGenericInst ? ElementType.GenericInst : a.GetElementType2()) {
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
			case ElementType.ValueType:
			case ElementType.Class:
				hash = GetHashCode_TypeDef(a);
				break;

			case ElementType.FnPtr:
				hash = GetHashCode_FnPtr_SystemIntPtr();
				break;

			case ElementType.Sentinel:
				hash = HASHCODE_MAGIC_ET_SENTINEL;
				break;

			case ElementType.Ptr:
				hash = unchecked(HASHCODE_MAGIC_ET_PTR +
					(IsFnPtrElementType(a) ? GetHashCode_FnPtr_SystemIntPtr() : GetHashCode_SigPart(a.GetElementType())));
				break;

			case ElementType.ByRef:
				hash = unchecked(HASHCODE_MAGIC_ET_BYREF +
					(IsFnPtrElementType(a) ? GetHashCode_FnPtr_SystemIntPtr() : GetHashCode_SigPart(a.GetElementType())));
				break;

			case ElementType.SZArray:
				hash = unchecked(HASHCODE_MAGIC_ET_SZARRAY +
					(IsFnPtrElementType(a) ? GetHashCode_FnPtr_SystemIntPtr() : GetHashCode_SigPart(a.GetElementType())));
				break;

			case ElementType.CModReqd:
			case ElementType.CModOpt:
			case ElementType.Pinned:
				hash = GetHashCode_SigPart(a.GetElementType());
				break;

			case ElementType.Array:
				// The type doesn't store sizes and lower bounds, so can't use them to
				// create the hash
				hash = unchecked(HASHCODE_MAGIC_ET_ARRAY + a.GetArrayRank() +
					(IsFnPtrElementType(a) ? GetHashCode_FnPtr_SystemIntPtr() : GetHashCode_SigPart(a.GetElementType())));
				break;

			case ElementType.Var:
				if (reflectionTypeArgs is Type[] typeArgs && unchecked((uint)a.GenericParameterPosition) < (uint)typeArgs.Length)
					hash = GetHashCode_ReflectionGenericArg(typeArgs[a.GenericParameterPosition]);
				else
					hash = unchecked(HASHCODE_MAGIC_ET_VAR + a.GenericParameterPosition);
				break;

			case ElementType.MVar:
				if (reflectionMethodArgs is Type[] methodArgs && unchecked((uint)a.GenericParameterPosition) < (uint)methodArgs.Length)
					hash = GetHashCode_ReflectionGenericArg(methodArgs[a.GenericParameterPosition]);
				else
					hash = unchecked(HASHCODE_MAGIC_ET_MVAR + a.GenericParameterPosition);
				break;

			case ElementType.GenericInst:
				hash = unchecked(HASHCODE_MAGIC_ET_GENERICINST + GetHashCode_Type(a.GetGenericTypeDefinition(), false) + GetHashCode(a.GetGenericArguments()));
				break;

			case ElementType.NativeValueTypeZapSig:
				hash = unchecked(HASHCODE_MAGIC_ET_NATIVEVALUETYPEZAPSIG + GetHashCode_SigPart(a.GetElementType()));
				break;

			case ElementType.ValueArray:
			case ElementType.VarZapSig:
			case ElementType.CanonZapSig:
			case ElementType.Module:
			case ElementType.End:
			case ElementType.R:
			case ElementType.Internal:
			case ElementType.CModInternal:
			default:
				hash = 0;
				break;
			}

			recursionCounter.Decrement();
			return hash;
		}

		/// <summary>
		/// Gets the hash code of a type list
		/// </summary>
		/// <param name="a">The type list</param>
		/// <returns>The hash code</returns>
		int GetHashCode(Type[]? a) {
			//************************************************************************
			// IMPORTANT: This code must match any other GetHashCode(IList<SOME_TYPE>)
			//************************************************************************
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;
			uint hash = 0;
			for (int i = 0; i < a.Length; i++) {
				hash = unchecked(hash + (uint)GetHashCode_SigPart(a[i]));
				hash = (hash << 13) | (hash >> 19);
			}
			recursionCounter.Decrement();
			return unchecked((int)hash);
		}

		/// <summary>
		/// Gets the hash code of a list with only generic method parameters (<see cref="ElementType.MVar"/>)
		/// </summary>
		/// <param name="numGenericParams">Number of generic method parameters</param>
		/// <returns>Hash code</returns>
		// The hash of the number of generic parameters of a method: dnlib's and reflection's method signatures
		// use it. It used to be the hash of a list of that many MVars, one step per parameter (up to 0xFFFF in
		// a file, 2^31 in a signature that was created by the user).
		static int GetHashCode_ElementType_MVar(uint numGenericParams) => HashCodeCombiner.Combine(numGenericParams, unchecked((uint)HASHCODE_MAGIC_ET_MVAR));

		/// <summary>
		/// Gets the hash code of a TypeDef type
		/// </summary>
		/// <param name="a">The type</param>
		/// <returns>The hash code</returns>
		public int GetHashCode_TypeDef(Type? a) {
			// ************************************************************************************
			// IMPORTANT: This hash code must match the Type/TypeRef/TypeDef/ExportedType
			// hash code and GetHashCode_FnPtr_SystemIntPtr() method
			// ************************************************************************************

			// A null type isn't a type (a null declaring type is the global type, see GetHashCode_DeclaringType(Type))
			if (a is null)
				return 0;
			// A modified type doesn't support DeclaringType (used by IsNested)
			a = GetUnmodifiedType(a, out _);
			// The global type (eg. the DeclaringType of a type nested in it) has the global TypeDef's hash code
			if (!TypeRefCanReferenceGlobalType && IsGlobalModuleType(a))
				return GetHashCodeGlobalType();
			int hash;
			hash = GetHashCode_TypeName(ReflectionExtensions.Unescape(a.Name));
			if (a.IsNested)
				hash = unchecked(hash + (HASHCODE_MAGIC_NESTED_TYPE + GetHashCode_EnclosingType(a.DeclaringType)));
			else
				hash = unchecked(hash + GetHashCode_TypeNamespace(a.GetNamespace2()));
			return hash;
		}

		/// <summary>
		/// Compares type lists
		/// </summary>
		/// <param name="a">Type list #1</param>
		/// <param name="b">Type list #2</param>
		/// <param name="modifiedB">The .NET 8+ modified types of <paramref name="b"/> or <c>null</c></param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		bool Equals(IList<TypeSig>? a, Type[]? b, Type[]? modifiedB = null) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;
			bool result;

			if (a.Count != b.Length)
				result = false;
			else {
				int i;
				for (i = 0; i < a.Count; i++) {
					if (!SigPartEquals(a[i], b[i], modifiedB?[i]))
						break;
				}
				result = i == a.Count;
			}

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares modules
		/// </summary>
		/// <param name="a">Module #1</param>
		/// <param name="b">Module #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		bool Equals(ModuleDef? a, Module? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!MscorlibIsNotSpecial && IsCorLib(a) && IsCorLib(b))
				return true;
			if (!recursionCounter.Increment())
				return false;

			bool result = Equals((IModule?)a, b) && Equals(a.Assembly, b.Assembly);

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares a file and a module
		/// </summary>
		/// <param name="a">File</param>
		/// <param name="b">Module</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		static bool Equals(FileDef? a, Module? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;

			// Compare the file names, not the name in b's metadata (b.ScopeName)
			return UTF8String.ToSystemStringOrEmpty(a.Name).Equals(GetFileName(b), StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>
		/// Compares modules
		/// </summary>
		/// <param name="a">Module #1</param>
		/// <param name="b">Module #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		readonly bool Equals(IModule? a, Module? b) {
			if ((object?)a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (!MscorlibIsNotSpecial && IsCorLib(a) && IsCorLib(b))
				return true;

			// A module ref uses b's file name, or if b is the manifest module, the name in its metadata (b.ScopeName).
			// A module's name is the name in its metadata so compare it with b.ScopeName.
			var bName = a is ModuleRef ? ReflectionModuleUtils.GetModuleRefName(b) : b.ScopeName;
			return UTF8String.ToSystemStringOrEmpty(a.Name).Equals(bName, StringComparison.OrdinalIgnoreCase);
		}

		static string GetFileName(Module b) => ReflectionModuleUtils.GetFileName(b);

		/// <summary>
		/// Compares assemblies
		/// </summary>
		/// <param name="a">Assembly #1</param>
		/// <param name="b">Assembly #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		bool Equals(IAssembly? a, Assembly? b) {
			if ((object?)a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (!MscorlibIsNotSpecial && IsCorLib(a) && IsCorLib(b))
				return true;
			if (!recursionCounter.Increment())
				return false;

			var bAsmName = b.GetName();
			bool result = UTF8String.ToSystemStringOrEmpty(a.Name).Equals(bAsmName.Name, StringComparison.OrdinalIgnoreCase) &&
				(!CompareAssemblyPublicKeyToken || PublicKeyBase.TokenEquals(a.PublicKeyOrToken, new PublicKeyToken(bAsmName.GetPublicKeyToken()))) &&
				(!CompareAssemblyVersion || Utils.Equals(a.Version, bAsmName.Version ?? Utils.ZeroVersion)) &&
				(!CompareAssemblyLocale || LocaleUtils.Equals(a.Culture, bAsmName.CultureInfo!.Name));

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares method declaring types
		/// </summary>
		/// <param name="a">Method #1</param>
		/// <param name="b">Method #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		bool DeclaringTypeEquals(IMethod? a, MethodBase? b) {
			// If this is disabled, always return true, even if one is null, etc.
			if (!CompareMethodFieldDeclaringType)
				return true;

			if ((object?)a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			MethodDef? md;
			MemberRef? mr;
			MethodSpec? ms;

			if ((md = a as MethodDef) is not null)
				result = DeclaringTypeEquals(md, b);
			else if ((mr = a as MemberRef) is not null)
				result = DeclaringTypeEquals(mr, b);
			else if ((ms = a as MethodSpec) is not null)
				result = DeclaringTypeEquals(ms, b);
			else
				result = false;

			recursionCounter.Decrement();
			return result;
		}

		// Compares the declaring types of a member and a reflection member. A global method's or field's (or property's or
		// event's) reflection DeclaringType is null: it's the global type.
		bool Equals_DeclaringType(TypeDef? a, Type? b) {
			if (b is null)
				return a is not null && a.IsGlobalModuleType;
			return Equals(a, b);
		}

		bool DeclaringTypeEquals(MethodDef? a, MethodBase? b) {
			// If this is disabled, always return true, even if one is null, etc.
			if (!CompareMethodFieldDeclaringType)
				return true;
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			return Equals_DeclaringType(a.DeclaringType, b.DeclaringType);
		}

		bool DeclaringTypeEquals(MemberRef? a, MethodBase? b) {
			// If this is disabled, always return true, even if one is null, etc.
			if (!CompareMethodFieldDeclaringType)
				return true;
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			return Equals(a.Class, b.DeclaringType, b.Module);
		}

		bool DeclaringTypeEquals(MethodSpec? a, MethodBase? b) {
			// If this is disabled, always return true, even if one is null, etc.
			if (!CompareMethodFieldDeclaringType)
				return true;
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			return DeclaringTypeEquals(a.Method, b);
		}

		/// <summary>
		/// Compares methods
		/// </summary>
		/// <param name="a">Method #1</param>
		/// <param name="b">Method #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(MethodBase? a, IMethod? b) => Equals(b, a);

		/// <summary>
		/// Compares methods
		/// </summary>
		/// <param name="a">Method #1</param>
		/// <param name="b">Method #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(IMethod? a, MethodBase? b) {
			if ((object?)a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			MethodDef? md;
			MemberRef? mr;
			MethodSpec? ms;

			if ((md = a as MethodDef) is not null)
				result = Equals(md, b);
			else if ((mr = a as MemberRef) is not null)
				result = Equals(mr, b);
			else if ((ms = a as MethodSpec) is not null)
				result = Equals(ms, b);
			else
				result = false;

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares methods
		/// </summary>
		/// <param name="a">Method #1</param>
		/// <param name="b">Method #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(MethodBase? a, MethodDef? b) => Equals(b, a);

		/// <summary>
		/// Compares methods
		/// </summary>
		/// <param name="a">Method #1</param>
		/// <param name="b">Method #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(MethodDef? a, MethodBase? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			if (!DontProjectWinMDRefs) {
				var mra = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a);
				if (mra is not null) {
					result = Equals(mra, b);
					goto exit;
				}
			}

			var amSig = a.MethodSig;
			result = Equals_MethodFieldNames(a.Name, b.Name) &&
					amSig is not null &&
					((amSig.Generic && b.IsGenericMethodDefinition && b.IsGenericMethod) ||
					(!amSig.Generic && !b.IsGenericMethodDefinition && !b.IsGenericMethod)) &&
					Equals(amSig, b) &&
					(!CompareMethodFieldDeclaringType || Equals_DeclaringType(a.DeclaringType, b.DeclaringType));

exit:;
			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares method sigs
		/// </summary>
		/// <param name="a">Method #1</param>
		/// <param name="b">Method #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(MethodBase? a, MethodSig? b) => Equals(b, a);

		/// <summary>
		/// Compares method sigs
		/// </summary>
		/// <param name="a">Method #1</param>
		/// <param name="b">Method #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(MethodSig? a, MethodBase? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			// An invalid signature isn't equal to anything that exists, like null
			if (a.IsInvalid)
				return false;
			if (!recursionCounter.Increment())
				return false;

			if (!CompareMethodFieldDeclaringType && b.DeclaringType.IsGenericButNotGenericTypeDefinition()) {
				var t = b;
				b = b.ResolveMethodDefinition();
				if (b.IsGenericButNotGenericMethodDefinition())
					b = ((MethodInfo)b).MakeGenericMethodForSignature(t);
			}
			ParameterInfo[]? bParams;
			bool result = Equals(a.GetCallingConvention(), b) &&
					(DontCompareReturnType || ReturnTypeEquals(a.RetType, b)) &&
					Equals(a.Params, bParams = b.GetParameters()) &&
					(!a.Generic || a.GenParamCount == (uint)b.GetGenericArguments().Length) &&
					(DontCompareReturnType || b is not MethodInfo mi || InnerModifiersEqual(a.RetType, mi.ReturnParameter)) &&
					InnerModifiersEqual(a.Params, bParams);

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares methods
		/// </summary>
		/// <param name="a">Method #1</param>
		/// <param name="b">Method #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(MethodBase? a, MemberRef? b) => Equals(b, a);

		/// <summary>
		/// Compares methods
		/// </summary>
		/// <param name="a">Method #1</param>
		/// <param name="b">Method #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(MemberRef? a, MethodBase? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;
			bool result;

			if (!DontProjectWinMDRefs)
				a = WinMDHelpers.ToCLR(a.Module ?? sourceModule, a) ?? a;
			if (b.IsGenericMethod && !b.IsGenericMethodDefinition) {
				// 'a' must be a method ref in a generic type. This comparison must match
				// the MethodSpec vs MethodBase comparison code.
				result = a.IsMethodRef && a.MethodSig.Generic;

				var oldOptions = ClearOptions(SigComparerOptions.CompareMethodFieldDeclaringType);
				SetOptions(SigComparerOptions_DontSubstituteGenericParameters);
				result = result && Equals(a, b.ResolveMethodDefinition());
				RestoreOptions(oldOptions);
				result = result && DeclaringTypeEquals(a, b);

				result = result && GenericMethodArgsEquals((int)a.MethodSig!.GenParamCount, b.GetGenericArguments());
			}
			else {
				var amSig = a.MethodSig;
				result = Equals_MethodFieldNames(a.Name, b.Name) &&
						amSig is not null &&
						((amSig.Generic && b.IsGenericMethodDefinition && b.IsGenericMethod) ||
						(!amSig.Generic && !b.IsGenericMethodDefinition && !b.IsGenericMethod));

				GenericInstSig? git;
				if (CompareMethodFieldDeclaringType && !DontSubstituteGenericParameters && (git = GetGenericInstanceType(a.Class)) is not null) {
					InitializeGenericArguments();
					genericArguments.PushTypeArgs(git.GenericArguments);
					result = result && Equals(amSig, b);
					genericArguments.PopTypeArgs();
				}
				else
					result = result && Equals(amSig, b);

				result = result && (!CompareMethodFieldDeclaringType || Equals(a.Class, b.DeclaringType, b.Module));
			}

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares generic method args, making sure <paramref name="methodGenArgs"/> only
		/// contains <see cref="ElementType.MVar"/>s.
		/// </summary>
		/// <param name="numMethodArgs">Number of generic method args in method #1</param>
		/// <param name="methodGenArgs">Generic method args in method #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		static bool GenericMethodArgsEquals(int numMethodArgs, Type[] methodGenArgs) {
			if (numMethodArgs != methodGenArgs.Length)
				return false;
			for (int i = 0; i < numMethodArgs; i++) {
				if (methodGenArgs[i].GetElementType2() != ElementType.MVar)
					return false;
			}
			return true;
		}

		bool Equals(IMemberRefParent? a, Type? b, Module bModule) {
			// b is the declaring type of a reflection member: null (or <Module> on Mono) is the global type
			if (a is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			ITypeDefOrRef? ita;
			ModuleRef? moda;
			MethodDef? ma;

			if ((ita = a as ITypeDefOrRef) is not null) {
				// The code of a generic type uses the type's own members through the type instantiated with its own
				// generic parameters (eg. List<!0>). System.Reflection has no such type: the declaring type of the
				// member is the generic type definition, which is the same type.
				if (b is not null && b.IsGenericTypeDefinition && ita is TypeSpec ts && ts.TypeSig.RemovePinnedAndModifiers() is GenericInstSig gis)
					result = Equals(gis, b, true);
				// b is the declaring type of a reflection member: null is the global type
				else if (b is null)
					result = ita is TypeDef itd && itd.IsGlobalModuleType;
				else
					result = Equals((IType?)ita, b);
			}
			else if ((moda = a as ModuleRef) is not null) {
				var omoda = moda.Module;
				// The global type: null on .NET, the <Module> type on Mono
				result = (b is null || IsGlobalModuleType(b)) &&
						Equals(moda, bModule) &&
						Equals(omoda?.Assembly, bModule.Assembly);
			}
			else if ((ma = a as MethodDef) is not null)
				result = Equals_DeclaringType(ma.DeclaringType, b);
			else
				result = false;

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares methods
		/// </summary>
		/// <param name="a">Method #1</param>
		/// <param name="b">Method #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(MethodBase? a, MethodSpec? b) => Equals(b, a);

		/// <summary>
		/// Compares methods
		/// </summary>
		/// <param name="a">Method #1</param>
		/// <param name="b">Method #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(MethodSpec? a, MethodBase? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			// A generic method definition is also the method instantiated with its own generic parameters (eg. M<!!0>, the
			// method calls itself): reflection has no other object for it
			bool result = b.IsGenericMethod;

			// Don't compare declaring types yet because the resolved method has the wrong
			// declaring type (its declaring type is a generic type def).
			// NOTE: We must not push generic method args when comparing a.Method
			var oldOptions = ClearOptions(SigComparerOptions.CompareMethodFieldDeclaringType);
			SetOptions(SigComparerOptions_DontSubstituteGenericParameters);
			result = result && Equals(a.Method, b.ResolveMethodDefinition());
			RestoreOptions(oldOptions);
			result = result && DeclaringTypeEquals(a.Method, b);

			var gim = a.GenericInstMethodSig;
			result = result && gim is not null && Equals(gim.GenericArguments, b.GetGenericArguments());

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a <c>MethodBase</c>
		/// </summary>
		/// <param name="a">The <c>MethodBase</c></param>
		/// <returns>The hash code</returns>
		public int GetHashCode(MethodBase? a) {
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;

			// ***********************************************************************
			// IMPORTANT: This hash code must match the MemberRef/MethodSpec hash code
			// ***********************************************************************
			int hash = unchecked(GetHashCode_MethodFieldName(a.Name) +
					GetHashCode_MethodSig(a));
			if (HashMethodFieldDeclaringType)
				hash = unchecked(hash + GetHashCode_DeclaringType(a.DeclaringType));
			if (a.IsGenericMethod && !a.IsGenericMethodDefinition) {
				// Must match GetHashCode(MethodSpec)
				var genArgs = a.GetGenericArguments();
				if (!AreAllMethodGenericParameters(genArgs))
					hash = unchecked(hash + GetHashCode(genArgs));
			}

			recursionCounter.Decrement();
			return hash;
		}

		// Hashes a generic arg that replaces a generic param. Like GetHashCode(TypeSig), the generic params in the
		// arg aren't replaced again.
		int GetHashCode_ReflectionGenericArg(Type a) {
			var oldReflectionTypeArgs = reflectionTypeArgs;
			var oldReflectionMethodArgs = reflectionMethodArgs;
			reflectionTypeArgs = null;
			reflectionMethodArgs = null;
			int hash = GetHashCode_SigPart(a);
			reflectionTypeArgs = oldReflectionTypeArgs;
			reflectionMethodArgs = oldReflectionMethodArgs;
			return hash;
		}

		int GetHashCode_MethodSig(MethodBase? a) {
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;
			int hash;

			// The sig is hashed by hashing the method def's sig and replacing its generic params with the generic args,
			// like GetHashCode(MemberRef) and GetHashCode(MethodSpec) do: the generic method args always, and the
			// declaring type's generic args if CompareMethodFieldDeclaringType is set. Each generic param is only
			// replaced once. The instance's param types can't be used: a declaring type's generic arg can be a generic param of
			// the method, eg. Task<TNewResult>.ContinueWith<TNewResult>, and the instance's generic method def's sig uses that
			// generic param in place of Task<TResult>'s TResult.
			var oldReflectionTypeArgs = reflectionTypeArgs;
			var oldReflectionMethodArgs = reflectionMethodArgs;
			if (a.DeclaringType.IsGenericButNotGenericTypeDefinition()) {
				var t = a;
				a = a.ResolveMethodDefinition();
				if (CompareMethodFieldDeclaringType)
					reflectionTypeArgs = t.DeclaringType.GetGenericArguments();
				if (t.IsGenericButNotGenericMethodDefinition())
					reflectionMethodArgs = t.GetGenericArguments();
			}
			else if (a.IsGenericButNotGenericMethodDefinition()) {
				reflectionMethodArgs = a.GetGenericArguments();
				a = ((MethodInfo)a).GetGenericMethodDefinition();
			}
			// Must match GetHashCode(MethodSpec)
			if (reflectionMethodArgs is not null && AreAllMethodGenericParameters(reflectionMethodArgs))
				reflectionMethodArgs = null;
			hash = unchecked(GetHashCode_CallingConvention(a.CallingConvention, a.IsGenericMethod) +
					GetHashCode(a.GetParameters()));
			if (!DontCompareReturnType)
				hash = unchecked(hash + GetHashCode_ReturnType(a));
			if (a.IsGenericMethod)
				hash = unchecked(hash + GetHashCode_ElementType_MVar((uint)a.GetGenericArguments().Length));
			reflectionTypeArgs = oldReflectionTypeArgs;
			reflectionMethodArgs = oldReflectionMethodArgs;

			recursionCounter.Decrement();
			return hash;
		}

		/// <summary>
		/// Gets the hash code of a parameter list
		/// </summary>
		/// <param name="a">The type list</param>
		/// <returns>The hash code</returns>
		int GetHashCode(ParameterInfo[]? a) {
			//************************************************************************
			// IMPORTANT: This code must match any other GetHashCode(IList<SOME_TYPE>)
			//************************************************************************
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;
			uint hash = 0;
			for (int i = 0; i < a.Length; i++) {
				hash = unchecked(hash + (uint)GetHashCode_SigPart(a[i].ParameterType));
				hash = (hash << 13) | (hash >> 19);
			}
			recursionCounter.Decrement();
			return unchecked((int)hash);
		}

		int GetHashCode_ReturnType(MethodBase a) {
			var mi = a as MethodInfo;
			if (mi is not null)
				return GetHashCode_SigPart(mi.ReturnParameter.ParameterType);
			return GetHashCode(typeof(void));
		}

		/// <summary>
		/// Compares calling conventions
		/// </summary>
		/// <param name="a">Calling convention</param>
		/// <param name="b">Method</param>
		/// <returns></returns>
		static bool Equals(CallingConvention a, MethodBase b) {
			var bc = b.CallingConvention;

			if (((a & CallingConvention.Generic) != 0) != b.IsGenericMethod)
				return false;
			if (((a & CallingConvention.HasThis) != 0) != ((bc & CallingConventions.HasThis) != 0))
				return false;
			if (((a & CallingConvention.ExplicitThis) != 0) != ((bc & CallingConventions.ExplicitThis) != 0))
				return false;

			var cca = a & CallingConvention.Mask;
			switch (bc & CallingConventions.Any) {
			case CallingConventions.Standard:
				if (cca is CallingConvention.VarArg or CallingConvention.NativeVarArg)
					return false;
				break;

			case CallingConventions.VarArgs:
				if (cca is not CallingConvention.VarArg and not CallingConvention.NativeVarArg)
					return false;
				break;

			case CallingConventions.Any:
			default:
				break;
			}

			return true;
		}

		static int GetHashCode_CallingConvention(CallingConventions a, bool isGeneric) {
			//**************************************************************
			// IMPORTANT: This hash must match the other call conv hash code
			//**************************************************************

			CallingConvention cc = 0;

			if (isGeneric)
				cc |= CallingConvention.Generic;
			if ((a & CallingConventions.HasThis) != 0)
				cc |= CallingConvention.HasThis;
			if ((a & CallingConventions.ExplicitThis) != 0)
				cc |= CallingConvention.ExplicitThis;

			return (int)cc;
		}

		/// <summary>
		/// Compares return types
		/// </summary>
		/// <param name="a">Return type #1</param>
		/// <param name="b">MethodBase</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		bool ReturnTypeEquals(TypeSig? a, MethodBase? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			var mi = b as MethodInfo;
			if (mi is not null)
				result = Equals(a, mi.ReturnParameter);
			else if (b is ConstructorInfo) // It has no return parameter and no modifiers
				result = ModifiersEquals(a, Type.EmptyTypes, Type.EmptyTypes, out var a2) && a2.IsSystemVoid();
			else
				result = false;

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares parameter lists
		/// </summary>
		/// <param name="a">Type list #1</param>
		/// <param name="b">Type list #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		bool Equals(IList<TypeSig>? a, ParameterInfo[]? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;
			bool result;

			if (a.Count != b.Length)
				result = false;
			else {
				int i;
				for (i = 0; i < a.Count; i++) {
					if (!Equals(a[i], b[i]))
						break;
				}
				result = i == a.Count;
			}

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares parameter types
		/// </summary>
		/// <param name="a">Parameter type #1</param>
		/// <param name="b">Parameter #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		bool Equals(TypeSig? a, ParameterInfo? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			var bType = b.ParameterType;
			bool result = ModifiersEquals(a, b.GetRequiredCustomModifiers(), b.GetOptionalCustomModifiers(), out var a2) &&
						SigPartEquals(a2, bType, bType.ContainsFunctionPointer() ? b.GetModifiedParameterType2() : null);

			recursionCounter.Decrement();
			return result;
		}

		// The modifiers inside other types (eg. 'const char*' in C++/CLI) are compared last, if everything else is equal: only
		// a modified type has them, and it's slow to create one and to read its modifiers.
		readonly bool CanHaveInnerModifiers(Type b) => !IgnoreModifiers && b.CanContainModifiers();

		bool InnerModifiersEqual(IList<TypeSig> a, ParameterInfo[] b) {
			for (int i = 0; i < b.Length; i++) {
				if (!InnerModifiersEqual(a[i], b[i]))
					return false;
			}
			return true;
		}

		bool InnerModifiersEqual(TypeSig? a, ParameterInfo b) =>
			!CanHaveInnerModifiers(b.ParameterType) || InnerModifiersEqual(a, b.GetModifiedParameterType2());

		// Compares the modifiers inside a type, not its own modifiers. Without the modifiers, the types are equal.
		bool InnerModifiersEqual(TypeSig? a, Type? modifiedB) {
			// The runtime doesn't have them (eg. .NET Framework, Mono): the types are equal
			if (IgnoreModifiers || !modifiedB.HasAllInnerModifiers())
				return true;
			var oldRecursionCounter = recursionCounter;
			try {
				return InnerModifiersEqualCore(a, modifiedB);
			}
			catch (Exception ex) when (ex is TypeLoadException or IOException or BadImageFormatException) {
				// The runtime couldn't load the type of a modifier: it's the same as if it had no modified types
				recursionCounter = oldRecursionCounter;
				return true;
			}
		}

		bool InnerModifiersEqualCore(TypeSig? a, Type modifiedB) {
			if (!recursionCounter.Increment())
				return false;
			bool result = true;
			a = a.RemovePinnedAndModifiers();
			// There's nothing inside a generic parameter, also if modifiedB is the generic argument that replaced it: .NET 10
			// can return garbage modifiers then
			switch (a) {
			case PtrSig or ByRefSig or ArraySigBase:
				result = PartModifiersEqual(a.Next, modifiedB.GetElementType());
				break;

			case GenericInstSig gis:
				var genArgs = modifiedB.GetGenericArguments();
				for (int i = 0; i < genArgs.Length && result; i++)
					result = PartModifiersEqual(gis.GenericArguments[i], genArgs[i]);
				break;

			case FnPtrSig fnPtr:
				var sig = fnPtr.MethodSig;
				var modParams = modifiedB.GetFunctionPointerParameterTypes2();
				result = PartModifiersEqual(sig.RetType, modifiedB.GetFunctionPointerReturnType2());
				// Reflection also returns the params after a sentinel
				for (int i = 0; i < modParams.Length && i < sig.Params.Count && result; i++)
					result = PartModifiersEqual(sig.Params[i], modParams[i]);
				break;
			}
			recursionCounter.Decrement();
			return result;
		}

		bool PartModifiersEqual(TypeSig? a, Type? modifiedB) =>
			modifiedB is null ||
			(ModifiersEquals(a, modifiedB.GetRequiredCustomModifiers2(), modifiedB.GetOptionalCustomModifiers2(), out var a2) &&
			InnerModifiersEqualCore(a2, modifiedB));

		bool ModifiersEquals(TypeSig? a, Type[] reqMods2, Type[] optMods2, out TypeSig? aAfterModifiers) {
			// Same as Equals(TypeSig, TypeSig)
			if (IgnoreModifiers) {
				aAfterModifiers = a.RemoveModifiers();
				return true;
			}
			aAfterModifiers = a;
			if (a is not ModifierSig)
				return reqMods2.Length == 0 && optMods2.Length == 0;
			if (!recursionCounter.Increment())
				return false;
			bool result;

			var reqMods1 = new List<ITypeDefOrRef?>(reqMods2.Length);
			var optMods1 = new List<ITypeDefOrRef?>(optMods2.Length);
			while (true) {
				if (aAfterModifiers is not ModifierSig modifierSig)
					break;
				if (modifierSig is CModOptSig)
					optMods1.Add(modifierSig.Modifier);
				else
					reqMods1.Add(modifierSig.Modifier);

				// This can only loop forever if the user created a loop. It's not possible
				// to create a loop with invalid metadata.
				aAfterModifiers = modifierSig.Next;
			}
			optMods1.Reverse();
			reqMods1.Reverse();

			result = reqMods1.Count == reqMods2.Length &&
					optMods1.Count == optMods2.Length &&
					ModifiersEquals(reqMods1, reqMods2) &&
					ModifiersEquals(optMods1, optMods2);

			recursionCounter.Decrement();
			return result;
		}

		bool ModifiersEquals(List<ITypeDefOrRef?>? a, Type[]? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;
			bool result;

			if (a.Count != b.Length)
				result = false;
			else {
				int i;
				for (i = 0; i < b.Length; i++) {
					if (!Equals(a[i], b[i]))
						break;
				}
				result = i == b.Length;
			}

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares fields
		/// </summary>
		/// <param name="a">Field #1</param>
		/// <param name="b">Field #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(FieldInfo? a, IField? b) => Equals(b, a);

		/// <summary>
		/// Compares fields
		/// </summary>
		/// <param name="a">Field #1</param>
		/// <param name="b">Field #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(IField? a, FieldInfo? b) {
			if ((object?)a == b)
				return true;
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result;
			FieldDef? fa;
			MemberRef? ma;

			if ((fa = a as FieldDef) is not null)
				result = Equals(fa, b);
			else if ((ma = a as MemberRef) is not null)
				result = Equals(ma, b);
			else
				result = false;

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares fields
		/// </summary>
		/// <param name="a">Field #1</param>
		/// <param name="b">Field #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(FieldInfo? a, FieldDef? b) => Equals(b, a);

		/// <summary>
		/// Compares fields
		/// </summary>
		/// <param name="a">Field #1</param>
		/// <param name="b">Field #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(FieldDef? a, FieldInfo? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result = Equals_MethodFieldNames(a.Name, b.Name) &&
					Equals(a.FieldSig, b) &&
					(!CompareMethodFieldDeclaringType || Equals_DeclaringType(a.DeclaringType, b.DeclaringType));

			recursionCounter.Decrement();
			return result;
		}

		bool Equals(FieldSig? a, FieldInfo? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			// An invalid signature isn't equal to anything that exists, like null
			if (a.IsInvalid)
				return false;
			if (!recursionCounter.Increment())
				return false;

			if (!CompareMethodFieldDeclaringType && b.DeclaringType.IsGenericButNotGenericTypeDefinition())
				b = b.ResolveFieldDefinition();
			var bType = b.FieldType;
			bool result = ModifiersEquals(a.Type, b.GetRequiredCustomModifiers(), b.GetOptionalCustomModifiers(), out var a2) &&
					SigPartEquals(a2, bType, bType.ContainsFunctionPointer() ? b.GetModifiedFieldType2() : null) &&
					(!CanHaveInnerModifiers(bType) || InnerModifiersEqual(a2, b.GetModifiedFieldType2()));

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Compares fields
		/// </summary>
		/// <param name="a">Field #1</param>
		/// <param name="b">Field #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(FieldInfo? a, MemberRef? b) => Equals(b, a);

		/// <summary>
		/// Compares fields
		/// </summary>
		/// <param name="a">Field #1</param>
		/// <param name="b">Field #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(MemberRef? a, FieldInfo? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result = Equals_MethodFieldNames(a.Name, b.Name);

			GenericInstSig? git;
			if (CompareMethodFieldDeclaringType && !DontSubstituteGenericParameters && (git = GetGenericInstanceType(a.Class)) is not null) {
				InitializeGenericArguments();
				genericArguments.PushTypeArgs(git.GenericArguments);
				result = result && Equals(a.FieldSig, b);
				genericArguments.PopTypeArgs();
			}
			else
				result = result && Equals(a.FieldSig, b);

			result = result && (!CompareMethodFieldDeclaringType || Equals(a.Class, b.DeclaringType, b.Module));

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of a field
		/// </summary>
		/// <param name="a">The field</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(FieldInfo? a) {
			// ************************************************************
			// IMPORTANT: This hash code must match the MemberRef hash code
			// ************************************************************
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;

			int hash = unchecked(GetHashCode_MethodFieldName(a.Name) +
					GetHashCode_FieldSig(a));
			if (HashMethodFieldDeclaringType)
				hash = unchecked(hash + GetHashCode_DeclaringType(a.DeclaringType));

			recursionCounter.Decrement();
			return hash;
		}

		int GetHashCode_FieldSig(FieldInfo? a) {
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;
			int hash;

			if (!CompareMethodFieldDeclaringType && a.DeclaringType.IsGenericButNotGenericTypeDefinition())
				a = a.ResolveFieldDefinition();
			hash = unchecked(GetHashCode_CallingConvention(0, false) + GetHashCode_SigPart(a.FieldType));

			recursionCounter.Decrement();
			return hash;
		}

		/// <summary>
		/// Compares properties
		/// </summary>
		/// <param name="a">Property #1</param>
		/// <param name="b">Property #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(PropertyDef? a, PropertyInfo? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			bool result = Equals_PropertyNames(a.Name, b.Name) &&
					Equals(a.PropertySig, b) &&
					IsStaticEquals(a, b) &&
					(!ComparePropertyDeclaringType || Equals_DeclaringType(a.DeclaringType, b.DeclaringType));

			recursionCounter.Decrement();
			return result;
		}

		bool Equals(PropertySig? a, PropertyInfo? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			// An invalid signature isn't equal to anything that exists, like null
			if (a.IsInvalid)
				return false;
			if (!recursionCounter.Increment())
				return false;

			// Same as fields and methods: the property in the generic type definition is compared
			if (!ComparePropertyDeclaringType)
				b = b.ResolvePropertyDefinition();
			var bType = b.PropertyType;
			var bParams = b.GetIndexParameters();
			bool result = (DontCompareReturnType || (ModifiersEquals(a.RetType, b.GetRequiredCustomModifiers(), b.GetOptionalCustomModifiers(), out var a2) &&
					SigPartEquals(a2, bType, bType.ContainsFunctionPointer() ? b.GetModifiedPropertyType2() : null))) &&
					// Indexers can be overloaded
					Equals(a.Params, bParams) &&
					(DontCompareReturnType || !CanHaveInnerModifiers(bType) || InnerModifiersEqual(a.RetType, b.GetModifiedPropertyType2())) &&
					InnerModifiersEqual(a.Params, bParams);

			recursionCounter.Decrement();
			return result;
		}

		// A PropertyInfo has no calling convention: it's static if its accessors are static. Equals(PropertySig, PropertySig)
		// compares HasThis, so a static property must not be equal to an instance property's PropertyInfo.
		// The accessors are compared if possible and not the signature's HasThis bit, since some instance properties
		// don't have it set (eg. in interop assemblies created by tlbimp).
		static bool IsStaticEquals(PropertyDef a, PropertyInfo b) {
			var bAccessor = b.GetGetMethod(true) ?? b.GetSetMethod(true);
			if (bAccessor is null)
				return true;
			var aAccessor = a.GetMethod ?? a.SetMethod;
			if (aAccessor is not null)
				return aAccessor.IsStatic == bAccessor.IsStatic;
			return a.PropertySig is not PropertySig sig || sig.HasThis == !bAccessor.IsStatic;
		}

		/// <summary>
		/// Gets the hash code of a property
		/// </summary>
		/// <param name="a">The property</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(PropertyInfo? a) {
			// **************************************************************
			// IMPORTANT: This hash code must match the PropertyDef hash code
			// **************************************************************
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;

			int hash = GetHashCode_PropertyName(a.Name);
			if (HashPropertyDeclaringType)
				hash = unchecked(hash + GetHashCode_DeclaringType(a.DeclaringType));
			if (!ComparePropertyDeclaringType)
				a = a.ResolvePropertyDefinition();
			if (!DontCompareReturnType)
				hash = unchecked(hash + GetHashCode_SigPart(a.PropertyType));

			recursionCounter.Decrement();
			return hash;
		}

		/// <summary>
		/// Compares events
		/// </summary>
		/// <param name="a">Event #1</param>
		/// <param name="b">Event #2</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public bool Equals(EventDef? a, EventInfo? b) {
			if ((object?)a == (object?)b)
				return true;    // both are null
			if (a is null || b is null)
				return false;
			if (!recursionCounter.Increment())
				return false;

			// Same as fields and methods: the event in the generic type definition is compared
			var bDef = CompareEventDeclaringType ? b : b.ResolveEventDefinition();
			bool result = Equals_EventNames(a.Name, b.Name) &&
					Equals(a.EventType, bDef.EventHandlerType, bDef.EventHandlerType.IsGenericInstTypeInSignature()) &&
					(!CompareEventDeclaringType || Equals_DeclaringType(a.DeclaringType, b.DeclaringType));

			recursionCounter.Decrement();
			return result;
		}

		/// <summary>
		/// Gets the hash code of an event
		/// </summary>
		/// <param name="a">The event</param>
		/// <returns>The hash code</returns>
		public int GetHashCode(EventInfo? a) {
			// ***********************************************************
			// IMPORTANT: This hash code must match the EventDef hash code
			// ***********************************************************
			if (a is null)
				return 0;
			if (!recursionCounter.Increment())
				return 0;

			int hash = GetHashCode_EventName(a.Name);
			if (HashEventDeclaringType)
				hash = unchecked(hash + GetHashCode_DeclaringType(a.DeclaringType));
			if (!CompareEventDeclaringType)
				a = a.ResolveEventDefinition();
			hash = unchecked(hash + GetHashCode_SigPart(a.EventHandlerType));

			recursionCounter.Decrement();
			return hash;
		}

		/// <inheritdoc/>
		public override readonly string ToString() => $"{recursionCounter} - {options}";

		static bool InSameModule(IOwnerModule a, IOwnerModule b) => a.Module is { } module && module == b.Module;
	}
}
