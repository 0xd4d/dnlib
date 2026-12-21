// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Immutable;
using System.Reflection.PortableExecutable;
using dnlib.DotNet;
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
		// zeros than the size of the file: real zero-initialized data is small.
		[Fact]
		public void ZeroFilledDataThatIsBiggerThanTheFileIsNotRead() {
			var image = CreateImage(sizeOfRawData: fieldOffsetInSection, virtualSize: 0x10000000);

			using (var module = ModuleDefMD.Load(image)) {
				Assert.Equal(new byte[8], module.ReadDataAt((RVA)fieldRva, 8));
				Assert.Equal(new byte[image.Length], module.ReadDataAt((RVA)fieldRva, image.Length));
				Assert.Null(module.ReadDataAt((RVA)fieldRva, image.Length + 1));
				Assert.Null(module.ReadDataAt((RVA)fieldRva, 0x08000000));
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
