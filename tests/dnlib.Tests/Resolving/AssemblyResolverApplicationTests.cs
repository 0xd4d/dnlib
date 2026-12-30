// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.PE;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// <see cref="AssemblyResolver"/> can resolve like the CLR does it in a process of a .NET Framework application
	/// (<see cref="AssemblyResolver.SetApplication(string)"/>): every reference is searched for in the application's
	/// directory, and the application's config file (<c>app.exe.config</c>) can redirect a reference to another
	/// version (<c>&lt;bindingRedirect&gt;</c>), tell where an assembly's file is (<c>&lt;codeBase&gt;</c>) and add
	/// directories (<c>&lt;probing&gt;</c>). The tests write small assemblies and config files to a temporary directory.
	/// </summary>
	public sealed class AssemblyResolverApplicationTests : IDisposable {
		readonly TempDirectory directory = new();
		readonly List<AssemblyResolver> resolvers = [];
		readonly List<ModuleDefMD> modules = [];

		// Not a real key: the resolver only compares public key tokens
		static readonly PublicKey Key = new([.. Enumerable.Range(0, 160).Select(i => (byte)i)]);
		static string Token => Key.Token!.ToString();

		const string Ns = " xmlns=\"urn:schemas-microsoft-com:asm.v1\"";

		public void Dispose() {
			// The resolvers keep the files open
			foreach (var module in modules)
				module.Dispose();
			foreach (var resolver in resolvers) {
				foreach (var assembly in resolver.GetCachedAssemblies().Distinct().ToList()) {
					foreach (var module in assembly.Modules)
						module.Dispose();
				}
				resolver.Clear();
			}
			directory.Dispose();
		}

		// Writes an assembly to the directory 'directoryName' and returns its file
		// cpu: "msil" (any CPU), "amd64" or "x86"
		string Write(string directoryName, string name, string version, bool strongName, bool exe = false, string runtimeVersion = MDHeaderRuntimeVersion.MS_CLR_40, string cpu = "msil") {
			var fileName = name + (exe ? ".exe" : ".dll");
			var module = new ModuleDefUser(fileName) { Kind = exe ? ModuleKind.Console : ModuleKind.Dll, RuntimeVersion = runtimeVersion };
			if (cpu == "amd64")
				module.Machine = Machine.AMD64;
			else if (cpu == "x86")
				module.Is32BitRequired = true;
			var assembly = new AssemblyDefUser(name, new Version(version), strongName ? Key : null);
			assembly.Modules.Add(module);
			var fileDirectory = directory.GetPath(directoryName);
			Directory.CreateDirectory(fileDirectory);
			var file = Path.Combine(fileDirectory, fileName);
			module.Write(file);
			return file;
		}

		string WriteApp(string runtimeVersion = MDHeaderRuntimeVersion.MS_CLR_40) => Write("app", "App", "1.0.0.0", strongName: false, exe: true, runtimeVersion: runtimeVersion);

		// Writes the application's config file: the elements are the content of <assemblyBinding>
		static void WriteConfig(string appFile, string assemblyBindingContent, string assemblyBindingAttributes = Ns) =>
			File.WriteAllText(appFile + ".config", "<?xml version=\"1.0\"?>\n<configuration><runtime><assemblyBinding" + assemblyBindingAttributes + ">" +
				assemblyBindingContent + "</assemblyBinding></runtime></configuration>");

		static string DependentAssembly(string name, bool strongName, string content) =>
			$"<dependentAssembly><assemblyIdentity name=\"{name}\"{(strongName ? $" publicKeyToken=\"{Token}\"" : "")} culture=\"neutral\" />{content}</dependentAssembly>";

		static string Redirect(string oldVersion, string newVersion) => $"<bindingRedirect oldVersion=\"{oldVersion}\" newVersion=\"{newVersion}\" />";

		static string CodeBase(string version, string href) => $"<codeBase version=\"{version}\" href=\"{href}\" />";

		// A resolver that doesn't use the GAC and that only finds the version it's asked for (after a redirect)
		AssemblyResolver CreateResolver(string? appFile, bool findExactMatch = true) {
			var resolver = new AssemblyResolver { UseGAC = false, FindExactMatch = findExactMatch };
			resolver.DefaultModuleContext = new ModuleContext(resolver);
			if (appFile is not null)
				resolver.SetApplication(appFile);
			resolvers.Add(resolver);
			return resolver;
		}

		ModuleDefMD Load(string file, AssemblyResolver resolver) {
			var module = ModuleDefMD.Load(file, resolver.DefaultModuleContext);
			modules.Add(module);
			return module;
		}

		static IAssembly Reference(string name, string version, bool strongName) =>
			new AssemblyRefUser(name, new Version(version), strongName ? Key.Token : null);

		static string? Resolve(AssemblyResolver resolver, IAssembly reference, ModuleDef? sourceModule = null) =>
			resolver.Resolve(reference, sourceModule)?.ManifestModule!.Location;

		[Fact]
		public void SetApplication_sets_the_directory_the_config_file_and_the_process_architecture() {
			var appFile = WriteApp();
			var resolver = CreateResolver(null);
			Assert.Null(resolver.ApplicationBase);
			Assert.Null(resolver.ConfigurationFile);
			Assert.Null(resolver.Is64BitProcess);

			resolver.SetApplication(appFile);

			Assert.Equal(Path.GetDirectoryName(appFile), resolver.ApplicationBase);
			Assert.Equal(appFile + ".config", resolver.ConfigurationFile);
			// An application for any CPU
			Assert.True(resolver.Is64BitProcess);
		}

		[Fact]
		public void SetApplication_with_a_module_is_the_same_as_with_its_file() {
			var appFile = WriteApp();
			var resolver = CreateResolver(null);

			resolver.SetApplication(Load(appFile, resolver));

			Assert.Equal(Path.GetDirectoryName(appFile), resolver.ApplicationBase);
			Assert.Equal(appFile + ".config", resolver.ConfigurationFile);
			Assert.True(resolver.Is64BitProcess);
		}

		// Only the process architecture is known. It was a bug: the application was removed.
		[Fact]
		public void SetApplication_with_a_module_without_a_file_keeps_the_application() {
			var appFile = WriteApp();
			var resolver = CreateResolver(appFile);

			resolver.SetApplication(new ModuleDefUser("x.exe") { Machine = Machine.I386, Is32BitRequired = true });

			Assert.Equal(Path.GetDirectoryName(appFile), resolver.ApplicationBase);
			Assert.Equal(appFile + ".config", resolver.ConfigurationFile);
			Assert.False(resolver.Is64BitProcess);
		}

		[Fact]
		public void SetApplication_throws_if_the_argument_is_null() {
			var resolver = CreateResolver(null);

			Assert.Throws<ArgumentNullException>(() => resolver.SetApplication((string)null!));
			Assert.Throws<ArgumentNullException>(() => resolver.SetApplication((ModuleDef)null!));
		}

		// A file that doesn't exist or that isn't an assembly is still an application's file
		[Fact]
		public void SetApplication_with_a_file_that_cannot_be_read_does_not_know_the_process_architecture() {
			var file = directory.GetPath("NotAnAssembly.exe");
			File.WriteAllText(file, "text");
			var resolver = CreateResolver(null);

			resolver.SetApplication(file);
			Assert.Equal(directory.Path, resolver.ApplicationBase);
			Assert.Null(resolver.Is64BitProcess);

			resolver.SetApplication(directory.GetPath("Missing.exe"));
			Assert.Equal(directory.GetPath("Missing.exe.config"), resolver.ConfigurationFile);
			Assert.Null(resolver.Is64BitProcess);
		}

		// A relative path is a full path when it's set: the current directory can change before the file is read
		[Fact]
		public void Relative_paths_are_made_full_paths_when_they_are_set() {
			var resolver = CreateResolver(null);

			resolver.ConfigurationFile = "some.exe.config";
			resolver.ApplicationBase = "somedir";

			Assert.Equal(Path.GetFullPath("some.exe.config"), resolver.ConfigurationFile);
			Assert.Equal(Path.GetFullPath("somedir"), resolver.ApplicationBase);

			resolver.ConfigurationFile = null;
			resolver.ApplicationBase = null;
			Assert.Null(resolver.ConfigurationFile);
			Assert.Null(resolver.ApplicationBase);
		}

		[Theory]
		[InlineData("0.9.0.0", false)]
		[InlineData("1.0.0.0", true)]
		[InlineData("1.2.3.4", true)]
		[InlineData("1.5.0.0", true)]
		[InlineData("1.5.0.1", false)]
		[InlineData("2.0.0.0", true)]
		public void Reference_with_a_version_of_a_binding_redirect_gets_the_new_version(string version, bool expectedFound) {
			var appFile = WriteApp();
			var library = Write("app", "Lib", "2.0.0.0", strongName: true);
			// The name and the token are compared without case
			WriteConfig(appFile, $"<dependentAssembly><assemblyIdentity name=\"lib\" publicKeyToken=\"{Token.ToUpperInvariant()}\" culture=\"neutral\" />" +
				Redirect("1.0.0.0-1.5.0.0", "2.0.0.0") + "</dependentAssembly>");
			var resolver = CreateResolver(appFile);

			Assert.Equal(expectedFound ? library : null, Resolve(resolver, Reference("Lib", version, strongName: true)));
		}

		// The CLR doesn't check the version of an assembly without a strong name, and doesn't redirect a reference to
		// it: the first file that's found is used
		[Fact]
		public void Reference_without_a_public_key_token_is_not_redirected() {
			var appFile = WriteApp();
			var library1 = Write("app", "Lib", "1.0.0.0", strongName: false);
			Write(Path.Combine("app", "v2"), "Lib", "2.0.0.0", strongName: false);
			WriteConfig(appFile, "<probing privatePath=\"v2\" />" + DependentAssembly("Lib", strongName: false, Redirect("3.0.0.0", "2.0.0.0")) +
				DependentAssembly("Lib", strongName: true, Redirect("3.0.0.0", "2.0.0.0")));
			var resolver = CreateResolver(appFile);

			Assert.Equal(library1, Resolve(resolver, Reference("Lib", "3.0.0.0", strongName: false)));
		}

		[Fact]
		public void Redirect_of_an_assembly_with_another_public_key_token_or_culture_is_not_used() {
			var appFile = WriteApp();
			Write("app", "Lib", "2.0.0.0", strongName: true);
			WriteConfig(appFile,
				"<dependentAssembly><assemblyIdentity name=\"Lib\" publicKeyToken=\"0123456789abcdef\" />" + Redirect("1.0.0.0", "2.0.0.0") + "</dependentAssembly>" +
				$"<dependentAssembly><assemblyIdentity name=\"Lib\" publicKeyToken=\"{Token}\" culture=\"de\" />" + Redirect("1.0.0.0", "2.0.0.0") + "</dependentAssembly>" +
				"<dependentAssembly><assemblyIdentity name=\"Lib\" publicKeyToken=\"not a token\" />" + Redirect("1.0.0.0", "2.0.0.0") + "</dependentAssembly>");
			var resolver = CreateResolver(appFile);

			Assert.Null(Resolve(resolver, Reference("Lib", "1.0.0.0", strongName: true)));
		}

		// 65535 is a number like any other in a config file (in an assembly reference it's "no value"), and a number
		// that's missing is 0. It was a bug: such a redirect was ignored.
		[Theory]
		[InlineData("0.0.0.0")]
		[InlineData("1.2.3.4")]
		[InlineData("65535.65535.65535.65535")]
		public void Redirect_of_all_versions_is_used(string version) {
			var appFile = WriteApp();
			var library = Write("app", "Lib", "2.0.0.0", strongName: true);
			WriteConfig(appFile, DependentAssembly("Lib", strongName: true, Redirect("0.0.0.0-65535.65535.65535.65535", "2.0.0.0")));
			var resolver = CreateResolver(appFile);

			Assert.Equal(library, Resolve(resolver, Reference("Lib", version, strongName: true)));
		}

		// The CLR ignores a version that doesn't have four numbers. A number like "01" is only read in a range of
		// versions and in a new version.
		[Theory]
		[InlineData("1.0.0.0", "3.0.0.0", "3.0.0.0", true)]
		[InlineData(" 1.0.0.0 ", " 3.0.0.0 ", "3.0.0.0", true)]
		[InlineData("1.0.0.0", "3.0.0.0", " 3.0.0.0 ", false)]
		[InlineData("01.0.0.0-1.0.0.00", "03.00.0.0", "3.0.0.0", true)]
		[InlineData("0.0.0.0 - 1.0.0.0", "3.0.0.0", "3.0.0.0", true)]
		[InlineData("1.0", "3.0.0.0", "3.0.0.0", false)]
		[InlineData("1.0.0", "3.0.0.0", "3.0.0.0", false)]
		[InlineData("1.0.0.0.0", "3.0.0.0", "3.0.0.0", false)]
		[InlineData("1.0-2.0", "3.0.0.0", "3.0.0.0", false)]
		[InlineData("1.0.0.0", "3", "3.0.0.0", false)]
		[InlineData("1.0.0.0", "3.0", "3.0.0.0", false)]
		[InlineData("1.0.0.0", "3.0.0.0", "3.0", false)]
		[InlineData("01.0.0.0", "3.0.0.0", "3.0.0.0", false)]
		[InlineData("1.0.0.0", "3.0.0.0", "3.00.0.0", false)]
		[InlineData("1.0.0.65536", "3.0.0.0", "3.0.0.0", false)]
		[InlineData("+1.0.0.0", "3.0.0.0", "3.0.0.0", false)]
		public void Version_in_the_config_file_has_four_numbers(string oldVersion, string newVersion, string codeBaseVersion, bool expectedFound) {
			var appFile = WriteApp();
			var library = Write("lib", "Lib", "3.0.0.0", strongName: true);
			WriteConfig(appFile, DependentAssembly("Lib", strongName: true, Redirect(oldVersion, newVersion) + CodeBase(codeBaseVersion, new Uri(library).AbsoluteUri)));
			var resolver = CreateResolver(appFile);

			Assert.Equal(expectedFound ? library : null, Resolve(resolver, Reference("Lib", "1.0.0.0", strongName: true)));
		}

		[Fact]
		public void First_redirect_with_the_version_is_used_and_the_new_version_is_not_redirected_again() {
			var appFile = WriteApp();
			var library2 = Write("v2", "Lib", "2.0.0.0", strongName: true);
			Write("v3", "Lib", "3.0.0.0", strongName: true);
			Write("v4", "Lib", "4.0.0.0", strongName: true);
			WriteConfig(appFile, "<probing privatePath=\"..\\x\" />" +
				DependentAssembly("Lib", strongName: true, Redirect("1.0.0.0", "2.0.0.0") + Redirect("0.0.0.0-9.0.0.0", "3.0.0.0") + Redirect("2.0.0.0", "4.0.0.0") +
					CodeBase("2.0.0.0", "..\\v2\\Lib.dll") + CodeBase("3.0.0.0", "..\\v3\\Lib.dll") + CodeBase("4.0.0.0", "..\\v4\\Lib.dll")));
			var resolver = CreateResolver(appFile);

			Assert.Equal(library2, Resolve(resolver, Reference("Lib", "1.0.0.0", strongName: true)));
		}

		// Every version gets the first redirect in the file that has it, also if there are many redirects that
		// overlap (they're stored as ranges that don't overlap)
		[Fact]
		public void Overlapping_redirects_are_the_same_as_a_search_in_file_order() {
			var random = new Random(12345);
			var appFile = WriteApp();
			for (int round = 0; round < 40; round++) {
				var redirects = new List<(int Lowest, int Highest, int NewRevision)>();
				var content = new StringBuilder();
				int count = random.Next(1, 40);
				for (int i = 0; i < count; i++) {
					int lowest = random.Next(0, 60);
					int highest = random.Next(0, 4) == 0 ? lowest : Math.Max(0, lowest + random.Next(-3, 30));
					bool toTheEnd = random.Next(0, 15) == 0;
					if (toTheEnd)
						highest = int.MaxValue;
					redirects.Add((lowest, highest, 1000 + i));
					content.Append(Redirect(toTheEnd ? $"1.0.0.{lowest}-65535.65535.65535.65535" : lowest == highest ? $"1.0.0.{lowest}" : $"1.0.0.{lowest}-1.0.0.{highest}", $"2.0.0.{1000 + i}"));
				}
				WriteConfig(appFile, DependentAssembly("Lib", strongName: true, content.ToString()));
				var config = AppConfigFile.Load(appFile + ".config", MDHeaderRuntimeVersion.MS_CLR_40);

				for (int revision = 0; revision < 100; revision++) {
					int expected = -1;
					foreach (var redirect in redirects) {
						if (revision >= redirect.Lowest && revision <= redirect.Highest) {
							expected = redirect.NewRevision;
							break;
						}
					}
					var redirected = config.ApplyBindingRedirect(Reference("Lib", "1.0.0." + revision, strongName: true), is64BitProcess: true, out _);
					Assert.Equal(expected, redirected.Version.Major == 2 ? redirected.Version.Revision : -1);
				}
			}
		}

		// The CLR only reads <configuration><runtime><assemblyBinding xmlns="urn:schemas-microsoft-com:asm.v1">
		[Theory]
		[InlineData(Ns, true)]
		[InlineData("", false)]
		[InlineData(" xmlns=\"urn:other\"", false)]
		[InlineData(" xmlns=\"URN:schemas-microsoft-com:asm.v1\"", false)]
		public void AssemblyBinding_without_the_xml_namespace_is_ignored(string assemblyBindingAttributes, bool expectedUsed) {
			var appFile = WriteApp();
			var library = Write("app", "Lib", "2.0.0.0", strongName: true);
			var inPrivatePath = Write(Path.Combine("app", "extra"), "Private", "1.0.0.0", strongName: false);
			WriteConfig(appFile, "<probing privatePath=\"extra\" />" + DependentAssembly("Lib", strongName: true, Redirect("1.0.0.0", "2.0.0.0")), assemblyBindingAttributes);
			var resolver = CreateResolver(appFile);

			Assert.Equal(expectedUsed ? library : null, Resolve(resolver, Reference("Lib", "1.0.0.0", strongName: true)));
			Assert.Equal(expectedUsed ? inPrivatePath : null, Resolve(resolver, Reference("Private", "1.0.0.0", strongName: false)));
		}

		// It was a bug (also before there was an application): a <probing> anywhere in the file was used
		[Fact]
		public void Probing_that_is_not_in_assemblyBinding_is_ignored_and_only_the_first_one_is_used() {
			var appFile = WriteApp();
			var inFirst = Write(Path.Combine("app", "dir1"), "First", "1.0.0.0", strongName: false);
			Write(Path.Combine("app", "dir2"), "Second", "1.0.0.0", strongName: false);
			Write(Path.Combine("app", "dir3"), "Other", "1.0.0.0", strongName: false);
			const string other = "<probing privatePath=\"dir3\" />";
			File.WriteAllText(appFile + ".config", "<configuration>" + other + "<runtime>" + other + "<probing" + Ns + " privatePath=\"dir3\" />" +
				"<assemblyBinding" + Ns + " appliesTo=\"v1.0.3705\">" + other + "</assemblyBinding>" +
				"<assemblyBinding" + Ns + "><x>" + other + "</x><dependentAssembly>" + other + "</dependentAssembly><probing xmlns=\"\" privatePath=\"dir3\" />" +
				"<probing /><probing privatePath=\"\" />" +
				"<probing privatePath=\"dir1\" /><probing privatePath=\"dir2\" /></assemblyBinding>" +
				"<assemblyBinding" + Ns + "><probing privatePath=\"dir2\" /></assemblyBinding></runtime></configuration>");
			var resolver = CreateResolver(appFile);

			Assert.Equal(inFirst, Resolve(resolver, Reference("First", "1.0.0.0", strongName: false)));
			Assert.Null(Resolve(resolver, Reference("Second", "1.0.0.0", strongName: false)));
			Assert.Null(Resolve(resolver, Reference("Other", "1.0.0.0", strongName: false)));
		}

		// The CLR compares the name and the token as they are, and ignores a <dependentAssembly> with two assemblies
		[Theory]
		[InlineData("<assemblyIdentity name=\"Lib\" publicKeyToken=\"{T}\" />", true)]
		[InlineData("<assemblyIdentity name=\"Lib\" publicKeyToken=\"{T}\" culture=\"\" />", true)]
		[InlineData("<assemblyIdentity name=\"Lib\" publicKeyToken=\"{T}\" culture=\"Neutral\" />", true)]
		[InlineData("<assemblyIdentity name=\" Lib \" publicKeyToken=\"{T}\" />", false)]
		[InlineData("<assemblyIdentity name=\"Lib\" publicKeyToken=\" {T} \" />", false)]
		[InlineData("<assemblyIdentity name=\"Lib\" publicKeyToken=\"{T}\" culture=\" neutral \" />", false)]
		[InlineData("<assemblyIdentity name=\"Lib\" publicKeyToken=\"{T}\" /><assemblyIdentity name=\"Lib\" publicKeyToken=\"{T}\" />", false)]
		[InlineData("<assemblyIdentity /><assemblyIdentity name=\"Lib\" publicKeyToken=\"{T}\" /><assemblyIdentity publicKeyToken=\"{T}\" />", true)]
		[InlineData("<assemblyIdentity name=\"Lib\" publicKeyToken=\"{T}\" /><assemblyIdentity name=\"Other\" publicKeyToken=\"{T}\" />", false)]
		[InlineData("<assemblyIdentity name=\"Other\" publicKeyToken=\"{T}\" /><assemblyIdentity name=\"Lib\" publicKeyToken=\"{T}\" />", false)]
		[InlineData("<assemblyIdentity Name=\"Lib\" PublicKeyToken=\"{T}\" />", false)]
		[InlineData("", false)]
		public void AssemblyIdentity_is_the_assembly_of_a_dependentAssembly(string assemblyIdentity, bool expectedUsed) {
			var appFile = WriteApp();
			var library = Write("app", "Lib", "2.0.0.0", strongName: true);
			WriteConfig(appFile, "<dependentAssembly>" + assemblyIdentity.Replace("{T}", Token) + Redirect("1.0.0.0", "2.0.0.0") + "</dependentAssembly>");
			var resolver = CreateResolver(appFile);

			Assert.Equal(expectedUsed ? library : null, Resolve(resolver, Reference("Lib", "1.0.0.0", strongName: true)));
		}

		[Fact]
		public void DependentAssembly_that_is_not_in_assemblyBinding_is_ignored() {
			var appFile = WriteApp();
			Write("app", "Lib", "2.0.0.0", strongName: true);
			var dependentAssembly = DependentAssembly("Lib", strongName: true, Redirect("1.0.0.0", "2.0.0.0")).Replace("<dependentAssembly>", "<dependentAssembly" + Ns + ">");
			File.WriteAllText(appFile + ".config", "<configuration>" + dependentAssembly + "<runtime>" + dependentAssembly +
				"<assemblyBinding" + Ns + "><other>" + dependentAssembly + "</other></assemblyBinding></runtime>" +
				"<other><assemblyBinding" + Ns + ">" + dependentAssembly + "</assemblyBinding></other></configuration>");
			var resolver = CreateResolver(appFile);

			Assert.Null(Resolve(resolver, Reference("Lib", "1.0.0.0", strongName: true)));
		}

		[Fact]
		public void Elements_before_assemblyIdentity_and_in_a_second_dependentAssembly_are_used() {
			var appFile = WriteApp();
			var library = Write("app", "Lib", "3.0.0.0", strongName: true);
			WriteConfig(appFile,
				"<dependentAssembly>" + Redirect("1.0.0.0", "3.0.0.0") + $"<assemblyIdentity name=\"Lib\" publicKeyToken=\"{Token}\" /></dependentAssembly>" +
				DependentAssembly("Lib", strongName: true, Redirect("2.0.0.0", "3.0.0.0")));
			var resolver = CreateResolver(appFile);

			Assert.Equal(library, Resolve(resolver, Reference("Lib", "1.0.0.0", strongName: true)));
			Assert.Equal(library, Resolve(resolver, Reference("Lib", "2.0.0.0", strongName: true)));
		}

		// A <dependentAssembly> with a processorArchitecture is only used by processes with that CPU. The reference
		// that it redirects is then a reference to an assembly for that CPU.
		[Theory]
		[InlineData("msil", true, "msil", "2.0.0.0")]
		[InlineData("MSIL", false, "msil", "2.0.0.0")]
		[InlineData("msil", true, "amd64", null)]
		[InlineData("amd64", true, "amd64", "2.0.0.0")]
		[InlineData("amd64", true, "msil", null)]
		[InlineData("amd64", true, "x86", null)]
		[InlineData("AMD64", false, "amd64", "1.0.0.0")]
		[InlineData("x86", false, "x86", "2.0.0.0")]
		[InlineData("x86", false, "msil", null)]
		[InlineData("x86", true, "x86", "1.0.0.0")]
		[InlineData("ia64", true, "msil", "1.0.0.0")]
		[InlineData("arm", false, "msil", "1.0.0.0")]
		[InlineData("", true, "msil", "2.0.0.0")]
		[InlineData("", true, "amd64", "2.0.0.0")]
		public void DependentAssembly_of_another_processor_architecture_is_ignored(string processorArchitecture, bool is64BitProcess, string cpuOfVersion2, string? expectedVersion) {
			var appFile = WriteApp();
			var library1 = Write("v1", "Lib", "1.0.0.0", strongName: true);
			var library2 = Write("v2", "Lib", "2.0.0.0", strongName: true, cpu: cpuOfVersion2);
			WriteConfig(appFile, DependentAssembly("Lib", strongName: true, CodeBase("1.0.0.0", "..\\v1\\Lib.dll")) +
				$"<dependentAssembly><assemblyIdentity name=\"Lib\" publicKeyToken=\"{Token}\" processorArchitecture=\"{processorArchitecture}\" />" +
				Redirect("1.0.0.0", "2.0.0.0") + CodeBase("2.0.0.0", "..\\v2\\Lib.dll") + "</dependentAssembly>");
			var resolver = CreateResolver(appFile);
			resolver.Is64BitProcess = is64BitProcess;

			Assert.Equal(expectedVersion is null ? null : expectedVersion == "2.0.0.0" ? library2 : library1, Resolve(resolver, Reference("Lib", "1.0.0.0", strongName: true)));
		}

		// The <codeBase> of a <dependentAssembly> with a processorArchitecture is the file of an assembly for any CPU,
		// and the first <dependentAssembly> in the file with a redirect or a <codeBase> is used
		[Fact]
		public void DependentAssemblies_of_an_assembly_are_used_in_file_order() {
			var appFile = WriteApp();
			var first = Write("first", "Lib", "1.0.0.0", strongName: true);
			Write("second", "Lib", "1.0.0.0", strongName: true);
			var redirected = Write("first", "Other", "2.0.0.0", strongName: true);
			Write("second", "Other", "3.0.0.0", strongName: true);
			static string WithArchitecture(string name, string content) =>
				$"<dependentAssembly><assemblyIdentity name=\"{name}\" publicKeyToken=\"{Token}\" processorArchitecture=\"amd64\" />{content}</dependentAssembly>";
			WriteConfig(appFile, WithArchitecture("Lib", CodeBase("1.0.0.0", "..\\first\\Lib.dll")) + DependentAssembly("Lib", strongName: true, CodeBase("1.0.0.0", "..\\second\\Lib.dll")) +
				DependentAssembly("Other", strongName: true, Redirect("1.0.0.0", "2.0.0.0") + CodeBase("2.0.0.0", "..\\first\\Other.dll") + CodeBase("3.0.0.0", "..\\second\\Other.dll")) +
				WithArchitecture("Other", Redirect("1.0.0.0", "3.0.0.0")));
			var resolver = CreateResolver(appFile);

			Assert.Equal(first, Resolve(resolver, Reference("Lib", "1.0.0.0", strongName: true)));
			Assert.Equal(redirected, Resolve(resolver, Reference("Other", "1.0.0.0", strongName: true)));
		}

		// The CLR loads the assembly of .NET Framework for a reference to a few Silverlight assemblies (see
		// AssemblyResolverRedirectTests). A config file can turn that off, but not for a reference with the
		// Retargetable flag.
		[Theory]
		[InlineData("", true, true)]
		[InlineData("<supportPortability PKT=\"7cec85d7bea7798e\" enable=\"false\" />", false, true)]
		[InlineData("<supportPortability PKT=\"7CEC85D7BEA7798E\" enable=\"FALSE\" />", false, true)]
		[InlineData("<supportPortability PKT=\"31bf3856ad364e35\" enable=\"false\" />", true, false)]
		[InlineData("<supportPortability PKT=\"7cec85d7bea7798e\" enable=\"false\" /><supportPortability PKT=\"31bf3856ad364e35\" enable=\"false\" />", false, false)]
		[InlineData("<supportPortability PKT=\"7cec85d7bea7798e\" enable=\"false\" /><supportPortability PKT=\"7cec85d7bea7798e\" enable=\"true\" />", true, true)]
		[InlineData("<supportPortability PKT=\"7cec85d7bea7798e\" enable=\"no\" /><supportPortability PKT=\"0123456789abcdef\" enable=\"false\" /><supportPortability enable=\"false\" />", true, true)]
		public void SupportPortability_turns_the_redirect_of_Silverlight_references_off(string elements, bool expectedPlatform, bool expectedLibrary) {
			var appFile = WriteApp();
			WriteConfig(appFile, elements);
			var config = AppConfigFile.Load(appFile + ".config", MDHeaderRuntimeVersion.MS_CLR_40);
			Assert.Equal(expectedPlatform, config.SupportsPlatformPortability);
			Assert.Equal(expectedLibrary, config.SupportsLibraryPortability);

			// The resolver searches for these assemblies
			var searched = new List<string>();
			var resolver = new SearchRecordingResolver(searched);
			resolvers.Add(resolver);
			resolver.SetApplication(appFile);
			var platformToken = new PublicKeyToken("7cec85d7bea7798e");
			resolver.Resolve(new AssemblyRefUser("System.Core", new Version(2, 0, 5, 0), platformToken), null);
			resolver.Resolve(new AssemblyRefUser("Microsoft.VisualBasic", new Version(2, 0, 5, 0), new PublicKeyToken("31bf3856ad364e35")), null);
			resolver.Resolve(new AssemblyRefUser("System", new Version(2, 0, 5, 0), platformToken) { IsRetargetable = true }, null);

			Assert.Equal(new[] {
				expectedPlatform ? "System.Core, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" : "System.Core, Version=2.0.5.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e",
				expectedLibrary ? "Microsoft.VisualBasic, Version=10.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a" : "Microsoft.VisualBasic, Version=2.0.5.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35",
				"System, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089",
			}, searched);
		}

		// Remembers the names it was asked to search for (once each), and finds nothing
		sealed class SearchRecordingResolver : AssemblyResolver {
			readonly List<string> searched;

			public SearchRecordingResolver(List<string> searched) {
				this.searched = searched;
				UseGAC = false;
			}

			protected override IEnumerable<string>? FindAssemblies(IAssembly assembly, ModuleDef? sourceModule, bool matchExactly) {
				if (!searched.Contains(assembly.FullNameToken))
					searched.Add(assembly.FullNameToken);
				return null;
			}
		}

		// The settings of an <assemblyBinding appliesTo="..."> are only for that version of the CLR
		[Theory]
		[InlineData(MDHeaderRuntimeVersion.MS_CLR_40, "v4.0.30319", true)]
		[InlineData(MDHeaderRuntimeVersion.MS_CLR_40, "v2.0.50727", false)]
		[InlineData(MDHeaderRuntimeVersion.MS_CLR_20, "v2.0.50727", true)]
		[InlineData(MDHeaderRuntimeVersion.MS_CLR_20, "v4.0.30319", false)]
		[InlineData(MDHeaderRuntimeVersion.MS_CLR_40, " V4.0.30319 ", true)]
		[InlineData(MDHeaderRuntimeVersion.MS_CLR_40, "", false)]
		[InlineData(MDHeaderRuntimeVersion.MS_CLR_40, "v4.0", false)]
		public void AssemblyBinding_of_another_runtime_version_is_ignored(string appRuntimeVersion, string appliesTo, bool expectedUsed) {
			var appFile = WriteApp(appRuntimeVersion);
			var library = Write("app", "Lib", "2.0.0.0", strongName: true);
			WriteConfig(appFile, DependentAssembly("Lib", strongName: true, Redirect("1.0.0.0", "2.0.0.0")), Ns + $" appliesTo=\"{appliesTo}\"");
			var resolver = CreateResolver(appFile);

			Assert.Equal(expectedUsed ? library : null, Resolve(resolver, Reference("Lib", "1.0.0.0", strongName: true)));
		}

		[Fact]
		public void Runtime_version_is_4_0_if_only_the_config_file_is_known() {
			var appFile = WriteApp();
			var library = Write("app", "Lib", "2.0.0.0", strongName: true);
			File.WriteAllText(appFile + ".config", "<configuration><runtime>" +
				"<assemblyBinding" + Ns + " appliesTo=\"v2.0.50727\">" + DependentAssembly("Lib", strongName: true, Redirect("1.0.0.0", "9.0.0.0")) + "</assemblyBinding>" +
				"<assemblyBinding" + Ns + " appliesTo=\"v4.0.30319\">" + DependentAssembly("Lib", strongName: true, Redirect("1.0.0.0", "2.0.0.0")) + "</assemblyBinding>" +
				"</runtime></configuration>");
			var resolver = CreateResolver(null);
			resolver.ConfigurationFile = appFile + ".config";

			// The application's directory is the directory of the config file
			Assert.Null(resolver.ApplicationBase);
			Assert.Equal(library, Resolve(resolver, Reference("Lib", "1.0.0.0", strongName: true)));
		}

		[Fact]
		public void Redirect_is_done_before_the_search_for_another_version() {
			var appFile = WriteApp();
			Write("app", "Lib", "1.0.0.0", strongName: true);
			var library2 = Write(Path.Combine("app", "v2"), "Lib", "2.0.0.0", strongName: true);
			WriteConfig(appFile, "<probing privatePath=\"v2\" />" + DependentAssembly("Lib", strongName: true, Redirect("1.0.0.0", "2.0.0.0")));
			var resolver = CreateResolver(appFile, findExactMatch: false);

			Assert.Equal(library2, Resolve(resolver, Reference("Lib", "1.0.0.0", strongName: true)));
		}

		// The CLR searches the application's directories for the references of every assembly of the process
		[Fact]
		public void Reference_of_a_module_in_another_directory_is_found_in_the_applications_directories() {
			var appFile = WriteApp();
			var library = Write("app", "Lib", "1.0.0.0", strongName: false);
			var inPrivatePath = Write(Path.Combine("app", "extra"), "Private", "1.0.0.0", strongName: false);
			var inNameDirectory = Write(Path.Combine("app", "InNameDirectory"), "InNameDirectory", "1.0.0.0", strongName: false);
			var plugin = Write("plugins", "Plugin", "1.0.0.0", strongName: false);
			var pluginLibrary = Write("plugins", "PluginLib", "1.0.0.0", strongName: false);
			// Another version than the application's: the application's directory is first
			Write("plugins", "Lib", "1.0.0.0", strongName: false);
			WriteConfig(appFile, "<probing privatePath=\"extra;missing\" />");
			var resolver = CreateResolver(appFile);
			var pluginModule = Load(plugin, resolver);

			Assert.Equal(library, Resolve(resolver, Reference("Lib", "1.0.0.0", strongName: false), pluginModule));
			Assert.Equal(inPrivatePath, Resolve(resolver, Reference("Private", "1.0.0.0", strongName: false), pluginModule));
			Assert.Equal(inNameDirectory, Resolve(resolver, Reference("InNameDirectory", "1.0.0.0", strongName: false), pluginModule));
			// The module's own directory is last (the CLR does that for a module that was loaded from another directory)
			Assert.Equal(pluginLibrary, Resolve(resolver, Reference("PluginLib", "1.0.0.0", strongName: false), pluginModule));
			// No module
			Assert.Equal(inPrivatePath, Resolve(CreateResolver(appFile), Reference("Private", "1.0.0.0", strongName: false)));
		}

		[Fact]
		public void Config_file_of_a_module_is_not_read_if_there_is_an_application() {
			var appFile = WriteApp();
			var plugin = Write("plugins", "Plugin", "1.0.0.0", strongName: false);
			var inPluginPrivatePath = Write(Path.Combine("plugins", "extra"), "Private", "1.0.0.0", strongName: false);
			File.WriteAllText(plugin + ".config", "<configuration><runtime><assemblyBinding" + Ns + "><probing privatePath=\"extra\" /></assemblyBinding></runtime></configuration>");

			var resolver = CreateResolver(appFile);
			Assert.Null(Resolve(resolver, Reference("Private", "1.0.0.0", strongName: false), Load(plugin, resolver)));

			// Without an application, it's read
			var resolverWithoutApp = CreateResolver(null);
			Assert.Equal(inPluginPrivatePath, Resolve(resolverWithoutApp, Reference("Private", "1.0.0.0", strongName: false), Load(plugin, resolverWithoutApp)));
		}

		[Fact]
		public void Without_an_application_only_the_private_paths_of_a_config_file_are_used() {
			var appFile = WriteApp();
			var library = Write("app", "Lib", "2.0.0.0", strongName: true);
			var inPrivatePath = Write(Path.Combine("app", "extra"), "Private", "1.0.0.0", strongName: false);
			var plugin = Write("plugins", "Plugin", "1.0.0.0", strongName: false);
			WriteConfig(appFile, "<probing privatePath=\"extra\" />" + DependentAssembly("Lib", strongName: true, Redirect("1.0.0.0", "2.0.0.0")));
			var resolver = CreateResolver(null);
			var appModule = Load(appFile, resolver);

			Assert.Null(Resolve(resolver, Reference("Lib", "1.0.0.0", strongName: true), appModule));
			Assert.Equal(library, Resolve(resolver, Reference("Lib", "2.0.0.0", strongName: true), appModule));
			Assert.Equal(inPrivatePath, Resolve(resolver, Reference("Private", "1.0.0.0", strongName: false), appModule));
			// The application's directory isn't searched for the references of other modules (an assembly that was
			// found is in the cache: it's another one)
			Write("app", "Lib2", "1.0.0.0", strongName: false);
			Assert.Null(Resolve(resolver, Reference("Lib2", "1.0.0.0", strongName: false), Load(plugin, resolver)));
		}

		[Fact]
		public void Application_can_be_changed_and_removed() {
			var appFile = WriteApp();
			var library = Write("app", "Lib", "1.0.0.0", strongName: false);
			var otherLibrary = Write("other", "OtherLib", "1.0.0.0", strongName: false);
			var plugin = Write("plugins", "Plugin", "1.0.0.0", strongName: false);
			var resolver = CreateResolver(appFile);
			var pluginModule = Load(plugin, resolver);
			Assert.Equal(library, Resolve(resolver, Reference("Lib", "1.0.0.0", strongName: false), pluginModule));

			resolver.ApplicationBase = Path.GetDirectoryName(otherLibrary);
			Assert.Equal(otherLibrary, Resolve(resolver, Reference("OtherLib", "1.0.0.0", strongName: false), pluginModule));

			resolver.ApplicationBase = null;
			resolver.ConfigurationFile = null;
			Write("app", "Lib2", "1.0.0.0", strongName: false);
			Assert.Null(Resolve(resolver, Reference("Lib2", "1.0.0.0", strongName: false), pluginModule));
		}

		// A extra path must be a subdirectory of the application's directory. The characters are compared: it was
		// a bug that a culture's rules were used, they ignore some characters (U+00AD, a soft hyphen).
		[Fact]
		public void Private_path_that_is_not_in_the_applications_directory_is_not_used() {
			var appFile = WriteApp();
			Write("ap\u00ADp", "Sibling", "1.0.0.0", strongName: false);
			Write(Path.Combine("ap\u00ADp", "sub"), "SiblingSub", "1.0.0.0", strongName: false);
			Write("app2", "Sibling2", "1.0.0.0", strongName: false);
			Write("other", "Other", "1.0.0.0", strongName: false);
			var inPrivatePath = Write(Path.Combine("app", "extra"), "Private", "1.0.0.0", strongName: false);
			WriteConfig(appFile, "<probing privatePath=\"..\\ap\u00ADp;..\\ap\u00ADp\\sub;..\\app2;..\\other;..;extra\\..\\extra\" />");
			var resolver = CreateResolver(appFile);

			Assert.Null(Resolve(resolver, Reference("Sibling", "1.0.0.0", strongName: false)));
			Assert.Null(Resolve(resolver, Reference("SiblingSub", "1.0.0.0", strongName: false)));
			Assert.Null(Resolve(resolver, Reference("Sibling2", "1.0.0.0", strongName: false)));
			Assert.Null(Resolve(resolver, Reference("Other", "1.0.0.0", strongName: false)));
			Assert.Equal(inPrivatePath, Resolve(resolver, Reference("Private", "1.0.0.0", strongName: false)));
		}

		// A directory is searched once. A hostile config file can have a extra path many thousand times.
		[Fact]
		public void Private_paths_are_read_once_each() {
			var appFile = WriteApp();
			var inPrivatePath = Write(Path.Combine("app", "extra"), "Private", "1.0.0.0", strongName: false);
			Directory.CreateDirectory(directory.GetPath(Path.Combine("app", "second")));
			var privatePath = new StringBuilder();
			for (int i = 0; i < 50000; i++)
				privatePath.Append(i % 3 == 0 ? "extra;" : i % 3 == 1 ? " extra ;" : "second;");
			WriteConfig(appFile, $"<probing privatePath=\"{privatePath}.\\extra;second\\..\\extra\" />");

			Assert.Equal(new[] { "extra", " extra ", "second", ".\\extra", "second\\..\\extra" }, AppConfigFile.Load(appFile + ".config", MDHeaderRuntimeVersion.MS_CLR_40).PrivatePaths);
			var resolver = CreateResolver(appFile);
			Assert.Equal(inPrivatePath, Resolve(resolver, Reference("Private", "1.0.0.0", strongName: false)));
			Assert.Null(Resolve(resolver, Reference("Missing", "1.0.0.0", strongName: false)));
		}

		[Fact]
		public void CodeBase_is_the_file_of_a_version_of_a_strong_named_assembly() {
			var appFile = WriteApp();
			var library3 = Write("outside", "Lib", "3.0.0.0", strongName: true);
			var library4 = Write(Path.Combine("outside", "v4"), "Lib", "4.0.0.0", strongName: true);
			WriteConfig(appFile, DependentAssembly("Lib", strongName: true, Redirect("1.0.0.0", "3.0.0.0") +
				// A file: URL, a full path and a path that's relative to the application's directory
				CodeBase("3.0.0.0", new Uri(library3).AbsoluteUri) + CodeBase("4.0.0.0", "..\\outside\\v4\\Lib.dll") +
				CodeBase("5.0.0.0", "http://example.invalid/Lib.dll") + CodeBase("6.0.0.0", library3) + CodeBase("7.0.0.0", "..\\outside\\Missing.dll")));
			var resolver = CreateResolver(appFile);

			Assert.Equal(library3, Resolve(resolver, Reference("Lib", "3.0.0.0", strongName: true)));
			Assert.Equal(library4, Resolve(resolver, Reference("Lib", "4.0.0.0", strongName: true)));
			// Nothing is downloaded
			Assert.Null(Resolve(resolver, Reference("Lib", "5.0.0.0", strongName: true)));
			// The file is another version
			Assert.Null(Resolve(resolver, Reference("Lib", "6.0.0.0", strongName: true)));
			Assert.Null(Resolve(resolver, Reference("Lib", "7.0.0.0", strongName: true)));
			Assert.Null(Resolve(resolver, Reference("Lib", "8.0.0.0", strongName: true)));
			// The new version of a redirect is the version of the <codeBase>
			Assert.Equal(library3, Resolve(CreateResolver(appFile), Reference("Lib", "1.0.0.0", strongName: true)));
		}

		[Fact]
		public void CodeBase_of_any_version_is_used_if_another_version_is_good_enough() {
			var appFile = WriteApp();
			var library3 = Write("outside", "Lib", "3.0.0.0", strongName: true);
			WriteConfig(appFile, DependentAssembly("Lib", strongName: true, CodeBase("3.0.0.0", "..\\outside\\Lib.dll")));

			Assert.Null(Resolve(CreateResolver(appFile), Reference("Lib", "9.0.0.0", strongName: true)));
			Assert.Equal(library3, Resolve(CreateResolver(appFile, findExactMatch: false), Reference("Lib", "9.0.0.0", strongName: true)));
		}

		// The CLR only uses the first <codeBase> of an assembly without a strong name, ignores its version, and the
		// file must be in the application's directory
		[Fact]
		public void CodeBase_of_an_assembly_without_a_strong_name_must_be_in_the_applications_directory() {
			var appFile = WriteApp();
			var outside = Write("outside", "Outside", "1.0.0.0", strongName: false);
			var inSubdirectory = Write(Path.Combine("app", "sub", "deep"), "InSub", "1.0.0.0", strongName: false);
			Write(Path.Combine("app", "sub", "second"), "Second", "1.0.0.0", strongName: false);
			WriteConfig(appFile,
				"<dependentAssembly><assemblyIdentity name=\"Outside\" />" + CodeBase("1.0.0.0", outside) + CodeBase("1.0.0.0", "..\\outside\\Outside.dll") + "</dependentAssembly>" +
				"<dependentAssembly><assemblyIdentity name=\"InSub\" publicKeyToken=\"null\" />" + CodeBase("9.9.9.9", "sub\\deep\\InSub.dll") + "</dependentAssembly>" +
				"<dependentAssembly><assemblyIdentity name=\"Second\" />" + CodeBase("1.0.0.0", "sub\\missing\\Second.dll") + CodeBase("1.0.0.0", "sub\\second\\Second.dll") + "</dependentAssembly>");
			var resolver = CreateResolver(appFile);

			Assert.Null(Resolve(resolver, Reference("Outside", "1.0.0.0", strongName: false)));
			Assert.Equal(inSubdirectory, Resolve(resolver, Reference("InSub", "1.0.0.0", strongName: false)));
			Assert.Null(Resolve(resolver, Reference("Second", "1.0.0.0", strongName: false)));
		}

		// Like the CLR. It was a bug of the first version of this code: the application's directories were searched.
		[Fact]
		public void Applications_directory_is_not_searched_if_the_codeBase_file_does_not_exist() {
			var appFile = WriteApp();
			var library = Write("app", "Lib", "1.0.0.0", strongName: true);
			Write("app", "Weak", "1.0.0.0", strongName: false);
			WriteConfig(appFile, DependentAssembly("Lib", strongName: true, CodeBase("1.0.0.0", "..\\outside\\Lib.dll") + CodeBase("1.0.0.0", "Lib.dll")) +
				DependentAssembly("Weak", strongName: false, CodeBase("1.0.0.0", "missing\\Weak.dll")));

			Assert.Null(Resolve(CreateResolver(appFile), Reference("Lib", "1.0.0.0", strongName: true)));
			Assert.Null(Resolve(CreateResolver(appFile), Reference("Weak", "1.0.0.0", strongName: false)));
			// Without FindExactMatch, any file of the assembly is good enough
			Assert.Equal(library, Resolve(CreateResolver(appFile, findExactMatch: false), Reference("Lib", "1.0.0.0", strongName: true)));
		}

		// Like the CLR: the first file with the assembly's name is its file, or the assembly isn't found
		[Fact]
		public void Only_the_first_file_in_the_applications_directories_is_the_assembly() {
			var appFile = WriteApp();
			Write("app", "Lib", "1.0.0.0", strongName: true);
			var library2 = Write(Path.Combine("app", "v2"), "Lib", "2.0.0.0", strongName: true);
			var other2 = Write(Path.Combine("app", "v2"), "Other", "2.0.0.0", strongName: true);
			WriteConfig(appFile, "<probing privatePath=\"v2\" />");

			Assert.Null(Resolve(CreateResolver(appFile), Reference("Lib", "2.0.0.0", strongName: true)));
			Assert.Equal(other2, Resolve(CreateResolver(appFile), Reference("Other", "2.0.0.0", strongName: true)));
			// Without FindExactMatch, all files are read and the best one is used
			Assert.Equal(library2, Resolve(CreateResolver(appFile, findExactMatch: false), Reference("Lib", "2.0.0.0", strongName: true)));
		}

		// The same file is only read once. A hostile config file can have it many thousand times.
		[Fact]
		public void CodeBase_file_that_is_there_many_times_is_found() {
			var appFile = WriteApp();
			var library = Write("outside", "Lib", "1.0.0.0", strongName: true);
			var codeBases = new StringBuilder();
			for (int i = 0; i < 5000; i++)
				codeBases.Append(CodeBase(i % 2 == 0 ? "1.0.0.0" : "2.0.0.0", i % 3 == 0 ? "..\\outside\\Lib.dll" : "..\\outside\\.\\Lib.dll"));
			WriteConfig(appFile, DependentAssembly("Lib", strongName: true, codeBases.ToString()));

			Assert.Equal(library, Resolve(CreateResolver(appFile, findExactMatch: false), Reference("Lib", "9.0.0.0", strongName: true)));
			Assert.Equal(library, Resolve(CreateResolver(appFile), Reference("Lib", "1.0.0.0", strongName: true)));
			Assert.Null(Resolve(CreateResolver(appFile), Reference("Lib", "2.0.0.0", strongName: true)));
		}

		// No file of another computer or device is opened (a hostile config file could make Windows log in to a
		// server) and nothing is downloaded
		[Theory]
		[InlineData(@"\\server\share\a.dll")]
		[InlineData("//server/share/a.dll")]
		[InlineData(@"\\?\C:\a.dll")]
		[InlineData(@"\\.\pipe\a")]
		// AUD-15: an NT path, Windows passes it on as it is
		[InlineData(@"\??\UNC\server\share\a.dll")]
		[InlineData(@"\??\C:\a.dll")]
		[InlineData("file://server/share/a.dll")]
		[InlineData("file:////server/share/a.dll")]
		[InlineData("http://example.invalid/a.dll")]
		[InlineData("https://example.invalid/a.dll")]
		[InlineData("ftp://example.invalid/a.dll")]
		[InlineData("not a url://x")]
		public void GetCodeBasePath_is_null_if_it_is_not_a_local_file(string href) {
			Assert.Null(AssemblyResolver.GetCodeBasePath(href, directory.Path, mustBeInBaseDirectory: false));
			Assert.Null(AssemblyResolver.GetCodeBasePath(href, directory.Path, mustBeInBaseDirectory: true));
		}

		[Fact]
		public void GetCodeBasePath_returns_the_full_path_of_a_local_file() {
			var baseDirectory = directory.GetPath("app");
			var file = Path.Combine(baseDirectory, "bin", "a b.dll");
			var outside = directory.GetPath("a.dll");
			var sibling = Path.Combine(directory.GetPath("app2"), "a.dll");

			Assert.Equal(file, AssemblyResolver.GetCodeBasePath("bin\\a b.dll", baseDirectory, mustBeInBaseDirectory: true));
			Assert.Equal(file, AssemblyResolver.GetCodeBasePath("bin/x/../a b.dll", baseDirectory, mustBeInBaseDirectory: true));
			Assert.Equal(file, AssemblyResolver.GetCodeBasePath(file, baseDirectory, mustBeInBaseDirectory: true));
			Assert.Equal(file, AssemblyResolver.GetCodeBasePath(new Uri(file).AbsoluteUri, baseDirectory, mustBeInBaseDirectory: true));
			Assert.Equal(outside, AssemblyResolver.GetCodeBasePath("..\\a.dll", baseDirectory, mustBeInBaseDirectory: false));
			Assert.Equal(outside, AssemblyResolver.GetCodeBasePath(outside, null, mustBeInBaseDirectory: false));

			Assert.Null(AssemblyResolver.GetCodeBasePath("..\\a.dll", baseDirectory, mustBeInBaseDirectory: true));
			Assert.Null(AssemblyResolver.GetCodeBasePath(sibling, baseDirectory, mustBeInBaseDirectory: true));
			Assert.Null(AssemblyResolver.GetCodeBasePath(baseDirectory, baseDirectory, mustBeInBaseDirectory: true));
			// A relative path needs the application's directory
			Assert.Null(AssemblyResolver.GetCodeBasePath("bin\\a.dll", null, mustBeInBaseDirectory: false));
			Assert.Null(AssemblyResolver.GetCodeBasePath(file, null, mustBeInBaseDirectory: true));
			Assert.Null(AssemblyResolver.GetCodeBasePath("bad\0path", baseDirectory, mustBeInBaseDirectory: false));
			// An empty application directory has no files
			Assert.Null(AssemblyResolver.GetCodeBasePath(file, string.Empty, mustBeInBaseDirectory: true));
		}

		// Windows: a relative path in an application directory on a network share isn't used (it would connect to the server)
		[Fact]
		public void GetCodeBasePath_is_null_in_a_network_application_directory() {
			Assert.SkipUnless(System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows), "Windows network paths");
			Assert.Null(AssemblyResolver.GetCodeBasePath("a.dll", @"\\server\share\app", mustBeInBaseDirectory: false));
		}

		// File names have no case on Windows and macOS
		[Fact]
		public void CodeBase_path_is_compared_without_case_on_Windows_and_macOS() {
			var baseDirectory = directory.GetPath("App");
			var file = Path.Combine(directory.GetPath("app"), "a.dll");

			var path = AssemblyResolver.GetCodeBasePath(file, baseDirectory, mustBeInBaseDirectory: true);

			bool ignoreCase = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows) ||
				System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX);
			Assert.Equal(ignoreCase ? file : null, path);
		}

		[Theory]
		[InlineData("")]
		[InlineData("<configuration><not closed>")]
		[InlineData("<!DOCTYPE configuration [<!ENTITY e \"x\">]><configuration><runtime><assemblyBinding xmlns=\"urn:schemas-microsoft-com:asm.v1\"><probing privatePath=\"extra\" /></assemblyBinding></runtime></configuration>")]
		public void Config_file_that_cannot_be_read_has_no_settings(string content) {
			var appFile = WriteApp();
			var library = Write("app", "Lib", "1.0.0.0", strongName: false);
			Write(Path.Combine("app", "extra"), "Private", "1.0.0.0", strongName: false);
			File.WriteAllText(appFile + ".config", content);
			var resolver = CreateResolver(appFile);

			Assert.Equal(library, Resolve(resolver, Reference("Lib", "1.0.0.0", strongName: false)));
			Assert.Null(Resolve(resolver, Reference("Private", "1.0.0.0", strongName: false)));
		}

		// Elements before the error aren't used either
		[Fact]
		public void Config_file_with_an_xml_error_after_the_settings_has_no_settings() {
			var appFile = WriteApp();
			Write(Path.Combine("app", "extra"), "Private", "1.0.0.0", strongName: false);
			File.WriteAllText(appFile + ".config", "<configuration><runtime><assemblyBinding" + Ns + "><probing privatePath=\"extra\" /></assemblyBinding></runtime><not closed></configuration>");

			Assert.Null(Resolve(CreateResolver(appFile), Reference("Private", "1.0.0.0", strongName: false)));
			Assert.Same(AppConfigFile.Empty, AppConfigFile.Load(appFile + ".config", MDHeaderRuntimeVersion.MS_CLR_40));
			Assert.Same(AppConfigFile.Empty, AppConfigFile.Load(appFile + ".missing", MDHeaderRuntimeVersion.MS_CLR_40));
		}

		// Real files are a few KiB
		[Theory]
		[InlineData(1000 * 1024, true)]
		[InlineData(1100 * 1024, false)]
		public void Config_file_that_is_bigger_than_1_MiB_is_not_read(int commentSize, bool expectedRead) {
			var appFile = WriteApp();
			var inPrivatePath = Write(Path.Combine("app", "extra"), "Private", "1.0.0.0", strongName: false);
			WriteConfig(appFile, "<!--" + new string('x', commentSize) + "--><probing privatePath=\"extra\" />");

			Assert.Equal(expectedRead ? inPrivatePath : null, Resolve(CreateResolver(appFile), Reference("Private", "1.0.0.0", strongName: false)));
		}

		// The file isn't read to a tree in memory
		[Fact]
		public void Config_file_with_deeply_nested_elements_is_read() {
			var appFile = WriteApp();
			var inPrivatePath = Write(Path.Combine("app", "extra"), "Private", "1.0.0.0", strongName: false);
			const int depth = 50000;
			var content = new StringBuilder();
			for (int i = 0; i < depth; i++)
				content.Append("<a>");
			for (int i = 0; i < depth; i++)
				content.Append("</a>");
			content.Append("<probing privatePath=\"extra\" />");
			WriteConfig(appFile, content.ToString());

			Assert.Equal(inPrivatePath, Resolve(CreateResolver(appFile), Reference("Private", "1.0.0.0", strongName: false)));
		}

		// The CLR uses the GAC directory of the process' architecture, then GAC_MSIL. The other one is last (the CLR
		// never uses it).
		[Fact]
		public void GetGacSubDirs_has_the_directory_of_the_process_architecture_first() {
			var net4 = new[] { "GAC_32", "GAC_64", "GAC_MSIL" };
			var net2 = new[] { "GAC_32", "GAC_64", "GAC_MSIL", "GAC" };

			Assert.Equal(new[] { "GAC_64", "GAC_MSIL", "GAC_32" }, AssemblyResolver.GetGacSubDirs(net4, is64Bit: true));
			Assert.Equal(new[] { "GAC_32", "GAC_MSIL", "GAC_64" }, AssemblyResolver.GetGacSubDirs(net4, is64Bit: false));
			Assert.Equal(new[] { "GAC_64", "GAC_MSIL", "GAC_32", "GAC" }, AssemblyResolver.GetGacSubDirs(net2, is64Bit: true));
			Assert.Equal(new[] { "GAC_32", "GAC_MSIL", "GAC_64", "GAC" }, AssemblyResolver.GetGacSubDirs(net2, is64Bit: false));
			// Mono
			Assert.Equal(new[] { "gac" }, AssemblyResolver.GetGacSubDirs(["gac"], is64Bit: true));
			Assert.Equal(new[] { "gac" }, AssemblyResolver.GetGacSubDirs(["gac"], is64Bit: false));
		}

		[Theory]
		// Any CPU
		[InlineData(Machine.I386, true, false, false, true)]
		// x86
		[InlineData(Machine.I386, true, true, false, false)]
		// Any CPU, 32-bit preferred
		[InlineData(Machine.I386, true, true, true, false)]
		// x86 with native code
		[InlineData(Machine.I386, false, false, false, false)]
		[InlineData(Machine.AMD64, true, false, false, true)]
		[InlineData(Machine.AMD64, false, false, false, true)]
		[InlineData(Machine.ARM64, true, false, false, true)]
		[InlineData(Machine.IA64, true, false, false, true)]
		[InlineData(Machine.ARMNT, true, false, false, false)]
		public void IsStartedAs64BitProcess_is_decided_by_the_machine_and_the_32_bit_flags(Machine machine, bool isILOnly, bool is32BitRequired, bool is32BitPreferred, bool expected) {
			var module = new ModuleDefUser("x.exe") { Machine = machine, IsILOnly = isILOnly, Is32BitRequired = is32BitRequired, Is32BitPreferred = is32BitPreferred };

			Assert.Equal(expected, AssemblyResolver.IsStartedAs64BitProcess(module));

			var resolver = CreateResolver(null);
			resolver.SetApplication(module);
			Assert.Equal(expected, resolver.Is64BitProcess);
			resolver.Is64BitProcess = null;
			Assert.Null(resolver.Is64BitProcess);
		}

		[Fact]
		public void SetApplication_reads_the_process_architecture_of_the_file() {
			var fileDirectory = directory.GetPath("x86");
			Directory.CreateDirectory(fileDirectory);
			var file = Path.Combine(fileDirectory, "App32.exe");
			var module = new ModuleDefUser("App32.exe") { Kind = ModuleKind.Console, Machine = Machine.I386, Is32BitRequired = true };
			new AssemblyDefUser("App32", new Version(1, 0, 0, 0)).Modules.Add(module);
			module.Write(file);
			var resolver = CreateResolver(null);

			resolver.SetApplication(file);

			Assert.False(resolver.Is64BitProcess);
		}

		// The factory's resolver of a .NET Framework application resolves like the application
		[Fact]
		public void Factory_sets_the_application_of_an_exe_file() {
			var appFile = WriteApp();
			var library = Write("app", "Lib", "2.0.0.0", strongName: true);
			var plugin = Write("plugins", "Plugin", "1.0.0.0", strongName: false);
			WriteConfig(appFile, DependentAssembly("Lib", strongName: true, Redirect("1.0.0.0", "2.0.0.0")));

			foreach (var create in new Func<ICachingAssemblyResolver>[] {
				() => AssemblyResolverFactory.CreateForApp(appFile),
				() => AssemblyResolverFactory.Create(appFile),
			}) {
				var resolver = Assert.IsType<AssemblyResolver>(create());
				resolvers.Add(resolver);
				resolver.UseGAC = false;
				resolver.FindExactMatch = true;
				Assert.Equal(Path.GetDirectoryName(appFile), resolver.ApplicationBase);
				Assert.Equal(appFile + ".config", resolver.ConfigurationFile);
				Assert.True(resolver.Is64BitProcess);
				Assert.Equal(library, Resolve(resolver, Reference("Lib", "1.0.0.0", strongName: true), Load(plugin, resolver)));
			}
		}

		[Fact]
		public void Factory_sets_the_application_of_an_exe_module() {
			var appFile = WriteApp();
			using var appModule = ModuleDefMD.Load(appFile);
			var resolver = Assert.IsType<AssemblyResolver>(AssemblyResolverFactory.Create(appModule));
			// The module is in the resolver's cache, it's disposed here
			resolver.Remove(appModule);
			resolvers.Add(resolver);

			Assert.Equal(Path.GetDirectoryName(appFile), resolver.ApplicationBase);
			Assert.Equal(appFile + ".config", resolver.ConfigurationFile);
		}

		// The application of a DLL isn't known
		[Fact]
		public void Factory_does_not_set_an_application_for_a_dll_file() {
			var library = Write("app", "Lib", "1.0.0.0", strongName: false);

			var resolver = Assert.IsType<AssemblyResolver>(AssemblyResolverFactory.Create(library));
			resolvers.Add(resolver);

			Assert.Null(resolver.ApplicationBase);
			Assert.Null(resolver.ConfigurationFile);
			Assert.Null(resolver.Is64BitProcess);
		}
	}
}
