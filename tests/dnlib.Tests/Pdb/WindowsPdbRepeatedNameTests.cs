// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.Tests.Performance;
using dnlib.Tests.Writer;
using Xunit;
using static dnlib.Tests.Pdb.CraftedWindowsPdb;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// A Windows PDB can use the same name many times: named stream entries with the same name, file info
	/// entries with the same name id, and line blocks that switch between documents. A name can be long, so
	/// dnlib's managed reader and <see cref="PdbState"/> must not hash it again every time it's used (a 1 MB
	/// PDB took 8 seconds).
	/// </summary>
	public class WindowsPdbRepeatedNameTests {
		static readonly CraftedWindowsPdb.NamedStream NamesStream = new(0, StringTableStream);
		static readonly byte[] NamesName = Encoding.ASCII.GetBytes("/names\0");

		static byte[] SourceLinkData(byte[] pdb) {
			var result = new List<PdbCustomDebugInfo>();
			using (var reader = Read(pdb))
				reader.GetCustomDebugInfos(1, default, result);
			return Assert.IsType<PdbSourceLinkCustomDebugInfo>(Assert.Single(result)).FileBlob;
		}

		// The last entry with a name is used, also if the names of other entries are equal to it but are at other
		// positions, and if an earlier entry uses the same position
		[Fact]
		public void LastNamedStreamEntryWithANameIsUsed() {
			var nameData = Concat(NamesName, Encoding.ASCII.GetBytes("sourcelink\0SOURCELINK\0"));
			uint lower = (uint)NamesName.Length, upper = lower + 11;
			const uint first = 6, second = 7, third = 8;
			var entries = new[] {
				NamesStream,
				new CraftedWindowsPdb.NamedStream(lower, first),
				new CraftedWindowsPdb.NamedStream(upper, second),
				new CraftedWindowsPdb.NamedStream(lower, third),
			};
			var pdb = Create(nameData, entries, new Strings().ToTable(), null, null, [6], [7], [8]);

			Assert.Equal(new byte[] { 8 }, SourceLinkData(pdb));

			// Now the entry at the other position is the last one. The names are case sensitive.
			entries[1] = new CraftedWindowsPdb.NamedStream(upper, first);
			entries[2] = new CraftedWindowsPdb.NamedStream(lower, second);
			entries[3] = new CraftedWindowsPdb.NamedStream(upper, third);
			pdb = Create(nameData, entries, new Strings().ToTable(), null, null, [6], [7], [8]);
			Assert.Equal(new byte[] { 7 }, SourceLinkData(pdb));

			// The names are equal
			nameData = Concat(NamesName, Encoding.ASCII.GetBytes("sourcelink\0sourcelink\0"));
			pdb = Create(nameData, entries, new Strings().ToTable(), null, null, [6], [7], [8]);
			Assert.Equal(new byte[] { 8 }, SourceLinkData(pdb));
		}

		// Two methods (tokens 0x06000001 and 0x06000002, both 'nop; ret') with line blocks that switch between
		// two documents. The file info has every document 'fileInfoCopies' times.
		static byte[] CreatePdbWithTwoDocuments(string name1, string name2, int blocks, int fileInfoCopies) {
			var strings = new Strings();
			uint id1 = strings.Add(name1), id2 = strings.Add(name2);
			var nameIds = Enumerable.Range(0, fileInfoCopies).SelectMany(_ => new[] { id1, id2 });
			// The last copies are used, they're at 8 * 2 * (fileInfoCopies - 1)
			uint file1 = (uint)(16 * (fileInfoCopies - 1)), file2 = file1 + 8;
			var function1 = Function(0x06000001, 0, 2, 4);
			var function2 = Function(0x06000002, 0x10, 2, 4 + function1.Length);
			IEnumerable<(uint, uint, uint)> Blocks(uint firstLine) =>
				Enumerable.Range(0, blocks).Select(i => ((i & 1) == 0 ? file1 : file2, (uint)(i & 1), firstLine + (uint)i));
			var lines = Concat(FileInfo(nameIds), Lines(0, 2, Blocks(1)), Lines(0x10, 2, Blocks(1000)));
			return Create(NamesName, [NamesStream], strings.ToTable(), Concat(function1, function2), lines);
		}

		static ModuleDefMD LoadWithPdb(byte[] pdb) {
			var created = new CreatedModule();
			created.AddMethod("M1", OpCodes.Nop.ToInstruction(), OpCodes.Ret.ToInstruction());
			created.AddMethod("M2", OpCodes.Nop.ToInstruction(), OpCodes.Ret.ToInstruction());
			var module = ModuleDefMD.Load(created.Write());
			Assert.Equal(0x06000002U, CreatedModule.GetType(module).FindMethod("M2")!.MDToken.Raw);
			module.LoadPdb(Read(pdb));
			return module;
		}

		static MethodDef GetMethod(ModuleDef module, string name) => CreatedModule.GetType(module).FindMethod(name)!;

		[Fact]
		public void LineBlocksThatSwitchBetweenDocumentsUseTheRightDocuments() {
			using var module = LoadWithPdb(CreatePdbWithTwoDocuments("a.cs", "b.cs", 5, 3));
			Assert.Equal(new[] { "a.cs", "b.cs" }, module.PdbState!.Documents.Select(a => a.Url).OrderBy(a => a, StringComparer.Ordinal));
			var body = GetMethod(module, "M1").Body!;
			var instructions = body.Instructions;
			// The last block of an IL offset wins
			Assert.Equal("a.cs", body.GetSequencePoint(instructions[0])!.Document.Url);
			Assert.Equal(5, body.GetSequencePoint(instructions[0])!.StartLine);
			Assert.Equal("b.cs", body.GetSequencePoint(instructions[1])!.Document.Url);
			Assert.Equal(4, body.GetSequencePoint(instructions[1])!.StartLine);
			var docs = module.PdbState.Documents.ToList();
			Assert.Same(docs.Single(a => a.Url == "a.cs"), body.GetSequencePoint(instructions[0])!.Document);
			Assert.Same(docs.Single(a => a.Url == "b.cs"), body.GetSequencePoint(instructions[1])!.Document);
		}

		// The documents of the next body are the documents of the PDB state, also after they've been changed
		// or removed
		[Fact]
		public void RemovedDocumentIsCreatedAgainAndEditedDocumentIsUsed() {
			using var module = LoadWithPdb(CreatePdbWithTwoDocuments("a.cs", "b.cs", 2, 1));
			var state = module.PdbState!;
			var body1 = GetMethod(module, "M1").Body!;
			var a = body1.GetSequencePoint(body1.Instructions[0])!.Document;
			var b = body1.GetSequencePoint(body1.Instructions[1])!.Document;
			Assert.True(state.Remove(a));
			b.Url = "edited.cs";

			var body2 = GetMethod(module, "M2").Body!;
			var a2 = body2.GetSequencePoint(body2.Instructions[0])!.Document;
			Assert.NotSame(a, a2);
			Assert.Equal("a.cs", a2.Url);
			Assert.Same(b, body2.GetSequencePoint(body2.Instructions[1])!.Document);
			Assert.Equal(new[] { "a.cs", "edited.cs" }, state.Documents.Select(x => x.Url).OrderBy(x => x, StringComparer.Ordinal));
		}

		// The symbol reader remembers the document of every symbol document, but that must not keep a
		// removed document alive
		[Fact]
		public void RemovedDocumentThatIsNotUsedCanBeCollected() {
			using var module = LoadWithPdb(CreatePdbWithTwoDocuments("a.cs", "b.cs", 2, 1));
			var removed = RemoveDocumentAndItsSequencePoints(module);
			for (int i = 0; i < 3 && removed.IsAlive; i++) {
				GC.Collect();
				GC.WaitForPendingFinalizers();
			}
			Assert.False(removed.IsAlive);
			GC.KeepAlive(module);
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		static WeakReference RemoveDocumentAndItsSequencePoints(ModuleDef module) {
			var body = GetMethod(module, "M1").Body!;
			var doc = body.GetSequencePoint(body.Instructions[0])!.Document;
			Assert.True(module.PdbState!.Remove(doc));
			body.ClearSequencePoints();
			return new WeakReference(doc);
		}
	}

	/// <summary>
	/// Timing part of <see cref="WindowsPdbRepeatedNameTests"/>: a PDB with N uses of a name of N characters
	/// and one with 4N uses of a name of 4N characters. Hashing the name every time it's used takes 16 times as
	/// long for 4 times the size of the PDB, and the big PDB (less than 1 MB) took seconds.
	/// </summary>
	[Collection(TimingCollection.Name)]
	public class WindowsPdbRepeatedNameTimingTests {
		static string LongName(int length) {
			var chars = new char[length];
			for (int i = 0; i < chars.Length; i++)
				chars[i] = (char)('a' + i % 26);
			return new string(chars);
		}

		static TimeSpan Measure(Action action) {
			var best = TimeSpan.MaxValue;
			for (int i = 0; i < 3; i++) {
				GC.Collect();
				var stopwatch = Stopwatch.StartNew();
				action();
				stopwatch.Stop();
				if (stopwatch.Elapsed < best)
					best = stopwatch.Elapsed;
			}
			return best;
		}

		static void AssertGrowsLikeTheInput(Func<int, Action> create, int size) {
			string? failure = null;
			for (int attempt = 0; attempt < 3; attempt++) {
				var small = Measure(create(size));
				var big = Measure(create(size * 4));
				var limit = TimeSpan.FromTicks(small.Ticks * 10) + TimeSpan.FromMilliseconds(50);
				if (big <= limit)
					return;
				failure = $"size {size}: {small.TotalMilliseconds:0.0} ms, size {size * 4}: {big.TotalMilliseconds:0.0} ms, the limit is {limit.TotalMilliseconds:0.0} ms";
			}
			Assert.Fail(failure);
		}

		static readonly CraftedWindowsPdb.NamedStream NamesStream = new(0, StringTableStream);
		static readonly byte[] NamesName = Encoding.ASCII.GetBytes("/names\0");

		[Fact]
		public void NamedStreamEntriesWithTheSameLongName() => AssertGrowsLikeTheInput(size => {
			var nameData = Concat(NamesName, Encoding.ASCII.GetBytes(LongName(size) + "\0"));
			var entries = new[] { NamesStream }.Concat(Enumerable.Repeat(new CraftedWindowsPdb.NamedStream((uint)NamesName.Length, 100), size)).ToArray();
			var pdb = Create(nameData, entries, new Strings().ToTable());
			return () => Read(pdb).Dispose();
		}, 20000);

		[Fact]
		public void FileInfoEntriesWithTheSameLongName() => AssertGrowsLikeTheInput(size => {
			var strings = new Strings();
			uint id = strings.Add(LongName(size));
			var function = Function(0x06000001, 0, 2, 4);
			var pdb = Create(NamesName, [NamesStream], strings.ToTable(), function, FileInfo(Enumerable.Repeat(id, size)));
			return () => Read(pdb).Dispose();
		}, 20000);

		[Fact]
		public void LineBlocksThatSwitchBetweenDocumentsWithLongNames() => AssertGrowsLikeTheInput(size => {
			var strings = new Strings();
			uint id1 = strings.Add("1" + LongName(size)), id2 = strings.Add("2" + LongName(size));
			var function = Function(0x06000001, 0, 2, 4);
			var blocks = Enumerable.Range(0, size).Select(i => ((uint)(i & 1) * 8, 0U, (uint)i + 1));
			var pdb = Create(NamesName, [NamesStream], strings.ToTable(), function, Concat(FileInfo(new[] { id1, id2 }), Lines(0, 2, blocks)));
			var created = new CreatedModule();
			created.AddMethod("M", OpCodes.Nop.ToInstruction(), OpCodes.Ret.ToInstruction());
			var image = created.Write();
			return () => {
				using var module = ModuleDefMD.Load(image);
				module.LoadPdb(Read(pdb));
				var body = CreatedModule.GetType(module).FindMethod("M")!.Body!;
				Assert.Equal(size, body.GetSequencePoint(body.Instructions[0])!.StartLine);
			};
		}, 20000);
	}
}
