// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using dnlib.TestUtils.Dumping;
using Xunit;
using PEHeaders = System.Reflection.PortableExecutable.PEHeaders;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// The options of the writer that set fields of the PE headers and of the .NET header, and the events it
	/// raises while it writes. The written headers are read by System.Reflection.Metadata.
	/// </summary>
	public class WriterOptionsTests {
		const string Source = "public class Program { public static int Main() { return 0; } }";
		static readonly Lazy<byte[]> compiledExe = new(() =>
			CSharpCompiler.Compile(Source, new CSharpCompilerOptions { OutputKind = Microsoft.CodeAnalysis.OutputKind.ConsoleApplication }).Image);

		static byte[] Write(Action<ModuleWriterOptions> changeOptions) {
			using var module = ModuleDefMD.Load(compiledExe.Value);
			var options = new ModuleWriterOptions(module);
			changeOptions(options);
			var stream = new MemoryStream();
			module.Write(stream, options);
			return stream.ToArray();
		}

		static T ReadHeaders<T>(byte[] image, Func<PEHeaders, T> read) {
			using var peReader = new PEReader(ImmutableArray.Create(image));
			return read(peReader.PEHeaders);
		}

		// Fixed in this commit: a FileAlignment less than 8 was the error "Chunk alignment is too big". The chunks in a
		// section are aligned by RVA, their file offsets don't have to be aligned.
		[Theory]
		[InlineData(1U)]
		[InlineData(2U)]
		[InlineData(4U)]
		public void FileAlignmentCanBeSmallerThanTheAlignmentOfTheChunks(uint fileAlignment) {
			var written = Write(options => options.PEHeadersOptions.FileAlignment = fileAlignment);
			Assert.Equal((int)fileAlignment, ReadHeaders(written, a => a.PEHeader!.FileAlignment));
			using (var original = ModuleDefMD.Load(compiledExe.Value))
			using (var module = ModuleDefMD.Load(written))
				ModuleComparer.AssertEqual(original, module, new ModuleDumpOptions { MaxStack = true });
			using var peReader = new PEReader(ImmutableArray.Create(written));
			var reader = peReader.GetMetadataReader();
			Assert.Contains("Program", reader.TypeDefinitions.Select(a => reader.GetString(reader.GetTypeDefinition(a).Name)));
		}

		[Fact]
		public void OptionalHeaderFieldsAreWritten() {
			var written = Write(options => {
				var headers = options.PEHeadersOptions;
				headers.ImageBase = 0x10000000;
				headers.SectionAlignment = 0x4000;
				headers.FileAlignment = 0x1000;
				headers.MajorLinkerVersion = 12;
				headers.MinorLinkerVersion = 34;
				headers.MajorOperatingSystemVersion = 6;
				headers.MinorOperatingSystemVersion = 1;
				headers.MajorImageVersion = 7;
				headers.MinorImageVersion = 8;
				headers.MajorSubsystemVersion = 6;
				headers.MinorSubsystemVersion = 2;
				headers.SizeOfStackReserve = 0x200000;
				headers.SizeOfStackCommit = 0x2000;
				headers.SizeOfHeapReserve = 0x300000;
				headers.SizeOfHeapCommit = 0x3000;
				headers.Subsystem = dnlib.PE.Subsystem.WindowsGui;
				headers.DllCharacteristics = dnlib.PE.DllCharacteristics.NxCompat | dnlib.PE.DllCharacteristics.TerminalServerAware;
			});

			var header = ReadHeaders(written, a => a.PEHeader!);
			Assert.Equal(0x10000000UL, header.ImageBase);
			Assert.Equal(0x4000, header.SectionAlignment);
			Assert.Equal(0x1000, header.FileAlignment);
			Assert.Equal((12, 34), (header.MajorLinkerVersion, header.MinorLinkerVersion));
			Assert.Equal((6, 1), (header.MajorOperatingSystemVersion, header.MinorOperatingSystemVersion));
			Assert.Equal((7, 8), (header.MajorImageVersion, header.MinorImageVersion));
			Assert.Equal((6, 2), (header.MajorSubsystemVersion, header.MinorSubsystemVersion));
			Assert.Equal((0x200000UL, 0x2000UL), (header.SizeOfStackReserve, header.SizeOfStackCommit));
			Assert.Equal((0x300000UL, 0x3000UL), (header.SizeOfHeapReserve, header.SizeOfHeapCommit));
			Assert.Equal(Subsystem.WindowsGui, header.Subsystem);
			Assert.Equal(DllCharacteristics.NxCompatible | DllCharacteristics.TerminalServerAware, header.DllCharacteristics);

			// The sections are where the alignments say
			var sections = ReadHeaders(written, a => a.SectionHeaders);
			Assert.All(sections, a => Assert.Equal(0, a.VirtualAddress % 0x4000));
			Assert.All(sections, a => Assert.Equal(0, a.PointerToRawData % 0x1000));
			Assert.Equal(0, written.Length % 0x1000);
			using var module = ModuleDefMD.Load(written);
			Assert.Equal("Main", module.EntryPoint!.Name);
		}

		[Fact]
		public void FileHeaderFieldsAreWritten() {
			var written = Write(options => {
				options.PEHeadersOptions.TimeDateStamp = 0x12345678;
				// The Dll flag isn't an option: the kind of the module decides it, see ModuleDefTests
				options.PEHeadersOptions.Characteristics = dnlib.PE.Characteristics.ExecutableImage | dnlib.PE.Characteristics.LargeAddressAware | dnlib.PE.Characteristics.Dll;
				// The compiler's file is deterministic: its timestamp is calculated, see DeterministicWriteTests
				options.PdbOptions &= ~PdbWriterOptions.Deterministic;
			});

			var header = ReadHeaders(written, a => a.CoffHeader);
			Assert.Equal(0x12345678, header.TimeDateStamp);
			Assert.Equal(Characteristics.ExecutableImage | Characteristics.LargeAddressAware, header.Characteristics);
		}

		[Fact]
		public void DotNetHeaderFieldsAreWritten() {
			var written = Write(options => {
				options.Cor20HeaderOptions.MajorRuntimeVersion = 2;
				options.Cor20HeaderOptions.MinorRuntimeVersion = 5;
				options.Cor20HeaderOptions.Flags = dnlib.DotNet.MD.ComImageFlags.ILOnly | dnlib.DotNet.MD.ComImageFlags.Bit32Required;
			});

			var header = ReadHeaders(written, a => a.CorHeader!);
			Assert.Equal((2, 5), (header.MajorRuntimeVersion, header.MinorRuntimeVersion));
			Assert.Equal(CorFlags.ILOnly | CorFlags.Requires32Bit, header.Flags);
		}

		[Fact]
		public void MetadataHeaderFieldsAreWritten() {
			var written = Write(options => {
				options.MetadataOptions.MetadataHeaderOptions.VersionString = "v9.8.7";
				options.MetadataOptions.TablesHeapOptions.MajorVersion = 2;
				options.MetadataOptions.TablesHeapOptions.MinorVersion = 0;
			});

			using (var peReader = new PEReader(ImmutableArray.Create(written)))
				Assert.Equal("v9.8.7", System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(peReader).MetadataVersion);
			using var module = ModuleDefMD.Load(written);
			Assert.Equal("v9.8.7", module.RuntimeVersion);
			Assert.Equal((ushort)0x0200, module.TablesHeaderVersion);
		}

		// The writer tells listeners what it's doing: the events are raised in the order of the enum
		[Fact]
		public void WriterEventsAreRaisedInOrder() {
			var events = new List<ModuleWriterEvent>();
			Write(options => options.WriterEvent += (sender, e) => {
				Assert.NotNull(e.Writer);
				events.Add(e.Event);
			});

			Assert.Equal(ModuleWriterEvent.Begin, events[0]);
			Assert.Equal(ModuleWriterEvent.End, events[events.Count - 1]);
			Assert.Equal(events.OrderBy(a => (int)a), events);
			Assert.Equal(events.Count, events.Distinct().Count());
			Assert.Contains(ModuleWriterEvent.MDEndCreateTables, events);
			Assert.Contains(ModuleWriterEvent.BeginWriteChunks, events);
			Assert.Contains(ModuleWriterEvent.EndWritePEChecksum, events);
			// Every event of the enum is raised
			Assert.Equal(Enum.GetValues(typeof(ModuleWriterEvent)).Length, events.Count);
		}

		[Fact]
		public void ProgressGoesFromZeroToOne() {
			var progress = new List<double>();
			Write(options => options.ProgressUpdated += (sender, e) => progress.Add(e.Progress));

			Assert.True(progress.Count > 5);
			Assert.Equal(1.0, progress[progress.Count - 1]);
			Assert.All(progress, a => Assert.InRange(a, 0.0, 1.0));
			// It never goes back (it did, by a tiny amount, between two steps of the metadata writer)
			Assert.Equal(progress.OrderBy(a => a), progress);
		}

		// A listener can change the file before it's written, eg. add a section
		[Fact]
		public void ListenerCanAddASection() {
			var written = Write(options => options.WriterEvent += (sender, e) => {
				if (e.Event == ModuleWriterEvent.PESectionsCreated) {
					var section = new PESection(".extra", 0x40000040);
					section.Add(new ByteArrayChunk([1, 2, 3, 4, 5]), 4);
					e.Writer.AddSection(section);
				}
			});

			var extra = ReadHeaders(written, a => a.SectionHeaders).Single(a => a.Name == ".extra");
			Assert.Equal(5, extra.VirtualSize);
			Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, written.Skip(extra.PointerToRawData).Take(5));
			Assert.Equal(0, AssemblyRunner.RunEntryPoint(written));
		}

		// A section that's empty has no section header
		[Fact]
		public void AnEmptySectionHasNoHeader() {
			var written = Write(options => options.WriterEvent += (sender, e) => {
				if (e.Event == ModuleWriterEvent.PESectionsCreated)
					e.Writer.AddSection(new PESection(".empty", 0x40000040));
			});

			Assert.DoesNotContain(".empty", ReadHeaders(written, a => a.SectionHeaders).Select(a => a.Name));
			Assert.Equal(0, AssemblyRunner.RunEntryPoint(written));
		}

		// The alignments must be powers of two and the file alignment can't be bigger than the section
		// alignment. If the error is ignored, the default alignments are used.
		[Fact]
		public void InvalidAlignmentIsAnErrorAndTheDefaultsAreUsedIfItIsIgnored() {
			var exception = Assert.Throws<ModuleWriterException>(() => Write(options => options.PEHeadersOptions.FileAlignment = 0x300));
			Assert.Contains("Invalid PE alignment", exception.Message, StringComparison.Ordinal);

			var written = Write(options => {
				options.PEHeadersOptions.FileAlignment = 0x300;
				options.Logger = DummyLogger.NoThrowInstance;
			});
			Assert.Equal(0x200, ReadHeaders(written, a => a.PEHeader!.FileAlignment));
			Assert.Equal(0x2000, ReadHeaders(written, a => a.PEHeader!.SectionAlignment));
			Assert.Equal(0, AssemblyRunner.RunEntryPoint(written));
		}

		// Without characteristics in the options, a 64-bit file is a large address aware executable image
		[Fact]
		public void DefaultCharacteristicsOfA64BitFile() {
			var written = Write(options => {
				options.PEHeadersOptions.Machine = dnlib.PE.Machine.AMD64;
				options.PEHeadersOptions.Characteristics = null;
			});
			Assert.Equal(System.Reflection.PortableExecutable.Characteristics.ExecutableImage | System.Reflection.PortableExecutable.Characteristics.LargeAddressAware,
				ReadHeaders(written, a => a.CoffHeader.Characteristics));
		}

		// The options of an x86 file have its characteristics. A 64-bit program without LargeAddressAware can only use 2 GB of memory.
		[Fact]
		public void AnX86FileThatIsWrittenAsA64BitFileHasTheFlagsOfA64BitFile() {
			var x86File = CSharpCompiler.Compile(Source, new CSharpCompilerOptions {
				OutputKind = Microsoft.CodeAnalysis.OutputKind.ConsoleApplication,
				Platform = Microsoft.CodeAnalysis.Platform.X86,
			}).Image;
			using var module = ModuleDefMD.Load(x86File);
			byte[] WriteModule(ModuleWriterOptions options) {
				options.Cor20HeaderOptions.Flags &= ~dnlib.DotNet.MD.ComImageFlags.Bit32Required;
				var stream = new MemoryStream();
				module.Write(stream, options);
				return stream.ToArray();
			}

			var optionsMachine = new ModuleWriterOptions(module);
			optionsMachine.PEHeadersOptions.Machine = dnlib.PE.Machine.AMD64;
			var written = ReadHeaders(WriteModule(optionsMachine), a => a.CoffHeader.Characteristics);
			module.Machine = dnlib.PE.Machine.AMD64;
			var written2 = ReadHeaders(WriteModule(new ModuleWriterOptions(module)), a => a.CoffHeader.Characteristics);

			Assert.Equal(written2, written);
			Assert.Equal(System.Reflection.PortableExecutable.Characteristics.LargeAddressAware,
				written & (System.Reflection.PortableExecutable.Characteristics.LargeAddressAware | System.Reflection.PortableExecutable.Characteristics.Bit32Machine));

			// Without Bit32Machine, it can be a 64-bit file that was linked with /LARGEADDRESSAWARE:NO
			var options = new ModuleWriterOptions(module);
			options.PEHeadersOptions.Characteristics &= ~dnlib.PE.Characteristics.LargeAddressAware;
			Assert.Equal((System.Reflection.PortableExecutable.Characteristics)0,
				ReadHeaders(WriteModule(options), a => a.CoffHeader.Characteristics) & System.Reflection.PortableExecutable.Characteristics.LargeAddressAware);
		}

		// Fixed in this commit: the image base was truncated to 32 bits (0x80000000 here). The options of a module
		// that was read have the image base of its file, so every 64-bit file that was written as a 32-bit file
		// got a truncated image base. Found by the checked-arithmetic build.
		[Fact]
		public void ImageBaseOfA64BitFileIsNotUsedByA32BitFile() {
			var file64 = Write(options => {
				options.PEHeadersOptions.Machine = dnlib.PE.Machine.AMD64;
				options.PEHeadersOptions.ImageBase = 0x180000000;
			});
			Assert.Equal(0x180000000UL, ReadHeaders(file64, a => a.PEHeader!.ImageBase));

			byte[] file32;
			using (var module = ModuleDefMD.Load(file64)) {
				var options = new ModuleWriterOptions(module);
				Assert.Equal(0x180000000UL, options.PEHeadersOptions.ImageBase);
				options.PEHeadersOptions.Machine = dnlib.PE.Machine.I386;
				var stream = new MemoryStream();
				module.Write(stream, options);
				file32 = stream.ToArray();
			}
			Assert.Equal(System.Reflection.PortableExecutable.PEMagic.PE32, ReadHeaders(file32, a => a.PEHeader!.Magic));
			// The default image base of a 32-bit exe
			Assert.Equal(0x00400000UL, ReadHeaders(file32, a => a.PEHeader!.ImageBase));
		}

		// Fixed in this commit: a stack or heap size that doesn't fit in the 32-bit header was truncated (4 GB + 1
		// was written as 1). It's replaced by the default size, like the image base.
		[Fact]
		public void StackAndHeapSizesThatDoNotFitInA32BitHeaderAreTheDefaultSizes() {
			var written = Write(options => {
				var headers = options.PEHeadersOptions;
				headers.Machine = dnlib.PE.Machine.I386;
				headers.SizeOfStackReserve = 0x1_0000_0001;
				headers.SizeOfStackCommit = 0x1_0000_0002;
				headers.SizeOfHeapReserve = ulong.MaxValue;
				headers.SizeOfHeapCommit = 0x1_0000_0000;
			});
			var header = ReadHeaders(written, a => a.PEHeader!);
			Assert.Equal(System.Reflection.PortableExecutable.PEMagic.PE32, header.Magic);
			Assert.Equal((0x00100000UL, 0x00001000UL), (header.SizeOfStackReserve, header.SizeOfStackCommit));
			Assert.Equal((0x00100000UL, 0x00001000UL), (header.SizeOfHeapReserve, header.SizeOfHeapCommit));

			// The biggest sizes that fit are written
			written = Write(options => {
				var headers = options.PEHeadersOptions;
				headers.Machine = dnlib.PE.Machine.I386;
				headers.SizeOfStackReserve = uint.MaxValue;
				headers.SizeOfHeapReserve = uint.MaxValue;
			});
			header = ReadHeaders(written, a => a.PEHeader!);
			Assert.Equal(((ulong)uint.MaxValue, (ulong)uint.MaxValue), (header.SizeOfStackReserve, header.SizeOfHeapReserve));
		}

		// Windows doesn't start a program if a commit size is bigger than its reserve size, or if the stack has no space for its
		// guard pages (checked with .NET Framework programs). The defaults of 32-bit and
		// 64-bit files aren't the same.
		[Theory]
		[InlineData(dnlib.PE.Machine.AMD64, dnlib.PE.Machine.I386, null, 0x200000UL, 0x300000UL, 0x300000UL, 0x200000UL)]
		[InlineData(dnlib.PE.Machine.AMD64, dnlib.PE.Machine.I386, null, 0x100000UL, 0x200000UL, 0x100000UL, 0x100000UL)]
		[InlineData(dnlib.PE.Machine.AMD64, dnlib.PE.Machine.I386, null, 0xF8000UL, 0x100000UL, 0x100000UL, 0xF8000UL)]
		[InlineData(dnlib.PE.Machine.AMD64, dnlib.PE.Machine.I386, null, 0xFFFF0000UL, 0xFFFFFFFFUL, 0xFFFFFFFFUL, 0xFFFF0000UL)]
		[InlineData(dnlib.PE.Machine.AMD64, dnlib.PE.Machine.AMD64, null, 0x3F8000UL, 0x400000UL, 0x4F8000UL, 0x3F8000UL)]
		[InlineData(dnlib.PE.Machine.I386, dnlib.PE.Machine.AMD64, 0x1000UL, null, 0x1000UL, 0x1000UL, 0x1000UL)]
		[InlineData(dnlib.PE.Machine.AMD64, dnlib.PE.Machine.I386, 0x800000UL, 0x200000UL, 0x800000UL, 0x800000UL, 0x200000UL)]
		public void TheDefaultStackAndHeapSizesFitTheOtherSize(dnlib.PE.Machine from, dnlib.PE.Machine to, ulong? reserve, ulong? commit, ulong expectedStackReserve, ulong expectedHeapReserve, ulong expectedCommit) {
			var file = Write(options => {
				var headers = options.PEHeadersOptions;
				headers.Machine = from;
				headers.SizeOfStackReserve = headers.SizeOfHeapReserve = reserve;
				headers.SizeOfStackCommit = headers.SizeOfHeapCommit = commit;
			});

			using var module = ModuleDefMD.Load(file);
			var newOptions = new ModuleWriterOptions(module);
			newOptions.PEHeadersOptions.Machine = to;
			var stream = new MemoryStream();
			module.Write(stream, newOptions);

			var header = ReadHeaders(stream.ToArray(), a => a.PEHeader!);
			Assert.Equal((expectedStackReserve, expectedCommit), (header.SizeOfStackReserve, header.SizeOfStackCommit));
			Assert.Equal((expectedHeapReserve, expectedCommit), (header.SizeOfHeapReserve, header.SizeOfHeapCommit));
		}

		// The default options of a module depend on the runtime that the module is for: a file for .NET Framework
		// 1.x has the older versions in its headers (its tables have no generics), unless the module itself has
		// versions (a new module and a module that was read from a file have them).
		[Theory]
		[InlineData(MDHeaderRuntimeVersion.MS_CLR_10, 0x00020000U, 0x0100)]
		[InlineData(MDHeaderRuntimeVersion.MS_CLR_11, 0x00020000U, 0x0100)]
		[InlineData(MDHeaderRuntimeVersion.MS_CLR_20, 0x00020005U, 0x0200)]
		[InlineData(MDHeaderRuntimeVersion.MS_CLR_40, 0x00020005U, 0x0200)]
		public void HeaderVersionsAreTheOnesOfTheModulesRuntime(string runtimeVersion, uint expectedRuntimeVersion, int expectedTablesVersion) {
			var created = new CreatedModule();
			created.Module.RuntimeVersion = runtimeVersion;
			// A new module has versions
			Assert.NotNull(created.Module.Cor20HeaderRuntimeVersion);
			Assert.NotNull(created.Module.TablesHeaderVersion);
			created.Module.Cor20HeaderRuntimeVersion = null;
			created.Module.TablesHeaderVersion = null;

			using (var module = created.WriteAndRead()) {
				Assert.Equal(runtimeVersion, module.RuntimeVersion);
				Assert.Equal(expectedRuntimeVersion, module.Cor20HeaderRuntimeVersion);
				Assert.Equal((ushort)expectedTablesVersion, module.TablesHeaderVersion);
				Assert.Equal(runtimeVersion is MDHeaderRuntimeVersion.MS_CLR_10 or MDHeaderRuntimeVersion.MS_CLR_11, module.IsClr1x);
			}

			// The versions of the module are used if it has them
			created.Module.Cor20HeaderRuntimeVersion = 0x00030007;
			created.Module.TablesHeaderVersion = 0x0101;
			using (var module = created.WriteAndRead()) {
				Assert.Equal(0x00030007U, module.Cor20HeaderRuntimeVersion);
				Assert.Equal((ushort)0x0101, module.TablesHeaderVersion);
			}
		}

		// Tables v1.1 (a beta of generics) have a Kind column in the GenericParam table: the type of the generic
		// parameter. A tables heap of another version doesn't have it.
		[Fact]
		public void TablesVersion11HaveTheKindOfAGenericParameter() {
			var created = new CreatedModule();
			created.Module.TablesHeaderVersion = 0x0101;
			var parameter = new GenericParamUser(0, GenericParamAttributes.NonVariant, "T") { Kind = created.Module.CorLibTypes.Int32.TypeDefOrRef };
			created.Type.GenericParameters.Add(parameter);

			using (var module = created.WriteAndRead()) {
				Assert.Equal((ushort)0x0101, module.TablesHeaderVersion);
				Assert.Equal(5, module.TablesStream.GenericParamTable.Columns.Count);
				var written = CreatedModule.GetType(module).GenericParameters.Single();
				Assert.Equal("T", written.Name);
				Assert.Equal("System.Int32", written.Kind!.FullName);
			}

			created.Module.TablesHeaderVersion = 0x0200;
			using (var module = created.WriteAndRead()) {
				Assert.Equal(4, module.TablesStream.GenericParamTable.Columns.Count);
				Assert.Null(CreatedModule.GetType(module).GenericParameters.Single().Kind);
			}
		}
	}
}
