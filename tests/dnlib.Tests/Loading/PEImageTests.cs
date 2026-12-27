// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;
using dnlib.IO;
using dnlib.PE;
using dnlib.Tests.IO;
using dnlib.TestUtils;
using dnlib.TestUtils.Dumping;
using dnlib.W32Resources;
using Xunit;

namespace dnlib.Tests.Loading {
	/// <summary>
	/// <see cref="PEImage"/> reads the headers of a PE file (an EXE or DLL) and converts between addresses in
	/// memory (RVAs) and offsets in the file. It can be created from a file, from the bytes of a file, or from
	/// memory, where the file is as it is on disk or as the operating system has loaded it (every section at
	/// its RVA). The tests check that all of these give the same image, with System.Reflection.Metadata's
	/// <see cref="PEReader"/> as the second opinion.
	/// </summary>
	public sealed class PEImageTests : IDisposable {
		static byte[] Image => Fixtures.Fixtures.Features.Image;

		readonly TempDirectory directory = new();
		readonly List<IntPtr> allocatedMemory = [];

		public void Dispose() {
			foreach (var memory in allocatedMemory)
				Marshal.FreeHGlobal(memory);
			directory.Dispose();
		}

		IntPtr CopyToMemory(byte[] data) {
			var memory = Marshal.AllocHGlobal(data.Length);
			allocatedMemory.Add(memory);
			Marshal.Copy(data, 0, memory, data.Length);
			return memory;
		}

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

		// The values of the headers that every way of creating the image must agree on
		static string DescribeHeaders(IPEImage image) {
			var optionalHeader = image.ImageNTHeaders.OptionalHeader;
			var sections = image.ImageSectionHeaders.Select(a => $"{a.DisplayName} {(uint)a.VirtualAddress:X} {a.VirtualSize:X} {a.PointerToRawData:X} {a.SizeOfRawData:X}");
			return $"{image.ImageNTHeaders.FileHeader.Machine} entry {(uint)optionalHeader.AddressOfEntryPoint:X} image size {optionalHeader.SizeOfImage:X} " +
				$"directories {optionalHeader.DataDirectories.Length} | " + string.Join(" | ", sections);
		}

		static string DescribeHeadersWithSrm() {
			using var peReader = new PEReader(ImmutableArray.Create(Image));
			var headers = peReader.PEHeaders;
			var sections = headers.SectionHeaders.Select(a => $"{a.Name} {a.VirtualAddress:X} {a.VirtualSize:X} {a.PointerToRawData:X} {a.SizeOfRawData:X}");
			return $"{(dnlib.PE.Machine)(ushort)headers.CoffHeader.Machine} entry {headers.PEHeader!.AddressOfEntryPoint:X} image size {headers.PEHeader.SizeOfImage:X} " +
				$"directories 16 | " + string.Join(" | ", sections);
		}

		[Fact]
		public void ImageFromBytesHasTheHeadersOfTheFile() {
			var expected = DescribeHeadersWithSrm();

			foreach (var image in new[] {
				new PEImage(Image),
				new PEImage(Image, verify: true),
				new PEImage(Image, "name.dll"),
				new PEImage(Image, "name.dll", verify: false),
				new PEImage(Image, ImageLayout.File, verify: true),
				new PEImage(Image, "name.dll", ImageLayout.File, verify: true),
			}) {
				using (image) {
					Assert.Equal(expected, DescribeHeaders(image));
					Assert.True(image.IsFileImageLayout);
					Assert.False(image.MayHaveInvalidAddresses);
					// The DOS header has the offset of the PE header at 0x3C
					Assert.Equal(LittleEndian.ToUInt32(Image, 0x3C), image.ImageDosHeader.NTHeadersOffset);
				}
			}
			using (var named = new PEImage(Image, "name.dll"))
				Assert.Equal("name.dll", named.Filename);
			using var unnamed = new PEImage(Image);
			Assert.Null(unnamed.Filename);
		}

		[Fact]
		public void ImageFromAFileHasTheHeadersOfTheFile() {
			var file = directory.GetPath("Image.dll");
			File.WriteAllBytes(file, Image);

			foreach (var image in new[] { new PEImage(file), new PEImage(file, verify: true) }) {
				using (image) {
					Assert.Equal(DescribeHeadersWithSrm(), DescribeHeaders(image));
					Assert.Equal(file, image.Filename);
					Assert.True(image.IsFileImageLayout);
					Assert.Equal((uint)Image.Length, image.CreateReader().Length);
				}
			}
		}

		[Fact]
		public void ImageFromMemoryHasTheHeadersOfTheFile() {
			var expected = DescribeHeadersWithSrm();
			var memoryLayout = CreateMemoryLayout(Image);
			var loaded = CopyToMemory(memoryLayout);
			var fileInMemory = CopyToMemory(Image);

			// A loaded image: the layout is the memory layout unless the caller says something else
			foreach (var image in new[] {
				PEImage.LoadUnsafe(loaded),
				PEImage.LoadUnsafe(loaded, verify: true),
				PEImage.LoadUnsafe(loaded, ImageLayout.Memory, verify: true),
				new PEImage(loaded, (uint)memoryLayout.Length),
				new PEImage(loaded, (uint)memoryLayout.Length, verify: true),
				new PEImage(loaded, (uint)memoryLayout.Length, ImageLayout.Memory, verify: true),
			}) {
				using (image) {
					Assert.Equal(expected, DescribeHeaders(image));
					Assert.False(image.IsFileImageLayout);
					Assert.Null(image.Filename);
					// Without a length, the image has the size that its headers say
					Assert.Equal((uint)memoryLayout.Length, image.CreateReader().Length);
				}
			}
			foreach (var image in new[] {
				PEImage.LoadUnsafe(fileInMemory, ImageLayout.File, verify: true),
				new PEImage(fileInMemory, (uint)Image.Length, ImageLayout.File, verify: true),
			}) {
				using (image) {
					Assert.Equal(expected, DescribeHeaders(image));
					Assert.True(image.IsFileImageLayout);
				}
			}
		}

		// An RVA is an address in a loaded file, a file offset is a position in the file on disk
		[Fact]
		public void AddressesAndFileOffsetsAreConvertedInBothDirections() {
			using var image = new PEImage(Image);
			using var peReader = new PEReader(ImmutableArray.Create(Image));
			foreach (var section in peReader.PEHeaders.SectionHeaders) {
				// The first and the last byte of the section's data in the file
				foreach (int position in new[] { 0, Math.Min(section.SizeOfRawData, section.VirtualSize) - 1 }) {
					var rva = (RVA)(section.VirtualAddress + position);
					var offset = (FileOffset)(section.PointerToRawData + position);

					Assert.Equal(offset, image.ToFileOffset(rva));
					Assert.Equal(rva, image.ToRVA(offset));
					Assert.Equal(Image[(int)offset], image.CreateReader(rva).ReadByte());
					Assert.Equal(Image[(int)offset], image.CreateReader(offset).ReadByte());
				}
			}
			// The headers are at the same place in the file and in memory
			Assert.Equal((FileOffset)0x40, image.ToFileOffset((RVA)0x40));
			Assert.Equal((RVA)0x40, image.ToRVA((FileOffset)0x40));
			// An address after the image, and an offset after the last section, are nowhere
			Assert.Equal((FileOffset)0, image.ToFileOffset((RVA)0x7FFFFFFF));
			Assert.Equal((RVA)0, image.ToRVA((FileOffset)(Image.Length + 0x1000)));
		}

		// The fields of the debug directory entries, and rounding up to an alignment
		[Fact]
		public void DebugDirectoryEntriesHaveTheirFields() {
			using (var image = new PEImage(Image))
			using (var peReader = new PEReader(ImmutableArray.Create(Image))) {
				var expected = peReader.ReadDebugDirectory();
				var entries = image.ImageDebugDirectories;
				Assert.Equal(expected.Length, entries.Count);
				for (int i = 0; i < entries.Count; i++) {
					Assert.Equal(0U, entries[i].Characteristics);
					Assert.Equal((FileOffset)expected[i].DataPointer, entries[i].PointerToRawData);
				}
			}
			Assert.Equal((RVA)0x2000, ((RVA)0x1001).AlignUp(0x1000));
			Assert.Equal((FileOffset)0x400, ((FileOffset)0x201).AlignUp(0x200));
		}

		// A layout that isn't a file or a loaded image
		[Fact]
		public void AnInvalidLayoutIsRejected() {
			var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new PEImage(Image, (ImageLayout)7, verify: true));
			Assert.Equal("imageLayout", ex.ParamName);
		}

		// In a loaded image, everything is at its RVA
		[Fact]
		public void AddressesAreTheOffsetsInALoadedImage() {
			using var image = new PEImage(CreateMemoryLayout(Image), ImageLayout.Memory, verify: true);
			var section = image.ImageSectionHeaders[0];

			Assert.Equal((FileOffset)(uint)section.VirtualAddress, image.ToFileOffset(section.VirtualAddress));
			Assert.Equal(section.VirtualAddress, image.ToRVA((FileOffset)(uint)section.VirtualAddress));
		}

		[Fact]
		public void ReadersCanBeLimitedToALength() {
			using var image = new PEImage(Image);
			var section = image.ImageSectionHeaders[0];

			var byRva = image.CreateReader(section.VirtualAddress, 16);
			var byOffset = image.CreateReader((FileOffset)section.PointerToRawData, 16);

			Assert.Equal(16U, byRva.Length);
			Assert.Equal(byRva.ToArray(), byOffset.ToArray());
			Assert.Equal(Image.Skip((int)section.PointerToRawData).Take(16), byRva.ToArray());
			Assert.Equal((uint)Image.Length, image.DataReaderFactory.Length);
		}

		// The file offset is 0 if an address has no data in the file. The reader had the start of the file: the DOS header.
		[Fact]
		public void ReaderOfAnAddressWithoutDataIsEmpty() {
			using var image = new PEImage(Image);
			// In memory, its data is followed by zeros up to the end of the image
			var section = image.ImageSectionHeaders.Last();
			uint sizeOfImage = image.ImageNTHeaders.OptionalHeader.SizeOfImage;
			Assert.True((uint)section.VirtualAddress + section.SizeOfRawData < sizeOfImage);
			foreach (var rva in new[] { section.VirtualAddress + section.SizeOfRawData, (RVA)sizeOfImage, (RVA)0x7FFFFFFF, (RVA)uint.MaxValue }) {
				Assert.Equal((FileOffset)0, image.ToFileOffset(rva));
				Assert.Equal(0U, image.CreateReader(rva).Length);
				Assert.Equal(0U, image.CreateReader(rva, 16).Length);
			}
			// The last byte of the section, and the DOS header
			Assert.Equal(1U, image.CreateReader(section.VirtualAddress + section.SizeOfRawData - 1, 1).Length);
			Assert.Equal((uint)Image.Length, image.CreateReader((RVA)0).Length);
			Assert.Equal(new[] { (byte)'M', (byte)'Z' }, image.CreateReader((RVA)0, 2).ToArray());

			// It's also the DOS header if SizeOfImage is 0
			var data = (byte[])Image.Clone();
			LittleEndian.GetBytes(0).CopyTo(data, GetPEHeaderOffset(data) + 24 + 56);
			using var emptyImage = new PEImage(data);
			Assert.Equal(new[] { (byte)'M', (byte)'Z' }, emptyImage.CreateReader((RVA)0, 2).ToArray());
		}

		// The image owns its Win32 resources: the old ones are disposed when they're replaced
		[Fact]
		public void Win32ResourcesCanBeReplaced() {
			using var image = new PEImage(Image);
			var original = image.Win32Resources;
			var replacement = new Win32ResourcesUser();

			image.Win32Resources = replacement;
			Assert.Same(replacement, image.Win32Resources);
			// The same object again changes nothing
			image.Win32Resources = replacement;
			Assert.Same(replacement, image.Win32Resources);
			image.Win32Resources = null;
			Assert.Null(image.Win32Resources);
			Assert.NotSame(replacement, original);
		}

		[Fact]
		public void FileThatIsNotAPEFileIsRejected() {
			var notAPEFile = new byte[0x200];

			Assert.Throws<BadImageFormatException>(() => new PEImage(notAPEFile));
			Assert.Throws<BadImageFormatException>(() => new PEImage(new byte[10]));
			Assert.Throws<BadImageFormatException>(() => new PEImage([]));
		}

		// The file header says how many section headers follow the optional header. If the number is too big,
		// dnlib reads the headers that have room before the data of the first section (like Mono): the real
		// ones and then the zero bytes after them, as sections without a name and without data.
		// System.Reflection.Metadata rejects a number of headers that the file has no room for.
		[Theory]
		[InlineData(1)]
		[InlineData(2)]
		[InlineData(100)]
		[InlineData(0xFFFF - 2)]
		public void NumberOfSectionsThatIsTooBigIsLimitedToTheSizeOfTheHeaders(int extraSections) {
			var image = (byte[])Image.Clone();
			string expected;
			int extraSectionsRead;
			using (var peReader = new PEReader(ImmutableArray.Create(Image))) {
				var headers = peReader.PEHeaders;
				Assert.Equal(2, headers.SectionHeaders.Length);
				// The section headers start after the optional header and have 0x28 bytes each
				int sectionHeadersOffset = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader;
				int room = (headers.SectionHeaders[0].PointerToRawData - sectionHeadersOffset) / 0x28;
				Assert.Equal(3, room);
				extraSectionsRead = Math.Min(extraSections, room - 2);
				// The file header: the machine and then the number of sections
				LittleEndian.GetBytes((ushort)(2 + extraSections)).CopyTo(image, headers.CoffHeaderStartOffset + 2);
			}
			using (var original = new PEImage(Image))
				expected = DescribeHeaders(original);
			for (int i = 0; i < extraSectionsRead; i++)
				expected += " |  0 0 0 0";

			using (var peImage = new PEImage(image)) {
				Assert.Equal(2 + extraSections, peImage.ImageNTHeaders.FileHeader.NumberOfSections);
				Assert.Equal(expected, DescribeHeaders(peImage));
			}
			using (var original = dnlib.DotNet.ModuleDefMD.Load(Image))
			using (var module = dnlib.DotNet.ModuleDefMD.Load(image))
				Assert.Equal(original.GetTypes().Select(a => a.FullName), module.GetTypes().Select(a => a.FullName));
		}

		// 64-bit Windows changes PE32 headers to PE32+ headers in memory. They're 0x10 bytes bigger, so the section
		// headers can end after PointerToRawData of the first section. The last section was missing.
		[Fact]
		public void SectionHeadersInMemoryCanEndAfterTheFirstSectionsPointerToRawData() {
			var memoryLayout = CreateMemoryLayout(Image);
			using (var peReader = new PEReader(ImmutableArray.Create(Image))) {
				var headers = peReader.PEHeaders;
				int sectionHeadersOffset = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader;
				int end = sectionHeadersOffset + headers.SectionHeaders.Length * 0x28;
				LittleEndian.GetBytes(end - 0x10).CopyTo(memoryLayout, sectionHeadersOffset + 20);
				// SizeOfHeaders: if it's big enough, the last header is also read in the file layout
				LittleEndian.GetBytes(0x100).CopyTo(memoryLayout, headers.PEHeaderStartOffset + 60);
			}

			using (var image = new PEImage(memoryLayout, ImageLayout.Memory, verify: true))
				Assert.Equal(2, image.ImageSectionHeaders.Count);
			using (var image = new PEImage(memoryLayout, ImageLayout.File, verify: true))
				Assert.Single(image.ImageSectionHeaders);
		}

		// The CLR only checks that the section headers end at most SizeOfHeaders bytes after the start of the NT headers, so they can
		// overlap the data of the first section. The headers after the start of the data were missing.
		[Theory]
		[InlineData(ImageLayout.File)]
		[InlineData(ImageLayout.Memory)]
		public void SectionHeadersCanOverlapTheFirstSectionsData(ImageLayout layout) {
			var image = layout == ImageLayout.File ? (byte[])Image.Clone() : CreateMemoryLayout(Image);
			int sectionHeadersOffset = GetSectionHeadersOffset(image);
			// The data of the first section starts in the header of the second one
			int dataOffset = sectionHeadersOffset + 0x28 + 8;
			LittleEndian.GetBytes(dataOffset).CopyTo(image, sectionHeadersOffset + 20);
			int size = sectionHeadersOffset + 2 * 0x28 - GetPEHeaderOffset(image);
			int sizeOfHeadersOffset = GetPEHeaderOffset(image) + 24 + 60;

			LittleEndian.GetBytes(size).CopyTo(image, sizeOfHeadersOffset);
			using (var peImage = new PEImage(image, layout, verify: true))
				Assert.Equal(new[] { ".text", ".reloc" }, peImage.ImageSectionHeaders.Select(a => a.DisplayName));
			LittleEndian.GetBytes(size - 1).CopyTo(image, sizeOfHeadersOffset);
			using (var peImage = new PEImage(image, layout, verify: true))
				Assert.Equal(".text", Assert.Single(peImage.ImageSectionHeaders).DisplayName);

			// The header isn't used if the CLR rejects it
			LittleEndian.GetBytes(size).CopyTo(image, sizeOfHeadersOffset);
			int secondHeader = sectionHeadersOffset + 0x28;
			uint rva = LittleEndian.ToUInt32(image, secondHeader + 12);
			uint sizeOfImage = LittleEndian.ToUInt32(image, GetPEHeaderOffset(image) + 24 + 56);
			foreach (var (offset, value) in new (int, uint)[] {
				(12, rva - 1),					// It starts in the first section
				(12, sizeOfImage),				// It ends after the image
				(16, sizeOfImage),				// The data is bigger than the memory
				(20, (uint)dataOffset),			// The data starts in the data of the first section
			}) {
				var badImage = (byte[])image.Clone();
				LittleEndian.GetBytes(value).CopyTo(badImage, secondHeader + offset);
				using var peImage = new PEImage(badImage, layout, verify: true);
				Assert.Single(peImage.ImageSectionHeaders);
			}
		}

		// A file with 3 sections like a C# compiler's: there's no space for another header before the data of the first section, but
		// SizeOfHeaders bytes after the start of the NT headers is after the start of that data
		static byte[] CreateImageWith3Sections() {
			var image = (byte[])Image.Clone();
			int peHeader = GetPEHeaderOffset(image), sectionHeaders = GetSectionHeadersOffset(image);
			using (var peImage = new PEImage(image)) {
				Assert.Equal(2, peImage.ImageSectionHeaders.Count);
				var section = peImage.ImageSectionHeaders[0];
				Assert.True(sectionHeaders + 4 * 0x28 > section.PointerToRawData);
				Assert.True(sectionHeaders + 6 * 0x28 <= peHeader + peImage.ImageNTHeaders.OptionalHeader.SizeOfHeaders);
				uint rva = peImage.ImageNTHeaders.OptionalHeader.SizeOfImage;
				uint alignment = peImage.ImageNTHeaders.OptionalHeader.SectionAlignment;
				byte[] header = [.. Encoding.ASCII.GetBytes(".third\0\0"), .. LittleEndian.GetBytes(0x10U), .. LittleEndian.GetBytes(rva),
					.. LittleEndian.GetBytes(0U), .. LittleEndian.GetBytes(0U), .. new byte[12], .. LittleEndian.GetBytes(0x40000040U)];
				header.CopyTo(image, sectionHeaders + 2 * 0x28);
				LittleEndian.GetBytes((ushort)3).CopyTo(image, peHeader + 6);
				LittleEndian.GetBytes(rva + alignment).CopyTo(image, peHeader + 24 + 56);
			}
			return image;
		}

		// If the number of sections is a bit too big, the bytes after the real headers are the first section's data
		[Theory]
		[InlineData(4)]
		[InlineData(5)]
		[InlineData(6)]
		[InlineData(300)]
		public void DataAfterTheSectionHeadersIsNotASectionHeader(int count) {
			var image = CreateImageWith3Sections();
			var original = (byte[])image.Clone();
			LittleEndian.GetBytes((ushort)count).CopyTo(image, GetPEHeaderOffset(image) + 6);
			var memoryImage = CreateMemoryLayout(original);
			LittleEndian.GetBytes((ushort)count).CopyTo(memoryImage, GetPEHeaderOffset(image) + 6);
			// Changed in memory
			LittleEndian.GetBytes(uint.MaxValue).CopyTo(memoryImage, GetPEHeaderOffset(image) + 24 + 60);

			using var expected = dnlib.DotNet.ModuleDefMD.Load(original);
			var stream = new MemoryStream();
			using (var module = dnlib.DotNet.ModuleDefMD.Load(image)) {
				Assert.Equal(3, module.Metadata.PEImage.ImageSectionHeaders.Count);
				ModuleComparer.AssertEqual(expected, module);
				// It throws if there's an error
				module.NativeWrite(stream);
			}
			using (var written = dnlib.DotNet.ModuleDefMD.Load(stream.ToArray()))
				Assert.Equal(expected.GetTypes().Select(a => a.FullName), written.GetTypes().Select(a => a.FullName));
			using (var module = dnlib.DotNet.ModuleDefMD.LoadUnsafe(CopyToMemory(memoryImage))) {
				Assert.Equal(3, module.Metadata.PEImage.ImageSectionHeaders.Count);
				ModuleComparer.AssertEqual(expected, module);
			}
		}

		// The memory after the start of the first section's data may not be mapped, so LoadUnsafe() doesn't read a header there, also not
		// if SizeOfHeaders says that it's a header
		[Theory]
		[InlineData(ImageLayout.File)]
		[InlineData(ImageLayout.Memory)]
		public void LoadUnsafeDoesNotReadHeadersAfterTheStartOfTheData(ImageLayout layout) {
			var image = layout == ImageLayout.File ? (byte[])Image.Clone() : CreateMemoryLayout(Image);
			int sectionHeadersOffset = GetSectionHeadersOffset(image);
			// The data of the first section starts in the header of the second one
			LittleEndian.GetBytes(sectionHeadersOffset + 0x28 + 8).CopyTo(image, sectionHeadersOffset + 20);
			LittleEndian.GetBytes(uint.MaxValue).CopyTo(image, GetPEHeaderOffset(image) + 24 + 60);
			var memory = CopyToMemory(image);

			using (var peImage = new PEImage(memory, (uint)image.Length, layout, verify: true))
				Assert.Equal(2, peImage.ImageSectionHeaders.Count);
			using (var peImage = PEImage.LoadUnsafe(memory, layout, verify: true))
				Assert.Single(peImage.ImageSectionHeaders);
		}

		// A file that ends in its headers
		[Theory]
		[InlineData("in the DOS header")]
		[InlineData("in the file header")]
		[InlineData("in the optional header")]
		[InlineData("in the section headers")]
		public void FileThatEndsInItsHeadersIsRejected(string where) {
			int length;
			using (var peReader = new PEReader(ImmutableArray.Create(Image))) {
				var headers = peReader.PEHeaders;
				length = where switch {
					"in the DOS header" => 0x20,
					"in the file header" => headers.CoffHeaderStartOffset + 10,
					"in the optional header" => headers.PEHeaderStartOffset + 0x40,
					"in the section headers" => headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader + 0x28 + 0x10,
					_ => throw new ArgumentException(where),
				};
			}
			var image = new byte[length];
			Array.Copy(Image, image, length);

			var exception = Record.Exception(() => new PEImage(image));
			Assert.True(exception is BadImageFormatException or System.IO.IOException, exception?.ToString());
		}

		// An image without sections only has its headers: a file offset is the same RVA, and an image in memory
		// without a length is as big as its headers (rounded up to the section alignment)
		[Fact]
		public void ImageWithoutSectionsOnlyHasItsHeaders() {
			var image = (byte[])Image.Clone();
			uint sizeOfHeaders, sectionAlignment;
			using (var peReader = new PEReader(ImmutableArray.Create(Image))) {
				var headers = peReader.PEHeaders;
				sizeOfHeaders = (uint)headers.PEHeader!.SizeOfHeaders;
				sectionAlignment = (uint)headers.PEHeader.SectionAlignment;
				// The file header: the machine and then the number of sections
				LittleEndian.GetBytes((ushort)0).CopyTo(image, headers.CoffHeaderStartOffset + 2);
			}

			using (var peImage = new PEImage(image)) {
				Assert.Empty(peImage.ImageSectionHeaders);
				Assert.Equal((RVA)0x123, peImage.ToRVA((FileOffset)0x123));
			}
			using (var peImage = PEImage.LoadUnsafe(CopyToMemory(image), ImageLayout.Memory, verify: true)) {
				Assert.Empty(peImage.ImageSectionHeaders);
				Assert.Equal((sizeOfHeaders + sectionAlignment - 1) & ~(sectionAlignment - 1), peImage.CreateReader().Length);
			}
		}

		// A PE32+ optional header (64-bit) is at least 0x70 bytes. If it's too small for all 16 data directories,
		// the missing ones are empty. With verification, it can't end after the end of the file.
		[Fact]
		public void OptionalHeader64WithoutSomeDataDirectories() {
			var data = new byte[0x70 + 2 * 8];
			LittleEndian.GetBytes((ushort)0x20B).CopyTo(data, 0);
			// The first 2 data directories
			LittleEndian.GetBytes(0x1000U).CopyTo(data, 0x70);
			LittleEndian.GetBytes(0x10U).CopyTo(data, 0x74);
			LittleEndian.GetBytes(0x2000U).CopyTo(data, 0x78);
			LittleEndian.GetBytes(0x20U).CopyTo(data, 0x7C);

			var reader = ByteArrayDataReaderFactory.CreateReader(data);
			var header = new ImageOptionalHeader64(ref reader, (uint)data.Length, verify: true);
			Assert.Equal((uint)data.Length, reader.Position);
			Assert.Equal(0x20B, header.Magic);
			Assert.Equal(16, header.DataDirectories.Length);
			Assert.Equal((RVA)0x1000, header.DataDirectories[0].VirtualAddress);
			Assert.Equal(0x20U, header.DataDirectories[1].Size);
			Assert.All(header.DataDirectories.Skip(2), a => Assert.True(a.VirtualAddress == 0 && a.Size == 0));

			Assert.Throws<BadImageFormatException>(() => {
				var r = ByteArrayDataReaderFactory.CreateReader(data);
				return new ImageOptionalHeader64(ref r, 0x6F, verify: false);
			});
			Assert.Throws<BadImageFormatException>(() => {
				var r = ByteArrayDataReaderFactory.CreateReader(data);
				return new ImageOptionalHeader64(ref r, 0xF0, verify: true);
			});
		}

		static int GetPEHeaderOffset(byte[] image) => LittleEndian.ToInt32(image, 0x3C);
		static int GetSectionHeadersOffset(byte[] image) => GetPEHeaderOffset(image) + 24 + LittleEndian.ToUInt16(image, GetPEHeaderOffset(image) + 20);

		// The data of a section with a bogus address can be past 4 GB. It wrapped around to a small RVA (or it was an
		// OverflowException in a checked build).
		[Fact]
		public void DataPast4GBHasNoRva() {
			var image = (byte[])Image.Clone();
			int section = GetSectionHeadersOffset(image);
			uint fileOffset = LittleEndian.ToUInt32(image, section + 20);
			LittleEndian.GetBytes(0xFFFFFFF0U).CopyTo(image, section + 12);

			using var peImage = new PEImage(image, verify: false);
			Assert.Equal((RVA)0xFFFFFFF0, peImage.ToRVA((FileOffset)fileOffset));
			Assert.Equal((RVA)0xFFFFFFFF, peImage.ToRVA((FileOffset)fileOffset + 15));
			Assert.Equal((RVA)0, peImage.ToRVA((FileOffset)fileOffset + 16));
			Assert.Equal((RVA)0, peImage.ToRVA((FileOffset)fileOffset + 0x100));
		}

		// The size of an image in memory without sections is the size of its headers. It was 0 if it didn't fit in 32 bits or if
		// SectionAlignment is 0 (or it was an OverflowException in a checked build).
		[Theory]
		[InlineData(0x400U, 0x1000U, 0x1000U)]
		[InlineData(0xFFFFFFFFU, 0x1000U, 0xFFFFFFFFU)]
		[InlineData(0x400U, 0U, 0x400U)]
		[InlineData(0U, 0U, 0U)]
		public void SizeOfAnImageWithoutSections(uint sizeOfHeaders, uint sectionAlignment, uint expected) {
			var image = (byte[])Image.Clone();
			int peHeader = GetPEHeaderOffset(image);
			LittleEndian.GetBytes((ushort)0).CopyTo(image, peHeader + 6);
			LittleEndian.GetBytes(sectionAlignment).CopyTo(image, peHeader + 24 + 32);
			LittleEndian.GetBytes(sizeOfHeaders).CopyTo(image, peHeader + 24 + 60);

			var reader = ByteArrayDataReaderFactory.CreateReader(image);
			Assert.Equal(expected, new PEInfo(ref reader, verify: false, isMemoryLayout: true).GetImageSize());
		}

		// The section headers would be past 4 GB. They were read from the start of the file (or it was an OverflowException in a
		// checked build).
		[Fact]
		public void OptionalHeaderThatEndsPast4GBIsInvalid() {
			const uint newHeader = 0xFFFFFFFF - 0x200;
			int peHeader = GetPEHeaderOffset(Image);
			var dosHeader = Image.Take(0x40).ToArray();
			LittleEndian.GetBytes(newHeader).CopyTo(dosHeader, 0x3C);
			var headers = Image.Skip(peHeader).Take(0x180).ToArray();
			LittleEndian.GetBytes((ushort)0xFFFF).CopyTo(headers, 20);
			var factory = new HugeDataReaderFactory(uint.MaxValue, 0, (0, dosHeader), (newHeader, headers));

			Assert.Throws<BadImageFormatException>(() => new PEImage(factory, ImageLayout.File, verify: false));
		}
	}
}
