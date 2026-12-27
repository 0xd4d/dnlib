// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.TestUtils;
using Xunit;
using FileAttributes = dnlib.DotNet.FileAttributes;

namespace dnlib.Tests.Model {
	/// <summary>
	/// Cases of <see cref="AssemblyDef"/> that no other test had: the module of
	/// the second <c>File</c> row, the processor architecture flags, and which custom attributes are (not) read as
	/// the assembly's <c>TargetFrameworkAttribute</c>.
	/// </summary>
	public class AssemblyDefFindAndTargetFrameworkTests {
		static AssemblyDefUser CreateAssembly(out ModuleDefUser manifestModule) {
			var assembly = new AssemblyDefUser("Main", new Version(1, 0, 0, 0));
			manifestModule = new ModuleDefUser("Main.dll") { Kind = ModuleKind.Dll };
			assembly.Modules.Add(manifestModule);
			return assembly;
		}

		// Found by mutation testing: HasModules is true if there's a module.
		[Fact]
		public void HasModulesIsTrueIfThereIsAModule() {
			Assert.False(new AssemblyDefUser("Empty").HasModules);
			Assert.True(CreateAssembly(out _).HasModules);
		}

		// Found by mutation testing: IsProcessorArchitectureX86 and IsProcessorArchitectureNoPlatform compare the
		// architecture bits with their value: no other architecture is x86, and only all three bits are "no platform".
		[Fact]
		public void ProcessorArchitecturePropertiesCompareTheArchitectureBits() {
			var assembly = CreateAssembly(out _);

			assembly.Attributes = AssemblyAttributes.PA_x86 | AssemblyAttributes.PublicKey;
			Assert.True(assembly.IsProcessorArchitectureX86);
			Assert.False(assembly.IsProcessorArchitectureNoPlatform);

			assembly.Attributes = AssemblyAttributes.PA_NoPlatform | AssemblyAttributes.PublicKey;
			Assert.False(assembly.IsProcessorArchitectureX86);
			Assert.True(assembly.IsProcessorArchitectureNoPlatform);

			assembly.Attributes = AssemblyAttributes.PublicKey;
			Assert.False(assembly.IsProcessorArchitectureX86);
			Assert.False(assembly.IsProcessorArchitectureNoPlatform);
		}

		// Found by mutation testing: the exception of Load(fileName) for a netmodule says which file it is.
		[Fact]
		public void LoadOfANetModuleFileSaysWhichFileItIs() {
			using var directory = new TempDirectory();
			var fileName = directory.GetPath("Module.netmodule");
			File.WriteAllBytes(fileName, CSharpCompiler.Compile("public class C { }", new CSharpCompilerOptions { OutputKind = Microsoft.CodeAnalysis.OutputKind.NetModule }).Image);

			var exception = Assert.Throws<BadImageFormatException>(() => AssemblyDef.Load(fileName));

			Assert.Contains(fileName, exception.Message, StringComparison.Ordinal);
			Assert.Contains("is only a .NET module", exception.Message, StringComparison.Ordinal);
		}

		// Found by mutation testing: the modules of an assembly that was read are in the order of the File rows that
		// have metadata, and the module of the SECOND row is found by its position too. Here the files aren't .NET
		// modules, so the modules are placeholders that don't have the names of the files.
		[Fact]
		public void ModuleOfTheSecondFileRowIsFoundByItsPosition() {
			var assembly = CreateAssembly(out var manifestModule);
			manifestModule.Resources.Add(new LinkedResource("First", new FileDefUser("First.netmodule", FileAttributes.ContainsMetadata, null), ManifestResourceAttributes.Public));
			manifestModule.Resources.Add(new LinkedResource("Second", new FileDefUser("Second.netmodule", FileAttributes.ContainsMetadata, null), ManifestResourceAttributes.Public));

			using var directory = new TempDirectory();
			var fileName = directory.GetPath("Main.dll");
			manifestModule.Write(fileName);
			File.WriteAllBytes(directory.GetPath("First.netmodule"), [1, 2, 3]);
			File.WriteAllBytes(directory.GetPath("Second.netmodule"), [1, 2, 3]);

			using var module = ModuleDefMD.Load(fileName);
			var read = module.Assembly!;
			var first = module.ResolveFile(1)!;
			var second = module.ResolveFile(2)!;
			Assert.Equal("First.netmodule", first.Name);
			Assert.Equal("Second.netmodule", second.Name);

			Assert.Equal(3, read.Modules.Count);
			Assert.Same(read.Modules[1], read.FindModule(first));
			Assert.Same(read.Modules[2], read.FindModule(second));
			Assert.NotSame(read.Modules[1], read.Modules[2]);
		}

		// An assembly with one custom attribute whose constructor is a MemberRef with string parameters. It's written
		// and read again: the "original" attribute is the one in the file.
		static AssemblyDef WriteAndReadWithAttribute(string attributeNamespace, string attributeName, params string[] arguments) {
			var assembly = CreateAssembly(out var module);
			var attributeType = new TypeRefUser(module, attributeNamespace, attributeName, module.CorLibTypes.AssemblyRef);
			var signature = MethodSig.CreateInstance(module.CorLibTypes.Void, [.. arguments.Select(a => (TypeSig)module.CorLibTypes.String)]);
			var attribute = new CustomAttribute(new MemberRefUser(module, ".ctor", signature, attributeType));
			foreach (var argument in arguments)
				attribute.ConstructorArguments.Add(new CAArgument(module.CorLibTypes.String, new UTF8String(argument)));
			assembly.CustomAttributes.Add(attribute);
			return WriteAndRead(module);
		}

		static AssemblyDef WriteAndRead(ModuleDef module) {
			var stream = new MemoryStream();
			module.Write(stream);
			return AssemblyDef.Load(stream.ToArray());
		}

		const string FrameworkName = ".NETCoreApp,Version=v8.0";

		// The file on disk still has its original name
		[Fact]
		public void AModuleIsFoundIfItsFileDefWasRenamed() {
			using var directory = new TempDirectory();
			var netModule = CSharpCompiler.Compile("public class C { }", new CSharpCompilerOptions { AssemblyName = "Module", OutputKind = Microsoft.CodeAnalysis.OutputKind.NetModule }).Image;
			File.WriteAllBytes(directory.GetPath("Module.netmodule"), netModule);
			var options = new CSharpCompilerOptions();
			options.ModuleReferences.Add(netModule);
			var fileName = directory.GetPath("Main.dll");
			File.WriteAllBytes(fileName, CSharpCompiler.Compile("class D : C { }", options).Image);

			using var module = ModuleDefMD.Load(fileName);
			var file = module.ResolveFile(1)!;
			File.Move(directory.GetPath("Module.netmodule"), directory.GetPath(file.Name));
			file.Name = "New.netmodule";
			file.ContainsMetadata = false;
			using var second = Assert.IsType<ModuleDefMD>(module.Assembly!.Modules[1]);
			Assert.NotNull(second.Find("C", isReflectionName: true));
		}

		[Fact]
		public void TheOriginalTargetFrameworkIsFoundIfTheAttributeTypeWasRenamed() {
			var assembly = WriteAndReadWithAttribute("System.Runtime.Versioning", "TargetFrameworkAttribute", FrameworkName);
			assembly.ManifestModule!.GetTypeRefs().Single(a => a.Name == "TargetFrameworkAttribute").Name = "New";
			Assert.True(assembly.TryGetOriginalTargetFrameworkAttribute(out _, out _, out _));
		}

		// Found by mutation testing: an attribute with another name or namespace isn't the TargetFrameworkAttribute,
		// also if its string looks like a framework name.
		[Theory]
		[InlineData("System.Runtime.Versioning", "TargetFrameworkAttribute", true)]
		[InlineData("System.Runtime.Versioning", "TargetPlatformAttribute", false)]
		[InlineData("System.Reflection", "TargetFrameworkAttribute", false)]
		public void OnlyAnAttributeWithTheNameIsTheTargetFramework(string attributeNamespace, string attributeName, bool expected) {
			var assembly = WriteAndReadWithAttribute(attributeNamespace, attributeName, FrameworkName);
			Assert.Equal(attributeNamespace + "." + attributeName, Assert.Single(assembly.CustomAttributes).TypeFullName);

			Assert.Equal(expected, assembly.TryGetOriginalTargetFrameworkAttribute(out var framework, out _, out _));
			Assert.Equal(expected ? ".NETCoreApp" : null, framework);
		}

		// Found by mutation testing: only the constructor with ONE string parameter is read, an attribute with the
		// name whose constructor has two strings is ignored.
		[Fact]
		public void TargetFrameworkAttributeWithTwoStringParametersIsIgnored() {
			var assembly = WriteAndReadWithAttribute("System.Runtime.Versioning", "TargetFrameworkAttribute", FrameworkName, FrameworkName);
			Assert.Equal(2, Assert.Single(assembly.CustomAttributes).ConstructorArguments.Count);

			Assert.False(assembly.TryGetOriginalTargetFrameworkAttribute(out _, out _, out _));
		}

		// Found by mutation testing: the attribute's constructor can be a MethodDef (the attribute is a type of the
		// assembly itself), and nothing is read from the MemberRef table then. This file has no MemberRef row at all.
		[Fact]
		public void TargetFrameworkAttributeWithAMethodDefConstructorNeedsNoMemberRefRow() {
			var assembly = CreateAssembly(out var module);
			var attributeType = new TypeDefUser("System.Runtime.Versioning", "TargetFrameworkAttribute", module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(attributeType);
			var constructor = new MethodDefUser(".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String),
				MethodImplAttributes.IL, MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);
			constructor.Body = new CilBody();
			constructor.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
			attributeType.Methods.Add(constructor);
			var attribute = new CustomAttribute(constructor);
			attribute.ConstructorArguments.Add(new CAArgument(module.CorLibTypes.String, new UTF8String(FrameworkName)));
			assembly.CustomAttributes.Add(attribute);

			var read = WriteAndRead(module);
			Assert.Equal(0u, ((ModuleDefMD)read.ManifestModule!).TablesStream.MemberRefTable.Rows);

			Assert.True(read.TryGetOriginalTargetFrameworkAttribute(out var framework, out var version, out _));
			Assert.Equal(".NETCoreApp", framework);
			Assert.Equal(new Version(8, 0, 0, 0), version);
		}

		sealed class CountingAssemblyResolver : IAssemblyResolver {
			public int ResolveCalls;

			public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) {
				ResolveCalls++;
				return null;
			}
		}

		// Found by mutation testing: a generic attribute is skipped before its constructor (a MemberRef of a generic
		// instance type) is read. Reading it resolves the generic type, here a type of another assembly, with the
		// assembly resolver, and a resolver that needs the target framework would then call this method again (see
		// AssemblyDefTests.TargetFrameworkIsFoundWithoutResolvingTheTypesOfOtherAttributes, where the generic type is
		// in the same module and nothing is resolved).
		[Fact]
		public void TargetFrameworkIsFoundWithoutResolvingAGenericAttributeOfAnotherAssembly() {
			var library = CSharpCompiler.Compile("public class MarkerAttribute<T> : System.Attribute { }", new CSharpCompilerOptions { AssemblyName = "Markers" });
			const string source = @"
using System;
using System.Runtime.Versioning;

[assembly: Marker<Uri>]
[assembly: TargetFramework("".NETFramework,Version=v4.8"")]
";
			var options = new CSharpCompilerOptions();
			options.References.Add(library.Image);
			var resolver = new CountingAssemblyResolver();
			var context = new ModuleContext(resolver);
			context.Resolver = new Resolver(resolver);
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile(source, options).Image, context);
			Assert.True(module.Assembly!.TryGetOriginalTargetFrameworkAttribute(out var framework, out var version, out _));

			Assert.Equal(".NETFramework", framework);
			Assert.Equal(new Version(4, 8, 0, 0), version);
			Assert.Equal(0, resolver.ResolveCalls);
			Assert.Contains(module.Assembly.CustomAttributes, a => a.TypeFullName.StartsWith("MarkerAttribute`1<", StringComparison.Ordinal));
		}
	}
}
