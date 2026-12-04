// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Resources;
using dnlib.IO;
using Xunit;

namespace dnlib.Tests.Resources {
	/// <summary>
	/// The parts of dnlib's <c>.resources</c> API that aren't about the values: the reader the file is for
	/// (<c>System.Resources.ResourceReader</c>, or <c>DeserializingResourceReader</c> of System.Resources.Extensions,
	/// which also stores how a value was serialized), and the text of the resources.
	/// </summary>
	public class ResourceSetApiTests {
		const string UserTypeName = "MyNamespace.MyType, MyAssembly, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";

		static ModuleDef CreateModule() => new ModuleDefUser("Test.dll");

		static ResourceElementSet WriteAndRead(ModuleDef module, ResourceElementSet set, ResourceDataFactory factory) {
			var stream = new MemoryStream();
			ResourceWriter.Write(module, factory, stream, set);
			return ResourceReader.Read(CreateModule(), ByteArrayDataReaderFactory.CreateReader(stream.ToArray()));
		}

		// A DeserializingResourceReader file stores the format of every serialized value: the reader gets it again
		[Theory]
		[InlineData(SerializationFormat.BinaryFormatter)]
		[InlineData(SerializationFormat.TypeConverterByteArray)]
		[InlineData(SerializationFormat.TypeConverterString)]
		[InlineData(SerializationFormat.ActivatorStream)]
		public void TheDeserializingReadersFileHasTheFormatOfEachValue(SerializationFormat format) {
			var module = CreateModule();
			var factory = new ResourceDataFactory(module);
			var set = ResourceElementSet.CreateForDeserializingResourceReader(new Version(8, 0, 0, 0));
			set.Add(new ResourceElement("value", factory.CreateSerialized(new byte[] { 1, 2, 3 }, format, factory.CreateUserResourceType(UserTypeName))));
			set.Add(new ResourceElement("text", factory.Create("text")));

			var read = WriteAndRead(module, set, factory);

			Assert.Equal(ResourceReaderType.DeserializingResourceReader, read.ReaderType);
			Assert.StartsWith("System.Resources.Extensions.DeserializingResourceReader, System.Resources.Extensions, Version=8.0.0.0", read.ResourceReaderTypeName);
			var value = Assert.IsType<BinaryResourceData>(read.ResourceElements.Single(a => a.Name == "value").ResourceData);
			Assert.Equal(format, value.Format);
			Assert.Equal(new byte[] { 1, 2, 3 }, value.Data);
			Assert.Equal(UserTypeName, value.TypeName);
			Assert.Equal(ResourceTypeCode.UserTypes, value.Code);
		}

		// The normal reader only knows values that BinaryFormatter serialized
		[Fact]
		public void TheNormalReaderOnlyHasBinaryFormatterValues() {
			var module = CreateModule();
			var factory = new ResourceDataFactory(module);
			var set = ResourceElementSet.CreateForResourceReader(module);
			set.Add(new ResourceElement("value", factory.CreateSerialized(new byte[] { 1 }, SerializationFormat.TypeConverterString, factory.CreateUserResourceType(UserTypeName))));

			Assert.Throws<NotSupportedException>(() => ResourceWriter.Write(module, new MemoryStream(), set));
		}

		[Fact]
		public void ASetIsForTheReaderOfItsMscorlibVersion() {
			var set = ResourceElementSet.CreateForResourceReader(new Version(2, 0, 0, 0), formatVersion: 1);

			Assert.Equal("System.Resources.ResourceReader, mscorlib, Version=2.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", set.ResourceReaderTypeName);
			Assert.Equal("System.Resources.RuntimeResourceSet", set.ResourceSetTypeName);
			Assert.Equal(1, set.FormatVersion);
			Assert.Equal(ResourceReaderType.ResourceReader, set.ReaderType);
			// A module whose core library isn't mscorlib gets the mscorlib of .NET Framework 4
			var coreModule = new ModuleDefUser("Test.dll", null, new AssemblyRefUser("System.Private.CoreLib", new Version(8, 0, 0, 0)));
			Assert.Contains("mscorlib, Version=4.0.0.0", ResourceElementSet.CreateForResourceReader(coreModule).ResourceReaderTypeName);
		}

		// A clone has the same reader and format, but not the resources
		[Fact]
		public void ACloneHasTheReaderOfTheSet() {
			var module = CreateModule();
			var set = ResourceElementSet.CreateForDeserializingResourceReader(new Version(8, 0, 0, 0), formatVersion: 2);
			set.Add(new ResourceElement("text", new ResourceDataFactory(module).Create("text")));

			var clone = set.Clone();

			Assert.Equal(set.ResourceReaderTypeName, clone.ResourceReaderTypeName);
			Assert.Equal(set.ResourceSetTypeName, clone.ResourceSetTypeName);
			Assert.Equal(set.ReaderType, clone.ReaderType);
			Assert.Equal(set.FormatVersion, clone.FormatVersion);
			Assert.Equal(0, clone.Count);
		}

		// A factory that creates values of its own: it knows the module it creates them for
		sealed class ModuleNameFactory : ResourceDataFactory {
			public ModuleNameFactory(ModuleDef module) : base(module) { }
			public BuiltInResourceData CreateModuleName() => Create(Module.Name.String);
		}

		[Fact]
		public void DerivedFactoryKnowsItsModule() {
			var data = new ModuleNameFactory(CreateModule()).CreateModuleName();
			Assert.Equal("Test.dll", data.Data);
		}

		// The text of a resource shows its type and its value
		[Fact]
		public void ResourcesAreShownWithTheirValues() {
			var factory = new ResourceDataFactory(CreateModule());
			var userType = factory.CreateUserResourceType(UserTypeName);

			Assert.Equal("null", factory.CreateNull().ToString());
			Assert.Equal("String: 'text'", factory.Create("text").ToString());
			Assert.Equal("Int32: '5'", factory.Create(5).ToString());
			Assert.Equal("ByteArray: Length: 3", factory.Create(new byte[3]).ToString());
			Assert.Equal("Stream: Length: 2", factory.CreateStream(new byte[2]).ToString());
			Assert.Equal("Binary: Length: 2 Format: BinaryFormatter", factory.CreateSerialized(new byte[2], SerializationFormat.BinaryFormatter, userType).ToString());
			Assert.Equal($"40 {UserTypeName}", userType.ToString());
			Assert.Equal("N: name, V: Int32: '5'", new ResourceElement("name", factory.Create(5)).ToString());
		}

		// A value that was created with another type than the type code's type is shown as its text, and a type code
		// that isn't a built-in type can't be written
		[Fact]
		public void BuiltInDataWithAnUnexpectedValueIsShownAsText() {
			var bytesThatAreText = new BuiltInResourceData(ResourceTypeCode.ByteArray, "text");
			var userType = new BuiltInResourceData(ResourceTypeCode.UserTypes, 5);

			Assert.Equal("ByteArray: 'text'", bytesThatAreText.ToString());
			Assert.Equal("UserTypes: '5'", userType.ToString());
			var set = ResourceElementSet.CreateForResourceReader(CreateModule());
			set.Add(new ResourceElement("value", userType));
			Assert.Throws<InvalidOperationException>(() => ResourceWriter.Write(CreateModule(), new MemoryStream(), set));
		}

		// The type of a value that BinaryFormatter serialized is in the data. .NET has no BinaryFormatter anymore,
		// so the type can't be found there.
		[Fact]
		public void TheTypeOfABinaryFormatterValueIsInItsData() {
			var factory = new ResourceDataFactory(CreateModule());
			byte[]? serialized = null;
#pragma warning disable SYSLIB0011 // BinaryFormatter is obsolete
			try {
				var stream = new MemoryStream();
				new System.Runtime.Serialization.Formatters.Binary.BinaryFormatter().Serialize(stream, new Version(1, 2));
				serialized = stream.ToArray();
			}
			catch (NotSupportedException) {
			}
#pragma warning restore SYSLIB0011

			if (serialized is null) {
				Assert.Throws<ApplicationException>(() => factory.CreateBinaryFormatterSerialized(new byte[] { 0 }));
				return;
			}
			var data = factory.CreateBinaryFormatterSerialized(serialized);
			Assert.StartsWith("System.Version, mscorlib", data.TypeName);
			Assert.Equal(SerializationFormat.BinaryFormatter, data.Format);
		}

		// A user type's assembly name is replaced by the full name of the assembly that the module references
		// (or its corlib) if the name has only the assembly's simple name
		[Fact]
		public void UserTypesGetTheFullNameOfTheReferencedAssembly() {
			// A module that references the assembly Other
			var created = CreateModule();
			var type = new TypeDefUser("Ns", "Derived", new TypeRefUser(created, "Ns", "Base", new AssemblyRefUser("Other", new Version(1, 2, 3, 4))));
			created.Types.Add(type);
			var stream = new MemoryStream();
			created.Write(stream);

			using (var module = ModuleDefMD.Load(stream.ToArray())) {
				var factory = new ResourceDataFactory(module);
				var corLib = module.CorLibTypes.AssemblyRef;
				var asmRef = module.GetAssemblyRefs().Single(a => a.Name == "Other");

				Assert.Equal($"System.Int32, {corLib.FullName}", factory.CreateUserResourceType($"System.Int32, {corLib.Name}").Name);
				Assert.Equal($"MyNamespace.MyType, {asmRef.FullName}", factory.CreateUserResourceType($"MyNamespace.MyType, {asmRef.Name}").Name);
				// Unknown assemblies and type names without an assembly stay the same
				Assert.Equal("MyNamespace.MyType, Unknown", factory.CreateUserResourceType("MyNamespace.MyType, Unknown").Name);
				Assert.Equal("MyNamespace.MyType", factory.CreateUserResourceType("MyNamespace.MyType").Name);
			}
		}

		// A subclass can say what the full name of an assembly that the module doesn't reference is
		[Fact]
		public void AFactorySubclassCanGiveTheFullNameOfAnAssembly() {
			var factory = new FactoryWithKnownAssembly(CreateModule());
			Assert.Equal("MyNamespace.MyType, Known, Version=1.2.3.4, Culture=neutral, PublicKeyToken=null", factory.CreateUserResourceType("MyNamespace.MyType, Known").Name);
			// The same name gets the same type
			Assert.Same(factory.CreateUserResourceType("MyNamespace.MyType, Known"), factory.CreateUserResourceType("MyNamespace.MyType, Known"));
			Assert.Equal(1, factory.Count);
		}

		sealed class FactoryWithKnownAssembly : ResourceDataFactory {
			public FactoryWithKnownAssembly(ModuleDef module) : base(module) { }
			protected override string? GetAssemblyFullName(string simpleName) =>
				simpleName == "Known" ? "Known, Version=1.2.3.4, Culture=neutral, PublicKeyToken=null" : null;
		}

		// A name that isn't a valid type name is used as it is
		[Fact]
		public void AnInvalidUserTypeNameIsUsedAsItIs() {
			var factory = new ResourceDataFactory(CreateModule());
			Assert.Equal("A[", factory.CreateUserResourceType("A[").Name);
		}

		// System.Resources.Extensions' reader isn't a default type: the CLR loads it with Type.GetType(), so it needs
		// its assembly name, and the assembly's simple name is case insensitive
		[Theory]
		[InlineData("System.Resources.Extensions.DeserializingResourceReader, System.Resources.Extensions, Version=8.0.0.0, Culture=neutral, PublicKeyToken=cc7b13ffcd2ddd51", ResourceReaderType.DeserializingResourceReader)]
		[InlineData("System.Resources.Extensions.DeserializingResourceReader, system.resources.extensions", ResourceReaderType.DeserializingResourceReader)]
		[InlineData("System.Resources.Extensions.DeserializingResourceReader", null)]
		[InlineData("System.Resources.Extensions.DeserializingResourceReader, System.Resources.ExtensionsX", null)]
		[InlineData("System.Resources.Extensions.DeserializingResourceReader, mscorlib", null)]
		[InlineData("System.Resources.ResourceReader, mscorlib", ResourceReaderType.ResourceReader)]
		[InlineData("", null)]
		public void ReaderTypeOfAReaderTypeName(string readerTypeName, ResourceReaderType? expected) =>
			Assert.Equal(expected, ResourceElementSet.GetReaderType(readerTypeName));
	}
}
