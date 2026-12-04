// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using dnlib.DotNet;
using dnlib.DotNet.DotNetHost;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// How the .NET installation is found on each OS when there's no option and no DOTNET_ROOT variable: the
	/// registered location (/etc/dotnet/install_location, the registry), the default location, the .NET that runs
	/// dnlib, dotnet in PATH. The OS, architectures, registry, /etc/dotnet and PATH are replaced by the tests.
	/// </summary>
	public sealed partial class DotNetAssemblyResolverTests {
		string EtcDir => Path.Combine(temp.Path, "etc");

		// Nothing is found unless a test adds it: the process architecture never matches (the .NET that runs the
		// tests isn't used) and FreeBSD's default location doesn't exist on the test computers
		DotNetAssemblyResolverOptions DiscoveryOptions(string rid, Dictionary<string, string>? systemEnv = null, HostOS os = HostOS.FreeBSD, string osArch = "x64") {
			systemEnv ??= new Dictionary<string, string>();
			return new DotNetAssemblyResolverOptions {
				RuntimeIdentifier = rid,
				EnvironmentVariables = name => null,
				TestHooks = new HostTestHooks {
					OS = os,
					OSArchitecture = osArch,
					ProcessArchitecture = "none",
					InstallLocationDirectory = EtcDir,
					RegistryInstallLocation = arch => null,
					SystemEnvironmentVariables = name => systemEnv.TryGetValue(name, out var value) ? value : null,
				},
			};
		}

		static HostOS ParseOS(string name) => (HostOS)Enum.Parse(typeof(HostOS), name);

		string? FindRoot(DotNetAssemblyResolverOptions options) => Create(WriteFrameworkDependentApp(), options).DotNetRoot;

		[Fact]
		public void NoDotNetInstallationIsFound() => Assert.Null(FindRoot(DiscoveryOptions("freebsd-x64")));

		[Fact]
		public void TheRegisteredInstallLocationIsUsedOnUnix() {
			var x64 = CreateRoot("x64", "8.0.1");
			var any = CreateRoot("any", "8.0.2");
			WriteText(Path.Combine(EtcDir, "install_location"), any + "\nsecond line");
			Assert.Equal(Path.GetFullPath(any), FindRoot(DiscoveryOptions("freebsd-x64")));

			// The architecture's file is used first
			WriteText(Path.Combine(EtcDir, "install_location_x64"), "  " + x64 + "  \n");
			Assert.Equal(Path.GetFullPath(x64), FindRoot(DiscoveryOptions("freebsd-x64")));
			Assert.Equal(Path.GetFullPath(any), FindRoot(DiscoveryOptions("freebsd-arm64")));

			// The architecture's file exists but is empty: the host doesn't read the other file
			WriteText(Path.Combine(EtcDir, "install_location_x64"), "");
			Assert.Null(FindRoot(DiscoveryOptions("freebsd-x64")));
		}

		// The installation is on this computer: an app for another OS (eg. dotnet publish -r win-x64 on Linux) uses
		// this OS's rules. The app's architecture is tried first, then this OS's.
		[Fact]
		public void AnAppForAnotherOSUsesTheDotNetOfThisComputer() {
			var root = CreateRoot("registered", "8.0.1");
			WriteText(Path.Combine(EtcDir, "install_location"), root);
			Assert.Equal(Path.GetFullPath(root), FindRoot(DiscoveryOptions("win-x64")));
			Assert.Equal(Path.GetFullPath(root), FindRoot(DiscoveryOptions("osx-arm64")));
		}

		[Fact]
		public void ThisOSsArchitectureIsUsedIfTheAppsIsNotInstalled() {
			var x64 = CreateRoot("x64", "8.0.1");
			WriteText(Path.Combine(EtcDir, "install_location_x64"), x64);
			WriteText(Path.Combine(EtcDir, "install_location_x86"), Path.Combine(temp.Path, "missing"));
			Assert.Equal(Path.GetFullPath(x64), FindRoot(DiscoveryOptions("freebsd-x86")));
			var x86 = CreateRoot("x86", "8.0.1");
			WriteText(Path.Combine(EtcDir, "install_location_x86"), x86);
			Assert.Equal(Path.GetFullPath(x86), FindRoot(DiscoveryOptions("freebsd-x86")));
		}

		// The host's order for the app's architecture: DOTNET_ROOT_<ARCH>, DOTNET_ROOT(x86), DOTNET_ROOT, the registered and
		// the default location. Only then dnlib tries this OS's architecture.
		[Fact]
		public void TheAppsArchitectureIsSearchedLikeTheHostSearchesIt() {
			var x86 = CreateRoot("x86", "8.0.1");
			var x64 = CreateRoot("x64", "8.0.1");
			var pf86 = CreateRoot("pf86/dotnet", "8.0.1");
			var env = new Dictionary<string, string> { ["DOTNET_ROOT"] = x86, ["DOTNET_ROOT_X64"] = x64 };
			var options = DiscoveryOptions("win-x86", new Dictionary<string, string> { ["ProgramFiles(x86)"] = Path.Combine(temp.Path, "pf86") }, HostOS.Windows, "x64");
			options.EnvironmentVariables = name => env.TryGetValue(name, out var value) ? value : null;
			Assert.Equal(Path.GetFullPath(x86), FindRoot(options));
			// The x86 default location comes before DOTNET_ROOT_X64
			env.Remove("DOTNET_ROOT");
			Assert.Equal(Path.GetFullPath(pf86), FindRoot(options));
			Directory.Delete(pf86, recursive: true);
			Assert.Equal(Path.GetFullPath(x64), FindRoot(options));
		}

		[Fact]
		public void TheRegisteredInstallLocationIsUsedOnWindows() {
			var root = CreateRoot("registered", "8.0.1");
			var options = DiscoveryOptions("win-x64", os: HostOS.Windows);
			options.TestHooks!.RegistryInstallLocation = arch => arch == "x64" ? root : null;
			Assert.Equal(Path.GetFullPath(root), FindRoot(options));
		}

		[Theory]
		[InlineData("win-x64", "x64", "pf64/dotnet")]
		[InlineData("win-x86", "x64", "pf86/dotnet")]
		[InlineData("win-x86", "x86", "pf/dotnet")]
		[InlineData("win-x64", "arm64", "pf64/dotnet/x64")]
		[InlineData("win-arm64", "arm64", "pf64/dotnet")]
		public void TheDefaultInstallLocationIsUsedOnWindows(string rid, string osArch, string expected) {
			foreach (var dir in new[] { "pf64/dotnet", "pf86/dotnet", "pf/dotnet", "pf64/dotnet/x64" })
				CreateRoot(dir, "8.0.1");
			var env = new Dictionary<string, string> {
				["ProgramW6432"] = Path.Combine(temp.Path, osArch == "x86" ? "missing" : "pf64"),
				["ProgramFiles"] = Path.Combine(temp.Path, "pf"),
				["ProgramFiles(x86)"] = Path.Combine(temp.Path, "pf86"),
			};
			if (osArch == "x86")
				env.Remove("ProgramW6432");
			Assert.Equal(Path.GetFullPath(Path.Combine(temp.Path, expected)), FindRoot(DiscoveryOptions(rid, env, HostOS.Windows, osArch)));
		}

		// A 32-bit app on 64-bit Windows: DOTNET_ROOT(x86)
		[Fact]
		public void TheX86DotNetRootVariableIsUsedOnWindows() {
			var x86 = CreateRoot("x86", "8.0.1");
			var options = DiscoveryOptions("win-x86", os: HostOS.Windows);
			options.EnvironmentVariables = name => name == "DOTNET_ROOT(x86)" ? x86 : null;
			Assert.Equal(Path.GetFullPath(x86), FindRoot(options));
		}

		// The last fallback: the directory of dotnet in PATH (a quoted directory too)
		[Theory]
		[InlineData(nameof(HostOS.MacOS), "osx-arm64", "arm64", "dotnet")]
		[InlineData(nameof(HostOS.MacOS), "osx-x64", "arm64", "dotnet")]
		[InlineData(nameof(HostOS.FreeBSD), "freebsd-x64", "x64", "dotnet")]
		[InlineData(nameof(HostOS.Windows), "win-x64", "x64", "dotnet.exe")]
		public void TheDirectoryOfDotNetInPathIsUsed(string osName, string rid, string osArch, string exeName) {
			var os = ParseOS(osName);
			var root = CreateRoot("inpath", "8.0.1");
			File.WriteAllText(Path.Combine(root, exeName), "");
			// A dotnet without a shared directory (eg. a version manager's shim) is skipped
			var shimDir = Path.Combine(temp.Path, "shim");
			Directory.CreateDirectory(shimDir);
			File.WriteAllText(Path.Combine(shimDir, exeName), "");
			var env = new Dictionary<string, string> {
				["PATH"] = string.Join(Path.PathSeparator.ToString(), new[] { "", Path.Combine(temp.Path, "missing"), shimDir, "\"" + root + "\"" }),
				["ProgramFiles"] = Path.Combine(temp.Path, "missing"),
			};
			Assert.Equal(Path.GetFullPath(root), FindRoot(DiscoveryOptions(rid, env, os, osArch)));
			env.Remove("PATH");
			Assert.Null(FindRoot(DiscoveryOptions(rid, env, os, osArch)));
		}

		// Nothing is found if the default locations' variables are missing and no directory in PATH has dotnet
		[Fact]
		public void NothingIsFoundWithoutProgramFilesAndDotNetInPath() {
			var env = new Dictionary<string, string> { ["PATH"] = Path.Combine(temp.Path, "missing") + Path.PathSeparator + temp.Path };
			Assert.Null(FindRoot(DiscoveryOptions("win-x86", env, HostOS.Windows, "x64")));
		}

		// The default location and PATH come from this computer's environment variables
		[Fact]
		public void TheSystemEnvironmentVariablesAreUsed() {
			bool isWindows = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows);
			var os = isWindows ? HostOS.Windows : HostOS.FreeBSD;
			var rid = isWindows ? "win-x64" : "freebsd-x64";
			var expectedOptions = DiscoveryOptions(rid, os: os);
			expectedOptions.TestHooks!.SystemEnvironmentVariables = Environment.GetEnvironmentVariable;
			var expected = FindRoot(expectedOptions);
			var options = DiscoveryOptions(rid, os: os);
			options.TestHooks!.SystemEnvironmentVariables = null;
			Assert.Equal(expected, FindRoot(options));
		}

#if NETCOREAPP
		// /usr/bin/dotnet is often a link to the installation
		[Fact]
		public void ALinkToDotNetInPathIsFollowed() {
			Assert.SkipWhen(OperatingSystem.IsWindows(), "A symbolic link needs more rights on Windows");
			var root = CreateRoot("linked", "8.0.1");
			File.WriteAllText(Path.Combine(root, "dotnet"), "");
			var bin = Path.Combine(temp.Path, "bin");
			Directory.CreateDirectory(bin);
			File.CreateSymbolicLink(Path.Combine(bin, "dotnet"), Path.Combine(root, "dotnet"));
			var env = new Dictionary<string, string> { ["PATH"] = bin };
			Assert.Equal(Path.GetFullPath(root), FindRoot(DiscoveryOptions("freebsd-x64", env)));
		}

		// The .NET that runs dnlib (here: the tests) if it has the app's architecture
		[Fact]
		public void TheDotNetThatRunsDnlibIsUsed() {
			var arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
			var options = DiscoveryOptions("freebsd-" + arch);
			options.TestHooks!.ProcessArchitecture = null;
			var expected = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", ".."));
			Assert.Equal(expected.TrimEnd(Path.DirectorySeparatorChar), FindRoot(options)?.TrimEnd(Path.DirectorySeparatorChar));
		}
#endif

		// Without a RID option: this OS's portable RID and the app's architecture (AnyCPU: the OS's)
		[Theory]
		[InlineData(nameof(HostOS.Windows), "x86", "win-x86")]
		[InlineData(nameof(HostOS.MacOS), "arm64", "osx-arm64")]
		[InlineData(nameof(HostOS.Linux), "x64", "linux-x64")]
		[InlineData(nameof(HostOS.FreeBSD), "x64", "freebsd-x64")]
		[InlineData(nameof(HostOS.Other), "x64", "unix-x64")]
		public void TheDefaultRidIsThisOSAndArchitecture(string osName, string osArch, string expected) {
			var os = ParseOS(osName);
			var options = DiscoveryOptions("unused", os: os, osArch: osArch);
			options.RuntimeIdentifier = null;
			// Not this computer's .NET: a distro's .NET has its own RID (eg. arch-x64)
			options.DotNetRoot = Root;
			Assert.Equal(expected, Create(WriteFrameworkDependentApp(), options).RuntimeIdentifier);
		}

		[Theory]
		[InlineData(dnlib.PE.Machine.I386, true, "linux-x86")]
		[InlineData(dnlib.PE.Machine.I386, false, "linux-s390x")]
		[InlineData(dnlib.PE.Machine.ARMNT, false, "linux-arm")]
		[InlineData(dnlib.PE.Machine.IA64, false, "linux-s390x")]
		public void TheArchitectureOfA32BitAppIsUsed(dnlib.PE.Machine machine, bool is32BitRequired, string expected) {
			Directory.CreateDirectory(AppDir);
			var path = Path.Combine(AppDir, "App.dll");
			var module = new ModuleDefUser("App.dll") { Kind = ModuleKind.Dll, Machine = machine, Is32BitRequired = is32BitRequired };
			new AssemblyDefUser("App").Modules.Add(module);
			module.Write(path);
			var options = DiscoveryOptions("unused", os: HostOS.Linux, osArch: "s390x");
			options.RuntimeIdentifier = null;
			Assert.Equal(expected, Create(path, options).RuntimeIdentifier);
		}
	}
}
