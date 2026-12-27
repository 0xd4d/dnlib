// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.PE;
using dnlib.W32Resources;
using Xunit;
using dnlib.TestUtils;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// A section of a PE file can be bigger in memory (VirtualSize) than its data in the file (SizeOfRawData):
	/// Windows fills the rest with zeros. C++ compilers store zero-initialized data like that, and the initial
	/// value of a field can be there. The test input has a field with 8 bytes of data in the file
	/// (Fixtures/Sources/Exports.il): the tests make the section's data in the file end in or before those bytes.
	/// </summary>
	public class ZeroFilledSectionDataTests {
		static byte[] ValidImage => Fixtures.Fixtures.Exports.Image;
		static readonly byte[] fieldData = [0xDE, 0xAD, 0xBE, 0xEF, 1, 2, 3, 4];

		const int sectionHeaderSize = 40;
		const int virtualSizeOffset = 8;
		const int sizeOfRawDataOffset = 16;

		static FieldDef GetField(ModuleDefMD module) => module.Find("Exports.Functions", isReflectionName: true)!.FindField("Data")!;

		// The RVA of the field's data, and how far it is from the start of its section
		readonly uint fieldRva;
		readonly uint fieldOffsetInSection;
		// File offset of the header of the field's section, found without dnlib
		readonly int sectionHeaderOffset;

		public ZeroFilledSectionDataTests() {
			using (var module = ModuleDefMD.Load(ValidImage))
				fieldRva = (uint)GetField(module).RVA;
			using var peReader = new PEReader(ImmutableArray.Create(ValidImage));
			var headers = peReader.PEHeaders;
			int sectionIndex = headers.GetContainingSectionIndex((int)fieldRva);
			fieldOffsetInSection = fieldRva - (uint)headers.SectionHeaders[sectionIndex].VirtualAddress;
			sectionHeaderOffset = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader + sectionIndex * sectionHeaderSize;
		}

		// The image with another size of the data of the field's section in the file (and in memory)
		byte[] CreateImage(uint sizeOfRawData, uint? virtualSize = null) {
			var image = (byte[])ValidImage.Clone();
			LittleEndian.GetBytes(sizeOfRawData).CopyTo(image, sectionHeaderOffset + sizeOfRawDataOffset);
			if (virtualSize is not null)
				LittleEndian.GetBytes(virtualSize.Value).CopyTo(image, sectionHeaderOffset + virtualSizeOffset);
			return image;
		}

		[Fact]
		public void DataInTheFileIsRead() {
			using var module = ModuleDefMD.Load(ValidImage);
			Assert.Equal(fieldData, GetField(module).InitialValue);
			Assert.Equal(fieldData, module.ReadDataAt((RVA)fieldRva, 8));
			Assert.Equal(new byte[] { 0xBE, 0xEF, 1 }, module.ReadDataAt((RVA)(fieldRva + 2), 3));
			Assert.Null(module.ReadDataAt((RVA)fieldRva, -1));
		}

		[Fact]
		public void DataThatIsOnlyPartlyInTheFileEndsWithZeros() {
			var image = CreateImage(sizeOfRawData: fieldOffsetInSection + 4);

			using var module = ModuleDefMD.Load(image);
			var expected = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0, 0, 0, 0 };
			Assert.Equal(expected, GetField(module).InitialValue);
			Assert.Equal(expected, module.ReadDataAt((RVA)fieldRva, 8));
		}

		[Fact]
		public void DataThatIsNotInTheFileIsAllZeros() {
			var image = CreateImage(sizeOfRawData: fieldOffsetInSection);

			using var module = ModuleDefMD.Load(image);
			Assert.Equal(new byte[8], GetField(module).InitialValue);
			Assert.Equal(new byte[8], module.ReadDataAt((RVA)fieldRva, 8));
			Assert.Equal(new byte[3], module.ReadDataAt((RVA)(fieldRva + 4), 3));
		}

		// The zeros aren't in the file, so a small file can have a huge section. dnlib doesn't allocate more
		// zeros than 16 MB or the size of the file: C++/CLI code can have big arrays that are all zeros.
		[Fact]
		public void ZeroFilledDataThatIsTooBigIsNotRead() {
			var image = CreateImage(sizeOfRawData: fieldOffsetInSection, virtualSize: 0x10000000);

			using var module = ModuleDefMD.Load(image);
			Assert.Equal(new byte[8], module.ReadDataAt((RVA)fieldRva, 8));
			const int MaxZeros = 16 * 1024 * 1024;
			Assert.True(image.Length < 262144);
			Assert.Equal(new byte[262144], module.ReadDataAt((RVA)fieldRva, 262144));
			Assert.Equal(MaxZeros, module.ReadDataAt((RVA)fieldRva, MaxZeros)?.Length);
			Assert.Null(module.ReadDataAt((RVA)fieldRva, MaxZeros + 1));
			Assert.Null(module.ReadDataAt((RVA)fieldRva, 0x08000000));
		}

		// The CLR uses an RVA that isn't in a section as a file offset, also if it's not in the image
		[Fact]
		public void AnRvaAfterTheImageIsAFileOffset() {
			uint sizeOfImage;
			using (var peReader = new PEReader(ImmutableArray.Create(ValidImage)))
				sizeOfImage = (uint)peReader.PEHeaders.PEHeader!.SizeOfImage;
			var image = new byte[sizeOfImage + 0x100];
			ValidImage.CopyTo(image, 0);
			fieldData.CopyTo(image, (int)sizeOfImage + 0x10);

			using var module = ModuleDefMD.Load(image);
			Assert.Equal(fieldData, module.ReadDataAt((RVA)(sizeOfImage + 0x10), 8));
			Assert.Null(module.ReadDataAt((RVA)(uint)image.Length, 1));
			Assert.Null(module.ReadDataAt((RVA)(uint)(image.Length - 4), 8));
		}

		// Adds a last section with the data. Its size in memory is 0x1000 bytes: the data is followed by zeros.
		static byte[] AddSection(byte[] image, byte[] data, out uint rva) {
			using var peReader = new PEReader(ImmutableArray.Create(image));
			var headers = peReader.PEHeaders;
			int count = headers.SectionHeaders.Length;
			int offset = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader + count * sectionHeaderSize;
			Assert.True(offset + sectionHeaderSize <= headers.PEHeader!.SizeOfHeaders);
			rva = (uint)headers.PEHeader.SizeOfImage;
			var newImage = image.Concat(data).ToArray();
			LittleEndian.GetBytes((ushort)(count + 1)).CopyTo(newImage, headers.CoffHeaderStartOffset + 2);
			LittleEndian.GetBytes(rva + 0x2000).CopyTo(newImage, headers.PEHeaderStartOffset + 56);
			LittleEndian.GetBytes(0x1000U).CopyTo(newImage, offset + virtualSizeOffset);
			LittleEndian.GetBytes(rva).CopyTo(newImage, offset + 12);
			LittleEndian.GetBytes((uint)data.Length).CopyTo(newImage, offset + sizeOfRawDataOffset);
			LittleEndian.GetBytes((uint)image.Length).CopyTo(newImage, offset + 20);
			return newImage;
		}

		// The CLR only checks that a method is in the section's memory if it maps the image (Windows, or .NET on Linux if a
		// section is writable). Here the last bytes, the unused token of a finally handler, aren't in the file.
		[Fact]
		public void AMethodCanEndInTheZerosAfterTheSectionsData() {
			var image = CSharpCompiler.Compile("public static class C { public static void M() { try { M(); } finally { M(); } } }").Image;
			uint rid;
			byte[] data;
			using (var module = ModuleDefMD.Load(image)) {
				var method = module.Find("C", isReflectionName: true)!.FindMethod("M")!;
				rid = method.Rid;
				int start = (int)module.Metadata.PEImage.ToFileOffset(method.RVA);
				data = [.. image.Skip(start).Take((int)method.Body!.MetadataBodySize)];
			}
			// A small section with one handler
			Assert.Equal(new byte[4], data.Skip(data.Length - 4));
			image = AddSection(image, [.. data.Take(data.Length - 4)], out uint rva);
			image = new MetadataPatcher(image).SetCell(Table.Method, rid, "RVA", rva).ToArray();

			using (var module = ModuleDefMD.Load(image)) {
				var body = module.Find("C", isReflectionName: true)!.FindMethod("M")!.Body!;
				Assert.NotEmpty(body.Instructions);
				Assert.True(Assert.Single(body.ExceptionHandlers).IsFinally);
			}
		}

		[Fact]
		public void AResourceCanEndInTheZerosAfterTheSectionsData() {
			var stream = new System.IO.MemoryStream();
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class C { }").Image)) {
				module.Resources.Add(new EmbeddedResource("R", [1]));
				module.Write(stream);
			}
			// The length of the resource (8), and only 3 bytes
			var image = AddSection(stream.ToArray(), [8, 0, 0, 0, 1, 2, 3], out uint rva);
			using (var peReader = new PEReader(ImmutableArray.Create(image))) {
				// The resources directory in the .NET header
				int offset = peReader.PEHeaders.CorHeaderStartOffset + 24;
				LittleEndian.GetBytes(rva).CopyTo(image, offset);
				LittleEndian.GetBytes(12U).CopyTo(image, offset + 4);
			}

			using (var module = ModuleDefMD.Load(image))
				Assert.Equal(new byte[] { 1, 2, 3, 0, 0, 0, 0, 0 }, ((EmbeddedResource)Assert.Single(module.Resources)).CreateReader().ToArray());
		}

		// The same as AddSection(), followed by a section with other bytes. They were read instead of the zeros.
		static byte[] AddSectionBeforeOtherData(byte[] image, byte[] data, bool addOtherData, out uint rva) {
			// The headers of the compiler's files have no space for two sections
			image = AddSection(image, data, out rva);
			return addOtherData ? [.. image, .. Enumerable.Repeat((byte)0xCC, 0x200)] : image;
		}

		// The last fields of the .NET header are usually 0. The file couldn't be read, or the fields had the bytes that follow
		// the section's data in the file.
		[Theory]
		[InlineData(8, false)]
		[InlineData(8, true)]
		[InlineData(32, false)]
		[InlineData(32, true)]
		public void TheDotNetHeaderCanEndInTheZerosAfterTheSectionsData(int missingBytes, bool addOtherData) {
			var image = CSharpCompiler.Compile("public static class C { }").Image;
			int directoryOffset;
			byte[] header;
			using (var peReader = new PEReader(ImmutableArray.Create(image))) {
				var headers = peReader.PEHeaders;
				header = [.. image.Skip(headers.CorHeaderStartOffset).Take(0x48)];
				Assert.Equal(PEMagic.PE32, headers.PEHeader!.Magic);
				directoryOffset = headers.PEHeaderStartOffset + 96 + 14 * 8;
			}
			Assert.All(header.Skip(0x48 - missingBytes), a => Assert.Equal(0, a));
			int headerOffset = image.Length;
			image = AddSectionBeforeOtherData(image, [.. header.Take(0x48 - missingBytes)], addOtherData, out uint rva);
			LittleEndian.GetBytes(rva).CopyTo(image, directoryOffset);

			using var module = ModuleDefMD.Load(image);
			Assert.NotNull(module.Find("C", isReflectionName: true));
			var cor20Header = module.Metadata.ImageCor20Header;
			Assert.Equal((uint)headerOffset, (uint)cor20Header.StartOffset);
			foreach (var directory in new[] { cor20Header.VTableFixups, cor20Header.ExportAddressTableJumps, cor20Header.ManagedNativeHeader }) {
				Assert.Equal(0U, (uint)directory.VirtualAddress);
				Assert.Equal(0U, directory.Size);
			}
		}

		// The last debug directory entry often has no data ("reproducible build"): its last 12 bytes are 0
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void TheDebugDirectoryCanEndInTheZerosAfterTheSectionsData(bool addOtherData) {
			var image = CSharpCompiler.Compile("public static class C { }").Image;
			var entries = new byte[2 * 0x1C];
			LittleEndian.GetBytes(13U).CopyTo(entries, 12);
			LittleEndian.GetBytes(0x10U).CopyTo(entries, 16);
			LittleEndian.GetBytes(16U).CopyTo(entries, 0x1C + 12);
			int directoryOffset;
			using (var peReader = new PEReader(ImmutableArray.Create(image)))
				directoryOffset = peReader.PEHeaders.PEHeaderStartOffset + 96 + 6 * 8;
			image = AddSectionBeforeOtherData(image, [.. entries.Take(entries.Length - 12)], addOtherData, out uint rva);
			LittleEndian.GetBytes(rva).CopyTo(image, directoryOffset);
			LittleEndian.GetBytes((uint)entries.Length).CopyTo(image, directoryOffset + 4);

			using var peImage = new PEImage(image);
			Assert.Equal(new[] { 13U, 16U }, peImage.ImageDebugDirectories.Select(a => (uint)a.Type));
			Assert.Equal(new[] { 0x10U, 0U }, peImage.ImageDebugDirectories.Select(a => a.SizeOfData));
			Assert.Equal(0U, (uint)peImage.ImageDebugDirectories[1].PointerToRawData);
		}

		// A Win32 resource (type 10, name 1, language 0): the end of its data and the last fields of its data entry
		static byte[] CreateWin32ResourceSection(uint rva, uint dataSize, int entries) {
			var stream = new System.IO.MemoryStream();
			void Write(params uint[] values) {
				foreach (var value in values)
					stream.Write(LittleEndian.GetBytes(value), 0, 4);
			}
			uint tables = 3 * 16 + 2 * 8 + (uint)entries * 8;
			// Directories: a header with the number of ids (in the high 16 bits), then the id and the offset
			Write(0, 0, 0, 1U << 16, 10, 24 | 0x80000000);
			Write(0, 0, 0, 1U << 16, 1, 48 | 0x80000000);
			Write(0, 0, 0, (uint)entries << 16);
			for (int i = 0; i < entries; i++)
				Write((uint)i, tables);
			// The data is after the data entry
			Write(rva + tables + 16, dataSize, 0, 0);
			return stream.ToArray();
		}

		static byte[] CreateImageWithWin32Resource(byte[] section, Func<uint, byte[]> createSection, bool addOtherData) {
			var image = CSharpCompiler.Compile("public static class C { }").Image;
			int directoryOffset;
			using (var peReader = new PEReader(ImmutableArray.Create(image)))
				directoryOffset = peReader.PEHeaders.PEHeaderStartOffset + 96 + 2 * 8;
			// The RVA of the section doesn't depend on its data
			AddSection(image, section, out uint rva);
			image = AddSectionBeforeOtherData(image, createSection(rva), addOtherData, out _);
			LittleEndian.GetBytes(rva).CopyTo(image, directoryOffset);
			LittleEndian.GetBytes(0x100U).CopyTo(image, directoryOffset + 4);
			return image;
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void AWin32ResourceCanEndInTheZerosAfterTheSectionsData(bool addOtherData) {
			var image = CreateImageWithWin32Resource(new byte[1], rva => [.. CreateWin32ResourceSection(rva, 8, 1), 1, 2, 3], addOtherData);

			using var peImage = new PEImage(image);
			var data = peImage.Win32Resources!.Root!.Directories.Single().Directories.Single().Data.Single();
			Assert.Equal(new byte[] { 1, 2, 3, 0, 0, 0, 0, 0 }, data.CreateReader().ToArray());
		}

		// The limit is only for the data that the resources keep: the same data can be read any number of times
		[Fact]
		public void CreateReaderAlwaysReadsTheZerosAfterTheSectionsData() {
			const uint DataSize = 0xF00;
			var image = AddSection(CSharpCompiler.Compile("public static class C { }").Image, [1, 2, 3], out uint rva);
			using var peImage = new PEImage(image);
			using var resources = new Win32ResourcesPE(peImage);
			for (uint i = 0; i <= 16 * 1024 * 1024 / DataSize + 1; i++)
				Assert.Equal(DataSize, resources.CreateReader((RVA)rva, DataSize).Length);
		}

		// Many entries can have the same data that ends in the zeros: at most 16 MB are allocated
		[Fact]
		public void TheTotalSizeOfWin32ResourcesThatEndInTheZerosIsLimited() {
			const int Entries = 10000, DataSize = 0x1000;
			// All data: up to the end of the zeros
			static byte[] Create(uint rva) {
				var section = CreateWin32ResourceSection(rva, DataSize, Entries);
				var data = new byte[0x20000];
				section.CopyTo(data, 0);
				LittleEndian.GetBytes(rva + (uint)data.Length - 0x800).CopyTo(data, section.Length - 16);
				return data;
			}
			var image = CreateImageWithWin32Resource(new byte[1], Create, addOtherData: false);
			using (var peReader = new PEReader(ImmutableArray.Create(image))) {
				var headers = peReader.PEHeaders;
				int offset = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader + (headers.SectionHeaders.Length - 1) * sectionHeaderSize;
				LittleEndian.GetBytes(0x21000U).CopyTo(image, offset + virtualSizeOffset);
				LittleEndian.GetBytes((uint)headers.PEHeader!.SizeOfImage + 0x30000).CopyTo(image, headers.PEHeaderStartOffset + 56);
			}

			using (var peImage = new PEImage(image)) {
				var data = peImage.Win32Resources!.Root!.Directories.Single().Directories.Single().Data;
				Assert.Equal(Entries, data.Count);
				Assert.Equal(16 * 1024 * 1024 / DataSize, data.Count(a => a.CreateReader().Length == DataSize));
			}
		}

		// The last bytes of the metadata aren't in the file: .NET Framework 4.8.1 reads all of it if the file is loaded from a
		// path. A stream that ended after the file was ignored or cut.
		[Fact]
		public void TheMetadataCanEndInTheZerosAfterTheSectionsData() {
			var image = CSharpCompiler.Compile("public static class C { public static string M() => \"UserString\"; }").Image;
			var block = new MetadataBlock(image);
			// The last stream ends with the user string, its flag byte (0) and more zeros
			var userStrings = block.GetStream("#US");
			block.RemoveStream("#US");
			block.Streams.Add(userStrings);
			userStrings.Data = [.. userStrings.Data, .. new byte[8]];
			var metadata = block.CreateMetadata();
			int length = metadata.Length;
			while (metadata[length - 1] == 0)
				length--;
			Assert.True(metadata.Length - length > 8);
			image = AddSection(image, [.. metadata.Take(length)], out uint rva);
			using (var peReader = new PEReader(ImmutableArray.Create(image))) {
				// The metadata directory in the .NET header
				int offset = peReader.PEHeaders.CorHeaderStartOffset + 8;
				LittleEndian.GetBytes(rva).CopyTo(image, offset);
				LittleEndian.GetBytes((uint)metadata.Length).CopyTo(image, offset + 4);
			}

			using var module = ModuleDefMD.Load(image);
			Assert.Equal("UserString", module.Find("C", isReflectionName: true)!.FindMethod("M")!.Body!.Instructions[0].Operand);
			Assert.Equal((uint)userStrings.Data.Length, module.USStream.StreamLength);
		}

		// Mono reads the bytes that are in the file after the section's data, not zeros. The user string was empty.
		[Theory]
		[InlineData(CLRRuntimeReaderKind.CLR, "", 0U)]
		[InlineData(CLRRuntimeReaderKind.Mono, "UserString", 0xCCCCCCCCU)]
		public void TheHeaderAndTheMetadataCanEndAfterTheSectionsDataIfTheFileIsReadLikeMono(CLRRuntimeReaderKind runtime, string expected, uint expectedSize) {
			var image = CSharpCompiler.Compile("public static class C { public static string M() => \"UserString\"; }").Image;
			var block = new MetadataBlock(image);
			var userStrings = block.GetStream("#US");
			block.RemoveStream("#US");
			block.Streams.Add(userStrings);
			var metadata = block.CreateMetadata();
			int directoryOffset, metadataDirectoryOffset;
			byte[] header;
			using (var peReader = new PEReader(ImmutableArray.Create(image))) {
				var headers = peReader.PEHeaders;
				header = [.. image.Skip(headers.CorHeaderStartOffset).Take(0x48)];
				Assert.Equal(PEMagic.PE32, headers.PEHeader!.Magic);
				directoryOffset = headers.PEHeaderStartOffset + 96 + 14 * 8;
				metadataDirectoryOffset = headers.CorHeaderStartOffset + 8;
			}
			// It's the last stream: a zero byte, the length of the string, the string. The section's data ends before the length.
			int stringOffset = metadata.Length - userStrings.Data.Length + 2;
			Assert.Equal((byte)'U', metadata[stringOffset]);
			var withMetadata = AddSection(image, metadata, out uint rva);
			using (var peReader = new PEReader(ImmutableArray.Create(withMetadata))) {
				var headers = peReader.PEHeaders;
				int sectionHeader = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader + (headers.SectionHeaders.Length - 1) * sectionHeaderSize;
				LittleEndian.GetBytes(stringOffset - 1).CopyTo(withMetadata, sectionHeader + sizeOfRawDataOffset);
			}
			LittleEndian.GetBytes(rva).CopyTo(withMetadata, metadataDirectoryOffset);
			LittleEndian.GetBytes((uint)metadata.Length).CopyTo(withMetadata, metadataDirectoryOffset + 4);
			using (var module = ModuleDefMD.Load(withMetadata, new ModuleCreationOptions(runtime)))
				Assert.Equal(expected, module.Find("C", isReflectionName: true)!.FindMethod("M")!.Body!.Instructions[0].Operand);

			var withHeader = AddSectionBeforeOtherData(image, [.. header.Take(0x40)], addOtherData: true, out rva);
			LittleEndian.GetBytes(rva).CopyTo(withHeader, directoryOffset);
			using (var module = ModuleDefMD.Load(withHeader, new ModuleCreationOptions(runtime)))
				Assert.Equal(expectedSize, module.Metadata.ImageCor20Header.ManagedNativeHeader.Size);
		}

		// Data that ends in the next section: the first section's data, the zeros after it and the data of the next
		// section, like in memory
		[Fact]
		public void DataThatEndsInTheNextSectionIsReadLikeInMemory() {
			uint sectionRva, nextRva, dataSize;
			byte[] expected;
			using (var peReader = new PEReader(ImmutableArray.Create(ValidImage))) {
				var sections = peReader.PEHeaders.SectionHeaders;
				var (section, next) = (sections[0], sections[1]);
				(sectionRva, nextRva, dataSize) = ((uint)section.VirtualAddress, (uint)next.VirtualAddress, (uint)section.SizeOfRawData);
				Assert.True(sectionRva + dataSize < nextRva);
				expected = new byte[nextRva + 8 - (sectionRva + dataSize - 8)];
				Array.Copy(ValidImage, section.PointerToRawData + section.SizeOfRawData - 8, expected, 0, 8);
				Array.Copy(ValidImage, next.PointerToRawData, expected, expected.Length - 8, 8);
			}

			using var module = ModuleDefMD.Load(ValidImage);
			Assert.Equal(expected, module.ReadDataAt((RVA)(sectionRva + dataSize - 8), expected.Length));
			// It starts in the zeros
			Assert.Equal(expected.Skip(expected.Length - 16), module.ReadDataAt((RVA)(nextRva - 8), 16));
			Assert.Null(module.ReadDataAt((RVA)nextRva, 0x7FFFFFF0));
		}

		// The last section has more data in the file than in memory (only Mono loads it). The new sections of a written file were at the
		// address of that data, so a field had data of a new section.
		[Fact]
		public void NewSectionsAreAfterAllDataOfTheLastSection() {
			const uint fieldOffset = 0x2010;
			byte[] expected = [1, 2, 3, 4, 5, 6, 7, 8, 9];
			static FieldDef GetFieldWithData(ModuleDefMD module) => module.GetTypes().SelectMany(a => a.Fields).Single(a => a.HasFieldRVA);
			var data = Enumerable.Repeat((byte)0xCC, 0x5000).ToArray();
			expected.CopyTo(data, (int)fieldOffset);
			var image = CSharpCompiler.Compile("public static class C { public static readonly byte[] Data = { 1, 2, 3, 4, 5, 6, 7, 8, 9 }; }").Image;
			image = AddSection(image, data, out uint rva);
			using (var peReader = new PEReader(ImmutableArray.Create(image)))
				Assert.True(peReader.PEHeaders.PEHeader!.SectionAlignment <= 0x2000);
			using (var module = ModuleDefMD.Load(image)) {
				Assert.Equal(expected, GetFieldWithData(module).InitialValue);
				var table = module.TablesStream.FieldRVATable;
				Assert.Equal(1U, table.Rows);
				LittleEndian.GetBytes(rva + fieldOffset).CopyTo(image, (long)table.StartOffset);
			}

			var stream = new MemoryStream();
			using (var module = ModuleDefMD.Load(image)) {
				Assert.Equal(rva + fieldOffset, (uint)GetFieldWithData(module).RVA);
				Assert.Equal(expected, GetFieldWithData(module).InitialValue);
				module.NativeWrite(stream, new NativeModuleWriterOptions(module, optimizeImageSize: false));
			}
			using (var module = ModuleDefMD.Load(stream.ToArray())) {
				Assert.Equal(expected, GetFieldWithData(module).InitialValue);
				var sections = module.Metadata.PEImage.ImageSectionHeaders;
				var section = sections.Single(a => (uint)a.VirtualAddress == rva);
				var newSections = sections.SkipWhile(a => a != section).Skip(1).ToArray();
				Assert.NotEmpty(newSections);
				Assert.All(newSections, a => Assert.True((uint)a.VirtualAddress >= rva + data.Length));
			}
		}

		// Adds a section header (the caller knows that there's space for it)
		static void AddSectionHeader(byte[] image, uint virtualSize, uint rva, uint sizeOfRawData, uint pointerToRawData, uint sizeOfImage) {
			using var peReader = new PEReader(ImmutableArray.Create(image));
			var headers = peReader.PEHeaders;
			int count = headers.SectionHeaders.Length;
			int offset = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader + count * sectionHeaderSize;
			Assert.True(offset + sectionHeaderSize <= headers.PEHeader!.SizeOfHeaders);
			LittleEndian.GetBytes((ushort)(count + 1)).CopyTo(image, headers.CoffHeaderStartOffset + 2);
			LittleEndian.GetBytes(sizeOfImage).CopyTo(image, headers.PEHeaderStartOffset + 56);
			LittleEndian.GetBytes(virtualSize).CopyTo(image, offset + virtualSizeOffset);
			LittleEndian.GetBytes(rva).CopyTo(image, offset + 12);
			LittleEndian.GetBytes(sizeOfRawData).CopyTo(image, offset + sizeOfRawDataOffset);
			LittleEndian.GetBytes(pointerToRawData).CopyTo(image, offset + 20);
		}

		// The bytes of a method up to where its section's data in the file ends, the rest is zeros: the code of a tiny and a fat
		// method, the end of a fat header, the header of an exception handler section, and the token of a handler (a small
		// section, a fat section, and a fat section after code that needs no padding)
		[Theory]
		[InlineData("0E 2A", 3, 0)]
		[InlineData("13 30 08 00 03 00 00 00 00 00 00 00 2A", 3, 0)]
		[InlineData("13 30 08 00 03", 3, 0)]
		[InlineData("1B 30 08 00 05 00 00 00 00 00 00 00 00 00 00 00 2A 00 00 00 01", 5, 0)]
		[InlineData("1B 30 08 00 05 00 00 00 00 00 00 00 00 00 00 00 2A 00 00 00 01 10 00 00 02 00 00 00 01 01 00 01", 5, 1)]
		[InlineData("1B 30 08 00 05 00 00 00 00 00 00 00 00 00 00 00 2A 00 00 00 41 1C 00 00 02 00 00 00 00 00 00 00 01 00 00 00 01 00 00 00 01", 5, 1)]
		[InlineData("1B 30 08 00 04 00 00 00 00 00 00 00 00 00 00 2A 41 18 00 00 02 00 00 00 00 00 00 00 01 00 00 00 01 00 00 00 01", 4, 1)]
		public void EveryPartOfAMethodCanBeInTheZeros(string bytes, int instructions, int exceptionHandlers) {
			var data = bytes.Split(' ').Select(a => Convert.ToByte(a, 16)).ToArray();
			var image = AddSection(CSharpCompiler.Compile("public static class C { public static void M() { } }").Image, data, out uint rva);
			image = new MetadataPatcher(image).SetCell(Table.Method, 1, "RVA", rva).ToArray();

			using var module = ModuleDefMD.Load(image);
			var body = ((MethodDef)module.ResolveToken(0x06000001)!).Body!;
			Assert.Equal(instructions, body.Instructions.Count);
			Assert.Equal(exceptionHandlers, body.ExceptionHandlers.Count);
		}

		// The file offset of the method is less than its RVA mod 4
		[Fact]
		public void AnInvalidMethodAtTheStartOfTheFileIsEmpty() {
			var image = CSharpCompiler.Compile("public static class C { public static void M() { } }").Image;
			// The third byte of the DOS header isn't a method header
			Assert.Equal(0, image[2] & 7);
			AddSectionHeader(image, virtualSize: 0x200, rva: 0x00100003, sizeOfRawData: 0x100, pointerToRawData: 2, sizeOfImage: 0x00200000);
			image = new MetadataPatcher(image).SetCell(Table.Method, 1, "RVA", 0x00100003).ToArray();

			using var module = ModuleDefMD.Load(image);
			Assert.Empty(((MethodDef)module.ResolveToken(0x06000001)!).Body!.Instructions);
		}

		// The RVA of the resource's data is past 4 GB: it isn't wrapped to a small RVA (other data)
		[Fact]
		public void AResourceAfterTheEndOfTheAddressSpaceIsNotRead() {
			var stream = new System.IO.MemoryStream();
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class C { }").Image)) {
				module.Resources.Add(new EmbeddedResource("R", [1]));
				module.Write(stream);
			}
			var image = stream.ToArray();
			uint dataOffset = (uint)image.Length;
			image = [.. image, .. new byte[0x100]];
			LittleEndian.GetBytes(0x180U).CopyTo(image, (int)dataOffset + 0x20);
			AddSectionHeader(image, virtualSize: 0x1000, rva: 0xFFFFFFF0, sizeOfRawData: 0x100, pointerToRawData: dataOffset, sizeOfImage: 0xFFFFFFFF);
			using (var module = ModuleDefMD.Load(image)) {
				// The resources directory in the .NET header
				int offset = (int)module.Metadata.ImageCor20Header.StartOffset + 24;
				LittleEndian.GetBytes(0xFFFFFFF0U).CopyTo(image, offset);
				LittleEndian.GetBytes(0x10000U).CopyTo(image, offset + 4);
			}
			image = new MetadataPatcher(image).SetCell(Table.ManifestResource, 1, "Offset", 0x20).ToArray();

			using (var module = ModuleDefMD.Load(image))
				Assert.Equal(0U, ((EmbeddedResource)Assert.Single(module.Resources)).Length);
		}

		// Many fields of a small file can have the same 16 MB of zeros as their value. The values are cached, so the total
		// size is limited (ReadDataAt() doesn't cache, it can be called any number of times).
		[Fact]
		public void TheTotalSizeOfZeroFilledValuesIsLimited() {
			var image = CreateImage(sizeOfRawData: fieldOffsetInSection, virtualSize: 0x10000000);
			const int MaxZeros = 16 * 1024 * 1024;

			using var module = ModuleDefMD.Load(image);
			for (int i = 0; i < 16; i++)
				Assert.NotNull(module.ReadDataAtOnce((RVA)fieldRva, MaxZeros));
			Assert.Null(module.ReadDataAtOnce((RVA)fieldRva, MaxZeros));
			Assert.Null(module.ReadDataAtOnce((RVA)fieldRva, image.Length + 1));
			// Never more than the file: always allowed
			Assert.Equal(new byte[8], module.ReadDataAtOnce((RVA)fieldRva, 8));
			Assert.NotNull(module.ReadDataAt((RVA)fieldRva, MaxZeros));
		}

		// Only values that were read are included in the total size
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ValuesThatCannotBeReadAreNotIncludedInTheTotalSize(bool endsInAnotherSection) {
			const int MaxZeros = 16 * 1024 * 1024;
			var image = CSharpCompiler.Compile("public class C { }").Image;
			// The section's data ends after the end of the file
			uint sizeOfRawData = (uint)image.Length + 0x1000;
			AddSectionHeader(image, virtualSize: endsInAnotherSection ? sizeOfRawData : 0x08000000, rva: 0x01000000, sizeOfRawData, pointerToRawData: 0x200, sizeOfImage: 0x10000000);
			uint zerosRva;
			using (var module = ModuleDefMD.Load(image))
				zerosRva = (uint)module.Metadata.PEImage.ImageSectionHeaders[0].VirtualAddress + 0x200;

			using (var module = ModuleDefMD.Load(image)) {
				for (int i = 0; i < 20; i++)
					Assert.Null(module.ReadDataAtOnce((RVA)0x01000000, MaxZeros));
				if (!endsInAnotherSection)
					zerosRva = 0x01000000 + sizeOfRawData;
				Assert.Equal(MaxZeros - 0x10000, module.ReadDataAtOnce((RVA)zerosRva, MaxZeros - 0x10000)?.Length);
			}
		}

		// The resource is empty, it doesn't end with the bytes that are after the section's data in the file
		[Fact]
		public void AResourceIsEmptyIfTheTotalSizeOfZerosIsTooBig() {
			const uint resourceLength = 0x00100000;
			var stream = new System.IO.MemoryStream();
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class C { }").Image)) {
				module.Resources.Add(new EmbeddedResource("R", [1]));
				module.Write(stream);
			}
			var image = stream.ToArray();
			uint dataOffset = (uint)image.Length;
			// The section has 0x100 bytes of data, the bytes after it aren't in a section
			image = [.. image, .. LittleEndian.GetBytes(resourceLength), .. new byte[0xFC], .. Enumerable.Repeat((byte)0xCC, 0x1000)];
			AddSectionHeader(image, virtualSize: 0x04000000, rva: 0x01000000, sizeOfRawData: 0x100, pointerToRawData: dataOffset, sizeOfImage: 0x08000000);
			using (var module = ModuleDefMD.Load(image)) {
				int offset = (int)module.Metadata.ImageCor20Header.StartOffset + 24;
				LittleEndian.GetBytes(0x01000000U).CopyTo(image, offset);
				LittleEndian.GetBytes(resourceLength + 4).CopyTo(image, offset + 4);
			}
			image = new MetadataPatcher(image).SetCell(Table.ManifestResource, 1, "Offset", 0).ToArray();

			using (var module = ModuleDefMD.Load(image))
				Assert.Equal(resourceLength, ((EmbeddedResource)Assert.Single(module.Resources)).Length);
			using (var module = ModuleDefMD.Load(image)) {
				for (int i = 0; i < 16; i++)
					Assert.NotNull(module.ReadDataAtOnce((RVA)0x01001000, 16 * 1024 * 1024));
				Assert.Equal(0U, ((EmbeddedResource)Assert.Single(module.Resources)).Length);
			}
		}

		// Data that ends in another section, but the other sections are at the same address: their data was copied once
		// per section (up to 65535 times)
		[Fact]
		public void DataInSectionsThatOverlapIsNotRead() {
			var image = CSharpCompiler.Compile("public class C { }").Image;
			uint length = (uint)image.Length;
			image = [.. image, .. Enumerable.Repeat((byte)1, 0x2000)];
			AddSectionHeader(image, virtualSize: 0x2000, rva: 0x01000000, sizeOfRawData: 0x2000, pointerToRawData: length, sizeOfImage: 0x02000000);
			using (var module = ModuleDefMD.Load(image))
				Assert.Equal(image.Skip((int)length).Concat(new byte[0x80]), module.ReadDataAt((RVA)0x01000000, 0x2080));

			// There's no space for another header: replace the header before it (not needed to load the file)
			using (var peReader = new PEReader(ImmutableArray.Create(image))) {
				var headers = peReader.PEHeaders;
				Assert.True(headers.SectionHeaders.Length > 2);
				int offset = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader + (headers.SectionHeaders.Length - 1) * sectionHeaderSize;
				Array.Copy(image, offset, image, offset - sectionHeaderSize, sectionHeaderSize);
			}
			using (var module = ModuleDefMD.Load(image))
				Assert.Null(module.ReadDataAt((RVA)0x01000000, 0x2080));
		}

		// No bytes are in every section, also if the section's aligned size is 0 (0xFFFFFFFF wraps around)
		[Theory]
		[InlineData(0x2000U)]
		[InlineData(0xFFFFFFFFU)]
		public void NoBytesCanBeReadAnywhereInASection(uint virtualSize) {
			var image = CSharpCompiler.Compile("public class C { }").Image;
			uint length = (uint)image.Length;
			image = [.. image, .. new byte[0x2000]];
			AddSectionHeader(image, virtualSize, rva: 0x01000000, sizeOfRawData: 0x2000, pointerToRawData: length, sizeOfImage: 0x02000000);
			using var module = ModuleDefMD.Load(image);
			foreach (uint offset in new uint[] { 0, 1, 0x1FFF })
				Assert.Empty(module.ReadDataAt((RVA)(0x01000000 + offset), 0)!);
		}

		// Found by mutation testing: zeros that are far after the section's data in the file (further than the size of
		// the file) are read: only the number of zeros that are read is limited
		[Fact]
		public void ZerosFarAfterTheDataInTheFileAreRead() {
			var image = CreateImage(sizeOfRawData: fieldOffsetInSection, virtualSize: 0x10000000);

			using var module = ModuleDefMD.Load(image);
			Assert.Equal(new byte[8], module.ReadDataAt((RVA)(fieldRva + (uint)image.Length), 8));
			Assert.Equal(new byte[8], module.ReadDataAt((RVA)(fieldRva + 0x08000000), 8));
		}

		// Found by mutation testing: all the data of the first section in the file and some of the zeros after it.
		// The section has more data than there is in the file before it.
		[Fact]
		public void AllDataOfASectionAndTheZerosAfterItAreRead() {
			using var peReader = new PEReader(ImmutableArray.Create(ValidImage));
			var section = peReader.PEHeaders.SectionHeaders[0];
			Assert.True(section.SizeOfRawData > section.PointerToRawData);
			Assert.True(section.SizeOfRawData + 8 <= peReader.PEHeaders.PEHeader!.SectionAlignment);
			var expected = new byte[section.SizeOfRawData + 8];
			Array.Copy(ValidImage, section.PointerToRawData, expected, 0, section.SizeOfRawData);

			using var module = ModuleDefMD.Load(ValidImage);
			Assert.Equal(expected, module.ReadDataAt((RVA)section.VirtualAddress, expected.Length));
		}

		// Found by mutation testing: the section's data in the file ends after the end of the file (the file was
		// truncated, or SizeOfRawData is wrong). Data that should be in the file isn't read, but the zeros after
		// the section's data are.
		[Fact]
		public void ZerosAfterSectionDataThatEndsAfterTheEndOfTheFileAreRead() {
			uint sectionRva = fieldRva - fieldOffsetInSection;
			uint sizeOfRawData = (uint)ValidImage.Length + 0x200;
			var image = CreateImage(sizeOfRawData, virtualSize: sizeOfRawData + 0x200);

			using var module = ModuleDefMD.Load(image);
			Assert.Equal(fieldData, module.ReadDataAt((RVA)fieldRva, 8));
			Assert.Equal(new byte[8], module.ReadDataAt((RVA)(sectionRva + sizeOfRawData), 8));
			Assert.Null(module.ReadDataAt((RVA)(sectionRva + sizeOfRawData - 4), 8));
		}
	}
}
