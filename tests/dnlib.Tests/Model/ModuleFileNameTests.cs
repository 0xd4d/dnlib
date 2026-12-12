// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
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
	/// <see cref="ModuleRef"/> gets a module's file name.
	///
	/// The assembly <c>Lib</c> has the main module <c>Lib.dll</c> and a module whose name in its metadata is
	/// <c>Old.netmodule</c> and whose file is <c>New.netmodule</c>.
	/// </summary>
	public class ModuleFileNameTests {
		readonly ModuleDefUser main = new ModuleDefUser("Lib.dll");
		readonly ModuleDefUser renamed = new ModuleDefUser("Old.netmodule") { Location = Path.Combine(Path.GetTempPath(), "New.netmodule") };
		readonly TypeDef type = new TypeDefUser("Ns", "Type") { Attributes = TypeAttributes.Public };
		readonly MethodDef globalMethod;

		public ModuleFileNameTests() {
			var lib = new AssemblyDefUser("Lib", new Version(1, 0, 0, 0));
			lib.Modules.Add(main);
			lib.Modules.Add(renamed);
			var context = new ModuleContext(new NullAssemblyResolver());
			context.Resolver = new Resolver(context.AssemblyResolver);
			main.Context = context;
			renamed.Context = context;
			renamed.Types.Add(type);
			globalMethod = new MethodDefUser("GlobalMethod", MethodSig.CreateStatic(renamed.CorLibTypes.Void), MethodImplAttributes.IL, MethodAttributes.Public | MethodAttributes.Static);
			renamed.GlobalType!.Methods.Add(globalMethod);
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
			Assert.Same(main, new ModuleRefUser(renamed, "Lib.dll").DefinitionModule);
		}

		[Fact]
		public void ReferencesWithAModuleRefScopeResolveToTheModuleWithThatFileName() {
			Assert.Same(type, new TypeRefUser(main, "Ns", "Type", new ModuleRefUser(main, "New.netmodule")).Resolve());
			Assert.Null(new TypeRefUser(main, "Ns", "Type", new ModuleRefUser(main, "Old.netmodule")).Resolve());

			Assert.Same(globalMethod, GlobalMethodRef(main, new ModuleRefUser(main, "New.netmodule")).ResolveMethod());
			Assert.Null(GlobalMethodRef(main, new ModuleRefUser(main, "Old.netmodule")).ResolveMethod());
		}

		[Fact]
		public void ImportedGlobalMembersHaveAModuleRefWithTheFileName() {
			var importer = new Importer(main);

			var methodRef = Assert.IsAssignableFrom<MemberRef>(importer.Import(globalMethod));
			Assert.Equal("New.netmodule", Assert.IsAssignableFrom<ModuleRef>(methodRef.Class).Name);

			var imported = importer.Import(GlobalMethodRef(renamed, renamed.GlobalType!))!;
			Assert.Equal("New.netmodule", Assert.IsAssignableFrom<ModuleRef>(imported.Class).Name);
		}

		// A reference to a global member with a ModuleRef parent is a member of the module the importer imports to
		// if the ModuleRef has the module's file name
		[Fact]
		public void ImporterSeesAModuleRefWithItsFileNameAsItsModule() {
			var importer = new Importer(renamed, ImporterOptions.TryToUseDefs);

			Assert.Same(globalMethod, importer.Import((IMethod)GlobalMethodRef(main, new ModuleRefUser(main, "New.netmodule"))));
			Assert.IsAssignableFrom<MemberRef>(importer.Import((IMethod)GlobalMethodRef(main, new ModuleRefUser(main, "Old.netmodule"))));
		}

		// A type of another module of the assembly gets a ModuleRef with the reflection module's file name
		// (Module.Name), not the name in its metadata (Module.ScopeName)
		[Fact]
		public void ImportedReflectionTypeOfAnotherModuleHasAModuleRefWithTheFileName() {
			using var dir = new TempDirectory();
			var asmName = "ModuleFileNameTest" + Guid.NewGuid().ToString("N");
			var module = new ModuleDefUser("Old.dll");
			new AssemblyDefUser(asmName, new Version(1, 0, 0, 0)).Modules.Add(module);
			module.Types.Add(new TypeDefUser("Ns", "Type", module.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public });
			var file = dir.GetPath("Real.dll");
			module.Write(file, new ModuleWriterOptions(module));
			var reflectionType = System.Reflection.Assembly.LoadFile(file).GetType("Ns.Type", throwOnError: true)!;

			var target = new ModuleDefUser("Other.netmodule");
			new AssemblyDefUser(asmName, new Version(1, 0, 0, 0)).Modules.Add(target);
			var typeRef = Assert.IsAssignableFrom<TypeRef>(new Importer(target).Import(reflectionType));
			Assert.Equal("Real.dll", Assert.IsAssignableFrom<ModuleRef>(typeRef.ResolutionScope).Name);
		}
	}
}
