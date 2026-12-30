// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.Tests.Loading;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// The assembly resolvers find the Webcil files (<c>.wasm</c>) of a WebAssembly app if the module with the reference is a
	/// Webcil file. A published file has a fingerprint in its name (<c>Lib.z6qijwf690.wasm</c>).
	/// </summary>
	public sealed class WebcilAssemblyResolverTests : IDisposable {
		const string LibName = "DnlibTestLibrary";
		const string Fingerprint1 = "0a1b2c3d4e";
		const string Fingerprint2 = "z6qijwf690";
		readonly TempDirectory temp = new();
		readonly List<IDisposable> disposables = [];
		readonly List<ICachingAssemblyResolver> resolvers = [];

		string AppDir => temp.GetPath("app");
		string OtherDir => temp.GetPath("other");
		string DotNetRoot => temp.GetPath("dotnet");

		public void Dispose() {
			// They keep the files open
			foreach (var resolver in resolvers)
				resolver.Clear();
			foreach (var disposable in disposables)
				disposable.Dispose();
			temp.Dispose();
		}

		static readonly Dictionary<string, byte[]> images = [];

		static byte[] GetImage(string name, string version, string? culture) {
			var key = name + "," + version + "," + culture;
			lock (images) {
				if (!images.TryGetValue(key, out var image)) {
					var source = $"[assembly: System.Reflection.AssemblyVersion(\"{version}\")]";
					if (culture is not null)
						source += $"[assembly: System.Reflection.AssemblyCulture(\"{culture}\")]";
					images[key] = image = CSharpCompiler.Compile(source + "public class C { }", new CSharpCompilerOptions { AssemblyName = name }).Image;
				}
				return image;
			}
		}

		// The file is a Webcil file if it's a .wasm file
		static string WriteAssembly(string path, string name = LibName, string version = "1.0.0.0", string? culture = null) {
			var image = GetImage(name, version, culture);
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllBytes(path, path.EndsWith(".wasm", StringComparison.Ordinal) ? WebcilTests.Convert(image, "v0-0") : image);
			return path;
		}

		string WriteApp(string file, string name = LibName, string version = "1.0.0.0", string? culture = null) =>
			WriteAssembly(Path.Combine(AppDir, file), name, version, culture);

		ModuleDefMD LoadSource(string file = "App.wasm") {
			var path = Path.Combine(AppDir, file);
			if (!File.Exists(path))
				WriteAssembly(path, "App");
			var module = ModuleDefMD.Load(path);
			disposables.Add(module);
			return module;
		}

		// "framework" or "dotnet"
		public static TheoryData<string> Resolvers => ["framework", "dotnet"];

		ICachingAssemblyResolver CreateResolver(string kind, bool searchWebcilFiles = true) {
			ICachingAssemblyResolver resolver;
			if (kind == "dotnet") {
				resolver = new DotNetAssemblyResolver(Path.Combine(AppDir, "App.wasm"), new DotNetAssemblyResolverOptions {
					DotNetRoot = DotNetRoot,
					RuntimeIdentifier = "linux-x64",
					UseEnvironmentVariables = false,
				}) { SearchWebcilFiles = searchWebcilFiles };
			}
			else
				resolver = new AssemblyResolver { UseGAC = false, SearchWebcilFiles = searchWebcilFiles };
			resolvers.Add(resolver);
			return resolver;
		}

		static string? Resolve(ICachingAssemblyResolver resolver, ModuleDef? sourceModule, string name = LibName, string version = "1.0.0.0", string culture = "") =>
			resolver.Resolve(new AssemblyRefUser(name, new Version(version), null, culture), sourceModule)?.ManifestModule!.Location;

		[Fact]
		public void WebcilFilesAreSearchedByDefault() {
			Assert.True(new AssemblyResolver().SearchWebcilFiles);
			LoadSource();
			Assert.True(new DotNetAssemblyResolver(Path.Combine(AppDir, "App.wasm")).SearchWebcilFiles);
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void FileInTheModulesDirectoryIsFound(string kind) {
			var source = LoadSource();
			var withFingerprint = WriteApp($"{LibName}.{Fingerprint1}.wasm");
			Assert.Equal(withFingerprint, Resolve(CreateResolver(kind), source));
			// The name without a fingerprint is first
			var file = WriteApp(LibName + ".wasm");
			Assert.Equal(file, Resolve(CreateResolver(kind), source));
			// Before the .dll file
			WriteApp(LibName + ".dll");
			Assert.Equal(file, Resolve(CreateResolver(kind), source));
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void RuntimeOfTheSourceModuleIsUsed(string kind) {
			// Mono and the CLR use different data of this file, only Mono's has an entry point
			const string name = "TestAssembly";
			var data = WebcilTests.CreateFileWithTwoSections(version: 0, monoHasEntryPoint: true);
			LoadSource();
			LoadSource("PEApp.dll");
			File.WriteAllBytes(Path.Combine(AppDir, name + ".wasm"), data);
			Directory.CreateDirectory(OtherDir);
			File.WriteAllBytes(Path.Combine(OtherDir, name + ".dll"), data);
			foreach (var file in new[] { "App.wasm", "PEApp.dll" }) {
				foreach (var runtime in new CLRRuntimeReaderKind?[] { null, CLRRuntimeReaderKind.CLR, CLRRuntimeReaderKind.Mono }) {
					// AssemblyResolver has one method for each value
					foreach (bool findExactMatch in new[] { false, true }) {
						var resolver = CreateResolver(kind);
						resolver.PostSearchPaths.Add(OtherDir);
						var reference = new AssemblyRefUser(name, new Version(0, 0, 0, 0));
						if (resolver is AssemblyResolver assemblyResolver) {
							assemblyResolver.FindExactMatch = findExactMatch;
							if (!findExactMatch)
								reference = new AssemblyRefUser(name, new Version(1, 0, 0, 0), new PublicKeyToken("0011223344556677"));
						}
						var source = ModuleDefMD.Load(Path.Combine(AppDir, file), new ModuleCreationOptions { SpecifiedRuntime = runtime });
						disposables.Add(source);
						var assembly = resolver.Resolve(reference, source);
						// The runtime isn't used if the source module is a PE file
						if (runtime is null || file == "PEApp.dll")
							Assert.Null(assembly);
						else
							Assert.Equal(runtime == CLRRuntimeReaderKind.Mono, assembly!.ManifestModule!.EntryPoint is not null);
					}
				}
			}
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void FailedSearchWithAnotherRuntimeIsNotUsed(string kind) {
			// It can only be loaded if the runtime is set
			LoadSource();
			File.WriteAllBytes(Path.Combine(AppDir, "TestAssembly.wasm"), WebcilTests.CreateFileWithTwoSections(version: 0, monoHasEntryPoint: true));
			foreach (var runtime in new[] { CLRRuntimeReaderKind.CLR, CLRRuntimeReaderKind.Mono }) {
				var resolver = CreateResolver(kind);
				AssemblyDef? ResolveWith(ModuleCreationOptions options) {
					var source = ModuleDefMD.Load(Path.Combine(AppDir, "App.wasm"), options);
					disposables.Add(source);
					return resolver.Resolve(new AssemblyRefUser("TestAssembly", new Version(0, 0, 0, 0)), source);
				}
				Assert.Null(ResolveWith(new ModuleCreationOptions()));
				var assembly = ResolveWith(new ModuleCreationOptions(runtime));
				Assert.Equal(runtime == CLRRuntimeReaderKind.Mono, assembly!.ManifestModule!.EntryPoint is not null);
				// It's cached now
				Assert.Same(assembly, ResolveWith(new ModuleCreationOptions()));
			}
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void SourceModuleWithAFingerprint(string kind) {
			var source = LoadSource($"App.{Fingerprint2}.wasm");
			var file = WriteApp($"{LibName}.{Fingerprint1}.wasm");
			Assert.Equal(file, Resolve(CreateResolver(kind), source));
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void NotSearchedIfDisabled(string kind) {
			var source = LoadSource();
			var file = WriteApp(LibName + ".wasm");
			var resolver = CreateResolver(kind, searchWebcilFiles: false);
			resolver.PreSearchPaths.Add(AppDir);
			resolver.PostSearchPaths.Add(AppDir);
			Assert.Null(Resolve(resolver, source));
			// The failed search is forgotten when the option is changed
			SetSearchWebcilFiles(resolver, true);
			Assert.Equal(file, Resolve(resolver, source));
		}

		static void SetSearchWebcilFiles(ICachingAssemblyResolver resolver, bool value) {
			if (resolver is DotNetAssemblyResolver dotNetResolver)
				dotNetResolver.SearchWebcilFiles = value;
			else
				((AssemblyResolver)resolver).SearchWebcilFiles = value;
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void NotSearchedIfTheSourceModuleIsNotWebcil(string kind) {
			WriteApp(LibName + ".wasm");
			WriteApp($"{LibName}.{Fingerprint1}.wasm");
			var peSource = LoadSource("PEApp.dll");
			var createdSource = new ModuleDefUser("test");
			var disposedSource = LoadSource("App2.wasm");
			disposedSource.Dispose();
			foreach (var source in new ModuleDef?[] { null, peSource, createdSource, disposedSource }) {
				var resolver = CreateResolver(kind);
				resolver.PreSearchPaths.Add(AppDir);
				resolver.PostSearchPaths.Add(AppDir);
				Assert.Null(Resolve(resolver, source));
			}
		}

		[Fact]
		public void DotNetResolverSearchesAgainForAWebcilModule() {
			// A failed search of another module, or of a Webcil module in another directory, isn't the answer
			var source = LoadSource();
			var file = WriteApp(LibName + ".wasm");
			var otherSource = ModuleDefMD.Load(WriteAssembly(Path.Combine(OtherDir, "Other.wasm"), "Other"));
			disposables.Add(otherSource);
			var library = WriteAssembly(temp.GetPath("lib.dll"), "lib");
			var resolver = new DotNetAssemblyResolver(library, new DotNetAssemblyResolverOptions { DotNetRoot = DotNetRoot, UseEnvironmentVariables = false });
			resolvers.Add(resolver);
			Assert.Null(Resolve(resolver, null));
			Assert.Null(Resolve(resolver, otherSource));
			Assert.Equal(file, Resolve(resolver, source));
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void SearchPathsAreSearched(string kind) {
			var source = LoadSource();
			var preFile = WriteAssembly(temp.GetPath(Path.Combine("pre", $"{LibName}.{Fingerprint1}.wasm")));
			var postFile = WriteAssembly(temp.GetPath(Path.Combine("post", $"{LibName}.{Fingerprint1}.wasm")));
			var resolver = CreateResolver(kind);
			resolver.PostSearchPaths.Add(Path.GetDirectoryName(postFile)!);
			Assert.Equal(postFile, Resolve(resolver, source));

			var file = WriteApp(LibName + ".wasm");
			resolver = CreateResolver(kind);
			resolver.PostSearchPaths.Add(Path.GetDirectoryName(postFile)!);
			Assert.Equal(file, Resolve(resolver, source));

			resolver.Clear();
			resolver.PreSearchPaths.Add(Path.GetDirectoryName(preFile)!);
			Assert.Equal(preFile, Resolve(resolver, source));
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void FallsBackToTheOtherFiles(string kind) {
			var source = LoadSource();
			var dll = WriteAssembly(Path.Combine(OtherDir, LibName + ".dll"));
			var resolver = CreateResolver(kind);
			resolver.PreSearchPaths.Add(OtherDir);
			Assert.Equal(dll, Resolve(resolver, source));
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void FileWithAnotherAssemblyIsSkipped(string kind) {
			var source = LoadSource();
			WriteApp(LibName + ".wasm", name: "Other");
			WriteApp($"{LibName}.{Fingerprint1}.wasm", name: "Other2");
			var file = WriteApp($"{LibName}.{Fingerprint2}.wasm");
			Assert.Equal(file, Resolve(CreateResolver(kind), source));
			File.Move(file, Path.Combine(AppDir, LibName + ".dll"));
			Assert.Equal(Path.Combine(AppDir, LibName + ".dll"), Resolve(CreateResolver(kind), source));
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void SeveralFilesWithAFingerprint(string kind) {
			var source = LoadSource();
			// AssemblyResolver (like the CLR) only checks the version if there's a public key. It isn't a real key.
			var publicKey = new PublicKey([.. Enumerable.Range(0, 160).Select(i => (byte)i)]);
			string Write(string fingerprint, string version) {
				using var module = ModuleDefMD.Load(GetImage(LibName, version, null));
				module.Assembly!.PublicKey = publicKey;
				var stream = new MemoryStream();
				module.Write(stream);
				var path = Path.Combine(AppDir, $"{LibName}.{fingerprint}.wasm");
				File.WriteAllBytes(path, WebcilTests.Convert(stream.ToArray(), "v0-0"));
				// They're searched in name order
				File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
				return path;
			}
			var version1 = Write(Fingerprint1, "1.0.0.0");
			var version2 = Write(Fingerprint2, "2.0.0.0");
			string? ResolveVersion(string version) =>
				CreateResolver(kind).Resolve(new AssemblyRefUser(LibName, new Version(version), publicKey.Token), source)?.ManifestModule!.Location;
			Assert.Equal(version2, ResolveVersion("2.0.0.0"));
			Assert.Equal(version1, ResolveVersion("1.0.0.0"));
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void NewestFileWithTheSameVersionIsUsed(string kind) {
			var source = LoadSource();
			var file2 = WriteApp($"{LibName}.{Fingerprint2}.wasm");
			var file1 = WriteApp($"{LibName}.{Fingerprint1}.wasm");
			// The app was published to the same directory again: the newest file is used
			File.SetLastWriteTimeUtc(file1, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
			File.SetLastWriteTimeUtc(file2, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
			Assert.Equal(file2, Resolve(CreateResolver(kind), source));
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void SeveralFilesWithTheSameTimeAreInNameOrder(string kind) {
			var source = LoadSource();
			var file2 = WriteApp($"{LibName}.{Fingerprint2}.wasm");
			var file1 = WriteApp($"{LibName}.{Fingerprint1}.wasm");
			foreach (var file in new[] { file1, file2 })
				File.SetLastWriteTimeUtc(file, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
			Assert.Equal(file1, Resolve(CreateResolver(kind), source));
		}

		// Accessibility.dll is in the GAC, see GacTests. If there's no GAC, only the app's file can be found.
		[Fact]
		public void AppsFileWithAnotherVersionIsUsedAndNotTheGacs() {
			const string name = "Accessibility";
			var source = LoadSource();
			string? ResolveIt() {
				var resolver = new AssemblyResolver();
				resolvers.Add(resolver);
				return resolver.Resolve(new AssemblyNameInfo(name + ", Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a"), source)?.ManifestModule!.Location;
			}
			if (Path.DirectorySeparatorChar == '\\' || Type.GetType("Mono.Runtime") is not null)
				Assert.NotNull(ResolveIt());
			var file = WriteApp($"{name}.{Fingerprint1}.wasm", name, version: "4.0.9.9");
			Assert.Equal(file, ResolveIt());
		}

		// Mono and the CLR use different data of this file, and the assembly has another name in Mono's
		[Theory]
		[MemberData(nameof(Resolvers))]
		public void NameMismatchWithAnotherRuntimeIsNotUsed(string kind) {
			const string name = "TestAssembly";
			LoadSource();
			var file = WebcilTests.CreateFileWithTwoSections(version: 0, monoHasEntryPoint: false);
			int nameOffset;
			using (var module = ModuleDefMD.Load(file, new ModuleCreationOptions(CLRRuntimeReaderKind.Mono))) {
				Assert.True(module.TablesStream.TryReadAssemblyRow(1, out var row));
				nameOffset = (int)module.StringsStream.StartOffset + (int)row.Name;
			}
			file[nameOffset] = (byte)'X';
			File.WriteAllBytes(Path.Combine(AppDir, name + ".wasm"), file);
			var resolver = CreateResolver(kind);
			AssemblyDef? ResolveIt(CLRRuntimeReaderKind runtime) {
				var source = ModuleDefMD.Load(Path.Combine(AppDir, "App.wasm"), new ModuleCreationOptions(runtime));
				disposables.Add(source);
				return resolver.Resolve(new AssemblyRefUser(name, new Version(0, 0, 0, 0)), source);
			}
			Assert.Null(ResolveIt(CLRRuntimeReaderKind.Mono));
			Assert.Equal(name, ResolveIt(CLRRuntimeReaderKind.CLR)?.Name);
		}

		[Theory]
		[InlineData("0a1b2c3d4")]
		[InlineData("0a1b2c3d4e5")]
		[InlineData("0A1B2C3D4E")]
		[InlineData("0a1b2c3d4_")]
		[InlineData("")]
		public void NotAFingerprint(string fingerprint) {
			var source = LoadSource();
			WriteApp($"{LibName}.{fingerprint}.wasm");
			foreach (var kind in new[] { "framework", "dotnet" })
				Assert.Null(Resolve(CreateResolver(kind), source));
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void SatelliteAssembly(string kind) {
			const string name = LibName + ".resources";
			var source = LoadSource();
			WriteApp(LibName + ".wasm");
			var withFingerprint = WriteApp(Path.Combine("de", $"{name}.{Fingerprint1}.wasm"), name, culture: "de");
			Assert.Equal(withFingerprint, Resolve(CreateResolver(kind), source, name, culture: "de"));
			Assert.Null(Resolve(CreateResolver(kind), source, name, culture: "fr"));
			var file = WriteApp(Path.Combine("de", name + ".wasm"), name, culture: "de");
			Assert.Equal(file, Resolve(CreateResolver(kind), source, name, culture: "de"));
			Assert.Null(Resolve(CreateResolver(kind, searchWebcilFiles: false), source, name, culture: "de"));
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void NamesAreNotPatternsOrPaths(string kind) {
			var source = LoadSource();
			WriteApp($"{LibName}.{Fingerprint1}.wasm");
			WriteAssembly(Path.Combine(OtherDir, LibName + ".wasm"));
			foreach (var name in new[] { "*", "DnlibTest*", "DnlibTestLibrar?", "../other/" + LibName, "..\\other\\" + LibName, Path.Combine(OtherDir, LibName), "..", ".", "", "a\0b", LibName + "\0", LibName + "." + Fingerprint1 })
				Assert.Null(Resolve(CreateResolver(kind), source, name));
			foreach (var culture in new[] { "../other", "..", "*" })
				Assert.Null(Resolve(CreateResolver(kind), source, "Missing", culture: culture));
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void OtherWebAssemblyModuleIsSkipped(string kind) {
			var source = LoadSource();
			// An empty WebAssembly module, eg. dotnet.native.wasm isn't an assembly
			File.WriteAllBytes(Path.Combine(AppDir, LibName + ".wasm"), [0, (byte)'a', (byte)'s', (byte)'m', 1, 0, 0, 0]);
			File.WriteAllBytes(Path.Combine(AppDir, $"{LibName}.{Fingerprint1}.wasm"), []);
			Assert.Null(Resolve(CreateResolver(kind), source));
			var file = WriteApp($"{LibName}.{Fingerprint2}.wasm");
			Assert.Equal(file, Resolve(CreateResolver(kind), source));
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void MissingDirectoryIsIgnored(string kind) {
			var source = LoadSource();
			var resolver = CreateResolver(kind);
			resolver.PreSearchPaths.Add(temp.GetPath("missing"));
			// A file
			resolver.PreSearchPaths.Add(Path.Combine(AppDir, "App.wasm"));
			var file = WriteApp(LibName + ".wasm");
			Assert.Equal(file, Resolve(resolver, source));
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void NameCaseIsTheFileSystems(string kind) {
			var source = LoadSource();
			var file = WriteApp($"{LibName}.{Fingerprint1}.wasm");
			bool ignoreCase = File.Exists(file.ToUpperInvariant());
			var found = Resolve(CreateResolver(kind), source, LibName.ToLowerInvariant());
			Assert.Equal(ignoreCase ? file : null, found);
		}

		[Fact]
		public void AppsFrameworkIsUsedAndNotTheInstalledOne() {
			var appImage = CSharpCompiler.Compile("[assembly: System.Runtime.Versioning.TargetFramework(\".NETCoreApp,Version=v8.0\")]", new CSharpCompilerOptions { AssemblyName = "App" }).Image;
			Directory.CreateDirectory(AppDir);
			File.WriteAllBytes(Path.Combine(AppDir, "App.wasm"), WebcilTests.Convert(appImage, "v0-0"));
			var source = LoadSource();
			var installedDir = Path.Combine(Path.Combine(Path.Combine(DotNetRoot, "shared"), "Microsoft.NETCore.App"), "8.0.0");
			var installed = WriteAssembly(Path.Combine(installedDir, "System.Runtime.dll"), "System.Runtime", "8.0.0.0");
			// Not in the app's directory
			var installed2 = WriteAssembly(Path.Combine(installedDir, "System.Linq.dll"), "System.Linq", "8.0.0.0");
			File.WriteAllText(Path.Combine(installedDir, "Microsoft.NETCore.App.deps.json"), @"{
  ""runtimeTarget"": { ""name"": "".NETCoreApp,Version=v8.0/linux-x64"" },
  ""targets"": { "".NETCoreApp,Version=v8.0/linux-x64"": { ""Fx/8.0.0"": { ""runtime"": { ""System.Runtime.dll"": {}, ""System.Linq.dll"": {} } } } },
  ""libraries"": { ""Fx/8.0.0"": { ""type"": ""package"", ""serviceable"": true, ""sha512"": """" } }
}");
			var file = WriteApp($"System.Runtime.{Fingerprint1}.wasm", "System.Runtime", "8.0.0.0");
			DotNetAssemblyResolver Create() {
				var resolver = new DotNetAssemblyResolver(source, new DotNetAssemblyResolverOptions {
					DotNetRoot = DotNetRoot,
					UseEnvironmentVariables = false,
				});
				resolvers.Add(resolver);
				Assert.Single(resolver.Frameworks);
				return resolver;
			}
			Assert.Equal(file, Resolve(Create(), source, "System.Runtime", "8.0.0.0"));
			Assert.Equal(installed2, Resolve(Create(), source, "System.Linq", "8.0.0.0"));
			Assert.Equal(installed, Resolve(Create(), null, "System.Runtime", "8.0.0.0"));
			var disabled = Create();
			disabled.SearchWebcilFiles = false;
			Assert.Equal(installed, Resolve(disabled, source, "System.Runtime", "8.0.0.0"));
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void NameThatEndsWithAFingerprint(string kind) {
			// The file of Acme.extensions, or of Acme with a fingerprint
			var source = LoadSource();
			var file = WriteApp("Acme.extensions.wasm", "Acme.extensions");
			var resolver = CreateResolver(kind);
			Assert.Null(Resolve(resolver, source, "Acme"));
			Assert.Equal(file, Resolve(resolver, source, "Acme.extensions"));
		}

		[Fact]
		public void ParentOfACachedSatelliteAssemblyIsAWebcilFile() {
			const string name = LibName + ".resources";
			var source = LoadSource();
			var file = WriteApp(LibName + ".wasm");
			var satellite = WriteApp(Path.Combine("de", name + ".wasm"), name, culture: "de");
			WriteAssembly(Path.Combine(OtherDir, LibName + ".dll"));
			var resolver = CreateResolver("dotnet");
			resolver.PostSearchPaths.Add(OtherDir);
			Assert.Equal(satellite, Resolve(resolver, source, name, culture: "de"));
			// The version is too low, the runtime's fallback searches for the parent assembly
			Resolve(resolver, source, name, "2.0.0.0", culture: "de");
			Assert.Equal(file, Resolve(resolver, source));
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void FailedSearchOfAnotherModuleIsNotUsed(string kind) {
			var source = LoadSource();
			var peSource = LoadSource("PEApp.dll");
			var file = WriteApp(LibName + ".wasm");
			var resolver = CreateResolver(kind);
			Assert.Null(Resolve(resolver, peSource));
			Assert.Null(Resolve(resolver, null));
			Assert.Equal(file, Resolve(resolver, source));
			// It's cached and it wasn't disposed
			Assert.Equal(file, Resolve(resolver, source));
			Assert.Equal(file, Resolve(resolver, peSource));
			Assert.NotNull(Assert.Single(resolver.GetCachedAssemblies().Distinct()).Find("C", isReflectionName: true));
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void FailedSearchIsRemembered(string kind) {
			var source = LoadSource();
			var resolver = CreateResolver(kind);
			Assert.Null(Resolve(resolver, source));
			WriteApp(LibName + ".wasm");
			Assert.Null(Resolve(resolver, source));
			// Only the added assembly is searched again
			var added = ModuleDefMD.Load(GetImage(LibName, "1.0.0.0", null));
			disposables.Add(added);
			Assert.True(resolver.AddToCache(added));
			Assert.Same(added.Assembly, resolver.Resolve(new AssemblyRefUser(LibName, new Version(1, 0, 0, 0)), source));
			Assert.True(resolver.Remove(added));
			Assert.Equal(Path.Combine(AppDir, LibName + ".wasm"), Resolve(resolver, source));
		}

		static WebcilFiles GetWebcilFiles(ICachingAssemblyResolver resolver) =>
			resolver is DotNetAssemblyResolver dotNetResolver ? dotNetResolver.webcilFiles : ((AssemblyResolver)resolver).webcilFiles;

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void DirectoryIsListedOnce(string kind) {
			var source = LoadSource();
			var resolver = CreateResolver(kind);
			for (int i = 0; i < 5; i++)
				Assert.Null(Resolve(resolver, source, "Missing" + i));
			Assert.Equal(1, GetWebcilFiles(resolver).ListedDirectories);
			var file = WriteApp($"{LibName}.{Fingerprint1}.wasm");
			Assert.Null(Resolve(resolver, source));
			// It's listed again
			resolver.Clear();
			Assert.Equal(file, Resolve(resolver, source));
			var file2 = WriteApp($"{LibName}2.{Fingerprint1}.wasm", LibName + "2");
			Assert.Null(Resolve(resolver, source, LibName + "2"));
			resolver.PostSearchPaths.Add(temp.GetPath("missing"));
			Assert.Equal(file2, Resolve(resolver, source, LibName + "2"));
			// Not if it's another module
			int count = GetWebcilFiles(resolver).ListedDirectories;
			Assert.Null(Resolve(resolver, null, "Missing"));
			Assert.Equal(count, GetWebcilFiles(resolver).ListedDirectories);
		}

		[Theory]
		[MemberData(nameof(Resolvers))]
		public void WinMDReferencesAreNotSearched(string kind) {
			var source = LoadSource();
			WriteApp(LibName + ".wasm");
			var resolver = CreateResolver(kind);
			resolver.PreSearchPaths.Add(AppDir);
			var reference = new AssemblyRefUser(LibName, new Version(1, 0, 0, 0)) { ContentType = AssemblyAttributes.ContentType_WindowsRuntime };
			Assert.Null(resolver.Resolve(reference, source));
			Assert.Equal(0, GetWebcilFiles(resolver).ListedDirectories);
		}

#if NETCOREAPP
		[Theory]
		[MemberData(nameof(Resolvers))]
		[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
		public void DirectoryThatCanNotBeListed(string kind) {
			Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix permissions");
			var source = LoadSource();
			WriteAssembly(Path.Combine(OtherDir, $"{LibName}.{Fingerprint1}.wasm"));
			var file = WriteAssembly(Path.Combine(OtherDir, LibName + "2.wasm"), LibName + "2");
			// Its files can be opened
			File.SetUnixFileMode(OtherDir, UnixFileMode.UserExecute | UnixFileMode.UserWrite);
			try {
				Assert.SkipWhen(CanList(OtherDir), "Permissions aren't checked (root)");
				var resolver = CreateResolver(kind);
				resolver.PreSearchPaths.Add(OtherDir);
				Assert.Null(Resolve(resolver, source));
				Assert.Equal(file, Resolve(resolver, source, LibName + "2"));
			}
			finally {
				File.SetUnixFileMode(OtherDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			}
		}

		static bool CanList(string dir) {
			try {
				Directory.GetFiles(dir);
				return true;
			}
			catch (UnauthorizedAccessException) {
				return false;
			}
		}
#endif

		[Fact]
		public void DirectoryNamesCanDifferOnlyInCase() {
			Assert.SkipUnless(CaseSensitiveDirectory.TryEnable(temp.Path), "The file system isn't case sensitive");
			var lower = WriteAssembly(temp.GetPath(Path.Combine("case", "Lower.wasm")), "Lower");
			var upper = WriteAssembly(temp.GetPath(Path.Combine("CASE", "Upper.wasm")), "Upper");
			var file = WriteAssembly(temp.GetPath(Path.Combine("CASE", LibName + ".wasm")));
			using var lowerSource = ModuleDefMD.Load(lower);
			using var upperSource = ModuleDefMD.Load(upper);
			LoadSource();
			var resolver = CreateResolver("dotnet");
			Assert.Null(Resolve(resolver, lowerSource));
			Assert.Equal(file, Resolve(resolver, upperSource));
		}

		[Fact]
		public void NameOfTheAppDirectoryCanDifferOnlyInCase() {
			Assert.SkipUnless(CaseSensitiveDirectory.TryEnable(temp.Path), "The file system isn't case sensitive");
			LoadSource();
			var file = WriteApp(LibName + ".wasm");
			using var source = ModuleDefMD.Load(WriteAssembly(Path.Combine(temp.GetPath("APP"), "Other.wasm"), "Other"));
			Assert.Equal(file, Resolve(CreateResolver("dotnet"), source));
		}

		[Fact]
		public void DotNetResolverUsesTheAppDirectoryIfTheModuleHasNoFile() {
			LoadSource();
			var file = WriteApp(LibName + ".wasm");
			using var source = ModuleDefMD.Load(File.ReadAllBytes(Path.Combine(AppDir, "App.wasm")));
			Assert.Equal(file, Resolve(CreateResolver("dotnet"), source));
			Assert.Null(Resolve(CreateResolver("framework"), source));
		}

		[Fact]
		public void FactoryResolvesTheReferencesOfTheApp() {
			var library = WriteApp($"{LibName}.{Fingerprint1}.wasm");
			var appImage = CSharpCompiler.Compile("public class D : C { }", new CSharpCompilerOptions { AssemblyName = "App", References = { GetImage(LibName, "1.0.0.0", null) } }).Image;
			var appPath = Path.Combine(AppDir, $"App.{Fingerprint2}.wasm");
			File.WriteAllBytes(appPath, WebcilTests.Convert(appImage, "v0-0"));
			var app = ModuleDefMD.Load(appPath);
			disposables.Add(app);
			// The reference to the core library decides which one it is
			var resolver = (ICachingAssemblyResolver)AssemblyResolverFactory.SetModuleContext(app).AssemblyResolver;
			var baseType = app.Find("D", isReflectionName: true)!.BaseType!.ResolveTypeDef();
			Assert.NotNull(baseType);
			Assert.Equal(library, baseType.Module!.Location);
			resolver.Remove(app);
			resolver.Clear();
		}
	}
}
