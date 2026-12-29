// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// The environment variables of the .NET host and how the .NET installation is found
	/// </summary>
	public sealed partial class DotNetAssemblyResolverTests {
		DotNetAssemblyResolverOptions EnvOptions(Dictionary<string, string> env, string? rid = "linux-x64") => new() {
			RuntimeIdentifier = rid,
			EnvironmentVariables = name => env.TryGetValue(name, out var value) ? value : null,
		};

		string CreateRoot(string name, string version) {
			var root = Path.Combine(temp.Path, name);
			var dir = Path.Combine(root, "shared", NetCoreApp, version);
			Directory.CreateDirectory(dir);
			File.WriteAllText(Path.Combine(dir, NetCoreApp + ".deps.json"), "{\"runtimeTarget\": \"t\", \"targets\": {\"t\": {}}, \"libraries\": {}}");
			return root;
		}

		[Fact]
		public void TheArchitectureSpecificDotNetRootVariableIsUsedFirst() {
			var x64 = CreateRoot("x64", "8.0.1");
			var arm64 = CreateRoot("arm64", "8.0.2");
			var any = CreateRoot("any", "8.0.3");
			var app = WriteFrameworkDependentApp();
			var env = new Dictionary<string, string> { ["DOTNET_ROOT_X64"] = x64, ["DOTNET_ROOT_ARM64"] = arm64, ["DOTNET_ROOT"] = any };

			Assert.Equal(Path.GetFullPath(x64), Create(app, EnvOptions(env)).DotNetRoot);
			Assert.Equal(Path.GetFullPath(arm64), Create(app, EnvOptions(env, "linux-arm64")).DotNetRoot);
			Assert.Equal("Microsoft.NETCore.App 8.0.2", Fx(Create(app, EnvOptions(env, "linux-arm64"))));
			env.Remove("DOTNET_ROOT_X64");
			Assert.Equal(Path.GetFullPath(any), Create(app, EnvOptions(env)).DotNetRoot);
			// The option wins
			var options = EnvOptions(env);
			options.DotNetRoot = x64;
			Assert.Equal(Path.GetFullPath(x64), Create(app, options).DotNetRoot);
		}

		// The host stops at the first directory, dnlib skips a directory without frameworks
		[Fact]
		public void ADotNetRootWithoutFrameworksIsSkipped() {
			var any = CreateRoot("any", "8.0.3");
			var app = WriteFrameworkDependentApp();
			var env = new Dictionary<string, string> { ["DOTNET_ROOT_X64"] = Path.Combine(temp.Path, "empty"), ["DOTNET_ROOT"] = any };
			Assert.Equal(Path.GetFullPath(any), Create(app, EnvOptions(env)).DotNetRoot);
		}

		[Fact]
		public void TheRollForwardVariablesAreUsed() {
			AddNetCoreApp("8.0.1");
			AddNetCoreApp("8.0.11");
			AddNetCoreApp("9.0.0");
			AddNetCoreApp("10.0.0-rc.1");
			var app = WriteFrameworkDependentApp("8.0.0");
			var env = new Dictionary<string, string> { ["DOTNET_ROOT"] = Root, ["DOTNET_ROLL_FORWARD"] = "LatestMajor" };

			Assert.Equal("Microsoft.NETCore.App 9.0.0", Fx(Create(app, EnvOptions(env))));
			env["DOTNET_ROLL_FORWARD_TO_PRERELEASE"] = "1";
			Assert.Equal("Microsoft.NETCore.App 10.0.0-rc.1", Fx(Create(app, EnvOptions(env))));
			var options = EnvOptions(env);
			options.RollForwardToPrerelease = false;
			Assert.Equal("Microsoft.NETCore.App 9.0.0", Fx(Create(app, options)));
			options.RollForward = DotNetRollForward.Minor;
			Assert.Equal("Microsoft.NETCore.App 8.0.11", Fx(Create(app, options)));

			env.Remove("DOTNET_ROLL_FORWARD");
			env["DOTNET_DISABLE_RUNTIME_VERSIONS"] = "8.0.11;9.0.0";
			Assert.Equal("Microsoft.NETCore.App 8.0.1", Fx(Create(app, EnvOptions(env))));

			// An invalid value: the host fails, dnlib ignores the runtimeconfig.json file
			env["DOTNET_ROLL_FORWARD"] = "Sometimes";
			Assert.True(Create(app, EnvOptions(env)).IsTargetFrameworkGuess);
		}

		[Fact]
		public void TheRuntimeIdVariableSelectsTheRidSpecificAsset() {
			AddNetCoreApp("8.0.1");
			WriteAppDeps(RidPackage, RidLibrary);
			var app = WriteFrameworkDependentApp();
			var env = new Dictionary<string, string> { ["DOTNET_ROOT"] = Root, ["DOTNET_RUNTIME_ID"] = "win" };
			// No RID option: this computer's RID list with DOTNET_RUNTIME_ID first
			Assert.Contains("app/runtimes/win/lib/net8.0/Ports.dll", RelTpa(Create(app, EnvOptions(env, rid: null))));

			var options = EnvOptions(env);
			options.UseEnvironmentVariables = false;
			options.DotNetRoot = Root;
			Assert.Contains("app/runtimes/linux/lib/net8.0/Ports.dll", RelTpa(Create(app, options)));
		}

		// System.Runtime.Loader.UseRidGraph: the RID graph of the root framework's deps.json is used
		[Fact]
		public void TheRidGraphIsUsedIfTheAppAsksForIt() {
			var dir = Path.Combine(Root, "shared", NetCoreApp, "8.0.1");
			Directory.CreateDirectory(dir);
			File.WriteAllText(Path.Combine(dir, NetCoreApp + ".deps.json"), @"{""runtimeTarget"": ""t"", ""targets"": {""t"": {}}, ""libraries"": {},
				""runtimes"": {""linux-x64"": [""linux"", ""my-unix"", ""any""]}}");
			WriteAppDeps(@"""Ports/8.0.0"": { ""runtimeTargets"": {
				""runtimes/my-unix/lib/net8.0/Ports.dll"": { ""rid"": ""my-unix"", ""assetType"": ""runtime"" },
				""runtimes/unix/lib/net8.0/Ports.dll"": { ""rid"": ""unix"", ""assetType"": ""runtime"" } } }", RidLibrary);
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""framework"": {{""name"": {Json(NetCoreApp)}, ""version"": ""8.0.0""}},
				""configProperties"": {{""System.Runtime.Loader.UseRidGraph"": true}}}}}}");
			Assert.Contains("app/runtimes/my-unix/lib/net8.0/Ports.dll", RelTpa(Create(app)));
		}

		// The host merges the frameworks' configProperties with the app's (the app's win): a framework can turn on the
		// RID graph
		[Theory]
		[InlineData(null, true)]
		[InlineData("false", false)]
		public void AFrameworkCanAskForTheRidGraph(string? appValue, bool isUsed) {
			var dir = Path.Combine(Root, "shared", NetCoreApp, "8.0.1");
			Directory.CreateDirectory(dir);
			File.WriteAllText(Path.Combine(dir, NetCoreApp + ".deps.json"), @"{""runtimeTarget"": ""t"", ""targets"": {""t"": {}}, ""libraries"": {},
				""runtimes"": {""linux-x64"": [""linux"", ""my-unix"", ""any""]}}");
			File.WriteAllText(Path.Combine(dir, NetCoreApp + ".runtimeconfig.json"), @"{""runtimeOptions"": {""configProperties"": {""System.Runtime.Loader.UseRidGraph"": true}}}");
			WriteAppDeps(@"""Ports/8.0.0"": { ""runtimeTargets"": {
				""runtimes/my-unix/lib/net8.0/Ports.dll"": { ""rid"": ""my-unix"", ""assetType"": ""runtime"" },
				""runtimes/unix/lib/net8.0/Ports.dll"": { ""rid"": ""unix"", ""assetType"": ""runtime"" } } }", RidLibrary);
			var props = appValue is null ? "" : $@", ""configProperties"": {{""System.Runtime.Loader.UseRidGraph"": {appValue}}}";
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""framework"": {{""name"": {Json(NetCoreApp)}, ""version"": ""8.0.0""}}{props}}}}}");
			Assert.Contains($"app/runtimes/{(isUsed ? "my-unix" : "unix")}/lib/net8.0/Ports.dll", RelTpa(Create(app)));
		}

		// .NET 7 and older always use the RID graph (.NET 8 and later only if the app asks for it). Old packages have assets
		// with versioned RIDs or a distro's RID that only the graph has.
		// Fixed in this commit: the graph was only used if the app asked for it
		[Theory]
		[InlineData("7.0.20", "win-x64", null, "win7")]
		[InlineData("8.0.1", "win-x64", null, null)]
		[InlineData("7.0.20", "linux-x64", null, "unix")]
		[InlineData("7.0.20", null, null, "my-distro")]
		[InlineData("8.0.1", null, null, "unix")]
		// An app that was published for another OS is resolved like on that OS
		[InlineData("7.0.20", null, "win-x64", "win7")]
		// The graph doesn't have the RID: the RIDs that .NET 8 and later use
		[InlineData("7.0.20", "osx-x64", null, "unix")]
		public void TheRidGraphIsAlwaysUsedByOldRuntimes(string runtimeVersion, string? rid, string? targetRid, string? expected) {
			var dir = Path.Combine(Root, "shared", NetCoreApp, runtimeVersion);
			Directory.CreateDirectory(dir);
			File.WriteAllText(Path.Combine(dir, NetCoreApp + ".deps.json"), @"{""runtimeTarget"": ""t"", ""targets"": {""t"": {}}, ""libraries"": {}, ""runtimes"": {
				""win10-x64"": [""win10"", ""win7-x64"", ""win7"", ""win-x64"", ""win"", ""any""], ""win-x64"": [""win"", ""any""],
				""my-distro.1-x64"": [""my-distro.1"", ""my-distro"", ""linux-x64"", ""linux"", ""unix"", ""any""], ""linux-x64"": [""linux"", ""unix"", ""any""]}}");
			WriteAppDeps(@"""Ports/7.0.0"": { ""runtime"": { ""lib/net7.0/Ports.dll"": {} }, ""runtimeTargets"": {
				""runtimes/win7/lib/net7.0/Ports.dll"": { ""rid"": ""win7"", ""assetType"": ""runtime"" },
				""runtimes/my-distro/lib/net7.0/Ports.dll"": { ""rid"": ""my-distro"", ""assetType"": ""runtime"" },
				""runtimes/unix/lib/net7.0/Ports.dll"": { ""rid"": ""unix"", ""assetType"": ""runtime"" } } }",
				@"""Ports/7.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }",
				target: ".NETCoreApp,Version=v7.0" + (targetRid is null ? "" : "/" + targetRid));
			var osReleaseFile = Path.Combine(temp.Path, "os-release");
			File.WriteAllText(osReleaseFile, "ID=my-distro\nVERSION_ID=1");
			var options = Options(rid);
			options.TestHooks = new dnlib.DotNet.DotNetHost.HostTestHooks { OS = dnlib.DotNet.DotNetHost.HostOS.Linux, OSArchitecture = "x64", OSReleaseFile = osReleaseFile };
			var r = Create(WriteFrameworkDependentApp(runtimeVersion), options);
			Assert.Equal(NetCoreApp + " " + runtimeVersion, Fx(r));
			Assert.Equal(expected is null ? "app/Ports.dll" : $"app/runtimes/{expected}/lib/net7.0/Ports.dll",
				Assert.Single(RelTpa(r), a => a.EndsWith("/Ports.dll", StringComparison.Ordinal)));
		}

		// If the graph doesn't have this computer's RID and the RID that's built into the host (always win10 on Windows), the
		// host only uses assets with exactly the latter
		[Theory]
		[InlineData("7.0.20", @"""win10-x64"": [""win7"", ""win""], ""win-x64"": [""win""]", null, "win7")]
		[InlineData("7.0.20", @"""win-x64"": [""win""]", null, "win10-x64")]
		[InlineData("7.0.20", "", null, "win10-x64")]
		[InlineData("7.0.20", @"""win10-x64"": [""win7"", ""win""], ""win-x64"": [""win""]", "win-x64", "win")]
		[InlineData("7.0.20", @"""win10-x64"": [""win7"", ""win""], ""win-x64"": [""win""]", "unknown", "win7")]
		[InlineData("8.0.1", "", null, "win")]
		public void OnlyTheRidOfTheHostIsUsedIfTheRidGraphDoesNotHaveIt(string runtimeVersion, string graph, string? envRid, string expected) {
			var dir = Path.Combine(Root, "shared", NetCoreApp, runtimeVersion);
			Directory.CreateDirectory(dir);
			File.WriteAllText(Path.Combine(dir, NetCoreApp + ".deps.json"), @"{""runtimeTarget"": ""t"", ""targets"": {""t"": {}}, ""libraries"": {}, ""runtimes"": {" + graph + "}}");
			WriteAppDeps(@"""Ports/7.0.0"": { ""runtimeTargets"": {
				""runtimes/win10-x64/lib/net7.0/Exact.dll"": { ""rid"": ""win10-x64"", ""assetType"": ""runtime"" } } },
				""Ports2/7.0.0"": { ""runtimeTargets"": {
				""runtimes/win7/lib/net7.0/Ports.dll"": { ""rid"": ""win7"", ""assetType"": ""runtime"" },
				""runtimes/win/lib/net7.0/Ports.dll"": { ""rid"": ""win"", ""assetType"": ""runtime"" } } }",
				@"""Ports/7.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }, ""Ports2/7.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }");
			var options = new DotNetAssemblyResolverOptions {
				DotNetRoot = Root,
				EnvironmentVariables = name => name == "DOTNET_RUNTIME_ID" ? envRid : null,
				TestHooks = new dnlib.DotNet.DotNetHost.HostTestHooks { OS = dnlib.DotNet.DotNetHost.HostOS.Windows, OSArchitecture = "x64" },
			};
			var tpa = RelTpa(Create(WriteFrameworkDependentApp(runtimeVersion), options)).Where(a => a.StartsWith("app/runtimes/", StringComparison.Ordinal)).ToArray();
			Assert.Equal(expected == "win10-x64", !tpa.Any(a => a.EndsWith("/Ports.dll", StringComparison.Ordinal)));
			if (expected == "win10-x64")
				Assert.Equal(new[] { "app/runtimes/win10-x64/lib/net7.0/Exact.dll" }, tpa);
			else
				Assert.Contains($"app/runtimes/{expected}/lib/net7.0/Ports.dll", tpa);
		}

		// The RID option is the computer the app runs on: this computer's DOTNET_RUNTIME_ID isn't used
		[Fact]
		public void TheRuntimeIdVariableIsNotUsedIfTheRidOptionIsSet() {
			AddNetCoreApp("8.0.1");
			WriteAppDeps(RidPackage, RidLibrary);
			var app = WriteFrameworkDependentApp();
			var env = new Dictionary<string, string> { ["DOTNET_ROOT"] = Root, ["DOTNET_RUNTIME_ID"] = "linux" };
			Assert.Contains("app/runtimes/win/lib/net8.0/Ports.dll", RelTpa(Create(app, EnvOptions(env, "win-x64"))));
		}

		// The RID graph: DOTNET_RUNTIME_ID, else this computer's distro RID (/etc/os-release); the portable RID if
		// it's not in the graph
		[Theory]
		[InlineData("my-distro.1-x64", null, "my-distro")]
		[InlineData("unknown-x64", null, "portable")]
		[InlineData(null, "ID=my-distro\nVERSION_ID=\"1\"", "my-distro")]
		[InlineData(null, "ID=other\nVERSION_ID=1", "portable")]
		public void TheRidGraphUsesTheRidOfThisComputer(string? envRid, string? osRelease, string expected) {
			var dir = Path.Combine(Root, "shared", NetCoreApp, "8.0.1");
			Directory.CreateDirectory(dir);
			File.WriteAllText(Path.Combine(dir, NetCoreApp + ".deps.json"), @"{""runtimeTarget"": ""t"", ""targets"": {""t"": {}}, ""libraries"": {},
				""runtimes"": {""my-distro.1-x64"": [""my-distro"", ""any""], ""linux-x64"": [""portable"", ""any""]}}");
			WriteAppDeps(@"""Ports/8.0.0"": { ""runtimeTargets"": {
				""runtimes/my-distro/lib/net8.0/Ports.dll"": { ""rid"": ""my-distro"", ""assetType"": ""runtime"" },
				""runtimes/portable/lib/net8.0/Ports.dll"": { ""rid"": ""portable"", ""assetType"": ""runtime"" } } }", RidLibrary);
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""framework"": {{""name"": {Json(NetCoreApp)}, ""version"": ""8.0.0""}},
				""configProperties"": {{""System.Runtime.Loader.UseRidGraph"": ""True""}}}}}}");
			var osReleaseFile = Path.Combine(temp.Path, "os-release");
			if (osRelease is not null)
				File.WriteAllText(osReleaseFile, osRelease);
			var options = new DotNetAssemblyResolverOptions {
				DotNetRoot = Root,
				EnvironmentVariables = name => name == "DOTNET_RUNTIME_ID" ? envRid : null,
				TestHooks = new dnlib.DotNet.DotNetHost.HostTestHooks { OS = dnlib.DotNet.DotNetHost.HostOS.Linux, OSArchitecture = "x64", OSReleaseFile = osReleaseFile },
			};
			Assert.Contains($"app/runtimes/{expected}/lib/net8.0/Ports.dll", RelTpa(Create(app, options)));
		}

		// The RID graph: if this computer's RID isn't in the graph, the host uses its own RID: a distro's .NET's (eg.
		// arch-x64, it's in the root framework's deps.json), not linux-x64
		[Theory]
		[InlineData("arch-x64", "unix")]
		[InlineData("linux-x64", "portable")]
		public void TheRidGraphFallsBackToTheRidOfTheHost(string fxRid, string expected) {
			var dir = Path.Combine(Root, "shared", NetCoreApp, "8.0.1");
			Directory.CreateDirectory(dir);
			File.WriteAllText(Path.Combine(dir, NetCoreApp + ".deps.json"), $@"{{""runtimeTarget"": {{""name"": "".NETCoreApp,Version=v8.0/{fxRid}""}}, ""targets"": {{}}, ""libraries"": {{}},
				""runtimes"": {{""arch-x64"": [""arch"", ""linux-x64"", ""linux"", ""unix-x64"", ""unix"", ""any""], ""linux-x64"": [""portable"", ""any""]}}}}");
			WriteAppDeps(@"""Ports/8.0.0"": { ""runtimeTargets"": {
				""runtimes/unix/lib/net8.0/Ports.dll"": { ""rid"": ""unix"", ""assetType"": ""runtime"" },
				""runtimes/portable/lib/net8.0/Ports.dll"": { ""rid"": ""portable"", ""assetType"": ""runtime"" } } }", RidLibrary);
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""framework"": {{""name"": {Json(NetCoreApp)}, ""version"": ""8.0.0""}},
				""configProperties"": {{""System.Runtime.Loader.UseRidGraph"": true}}}}}}");
			var osReleaseFile = Path.Combine(temp.Path, "os-release");
			File.WriteAllText(osReleaseFile, "ID=other\nVERSION_ID=1");
			var options = new DotNetAssemblyResolverOptions {
				DotNetRoot = Root,
				UseEnvironmentVariables = false,
				TestHooks = new dnlib.DotNet.DotNetHost.HostTestHooks { OS = dnlib.DotNet.DotNetHost.HostOS.Linux, OSArchitecture = "x64", OSReleaseFile = osReleaseFile },
			};
			Assert.Contains($"app/runtimes/{expected}/lib/net8.0/Ports.dll", RelTpa(Create(app, options)));
		}

		[Theory]
		[InlineData("ID=ubuntu\nVERSION_ID=\"22.04\"", "ubuntu.22.04")]
		[InlineData("NAME=x\nID='rhel'\nVERSION_ID=\"9.4\"", "rhel.9")]
		[InlineData("ID=alpine\nVERSION_ID=3.20.1", "alpine.3.20")]
		[InlineData("ID=rocky\nVERSION_ID=9.3", "rocky.9")]
		[InlineData("ID=arch\nBUILD_ID=rolling", "arch")]
		[InlineData("ID=x\nVERSION_ID=1.0-beta", "x")]
		[InlineData("VERSION_ID=1", ".1")]
		[InlineData("", "")]
		[InlineData("NAME=x\n\nID=ubuntu\nVERSION_ID=1", "")]
		// A line with only \r isn't empty for the host
		[InlineData("NAME=x\r\n\r\nID=ubuntu\nVERSION_ID=1", "ubuntu.1")]
		public void TheDistroRidIsReadLikeTheHostReadsIt(string osRelease, string expected) {
			var file = Path.Combine(temp.Path, "os-release");
			File.WriteAllText(file, osRelease);
			Assert.Equal(expected, dnlib.DotNet.DotNetHost.HostEnvironment.ReadLinuxOSRid(file));
			Assert.Equal("", dnlib.DotNet.DotNetHost.HostEnvironment.ReadLinuxOSRid(Path.Combine(temp.Path, "missing")));
		}

		// A distro's .NET (eg. Arch, Fedora) has its own RID (the root framework's deps.json has it): the host uses
		// its assets first (the host's RID list is built into it: arch-x64, arch, linux-x64, linux, ...)
		[Theory]
		[InlineData("arch-x64", null, "arch-x64", "arch-x64")]
		[InlineData("linux-x64", null, "linux-x64", "linux-x64")]
		// The RID option is the computer the app runs on
		[InlineData("arch-x64", "linux-x64", "linux-x64", "linux-x64")]
		// The host ignores the app's RID (the app was published for linux-x64)
		[InlineData("arch-x64", null, "arch-x64", "arch-x64", "linux-x64")]
		// An app published for another OS (or libc) is resolved like on that OS
		[InlineData("arch-x64", null, "linux-musl-x64", "linux-x64", "linux-musl-x64")]
		// A RID option without an architecture gets the app's (linux-x64 assets are used)
		[InlineData("arch-x64", "linux", "linux", "linux-x64")]
		// Another architecture or OS isn't this computer's
		[InlineData("arch-arm64", null, "linux-x64", "linux-x64")]
		[InlineData("win-x64", null, "linux-x64", "linux-x64")]
		public void ADistrosDotNetUsesItsRidFirst(string fxRid, string? ridOption, string expectedRid, string expectedAssetRid, string? appRid = null) {
			AddNetCoreApp("8.0.1");
			var fxDeps = Path.Combine(Root, "shared", NetCoreApp, "8.0.1", NetCoreApp + ".deps.json");
			File.WriteAllText(fxDeps, File.ReadAllText(fxDeps).Replace("linux-x64", fxRid));
			WriteAppDeps(@"""Ports/8.0.0"": { ""runtimeTargets"": {
				""runtimes/arch-x64/lib/net8.0/Ports.dll"": { ""rid"": ""arch-x64"", ""assetType"": ""runtime"" },
				""runtimes/linux-x64/lib/net8.0/Ports.dll"": { ""rid"": ""linux-x64"", ""assetType"": ""runtime"" } } }", RidLibrary,
				target: appRid is null ? ".NETCoreApp,Version=v8.0" : ".NETCoreApp,Version=v8.0/" + appRid);
			var app = WriteFrameworkDependentApp();
			var options = new DotNetAssemblyResolverOptions {
				DotNetRoot = Root,
				RuntimeIdentifier = ridOption,
				UseEnvironmentVariables = false,
				TestHooks = new dnlib.DotNet.DotNetHost.HostTestHooks { OS = dnlib.DotNet.DotNetHost.HostOS.Linux, OSArchitecture = "x64" },
			};
			var r = Create(app, options);
			Assert.Equal(expectedRid, r.RuntimeIdentifier);
			Assert.Contains($"app/runtimes/{expectedAssetRid}/lib/net8.0/Ports.dll", RelTpa(r));
		}

		// The libc that the process uses, not any ld-musl file
		[Theory]
		[InlineData("7f00-7f01 r-xp 00000000 08:01 1 /usr/lib/x86_64-linux-gnu/libc.so.6", false)]
		[InlineData("7f00-7f01 r-xp 00000000 08:01 1 /lib/ld-musl-x86_64.so.1", true)]
		[InlineData("7f00-7f01 r-xp 00000000 08:01 1 /home/x/ld-musl-not/libc.so.6", false)]
		[InlineData("7f00-7f01 r-xp 00000000 08:01 1 /lib/ld-musl-x86_64.so.1 (deleted)", true)]
		[InlineData("7f00-7f01 r-xp 00000000 08:01 1 /usr/lib/libc.so", true)]
		[InlineData("7f00-7f01 r-xp 00000000 08:01 1 /usr/lib/libc.so (deleted)", true)]
		[InlineData("7f00-7f01 r-xp 00000000 08:01 1 /usr/lib/x86_64-linux-gnu/libc.so.6 (deleted)", false)]
		[InlineData("7f00-7f01 r-xp 00000000 08:01 1 /usr/lib/x86_64-linux-gnu/libc-2.31.so", false)]
		public void MuslIsTheLibcOfTheProcess(string maps, bool expected) {
			var file = Path.Combine(temp.Path, "maps");
			File.WriteAllText(file, "55e0-55e1 r--p 00000000 08:01 2 /usr/bin/dotnet\n" + maps + "\n");
			Assert.Equal(expected, dnlib.DotNet.DotNetHost.HostEnvironment.IsMuslCore(file));
			Assert.False(dnlib.DotNet.DotNetHost.HostEnvironment.IsMuslCore(Path.Combine(temp.Path, "missing")));
		}

		// A value that isn't an integer that fits in an int is ignored (the default is Minor)
		[Theory]
		[InlineData("2", true)]
		[InlineData(" +2 ", true)]
		[InlineData("1", false)]
		[InlineData("2abc", false)]
		[InlineData("x", false)]
		[InlineData("4294967298", false)]
		[InlineData("-4294967294", false)]
		public void TheRollForwardOnNoCandidateFxVariableMustBeAnInteger(string value, bool isMajor) {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp("7.0.0");
			var options = new DotNetAssemblyResolverOptions {
				DotNetRoot = Root,
				EnvironmentVariables = name => name == "DOTNET_ROLL_FORWARD_ON_NO_CANDIDATE_FX" ? value : null,
				TestHooks = new dnlib.DotNet.DotNetHost.HostTestHooks { OS = dnlib.DotNet.DotNetHost.HostOS.Linux, OSArchitecture = "x64" },
			};
			Assert.Equal(isMajor, Create(app, options).Frameworks[0].IsRollForwardMatch);
		}

#if NETCOREAPP
		// No option and no variable: the default location, else the .NET that runs the tests
		[Fact]
		public void TheDotNetInstallationIsFoundWithoutAnOption() {
			var app = WriteFrameworkDependentApp("8.0.0", "LatestMajor");
			var r = Create(app, EnvOptions([], System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier));
			Assert.NotNull(r.DotNetRoot);
			Assert.True(Directory.Exists(Path.Combine(r.DotNetRoot, "shared", NetCoreApp)));
			Assert.NotEmpty(r.Frameworks);
			Assert.NotNull(r.Resolve(new AssemblyRefUser("System.Runtime"), null));
		}
#endif

		// The architecture of the app's module is used if there's no RID
		[Theory]
		[InlineData("x64")]
		[InlineData("arm64")]
		public void TheArchitectureOfTheAppIsUsed(string arch) {
			Directory.CreateDirectory(AppDir);
			var path = Path.Combine(AppDir, "App.dll");
			var module = new ModuleDefUser("App.dll") { Kind = ModuleKind.Dll, Machine = arch == "x64" ? dnlib.PE.Machine.AMD64 : dnlib.PE.Machine.ARM64 };
			new AssemblyDefUser("App").Modules.Add(module);
			module.Write(path);
			var r = Create(path, Options(rid: null));
			Assert.EndsWith("-" + arch, r.RuntimeIdentifier, StringComparison.Ordinal);
		}
	}
}
