// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reflection;

namespace dnlib.DotNet {
	/// <summary>
	/// <see cref="Importer"/> options
	/// </summary>
	[Flags]
	public enum ImporterOptions {
		/// <summary>
		/// No option is set
		/// </summary>
		None = 0,

		/// <summary>
		/// Use <see cref="TypeDef"/>s whenever possible if the <see cref="TypeDef"/> is located
		/// in this module.
		/// </summary>
		TryToUseTypeDefs = 1,

		/// <summary>
		/// Use <see cref="MethodDef"/>s whenever possible if the <see cref="MethodDef"/> is located
		/// in this module.
		/// </summary>
		TryToUseMethodDefs = 2,

		/// <summary>
		/// Use <see cref="FieldDef"/>s whenever possible if the <see cref="FieldDef"/> is located
		/// in this module.
		/// </summary>
		TryToUseFieldDefs = 4,

		/// <summary>
		/// Use <see cref="TypeDef"/>s, <see cref="MethodDef"/>s and <see cref="FieldDef"/>s
		/// whenever possible if the definition is located in this module.
		/// </summary>
		/// <seealso cref="TryToUseTypeDefs"/>
		/// <seealso cref="TryToUseMethodDefs"/>
		/// <seealso cref="TryToUseFieldDefs"/>
		TryToUseDefs = TryToUseTypeDefs | TryToUseMethodDefs | TryToUseFieldDefs,

		/// <summary>
		/// Use already existing <see cref="AssemblyRef"/>s whenever possible
		/// </summary>
		TryToUseExistingAssemblyRefs = 8,
	}

	/// <summary>
	/// Re-maps entities that were renamed in the target module
	/// </summary>
	public abstract class ImportMapper {
		/// <summary>
		/// Matches source <see cref="ITypeDefOrRef"/> to the one that is already present in the target module under a different name.
		/// </summary>
		/// <param name="source"><see cref="ITypeDefOrRef"/> referenced by the entity that is being imported.</param>
		/// <returns>matching <see cref="ITypeDefOrRef"/> or <c>null</c> if there's no match.</returns>
		public virtual ITypeDefOrRef? Map(ITypeDefOrRef source) => null;

		/// <summary>
		/// Matches source <see cref="FieldDef"/> to the one that is already present in the target module under a different name.
		/// </summary>
		/// <param name="source"><see cref="FieldDef"/> referenced by the entity that is being imported.</param>
		/// <returns>matching <see cref="IField"/> or <c>null</c> if there's no match.</returns>
		public virtual IField? Map(FieldDef source) => null;

		/// <summary>
		/// Matches source <see cref="MethodDef"/> to the one that is already present in the target module under a different name.
		/// </summary>
		/// <param name="source"><see cref="MethodDef"/> referenced by the entity that is being imported.</param>
		/// <returns>matching <see cref="IMethod"/> or <c>null</c> if there's no match.</returns>
		public virtual IMethod? Map(MethodDef source) => null;

		/// <summary>
		/// Matches source <see cref="MemberRef"/> to the one that is already present in the target module under a different name.
		/// </summary>
		/// <param name="source"><see cref="MemberRef"/> referenced by the entity that is being imported.</param>
		/// <returns>matching <see cref="MemberRef"/> or <c>null</c> if there's no match.</returns>
		public virtual MemberRef? Map(MemberRef source) => null;

		/// <summary>
		/// Overrides default behavior of <see cref="Importer.ImportOrNull(Type)"/>
		/// May be used to use reference assemblies for <see cref="Type"/> resolution, for example.
		/// </summary>
		/// <param name="source"><see cref="Type"/> to create <see cref="ITypeDefOrRef"/> for. <paramref name="source"/> is non-generic type or generic type without generic arguments.</param>
		/// <returns>A <see cref="TypeDef"/> or a <see cref="TypeRef"/> (not a <see cref="TypeSpec"/>), or null to use default <see cref="Importer"/>'s type resolution</returns>
		public virtual ITypeDefOrRef? Map(Type source) => null;
	}

	/// <summary>
	/// Imports <see cref="Type"/>s, <see cref="ConstructorInfo"/>s, <see cref="MethodInfo"/>s
	/// and <see cref="FieldInfo"/>s as references
	/// </summary>
	public struct Importer {
		readonly ModuleDef module;
		internal GenericParamContext gpContext;
		readonly ImportMapper? mapper;
		RecursionCounter recursionCounter;
		readonly ImporterOptions options;
		// true if a generic type definition should be imported as a generic instance type
		// with its own generic parameters as generic arguments, see ImportAsOperand()
		bool treatGenericTypeDefsAsGenericInsts;
		// The imported TypeSpecs of modifiers, and the recursion depth they were imported at: if the recursion limit was hit,
		// more of it can be imported at a smaller depth. It's only used while the TypeSpec of a modifier is being imported.
		// Signatures can share TypeSpecs (eg. every TypeSpec has two modopts that both reference the next TypeSpec): without
		// it, that takes exponential time and memory.
		Dictionary<TypeSpec, KeyValuePair<int, ITypeDefOrRef?>>? importedModifiers;

		readonly bool TryToUseTypeDefs => (options & ImporterOptions.TryToUseTypeDefs) != 0;
		readonly bool TryToUseMethodDefs => (options & ImporterOptions.TryToUseMethodDefs) != 0;
		readonly bool TryToUseFieldDefs => (options & ImporterOptions.TryToUseFieldDefs) != 0;
		readonly bool TryToUseExistingAssemblyRefs => (options & ImporterOptions.TryToUseExistingAssemblyRefs) != 0;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">The module that will own all references</param>
		public Importer(ModuleDef module)
			: this(module, 0, new GenericParamContext(), null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">The module that will own all references</param>
		/// <param name="gpContext">Generic parameter context</param>
		public Importer(ModuleDef module, GenericParamContext gpContext)
			: this(module, 0, gpContext, null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">The module that will own all references</param>
		/// <param name="options">Importer options</param>
		public Importer(ModuleDef module, ImporterOptions options)
			: this(module, options, new GenericParamContext(), null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">The module that will own all references</param>
		/// <param name="options">Importer options</param>
		/// <param name="gpContext">Generic parameter context</param>
		public Importer(ModuleDef module, ImporterOptions options, GenericParamContext gpContext)
			: this(module, options, gpContext, null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">The module that will own all references</param>
		/// <param name="options">Importer options</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <param name="mapper">Mapper for renamed entities</param>
		public Importer(ModuleDef module, ImporterOptions options, GenericParamContext gpContext, ImportMapper? mapper) {
			this.module = module;
			recursionCounter = new RecursionCounter();
			this.options = options;
			this.gpContext = gpContext;
			this.mapper = mapper;
		}

		/// <summary>
		/// Imports a <see cref="Type"/> as a <see cref="ITypeDefOrRef"/>.
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type or <c>null</c> if <paramref name="type"/> is invalid</returns>
		public ITypeDefOrRef? ImportOrNull(Type? type) => module.UpdateRowId(ImportAsTypeSigOrNull(type).ToTypeDefOrRef());

		/// <summary>
		/// Imports a <see cref="Type"/> used as an instruction operand (eg. <c>newarr</c>, <c>castclass</c>, catch type),
		/// see <see cref="ImportAsOperandOrNull(MethodBase)"/>.
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type or <c>null</c> if <paramref name="type"/> is invalid</returns>
		public ITypeDefOrRef? ImportAsOperandOrNull(Type? type) {
			bool old = treatGenericTypeDefsAsGenericInsts;
			treatGenericTypeDefsAsGenericInsts = true;
			try {
				return ImportOrNull(type);
			}
			finally {
				treatGenericTypeDefsAsGenericInsts = old;
			}
		}

		/// <summary>
		/// Imports a <see cref="MethodBase"/> used as an instruction operand (eg. <c>call</c>, <c>newobj</c>, <c>ldftn</c>).
		/// <para>
		/// Reflection returns the same <see cref="Type"/> for a generic type definition (eg. <c>My&lt;&gt;</c>) and
		/// for the generic type instantiated with its own generic parameters (eg. <c>My&lt;T&gt;</c> inside <c>My&lt;T&gt;</c>).
		/// <see cref="ImportOrNull(MethodBase)"/> imports it as the generic type definition, but an instruction operand can't
		/// reference a member of an uninstantiated generic type, so this method imports all generic type definitions
		/// as generic instance types instantiated with their own generic parameters, eg. <c>My`1&lt;!0&gt;</c>.
		/// </para>
		/// <para>
		/// <c>ldtoken</c> is the only instruction that can reference both of them (eg. <c>typeof(My&lt;&gt;)</c> and
		/// <c>typeof(My&lt;T&gt;)</c>). This method returns the generic instance type which is the most common one. Use
		/// <see cref="ImportOrNull(MethodBase)"/> if it's the generic type definition.
		/// </para>
		/// <para>
		/// It's the same for a generic method definition (eg. <c>M&lt;T&gt;()</c> calling itself): it's imported as a
		/// <see cref="MethodSpec"/> that instantiates the method with its own generic parameters, eg. <c>M&lt;!!0&gt;()</c>.
		/// </para>
		/// </summary>
		/// <param name="methodBase">The method</param>
		/// <returns>The imported method or <c>null</c> if <paramref name="methodBase"/> is invalid
		/// or if we failed to import the method</returns>
		public IMethod? ImportAsOperandOrNull(MethodBase? methodBase) {
			bool old = treatGenericTypeDefsAsGenericInsts;
			treatGenericTypeDefsAsGenericInsts = true;
			try {
				return ImportOrNull(methodBase);
			}
			finally {
				treatGenericTypeDefsAsGenericInsts = old;
			}
		}

		/// <summary>
		/// Imports a <see cref="FieldInfo"/> used as an instruction operand (eg. <c>ldfld</c>, <c>stsfld</c>),
		/// see <see cref="ImportAsOperandOrNull(MethodBase)"/>.
		/// </summary>
		/// <param name="fieldInfo">The field</param>
		/// <returns>The imported field or <c>null</c> if <paramref name="fieldInfo"/> is invalid
		/// or if we failed to import the field</returns>
		public IField? ImportAsOperandOrNull(FieldInfo? fieldInfo) {
			bool old = treatGenericTypeDefsAsGenericInsts;
			treatGenericTypeDefsAsGenericInsts = true;
			try {
				return ImportOrNull(fieldInfo);
			}
			finally {
				treatGenericTypeDefsAsGenericInsts = old;
			}
		}

		/// <summary>
		/// Imports a <see cref="Type"/> as a <see cref="ITypeDefOrRef"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <param name="requiredModifiers">A list of all required modifiers or <c>null</c></param>
		/// <param name="optionalModifiers">A list of all optional modifiers or <c>null</c></param>
		/// <returns>The imported type or <c>null</c> if <paramref name="type"/> is invalid</returns>
		public ITypeDefOrRef? ImportOrNull(Type? type, IList<Type>? requiredModifiers, IList<Type>? optionalModifiers) =>
			module.UpdateRowId(ImportAsTypeSigOrNull(type, requiredModifiers, optionalModifiers).ToTypeDefOrRef());

		/// <summary>
		/// Imports a <see cref="Type"/> as a <see cref="TypeSig"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type or <c>null</c> if <paramref name="type"/> is invalid</returns>
		public TypeSig? ImportAsTypeSigOrNull(Type? type) => ImportAsTypeSigOrNull(type, null, null);

		// Imports a type in a signature without its own modifiers (but with the modifiers of its element type etc.), eg. the
		// type of a field or parameter
		TypeSig? ImportSigPartWithoutModifiers(Type? type, Type? modifiedType) =>
			ImportAsTypeSigOrNull(type, type.IsGenericInstTypeInSignature(), modifiedType);

		// Imports the type of a field or parameter
		TypeSig? ImportMemberType(Type type, Type? modifiedType) {
			if (modifiedType is not null) {
				try {
					return ImportSigPartWithoutModifiers(type, modifiedType);
				}
				catch (Exception ex) when (ex is NotSupportedException or NotImplementedException or TypeLoadException or IOException or BadImageFormatException) {
					// The runtime couldn't load the type of a modifier. Import the type without its inner modifiers.
				}
			}
			return ImportSigPartWithoutModifiers(type, null);
		}

		// Imports a type in a signature, eg. an element type, a generic argument or a function pointer's parameter type
		TypeSig? ImportSigPart(Type? type, Type? modifiedType, bool isFnPtrPart = false) {
			// The element type of a MetadataLoadContext's type can be a modified type
			if (type is not null && type.IsModifiedType()) {
				modifiedType ??= type;
				type = type.UnderlyingSystemType;
			}
			var ts = ImportSigPartWithoutModifiers(type, modifiedType);
			if (modifiedType is null || !modifiedType.CanReadInnerModifiers(isFnPtrPart))
				return ts;
			return AddModifiers(ts, modifiedType.GetRequiredCustomModifiers2(), modifiedType.GetOptionalCustomModifiers2());
		}

		/// <param name="type">The type</param>
		/// <param name="treatAsGenericInst">See <see cref="ReflectionExtensions.IsGenericInstTypeInSignature(Type)"/></param>
		/// <param name="modifiedType">The .NET 8+ modified type of <paramref name="type"/> or null. It's only used
		/// to get function pointer calling conventions and modifiers.</param>
		TypeSig? ImportAsTypeSigOrNull(Type? type, bool treatAsGenericInst, Type? modifiedType) {
			if (type is null)
				return null;
			if (!recursionCounter.Increment())
				return null;
			try {
				TypeSig? result;
				switch (treatAsGenericInst ? ElementType.GenericInst : type.GetElementType2()) {
				case ElementType.Void: result = module.CorLibTypes.Void; break;
				case ElementType.Boolean: result = module.CorLibTypes.Boolean; break;
				case ElementType.Char: result = module.CorLibTypes.Char; break;
				case ElementType.I1: result = module.CorLibTypes.SByte; break;
				case ElementType.U1: result = module.CorLibTypes.Byte; break;
				case ElementType.I2: result = module.CorLibTypes.Int16; break;
				case ElementType.U2: result = module.CorLibTypes.UInt16; break;
				case ElementType.I4: result = module.CorLibTypes.Int32; break;
				case ElementType.U4: result = module.CorLibTypes.UInt32; break;
				case ElementType.I8: result = module.CorLibTypes.Int64; break;
				case ElementType.U8: result = module.CorLibTypes.UInt64; break;
				case ElementType.R4: result = module.CorLibTypes.Single; break;
				case ElementType.R8: result = module.CorLibTypes.Double; break;
				case ElementType.String: result = module.CorLibTypes.String; break;
				case ElementType.TypedByRef: result = module.CorLibTypes.TypedReference; break;
				case ElementType.U: result = module.CorLibTypes.UIntPtr; break;
				case ElementType.Object: result = module.CorLibTypes.Object; break;
				case ElementType.Ptr: result = new PtrSig(ImportSigPart(type.GetElementType(), modifiedType?.GetElementType())); break;
				case ElementType.ByRef: result = new ByRefSig(ImportSigPart(type.GetElementType(), modifiedType?.GetElementType())); break;
				case ElementType.SZArray: result = new SZArraySig(ImportSigPart(type.GetElementType(), modifiedType?.GetElementType())); break;
				case ElementType.FnPtr: result = ImportFnPtr(type, modifiedType); break;
				case ElementType.NativeValueTypeZapSig: result = new NativeValueTypeZapSig(ImportSigPart(type.GetElementType(), null)); break;
				case ElementType.ValueType: result = new ValueTypeSig(CreateTypeDefOrRef(type)); break;
				case ElementType.Class: result = new ClassSig(CreateTypeDefOrRef(type)); break;
				case ElementType.Var: result = new GenericVar((uint)type.GenericParameterPosition, gpContext.Type); break;
				case ElementType.MVar: result = new GenericMVar((uint)type.GenericParameterPosition, gpContext.Method); break;

				case ElementType.I:
					// Could be a FnPtr, older runtimes (before .NET 8) map them to System.IntPtr
					result = module.CorLibTypes.IntPtr;
					break;

				case ElementType.Array:
					// We don't know sizes and lower bounds. Assume it's `0..`
					var lowerBounds = new int[type.GetArrayRank()];
					var sizes = Array2.Empty<uint>();
					result = new ArraySig(ImportSigPart(type.GetElementType(), modifiedType?.GetElementType()), (uint)type.GetArrayRank(), sizes, lowerBounds);
					break;

				case ElementType.GenericInst:
					var typeGenArgs = type.GetGenericArguments();
					var modGenArgs = modifiedType.GetModifiedGenericArguments(typeGenArgs);
					var git = new GenericInstSig(ImportAsTypeSigOrNull(type.GetGenericTypeDefinition(), false, null) as ClassOrValueTypeSig, (uint)typeGenArgs.Length);
					for (int i = 0; i < typeGenArgs.Length; i++)
						git.GenericArguments.Add(InvalidTypeSig.IfNull(ImportSigPart(typeGenArgs[i], modGenArgs?[i])));
					result = git;
					break;

				case ElementType.Sentinel:
				case ElementType.Pinned:
				case ElementType.CModReqd:
				case ElementType.CModOpt:
				case ElementType.ValueArray:
				case ElementType.R:
				case ElementType.Internal:
				case ElementType.CModInternal:
				case ElementType.VarZapSig:
				case ElementType.CanonZapSig:
				case ElementType.Module:
				case ElementType.End:
				default:
					result = null;
					break;
				}
				return result;
			}
			finally {
				recursionCounter.Decrement();
			}
		}

		FnPtrSig ImportFnPtr(Type type, Type? modifiedType) {
			// Only modified types (.NET 8+) have calling conventions and modifiers
			if (modifiedType is not null && !modifiedType.IsFunctionPointer2())
				modifiedType = null;
			var retType = type.GetFunctionPointerReturnType2();
			var paramTypes = type.GetFunctionPointerParameterTypes2();
			var modRetType = modifiedType?.GetFunctionPointerReturnType2();
			var modParamTypes = modifiedType?.GetFunctionPointerParameterTypes2();
			if (modParamTypes is not null && modParamTypes.Length != paramTypes.Length) {
				modifiedType = null;
				modRetType = null;
				modParamTypes = null;
			}
			// Reflection doesn't have the other calling convention bits (HasThis, ExplicitThis, Generic),
			// can't tell Default from VarArg and needs a modified type to get the unmanaged calling convention.
			var cc = ReflectionExtensions.GetFunctionPointerCallingConvention(type, modifiedType, out _);
			var sig = new MethodSig(cc ?? (type.IsUnmanagedFunctionPointer2() ? CallingConvention.Unmanaged : CallingConvention.Default));
			sig.RetType = ImportSigPart(retType, modRetType, isFnPtrPart: true);
			for (int i = 0; i < paramTypes.Length; i++)
				sig.Params.Add(InvalidTypeSig.IfNull(ImportSigPart(paramTypes[i], modParamTypes?[i], isFnPtrPart: true)));
			return new FnPtrSig(sig);
		}

		readonly ITypeDefOrRef? TryResolve(TypeRef? tr) {
			if (!TryToUseTypeDefs || tr is null)
				return tr;
			return (ITypeDefOrRef?)ResolveTypeDefInThisModule(tr) ?? tr;
		}

		// Returns the type if tr is a reference to a type in this module
		readonly TypeDef? ResolveTypeDefInThisModule(TypeRef? tr) {
			if (tr is null || !IsThisModule(tr))
				return null;
			var td = tr.Resolve();
			return td is not null && td.Module == module ? td : null;
		}

		readonly IMethodDefOrRef? TryResolveMethod(IMethodDefOrRef? mdr) {
			if (!TryToUseMethodDefs || mdr is null)
				return mdr;

			if (mdr is not MemberRef mr)
				return mdr;
			if (!mr.IsMethodRef)
				return mr;
			// A vararg call site's reference has the types of the extra arguments, the method doesn't. A sentinel
			// without params after it (no extra arguments) is a call of the method.
			if (mr.MethodSig?.ParamsAfterSentinel is { Count: > 0 })
				return mr;

			var declType = GetDeclaringType(mr);
			if (declType is null)
				return mr;
			if (declType.Module != module)
				return mr;
			// A method that's found in a base type isn't used: the reference would get another class
			return declType.ResolveMethod(mr) is MethodDef md && md.DeclaringType == declType ? md : mr;
		}

		readonly IField? TryResolveField(MemberRef? mr) {
			if (!TryToUseFieldDefs || mr is null)
				return mr;

			if (!mr.IsFieldRef)
				return mr;

			var declType = GetDeclaringType(mr);
			if (declType is null)
				return mr;
			if (declType.Module != module)
				return mr;
			return declType.ResolveField(mr) is FieldDef fd && fd.DeclaringType == declType ? fd : mr;
		}

		readonly TypeDef? GetDeclaringType(MemberRef? mr) {
			if (mr is null)
				return null;

			if (mr.Class is TypeDef td)
				return td;

			// Also if TypeRefs aren't replaced by TypeDefs (TryToUseTypeDefs)
			if (ResolveTypeDefInThisModule(mr.Class as TypeRef) is TypeDef resolvedTypeDef)
				return resolvedTypeDef;

			var modRef = mr.Class as ModuleRef;
			if (IsThisModule(modRef))
				return module.GlobalType;

			return null;
		}

		readonly bool IsThisModule(TypeRef? tr) {
			if (tr is null)
				return false;
			if (tr.GetNonNestedTypeRefScope() is not TypeRef scopeType)
				return false;

			if (module == scopeType.ResolutionScope)
				return true;

			if (scopeType.ResolutionScope is ModuleRef modRef)
				return IsThisModule(modRef);

			// No scope: like the CLR, the type is in the TypeRef's own assembly. It could be in another module of
			// this assembly, but the caller checks the module of the resolved type.
			if (scopeType.ResolutionScope is null)
				return IsInThisAssembly(scopeType.Module);

			var asmRef = scopeType.ResolutionScope as AssemblyRef;
			return IsThisAssembly(asmRef);
		}

		readonly bool IsInThisAssembly(ModuleDef? trModule) =>
			trModule is not null && (trModule == module || (trModule.Assembly is AssemblyDef asm && IsThisAssembly(asm)));

		// Module names are compared case insensitively, like the runtime and SigComparer do. A module ref has a file
		// name, or if it refers to the manifest module, the name in its metadata.
		readonly bool IsThisModule(ModuleRef? modRef) =>
			modRef is not null && IsThisModule(modRef.Name, modRef.DefinitionAssembly);

		readonly bool IsThisModule(UTF8String? moduleRefName, IAssembly? asm) =>
			StringComparer.OrdinalIgnoreCase.Equals(module.GetModuleRefName(), UTF8String.ToSystemStringOrEmpty(moduleRefName)) &&
			IsThisAssembly(asm);

		// Like CreateScopeReference(): an assembly with the name of this module's assembly (compared case
		// insensitively, like the runtime and SigComparer do) is this module's assembly, whatever its version,
		// public key token or culture: a module can't reference another version of its own assembly
		readonly bool IsThisAssembly(IAssembly? asm) {
			var modAsm = module.Assembly;
			if (modAsm == asm)
				return true;
			return modAsm is not null && asm is not null && UTF8String.CaseInsensitiveEquals(modAsm.Name, asm.Name);
		}

		ITypeDefOrRef? CreateTypeDefOrRef(Type type) {
			var tdr = mapper?.Map(type);
			if (tdr is TypeSpec)
				throw new InvalidOperationException($"{nameof(ImportMapper)}.{nameof(ImportMapper.Map)}({nameof(Type)}) must return a {nameof(TypeDef)} or a {nameof(TypeRef)}, not a {nameof(TypeSpec)}: {type}");
			if (tdr is TypeDef td)
				return td;
			if (tdr is TypeRef tr)
				return TryResolve(tr);

			if (TryToUseTypeDefs && IsThisModule(type.Module) && type.TryGetMetadataToken(out int typeToken) && module.ResolveToken(typeToken) is TypeDef def)
				return def;

			return TryResolve(CreateTypeRef(type));
		}

		TypeRef? CreateTypeRef(Type type) {
			if (!type.IsNested)
				return module.UpdateRowId(new TypeRefUser(module, type.GetNamespace2() ?? string.Empty, ReflectionExtensions.Unescape(type.Name) ?? string.Empty, CreateScopeReference(type)));
			// Not recursive: the declaring types can be nested deeper than the recursion limit
			var nestedTypes = new List<Type>();
			var outerType = type;
			for (; outerType.IsNested; outerType = outerType.DeclaringType!)
				nestedTypes.Add(outerType);
			var result = CreateTypeRef(outerType)!;
			for (int i = nestedTypes.Count - 1; i >= 0; i--) {
				nestedTypes[i].GetTypeNamespaceAndName_TypeDefOrRef(out var @namespace, out var name);
				result = module.UpdateRowId(new TypeRefUser(module, @namespace ?? string.Empty, name ?? string.Empty, result));
			}
			return result;
		}

		// Returns the type and its declaring types, the type first, or null if the declaring types are a cycle (invalid
		// metadata or types that a user nested in each other). Not recursive: they can be nested deeper than the
		// recursion limit.
		static List<T>? GetDeclaringTypes<T>(T type, Func<T, T?> getDeclaringType) where T : class {
			// TypeDef and TypeRef don't override Equals(): the set compares references
			var types = new List<T> { type };
			HashSet<T>? seen = null;
			for (var declType = getDeclaringType(type); declType is not null; declType = getDeclaringType(declType)) {
				// Real types aren't nested this deep: only then is the set needed to find a cycle
				if (types.Count >= 64) {
					seen ??= new HashSet<T>(types);
					if (!seen.Add(declType))
						return null;
				}
				types.Add(declType);
			}
			return types;
		}

		readonly IResolutionScope? CreateScopeReference(Type? type) {
			if (type is null)
				return null;
			var asmName = type.Assembly.GetName();
			var modAsm = module.Assembly;
			if (modAsm is not null) {
				if (UTF8String.ToSystemStringOrEmpty(modAsm.Name).Equals(asmName.Name, StringComparison.OrdinalIgnoreCase)) {
					if (UTF8String.ToSystemStringOrEmpty(module.Name).Equals(type.Module.ScopeName, StringComparison.OrdinalIgnoreCase))
						return module;
					// A module ref has a file name, or if it refers to the manifest module, the name in its metadata
					return module.UpdateRowId(new ModuleRefUser(module, ReflectionModuleUtils.GetModuleRefName(type.Module)));
				}
			}
			var pkt = asmName.GetPublicKeyToken();
			if (pkt is null || pkt.Length == 0)
				pkt = null;
			if (TryToUseExistingAssemblyRefs && module.GetAssemblyRef(asmName.Name) is AssemblyRef asmRef)
				return asmRef;
			return module.UpdateRowId(new AssemblyRefUser(asmName.Name!, asmName.Version ?? Utils.ZeroVersion, PublicKeyBase.CreatePublicKeyToken(pkt), asmName.CultureInfo?.Name ?? string.Empty) {
				ContentType = AssemblyNameInfo.GetContentType(asmName),
			});
		}

		/// <summary>
		/// Imports a <see cref="Type"/> as a <see cref="ITypeDefOrRef"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <param name="requiredModifiers">A list of all required modifiers or <c>null</c></param>
		/// <param name="optionalModifiers">A list of all optional modifiers or <c>null</c></param>
		/// <returns>The imported type or <c>null</c> if <paramref name="type"/> is invalid</returns>
		public TypeSig? ImportAsTypeSigOrNull(Type? type, IList<Type>? requiredModifiers, IList<Type>? optionalModifiers) {
			if (type is null)
				return null;
			// A .NET 8+ modified type (eg. from FieldInfo.GetModifiedFieldType()) doesn't support most members. Import
			// the unmodified type with the modified type's custom modifiers (unless the caller passed modifiers).
			Type? modifiedType = null;
			if (type.IsModifiedType()) {
				modifiedType = type;
				type = modifiedType.UnderlyingSystemType;
				if (IsEmpty(requiredModifiers) && IsEmpty(optionalModifiers)) {
					requiredModifiers = modifiedType.GetRequiredCustomModifiers2();
					optionalModifiers = modifiedType.GetOptionalCustomModifiers2();
				}
			}
			// A modified type is created from a signature
			bool treatAsGenericInst = (treatGenericTypeDefsAsGenericInsts || modifiedType is not null) && type.IsGenericInstTypeInSignature();
			return AddModifiers(ImportAsTypeSigOrNull(type, treatAsGenericInst, modifiedType), requiredModifiers, optionalModifiers);
		}

		TypeSig? AddModifiers(TypeSig? ts, IList<Type>? requiredModifiers, IList<Type>? optionalModifiers) {
			// We don't know the original order of the modifiers.
			// Assume all required modifiers are closer to the real type.
			// Assume all modifiers should be applied in the same order as in the lists.

			if (requiredModifiers is not null) {
				foreach (var modifier in requiredModifiers)
					ts = new CModReqdSig(ImportOrNull(modifier), ts);
			}

			if (optionalModifiers is not null) {
				foreach (var modifier in optionalModifiers)
					ts = new CModOptSig(ImportOrNull(modifier), ts);
			}

			return ts;
		}

		static bool IsEmpty<T>(IList<T>? list) => list is null || list.Count == 0;

		/// <summary>
		/// Imports a <see cref="MethodBase"/> as a <see cref="IMethod"/>. This will be either
		/// a <see cref="MemberRef"/> or a <see cref="MethodSpec"/>.
		/// <para>
		/// Before .NET 8 (and in .NET Framework and Mono), reflection doesn't have the custom modifiers of an element type or a
		/// generic argument, eg. of <c>const char*</c> in a C++/CLI method. If the signature has one, the runtime doesn't find
		/// the method. Import the method from a <see cref="ModuleDef"/> instead.
		/// </para>
		/// </summary>
		/// <param name="methodBase">The method</param>
		/// <returns>The imported method or <c>null</c> if <paramref name="methodBase"/> is invalid
		/// or if we failed to import the method</returns>
		public IMethod? ImportOrNull(MethodBase? methodBase) {
			if (methodBase is null)
				return null;

			bool isMethodSpec = methodBase.IsGenericButNotGenericMethodDefinition();
			if (isMethodSpec) {
				IMethodDefOrRef? method;
				var origMethod = methodBase.ResolveMethodDefinition();
				// DeclaringType is null if it's a generic method in the global type (<Module>)
				if (methodBase.DeclaringType is not null && methodBase.DeclaringType.GetElementType2() == ElementType.GenericInst) {
					var parent = ImportOrNull(methodBase.DeclaringType);
					method = module.UpdateRowId(new MemberRefUser(module, methodBase.Name, CreateMethodSig(origMethod, parent), parent));
				}
				else
					method = ImportMethodDefOrRef(origMethod);

				method = TryResolveMethod(method);
				if (method is null)
					return null;
				var gim = CreateGenericInstMethodSig(methodBase);
				return module.UpdateRowId(new MethodSpecUser(method, gim));
			}
			else if (treatGenericTypeDefsAsGenericInsts && methodBase.IsGenericMethodDefinition) {
				// An operand can't be an uninstantiated generic method: it's the method instantiated with its own generic
				// parameters, see ImportAsOperandOrNull(MethodBase)
				var method = ImportMethodDefOrRef(methodBase);
				if (method is null)
					return null;
				var gim = CreateGenericInstMethodSig(methodBase);
				return module.UpdateRowId(new MethodSpecUser(method, gim));
			}
			else
				return ImportMethodDefOrRef(methodBase);
		}

		// Imports a method that isn't a generic method instance as a MemberRef, or as a MethodDef if it's in this module
		IMethodDefOrRef? ImportMethodDefOrRef(MethodBase methodBase) {
			if (TryToUseMethodDefs && IsMemberOfDefinitionInThisModule(methodBase) &&
				methodBase.TryGetMetadataToken(out int methodToken) && module.ResolveToken(methodToken) is MethodDef md) {
				// Obfuscator may rename many methods into same name then TryResolveMethod will return inconsistent method.
				return md;
			}

			IMemberRefParent? parent;
			if (methodBase.DeclaringType is null) {
				// It's the global type. We can reference it with a ModuleRef token.
				parent = GetModuleParent(methodBase.Module);
			}
			else
				parent = ImportOrNull(methodBase.DeclaringType);
			if (parent is null)
				return null;

			MethodBase? origMethod;
			// Methods created by the runtime (eg. multi-dimensional array methods) have token 0x06000000.
			// Check it first since ResolveMethod() would throw, and exceptions are slow.
			if (methodBase.TryGetMetadataToken(out int token) && HasNilRid(token))
				origMethod = methodBase;
			else {
				try {
					// Get the original method def in case the declaring type is a generic
					// type instance and the method uses at least one generic type parameter.
					origMethod = methodBase.ResolveMethodDefinition();
				}
				catch (ArgumentException) {
					origMethod = methodBase;
				}
			}

			var methodSig = CreateMethodSig(origMethod, parent);
			IMethodDefOrRef? methodRef = module.UpdateRowId(new MemberRefUser(module, methodBase.Name, methodSig, parent));
			return TryResolveMethod(methodRef);
		}

		// If it's a member of a type definition in this module (or a global member), its token is the token of the member's
		// definition. A member of a generic instance type can't be replaced by the definition.
		readonly bool IsMemberOfDefinitionInThisModule(MemberInfo member) {
			if (!IsThisModule(member.Module))
				return false;
			// The mapper can replace the type. It isn't called if neither the type nor the method is generic.
			if (member is MethodBase { IsGenericMethod: true } && mapper is not null)
				return false;
			if (member.DeclaringType is not { IsGenericType: true } declaringType)
				return true;
			return declaringType.IsGenericTypeDefinition && !treatGenericTypeDefsAsGenericInsts && mapper is null;
		}

		static bool HasNilRid(int token) => (token & 0x00FFFFFF) == 0;

		readonly bool IsThisModule(Module module2) => UTF8String.ToSystemStringOrEmpty(module.Name).Equals(module2.ScopeName, StringComparison.OrdinalIgnoreCase) && IsThisAssembly(module2);

		// The generic parameters in the signature of a member reference aren't those of the code that uses it.
		// Returns the old context, the caller must restore it.
		GenericParamContext UseSignatureContext(IMemberRefParent? parent) {
			var old = gpContext;
			// Don't resolve the class if there are no owners
			if (!old.IsEmpty)
				gpContext = MemberRef.GetSignatureContext(old, parent);
			return old;
		}

		MethodSig? CreateMethodSig(MethodBase mb, IMemberRefParent? parent) {
			var oldContext = UseSignatureContext(parent);
			try {
				return CreateMethodSig(mb);
			}
			finally {
				gpContext = oldContext;
			}
		}

		MethodSig CreateMethodSig(MethodBase mb) {
			var sig = new MethodSig(GetCallingConvention(mb));

			if (mb is MethodInfo mi)
				sig.RetType = ImportParameterType(mi.ReturnParameter);
			else
				sig.RetType = module.CorLibTypes.Void;

			foreach (var p in mb.GetParameters())
				sig.Params.Add(InvalidTypeSig.IfNull(ImportParameterType(p)));

			if (mb.IsGenericMethodDefinition)
				sig.GenParamCount = (uint)mb.GetGenericArguments().Length;

			return sig;
		}

		TypeSig? ImportParameterType(ParameterInfo p) {
			var type = p.ParameterType;
			var modifiedType = type.CanContainModifiers() ? p.GetModifiedParameterType2() : null;
			return AddModifiers(ImportMemberType(type, modifiedType), p.GetRequiredCustomModifiers(), p.GetOptionalCustomModifiers());
		}

		static CallingConvention GetCallingConvention(MethodBase mb) {
			CallingConvention cc = 0;

			var mbcc = mb.CallingConvention;
			if (mb.IsGenericMethodDefinition)
				cc |= CallingConvention.Generic;
			if ((mbcc & CallingConventions.HasThis) != 0)
				cc |= CallingConvention.HasThis;
			if ((mbcc & CallingConventions.ExplicitThis) != 0)
				cc |= CallingConvention.ExplicitThis;

			cc |= (mbcc & CallingConventions.Any) switch {
				CallingConventions.Standard => CallingConvention.Default,
				CallingConventions.VarArgs => CallingConvention.VarArg,
				_ => CallingConvention.Default,
			};
			return cc;
		}

		GenericInstMethodSig? CreateGenericInstMethodSig(MethodBase mb) {
			var genMethodArgs = mb.GetGenericArguments();
			var gim = new GenericInstMethodSig(CallingConvention.GenericInst, (uint)genMethodArgs.Length);
			foreach (var gma in genMethodArgs)
				gim.GenericArguments.Add(InvalidTypeSig.IfNull(ImportSigPart(gma, null)));
			return gim;
		}

		readonly IMemberRefParent? GetModuleParent(Module module2) {
			if (!IsThisAssembly(module2))
				return null;
			// A module ref has a file name, or if it refers to the manifest module, the name in its metadata
			return CreateGlobalTypeReference(ReflectionModuleUtils.GetModuleRefName(module2), module.Assembly);
		}

		readonly bool IsThisAssembly(Module module2) {
			// If we have no assembly, assume this is a netmodule in the same assembly as module
			var modAsm = module.Assembly;
			return modAsm is null || UTF8String.ToSystemStringOrEmpty(modAsm.Name).Equals(module2.Assembly.GetName().Name, StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>
		/// Imports a <see cref="FieldInfo"/> as a <see cref="MemberRef"/>
		/// <para>
		/// Before .NET 8 (and in .NET Framework and Mono), reflection doesn't have the custom modifiers of an element type or a
		/// generic argument. If the signature has one, the runtime doesn't find the field. Import the field from a
		/// <see cref="ModuleDef"/> instead.
		/// </para>
		/// </summary>
		/// <param name="fieldInfo">The field</param>
		/// <returns>The imported field or <c>null</c> if <paramref name="fieldInfo"/> is invalid
		/// or if we failed to import the field</returns>
		public IField? ImportOrNull(FieldInfo? fieldInfo) {
			if (fieldInfo is null)
				return null;

			if (TryToUseFieldDefs && IsMemberOfDefinitionInThisModule(fieldInfo) &&
				fieldInfo.TryGetMetadataToken(out int fieldToken) && module.ResolveToken(fieldToken) is FieldDef fd) {
				// Obfuscator may rename many fields into same name then TryResolveField will return inconsistent field.
				return fd;
			}

			IMemberRefParent? parent;
			if (fieldInfo.DeclaringType is null) {
				// It's the global type. We can reference it with a ModuleRef token.
				parent = GetModuleParent(fieldInfo.Module);
			}
			else
				parent = ImportOrNull(fieldInfo.DeclaringType);
			if (parent is null)
				return null;

			FieldInfo? origField;
			// Check it first since ResolveField() would throw, and exceptions are slow
			if (fieldInfo.TryGetMetadataToken(out int token) && HasNilRid(token))
				origField = fieldInfo;
			else {
				try {
					// Get the original field def in case the declaring type is a generic
					// type instance and the field uses a generic type parameter.
					origField = fieldInfo.ResolveFieldDefinition();
				}
				catch (ArgumentException) {
					origField = fieldInfo;
				}
			}

			var fieldType = origField.FieldType;
			var modifiedFieldType = fieldType.CanContainModifiers() ? origField.GetModifiedFieldType2() : null;
			FieldSig fieldSig;
			var oldContext = UseSignatureContext(parent);
			try {
				fieldSig = new FieldSig(AddModifiers(ImportMemberType(fieldType, modifiedFieldType),
					origField.GetRequiredCustomModifiers(), origField.GetOptionalCustomModifiers()));
			}
			finally {
				gpContext = oldContext;
			}
			var fieldRef = module.UpdateRowId(new MemberRefUser(module, fieldInfo.Name, fieldSig, parent));

			return TryResolveField(fieldRef);
		}

		/// <summary>
		/// Imports a <see cref="IType"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type or <c>null</c></returns>
		public IType? ImportOrNull(IType? type) {
			if (type is null)
				return null;
			// The invalid type reference is the same object in every module
			if (type is InvalidTypeDefOrRef)
				return type;
			if (!recursionCounter.Increment())
				return null;
			try {
				IType? result;
				TypeDef? td;
				TypeRef? tr;
				TypeSpec? ts;
				TypeSig? sig;

				if ((td = type as TypeDef) is not null)
					result = ImportOrNull(td);
				else if ((tr = type as TypeRef) is not null)
					result = ImportOrNull(tr);
				else if ((ts = type as TypeSpec) is not null)
					result = ImportOrNull(ts);
				else if ((sig = type as TypeSig) is not null)
					result = ImportOrNull(sig);
				else
					result = null;
				return result;
			}
			finally {
				recursionCounter.Decrement();
			}
		}

		/// <summary>
		/// Imports a <see cref="TypeDef"/> as a <see cref="TypeRef"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type or <c>null</c></returns>
		public ITypeDefOrRef? ImportOrNull(TypeDef? type) => ImportOrNull(type, out _);

		// isClrValueType is null if it isn't a projected Windows Runtime type
		ITypeDefOrRef? ImportOrNull(TypeDef? type, out bool? isClrValueType) {
			isClrValueType = null;
			if (type is null)
				return null;
			if (TryToUseTypeDefs && type.Module == module)
				return type;
			var mapped = mapper?.Map(type);
			if (mapped is not null)
				return mapped;
			// A class that has an implementation is imported with its own name, which is the implementation's .NET name
			if (MustProjectWinMD(type.Module) && !WinMDHelpers.HasImplementationType(type) && WinMDHelpers.ToCLR(module, type, out bool isValueType) is TypeRef clrType) {
				isClrValueType = isValueType;
				return TryResolve(Import2(clrType));
			}
			return Import2(type);
		}

		// The CLR shows some types of a WinMD file as .NET types, eg. Windows.Foundation.Uri as System.Uri, and only finds the
		// .NET type's name. Another WinMD file has the original names.
		readonly bool MustProjectWinMD(ModuleDef? source) => source is not null && source.IsWinMD && !module.IsWinMD;

		TypeRefUser? Import2(TypeDef? type) {
			if (type is null)
				return null;
			// Most types aren't nested: no list is needed
			if (type.DeclaringType is null)
				return module.UpdateRowId(new TypeRefUser(module, type.Namespace, type.Name, CreateScopeReference(type.DefinitionAssembly, type.Module)));
			var types = GetDeclaringTypes(type, static a => a.DeclaringType);
			if (types is null)
				return null;
			var outerType = types[types.Count - 1];
			var result = module.UpdateRowId(new TypeRefUser(module, outerType.Namespace, outerType.Name, CreateScopeReference(outerType.DefinitionAssembly, outerType.Module)));
			for (int i = types.Count - 2; i >= 0; i--)
				result = module.UpdateRowId(new TypeRefUser(module, types[i].Namespace, types[i].Name, result));
			return result;
		}

		// The name that a module ref uses for the module. It's slow (the module's file name), so it's only created if it's needed.
		static UTF8String? GetModuleRefName(IModule? module) => module is ModuleDef moduleDef ? moduleDef.GetModuleRefName() : module?.Name;

		/// <param name="defAsm">The assembly that has the type</param>
		/// <param name="defMod">The module that has the type or <c>null</c> if it's the manifest module (the type is
		/// referenced by an <see cref="AssemblyRef"/>)</param>
		readonly IResolutionScope? CreateScopeReference(IAssembly? defAsm, IModule? defMod) {
			if (defAsm is null) {
				var defModName = GetModuleRefName(defMod);
				if (UTF8String.IsNullOrEmpty(defModName))
					return null;
				// It's a type of a netmodule. Assume it's in the same assembly as this module, like its global members. Without a
				// scope, the CLR doesn't find a nested type, or a type that the manifest module doesn't export.
				if (StringComparer.OrdinalIgnoreCase.Equals(module.GetModuleRefName(), defModName.String))
					return module;
				return module.UpdateRowId(new ModuleRefUser(module, defModName));
			}
			var modAsm = module.Assembly;
			if (modAsm is not null && UTF8String.CaseInsensitiveEquals(modAsm.Name, defAsm.Name)) {
				// A module ref uses the name in the manifest module's metadata
				var defModName = GetModuleRefName(defMod) ?? modAsm.ManifestModule?.Name;
				if (defModName is not null) {
					if (StringComparer.OrdinalIgnoreCase.Equals(module.GetModuleRefName(), UTF8String.ToSystemStringOrEmpty(defModName)))
						return module;
					return module.UpdateRowId(new ModuleRefUser(module, defModName));
				}
			}
			var pkt = PublicKeyBase.ToPublicKeyToken(defAsm.PublicKeyOrToken);
			if (PublicKeyBase.IsNullOrEmpty2(pkt))
				pkt = null;
			if (TryToUseExistingAssemblyRefs && module.GetAssemblyRef(defAsm.Name) is AssemblyRef asmRef)
				return asmRef;
			return module.UpdateRowId(new AssemblyRefUser(defAsm.Name, defAsm.Version, pkt, defAsm.Culture) { Attributes = defAsm.Attributes & ~AssemblyAttributes.PublicKey });
		}

		/// <summary>
		/// Imports a <see cref="TypeRef"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type or <c>null</c></returns>
		public ITypeDefOrRef? ImportOrNull(TypeRef? type) => ImportOrNull(type, out _);

		// isClrValueType is null if it isn't a projected Windows Runtime type
		ITypeDefOrRef? ImportOrNull(TypeRef? type, out bool? isClrValueType) {
			isClrValueType = null;
			if (type is null)
				return null;
			var mapped = mapper?.Map(type);
			if (mapped is not null)
				return mapped;
			if (MustProjectWinMD(type.Module) && WinMDHelpers.ToCLR(module, type, out bool isValueType) is TypeRef clrType) {
				isClrValueType = isValueType;
				type = clrType;
			}

			return TryResolve(Import2(type));
		}

		TypeRefUser? Import2(TypeRef? type) {
			if (type is null)
				return null;
			// Most types aren't nested: no list is needed
			if (type.DeclaringType is null)
				return module.UpdateRowId(new TypeRefUser(module, type.Namespace, type.Name, CreateScopeReference(type)));
			var types = GetDeclaringTypes(type, static a => a.DeclaringType);
			if (types is null)
				return null;
			var outerType = types[types.Count - 1];
			var result = module.UpdateRowId(new TypeRefUser(module, outerType.Namespace, outerType.Name, CreateScopeReference(outerType)));
			for (int i = types.Count - 2; i >= 0; i--)
				result = module.UpdateRowId(new TypeRefUser(module, types[i].Namespace, types[i].Name, result));
			return result;
		}

		// type is a non-nested TypeRef. Its Module is the module that has the TypeRef, not the type.
		readonly IResolutionScope? CreateScopeReference(TypeRef type) =>
			type.ResolutionScope switch {
				// Only a type name in a custom attribute of a module without an assembly has this scope: it's not a real assembly.
				// If the type isn't in that module, it's the same as no scope.
				AssemblyRef asmRef when asmRef == AssemblyRef.CurrentAssembly => type.Module is not ModuleDef typeModule ? null :
					typeModule.Find(type) is not null ? CreateScopeReference(typeModule.Assembly, typeModule) :
					IsInThisAssembly(typeModule) ? null : CreateScopeReference(typeModule.Assembly, null),
				// The type is in another module of the TypeRef's assembly
				ModuleRef modRef => CreateScopeReference(type.DefinitionAssembly, modRef),
				// The type is in the manifest module of the referenced assembly
				AssemblyRef asmRef => CreateScopeReference(asmRef, null),
				ModuleDef mod => CreateScopeReference(mod.Assembly, mod),
				// No scope: like the CLR, the type is in the TypeRef's own assembly, in any of its modules. If it's this
				// module's assembly, no scope means the same thing here. Else it's in the manifest module or an
				// ExportedType of the referenced assembly.
				null => IsInThisAssembly(type.Module) ? null : CreateScopeReference(type.DefinitionAssembly, null),
				_ => CreateScopeReference(type.DefinitionAssembly, type.Module),
			};

		/// <summary>
		/// Imports a <see cref="TypeSpec"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type or <c>null</c></returns>
		public TypeSpec? ImportOrNull(TypeSpec? type) {
			if (type is null)
				return null;
			var sig = ImportOrNull(type.TypeSig);
			// A TypeSpec without a valid signature can't be imported
			if (sig is null || sig.IsInvalid)
				return null;
			return module.UpdateRowId(new TypeSpecUser(sig));
		}

		/// <summary>
		/// Imports a <see cref="TypeSig"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type or <c>null</c>. The invalid type (see <see cref="TypeSig.IsInvalid"/>) is
		/// returned as it is.</returns>
		public TypeSig? ImportOrNull(TypeSig? type) {
			if (type is null)
				return null;
			// The invalid type is the same type in every module
			if (type.IsInvalid)
				return type;
			if (!recursionCounter.Increment())
				return null;
			try {
				TypeSig? result;
				switch (type.ElementType) {
				case ElementType.Void: result = module.CorLibTypes.Void; break;
				case ElementType.Boolean: result = module.CorLibTypes.Boolean; break;
				case ElementType.Char: result = module.CorLibTypes.Char; break;
				case ElementType.I1: result = module.CorLibTypes.SByte; break;
				case ElementType.U1: result = module.CorLibTypes.Byte; break;
				case ElementType.I2: result = module.CorLibTypes.Int16; break;
				case ElementType.U2: result = module.CorLibTypes.UInt16; break;
				case ElementType.I4: result = module.CorLibTypes.Int32; break;
				case ElementType.U4: result = module.CorLibTypes.UInt32; break;
				case ElementType.I8: result = module.CorLibTypes.Int64; break;
				case ElementType.U8: result = module.CorLibTypes.UInt64; break;
				case ElementType.R4: result = module.CorLibTypes.Single; break;
				case ElementType.R8: result = module.CorLibTypes.Double; break;
				case ElementType.String: result = module.CorLibTypes.String; break;
				case ElementType.TypedByRef: result = module.CorLibTypes.TypedReference; break;
				case ElementType.I: result = module.CorLibTypes.IntPtr; break;
				case ElementType.U: result = module.CorLibTypes.UIntPtr; break;
				case ElementType.Object: result = module.CorLibTypes.Object; break;
				case ElementType.Ptr: result = new PtrSig(ImportOrNull(type.Next)); break;
				case ElementType.ByRef: result = new ByRefSig(ImportOrNull(type.Next)); break;
				case ElementType.ValueType: result = CreateClassOrValueType(((ClassOrValueTypeSig)type).TypeDefOrRef, true); break;
				case ElementType.Class: result = CreateClassOrValueType(((ClassOrValueTypeSig)type).TypeDefOrRef, false); break;
				case ElementType.Var: result = new GenericVar(((GenericVar)type).Number, gpContext.Type); break;
				case ElementType.ValueArray: result = new ValueArraySig(ImportOrNull(type.Next), ((ValueArraySig)type).Size); break;
				case ElementType.FnPtr: result = new FnPtrSig(ImportOrNull(((FnPtrSig)type).MethodSig)); break;
				case ElementType.SZArray: result = new SZArraySig(ImportOrNull(type.Next)); break;
				case ElementType.MVar: result = new GenericMVar(((GenericMVar)type).Number, gpContext.Method); break;
				case ElementType.CModReqd: result = new CModReqdSig(ImportModifier(((ModifierSig)type).Modifier), ImportOrNull(type.Next)); break;
				case ElementType.CModOpt: result = new CModOptSig(ImportModifier(((ModifierSig)type).Modifier), ImportOrNull(type.Next)); break;
				case ElementType.Module: result = new ModuleSig(((ModuleSig)type).Index, ImportOrNull(type.Next)); break;
				// The rid is the one of a GenericParam row of the module it was read from: both are kept
				case ElementType.VarZapSig: result = new VarZapSig(((VarZapSig)type).GenericParamRid, ((VarZapSig)type).OwnerModule); break;
				case ElementType.NativeValueTypeZapSig: result = new NativeValueTypeZapSig(ImportOrNull(type.Next)); break;
				// System.__Canon of the core library of the module that imports it
				case ElementType.CanonZapSig: result = new CanonZapSig(module); break;
				case ElementType.Sentinel: result = new SentinelSig(); break;
				case ElementType.Pinned: result = new PinnedSig(ImportOrNull(type.Next)); break;

				case ElementType.Array:
					var arraySig = (ArraySig)type;
					var sizes = new List<uint>(arraySig.Sizes);
					var lbounds = new List<int>(arraySig.LowerBounds);
					result = new ArraySig(ImportOrNull(type.Next), arraySig.Rank, sizes, lbounds);
					break;

				case ElementType.GenericInst:
					var gis = (GenericInstSig)type;
					var genArgs = new List<TypeSig>(gis.GenericArguments.Count);
					foreach (var ga in gis.GenericArguments)
						genArgs.Add(InvalidTypeSig.IfNull(ImportOrNull(ga)));
					result = new GenericInstSig(ImportOrNull(gis.GenericType) as ClassOrValueTypeSig, genArgs);
					break;

				case ElementType.End:
				case ElementType.R:
				case ElementType.Internal:
				case ElementType.CModInternal:
				default:
					result = null;
					break;
				}
				return result;
			}
			finally {
				recursionCounter.Decrement();
			}
		}

		/// <summary>
		/// Imports a <see cref="ITypeDefOrRef"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type or <c>null</c></returns>
		public ITypeDefOrRef? ImportOrNull(ITypeDefOrRef? type) => (ITypeDefOrRef?)ImportOrNull((IType?)type);

		ITypeDefOrRef? ImportModifier(ITypeDefOrRef? modifier) {
			if (modifier is not TypeSpec typeSpec)
				return ImportOrNull(modifier);
			int depth = recursionCounter.Counter;
			bool isOutermost = importedModifiers is null;
			importedModifiers ??= [];
			try {
				if (importedModifiers.TryGetValue(typeSpec, out var imported) && depth >= imported.Key)
					return imported.Value;
				var result = ImportOrNull(modifier);
				importedModifiers[typeSpec] = new KeyValuePair<int, ITypeDefOrRef?>(depth, result);
				return result;
			}
			finally {
				if (isOutermost)
					importedModifiers = null;
			}
		}

		TypeSig? CreateClassOrValueType(ITypeDefOrRef? type, bool isValueType) {
			var corLibType = module.CorLibTypes.GetCorLibTypeSig(type);
			if (corLibType is not null)
				return corLibType;

			bool? isClrValueType = null;
			var imported = type switch {
				TypeDef td => ImportOrNull(td, out isClrValueType),
				TypeRef tr => ImportOrNull(tr, out isClrValueType),
				_ => ImportOrNull(type),
			};
			// A projected Windows Runtime class can be a .NET value type, eg. IReference`1 and Nullable`1
			if (isClrValueType ?? isValueType)
				return new ValueTypeSig(imported);
			return new ClassSig(imported);
		}

		/// <summary>
		/// Imports a <see cref="CallingConventionSig"/>
		/// </summary>
		/// <param name="sig">The sig</param>
		/// <returns>The imported sig or <c>null</c> if input is invalid</returns>
		public CallingConventionSig? ImportOrNull(CallingConventionSig? sig) {
			if (sig is null)
				return null;
			if (!recursionCounter.Increment())
				return null;
			try {
				CallingConventionSig? result;

				var sigType = sig.GetType();
				if (sigType == typeof(MethodSig))
					result = ImportOrNull((MethodSig)sig);
				else if (sigType == typeof(FieldSig))
					result = ImportOrNull((FieldSig)sig);
				else if (sigType == typeof(GenericInstMethodSig))
					result = ImportOrNull((GenericInstMethodSig)sig);
				else if (sigType == typeof(PropertySig))
					result = ImportOrNull((PropertySig)sig);
				else if (sigType == typeof(LocalSig))
					result = ImportOrNull((LocalSig)sig);
				else
					result = null;  // Should never be reached
				return result;
			}
			finally {
				recursionCounter.Decrement();
			}
		}

		/// <summary>
		/// Imports a <see cref="FieldSig"/>
		/// </summary>
		/// <param name="sig">The sig</param>
		/// <returns>The imported sig or <c>null</c> if input is invalid</returns>
		public FieldSig? ImportOrNull(FieldSig? sig) {
			if (sig is null)
				return null;
			if (!recursionCounter.Increment())
				return null;
			try {
				var result = CallingConventionSig.CopyInvalid(new FieldSig(sig.GetCallingConvention(), ImportOrNull(sig.Type)), sig);
				return result;
			}
			finally {
				recursionCounter.Decrement();
			}
		}

		/// <summary>
		/// Imports a <see cref="MethodSig"/>
		/// </summary>
		/// <param name="sig">The sig</param>
		/// <returns>The imported sig or <c>null</c> if input is invalid</returns>
		public MethodSig? ImportOrNull(MethodSig? sig) {
			if (sig is null)
				return null;
			if (!recursionCounter.Increment())
				return null;
			try {
				var result = ImportOrNull(new MethodSig(sig.GetCallingConvention()), sig);
				return result;
			}
			finally {
				recursionCounter.Decrement();
			}
		}

		T ImportOrNull<T>(T sig, T old) where T : MethodBaseSig {
			sig.RetType = ImportOrNull(old.RetType);
			foreach (var p in old.Params)
				sig.Params.Add(InvalidTypeSig.IfNull(ImportOrNull(p)));
			sig.GenParamCount = old.GenParamCount;
			var oldParamsAfterSentinel = old.ParamsAfterSentinel;
			if (oldParamsAfterSentinel is not null) {
				var paramsAfterSentinel = new List<TypeSig>(oldParamsAfterSentinel.Count);
				foreach (var p in oldParamsAfterSentinel)
					paramsAfterSentinel.Add(InvalidTypeSig.IfNull(ImportOrNull(p)));
				sig.ParamsAfterSentinel = paramsAfterSentinel;
			}
			// An imported invalid signature is an invalid signature
			return CallingConventionSig.CopyInvalid(sig, old);
		}

		/// <summary>
		/// Imports a <see cref="PropertySig"/>
		/// </summary>
		/// <param name="sig">The sig</param>
		/// <returns>The imported sig or <c>null</c> if input is invalid</returns>
		public PropertySig? ImportOrNull(PropertySig? sig) {
			if (sig is null)
				return null;
			if (!recursionCounter.Increment())
				return null;
			try {
				var result = ImportOrNull(new PropertySig(sig.GetCallingConvention()), sig);
				return result;
			}
			finally {
				recursionCounter.Decrement();
			}
		}

		/// <summary>
		/// Imports a <see cref="LocalSig"/>
		/// </summary>
		/// <param name="sig">The sig</param>
		/// <returns>The imported sig or <c>null</c> if input is invalid</returns>
		public LocalSig? ImportOrNull(LocalSig? sig) {
			if (sig is null)
				return null;
			if (!recursionCounter.Increment())
				return null;
			try {
				var result = CallingConventionSig.CopyInvalid(new LocalSig(sig.GetCallingConvention(), (uint)sig.Locals.Count), sig);
				foreach (var l in sig.Locals)
					result.Locals.Add(InvalidTypeSig.IfNull(ImportOrNull(l)));
				return result;
			}
			finally {
				recursionCounter.Decrement();
			}
		}

		/// <summary>
		/// Imports a <see cref="GenericInstMethodSig"/>
		/// </summary>
		/// <param name="sig">The sig</param>
		/// <returns>The imported sig or <c>null</c> if input is invalid</returns>
		public GenericInstMethodSig? ImportOrNull(GenericInstMethodSig? sig) {
			if (sig is null)
				return null;
			if (!recursionCounter.Increment())
				return null;
			try {
				var result = CallingConventionSig.CopyInvalid(new GenericInstMethodSig(sig.GetCallingConvention(), (uint)sig.GenericArguments.Count), sig);
				foreach (var l in sig.GenericArguments)
					result.GenericArguments.Add(InvalidTypeSig.IfNull(ImportOrNull(l)));
				return result;
			}
			finally {
				recursionCounter.Decrement();
			}
		}

		/// <summary>
		/// Imports a <see cref="IField"/>
		/// </summary>
		/// <param name="field">The field</param>
		/// <returns>The imported type or <c>null</c> if <paramref name="field"/> is invalid</returns>
		public IField? ImportOrNull(IField? field) {
			if (field is null)
				return null;
			if (!recursionCounter.Increment())
				return null;
			try {
				IField? result;
				MemberRef? mr;
				FieldDef? fd;

				if ((fd = field as FieldDef) is not null)
					result = ImportOrNull(fd);
				else if ((mr = field as MemberRef) is not null)
					result = TryResolveField(ImportOrNull(mr));
				else
					result = null;
				return result;
			}
			finally {
				recursionCounter.Decrement();
			}
		}

		/// <summary>
		/// Imports a <see cref="IMethod"/>
		/// </summary>
		/// <param name="method">The method</param>
		/// <returns>The imported method or <c>null</c> if <paramref name="method"/> is invalid</returns>
		public IMethod? ImportOrNull(IMethod? method) {
			if (method is null)
				return null;
			// The invalid method reference is the same object in every module
			if (method is InvalidMethodDefOrRef)
				return method;
			if (!recursionCounter.Increment())
				return null;
			try {
				IMethod? result;
				MethodDef? md;
				MethodSpec? ms;
				MemberRef? mr;

				if ((md = method as MethodDef) is not null)
					result = ImportOrNull(md);
				else if ((ms = method as MethodSpec) is not null)
					result = ImportOrNull(ms);
				else if ((mr = method as MemberRef) is not null)
					result = TryResolveMethod(ImportOrNull(mr));
				else
					result = null;
				return result;
			}
			finally {
				recursionCounter.Decrement();
			}
		}

		/// <summary>
		/// Imports a <see cref="FieldDef"/> as an <see cref="IField"/>
		/// </summary>
		/// <param name="field">The field</param>
		/// <returns>The imported type or <c>null</c> if <paramref name="field"/> is invalid</returns>
		public IField? ImportOrNull(FieldDef? field) {
			if (field is null)
				return null;
			if (TryToUseFieldDefs && field.Module == module)
				return field;
			if (!recursionCounter.Increment())
				return null;
			try {
				var mapped = mapper?.Map(field);
				if (mapped is not null)
					return mapped;

				MemberRef result = module.UpdateRowId(new MemberRefUser(module, field.Name));
				result.Class = ImportParent(field.DeclaringType);
				result.Signature = ImportMemberSignature(field.FieldSig, result.Class);
				return result;
			}
			finally {
				recursionCounter.Decrement();
			}
		}

		CallingConventionSig? ImportMemberSignature(CallingConventionSig? sig, IMemberRefParent? parent) {
			// Most signatures have no generic parameters: don't resolve the class
			if (gpContext.IsEmpty || !TypeHelper.ContainsGenericParameter(sig))
				return ImportOrNull(sig);
			var oldContext = UseSignatureContext(parent);
			try {
				return ImportOrNull(sig);
			}
			finally {
				gpContext = oldContext;
			}
		}

		IMemberRefParent? ImportParent(TypeDef? type) {
			if (type is null)
				return null;
			if (type.IsGlobalModuleType)
				return CreateGlobalTypeReference(type.Module?.GetModuleRefName(), type.Module?.Assembly);
			return ImportOrNull(type);
		}

		// The global type of another module is referenced by a ModuleRef. If it's this module, it must be the TypeDef: only
		// .NET Framework can load a ModuleRef to the module itself.
		readonly IMemberRefParent CreateGlobalTypeReference(UTF8String? moduleRefName, IAssembly? asm) =>
			IsThisModule(moduleRefName, asm) && module.GlobalType is TypeDef globalType ? globalType :
			module.UpdateRowId(new ModuleRefUser(module, moduleRefName));

		/// <summary>
		/// Imports a <see cref="MethodDef"/> as an <see cref="IMethod"/>
		/// </summary>
		/// <param name="method">The method</param>
		/// <returns>The imported method or <c>null</c> if <paramref name="method"/> is invalid</returns>
		public IMethod? ImportOrNull(MethodDef? method) {
			if (method is null)
				return null;
			if (TryToUseMethodDefs && method.Module == module)
				return method;
			if (!recursionCounter.Increment())
				return null;
			try {
				var mapped = mapper?.Map(method);
				if (mapped is not null)
					return mapped;

				var name = method.Name;
				if (MustProjectWinMD(method.Module) && WinMDHelpers.ToCLR(method.Module, method) is MemberRef clrMethod)
					name = clrMethod.Name;
				MemberRef result = module.UpdateRowId(new MemberRefUser(module, name));
				result.Class = ImportParent(method.DeclaringType);
				result.Signature = ImportMemberSignature(method.MethodSig, result.Class);
				return result;
			}
			finally {
				recursionCounter.Decrement();
			}
		}

		/// <summary>
		/// Imports a <see cref="MethodSpec"/>
		/// </summary>
		/// <param name="method">The method</param>
		/// <returns>The imported method or <c>null</c> if <paramref name="method"/> is invalid</returns>
		public MethodSpec? ImportOrNull(MethodSpec? method) {
			if (method is null)
				return null;
			if (!recursionCounter.Increment())
				return null;
			try {
				// An ImportMapper can return any IMethod, eg. a MethodSpec, which can't be the generic method of a MethodSpec
				// A MethodSpec without a valid method can't be imported
				MethodSpec? result = null;
				if (ImportOrNull(method.Method) is IMethodDefOrRef genericMethod && !genericMethod.IsInvalid()) {
					result = module.UpdateRowId(new MethodSpecUser(genericMethod));
					result.GenericInstMethodSig = ImportOrNull(method.GenericInstMethodSig);
				}
				return result;
			}
			finally {
				recursionCounter.Decrement();
			}
		}

		/// <summary>
		/// Imports a <see cref="MemberRef"/>
		/// </summary>
		/// <param name="memberRef">The member ref</param>
		/// <returns>The imported member ref or <c>null</c> if <paramref name="memberRef"/> is invalid</returns>
		public MemberRef? ImportOrNull(MemberRef? memberRef) {
			if (memberRef is null)
				return null;
			if (!recursionCounter.Increment())
				return null;
			try {
				var mapped = mapper?.Map(memberRef);
				if (mapped is not null)
					return mapped;

				var name = memberRef.Name;
				if (MustProjectWinMD(memberRef.Module) && WinMDHelpers.ToCLR(memberRef.Module, memberRef) is MemberRef clrMemberRef)
					name = clrMemberRef.Name;
				MemberRef? result = module.UpdateRowId(new MemberRefUser(module, name));
				result.Class = ImportOrNull(memberRef.Class);
				result.Signature = ImportMemberSignature(memberRef.Signature, result.Class);
				// A reference without a valid class can't be imported
				if (result.Class.IsInvalid())
					result = null;
				return result;
			}
			finally {
				recursionCounter.Decrement();
			}
		}

		IMemberRefParent? ImportOrNull(IMemberRefParent? parent) {
			if (parent is ITypeDefOrRef tdr) {
				return tdr is TypeDef td ? ImportParent(td) : ImportOrNull(tdr);
			}

			if (parent is ModuleRef modRef)
				return CreateGlobalTypeReference(modRef.Name, modRef.DefinitionAssembly);

			if (parent is MethodDef method) {
				// The parent can only be a method of this module. Else the parent is the method's class, like any other reference
				// to a method of another module: the runtime then finds the method by its name and signature.
				var dt = method.DeclaringType;
				return dt is not null && dt.Module == module ? method : ImportParent(dt);
			}

			return null;
		}

		// The methods below never return null if the input isn't null: they throw if the import fails.
		// dnlib itself must call the OrNull methods.

		/// <summary>
		/// Imports a <see cref="Type"/> as a <see cref="ITypeDefOrRef"/>.
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type. It's <c>null</c> only if <paramref name="type"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(type))]
		public ITypeDefOrRef? Import(Type? type) =>
			type is null ? null : ImportOrNull(type) ?? throw new ImportException($"Could not import: {type}");

		/// <summary>
		/// Imports a <see cref="Type"/> as a <see cref="ITypeDefOrRef"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <param name="requiredModifiers">A list of all required modifiers or <c>null</c></param>
		/// <param name="optionalModifiers">A list of all optional modifiers or <c>null</c></param>
		/// <returns>The imported type. It's <c>null</c> only if <paramref name="type"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(type))]
		public ITypeDefOrRef? Import(Type? type, IList<Type>? requiredModifiers, IList<Type>? optionalModifiers) =>
			type is null ? null : ImportOrNull(type, requiredModifiers, optionalModifiers) ?? throw new ImportException($"Could not import: {type}");

		/// <summary>
		/// Imports a <see cref="Type"/> as a <see cref="TypeSig"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type. It's <c>null</c> only if <paramref name="type"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportAsTypeSigOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(type))]
		public TypeSig? ImportAsTypeSig(Type? type) =>
			type is null ? null : ImportAsTypeSigOrNull(type) ?? throw new ImportException($"Could not import: {type}");

		/// <summary>
		/// Imports a <see cref="Type"/> as a <see cref="ITypeDefOrRef"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <param name="requiredModifiers">A list of all required modifiers or <c>null</c></param>
		/// <param name="optionalModifiers">A list of all optional modifiers or <c>null</c></param>
		/// <returns>The imported type. It's <c>null</c> only if <paramref name="type"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportAsTypeSigOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(type))]
		public TypeSig? ImportAsTypeSig(Type? type, IList<Type>? requiredModifiers, IList<Type>? optionalModifiers) =>
			type is null ? null : ImportAsTypeSigOrNull(type, requiredModifiers, optionalModifiers) ?? throw new ImportException($"Could not import: {type}");

		/// <summary>
		/// Imports a <see cref="MethodBase"/> as a <see cref="IMethod"/>. This will be either
		/// a <see cref="MemberRef"/> or a <see cref="MethodSpec"/>.
		/// <para>
		/// Before .NET 8 (and in .NET Framework and Mono), reflection doesn't have the custom modifiers of an element type or a
		/// generic argument, eg. of <c>const char*</c> in a C++/CLI method. If the signature has one, the runtime doesn't find
		/// the method. Import the method from a <see cref="ModuleDef"/> instead.
		/// </para>
		/// </summary>
		/// <param name="methodBase">The method</param>
		/// <returns>The imported method. It's <c>null</c> only if <paramref name="methodBase"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(methodBase))]
		public IMethod? Import(MethodBase? methodBase) =>
			methodBase is null ? null : ImportOrNull(methodBase) ?? throw new ImportException($"Could not import: {methodBase}");

		/// <summary>
		/// Imports a <see cref="FieldInfo"/> as a <see cref="MemberRef"/>
		/// <para>
		/// Before .NET 8 (and in .NET Framework and Mono), reflection doesn't have the custom modifiers of an element type or a
		/// generic argument. If the signature has one, the runtime doesn't find the field. Import the field from a
		/// <see cref="ModuleDef"/> instead.
		/// </para>
		/// </summary>
		/// <param name="fieldInfo">The field</param>
		/// <returns>The imported field. It's <c>null</c> only if <paramref name="fieldInfo"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(fieldInfo))]
		public IField? Import(FieldInfo? fieldInfo) =>
			fieldInfo is null ? null : ImportOrNull(fieldInfo) ?? throw new ImportException($"Could not import: {fieldInfo}");

		/// <summary>
		/// Imports a <see cref="IType"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type. It's <c>null</c> only if <paramref name="type"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(type))]
		public IType? Import(IType? type) =>
			type is null ? null : ImportOrNull(type) ?? throw new ImportException($"Could not import: {type}");

		/// <summary>
		/// Imports a <see cref="TypeDef"/> as a <see cref="TypeRef"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type. It's <c>null</c> only if <paramref name="type"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(type))]
		public ITypeDefOrRef? Import(TypeDef? type) =>
			type is null ? null : ImportOrNull(type) ?? throw new ImportException($"Could not import: {type}");

		/// <summary>
		/// Imports a <see cref="TypeRef"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type. It's <c>null</c> only if <paramref name="type"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(type))]
		public ITypeDefOrRef? Import(TypeRef? type) =>
			type is null ? null : ImportOrNull(type) ?? throw new ImportException($"Could not import: {type}");

		/// <summary>
		/// Imports a <see cref="TypeSpec"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type. It's <c>null</c> only if <paramref name="type"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(type))]
		public TypeSpec? Import(TypeSpec? type) =>
			type is null ? null : ImportOrNull(type) ?? throw new ImportException($"Could not import: {type}");

		/// <summary>
		/// Imports a <see cref="TypeSig"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type. It's <c>null</c> only if <paramref name="type"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(type))]
		public TypeSig? Import(TypeSig? type) =>
			type is null ? null : ImportOrNull(type) ?? throw new ImportException($"Could not import: {type}");

#pragma warning disable RS0030 // Doc references to the throwing Import(MethodBase)/ImportAsOperand(MethodBase)
		/// <summary>
		/// Imports a <see cref="Type"/> used as an instruction operand (eg. <c>newarr</c>, <c>castclass</c>, catch type),
		/// see <see cref="ImportAsOperand(MethodBase)"/>.
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type. It's <c>null</c> only if <paramref name="type"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportAsOperandOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(type))]
		public ITypeDefOrRef? ImportAsOperand(Type? type) =>
			type is null ? null : ImportAsOperandOrNull(type) ?? throw new ImportException($"Could not import: {type}");

		/// <summary>
		/// Imports a <see cref="MethodBase"/> used as an instruction operand (eg. <c>call</c>, <c>newobj</c>, <c>ldftn</c>).
		/// <para>
		/// Reflection returns the same <see cref="Type"/> for a generic type definition (eg. <c>My&lt;&gt;</c>) and
		/// for the generic type instantiated with its own generic parameters (eg. <c>My&lt;T&gt;</c> inside <c>My&lt;T&gt;</c>).
		/// <see cref="Import(MethodBase)"/> imports it as the generic type definition, but an instruction operand can't
		/// reference a member of an uninstantiated generic type, so this method imports all generic type definitions
		/// as generic instance types instantiated with their own generic parameters, eg. <c>My`1&lt;!0&gt;</c>.
		/// </para>
		/// <para>
		/// <c>ldtoken</c> is the only instruction that can reference both of them (eg. <c>typeof(My&lt;&gt;)</c> and
		/// <c>typeof(My&lt;T&gt;)</c>). This method returns the generic instance type which is the most common one. Use
		/// <see cref="Import(MethodBase)"/> if it's the generic type definition.
		/// </para>
		/// </summary>
		/// <param name="methodBase">The method</param>
		/// <returns>The imported method. It's <c>null</c> only if <paramref name="methodBase"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportAsOperandOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(methodBase))]
		public IMethod? ImportAsOperand(MethodBase? methodBase) =>
			methodBase is null ? null : ImportAsOperandOrNull(methodBase) ?? throw new ImportException($"Could not import: {methodBase}");

		/// <summary>
		/// Imports a <see cref="FieldInfo"/> used as an instruction operand (eg. <c>ldfld</c>, <c>stsfld</c>),
		/// see <see cref="ImportAsOperand(MethodBase)"/>.
		/// </summary>
		/// <param name="fieldInfo">The field</param>
		/// <returns>The imported field. It's <c>null</c> only if <paramref name="fieldInfo"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportAsOperandOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(fieldInfo))]
		public IField? ImportAsOperand(FieldInfo? fieldInfo) =>
			fieldInfo is null ? null : ImportAsOperandOrNull(fieldInfo) ?? throw new ImportException($"Could not import: {fieldInfo}");
#pragma warning restore RS0030

		/// <summary>
		/// Imports a <see cref="ITypeDefOrRef"/>
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>The imported type. It's <c>null</c> only if <paramref name="type"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(type))]
		public ITypeDefOrRef? Import(ITypeDefOrRef? type) =>
			type is null ? null : ImportOrNull(type) ?? throw new ImportException($"Could not import: {type}");

		/// <summary>
		/// Imports a <see cref="CallingConventionSig"/>
		/// </summary>
		/// <param name="sig">The sig</param>
		/// <returns>The imported signature. It's <c>null</c> only if <paramref name="sig"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(sig))]
		public CallingConventionSig? Import(CallingConventionSig? sig) =>
			sig is null ? null : ImportOrNull(sig) ?? throw new ImportException($"Could not import: {sig}");

		/// <summary>
		/// Imports a <see cref="FieldSig"/>
		/// </summary>
		/// <param name="sig">The sig</param>
		/// <returns>The imported signature. It's <c>null</c> only if <paramref name="sig"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(sig))]
		public FieldSig? Import(FieldSig? sig) =>
			sig is null ? null : ImportOrNull(sig) ?? throw new ImportException($"Could not import: {sig}");

		/// <summary>
		/// Imports a <see cref="MethodSig"/>
		/// </summary>
		/// <param name="sig">The sig</param>
		/// <returns>The imported signature. It's <c>null</c> only if <paramref name="sig"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(sig))]
		public MethodSig? Import(MethodSig? sig) =>
			sig is null ? null : ImportOrNull(sig) ?? throw new ImportException($"Could not import: {sig}");

		/// <summary>
		/// Imports a <see cref="PropertySig"/>
		/// </summary>
		/// <param name="sig">The sig</param>
		/// <returns>The imported signature. It's <c>null</c> only if <paramref name="sig"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(sig))]
		public PropertySig? Import(PropertySig? sig) =>
			sig is null ? null : ImportOrNull(sig) ?? throw new ImportException($"Could not import: {sig}");

		/// <summary>
		/// Imports a <see cref="LocalSig"/>
		/// </summary>
		/// <param name="sig">The sig</param>
		/// <returns>The imported signature. It's <c>null</c> only if <paramref name="sig"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(sig))]
		public LocalSig? Import(LocalSig? sig) =>
			sig is null ? null : ImportOrNull(sig) ?? throw new ImportException($"Could not import: {sig}");

		/// <summary>
		/// Imports a <see cref="GenericInstMethodSig"/>
		/// </summary>
		/// <param name="sig">The sig</param>
		/// <returns>The imported signature. It's <c>null</c> only if <paramref name="sig"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(sig))]
		public GenericInstMethodSig? Import(GenericInstMethodSig? sig) =>
			sig is null ? null : ImportOrNull(sig) ?? throw new ImportException($"Could not import: {sig}");

		/// <summary>
		/// Imports a <see cref="IField"/>
		/// </summary>
		/// <param name="field">The field</param>
		/// <returns>The imported field. It's <c>null</c> only if <paramref name="field"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(field))]
		public IField? Import(IField? field) =>
			field is null ? null : ImportOrNull(field) ?? throw new ImportException($"Could not import: {field}");

		/// <summary>
		/// Imports a <see cref="IMethod"/>
		/// </summary>
		/// <param name="method">The method</param>
		/// <returns>The imported method. It's <c>null</c> only if <paramref name="method"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(method))]
		public IMethod? Import(IMethod? method) =>
			method is null ? null : ImportOrNull(method) ?? throw new ImportException($"Could not import: {method}");

		/// <summary>
		/// Imports a <see cref="FieldDef"/> as an <see cref="IField"/>
		/// </summary>
		/// <param name="field">The field</param>
		/// <returns>The imported field. It's <c>null</c> only if <paramref name="field"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(field))]
		public IField? Import(FieldDef? field) =>
			field is null ? null : ImportOrNull(field) ?? throw new ImportException($"Could not import: {field}");

		/// <summary>
		/// Imports a <see cref="MethodDef"/> as an <see cref="IMethod"/>
		/// </summary>
		/// <param name="method">The method</param>
		/// <returns>The imported method. It's <c>null</c> only if <paramref name="method"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(method))]
		public IMethod? Import(MethodDef? method) =>
			method is null ? null : ImportOrNull(method) ?? throw new ImportException($"Could not import: {method}");

		/// <summary>
		/// Imports a <see cref="MethodSpec"/>
		/// </summary>
		/// <param name="method">The method</param>
		/// <returns>The imported method. It's <c>null</c> only if <paramref name="method"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(method))]
		public MethodSpec? Import(MethodSpec? method) =>
			method is null ? null : ImportOrNull(method) ?? throw new ImportException($"Could not import: {method}");

		/// <summary>
		/// Imports a <see cref="MemberRef"/>
		/// </summary>
		/// <param name="memberRef">The member ref</param>
		/// <returns>The imported member reference. It's <c>null</c> only if <paramref name="memberRef"/> is <c>null</c>.</returns>
		/// <exception cref="ImportException">It couldn't be imported. <c>ImportOrNull()</c> returns <c>null</c> instead of throwing.</exception>
		[return: NotNullIfNotNull(nameof(memberRef))]
		public MemberRef? Import(MemberRef? memberRef) =>
			memberRef is null ? null : ImportOrNull(memberRef) ?? throw new ImportException($"Could not import: {memberRef}");
	}

	/// <summary>
	/// Thrown by the <see cref="Importer"/>'s <c>Import()</c> methods if something couldn't be imported.
	/// The <c>ImportOrNull()</c> methods return <c>null</c> instead of throwing.
	/// </summary>
	public class ImportException : Exception {
		/// <summary>
		/// Default constructor
		/// </summary>
		public ImportException() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="message">Exception message</param>
		public ImportException(string message)
			: base(message) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="message">Exception message</param>
		/// <param name="innerException">Inner exception or <c>null</c> if none</param>
		public ImportException(string message, Exception? innerException)
			: base(message, innerException) {
		}
	}
}
