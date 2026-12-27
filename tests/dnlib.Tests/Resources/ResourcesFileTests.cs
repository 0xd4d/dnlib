// dnlib: See LICENSE.txt for more info

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Resources;
using dnlib.IO;
using Xunit;
using SystemResourceReader = System.Resources.ResourceReader;
using SystemResourceWriter = System.Resources.ResourceWriter;
using dnlib.TestUtils;

namespace dnlib.Tests.Resources {
	/// <summary>
	/// dnlib's reader and writer of <c>.resources</c> files (the format of <see cref="System.Resources.ResourceManager"/>,
	/// stored as embedded resources in assemblies) checked against .NET's own
	/// <see cref="System.Resources.ResourceWriter"/> and <see cref="System.Resources.ResourceReader"/>.
	/// </summary>
	public class ResourcesFileTests {
		// One resource of every type the format has a type code for. The value of "stream" is the content of
		// the stream, and a null value is the resource "null".
		static readonly Dictionary<string, object?> values = new() {
			{ "string", "text € \0 end" },
			{ "empty string", "" },
			{ "true", true },
			{ "false", false },
			{ "char", '€' },
			{ "byte", (byte)0xFE },
			{ "sbyte", (sbyte)-2 },
			{ "short", (short)-12345 },
			{ "ushort", (ushort)54321 },
			{ "int", int.MinValue },
			{ "uint", uint.MaxValue },
			{ "long", long.MinValue },
			{ "ulong", ulong.MaxValue },
			{ "float", 1.5f },
			{ "double", -2.25 },
			{ "decimal", -79228162514264337593543950335m },
			{ "DateTime", new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc) },
			{ "TimeSpan", new TimeSpan(1, 2, 3, 4, 5) },
			{ "byte array", new byte[] { 1, 2, 3, 0, 255 } },
			{ "empty byte array", new byte[0] },
			{ "null", null },
		};
		static readonly byte[] streamContent = [9, 8, 7, 6];
		const string StreamName = "stream";

		static ModuleDef CreateModule() => new ModuleDefUser("Test.dll");

		// Written by .NET
		static byte[] WriteWithSystemWriter() {
			var stream = new MemoryStream();
			using var writer = new SystemResourceWriter(stream);
			foreach (var pair in values)
				writer.AddResource(pair.Key, pair.Value);
			writer.AddResource(StreamName, new MemoryStream(streamContent));
			writer.Generate();
			return stream.ToArray();
		}

		// Written by dnlib
		static byte[] WriteWithDnlib() {
			var module = CreateModule();
			var factory = new ResourceDataFactory(module);
			var set = ResourceElementSet.CreateForResourceReader(module);
			foreach (var pair in values)
				set.Add(new ResourceElement(pair.Key, CreateData(factory, pair.Value)));
			set.Add(new ResourceElement(StreamName, factory.CreateStream(streamContent)));

			var stream = new MemoryStream();
			ResourceWriter.Write(module, stream, set);
			return stream.ToArray();
		}

		static IResourceData CreateData(ResourceDataFactory factory, object? value) => value switch {
			null => factory.CreateNull(),
			string v => factory.Create(v),
			bool v => factory.Create(v),
			char v => factory.Create(v),
			byte v => factory.Create(v),
			sbyte v => factory.Create(v),
			short v => factory.Create(v),
			ushort v => factory.Create(v),
			int v => factory.Create(v),
			uint v => factory.Create(v),
			long v => factory.Create(v),
			ulong v => factory.Create(v),
			float v => factory.Create(v),
			double v => factory.Create(v),
			decimal v => factory.Create(v),
			DateTime v => factory.Create(v),
			TimeSpan v => factory.Create(v),
			byte[] v => factory.Create(v),
			_ => throw new ArgumentException("Unknown type: " + value.GetType()),
		};

		static Dictionary<string, IResourceData> ReadWithDnlib(byte[] file) {
			var set = ResourceReader.Read(CreateModule(), ByteArrayDataReaderFactory.CreateReader(file));
			return set.ResourceElements.ToDictionary(a => a.Name, a => a.ResourceData);
		}

		static Dictionary<string, object?> ReadWithSystemReader(byte[] file) {
			var result = new Dictionary<string, object?>();
			using (var reader = new SystemResourceReader(new MemoryStream(file))) {
				foreach (DictionaryEntry entry in reader) {
					var value = entry.Value;
					// A stream resource is returned as a stream
					if (value is Stream stream) {
						var content = new MemoryStream();
						stream.CopyTo(content);
						value = content.ToArray();
					}
					result.Add((string)entry.Key, value);
				}
			}
			return result;
		}

		static void AssertAllValuesWereRead(Dictionary<string, IResourceData> resources) {
			Assert.Equal(values.Count + 1, resources.Count);
			foreach (var pair in values) {
				var data = Assert.IsType<BuiltInResourceData>(resources[pair.Key]);
				Assert.Equal(pair.Value, data.Data);
				// The value has the same type too, eg. a short isn't read as an int
				Assert.Equal(pair.Value?.GetType(), data.Data?.GetType());
			}
			var streamData = Assert.IsType<BuiltInResourceData>(resources[StreamName]);
			Assert.Equal(ResourceTypeCode.Stream, streamData.Code);
			Assert.Equal(streamContent, streamData.Data);
		}

		[Fact]
		public void DnlibReadsWhatDotNetWrote() =>
			AssertAllValuesWereRead(ReadWithDnlib(WriteWithSystemWriter()));

		[Fact]
		public void DotNetReadsWhatDnlibWrote() {
			var resources = ReadWithSystemReader(WriteWithDnlib());

			Assert.Equal(values.Count + 1, resources.Count);
			foreach (var pair in values) {
				Assert.Equal(pair.Value, resources[pair.Key]);
				Assert.Equal(pair.Value?.GetType(), resources[pair.Key]?.GetType());
			}
			Assert.Equal(streamContent, resources[StreamName]);
		}

		[Fact]
		public void DnlibReadsWhatDnlibWrote() =>
			AssertAllValuesWereRead(ReadWithDnlib(WriteWithDnlib()));

		[Fact]
		public void FileWrittenByDotNetSurvivesDnlibReadAndWrite() {
			var module = CreateModule();
			var set = ResourceReader.Read(module, ByteArrayDataReaderFactory.CreateReader(WriteWithSystemWriter()));
			var stream = new MemoryStream();
			ResourceWriter.Write(module, stream, set);

			var resources = ReadWithSystemReader(stream.ToArray());
			foreach (var pair in values)
				Assert.Equal(pair.Value, resources[pair.Key]);
			Assert.Equal(streamContent, resources[StreamName]);
		}

		[Fact]
		public void ResourceTypeCodesAreTheOnesOfTheFormat() {
			var resources = ReadWithDnlib(WriteWithSystemWriter());

			Assert.Equal(ResourceTypeCode.Null, resources["null"].Code);
			Assert.Equal(ResourceTypeCode.String, resources["string"].Code);
			Assert.Equal(ResourceTypeCode.Boolean, resources["true"].Code);
			Assert.Equal(ResourceTypeCode.Char, resources["char"].Code);
			Assert.Equal(ResourceTypeCode.Byte, resources["byte"].Code);
			Assert.Equal(ResourceTypeCode.SByte, resources["sbyte"].Code);
			Assert.Equal(ResourceTypeCode.Int16, resources["short"].Code);
			Assert.Equal(ResourceTypeCode.UInt16, resources["ushort"].Code);
			Assert.Equal(ResourceTypeCode.Int32, resources["int"].Code);
			Assert.Equal(ResourceTypeCode.UInt32, resources["uint"].Code);
			Assert.Equal(ResourceTypeCode.Int64, resources["long"].Code);
			Assert.Equal(ResourceTypeCode.UInt64, resources["ulong"].Code);
			Assert.Equal(ResourceTypeCode.Single, resources["float"].Code);
			Assert.Equal(ResourceTypeCode.Double, resources["double"].Code);
			Assert.Equal(ResourceTypeCode.Decimal, resources["decimal"].Code);
			Assert.Equal(ResourceTypeCode.DateTime, resources["DateTime"].Code);
			Assert.Equal(ResourceTypeCode.TimeSpan, resources["TimeSpan"].Code);
			Assert.Equal(ResourceTypeCode.ByteArray, resources["byte array"].Code);
		}

		[Fact]
		public void EmptyFile() {
			var stream = new MemoryStream();
			using (var writer = new SystemResourceWriter(stream)) {
				writer.Generate();
				Assert.Empty(ReadWithDnlib(stream.ToArray()));
			}

			var module = CreateModule();
			var written = new MemoryStream();
			ResourceWriter.Write(module, written, ResourceElementSet.CreateForResourceReader(module));
			Assert.Empty(ReadWithSystemReader(written.ToArray()));
		}

		[Fact]
		public void CouldBeResourcesFileChecksTheSignature() {
			Assert.True(ResourceReader.CouldBeResourcesFile(ByteArrayDataReaderFactory.CreateReader(WriteWithSystemWriter())));
			Assert.False(ResourceReader.CouldBeResourcesFile(ByteArrayDataReaderFactory.CreateReader([1, 2, 3, 4, 5, 6, 7, 8])));
			Assert.False(ResourceReader.CouldBeResourcesFile(ByteArrayDataReaderFactory.CreateReader([])));
		}

		// A file that was cut off anywhere must be read, or rejected with ResourceReaderException
		[Fact]
		public void TruncatedFileThrowsOnlyResourceReaderException() {
			var file = WriteWithSystemWriter();
			for (int length = 0; length < file.Length; length++) {
				var truncated = new byte[length];
				Array.Copy(file, truncated, length);
				try {
					ReadWithDnlib(truncated);
				}
				catch (ResourceReaderException) {
				}
				catch (Exception ex) {
					Assert.Fail($"A file truncated to {length} of {file.Length} bytes threw {ex.GetType().Name}: {ex.Message}");
				}
			}
		}

		// Every byte of the file is changed, one at a time. The file is then read or rejected, as above.
		[Fact]
		public void CorruptedFileThrowsOnlyResourceReaderException() {
			var file = WriteWithSystemWriter();
			for (int offset = 0; offset < file.Length; offset++) {
				foreach (byte value in new byte[] { 0x00, 0x7F, 0x80, 0xFF }) {
					if (file[offset] == value)
						continue;
					var corrupted = (byte[])file.Clone();
					corrupted[offset] = value;
					try {
						ReadWithDnlib(corrupted);
					}
					catch (ResourceReaderException) {
					}
					catch (Exception ex) {
						Assert.Fail($"A file with byte 0x{value:X2} at offset {offset} threw {ex.GetType().Name}: {ex.Message}");
					}
				}
			}
		}

		const string UserTypeName = "MyNamespace.MyType, MyAssembly, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";

		// Writes resources whose values are objects of a type that isn't built in (a "user type"). The data
		// is what a serializer wrote, dnlib doesn't read it.
		static byte[] WriteUserTypeResources(params (string name, byte[] data)[] resources) {
			var module = CreateModule();
			var factory = new ResourceDataFactory(module);
			var type = factory.CreateUserResourceType(UserTypeName);
			var set = ResourceElementSet.CreateForResourceReader(module);
			foreach (var resource in resources)
				set.Add(new ResourceElement(resource.name, factory.CreateSerialized(resource.data, SerializationFormat.BinaryFormatter, type)));

			var stream = new MemoryStream();
			ResourceWriter.Write(module, stream, set);
			return stream.ToArray();
		}

		[Fact]
		public void UserTypeResourcesAreReadAsTheirData() {
			var file = WriteUserTypeResources(("first", new byte[] { 1, 2, 3 }), ("second", new byte[] { 4, 5 }));

			var resources = ReadWithDnlib(file);

			var first = Assert.IsType<BinaryResourceData>(resources["first"]);
			Assert.Equal(new byte[] { 1, 2, 3 }, first.Data);
			Assert.Equal(UserTypeName, first.TypeName);
			Assert.Equal(new byte[] { 4, 5 }, Assert.IsType<BinaryResourceData>(resources["second"]).Data);
		}

		// Fixed in e63ec99d: the factory returned the same type twice, and the writer wrote it twice
		[Fact]
		public void UserTypeIsCreatedOnce() {
			var factory = new ResourceDataFactory(CreateModule());

			var type = factory.CreateUserResourceType(UserTypeName);

			Assert.Same(type, factory.CreateUserResourceType(UserTypeName));
			Assert.Equal(1, factory.Count);
			Assert.Same(type, Assert.Single(factory.GetSortedTypes()));
			Assert.Equal(ResourceTypeCode.UserTypes, type.Code);
			Assert.Equal(ResourceTypeCode.UserTypes + 1, factory.CreateUserResourceType("Other.Type, MyAssembly").Code);
		}

		// The file stores for every resource its name (UTF-16) followed by the offset of its data (4 bytes).
		// Returns where that offset is in the file.
		static int FindDataOffsetField(byte[] file, string resourceName) {
			var nameBytes = System.Text.Encoding.Unicode.GetBytes(resourceName);
			for (int i = 0; i + nameBytes.Length <= file.Length; i++) {
				if (file.Skip(i).Take(nameBytes.Length).SequenceEqual(nameBytes))
					return i + nameBytes.Length;
			}
			throw new InvalidOperationException("The file has no resource with the name " + resourceName);
		}

		// Encoding.Unicode replaces an unpaired surrogate with U+FFFD: the names were the same name, and one of the
		// resources was lost
		[Fact]
		public void NamesWithDifferentUnpairedSurrogatesAreDifferentNames() {
			var expected = new Dictionary<string, int> { { "\uD800", 1 }, { "\uD801", 2 }, { "a\uDC00", 3 } };
			var module = CreateModule();
			var factory = new ResourceDataFactory(module);
			var set = ResourceElementSet.CreateForResourceReader(module);
			foreach (var pair in expected)
				set.Add(new ResourceElement(pair.Key, factory.Create(pair.Value)));
			var stream = new MemoryStream();
			ResourceWriter.Write(module, stream, set);
			var file = stream.ToArray();

			Assert.Equal(expected, ReadWithDnlib(file).ToDictionary(a => a.Key, a => (int)Assert.IsType<BuiltInResourceData>(a.Value).Data!));
			// ResourceManager finds a resource by the hash and the chars of its name
			WithResourceManager(file, manager => {
				foreach (var pair in expected)
					Assert.Equal(pair.Value, manager.GetObject(pair.Key, System.Globalization.CultureInfo.InvariantCulture));
			});
		}

		// The value and the type names are UTF-8 strings. Like .NET's writer, an unpaired surrogate is written as U+FFFD.
		// Fixed in this commit: ResourceWriter threw an EncoderFallbackException if it ran on .NET Framework.
		[Fact]
		public void UnpairedSurrogateInAStringValueIsWrittenLikeDotNetWritesIt() {
			const string value = "a\uD800b";
			var expected = new MemoryStream();
			using var writer = new SystemResourceWriter(expected);
			writer.AddResource("Name", value);
			writer.Generate();
			var module = CreateModule();
			var set = ResourceElementSet.CreateForResourceReader(module);
			set.Add(new ResourceElement("Name", new ResourceDataFactory(module).Create(value)));
			var stream = new MemoryStream();
			ResourceWriter.Write(module, stream, set);
			var file = stream.ToArray();
			var bytes = new byte[] { 5, (byte)'a', 0xEF, 0xBF, 0xBD, (byte)'b' };
			Assert.Equal(bytes, expected.ToArray().Skip((int)expected.Length - bytes.Length));
			Assert.Equal(bytes, file.Skip(file.Length - bytes.Length));
			Assert.Equal("a\uFFFDb", ((BuiltInResourceData)ReadWithDnlib(file)["Name"]).Data);
		}

		// An unpaired surrogate that's encoded as UTF-8 (ED A0 80) isn't kept by .NET's reader, and the number of U+FFFD
		// chars depends on the runtime
		[Fact]
		public void EncodedUnpairedSurrogateInAStringValueIsReadLikeDotNetReadsIt() {
			var stream = new MemoryStream();
			byte[] file;
			using (var writer = new SystemResourceWriter(stream)) {
				writer.AddResource("Name", "a###b");
				writer.Generate();
				file = stream.ToArray();
			}
			// The value is the last string in the file
			Assert.Equal(new byte[] { 5, 0x61, 0x23, 0x23, 0x23, 0x62 }, file.Skip(file.Length - 6));
			new byte[] { 0xED, 0xA0, 0x80 }.CopyTo(file, file.Length - 4);

			string expected;
			using (var reader = new SystemResourceReader(new MemoryStream(file)))
				expected = (string)reader.Cast<DictionaryEntry>().Single().Value!;
			Assert.StartsWith("a\uFFFD", expected, StringComparison.Ordinal);
			Assert.Equal(expected, ((BuiltInResourceData)ReadWithDnlib(file)["Name"]).Data);
		}

		// ResourceManager searches the hash of the name: it doesn't find a resource with another hash. dnlib returned the
		// value of the first resource with the name.
		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void OfTwoResourcesWithTheSameNameTheOneWithTheCorrectHashIsUsed(bool firstHasWrongHash) {
			// The hashes are sorted: "b" has a bigger hash than "a"
			var module = CreateModule();
			var factory = new ResourceDataFactory(module);
			var set = ResourceElementSet.CreateForResourceReader(module);
			set.Add(new ResourceElement("a", factory.Create(1)));
			set.Add(new ResourceElement("b", factory.Create(2)));
			var stream = new MemoryStream();
			ResourceWriter.Write(module, stream, set);
			var file = stream.ToArray();
			// Rename one of them, its hash doesn't change
			var (oldName, newName) = firstHasWrongHash ? ("a", "b") : ("b", "a");
			int nameOffset = FindDataOffsetField(file, oldName) - 2;
			file[nameOffset] = (byte)newName[0];

			var resource = Assert.Single(ReadWithDnlib(file));

			Assert.Equal(newName, resource.Key);
			Assert.Equal(firstHasWrongHash ? 2 : 1, ((BuiltInResourceData)resource.Value).Data);
		}

		// Fixed in 4eec887c and 5c599f17: the size of a user type's data isn't stored, it's what's between its
		// offset and the next resource's offset. If two resources had the same offset, that was 0 bytes for one
		// of them, and the whole file was rejected.
		[Fact]
		public void TwoUserTypeResourcesCanUseTheSameData() {
			var file = WriteUserTypeResources(("first", new byte[] { 1, 2, 3 }), ("second", new byte[] { 4, 5 }), ("third", new byte[] { 6 }));
			int firstOffsetField = FindDataOffsetField(file, "first");
			int secondOffsetField = FindDataOffsetField(file, "second");
			Assert.NotEqual(LittleEndian.ToInt32(file, firstOffsetField), LittleEndian.ToInt32(file, secondOffsetField));
			// "second" now uses the data of "first"
			Array.Copy(file, firstOffsetField, file, secondOffsetField, 4);

			var resources = ReadWithDnlib(file);

			Assert.Equal(3, resources.Count);
			var first = Assert.IsType<BinaryResourceData>(resources["first"]).Data;
			var second = Assert.IsType<BinaryResourceData>(resources["second"]).Data;
			Assert.Equal(first, second);
			// The data ends where the next resource's data starts. Nothing uses the old data of "second"
			// anymore, so it can be part of it.
			Assert.Equal(new byte[] { 1, 2, 3 }, first.Take(3));
		}

		// AUD-13: the type code of user type 64 and up is 2 bytes. If another resource's data starts at its 2nd byte,
		// the data ended before the type code (-1 bytes) and the whole file was rejected. The .NET Framework reads
		// both resources: it deserializes the object without using a size (only GetResourceData() throws).
		[Fact]
		public void ResourceDataCanStartInsideTheTypeCodeOfAUserType() {
			var module = CreateModule();
			var factory = new ResourceDataFactory(module);
			var set = ResourceElementSet.CreateForResourceReader(module);
			for (int i = 0; i < 64; i++)
				set.Add(new ResourceElement("filler" + i, factory.CreateSerialized([(byte)i], SerializationFormat.BinaryFormatter, factory.CreateUserResourceType("Filler" + i + ", MyAssembly"))));
			// 7-bit encoded type code 0x40 + 64 = 80 01. Byte 01 is the type code of a string, and the serialized data
			// starts with a string of length 3.
			var serializedData = new byte[] { 3, (byte)'a', (byte)'b', (byte)'c', 0xF0, 0xF1 };
			set.Add(new ResourceElement("user", factory.CreateSerialized(serializedData, SerializationFormat.BinaryFormatter, factory.CreateUserResourceType(UserTypeName))));
			set.Add(new ResourceElement("other", factory.CreateNull()));
			var stream = new MemoryStream();
			ResourceWriter.Write(module, stream, set);
			var file = stream.ToArray();
			int userOffsetField = FindDataOffsetField(file, "user");
			int otherOffsetField = FindDataOffsetField(file, "other");
			LittleEndian.GetBytes(LittleEndian.ToInt32(file, userOffsetField) + 1).CopyTo(file, otherOffsetField);

			var resources = ReadWithDnlib(file);

			Assert.Equal(66, resources.Count);
			var user = Assert.IsType<BinaryResourceData>(resources["user"]);
			Assert.Equal(UserTypeName, user.TypeName);
			// The data ends where the next resource's data starts: nothing uses the old data of "other" anymore
			Assert.Equal(serializedData, user.Data.Take(serializedData.Length));
			Assert.Equal("abc", Assert.IsType<BuiltInResourceData>(resources["other"]).Data);
		}

		// A user type's data can be empty (dnlib writes it). The next resource's data then starts right after the type
		// code, and that's where the empty data ends: it's not the next resource's data.
		[Fact]
		public void EmptyUserTypeDataStaysEmpty() {
			var resources = new List<(string name, byte[] data)>();
			for (int i = 0; i < 8; i++) {
				resources.Add(("empty" + i, Array.Empty<byte>()));
				resources.Add(("big" + i, Enumerable.Repeat((byte)(i + 1), 1000).ToArray()));
			}
			var file = WriteUserTypeResources([.. resources]);

			var read = ReadWithDnlib(file);

			Assert.Equal(resources.Count, read.Count);
			foreach (var resource in resources)
				Assert.Equal(resource.data, Assert.IsType<BinaryResourceData>(read[resource.name]).Data);
		}

		// A resource that can't be read isn't in the set, like the other resources that .NET can still read
		static void AssertHasOnlyAnInvalidResource(byte[] file) {
			var set = ResourceReader.Read(CreateModule(), ByteArrayDataReaderFactory.CreateReader(file));
			Assert.Empty(set.ResourceElements);
			Assert.True(set.HasInvalidResources);
		}

		// .NET only throws when it reads the invalid resource: an obfuscator can add one that's never read. dnlib threw
		// and none of the resources could be read.
		[Theory]
		[InlineData("nothing")]
		[InlineData("name offset")]
		[InlineData("name length")]
		[InlineData("data offset")]
		[InlineData("type code")]
		[InlineData("string length")]
		public void OtherResourcesAreReadIfOneIsInvalid(string invalid) {
			var file = WriteStrings(("bad", "x"), ("good", "value"));
			int badDataOffsetField = FindDataOffsetField(file, "bad");
			int dataSectionOffset = file.Length - (2 + 1) - (2 + 5);
			int badData = dataSectionOffset + LittleEndian.ToInt32(file, badDataOffsetField);
			// String is type code 1, then the length and the chars
			Assert.Equal(new byte[] { 1, 1, (byte)'x' }, file.Skip(badData).Take(3));
			switch (invalid) {
			case "nothing": break;
			case "name offset":
				// The name offsets are before the offset of the data section and the names. The first name has offset 0.
				int namesOffset = Math.Min(badDataOffsetField - 6, FindDataOffsetField(file, "good") - 8) - 1;
				int badNameOffset = badDataOffsetField - 7 - namesOffset;
				int field = namesOffset - 4 - 8;
				if (LittleEndian.ToInt32(file, field) != badNameOffset)
					field += 4;
				Assert.Equal(badNameOffset, LittleEndian.ToInt32(file, field));
				LittleEndian.GetBytes(0x7FFFFFF0).CopyTo(file, field);
				break;
			case "name length": file[badDataOffsetField - 7] = 0x7F; break;
			case "data offset": LittleEndian.GetBytes(0x7FFFFFF0).CopyTo(file, badDataOffsetField); break;
			case "type code": file[badData] = 0x3F; break;
			case "string length": file[badData + 1] = 0x7F; break;
			default: throw new ArgumentException(invalid);
			}

			var set = ResourceReader.Read(CreateModule(), ByteArrayDataReaderFactory.CreateReader(file));

			Assert.Equal(invalid != "nothing", set.HasInvalidResources);
			Assert.Equal(invalid == "nothing" ? new[] { "bad", "good" } : ["good"], set.ResourceElements.Select(a => a.Name).OrderBy(a => a, StringComparer.Ordinal));
			Assert.Equal("value", ((BuiltInResourceData)set.ResourceElements.Single(a => a.Name == "good").ResourceData).Data);
			WithResourceManager(file, manager => Assert.Equal("value", manager.GetObject("good", System.Globalization.CultureInfo.InvariantCulture)));
		}

#if NET
		// Many invalid resources can use the same long name. It isn't read, or a small file would use many GBs.
		[Fact]
		public void TheNameOfAnInvalidResourceIsNotRead() {
			const int count = 500, nameLength = 200_000;
			var resources = new (string name, string value)[count];
			for (int i = 0; i < count; i++)
				resources[i] = ("n" + i, "x");
			resources[0] = (new string('N', nameLength), "x");
			var file = WriteStrings(resources);
			int dataOffsetField = FindDataOffsetField(file, resources[0].name);
			LittleEndian.GetBytes(0x7FFFFFF0).CopyTo(file, dataOffsetField);
			// The name's length uses 3 bytes. All name offsets are before the offset of the data section and the first name.
			int firstName = dataOffsetField - nameLength * 2 - 3;
			for (int i = 0; i < count; i++)
				LittleEndian.GetBytes(0).CopyTo(file, firstName - 4 - 4 * (i + 1));
			var module = CreateModule();

			long allocated = GC.GetAllocatedBytesForCurrentThread();
			var set = ResourceReader.Read(module, ByteArrayDataReaderFactory.CreateReader(file));
			allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

			Assert.Empty(set.ResourceElements);
			Assert.True(set.HasInvalidResources);
			Assert.InRange(allocated, 0, 10_000_000);
		}
#endif

		// Reads the file with ResourceManager, as an embedded resource of an assembly
		static void WithResourceManager(byte[] file, Action<System.Resources.ResourceManager> action) {
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class C { }").Image);
			module.Resources.Add(new EmbeddedResource("R.resources", file));
			var stream = new MemoryStream();
			module.Write(stream);
			using var loaded = new LoadedAssembly(stream.ToArray());
			action(new System.Resources.ResourceManager("R", loaded.Assembly));
		}

		// The length of a resource's name is a 7-bit encoded number. If it's negative, the resource is invalid.
		[Fact]
		public void ResourceWithANegativeNameLengthIsInvalid() {
			var file = WriteUserTypeResources(("abcd", new byte[] { 1 }));
			// The name's length (one byte) and the name (8 bytes) are before the data offset field
			int lengthOffset = FindDataOffsetField(file, "abcd") - 9;
			Assert.Equal(8, file[lengthOffset]);
			// 0x80000000
			Array.Copy(new byte[] { 0x80, 0x80, 0x80, 0x80, 0x08 }, 0, file, lengthOffset, 5);

			AssertHasOnlyAnInvalidResource(file);
		}

		// Fixed in this commit: these offsets weren't checked, and a negative one could wrap around to some other
		// position in the file (found by the checked-arithmetic build). .NET's ResourceReader can't read such a file
		// either: it throws when it reads the header (data section offset) or the resource (name and data offsets).
		// The header ends with the name offsets (one per resource) and the offset of the data section; the names
		// are next.
		[Theory]
		[InlineData("data section", -1, "Invalid data section offset")]
		[InlineData("data section", int.MinValue, "Invalid data section offset")]
		// Before the names
		[InlineData("data section", 0, "Invalid data section offset")]
		[InlineData("name", -1, null)]
		[InlineData("name", int.MinValue, null)]
		// After the names, in the data section
		[InlineData("name", 0x1000, null)]
		[InlineData("data", -1, null)]
		[InlineData("data", int.MinValue, null)]
		// After the end of the file
		[InlineData("data", 0x1000, null)]
		public void OffsetThatDotNetRejectsIsAnErrorOrTheResourceIsInvalid(string field, int value, string? expectedMessage) {
			var file = WriteStrings(("a", "x"));
			int dataOffsetField = FindDataOffsetField(file, "a");
			// The name's length (1 byte) and the name (2 bytes) are before it
			int dataSectionOffsetField = dataOffsetField - 3 - 4;
			int nameOffsetField = dataSectionOffsetField - 4;
			Assert.Equal(0, LittleEndian.ToInt32(file, nameOffsetField));
			Assert.Equal(0, LittleEndian.ToInt32(file, dataOffsetField));
			int fieldOffset = field switch {
				"data section" => dataSectionOffsetField,
				"name" => nameOffsetField,
				_ => dataOffsetField,
			};
			LittleEndian.GetBytes(value).CopyTo(file, fieldOffset);

			if (expectedMessage is null)
				AssertHasOnlyAnInvalidResource(file);
			else {
				var exception = Assert.Throws<ResourceReaderException>(() => ReadWithDnlib(file));
				Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);
			}
			var systemException = Record.Exception(() => ReadWithSystemReader(file));
			Assert.True(systemException is FormatException or BadImageFormatException, $".NET's reader: {systemException}");
		}

		// If many resources use the same data, the reader would read more bytes than the file has. The file is
		// rejected so a small file can't use a lot of memory.
		[Fact]
		public void ResourcesThatUseMoreBytesThanTheFileHasAreAnError() {
			var data = new byte[100];
			var file = WriteUserTypeResources(("r1", data), ("r2", data), ("r3", data), ("r4", data), ("r5", data));
			int firstOffsetField = FindDataOffsetField(file, "r1");
			foreach (var name in new[] { "r2", "r3", "r4", "r5" })
				Array.Copy(file, firstOffsetField, file, FindDataOffsetField(file, name), 4);

			var exception = Assert.Throws<ResourceReaderException>(() => ReadWithDnlib(file));
			Assert.Contains("use more bytes than the file has", exception.Message, StringComparison.Ordinal);
		}

		// A DeserializingResourceReader file stores how a value was serialized. A resource with an unknown format is invalid.
		[Fact]
		public void ResourceWithAnUnknownSerializationFormatIsInvalid() {
			var module = CreateModule();
			var factory = new ResourceDataFactory(module);
			var set = ResourceElementSet.CreateForDeserializingResourceReader(new Version(4, 0, 0, 0));
			var data = new byte[] { 0xAB, 0xCD, 0xEF };
			set.Add(new ResourceElement("value", factory.CreateSerialized(data, SerializationFormat.TypeConverterByteArray, factory.CreateUserResourceType(UserTypeName))));
			var stream = new MemoryStream();
			ResourceWriter.Write(factory, stream, set);
			var file = stream.ToArray();
			// The value is the type code, the format, the length and the data
			int dataOffset = file.Length - data.Length;
			Assert.Equal(data, file.Skip(dataOffset));
			Assert.Equal((byte)SerializationFormat.TypeConverterByteArray, file[dataOffset - 2]);
			file[dataOffset - 2] = 0x7F;

			AssertHasOnlyAnInvalidResource(file);
		}

		static byte[] WriteStrings(params (string name, string value)[] resources) {
			var module = CreateModule();
			var factory = new ResourceDataFactory(module);
			var set = ResourceElementSet.CreateForResourceReader(module);
			foreach (var (name, value) in resources)
				set.Add(new ResourceElement(name, factory.Create(value)));
			var stream = new MemoryStream();
			ResourceWriter.Write(module, stream, set);
			return stream.ToArray();
		}

		// The padding and the offset of the data are relative to the start of the resources, not to the start of the
		// stream: the caller could have written something to the stream first
		[Fact]
		public void ResourcesWrittenAfterOtherDataAreTheSame() {
			var module = CreateModule();
			var factory = new ResourceDataFactory(module);
			var set = ResourceElementSet.CreateForResourceReader(module);
			foreach (var pair in values)
				set.Add(new ResourceElement(pair.Key, CreateData(factory, pair.Value)));
			var expected = new MemoryStream();
			ResourceWriter.Write(module, expected, set);

			for (int prefixLength = 1; prefixLength < 8; prefixLength++) {
				var stream = new MemoryStream();
				stream.Write(new byte[prefixLength], 0, prefixLength);
				ResourceWriter.Write(module, stream, set);

				var file = stream.ToArray().Skip(prefixLength).ToArray();
				Assert.Equal(expected.ToArray(), file);
				Assert.Equal(values.Count, ReadWithSystemReader(file).Count);
			}
		}

		static uint Hash(string key) {
			uint value = 0x1505;
			foreach (var c in key)
				value = ((value << 5) + value) ^ c;
			return value;
		}

		// A name can be used twice (the writers don't do it). The CLR's ResourceManager finds the first one in the table
		// (sorted by the hashes of the names), so dnlib keeps that one.
		[Fact]
		public void NameThatIsUsedTwiceIsTheFirstOneInTheTable() {
			var file = WriteStrings(("aa", "first"), ("ab", "second"));
			// Rename "ab" to "aa" and give it the hash of "aa"
			Array.Copy(System.Text.Encoding.Unicode.GetBytes("aa"), 0, file, FindDataOffsetField(file, "ab") - 4, 4);
			var hashAb = LittleEndian.GetBytes(Hash("ab"));
			int hashOffset = Enumerable.Range(0, file.Length - 4).Single(i => file.Skip(i).Take(4).SequenceEqual(hashAb));
			Array.Copy(LittleEndian.GetBytes(Hash("aa")), 0, file, hashOffset, 4);

			string expected;
			using (var reader = new SystemResourceReader(new MemoryStream(file))) {
				reader.GetResourceData("aa", out _, out var data);
				expected = System.Text.Encoding.UTF8.GetString(data).Contains("first") ? "first" : "second";
			}
			var resources = ReadWithDnlib(file);

			var resource = Assert.IsType<BuiltInResourceData>(Assert.Single(resources).Value);
			Assert.Equal(expected, resource.Data);
		}

		// The CLR compares the number of bytes of a name in an embedded resource, so it never finds a name with an odd number of
		// bytes: another resource with the same chars is used.
		// Fixed in this commit: the name without its last byte was found first
		[Fact]
		public void NameWithAnOddNumberOfBytesDoesNotHideAnotherResource() {
			var file = WriteStrings(("ab", "second"), ("aaa", "first"));
			int hashOffset = Enumerable.Range(0, file.Length - 4).Single(i => file.Skip(i).Take(4).SequenceEqual(LittleEndian.GetBytes(Hash("ab"))));
			Assert.Equal(Hash("aaa"), LittleEndian.ToUInt32(file, hashOffset + 4));
			// "aaa" (6 bytes) is now "ab" and one more byte, with the hash of "ab"
			int offsetField = FindDataOffsetField(file, "aaa");
			var dataOffset = file.Skip(offsetField).Take(4).ToArray();
			new byte[] { 5, (byte)'a', 0, (byte)'b', 0, 0 }.Concat(dataOffset).ToArray().CopyTo(file, offsetField - 7);
			LittleEndian.GetBytes(Hash("ab")).CopyTo(file, hashOffset + 4);
			// and it's the first one in the table
			var nameOffsets = file.Skip(hashOffset + 8).Take(8).ToArray();
			nameOffsets.Skip(4).Concat(nameOffsets.Take(4)).ToArray().CopyTo(file, hashOffset + 8);

			var resource = Assert.Single(ReadWithDnlib(file));

			Assert.Equal("ab", resource.Key);
			Assert.Equal("second", ((BuiltInResourceData)resource.Value).Data);
		}

		// The CLR skips a header whose version is greater than 1 (it has no reader type) and uses its own reader
		[Fact]
		public void NewerHeaderIsSkipped() {
			var file = WriteStrings(("name", "value"));
			Assert.Equal(1, LittleEndian.ToInt32(file, 4));
			file[4] = 2;
			Assert.Equal("value", ReadWithSystemReader(file)["name"]);

			var set = ResourceReader.Read(CreateModule(), ByteArrayDataReaderFactory.CreateReader(file));

			Assert.Equal(ResourceReaderType.ResourceReader, set.ReaderType);
			Assert.StartsWith("System.Resources.ResourceReader, mscorlib", set.ResourceReaderTypeName, StringComparison.Ordinal);
			Assert.Equal("value", Assert.IsType<BuiltInResourceData>(Assert.Single(set.ResourceElements).ResourceData).Data);
			// A size past the end of the file
			Array.Copy(LittleEndian.GetBytes(file.Length), 0, file, 8, 4);
			Assert.Throws<ResourceReaderException>(() => ReadWithDnlib(file));
		}

		// The CLR's ResourceManager also reads the names in a newer header.
		// Fixed in this commit: the format and the length were part of the data
		[Theory]
		[InlineData(1)]
		[InlineData(2)]
		public void NewerHeaderCanHaveTheDeserializingReader(int headerVersion) {
			var module = CreateModule();
			var factory = new ResourceDataFactory(module);
			var set = ResourceElementSet.CreateForDeserializingResourceReader(new Version(4, 0, 0, 0));
			var data = new byte[] { 0xAB, 0xCD, 0xEF };
			set.Add(new ResourceElement("value", factory.CreateSerialized(data, SerializationFormat.TypeConverterByteArray, factory.CreateUserResourceType(UserTypeName))));
			var stream = new MemoryStream();
			ResourceWriter.Write(factory, stream, set);
			var file = stream.ToArray();
			file[4] = (byte)headerVersion;

			var read = ResourceReader.Read(module, ByteArrayDataReaderFactory.CreateReader(file));

			Assert.Equal(ResourceReaderType.DeserializingResourceReader, read.ReaderType);
			Assert.Equal(set.ResourceReaderTypeName, read.ResourceReaderTypeName);
			Assert.Equal(set.ResourceSetTypeName, read.ResourceSetTypeName);
			var resource = Assert.IsType<BinaryResourceData>(Assert.Single(read.ResourceElements).ResourceData);
			Assert.Equal(SerializationFormat.TypeConverterByteArray, resource.Format);
			Assert.Equal(data, resource.Data);
		}
	}
}
