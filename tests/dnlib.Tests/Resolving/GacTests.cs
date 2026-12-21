// dnlib: See LICENSE.txt for more info

using System;
using System.Linq;
using System.Runtime.InteropServices;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// <see cref="AssemblyResolver"/> also looks in the global assembly cache (GAC) of .NET Framework on Windows,
	/// or of Mono if the tests run on Mono. A GAC has a directory for every assembly, with a directory for every
	/// version, culture and public key token of it. The tests resolve Accessibility.dll, a small assembly of
	/// .NET Framework that .NET doesn't have, so it can't be found next to the runtime's files.
	/// </summary>
	public class GacTests {
		const string AssemblyInTheGac = "Accessibility, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a";

		static void SkipIfThereIsNoGac() =>
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || Type.GetType("Mono.Runtime") is not null,
				"Only Windows (.NET Framework) and Mono have a GAC");

		// Resolves a reference and returns the file that was found, or null
		static string? Resolve(AssemblyResolver resolver, string assemblyFullName) {
			resolver.DefaultModuleContext = new ModuleContext(resolver);
			try {
				var assembly = resolver.Resolve(new AssemblyNameInfo(assemblyFullName), sourceModule: null);
				if (assembly is null)
					return null;
				Assert.Equal("Accessibility", assembly.Name);
				return assembly.ManifestModule!.Location;
			}
			finally {
				// The resolver keeps the files open
				foreach (var module in resolver.GetCachedAssemblies().Distinct().SelectMany(a => a.Modules).ToList())
					module.Dispose();
				resolver.Clear();
			}
		}

		static bool IsInTheGac(string? file) =>
			file is not null && file.Replace('\\', '/').IndexOf("/gac", StringComparison.OrdinalIgnoreCase) >= 0;

		[Fact]
		public void AssemblyIsFoundInTheGac() {
			SkipIfThereIsNoGac();

			var file = Resolve(new AssemblyResolver(), AssemblyInTheGac);

			Assert.True(IsInTheGac(file), file);
			// The directory has the version and the public key token
			Assert.Contains("4.0.0.0__b03f5f7f11d50a3a", file, StringComparison.Ordinal);
		}

		[Fact]
		public void GacIsNotSearchedIfItIsDisabled() {
			SkipIfThereIsNoGac();

			var file = Resolve(new AssemblyResolver { UseGAC = false }, AssemblyInTheGac);

			// It's not found, or it's the file in the runtime's directory
			Assert.False(IsInTheGac(file), file);
		}

		// The GAC has no version 4.0.9.9: any version is returned, unless only that version is wanted
		[Theory, InlineData(false), InlineData(true)]
		public void OtherVersionInTheGacIsOnlyFoundWithoutFindExactMatch(bool findExactMatch) {
			SkipIfThereIsNoGac();
			var resolver = new AssemblyResolver { FindExactMatch = findExactMatch, EnableFrameworkRedirect = false };

			var file = Resolve(resolver, AssemblyInTheGac.Replace("4.0.0.0", "4.0.9.9"));

			if (findExactMatch)
				Assert.Null(file);
			else
				Assert.True(IsInTheGac(file), file);
		}

		[Fact]
		public void AssemblyWithAnotherPublicKeyTokenIsNotTheSameAssembly() {
			SkipIfThereIsNoGac();
			var resolver = new AssemblyResolver { FindExactMatch = true };

			Assert.Null(Resolve(resolver, AssemblyInTheGac.Replace("b03f5f7f11d50a3a", "0123456789abcdef")));
		}

		// A name that can't be a file name isn't found, and nothing throws
		[Theory]
		[InlineData("Bad\0Name")]
		[InlineData("Bad|<>\"Name")]
		[InlineData("")]
		public void InvalidNameIsNotFound(string name) {
			var assemblyName = new AssemblyNameInfo { Name = name, Version = new Version(4, 0, 0, 0), PublicKeyOrToken = new PublicKeyToken("b03f5f7f11d50a3a") };
			foreach (bool findExactMatch in new[] { false, true }) {
				var resolver = new AssemblyResolver { FindExactMatch = findExactMatch };
				resolver.DefaultModuleContext = new ModuleContext(resolver);

				Assert.Null(resolver.Resolve(assemblyName, sourceModule: null));
			}
		}

		// The GAC of .NET Framework has directories for 32-bit and 64-bit assemblies (GAC_32, GAC_64), mscorlib.dll
		// is in both. The CLR uses the one of the process.
		[Theory, Trait(TestCategories.Name, TestCategories.WindowsOnly)]
		[InlineData(true, "GAC_64")]
		[InlineData(false, "GAC_32")]
		public void AssemblyOfTheProcessArchitectureIsFoundInTheGac(bool is64BitProcess, string expectedDirectory) {
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && Environment.Is64BitOperatingSystem, "Only 64-bit Windows has both directories");
			const string mscorlib = "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";

			// The application's process architecture
			Assert.Contains("\\" + expectedDirectory + "\\", ResolveFile(new AssemblyResolver { Is64BitProcess = is64BitProcess }, mscorlib, sourceModule: null), StringComparison.Ordinal);

			// It's not known: the module with the reference decides (a module for any CPU is used by a 64-bit process)
			var module = new ModuleDefUser("x.dll") { RuntimeVersion = dnlib.DotNet.MD.MDHeaderRuntimeVersion.MS_CLR_40 };
			if (!is64BitProcess)
				module.Is32BitRequired = true;
			Assert.Contains("\\" + expectedDirectory + "\\", ResolveFile(new AssemblyResolver(), mscorlib, module), StringComparison.Ordinal);
			// The application's architecture is used if it's known
			Assert.Contains("\\" + expectedDirectory + "\\", ResolveFile(new AssemblyResolver { Is64BitProcess = is64BitProcess }, mscorlib, new ModuleDefUser("y.dll") { Is32BitRequired = is64BitProcess }), StringComparison.Ordinal);
		}

		[Fact, Trait(TestCategories.Name, TestCategories.WindowsOnly)]
		public void AssemblyIsFoundInTheGacOfA64BitProcessIfThereIsNoModule() {
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && Environment.Is64BitOperatingSystem, "Only 64-bit Windows has both directories");

			Assert.Contains("\\GAC_64\\", ResolveFile(new AssemblyResolver(), "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", sourceModule: null), StringComparison.Ordinal);
		}

		// An EXE file can be in the GAC too, eg. MSBuild.exe of .NET Framework.
		// Fixed in this commit: only DLL files were found.
		[Theory, InlineData(true), InlineData(false), Trait(TestCategories.Name, TestCategories.WindowsOnly)]
		public void ExeFileIsFoundInTheGac(bool findExactMatch) {
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "Only the GAC of .NET Framework has MSBuild.exe");
			// Another version than the one in the GAC if any version is good enough
			var name = $"MSBuild, Version={(findExactMatch ? "4.0.0.0" : "4.0.9.9")}, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a";

			var file = ResolveFile(new AssemblyResolver { FindExactMatch = findExactMatch }, name, sourceModule: null);

			Assert.NotNull(file);
			Assert.True(IsInTheGac(file), file);
			Assert.EndsWith("MSBuild.exe", file, StringComparison.OrdinalIgnoreCase);
		}

		static string? ResolveFile(AssemblyResolver resolver, string assemblyFullName, ModuleDef? sourceModule) {
			resolver.DefaultModuleContext = new ModuleContext(resolver);
			resolver.EnableFrameworkRedirect = false;
			try {
				return resolver.Resolve(new AssemblyNameInfo(assemblyFullName), sourceModule)?.ManifestModule!.Location;
			}
			finally {
				// The resolver keeps the files open
				foreach (var module in resolver.GetCachedAssemblies().Distinct().SelectMany(a => a.Modules).ToList())
					module.Dispose();
				resolver.Clear();
			}
		}
	}
}
