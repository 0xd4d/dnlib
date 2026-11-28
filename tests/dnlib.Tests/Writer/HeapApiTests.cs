// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.IO;
using dnlib.PE;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// The heaps of the writer (<see cref="StringsHeap"/>, <see cref="BlobHeap"/>, <see cref="USHeap"/>,
	/// <see cref="GuidHeap"/>) and the tables (<see cref="MDTable{TRow}"/>) used directly: they can't be
	/// changed once they're read-only, <c>Populate()</c> (keeping the original offsets) can only be called
	/// first, and strings with a NUL byte are rejected.
	/// </summary>
	public class HeapApiTests {
		// A stream with zero bytes
		sealed class PaddingHeap : IHeap {
			public const string HeapName = "#Padding";
			readonly uint size;
			public PaddingHeap(uint size) => this.size = size;
			public string Name => HeapName;
			public bool IsEmpty => false;
			public FileOffset FileOffset { get; private set; }
			public RVA RVA { get; private set; }
			public void SetReadOnly() { }
			public void SetOffset(FileOffset offset, RVA rva) {
				FileOffset = offset;
				RVA = rva;
			}
			public uint GetFileLength() => size;
			public uint GetVirtualSize() => size;
			public uint CalculateAlignment() => 0;
			public void WriteTo(DataWriter writer) => writer.WriteZeros((int)size);
		}

		// Nothing can be added to a heap or a table after SetReadOnly(), it's what the writer calls before it
		// writes the heaps
		[Fact]
		public void AHeapThatIsReadOnlyCanNotBeChanged() {
			var strings = new StringsHeap();
			strings.SetReadOnly();
			Assert.Throws<ModuleWriterException>(() => strings.Add("a"));
			Assert.Throws<ModuleWriterException>(() => strings.Create("a"));
			Assert.Throws<ModuleWriterException>(() => strings.Populate(null));

			var blob = new BlobHeap();
			blob.SetReadOnly();
			Assert.Throws<ModuleWriterException>(() => blob.Add(new byte[] { 1 }));
			Assert.Throws<ModuleWriterException>(() => blob.Create(new byte[] { 1 }));
			Assert.Throws<ModuleWriterException>(() => blob.Populate(null));

			var us = new USHeap();
			us.SetReadOnly();
			Assert.Throws<ModuleWriterException>(() => us.Add("a"));
			Assert.Throws<ModuleWriterException>(() => us.Create("a"));

			var guid = new GuidHeap();
			guid.SetReadOnly();
			Assert.Throws<ModuleWriterException>(() => guid.Add(Guid.Empty));

			var table = new TablesHeap(null!, null).TypeRefTable;
			table.Add(new RawTypeRefRow(0, 1, 2));
			table.SetReadOnly();
			Assert.True(table.IsReadOnly);
			Assert.Throws<ModuleWriterException>(() => table.Add(new RawTypeRefRow(0, 1, 3)));
			Assert.Throws<ModuleWriterException>(() => table.Create(new RawTypeRefRow(0, 1, 3)));
			Assert.Throws<ModuleWriterException>(() => table.ReAddRows());
			Assert.Throws<ModuleWriterException>(() => table.Reset());
			Assert.Equal(1, table.Rows);
		}

		// Reset() removes all rows of a table, the next row is row 1 again
		[Fact]
		public void ATableThatIsResetHasNoRows() {
			var table = new TablesHeap(null!, null).TypeRefTable;
			table.Add(new RawTypeRefRow(0, 1, 2));
			table.Add(new RawTypeRefRow(0, 1, 3));
			table.Reset();
			Assert.Equal(0, table.Rows);
			Assert.Equal(1U, table.Add(new RawTypeRefRow(0, 1, 3)));
		}

		// Populate() keeps the original data at the start of the heap, so it must be called once and before
		// anything is added. Without a stream (or with an empty one) it does nothing.
		[Fact]
		public void PopulateCanOnlyBeCalledOnceAndBeforeAnythingIsAdded() {
			var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class C { public static string M() => \"text\"; }").Image);

			var strings = new StringsHeap();
			strings.Populate(null);
			strings.Populate(module.StringsStream);
			Assert.Throws<InvalidOperationException>(() => strings.Populate(module.StringsStream));
			var strings2 = new StringsHeap();
			strings2.Create("a");
			Assert.Throws<InvalidOperationException>(() => strings2.Populate(module.StringsStream));

			var blob = new BlobHeap();
			blob.Populate(null);
			blob.Populate(module.BlobStream);
			Assert.Equal(module.BlobStream.StreamLength, blob.GetRawLength());
			Assert.Throws<InvalidOperationException>(() => blob.Populate(module.BlobStream));
			var blob2 = new BlobHeap();
			blob2.Add(new byte[] { 1 });
			Assert.Throws<InvalidOperationException>(() => blob2.Populate(module.BlobStream));

			var us = new USHeap();
			us.Populate(null);
			us.Populate(module.USStream);
			Assert.Equal(module.USStream.StreamLength, us.GetRawLength());
			Assert.Throws<InvalidOperationException>(() => us.Populate(module.USStream));
			var us2 = new USHeap();
			us2.Add("a");
			Assert.Throws<InvalidOperationException>(() => us2.Populate(module.USStream));
		}

		// Blobs and user strings that are already in the original heap get their original offset
		[Fact]
		public void APopulatedHeapReturnsTheOriginalOffsets() {
			var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class C { public static string M() => \"text\"; }").Image);
			uint usOffset = Enumerable.Range(1, (int)module.USStream.StreamLength - 1).Select(a => (uint)a).First(a => module.USStream.ReadNoNull(a) == "text");
			var us = new USHeap();
			us.Populate(module.USStream);
			Assert.Equal(usOffset, us.Add("text"));
			// Create() doesn't look for an existing string
			Assert.Equal(module.USStream.StreamLength, us.Create("text"));

			var method = module.Find("C", false)!.FindMethod("M")!;
			uint blobOffset = module.TablesStream.TryReadMethodRow(method.Rid, out var row) ? row.Signature : 0;
			var blob = new BlobHeap();
			blob.Populate(module.BlobStream);
			Assert.Equal(blobOffset, blob.Add(module.BlobStream.Read(blobOffset)));
		}

		// The writer uses ids for the strings it adds and gives them their offsets when the heap is read-only:
		// GetOffset() can only be called then
		[Fact]
		public void TheOffsetOfAStringIsKnownWhenTheHeapIsReadOnly() {
			var strings = new StringsHeap();
			uint id = strings.Add("abc");
			Assert.Throws<ModuleWriterException>(() => strings.GetOffset(id));
			strings.SetReadOnly();
			// An offset (not an id) is returned as it is
			Assert.Equal(5U, strings.GetOffset(5));
			Assert.Throws<ArgumentOutOfRangeException>(() => strings.GetOffset(id + 1));
		}

		// A string in #Strings ends at its first NUL byte so it can't contain one. Without the writer's error
		// handler, adding one throws.
		[Fact]
		public void AStringWithANulByteCanNotBeAddedToTheStringsHeap() {
			var strings = new StringsHeap();
			Assert.Throws<ArgumentException>(() => strings.Add("a\0b"));
			Assert.Throws<ArgumentException>(() => strings.Create("a\0b"));
			// Create() of null or "" creates an empty string
			uint offset = strings.Create(null);
			Assert.Equal(1U, offset);
		}

		// The writer reports a name with a NUL byte; if errors are ignored, the name is cut at the NUL byte
		// (it's what a reader would see)
		[Fact]
		public void ANameWithANulByteIsAnErrorAndIsCutAtTheNulByte() {
			var created = new CreatedModule();
			created.AddField("Name\0Rest", created.Module.CorLibTypes.Int32);
			var ex = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains("contains a NUL byte", ex.Message);
			Assert.Contains("Name\\0Rest", ex.Message);

			var stream = new MemoryStream();
			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = DummyLogger.NoThrowInstance });
			var module = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal("Name", CreatedModule.GetType(module).Fields.Single().Name);
		}

		// Raw data of a GUID must be 16 bytes
		[Fact]
		public void RawDataOfAGuidMustBe16Bytes() {
			var guid = new GuidHeap();
			Assert.Throws<ArgumentException>(() => guid.SetRawData(0, new byte[15]));
			Assert.Throws<ArgumentException>(() => guid.SetRawData(0, null!));
		}

		// A #Blob or #US heap that ends with the first byte of a compressed length but not the other bytes
		// (0xC0 needs 4 bytes, 0x80 needs 2) can be kept when the offsets are preserved
		[Fact]
		public void InvalidLengthsInAPreservedHeapAreSkipped() {
			// The image has a stream that's removed to make room for the added bytes
			var created = new CreatedModule();
			created.AddMethod("M", Instruction.Create(OpCodes.Ldstr, "text"), Instruction.Create(OpCodes.Pop), Instruction.Create(OpCodes.Ret));
			var writerOptions = new ModuleWriterOptions(created.Module);
			writerOptions.MetadataOptions.CustomHeaps.Add(new PaddingHeap(64));
			var imageStream = new MemoryStream();
			created.Module.Write(imageStream, writerOptions);
			var block = new MetadataBlock(imageStream.ToArray());
			block.RemoveStream(PaddingHeap.HeapName);
			var blobHeap = block.GetStream("#Blob");
			int blobLength = blobHeap.Data.Length;
			blobHeap.Data = blobHeap.Data.Concat(new byte[] { 0x01, 0x42, 0xC0, 0x00 }).ToArray();
			var usHeap = block.GetStream("#US");
			int usLength = usHeap.Data.Length;
			usHeap.Data = usHeap.Data.Concat(new byte[] { 0x03, 0x41, 0x00, 0x00, 0x00, 0x00, 0x00, 0x80 }).ToArray();
			var module = ModuleDefMD.Load(block.Write());

			var blob = new BlobHeap();
			blob.Populate(module.BlobStream);
			Assert.Equal((uint)blobLength, blob.Add(new byte[] { 0x42 }));
			var us = new USHeap();
			us.Populate(module.USStream);
			Assert.Equal((uint)usLength, us.Add("A"));

			var options = new ModuleWriterOptions(module);
			options.MetadataOptions.Flags |= MetadataFlags.PreserveBlobOffsets | MetadataFlags.PreserveUSOffsets;
			var stream = new MemoryStream();
			module.Write(stream, options);
			var written = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(new byte[] { 0x42 }, written.BlobStream.Read((uint)blobLength));
			Assert.Equal("A", written.USStream.ReadNoNull((uint)usLength));
		}
	}
}
