// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;

namespace dnlib.DotNet.Pdb.WindowsPdb {
	/// <summary>
	/// The C# compiler only writes the imports of a file to one method: the strings (<see cref="PdbScope.Namespaces"/>) and the
	/// number of strings of each scope (<see cref="PdbUsingGroupsCustomDebugInfo"/>). The other methods refer to it
	/// (<see cref="PdbForwardMethodInfoCustomDebugInfo"/>). One method of the module has the aliases of the assemblies (strings
	/// that start with a 'Z') and the others refer to it too (<see cref="PdbForwardModuleInfoCustomDebugInfo"/>).
	/// If the user removed that method, the first method that refers to it gets its imports. If the strings don't match the
	/// groups, debuggers can't read them (Roslyn throws), so neither the groups nor the references to them are written.
	/// </summary>
	sealed class CSharpImportForwards {
		sealed class MethodImports {
			// true if the method is written to the PDB
			public bool IsWritten;
			public PdbUsingGroupsCustomDebugInfo? Groups;
			public PdbForwardMethodInfoCustomDebugInfo? ForwardMethod;
			public PdbForwardModuleInfoCustomDebugInfo? ForwardModule;
			public readonly List<string> Imports = [];
			public readonly List<string> Aliases = [];
			// The groups match the strings
			public bool IsValid;
			// The methods that have the imports and aliases of a removed method
			public MethodDef? ImportsMethod;
			public MethodDef? AliasesMethod;
			// The method was removed and its module was disposed
			public bool IsDisposed;
			public bool ReportedImports;
			public bool ReportedAliases;
		}

		readonly Dictionary<MethodDef, MethodImports> methodToImports = [];
		readonly Func<MethodDef, bool> isWritten;
		readonly Func<PdbScope, IList<string>> getNamespaces;
		readonly Action<string, object?[]> warning;

		/// <param name="isWritten">Returns <c>true</c> if the method is written to the PDB</param>
		/// <param name="getNamespaces">Gets the import strings from the method's root scope</param>
		/// <param name="warning">Called if imports are lost</param>
		public CSharpImportForwards(Func<MethodDef, bool> isWritten, Func<PdbScope, IList<string>> getNamespaces, Action<string, object?[]> warning) {
			this.isWritten = isWritten;
			this.getNamespaces = getNamespaces;
			this.warning = warning;
		}

		static bool IsAlias(string s) => s.Length != 0 && s[0] == 'Z';

		/// <summary>
		/// Updates the import strings and the infos of a method before they're written
		/// </summary>
		/// <param name="method">The method that is written</param>
		/// <param name="namespaces">Its strings. The list isn't changed, it's replaced with a new list.</param>
		/// <param name="infos">The infos that will be written</param>
		public void Update(MethodDef method, ref IList<string>? namespaces, List<PdbCustomDebugInfo> infos) {
			bool hasGroups = infos.Exists(static a => a is PdbUsingGroupsCustomDebugInfo);
			if (hasGroups) {
				var imports = GetImports(method);
				if (!imports.IsValid) {
					ReportImports(method, imports);
					infos.RemoveAll(static a => a is PdbUsingGroupsCustomDebugInfo);
				}
			}

			int index = infos.FindIndex(static a => a is PdbForwardMethodInfoCustomDebugInfo);
			if (index >= 0 && ((PdbForwardMethodInfoCustomDebugInfo)infos[index]).Method is MethodDef target) {
				var imports = GetImports(target);
				// Old compilers sometimes refer to a method that refers to another method
				for (int i = 0; i < 10 && !imports.IsWritten && imports.Groups is null && imports.ForwardMethod?.Method is MethodDef nextTarget; i++) {
					target = nextTarget;
					imports = GetImports(target);
					infos[index] = new PdbForwardMethodInfoCustomDebugInfo(target);
				}
				if (imports.IsWritten) {
					if (imports.Groups is not null && !imports.IsValid) {
						ReportImports(target, imports);
						infos.RemoveAt(index);
					}
				}
				else if (!imports.IsValid || hasGroups) {
					ReportImports(target, imports);
					infos.RemoveAt(index);
				}
				else if (imports.ImportsMethod is not null)
					infos[index] = new PdbForwardMethodInfoCustomDebugInfo(imports.ImportsMethod);
				else {
					imports.ImportsMethod = method;
					infos[index] = imports.Groups!;
					var newNamespaces = new List<string>(imports.Imports);
					if (namespaces is not null) {
						foreach (var ns in namespaces) {
							if (ns is null || IsAlias(ns))
								newNamespaces.Add(ns!);
						}
					}
					namespaces = newNamespaces;
					// A method that refers to another method doesn't have this info, it's the other method's info
					if (!infos.Exists(static a => a is PdbForwardModuleInfoCustomDebugInfo)) {
						if (imports.Aliases.Count != 0)
							infos.Insert(index + 1, new PdbForwardModuleInfoCustomDebugInfo(target));
						else if (imports.ForwardModule is not null)
							infos.Insert(index + 1, imports.ForwardModule);
					}
				}
			}

			index = infos.FindIndex(static a => a is PdbForwardModuleInfoCustomDebugInfo);
			if (index >= 0 && ((PdbForwardModuleInfoCustomDebugInfo)infos[index]).Method is MethodDef aliasesTarget) {
				var imports = GetImports(aliasesTarget);
				bool isInvalid = imports.Groups is not null && !imports.IsValid;
				if (imports.Aliases.Count == 0) {
					// Old compilers also refer to a method if there are no aliases
					if (imports.IsWritten && !isInvalid)
						return;
					if ((isInvalid || imports.IsDisposed) && !imports.ReportedAliases) {
						imports.ReportedAliases = true;
						warning("The assembly aliases (extern alias) of method {0} ({1:X8}) aren't written: its debug info was removed, or its module was disposed. Other methods use them too.",
							[aliasesTarget, aliasesTarget.MDToken.Raw]);
					}
					infos.RemoveAt(index);
				}
				else if (!imports.IsWritten) {
					if (imports.AliasesMethod is not null)
						infos[index] = new PdbForwardModuleInfoCustomDebugInfo(imports.AliasesMethod);
					else {
						imports.AliasesMethod = method;
						infos.RemoveAt(index);
						var newNamespaces = namespaces is null ? [] : new List<string>(namespaces);
						newNamespaces.AddRange(imports.Aliases);
						namespaces = newNamespaces;
					}
				}
			}
		}

		void ReportImports(MethodDef method, MethodImports imports) {
			if (imports.ReportedImports)
				return;
			imports.ReportedImports = true;
			warning("The imports of method {0} ({1:X8}) aren't written: its debug info was removed, its module was disposed, or its namespaces don't match its " + nameof(PdbUsingGroupsCustomDebugInfo) +
				". Other methods can have the same imports.", [method, method.MDToken.Raw]);
		}

		MethodImports GetImports(MethodDef method) {
			if (methodToImports.TryGetValue(method, out var imports))
				return imports;
			imports = new MethodImports();
			methodToImports.Add(method, imports);
			imports.IsWritten = isWritten(method);
			// Nothing can be read if the removed method's module was disposed
			if (!imports.IsWritten && method is MethodDefMD { ReaderModule.Metadata: null }) {
				imports.IsDisposed = true;
				return imports;
			}
			foreach (var info in method.CustomDebugInfos) {
				imports.Groups ??= info as PdbUsingGroupsCustomDebugInfo;
				imports.ForwardMethod ??= info as PdbForwardMethodInfoCustomDebugInfo;
				imports.ForwardModule ??= info as PdbForwardModuleInfoCustomDebugInfo;
			}
			bool aliasesAreLast = true;
			if (method.Body?.PdbMethod?.Scope is PdbScope scope) {
				foreach (var ns in getNamespaces(scope)) {
					// It's an error if it's written
					if (!WindowsPdbWriter.IsValidNamespace(ns))
						continue;
					if (IsAlias(ns))
						imports.Aliases.Add(ns);
					else {
						aliasesAreLast &= imports.Aliases.Count == 0;
						imports.Imports.Add(ns);
					}
				}
			}
			if (imports.Groups is not null) {
				long count = 0;
				foreach (var groupCount in imports.Groups.UsingCounts)
					count += groupCount;
				// Too many groups is an error if they're written
				imports.IsValid = (aliasesAreLast && count == imports.Imports.Count) || imports.Groups.UsingCounts.Count > ushort.MaxValue;
			}
			return imports;
		}
	}
}
