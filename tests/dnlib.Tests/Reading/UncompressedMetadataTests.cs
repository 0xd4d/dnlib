// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.IO;
using dnlib.TestUtils;
using dnlib.TestUtils.Dumping;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// The tables stream of a normal file is called <c>#~</c>. If it's called <c>#-</c>, the metadata is
	/// "uncompressed" (edit-and-continue metadata): the CLR and dnlib read it with other code that allows
	/// unsorted tables and the extra pointer tables. Compilers don't create such files for released code, but
	/// obfuscators do. The tests rename the stream of a normal file, everything else stays the same.
	/// </summary>
	public class UncompressedMetadataTests {
		static byte[] ValidImage => Fixtures.Fixtures.Features.Image;

		static byte[] CreateUncompressedImage() => new MetadataPatcher(ValidImage).RenameStream("#~", "#-").ToArray();

		[Fact]
		public void RenamedTablesStreamIsReadAsUncompressedMetadata() {
			using var original = ModuleDefMD.Load(ValidImage);
			using var uncompressed = ModuleDefMD.Load(CreateUncompressedImage());
			Assert.True(original.Metadata.IsCompressed);
			Assert.False(uncompressed.Metadata.IsCompressed);
			Assert.Equal(original.TablesStream.MethodTable.Rows, uncompressed.TablesStream.MethodTable.Rows);
		}

		[Fact]
		public void UncompressedMetadataIsTheSameModule() {
			using var original = ModuleDefMD.Load(ValidImage);
			using var uncompressed = ModuleDefMD.Load(CreateUncompressedImage());
			ModuleComparer.AssertEqual(original, uncompressed, new ModuleDumpOptions { MaxStack = true });
		}

		[Fact]
		public void UncompressedMetadataSurvivesAWrite() {
			var image = CreateUncompressedImage();

			var written = RoundTrip.CheckWithNewMetadata(image);
			RoundTrip.CheckWithPreservedMetadata(image);

			// The writer creates normal metadata
			using (var module = ModuleDefMD.Load(written))
				Assert.True(module.Metadata.IsCompressed);
			Assert.Equal(0, AssemblyRunner.RunEntryPoint(written));
		}

		// The fixture written as uncompressed metadata with a #JTD stream. If there's such a stream, the CLR
		// reads every heap offset and every row number in the tables as 4 bytes, also in a small file.
		static byte[] CreateImageWithJtdStream() {
			using var module = ModuleDefMD.Load(ValidImage);
			var options = new ModuleWriterOptions(module);
			options.MetadataOptions.TablesHeapOptions.UseENC = true;
			options.MetadataOptions.TablesHeapOptions.ForceBigColumns = true;
			options.MetadataOptions.CustomHeaps.Add(new DataReaderHeap("#JTD", ByteArrayDataReaderFactory.CreateReader(new byte[4])));
			var stream = new MemoryStream();
			module.Write(stream, options);
			return stream.ToArray();
		}

		[Fact]
		public void MetadataWithAJtdStreamHasBigColumnsAndIsTheSameModule() {
			var image = CreateImageWithJtdStream();
			using (var original = ModuleDefMD.Load(ValidImage))
			using (var module = ModuleDefMD.Load(image)) {
				Assert.False(module.Metadata.IsCompressed);
				Assert.True(module.TablesStream.HasBigBlob);
				foreach (var column in module.TablesStream.MethodTable.TableInfo.Columns)
					Assert.True(column.Size == 4 || column.ColumnSize == ColumnSize.UInt16, column.Name);
				// A row is bigger: RVA (4), ImplFlags (2), Flags (2), Name, Signature, ParamList
				Assert.Equal(14U, original.TablesStream.MethodTable.RowSize);
				Assert.Equal(20U, module.TablesStream.MethodTable.RowSize);

				ModuleComparer.AssertEqual(original, module, new ModuleDumpOptions { MaxStack = true });
			}
			RunUnlessMono(image);
		}

		// Mono crashes if it loads a file with a #JTD stream that dnlib wrote
		static void RunUnlessMono(byte[] image) {
			if (!TestRuntime.IsMono)
				Assert.Equal(0, AssemblyRunner.RunEntryPoint(image));
		}

		// dnlib can read a file like Mono does (for files that only Mono loads). Mono finds the streams in
		// another way, the result is the same for a valid file.
		[Fact]
		public void MonoReaderReadsTheSameModule() {
			var monoOptions = new ModuleCreationOptions(CLRRuntimeReaderKind.Mono);
			using var original = ModuleDefMD.Load(ValidImage);
			using var uncompressed = ModuleDefMD.Load(CreateUncompressedImage(), monoOptions);
			using var withJtdStream = ModuleDefMD.Load(CreateImageWithJtdStream(), monoOptions);
			Assert.False(uncompressed.Metadata.IsCompressed);
			ModuleComparer.AssertEqual(original, uncompressed, new ModuleDumpOptions { MaxStack = true });
			ModuleComparer.AssertEqual(original, withJtdStream, new ModuleDumpOptions { MaxStack = true });
		}

		// Fixed in 8092684a: the CLR reads the 4 bytes of an offset in the #Blob heap but only uses the low 16
		// bits if the heap is small. Mono uses all bits.
		[Fact]
		public void HighBitsOfABlobOffsetAreIgnoredIfThereIsAJtdStream() {
			var jtdImage = CreateImageWithJtdStream();
			// The CLR only does this if the BigBlob flag isn't set. The writer sets it.
			using (var module = ModuleDefMD.Load(jtdImage))
				jtdImage[(int)module.TablesStream.StartOffset + 6] &= unchecked((byte)~MDStreamFlags.BigBlob);
			var patcher = new MetadataPatcher(jtdImage);
			uint rid = patcher.FindRow(Table.Method, "Name", "Main");
			uint signatureOffset = patcher.GetCell(Table.Method, rid, "Signature");
			Assert.InRange(signatureOffset, 1U, 0xFFFFU);
			var image = patcher.SetCell(Table.Method, rid, "Signature", 0x12340000 | signatureOffset).ToArray();

			using (var module = ModuleDefMD.Load(image))
				Assert.False(module.EntryPoint!.MethodSig.IsInvalid);
			using (var module = ModuleDefMD.Load(image, new ModuleCreationOptions(CLRRuntimeReaderKind.Mono)))
				Assert.True(module.EntryPoint!.MethodSig.IsInvalid);
			// The runtime agrees
			RunUnlessMono(image);
		}

		// A portable PDB file has metadata tables too, and its tables stream can be called #- as well. dnlib
		// reads the same debug info (local variables, constants, scopes) from it.
		[Fact]
		public void PortablePdbWithUncompressedMetadataHasTheSameDebugInfo() {
			var compiled = Pdb.DebugInfoSource.Compiled;
			var pdb = (byte[])compiled.Pdb!.Clone();
			// The name of the tables stream is in the first stream headers at the start of the file
			int nameOffset = IndexOf(pdb, [(byte)'#', (byte)'~', 0, 0]);
			Assert.InRange(nameOffset, 0, 0x100);
			pdb[nameOffset + 1] = (byte)'-';

			using var original = RoundTrip.LoadWithPdb(compiled.Image, compiled.Pdb);
			using var module = RoundTrip.LoadWithPdb(compiled.Image, pdb);
			var scope = Pdb.DebugInfoSource.GetRootScope(module, "Constants");
			Assert.Contains(scope.Constants, a => a.Name == "Price" && Equals(a.Value, 12.5m));
			Assert.Equal("twice", Pdb.DebugInfoSource.GetLocal(module, "Sum", "twice").Name);
			ModuleComparer.AssertEqual(original, module, new ModuleDumpOptions { Pdb = true });
		}

		static void AssertHasEveryStream(dnlib.DotNet.MD.Metadata metadata) {
			Assert.Equal(metadata.MetadataHeader.StreamHeaders.Select(a => a.Name), metadata.AllStreams.Select(a => a.Name));
			Assert.Contains(metadata.StringsStream, metadata.AllStreams);
			Assert.Contains(metadata.USStream, metadata.AllStreams);
			Assert.Contains(metadata.BlobStream, metadata.AllStreams);
			Assert.Contains(metadata.GuidStream, metadata.AllStreams);
			Assert.Contains(metadata.TablesStream, metadata.AllStreams);
		}

		// Found by mutation testing: the list of all streams has the heaps and the tables stream too, in the order
		// of their headers, also when the file is read like Mono reads it
		[Theory]
		[InlineData(CLRRuntimeReaderKind.CLR)]
		[InlineData(CLRRuntimeReaderKind.Mono)]
		public void AllStreamsOfUncompressedMetadataAreListed(CLRRuntimeReaderKind runtime) {
			using var module = ModuleDefMD.Load(CreateUncompressedImage(), new ModuleCreationOptions(runtime));
			Assert.False(module.Metadata.IsCompressed);
			Assert.Equal(5, module.Metadata.AllStreams.Count);
			AssertHasEveryStream(module.Metadata);
		}

		// Found by mutation testing: a portable PDB file also has a #Pdb stream, which is one of its streams
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void AllStreamsOfAPortablePdbAreListed(bool uncompressed) {
			var pdb = (byte[])Pdb.DebugInfoSource.Compiled.Pdb!.Clone();
			if (uncompressed)
				pdb[IndexOf(pdb, [(byte)'#', (byte)'~', 0, 0]) + 1] = (byte)'-';

			using var metadata = MetadataFactory.CreateStandalonePortablePDB(ByteArrayDataReaderFactory.Create(pdb, filename: null), verify: true);
			Assert.Equal(!uncompressed, metadata.IsCompressed);
			Assert.NotNull(metadata.PdbStream);
			Assert.Contains(metadata.PdbStream, metadata.AllStreams);
			AssertHasEveryStream(metadata);
		}

		// Changed in this commit: the LocalScope, StateMachineMethod and CustomDebugInformation tables of a portable PDB
		// with a #- stream that aren't marked as sorted. Their rows were found with a binary search, which doesn't
		// find most rows of a table that isn't sorted. Now all rows of an owner are found, like in the tables of a
		// module that can be unsorted. (System.Reflection.Metadata doesn't read such a PDB at all.)
		[Theory]
		[InlineData(Table.LocalScope)]
		[InlineData(Table.StateMachineMethod)]
		[InlineData(Table.CustomDebugInformation)]
		public void RowsOfAnUnsortedTableOfAPortablePdbAreFound(Table table) {
			// Three async methods: each has a row in the StateMachineMethod table, and scopes with locals
			const string source = @"
using System.Threading.Tasks;
public class C {
	public static async Task<int> A(int a) { int x = a; await Task.Yield(); { int y = x; x += y; } return x; }
	public static async Task<int> B(int a) { int x = a; await Task.Yield(); { int y = x; x += y; } return x; }
	public static async Task<int> D(int a) { int x = a; await Task.Yield(); { int y = x; x += y; } return x; }
}";
			var pdb = (byte[])CSharpCompiler.Compile(source, new CSharpCompilerOptions { PdbKind = PdbKind.Portable, Optimize = false }).Pdb!.Clone();
			pdb[IndexOf(pdb, [(byte)'#', (byte)'~', 0, 0]) + 1] = (byte)'-';
			pdb = ReverseRowsOfPdbTable(pdb, table);

			using var metadata = MetadataFactory.CreateStandalonePortablePDB(ByteArrayDataReaderFactory.Create(pdb, filename: null), verify: true);
			var tables = metadata.TablesStream;
			var mdTable = tables.Get(table)!;
			Assert.False(tables.IsSorted(mdTable));
			// Every row is in the list of its owner, the value of its first column
			var owners = new List<uint>();
			for (uint rid = 1; rid <= mdTable.Rows; rid++) {
				Assert.True(tables.TryReadColumn(mdTable, rid, 0, out uint owner));
				owners.Add(owner);
			}
			Assert.NotEqual(owners.OrderBy(a => a), owners);
			foreach (uint owner in owners.Distinct()) {
				var expected = Enumerable.Range(1, owners.Count).Where(a => owners[a - 1] == owner).Select(a => (uint)a).ToList();
				List<uint> found;
				switch (table) {
				case Table.LocalScope:
					found = [.. metadata.GetLocalScopeRidList(owner)];
					break;
				case Table.StateMachineMethod:
					found = [metadata.GetStateMachineMethodRid(owner)];
					expected = [.. expected.Take(1)];
					break;
				default:
					Assert.True(CodedToken.HasCustomDebugInformation.Decode(owner, out MDToken token));
					found = [.. metadata.GetCustomDebugInformationRidList(token.Table, token.Rid)];
					break;
				}
				Assert.Equal(expected, found.OrderBy(a => a));
			}
		}

		// The scopes of a method are nested by their offsets, which only works if they're sorted by start offset and
		// then by length (longest first), the order that the LocalScope table must have. If the table isn't marked
		// as sorted, the reader sorts the scopes of a method: every method has the same scopes as before. (The
		// locals aren't compared: a scope's list of locals ends where the next row's list starts, which has no clear
		// meaning if the rows are in another order.)
		[Fact]
		public void ScopesOfAnUnsortedLocalScopeTableAreNestedLikeTheSortedOnes() {
			const string source = @"
public class C {
	public static int A(int a) { int x = a; { int y = x; { int z = y; x += z; } { int w = y; x += w; } } { int v = x; x += v; } return x; }
	public static int B(int a) { int x = a; { int y = x; { int z = y; x += z; } } return x; }
	public static int D(int a) { int x = a; { int y = x; x += y; } { int z = x; x += z; } return x; }
}";
			var compiled = CSharpCompiler.Compile(source, new CSharpCompilerOptions { PdbKind = PdbKind.Portable, Optimize = false });
			var pdb = (byte[])compiled.Pdb!.Clone();
			pdb[IndexOf(pdb, [(byte)'#', (byte)'~', 0, 0]) + 1] = (byte)'-';
			var unsortedPdb = ReverseRowsOfPdbTable(pdb, Table.LocalScope);

			static string DumpScopes(ModuleDef module) {
				static string Dump(dnlib.DotNet.Pdb.PdbScope scope) => $"[{scope.Start?.Offset}-{scope.End?.Offset}{string.Concat(scope.Scopes.Select(Dump))}]";
				return string.Join(" ", module.Find("C", isReflectionName: true)!.Methods.Where(a => a.Body?.PdbMethod?.Scope is not null).Select(a => a.Name + Dump(a.Body!.PdbMethod!.Scope!)));
			}
			string expected, unsorted;
			using (var module = RoundTrip.LoadWithPdb(compiled.Image, pdb))
				expected = DumpScopes(module);
			using (var module = RoundTrip.LoadWithPdb(compiled.Image, unsortedPdb))
				unsorted = DumpScopes(module);

			// A has two scopes next to each other and scopes in scopes: 3 levels with the scope of the method
			Assert.Contains("][", expected, StringComparison.Ordinal);
			int depth = 0, maxDepth = 0;
			foreach (char c in expected) {
				if (c == '[')
					maxDepth = Math.Max(maxDepth, ++depth);
				else if (c == ']')
					depth--;
			}
			Assert.Equal(3, maxDepth);
			Assert.Equal(expected, unsorted);
		}

		// The rows of a table of a portable PDB in reverse order, and the table is no longer marked as sorted (the
		// 64 bits at offset 16 of the tables stream)
		static byte[] ReverseRowsOfPdbTable(byte[] pdb, Table table) {
			pdb = (byte[])pdb.Clone();
			using (var metadata = MetadataFactory.CreateStandalonePortablePDB(ByteArrayDataReaderFactory.Create((byte[])pdb.Clone(), filename: null), verify: true)) {
				var mdTable = metadata.TablesStream.Get(table)!;
				Assert.True(mdTable.Rows >= 3, "The test needs a table with some rows");
				int start = (int)mdTable.StartOffset, rowSize = (int)mdTable.RowSize;
				for (int i = 0, j = (int)mdTable.Rows - 1; i < j; i++, j--) {
					for (int k = 0; k < rowSize; k++)
						(pdb[start + i * rowSize + k], pdb[start + j * rowSize + k]) = (pdb[start + j * rowSize + k], pdb[start + i * rowSize + k]);
				}
				int sortedMaskOffset = (int)metadata.TablesStream.StartOffset + 16;
				pdb[sortedMaskOffset + (int)table / 8] &= (byte)~(1 << ((int)table % 8));
			}
			return pdb;
		}

		// Found by mutation testing: a #Pdb stream in a module isn't the #Pdb stream of a portable PDB file, it's
		// a stream like any other unknown stream. Also when the file is read like Mono reads it.
		[Theory]
		[InlineData(CLRRuntimeReaderKind.CLR)]
		[InlineData(CLRRuntimeReaderKind.Mono)]
		public void PdbStreamOfAModuleIsAnUnknownStream(CLRRuntimeReaderKind runtime) {
			var block = new MetadataBlock(ClrReaderComparison.CreateBaseImage("public class C { }"));
			block.RemoveStream(ClrReaderComparison.PaddingStreamName);
			block.GetStream("#~").Name = "#-";
			block.Streams.Add(new MetadataBlockStream("#Pdb", new byte[4]));

			using var module = ModuleDefMD.Load(block.Write(), new ModuleCreationOptions(runtime));
			Assert.False(module.Metadata.IsCompressed);
			Assert.Null(module.Metadata.PdbStream);
			Assert.IsType<CustomDotNetStream>(module.Metadata.AllStreams.Single(a => a.Name == "#Pdb"));
			Assert.NotNull(module.Find("C", isReflectionName: true));
		}

		static int IndexOf(byte[] data, byte[] value) {
			for (int i = 0; i + value.Length <= data.Length; i++) {
				if (data.AsSpan(i, value.Length).SequenceEqual(value))
					return i;
			}
			return -1;
		}
	}
}
