// dnlib: See LICENSE.txt for more info

using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.IO;
using dnlib.PE;
using dnlib.TestUtils;
using dnlib.TestUtils.Dumping;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// The metadata is a list of named streams ("heaps"): the tables (<c>#~</c>) and the data they reference
	/// (<c>#Strings</c>, <c>#US</c>, <c>#GUID</c>, <c>#Blob</c>). A file can have other streams that the CLR
	/// ignores, and the streams can be in any order. The writer can add streams and keep the order of a file.
	/// </summary>
	public class MetadataHeapTests {
		const string Source = "public class C { public static string M() => \"text\"; }";
		static byte[] CompiledImage => CSharpCompiler.Compile(Source).Image;

		// A stream with a name and some bytes
		sealed class CustomHeap : IHeap {
			readonly byte[] data;

			public CustomHeap(string name, byte[] data) {
				Name = name;
				this.data = data;
			}

			public string Name { get; }
			public bool IsEmpty => false;
			public FileOffset FileOffset { get; private set; }
			public RVA RVA { get; private set; }

			public void SetReadOnly() { }

			public void SetOffset(FileOffset offset, RVA rva) {
				FileOffset = offset;
				RVA = rva;
			}

			public uint GetFileLength() => (uint)data.Length;
			public uint GetVirtualSize() => GetFileLength();
			public uint CalculateAlignment() => 0;
			public void WriteTo(DataWriter writer) => writer.WriteBytes(data);
		}

		static string[] GetStreamNames(ModuleDefMD module) => [.. module.Metadata.MetadataHeader.StreamHeaders.Select(a => a.Name)];

		static byte[] Write(ModuleDefMD module, System.Action<ModuleWriterOptions> changeOptions) {
			var options = new ModuleWriterOptions(module);
			changeOptions(options);
			var stream = new MemoryStream();
			module.Write(stream, options);
			return stream.ToArray();
		}

		static readonly byte[] customData = [1, 2, 3, 4, 5, 6, 7, 8];

		// The compiled file with two more streams, and all streams in the reverse order
		static byte[] CreateImageWithCustomHeapsInAnotherOrder() {
			using var module = ModuleDefMD.Load(CompiledImage);
			return Write(module, options => {
				options.MetadataOptions.CustomHeaps.Add(new CustomHeap("#First", customData));
				options.MetadataOptions.CustomHeaps.Add(new CustomHeap("#Second", [9, 9, 9, 9]));
				options.MetadataOptions.MetadataHeapsAdded += (sender, e) => e.Heaps.Reverse();
			});
		}

		[Fact]
		public void DefaultOrderOfTheStreams() {
			using var module = ModuleDefMD.Load(CompiledImage);
			using var written = ModuleDefMD.Load(Write(module, options => { }));
			Assert.Equal(new[] { "#~", "#Strings", "#US", "#GUID", "#Blob" }, GetStreamNames(written));
		}

		[Fact]
		public void CustomHeapsAreWrittenAndTheOrderCanBeChanged() {
			var image = CreateImageWithCustomHeapsInAnotherOrder();

			using (var module = ModuleDefMD.Load(image)) {
				Assert.Equal(new[] { "#Second", "#First", "#Blob", "#GUID", "#US", "#Strings", "#~" }, GetStreamNames(module));
				var custom = module.Metadata.AllStreams.Single(a => a.Name == "#First");
				Assert.Equal(customData, custom.CreateReader().ToArray());
				// The module is read like any other
				Assert.Equal("text", module.Find("C", isReflectionName: true)!.FindMethod("M")!.Body!.Instructions[0].Operand);
			}
			using (var original = ModuleDefMD.Load(CompiledImage))
			using (var module = ModuleDefMD.Load(image))
				ModuleComparer.AssertEqual(original, module);
		}

		// Without PreserveHeapOrder(), the writer creates the default streams in the default order
		[Fact]
		public void CustomHeapsAndTheOrderAreNotKeptByDefault() {
			using var module = ModuleDefMD.Load(CreateImageWithCustomHeapsInAnotherOrder());
			using var written = ModuleDefMD.Load(Write(module, options => { }));
			Assert.Equal(new[] { "#~", "#Strings", "#US", "#GUID", "#Blob" }, GetStreamNames(written));
		}

		[Theory, InlineData(false), InlineData(true)]
		public void PreserveHeapOrderKeepsTheOrderAndTheCustomHeaps(bool addCustomHeaps) {
			using var module = ModuleDefMD.Load(CreateImageWithCustomHeapsInAnotherOrder());
			var written = Write(module, options => options.MetadataOptions.PreserveHeapOrder(module, addCustomHeaps));

			using var writtenModule = ModuleDefMD.Load(written);
			var expected = addCustomHeaps ?
						new[] { "#Second", "#First", "#Blob", "#GUID", "#US", "#Strings", "#~" } :
						["#Blob", "#GUID", "#US", "#Strings", "#~"];
			Assert.Equal(expected, GetStreamNames(writtenModule));
			if (addCustomHeaps)
				Assert.Equal(customData, writtenModule.Metadata.AllStreams.Single(a => a.Name == "#First").CreateReader().ToArray());
			ModuleComparer.AssertEqual(module, writtenModule);
		}

		// Fixed in ed37d6b4: in "uncompressed" metadata (the tables stream is called #-), the CLR uses the first
		// stream with a known name. A second stream with such a name was written as a custom heap, and since the
		// writer creates normal metadata (#~, where the last one is used) it replaced the real stream.
		[Fact]
		public void DuplicateOfAKnownStreamIsNotKeptIfTheMetadataWasUncompressed() {
			byte[] image;
			using (var module = ModuleDefMD.Load(CompiledImage)) {
				image = Write(module, options => {
					// A second #Strings stream with other content, after the real one
					options.MetadataOptions.CustomHeaps.Add(new CustomHeap("#Strings", [0, (byte)'X', 0, 0]));
				});
			}
			image = new MetadataPatcher(image).RenameStream("#~", "#-").ToArray();

			using (var module = ModuleDefMD.Load(image)) {
				Assert.False(module.Metadata.IsCompressed);
				Assert.Equal(2, GetStreamNames(module).Count(a => a == "#Strings"));
				Assert.NotNull(module.Find("C", isReflectionName: true));

				var written = Write(module, options => options.MetadataOptions.PreserveHeapOrder(module, addCustomHeaps: true));

				using var writtenModule = ModuleDefMD.Load(written);
				Assert.Single(GetStreamNames(writtenModule), "#Strings");
				Assert.NotNull(writtenModule.Find("C", isReflectionName: true));
				ModuleComparer.AssertEqual(module, writtenModule);
			}
		}

		// The number of heaps has 16 bits: the low 16 bits were written without an error (or it was an OverflowException in a
		// checked build), and the file couldn't be read
		[Theory, InlineData(false), InlineData(true)]
		public void MoreThan65535HeapsIsAnError(bool customHeapsFirst) {
			using var module = ModuleDefMD.Load(CompiledImage);
			byte[] WriteHeaps(ILogger? logger) => Write(module, options => {
				options.Logger = logger;
				for (int i = 0; i < 0x10000; i++)
					options.MetadataOptions.CustomHeaps.Add(new CustomHeap("#C", []));
				if (customHeapsFirst)
					options.MetadataOptions.MetadataHeapsAdded += (sender, e) => e.Heaps.Reverse();
			});

			Assert.Contains("too many metadata heaps", Assert.Throws<ModuleWriterException>(() => WriteHeaps(null)).Message, System.StringComparison.Ordinal);
			using var written = ModuleDefMD.Load(WriteHeaps(DummyLogger.NoThrowInstance));
			var names = GetStreamNames(written);
			Assert.Equal(0xFFFF, names.Length);
			Assert.Equal(new[] { "#Blob", "#GUID", "#Strings", "#US", "#~" }, names.Where(a => a != "#C").OrderBy(a => a, System.StringComparer.Ordinal));
			ModuleComparer.AssertEqual(module, written);
		}

		// A file with #~ metadata can have an unused heap with a known name (the last one is used). If the new file has #- metadata, the
		// first one is used, and it also ignores the case.
		[Theory]
		[InlineData("#Strings", true)]
		[InlineData("#US", true)]
		[InlineData("#Blob", true)]
		[InlineData("#GUID", true)]
		[InlineData("#strings", true)]
		[InlineData("#JTD", true)]
		[InlineData("#Other", false)]
		public void UnusedHeapsOfTheFileAreNotUsedByTheNewFile(string name, bool isUsed) {
			byte[] image;
			using (var module = ModuleDefMD.Load(CompiledImage)) {
				image = Write(module, options => {
					options.MetadataOptions.CustomHeaps.Add(new CustomHeap(name, [0, (byte)'X', 0, 0]));
					options.MetadataOptions.MetadataHeapsAdded += (sender, e) => e.Heaps.Reverse();
				});
			}

			using (var module = ModuleDefMD.Load(image)) {
				Assert.True(module.Metadata.IsCompressed);
				Assert.Equal(name, GetStreamNames(module)[0]);
				foreach (bool enc in new[] { false, true }) {
					var warnings = new WarningCounter();
					var written = Write(module, options => {
						options.MetadataOptions.PreserveHeapOrder(module, addCustomHeaps: true);
						options.MetadataOptions.TablesHeapOptions.UseENC = enc;
						options.Logger = warnings;
					});

					using var writtenModule = ModuleDefMD.Load(written);
					Assert.Equal(!enc, writtenModule.Metadata.IsCompressed);
					Assert.Equal(enc && isUsed ? 5 : 6, GetStreamNames(writtenModule).Length);
					Assert.Equal(enc && isUsed ? 1 : 0, warnings.Count);
					ModuleComparer.AssertEqual(module, writtenModule);
				}
			}
		}

		sealed class WarningCounter : ILogger {
			public int Count { get; private set; }
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				Assert.Equal(LoggerEvent.Warning, loggerEvent);
				Count++;
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent > LoggerEvent.Warning;
		}

		// The size flags of the heaps weren't set, and System.Reflection.Metadata read 2-byte columns
		[Theory, InlineData(false), InlineData(true)]
		public void BigColumnsCanBeReadByOtherReaders(bool uncompressed) {
			using var module = ModuleDefMD.Load(CompiledImage);
			var written = Write(module, options => {
				options.MetadataOptions.TablesHeapOptions.ForceBigColumns = true;
				options.MetadataOptions.TablesHeapOptions.UseENC = uncompressed;
				options.MetadataOptions.CustomHeaps.Add(new CustomHeap("#JTD", []));
			});

			using (var writtenModule = ModuleDefMD.Load(written)) {
				const MDStreamFlags sizeFlags = MDStreamFlags.BigStrings | MDStreamFlags.BigGUID | MDStreamFlags.BigBlob;
				Assert.Equal(sizeFlags, writtenModule.TablesStream.Flags & sizeFlags);
			}
			// The CLR ignores the #JTD heap if the tables heap is #~, and only .NET's Mono knows it (it's for hot reload deltas)
			if (!uncompressed)
				return;
			using (var peReader = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(written))) {
				var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(peReader);
				Assert.Equal(module.Types.Select(a => a.Name.String), reader.TypeDefinitions.Select(a => reader.GetString(reader.GetTypeDefinition(a).Name)));
			}
			using (var writtenModule = ModuleDefMD.Load(written))
				ModuleComparer.AssertEqual(module, writtenModule);
			if (!TestRuntime.IsMono) {
				using var loaded = new LoadedAssembly(written);
				Assert.Equal("text", loaded.Assembly.GetType("C")!.GetMethod("M")!.Invoke(null, null));
			}
		}

		// No CLR loads a file that has a heap with an empty name
		[Theory]
		[InlineData("", true)]
		[InlineData("#A\0B", false)]
		public void NameThatCannotBeRead(string name, bool isError) {
			using var module = ModuleDefMD.Load(CompiledImage);
			byte[] WriteHeap(ILogger? logger) => Write(module, options => {
				options.Logger = logger;
				options.MetadataOptions.CustomHeaps.Add(new CustomHeap(name, customData));
			});

			if (isError)
				Assert.Contains("empty name", Assert.Throws<ModuleWriterException>(() => WriteHeap(null)).Message, System.StringComparison.Ordinal);
			else {
				var warnings = new WarningCounter();
				WriteHeap(warnings);
				Assert.Equal(1, warnings.Count);
			}

			// A heap of the original file can be kept
			using var original = ModuleDefMD.Load(WriteHeap(DummyLogger.NoThrowInstance));
			using var written = ModuleDefMD.Load(Write(original, options => options.MetadataOptions.PreserveHeapOrder(original, addCustomHeaps: true)));
			Assert.Equal(GetStreamNames(original), GetStreamNames(written));
			Assert.Equal(6, GetStreamNames(written).Length);
		}

		// A listener can add the rows. System.Reflection.Metadata doesn't read the table if it's in a #~ heap.
		[Fact]
		public void ENCMapTableNeedsUncompressedMetadata() {
			using var module = ModuleDefMD.Load(CompiledImage);
			var written = Write(module, options => options.WriterEvent += (sender, e) => {
				if (e.Event == ModuleWriterEvent.MDEndCreateTables)
					e.Writer.Metadata.TablesHeap.ENCMapTable.Add(new RawENCMapRow(0x06000001));
			});

			using (var writtenModule = ModuleDefMD.Load(written)) {
				Assert.False(writtenModule.Metadata.IsCompressed);
				Assert.Equal(1U, writtenModule.TablesStream.ENCMapTable.Rows);
				ModuleComparer.AssertEqual(module, writtenModule);
			}
			using var peReader = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(written));
			var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(peReader);
			Assert.Single(System.Reflection.Metadata.Ecma335.MetadataReaderExtensions.GetEditAndContinueMapEntries(reader));
		}
	}
}
