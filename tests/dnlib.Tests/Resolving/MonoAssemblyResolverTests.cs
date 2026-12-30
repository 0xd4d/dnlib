// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// On Mono, <see cref="AssemblyResolver"/> also looks in the GAC of every Mono prefix (the prefix of the
	/// running Mono and the ones in <c>MONO_GAC_PREFIX</c>), in the version directories of the prefixes
	/// (eg. <c>lib/mono/4.5/Facades</c>) and in the directories in <c>MONO_PATH</c>. It reads the environment
	/// variables once, in its static constructor, so they must be set before the test process starts:
	/// tests/test-mono-resolver.sh creates the directories, sets the variables and runs these tests on Mono.
	/// The tests are skipped if the tests run some other way.
	/// </summary>
	public sealed class MonoAssemblyResolverTests : IDisposable {
		// Set by test-mono-resolver.sh: the directory with the prefixes and the MONO_PATH directory
		const string RootVariable = "DNLIB_TEST_MONO_RESOLVER_DIR";

		// A prefix in MONO_GAC_PREFIX that has a GAC and version directories
		static string Prefix => Path.Combine(Root, "prefix");
		static string PrefixGac => Path.Combine(Prefix, "lib", "mono", "gac");
		static string MonoPath => Path.Combine(Root, "path");
		static string Root => Environment.GetEnvironmentVariable(RootVariable)!;

		// The tests use other names so the resolver can't find an assembly of an earlier test
		static readonly PublicKey TestKey = new([.. Enumerable.Range(0, 160).Select(i => (byte)i)]);
		const string Version = "1.2.3.4";

		readonly List<string> writtenFiles = [];

		public MonoAssemblyResolverTests() =>
			Assert.SkipUnless(Type.GetType("Mono.Runtime") is not null && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RootVariable)),
				"Needs Mono and the directories of tests/test-mono-resolver.sh");

		public void Dispose() {
			foreach (var file in writtenFiles) {
				try {
					File.Delete(file);
				}
				catch (IOException) {
				}
				catch (UnauthorizedAccessException) {
				}
			}
		}

		// Writes an assembly with the test key to 'directory'
		string WriteLibrary(string directory, string name) {
			var module = new ModuleDefUser(name + ".dll") { Kind = ModuleKind.Dll };
			var assembly = new AssemblyDefUser(name, new Version(Version), TestKey);
			assembly.Modules.Add(module);
			Directory.CreateDirectory(directory);
			var file = Path.Combine(directory, name + ".dll");
			module.Write(file);
			writtenFiles.Add(file);
			return file;
		}

		// The directory of an assembly in a GAC: gac/name/version__token
		static string GetGacDirectory(string gac, string name) =>
			Path.Combine(Path.Combine(gac, name), $"{Version}__{TestKey.Token}");

		static AssemblyRefUser CreateReference(string name, string version = Version) =>
			new(name, new Version(version), TestKey.Token);

		// Resolves the reference and returns the file that was found, or null
		static string? Resolve(AssemblyResolver resolver, IAssembly reference, ModuleDef? sourceModule = null) {
			resolver.DefaultModuleContext = new ModuleContext(resolver);
			try {
				var assembly = resolver.Resolve(reference, sourceModule);
				return assembly?.ManifestModule!.Location;
			}
			finally {
				// The resolver keeps the files open
				foreach (var module in resolver.GetCachedAssemblies().Where(a => a is not null).Distinct().SelectMany(a => a.Modules).ToList())
					module.Dispose();
				resolver.Clear();
			}
		}

		[Theory, InlineData(false), InlineData(true)]
		public void AssemblyIsFoundInTheGacOfAPrefixInMonoGacPrefix(bool findExactMatch) {
			const string name = "DnlibMonoGacLibrary";
			var file = WriteLibrary(GetGacDirectory(PrefixGac, name + findExactMatch), name + findExactMatch);

			var found = Resolve(new AssemblyResolver { FindExactMatch = findExactMatch }, CreateReference(name + findExactMatch));

			Assert.Equal(file, found);
		}

		// MONO_GAC_PREFIX has two prefixes that only differ in case. (It's the same directory if the file system isn't case sensitive.)
		[Fact]
		public void NamesOfPrefixesCanDifferOnlyInCase() {
			const string name = "DnlibMonoGacLibraryUpperCasePrefix";
			var gac = Path.Combine(Path.Combine(Path.Combine(Path.Combine(Root, "PREFIX"), "lib"), "mono"), "gac");
			var file = WriteLibrary(GetGacDirectory(gac, name), name);

			var found = Resolve(new AssemblyResolver(), CreateReference(name));

			Assert.Equal(file, found, ignoreCase: true);
		}

		// The source module decides which GAC is searched first; Mono's GACs are used for every module
		[Fact]
		public void AssemblyIsFoundInTheGacOfAPrefixForAModule() {
			const string name = "DnlibMonoGacLibraryForModule";
			var file = WriteLibrary(GetGacDirectory(PrefixGac, name), name);
			using var sourceModule = new ModuleDefUser("Source.dll") { RuntimeVersion = "v4.0.30319" };

			var found = Resolve(new AssemblyResolver(), CreateReference(name), sourceModule);

			Assert.Equal(file, found);
		}

		[Theory]
		[InlineData("4.5", false)]
		[InlineData("4.5", true)]
		[InlineData("4.5/Facades", false)]
		[InlineData("4.5/Facades", true)]
		[InlineData("2.0-api", false)]
		[InlineData("2.0-api", true)]
		public void AssemblyIsFoundInAVersionDirectoryOfAPrefix(string versionDirectory, bool findExactMatch) {
			var name = $"DnlibMonoVersionDirLibrary{versionDirectory.Replace("/", "").Replace(".", "").Replace("-", "")}{findExactMatch}";
			var directory = Path.Combine(Path.Combine(Prefix, "lib"), "mono");
			foreach (var part in versionDirectory.Split('/'))
				directory = Path.Combine(directory, part);
			var file = WriteLibrary(directory, name);

			var found = Resolve(new AssemblyResolver { FindExactMatch = findExactMatch }, CreateReference(name));

			Assert.Equal(file, found);
		}

		[Theory, InlineData(false), InlineData(true)]
		public void AssemblyIsFoundInADirectoryInMonoPath(bool findExactMatch) {
			var name = "DnlibMonoPathLibrary" + findExactMatch;
			var file = WriteLibrary(MonoPath, name);

			var found = Resolve(new AssemblyResolver { FindExactMatch = findExactMatch }, CreateReference(name));

			Assert.Equal(file, found);
		}

		// Mono searches MONO_PATH before the GAC. Fixed in this commit: the GAC was searched first
		[Theory, InlineData(false), InlineData(true)]
		public void MonoPathIsSearchedBeforeTheGac(bool findExactMatch) {
			var name = "DnlibMonoPathAndGacLibrary" + findExactMatch;
			WriteLibrary(GetGacDirectory(PrefixGac, name), name);
			var file = WriteLibrary(MonoPath, name);

			var found = Resolve(new AssemblyResolver { FindExactMatch = findExactMatch }, CreateReference(name));

			Assert.Equal(file, found);
		}

		// A file in a version directory or in MONO_PATH has no version in its path: the version of the
		// assembly decides if it's the wanted one
		[Theory, InlineData(false), InlineData(true)]
		public void OtherVersionInMonoPathIsOnlyFoundWithoutFindExactMatch(bool findExactMatch) {
			var name = "DnlibMonoPathOtherVersion" + findExactMatch;
			var file = WriteLibrary(MonoPath, name);

			var found = Resolve(new AssemblyResolver { FindExactMatch = findExactMatch, EnableFrameworkRedirect = false },
				CreateReference(name, "1.2.3.5"));

			if (findExactMatch)
				Assert.Null(found);
			else
				Assert.Equal(file, found);
		}

		// Mono's directories are part of the GAC
		[Fact]
		public void MonoDirectoriesAreNotSearchedIfTheGacIsDisabled() {
			const string name = "DnlibMonoNoGac";
			WriteLibrary(MonoPath, name);
			WriteLibrary(GetGacDirectory(PrefixGac, name), name);

			Assert.Null(Resolve(new AssemblyResolver { UseGAC = false }, CreateReference(name)));
		}

		[Theory, InlineData(false), InlineData(true)]
		public void AssemblyThatIsNowhereIsNotFound(bool findExactMatch) =>
			Assert.Null(Resolve(new AssemblyResolver { FindExactMatch = findExactMatch }, CreateReference("DnlibMonoMissingLibrary")));

		// A name that isn't a valid file name doesn't throw, the assembly isn't found. (It isn't looked for: Mono
		// throws if the name is checked, before the GAC and Mono's directories are searched.)
		[Theory, InlineData(false), InlineData(true)]
		public void AssemblyWithAnInvalidFileNameIsNotFound(bool findExactMatch) =>
			Assert.Null(Resolve(new AssemblyResolver { FindExactMatch = findExactMatch }, CreateReference("Dnlib\0Mono")));

		// Mono throws if a path has an invalid char (only '\0'), .NET doesn't: the prefix is then null
		[Fact]
		public void MonoPrefixIsNullIfTheCorLibPathHasAnInvalidChar() =>
			Assert.Null(AssemblyResolver.GetMonoPrefix("/usr/lib/mono\0/4.5/mscorlib.dll"));

		// The GAC and the version directories of the Mono that runs the tests are searched too
		[Fact]
		public void AssemblyIsFoundInTheGacOfTheRunningMono() {
			var corLib = Resolve(new AssemblyResolver(), new AssemblyNameInfo("System, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"));

			Assert.NotNull(corLib);
			Assert.DoesNotContain(Root, corLib, StringComparison.Ordinal);
		}

		[Fact]
		public void FacadeIsFoundInTheVersionDirectoryOfTheRunningMono() {
			// The version directory has no Facades directory if the facades aren't installed
			var facades = Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "Facades");
			Assert.SkipUnless(File.Exists(Path.Combine(facades, "System.Runtime.dll")), "Mono's facades aren't installed");

			var found = Resolve(new AssemblyResolver { FindExactMatch = false }, new AssemblyNameInfo("System.Runtime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a"));

			Assert.NotNull(found);
		}
	}
}
