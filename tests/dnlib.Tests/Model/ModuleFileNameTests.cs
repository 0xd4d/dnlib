// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using dnlib.DotNet;
using dnlib.TestUtils;
using Xunit;
using FileAttributes = dnlib.DotNet.FileAttributes;
using MethodAttributes = dnlib.DotNet.MethodAttributes;
using MethodImplAttributes = dnlib.DotNet.MethodImplAttributes;
using TypeAttributes = dnlib.DotNet.TypeAttributes;

namespace dnlib.Tests.Model {
	/// <summary>
	/// A <see cref="ModuleRef"/> and a <c>File</c> row (<see cref="FileDef"/>) have the file name of a module. The
	/// name in a module's metadata (<see cref="ModuleDef.Name"/>) can differ from its file name, eg. if the file
	/// was renamed, so they're compared with the module's file name: the file name of
	/// <see cref="ModuleDef.Location"/>, or <see cref="ModuleDef.Name"/> if it has no location. And a new
	/// <see cref="ModuleRef"/> gets a module's file name. The manifest module is different: it has no <c>File</c>
	/// row, and .NET Framework finds it by the name in its metadata, not by its file name.
	///
	/// The assembly <c>Lib</c> has the main module whose name in its metadata is <c>Lib.dll</c> and whose file is
	/// <c>MainFile.dll</c>, and a module whose name in its metadata is <c>Old.netmodule</c> and whose file is
	/// <c>New.netmodule</c>.
	/// </summary>
	public class ModuleFileNameTests {
		readonly ModuleDefUser main = new ModuleDefUser("Lib.dll") { Location = Path.Combine(Path.GetTempPath(), "MainFile.dll") };
		readonly ModuleDefUser renamed = new ModuleDefUser("Old.netmodule") { Location = Path.Combine(Path.GetTempPath(), "New.netmodule") };
		readonly TypeDef type = new TypeDefUser("Ns", "Type") { Attributes = TypeAttributes.Public };
		readonly TypeDef mainType = new TypeDefUser("Ns", "Main") { Attributes = TypeAttributes.Public };
		readonly MethodDef globalMethod;
		readonly MethodDef mainGlobalMethod;

		public ModuleFileNameTests() {
			var lib = new AssemblyDefUser("Lib", new Version(1, 0, 0, 0));
			lib.Modules.Add(main);
			lib.Modules.Add(renamed);
			var context = new ModuleContext(new NullAssemblyResolver());
			context.Resolver = new Resolver(context.AssemblyResolver);
			main.Context = context;
			renamed.Context = context;
			renamed.Types.Add(type);
			main.Types.Add(mainType);
			globalMethod = new MethodDefUser("GlobalMethod", MethodSig.CreateStatic(renamed.CorLibTypes.Void), MethodImplAttributes.IL, MethodAttributes.Public | MethodAttributes.Static);
			renamed.GlobalType!.Methods.Add(globalMethod);
			mainGlobalMethod = new MethodDefUser("GlobalMethod", MethodSig.CreateStatic(main.CorLibTypes.Void), MethodImplAttributes.IL, MethodAttributes.Public | MethodAttributes.Static);
			main.GlobalType!.Methods.Add(mainGlobalMethod);
		}

		sealed class NullAssemblyResolver : IAssemblyResolver {
			public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) => null;
		}

		MemberRef GlobalMethodRef(ModuleDef module, IMemberRefParent parent) =>
			new MemberRefUser(module, "GlobalMethod", MethodSig.CreateStatic(module.CorLibTypes.Void), parent);

		[Fact]
		public void ExportedTypeToTypeRefFindsTheModuleOfTheFile() {
			ExportedType Exported(string fileName) =>
				new ExportedTypeUser(main, 0, "Ns", "Type", TypeAttributes.Public, new FileDefUser(fileName, FileAttributes.ContainsMetadata, null));

			Assert.Same(renamed, Exported("New.netmodule").ToTypeRef().ResolutionScope);
			Assert.Null(Exported("Old.netmodule").ToTypeRef().ResolutionScope);
		}

		[Fact]
		public void ModuleRefDefinitionModuleIsFoundByFileName() {
			Assert.Same(renamed, new ModuleRefUser(main, "New.netmodule").DefinitionModule);
			Assert.Null(new ModuleRefUser(main, "Old.netmodule").DefinitionModule);
			// A reference to its own module and to the main module
			Assert.Same(renamed, new ModuleRefUser(renamed, "NEW.netmodule").DefinitionModule);
			Assert.Null(new ModuleRefUser(renamed, "Old.netmodule").DefinitionModule);
			// The manifest module is found by the name in its metadata
			Assert.Same(main, new ModuleRefUser(renamed, "Lib.dll").DefinitionModule);
			Assert.Null(new ModuleRefUser(renamed, "MainFile.dll").DefinitionModule);
			Assert.Same(main, new ModuleRefUser(main, "Lib.dll").DefinitionModule);
			Assert.Null(new ModuleRefUser(main, "MainFile.dll").DefinitionModule);
		}

		[Fact]
		public void ReferencesWithAModuleRefScopeResolveToTheModuleWithThatFileName() {
			Assert.Same(type, new TypeRefUser(main, "Ns", "Type", new ModuleRefUser(main, "New.netmodule")).Resolve());
			Assert.Null(new TypeRefUser(main, "Ns", "Type", new ModuleRefUser(main, "Old.netmodule")).Resolve());

			Assert.Same(globalMethod, GlobalMethodRef(main, new ModuleRefUser(main, "New.netmodule")).ResolveMethod());
			Assert.Null(GlobalMethodRef(main, new ModuleRefUser(main, "Old.netmodule")).ResolveMethod());

			Assert.Same(mainGlobalMethod, GlobalMethodRef(renamed, new ModuleRefUser(renamed, "Lib.dll")).ResolveMethod());
			Assert.Null(GlobalMethodRef(renamed, new ModuleRefUser(renamed, "MainFile.dll")).ResolveMethod());
		}

		[Fact]
		public void ImportedGlobalMembersHaveAModuleRefWithTheFileName() {
			var importer = new Importer(main);

			var methodRef = Assert.IsType<MemberRef>(importer.Import(globalMethod), exactMatch: false);
			Assert.Equal("New.netmodule", Assert.IsType<ModuleRef>(methodRef.Class, exactMatch: false).Name);

			var imported = importer.Import(GlobalMethodRef(renamed, renamed.GlobalType!))!;
			Assert.Equal("New.netmodule", Assert.IsType<ModuleRef>(imported.Class, exactMatch: false).Name);

			// The manifest module's ModuleRef has the name in its metadata
			var mainMethodRef = Assert.IsType<MemberRef>(new Importer(renamed).Import(mainGlobalMethod), exactMatch: false);
			Assert.Equal("Lib.dll", Assert.IsType<ModuleRef>(mainMethodRef.Class, exactMatch: false).Name);
		}

		// A reference to a global member with a ModuleRef parent is a member of the module the importer imports to
		// if the ModuleRef has the module's file name
		[Fact]
		public void ImporterSeesAModuleRefWithItsFileNameAsItsModule() {
			var importer = new Importer(renamed, ImporterOptions.TryToUseDefs);

			Assert.Same(globalMethod, importer.Import((IMethod)GlobalMethodRef(main, new ModuleRefUser(main, "New.netmodule"))));
			Assert.IsType<MemberRef>(importer.Import((IMethod)GlobalMethodRef(main, new ModuleRefUser(main, "Old.netmodule"))), exactMatch: false);

			var mainImporter = new Importer(main, ImporterOptions.TryToUseDefs);
			Assert.Same(mainGlobalMethod, mainImporter.Import((IMethod)GlobalMethodRef(renamed, new ModuleRefUser(renamed, "Lib.dll"))));
			Assert.IsType<MemberRef>(mainImporter.Import((IMethod)GlobalMethodRef(renamed, new ModuleRefUser(renamed, "MainFile.dll"))), exactMatch: false);
		}

		// A type of another module of the assembly gets a ModuleRef with the name of the module: its file name, or the
		// name in the manifest module's metadata. A type of the module the importer imports to is in that module.
		[Fact]
		public void ImportedTypeOfAnotherModuleHasAModuleRefWithTheNameOfTheModule() {
			string ModuleRefName(ITypeDefOrRef? imported) =>
				Assert.IsType<ModuleRef>(Assert.IsType<TypeRef>(imported, exactMatch: false).ResolutionScope, exactMatch: false).Name;

			Assert.Equal("New.netmodule", ModuleRefName(new Importer(main).Import(type)));
			Assert.Equal("Lib.dll", ModuleRefName(new Importer(renamed).Import(mainType)));
			Assert.Same(renamed, Assert.IsType<TypeRef>(new Importer(renamed).Import(type), exactMatch: false).ResolutionScope);
			Assert.Same(main, Assert.IsType<TypeRef>(new Importer(main).Import(mainType), exactMatch: false).ResolutionScope);

			// TypeRefs with the module as their scope. One with no scope is a type of any module of its assembly, so it
			// stays without a scope.
			Assert.Equal("New.netmodule", ModuleRefName(new Importer(main).Import(new TypeRefUser(renamed, "Ns", "Type", renamed))));
			Assert.Null(Assert.IsType<TypeRef>(new Importer(main).Import(new TypeRefUser(renamed, "Ns", "Type")), exactMatch: false).ResolutionScope);
			Assert.Equal("Lib.dll", ModuleRefName(new Importer(renamed).Import(new TypeRefUser(main, "Ns", "Main", main))));
			Assert.Same(renamed, Assert.IsType<TypeRef>(new Importer(renamed).Import(new TypeRefUser(renamed, "Ns", "Type", renamed)), exactMatch: false).ResolutionScope);
		}

		// A type of another module of the assembly gets a ModuleRef with the reflection module's file name
		// (Module.Name), not the name in its metadata (Module.ScopeName), unless it's the manifest module
		[Fact]
		public void ImportedReflectionTypeOfAnotherModuleHasAModuleRefWithTheNameOfTheModule() {
			using var dir = new TempDirectory();
			var asmName = "ModuleFileNameTest" + Guid.NewGuid().ToString("N");
			var asm = System.Reflection.Assembly.LoadFile(MultiModuleAssembly.Write(dir, asmName));
			var target = new ModuleDefUser("Other.netmodule");
			new AssemblyDefUser(asmName, new Version(1, 0, 0, 0)).Modules.Add(target);
			string ModuleRefName(Type type) =>
				Assert.IsType<ModuleRef>(Assert.IsType<TypeRef>(new Importer(target).Import(type), exactMatch: false).ResolutionScope, exactMatch: false).Name;

			// A global member's parent is a ModuleRef. On Mono, its declaring type is the type <Module>, not null, so it
			// gets a TypeRef parent.
			bool isMono = TestRuntime.IsMono;
			string GlobalParentName(System.Reflection.Module reflectionModule) =>
				Assert.IsType<ModuleRef>(Assert.IsType<MemberRef>(new Importer(target).Import(reflectionModule.GetMethod("GlobalGet")!), exactMatch: false).Class, exactMatch: false).Name;

			Assert.Equal("MainMeta.dll", ModuleRefName(asm.GetType("Ns.Main", throwOnError: true)!));
			if (!isMono)
				Assert.Equal("MainMeta.dll", GlobalParentName(asm.ManifestModule));
#if NETFRAMEWORK
			// Only .NET Framework and Mono load the other modules of an assembly
			var netType = asm.GetType("Ns.Type", throwOnError: true)!;
			Assert.Equal("New.netmodule", ModuleRefName(netType));
			if (!isMono)
				Assert.Equal("New.netmodule", GlobalParentName(netType.Module));
#endif
		}

		// Found by mutation testing: the file name of a reflection module is the name of its file (Module.Name), or
		// the name in its metadata (Module.ScopeName) if it has no file, eg. it was loaded from a byte array
		[Fact]
		public void FileNameOfAReflectionModuleIsTheNameOfItsFileIfItHasOne() {
			using var dir = new TempDirectory();
			var mainFile = MultiModuleAssembly.Write(dir, "ModuleFileNameTest" + Guid.NewGuid().ToString("N"));

			var fromFile = System.Reflection.Assembly.LoadFile(mainFile).ManifestModule;
			Assert.Equal("MainMeta.dll", fromFile.ScopeName);
			Assert.Equal("Main.dll", ModuleDefMD.GetFileName(fromFile));

			using (var loaded = new LoadedAssembly(File.ReadAllBytes(mainFile))) {
				var fromBytes = loaded.Assembly.ManifestModule;
				Assert.NotEqual("MainMeta.dll", fromBytes.Name);
				Assert.Equal("MainMeta.dll", ModuleDefMD.GetFileName(fromBytes));
			}
		}
	}

	/// <summary>
	/// Writes an assembly with two modules: the manifest module, file <c>Main.dll</c>, name in its metadata
	/// <c>MainMeta.dll</c>, with the type <c>Ns.Main</c>; and the module with the file <c>New.netmodule</c>, name in its
	/// metadata <c>Old.netmodule</c>, with the type <c>Ns.Type</c>. Both have a global method <c>GlobalGet()</c>.
	/// </summary>
	static class MultiModuleAssembly {
		// Returns the path of the manifest module
		public static string Write(TempDirectory dir, string asmName) {
			var net = new ModuleDefUser("Old.netmodule") { Kind = ModuleKind.NetModule };
			net.Types.Add(new TypeDefUser("Ns", "Type", net.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public });
			net.GlobalType!.Methods.Add(CreateGlobalMethod(net));
			var netFile = dir.GetPath("New.netmodule");
			net.Write(netFile);

			var main = new ModuleDefUser("MainMeta.dll") { Kind = ModuleKind.Dll };
			new AssemblyDefUser(asmName, new Version(1, 0, 0, 0)).Modules.Add(main);
			main.Types.Add(new TypeDefUser("Ns", "Main", main.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public });
			main.GlobalType!.Methods.Add(CreateGlobalMethod(main));
			byte[] hash;
			using (var sha1 = System.Security.Cryptography.SHA1.Create())
				hash = sha1.ComputeHash(File.ReadAllBytes(netFile));
			var file = new FileDefUser("New.netmodule", FileAttributes.ContainsMetadata, hash);
			main.ExportedTypes.Add(new ExportedTypeUser(main, 0, "Ns", "Type", TypeAttributes.Public, file));
			var mainFile = dir.GetPath("Main.dll");
			main.Write(mainFile);
			return mainFile;
		}

		// public static void GlobalGet()
		static MethodDef CreateGlobalMethod(ModuleDef module) {
			var method = new MethodDefUser("GlobalGet", MethodSig.CreateStatic(module.CorLibTypes.Void), MethodImplAttributes.IL, MethodAttributes.Public | MethodAttributes.Static);
			method.Body = new dnlib.DotNet.Emit.CilBody();
			method.Body.Instructions.Add(dnlib.DotNet.Emit.OpCodes.Ret.ToInstruction());
			return method;
		}
	}
}
