// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;

namespace dnlib.DotNet {
	/// <summary>
	/// Resolves types, methods, fields
	/// </summary>
	public sealed class Resolver : IResolver {
		readonly IAssemblyResolver assemblyResolver;

		/// <inheritdoc/>
		public bool ProjectWinMDRefs { get; set; } = true;

		/// <inheritdoc/>
		public bool TypeRefCanReferenceGlobalType { get; set; }

		// true if the module's resolver resolves a reference to the global type or a type nested in it
		internal static bool CanReferenceGlobalType(ModuleDef module) =>
			module.Context.Resolver.TypeRefCanReferenceGlobalType;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="assemblyResolver">The assembly resolver</param>
		public Resolver(IAssemblyResolver assemblyResolver) =>
			this.assemblyResolver = assemblyResolver ?? throw new ArgumentNullException(nameof(assemblyResolver));

		/// <inheritdoc/>
		public TypeDef? Resolve(TypeRef? typeRef, ModuleDef? sourceModule) =>
			ResolveNestedTypeLikeMono(typeRef, sourceModule) ?? ResolveTypeRef(typeRef, sourceModule);

		// Mono ignores the namespace of a reference to a nested type, the first type with the name is used
		// (mono_class_from_typeref_checked())
		TypeDef? ResolveNestedTypeLikeMono(TypeRef? typeRef, ModuleDef? sourceModule) {
			if (typeRef is not { Module: ModuleDefMD { IsReadLikeMono: true }, ResolutionScope: TypeRef })
				return null;
			// The enclosing types can also have another namespace. A chain that is too long isn't resolved.
			var names = new Stack<UTF8String?>();
			while (typeRef.ResolutionScope is TypeRef enclosingRef) {
				if (names.Count >= RecursionCounter.MAX_RECURSION_COUNT)
					return null;
				names.Push(typeRef.Name);
				typeRef = enclosingRef;
			}
			var type = ResolveTypeRef(typeRef, sourceModule);
			while (type is not null && names.Count > 0) {
				var name = names.Pop();
				type = type.NestedTypes.FirstOrDefault(a => UTF8String.Equals(a.Name, name));
			}
			return type;
		}

		TypeDef? ResolveTypeRef(TypeRef? typeRef, ModuleDef? sourceModule) {
			if (typeRef is null)
				return null;

			if (ProjectWinMDRefs)
				typeRef = WinMDHelpers.ToCLR(typeRef.Module ?? sourceModule, typeRef) ?? typeRef;

			var nonNestedTypeRef = TypeRef.GetNonNestedTypeRef(typeRef);
			if (nonNestedTypeRef is null)
				return null;

			var nonNestedResolutionScope = nonNestedTypeRef.ResolutionScope;
			var nonNestedModule = nonNestedTypeRef.Module;
			if (nonNestedResolutionScope is AssemblyRef asmRef) {
				var asm = assemblyResolver.Resolve(asmRef, sourceModule ?? nonNestedModule);
				if (asm is null)
					return null;
				var type = asm.Find(typeRef, TypeRefCanReferenceGlobalType, out var forwarder) ?? ResolveExportedType(asm.Modules, typeRef, sourceModule, forwarder);
				return ProjectWinMDRefs ? WinMDHelpers.GetImplementationType(type) : type;
			}

			if (nonNestedResolutionScope is ModuleDef moduleDef) {
				// The CLR finds the manifest's ExportedType rows before its types, like without a scope
				if (moduleDef.Assembly?.ManifestModule == moduleDef)
					return ResolveNoScope(typeRef, moduleDef, sourceModule);
				return moduleDef.Find(typeRef, TypeRefCanReferenceGlobalType) ?? ResolveExportedType(new ModuleDef[] { moduleDef }, typeRef, sourceModule);
			}

			if (nonNestedResolutionScope is ModuleRef moduleRef) {
				if (nonNestedModule is null)
					return null;
				if (new SigComparer().Equals(moduleRef, nonNestedModule))
					return nonNestedModule.Find(typeRef, TypeRefCanReferenceGlobalType) ??
						ResolveExportedType(new ModuleDef[] { nonNestedModule }, typeRef, sourceModule);
				var nonNestedAssembly = nonNestedModule.Assembly;
				if (nonNestedAssembly is null)
					return null;
				var resolvedModule = nonNestedAssembly.FindModule(moduleRef);
				return resolvedModule is null ? null : resolvedModule.Find(typeRef, TypeRefCanReferenceGlobalType) ??
						ResolveExportedType(new ModuleDef[] { resolvedModule }, typeRef, sourceModule);
			}

			if (nonNestedResolutionScope is null) {
				// ECMA II.22.38 states that in this case we should check ExportedTypes only.
				// The CLR however checks both TypeDefs and ExportedTypes, with the manifest's ExportedType rows
				// taking precedence (see AssemblyDef.TryFindExportedTypeInFile()).
				// The CLR searches the whole assembly (all modules' TypeDefs and the manifest's ExportedTypes).
				// We check all modules' ExportedTypes, but only the manifest module should have any.
				if (nonNestedModule is null)
					return null;
				// The CLR ignores the enclosing types of a nested TypeRef if the outermost one has no scope: it looks for
				// a non-nested type with the nested TypeRef's namespace and name. If there's no such type, the nested
				// type is used (the CLR doesn't find a type then).
				if (!ReferenceEquals(typeRef, nonNestedTypeRef)) {
					var nonNested = ResolveNoScope(new TypeRefUser(nonNestedModule, typeRef.Namespace, typeRef.Name), nonNestedModule, sourceModule);
					if (nonNested is not null)
						return nonNested;
				}
				return ResolveNoScope(typeRef, nonNestedModule, sourceModule);
			}

			return null;
		}

		TypeDef? ResolveNoScope(TypeRef typeRef, ModuleDef nonNestedModule, ModuleDef? sourceModule) {
			var nonNestedAssembly = nonNestedModule.Assembly;
			if (nonNestedAssembly is null)
				return nonNestedModule.Find(typeRef, TypeRefCanReferenceGlobalType) ?? ResolveExportedType(new ModuleDef[] { nonNestedModule }, typeRef, sourceModule);
			// The assembly's ExportedType rows are found before its types (see AssemblyDef.TryFindExportedTypeInFile())
			return nonNestedAssembly.Find(typeRef, TypeRefCanReferenceGlobalType, out var forwarder) ?? ResolveExportedType(nonNestedAssembly.Modules, typeRef, sourceModule, forwarder);
		}

		// forwarder: the ExportedType row of the type that AssemblyDef.Find() found (or null)
		TypeDef? ResolveExportedType(IList<ModuleDef> modules, TypeRef typeRef, ModuleDef? sourceModule, ExportedType? forwarder = null) {
			var cycle = new ForwarderCycleDetector();
			for (int i = 0; i < ForwarderCycleDetector.MaxForwarders; i++) {
				ExportedType? exportedType;
				ModuleDef? etModule;
				if (forwarder?.Module is ModuleDef forwarderModule) {
					exportedType = forwarder;
					etModule = forwarderModule;
				}
				else
					exportedType = FindExportedType(modules, typeRef, out etModule);
				forwarder = null;
				if (exportedType is null)
					return null;
				// The type is in another file of the same assembly. If that file isn't loaded (eg. the assembly was loaded from
				// memory), only another copy of the assembly can have the type.
				if (AssemblyDef.GetImplementation(exportedType) is FileDef file && etModule!.Assembly is AssemblyDef ownAssembly && ownAssembly.IsModuleOfFileLoaded(file))
					return ownAssembly.FindTypeInFile(exportedType, file, typeRef, TypeRefCanReferenceGlobalType);

				var asmResolver = etModule!.Context.AssemblyResolver;
				var etAsmRef = exportedType.DefinitionAssembly;
				var source = sourceModule ?? typeRef.Module;
				if (cycle.IsCycle(etAsmRef, asmResolver, source))
					return null;
				var etAsm = asmResolver.Resolve(etAsmRef, source);
				if (etAsm is null)
					return null;

				var td = etAsm.Find(typeRef, TypeRefCanReferenceGlobalType, out forwarder);
				if (td is not null)
					return td;

				modules = etAsm.Modules;
			}

			return null;
		}

		// Finds the row of a type. If a nested type has no row, it's the forwarder of its outermost enclosing type: all its
		// nested types are in the same assembly. Compilers write a row for every nested type (except private ones), but other
		// tools don't. .NET Framework and .NET find such a type if it's a name in a string (Type.GetType(), a custom
		// attribute), Mono also if it's a TypeRef.
		internal static ExportedType? FindExportedType(IList<ModuleDef> modules, TypeRef typeRef, out ModuleDef? module) {
			var exportedType = FindExportedTypeRow(modules, typeRef, out module);
			if (exportedType is not null)
				return exportedType;
			var nonNestedTypeRef = TypeRef.GetNonNestedTypeRef(typeRef);
			if (nonNestedTypeRef is null || ReferenceEquals(nonNestedTypeRef, typeRef))
				return null;
			exportedType = FindExportedTypeRow(modules, nonNestedTypeRef, out module);
			// The types of this assembly's files have already been searched
			return exportedType?.Implementation is AssemblyRef ? exportedType : null;
		}

		internal static ExportedType? FindExportedTypeRow(IList<ModuleDef> modules, TypeRef typeRef, out ModuleDef? module) {
			module = null;
			var name = ExportedType.GetRowName(typeRef);
			int count = modules.Count;
			for (int i = 0; i < count; i++) {
				var mod = modules[i];
				if (mod is null)
					continue;
				// If more than one row has the name, the CLR uses the last one (its type hash table returns the newest entry)
				var exportedTypes = mod.ExportedTypes;
				int index = exportedTypes.Count;
				while (ExportedType.FindPreviousRow(exportedTypes, ref index, name) is ExportedType exportedType) {
					if (new SigComparer(SigComparerOptions.DontCompareTypeScope).Equals(exportedType, typeRef)) {
						module = mod;
						return exportedType;
					}
				}
			}
			return null;
		}

		/// <inheritdoc/>
		public IMemberForwarded? Resolve(MemberRef? memberRef) {
			if (memberRef is null)
				return null;
			if (ProjectWinMDRefs)
				memberRef = WinMDHelpers.ToCLR(memberRef.Module, memberRef) ?? memberRef;
			var parent = memberRef.Class;
			if (parent is MethodDef method)
				return method;
			return GetDeclaringType(memberRef, parent)?.Resolve(memberRef);
		}

		TypeDef? GetDeclaringType(MemberRef? memberRef, IMemberRefParent? parent) {
			if (memberRef is null || parent is null)
				return null;

			if (parent is TypeSpec ts) {
				// The ScopeType of an array, a pointer or a byref is its element type, but the CLR looks for the member in
				// the type itself: an array's methods are System.Array's (and its base types'), plus Get/Set/Address and
				// the constructors that only the runtime has. Pointers and function pointers have the members of
				// System.UIntPtr (TypeDesc::GetMethodTable()). Byrefs have no members.
				switch (ts.TypeSig.RemovePinnedAndModifiers()) {
				case TypeDefOrRefSig:
				case GenericInstSig:
					parent = ts.ScopeType;
					break;
				case ArraySigBase:
					var module = memberRef.Module;
					if (module is null)
						return null;
					parent = module.CorLibTypes.GetTypeRef("System", "Array");
					break;
				case PtrSig:
				case FnPtrSig:
					if (memberRef.Module is not ModuleDef ownerModule)
						return null;
					parent = ownerModule.CorLibTypes.UIntPtr.TypeDefOrRef;
					break;
				default:
					return null;
				}
			}

			if (parent is TypeDef declaringTypeDef)
				return declaringTypeDef;

			if (parent is TypeRef declaringTypeRef)
				return Resolve(declaringTypeRef, memberRef.Module);

			// A module ref is used to reference the global type of a module in the same
			// assembly as the current module.
			if (parent is ModuleRef moduleRef) {
				var module = memberRef.Module;
				if (module is null)
					return null;
				TypeDef? globalType = null;
				if (new SigComparer().Equals(module, moduleRef))
					globalType = module.GlobalType;
				var modAsm = module.Assembly;
				if (globalType is null && modAsm is not null) {
					var moduleDef = modAsm.FindModule(moduleRef);
					if (moduleDef is not null)
						globalType = moduleDef.GlobalType;
				}
				return globalType;
			}

			if (parent is MethodDef method)
				return method.DeclaringType;

			return null;
		}
	}
}
