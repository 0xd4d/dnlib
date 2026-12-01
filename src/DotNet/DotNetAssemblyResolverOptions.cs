// dnlib: See LICENSE.txt for more info

using System;

namespace dnlib.DotNet {
	/// <summary>
	/// How a .NET app's framework reference rolls forward to an installed framework version, the
	/// <c>rollForward</c> setting in a runtimeconfig.json file
	/// </summary>
	public enum DotNetRollForward {
		/// <summary>
		/// Only the requested version
		/// </summary>
		Disable,

		/// <summary>
		/// The latest patch version of the requested major.minor version
		/// </summary>
		LatestPatch,

		/// <summary>
		/// The lowest higher minor version if the requested minor version is missing, then its latest patch. This is the default.
		/// </summary>
		Minor,

		/// <summary>
		/// The highest minor version of the requested major version, then its latest patch
		/// </summary>
		LatestMinor,

		/// <summary>
		/// The lowest higher major version if the requested major version is missing, then its lowest minor version and latest patch
		/// </summary>
		Major,

		/// <summary>
		/// The highest installed version
		/// </summary>
		LatestMajor,
	}

	/// <summary>
	/// Options of a <see cref="DotNetAssemblyResolver"/>. The default values find the assemblies the .NET host
	/// finds when the app runs on this computer.
	/// </summary>
	public sealed class DotNetAssemblyResolverOptions {
		/// <summary>
		/// The .NET installation directory (it has a <c>shared</c> directory with the frameworks), or <c>null</c>
		/// (default) to find it like the .NET host (app host) does: <c>DOTNET_ROOT_&lt;ARCH&gt;</c>, <c>DOTNET_ROOT</c>,
		/// the registered install location (<c>/etc/dotnet/install_location</c>, the registry on Windows), the
		/// default install location. If that directory has no frameworks, dnlib also tries the directory of the
		/// .NET runtime that dnlib runs on and the directory of <c>dotnet</c> in <c>PATH</c>.
		/// </summary>
		public string? DotNetRoot { get; set; }

		/// <summary>
		/// The runtime identifier (eg. <c>win-x64</c>, <c>linux-arm64</c>, <c>osx-arm64</c>) of the computer the app
		/// runs on, or <c>null</c> (default) to use the RID of the app's deps.json file (an app published for one
		/// RID), else this OS and the app's architecture (an AnyCPU app: this OS's architecture). It selects
		/// RID-specific assets (<c>runtimes/&lt;rid&gt;/lib/...</c>) and the .NET installation of the architecture. If it's set,
		/// this computer's <c>DOTNET_RUNTIME_ID</c> isn't used.
		/// </summary>
		public string? RuntimeIdentifier { get; set; }

		/// <summary>
		/// Overrides the app's roll forward setting, like the host's <c>--roll-forward</c> option, or <c>null</c> (default)
		/// to use the app's setting or <c>DOTNET_ROLL_FORWARD</c>. A library without an app uses
		/// <see cref="LibraryRollForward"/>.
		/// </summary>
		public DotNetRollForward? RollForward { get; set; }

		/// <summary>
		/// How a library (an assembly without a runtimeconfig.json file) rolls forward from the .NET version in its
		/// TargetFrameworkAttribute (or <see cref="LibraryFrameworkVersion"/>) to an installed framework. Default is
		/// <see cref="DotNetRollForward.Major"/>. A .NET Standard library uses the latest installed .NET version (unless
		/// <see cref="LibraryFrameworkVersion"/> is set).
		/// </summary>
		public DotNetRollForward LibraryRollForward { get; set; } = DotNetRollForward.Major;

		/// <summary>
		/// The .NET version (eg. 8.0) of a library (an assembly without a runtimeconfig.json file), or <c>null</c> (default)
		/// to use the version in its TargetFrameworkAttribute (a .NET Standard library: the latest installed .NET version).
		/// It rolls forward with <see cref="LibraryRollForward"/>, eg. <see cref="DotNetRollForward.LatestPatch"/> to only
		/// use that major.minor version.
		/// </summary>
		public Version? LibraryFrameworkVersion { get; set; }

		/// <summary>
		/// <c>true</c> if a library (an assembly without a runtimeconfig.json file) uses the reference assemblies of the
		/// .NET SDK's reference packs (eg. <c>packs/Microsoft.NETCore.App.Ref/8.0.11/ref/net8.0/</c>) instead of the
		/// installed runtime: the public API of the library's .NET version, but the methods have no bodies and there are
		/// no internal types. The pack's version is picked like a framework version (<see cref="LibraryRollForward"/>).
		/// A framework without an installed reference pack (eg. only the runtime is installed) uses the runtime. An app
		/// always uses the runtime. Default is <c>false</c>.
		/// </summary>
		public bool UseReferencePacks { get; set; }

		/// <summary>
		/// <c>true</c> to roll forward from a release version to a pre-release version, <c>false</c> to prefer release
		/// versions, or <c>null</c> (default) to use <c>DOTNET_ROLL_FORWARD_TO_PRERELEASE</c>
		/// </summary>
		public bool? RollForwardToPrerelease { get; set; }

		/// <summary>
		/// <c>true</c> (default) to use the environment variables that the .NET host uses (<c>DOTNET_ROOT</c>,
		/// <c>DOTNET_ROLL_FORWARD</c>, <c>DOTNET_RUNTIME_ID</c>, ...)
		/// </summary>
		public bool UseEnvironmentVariables { get; set; } = true;

		// Tests: the environment variables, or null to use the process's
		internal System.Func<string, string?>? EnvironmentVariables { get; set; }

		// Tests: replaces the OS, architectures, registry, /etc/dotnet and other environment variables
		internal DotNetHost.HostTestHooks? TestHooks { get; set; }
	}
}
