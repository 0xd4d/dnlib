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
	}

	/// <summary>
	/// Converts the import scopes of a portable PDB (<see cref="PdbImportScope"/>) to the strings that a Windows PDB has.
	/// It creates the same strings as Microsoft's Pdb2Pdb (PdbConverterPortableToWindows) and Roslyn (PdbWriter.TryEncodeImport).
	/// </summary>
	sealed class ImportScopeConverter : IFullNameFactoryHelper {
		readonly ModuleDef module;
		readonly Action<string, object?[]> error;
		// The default namespace of a VB project, null if it's not a VB file
		readonly string? vbDefaultNamespace;
		// The key is the import scope, and the VB namespace of the method
		readonly Dictionary<PdbImportScope, Dictionary<string, WindowsPdbImports>> scopeToImports = [];
		// Different scopes can have the same strings
		readonly Dictionary<string, WindowsPdbImports> stringsToImports = new(StringComparer.Ordinal);
		// A Windows PDB has the strings of all parent scopes in each method that doesn't have the same imports as another method.
		// A small invalid file with many nested scopes could otherwise use many GBs. The size is the number of chars of all
		// strings that were created, also of those that can't be written.
		internal long MaxTotalSize { get; set; } = 256 * 1024 * 1024;
		long totalSize;
		bool reportedTotalSize;
		// C#: the aliases of the assembly references (/reference:alias=file). The project's import scope has them.
		List<PdbAliasAssemblyReference>? assemblyAliases;

		/// <summary>
		/// <c>true</c> if it's a VB file. Only the VB compiler writes the default namespace.
		/// </summary>
		public bool IsVisualBasic => vbDefaultNamespace is not null;

		/// <summary>
		/// C#: the method that has the strings of the assembly reference aliases or <c>null</c> if no method has them yet
		/// </summary>
		public MethodDef? AssemblyAliasesMethod { get; set; }

		public ImportScopeConverter(ModuleDef module, string? vbDefaultNamespace, Action<string, object?[]> error) {
			this.module = module;
			this.vbDefaultNamespace = vbDefaultNamespace;
			this.error = error;
		}

		// The compiler writes the assembly unless the type is in this module, also if it's the corlib
		bool IFullNameFactoryHelper.MustUseAssemblyName(IType? type) {
			if (type is TypeRef tr && TypeRef.GetNonNestedTypeRef(tr)?.ResolutionScope == module)
				return false;
			return FullNameFactory.MustUseAssemblyName(module, type, allowCorlib: false);
		}

		void Error(string message, params object?[] args) => error(message, args);

		/// <summary>
		/// Gets the strings of the assembly reference aliases. Call it after <see cref="Convert"/>.
		/// </summary>
		public List<string> GetAssemblyAliasStrings() {
			var result = new List<string>();
			// VB has no extern aliases
			if (assemblyAliases is not null && !IsVisualBasic) {
				foreach (var alias in assemblyAliases)
					result.Add("Z" + alias.Alias + " " + alias.TargetAssembly?.FullName);
			}
			return result;
		}

		/// <summary>
		/// Converts the import scope of a method. Methods with the same imports get the same instance. Returns <c>null</c> if
		/// there are too many imports.
		/// </summary>
		public WindowsPdbImports? Convert(MethodDef method, PdbImportScope importScope) {
			var methodNamespace = IsVisualBasic ? GetNamespace(method) : string.Empty;
			if (!scopeToImports.TryGetValue(importScope, out var namespaceToImports))
				scopeToImports.Add(importScope, namespaceToImports = new Dictionary<string, WindowsPdbImports>(StringComparer.Ordinal));
			if (namespaceToImports.TryGetValue(methodNamespace, out var imports))
				return imports;

			imports = Create(importScope, methodNamespace);
			if (imports is null) {
				if (!reportedTotalSize) {
					reportedTotalSize = true;
					Error("Too many imports for a Windows PDB, the imports of some methods aren't written");
				}
				return null;
			}
			var key = GetKey(imports);
			if (stringsToImports.TryGetValue(key, out var sameImports))
				imports = sameImports;
			else
				stringsToImports.Add(key, imports);
			namespaceToImports.Add(methodNamespace, imports);
			return imports;
		}

		static string GetKey(WindowsPdbImports imports) {
			var sb = new StringBuilder();
			foreach (var group in imports.Groups)
				sb.Append((int)group).Append(',');
			// The strings are written as zero terminated strings
			foreach (var s in imports.Strings)
				sb.Append('\0').Append(s);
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
		WindowsPdbImports? Create(PdbImportScope importScope, string methodNamespace) {
			if (totalSize > MaxTotalSize)
				return null;
			var result = new WindowsPdbImports();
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
			bool addAssemblyAliases = assemblyAliases is null;
			assemblyAliases ??= [];
			foreach (var scope in scopes) {
				foreach (var import in scope.Imports) {
					if (import is PdbImportAssemblyReferenceAlias { Alias: not null } declaredAlias)
						declaredAliases.Add(declaredAlias.Alias);
					else if (addAssemblyAliases && import is PdbAliasAssemblyReference alias)
						assemblyAliases.Add(alias);
				}
			}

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
					var s = IsVisualBasic ? ToVisualBasicString(import, isProject) : ToCSharpString(import, declaredAliases);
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

				if (IsVisualBasic) {
					// It has no prefix and it's written even if it's the global namespace
					if (isProject)
						result.Strings.Add(methodNamespace);
				}
				// Like Roslyn and Pdb2Pdb: the C# project's scope is only written if it has imports
				else if (!isProject || count > 0)
					result.Groups.Add((ushort)count);
			}
			return result;
		}

		string? ToCSharpString(PdbImport import, HashSet<string> declaredAliases) {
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
				return GetAssemblyAlias(ns.TargetAssembly, declaredAliases) is string asmAlias ? "E" + ns.TargetNamespace + " " + asmAlias : null;

			case PdbAliasAssemblyNamespace ns:
				return GetAssemblyAlias(ns.TargetAssembly, declaredAliases) is string asmAlias2 ? "A" + ns.Alias + " E" + ns.TargetNamespace + " " + asmAlias2 : null;

			case PdbImportXmlNamespace ns:
				// Only VB has them, Pdb2Pdb writes the VB string too
				return "@FX:" + ns.Alias + "=" + ns.TargetNamespace;

			case PdbAliasAssemblyReference:
				// Written once, see GetAssemblyAliasStrings()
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
				Error("VB import isn't supported by Windows PDB files: {0}", import.Kind);
				return null;
			}
		}

		string? GetAssemblyQualifiedName(ITypeDefOrRef type) {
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
		string? GetAssemblyAlias(AssemblyRef? assembly, HashSet<string> declaredAliases) {
			string? result = null;
			totalSize += assemblyAliases!.Count;
			foreach (var alias in assemblyAliases) {
				if (assembly is null || alias.TargetAssembly is null || !AssemblyNameComparer.CompareAll.Equals(assembly, alias.TargetAssembly))
					continue;
				if (declaredAliases.Contains(alias.Alias))
					return alias.Alias;
				result ??= alias.Alias;
			}
			if (result is null)
				Error("Assembly {0} of an import has no alias", assembly);
			return result;
		}
	}
}
