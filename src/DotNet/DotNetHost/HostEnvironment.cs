// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
#if NETSTANDARD || NETCOREAPP
using System.Runtime.InteropServices;
#endif

namespace dnlib.DotNet.DotNetHost {
	enum HostOS {
		Windows,
		MacOS,
		Linux,
		FreeBSD,
		Other,
	}

	/// <summary>
	/// A runtime identifier split into OS and architecture, and the RIDs the host uses to select RID-specific assets
	/// </summary>
	sealed class RuntimeIdentifier {
		static readonly string[] knownArchitectures = new string[] {
			"x64", "x86", "arm64", "arm", "armel", "armv6", "s390x", "ppc64le", "loongarch64", "riscv64", "mips64", "wasm",
		};

		public readonly string Rid;
		// eg. "win", "linux", "linux-musl", "osx", "ubuntu.22.04"
		public readonly string OS;
		// eg. "x64", or empty if unknown
		public readonly string Architecture;
		public readonly HostOS HostOS;

		RuntimeIdentifier(string rid, string os, string arch) {
			Rid = rid;
			OS = os;
			Architecture = arch;
			HostOS = GetHostOS(os);
		}

		static HostOS GetHostOS(string os) {
			if (os.StartsWith("win", StringComparison.OrdinalIgnoreCase))
				return HostOS.Windows;
			if (os.StartsWith("osx", StringComparison.OrdinalIgnoreCase) || os.StartsWith("macos", StringComparison.OrdinalIgnoreCase))
				return HostOS.MacOS;
			if (os.StartsWith("freebsd", StringComparison.OrdinalIgnoreCase))
				return HostOS.FreeBSD;
			if (os.StartsWith("ios", StringComparison.OrdinalIgnoreCase) || os.StartsWith("tvos", StringComparison.OrdinalIgnoreCase) ||
				os.StartsWith("browser", StringComparison.OrdinalIgnoreCase) || os.StartsWith("wasi", StringComparison.OrdinalIgnoreCase) ||
				os.StartsWith("illumos", StringComparison.OrdinalIgnoreCase) || os.StartsWith("solaris", StringComparison.OrdinalIgnoreCase) ||
				os.StartsWith("openbsd", StringComparison.OrdinalIgnoreCase) || os.StartsWith("haiku", StringComparison.OrdinalIgnoreCase))
				return HostOS.Other;
			// linux, linux-musl, android, distro RIDs (ubuntu.22.04, alpine.3.20, ...)
			return HostOS.Linux;
		}

		public static RuntimeIdentifier Parse(string rid) {
			int dash = rid.LastIndexOf('-');
			if (dash > 0) {
				var arch = rid.Substring(dash + 1);
				foreach (var known in knownArchitectures) {
					if (StringComparer.OrdinalIgnoreCase.Equals(arch, known))
						return new RuntimeIdentifier(rid, rid.Substring(0, dash), known);
				}
			}
			return new RuntimeIdentifier(rid, rid, string.Empty);
		}

		public static RuntimeIdentifier Create(string os, string arch) => new RuntimeIdentifier(os + "-" + arch, os, arch);

		// The same RID (eg. "linux") with an architecture for the RID list
		public RuntimeIdentifier WithArchitecture(string arch) => new RuntimeIdentifier(Rid, OS, arch);

		/// <summary>
		/// The RIDs the host (.NET 8+ without the RID graph) uses, best first. The host's list is built into the
		/// host (the portable RIDs of its OS); a non-portable OS name (eg. a distro) is tried first.
		/// </summary>
		public List<string> GetHostRids() {
			var list = new List<string>();
			void Add(string os) {
				if (Architecture.Length != 0)
					AddUnique(list, os + "-" + Architecture);
				AddUnique(list, os);
			}
			Add(OS);
			switch (HostOS) {
			case HostOS.Windows:
				Add("win");
				break;
			case HostOS.MacOS:
				Add("osx");
				Add("unix");
				break;
			case HostOS.Linux:
				// The Android host's list: linux-bionic, linux, unix (no android)
				if (OS.StartsWith("android", StringComparison.OrdinalIgnoreCase) || OS.StartsWith("linux-bionic", StringComparison.OrdinalIgnoreCase)) {
					Add("linux-bionic");
					Add("linux");
				}
				else if (OS.StartsWith("linux-musl", StringComparison.OrdinalIgnoreCase) || OS.StartsWith("alpine", StringComparison.OrdinalIgnoreCase)) {
					Add("linux-musl");
					Add("linux");
				}
				else
					Add("linux");
				Add("unix");
				break;
			default:
				Add("unix");
				break;
			}
			AddUnique(list, "any");
			return list;
		}

		static void AddUnique(List<string> list, string s) {
			foreach (var e in list) {
				if (StringComparer.Ordinal.Equals(e, s))
					return;
			}
			list.Add(s);
		}

		public override string ToString() => Rid;
	}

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

	static class HostEnvironment {
		public static HostOS GetOS(HostSettings? settings) => settings?.TestHooks?.OS ?? CurrentOS;

		public static string GetOSArchitecture(HostSettings? settings) => settings?.TestHooks?.OSArchitecture ?? CurrentOSArchitecture;

		/// <summary>
		/// The portable OS name of this computer's RID, eg. <c>win</c>, <c>linux</c>, <c>linux-musl</c>, <c>osx</c>
		/// </summary>
		public static string GetPortableOS(HostSettings? settings) => GetOS(settings) switch {
			HostOS.Windows => "win",
			HostOS.MacOS => "osx",
			HostOS.Linux => settings?.TestHooks?.OS is null && IsMusl() ? "linux-musl" : "linux",
			HostOS.FreeBSD => "freebsd",
			_ => "unix",
		};

		/// <summary>
		/// The OS part of this computer's RID that the host uses with the RID graph: on Linux the distro and version
		/// from /etc/os-release (<c>pal::get_current_os_rid_platform()</c>, eg. <c>ubuntu.22.04</c>), else the portable OS
		/// </summary>
		public static string GetOSRid(HostSettings? settings) {
			if (GetOS(settings) != HostOS.Linux)
				return GetPortableOS(settings);
			var rid = ReadLinuxOSRid(settings?.TestHooks?.OSReleaseFile ?? "/etc/os-release");
			return rid.Length == 0 ? GetPortableOS(settings) : rid;
		}

		internal static string ReadLinuxOSRid(string osReleaseFile) {
			string? id = null, versionId = null;
			try {
				if (!File.Exists(osReleaseFile))
					return string.Empty;
				// Lines end at '\n' (a '\r' is part of the line, like the host's fgets())
				foreach (var line in File.ReadAllText(osReleaseFile).Split('\n')) {
					// The host's get_line_from_file() stops at an empty line
					if (line.Length == 0)
						break;
					if (id is null && line.StartsWith("ID=", StringComparison.Ordinal))
						id = line.Substring(3);
					if (versionId is null && line.StartsWith("VERSION_ID=", StringComparison.Ordinal)) {
						var version = line.Substring(11);
						bool valid = version.Length != 0;
						foreach (var c in version) {
							if (!((c >= '0' && c <= '9') || c == '.' || c == '"' || c == '\''))
								valid = false;
						}
						if (valid)
							versionId = version;
					}
					if (id is not null && versionId is not null)
						break;
				}
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is System.Security.SecurityException) {
				return string.Empty;
			}
			var rid = (id ?? string.Empty) + (versionId is null ? string.Empty : "." + versionId);
			rid = rid.Replace("\"", string.Empty).Replace("'", string.Empty);
			return NormalizeLinuxRid(rid);
		}

		// The host's normalize_linux_rid(): rhel.X, rocky.X and alpine.X.Y keep only those version numbers
		static string NormalizeLinuxRid(string rid) {
			int lastVersionSeparatorIndex = -1;
			if (rid.StartsWith("rhel.", StringComparison.Ordinal))
				lastVersionSeparatorIndex = rid.IndexOf('.', 5);
			else if (rid.StartsWith("alpine.", StringComparison.Ordinal)) {
				int second = rid.IndexOf('.', 7);
				if (second >= 0)
					lastVersionSeparatorIndex = rid.IndexOf('.', second + 1);
			}
			else if (rid.StartsWith("rocky.", StringComparison.Ordinal))
				lastVersionSeparatorIndex = rid.IndexOf('.', 6);
			return lastVersionSeparatorIndex >= 0 ? rid.Substring(0, lastVersionSeparatorIndex) : rid;
		}

		static string? GetSystemEnvironmentVariable(HostSettings settings, string name) {
			if (settings.TestHooks?.SystemEnvironmentVariables is Func<string, string?> getter) {
				var value = getter(name);
				return String2.IsNullOrEmpty(value) ? null : value;
			}
			return GetEnvironmentVariable(name);
		}

		static HostOS CurrentOS {
			get {
#if NETSTANDARD || NETCOREAPP
				if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
					return HostOS.Windows;
				if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
					return HostOS.MacOS;
				if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
					return HostOS.Linux;
				// OSPlatform.FreeBSD is .NET Core 3.0 and later
				if (RuntimeInformation.IsOSPlatform(OSPlatform.Create("FREEBSD")))
					return HostOS.FreeBSD;
				return HostOS.Other;
#else
				if (Path.DirectorySeparatorChar == '\\')
					return HostOS.Windows;
				// Mono on macOS says it's Unix
				if (Directory.Exists("/System/Library/CoreServices"))
					return HostOS.MacOS;
				if (Directory.Exists("/proc"))
					return HostOS.Linux;
				return HostOS.Other;
#endif
			}
		}

		// The libc of this process: a glibc distro can have the musl package (ld-musl-*.so.1) too
		static bool IsMusl() {
			int value = isMusl;
			if ((value & IsMuslKnown) == 0)
				isMusl = value = IsMuslKnown | (IsMuslCore("/proc/self/maps") ? IsMuslValue : 0);
			return (value & IsMuslValue) != 0;
		}
		// One int so it's read and written atomically (a bool? isn't): bit 0 is the value, bit 1 is set if it's known
		static int isMusl;
		const int IsMuslValue = 1;
		const int IsMuslKnown = 2;

		internal static bool IsMuslCore(string mapsFile) {
			try {
				if (!File.Exists(mapsFile))
					return false;
				using (var reader = new StreamReader(mapsFile)) {
					string? line;
					while ((line = reader.ReadLine()) is not null) {
						// eg. "... /lib/ld-musl-x86_64.so.1"
						int i = line.LastIndexOf('/');
						if (i >= 0 && line.IndexOf("ld-musl-", i, StringComparison.Ordinal) == i + 1)
							return true;
					}
				}
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is ArgumentException) {
			}
			return false;
		}

		/// <summary>
		/// The architecture of this OS (x64, x86, arm64, arm, ...)
		/// </summary>
		static string CurrentOSArchitecture {
			get {
#if NETSTANDARD || NETCOREAPP
				switch (RuntimeInformation.OSArchitecture) {
				case Architecture.X64: return "x64";
				case Architecture.X86: return "x86";
				case Architecture.Arm64: return "arm64";
				case Architecture.Arm: return "arm";
				// The .NET Standard build (eg. used by a .NET 8 app) doesn't have the newer names
				case (Architecture)4: return "wasm";
				case (Architecture)5: return "s390x";
				case (Architecture)6: return "loongarch64";
				case (Architecture)7: return "armv6";
				case (Architecture)8: return "ppc64le";
				case (Architecture)9: return "riscv64";
				}
#else
				if (CurrentOS == HostOS.Windows) {
					// An x64 process on ARM64 Windows (emulated) gets AMD64 from PROCESSOR_ARCHITECTURE
					if (GetWindowsNativeArchitecture() is string native)
						return native;
					var arch = GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? GetEnvironmentVariable("PROCESSOR_ARCHITECTURE");
					if (StringComparer.OrdinalIgnoreCase.Equals(arch, "AMD64"))
						return "x64";
					if (StringComparer.OrdinalIgnoreCase.Equals(arch, "ARM64"))
						return "arm64";
					if (StringComparer.OrdinalIgnoreCase.Equals(arch, "x86"))
						return "x86";
				}
				// Mono and .NET Framework 4.7.1 and later have RuntimeInformation (Mono gets it from uname())
				else if (GetRuntimeInformationOSArchitecture() is string osArch)
					return osArch;
#endif
				return IntPtr.Size == 8 ? "x64" : "x86";
			}
		}

#if !(NETSTANDARD || NETCOREAPP)
		static string? GetWindowsNativeArchitecture() {
			try {
				if (!IsWow64Process2(GetCurrentProcess(), out _, out ushort nativeMachine))
					return null;
				switch (nativeMachine) {
				case 0x8664: return "x64";
				case 0xAA64: return "arm64";
				case 0x014C: return "x86";
				case 0x01C4: return "arm";
				}
			}
			// IsWow64Process2() is Windows 10 1709 and later
			catch (Exception ex) when (ex is EntryPointNotFoundException || ex is DllNotFoundException) {
			}
			return null;
		}

		[System.Runtime.InteropServices.DllImport("kernel32")]
		static extern IntPtr GetCurrentProcess();
		[System.Runtime.InteropServices.DllImport("kernel32", SetLastError = true)]
		static extern bool IsWow64Process2(IntPtr hProcess, out ushort processMachine, out ushort nativeMachine);

		static string? GetRuntimeInformationOSArchitecture() {
			try {
				var type = Type.GetType("System.Runtime.InteropServices.RuntimeInformation, mscorlib") ??
					Type.GetType("System.Runtime.InteropServices.RuntimeInformation, System.Runtime.InteropServices.RuntimeInformation");
				var value = type?.GetProperty("OSArchitecture")?.GetValue(null, null);
				if (value is null)
					return null;
				// The enum values: X86, X64, Arm, Arm64, ...
				switch (value.ToString()) {
				case "X64": return "x64";
				case "X86": return "x86";
				case "Arm64": return "arm64";
				case "Arm": return "arm";
				case "S390x": return "s390x";
				case "Ppc64le": return "ppc64le";
				case "LoongArch64": return "loongarch64";
				case "RiscV64": return "riscv64";
				case "Armv6": return "armv6";
				}
			}
			catch (Exception ex) when (ex is System.Reflection.TargetInvocationException || ex is TypeLoadException || ex is IOException || ex is System.Security.SecurityException || ex is NotSupportedException || ex is DllNotFoundException) {
			}
			return null;
		}
#endif

#if NETSTANDARD
		[System.Runtime.InteropServices.DllImport("advapi32", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
		static extern int RegGetValueW(IntPtr hkey, string subKey, string valueName, uint flags, IntPtr type, [System.Runtime.InteropServices.Out] char[]? data, ref uint dataSize);
#endif

		// Linux autofs and macOS automount directories: a lookup of /net/<host> mounts the host's NFS exports (a DNS
		// lookup and a network connection, it can stall)
		static readonly string[] automountDirectories = new string[] { "/net/", "/Network/" };

		/// <summary>
		/// Linux and macOS: the <c>/net/&lt;host&gt;/</c> (or <c>/Network/&lt;name&gt;/</c>) part of a full path, or
		/// <c>null</c> if it's not in an automount directory
		/// </summary>
		public static string? GetAutomountPrefix(string fullPath) {
			if (GetOS(null) == HostOS.Windows)
				return null;
			foreach (var dir in automountDirectories) {
				// macOS doesn't compare names case sensitively
				if (fullPath.Length <= dir.Length || !fullPath.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
					continue;
				int end = fullPath.IndexOf('/', dir.Length);
				return end < 0 ? fullPath + "/" : fullPath.Substring(0, end + 1);
			}
			return null;
		}

		/// <summary>
		/// <c>true</c> if a path from an app's file (a probe path, a deps.json path) is in an automount directory
		/// (eg. <c>../../net/host/x</c>) that none of the trusted directories (eg. the app's) are in
		/// </summary>
		public static bool IsOtherAutomountPath(string fullPath, IEnumerable<string?> trustedDirs) {
			if (GetAutomountPrefix(fullPath) is not string prefix)
				return false;
			foreach (var dir in trustedDirs) {
				if (dir is not null && GetAutomountPrefix(dir.TrimEnd('/') + "/") is string dirPrefix && StringComparer.OrdinalIgnoreCase.Equals(prefix, dirPrefix))
					return false;
			}
			return true;
		}

		static string? GetEnvironmentVariable(string name) {
			try {
				var value = Environment.GetEnvironmentVariable(name);
				return String2.IsNullOrEmpty(value) ? null : value;
			}
			catch (System.Security.SecurityException) {
				return null;
			}
		}

		/// <summary>
		/// Finds the .NET installation directory like the app host does:
		/// <c>DOTNET_ROOT_&lt;ARCH&gt;</c>, <c>DOTNET_ROOT(x86)</c> (32-bit app on 64-bit Windows), <c>DOTNET_ROOT</c>,
		/// the registered location, the default location. The host stops at the first one it finds even if it has no
		/// frameworks. dnlib uses the first directory with a <c>shared</c> directory and also tries the directory of
		/// the .NET runtime dnlib runs on and of <c>dotnet</c> in <c>PATH</c>.
		/// </summary>
		public static string? FindDotNetRoot(RuntimeIdentifier rid, HostSettings settings) {
			foreach (var dir in GetDotNetRootCandidates(rid, settings)) {
				if (String2.IsNullOrEmpty(dir))
					continue;
				try {
					var full = Path.GetFullPath(dir);
					if (Directory.Exists(Path.Combine(full, "shared")))
						return full;
				}
				catch (ArgumentException) {
				}
				catch (IOException) {
				}
				catch (NotSupportedException) {
				}
				catch (System.Security.SecurityException) {
				}
				catch (UnauthorizedAccessException) {
				}
			}
			return null;
		}

		// The .NET installation is on this computer: it's found with this OS's rules even if the app is for another
		// OS (eg. a win-x64 app on Linux). The app's architecture is searched like the host searches it, then (dnlib)
		// this OS's architecture (eg. a 32-bit app on a 64-bit OS without a 32-bit .NET), then dotnet in PATH.
		static IEnumerable<string?> GetDotNetRootCandidates(RuntimeIdentifier rid, HostSettings settings) {
			var osArch = GetOSArchitecture(settings);
			var appArch = rid.Architecture.Length == 0 ? osArch : rid.Architecture;
			var os = GetOS(settings);
			bool isWindows = os == HostOS.Windows;
			bool osIs64Bit = osArch != "x86" && osArch != "arm";

			// The host (utils_get_dotnet_root_from_env()): DOTNET_ROOT_<ARCH>, DOTNET_ROOT(x86), DOTNET_ROOT
			yield return settings.GetEnvironmentVariable("DOTNET_ROOT_" + appArch.ToUpperInvariant());
			if (isWindows && appArch == "x86" && osIs64Bit)
				yield return settings.GetEnvironmentVariable("DOTNET_ROOT(x86)");
			yield return settings.GetEnvironmentVariable("DOTNET_ROOT");
			foreach (var dir in GetInstallLocations(settings, os, appArch))
				yield return dir;

			if (!StringComparer.OrdinalIgnoreCase.Equals(appArch, osArch)) {
				yield return settings.GetEnvironmentVariable("DOTNET_ROOT_" + osArch.ToUpperInvariant());
				foreach (var dir in GetInstallLocations(settings, os, osArch))
					yield return dir;
			}
			yield return GetDotNetRootFromPath(settings);
		}

		// The registered location, the default location, and (dnlib) the .NET that runs dnlib
		static IEnumerable<string?> GetInstallLocations(HostSettings settings, HostOS os, string arch) {
			if (os == HostOS.Windows)
				yield return settings.TestHooks?.RegistryInstallLocation is Func<string, string?> registry ? registry(arch) : GetRegisteredInstallLocationWindows(arch);
			else
				yield return GetRegisteredInstallLocationUnix(settings.TestHooks?.InstallLocationDirectory ?? "/etc/dotnet", arch);
			yield return GetDefaultInstallLocation(settings, os, arch);
			yield return GetCurrentRuntimeDotNetRoot(settings, arch);
		}

		static string? GetRegisteredInstallLocationUnix(string configDir, string arch) {
			var location = ReadFirstLine(Path.Combine(configDir, "install_location_" + arch.ToLowerInvariant()), out bool fileFound);
			if (location is null && !fileFound)
				location = ReadFirstLine(Path.Combine(configDir, "install_location"), out _);
			return location;
		}

		static string? ReadFirstLine(string path, out bool fileFound) {
			fileFound = false;
			try {
				if (!File.Exists(path))
					return null;
				fileFound = true;
				using (var reader = new StreamReader(path)) {
					var line = reader.ReadLine();
					if (line is null)
						return null;
					line = line.Trim();
					return line.Length == 0 ? null : line;
				}
			}
			catch (IOException) {
			}
			catch (UnauthorizedAccessException) {
			}
			catch (System.Security.SecurityException) {
			}
			catch (ArgumentException) {
			}
			return null;
		}

		static string? GetRegisteredInstallLocationWindows(string arch) {
#if NETSTANDARD
			// .NET Standard 2.0 has no registry API
			if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
				return null;
			try {
				const uint RRF_RT_REG_SZ = 0x00000002;
				const uint RRF_SUBKEY_WOW6432KEY = 0x00020000;
				var hklm = new IntPtr(unchecked((int)0x80000002));
				var subKey = @"SOFTWARE\dotnet\Setup\InstalledVersions\" + arch;
				uint size = 0;
				if (RegGetValueW(hklm, subKey, "InstallLocation", RRF_RT_REG_SZ | RRF_SUBKEY_WOW6432KEY, IntPtr.Zero, null, ref size) != 0 || size == 0 || size > 0x10000)
					return null;
				var buffer = new char[(size + 1) / 2];
				if (RegGetValueW(hklm, subKey, "InstallLocation", RRF_RT_REG_SZ | RRF_SUBKEY_WOW6432KEY, IntPtr.Zero, buffer, ref size) != 0)
					return null;
				int length = Array.IndexOf(buffer, '\0');
				return new string(buffer, 0, length < 0 ? buffer.Length : length);
			}
			catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException) {
				return null;
			}
#else
#if NETCOREAPP
			if (!OperatingSystem.IsWindows())
				return null;
#endif
			try {
				// The 32-bit registry view: HKLM\SOFTWARE\dotnet\Setup\InstalledVersions\<arch>, value InstallLocation
				var subKey = @"SOFTWARE\dotnet\Setup\InstalledVersions\" + arch;
#if NET35
				var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(IntPtr.Size == 8 ? @"SOFTWARE\WOW6432Node\dotnet\Setup\InstalledVersions\" + arch : subKey);
				using (key) {
					return key?.GetValue("InstallLocation") as string;
				}
#else
				using (var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry32))
				using (var key = baseKey.OpenSubKey(subKey)) {
					return key?.GetValue("InstallLocation") as string;
				}
#endif
			}
			catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is IOException || ex is PlatformNotSupportedException) {
				return null;
			}
#endif
		}

		static string? GetDefaultInstallLocation(HostSettings settings, HostOS os, string arch) {
			var current = GetOSArchitecture(settings);
			switch (os) {
			case HostOS.Windows: {
				if (arch == "x86" && current != "x86")
					return CombineOrNull(GetSystemEnvironmentVariable(settings, "ProgramFiles(x86)"), "dotnet");
				// A 32-bit process gets the 32-bit dir in ProgramFiles
				var programFiles = GetSystemEnvironmentVariable(settings, "ProgramW6432") ?? GetSystemEnvironmentVariable(settings, "ProgramFiles");
				var dir = CombineOrNull(programFiles, "dotnet");
				// An x64 install on Arm64 Windows is in a subdirectory
				if (dir is not null && arch == "x64" && current == "arm64")
					dir = CombineOrNull(dir, "x64");
				return dir;
			}
			case HostOS.MacOS:
				if (arch == "x64" && current == "arm64")
					return "/usr/local/share/dotnet/x64";
				return "/usr/local/share/dotnet";
			case HostOS.FreeBSD:
				return "/usr/local/share/dotnet";
			default:
				return "/usr/share/dotnet";
			}
		}

		static string? CombineOrNull(string? a, string b) {
			if (a is null)
				return null;
			try {
				return Path.Combine(a, b);
			}
			catch (ArgumentException) {
				return null;
			}
		}

		// dnlib running on .NET: shared/Microsoft.NETCore.App/<version>/System.Private.CoreLib.dll
		[System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("SingleFile", "IL3000", Justification = "An empty location is checked")]
		static string? GetCurrentRuntimeDotNetRoot(HostSettings settings, string arch) {
#if NETSTANDARD || NETCOREAPP
			if (!StringComparer.OrdinalIgnoreCase.Equals(arch, settings.TestHooks?.ProcessArchitecture ?? CurrentProcessArchitecture))
				return null;
			try {
				var location = typeof(object).Assembly.Location;
				if (String2.IsNullOrEmpty(location))
					return null;
				// A netstandard build can run on .NET Framework or Mono: the core library must be in
				// shared/Microsoft.NETCore.App/<version>/
				var versionDir = Path.GetDirectoryName(location);
				var fxDir = String2.IsNullOrEmpty(versionDir) ? null : Path.GetDirectoryName(versionDir);
				if (String2.IsNullOrEmpty(fxDir) || !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(fxDir), "Microsoft.NETCore.App"))
					return null;
				var sharedDir = Path.GetDirectoryName(fxDir);
				if (String2.IsNullOrEmpty(sharedDir) || !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(sharedDir), "shared"))
					return null;
				return Path.GetDirectoryName(sharedDir);
			}
			catch (Exception ex) when (ex is ArgumentException || ex is PathTooLongException || ex is NotSupportedException) {
				return null;
			}
#else
			return null;
#endif
		}

#if NETSTANDARD || NETCOREAPP
		static string CurrentProcessArchitecture =>
			RuntimeInformation.ProcessArchitecture switch {
				Architecture.X64 => "x64",
				Architecture.X86 => "x86",
				Architecture.Arm64 => "arm64",
				Architecture.Arm => "arm",
				_ => string.Empty,
			};
#endif

		// The directory of the dotnet executable in PATH (a symbolic link is followed). A dotnet without a shared
		// directory (eg. a shim script of a version manager) is skipped.
		static string? GetDotNetRootFromPath(HostSettings settings) {
			var path = GetSystemEnvironmentVariable(settings, "PATH");
			if (path is null)
				return null;
			var exeName = GetOS(settings) == HostOS.Windows ? "dotnet.exe" : "dotnet";
			foreach (var tmp in path.Split(Path.PathSeparator)) {
				var dir = tmp.Trim().Trim('"');
				if (dir.Length == 0)
					continue;
				try {
					var file = Path.Combine(dir, exeName);
					if (!File.Exists(file))
						continue;
					if (GetOS(settings) != HostOS.Windows && dnlib.IO.RegularFile.GetRealPath(file) is string realFile)
						file = realFile;
					var root = Path.GetDirectoryName(file);
					if (!String2.IsNullOrEmpty(root) && Directory.Exists(Path.Combine(root, "shared")))
						return root;
				}
				catch (ArgumentException) {
				}
				catch (IOException) {
				}
				catch (UnauthorizedAccessException) {
				}
				catch (System.Security.SecurityException) {
				}
				catch (NotSupportedException) {
				}
			}
			return null;
		}
	}
}
