// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// <see cref="TargetRuntimeDetector"/> uses the TargetFrameworkAttribute, else the name of the core library
	/// </summary>
	public class TargetRuntimeDetectorTests {
		static ModuleDefMD CompileWithTargetFramework(string targetFramework) {
			var source = $"[assembly: System.Runtime.Versioning.TargetFramework(\"{targetFramework}\")] public class C {{ }}";
			return ModuleDefMD.Load(CSharpCompiler.Compile(source).Image);
		}

		static ModuleDefUser CreateModule(string corLibName, string? targetFramework = null, string corLibVersion = "4.0.0.0") {
			var module = new ModuleDefUser("Test.dll", Guid.Empty, new AssemblyRefUser(corLibName, new Version(corLibVersion)));
			var asm = new AssemblyDefUser("Test");
			asm.Modules.Add(module);
			if (targetFramework is not null) {
				var attrType = new TypeRefUser(module, "System.Runtime.Versioning", "TargetFrameworkAttribute", module.CorLibTypes.AssemblyRef);
				var ctor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String), attrType);
				asm.CustomAttributes.Add(new CustomAttribute(ctor, new[] { new CAArgument(module.CorLibTypes.String, new UTF8String(targetFramework)) }));
			}
			return module;
		}

		[Theory]
		[InlineData(".NETFramework,Version=v4.8", TargetRuntime.NetFramework)]
		[InlineData(".NETCoreApp,Version=v8.0", TargetRuntime.DotNet)]
		[InlineData(".NETCoreApp,Version=v3.1", TargetRuntime.DotNet)]
		[InlineData(".NETStandard,Version=v2.0", TargetRuntime.NetStandard)]
		[InlineData(".NETPortable,Version=v4.5,Profile=Profile259", TargetRuntime.Unknown)]
		[InlineData("Silverlight,Version=v5.0", TargetRuntime.Unknown)]
		[InlineData(".NETCore,Version=v5.0", TargetRuntime.Unknown)]
		public void TheTargetFrameworkAttributeIsUsed(string targetFramework, TargetRuntime expected) {
			using var module = CompileWithTargetFramework(targetFramework);
			Assert.Equal(expected, TargetRuntimeDetector.Detect(module));
		}

		// The core library name doesn't decide it if there's a target framework, eg. a portable class library references System.Runtime
		[Theory]
		[InlineData("mscorlib", ".NETCoreApp,Version=v8.0", TargetRuntime.DotNet)]
		[InlineData("System.Runtime", ".NETFramework,Version=v4.8", TargetRuntime.NetFramework)]
		[InlineData("System.Runtime", ".NETPortable,Version=v4.5,Profile=Profile259", TargetRuntime.Unknown)]
		[InlineData("System.Private.CoreLib", "not a target framework", TargetRuntime.DotNet)]
		public void TheTargetFrameworkAttributeOfAModuleCreatedByTheUserIsUsed(string corLibName, string targetFramework, TargetRuntime expected) =>
			Assert.Equal(expected, TargetRuntimeDetector.Detect(CreateModule(corLibName, targetFramework)));

		[Theory]
		[InlineData("mscorlib", "4.0.0.0", TargetRuntime.NetFramework)]
		// .NET Standard 1.0-1.4 and portable libraries: 4.0.0.0, 4.0.10.0, 4.0.20.0
		[InlineData("System.Runtime", "4.0.0.0", TargetRuntime.NetStandard)]
		[InlineData("system.runtime", "4.0.20.0", TargetRuntime.NetStandard)]
		// .NET Core 1.0, .NET Core 2.0, .NET 8
		[InlineData("System.Runtime", "4.1.0.0", TargetRuntime.DotNet)]
		[InlineData("system.runtime", "4.2.0.0", TargetRuntime.DotNet)]
		[InlineData("System.Runtime", "8.0.0.0", TargetRuntime.DotNet)]
		// .NET Core 2.1's reference assemblies System.dll, System.Core.dll, ...
		[InlineData("System.Runtime", "0.0.0.0", TargetRuntime.DotNet)]
		[InlineData("System.Private.CoreLib", "4.0.0.0", TargetRuntime.DotNet)]
		[InlineData("netstandard", "2.0.0.0", TargetRuntime.NetStandard)]
		[InlineData("MyCorLib", "4.0.0.0", TargetRuntime.Unknown)]
		public void WithoutATargetFrameworkTheCoreLibraryIsUsed(string corLibName, string corLibVersion, TargetRuntime expected) =>
			Assert.Equal(expected, TargetRuntimeDetector.Detect(CreateModule(corLibName, corLibVersion: corLibVersion)));

		[Fact]
		public void AModuleWithoutAnAssemblyIsDetected() {
			var module = new ModuleDefUser("Test.netmodule", Guid.Empty, new AssemblyRefUser("System.Runtime", new Version(8, 0, 0, 0)));
			Assert.Equal(TargetRuntime.DotNet, TargetRuntimeDetector.Detect(module));
		}

		// A TargetFrameworkAttribute(SomeEnum) constructor: the custom attribute reader would resolve the enum's assembly,
		// the assembly resolver calls Detect() again and the stack overflowed. Only a .ctor(string) is read.
		[Fact]
		public void ATargetFrameworkAttributeWithAnEnumArgumentDoesNotResolveAnAssembly() {
			var module = new ModuleDefUser("Evil.dll", Guid.NewGuid(), new AssemblyRefUser("mscorlib", new Version(4, 0, 0, 0))) { Kind = ModuleKind.Dll };
			var asm = new AssemblyDefUser("Evil", new Version(1, 0, 0, 0));
			asm.Modules.Add(module);
			var enumRef = new TypeRefUser(module, "N", "E", new AssemblyRefUser("Other", new Version(1, 0, 0, 0)));
			var tfaRef = new TypeRefUser(module, "System.Runtime.Versioning", "TargetFrameworkAttribute", module.CorLibTypes.AssemblyRef);
			var enumCtor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, new ValueTypeSig(enumRef)), tfaRef);
			asm.CustomAttributes.Add(new CustomAttribute(enumCtor, [1, 0, 5, 0, 0, 0, 0, 0]));
			var stringCtor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String), tfaRef);
			// .NETCoreApp,Version=v8.0 and a named argument of an enum type (also not read)
			var name = System.Text.Encoding.UTF8.GetBytes(".NETCoreApp,Version=v8.0");
			var blob = new System.Collections.Generic.List<byte> { 1, 0, (byte)name.Length };
			blob.AddRange(name);
			blob.AddRange(new byte[] { 1, 0, 0x54, 0x55, 3, (byte)'N', (byte)'.', (byte)'E', 1, (byte)'X', 0, 0, 0, 0 });
			asm.CustomAttributes.Add(new CustomAttribute(stringCtor, blob.ToArray()));
			var image = new System.IO.MemoryStream();
			module.Write(image);

			var resolver = new AssemblyResolver { UseGAC = false };
			var ctx = new ModuleContext(resolver);
			resolver.DefaultModuleContext = ctx;
			using var loaded = ModuleDefMD.Load(image.ToArray(), ctx);
			Assert.Equal(TargetRuntime.DotNet, TargetRuntimeDetector.Detect(loaded));
			Assert.Null(resolver.Resolve(new AssemblyRefUser("Other", new Version(1, 0, 0, 0)), loaded));
			Assert.True(loaded.Assembly!.TryGetOriginalTargetFrameworkAttribute(out var framework, out var version, out _));
			Assert.Equal(".NETCoreApp", framework);
			Assert.Equal(new Version(8, 0, 0, 0), version);
		}

		[Fact]
		public void NullIsUnknown() => Assert.Equal(TargetRuntime.Unknown, TargetRuntimeDetector.Detect(null));

		// The core library references itself
		[Fact]
		public void TheCoreLibraryOfTheRuntimeIsDetected() {
			using var module = ModuleDefMD.Load(typeof(object).Module.FullyQualifiedName);
#if NETFRAMEWORK
				var expected = TargetRuntime.NetFramework;
#else
			var expected = TargetRuntime.DotNet;
#endif
			Assert.Equal(expected, TargetRuntimeDetector.Detect(module));
		}
	}
}
