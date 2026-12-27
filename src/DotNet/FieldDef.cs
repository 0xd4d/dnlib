// dnlib: See LICENSE.txt for more info

using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb;
using dnlib.PE;
using dnlib.Threading;

namespace dnlib.DotNet {
	/// <summary>
	/// A high-level representation of a row in the Field table
	/// </summary>
	public abstract class FieldDef : IHasConstant, IHasCustomAttribute, IHasFieldMarshal, IMemberForwarded, IHasCustomDebugInformation, IField, ITokenOperand, IMemberDef {
		/// <summary>
		/// The row id in its table
		/// </summary>
		protected uint rid;

		readonly NonRecursiveLock theLock = NonRecursiveLock.Create();

		/// <inheritdoc/>
		public MDToken MDToken => new(Table.Field, rid);

		/// <inheritdoc/>
		public uint Rid {
			get => rid;
			set => rid = value;
		}

		/// <inheritdoc/>
		public int HasConstantTag => 0;

		/// <inheritdoc/>
		public int HasCustomAttributeTag => 1;

		/// <inheritdoc/>
		public int HasFieldMarshalTag => 0;

		/// <inheritdoc/>
		public int MemberForwardedTag => 0;

		/// <summary>
		/// Gets all custom attributes
		/// </summary>
		public CustomAttributeCollection CustomAttributes {
			get {
				if (customAttributes is null)
					InitializeCustomAttributes();
				return customAttributes;
			}
		}
		/// <summary/>
		protected CustomAttributeCollection? customAttributes;
		/// <summary>Initializes <see cref="customAttributes"/></summary>
		[MemberNotNull(nameof(customAttributes))]
		protected virtual void InitializeCustomAttributes() =>
			Interlocked.CompareExchange(ref customAttributes, [], null);

		/// <inheritdoc/>
		public int HasCustomDebugInformationTag => 1;

		/// <inheritdoc/>
		public bool HasCustomDebugInfos => CustomDebugInfos.Count > 0;

		/// <summary>
		/// Gets all custom debug infos
		/// </summary>
		public IList<PdbCustomDebugInfo> CustomDebugInfos {
			get {
				if (customDebugInfos is null)
					InitializeCustomDebugInfos();
				return customDebugInfos;
			}
		}
		/// <summary/>
		protected IList<PdbCustomDebugInfo>? customDebugInfos;
		/// <summary>Initializes <see cref="customDebugInfos"/></summary>
		[MemberNotNull(nameof(customDebugInfos))]
		protected virtual void InitializeCustomDebugInfos() =>
			Interlocked.CompareExchange(ref customDebugInfos, [], null);

		/// <summary>
		/// From column Field.Flags
		/// </summary>
		public FieldAttributes Attributes {
			get => (FieldAttributes)attributes;
			set => attributes = (int)value;
		}
		/// <summary>Attributes</summary>
		protected int attributes;

		/// <summary>
		/// From column Field.Name
		/// </summary>
		[AllowNull]
		public UTF8String Name {
			get => name;
			set => name = UTF8String.EmptyIfNull(value);
		}
		/// <summary>Name. Never <c>null</c>: a subclass that writes it must use <see cref="UTF8String.Empty"/> instead of <c>null</c></summary>
		protected UTF8String name = UTF8String.Empty;

		/// <summary>
		/// From column Field.Signature. Obsolete, use <see cref="FieldSig"/>.
		/// </summary>
		[Obsolete("Use " + nameof(FieldSig) + " instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		[AllowNull]
		public FieldSig Signature {
			get => FieldSig;
			set => FieldSig = value;
		}
		/// <summary>The signature or <c>null</c> if there's no valid signature: the property then creates an invalid signature</summary>
		protected FieldSig? signature;

		/// <summary>
		/// Gets/sets the field layout offset
		/// </summary>
		public uint? FieldOffset {
			get {
				int state = fieldOffsetState;
				if (state == FieldOffsetState_NotInitialized)
					state = InitializeFieldOffset();
				// The state is read first (it's volatile). If another thread writes a new offset now, this
				// returns the old or the new offset, never a mix of both.
				return state == FieldOffsetState_HasValue ? fieldOffsetValue : null;
			}
			set {
				theLock.Enter();
				try {
					SetFieldOffset_NoLock(value);
				}
				finally {
					theLock.Exit();
				}
			}
		}
		// The offset isn't stored in a uint? field: it's read without the lock and a uint? isn't read or written
		// atomically, so the getter could see the HasValue of one write and the value of another one. The value
		// is written before the state says there's a value.
		uint fieldOffsetValue;
		volatile int fieldOffsetState;
		const int FieldOffsetState_NotInitialized = 0;
		const int FieldOffsetState_Null = 1;
		const int FieldOffsetState_HasValue = 2;

		int InitializeFieldOffset() {
			theLock.Enter();
			try {
				if (fieldOffsetState == FieldOffsetState_NotInitialized)
					SetFieldOffset_NoLock(GetFieldOffset_NoLock());
				return fieldOffsetState;
			}
			finally {
				theLock.Exit();
			}
		}

		void SetFieldOffset_NoLock(uint? value) {
			if (value is uint offset) {
				fieldOffsetValue = offset;
				fieldOffsetState = FieldOffsetState_HasValue;
			}
			else
				fieldOffsetState = FieldOffsetState_Null;
		}

		/// <summary>Called to initialize <see cref="FieldOffset"/></summary>
		protected virtual uint? GetFieldOffset_NoLock() => null;

		/// <inheritdoc/>
		public MarshalType? MarshalType {
			get {
				if (!marshalType_isInitialized)
					InitializeMarshalType();
				return marshalType;
			}
			set {
				theLock.Enter();
				try {
					marshalType = value;
					marshalType_isInitialized = true;
				}
				finally {
					theLock.Exit();
				}
			}
		}
		/// <summary/>
		protected MarshalType? marshalType;
		/// <summary/>
		protected volatile bool marshalType_isInitialized;

		void InitializeMarshalType() {
			theLock.Enter();
			try {
				if (marshalType_isInitialized)
					return;
				marshalType = GetMarshalType_NoLock();
				marshalType_isInitialized = true;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>Called to initialize <see cref="marshalType"/></summary>
		protected virtual MarshalType? GetMarshalType_NoLock() => null;

		/// <summary>Reset <see cref="MarshalType"/></summary>
		protected void ResetMarshalType() =>
			marshalType_isInitialized = false;

		/// <summary>
		/// Gets/sets the field RVA
		/// </summary>
		public RVA RVA {
			get {
				if (!rva_isInitialized)
					InitializeRVA();
				return rva;
			}
			set {
				theLock.Enter();
				try {
					rva = value;
					rva_isInitialized = true;
				}
				finally {
					theLock.Exit();
				}
			}
		}
		/// <summary/>
		protected RVA rva;
		/// <summary/>
		protected volatile bool rva_isInitialized;

		void InitializeRVA() {
			theLock.Enter();
			try {
				if (rva_isInitialized)
					return;
				rva = GetRVA_NoLock();
				rva_isInitialized = true;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>Called to initialize <see cref="rva"/></summary>
		protected virtual RVA GetRVA_NoLock() => 0;

		/// <summary>Reset <see cref="RVA"/></summary>
		protected void ResetRVA() => rva_isInitialized = false;

		/// <summary>
		/// Gets/sets the initial value. Be sure to set <see cref="HasFieldRVA"/> to <c>true</c> if
		/// you write to this field.
		/// </summary>
		public byte[]? InitialValue {
			get {
				if (!initialValue_isInitialized)
					InitializeInitialValue();
				return initialValue;
			}
			set {
				theLock.Enter();
				try {
					initialValue = value;
					IsInitialValueSet = true;
					initialValue_isInitialized = true;
				}
				finally {
					theLock.Exit();
				}
			}
		}
		/// <summary/>
		protected byte[]? initialValue;
		/// <summary/>
		protected volatile bool initialValue_isInitialized;

		/// <summary>
		/// <c>true</c> if <see cref="InitialValue"/> was set by the user, <c>false</c> if it's the value that was read
		/// </summary>
		internal bool IsInitialValueSet { get; private set; }

		void InitializeInitialValue() {
			bool isRead = TryReadInitialValue(out var value);
			theLock.Enter();
			try {
				if (initialValue_isInitialized)
					return;
				initialValue = isRead ? value : GetInitialValue_NoLock();
				initialValue_isInitialized = true;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>Called to initialize <see cref="initialValue"/></summary>
		protected virtual byte[]? GetInitialValue_NoLock() => null;

		// Called without the lock: the size of the data can depend on other properties of this field (its type can be a
		// struct with the same field) and on other fields, which have their own locks
		private protected virtual bool TryReadInitialValue(out byte[]? value) {
			value = null;
			return false;
		}

		/// <summary>Reset <see cref="InitialValue"/></summary>
		protected void ResetInitialValue() => initialValue_isInitialized = false;

		/// <inheritdoc/>
		public ImplMap? ImplMap {
			get {
				if (!implMap_isInitialized)
					InitializeImplMap();
				return implMap;
			}
			set {
				theLock.Enter();
				try {
					implMap = value;
					implMap_isInitialized = true;
				}
				finally {
					theLock.Exit();
				}
			}
		}
		/// <summary/>
		protected ImplMap? implMap;
		/// <summary/>
		protected volatile bool implMap_isInitialized;

		void InitializeImplMap() {
			theLock.Enter();
			try {
				if (implMap_isInitialized)
					return;
				implMap = GetImplMap_NoLock();
				implMap_isInitialized = true;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>Called to initialize <see cref="implMap"/></summary>
		protected virtual ImplMap? GetImplMap_NoLock() => null;

		/// <inheritdoc/>
		public Constant? Constant {
			get {
				if (!constant_isInitialized)
					InitializeConstant();
				return constant;
			}
			set {
				theLock.Enter();
				try {
					constant = value;
					constant_isInitialized = true;
				}
				finally {
					theLock.Exit();
				}
			}
		}
		/// <summary/>
		protected Constant? constant;
		/// <summary/>
		protected volatile bool constant_isInitialized;

		void InitializeConstant() {
			theLock.Enter();
			try {
				if (constant_isInitialized)
					return;
				constant = GetConstant_NoLock();
				constant_isInitialized = true;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>Called to initialize <see cref="constant"/></summary>
		protected virtual Constant? GetConstant_NoLock() => null;

		/// <summary>Reset <see cref="Constant"/></summary>
		protected void ResetConstant() => constant_isInitialized = false;

		/// <inheritdoc/>
		public bool HasCustomAttributes => customAttributes is CustomAttributeCollection cas ? cas.Count > 0 : HasCustomAttributes_NoCollection();

		// Called if the collection hasn't been created yet. A class that knows the answer without it
		// doesn't create it: most rows of a file have no custom attributes, and a collection for every
		// one of them that is only asked this question is a lot of memory.
		private protected virtual bool HasCustomAttributes_NoCollection() => CustomAttributes.Count > 0;

		/// <inheritdoc/>
		[MemberNotNullWhen(true, nameof(ImplMap))]
		public bool HasImplMap => ImplMap is not null;

		/// <summary>
		/// Gets/sets the declaring type (owner type)
		/// </summary>
		public TypeDef? DeclaringType {
			get => declaringType2;
			set {
				var currentDeclaringType = DeclaringType2;
				if (currentDeclaringType == value)
					return;
				currentDeclaringType?.Fields.Remove(this);   // Will set DeclaringType2 = null
				value?.Fields.Add(this);     // Will set DeclaringType2 = value
			}
		}

		/// <summary>
		/// Same as <see cref="DeclaringType"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public TypeDef DeclaringTypeOrThrow => OrThrowHelper.NotNullOptional(DeclaringType, nameof(DeclaringType));

#pragma warning disable RS0030 // Implements the OrThrow interface member
		ITypeDefOrRef IMemberRef.DeclaringTypeOrThrow => DeclaringTypeOrThrow;
#pragma warning restore RS0030

		/// <inheritdoc/>
		ITypeDefOrRef? IMemberRef.DeclaringType => declaringType2;

		/// <summary>
		/// Called by <see cref="DeclaringType"/> and should normally not be called by any user
		/// code. Use <see cref="DeclaringType"/> instead. Only call this if you must set the
		/// declaring type without inserting it in the declaring type's method list.
		/// </summary>
		public TypeDef? DeclaringType2 {
			get => declaringType2;
			set => declaringType2 = value;
		}
		/// <summary/>
		protected TypeDef? declaringType2;

		/// <summary>
		/// Gets/sets the <see cref="FieldSig"/> (column Field.Signature). It's never <c>null</c>: it's an invalid signature
		/// (see <see cref="CallingConventionSig.IsInvalid"/>) if it couldn't be read, if it isn't a field signature
		/// or if it was set to <c>null</c>.
		/// </summary>
		[AllowNull]
		public FieldSig FieldSig {
			get => signature ?? InitializeInvalidFieldSig();
			set => signature = value;
		}

		FieldSig InitializeInvalidFieldSig() {
			// Don't read the field again: another thread could've written null to it
			var tmp = FieldSig.CreateInvalid();
			return Interlocked.CompareExchange(ref signature, tmp, null) ?? tmp;
		}

#pragma warning disable RS0030 // Implements the OrThrow interface member
		FieldSig IField.FieldSigOrThrow => FieldSig;
#pragma warning restore RS0030

		/// <inheritdoc/>
		public ModuleDef? Module => declaringType2?.Module;

		/// <summary>
		/// Same as <see cref="Module"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public ModuleDef ModuleOrThrow => OrThrowHelper.NotNullOptional(Module, nameof(Module));

		bool IIsTypeOrMethod.IsType => false;
		bool IIsTypeOrMethod.IsMethod => false;
		bool IMemberRef.IsField => true;
		bool IMemberRef.IsTypeSpec => false;
		bool IMemberRef.IsTypeRef => false;
		bool IMemberRef.IsTypeDef => false;
		bool IMemberRef.IsMethodSpec => false;
		bool IMemberRef.IsMethodDef => false;
		bool IMemberRef.IsMemberRef => false;
		bool IMemberRef.IsFieldDef => true;
		bool IMemberRef.IsPropertyDef => false;
		bool IMemberRef.IsEventDef => false;
		bool IMemberRef.IsGenericParam => false;

		/// <summary>
		/// <c>true</c> if <see cref="FieldOffset"/> is not <c>null</c>
		/// </summary>
		[MemberNotNullWhen(true, nameof(FieldOffset))]
		public bool HasLayoutInfo => FieldOffset is not null;

		/// <summary>
		/// <c>true</c> if <see cref="Constant"/> is not <c>null</c>
		/// </summary>
		[MemberNotNullWhen(true, nameof(Constant))]
		public bool HasConstant => Constant is not null;

		/// <summary>
		/// Gets the constant element type or <see cref="dnlib.DotNet.ElementType.End"/> if there's no constant
		/// </summary>
		public ElementType ElementType {
			get {
				var c = Constant;
				return c is null ? ElementType.End : c.Type;
			}
		}

		/// <summary>
		/// <c>true</c> if <see cref="MarshalType"/> is not <c>null</c>
		/// </summary>
		[MemberNotNullWhen(true, nameof(MarshalType))]
		public bool HasMarshalType => MarshalType is not null;

		/// <summary>
		/// Gets/sets the field type. It's never <c>null</c>, it's the invalid type (see <see cref="TypeSig.IsInvalid"/>)
		/// if it couldn't be read or if it was set to <c>null</c>.
		/// </summary>
		[AllowNull]
		public TypeSig FieldType {
			get => FieldSig.Type;
			set => FieldSig.Type = value;
		}

		/// <summary>
		/// Modify <see cref="attributes"/> field: <see cref="attributes"/> =
		/// (<see cref="attributes"/> &amp; <paramref name="andMask"/>) | <paramref name="orMask"/>.
		/// </summary>
		/// <param name="andMask">Value to <c>AND</c></param>
		/// <param name="orMask">Value to OR</param>
		void ModifyAttributes(FieldAttributes andMask, FieldAttributes orMask) =>
			attributes = (attributes & (int)andMask) | (int)orMask;

		/// <summary>
		/// Set or clear flags in <see cref="attributes"/>
		/// </summary>
		/// <param name="set"><c>true</c> if flags should be set, <c>false</c> if flags should
		/// be cleared</param>
		/// <param name="flags">Flags to set or clear</param>
		void ModifyAttributes(bool set, FieldAttributes flags) {
			if (set)
				attributes |= (int)flags;
			else
				attributes &= ~(int)flags;
		}

		/// <summary>
		/// Gets/sets the field access
		/// </summary>
		public FieldAttributes Access {
			get => (FieldAttributes)attributes & FieldAttributes.FieldAccessMask;
			set => ModifyAttributes(~FieldAttributes.FieldAccessMask, value & FieldAttributes.FieldAccessMask);
		}

		/// <summary>
		/// <c>true</c> if <see cref="FieldAttributes.PrivateScope"/> is set
		/// </summary>
		public bool IsCompilerControlled => IsPrivateScope;

		/// <summary>
		/// <c>true</c> if <see cref="FieldAttributes.PrivateScope"/> is set
		/// </summary>
		public bool IsPrivateScope => ((FieldAttributes)attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.PrivateScope;

		/// <summary>
		/// <c>true</c> if <see cref="FieldAttributes.Private"/> is set
		/// </summary>
		public bool IsPrivate => ((FieldAttributes)attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.Private;

		/// <summary>
		/// <c>true</c> if <see cref="FieldAttributes.FamANDAssem"/> is set
		/// </summary>
		public bool IsFamilyAndAssembly => ((FieldAttributes)attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.FamANDAssem;

		/// <summary>
		/// <c>true</c> if <see cref="FieldAttributes.Assembly"/> is set
		/// </summary>
		public bool IsAssembly => ((FieldAttributes)attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.Assembly;

		/// <summary>
		/// <c>true</c> if <see cref="FieldAttributes.Family"/> is set
		/// </summary>
		public bool IsFamily => ((FieldAttributes)attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.Family;

		/// <summary>
		/// <c>true</c> if <see cref="FieldAttributes.FamORAssem"/> is set
		/// </summary>
		public bool IsFamilyOrAssembly => ((FieldAttributes)attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.FamORAssem;

		/// <summary>
		/// <c>true</c> if <see cref="FieldAttributes.Public"/> is set
		/// </summary>
		public bool IsPublic => ((FieldAttributes)attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.Public;

		/// <summary>
		/// Gets/sets the <see cref="FieldAttributes.Static"/> bit
		/// </summary>
		public bool IsStatic {
			get => ((FieldAttributes)attributes & FieldAttributes.Static) != 0;
			set => ModifyAttributes(value, FieldAttributes.Static);
		}

		/// <summary>
		/// Gets/sets the <see cref="FieldAttributes.InitOnly"/> bit
		/// </summary>
		public bool IsInitOnly {
			get => ((FieldAttributes)attributes & FieldAttributes.InitOnly) != 0;
			set => ModifyAttributes(value, FieldAttributes.InitOnly);
		}

		/// <summary>
		/// Gets/sets the <see cref="FieldAttributes.Literal"/> bit
		/// </summary>
		public bool IsLiteral {
			get => ((FieldAttributes)attributes & FieldAttributes.Literal) != 0;
			set => ModifyAttributes(value, FieldAttributes.Literal);
		}

		/// <summary>
		/// Gets/sets the <see cref="FieldAttributes.NotSerialized"/> bit
		/// </summary>
		public bool IsNotSerialized {
			get => ((FieldAttributes)attributes & FieldAttributes.NotSerialized) != 0;
			set => ModifyAttributes(value, FieldAttributes.NotSerialized);
		}

		/// <summary>
		/// Gets/sets the <see cref="FieldAttributes.SpecialName"/> bit
		/// </summary>
		public bool IsSpecialName {
			get => ((FieldAttributes)attributes & FieldAttributes.SpecialName) != 0;
			set => ModifyAttributes(value, FieldAttributes.SpecialName);
		}

		/// <summary>
		/// Gets/sets the <see cref="FieldAttributes.PinvokeImpl"/> bit
		/// </summary>
		public bool IsPinvokeImpl {
			get => ((FieldAttributes)attributes & FieldAttributes.PinvokeImpl) != 0;
			set => ModifyAttributes(value, FieldAttributes.PinvokeImpl);
		}

		/// <summary>
		/// Gets/sets the <see cref="FieldAttributes.RTSpecialName"/> bit
		/// </summary>
		public bool IsRuntimeSpecialName {
			get => ((FieldAttributes)attributes & FieldAttributes.RTSpecialName) != 0;
			set => ModifyAttributes(value, FieldAttributes.RTSpecialName);
		}

		/// <summary>
		/// Gets/sets the <see cref="FieldAttributes.HasFieldMarshal"/> bit
		/// </summary>
		public bool HasFieldMarshal {
			get => ((FieldAttributes)attributes & FieldAttributes.HasFieldMarshal) != 0;
			set => ModifyAttributes(value, FieldAttributes.HasFieldMarshal);
		}

		/// <summary>
		/// Gets/sets the <see cref="FieldAttributes.HasDefault"/> bit
		/// </summary>
		public bool HasDefault {
			get => ((FieldAttributes)attributes & FieldAttributes.HasDefault) != 0;
			set => ModifyAttributes(value, FieldAttributes.HasDefault);
		}

		/// <summary>
		/// Gets/sets the <see cref="FieldAttributes.HasFieldRVA"/> bit
		/// </summary>
		public bool HasFieldRVA {
			get => ((FieldAttributes)attributes & FieldAttributes.HasFieldRVA) != 0;
			set => ModifyAttributes(value, FieldAttributes.HasFieldRVA);
		}

		/// <summary>
		/// Returns the full name of this field
		/// </summary>
		public string FullName => FullNameFactory.FieldFullName(declaringType2?.FullName, name, FieldSig, null, null);

		/// <summary>
		/// Gets the size of this field in bytes or <c>0</c> if unknown.
		/// </summary>
		public uint GetFieldSize() {
			if (!GetFieldSize(out uint size))
				return 0;
			return size;
		}

		/// <summary>
		/// Gets the size of this field in bytes or <c>0</c> if unknown.
		/// </summary>
		/// <param name="size">Updated with size</param>
		/// <returns><c>true</c> if <paramref name="size"/> is valid, <c>false</c> otherwise</returns>
		public bool GetFieldSize(out uint size) => GetFieldSize(FieldSig, out size);

		/// <summary>
		/// Gets the size of this field in bytes or <c>0</c> if unknown.
		/// </summary>
		/// <param name="declaringType">The declaring type of <c>this</c>. Only used to get the pointer size.</param>
		/// <param name="fieldSig">The field signature of <c>this</c></param>
		/// <param name="size">Updated with size</param>
		/// <returns><c>true</c> if <paramref name="size"/> is valid, <c>false</c> otherwise</returns>
		[Obsolete("Use " + nameof(GetFieldSize) + "(FieldSig, out uint) or " + nameof(GetFieldSize) + "(FieldSig, int, out uint) instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		protected bool GetFieldSize(TypeDef? declaringType, FieldSig? fieldSig, out uint size) => GetFieldSize(fieldSig, ModuleDef.GetPointerSize(declaringType?.Module), out size);

		/// <summary>
		/// Gets the size of this field in bytes or <c>0</c> if unknown.
		/// </summary>
		/// <param name="declaringType">Not used</param>
		/// <param name="fieldSig">The field signature of <c>this</c></param>
		/// <param name="ptrSize">Size of a pointer</param>
		/// <param name="size">Updated with size</param>
		/// <returns><c>true</c> if <paramref name="size"/> is valid, <c>false</c> otherwise</returns>
		[Obsolete("Use " + nameof(GetFieldSize) + "(FieldSig, int, out uint) instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		protected bool GetFieldSize(TypeDef? declaringType, FieldSig? fieldSig, int ptrSize, out uint size) => GetFieldSize(fieldSig, ptrSize, out size);

		/// <summary>
		/// Gets the size of this field in bytes or <c>0</c> if unknown. The pointer size is the pointer size of the
		/// module of <see cref="DeclaringType"/>, or 8 if it has no module.
		/// </summary>
		/// <param name="fieldSig">The field signature of <c>this</c></param>
		/// <param name="size">Updated with size</param>
		/// <returns><c>true</c> if <paramref name="size"/> is valid, <c>false</c> otherwise</returns>
		protected bool GetFieldSize(FieldSig? fieldSig, out uint size) => GetFieldSize(fieldSig, ModuleDef.GetPointerSize(declaringType2?.Module), out size);

		/// <summary>
		/// Gets the size of this field in bytes or <c>0</c> if unknown.
		/// </summary>
		/// <param name="fieldSig">The field signature of <c>this</c></param>
		/// <param name="ptrSize">Size of a pointer</param>
		/// <param name="size">Updated with size</param>
		/// <returns><c>true</c> if <paramref name="size"/> is valid, <c>false</c> otherwise</returns>
		protected bool GetFieldSize(FieldSig? fieldSig, int ptrSize, out uint size) => GetFieldSize(fieldSig, ptrSize, out size, out _);

		/// <summary>
		/// Gets the number of bytes that this field has in the runtime that needs most of them, eg. a pointer has 8 bytes. It's
		/// 0 if it's unknown.
		/// </summary>
		internal uint GetMaxFieldSize() => GetFieldSize(FieldSig, 8, out _, out uint maxSize) ? maxSize : 0;

		// maxSize can be bigger than size: it's also big enough for .NET Framework
		private protected bool GetFieldSize(FieldSig? fieldSig, int ptrSize, out uint size, out uint maxSize) =>
			FieldSizeCalculator.TryGetSize(fieldSig?.Type, ptrSize, declaringType2?.Module, out size, out maxSize);

		// The packing size can be bigger if it's an auto layout type (the CLR ignores it), and a bigger alignment could be bigger
		// than the file alignment
		const uint MaxDataAlignment = 128;

		/// <summary>
		/// Gets the alignment that the data of this field (<see cref="InitialValue"/>) needs
		/// </summary>
		internal uint GetDataAlignment() => GetDataAlignment(FieldSig);

		private protected uint GetDataAlignment(FieldSig? fieldSig) {
			var type = fieldSig?.Type.RemovePinnedAndModifiers();
			int size = type is null ? -1 : type.ElementType.GetPrimitiveSize(ModuleDef.GetPointerSize(declaringType2?.Module));
			if (size > 0)
				return (uint)size;
			return GetDataAlignment((type as TypeDefOrRefSig)?.TypeDef?.ClassLayout?.PackingSize ?? 0);
		}

		// The packing size of a type is the max alignment of its fields. 0 is the default packing size.
		private protected static uint GetDataAlignment(ushort packingSize) =>
			packingSize == 0 ? 8 : Utils.RoundToNextPowerOfTwo(Math.Min(packingSize, MaxDataAlignment));

		/// <inheritdoc/>
		public override string ToString() => FullName;
	}

	/// <summary>
	/// A Field row created by the user and not present in the original .NET file
	/// </summary>
	public class FieldDefUser : FieldDef {
		/// <summary>
		/// Default constructor
		/// </summary>
		public FieldDefUser() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		public FieldDefUser(UTF8String? name)
			: this(name, null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="signature">Signature</param>
		public FieldDefUser(UTF8String? name, FieldSig? signature)
			: this(name, signature, 0) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="signature">Signature</param>
		/// <param name="attributes">Flags</param>
		public FieldDefUser(UTF8String? name, FieldSig? signature, FieldAttributes attributes) {
			this.name = UTF8String.EmptyIfNull(name);
			this.signature = signature;
			this.attributes = (int)attributes;
		}
	}

	/// <summary>
	/// Created from a row in the Field table
	/// </summary>
	sealed class FieldDefMD : FieldDef, IMDTokenProviderMD {
		internal ModuleDefMD ReaderModule { get; }

		readonly FieldAttributes origAttributes;

		/// <inheritdoc/>
		public uint OrigRid { get; }

		private protected override bool HasCustomAttributes_NoCollection() {
			// The collection is created if it won't be empty: the rows are only searched for once
			var tmp = ReaderModule.TryCreateCustomAttributeCollection(Table.Field, OrigRid);
			if (tmp is null)
				return false;
			return (Interlocked.CompareExchange(ref customAttributes, tmp, null) ?? tmp).Count > 0;
		}

		/// <inheritdoc/>
		protected override void InitializeCustomAttributes() {
			var tmp = ReaderModule.CreateCustomAttributeCollection(Table.Field, OrigRid);
			Interlocked.CompareExchange(ref customAttributes, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeCustomDebugInfos() {
			var list = new List<PdbCustomDebugInfo>();
			ReaderModule.InitializeCustomDebugInfos(new MDToken(MDToken.Table, OrigRid), new GenericParamContext(declaringType2), list);
			Interlocked.CompareExchange(ref customDebugInfos, list, null);
		}

		/// <inheritdoc/>
		protected override uint? GetFieldOffset_NoLock() {
			if (ReaderModule.TablesStream.TryReadFieldLayoutRow(ReaderModule.Metadata.GetFieldLayoutRid(OrigRid), out var row))
				return row.OffSet;
			return null;
		}

		/// <inheritdoc/>
		protected override MarshalType? GetMarshalType_NoLock() =>
			ReaderModule.ReadMarshalType(Table.Field, OrigRid, new GenericParamContext(declaringType2));

		/// <inheritdoc/>
		protected override RVA GetRVA_NoLock() {
			GetFieldRVA_NoLock(out var rva2);
			return rva2;
		}

		private protected override bool TryReadInitialValue(out byte[]? value) {
			value = GetFieldRVA_NoLock(out var rva2) ? ReadInitialValue(rva2) : null;
			// The runtime reads the headers at the image base. The writer writes RVA 0 again if this is still the value.
			// Two threads can be here, they must return the same array.
			if (rva2 == 0 && value is not null)
				value = Interlocked.CompareExchange(ref initialValueAtImageBase, value, null) ?? value;
			return true;
		}

		/// <summary>
		/// <c>true</c> if the field that was read has data but the size of the field isn't known, eg. its type can't be
		/// resolved
		/// </summary>
		/// <param name="dataRva">Updated with the original address of the data</param>
		internal bool HasDataOfUnknownSize(out RVA dataRva) => GetFieldRVA_NoLock(out dataRva) && dataRva != 0 && !GetFieldSize(out _);

		/// <summary>
		/// Reads the data if <see cref="HasDataOfUnknownSize"/> is <c>true</c>. It can be more than the data of the field.
		/// </summary>
		/// <returns>The data or <c>null</c> if the RVA is invalid</returns>
		internal byte[]? ReadDataOfUnknownSize() => GetFieldRVA_NoLock(out var rva2) ? ReaderModule.ReadDataUpToNextItem(rva2) : null;

		/// <summary>
		/// Reads the data again if the size of the field wasn't known when <see cref="FieldDef.InitialValue"/> was read, eg.
		/// the assembly with its type can be resolved now
		/// </summary>
		/// <returns>The data or <c>null</c> if the size was known, is still unknown or if the RVA is invalid</returns>
		internal byte[]? ReadInitialValueAgain() => wasSizeUnknown && GetFieldRVA_NoLock(out var rva2) && rva2 != 0 ? ReadInitialValue(rva2) : null;
		volatile bool wasSizeUnknown;

		// The initial value of a field at RVA 0 (eg. C++/CLI's __ImageBase: its address is the module's address)
		byte[]? initialValueAtImageBase;

		/// <summary>
		/// <c>true</c> if the field's RVA is 0 (the image base) and <paramref name="initialValue"/> is the value that
		/// was read there (it wasn't replaced)
		/// </summary>
		internal bool IsInitialValueAtImageBase(byte[] initialValue) => initialValueAtImageBase is byte[] value && ReferenceEquals(value, initialValue);

		/// <summary>
		/// RVA of the data of the field that was read, or 0 if it has none
		/// </summary>
		internal uint OrigDataRva =>
			ReaderModule.TablesStream.TryReadFieldRVARow(ReaderModule.Metadata.GetFieldRVARid(OrigRid), out var row) ? row.RVA : 0;

		/// <summary>
		/// Checks whether <see cref="FieldDef.InitialValue"/> isn't the data of the field that was read (it's
		/// <paramref name="origDataRva"/>) anymore. The array can be the original one if the user changed it.
		/// </summary>
		internal bool HasNewInitialValue(RVA origDataRva) {
			if (!initialValue_isInitialized)
				return false;
			var value = InitialValue;
			// If it's the start of the old data, it's only a new value if the user removed the last bytes. If the type of the field is
			// also smaller, the rest of the data isn't a part of the field.
			if (value is not null && Utils.Equals(value, ReaderModule.ReadDataAt(origDataRva, value.Length)))
				return IsInitialValueSet && GetFieldSize(out uint size) && (uint)value.Length < size;
			// It can also be null because the size of the type wasn't known when it was read
			if (value is null && !IsInitialValueSet)
				return false;
			return !Utils.Equals(value, ReadInitialValue(origDataRva));
		}

		/// <summary>
		/// Checks whether a new value isn't bigger than the old value. <see cref="FieldDef.InitialValue"/> can have some bytes after the
		/// value of the field. They're not written, so they must be the bytes that are already there.
		/// </summary>
		internal bool FitsInOrigData(byte[] value, RVA origDataRva, uint origSize) {
			if ((uint)value.Length <= origSize)
				return true;
			if (ReaderModule.ReadDataAt(origDataRva, value.Length) is not byte[] data)
				return false;
			for (int i = (int)origSize; i < value.Length; i++) {
				if (value[i] != data[i])
					return false;
			}
			return true;
		}

		/// <summary>
		/// Gets the size and alignment of the data of the field that was read. <see cref="FieldDef.GetFieldSize()"/> and
		/// <see cref="FieldDef.GetDataAlignment()"/> use the new type if the user changed the type of the field or the layout of the type.
		/// </summary>
		internal bool TryGetOrigDataLayout(out uint size, out uint alignment) {
			size = 0;
			alignment = 1;
			if (!ReaderModule.TablesStream.TryReadFieldRow(OrigRid, out var row))
				return false;
			var sig = ReaderModule.ReadSignature(row.Signature, new GenericParamContext(declaringType2)) as FieldSig;
			alignment = GetDataAlignment(sig);
			if (sig?.Type.RemovePinnedAndModifiers() is TypeDefOrRefSig { TypeDef: TypeDefMD type } && type.ReaderModule == ReaderModule &&
				ReaderModule.TablesStream.TryReadClassLayoutRow(ReaderModule.Metadata.GetClassLayoutRid(type.OrigRid), out var layoutRow)) {
				alignment = GetDataAlignment(layoutRow.PackingSize);
				if (layoutRow.ClassSize != 0 && layoutRow.ClassSize != type.ClassLayout?.ClassSize) {
					size = layoutRow.ClassSize;
					return true;
				}
			}
			return GetFieldSize(sig, out size);
		}

		/// <summary>
		/// <c>true</c> if the data of the field that was read is in a writable section
		/// </summary>
		internal bool IsOrigDataWritable =>
			ReaderModule.TablesStream.TryReadFieldRVARow(ReaderModule.Metadata.GetFieldRVARid(OrigRid), out var row) && row.RVA != 0 &&
			(ReaderModule.Metadata.PEImage as PEImage)?.ToImageSectionHeader((RVA)row.RVA) is { } section && (section.Characteristics & 0x80000000) != 0;

		/// <summary>
		/// <c>true</c> if each thread has its own copy of the data of the field that was read, see
		/// <see cref="Writer.ThreadLocalStorageDirectory.IsThreadLocalData"/>
		/// </summary>
		internal bool IsOrigDataThreadLocal =>
			ReaderModule.TablesStream.TryReadFieldRVARow(ReaderModule.Metadata.GetFieldRVARid(OrigRid), out var row) && row.RVA != 0 &&
			Writer.ThreadLocalStorageDirectory.IsThreadLocalData(ReaderModule.Metadata, row.RVA);

		/// <summary>
		/// <c>true</c> if the field that was read has <see cref="FieldAttributes.HasFieldRVA"/> and no <c>FieldRVA</c>
		/// row (the runtime fails to load the type of such a static field)
		/// </summary>
		internal bool IsFieldRVARowMissing =>
			(origAttributes & FieldAttributes.HasFieldRVA) != 0 &&
			!ReaderModule.TablesStream.TryReadFieldRVARow(ReaderModule.Metadata.GetFieldRVARid(OrigRid), out _);

		/// <inheritdoc/>
		protected override ImplMap? GetImplMap_NoLock() =>
			ReaderModule.ResolveImplMap(ReaderModule.Metadata.GetImplMapRid(Table.Field, OrigRid));

		/// <inheritdoc/>
		protected override Constant? GetConstant_NoLock() =>
			ReaderModule.ResolveConstant(ReaderModule.Metadata.GetConstantRid(Table.Field, OrigRid));

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="readerModule">The module which contains this <c>Field</c> row</param>
		/// <param name="rid">Row ID</param>
		public FieldDefMD(ModuleDefMD readerModule, uint rid) {
			OrigRid = rid;
			this.rid = rid;
			ReaderModule = readerModule;
			bool b = readerModule.TablesStream.TryReadFieldRow(OrigRid, out var row);
			Debug2.Assert(b);
			name = readerModule.StringsStream.ReadNoNull(row.Name);
			attributes = row.Flags;
			origAttributes = (FieldAttributes)attributes;
			declaringType2 = readerModule.GetOwnerType(this);
			// null if it can't be read or if it's not a field signature: it's then an invalid signature
			signature = readerModule.ReadSignature(row.Signature, new GenericParamContext(declaringType2)) as FieldSig;
		}

		internal FieldDefMD InitializeAll() {
			// CustomAttributes and InitialValue aren't initialized: this is called by the owner's list (holding its lock)
			// when there's more than one owner, and reading a CA (eg. an enum's fields) or the initial value (its size can
			// depend on the declaring type's fields) can read other lists (recursive lock).
			MemberMDInitializer.Initialize(Attributes);
			MemberMDInitializer.Initialize(Name);
			MemberMDInitializer.Initialize(FieldSig);
			MemberMDInitializer.Initialize(FieldOffset);
			MemberMDInitializer.Initialize(MarshalType);
			MemberMDInitializer.Initialize(RVA);
			MemberMDInitializer.Initialize(ImplMap);
			MemberMDInitializer.Initialize(Constant);
			MemberMDInitializer.Initialize(DeclaringType);
			return this;
		}

		bool GetFieldRVA_NoLock(out RVA rva) {
			if ((origAttributes & FieldAttributes.HasFieldRVA) == 0) {
				rva = 0;
				return false;
			}
			if (!ReaderModule.TablesStream.TryReadFieldRVARow(ReaderModule.Metadata.GetFieldRVARid(OrigRid), out var row)) {
				rva = 0;
				return false;
			}
			rva = (RVA)row.RVA;
			return true;
		}

		byte[]? ReadInitialValue(RVA rva) {
			if (!GetFieldSize(signature, ModuleDef.GetPointerSize(declaringType2?.Module), out uint size, out uint maxSize)) {
				wasSizeUnknown = true;
				return null;
			}
			if (size >= int.MaxValue)
				return null;
			// Too much data is harmless, but the data is lost if there's too little of it
			if (maxSize > size && ReaderModule.ReadDataAtOnce(rva, (int)maxSize) is byte[] maxData)
				return maxData;
			var data = ReaderModule.ReadDataAtOnce(rva, (int)size);
			// The data of a pointer in an AnyCPU module can have 4 bytes at the end of the image: a 32-bit process can read it.
			// The rest is 0, the writer needs data that has the size of the field.
			if (data is null && GetFieldSize(signature, 4, out uint size32) && size32 < size) {
				data = ReaderModule.ReadDataAtOnce(rva, (int)size32);
				if (data is not null)
					Array.Resize(ref data, (int)size);
			}
			return data;
		}
	}
}
