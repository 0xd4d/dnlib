// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using dnlib.DotNet.Writer;

namespace dnlib.DotNet.Pdb.WindowsPdb {
	/// <summary>
	/// The imports of one or more methods, converted to the strings of a Windows PDB
	/// </summary>
	sealed class WindowsPdbImports {
		/// <summary>The strings, see <see cref="PdbScope.Namespaces"/></summary>
		public readonly List<string> Strings = [];
		/// <summary>C#: the number of strings of each import scope</summary>
		public readonly List<ushort> Groups = [];
		/// <summary>The method that has the strings or <c>null</c> if no method has them yet. The other methods refer to it.</summary>
		public MethodDef? Method;
		/// <summary>C#: the aliases of the assembly references of the project</summary>
		public AssemblyAliases Aliases;

		public WindowsPdbImports(AssemblyAliases aliases) => Aliases = aliases;
	}

	/// <summary>
	/// C#: the aliases of the assembly references (/reference:alias=file) of a project. There's only one project unless
	/// assemblies were merged.
	/// </summary>
	sealed class AssemblyAliases {
		public readonly List<PdbAliasAssemblyReference> References = [];
		/// <summary>The string of each reference</summary>
		public readonly List<string> Strings = [];
		/// <summary>The method that has the strings or <c>null</c> if no method has them yet. The other methods refer to it.</summary>
		public MethodDef? Method;
	}

	/// <summary>
	/// Converts the import scopes of a portable PDB (<see cref="PdbImportScope"/>) to the strings that a Windows PDB has.
	/// It creates the same strings as Microsoft's Pdb2Pdb (PdbConverterPortableToWindows) and Roslyn (PdbWriter.TryEncodeImport).
	/// </summary>
	sealed class ImportScopeConverter : IFullNameFactoryHelper {
		readonly ModuleDef module;
		readonly Action<string, object?[]> error;
		readonly Action<string, object?[]> warning;
		// Problems with VB imports, see WindowsPdbWriter
		readonly Action<string, object?[]> vbError;
		// The key is the import scope, and the VB namespaces of the project and the method or an empty string if it's C#
		readonly Dictionary<PdbImportScope, Dictionary<string, WindowsPdbImports>> scopeToImports = [];
		// Different scopes can have the same strings
		readonly Dictionary<string, WindowsPdbImports> stringsToImports = new(StringComparer.Ordinal);
		// A Windows PDB has the strings of all parent scopes in each method that doesn't have the same imports as another method.
		// A small invalid file with many nested scopes could otherwise use many GBs. The size is the number of chars of all
		// strings that were created, also of those that can't be written.
		internal long MaxTotalSize { get; set; } = 256 * 1024 * 1024;
		long totalSize;
		bool reportedTotalSize;
		// The key is all strings of the aliases
		readonly Dictionary<string, AssemblyAliases> stringsToAliases = new(StringComparer.Ordinal);
		readonly AssemblyAliases noAliases = new();
		readonly Dictionary<PdbImportScope, AssemblyAliases> projectToAliases = [];
		// The first aliases that were found
		AssemblyAliases? defaultAliases;
		// The aliases of another project that the current import scope needs
		readonly List<PdbAliasAssemblyReference> otherReferences = [];

		public ImportScopeConverter(ModuleDef module, Action<string, object?[]> error, Action<string, object?[]> warning, Action<string, object?[]> vbError) {
			this.module = module;
			this.error = error;
			this.warning = warning;
			this.vbError = vbError;
		}

		// The compiler writes the assembly unless the type is in this module, also if it's the corlib
		bool IFullNameFactoryHelper.MustUseAssemblyName(IType? type) {
			if (type is TypeRef tr) {
				var scope = TypeRef.GetNonNestedTypeRef(tr)?.ResolutionScope;
				if (scope == module)
					return false;
				// A netmodule has no assembly, the type is in another module of the same assembly
				if (scope is ModuleRef && module.Assembly is null)
					return false;
			}
			return FullNameFactory.MustUseAssemblyName(module, type, allowCorlib: false);
		}

		void Error(string message, params object?[] args) => error(message, args);
		void Warning(string message, params object?[] args) => warning(message, args);

		/// <summary>
		/// Converts the import scope of a method. Methods with the same imports get the same instance. Returns <c>null</c> if
		/// there are too many imports.
		/// </summary>
		/// <param name="method">Method</param>
		/// <param name="importScope">Its import scope</param>
		/// <param name="vbDefaultNamespace">The default namespace of the VB project, or <c>null</c> if it's not a VB method</param>
		public WindowsPdbImports? Convert(MethodDef method, PdbImportScope importScope, string? vbDefaultNamespace = null) {
			var methodNamespace = vbDefaultNamespace is not null ? GetNamespace(method) : string.Empty;
			var namespaceKey = vbDefaultNamespace is not null ? vbDefaultNamespace + "\0" + methodNamespace : string.Empty;
			if (!scopeToImports.TryGetValue(importScope, out var namespaceToImports))
				scopeToImports.Add(importScope, namespaceToImports = new(StringComparer.Ordinal));
			if (namespaceToImports.TryGetValue(namespaceKey, out var imports))
				return imports;

			imports = Create(importScope, methodNamespace, vbDefaultNamespace);
			if (imports is null) {
				if (!reportedTotalSize) {
					reportedTotalSize = true;
					Warning("Too many imports for a Windows PDB, the imports of some methods aren't written");
				}
				return null;
			}
			var key = GetKey(imports, vbDefaultNamespace is not null);
			if (stringsToImports.TryGetValue(key, out var sameImports))
				imports = sameImports;
			else
				stringsToImports.Add(key, imports);
			namespaceToImports.Add(namespaceKey, imports);
			return imports;
		}

		static string GetKey(WindowsPdbImports imports, bool isVisualBasic) {
			var sb = new StringBuilder();
			if (isVisualBasic)
				sb.Append("VB");
			foreach (var group in imports.Groups)
				sb.Append((int)group).Append(',');
			// The strings are written as zero terminated strings
			foreach (var s in imports.Strings)
				sb.Append('\0').Append(s);
			// The same alias can be another assembly in another project
			foreach (var s in imports.Aliases.Strings)
				sb.Append("\0Z").Append(s);
			// All strings of a big file can use a lot of memory, so only keep the hash. Encoding.UTF8 can't be used, different
			// unpaired surrogates would be the same char.
			var bytes = WriterUtils.GetUTF8BytesKeepUnpairedSurrogates(sb.ToString());
			return System.Convert.ToBase64String(Hasher.Hash(ChecksumAlgorithm.SHA256, new MemoryStream(bytes), bytes.Length));
		}

		static string GetNamespace(MethodDef method) {
			var type = method.DeclaringType;
			// A type can't be nested in itself, but the user could have created a loop
			for (int i = 0; i < 1000 && type?.DeclaringType is TypeDef declaringType; i++)
				type = declaringType;
			return type?.Namespace.String ?? string.Empty;
		}

		// Returns null if there are too many imports
		WindowsPdbImports? Create(PdbImportScope importScope, string methodNamespace, string? vbDefaultNamespace) {
			bool isVisualBasic = vbDefaultNamespace is not null;
			if (totalSize > MaxTotalSize)
				return null;
			totalSize += methodNamespace.Length + (vbDefaultNamespace?.Length ?? 0);

			// From the innermost scope (a namespace) to the outermost scope (the project)
			var scopes = new List<PdbImportScope>();
			var visited = new HashSet<PdbImportScope>();
			for (var scope = importScope; scope is not null; scope = scope.Parent) {
				if (!visited.Add(scope)) {
					Error("PdbImportScope has an infinite Parent loop");
					break;
				}
				scopes.Add(scope);
			}

			var declaredAliases = new HashSet<string>(StringComparer.Ordinal);
			otherReferences.Clear();
			List<PdbAliasAssemblyReference>? references = null;
			bool onlyProjectHasAliases = true;
			foreach (var scope in scopes) {
				foreach (var import in scope.Imports) {
					if (import is PdbImportAssemblyReferenceAlias { Alias: not null } declaredAlias)
						declaredAliases.Add(declaredAlias.Alias);
					// VB has no extern aliases
					else if (!isVisualBasic && import is PdbAliasAssemblyReference alias) {
						(references ??= []).Add(alias);
						onlyProjectHasAliases &= scope == scopes[scopes.Count - 1];
					}
				}
			}
			var aliases = GetAssemblyAliases(references, onlyProjectHasAliases ? scopes[scopes.Count - 1] : null);
			var result = new WindowsPdbImports(aliases);

			for (int i = 0; i < scopes.Count; i++) {
				bool isProject = i == scopes.Count - 1;
				totalSize += 16;
				if (isProject && !string.IsNullOrEmpty(vbDefaultNamespace))
					result.Strings.Add("*" + vbDefaultNamespace);

				int count = 0;
				foreach (var import in scopes[i].Imports) {
					// One method can have many imports that each search many aliases
					if (totalSize > MaxTotalSize)
						return null;
					if (import is null) {
						totalSize += 16;
						Error("PDB import is null");
						continue;
					}
					var s = isVisualBasic ? ToVisualBasicString(import, isProject) : ToCSharpString(import, declaredAliases, aliases);
					totalSize += (s?.Length ?? 0) + 16;
					if (s is null)
						continue;
					// The string isn't written if it's invalid and the group must have the correct number of strings
					if (s.IndexOf('\0') >= 0) {
						Error("Import contains a NUL char: {0}", s.Replace("\0", "\\0"));
						continue;
					}
					if (WindowsPdbWriter.IsTooLongForWindowsPdb(s, out int size)) {
						Error("Import is too long for a Windows PDB: {0} bytes in UTF-8, the maximum is {1}: {2}", size, WindowsPdbWriter.MaxNameSize, s);
						continue;
					}
					if (count == ushort.MaxValue) {
						Error("Import scope has more than 0xFFFF imports");
						break;
					}
					result.Strings.Add(s);
					count++;
				}

				if (isVisualBasic) {
					// It has no prefix and it's written even if it's the global namespace
					if (isProject)
						result.Strings.Add(methodNamespace);
				}
				// Like Roslyn and Pdb2Pdb: the C# project's scope is only written if it has imports
				else if (!isProject || count > 0)
					result.Groups.Add((ushort)count);
			}
			if (otherReferences.Count != 0) {
				if (references is not null)
					otherReferences.InsertRange(0, references);
				result.Aliases = GetAssemblyAliases(otherReferences, null);
			}
			return result;
		}

		// Each project has its own import scope with the aliases. project is null if other import scopes have aliases too.
		AssemblyAliases GetAssemblyAliases(List<PdbAliasAssemblyReference>? references, PdbImportScope? project) {
			// It could be an import scope that the user created. The other methods have the aliases that it needs.
			if (references is null)
				return defaultAliases ?? noAliases;
			if (project is not null && projectToAliases.TryGetValue(project, out var aliases))
				return aliases;
			aliases = new AssemblyAliases();
			var key = new StringBuilder();
			foreach (var reference in references) {
				var s = "Z" + reference.Alias + " " + reference.TargetAssembly?.FullName;
				aliases.References.Add(reference);
				aliases.Strings.Add(s);
				key.Append(s).Append('\0');
			}
			var keyString = key.ToString();
			if (stringsToAliases.TryGetValue(keyString, out var sameAliases))
				aliases = sameAliases;
			else {
				totalSize += keyString.Length;
				stringsToAliases.Add(keyString, aliases);
			}
			defaultAliases ??= aliases;
			if (project is not null)
				projectToAliases.Add(project, aliases);
			return aliases;
		}

		string? ToCSharpString(PdbImport import, HashSet<string> declaredAliases, AssemblyAliases aliases) {
			switch (import) {
			case PdbImportNamespace ns:
				return "U" + ns.TargetNamespace;

			case PdbAliasNamespace ns:
				return "A" + ns.Alias + " U" + ns.TargetNamespace;

			case PdbImportType type:
				return GetAssemblyQualifiedName(type.TargetType) is string name ? "T" + name : null;

			case PdbAliasType type:
				return GetAssemblyQualifiedName(type.TargetType) is string aliasedName ? "A" + type.Alias + " T" + aliasedName : null;

			case PdbImportAssemblyReferenceAlias alias:
				return "X" + alias.Alias;

			case PdbImportAssemblyNamespace ns:
				return GetAssemblyAlias(ns.TargetAssembly, declaredAliases, aliases) is string asmAlias ? "E" + ns.TargetNamespace + " " + asmAlias : null;

			case PdbAliasAssemblyNamespace ns:
				return GetAssemblyAlias(ns.TargetAssembly, declaredAliases, aliases) is string asmAlias2 ? "A" + ns.Alias + " E" + ns.TargetNamespace + " " + asmAlias2 : null;

			case PdbImportXmlNamespace ns:
				// Only VB has them, Pdb2Pdb writes the VB string too
				return "@FX:" + ns.Alias + "=" + ns.TargetNamespace;

			case PdbAliasAssemblyReference:
				// Written once, see AssemblyAliases
				return null;

			default:
				Error("Unknown import kind: {0}", import.Kind);
				return null;
			}
		}

		string? ToVisualBasicString(PdbImport import, bool isProject) {
			var prefix = isProject ? "@P" : "@F";
			switch (import) {
			case PdbImportNamespace ns:
				return prefix + ":" + ns.TargetNamespace;

			case PdbAliasNamespace ns:
				return prefix + "A:" + ns.Alias + "=" + ns.TargetNamespace;

			// The VB compiler doesn't write imports of generic types to a Windows PDB
			case PdbImportType type:
				return GetVisualBasicName(type.TargetType) is string name ? prefix + "T:" + name : null;

			case PdbAliasType type:
				return GetVisualBasicName(type.TargetType) is string aliasedName ? prefix + "A:" + type.Alias + "=" + aliasedName : null;

			case PdbImportXmlNamespace ns:
				return prefix + "X:" + ns.Alias + "=" + ns.TargetNamespace;

			default:
				vbError("VB import isn't supported by Windows PDB files: {0}", [import.Kind]);
				return null;
			}
		}

		// A removed type has no module
		bool IsRemovedType(ITypeDefOrRef? type) {
			if (!HasRemovedType(type is TypeSpec ts ? ts.TypeSig : (type as TypeDef)?.ToTypeSig(), 0))
				return false;
			Warning("An import isn't written, its type was removed from the module: {0}", type);
			return true;
		}

		static bool HasRemovedType(TypeSig? sig, int depth) {
			for (; sig is not null && depth < 100; depth++) {
				if (sig is TypeDefOrRefSig typeSig)
					return typeSig.TypeDef is { Module: null };
				if (sig is GenericInstSig genericSig) {
					foreach (var arg in genericSig.GenericArguments) {
						if (HasRemovedType(arg, depth + 1))
							return true;
					}
					sig = genericSig.GenericType;
				}
				else
					sig = sig.Next;
			}
			return false;
		}

		string? GetAssemblyQualifiedName(ITypeDefOrRef type) {
			if (IsRemovedType(type))
				return null;
			var name = type is null or InvalidTypeDefOrRef ? null : FullNameFactory.AssemblyQualifiedName(type, this);
			if (string.IsNullOrEmpty(name)) {
				Error("The type of an import is null or has no name");
				return null;
			}
			return name;
		}

		string? GetVisualBasicName(ITypeDefOrRef type) {
			if (type is TypeSpec)
				return null;
			if (type is null or InvalidTypeDefOrRef) {
				Error("The type of an import is null or has no name");
				return null;
			}
			// No assembly, and a nested type has a '.' and not a '+'
			var name = type.Name.String;
			for (int i = 0; i < 1000 && type.DeclaringType is ITypeDefOrRef declaringType; i++) {
				type = declaringType;
				name = type.Name + "." + name;
			}
			return string.IsNullOrEmpty(type.Namespace) ? name : type.Namespace + "." + name;
		}

		// An assembly reference can have more than one alias. An alias that the file declares (extern alias) is used if there's
		// one, else (a global using) the first alias.
		string? GetAssemblyAlias(AssemblyRef? assembly, HashSet<string> declaredAliases, AssemblyAliases aliases) {
			var result = FindAssemblyAlias(assembly, declaredAliases, aliases);
			if (result is null && defaultAliases is not null && defaultAliases != aliases) {
				// The user could have changed the parent scope, so it's an import scope of another project
				result = FindAssemblyAlias(assembly, declaredAliases, defaultAliases);
				if (result is not null) {
					if (aliases.References.Exists(a => a.Alias == result.Alias)) {
						Warning("An import isn't written, the alias {0} of assembly {1} is an alias of another assembly in the project", result.Alias, assembly);
						return null;
					}
					if (!otherReferences.Contains(result))
						otherReferences.Add(result);
				}
			}
			if (result is null)
				Error("Assembly {0} of an import has no alias", assembly);
			return result?.Alias;
		}

		PdbAliasAssemblyReference? FindAssemblyAlias(AssemblyRef? assembly, HashSet<string> declaredAliases, AssemblyAliases aliases) {
			PdbAliasAssemblyReference? result = null;
			totalSize += aliases.References.Count;
			foreach (var alias in aliases.References) {
				if (assembly is null || alias.TargetAssembly is null || !AssemblyNameComparer.CompareAll.Equals(assembly, alias.TargetAssembly))
					continue;
				if (declaredAliases.Contains(alias.Alias))
					return alias;
				result ??= alias;
			}
			return result;
		}
	}
}
