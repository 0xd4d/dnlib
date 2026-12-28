// dnlib: See LICENSE.txt for more info

using System;

namespace dnlib.DotNet {
	/// <summary>
	/// The kind of runtime a module was built for, see <see cref="TargetRuntimeDetector"/>
	/// </summary>
	public enum TargetRuntime {
		/// <summary>
		/// Unknown, eg. a portable class library, Silverlight, Xamarin, or a module without a target framework
		/// attribute and with an unknown core library
		/// </summary>
		Unknown,

		/// <summary>
		/// .NET Framework (or Mono, which uses the same assemblies)
		/// </summary>
		NetFramework,

		/// <summary>
		/// .NET (.NET Core, .NET 5 and later)
		/// </summary>
		DotNet,

		/// <summary>
		/// .NET Standard, it runs on .NET Framework, Mono and .NET
		/// </summary>
		NetStandard,
	}

	/// <summary>
	/// Finds out what kind of runtime a module was built for
	/// </summary>
	public static class TargetRuntimeDetector {
		/// <summary>
		/// Finds out what kind of runtime a module was built for. The framework name in the assembly's
		/// <c>System.Runtime.Versioning.TargetFrameworkAttribute</c> is used if it exists, else the name of the
		/// core library (<c>mscorlib</c>, <c>System.Runtime</c>, <c>System.Private.CoreLib</c>, <c>netstandard</c>).
		/// <c>System.Runtime</c> 4.0.x is <see cref="TargetRuntime.NetStandard"/>, .NET Core 1.0 has version 4.1.0.0.
		/// The module's metadata version string isn't used, it's <c>v4.0.30319</c> for both .NET Framework 4.x and .NET.
		/// No assembly is resolved.
		/// </summary>
		/// <param name="module">The module or <c>null</c></param>
		/// <returns>The kind of runtime, <see cref="TargetRuntime.Unknown"/> if <paramref name="module"/> is <c>null</c></returns>
		public static TargetRuntime Detect(ModuleDef? module) {
			if (module is null)
				return TargetRuntime.Unknown;
			if (TryGetTargetFramework(module.Assembly, out var framework))
				return GetTargetRuntimeFromFrameworkName(framework);
			// In the core library, this is a reference to itself
			return GetTargetRuntimeFromCoreLibrary(module.CorLibTypes.AssemblyRef);
		}

		/// <summary>
		/// Gets the framework name of the module's assembly's <c>TargetFrameworkAttribute</c>, eg. <c>.NETFramework</c>
		/// or <c>Silverlight</c>
		/// </summary>
		internal static bool TryGetTargetFrameworkName(ModuleDef module, out string framework) => TryGetTargetFramework(module.Assembly, out framework);

		static bool TryGetTargetFramework(AssemblyDef? asm, out string framework) {
			framework = string.Empty;
			if (asm is null)
				return false;
			// This reads the original metadata, it doesn't resolve the custom attribute's type and there's no
			// infinite loop if an assembly resolver calls this method
			if (asm.TryGetOriginalTargetFrameworkAttribute(out var origFramework, out _, out _)) {
				framework = origFramework;
				return true;
			}
			// A loaded assembly only uses its original metadata (its CustomAttributes would resolve types, and a changed
			// attribute isn't used). An assembly created by the user only has its CustomAttributes.
			if (asm is AssemblyDefMD)
				return false;
			foreach (var ca in asm.CustomAttributes) {
				if (ca.TypeFullName != "System.Runtime.Versioning.TargetFrameworkAttribute")
					continue;
				if (ca.ConstructorArguments.Count != 1 || ca.ConstructorArguments[0].Value is not UTF8String s)
					continue;
				if (AssemblyDefMD.TryCreateTargetFrameworkInfo(s, out var tmpFramework, out _, out _)) {
					framework = tmpFramework;
					return true;
				}
			}
			return false;
		}

		static TargetRuntime GetTargetRuntimeFromFrameworkName(string framework) {
			if (StringComparer.OrdinalIgnoreCase.Equals(framework, ".NETFramework"))
				return TargetRuntime.NetFramework;
			if (StringComparer.OrdinalIgnoreCase.Equals(framework, ".NETCoreApp"))
				return TargetRuntime.DotNet;
			if (StringComparer.OrdinalIgnoreCase.Equals(framework, ".NETStandard"))
				return TargetRuntime.NetStandard;
			// .NETPortable, Silverlight, WindowsPhone, .NETCore (Windows Store/UWP), MonoAndroid, Xamarin.iOS, ...
			// Their core library name doesn't say what they run on (a portable class library references System.Runtime).
			return TargetRuntime.Unknown;
		}

		static TargetRuntime GetTargetRuntimeFromCoreLibrary(AssemblyRef corLib) {
			var name = UTF8String.ToSystemStringOrEmpty(corLib.Name);
			if (StringComparer.OrdinalIgnoreCase.Equals(name, "mscorlib"))
				return TargetRuntime.NetFramework;
			// .NET Standard 1.0-1.4 and portable libraries reference 4.0.0.0-4.0.20.0, and .NET Framework also has these versions.
			// .NET Core 1.0 and .NET Standard 1.5 reference 4.1.0.0. Some .NET files (facades, ilasm) reference 0.0.0.0.
			if (StringComparer.OrdinalIgnoreCase.Equals(name, "System.Runtime"))
				return corLib.Version is { Major: 4, Minor: 0 } ? TargetRuntime.NetStandard : TargetRuntime.DotNet;
			if (StringComparer.OrdinalIgnoreCase.Equals(name, "System.Private.CoreLib"))
				return TargetRuntime.DotNet;
			if (StringComparer.OrdinalIgnoreCase.Equals(name, "netstandard"))
				return TargetRuntime.NetStandard;
			return TargetRuntime.Unknown;
		}
	}
}
