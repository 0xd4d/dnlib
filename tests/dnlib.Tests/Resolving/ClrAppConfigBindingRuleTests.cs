// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.Tests.Reading;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// The configuration file of a .NET Framework application (<c>app.exe.config</c>) can redirect an assembly
	/// reference to another version (<c>&lt;bindingRedirect&gt;</c>), tell where the file of an assembly is
	/// (<c>&lt;codeBase&gt;</c>) and add directories that are searched (<c>&lt;probing&gt;</c>).
	/// <see cref="AssemblyResolver"/> reads such a file (<see cref="AssemblyResolver.ConfigurationFile"/>). These
	/// tests write config files and ask dnlib for the file of a reference. .NET Framework is asked for the same if
	/// it runs the tests: an AppDomain with that config file loads the reference. If .NET Framework finds a file,
	/// dnlib must find the same file, and if it fails, dnlib must find none (with
	/// <see cref="AssemblyResolver.FindExactMatch"/>, without it dnlib then looks for another version).
	/// <br/>
	/// The expected values are the ones of .NET Framework 4.8 on Windows (a 64-bit process).
	/// </summary>
	public sealed class ClrAppConfigBindingRuleTests : IDisposable {
		// Every copy of the library says where its file is
		const string LibrarySource = @"
public class Library {
	public static string Location => typeof(Library).Assembly.Location;
}
";
		// An instance of Program stores the location or the exception where the code that created it finds it
		const string MainSource = @"
using System;
using System.Runtime.CompilerServices;
public class Program {
	[MethodImpl(MethodImplOptions.NoInlining)]
	static string GetLibraryLocation() => Library.Location;

	public Program() {
		string result;
		try {
			result = GetLibraryLocation();
		}
		catch (Exception ex) {
			result = ""throws "" + ex.GetType().Name;
		}
		AppDomain.CurrentDomain.SetData(""result"", result);
	}
}
";
		const string ReferencedVersion = "1.2.3.4";

		static byte[] CompileLibrary(string version) =>
			CSharpCompiler.Compile($"[assembly: System.Reflection.AssemblyVersion(\"{version}\")]" + LibrarySource, new CSharpCompilerOptions { AssemblyName = "Lib" }).Image;

		static byte[] CompileMain(byte[] library) {
			var options = new CSharpCompilerOptions { AssemblyName = "Main" };
			options.References.Add(library);
			return CSharpCompiler.Compile(MainSource, options).Image;
		}

		// A new key pair in the format of an .snk file
		static StrongNameKey CreateKey() {
			using (var rsa = new System.Security.Cryptography.RSACryptoServiceProvider(2048)) {
				var blob = rsa.ExportCspBlob(includePrivateParameters: true);
				// The key's algorithm id is at offset 4. .NET exports a "key exchange" key (CALG_RSA_KEYX, 0xA400),
				// strong name keys (sn.exe -k) are signature keys (CALG_RSA_SIGN, 0x2400). The key is the same.
				blob[4] = 0x00;
				blob[5] = 0x24;
				return new StrongNameKey(blob);
			}
		}

		static byte[] Sign(byte[] image) => Sign(image, dnlib.PE.Machine.I386);

		static byte[] Sign(byte[] image, dnlib.PE.Machine machine) {
			using (var module = ModuleDefMD.Load(image)) {
				module.Machine = machine;
				var options = new dnlib.DotNet.Writer.ModuleWriterOptions(module);
				options.InitializeStrongNameSigning(module, key);
				var stream = new MemoryStream();
				module.Write(stream, options);
				return stream.ToArray();
			}
		}

		// Three versions of the library, without and with a strong name. The main assembly references the first one.
		static readonly string[] versions = new[] { ReferencedVersion, "2.0.0.0", "3.0.0.0" };
		static readonly StrongNameKey key = CreateKey();
		static readonly byte[][] libraryImages = versions.Select(CompileLibrary).ToArray();
		static readonly byte[][] signedLibraryImages = libraryImages.Select(Sign).ToArray();
		// The libraries with a strong name for a 64-bit CPU (x64)
		static readonly byte[][] signedX64LibraryImages = libraryImages.Select(a => Sign(a, dnlib.PE.Machine.AMD64)).ToArray();
		static readonly byte[] mainImage = CompileMain(libraryImages[0]);
		static readonly byte[] signedMainImage = CompileMain(signedLibraryImages[0]);
		static readonly string token = new PublicKey(key.PublicKey).Token!.ToString();

		readonly TempDirectory directory = new TempDirectory();

		public void Dispose() => directory.Dispose();

		// The directory of the program is "app". The versions of the library are in the directories "v1", "v2" and
		// "v3" in it, and in the directories "out/v1", "out/v2" and "out/v3" that aren't in the program's directory.
		// No directory that is searched by default has the library.
		string WriteFiles(bool signed, bool signedReference, bool x64) {
			var images = x64 ? signedX64LibraryImages : signed ? signedLibraryImages : libraryImages;
			foreach (var parent in new[] { "app", "out" }) {
				for (int i = 0; i < images.Length; i++) {
					var path = Path.Combine(directory.GetPath(parent), "v" + (i + 1));
					Directory.CreateDirectory(path);
					File.WriteAllBytes(Path.Combine(path, "Lib.dll"), images[i]);
				}
			}
			var mainFile = Path.Combine(directory.GetPath("app"), "Main.dll");
			File.WriteAllBytes(mainFile, signedReference ? signedMainImage : mainImage);
			return mainFile;
		}

		// The config file of a test: the content of <configuration><runtime>, or the whole file if it starts with
		// "<configuration" or "<?xml". These are replaced:
		//	{B} {/B}	<assemblyBinding> with the XML namespace that the CLR wants
		//	{I}			<assemblyIdentity> of the library
		//	{D} {/D}	<dependentAssembly> of the library, with a <codeBase> of every version of it (in "app")
		//	{T}			the public key token of the library
		//	{dir}		the test's directory (the directory of "app" and "out")
		//	{url}		the same as a file: URL
		string WriteConfig(string mainFile, string config) {
			const string Identity = "<assemblyIdentity name='Lib' publicKeyToken='{T}' culture='neutral'/>";
			const string CodeBases = "<codeBase version='1.2.3.4' href='v1/Lib.dll'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><codeBase version='3.0.0.0' href='v3/Lib.dll'/>";
			config = config.Replace("{B}", "<assemblyBinding xmlns='urn:schemas-microsoft-com:asm.v1'>").Replace("{/B}", "</assemblyBinding>")
				.Replace("{D}", "<dependentAssembly>{I}" + CodeBases).Replace("{/D}", "</dependentAssembly>")
				.Replace("{I}", Identity).Replace("{T}", token)
				.Replace("{dir}", directory.Path).Replace("{url}", new Uri(directory.Path).AbsoluteUri);
			if (!config.StartsWith("<configuration", StringComparison.Ordinal) && !config.StartsWith("<?xml", StringComparison.Ordinal))
				config = "<configuration><runtime>" + config + "</runtime></configuration>";
			var configFile = mainFile + ".config";
			File.WriteAllText(configFile, config);
			return configFile;
		}

		// A path in the test's directory without the directory
		static string ToRelativePath(string path, string testDirectory) =>
			path.StartsWith(testDirectory, StringComparison.OrdinalIgnoreCase) ? path.Substring(testDirectory.Length + 1).Replace('\\', '/') : "another directory";

		// The file of the library that the resolver finds for the main file's reference: only the version of the
		// reference (after a redirect), like the CLR
		string ReadWithDnlib(string mainFile, string configFile, bool findExactMatch) {
			var resolver = new AssemblyResolver { UseGAC = false, FindExactMatch = findExactMatch };
			resolver.DefaultModuleContext = new ModuleContext(resolver);
			resolver.ApplicationBase = Path.GetDirectoryName(mainFile);
			resolver.ConfigurationFile = configFile;
			using (var module = ModuleDefMD.Load(mainFile, resolver.DefaultModuleContext)) {
				var reference = module.GetAssemblyRefs().Single(a => a.Name == "Lib");
				var assembly = resolver.Resolve(reference, module);
				if (assembly is null)
					return "null";
				try {
					return ToRelativePath(assembly.ManifestModule!.Location, directory.Path);
				}
				finally {
					foreach (var other in assembly.Modules)
						other.Dispose();
				}
			}
		}

		// Runs the code in an AppDomain whose directory is the directory of the program and that has the config file
		string ReadWithTheRuntime(string mainFile, string configFile) {
#if NETFRAMEWORK
			var setup = new AppDomainSetup { ApplicationBase = Path.GetDirectoryName(mainFile), ConfigurationFile = configFile };
			var domain = AppDomain.CreateDomain(nameof(ClrAppConfigBindingRuleTests), null, setup);
			try {
				// The object stays in the AppDomain
				domain.CreateInstance("Main", "Program");
				var result = (string)domain.GetData("result");
				return result.StartsWith("throws ", StringComparison.Ordinal) ? result : ToRelativePath(result, directory.Path);
			}
			finally {
				AppDomain.Unload(domain);
			}
#else
			throw new NotSupportedException();
#endif
		}

		// signed: the library files have a strong name. signedReference: the reference has a public key token.
		// findExactMatch: dnlib only finds the version of the reference.
		void Check(bool signed, bool signedReference, bool findExactMatch, string config, string expectedDnlib, string expectedNetFramework, bool x64 = false) {
			var mainFile = WriteFiles(signed, signedReference, x64);
			var configFile = WriteConfig(mainFile, config);

			ClrReaderComparison.AssertReadOnNetFramework(expectedDnlib, ReadWithDnlib(mainFile, configFile, findExactMatch), expectedNetFramework, () => ReadWithTheRuntime(mainFile, configFile));
		}

		// The reference is to version 1.2.3.4 of a library with a strong name. Every version of the library has a
		// <codeBase>, so the file that's found shows the version that was searched for.
		[Theory]
		[InlineData("", "null", "throws FileNotFoundException")]
		[InlineData("{B}{D}{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		// The versions of a redirect
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.0.0.0-1.9.9.9' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4-1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.5-1.9.9.9' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.0.0.0-1.2.3.3' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.9.9.9-1.0.0.0' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='0.0.0.0-65535.65535.65535.65535' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='0.0.0.0-65535.0.0.0' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='0.0.0.0-65536.0.0.0' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='1.2.3.4'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='9.0.0.0'/>{/D}{/B}", "null", "throws FileNotFoundException")]
		// Versions with less or more than four numbers, and other text
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3-1.2.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2-1.3' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1-2' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4.5' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion=' 1.2.3.4 ' newVersion=' 2.0.0.0 '/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.0.0.0 - 1.9.9.9' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='01.02.03.04' newVersion='02.00.00.00'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='+1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='x'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='x' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect OldVersion='1.2.3.4' NewVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<BindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		// More than one redirect
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/><bindingRedirect oldVersion='1.2.3.4' newVersion='3.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='3.0.0.0'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v3/Lib.dll", "app/v3/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.0.0.0-1.9.9.9' newVersion='2.0.0.0'/><bindingRedirect oldVersion='1.2.3.4' newVersion='3.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/><bindingRedirect oldVersion='2.0.0.0' newVersion='3.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='2.0.0.0' newVersion='3.0.0.0'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='x' newVersion='3.0.0.0'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='3.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='9.0.0.0' newVersion='3.0.0.0'/>{/D}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}{/D}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='3.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}{B}{D}<bindingRedirect oldVersion='2.0.0.0' newVersion='3.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		// The redirect and the <codeBase> elements are in two <dependentAssembly>
		[InlineData("{B}<dependentAssembly>{I}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{D}{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}{/D}<dependentAssembly>{I}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		// Where the elements are
		[InlineData("<assemblyBinding>{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}</assemblyBinding>", "null", "throws FileNotFoundException")]
		[InlineData("<assemblyBinding xmlns='urn:schemas-microsoft-com:asm.v2'>{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}</assemblyBinding>", "null", "throws FileNotFoundException")]
		[InlineData("<assemblyBinding xmlns='URN:schemas-microsoft-com:asm.v1'>{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}</assemblyBinding>", "null", "throws FileNotFoundException")]
		[InlineData("<a:assemblyBinding xmlns:a='urn:schemas-microsoft-com:asm.v1'><a:dependentAssembly><a:assemblyIdentity name='Lib' publicKeyToken='{T}'/><a:codeBase version='2.0.0.0' href='v2/Lib.dll'/><a:bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></a:dependentAssembly></a:assemblyBinding>", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("<AssemblyBinding xmlns='urn:schemas-microsoft-com:asm.v1'>{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}</AssemblyBinding>", "null", "throws FileNotFoundException")]
		[InlineData("{B}<DependentAssembly>{I}<codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></DependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<other>{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}</other>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("<other>{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}</other>", "null", "throws FileNotFoundException")]
		[InlineData("{B}{D}<other><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></other>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect xmlns='' oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("<configuration>{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}</configuration>", "null", "throws FileNotFoundException")]
		[InlineData("<configuration><other><runtime>{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}</runtime></other></configuration>", "null", "throws FileNotFoundException")]
		[InlineData("<configuration><Runtime>{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}</Runtime></configuration>", "null", "throws FileNotFoundException")]
		[InlineData("<configuration xmlns='urn:x'><runtime>{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}</runtime></configuration>", "null", "throws FileNotFoundException")]
		[InlineData("<configuration><runtime xmlns='urn:x'>{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}</runtime></configuration>", "null", "throws FileNotFoundException")]
		[InlineData("<configuration><runtime/><runtime>{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}</runtime></configuration>", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("<Configuration><runtime>{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}</runtime></Configuration>", "null", "throws FileNotFoundException")]
		[InlineData("<?xml version='1.0' encoding='utf-8'?><!-- c --><configuration><configSections/><startup/><runtime><gcServer enabled='true'/>{B}<publisherPolicy apply='no'/>{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}</runtime></configuration>", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("<configuration><runtime>{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}</runtime><not closed></configuration>", "null", "throws FileNotFoundException")]
		[InlineData("<configuration><runtime>{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}</runtime></configuration><more/>", "null", "throws FileNotFoundException")]
		[InlineData("<!DOCTYPE configuration [<!ENTITY e 'x'>]><configuration><runtime>{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}</runtime></configuration>", "null", "throws FileNotFoundException")]
		// The assembly of a <dependentAssembly>
		[InlineData("{B}<dependentAssembly><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/>{I}</dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Other' publicKeyToken='{T}'/>{I}<codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly>{I}<assemblyIdentity name='Other' publicKeyToken='{T}'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='lib' publicKeyToken='{T}'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name=' Lib ' publicKeyToken='{T}'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib.dll' publicKeyToken='{T}'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='null'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='0123456789abcdef'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken=' {T} '/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}00'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' culture=''/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' culture='Neutral'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' culture='de'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='msil'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='ia64'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' version='9.9.9.9'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity Name='Lib' PublicKeyToken='{T}'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='MSIL'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileLoadException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='x86'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='arm'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='none'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		// processorArchitecture='' isn't a case: .NET Framework 4.8 then stops the process (an access violation)
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='x'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' culture=' neutral '/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' culture='*'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}'/><assemblyIdentity name='Lib' publicKeyToken='{T}'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/><assemblyIdentity name='Other' publicKeyToken='{T}'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/><assemblyIdentity/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		// A number that starts with 0
		[InlineData("{B}{D}<bindingRedirect oldVersion='01.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.00'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.04' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.0.0.0-1.9.9.09' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='01.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version=' 1.2.3.4 ' href='v1/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.04-1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4-1.2.3.04' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4-1.2.3.010' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4-1.2.3.07' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.03.0-1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.0-1.2.03.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='02.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.01'/>{/D}{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.00.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='3.0.0.0x'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4x' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.-0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='0x1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='0x2.0.0.0'/>{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		// processorArchitecture and other elements
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='msil'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='x86'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly>{I}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly><dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='2.0.0.0' href='v2/Lib.dll'/></dependentAssembly><dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='2.0.0.0' href='v2/Lib.dll'/></dependentAssembly><dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='msil'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<probing privatePath='v2'/><dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileLoadException")]
		[InlineData("{B}<probing privatePath='v2'/><dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='msil'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly><dependentAssembly>{I}<codeBase version='1.2.3.4' href='../out/v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='../out/v1/Lib.dll'/></dependentAssembly><dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "out/v1/Lib.dll", "out/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<bindingRedirect oldVersion='1.2.3.4' newVersion='3.0.0.0'/><codeBase version='3.0.0.0' href='v3/Lib.dll'/></dependentAssembly><dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v3/Lib.dll", "app/v3/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly><dependentAssembly>{I}<bindingRedirect oldVersion='1.2.3.4' newVersion='3.0.0.0'/><codeBase version='3.0.0.0' href='v3/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileLoadException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='msil'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly><dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><bindingRedirect oldVersion='1.2.3.4' newVersion='3.0.0.0'/><codeBase version='3.0.0.0' href='v3/Lib.dll'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		// appliesTo: the tests run on the CLR v4.0.30319
		[InlineData("<assemblyBinding xmlns='urn:schemas-microsoft-com:asm.v1' appliesTo='v4.0.30319'>{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}</assemblyBinding>", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("<assemblyBinding xmlns='urn:schemas-microsoft-com:asm.v1' appliesTo='V4.0.30319'>{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}</assemblyBinding>", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("<assemblyBinding xmlns='urn:schemas-microsoft-com:asm.v1' appliesTo=' v4.0.30319 '>{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}</assemblyBinding>", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("<assemblyBinding xmlns='urn:schemas-microsoft-com:asm.v1' appliesTo='v2.0.50727'>{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}</assemblyBinding>", "null", "throws FileNotFoundException")]
		[InlineData("<assemblyBinding xmlns='urn:schemas-microsoft-com:asm.v1' appliesTo='v4.0'>{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}</assemblyBinding>", "null", "throws FileNotFoundException")]
		[InlineData("<assemblyBinding xmlns='urn:schemas-microsoft-com:asm.v1' appliesTo='4.0.30319'>{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}</assemblyBinding>", "null", "throws FileNotFoundException")]
		[InlineData("<assemblyBinding xmlns='urn:schemas-microsoft-com:asm.v1' appliesTo=''>{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}</assemblyBinding>", "null", "throws FileNotFoundException")]
		[InlineData("<assemblyBinding xmlns='urn:schemas-microsoft-com:asm.v1' appliesTo='v2.0.50727'>{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='3.0.0.0'/>{/D}</assemblyBinding>{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("<assemblyBinding xmlns='urn:schemas-microsoft-com:asm.v1' appliesTo='v4.0.30319'>{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='3.0.0.0'/>{/D}</assemblyBinding>{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v3/Lib.dll", "app/v3/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}<assemblyBinding xmlns='urn:schemas-microsoft-com:asm.v1' appliesTo='v4.0.30319'>{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='3.0.0.0'/>{/D}</assemblyBinding>", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		// <codeBase> of a library with a strong name
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='v1\\Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href=' v1/Lib.dll '/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='v1/../v1/./Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='../out/v1/Lib.dll'/></dependentAssembly>{/B}", "out/v1/Lib.dll", "out/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='{dir}\\out\\v1\\Lib.dll'/></dependentAssembly>{/B}", "out/v1/Lib.dll", "out/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='{url}/out/v1/Lib.dll'/></dependentAssembly>{/B}", "out/v1/Lib.dll", "out/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='{url}/app/v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='v1'/></dependentAssembly>{/B}", "null", "throws FileLoadException")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='v1/'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='v1/Missing.dll'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='v2/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileLoadException")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='2.0.0.0' href='v1/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3' href='v1/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='' href='v1/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase href='v1/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href=''/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='v1/Missing.dll'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='v1/Lib.dll'/><codeBase version='1.2.3.4' href='../out/v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='../out/v1/Lib.dll'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "out/v1/Lib.dll", "out/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly><dependentAssembly>{I}<codeBase version='1.2.3.4' href='../out/v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='2.0.0.0' href='v2/Lib.dll'/></dependentAssembly><dependentAssembly>{I}<codeBase version='1.2.3.4' href='../out/v1/Lib.dll'/></dependentAssembly>{/B}", "out/v1/Lib.dll", "out/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='http://localhost:1/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		// <probing>: the versions are in the directories v1, v2 and v3
		[InlineData("{B}<probing privatePath='v1'/>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<probing privatePath='v2;v1'/>{/B}", "null", "throws FileLoadException")]
		[InlineData("{B}<probing privatePath='v2'/>{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		public void LibraryWithAStrongName(string config, string expectedDnlib, string expectedNetFramework) =>
			Check(signed: true, signedReference: true, findExactMatch: true, config, expectedDnlib, expectedNetFramework);

		// The library has no strong name: the CLR doesn't check its version
		[Theory]
		[InlineData("", "null", "throws FileNotFoundException")]
		// <probing>
		[InlineData("{B}<probing privatePath='v1'/>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<probing privatePath='v2'/>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<probing privatePath='v2;v1'/>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<probing privatePath=' v1 '/>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<probing privatePath='missing; v1 ;v2'/>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<probing privatePath=';;v1'/>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<probing privatePath='v1,v2'/>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<probing privatePath='v1/'/>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<probing privatePath='.\\v1'/>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<probing privatePath='v2\\..\\v1'/>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<probing privatePath='..\\app\\v1'/>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<probing privatePath='..\\out\\v1'/>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<probing privatePath='{dir}\\app\\v1'/>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<probing privatePath='{dir}\\out\\v1'/>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<probing privatePath='{url}/app/v1'/>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<probing privatePath=''/>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<probing/>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<probing PrivatePath='v1'/>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<Probing privatePath='v1'/>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<probing privatePath='v1'/><probing privatePath='v2'/>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<probing privatePath='v2'/><probing privatePath='v1'/>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<probing privatePath='missing'/><probing privatePath='v1'/>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<probing privatePath='missing'/>{/B}{B}<probing privatePath='v1'/>{/B}", "null", "throws FileNotFoundException")]
		// Where the element is
		[InlineData("<assemblyBinding><probing privatePath='v1'/></assemblyBinding>", "null", "throws FileNotFoundException")]
		[InlineData("<assemblyBinding xmlns='urn:x'><probing privatePath='v1'/></assemblyBinding>", "null", "throws FileNotFoundException")]
		[InlineData("<a:assemblyBinding xmlns:a='urn:schemas-microsoft-com:asm.v1'><a:probing privatePath='v1'/></a:assemblyBinding>", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("<probing privatePath='v1'/>", "null", "throws FileNotFoundException")]
		[InlineData("<probing xmlns='urn:schemas-microsoft-com:asm.v1' privatePath='v1'/>", "null", "throws FileNotFoundException")]
		[InlineData("{B}<other><probing privatePath='v1'/></other>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><probing privatePath='v1'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("<other>{B}<probing privatePath='v1'/>{/B}</other>", "null", "throws FileNotFoundException")]
		[InlineData("<configuration>{B}<probing privatePath='v1'/>{/B}</configuration>", "null", "throws FileNotFoundException")]
		[InlineData("<configuration><probing privatePath='v1'/></configuration>", "null", "throws FileNotFoundException")]
		[InlineData("<configuration><other><runtime>{B}<probing privatePath='v1'/>{/B}</runtime></other></configuration>", "null", "throws FileNotFoundException")]
		[InlineData("<other><runtime>{B}<probing privatePath='v1'/>{/B}</runtime></other>", "null", "throws FileNotFoundException")]
		[InlineData("<assemblyBinding xmlns='urn:schemas-microsoft-com:asm.v1' appliesTo='v2.0.50727'><probing privatePath='v1'/></assemblyBinding>", "null", "throws FileNotFoundException")]
		[InlineData("<assemblyBinding xmlns='urn:schemas-microsoft-com:asm.v1' appliesTo='v4.0.30319'><probing privatePath='v1'/></assemblyBinding>", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("<configuration><runtime>{B}<probing privatePath='v1'/>{/B}</runtime><not closed></configuration>", "null", "throws FileNotFoundException")]
		// A redirect isn't used
		[InlineData("{B}<probing privatePath='v1;v2'/><dependentAssembly><assemblyIdentity name='Lib'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<probing privatePath='v2'/><dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='null'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		// <codeBase>
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='null'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken=''/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' culture='neutral'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib'/><codeBase version='9.9.9.9' href='v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib'/><codeBase href='v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib'/><codeBase version='1.2.3.4' href='v2/Lib.dll'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib'/><codeBase version='1.2.3.4' href='v2/Lib.dll'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib'/><codeBase version='1.2.3.4' href='v1/Missing.dll'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib'/><codeBase version='1.2.3.4' href='v1/Missing.dll'/></dependentAssembly><probing privatePath='v1'/>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib'/><codeBase version='1.2.3.4' href='v2/Lib.dll'/></dependentAssembly><probing privatePath='v1'/>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib'/><codeBase version='1.2.3.4' href='../out/v1/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileLoadException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib'/><codeBase version='1.2.3.4' href='{dir}\\out\\v1\\Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileLoadException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib'/><codeBase version='1.2.3.4' href='{url}/out/v1/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileLoadException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib'/><codeBase version='1.2.3.4' href='{dir}\\app\\v1\\Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib'/><codeBase version='1.2.3.4' href='{url}/app/v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib'/><codeBase version='1.2.3.4' href='../app/v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<probing privatePath='{url}/out/v1'/>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("<assemblyBinding xmlns='urn:schemas-microsoft-com:asm.v1' appliesTo='v2.0.50727'><probing privatePath='missing'/></assemblyBinding>{B}<probing privatePath='v1'/>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<probing/><probing privatePath='v1'/>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<probing privatePath=''/><probing privatePath='v1'/>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<probing xmlns='' privatePath='missing'/><probing privatePath='v1'/>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		public void LibraryWithoutAStrongName(string config, string expectedDnlib, string expectedNetFramework) =>
			Check(signed: false, signedReference: false, findExactMatch: true, config, expectedDnlib, expectedNetFramework);

		// The reference has no public key token, but the files of the library have a strong name
		[Theory]
		[InlineData("{B}<probing privatePath='v1'/>{/B}", "null", "throws FileLoadException")]
		[InlineData("{B}<probing privatePath='v2'/>{/B}", "null", "throws FileLoadException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileLoadException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib'/><codeBase version='1.2.3.4' href='../out/v1/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileLoadException")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "null", "throws FileNotFoundException")]
		public void ReferenceWithoutAPublicKeyTokenToALibraryWithAStrongName(string config, string expectedDnlib, string expectedNetFramework) =>
			Check(signed: true, signedReference: false, findExactMatch: true, config, expectedDnlib, expectedNetFramework);

		// The reference has a public key token, but the files of the library have no strong name
		[Theory]
		[InlineData("{B}<probing privatePath='v1'/>{/B}", "null", "throws FileLoadException")]
		[InlineData("{B}{D}{/D}{/B}", "null", "throws FileLoadException")]
		public void ReferenceWithAPublicKeyTokenToALibraryWithoutAStrongName(string config, string expectedDnlib, string expectedNetFramework) =>
			Check(signed: false, signedReference: true, findExactMatch: true, config, expectedDnlib, expectedNetFramework);

		static void SkipUnlessWindows() =>
			Assert.SkipUnless(System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows), "The paths are other files if this isn't Windows");

		// file: URLs that only are files on Windows (the directory starts with a drive)
		[Theory]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='FILE:///{dir}/out/v1/Lib.dll'/></dependentAssembly>{/B}", "out/v1/Lib.dll", "out/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='file://{dir}/out/v1/Lib.dll'/></dependentAssembly>{/B}", "out/v1/Lib.dll", "out/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='file:{dir}/out/v1/Lib.dll'/></dependentAssembly>{/B}", "out/v1/Lib.dll", "out/v1/Lib.dll")]
		public void LibraryWithAStrongNameOnWindows(string config, string expectedDnlib, string expectedNetFramework) {
			SkipUnlessWindows();
			Check(signed: true, signedReference: true, findExactMatch: true, config, expectedDnlib, expectedNetFramework);
		}

		// Windows finds a directory if the name has other upper and lower case letters
		[Theory]
		[InlineData("{B}<probing privatePath='V1'/>{/B}", "app/V1/Lib.dll", "app/V1/Lib.dll")]
		[InlineData("{B}<probing privatePath='file:{dir}\\app\\v1'/>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		public void LibraryWithoutAStrongNameOnWindows(string config, string expectedDnlib, string expectedNetFramework) {
			SkipUnlessWindows();
			Check(signed: false, signedReference: false, findExactMatch: true, config, expectedDnlib, expectedNetFramework);
		}

		// The files of the library are compiled for x64 (the reference and the tests' process are the same)
		[Theory]
		[InlineData("{B}{D}{/D}{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}{D}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/>{/D}{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<probing privatePath='v1'/>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='msil'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileLoadException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='x86'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='msil'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='x86'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileNotFoundException")]
		[InlineData("{B}<dependentAssembly>{I}<bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly><dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='2.0.0.0' href='v2/Lib.dll'/></dependentAssembly><dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='2.0.0.0' href='v2/Lib.dll'/></dependentAssembly><dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='msil'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<probing privatePath='v2'/><dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<probing privatePath='v2'/><dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='msil'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "null", "throws FileLoadException")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly><dependentAssembly>{I}<codeBase version='1.2.3.4' href='../out/v1/Lib.dll'/></dependentAssembly>{/B}", "app/v1/Lib.dll", "app/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<codeBase version='1.2.3.4' href='../out/v1/Lib.dll'/></dependentAssembly><dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><codeBase version='1.2.3.4' href='v1/Lib.dll'/></dependentAssembly>{/B}", "out/v1/Lib.dll", "out/v1/Lib.dll")]
		[InlineData("{B}<dependentAssembly>{I}<bindingRedirect oldVersion='1.2.3.4' newVersion='3.0.0.0'/><codeBase version='3.0.0.0' href='v3/Lib.dll'/></dependentAssembly><dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly>{/B}", "app/v3/Lib.dll", "app/v3/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly><dependentAssembly>{I}<bindingRedirect oldVersion='1.2.3.4' newVersion='3.0.0.0'/><codeBase version='3.0.0.0' href='v3/Lib.dll'/></dependentAssembly>{/B}", "app/v2/Lib.dll", "app/v2/Lib.dll")]
		[InlineData("{B}<dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='msil'/><codeBase version='2.0.0.0' href='v2/Lib.dll'/><bindingRedirect oldVersion='1.2.3.4' newVersion='2.0.0.0'/></dependentAssembly><dependentAssembly><assemblyIdentity name='Lib' publicKeyToken='{T}' processorArchitecture='amd64'/><bindingRedirect oldVersion='1.2.3.4' newVersion='3.0.0.0'/><codeBase version='3.0.0.0' href='v3/Lib.dll'/></dependentAssembly>{/B}", "null", "throws FileLoadException")]
		public void LibraryForX64WithAStrongName(string config, string expectedDnlib, string expectedNetFramework) {
			Assert.SkipUnless(IntPtr.Size == 8, "A 32-bit process doesn't load an assembly for x64");
			Check(signed: true, signedReference: true, findExactMatch: true, config, expectedDnlib, expectedNetFramework, x64: true);
		}
	}
}
