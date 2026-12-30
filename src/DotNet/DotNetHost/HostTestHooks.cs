// dnlib: See LICENSE.txt for more info

using System;

namespace dnlib.DotNet.DotNetHost {
	/// <summary>
	/// Tests only: replaces what <see cref="HostEnvironment"/> reads from this computer
	/// </summary>
	sealed class HostTestHooks {
		public HostOS? OS;
		public string? OSArchitecture;
		public string? ProcessArchitecture;
		// Replaces /etc/dotnet
		public string? InstallLocationDirectory;
		// Replaces the registry: arch -> InstallLocation
		public Func<string, string?>? RegistryInstallLocation;
		// Replaces /etc/os-release
		public string? OSReleaseFile;
		// Replaces the environment variables that aren't the host's (PATH, ProgramFiles, ...)
		public Func<string, string?>? SystemEnvironmentVariables;
		// Replaces the frameworks' JSON byte budget
		public long? FrameworkJsonBytes;
	}
}
