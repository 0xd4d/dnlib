// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.TestUtils;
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
			ResourceWriter.Write(factory, stream, set);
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
			set.Add(new ResourceElement("value", factory.CreateSerialized([1, 2, 3], format, factory.CreateUserResourceType(UserTypeName))));
			set.Add(new ResourceElement("text", factory.Create("text")));

			var read = WriteAndRead(module, set, factory);

			Assert.Equal(ResourceReaderType.DeserializingResourceReader, read.ReaderType);
			Assert.StartsWith("System.Resources.Extensions.DeserializingResourceReader, System.Resources.Extensions, Version=8.0.0.0", read.ResourceReaderTypeName, StringComparison.Ordinal);
			var value = Assert.IsType<BinaryResourceData>(read.ResourceElements.Single(a => a.Name == "value").ResourceData);
			Assert.Equal(format, value.Format);
			Assert.Equal(new byte[] { 1, 2, 3 }, value.Data);
			Assert.Equal(UserTypeName, value.TypeName);
			Assert.Equal(ResourceTypeCode.UserTypes, value.Code);
		}

		static string GetText(ResourceElementSet set) => string.Join(",", set.ResourceElements.Select(a => a.Name + "=" + ((BuiltInResourceData)a.ResourceData).Data));

		// An element in the set can be renamed: its old name can be used by a new element, and it can be added again
		[Fact]
		public void AnElementCanBeRenamedAfterItWasAdded() {
			var module = CreateModule();
			var factory = new ResourceDataFactory(module);
			var set = ResourceElementSet.CreateForResourceReader(module);
			var first = new ResourceElement("a", factory.Create("1"));
			set.Add(first);
			set.Add(new ResourceElement("c", factory.Create("3")));

			first.Name = "b";
			set.Add(new ResourceElement("a", factory.Create("4")));
			Assert.Equal("b=1,c=3,a=4", GetText(set));
			Assert.Equal(3, set.Count);
			Assert.Equal(new[] { "a=4", "b=1", "c=3" }, GetText(WriteAndRead(module, set, factory)).Split(',').OrderBy(a => a, StringComparer.Ordinal));

			// Both names are used now
			set.Add(new ResourceElement("b", factory.Create("5")));
			set.Add(new ResourceElement("a", factory.Create("6")));
			Assert.Equal("b=5,c=3,a=6", GetText(set));

			// Renamed and added again: it isn't in the set twice
			var element = set.ResourceElements.First();
			element.Name = "d";
			set.Add(element);
			set.Add(element);
			Assert.Equal("d=5,c=3,a=6", GetText(set));
			set.Add(new ResourceElement("d", factory.Create("7")));
			Assert.Equal("d=7,c=3,a=6", GetText(set));

			// It replaces the element that has the new name
			element = set.ResourceElements.Last();
			element.Name = "c";
			set.Add(element);
			Assert.Equal("d=7,c=6", GetText(set));
			set.Add(new ResourceElement("c", factory.Create("8")));
			set.Add(new ResourceElement("a", factory.Create("9")));
			Assert.Equal("d=7,c=8,a=9", GetText(set));
			Assert.Equal(3, set.Count);
		}

		// The time must be linear
		[Fact]
		public void ManyRenamedElementsCanReplaceOtherElements() {
			const int count = 50000;
			var module = CreateModule();
			var data = new ResourceDataFactory(module).Create("1");
			var set = ResourceElementSet.CreateForResourceReader(module);
			var elements = Enumerable.Range(0, count * 2).Select(i => new ResourceElement("n" + i, data)).ToArray();
			foreach (var element in elements)
				set.Add(element);

			for (int i = 0; i < count; i++) {
				elements[i].Name = "n" + (count + i);
				set.Add(elements[i]);
			}

			Assert.Equal(count, set.Count);
			Assert.Equal(elements.Take(count), set.ResourceElements);
		}

		// .NET's ResourceSet can't read a file with two resources with the same name
		[Fact]
		public void TheLastResourceIsWrittenIfTwoHaveTheSameName() {
			var module = CreateModule();
			var factory = new ResourceDataFactory(module);
			var set = ResourceElementSet.CreateForResourceReader(module);
			var first = new ResourceElement("a", factory.Create("1"));
			set.Add(first);
			set.Add(new ResourceElement("b", factory.Create("2")));
			set.Add(new ResourceElement("c", factory.Create("3")));
			first.Name = "c";

			var stream = new MemoryStream();
			ResourceWriter.Write(factory, stream, set);

			using var resourceSet = new System.Resources.ResourceSet(new MemoryStream(stream.ToArray()));
			Assert.Equal("3", resourceSet.GetString("c"));
			Assert.Equal("2", resourceSet.GetString("b"));
			Assert.Null(resourceSet.GetString("a"));
			Assert.Equal(2, WriteAndRead(module, set, factory).Count);
		}

		[Fact]
		public void ElementsCanBeReplacedWhileTheyAreEnumerated() {
			var module = CreateModule();
			var factory = new ResourceDataFactory(module);
			var set = ResourceElementSet.CreateForResourceReader(module);
			set.Add(new ResourceElement("a", factory.Create("1")));
			set.Add(new ResourceElement("b", factory.Create("2")));

			foreach (var element in set.ResourceElements)
				set.Add(new ResourceElement(element.Name, factory.Create("new")));

			Assert.Equal("a=new,b=new", GetText(set));
		}

		// The normal reader only knows values that BinaryFormatter serialized
		[Fact]
		public void TheNormalReaderOnlyHasBinaryFormatterValues() {
			var module = CreateModule();
			var factory = new ResourceDataFactory(module);
			var set = ResourceElementSet.CreateForResourceReader(module);
			set.Add(new ResourceElement("value", factory.CreateSerialized([1], SerializationFormat.TypeConverterString, factory.CreateUserResourceType(UserTypeName))));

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
			Assert.Contains("mscorlib, Version=4.0.0.0", ResourceElementSet.CreateForResourceReader(coreModule).ResourceReaderTypeName, StringComparison.Ordinal);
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

		// BinaryFormatter output (Mono's) of a MyNamespace.MyType in MyAssembly. Its members have the types Primitive,
		// String, SystemClass and Class: [X] int, [S] string, [V] System.Version, [Next] MyNamespace.MyType
		const string SerializedUserType =
			"0001000000FFFFFFFF01000000000000000C02000000414D79417373656D626C792C2056657273696F6E3D302E302E30" +
			"2E302C2043756C747572653D6E65757472616C2C205075626C69634B6579546F6B656E3D6E756C6C0501000000124D79" +
			"4E616D6573706163652E4D795479706504000000015801530156044E65787400010304080E53797374656D2E56657273" +
			"696F6E124D794E616D6573706163652E4D7954797065020000000200000005000000060300000001610A0A0B";
		// BinaryFormatter output of new Version(1, 2): a SystemClassWithMembersAndTypes record
		const string SerializedVersion =
			"0001000000FFFFFFFF010000000000000004010000000E53797374656D2E56657273696F6E04000000065F4D616A6F72" +
			"065F4D696E6F72065F4275696C64095F5265766973696F6E00000000080808080100000002000000FFFFFFFFFFFFFFFF" +
			"0B";
		const int UserTypeRecordTypeOffset = 88;
		const int UserTypeNameOffset = 94;
		const int UserTypeLibraryIdOffset = 170;
		// The BinaryTypeEnumeration of member S (String)
		const int UserTypeMemberTypeOffset = 128;

		static byte[] HexToBytes(string hex) => [.. Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16))];

		// The type of a value that BinaryFormatter serialized is in the data: it's read from the records, nothing is deserialized
		[Fact]
		public void TheTypeOfABinaryFormatterValueIsInItsData() {
			var factory = new ResourceDataFactory(CreateModule());

			var data = factory.CreateBinaryFormatterSerialized(HexToBytes(SerializedUserType));
			Assert.Equal("MyNamespace.MyType, MyAssembly, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null", data.TypeName);
			Assert.Equal(SerializationFormat.BinaryFormatter, data.Format);

			data = factory.CreateBinaryFormatterSerialized(HexToBytes(SerializedVersion));
			Assert.StartsWith("System.Version, mscorlib", data.TypeName, StringComparison.Ordinal);
		}

		// Like BinaryFormatter, only a major version > 1 is rejected, and the header's record type isn't checked
		[Theory]
		[InlineData(0, 0xFF, true)]
		[InlineData(13, 0x05, true)]
		[InlineData(9, 0x00, true)]
		[InlineData(9, 0x02, false)]
		public void OnlyAMajorVersionGreaterThan1IsRejected(int offset, int value, bool ok) {
			var bytes = HexToBytes(SerializedUserType);
			bytes[offset] = (byte)value;
			var factory = new ResourceDataFactory(CreateModule());
			if (ok)
				Assert.StartsWith("MyNamespace.MyType, MyAssembly", factory.CreateBinaryFormatterSerialized(bytes).TypeName, StringComparison.Ordinal);
			else
				Assert.Throws<ApplicationException>(() => factory.CreateBinaryFormatterSerialized(bytes));
		}

		// The 17 bytes of a SerializedStreamHeader record with root id 1, which .NET Framework's BinaryFormatter writes
		const string SerializedHeader = "0001000000FFFFFFFF0100000000000000";
		// A BinaryLibrary record with id 2: "MyAssembly, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null"
		const string MyAssemblyLibrary = "0C02000000414D79417373656D626C792C2056657273696F6E3D302E302E302E302C2043756C747572653D6E65757472616C2C205075626C69634B6579546F6B656E3D6E756C6C";

		// The root object can also be a string or an array. The data (after the header) is the output of .NET Framework
		// 4.8's BinaryFormatter, the expected name is the start of the value's Type.AssemblyQualifiedName (mscorlib
		// is replaced by the module's corlib). MyType[][] is an array of the class "MyNamespace.MyType[]". An incomplete
		// UTF-8 sequence at the end of a string isn't an error: BinaryFormatter doesn't flush its decoder.
		[Theory]
		[InlineData("0601000000036162630B", "System.String, mscorlib")] // string
		[InlineData("0F010000000100000008010000000B", "System.Int32[], mscorlib")] // int[]
		[InlineData("1001000000010000000A0B", "System.Object[], mscorlib")] // object[]
		[InlineData("1101000000010000000A0B", "System.String[], mscorlib")] // string[]
		[InlineData(MyAssemblyLibrary + "070100000000010000000100000004124D794E616D6573706163652E4D7954797065020000000A0B", "MyNamespace.MyType[], MyAssembly")] // MyType[]
		[InlineData(MyAssemblyLibrary + "070100000001010000000100000004144D794E616D6573706163652E4D79547970655B5D020000000A0B", "MyNamespace.MyType[][], MyAssembly")] // MyType[][]
		[InlineData("070100000001010000000100000007080A0B", "System.Int32[][], mscorlib")] // int[][]
		[InlineData("0701000000000100000000000000031053797374656D2E4461794F665765656B0B", "System.DayOfWeek[], mscorlib")] // DayOfWeek[]
		[InlineData("0701000000020200000001000000010000000008000000000B", "System.Int32[,], mscorlib")] // int[,]
		[InlineData("0701000000030100000001000000010000000008000000000B", "System.Int32[*], mscorlib")] // int[*]
		[InlineData(MyAssemblyLibrary + "070100000005020000000100000001000000000000000200000004124D794E616D6573706163652E4D7954797065020000000A0B", "MyNamespace.MyType[,], MyAssembly")] // MyType[,]lb
		[InlineData("0701000000010100000001000000050A0B", "System.Object[][], mscorlib")] // object[][]
		[InlineData("07010000000203000000010000000100000001000000010A0B", "System.String[,,], mscorlib")] // string[,,]
		[InlineData("0601000000036162CC0B", "System.String, mscorlib")] // "ab" + an incomplete UTF-8 sequence
		public void TheRootObjectCanBeAStringOrAnArray(string records, string expectedTypeName) {
			var factory = new ResourceDataFactory(CreateModule());
			var data = factory.CreateBinaryFormatterSerialized(HexToBytes(SerializedHeader + records));
			Assert.StartsWith(expectedTypeName + ",", data.TypeName + ",", StringComparison.Ordinal);
		}

		// The header's root id must be the id of the first object record. BinaryFormatter maps an object's id (but not
		// the root id): a positive id stays, -1 is int.MaxValue - 1, other ids are negated. Checked with .NET Framework
		// 4.8 and 3.5.
		[Theory]
		[InlineData(0, 0, true)]
		[InlineData(5, 5, true)]
		[InlineData(2, -2, true)]
		[InlineData(int.MaxValue - 1, -1, true)]
		[InlineData(1, -1, false)]
		[InlineData(0, 1, false)]
		[InlineData(-2, -2, false)]
		[InlineData(-2, 2, false)]
		[InlineData(int.MinValue, int.MinValue, false)]
		public void TheRootIdIsTheFirstObjectsMappedId(int rootId, int objectId, bool ok) {
			var bytes = HexToBytes(SerializedHeader + "0601000000036162630B");
			LittleEndian.GetBytes(rootId).CopyTo(bytes, 1);
			LittleEndian.GetBytes(objectId).CopyTo(bytes, 18);
			var factory = new ResourceDataFactory(CreateModule());
			if (ok)
				Assert.StartsWith("System.String, mscorlib", factory.CreateBinaryFormatterSerialized(bytes).TypeName, StringComparison.Ordinal);
			else
				Assert.Throws<ApplicationException>(() => factory.CreateBinaryFormatterSerialized(bytes));
		}

		// BinaryArray records. BinaryFormatter creates a single or jagged array with lower bound 0 with the first length
		// only: the other lengths and the rank don't matter. Else it calls Array.CreateInstance() with all lengths (and
		// the lower bounds): at most 32 dimensions, lengths >= 0, lower bound + length <= int.MaxValue (CLR 4).
		// Checked with .NET Framework 4.8 (and 3.5, except the lower bound + length limit, which is 1 more there).
		[Theory]
		[InlineData("00" + "02000000" + "01000000" + "FFFFFFFF", "0008" + "00000000", "System.Int32[]")] // Single, rank 2, 2nd length -1
		[InlineData("00" + "28000000" + "01000000" +
			"0500000005000000050000000500000005000000050000000500000005000000050000000500000005000000050000000500000005000000" +
			"0500000005000000050000000500000005000000050000000500000005000000050000000500000005000000050000000500000005000000" +
			"0500000005000000050000000500000005000000050000000500000005000000050000000500000005000000",
			"0008" + "00000000", "System.Int32[]")] // Single, rank 40
		[InlineData("01" + "03000000" + "00000000" + "FBFFFFFF" + "F9FFFFFF", "0708", "System.Int32[][]")] // Jagged, rank 3, negative lengths
		[InlineData("03" + "02000000" + "01000000" + "FFFFFFFF" + "00000000" + "09000000", "0008" + "00000000", "System.Int32[]")] // SingleOffset, 1st lower bound 0
		[InlineData("03" + "02000000" + "00000000" + "05000000" + "01000000" + "00000000", "0008", "System.Int32[,]")] // SingleOffset, rank 2, lower bound 1
		[InlineData("05" + "01000000" + "01000000" + "00000000", "0008" + "00000000", "System.Int32[]")] // RectangularOffset, rank 1, lower bound 0
		[InlineData("03" + "01000000" + "00000000" + "FFFFFF7F", "0008", "System.Int32[*]")] // lower bound int.MaxValue, length 0
		[InlineData("03" + "01000000" + "01000000" + "FEFFFF7F", "0008" + "00000000", "System.Int32[*]")] // lower bound int.MaxValue - 1, length 1
		[InlineData("03" + "01000000" + "03000000" + "00000080", "0008" + "000000000000000000000000", "System.Int32[*]")] // lower bound int.MinValue
		[InlineData("00" + "01000000" + "FFFFFFFF", "0008", null)] // Single, length -1
		[InlineData("00" + "00000000", "0008", null)] // rank 0
		[InlineData("02" + "02000000" + "01000000" + "FFFFFFFF", "0008", null)] // Rectangular, length -1
		[InlineData("02" + "21000000" +
			"0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000" +
			"0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000" +
			"0000000000000000000000000000000000000000",
			"0008", null)] // Rectangular, rank 33
		[InlineData("03" + "02000000" + "00000000" + "FFFFFFFF" + "01000000" + "00000000", "0008", null)] // SingleOffset, rank 2, lower bound 1, length -1
		[InlineData("03" + "01000000" + "01000000" + "FFFFFF7F", "0008", null)] // lower bound int.MaxValue, length 1
		[InlineData("05" + "02000000" + "02000000" + "01000000" + "FFFFFF7F" + "00000000", "0008", null)] // RectangularOffset, lower bound int.MaxValue
		public void ArrayRanksLengthsAndLowerBounds(string arrayInfo, string elementTypeAndItems, string? expectedTypeName) {
			var bytes = HexToBytes(SerializedHeader + "0701000000" + arrayInfo + elementTypeAndItems + "0B");
			var factory = new ResourceDataFactory(CreateModule());
			if (expectedTypeName is not null)
				Assert.StartsWith(expectedTypeName + ", mscorlib", factory.CreateBinaryFormatterSerialized(bytes).TypeName, StringComparison.Ordinal);
			else
				Assert.Throws<ApplicationException>(() => factory.CreateBinaryFormatterSerialized(bytes));
		}

		// Data BinaryFormatter can't read, and data without a root type, has no type name
		[Theory]
		[InlineData("empty")]
		[InlineData("truncated")]
		[InlineData("invalid UTF-8")]
		[InlineData("library id 0")]
		[InlineData("unknown library id")]
		[InlineData("unknown record type")]
		[InlineData("unknown member type")]
		[InlineData("root id isn't the first object's id")]
		public void InvalidDataHasNoTypeName(string kind) {
			var bytes = HexToBytes(SerializedUserType);
			switch (kind) {
			case "empty": bytes = Array.Empty<byte>(); break;
			case "truncated": Array.Resize(ref bytes, bytes.Length - 20); break;
			case "invalid UTF-8": bytes[UserTypeNameOffset] = 0xFF; break;
			case "library id 0": bytes[UserTypeLibraryIdOffset] = 0; break;
			case "unknown library id": bytes[UserTypeLibraryIdOffset] = 3; break;
			case "unknown record type": bytes[UserTypeRecordTypeOffset] = 0x20; break;
			case "unknown member type": bytes[UserTypeMemberTypeOffset] = 8; break;
			case "root id isn't the first object's id": bytes[1] = 2; break;
			}
			var factory = new ResourceDataFactory(CreateModule());
			Assert.Throws<ApplicationException>(() => factory.CreateBinaryFormatterSerialized(bytes));
		}

		// Records that can't be the root object, and invalid strings and arrays
		[Theory]
		[InlineData("0808050000000B")] // MemberPrimitiveTyped (int 5): .NET Framework's BinaryFormatter: "No top object."
		[InlineData("0A0B")] // ObjectNull
		[InlineData("0B")] // MessageEnd
		[InlineData("0901000000" + "0B")] // MemberReference
		[InlineData("0601000000036162FF0B")] // string with invalid UTF-8
		[InlineData("0602000000036162630B")] // string, its id isn't the root id
		[InlineData("0F01000000FFFFFFFF080B")] // int[] with length -1
		[InlineData("0F0100000001000000040B")] // Currency[] (no type)
		[InlineData("0F0100000001000000110B")] // Null[] (no type)
		[InlineData("0F0100000001000000120B")] // String primitive type (no type)
		[InlineData("070100000006010000000100000000080B")] // BinaryArray: unknown BinaryArrayTypeEnum 6
		[InlineData("0701000000020000000000080B")] // BinaryArray: rank 0
		[InlineData("07010000000001000000FFFFFFFF00080B")] // BinaryArray: length -1
		[InlineData("070100000000010000000100000008" + "0B")] // BinaryArray: unknown BinaryTypeEnum 8
		[InlineData("070100000000010000000100000004124D794E616D6573706163652E4D795479706502000000" + "0B")] // element class, no library
		public void RecordsThatAreNotARootTypeHaveNoTypeName(string records) {
			var factory = new ResourceDataFactory(CreateModule());
			Assert.Throws<ApplicationException>(() => factory.CreateBinaryFormatterSerialized(HexToBytes(SerializedHeader + records)));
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

			using var module = ModuleDefMD.Load(stream.ToArray());
			var factory = new ResourceDataFactory(module);
			var corLib = module.CorLibTypes.AssemblyRef;
			var asmRef = module.GetAssemblyRefs().Single(a => a.Name == "Other");

			Assert.Equal($"System.Int32, {corLib.FullName}", factory.CreateUserResourceType($"System.Int32, {corLib.Name}").Name);
			Assert.Equal($"MyNamespace.MyType, {asmRef.FullName}", factory.CreateUserResourceType($"MyNamespace.MyType, {asmRef.Name}").Name);
			// Unknown assemblies and type names without an assembly stay the same
			Assert.Equal("MyNamespace.MyType, Unknown", factory.CreateUserResourceType("MyNamespace.MyType, Unknown").Name);
			Assert.Equal("MyNamespace.MyType", factory.CreateUserResourceType("MyNamespace.MyType").Name);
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
