// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb;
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
		readonly TempDirectory directory = new();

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

			using var main = ModuleDefMD.Load(File.ReadAllBytes(mainFile));
			using var other = ModuleDefMD.Load(File.ReadAllBytes(directory.GetPath("Other.netmodule")));
			Assert.Equal(1U, main.TablesStream.AssemblyTable.Rows);
			Assert.Equal("Main", main.Assembly!.Name);

			Assert.Equal(0U, other.TablesStream.AssemblyTable.Rows);
			Assert.Null(other.Assembly);
			Assert.Equal(ModuleKind.NetModule, other.Kind);
			Assert.Equal("Other.netmodule", other.Name);
			Assert.NotNull(other.Find("Ns.InOther", isReflectionName: true));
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

				using var written = ModuleDefMD.Load(stream.ToArray());
				var header = written.Metadata.ImageCor20Header;
				Assert.Equal(isMain, header.StrongNameSignature.VirtualAddress != 0);
				Assert.Equal(isMain, header.StrongNameSignature.Size != 0);
				Assert.Equal(isMain && sign, (header.Flags & ComImageFlags.StrongNameSigned) != 0);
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

		// Writes Main.dll and two other modules: A.netmodule (class InA) and B.netmodule (class InB). The rows of the
		// ExportedType table have the types' tokens, like a compiler writes them. Both types have the same token.
		string WriteAssemblyWithTwoOtherModules() {
			var main = new ModuleDefUser("Main.dll");
			new AssemblyDefUser("Main", new Version(1, 0, 0, 0)).Modules.Add(main);
			foreach (var name in new[] { "A", "B" }) {
				WriteNetModule(name + ".netmodule", "In" + name);
				var file = new FileDefUser(name + ".netmodule", dnlib.DotNet.FileAttributes.ContainsMetadata, null);
				main.ExportedTypes.Add(new ExportedTypeUser(main, 0x02000002, "Ns", "In" + name, TypeAttributes.Public, file));
			}
			main.Write(directory.GetPath("Main.dll"));
			return directory.GetPath("Main.dll");
		}

		string WriteNetModule(string fileName, string typeName) {
			var module = new ModuleDefUser(fileName) { Kind = ModuleKind.NetModule };
			module.Types.Add(new TypeDefUser("Ns", typeName, module.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public });
			module.Write(directory.GetPath(fileName));
			return directory.GetPath(fileName);
		}

		// The other modules are read later, so they get the context that the main module has at that time
		[Theory]
		[InlineData("no context")]
		[InlineData("options")]
		[InlineData("set after the module was read")]
		public void OtherModuleHasTheContextOfTheMainModule(string how) {
			var context = ModuleDef.CreateModuleContext();
			var mainModule = ModuleDefMD.Load(WriteAssembly(), how == "no context" ? null : how == "options" ? context : new ModuleContext());
			try {
				if (how == "set after the module was read")
					mainModule.Context = context;
				var otherModule = mainModule.Assembly!.Modules[1];
				Assert.Equal("Other.netmodule", otherModule.Name.String);
				Assert.Same(mainModule.Context, otherModule.Context);
				if (how != "no context")
					Assert.Same(context, otherModule.Context);
			}
			finally {
				DisposeModules(mainModule.Assembly!);
			}
		}

		// The assembly doesn't keep a module alive that was removed, and it must know that it was removed
		[Fact]
		public void RemovedModuleCanBeCollected() {
			var mainModule = ModuleDefMD.Load(WriteAssemblyWithTwoOtherModules(), ModuleDef.CreateModuleContext());
			try {
				var assembly = mainModule.Assembly!;
				var weakRef = RemoveModule(assembly);
				for (int i = 0; i < 3; i++) {
					GC.Collect();
					GC.WaitForPendingFinalizers();
				}
				// Mono's GC can find an old reference on the stack
				if (!TestRuntime.IsMono)
					Assert.False(weakRef.IsAlive);

				Assert.Null(assembly.FindModule(mainModule.ResolveFile(1)));
				Assert.Null(assembly.Find("Ns.InA", isReflectionName: true));
				Assert.Equal("B.netmodule", assembly.FindModule(mainModule.ResolveFile(2))?.Name.String);
				Assert.Equal("Ns.InB", assembly.Find("Ns.InB", isReflectionName: true)?.FullName);
				// It's found by its file name
				using (var replacement = ModuleDefMD.Load(directory.GetPath("A.netmodule"))) {
					assembly.Modules.Add(replacement);
					Assert.Same(replacement, assembly.FindModule(mainModule.ResolveFile(1)));
					assembly.Modules.Remove(replacement);
				}

				// The rows of the removed module's file are only written if something else needs them
				mainModule.ExportedTypes.Clear();
				var stream = new MemoryStream();
				mainModule.Write(stream);
				using var written = ModuleDefMD.Load(stream.ToArray());
				Assert.Equal(1U, written.TablesStream.FileTable.Rows);
				Assert.Equal("B.netmodule", written.ResolveFile(1)!.Name.String);
			}
			finally {
				DisposeModules(mainModule.Assembly!);
			}
		}

		// Not inlined: no reference to the module may be left on the stack of the caller
		[MethodImpl(MethodImplOptions.NoInlining)]
		static WeakReference RemoveModule(AssemblyDef assembly) {
			var module = assembly.Modules[1];
			Assert.Equal("A.netmodule", module.Name.String);
			Assert.NotNull(assembly.Find("Ns.InA", isReflectionName: true));
			assembly.Modules.RemoveAt(1);
			module.Dispose();
			return new WeakReference(module);
		}

		// Fixed in this commit: the module of a File row was the one at the row's original index in Modules, so after
		// an edit it was another module, and the type was the one with the same token in that module
		[Theory]
		[InlineData("nothing", "A.netmodule", "B.netmodule")]
		[InlineData("move the first one to the end", "A.netmodule", "B.netmodule")]
		[InlineData("remove the first one", null, "B.netmodule")]
		[InlineData("insert a module before them", "A.netmodule", "B.netmodule")]
		[InlineData("insert a module before they're read", "A.netmodule", "B.netmodule")]
		[InlineData("replace the first one", "A.netmodule", "B.netmodule")]
		[InlineData("remove all", null, null)]
		public void ModuleOfAFileIsFoundAfterTheModulesHaveBeenChanged(string change, string? expectedA, string? expectedB) {
			var mainModule = ModuleDefMD.Load(WriteAssemblyWithTwoOtherModules(), ModuleDef.CreateModuleContext());
			var assembly = mainModule.Assembly!;
			var modules = assembly.Modules;
			var allModules = new System.Collections.Generic.HashSet<ModuleDef> { mainModule };
			if (change != "insert a module before they're read")
				allModules.UnionWith(modules);
			try {
				ModuleDef? replacement = null;
				switch (change) {
				case "move the first one to the end":
					var first = modules[1];
					modules.RemoveAt(1);
					modules.Add(first);
					break;
				case "remove the first one":
					modules.RemoveAt(1);
					break;
				case "insert a module before them":
				case "insert a module before they're read":
					modules.Insert(1, new ModuleDefUser("New.netmodule"));
					break;
				case "replace the first one":
					modules[1] = replacement = ModuleDefMD.Load(directory.GetPath("A.netmodule"));
					break;
				case "remove all":
					modules.RemoveAt(2);
					modules.RemoveAt(1);
					break;
				}
				((AssemblyResolver)mainModule.Context.AssemblyResolver).AddToCache(assembly);
				var otherAssembly = new ModuleDefUser("Other.dll") { Context = mainModule.Context };

				for (uint rid = 1; rid <= 2; rid++) {
					var expected = rid == 1 ? expectedA : expectedB;
					var name = rid == 1 ? "InA" : "InB";
					var expectedType = expected is null ? null : "Ns." + name;
					var module = assembly.FindModule(mainModule.ResolveFile(rid));
					Assert.Equal(expected, module?.Name.String);
					if (rid == 1 && replacement is not null)
						Assert.Same(replacement, module);
					Assert.Equal(expectedType, assembly.Find("Ns." + name, isReflectionName: true)?.FullName);
					Assert.Same(module, assembly.Find("Ns." + name, isReflectionName: true)?.Module);
					// A reference from another assembly
					Assert.Equal(expectedType, new TypeRefUser(otherAssembly, "Ns", name, assembly.ToAssemblyRef()).Resolve()?.FullName);
					Assert.Equal(expectedType, mainModule.ExportedTypes[(int)rid - 1].Resolve()?.FullName);
				}
			}
			finally {
				allModules.UnionWith(modules);
				foreach (var module in allModules)
					module.Dispose();
			}
		}

		// Fixed in this commit: the other modules were always read with the default options. The PDB options are only used
		// by the main module.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void OtherModuleIsReadWithTheOptionsOfTheMainModule(bool changeOptions) {
			var mainFile = WriteAssembly();
			var written = new ModuleDefUser("Other.netmodule") { Kind = ModuleKind.NetModule };
			written.Types.Add(new TypeDefUser("Ns", "InOther", written.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public });
			written.Types.Add(new TypeDefUser("", "_DeletedType", written.CorLibTypes.Object.TypeDefOrRef));
			written.CreatePdbState(PdbFileKind.PortablePDB);
			var writerOptions = new ModuleWriterOptions(written) { WritePdb = true, PdbFileName = directory.GetPath("Other.pdb") };
			writerOptions.MetadataOptions.TablesHeapOptions.UseENC = true;
			writerOptions.MetadataOptions.TablesHeapOptions.HasDeletedRows = true;
			written.Write(directory.GetPath("Other.netmodule"), writerOptions);
			Assert.True(File.Exists(directory.GetPath("Other.pdb")));

			var options = new ModuleCreationOptions(ModuleDef.CreateModuleContext());
			var corLib = new AssemblyRefUser("MyCorLib", new Version(1, 2, 3, 4));
			if (changeOptions) {
				options.Runtime = CLRRuntimeReaderKind.Mono;
				options.MetadataReaderOptions = MetadataReaderOptions.ShowDeletedRows;
				options.TryToLoadPdbFromDisk = false;
				options.CorLibAssemblyRef = corLib;
				// It's the PDB of the main module
				options.PdbFileOrData = File.ReadAllBytes(directory.GetPath("Other.pdb"));
			}
			var main = ModuleDefMD.Load(mainFile, options);
			var context = options.Context;
			// The other module is read later: these changes must not be used
			options.Runtime = CLRRuntimeReaderKind.CLR;
			options.MetadataReaderOptions = MetadataReaderOptions.None;
			options.TryToLoadPdbFromDisk = true;
			options.CorLibAssemblyRef = null;
			options.Context = null;

			var assembly = main.Assembly!;
			try {
				Assert.Equal(2, assembly.Modules.Count);
				var other = (ModuleDefMD)assembly.Modules[1];
				Assert.Equal(changeOptions, main.IsReadLikeMono);
				Assert.Equal(changeOptions, other.IsReadLikeMono);
				Assert.Equal(changeOptions, other.Types.Any(a => a.Name == "_DeletedType"));
				Assert.NotNull(other.PdbState);
				Assert.Equal(changeOptions, other.CorLibTypes.AssemblyRef == corLib);
				Assert.Same(context, other.Context);
			}
			finally {
				DisposeModules(assembly);
			}
		}

		// Loads a module whose types are in another order than dnlib's normal order (the nested types after their enclosing
		// type), like some compilers write them: First, Second, First/Nested. The assembly's module is a manifest module.
		static ModuleDefMD CreateModuleWithNestedTypeAfterAllTypes(bool isNetmodule) {
			var module = new ModuleDefUser("Test.dll") { Kind = isNetmodule ? ModuleKind.NetModule : ModuleKind.Dll };
			if (!isNetmodule)
				new AssemblyDefUser("Test").Modules.Add(module);
			foreach (var name in new[] { "First", "Second", "Nested" }) {
				var type = new TypeDefUser("", name, module.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public };
				type.Fields.Add(new FieldDefUser("In" + name, new FieldSig(module.CorLibTypes.Int32), FieldAttributes.Public));
				module.Types.Add(type);
			}
			var stream = new MemoryStream();
			module.Write(stream);
			using var temp = ModuleDefMD.Load(stream.ToArray());
			var nested = temp.Find("Nested", isReflectionName: true)!;
			temp.Types.Remove(nested);
			nested.Attributes = TypeAttributes.NestedPublic;
			temp.Find("First", isReflectionName: true)!.NestedTypes.Add(nested);
			stream = new MemoryStream();
			temp.Write(stream, new ModuleWriterOptions(temp) { MetadataOptions = { Flags = MetadataFlags.PreserveTypeDefRids } });
			return ModuleDefMD.Load(stream.ToArray());
		}

		static string[] GetTypeNamesInFile(ModuleDef module, MetadataFlags flags = 0) {
			var stream = new MemoryStream();
			module.Write(stream, new ModuleWriterOptions(module) { MetadataOptions = { Flags = flags } });
			using var written = ModuleDefMD.Load(stream.ToArray());
			return [.. Enumerable.Range(1, (int)written.TablesStream.TypeDefTable.Rows).Select(a => written.ResolveTypeDef((uint)a)!.FullName)];
		}

		// The manifest module has the rids of a netmodule's types (ExportedType.TypeDefId), and .NET Framework uses them without
		// checking the type's name
		[Theory]
		[InlineData((MetadataFlags)0)]
		// Another writer class
		[InlineData(MetadataFlags.PreserveMethodRids)]
		[InlineData(MetadataFlags.PreserveTypeRefRids | MetadataFlags.PreserveFieldRids)]
		public void TypesOfANetmoduleKeepTheirRids(MetadataFlags flags) {
			using var netmodule = CreateModuleWithNestedTypeAfterAllTypes(isNetmodule: true);
			Assert.Equal(new[] { "<Module>", "First", "Second", "First/Nested" }, GetTypeNamesInFile(netmodule, flags));

			// New types are last
			var added = new TypeDefUser("", "Added", netmodule.CorLibTypes.Object.TypeDefOrRef);
			added.NestedTypes.Add(new TypeDefUser("NestedAdded"));
			netmodule.Types.Insert(1, added);
			netmodule.Find("First", isReflectionName: true)!.NestedTypes.Insert(0, new TypeDefUser("NewNested"));
			Assert.Equal(new[] { "<Module>", "First", "Second", "First/Nested", "Added", "Added/NestedAdded", "First/NewNested" }, GetTypeNamesInFile(netmodule, flags));

			// An enclosing type must be before its nested types: this type can't keep its rid
			var second = netmodule.Find("Second", isReflectionName: true)!;
			netmodule.Types.Remove(second);
			added.NestedTypes.Add(second);
			var names = GetTypeNamesInFile(netmodule, flags);
			Assert.True(Array.IndexOf(names, "Added") < Array.IndexOf(names, "Added/Second"));
		}

		// Nothing else has the rids of the types of a manifest module
		[Fact]
		public void TypesOfAnAssemblyAreInTheNormalOrder() {
			using var module = CreateModuleWithNestedTypeAfterAllTypes(isNetmodule: false);

			Assert.Equal("First/Nested", module.ResolveTypeDef(4)!.FullName);
			Assert.Equal(new[] { "<Module>", "First", "First/Nested", "Second" }, GetTypeNamesInFile(module));
			Assert.Equal(new[] { "<Module>", "First", "First/Nested", "Second" }, GetTypeNamesInFile(module, MetadataFlags.PreserveMethodRids));
		}

		// The type of the row is a type of the assembly that has the row, also if the assembly resolver doesn't know that
		// assembly or finds another copy of it.
		// Fixed in this commit: the assembly resolver was asked for the module's own assembly. It loaded the file again, or it
		// found nothing if the assembly had a new name.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ExportedTypeOfAnotherModuleResolvesToTheTypeOfItsOwnAssembly(bool rename) {
			var assembly = AssemblyDef.Load(WriteAssembly(), ModuleDef.CreateModuleContext());
			var resolver = (AssemblyResolver)assembly.ManifestModule!.Context.AssemblyResolver;
			try {
				if (rename)
					assembly.Name = "Renamed";
				var exportedType = assembly.ManifestModule.ExportedTypes.Single();
				var type = assembly.Modules[1].Find("Ns.InOther", isReflectionName: true);
				Assert.NotNull(type);

				Assert.Same(type, exportedType.Resolve());
				Assert.Same(type, exportedType.ToTypeRef().Resolve());
				Assert.Empty(resolver.GetCachedAssemblies());
			}
			finally {
				foreach (var copy in resolver.GetCachedAssemblies().Distinct().ToArray())
					DisposeModules(copy);
				DisposeModules(assembly);
			}
		}

		// The other modules of an assembly that was loaded from memory aren't loaded, but the assembly resolver can find the
		// assembly's file
		[Theory]
		[InlineData("search path")]
		[InlineData("location")]
		[InlineData("not found")]
		public void TypeOfAnotherModuleIsFoundInTheFileIfTheAssemblyWasLoadedFromMemory(string how) {
			var mainFile = WriteAssembly();
			using var module = ModuleDefMD.Load(File.ReadAllBytes(mainFile), ModuleDef.CreateModuleContext());
			var resolver = (AssemblyResolver)module.Context.AssemblyResolver;
			if (how == "search path")
				resolver.PostSearchPaths.Add(directory.Path);
			else if (how == "location")
				module.Location = mainFile;
			var mainReference = new AssemblyRefUser("Main", new Version(1, 0, 0, 0));
			try {
				var exportedType = module.ExportedTypes.Single();
				string? expected = how == "not found" ? null : "Ns.InOther";
				Assert.Equal(expected, exportedType.Resolve()?.FullName);
				Assert.Equal(expected, new TypeRefUser(module, "Ns", "InOther").Resolve()?.FullName);
				Assert.Equal(expected, new TypeRefUser(module, "Ns", "InOther", mainReference).Resolve()?.FullName);
				Assert.Equal("Ns.InMain", new TypeRefUser(module, "Ns", "InMain", mainReference).Resolve()?.FullName);
				Assert.Equal(how == "not found", module.Assembly == resolver.Resolve(mainReference, module));
				var dotNetResolver = new DotNetAssemblyResolver(module);
				if (how == "search path")
					dotNetResolver.PostSearchPaths.Add(directory.Path);
				var found = dotNetResolver.Resolve(mainReference, module);
				Assert.Equal(how == "not found", found == module.Assembly);
				Assert.Equal(how == "not found" ? 1 : 2, found!.Modules.Count);
				if (found != module.Assembly)
					DisposeModules(found);
			}
			finally {
				foreach (var copy in resolver.GetCachedAssemblies().Distinct().ToArray()) {
					if (copy != module.Assembly)
						DisposeModules(copy);
				}
			}
		}

		// .NET Framework uses the first row if two rows have the name of a type in another file (.NET doesn't support
		// other files, and it uses the last one of two forwarders, see ForwarderResolutionTests)
		// Fixed in this commit: the last row was used
		[Fact]
		public void FirstExportedTypeIsUsedIfTwoTypesOfAnotherModuleHaveTheName() {
			var assembly = AssemblyDef.Load(WriteAssembly(), ModuleDef.CreateModuleContext());
			try {
				var manifestModule = assembly.ManifestModule!;
				var first = manifestModule.ExportedTypes.Single();
				first.TypeDefId = 0x02000002;
				manifestModule.ExportedTypes.Add(new ExportedTypeUser(manifestModule, 0x02000001, "Ns", "InOther", TypeAttributes.Public, first.Implementation));

				Assert.Equal("Ns.InOther", assembly.Find("Ns.InOther", isReflectionName: true)?.FullName);
				Assert.Equal("Ns.InOther", assembly.Find(new TypeRefUser(manifestModule, "Ns", "InOther"))?.FullName);
				Assert.Equal("Ns.InOther", new TypeRefUser(manifestModule, "Ns", "InOther", manifestModule).Resolve()?.FullName);
			}
			finally {
				DisposeModules(assembly);
			}
		}

		// Mono uses the last row
		[Fact]
		public void LastExportedTypeIsUsedIfTwoTypesOfAnotherModuleHaveTheNameAndRuntimeIsMono() {
			var assembly = AssemblyDef.Load(WriteAssembly(), new ModuleCreationOptions(CLRRuntimeReaderKind.Mono));
			try {
				var manifestModule = assembly.ManifestModule!;
				var first = manifestModule.ExportedTypes.Single();
				first.TypeDefId = 0x02000001;
				manifestModule.ExportedTypes.Add(new ExportedTypeUser(manifestModule, 0x02000002, "Ns", "InOther", TypeAttributes.Public, first.Implementation));

				Assert.Equal("Ns.InOther", assembly.Find("Ns.InOther", isReflectionName: true)?.FullName);
				Assert.Equal("Ns.InOther", assembly.Find(new TypeRefUser(manifestModule, "Ns", "InOther"))?.FullName);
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
