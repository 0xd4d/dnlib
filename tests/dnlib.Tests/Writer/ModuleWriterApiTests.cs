// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// The parts of <see cref="ModuleWriterBase"/> that a listener of the writer's events uses: the chunks that
	/// the writer creates (they don't exist before <c>Write()</c>), the options, and how the ID of a portable PDB
	/// is created.
	/// </summary>
	public class ModuleWriterApiTests {
		static CreatedModule CreateModule() {
			var created = new CreatedModule();
			created.AddMethod("Method", OpCodes.Ret.ToInstruction());
			return created;
		}

		// The chunks are created by Write()
		[Fact]
		public void TheChunksDoNotExistBeforeWrite() {
			var created = CreateModule();
			var writer = new ModuleWriter(created.Module, new ModuleWriterOptions(created.Module));

			Assert.Throws<InvalidOperationException>(() => writer.Constants);
			Assert.Throws<InvalidOperationException>(() => writer.MethodBodies);
			Assert.Throws<InvalidOperationException>(() => writer.NetResources);
			Assert.Throws<InvalidOperationException>(() => writer.DestinationStream);
			Assert.Throws<InvalidOperationException>(() => writer.Metadata);
			Assert.False(writer.IsNativeWriter);
		}

		[Fact]
		public void TheChunksExistWhileTheModuleIsWritten() {
			var created = CreateModule();
			var options = new ModuleWriterOptions(created.Module);
			var stream = new MemoryStream();
			bool asked = false;
			options.WriterEvent += (sender, e) => {
				if (e.Event != ModuleWriterEvent.End)
					return;
				var writer = e.Writer;
				Assert.NotNull(writer.Constants);
				Assert.NotNull(writer.MethodBodies);
				Assert.NotNull(writer.NetResources);
				Assert.Same(stream, writer.DestinationStream);
				Assert.Contains(writer.Sections, a => a.Name == ".text");
				Assert.Null(writer.Win32Resources);
				Assert.Null(writer.StrongNameSignature);
				asked = true;
			};

			created.Module.Write(stream, options);

			Assert.True(asked);
		}

		// A ModuleWriter's own chunks (the PE headers, the import table and the startup stub of a 32-bit file, ...)
		// are created by Write(). They're in the sections they're written to.
		[Fact]
		public void TheChunksOfAModuleWriterExistOnlyAfterTheyAreCreated() {
			var created = CreateModule();
			var options = new ModuleWriterOptions(created.Module);
			var writer = new ModuleWriter(created.Module, options);
			Assert.Throws<InvalidOperationException>(() => writer.TextSection);
			Assert.Throws<InvalidOperationException>(() => writer.RelocSection);
			Assert.Throws<InvalidOperationException>(() => writer.PEHeaders);
			Assert.Throws<InvalidOperationException>(() => writer.ImportAddressTable);
			Assert.Throws<InvalidOperationException>(() => writer.ImageCor20Header);
			Assert.Throws<InvalidOperationException>(() => writer.ImportDirectory);
			Assert.Throws<InvalidOperationException>(() => writer.StartupStub);
			Assert.Throws<InvalidOperationException>(() => writer.RelocDirectory);
			Assert.Null(writer.RsrcSection);

			bool asked = false;
			options.WriterEvent += (sender, e) => {
				if (e.Event != ModuleWriterEvent.End)
					return;
				var moduleWriter = (ModuleWriter)e.Writer;
				Assert.Equal(".text", moduleWriter.TextSection.Name);
				Assert.Equal(".reloc", moduleWriter.RelocSection.Name);
				Assert.Same(moduleWriter.RelocSection, moduleWriter.Sections[moduleWriter.Sections.Count - 1]);
				Assert.Same(moduleWriter.Sections, moduleWriter.PEHeaders.PESections);
				Assert.Null(moduleWriter.RsrcSection);
				// The 32-bit startup stub jumps to the function that the import table imports
				var text = moduleWriter.TextSection;
				foreach (var chunk in new IChunk[] { moduleWriter.ImportAddressTable, moduleWriter.ImageCor20Header, moduleWriter.ImportDirectory, moduleWriter.StartupStub }) {
					Assert.True(chunk.FileOffset >= text.FileOffset && chunk.FileOffset < text.FileOffset + text.GetFileLength());
					Assert.Equal((uint)chunk.RVA - (uint)text.RVA, (uint)chunk.FileOffset - (uint)text.FileOffset);
				}
				Assert.True(moduleWriter.RelocDirectory.RVA >= moduleWriter.RelocSection.RVA);
				asked = true;
			};
			writer.Write(new MemoryStream());

			Assert.True(asked);
		}

		// AddSection() adds a section before the .reloc section, which must be the last section
		[Fact]
		public void AddSectionAddsTheSectionBeforeTheRelocSection() {
			var created = CreateModule();
			var options = new ModuleWriterOptions(created.Module);
			var section = new PESection(".added", 0x40000040);
			section.Add(new ByteArrayChunk([1, 2, 3]), 4);
			options.WriterEvent += (sender, e) => {
				if (e.Event == ModuleWriterEvent.PESectionsCreated)
					e.Writer.AddSection(section);
			};
			var stream = new MemoryStream();

			created.Module.Write(stream, options);

			using var peReader = new PEReader(ImmutableArray.Create(stream.ToArray()));
			Assert.Equal(new[] { ".text", ".added", ".reloc" }, peReader.PEHeaders.SectionHeaders.Select(a => a.Name));
		}

		// A 64-bit file has no relocations, so a listener can remove the .reloc section. AddSection() then adds the
		// section at the end.
		[Fact]
		public void AddSectionAddsTheSectionAtTheEndIfThereIsNoRelocSection() {
			var created = CreateModule();
			var options = new ModuleWriterOptions(created.Module);
			options.PEHeadersOptions.Machine = dnlib.PE.Machine.AMD64;
			var section = new PESection(".added", 0x40000040);
			section.Add(new ByteArrayChunk([1, 2, 3]), 4);
			options.WriterEvent += (sender, e) => {
				if (e.Event == ModuleWriterEvent.PESectionsCreated) {
					var writer = (ModuleWriter)e.Writer;
					Assert.True(writer.Sections.Remove(writer.RelocSection));
					writer.AddSection(section);
				}
			};
			var stream = new MemoryStream();

			created.Module.Write(stream, options);

			using var peReader = new PEReader(ImmutableArray.Create(stream.ToArray()));
			Assert.Equal(new[] { ".text", ".added" }, peReader.PEHeaders.SectionHeaders.Select(a => a.Name));
		}

		// A section that's added after the .reloc section (not with AddSection()) is an error
		[Fact]
		public void ASectionAfterTheRelocSectionIsAnError() {
			var created = CreateModule();
			var options = new ModuleWriterOptions(created.Module);
			var section = new PESection(".added", 0x40000040);
			section.Add(new ByteArrayChunk([1, 2, 3]), 4);
			options.WriterEvent += (sender, e) => {
				if (e.Event == ModuleWriterEvent.PESectionsCreated)
					e.Writer.Sections.Add(section);
			};

			var exception = Assert.Throws<InvalidOperationException>(() => created.Module.Write(new MemoryStream(), options));
			Assert.Contains("Reloc section must be the last section", exception.Message, StringComparison.Ordinal);
		}

		// Is64Bit is true if the machine in the PE options is a 64-bit machine. Without a machine, it's false.
		[Fact]
		public void Is64BitIsTheBitnessOfTheMachineInTheOptions() {
			var created = CreateModule();
			var options = new ModuleWriterOptions(created.Module);
			options.PEHeadersOptions.Machine = dnlib.PE.Machine.AMD64;
			Assert.True(options.Is64Bit);
			options.PEHeadersOptions.Machine = dnlib.PE.Machine.I386;
			Assert.False(options.Is64Bit);
			options.PEHeadersOptions.Machine = null;
			Assert.False(options.Is64Bit);
		}

		// The writer is a logger that passes the messages to the logger of the options
		[Fact]
		public void TheWriterIsALoggerThatUsesTheLoggerOfTheOptions() {
			var created = CreateModule();
			var options = new ModuleWriterOptions(created.Module);
			ILogger writer = new ModuleWriter(created.Module, options);

			// The default logger throws for an error and ignores the other messages
			Assert.False(writer.IgnoresEvent(LoggerEvent.Error));
			Assert.True(writer.IgnoresEvent(LoggerEvent.Warning));
			Assert.Throws<ModuleWriterException>(() => writer.Error(writer, "message"));
			options.Logger = DummyLogger.NoThrowInstance;
			Assert.True(writer.IgnoresEvent(LoggerEvent.Error));
			writer.Error(writer, "message");
		}

		// The options of the headers can be replaced
		[Fact]
		public void TheOptionsOfTheHeadersCanBeReplaced() {
			var created = CreateModule();
			var options = new ModuleWriterOptions(created.Module) {
				PEHeadersOptions = new PEHeadersOptions { MajorLinkerVersion = 42 },
				Cor20HeaderOptions = new Cor20HeaderOptions { MinorRuntimeVersion = 7 },
				MetadataOptions = new MetadataOptions(new MetadataHeaderOptions { VersionString = "v4.0.12345" }, MetadataFlags.PreserveAll),
			};
			var stream = new MemoryStream();

			created.Module.Write(stream, options);

			using (var peReader = new PEReader(ImmutableArray.Create(stream.ToArray()))) {
				Assert.Equal(42, peReader.PEHeaders.PEHeader!.MajorLinkerVersion);
				Assert.Equal(7, peReader.PEHeaders.CorHeader!.MinorRuntimeVersion);
			}
			using var module = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal("v4.0.12345", module.RuntimeVersion);
		}

		// An entry point in the options is written instead of the module's entry point: any token (here another
		// method's), or 0 for no entry point
		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void TheEntryPointInTheOptionsIsWrittenInsteadOfTheModulesEntryPoint(bool otherMethod) {
			var created = CreateModule();
			created.Module.Kind = ModuleKind.Console;
			var main = created.AddMethod("Main", OpCodes.Ret.ToInstruction());
			created.Module.EntryPoint = main;
			var options = new ModuleWriterOptions(created.Module);
			options.MetadataOptions.Flags |= MetadataFlags.PreserveRids;
			// "Method" is the first method (rid 1), Main the second one
			uint entryPoint = otherMethod ? 0x06000001U : 0U;
			options.Cor20HeaderOptions.EntryPoint = entryPoint;
			var stream = new MemoryStream();

			created.Module.Write(stream, options);

			using var module = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(entryPoint, module.Metadata.ImageCor20Header.EntryPointToken_or_RVA);
			if (otherMethod)
				Assert.Equal("Method", Assert.IsType<MethodDef>(module.ManagedEntryPoint, exactMatch: false).Name);
			else
				Assert.Null(module.ManagedEntryPoint);
		}

		// The other constructors of the metadata options
		[Fact]
		public void TheConstructorsOfTheMetadataOptions() {
			var headerOptions = new MetadataHeaderOptions();

			Assert.Equal(MetadataFlags.PreserveAll, new MetadataOptions(MetadataFlags.PreserveAll).Flags);
			Assert.Same(headerOptions, new MetadataOptions(headerOptions).MetadataHeaderOptions);
			var both = new MetadataOptions(headerOptions, MetadataFlags.PreserveTypeRefRids);
			Assert.Same(headerOptions, both.MetadataHeaderOptions);
			Assert.Equal(MetadataFlags.PreserveTypeRefRids, both.Flags);
			// The options of the PDB's metadata
			var options = new MetadataOptions();
			var debugHeaderOptions = new MetadataHeaderOptions();
			var tablesOptions = new TablesHeapOptions();
			var debugTablesOptions = new TablesHeapOptions();
			options.MetadataHeaderOptions = headerOptions;
			options.DebugMetadataHeaderOptions = debugHeaderOptions;
			options.TablesHeapOptions = tablesOptions;
			options.DebugTablesHeapOptions = debugTablesOptions;
			Assert.Same(headerOptions, options.MetadataHeaderOptions);
			Assert.Same(debugHeaderOptions, options.DebugMetadataHeaderOptions);
			Assert.Same(tablesOptions, options.TablesHeapOptions);
			Assert.Same(debugTablesOptions, options.DebugTablesHeapOptions);
		}

		// The ID of a portable PDB (a GUID and a time stamp) is normally a hash of the PDB. A listener can create it.
		[Fact]
		public void TheIdOfAPortablePdbCanBeCreatedByTheCaller() {
			var fixture = Fixtures.Fixtures.Features;
			var id = new Guid("11111111-2222-3333-4444-555555555555");
			byte[] image;
			var pdbStream = new MemoryStream();
			using (var module = RoundTrip.LoadWithPdb(fixture.Image, fixture.Pdb!)) {
				var options = new ModuleWriterOptions(module) {
					WritePdb = true,
					PdbStream = pdbStream,
					PdbFileName = "written.pdb",
					// The ID is a hash if the PDB must be deterministic or have a checksum (the defaults for this file)
					PdbOptions = PdbWriterOptions.None,
					GetPdbContentId = (stream, timestamp) => new ContentId(id, 0x12345678),
				};
				var stream = new MemoryStream();
				module.Write(stream, options);
				image = stream.ToArray();
			}

			using var peReader = new PEReader(ImmutableArray.Create(image));
			var codeView = peReader.ReadDebugDirectory().Single(a => a.Type == DebugDirectoryEntryType.CodeView);
			Assert.Equal(id, peReader.ReadCodeViewDebugDirectoryData(codeView).Guid);
			Assert.Equal(0x12345678U, codeView.Stamp);
		}

		// The debug directory is a chunk of the writer: it's at the place of the PE file's debug directory
		[Fact]
		public void DebugDirectoryIsAChunkOfTheWriter() {
			var fixture = Fixtures.Fixtures.Features;
			byte[] image;
			IChunk? debugDirectory = null;
			using (var module = RoundTrip.LoadWithPdb(fixture.Image, fixture.Pdb!)) {
				var options = new ModuleWriterOptions(module) { WritePdb = true, PdbStream = new MemoryStream(), PdbFileName = "written.pdb" };
				options.WriterEvent += (sender, e) => {
					if (e.Event == ModuleWriterEvent.End)
						debugDirectory = e.Writer.DebugDirectory;
				};
				var stream = new MemoryStream();
				module.Write(stream, options);
				image = stream.ToArray();
			}

			Assert.NotNull(debugDirectory);
			using var peReader = new PEReader(ImmutableArray.Create(image));
			var directory = peReader.PEHeaders.PEHeader!.DebugTableDirectory;
			Assert.Equal(directory.RelativeVirtualAddress, (int)debugDirectory!.RVA);
			Assert.True(peReader.PEHeaders.TryGetDirectoryOffset(directory, out int offset));
			Assert.Equal(offset, (int)debugDirectory.FileOffset);
		}

		// A writer writes the module once: its state isn't reset for another write
		[Fact]
		public void AWriterCanOnlyWriteOnce() {
			var created = CreateModule();
			var writer = new ModuleWriter(created.Module, new ModuleWriterOptions(created.Module));
			writer.Write(new MemoryStream());

			var stream = new MemoryStream();
			Assert.Throws<InvalidOperationException>(() => writer.Write(stream));
			Assert.Equal(0, stream.Length);
			using var dir = new TempDirectory();
			// The file isn't truncated
			var fileName = dir.GetPath("existing.dll");
			File.WriteAllBytes(fileName, [1, 2, 3]);
			Assert.Throws<InvalidOperationException>(() => writer.Write(fileName));
			Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(fileName));
		}

		[Fact]
		public void AWriterThatWroteToAFileCanNotWriteAgain() {
			var created = CreateModule();
			var writer = new ModuleWriter(created.Module, new ModuleWriterOptions(created.Module));
			using var dir = new TempDirectory();
			var fileName = dir.GetPath("written.dll");
			writer.Write(fileName);
			var written = File.ReadAllBytes(fileName);

			Assert.Throws<InvalidOperationException>(() => writer.Write(fileName));
			Assert.Equal(written, File.ReadAllBytes(fileName));
			Assert.Throws<InvalidOperationException>(() => writer.Write(new MemoryStream()));
		}

		// A file that can't be opened doesn't use up the writer since nothing was written
		[Fact]
		public void AWriterThatCouldNotOpenTheFileCanWriteAgain() {
			var created = CreateModule();
			var writer = new ModuleWriter(created.Module, new ModuleWriterOptions(created.Module));
			using var dir = new TempDirectory();
			Assert.Throws<DirectoryNotFoundException>(() => writer.Write(dir.GetPath(Path.Combine("missing", "written.dll"))));

			var fileName = dir.GetPath("written.dll");
			writer.Write(fileName);
			Assert.True(new FileInfo(fileName).Length > 0);
		}

		// A write that failed counts too since the writer's state isn't reset
		[Fact]
		public void AWriterThatFailedCanNotWriteAgain() {
			var created = CreateModule();
			var options = new ModuleWriterOptions(created.Module);
			options.WriterEvent += (sender, e) => {
				if (e.Event == ModuleWriterEvent.Begin)
					throw new IOException("failed");
			};
			var writer = new ModuleWriter(created.Module, options);
			Assert.Throws<IOException>(() => writer.Write(new MemoryStream()));
			Assert.Throws<InvalidOperationException>(() => writer.Write(new MemoryStream()));
		}

		[Fact]
		public void ANativeWriterCanOnlyWriteOnce() {
			using var module = ModuleDefMD.Load(Fixtures.Fixtures.Exports.Image);
			var writer = new NativeModuleWriter(module, new NativeModuleWriterOptions(module, optimizeImageSize: true));
			writer.Write(new MemoryStream());
			Assert.Throws<InvalidOperationException>(() => writer.Write(new MemoryStream()));
		}

		// A new timestamp is used by the PE header and the PDB ID (and so the debug directory), and it isn't saved
		// in the options: another writer that uses the same options creates a new timestamp
		[Fact]
		public void ANewTimeDateStampIsNotSavedInTheOptions() {
			var fixture = Fixtures.Fixtures.Features;
			using (var module = RoundTrip.LoadWithPdb(fixture.Image, fixture.Pdb!)) {
				uint? pdbIdTimestamp = null;
				var options = new ModuleWriterOptions(module) {
					WritePdb = true,
					PdbStream = new MemoryStream(),
					PdbFileName = "written.pdb",
					PdbOptions = PdbWriterOptions.None,
					GetPdbContentId = (stream, timestamp) => {
						pdbIdTimestamp = timestamp;
						return new ContentId(Guid.NewGuid(), timestamp);
					},
				};
				options.PEHeadersOptions.TimeDateStamp = null;
				var stream = new MemoryStream();
				module.Write(stream, options);

				Assert.Null(options.PEHeadersOptions.TimeDateStamp);
				Assert.NotNull(pdbIdTimestamp);
				using var peReader = new PEReader(ImmutableArray.Create(stream.ToArray()));
				Assert.Equal((int)pdbIdTimestamp!.Value, peReader.PEHeaders.CoffHeader.TimeDateStamp);
				var codeView = peReader.ReadDebugDirectory().Single(a => a.Type == DebugDirectoryEntryType.CodeView);
				Assert.Equal(pdbIdTimestamp.Value, codeView.Stamp);
			}
		}

		// A listener can set the timestamp until the headers are written, also after the writer created a new one
		[Theory]
		[InlineData(false, ModuleWriterEvent.Begin)]
		[InlineData(false, ModuleWriterEvent.EndWritePdb)]
		[InlineData(false, ModuleWriterEvent.EndCalculateRvasAndFileOffsets)]
		[InlineData(false, ModuleWriterEvent.BeginWriteChunks)]
		[InlineData(true, ModuleWriterEvent.Begin)]
		[InlineData(true, ModuleWriterEvent.EndWritePdb)]
		[InlineData(true, ModuleWriterEvent.EndCalculateRvasAndFileOffsets)]
		[InlineData(true, ModuleWriterEvent.BeginWriteChunks)]
		public void AListenerCanSetTheTimeDateStamp(bool native, ModuleWriterEvent writerEvent) {
			using var module = ModuleDefMD.Load(Fixtures.Fixtures.Exports.Image);
			ModuleWriterOptionsBase options = native ? new NativeModuleWriterOptions(module, optimizeImageSize: true) : new ModuleWriterOptions(module);
			options.PEHeadersOptions.TimeDateStamp = null;
			options.WriterEvent += (sender, e) => {
				if (e.Event == writerEvent)
					options.PEHeadersOptions.TimeDateStamp = 0x11223344;
			};
			var stream = new MemoryStream();
			if (native)
				new NativeModuleWriter(module, (NativeModuleWriterOptions)options).Write(stream);
			else
				new ModuleWriter(module, (ModuleWriterOptions)options).Write(stream);

			using var peReader = new PEReader(ImmutableArray.Create(stream.ToArray()));
			Assert.Equal(0x11223344, peReader.PEHeaders.CoffHeader.TimeDateStamp);
		}

		static byte[] Write(Stream stream, Func<byte[]> getWrittenData, bool native, string kind) {
			using var module = ModuleDefMD.Load(compiledImage.Value);
			ModuleWriterOptionsBase options = native ? new NativeModuleWriterOptions(module, optimizeImageSize: true) : new ModuleWriterOptions(module);
			options.PdbOptions &= ~PdbWriterOptions.Deterministic;
			switch (kind) {
			case "checksum":
				options.AddCheckSum = true;
				break;
			case "signed":
				options.InitializeStrongNameSigning(module, signingKey.Value);
				break;
			case "deterministic":
				options.PdbOptions |= PdbWriterOptions.Deterministic;
				break;
			}
			if (native)
				module.NativeWrite(stream, (NativeModuleWriterOptions)options);
			else
				module.Write(stream, (ModuleWriterOptions)options);
			return getWrittenData();
		}
		static readonly Lazy<byte[]> compiledImage = new(() => CSharpCompiler.Compile("public class C { public static int M() => 123; }").Image);
		static readonly Lazy<StrongNameKey> signingKey = new(() => new StrongNameKey(StrongNames.StrongNameTests.CreateKeyPair()));

		// The checksum, the signature and the timestamp are calculated from the written file
		[Theory]
		[InlineData(false, "plain")]
		[InlineData(false, "checksum")]
		[InlineData(false, "signed")]
		[InlineData(false, "deterministic")]
		[InlineData(true, "plain")]
		[InlineData(true, "checksum")]
		[InlineData(true, "signed")]
		[InlineData(true, "deterministic")]
		public void TheFileCanBeWrittenToAStreamThatCanNotBeRead(bool native, string kind) {
			var memoryStream = new MemoryStream();
			var expected = Write(memoryStream, memoryStream.ToArray, native, kind);

			var writeOnlyStream = new WriteOnlyStream();
			Assert.Equal(expected, Write(writeOnlyStream, writeOnlyStream.GetWrittenData, native, kind));

			// This stream can seek but not read
			using var directory = new TempDirectory();
			var fileName = directory.GetPath("written.dll");
			var fileStream = File.OpenWrite(fileName);
			Assert.Equal(expected, Write(fileStream, () => {
				Assert.Equal(expected.Length, fileStream.Position);
				fileStream.Dispose();
				return File.ReadAllBytes(fileName);
			}, native, kind));
		}

		// The file can be too big for a MemoryStream
		[Theory]
		[InlineData(false, false)]
		[InlineData(false, true)]
		[InlineData(true, false)]
		[InlineData(true, true)]
		public void TheFileIsOnlyWrittenToMemoryFirstIfItMustBeRead(bool native, bool addCheckSum) {
			using var module = ModuleDefMD.Load(compiledImage.Value);
			ModuleWriterOptionsBase options = native ? new NativeModuleWriterOptions(module, optimizeImageSize: true) : new ModuleWriterOptions(module);
			options.PdbOptions &= ~PdbWriterOptions.Deterministic;
			options.AddCheckSum = addCheckSum;
			using var directory = new TempDirectory();
			using var stream = File.OpenWrite(directory.GetPath("written.dll"));
			// The last event is raised after the file was copied to the user's stream
			Stream? firstStream = null;
			options.ProgressUpdated += (sender, e) => firstStream ??= e.Writer.DestinationStream;
			ModuleWriterBase writer = native ? new NativeModuleWriter(module, (NativeModuleWriterOptions)options) : new ModuleWriter(module, (ModuleWriterOptions)options);
			writer.Write(stream);

			Assert.NotNull(firstStream);
			Assert.Equal(!addCheckSum, ReferenceEquals(stream, firstStream));
			Assert.Same(stream, writer.DestinationStream);
			Assert.NotEqual(0, stream.Length);
		}

		[Fact]
		public void TheProgressIsBetweenZeroAndOne() {
			var created = CreateModule();
			var writer = new ModuleWriter(created.Module);

			Assert.Equal(0.5, new ModuleWriterProgressEventArgs(writer, 0.5).Progress);
			Assert.Throws<ArgumentOutOfRangeException>(() => new ModuleWriterProgressEventArgs(writer, 1.5));
			Assert.Throws<ArgumentOutOfRangeException>(() => new ModuleWriterProgressEventArgs(writer, -0.1));
		}
	}
}
