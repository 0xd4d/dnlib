// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.IO;
using dnlib.PE;
using dnlib.TestUtils;
using dnlib.TestUtils.Dumping;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// A section header of a PE file says where the data of the section is in the file (PointerToRawData,
	/// SizeOfRawData) and where it is in memory (VirtualAddress, VirtualSize). The tests change the header of
	/// the last section of a compiled file, which the tests expect to be the relocation section: nothing in
	/// the metadata needs it.
	/// </summary>
	public class SectionHeaderTests {
		static byte[] ValidImage => Fixtures.Fixtures.Features.Image;

		const int sectionHeaderSize = 40;
		const int virtualSizeOffset = 8;
		const int pointerToRawDataOffset = 20;

		// File offset of the last section header, found without dnlib
		static int GetLastSectionHeaderOffset(byte[] image) {
			using (var peReader = new PEReader(ImmutableArray.Create(image))) {
				var headers = peReader.PEHeaders;
				Assert.Equal(".reloc", headers.SectionHeaders.Last().Name);
				int firstSectionHeader = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader;
				return firstSectionHeader + (headers.SectionHeaders.Length - 1) * sectionHeaderSize;
			}
		}

		static byte[] CreateImageWhoseLastSectionStartsAtFileOffset0() {
			var image = (byte[])ValidImage.Clone();
			Array.Clear(image, GetLastSectionHeaderOffset(image) + pointerToRawDataOffset, 4);
			return image;
		}

		// Fixed in f665b145: such a section was read as a section without data in the file. Mono reads its
		// data at the start of the file and loads the file, the CLR doesn't load it.
		[Fact]
		public void SectionWithPointerToRawData0HasTheDataAtTheStartOfTheFile() {
			var image = CreateImageWhoseLastSectionStartsAtFileOffset0();
			using (var peImage = new PEImage(image)) {
				var section = peImage.ImageSectionHeaders.Last();
				Assert.Equal(0U, section.PointerToRawData);
				Assert.NotEqual(0U, section.SizeOfRawData);

				Assert.Equal((FileOffset)0, peImage.ToFileOffset(section.VirtualAddress));
				Assert.Equal((FileOffset)3, peImage.ToFileOffset(section.VirtualAddress + 3));
				Assert.Equal(section.VirtualAddress + 3, peImage.ToRVA((FileOffset)3));
				// The file starts with "MZ"
				var reader = peImage.CreateReader(section.VirtualAddress, 2);
				Assert.Equal(new[] { (byte)'M', (byte)'Z' }, reader.ReadBytes(2));
			}
		}

		[Fact]
		public void ModuleWithSuchASectionIsTheSameModuleAndCanBeWritten() {
			var image = CreateImageWhoseLastSectionStartsAtFileOffset0();
			using (var original = ModuleDefMD.Load(ValidImage))
			using (var module = ModuleDefMD.Load(image)) {
				ModuleComparer.AssertEqual(original, module);

				var stream = new MemoryStream();
				module.NativeWrite(stream, new NativeModuleWriterOptions(module, optimizeImageSize: false));

				// The section has data in the written file: a copy of the bytes it had, the start of the file
				using (var written = new PEImage(stream.ToArray())) {
					// The writer adds its sections after the original ones
					var section = written.ImageSectionHeaders[module.Metadata.PEImage.ImageSectionHeaders.Count - 1];
					Assert.NotEqual(0U, section.PointerToRawData);
					var reader = written.CreateReader(section.VirtualAddress, 2);
					Assert.Equal(new[] { (byte)'M', (byte)'Z' }, reader.ReadBytes(2));
				}
				using (var writtenModule = ModuleDefMD.Load(stream.ToArray()))
					ModuleComparer.AssertEqual(original, writtenModule);
			}
		}

		// Fixed in this commit: the end of the section in memory was computed with 32-bit math, so a section that
		// ends past 4 GB (eg. a bogus VirtualSize) wasn't found and its data couldn't be read
		[Fact]
		public void SectionThatEndsPast4GBInMemoryHasItsData() {
			var image = (byte[])ValidImage.Clone();
			int headerOffset = GetLastSectionHeaderOffset(image);
			LittleEndian.GetBytes(0xFFFFF000).CopyTo(image, headerOffset + virtualSizeOffset);
			using (var peImage = new PEImage(image)) {
				var section = peImage.ImageSectionHeaders.Last();
				Assert.Equal(0xFFFFF000, section.VirtualSize);

				Assert.Same(section, peImage.ToImageSectionHeader(section.VirtualAddress + 3));
				Assert.Equal((FileOffset)section.PointerToRawData + 3, peImage.ToFileOffset(section.VirtualAddress + 3));
				var reader = peImage.CreateReader(section.VirtualAddress, 4);
				Assert.Equal(image.Skip((int)section.PointerToRawData).Take(4), reader.ReadBytes(4));
			}
		}

		// Fixed in this commit: with a bogus PointerToRawData, the file offset of an RVA in the section could be past
		// 4 GB. It was wrapped to a small offset, so other data (eg. the headers) was read as the section's data. Such
		// an RVA has no file offset now (the CLR doesn't load a file with such a section). Found by the fuzzer with
		// the checked-arithmetic build.
		[Fact]
		public void SectionWhoseDataWouldBePast4GBInTheFileHasNoFileOffsetThere() {
			var image = (byte[])ValidImage.Clone();
			int headerOffset = GetLastSectionHeaderOffset(image);
			LittleEndian.GetBytes(0xFFFFFF00).CopyTo(image, headerOffset + pointerToRawDataOffset);
			using (var peImage = new PEImage(image)) {
				var section = peImage.ImageSectionHeaders.Last();
				Assert.Equal(0xFFFFFF00, section.PointerToRawData);
				Assert.True(section.SizeOfRawData > 0x180, "the section must have more than 0x100 bytes of data");

				// Before 4 GB: the offset is past the end of the file, but it's the section's offset
				Assert.Equal((FileOffset)0xFFFFFF10, peImage.ToFileOffset(section.VirtualAddress + 0x10));
				// It used to be 0x80 (in the headers)
				Assert.Equal((FileOffset)0, peImage.ToFileOffset(section.VirtualAddress + 0x180));
			}
		}
	}
}
