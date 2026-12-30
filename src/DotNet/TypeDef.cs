// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;
using dnlib.Utils;
using dnlib.DotNet.MD;
using dnlib.DotNet.Emit;
using dnlib.Threading;
using dnlib.DotNet.Pdb;
using System.Diagnostics;

namespace dnlib.DotNet {
	/// <summary>
	/// A high-level representation of a row in the TypeDef table
	/// </summary>
	public abstract class TypeDef : ITypeDefOrRef, IHasCustomAttribute, IHasDeclSecurity, IMemberRefParent, ITypeOrMethodDef, IHasCustomDebugInformation, IListListener<FieldDef>, IListListener<MethodDef>, IListListener<TypeDef>, IListListener<EventDef>, IListListener<PropertyDef>, IListListener<GenericParam>, IMemberRefResolver, IMemberDef {
		/// <summary>
		/// The row id in its table
		/// </summary>
		protected uint rid;

		readonly NonRecursiveLock theLock = NonRecursiveLock.Create();

		/// <inheritdoc/>
		public MDToken MDToken => new(Table.TypeDef, rid);

		/// <inheritdoc/>
		public uint Rid {
			get => rid;
			set => rid = value;
		}

		/// <inheritdoc/>
		public int TypeDefOrRefTag => 0;

		/// <inheritdoc/>
		public int HasCustomAttributeTag => 3;

		/// <inheritdoc/>
		public int HasDeclSecurityTag => 0;

		/// <inheritdoc/>
		public int MemberRefParentTag => 0;

		/// <inheritdoc/>
		public int TypeOrMethodDefTag => 0;

		/// <inheritdoc/>
		int IGenericParameterProvider.NumberOfGenericParameters => GenericParameters.Count;

		/// <inheritdoc/>
		string IType.TypeName => Name;

		/// <inheritdoc/>
		public string ReflectionName => FullNameFactory.Name(this, true, null);

		/// <inheritdoc/>
		string IType.Namespace => Namespace;

		/// <inheritdoc/>
		public string ReflectionNamespace => FullNameFactory.Namespace(this, true, null);

		/// <inheritdoc/>
		public string FullName => FullNameFactory.FullName(this, false, null, null);

		/// <inheritdoc/>
		public string ReflectionFullName => FullNameFactory.FullName(this, true, null, null);

		/// <inheritdoc/>
		public string AssemblyQualifiedName => FullNameFactory.AssemblyQualifiedName(this, null, null);

		/// <inheritdoc/>
		public IAssembly? DefinitionAssembly => FullNameFactory.DefinitionAssembly(this);

		/// <inheritdoc/>
		public IScope? Scope => Module;

		/// <inheritdoc/>
		public ITypeDefOrRef ScopeType => this;

		/// <summary>
		/// Always returns <c>false</c> since a <see cref="TypeDef"/> does not contain any
		/// <see cref="GenericVar"/> or <see cref="GenericMVar"/>.
		/// </summary>
		public bool ContainsGenericParameter => false;

		/// <inheritdoc/>
		public ModuleDef? Module => FullNameFactory.OwnerModule(this);

		/// <summary>
		/// Same as <see cref="Module"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public ModuleDef ModuleOrThrow => OrThrowHelper.NotNullOptional(Module, nameof(Module));

		/// <summary>
		/// Gets/sets the owner module
		/// </summary>
		internal ModuleDef? Module2 {
			get {
				if (!module2_isInitialized)
					InitializeModule2();
				return module2;
			}
			set {
				theLock.Enter();
				try {
					module2 = value;
					module2_isInitialized = true;
				}
				finally {
					theLock.Exit();
				}
			}
		}
		/// <summary/>
		protected ModuleDef? module2;
		/// <summary/>
		protected volatile bool module2_isInitialized;

		void InitializeModule2() {
			theLock.Enter();
			try {
				if (module2_isInitialized)
					return;
				module2 = GetModule2_NoLock();
				module2_isInitialized = true;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>Called to initialize <see cref="module2"/></summary>
		protected virtual ModuleDef? GetModule2_NoLock() => null;

		bool IIsTypeOrMethod.IsType => true;
		bool IIsTypeOrMethod.IsMethod => false;
		bool IMemberRef.IsField => false;
		bool IMemberRef.IsTypeSpec => false;
		bool IMemberRef.IsTypeRef => false;
		bool IMemberRef.IsTypeDef => true;
		bool IMemberRef.IsMethodSpec => false;
		bool IMemberRef.IsMethodDef => false;
		bool IMemberRef.IsMemberRef => false;
		bool IMemberRef.IsFieldDef => false;
		bool IMemberRef.IsPropertyDef => false;
		bool IMemberRef.IsEventDef => false;
		bool IMemberRef.IsGenericParam => false;

		/// <summary>
		/// From column TypeDef.Flags
		/// </summary>
		public TypeAttributes Attributes {
			get => unchecked((TypeAttributes)attributes);
			set => attributes = unchecked((int)value);
		}
		/// <summary>Attributes</summary>
		protected int attributes;

		/// <summary>
		/// From column TypeDef.Name
		/// </summary>
		[AllowNull]
		public UTF8String Name {
			get => name;
			set => name = UTF8String.EmptyIfNull(value);
		}
		/// <summary>Name. Never <c>null</c>: a subclass that writes it must use <see cref="UTF8String.Empty"/> instead of <c>null</c></summary>
		protected UTF8String name = UTF8String.Empty;

		/// <summary>
		/// From column TypeDef.Namespace
		/// </summary>
		[AllowNull]
		public UTF8String Namespace {
			get => @namespace;
			set => @namespace = UTF8String.EmptyIfNull(value);
		}
		/// <summary>Name</summary>
		protected UTF8String @namespace = UTF8String.Empty;

		/// <summary>
		/// From column TypeDef.Extends
		/// </summary>
		public ITypeDefOrRef? BaseType {
			get {
				if (!baseType_isInitialized)
					InitializeBaseType();
				return baseType;
			}
			set {
				theLock.Enter();
				try {
					baseType = value;
					baseType_isInitialized = true;
				}
				finally {
					theLock.Exit();
				}
			}
		}
		/// <summary/>
		protected ITypeDefOrRef? baseType;
		/// <summary/>
		protected volatile bool baseType_isInitialized;

		void InitializeBaseType() {
			theLock.Enter();
			try {
				if (baseType_isInitialized)
					return;
				baseType = GetBaseType_NoLock();
				baseType_isInitialized = true;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>Called to initialize <see cref="baseType"/></summary>
		protected virtual ITypeDefOrRef? GetBaseType_NoLock() => null;

		/// <summary>Reset <see cref="BaseType"/></summary>
		protected void ResetBaseType() => baseType_isInitialized = false;

		/// <summary>
		/// From column TypeDef.FieldList
		/// </summary>
		public IList<FieldDef> Fields {
			get {
				if (fields is null)
					InitializeFields();
				return fields;
			}
		}
		/// <summary/>
		protected LazyList<FieldDef>? fields;
		/// <summary>Initializes <see cref="fields"/></summary>
		[MemberNotNull(nameof(fields))]
		protected virtual void InitializeFields() =>
			Interlocked.CompareExchange(ref fields, new(this), null);

		/// <summary>
		/// From column TypeDef.MethodList
		/// </summary>
		public IList<MethodDef> Methods {
			get {
				if (methods is null)
					InitializeMethods();
				return methods;
			}
		}
		/// <summary/>
		protected LazyList<MethodDef>? methods;
		/// <summary>Initializes <see cref="methods"/></summary>
		[MemberNotNull(nameof(methods))]
		protected virtual void InitializeMethods() =>
			Interlocked.CompareExchange(ref methods, new(this), null);

		/// <inheritdoc/>
		public IList<GenericParam> GenericParameters {
			get {
				if (genericParameters is null)
					InitializeGenericParameters();
				return genericParameters;
			}
		}
		/// <summary/>
		protected LazyList<GenericParam>? genericParameters;
		/// <summary>Initializes <see cref="genericParameters"/></summary>
		[MemberNotNull(nameof(genericParameters))]
		protected virtual void InitializeGenericParameters() =>
			Interlocked.CompareExchange(ref genericParameters, new(this), null);

		/// <summary>
		/// Gets the interfaces
		/// </summary>
		public IList<InterfaceImpl> Interfaces {
			get {
				if (interfaces is null)
					InitializeInterfaces();
				return interfaces;
			}
		}
		/// <summary/>
		protected IList<InterfaceImpl>? interfaces;
		/// <summary>Initializes <see cref="interfaces"/></summary>
		[MemberNotNull(nameof(interfaces))]
		protected virtual void InitializeInterfaces() =>
			Interlocked.CompareExchange(ref interfaces, [], null);

		/// <inheritdoc/>
		public IList<DeclSecurity> DeclSecurities {
			get {
				if (declSecurities is null)
					InitializeDeclSecurities();
				return declSecurities;
			}
		}
		/// <summary/>
		protected IList<DeclSecurity>? declSecurities;
		/// <summary>Initializes <see cref="declSecurities"/></summary>
		[MemberNotNull(nameof(declSecurities))]
		protected virtual void InitializeDeclSecurities() =>
			Interlocked.CompareExchange(ref declSecurities, [], null);

		/// <summary>
		/// Gets/sets the class layout
		/// </summary>
		public ClassLayout? ClassLayout {
			get {
				if (!classLayout_isInitialized)
					InitializeClassLayout();
				return classLayout;
			}
			set {
				theLock.Enter();
				try {
					classLayout = value;
					classLayout_isInitialized = true;
				}
				finally {
					theLock.Exit();
				}
			}
		}
		/// <summary/>
		protected ClassLayout? classLayout;
		/// <summary/>
		protected volatile bool classLayout_isInitialized;

		void InitializeClassLayout() {
			theLock.Enter();
			try {
				if (classLayout_isInitialized)
					return;
				classLayout = GetClassLayout_NoLock();
				classLayout_isInitialized = true;
			}
			finally {
				theLock.Exit();
			}
		}
		ClassLayout GetOrCreateClassLayout() {
			var cl = ClassLayout;
			if (cl is not null)
				return cl;
			// Don't read the field again: another thread could've written null to it
			var tmp = new ClassLayoutUser(0, 0);
			return Interlocked.CompareExchange(ref classLayout, tmp, null) ?? tmp;
		}

		/// <summary>Called to initialize <see cref="classLayout"/></summary>
		protected virtual ClassLayout? GetClassLayout_NoLock() => null;

		/// <inheritdoc/>
		public bool HasDeclSecurities => declSecurities is IList<DeclSecurity> list ? list.Count > 0 : HasDeclSecurities_NoList();

		// Called if the list hasn't been created yet. A class that knows the answer without it doesn't
		// create it (see HasCustomAttributes_NoCollection()): almost no row has security attributes.
		private protected virtual bool HasDeclSecurities_NoList() => DeclSecurities.Count > 0;

		/// <summary>
		/// Gets/sets the enclosing type. It's <c>null</c> if this isn't a nested class.
		/// </summary>
		public TypeDef? DeclaringType {
			get {
				if (!declaringType2_isInitialized)
					InitializeDeclaringType2();
				return declaringType2;
			}
			set {
				var currentDeclaringType = DeclaringType2;
				if (currentDeclaringType == value)
					return;
				currentDeclaringType?.NestedTypes.Remove(this);  // Will set DeclaringType2 = null
				value?.NestedTypes.Add(this);        // Will set DeclaringType2 = value

				// Make sure this is clear. Will be set whenever it's inserted into ModulDef.Types
				Module2 = null;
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
		ITypeDefOrRef? IMemberRef.DeclaringType => DeclaringType;

		/// <summary>
		/// Called by <see cref="DeclaringType"/> and should normally not be called by any user
		/// code. Use <see cref="DeclaringType"/> instead. Only call this if you must set the
		/// declaring type without inserting it in the declaring type's method list.
		/// </summary>
		public TypeDef? DeclaringType2 {
			get {
				if (!declaringType2_isInitialized)
					InitializeDeclaringType2();
				return declaringType2;
			}
			set {
				theLock.Enter();
				try {
					declaringType2 = value;
					declaringType2_isInitialized = true;
				}
				finally {
					theLock.Exit();
				}
			}
		}
		/// <summary/>
		protected TypeDef? declaringType2;
		/// <summary/>
		protected volatile bool declaringType2_isInitialized;

		void InitializeDeclaringType2() {
			theLock.Enter();
			try {
				if (declaringType2_isInitialized)
					return;
				declaringType2 = GetDeclaringType2_NoLock();
				declaringType2_isInitialized = true;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>Called to initialize <see cref="declaringType2"/></summary>
		protected virtual TypeDef? GetDeclaringType2_NoLock() => null;

		/// <summary>
		/// Gets all the nested types
		/// </summary>
		public IList<TypeDef> NestedTypes {
			get {
				if (nestedTypes is null)
					InitializeNestedTypes();
				return nestedTypes;
			}
		}
		/// <summary/>
		protected LazyList<TypeDef>? nestedTypes;
		/// <summary>Initializes <see cref="nestedTypes"/></summary>
		[MemberNotNull(nameof(nestedTypes))]
		protected virtual void InitializeNestedTypes() =>
			Interlocked.CompareExchange(ref nestedTypes, new(this), null);

		/// <summary>
		/// Gets all events
		/// </summary>
		public IList<EventDef> Events {
			get {
				if (events is null)
					InitializeEvents();
				return events;
			}
		}
		/// <summary/>
		protected LazyList<EventDef>? events;
		/// <summary>Initializes <see cref="events"/></summary>
		[MemberNotNull(nameof(events))]
		protected virtual void InitializeEvents() =>
			Interlocked.CompareExchange(ref events, new(this), null);

		/// <summary>
		/// Gets all properties
		/// </summary>
		public IList<PropertyDef> Properties {
			get {
				if (properties is null)
					InitializeProperties();
				return properties;
			}
		}
		/// <summary/>
		protected LazyList<PropertyDef>? properties;
		/// <summary>Initializes <see cref="properties"/></summary>
		[MemberNotNull(nameof(properties))]
		protected virtual void InitializeProperties() =>
			Interlocked.CompareExchange(ref properties, new(this), null);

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
		public bool HasCustomAttributes => customAttributes is CustomAttributeCollection cas ? cas.Count > 0 : HasCustomAttributes_NoCollection();

		// Called if the collection hasn't been created yet. A class that knows the answer without it
		// doesn't create it: most rows of a file have no custom attributes, and a collection for every
		// one of them that is only asked this question is a lot of memory.
		private protected virtual bool HasCustomAttributes_NoCollection() => CustomAttributes.Count > 0;

		/// <inheritdoc/>
		public int HasCustomDebugInformationTag => 3;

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
		/// <c>true</c> if there's at least one <see cref="FieldDef"/> in <see cref="Fields"/>
		/// </summary>
		public bool HasFields => Fields.Count > 0;

		/// <summary>
		/// <c>true</c> if there's at least one <see cref="MethodDef"/> in <see cref="Methods"/>
		/// </summary>
		public bool HasMethods => Methods.Count > 0;

		/// <summary>
		/// <c>true</c> if there's at least one <see cref="GenericParam"/> in <see cref="GenericParameters"/>
		/// </summary>
		public bool HasGenericParameters => genericParameters is LazyList<GenericParam> list ? list.Count > 0 : HasGenericParameters_NoList();

		// Called if the list hasn't been created yet. A class that knows the answer without it doesn't
		// create it (see HasCustomAttributes_NoCollection()).
		private protected virtual bool HasGenericParameters_NoList() => GenericParameters.Count > 0;

		/// <summary>
		/// <c>true</c> if there's at least one <see cref="EventDef"/> in <see cref="Events"/>
		/// </summary>
		public bool HasEvents => Events.Count > 0;

		/// <summary>
		/// <c>true</c> if there's at least one <see cref="PropertyDef"/> in <see cref="Properties"/>
		/// </summary>
		public bool HasProperties => Properties.Count > 0;

		/// <summary>
		/// <c>true</c> if there's at least one <see cref="TypeDef"/> in <see cref="NestedTypes"/>
		/// </summary>
		public bool HasNestedTypes => NestedTypes.Count > 0;

		/// <summary>
		/// <c>true</c> if there's at least one <see cref="InterfaceImpl"/> in <see cref="Interfaces"/>
		/// </summary>
		public bool HasInterfaces => Interfaces.Count > 0;

		/// <summary>
		/// <c>true</c> if <see cref="ClassLayout"/> is not <c>null</c>
		/// </summary>
		[MemberNotNullWhen(true, nameof(ClassLayout))]
		public bool HasClassLayout => ClassLayout is not null;

		/// <summary>
		/// Gets/sets the packing size. If you write to this property but <see cref="ClassLayout"/>
		/// is <c>null</c>, it will be created. The value <see cref="ushort.MaxValue"/> is returned
		/// if <see cref="ClassLayout"/> is <c>null</c>.
		/// </summary>
		public ushort PackingSize {
			get {
				var cl = ClassLayout;
				return cl is null ? ushort.MaxValue : cl.PackingSize;
			}
			set {
				var cl = GetOrCreateClassLayout();
				cl.PackingSize = value;
			}
		}

		/// <summary>
		/// Gets/sets the class size. If you write to this property but <see cref="ClassLayout"/>
		/// is <c>null</c>, it will be created. The value <see cref="uint.MaxValue"/> is returned
		/// if <see cref="ClassLayout"/> is <c>null</c>.
		/// </summary>
		public uint ClassSize {
			get {
				var cl = ClassLayout;
				return cl is null ? uint.MaxValue : cl.ClassSize;
			}
			set {
				var cl = GetOrCreateClassLayout();
				cl.ClassSize = value;
			}
		}

		/// <inheritdoc/>
		public bool IsValueType {
			get {
				// Don't include abstract since value types can be abstract without throwing at runtime
				// Also don't check for sealed, since the CLR doesn't throw at runtime
				if ((Attributes & TypeAttributes.ClassSemanticsMask) != TypeAttributes.Class)
					return false;
				var baseType = BaseType;
				if (baseType is null)
					return false;
				if (!IsCorLibType(baseType, valueTypeString, enumString))
					return false;

				if (!DefinitionAssembly.IsCorLib())
					return true;
				return !(Name == enumString && Namespace == systemString);
			}
		}

		// Checks if a base type is the core library's System.<name1> or System.<name2>
		internal static bool IsCorLibType(ITypeDefOrRef baseType, UTF8String name1, UTF8String? name2 = null) {
			// The CLR also loads a generic instance without type arguments, and ignores custom modifiers before it. Only Mono
			// loads a type whose base type is a TypeSpec with the signature `class System.ValueType`.
			if (baseType is TypeSpec ts) {
				var sig = ts.TypeSig.RemoveModifiers();
				if (sig is GenericInstSig { GenericArguments.Count: 0 } genericInstSig)
					sig = genericInstSig.GenericType;
				if (sig is not ClassOrValueTypeSig { TypeDefOrRef: { } type })
					return false;
				baseType = type;
			}

			// PERF: Don't allocate a System.String by calling FullName etc.
			UTF8String baseName, baseNamespace;
			var baseTr = baseType as TypeRef;
			if (baseTr is not null) {
				baseName = baseTr.Name;
				baseNamespace = baseTr.Namespace;
			}
			else {
				if (baseType is not TypeDef baseTd)
					return false;
				baseName = baseTd.Name;
				baseNamespace = baseTd.Namespace;
			}
			if (baseNamespace != systemString)
				return false;
			if (baseName != name1 && (name2 is null || baseName != name2))
				return false;

			if (baseType.DefinitionAssembly.IsCorLib())
				return true;
			// It's rarely another assembly: it (or this module, if there's no scope) can forward the type to the core library
			return baseTr is not null && baseTr.Resolve() is TypeDef resolved && resolved.DefinitionAssembly.IsCorLib();
		}

		/// <summary>
		/// Checks if <paramref name="baseType"/> is the core library's <see cref="System.MulticastDelegate"/>
		/// </summary>
		internal static bool IsMulticastDelegate(ITypeDefOrRef baseType) => IsCorLibType(baseType, multicastDelegateString);

		static readonly UTF8String systemString = new("System");
		internal static readonly UTF8String enumString = new("Enum");
		static readonly UTF8String valueTypeString = new("ValueType");
		static readonly UTF8String multicastDelegateString = new("MulticastDelegate");

		/// <summary>
		/// <c>true</c> if it's an enum
		/// </summary>
		public bool IsEnum {
			get {
				// Don't include abstract since value types can be abstract without throwing at runtime
				// Also don't check for sealed, since the CLR doesn't throw at runtime
				if ((Attributes & TypeAttributes.ClassSemanticsMask) != TypeAttributes.Class)
					return false;
				var baseType = BaseType;
				if (baseType is null)
					return false;
				return IsCorLibType(baseType, enumString);
			}
		}

		/// <summary>
		/// <c>true</c> if it's a delegate (it derives from <see cref="System.MulticastDelegate"/>)
		/// </summary>
		public bool IsDelegate {
			get {
				// Don't check for abstract: for the CLR every class whose base type is System.MulticastDelegate
				// is a delegate, and it loads an abstract one
				if ((Attributes & TypeAttributes.ClassSemanticsMask) != TypeAttributes.Class)
					return false;
				var baseType = BaseType;
				if (baseType is null)
					return false;
				return IsMulticastDelegate(baseType);
			}
		}

		/// <summary>
		/// <c>true</c> if this is a nested type (it has a declaring type)
		/// </summary>
		[MemberNotNullWhen(true, nameof(DeclaringType))]
		public bool IsNested => DeclaringType is not null;

		/// <inheritdoc/>
		public bool IsPrimitive => this.IsPrimitive();

		/// <summary>
		/// Checks whether this type has opted into equivalence
		/// </summary>
		public bool IsEquivalent => TIAHelper.IsTypeDefEquivalent(this);

		/// <summary>
		/// Modify <see cref="attributes"/> property: <see cref="attributes"/> =
		/// (<see cref="attributes"/> &amp; <paramref name="andMask"/>) | <paramref name="orMask"/>.
		/// </summary>
		/// <param name="andMask">Value to <c>AND</c></param>
		/// <param name="orMask">Value to OR</param>
		void ModifyAttributes(TypeAttributes andMask, TypeAttributes orMask) =>
			attributes = (attributes & unchecked((int)andMask)) | unchecked((int)orMask);

		/// <summary>
		/// Set or clear flags in <see cref="attributes"/>
		/// </summary>
		/// <param name="set"><c>true</c> if flags should be set, <c>false</c> if flags should
		/// be cleared</param>
		/// <param name="flags">Flags to set or clear</param>
		void ModifyAttributes(bool set, TypeAttributes flags) {
			if (set)
				attributes |= unchecked((int)flags);
			else
				attributes &= ~unchecked((int)flags);
		}

		/// <summary>
		/// Gets/sets the visibility
		/// </summary>
		public TypeAttributes Visibility {
			get => unchecked((TypeAttributes)attributes) & TypeAttributes.VisibilityMask;
			set => ModifyAttributes(~TypeAttributes.VisibilityMask, value & TypeAttributes.VisibilityMask);
		}

		/// <summary>
		/// <c>true</c> if <see cref="TypeAttributes.NotPublic"/> is set
		/// </summary>
		public bool IsNotPublic => (unchecked((TypeAttributes)attributes) & TypeAttributes.VisibilityMask) == TypeAttributes.NotPublic;

		/// <summary>
		/// <c>true</c> if <see cref="TypeAttributes.Public"/> is set
		/// </summary>
		public bool IsPublic => (unchecked((TypeAttributes)attributes) & TypeAttributes.VisibilityMask) == TypeAttributes.Public;

		/// <summary>
		/// <c>true</c> if <see cref="TypeAttributes.NestedPublic"/> is set
		/// </summary>
		public bool IsNestedPublic => (unchecked((TypeAttributes)attributes) & TypeAttributes.VisibilityMask) == TypeAttributes.NestedPublic;

		/// <summary>
		/// <c>true</c> if <see cref="TypeAttributes.NestedPrivate"/> is set
		/// </summary>
		public bool IsNestedPrivate => (unchecked((TypeAttributes)attributes) & TypeAttributes.VisibilityMask) == TypeAttributes.NestedPrivate;

		/// <summary>
		/// <c>true</c> if <see cref="TypeAttributes.NestedFamily"/> is set
		/// </summary>
		public bool IsNestedFamily => (unchecked((TypeAttributes)attributes) & TypeAttributes.VisibilityMask) == TypeAttributes.NestedFamily;

		/// <summary>
		/// <c>true</c> if <see cref="TypeAttributes.NestedAssembly"/> is set
		/// </summary>
		public bool IsNestedAssembly => (unchecked((TypeAttributes)attributes) & TypeAttributes.VisibilityMask) == TypeAttributes.NestedAssembly;

		/// <summary>
		/// <c>true</c> if <see cref="TypeAttributes.NestedFamANDAssem"/> is set
		/// </summary>
		public bool IsNestedFamilyAndAssembly => (unchecked((TypeAttributes)attributes) & TypeAttributes.VisibilityMask) == TypeAttributes.NestedFamANDAssem;

		/// <summary>
		/// <c>true</c> if <see cref="TypeAttributes.NestedFamORAssem"/> is set
		/// </summary>
		public bool IsNestedFamilyOrAssembly => (unchecked((TypeAttributes)attributes) & TypeAttributes.VisibilityMask) == TypeAttributes.NestedFamORAssem;

		/// <summary>
		/// Gets/sets the layout
		/// </summary>
		public TypeAttributes Layout {
			get => unchecked((TypeAttributes)attributes) & TypeAttributes.LayoutMask;
			set => ModifyAttributes(~TypeAttributes.LayoutMask, value & TypeAttributes.LayoutMask);
		}

		/// <summary>
		/// <c>true</c> if <see cref="TypeAttributes.AutoLayout"/> is set
		/// </summary>
		public bool IsAutoLayout => (unchecked((TypeAttributes)attributes) & TypeAttributes.LayoutMask) == TypeAttributes.AutoLayout;

		/// <summary>
		/// <c>true</c> if <see cref="TypeAttributes.SequentialLayout"/> is set
		/// </summary>
		public bool IsSequentialLayout => (unchecked((TypeAttributes)attributes) & TypeAttributes.LayoutMask) == TypeAttributes.SequentialLayout;

		/// <summary>
		/// <c>true</c> if <see cref="TypeAttributes.ExplicitLayout"/> is set
		/// </summary>
		public bool IsExplicitLayout => (unchecked((TypeAttributes)attributes) & TypeAttributes.LayoutMask) == TypeAttributes.ExplicitLayout;

		/// <summary>
		/// <c>true</c> if <see cref="TypeAttributes.ExtendedLayout"/> is set
		/// </summary>
		public bool IsExtendedLayout => (unchecked((TypeAttributes)attributes) & TypeAttributes.LayoutMask) == TypeAttributes.ExtendedLayout;

		/// <summary>
		/// Gets/sets the <see cref="TypeAttributes.Interface"/> bit
		/// </summary>
		public bool IsInterface {
			get => (unchecked((TypeAttributes)attributes) & TypeAttributes.Interface) != 0;
			set => ModifyAttributes(value, TypeAttributes.Interface);
		}

		/// <summary>
		/// Gets/sets the <see cref="TypeAttributes.Class"/> bit
		/// </summary>
		public bool IsClass {
			get => (unchecked((TypeAttributes)attributes) & TypeAttributes.Interface) == 0;
			set => ModifyAttributes(!value, TypeAttributes.Interface);
		}

		/// <summary>
		/// Gets/sets the <see cref="TypeAttributes.Abstract"/> bit
		/// </summary>
		public bool IsAbstract {
			get => (unchecked((TypeAttributes)attributes) & TypeAttributes.Abstract) != 0;
			set => ModifyAttributes(value, TypeAttributes.Abstract);
		}

		/// <summary>
		/// Gets/sets the <see cref="TypeAttributes.Sealed"/> bit
		/// </summary>
		public bool IsSealed {
			get => (unchecked((TypeAttributes)attributes) & TypeAttributes.Sealed) != 0;
			set => ModifyAttributes(value, TypeAttributes.Sealed);
		}

		/// <summary>
		/// Gets/sets the <see cref="TypeAttributes.SpecialName"/> bit
		/// </summary>
		public bool IsSpecialName {
			get => (unchecked((TypeAttributes)attributes) & TypeAttributes.SpecialName) != 0;
			set => ModifyAttributes(value, TypeAttributes.SpecialName);
		}

		/// <summary>
		/// Gets/sets the <see cref="TypeAttributes.Import"/> bit
		/// </summary>
		public bool IsImport {
			get => (unchecked((TypeAttributes)attributes) & TypeAttributes.Import) != 0;
			set => ModifyAttributes(value, TypeAttributes.Import);
		}

		/// <summary>
		/// Gets/sets the <see cref="TypeAttributes.Serializable"/> bit
		/// </summary>
		public bool IsSerializable {
			get => (unchecked((TypeAttributes)attributes) & TypeAttributes.Serializable) != 0;
			set => ModifyAttributes(value, TypeAttributes.Serializable);
		}

		/// <summary>
		/// Gets/sets the <see cref="TypeAttributes.WindowsRuntime"/> bit
		/// </summary>
		public bool IsWindowsRuntime {
			get => (unchecked((TypeAttributes)attributes) & TypeAttributes.WindowsRuntime) != 0;
			set => ModifyAttributes(value, TypeAttributes.WindowsRuntime);
		}

		/// <summary>
		/// Gets/sets the string format
		/// </summary>
		public TypeAttributes StringFormat {
			get => unchecked((TypeAttributes)attributes) & TypeAttributes.StringFormatMask;
			set => ModifyAttributes(~TypeAttributes.StringFormatMask, value & TypeAttributes.StringFormatMask);
		}

		/// <summary>
		/// <c>true</c> if <see cref="TypeAttributes.AnsiClass"/> is set
		/// </summary>
		public bool IsAnsiClass => (unchecked((TypeAttributes)attributes) & TypeAttributes.StringFormatMask) == TypeAttributes.AnsiClass;

		/// <summary>
		/// <c>true</c> if <see cref="TypeAttributes.UnicodeClass"/> is set
		/// </summary>
		public bool IsUnicodeClass => (unchecked((TypeAttributes)attributes) & TypeAttributes.StringFormatMask) == TypeAttributes.UnicodeClass;

		/// <summary>
		/// <c>true</c> if <see cref="TypeAttributes.AutoClass"/> is set
		/// </summary>
		public bool IsAutoClass => (unchecked((TypeAttributes)attributes) & TypeAttributes.StringFormatMask) == TypeAttributes.AutoClass;

		/// <summary>
		/// <c>true</c> if <see cref="TypeAttributes.CustomFormatClass"/> is set
		/// </summary>
		public bool IsCustomFormatClass => (unchecked((TypeAttributes)attributes) & TypeAttributes.StringFormatMask) == TypeAttributes.CustomFormatClass;

		/// <summary>
		/// Gets/sets the <see cref="TypeAttributes.BeforeFieldInit"/> bit
		/// </summary>
		public bool IsBeforeFieldInit {
			get => (unchecked((TypeAttributes)attributes) & TypeAttributes.BeforeFieldInit) != 0;
			set => ModifyAttributes(value, TypeAttributes.BeforeFieldInit);
		}

		/// <summary>
		/// Gets/sets the <see cref="TypeAttributes.Forwarder"/> bit
		/// </summary>
		public bool IsForwarder {
			get => (unchecked((TypeAttributes)attributes) & TypeAttributes.Forwarder) != 0;
			set => ModifyAttributes(value, TypeAttributes.Forwarder);
		}

		/// <summary>
		/// Gets/sets the <see cref="TypeAttributes.RTSpecialName"/> bit
		/// </summary>
		public bool IsRuntimeSpecialName {
			get => (unchecked((TypeAttributes)attributes) & TypeAttributes.RTSpecialName) != 0;
			set => ModifyAttributes(value, TypeAttributes.RTSpecialName);
		}

		/// <summary>
		/// Gets/sets the <see cref="TypeAttributes.HasSecurity"/> bit
		/// </summary>
		public bool HasSecurity {
			get => (unchecked((TypeAttributes)attributes) & TypeAttributes.HasSecurity) != 0;
			set => ModifyAttributes(value, TypeAttributes.HasSecurity);
		}

		/// <summary>
		/// <c>true</c> if this is the global (aka. &lt;Module&gt;) type
		/// </summary>
		public bool IsGlobalModuleType {
			get {
				var mod = Module;
				return mod is not null && mod.GlobalType == this;
			}
		}

		/// <summary>
		/// Gets a list of all nested types and all their nested types
		/// </summary>
		public IEnumerable<TypeDef> GetTypes() => AllTypesHelper.Types(NestedTypes);

		/// <summary>
		/// Gets an enum's underlying type or <c>null</c> if none. Should only be called
		/// if this is an enum. Like in the CLR, custom modifiers are ignored, and if the type of the enum's field is
		/// another enum, it's that enum's underlying type (<c>null</c> if the other enum can't be resolved).
		/// </summary>
		public TypeSig? GetEnumUnderlyingType() {
			var td = this;
			for (int i = 0; ; i++) {
				var underlyingType = td.GetEnumFieldType().RemoveModifiers();
				// A generic instance: an enum nested in a generic type
				var enumSig = underlyingType as ValueTypeSig ?? (underlyingType as GenericInstSig)?.GenericType as ValueTypeSig;
				if (enumSig is null || i >= maxEnums)
					return underlyingType;
				// `valuetype System.Int32` instead of `int32`: Mono allows it
				if (td.Module?.CorLibTypes.GetCorLibTypeSig(enumSig.TypeDefOrRef) is { IsPrimitive: true } corLibType)
					return corLibType;
				td = enumSig.TypeDef ?? enumSig.TypeRef?.Resolve();
				if (td is null)
					return null;
				if (!td.IsEnum)
					return underlyingType;
			}
		}

		// The most enums that are followed if the type of an enum's field is another enum. No compiler creates such an enum.
		private protected const int maxEnums = 10;

		// The type of the first instance field with a valid signature. It can be another enum.
		internal TypeSig? GetEnumFieldType() {
			var fields = Fields;
			int count = fields.Count;
			for (int i = 0; i < count; i++) {
				var field = fields[i];
				// Only Mono uses a literal field
				if (!field.IsStatic && (!field.IsLiteral || IsReadLikeMono(Module))) {
					// A field without a valid signature is ignored. null if the field's type isn't known.
					var fieldSig = field.FieldSig;
					if (!fieldSig.IsInvalid)
						return InvalidTypeSig.ToNull(fieldSig.Type);
				}
			}
			return null;
		}

		/// <summary>
		/// Resolves a method or a field. <see cref="MemberRef.Class"/> (owner type) is ignored when
		/// resolving the method/field. Like the CLR, methods are also searched for in base types
		/// but fields are not, and private scope methods/fields can be returned. If there are several
		/// matches, the one the CLR would use is returned.
		/// </summary>
		/// <param name="memberRef">A method/field reference</param>
		/// <returns>A <see cref="MethodDef"/> or a <see cref="FieldDef"/> instance or <c>null</c>
		/// if it couldn't be resolved.</returns>
		public IMemberForwarded? Resolve(MemberRef? memberRef) => Resolve(memberRef, 0);

		/// <summary>
		/// Resolves a method or a field. <see cref="MemberRef.Class"/> (owner type) is ignored when
		/// resolving the method/field. Like the CLR, methods are also searched for in base types
		/// but fields are not, and private scope methods/fields can be returned
		/// (<see cref="SigComparerOptions.PrivateScopeIsComparable"/> is always used). If there are
		/// several matches, the one the CLR would use is returned.
		/// </summary>
		/// <param name="memberRef">A method/field reference</param>
		/// <param name="options">Method/field signature comparison options</param>
		/// <returns>A <see cref="MethodDef"/> or a <see cref="FieldDef"/> instance or <c>null</c>
		/// if it couldn't be resolved.</returns>
		public IMemberForwarded? Resolve(MemberRef? memberRef, SigComparerOptions options) {
			if (memberRef is null)
				return null;

			// The CLR's MemberRef lookup doesn't skip private scope members (it fails the access
			// check later if the MemberRef is in another module)
			options |= SigComparerOptions.PrivateScopeIsComparable;

			// A reference without a valid signature isn't resolved
			if (memberRef.Signature.IsInvalid)
				return null;

			var methodSig = memberRef.MethodSig;
			if (methodSig is not null)
				return IsReadLikeMono(memberRef.Module) ?
					ResolveMethodLikeMono(memberRef.Name, methodSig, options, memberRef.Module!) :
					ResolveMethod(memberRef.Name, methodSig, options, memberRef.Module) ?? ResolveWinMDDispose(memberRef, options);

			var fieldSig = memberRef.FieldSig;
			if (fieldSig is not null) {
				return ResolveField(memberRef.Name, fieldSig, options, memberRef.Module) ??
					(IsReadLikeMono(memberRef.Module) ? ResolveBaseTypeFieldLikeMono(memberRef.Name, fieldSig, options, memberRef.Module) : null);
			}

			return null;
		}

		// true if Mono's rules are used instead of the CLR's rules
		static bool IsReadLikeMono(ModuleDef? module) => module is ModuleDefMD { IsReadLikeMono: true };

		// Mono also searches the base types if the CLR doesn't find a field (mono_class_get_field_from_name_full())
		FieldDef? ResolveBaseTypeFieldLikeMono(UTF8String? name, FieldSig? sig, SigComparerOptions options, ModuleDef? sourceModule) {
			IList<TypeSig>? typeArgs = null;
			var td = this;
			var cycle = new BaseTypeCycleDetector(td);
			for (int level = 0; level < MAX_BASE_TYPE_DEPTH; level++) {
				td = GetBaseTypeDef(td, ref typeArgs);
				if (td is null || cycle.IsCycle(td))
					break;
				if (td.ResolveField(name, sig, options, sourceModule) is { } field)
					return field;
			}
			return null;
		}

		// Mono uses the first method with the same name and signature, not the last one, and an interface also has
		// System.Object's methods (find_method() in loader.c)
		MethodDef? ResolveMethodLikeMono(UTF8String? name, MethodSig? sig, SigComparerOptions options, ModuleDef sourceModule) {
			if (UTF8String.IsNull(name) || sig is null)
				return null;
			bool caseInsensitive = (options & SigComparerOptions.CaseInsensitiveMethodFieldNames) != 0;
			var comparer = new SigComparer(options, sourceModule);
			int paramCount = sig.Params is null ? -1 : sig.Params.Count;
			MethodDef? firstMethod = null;
			if (methods is null)
				InitializeMethods();
			for (int i = FindLastMethodIndex(methods, int.MaxValue, name, caseInsensitive, out var method); i >= 0; i = FindLastMethodIndex(methods, i - 1, name, caseInsensitive, out method)) {
				if (SigEquals(method.MethodSig, null, sig, paramCount, ref comparer))
					firstMethod = method;
			}
			if (firstMethod is not null)
				return firstMethod;
			return ResolveMethod(name, sig, options, sourceModule) ??
				(IsInterface ? sourceModule.CorLibTypes.Object.TypeDefOrRef.ResolveTypeDef()?.ResolveMethod(name, sig, options, sourceModule) : null);
		}

		// The CLR calls the Close() method of a Windows Runtime class Dispose() if it implements IClosable::Close()
		MethodDef? ResolveWinMDDispose(MemberRef memberRef, SigComparerOptions options) {
			if (memberRef.Name != WinMDHelpers.DisposeName || !IsWindowsRuntime || (options & SigComparerOptions.DontProjectWinMDRefs) != 0)
				return null;
			var method = ResolveMethod(WinMDHelpers.CloseName, memberRef.MethodSig, options, memberRef.Module);
			return WinMDHelpers.ToCLR(method?.Module, method) is not null ? method : null;
		}

		// Like the CLR's MemberLoader::FindField(): only this type is searched and literal fields
		// are ignored (they have no FieldDesc). If there are several matches (only legal if all but
		// one are private scope), the CLR's FieldDesc order is used: instance fields, then
		// statics, then thread statics, each in declaration order.
		[MethodImpl(AggressiveOptimization)]
		FieldDef? ResolveField(UTF8String? name, FieldSig? sig, SigComparerOptions options, ModuleDef? sourceModule) {
			if (UTF8String.IsNull(name) || sig is null)
				return null;
			var comparer = new SigComparer(options, sourceModule);
			bool caseInsensitive = (options & SigComparerOptions.CaseInsensitiveMethodFieldNames) != 0;
			FieldDef? firstStatic = null;
			bool severalStatics = false;
			if (this.fields is null)
				InitializeFields();
			var fields = this.fields;
			for (int i = FindFieldIndex(fields, 0, name, caseInsensitive, out var field); i >= 0; i = FindFieldIndex(fields, i + 1, name, caseInsensitive, out field)) {
				if (field.IsLiteral)
					continue;
				bool isStatic = field.IsStatic;
				if (isStatic && severalStatics)
					continue;
				if (!comparer.Equals(field.FieldSig, sig))
					continue;
				if (!isStatic)
					return field;
				if (firstStatic is null)
					firstStatic = field;
				else
					severalStatics = true;
			}
			if (!severalStatics)
				return firstStatic;

			// Rare: several matching static fields, thread statics are after the other statics
			FieldDef? firstThreadStatic = null;
			for (int i = FindFieldIndex(fields, 0, name, caseInsensitive, out var field); i >= 0; i = FindFieldIndex(fields, i + 1, name, caseInsensitive, out field)) {
				if (field.IsLiteral || !field.IsStatic)
					continue;
				if (!comparer.Equals(field.FieldSig, sig))
					continue;
				if (!field.HasFieldRVA && field.CustomAttributes.IsDefined("System.ThreadStaticAttribute"))
					firstThreadStatic ??= field;
				else
					return field;
			}
			return firstThreadStatic;
		}

		// PERF: The methods used by Resolve() are optimized the first time they're called. The tiered JIT
		// compiler can otherwise run the slow unoptimized code for a long time in short-lived processes.
		// The enum value doesn't exist in all target frameworks (it's ignored by older runtimes).
		const MethodImplOptions AggressiveOptimization = (MethodImplOptions)512;

		// PERF: Resolve() must check all fields/methods of a type (there could be another match that
		// the CLR would use). These methods find the next one with the same name and only take the
		// list lock once, which is a lot faster than reading every element with the list indexer
		// (one lock per element). Nothing that could access the list is called with the lock held.

		// Finds the first field at index >= startIndex with the same name
		[MethodImpl(AggressiveOptimization)]
		static int FindFieldIndex(LazyList<FieldDef> fields, int startIndex, UTF8String? name, bool caseInsensitive, out FieldDef field) {
			fields.EnterLock();
			try {
				int count = fields.Count_NoLock;
				for (int i = startIndex; i < count; i++) {
					var f = fields.Get_NoLock(i);
					if (caseInsensitive ? SigComparer.Equals_Names(true, f.Name, name) : NameEquals(f.Name, name)) {
						field = f;
						return i;
					}
				}
				field = null!;
				return -1;
			}
			finally {
				fields.ExitLock();
			}
		}

		// Finds the last method at index <= startIndex with the same name
		[MethodImpl(AggressiveOptimization)]
		static int FindLastMethodIndex(LazyList<MethodDef> methods, int startIndex, UTF8String? name, bool caseInsensitive, out MethodDef method) {
			methods.EnterLock();
			try {
				int count = methods.Count_NoLock;
				for (int i = startIndex >= count ? count - 1 : startIndex; i >= 0; i--) {
					var m = methods.Get_NoLock(i);
					if (caseInsensitive ? SigComparer.Equals_Names(true, m.Name, name) : NameEquals(m.Name, name)) {
						method = m;
						return i;
					}
				}
				method = null!;
				return -1;
			}
			finally {
				methods.ExitLock();
			}
		}

		// Same as SigComparer.Equals_Names(false, a, b) (a null name is the same as an empty name) but faster
		[MethodImpl(AggressiveOptimization)]
		static bool NameEquals(UTF8String? a, UTF8String? b) {
			var ad = a?.Data;
			var bd = b?.Data;
			if (ad == bd)
				return true;
			int length = ad is null ? 0 : ad.Length;
			if (length != (bd is null ? 0 : bd.Length))
				return false;
			for (int i = 0; i < length; i++) {
				if (ad![i] != bd![i])
					return false;
			}
			return true;
		}

		// Same as FindMethodCheckBaseType() but uses the CLR's lookup rules (MemberLoader::FindMethod()).
		// The CLR searches each type's methods in reverse slot order: (value types) the unboxed copies
		// of its virtual methods, its non-virtual methods (the CLR puts .cctor, the default .ctor and,
		// unless it's a generic type or an interface, generic methods first) and then its whole vtable,
		// which also contains the base types' virtual methods (or the most derived overrides).
		// Interfaces and value types don't inherit any other methods, and instance constructors are
		// never inherited. Private scope methods are always returned.
		// The order only matters if there are several matches, eg. methods with the same name and
		// signature (only legal if all but one are private scope) or a virtual method in a base
		// type and a non-virtual method with the same name and sig in a type in between.
		[MethodImpl(AggressiveOptimization)]
		MethodDef? ResolveMethod(UTF8String? name, MethodSig? sig, SigComparerOptions options, ModuleDef? sourceModule) {
			if (UTF8String.IsNull(name) || sig is null)
				return null;
			bool caseInsensitive = (options & SigComparerOptions.CaseInsensitiveMethodFieldNames) != 0;
			var comparer = new SigComparer(options, sourceModule);

			// CLR order: our non-virtual methods, our whole vtable (incl. base type slots), then each base
			// type's non-virtual methods. A base type's vtable is the same as ours except that we can have
			// overrides (with the same name and sig), so if there was no match in our vtable, there's no
			// match in theirs either.
			IList<TypeSig>? typeArgs = null;
			var td = this;
			MethodDef? baseNonVirtual = null;
			bool searchBaseNonVirtual = true;
			var cycle = new BaseTypeCycleDetector(td);
			for (int level = 0; td is not null && level < MAX_BASE_TYPE_DEPTH; level++) {
				var virtualMd = FindMethodInSlotOrder(td, typeArgs, level, name, sig, comparer, caseInsensitive, out var nonVirtualMd);
				if (level == 0) {
					if (nonVirtualMd is not null)
						return nonVirtualMd;
				}
				else if (searchBaseNonVirtual && baseNonVirtual is null)
					baseNonVirtual = nonVirtualMd;
				if (virtualMd is not null)
					return virtualMd;
				// No inheritance (except in the vtable) on value types or interfaces
				if (searchBaseNonVirtual && (td.IsInterface || IsValueTypeFast(td)))
					searchBaseNonVirtual = false;
				if (td.IsInterface)
					break;
				td = GetBaseTypeDef(td, ref typeArgs);
				if (cycle.IsCycle(td))
					break;
			}
			// Instance constructors aren't inherited
			if (baseNonVirtual is not null && baseNonVirtual.IsInstanceConstructor)
				return null;
			return baseNonVirtual;
		}

		// Searches a type's methods in the CLR's reverse slot order. Returns the virtual method the CLR
		// sees in the last matching vtable slot that this type created or overrode, and in
		// nonVirtualMethod the first match in the non-vtable slots.
		// The non-vtable slots are: .cctor, the default .ctor (the last ones if there are several),
		// generic methods (unless it's a generic type or an interface), the other non-virtual methods
		// (all in declaration order) and (value types) the unboxed copies of the virtual methods.
		// The vtable slots of a more derived type come after its base types' slots, and an override
		// (non-newslot virtual method) uses the last base type slot with the same name and sig. If a
		// type has several matching virtual methods, the last one that creates a new slot wins, or else
		// the first override (the CLR's FindMethod() sees the first method that's put in a slot).
		[MethodImpl(AggressiveOptimization)]
		static MethodDef? FindMethodInSlotOrder(TypeDef td, IList<TypeSig>? typeArgs, int level, UTF8String? name, MethodSig sig, SigComparer comparer, bool caseInsensitive, out MethodDef? nonVirtualMethod) {
			if (td.methods is null)
				td.InitializeMethods();
			var methods = td.methods;
			int paramCount = sig.Params is null ? -1 : sig.Params.Count;
			// Only read if needed
			bool isValueType = false, isValueTypeInitd = false;
			MethodDef? cctor = null, defaultCtor = null, genericMatch = null, unboxedMatch = null;
			MethodDef? nonVirtualMatch = null, lastVirtual = null;
			int virtualCount = 0;
			for (int i = FindLastMethodIndex(methods, int.MaxValue, name, caseInsensitive, out var method); i >= 0; i = FindLastMethodIndex(methods, i - 1, name, caseInsensitive, out method)) {
				if (method.IsVirtual && !method.IsStatic) {
					if (!SigEquals(method.MethodSig, typeArgs, sig, paramCount, ref comparer))
						continue;
					lastVirtual ??= method;
					virtualCount++;
					if (unboxedMatch is null && !method.IsRuntimeSpecialName && !method.MethodSig.Generic) {
						if (!isValueTypeInitd) {
							isValueType = IsValueTypeFast(td);
							isValueTypeInitd = true;
						}
						if (isValueType)
							unboxedMatch = method;
					}
					continue;
				}
				if (method.IsRuntimeSpecialName) {
					// Found before the sig is compared since the CLR uses the last one even if it doesn't match
					if (method.IsStatic) {
						if (cctor is null) {
							cctor = method;
							continue;
						}
					}
					else if (defaultCtor is null && IsDefaultCtorSig(method.MethodSig)) {
						defaultCtor = method;
						continue;
					}
				}
				// A generic method is a method with a generic signature, also for the CLR: it only reads the method's
				// GenericParam rows if the signature is generic (MethodTableBuilder::EnumerateClassMethods())
				bool isGenericMethodFirst = method.MethodSig.Generic && !td.IsInterface && !td.HasGenericParameters;
				if (isGenericMethodFirst ? genericMatch is not null : nonVirtualMatch is not null)
					continue;
				if (!SigEquals(method.MethodSig, typeArgs, sig, paramCount, ref comparer))
					continue;
				if (isGenericMethodFirst)
					genericMatch = method;
				else {
					nonVirtualMatch = method;
					// This is the first match in the CLR's order
					if (level == 0) {
						if (!isValueTypeInitd) {
							isValueType = IsValueTypeFast(td);
							isValueTypeInitd = true;
						}
						if (!isValueType) {
							nonVirtualMethod = method;
							return null;
						}
					}
				}
			}

			nonVirtualMethod = unboxedMatch ?? nonVirtualMatch ?? genericMatch;
			if (nonVirtualMethod is null && defaultCtor is not null && SigEquals(defaultCtor.MethodSig, typeArgs, sig, paramCount, ref comparer))
				nonVirtualMethod = defaultCtor;
			if (nonVirtualMethod is null && cctor is not null && SigEquals(cctor.MethodSig, typeArgs, sig, paramCount, ref comparer))
				nonVirtualMethod = cctor;

			if (virtualCount <= 1)
				return lastVirtual;
			// Rare: several matching virtual methods, check which ones are overrides
			MethodDef? firstOverride = null;
			for (int i = FindLastMethodIndex(methods, int.MaxValue, name, caseInsensitive, out var method); i >= 0; i = FindLastMethodIndex(methods, i - 1, name, caseInsensitive, out method)) {
				if (!method.IsVirtual || method.IsStatic)
					continue;
				if (!SigEquals(method.MethodSig, typeArgs, sig, paramCount, ref comparer))
					continue;
				if (method.IsNewSlot || td.IsInterface || !OverridesBaseTypeMethod(td, typeArgs, level, method))
					return method;
				firstOverride = method;
			}
			return firstOverride;
		}

		// Checks if a base type has a virtual method with the same name and sig (which means that
		// the CLR puts this non-newslot virtual method in that method's vtable slot)
		static bool OverridesBaseTypeMethod(TypeDef td, IList<TypeSig>? typeArgs, int level, MethodDef method) {
			var methodSig = GenericTypeArgsSubstitutor.Substitute(method.MethodSig, typeArgs);
			var comparer = new SigComparer();
			var baseType = GetBaseTypeDef(td, ref typeArgs);
			// Not td: if it's a cycle, td is one of its own base types and its methods are also checked
			var cycle = new BaseTypeCycleDetector(baseType);
			for (int i = level + 1; baseType is not null && i < MAX_BASE_TYPE_DEPTH; i++) {
				var methods = baseType.Methods;
				int count = methods.Count;
				for (int j = 0; j < count; j++) {
					var baseMethod = methods[j];
					if (!baseMethod.IsVirtual || baseMethod.IsStatic)
						continue;
					if (!UTF8String.Equals(baseMethod.Name, method.Name))
						continue;
					if (comparer.Equals(GenericTypeArgsSubstitutor.Substitute(baseMethod.MethodSig, typeArgs), methodSig))
						return true;
				}
				if (baseType.IsInterface)
					break;
				baseType = GetBaseTypeDef(baseType, ref typeArgs);
				if (cycle.IsCycle(baseType))
					break;
			}
			return false;
		}

		// Compares a method's sig with a MemberRef sig. The number of params is checked first since the
		// SigComparer compares the return types before it finds out that the param counts are different.
		static bool SigEquals(MethodSig? methodSig, IList<TypeSig>? typeArgs, MethodSig? sig, int paramCount, ref SigComparer comparer) {
			if (methodSig is null)
				return false;
			var methodParams = methodSig.Params;
			if (paramCount >= 0 && methodParams is not null && methodParams.Count != paramCount)
				return false;
			return comparer.Equals(GenericTypeArgsSubstitutor.Substitute(methodSig, typeArgs), sig);
		}

		// Same as IsValueType but checks the base type name before its assembly
		[MethodImpl(AggressiveOptimization)]
		static bool IsValueTypeFast(TypeDef td) {
			var baseType = td.BaseType;
			if (baseType is null)
				return false;
			var baseName = baseType is TypeRef tr ? tr.Name : (baseType as TypeDef)?.Name;
			if (baseName is not null && baseName != valueTypeString && baseName != enumString)
				return false;
			return td.IsValueType;
		}

		// The CLR compares the raw sig with 'instance void()'
		static bool IsDefaultCtorSig(MethodSig? sig) =>
			sig is not null &&
			sig.CallingConvention == CallingConvention.HasThis &&
			sig.GenParamCount == 0 &&
			sig.Params.Count == 0 &&
			(sig.ParamsAfterSentinel is null || sig.ParamsAfterSentinel.Count == 0) &&
			sig.RetType?.ElementType == ElementType.Void;

		/// <summary>
		/// Finds a method. Private scope methods are not returned.
		/// </summary>
		/// <param name="name">Method name</param>
		/// <param name="sig">Method signature</param>
		/// <returns>The first method that matches or <c>null</c> if none found</returns>
		public MethodDef? FindMethod(UTF8String? name, MethodSig? sig) => FindMethod(name, sig, 0, null);

		/// <summary>
		/// Finds a method
		/// </summary>
		/// <param name="name">Method name</param>
		/// <param name="sig">Method signature</param>
		/// <param name="options">Method signature comparison options</param>
		/// <returns>The first method that matches or <c>null</c> if none found</returns>
		public MethodDef? FindMethod(UTF8String? name, MethodSig? sig, SigComparerOptions options) => FindMethod(name, sig, options, null);

		/// <summary>
		/// Finds a method
		/// </summary>
		/// <param name="name">Method name</param>
		/// <param name="sig">Method signature</param>
		/// <param name="options">Method signature comparison options</param>
		/// <param name="sourceModule">The module that needs to find the method or <c>null</c></param>
		/// <returns>The first method that matches or <c>null</c> if none found</returns>
		public MethodDef? FindMethod(UTF8String? name, MethodSig? sig, SigComparerOptions options, ModuleDef? sourceModule) =>
			FindMethod(name, sig, options, sourceModule, null);

		MethodDef? FindMethod(UTF8String? name, MethodSig? sig, SigComparerOptions options, ModuleDef? sourceModule, IList<TypeSig>? typeArgs) {
			if (UTF8String.IsNull(name) || sig is null)
				return null;
			var comparer = new SigComparer(options, sourceModule);
			bool allowPrivateScope = (options & SigComparerOptions.PrivateScopeMethodIsComparable) != 0;
			bool caseInsensitive = (options & SigComparerOptions.CaseInsensitiveMethodFieldNames) != 0;
			var methods = Methods;
			int count = methods.Count;
			for (int i = 0; i < count; i++) {
				var method = methods[i];
				if (!allowPrivateScope && method.IsPrivateScope && sourceModule != Module)
					continue;
				if (!SigComparer.Equals_Names(caseInsensitive, method.Name, name))
					continue;
				if (comparer.Equals(GenericTypeArgsSubstitutor.Substitute(method.MethodSig, typeArgs), sig))
					return method;
			}
			return null;
		}

		/// <summary>
		/// Finds a method by name
		/// </summary>
		/// <param name="name">Name of method</param>
		/// <returns>The <see cref="MethodDef"/> or <c>null</c> if not found</returns>
		public MethodDef? FindMethod(UTF8String? name) {
			var methods = Methods;
			int count = methods.Count;
			for (int i = 0; i < count; i++) {
				var method = methods[i];
				if (UTF8String.Equals(method.Name, name))
					return method;
			}
			return null;
		}

		/// <summary>
		/// Finds all methods by name
		/// </summary>
		/// <param name="name">Name of method</param>
		/// <returns>All methods with that name</returns>
		public IEnumerable<MethodDef> FindMethods(UTF8String? name) {
			var methods = Methods;
			int count = methods.Count;
			for (int i = 0; i < count; i++) {
				var method = methods[i];
				if (UTF8String.Equals(method.Name, name))
					yield return method;
			}
		}

		/// <summary>
		/// Finds the class constructor (aka type initializer). It's the method named .cctor. If there's more than one,
		/// it's the last one (the one the CLR uses).
		/// </summary>
		/// <returns>The class constructor or <c>null</c> if none found</returns>
		public MethodDef? FindStaticConstructor() {
			var methods = Methods;
			// Mono uses the first one that has the SpecialName flag
			if (IsReadLikeMono(Module)) {
				for (int i = 0; i < methods.Count; i++) {
					var method = methods[i];
					if (method.IsSpecialName && method.Name == ".cctor")
						return method;
				}
				return null;
			}
			// If there's more than one, the CLR uses the last one (MethodTableBuilder)
			for (int i = methods.Count - 1; i >= 0; i--) {
				var method = methods[i];
				if (method.IsStaticConstructor)
					return method;
			}
			return null;
		}

		/// <summary>
		/// Finds the class constructor (aka type initializer). It's the method named .cctor.
		/// If it doesn't exist, it is created, inserted into <see cref="Methods"/> and returned.
		/// The created .cctor will have just one RET instruction.
		/// </summary>
		/// <returns>The class constructor</returns>
		/// <exception cref="InvalidOperationException">The .cctor must be created but the type hasn't been
		/// added to a module (<see cref="Module"/> is <c>null</c>)</exception>
		public MethodDef FindOrCreateStaticConstructor() {
			var cctor = FindStaticConstructor();
			if (cctor is not null)
				return cctor;

			var implFlags = MethodImplAttributes.IL | MethodImplAttributes.Managed;
			var flags = MethodAttributes.Private | MethodAttributes.Static |
						MethodAttributes.HideBySig | MethodAttributes.ReuseSlot |
						MethodAttributes.SpecialName | MethodAttributes.RTSpecialName;
			var module = Module ?? throw new InvalidOperationException("Can't create the .cctor: the type must be added to a module first");
			cctor = module.UpdateRowId(new MethodDefUser(MethodDef.StaticConstructorName,
						MethodSig.CreateStatic(module.CorLibTypes.Void), implFlags, flags));
			var body = new CilBody();
			body.InitLocals = true;
			body.MaxStack = 8;
			body.Instructions.Add(OpCodes.Ret.ToInstruction());
			cctor.Body = body;
			Methods.Add(cctor);
			return cctor;
		}

		/// <summary>
		/// Finds all instance constructors (not class constructors)
		/// </summary>
		/// <returns>All instance constructors</returns>
		public IEnumerable<MethodDef> FindInstanceConstructors() {
			var methods = Methods;
			int count = methods.Count;
			for (int i = 0; i < count; i++) {
				var method = methods[i];
				if (method.IsInstanceConstructor)
					yield return method;
			}
		}

		/// <summary>
		/// Finds all static and instance constructors
		/// </summary>
		/// <returns>All static and instance constructors</returns>
		public IEnumerable<MethodDef> FindConstructors() {
			var methods = Methods;
			int count = methods.Count;
			for (int i = 0; i < count; i++) {
				var method = methods[i];
				if (method.IsConstructor)
					yield return method;
			}
		}

		/// <summary>
		/// Finds the default instance constructor (the one with no arguments). If there's more than one, it's the last
		/// one (the one the CLR uses).
		/// </summary>
		/// <returns>The default instance constructor or <c>null</c> if none</returns>
		public MethodDef? FindDefaultConstructor() {
			// If there's more than one, the CLR uses the last one (MethodTableBuilder)
			var methods = Methods;
			for (int i = methods.Count - 1; i >= 0; i--) {
				var method = methods[i];
				if (!method.IsInstanceConstructor)
					continue;
				// Not eg. a vararg method
				if (IsDefaultCtorSig(method.MethodSig))
					return method;
			}
			return null;
		}

		/// <summary>
		/// Finds a field. Private scope fields are not returned.
		/// </summary>
		/// <param name="name">Field name</param>
		/// <param name="sig">Field signature</param>
		/// <returns>The first field that matches or <c>null</c> if none found</returns>
		public FieldDef? FindField(UTF8String? name, FieldSig? sig) => FindField(name, sig, 0, null);

		/// <summary>
		/// Finds a field
		/// </summary>
		/// <param name="name">Field name</param>
		/// <param name="sig">Field signature</param>
		/// <param name="options">Field signature comparison options</param>
		/// <returns>The first field that matches or <c>null</c> if none found</returns>
		public FieldDef? FindField(UTF8String? name, FieldSig? sig, SigComparerOptions options) => FindField(name, sig, options, null);

		/// <summary>
		/// Finds a field
		/// </summary>
		/// <param name="name">Field name</param>
		/// <param name="sig">Field signature</param>
		/// <param name="options">Field signature comparison options</param>
		/// <param name="sourceModule">The module that needs to find the field or <c>null</c></param>
		/// <returns>The first field that matches or <c>null</c> if none found</returns>
		public FieldDef? FindField(UTF8String? name, FieldSig? sig, SigComparerOptions options, ModuleDef? sourceModule) =>
			FindField(name, sig, options, sourceModule, null);

		FieldDef? FindField(UTF8String? name, FieldSig? sig, SigComparerOptions options, ModuleDef? sourceModule, IList<TypeSig>? typeArgs) {
			if (UTF8String.IsNull(name) || sig is null)
				return null;
			var comparer = new SigComparer(options, sourceModule);
			bool allowPrivateScope = (options & SigComparerOptions.PrivateScopeFieldIsComparable) != 0;
			bool caseInsensitive = (options & SigComparerOptions.CaseInsensitiveMethodFieldNames) != 0;
			var fields = Fields;
			int count = fields.Count;
			for (int i = 0; i < count; i++) {
				var field = fields[i];
				if (!allowPrivateScope && field.IsPrivateScope && sourceModule != Module)
					continue;
				if (!SigComparer.Equals_Names(caseInsensitive, field.Name, name))
					continue;
				if (comparer.Equals(GenericTypeArgsSubstitutor.Substitute(field.FieldSig, typeArgs), sig))
					return field;
			}
			return null;
		}

		/// <summary>
		/// Finds a field by name
		/// </summary>
		/// <param name="name">Name of field</param>
		/// <returns>The <see cref="FieldDef"/> or <c>null</c> if not found</returns>
		public FieldDef? FindField(UTF8String? name) {
			var fields = Fields;
			int count = fields.Count;
			for (int i = 0; i < count; i++) {
				var field = fields[i];
				if (UTF8String.Equals(field.Name, name))
					return field;
			}
			return null;
		}

		/// <summary>
		/// Finds all fields by name
		/// </summary>
		/// <param name="name">Name of field</param>
		/// <returns>All fields with that name</returns>
		public IEnumerable<FieldDef> FindFields(UTF8String? name) {
			var fields = Fields;
			int count = fields.Count;
			for (int i = 0; i < count; i++) {
				var field = fields[i];
				if (UTF8String.Equals(field.Name, name))
					yield return field;
			}
		}

		/// <summary>
		/// Finds an event
		/// </summary>
		/// <param name="name">Name of event</param>
		/// <param name="type">Type of event</param>
		/// <returns>A <see cref="EventDef"/> or <c>null</c> if not found</returns>
		public EventDef? FindEvent(UTF8String? name, IType? type) => FindEvent(name, type, 0, null);

		/// <summary>
		/// Finds an event
		/// </summary>
		/// <param name="name">Name of event</param>
		/// <param name="type">Type of event</param>
		/// <param name="options">Event type comparison options</param>
		/// <returns>A <see cref="EventDef"/> or <c>null</c> if not found</returns>
		public EventDef? FindEvent(UTF8String? name, IType? type, SigComparerOptions options) => FindEvent(name, type, options, null);

		/// <summary>
		/// Finds an event
		/// </summary>
		/// <param name="name">Name of event</param>
		/// <param name="type">Type of event</param>
		/// <param name="options">Event type comparison options</param>
		/// <param name="sourceModule">The module that needs to find the event or <c>null</c></param>
		/// <returns>A <see cref="EventDef"/> or <c>null</c> if not found</returns>
		public EventDef? FindEvent(UTF8String? name, IType? type, SigComparerOptions options, ModuleDef? sourceModule) =>
			FindEvent(name, type, options, sourceModule, null);

		EventDef? FindEvent(UTF8String? name, IType? type, SigComparerOptions options, ModuleDef? sourceModule, IList<TypeSig>? typeArgs) {
			if (UTF8String.IsNull(name) || type is null)
				return null;
			var comparer = new SigComparer(options, sourceModule);
			bool caseInsensitive = (options & SigComparerOptions.CaseInsensitiveEventNames) != 0;
			var events = Events;
			int count = events.Count;
			for (int i = 0; i < count; i++) {
				var @event = events[i];
				if (!SigComparer.Equals_Names(caseInsensitive, @event.Name, name))
					continue;
				if (comparer.Equals(SubstituteEventType(@event.EventType, typeArgs), type))
					return @event;
			}
			return null;
		}

		static IType? SubstituteEventType(ITypeDefOrRef? eventType, IList<TypeSig>? typeArgs) {
			if (typeArgs is null || eventType is not TypeSpec ts)
				return eventType;
			var sig = ts.TypeSig;
			var newSig = GenericTypeArgsSubstitutor.Substitute(sig, typeArgs);
			return newSig == sig ? eventType : newSig;
		}

		/// <summary>
		/// Finds an event by name
		/// </summary>
		/// <param name="name">Name of event</param>
		/// <returns>The <see cref="EventDef"/> or <c>null</c> if not found</returns>
		public EventDef? FindEvent(UTF8String? name) {
			var events = Events;
			int count = events.Count;
			for (int i = 0; i < count; i++) {
				var @event = events[i];
				if (UTF8String.Equals(@event.Name, name))
					return @event;
			}
			return null;
		}

		/// <summary>
		/// Finds all events by name
		/// </summary>
		/// <param name="name">Name of event</param>
		/// <returns>All events with that name</returns>
		public IEnumerable<EventDef> FindEvents(UTF8String? name) {
			var events = Events;
			int count = events.Count;
			for (int i = 0; i < count; i++) {
				var @event = events[i];
				if (UTF8String.Equals(@event.Name, name))
					yield return @event;
			}
		}

		/// <summary>
		/// Finds a property
		/// </summary>
		/// <param name="name">Name of property</param>
		/// <param name="propSig">Property signature</param>
		/// <returns>A <see cref="PropertyDef"/> or <c>null</c> if not found</returns>
		public PropertyDef? FindProperty(UTF8String? name, CallingConventionSig? propSig) => FindProperty(name, propSig, 0, null);

		/// <summary>
		/// Finds a property
		/// </summary>
		/// <param name="name">Name of property</param>
		/// <param name="propSig">Property signature</param>
		/// <param name="options">Property signature comparison options</param>
		/// <returns>A <see cref="PropertyDef"/> or <c>null</c> if not found</returns>
		public PropertyDef? FindProperty(UTF8String? name, CallingConventionSig? propSig, SigComparerOptions options) => FindProperty(name, propSig, options, null);

		/// <summary>
		/// Finds a property
		/// </summary>
		/// <param name="name">Name of property</param>
		/// <param name="propSig">Property signature</param>
		/// <param name="options">Property signature comparison options</param>
		/// <param name="sourceModule">The module that needs to find the property or <c>null</c></param>
		/// <returns>A <see cref="PropertyDef"/> or <c>null</c> if not found</returns>
		public PropertyDef? FindProperty(UTF8String? name, CallingConventionSig? propSig, SigComparerOptions options, ModuleDef? sourceModule) =>
			FindProperty(name, propSig, options, sourceModule, null);

		PropertyDef? FindProperty(UTF8String? name, CallingConventionSig? propSig, SigComparerOptions options, ModuleDef? sourceModule, IList<TypeSig>? typeArgs) {
			if (UTF8String.IsNull(name) || propSig is null)
				return null;
			var comparer = new SigComparer(options, sourceModule);
			bool caseInsensitive = (options & SigComparerOptions.CaseInsensitivePropertyNames) != 0;
			var properties = Properties;
			int count = properties.Count;
			for (int i = 0; i < count; i++) {
				var prop = properties[i];
				if (!SigComparer.Equals_Names(caseInsensitive, prop.Name, name))
					continue;
				if (comparer.Equals(GenericTypeArgsSubstitutor.Substitute(prop.PropertySig, typeArgs), propSig))
					return prop;
			}
			return null;
		}

		/// <summary>
		/// Finds a prop by name
		/// </summary>
		/// <param name="name">Name of prop</param>
		/// <returns>The <see cref="PropertyDef"/> or <c>null</c> if not found</returns>
		public PropertyDef? FindProperty(UTF8String? name) {
			var properties = Properties;
			int count = properties.Count;
			for (int i = 0; i < count; i++) {
				var prop = properties[i];
				if (UTF8String.Equals(prop.Name, name))
					return prop;
			}
			return null;
		}

		/// <summary>
		/// Finds all props by name
		/// </summary>
		/// <param name="name">Name of prop</param>
		/// <returns>All props with that name</returns>
		public IEnumerable<PropertyDef> FindProperties(UTF8String? name) {
			var properties = Properties;
			int count = properties.Count;
			for (int i = 0; i < count; i++) {
				var prop = properties[i];
				if (UTF8String.Equals(prop.Name, name))
					yield return prop;
			}
		}

		// Prevents an infinite loop if the base types form a cycle (eg. A : B and B : A)
		const int MAX_BASE_TYPE_DEPTH = 1000;

		// Finds base types that form a cycle (a corrupt file) long before MAX_BASE_TYPE_DEPTH: each step can call the assembly
		// resolver. It's Brent's algorithm, see CycleDetector, but a resolver that doesn't cache returns new types each time.
		// The arguments of a generic type aren't compared: a type can't have itself as a base type, whatever they are.
		struct BaseTypeCycleDetector {
			TypeDef? saved;
			int power;
			int steps;

			public BaseTypeCycleDetector(TypeDef? first) {
				saved = first;
				power = 1;
				steps = 0;
			}

			public bool IsCycle(TypeDef? next) {
				if (next is null)
					return false;
				if (IsSameType(next, saved))
					return true;
				if (++steps == power) {
					saved = next;
					power <<= 1;
					steps = 0;
				}
				return false;
			}

			// Also true if it's the same type of an assembly that was loaded again. The names are checked first, they're almost
			// always different.
			static bool IsSameType(TypeDef a, TypeDef? b) {
				if (a == b)
					return true;
				if (b is null || a.Rid != b.Rid || !UTF8String.Equals(a.Name, b.Name) || !UTF8String.Equals(a.Namespace, b.Namespace))
					return false;
				ModuleDef? ma = a.Module, mb = b.Module;
				return ma is not null && mb is not null && ma != mb && UTF8String.Equals(ma.Name, mb.Name) &&
					AssemblyNameComparer.CompareAll.Equals(ma.Assembly, mb.Assembly) && a.FullName == b.FullName;
			}
		}

		/// <summary>
		/// Resolves the base type of <paramref name="td"/> and updates <paramref name="typeArgs"/>
		/// so it contains the base type's generic arguments, expressed in terms of the type where the
		/// search started. Generic vars of the start type itself are not substituted (this matches the CLR's method lookup).
		/// </summary>
		/// <param name="td">Type</param>
		/// <param name="typeArgs">In: generic args of <paramref name="td"/> or <c>null</c> if no
		/// substitution is needed. Out: generic args of the base type or <c>null</c>.</param>
		static TypeDef? GetBaseTypeDef(TypeDef td, ref IList<TypeSig>? typeArgs) {
			var baseType = td.BaseType;
			if ((baseType as TypeSpec)?.TypeSig.RemovePinnedAndModifiers() is GenericInstSig gis)
				typeArgs = GenericTypeArgsSubstitutor.Substitute(gis.GenericArguments, typeArgs);
			else
				typeArgs = null;
			return baseType.ResolveTypeDef();
		}

		/// <summary>
		/// Finds a method by checking this type or any of its base types
		/// </summary>
		/// <remarks>
		/// When a base type is a generic instance (eg. <c>D : B&lt;int&gt;</c>), the generic type
		/// arguments are substituted into the base type's method signature before it's compared, like the CLR
		/// does. The signature must use the instantiated types (eg. <c>int32</c> instead of <c>!0</c>).
		/// Generic type vars of this type itself are not substituted.
		/// </remarks>
		/// <param name="name">Method name</param>
		/// <param name="sig">Method signature</param>
		/// <returns>The method or <c>null</c> if it wasn't found</returns>
		public MethodDef? FindMethodCheckBaseType(UTF8String? name, MethodSig? sig) => FindMethodCheckBaseType(name, sig, 0, null);

		/// <summary>
		/// Finds a method by checking this type or any of its base types
		/// </summary>
		/// <remarks>
		/// When a base type is a generic instance (eg. <c>D : B&lt;int&gt;</c>), the generic type
		/// arguments are substituted into the base type's method signature before it's compared, like the CLR
		/// does. The signature must use the instantiated types (eg. <c>int32</c> instead of <c>!0</c>).
		/// Generic type vars of this type itself are not substituted.
		/// </remarks>
		/// <param name="name">Method name</param>
		/// <param name="sig">Method signature</param>
		/// <param name="options">Method signature comparison options</param>
		/// <returns>The method or <c>null</c> if it wasn't found</returns>
		public MethodDef? FindMethodCheckBaseType(UTF8String? name, MethodSig? sig, SigComparerOptions options) => FindMethodCheckBaseType(name, sig, options, null);

		/// <summary>
		/// Finds a method by checking this type or any of its base types
		/// </summary>
		/// <remarks>
		/// When a base type is a generic instance (eg. <c>D : B&lt;int&gt;</c>), the generic type
		/// arguments are substituted into the base type's method signature before it's compared, like the CLR
		/// does. The signature must use the instantiated types (eg. <c>int32</c> instead of <c>!0</c>).
		/// Generic type vars of this type itself are not substituted.
		/// </remarks>
		/// <param name="name">Method name</param>
		/// <param name="sig">Method signature</param>
		/// <param name="options">Method signature comparison options</param>
		/// <param name="sourceModule">The module that needs to find the method or <c>null</c></param>
		/// <returns>The method or <c>null</c> if it wasn't found</returns>
		public MethodDef? FindMethodCheckBaseType(UTF8String? name, MethodSig? sig, SigComparerOptions options, ModuleDef? sourceModule) {
			var td = this;
			IList<TypeSig>? typeArgs = null;
			var cycle = new BaseTypeCycleDetector(td);
			for (int i = 0; td is not null && i < MAX_BASE_TYPE_DEPTH; i++) {
				var md = td.FindMethod(name, sig, options, sourceModule, typeArgs);
				if (md is not null)
					return md;
				td = GetBaseTypeDef(td, ref typeArgs);
				if (cycle.IsCycle(td))
					break;
			}
			return null;
		}

		/// <summary>
		/// Finds a method by checking this type or any of its base types
		/// </summary>
		/// <param name="name">Method name</param>
		/// <returns>The method or <c>null</c> if it wasn't found</returns>
		public MethodDef? FindMethodCheckBaseType(UTF8String? name) {
			var td = this;
			var cycle = new BaseTypeCycleDetector(td);
			for (int i = 0; td is not null && i < MAX_BASE_TYPE_DEPTH; i++) {
				var md = td.FindMethod(name);
				if (md is not null)
					return md;
				td = td.BaseType.ResolveTypeDef();
				if (cycle.IsCycle(td))
					break;
			}
			return null;
		}

		/// <summary>
		/// Finds a field by checking this type or any of its base types
		/// </summary>
		/// <remarks>
		/// When a base type is a generic instance (eg. <c>D : B&lt;int&gt;</c>), the generic type
		/// arguments are substituted into the base type's field signature before it's compared.
		/// The signature must use the instantiated types (eg. <c>int32</c> instead of <c>!0</c>).
		/// Generic type vars of this type itself are not substituted.
		/// </remarks>
		/// <param name="name">Field name</param>
		/// <param name="sig">Field signature</param>
		/// <returns>The field or <c>null</c> if it wasn't found</returns>
		public FieldDef? FindFieldCheckBaseType(UTF8String? name, FieldSig? sig) => FindFieldCheckBaseType(name, sig, 0, null);

		/// <summary>
		/// Finds a field by checking this type or any of its base types
		/// </summary>
		/// <remarks>
		/// When a base type is a generic instance (eg. <c>D : B&lt;int&gt;</c>), the generic type
		/// arguments are substituted into the base type's field signature before it's compared.
		/// The signature must use the instantiated types (eg. <c>int32</c> instead of <c>!0</c>).
		/// Generic type vars of this type itself are not substituted.
		/// </remarks>
		/// <param name="name">Field name</param>
		/// <param name="sig">Field signature</param>
		/// <param name="options">Field signature comparison options</param>
		/// <returns>The field or <c>null</c> if it wasn't found</returns>
		public FieldDef? FindFieldCheckBaseType(UTF8String? name, FieldSig? sig, SigComparerOptions options) => FindFieldCheckBaseType(name, sig, options, null);

		/// <summary>
		/// Finds a field by checking this type or any of its base types
		/// </summary>
		/// <remarks>
		/// When a base type is a generic instance (eg. <c>D : B&lt;int&gt;</c>), the generic type
		/// arguments are substituted into the base type's field signature before it's compared.
		/// The signature must use the instantiated types (eg. <c>int32</c> instead of <c>!0</c>).
		/// Generic type vars of this type itself are not substituted.
		/// </remarks>
		/// <param name="name">Field name</param>
		/// <param name="sig">Field signature</param>
		/// <param name="options">Field signature comparison options</param>
		/// <param name="sourceModule">The module that needs to find the field or <c>null</c></param>
		/// <returns>The field or <c>null</c> if it wasn't found</returns>
		public FieldDef? FindFieldCheckBaseType(UTF8String? name, FieldSig? sig, SigComparerOptions options, ModuleDef? sourceModule) {
			var td = this;
			IList<TypeSig>? typeArgs = null;
			var cycle = new BaseTypeCycleDetector(td);
			for (int i = 0; td is not null && i < MAX_BASE_TYPE_DEPTH; i++) {
				var fd = td.FindField(name, sig, options, sourceModule, typeArgs);
				if (fd is not null)
					return fd;
				td = GetBaseTypeDef(td, ref typeArgs);
				if (cycle.IsCycle(td))
					break;
			}
			return null;
		}

		/// <summary>
		/// Finds a field by checking this type or any of its base types
		/// </summary>
		/// <param name="name">Field name</param>
		/// <returns>The field or <c>null</c> if it wasn't found</returns>
		public FieldDef? FindFieldCheckBaseType(UTF8String? name) {
			var td = this;
			var cycle = new BaseTypeCycleDetector(td);
			for (int i = 0; td is not null && i < MAX_BASE_TYPE_DEPTH; i++) {
				var fd = td.FindField(name);
				if (fd is not null)
					return fd;
				td = td.BaseType.ResolveTypeDef();
				if (cycle.IsCycle(td))
					break;
			}
			return null;
		}

		/// <summary>
		/// Finds an event by checking this type or any of its base types
		/// </summary>
		/// <remarks>
		/// When a base type is a generic instance (eg. <c>D : B&lt;int&gt;</c>), the generic type
		/// arguments are substituted into the base type's event type before it's compared.
		/// The type must use the instantiated types (eg. <c>int32</c> instead of <c>!0</c>).
		/// Generic type vars of this type itself are not substituted.
		/// </remarks>
		/// <param name="name">Event name</param>
		/// <param name="eventType">Event type</param>
		/// <returns>The event or <c>null</c> if it wasn't found</returns>
		public EventDef? FindEventCheckBaseType(UTF8String? name, ITypeDefOrRef? eventType) => FindEventCheckBaseType(name, eventType, 0, null);

		/// <summary>
		/// Finds an event by checking this type or any of its base types
		/// </summary>
		/// <remarks>
		/// When a base type is a generic instance (eg. <c>D : B&lt;int&gt;</c>), the generic type
		/// arguments are substituted into the base type's event type before it's compared.
		/// The type must use the instantiated types (eg. <c>int32</c> instead of <c>!0</c>).
		/// Generic type vars of this type itself are not substituted.
		/// </remarks>
		/// <param name="name">Event name</param>
		/// <param name="eventType">Event type</param>
		/// <param name="options">Event type comparison options</param>
		/// <returns>The event or <c>null</c> if it wasn't found</returns>
		public EventDef? FindEventCheckBaseType(UTF8String? name, ITypeDefOrRef? eventType, SigComparerOptions options) => FindEventCheckBaseType(name, eventType, options, null);

		/// <summary>
		/// Finds an event by checking this type or any of its base types
		/// </summary>
		/// <remarks>
		/// When a base type is a generic instance (eg. <c>D : B&lt;int&gt;</c>), the generic type
		/// arguments are substituted into the base type's event type before it's compared.
		/// The type must use the instantiated types (eg. <c>int32</c> instead of <c>!0</c>).
		/// Generic type vars of this type itself are not substituted.
		/// </remarks>
		/// <param name="name">Event name</param>
		/// <param name="eventType">Event type</param>
		/// <param name="options">Event type comparison options</param>
		/// <param name="sourceModule">The module that needs to find the event or <c>null</c></param>
		/// <returns>The event or <c>null</c> if it wasn't found</returns>
		public EventDef? FindEventCheckBaseType(UTF8String? name, ITypeDefOrRef? eventType, SigComparerOptions options, ModuleDef? sourceModule) {
			var td = this;
			IList<TypeSig>? typeArgs = null;
			var cycle = new BaseTypeCycleDetector(td);
			for (int i = 0; td is not null && i < MAX_BASE_TYPE_DEPTH; i++) {
				var ed = td.FindEvent(name, eventType, options, sourceModule, typeArgs);
				if (ed is not null)
					return ed;
				td = GetBaseTypeDef(td, ref typeArgs);
				if (cycle.IsCycle(td))
					break;
			}
			return null;
		}

		/// <summary>
		/// Finds an event by checking this type or any of its base types
		/// </summary>
		/// <param name="name">Event name</param>
		/// <returns>The event or <c>null</c> if it wasn't found</returns>
		public EventDef? FindEventCheckBaseType(UTF8String? name) {
			var td = this;
			var cycle = new BaseTypeCycleDetector(td);
			for (int i = 0; td is not null && i < MAX_BASE_TYPE_DEPTH; i++) {
				var ed = td.FindEvent(name);
				if (ed is not null)
					return ed;
				td = td.BaseType.ResolveTypeDef();
				if (cycle.IsCycle(td))
					break;
			}
			return null;
		}

		/// <summary>
		/// Finds a property by checking this type or any of its base types
		/// </summary>
		/// <remarks>
		/// When a base type is a generic instance (eg. <c>D : B&lt;int&gt;</c>), the generic type
		/// arguments are substituted into the base type's property signature before it's compared.
		/// The signature must use the instantiated types (eg. <c>int32</c> instead of <c>!0</c>).
		/// Generic type vars of this type itself are not substituted.
		/// </remarks>
		/// <param name="name">Property name</param>
		/// <param name="sig">Property signature</param>
		/// <returns>The property or <c>null</c> if it wasn't found</returns>
		public PropertyDef? FindPropertyCheckBaseType(UTF8String? name, PropertySig? sig) => FindPropertyCheckBaseType(name, sig, 0, null);

		/// <summary>
		/// Finds a property by checking this type or any of its base types
		/// </summary>
		/// <remarks>
		/// When a base type is a generic instance (eg. <c>D : B&lt;int&gt;</c>), the generic type
		/// arguments are substituted into the base type's property signature before it's compared.
		/// The signature must use the instantiated types (eg. <c>int32</c> instead of <c>!0</c>).
		/// Generic type vars of this type itself are not substituted.
		/// </remarks>
		/// <param name="name">Property name</param>
		/// <param name="sig">Property signature</param>
		/// <param name="options">Property signature comparison options</param>
		/// <returns>The property or <c>null</c> if it wasn't found</returns>
		public PropertyDef? FindPropertyCheckBaseType(UTF8String? name, PropertySig? sig, SigComparerOptions options) => FindPropertyCheckBaseType(name, sig, options, null);

		/// <summary>
		/// Finds a property by checking this type or any of its base types
		/// </summary>
		/// <remarks>
		/// When a base type is a generic instance (eg. <c>D : B&lt;int&gt;</c>), the generic type
		/// arguments are substituted into the base type's property signature before it's compared.
		/// The signature must use the instantiated types (eg. <c>int32</c> instead of <c>!0</c>).
		/// Generic type vars of this type itself are not substituted.
		/// </remarks>
		/// <param name="name">Property name</param>
		/// <param name="sig">Property signature</param>
		/// <param name="options">Property signature comparison options</param>
		/// <param name="sourceModule">The module that needs to find the property or <c>null</c></param>
		/// <returns>The property or <c>null</c> if it wasn't found</returns>
		public PropertyDef? FindPropertyCheckBaseType(UTF8String? name, PropertySig? sig, SigComparerOptions options, ModuleDef? sourceModule) {
			var td = this;
			IList<TypeSig>? typeArgs = null;
			var cycle = new BaseTypeCycleDetector(td);
			for (int i = 0; td is not null && i < MAX_BASE_TYPE_DEPTH; i++) {
				var pd = td.FindProperty(name, sig, options, sourceModule, typeArgs);
				if (pd is not null)
					return pd;
				td = GetBaseTypeDef(td, ref typeArgs);
				if (cycle.IsCycle(td))
					break;
			}
			return null;
		}

		/// <summary>
		/// Finds a property by checking this type or any of its base types
		/// </summary>
		/// <param name="name">Property name</param>
		/// <returns>The property or <c>null</c> if it wasn't found</returns>
		public PropertyDef? FindPropertyCheckBaseType(UTF8String? name) {
			var td = this;
			var cycle = new BaseTypeCycleDetector(td);
			for (int i = 0; td is not null && i < MAX_BASE_TYPE_DEPTH; i++) {
				var pd = td.FindProperty(name);
				if (pd is not null)
					return pd;
				td = td.BaseType.ResolveTypeDef();
				if (cycle.IsCycle(td))
					break;
			}
			return null;
		}

		/// <summary>
		/// Removes a method from this type. It also removes it from any properties and events of this type.
		/// A property or event of another type can also have it (eg. an accessor that is a method of the base type). It's not
		/// removed from them: the module can't be written until you do it.
		/// </summary>
		/// <param name="method">The method to remove</param>
		public void Remove(MethodDef? method) => Remove(method, false);

		/// <summary>
		/// Removes a method from this type. It also removes it from any properties and events of this type.
		/// A property or event of another type can also have it (eg. an accessor that is a method of the base type). It's not
		/// removed from them: the module can't be written until you do it.
		/// </summary>
		/// <param name="method">The method to remove</param>
		/// <param name="removeEmptyPropertiesEvents"><c>true</c> if we should remove all
		/// empty properties and events.</param>
		public void Remove(MethodDef? method, bool removeEmptyPropertiesEvents) {
			if (method is null)
				return;

			var properties = Properties;
			int count = properties.Count;
			for (int i = 0; i < count; i++) {
				var prop = properties[i];
				prop.GetMethods.Remove(method);
				prop.SetMethods.Remove(method);
				prop.OtherMethods.Remove(method);
			}

			var events = Events;
			count = events.Count;
			for (int i = 0; i < count; i++) {
				var evt = events[i];
				if (evt.AddMethod == method)
					evt.AddMethod = null;
				if (evt.RemoveMethod == method)
					evt.RemoveMethod = null;
				if (evt.InvokeMethod == method)
					evt.InvokeMethod = null;
				evt.OtherMethods.Remove(method);
			}

			if (removeEmptyPropertiesEvents) {
				RemoveEmptyProperties();
				RemoveEmptyEvents();
			}

			Methods.Remove(method);
		}

		void RemoveEmptyProperties() {
			var properties = Properties;
			for (int i = properties.Count - 1; i >= 0; i--) {
				if (properties[i].IsEmpty)
					properties.RemoveAt(i);
			}
		}

		void RemoveEmptyEvents() {
			var events = Events;
			for (int i = events.Count - 1; i >= 0; i--) {
				if (events[i].IsEmpty)
					events.RemoveAt(i);
			}
		}

		/// <inheritdoc/>
		void IListListener<FieldDef>.OnLazyAdd(int index, ref FieldDef value) => OnLazyAdd2(index, ref value);

		internal virtual void OnLazyAdd2(int index, ref FieldDef value) {
#if DEBUG
			if (value.DeclaringType != this)
				throw new InvalidOperationException("Added field's DeclaringType != this");
#endif
		}

		/// <inheritdoc/>
		void IListListener<FieldDef>.OnAdd(int index, FieldDef value) {
			if (value.DeclaringType is not null)
				throw new InvalidOperationException("Field is already owned by another type. Set DeclaringType to null first.");
			value.DeclaringType2 = this;
		}

		/// <inheritdoc/>
		void IListListener<FieldDef>.OnRemove(int index, FieldDef value) => value.DeclaringType2 = null;

		/// <inheritdoc/>
		void IListListener<FieldDef>.OnResize(int index) {
		}

		/// <inheritdoc/>
		void IListListener<FieldDef>.OnClear() {
			foreach (var field in fields!.GetEnumerable_NoLock())
				field.DeclaringType2 = null;
		}

		/// <inheritdoc/>
		void IListListener<MethodDef>.OnLazyAdd(int index, ref MethodDef value) => OnLazyAdd2(index, ref value);

		internal virtual void OnLazyAdd2(int index, ref MethodDef value) {
#if DEBUG
			if (value.DeclaringType != this)
				throw new InvalidOperationException("Added method's DeclaringType != this");
#endif
		}

		/// <inheritdoc/>
		void IListListener<MethodDef>.OnAdd(int index, MethodDef value) {
			if (value.DeclaringType is not null)
				throw new InvalidOperationException("Method is already owned by another type. Set DeclaringType to null first.");
			value.DeclaringType2 = this;
			value.Parameters.UpdateThisParameterType(this);
		}

		/// <inheritdoc/>
		void IListListener<MethodDef>.OnRemove(int index, MethodDef value) {
			value.DeclaringType2 = null;
			value.Parameters.UpdateThisParameterType(null);
		}

		/// <inheritdoc/>
		void IListListener<MethodDef>.OnResize(int index) {
		}

		/// <inheritdoc/>
		void IListListener<MethodDef>.OnClear() {
			foreach (var method in methods!.GetEnumerable_NoLock()) {
				method.DeclaringType2 = null;
				method.Parameters.UpdateThisParameterType(null);
			}
		}

		/// <inheritdoc/>
		void IListListener<TypeDef>.OnLazyAdd(int index, ref TypeDef value) {
#if DEBUG
			if (value.Module2 is not null)
				throw new InvalidOperationException("Added nested type's Module is not null");
			if (value.DeclaringType != this)
				throw new InvalidOperationException("Added nested type's DeclaringType != this");
#endif
		}

		/// <inheritdoc/>
		void IListListener<TypeDef>.OnAdd(int index, TypeDef value) {
			if (value.DeclaringType is not null)
				throw new InvalidOperationException("Nested type is already owned by another type. Set DeclaringType to null first.");
			if (value.Module is not null)
				throw new InvalidOperationException("Type is already owned by another module. Remove it from that module's type list.");
			value.DeclaringType2 = this;
		}

		/// <inheritdoc/>
		void IListListener<TypeDef>.OnRemove(int index, TypeDef value) {
			value.DeclaringType2 = null;
			value.Module2 = null;
		}

		/// <inheritdoc/>
		void IListListener<TypeDef>.OnResize(int index) {
		}

		/// <inheritdoc/>
		void IListListener<TypeDef>.OnClear() {
			foreach (var type in nestedTypes!.GetEnumerable_NoLock()) {
				type.DeclaringType2 = null;
				// Same as OnRemove(): a nested type read from metadata whose module hasn't been initialized yet
				// would otherwise return the module it was read from now that it has no declaring type
				type.Module2 = null;
			}
		}

		/// <inheritdoc/>
		void IListListener<EventDef>.OnLazyAdd(int index, ref EventDef value) => OnLazyAdd2(index, ref value);

		internal virtual void OnLazyAdd2(int index, ref EventDef value) {
#if DEBUG
			if (value.DeclaringType != this)
				throw new InvalidOperationException("Added event's DeclaringType != this");
#endif
		}

		/// <inheritdoc/>
		void IListListener<EventDef>.OnAdd(int index, EventDef value) {
			if (value.DeclaringType is not null)
				throw new InvalidOperationException("Event is already owned by another type. Set DeclaringType to null first.");
			value.DeclaringType2 = this;
		}

		/// <inheritdoc/>
		void IListListener<EventDef>.OnRemove(int index, EventDef value) => value.DeclaringType2 = null;

		/// <inheritdoc/>
		void IListListener<EventDef>.OnResize(int index) {
		}

		/// <inheritdoc/>
		void IListListener<EventDef>.OnClear() {
			foreach (var @event in events!.GetEnumerable_NoLock())
				@event.DeclaringType2 = null;
		}

		/// <inheritdoc/>
		void IListListener<PropertyDef>.OnLazyAdd(int index, ref PropertyDef value) => OnLazyAdd2(index, ref value);

		internal virtual void OnLazyAdd2(int index, ref PropertyDef value) {
#if DEBUG
			if (value.DeclaringType != this)
				throw new InvalidOperationException("Added property's DeclaringType != this");
#endif
		}

		/// <inheritdoc/>
		void IListListener<PropertyDef>.OnAdd(int index, PropertyDef value) {
			if (value.DeclaringType is not null)
				throw new InvalidOperationException("Property is already owned by another type. Set DeclaringType to null first.");
			value.DeclaringType2 = this;
		}

		/// <inheritdoc/>
		void IListListener<PropertyDef>.OnRemove(int index, PropertyDef value) => value.DeclaringType2 = null;

		/// <inheritdoc/>
		void IListListener<PropertyDef>.OnResize(int index) {
		}

		/// <inheritdoc/>
		void IListListener<PropertyDef>.OnClear() {
			foreach (var prop in properties!.GetEnumerable_NoLock())
				prop.DeclaringType2 = null;
		}

		/// <inheritdoc/>
		void IListListener<GenericParam>.OnLazyAdd(int index, ref GenericParam value) => OnLazyAdd2(index, ref value);

		internal virtual void OnLazyAdd2(int index, ref GenericParam value) {
#if DEBUG
			if (value.Owner != this)
				throw new InvalidOperationException("Added generic param's Owner != this");
#endif
		}

		/// <inheritdoc/>
		void IListListener<GenericParam>.OnAdd(int index, GenericParam value) {
			if (value.Owner is not null)
				throw new InvalidOperationException("Generic param is already owned by another type/method. Set Owner to null first.");
			value.Owner = this;
		}

		/// <inheritdoc/>
		void IListListener<GenericParam>.OnRemove(int index, GenericParam value) => value.Owner = null;

		/// <inheritdoc/>
		void IListListener<GenericParam>.OnResize(int index) {
		}

		/// <inheritdoc/>
		void IListListener<GenericParam>.OnClear() {
			foreach (var gp in genericParameters!.GetEnumerable_NoLock())
				gp.Owner = null;
		}

		/// <summary>
		/// FInd a method implementation method
		/// </summary>
		/// <param name="mdr">Method</param>
		/// <returns></returns>
		protected MethodDef? FindMethodImplMethod(IMethodDefOrRef? mdr) {
			// Check common case first
			if (mdr is MethodDef md)
				return md;

			// Must be a member ref
			if (mdr is not MemberRef mr)
				return null;

			// If Class is MethodDef, then it should be a vararg method
			if (mr.Class is MethodDef parentMethod)
				return parentMethod;

			return GetMethodImplType(mr.Class)?.FindMethod(mr.Name, mr.MethodSig);
		}

		// Gets the type of a MemberRef that is the method body of a MethodImpl row
		private protected TypeDef? GetMethodImplType(IMemberRefParent? parent) {
			// If it's a TypeSpec, it must be a generic instance type or a class (`CLASS token`: ilasm writes it for
			// `.override ... with method instance void class C::M()` in the class scope). Like the CLR
			// (MethodTableBuilder::FindMethodDeclarationForMethodImpl()), no other signature is accepted.
			// A generic type can't be a TypeSpec (the CLR and the signature reader reject it), so only a TypeDef or
			// TypeRef is used below.
			if (parent is TypeSpec ts) {
				parent = ts.TypeSig switch {
					GenericInstSig gis => gis.GenericType?.TypeDefOrRef,
					ClassSig classSig => classSig.TypeDefOrRef,
					_ => null,
				};
				if (parent is null)
					return null;
			}

			var td = parent as TypeDef;
			// The body must be a method of this type. Several types can have the same name (.NET 10 or later loads such an
			// assembly), so another type could be found below.
			if (parent is TypeRef typeRef && (IsSameName(typeRef) || HasOriginalName(typeRef)))
				td = this;
			if (td is null) {
				// If it's a TypeRef, resolve it as if it is a reference to a type in the
				// current module, even if its ResolutionScope happens to be some other
				// assembly/module (that's what the CLR does). The CLR searches the TypeDef
				// table (MDInternalRO::FindTypeDef()), not its type hash table, so the global
				// type and the types nested in it are found too.
				if (parent is TypeRef tr && Module is ModuleDef module)
					td = FindOriginalType(tr) ?? module.Find(tr, canReferenceGlobalType: true);
			}
			return td;
		}

		// Checks the names of the types and of their enclosing types
		bool IsSameName(TypeRef typeRef) {
			TypeRef? tr = typeRef;
			TypeDef? td = this;
			for (int i = 0; i < RecursionCounter.MAX_RECURSION_COUNT; i++) {
				if (tr.Name != td.Name || UTF8String.ToSystemStringOrEmpty(tr.Namespace) != UTF8String.ToSystemStringOrEmpty(td.Namespace))
					return false;
				tr = tr.ResolutionScope as TypeRef;
				td = td.DeclaringType;
				if (tr is null || td is null)
					return tr is null && td is null;
			}
			return false;
		}

		// Finds a type of the module by the name it had when the module was loaded
		private protected virtual TypeDef? FindOriginalType(TypeRef typeRef) => null;

		// Same as IsSameName() but the names are the names the types had when the module was loaded
		private protected virtual bool HasOriginalName(TypeRef typeRef) => false;

		/// <inheritdoc/>
		public override string ToString() => FullName;
	}

	/// <summary>
	/// A TypeDef row created by the user and not present in the original .NET file
	/// </summary>
	public class TypeDefUser : TypeDef {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		public TypeDefUser(UTF8String? name)
			: this(null, name, null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="namespace">Namespace</param>
		/// <param name="name">Name</param>
		public TypeDefUser(UTF8String? @namespace, UTF8String? name)
			: this(@namespace, name, null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		/// <param name="baseType">Base class or <c>null</c> if it's an interface</param>
		public TypeDefUser(UTF8String? name, ITypeDefOrRef? baseType)
			: this(null, name, baseType) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="namespace">Namespace</param>
		/// <param name="name">Name</param>
		/// <param name="baseType">Base class or <c>null</c> if it's an interface</param>
		public TypeDefUser(UTF8String? @namespace, UTF8String? name, ITypeDefOrRef? baseType) {
			fields = new(this);
			methods = new(this);
			genericParameters = new(this);
			nestedTypes = new(this);
			events = new(this);
			properties = new(this);
			this.@namespace = UTF8String.EmptyIfNull(@namespace);
			this.name = UTF8String.EmptyIfNull(name);
			this.baseType = baseType;
			baseType_isInitialized = true;
		}
	}

	/// <summary>
	/// Created from a row in the TypeDef table
	/// </summary>
	sealed class TypeDefMD : TypeDef, IMDTokenProviderMD {
		// Bits that are set when a list or collection was looked for and the file has no rows for it:
		// the Has*_No*() methods are called again and again as long as nobody needs the (empty) list
		// itself, and they'd search the table every time. A lost update (two threads, two bits) only
		// means one more search.
		const byte NoGenericParamRows = 1, NoDeclSecurityRows = 2, NoCustomAttributeRows = 4;
		byte knownEmpty;

		internal ModuleDefMD ReaderModule { get; }

		readonly uint extendsCodedToken;
		Dictionary<uint, IList<MethodOverrideTokens>>? methodRidToOverrides;
		// Set when InitializeMethodSemanticsAttributes() has updated all the methods of the properties and events
		volatile bool methodSemanticsInitialized;

		/// <inheritdoc/>
		public uint OrigRid { get; }

		/// <inheritdoc/>
		protected override ITypeDefOrRef? GetBaseType_NoLock() => ReaderModule.ResolveTypeDefOrRef(extendsCodedToken, new GenericParamContext(this));

		/// <inheritdoc/>
		protected override void InitializeFields() {
			var list = ReaderModule.Metadata.GetFieldRidList(OrigRid);
			var tmp = ReaderModule.CreateFieldList(list, this);
			Interlocked.CompareExchange(ref fields, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeMethods() {
			var list = ReaderModule.Metadata.GetMethodRidList(OrigRid);
			var tmp = ReaderModule.CreateMethodList(list, this);
			Interlocked.CompareExchange(ref methods, tmp, null);
		}

		private protected override bool HasGenericParameters_NoList() {
			if ((knownEmpty & NoGenericParamRows) != 0)
				return false;
			// The list is created if it won't be empty: the rows are only searched for once
			var list = ReaderModule.Metadata.GetGenericParamRidList(Table.TypeDef, OrigRid);
			if (list.Count == 0) {
				knownEmpty |= NoGenericParamRows;
				return false;
			}
			var tmp = ReaderModule.CreateGenericParamList(list, this);
			return (Interlocked.CompareExchange(ref genericParameters, tmp, null) ?? tmp).Count > 0;
		}

		private protected override bool HasDeclSecurities_NoList() {
			if ((knownEmpty & NoDeclSecurityRows) != 0)
				return false;
			var list = ReaderModule.Metadata.GetDeclSecurityRidList(Table.TypeDef, OrigRid);
			if (list.Count == 0) {
				knownEmpty |= NoDeclSecurityRows;
				return false;
			}
			var tmp = ReaderModule.CreateDeclSecurityList(list, null);
			return (Interlocked.CompareExchange(ref declSecurities, tmp, null) ?? tmp).Count > 0;
		}

		/// <inheritdoc/>
		protected override void InitializeGenericParameters() {
			var list = ReaderModule.Metadata.GetGenericParamRidList(Table.TypeDef, OrigRid);
			var tmp = ReaderModule.CreateGenericParamList(list, this);
			Interlocked.CompareExchange(ref genericParameters, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeInterfaces() {
			var list = ReaderModule.Metadata.GetInterfaceImplRidList(OrigRid);
			var tmp = list.Count == 0 ? new LazyList<InterfaceImpl>() :
				new LazyList<InterfaceImpl, RidList>(list.Count, list, (list2, index) => ReaderModule.ResolveInterfaceImpl(list2[index], new GenericParamContext(this))!);
			Interlocked.CompareExchange(ref interfaces, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeDeclSecurities() {
			var list = ReaderModule.Metadata.GetDeclSecurityRidList(Table.TypeDef, OrigRid);
			var tmp = ReaderModule.CreateDeclSecurityList(list, null);
			Interlocked.CompareExchange(ref declSecurities, tmp, null);
		}

		/// <inheritdoc/>
		protected override ClassLayout? GetClassLayout_NoLock() => ReaderModule.ResolveClassLayout(ReaderModule.Metadata.GetClassLayoutRid(OrigRid));

		/// <inheritdoc/>
		protected override TypeDef? GetDeclaringType2_NoLock() {
			// The global type is never a nested type (its NestedClass row is ignored, see the constructor)
			if (OrigRid == 1)
				return null;
			if (!ReaderModule.TablesStream.TryReadNestedClassRow(ReaderModule.Metadata.GetNestedClassRid(OrigRid), out var row))
				return null;
			return ReaderModule.ResolveTypeDef(CodedToken.GetTokenRid(Table.TypeDef, row.EnclosingClass));
		}

		TypeDef? DeclaringType2_NoLock {
			get {
				if (!declaringType2_isInitialized) {
					declaringType2 = GetDeclaringType2_NoLock();
					declaringType2_isInitialized = true;
				}
				return declaringType2;
			}
		}

		/// <inheritdoc/>
		protected override void InitializeEvents() {
			var mapRid = ReaderModule.Metadata.GetEventMapRid(OrigRid);
			var list = ReaderModule.Metadata.GetEventRidList(mapRid);
			var tmp = ReaderModule.CreateEventList(list, this);
			Interlocked.CompareExchange(ref events, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeProperties() {
			var mapRid = ReaderModule.Metadata.GetPropertyMapRid(OrigRid);
			var list = ReaderModule.Metadata.GetPropertyRidList(mapRid);
			var tmp = ReaderModule.CreatePropertyList(list, this);
			Interlocked.CompareExchange(ref properties, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeNestedTypes() {
			var list = ReaderModule.Metadata.GetNestedClassRidList(OrigRid);
			var tmp = ReaderModule.CreateTypeDefList(list, this);
			Interlocked.CompareExchange(ref nestedTypes, tmp, null);
		}

		private protected override bool HasCustomAttributes_NoCollection() {
			if ((knownEmpty & NoCustomAttributeRows) != 0)
				return false;
			// The collection is created if it won't be empty: the rows are only searched for once
			var tmp = ReaderModule.TryCreateCustomAttributeCollection(Table.TypeDef, OrigRid);
			if (tmp is null) {
				knownEmpty |= NoCustomAttributeRows;
				return false;
			}
			return (Interlocked.CompareExchange(ref customAttributes, tmp, null) ?? tmp).Count > 0;
		}

		/// <inheritdoc/>
		protected override void InitializeCustomAttributes() {
			var tmp = ReaderModule.CreateCustomAttributeCollection(Table.TypeDef, OrigRid);
			Interlocked.CompareExchange(ref customAttributes, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeCustomDebugInfos() {
			var list = new List<PdbCustomDebugInfo>();
			ReaderModule.InitializeCustomDebugInfos(new MDToken(MDToken.Table, OrigRid), new GenericParamContext(this), list);
			Interlocked.CompareExchange(ref customDebugInfos, list, null);
		}

		/// <inheritdoc/>
		protected override ModuleDef? GetModule2_NoLock() => DeclaringType2_NoLock is not null ? null : ReaderModule;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="readerModule">The module which contains this <c>TypeDef</c> row</param>
		/// <param name="rid">Row ID</param>
		public TypeDefMD(ModuleDefMD readerModule, uint rid) {
			OrigRid = rid;
			this.rid = rid;
			ReaderModule = readerModule;
			bool b = readerModule.TablesStream.TryReadTypeDefRow(OrigRid, out var row);
			Debug2.Assert(b);
			extendsCodedToken = row.Extends;
			attributes = unchecked((int)row.Flags);
			// The NestedClass row of the global type is ignored (it's always the first top-level type). Its nested
			// visibility is cleared too, else a written file would have a nested visibility without a NestedClass row
			// and the CLR wouldn't load the module type.
			if (rid == 1 && IsNestedVisibility(attributes) && readerModule.Metadata.GetNestedClassRid(1) != 0)
				attributes = (attributes & ~(int)TypeAttributes.VisibilityMask) |
					(int)((attributes & (int)TypeAttributes.VisibilityMask) == (int)TypeAttributes.NestedPublic ? TypeAttributes.Public : TypeAttributes.NotPublic);
			name = readerModule.StringsStream.ReadNoNull(row.Name);
			@namespace = readerModule.StringsStream.ReadNoNull(row.Namespace);
		}

		static bool IsNestedVisibility(int attributes) => (attributes & (int)TypeAttributes.VisibilityMask) > (int)TypeAttributes.Public;

		/// <summary>
		/// Gets the element type of the enum's underlying type when the module was loaded, or <see cref="ElementType.End"/> if the
		/// type wasn't an enum or if the underlying type isn't a primitive type. If the type of the enum's field is another enum,
		/// it's that enum's original type, see <see cref="TypeDef.GetEnumUnderlyingType"/>.
		/// </summary>
		internal ElementType GetOriginalEnumElementType() {
			var td = this;
			for (int i = 0; ; i++) {
				var elementType = td.GetOriginalEnumFieldType(out var fieldType);
				if (elementType != ElementType.End || fieldType is null)
					return elementType;
				var enumSig = fieldType as ValueTypeSig ?? (fieldType as GenericInstSig)?.GenericType as ValueTypeSig;
				if (enumSig is null || i >= maxEnums)
					return ElementType.End;
				if (td.ReaderModule.CorLibTypes.GetCorLibTypeSig(enumSig.TypeDefOrRef) is { IsPrimitive: true } corLibType)
					return ToEnumElementType(corLibType);
				var enumType = enumSig.TypeDef ?? enumSig.TypeRef?.Resolve();
				// A new enum only has its current type
				if (enumType is not TypeDefMD enumTypeMD)
					return enumType?.IsEnum == true ? ToEnumElementType(enumType.GetEnumUnderlyingType()) : ElementType.End;
				td = enumTypeMD;
			}
		}

		static ElementType ToEnumElementType(TypeSig? type) => type?.ElementType is >= ElementType.Boolean and <= ElementType.R8 and var elementType ? elementType : ElementType.End;

		// Returns the original type of the enum's field, or End if it's not a primitive type: fieldType is then the type, or null if
		// the type wasn't an enum
		ElementType GetOriginalEnumFieldType(out TypeSig? fieldType) {
			fieldType = null;
			if (!ReaderModule.TablesStream.TryReadTypeDefRow(OrigRid, out var typeRow) || (typeRow.Flags & (uint)TypeAttributes.ClassSemanticsMask) != (uint)TypeAttributes.Class)
				return ElementType.End;
			if (ReaderModule.ResolveTypeDefOrRef(extendsCodedToken) is not ITypeDefOrRef baseType || !IsCorLibType(baseType, enumString))
				return ElementType.End;
			// The first instance field with a valid signature, see GetEnumFieldType()
			var ignoredFields = ReaderModule.IsReadLikeMono ? FieldAttributes.Static : FieldAttributes.Static | FieldAttributes.Literal;
			var list = ReaderModule.Metadata.GetFieldRidList(OrigRid);
			for (int i = 0; i < list.Count; i++) {
				if (!ReaderModule.TablesStream.TryReadFieldRow(list[i], out var row) || (row.Flags & (int)ignoredFields) != 0)
					continue;
				// PERF: it's almost always a primitive type. This is called for every enum value in a custom attribute.
				if (ReaderModule.BlobStream.TryCreateReader(row.Signature, out var reader) && reader.Length == 2 &&
					reader.ReadByte() == (byte)CallingConvention.Field && (ElementType)reader.ReadByte() is >= ElementType.Boolean and <= ElementType.R8 and var elementType)
					return elementType;
				if (ReaderModule.ReadSignature(row.Signature, new GenericParamContext(this)) is FieldSig { IsInvalid: false } fieldSig) {
					fieldType = fieldSig.Type.RemoveModifiers();
					return ToEnumElementType(fieldType);
				}
			}
			return ElementType.End;
		}

		/// <summary>
		/// Gets all methods <paramref name="method"/> overrides
		/// </summary>
		/// <param name="method">The method</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A list (possibly empty) of all methods <paramref name="method"/> overrides</returns>
		internal IList<MethodOverride> GetMethodOverrides(MethodDefMD method, GenericParamContext gpContext) {
			if (method is null)
				return [];

			if (methodRidToOverrides is null)
				InitializeMethodOverrides();

			if (methodRidToOverrides.TryGetValue(method.OrigRid, out var overrides)) {
				var newList = new List<MethodOverride>(overrides.Count);

				for (int i = 0; i < overrides.Count; i++) {
					var ovr = overrides[i];
					var newMethodBody = (IMethodDefOrRef?)ReaderModule.ResolveToken(ovr.MethodBodyToken, gpContext);
					var newMethodDeclaration = (IMethodDefOrRef?)ReaderModule.ResolveToken(ovr.MethodDeclarationToken, gpContext);
					newList.Add(new MethodOverride(newMethodBody, newMethodDeclaration));
				}
				return newList;
			}
			return [];
		}

		readonly struct MethodOverrideTokens {
			public readonly uint MethodBodyToken;
			public readonly uint MethodDeclarationToken;

			public MethodOverrideTokens(uint methodBodyToken, uint methodDeclarationToken) {
				MethodBodyToken = methodBodyToken;
				MethodDeclarationToken = methodDeclarationToken;
			}
		}

		[MemberNotNull(nameof(methodRidToOverrides))]
		void InitializeMethodOverrides() {
			var newMethodRidToOverrides = new Dictionary<uint, IList<MethodOverrideTokens>>();

			Dictionary<UTF8String, List<OriginalMethod>>? methodsByName = null;
			var ridList = ReaderModule.Metadata.GetMethodImplRidList(OrigRid);
			for (int i = 0; i < ridList.Count; i++) {
				if (!ReaderModule.TablesStream.TryReadMethodImplRow(ridList[i], out var row))
					continue;

				var methodBody = ReaderModule.ResolveMethodDefOrRef(row.MethodBody);
				var methodDecl = ReaderModule.ResolveMethodDefOrRef(row.MethodDeclaration);
				if (methodBody is null || methodDecl is null)
					continue;   // Should only happen if some obfuscator added invalid metadata

				// Find the real method. This is usually methodBody since it's usually a
				// MethodDef. The CLR only allows method bodies in the current type, and
				// so shall we.
				// Only what's in the file is used: the methods could've been renamed, moved, removed, or got another rid
				// before the first method's overrides are read.
				uint rid = FindMethodImplMethodRid(methodBody, ref methodsByName);
				if (ReaderModule.Metadata.GetOwnerTypeOfMethod(rid) != OrigRid)
					continue;

				if (!newMethodRidToOverrides.TryGetValue(rid, out var overrides))
					newMethodRidToOverrides[rid] = overrides = [];
				overrides.Add(new MethodOverrideTokens(GetOriginalToken(methodBody), GetOriginalToken(methodDecl)));
			}
			Interlocked.CompareExchange(ref methodRidToOverrides, newMethodRidToOverrides, null);
		}

		static uint GetOriginalToken(IMethodDefOrRef method) => new MDToken(method.MDToken.Table, ((IMDTokenProviderMD)method).OrigRid).Raw;

		// Same as FindMethodImplMethod() but it uses the names and signatures in the file. Returns 0 if it wasn't found.
		uint FindMethodImplMethodRid(IMethodDefOrRef methodBody, ref Dictionary<UTF8String, List<OriginalMethod>>? methodsByName) {
			if (methodBody is MethodDefMD md)
				return md.OrigRid;
			if (methodBody is not MemberRefMD mr || !ReaderModule.TablesStream.TryReadMemberRefRow(mr.OrigRid, out var mrRow))
				return 0;
			var parent = ReaderModule.ResolveMemberRefParent(mrRow.Class);
			if (parent is MethodDefMD parentMethod)
				return parentMethod.OrigRid;
			if (GetMethodImplType(parent) != this || ReaderModule.ReadSignature(mrRow.Signature, new GenericParamContext(this)) is not MethodSig mrSig)
				return 0;

			// Usually no body is a MemberRef
			methodsByName ??= CreateOriginalMethodsByName();
			if (!methodsByName.TryGetValue(ReaderModule.StringsStream.ReadNoNull(mrRow.Name), out var methods))
				return 0;
			foreach (var method in methods) {
				method.Signature ??= SignatureReader.ReadMethodDefSig(ReaderModule, method.SignatureOffset, new GenericParamContext(this)) as MethodSig ?? MethodSig.CreateInvalid();
				if (!method.Signature.IsInvalid && new SigComparer().Equals(method.Signature, mrSig))
					return method.Rid;
			}
			return 0;
		}

		sealed class OriginalMethod(uint rid, uint signatureOffset) {
			public readonly uint Rid = rid;
			public readonly uint SignatureOffset = signatureOffset;
			public MethodSig? Signature;
		}

		Dictionary<UTF8String, List<OriginalMethod>> CreateOriginalMethodsByName() {
			var result = new Dictionary<UTF8String, List<OriginalMethod>>();
			var list = ReaderModule.Metadata.GetMethodRidList(OrigRid);
			for (int i = 0; i < list.Count; i++) {
				if (!ReaderModule.TablesStream.TryReadMethodRow(list[i], out var row))
					continue;
				// FindMethod() doesn't find private scope methods
				if ((row.Flags & (int)MethodAttributes.MemberAccessMask) == (int)MethodAttributes.PrivateScope)
					continue;
				var name = ReaderModule.StringsStream.ReadNoNull(row.Name);
				if (!result.TryGetValue(name, out var methods))
					result[name] = methods = [];
				methods.Add(new OriginalMethod(list[i], row.Signature));
			}
			return result;
		}

		private protected override TypeDef? FindOriginalType(TypeRef typeRef) => ReaderModule.FindOriginalTypeDef(typeRef);

		private protected override bool HasOriginalName(TypeRef typeRef) {
			TypeRef? tr = typeRef;
			uint rid = OrigRid;
			for (int i = 0; i < RecursionCounter.MAX_RECURSION_COUNT; i++) {
				if (!ReaderModule.HasOriginalName(rid, tr))
					return false;
				tr = tr.ResolutionScope as TypeRef;
				rid = ReaderModule.TablesStream.TryReadNestedClassRow(ReaderModule.Metadata.GetNestedClassRid(rid), out var row) ? CodedToken.GetTokenRid(Table.TypeDef, row.EnclosingClass) : 0;
				if (tr is null || rid == 0)
					return tr is null && rid == 0;
			}
			return false;
		}

		/// <summary>
		/// Initializes all <see cref="MethodDef.semAttrs"/>. Only those <see cref="MethodDef"/>s
		/// that are property or event handlers get updated. It only reads the metadata the first time: the
		/// other methods of the type would read all the properties and events again.
		/// </summary>
		internal void InitializeMethodSemanticsAttributes() {
			if (methodSemanticsInitialized)
				return;
			var mapRid = ReaderModule.Metadata.GetPropertyMapRid(OrigRid);
			var list = ReaderModule.Metadata.GetPropertyRidList(mapRid);
			for (int i = 0; i < list.Count; i++) {
				var ridList = ReaderModule.Metadata.GetMethodSemanticsRidList(Table.Property, list[i]);
				for (int j = 0; j < ridList.Count; j++) {
					if (!ReaderModule.TablesStream.TryReadMethodSemanticsRow(ridList[j], out var row))
						continue;
					var method = ReaderModule.ResolveMethod(CodedToken.GetTokenRid(Table.Method, row.Method));
					if (method is null)
						continue;

					Interlocked.CompareExchange(ref method.semAttrs, row.Semantic | MethodDef.SEMATTRS_INITD, 0);
				}
			}

			mapRid = ReaderModule.Metadata.GetEventMapRid(OrigRid);
			list = ReaderModule.Metadata.GetEventRidList(mapRid);
			for (int i = 0; i < list.Count; i++) {
				var ridList = ReaderModule.Metadata.GetMethodSemanticsRidList(Table.Event, list[i]);
				for (int j = 0; j < ridList.Count; j++) {
					if (!ReaderModule.TablesStream.TryReadMethodSemanticsRow(ridList[j], out var row))
						continue;
					var method = ReaderModule.ResolveMethod(CodedToken.GetTokenRid(Table.Method, row.Method));
					if (method is null)
						continue;

					Interlocked.CompareExchange(ref method.semAttrs, row.Semantic | MethodDef.SEMATTRS_INITD, 0);
				}
			}
			methodSemanticsInitialized = true;
		}

		/// <summary>
		/// Initializes a property's special methods
		/// </summary>
		/// <param name="prop">The property</param>
		/// <param name="getMethods">Updated with a list of all get methods</param>
		/// <param name="setMethods">Updated with a list of all set methods</param>
		/// <param name="otherMethods">Updated with a list of all other methods</param>
		internal void InitializeProperty(PropertyDefMD prop, out IList<MethodDef> getMethods, out IList<MethodDef> setMethods, out IList<MethodDef> otherMethods) {
			var getList = new List<MethodDef>();
			var setList = new List<MethodDef>();
			var otherList = new List<MethodDef>();
			getMethods = getList;
			setMethods = setList;
			otherMethods = otherList;
			if (prop is null)
				return;
			HashSet<MethodDef>? getSet = null, setSet = null, otherSet = null;

			var ridList = ReaderModule.Metadata.GetMethodSemanticsRidList(Table.Property, prop.OrigRid);
			for (int i = 0; i < ridList.Count; i++) {
				if (!ReaderModule.TablesStream.TryReadMethodSemanticsRow(ridList[i], out var row))
					continue;
				// It can be a method of another type: System.Reflection accepts a method of a base type or of an interface, and
				// throws if it's a method of any other type. It's not checked, the base type can be in another assembly.
				var method = ReaderModule.ResolveMethod(CodedToken.GetTokenRid(Table.Method, row.Method));
				if (method is null)
					continue;
				if (method.DeclaringType != this)
					prop.WasMovedBeforeRead = true;

				// It's documented to be flags, but the CLR compares the whole value
				switch ((MethodSemanticsAttributes)row.Semantic) {
				case MethodSemanticsAttributes.Setter:
					AddNoDuplicate(setList, ref setSet, method);
					break;

				case MethodSemanticsAttributes.Getter:
					AddNoDuplicate(getList, ref getSet, method);
					break;

				case MethodSemanticsAttributes.AddOn:
				case MethodSemanticsAttributes.RemoveOn:
				case MethodSemanticsAttributes.Fire:
					// Not a method of a property
					break;

				default:
					// Other, no bit or more than one bit: System.Reflection returns it as an other method
					AddNoDuplicate(otherList, ref otherSet, method);
					break;
				}
			}
		}

		// The lists of a property or an event that a compiler wrote have 0-2 methods. A set is only created
		// when a list gets long, eg. a property with thousands of rows in the MethodSemantics table.
		static void AddNoDuplicate(List<MethodDef> list, ref HashSet<MethodDef>? set, MethodDef method) {
			if (set is null) {
				if (list.Count < 8) {
					if (!list.Contains(method))
						list.Add(method);
					return;
				}
				set = new(list);
			}
			if (set.Add(method))
				list.Add(method);
		}

		/// <summary>
		/// Initializes an event's special methods
		/// </summary>
		/// <param name="evt">The event</param>
		/// <param name="addMethod">Updated with the addOn method or <c>null</c> if none</param>
		/// <param name="invokeMethod">Updated with the fire method or <c>null</c> if none</param>
		/// <param name="removeMethod">Updated with the removeOn method or <c>null</c> if none</param>
		/// <param name="otherMethods">Updated with a list of all other methods</param>
		internal void InitializeEvent(EventDefMD evt, out MethodDef? addMethod, out MethodDef? invokeMethod, out MethodDef? removeMethod, out IList<MethodDef> otherMethods) {
			addMethod = null;
			invokeMethod = null;
			removeMethod = null;
			var otherList = new List<MethodDef>();
			otherMethods = otherList;
			if (evt is null)
				return;
			HashSet<MethodDef>? otherSet = null;

			var ridList = ReaderModule.Metadata.GetMethodSemanticsRidList(Table.Event, evt.OrigRid);
			for (int i = 0; i < ridList.Count; i++) {
				if (!ReaderModule.TablesStream.TryReadMethodSemanticsRow(ridList[i], out var row))
					continue;
				// It can be a method of another type, see InitializeProperty()
				var method = ReaderModule.ResolveMethod(CodedToken.GetTokenRid(Table.Method, row.Method));
				if (method is null)
					continue;
				if (method.DeclaringType != this)
					evt.WasMovedBeforeRead = true;

				// It's documented to be flags, but the CLR compares the whole value. If there's more than
				// one method of a kind, System.Reflection uses the last one.
				switch ((MethodSemanticsAttributes)row.Semantic) {
				case MethodSemanticsAttributes.AddOn:
					addMethod = method;
					break;

				case MethodSemanticsAttributes.RemoveOn:
					removeMethod = method;
					break;

				case MethodSemanticsAttributes.Fire:
					invokeMethod = method;
					break;

				case MethodSemanticsAttributes.Getter:
				case MethodSemanticsAttributes.Setter:
					// Not a method of an event
					break;

				default:
					// Other, no bit or more than one bit: System.Reflection returns it as an other method
					AddNoDuplicate(otherList, ref otherSet, method);
					break;
				}
			}
		}

		/// <inheritdoc/>
		internal override void OnLazyAdd2(int index, ref FieldDef value) {
			if (value.DeclaringType != this) {
				// More than one owner... This module has invalid metadata.
				value = ReaderModule.ForceUpdateRowId(ReaderModule.ReadField(value.Rid).InitializeAll());
				value.DeclaringType2 = this;
			}
		}

		/// <inheritdoc/>
		internal override void OnLazyAdd2(int index, ref MethodDef value) {
			if (value.DeclaringType != this) {
				// More than one owner... This module has invalid metadata.
				value = ReaderModule.ForceUpdateRowId(ReaderModule.ReadMethod(value.Rid).InitializeAll());
				value.DeclaringType2 = this;
				value.Parameters.UpdateThisParameterType(this);
			}
		}

		/// <inheritdoc/>
		internal override void OnLazyAdd2(int index, ref EventDef value) {
			if (value.DeclaringType != this) {
				// More than one owner... This module has invalid metadata.
				value = ReaderModule.ForceUpdateRowId(ReaderModule.ReadEvent(value.Rid).InitializeAll());
				value.DeclaringType2 = this;
			}
		}

		/// <inheritdoc/>
		internal override void OnLazyAdd2(int index, ref PropertyDef value) {
			if (value.DeclaringType != this) {
				// More than one owner... This module has invalid metadata.
				value = ReaderModule.ForceUpdateRowId(ReaderModule.ReadProperty(value.Rid).InitializeAll());
				value.DeclaringType2 = this;
			}
		}

		/// <inheritdoc/>
		internal override void OnLazyAdd2(int index, ref GenericParam value) {
			if (value.Owner != this) {
				// More than one owner... This module has invalid metadata.
				value = ReaderModule.ForceUpdateRowId(ReaderModule.ReadGenericParam(value.Rid).InitializeAll());
				value.Owner = this;
			}
		}
	}
}
