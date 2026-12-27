// dnlib: See LICENSE.txt for more info

using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb;
using dnlib.Threading;

namespace dnlib.DotNet {
	/// <summary>
	/// A high-level representation of a row in the Property table
	/// </summary>
	public abstract class PropertyDef : IHasConstant, IHasCustomAttribute, IHasSemantic, IHasCustomDebugInformation, IFullName, IMemberDef {
		/// <summary>
		/// The row id in its table
		/// </summary>
		protected uint rid;

		readonly NonRecursiveLock theLock = NonRecursiveLock.Create();

		/// <inheritdoc/>
		public MDToken MDToken => new(Table.Property, rid);

		/// <inheritdoc/>
		public uint Rid {
			get => rid;
			set => rid = value;
		}

		/// <inheritdoc/>
		public int HasConstantTag => 2;

		/// <inheritdoc/>
		public int HasCustomAttributeTag => 9;

		/// <inheritdoc/>
		public int HasSemanticTag => 1;

		/// <summary>
		/// From column Property.PropFlags
		/// </summary>
		public PropertyAttributes Attributes {
			get => (PropertyAttributes)attributes;
			set => attributes = (int)value;
		}
		/// <summary>Attributes</summary>
		protected int attributes;

		/// <summary>
		/// From column Property.Name
		/// </summary>
		[AllowNull]
		public UTF8String Name {
			get => name;
			set => name = UTF8String.EmptyIfNull(value);
		}
		/// <summary>Name. Never <c>null</c>: a subclass that writes it must use <see cref="UTF8String.Empty"/> instead of <c>null</c></summary>
		protected UTF8String name = UTF8String.Empty;

		/// <summary>
		/// From column Property.Type. Obsolete, use <see cref="PropertySig"/>.
		/// </summary>
		[Obsolete("Use " + nameof(PropertySig) + " instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		[AllowNull]
		public PropertySig Type {
			get => PropertySig;
			set => PropertySig = value;
		}
		/// <summary>The signature or <c>null</c> if there's no valid signature: the property then creates an invalid signature</summary>
		protected PropertySig? type;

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
		public int HasCustomDebugInformationTag => 9;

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
		/// Gets/sets the getter method. If there is more than one (see <see cref="GetMethods"/>), it is the last one:
		/// the one that System.Reflection returns. Writing <c>null</c> will clear all get methods.
		/// </summary>
		public MethodDef? GetMethod {
			get {
				if (!propertyMethods_isInitialized)
					InitializePropertyMethods();
				return getMethods!.Count == 0 ? null : getMethods[getMethods.Count - 1];
			}
			set {
				if (!propertyMethods_isInitialized)
					InitializePropertyMethods();
				if (value is null)
					getMethods!.Clear();
				else if (getMethods!.Count == 0)
					getMethods.Add(value);
				else
					getMethods[getMethods.Count - 1] = value;
			}
		}

		/// <summary>
		/// Gets/sets the setter method. If there is more than one (see <see cref="SetMethods"/>), it is the last one:
		/// the one that System.Reflection returns. Writing <c>null</c> will clear all set methods.
		/// </summary>
		public MethodDef? SetMethod {
			get {
				if (!propertyMethods_isInitialized)
					InitializePropertyMethods();
				return setMethods!.Count == 0 ? null : setMethods[setMethods.Count - 1];
			}
			set {
				if (!propertyMethods_isInitialized)
					InitializePropertyMethods();
				if (value is null)
					setMethods!.Clear();
				else if (setMethods!.Count == 0)
					setMethods.Add(value);
				else
					setMethods[setMethods.Count - 1] = value;
			}
		}

		/// <summary>
		/// Gets all getter methods
		/// </summary>
		public IList<MethodDef> GetMethods {
			get {
				if (!propertyMethods_isInitialized)
					InitializePropertyMethods();
				return getMethods!;
			}
		}

		/// <summary>
		/// Gets all setter methods
		/// </summary>
		public IList<MethodDef> SetMethods {
			get {
				if (!propertyMethods_isInitialized)
					InitializePropertyMethods();
				return setMethods!;
			}
		}

		/// <summary>
		/// Gets the other methods
		/// </summary>
		public IList<MethodDef> OtherMethods {
			get {
				// ResetMethods() could write null to it after the flag was read
				if (propertyMethods_isInitialized && otherMethods is IList<MethodDef> list)
					return list;
				return InitializePropertyMethods();
			}
		}

		IList<MethodDef> InitializePropertyMethods() {
			theLock.Enter();
			try {
				if (propertyMethods_isInitialized)
					return otherMethods!;
				if (otherMethods is null)
					InitializePropertyMethods_NoLock();
				// A derived class could forget one of them
				getMethods ??= [];
				setMethods ??= [];
				otherMethods ??= [];
				// Must be last: it's a volatile write (a release), so a thread that reads true (a volatile read,
				// an acquire) also sees the 3 lists. Without it, on ARM64 (and other CPUs with a weak memory
				// model), another thread could see the flag (or otherMethods) but not getMethods/setMethods.
				propertyMethods_isInitialized = true;
				return otherMethods;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>
		/// Initializes <see cref="otherMethods"/>, <see cref="getMethods"/>,
		/// and <see cref="setMethods"/>.
		/// </summary>
		[MemberNotNull(nameof(otherMethods))]
		protected virtual void InitializePropertyMethods_NoLock() {
			getMethods = [];
			setMethods = [];
			otherMethods = [];
		}

		/// <summary/>
		protected IList<MethodDef>? getMethods;
		/// <summary/>
		protected IList<MethodDef>? setMethods;
		/// <summary/>
		protected IList<MethodDef>? otherMethods;
		// true if getMethods, setMethods and otherMethods are initialized. It's the only field that the getters
		// read before the lock, see InitializePropertyMethods()
		volatile bool propertyMethods_isInitialized;

		/// <summary>Reset <see cref="GetMethods"/>, <see cref="SetMethods"/>, <see cref="OtherMethods"/></summary>
		protected void ResetMethods() {
			// Both are written under the lock: a thread that initializes the methods at the same time must
			// not see only one of the writes, or the methods would never be read again
			theLock.Enter();
			try {
				propertyMethods_isInitialized = false;
				otherMethods = null;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>
		/// <c>true</c> if there are no methods attached to this property
		/// </summary>
		public bool IsEmpty =>
			// The first property access initializes the other fields we access here
			GetMethods.Count == 0 &&
			setMethods!.Count == 0 &&
			otherMethods!.Count == 0;

		/// <inheritdoc/>
		public bool HasCustomAttributes => customAttributes is CustomAttributeCollection cas ? cas.Count > 0 : HasCustomAttributes_NoCollection();

		// Called if the collection hasn't been created yet. A class that knows the answer without it
		// doesn't create it: most rows of a file have no custom attributes, and a collection for every
		// one of them that is only asked this question is a lot of memory.
		private protected virtual bool HasCustomAttributes_NoCollection() => CustomAttributes.Count > 0;

		/// <summary>
		/// <c>true</c> if <see cref="OtherMethods"/> is not empty
		/// </summary>
		public bool HasOtherMethods => OtherMethods.Count > 0;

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
		/// Gets/sets the property sig (column Property.Type). It's never <c>null</c>: it's an invalid signature
		/// (see <see cref="CallingConventionSig.IsInvalid"/>) if it couldn't be read, if it isn't a property signature
		/// or if it was set to <c>null</c>.
		/// </summary>
		[AllowNull]
		public PropertySig PropertySig {
			get => type ?? InitializeInvalidPropertySig();
			set => type = value;
		}

		PropertySig InitializeInvalidPropertySig() {
			// Don't read the field again: another thread could've written null to it
			var tmp = PropertySig.CreateInvalid();
			return Interlocked.CompareExchange(ref type, tmp, null) ?? tmp;
		}

		/// <summary>
		/// Gets/sets the declaring type (owner type)
		/// </summary>
		public TypeDef? DeclaringType {
			get => declaringType2;
			set {
				var currentDeclaringType = DeclaringType2;
				if (currentDeclaringType == value)
					return;
				currentDeclaringType?.Properties.Remove(this);   // Will set DeclaringType2 = null
				value?.Properties.Add(this); // Will set DeclaringType2 = value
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

		/// <inheritdoc/>
		public ModuleDef? Module => declaringType2?.Module;

		/// <summary>
		/// Same as <see cref="Module"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public ModuleDef ModuleOrThrow => OrThrowHelper.NotNullOptional(Module, nameof(Module));

		/// <summary>
		/// Gets the full name of the property
		/// </summary>
		public string FullName => FullNameFactory.PropertyFullName(declaringType2?.FullName, name, PropertySig, null, null);

		bool IIsTypeOrMethod.IsType => false;
		bool IIsTypeOrMethod.IsMethod => false;
		bool IMemberRef.IsField => false;
		bool IMemberRef.IsTypeSpec => false;
		bool IMemberRef.IsTypeRef => false;
		bool IMemberRef.IsTypeDef => false;
		bool IMemberRef.IsMethodSpec => false;
		bool IMemberRef.IsMethodDef => false;
		bool IMemberRef.IsMemberRef => false;
		bool IMemberRef.IsFieldDef => false;
		bool IMemberRef.IsPropertyDef => true;
		bool IMemberRef.IsEventDef => false;
		bool IMemberRef.IsGenericParam => false;

		/// <summary>
		/// Set or clear flags in <see cref="attributes"/>
		/// </summary>
		/// <param name="set"><c>true</c> if flags should be set, <c>false</c> if flags should
		/// be cleared</param>
		/// <param name="flags">Flags to set or clear</param>
		void ModifyAttributes(bool set, PropertyAttributes flags) {
			if (set)
				attributes |= (int)flags;
			else
				attributes &= ~(int)flags;
		}

		/// <summary>
		/// Gets/sets the <see cref="PropertyAttributes.SpecialName"/> bit
		/// </summary>
		public bool IsSpecialName {
			get => ((PropertyAttributes)attributes & PropertyAttributes.SpecialName) != 0;
			set => ModifyAttributes(value, PropertyAttributes.SpecialName);
		}

		/// <summary>
		/// Gets/sets the <see cref="PropertyAttributes.RTSpecialName"/> bit
		/// </summary>
		public bool IsRuntimeSpecialName {
			get => ((PropertyAttributes)attributes & PropertyAttributes.RTSpecialName) != 0;
			set => ModifyAttributes(value, PropertyAttributes.RTSpecialName);
		}

		/// <summary>
		/// Gets/sets the <see cref="PropertyAttributes.HasDefault"/> bit
		/// </summary>
		public bool HasDefault {
			get => ((PropertyAttributes)attributes & PropertyAttributes.HasDefault) != 0;
			set => ModifyAttributes(value, PropertyAttributes.HasDefault);
		}

		/// <inheritdoc/>
		public override string ToString() => FullName;
	}

	/// <summary>
	/// A Property row created by the user and not present in the original .NET file
	/// </summary>
	public class PropertyDefUser : PropertyDef {
		/// <summary>
		/// Default constructor
		/// </summary>
		public PropertyDefUser() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		public PropertyDefUser(UTF8String? name)
			: this(name, null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="sig">Property signature</param>
		public PropertyDefUser(UTF8String? name, PropertySig? sig)
			: this(name, sig, 0) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="sig">Property signature</param>
		/// <param name="flags">Flags</param>
		public PropertyDefUser(UTF8String? name, PropertySig? sig, PropertyAttributes flags) {
			this.name = UTF8String.EmptyIfNull(name);
			type = sig;
			attributes = (int)flags;
		}
	}

	/// <summary>
	/// Created from a row in the Property table
	/// </summary>
	sealed class PropertyDefMD : PropertyDef, IMDTokenProviderMD {
		internal ModuleDefMD ReaderModule { get; }

		/// <inheritdoc/>
		public uint OrigRid { get; }

		/// <inheritdoc/>
		protected override Constant? GetConstant_NoLock() => ReaderModule.ResolveConstant(ReaderModule.Metadata.GetConstantRid(Table.Property, OrigRid));

		private protected override bool HasCustomAttributes_NoCollection() {
			// The collection is created if it won't be empty: the rows are only searched for once
			var tmp = ReaderModule.TryCreateCustomAttributeCollection(Table.Property, OrigRid);
			if (tmp is null)
				return false;
			return (Interlocked.CompareExchange(ref customAttributes, tmp, null) ?? tmp).Count > 0;
		}

		/// <inheritdoc/>
		protected override void InitializeCustomAttributes() {
			var tmp = ReaderModule.CreateCustomAttributeCollection(Table.Property, OrigRid);
			Interlocked.CompareExchange(ref customAttributes, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeCustomDebugInfos() {
			var list = new List<PdbCustomDebugInfo>();
			ReaderModule.InitializeCustomDebugInfos(new MDToken(MDToken.Table, OrigRid), new GenericParamContext(declaringType2), list);
			Interlocked.CompareExchange(ref customDebugInfos, list, null);
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="readerModule">The module which contains this <c>Property</c> row</param>
		/// <param name="rid">Row ID</param>
		public PropertyDefMD(ModuleDefMD readerModule, uint rid) {
			OrigRid = rid;
			this.rid = rid;
			ReaderModule = readerModule;
			bool b = readerModule.TablesStream.TryReadPropertyRow(OrigRid, out var row);
			Debug2.Assert(b);
			attributes = row.PropFlags;
			name = readerModule.StringsStream.ReadNoNull(row.Name);
			declaringType2 = readerModule.GetOwnerType(this);
			// null if it can't be read: it's then an invalid signature
			type = SignatureReader.ReadPropertySig(readerModule, row.Type, new GenericParamContext(declaringType2)) as PropertySig;
			// A sentinel has no meaning in the signature of a property: the CLR ignores one sentinel before any type
			// (SigParser::SkipAnyVASentinel()), so the property has all the params
			if (type is { ParamsAfterSentinel: { } paramsAfterSentinel } propertySig) {
				foreach (var param in paramsAfterSentinel)
					propertySig.Params.Add(param);
				propertySig.ParamsAfterSentinel = null;
			}
		}

		internal PropertyDefMD InitializeAll() {
			MemberMDInitializer.Initialize(Attributes);
			MemberMDInitializer.Initialize(Name);
			MemberMDInitializer.Initialize(PropertySig);
			MemberMDInitializer.Initialize(Constant);
			// CustomAttributes isn't initialized: this is called by the owner's list (holding its lock) when there's more
			// than one owner, and reading a CA can read other lists, eg. an enum's fields (recursive lock).
			MemberMDInitializer.Initialize(GetMethod);
			MemberMDInitializer.Initialize(SetMethod);
			MemberMDInitializer.Initialize(OtherMethods);
			MemberMDInitializer.Initialize(DeclaringType);
			return this;
		}

		/// <summary>
		/// <c>true</c> if the property was moved to another type (or removed) before its methods were read. They could've been
		/// removed too, and code that doesn't use them doesn't know that they exist.
		/// </summary>
		internal bool WasMovedBeforeRead { get; private set; }

		/// <inheritdoc/>
		protected override void InitializePropertyMethods_NoLock() {
			if (otherMethods is not null)
				return;
			IList<MethodDef> newOtherMethods;
			IList<MethodDef> newGetMethods, newSetMethods;
			// The property could've been moved to another type since the module was loaded
			var origDeclaringType = declaringType2 is null ? null : ReaderModule.GetOwnerType(this) ?? declaringType2;
			WasMovedBeforeRead = origDeclaringType != declaringType2;
			if (origDeclaringType is not TypeDefMD dt) {
				newGetMethods = [];
				newSetMethods = [];
				newOtherMethods = [];
			}
			else
				dt.InitializeProperty(this, out newGetMethods, out newSetMethods, out newOtherMethods);
			getMethods = newGetMethods;
			setMethods = newSetMethods;
			otherMethods = newOtherMethods;
		}
	}
}
