// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.IO;
using dnlib.PE;
using dnlib.Tests.IO;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// Edge cases of the headers of the metadata that the other tests of the reader don't see, because the file
	/// is still read: what the header of the tables stream says if the file is read like the CLR or like Mono
	/// (flags, the version, tables that the CLR doesn't know, row counts with more than 24 bits, sorted tables),
	/// which indexes of the <c>#GUID</c> heap exist, which stream headers are valid, and where the .NET header
	/// and the metadata are found.
	/// </summary>
	public class MetadataHeaderEdgeCaseTests {
		const string Source = @"
public static class Marker { }
public class Generic<T> { }
";
		static readonly byte[] baseImage = ClrReaderComparison.CreateBaseImage(Source);

		// The metadata of the file without the padding stream: the tests can make the other streams bigger
		static MetadataBlock CreateBlock() => new MetadataBlock(baseImage).RemoveStream(ClrReaderComparison.PaddingStreamName);

		static ModuleDefMD Load(byte[] image, CLRRuntimeReaderKind runtime) => ModuleDefMD.Load(image, new ModuleCreationOptions(runtime));

		// The header of the tables stream: 4 reserved bytes, the version (2 bytes), the flags, a reserved
		// byte, a 64-bit mask with a bit for every table that the file has, a 64-bit mask of the sorted
		// tables, and then the 32-bit row counts of the tables that the file has
		const int TablesVersionOffset = 4, TablesFlagsOffset = 6, ValidMaskOffset = 8, SortedMaskOffset = 16, RowCountsOffset = 24;

		static byte[] Insert(byte[] data, int offset, params byte[] bytes) =>
			[.. data.Take(offset), .. bytes, .. data.Skip(offset)];

		// ----- The header of the tables stream -----

		// Found by mutation testing: the padding, "delta only" and "has delete" flags are flags of the CLR. Mono
		// doesn't know them, so they aren't set if the file is read like Mono.
		[Theory]
		[InlineData(CLRRuntimeReaderKind.CLR, true)]
		[InlineData(CLRRuntimeReaderKind.Mono, false)]
		public void FlagsOfTheClrAreNotSetIfTheFileIsReadLikeMono(CLRRuntimeReaderKind runtime, bool expected) {
			var block = CreateBlock();
			var flags = MDStreamFlags.Padding | MDStreamFlags.DeltaOnly | MDStreamFlags.HasDelete;
			block.GetStream("#~").Data[TablesFlagsOffset] |= (byte)flags;

			using var module = Load(block.Write(), runtime);
			var tables = module.TablesStream;
			Assert.Equal(flags, tables.Flags);
			Assert.Equal(expected, tables.HasPadding);
			Assert.Equal(expected, tables.HasDeltaOnly);
			Assert.Equal(expected, tables.HasDelete);
			Assert.Equal("Marker", module.Find("Marker", isReflectionName: true)!.Name);
		}

		// Found by mutation testing: version 1.0 of the tables has no tables for generics. The CLR reads their row
		// counts but the tables are empty. Mono doesn't use the version: the tables have their rows.
		[Theory]
		[InlineData(CLRRuntimeReaderKind.CLR, 0)]
		[InlineData(CLRRuntimeReaderKind.Mono, 1)]
		public void TablesVersion1HasNoGenericTablesIfTheFileIsReadLikeTheClr(CLRRuntimeReaderKind runtime, uint expectedRows) {
			var block = CreateBlock();
			var tables = block.GetStream("#~");
			tables.Data[TablesVersionOffset] = 1;
			tables.Data[TablesVersionOffset + 1] = 0;

			using (var module = Load(block.Write(), runtime)) {
				Assert.Equal(0x0100, module.TablesStream.Version);
				Assert.Equal(expectedRows, module.TablesStream.GenericParamTable.Rows);
				// The last table of version 1.0 and the tables before it are read
				Assert.NotEqual(0U, module.TablesStream.AssemblyTable.Rows);
				Assert.Equal("Marker", module.Find("Marker", isReflectionName: true)!.Name);
			}
			using (var module = Load(baseImage, runtime))
				Assert.Equal(1U, module.TablesStream.GenericParamTable.Rows);
		}

		// Found by mutation testing: the CLR doesn't know the tables of a portable PDB. If the header has a row
		// count for one of them, the CLR skips it and the table is empty. Read like Mono, the table has the rows.
		[Theory]
		[InlineData(CLRRuntimeReaderKind.CLR, 0)]
		[InlineData(CLRRuntimeReaderKind.Mono, 5)]
		public void ATableOfAPortablePdbIsEmptyIfTheFileIsReadLikeTheClr(CLRRuntimeReaderKind runtime, uint expectedRows) {
			var block = CreateBlock();
			var tables = block.GetStream("#~");
			// The Document table (0x30) gets 5 rows. It's the last table of the file: its row count is the last
			// one, and its rows (zero bytes) are at the end of the stream.
			int endOfRowCounts = RowCountsOffset + 4 * CountBits(LittleEndian.ToUInt64(tables.Data, ValidMaskOffset));
			tables.Data = Insert(tables.Data, endOfRowCounts, 5, 0, 0, 0);
			tables.Data[ValidMaskOffset + (int)Table.Document / 8] |= (byte)(1 << ((int)Table.Document % 8));
			tables.Data = [.. tables.Data, .. new byte[0x40]];

			using var module = Load(block.Write(), runtime);
			Assert.Equal(expectedRows, module.TablesStream.DocumentTable.Rows);
			// The tables before it are where they were
			Assert.Equal(1U, module.TablesStream.GenericParamTable.Rows);
			Assert.Equal("Marker", module.Find("Marker", isReflectionName: true)!.Name);
		}

		static int CountBits(ulong value) {
			int count = 0;
			for (; value != 0; value >>= 1)
				count += (int)(value & 1);
			return count;
		}

		// A tables stream with one table, TypeSpec: its rows are 2 bytes, the smallest row there is
		static byte[] CreateTablesStreamWithTypeSpecRows(uint rowCountInHeader, uint rowsInStream) {
			var stream = new byte[RowCountsOffset + 4 + (long)rowsInStream * 2];
			stream[TablesVersionOffset] = 2;
			LittleEndian.GetBytes(1UL << (int)Table.TypeSpec).CopyTo(stream, ValidMaskOffset);
			LittleEndian.GetBytes(rowCountInHeader).CopyTo(stream, RowCountsOffset);
			return stream;
		}

		static TablesStream CreateTablesStream(byte[] stream, uint streamSize, CLRRuntimeReaderKind runtime) {
			var tables = new TablesStream(ByteArrayDataReaderFactory.Create(stream, filename: null), 0, new StreamHeader(0, streamSize, "#~"), runtime);
			tables.Initialize(null);
			return tables;
		}

		// Found by mutation testing: a row count has 32 bits but a token only has 24 bits for the row. The CLR uses
		// all 32 bits to find the tables, Mono only uses the low 24 bits. If the file is read like the CLR and the
		// stream has all the rows, the table has its size in the file but only the rows that a token can reference.
		// If the stream is too small for the rows, the high 8 bits are ignored like Mono does. (The stream of this
		// test has 32 MB: there's no smaller table with that many rows.)
		[Fact]
		public void ARowCountWithMoreThan24BitsIsUsedLikeTheClrIfTheRowsAreInTheStream() {
			const uint RowCount = 0x01000001, MaxRid = 0x00FFFFFF;
			var stream = CreateTablesStreamWithTypeSpecRows(RowCount, RowCount);
			uint firstRowOffset = RowCountsOffset + 4;
			// The last row that a token can reference
			LittleEndian.GetBytes((ushort)0x1234).CopyTo(stream, firstRowOffset + (MaxRid - 1) * 2);

			// The table ends at the end of the stream
			using (var tables = CreateTablesStream(stream, (uint)stream.Length, CLRRuntimeReaderKind.CLR)) {
				var table = tables.TypeSpecTable;
				Assert.Equal(MaxRid, table.Rows);
				Assert.Equal(firstRowOffset, (uint)table.StartOffset);
				Assert.Equal((uint)stream.Length, (uint)table.EndOffset);
				Assert.True(tables.TryReadTypeSpecRow(MaxRid, out var row));
				Assert.Equal(0x1234U, row.Signature);
				Assert.False(tables.TryReadTypeSpecRow(MaxRid + 1, out _));
			}

			// Mono only sees one row
			using (var tables = CreateTablesStream(stream, (uint)stream.Length, CLRRuntimeReaderKind.Mono)) {
				Assert.Equal(1U, tables.TypeSpecTable.Rows);
				Assert.Equal(firstRowOffset + 2, (uint)tables.TypeSpecTable.EndOffset);
			}

			// A byte is missing: the CLR doesn't load the file, dnlib reads it like Mono
			using (var tables = CreateTablesStream(stream, (uint)stream.Length - 1, CLRRuntimeReaderKind.CLR)) {
				Assert.Equal(1U, tables.TypeSpecTable.Rows);
				Assert.Equal(firstRowOffset + 2, (uint)tables.TypeSpecTable.EndOffset);
			}
		}

		// Found by mutation testing: the header has a bit for every table that says whether it's sorted. Mono
		// doesn't use the bits, every table is sorted. Only the 64 tables that have a bit can be sorted.
		[Theory]
		[InlineData(CLRRuntimeReaderKind.CLR)]
		[InlineData(CLRRuntimeReaderKind.Mono)]
		public void ATableIsSortedIfItsBitInTheHeaderIsSetOrTheFileIsReadLikeMono(CLRRuntimeReaderKind runtime) {
			// The first table isn't sorted, the last one of the 64 tables is
			const ulong SortedMask = 0xD555555555555554;
			var block = CreateBlock();
			LittleEndian.GetBytes(SortedMask).CopyTo(block.GetStream("#~").Data, SortedMaskOffset);

			using var module = Load(block.Write(), runtime);
			var tables = module.TablesStream;
			bool isMono = runtime == CLRRuntimeReaderKind.Mono;
			Assert.Equal(isMono ? ulong.MaxValue : SortedMask, tables.SortedMask);
			foreach (var table in tables.MDTables) {
				bool expected = isMono || (SortedMask & (1UL << (int)table.Table)) != 0;
				Assert.True(expected == tables.IsSorted(table), $"Table {table.Table}");
			}

			var tableInfo = tables.ModuleTable.TableInfo;
			Assert.Equal(isMono, tables.IsSorted(new MDTable((Table)0, 1, tableInfo)));
			Assert.True(tables.IsSorted(new MDTable((Table)63, 1, tableInfo)));
			Assert.False(tables.IsSorted(new MDTable((Table)64, 1, tableInfo)));
			Assert.False(tables.IsSorted(new MDTable((Table)65, 1, tableInfo)));
			Assert.False(tables.IsSorted(new MDTable((Table)255, 1, tableInfo)));
		}

		// Found by mutation testing: there are no tables after the last table of a portable PDB
		[Fact]
		public void TheTableAfterTheLastOneDoesNotExist() {
			using var module = Load(baseImage, CLRRuntimeReaderKind.CLR);
			var tables = module.TablesStream;
			Assert.True(tables.HasTable(Table.CustomDebugInformation));
			Assert.NotNull(tables.Get(Table.CustomDebugInformation));
			Assert.False(tables.HasTable(Table.CustomDebugInformation + 1));
			Assert.Null(tables.Get(Table.CustomDebugInformation + 1));
		}

		// Found by mutation testing: a tables stream that is created by its constructor reads the columns with the
		// sizes that the header and the row counts give them, like the tables stream of the metadata
		[Fact]
		public void ATablesStreamThatIsInitializedByTheCallerHasTheColumnSizesOfTheFile() {
			using var module = Load(baseImage, CLRRuntimeReaderKind.CLR);
			var expected = module.TablesStream;
			uint metadataOffset = (uint)module.Metadata.PEImage.ToFileOffset(module.Metadata.ImageCor20Header.Metadata.VirtualAddress);

			using var tables = new TablesStream(module.Metadata.PEImage.DataReaderFactory, metadataOffset, expected.StreamHeader!);
			tables.Initialize(null);

			Assert.False(expected.HasBigStrings);
			for (int i = 0; i < expected.MDTables.Length; i++) {
				Assert.Equal(expected.MDTables[i].RowSize, tables.MDTables[i].RowSize);
				Assert.Equal(expected.MDTables[i].Rows, tables.MDTables[i].Rows);
				Assert.Equal(expected.MDTables[i].StartOffset, tables.MDTables[i].StartOffset);
			}
			// The name of the module is an offset in the #Strings heap with 2 bytes
			Assert.Equal(2, tables.ModuleTable.Columns[1].Size);
			Assert.True(tables.TryReadModuleRow(1, out var row));
			Assert.Equal(module.Name, module.StringsStream.ReadNoNull(row.Name));
		}

		// ----- Streams -----

		// A reader factory that counts the streams that want to know when their reader must be created again
		sealed class CountingReaderFactory : DataReaderFactory {
			readonly DataReaderFactory factory;
			public CountingReaderFactory(byte[] data) => factory = ByteArrayDataReaderFactory.Create(data, filename: null);
			public override string? Filename => null;
			public override uint Length => factory.Length;
			public override DataReader CreateReader(uint offset, uint length) => factory.CreateReader(offset, length);
			public override event EventHandler? DataReaderInvalidated;
			public int Listeners => DataReaderInvalidated?.GetInvocationList().Length ?? 0;
			public void InvalidateReaders() => DataReaderInvalidated?.Invoke(this, EventArgs.Empty);
			public override void Dispose() { }
		}

		// Found by mutation testing: a stream creates its reader again when the factory says that the readers are
		// invalid (eg. memory mapped I/O was disabled). A disposed stream isn't told anymore and has no header.
		[Fact]
		public void ADisposedStreamNoLongerListensToItsReaderFactory() {
			var data = CreateTablesStreamWithTypeSpecRows(3, 3);
			var factory = new CountingReaderFactory(data);
			var tables = new TablesStream(factory, 0, new StreamHeader(0, (uint)data.Length, "#~"));
			tables.Initialize(null);
			var guids = new GuidStream(factory, 0, new StreamHeader(0, 16, "#GUID"));
			var streams = new DotNetStream[] { tables, guids };

			Assert.Equal(2, factory.Listeners);
			factory.InvalidateReaders();
			Assert.Equal(3U, tables.TypeSpecTable.Rows);
			Assert.True(tables.TryReadTypeSpecRow(3, out _));
			Assert.All(streams, a => Assert.Equal((uint)a.StreamHeader!.StreamSize, a.StreamLength));

			tables.Dispose();
			Assert.Equal(1, factory.Listeners);
			guids.Dispose();
			Assert.Equal(0, factory.Listeners);
			factory.InvalidateReaders();
			Assert.All(streams, a => Assert.Null(a.StreamHeader));
			Assert.All(streams, a => Assert.Equal("", a.Name));
		}

		static readonly Guid[] guids = [
			new Guid("11111111-1111-1111-1111-111111111111"),
			new Guid("22222222-2222-2222-2222-222222222222"),
			new Guid("33333333-3333-3333-3333-333333333333"),
		];

		// A file with 8 bytes, three GUIDs and some more bytes. The #GUID heap starts at the first GUID.
		const int GuidHeapOffset = 8;
		static GuidStream CreateGuidStream(uint heapSize, int fileSize = GuidHeapOffset + 3 * 16 + 8) {
			var file = new byte[GuidHeapOffset].Concat(guids.SelectMany(a => a.ToByteArray())).Concat(new byte[8]).Take(fileSize).ToArray();
			Assert.Equal(fileSize, file.Length);
			return new GuidStream(ByteArrayDataReaderFactory.Create(file, filename: null), 0, new StreamHeader(GuidHeapOffset, heapSize, "#GUID"));
		}

		// Found by mutation testing: an index of the #GUID heap is the number of a GUID (the first one is 1), and
		// 0 is "no GUID". Only the GUIDs of the heap exist.
		[Fact]
		public void AGuidIndexIsValidIfTheGuidIsInTheHeap() {
			using var heap = CreateGuidStream(heapSize: 32);
			Assert.True(heap.IsValidIndex(0));
			Assert.Null(heap.Read(0));
			Assert.True(heap.IsValidIndex(1));
			Assert.Equal(guids[0], heap.Read(1));
			Assert.True(heap.IsValidIndex(2));
			Assert.Equal(guids[1], heap.Read(2));
			// The third GUID follows the heap in the file
			Assert.False(heap.IsValidIndex(3));
			Assert.Null(heap.Read(3));
			Assert.False(heap.IsValidIndex(4));
			Assert.Null(heap.Read(4));
		}

		// Found by mutation testing: the offset of a GUID is (index - 1) * 16. It has 32 bits, so an index that's
		// too big must not become the offset of a GUID of the heap.
		[Theory]
		[InlineData(0x10000001)]
		[InlineData(0x10000002)]
		[InlineData(0x20000001)]
		[InlineData(0xFFFFFFFF)]
		public void AGuidIndexWhoseOffsetNeedsMoreThan32BitsIsInvalid(uint index) {
			using var heap = CreateGuidStream(heapSize: 32);
			Assert.False(heap.IsValidIndex(index));
			Assert.Null(heap.Read(index));
		}

		// Found by mutation testing: like the CLR, a GUID only has to start in the heap: the rest of it is read
		// from the bytes that follow the heap. If the file ends in the GUID, the missing bytes are 0 (.NET 8, 10 and
		// 11 read such an MVID).
		[Theory]
		// Half of the third GUID is in the heap, the other half follows it
		[InlineData(40, GuidHeapOffset + 3 * 16 + 8, 16)]
		[InlineData(33, GuidHeapOffset + 3 * 16 + 8, 16)]
		// The file ends where the GUID ends
		[InlineData(40, GuidHeapOffset + 3 * 16, 16)]
		// The file ends in the GUID
		[InlineData(40, GuidHeapOffset + 3 * 16 - 1, 15)]
		[InlineData(40, GuidHeapOffset + 40, 8)]
		[InlineData(33, GuidHeapOffset + 33, 1)]
		public void AGuidThatStartsInTheHeapIsRead(uint heapSize, int fileSize, int bytesInFile) {
			using var heap = CreateGuidStream(heapSize, fileSize);
			Assert.Equal(heapSize, heap.StreamLength);
			Assert.Equal(guids[1], heap.Read(2));
			Assert.True(heap.IsValidIndex(3));
			var expected = guids[2].ToByteArray();
			Array.Clear(expected, bytesInFile, 16 - bytesInFile);
			Assert.Equal(new Guid(expected), heap.Read(3));
			Assert.False(heap.IsValidIndex(4));
			Assert.Null(heap.Read(4));
		}

		// Found by mutation testing: data is in a stream if its last byte is in the stream
		[Fact]
		public void DataThatEndsAtTheEndOfAStreamIsInTheStream() {
			using var heap = CreateGuidStream(heapSize: 32);
			Assert.True(heap.IsValidOffset(0, 32));
			Assert.True(heap.IsValidOffset(16, 16));
			Assert.True(heap.IsValidOffset(31, 1));
			Assert.False(heap.IsValidOffset(0, 33));
			Assert.False(heap.IsValidOffset(17, 16));
			Assert.False(heap.IsValidOffset(32, 1));
			Assert.False(heap.IsValidOffset(0xFFFFFFFF, 16));
			Assert.False(heap.IsValidOffset(16, -1));
			// No data: the offset must be in the stream (or 0)
			Assert.True(heap.IsValidOffset(31, 0));
			Assert.False(heap.IsValidOffset(32, 0));
		}

		// ----- Stream headers -----

		// A stream header: the offset and the size of the stream and its name with zero bytes up to a multiple of 4
		static byte[] CreateStreamHeader(uint offset, uint size, string name) =>
			[.. LittleEndian.GetBytes(offset), .. LittleEndian.GetBytes(size), .. Encoding.ASCII.GetBytes(name), .. new byte[4 - name.Length % 4]];

		// Found by mutation testing: a stream with no bytes is a valid stream
		[Fact]
		public void AStreamHeaderOfAnEmptyStreamIsValid() {
			var reader = ByteArrayDataReaderFactory.CreateReader(CreateStreamHeader(0x20, 0, "#Empty"));

			var header = new StreamHeader(ref reader, verify: true);

			Assert.Equal(0x20U, header.Offset);
			Assert.Equal(0U, header.StreamSize);
			Assert.Equal("#Empty", header.Name);
		}

		// Found by mutation testing: the end of a stream must be an offset with 32 bits. Such a header is only
		// rejected if it's verified.
		[Fact]
		public void AStreamHeaderWhoseStreamEndsAfter4GBIsInvalid() {
			var data = CreateStreamHeader(0xFFFFFFF0, 0x20, "#Big");

			Assert.Throws<BadImageFormatException>(() => {
				var reader = ByteArrayDataReaderFactory.CreateReader(data);
				new StreamHeader(ref reader, verify: true);
			});

			var reader2 = ByteArrayDataReaderFactory.CreateReader(data);
			var header = new StreamHeader(ref reader2, verify: false);
			Assert.Equal(0xFFFFFFF0, header.Offset);
			Assert.Equal(0x20U, header.StreamSize);
			Assert.Equal("#Big", header.Name);

			// The biggest stream that ends before 4 GB
			var reader3 = ByteArrayDataReaderFactory.CreateReader(CreateStreamHeader(0xFFFFFFF0, 0x0F, "#Big"));
			Assert.Equal(0x0FU, new StreamHeader(ref reader3, verify: true).StreamSize);
		}

		// Found by mutation testing: the last stream can end where the file ends
		[Fact]
		public void AStreamThatEndsAtTheEndOfTheFileIsRead() {
			byte[] image;
			string lastStreamName;
			uint lastStreamSize;
			using (var module = Load(baseImage, CLRRuntimeReaderKind.CLR)) {
				var lastStream = module.Metadata.AllStreams.OrderBy(a => (uint)a.EndOffset).Last();
				lastStreamName = lastStream.Name;
				lastStreamSize = lastStream.StreamLength;
				Assert.NotEqual(0U, lastStreamSize);
				// The file ends after the last byte of the last stream
				image = [.. baseImage.Take((int)lastStream.EndOffset)];
			}

			foreach (var verify in new[] { true, false }) {
				using var peImage = new PEImage(image);
				using var metadata = MetadataFactory.CreateMetadata(peImage, verify);
				var lastStream = metadata.AllStreams.Single(a => a.Name == lastStreamName);
				Assert.Equal(lastStreamSize, lastStream.StreamLength);
				Assert.Equal((uint)image.Length, (uint)lastStream.EndOffset);
				Assert.DoesNotContain(metadata.AllStreams, a => a.Name == "<invalid>");
			}
		}

		// Found by mutation testing: the offset of a stream is relative to the metadata, but its end is compared
		// with the size of the file (as dnlib has always done). So the biggest size that a stream header can have
		// ends after the file: the stream then has the bytes up to the end of the file. The CLR doesn't load
		// such a file. If the size is one byte bigger, the stream is invalid.
		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void TheBiggestStreamSizeIsTheSizeOfTheFileWithoutTheOffsetOfTheStream(bool verify) {
			uint offsetInMetadata, biggestSize;
			using (var module = Load(baseImage, CLRRuntimeReaderKind.CLR)) {
				offsetInMetadata = module.BlobStream.StreamHeader!.Offset;
				biggestSize = (uint)baseImage.Length - offsetInMetadata;
				Assert.True(module.BlobStream.StreamLength < biggestSize);
			}

			var image = new MetadataPatcher(baseImage).SetStreamSize("#Blob", biggestSize).ToArray();
			using (var peImage = new PEImage(image))
			using (var metadata = MetadataFactory.CreateMetadata(peImage, verify)) {
				Assert.Equal("#Blob", metadata.BlobStream.Name);
				Assert.Equal(biggestSize, metadata.BlobStream.StreamHeader!.StreamSize);
				Assert.Equal((uint)image.Length, (uint)metadata.BlobStream.EndOffset);
			}

			image = new MetadataPatcher(baseImage).SetStreamSize("#Blob", biggestSize + 1).ToArray();
			using (var peImage = new PEImage(image))
			using (var metadata = MetadataFactory.CreateMetadata(peImage, verify)) {
				Assert.Contains(metadata.AllStreams, a => a.Name == "<invalid>");
				Assert.Equal(0U, metadata.BlobStream.StreamLength);
			}
		}

		// ----- Finding the metadata -----

		const uint RvaOutsideTheImage = 0x7FFF0000;

		// Found by mutation testing: the address of the .NET header must be in the file, whether the file is
		// verified or not. If it isn't, the header isn't read from the start of the file: this file has a copy
		// of its .NET header there (instead of the MS-DOS header, which isn't needed).
		[Fact]
		public void ADotNetHeaderAddressOutsideTheFileIsRejected() {
			var image = (byte[])baseImage.Clone();
			uint metadataRva;
			using (var peImage = new PEImage(baseImage)) {
				var directory = peImage.ImageNTHeaders.OptionalHeader.DataDirectories[14];
				// The last 4 bytes of the MS-DOS header are the offset of the PE header. In the .NET header that's
				// the size of a data directory that isn't used.
				Array.Copy(baseImage, (long)peImage.ToFileOffset(directory.VirtualAddress), image, 0, 0x3C);
				LittleEndian.GetBytes(RvaOutsideTheImage).CopyTo(image, (long)directory.StartOffset);
				var headerReader = peImage.CreateReader(directory.VirtualAddress, 0x48);
				metadataRva = (uint)new ImageCor20Header(ref headerReader, verify: true).Metadata.VirtualAddress;
			}

			using (var peImage = new PEImage(image, verify: false)) {
				// The copy is a .NET header that could be used
				var copyReader = peImage.CreateReader((FileOffset)0, 0x48);
				var copy = new ImageCor20Header(ref copyReader, verify: true);
				Assert.Equal(metadataRva, (uint)copy.Metadata.VirtualAddress);

				Assert.Throws<BadImageFormatException>(() => MetadataFactory.CreateMetadata(peImage, verify: false));
				Assert.Throws<BadImageFormatException>(() => MetadataFactory.CreateMetadata(peImage, verify: true));
				Assert.Throws<BadImageFormatException>(() => MetadataFactory.CreateMetadata(peImage, CLRRuntimeReaderKind.Mono, verify: false));
			}
		}

		// Found by mutation testing: the address of the metadata must be in the file too. If it isn't, the metadata
		// isn't read from the start of the file: this file has a metadata header there that has the tables and the
		// #Strings stream of the file (the offset of the PE header is in the version string, after its zero byte).
		[Fact]
		public void AMetadataAddressOutsideTheFileIsRejected() {
			var image = (byte[])baseImage.Clone();
			using (var module = Load(baseImage, CLRRuntimeReaderKind.CLR)) {
				var header = new MemoryStream();
				var writer = new BinaryWriter(header);
				writer.Write(LittleEndian.GetBytes(0x424A5342U));
				writer.Write(LittleEndian.GetBytes((ushort)1));
				writer.Write(LittleEndian.GetBytes((ushort)1));
				writer.Write(LittleEndian.GetBytes(0U));
				// The version string ends at offset 0x40
				writer.Write(LittleEndian.GetBytes(0x30U));
				var version = new byte[0x30];
				Encoding.ASCII.GetBytes("v4.0.30319").CopyTo(version, 0);
				Array.Copy(baseImage, 0x3C, version, 0x3C - 0x10, 4);
				writer.Write(version);
				// Flags, a reserved byte and the number of streams
				writer.Write(LittleEndian.GetBytes((ushort)0));
				writer.Write(LittleEndian.GetBytes((ushort)2));
				foreach (var stream in new DotNetStream[] { module.TablesStream, module.StringsStream })
					writer.Write(CreateStreamHeader((uint)stream.StartOffset, stream.StreamLength, stream.Name));
				// It must end before the PE header
				Assert.True(header.Length <= LittleEndian.ToUInt32(baseImage, 0x3C));
				header.ToArray().CopyTo(image, 0);

				// The .NET header: its size, the version of the runtime, and then the address of the metadata
				var directory = module.Metadata.PEImage.ImageNTHeaders.OptionalHeader.DataDirectories[14];
				long dotNetHeaderOffset = (long)module.Metadata.PEImage.ToFileOffset(directory.VirtualAddress);
				LittleEndian.GetBytes(RvaOutsideTheImage).CopyTo(image, dotNetHeaderOffset + 8);
			}

			using var peImage = new PEImage(image, verify: false);
			// The header at the start of the file is a metadata header that could be used
			var copyReader = peImage.CreateReader((FileOffset)0);
			var copy = new MetadataHeader(ref copyReader, verify: true);
			Assert.Equal(new[] { "#~", "#Strings" }, copy.StreamHeaders.Select(a => a.Name).ToArray());

			Assert.Throws<BadImageFormatException>(() => MetadataFactory.CreateMetadata(peImage, verify: false));
			Assert.Throws<BadImageFormatException>(() => MetadataFactory.CreateMetadata(peImage, verify: true));
			Assert.Throws<BadImageFormatException>(() => MetadataFactory.CreateMetadata(peImage, CLRRuntimeReaderKind.Mono, verify: false));
		}

		// Found by mutation testing: a file can only be read like the CLR or like Mono
		[Fact]
		public void AnUnknownRuntimeKindIsRejected() {
			using var peImage = new PEImage(baseImage);
			Assert.Throws<ArgumentOutOfRangeException>(() => MetadataFactory.CreateMetadata(peImage, (CLRRuntimeReaderKind)2));
			Assert.Throws<ArgumentOutOfRangeException>(() => MetadataFactory.CreateMetadata(peImage, (CLRRuntimeReaderKind)(-1), verify: false));
		}

		// ----- Files with more than 2 GB -----

		// The offset of a stream is relative to the start of the metadata, so it can be past 4 GB. It wrapped around and the stream
		// had the data at the start of the file (or it was an OverflowException in a checked build).
		[Fact]
		public void AStreamThatStartsPast4GBIsEmpty() {
			const uint metadataOffset = 0x90000000;
			var factory = new HugeDataReaderFactory(uint.MaxValue, 1);
			var header = new StreamHeader(0x70000100, 0x40, "#US");

			using var us = new USStream(factory, metadataOffset, header);
			Assert.Equal(0U, us.StreamLength);
			using var guids = new GuidStream(factory, metadataOffset, header);
			Assert.Equal(0U, guids.StreamLength);
			Assert.Null(guids.Read(1));
			using var tables = new TablesStream(factory, metadataOffset, header, CLRRuntimeReaderKind.Mono);
			Assert.Equal(0U, tables.StreamLength);
		}

		static byte[] CreateMetadataHeader(uint versionLength) => [
			(byte)'B', (byte)'S', (byte)'J', (byte)'B', 1, 0, 1, 0, 0, 0, 0, 0, .. LittleEndian.GetBytes(versionLength),
			(byte)'v', (byte)'4', 0,
		];

		// Mono pads the version string to 4 bytes, the CLR doesn't. The padding depended on the file offset of the metadata, so the
		// streams weren't found if it wasn't a multiple of 4.
		[Theory]
		[InlineData(CLRRuntimeReaderKind.Mono, 12U, 12U)]
		[InlineData(CLRRuntimeReaderKind.Mono, 13U, 16U)]
		[InlineData(CLRRuntimeReaderKind.CLR, 12U, 12U)]
		[InlineData(CLRRuntimeReaderKind.CLR, 13U, 13U)]
		public void ThePaddingOfTheVersionStringIsRelativeToTheMetadata(CLRRuntimeReaderKind runtime, uint versionLength, uint paddedLength) {
			for (uint metadataOffset = 0; metadataOffset < 8; metadataOffset++) {
				byte[] data = [.. new byte[metadataOffset], .. CreateMetadataHeader(versionLength), .. new byte[0x20]];
				var reader = ByteArrayDataReaderFactory.CreateReader(data);
				reader.Position = metadataOffset;

				var header = new MetadataHeader(ref reader, runtime, verify: true);

				Assert.Equal("v4", header.VersionString);
				Assert.Equal((dnlib.IO.FileOffset)(metadataOffset + 16 + paddedLength), header.StorageHeaderOffset);
			}
		}

		// The version string ends at the first zero byte, but as many bytes as its field has were allocated. It was an
		// OverflowException if it was more than 2 GB.
		[Theory]
		[InlineData(0x60000000U)]
		[InlineData(0x90000000U)]
		public void AVersionStringFieldCanBeHuge(uint versionLength) {
			var reader = new HugeDataReaderFactory(0xF0000000, 0, (0, CreateMetadataHeader(versionLength))).CreateReader();

			var header = new MetadataHeader(ref reader, CLRRuntimeReaderKind.CLR, verify: true);

			Assert.Equal("v4", header.VersionString);
			Assert.Equal((dnlib.IO.FileOffset)(16 + versionLength), header.StorageHeaderOffset);
			Assert.Empty(header.StreamHeaders);
		}
	}
}
