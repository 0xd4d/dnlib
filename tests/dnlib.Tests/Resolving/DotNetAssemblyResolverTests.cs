// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using dnlib.DotNet;
using dnlib.IO;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// <see cref="DotNetAssemblyResolver"/> with made-up .NET installations and apps: the frameworks it picks, the
	/// assemblies of the app's and the frameworks' deps.json files (like the .NET host's TPA list), and the
	/// assemblies it resolves (like the runtime's binder). The real host is compared in <see cref="DotNetHostComparisonTests"/>.
	/// </summary>
	public sealed partial class DotNetAssemblyResolverTests : IDisposable {
		const string NetCoreApp = "Microsoft.NETCore.App";
		const string AspNetCoreApp = "Microsoft.AspNetCore.App";

		readonly TempDirectory temp = new();
		string Root => Path.Combine(temp.Path, "dotnet");
		string AppDir => Path.Combine(temp.Path, "app");

		public void Dispose() => temp.Dispose();

		static readonly Dictionary<string, byte[]> images = [];

		// An assembly with a name and version (and maybe culture). Compiled once per process.
		static byte[] GetImage(string name, string version, string? culture = null) {
			var key = name + "," + version + "," + culture;
			lock (images) {
				if (!images.TryGetValue(key, out var image)) {
					var source = $"[assembly: System.Reflection.AssemblyVersion(\"{version}\")]";
					if (culture is not null)
						source += $"[assembly: System.Reflection.AssemblyCulture(\"{culture}\")]";
					source += "public class C { }";
					images[key] = image = CSharpCompiler.Compile(source, new CSharpCompilerOptions { AssemblyName = name }).Image;
				}
				return image;
			}
		}

		static void WriteAssembly(string path, string name, string version, string? culture = null) {
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllBytes(path, GetImage(name, version, culture));
		}

		static void WriteText(string path, string text) {
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllText(path, text);
		}

		static string Json(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

		// A framework in the fake .NET root: shared/<name>/<version>/ with a deps.json listing the assemblies,
		// and a runtimeconfig.json if it references other frameworks
		void AddFramework(string name, string version, (string name, string asmVersion)[] assemblies, (string name, string version)[]? references = null, bool writeFiles = true) {
			var dir = Path.Combine(Path.Combine(Path.Combine(Root, "shared"), name), version);
			Directory.CreateDirectory(dir);
			var lib = $"{name}.Runtime.linux-x64/{version}";
			var runtime = string.Join(",", assemblies.Select(a => $"{Json(a.name + ".dll")}: {{\"assemblyVersion\": {Json(a.asmVersion)}, \"fileVersion\": {Json(a.asmVersion)}}}"));
			var native = name == NetCoreApp ? ", \"native\": {\"libcoreclr.so\": {}}" : "";
			WriteText(Path.Combine(dir, name + ".deps.json"), $@"{{
  ""runtimeTarget"": {{ ""name"": "".NETCoreApp,Version=v8.0/linux-x64"" }},
  ""targets"": {{ "".NETCoreApp,Version=v8.0/linux-x64"": {{ {Json(lib)}: {{ ""runtime"": {{ {runtime} }}{native} }} }} }},
  ""libraries"": {{ {Json(lib)}: {{ ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }} }}
}}");
			if (references is not null) {
				var fx = string.Join(",", references.Select(r => $"{{\"name\": {Json(r.name)}, \"version\": {Json(r.version)}}}"));
				WriteText(Path.Combine(dir, name + ".runtimeconfig.json"), $"{{\"runtimeOptions\": {{\"frameworks\": [{fx}]}}}}");
			}
			if (writeFiles) {
				foreach (var a in assemblies)
					WriteAssembly(Path.Combine(dir, a.name + ".dll"), a.name, a.asmVersion);
				if (name == NetCoreApp)
					WriteAssembly(Path.Combine(dir, "System.Private.CoreLib.dll"), "System.Private.CoreLib", "8.0.0.0");
			}
		}

		void AddNetCoreApp(string version, string asmVersion = "8.0.0.0") =>
			AddFramework(NetCoreApp, version, [("System.Runtime", asmVersion), ("System.Text.Json", asmVersion), ("mscorlib", "4.0.0.0")]);

		string WriteRuntimeConfig(string json, string appName = "App") {
			var path = Path.Combine(AppDir, appName + ".runtimeconfig.json");
			WriteText(path, json);
			var appPath = Path.Combine(AppDir, appName + ".dll");
			if (!File.Exists(appPath))
				WriteAssembly(appPath, appName, "1.0.0.0");
			return appPath;
		}

		string WriteFrameworkDependentApp(string version = "8.0.0", string? rollForward = null, string name = NetCoreApp, string appName = "App") {
			var rf = rollForward is null ? "" : $", \"rollForward\": {Json(rollForward)}";
			return WriteRuntimeConfig($"{{\"runtimeOptions\": {{\"tfm\": \"net8.0\", \"framework\": {{\"name\": {Json(name)}, \"version\": {Json(version)}{rf}}}}}}}", appName);
		}

		// The app's deps.json: the app (a project) and packages with their assets
		void WriteAppDeps(string packagesJson, string librariesJson, string appName = "App", string target = ".NETCoreApp,Version=v8.0") {
			WriteText(Path.Combine(AppDir, appName + ".deps.json"), $@"{{
  ""runtimeTarget"": {{ ""name"": {Json(target)} }},
  ""targets"": {{ {Json(target)}: {{
    {Json(appName + "/1.0.0")}: {{ ""runtime"": {{ {Json(appName + ".dll")}: {{}} }} }}{(packagesJson.Length == 0 ? "" : ",")}
    {packagesJson}
  }} }},
  ""libraries"": {{
    {Json(appName + "/1.0.0")}: {{ ""type"": ""project"", ""serviceable"": false, ""sha512"": """" }}{(librariesJson.Length == 0 ? "" : ",")}
    {librariesJson}
  }}
}}");
		}

		DotNetAssemblyResolverOptions Options(string? rid = "linux-x64") => new() {
			DotNetRoot = Root,
			RuntimeIdentifier = rid,
			UseEnvironmentVariables = false,
		};

		DotNetAssemblyResolver Create(string path, DotNetAssemblyResolverOptions? options = null) => new(path, options ?? Options());

		static string Fx(DotNetAssemblyResolver r) => string.Join(";", r.Frameworks.Select(a => $"{a.Name} {a.Version}{(a.IsRollForwardMatch ? "" : " (closest)")}"));

		string Rel(string path) => path.Substring(temp.Path.Length + 1).Replace('\\', '/');

		IEnumerable<string> RelTpa(DotNetAssemblyResolver r) => r.AssemblyPaths.Select(Rel).OrderBy(a => a, StringComparer.Ordinal);

		[Fact]
		public void TheLatestPatchOfTheRequestedVersionIsUsed() {
			AddNetCoreApp("8.0.1");
			AddNetCoreApp("8.0.11");
			AddNetCoreApp("9.0.0");
			var r = Create(WriteFrameworkDependentApp("8.0.0"));

			Assert.Equal("Microsoft.NETCore.App 8.0.11", Fx(r));
			Assert.False(r.IsSelfContained);
			Assert.False(r.IsTargetFrameworkGuess);
			Assert.Equal(Path.GetFullPath(Root), r.DotNetRoot);
			Assert.Equal(new[] {
				"app/App.dll",
				"dotnet/shared/Microsoft.NETCore.App/8.0.11/System.Private.CoreLib.dll",
				"dotnet/shared/Microsoft.NETCore.App/8.0.11/System.Runtime.dll",
				"dotnet/shared/Microsoft.NETCore.App/8.0.11/System.Text.Json.dll",
				"dotnet/shared/Microsoft.NETCore.App/8.0.11/mscorlib.dll",
			}, RelTpa(r));
		}

		[Theory]
		[InlineData(null, "8.0.11")]
		[InlineData("LatestPatch", "8.0.11")]
		[InlineData("LatestMinor", "8.2.0")]
		[InlineData("Major", "8.0.11")]
		[InlineData("LatestMajor", "9.0.0")]
		[InlineData("Disable", "8.0.1")]
		public void TheRollForwardSettingOfTheAppIsUsed(string? rollForward, string expected) {
			foreach (var v in new[] { "8.0.1", "8.0.11", "8.2.0", "9.0.0" })
				AddNetCoreApp(v);
			var r = Create(WriteFrameworkDependentApp("8.0.1", rollForward));
			Assert.Equal($"Microsoft.NETCore.App {expected}", Fx(r));
		}

		[Fact]
		public void TheRollForwardOptionOverridesTheApp() {
			AddNetCoreApp("8.0.1");
			AddNetCoreApp("9.0.0");
			var options = Options();
			options.RollForward = DotNetRollForward.LatestMajor;
			var r = Create(WriteFrameworkDependentApp("8.0.0", "Disable"), options);
			Assert.Equal("Microsoft.NETCore.App 9.0.0", Fx(r));
		}

		// The host fails to start the app, dnlib uses the lowest higher version, else the highest version
		[Fact]
		public void TheClosestVersionIsUsedIfNoVersionMatchesTheRollForwardSetting() {
			AddNetCoreApp("8.0.1");
			AddNetCoreApp("9.0.3");
			AddNetCoreApp("9.0.4");
			Assert.Equal("Microsoft.NETCore.App 8.0.1 (closest)", Fx(Create(WriteFrameworkDependentApp("7.0.0"))));
			Assert.Equal("Microsoft.NETCore.App 9.0.4 (closest)", Fx(Create(WriteFrameworkDependentApp("9.0.5"))));
			Assert.Equal("Microsoft.NETCore.App 9.0.4 (closest)", Fx(Create(WriteFrameworkDependentApp("10.0.0"))));
		}

		// The legacy rollForwardOnNoCandidateFx and applyPatches settings (.NET 12's host removed them, the .NET 10 host
		// reads them): eg. the SDK's rzc and dotnet-watch tools have rollForwardOnNoCandidateFx 2 (Major)
		[Fact]
		public void TheLegacyRollForwardSettingsAreUsed() {
			AddNetCoreApp("8.0.1");
			AddNetCoreApp("8.0.11");
			AddNetCoreApp("10.0.0-rc.1");
			string App(string version, string settings) => WriteRuntimeConfig("{\"runtimeOptions\": {" + settings + ", \"framework\": {\"name\": " + Json(NetCoreApp) + ", \"version\": " + Json(version) + "}}}");

			var r = Create(App("7.0.0", "\"rollForwardOnNoCandidateFx\": 2"));
			Assert.Equal("Microsoft.NETCore.App 8.0.11", Fx(r));
			// It's a roll forward match: a framework assembly must have the requested version
			Assert.NotNull(r.Resolve(new AssemblyRefUser("System.Runtime", new Version(8, 0, 0, 0)), null));
			Assert.Null(r.Resolve(new AssemblyRefUser("System.Runtime", new Version(9, 0, 0, 0)), null));

			Assert.Equal("Microsoft.NETCore.App 8.0.1", Fx(Create(App("8.0.1", "\"applyPatches\": false"))));
			// LatestPatch and applyPatches=false is Disable (the host fails), but a pre-release version rolls to another
			// pre-release
			Assert.Equal("Microsoft.NETCore.App 8.0.1", Fx(Create(App("8.0.1", "\"rollForwardOnNoCandidateFx\": 0, \"applyPatches\": false"))));
			Assert.Equal("Microsoft.NETCore.App 8.0.11 (closest)", Fx(Create(App("8.0.0", "\"rollForwardOnNoCandidateFx\": 0, \"applyPatches\": false"))));
			// The version's directory (8.0.1+abc) is used (it's missing), else it's 8.0.1 and its latest patch like the host
			Assert.Equal("Microsoft.NETCore.App 8.0.11 (closest)", Fx(Create(App("8.0.1+abc", "\"rollForwardOnNoCandidateFx\": 0, \"applyPatches\": false"))));
			Assert.Equal("Microsoft.NETCore.App 8.0.11", Fx(Create(App("8.0.1+abc", "\"rollForwardOnNoCandidateFx\": 0"))));
			Assert.Equal("Microsoft.NETCore.App 10.0.0-rc.1", Fx(Create(App("10.0.0-rc.0", "\"rollForwardOnNoCandidateFx\": 0, \"applyPatches\": false"))));
			// rollForward can't be used with them (the host fails, dnlib guesses the target framework)
			Assert.True(Create(App("8.0.0", "\"rollForward\": \"Major\", \"applyPatches\": false")).IsTargetFrameworkGuess);
		}

		// A version without its deps.json isn't a framework
		[Fact]
		public void AVersionWithoutADepsJsonFileIsIgnored() {
			AddNetCoreApp("8.0.1");
			Directory.CreateDirectory(Path.Combine(Root, "shared", NetCoreApp, "8.0.5"));
			Directory.CreateDirectory(Path.Combine(Root, "shared", NetCoreApp, "not-a-version"));
			Assert.Equal("Microsoft.NETCore.App 8.0.1", Fx(Create(WriteFrameworkDependentApp("8.0.0"))));
		}

		// The closest version is 8.0.1. It's a release version, so its latest patch 8.0.5 is used, and the host only checks if
		// that version has a deps.json file. Without 8.0.1, it's a pre-release version, which isn't rolled to a patch.
		// Fixed in this commit: versions without a deps.json file were always ignored
		[Theory]
		[InlineData(true, "8.0.5")]
		[InlineData(false, "8.0.2-alpha")]
		public void OnlyTheVersionThatIsPickedMustHaveADepsJsonFile(bool hasDirectory, string expected) {
			AddNetCoreApp("8.0.2-alpha");
			AddNetCoreApp("8.0.5");
			if (hasDirectory)
				Directory.CreateDirectory(Path.Combine(Root, "shared", NetCoreApp, "8.0.1"));
			Assert.Equal("Microsoft.NETCore.App " + expected, Fx(Create(WriteFrameworkDependentApp("8.0.0-alpha"))));
		}

		[Fact]
		public void AFrameworkThatReferencesAnotherFrameworkIsResolved() {
			AddNetCoreApp("8.0.5");
			AddNetCoreApp("8.0.7");
			AddFramework(AspNetCoreApp, "8.0.5", [("Microsoft.AspNetCore", "8.0.0.0")], [(NetCoreApp, "8.0.5")]);
			var r = Create(WriteFrameworkDependentApp("8.0.0", name: AspNetCoreApp));

			// The app's frameworks first, Microsoft.NETCore.App last
			Assert.Equal("Microsoft.AspNetCore.App 8.0.5;Microsoft.NETCore.App 8.0.7", Fx(r));
			Assert.Contains("dotnet/shared/Microsoft.AspNetCore.App/8.0.5/Microsoft.AspNetCore.dll", RelTpa(r));
			Assert.Contains("dotnet/shared/Microsoft.NETCore.App/8.0.7/System.Runtime.dll", RelTpa(r));
		}

		// Two references to the same framework: the higher version is used (the host's reconcile_fx_references())
		[Fact]
		public void TheHigherOfTwoReferencesToAFrameworkIsUsed() {
			AddNetCoreApp("8.0.1");
			AddNetCoreApp("8.0.9");
			AddNetCoreApp("8.1.0");
			AddFramework(AspNetCoreApp, "8.0.5", [("Microsoft.AspNetCore", "8.0.0.0")], [(NetCoreApp, "8.0.9")]);
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""frameworks"": [
				{{""name"": {Json(NetCoreApp)}, ""version"": ""8.0.1"", ""rollForward"": ""Disable""}},
				{{""name"": {Json(AspNetCoreApp)}, ""version"": ""8.0.0""}}]}}}}");
			// 8.0.1 Disable isn't compatible with 8.0.9: the host fails, dnlib uses 8.0.9 Disable (not a roll forward match)
			Assert.Equal("Microsoft.AspNetCore.App 8.0.5;Microsoft.NETCore.App 8.0.9 (closest)", Fx(Create(app)));
			// 8.0.1 Minor and 8.0.9: the effective reference is 8.0.9 Minor
			app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""frameworks"": [
				{{""name"": {Json(NetCoreApp)}, ""version"": ""8.0.1""}},
				{{""name"": {Json(AspNetCoreApp)}, ""version"": ""8.0.0""}}]}}}}");
			Assert.Equal("Microsoft.AspNetCore.App 8.0.5;Microsoft.NETCore.App 8.0.9", Fx(Create(app)));
		}

		// The host's rule: the higher assembly version wins, then the higher file version
		[Fact]
		public void AnAppAssemblyReplacesAnOlderFrameworkAssembly() {
			AddNetCoreApp("8.0.1");
			WriteAppDeps(
				@"""System.Text.Json/9.0.0"": { ""runtime"": { ""lib/net8.0/System.Text.Json.dll"": { ""assemblyVersion"": ""9.0.0.0"", ""fileVersion"": ""9.0.0.0"" } } },
				  ""System.Runtime/4.3.0"": { ""runtime"": { ""lib/netstandard1.5/System.Runtime.dll"": { ""assemblyVersion"": ""4.1.0.0"", ""fileVersion"": ""4.6.0.0"" } } }",
				@"""System.Text.Json/9.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" },
				  ""System.Runtime/4.3.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }");
			WriteAssembly(Path.Combine(AppDir, "System.Text.Json.dll"), "System.Text.Json", "9.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "System.Runtime.dll"), "System.Runtime", "4.1.0.0");
			var r = Create(WriteFrameworkDependentApp());

			var tpa = RelTpa(r).ToArray();
			Assert.Contains("app/System.Text.Json.dll", tpa);
			Assert.DoesNotContain("dotnet/shared/Microsoft.NETCore.App/8.0.1/System.Text.Json.dll", tpa);
			Assert.Contains("dotnet/shared/Microsoft.NETCore.App/8.0.1/System.Runtime.dll", tpa);
			Assert.DoesNotContain("app/System.Runtime.dll", tpa);
		}

		// Without a deps.json file, the host adds all *.dll and *.exe files in the app's directory, and a framework
		// assembly with the same name replaces it (it has no version)
		[Fact]
		public void WithoutADepsJsonFileAllAssembliesInTheAppDirectoryAreUsed() {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			WriteAssembly(Path.Combine(AppDir, "Lib.dll"), "Lib", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "Tool.exe"), "Tool", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "System.Text.Json.dll"), "System.Text.Json", "99.0.0.0");
			File.WriteAllText(Path.Combine(AppDir, "readme.txt"), "");
			var tpa = RelTpa(Create(app)).ToArray();
			Assert.Contains("app/Lib.dll", tpa);
			Assert.Contains("app/Tool.exe", tpa);
			Assert.Contains("dotnet/shared/Microsoft.NETCore.App/8.0.1/System.Text.Json.dll", tpa);
			Assert.DoesNotContain("app/System.Text.Json.dll", tpa);
		}

		const string RidPackage = @"""Ports/8.0.0"": {
			""runtime"": { ""lib/net8.0/Ports.dll"": {} },
			""runtimeTargets"": {
				""runtimes/linux/lib/net8.0/Ports.dll"": { ""rid"": ""linux"", ""assetType"": ""runtime"" },
				""runtimes/win/lib/net8.0/Ports.dll"": { ""rid"": ""win"", ""assetType"": ""runtime"" },
				""runtimes/osx-arm64/native/libports.dylib"": { ""rid"": ""osx-arm64"", ""assetType"": ""native"" }
			}
		}";
		const string RidLibrary = @"""Ports/8.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }";

		[Theory]
		[InlineData("linux-x64", "app/runtimes/linux/lib/net8.0/Ports.dll")]
		[InlineData("linux-musl-arm64", "app/runtimes/linux/lib/net8.0/Ports.dll")]
		[InlineData("win-x86", "app/runtimes/win/lib/net8.0/Ports.dll")]
		[InlineData("osx-arm64", "app/Ports.dll")]
		[InlineData("freebsd-x64", "app/Ports.dll")]
		public void TheRidSpecificAssetOfTheRidIsUsed(string rid, string expected) {
			AddNetCoreApp("8.0.1");
			WriteAppDeps(RidPackage, RidLibrary);
			var r = Create(WriteFrameworkDependentApp(), Options(rid));
			Assert.Equal(rid, r.RuntimeIdentifier);
			Assert.Single(RelTpa(r), a => a.EndsWith("/Ports.dll", StringComparison.Ordinal));
			Assert.Contains(expected, RelTpa(r));
		}

		// An app published for a RID: its deps.json's runtime target has the RID
		[Fact]
		public void TheRidOfTheDepsJsonFileIsTheDefault() {
			AddNetCoreApp("8.0.1");
			WriteAppDeps(RidPackage, RidLibrary, target: ".NETCoreApp,Version=v8.0/win-arm64");
			var r = Create(WriteFrameworkDependentApp(), Options(rid: null));
			Assert.Equal("win-arm64", r.RuntimeIdentifier);
		}

		[Fact]
		public void ASelfContainedAppUsesItsDepsJsonFile() {
			WriteAppDeps(@"""runtimepack.Microsoft.NETCore.App.Runtime.linux-x64/10.0.0"": { ""runtime"": { ""System.Runtime.dll"": { ""assemblyVersion"": ""10.0.0.0"", ""fileVersion"": ""10.0.0.0"" } }, ""native"": { ""libcoreclr.so"": {} } }",
				@"""runtimepack.Microsoft.NETCore.App.Runtime.linux-x64/10.0.0"": { ""type"": ""runtimepack"", ""serviceable"": false, ""sha512"": """" }",
				target: ".NETCoreApp,Version=v10.0/linux-x64");
			WriteAssembly(Path.Combine(AppDir, "System.Runtime.dll"), "System.Runtime", "10.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "Extra.dll"), "Extra", "1.0.0.0");
			AddNetCoreApp("8.0.1");
			var app = WriteRuntimeConfig(@"{""runtimeOptions"": {""tfm"": ""net10.0"", ""includedFrameworks"": [{""name"": ""Microsoft.NETCore.App"", ""version"": ""10.0.0""}]}}");
			var r = Create(app);

			Assert.True(r.IsSelfContained);
			Assert.Null(r.DotNetRoot);
			Assert.Empty(r.Frameworks);
			// Extra.dll isn't in the deps.json file
			Assert.Equal(new[] { "app/App.dll", "app/System.Private.CoreLib.dll", "app/System.Runtime.dll" }, RelTpa(r));
		}

		// Satellite assemblies are in <resource root>/<culture>/<name>.resources.dll
		[Fact]
		public void ASatelliteAssemblyIsFoundInItsCultureDirectory() {
			AddNetCoreApp("8.0.1");
			WriteAppDeps(@"""Lib/1.0.0"": { ""runtime"": { ""lib/net8.0/Lib.dll"": {} }, ""resources"": { ""lib/net8.0/de/Lib.resources.dll"": { ""locale"": ""de"" } } }",
				@"""Lib/1.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }");
			WriteAssembly(Path.Combine(AppDir, "Lib.dll"), "Lib", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "de", "Lib.resources.dll"), "Lib.resources", "1.0.0.0", "de");
			var r = Create(WriteFrameworkDependentApp());

			Assert.Equal(new[] { Path.GetFullPath(AppDir) }, r.ResourceDirectories);
			var asm = r.Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "de"), null);
			Assert.NotNull(asm);
			Assert.Equal("de", asm.Culture);
			Assert.Null(r.Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "fr"), null));
			// A neutral reference doesn't find the satellite assembly
			Assert.Null(r.Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0)), null));
		}

		// The SDK's empty-folder placeholder "_._" isn't an asset, an asset with the name of another asset but another
		// extension is ignored (the host fails), and a file that isn't a .dll or .exe isn't in the runtime's name map
		[Fact]
		public void PlaceholdersAndAssetsWithAnotherExtensionAreIgnored() {
			AddNetCoreApp("8.0.1");
			WriteAppDeps(@"""A/1.0.0"": { ""runtime"": { ""lib/net8.0/_._"": {}, ""lib/net8.0/A.dll"": {} }, ""resources"": { ""lib/net8.0/de/_._"": { ""locale"": ""de"" } } },
				""B/1.0.0"": { ""runtime"": { ""lib/net8.0/A.exe"": {}, ""lib/net8.0/B.winmd"": {} } }",
				@"""A/1.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }, ""B/1.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }");
			WriteAssembly(Path.Combine(AppDir, "A.dll"), "A", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "A.exe"), "A", "2.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "B.winmd"), "B", "1.0.0.0");
			File.WriteAllText(Path.Combine(AppDir, "_._"), "");
			var r = Create(WriteFrameworkDependentApp());
			Assert.Equal(new[] { "app/A.dll", "app/App.dll", "app/B.winmd" }, RelTpa(r).Where(a => a.StartsWith("app/", StringComparison.Ordinal)));
			Assert.Empty(r.ResourceDirectories);
			Assert.Equal(new Version(1, 0, 0, 0), r.Resolve(new AssemblyRefUser("A"), null)?.Version);
			Assert.Null(r.Resolve(new AssemblyRefUser("B"), null));
		}

		// A satellite assembly is only looked up in the resource roots that have its culture directory (each root is
		// listed once): a hostile deps.json can have many roots (each localPath can be one) and a module many
		// satellite references. The roots' order is kept.
		[Fact]
		public void ASatelliteAssemblyIsOnlyLookedUpInRootsWithItsCulture() {
			AddNetCoreApp("8.0.1");
			const int Roots = 200;
			var assets = string.Join(", ", Enumerable.Range(0, Roots).Select(i =>
				Json("lib/net8.0/de/R" + i + ".resources.dll") + ": { \"locale\": \"de\", \"localPath\": " + Json("r" + i + "/de/R" + i + ".resources.dll") + " }"));
			WriteAppDeps(@"""Lib/1.0.0"": { ""resources"": { " + assets + " } }", @"""Lib/1.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }");
			WriteAssembly(Path.Combine(AppDir, "r150", "de", "Lib.resources.dll"), "Lib.resources", "1.0.0.0", "de");
			WriteAssembly(Path.Combine(AppDir, "r50", "de", "Lib.resources.dll"), "Lib.resources", "2.0.0.0", "de");
			WriteAssembly(Path.Combine(AppDir, "r70", "fr", "Lib.resources.dll"), "Lib.resources", "1.0.0.0", "fr");
			WriteAssembly(Path.Combine(AppDir, "r90", "FR", "Lib.resources.dll"), "Lib.resources", "1.0.0.0", "FR");
			// A file isn't a root
			File.WriteAllText(Path.Combine(AppDir, "r10"), string.Empty);
			var r = Create(WriteFrameworkDependentApp());
			Assert.Equal(Roots, r.ResourceDirectories.Count);

			// The first root with the file is used
			Assert.Equal(new Version(2, 0, 0, 0), r.Resolve(new AssemblyRefUser("Lib.resources", new Version(2, 0, 0, 0), null, "de"), null)?.Version);
			// fr/ and FR/ are the same name on Windows and macOS (only checked on Linux)
			Assert.Equal(Path.GetFullPath(Path.Combine(AppDir, "r70", "fr", "Lib.resources.dll")),
				r.Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "fr"), null)?.ManifestModule?.Location);
			if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
				Assert.Equal(Path.GetFullPath(Path.Combine(AppDir, "r90", "FR", "Lib.resources.dll")),
					Create(Path.Combine(AppDir, "App.dll")).Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "FR"), null)?.ManifestModule?.Location);
			int checks = r.ResourceRootChecks;
			for (int i = 0; i < 100; i++)
				Assert.Null(r.Resolve(new AssemblyRefUser("Missing" + i + ".resources", new Version(1, 0, 0, 0), null, "de"), null));
			Assert.Null(r.Resolve(new AssemblyRefUser("Missing.resources", new Version(1, 0, 0, 0), null, "it"), null));
			// 2 roots with de/ (and 2 with fr/ or FR/)
			Assert.True(r.ResourceRootChecks - checks <= 100 * 2, (r.ResourceRootChecks - checks).ToString(CultureInfo.InvariantCulture));

			// Clear() lists the roots again
			WriteAssembly(Path.Combine(AppDir, "r20", "it", "Lib.resources.dll"), "Lib.resources", "1.0.0.0", "it");
			Assert.Null(r.Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "it"), null));
			r.Clear();
			Assert.NotNull(r.Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "it"), null));
		}

		// The runtime's fallback (AssemblyLoadContext.ResolveSatelliteAssembly()): a satellite assembly that the
		// deps.json files don't have is in the <culture> directory of its parent assembly (eg. copied translations).
		// The lowercase culture is also tried if names are case sensitive.
		[Fact]
		public void ASatelliteAssemblyIsFoundNextToItsParentAssembly() {
			AddNetCoreApp("8.0.1");
			WriteAppDeps(@"""Lib/1.0.0"": { ""runtime"": { ""lib/net8.0/Lib.dll"": {} } }", @"""Lib/1.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }");
			WriteAssembly(Path.Combine(AppDir, "Lib.dll"), "Lib", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "de", "Lib.resources.dll"), "Lib.resources", "1.0.0.0", "de");
			WriteAssembly(Path.Combine(AppDir, "fr-fr", "Lib.resources.dll"), "Lib.resources", "1.0.0.0", "fr-FR");
			// No parent assembly
			WriteAssembly(Path.Combine(AppDir, "de", "Other.resources.dll"), "Other.resources", "1.0.0.0", "de");
			var r = Create(WriteFrameworkDependentApp());
			Assert.Empty(r.ResourceDirectories);

			var asm = r.Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "de"), null);
			Assert.Equal(Path.GetFullPath(Path.Combine(AppDir, "de", "Lib.resources.dll")), asm?.ManifestModule?.Location);
			// fr-FR/ doesn't exist on Linux, fr-fr/ is used (Windows and macOS: the same directory)
			Assert.NotNull(r.Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "fr-FR"), null));
			Assert.Null(r.Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "it"), null));
			Assert.Null(r.Resolve(new AssemblyRefUser("Other.resources", new Version(1, 0, 0, 0), null, "de"), null));
			// The culture's name is used (DE-de is de-DE), also if a case sensitive file system has no DE-de/
			WriteAssembly(Path.Combine(AppDir, "de-DE", "Lib.resources.dll"), "Lib.resources", "1.0.0.0", "de-DE");
			var r2 = Create(Path.Combine(AppDir, "App.dll"));
			Assert.NotNull(r2.Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "DE-de"), null));
			Assert.NotNull(r2.Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "de-DE"), null));
			// The suffix is case sensitive (a new resolver: the cache isn't case sensitive, like the runtime's)
			Assert.Null(Create(Path.Combine(AppDir, "App.dll")).Resolve(new AssemblyRefUser("Lib.Resources", new Version(1, 0, 0, 0), null, "de"), null));
		}

		// The runtime's satellite fallback loads the file without checking its version, culture or simple name
		[Fact]
		public void TheSatelliteFallbackDoesNotCheckTheFilesAssembly() {
			AddNetCoreApp("8.0.1");
			WriteAppDeps(@"""Lib/1.0.0"": { ""runtime"": { ""lib/net8.0/Lib.dll"": {} } }", @"""Lib/1.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }");
			WriteAssembly(Path.Combine(AppDir, "Lib.dll"), "Lib", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "de", "Lib.resources.dll"), "Lib.resources", "1.0.0.0", "de");
			WriteAssembly(Path.Combine(AppDir, "fr", "Lib.resources.dll"), "Lib.resources", "1.0.0.0", "it");
			WriteAssembly(Path.Combine(AppDir, "it", "Lib.resources.dll"), "Other.resources", "1.0.0.0", "it");
			var r = Create(WriteFrameworkDependentApp());
			var de = r.Resolve(new AssemblyRefUser("Lib.resources", new Version(2, 0, 0, 0), null, "de"), null);
			Assert.Equal(new Version(1, 0, 0, 0), de?.Version);
			// The loaded assembly is used for any version, like the runtime's (it loads the same file again)
			Assert.Same(de, r.Resolve(new AssemblyRefUser("Lib.resources", new Version(3, 0, 0, 0), null, "de"), null));
			Assert.Equal("it", r.Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "fr"), null)?.Culture?.String);
			var other = r.Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "it"), null);
			Assert.Equal("Other.resources", other?.Name?.String);
			// It's cached under the requested name
			Assert.True(r.Remove(other));
			Assert.False(r.Remove(other));
		}

		// The satellite fallback needs the parent assembly's directory: a cached parent without a file has none
		[Fact]
		public void TheSatelliteFallbackNeedsTheParentsFile() {
			AddNetCoreApp("8.0.1");
			// No resource roots: the app's deps.json has no resources
			WriteAppDeps("", "");
			WriteAssembly(Path.Combine(AppDir, "de", "Lib.resources.dll"), "Lib.resources", "1.0.0.0", "de");
			var r = Create(WriteFrameworkDependentApp());
			Assert.Empty(r.ResourceDirectories);
			using var parent = ModuleDefMD.Load(GetImage("Lib", "1.0.0.0"));
			r.AddToCache(parent);
			Assert.Null(r.Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "de"), null));
		}

		// A file with the assembly's name that is a module without an assembly (a netmodule) isn't the assembly
		[Fact]
		public void ANetModuleIsNotAnAssembly() {
			AddNetCoreApp("8.0.1");
			Directory.CreateDirectory(AppDir);
			new ModuleDefUser("Lib.dll") { Kind = ModuleKind.NetModule }.Write(Path.Combine(AppDir, "Lib.dll"));
			var r = Create(WriteFrameworkDependentApp());
			Assert.Contains("app/Lib.dll", RelTpa(r));
			Assert.Null(r.Resolve(new AssemblyRefUser("Lib"), null));
		}

		// A satellite assembly in a resource root with a lower version: the fallback finds the same file
		[Fact]
		public void TheSatelliteFallbackFindsALowerVersionInAResourceRoot() {
			AddNetCoreApp("8.0.1");
			WriteAppDeps(@"""Lib/1.0.0"": { ""runtime"": { ""lib/net8.0/Lib.dll"": {} }, ""resources"": { ""lib/net8.0/de/Lib.resources.dll"": { ""locale"": ""de"" } } }",
				@"""Lib/1.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }");
			WriteAssembly(Path.Combine(AppDir, "Lib.dll"), "Lib", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "de", "Lib.resources.dll"), "Lib.resources", "1.0.0.0", "de");
			var r = Create(WriteFrameworkDependentApp());
			Assert.NotEmpty(r.ResourceDirectories);
			Assert.Equal(new Version(1, 0, 0, 0), r.Resolve(new AssemblyRefUser("Lib.resources", new Version(2, 0, 0, 0), null, "de"), null)?.Version);
			// Found in the resource root first: a later reference with a higher version gets it from the fallback
			r = Create(Path.Combine(AppDir, "App.dll"));
			var de = r.Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "de"), null);
			Assert.NotNull(de);
			Assert.Same(de, r.Resolve(new AssemblyRefUser("Lib.resources", new Version(2, 0, 0, 0), null, "de"), null));
		}

		// Fixed in this commit: the field was initialized before the field it uses, so it was always Ordinal
		[Fact]
		public void PathsAreComparedWithoutCaseOnWindowsAndMacOS() {
			bool ignoreCase = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
			Assert.Equal(ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal, PathUtils.PathComparison);
			Assert.Same(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal, PathUtils.PathComparer);
			// Not a bug, see its documentation
			Assert.Same(StringComparer.Ordinal, PathUtils.DirectoryKeyComparer);
			Assert.Equal(StringComparison.Ordinal, PathUtils.DirectoryKeyComparison);
		}

		// The satellite assembly's Location names the file another way (it has a setter, and it's not a full path if
		// the file wasn't memory mapped): the fallback's path is still the same file, unless only the case differs and
		// file names are case sensitive. Fixed in this commit: the paths were compared as strings.
		[Theory]
		[InlineData("dot")]
		[InlineData("dotdot")]
		[InlineData("relative")]
		[InlineData("other separators")]
		[InlineData("other case")]
		public void TheSatelliteFallbackFindsTheSameFileIfItsLocationIsAnotherPathForm(string form) {
			AddNetCoreApp("8.0.1");
			WriteAppDeps(@"""Lib/1.0.0"": { ""runtime"": { ""lib/net8.0/Lib.dll"": {} }, ""resources"": { ""lib/net8.0/de/Lib.resources.dll"": { ""locale"": ""de"" } } }",
				@"""Lib/1.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }");
			WriteAssembly(Path.Combine(AppDir, "Lib.dll"), "Lib", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "de", "Lib.resources.dll"), "Lib.resources", "1.0.0.0", "de");
			var r = Create(WriteFrameworkDependentApp());
			var de = r.Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "de"), null);
			Assert.NotNull(de);
			var location = de.ManifestModule!.Location;
			Assert.Equal(Path.GetFullPath(Path.Combine(AppDir, "de", "Lib.resources.dll")), location);
			de.ManifestModule.Location = form switch {
				"dot" => Path.Combine(AppDir, ".", "de", "Lib.resources.dll"),
				"dotdot" => Path.Combine(AppDir, "de", "..", "de", "Lib.resources.dll"),
				"relative" => Loading.MultiModuleAssemblyTests.GetRelativePath(Directory.GetCurrentDirectory(), location),
				"other separators" => location.Replace(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
				_ => location.ToUpperInvariant(),
			};
			bool isSameFile = form != "other case" || RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
			Assert.Equal(isSameFile ? de : null, r.Resolve(new AssemblyRefUser("Lib.resources", new Version(2, 0, 0, 0), null, "de"), null));
		}

		// SetAppPaths: a neutral request matches an assembly with a culture (the runtime doesn't check the culture of an
		// AppPaths file), and only the first file is used (E1.dll, else E1.exe): a too old E1.dll doesn't use E1.exe
		[Fact]
		public void SetAppPathsUsesTheFirstFileLikeTheRuntime() {
			AddNetCoreApp("8.0.1");
			WriteAppDeps("", "");
			WriteAssembly(Path.Combine(AppDir, "C1.dll"), "C1", "1.0.0.0", "de");
			WriteAssembly(Path.Combine(AppDir, "E1.dll"), "E1", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "E1.exe"), "E1", "2.0.0.0");
			// Not an assembly: E2.exe is used
			File.WriteAllText(Path.Combine(AppDir, "E2.dll"), "not a PE file");
			WriteAssembly(Path.Combine(AppDir, "E2.exe"), "E2", "1.0.0.0");
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""framework"": {{""name"": {Json(NetCoreApp)}, ""version"": ""8.0.0""}},
				""configProperties"": {{""Microsoft.NETCore.DotNetHostPolicy.SetAppPaths"": true}}}}}}");
			var r = Create(app);
			var c1 = r.Resolve(new AssemblyRefUser("C1"), null);
			Assert.Equal("de", c1?.Culture?.String);
			Assert.True(r.Remove(c1));
			Assert.Null(r.Resolve(new AssemblyRefUser("E1", new Version(2, 0, 0, 0)), null));
			Assert.NotNull(r.Resolve(new AssemblyRefUser("E2"), null));

			// No deps.json: C1.dll is in the TPA list (the runtime checks its culture there) and in the AppPaths
			File.Delete(Path.Combine(AppDir, "App.deps.json"));
			r = Create(app);
			Assert.Contains(r.AssemblyPaths, a => a.EndsWith("C1.dll", StringComparison.Ordinal));
			Assert.Equal("de", r.Resolve(new AssemblyRefUser("C1"), null)?.Culture?.String);
		}

		// Fixed in this commit: a neutral request whose TPA assembly has a culture (the runtime checks it there) and an
		// AppPaths file with the TPA assembly's name and culture: the runtime uses the TPA assembly (fPartialMatchOnTpa in
		// assemblybindercommon.cpp), dnlib used the AppPaths file. Another culture in the AppPaths file: it's used.
		[Theory]
		[InlineData("de", "2.0.0.0")]
		[InlineData("DE", "2.0.0.0")]
		[InlineData("fr", "1.0.0.0")]
		[InlineData("", "1.0.0.0")]
		public void APartialMatchInTheTpaListIsUsedIfTheAppPathsFileHasItsNameAndCulture(string appPathsCulture, string expectedVersion) {
			AddNetCoreApp("8.0.1");
			WriteAssembly(Path.Combine(AppDir, "sub", "C1.dll"), "C1", "2.0.0.0", "de");
			WriteAssembly(Path.Combine(AppDir, "C1.dll"), "C1", "1.0.0.0", appPathsCulture);
			WriteAppDeps(@"""Pkg/2.0.0"": { ""runtime"": { ""lib/net8.0/C1.dll"": { ""localPath"": ""sub/C1.dll"" } } }",
				@"""Pkg/2.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }");
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""framework"": {{""name"": {Json(NetCoreApp)}, ""version"": ""8.0.0""}},
				""configProperties"": {{""Microsoft.NETCore.DotNetHostPolicy.SetAppPaths"": true}}}}}}");
			var r = Create(app);
			Assert.Contains("app/sub/C1.dll", RelTpa(r));
			var c1 = r.Resolve(new AssemblyRefUser("C1"), null);
			Assert.Equal(new Version(expectedVersion), c1?.Version);
			Assert.Equal(expectedVersion == "2.0.0.0" ? "de" : appPathsCulture, c1?.Culture?.String ?? "");

			// Without SetAppPaths, the TPA assembly isn't used
			app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""framework"": {{""name"": {Json(NetCoreApp)}, ""version"": ""8.0.0""}}}}}}");
			Assert.Null(Create(app).Resolve(new AssemblyRefUser("C1"), null));
		}

		// .NET 10 and older: X.ni.dll is a native image of X, it's used instead of X.dll (.NET 11 removed it)
		[Theory]
		[InlineData("8.0.1", "8.0.0", true)]
		[InlineData("10.0.1", "10.0.0", true)]
		[InlineData("11.0.1", "11.0.0", false)]
		public void NativeImagesAreUsedByDotNet10AndOlder(string fxVersion, string appVersion, bool usesNativeImages) {
			AddNetCoreApp(fxVersion);
			WriteAssembly(Path.Combine(AppDir, "Humanizer.ni.dll"), "Humanizer", "2.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "Both.ni.dll"), "Both", "2.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "Both.dll"), "Both", "1.0.0.0");
			// No deps.json: all assemblies in the app directory
			var r = Create(WriteFrameworkDependentApp(appVersion));
			Assert.Equal(usesNativeImages, r.Resolve(new AssemblyRefUser("Humanizer"), null) is not null);
			Assert.Equal(usesNativeImages ? new Version(2, 0, 0, 0) : new Version(1, 0, 0, 0), r.Resolve(new AssemblyRefUser("Both"), null)?.Version);

			// In a deps.json file (the host's asset name is Humanizer in all versions)
			WriteAppDeps(@"""Lib/1.0.0"": { ""runtime"": { ""lib/net8.0/Humanizer.ni.dll"": {} } }",
				@"""Lib/1.0.0"": { ""type"": ""project"", ""serviceable"": false, ""sha512"": """" }");
			r = Create(Path.Combine(AppDir, "App.dll"));
			Assert.Contains(r.AssemblyPaths, a => a.EndsWith("Humanizer.ni.dll", StringComparison.Ordinal));
			Assert.Equal(usesNativeImages, r.Resolve(new AssemblyRefUser("Humanizer"), null) is not null);
		}

		// A self-contained app's runtime version is in includedFrameworks
		[Theory]
		[InlineData("10.0.0", true)]
		[InlineData("11.0.0", false)]
		public void ASelfContainedAppsNativeImagesDependOnItsRuntime(string version, bool usesNativeImages) {
			WriteAssembly(Path.Combine(AppDir, "System.Private.CoreLib.dll"), "System.Private.CoreLib", "8.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "Humanizer.ni.dll"), "Humanizer", "2.0.0.0");
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""includedFrameworks"": [{{""name"": {Json(NetCoreApp)}, ""version"": {Json(version)}}}]}}}}");
			var r = Create(app);
			Assert.True(r.IsSelfContained);
			Assert.Equal(usesNativeImages, r.Resolve(new AssemblyRefUser("Humanizer"), null) is not null);
		}

		// "frameworks" must be an array (the host doesn't check the type: eg. null is an empty array)
		[Theory]
		[InlineData("[]", true)]
		[InlineData("null", false)]
		[InlineData("0", false)]
		[InlineData("\"\"", false)]
		[InlineData("{}", false)]
		[InlineData("{\"a\": 1}", false)]
		public void FrameworksMustBeAnArray(string value, bool isValid) {
			AddNetCoreApp("8.0.1");
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""framework"": {{""name"": {Json(NetCoreApp)}, ""version"": ""8.0.0""}}, ""frameworks"": {value}}}}}");
			var r = Create(app);
			Assert.Equal(!isValid, r.IsTargetFrameworkGuess);
			if (isValid)
				Assert.Equal(NetCoreApp + " 8.0.1", Fx(r));
		}

		// Two references that aren't compatible (eg. ASP.NET Core 8 references Microsoft.NETCore.App 8.0.0, the app
		// 9.0.0): the host fails, dnlib uses the higher one and it isn't a roll forward match
		[Fact]
		public void IncompatibleFrameworkReferencesAreNotARollForwardMatch() {
			AddNetCoreApp("8.0.1");
			AddNetCoreApp("9.0.1", "9.0.0.0");
			AddFramework(AspNetCoreApp, "8.0.1", [("Microsoft.AspNetCore", "8.0.0.0")], [(NetCoreApp, "8.0.0")]);
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""frameworks"": [{{""name"": {Json(AspNetCoreApp)}, ""version"": ""8.0.0""}},
				{{""name"": {Json(NetCoreApp)}, ""version"": ""9.0.0""}}]}}}}");
			Assert.Equal(AspNetCoreApp + " 8.0.1;" + NetCoreApp + " 9.0.1 (closest)", Fx(Create(app)));
			// Compatible references
			app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""frameworks"": [{{""name"": {Json(AspNetCoreApp)}, ""version"": ""8.0.0""}},
				{{""name"": {Json(NetCoreApp)}, ""version"": ""8.0.1""}}]}}}}");
			Assert.Equal(AspNetCoreApp + " 8.0.1;" + NetCoreApp + " 8.0.1", Fx(Create(app)));
		}

		// Microsoft.NETCore.DotNetHostPolicy.SetAppPaths = true: the runtime also looks in the app directory (<name>.dll,
		// then <name>.exe, satellite assemblies in <culture>/) for the files that the deps.json files don't have
		[Theory]
		[InlineData("true", true)]
		[InlineData("\"TRUE\"", true)]
		[InlineData("false", false)]
		[InlineData(null, false)]
		public void SetAppPathsAddsTheAppDirectory(string? value, bool isUsed) {
			AddNetCoreApp("8.0.1");
			WriteAppDeps("", "");
			WriteAssembly(Path.Combine(AppDir, "Extra.dll"), "Extra", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "Tool.exe"), "Tool", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "fr", "Lib.resources.dll"), "Lib.resources", "1.0.0.0", "fr");
			var props = value is null ? "" : $@", ""configProperties"": {{""Microsoft.NETCore.DotNetHostPolicy.SetAppPaths"": {value}}}";
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""framework"": {{""name"": {Json(NetCoreApp)}, ""version"": ""8.0.0""}}{props}}}}}");
			var r = Create(app);
			Assert.DoesNotContain(r.AssemblyPaths, a => a.EndsWith("Extra.dll", StringComparison.Ordinal));
			Assert.Equal(isUsed, r.Resolve(new AssemblyRefUser("Extra"), null) is not null);
			Assert.Equal(isUsed, r.Resolve(new AssemblyRefUser("Tool"), null) is not null);
			// A satellite assembly without a parent assembly
			Assert.Equal(isUsed, r.Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "fr"), null) is not null);
		}

		// A hostile .NET directory can have frameworks that reference each other in a wide tree (thousands took
		// seconds): at most 16 are used
		[Fact]
		public void AtMost16FrameworksAreUsed() {
			AddNetCoreApp("8.0.1");
			var names = Enumerable.Range(0, 40).Select(i => "Fx" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture)).ToArray();
			// Each one references the next 15 (a runtimeconfig.json has at most 16 references)
			for (int i = 0; i < names.Length; i++)
				AddFramework(names[i], "8.0.1", [(names[i] + ".Lib", "8.0.0.0")], [.. Enumerable.Range(i + 1, 15).Select(j => (names[j % names.Length], "8.0.0"))], writeFiles: false);
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""frameworks"": [{{""name"": {Json(names[0])}, ""version"": ""8.0.0""}}]}}}}");
			var r = Create(app);
			Assert.Equal(16, r.Frameworks.Count);
		}

		// A hostile .NET directory can have frameworks whose deps.json files are links to one huge file: the frameworks'
		// JSON files have a total size limit, the root framework's deps.json is read first
		[Fact]
		public void TheFrameworksJsonFilesHaveASizeLimit() {
			AddNetCoreApp("8.0.1");
			AddFramework(AspNetCoreApp, "8.0.1", [("Microsoft.AspNetCore", "8.0.0.0")], [(NetCoreApp, "8.0.0")], writeFiles: false);
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""framework"": {{""name"": {Json(AspNetCoreApp)}, ""version"": ""8.0.0""}}}}}}");
			long Size(string name, string ext) => new FileInfo(Path.Combine(Root, "shared", name, "8.0.1", name + ext)).Length;
			var options = Options();
			Assert.Contains(RelTpa(Create(app, options)), a => a.EndsWith("Microsoft.AspNetCore.dll", StringComparison.Ordinal));
			options.TestHooks = new dnlib.DotNet.DotNetHost.HostTestHooks { FrameworkJsonBytes = Size(AspNetCoreApp, ".runtimeconfig.json") + Size(NetCoreApp, ".deps.json") };
			var tpa = RelTpa(Create(app, options));
			Assert.Contains(tpa, a => a.EndsWith("System.Runtime.dll", StringComparison.Ordinal));
			Assert.DoesNotContain(tpa, a => a.EndsWith("Microsoft.AspNetCore.dll", StringComparison.Ordinal));
		}

		// A reference without a version (eg. 65535.65535.65535.65535 in the metadata) matches any version
		[Fact]
		public void AReferenceWithoutAVersionIsResolved() {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			Assert.NotNull(Create(app).Resolve(new AssemblyNameInfo("System.Runtime"), null));
			Assert.NotNull(Create(app).Resolve(new AssemblyRefUser("System.Runtime", new Version(65535, 65535, 65535, 65535)), null));
			Assert.NotNull(Create(app).Resolve(new AssemblyRefUser("System.Runtime", new Version(8, 0, 65535, 65535)), null));
			Assert.Null(Create(app).Resolve(new AssemblyRefUser("System.Runtime", new Version(9, 0, 65535, 65535)), null));
		}

		// A file name with a '\' on Linux/macOS: the runtime's TPA name is the whole file name (0\Foo.dll isn't Foo.dll)
		[Fact]
		public void ABackslashInAFileNameIsANameCharOnUnix() {
			Assert.SkipWhen(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "'\\' is a separator on Windows");
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			WriteAssembly(Path.Combine(AppDir, "0\\Foo.dll"), "Foo", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "Foo.dll"), "Foo", "1.0.0.0");
			Assert.Equal(Path.GetFullPath(Path.Combine(AppDir, "Foo.dll")), Create(app).Resolve(new AssemblyRefUser("Foo"), null)?.ManifestModule?.Location);
		}

		// The runtime's binder: simple name (case insensitive) and culture, no public key token, version >= requested
		[Fact]
		public void AnAssemblyIsResolvedLikeTheRuntimeResolvesIt() {
			AddNetCoreApp("8.0.1");
			var r = Create(WriteFrameworkDependentApp());
			var token = new PublicKeyToken("b03f5f7f11d50a3a");

			var asm = r.Resolve(new AssemblyRefUser("System.Runtime", new Version(4, 2, 0, 0), token), null);
			Assert.NotNull(asm);
			Assert.Equal(new Version(8, 0, 0, 0), asm.Version);
			Assert.Same(asm, r.Resolve(new AssemblyRefUser("SYSTEM.RUNTIME", new Version(8, 0, 0, 0), new PublicKeyToken("0123456789abcdef")), null));
			Assert.Same(asm, r.Resolve(new AssemblyRefUser("System.Runtime"), null));
			// A higher version isn't loaded by the runtime
			Assert.Null(r.Resolve(new AssemblyRefUser("System.Runtime", new Version(9, 0, 0, 0), token), null));
			Assert.Null(r.Resolve(new AssemblyRefUser("System.Runtime", new Version(8, 0, 0, 1), token), null));
			// mscorlib is the facade in the framework
			Assert.Equal(new Version(4, 0, 0, 0), r.Resolve(new AssemblyRefUser("mscorlib", new Version(4, 0, 0, 0)), null)?.Version);
			Assert.Null(r.Resolve(new AssemblyRefUser("System.Missing"), null));
			Assert.Null(r.Resolve(new AssemblyRefUser("../System.Runtime"), null));
			Assert.Null(r.Resolve((IAssembly?)null, null));
			Assert.Equal(new[] { "System.Runtime", "mscorlib" }, r.GetCachedAssemblies().Select(a => a.Name.String).OrderBy(a => a, StringComparer.Ordinal));
		}

		// The file has another assembly name: the runtime doesn't use it
		[Fact]
		public void AFileWithAnotherAssemblyNameIsNotUsed() {
			AddNetCoreApp("8.0.1");
			var r = Create(WriteFrameworkDependentApp());
			File.Copy(Path.Combine(AppDir, "App.dll"), Path.Combine(Root, "shared", NetCoreApp, "8.0.1", "System.Text.Json.dll"), overwrite: true);
			Assert.Null(r.Resolve(new AssemblyRefUser("System.Text.Json"), null));
		}

		// The app needs .NET 10 but only .NET 8 is installed: the lower assembly versions are used
		[Fact]
		public void AnOlderFrameworkThanTheRequestedOneResolvesLowerVersions() {
			AddNetCoreApp("8.0.1");
			var r = Create(WriteFrameworkDependentApp("10.0.0"));
			Assert.False(r.Frameworks[0].IsRollForwardMatch);
			Assert.NotNull(r.Resolve(new AssemblyRefUser("System.Runtime", new Version(10, 0, 0, 0)), null));
		}

		// Only the older framework's assemblies resolve lower versions, not the app's
		[Fact]
		public void AnOlderFrameworkDoesNotResolveLowerVersionsOfTheAppsAssemblies() {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp("10.0.0");
			WriteAssembly(Path.Combine(AppDir, "Lib.dll"), "Lib", "1.0.0.0");
			var r = Create(app);
			Assert.False(r.Frameworks[0].IsRollForwardMatch);
			Assert.Null(r.Resolve(new AssemblyRefUser("Lib", new Version(2, 0, 0, 0)), null));
			Assert.NotNull(r.Resolve(new AssemblyRefUser("Lib", new Version(1, 0, 0, 0)), null));
			Assert.NotNull(r.Resolve(new AssemblyRefUser("System.Runtime", new Version(10, 0, 0, 0)), null));
		}

		// A search path that is the older framework's directory, written another way (eg. with ".." or other
		// separators): its assemblies are the framework's, the lower versions are used too
		[Fact]
		public void AnOlderFrameworksDirectoryInTheSearchPathsIsFoundIfItsPathIsWrittenAnotherWay() {
			AddNetCoreApp("8.0.1");
			var r = Create(WriteFrameworkDependentApp("10.0.0"));
			WriteAssembly(Path.Combine(Root, "shared", NetCoreApp, "8.0.1", "Extra.dll"), "Extra", "8.0.0.0");
			r.PostSearchPaths.Add(Path.Combine(Root, "shared", "x", "..", NetCoreApp, "8.0.1"));
			Assert.NotNull(r.Resolve(new AssemblyRefUser("Extra", new Version(10, 0, 0, 0)), null));
		}

		// The app's main file was renamed, so its assembly has another name: the runtime loads the file first and then finds
		// the assembly by its name.
		// Fixed in this commit: it wasn't found, or it was the file with the old name if it's still there
		[Theory]
		[InlineData("old name", false)]
		[InlineData("old name", true)]
		[InlineData("new name", false)]
		[InlineData("other file", false)]
		public void AReferenceToARenamedAppIsTheApp(string nameInDepsJson, bool hasOldFile) {
			AddNetCoreApp("8.0.1");
			WriteAssembly(Path.Combine(AppDir, "Cleaned.dll"), "App", "2.0.0.0");
			if (hasOldFile)
				WriteAssembly(Path.Combine(AppDir, "App.dll"), "App", "2.0.0.0");
			WriteAppDeps("", "", appName: nameInDepsJson switch {
				"old name" => "App",
				"new name" => "Cleaned",
				_ => "Other",
			});
			if (nameInDepsJson != "new name")
				File.Move(Path.Combine(AppDir, (nameInDepsJson == "old name" ? "App" : "Other") + ".deps.json"), Path.Combine(AppDir, "Cleaned.deps.json"));
			var r = Create(WriteFrameworkDependentApp(appName: "Cleaned"));

			Assert.Null(r.Resolve(new AssemblyRefUser("Missing"), null));
			Assert.Null(r.Resolve(new AssemblyRefUser("Cleaned"), null));
			Assert.NotNull(r.Resolve(new AssemblyRefUser("System.Runtime"), null));
			Assert.Equal("app/Cleaned.dll", r.Resolve(new AssemblyRefUser("App", new Version(1, 0, 0, 0)), null)?.ManifestModule?.Location is string location ? Rel(location) : null);
		}

		[Fact]
		public void TheSearchPathsAndTheCacheAreUsed() {
			AddNetCoreApp("8.0.1");
			var r = Create(WriteFrameworkDependentApp());
			var pre = Path.Combine(temp.Path, "pre");
			var post = Path.Combine(temp.Path, "post");
			WriteAssembly(Path.Combine(pre, "System.Text.Json.dll"), "System.Text.Json", "8.0.0.0");
			WriteAssembly(Path.Combine(post, "Plugin.dll"), "Plugin", "2.0.0.0");
			r.PreSearchPaths.Add(pre);
			r.PostSearchPaths.Add(post);

			Assert.Equal(Path.Combine(pre, "System.Text.Json.dll"), r.Resolve(new AssemblyRefUser("System.Text.Json"), null)?.ManifestModule?.Location);
			Assert.NotNull(r.Resolve(new AssemblyRefUser("Plugin"), null));

			var user = new AssemblyDefUser("User", new Version(3, 0, 0, 0));
			user.Modules.Add(new ModuleDefUser("User.dll"));
			Assert.True(r.AddToCache(user));
			Assert.False(r.AddToCache(new AssemblyDefUser("user", new Version(3, 0, 0, 0))));
			Assert.Same(user, r.Resolve(new AssemblyRefUser("User", new Version(2, 0, 0, 0)), null));
			Assert.True(r.Remove(user));
			Assert.False(r.Remove(user));
			Assert.Null(r.Resolve(new AssemblyRefUser("User"), null));
			r.Clear();
			Assert.Empty(r.GetCachedAssemblies());
			Assert.False(r.AddToCache((AssemblyDef?)null));
			Assert.False(r.AddToCache((ModuleDef?)null));
			Assert.False(r.Remove((AssemblyDef?)null));
			Assert.False(r.Remove((ModuleDef?)null));
			Assert.Empty(r.GetCachedAssemblies());
		}

		// It was only removed from the cache with its current name, and the other name returned an assembly that the user could
		// have disposed
		[Fact]
		public void RemovedAssemblyIsNotFoundWithItsOldName() {
			AddNetCoreApp("8.0.1");
			var r = Create(WriteFrameworkDependentApp());
			var post = Path.Combine(temp.Path, "post");
			WriteAssembly(Path.Combine(post, "Plugin.dll"), "Plugin", "2.0.0.0");
			r.PostSearchPaths.Add(post);
			var asm = r.Resolve(new AssemblyRefUser("Plugin"), null)!;
			asm.Name = "Renamed";
			Assert.True(r.AddToCache(asm));
			Assert.Same(asm, r.Resolve(new AssemblyRefUser("Plugin"), null));
			Assert.Same(asm, r.Resolve(new AssemblyRefUser("Renamed"), null));

			Assert.True(r.Remove(asm));
			Assert.Empty(r.GetCachedAssemblies());
			Assert.False(r.Remove(asm));
			Assert.Null(r.Resolve(new AssemblyRefUser("Renamed"), null));
			var newAsm = r.Resolve(new AssemblyRefUser("Plugin"), null);
			Assert.NotNull(newAsm);
			Assert.NotSame(asm, newAsm);
			asm.ManifestModule!.Dispose();
			r.Clear();
		}

		// .NET 5 and later can't load WinMD files: a Windows Runtime reference isn't resolved (a framework assembly with
		// its name isn't used)
		[Fact]
		public void AWindowsRuntimeReferenceIsNotResolved() {
			AddNetCoreApp("8.0.1");
			var r = Create(WriteFrameworkDependentApp());
			var winRT = new AssemblyRefUser("System.Runtime", new Version(8, 0, 0, 0));
			winRT.Attributes |= AssemblyAttributes.ContentType_WindowsRuntime;
			Assert.Null(r.Resolve(winRT, null));
			Assert.NotNull(r.Resolve(new AssemblyRefUser("System.Runtime", new Version(8, 0, 0, 0)), null));
			Assert.Null(r.Resolve(winRT, null));
		}

		// A library has no runtimeconfig.json: the frameworks of its target framework are used, and its directory
		[Fact]
		public void TheFrameworksOfALibraryAreFoundFromItsTargetFramework() {
			AddNetCoreApp("8.0.1");
			AddNetCoreApp("8.0.3");
			AddNetCoreApp("9.0.0");
			AddFramework(AspNetCoreApp, "8.0.3", [("Microsoft.AspNetCore", "8.0.0.0")], [(NetCoreApp, "8.0.3")]);
			Directory.CreateDirectory(AppDir);
			var lib = WriteNet8Library("Lib", references: GetImage("Microsoft.AspNetCore", "8.0.0.0"));
			WriteAssembly(Path.Combine(AppDir, "Other.dll"), "Other", "1.0.0.0");

			var r = Create(lib);
			Assert.True(r.IsTargetFrameworkGuess);
			Assert.Equal("Microsoft.AspNetCore.App 8.0.3;Microsoft.NETCore.App 8.0.3", Fx(r));
			Assert.Contains("app/Other.dll", RelTpa(r));
			Assert.NotNull(r.Resolve(new AssemblyRefUser("Microsoft.AspNetCore"), null));

			// Microsoft.AspNetCore.App 8.0.3 references Microsoft.NETCore.App 8.0.3 (Minor): the host's merged roll forward
			// setting is LatestMinor
			var options = Options();
			options.LibraryRollForward = DotNetRollForward.LatestMajor;
			Assert.Equal("Microsoft.AspNetCore.App 8.0.3;Microsoft.NETCore.App 8.0.3", Fx(Create(lib, options)));
			Directory.Delete(Path.Combine(Root, "shared", AspNetCoreApp), recursive: true);
			Assert.Equal("Microsoft.NETCore.App 9.0.0", Fx(Create(lib, options)));
		}

		string WriteNet8Library(string name, byte[]? references = null) => WriteLibraryInApp(name, ".NETCoreApp,Version=v8.0", references);

		// A library with a target framework that can reference another assembly
		string WriteLibraryInApp(string name, string targetFramework, byte[]? references) {
			var compilerOptions = new CSharpCompilerOptions { AssemblyName = name };
			var source = $"[assembly: System.Runtime.Versioning.TargetFramework(\"{targetFramework}\")] public class D {{ }}";
			if (references is not null) {
				compilerOptions.References.Add(references);
				source += " public class E : C { }";
			}
			var path = Path.Combine(AppDir, name + ".dll");
			Directory.CreateDirectory(AppDir);
			File.WriteAllBytes(path, CSharpCompiler.Compile(source, compilerOptions).Image);
			return path;
		}

		// ASP.NET Core 10 references Microsoft.NETCore.App 10: it's only used if the library references ASP.NET Core
		[Fact]
		public void ALibraryOnlyUsesTheFrameworksItReferences() {
			AddNetCoreApp("8.0.1");
			AddNetCoreApp("10.0.0", "10.0.0.0");
			AddFramework(AspNetCoreApp, "10.0.0", [("Microsoft.AspNetCore", "10.0.0.0"), ("System.Runtime", "10.0.0.0")], [(NetCoreApp, "10.0.0")]);
			AddFramework("Microsoft.WindowsDesktop.App", "8.0.1", [("PresentationFramework", "8.0.0.0"), ("WindowsBase", "8.0.0.0")], [(NetCoreApp, "8.0.1")]);
			// WindowsBase is also in Microsoft.NETCore.App
			AddFramework(NetCoreApp, "8.0.1", [("System.Runtime", "8.0.0.0"), ("WindowsBase", "4.0.0.0")]);

			Assert.Equal("Microsoft.NETCore.App 8.0.1", Fx(Create(WriteNet8Library("Console"))));
			Assert.Equal("Microsoft.NETCore.App 8.0.1", Fx(Create(WriteNet8Library("Base", GetImage("WindowsBase", "4.0.0.0")))));
			Assert.Equal("Microsoft.AspNetCore.App 10.0.0;Microsoft.NETCore.App 10.0.0", Fx(Create(WriteNet8Library("Web", GetImage("Microsoft.AspNetCore", "10.0.0.0")))));
			Assert.Equal("Microsoft.WindowsDesktop.App 8.0.1;Microsoft.NETCore.App 8.0.1", Fx(Create(WriteNet8Library("Wpf", GetImage("PresentationFramework", "8.0.0.0")))));
		}

		// A library without a .NET version (.NET Standard, .NET Framework) uses the latest version of the frameworks it
		// references. A .NET Framework library's ASP.NET isn't ASP.NET Core.
		[Fact]
		public void ALibraryWithoutADotNetVersionUsesTheLatestFrameworksItReferences() {
			AddNetCoreApp("8.0.1");
			AddNetCoreApp("10.0.0", "10.0.0.0");
			AddFramework(AspNetCoreApp, "8.0.1", [("Microsoft.AspNetCore", "8.0.0.0")], [(NetCoreApp, "8.0.1")]);
			AddFramework(AspNetCoreApp, "10.0.0", [("Microsoft.AspNetCore", "10.0.0.0")], [(NetCoreApp, "10.0.0")]);
			AddFramework("Microsoft.WindowsDesktop.App", "8.0.1", [("PresentationFramework", "8.0.0.0")], [(NetCoreApp, "8.0.1")]);
			AddFramework("Microsoft.WindowsDesktop.App", "10.0.0", [("PresentationFramework", "10.0.0.0")], [(NetCoreApp, "10.0.0")]);
			const string NetStandard = ".NETStandard,Version=v2.0", NetFramework = ".NETFramework,Version=v4.8";
			var aspNet = GetImage("Microsoft.AspNetCore", "8.0.0.0");
			var wpf = GetImage("PresentationFramework", "4.0.0.0");

			Assert.Equal("Microsoft.NETCore.App 10.0.0", Fx(Create(WriteLibraryInApp("Std", NetStandard, null))));
			Assert.Equal("Microsoft.AspNetCore.App 10.0.0;Microsoft.NETCore.App 10.0.0", Fx(Create(WriteLibraryInApp("StdWeb", NetStandard, aspNet))));
			Assert.Equal("Microsoft.WindowsDesktop.App 10.0.0;Microsoft.NETCore.App 10.0.0", Fx(Create(WriteLibraryInApp("StdWpf", NetStandard, wpf))));
			Assert.Equal("Microsoft.NETCore.App 10.0.0", Fx(Create(WriteLibraryInApp("FxWeb", NetFramework, aspNet))));
			Assert.Equal("Microsoft.WindowsDesktop.App 10.0.0;Microsoft.NETCore.App 10.0.0", Fx(Create(WriteLibraryInApp("FxWpf", NetFramework, wpf))));
		}

		[Fact]
		public void ANetStandardLibraryUsesTheLatestDotNet() {
			AddNetCoreApp("8.0.1");
			AddNetCoreApp("9.0.2");
			AddNetCoreApp("10.0.0-rc.1");
			Directory.CreateDirectory(AppDir);
			var lib = Path.Combine(AppDir, "Lib.dll");
			File.WriteAllBytes(lib, CSharpCompiler.Compile("[assembly: System.Runtime.Versioning.TargetFramework(\".NETStandard,Version=v2.0\")] public class C { }", new CSharpCompilerOptions { AssemblyName = "Lib" }).Image);
			Assert.Equal("Microsoft.NETCore.App 9.0.2", Fx(Create(lib)));
		}

		string WriteNetStandardLibrary() {
			Directory.CreateDirectory(AppDir);
			var lib = Path.Combine(AppDir, "Std.dll");
			File.WriteAllBytes(lib, CSharpCompiler.Compile("[assembly: System.Runtime.Versioning.TargetFramework(\".NETStandard,Version=v2.0\")] public class C { }", new CSharpCompilerOptions { AssemblyName = "Std" }).Image);
			return lib;
		}

		// A library's .NET version can be set (eg. a .NET Standard library and .NET 8), it rolls forward with LibraryRollForward
		[Fact]
		public void TheFrameworkVersionOfALibraryCanBeSet() {
			AddNetCoreApp("8.0.1");
			AddNetCoreApp("8.0.3");
			AddNetCoreApp("9.0.2");
			var std = WriteNetStandardLibrary();
			var net8 = WriteNet8Library("Net8");
			var options = Options();

			options.LibraryFrameworkVersion = new Version(8, 0);
			Assert.Equal("Microsoft.NETCore.App 8.0.3", Fx(Create(std, options)));
			options.LibraryFrameworkVersion = new Version(9, 0);
			Assert.Equal("Microsoft.NETCore.App 9.0.2", Fx(Create(net8, options)));
			options.LibraryFrameworkVersion = new Version(8, 0, 2);
			options.LibraryRollForward = DotNetRollForward.Disable;
			Assert.Equal("Microsoft.NETCore.App 8.0.3 (closest)", Fx(Create(net8, options)));
			// An app uses its runtimeconfig.json
			Assert.Equal("Microsoft.NETCore.App 8.0.3", Fx(Create(WriteFrameworkDependentApp(), options)));
		}

		// The SDK's reference pack: packs/<name>.Ref/<version>/ref/<tfm>/ and data/FrameworkList.xml with the versions
		string AddReferencePack(string name, string version, string tfm, params (string name, string asmVersion)[] assemblies) {
			var dir = Path.Combine(Root, "packs", name + ".Ref", version, "ref", tfm);
			foreach (var a in assemblies)
				WriteAssembly(Path.Combine(dir, a.name + ".dll"), a.name, a.asmVersion);
			WriteText(Path.Combine(dir, "System.Runtime.xml"), "<doc/>");
			var files = string.Concat(assemblies.Select(a => $"<File Type=\"Managed\" Path=\"ref/{tfm}/{a.name}.dll\" AssemblyName=\"{a.name}\" AssemblyVersion=\"{a.asmVersion}\" FileVersion=\"{a.asmVersion}\" />"));
			WriteText(Path.Combine(Root, "packs", name + ".Ref", version, "data", "FrameworkList.xml"), $"<FileList FrameworkName=\"{name}\"><File Type=\"Analyzer\" Path=\"analyzers/x.dll\" AssemblyVersion=\"42.0.0.0\" />{files}</FileList>");
			return dir;
		}

		// A reference pack has no deps.json: its assemblies have the versions in its FrameworkList.xml, an older copy in the
		// library's directory (it has no version) is replaced like by a framework's assembly, a newer one in the
		// library's deps.json isn't
		[Fact]
		public void AReferencePackReplacesOlderAssembliesOfTheLibrary() {
			AddNetCoreApp("8.0.1");
			var pack = AddReferencePack(NetCoreApp, "8.0.11", "net8.0", ("System.Runtime", "8.0.0.0"), ("System.Text.Json", "8.0.0.0"), ("System.Memory", "8.0.0.0"));
			var lib = WriteNet8Library("Lib");
			WriteAssembly(Path.Combine(AppDir, "System.Runtime.dll"), "System.Runtime", "4.2.0.0");
			WriteAssembly(Path.Combine(AppDir, "Other.dll"), "Other", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "System.Text.Json.dll"), "System.Text.Json", "9.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "System.Memory.dll"), "System.Memory", "4.0.1.0");
			WriteAppDeps(@"""System.Text.Json/9.0.0"": { ""runtime"": { ""lib/net8.0/System.Text.Json.dll"": { ""assemblyVersion"": ""9.0.0.0"", ""fileVersion"": ""9.0.0.0"" } } },
    ""System.Memory/4.5.0"": { ""runtime"": { ""lib/netstandard2.0/System.Memory.dll"": { ""assemblyVersion"": ""4.0.1.0"", ""fileVersion"": ""4.6.0.0"" } } }",
				@"""System.Text.Json/9.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" },
    ""System.Memory/4.5.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }", appName: "Lib");
			var options = Options();
			options.UseReferencePacks = true;

			var tpa = RelTpa(Create(lib, options)).ToList();
			Assert.Contains("dotnet/packs/Microsoft.NETCore.App.Ref/8.0.11/ref/net8.0/System.Runtime.dll", tpa);
			Assert.Contains("dotnet/packs/Microsoft.NETCore.App.Ref/8.0.11/ref/net8.0/System.Memory.dll", tpa);
			Assert.Contains("app/System.Text.Json.dll", tpa);
			Assert.Contains("app/Other.dll", tpa);
			Assert.DoesNotContain("app/System.Runtime.dll", tpa);

			// Without FrameworkList.xml a pack's assembly replaces an assembly without a version (like the host's merge)
			File.Delete(Path.Combine(Root, "packs", NetCoreApp + ".Ref", "8.0.11", "data", "FrameworkList.xml"));
			tpa = [.. RelTpa(Create(lib, options))];
			Assert.Contains("dotnet/packs/Microsoft.NETCore.App.Ref/8.0.11/ref/net8.0/System.Runtime.dll", tpa);
			Assert.Contains("app/System.Text.Json.dll", tpa);
			// An invalid FrameworkList.xml is like a missing one
			WriteText(Path.Combine(Root, "packs", NetCoreApp + ".Ref", "8.0.11", "data", "FrameworkList.xml"), "<FileList><File");
			Assert.Equal(tpa, [.. RelTpa(Create(lib, options))]);
		}

		// DOTNET_DISABLE_RUNTIME_VERSIONS only disables runtime versions
		[Fact]
		public void ADisabledRuntimeVersionDoesNotDisableAReferencePack() {
			AddNetCoreApp("8.0.11");
			AddReferencePack(NetCoreApp, "8.0.11", "net8.0", ("System.Runtime", "8.0.0.0"));
			var lib = WriteNet8Library("Lib");
			var options = EnvOptions(new Dictionary<string, string> { ["DOTNET_DISABLE_RUNTIME_VERSIONS"] = "8.0.11" });
			options.DotNetRoot = Root;
			options.UseReferencePacks = true;
			var fx = Assert.Single(Create(lib, options).Frameworks);
			Assert.True(fx.IsReferencePack);
			Assert.Equal("8.0.11", fx.Version);
		}

		[Fact]
		public void ALibraryCanUseTheReferencePacks() {
			AddNetCoreApp("8.0.1");
			AddFramework(AspNetCoreApp, "8.0.1", [("Microsoft.AspNetCore", "8.0.0.0")], [(NetCoreApp, "8.0.1")]);
			var pack = AddReferencePack(NetCoreApp, "8.0.11", "net8.0", ("System.Runtime", "8.0.0.0"), ("netstandard", "2.1.0.0"));
			AddReferencePack(NetCoreApp, "9.0.0", "net9.0", ("System.Runtime", "9.0.0.0"));
			// Not a pack version (no ref/<tfm>/ directory)
			Directory.CreateDirectory(Path.Combine(Root, "packs", NetCoreApp + ".Ref", "8.0.20", "ref"));
			var lib = WriteNet8Library("Lib");
			var options = Options();
			options.UseReferencePacks = true;

			var r = Create(lib, options);
			Assert.Equal("Microsoft.NETCore.App 8.0.11", Fx(r));
			var fx = Assert.Single(r.Frameworks);
			Assert.True(fx.IsReferencePack);
			Assert.Equal(pack, fx.Directory);
			var tpa = RelTpa(r).ToList();
			Assert.Contains("dotnet/packs/Microsoft.NETCore.App.Ref/8.0.11/ref/net8.0/System.Runtime.dll", tpa);
			Assert.Contains("dotnet/packs/Microsoft.NETCore.App.Ref/8.0.11/ref/net8.0/netstandard.dll", tpa);
			// The runtime isn't used (System.Private.CoreLib)
			Assert.DoesNotContain(tpa, a => a.StartsWith("dotnet/shared/", StringComparison.Ordinal));
			Assert.Equal(new Version(8, 0, 0, 0), r.Resolve(new AssemblyRefUser("System.Runtime", new Version(8, 0, 0, 0)), null)?.Version);

			// The pack's version rolls forward like a framework's
			options.LibraryFrameworkVersion = new Version(9, 0);
			Assert.Equal("Microsoft.NETCore.App 9.0.0", Fx(Create(lib, options)));
			options.LibraryFrameworkVersion = null;
			// ASP.NET Core has no reference pack: its runtime is used
			Assert.Equal("Microsoft.AspNetCore.App 8.0.1;Microsoft.NETCore.App 8.0.11", Fx(Create(WriteNet8Library("Web", GetImage("Microsoft.AspNetCore", "8.0.0.0")), options)));
			// An app uses the runtime
			Assert.False(Assert.Single(Create(WriteFrameworkDependentApp(), options).Frameworks).IsReferencePack);
			// .NET Core 3.1's directory is ref/netcoreapp3.1/
			var oldPack = AddReferencePack(NetCoreApp, "3.1.0", "netcoreapp3.1", ("System.Runtime", "4.2.2.0"));
			options.LibraryFrameworkVersion = new Version(3, 1);
			options.LibraryRollForward = DotNetRollForward.LatestPatch;
			Assert.Equal(oldPack, Assert.Single(Create(lib, options).Frameworks).Directory);
			// Without a pack, the runtime is used
			Directory.Delete(Path.Combine(Root, "packs"), recursive: true);
			options.LibraryFrameworkVersion = null;
			options.LibraryRollForward = DotNetRollForward.Major;
			Assert.False(Assert.Single(Create(lib, options).Frameworks).IsReferencePack);
		}

		// Roll forward Disable uses the reference pack of the library's exact version
		[Fact]
		public void RollForwardDisableUsesTheReferencePackOfTheExactVersion() {
			AddNetCoreApp("8.0.1");
			var pack = AddReferencePack(NetCoreApp, "8.0.0", "net8.0", ("System.Runtime", "8.0.0.0"));
			AddReferencePack(NetCoreApp, "8.0.11", "net8.0", ("System.Runtime", "8.0.0.0"));
			var options = Options();
			options.UseReferencePacks = true;
			options.LibraryRollForward = DotNetRollForward.Disable;
			var fx = Assert.Single(Create(WriteNet8Library("Lib"), options).Frameworks);
			Assert.True(fx.IsReferencePack);
			Assert.Equal(pack, fx.Directory);
		}

		// A framework name with another case is the same framework on Windows (the same directory): it's used once
		[Fact]
		public void AFrameworkNameWithAnotherCaseIsUsedOnce() {
			AddNetCoreApp("8.0.1");
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""frameworks"": [{{""name"": {Json(NetCoreApp)}, ""version"": ""8.0.0""}}, {{""name"": {Json(NetCoreApp.ToLowerInvariant())}, ""version"": ""8.0.0""}}]}}}}");
			Assert.Equal("Microsoft.NETCore.App 8.0.1", Fx(Create(app)));
		}

		// The host would fail, dnlib uses the frameworks of the target framework
		[Theory]
		[InlineData("not json")]
		[InlineData("{\"runtimeOptions\": {\"framework\": {\"name\": 1, \"version\": \"8.0.0\"}}}")]
		[InlineData("{\"runtimeOptions\": {\"framework\": {\"name\": \"Microsoft.NETCore.App\"}}}")]
		[InlineData("{\"runtimeOptions\": {\"rollForward\": \"Sometimes\", \"framework\": {\"name\": \"Microsoft.NETCore.App\", \"version\": \"8.0.0\"}}}")]
		[InlineData("{\"runtimeOptions\": {\"framework\": {\"name\": \"Microsoft.NETCore.App\", \"version\": \"8.0.0\"}, \"includedFrameworks\": []}}")]
		[InlineData("{\"runtimeOptions\": {\"frameworks\": [{\"name\": \"A\", \"version\": \"1.0.0\"}, {\"name\": \"A\", \"version\": \"2.0.0\"}]}}")]
		[InlineData("{\"other\": 1}")]
		public void AnInvalidRuntimeConfigFileIsIgnored(string json) {
			AddNetCoreApp("8.0.1");
			var r = Create(WriteRuntimeConfig(json));
			Assert.True(r.IsTargetFrameworkGuess);
			// App.dll has no TargetFrameworkAttribute, its core library's version is the target (eg. 10.0 when the tests run on .NET 10)
			Assert.StartsWith("Microsoft.NETCore.App 8.0.1", Fx(r), StringComparison.Ordinal);
		}

		[Theory]
		[InlineData("not json")]
		[InlineData("{\"runtimeTarget\": 1, \"targets\": {}, \"libraries\": {}}")]
		[InlineData("{\"runtimeTarget\": \"t\", \"targets\": {\"t\": {\"L/1\": {\"runtime\": {\"a.dll\": 1}}}}, \"libraries\": {\"L/1\": {\"type\": \"package\"}}}")]
		[InlineData("{\"runtimeTarget\": \"t\", \"targets\": {\"t\": {\"L/1\": {\"runtime\": {\"a.dll\": {}}}}}, \"libraries\": {\"L/1\": {}}}")]
		[InlineData("{\"runtimeTarget\": \"t\", \"targets\": {\"t\": {\"L/1\": {\"runtimeTargets\": {\"a.dll\": {\"assetType\": \"runtime\"}}}}}, \"libraries\": {\"L/1\": {\"type\": \"package\"}}}")]
		public void AnInvalidDepsJsonFileIsLikeAMissingOne(string json) {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			WriteText(Path.Combine(AppDir, "App.deps.json"), json);
			WriteAssembly(Path.Combine(AppDir, "Lib.dll"), "Lib", "1.0.0.0");
			var r = Create(app);
			Assert.Equal("Microsoft.NETCore.App 8.0.1", Fx(r));
			Assert.Contains("app/App.dll", RelTpa(r));
			Assert.Contains("app/Lib.dll", RelTpa(r));
			Assert.Equal(new[] { Path.GetFullPath(AppDir) }, r.ResourceDirectories);
		}

		[Fact]
		public void NoDotNetInstallationResolvesTheAppsAssemblies() {
			var options = Options();
			options.DotNetRoot = Path.Combine(temp.Path, "missing");
			var app = WriteFrameworkDependentApp();
			var r = Create(app, options);
			Assert.Empty(r.Frameworks);
			Assert.Equal(new[] { "app/App.dll" }, RelTpa(r));
		}

		[Fact]
		public void AModuleFromAByteArrayOnlyUsesTheFrameworks() {
			AddNetCoreApp("8.0.1");
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile("[assembly: System.Runtime.Versioning.TargetFramework(\".NETCoreApp,Version=v8.0\")] public class C { }").Image);
			var r = new DotNetAssemblyResolver(module, Options());
			Assert.Null(r.AppDirectory);
			Assert.Equal("Microsoft.NETCore.App 8.0.1", Fx(r));

			// The .NET installation is found without an app host
			var options = Options();
			options.DotNetRoot = null;
			options.UseEnvironmentVariables = true;
			options.EnvironmentVariables = name => name == "DOTNET_ROOT" ? Root : null;
			r = new DotNetAssemblyResolver(module, options);
			Assert.Equal(Path.GetFullPath(Root), r.DotNetRoot);
			Assert.Equal("Microsoft.NETCore.App 8.0.1", Fx(r));
		}

		// A relative path to a missing app (in the current directory): there's no app host, the frameworks are guessed
		[Fact]
		public void AMissingAppInTheCurrentDirectoryUsesTheDotNetRootVariable() {
			AddNetCoreApp("8.0.1");
			var options = Options();
			options.DotNetRoot = null;
			options.UseEnvironmentVariables = true;
			options.EnvironmentVariables = name => name == "DOTNET_ROOT" ? Root : null;
			var r = new DotNetAssemblyResolver("dnlib-missing-app-" + Guid.NewGuid().ToString("N") + ".dll", options);
			Assert.Equal(Path.GetFullPath(Root), r.DotNetRoot);
			Assert.True(r.IsTargetFrameworkGuess);
		}

		[Fact]
		public void AdditionalProbingPathsAreUsed() {
			AddNetCoreApp("8.0.1");
			var cache = Path.Combine(temp.Path, "nuget");
			WriteAssembly(Path.Combine(cache, "pkg", "2.0.0", "lib", "net8.0", "Pkg.dll"), "Pkg", "2.0.0.0");
			WriteAppDeps(@"""Pkg/2.0.0"": { ""runtime"": { ""lib/net8.0/Pkg.dll"": {} } }", @"""Pkg/2.0.0"": { ""type"": ""package"", ""serviceable"": false, ""sha512"": """", ""path"": ""pkg/2.0.0"" }");
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""framework"": {{""name"": {Json(NetCoreApp)}, ""version"": ""8.0.0""}}, ""additionalProbingPaths"": [{Json(cache)}]}}}}");
			Assert.Contains("nuget/pkg/2.0.0/lib/net8.0/Pkg.dll", RelTpa(Create(app)));
		}

		[Fact]
		public void NamesOfAdditionalProbingPathsCanDifferOnlyInCase() {
			using var probeDir = new TempDirectory();
			Assert.SkipUnless(CaseSensitiveDirectory.TryEnable(probeDir.Path), "The file system isn't case sensitive");
			AddNetCoreApp("8.0.1");
			string lower = probeDir.GetPath("nuget"), upper = probeDir.GetPath("NUGET");
			Directory.CreateDirectory(lower);
			WriteAssembly(Path.Combine(upper, "pkg", "2.0.0", "lib", "net8.0", "Pkg.dll"), "Pkg", "2.0.0.0");
			WriteAppDeps(@"""Pkg/2.0.0"": { ""runtime"": { ""lib/net8.0/Pkg.dll"": {} } }", @"""Pkg/2.0.0"": { ""type"": ""package"", ""serviceable"": false, ""sha512"": """", ""path"": ""pkg/2.0.0"" }");
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""framework"": {{""name"": {Json(NetCoreApp)}, ""version"": ""8.0.0""}}, ""additionalProbingPaths"": [{Json(lower)}, {Json(upper)}]}}}}");
			Assert.Contains(Create(app).AssemblyPaths, a => a.StartsWith(upper, StringComparison.Ordinal));
		}

		// The host: missing directories are ignored, |arch|/|tfm| is replaced, the frameworks' paths are used too.
		// A path with invalid chars doesn't throw (.NET Framework's Path methods throw).
		[Fact]
		public void AdditionalProbingPathsAreUsedLikeTheHostUsesThem() {
			AddFramework(NetCoreApp, "8.0.1", [("System.Runtime", "8.0.0.0")]);
			var fxCache = Path.Combine(temp.Path, "fxcache");
			WriteText(Path.Combine(Root, "shared", NetCoreApp, "8.0.1", NetCoreApp + ".runtimeconfig.json"),
				$@"{{""runtimeOptions"": {{""additionalProbingPaths"": [{Json(fxCache)}]}}}}");
			var store = Path.Combine(temp.Path, "store");
			WriteAssembly(Path.Combine(store, "x64", "net8.0", "a", "1.0.0", "A.dll"), "A", "1.0.0.0");
			WriteAssembly(Path.Combine(fxCache, "b", "1.0.0", "B.dll"), "B", "1.0.0.0");
			WriteAppDeps(@"""A/1.0.0"": { ""runtime"": { ""A.dll"": {} } }, ""B/1.0.0"": { ""runtime"": { ""B.dll"": {} } }",
				@"""A/1.0.0"": { ""type"": ""package"", ""serviceable"": false, ""sha512"": """", ""path"": ""a/1.0.0"" },
				  ""B/1.0.0"": { ""type"": ""package"", ""serviceable"": false, ""sha512"": """", ""path"": ""b/1.0.0"" }");
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""tfm"": ""net8.0"", ""framework"": {{""name"": {Json(NetCoreApp)}, ""version"": ""8.0.0""}},
				""additionalProbingPaths"": [{Json(Path.Combine(temp.Path, "missing"))}, """", ""a\u0000b"", ""a|b"", ""\u0000|arch|/|tfm|"", {Json(store + "/|arch|/|tfm|")}]}}}}");
			var tpa = RelTpa(Create(app)).ToArray();
			Assert.Contains("store/x64/net8.0/a/1.0.0/A.dll", tpa);
			Assert.Contains("fxcache/b/1.0.0/B.dll", tpa);
		}

		// The runtime fails if the found version is too old, dnlib tries the other search paths
		[Fact]
		public void AnAssemblyWithATooOldVersionIsNotUsedIfAnotherPathHasANewerOne() {
			AddNetCoreApp("8.0.1");
			var r = Create(WriteFrameworkDependentApp());
			var pre = Path.Combine(temp.Path, "pre");
			var post = Path.Combine(temp.Path, "post");
			WriteAssembly(Path.Combine(pre, "Lib.dll"), "Lib", "1.0.0.0");
			WriteAssembly(Path.Combine(pre, "Lib.exe"), "Lib", "1.5.0.0");
			WriteAssembly(Path.Combine(post, "Lib.dll"), "Lib", "2.0.0.0");
			r.PreSearchPaths.Add(pre);
			r.PostSearchPaths.Add(post);
			Assert.Equal(Path.Combine(post, "Lib.dll"), r.Resolve(new AssemblyRefUser("Lib", new Version(2, 0, 0, 0)), null)?.ManifestModule?.Location);

			// Only old versions: the highest one is cached (not a lower one that's found later), a reference to a lower
			// version gets it
			var post2 = Path.Combine(temp.Path, "post2");
			WriteAssembly(Path.Combine(post2, "Lib.dll"), "Lib", "0.5.0.0");
			var r2 = Create(WriteFrameworkDependentApp());
			r2.PreSearchPaths.Add(pre);
			r2.PostSearchPaths.Add(post2);
			Assert.Null(r2.Resolve(new AssemblyRefUser("Lib", new Version(3, 0, 0, 0)), null));
			Assert.Equal(Path.Combine(pre, "Lib.exe"), r2.Resolve(new AssemblyRefUser("Lib", new Version(1, 0, 0, 0)), null)?.ManifestModule?.Location);
		}

		[Fact]
		public void TheFrameworkListIsReadOnly() {
			AddNetCoreApp("8.0.1");
			var r = Create(WriteFrameworkDependentApp());
			Assert.True(r.Frameworks.IsReadOnly);
			Assert.Throws<NotSupportedException>(() => r.Frameworks[0] = r.Frameworks[0]);
			Assert.Equal("Microsoft.NETCore.App 8.0.1", r.Frameworks[0].ToString());
		}

		// The host joins strings: a rooted path in a deps.json or runtimeconfig.json file stays in its base directory.
		// Path.Combine() would return it (eg. a network path on Windows).
		[Fact]
		public void ARootedPathInAFileStaysInItsBaseDirectory() {
			AddNetCoreApp("8.0.1");
			var outside = Path.Combine(temp.Path, "outside");
			WriteAssembly(Path.Combine(outside, "R.dll"), "R", "1.0.0.0");
			WriteAssembly(Path.Combine(outside, "L.dll"), "L", "1.0.0.0");
			// A framework outside the shared directory
			var evilFx = Path.Combine(temp.Path, "evil", "Evil.App");
			WriteText(Path.Combine(evilFx, "8.0.1", "Evil.App.deps.json"), "{\"runtimeTarget\": \"t\", \"targets\": {\"t\": {}}, \"libraries\": {}}");
			var rooted = Path.Combine(outside, "R.dll").Replace('\\', '/');
			var localPath = Path.Combine(outside, "L.dll").Replace('\\', '/');
			WriteAppDeps("\"Ports/8.0.0\": { \"runtimeTargets\": { " + Json(rooted) + ": { \"rid\": \"linux\", \"assetType\": \"runtime\" } }, " +
				"\"runtime\": { \"lib/net8.0/L.dll\": { \"localPath\": " + Json(localPath) + " } } }", RidLibrary);
			var app = WriteRuntimeConfig("{\"runtimeOptions\": {\"frameworks\": [{\"name\": " + Json(NetCoreApp) + ", \"version\": \"8.0.0\"}, " +
				"{\"name\": " + Json(evilFx) + ", \"version\": \"8.0.0\"}]}}");
			var r = Create(app);
			Assert.Equal("Microsoft.NETCore.App 8.0.1", Fx(r));
			foreach (var path in r.AssemblyPaths)
				Assert.StartsWith(temp.Path, path, StringComparison.Ordinal);
			Assert.DoesNotContain(r.AssemblyPaths, a => a.StartsWith(outside, StringComparison.Ordinal));
			// A culture is a directory name
			Assert.Null(r.Resolve(new AssemblyRefUser("R", new Version(1, 0, 0, 0), null, outside), null));
		}

		// Other spellings of a framework's name (a path) aren't framework names, the framework is used once
		[Fact]
		public void AFrameworkIsResolvedOnceIfItHasOtherNames() {
			AddNetCoreApp("8.0.1");
			var names = new[] { NetCoreApp, "./" + NetCoreApp, ".//" + NetCoreApp, "x/../" + NetCoreApp };
			var app = WriteRuntimeConfig("{\"runtimeOptions\": {\"frameworks\": [" + string.Join(",", names.Select(a => "{\"name\": " + Json(a) + ", \"version\": \"8.0.0\"}")) + "]}}");
			Assert.Equal("Microsoft.NETCore.App 8.0.1", Fx(Create(app)));
		}

		// An app's runtimeconfig.json only has its framework (eg. WindowsDesktop or ASP.NET Core), the framework references
		// Microsoft.NETCore.App. If it isn't installed (WindowsDesktop on Linux, only the runtime is installed), the host
		// fails, dnlib uses Microsoft.NETCore.App of the framework's version and roll forward setting.
		[Theory]
		[InlineData("Microsoft.WindowsDesktop.App", "8.0.0", null, "Microsoft.NETCore.App 8.0.3")]
		[InlineData(AspNetCoreApp, "9.0.0", null, "Microsoft.NETCore.App 9.0.2")]
		[InlineData(AspNetCoreApp, "8.0.0", "LatestMajor", "Microsoft.NETCore.App 9.0.2")]
		[InlineData(AspNetCoreApp, "10.0.0", null, "Microsoft.NETCore.App 9.0.2 (closest)")]
		public void AnAppWhoseFrameworkIsNotInstalledUsesTheRuntime(string name, string version, string? rollForward, string expected) {
			AddNetCoreApp("8.0.1");
			AddNetCoreApp("8.0.3");
			AddNetCoreApp("9.0.2", "9.0.0.0");
			var r = Create(WriteFrameworkDependentApp(version, rollForward, name));
			Assert.Equal(expected, Fx(r));
			Assert.NotNull(r.Resolve(new AssemblyRefUser("System.Runtime"), null));
			Assert.NotNull(r.Resolve(new AssemblyRefUser("System.Private.CoreLib"), null));
		}

		// Two frameworks that aren't installed reference different versions: the host's retry (the references are
		// merged) uses Microsoft.NETCore.App of the higher version (8.0.0 Minor isn't compatible with 9.0.0: not a roll
		// forward match)
		[Fact]
		public void TwoFrameworksThatAreNotInstalledUseTheHigherRuntimeVersion() {
			AddNetCoreApp("8.0.1");
			AddNetCoreApp("9.0.2", "9.0.0.0");
			var app = WriteRuntimeConfig("{\"runtimeOptions\": {\"frameworks\": [{\"name\": \"Microsoft.WindowsDesktop.App\", \"version\": \"8.0.0\"}, {\"name\": \"Other.App\", \"version\": \"9.0.0\"}]}}");
			Assert.Equal("Microsoft.NETCore.App 9.0.2 (closest)", Fx(Create(app)));
			app = WriteRuntimeConfig("{\"runtimeOptions\": {\"frameworks\": [{\"name\": \"Microsoft.WindowsDesktop.App\", \"version\": \"9.0.0\"}, {\"name\": \"Other.App\", \"version\": \"9.0.1\"}]}}");
			Assert.Equal("Microsoft.NETCore.App 9.0.2", Fx(Create(app)));
		}

		// A runtimeconfig.json without frameworks is a self-contained app's. Without the runtime in the app directory
		// (and no deps.json), the host fails, dnlib guesses the frameworks.
		[Fact]
		public void ASelfContainedAppWithoutTheRuntimeUsesTheTargetFramework() {
			AddNetCoreApp("8.0.1");
			var r = Create(WriteRuntimeConfig("{\"runtimeOptions\": {\"tfm\": \"net8.0\", \"configProperties\": {\"a\": true}}}"));
			Assert.False(r.IsSelfContained);
			Assert.True(r.IsTargetFrameworkGuess);
			// The test's App.dll has no TargetFrameworkAttribute (its core library's version is used)
			Assert.StartsWith("Microsoft.NETCore.App 8.0.1", Fx(r), StringComparison.Ordinal);

			// With the runtime it's self-contained
			WriteAssembly(Path.Combine(AppDir, "System.Private.CoreLib.dll"), "System.Private.CoreLib", "8.0.0.0");
			r = Create(Path.Combine(AppDir, "App.dll"));
			Assert.True(r.IsSelfContained);
			Assert.Empty(r.Frameworks);
		}

		// No runtimeconfig.json file but the runtime is in the app's directory: the host runs it as a self-contained app.
		// Without a deps.json file all assemblies in the directory are used.
		[Fact]
		public void AnAppWithoutARuntimeConfigFileIsSelfContainedIfTheRuntimeIsInItsDirectory() {
			AddNetCoreApp("8.0.1");
			var app = Path.Combine(AppDir, "App.dll");
			WriteAssembly(app, "App", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "Lib.dll"), "Lib", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "System.Runtime.dll"), "System.Runtime", "10.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "System.Private.CoreLib.dll"), "System.Private.CoreLib", "10.0.0.0");
			WriteText(Path.Combine(AppDir, "libcoreclr.so"), "");

			var r = Create(app);
			Assert.True(r.IsSelfContained);
			Assert.False(r.IsTargetFrameworkGuess);
			Assert.Null(r.DotNetRoot);
			Assert.Empty(r.Frameworks);
			Assert.Equal(new[] { "app/App.dll", "app/Lib.dll", "app/System.Private.CoreLib.dll", "app/System.Runtime.dll" }, RelTpa(r));
			Assert.Equal(new Version(10, 0, 0, 0), r.Resolve(new AssemblyRefUser("System.Runtime", new Version(10, 0, 0, 0)), null)?.Version);

			// The factory finds no app (no runtimeconfig.json file), any assembly in the directory is resolved like one
			var options = new AssemblyResolverFactoryOptions { DotNetOptions = Options() };
			var lib = Path.Combine(AppDir, "Lib.dll");
			Assert.Null(AssemblyResolverFactory.FindApp(lib));
			foreach (var create in new Func<IAssemblyResolver>[] {
				() => AssemblyResolverFactory.Create(lib, options),
				() => AssemblyResolverFactory.CreateForApp(lib, options),
				() => {
					using var module = ModuleDefMD.Load(lib);
						return AssemblyResolverFactory.Create(module, options);
				},
			}) {
				var r2 = Assert.IsType<DotNetAssemblyResolver>(create());
				Assert.True(r2.IsSelfContained);
				Assert.False(r2.IsTargetFrameworkGuess);
				Assert.Empty(r2.Frameworks);
				Assert.Equal(Path.GetFullPath(lib), r2.AppPath);
				Assert.Equal(RelTpa(r), RelTpa(r2));
			}
		}

		// A framework name is a directory name in shared/: a name with separators or ".." isn't used (the host reads
		// that directory, eg. outside the .NET root)
		[Theory]
		[InlineData("../outside/Evil")]
		[InlineData("..")]
		[InlineData("shared/Evil")]
		public void AFrameworkNameWithAPathIsNotUsed(string name) {
			AddNetCoreApp("8.0.1");
			// Where the host (and dnlib before) found it: <root>/shared/<name>/1.0.0/<name>.deps.json
			var versionDir = Path.GetFullPath(Path.Combine(Path.Combine(Path.Combine(Root, "shared"), name), "1.0.0"));
			Directory.CreateDirectory(versionDir);
			WriteText(Path.GetFullPath(Path.Combine(versionDir, name + ".deps.json")), "{\"runtimeTarget\": \"t\", \"targets\": {\"t\": {}}, \"libraries\": {}}");
			var app = WriteRuntimeConfig("{\"runtimeOptions\": {\"frameworks\": [{\"name\": " + Json(name) + ", \"version\": \"1.0.0\"}, {\"name\": " + Json(NetCoreApp) + ", \"version\": \"8.0.0\"}]}}");
			Assert.Equal("Microsoft.NETCore.App 8.0.1", Fx(Create(app)));
		}

		// The version of a framework reference (rollForward Disable: the version directory) is a directory name.
		// The host also uses eg. "../../../outside", a directory outside the framework's directory.
		[Theory]
		[InlineData("../../../outside")]
		[InlineData("..")]
		public void AFrameworkVersionWithAPathIsNotUsed(string version) {
			AddNetCoreApp("8.0.1");
			var outside = Path.GetFullPath(Path.Combine(Path.Combine(Path.Combine(Root, "shared"), NetCoreApp), version));
			WriteText(Path.Combine(outside, NetCoreApp + ".deps.json"), "{\"runtimeTarget\": \"t\", \"targets\": {\"t\": {}}, \"libraries\": {}}");
			var app = WriteRuntimeConfig("{\"runtimeOptions\": {\"framework\": {\"name\": " + Json(NetCoreApp) + ", \"version\": " + Json(version) + ", \"rollForward\": \"Disable\"}}}");
			var r = Create(app);
			// The closest version, not the directory
			Assert.Equal("Microsoft.NETCore.App 8.0.1 (closest)", Fx(r));
		}

		// The host reads a missing "targets" or "libraries" like an empty object: the deps.json
		// file is valid and has no assets, the other DLLs in the app's directory aren't used
		[Theory]
		[InlineData("{\"runtimeTarget\": \"t\"}")]
		[InlineData("{\"runtimeTarget\": \"t\", \"targets\": {\"t\": {}}}")]
		[InlineData("{\"runtimeTarget\": \"t\", \"libraries\": {}}")]
		[InlineData("{\"runtimeTarget\": \"t\", \"targets\": {}, \"libraries\": {}}")]
		public void ADepsJsonFileWithoutTargetsOrLibrariesIsEmpty(string depsJson) {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			WriteText(Path.Combine(AppDir, "App.deps.json"), depsJson);
			WriteAssembly(Path.Combine(AppDir, "Other.dll"), "Other", "1.0.0.0");
			var tpa = RelTpa(Create(app));
			Assert.DoesNotContain("app/Other.dll", tpa);
			Assert.Contains("dotnet/shared/Microsoft.NETCore.App/8.0.1/System.Runtime.dll", tpa);
		}

		// The host only replaces '/' with '\' (Windows) in a library's path: a '\' is part of a name on Linux and macOS
		[Fact]
		public void ABackslashInALibraryPathIsANameCharOnUnix() {
			Assert.SkipWhen(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "'\\' is a separator on Windows");
			AddNetCoreApp("8.0.1");
			var cache = Path.Combine(temp.Path, "nuget");
			WriteAssembly(Path.Combine(cache, "pkg\\2.0.0", "lib", "net8.0", "Pkg.dll"), "Pkg", "2.0.0.0");
			WriteAppDeps(@"""Pkg/2.0.0"": { ""runtime"": { ""lib/net8.0/Pkg.dll"": {} } }", @"""Pkg/2.0.0"": { ""type"": ""package"", ""serviceable"": false, ""sha512"": """", ""path"": ""pkg\\2.0.0"" }");
			var app = WriteRuntimeConfig($@"{{""runtimeOptions"": {{""framework"": {{""name"": {Json(NetCoreApp)}, ""version"": ""8.0.0""}}, ""additionalProbingPaths"": [{Json(cache)}]}}}}");
			// Rel() makes the '\\' a '/', nuget/pkg/2.0.0 doesn't exist
			Assert.Contains("nuget/pkg/2.0.0/lib/net8.0/Pkg.dll", RelTpa(Create(app)));
			Assert.False(Directory.Exists(Path.Combine(cache, "pkg")));
		}

		// Two references to the same version with different build metadata (+a, +b) don't replace each other (the host
		// retries until its limit)
		[Fact]
		public void FrameworkReferencesThatOnlyDifferInTheirBuildAreTheSame() {
			var a = new dnlib.DotNet.DotNetHost.FxReference { Name = NetCoreApp };
			a.SetVersion("8.0.0+a");
			var b = a.Clone();
			b.SetVersion("8.0.0+b");
			Assert.True(a.SameAs(b));
			b.SetVersion("8.0.1+a");
			Assert.False(a.SameAs(b));

			AddNetCoreApp("8.0.1");
			AddFramework(AspNetCoreApp, "8.0.1", [("Microsoft.AspNetCore", "8.0.0.0")], [(NetCoreApp, "8.0.0+b")]);
			var app = WriteRuntimeConfig("{\"runtimeOptions\": {\"frameworks\": [{\"name\": " + Json(AspNetCoreApp) + ", \"version\": \"8.0.0\"}, {\"name\": " + Json(NetCoreApp) + ", \"version\": \"8.0.0+a\"}]}}");
			Assert.Equal("Microsoft.AspNetCore.App 8.0.1;Microsoft.NETCore.App 8.0.1", Fx(Create(app)));
		}

		// The app's main assembly: also if its app host was given
		[Fact]
		public void TheAppPathIsTheAppsMainAssembly() {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			var appHost = Path.Combine(AppDir, "App.exe");
			File.WriteAllText(appHost, "MZ not an app host");
			Assert.Equal(Path.GetFullPath(app), Create(app).AppPath);
			Assert.Equal(Path.GetFullPath(app), Create(appHost).AppPath);
			var lib = Path.Combine(temp.Path, "lib", "Lib.dll");
			WriteAssembly(lib, "Lib", "1.0.0.0");
			Assert.Equal(Path.GetFullPath(lib), Create(lib).AppPath);
			using var module = ModuleDefMD.Load(File.ReadAllBytes(app));
			Assert.Null(new DotNetAssemblyResolver(module, Options()).AppPath);
		}

		// Linux autofs and macOS automount: a lookup of /net/<host> mounts the host's NFS exports. A path from an app's
		// file (a probe path, a deps.json path) in another host's directory isn't used.
		[Theory]
		[InlineData("/net/host/x/y.dll", null, true)]
		[InlineData("/NET/host/x", null, true)]
		[InlineData("/Network/Servers/host/x", null, true)]
		[InlineData("/net/host", null, true)]
		[InlineData("/net", null, false)]
		[InlineData("/network2/x", null, false)]
		[InlineData("/home/net/host/x", null, false)]
		[InlineData("/net/host/x/y.dll", "/net/host/app", false)]
		[InlineData("/net/host/x/y.dll", "/net/host2/app", true)]
		[InlineData("/net/host/x/y.dll", "/home/app", true)]
		public void APathInAnotherHostsAutomountDirectoryIsNotUsed(string path, string? appDir, bool expected) {
			if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
				expected = false;
			Assert.Equal(expected, dnlib.DotNet.DotNetHost.HostEnvironment.IsOtherAutomountPath(path, new[] { appDir }));
		}

		// A probe path or a deps.json path ("../../../net/host/x.dll", it's not checked without probe paths) in /net
		[Fact]
		public void AnAppDoesNotUseFilesInANetAutomountDirectory() {
			Assert.SkipWhen(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "Linux and macOS");
			AddNetCoreApp("8.0.1");
			var up = string.Concat(Enumerable.Repeat("../", Path.GetFullPath(AppDir).Count(c => c == '/')));
			// A RID-specific asset's relative path is used (other assets: only the file name in the app's directory)
			WriteAppDeps(@"""Pkg/2.0.0"": { ""runtimeTargets"": { " + Json(up + "net/host/Pkg.dll") + @": { ""rid"": ""linux"", ""assetType"": ""runtime"" } } }", @"""Pkg/2.0.0"": { ""type"": ""package"", ""serviceable"": false, ""sha512"": """" }");
			var app = WriteRuntimeConfig("{\"runtimeOptions\": {\"framework\": {\"name\": " + Json(NetCoreApp) + ", \"version\": \"8.0.0\"}, " +
				"\"additionalProbingPaths\": [\"/net/host/probe\", " + Json(up + "net/host/probe") + "]}}");
			Assert.DoesNotContain(RelTpa(Create(app)), a => a.IndexOf("Pkg.dll", StringComparison.Ordinal) >= 0);
			Assert.Null(Create(app).Resolve(new AssemblyRefUser("Pkg"), null));
		}

		// A file that a resolver finds is a link to a pipe (eg. a hostile System.Foo.dll -> /dev/stdin while stdin is a
		// pipe, /proc/self/fd/0 is "pipe:[123]"): the link can't be resolved, it isn't read (reading blocks)
		[Fact]
		public void ALinkToAPipeIsNotRead() {
			using var pipe = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
			var target = "/proc/self/fd/" + pipe.ClientSafePipeHandle.DangerousGetHandle().ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
			Assert.SkipUnless(File.Exists(target), "Linux /proc is needed");
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			var link = Path.Combine(AppDir, "Foo.dll");
			Assert.True(Fifo.TryCreateSymbolicLink(link, target));
			Assert.True(Fifo.TryCreateSymbolicLink(Path.Combine(AppDir, "App.deps.json"), target));
			Assert.False(dnlib.IO.RegularFile.HasData(link));
			Assert.True(Fifo.RunWithTimeout(() => {
				var r = Create(app);
				return r.Resolve(new AssemblyRefUser("Foo"), null);
			}, out var asm));
			Assert.Null(asm);
			// The .NET Framework resolver (a search path)
			Assert.True(Fifo.RunWithTimeout(() => {
				var r = new AssemblyResolver { FindExactMatch = true };
				r.PreSearchPaths.Add(AppDir);
				return r.Resolve(new AssemblyRefUser("Foo"), null);
			}, out var asm2));
			Assert.Null(asm2);
		}

		// The OS architecture (all builds, .NET Framework/Mono get it with RuntimeInformation or IsWow64Process2)
		[Fact]
		public void TheOSArchitectureIsTheMachines() {
			string expected;
			if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
				var env = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE");
				expected = env == "ARM64" ? "arm64" : env == "x86" ? "x86" : "x64";
			}
			else {
				string machine;
				using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("uname", "-m") { UseShellExecute = false, RedirectStandardOutput = true })!) {
					machine = process.StandardOutput.ReadToEnd().Trim();
					process.WaitForExit();
				}
				expected = machine is "x86_64" or "amd64" ? "x64" : machine is "aarch64" or "arm64" ? "arm64" : machine;
			}
			Assert.Equal(expected, dnlib.DotNet.DotNetHost.HostEnvironment.GetOSArchitecture(null));
		}

		// An app host (app.exe, or app on Linux and macOS) is a native file: the app's architecture is App.dll's
		[Fact]
		public void TheArchitectureOfAnAppHostIsItsAssemblys() {
			AddNetCoreApp("8.0.1");
			Directory.CreateDirectory(AppDir);
			File.WriteAllBytes(Path.Combine(AppDir, "App.dll"), CSharpCompiler.Compile("public class C { }", new CSharpCompilerOptions { AssemblyName = "App", Platform = Microsoft.CodeAnalysis.Platform.X86 }).Image);
			WriteFrameworkDependentApp();
			var apphost = Path.Combine(AppDir, "App");
			File.WriteAllText(apphost, "not a .NET file");
			Assert.EndsWith("-x86", Create(Path.Combine(AppDir, "App.dll"), Options(rid: null)).RuntimeIdentifier, StringComparison.Ordinal);
			Assert.EndsWith("-x86", Create(apphost, Options(rid: null)).RuntimeIdentifier, StringComparison.Ordinal);
		}

		// The host uses the C string: a name with \u0000 ends there
		[Fact]
		public void AJsonStringEndsAtANulChar() {
			AddNetCoreApp("8.0.1");
			var app = WriteRuntimeConfig("{\"runtimeOptions\": {\"framework\": {\"name\": \"Microsoft.NETCore.App\\u0000junk\", \"version\": \"8.0.0\"}}}");
			Assert.Equal("Microsoft.NETCore.App 8.0.1", Fx(Create(app)));
		}

		// null, true and false are empty objects in the host
		[Theory]
		[InlineData("null")]
		[InlineData("true")]
		[InlineData("false")]
		public void NullTrueAndFalseAreEmptyObjectsInADepsJsonFile(string value) {
			AddNetCoreApp("8.0.1");
			WriteAppDeps("\"Empty/1.0.0\": " + value + ", \"Empty2/1.0.0\": { \"runtime\": " + value + ", \"runtimeTargets\": " + value + " }, " +
				"\"Lib/1.0.0\": { \"runtime\": { \"lib/net8.0/Lib.dll\": " + value + " } }",
				"\"Lib/1.0.0\": { \"type\": \"package\", \"serviceable\": true, \"sha512\": \"\" }");
			WriteAssembly(Path.Combine(AppDir, "Lib.dll"), "Lib", "1.0.0.0");
			Assert.Contains("app/Lib.dll", RelTpa(Create(WriteFrameworkDependentApp())));
		}

		// The host's get_directory("x.dll") is "x.dll/": the resource asset is <base>/x.dll/x.dll, its root is <base>
		[Fact]
		public void AResourceAssetWithoutACultureDirectoryIsLikeTheHosts() {
			AddNetCoreApp("8.0.1");
			WriteAppDeps("\"Lib/1.0.0\": { \"resources\": { \"Lib.resources.dll\": { \"locale\": \"de\" } } }", "\"Lib/1.0.0\": { \"type\": \"package\", \"serviceable\": true, \"sha512\": \"\" }");
			var r = Create(WriteFrameworkDependentApp());
			Assert.Equal(new[] { Path.GetFullPath(AppDir) }, r.ResourceDirectories);
		}

		// The same directory is used once, and at most 64 directories are used (a hostile file can have 1M)
		[Fact]
		public void AdditionalProbingPathsAreUniqueAndLimited() {
			AddFramework(NetCoreApp, "8.0.1", [("System.Runtime", "8.0.0.0")]);
			var dirs = Enumerable.Range(0, 70).Select(i => Path.Combine(temp.Path, "probe" + i)).ToArray();
			foreach (var dir in dirs)
				Directory.CreateDirectory(dir);
			WriteAssembly(Path.Combine(dirs[1], "a", "1.0.0", "A.dll"), "A", "1.0.0.0");
			WriteAssembly(Path.Combine(dirs[69], "b", "1.0.0", "B.dll"), "B", "1.0.0.0");
			WriteAppDeps(@"""A/1.0.0"": { ""runtime"": { ""A.dll"": {} } }, ""B/1.0.0"": { ""runtime"": { ""B.dll"": {} } }",
				@"""A/1.0.0"": { ""type"": ""package"", ""serviceable"": false, ""sha512"": """", ""path"": ""a/1.0.0"" },
				  ""B/1.0.0"": { ""type"": ""package"", ""serviceable"": false, ""sha512"": """", ""path"": ""b/1.0.0"" }");
			var paths = Enumerable.Repeat(dirs[0], 1000).Concat(Enumerable.Repeat(dirs[0] + Path.DirectorySeparatorChar, 10)).Concat(dirs.Skip(1));
			var app = WriteRuntimeConfig("{\"runtimeOptions\": {\"framework\": {\"name\": " + Json(NetCoreApp) + ", \"version\": \"8.0.0\"}, " +
				"\"additionalProbingPaths\": [" + string.Join(",", paths.Select(Json)) + "]}}");
			var tpa = RelTpa(Create(app)).ToArray();
			Assert.Contains("probe1/a/1.0.0/A.dll", tpa);
			// The 70th directory
			Assert.DoesNotContain("probe69/b/1.0.0/B.dll", tpa);
		}

		// The host lowercases the library type per char_t: a UTF-16 char on Windows (the Kelvin sign is 'k'), a UTF-8
		// byte on Linux/macOS ("runtimepac\u212A" isn't a runtime pack there: its asset isn't at its relative path)
		[Fact]
		public void TheLibraryTypeIsLowercasedLikeTheHostDoes() {
			AddNetCoreApp("8.0.1");
			WriteAssembly(Path.Combine(AppDir, "rt", "Pkg.dll"), "Pkg", "2.0.0.0");
			WriteAppDeps(@"""Pkg/2.0.0"": { ""runtime"": { ""rt/Pkg.dll"": {} } }", "\"Pkg/2.0.0\": { \"type\": \"RUNTIMEPAC\u212A\", \"serviceable\": false, \"sha512\": \"\" }");
			var app = WriteFrameworkDependentApp();
			Assert.Equal(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), RelTpa(Create(app)).Contains("app/rt/Pkg.dll"));
		}

		// Each path is checked on disk, also a missing one: at most 64 paths are checked (900k missing paths took seconds)
		[Fact]
		public void AtMost64AdditionalProbingPathsAreChecked() {
			AddFramework(NetCoreApp, "8.0.1", [("System.Runtime", "8.0.0.0")]);
			var probe = Path.Combine(temp.Path, "probe");
			WriteAssembly(Path.Combine(probe, "a", "1.0.0", "A.dll"), "A", "1.0.0.0");
			WriteAppDeps(@"""A/1.0.0"": { ""runtime"": { ""A.dll"": {} } }", @"""A/1.0.0"": { ""type"": ""package"", ""serviceable"": false, ""sha512"": """", ""path"": ""a/1.0.0"" }");
			foreach (int missing in new[] { 63, 64 }) {
				var paths = Enumerable.Range(0, missing).Select(i => Path.Combine(temp.Path, "missing" + i)).Concat(new[] { probe });
				var app = WriteRuntimeConfig("{\"runtimeOptions\": {\"framework\": {\"name\": " + Json(NetCoreApp) + ", \"version\": \"8.0.0\"}, " +
					"\"additionalProbingPaths\": [" + string.Join(",", paths.Select(Json)) + "]}}");
				Assert.Equal(missing < 64, RelTpa(Create(app)).Contains("probe/a/1.0.0/A.dll"));
			}
		}

		// The runtime uses its CoreLib for any reference with its name (AssemblySpec::IsCoreLib()): any version or
		// culture, also System.Private.CoreLib.dll and a name followed by a comma
		[Theory]
		[InlineData("System.Private.CoreLib", "99.0.0.0", "", true)]
		[InlineData("System.Private.CoreLib", "8.0.0.0", "de", true)]
		[InlineData("system.private.corelib", "1.0.0.0", "fr-FR", true)]
		[InlineData("SYSTEM.PRIVATE.CORELIB.DLL", "99.0.0.0", "", true)]
		[InlineData("Syst\u0435m.Private.CoreLib", "8.0.0.0", "", false)]
		[InlineData("Sy\u017Ftem.Private.CoreLib.dll", "99.0.0.0", "", true)]
		[InlineData("System.Pr\u0131vate.CoreLib.dll", "99.0.0.0", "", true)]
		[InlineData("System.Private.CoreLib,x", "99.0.0.0", "", true)]
		[InlineData("System.Private.CoreLib\0x", "99.0.0.0", "", true)]
		[InlineData("System.Private.CoreLibX", "8.0.0.0", "", false)]
		[InlineData("System.Private.CoreLib.resources", "8.0.0.0", "de", false)]
		public void ACoreLibReferenceMatchesByName(string name, string version, string culture, bool found) {
			AddNetCoreApp("8.0.1");
			var r = Create(WriteFrameworkDependentApp());
			var asm = r.Resolve(new AssemblyRefUser(name, new Version(version), null, culture), null);
			Assert.Equal(found, asm is not null);
			if (asm is not null)
				Assert.Equal("System.Private.CoreLib", asm.Name);
		}

		// The runtime's binder compares names with each char's invariant uppercase: U+0131 (dotless i) is I and U+017F
		// (long s) is S (StringComparer.OrdinalIgnoreCase doesn't)
		[Fact]
		public void NamesAreComparedLikeTheRuntimesBinder() {
			AddNetCoreApp("8.0.1");
			var r = Create(WriteFrameworkDependentApp());
			Assert.Equal("System.Runtime", r.Resolve(new AssemblyRefUser("Sy\u017Ftem.Runtime", new Version(8, 0, 0, 0)), null)?.Name);
			Assert.Equal("System.Runtime", r.Resolve(new AssemblyRefUser("SYSTEM.RUNT\u0131ME", new Version(8, 0, 0, 0)), null)?.Name);
			Assert.Null(r.Resolve(new AssemblyRefUser("Syst\u0435m.Runtime", new Version(8, 0, 0, 0)), null));
		}

		// Like AssemblyResolver, an assembly that wasn't found isn't searched again
		[Fact]
		public void AnAssemblyThatWasNotFoundIsNotSearchedAgain() {
			AddNetCoreApp("8.0.1");
			var r = Create(WriteFrameworkDependentApp());
			var pre = Path.Combine(temp.Path, "pre");
			Directory.CreateDirectory(pre);
			r.PreSearchPaths.Add(pre);
			Assert.Null(r.Resolve(new AssemblyRefUser("Later"), null));
			WriteAssembly(Path.Combine(pre, "Later.dll"), "Later", "1.0.0.0");
			Assert.Null(r.Resolve(new AssemblyRefUser("Later"), null));
			r.Clear();
			Assert.NotNull(r.Resolve(new AssemblyRefUser("Later"), null));

			Assert.Null(r.Resolve(new AssemblyRefUser("Cached"), null));
			var asm = new AssemblyDefUser("Cached", new Version(1, 0, 0, 0));
			asm.Modules.Add(new ModuleDefUser("Cached.dll"));
			Assert.True(r.AddToCache(asm));
			Assert.Same(asm, r.Resolve(new AssemblyRefUser("Cached"), null));

			// Fixed in this commit: it wasn't searched again if a search path was added
			var post = Path.Combine(temp.Path, "post");
			WriteAssembly(Path.Combine(post, "InPostPath.dll"), "InPostPath", "1.0.0.0");
			Assert.Null(r.Resolve(new AssemblyRefUser("InPostPath"), null));
			r.PostSearchPaths.Add(post);
			Assert.NotNull(r.Resolve(new AssemblyRefUser("InPostPath"), null));

			// An added assembly: only its satellite assemblies are searched again (they can be in its directory)
			var plugins = Path.Combine(temp.Path, "plugins");
			WriteAssembly(Path.Combine(plugins, "Plugin.dll"), "Plugin", "1.0.0.0");
			WriteAssembly(Path.Combine(plugins, "fr", "Plugin.resources.dll"), "Plugin.resources", "1.0.0.0", "fr");
			var satellite = new AssemblyRefUser("Plugin.resources", new Version(1, 0, 0, 0), null, "fr");
			Assert.Null(r.Resolve(satellite, null));
			Assert.Null(r.Resolve(new AssemblyRefUser("Later2"), null));
			WriteAssembly(Path.Combine(post, "Later2.dll"), "Later2", "1.0.0.0");
			Assert.True(r.AddToCache(ModuleDefMD.Load(Path.Combine(plugins, "Plugin.dll"), r.DefaultModuleContext)));
			Assert.NotNull(r.Resolve(satellite, null));
			Assert.Null(r.Resolve(new AssemblyRefUser("Later2"), null));
		}

		[Theory]
		[InlineData(@"C:\nuget", true)]
		[InlineData("z:/nuget", true)]
		[InlineData(@"\\server\share", false)]
		[InlineData("//server/share", false)]
		[InlineData(@"\\?\UNC\server\share", false)]
		[InlineData(@"\??\UNC\server\share", false)]
		[InlineData(@"\\.\pipe\x", false)]
		[InlineData(@"\\?\C:\nuget", false)]
		[InlineData(@"\nuget", false)]
		[InlineData("C:nuget", false)]
		[InlineData("1:\\nuget", false)]
		[InlineData("/home/x/.nuget", false)]
		public void OnlyADrivePathIsAProbePathOnWindows(string path, bool expected) =>
			Assert.Equal(expected, PathUtils.IsDrivePath(path));

		// A hostile runtimeconfig.json could make Windows connect to a server (and send the user's NTLM hash)
		[Fact]
		public void ANetworkProbePathIsNotUsedOnWindows() {
			Assert.SkipUnless(Path.DirectorySeparatorChar == '\\', "Only Windows has network paths");
			AddNetCoreApp("8.0.1");
			var share = @"\\localhost\" + Path.GetPathRoot(temp.Path)!.Substring(0, 1) + "$" + temp.Path.Substring(2);
			WriteAssembly(Path.Combine(temp.Path, "pkg", "1.0.0", "P.dll"), "P", "1.0.0.0");
			WriteAppDeps(@"""P/1.0.0"": { ""runtime"": { ""P.dll"": {} } }", @"""P/1.0.0"": { ""type"": ""package"", ""serviceable"": false, ""sha512"": """", ""path"": ""pkg/1.0.0"" }");
			var app = WriteRuntimeConfig("{\"runtimeOptions\": {\"framework\": {\"name\": " + Json(NetCoreApp) + ", \"version\": \"8.0.0\"}, " +
				"\"additionalProbingPaths\": [" + Json(share) + ", " + Json(share.Replace('\\', '/')) + ", " + Json(@"\??\UNC" + share.Substring(1)) + "]}}");
			var paths = Create(app).AssemblyPaths;
			Assert.DoesNotContain(paths, a => a.StartsWith(@"\\", StringComparison.Ordinal) || a.StartsWith("//", StringComparison.Ordinal));
			Assert.DoesNotContain(Path.Combine(temp.Path, "pkg", "1.0.0", "P.dll"), paths);
			// There are no probe paths: like the host, the app's file isn't checked on disk (it doesn't exist)
			Assert.Contains(Path.Combine(AppDir, "P.dll"), paths);
		}

#if NETCOREAPP
		// A directory that can't be listed is cached (each lookup threw and caught an exception), a file in it is
		// checked with File.Exists()
		[Fact]
		[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
		public void ADirectoryThatCantBeListedIsCached() {
			Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix permissions");
			var dir = Path.Combine(temp.Path, "probe");
			var noRead = Path.Combine(dir, "noread");
			WriteText(Path.Combine(noRead, "x.dll"), "");
			Directory.CreateDirectory(Path.Combine(dir, "none"));
			File.SetUnixFileMode(noRead, UnixFileMode.UserExecute | UnixFileMode.UserWrite);
			File.SetUnixFileMode(Path.Combine(dir, "none"), UnixFileMode.None);
			try {
				Assert.SkipWhen(Directory.Exists(Path.Combine(dir, "none", ".")) && TryList(Path.Combine(dir, "none")), "Permissions aren't checked (root)");
				var cache = new dnlib.DotNet.DotNetHost.FileExistenceCache();
				cache.AddRoot(dir);
				for (int i = 0; i < 3; i++) {
					// Not readable but searchable: the file is found
					Assert.True(cache.FileExists(Path.Combine(noRead, "x.dll")));
					Assert.False(cache.FileExists(Path.Combine(noRead, "y.dll")));
					Assert.False(cache.FileExists(Path.Combine(noRead, "sub", "y.dll")));
					Assert.False(cache.FileExists(Path.Combine(dir, "none", "x.dll")));
				}
			}
			finally {
				File.SetUnixFileMode(noRead, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
				File.SetUnixFileMode(Path.Combine(dir, "none"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			}
		}

		// A resource root that can't be listed (no read permission) is checked for each culture, in the roots' order
		[Fact]
		[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
		public void ASatelliteAssemblyIsFoundInARootThatCantBeListed() {
			Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix permissions");
			AddNetCoreApp("8.0.1");
			var assets = string.Join(", ", Enumerable.Range(0, 4).Select(i =>
				Json("lib/net8.0/de/R" + i + ".resources.dll") + ": { \"locale\": \"de\", \"localPath\": " + Json("r" + i + "/de/R" + i + ".resources.dll") + " }"));
			WriteAppDeps(@"""Lib/1.0.0"": { ""resources"": { " + assets + " } }", @"""Lib/1.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }");
			// r0 has no de/, r1 and r3 can't be listed, r2 can
			WriteAssembly(Path.Combine(AppDir, "r0", "fr", "Lib.resources.dll"), "Lib.resources", "1.0.0.0", "fr");
			WriteAssembly(Path.Combine(AppDir, "r1", "de", "Lib.resources.dll"), "Lib.resources", "1.0.0.0", "de");
			WriteAssembly(Path.Combine(AppDir, "r2", "de", "Lib.resources.dll"), "Lib.resources", "2.0.0.0", "de");
			WriteAssembly(Path.Combine(AppDir, "r2", "de", "Two.resources.dll"), "Two.resources", "1.0.0.0", "de");
			WriteAssembly(Path.Combine(AppDir, "r3", "de", "Lib.resources.dll"), "Lib.resources", "3.0.0.0", "de");
			WriteAssembly(Path.Combine(AppDir, "r3", "it", "Three.resources.dll"), "Three.resources", "1.0.0.0", "it");
			var app = WriteFrameworkDependentApp();
			var noList = new[] { Path.Combine(AppDir, "r1"), Path.Combine(AppDir, "r3") };
			foreach (var dir in noList)
				File.SetUnixFileMode(dir, UnixFileMode.UserExecute | UnixFileMode.UserWrite);
			try {
				Assert.SkipWhen(TryList(noList[0]), "Permissions aren't checked (root)");
				var r = Create(app);
				Assert.Equal(4, r.ResourceDirectories.Count);
				string? Find(string name, string version, string culture) =>
					r.Resolve(new AssemblyRefUser(name + ".resources", new Version(version), null, culture), null)?.ManifestModule?.Location;
				// The first root with a new enough version
				Assert.Equal(Path.GetFullPath(Path.Combine(AppDir, "r3", "de", "Lib.resources.dll")), Find("Lib", "3.0.0.0", "de"));
				Assert.Equal(Path.GetFullPath(Path.Combine(AppDir, "r2", "de", "Two.resources.dll")), Find("Two", "1.0.0.0", "de"));
				// No listed root has it/
				Assert.Equal(Path.GetFullPath(Path.Combine(AppDir, "r3", "it", "Three.resources.dll")), Find("Three", "1.0.0.0", "it"));
				Assert.Null(Find("Missing", "1.0.0.0", "de"));
				Assert.Equal(Path.GetFullPath(Path.Combine(AppDir, "r1", "de", "Lib.resources.dll")), Create(app).Resolve(new AssemblyRefUser("Lib.resources", new Version(1, 0, 0, 0), null, "de"), null)?.ManifestModule?.Location);
			}
			finally {
				foreach (var dir in noList)
					File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			}
		}

		static bool TryList(string dir) {
			try {
				Directory.GetFileSystemEntries(dir);
				return true;
			}
			catch (UnauthorizedAccessException) {
				return false;
			}
		}
#endif

		// A FIFO (named pipe, eg. from an extracted tar file) blocks the open until another process writes to it: a
		// runtimeconfig.json, runtimeconfig.dev.json, deps.json or assembly that's a FIFO isn't read
		[Theory]
		[InlineData("App.runtimeconfig.json")]
		[InlineData("App.runtimeconfig.dev.json")]
		[InlineData("App.deps.json")]
		[InlineData("Foo.dll")]
		public void AFifoIsNotRead(string fileName) {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			// The app's directory is listed (there's no deps.json): Foo.dll is on the list
			var fifo = Path.Combine(AppDir, fileName);
			File.Delete(fifo);
			Assert.SkipUnless(Fifo.TryCreate(fifo), "mkfifo is needed (Windows has no FIFOs)");

			Assert.True(Fifo.RunWithTimeout(() => {
				var r = Create(app);
				var factoryResolver = AssemblyResolverFactory.Create(app, new AssemblyResolverFactoryOptions { DotNetOptions = Options() });
				return (Fx(r), r.Resolve(new AssemblyRefUser("Foo"), null), factoryResolver.Resolve(new AssemblyRefUser("Foo"), null));
			}, out var result), "Reading a FIFO blocked");
			var (fx, foo, viaFactory) = result;
			if (fileName != "App.runtimeconfig.json")
				Assert.Equal(NetCoreApp + " 8.0.1", fx);
			Assert.Null(foo);
			Assert.Null(viaFactory);
			Assert.Null(dnlib.DotNet.DotNetHost.JsonReader.TryReadFile(fifo));
		}

		// The runtime's TPA map uses the file name of the path, not the asset's name (eg. a localPath)
		[Fact]
		public void TheNameOfAnAssemblyIsItsFileName() {
			AddNetCoreApp("8.0.1");
			WriteAssembly(Path.Combine(AppDir, "Other.dll"), "Other", "1.0.0.0");
			WriteAppDeps(@"""Lib/1.0.0"": { ""runtime"": { ""lib/net8.0/Lib.dll"": { ""localPath"": ""Other.dll"" } } }",
				@"""Lib/1.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }");
			var r = Create(WriteFrameworkDependentApp());
			Assert.Contains("app/Other.dll", RelTpa(r));
			Assert.Null(r.Resolve(new AssemblyRefUser("Lib"), null));
			Assert.NotNull(r.Resolve(new AssemblyRefUser("Other"), null));
		}

		// An SDK-built library has a deps.json: its assemblies first, then (it's a guess) all assemblies in its directory
		[Fact]
		public void ALibraryWithADepsJsonFileAlsoUsesTheAssembliesInItsDirectory() {
			AddNetCoreApp("8.0.1");
			var lib = WriteNet8Library("Lib");
			WriteAssembly(Path.Combine(AppDir, "Other.dll"), "Other", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "sub", "Pkg.dll"), "Pkg", "2.0.0.0");
			WriteAppDeps(@"""Pkg/2.0.0"": { ""runtime"": { ""lib/net8.0/Pkg.dll"": { ""localPath"": ""sub/Pkg.dll"" } } }",
				@"""Pkg/2.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }", appName: "Lib");
			var r = Create(lib);
			Assert.True(r.IsTargetFrameworkGuess);
			var tpa = RelTpa(r).ToArray();
			Assert.Contains("app/Lib.dll", tpa);
			Assert.Contains("app/sub/Pkg.dll", tpa);
			Assert.Contains("app/Other.dll", tpa);
			Assert.Equal(new[] { Path.GetFullPath(AppDir) }, r.ResourceDirectories);
		}

		[Fact]
		public void ArgumentsMustNotBeNull() {
			Assert.Throws<ArgumentNullException>(() => new DotNetAssemblyResolver((string)null!));
			Assert.Throws<ArgumentNullException>(() => new DotNetAssemblyResolver((ModuleDef)null!));
		}
	}
}
