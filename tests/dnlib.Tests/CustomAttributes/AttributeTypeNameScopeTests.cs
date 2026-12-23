// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.CustomAttributes {
	/// <summary>
	/// A <c>typeof()</c> argument of a custom attribute is stored as the name of the type. The name has no
	/// assembly if the type is in the attribute's own assembly or in the core library: a reader looks in the
	/// own assembly first, like <c>Type.GetType()</c>. The tests read attribute bytes with a type name and check
	/// which assembly the returned type is a type of.
	/// </summary>
	public class AttributeTypeNameScopeTests {
		// Finds the core library (and the facade) that the test created, and nothing else
		sealed class CoreLibraryResolver : IAssemblyResolver {
			public AssemblyDef? CoreLibrary;
			public AssemblyDef? Facade;

			public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) =>
				assembly is null ? null :
				CoreLibrary is not null && assembly.Name == CoreLibrary.Name ? CoreLibrary :
				Facade is not null && assembly.Name == Facade.Name ? Facade : null;
		}

		readonly CoreLibraryResolver resolver = new CoreLibraryResolver();
		readonly ModuleDefUser module;

		public AttributeTypeNameScopeTests() {
			// A core library with the two types that the tests need
			var coreLibraryModule = new ModuleDefUser("mscorlib.dll");
			var coreLibrary = new AssemblyDefUser("mscorlib", new Version(4, 0, 0, 0));
			coreLibrary.Modules.Add(coreLibraryModule);
			coreLibraryModule.Types.Add(new TypeDefUser("System", "String"));
			coreLibraryModule.Types.Add(new TypeDefUser("System", "Type"));
			resolver.CoreLibrary = coreLibrary;

			// The module with the attribute, and a type of its own
			module = new ModuleDefUser("Test.dll", null, new AssemblyRefUser(coreLibrary));
			new AssemblyDefUser("Test", new Version(1, 2, 3, 4)).Modules.Add(module);
			module.Context = new ModuleContext(resolver);
			module.Types.Add(new TypeDefUser("Ns", "Own", module.CorLibTypes.Object.TypeDefOrRef));
		}

		// Reads an attribute whose only argument is typeof(a type with this name), and returns the name of the
		// assembly that the type is in
		string ReadScopeOfTypeArgument(string typeName) => ReadTypeArgument(typeName).DefinitionAssembly!.Name;

		// Reads an attribute whose only argument is typeof(a type with this name), and returns the type
		TypeSig ReadTypeArgument(string typeName) => ReadTypeArgument(module, typeName);

		static TypeSig ReadTypeArgument(ModuleDef module, string typeName) {
			var systemType = new ClassSig(module.CorLibTypes.GetTypeRef("System", "Type"));
			var constructor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, systemType),
				new TypeRefUser(module, "Ns", "SomeAttribute", module));
			// 01 00, the name with its length, 00 00 (no named arguments)
			var nameBytes = Encoding.UTF8.GetBytes(typeName);
			var blob = new List<byte> { 1, 0, (byte)nameBytes.Length };
			blob.AddRange(nameBytes);
			blob.AddRange(new byte[] { 0, 0 });

			var attribute = CustomAttributeReader.Read(module, blob.ToArray(), constructor);

			Assert.False(attribute.IsRawBlob);
			var type = Assert.IsType<TypeSig>(attribute.ConstructorArguments.Single().Value, exactMatch: false);
			Assert.Equal(typeName.Split(',')[0], type.FullName);
			return type;
		}

		[Fact]
		public void CoreLibraryTypeIsInTheCoreLibrary() =>
			Assert.Equal("mscorlib", ReadScopeOfTypeArgument("System.String"));

		[Fact]
		public void TypeOfTheModuleIsInItsAssembly() =>
			Assert.Equal("Test", ReadScopeOfTypeArgument("Ns.Own"));

		// Found by mutation testing: a module that was read from a file and has a type with the name of a core library
		// type. Its own type is the one that's found (Type.GetType() looks in the attribute's assembly first), but not a
		// type with that name that was added later: the name in the file was the name of the core library type.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void OriginalTypeWithTheNameOfACoreLibraryTypeIsFoundButNotOneThatWasAddedLater(bool typeCache) {
			module.Types.Add(new TypeDefUser("System", "String", module.CorLibTypes.Object.TypeDefOrRef));
			var stream = new System.IO.MemoryStream();
			module.Write(stream);
			using var read = ModuleDefMD.Load(stream.ToArray(), new ModuleContext(resolver));
			read.EnableTypeDefFindCache = typeCache;
			read.Types.Add(new TypeDefUser("System", "Type", read.CorLibTypes.Object.TypeDefOrRef));

			Assert.Equal("Test", ReadTypeArgument(read, "System.String").DefinitionAssembly!.Name);
			Assert.Equal("mscorlib", ReadTypeArgument(read, "System.Type").DefinitionAssembly!.Name);
		}

		// The CLR compares the loaded type of the constructor's parameter: the type ref can reference an assembly that
		// forwards System.Type to the core library. dnlib didn't read the attribute.
		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void ParameterTypeCanBeAForwardedSystemType(bool canBeResolved) {
			var facadeModule = new ModuleDefUser("Facade.dll");
			var facade = new AssemblyDefUser("Facade", new Version(1, 0, 0, 0));
			facade.Modules.Add(facadeModule);
			facadeModule.ExportedTypes.Add(new ExportedTypeUser(facadeModule, 0, "System", "Type", TypeAttributes.Public | TypeAttributes.Forwarder, new AssemblyRefUser(resolver.CoreLibrary!)));
			if (canBeResolved)
				resolver.Facade = facade;
			var parameterType = new ClassSig(new TypeRefUser(module, "System", "Type", new AssemblyRefUser(facade)));
			var constructor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, parameterType),
				new TypeRefUser(module, "Ns", "SomeAttribute", module));

			var attribute = CustomAttributeReader.Read(module, new byte[] { 1, 0, 6, (byte)'N', (byte)'s', (byte)'.', (byte)'O', (byte)'w', (byte)'n', 0, 0 }, constructor);

			Assert.False(attribute.IsRawBlob);
			Assert.Equal("Ns.Own", Assert.IsType<ClassSig>(attribute.ConstructorArguments.Single().Value).FullName);
		}

		// .NET Framework reads a version without a minor version and one that isn't specified (65535). .NET doesn't, and
		// AssemblyNameInfo doesn't either.
		[Theory]
		[InlineData("0", "0.65535.65535.65535")]
		[InlineData("65535.0.0.0", "65535.0.0.0")]
		[InlineData("1.65535", "1.65535.65535.65535")]
		[InlineData("1.2.3.4", "1.2.3.4")]
		public void VersionsThatOnlyNetFrameworkReads(string version, string expected) {
			var assembly = Assert.IsType<AssemblyRef>(ReadTypeArgument("Ns.Type, Other, Version=" + version).DefinitionAssembly, exactMatch: false);

			Assert.Equal("Other", assembly.Name);
			Assert.Equal(Version.Parse(expected), assembly.Version);
		}

		// If the core library is a facade, the CLR still searches the real core library: also a type that the facade
		// doesn't forward.
		[Theory]
		[InlineData("System.Forwarded", "Facade")]
		[InlineData("Internal.NotForwarded", "mscorlib")]
		[InlineData("No.Such", "Test2")]
		public void CoreLibraryTypeIsFoundThroughAFacade(string typeName, string expectedAssembly) {
			var coreLibraryModule = resolver.CoreLibrary!.ManifestModule!;
			coreLibraryModule.Types.Add(new TypeDefUser("System", "Object"));
			coreLibraryModule.Types.Add(new TypeDefUser("System", "Forwarded"));
			coreLibraryModule.Types.Add(new TypeDefUser("Internal", "NotForwarded"));
			var facadeModule = new ModuleDefUser("Facade.dll");
			var facade = new AssemblyDefUser("Facade", new Version(1, 0, 0, 0));
			facade.Modules.Add(facadeModule);
			facadeModule.Context = coreLibraryModule.Context = module.Context;
			foreach (var name in new[] { "Object", "Forwarded" })
				facadeModule.ExportedTypes.Add(new ExportedTypeUser(facadeModule, 0, "System", name, TypeAttributes.Public | TypeAttributes.Forwarder, new AssemblyRefUser(resolver.CoreLibrary!)));
			resolver.Facade = facade;
			var facadeUser = new ModuleDefUser("Test2.dll", null, new AssemblyRefUser(facade));
			new AssemblyDefUser("Test2", new Version(1, 2, 3, 4)).Modules.Add(facadeUser);
			facadeUser.Context = module.Context;

			Assert.Equal(expectedAssembly, ReadTypeArgument(facadeUser, typeName).DefinitionAssembly!.Name);
		}

		// A type that's nowhere must be in the attribute's assembly: only core library types can be somewhere else
		[Fact]
		public void TypeThatIsNotFoundIsInTheAttributesAssembly() =>
			Assert.Equal("Test", ReadScopeOfTypeArgument("No.Such"));

		// Fixed in this commit: a type name that starts with '!' was read as dnlib's generic param syntax ("!0" is
		// GenericVar 0), so "!0" was a generic param and "!Bang" couldn't be read. The CLR has no such syntax: they're
		// type names, eg. of types that an obfuscator renamed.
		[Theory]
		[InlineData("!Bang")]
		[InlineData("!0")]
		[InlineData("!!0")]
		public void TypeNameThatStartsWithAnExclamationMarkIsATypeName(string typeName) {
			var type = ReadTypeArgument(typeName);

			Assert.IsType<ClassSig>(type);
			Assert.Equal(typeName, type.TypeName);
			Assert.Equal("Test", type.DefinitionAssembly!.Name);
		}

		// Fixed in this commit: the reference to the attribute's assembly, which has no public key, had an empty public
		// key and the PublicKey flag. Its full name has "PublicKeyToken=null", which is read without the flag, so the
		// type name changed when the module was written again.
		[Fact]
		public void ReferenceToTheAttributesUnsignedAssemblyHasNoPublicKeyFlag() {
			var assembly = Assert.IsType<AssemblyRef>(ReadTypeArgument("No.Such").DefinitionAssembly, exactMatch: false);

			Assert.Equal("Test", assembly.Name);
			Assert.False(assembly.HasPublicKey);
			Assert.True(PublicKeyBase.IsNullOrEmpty2(Assert.IsType<PublicKeyToken>(assembly.PublicKeyOrToken)));
		}

		[Fact]
		public void NameWithAnAssemblyIsInThatAssembly() {
			var blobName = "Other.Type, Other, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";
			var systemType = new ClassSig(module.CorLibTypes.GetTypeRef("System", "Type"));
			var constructor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, systemType),
				new TypeRefUser(module, "Ns", "SomeAttribute", module));
			var blob = new byte[] { 1, 0, (byte)blobName.Length }.Concat(Encoding.UTF8.GetBytes(blobName)).Concat(new byte[] { 0, 0 }).ToArray();

			var attribute = CustomAttributeReader.Read(module, blob, constructor);

			var type = Assert.IsType<TypeSig>(attribute.ConstructorArguments.Single().Value, exactMatch: false);
			Assert.Equal("Other", type.DefinitionAssembly!.Name);
		}

		// The CLR only searches the attribute's assembly and the core library, so a type that isn't in the attribute's assembly
		// can only be in the core library. It was in the attribute's assembly, and after the module was written again, the
		// attribute had a type that doesn't exist ("System.String, Test, ...").
		[Fact]
		public void TypeThatIsNotInTheAttributesAssemblyIsInTheCoreLibraryIfTheCoreLibraryIsNotFound() {
			resolver.CoreLibrary = null;

			Assert.Equal("mscorlib", ReadScopeOfTypeArgument("System.String"));
			Assert.Equal("Test", ReadScopeOfTypeArgument("Ns.Own"));
		}

		// A module that isn't in an assembly (a .netmodule file that was loaded alone)
		[Fact]
		public void TypeOfAModuleWithoutAnAssemblyIsInTheCurrentAssembly() {
			module.Assembly!.Modules.Remove(module);

			Assert.Equal(AssemblyRef.CurrentAssembly.Name, ReadScopeOfTypeArgument("Ns.Own"));
			Assert.Equal("mscorlib", ReadScopeOfTypeArgument("System.String"));
		}
	}
}
