// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.TestUtils;
using Xunit;
using FileAttributes = dnlib.DotNet.FileAttributes;

namespace dnlib.Tests.Model {
	/// <summary>
	/// <see cref="AssemblyDef"/>: loading, names, finding types, friend assemblies and the target framework
	/// </summary>
	public class AssemblyDefTests {
		const string LibrarySource = @"
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

[assembly: AssemblyVersion(""1.2.3.4"")]
[assembly: InternalsVisibleTo(""Friend"")]
[assembly: TargetFramework("".NETFramework,Version=v4.6.1,Profile=Client"", FrameworkDisplayName = ""Some name"")]

namespace Ns {
	public class Outer {
		public class Inner { }
	}
}
";
		static readonly Lazy<byte[]> libraryImage = new(() =>
			CSharpCompiler.Compile(LibrarySource, new CSharpCompilerOptions { AssemblyName = "Library" }).Image);

		static AssemblyDef LoadLibrary() => AssemblyDef.Load(libraryImage.Value);

		[Fact]
		public void LoadReadsTheAssemblyOfAFile() {
			var fromBytes = AssemblyDef.Load(libraryImage.Value);
			var fromStream = AssemblyDef.Load(new MemoryStream(libraryImage.Value));

			Assert.Equal("Library", fromBytes.Name);
			Assert.Equal(new Version(1, 2, 3, 4), fromBytes.Version);
			Assert.Equal("Library", fromStream.Name);
			Assert.Same(fromBytes, fromBytes.ManifestModule!.Assembly);
			Assert.Same(fromBytes.ManifestModule, Assert.Single(fromBytes.Modules));
		}

		// A netmodule is a module without an assembly
		[Fact]
		public void LoadRejectsAFileWithoutAnAssembly() {
			var netModule = CSharpCompiler.Compile("public class C { }", new CSharpCompilerOptions { OutputKind = Microsoft.CodeAnalysis.OutputKind.NetModule }).Image;

			Assert.Throws<BadImageFormatException>(() => AssemblyDef.Load(netModule));
			using var module = ModuleDefMD.Load(netModule);
			Assert.Null(module.Assembly);
		}

		[Fact]
		public void FullNames() {
			var assembly = LoadLibrary();
			Assert.Equal("Library, Version=1.2.3.4, Culture=neutral, PublicKeyToken=null", assembly.FullName);
			Assert.Equal(assembly.FullName, assembly.GetFullNameWithPublicKeyToken());
			Assert.Equal("Library, Version=1.2.3.4, Culture=neutral, PublicKey=null", assembly.GetFullNameWithPublicKey());
			Assert.Equal(assembly.FullName, assembly.ToString());

			assembly.Culture = "de-DE";
			assembly.PublicKey = new PublicKey([1, 2, 3]);
			Assert.Equal("Library, Version=1.2.3.4, Culture=de-DE, PublicKey=010203", assembly.GetFullNameWithPublicKey());
			Assert.EndsWith("PublicKeyToken=" + assembly.PublicKeyToken, assembly.FullName, StringComparison.Ordinal);
			Assert.Equal(16, assembly.PublicKeyToken!.ToString().Length);
		}

		[Fact]
		public void TypesAndModulesAreFoundByName() {
			var assembly = LoadLibrary();

			Assert.Equal("Ns.Outer", assembly.Find("Ns.Outer", isReflectionName: true)!.FullName);
			Assert.Equal("Ns.Outer/Inner", assembly.Find("Ns.Outer+Inner", isReflectionName: true)!.FullName);
			Assert.Equal("Ns.Outer/Inner", assembly.Find("Ns.Outer/Inner", isReflectionName: false)!.FullName);
			Assert.Null(assembly.Find("Ns.Missing", isReflectionName: true));

			var module = assembly.ManifestModule!;
			var typeRef = new TypeRefUser(module, "Ns", "Outer", module);
			Assert.Same(assembly.Find("Ns.Outer", isReflectionName: true), assembly.Find(typeRef));
			Assert.Null(assembly.Find((TypeRef?)null));

			Assert.Same(module, assembly.FindModule(module.Name));
			Assert.Same(module, assembly.FindModule(module.Name.String.ToUpperInvariant()));
			Assert.Null(assembly.FindModule("Missing.dll"));
			Assert.Null(assembly.FindModule((UTF8String?)null));
			Assert.Null(assembly.FindModule((ModuleRef?)null));
			Assert.Null(assembly.FindModule((FileDef?)null));
		}

		// A module ref and a File row have file names, so FindModule() compares them with the modules' file names
		// (the file name of Location, or Name if there's no Location), not with the names in their metadata, except
		// for the manifest module, which a module ref finds by the name in its metadata (like .NET Framework)
		[Fact]
		public void ModulesOfModuleRefsAndFilesAreFoundByFileName() {
			var main = new ModuleDefUser("Main.dll");
			var renamed = new ModuleDefUser("Old.netmodule") { Location = Path.Combine(Path.GetTempPath(), "New.netmodule") };
			var assembly = new AssemblyDefUser("Main", new Version(1, 0, 0, 0));
			assembly.Modules.Add(main);
			assembly.Modules.Add(renamed);
			ModuleRef Ref(string name) => new ModuleRefUser(main, name);
			FileDef FileRow(string name, FileAttributes flags = FileAttributes.ContainsMetadata) => new FileDefUser(name, flags, null);

			Assert.Same(renamed, assembly.FindModule(Ref("New.netmodule")));
			Assert.Same(renamed, assembly.FindModule(Ref("NEW.NETMODULE")));
			Assert.Null(assembly.FindModule(Ref("Old.netmodule")));
			Assert.Same(main, assembly.FindModule(Ref("Main.dll")));
			Assert.Same(renamed, assembly.FindModule(FileRow("New.netmodule")));
			Assert.Null(assembly.FindModule(FileRow("Old.netmodule")));
			// A File row is never the manifest module, and a file without metadata isn't a module
			Assert.Null(assembly.FindModule(FileRow("Main.dll")));
			Assert.Null(assembly.FindModule(FileRow("New.netmodule", FileAttributes.ContainsNoMetadata)));
			// The name in the metadata
			Assert.Same(renamed, assembly.FindModule("Old.netmodule"));
			Assert.Null(assembly.FindModule("New.netmodule"));

			// The manifest module has no File row: a ModuleRef uses the name in its metadata, not its file name
			main.Location = Path.Combine(Path.GetTempPath(), "MainFile.dll");
			Assert.Same(main, assembly.FindModule(Ref("Main.dll")));
			Assert.Null(assembly.FindModule(Ref("MainFile.dll")));

			// If another module's file name is the name in the manifest module's metadata, a module ref with that name
			// is the manifest module (.NET Framework too)
			renamed.Location = Path.Combine(Path.GetTempPath(), "Main.dll");
			Assert.Same(main, assembly.FindModule(Ref("Main.dll")));
			Assert.Same(renamed, assembly.FindModule(FileRow("Main.dll")));

			// Without a location, a module's name is its file name
			renamed.Location = null;
			Assert.Same(renamed, assembly.FindModule(Ref("Old.netmodule")));
			Assert.Same(renamed, assembly.FindModule(FileRow("Old.netmodule")));
			Assert.Null(assembly.FindModule(Ref("New.netmodule")));
		}

		static AssemblyDefUser CreateAssembly(string name) {
			var assembly = new AssemblyDefUser(name, new Version(1, 0, 0, 0));
			assembly.Modules.Add(new ModuleDefUser(name + ".dll"));
			return assembly;
		}

		// 'Friend' can use the internal types of 'Library': Library has InternalsVisibleTo("Friend")
		[Fact]
		public void FriendAssembly() {
			var library = LoadLibrary();

			Assert.True(CreateAssembly("Friend").IsFriendAssemblyOf(library));
			Assert.False(CreateAssembly("Stranger").IsFriendAssemblyOf(library));
			Assert.False(library.IsFriendAssemblyOf(CreateAssembly("Friend")));
			Assert.True(library.IsFriendAssemblyOf(library));
			Assert.False(library.IsFriendAssemblyOf(null));
		}

		// Fixed in this commit: an InternalsVisibleTo attribute whose blob dnlib couldn't parse (eg. bytes after the
		// arguments: a raw blob) was ignored. The CLR only checks the prolog and reads the first string
		// (FriendAssemblyDescriptor::CreateFriendAssemblyDescriptor()): checked with .NET 10, the friend can call
		// the library's internal methods. A bad prolog or a null string makes the CLR throw: no assembly is a friend.
		[Theory]
		[InlineData(new byte[] { 1, 0, 6, (byte)'F', (byte)'r', (byte)'i', (byte)'e', (byte)'n', (byte)'d', 5, 0, 0x55 }, true, true)]
		[InlineData(new byte[] { 1, 0, 6, (byte)'O', (byte)'t', (byte)'h', (byte)'e', (byte)'r', (byte)'s', 5, 0, 0x55 }, false, true)]
		[InlineData(new byte[] { 2, 0, 6, (byte)'F', (byte)'r', (byte)'i', (byte)'e', (byte)'n', (byte)'d', 0, 0 }, false, false)]
		[InlineData(new byte[] { 1, 0, 0xFF, 0, 0 }, false, false)]
		[InlineData(new byte[] { 1, 0, 9, (byte)'F', (byte)'r', (byte)'i' }, false, false)]
		public void InternalsVisibleToWithARawBlob(byte[] blob, bool isFriend, bool isFriendWithAnotherAttributeForIt) {
			var library = CreateAssembly("Library");
			var module = library.ManifestModule!;
			var attributeType = module.CorLibTypes.GetTypeRef("System.Runtime.CompilerServices", "InternalsVisibleToAttribute");
			var constructor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String), attributeType);
			var attribute = new CustomAttribute(constructor, blob);
			Assert.True(attribute.IsRawBlob);
			library.CustomAttributes.Add(attribute);

			Assert.Equal(isFriend, CreateAssembly("Friend").IsFriendAssemblyOf(library));
			// An InternalsVisibleTo("Friend") with a normal blob too
			var other = new CustomAttribute(constructor);
			other.ConstructorArguments.Add(new CAArgument(module.CorLibTypes.String, new UTF8String("Friend")));
			library.CustomAttributes.Insert(0, other);
			Assert.Equal(isFriendWithAnotherAttributeForIt, CreateAssembly("Friend").IsFriendAssemblyOf(library));
		}

		static readonly PublicKey friendKey = new([1, 2, 3, 4]);
		static readonly PublicKey otherKey = new([9, 9, 9, 9]);

		// A library with InternalsVisibleTo attributes. {key} is friendKey, {other} is otherKey.
		static AssemblyDefUser CreateLibrary(bool signed, params string[] friendNames) {
			var library = CreateAssembly("Library");
			if (signed)
				library.PublicKey = new PublicKey([5, 6, 7, 8]);
			var module = library.ManifestModule!;
			var attributeType = module.CorLibTypes.GetTypeRef("System.Runtime.CompilerServices", "InternalsVisibleToAttribute");
			var constructor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String), attributeType);
			foreach (var friendName in friendNames) {
				var attribute = new CustomAttribute(constructor);
				var value = friendName.Replace("{key}", friendKey.ToString()).Replace("{other}", otherKey.ToString());
				attribute.ConstructorArguments.Add(new CAArgument(module.CorLibTypes.String, new UTF8String(value)));
				library.CustomAttributes.Add(attribute);
			}
			return library;
		}

		// Same results as CoreCLR (checked on .NET 10, Linux and Windows): a name without a public key matches
		// signed and unsigned assemblies, a name with a key only the assembly with that key, names are compared
		// case-insensitively. .NET Framework ignores names without a key if the library is signed.
		[Theory]
		[InlineData(false, "Friend", false, true)]
		[InlineData(false, "Friend", true, true)]
		[InlineData(true, "Friend", false, true)]
		[InlineData(true, "Friend", true, true)]
		[InlineData(false, "Friend, PublicKey={key}", true, true)]
		[InlineData(true, "Friend, PublicKey={key}", true, true)]
		[InlineData(false, "Friend, PublicKey={key}", false, false)]
		[InlineData(true, "Friend, PublicKey={key}", false, false)]
		[InlineData(true, "Friend, PublicKey={other}", true, false)]
		[InlineData(false, "friend", false, true)]
		[InlineData(true, "FRIEND", true, true)]
		[InlineData(false, " Friend", false, true)]
		[InlineData(false, "\"Friend\"", false, true)]
		[InlineData(false, "\"Friend\" , PublicKey=\"{key}\"", true, true)]
		[InlineData(false, "'Friend ', PublicKey={key}", true, false)]
		[InlineData(false, "\t Friend\r\n, PublicKey = {key} ", true, true)]
		[InlineData(false, "F\\riend", false, false)]
		[InlineData(false, "Friend, PublicKeyToken=null", false, true)]
		[InlineData(false, "Friend, PublicKey=null", true, true)]
		[InlineData(false, "Friend, ProcessorArchitecture=MSIL", false, true)]
		[InlineData(false, "Friend, ContentType=WindowsRuntime", false, true)]
		[InlineData(false, "Friend, Retargetable=Yes", false, true)]
		[InlineData(true, "Friend, PublicKey={key}, Retargetable=Yes", true, false)]
		[InlineData(false, "Friend, Foo=Bar", false, true)]
		[InlineData(false, "Friend\0, Version=1.0", false, true)]
		[InlineData(false, "Stranger", false, false)]
		public void FriendAssemblyNameIsMatchedLikeTheClr(bool librarySigned, string friendName, bool friendSigned, bool expected) {
			var friend = CreateAssembly("Friend");
			if (friendSigned)
				friend.PublicKey = friendKey;

			Assert.Equal(expected, friend.IsFriendAssemblyOf(CreateLibrary(librarySigned, friendName)));
		}

		// The CLR throws if one of the names is invalid, and then no assembly is a friend
		[Theory]
		[InlineData("Friend, Version=1.0.0.0")]
		[InlineData("Friend, Culture=neutral")]
		[InlineData("Friend, Culture=en")]
		[InlineData("Friend, PublicKeyToken=0123456789abcdef")]
		[InlineData("Friend, PublicKey=012")]
		[InlineData("Friend, PublicKey=null, PublicKeyToken=null")]
		[InlineData("Friend, ProcessorArchitecture=ARM64")]
		[InlineData("Friend, ContentType=Default")]
		[InlineData("Friend, Retargetable=Maybe")]
		[InlineData("Friend,")]
		[InlineData("Friend, =Bar")]
		[InlineData("Friend\\x")]
		[InlineData("Fri'end")]
		[InlineData("\"Friend")]
		[InlineData("")]
		[InlineData("\0Friend")]
		public void InvalidFriendNameMeansNoFriends(string invalidName) {
			var friend = CreateAssembly("Friend");

			Assert.False(friend.IsFriendAssemblyOf(CreateLibrary(false, invalidName)));
			Assert.False(friend.IsFriendAssemblyOf(CreateLibrary(false, "Friend", invalidName)));
			Assert.False(friend.IsFriendAssemblyOf(CreateLibrary(false, invalidName, "Friend")));
		}

		// The attributes and the assemblies can be changed after a call
		[Fact]
		public void FriendAssemblyIsCheckedAgainAfterAChange() {
			var friend = CreateAssembly("Friend");
			friend.PublicKey = friendKey;
			var library = CreateLibrary(false, "Friend, PublicKey={key}");
			var argument = library.CustomAttributes[0].ConstructorArguments[0];
			void SetName(string name) => library.CustomAttributes[0].ConstructorArguments[0] = new CAArgument(argument.Type, new UTF8String(name));
			Assert.True(friend.IsFriendAssemblyOf(library));

			SetName("Other");
			Assert.False(friend.IsFriendAssemblyOf(library));
			friend.Name = "Other";
			Assert.True(friend.IsFriendAssemblyOf(library));
			friend.Name = "Friend";
			library.CustomAttributes[0].ConstructorArguments[0] = argument;
			Assert.True(friend.IsFriendAssemblyOf(library));

			friend.PublicKey = otherKey;
			Assert.False(friend.IsFriendAssemblyOf(library));
			friend.PublicKey = friendKey;
			Assert.True(friend.IsFriendAssemblyOf(library));

			var invalid = new CustomAttribute(library.CustomAttributes[0].Constructor, [new CAArgument(argument.Type, new UTF8String("Friend, Version=1.0.0.0"))]);
			library.CustomAttributes.Add(invalid);
			Assert.False(friend.IsFriendAssemblyOf(library));
			library.CustomAttributes.Remove(invalid);
			Assert.True(friend.IsFriendAssemblyOf(library));
			library.CustomAttributes.Clear();
			Assert.False(friend.IsFriendAssemblyOf(library));
		}

		// The CLR reads the names of both attributes at the same time
		[Theory]
		[InlineData("Other", true)]
		[InlineData("Other, Version=1.0.0.0", false)]
		public void InvalidIgnoresAccessChecksToNameMeansNoFriends(string name, bool isFriend) {
			var library = CreateLibrary(false, "Friend");
			var module = library.ManifestModule!;
			var attributeType = module.CorLibTypes.GetTypeRef("System.Runtime.CompilerServices", "IgnoresAccessChecksToAttribute");
			var constructor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String), attributeType);
			library.CustomAttributes.Add(new CustomAttribute(constructor, new[] { new CAArgument(module.CorLibTypes.String, new UTF8String(name)) }));

			Assert.Equal(isFriend, CreateAssembly("Friend").IsFriendAssemblyOf(library));
			Assert.False(CreateAssembly("Other").IsFriendAssemblyOf(library));
		}

		[Fact]
		public void NullFriendNameMeansNoFriends() {
			var library = CreateLibrary(false, "Friend");
			var attribute = new CustomAttribute(library.CustomAttributes[0].Constructor);
			attribute.ConstructorArguments.Add(new CAArgument(library.ManifestModule!.CorLibTypes.String, null));
			library.CustomAttributes.Add(attribute);

			Assert.False(CreateAssembly("Friend").IsFriendAssemblyOf(library));
		}

		[Fact]
		public void TargetFrameworkAttributeIsParsed() {
			var library = LoadLibrary();

			Assert.True(library.TryGetOriginalTargetFrameworkAttribute(out var framework, out var version, out var profile));
			Assert.Equal(".NETFramework", framework);
			Assert.Equal(new Version(4, 6, 1, 0), version);
			Assert.Equal("Client", profile);
		}

		// The attribute can be a type of the assembly itself: its constructor is then a MethodDef
		[Fact]
		public void TargetFrameworkAttributeDefinedInTheAssemblyIsParsed() {
			const string source = @"
using System;
using System.Runtime.Versioning;

[assembly: TargetFramework("".NETCoreApp,Version=v8.0"")]

namespace System.Runtime.Versioning {
	[AttributeUsage(AttributeTargets.Assembly)]
	sealed class TargetFrameworkAttribute : Attribute {
		public TargetFrameworkAttribute(string frameworkName) { }
	}
}
";
			var assembly = AssemblyDef.Load(CSharpCompiler.Compile(source).Image);
			Assert.IsType<MethodDefMD>(Assert.Single(assembly.CustomAttributes, a => a.TypeFullName == "System.Runtime.Versioning.TargetFrameworkAttribute").Constructor);

			Assert.True(assembly.TryGetOriginalTargetFrameworkAttribute(out var framework, out var version, out var profile));
			Assert.Equal(".NETCoreApp", framework);
			Assert.Equal(new Version(8, 0, 0, 0), version);
			Assert.Null(profile);
		}

		// Only the digits 0-9 are digits of a version. .NET's FrameworkName doesn't accept other digits either.
		[Theory]
		[InlineData(".NETCoreApp,Version=v8.0", "8.0.0.0")]
		[InlineData(".NETFramework,Version=v4.7.2", "4.7.2.0")]
		[InlineData(".NETFramework,Version=1.2.3.4", "1.2.3.0")]
		[InlineData(".NETCoreApp,Version=v\u0668.\u0660", null)]// Arabic-Indic digits 8.0
		[InlineData(".NETCoreApp,Version=v8.\u0660", null)]
		[InlineData(".NETCoreApp,Version=v\uFF18.0", null)]// Fullwidth digit 8
		public void TargetFrameworkVersionHasAsciiDigits(string text, string? expectedVersion) {
			bool result = AssemblyDefMD.TryCreateTargetFrameworkInfo(text, out _, out var version, out _);

			Assert.Equal(expectedVersion is not null, result);
			Assert.Equal(expectedVersion, version?.ToString());
		}

		[Fact]
		public void AssemblyWithoutATargetFrameworkAttribute() {
			var assembly = AssemblyDef.Load(CSharpCompiler.Compile("public class C { }").Image);

			Assert.False(assembly.TryGetOriginalTargetFrameworkAttribute(out _, out _, out _));
			Assert.False(CreateAssembly("New").TryGetOriginalTargetFrameworkAttribute(out _, out _, out _));
		}

		[Fact]
		public void ProcessorArchitectureAndContentTypeAreBitsOfTheAttributes() {
			var assembly = CreateAssembly("New");
			Assert.True(assembly.IsProcessorArchitectureNone);
			Assert.True(assembly.IsContentTypeDefault);

			assembly.ProcessorArchitecture = AssemblyAttributes.PA_AMD64;
			assembly.ContentType = AssemblyAttributes.ContentType_WindowsRuntime;

			Assert.False(assembly.IsProcessorArchitectureNone);
			Assert.Equal(AssemblyAttributes.PA_AMD64, assembly.ProcessorArchitecture);
			Assert.True(assembly.IsContentTypeWindowsRuntime);
			Assert.Equal(AssemblyAttributes.PA_AMD64 | AssemblyAttributes.ContentType_WindowsRuntime, assembly.Attributes);

			assembly.ProcessorArchitecture = AssemblyAttributes.PA_MSIL;
			Assert.True(assembly.IsProcessorArchitectureMSIL);
			Assert.True(assembly.IsContentTypeWindowsRuntime);
		}

		[Fact]
		public void PublicKeyIsWritten() {
			var assembly = LoadLibrary();
			assembly.PublicKey = new PublicKey([1, 2, 3, 4]);
			var stream = new MemoryStream();
			assembly.Write(stream);

			var written = AssemblyDef.Load(stream.ToArray());
			Assert.Equal(new byte[] { 1, 2, 3, 4 }, written.PublicKey.Data);
			Assert.Equal(assembly.PublicKeyToken!.ToString(), written.PublicKeyToken!.ToString());
		}

		// An assembly resolver that needs the target framework of the module that has the reference, like
		// AssemblyResolver with UseTargetFrameworkForFrameworkRedirect
		sealed class TargetFrameworkReadingResolver : IAssemblyResolver {
			public int ResolveCalls;

			public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) {
				ResolveCalls++;
				sourceModule?.Assembly?.TryGetOriginalTargetFrameworkAttribute(out _, out _, out _);
				return null;
			}
		}

		// Fixed in a606e38c: the attributes of the assembly are read to find the TargetFrameworkAttribute.
		// Reading a generic attribute resolved its type with the assembly resolver, which asked for the target
		// framework again, and so on until the stack overflowed.
		[Fact]
		public void TargetFrameworkIsFoundWithoutResolvingTheTypesOfOtherAttributes() {
			const string source = @"
using System;
using System.Runtime.Versioning;

[assembly: Marker<Uri>]
[assembly: TargetFramework("".NETFramework,Version=v4.8"")]

public class MarkerAttribute<T> : Attribute { }
";
			var resolver = new TargetFrameworkReadingResolver();
			var context = new ModuleContext(resolver);
			context.Resolver = new Resolver(resolver);
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile(source).Image, context);
			Assert.True(module.Assembly!.TryGetOriginalTargetFrameworkAttribute(out var framework, out var version, out _));

			Assert.Equal(".NETFramework", framework);
			Assert.Equal(new Version(4, 8, 0, 0), version);
			Assert.Equal(0, resolver.ResolveCalls);
			Assert.Equal(2, module.Assembly.CustomAttributes.Count(a => a.TypeFullName.Contains("Marker") || a.TypeFullName.Contains("TargetFramework")));
		}

		// An assembly with [assembly: TargetFramework("...")]. It's written and read again: the "original"
		// attribute is the one in the file, not one that was added later.
		static AssemblyDef CreateAssemblyWithTargetFramework(string frameworkName) {
			var assembly = CreateAssembly("WithTargetFramework");
			var module = assembly.ManifestModule!;
			var attributeType = new TypeRefUser(module, "System.Runtime.Versioning", "TargetFrameworkAttribute", module.CorLibTypes.AssemblyRef);
			var constructor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String), attributeType);
			var attribute = new CustomAttribute(constructor);
			attribute.ConstructorArguments.Add(new CAArgument(module.CorLibTypes.String, new UTF8String(frameworkName)));
			assembly.CustomAttributes.Add(attribute);
			Assert.False(assembly.TryGetOriginalTargetFrameworkAttribute(out _, out _, out _));
			var stream = new MemoryStream();
			module.Write(stream);
			return AssemblyDef.Load(stream.ToArray());
		}

		// The name is "framework,Version=v1.2[.3][,Profile=name]" (what the runtime parses). The version has
		// three numbers, the fourth is always 0.
		[Theory]
		[InlineData(".NETCoreApp,Version=v8.0", ".NETCoreApp", "8.0.0.0", null)]
		[InlineData(".NETFramework,Version=v4.6.1,Profile=Client", ".NETFramework", "4.6.1.0", "Client")]
		[InlineData(".NETStandard,Version=2.0", ".NETStandard", "2.0.0.0", null)]
		[InlineData(" .NETFramework , Version = v4.0 , Profile = ", ".NETFramework", "4.0.0.0", null)]
		[InlineData(".NETFramework,Version=v1.2.3.4", ".NETFramework", "1.2.3.0", null)]
		[InlineData(".NETFramework,Profile=Client,Version=V3.5", ".NETFramework", "3.5.0.0", "Client")]
		public void TargetFrameworkNames(string frameworkName, string expectedFramework, string expectedVersion, string? expectedProfile) {
			var assembly = CreateAssemblyWithTargetFramework(frameworkName);

			Assert.True(assembly.TryGetOriginalTargetFrameworkAttribute(out var framework, out var version, out var profile));

			Assert.Equal(expectedFramework, framework);
			Assert.Equal(new Version(expectedVersion), version);
			Assert.Equal(expectedProfile, profile);
		}

		[Theory]
		[InlineData("")]
		[InlineData(".NETFramework")]
		[InlineData(",Version=v4.0")]
		[InlineData(".NETFramework,Version=vNext")]
		[InlineData(".NETFramework,Version=v4")]
		[InlineData(".NETFramework,Version")]
		[InlineData(".NETFramework,Profile=Client")]
		[InlineData(".NETFramework,Version=v4.0,Profile=Client,Extra=1")]
		public void InvalidTargetFrameworkNames(string frameworkName) =>
			Assert.False(CreateAssemblyWithTargetFramework(frameworkName).TryGetOriginalTargetFrameworkAttribute(out _, out _, out _));

		// The same assembly from a file on disk, and from memory where the file is mapped like the loader does
		[Fact]
		public void LoadFromAFileName() {
			using var directory = new TempDirectory();
			var fileName = directory.GetPath("Library.dll");
			File.WriteAllBytes(fileName, libraryImage.Value);

			var assembly = AssemblyDef.Load(fileName);
			try {
				Assert.Equal("Library", assembly.Name);
				Assert.Equal(fileName, assembly.ManifestModule!.Location);
			}
			finally {
				assembly.ManifestModule!.Dispose();
			}

			var netModuleFileName = directory.GetPath("Module.netmodule");
			File.WriteAllBytes(netModuleFileName, CSharpCompiler.Compile("public class C { }", new CSharpCompilerOptions { OutputKind = Microsoft.CodeAnalysis.OutputKind.NetModule }).Image);
			Assert.Throws<BadImageFormatException>(() => AssemblyDef.Load(netModuleFileName));
			// The file isn't kept open after the failed load
			File.Delete(netModuleFileName);
			Assert.False(File.Exists(netModuleFileName));
		}

		// An assembly created with the API: a type of another module of the assembly is found through the
		// ExportedType row of the manifest module that names the file of that module
		[Fact]
		public void TypeOfAnotherModuleIsFoundThroughItsExportedType() {
			var assembly = CreateAssembly("Multi");
			var manifestModule = assembly.ManifestModule!;
			var other = new ModuleDefUser("Other.netmodule");
			assembly.Modules.Add(other);
			var type = new TypeDefUser("Ns", "InOther", other.CorLibTypes.Object.TypeDefOrRef);
			other.Types.Add(type);
			var file = new FileDefUser("OTHER.NETMODULE", FileAttributes.ContainsMetadata, []);
			var noMetadata = new FileDefUser("data.bin", FileAttributes.ContainsNoMetadata, []);
			manifestModule.ExportedTypes.Add(new ExportedTypeUser(manifestModule, 0, "Ns", "InOther", TypeAttributes.Public, file));
			manifestModule.ExportedTypes.Add(new ExportedTypeUser(manifestModule, 0, "Ns", "InData", TypeAttributes.Public, noMetadata));
			manifestModule.ExportedTypes.Add(new ExportedTypeUser(manifestModule, 0, "Ns", "InMissingFile", TypeAttributes.Public,
				new FileDefUser("missing.netmodule", FileAttributes.ContainsMetadata, [])));

			// The file name is compared without case
			Assert.Same(type, assembly.Find("Ns.InOther", isReflectionName: false));
			Assert.Same(type, assembly.Find("Ns.InOther", isReflectionName: true));
			// A file without metadata or that isn't a module of the assembly has no types
			Assert.Null(assembly.Find("Ns.InData", isReflectionName: false));
			Assert.Null(assembly.Find("Ns.InMissingFile", isReflectionName: false));
		}

		// A nested type of another module is found through its exported type, whose implementation is the
		// exported type of its declaring type, which names the file
		[Fact]
		public void NestedTypeOfAnotherModuleIsFoundThroughTheExportedTypeOfItsDeclaringType() {
			var assembly = CreateAssembly("Multi");
			var manifestModule = assembly.ManifestModule!;
			var other = new ModuleDefUser("Other.netmodule");
			assembly.Modules.Add(other);
			var outer = new TypeDefUser("Ns", "Outer", other.CorLibTypes.Object.TypeDefOrRef);
			other.Types.Add(outer);
			var nested = new TypeDefUser("", "Nested", other.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.NestedPublic };
			outer.NestedTypes.Add(nested);
			var file = new FileDefUser("Other.netmodule", FileAttributes.ContainsMetadata, []);
			var exportedOuter = new ExportedTypeUser(manifestModule, 0, "Ns", "Outer", TypeAttributes.Public, file);
			manifestModule.ExportedTypes.Add(exportedOuter);
			manifestModule.ExportedTypes.Add(new ExportedTypeUser(manifestModule, 0, "", "Nested", TypeAttributes.NestedPublic, exportedOuter));

			Assert.Same(nested, assembly.Find("Ns.Outer/Nested", isReflectionName: false));
			Assert.Same(nested, assembly.Find("Ns.Outer+Nested", isReflectionName: true));
		}

		// A module can only be in one assembly. Clear() removes the assembly of every module.
		[Fact]
		public void TheModulesOfAnAssemblyKnowTheirAssembly() {
			var assembly = CreateAssembly("First");
			var second = new ModuleDefUser("Second.netmodule");
			assembly.Modules.Add(second);
			var other = CreateAssembly("Other");

			Assert.Throws<InvalidOperationException>(() => other.Modules.Add(second));
			Assert.Same(assembly, second.Assembly);

			assembly.Modules.Clear();
			Assert.Null(second.Assembly);
			Assert.Empty(assembly.Modules);
		}

		static byte[] CreateKeyPair() {
			using var rsa = new System.Security.Cryptography.RSACryptoServiceProvider(2048);
			var blob = rsa.ExportCspBlob(includePrivateParameters: true);
			blob[4] = 0x00;
			blob[5] = 0x24;
			return blob;
		}

		// The attribute of the enhanced strong naming (key migration) has the signature key and a counter signature.
		// Only one is kept: all existing ones are replaced with a new one.
		[Fact]
		public void TheSignatureKeyAttributeIsCreated() {
			var assembly = CreateAssembly("Signed");
			var identityKey = new StrongNameKey(CreateKeyPair());
			var signatureKey = new StrongNameKey(CreateKeyPair());
			var identityPublicKey = new StrongNamePublicKey(identityKey.PublicKey);
			var signaturePublicKey = new StrongNamePublicKey(signatureKey.PublicKey);

			assembly.CreateAssemblySignatureKeyAttribute(identityPublicKey, identityKey, signaturePublicKey);
			var attribute = Assert.Single(assembly.CustomAttributes);
			Assert.Equal("System.Reflection.AssemblySignatureKeyAttribute", attribute.TypeFullName);
			Assert.Equal(signaturePublicKey.ToString(), ((UTF8String)attribute.ConstructorArguments[0].Value!).String);
			var counterSignature = ((UTF8String)attribute.ConstructorArguments[1].Value!).String;
			Assert.False(string.IsNullOrEmpty(counterSignature));

			// Again, with a second attribute that isn't valid (no arguments): both are replaced with a new one
			attribute.NamedArguments.Add(new CANamedArgument(false, assembly.ManifestModule!.CorLibTypes.String, "Extra", new CAArgument(assembly.ManifestModule.CorLibTypes.String, "x")));
			assembly.CustomAttributes.Add(new CustomAttribute(new MemberRefUser(assembly.ManifestModule, ".ctor", MethodSig.CreateInstance(assembly.ManifestModule.CorLibTypes.Void),
				new TypeRefUser(assembly.ManifestModule, "System.Reflection", "AssemblySignatureKeyAttribute"))));
			assembly.CreateAssemblySignatureKeyAttribute(identityPublicKey, identityKey, signaturePublicKey);

			var updated = Assert.Single(assembly.CustomAttributes);
			Assert.NotSame(attribute, updated);
			Assert.Empty(updated.NamedArguments);
			Assert.Equal(counterSignature, ((UTF8String)updated.ConstructorArguments[1].Value!).String);
		}

		// Without a module, there's nothing to add the attribute to
		[Fact]
		public void AnAssemblyWithoutAModuleGetsNoSignatureKeyAttribute() {
			var assembly = new AssemblyDefUser("NoModule");
			var key = new StrongNameKey(CreateKeyPair());
			var publicKey = new StrongNamePublicKey(key.PublicKey);

			assembly.CreateAssemblySignatureKeyAttribute(publicKey, key, publicKey);

			Assert.Empty(assembly.CustomAttributes);
		}

		[Fact]
		public void LoadWithAContext() {
			var context = new ModuleContext();
			using var directory = new TempDirectory();
			var file = directory.GetPath("Library.dll");
			File.WriteAllBytes(file, libraryImage.Value);

			foreach (var assembly in new[] { AssemblyDef.Load(file, context), AssemblyDef.Load(libraryImage.Value, context), AssemblyDef.Load(new MemoryStream(libraryImage.Value), context) }) {
				Assert.Equal("Library", assembly.Name);
				Assert.Same(context, ((ModuleDefMD)assembly.ManifestModule!).Context);
				assembly.ManifestModule.Dispose();
			}
		}

		// A netmodule has no assembly: loading it from a stream as an assembly fails and closes the module
		[Fact]
		public void LoadingANetModuleFromAStreamFails() {
			var netModule = CSharpCompiler.Compile("public class C { }", new CSharpCompilerOptions { OutputKind = Microsoft.CodeAnalysis.OutputKind.NetModule }).Image;

			Assert.Throws<BadImageFormatException>(() => AssemblyDef.Load(new MemoryStream(netModule)));
		}

		[Fact]
		public void TheAssemblyIsWrittenToAFile() {
			var assembly = CreateAssembly("Written");
			using var directory = new TempDirectory();
			var file = directory.GetPath("Written.dll");

			assembly.Write(file);

			using var module = ModuleDefMD.Load(file);
			Assert.Equal("Written", module.Assembly!.Name);
		}

		[Fact]
		public void TheFullProcessorArchitectureIsSet() {
			var assembly = CreateAssembly("Arch");

			assembly.ProcessorArchitectureFull = AssemblyAttributes.PA_AMD64 | AssemblyAttributes.PA_Specified;
			assembly.Rid = 1;

			Assert.Equal(AssemblyAttributes.PA_AMD64 | AssemblyAttributes.PA_Specified, assembly.ProcessorArchitectureFull);
			Assert.True(assembly.IsProcessorArchitectureX64);
			Assert.Equal(1U, assembly.Rid);
		}
	}
}
