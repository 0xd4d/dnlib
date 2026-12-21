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

		// Null is the empty blob or the empty string
		[Fact]
		public void NullIsAddedAsTheEmptyBlobOrString() {
			var blob = new BlobHeap();
			uint emptyBlob = blob.Create(null!);
			Assert.NotEqual(0U, emptyBlob);
			Assert.Equal(1U, blob.GetRawLength() - emptyBlob);

			var us = new USHeap();
			uint emptyString = us.Add(null);
			Assert.Equal(emptyString, us.Add(string.Empty));
		}

		// An offset in #US has 24 bits (it's in a token), a string can't start at a bigger offset
		[Fact]
		public void TheUSHeapCanNotBeBiggerThan16MB() {
			var us = new USHeap();
			Assert.Equal(1U, us.Add(new string('a', 0x800000)));
			var exception = Assert.Throws<ModuleWriterException>(() => us.Add("b"));
			Assert.Contains("#US heap is too big", exception.Message, StringComparison.Ordinal);
		}

		// The #Pdb stream has the PDB ID (20 bytes), the entry point and the rows of the referenced tables of the
		// module. Which tables are referenced must be set before its size is known, and can't change after that.
		[Fact]
		public void ThePdbHeapNeedsTheReferencedTablesBeforeItsSizeIsKnown() {
			var heap = new PdbHeap();
			Assert.Equal("#Pdb", heap.Name);
			Assert.Equal(new byte[20], heap.PdbId);
			Assert.Equal(0U, heap.EntryPoint);
			heap.EntryPoint = 0x06000001;
			Assert.Equal(0x06000001U, heap.EntryPoint);
			Assert.Throws<InvalidOperationException>(() => heap.ReferencedTypeSystemTables);
			Assert.Throws<InvalidOperationException>(() => heap.GetRawLength());

			// Two tables: two row counts
			heap.ReferencedTypeSystemTables = (1UL << (int)Table.TypeDef) | (1UL << (int)Table.Method);
			Assert.Equal((1UL << (int)Table.TypeDef) | (1UL << (int)Table.Method), heap.ReferencedTypeSystemTables);
			Assert.Equal(20U + 4 + 8 + 2 * 4, heap.GetRawLength());

			heap.SetReadOnly();
			Assert.Throws<InvalidOperationException>(() => heap.ReferencedTypeSystemTables = 0);
		}

		// The tables heap is the #~ stream (#- if it has deleted rows). Its flags say which heaps are big
		// (their offsets are 4 bytes).
		[Fact]
		public void TheTablesHeapsPropertiesAreItsNameAndItsFlags() {
			var tables = new TablesHeap(null!, null);
			Assert.False(tables.IsEmpty);
			Assert.Equal("#~", tables.Name);
			Assert.Equal("#~", tables.ToString());
			tables.HasDeletedRows = true;
			Assert.True(tables.HasDeletedRows);
			Assert.Equal("#-", tables.Name);

			tables.BigStrings = true;
			tables.BigGuid = true;
			tables.BigBlob = true;
			Assert.True(tables.BigStrings);
			Assert.True(tables.BigGuid);
			Assert.True(tables.BigBlob);
			Assert.Equal(0U, tables.CalculateAlignment());
			Assert.Equal(tables.GetFileLength(), tables.GetVirtualSize());
			tables.SetOffset((FileOffset)0x200, (RVA)0x2000);
			Assert.Equal((FileOffset)0x200, tables.FileOffset);
			Assert.Equal((RVA)0x2000, tables.RVA);
		}

		// A #GUID heap bigger than 64KB (4096 GUIDs) is big: the module's GUID columns are 4 bytes
		[Fact]
		public void AGuidHeapWithMoreThan4095GuidsIsBig() {
			var created = new CreatedModule();
			var mvid = Guid.NewGuid();
			created.Module.Mvid = mvid;
			var options = new ModuleWriterOptions(created.Module);
			options.WriterEvent += (sender, e) => {
				if (e.Event == ModuleWriterEvent.MDEndCreateTables) {
					for (int i = 0; i < 4096; i++)
						e.Writer.Metadata.GuidHeap.Add(Guid.NewGuid());
				}
			};
			var stream = new MemoryStream();

			created.Module.Write(stream, options);

			using (var module = ModuleDefMD.Load(stream.ToArray())) {
				Assert.True(module.TablesStream.HasBigGUID);
				Assert.False(module.TablesStream.HasBigStrings);
				Assert.Equal(mvid, module.Mvid);
			}
		}

		// The name of a stream in the metadata header has at most 32 bytes, with its NUL byte. Fixed in this commit: a
		// longer name threw while the metadata header was being written. Now it's an error, and if errors are
		// ignored, the name is truncated.
		[Theory]
		[InlineData(31, true)]
		[InlineData(32, false)]
		[InlineData(40, false)]
		public void AHeapNameHasAtMost31Chars(int length, bool canBeWritten) {
			var created = new CreatedModule();
			var name = "#" + new string('a', length - 1);
			var options = new ModuleWriterOptions(created.Module);
			options.MetadataOptions.CustomHeaps.Add(new DataReaderHeap(name, ByteArrayDataReaderFactory.CreateReader(new byte[] { 1, 2, 3, 4 })));
			var stream = new MemoryStream();

			if (!canBeWritten) {
				var exception = Assert.Throws<ModuleWriterException>(() => created.Module.Write(stream, options));
				Assert.Contains("has more than 31 bytes", exception.Message, StringComparison.Ordinal);
				Assert.Equal(0, stream.Length);
				options.Logger = DummyLogger.NoThrowInstance;
				created.Module.Write(stream, options);
			}
			else
				created.Module.Write(stream, options);
			var expectedName = name.Substring(0, Math.Min(name.Length, 31));
			using (var module = ModuleDefMD.Load(stream.ToArray())) {
				var heap = module.Metadata.AllStreams.Single(a => a.Name == expectedName);
				Assert.Equal(new byte[] { 1, 2, 3, 4 }, heap.CreateReader().ReadRemainingBytes());
				// The other streams are read at the right offsets
				Assert.NotNull(CreatedModule.GetType(module));
			}
			using (var peReader = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(stream.ToArray()))) {
				var mdReader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(peReader);
				Assert.NotEmpty(mdReader.TypeDefinitions);
			}
		}

		// The reader reads each byte of a heap name as one char. Fixed in this commit: the writer wrote the name with
		// Encoding.ASCII, so a byte >= 0x80 was written as '?' (eg. a stream with a UTF-8 name).
		[Fact]
		public void AHeapNameKeepsItsBytes() {
			// "#é" in UTF-8 is 23 C3 A9, the reader reads it as "#\u00C3\u00A9"
			const string name = "#\u00C3\u00A9";
			var created = new CreatedModule();
			var options = new ModuleWriterOptions(created.Module);
			options.MetadataOptions.CustomHeaps.Add(new DataReaderHeap(name, ByteArrayDataReaderFactory.CreateReader(new byte[4])));
			var stream = new MemoryStream();
			created.Module.Write(stream, options);
			AssertHeapName(stream.ToArray());

			// The custom stream is copied with the same name
			using (var module = ModuleDefMD.Load(stream.ToArray())) {
				var options2 = new ModuleWriterOptions(module);
				options2.MetadataOptions.PreserveHeapOrder(module, addCustomHeaps: true);
				var stream2 = new MemoryStream();
				module.Write(stream2, options2);
				AssertHeapName(stream2.ToArray());
			}

			static void AssertHeapName(byte[] image) {
				using (var module = ModuleDefMD.Load(image))
					Assert.Contains(module.Metadata.AllStreams, a => a.Name == name);
				Assert.True(IndexOf(image, new byte[] { 0x23, 0xC3, 0xA9, 0 }) >= 0);
			}
		}

		static int IndexOf(byte[] data, byte[] value) {
			for (int i = 0; i + value.Length <= data.Length; i++) {
				if (data.Skip(i).Take(value.Length).SequenceEqual(value))
					return i;
			}
			return -1;
		}

		// A char that can't be one byte is an error, and if errors are ignored, it's written as '?'
		[Fact]
		public void AHeapNameWithACharGreaterThan0xFFIsAnError() {
			var created = new CreatedModule();
			var options = new ModuleWriterOptions(created.Module);
			options.MetadataOptions.CustomHeaps.Add(new DataReaderHeap("#\u0100x", ByteArrayDataReaderFactory.CreateReader(new byte[4])));
			var exception = Assert.Throws<ModuleWriterException>(() => created.Module.Write(new MemoryStream(), options));
			Assert.Contains("char > 0xFF", exception.Message, StringComparison.Ordinal);

			options.Logger = DummyLogger.NoThrowInstance;
			var stream = new MemoryStream();
			created.Module.Write(stream, options);
			using (var module = ModuleDefMD.Load(stream.ToArray()))
				Assert.Contains(module.Metadata.AllStreams, a => a.Name == "#?x");
		}

		// Add() returns the rid of the first equal row. The writer only uses Create() to add rows to some
		// tables (eg. Method), and those tables only create the dictionary Add() needs when it's called.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void AddReturnsTheFirstEqualRowIfThereIsOne(bool tableWithoutAddCalls) {
			var tables = new TablesHeap(null!, null);
			if (tableWithoutAddCalls) {
				var table = tables.FieldTable;
				Assert.Equal(1U, table.Create(new RawFieldRow(1, 2, 3)));
				Assert.Equal(2U, table.Create(new RawFieldRow(4, 5, 6)));
				Assert.Equal(3U, table.Create(new RawFieldRow(1, 2, 3)));
				Assert.Equal(1U, table.Add(new RawFieldRow(1, 2, 3)));
				Assert.Equal(2U, table.Add(new RawFieldRow(4, 5, 6)));
				Assert.Equal(4U, table.Add(new RawFieldRow(7, 8, 9)));
				Assert.Equal(4U, table.Add(new RawFieldRow(7, 8, 9)));
				Assert.Equal(5U, table.Create(new RawFieldRow(10, 11, 12)));
				Assert.Equal(5U, table.Add(new RawFieldRow(10, 11, 12)));
				Assert.Equal(5, table.Rows);

				// A changed row is found by its new value after ReAddRows()
				table[2] = new RawFieldRow(40, 50, 60);
				table.ReAddRows();
				Assert.Equal(2U, table.Add(new RawFieldRow(40, 50, 60)));
				Assert.Equal(6U, table.Add(new RawFieldRow(4, 5, 6)));

				table.Reset();
				Assert.Equal(1U, table.Add(new RawFieldRow(4, 5, 6)));
				Assert.Equal(1U, table.Add(new RawFieldRow(4, 5, 6)));
			}
			else {
				var table = tables.TypeRefTable;
				Assert.Equal(1U, table.Create(new RawTypeRefRow(1, 2, 3)));
				Assert.Equal(2U, table.Create(new RawTypeRefRow(4, 5, 6)));
				Assert.Equal(3U, table.Create(new RawTypeRefRow(1, 2, 3)));
				Assert.Equal(1U, table.Add(new RawTypeRefRow(1, 2, 3)));
				Assert.Equal(2U, table.Add(new RawTypeRefRow(4, 5, 6)));
				Assert.Equal(4U, table.Add(new RawTypeRefRow(7, 8, 9)));
				Assert.Equal(4U, table.Add(new RawTypeRefRow(7, 8, 9)));
				Assert.Equal(5U, table.Create(new RawTypeRefRow(10, 11, 12)));
				Assert.Equal(5U, table.Add(new RawTypeRefRow(10, 11, 12)));
				Assert.Equal(5, table.Rows);

				// A changed row is only found by its new value after ReAddRows(): the token preserving
				// writer needs that
				table[2] = new RawTypeRefRow(40, 50, 60);
				Assert.Equal(2U, table.Add(new RawTypeRefRow(4, 5, 6)));
				Assert.Equal(6U, table.Add(new RawTypeRefRow(40, 50, 60)));
				table.ReAddRows();
				Assert.Equal(2U, table.Add(new RawTypeRefRow(40, 50, 60)));
				Assert.Equal(7U, table.Add(new RawTypeRefRow(4, 5, 6)));

				table.Reset();
				Assert.Equal(1U, table.Add(new RawTypeRefRow(4, 5, 6)));
				Assert.Equal(1U, table.Add(new RawTypeRefRow(4, 5, 6)));
			}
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
			Assert.Contains("contains a NUL byte", ex.Message, StringComparison.Ordinal);
			Assert.Contains("Name\\0Rest", ex.Message, StringComparison.Ordinal);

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
