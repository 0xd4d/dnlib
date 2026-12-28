// dnlib: See LICENSE.txt for more info

using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using dnlib.DotNet.MD;

/*
All TypeSig classes:

TypeSig								base class
	LeafSig							base class for leaf types
		TypeDefOrRefSig				contains a ITypeDefOrRef instance
			CorLibTypeSig			simple corlib types (eg. System.Int32)
			ClassOrValueTypeSig		base class for Class/ValueType element types
				ValueTypeSig		ValueType
				ClassSig			Class
		GenericSig					base class for generic vars
			GenericVar				Generic type parameter
			GenericMVar				Generic method parameter
		SentinelSig					Sentinel
		InvalidTypeSig				Invalid type: it couldn't be read or it was null (internal class, see TypeSig.IsInvalid)
		VarZapSig					Generic parameter referenced by its GenericParam rid (internal CLR type, don't use it)
		CanonZapSig					System.__Canon (internal CLR type, don't use it)
		FnPtrSig					Function pointer sig
		GenericInstSig				Generic instance type (contains a generic type + all generic args)
	NonLeafSig						base class for non-leaf types
		PtrSig						Pointer
		ByRefSig					By ref
		ArraySigBase				Array base class
			ArraySig				Array
			SZArraySig				Single dimension, zero lower limit array (i.e., THETYPE[])
		ModifierSig					C modifier base class
			CModReqdSig				C required modifier
			CModOptSig				C optional modifier
		PinnedSig					Pinned
		ValueArraySig				Value array (undocumented/not implemented by the CLR so don't use it)
		ModuleSig					Module (undocumented/not implemented by the CLR so don't use it)
		NativeValueTypeZapSig		Native view of the next type (internal CLR type, don't use it)
*/

namespace dnlib.DotNet {
	/// <summary>
	/// Type sig base class
	/// </summary>
	public abstract class TypeSig : IType {
		/// <summary>
		/// Returns the wrapped element type or <c>null</c> if it's a <see cref="LeafSig"/>
		/// </summary>
		public abstract TypeSig? Next { get; }

		/// <summary>
		/// Same as <see cref="Next"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public TypeSig NextOrThrow => OrThrowHelper.NotNullOptional(Next, nameof(Next));

		/// <summary>
		/// Gets the element type
		/// </summary>
		public abstract ElementType ElementType { get; }

		/// <summary>
		/// <c>true</c> if this is the invalid type. dnlib uses it instead of <c>null</c> when a type in a signature
		/// couldn't be read (invalid metadata), and when <c>null</c> is passed to a constructor or property setter
		/// that needs a type. It's a type with no name whose <see cref="ElementType"/> is
		/// <see cref="dnlib.DotNet.ElementType.End"/>, it's only equal to itself and it can't be written to a file:
		/// the writer reports an error. Only this type is checked, not the types it's part of or the types that
		/// are part of it, eg. it's <c>false</c> if this is a pointer to the invalid type.
		/// </summary>
		public bool IsInvalid => this is InvalidTypeSig;

		/// <inheritdoc/>
		public MDToken MDToken => new(Table.TypeSpec, Rid);

		/// <inheritdoc/>
		public uint Rid {
			get;
			set {
				// There's only one invalid type and every module uses it
				if (!IsInvalid)
					field = value;
			}
		}

		/// <inheritdoc/>
		bool IIsTypeOrMethod.IsMethod => false;

		/// <inheritdoc/>
		bool IIsTypeOrMethod.IsType => true;

		/// <inheritdoc/>
		int IGenericParameterProvider.NumberOfGenericParameters =>
			this.RemovePinnedAndModifiers() is not GenericInstSig type ? 0 : type.GenericArguments.Count;

		/// <inheritdoc/>
		public bool IsValueType {
			get {
				var t = this.RemovePinnedAndModifiers();
				if (t is null)
					return false;
				if (t.ElementType == ElementType.GenericInst) {
					var gis = (GenericInstSig)t;
					t = gis.GenericType;
					if (t is null)
						return false;
				}
				return t.ElementType.IsValueType();
			}
		}

		/// <inheritdoc/>
		public bool IsPrimitive {
			get {
				var t = this.RemovePinnedAndModifiers();
				// VALUETYPE System.Int32 is the same type as int32. Not a TypeSpec: it's invalid there and could reference itself.
				if (t is ValueTypeSig { TypeDefOrRef: TypeDef or TypeRef } valueType)
					return valueType.TypeDefOrRef.IsPrimitive;
				return t is not null && t.ElementType.IsPrimitive();
			}
		}

		/// <inheritdoc/>
		public string TypeName => FullNameFactory.Name(this, false, null);

		/// <inheritdoc/>
		[AllowNull]
		UTF8String IFullName.Name {
			get => new(FullNameFactory.Name(this, false, null));
			set => throw new NotSupportedException();
		}

		/// <inheritdoc/>
		public string ReflectionName => FullNameFactory.Name(this, true, null);

		/// <inheritdoc/>
		public string Namespace => FullNameFactory.Namespace(this, false, null);

		/// <inheritdoc/>
		public string ReflectionNamespace => FullNameFactory.Namespace(this, true, null);

		/// <inheritdoc/>
		public string FullName => FullNameFactory.FullName(this, false, null, null, null, null);

		/// <inheritdoc/>
		public string ReflectionFullName {
			get {
				if (WithGenericTypeDefinition(this) is TypeSig withDefinition)
					return FullNameFactory.FullName(withDefinition, true, null, null, null, null);
				return IsOrIsMadeOfGenericParameter(this) ? string.Empty : FullNameFactory.FullName(this, true, null, null, null, null);
			}
		}

		/// <summary>
		/// If <paramref name="type"/> is a generic type instantiated with its own type parameters (see
		/// <see cref="GetGenericTypeDefinition(TypeSig)"/>) or an array, pointer or by-ref type of one (eg.
		/// <c>G&lt;T&gt;[]</c>, which reflection names <c>G`1[]</c>), returns the same type with the generic type
		/// instead of the generic instance type, else <c>null</c>.
		/// </summary>
		internal static TypeSig? WithGenericTypeDefinition(TypeSig? type) {
			// It's called for every reflection name, so the list is only created if the leaf is such a type
			var leaf = type;
			int count = 0;
			while (leaf is NonLeafSig nonLeaf) {
				if (count++ >= RecursionCounter.MAX_RECURSION_COUNT)
					return null;
				leaf = nonLeaf.Next;
			}
			TypeSig? result = GetGenericTypeDefinition(leaf);
			if (result is null)
				return null;
			var nonLeafSigs = new List<NonLeafSig>(count);
			for (; type is NonLeafSig nonLeaf; type = nonLeaf.Next)
				nonLeafSigs.Add(nonLeaf);
			for (int i = nonLeafSigs.Count - 1; i >= 0; i--) {
				switch (nonLeafSigs[i]) {
				case SZArraySig:
					result = new SZArraySig(result);
					break;
				case ArraySig array:
					result = new ArraySig(result, array.Rank, array.Sizes, array.LowerBounds);
					break;
				case PtrSig:
					result = new PtrSig(result);
					break;
				case ByRefSig:
					result = new ByRefSig(result);
					break;
				case CModReqdSig modReqd:
					result = new CModReqdSig(modReqd.Modifier, result);
					break;
				case CModOptSig modOpt:
					result = new CModOptSig(modOpt.Modifier, result);
					break;
				case PinnedSig:
					result = new PinnedSig(result);
					break;
				default:
					return null;
				}
			}
			return result;
		}

		/// <summary>
		/// Returns the generic type if <paramref name="type"/> is a generic type instantiated with its own type
		/// parameters (eg. <c>G&lt;T&gt;</c> in <c>G&lt;T&gt;</c>): reflection's type is then the generic type
		/// definition, whose full name is the generic type's name (eg. <c>G`1</c>). The type parameters must be the
		/// generic type's own (their <see cref="GenericSig.OwnerType"/> is the generic type), in order.
		/// </summary>
		static TypeDefOrRefSig? GetGenericTypeDefinition(TypeSig? type) {
			if (type is not GenericInstSig gis || gis.GenericType is not TypeDefOrRefSig genericType)
				return null;
			var args = gis.GenericArguments;
			if (args.Count == 0 || args[0] is not GenericVar first || first.OwnerType is not TypeDef owner)
				return null;
			if (owner.GenericParameters.Count != args.Count)
				return null;
			for (int i = 0; i < args.Count; i++) {
				if (args[i] is not GenericVar gv || gv.Number != (uint)i || gv.OwnerType != owner)
					return null;
			}
			if (!new SigComparer().Equals(owner, genericType.TypeDefOrRef))
				return null;
			return genericType;
		}

		/// <summary>
		/// Returns <c>true</c> if it's a generic parameter (eg. <c>T</c>), or a type made of one: an array, pointer or
		/// by-ref type of one (eg. <c>T[]</c>) or a generic instance type with one in its generic arguments (eg.
		/// <c>List&lt;T&gt;</c>). <see cref="System.Type.FullName"/> and <see cref="System.Type.AssemblyQualifiedName"/>
		/// are <c>null</c> for such a type, and <see cref="ReflectionFullName"/> and <see cref="AssemblyQualifiedName"/>
		/// are empty strings. Not if it's a generic type with its own type parameters, or an array, pointer or by-ref
		/// type of one (eg. <c>G&lt;T&gt;</c> in <c>G&lt;T&gt;</c>): it's then the generic type definition, which has
		/// names. The callers check that first (see <see cref="WithGenericTypeDefinition(TypeSig)"/>).
		/// </summary>
		internal static bool IsOrIsMadeOfGenericParameter(TypeSig? type) => IsOrIsMadeOfGenericParameter(type, 0);

		static bool IsOrIsMadeOfGenericParameter(TypeSig? type, int depth) {
			while (type is not null) {
				if (++depth > RecursionCounter.MAX_RECURSION_COUNT)
					return false;
				// A VarZapSig is a generic parameter too, the CLR loads the same type for it
				if (type is GenericSig or VarZapSig)
					return true;
				if (type is GenericInstSig gis) {
					var args = gis.GenericArguments;
					for (int i = 0; i < args.Count; i++) {
						if (IsOrIsMadeOfGenericParameter(args[i], depth))
							return true;
					}
					return false;
				}
				// The name of a type that's a TypeSpec is the name of the TypeSpec's signature
				if (type is TypeDefOrRefSig tdrs)
					type = (tdrs.TypeDefOrRef as TypeSpec)?.TypeSig;
				else if (type is NonLeafSig)
					type = type.Next;
				else
					return false;
			}
			return false;
		}

		/// <inheritdoc/>
		public string AssemblyQualifiedName {
			get {
				if (WithGenericTypeDefinition(this) is TypeSig withDefinition)
					return FullNameFactory.AssemblyQualifiedName(withDefinition, null, null);
				return IsOrIsMadeOfGenericParameter(this) ? string.Empty : FullNameFactory.AssemblyQualifiedName(this, null, null);
			}
		}

		/// <inheritdoc/>
		public IAssembly? DefinitionAssembly => FullNameFactory.DefinitionAssembly(this);

		/// <inheritdoc/>
		public IScope? Scope => FullNameFactory.Scope(this);

		/// <inheritdoc/>
		public ITypeDefOrRef? ScopeType => FullNameFactory.ScopeType(this);

		/// <inheritdoc/>
		public ModuleDef? Module => FullNameFactory.OwnerModule(this);

		/// <summary>
		/// Same as <see cref="Module"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public ModuleDef ModuleOrThrow => OrThrowHelper.NotNullOptional(Module, nameof(Module));

		/// <summary>
		/// <c>true</c> if it's a <see cref="TypeDefOrRefSig"/>
		/// </summary>
		public bool IsTypeDefOrRef => this is TypeDefOrRefSig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="CorLibTypeSig"/>
		/// </summary>
		public bool IsCorLibType => this is CorLibTypeSig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="ClassSig"/>
		/// </summary>
		public bool IsClassSig => this is ClassSig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="ValueTypeSig"/>
		/// </summary>
		public bool IsValueTypeSig => this is ValueTypeSig;

		/// <summary>
		/// <c>true</c> if it's a generic parameter: a <see cref="GenericSig"/> (<see cref="GenericVar"/> or
		/// <see cref="GenericMVar"/>), or a <see cref="VarZapSig"/> (<see cref="System.Type.IsGenericParameter"/> is
		/// <c>true</c> for the type that the CLR loads for it)
		/// </summary>
		public bool IsGenericParameter => this is GenericSig or VarZapSig;

		/// <summary>
		/// <c>true</c> if it's a generic parameter of a type: a <see cref="GenericVar"/>, or a <see cref="VarZapSig"/>
		/// whose generic parameter is known and is owned by a type
		/// </summary>
		public bool IsGenericTypeParameter => this is GenericVar || (this as VarZapSig)?.GenericParam?.Owner is TypeDef;

		/// <summary>
		/// <c>true</c> if it's a generic parameter of a method: a <see cref="GenericMVar"/>, or a <see cref="VarZapSig"/>
		/// whose generic parameter is known and is owned by a method
		/// </summary>
		public bool IsGenericMethodParameter => this is GenericMVar || (this as VarZapSig)?.GenericParam?.Owner is MethodDef;

		/// <summary>
		/// <c>true</c> if it's a <see cref="SentinelSig"/>
		/// </summary>
		public bool IsSentinel => this is SentinelSig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="FnPtrSig"/>
		/// </summary>
		public bool IsFunctionPointer => this is FnPtrSig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="GenericInstSig"/>
		/// </summary>
		public bool IsGenericInstanceType => this is GenericInstSig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="PtrSig"/>
		/// </summary>
		public bool IsPointer => this is PtrSig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="ByRefSig"/>
		/// </summary>
		public bool IsByRef => this is ByRefSig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="ArraySig"/> or a <see cref="SZArraySig"/>
		/// </summary>
		public bool IsSingleOrMultiDimensionalArray => this is ArraySigBase;

		/// <summary>
		/// <c>true</c> if it's a <see cref="ArraySig"/>
		/// </summary>
		public bool IsArray => this is ArraySig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="SZArraySig"/>
		/// </summary>
		public bool IsSZArray => this is SZArraySig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="ModifierSig"/>
		/// </summary>
		public bool IsModifier => this is ModifierSig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="CModReqdSig"/>
		/// </summary>
		public bool IsRequiredModifier => this is CModReqdSig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="CModOptSig"/>
		/// </summary>
		public bool IsOptionalModifier => this is CModOptSig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="PinnedSig"/>
		/// </summary>
		public bool IsPinned => this is PinnedSig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="ValueArraySig"/>
		/// </summary>
		public bool IsValueArray => this is ValueArraySig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="ModuleSig"/>
		/// </summary>
		public bool IsModuleSig => this is ModuleSig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="VarZapSig"/>
		/// </summary>
		public bool IsVarZapSig => this is VarZapSig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="NativeValueTypeZapSig"/>
		/// </summary>
		public bool IsNativeValueTypeZapSig => this is NativeValueTypeZapSig;

		/// <summary>
		/// <c>true</c> if it's a <see cref="CanonZapSig"/>
		/// </summary>
		public bool IsCanonZapSig => this is CanonZapSig;

		/// <summary>
		/// <c>true</c> if this <see cref="TypeSig"/> contains a <see cref="GenericVar"/> or a
		/// <see cref="GenericMVar"/>.
		/// </summary>
		public bool ContainsGenericParameter => TypeHelper.ContainsGenericParameter(this);

		/// <inheritdoc/>
		public override string ToString() => FullName;
	}

	public static partial class Extensions {
		/// <summary>
		/// Removes all C optional/required modifiers
		/// </summary>
		/// <param name="a">A <see cref="TypeSig"/> instance</param>
		/// <returns>Input after all modifiers</returns>
		public static TypeSig? RemoveModifiers(this TypeSig? a) {
			if (a is null)
				return null;
			while (true) {
				if (a is not ModifierSig modifier)
					return a;
				a = modifier.Next;
			}
		}

		/// <summary>
		/// Removes pinned signature
		/// </summary>
		/// <param name="a">The type</param>
		/// <returns>Input after pinned signature</returns>
		public static TypeSig? RemovePinned(this TypeSig? a) {
			// The CLR ignores more than one
			while (a is PinnedSig pinned)
				a = pinned.Next;
			return a;
		}

		/// <summary>
		/// Removes all modifiers and pinned sig
		/// </summary>
		/// <param name="a">The type</param>
		/// <returns>Inputer after modifiers and pinned signature</returns>
		public static TypeSig? RemovePinnedAndModifiers(this TypeSig? a) {
			// They can be in any order, and there can be more than one PinnedSig
			while (a is ModifierSig or PinnedSig)
				a = a.Next;
			return a;
		}

		/// <summary>
		/// Returns a <see cref="TypeDefOrRefSig"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>A <see cref="TypeDefOrRefSig"/> or <c>null</c> if it's not a
		/// <see cref="TypeDefOrRefSig"/></returns>
		public static TypeDefOrRefSig? ToTypeDefOrRefSig(this TypeSig? type) => type.RemovePinnedAndModifiers() as TypeDefOrRefSig;

		/// <summary>
		/// Returns a <see cref="ClassOrValueTypeSig"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>A <see cref="ClassOrValueTypeSig"/> or <c>null</c> if it's not a
		/// <see cref="ClassOrValueTypeSig"/></returns>
		public static ClassOrValueTypeSig? ToClassOrValueTypeSig(this TypeSig? type) => type.RemovePinnedAndModifiers() as ClassOrValueTypeSig;

		/// <summary>
		/// Returns a <see cref="ValueTypeSig"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>A <see cref="ValueTypeSig"/> or <c>null</c> if it's not a
		/// <see cref="ValueTypeSig"/></returns>
		public static ValueTypeSig? ToValueTypeSig(this TypeSig? type) => type.RemovePinnedAndModifiers() as ValueTypeSig;

		/// <summary>
		/// Returns a <see cref="ClassSig"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>A <see cref="ClassSig"/> or <c>null</c> if it's not a
		/// <see cref="ClassSig"/></returns>
		public static ClassSig? ToClassSig(this TypeSig? type) => type.RemovePinnedAndModifiers() as ClassSig;

		/// <summary>
		/// Returns a <see cref="GenericSig"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>A <see cref="GenericSig"/> or <c>null</c> if it's not a
		/// <see cref="GenericSig"/></returns>
		public static GenericSig? ToGenericSig(this TypeSig? type) => type.RemovePinnedAndModifiers() as GenericSig;

		/// <summary>
		/// Returns a <see cref="GenericVar"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>A <see cref="GenericVar"/> or <c>null</c> if it's not a
		/// <see cref="GenericVar"/></returns>
		public static GenericVar? ToGenericVar(this TypeSig? type) => type.RemovePinnedAndModifiers() as GenericVar;

		/// <summary>
		/// Returns a <see cref="GenericMVar"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>A <see cref="GenericMVar"/> or <c>null</c> if it's not a
		/// <see cref="GenericMVar"/></returns>
		public static GenericMVar? ToGenericMVar(this TypeSig? type) => type.RemovePinnedAndModifiers() as GenericMVar;

		/// <summary>
		/// Returns a <see cref="GenericInstSig"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>A <see cref="GenericInstSig"/> or <c>null</c> if it's not a
		/// <see cref="GenericInstSig"/></returns>
		public static GenericInstSig? ToGenericInstSig(this TypeSig? type) => type.RemovePinnedAndModifiers() as GenericInstSig;

		/// <summary>
		/// Returns a <see cref="PtrSig"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>A <see cref="PtrSig"/> or <c>null</c> if it's not a
		/// <see cref="PtrSig"/></returns>
		public static PtrSig? ToPtrSig(this TypeSig? type) => type.RemovePinnedAndModifiers() as PtrSig;

		/// <summary>
		/// Returns a <see cref="ByRefSig"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>A <see cref="ByRefSig"/> or <c>null</c> if it's not a
		/// <see cref="ByRefSig"/></returns>
		public static ByRefSig? ToByRefSig(this TypeSig? type) => type.RemovePinnedAndModifiers() as ByRefSig;

		/// <summary>
		/// Returns a <see cref="ArraySig"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>A <see cref="ArraySig"/> or <c>null</c> if it's not a
		/// <see cref="ArraySig"/></returns>
		public static ArraySig? ToArraySig(this TypeSig? type) => type.RemovePinnedAndModifiers() as ArraySig;

		/// <summary>
		/// Returns a <see cref="SZArraySig"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>A <see cref="SZArraySig"/> or <c>null</c> if it's not a
		/// <see cref="SZArraySig"/></returns>
		public static SZArraySig? ToSZArraySig(this TypeSig? type) => type.RemovePinnedAndModifiers() as SZArraySig;

		/// <summary>
		/// Gets the next field or <c>null</c>
		/// </summary>
		/// <param name="self">this</param>
		/// <returns></returns>
		public static TypeSig? GetNext(this TypeSig? self) => self?.Next;

		/// <summary>
		/// Gets the <see cref="TypeSig.IsValueType"/> value or <c>false</c> if
		/// <paramref name="self"/> is <c>null</c>
		/// </summary>
		/// <param name="self">this</param>
		/// <returns></returns>
		public static bool GetIsValueType([NotNullWhen(true)] this TypeSig? self) => self is not null && self.IsValueType;

		/// <summary>
		/// Gets the <see cref="TypeSig.IsPrimitive"/> value or <c>false</c> if
		/// <paramref name="self"/> is <c>null</c>
		/// </summary>
		/// <param name="self">this</param>
		/// <returns></returns>
		public static bool GetIsPrimitive([NotNullWhen(true)] this TypeSig? self) => self is not null && self.IsPrimitive;

		/// <summary>
		/// Gets the element type
		/// </summary>
		/// <param name="a">this</param>
		/// <returns>The element type</returns>
		public static ElementType GetElementType(this TypeSig? a) => a is null ? ElementType.End : a.ElementType;

		/// <summary>
		/// Checks if it's <c>void</c>, with or without modifiers. The CLR also treats <c>valuetype System.Void</c>
		/// (a token instead of <see cref="ElementType.Void"/>) as <c>void</c>: a method with that return type returns nothing.
		/// </summary>
		/// <param name="a">this</param>
		internal static bool IsSystemVoid(this TypeSig? a) {
			a = a.RemovePinnedAndModifiers();
			return a.GetElementType() == ElementType.Void ||
				a is ValueTypeSig { TypeDefOrRef: { } type } && type is not TypeSpec &&
				type.Name == systemVoidName && type.Namespace == systemVoidNamespace && type.DeclaringType is null && type.DefinitionAssembly.IsCorLib();
		}
		static readonly UTF8String systemVoidNamespace = new("System");
		static readonly UTF8String systemVoidName = new("Void");

		/// <summary>
		/// Gets the full name of the type
		/// </summary>
		/// <param name="a">this</param>
		/// <returns>Full name of the type</returns>
		public static string GetFullName(this TypeSig? a) => a is null ? string.Empty : a.FullName;

		/// <summary>
		/// Gets the name of the type
		/// </summary>
		/// <param name="a">this</param>
		/// <returns>Name of the type</returns>
		public static string GetName(this TypeSig? a) => a is null ? string.Empty : a.TypeName;

		/// <summary>
		/// Gets the namespace of the type
		/// </summary>
		/// <param name="a">this</param>
		/// <returns>Namespace of the type</returns>
		public static string GetNamespace(this TypeSig? a) => a is null ? string.Empty : a.Namespace;

		/// <summary>
		/// Returns the <see cref="ITypeDefOrRef"/> if it is a <see cref="TypeDefOrRefSig"/>.
		/// </summary>
		/// <param name="a">this</param>
		/// <returns>A <see cref="ITypeDefOrRef"/> or <c>null</c> if none found</returns>
		public static ITypeDefOrRef? TryGetTypeDefOrRef(this TypeSig? a) => (a.RemovePinnedAndModifiers() as TypeDefOrRefSig)?.TypeDefOrRef;

		/// <summary>
		/// Returns the <see cref="TypeRef"/> if it is a <see cref="TypeDefOrRefSig"/>.
		/// </summary>
		/// <param name="a">this</param>
		/// <returns>A <see cref="TypeRef"/> or <c>null</c> if none found</returns>
		public static TypeRef? TryGetTypeRef(this TypeSig? a) => (a.RemovePinnedAndModifiers() as TypeDefOrRefSig)?.TypeRef;

		/// <summary>
		/// Returns the <see cref="TypeDef"/> if it is a <see cref="TypeDefOrRefSig"/>.
		/// Nothing is resolved.
		/// </summary>
		/// <param name="a">this</param>
		/// <returns>A <see cref="TypeDef"/> or <c>null</c> if none found</returns>
		public static TypeDef? TryGetTypeDef(this TypeSig? a) => (a.RemovePinnedAndModifiers() as TypeDefOrRefSig)?.TypeDef;

		/// <summary>
		/// Returns the <see cref="TypeSpec"/> if it is a <see cref="TypeDefOrRefSig"/>.
		/// </summary>
		/// <param name="a">this</param>
		/// <returns>A <see cref="TypeSpec"/> or <c>null</c> if none found</returns>
		public static TypeSpec? TryGetTypeSpec(this TypeSig? a) => (a.RemovePinnedAndModifiers() as TypeDefOrRefSig)?.TypeSpec;
	}

	/// <summary>
	/// Base class for element types that are last in a type sig, ie.,
	/// <see cref="TypeDefOrRefSig"/>, <see cref="GenericSig"/>, <see cref="SentinelSig"/>,
	/// <see cref="FnPtrSig"/>, <see cref="GenericInstSig"/>
	/// </summary>
	public abstract class LeafSig : TypeSig {
		/// <inheritdoc/>
		public sealed override TypeSig? Next => null;
	}

	/// <summary>
	/// Wraps a <see cref="ITypeDefOrRef"/>
	/// </summary>
	public abstract class TypeDefOrRefSig : LeafSig {
		/// <summary>
		/// Gets the the <c>TypeDefOrRef</c>. It's never <c>null</c>, it's the invalid type reference
		/// (see <see cref="Extensions.IsInvalid(ICodedToken?)"/>) if it couldn't be read or if the
		/// constructor got <c>null</c>.
		/// </summary>
		public ITypeDefOrRef TypeDefOrRef { get; }

		/// <summary>
		/// Returns <c>true</c> if <see cref="TypeRef"/> != <c>null</c>
		/// </summary>
		[MemberNotNullWhen(true, nameof(TypeRef), nameof(TypeDefOrRef))]
		public bool IsTypeRef => TypeRef is not null;

		/// <summary>
		/// Returns <c>true</c> if <see cref="TypeDef"/> != <c>null</c>
		/// </summary>
		[MemberNotNullWhen(true, nameof(TypeDef), nameof(TypeDefOrRef))]
		public bool IsTypeDef => TypeDef is not null;

		/// <summary>
		/// Returns <c>true</c> if <see cref="TypeSpec"/> != <c>null</c>
		/// </summary>
		[MemberNotNullWhen(true, nameof(TypeSpec), nameof(TypeDefOrRef))]
		public bool IsTypeSpec => TypeSpec is not null;

		/// <summary>
		/// Gets the <see cref="TypeRef"/> or <c>null</c> if it's not a <see cref="TypeRef"/>
		/// </summary>
		public TypeRef? TypeRef => TypeDefOrRef as TypeRef;

		/// <summary>
		/// Gets the <see cref="TypeDef"/> or <c>null</c> if it's not a <see cref="TypeDef"/>
		/// </summary>
		public TypeDef? TypeDef => TypeDefOrRef as TypeDef;

		/// <summary>
		/// Gets the <see cref="TypeSpec"/> or <c>null</c> if it's not a <see cref="TypeSpec"/>
		/// </summary>
		public TypeSpec? TypeSpec => TypeDefOrRef as TypeSpec;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="typeDefOrRef">A <see cref="TypeRef"/>, <see cref="TypeDef"/> or
		/// a <see cref="TypeSpec"/>. <c>null</c> is the invalid type reference
		/// (see <see cref="Extensions.IsInvalid(ICodedToken?)"/>).</param>
		protected TypeDefOrRefSig(ITypeDefOrRef? typeDefOrRef) => TypeDefOrRef = InvalidTypeDefOrRef.IfNull(typeDefOrRef);
	}

	/// <summary>
	/// A core library type
	/// </summary>
	public sealed class CorLibTypeSig : TypeDefOrRefSig {
		readonly ElementType elementType;

		/// <summary>
		/// Gets the element type
		/// </summary>
		public override ElementType ElementType => elementType;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="corType">The type which must be a <see cref="TypeRef"/> or a
		/// <see cref="TypeDef"/>. <see cref="TypeSpec"/> and <c>null</c> are not allowed.</param>
		/// <param name="elementType">The type's element type: <see cref="ElementType.Void"/>,
		/// <see cref="ElementType.Boolean"/>, <see cref="ElementType.Char"/>, <see cref="ElementType.I1"/> -
		/// <see cref="ElementType.U8"/>, <see cref="ElementType.R4"/>, <see cref="ElementType.R8"/>,
		/// <see cref="ElementType.String"/>, <see cref="ElementType.TypedByRef"/>, <see cref="ElementType.I"/>,
		/// <see cref="ElementType.U"/> or <see cref="ElementType.Object"/></param>
		/// <exception cref="ArgumentException">If <paramref name="corType"/> isn't a <see cref="TypeRef"/> or a
		/// <see cref="TypeDef"/>, or <paramref name="elementType"/> isn't the element type of a corlib
		/// type</exception>
		public CorLibTypeSig(ITypeDefOrRef corType, ElementType elementType)
			: base(corType) {
			if (corType is not DotNet.TypeRef and not DotNet.TypeDef)
				throw new ArgumentException("corType must be a TypeDef or a TypeRef. null and TypeSpec are invalid inputs.");
			// Every other element type is the element type of another TypeSig class (eg. Array: ArraySig), and code
			// that reads or writes signatures casts the TypeSig to that class
			switch (elementType) {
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
				break;
			default:
				throw new ArgumentException($"{elementType} isn't the element type of a corlib type", nameof(elementType));
			}
			this.elementType = elementType;
		}
	}

	/// <summary>
	/// Base class for class/valuetype element types
	/// </summary>
	public abstract class ClassOrValueTypeSig : TypeDefOrRefSig {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="typeDefOrRef">A <see cref="ITypeDefOrRef"/></param>
		protected ClassOrValueTypeSig(ITypeDefOrRef? typeDefOrRef)
			: base(typeDefOrRef) {
		}
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.ValueType"/>
	/// </summary>
	public sealed class ValueTypeSig : ClassOrValueTypeSig {
		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.ValueType;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="typeDefOrRef">A <see cref="ITypeDefOrRef"/></param>
		public ValueTypeSig(ITypeDefOrRef? typeDefOrRef)
			: base(typeDefOrRef) {
		}
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.Class"/>
	/// </summary>
	public sealed class ClassSig : ClassOrValueTypeSig {
		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.Class;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="typeDefOrRef">A <see cref="ITypeDefOrRef"/></param>
		public ClassSig(ITypeDefOrRef? typeDefOrRef)
			: base(typeDefOrRef) {
		}
	}

	/// <summary>
	/// Generic method/type var base class
	/// </summary>
	public abstract class GenericSig : LeafSig {
		readonly ITypeOrMethodDef? genericParamProvider;

		/// <summary>
		/// <c>true</c> if it has an owner <see cref="TypeDef"/> or <see cref="MethodDef"/>
		/// </summary>
		public bool HasOwner => genericParamProvider is not null;

		/// <summary>
		/// <c>true</c> if it has an owner <see cref="TypeDef"/> (<see cref="OwnerType"/> is
		/// not <c>null</c>)
		/// </summary>
		[MemberNotNullWhen(true, nameof(OwnerType))]
		public bool HasOwnerType => OwnerType is not null;

		/// <summary>
		/// <c>true</c> if it has an owner <see cref="MethodDef"/> (<see cref="OwnerMethod"/> is
		/// not <c>null</c>)
		/// </summary>
		[MemberNotNullWhen(true, nameof(OwnerMethod))]
		public bool HasOwnerMethod => OwnerMethod is not null;

		/// <summary>
		/// Gets the owner type or <c>null</c> if the owner is a <see cref="MethodDef"/> or if it
		/// has no owner.
		/// </summary>
		public TypeDef? OwnerType => genericParamProvider as TypeDef;

		/// <summary>
		/// Gets the owner method or <c>null</c> if the owner is a <see cref="TypeDef"/> or if it
		/// has no owner.
		/// </summary>
		public MethodDef? OwnerMethod => genericParamProvider as MethodDef;

		/// <summary>
		/// Gets the generic param number
		/// </summary>
		public uint Number { get; }

		/// <summary>
		/// Gets the corresponding <see cref="dnlib.DotNet.GenericParam"/> or <c>null</c> if none exists.
		/// </summary>
		public GenericParam? GenericParam {
			get {
				var gpp = genericParamProvider;
				if (gpp is null)
					return null;
				var gps = gpp.GenericParameters;
				int count = gps.Count;
				for (int i = 0; i < count; i++) {
					var gp = gps[i];
					if (gp.SignatureNumber == Number)
						return gp;
				}
				return null;
			}
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="isTypeVar"><c>true</c> if it's a <c>Var</c>, <c>false</c> if it's a <c>MVar</c></param>
		/// <param name="number">Generic param number</param>
		protected GenericSig(bool isTypeVar, uint number)
			: this(isTypeVar, number, null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="isTypeVar"><c>true</c> if it's a <c>Var</c>, <c>false</c> if it's a <c>MVar</c></param>
		/// <param name="number">Generic param number</param>
		/// <param name="genericParamProvider">Owner method/type or <c>null</c></param>
		protected GenericSig(bool isTypeVar, uint number, ITypeOrMethodDef? genericParamProvider) {
			IsTypeVar = isTypeVar;
			Number = number;
			this.genericParamProvider = genericParamProvider;
		}

		/// <summary>
		/// Returns <c>true</c> if it's a <c>MVar</c> element type
		/// </summary>
		public bool IsMethodVar => !IsTypeVar;

		/// <summary>
		/// Returns <c>true</c> if it's a <c>Var</c> element type
		/// </summary>
		public bool IsTypeVar { get; }
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.Var"/>
	/// </summary>
	public sealed class GenericVar : GenericSig {
		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.Var;

		/// <inheritdoc/>
		public GenericVar(uint number)
			: base(true, number) {
		}

		/// <inheritdoc/>
		public GenericVar(int number)
			: base(true, (uint)number) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="number">Generic parameter number</param>
		/// <param name="genericParamProvider">Owner type or <c>null</c></param>
		public GenericVar(uint number, TypeDef? genericParamProvider)
			: base(true, number, genericParamProvider) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="number">Generic parameter number</param>
		/// <param name="genericParamProvider">Owner type or <c>null</c></param>
		public GenericVar(int number, TypeDef? genericParamProvider)
			: base(true, (uint)number, genericParamProvider) {
		}
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.MVar"/>
	/// </summary>
	public sealed class GenericMVar : GenericSig {
		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.MVar;

		/// <inheritdoc/>
		public GenericMVar(uint number)
			: base(false, number) {
		}

		/// <inheritdoc/>
		public GenericMVar(int number)
			: base(false, (uint)number) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="number">Generic parameter number</param>
		/// <param name="genericParamProvider">Owner method or <c>null</c></param>
		public GenericMVar(uint number, MethodDef? genericParamProvider)
			: base(false, number, genericParamProvider) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="number">Generic parameter number</param>
		/// <param name="genericParamProvider">Owner method or <c>null</c></param>
		public GenericMVar(int number, MethodDef? genericParamProvider)
			: base(false, (uint)number, genericParamProvider) {
		}
	}

	/// <summary>
	/// The invalid type, see <see cref="TypeSig.IsInvalid"/>. There's only one instance and it can't be changed.
	/// </summary>
	sealed class InvalidTypeSig : LeafSig, IInvalidMetadataObject {
		/// <summary>
		/// The only instance
		/// </summary>
		public static readonly InvalidTypeSig Instance = new();

		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.End;

		string IInvalidMetadataObject.InvalidObjectKind => "TypeSig";

		InvalidTypeSig() {
		}

		/// <summary>
		/// Returns <paramref name="type"/> or the invalid type if it's <c>null</c>
		/// </summary>
		/// <param name="type">A type or <c>null</c></param>
		public static TypeSig IfNull(TypeSig? type) => type ?? Instance;

		/// <summary>
		/// Returns <paramref name="type"/> or <c>null</c> if it's the invalid type. Used where a type is optional
		/// and <c>null</c> means that there's no type, eg. the type of a constant in a PDB.
		/// </summary>
		/// <param name="type">A type or <c>null</c></param>
		public static TypeSig? ToNull(TypeSig? type) => type is null || type.IsInvalid ? null : type;

		/// <summary>
		/// Creates a new list with all types, every <c>null</c> type is replaced with the invalid type
		/// </summary>
		/// <param name="types">Types</param>
		public static List<TypeSig> ToList(IEnumerable<TypeSig?> types) {
			var list = types is ICollection<TypeSig?> coll ? new List<TypeSig>(coll.Count) : [];
			foreach (var type in types)
				list.Add(type ?? Instance);
			return list;
		}
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.Sentinel"/>
	/// </summary>
	public sealed class SentinelSig : LeafSig {
		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.Sentinel;
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.VarZapSig"/>: a generic parameter of a type or of
	/// a method that is referenced by the rid of its <c>GenericParam</c> row. The CLR only uses it in its
	/// own signatures, but it also reads it in a method signature of a file: the type is then always the
	/// generic parameter itself, also in an instantiated type or method. It's not equal to a
	/// <see cref="GenericVar"/> or to a <see cref="GenericMVar"/> when signatures are compared, but it's
	/// equal to the <see cref="System.Type"/> of the generic parameter.
	/// </summary>
	public sealed class VarZapSig : LeafSig {
		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.VarZapSig;

		/// <summary>
		/// Gets/sets the rid of the <c>GenericParam</c> row. It's written as it is: it's not updated if
		/// the row gets another rid when the module is written.
		/// </summary>
		public uint GenericParamRid { get; set; }

		/// <summary>
		/// Gets the module that has the <c>GenericParam</c> row: the module that the signature was read from.
		/// Two instances are only equal if it's the same module.
		/// </summary>
		public ModuleDef OwnerModule { get; }

		/// <summary>
		/// Gets the generic parameter with rid <see cref="GenericParamRid"/> in <see cref="OwnerModule"/>,
		/// or <c>null</c> if the module wasn't read from a file or if it has no such row
		/// </summary>
		public GenericParam? GenericParam => OwnerModule is ModuleDefMD readerModule ? readerModule.ResolveGenericParam(GenericParamRid) : null;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="genericParamRid">Rid of the <c>GenericParam</c> row</param>
		/// <param name="ownerModule">The module that has the row</param>
		public VarZapSig(uint genericParamRid, ModuleDef ownerModule) {
			GenericParamRid = genericParamRid;
			OwnerModule = ownerModule;
		}
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.CanonZapSig"/>: <c>System.__Canon</c>. The CLR
	/// only uses it in its own signatures, but it also reads it in a method signature of a file. It's not
	/// equal to a reference to <c>System.__Canon</c> when signatures are compared, but it's equal to the
	/// <see cref="System.Type"/> <c>System.__Canon</c>.
	/// </summary>
	public sealed class CanonZapSig : LeafSig {
		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.CanonZapSig;

		/// <summary>
		/// Gets the module that owns this signature. <c>System.__Canon</c> is a class of its core library.
		/// </summary>
		public ModuleDef OwnerModule { get; }

		/// <summary>
		/// Gets a reference to <c>System.__Canon</c> in the core library of <see cref="OwnerModule"/>. The
		/// assembly and the scope of this signature are the ones of this reference.
		/// </summary>
		public TypeRef TypeRef => OwnerModule.CorLibTypes.GetTypeRef("System", "__Canon");

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="ownerModule">The module that owns this signature</param>
		public CanonZapSig(ModuleDef ownerModule) => OwnerModule = ownerModule;
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.FnPtr"/>
	/// </summary>
	public sealed class FnPtrSig : LeafSig {
		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.FnPtr;

		/// <summary>
		/// Gets the signature. Obsolete, use <see cref="MethodSig"/>.
		/// </summary>
		[Obsolete("Use " + nameof(MethodSig) + " instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public MethodSig Signature => MethodSig;

		/// <summary>
		/// Gets the <see cref="MethodSig"/>. It's never <c>null</c>: it's an invalid signature
		/// (see <see cref="CallingConventionSig.IsInvalid"/>) if it couldn't be read or if the constructor got
		/// <c>null</c>.
		/// </summary>
		public MethodSig MethodSig { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="signature">The method signature. If it's <c>null</c>, an invalid method signature is used
		/// (see <see cref="CallingConventionSig.IsInvalid"/>).</param>
		/// <exception cref="ArgumentException"><paramref name="signature"/> isn't a <see cref="dnlib.DotNet.MethodSig"/></exception>
		public FnPtrSig(CallingConventionSig? signature) {
			if (signature is not null and not dnlib.DotNet.MethodSig)
				throw new ArgumentException("The signature of a function pointer must be a MethodSig", nameof(signature));
			MethodSig = (MethodSig?)signature ?? MethodSig.CreateInvalid();
		}
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.GenericInst"/>
	/// </summary>
	public sealed class GenericInstSig : LeafSig {
		// null if there's no generic type: the property then creates a class whose type is the invalid type reference
		ClassOrValueTypeSig? genericType;

		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.GenericInst;

		/// <summary>
		/// Gets the generic type. It's never <c>null</c>: if it couldn't be read or if it's set to <c>null</c>,
		/// it's a <see cref="ClassSig"/> whose type is the invalid type reference
		/// (see <see cref="Extensions.IsInvalid(ICodedToken?)"/>).
		/// </summary>
		[AllowNull]
		public ClassOrValueTypeSig GenericType {
			get => genericType ?? InitializeInvalidGenericType();
			set => genericType = value;
		}

		ClassOrValueTypeSig InitializeInvalidGenericType() {
			// Every generic instance type has its own: a signature can be changed (eg. its rid) so it isn't shared
			// Don't read the field again: another thread could've written null to it
			var tmp = new ClassSig(InvalidTypeDefOrRef.Instance);
			return Interlocked.CompareExchange(ref genericType, tmp, null) ?? tmp;
		}

		/// <summary>
		/// Gets the generic arguments (it's never <c>null</c>)
		/// </summary>
		public IList<TypeSig> GenericArguments { get; }

		/// <summary>
		/// Default constructor
		/// </summary>
		public GenericInstSig() => GenericArguments = [];

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="genericType">The generic type</param>
		public GenericInstSig(ClassOrValueTypeSig? genericType) {
			this.genericType = genericType;
			GenericArguments = [];
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="genericType">The generic type</param>
		/// <param name="genArgCount">Number of generic arguments</param>
		public GenericInstSig(ClassOrValueTypeSig? genericType, uint genArgCount) {
			this.genericType = genericType;
			GenericArguments = new List<TypeSig>((int)genArgCount);
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="genericType">The generic type</param>
		/// <param name="genArgCount">Number of generic arguments</param>
		public GenericInstSig(ClassOrValueTypeSig? genericType, int genArgCount)
			: this(genericType, (uint)genArgCount) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="genericType">The generic type</param>
		/// <param name="genArg1">Generic argument #1</param>
		public GenericInstSig(ClassOrValueTypeSig? genericType, TypeSig? genArg1) {
			this.genericType = genericType;
			GenericArguments = [InvalidTypeSig.IfNull(genArg1)];
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="genericType">The generic type</param>
		/// <param name="genArg1">Generic argument #1</param>
		/// <param name="genArg2">Generic argument #2</param>
		public GenericInstSig(ClassOrValueTypeSig? genericType, TypeSig? genArg1, TypeSig? genArg2) {
			this.genericType = genericType;
			GenericArguments = [InvalidTypeSig.IfNull(genArg1), InvalidTypeSig.IfNull(genArg2)];
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="genericType">The generic type</param>
		/// <param name="genArg1">Generic argument #1</param>
		/// <param name="genArg2">Generic argument #2</param>
		/// <param name="genArg3">Generic argument #3</param>
		public GenericInstSig(ClassOrValueTypeSig? genericType, TypeSig? genArg1, TypeSig? genArg2, TypeSig? genArg3) {
			this.genericType = genericType;
			GenericArguments = [InvalidTypeSig.IfNull(genArg1), InvalidTypeSig.IfNull(genArg2), InvalidTypeSig.IfNull(genArg3)];
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="genericType">The generic type</param>
		/// <param name="genArgs">Generic arguments</param>
		public GenericInstSig(ClassOrValueTypeSig? genericType, params TypeSig?[] genArgs) {
			this.genericType = genericType;
			GenericArguments = InvalidTypeSig.ToList(genArgs);
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="genericType">The generic type</param>
		/// <param name="genArgs">Generic arguments</param>
		public GenericInstSig(ClassOrValueTypeSig? genericType, IEnumerable<TypeSig?> genArgs) {
			this.genericType = genericType;
			GenericArguments = InvalidTypeSig.ToList(genArgs);
		}
	}

	/// <summary>
	/// Base class of non-leaf element types
	/// </summary>
	public abstract class NonLeafSig : TypeSig {
		readonly TypeSig nextSig;

		/// <summary>
		/// Returns the wrapped element type. It's never <c>null</c>, it's the invalid type
		/// (see <see cref="TypeSig.IsInvalid"/>) if it couldn't be read or if <c>null</c> was passed to the constructor.
		/// </summary>
		public sealed override TypeSig Next => nextSig;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="nextSig">Next sig, <c>null</c> is the invalid type (see <see cref="TypeSig.IsInvalid"/>)</param>
		protected NonLeafSig(TypeSig? nextSig) => this.nextSig = InvalidTypeSig.IfNull(nextSig);
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.Ptr"/>
	/// </summary>
	public sealed class PtrSig : NonLeafSig {
		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.Ptr;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="nextSig">The next element type</param>
		public PtrSig(TypeSig? nextSig)
			: base(nextSig) {
		}
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.ByRef"/>
	/// </summary>
	public sealed class ByRefSig : NonLeafSig {
		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.ByRef;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="nextSig">The next element type</param>
		public ByRefSig(TypeSig? nextSig)
			: base(nextSig) {
		}
	}

	/// <summary>
	/// Array base class
	/// </summary>
	public abstract class ArraySigBase : NonLeafSig {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="arrayType">Array type</param>
		protected ArraySigBase(TypeSig? arrayType)
			: base(arrayType) {
		}

		/// <summary>
		/// <c>true</c> if it's a multi-dimensional array (i.e., <see cref="ArraySig"/>),
		/// and <c>false</c> if it's a single-dimensional array (i.e., <see cref="SZArraySig"/>)
		/// </summary>
		/// <seealso cref="IsSingleDimensional"/>
		public bool IsMultiDimensional => ElementType == ElementType.Array;

		/// <summary>
		/// <c>true</c> if it's a single-dimensional array (i.e., <see cref="SZArraySig"/>),
		/// and <c>false</c> if it's a multi-dimensional array (i.e., <see cref="ArraySig"/>)
		/// </summary>
		/// <see cref="IsMultiDimensional"/>
		public bool IsSingleDimensional => ElementType == ElementType.SZArray;

		/// <summary>
		/// Gets/sets the rank (number of dimensions). This can only be set if
		/// <see cref="IsMultiDimensional"/> is <c>true</c>
		/// </summary>
		public abstract uint Rank { get; set; }

		/// <summary>
		/// Gets all sizes. If it's a <see cref="SZArraySig"/>, then it will be an empty temporary
		/// list that is re-created every time this method is called.
		/// </summary>
		/// <returns>A list of sizes</returns>
		public abstract IList<uint> GetSizes();

		/// <summary>
		/// Gets all lower bounds. If it's a <see cref="SZArraySig"/>, then it will be an empty
		/// temporary list that is re-created every time this method is called.
		/// </summary>
		/// <returns>A list of lower bounds</returns>
		public abstract IList<int> GetLowerBounds();
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.Array"/>
	/// </summary>
	/// <seealso cref="SZArraySig"/>
	public sealed class ArraySig : ArraySigBase {
		uint rank;

		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.Array;

		/// <summary>
		/// Gets/sets the rank (max value is <c>0x1FFFFFFF</c>)
		/// </summary>
		public override uint Rank {
			get => rank;
			set => rank = value;
		}

		/// <summary>
		/// Gets all sizes (max elements is <c>0x1FFFFFFF</c>)
		/// </summary>
		public IList<uint> Sizes { get; }

		/// <summary>
		/// Gets all lower bounds (max elements is <c>0x1FFFFFFF</c>)
		/// </summary>
		public IList<int> LowerBounds { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="arrayType">Array type</param>
		public ArraySig(TypeSig? arrayType)
			: base(arrayType) {
			Sizes = [];
			LowerBounds = [];
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="arrayType">Array type</param>
		/// <param name="rank">Array rank</param>
		public ArraySig(TypeSig? arrayType, uint rank)
			: base(arrayType) {
			this.rank = rank;
			Sizes = [];
			LowerBounds = [];
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="arrayType">Array type</param>
		/// <param name="rank">Array rank</param>
		public ArraySig(TypeSig? arrayType, int rank)
			: this(arrayType, (uint)rank) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="arrayType">Array type</param>
		/// <param name="rank">Array rank</param>
		/// <param name="sizes">Sizes list. <c>This instance will be the owner of this list.</c></param>
		/// <param name="lowerBounds">Lower bounds list. <c>This instance will be the owner of this list.</c></param>
		public ArraySig(TypeSig? arrayType, uint rank, IEnumerable<uint> sizes, IEnumerable<int> lowerBounds)
			: base(arrayType) {
			this.rank = rank;
			Sizes = new List<uint>(sizes);
			LowerBounds = new List<int>(lowerBounds);
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="arrayType">Array type</param>
		/// <param name="rank">Array rank</param>
		/// <param name="sizes">Sizes list. <c>This instance will be the owner of this list.</c></param>
		/// <param name="lowerBounds">Lower bounds list. <c>This instance will be the owner of this list.</c></param>
		public ArraySig(TypeSig? arrayType, int rank, IEnumerable<uint> sizes, IEnumerable<int> lowerBounds)
			: this(arrayType, (uint)rank, sizes, lowerBounds) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="arrayType">Array type</param>
		/// <param name="rank">Array rank</param>
		/// <param name="sizes">Sizes list. <c>This instance will be the owner of this list.</c></param>
		/// <param name="lowerBounds">Lower bounds list. <c>This instance will be the owner of this list.</c></param>
		internal ArraySig(TypeSig? arrayType, uint rank, IList<uint> sizes, IList<int> lowerBounds)
			: base(arrayType) {
			this.rank = rank;
			Sizes = sizes;
			LowerBounds = lowerBounds;
		}

		/// <inheritdoc/>
		public override IList<uint> GetSizes() => Sizes;

		/// <inheritdoc/>
		public override IList<int> GetLowerBounds() => LowerBounds;
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.SZArray"/> (single dimension, zero lower bound array)
	/// </summary>
	/// <seealso cref="ArraySig"/>
	public sealed class SZArraySig : ArraySigBase {
		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.SZArray;

		/// <inheritdoc/>
		public override uint Rank {
			get => 1;
			set => throw new NotSupportedException();
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="nextSig">The next element type</param>
		public SZArraySig(TypeSig? nextSig)
			: base(nextSig) {
		}

		/// <inheritdoc/>
		public override IList<uint> GetSizes() => Array2.Empty<uint>();

		/// <inheritdoc/>
		public override IList<int> GetLowerBounds() => Array2.Empty<int>();
	}

	/// <summary>
	/// Base class for modifier type sigs
	/// </summary>
	public abstract class ModifierSig : NonLeafSig {
		/// <summary>
		/// Returns the modifier type. It's never <c>null</c>, it's the invalid type reference
		/// (see <see cref="Extensions.IsInvalid(ICodedToken?)"/>) if it couldn't be read or if the
		/// constructor got <c>null</c>.
		/// </summary>
		public ITypeDefOrRef Modifier { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="modifier">Modifier type</param>
		/// <param name="nextSig">The next element type</param>
		protected ModifierSig(ITypeDefOrRef? modifier, TypeSig? nextSig)
			: base(nextSig) => Modifier = InvalidTypeDefOrRef.IfNull(modifier);
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.CModReqd"/>
	/// </summary>
	public sealed class CModReqdSig : ModifierSig {
		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.CModReqd;

		/// <inheritdoc/>
		public CModReqdSig(ITypeDefOrRef? modifier, TypeSig? nextSig)
			: base(modifier, nextSig) {
		}
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.CModOpt"/>
	/// </summary>
	public sealed class CModOptSig : ModifierSig {
		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.CModOpt;

		/// <inheritdoc/>
		public CModOptSig(ITypeDefOrRef? modifier, TypeSig? nextSig)
			: base(modifier, nextSig) {
		}
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.Pinned"/>
	/// </summary>
	public sealed class PinnedSig : NonLeafSig {
		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.Pinned;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="nextSig">The next element type</param>
		public PinnedSig(TypeSig? nextSig)
			: base(nextSig) {
		}
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.ValueArray"/>
	/// </summary>
	public sealed class ValueArraySig : NonLeafSig {
		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.ValueArray;

		/// <summary>
		/// Gets/sets the size
		/// </summary>
		public uint Size { get; set; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="nextSig">The next element type</param>
		/// <param name="size">Size of the array</param>
		public ValueArraySig(TypeSig? nextSig, uint size)
			: base(nextSig) => Size = size;
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.Module"/>
	/// </summary>
	public sealed class ModuleSig : NonLeafSig {
		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.Module;

		/// <summary>
		/// Gets/sets the index
		/// </summary>
		public uint Index { get; set; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="index">Index</param>
		/// <param name="nextSig">The next element type</param>
		public ModuleSig(uint index, TypeSig? nextSig)
			: base(nextSig) => Index = index;
	}

	/// <summary>
	/// Represents a <see cref="dnlib.DotNet.ElementType.NativeValueTypeZapSig"/>: the native (unmanaged)
	/// view of the next type. The CLR only uses it in its own signatures, but it also reads it in a method
	/// signature of a file.
	/// </summary>
	public sealed class NativeValueTypeZapSig : NonLeafSig {
		/// <inheritdoc/>
		public override ElementType ElementType => ElementType.NativeValueTypeZapSig;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="nextSig">The next element type</param>
		public NativeValueTypeZapSig(TypeSig? nextSig)
			: base(nextSig) {
		}
	}
}
