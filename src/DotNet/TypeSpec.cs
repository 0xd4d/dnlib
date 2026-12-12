// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb;
using dnlib.Threading;

namespace dnlib.DotNet {
	/// <summary>
	/// A high-level representation of a row in the TypeSpec table
	/// </summary>
	public abstract class TypeSpec : ITypeDefOrRef, IHasCustomAttribute, IMemberRefParent, IHasCustomDebugInformation {
		/// <summary>
		/// The row id in its table
		/// </summary>
		protected uint rid;

		readonly NonRecursiveLock theLock = NonRecursiveLock.Create();

		/// <inheritdoc/>
		public MDToken MDToken => new(Table.TypeSpec, rid);

		/// <inheritdoc/>
		public uint Rid {
			get => rid;
			set => rid = value;
		}

		/// <inheritdoc/>
		public int TypeDefOrRefTag => 2;

		/// <inheritdoc/>
		public int HasCustomAttributeTag => 13;

		/// <inheritdoc/>
		public int MemberRefParentTag => 4;

		/// <inheritdoc/>
		int IGenericParameterProvider.NumberOfGenericParameters {
			get {
				var ts = TypeSig;
				return ts is null ? 0 : ((IGenericParameterProvider)ts).NumberOfGenericParameters;
			}
		}

		/// <inheritdoc/>
		[AllowNull]
		UTF8String IFullName.Name {
			get {
				var mr = ScopeType;
				return mr is null ? UTF8String.Empty : mr.Name;
			}
			set {
				var mr = ScopeType;
				mr?.Name = value;
			}
		}

		/// <inheritdoc/>
		ITypeDefOrRef? IMemberRef.DeclaringType {
			get {
				var sig = TypeSig.RemovePinnedAndModifiers();

				if (sig is GenericInstSig gis)
					sig = gis.GenericType;

				if (sig is TypeDefOrRefSig tdr) {
					if (tdr.IsTypeDef || tdr.IsTypeRef)
						return tdr.TypeDefOrRef.DeclaringType;
					return null;    // If it's another TypeSpec, just stop. Don't want possible inf recursion.
				}

				return null;
			}
		}

		ITypeDefOrRef IMemberRef.DeclaringTypeOrThrow => OrThrowHelper.NotNullOptional(((IMemberRef)this).DeclaringType, nameof(IMemberRef.DeclaringType));

		bool IIsTypeOrMethod.IsType => true;
		bool IIsTypeOrMethod.IsMethod => false;
		bool IMemberRef.IsField => false;
		bool IMemberRef.IsTypeSpec => true;
		bool IMemberRef.IsTypeRef => false;
		bool IMemberRef.IsTypeDef => false;
		bool IMemberRef.IsMethodSpec => false;
		bool IMemberRef.IsMethodDef => false;
		bool IMemberRef.IsMemberRef => false;
		bool IMemberRef.IsFieldDef => false;
		bool IMemberRef.IsPropertyDef => false;
		bool IMemberRef.IsEventDef => false;
		bool IMemberRef.IsGenericParam => false;

		/// <inheritdoc/>
		public bool IsValueType {
			get {
				var sig = TypeSig;
				return sig is not null && sig.IsValueType;
			}
		}

		/// <inheritdoc/>
		public bool IsPrimitive {
			get {
				var sig = TypeSig;
				return sig is not null && sig.IsPrimitive;
			}
		}

		/// <inheritdoc/>
		public string TypeName => FullNameFactory.Name(this, false, null);

		/// <inheritdoc/>
		public string ReflectionName => FullNameFactory.Name(this, true, null);

		/// <inheritdoc/>
		string IType.Namespace => FullNameFactory.Namespace(this, false, null);

		/// <inheritdoc/>
		public string ReflectionNamespace => FullNameFactory.Namespace(this, true, null);

		/// <inheritdoc/>
		public string FullName => FullNameFactory.FullName(this, false, null, null);

		/// <inheritdoc/>
		public string ReflectionFullName {
			get {
				var sig = TypeSig;
				if (TypeSig.WithGenericTypeDefinition(sig) is TypeSig withDefinition)
					return FullNameFactory.FullName(withDefinition, true, null, null, null, null);
				return TypeSig.IsOrIsMadeOfGenericParameter(sig) ? string.Empty : FullNameFactory.FullName(this, true, null, null);
			}
		}

		/// <inheritdoc/>
		public string AssemblyQualifiedName {
			get {
				var sig = TypeSig;
				if (TypeSig.WithGenericTypeDefinition(sig) is TypeSig withDefinition)
					return FullNameFactory.AssemblyQualifiedName(withDefinition, null, null);
				return TypeSig.IsOrIsMadeOfGenericParameter(sig) ? string.Empty : FullNameFactory.AssemblyQualifiedName(this, null, null);
			}
		}

		/// <inheritdoc/>
		public IAssembly? DefinitionAssembly => FullNameFactory.DefinitionAssembly(this);

		/// <inheritdoc/>
		public IScope? Scope => FullNameFactory.Scope(this);

		/// <inheritdoc/>
		public ITypeDefOrRef? ScopeType => FullNameFactory.ScopeType(this);

		/// <inheritdoc/>
		public bool ContainsGenericParameter => TypeHelper.ContainsGenericParameter(this);

		/// <inheritdoc/>
		public ModuleDef? Module => FullNameFactory.OwnerModule(this);

		/// <summary>
		/// Same as <see cref="Module"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public ModuleDef ModuleOrThrow => OrThrowHelper.NotNullOptional(Module, nameof(Module));

		/// <summary>
		/// From column TypeSpec.Signature. It's never <c>null</c>, it's the invalid type
		/// (see <see cref="dnlib.DotNet.TypeSig.IsInvalid"/>) if it couldn't be read or if it was set to <c>null</c>.
		/// </summary>
		[AllowNull]
		public TypeSig TypeSig {
			get {
				if (!typeSigAndExtraData_isInitialized)
					InitializeTypeSigAndExtraData();
				return typeSig ?? InvalidTypeSig.Instance;
			}
			set {
				theLock.Enter();
				try {
					typeSig = value;
					if (!typeSigAndExtraData_isInitialized)
						GetTypeSigAndExtraData_NoLock(out extraData);
					typeSigAndExtraData_isInitialized = true;
				}
				finally {
					theLock.Exit();
				}
			}
		}

		/// <summary>
		/// Gets/sets the extra data that was found after the signature
		/// </summary>
		public byte[]? ExtraData {
			get {
				if (!typeSigAndExtraData_isInitialized)
					InitializeTypeSigAndExtraData();
				return extraData;
			}
			set {
				if (!typeSigAndExtraData_isInitialized)
					InitializeTypeSigAndExtraData();
				extraData = value;
			}
		}
		/// <summary>The type sig or <c>null</c> if there's none: the property then returns the invalid type. A subclass can write <c>null</c>.</summary>
		protected TypeSig? typeSig;
		/// <summary/>
		protected byte[]? extraData;
		/// <summary/>
		protected volatile bool typeSigAndExtraData_isInitialized;

		void InitializeTypeSigAndExtraData() {
			theLock.Enter();
			try {
				if (typeSigAndExtraData_isInitialized)
					return;
				typeSig = GetTypeSigAndExtraData_NoLock(out extraData);
				typeSigAndExtraData_isInitialized = true;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>Called to initialize <see cref="typeSig"/>. If it returns <c>null</c>, the invalid type is used.</summary>
		protected virtual TypeSig? GetTypeSigAndExtraData_NoLock(out byte[]? extraData) {
			extraData = null;
			return null;
		}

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
		public int HasCustomDebugInformationTag => 13;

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
		public override string ToString() => FullName;
	}

	/// <summary>
	/// A TypeSpec row created by the user and not present in the original .NET file
	/// </summary>
	public class TypeSpecUser : TypeSpec {
		/// <summary>
		/// Default constructor
		/// </summary>
		public TypeSpecUser() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="typeSig">A type sig</param>
		public TypeSpecUser(TypeSig? typeSig) {
			this.typeSig = typeSig;
			extraData = null;
			typeSigAndExtraData_isInitialized = true;
		}
	}

	/// <summary>
	/// Created from a row in the TypeSpec table
	/// </summary>
	sealed class TypeSpecMD : TypeSpec, IMDTokenProviderMD, IContainsGenericParameter2 {
		readonly GenericParamContext gpContext;
		readonly uint signatureOffset;
		readonly int signatureRecursionDepth;

		/// <inheritdoc/>
		public uint OrigRid { get; }

		/// <summary>
		/// Gets the module where this instance is located
		/// </summary>
		internal ModuleDefMD ReaderModule { get; }

		/// <summary>
		/// State of the TypeSpec signatures that are currently being read by a thread
		/// </summary>
		sealed class SignatureReadState {
			/// <summary>
			/// The TypeSpecs whose signatures are currently being read. A signature that references a
			/// TypeSpec that is still being read is part of a cycle.
			/// </summary>
			public readonly List<TypeSpecMD> BeingRead = [];

			/// <summary>
			/// Recursion depth of the signature reader that is resolving a TypeSpec token, see
			/// <see cref="SetOuterSignatureDepth(int)"/>
			/// </summary>
			public int OuterSignatureDepth;

			/// <summary>
			/// The TypeSpecs with generic parameters that were created while the signature of the first
			/// TypeSpec in <see cref="BeingRead"/> is being read. They aren't cached by the module, so
			/// without it, a TypeSpec would be created and its signature read again every time it's
			/// referenced: exponential time and memory if every TypeSpec in a chain references the next
			/// one twice. It's <c>null</c> if it's empty.
			/// </summary>
			public Dictionary<NestedKey, TypeSpecMD>? Nested;
		}

		readonly struct NestedKey : IEquatable<NestedKey> {
			readonly ModuleDefMD module;
			readonly uint rid;
			readonly GenericParamContext gpContext;

			public NestedKey(ModuleDefMD module, uint rid, GenericParamContext gpContext) {
				this.module = module;
				this.rid = rid;
				this.gpContext = gpContext;
			}

			public bool Equals(NestedKey other) =>
				rid == other.rid && module == other.module &&
				gpContext.Type == other.gpContext.Type && gpContext.Method == other.gpContext.Method;

			public override bool Equals(object? obj) => obj is NestedKey other && Equals(other);
			public override int GetHashCode() => (int)rid;
		}

		/// <summary>
		/// <c>true</c> if the signature contained a <see cref="GenericVar"/> or a <see cref="GenericMVar"/>
		/// when it was read
		/// </summary>
		internal bool ContainsGenericParameterWhenRead { get; private set; }

		[ThreadStatic]
		static SignatureReadState? signatureReadState;

		/// <summary>
		/// Max number of nested TypeSpec signatures that are read at the same time, ie. the max length of
		/// a chain of TypeSpecs whose signatures reference the next TypeSpec (eg. via a modopt). Real files
		/// don't nest them at all but the runtime never resolves an unused modifier so any chain is valid.
		/// All nested signatures share one recursion counter (<see cref="RecursionCounter.MAX_RECURSION_COUNT"/>)
		/// so the stack usage of a chain is bounded by this limit plus one deeply nested signature
		/// (measured on x64: about 2.5KB per nested TypeSpec + 80KB for 100 nested types).
		/// If a limit is hit, the TypeSpec (or type) that is too deep is read as <c>null</c>, so with such a
		/// (crafted) chain, a TypeSpec's signature depends on which TypeSpec was resolved first.
		/// </summary>
		const int MAX_NESTED_SIGNATURES = 32;

		/// <summary>
		/// Called by a signature reader before it resolves a TypeSpec token. If that TypeSpec hasn't been
		/// read yet, <see cref="Create(ModuleDefMD, uint, GenericParamContext)"/> reads its signature.
		/// </summary>
		/// <param name="depth">Recursion depth of the signature reader</param>
		internal static void SetOuterSignatureDepth(int depth) =>
			(signatureReadState ??= new SignatureReadState()).OuterSignatureDepth = depth;

		/// <summary>
		/// Creates a TypeSpec and reads its signature. Returns <c>null</c> if it can't be created
		/// because it would create a cycle (its signature, eg. via a modopt, references itself) or
		/// because too many TypeSpec signatures are already being read by this thread.
		/// </summary>
		/// <param name="readerModule">Module</param>
		/// <param name="rid">TypeSpec rid</param>
		/// <param name="gpContext">Generic parameter context</param>
		internal static TypeSpecMD? Create(ModuleDefMD readerModule, uint rid, GenericParamContext gpContext) {
			// Only one thread static access since it's slower than a normal static field access
			var state = signatureReadState ??= new SignatureReadState();
			var list = state.BeingRead;
			int count = list.Count;
			if (state.Nested is not null && state.Nested.TryGetValue(new NestedKey(readerModule, rid, gpContext), out var nested))
				return nested;
			if (count >= MAX_NESTED_SIGNATURES)
				return null;
			for (int i = 0; i < count; i++) {
				var ts = list[i];
				if (ts.OrigRid == rid && ts.ReaderModule == readerModule)
					return null;
			}

			// If another TypeSpec's signature is being read, we were called by its signature reader (it
			// has just set OuterSignatureDepth). Continue at its recursion depth so the total depth of all
			// nested signatures is limited, not just the depth of each signature: a chain of TypeSpecs
			// can't overflow the stack.
			int recursionDepth = count == 0 ? 0 : state.OuterSignatureDepth;
			var typeSpec = new TypeSpecMD(readerModule, rid, gpContext, recursionDepth);
			// Read the signature now while this TypeSpec is in the list so any reference to it from its
			// own signature is detected. All TypeSpecMDs are created by this method, so the signature
			// of every TypeSpecMD is read here.
			list.Add(typeSpec);
			try {
				// Its TypeSpecs have already been read so only this signature must be checked, not theirs:
				// the caller (the module's TypeSpec list) doesn't check every signature of a chain again.
				typeSpec.ContainsGenericParameterWhenRead = TypeHelper.ContainsGenericParameterWhenRead(typeSpec.TypeSig);
			}
			finally {
				list.RemoveAt(list.Count - 1);
				if (count == 0)
					state.Nested = null;
			}
			if (count != 0 && typeSpec.ContainsGenericParameterWhenRead)
				(state.Nested ??= [])[new NestedKey(readerModule, rid, gpContext)] = typeSpec;
			return typeSpec;
		}

		/// <inheritdoc/>
		protected override TypeSig? GetTypeSigAndExtraData_NoLock(out byte[]? extraData) {
			var sig = SignatureReader.ReadTypeSig(ReaderModule, signatureOffset, gpContext, signatureRecursionDepth, out extraData);
			sig?.Rid = OrigRid;
			return sig;
		}

		/// <inheritdoc/>
		protected override void InitializeCustomAttributes() {
			// Attributes belong to the metadata row, not to its generic parameter context.
			var tmp = ReaderModule.GetSharedCustomAttributes(Table.TypeSpec, OrigRid);
			Interlocked.CompareExchange(ref customAttributes, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeCustomDebugInfos() {
			// Custom debug infos belong to the metadata row, not to its generic parameter context.
			var list = ReaderModule.GetSharedCustomDebugInfos(Table.TypeSpec, OrigRid);
			Interlocked.CompareExchange(ref customDebugInfos, list, null);
		}

		// Used by the module's TypeSpec list right after this instance was created
		bool IContainsGenericParameter2.ContainsGenericParameter => ContainsGenericParameterWhenRead;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="readerModule">The module which contains this <c>TypeSpec</c> row</param>
		/// <param name="rid">Row ID</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <param name="signatureRecursionDepth">Initial recursion depth when reading the signature</param>
		/// <exception cref="ArgumentNullException">If <paramref name="readerModule"/> is <c>null</c></exception>
		/// <exception cref="ArgumentException">If <paramref name="rid"/> is invalid</exception>
		TypeSpecMD(ModuleDefMD readerModule, uint rid, GenericParamContext gpContext, int signatureRecursionDepth) {
#if DEBUG
			if (readerModule is null)
				throw new ArgumentNullException("readerModule");
			if (readerModule.TablesStream.TypeSpecTable.IsInvalidRID(rid))
				throw new BadImageFormatException($"TypeSpec rid {rid} does not exist");
#endif
			OrigRid = rid;
			this.rid = rid;
			ReaderModule = readerModule;
			this.gpContext = gpContext;
			this.signatureRecursionDepth = signatureRecursionDepth;
			bool b = readerModule.TablesStream.TryReadTypeSpecRow(OrigRid, out var row);
			Debug2.Assert(b);
			signatureOffset = row.Signature;
		}
	}
}
