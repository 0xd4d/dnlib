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
			using var peReader = new PEReader(ImmutableArray.Create(image));
			var headers = peReader.PEHeaders;
			Assert.Equal(".reloc", headers.SectionHeaders.Last().Name);
			int firstSectionHeader = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader;
			return firstSectionHeader + (headers.SectionHeaders.Length - 1) * sectionHeaderSize;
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
			using var peImage = new PEImage(image);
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

		[Fact]
		public void ModuleWithSuchASectionIsTheSameModuleAndCanBeWritten() {
			var image = CreateImageWhoseLastSectionStartsAtFileOffset0();
			using var original = ModuleDefMD.Load(ValidImage);
			using var module = ModuleDefMD.Load(image);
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
			using var writtenModule = ModuleDefMD.Load(stream.ToArray());
			ModuleComparer.AssertEqual(original, writtenModule);
		}

		// Fixed in this commit: the end of the section in memory was computed with 32-bit math, so a section that
		// ends past 4 GB (eg. a bogus VirtualSize) wasn't found and its data couldn't be read
		[Fact]
		public void SectionThatEndsPast4GBInMemoryHasItsData() {
			var image = (byte[])ValidImage.Clone();
			int headerOffset = GetLastSectionHeaderOffset(image);
			LittleEndian.GetBytes(0xFFFFF000).CopyTo(image, headerOffset + virtualSizeOffset);
			using var peImage = new PEImage(image);
			var section = peImage.ImageSectionHeaders.Last();
			Assert.Equal(0xFFFFF000, section.VirtualSize);

			Assert.Same(section, peImage.ToImageSectionHeader(section.VirtualAddress + 3));
			Assert.Equal((FileOffset)section.PointerToRawData + 3, peImage.ToFileOffset(section.VirtualAddress + 3));
			var reader = peImage.CreateReader(section.VirtualAddress, 4);
			Assert.Equal(image.Skip((int)section.PointerToRawData).Take(4), reader.ReadBytes(4));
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
			using var peImage = new PEImage(image);
			var section = peImage.ImageSectionHeaders.Last();
			Assert.Equal(0xFFFFFF00, section.PointerToRawData);
			Assert.True(section.SizeOfRawData > 0x180, "the section must have more than 0x100 bytes of data");

			// Before 4 GB: the offset is past the end of the file, but it's the section's offset
			Assert.Equal((FileOffset)0xFFFFFF10, peImage.ToFileOffset(section.VirtualAddress + 0x10));
			// It used to be 0x80 (in the headers)
			Assert.Equal((FileOffset)0, peImage.ToFileOffset(section.VirtualAddress + 0x180));
		}

		// The index that finds the section of an RVA must find the same section as a search in the order of the section headers, also
		// if the sections overlap, are empty, aren't sorted or end past 4 GB
		[Fact]
		public void SectionMapFindsTheFirstSection() {
			var random = new Random(1);
			for (int n = 0; n < 3000; n++) {
				// Few different values: many sections have the same start or end
				ulong unit = n % 3 == 0 ? 1U : n % 3 == 1 ? 0x1000U : 0x0FFFFFFFU;
				var sections = new SectionRange[random.Next(12)];
				for (int i = 0; i < sections.Length; i++) {
					ulong start = (ulong)random.Next(17) * unit;
					sections[i] = new(start, start + (ulong)random.Next(random.Next(17) + 1) * unit);
				}
				var map = new SectionMap(sections);
				for (ulong i = 0; i <= 34; i++) {
					foreach (ulong rva in new[] { i * unit, i * unit + 1, i * unit + unit - 1 }) {
						if (rva <= uint.MaxValue)
							Assert.Equal(Array.FindIndex(sections, a => a.Start <= rva && rva < a.End), map.GetSectionIndex((uint)rva));
					}
				}
				Assert.Equal(Array.FindIndex(sections, a => a.Start <= uint.MaxValue && uint.MaxValue < a.End), map.GetSectionIndex(uint.MaxValue));
			}
		}

		// The index must find the same sections as a search in all sections
		[Fact]
		public void SectionRangeFinderFindsAllSectionsInTheRange() {
			var random = new Random(1);
			for (int n = 0; n < 3000; n++) {
				var sections = new SectionRange[random.Next(20)];
				for (int i = 0; i < sections.Length; i++) {
					ulong sectionStart = (ulong)random.Next(30);
					sections[i] = new(sectionStart, sectionStart + (ulong)random.Next(random.Next(30) + 1));
				}
				var finder = new SectionRangeFinder(sections);
				for (int i = 0; i < 30; i++) {
					ulong start = (ulong)random.Next(60), end = start + 1 + (ulong)random.Next(20);
					var expected = Enumerable.Range(0, sections.Length).Where(a => Math.Max(start, sections[a].Start) < Math.Min(end, sections[a].End)).ToList();
					ulong bytes = 0;
					foreach (int index in expected)
						bytes += Math.Min(end, sections[index].End) - Math.Max(start, sections[index].Start);
					Assert.Equal(expected, finder.Find(start, end, ulong.MaxValue));
					Assert.Equal(expected, finder.Find(start, end, bytes));
					if (bytes != 0)
						Assert.Null(finder.Find(start, end, bytes - 1));
					Assert.Empty(finder.Find(start, start, 0)!);
				}
			}
		}

		// All sections can have the same data. The search stops at the second one if every byte can only be in one section, it doesn't
		// find all of them first.
		[Fact]
		public void SectionRangeFinderStopsIfThereAreTooManyBytes() {
			var sections = new SectionRange[65535];
			for (int i = 0; i < sections.Length; i++)
				sections[i] = new(0x10000000, 0x10500000);
			var finder = new SectionRangeFinder(sections);

			// The time of a search that finds all of them, so it doesn't depend on how fast the computer is
			var stopwatch = System.Diagnostics.Stopwatch.StartNew();
			for (int i = 0; i < 5; i++)
				Assert.Equal(sections.Length, finder.Find(0x10000000, 0x10400001, ulong.MaxValue)!.Count);
			var allSections = stopwatch.Elapsed;
			stopwatch = System.Diagnostics.Stopwatch.StartNew();
			for (int i = 0; i < 1000; i++) {
				if (finder.Find(0x10000000, 0x10400001, 0x00400001) is not null)
					Assert.Fail("The sections overlap");
			}
			var time = stopwatch.Elapsed;
			Assert.True(time.TotalMilliseconds < allSections.TotalMilliseconds * 10, $"It took {time.TotalMilliseconds} ms, 5 full searches took {allSections.TotalMilliseconds} ms");
		}

		// File offsets are found with an index too if there are many sections
		[Theory, InlineData(10), InlineData(100)]
		public void FileOffsetsAreConvertedToRvas(int count) {
			var random = new Random(count);
			const uint sizeOfHeaders = 0x40;
			var sections = new (uint rva, uint offset, uint size)[count];
			for (int i = 0; i < count; i++)
				sections[i] = ((uint)(i + 1) * 0x1000, (uint)random.Next(0x100), (uint)random.Next(4) * 8);
			using var peImage = new PEImage(CreateImageWithSections(count, sizeOfHeaders, (header, i) => {
				LittleEndian.GetBytes(0x1000).CopyTo(header, virtualSizeOffset);
				LittleEndian.GetBytes(sections[i].rva).CopyTo(header, 12);
				LittleEndian.GetBytes(sections[i].size).CopyTo(header, 16);
				LittleEndian.GetBytes(sections[i].offset).CopyTo(header, pointerToRawDataOffset);
			}), verify: false);
			Assert.Equal(count, peImage.ImageSectionHeaders.Count);

			uint endOfData = Math.Max(sizeOfHeaders, sections.Where(a => a.size != 0).Max(a => a.offset + a.size));
			for (uint offset = 0; offset < 0x140; offset++) {
				int index = Array.FindIndex(sections, a => a.offset <= offset && offset < a.offset + a.size);
				uint expected = index >= 0 ? sections[index].rva + (offset - sections[index].offset) : offset < endOfData ? offset : 0;
				Assert.Equal((RVA)expected, peImage.ToRVA((FileOffset)offset));
			}
		}

		// Moves the headers to the end of the file, there's room for all section headers
		static byte[] CreateImageWithSections(int count, uint sizeOfHeaders, Action<byte[], int> initializeHeader) {
			var image = (byte[])ValidImage.Clone();
			int peHeader = LittleEndian.ToInt32(image, 0x3C);
			int headersSize = 24 + LittleEndian.ToUInt16(image, peHeader + 20);
			var newImage = new byte[image.Length + headersSize + count * sectionHeaderSize];
			image.CopyTo(newImage, 0);
			LittleEndian.GetBytes(image.Length).CopyTo(newImage, 0x3C);
			Array.Copy(image, peHeader, newImage, image.Length, headersSize);
			LittleEndian.GetBytes((ushort)count).CopyTo(newImage, image.Length + 6);
			LittleEndian.GetBytes(0x1000).CopyTo(newImage, image.Length + 24 + 32);// SectionAlignment
			LittleEndian.GetBytes(uint.MaxValue).CopyTo(newImage, image.Length + 24 + 56);// SizeOfImage
			LittleEndian.GetBytes(sizeOfHeaders).CopyTo(newImage, image.Length + 24 + 60);
			for (int i = 0; i < count; i++) {
				var header = new byte[sectionHeaderSize];
				initializeHeader(header, i);
				header.CopyTo(newImage, image.Length + headersSize + i * sectionHeaderSize);
			}
			return newImage;
		}

		// It was a search in all sections for every section: 65535 sections took 4 seconds
		[Fact]
		public void ManySectionsAreFoundFast() {
			const int count = 65535;
			using var peImage = new PEImage(CreateImageWithSections(count, 0x400, (header, i) => {
				LittleEndian.GetBytes(1).CopyTo(header, virtualSizeOffset);
				LittleEndian.GetBytes((i + 1) * 0x1000).CopyTo(header, 12);
			}), verify: false);
			var sections = peImage.ImageSectionHeaders;
			Assert.Equal(count, sections.Count);

			// The time to check all sections 200 times, so it doesn't depend on how fast the computer is
			var stopwatch = System.Diagnostics.Stopwatch.StartNew();
			int found = 0;
			for (int n = 0; n < 200; n++) {
				foreach (var section in sections) {
					if ((uint)section.VirtualAddress == (uint)n)
						found++;
				}
			}
			var linearSearch = stopwatch.Elapsed;
			Assert.Equal(0, found);

			stopwatch = System.Diagnostics.Stopwatch.StartNew();
			for (int i = 0; i < count; i++) {
				var section = peImage.ToImageSectionHeader((RVA)(uint)((i + 1) * 0x1000 + 0xFFF));
				if (section != sections[i])
					Assert.Fail($"Section {i} wasn't found");
			}
			var time = stopwatch.Elapsed;
			Assert.Null(peImage.ToImageSectionHeader((RVA)0xFFF));
			Assert.Null(peImage.ToImageSectionHeader((RVA)0x10000000));
			// 65535 searches in all sections would take about 150 times as long as 200 searches (half of the sections are checked)
			Assert.True(time.TotalMilliseconds < linearSearch.TotalMilliseconds * 30, $"It took {time.TotalMilliseconds} ms, 200 linear searches took {linearSearch.TotalMilliseconds} ms");
		}
	}
}
