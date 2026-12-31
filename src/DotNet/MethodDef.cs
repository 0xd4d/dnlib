// dnlib: See LICENSE.txt for more info

using System;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using dnlib.Utils;
using dnlib.PE;
using dnlib.DotNet.MD;
using dnlib.DotNet.Emit;
using dnlib.Threading;
using dnlib.DotNet.Pdb;
using System.Collections.Generic;
using System.Diagnostics;

namespace dnlib.DotNet {
	/// <summary>
	/// A high-level representation of a row in the Method table
	/// </summary>
	public abstract class MethodDef : IHasCustomAttribute, IHasDeclSecurity, IMemberRefParent, IMethodDefOrRef, IMemberForwarded, ICustomAttributeType, ITypeOrMethodDef, IManagedEntryPoint, IHasCustomDebugInformation, IListListener<GenericParam>, IListListener<ParamDef>, IMemberDef {
		internal static readonly UTF8String StaticConstructorName = ".cctor";
		internal static readonly UTF8String InstanceConstructorName = ".ctor";

		/// <summary>
		/// The row id in its table
		/// </summary>
		protected uint rid;

		private protected readonly NonRecursiveLock theLock = NonRecursiveLock.Create();

		/// <summary>
		/// All parameters
		/// </summary>
		protected ParameterList parameterList = null!;

		/// <inheritdoc/>
		public MDToken MDToken => new(Table.Method, rid);

		/// <inheritdoc/>
		public uint Rid {
			get => rid;
			set => rid = value;
		}

		/// <inheritdoc/>
		public int HasCustomAttributeTag => 0;

		/// <inheritdoc/>
		public int HasDeclSecurityTag => 1;

		/// <inheritdoc/>
		public int MemberRefParentTag => 3;

		/// <inheritdoc/>
		public int MethodDefOrRefTag => 0;

		/// <inheritdoc/>
		public int MemberForwardedTag => 1;

		/// <inheritdoc/>
		public int CustomAttributeTypeTag => 2;

		/// <inheritdoc/>
		public int TypeOrMethodDefTag => 1;

		/// <summary>
		/// From column Method.RVA
		/// </summary>
		public RVA RVA {
			get => rva;
			set => rva = value;
		}
		/// <summary/>
		protected RVA rva;

		/// <summary>
		/// From column Method.ImplFlags
		/// </summary>
		public MethodImplAttributes ImplAttributes {
			get => (MethodImplAttributes)implAttributes;
			set => implAttributes = (int)value;
		}
		/// <summary>Implementation attributes</summary>
		protected int implAttributes;

		/// <summary>
		/// From column Method.Flags
		/// </summary>
		public MethodAttributes Attributes {
			get => (MethodAttributes)attributes;
			set => attributes = (int)value;
		}
		/// <summary>Attributes</summary>
		protected int attributes;

		/// <summary>
		/// From column Method.Name
		/// </summary>
		[AllowNull]
		public UTF8String Name {
			get => name;
			set => name = UTF8String.EmptyIfNull(value);
		}
		/// <summary>Name. Never <c>null</c>: a subclass that writes it must use <see cref="UTF8String.Empty"/> instead of <c>null</c></summary>
		protected UTF8String name = UTF8String.Empty;

		/// <summary>
		/// From column Method.Signature. Obsolete, use <see cref="MethodSig"/>.
		/// </summary>
		[Obsolete("Use " + nameof(MethodSig) + " instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		[AllowNull]
		public MethodSig Signature {
			get => MethodSig;
			set => MethodSig = value;
		}
		/// <summary>The signature or <c>null</c> if there's no valid signature: the property then creates an invalid signature</summary>
		protected MethodSig? signature;

		/// <summary>
		/// From column Method.ParamList
		/// </summary>
		public IList<ParamDef> ParamDefs {
			get {
				if (paramDefs is null)
					InitializeParamDefs();
				return paramDefs;
			}
		}
		/// <summary/>
		protected LazyList<ParamDef>? paramDefs;
		/// <summary>Initializes <see cref="paramDefs"/></summary>
		[MemberNotNull(nameof(paramDefs))]
		protected virtual void InitializeParamDefs() =>
			Interlocked.CompareExchange(ref paramDefs, new(this), null);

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

		/// <summary>Reset <see cref="ImplMap"/></summary>
		protected void ResetImplMap() => implMap_isInitialized = false;

		/// <summary>
		/// Gets/sets the method body. See also <see cref="Body"/>
		/// </summary>
		public MethodBody? MethodBody {
			get => GetMethodBody();
			set {
				theLock.Enter();
				try {
					methodBody = value;
				}
				finally {
					theLock.Exit();
				}
			}
		}
		// The body, or notLoadedMethodBody if it hasn't been read. One field so it's read once: FreeMethodBody() can free
		// the body at any time, and a second field that says if it's loaded wouldn't be read at the same time.
		volatile MethodBody? methodBody = notLoadedMethodBody;
		static readonly MethodBody notLoadedMethodBody = new NotLoadedMethodBody();
		sealed class NotLoadedMethodBody : MethodBody {
		}

		MethodBody? GetMethodBody() {
			var body = methodBody;
			if (body != notLoadedMethodBody)
				return body;
			return InitializeMethodBody();
		}

		MethodBody? InitializeMethodBody() {
			theLock.Enter();
			try {
				var body = methodBody;
				if (body == notLoadedMethodBody)
					methodBody = body = GetMethodBody_NoLock();
				return body;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>
		/// Same as <see cref="MethodBody"/> but if it hasn't been read yet, the method doesn't keep the body. The next call (or
		/// <see cref="MethodBody"/>) reads it again.
		/// </summary>
		internal MethodBody? GetMethodBodyWithoutKeepingIt() {
			if (methodBody != notLoadedMethodBody || !CanFreeMethodBody)
				return GetMethodBody();
			theLock.Enter();
			try {
				var body = methodBody;
				return body == notLoadedMethodBody ? ReadMethodBody_NoLock() : body;
			}
			finally {
				theLock.Exit();
			}
		}

		// Reads the body for GetMethodBodyWithoutKeepingIt()
		private protected virtual MethodBody? ReadMethodBody_NoLock() => GetMethodBody_NoLock();

		/// <summary>
		/// Frees the method body if it has been loaded. This does nothing if <see cref="CanFreeMethodBody"/>
		/// returns <c>false</c>.
		/// </summary>
		/// <remarks><see cref="CustomDebugInfos"/> is also read again if it has infos with instructions or locals of the freed body
		/// (eg. <see cref="PdbAsyncMethodCustomDebugInfo"/>). Changes to that list are then lost, like the changes to the body.</remarks>
		public void FreeMethodBody() {
			if (!CanFreeMethodBody)
				return;
			if (methodBody == notLoadedMethodBody)
				return;
			theLock.Enter();
			try {
				methodBody = notLoadedMethodBody;
				OnMethodBodyFreed_NoLock();
			}
			finally {
				theLock.Exit();
			}
		}

		private protected virtual void OnMethodBodyFreed_NoLock() { }

		/// <summary>
		/// Called by <see cref="ModuleDef.LoadEverything"/> to read everything that <see cref="CustomDebugInfos"/> needs
		/// </summary>
		internal virtual void LoadCustomDebugInfos() { }

		private protected bool IsMethodBody_NoLock(MethodBody? body) => methodBody == body;

		/// <summary>Called to read the method body when <see cref="MethodBody"/> is used the first time, or after <see cref="FreeMethodBody"/></summary>
		protected virtual MethodBody? GetMethodBody_NoLock() => null;

		/// <summary>
		/// true if <see cref="FreeMethodBody()"/> can free the method body
		/// </summary>
		protected virtual bool CanFreeMethodBody => true;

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
		public int HasCustomDebugInformationTag => 0;

		/// <inheritdoc/>
		public bool HasCustomDebugInfos => CustomDebugInfos.Count > 0;

		/// <summary>
		/// Gets all custom debug infos
		/// </summary>
		public IList<PdbCustomDebugInfo> CustomDebugInfos {
			get {
				// It's read once: FreeMethodBody() can remove the list at any time
				IList<PdbCustomDebugInfo>? infos;
				while ((infos = customDebugInfos) is null)
					InitializeCustomDebugInfos();
				return infos;
			}
		}
		/// <summary/>
		protected IList<PdbCustomDebugInfo>? customDebugInfos;
		/// <summary>Initializes <see cref="customDebugInfos"/></summary>
		[MemberNotNull(nameof(customDebugInfos))]
		protected virtual void InitializeCustomDebugInfos() =>
			Interlocked.CompareExchange(ref customDebugInfos, [], null);

		/// <summary>
		/// Gets the methods this method implements
		/// </summary>
		public IList<MethodOverride> Overrides {
			get {
				if (overrides is null)
					InitializeOverrides();
				return overrides;
			}
		}
		/// <summary/>
		protected IList<MethodOverride>? overrides;
		/// <summary>Initializes <see cref="overrides"/></summary>
		[MemberNotNull(nameof(overrides))]
		protected virtual void InitializeOverrides() =>
			Interlocked.CompareExchange(ref overrides, [], null);

		/// <summary>
		/// Gets/sets the export info or null if the method isn't exported to unmanaged code.
		/// </summary>
		/// <remarks><see cref="Writer.ModuleWriter"/> exports every method that has export info. <see cref="Writer.NativeModuleWriter"/> can only
		/// rename, renumber or remove the exports of the original file, see its remarks.</remarks>
		public MethodExportInfo? ExportInfo {
			get => exportInfo;
			set => exportInfo = value;
		}
		/// <summary/>
		protected MethodExportInfo? exportInfo;

		/// <inheritdoc/>
		public bool HasCustomAttributes => customAttributes is CustomAttributeCollection cas ? cas.Count > 0 : HasCustomAttributes_NoCollection();

		// Called if the collection hasn't been created yet. A class that knows the answer without it
		// doesn't create it: most rows of a file have no custom attributes, and a collection for every
		// one of them that is only asked this question is a lot of memory.
		private protected virtual bool HasCustomAttributes_NoCollection() => CustomAttributes.Count > 0;

		/// <inheritdoc/>
		public bool HasDeclSecurities => declSecurities is IList<DeclSecurity> list ? list.Count > 0 : HasDeclSecurities_NoList();

		// Called if the list hasn't been created yet. A class that knows the answer without it doesn't
		// create it (see HasCustomAttributes_NoCollection()): almost no row has security attributes.
		private protected virtual bool HasDeclSecurities_NoList() => DeclSecurities.Count > 0;

		/// <summary>
		/// <c>true</c> if <see cref="ParamDefs"/> is not empty
		/// </summary>
		public bool HasParamDefs => ParamDefs.Count > 0;

		/// <summary>
		/// Gets/sets the declaring type (owner type)
		/// </summary>
		public TypeDef? DeclaringType {
			get => declaringType2;
			set {
				var currentDeclaringType = DeclaringType2;
				if (currentDeclaringType == value)
					return;
				currentDeclaringType?.Methods.Remove(this);  // Will set DeclaringType2 = null
				value?.Methods.Add(this);    // Will set DeclaringType2 = value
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

		bool IIsTypeOrMethod.IsType => false;
		bool IIsTypeOrMethod.IsMethod => true;
		bool IMemberRef.IsField => false;
		bool IMemberRef.IsTypeSpec => false;
		bool IMemberRef.IsTypeRef => false;
		bool IMemberRef.IsTypeDef => false;
		bool IMemberRef.IsMethodSpec => false;
		bool IMemberRef.IsMethodDef => true;
		bool IMemberRef.IsMemberRef => false;
		bool IMemberRef.IsFieldDef => false;
		bool IMemberRef.IsPropertyDef => false;
		bool IMemberRef.IsEventDef => false;
		bool IMemberRef.IsGenericParam => false;

		/// <summary>
		/// Gets/sets the CIL method body. See also <see cref="FreeMethodBody()"/>
		/// </summary>
		public CilBody? Body {
			get => GetMethodBody() as CilBody;
			set => MethodBody = value;
		}

		/// <summary>
		/// Same as <see cref="Body"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public CilBody BodyOrThrow => OrThrowHelper.NotNullOptional(Body, nameof(Body));

		/// <summary>
		/// Gets/sets the native method body
		/// </summary>
		public NativeMethodBody? NativeBody {
			get => GetMethodBody() as NativeMethodBody;
			set => MethodBody = value;
		}

		/// <summary>
		/// <c>true</c> if there's at least one <see cref="GenericParam"/> in <see cref="GenericParameters"/>
		/// </summary>
		public bool HasGenericParameters => genericParameters is LazyList<GenericParam> list ? list.Count > 0 : HasGenericParameters_NoList();

		// Called if the list hasn't been created yet. A class that knows the answer without it doesn't
		// create it (see HasCustomAttributes_NoCollection()).
		private protected virtual bool HasGenericParameters_NoList() => GenericParameters.Count > 0;

		/// <summary>
		/// <c>true</c> if it has a <see cref="Body"/>
		/// </summary>
		[MemberNotNullWhen(true, nameof(Body))]
		public bool HasBody => Body is not null;

		/// <summary>
		/// <c>true</c> if there's at least one <see cref="MethodOverride"/> in <see cref="Overrides"/>
		/// </summary>
		public bool HasOverrides => Overrides.Count > 0;

		/// <summary>
		/// <c>true</c> if <see cref="ImplMap"/> is not <c>null</c>
		/// </summary>
		[MemberNotNullWhen(true, nameof(ImplMap))]
		public bool HasImplMap => ImplMap is not null;

		/// <summary>
		/// Gets the full name
		/// </summary>
		public string FullName => FullNameFactory.MethodFullName(declaringType2?.FullName, name, MethodSig, null, null, this, null);

		/// <summary>
		/// Gets/sets the <see cref="MethodSig"/> (column Method.Signature). It's never <c>null</c>: it's an invalid signature
		/// (see <see cref="CallingConventionSig.IsInvalid"/>) if it couldn't be read, if it isn't a method signature
		/// or if it was set to <c>null</c>.
		/// </summary>
		[AllowNull]
		public MethodSig MethodSig {
			get => signature ?? InitializeInvalidMethodSig();
			set => signature = value;
		}

		MethodSig InitializeInvalidMethodSig() {
			// Don't read the field again: another thread could've written null to it
			var tmp = MethodSig.CreateInvalid();
			return Interlocked.CompareExchange(ref signature, tmp, null) ?? tmp;
		}

#pragma warning disable RS0030 // Implements the OrThrow interface member
		MethodSig IMethod.MethodSigOrThrow => MethodSig;
#pragma warning restore RS0030

		/// <summary>
		/// Gets the parameters
		/// </summary>
		public ParameterList Parameters => parameterList;

		/// <inheritdoc/>
		int IGenericParameterProvider.NumberOfGenericParameters {
			get {
				var sig = MethodSig;
				return sig is null ? 0 : (int)sig.GenParamCount;
			}
		}

		/// <summary>
		/// <c>true</c> if the method has a hidden 'this' parameter
		/// </summary>
		public bool HasThis {
			get {
				var ms = MethodSig;
				return ms is not null && ms.HasThis;
			}
		}

		/// <summary>
		/// <c>true</c> if the method has an explicit 'this' parameter
		/// </summary>
		public bool ExplicitThis {
			get {
				var ms = MethodSig;
				return ms is not null && ms.ExplicitThis;
			}
		}

		/// <summary>
		/// Gets the calling convention
		/// </summary>
		public CallingConvention CallingConvention {
			get {
				var ms = MethodSig;
				return ms is null ? 0 : ms.CallingConvention & CallingConvention.Mask;
			}
		}

		/// <summary>
		/// Gets/sets the method return type. It's never <c>null</c>, it's the invalid type
		/// (see <see cref="TypeSig.IsInvalid"/>) if it couldn't be read or if it was set to <c>null</c>.
		/// </summary>
		[AllowNull]
		public TypeSig ReturnType {
			get => MethodSig.RetType;
			set => parameterList.ReturnParameter.Type = value;
		}

		/// <summary>
		/// <c>true</c> if the method returns a value (i.e., return type is not <see cref="System.Void"/>)
		/// </summary>
		/// <remarks>
		/// <see cref="MethodImplAttributes.Async"/> methods also do not have matching return type conventions as sync methods.
		/// For sync methods, the stack should contain a value convertible to the stated return type before the <see cref="OpCodes.Ret"/> instruction.
		/// For async methods, the stack should be empty in the case of <c>Task</c> or <c>ValueTask</c>, or the type argument in the case of <c>Task&lt;T&gt;</c> or <c>ValueTask&lt;T&gt;</c>.
		/// <seealso href="https://github.com/dotnet/runtime/blob/main/docs/design/specs/runtime-async.md"/>
		/// </remarks>
		public bool HasReturnType => !ReturnType.IsSystemVoid();

		/// <summary>
		/// Gets/sets the method semantics attributes. If you remove/add a method to a property or
		/// an event, you must manually update this property or eg. <see cref="IsSetter"/> won't
		/// work as expected.
		/// </summary>
		public MethodSemanticsAttributes SemanticsAttributes {
			get {
				if ((semAttrs & SEMATTRS_INITD) == 0)
					InitializeSemanticsAttributes();
				return unchecked((MethodSemanticsAttributes)semAttrs);
			}
			set => semAttrs = (ushort)value | SEMATTRS_INITD;
		}
		/// <summary>Set when <see cref="semAttrs"/> has been initialized</summary>
		protected internal static int SEMATTRS_INITD = unchecked((int)0x80000000);
		/// <summary/>
		protected internal int semAttrs;
		/// <summary>Initializes <see cref="semAttrs"/></summary>
		protected virtual void InitializeSemanticsAttributes() => semAttrs = 0 | SEMATTRS_INITD;

		/// <summary>
		/// Set or clear flags in <see cref="semAttrs"/>
		/// </summary>
		/// <param name="set"><c>true</c> if flags should be set, <c>false</c> if flags should
		/// be cleared</param>
		/// <param name="flags">Flags to set or clear</param>
		void ModifyAttributes(bool set, MethodSemanticsAttributes flags) {
			if ((semAttrs & SEMATTRS_INITD) == 0)
				InitializeSemanticsAttributes();
			if (set)
				semAttrs |= (int)flags;
			else
				semAttrs &= ~(int)flags;
		}

		/// <summary>
		/// Modify <see cref="attributes"/> property: <see cref="attributes"/> =
		/// (<see cref="attributes"/> &amp; <paramref name="andMask"/>) | <paramref name="orMask"/>.
		/// </summary>
		/// <param name="andMask">Value to <c>AND</c></param>
		/// <param name="orMask">Value to OR</param>
		void ModifyAttributes(MethodAttributes andMask, MethodAttributes orMask) =>
			attributes = (attributes & (int)andMask) | (int)orMask;

		/// <summary>
		/// Set or clear flags in <see cref="attributes"/>
		/// </summary>
		/// <param name="set"><c>true</c> if flags should be set, <c>false</c> if flags should
		/// be cleared</param>
		/// <param name="flags">Flags to set or clear</param>
		void ModifyAttributes(bool set, MethodAttributes flags) {
			if (set)
				attributes |= (int)flags;
			else
				attributes &= ~(int)flags;
		}

		/// <summary>
		/// Modify <see cref="implAttributes"/> property: <see cref="implAttributes"/> =
		/// (<see cref="implAttributes"/> &amp; <paramref name="andMask"/>) | <paramref name="orMask"/>.
		/// </summary>
		/// <param name="andMask">Value to <c>AND</c></param>
		/// <param name="orMask">Value to OR</param>
		void ModifyImplAttributes(MethodImplAttributes andMask, MethodImplAttributes orMask) =>
			implAttributes = (implAttributes & (int)andMask) | (int)orMask;

		/// <summary>
		/// Set or clear flags in <see cref="implAttributes"/>
		/// </summary>
		/// <param name="set"><c>true</c> if flags should be set, <c>false</c> if flags should
		/// be cleared</param>
		/// <param name="flags">Flags to set or clear</param>
		void ModifyImplAttributes(bool set, MethodImplAttributes flags) {
			if (set)
				implAttributes |= (int)flags;
			else
				implAttributes &= ~(int)flags;
		}

		/// <summary>
		/// Gets/sets the method access
		/// </summary>
		public MethodAttributes Access {
			get => (MethodAttributes)attributes & MethodAttributes.MemberAccessMask;
			set => ModifyAttributes(~MethodAttributes.MemberAccessMask, value & MethodAttributes.MemberAccessMask);
		}

		/// <summary>
		/// <c>true</c> if <see cref="MethodAttributes.PrivateScope"/> is set
		/// </summary>
		public bool IsCompilerControlled => IsPrivateScope;

		/// <summary>
		/// <c>true</c> if <see cref="MethodAttributes.PrivateScope"/> is set
		/// </summary>
		public bool IsPrivateScope => ((MethodAttributes)attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.PrivateScope;

		/// <summary>
		/// <c>true</c> if <see cref="MethodAttributes.Private"/> is set
		/// </summary>
		public bool IsPrivate => ((MethodAttributes)attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Private;

		/// <summary>
		/// <c>true</c> if <see cref="MethodAttributes.FamANDAssem"/> is set
		/// </summary>
		public bool IsFamilyAndAssembly => ((MethodAttributes)attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.FamANDAssem;

		/// <summary>
		/// <c>true</c> if <see cref="MethodAttributes.Assembly"/> is set
		/// </summary>
		public bool IsAssembly => ((MethodAttributes)attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Assembly;

		/// <summary>
		/// <c>true</c> if <see cref="MethodAttributes.Family"/> is set
		/// </summary>
		public bool IsFamily => ((MethodAttributes)attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Family;

		/// <summary>
		/// <c>true</c> if <see cref="MethodAttributes.FamORAssem"/> is set
		/// </summary>
		public bool IsFamilyOrAssembly => ((MethodAttributes)attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.FamORAssem;

		/// <summary>
		/// <c>true</c> if <see cref="MethodAttributes.Public"/> is set
		/// </summary>
		public bool IsPublic => ((MethodAttributes)attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public;

		/// <summary>
		/// Gets/sets the <see cref="MethodAttributes.Static"/> bit
		/// </summary>
		public bool IsStatic {
			get => ((MethodAttributes)attributes & MethodAttributes.Static) != 0;
			set => ModifyAttributes(value, MethodAttributes.Static);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodAttributes.Final"/> bit
		/// </summary>
		public bool IsFinal {
			get => ((MethodAttributes)attributes & MethodAttributes.Final) != 0;
			set => ModifyAttributes(value, MethodAttributes.Final);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodAttributes.Virtual"/> bit
		/// </summary>
		public bool IsVirtual {
			get => ((MethodAttributes)attributes & MethodAttributes.Virtual) != 0;
			set => ModifyAttributes(value, MethodAttributes.Virtual);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodAttributes.HideBySig"/> bit
		/// </summary>
		public bool IsHideBySig {
			get => ((MethodAttributes)attributes & MethodAttributes.HideBySig) != 0;
			set => ModifyAttributes(value, MethodAttributes.HideBySig);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodAttributes.NewSlot"/> bit
		/// </summary>
		public bool IsNewSlot {
			get => ((MethodAttributes)attributes & MethodAttributes.NewSlot) != 0;
			set => ModifyAttributes(value, MethodAttributes.NewSlot);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodAttributes.ReuseSlot"/> bit
		/// </summary>
		public bool IsReuseSlot {
			get => ((MethodAttributes)attributes & MethodAttributes.NewSlot) == 0;
			set => ModifyAttributes(!value, MethodAttributes.NewSlot);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodAttributes.CheckAccessOnOverride"/> bit
		/// </summary>
		public bool IsCheckAccessOnOverride {
			get => ((MethodAttributes)attributes & MethodAttributes.CheckAccessOnOverride) != 0;
			set => ModifyAttributes(value, MethodAttributes.CheckAccessOnOverride);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodAttributes.Abstract"/> bit
		/// </summary>
		public bool IsAbstract {
			get => ((MethodAttributes)attributes & MethodAttributes.Abstract) != 0;
			set => ModifyAttributes(value, MethodAttributes.Abstract);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodAttributes.SpecialName"/> bit
		/// </summary>
		public bool IsSpecialName {
			get => ((MethodAttributes)attributes & MethodAttributes.SpecialName) != 0;
			set => ModifyAttributes(value, MethodAttributes.SpecialName);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodAttributes.PinvokeImpl"/> bit
		/// </summary>
		public bool IsPinvokeImpl {
			get => ((MethodAttributes)attributes & MethodAttributes.PinvokeImpl) != 0;
			set => ModifyAttributes(value, MethodAttributes.PinvokeImpl);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodAttributes.UnmanagedExport"/> bit
		/// </summary>
		public bool IsUnmanagedExport {
			get => ((MethodAttributes)attributes & MethodAttributes.UnmanagedExport) != 0;
			set => ModifyAttributes(value, MethodAttributes.UnmanagedExport);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodAttributes.RTSpecialName"/> bit
		/// </summary>
		public bool IsRuntimeSpecialName {
			get => ((MethodAttributes)attributes & MethodAttributes.RTSpecialName) != 0;
			set => ModifyAttributes(value, MethodAttributes.RTSpecialName);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodAttributes.HasSecurity"/> bit
		/// </summary>
		public bool HasSecurity {
			get => ((MethodAttributes)attributes & MethodAttributes.HasSecurity) != 0;
			set => ModifyAttributes(value, MethodAttributes.HasSecurity);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodAttributes.RequireSecObject"/> bit
		/// </summary>
		public bool IsRequireSecObject {
			get => ((MethodAttributes)attributes & MethodAttributes.RequireSecObject) != 0;
			set => ModifyAttributes(value, MethodAttributes.RequireSecObject);
		}

		/// <summary>
		/// Gets/sets the code type
		/// </summary>
		public MethodImplAttributes CodeType {
			get => (MethodImplAttributes)implAttributes & MethodImplAttributes.CodeTypeMask;
			set => ModifyImplAttributes(~MethodImplAttributes.CodeTypeMask, value & MethodImplAttributes.CodeTypeMask);
		}

		/// <summary>
		/// <c>true</c> if <see cref="MethodImplAttributes.IL"/> is set
		/// </summary>
		public bool IsIL => ((MethodImplAttributes)implAttributes & MethodImplAttributes.CodeTypeMask) == MethodImplAttributes.IL;

		/// <summary>
		/// <c>true</c> if <see cref="MethodImplAttributes.Native"/> is set
		/// </summary>
		public bool IsNative => ((MethodImplAttributes)implAttributes & MethodImplAttributes.CodeTypeMask) == MethodImplAttributes.Native;

		/// <summary>
		/// <c>true</c> if <see cref="MethodImplAttributes.OPTIL"/> is set
		/// </summary>
		public bool IsOPTIL => ((MethodImplAttributes)implAttributes & MethodImplAttributes.CodeTypeMask) == MethodImplAttributes.OPTIL;

		/// <summary>
		/// <c>true</c> if <see cref="MethodImplAttributes.Runtime"/> is set
		/// </summary>
		public bool IsRuntime => ((MethodImplAttributes)implAttributes & MethodImplAttributes.CodeTypeMask) == MethodImplAttributes.Runtime;

		/// <summary>
		/// Gets/sets the <see cref="MethodImplAttributes.Unmanaged"/> bit
		/// </summary>
		public bool IsUnmanaged {
			get => ((MethodImplAttributes)implAttributes & MethodImplAttributes.Unmanaged) != 0;
			set => ModifyImplAttributes(value, MethodImplAttributes.Unmanaged);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodImplAttributes.Managed"/> bit
		/// </summary>
		public bool IsManaged {
			get => ((MethodImplAttributes)implAttributes & MethodImplAttributes.Unmanaged) == 0;
			set => ModifyImplAttributes(!value, MethodImplAttributes.Unmanaged);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodImplAttributes.ForwardRef"/> bit
		/// </summary>
		public bool IsForwardRef {
			get => ((MethodImplAttributes)implAttributes & MethodImplAttributes.ForwardRef) != 0;
			set => ModifyImplAttributes(value, MethodImplAttributes.ForwardRef);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodImplAttributes.PreserveSig"/> bit
		/// </summary>
		public bool IsPreserveSig {
			get => ((MethodImplAttributes)implAttributes & MethodImplAttributes.PreserveSig) != 0;
			set => ModifyImplAttributes(value, MethodImplAttributes.PreserveSig);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodImplAttributes.InternalCall"/> bit
		/// </summary>
		public bool IsInternalCall {
			get => ((MethodImplAttributes)implAttributes & MethodImplAttributes.InternalCall) != 0;
			set => ModifyImplAttributes(value, MethodImplAttributes.InternalCall);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodImplAttributes.Synchronized"/> bit
		/// </summary>
		public bool IsSynchronized {
			get => ((MethodImplAttributes)implAttributes & MethodImplAttributes.Synchronized) != 0;
			set => ModifyImplAttributes(value, MethodImplAttributes.Synchronized);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodImplAttributes.NoInlining"/> bit
		/// </summary>
		public bool IsNoInlining {
			get => ((MethodImplAttributes)implAttributes & MethodImplAttributes.NoInlining) != 0;
			set => ModifyImplAttributes(value, MethodImplAttributes.NoInlining);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodImplAttributes.AggressiveInlining"/> bit
		/// </summary>
		public bool IsAggressiveInlining {
			get => ((MethodImplAttributes)implAttributes & MethodImplAttributes.AggressiveInlining) != 0;
			set => ModifyImplAttributes(value, MethodImplAttributes.AggressiveInlining);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodImplAttributes.NoOptimization"/> bit
		/// </summary>
		public bool IsNoOptimization {
			get => ((MethodImplAttributes)implAttributes & MethodImplAttributes.NoOptimization) != 0;
			set => ModifyImplAttributes(value, MethodImplAttributes.NoOptimization);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodImplAttributes.AggressiveOptimization"/> bit
		/// </summary>
		public bool IsAggressiveOptimization {
			get => ((MethodImplAttributes)implAttributes & MethodImplAttributes.AggressiveOptimization) != 0;
			set => ModifyImplAttributes(value, MethodImplAttributes.AggressiveOptimization);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodImplAttributes.SecurityMitigations"/> bit
		/// </summary>
		public bool HasSecurityMitigations {
			get => ((MethodImplAttributes)implAttributes & MethodImplAttributes.SecurityMitigations) != 0;
			set => ModifyImplAttributes(value, MethodImplAttributes.SecurityMitigations);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodImplAttributes.Async"/> bit
		/// </summary>
		public bool IsAsync {
			get => ((MethodImplAttributes)implAttributes & MethodImplAttributes.Async) != 0;
			set => ModifyImplAttributes(value, MethodImplAttributes.Async);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodSemanticsAttributes.Setter"/> bit
		/// </summary>
		public bool IsSetter {
			get => (SemanticsAttributes & MethodSemanticsAttributes.Setter) != 0;
			set => ModifyAttributes(value, MethodSemanticsAttributes.Setter);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodSemanticsAttributes.Getter"/> bit
		/// </summary>
		public bool IsGetter {
			get => (SemanticsAttributes & MethodSemanticsAttributes.Getter) != 0;
			set => ModifyAttributes(value, MethodSemanticsAttributes.Getter);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodSemanticsAttributes.Other"/> bit
		/// </summary>
		public bool IsOther {
			get => (SemanticsAttributes & MethodSemanticsAttributes.Other) != 0;
			set => ModifyAttributes(value, MethodSemanticsAttributes.Other);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodSemanticsAttributes.AddOn"/> bit
		/// </summary>
		public bool IsAddOn {
			get => (SemanticsAttributes & MethodSemanticsAttributes.AddOn) != 0;
			set => ModifyAttributes(value, MethodSemanticsAttributes.AddOn);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodSemanticsAttributes.RemoveOn"/> bit
		/// </summary>
		public bool IsRemoveOn {
			get => (SemanticsAttributes & MethodSemanticsAttributes.RemoveOn) != 0;
			set => ModifyAttributes(value, MethodSemanticsAttributes.RemoveOn);
		}

		/// <summary>
		/// Gets/sets the <see cref="MethodSemanticsAttributes.Fire"/> bit
		/// </summary>
		public bool IsFire {
			get => (SemanticsAttributes & MethodSemanticsAttributes.Fire) != 0;
			set => ModifyAttributes(value, MethodSemanticsAttributes.Fire);
		}

		/// <summary>
		/// <c>true</c> if this is the static type constructor
		/// </summary>
		public bool IsStaticConstructor => IsRuntimeSpecialName && UTF8String.Equals(name, StaticConstructorName);

		/// <summary>
		/// <c>true</c> if this is an instance constructor
		/// </summary>
		public bool IsInstanceConstructor => IsRuntimeSpecialName && UTF8String.Equals(name, InstanceConstructorName);

		/// <summary>
		/// <c>true</c> if this is a static or an instance constructor
		/// </summary>
		public bool IsConstructor => IsStaticConstructor || IsInstanceConstructor;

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

		/// <inheritdoc/>
		void IListListener<ParamDef>.OnLazyAdd(int index, ref ParamDef value) => OnLazyAdd2(index, ref value);

		internal virtual void OnLazyAdd2(int index, ref ParamDef value) {
#if DEBUG
			if (value.DeclaringMethod != this)
				throw new InvalidOperationException("Added param's DeclaringMethod != this");
#endif
		}

		/// <inheritdoc/>
		void IListListener<ParamDef>.OnAdd(int index, ParamDef value) {
			if (value.DeclaringMethod is not null)
				throw new InvalidOperationException("Param is already owned by another method. Set DeclaringMethod to null first.");
			value.DeclaringMethod = this;
		}

		/// <inheritdoc/>
		void IListListener<ParamDef>.OnRemove(int index, ParamDef value) => value.DeclaringMethod = null;

		/// <inheritdoc/>
		void IListListener<ParamDef>.OnResize(int index) {
		}

		/// <inheritdoc/>
		void IListListener<ParamDef>.OnClear() {
			foreach (var pd in paramDefs!.GetEnumerable_NoLock())
				pd.DeclaringMethod = null;
		}

		/// <inheritdoc/>
		public override string ToString() => FullName;
	}

	/// <summary>
	/// A Method row created by the user and not present in the original .NET file
	/// </summary>
	public class MethodDefUser : MethodDef {
		/// <summary>
		/// Default constructor
		/// </summary>
		public MethodDefUser() {
			paramDefs = new(this);
			genericParameters = new(this);
			parameterList = new(this, null);
			semAttrs = 0 | SEMATTRS_INITD;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Method name</param>
		public MethodDefUser(UTF8String? name)
			: this(name, null, 0, 0) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Method name</param>
		/// <param name="methodSig">Method sig</param>
		public MethodDefUser(UTF8String? name, MethodSig? methodSig)
			: this(name, methodSig, 0, 0) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Method name</param>
		/// <param name="methodSig">Method sig</param>
		/// <param name="flags">Flags</param>
		public MethodDefUser(UTF8String? name, MethodSig? methodSig, MethodAttributes flags)
			: this(name, methodSig, 0, flags) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Method name</param>
		/// <param name="methodSig">Method sig</param>
		/// <param name="implFlags">Impl flags</param>
		public MethodDefUser(UTF8String? name, MethodSig? methodSig, MethodImplAttributes implFlags)
			: this(name, methodSig, implFlags, 0) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Method name</param>
		/// <param name="methodSig">Method sig</param>
		/// <param name="implFlags">Impl flags</param>
		/// <param name="flags">Flags</param>
		public MethodDefUser(UTF8String? name, MethodSig? methodSig, MethodImplAttributes implFlags, MethodAttributes flags) {
			this.name = UTF8String.EmptyIfNull(name);
			signature = methodSig;
			paramDefs = new(this);
			genericParameters = new(this);
			implAttributes = (int)implFlags;
			attributes = (int)flags;
			parameterList = new(this, null);
			semAttrs = 0 | SEMATTRS_INITD;
		}

		/// <summary>
		/// <c>false</c>: the body of a created method can't be read again, so it's never freed
		/// </summary>
		protected override bool CanFreeMethodBody => false;
	}

	/// <summary>
	/// Created from a row in the Method table
	/// </summary>
	sealed class MethodDefMD : MethodDef, IMDTokenProviderMD {
		// Bits that are set when a list or collection was looked for and the file has no rows for it:
		// the Has*_No*() methods are called again and again as long as nobody needs the (empty) list
		// itself, and they'd search the table every time. A lost update (two threads, two bits) only
		// means one more search.
		const byte NoGenericParamRows = 1, NoDeclSecurityRows = 2, NoCustomAttributeRows = 4;
		byte knownEmpty;

		internal ModuleDefMD ReaderModule { get; }

		readonly RVA origRva;
		readonly MethodImplAttributes origImplAttributes;
		readonly TypeDef? origDeclaringType;

		/// <inheritdoc/>
		public uint OrigRid { get; }

		/// <inheritdoc/>
		protected override void InitializeParamDefs() {
			var list = ReaderModule.Metadata.GetParamRidList(OrigRid);
			var tmp = ReaderModule.CreateParamList(list, this);
			Interlocked.CompareExchange(ref paramDefs, tmp, null);
		}

		private protected override bool HasGenericParameters_NoList() {
			if ((knownEmpty & NoGenericParamRows) != 0)
				return false;
			// The list is created if it won't be empty: the rows are only searched for once
			var list = ReaderModule.Metadata.GetGenericParamRidList(Table.Method, OrigRid);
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
			var list = ReaderModule.Metadata.GetDeclSecurityRidList(Table.Method, OrigRid);
			if (list.Count == 0) {
				knownEmpty |= NoDeclSecurityRows;
				return false;
			}
			var tmp = ReaderModule.CreateDeclSecurityList(list, null);
			return (Interlocked.CompareExchange(ref declSecurities, tmp, null) ?? tmp).Count > 0;
		}

		/// <inheritdoc/>
		protected override void InitializeGenericParameters() {
			var list = ReaderModule.Metadata.GetGenericParamRidList(Table.Method, OrigRid);
			var tmp = ReaderModule.CreateGenericParamList(list, this);
			Interlocked.CompareExchange(ref genericParameters, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeDeclSecurities() {
			var list = ReaderModule.Metadata.GetDeclSecurityRidList(Table.Method, OrigRid);
			var tmp = ReaderModule.CreateDeclSecurityList(list, null);
			Interlocked.CompareExchange(ref declSecurities, tmp, null);
		}

		/// <inheritdoc/>
		protected override ImplMap? GetImplMap_NoLock() => ReaderModule.ResolveImplMap(ReaderModule.Metadata.GetImplMapRid(Table.Method, OrigRid));

		/// <inheritdoc/>
		protected override MethodBody? GetMethodBody_NoLock() =>
			ReaderModule.ReadMethodBody(this, origRva, origImplAttributes, new GenericParamContext(GetOriginalDeclaringType(), this), customDebugInfos is null, out bodyCustomDebugInfos);

		private protected override MethodBody? ReadMethodBody_NoLock() =>
			ReaderModule.ReadMethodBody(this, origRva, origImplAttributes, new GenericParamContext(GetOriginalDeclaringType(), this), false, out _);

		// true if customDebugInfos was created from infos that have instructions or locals of the body, also if they were left out
		bool infosDependOnBody;

		// The custom debug infos that were read together with the body, until customDebugInfos is initialized. The PDB has
		// the offsets of instructions and the indexes of locals: they can only be looked up before the user changes the body.
		// null if they weren't read. Only used if theLock is held.
		IList<PdbCustomDebugInfo>? bodyCustomDebugInfos;

		internal override void LoadCustomDebugInfos() {
			_ = MethodBody;
			theLock.Enter();
			try {
				// Don't initialize customDebugInfos if they were read together with the body: if the user changes the body later,
				// what uses removed instructions must still be left out
				if (bodyCustomDebugInfos is not null)
					return;
			}
			finally {
				theLock.Exit();
			}
			_ = CustomDebugInfos;
		}

		private protected override void OnMethodBodyFreed_NoLock() {
			bodyCustomDebugInfos = null;
			if (customDebugInfos is not null && (infosDependOnBody || MethodCustomDebugInfos.DependOnBody(customDebugInfos)))
				customDebugInfos = null;
			infosDependOnBody = false;
		}

		private protected override bool HasCustomAttributes_NoCollection() {
			if ((knownEmpty & NoCustomAttributeRows) != 0)
				return false;
			// The collection is created if it won't be empty: the rows are only searched for once
			var tmp = ReaderModule.TryCreateCustomAttributeCollection(Table.Method, OrigRid);
			if (tmp is null) {
				knownEmpty |= NoCustomAttributeRows;
				return false;
			}
			return (Interlocked.CompareExchange(ref customAttributes, tmp, null) ?? tmp).Count > 0;
		}

		/// <inheritdoc/>
		protected override void InitializeCustomAttributes() {
			var tmp = ReaderModule.CreateCustomAttributeCollection(Table.Method, OrigRid);
			Interlocked.CompareExchange(ref customAttributes, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeCustomDebugInfos() {
			// FreeMethodBody() can set it to null again at any time, CustomDebugInfos then calls this method again
#pragma warning disable CS8774 // Member must have a non-null value when exiting
			while (true) {
				// This also reads the infos if the body hasn't been read yet
				var body = MethodBody;
				if (TrySetCustomDebugInfos(body, null))
					return;

				// They weren't read together with the body (there was no PDB, there's no CIL body, or the body of another method is
				// needed: that one can't be read if theLock is held), or the user replaced the body with another one. The offsets
				// and indexes in the PDB are looked up in the current body.
				var list = new List<PdbCustomDebugInfo>();
				ReaderModule.InitializeCustomDebugInfos(this, body as CilBody, list);
				if (TrySetCustomDebugInfos(body, list))
					return;
			}
#pragma warning restore CS8774
		}

		// Returns false if there's no list, if the user replaced the body, or if another thread has freed or replaced it
		bool TrySetCustomDebugInfos(MethodBody? body, List<PdbCustomDebugInfo>? list) {
			theLock.Enter();
			try {
				if (customDebugInfos is not null)
					return true;
				if (!IsMethodBody_NoLock(body))
					return false;
				var infos = bodyCustomDebugInfos as MethodCustomDebugInfos;
				if (list is not null)
					infos?.FixEndsOfScopes(list);
				else if (bodyCustomDebugInfos is not null)
					list = infos is null ? [] : infos.GetInfosOfBody(body as CilBody);
				if (list is null)
					return false;
				infosDependOnBody = bodyCustomDebugInfos is not null && MethodCustomDebugInfos.DependOnBody(bodyCustomDebugInfos);
				bodyCustomDebugInfos = null;
				// The list must be complete before other threads can see it
				Interlocked.Exchange(ref customDebugInfos, list);
				return true;
			}
			finally {
				theLock.Exit();
			}
		}

		// The method could've been moved to another type or removed since the module was loaded. If the method has more
		// than one owner (invalid metadata), each owner but one has its own copy, which isn't the method of the rid.
		TypeDef? GetOriginalDeclaringType() =>
			ReaderModule.ResolveMethod(OrigRid) == this ? origDeclaringType : declaringType2;

		/// <summary>
		/// <c>true</c> if the method was moved to another type (or removed) before its overrides were read. They can mention
		/// a method that was removed too, and code that doesn't use them doesn't know that they exist.
		/// </summary>
		internal bool WasMovedBeforeRead { get; private set; }

		/// <inheritdoc/>
		protected override void InitializeOverrides() {
			var origDeclaringType = GetOriginalDeclaringType();
			var tmp = origDeclaringType is not TypeDefMD dt ? [] : dt.GetMethodOverrides(this, new GenericParamContext(origDeclaringType, this));
			if (origDeclaringType != declaringType2)
				WasMovedBeforeRead = true;
			Interlocked.CompareExchange(ref overrides, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeSemanticsAttributes() {
			if (GetOriginalDeclaringType() is TypeDefMD dt)
				dt.InitializeMethodSemanticsAttributes();
			// Only if it's still not initialized: another thread could've written the attributes
			Interlocked.CompareExchange(ref semAttrs, SEMATTRS_INITD, 0);
		}

		/// <summary>
		/// Gets the number of parameters (with the hidden 'this' parameter) that the method has in the file. It's not
		/// <see cref="MethodDef.Parameters"/>' count if the user changed the signature.
		/// </summary>
		/// <returns>The number of parameters or <c>null</c> if the signature is invalid</returns>
		internal int? GetOriginalParameterCount() {
			if (!ReaderModule.TablesStream.TryReadMethodRow(OrigRid, out var row))
				return null;
			// Only read the types if the signature was probably changed
			if (signature is MethodSig { IsInvalid: false, ParamsAfterSentinel: null } sig && ReaderModule.BlobStream.TryCreateReader(row.Signature, out var reader) && reader.Length != 0) {
				var callingConvention = (CallingConvention)reader.ReadByte();
				if ((callingConvention & (CallingConvention.HasThis | CallingConvention.ExplicitThis)) == (sig.CallingConvention & (CallingConvention.HasThis | CallingConvention.ExplicitThis)) &&
					((callingConvention & CallingConvention.Generic) == 0 || reader.TryReadCompressedUInt32(out _)) &&
					reader.TryReadCompressedUInt32(out uint count) && count == (uint)sig.Params.Count)
					return GetParameterCount(sig);
			}
			return SignatureReader.ReadMethodDefSig(ReaderModule, row.Signature, new GenericParamContext(declaringType2, this)) is MethodSig { IsInvalid: false } origSig ?
				GetParameterCount(origSig) : null;
		}

		static int GetParameterCount(MethodSig sig) => (sig.ImplicitThis ? 1 : 0) + sig.Params.Count + (sig.ParamsAfterSentinel?.Count ?? 0);

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="readerModule">The module which contains this <c>Method</c> row</param>
		/// <param name="rid">Row ID</param>
		public MethodDefMD(ModuleDefMD readerModule, uint rid) {
			OrigRid = rid;
			this.rid = rid;
			ReaderModule = readerModule;
			bool b = readerModule.TablesStream.TryReadMethodRow(OrigRid, out var row);
			Debug2.Assert(b);
			rva = (RVA)row.RVA;
			implAttributes = row.ImplFlags;
			attributes = row.Flags;
			name = readerModule.StringsStream.ReadNoNull(row.Name);
			origRva = rva;
			origImplAttributes = (MethodImplAttributes)implAttributes;
			declaringType2 = origDeclaringType = readerModule.GetOwnerType(this);
			// null if it can't be read or if it's not a method signature: it's then an invalid signature
			signature = SignatureReader.ReadMethodDefSig(readerModule, row.Signature, new GenericParamContext(declaringType2, this)) as MethodSig;
			// A sentinel has no meaning in the signature of a method definition: the CLR ignores one sentinel before
			// any type (SigParser::SkipAnyVASentinel()), so the method has all the params. Only a reference
			// (a MemberRef or a call site) has params after a sentinel.
			if (signature is { ParamsAfterSentinel: { } paramsAfterSentinel } methodSig) {
				foreach (var param in paramsAfterSentinel)
					methodSig.Params.Add(param);
				methodSig.ParamsAfterSentinel = null;
			}
			parameterList = new ParameterList(this, declaringType2);
			exportInfo = readerModule.GetExportInfo(rid);
		}

		internal MethodDefMD InitializeAll() {
			MemberMDInitializer.Initialize(RVA);
			MemberMDInitializer.Initialize(Attributes);
			MemberMDInitializer.Initialize(ImplAttributes);
			MemberMDInitializer.Initialize(Name);
			MemberMDInitializer.Initialize(MethodSig);
			MemberMDInitializer.Initialize(ImplMap);
			MemberMDInitializer.Initialize(MethodBody);
			MemberMDInitializer.Initialize(DeclaringType);
			// CustomAttributes isn't initialized: this is called by the owner's list (holding its lock) when there's more
			// than one owner, and reading a CA can read other lists, eg. an enum's fields (recursive lock).
			// Overrides isn't initialized: this is called by a type's Methods list (holding its lock) when
			// the method has more than one owner, and initializing it calls TypeDef.FindMethod(), which
			// could read the same list again (recursive lock).
			// It's initialized when it's first used, after the declaring type has been updated.
			MemberMDInitializer.Initialize(ParamDefs);
			MemberMDInitializer.Initialize(GenericParameters);
			MemberMDInitializer.Initialize(DeclSecurities);
			return this;
		}

		/// <inheritdoc/>
		internal override void OnLazyAdd2(int index, ref GenericParam value) {
			if (value.Owner != this) {
				// More than one owner... This module has invalid metadata.
				value = ReaderModule.ForceUpdateRowId(ReaderModule.ReadGenericParam(value.Rid).InitializeAll());
				value.Owner = this;
			}
		}

		/// <inheritdoc/>
		internal override void OnLazyAdd2(int index, ref ParamDef value) {
			if (value.DeclaringMethod != this) {
				// More than one owner... This module has invalid metadata.
				value = ReaderModule.ForceUpdateRowId(ReaderModule.ReadParam(value.Rid).InitializeAll());
				value.DeclaringMethod = this;
			}
		}
	}
}
