// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using Xunit;

namespace dnlib.Tests.Loading {
	/// <summary>
	/// <c>module.CorLibTypes.AssemblyRef</c> is the reference to the assembly with <c>System.Object</c>,
	/// <c>System.Int32</c> etc: the module's "core library". A file doesn't say which of its references that
	/// is, so <see cref="ModuleDefMD"/> looks at their names. A file without a reference to a core library
	/// gets a reference to the mscorlib of the runtime it was compiled for.
	/// </summary>
	public class CoreLibraryReferenceTests {
		static readonly PublicKeyToken frameworkToken = new("b77a5c561934e089");
		static readonly PublicKeyToken contractsToken = new("b03f5f7f11d50a3a");

		// Creates a module with a class for every reference (the class's base type is in that assembly),
		// writes it and loads it
		static ModuleDefMD CreateModule(string runtimeVersion, params AssemblyRefUser[] references) {
			var module = new ModuleDefUser("Test.dll") { RuntimeVersion = runtimeVersion };
			new AssemblyDefUser("Test", new Version(1, 0, 0, 0)).Modules.Add(module);
			foreach (var reference in references)
				module.Types.Add(new TypeDefUser("Ns", "ClassOf" + reference.Name + reference.Version.Major, new TypeRefUser(module, "System", "Object", reference)));
			var stream = new MemoryStream();
			module.Write(stream);
			var written = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal((uint)references.Length, written.TablesStream.AssemblyRefTable.Rows);
			return written;
		}

		static AssemblyRefUser Reference(string name, string version, PublicKeyToken token) => new(name, new Version(version), token);

		static string GetCoreLibrary(ModuleDefMD module) {
			var reference = module.CorLibTypes.AssemblyRef;
			return $"{reference.Name} {reference.Version}";
		}

		[Fact]
		public void NewestMscorlibIsTheCoreLibrary() {
			using var module = CreateModule(MDHeaderRuntimeVersion.MS_CLR_40,
					Reference("mscorlib", "2.0.0.0", frameworkToken), Reference("mscorlib", "4.0.0.0", frameworkToken), Reference("System", "4.0.0.0", frameworkToken));
			Assert.Equal("mscorlib 4.0.0.0", GetCoreLibrary(module));
		}

		// The name of a known mscorlib isn't case-sensitive
		[Fact]
		public void NameOfTheKnownMscorlibIsNotCaseSensitive() {
			using var module = CreateModule(MDHeaderRuntimeVersion.MS_CLR_40,
					Reference("mscorlib", "9.9.9.9", frameworkToken), Reference("MSCorLib", "2.0.0.0", frameworkToken), Reference("System.Runtime", "10.0.0.0", contractsToken));
			Assert.Equal("MSCorLib 2.0.0.0", GetCoreLibrary(module));
		}

		// Fixed in this commit: Load() created the full name of every reference: 113 MB if a 33 KB file has long names
		[Fact]
		public void FullNamesOfOtherReferencesAreNotCreated() {
			var module = new ModuleDefUser("Test.dll");
			new AssemblyDefUser("Test", new Version(1, 0, 0, 0)).Modules.Add(module);
			// The culture is only converted to a string if the full name is created
			var culture = new string('c', 20000);
			for (int i = 0; i < 500; i++)
				module.Types.Add(new TypeDefUser("Ns", "Class" + i, new TypeRefUser(module, "System", "Object", new AssemblyRefUser("Lib" + i, new Version(1, 0, 0, 0), frameworkToken, culture))));
			var stream = new MemoryStream();
			module.Write(stream);
			var image = stream.ToArray();

#if NET
			long before = GC.GetAllocatedBytesForCurrentThread();
#endif
			using var written = ModuleDefMD.Load(image);
#if NET
			// The UTF-8 cultures are 10 MB. It was 75 MB with the full names.
			long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
			Assert.InRange(allocated, 0, 15 * 1024 * 1024);
#endif
			Assert.Equal(500U, written.TablesStream.AssemblyRefTable.Rows);
			Assert.Equal(culture, written.GetAssemblyRef("Lib499")!.Culture);
		}

		// A .NET Standard library that also references the facade of .NET: System.Runtime comes first
		[Fact]
		public void SystemRuntimeIsPreferredToNetstandardAndMscorlib() {
			using var module = CreateModule(MDHeaderRuntimeVersion.MS_CLR_40,
					Reference("netstandard", "2.0.0.0", new PublicKeyToken("cc7b13ffcd2ddd51")), Reference("System.Runtime", "4.2.0.0", contractsToken),
					Reference("mscorlib", "9.9.9.9", new PublicKeyToken("0102030405060708")));
			Assert.Equal("System.Runtime 4.2.0.0", GetCoreLibrary(module));
		}

		[Fact]
		public void SystemPrivateCoreLibIsPreferredToSystemRuntime() {
			using var module = CreateModule(MDHeaderRuntimeVersion.MS_CLR_40,
					Reference("System.Runtime", "10.0.0.0", contractsToken), Reference("System.Private.CoreLib", "10.0.0.0", new PublicKeyToken("7cec85d7bea7798e")));
			Assert.Equal("System.Private.CoreLib 10.0.0.0", GetCoreLibrary(module));
		}

		[Fact]
		public void HighestVersionOfTheSameCoreLibraryIsUsed() {
			using var module = CreateModule(MDHeaderRuntimeVersion.MS_CLR_40,
					Reference("System.Runtime", "4.0.0.0", contractsToken), Reference("System.Runtime", "8.0.0.0", contractsToken), Reference("System.Runtime", "6.0.0.0", contractsToken));
			Assert.Equal("System.Runtime 8.0.0.0", GetCoreLibrary(module));
		}

		// The writer writes the core library reference first. If the last one were used, it'd be another one after every write.
		[Fact]
		public void FirstOfTwoReferencesWithTheSameVersionIsUsed() {
			PublicKeyToken first = contractsToken, second = new("0102030405060708");
			var module = CreateModule(MDHeaderRuntimeVersion.MS_CLR_40,
					Reference("System.Runtime", "6.0.0.0", second), Reference("System.Runtime", "8.0.0.0", first), Reference("System.Runtime", "8.0.0.0", second));
			for (int i = 0; i < 3; i++) {
				Assert.Equal("System.Runtime 8.0.0.0", GetCoreLibrary(module));
				Assert.Equal(first, module.CorLibTypes.AssemblyRef.PublicKeyOrToken);
				Assert.Same(module.CorLibTypes.AssemblyRef, module.GetAssemblyRef("System.Runtime"));
				var stream = new MemoryStream();
				module.Write(stream);
				module.Dispose();
				module = ModuleDefMD.Load(stream.ToArray());
			}
			module.Dispose();
		}

		// Found by mutation testing: a netstandard reference comes before an mscorlib that isn't a known one
		[Fact]
		public void NetstandardIsPreferredToAnUnknownMscorlib() {
			using var module = CreateModule(MDHeaderRuntimeVersion.MS_CLR_40,
					Reference("mscorlib", "9.9.9.9", new PublicKeyToken("0102030405060708")), Reference("netstandard", "2.0.0.0", new PublicKeyToken("cc7b13ffcd2ddd51")));
			Assert.Equal("netstandard 2.0.0.0", GetCoreLibrary(module));
		}

		const string silverlightToken = "7cec85d7bea7798e";
		const string zuneToken = "e92a8b81eba7ceb7";
		const string compactFrameworkToken = "969db8053d3322ac";

		// Found by mutation testing: the known mscorlibs (.NET Framework, Silverlight, Zune, Compact Framework) have
		// a priority. The reference with the highest priority is the core library, wherever it is in the table
		// and whatever its version is.
		[Theory]
		[InlineData("2.0.0.0", compactFrameworkToken, "1.0.5000.0", "b77a5c561934e089", "mscorlib 1.0.5000.0")]
		[InlineData("3.5.0.0", zuneToken, "2.0.5.0", silverlightToken, "mscorlib 2.0.5.0")]
		[InlineData("2.0.0.0", compactFrameworkToken, "3.5.0.0", zuneToken, "mscorlib 3.5.0.0")]
		[InlineData("1.0.3300.0", "b77a5c561934e089", "3.5.0.0", compactFrameworkToken, "mscorlib 3.5.0.0")]
		public void KnownMscorlibWithTheHighestPriorityIsTheCoreLibrary(string version1, string token1, string version2, string token2, string expected) {
			using var module = CreateModule(MDHeaderRuntimeVersion.MS_CLR_20,
					Reference("mscorlib", version1, new PublicKeyToken(token1)), Reference("mscorlib", version2, new PublicKeyToken(token2)));
			Assert.Equal(expected, GetCoreLibrary(module));
		}

		// Found by mutation testing: .NET Framework 1.0's mscorlib and the Compact Framework's 2.0.0.0 have the same
		// priority, so it's the first one
		[Fact]
		public void FirstOfTwoKnownMscorlibsWithTheSamePriorityIsTheCoreLibrary() {
			using var module = CreateModule(MDHeaderRuntimeVersion.MS_CLR_10,
					Reference("mscorlib", "1.0.3300.0", frameworkToken), Reference("mscorlib", "2.0.0.0", new PublicKeyToken(compactFrameworkToken)));
			Assert.Equal("mscorlib 1.0.3300.0", GetCoreLibrary(module));
		}

		// Found by mutation testing: the caller can say which reference is the core library
		[Fact]
		public void CoreLibraryOfTheOptionsIsUsed() {
			byte[] image;
			using (var module = CreateModule(MDHeaderRuntimeVersion.MS_CLR_40, Reference("mscorlib", "4.0.0.0", frameworkToken))) {
				var stream = new MemoryStream();
				module.Write(stream);
				image = stream.ToArray();
			}
			var myCoreLibrary = Reference("MyCoreLibrary", "1.2.3.4", frameworkToken);

			using (var module = ModuleDefMD.Load(image, new ModuleCreationOptions { CorLibAssemblyRef = myCoreLibrary })) {
				Assert.Same(myCoreLibrary, module.CorLibTypes.AssemblyRef);
				Assert.Equal("MyCoreLibrary", module.CorLibTypes.Int32.DefinitionAssembly!.Name);
			}
		}

		// Without any reference to a core library, it's the mscorlib of the runtime version in the file
		[Theory]
		[InlineData(MDHeaderRuntimeVersion.MS_CLR_10, "mscorlib 1.0.3300.0")]
		[InlineData(MDHeaderRuntimeVersion.MS_CLR_11, "mscorlib 1.0.5000.0")]
		[InlineData(MDHeaderRuntimeVersion.MS_CLR_20, "mscorlib 2.0.0.0")]
		[InlineData(MDHeaderRuntimeVersion.MS_CLR_40, "mscorlib 4.0.0.0")]
		[InlineData("an unknown version", "mscorlib 4.0.0.0")]
		public void ModuleWithoutACoreLibraryReferenceGetsTheMscorlibOfItsRuntime(string runtimeVersion, string expected) {
			using var module = CreateModule(runtimeVersion, Reference("SomeLibrary", "1.0.0.0", frameworkToken));
			Assert.Equal(expected, GetCoreLibrary(module));
			// The reference is new: it's not a row of the file
			Assert.Equal(1U, module.TablesStream.AssemblyRefTable.Rows);
			Assert.Equal("System.Int32", module.CorLibTypes.Int32.FullName);
			Assert.Equal("mscorlib", module.CorLibTypes.Int32.DefinitionAssembly!.Name);
		}

		// "corefx" (an old name, no known assembly uses it) is just some library, even with the public key token of
		// the .NET contract assemblies
		[Fact]
		public void CorefxIsNotTheCoreLibrary() {
			using (var module = CreateModule(MDHeaderRuntimeVersion.MS_CLR_40,
					Reference("SomeLibrary", "1.0.0.0", frameworkToken), Reference("corefx", "4.0.0.0", contractsToken)))
				Assert.Equal("mscorlib 4.0.0.0", GetCoreLibrary(module));
			using (var module = CreateModule(MDHeaderRuntimeVersion.MS_CLR_40, Reference("corefx", "4.0.0.0", frameworkToken)))
				Assert.Equal("mscorlib 4.0.0.0", GetCoreLibrary(module));
			using (var module = CreateModule(MDHeaderRuntimeVersion.MS_CLR_40,
					Reference("corefx", "4.0.0.0", contractsToken), Reference("mscorlib", "2.0.0.0", frameworkToken)))
				Assert.Equal("mscorlib 2.0.0.0", GetCoreLibrary(module));
		}

		// The core library itself has no reference to a core library
		[Fact]
		public void ModuleThatDefinesSystemObjectIsItsOwnCoreLibrary() {
			var module = new ModuleDefUser("MyCoreLibrary.dll");
			new AssemblyDefUser("MyCoreLibrary", new Version(3, 2, 1, 0)).Modules.Add(module);
			module.Types.Add(new TypeDefUser("System", "Object", null));
			var stream = new MemoryStream();
			module.Write(stream);

			using var written = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal("MyCoreLibrary 3.2.1.0", GetCoreLibrary(written));
			Assert.True(written.IsCoreLibraryModule);
		}
	}
}
