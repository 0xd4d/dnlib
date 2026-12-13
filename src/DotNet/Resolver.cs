// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;

namespace dnlib.DotNet {
	/// <summary>
	/// Resolves types, methods, fields
	/// </summary>
	public sealed class Resolver : IResolver {
		readonly IAssemblyResolver assemblyResolver;

		/// <summary>
		/// <c>true</c> to project WinMD types to CLR types, eg. <c>Windows.UI.Xaml.Interop.TypeName</c>
		/// gets converted to <c>System.Type</c> before trying to resolve the type. This is enabled
		/// by default.
		/// </summary>
		public bool ProjectWinMDRefs { get; set; } = true;

		/// <summary>
		/// <c>true</c> if a <see cref="TypeRef"/> can be resolved to a module's global type (<c>&lt;Module&gt;</c>) or a type
		/// nested in it. It's also used by <see cref="ExportedType.Resolve()"/> if this is the module's resolver. The
		/// default is <c>false</c>, like the CLR, which usually doesn't find them. The CLR finds them in two cases, and
		/// dnlib then needs this option:
		/// <list type="bullet">
		/// <item>A ReadyToRun image in .NET (eg. <c>System.Private.CoreLib</c>): a <see cref="TypeRef"/> whose scope is an
		/// <see cref="AssemblyRef"/>, the module itself or <c>null</c> resolves to the global type, and a type nested in
		/// such a <see cref="TypeRef"/> to a type nested in the global type.</item>
		/// <item>.NET Framework, if the manifest has an <see cref="ExportedType"/> row of the global type of another module
		/// of the assembly: a <see cref="TypeRef"/> to the assembly resolves to that module's global type.</item>
		/// </list>
		/// dnlib doesn't know whether a module is a ReadyToRun image, and if it's <c>true</c>, it also resolves a
		/// <see cref="TypeRef"/> whose scope is a <see cref="ModuleRef"/>, which the CLR never does. Use a
		/// <see cref="SigComparer"/> with <see cref="SigComparerOptions.TypeRefCanReferenceGlobalType"/> to compare
		/// such a <see cref="TypeRef"/> with the type that it resolves to.
		/// </summary>
		public bool TypeRefCanReferenceGlobalType { get; set; }

		// true if the module's resolver resolves a reference to the global type or a type nested in it
		internal static bool CanReferenceGlobalType(ModuleDef module) =>
			module.Context.Resolver is Resolver { TypeRefCanReferenceGlobalType: true };

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="assemblyResolver">The assembly resolver</param>
		public Resolver(IAssemblyResolver assemblyResolver) =>
			this.assemblyResolver = assemblyResolver ?? throw new ArgumentNullException(nameof(assemblyResolver));

		/// <inheritdoc/>
		public TypeDef? Resolve(TypeRef? typeRef, ModuleDef? sourceModule) {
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
				return asm.Find(typeRef, TypeRefCanReferenceGlobalType, out var forwarder) ?? ResolveExportedType(asm.Modules, typeRef, sourceModule, forwarder);
			}

			if (nonNestedResolutionScope is ModuleDef moduleDef)
				return moduleDef.Find(typeRef, TypeRefCanReferenceGlobalType) ?? ResolveExportedType(new ModuleDef[] { moduleDef }, typeRef, sourceModule);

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
			for (int i = 0; i < 30; i++) {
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

				var asmResolver = etModule!.Context.AssemblyResolver;
				var etAsm = asmResolver.Resolve(exportedType.DefinitionAssembly, sourceModule ?? typeRef.Module);
				if (etAsm is null)
					return null;

				var td = etAsm.Find(typeRef, TypeRefCanReferenceGlobalType, out forwarder);
				if (td is not null)
					return td;

				modules = etAsm.Modules;
			}

			return null;
		}

		static ExportedType? FindExportedType(IList<ModuleDef> modules, TypeRef? typeRef, out ModuleDef? module) {
			module = null;
			if (typeRef is null)
				return null;
			int count = modules.Count;
			for (int i = 0; i < count; i++) {
				var mod = modules[i];
				if (mod is null)
					continue;
				// If more than one row has the name, the CLR uses the last one (its type hash table returns the newest entry)
				var exportedTypes = mod.ExportedTypes;
				for (int j = exportedTypes.Count - 1; j >= 0; j--) {
					var exportedType = exportedTypes[j];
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
				// the constructors that only the runtime has. Pointers and byrefs have no members.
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
