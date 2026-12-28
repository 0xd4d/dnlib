// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Loading {
	/// <summary>
	/// What was read before a module was disposed can still be used, also if it reads something else that doesn't need the metadata
	/// </summary>
	public class DisposedModuleTests {
		// Main.dll and Module.netmodule
		static string WriteAssemblyWithTwoModules(TempDirectory directory) {
			var netModule = CSharpCompiler.Compile("public class C { }", new CSharpCompilerOptions { AssemblyName = "Module", OutputKind = Microsoft.CodeAnalysis.OutputKind.NetModule }).Image;
			File.WriteAllBytes(directory.GetPath("Module.netmodule"), netModule);
			var options = new CSharpCompilerOptions { AssemblyName = "Main" };
			options.ModuleReferences.Add(netModule);
			var fileName = directory.GetPath("Main.dll");
			File.WriteAllBytes(fileName, CSharpCompiler.Compile("class D : C { }", options).Image);
			return fileName;
		}

		// The second module isn't read if the first one was disposed before that
		[Fact]
		public void ALoopCanDisposeAllModulesOfAnAssembly() {
			using var directory = new TempDirectory();
			var fileName = WriteAssemblyWithTwoModules(directory);
			var assembly = ModuleDefMD.Load(fileName).Assembly!;

			int count = 0;
			foreach (var module in assembly.Modules) {
				module.Dispose();
				count++;
			}

			Assert.Equal(2, count);
			// Windows can't open a file for writing if it's still in use
			foreach (var file in new[] { fileName, directory.GetPath("Module.netmodule") })
				File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void AssemblyResolversCanBeClearedIfTheyHaveAnAssemblyWithTwoModules(bool isDotNet) {
			using var directory = new TempDirectory();
			var module = ModuleDefMD.Load(WriteAssemblyWithTwoModules(directory));
			ICachingAssemblyResolver resolver = isDotNet ? new DotNetAssemblyResolver(module) : new AssemblyResolver();
			resolver.AddToCache(module);

			resolver.Clear();

			Assert.Empty(resolver.GetCachedAssemblies());
		}

		// The first reference is a reference to the module's own assembly
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ReferencesOfADisposedModuleAreResolved(bool isDotNet) {
			using var directory = new TempDirectory();
			var otherFile = directory.GetPath("Other.dll");
			File.WriteAllBytes(otherFile, CSharpCompiler.Compile("public class O { }", new CSharpCompilerOptions { AssemblyName = "Other" }).Image);
			var fileName = WriteAssemblyWithTwoModules(directory);
			var module = ModuleDefMD.Load(fileName);
			ICachingAssemblyResolver resolver = isDotNet ? new DotNetAssemblyResolver(module) : new AssemblyResolver { UseGAC = false };
			resolver.AddToCache(module);
			var assembly = module.Assembly!;

			module.Dispose();

			Assert.Same(assembly, resolver.Resolve(new AssemblyRefUser(assembly), module));
			Assert.Equal("Other", resolver.Resolve(new AssemblyRefUser("Other", new Version(0, 0, 0, 0)), module)?.Name);
			resolver.Clear();
		}

		const string Source = @"
public interface I {
	int P { get; }
}
public abstract class C : I {
	int I.P { get { return 0; } }
	public int P { get; set; }
	public abstract void M();
}
";

		// The semantics and overrides of all methods of a type are read together
		[Fact]
		public void MethodsOfATypeCanBeUsedIfTheirRowsWereRead() {
			var module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image);
			var type = module.Find("C", isReflectionName: true)!;
			var methods = type.Methods.ToArray();
			Assert.All(methods, a => Assert.Same(type, a.DeclaringType));
			Assert.True(methods.Single(a => a.Name == "get_P").IsGetter);
			Assert.Empty(methods.Single(a => a.Name == "M").Overrides);

			module.Dispose();

			Assert.True(methods.Single(a => a.Name == "set_P").IsSetter);
			Assert.Equal("I", methods.Single(a => a.Name == "I.get_P").Overrides.Single().MethodDeclaration!.DeclaringType!.Name);
			// No body has to be read
			var abstractMethod = methods.Single(a => a.Name == "M");
			Assert.False(abstractMethod.HasBody);
			Assert.Empty(abstractMethod.CustomDebugInfos);
		}

		// They were read from the rows of the new type: the overrides of another method, or none
		[Fact]
		public void MovedMethodsOfADisposedModuleAreStillReadFromTheirOriginalType() {
			var module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image);
			var otherModule = ModuleDefMD.Load(CSharpCompiler.Compile(Source.Replace("I", "J")).Image);
			var type = module.Find("C", isReflectionName: true)!;
			var otherType = otherModule.Find("C", isReflectionName: true)!;
			foreach (var method in type.Methods.Concat(otherType.Methods))
				_ = method.DeclaringType;
			var getter = type.Methods.Single(a => a.Name == "get_P");
			var implementation = type.Methods.Single(a => a.Name == "I.get_P");
			_ = type.Methods.Single(a => a.Name == "M").Overrides;
			Assert.True(type.Methods.Single(a => a.Name == "set_P").IsSetter);
			foreach (var method in new[] { getter, implementation }) {
				type.Methods.Remove(method);
				otherType.Methods.Add(method);
			}

			module.Dispose();

			Assert.True(getter.IsGetter);
			Assert.Equal("I", implementation.Overrides.Single().MethodDeclaration!.DeclaringType!.Name);
		}

		[Fact]
		public void HasReturnTypeDoesNotReadTheDeclaringTypeOfTheReturnType() {
			var module = ModuleDefMD.Load(CSharpCompiler.Compile("public struct S { } public class C { public S M() { return default(S); } }").Image);
			var method = module.Find("C", isReflectionName: true)!.Methods.Single(a => a.Name == "M");

			module.Dispose();

			Assert.True(method.HasReturnType);
		}
	}
}
