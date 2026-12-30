// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using dnlib.DotNet;
using dnlib.IO;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// <see cref="AssemblyResolver"/> finds the file of an assembly reference in its search paths, reads it
	/// and remembers it. The tests write small assemblies to a temporary directory.
	/// </summary>
	public sealed class AssemblyResolverTests : IDisposable {
		readonly TempDirectory directory = new();
		// Assemblies in the GAC or in the runtime directory can't get in the way: these names don't exist there
		const string LibraryName = "DnlibTestLibrary";

		public void Dispose() => directory.Dispose();

		// Creates the directory 'directoryName' with an assembly 'name' that has the version
		string WriteLibrary(string directoryName, string name, string version) {
			var source = $"[assembly: System.Reflection.AssemblyVersion(\"{version}\")] public class LibraryClass {{ }}";
			var image = CSharpCompiler.Compile(source, new CSharpCompilerOptions { AssemblyName = name }).Image;
			var libraryDirectory = directory.GetPath(directoryName);
			Directory.CreateDirectory(libraryDirectory);
			var file = Path.Combine(libraryDirectory, name + ".dll");
			File.WriteAllBytes(file, image);
			return file;
		}

		static AssemblyResolver CreateResolver(params string[] searchPaths) {
			// No GAC: only the search paths are used
			var resolver = new AssemblyResolver { UseGAC = false };
			foreach (var path in searchPaths)
				resolver.PreSearchPaths.Add(path);
			resolver.DefaultModuleContext = new ModuleContext(resolver);
			return resolver;
		}

		static AssemblyRefUser CreateReference(string name, string version) => new(name, new Version(version));

		// The CLR only checks the version of a reference with a public key (token): the tests of versions use
		// assemblies with this key (it's not a real key, the resolver only compares public key tokens)
		static readonly PublicKey TestKey = new([.. Enumerable.Range(0, 160).Select(i => (byte)i)]);

		static AssemblyRefUser CreateReferenceWithToken(string name, string version) => new(name, new Version(version), TestKey.Token);

		// Creates the directory 'directoryName' with an assembly 'name' that has the version and the public key
		string WriteLibraryWithPublicKey(string directoryName, string name, string version, bool retargetable = false, PublicKey? publicKey = null) {
			var module = new ModuleDefUser(name + ".dll") { Kind = ModuleKind.Dll };
			var assembly = new AssemblyDefUser(name, new Version(version), publicKey ?? TestKey) { IsRetargetable = retargetable };
			assembly.Modules.Add(module);
			var libraryDirectory = directory.GetPath(directoryName);
			Directory.CreateDirectory(libraryDirectory);
			var file = Path.Combine(libraryDirectory, name + ".dll");
			module.Write(file);
			return file;
		}

		// The resolver keeps the files open
		static void DisposeAll(AssemblyResolver resolver) {
			foreach (var assembly in resolver.GetCachedAssemblies().Distinct().ToList()) {
				foreach (var module in assembly.Modules)
					module.Dispose();
			}
			resolver.Clear();
		}

		[Fact]
		public void AssemblyIsFoundInASearchPath() {
			var file = WriteLibrary("libs", LibraryName, "1.2.3.4");
			var resolver = CreateResolver(Path.GetDirectoryName(file)!);
			try {
				var assembly = resolver.Resolve(CreateReference(LibraryName, "1.2.3.4"), sourceModule: null);

				Assert.NotNull(assembly);
				Assert.Equal(LibraryName, assembly.Name);
				Assert.Equal(new Version(1, 2, 3, 4), assembly.Version);
				Assert.Equal(file, assembly.ManifestModule!.Location);
				Assert.NotNull(assembly.ManifestModule.Find("LibraryClass", isReflectionName: true));
			}
			finally {
				DisposeAll(resolver);
			}
		}

		// The paths are searched in this order: PreSearchPaths, the directory of the module that has the
		// reference, PostSearchPaths
		[Fact]
		public void PostSearchPathsAreSearchedLast() {
			var inPrePath = WriteLibrary("pre", LibraryName, "1.0.0.0");
			var inPostPath = WriteLibrary("post", LibraryName, "1.0.0.0");
			var onlyInPostPath = WriteLibrary("post", "OnlyInPostPath", "1.0.0.0");
			var resolver = CreateResolver(Path.GetDirectoryName(inPrePath)!);
			resolver.PostSearchPaths.Add(Path.GetDirectoryName(inPostPath)!);
			try {
				Assert.Equal(inPrePath, resolver.Resolve(CreateReference(LibraryName, "1.0.0.0"), sourceModule: null)!.ManifestModule!.Location);
				Assert.Equal(onlyInPostPath, resolver.Resolve(CreateReference("OnlyInPostPath", "1.0.0.0"), sourceModule: null)!.ManifestModule!.Location);
			}
			finally {
				DisposeAll(resolver);
			}

			var postOnlyResolver = CreateResolver();
			postOnlyResolver.PostSearchPaths.Add(Path.GetDirectoryName(inPostPath)!);
			try {
				Assert.Equal(inPostPath, postOnlyResolver.Resolve(CreateReference(LibraryName, "1.0.0.0"), sourceModule: null)!.ManifestModule!.Location);
			}
			finally {
				DisposeAll(postOnlyResolver);
			}
		}

		// The modules of a resolved assembly keep a table of their types by name (types are found often
		// in a referenced assembly), unless the resolver is told not to do that
		[Theory, InlineData(true), InlineData(false)]
		public void ResolvedAssemblyHasATypeCacheIfTheResolverEnablesIt(bool enableTypeDefCache) {
			var file = WriteLibrary("libs", LibraryName, "1.0.0.0");
			var resolver = CreateResolver(Path.GetDirectoryName(file)!);
			Assert.True(resolver.EnableTypeDefCache);
			resolver.EnableTypeDefCache = enableTypeDefCache;
			try {
				var assembly = resolver.Resolve(CreateReference(LibraryName, "1.0.0.0"), sourceModule: null)!;

				Assert.Equal(enableTypeDefCache, assembly.ManifestModule!.EnableTypeDefFindCache);
				Assert.NotNull(assembly.Find("LibraryClass", isReflectionName: true));
			}
			finally {
				DisposeAll(resolver);
			}
		}

		[Fact]
		public void AssemblyIsResolvedOnce() {
			var file = WriteLibrary("libs", LibraryName, "1.0.0.0");
			var resolver = CreateResolver(Path.GetDirectoryName(file)!);
			try {
				var first = resolver.Resolve(CreateReference(LibraryName, "1.0.0.0"), sourceModule: null);
				var second = resolver.Resolve(CreateReference(LibraryName, "1.0.0.0"), sourceModule: null);

				Assert.NotNull(first);
				Assert.Same(first, second);
				Assert.Same(first, Assert.Single(resolver.GetCachedAssemblies().Distinct()));
			}
			finally {
				DisposeAll(resolver);
			}
		}

		[Fact]
		public void UnknownAssemblyIsNull() {
			var resolver = CreateResolver(directory.Path);

			Assert.Null(resolver.Resolve(CreateReference("DnlibTestMissingLibrary", "1.0.0.0"), sourceModule: null));
			Assert.Null(resolver.Resolve(null, sourceModule: null));
		}

		// An assembly next to the module that references it is found without a search path
		// An assembly that isn't found isn't searched for each time (eg. many TypeRefs to it), but it must be searched for
		// again if it could be found now.
		// Fixed in this commit: it was never found
		[Theory]
		[InlineData("AddToCache")]
		[InlineData("PreSearchPaths")]
		[InlineData("PostSearchPaths")]
		[InlineData("replaced search path")]
		[InlineData("FindExactMatch")]
		[InlineData("ApplicationBase")]
		public void AssemblyThatWasNotFoundIsFoundLater(string change) {
			var libraryDirectory = Path.GetDirectoryName(WriteLibraryWithPublicKey("libs", LibraryName, "1.0.0.0"))!;
			Directory.CreateDirectory(directory.GetPath("empty"));
			var resolver = CreateResolver(change == "FindExactMatch" ? libraryDirectory : directory.GetPath("empty"));
			resolver.FindExactMatch = change == "FindExactMatch";
			var reference = CreateReferenceWithToken(LibraryName, "2.0.0.0");
			try {
				Assert.Null(resolver.Resolve(reference, sourceModule: null));
				Assert.Null(resolver.Resolve(reference, sourceModule: null));

				switch (change) {
				case "AddToCache":
					Assert.True(resolver.AddToCache(ModuleDefMD.Load(Path.Combine(libraryDirectory, LibraryName + ".dll"))));
					break;
				case "PreSearchPaths":
					resolver.PreSearchPaths.Add(libraryDirectory);
					break;
				case "PostSearchPaths":
					resolver.PostSearchPaths.Insert(0, libraryDirectory);
					break;
				case "replaced search path":
					resolver.PreSearchPaths[0] = libraryDirectory;
					break;
				case "FindExactMatch":
					resolver.FindExactMatch = false;
					break;
				case "ApplicationBase":
					resolver.ApplicationBase = libraryDirectory;
					break;
				default:
					throw new InvalidOperationException();
				}

				Assert.Equal(new Version(1, 0, 0, 0), resolver.Resolve(reference, sourceModule: null)?.Version);
			}
			finally {
				DisposeAll(resolver);
			}
		}

		// A tool can add many files: the missing assemblies with other names aren't searched for again
		[Fact]
		public void AddedAssemblyIsOnlyUsedForReferencesWithItsName() {
			var libraryDirectory = directory.GetPath("libs");
			Directory.CreateDirectory(libraryDirectory);
			var resolver = CreateResolver(libraryDirectory);
			var otherReference = CreateReferenceWithToken("Other", "1.0.0.0");
			try {
				Assert.Null(resolver.Resolve(CreateReferenceWithToken(LibraryName.ToUpperInvariant(), "2.0.0.0"), sourceModule: null));
				Assert.Null(resolver.Resolve(otherReference, sourceModule: null));
				WriteLibraryWithPublicKey("libs", "Other", "1.0.0.0");

				var module = new ModuleDefUser(LibraryName + ".dll");
				new AssemblyDefUser(LibraryName, new Version(1, 0, 0, 0), TestKey).Modules.Add(module);
				Assert.True(resolver.AddToCache(module));

				Assert.Same(module.Assembly, resolver.Resolve(CreateReferenceWithToken(LibraryName.ToUpperInvariant(), "2.0.0.0"), sourceModule: null));
				Assert.Null(resolver.Resolve(otherReference, sourceModule: null));
				// The same value isn't a change
				resolver.UseGAC = resolver.UseGAC;
				resolver.FindExactMatch = resolver.FindExactMatch;
				Assert.Null(resolver.Resolve(otherReference, sourceModule: null));
				resolver.PostSearchPaths.Add(directory.GetPath("empty"));
				Assert.NotNull(resolver.Resolve(otherReference, sourceModule: null));
			}
			finally {
				DisposeAll(resolver);
			}
		}

		// A module can reference its own assembly (eg. an ILMerge'd or obfuscated file), and it's the assembly that's already
		// loaded, like in the CLR and Mono.
		// Fixed in this commit: the file was loaded again if the assembly wasn't in the cache, and nothing was found if it was
		// loaded from memory
		[Theory]
		[InlineData(true, false)]
		[InlineData(true, true)]
		[InlineData(false, false)]
		[InlineData(false, true)]
		public void ReferenceToTheModulesOwnAssemblyIsThatAssembly(bool loadFile, bool useDotNetResolver) {
			var file = WriteLibraryWithPublicKey("libs", LibraryName, "1.0.0.0");
			ICachingAssemblyResolver resolver = useDotNetResolver ? new DotNetAssemblyResolver(file) : CreateResolver();
			using var module = loadFile ? ModuleDefMD.Load(file, resolver.DefaultModuleContext) : ModuleDefMD.Load(File.ReadAllBytes(file), resolver.DefaultModuleContext);
			try {
				var reference = CreateReferenceWithToken(LibraryName, "1.0.0.0");
				Assert.Same(module.Assembly, resolver.Resolve(reference, module));
				Assert.Same(module.GlobalType, new Resolver(resolver) { TypeRefCanReferenceGlobalType = true }.Resolve(new TypeRefUser(module, "", "<Module>", reference), module));
				Assert.Empty(resolver.GetCachedAssemblies());

				// Another assembly
				Assert.NotSame(module.Assembly, resolver.Resolve(CreateReferenceWithToken(LibraryName, "2.0.0.0"), module));
				Assert.Null(resolver.Resolve(CreateReferenceWithToken(LibraryName + "2", "1.0.0.0"), module));
			}
			finally {
				foreach (var assembly in resolver.GetCachedAssemblies().Distinct().ToList()) {
					foreach (var copy in assembly.Modules)
						copy.Dispose();
				}
			}
		}

		// All File rows were read for every reference to the module's own assembly
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ReferencesToTheModulesOwnAssemblyAreFoundFastIfThereAreManyFiles(bool useDotNetResolver) {
			const int count = 20000;
			var file = WriteLibraryWithPublicKey("libs", LibraryName, "1.0.0.0");
			using (var original = ModuleDefMD.Load(File.ReadAllBytes(file))) {
				for (int i = 0; i < count; i++)
					original.Resources.Add(new LinkedResource("R" + i, new FileDefUser("F" + i, dnlib.DotNet.FileAttributes.ContainsNoMetadata, null), ManifestResourceAttributes.Public));
				original.Write(file);
			}
			ICachingAssemblyResolver resolver = useDotNetResolver ? new DotNetAssemblyResolver(file) : CreateResolver();
			using var module = ModuleDefMD.Load(File.ReadAllBytes(file), resolver.DefaultModuleContext);
			var reference = CreateReferenceWithToken(LibraryName, "1.0.0.0");
			Assert.Same(module.Assembly, resolver.Resolve(reference, module));

			// The time to read all rows 200 times, so it doesn't depend on how fast the computer is
			var stopwatch = System.Diagnostics.Stopwatch.StartNew();
			int files = 0;
			for (int n = 0; n < 200; n++) {
				for (uint rid = 1; module.TablesStream.TryReadFileRow(rid, out _); rid++)
					files++;
			}
			var readTime = stopwatch.Elapsed;
			Assert.Equal(count * 200, files);

			// It's a short time, so try it again if something else used the CPU
			var time = TimeSpan.MaxValue;
			for (int n = 0; n < 5 && time >= readTime + readTime; n++) {
				stopwatch = System.Diagnostics.Stopwatch.StartNew();
				for (int i = 0; i < 2000; i++) {
					if (resolver.Resolve(reference, module) != module.Assembly)
						Assert.Fail("The assembly wasn't found");
				}
				time = stopwatch.Elapsed;
			}
			Assert.True(time < readTime + readTime, $"It took {time.TotalMilliseconds} ms, all rows were read 200 times in {readTime.TotalMilliseconds} ms");
		}

		// The module's references with the new name of its assembly were references to another assembly when it was loaded
		[Theory]
		[InlineData(false, false)]
		[InlineData(false, true)]
		[InlineData(true, false)]
		[InlineData(true, true)]
		public void ReferenceToTheNewNameOfARenamedAssemblyIsTheOtherAssemblyIfItExists(bool otherExists, bool useDotNetResolver) {
			var file = WriteLibraryWithPublicKey("libs", LibraryName, "1.0.0.0");
			var otherFile = otherExists ? WriteLibraryWithPublicKey("libs", "Other", "1.0.0.0") : null;
			ICachingAssemblyResolver resolver = useDotNetResolver ? new DotNetAssemblyResolver(file) : CreateResolver(Path.GetDirectoryName(file)!);
			using var module = ModuleDefMD.Load(file, resolver.DefaultModuleContext);
			try {
				module.Assembly!.Name = "Other";

				var found = resolver.Resolve(CreateReferenceWithToken("Other", "1.0.0.0"), module);

				if (otherExists)
					Assert.Equal(otherFile, found?.ManifestModule?.Location);
				else
					Assert.Same(module.Assembly, found);
			}
			finally {
				foreach (var assembly in resolver.GetCachedAssemblies().Distinct().ToList()) {
					foreach (var copy in assembly.Modules)
						copy.Dispose();
				}
			}
		}

		[Fact]
		public void AssemblyIsFoundNextToTheModuleThatReferencesIt() {
			var libraryFile = WriteLibrary("app", LibraryName, "1.0.0.0");
			var appFile = WriteLibrary("app", "DnlibTestApp", "1.0.0.0");
			var resolver = CreateResolver();
			try {
				using var app = ModuleDefMD.Load(appFile, resolver.DefaultModuleContext);
				var assembly = resolver.Resolve(CreateReference(LibraryName, "1.0.0.0"), app);

				Assert.NotNull(assembly);
				Assert.Equal(libraryFile, assembly.ManifestModule!.Location);
				Assert.Null(resolver.Resolve(CreateReference(LibraryName + "2", "1.0.0.0"), app));
			}
			finally {
				DisposeAll(resolver);
			}
		}

		// Creates the directory 'directoryName' with an assembly 'name' that has the culture
		string WriteLibraryWithCulture(string directoryName, string name, string culture) {
			var source = $"[assembly: System.Reflection.AssemblyVersion(\"1.0.0.0\")] [assembly: System.Reflection.AssemblyCulture(\"{culture}\")]";
			var image = CSharpCompiler.Compile(source, new CSharpCompilerOptions { AssemblyName = name }).Image;
			var libraryDirectory = directory.GetPath(directoryName);
			Directory.CreateDirectory(libraryDirectory);
			var file = Path.Combine(libraryDirectory, name + ".dll");
			File.WriteAllBytes(file, image);
			return file;
		}

		static AssemblyRefUser CreateReference(string name, string version, string culture) =>
			new(name, new Version(version), null, culture);

		// The resources of a program for a language are in a "satellite assembly": App.resources.dll in a directory
		// with the name of the culture. The runtime finds an assembly with a culture there, and so does the resolver.
		// Fixed in 9e081cff (the directory of a module) and in this commit (the other search paths): only the
		// directories themselves were searched.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void SatelliteAssemblyIsFoundInTheDirectoryOfItsCulture(bool inASearchPath) {
			var appFile = WriteLibrary("app", "DnlibTestApp", "1.0.0.0");
			string germanFile = WriteLibraryWithCulture(Path.Combine(inASearchPath ? "other" : "app", "de"), "DnlibTestApp.resources", "de");
			string frenchFile = WriteLibraryWithCulture(Path.Combine(inASearchPath ? "other" : "app", "fr"), "DnlibTestApp.resources", "fr");
			var resolver = inASearchPath ? CreateResolver(directory.GetPath("other")) : CreateResolver();
			try {
				using var app = ModuleDefMD.Load(appFile, resolver.DefaultModuleContext);
				// Only the directory of the reference's culture is searched. (This is asked first: an assembly with
				// the same name that was found before is the closest match of a reference with another culture.)
				Assert.Null(resolver.Resolve(CreateReference("DnlibTestApp.resources", "1.0.0.0", "es"), app));
				Assert.Null(resolver.Resolve(CreateReference("DnlibTestApp.resources2", "1.0.0.0", "de"), app));

				var german = resolver.Resolve(CreateReference("DnlibTestApp.resources", "1.0.0.0", "de"), app);
				var french = resolver.Resolve(CreateReference("DnlibTestApp.resources", "1.0.0.0", "fr"), app);

				Assert.Equal(germanFile, german?.ManifestModule!.Location);
				Assert.Equal("de", german!.Culture);
				Assert.Equal(frenchFile, french?.ManifestModule!.Location);
			}
			finally {
				DisposeAll(resolver);
			}
		}

		// A reference without a culture isn't searched in the directory of a culture
		[Fact]
		public void AssemblyWithoutACultureIsNotFoundInTheDirectoryOfACulture() {
			var appFile = WriteLibrary("app", "DnlibTestApp", "1.0.0.0");
			WriteLibraryWithCulture(Path.Combine("app", "de"), "DnlibTestApp.resources", "de");
			var resolver = CreateResolver();
			try {
				using var app = ModuleDefMD.Load(appFile, resolver.DefaultModuleContext);
				Assert.Null(resolver.Resolve(CreateReference("DnlibTestApp.resources", "1.0.0.0"), app));
				Assert.Null(resolver.Resolve(CreateReference("DnlibTestApp.resources", "1.0.0.0", "neutral"), app));
			}
			finally {
				DisposeAll(resolver);
			}
		}

		// A culture that can't be the name of a directory isn't used as one
		[Theory]
		[InlineData("..")]
		[InlineData("de/..")]
		[InlineData("de\\..\\de")]
		[InlineData("de;x")]
		public void CultureThatIsNotAWordIsNotADirectory(string culture) {
			var appFile = WriteLibrary("app", "DnlibTestApp", "1.0.0.0");
			WriteLibraryWithCulture(Path.Combine("app", "de"), "DnlibTestApp.resources", "de");
			WriteLibrary("", "DnlibTestApp.resources", "1.0.0.0");
			var resolver = CreateResolver();
			try {
				using var app = ModuleDefMD.Load(appFile, resolver.DefaultModuleContext);
				Assert.Null(resolver.Resolve(CreateReference("DnlibTestApp.resources", "1.0.0.0", culture), app));
			}
			finally {
				DisposeAll(resolver);
			}
		}

		// A .NET Framework application can list sub directories with its assemblies in its config file
		// (App.exe.config, <probing privatePath="...">). Only directories below the application are used.
		[Fact]
		public void AssemblyIsFoundInAPrivatePathOfTheConfigFile() {
			var libraryFile = WriteLibrary(Path.Combine("app", "lib"), LibraryName, "1.0.0.0");
			WriteLibrary("outside", LibraryName + "Outside", "1.0.0.0");
			WriteLibrary(Path.Combine("app", "not-listed"), LibraryName + "NotListed", "1.0.0.0");
			var appFile = WriteLibrary("app", "DnlibTestApp", "1.0.0.0");
			File.WriteAllText(appFile + ".config", @"<?xml version=""1.0""?>
<configuration>
  <runtime>
    <assemblyBinding xmlns=""urn:schemas-microsoft-com:asm.v1"">
      <probing privatePath=""missing;lib;..\outside"" />
    </assemblyBinding>
  </runtime>
</configuration>");
			var resolver = CreateResolver();
			try {
				using var app = ModuleDefMD.Load(appFile, resolver.DefaultModuleContext);
				var assembly = resolver.Resolve(CreateReference(LibraryName, "1.0.0.0"), app);

				Assert.NotNull(assembly);
				Assert.Equal(libraryFile, assembly.ManifestModule!.Location);
				Assert.Null(resolver.Resolve(CreateReference(LibraryName + "Outside", "1.0.0.0"), app));
				Assert.Null(resolver.Resolve(CreateReference(LibraryName + "NotListed", "1.0.0.0"), app));
			}
			finally {
				DisposeAll(resolver);
			}
		}

		// The directory of the application is still used if the config file can't be read
		[Fact]
		public void ConfigFileThatIsNotXmlIsIgnored() {
			var libraryFile = WriteLibrary("app", LibraryName, "1.0.0.0");
			var appFile = WriteLibrary("app", "DnlibTestApp", "1.0.0.0");
			File.WriteAllText(appFile + ".config", "<configuration><not closed>");
			var resolver = CreateResolver();
			try {
				using var app = ModuleDefMD.Load(appFile, resolver.DefaultModuleContext);
				var assembly = resolver.Resolve(CreateReference(LibraryName, "1.0.0.0"), app);

				Assert.NotNull(assembly);
				Assert.Equal(libraryFile, assembly.ManifestModule!.Location);
			}
			finally {
				DisposeAll(resolver);
			}
		}

		// By default, another version of the assembly is good enough
		[Fact]
		public void AnotherVersionIsUsedUnlessAnExactMatchIsRequired() {
			var file = WriteLibraryWithPublicKey("libs", LibraryName, "2.0.0.0");
			var resolver = CreateResolver(Path.GetDirectoryName(file)!);
			try {
				var assembly = resolver.Resolve(CreateReferenceWithToken(LibraryName, "1.0.0.0"), sourceModule: null);
				Assert.NotNull(assembly);
				Assert.Equal(new Version(2, 0, 0, 0), assembly.Version);
			}
			finally {
				DisposeAll(resolver);
			}

			var exactResolver = CreateResolver(Path.GetDirectoryName(file)!);
			exactResolver.FindExactMatch = true;
			try {
				Assert.Null(exactResolver.Resolve(CreateReferenceWithToken(LibraryName, "1.0.0.0"), sourceModule: null));
				Assert.NotNull(exactResolver.Resolve(CreateReferenceWithToken(LibraryName, "2.0.0.0"), sourceModule: null));
			}
			finally {
				DisposeAll(exactResolver);
			}
		}

		// The closest version is also looked for in the cache: a reference to a version that isn't found gets the
		// cached assembly
		[Fact]
		public void AReferenceToAnotherVersionGetsTheCachedAssembly() {
			var file = WriteLibraryWithPublicKey("libs", LibraryName, "2.0.0.0");
			var resolver = CreateResolver(Path.GetDirectoryName(file)!);
			try {
				var assembly = resolver.Resolve(CreateReferenceWithToken(LibraryName, "2.0.0.0"), sourceModule: null);
				Assert.NotNull(assembly);
				Assert.Same(assembly, resolver.Resolve(CreateReferenceWithToken(LibraryName, "3.0.0.0"), sourceModule: null));
			}
			finally {
				DisposeAll(resolver);
			}
		}

		// AUD-15: the name of an assembly is the name of its file and of a directory
		[Theory]
		[InlineData("Lib", true)]
		[InlineData("Lib.Core", true)]
		[InlineData("Lib..", true)]
		[InlineData(".", false)]
		[InlineData("..", false)]
		// .NET Framework removes the periods and spaces at the end of a name: these are the parent directory too
		[InlineData("...", false)]
		[InlineData(".. ", false)]
		[InlineData(". .", false)]
		[InlineData("a/b", false)]
		[InlineData(@"a\b", false)]
		[InlineData(@"..\Lib", false)]
		public void AssemblyNameMustBeAFileName(string name, bool isFileName) =>
			Assert.Equal(isFileName, PathUtils.IsFileName(name));

		// AUD-15: the culture and the name are part of a path in the GAC. A directory in them opened a file outside the
		// GAC, and on .NET Framework, an invalid path char threw. (There's only a GAC on Windows.)
		[Fact]
		public void CultureAndNameCantLeaveTheGac() {
			var file = WriteLibraryWithPublicKey("D_" + TestKey.Token!.ToString(), LibraryName, "1.0.0.0");
			var fileDirectory = Path.GetDirectoryName(Path.GetDirectoryName(file))!;
			// From the GAC directory to the root, then to the library's directory (the GAC and the temp directory are
			// on the same drive)
			var culture = "x" + string.Concat(Enumerable.Repeat(@"\..", 30)) + fileDirectory.Substring(Path.GetPathRoot(fileDirectory)!.Length - 1) + @"\D";
			var module = ModuleDefMD.Load(file);
			module.Assembly!.Culture = culture;
			module.Write(file + ".tmp");
			module.Dispose();
			File.Copy(file + ".tmp", file, overwrite: true);

			var resolver = new AssemblyResolver { UseGAC = true };
			try {
				var reference = CreateReferenceWithToken(LibraryName, "1.0.0.0");
				reference.Culture = culture;
				Assert.Null(resolver.Resolve(reference, sourceModule: null));
				reference.Culture = "a<b|c";
				Assert.Null(resolver.Resolve(reference, sourceModule: null));
				Assert.Null(resolver.Resolve(CreateReferenceWithToken("..", "1.0.0.0"), sourceModule: null));
				Assert.Null(resolver.Resolve(CreateReferenceWithToken("...", "1.0.0.0"), sourceModule: null));
				Assert.Null(resolver.Resolve(CreateReferenceWithToken("a<b|c", "1.0.0.0"), sourceModule: null));
			}
			finally {
				DisposeAll(resolver);
			}
		}

		// AUD-16: an assembly can be cached under a reference's name only (its own name was already in the cache, here
		// as a failed resolve). When a closer assembly was found after it, it was disposed since it wasn't cached
		// under its own name, though it was still returned from the cache.
		[Fact]
		public void CachedAssemblyIsNotDisposedWhenACloserOneIsFound() {
			var directoryA = directory.GetPath("a");
			var directoryB = directory.GetPath("b");
			Directory.CreateDirectory(directoryA);
			Directory.CreateDirectory(directoryB);
			var resolver = CreateResolver(directoryA, directoryB);
			try {
				Assert.Null(resolver.Resolve(CreateReferenceWithToken(LibraryName, "2.0.0.0"), sourceModule: null));
				WriteLibraryWithPublicKey("a", LibraryName, "2.0.0.0");
				var version2 = resolver.Resolve(CreateReferenceWithToken(LibraryName, "1.0.0.0"), sourceModule: null);
				Assert.NotNull(version2);
				Assert.Equal(new Version(2, 0, 0, 0), version2.Version);

				WriteLibraryWithPublicKey("b", LibraryName, "1.5.0.0");
				var version15 = resolver.Resolve(CreateReferenceWithToken(LibraryName, "1.4.0.0"), sourceModule: null);
				Assert.NotNull(version15);
				Assert.Equal(new Version(1, 5, 0, 0), version15.Version);

				Assert.Same(version2, resolver.Resolve(CreateReferenceWithToken(LibraryName, "1.0.0.0"), sourceModule: null));
				Assert.NotNull(((ModuleDefMD)version2.ManifestModule!).Metadata);
			}
			finally {
				DisposeAll(resolver);
			}
		}

		// Changed in this commit: a requested version number that is 65535 (or that the System.Version doesn't
		// have) has no value. The CLR takes an assembly with any number there and with any numbers after it, so
		// such an assembly is an exact match.
		[Theory]
		[InlineData("65535.65535.65535.65535", true)]
		[InlineData("65535.0.0.0", true)]
		[InlineData("1.65535.65535.65535", true)]
		[InlineData("1.2.65535.65535", true)]
		[InlineData("1.2", true)]
		[InlineData("1.2.65535.9", true)]
		[InlineData("1.2.3.65535", true)]
		[InlineData("1.2.3", true)]
		[InlineData("1.2.3.4", true)]
		[InlineData("2.65535.65535.65535", false)]
		[InlineData("1.3.65535.65535", false)]
		[InlineData("1.3", false)]
		[InlineData("1.2.4.65535", false)]
		[InlineData("1.2.3.5", false)]
		[InlineData("0.0.0.0", false)]
		public void VersionNumberWithoutValueMatchesAnyNumberExactly(string requestedVersion, bool expectedFound) {
			var file = WriteLibraryWithPublicKey("libs", LibraryName, "1.2.3.4");
			var resolver = CreateResolver(Path.GetDirectoryName(file)!);
			resolver.FindExactMatch = true;
			try {
				var assembly = resolver.Resolve(CreateReferenceWithToken(LibraryName, requestedVersion), sourceModule: null);
				Assert.Equal(expectedFound ? "1.2.3.4" : null, assembly?.Version.ToString());
			}
			finally {
				DisposeAll(resolver);
			}
		}

		[Fact]
		public void VersionNumberWithoutValueMatchesACachedAssemblyExactly() {
			var resolver = CreateResolver();
			resolver.FindExactMatch = true;
			var assembly = new AssemblyDefUser(LibraryName, new Version(1, 2, 3, 4), TestKey);
			resolver.AddToCache(assembly);

			Assert.Same(assembly, resolver.Resolve(CreateReferenceWithToken(LibraryName, "1.2.65535.65535"), sourceModule: null));
			Assert.Null(resolver.Resolve(CreateReferenceWithToken(LibraryName, "1.3.65535.65535"), sourceModule: null));
			Assert.Null(resolver.Resolve(CreateReferenceWithToken("Other", "1.2.65535.65535"), sourceModule: null));
		}

		// Only .NET Framework checks the Retargetable flag. Without a module, it's a reference of a .NET Framework module.
		[Theory]
		[InlineData(null, false)]
		[InlineData(".NETFramework,Version=v4.8", false)]
		[InlineData(".NETPortable,Version=v4.5,Profile=Profile259", false)]
		[InlineData(".NETCoreApp,Version=v8.0", true)]
		[InlineData("MonoAndroid,Version=v9.0", true)]
		public void OnlyNetFrameworkChecksTheRetargetableFlag(string? targetFramework, bool expectedFound) {
			using var module = targetFramework is null ? null : ModuleDefMD.Load(CSharpCompiler.Compile($"[assembly: System.Runtime.Versioning.TargetFramework(\"{targetFramework}\")]").Image);
			foreach (bool retargetable in new[] { false, true }) {
				var file = WriteLibraryWithPublicKey("libs" + retargetable, LibraryName, "1.2.3.4", retargetable);
				var resolver = CreateResolver(Path.GetDirectoryName(file)!);
				resolver.FindExactMatch = true;
				var reference = CreateReferenceWithToken(LibraryName, "1.2.3.4");
				reference.IsRetargetable = !retargetable;
				try {
					Assert.Equal(expectedFound, resolver.Resolve(reference, module) is not null);
					reference.IsRetargetable = retargetable;
					Assert.NotNull(resolver.Resolve(reference, module));
				}
				finally {
					DisposeAll(resolver);
				}
			}
		}

		// The public keys of Silverlight's (and Xamarin's) System.dll and of .NET Framework's
		static readonly PublicKey silverlightKey = new("00240000048000009400000006020000002400005253413100040000010001008D56C76F9E8649383049F383C44BE0EC204181822A6C31CF5EB7EF486944D032188EA1D3920763712CCB12D75FB77E9811149E6148E5D32FBAAB37611C1878DDC19E20EF135D0CB2CFF2BFEC3D115810C3D9069638FE4BE215DBF795861920E5AB6F7DB2E2CEEF136AC23D5DD2BF031700AEC232F6C6B1C785B4305C123B37AB");
		static readonly PublicKey ecmaKey = new("00000000000000000400000000000000");

		static AssemblyRefUser PortableSystemReference => new("System", new Version(2, 0, 5, 0), new PublicKeyToken("7cec85d7bea7798e")) { IsRetargetable = true };

		static ModuleDefMD CreatePortableLibrary() =>
			ModuleDefMD.Load(CSharpCompiler.Compile("[assembly: System.Runtime.Versioning.TargetFramework(\".NETPortable,Version=v4.0,Profile=Profile136\")]").Image);

		// A portable library's reference to System 2.0.5.0 is a reference to .NET Framework's System 4.0.0.0. If that isn't
		// found, it's the file of the application (Silverlight, Xamarin), or a reference assembly (it has the flag).
		[Theory]
		[InlineData(false, false)]
		[InlineData(false, true)]
		[InlineData(true, false)]
		[InlineData(true, true)]
		public void PortableLibraryUsesTheAssemblyOfTheApplicationIfNetFrameworksIsNotFound(bool findExactMatch, bool retargetable) {
			using var module = CreatePortableLibrary();
			var resolver = CreateResolver(Path.GetDirectoryName(WriteLibraryWithPublicKey("app", "System", "2.0.5.0", retargetable, silverlightKey))!);
			resolver.FindExactMatch = findExactMatch;
			try {
				var assembly = resolver.Resolve(PortableSystemReference, module);
				Assert.Equal("2.0.5.0", assembly?.Version.ToString());
				Assert.Same(assembly, resolver.Resolve(PortableSystemReference, module));
			}
			finally {
				DisposeAll(resolver);
			}
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void PortableLibraryUsesTheAssemblyOfNetFrameworkIfItIsFound(bool findExactMatch) {
			using var module = CreatePortableLibrary();
			var resolver = CreateResolver(Path.GetDirectoryName(WriteLibraryWithPublicKey("app", "System", "2.0.5.0", publicKey: silverlightKey))!,
				Path.GetDirectoryName(WriteLibraryWithPublicKey("framework", "System", "4.0.0.0", publicKey: ecmaKey))!);
			resolver.FindExactMatch = findExactMatch;
			try {
				Assert.Equal("4.0.0.0", resolver.Resolve(PortableSystemReference, module)?.Version.ToString());
			}
			finally {
				DisposeAll(resolver);
			}
		}

		// The application's file isn't cached with the name of .NET Framework's assembly
		[Fact]
		public void AssemblyOfNetFrameworkIsUsedIfItIsAddedAfterTheAssemblyOfTheApplicationWasFound() {
			using var module = CreatePortableLibrary();
			var resolver = CreateResolver(Path.GetDirectoryName(WriteLibraryWithPublicKey("app", "System", "2.0.5.0", publicKey: silverlightKey))!);
			resolver.FindExactMatch = true;
			try {
				Assert.Equal("2.0.5.0", resolver.Resolve(PortableSystemReference, module)?.Version.ToString());
				Assert.Null(resolver.Resolve(new AssemblyRefUser("System", new Version(4, 0, 0, 0), ecmaKey.Token), module));
				var system = new AssemblyDefUser("System", new Version(4, 0, 0, 0), ecmaKey);
				system.Modules.Add(new ModuleDefUser("System.dll"));
				Assert.True(resolver.AddToCache(system));
				Assert.Same(system, resolver.Resolve(PortableSystemReference, module));
			}
			finally {
				DisposeAll(resolver);
			}
		}

		// The CLR runs the application: it only loads .NET Framework's assembly
		[Fact]
		public void PortableLibraryOfANetFrameworkApplicationDoesNotUseAnAssemblyOfAnotherFramework() {
			using var module = CreatePortableLibrary();
			var appDirectory = Path.GetDirectoryName(WriteLibraryWithPublicKey("app", "System", "2.0.5.0", publicKey: silverlightKey))!;
			var appFile = Path.Combine(appDirectory, "app.exe");
			new ModuleDefUser("app.exe") { Kind = ModuleKind.Console, RuntimeVersion = dnlib.DotNet.MD.MDHeaderRuntimeVersion.MS_CLR_40 }.Write(appFile);
			var resolver = CreateResolver(appDirectory);
			resolver.FindExactMatch = true;
			resolver.SetApplication(appFile);
			Assert.Null(resolver.Resolve(PortableSystemReference, module));
		}

		// A name without a version was version 0.0.0.0, which no assembly matched exactly. It's a reference to
		// any version: its version is 65535.65535.65535.65535 ("no version"), it's never null.
		[Fact]
		public void NameWithoutAVersionMatchesAnyVersionExactly() {
			var resolver = CreateResolver();
			resolver.FindExactMatch = true;
			var assembly = new AssemblyDefUser(LibraryName, new Version(1, 2, 3, 4));
			resolver.AddToCache(assembly);
			var nameWithoutVersion = new AssemblyNameInfo { Name = LibraryName, Culture = "" };
			Assert.Equal(new Version(65535, 65535, 65535, 65535), nameWithoutVersion.Version);

			Assert.Same(assembly, resolver.Resolve(nameWithoutVersion, sourceModule: null));
			Assert.Null(resolver.Resolve(new AssemblyNameInfo { Name = "Other", Culture = "" }, sourceModule: null));
		}

		[Fact]
		public void TheVersionThatMatchesIsPreferred() {
			var oldFile = WriteLibraryWithPublicKey("old", LibraryName, "1.0.0.0");
			var newFile = WriteLibraryWithPublicKey("new", LibraryName, "2.0.0.0");
			var resolver = CreateResolver(Path.GetDirectoryName(oldFile)!, Path.GetDirectoryName(newFile)!);
			try {
				var assembly = resolver.Resolve(CreateReferenceWithToken(LibraryName, "2.0.0.0"), sourceModule: null);

				Assert.NotNull(assembly);
				Assert.Equal(newFile, assembly.ManifestModule!.Location);
			}
			finally {
				DisposeAll(resolver);
			}
		}

		// The CLR doesn't check the version of a reference without a public key (token): the assembly has no strong
		// name, and every version of it is the assembly. Changed in this commit: only the version of the reference
		// was an exact match.
		[Theory, InlineData(false), InlineData(true)]
		public void ReferenceWithoutAPublicKeyTokenIsAReferenceToAnyVersion(bool findExactMatch) {
			var oldFile = WriteLibrary("old", LibraryName, "1.0.0.0");
			var newFile = WriteLibrary("new", LibraryName, "2.0.0.0");
			var resolver = CreateResolver(Path.GetDirectoryName(oldFile)!, Path.GetDirectoryName(newFile)!);
			resolver.FindExactMatch = findExactMatch;
			try {
				// The first file that's found, like the CLR
				var assembly = resolver.Resolve(CreateReference(LibraryName, "2.0.0.0"), sourceModule: null);
				Assert.NotNull(assembly);
				Assert.Equal(oldFile, assembly.ManifestModule!.Location);
				// And it's the assembly of every other version
				Assert.Same(assembly, resolver.Resolve(CreateReference(LibraryName, "3.0.0.0"), sourceModule: null));
				Assert.Null(resolver.Resolve(CreateReference(LibraryName + "2", "1.0.0.0"), sourceModule: null));
			}
			finally {
				DisposeAll(resolver);
			}
		}

		[Fact]
		public void ReferenceWithoutAPublicKeyTokenIsNotAReferenceToAnAssemblyWithAPublicKey() {
			var file = WriteLibraryWithPublicKey("libs", LibraryName, "1.0.0.0");
			var resolver = CreateResolver(Path.GetDirectoryName(file)!);
			resolver.FindExactMatch = true;
			try {
				Assert.Null(resolver.Resolve(CreateReference(LibraryName, "1.0.0.0"), sourceModule: null));
			}
			finally {
				DisposeAll(resolver);
			}
		}

		[Fact]
		public void CachedAssemblyIsFoundThroughAReferenceWithoutAPublicKeyTokenAndAnotherVersion() {
			var resolver = CreateResolver();
			resolver.FindExactMatch = true;
			var assembly = new AssemblyDefUser(LibraryName, new Version(1, 2, 3, 4));
			assembly.Modules.Add(new ModuleDefUser("Cached.dll"));
			resolver.AddToCache(assembly);
			var otherVersion = CreateReference(LibraryName, "9.0.0.0");

			Assert.Same(assembly, resolver.Resolve(otherVersion, sourceModule: null));
			// Fixed in this commit: with FindExactMatch, Remove() only removed the assembly's own name
			Assert.True(resolver.Remove(assembly));
			Assert.Null(resolver.Resolve(otherVersion, sourceModule: null));
		}

		[Fact]
		public void AssemblyAddedToTheCacheIsReturned() {
			var resolver = CreateResolver();
			var module = new ModuleDefUser("Cached.dll");
			var assembly = new AssemblyDefUser("DnlibTestCached", new Version(1, 0, 0, 0));
			assembly.Modules.Add(module);

			Assert.True(resolver.AddToCache(assembly));
			// It's already there
			Assert.True(resolver.AddToCache(module));
			// Another assembly with the same name isn't added
			var sameName = new AssemblyDefUser("DnlibTestCached", new Version(1, 0, 0, 0));
			sameName.Modules.Add(new ModuleDefUser("Cached.dll"));
			Assert.False(resolver.AddToCache(sameName));
			Assert.False(resolver.AddToCache((AssemblyDef?)null));

			Assert.Same(assembly, resolver.Resolve(CreateReference("DnlibTestCached", "1.0.0.0"), sourceModule: null));
			Assert.True(resolver.Remove(assembly));
			Assert.False(resolver.Remove(assembly));
			Assert.Null(resolver.Resolve(CreateReference("DnlibTestCached", "1.0.0.0"), sourceModule: null));
		}

		// Fixed in 239c0443: an assembly that was found for a reference with another version is in the cache
		// under both names. Remove() only removed the assembly's own name, so the reference still found it.
		[Fact]
		public void RemovedAssemblyIsNotFoundThroughAReferenceWithAnotherVersion() {
			var resolver = CreateResolver();
			var assembly = new AssemblyDefUser("DnlibTestCached", new Version(2, 0, 0, 0));
			assembly.Modules.Add(new ModuleDefUser("Cached.dll"));
			resolver.AddToCache(assembly);
			var otherVersion = CreateReference("DnlibTestCached", "1.0.0.0");
			Assert.Same(assembly, resolver.Resolve(otherVersion, sourceModule: null));

			Assert.True(resolver.Remove(assembly));

			Assert.Null(resolver.Resolve(otherVersion, sourceModule: null));
			Assert.DoesNotContain(resolver.GetCachedAssemblies(), a => a is not null);
		}

		[Fact]
		public void ClearRemovesAllAssemblies() {
			var resolver = CreateResolver();
			var assembly = new AssemblyDefUser("DnlibTestCached", new Version(1, 0, 0, 0));
			assembly.Modules.Add(new ModuleDefUser("Cached.dll"));
			resolver.AddToCache(assembly);

			resolver.Clear();

			Assert.Empty(resolver.GetCachedAssemblies());
			Assert.Null(resolver.Resolve(CreateReference("DnlibTestCached", "1.0.0.0"), sourceModule: null));
		}

		// A reference is resolved through the module's context
		[Fact]
		public void TypeRefIsResolvedThroughTheModulesAssemblyResolver() {
			var libraryFile = WriteLibrary("libs", LibraryName, "1.0.0.0");
			var resolver = CreateResolver(Path.GetDirectoryName(libraryFile)!);
			try {
				var module = new ModuleDefUser("User.dll") { Context = resolver.DefaultModuleContext };
				new AssemblyDefUser("DnlibTestUser").Modules.Add(module);
				var typeRef = new TypeRefUser(module, string.Empty, "LibraryClass", CreateReference(LibraryName, "1.0.0.0"));

				var typeDef = typeRef.Resolve();

				Assert.NotNull(typeDef);
				Assert.Equal(libraryFile, typeDef.Module!.Location);
				Assert.Null(new TypeRefUser(module, string.Empty, "MissingClass", CreateReference(LibraryName, "1.0.0.0")).Resolve());
			}
			finally {
				DisposeAll(resolver);
			}
		}

		// A file with the assembly's name that isn't a .NET file is skipped
		[Fact]
		public void AFileThatIsNotAnAssemblyIsSkipped() {
			var libraryDirectory = directory.GetPath("notanassembly");
			Directory.CreateDirectory(libraryDirectory);
			File.WriteAllBytes(Path.Combine(libraryDirectory, "DnlibTestNotAnAssembly.dll"), [1, 2, 3, 4]);
			var resolver = CreateResolver(libraryDirectory);

			Assert.Null(resolver.Resolve(CreateReference("DnlibTestNotAnAssembly", "1.0.0.0"), sourceModule: null));
		}

		// Counts how often the search paths of a module are read, they should be cached
		sealed class CountingResolver : AssemblyResolver {
			public readonly List<ModuleDef?> Modules = [];
			public bool KeepModules = true;

			protected override IEnumerable<string> GetModuleSearchPaths(ModuleDef? module) {
				Modules.Add(KeepModules ? module : null);
				return base.GetModuleSearchPaths(module);
			}
		}

		int ReadCount(CountingResolver resolver, ModuleDef? module) {
			resolver.Modules.Clear();
			for (int i = 0; i < 2; i++)
				Assert.Null(resolver.Resolve(CreateReference("Missing" + (missingIndex++).ToString(System.Globalization.CultureInfo.InvariantCulture), "1.0.0.0"), module));
			Assert.All(resolver.Modules, a => Assert.Same(module, a));
			return resolver.Modules.Count;
		}
		int missingIndex;

		[Fact]
		public void SearchPathsOfAModuleAreReadAgainAfterTheResolverWasChanged() {
			using var module = ModuleDefMD.Load(WriteLibrary("a", LibraryName, "1.0.0.0"));
			var resolver = new CountingResolver { UseGAC = false };
			var otherResolver = new CountingResolver { UseGAC = false };
			foreach (var sourceModule in new[] { module, null }) {
				Assert.Equal(1, ReadCount(resolver, sourceModule));
				Assert.Equal(0, ReadCount(resolver, sourceModule));

				resolver.Clear();
				Assert.Equal(1, ReadCount(resolver, sourceModule));
				resolver.AddToCache(module);
				Assert.Equal(0, ReadCount(resolver, sourceModule));
				resolver.Remove(module);
				Assert.Equal(1, ReadCount(resolver, sourceModule));
				resolver.ApplicationBase = directory.GetPath("a");
				Assert.Equal(1, ReadCount(resolver, sourceModule));
				resolver.ApplicationBase = null;
				Assert.Equal(1, ReadCount(resolver, sourceModule));
				Assert.Equal(0, ReadCount(resolver, sourceModule));

				// Another resolver can have other paths
				Assert.Equal(1, ReadCount(otherResolver, sourceModule));
				Assert.Equal(0, ReadCount(otherResolver, sourceModule));
			}
		}

		// The resolver kept every module alive that needed a reference, until Clear() was called (or Remove(), but only if it's a
		// manifest module)
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ModuleWithAReferenceIsNotKeptAlive(bool isNetModule) {
			var main = new ModuleDefUser("Main.dll") { Kind = ModuleKind.Dll };
			new AssemblyDefUser("Main", new Version(1, 0, 0, 0)).Modules.Add(main);
			var other = new ModuleDefUser("Other.netmodule") { Kind = ModuleKind.NetModule };
			other.Write(directory.GetPath("Other.netmodule"));
			main.ExportedTypes.Add(new ExportedTypeUser(main, 0, "Ns", "Type", TypeAttributes.Public, new FileDefUser("Other.netmodule", dnlib.DotNet.FileAttributes.ContainsMetadata, null)));
			var fileName = directory.GetPath("Main.dll");
			main.Write(fileName);

			var resolver = new CountingResolver { UseGAC = false, KeepModules = false };
			var weakRef = UseResolver(resolver, fileName, isNetModule);
			for (int i = 0; i < 3; i++) {
				GC.Collect();
				GC.WaitForPendingFinalizers();
			}
			// Mono's GC can find an old reference on the stack
			if (!TestRuntime.IsMono)
				Assert.False(weakRef.IsAlive);
			GC.KeepAlive(resolver);
		}

		// Not inlined: no reference to the module may be left on the stack of the caller
		[MethodImpl(MethodImplOptions.NoInlining)]
		static WeakReference UseResolver(CountingResolver resolver, string fileName, bool isNetModule) {
			using var mainModule = ModuleDefMD.Load(fileName, new ModuleContext(resolver));
			using var otherModule = mainModule.Assembly!.Modules[1];
			var module = isNetModule ? otherModule : mainModule;
			Assert.Equal(isNetModule ? "Other.netmodule" : "Main.dll", module.Name.String);
			Assert.Null(resolver.Resolve(CreateReference("Missing", "1.0.0.0"), module));
			Assert.Single(resolver.Modules);
			return new WeakReference(module);
		}

		sealed class PrivatePathsResolver : AssemblyResolver {
			public IEnumerable<string> GetPrivatePaths(ModuleDef? module) => GetModulePrivateSearchPaths(module);
		}

		// A module that wasn't read from a file, or that isn't in an assembly, has no private search paths
		[Fact]
		public void AModuleWithoutAFileOrAnAssemblyHasNoPrivateSearchPaths() {
			var resolver = new PrivatePathsResolver();
			var inAssembly = new ModuleDefUser("InAssembly.dll");
			new AssemblyDefUser("InAssembly").Modules.Add(inAssembly);

			Assert.Empty(resolver.GetPrivatePaths(null));
			Assert.Empty(resolver.GetPrivatePaths(new ModuleDefUser("NoAssembly.dll")));
			Assert.Empty(resolver.GetPrivatePaths(inAssembly));
		}

		// On Mono, the prefix is found from the corlib's file name, eg. /usr/lib/mono/4.5/mscorlib.dll -> /usr.
		// It's done in the static constructor, a corlib with another file name must not make it throw.
		[Fact]
		public void GetMonoPrefix_returns_the_directory_four_levels_up() {
			var root = Path.GetPathRoot(Path.GetTempPath())!;
			var usr = Path.Combine(root, "usr");
			Assert.Equal(usr, AssemblyResolver.GetMonoPrefix(Path.Combine(usr, "lib", "mono", "4.5", "mscorlib.dll")));
			Assert.Equal(root, AssemblyResolver.GetMonoPrefix(Path.Combine(root, "lib", "mono", "4.5", "mscorlib.dll")));
		}

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		[InlineData("<Unknown>")]
		[InlineData("mscorlib.dll")]
		public void GetMonoPrefix_is_null_if_the_corlib_has_no_directory(string? corLibFilename) =>
			Assert.Null(AssemblyResolver.GetMonoPrefix(corLibFilename));

		[Fact]
		public void GetMonoPrefix_is_null_if_the_corlib_is_less_than_four_directories_deep() {
			var root = Path.GetPathRoot(Path.GetTempPath())!;
			Assert.Null(AssemblyResolver.GetMonoPrefix(Path.Combine(root, "mono", "4.5", "mscorlib.dll")));
			Assert.Null(AssemblyResolver.GetMonoPrefix(Path.Combine(root, "mscorlib.dll")));
		}
	}
}
