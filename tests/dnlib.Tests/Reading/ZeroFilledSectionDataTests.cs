// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection.PortableExecutable;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.PE;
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
		static readonly byte[] fieldData = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 1, 2, 3, 4 };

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
			using (var peReader = new PEReader(ImmutableArray.Create(ValidImage))) {
				var headers = peReader.PEHeaders;
				int sectionIndex = headers.GetContainingSectionIndex((int)fieldRva);
				fieldOffsetInSection = fieldRva - (uint)headers.SectionHeaders[sectionIndex].VirtualAddress;
				sectionHeaderOffset = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader + sectionIndex * sectionHeaderSize;
			}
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
			using (var module = ModuleDefMD.Load(ValidImage)) {
				Assert.Equal(fieldData, GetField(module).InitialValue);
				Assert.Equal(fieldData, module.ReadDataAt((RVA)fieldRva, 8));
				Assert.Equal(new byte[] { 0xBE, 0xEF, 1 }, module.ReadDataAt((RVA)(fieldRva + 2), 3));
				Assert.Null(module.ReadDataAt((RVA)fieldRva, -1));
			}
		}

		[Fact]
		public void DataThatIsOnlyPartlyInTheFileEndsWithZeros() {
			var image = CreateImage(sizeOfRawData: fieldOffsetInSection + 4);

			using (var module = ModuleDefMD.Load(image)) {
				var expected = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0, 0, 0, 0 };
				Assert.Equal(expected, GetField(module).InitialValue);
				Assert.Equal(expected, module.ReadDataAt((RVA)fieldRva, 8));
			}
		}

		[Fact]
		public void DataThatIsNotInTheFileIsAllZeros() {
			var image = CreateImage(sizeOfRawData: fieldOffsetInSection);

			using (var module = ModuleDefMD.Load(image)) {
				Assert.Equal(new byte[8], GetField(module).InitialValue);
				Assert.Equal(new byte[8], module.ReadDataAt((RVA)fieldRva, 8));
				Assert.Equal(new byte[3], module.ReadDataAt((RVA)(fieldRva + 4), 3));
			}
		}

		// The zeros aren't in the file, so a small file can have a huge section. dnlib doesn't allocate more
		// zeros than 16 MB or the size of the file: C++/CLI code can have big arrays that are all zeros.
		[Fact]
		public void ZeroFilledDataThatIsTooBigIsNotRead() {
			var image = CreateImage(sizeOfRawData: fieldOffsetInSection, virtualSize: 0x10000000);

			using (var module = ModuleDefMD.Load(image)) {
				Assert.Equal(new byte[8], module.ReadDataAt((RVA)fieldRva, 8));
				const int MaxZeros = 16 * 1024 * 1024;
				Assert.True(image.Length < 262144);
				Assert.Equal(new byte[262144], module.ReadDataAt((RVA)fieldRva, 262144));
				Assert.Equal(MaxZeros, module.ReadDataAt((RVA)fieldRva, MaxZeros)?.Length);
				Assert.Null(module.ReadDataAt((RVA)fieldRva, MaxZeros + 1));
				Assert.Null(module.ReadDataAt((RVA)fieldRva, 0x08000000));
			}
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

			using (var module = ModuleDefMD.Load(image)) {
				Assert.Equal(fieldData, module.ReadDataAt((RVA)(sizeOfImage + 0x10), 8));
				Assert.Null(module.ReadDataAt((RVA)(uint)image.Length, 1));
				Assert.Null(module.ReadDataAt((RVA)(uint)(image.Length - 4), 8));
			}
		}

		// Adds a last section with the data. Its size in memory is 0x1000 bytes: the data is followed by zeros.
		static byte[] AddSection(byte[] image, byte[] data, out uint rva) {
			using (var peReader = new PEReader(ImmutableArray.Create(image))) {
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
				data = image.Skip(start).Take((int)method.Body!.MetadataBodySize).ToArray();
			}
			// A small section with one handler
			Assert.Equal(new byte[4], data.Skip(data.Length - 4));
			image = AddSection(image, data.Take(data.Length - 4).ToArray(), out uint rva);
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
				module.Resources.Add(new EmbeddedResource("R", new byte[] { 1 }));
				module.Write(stream);
			}
			// The length of the resource (8), and only 3 bytes
			var image = AddSection(stream.ToArray(), new byte[] { 8, 0, 0, 0, 1, 2, 3 }, out uint rva);
			using (var peReader = new PEReader(ImmutableArray.Create(image))) {
				// The resources directory in the .NET header
				int offset = peReader.PEHeaders.CorHeaderStartOffset + 24;
				LittleEndian.GetBytes(rva).CopyTo(image, offset);
				LittleEndian.GetBytes(12U).CopyTo(image, offset + 4);
			}

			using (var module = ModuleDefMD.Load(image))
				Assert.Equal(new byte[] { 1, 2, 3, 0, 0, 0, 0, 0 }, ((EmbeddedResource)Assert.Single(module.Resources)).CreateReader().ToArray());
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
			userStrings.Data = userStrings.Data.Concat(new byte[8]).ToArray();
			var metadata = block.CreateMetadata();
			int length = metadata.Length;
			while (metadata[length - 1] == 0)
				length--;
			Assert.True(metadata.Length - length > 8);
			image = AddSection(image, metadata.Take(length).ToArray(), out uint rva);
			using (var peReader = new PEReader(ImmutableArray.Create(image))) {
				// The metadata directory in the .NET header
				int offset = peReader.PEHeaders.CorHeaderStartOffset + 8;
				LittleEndian.GetBytes(rva).CopyTo(image, offset);
				LittleEndian.GetBytes((uint)metadata.Length).CopyTo(image, offset + 4);
			}

			using (var module = ModuleDefMD.Load(image)) {
				Assert.Equal("UserString", module.Find("C", isReflectionName: true)!.FindMethod("M")!.Body!.Instructions[0].Operand);
				Assert.Equal((uint)userStrings.Data.Length, module.USStream.StreamLength);
			}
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

			using (var module = ModuleDefMD.Load(ValidImage)) {
				Assert.Equal(expected, module.ReadDataAt((RVA)(sectionRva + dataSize - 8), expected.Length));
				// It starts in the zeros
				Assert.Equal(expected.Skip(expected.Length - 16), module.ReadDataAt((RVA)(nextRva - 8), 16));
				Assert.Null(module.ReadDataAt((RVA)nextRva, 0x7FFFFFF0));
			}
		}

		// Found by mutation testing: zeros that are far after the section's data in the file (further than the size of
		// the file) are read: only the number of zeros that are read is limited
		[Fact]
		public void ZerosFarAfterTheDataInTheFileAreRead() {
			var image = CreateImage(sizeOfRawData: fieldOffsetInSection, virtualSize: 0x10000000);

			using (var module = ModuleDefMD.Load(image)) {
				Assert.Equal(new byte[8], module.ReadDataAt((RVA)(fieldRva + (uint)image.Length), 8));
				Assert.Equal(new byte[8], module.ReadDataAt((RVA)(fieldRva + 0x08000000), 8));
			}
		}

		// Found by mutation testing: all the data of the first section in the file and some of the zeros after it.
		// The section has more data than there is in the file before it.
		[Fact]
		public void AllDataOfASectionAndTheZerosAfterItAreRead() {
			using (var peReader = new PEReader(ImmutableArray.Create(ValidImage))) {
				var section = peReader.PEHeaders.SectionHeaders[0];
				Assert.True(section.SizeOfRawData > section.PointerToRawData);
				Assert.True(section.SizeOfRawData + 8 <= peReader.PEHeaders.PEHeader!.SectionAlignment);
				var expected = new byte[section.SizeOfRawData + 8];
				Array.Copy(ValidImage, section.PointerToRawData, expected, 0, section.SizeOfRawData);

				using (var module = ModuleDefMD.Load(ValidImage))
					Assert.Equal(expected, module.ReadDataAt((RVA)section.VirtualAddress, expected.Length));
			}
		}

		// Found by mutation testing: the section's data in the file ends after the end of the file (the file was
		// truncated, or SizeOfRawData is wrong). Data that should be in the file isn't read, but the zeros after
		// the section's data are.
		[Fact]
		public void ZerosAfterSectionDataThatEndsAfterTheEndOfTheFileAreRead() {
			uint sectionRva = fieldRva - fieldOffsetInSection;
			uint sizeOfRawData = (uint)ValidImage.Length + 0x200;
			var image = CreateImage(sizeOfRawData, virtualSize: sizeOfRawData + 0x200);

			using (var module = ModuleDefMD.Load(image)) {
				Assert.Equal(fieldData, module.ReadDataAt((RVA)fieldRva, 8));
				Assert.Equal(new byte[8], module.ReadDataAt((RVA)(sectionRva + sizeOfRawData), 8));
				Assert.Null(module.ReadDataAt((RVA)(sectionRva + sizeOfRawData - 4), 8));
			}
		}
	}
}
