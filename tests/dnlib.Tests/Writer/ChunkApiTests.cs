// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.IO;
using dnlib.PE;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// The chunks of the writer (the parts of the PE file, <see cref="IChunk"/>) used directly: lists of chunks,
	/// method bodies, relocations, the debug directory, .NET resources and the PE headers. Their offsets are
	/// set by <c>SetOffset()</c>, which is called once all chunks have been added, so most of them can't be
	/// changed after it.
	/// </summary>
	public class ChunkApiTests {
		static byte[] WriteChunk(IChunk chunk) {
			var stream = new MemoryStream();
			chunk.VerifyWriteTo(new DataWriter(stream));
			return stream.ToArray();
		}

		// Fixed in this commit: the file offset and the RVA of every chunk were aligned separately. If the file offset of
		// the list wasn't aligned like its RVA (eg. FileAlignment is 1), the RVA of a chunk wasn't where its data is:
		// the first chunk here was at file offset 0x20C (2 bytes after the start of the list) but at RVA 0x2000.
		[Fact]
		public void ChunkListAlignsByRvaAndTheFileOffsetGetsTheSamePadding() {
			var a = new ByteArrayChunk([1]);
			var b = new ByteArrayChunk([2, 3]);
			var c = new ByteArrayChunk([4]);
			var list = new ChunkList<ByteArrayChunk>();
			list.Add(a, 4);
			list.Add(b, 4);
			list.Add(c, 8);
			list.SetOffset((FileOffset)0x20A, (RVA)0x2000);
			Assert.Equal(((FileOffset)0x20A, (RVA)0x2000), (a.FileOffset, a.RVA));
			Assert.Equal(((FileOffset)0x20E, (RVA)0x2004), (b.FileOffset, b.RVA));
			Assert.Equal(((FileOffset)0x212, (RVA)0x2008), (c.FileOffset, c.RVA));
			Assert.Equal((9U, 9U), (list.GetFileLength(), list.GetVirtualSize()));
			Assert.Equal(new byte[] { 1, 0, 0, 0, 2, 3, 0, 0, 4 }, WriteChunk(list));
		}

		// The size of a chunk's data and its size in memory can be different. The next chunk must be after both of them,
		// and its RVA must be where its data is. There's no gap after the last chunk.
		[Theory]
		[InlineData(4, 6U, 6U, 7U, 7U)]
		[InlineData(6, 4U, 6U, 7U, 7U)]
		[InlineData(4, 4U, 4U, 5U, 5U)]
		[InlineData(4, 0x20U, 0x20U, 0x21U, 0x21U)]
		public void ChunkListHasAGapIfTheVirtualSizeIsNotTheFileLength(int length, uint virtualSize, uint expectedOffset, uint expectedFileLength, uint expectedVirtualSize) {
			var data = new byte[length];
			data[0] = data[length - 1] = 0xFF;
			var a = new DataReaderChunk(ByteArrayDataReaderFactory.CreateReader(data), virtualSize);
			var b = new ByteArrayChunk([1]);
			var list = new ChunkList<IChunk>();
			list.Add(a, 1);
			list.Add(b, 1);
			list.SetOffset((FileOffset)0x200, (RVA)0x2000);
			Assert.Equal(((FileOffset)(0x200 + expectedOffset), (RVA)(0x2000 + expectedOffset)), (b.FileOffset, b.RVA));
			Assert.Equal((expectedFileLength, expectedVirtualSize), (list.GetFileLength(), list.GetVirtualSize()));
			var expected = new byte[expectedFileLength];
			data.CopyTo(expected, 0);
			expected[expectedOffset] = 1;
			Assert.Equal(expected, WriteChunk(list));

			list = new ChunkList<IChunk>();
			list.Add(a, 1);
			list.SetOffset((FileOffset)0x200, (RVA)0x2000);
			Assert.Equal(((uint)length, virtualSize), (list.GetFileLength(), list.GetVirtualSize()));
			Assert.Equal(data, WriteChunk(list));
		}

		// No zeros were written (or it was an OverflowException in a checked build)
		[Fact]
		public void GapInAChunkListCanHaveMoreThan2GB() {
			const uint virtualSize = 0x90000003;
			var list = new ChunkList<IChunk>();
			list.Add(new DataReaderChunk(ByteArrayDataReaderFactory.CreateReader([1, 2, 3, 4]), virtualSize), 1);
			list.Add(new ByteArrayChunk([5]), 1);
			list.SetOffset((FileOffset)0x200, (RVA)0x2000);
			var stream = new NonZeroStream();
			list.VerifyWriteTo(new DataWriter(stream));
			Assert.Equal(virtualSize + 1, stream.Length);
			Assert.Equal([(0, 1), (1, 2), (2, 3), (3, 4), (virtualSize, 5)], stream.Bytes);
		}

		// Only keeps the bytes that aren't 0
		sealed class NonZeroStream : Stream {
			public readonly List<(long, byte)> Bytes = [];
			long length;

			public override bool CanRead => false;
			public override bool CanSeek => true;
			public override bool CanWrite => true;
			public override long Length => length;
			public override long Position { get; set; }
			public override void Flush() { }
			public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
			public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
			public override void SetLength(long value) => throw new NotSupportedException();
			public override void Write(byte[] buffer, int offset, int count) {
				for (int i = 0; i < count; i++) {
					if (buffer[offset + i] != 0)
						Bytes.Add((Position + i, buffer[offset + i]));
				}
				Position += count;
				length = Math.Max(length, Position);
			}
		}

		// The strings are UTF-8 in the file
		[Fact]
		public void ImportedNamesCanHaveNonAsciiChars() {
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class C { }").Image);
			var options = new ModuleWriterOptions(module);
			options.WriterEvent += (sender, e) => {
				if (e.Event == ModuleWriterEvent.ChunksCreated) {
					((ModuleWriter)e.Writer).ImportDirectory.DllToImport = "\u00E9.dll";
					((ModuleWriter)e.Writer).ImportDirectory.EntryPointName = "\u4E2D";
				}
			};
			var stream = new MemoryStream();
			module.Write(stream, options);

			var peImage = new dnlib.PE.PEImage(stream.ToArray());
			// IMAGE_IMPORT_DESCRIPTOR: OriginalFirstThunk is at offset 0, Name is at offset 12
			var descriptor = peImage.CreateReader(peImage.ImageNTHeaders.OptionalHeader.DataDirectories[1].VirtualAddress);
			uint lookupTable = descriptor.ReadUInt32();
			descriptor.Position = 12;
			Assert.Equal("\u00E9.dll", peImage.CreateReader((RVA)descriptor.ReadUInt32()).TryReadZeroTerminatedUtf8String());
			uint hintName = peImage.CreateReader((RVA)lookupTable).ReadUInt32();
			Assert.Equal("\u4E2D", peImage.CreateReader((RVA)(hintName + 2)).TryReadZeroTerminatedUtf8String());
		}

		// A chunk that writes fewer bytes than its length
		sealed class ShortChunk : IChunk {
			public FileOffset FileOffset => 0;
			public RVA RVA => 0;
			public void SetOffset(FileOffset offset, RVA rva) { }
			public uint GetFileLength() => 4;
			public uint GetVirtualSize() => 4;
			public uint CalculateAlignment() => 0;
			public void WriteTo(DataWriter writer) => writer.WriteByte(1);
		}

		// VerifyWriteTo() checks that a chunk wrote as many bytes as it said it would
		[Fact]
		public void AChunkThatWritesFewerBytesThanItsLengthIsAnError() {
			var ex = Assert.Throws<IOException>(() => WriteChunk(new ShortChunk()));
			Assert.Contains(nameof(ShortChunk), ex.Message, StringComparison.Ordinal);
		}

		[Fact]
		public void DataWriterNeedsAStream() =>
			Assert.Throws<ArgumentNullException>(() => new DataWriter(null!));

		// A compressed UInt32 has at most 29 bits and a compressed Int32 is between -2^28 and 2^28-1
		[Fact]
		public void ValuesThatCanNotBeCompressedAreAnError() {
			var writer = new DataWriter(new MemoryStream());
			Assert.Throws<ArgumentOutOfRangeException>(() => writer.WriteCompressedUInt32(0x20000000));
			Assert.Throws<ArgumentOutOfRangeException>(() => writer.WriteCompressedInt32(0x10000000));
			Assert.Throws<ArgumentOutOfRangeException>(() => writer.WriteCompressedInt32(-0x10000001));
			Assert.Throws<ArgumentOutOfRangeException>(() => DataWriter.GetCompressedUInt32Length(0x20000000));
			Assert.Equal(4, DataWriter.GetCompressedUInt32Length(0x1FFFFFFF));
		}

		// Chunks can be added to and removed from a list until its offset is set. Removing a chunk that isn't
		// in the list returns null.
		[Fact]
		public void ChunkListCanOnlyBeChangedBeforeItsOffsetIsSet() {
			var a = new ByteArrayChunk([1, 2]);
			var b = new ByteArrayChunk([3]);
			var list = new ChunkList<ByteArrayChunk>();
			list.Add(a, 4);
			list.Add(null, 4);
			Assert.Equal(4U, list.Remove(a));
			Assert.Null(list.Remove(a));
			Assert.Null(list.Remove(null));
			list.Add(b, 4);
			list.SetOffset((FileOffset)0x200, (RVA)0x2000);
			Assert.Equal(new byte[] { 3 }, WriteChunk(list));
			Assert.Throws<InvalidOperationException>(() => list.Add(a, 4));
			Assert.Throws<InvalidOperationException>(() => list.Remove(b));

			var unique = new UniqueChunkList<ByteArrayChunk>();
			Assert.Null(unique.Add(null, 4));
			// The same data with the same alignment is only added once
			Assert.Same(a, unique.Add(a, 4));
			Assert.Same(a, unique.Add(new ByteArrayChunk([1, 2]), 4));
			Assert.Equal(new byte[] { 1, 2 }, a.Data);
			unique.SetOffset((FileOffset)0x200, (RVA)0x2000);
			Assert.Equal(new byte[] { 1, 2 }, WriteChunk(unique));
			Assert.Throws<InvalidOperationException>(() => unique.Add(b, 4));
		}

		// The data of a DataReaderChunk can be replaced, but only by data of the same size once its offset is set
		[Fact]
		public void DataOfADataReaderChunkCanOnlyBeReplacedByDataOfTheSameSizeAfterSetOffset() {
			var chunk = new DataReaderChunk(ByteArrayDataReaderFactory.CreateReader([1, 2]));
			chunk.SetData(ByteArrayDataReaderFactory.CreateReader([3, 4, 5]));
			Assert.Equal((3U, 3U), (chunk.GetFileLength(), chunk.GetVirtualSize()));
			chunk.SetOffset((FileOffset)0x200, (RVA)0x2000);
			chunk.SetData(ByteArrayDataReaderFactory.CreateReader([6, 7, 8]));
			Assert.Throws<InvalidOperationException>(() => chunk.SetData(ByteArrayDataReaderFactory.CreateReader([1])));
			Assert.Equal(new byte[] { 6, 7, 8 }, WriteChunk(chunk));
		}

		// Method bodies with the same bytes are shared if sharing is enabled; a body can be removed until the
		// offsets are set
		[Fact]
		public void MethodBodiesCanBeSharedAndRemoved() {
			var tiny = new MethodBody([0x0A, 0x2A]);
			var fatCode = new byte[] { 0x13, 0x30, 0x08, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x2A };
			var fat = new MethodBody(fatCode, null);
			Assert.Same(tiny.Code, tiny.Code);
			Assert.Equal(new byte[] { 0x0A, 0x2A }, tiny.Code);
			Assert.Null(fat.ExtraSections);
			Assert.True(fat.IsFat);
			Assert.False(tiny.Equals("not a body"));

			var chunks = new MethodBodyChunks(shareBodies: true);
			Assert.Same(tiny, chunks.Add(tiny));
			Assert.Same(tiny, chunks.Add(new MethodBody([0x0A, 0x2A])));
			Assert.Equal((uint)tiny.GetApproximateSizeOfMethodBody(), chunks.SavedBytes);
			Assert.Same(fat, chunks.Add(fat));
			var removed = new MethodBody([0x06, 0x2A]);
			chunks.Add(removed);
			Assert.True(chunks.Remove(removed));
			Assert.False(chunks.Remove(removed));
			Assert.Throws<ArgumentNullException>(() => chunks.Remove(null!));
			// Found by mutation testing: removing a fat body wasn't tested
			var removedFat = new MethodBody([0x13, 0x30, 0x08, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00], null);
			Assert.Same(removedFat, chunks.Add(removedFat));
			Assert.True(chunks.Remove(removedFat));
			Assert.False(chunks.Remove(removedFat));

			chunks.SetOffset((FileOffset)0x200, (RVA)0x2000);
			Assert.Equal((FileOffset)0x200, chunks.FileOffset);
			Assert.Equal((RVA)0x2000, chunks.RVA);
			// The tiny bodies are first, a fat body is 4-byte aligned
			Assert.Equal((RVA)0x2000, tiny.RVA);
			Assert.Equal((RVA)0x2004, fat.RVA);
			Assert.Equal(fat.GetFileLength(), fat.GetVirtualSize());
			Assert.Equal(0U, fat.CalculateAlignment());
			Assert.Throws<InvalidOperationException>(() => chunks.Add(removed));
			Assert.Throws<InvalidOperationException>(() => chunks.Remove(tiny));
		}

		// A body that was removed can't be shared with a body that's added later: it isn't written
		[Theory, InlineData(false), InlineData(true)]
		public void ABodyThatIsAddedAfterAnEqualBodyWasRemovedIsWritten(bool isFat) {
			MethodBody Create() => isFat ?
				new([0x13, 0x30, 0x08, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x2A], null) :
				new([0x06, 0x2A]);
			var chunks = new MethodBodyChunks(shareBodies: true);
			var removed = chunks.Add(Create());
			Assert.True(chunks.Remove(removed));
			var added = Create();

			Assert.Same(added, chunks.Add(added));
			Assert.Same(added, chunks.Add(Create()));
			chunks.SetOffset((FileOffset)0x200, (RVA)0x2000);
			Assert.Equal((RVA)0x2000, added.RVA);
			Assert.Equal(added.GetFileLength(), chunks.GetFileLength());
		}

		[Fact]
		public void AnEqualBodyIsNotRemovedIfBodiesAreNotShared() {
			var chunks = new MethodBodyChunks(shareBodies: false);
			var first = chunks.Add(new MethodBody([0x06, 0x2A]));
			var second = chunks.Add(new MethodBody([0x06, 0x2A]));
			Assert.NotSame(first, second);

			Assert.True(chunks.Remove(second));

			chunks.SetOffset((FileOffset)0x200, (RVA)0x2000);
			Assert.Equal((RVA)0x2000, first.RVA);
			Assert.Equal((RVA)0, second.RVA);
		}

		// The relocations are grouped by 4KB page: each page has a block with its RVA, the block size and an
		// entry per relocation (padded to an even number of entries)
		[Fact]
		public void RelocationsAreGroupedByPage() {
			var relocs = new RelocDirectory(Machine.I386);
			relocs.Add((RVA)0x2004);
			relocs.Add((RVA)0x3008);
			relocs.Add(null, 0x2010);
			relocs.SetOffset((FileOffset)0x400, (RVA)0x4000);
			Assert.Equal((FileOffset)0x400, relocs.FileOffset);
			Assert.Equal(new byte[] {
				0x00, 0x20, 0x00, 0x00, 0x0C, 0x00, 0x00, 0x00, 0x04, 0x30, 0x10, 0x30,
				0x00, 0x30, 0x00, 0x00, 0x0C, 0x00, 0x00, 0x00, 0x08, 0x30, 0x00, 0x00,
			}, WriteChunk(relocs));
			Assert.Throws<InvalidOperationException>(() => relocs.Add((RVA)0x2000));
			Assert.Throws<InvalidOperationException>(() => relocs.Add(null, 0x2000));
		}

		// .NET resources and debug directory entries can only be added before the offsets are set
		[Fact]
		public void ResourcesAndDebugEntriesCanOnlyBeAddedBeforeSetOffset() {
			var resources = new NetResources(8);
			resources.Add(ByteArrayDataReaderFactory.CreateReader([1, 2, 3]));
			resources.SetOffset((FileOffset)0x200, (RVA)0x2000);
			Assert.Throws<InvalidOperationException>(() => resources.Add(ByteArrayDataReaderFactory.CreateReader([1])));

			var debugDir = new DebugDirectory();
			var entry = debugDir.Add([1, 2, 3, 4]);
			Assert.Equal(new byte[] { 1, 2, 3, 4 }, ((ByteArrayChunk)entry.Chunk).Data);
			debugDir.SetOffset((FileOffset)0x200, (RVA)0x2000);
			Assert.Throws<InvalidOperationException>(() => debugDir.Add([1]));
		}

		// The section alignment and the file alignment must be powers of two and the file alignment can't be
		// bigger than the section alignment
		[Theory]
		[InlineData(0x2000U, 0x300U)]
		[InlineData(0x3000U, 0x200U)]
		[InlineData(0x200U, 0x1000U)]
		public void InvalidPEAlignmentIsAnError(uint sectionAlignment, uint fileAlignment) {
			var ex = Assert.Throws<ModuleWriterException>(() => new PEHeaders(new PEHeadersOptions { SectionAlignment = sectionAlignment, FileAlignment = fileAlignment }));
			Assert.Contains("Invalid PE alignment", ex.Message, StringComparison.Ordinal);
		}

		// The default PE headers have the default alignments
		[Fact]
		public void DefaultPEHeadersHaveTheDefaultAlignments() {
			var headers = new PEHeaders();
			Assert.Equal(0x2000U, headers.SectionAlignment);
			Assert.Equal(0x200U, headers.FileAlignment);
			headers.PESections = new PESection[0];
			headers.SetOffset((FileOffset)0, (RVA)0);
			Assert.Equal((FileOffset)0, headers.FileOffset);
			Assert.Equal((RVA)0, headers.RVA);
		}

		// The section characteristics tell what's in the section
		[Fact]
		public void ASectionsCharacteristicsSayWhatIsInIt() {
			var text = new PESection(".text", 0x60000020);
			Assert.True(text.IsCode);
			Assert.False(text.IsInitializedData);
			Assert.False(text.IsUninitializedData);
			var bss = new PESection(".bss", 0xC0000080);
			Assert.False(bss.IsCode);
			Assert.True(bss.IsUninitializedData);
			Assert.True(new PESection(".data", 0xC0000040).IsInitializedData);
		}

		// The metadata header and the heaps are chunks too
		[Fact]
		public void MetadataHeaderAndHeapsAreChunks() {
			var header = new MetadataHeader();
			header.Heaps = new IHeap[0];
			header.SetOffset((FileOffset)0x200, (RVA)0x2000);
			Assert.Equal((FileOffset)0x200, header.FileOffset);
			Assert.Equal((RVA)0x2000, header.RVA);
			Assert.Equal(header.GetFileLength(), header.GetVirtualSize());
			Assert.Equal(0U, header.CalculateAlignment());
			Assert.Equal(header.GetFileLength(), (uint)WriteChunk(header).Length);

			var blob = new BlobHeap();
			blob.Add([1, 2, 3]);
			blob.SetOffset((FileOffset)0x300, (RVA)0x3000);
			Assert.Equal((RVA)0x3000, blob.RVA);
			Assert.Equal(8U, blob.GetVirtualSize());
			Assert.Equal(0U, blob.CalculateAlignment());
			Assert.Equal("#Blob", blob.ToString());
			Assert.Equal(new byte[] { 0, 3, 1, 2, 3, 0, 0, 0 }, WriteChunk(blob));
		}

		// A body with exception handlers near the end of the address space. The end of the body was calculated with 32 bits: it was
		// an OverflowException in a checked build instead of the writer's "too big" error.
		[Theory]
		[InlineData(0x2000U, 13 + 3 + 4)]
		[InlineData(0x2003U, 13 + 0 + 4)]
		[InlineData(0xFFFFFFF0U, 13 + 3 + 4)]
		[InlineData(0xFFFFFFFCU, 13 + 3 + 4)]
		public void LengthOfABodyWithExtraSections(uint rva, int expectedLength) {
			var code = new byte[] { 0x1B, 0x30, 8, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0x2A };
			var body = new MethodBody(code, [1, 4, 0, 0]);
			Assert.True(body.CanReuse((RVA)rva, (uint)expectedLength));
			Assert.False(body.CanReuse((RVA)rva, (uint)expectedLength - 1));
			body.SetOffset((FileOffset)0x200, (RVA)rva);
			Assert.Equal((uint)expectedLength, body.GetFileLength());
			Assert.Equal(expectedLength, WriteChunk(body).Length);

			var chunks = new MethodBodyChunks(shareBodies: false);
			chunks.Add(new MethodBody(code, [1, 4, 0, 0]));
			if (rva < 0x80000000)
				chunks.SetOffset((FileOffset)0x200, (RVA)rva);
			else
				Assert.Throws<ModuleWriterException>(() => chunks.SetOffset((FileOffset)0x200, (RVA)rva));
		}

		// It wrapped around (or it was an OverflowException in a checked build)
		[Fact]
		public void SavedBytesIsLimitedTo32Bits() {
			var chunks = new MethodBodyChunks(shareBodies: true);
			typeof(MethodBodyChunks).GetProperty(nameof(MethodBodyChunks.SavedBytes))!.SetValue(chunks, uint.MaxValue - 1, null);
			chunks.Add(new MethodBody([0x0A, 0x2A]));
			chunks.Add(new MethodBody([0x0A, 0x2A]));
			Assert.Equal(uint.MaxValue, chunks.SavedBytes);
		}
	}
}
