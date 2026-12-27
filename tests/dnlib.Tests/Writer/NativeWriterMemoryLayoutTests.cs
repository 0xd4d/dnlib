// dnlib: See LICENSE.txt for more info

using System;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using dnlib.PE;
using dnlib.TestUtils.Dumping;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// <see cref="NativeModuleWriter"/> and an image with the memory layout (a module that was dumped from memory)
	/// whose sections have data past their SizeOfRawData. In memory the data is there and the reader reads it,
	/// so the written file must have it too. The test input is Fixtures/Sources/Exports.il.
	/// </summary>
	public class NativeWriterMemoryLayoutTests {
		static byte[] Image => Fixtures.Fixtures.Exports.Image;

		// What the OS does when it loads a PE file: the headers stay at the start, and every section is copied
		// to its address (RVA)
		static byte[] CreateMemoryLayout(byte[] fileImage) {
			using var peReader = new PEReader(ImmutableArray.Create(fileImage));
			var headers = peReader.PEHeaders;
			var memoryImage = new byte[headers.PEHeader!.SizeOfImage];
			Array.Copy(fileImage, memoryImage, headers.PEHeader.SizeOfHeaders);
			foreach (var section in headers.SectionHeaders)
				Array.Copy(fileImage, section.PointerToRawData, memoryImage, section.VirtualAddress, Math.Min(section.SizeOfRawData, section.VirtualSize));
			return memoryImage;
		}

		// Offset of the first section header (the headers of a memory layout image are where they are in the file)
		static int GetSectionHeadersOffset() {
			using var peReader = new PEReader(ImmutableArray.Create(Image));
			var headers = peReader.PEHeaders;
			return headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader;
		}

		// Sets SizeOfRawData and PointerToRawData of every section, like something that doesn't want the module
		// to be dumped, or a packer that fills the sections when the module has been loaded
		static byte[] CreateMemoryLayout(uint sizeOfRawData, uint pointerToRawData) {
			var memoryImage = CreateMemoryLayout(Image);
			int offset = GetSectionHeadersOffset();
			int sections;
			using (var peReader = new PEReader(ImmutableArray.Create(Image)))
				sections = peReader.PEHeaders.SectionHeaders.Length;
			for (int i = 0; i < sections; i++, offset += 40) {
				BinaryPrimitives.WriteUInt32LittleEndian(memoryImage.AsSpan(offset + 16), sizeOfRawData);
				BinaryPrimitives.WriteUInt32LittleEndian(memoryImage.AsSpan(offset + 20), pointerToRawData);
			}
			return memoryImage;
		}

		static byte[] NativeWrite(byte[] memoryImage, bool optimizeImageSize) {
			using var module = ModuleDefMD.Load(new PEImage(memoryImage, ImageLayout.Memory, verify: true));
			var stream = new MemoryStream();
			module.NativeWrite(stream, new(module, optimizeImageSize));
			return stream.ToArray();
		}

		static void AssertSameModule(byte[] written) {
			using var original = ModuleDefMD.Load(Image);
			// It's a file: the file layout
			using var reloaded = ModuleDefMD.Load(written);
			ModuleComparer.AssertEqual(original, reloaded, new ModuleDumpOptions { MaxStack = true });
			AssertRawDataIsAligned(written);
		}

		// The CLR checks that the file offset and the size of every section's data are aligned
		static void AssertRawDataIsAligned(byte[] written) {
			using var peReader = new PEReader(ImmutableArray.Create(written));
			int fileAlignment = peReader.PEHeaders.PEHeader!.FileAlignment;
			foreach (var section in peReader.PEHeaders.SectionHeaders) {
				Assert.True(section.SizeOfRawData % fileAlignment == 0, $"{section.Name}: SizeOfRawData {section.SizeOfRawData:X}");
				Assert.True(section.PointerToRawData % fileAlignment == 0, $"{section.Name}: PointerToRawData {section.PointerToRawData:X}");
				Assert.True(section.PointerToRawData + section.SizeOfRawData <= written.Length, $"{section.Name}: ends after the file");
			}
		}

		[Theory]
		// No section has file data (eg. the sections are filled when the module has been loaded)
		[InlineData(0U, 0U, false)]
		[InlineData(0U, 0U, true)]
		// The .NET header and the metadata are past the two bytes (found by the fuzzer: the written file couldn't
		// be loaded, "Invalid .NET data directory RVA")
		[InlineData(2U, 0x200000U, false)]
		[InlineData(2U, 0x200000U, true)]
		// The start of every section is file data, the rest isn't
		[InlineData(0x200U, 0x400U, false)]
		[InlineData(0x200U, 0x400U, true)]
		// A bogus size: aligned to FileAlignment, it's 0
		[InlineData(0xFFFFFFFFU, 0x200000U, false)]
		[InlineData(0xFFFFFFFFU, 0x200000U, true)]
		[InlineData(0xFFFFFE01U, 0x200000U, false)]
		public void DataPastSizeOfRawDataIsWritten(uint sizeOfRawData, uint pointerToRawData, bool optimizeImageSize) {
			var memoryImage = CreateMemoryLayout(sizeOfRawData, pointerToRawData);
			// The reader reads it: in memory, the data is there
			using (var original = ModuleDefMD.Load(Image))
			using (var module = ModuleDefMD.Load(new PEImage(memoryImage, ImageLayout.Memory, verify: true)))
				ModuleComparer.AssertEqual(original, module, new ModuleDumpOptions { MaxStack = true });

			var written = NativeWrite(memoryImage, optimizeImageSize);

			AssertSameModule(written);
			// Every original section has file data in the written file: all of its data up to the last byte that isn't 0
			using var peReader = new PEReader(ImmutableArray.Create(written));
			using var originalReader = new PEReader(ImmutableArray.Create(Image));
			var originalSections = originalReader.PEHeaders.SectionHeaders;
			var writtenSections = peReader.PEHeaders.SectionHeaders;
			for (int i = 0; i < originalSections.Length; i++) {
				var originalData = Image.AsSpan(originalSections[i].PointerToRawData, Math.Min(originalSections[i].SizeOfRawData, originalSections[i].VirtualSize)).ToArray();
				int dataLength = originalData.Length;
				while (dataLength > 0 && originalData[dataLength - 1] == 0)
					dataLength--;
				Assert.Equal(originalSections[i].Name, writtenSections[i].Name);
				Assert.Equal(originalSections[i].VirtualAddress, writtenSections[i].VirtualAddress);
				Assert.True(writtenSections[i].SizeOfRawData >= dataLength, $"{writtenSections[i].Name}: {writtenSections[i].SizeOfRawData} < {dataLength}");
				Assert.True(writtenSections[i].PointerToRawData + writtenSections[i].SizeOfRawData <= written.Length);
			}
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void WrittenFileSurvivesAnotherNativeWrite(bool optimizeImageSize) {
			var writtenOnce = NativeWrite(CreateMemoryLayout(0, 0), optimizeImageSize);
			byte[] writtenTwice;
			using (var module = ModuleDefMD.Load(writtenOnce)) {
				var stream = new MemoryStream();
				module.NativeWrite(stream, new(module, optimizeImageSize));
				writtenTwice = stream.ToArray();
			}

			AssertSameModule(writtenTwice);
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void SectionsWithoutDataPastSizeOfRawDataAreNotChanged(bool optimizeImageSize) {
			// The memory past SizeOfRawData is 0 in an image that wasn't changed after it was loaded: the sections
			// keep their SizeOfRawData
			var written = NativeWrite(CreateMemoryLayout(Image), optimizeImageSize);

			AssertSameModule(written);
			using var peReader = new PEReader(ImmutableArray.Create(written));
			using var originalReader = new PEReader(ImmutableArray.Create(Image));
			var originalSections = originalReader.PEHeaders.SectionHeaders;
			var writtenSections = peReader.PEHeaders.SectionHeaders;
			Assert.Equal(originalSections.Select(a => (a.Name, a.VirtualAddress, a.VirtualSize, a.SizeOfRawData)),
				writtenSections.Take(originalSections.Length).Select(a => (a.Name, a.VirtualAddress, a.VirtualSize, a.SizeOfRawData)));
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void DataPastAnUnalignedVirtualSizeIsWritten(bool optimizeImageSize) {
			// The reader finds the section of an RVA with the aligned VirtualSize, so it reads the .NET header and
			// the metadata of this image. The first section has them.
			var memoryImage = CreateMemoryLayout(Image);
			int offset = GetSectionHeadersOffset();
			BinaryPrimitives.WriteUInt32LittleEndian(memoryImage.AsSpan(offset + 8), 2);
			BinaryPrimitives.WriteUInt32LittleEndian(memoryImage.AsSpan(offset + 16), 2);
			using (var original = ModuleDefMD.Load(Image))
			using (var module = ModuleDefMD.Load(new PEImage(memoryImage, ImageLayout.Memory, verify: true)))
				ModuleComparer.AssertEqual(original, module, new ModuleDumpOptions { MaxStack = true });

			var written = NativeWrite(memoryImage, optimizeImageSize);

			AssertSameModule(written);
		}

		[Theory]
		[InlineData(false, false)]
		[InlineData(false, true)]
		// The original SizeOfRawData is aligned, but the image doesn't have all of that data
		[InlineData(true, false)]
		[InlineData(true, true)]
		public void ImageThatEndsAfterItsLastByteThatIsNotZero(bool originalSizeOfRawData, bool optimizeImageSize) {
			// The image is cut off (eg. the dump doesn't have the zeros at its end): the last section's data is
			// padded with zeros
			var memoryImage = originalSizeOfRawData ? CreateMemoryLayout(Image) : CreateMemoryLayout(0, 0);
			int length = memoryImage.Length;
			while (memoryImage[length - 1] == 0)
				length--;
			Assert.NotEqual(0, length % 0x200);
			Array.Resize(ref memoryImage, length);

			var written = NativeWrite(memoryImage, optimizeImageSize);

			AssertSameModule(written);
		}

		[Theory]
		[InlineData(false, false)]
		[InlineData(false, true)]
		[InlineData(true, false)]
		[InlineData(true, true)]
		public unsafe void MemoryThatWindowsDoesNotMapIsNotRead(bool keepExtraData, bool optimizeImageSize) {
			// Windows maps the 4 KB pages that have data of a section. SectionAlignment is bigger, so there are pages between
			// the sections that can't be read (the process is terminated). They have other data here instead.
			var memoryImage = CreateMemoryLayout(Image);
			(string, int, int, int)[] originalSections;
			using (var peReader = new PEReader(ImmutableArray.Create(Image))) {
				var headers = peReader.PEHeaders;
				Assert.Equal(0x2000, headers.PEHeader!.SectionAlignment);
				originalSections = [.. headers.SectionHeaders.Select(a => (a.Name, a.VirtualAddress, a.VirtualSize, a.SizeOfRawData))];
				var isMapped = new bool[(memoryImage.Length + 0xFFF) / 0x1000];
				isMapped[0] = true;
				foreach (var section in headers.SectionHeaders) {
					for (int i = section.VirtualAddress / 0x1000; i < (section.VirtualAddress + section.VirtualSize + 0xFFF) / 0x1000; i++)
						isMapped[i] = true;
				}
				Assert.Contains(false, isMapped);
				for (int i = 0; i < memoryImage.Length; i++) {
					if (!isMapped[i / 0x1000])
						memoryImage[i] = 0xCC;
				}
			}

			byte[] written;
			fixed (byte* p = memoryImage) {
				using var module = ModuleDefMD.Load(new PEImage((IntPtr)p, (uint)memoryImage.Length, ImageLayout.Memory, verify: true));
				var stream = new MemoryStream();
				module.NativeWrite(stream, new(module, optimizeImageSize) { KeepExtraPEData = keepExtraData });
				written = stream.ToArray();
			}

			AssertSameModule(written);
			using (var peReader = new PEReader(ImmutableArray.Create(written))) {
				var sections = peReader.PEHeaders.SectionHeaders;
				Assert.Equal(originalSections, sections.Take(originalSections.Length).Select(a => (a.Name, a.VirtualAddress, a.VirtualSize, a.SizeOfRawData)));
				// Nothing was added after the last section
				Assert.Equal(sections.Max(a => a.PointerToRawData + a.SizeOfRawData), written.Length);
			}
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public unsafe void RawDataAfterTheVirtualSizeIsNotRead(bool optimizeImageSize) {
			// The last section has more raw data than Windows maps. It ends at the end of a page.
			var memoryImage = CreateMemoryLayout(Image);
			int sectionHeaderOffset, mappedLength;
			using (var peReader = new PEReader(ImmutableArray.Create(Image))) {
				var section = peReader.PEHeaders.SectionHeaders.Last();
				sectionHeaderOffset = GetSectionHeadersOffset() + (peReader.PEHeaders.SectionHeaders.Length - 1) * 40;
				mappedLength = section.VirtualAddress + 0x1000;
				Assert.InRange(section.VirtualSize, 1, 0x1000);
			}
			BinaryPrimitives.WriteUInt32LittleEndian(memoryImage.AsSpan(sectionHeaderOffset + 16), 0x1800);
			Assert.True(mappedLength + 0x800 <= memoryImage.Length);
			memoryImage.AsSpan(mappedLength).Fill(0xCC);

			byte[] written;
			fixed (byte* p = memoryImage) {
				using var module = ModuleDefMD.Load(new PEImage((IntPtr)p, (uint)memoryImage.Length, ImageLayout.Memory, verify: true));
				var stream = new MemoryStream();
				module.NativeWrite(stream, new(module, optimizeImageSize));
				written = stream.ToArray();
			}

			AssertSameModule(written);
			using (var peReader = new PEReader(ImmutableArray.Create(written)))
				Assert.Equal(0x1000, peReader.PEHeaders.SectionHeaders[(sectionHeaderOffset - GetSectionHeadersOffset()) / 40].SizeOfRawData);
		}

		[Fact]
		public void DataOfTheNextSectionIsNotWrittenTwice() {
			// A section whose VirtualSize says that it ends after the start of the next section: its data ends
			// where the next section starts
			var memoryImage = CreateMemoryLayout(0, 0);
			int offset = GetSectionHeadersOffset();
			BinaryPrimitives.WriteUInt32LittleEndian(memoryImage.AsSpan(offset + 8), 0x00100000);

			// The writer logs an error (the sections overlap in memory), which throws by default
			Assert.Throws<ModuleWriterException>(() => NativeWrite(memoryImage, optimizeImageSize: true));
			byte[] written;
			using (var module = ModuleDefMD.Load(new PEImage(memoryImage, ImageLayout.Memory, verify: true))) {
				var stream = new MemoryStream();
				module.NativeWrite(stream, new(module, optimizeImageSize: true) { Logger = DummyLogger.NoThrowInstance });
				written = stream.ToArray();
			}

			using var peReader = new PEReader(ImmutableArray.Create(written));
			var sections = peReader.PEHeaders.SectionHeaders;
			Assert.True(sections[0].SizeOfRawData <= sections[1].VirtualAddress - sections[0].VirtualAddress,
				$"{sections[0].SizeOfRawData:X} > {sections[1].VirtualAddress - sections[0].VirtualAddress:X}");
			AssertRawDataIsAligned(written);
		}

		[Fact]
		public void InvalidFileAlignmentDoesNotPadTheData() {
			// FileAlignment is 1 GB: the data isn't padded to it (1 GB of zeros per section)
			var memoryImage = CreateMemoryLayout(0, 0);
			int fileAlignmentOffset;
			using (var peReader = new PEReader(ImmutableArray.Create(Image)))
				fileAlignmentOffset = peReader.PEHeaders.PEHeaderStartOffset + 36;
			Assert.Equal(0x200U, BinaryPrimitives.ReadUInt32LittleEndian(memoryImage.AsSpan(fileAlignmentOffset)));
			BinaryPrimitives.WriteUInt32LittleEndian(memoryImage.AsSpan(fileAlignmentOffset), 0x40000000);

			long before = GC.GetAllocatedBytesForCurrentThread();
			try {
				using var module = ModuleDefMD.Load(new PEImage(memoryImage, ImageLayout.Memory, verify: false));
				module.NativeWrite(new MemoryStream(), new(module, optimizeImageSize: true) { Logger = DummyLogger.NoThrowInstance });
			}
			catch (Exception ex) when (ex is ModuleWriterException or BadImageFormatException or IOException) {
				// It doesn't have to be written
			}
			long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

			Assert.True(allocated < 256 * 1024 * 1024, $"Allocated {allocated} bytes");
		}

		[Theory]
		// No section has file data
		[InlineData(0U, 0U)]
		// The file data is past the end of the file
		[InlineData(2U, 0x200000U)]
		[InlineData(2U, 0x70000000U)]
		public void HeadersAreNotPaddedIfThereIsNoRawDataInTheFile(uint sizeOfRawData, uint pointerToRawData) {
			var written = NativeWrite(CreateMemoryLayout(sizeOfRawData, pointerToRawData), optimizeImageSize: false);

			AssertSameModule(written);
			using var peReader = new PEReader(ImmutableArray.Create(written));
			var headers = peReader.PEHeaders;
			// It was the smallest of SectionAlignment and PointerToRawData
			Assert.True(headers.SectionHeaders[0].PointerToRawData < headers.PEHeader!.SectionAlignment, $"PointerToRawData {headers.SectionHeaders[0].PointerToRawData:X}");
			Assert.Equal(headers.PEHeader.SizeOfHeaders, headers.SectionHeaders[0].PointerToRawData);
		}

		[Theory]
		[InlineData(0U, 0U, 0x200U)]
		[InlineData(2U, 0x70000000U, 0x200U)]
		// The headers were also padded to FileAlignment
		[InlineData(0U, 0U, 0x80000000U)]
		public void BigAlignmentDoesNotPadTheHeaders(uint sizeOfRawData, uint pointerToRawData, uint fileAlignment) {
			// SectionAlignment is 2 GB: the headers were padded to it (found by the fuzzer)
			var memoryImage = CreateMemoryLayout(sizeOfRawData, pointerToRawData);
			int sectionAlignmentOffset;
			using (var peReader = new PEReader(ImmutableArray.Create(Image)))
				sectionAlignmentOffset = peReader.PEHeaders.PEHeaderStartOffset + 32;
			Assert.Equal(0x2000U, BinaryPrimitives.ReadUInt32LittleEndian(memoryImage.AsSpan(sectionAlignmentOffset)));
			BinaryPrimitives.WriteUInt32LittleEndian(memoryImage.AsSpan(sectionAlignmentOffset), 0x80000000);
			BinaryPrimitives.WriteUInt32LittleEndian(memoryImage.AsSpan(sectionAlignmentOffset + 4), fileAlignment);

			long before = GC.GetAllocatedBytesForCurrentThread();
			try {
				using var module = ModuleDefMD.Load(new PEImage(memoryImage, ImageLayout.Memory, verify: false));
				module.NativeWrite(new MemoryStream(), new(module, optimizeImageSize: true) { Logger = DummyLogger.NoThrowInstance });
			}
			catch (Exception ex) when (ex is ModuleWriterException or BadImageFormatException or IOException) {
				// It doesn't have to be written
			}
			long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

			Assert.True(allocated < 256 * 1024 * 1024, $"Allocated {allocated} bytes");
		}

		// Moves the PE header and the section headers to the end of a memory layout image, so there's room for many section headers.
		// Everything else keeps its address.
		static byte[] MoveHeadersToTheEnd(byte[] memoryImage, int extraSize, params (uint rva, uint virtualSize)[] sections) {
			int peOffset = BinaryPrimitives.ReadInt32LittleEndian(memoryImage.AsSpan(0x3C));
			// The signature, the file header and the optional header
			int headersLength = 4 + 20 + BinaryPrimitives.ReadUInt16LittleEndian(memoryImage.AsSpan(peOffset + 20));
			int newOffset = memoryImage.Length + extraSize;
			var result = new byte[newOffset + headersLength + sections.Length * 40];
			memoryImage.CopyTo(result, 0);
			Array.Copy(memoryImage, peOffset, result, newOffset, headersLength);
			BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(0x3C), newOffset);
			BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(newOffset + 6), (ushort)sections.Length);
			for (int i = 0; i < sections.Length; i++) {
				var header = result.AsSpan(newOffset + headersLength + i * 40, 40);
				header[0] = (byte)'s';
				BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(8), sections[i].virtualSize);
				BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(12), sections[i].rva);
			}
			return result;
		}

		[Fact]
		public void HeadersThatEndAtTheEndOfTheFileArePadded() {
			// Everything is in the headers and SizeOfHeaders is past the end of the file. The new section headers are after the end
			// of the original file: they were written over the start of the first new section.
			var created = new CreatedModule();
			created.AddMethod("M", OpCodes.Nop.ToInstruction(), OpCodes.Ret.ToInstruction());
			var originalImage = created.Write();
			var image = MoveHeadersToTheEnd(CreateMemoryLayout(originalImage), 0xF8);
			// The new section headers don't fit in the padding up to FileAlignment (0x200)
			Assert.Equal(0x1F0, image.Length % 0x200);
			int optionalHeaderOffset = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(0x3C)) + 24;
			const uint sizeOfHeaders = 0x10000;
			Assert.True(image.Length < sizeOfHeaders);
			BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(optionalHeaderOffset + 32), sizeOfHeaders);    // SectionAlignment
			BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(optionalHeaderOffset + 56), sizeOfHeaders);    // SizeOfImage
			BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(optionalHeaderOffset + 60), sizeOfHeaders);

			var stream = new MemoryStream();
			using (var module = ModuleDefMD.Load(image))
				module.NativeWrite(stream, new(module, optimizeImageSize: false));

			using var original = ModuleDefMD.Load(originalImage);
			using var reloaded = ModuleDefMD.Load(stream.ToArray());
			ModuleComparer.AssertEqual(original, reloaded, new ModuleDumpOptions { MaxStack = true });
		}

		[Theory]
		// The sections have the same 1 MB of zeros. All of it was read once per section (3 GB in total).
		[InlineData(0x100000U)]
		// The image is cut off inside the sections: every section had its own copy of the data, padded with zeros
		[InlineData(0x200000U)]
		public void MemoryOfManySectionsWithTheSameRvaIsReadOnce(uint virtualSize) {
			var memoryImage = CreateMemoryLayout(Image);
			var sections = Enumerable.Repeat(((uint)memoryImage.Length, virtualSize), 3000).ToArray();
			memoryImage = MoveHeadersToTheEnd(memoryImage, 0x100000, sections);

			long before = GC.GetAllocatedBytesForCurrentThread();
			using (var module = ModuleDefMD.Load(new PEImage(memoryImage, ImageLayout.Memory, verify: false))) {
				// The sections overlap
				try {
					module.NativeWrite(new MemoryStream(), new(module, optimizeImageSize: false) { Logger = DummyLogger.NoThrowInstance });
				}
				catch (ModuleWriterException) {
					// It doesn't have to be written
				}
			}
			long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

			Assert.True(allocated < 256 * 1024 * 1024, $"Allocated {allocated} bytes");
		}

		[Fact]
		public void SectionsWithTheSameRvaAndOtherSizesHaveTheirData() {
			// The sizes aren't sorted. The data ends at offset 0x10 and at 0x2234, and the second section's memory
			// (0x1000, aligned to 0x2000) ends before the last byte.
			// No raw data: the reader stops reading section headers at the first section's raw data
			var memoryImage = CreateMemoryLayout(0, 0);
			uint rva = (uint)memoryImage.Length;
			Array.Resize(ref memoryImage, memoryImage.Length + 0x8000);
			memoryImage[rva + 0xF] = 1;
			memoryImage[rva + 0x2233] = 2;
			int sectionCount;
			using (var peReader = new PEReader(ImmutableArray.Create(Image))) {
				sectionCount = peReader.PEHeaders.SectionHeaders.Length;
				BinaryPrimitives.WriteUInt16LittleEndian(memoryImage.AsSpan(peReader.PEHeaders.CoffHeaderStartOffset + 2), (ushort)(sectionCount + 4));
			}
			// There's room for more section headers before the first section
			int offset = GetSectionHeadersOffset() + sectionCount * 40;
			foreach (uint virtualSize in new[] { 0x3000U, 0x1000U, 0x5000U, 0x2235U }) {
				BinaryPrimitives.WriteUInt32LittleEndian(memoryImage.AsSpan(offset + 8), virtualSize);
				BinaryPrimitives.WriteUInt32LittleEndian(memoryImage.AsSpan(offset + 12), rva);
				offset += 40;
			}

			var stream = new MemoryStream();
			using (var module = ModuleDefMD.Load(new PEImage(memoryImage, ImageLayout.Memory, verify: false)))
				module.NativeWrite(stream, new(module, optimizeImageSize: false) { Logger = DummyLogger.NoThrowInstance });

			using var written = new PEImage(stream.ToArray(), ImageLayout.File, verify: false);
			Assert.Equal([0x2400U, 0x200U, 0x2400U, 0x2400U], written.ImageSectionHeaders.Skip(sectionCount).Take(4).Select(a => a.SizeOfRawData));
		}

		// The same with the file layout: all of the section's data was lost
		[Theory]
		[InlineData(0xFFFFFFFFU)]
		[InlineData(0xFFFFFE01U)]
		public void DataOfAFileLayoutSectionWithABogusSizeOfRawDataIsWritten(uint sizeOfRawData) {
			var image = (byte[])Image.Clone();
			int sectionHeaderOffset = GetSectionHeadersOffset();
			int size = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(sectionHeaderOffset + 16));
			int offset = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(sectionHeaderOffset + 20));
			BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(sectionHeaderOffset + 16), sizeOfRawData);

			var stream = new MemoryStream();
			using (var module = ModuleDefMD.Load(image))
				module.NativeWrite(stream, new(module, optimizeImageSize: false));

			var written = stream.ToArray();
			using var original = ModuleDefMD.Load(Image);
			using var reloaded = ModuleDefMD.Load(written);
			ModuleComparer.AssertEqual(original, reloaded, new ModuleDumpOptions { MaxStack = true });
			int writtenOffset = BinaryPrimitives.ReadInt32LittleEndian(written.AsSpan(sectionHeaderOffset + 20));
			Assert.True(BinaryPrimitives.ReadInt32LittleEndian(written.AsSpan(sectionHeaderOffset + 16)) >= size);
			// The start of the section is code and field data that isn't changed
			Assert.Equal(Image.AsSpan(offset, 8).ToArray(), written.AsSpan(writtenOffset, 8).ToArray());
		}

		// The runtime replaces the tokens in the vtables with addresses
		[Theory, InlineData(false), InlineData(true)]
		public void VTablesThatWereChangedByTheRuntimeAreAWarning(bool isChanged) {
			var memoryImage = CreateMemoryLayout(Image);
			if (isChanged) {
				using var original = ModuleDefMD.Load(Image);
				BinaryPrimitives.WriteUInt32LittleEndian(memoryImage.AsSpan((int)original.VTableFixups!.VTables[0].RVA), 0x71440000);
			}
			using var module = ModuleDefMD.Load(new PEImage(memoryImage, ImageLayout.Memory, verify: true));
			var warnings = new WarningCounter();
			module.NativeWrite(new MemoryStream(), new(module, optimizeImageSize: true) { Logger = warnings });

			Assert.Equal(isChanged ? 1 : 0, warnings.Count);
		}

		sealed class WarningCounter : ILogger {
			public int Count { get; private set; }
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				Assert.Equal(LoggerEvent.Warning, loggerEvent);
				Count++;
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent > LoggerEvent.Warning;
		}
	}
}
