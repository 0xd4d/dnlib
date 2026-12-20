// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Loading {
	/// <summary>
	/// An assembly can have more than one module: the main module (with the assembly's manifest) lists the
	/// other files in its File table, and they must be in the same directory. <c>AssemblyDef.Modules</c>
	/// loads them when it's read. The tests write such an assembly to a directory.
	/// </summary>
	public sealed class MultiModuleAssemblyTests : IDisposable {
		readonly TempDirectory directory = new TempDirectory();

		public void Dispose() => directory.Dispose();

		// Writes Main.dll (class InMain) and Other.netmodule (class InOther) of the assembly "Main"
		string WriteAssembly() {
			var main = new ModuleDefUser("Main.dll");
			var other = new ModuleDefUser("Other.netmodule") { Kind = ModuleKind.NetModule };
			var assembly = new AssemblyDefUser("Main", new Version(1, 0, 0, 0));
			assembly.Modules.Add(main);
			assembly.Modules.Add(other);
			main.Types.Add(new TypeDefUser("Ns", "InMain", main.CorLibTypes.Object.TypeDefOrRef));
			other.Types.Add(new TypeDefUser("Ns", "InOther", other.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public });
			// Like a compiler does: the main module says in which file the public type of the other module is.
			// That's also what puts the file into the File table, the writer doesn't add the assembly's
			// other modules by itself.
			var file = new FileDefUser("Other.netmodule", dnlib.DotNet.FileAttributes.ContainsMetadata, null);
			main.ExportedTypes.Add(new ExportedTypeUser(main, 0, "Ns", "InOther", TypeAttributes.Public, file));
			other.Write(directory.GetPath("Other.netmodule"));
			main.Write(directory.GetPath("Main.dll"));
			return directory.GetPath("Main.dll");
		}

		static void DisposeModules(AssemblyDef assembly) {
			foreach (var module in assembly.Modules.ToArray())
				module.Dispose();
		}

		[Fact]
		public void OtherModuleIsLoadedFromTheDirectoryOfTheMainModule() {
			var assembly = AssemblyDef.Load(WriteAssembly());
			try {
				Assert.Equal(new[] { "Main.dll", "Other.netmodule" }, assembly.Modules.Select(a => a.Name.String));
				var other = assembly.Modules[1];
				Assert.Same(assembly, other.Assembly);
				Assert.False(other.IsManifestModule);
				Assert.Equal(directory.GetPath("Other.netmodule"), other.Location);

				// The types of both modules are types of the assembly
				Assert.NotNull(assembly.Find("Ns.InMain", isReflectionName: true));
				Assert.Same(other, assembly.Find("Ns.InOther", isReflectionName: true)!.Module);
				Assert.Same(other, assembly.FindModule("OTHER.netmodule"));
			}
			finally {
				DisposeModules(assembly);
			}
		}

		// Fixed in this commit: the writer added an Assembly row to every module that's in an assembly. Only the
		// manifest module (the first module of the assembly) has one, like a module that a compiler creates
		// (/target:module): the other module was read as a DLL with its own assembly "Main".
		[Fact]
		public void OnlyTheManifestModuleIsWrittenWithAnAssemblyRow() {
			var mainFile = WriteAssembly();

			using (var main = ModuleDefMD.Load(File.ReadAllBytes(mainFile)))
			using (var other = ModuleDefMD.Load(File.ReadAllBytes(directory.GetPath("Other.netmodule")))) {
				Assert.Equal(1U, main.TablesStream.AssemblyTable.Rows);
				Assert.Equal("Main", main.Assembly!.Name);

				Assert.Equal(0U, other.TablesStream.AssemblyTable.Rows);
				Assert.Null(other.Assembly);
				Assert.Equal(ModuleKind.NetModule, other.Kind);
				Assert.Equal("Other.netmodule", other.Name);
				Assert.NotNull(other.Find("Ns.InOther", isReflectionName: true));
			}
		}

		// Fixed in this commit: a module without an Assembly row had space for a strong name signature if its assembly
		// has a public key, and it was signed if there was a key. Only the manifest module is signed.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void OnlyTheManifestModuleHasAStrongNameSignature(bool sign) {
			var key = new StrongNameKey(StrongNames.StrongNameTests.CreateKeyPair());
			var main = new ModuleDefUser("Main.dll");
			var other = new ModuleDefUser("Other.netmodule") { Kind = ModuleKind.NetModule };
			var assembly = new AssemblyDefUser("Main", new Version(1, 0, 0, 0), new PublicKey(key.PublicKey));
			assembly.Modules.Add(main);
			assembly.Modules.Add(other);

			foreach (var module in new[] { main, other }) {
				bool isMain = module == main;
				var options = new ModuleWriterOptions(module);
				if (sign)
					options.StrongNameKey = key;
				else if (!isMain)
					options.Cor20HeaderOptions.Flags = ComImageFlags.ILOnly | ComImageFlags.StrongNameSigned;
				var stream = new MemoryStream();
				module.Write(stream, options);

				using (var written = ModuleDefMD.Load(stream.ToArray())) {
					var header = written.Metadata.ImageCor20Header;
					Assert.Equal(isMain, header.StrongNameSignature.VirtualAddress != 0);
					Assert.Equal(isMain, header.StrongNameSignature.Size != 0);
					Assert.Equal(isMain && sign, (header.Flags & ComImageFlags.StrongNameSigned) != 0);
				}
			}
		}

		// The native writer (it keeps the layout of the file that was read) doesn't sign another module of the
		// assembly either
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void NativeWriterOnlySignsTheManifestModule(bool sign) {
			var key = new StrongNameKey(StrongNames.StrongNameTests.CreateKeyPair());
			var assembly = AssemblyDef.Load(WriteAssembly());
			try {
				assembly.PublicKey = new PublicKey(key.PublicKey);
				Assert.Equal(new[] { "Main.dll", "Other.netmodule" }, assembly.Modules.Select(a => a.Name.String));

				foreach (var module in assembly.Modules.Cast<ModuleDefMD>()) {
					bool isMain = module.IsManifestModule;
					var options = new NativeModuleWriterOptions(module, optimizeImageSize: true);
					if (sign)
						options.StrongNameKey = key;
					else if (!isMain)
						options.Cor20HeaderOptions.Flags = ComImageFlags.ILOnly | ComImageFlags.StrongNameSigned;
					var stream = new MemoryStream();
					module.NativeWrite(stream, options);

					using (var written = ModuleDefMD.Load(stream.ToArray())) {
						var header = written.Metadata.ImageCor20Header;
						Assert.Equal(isMain && sign, (header.Flags & ComImageFlags.StrongNameSigned) != 0);
						// The assembly has a public key: the manifest module has space for a signature also if it's
						// not signed
						Assert.Equal(isMain, header.StrongNameSignature.VirtualAddress != 0);
						Assert.Equal(isMain, header.StrongNameSignature.Size != 0);
						Assert.Equal(isMain ? 1U : 0U, written.TablesStream.AssemblyTable.Rows);
					}
					if (isMain && sign)
						Assert.True(StrongNameVerifier.IsValid(stream.ToArray()));
				}
			}
			finally {
				DisposeModules(assembly);
			}
		}

		// Found by mutation testing: the file of a File row can be an assembly (it has an Assembly row). It's then
		// a module of the assembly with the File row, not of its own assembly.
		[Fact]
		public void FileThatIsAnAssemblyIsAModuleOfTheAssemblyWithTheFileRow() {
			var mainFile = WriteAssembly();
			var written = new ModuleDefUser("Library.dll");
			new AssemblyDefUser("Library", new Version(1, 0, 0, 0)).Modules.Add(written);
			written.Types.Add(new TypeDefUser("Ns", "InOther", written.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public });
			written.Write(directory.GetPath("Other.netmodule"));

			var assembly = AssemblyDef.Load(mainFile);
			try {
				Assert.Equal(new[] { "Main.dll", "Library.dll" }, assembly.Modules.Select(a => a.Name.String));
				var other = assembly.Modules[1];
				Assert.Same(assembly, other.Assembly);
				Assert.Same(other, assembly.Find("Ns.InOther", isReflectionName: true)!.Module);
				// The assembly of its own Assembly row doesn't have the module anymore
				var library = ((ModuleDefMD)other).ResolveAssembly(1)!;
				Assert.Equal("Library", library.Name);
				Assert.Empty(library.Modules);
			}
			finally {
				DisposeModules(assembly);
			}
		}

		// The main module's Location names its file another way (it has a setter, and it's not a full path if the file
		// wasn't memory mapped). Fixed in this commit: the other module wasn't found (the path made from the main
		// module's directory had to be a full path).
		[Theory]
		[InlineData("dot")]
		[InlineData("dotdot")]
		[InlineData("relative")]
		[InlineData("other separators")]
		public void OtherModuleIsLoadedIfTheMainModulesLocationIsNotAFullPath(string form) {
			var mainFile = WriteAssembly();
			var dir = Path.GetDirectoryName(mainFile)!;
			var main = ModuleDefMD.Load(mainFile);
			Assert.Equal(mainFile, main.Location);
			main.Location = form switch {
				"dot" => Path.Combine(dir, ".", "Main.dll"),
				"dotdot" => Path.Combine(dir, "..", Path.GetFileName(dir), "Main.dll"),
				"relative" => GetRelativePath(Directory.GetCurrentDirectory(), mainFile),
				_ => mainFile.Replace(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
			};
			var assembly = main.Assembly!;
			try {
				Assert.Equal(new[] { "Main.dll", "Other.netmodule" }, assembly.Modules.Select(a => a.Name.String));
				Assert.Same(assembly.Modules[1], assembly.Find("Ns.InOther", isReflectionName: true)!.Module);
			}
			finally {
				DisposeModules(assembly);
			}
		}

		// A path relative to the current directory (both paths are full paths)
		internal static string GetRelativePath(string currentDir, string fullPath) {
			var current = currentDir.TrimEnd(Path.DirectorySeparatorChar).Split(Path.DirectorySeparatorChar);
			var full = fullPath.Split(Path.DirectorySeparatorChar);
			var comparer = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
			// On Windows the temp directory can be on another drive
			Assert.SkipUnless(comparer.Equals(current[0], full[0]), "The current directory is on another drive");
			int same = 0;
			while (same < current.Length && same < full.Length - 1 && comparer.Equals(current[same], full[same]))
				same++;
			return string.Join(Path.DirectorySeparatorChar.ToString(), Enumerable.Repeat("..", current.Length - same).Concat(full.Skip(same)));
		}

		[Fact]
		public void ModuleWhoseFileIsMissingIsNotInTheList() {
			var mainFile = WriteAssembly();
			File.Delete(directory.GetPath("Other.netmodule"));

			var assembly = AssemblyDef.Load(mainFile);
			try {
				Assert.Equal(new[] { "Main.dll" }, assembly.Modules.Select(a => a.Name.String));
				// The row is still there
				var mainModule = (ModuleDefMD)assembly.ManifestModule!;
				Assert.Equal(1U, mainModule.TablesStream.FileTable.Rows);
				var file = mainModule.ResolveFile(1)!;
				Assert.Equal("Other.netmodule", file.Name);
				Assert.True(file.ContainsMetadata);
				Assert.Null(assembly.Find("Ns.InOther", isReflectionName: true));
			}
			finally {
				DisposeModules(assembly);
			}
		}

		// The file exists, so the list has a module for it: an empty module with the name INVALID
		[Fact]
		public void FileThatIsNotAModuleIsAnEmptyModule() {
			var mainFile = WriteAssembly();
			File.WriteAllText(directory.GetPath("Other.netmodule"), "this is not a PE file");

			var assembly = AssemblyDef.Load(mainFile);
			try {
				Assert.Equal(new[] { "Main.dll", "INVALID" }, assembly.Modules.Select(a => a.Name.String));
				var placeholder = assembly.Modules[1];
				Assert.Same(assembly, placeholder.Assembly);
				Assert.DoesNotContain(placeholder.Types, a => !a.IsGlobalModuleType);
				Assert.Null(assembly.Find("Ns.InOther", isReflectionName: true));
			}
			finally {
				DisposeModules(assembly);
			}
		}

		// The row of the ExportedType table says which type of the other module it is: the CLR (.NET Framework)
		// uses the type with the token of the row and doesn't check its name. See ClrFileTableRuleTests.
		// Fixed in this commit: the type was always found by its name.
		[Theory]
		[InlineData("the token of the type", "Ns.InOther")]
		[InlineData("the token of another type", "<Module>")]
		[InlineData("no token", "Ns.InOther")]
		[InlineData("a token that doesn't exist", null)]
		[InlineData("the token of a method", null)]
		public void TypeOfAnotherModuleIsTheTypeWithTheTokenOfTheExportedType(string token, string? expectedType) {
			var mainFile = WriteAssembly();
			byte[] image;
			using (var main = ModuleDefMD.Load(File.ReadAllBytes(mainFile)))
			using (var other = ModuleDefMD.Load(File.ReadAllBytes(directory.GetPath("Other.netmodule")))) {
				main.ExportedTypes.Single().TypeDefId = token switch {
					"the token of the type" => other.Find("Ns.InOther", isReflectionName: true)!.MDToken.Raw,
					"the token of another type" => other.GlobalType!.MDToken.Raw,
					"no token" => 0,
					"a token that doesn't exist" => 0x02001234,
					_ => 0x06000001,
				};
				var stream = new MemoryStream();
				main.Write(stream);
				image = stream.ToArray();
			}
			File.WriteAllBytes(mainFile, image);

			var assembly = AssemblyDef.Load(mainFile);
			try {
				var manifestModule = assembly.ManifestModule!;
				manifestModule.Context = ModuleDef.CreateModuleContext();
				((AssemblyResolver)manifestModule.Context.AssemblyResolver).AddToCache(assembly);
				var reference = new TypeRefUser(manifestModule, "Ns", "InOther", assembly.ToAssemblyRef());

				// A TypeRef resolves to the global type only with Resolver.TypeRefCanReferenceGlobalType (a search by name
				// finds it, like the CLR)
				var expectedTypeOfTypeRef = expectedType == "<Module>" ? null : expectedType;
				Assert.Equal(expectedType, assembly.Find("Ns.InOther", isReflectionName: true)?.FullName);
				Assert.Equal(expectedType, assembly.Find("Ns.InOther", isReflectionName: false)?.FullName);
				Assert.Equal(expectedTypeOfTypeRef, assembly.Find(reference)?.FullName);
				Assert.Equal(expectedTypeOfTypeRef, manifestModule.ExportedTypes.Single().Resolve()?.FullName);
				Assert.Equal(expectedTypeOfTypeRef, reference.Resolve()?.FullName);
				((Resolver)manifestModule.Context.Resolver).TypeRefCanReferenceGlobalType = true;
				Assert.Equal(expectedType, manifestModule.ExportedTypes.Single().Resolve()?.FullName);
				Assert.Equal(expectedType, reference.Resolve()?.FullName);
				// A type of the main module is found as before
				Assert.Equal("Ns.InMain", assembly.Find("Ns.InMain", isReflectionName: true)?.FullName);
				// The type can still be found in its module
				Assert.NotNull(assembly.Modules[1].Find("Ns.InOther", isReflectionName: true));
			}
			finally {
				DisposeModules(assembly);
			}
		}

		// A row of the ExportedType table that says that the type is in another assembly (a type forwarder) means
		// that this assembly doesn't have the type, also if one of its other modules has a type with that name
		[Fact]
		public void TypeThatIsForwardedToAnotherAssemblyIsNotATypeOfAnotherModule() {
			var mainFile = WriteAssembly();
			byte[] image;
			using (var main = ModuleDefMD.Load(File.ReadAllBytes(mainFile))) {
				var file = (FileDef)main.ExportedTypes.Single().Implementation;
				main.ExportedTypes.Single().Implementation = new AssemblyRefUser("NoSuchAssembly", new Version(1, 0, 0, 0));
				// The row of another type keeps the file in the File table
				main.ExportedTypes.Add(new ExportedTypeUser(main, 0, "Ns", "Unused", TypeAttributes.Public, file));
				var stream = new MemoryStream();
				main.Write(stream);
				image = stream.ToArray();
			}
			File.WriteAllBytes(mainFile, image);

			var assembly = AssemblyDef.Load(mainFile);
			try {
				Assert.Equal(new[] { "Main.dll", "Other.netmodule" }, assembly.Modules.Select(a => a.Name.String));
				Assert.Null(assembly.Find("Ns.InOther", isReflectionName: true));
				Assert.NotNull(assembly.Modules[1].Find("Ns.InOther", isReflectionName: true));
			}
			finally {
				DisposeModules(assembly);
			}
		}

		// Like the CLR, only a file in the directory of the main module is loaded: a name with a character that a path
		// can't have (on Windows) or a name that's another directory isn't loaded, even if the file exists
		[Theory]
		[InlineData("Other|.netmodule")]
		[InlineData("..")]
		[InlineData(".")]
		public void FileNameThatIsNotAFileInTheDirectoryIsNotLoaded(string name) {
			var mainFile = WriteAssembly();
			using (var main = ModuleDefMD.Load(File.ReadAllBytes(mainFile))) {
				main.ResolveFile(1)!.Name = name;
				main.Write(mainFile);
			}

			var assembly = AssemblyDef.Load(mainFile);
			try {
				Assert.Equal(new[] { "Main.dll" }, assembly.Modules.Select(a => a.Name.String));
				Assert.Equal(name, ((ModuleDefMD)assembly.ManifestModule!).ResolveFile(1)!.Name);
			}
			finally {
				DisposeModules(assembly);
			}
		}

		// An assembly that's loaded from memory has no directory, so no other module is loaded
		[Fact]
		public void AssemblyThatIsLoadedFromMemoryOnlyHasItsMainModule() {
			var image = File.ReadAllBytes(WriteAssembly());

			var assembly = AssemblyDef.Load(image);

			Assert.Equal(new[] { "Main.dll" }, assembly.Modules.Select(a => a.Name.String));
			Assert.Equal(1U, ((ModuleDefMD)assembly.ManifestModule!).TablesStream.FileTable.Rows);
		}
	}
}
