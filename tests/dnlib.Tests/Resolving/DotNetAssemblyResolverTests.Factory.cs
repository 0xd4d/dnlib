// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using dnlib.DotNet;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// <see cref="AssemblyResolverFactory"/>: an assembly in a .NET app's directory resolves like the app, else its
	/// target framework decides
	/// </summary>
	public sealed partial class DotNetAssemblyResolverTests {
		[Fact]
		public void TheFactoryCreatesTheResolverOfTheAppOfAnAssemblyInItsDirectory() {
			AddNetCoreApp("8.0.1");
			WriteAppDeps(@"""Lib/1.0.0"": { ""runtime"": { ""lib/net8.0/Lib.dll"": {} }, ""resources"": { ""lib/net8.0/de/Lib.resources.dll"": { ""locale"": ""de"" } } }",
				@"""Lib/1.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }");
			var app = WriteFrameworkDependentApp();
			WriteAssembly(Path.Combine(AppDir, "Lib.dll"), "Lib", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "de", "Lib.resources.dll"), "Lib.resources", "1.0.0.0", "de");
			var options = new AssemblyResolverFactoryOptions { DotNetOptions = Options() };

			Assert.Equal(Path.GetFullPath(app), AssemblyResolverFactory.FindApp(Path.Combine(AppDir, "Lib.dll")));
			Assert.Equal(Path.GetFullPath(app), AssemblyResolverFactory.FindApp(Path.Combine(AppDir, "de", "Lib.resources.dll")));
			Assert.Equal(Path.GetFullPath(app), AssemblyResolverFactory.FindApp(app));
			var r = Assert.IsType<DotNetAssemblyResolver>(AssemblyResolverFactory.Create(Path.Combine(AppDir, "Lib.dll"), options));
			Assert.False(r.IsTargetFrameworkGuess);
			Assert.Equal("Microsoft.NETCore.App 8.0.1", Fx(r));

			var ctx = AssemblyResolverFactory.Create(Path.Combine(AppDir, "Lib.dll"), options).DefaultModuleContext!;
			var r2 = Assert.IsType<DotNetAssemblyResolver>(ctx.AssemblyResolver);
			Assert.Same(ctx, r2.DefaultModuleContext);
			Assert.Same(ctx, r2.Resolve(new AssemblyRefUser("System.Runtime"), null)?.ManifestModule?.Context);
		}

		// An app host has the app's path (UTF-8, relative to its directory) in a buffer that nothing marks. The SDK writes
		// <name>.dll, a tool can change it: dnSpy's app hosts are in the parent directory of their apps (bin\dnSpy.dll).
		static void WriteAppHost(string path, params string[] strings) {
			var data = new System.Collections.Generic.List<byte> { (byte)'M', (byte)'Z' };
			data.AddRange(new byte[100]);
			foreach (var s in strings) {
				data.AddRange(System.Text.Encoding.UTF8.GetBytes(s));
				data.AddRange(new byte[20]);
			}
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllBytes(path, [.. data]);
		}

		[Theory]
		[InlineData("App.exe", "app\\App.dll")]
		// A renamed app host (a Linux/macOS app host has no extension, "App" would be the directory "app" on Windows)
		[InlineData("Other.exe", "app\\App.dll")]
		[InlineData("Run", "app/App.dll")]
		public void AnAppHostInAnotherDirectoryIsItsAppsAppHost(string appHostName, string embeddedPath) {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			var appHost = Path.Combine(temp.Path, appHostName);
			// The imported DLLs are other strings that end with .dll, KERNEL32.dll exists but isn't an app
			WriteAppHost(appHost, "KERNEL32.dll", "hostfxr.dll", embeddedPath, "USER32.dll");
			WriteAssembly(Path.Combine(temp.Path, "KERNEL32.dll"), "KERNEL32", "1.0.0.0");
			var options = new AssemblyResolverFactoryOptions { DotNetOptions = Options() };

			Assert.Equal(Path.GetFullPath(app), AssemblyResolverFactory.FindApp(appHost));
			foreach (var r in new[] { AssemblyResolverFactory.Create(appHost, options), AssemblyResolverFactory.CreateForApp(appHost, options), Create(appHost) }) {
				var resolver = Assert.IsType<DotNetAssemblyResolver>(r);
				Assert.False(resolver.IsTargetFrameworkGuess);
				Assert.Equal(Path.GetFullPath(AppDir), resolver.AppDirectory);
				Assert.Equal("Microsoft.NETCore.App 8.0.1", Fx(resolver));
			}
		}

		// The SDK's .NET search options (AppHostDotNetSearch=AppRelative, AppHostRelativeDotNet): flags, NUL, the path,
		// NULs to the end of the 512-byte buffer. null: the unpatched placeholder.
		static byte[] GetDotNetSearchBuffer(byte flags, string? relativeDotNet) {
			var buffer = new byte[512];
			if (relativeDotNet is null) {
				var placeholder = System.Text.Encoding.ASCII.GetBytes("\0\019ff3e9c3602ae8e841925bb461a0adb064a1f1903667a5e0d87e8f608f425ac");
				Array.Copy(placeholder, buffer, placeholder.Length);
			}
			else {
				buffer[0] = flags;
				var path = System.Text.Encoding.UTF8.GetBytes(relativeDotNet);
				Array.Copy(path, 0, buffer, 2, path.Length);
			}
			return buffer;
		}

		static void WriteAppHostWithDotNetSearch(string path, byte[] searchBuffer, string appPath) {
			var data = new System.Collections.Generic.List<byte> { (byte)'M', (byte)'Z' };
			// Code before the buffer: other bytes like the flags
			data.AddRange(new byte[] { 0x01, 0x02, 0x00, 0x41, 0x06, 0x00, 0x2E, 0x2E, 0x00, 0x01 });
			data.AddRange(new byte[30]);
			data.AddRange(searchBuffer);
			data.AddRange(System.Text.Encoding.UTF8.GetBytes(appPath));
			data.AddRange(new byte[1024]);
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllBytes(path, [.. data]);
		}

		// An app that ships its .NET: the app host's app-relative .NET directory (.NET 9+) is used (it must have a
		// "shared" directory), not DOTNET_ROOT or the global location
		[Theory]
		[InlineData("App.exe", 0x02, "../dotnet", true)]
		[InlineData("App", 0x06, "../dotnet", true)]
		[InlineData("App.exe", 0x0E, "..\\dotnet", true)]
		[InlineData("App.exe", 0x02, "../dotnet/", true)]
		// Given app host in another directory: the app's directory is the base (the host's app_root), not the app host's
		[InlineData("bin/../Run.exe", 0x02, "../dotnet", true)]
		[InlineData("bin/Run.exe", 0x02, "dotnet", false)]
		// Not patched, no app-relative flag, a directory without "shared", rooted, invalid flags
		[InlineData("App.exe", 0x02, null, false)]
		[InlineData("App.exe", 0x04, "../dotnet", false)]
		[InlineData("App.exe", 0x02, "../app", false)]
		[InlineData("App.exe", 0x02, "/dotnet", false)]
		[InlineData("App.exe", 0x12, "../dotnet", false)]
		[InlineData("App.exe", 0x02, "../dot:net", false)]
		public void AnAppHostsAppRelativeDotNetIsUsed(string appHostName, byte flags, string? relativeDotNet, bool isUsed) {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			string appHost;
			if (appHostName.StartsWith("bin/", StringComparison.Ordinal)) {
				appHost = Path.Combine(temp.Path, "Run.exe");
				WriteAppHostWithDotNetSearch(appHost, GetDotNetSearchBuffer(flags, relativeDotNet), "app/App.dll\0");
			}
			else {
				appHost = Path.Combine(AppDir, appHostName);
				WriteAppHostWithDotNetSearch(appHost, GetDotNetSearchBuffer(flags, relativeDotNet), "App.dll\0");
			}
			if (relativeDotNet == "/dotnet")
				Assert.False(Directory.Exists("/dotnet/shared"));
			// Like the host: a '\' is part of a name on Linux and macOS
			if (relativeDotNet is not null && relativeDotNet.IndexOf('\\') >= 0 && !RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
				isUsed = false;
			var options = Options();
			options.DotNetRoot = null;
			foreach (var path in new[] { app, appHost }) {
				if (path == app && appHostName.StartsWith("bin/", StringComparison.Ordinal))
					continue;
				var r = Create(path, options);
				Assert.Equal(Path.GetFullPath(app), r.AppPath);
				var root = Path.GetFullPath(Root);
				if (isUsed) {
					Assert.Equal(root, r.DotNetRoot?.TrimEnd(Path.DirectorySeparatorChar));
					Assert.Equal("8.0.1", Assert.Single(r.Frameworks).Version);
				}
				else
					Assert.NotEqual(root, r.DotNetRoot?.TrimEnd(Path.DirectorySeparatorChar));
			}
		}

		// Windows: an app on a network share can have its .NET on the same share (another share isn't used, it would
		// connect to the server)
		[Fact]
		public void AnAppOnANetworkShareCanUseItsAppRelativeDotNet() {
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "Windows network paths");
			AddNetCoreApp("8.0.1");
			WriteFrameworkDependentApp();
			var appHost = Path.Combine(AppDir, "App.exe");
			WriteAppHostWithDotNetSearch(appHost, GetDotNetSearchBuffer(0x02, "../dotnet"), "App.dll\0");
			var full = Path.GetFullPath(appHost);
			// The admin share of the drive (\\localhost\C$\...)
			var uncAppHost = @"\\localhost\" + full[0] + "$" + full.Substring(2);
			Assert.SkipUnless(File.Exists(uncAppHost), "No admin share");
			var options = Options();
			options.DotNetRoot = null;
			var r = Create(uncAppHost, options);
			Assert.Equal(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(uncAppHost)!, "..", "dotnet")), r.DotNetRoot?.TrimEnd(Path.DirectorySeparatorChar));
			Assert.Equal("8.0.1", Assert.Single(r.Frameworks).Version);
		}

		// The path is a relative path in the app host's directory: a hostile app host can't make dnlib read another
		// directory or a network path. Only a native executable is read.
		[Theory]
		[InlineData("MZ", "app/../app/App.dll")]
		[InlineData("MZ", "./app/App.dll")]
		[InlineData("MZ", "/app/App.dll")]
		[InlineData("MZ", "C:\\app\\App.dll")]
		[InlineData("MZ", "\\\\server\\share\\App.dll")]
		[InlineData("MZ", "app//App.dll")]
		[InlineData("PK", "app/App.dll")]
		public void AnAppHostPathOutsideItsDirectoryIsNotUsed(string magic, string embeddedPath) {
			AddNetCoreApp("8.0.1");
			WriteFrameworkDependentApp();
			var appHost = Path.Combine(temp.Path, "App.exe");
			WriteAppHost(appHost, embeddedPath);
			var bytes = File.ReadAllBytes(appHost);
			bytes[0] = (byte)magic[0];
			bytes[1] = (byte)magic[1];
			File.WriteAllBytes(appHost, bytes);
			Assert.Null(AssemblyResolverFactory.FindApp(appHost));
		}

		// The file next to an app with the app's name isn't an app host if it's too small or not a native executable, and
		// an executable (eg. a Linux ELF file) without the .NET search options has no app-relative .NET
		[Theory]
		[InlineData("short")]
		[InlineData("text")]
		[InlineData("elf")]
		public void AFileThatIsNotAPatchedAppHostHasNoAppRelativeDotNet(string kind) {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			var data = kind switch {
				"short" => [(byte)'M', (byte)'Z', 1, 2],
				"text" => System.Text.Encoding.ASCII.GetBytes(new string('x', 100)),
				_ => [0x7F, (byte)'E', (byte)'L', (byte)'F', .. Enumerable.Repeat((byte)'A', 600)],
			};
			File.WriteAllBytes(Path.Combine(AppDir, "App.exe"), data);
			var root = CreateRoot("other", "8.0.2");
			var options = Options();
			options.DotNetRoot = null;
			options.UseEnvironmentVariables = true;
			options.EnvironmentVariables = name => name == "DOTNET_ROOT" ? root : null;
			var r = Create(app, options);
			Assert.Equal(Path.GetFullPath(root), r.DotNetRoot);
			Assert.Equal("8.0.2", Assert.Single(r.Frameworks).Version);
		}

		// An app host string that's longer than the host's buffer isn't a path, and a file that ends with a '.' that isn't
		// ".dll" has no app path
		[Fact]
		public void AnAppHostStringLongerThanThePathBufferIsNotUsed() {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			var appHost = Path.Combine(temp.Path, "Other.exe");
			var data = new System.Collections.Generic.List<byte> { (byte)'M', (byte)'Z', 0 };
			data.AddRange(System.Text.Encoding.UTF8.GetBytes(new string('a', 1100) + "/app/App.dll"));
			data.AddRange(new byte[100]);
			File.WriteAllBytes(appHost, [.. data]);
			Assert.Null(AssemblyResolverFactory.FindApp(appHost));

			data.AddRange(System.Text.Encoding.UTF8.GetBytes("app/App.dll"));
			data.AddRange(new byte[100]);
			data.AddRange(System.Text.Encoding.UTF8.GetBytes("x.abcd"));
			File.WriteAllBytes(appHost, [.. data]);
			Assert.Equal(Path.GetFullPath(app), AssemblyResolverFactory.FindApp(appHost));
		}

		// Each string that ends with .dll counts, also one that isn't valid UTF-8 (a hostile app host with millions of them
		// took seconds): at most 64 are checked
		[Theory]
		[InlineData(10, true)]
		[InlineData(64, false)]
		public void AtMost64AppHostStringsAreChecked(int invalidStrings, bool found) {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			var appHost = Path.Combine(temp.Path, "Other.exe");
			var data = new System.Collections.Generic.List<byte> { (byte)'M', (byte)'Z', 0 };
			for (int i = 0; i < invalidStrings; i++)
				data.AddRange(new byte[] { 0xFF, (byte)'.', (byte)'d', (byte)'l', (byte)'l', 0 });
			data.AddRange(System.Text.Encoding.UTF8.GetBytes("app/App.dll"));
			data.AddRange(new byte[100]);
			File.WriteAllBytes(appHost, [.. data]);
			Assert.Equal(found ? Path.GetFullPath(app) : null, AssemblyResolverFactory.FindApp(appHost));
		}

		// Several apps in a directory (eg. dnSpy, dnSpy-x86 and dnSpy.Console): an assembly that the apps' deps.json
		// files don't decide is the app's whose name starts the assembly's name, else the app's with the shortest name
		[Theory]
		[InlineData("Ext.x.dll", "App")]
		[InlineData("App.Ext.x.dll", "App")]
		[InlineData("App.Console.Ext.dll", "App.Console")]
		[InlineData("App-x86.Ext.dll", "App-x86")]
		[InlineData("Lib.dll", "App")]
		[InlineData("Console.dll", "App.Console")]
		public void TheMainAppOfADirectoryIsPreferred(string fileName, string expected) {
			AddNetCoreApp("8.0.1");
			const string lib = @"""Lib/1.0.0"": { ""runtime"": { ""lib/net8.0/Lib.dll"": {} } }";
			const string libLibrary = @"""Lib/1.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }";
			const string console = @"""Console/1.0.0"": { ""runtime"": { ""lib/net8.0/Console.dll"": {} } }";
			const string consoleLibrary = @"""Console/1.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }";
			foreach (var name in new[] { "App-x86", "App.Console", "App" }) {
				WriteFrameworkDependentApp(appName: name);
				if (name == "App.Console")
					WriteAppDeps(lib + "," + console, libLibrary + "," + consoleLibrary, appName: name);
				else
					WriteAppDeps(lib, libLibrary, appName: name);
			}
			var file = Path.Combine(AppDir, fileName);
			WriteAssembly(file, Path.GetFileNameWithoutExtension(fileName), "1.0.0.0");
			Assert.Equal(Path.GetFullPath(Path.Combine(AppDir, expected + ".dll")), AssemblyResolverFactory.FindApp(file));
		}

		// Linux/macOS: the host follows a symbolic link to an app host or an app (eg. /usr/bin/app -> /opt/app/app)
		[Fact]
		public void ALinkToAnAppOrAnAppHostIsFollowed() {
			Assert.SkipWhen(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "Unix symbolic links");
			AddNetCoreApp("8.0.1");
			var app = Path.GetFullPath(WriteFrameworkDependentApp());
			var appHost = Path.Combine(AppDir, "App");
			WriteAppHost(appHost, "App.dll\0");
			var binDir = Path.Combine(temp.Path, "bin");
			Directory.CreateDirectory(binDir);
			var hostLink = Path.Combine(binDir, "app");
			var appLink = Path.Combine(binDir, "app.dll");
			var libLink = Path.Combine(binDir, "Lib.dll");
			WriteAssembly(Path.Combine(temp.Path, "lib", "Lib.dll"), "Lib", "1.0.0.0");
			Assert.True(Fifo.TryCreateSymbolicLink(hostLink, appHost));
			Assert.True(Fifo.TryCreateSymbolicLink(appLink, app));
			Assert.True(Fifo.TryCreateSymbolicLink(libLink, Path.Combine(temp.Path, "lib", "Lib.dll")));
			Assert.Equal(Path.GetFullPath(appHost), AssemblyResolverFactory.FindApp(hostLink));
			Assert.Equal(app, AssemblyResolverFactory.FindApp(appLink));
			// A link to a library isn't followed (the runtime uses the link's directory)
			Assert.Null(AssemblyResolverFactory.FindApp(libLink));
			foreach (var link in new[] { hostLink, appLink }) {
				var r = Create(link);
				Assert.Equal(app, r.AppPath);
				Assert.False(r.IsTargetFrameworkGuess);
				Assert.Equal("Microsoft.NETCore.App 8.0.1", Fx(r));
			}
		}

		// A hostile directory can have thousands of apps: the first 64 in name order are used (each app's deps.json is
		// parsed)
		[Fact]
		public void AtMost64AppsOfADirectoryAreUsed() {
			AddNetCoreApp("8.0.1");
			for (int i = 0; i <= 64; i++) {
				var name = "App" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
				WriteFrameworkDependentApp(appName: name);
				if (i == 64)
					WriteAppDeps(@"""Lib/1.0.0"": { ""runtime"": { ""lib/net8.0/Lib.dll"": {} } }", @"""Lib/1.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }", appName: name);
				else
					WriteAppDeps("", "", appName: name);
			}
			var file = Path.Combine(AppDir, "Lib.dll");
			WriteAssembly(file, "Lib", "1.0.0.0");
			Assert.Equal(Path.GetFullPath(Path.Combine(AppDir, "App00.dll")), AssemblyResolverFactory.FindApp(file));
		}

		// Two apps in a directory: the one whose deps.json has the assembly
		[Fact]
		public void TheAppWhoseDepsJsonFileHasTheAssemblyIsPreferred() {
			AddNetCoreApp("8.0.1");
			WriteFrameworkDependentApp(appName: "A");
			WriteAppDeps("", "", appName: "A");
			var b = WriteFrameworkDependentApp(appName: "B");
			WriteAppDeps(@"""Lib/1.0.0"": { ""runtime"": { ""lib/net8.0/Lib.dll"": {} } }", @"""Lib/1.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }", appName: "B");
			WriteAssembly(Path.Combine(AppDir, "Lib.dll"), "Lib", "1.0.0.0");
			WriteAssembly(Path.Combine(AppDir, "Other.dll"), "Other", "1.0.0.0");

			Assert.Equal(Path.GetFullPath(b), AssemblyResolverFactory.FindApp(Path.Combine(AppDir, "Lib.dll")));
			Assert.Equal(Path.GetFullPath(Path.Combine(AppDir, "A.dll")), AssemblyResolverFactory.FindApp(Path.Combine(AppDir, "Other.dll")));
			Assert.Null(AssemblyResolverFactory.FindApp(Path.Combine(temp.Path, "none", "x.dll")));
		}

		static void WriteLibrary(string path, string targetFramework, string name = "Lib") {
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllBytes(path, CSharpCompiler.Compile($"[assembly: System.Runtime.Versioning.TargetFramework(\"{targetFramework}\")] public class C {{ }}", new CSharpCompilerOptions { AssemblyName = name }).Image);
		}

		[Theory]
		[InlineData(".NETFramework,Version=v4.8", true, typeof(AssemblyResolver))]
		[InlineData(".NETCoreApp,Version=v8.0", true, typeof(DotNetAssemblyResolver))]
		[InlineData(".NETStandard,Version=v2.0", true, typeof(DotNetAssemblyResolver))]
		[InlineData(".NETStandard,Version=v2.0", false, typeof(AssemblyResolver))]
		[InlineData(".NETPortable,Version=v4.5,Profile=Profile259", true, typeof(AssemblyResolver))]
		public void TheFactoryUsesTheTargetFrameworkOfAnAssemblyOutsideOfAnApp(string targetFramework, bool useDotNetForNetStandard, Type expected) {
			AddNetCoreApp("8.0.1");
			var lib = Path.Combine(temp.Path, "lib", "Lib.dll");
			WriteLibrary(lib, targetFramework);
			var options = new AssemblyResolverFactoryOptions { DotNetOptions = Options(), UseDotNetForNetStandard = useDotNetForNetStandard };
			Assert.IsType(expected, AssemblyResolverFactory.Create(lib, options));
			using (var module = ModuleDefMD.Load(lib))
				Assert.IsType(expected, AssemblyResolverFactory.Create(module, options));
			Assert.IsType(expected, AssemblyResolverFactory.CreateForApp(lib, options));
		}

		// .NET Standard 1.3 has System.Runtime 4.0.20.0. .NET can still be used for it, like for a library with the attribute.
		[Theory]
		[InlineData("4.0.20.0", true, typeof(DotNetAssemblyResolver))]
		[InlineData("4.0.20.0", false, typeof(AssemblyResolver))]
		[InlineData("4.1.0.0", false, typeof(DotNetAssemblyResolver))]
		public void TheFactoryUsesTheSystemRuntimeVersionOfAnAssemblyWithoutATargetFramework(string systemRuntimeVersion, bool useDotNetForNetStandard, Type expected) {
			AddNetCoreApp("8.0.1");
			var module = new ModuleDefUser("Lib.dll", null, new AssemblyRefUser("System.Runtime", new Version(systemRuntimeVersion))) { Kind = ModuleKind.Dll };
			new AssemblyDefUser("Lib", new Version(1, 0, 0, 0)).Modules.Add(module);
			module.Types.Add(new TypeDefUser("C", module.CorLibTypes.Object.TypeDefOrRef));
			var lib = Path.Combine(temp.Path, "Lib.dll");
			module.Write(lib);
			var options = new AssemblyResolverFactoryOptions { DotNetOptions = Options(), UseDotNetForNetStandard = useDotNetForNetStandard };
			Assert.IsType(expected, AssemblyResolverFactory.Create(lib, options));
		}

		// A .NET Framework assembly in a .NET app's directory resolves like the app
		[Fact]
		public void ANetFrameworkAssemblyInAnAppDirectoryUsesTheApp() {
			AddNetCoreApp("8.0.1");
			WriteFrameworkDependentApp();
			var lib = Path.Combine(AppDir, "Old.dll");
			WriteLibrary(lib, ".NETFramework,Version=v4.8", "Old");
			Assert.IsType<DotNetAssemblyResolver>(AssemblyResolverFactory.Create(lib, new AssemblyResolverFactoryOptions { DotNetOptions = Options() }));
			// CreateForApp() doesn't search the directory
			Assert.IsType<AssemblyResolver>(AssemblyResolverFactory.CreateForApp(lib, new AssemblyResolverFactoryOptions { DotNetOptions = Options() }));
		}

		[Fact]
		public void TheFactoryDoesNotThrowIfTheFileIsNotAnAssembly() {
			var file = Path.Combine(temp.Path, "x.dll");
			File.WriteAllText(file, "not a PE file");
			Assert.IsType<AssemblyResolver>(AssemblyResolverFactory.Create(file));
			Assert.IsType<AssemblyResolver>(AssemblyResolverFactory.Create(Path.Combine(temp.Path, "missing.dll")));
		}

		// Unity's Managed directory has mscorlib.dll and .NET Standard libraries, Mono runs them
		[Fact]
		public void ANetStandardLibraryInADirectoryWithMscorlibGetsTheMonoResolver() {
			AddNetCoreApp("8.0.1");
			var dir = Path.Combine(temp.Path, "Managed");
			WriteLibrary(Path.Combine(dir, "Lib.dll"), ".NETStandard,Version=v2.0");
			var options = new AssemblyResolverFactoryOptions { DotNetOptions = Options() };
			Assert.IsType<DotNetAssemblyResolver>(AssemblyResolverFactory.Create(Path.Combine(dir, "Lib.dll"), options));
			WriteAssembly(Path.Combine(dir, "mscorlib.dll"), "mscorlib", "4.0.0.0");
			Assert.IsType<AssemblyResolver>(AssemblyResolverFactory.Create(Path.Combine(dir, "Lib.dll"), options));
			// A .NET library still gets the .NET resolver
			WriteLibrary(Path.Combine(dir, "Net.dll"), ".NETCoreApp,Version=v8.0", "Net");
			Assert.IsType<DotNetAssemblyResolver>(AssemblyResolverFactory.Create(Path.Combine(dir, "Net.dll"), options));
		}

		// A RID-specific asset is in a subdirectory of the app
		[Fact]
		public void AnAssetInASubdirectoryBelongsToTheAppWhoseDepsJsonHasIt() {
			AddNetCoreApp("8.0.1");
			WriteAppDeps(RidPackage, RidLibrary);
			var app = WriteFrameworkDependentApp();
			var asset = Path.Combine(AppDir, "runtimes", "linux", "lib", "net8.0", "Ports.dll");
			WriteAssembly(asset, "Ports", "8.0.0.0");
			var other = Path.Combine(AppDir, "runtimes", "linux", "lib", "net8.0", "Other.dll");
			WriteAssembly(other, "Other", "1.0.0.0");
			var plugin = Path.Combine(AppDir, "plugins", "Plugin.dll");
			WriteAssembly(plugin, "Plugin", "1.0.0.0");

			var native = Path.Combine(AppDir, "runtimes", "osx-arm64", "native", "libports.dylib");
			WriteText(native, "");
			// Not under runtimes/
			var nested = Path.Combine(AppDir, "lib", "net8.0", "Ports.dll");
			WriteAssembly(nested, "Ports", "8.0.0.0");

			Assert.Equal(Path.GetFullPath(app), AssemblyResolverFactory.FindApp(asset));
			Assert.Equal(Path.GetFullPath(app), AssemblyResolverFactory.FindApp(native));
			Assert.Null(AssemblyResolverFactory.FindApp(other));
			Assert.Null(AssemblyResolverFactory.FindApp(plugin));
			Assert.Null(AssemblyResolverFactory.FindApp(nested));
			var r = Assert.IsType<DotNetAssemblyResolver>(AssemblyResolverFactory.Create(asset, new AssemblyResolverFactoryOptions { DotNetOptions = Options() }));
			Assert.False(r.IsTargetFrameworkGuess);
		}

		// An asset's localPath is its path in the app's directory
		[Fact]
		public void AnAssetWithALocalPathBelongsToTheAppWhoseDepsJsonHasIt() {
			AddNetCoreApp("8.0.1");
			WriteAppDeps(@"""Pkg/2.0.0"": { ""runtime"": { ""lib/net8.0/Pkg.dll"": { ""localPath"": ""runtimes/any/Pkg.dll"" }, ""lib/net8.0/Pkg2.dll"": { ""localPath"": ""runtimes/any/sub/Pkg2.dll"" } } }",
				@"""Pkg/2.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }");
			var app = WriteFrameworkDependentApp();
			var asset = Path.Combine(AppDir, "runtimes", "any", "Pkg.dll");
			WriteAssembly(asset, "Pkg", "2.0.0.0");
			var asset2 = Path.Combine(AppDir, "runtimes", "any", "sub", "Pkg2.dll");
			WriteAssembly(asset2, "Pkg2", "2.0.0.0");
			var other = Path.Combine(AppDir, "runtimes", "any", "Other.dll");
			WriteAssembly(other, "Other", "1.0.0.0");
			// The asset's name in the package isn't its path
			var packagePath = Path.Combine(AppDir, "runtimes", "lib", "net8.0", "Pkg.dll");
			WriteAssembly(packagePath, "Pkg", "2.0.0.0");

			Assert.Equal(Path.GetFullPath(app), AssemblyResolverFactory.FindApp(asset));
			Assert.Equal(Path.GetFullPath(app), AssemblyResolverFactory.FindApp(asset2));
			Assert.Null(AssemblyResolverFactory.FindApp(other));
			Assert.Null(AssemblyResolverFactory.FindApp(packagePath));
			var r = Assert.IsType<DotNetAssemblyResolver>(AssemblyResolverFactory.Create(asset, new AssemblyResolverFactoryOptions { DotNetOptions = Options() }));
			Assert.False(r.IsTargetFrameworkGuess);
			Assert.Contains("app/runtimes/any/Pkg.dll", RelTpa(r));
		}

		// Like ModuleDef.CreateModuleContext(): the resolved modules get a context that uses the resolver
		[Fact]
		public void ACreatedResolverHasAContextThatUsesIt() {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			var options = new AssemblyResolverFactoryOptions { DotNetOptions = Options() };
			foreach (var r in new[] { AssemblyResolverFactory.Create(app, options), AssemblyResolverFactory.CreateForApp(app, options) }) {
				var ctx = r.DefaultModuleContext;
				Assert.NotNull(ctx);
				Assert.Same(r, ctx.AssemblyResolver);
				Assert.NotNull(ctx.Resolver);
				var asm = r.Resolve(new AssemblyRefUser("System.Runtime"), null);
				Assert.Same(ctx, asm?.ManifestModule?.Context);
				// The resolver's context is returned, it's not replaced
				Assert.Same(ctx, AssemblyResolverFactory.GetModuleContext(r));
				Assert.Same(ctx, r.DefaultModuleContext);
			}
			using var module = ModuleDefMD.Load(app);
			var ctx3 = AssemblyResolverFactory.SetModuleContext(module, options);
			Assert.Same(ctx3, ((ICachingAssemblyResolver)ctx3.AssemblyResolver).DefaultModuleContext);
		}

		// A resolver without a default context gets a new context each time (it isn't the resolver's default)
		[Fact]
		public void GetModuleContextCreatesAContextIfTheResolverHasNone() {
			var asmResolver = new AssemblyResolver();
			Assert.Null(asmResolver.DefaultModuleContext);
			var ctx = AssemblyResolverFactory.GetModuleContext(asmResolver);
			Assert.Same(asmResolver, ctx.AssemblyResolver);
			// The resolver isn't changed
			Assert.Null(asmResolver.DefaultModuleContext);
			Assert.NotSame(ctx, AssemblyResolverFactory.GetModuleContext(asmResolver));
			var other = new ModuleContext(asmResolver);
			asmResolver.DefaultModuleContext = other;
			Assert.Same(other, AssemblyResolverFactory.GetModuleContext(asmResolver));
			var nonCaching = NullResolver.Instance;
			Assert.NotSame(AssemblyResolverFactory.GetModuleContext(nonCaching), AssemblyResolverFactory.GetModuleContext(nonCaching));
		}

		// The factory sets the context before the configure callback: the callback can change it (eg. clear it)
		[Fact]
		public void TheConfigureCallbackCanChangeTheContext() {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			bool called = false;
			var options = new AssemblyResolverFactoryOptions {
				DotNetOptions = Options(),
				ConfigureResolver = r => {
					Assert.Same(r, r.DefaultModuleContext?.AssemblyResolver);
					r.DefaultModuleContext = null;
					called = true;
				},
			};
			Assert.Null(AssemblyResolverFactory.Create(app, options).DefaultModuleContext);
			Assert.True(called);
			called = false;
			var netFx = Path.Combine(temp.Path, "netfx", "NetFx.dll");
			WriteLibrary(netFx, ".NETFramework,Version=v4.8", "NetFx");
			var asmResolver = Assert.IsType<AssemblyResolver>(AssemblyResolverFactory.Create(netFx, options));
			Assert.Null(asmResolver.DefaultModuleContext);
			Assert.True(called);
			// SetModuleContext: a new context
			using var module = ModuleDefMD.Load(netFx);
			var ctx = AssemblyResolverFactory.SetModuleContext(module, options);
			Assert.Same(ctx, module.Context);
			Assert.IsType<AssemblyResolver>(ctx.AssemblyResolver);
		}

		// A resolver that the factory didn't create: the resolved modules use it, not the source module's default
		// context (it uses the .NET Framework AssemblyResolver: the GAC and framework redirects)
		[Fact]
		public void AResolverHasAContextThatUsesIt() {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			using var module = ModuleDefMD.Load(app);
			foreach (var r in new[] { new DotNetAssemblyResolver(app, Options()), new DotNetAssemblyResolver(module, Options()) }) {
				var ctx = r.DefaultModuleContext;
				Assert.NotNull(ctx);
				Assert.Same(r, ctx.AssemblyResolver);
				Assert.NotNull(ctx.Resolver);
				Assert.Same(ctx, r.Resolve(new AssemblyRefUser("System.Runtime"), null)?.ManifestModule?.Context);
				Assert.Same(ctx, r.Resolve(new AssemblyRefUser("System.Text.Json"), module)?.ManifestModule?.Context);
				// null: the source module's context
				r.DefaultModuleContext = null;
				Assert.Same(module.Context, r.Resolve(new AssemblyRefUser("mscorlib"), module)?.ManifestModule?.Context);
			}
		}

		// Both resolvers have the cache methods
		[Fact]
		public void BothResolversAreCachingResolvers() {
			foreach (var r in new ICachingAssemblyResolver[] { new AssemblyResolver(), new DotNetAssemblyResolver(WriteFrameworkDependentApp(), Options()) }) {
				var asm = new AssemblyDefUser("Cached", new Version(1, 0, 0, 0));
				var module = new ModuleDefUser("Cached.dll");
				asm.Modules.Add(module);
				Assert.True(r.AddToCache(module));
				Assert.Contains(asm, r.GetCachedAssemblies());
				Assert.Same(asm, r.Resolve(new AssemblyRefUser("Cached", new Version(1, 0, 0, 0)), null));
				Assert.True(r.Remove(module));
				Assert.False(r.Remove((ModuleDef?)null));
				r.EnableTypeDefCache = false;
				Assert.False(r.EnableTypeDefCache);
				r.PreSearchPaths.Add(temp.Path);
				r.PostSearchPaths.Add(temp.Path);
				r.Clear();
				Assert.Empty(r.GetCachedAssemblies());
			}
		}

		// A Linux app host has no extension: My.App is My.App.dll's app host
		[Fact]
		public void AnAppHostWithADotInItsNameIsFound() {
			AddNetCoreApp("8.0.1");
			WriteFrameworkDependentApp(appName: "My.App");
			var apphost = Path.Combine(AppDir, "My.App");
			File.WriteAllText(apphost, "not a .NET file");
			var options = new AssemblyResolverFactoryOptions { DotNetOptions = Options() };
			var r = Assert.IsType<DotNetAssemblyResolver>(AssemblyResolverFactory.CreateForApp(apphost, options));
			Assert.False(r.IsTargetFrameworkGuess);
			Assert.Equal(Path.GetFullPath(apphost), AssemblyResolverFactory.FindApp(apphost));
			Assert.False(Create(apphost).IsTargetFrameworkGuess);
		}

		// A reference to the module's assembly (eg. from a library of the app) is the module, not a second copy
		[Fact]
		public void TheModuleOfCreateIsCached() {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			using var module = ModuleDefMD.Load(app);
			var r = AssemblyResolverFactory.Create(module, new AssemblyResolverFactoryOptions { DotNetOptions = Options() });
			Assert.Same(module.Assembly, r.Resolve(new AssemblyRefUser(module.Assembly!), null));
			Assert.True(r.Remove(module));
		}

		[Fact]
		public void AnAssemblyResolverCanBeConfigured() {
			var lib = Path.Combine(temp.Path, "lib", "Lib.dll");
			WriteLibrary(lib, ".NETFramework,Version=v4.8");
			ICachingAssemblyResolver? configured = null;
			var options = new AssemblyResolverFactoryOptions { ConfigureResolver = a => { configured = a; ((AssemblyResolver)a).UseGAC = false; } };
			var r = AssemblyResolverFactory.Create(lib, options);
			Assert.Same(configured, r);
			Assert.False(Assert.IsType<AssemblyResolver>(r).UseGAC);
		}

		[Fact]
		public void SetModuleContextSetsTheContextAndCachesTheModule() {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			using (var module = ModuleDefMD.Load(app)) {
				var ctx = AssemblyResolverFactory.SetModuleContext(module, new AssemblyResolverFactoryOptions { DotNetOptions = Options() });
				Assert.Same(ctx, module.Context);
				var r = Assert.IsType<DotNetAssemblyResolver>(ctx.AssemblyResolver);
				Assert.Same(ctx, r.DefaultModuleContext);
				Assert.Same(module.Assembly, r.Resolve(new AssemblyRefUser(module.Assembly!), null));
				Assert.True(r.Remove(module));
			}
			Assert.Throws<ArgumentNullException>(() => AssemblyResolverFactory.SetModuleContext(null!));
		}

		// A .NET Framework file next to a .NET app whose deps.json doesn't have it (eg. a .NET Framework exe and a .NET
		// helper tool in a program's directory) isn't the app's: the runtime wouldn't use it
		[Fact]
		public void ANetFrameworkFileThatTheAppsDepsJsonDoesNotHaveIsNotTheApps() {
			AddNetCoreApp("8.0.1");
			WriteAppDeps(@"""Listed/1.0.0"": { ""runtime"": { ""lib/net48/Listed.dll"": {} } }, ""Native/1.0.0"": { ""native"": { ""runtimes/win/native/NativeFx.dll"": {} } }",
				@"""Listed/1.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }, ""Native/1.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" }");
			WriteFrameworkDependentApp();
			var options = new AssemblyResolverFactoryOptions { DotNetOptions = Options() };
			var tool = Path.Combine(AppDir, "Tool.exe");
			WriteLibrary(tool, ".NETFramework,Version=v4.8", "Tool");
			Assert.IsType<AssemblyResolver>(AssemblyResolverFactory.Create(tool, options));
			using (var module = ModuleDefMD.Load(tool))
				Assert.IsType<AssemblyResolver>(AssemblyResolverFactory.Create(module, options));
			// A .NET file isn't the app's either, but it's resolved like the app (the user asked for that)
			var net = Path.Combine(AppDir, "Net.dll");
			WriteLibrary(net, ".NETCoreApp,Version=v8.0", "Net");
			Assert.False(Assert.IsType<DotNetAssemblyResolver>(AssemblyResolverFactory.Create(net, options)).IsTargetFrameworkGuess);
			// A .NET Framework file that the deps.json has is the app's
			var listed = Path.Combine(AppDir, "Listed.dll");
			WriteLibrary(listed, ".NETFramework,Version=v4.8", "Listed");
			Assert.IsType<DotNetAssemblyResolver>(AssemblyResolverFactory.Create(listed, options));
			// And so is one that it has as a native asset (its relative path)
			var nativeFx = Path.Combine(AppDir, "runtimes", "win", "native", "NativeFx.dll");
			WriteLibrary(nativeFx, ".NETFramework,Version=v4.8", "NativeFx");
			Assert.Equal(Path.GetFullPath(Path.Combine(AppDir, "App.dll")), Assert.IsType<DotNetAssemblyResolver>(AssemblyResolverFactory.Create(nativeFx, options)).AppPath);
			// A deps.json without targets has no files
			WriteText(Path.Combine(AppDir, "App.deps.json"), "{}");
			Assert.IsType<AssemblyResolver>(AssemblyResolverFactory.Create(tool, options));
			Assert.Null(AssemblyResolverFactory.FindApp(nativeFx));
			// No deps.json: all files in the app's directory are the app's (but not in runtimes/: its deps.json decides)
			File.Delete(Path.Combine(AppDir, "App.deps.json"));
			Assert.IsType<DotNetAssemblyResolver>(AssemblyResolverFactory.Create(tool, options));
			Assert.Null(AssemblyResolverFactory.FindApp(nativeFx));
		}

		[Fact]
		public void ADotNetAssemblyResolverCanBeConfigured() {
			AddNetCoreApp("8.0.1");
			var app = WriteFrameworkDependentApp();
			ICachingAssemblyResolver? configured = null;
			int calls = 0;
			var options = new AssemblyResolverFactoryOptions {
				DotNetOptions = Options(),
				ConfigureResolver = a => { calls++; configured = a; a.PostSearchPaths.Add(temp.Path); },
			};
			var r = AssemblyResolverFactory.Create(app, options);
			Assert.Equal(1, calls);
			Assert.Same(configured, Assert.IsType<DotNetAssemblyResolver>(r));
			Assert.Equal(new[] { temp.Path }, r.PostSearchPaths);
			Assert.NotNull(r.DefaultModuleContext);
		}

		// A drive or file system root, a file in it and an empty path aren't in an app's directory
		[Fact]
		public void ARootDirectoryHasNoApp() {
			var root = Path.GetPathRoot(Path.GetFullPath(temp.Path))!;
			Assert.Null(AssemblyResolverFactory.FindApp(root));
			// An empty path isn't a file
			Assert.Null(AssemblyResolverFactory.FindApp(string.Empty));
			// An empty path isn't a .NET app or assembly: the .NET Framework resolver is used
			Assert.IsType<AssemblyResolver>(AssemblyResolverFactory.Create(string.Empty));
			Assert.IsType<AssemblyResolver>(AssemblyResolverFactory.CreateForApp(string.Empty));
			Assert.Null(AssemblyResolverFactory.FindApp(Path.Combine(root, "dnlib-missing-" + Guid.NewGuid().ToString("N") + ".dll")));
		}

		[Fact]
		public void FactoryArgumentsMustNotBeNull() {
			Assert.Throws<ArgumentNullException>(() => AssemblyResolverFactory.Create((string)null!));
			Assert.Throws<ArgumentNullException>(() => AssemblyResolverFactory.Create((ModuleDef)null!));
			Assert.Throws<ArgumentNullException>(() => AssemblyResolverFactory.CreateForApp(null!));
			Assert.Throws<ArgumentNullException>(() => AssemblyResolverFactory.GetModuleContext((IAssemblyResolver)null!));
			Assert.Throws<ArgumentNullException>(() => AssemblyResolverFactory.FindApp(null!));
		}
	}
}
