// dnlib: See LICENSE.txt for more info

using dnlib.DotNet.Writer;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// The sizes in the optional header of a written file
	/// </summary>
	public class SectionSizesTests {
		// The end of the last section fits in 32 bits, but the end + SectionAlignment doesn't. The sum overflowed
		// (found by the fuzzer: an OverflowException in a checked build).
		[Theory]
		[InlineData(0xFFFFFF40U, 0x80U, 0x40U, 0xFFFFFFC0U)]
		[InlineData(0xFFFFFF40U, 0x41U, 0x40U, 0xFFFFFFC0U)]
		[InlineData(0xFFFFC000U, 0x2000U, 0x2000U, 0xFFFFE000U)]
		[InlineData(0x00002000U, 0x1234U, 0x2000U, 0x00004000U)]
		public void SizeOfImageOfASectionThatEndsBefore4GB(uint rva, uint length, uint sectionAlignment, uint expectedSizeOfImage) {
			const uint CodeSection = 0x60000020;
			var sizes = new SectionSizes(0x200, sectionAlignment, 0x200, () => [new SectionSizeInfo(rva, length, CodeSection)]);

			Assert.Equal(expectedSizeOfImage, sizes.SizeOfImage);
			Assert.Equal(rva, sizes.BaseOfCode);
		}

		// Sections of an invalid image can overlap: the sum of their sizes can be bigger than 4 GB. It overflowed.
		[Fact]
		public void SumOfTheSizesOfOverlappingSectionsIsLimited() {
			const uint All = 0xE0;
			var sizes = new SectionSizes(0x200, 0x2000, 0x200, () => [new SectionSizeInfo(0x2000, 0x90000000, All), new SectionSizeInfo(0x4000, 0x90000000, All)]);

			Assert.Equal(uint.MaxValue, sizes.SizeOfCode);
			Assert.Equal(uint.MaxValue, sizes.SizeOfInitdData);
			Assert.Equal(uint.MaxValue, sizes.SizeOfUninitdData);
			Assert.Equal(0x90004000U, sizes.SizeOfImage);
		}

		// FileAlignment can be bigger than SectionAlignment (invalid): the size of a section that is aligned to
		// FileAlignment didn't fit in 32 bits
		[Fact]
		public void SizeThatIsAlignedToABigFileAlignmentIsLimited() {
			var sizes = new SectionSizes(0x80000000, 0x2000, 0x200, () => [new SectionSizeInfo(0x2000, 0x80000001, 0x20)]);

			Assert.Equal(uint.MaxValue, sizes.SizeOfCode);
			Assert.Equal(0x80000000U, sizes.SizeOfHeaders);
		}

		[Fact]
		public void SectionThatEndsAt4GBIsTooBig() =>
			Assert.Throws<ModuleWriterException>(() => new SectionSizes(0x200, 0x2000, 0x200, () => [new SectionSizeInfo(0xFFFFE000, 0x2000, 0)]));
	}
}
