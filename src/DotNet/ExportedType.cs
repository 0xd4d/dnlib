// dnlib: See LICENSE.txt for more info

using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb;
using dnlib.Threading;
using dnlib.Utils;

namespace dnlib.DotNet {
	/// <summary>
	/// A high-level representation of a row in the ExportedType table
	/// </summary>
	public abstract class ExportedType : IHasCustomAttribute, IImplementation, IHasCustomDebugInformation, IType {
		/// <summary>
		/// The row id in its table
		/// </summary>
		protected uint rid;

		readonly NonRecursiveLock theLock = NonRecursiveLock.Create();

		/// <summary>
		/// The owner module
		/// </summary>
		protected ModuleDef? module;

		/// <inheritdoc/>
		public MDToken MDToken => new(Table.ExportedType, rid);

		/// <inheritdoc/>
		public uint Rid {
			get => rid;
			set => rid = value;
		}

		/// <inheritdoc/>
		public int HasCustomAttributeTag => 17;

		/// <inheritdoc/>
		public int ImplementationTag => 2;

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
		public bool HasCustomAttributes => CustomAttributes.Count > 0;

		/// <inheritdoc/>
		public int HasCustomDebugInformationTag => 17;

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

		/// <inheritdoc/>
		public bool IsValueType {
			get {
				var td = Resolve();
				return td is not null && td.IsValueType;
			}
		}

		/// <inheritdoc/>
		public bool IsPrimitive => this.IsPrimitive();

		/// <inheritdoc/>
		string IType.TypeName => TypeName;

		/// <inheritdoc/>
		[AllowNull]
		public UTF8String Name {
			get => typeName;
			set => TypeName = value;
		}

		/// <inheritdoc/>
		public string ReflectionName => FullNameFactory.Name(this, true, null);

		/// <inheritdoc/>
		public string Namespace => TypeNamespace;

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
		public IScope? Scope => FullNameFactory.Scope(this);

		/// <inheritdoc/>
		public ITypeDefOrRef? ScopeType => FullNameFactory.ScopeType(this);

		/// <summary>
		/// Always returns <c>false</c> since a <see cref="ExportedType"/> does not contain any
		/// <see cref="GenericVar"/> or <see cref="GenericMVar"/>.
		/// </summary>
		public bool ContainsGenericParameter => false;

		/// <inheritdoc/>
		public ModuleDef? Module => module;

		/// <summary>
		/// Same as <see cref="Module"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public ModuleDef ModuleOrThrow => OrThrowHelper.NotNullOptional(Module, nameof(Module));

		/// <inheritdoc/>
		bool IIsTypeOrMethod.IsMethod => false;

		/// <inheritdoc/>
		bool IIsTypeOrMethod.IsType => true;

		/// <inheritdoc/>
		int IGenericParameterProvider.NumberOfGenericParameters => 0;

		/// <summary>
		/// From column ExportedType.Flags
		/// </summary>
		public TypeAttributes Attributes {
			get => unchecked((TypeAttributes)attributes);
			set => attributes = unchecked((int)value);
		}
		/// <summary>Attributes</summary>
		protected int attributes;

		/// <summary>
		/// From column ExportedType.TypeDefId
		/// </summary>
		public uint TypeDefId {
			get => typeDefId;
			set => typeDefId = value;
		}
		/// <summary/>
		protected uint typeDefId;

		/// <summary>
		/// From column ExportedType.TypeName
		/// </summary>
		[AllowNull]
		public UTF8String TypeName {
			get => typeName;
			set => SetName(ref typeName, value);
		}
		/// <summary>Type name. Never <c>null</c>: a subclass that writes it must use <see cref="UTF8String.Empty"/> instead of <c>null</c></summary>
		protected UTF8String typeName = UTF8String.Empty;

		/// <summary>
		/// From column ExportedType.TypeNamespace
		/// </summary>
		[AllowNull]
		public UTF8String TypeNamespace {
			get => typeNamespace;
			set => SetName(ref typeNamespace, value);
		}
		/// <summary>Type namespace. Never <c>null</c>: a subclass that writes it must use <see cref="UTF8String.Empty"/> instead of <c>null</c></summary>
		protected UTF8String typeNamespace = UTF8String.Empty;

		static void SetName(ref UTF8String name, UTF8String? value) {
			var oldName = name;
			name = UTF8String.EmptyIfNull(value);
			if (!UTF8String.Equals(oldName, name))
				ExportedTypeIndex.OnNameChanged();
		}

		/// <summary>
		/// From column ExportedType.Implementation. It's never <c>null</c>, it's the invalid implementation
		/// (see <see cref="Extensions.IsInvalid(ICodedToken?)"/>) if it couldn't be read or if it was set to
		/// <c>null</c>.
		/// </summary>
		[AllowNull]
		public IImplementation Implementation {
			get {
				if (!implementation_isInitialized)
					InitializeImplementation();
				return implementation ?? InvalidImplementation.Instance;
			}
			set {
				theLock.Enter();
				try {
					implementation = value;
					implementation_isInitialized = true;
				}
				finally {
					theLock.Exit();
				}
			}
		}
		/// <summary>The implementation or <c>null</c> if there's none: the property then returns the invalid implementation. A subclass can write <c>null</c>.</summary>
		protected IImplementation? implementation;
		/// <summary/>
		protected volatile bool implementation_isInitialized;

		void InitializeImplementation() {
			theLock.Enter();
			try {
				if (implementation_isInitialized)
					return;
				implementation = GetImplementation_NoLock();
				implementation_isInitialized = true;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>Called to initialize <see cref="implementation"/></summary>
		protected virtual IImplementation? GetImplementation_NoLock() => null;

		/// <summary>
		/// <c>true</c> if it's nested within another <see cref="ExportedType"/>
		/// </summary>
		[MemberNotNullWhen(true, nameof(DeclaringType))]
		public bool IsNested => DeclaringType is not null;

		/// <summary>
		/// Gets the declaring type, if any
		/// </summary>
		public ExportedType? DeclaringType {
			get {
				if (!implementation_isInitialized)
					InitializeImplementation();
				return implementation as ExportedType;
			}
		}

		/// <summary>
		/// Same as <see cref="DeclaringType"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public ExportedType DeclaringTypeOrThrow => OrThrowHelper.NotNullOptional(DeclaringType, nameof(DeclaringType));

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
		/// Gets/sets the <see cref="TypeAttributes.Forwarder"/> bit. See also <see cref="MovedToAnotherAssembly"/>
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
		/// <c>true</c> if this type has been moved to another assembly: its <see cref="Implementation"/> (or the one of its
		/// outermost enclosing exported type) is an <see cref="AssemblyRef"/>. Like the CLR, the
		/// <see cref="TypeAttributes.Forwarder"/> bit isn't checked.
		/// </summary>
		public bool MovedToAnotherAssembly {
			get {
				// Any number of enclosing types, but a corrupt file can have exported types that form a cycle
				var et = this;
				var cycle = new CycleDetector<ExportedType>(et);
				while (true) {
					var impl = et.Implementation;
					// The CLR forwards a type whose Implementation is an AssemblyRef whatever its flags are
					// (AssemblyNative_GetForwardedType(), the class loader)
					if (impl is AssemblyRef)
						return true;
					if (impl is not ExportedType next || cycle.IsCycle(next))
						return false;
					et = next;
				}
			}
		}

		/// <summary>
		/// Resolves the type. A module's global type (<c>&lt;Module&gt;</c>) or a type nested in it is returned only if
		/// <see cref="IResolver.TypeRefCanReferenceGlobalType"/> of this module's resolver (<see cref="ModuleContext.Resolver"/>)
		/// is <c>true</c>.
		/// </summary>
		/// <returns>A <see cref="TypeDef"/> instance or <c>null</c> if it couldn't be resolved</returns>
		public TypeDef? Resolve() => Resolve(null);

		/// <summary>
		/// Resolves the type. A module's global type (<c>&lt;Module&gt;</c>) or a type nested in it is returned only if
		/// <see cref="IResolver.TypeRefCanReferenceGlobalType"/> of this module's resolver (<see cref="ModuleContext.Resolver"/>)
		/// is <c>true</c>.
		/// </summary>
		/// <param name="sourceModule">Source module or <c>null</c></param>
		/// <returns>A <see cref="TypeDef"/> instance or <c>null</c> if it couldn't be resolved</returns>
		public TypeDef? Resolve(ModuleDef? sourceModule) {
			if (module is null)
				return null;

			// Like TypeRef.Resolve(), the names are compared and not the full name strings: the type B.C in the namespace A
			// and the type C in the namespace A.B have the same full name
			var typeRef = ToTypeRef(updateRowId: false);
			bool canReferenceGlobalType = Resolver.CanReferenceGlobalType(module);
			ExportedType? et = this;
			ModuleDef? etModule = module;
			var cycle = new ForwarderCycleDetector();
			for (int i = 0; i < ForwarderCycleDetector.MaxForwarders; i++) {
				if (et is null || etModule is null)
					break;
				// The type is in another file of the same assembly. The resolver isn't asked for the assembly: it could
				// return another copy of it, or nothing if the assembly has no file or a new name. But if that file isn't
				// loaded (eg. the assembly was loaded from memory), only another copy can have the type.
				if (AssemblyDef.GetImplementation(et) is FileDef file && etModule.Assembly is AssemblyDef ownAssembly && ownAssembly.IsModuleOfFileLoaded(file))
					return ownAssembly.FindTypeInFile(et, file, typeRef, canReferenceGlobalType);
				var resolver = etModule.Context.AssemblyResolver;
				var etAsmRef = et.DefinitionAssembly;
				var source = sourceModule ?? etModule;
				if (cycle.IsCycle(etAsmRef, resolver, source))
					break;
				var etAsm = resolver.Resolve(etAsmRef, source);
				if (etAsm is null)
					break;

				var td = etAsm.Find(typeRef, canReferenceGlobalType, out et);
				if (td is not null)
					return module.Context.Resolver is Resolver { ProjectWinMDRefs: true } ? WinMDHelpers.GetImplementationType(td) : td;

				etModule = et?.module;
				if (etModule is null)
					et = Resolver.FindExportedType(etAsm.Modules, typeRef, out etModule);
			}

			return null;
		}

		/// <summary>
		/// Resolves the type
		/// </summary>
		/// <returns>A <see cref="TypeDef"/> instance</returns>
		/// <exception cref="TypeResolveException">If the type couldn't be resolved</exception>
		public TypeDef ResolveOrThrow() {
			var type = Resolve();
			if (type is not null)
				return type;
			throw new TypeResolveException($"Could not resolve type: {this} ({DefinitionAssembly})");
		}

		/// <summary>
		/// Resolves the type
		/// </summary>
		/// <returns>A <see cref="TypeDef"/> instance</returns>
		/// <exception cref="TypeResolveException">If the type couldn't be resolved</exception>
		[Obsolete("Use " + nameof(ResolveOrThrow) + "() instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public TypeDef ResolveThrow() => ResolveOrThrow();

		// Returns the last row of the module before 'index' that could be the type and updates 'index', or returns null. Only the
		// names are compared, the caller must compare the types.
		internal static ExportedType? FindPreviousRow(ModuleDef module, ref int index, UTF8String? name) {
			var rows = module.ExportedTypes;
			if (name is not null && rows is LazyList<ExportedType> list && ExportedTypeIndex.TryFindPreviousRow(ref module.exportedTypeIndex, list, ref index, name, out var row))
				return row;
			return FindPreviousRow(rows, ref index, name);
		}

		static ExportedType? FindPreviousRow(IList<ExportedType> rows, ref int index, UTF8String? name) =>
			// SigComparer compares the CLR name of a WinMD type
			LazyListUtils.FindPrevious(rows, ref index, a => name is null || UTF8String.Equals(a.typeName, name) || WinMDHelpers.IsWinMDName(a.typeNamespace, a.typeName));

		// The name of the type's row, for FindPreviousRow()
		internal static UTF8String GetRowName(TypeRef typeRef) =>
			UTF8String.EmptyIfNull((WinMDHelpers.ToCLR(typeRef.Module, typeRef) ?? typeRef).Name);

		/// <summary>
		/// Converts this instance to a <see cref="TypeRef"/>
		/// </summary>
		/// <returns>A new <see cref="TypeRef"/> instance</returns>
		public TypeRef ToTypeRef() => ToTypeRef(updateRowId: true);

		// updateRowId: false if the TypeRef is only used to search for a type
		TypeRef ToTypeRef(bool updateRowId) {
			TypeRef? result = null, prev = null;
			var mod = module;
			var et = this;
			// Any number of enclosing types, but a corrupt file can have exported types that form a cycle. The outermost
			// TypeRef then has no scope.
			var cycle = new CycleDetector<ExportedType>(et);
			while (true) {
				TypeRef newTr = new TypeRefUser(mod, et.TypeNamespace, et.TypeName);
				if (updateRowId && mod is not null)
					newTr = mod.UpdateRowId(newTr);
				result ??= newTr;
				prev?.ResolutionScope = newTr;
				prev = newTr;

				var impl = et.Implementation;
				if (impl is ExportedType next) {
					if (cycle.IsCycle(next))
						return result;
					et = next;
					continue;
				}
				if (impl is AssemblyRef asmRef)
					newTr.ResolutionScope = asmRef;
				else if (impl is FileDef file)
					newTr.ResolutionScope = FindModule(mod, file);
				return result;
			}
		}

		static ModuleDef? FindModule(ModuleDef? module, FileDef? file) {
			if (module is null || file is null)
				return null;
			// The module is normally the manifest module, which never has a File row
			return module.Assembly?.FindModule(file);
		}

		/// <inheritdoc/>
		public override string ToString() => FullName;
	}

	/// <summary>
	/// An ExportedType row created by the user and not present in the original .NET file
	/// </summary>
	public class ExportedTypeUser : ExportedType {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">Owner module</param>
		public ExportedTypeUser(ModuleDef? module) => this.module = module;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="typeDefId">TypeDef ID</param>
		/// <param name="typeName">Type name</param>
		/// <param name="typeNamespace">Type namespace</param>
		/// <param name="flags">Flags</param>
		/// <param name="implementation">Implementation</param>
		public ExportedTypeUser(ModuleDef? module, uint typeDefId, UTF8String? typeNamespace, UTF8String? typeName, TypeAttributes flags, IImplementation? implementation) {
			this.module = module;
			this.typeDefId = typeDefId;
			this.typeName = UTF8String.EmptyIfNull(typeName);
			this.typeNamespace = UTF8String.EmptyIfNull(typeNamespace);
			attributes = unchecked((int)flags);
			this.implementation = implementation;
			implementation_isInitialized = true;
		}
	}

	/// <summary>
	/// Created from a row in the ExportedType table
	/// </summary>
	sealed class ExportedTypeMD : ExportedType, IMDTokenProviderMD {
		/// <summary>The module where this instance is located</summary>
		readonly ModuleDefMD readerModule;
		readonly uint implementationRid;

		/// <inheritdoc/>
		public uint OrigRid { get; }

		/// <inheritdoc/>
		protected override void InitializeCustomAttributes() {
			var tmp = readerModule.CreateCustomAttributeCollection(Table.ExportedType, OrigRid);
			Interlocked.CompareExchange(ref customAttributes, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeCustomDebugInfos() {
			var list = new List<PdbCustomDebugInfo>();
			readerModule.InitializeCustomDebugInfos(new MDToken(MDToken.Table, OrigRid), new GenericParamContext(), list);
			Interlocked.CompareExchange(ref customDebugInfos, list, null);
		}

		/// <inheritdoc/>
		protected override IImplementation? GetImplementation_NoLock() =>
			readerModule.ResolveImplementation(implementationRid);

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="readerModule">The module which contains this <c>ExportedType</c> row</param>
		/// <param name="rid">Row ID</param>
		public ExportedTypeMD(ModuleDefMD readerModule, uint rid) {
			OrigRid = rid;
			this.rid = rid;
			this.readerModule = readerModule;
			module = readerModule;
			readerModule.TablesStream.TryReadExportedTypeRow(OrigRid, out var row);
			implementationRid = row.Implementation;
			attributes = unchecked((int)row.Flags);
			typeDefId = row.TypeDefId;
			typeName = readerModule.StringsStream.ReadNoNull(row.TypeName);
			typeNamespace = readerModule.StringsStream.ReadNoNull(row.TypeNamespace);
		}
	}
}
