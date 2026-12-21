// dnlib: See LICENSE.txt for more info

using System;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The named streams of a Windows PDB are in a hash table: count, capacity, a bit vector of the present
	/// entries, a bit vector of the deleted entries, and the present entries. An entry is marked as deleted when
	/// its named stream is removed from the PDB, and the native reader reads such a table (microsoft-pdb:
	/// Map::reload()).
	/// Fixed in this commit: dnlib's managed reader didn't read a PDB if any entry was marked as deleted.
	/// </summary>
	public class WindowsPdbDeletedNamedStreamTests {
		[Theory]
		[InlineData(1)]
		[InlineData(3)]
		public void NamedStreamsAreReadIfThereAreDeletedEntries(int deletedWords) {
			var file = new WindowsPdbFile(CraftedWindowsPdb.CreateWithOneMethod());
			var info = file.Streams[WindowsPdbFile.PdbInfoStream]!;
			int pos = file.GetPresentWordsOffset();
			pos += 4 + (int)WindowsPdbFile.ReadUInt32(info, pos) * 4;
			Assert.Equal(0U, WindowsPdbFile.ReadUInt32(info, pos));
			WindowsPdbFile.WriteUInt32(info, pos, (uint)deletedWords);

			// The entry at index 1 is deleted (the only present entry is at index 0)
			var deleted = new byte[deletedWords * 4];
			deleted[0] = 2;
			var newInfo = new byte[info.Length + deleted.Length];
			Array.Copy(info, 0, newInfo, 0, pos + 4);
			Array.Copy(deleted, 0, newInfo, pos + 4, deleted.Length);
			Array.Copy(info, pos + 4, newInfo, pos + 4 + deleted.Length, info.Length - (pos + 4));
			file.Streams[WindowsPdbFile.PdbInfoStream] = newInfo;

			// The string table is a named stream, so the document is only found if the entries were read
			using (var module = CraftedWindowsPdb.LoadOneMethodModule(file.ToArray())) {
				var sequencePoint = CraftedWindowsPdb.GetOneMethodSequencePoint(module)!;
				Assert.Equal(CraftedWindowsPdb.OneMethodLine, sequencePoint.StartLine);
				Assert.Equal("a.cs", sequencePoint.Document.Url);
			}
		}

		// The deleted bit vector must fit in the stream
		[Fact]
		public void DeletedBitVectorBiggerThanTheStreamIsInvalid() {
			var file = new WindowsPdbFile(CraftedWindowsPdb.CreateWithOneMethod());
			var info = file.Streams[WindowsPdbFile.PdbInfoStream]!;
			int pos = file.GetPresentWordsOffset();
			pos += 4 + (int)WindowsPdbFile.ReadUInt32(info, pos) * 4;
			// Only the entry (8 bytes) follows
			WindowsPdbFile.WriteUInt32(info, pos, 3);
			Assert.Throws<dnlib.DotNet.Pdb.Managed.PdbException>(() => CraftedWindowsPdb.Read(file.ToArray()));
		}
	}
}
