// dnlib: See LICENSE.txt for more info

using System.Linq;
using dnlib.TestUtils;
using Xunit;
using static dnlib.Tests.Pdb.CraftedWindowsPdb;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The line info of a module in a Windows PDB is a list of subsections: type, size and data. Every subsection
	/// starts at a multiple of 4 bytes, but the size doesn't include the padding (microsoft-pdb's writer adds it
	/// after the subsection, and cvdump aligns the offset before it reads the next subsection).
	/// Fixed in this commit: dnlib's managed reader didn't skip the padding when it read the sequence points,
	/// and it required padding after the last subsection.
	/// </summary>
	public class WindowsPdbLineSubsectionTests {
		// A subsection that the reader skips (frame data). Its size (5) isn't a multiple of 4.
		static byte[] OddSubsection(bool padding) {
			var subsection = Concat(LittleEndian.GetBytes(0xF5), LittleEndian.GetBytes(5), Enumerable.Repeat((byte)0xFF, 5).ToArray());
			return padding ? Concat(subsection, new byte[] { 0xFF, 0xFF, 0xFF }) : subsection;
		}

		static void AssertSequencePointIsRead(byte[] pdb) {
			using (var module = LoadOneMethodModule(pdb)) {
				var sequencePoint = GetOneMethodSequencePoint(module)!;
				Assert.Equal(OneMethodLine, sequencePoint.StartLine);
				Assert.Equal("a.cs", sequencePoint.Document.Url);
			}
		}

		[Fact]
		public void PaddingAfterASubsectionIsSkipped() {
			// Between the file info and the lines
			AssertSequencePointIsRead(CreateWithOneMethod(strings => {
				uint id = strings.Add("a.cs");
				return Concat(FileInfo(new[] { id }), OddSubsection(padding: true), Lines(0, 2, new[] { (0U, 0U, (uint)OneMethodLine) }));
			}));
			// Before the file info and the lines
			AssertSequencePointIsRead(CreateWithOneMethod(strings => Concat(OddSubsection(padding: true), OneMethodLines(strings))));
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void LastSubsectionDoesNotNeedPadding(bool padding) =>
			AssertSequencePointIsRead(CreateWithOneMethod(strings => Concat(OneMethodLines(strings), OddSubsection(padding))));
	}
}
