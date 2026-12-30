// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;

namespace dnlib.DotNet {
	/// <summary>
	/// The names of the modules of System.Reflection
	/// </summary>
	static class ReflectionModuleUtils {
		// A dynamic module or a module that was loaded from a byte array: there's no file to read. A dynamic module's
		// name is "<In Memory Module>" (.NET Framework) or "RefEmit_InMemoryManifestModule" (.NET, it's a
		// ModuleBuilder), the name of a module from a byte array is "<Unknown>" (Mono: "data-0x" and its address).
		// The name of a module from a file is its full path.
		[RequiresAssemblyFiles]
		public static bool HasNoFile(System.Reflection.Module mod) {
			var location = mod.FullyQualifiedName;
			if (String2.IsNullOrEmpty(location) || location[0] == '<' || mod is System.Reflection.Emit.ModuleBuilder)
				return true;
			try {
				return !Path.IsPathRooted(location);
			}
			catch (ArgumentException) {
				// Invalid path chars (.NET Framework)
				return true;
			}
		}

		// The file name w/o path of a reflection module, which is what File rows and ModuleRefs refer to. If there's
		// no file (eg. it was loaded from a byte array), it's the name in its metadata, like ModuleDef.GetFileName()
		// uses Name if there's no Location.
		[UnconditionalSuppressMessage("SingleFile", "IL3002", Justification = "Modules in a single-file bundle have no file " +
			"(FullyQualifiedName is \"<Unknown>\"), so the name in the metadata is used.")]
		public static string GetFileName(System.Reflection.Module mod) => HasNoFile(mod) ? mod.ScopeName : mod.Name;

		// The name that a ModuleRef uses to refer to a reflection module, see ModuleDef.GetModuleRefName()
		public static string GetModuleRefName(System.Reflection.Module mod) =>
			mod.Assembly.ManifestModule == mod ? mod.ScopeName : GetFileName(mod);
	}
}
