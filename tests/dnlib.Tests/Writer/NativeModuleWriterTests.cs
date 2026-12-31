// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using dnlib.TestUtils.Dumping;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// <see cref="NativeModuleWriter"/> writes modules that aren't "IL only" (eg. C++/CLI assemblies). It keeps
	/// the original PE file with its native code and data, and only replaces the .NET metadata and method bodies.
	/// The test input is Fixtures/Sources/Exports.il.
	/// </summary>
	public class NativeModuleWriterTests {
		static byte[] Image => Fixtures.Fixtures.Exports.Image;

		static byte[] NativeWrite(ModuleDefMD module, bool optimizeImageSize) {
			var stream = new MemoryStream();
			module.NativeWrite(stream, new NativeModuleWriterOptions(module, optimizeImageSize));
			return stream.ToArray();
		}

		[Fact]
		public void TheFixtureIsNotILOnly() {
			using (var module = ModuleDefMD.Load(Image)) {
				Assert.False(module.IsILOnly);
				var vtable = Assert.Single(module.VTableFixups!.VTables);
				Assert.True(vtable.Is32Bit);
				var add = module.Find("Exports.Functions", isReflectionName: true)!.FindMethod("Add")!;
				Assert.Same(add, Assert.Single(vtable.Methods));
				Assert.Equal("Add", add.ExportInfo!.Name);
				var data = module.Find("Exports.Functions", isReflectionName: true)!.FindField("Data")!;
				Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 1, 2, 3, 4 }, data.InitialValue);
			}
			Assert.Equal(new[] { "Add" }, PEExports.GetNames(Image));
		}

		[Theory, InlineData(false), InlineData(true)]
		public void ModuleIsTheSameAfterANativeWrite(bool optimizeImageSize) {
			using var original = ModuleDefMD.Load(Image);
			var writtenImage = NativeWrite(original, optimizeImageSize);

			using (var written = ModuleDefMD.Load(writtenImage)) {
				ModuleComparer.AssertEqual(original, written, new ModuleDumpOptions { MaxStack = true });
				Assert.False(written.IsILOnly);
				Assert.Equal(original.VTableFixups!.VTables.Count, written.VTableFixups!.VTables.Count);
				Assert.Equal("Add", Assert.Single(written.VTableFixups.VTables[0].Methods)!.Name);
			}
			// The export directory is native data that's kept as it is
			Assert.Equal(new[] { "Add" }, PEExports.GetNames(writtenImage));
		}

		[Fact]
		public void WrittenFileSurvivesAnotherNativeWrite() {
			byte[] writtenOnce, writtenTwice;
			using (var original = ModuleDefMD.Load(Image))
				writtenOnce = NativeWrite(original, optimizeImageSize: true);
			using (var module = ModuleDefMD.Load(writtenOnce))
				writtenTwice = NativeWrite(module, optimizeImageSize: true);

			using (var original = ModuleDefMD.Load(Image))
			using (var written = ModuleDefMD.Load(writtenTwice))
				ModuleComparer.AssertEqual(original, written, new ModuleDumpOptions { MaxStack = true });
		}

		[Fact]
		public void ChangedMethodBodyIsWritten() {
			using var module = ModuleDefMD.Load(Image);
			var notExported = module.Find("Exports.Functions", isReflectionName: true)!.FindMethod("NotExported")!;
			// Make the method bigger, so it doesn't fit where it was
			for (int i = 0; i < 100; i++)
				notExported.Body!.Instructions.Insert(0, dnlib.DotNet.Emit.OpCodes.Nop.ToInstruction());

			using var written = ModuleDefMD.Load(NativeWrite(module, optimizeImageSize: true));
			var writtenMethod = written.Find("Exports.Functions", isReflectionName: true)!.FindMethod("NotExported")!;
			Assert.Equal(102, writtenMethod.Body!.Instructions.Count);
			// The other method wasn't changed
			Assert.Equal(4, written.Find("Exports.Functions", isReflectionName: true)!.FindMethod("Add")!.Body!.Instructions.Count);
		}

		[Fact]
		public void NativeWriteOfAnILOnlyModuleWorksToo() {
			var image = Fixtures.Fixtures.Features.Image;
			using var original = ModuleDefMD.Load(image);
			var writtenImage = NativeWrite(original, optimizeImageSize: true);

			using (var written = ModuleDefMD.Load(writtenImage))
				ModuleComparer.AssertEqual(original, written, new ModuleDumpOptions { MaxStack = true });
			Assert.Equal(0, AssemblyRunner.RunEntryPoint(writtenImage));
		}

		// Without values in the options, the writer calculates the characteristics (32 or 64 bit, DLL or EXE), and
		// the entry point can be set in the options
		[Fact]
		public void HeaderValuesThatTheOptionsDoNotHaveAreCalculated() {
			using var module = ModuleDefMD.Load(Image);
			var options = new NativeModuleWriterOptions(module, optimizeImageSize: true);
			options.PEHeadersOptions.Characteristics = null;
			options.Cor20HeaderOptions.EntryPoint = 0;
			var stream = new MemoryStream();
			module.NativeWrite(stream, options);

			using var peReader = new PEReader(ImmutableArray.Create(stream.ToArray()));
			var headers = peReader.PEHeaders;
			Assert.NotEqual((System.Reflection.PortableExecutable.Characteristics)0, headers.CoffHeader.Characteristics & System.Reflection.PortableExecutable.Characteristics.Dll);
			Assert.NotEqual((System.Reflection.PortableExecutable.Characteristics)0, headers.CoffHeader.Characteristics & System.Reflection.PortableExecutable.Characteristics.Bit32Machine);
			Assert.Equal(System.Reflection.PortableExecutable.Subsystem.WindowsCui, headers.PEHeader!.Subsystem);
			Assert.Equal(0, headers.CorHeader!.EntryPointTokenOrRelativeVirtualAddress);
		}

		// The characteristics of a 64-bit EXE: not a 32-bit machine and not a DLL
		[Fact]
		public void CharacteristicsOfA64BitExeAreCalculated() {
			var compiled = CSharpCompiler.Compile("public static class Program { public static void Main() { } }",
				new CSharpCompilerOptions { OutputKind = Microsoft.CodeAnalysis.OutputKind.ConsoleApplication, Platform = Microsoft.CodeAnalysis.Platform.X64 });
			using var module = ModuleDefMD.Load(compiled.Image);
			var options = new NativeModuleWriterOptions(module, optimizeImageSize: true);
			options.PEHeadersOptions.Characteristics = null;
			// The module's characteristics say the opposite
			module.Characteristics |= dnlib.PE.Characteristics.Bit32Machine | dnlib.PE.Characteristics.Dll;
			var stream = new MemoryStream();
			module.NativeWrite(stream, options);

			using var peReader = new PEReader(ImmutableArray.Create(stream.ToArray()));
			var characteristics = peReader.PEHeaders.CoffHeader.Characteristics;
			Assert.Equal(System.Reflection.PortableExecutable.Characteristics.ExecutableImage, characteristics & (System.Reflection.PortableExecutable.Characteristics.ExecutableImage | System.Reflection.PortableExecutable.Characteristics.Dll | System.Reflection.PortableExecutable.Characteristics.Bit32Machine));
			Assert.Equal(PEMagic.PE32Plus, peReader.PEHeaders.PEHeader!.Magic);
		}

		// The values of the optional header that are null in the options are the values of the original file. The
		// subsystem too: it isn't the one of the module's kind (a GUI app here, the file is a console DLL).
		[Fact]
		public void NullHeaderOptionsKeepTheValuesOfTheFile() {
			using var module = ModuleDefMD.Load(Image);
			module.Kind = ModuleKind.Windows;
			var options = new NativeModuleWriterOptions(module, optimizeImageSize: true);
			var peOptions = options.PEHeadersOptions;
			peOptions.MajorLinkerVersion = null;
			peOptions.MinorLinkerVersion = null;
			peOptions.MajorOperatingSystemVersion = null;
			peOptions.MajorImageVersion = null;
			peOptions.Subsystem = null;
			peOptions.DllCharacteristics = null;
			var stream = new MemoryStream();
			module.NativeWrite(stream, options);

			using var original = new PEReader(ImmutableArray.Create(Image));
			using var written = new PEReader(ImmutableArray.Create(stream.ToArray()));
			var a = original.PEHeaders.PEHeader!;
			var b = written.PEHeaders.PEHeader!;
			Assert.Equal(a.MajorLinkerVersion, b.MajorLinkerVersion);
			Assert.Equal(a.MinorLinkerVersion, b.MinorLinkerVersion);
			Assert.Equal(a.MajorOperatingSystemVersion, b.MajorOperatingSystemVersion);
			Assert.Equal(a.MajorImageVersion, b.MajorImageVersion);
			Assert.Equal(a.Subsystem, b.Subsystem);
			Assert.Equal(a.DllCharacteristics, b.DllCharacteristics);
		}

		// Fixed in this commit: a 64-bit option that doesn't fit in the file's 32-bit header was truncated (4 GB + 1
		// was written as 1). It's ignored like an option that is null: the file keeps its value.
		[Fact]
		public void HeaderOptionsThatDoNotFitInA32BitHeaderKeepTheValuesOfTheFile() {
			using var module = ModuleDefMD.Load(Image);
			var options = new NativeModuleWriterOptions(module, optimizeImageSize: true);
			var peOptions = options.PEHeadersOptions;
			peOptions.ImageBase = 0x1_8000_0000;
			peOptions.SizeOfStackReserve = 0x1_0000_0001;
			peOptions.SizeOfStackCommit = ulong.MaxValue;
			peOptions.SizeOfHeapReserve = 0x1_0000_0000;
			// It fits
			peOptions.SizeOfHeapCommit = 0x3000;
			var stream = new MemoryStream();
			module.NativeWrite(stream, options);

			using var original = new PEReader(ImmutableArray.Create(Image));
			using var written = new PEReader(ImmutableArray.Create(stream.ToArray()));
			var a = original.PEHeaders.PEHeader!;
			var b = written.PEHeaders.PEHeader!;
			Assert.Equal(PEMagic.PE32, a.Magic);
			Assert.Equal(a.ImageBase, b.ImageBase);
			Assert.Equal(a.SizeOfStackReserve, b.SizeOfStackReserve);
			Assert.Equal(a.SizeOfStackCommit, b.SizeOfStackCommit);
			Assert.Equal(a.SizeOfHeapReserve, b.SizeOfHeapReserve);
			Assert.Equal(0x3000UL, b.SizeOfHeapCommit);
		}

		// The sections of the original file and the writer's parts, while the module is written. They don't exist
		// before Write().
		[Fact]
		public void TheOriginalSectionsAreKnownWhileTheModuleIsWritten() {
			using var module = ModuleDefMD.Load(Image);
			var options = new NativeModuleWriterOptions(module, optimizeImageSize: true);
			var writer = new NativeModuleWriter(module, options);
			Assert.Throws<InvalidOperationException>(() => writer.Sections);
			Assert.Throws<InvalidOperationException>(() => writer.OrigSections);
			Assert.Throws<InvalidOperationException>(() => writer.TextSection);
			Assert.Same(module, writer.ModuleDefMD);
			Assert.True(writer.IsNativeWriter);
			bool asked = false;
			// The original sections are freed when the file has been written: they're asked for before that
			options.WriterEvent += (sender, e) => {
				if (e.Event != ModuleWriterEvent.BeginWriteChunks)
					return;
				var nativeWriter = Assert.IsType<NativeModuleWriter>(e.Writer);
				Assert.Equal(module.Metadata.PEImage.ImageSectionHeaders.Count, nativeWriter.OrigSections.Count);
				Assert.All(nativeWriter.OrigSections, a => Assert.Contains("FO:", a.ToString(), StringComparison.Ordinal));
				// Sections has the sections that the writer adds to the original ones
				Assert.NotNull(nativeWriter.Sections);
				Assert.NotNull(nativeWriter.TextSection);
				Assert.Same(options, nativeWriter.Options);
				_ = nativeWriter.RsrcSection;
				asked = true;
			};
			var stream = new MemoryStream();
			writer.Write(stream);
			Assert.True(asked);
			// The options can be replaced
			var otherOptions = new NativeModuleWriterOptions(module, optimizeImageSize: false);
			writer.Options = otherOptions;
			Assert.Same(otherOptions, writer.Options);
		}

		// AddSection() adds a section after the original sections and the sections that the native writer adds
		[Fact]
		public void AddSectionAddsASectionAfterTheNewSections() {
			using var module = ModuleDefMD.Load(Image);
			var options = new NativeModuleWriterOptions(module, optimizeImageSize: true);
			var section = new PESection(".added", 0x40000040);
			section.Add(new ByteArrayChunk([1, 2, 3]), 4);
			options.WriterEvent += (sender, e) => {
				if (e.Event == ModuleWriterEvent.PESectionsCreated)
					e.Writer.AddSection(section);
			};
			var stream = new MemoryStream();
			module.NativeWrite(stream, options);

			using var peReader = new PEReader(ImmutableArray.Create(stream.ToArray()));
			var names = peReader.PEHeaders.SectionHeaders.Select(a => a.Name).ToList();
			// The new .text section is empty (everything fits in the original sections), so it's not written
			Assert.Equal(module.Metadata.PEImage.ImageSectionHeaders.Select(a => a.DisplayName).Concat(new[] { ".added" }), names);
			Assert.Equal(".added", names[names.Count - 1]);
			var header = peReader.PEHeaders.SectionHeaders[names.Count - 1];
			Assert.Equal(new byte[] { 1, 2, 3 }, peReader.GetSectionData(header.VirtualAddress).GetContent(0, 3));
		}

		// The body of Overlapping starts inside the body of Number: its tiny header is the operand of ldc.i4.s (6 = a
		// tiny header with 1 byte of code) and its code is the ret of Number
		const string OverlappingBodiesSource = @"
.assembly extern mscorlib { }
.assembly Overlapping { }
.class public abstract sealed auto ansi Functions extends [mscorlib]System.Object {
	.method public static int32 Number() cil managed {
		ldc.i4.s 6
		ret
	}
	.method public static void Overlapping() cil managed {
		ret
	}
}";

		// If the original bodies overlap, only the first one is kept at its place. The other one is written somewhere
		// else, so that writing one doesn't change the other one.
		[Fact]
		public void OverlappingBodyIsMoved() {
			var image = IlAssembler.Assemble(OverlappingBodiesSource).Image;
			var patcher = new MetadataPatcher(image);
			uint number = patcher.FindRow(dnlib.DotNet.MD.Table.Method, "Name", "Number");
			uint overlapping = patcher.FindRow(dnlib.DotNet.MD.Table.Method, "Name", "Overlapping");
			uint numberRva = patcher.GetCell(dnlib.DotNet.MD.Table.Method, number, "RVA");
			patcher.SetCell(dnlib.DotNet.MD.Table.Method, overlapping, "RVA", numberRva + 2);
			image = patcher.ToArray();

			byte[] written;
			using (var module = ModuleDefMD.Load(image)) {
				var functions = module.Find("Functions", isReflectionName: true)!;
				Assert.Equal(new[] { "ldc.i4.s 6", "ret" }, functions.FindMethod("Number")!.Body!.Instructions.Select(a => $"{a.OpCode.Name} {a.Operand}".Trim()));
				Assert.Equal(new[] { "ret" }, functions.FindMethod("Overlapping")!.Body!.Instructions.Select(a => a.OpCode.Name));
				written = NativeWrite(module, optimizeImageSize: true);
			}

			using (var module = ModuleDefMD.Load(written)) {
				var functions = module.Find("Functions", isReflectionName: true)!;
				var numberMethod = functions.FindMethod("Number")!;
				var overlappingMethod = functions.FindMethod("Overlapping")!;
				Assert.Equal(numberRva, (uint)numberMethod.RVA);
				Assert.NotEqual(numberRva + 2, (uint)overlappingMethod.RVA);
				Assert.Equal(new[] { "ldc.i4.s 6", "ret" }, numberMethod.Body!.Instructions.Select(a => $"{a.OpCode.Name} {a.Operand}".Trim()));
				Assert.Equal(new[] { "ret" }, overlappingMethod.Body!.Instructions.Select(a => a.OpCode.Name));
			}
		}

		// Fat bodies (they have a local) of 20 bytes, so every other one is at an RVA that's 4 more than a multiple of 8,
		// two methods with the same tiny body, and a method with a catch handler and a fat body after it
		const string ReusedBodiesSource = @"
.assembly extern mscorlib { }
.assembly Reused { }
.class public abstract sealed auto ansi Functions extends [mscorlib]System.Object {
	.method public static int32 Fat1() cil managed { .locals init (int32 V) ldc.i4 1001 stloc.0 ldloc.0 ret }
	.method public static int32 Fat2() cil managed { .locals init (int32 V) ldc.i4 1002 stloc.0 ldloc.0 ret }
	.method public static int32 Fat3() cil managed { .locals init (int32 V) ldc.i4 1003 stloc.0 ldloc.0 ret }
	.method public static int32 Fat4() cil managed { .locals init (int32 V) ldc.i4 1004 stloc.0 ldloc.0 ret }
	.method public static int32 Number() cil managed { ldc.i4 1000 ret }
	.method public static int32 Same() cil managed { ldc.i4 1000 ret }
	.method public static void Handler() cil managed {
		.try {
			nop nop nop nop nop nop nop nop nop nop nop nop nop nop nop nop nop nop nop nop
			leave.s END
		}
		catch [mscorlib]System.Exception {
			pop
			leave.s END
		}
	END:
		ret
	}
	.method public static int32 AfterHandler() cil managed { .locals init (int32 V) ldc.i4 1234 stloc.0 ldloc.0 ret }
}";

		static TypeDef GetFunctions(ModuleDef module) => module.Find("Functions", isReflectionName: true)!;

		static uint GetRva(ModuleDef module, string name) => (uint)GetFunctions(module).FindMethod(name)!.RVA;

		// The operand of the first ldc.i4 instruction of the method
		static int GetNumber(ModuleDef module, string name) => (int)GetFunctions(module).FindMethod(name)!.Body!.Instructions.First(a => a.OpCode.Code == dnlib.DotNet.Emit.Code.Ldc_I4).Operand!;

		static readonly string[] fatMethods = ["Fat1", "Fat2", "Fat3", "Fat4", "AfterHandler"];

		// Found by mutation testing: that a fat body is written where it was if its RVA is a multiple of 4 (but not
		// of 8) wasn't tested
		[Fact]
		public void FatBodiesAreWrittenWhereTheyWere() {
			var image = IlAssembler.Assemble(ReusedBodiesSource).Image;
			using var module = ModuleDefMD.Load(image);
			Assert.All(fatMethods, a => Assert.Equal(12, GetFunctions(module).FindMethod(a)!.Body!.HeaderSize));
			Assert.Contains(fatMethods, a => GetRva(module, a) % 8 == 4);
			var written = NativeWrite(module, optimizeImageSize: true);

			using var writtenModule = ModuleDefMD.Load(written);
			foreach (var name in fatMethods)
				Assert.Equal(GetRva(module, name), GetRva(writtenModule, name));
			Assert.Equal(new[] { 1001, 1002, 1003, 1004 }, new[] { "Fat1", "Fat2", "Fat3", "Fat4" }.Select(a => GetNumber(writtenModule, a)));
		}

		// Two methods whose bodies have the same RVA in the original file
		static byte[] CreateImageWithASharedBody(out uint rva) {
			var patcher = new MetadataPatcher(IlAssembler.Assemble(ReusedBodiesSource).Image);
			uint number = patcher.FindRow(dnlib.DotNet.MD.Table.Method, "Name", "Number");
			uint same = patcher.FindRow(dnlib.DotNet.MD.Table.Method, "Name", "Same");
			rva = patcher.GetCell(dnlib.DotNet.MD.Table.Method, number, "RVA");
			patcher.SetCell(dnlib.DotNet.MD.Table.Method, same, "RVA", rva);
			return patcher.ToArray();
		}

		// Found by mutation testing: two methods with the same body location in the original file weren't tested.
		// If their bodies are still the same they keep it; if one of them was changed it gets a new location.
		[Theory, InlineData(false), InlineData(true)]
		public void MethodsThatHadTheSameBodyLocation(bool changeOne) {
			var image = CreateImageWithASharedBody(out uint rva);
			byte[] written;
			using (var module = ModuleDefMD.Load(image)) {
				if (changeOne)
					GetFunctions(module).FindMethod("Same")!.Body!.Instructions[0].Operand = 2000;
				written = NativeWrite(module, optimizeImageSize: true);
			}

			using (var module = ModuleDefMD.Load(written)) {
				Assert.Equal(rva, GetRva(module, "Number"));
				if (changeOne)
					Assert.NotEqual(rva, GetRva(module, "Same"));
				else
					Assert.Equal(rva, GetRva(module, "Same"));
				Assert.Equal(1000, GetNumber(module, "Number"));
				Assert.Equal(changeOne ? 2000 : 1000, GetNumber(module, "Same"));
			}
		}

		// Found by mutation testing: a body whose exception handlers no longer fit where the body was wasn't
		// tested. The code is the same, there are more handlers: it's written somewhere else, and the next body is
		// still the same.
		[Theory, InlineData(false), InlineData(true)]
		public void BodyWithMoreExceptionHandlersIsMoved(bool addHandlers) {
			var image = IlAssembler.Assemble(ReusedBodiesSource).Image;
			byte[] written;
			uint rva;
			using (var module = ModuleDefMD.Load(image)) {
				rva = GetRva(module, "Handler");
				var body = GetFunctions(module).FindMethod("Handler")!.Body!;
				var handler = Assert.Single(body.ExceptionHandlers);
				if (addHandlers) {
					for (int i = 0; i < 2; i++) {
						body.ExceptionHandlers.Add(new dnlib.DotNet.Emit.ExceptionHandler(dnlib.DotNet.Emit.ExceptionHandlerType.Catch) {
							TryStart = handler.TryStart,
							TryEnd = handler.TryEnd,
							HandlerStart = handler.HandlerStart,
							HandlerEnd = handler.HandlerEnd,
							CatchType = handler.CatchType,
						});
					}
				}
				written = NativeWrite(module, optimizeImageSize: true);
			}

			using (var module = ModuleDefMD.Load(written)) {
				if (addHandlers)
					Assert.NotEqual(rva, GetRva(module, "Handler"));
				else
					Assert.Equal(rva, GetRva(module, "Handler"));
				Assert.Equal(addHandlers ? 3 : 1, GetFunctions(module).FindMethod("Handler")!.Body!.ExceptionHandlers.Count);
				Assert.Equal(1234, GetNumber(module, "AfterHandler"));
			}
		}

		// Found by mutation testing: reused bodies in a file where nothing else is written where it was weren't
		// tested. The .NET header's data directory says it's smaller than the header (dnlib and Mono don't check
		// it), so the new header doesn't fit, and the metadata is bigger (a new type).
		[Fact]
		public void BodiesAreWrittenWhereTheyWereIfNothingElseIs() {
			var image = IlAssembler.Assemble(ReusedBodiesSource).Image;
			// The size of data directory 14 (.NET header)
			LittleEndian.GetBytes(0x40U).CopyTo(image, GetOptionalHeaderOffset(image) + 96 + 14 * 8 + 4);
			byte[] written;
			using var module = ModuleDefMD.Load(image);
			module.Types.Add(new TypeDefUser("Ns", "AddedTypeWithAVeryLongNameSoThatTheMetadataDoesNotFitWhereItWas", module.CorLibTypes.Object.TypeDefOrRef));
			Assert.All(fatMethods, a => Assert.Equal(12, GetFunctions(module).FindMethod(a)!.Body!.HeaderSize));
			written = NativeWrite(module, optimizeImageSize: true);

			using var writtenModule = ModuleDefMD.Load(written);
			Assert.NotEqual(module.Metadata.MetadataHeader.StartOffset, writtenModule.Metadata.MetadataHeader.StartOffset);
			foreach (var name in fatMethods)
				Assert.Equal(GetRva(module, name), GetRva(writtenModule, name));
			Assert.Equal(1234, GetNumber(writtenModule, "AfterHandler"));
		}

		// Found by mutation testing: MethodBodyChunks.Remove() while bodies are written where they were wasn't
		// tested. It's an error: the body could be at its old location.
		[Theory, InlineData(false), InlineData(true)]
		public void MethodBodyCanOnlyBeRemovedIfBodiesAreNotWrittenWhereTheyWere(bool optimizeImageSize) {
			using var module = ModuleDefMD.Load(IlAssembler.Assemble(ReusedBodiesSource).Image);
			var options = new NativeModuleWriterOptions(module, optimizeImageSize);
			Exception? exception = null;
			bool? removed = null;
			options.WriterEvent += (sender, e) => {
				if (e.Event != ModuleWriterEvent.ChunksCreated)
					return;
				try {
					removed = e.Writer.MethodBodies.Remove(new MethodBody([0x0A, 0x2A]));
				}
				catch (InvalidOperationException ex) {
					exception = ex;
				}
			};
			module.NativeWrite(new MemoryStream(), options);

			if (optimizeImageSize) {
				Assert.Null(removed);
				Assert.Equal("Reusing old body locations is enabled. Can't remove bodies.", exception?.Message);
			}
			else {
				Assert.Null(exception);
				Assert.False(removed);
			}
		}

		// NativeWrite() to a file and to a stream with the default options
		[Fact]
		public void NativeWriteToAFileOrAStream() {
			var image = Fixtures.Fixtures.Features.Image;
			using var original = ModuleDefMD.Load(image);
			using var directory = new TempDirectory();
			var file = directory.GetPath("Written.exe");
			original.NativeWrite(file, null);
			var stream = new MemoryStream();
			original.NativeWrite(stream);

			using (var fromFile = ModuleDefMD.Load(File.ReadAllBytes(file)))
				ModuleComparer.AssertEqual(original, fromFile, new ModuleDumpOptions { MaxStack = true });
			Assert.Equal(File.ReadAllBytes(file), stream.ToArray());
		}

		// The offsets of fields in the PE optional header (PE32, the fixture is a 32-bit file)
		const int sectionAlignmentOffset = 32;
		const int fileAlignmentOffset = 36;
		const int numberOfRvaAndSizesOffset = 92;

		static int GetOptionalHeaderOffset(byte[] image) {
			using var peReader = new PEReader(ImmutableArray.Create(image));
			Assert.Equal(PEMagic.PE32, peReader.PEHeaders.PEHeader!.Magic);
			return peReader.PEHeaders.PEHeaderStartOffset;
		}

		static uint ReadNumberOfRvaAndSizes(byte[] image) => LittleEndian.ToUInt32(image, GetOptionalHeaderOffset(image) + numberOfRvaAndSizesOffset);

		// The fixture with 15 instead of 16 data directories in its PE header. The last one isn't used by any
		// file, and the .NET directory is number 15.
		static byte[] CreateImageWith15DataDirectories() {
			var image = (byte[])Image.Clone();
			int offset = GetOptionalHeaderOffset(image) + numberOfRvaAndSizesOffset;
			Assert.Equal(16U, LittleEndian.ToUInt32(image, offset));
			image[offset] = 15;
			return image;
		}

		// Fixed in a4fd4ae4: the writer keeps the original headers but always wrote 16
		[Fact]
		public void NumberOfDataDirectoriesIsKept() {
			var image = CreateImageWith15DataDirectories();
			using var module = ModuleDefMD.Load(image);
			var written = NativeWrite(module, optimizeImageSize: true);

			Assert.Equal(15U, ReadNumberOfRvaAndSizes(written));
			using var writtenModule = ModuleDefMD.Load(written);
			ModuleComparer.AssertEqual(module, writtenModule, new ModuleDumpOptions { MaxStack = true });
		}

		// Fixed in 1bdc408a: the writer threw OverflowException. Fixed in this commit: it threw even if the logger
		// ignores errors. The file gets a valid alignment instead.
		[Theory]
		[InlineData(fileAlignmentOffset, 0x200U, 3U, 0x2000U, 0x200U)]
		[InlineData(sectionAlignmentOffset, 0x2000U, 0x3000U, 0x1000U, 0x200U)]
		// The new FileAlignment isn't bigger than SectionAlignment
		[InlineData(fileAlignmentOffset, 0x200U, 3U, 0x100U, 0x100U, 0x100U)]
		public void AlignmentThatIsNotAPowerOfTwoIsAnError(int fieldOffset, uint originalValue, uint invalidValue, uint expectedSectionAlignment, uint expectedFileAlignment, uint? sectionAlignment = null) {
			var image = (byte[])Image.Clone();
			int offset = GetOptionalHeaderOffset(image) + fieldOffset;
			Assert.Equal(originalValue, LittleEndian.ToUInt32(image, offset));
			LittleEndian.GetBytes(invalidValue).CopyTo(image, offset);
			if (sectionAlignment is uint newSectionAlignment)
				LittleEndian.GetBytes(newSectionAlignment).CopyTo(image, GetOptionalHeaderOffset(image) + sectionAlignmentOffset);

			using var module = ModuleDefMD.Load(image);
			var exception = Assert.Throws<ModuleWriterException>(() => NativeWrite(module, optimizeImageSize: true));
			Assert.Contains("Invalid PE alignment", exception.Message, StringComparison.Ordinal);

			var stream = new MemoryStream();
			module.NativeWrite(stream, new NativeModuleWriterOptions(module, optimizeImageSize: true) { Logger = DummyLogger.NoThrowInstance });
			var written = stream.ToArray();

			int writtenOffset = GetOptionalHeaderOffset(written);
			Assert.Equal(expectedSectionAlignment, LittleEndian.ToUInt32(written, writtenOffset + sectionAlignmentOffset));
			Assert.Equal(expectedFileAlignment, LittleEndian.ToUInt32(written, writtenOffset + fileAlignmentOffset));
			using var writtenModule = ModuleDefMD.Load(written);
			ModuleComparer.AssertEqual(module, writtenModule, new ModuleDumpOptions { MaxStack = true });
		}

		// The same default as NativeWrite() without options
		[Fact]
		public void ImageSizeIsOptimizedByDefault() {
			using var module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			var optimizedFlags = new NativeModuleWriterOptions(module, optimizeImageSize: true).MetadataOptions.Flags;
			Assert.NotEqual(optimizedFlags, new NativeModuleWriterOptions(module, optimizeImageSize: false).MetadataOptions.Flags);
			Assert.Equal(optimizedFlags, new NativeModuleWriterOptions(module).MetadataOptions.Flags);

			var stream = new MemoryStream();
			module.NativeWrite(stream, new NativeModuleWriterOptions(module));
			Assert.Equal(NativeWrite(module, optimizeImageSize: true), stream.ToArray());
			Assert.True(stream.Length < NativeWrite(module, optimizeImageSize: false).Length);
		}

		// Fixed in this commit: the types got a new order if optimizeImageSize was false, but the methods kept their rids. The file had a
		// MethodPtr table and Mono couldn't load a nested generic type.
		[Theory]
		[InlineData(false, "")]
		[InlineData(true, "")]
		[InlineData(false, "add")]
		[InlineData(true, "add")]
		[InlineData(false, "insert")]
		[InlineData(true, "insert")]
		[InlineData(false, "nested")]
		[InlineData(true, "nested")]
		public void ThereIsNoMethodPtrTableIfTypesAreNotChangedOrAdded(bool optimizeImageSize, string newType) {
			using var original = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			using var module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			var type = new TypeDefUser("New", "Type", module.CorLibTypes.Object.TypeDefOrRef);
			var method = new MethodDefUser("Method", MethodSig.CreateStatic(module.CorLibTypes.Void), dnlib.DotNet.MethodAttributes.Public | dnlib.DotNet.MethodAttributes.Static) { Body = new() };
			method.Body.Instructions.Add(dnlib.DotNet.Emit.OpCodes.Ret.ToInstruction());
			type.Methods.Add(method);
			switch (newType) {
			case "add":
				module.Types.Add(type);
				break;
			case "insert":
				module.Types.Insert(1, type);
				break;
			case "nested":
				type.Attributes = dnlib.DotNet.TypeAttributes.NestedPublic;
				module.Find("Features.Outer`1", isReflectionName: true)!.NestedTypes.Add(type);
				break;
			}

			var image = NativeWrite(module, optimizeImageSize);
			using (var written = ModuleDefMD.Load(image)) {
				var tables = written.TablesStream;
				Assert.Equal(0U, tables.MethodPtrTable.Rows);
				Assert.Equal("#~", tables.Name);
				uint count = newType == "" ? 0U : 1;
				Assert.Equal(original.TablesStream.TypeDefTable.Rows + count, tables.TypeDefTable.Rows);
				Assert.Equal(original.TablesStream.MethodTable.Rows + count, tables.MethodTable.Rows);
				// The original types and methods keep their tokens
				for (uint rid = 1; rid <= original.TablesStream.TypeDefTable.Rows; rid++)
					Assert.Equal(original.ResolveTypeDef(rid)!.FullName, written.ResolveTypeDef(rid)!.FullName);
				for (uint rid = 1; rid <= original.TablesStream.MethodTable.Rows; rid++)
					Assert.Equal(original.ResolveMethod(rid)!.FullName, written.ResolveMethod(rid)!.FullName);
			}
			Assert.Equal(0, AssemblyRunner.RunEntryPoint(image));
		}

		// Fixed in this commit: SizeOfRawData was the size of the data that the file has. It wasn't aligned, so the CLR couldn't load the
		// new file. Windows can load the original file from disk.
		[Theory, InlineData(false), InlineData(true)]
		public void SizeOfRawDataIsAlignedIfTheZerosAtTheEndOfTheFileAreMissing(bool optimizeImageSize) {
			var image = Fixtures.Fixtures.Features.Image;
			int size = image.Length;
			while (image[size - 1] == 0)
				size--;
			using var original = ModuleDefMD.Load(image);
			uint fileAlignment = original.Metadata.PEImage.ImageNTHeaders.OptionalHeader.FileAlignment;
			Assert.NotEqual(0U, (uint)size % fileAlignment);
			image = [.. image.Take(size)];

			using var module = ModuleDefMD.Load(image);
			var written = NativeWrite(module, optimizeImageSize);
			using (var writtenModule = ModuleDefMD.Load(written)) {
				ModuleComparer.AssertEqual(original, writtenModule, new ModuleDumpOptions { MaxStack = true });
				var origSections = original.Metadata.PEImage.ImageSectionHeaders;
				var sections = writtenModule.Metadata.PEImage.ImageSectionHeaders;
				Assert.Equal(origSections.Select(a => a.SizeOfRawData), sections.Take(origSections.Count).Select(a => a.SizeOfRawData));
				Assert.All(sections, a => Assert.Equal(0U, a.SizeOfRawData % fileAlignment));
				Assert.All(sections, a => Assert.True(a.PointerToRawData + a.SizeOfRawData <= (uint)written.Length));
			}
			Assert.Equal(0, AssemblyRunner.RunEntryPoint(written));
		}

		// Fixed in this commit: an original section whose raw data is past the end of the file kept its SizeOfRawData,
		// so its file data overlapped the new sections that were written after it. Its SizeOfRawData is now the size
		// of the data that the file has, which is all that is written.
		[Fact]
		public void SectionWithRawDataPastTheEndOfTheFileDoesNotOverlapTheNewSections() {
			var image = (byte[])Fixtures.Fixtures.Features.Image.Clone();
			int lfanew = LittleEndian.ToInt32(image, 0x3C);
			int numSections = LittleEndian.ToUInt16(image, lfanew + 4 + 2);
			int sizeOfOptionalHeader = LittleEndian.ToUInt16(image, lfanew + 4 + 16);
			int lastSectionHeader = lfanew + 4 + 20 + sizeOfOptionalHeader + (numSections - 1) * 0x28;
			uint pointerToRawData = LittleEndian.ToUInt32(image, lastSectionHeader + 0x14);
			uint sizeOfRawData = LittleEndian.ToUInt32(image, lastSectionHeader + 0x10);
			Assert.Equal((uint)image.Length, pointerToRawData + sizeOfRawData);
			// The last section's raw data is 0x1000 bytes longer than the file
			LittleEndian.GetBytes(sizeOfRawData + 0x1000).CopyTo(image, lastSectionHeader + 0x10);

			// A new section after the original sections (everything else fits in them)
			byte[] written;
			using (var module = ModuleDefMD.Load(image)) {
				var options = new NativeModuleWriterOptions(module, optimizeImageSize: true);
				var section = new PESection(".added", 0x40000040);
				section.Add(new ByteArrayChunk(new byte[0x300]), 4);
				options.WriterEvent += (sender, e) => {
					if (e.Event == ModuleWriterEvent.PESectionsCreated)
						e.Writer.AddSection(section);
				};
				var stream = new MemoryStream();
				module.NativeWrite(stream, options);
				written = stream.ToArray();
			}

			using (var peReader = new PEReader(ImmutableArray.Create(written))) {
				var sections = peReader.PEHeaders.SectionHeaders.Where(a => a.SizeOfRawData != 0).OrderBy(a => a.PointerToRawData).ToArray();
				Assert.True(sections.Length > numSections);
				for (int i = 0; i < sections.Length; i++) {
					Assert.True((long)sections[i].PointerToRawData + sections[i].SizeOfRawData <= written.Length, sections[i].Name);
					if (i + 1 < sections.Length)
						Assert.True(sections[i].PointerToRawData + sections[i].SizeOfRawData <= sections[i + 1].PointerToRawData, sections[i].Name);
				}
				Assert.Equal(sizeOfRawData, (uint)peReader.PEHeaders.SectionHeaders[numSections - 1].SizeOfRawData);
			}
			using (var written2 = ModuleDefMD.Load(written))
				Assert.NotNull(written2.EntryPoint);
			Assert.Equal(0, AssemblyRunner.RunEntryPoint(written));
		}

		// The fixture's sections are .text, .sdata and .reloc, each in its own 0x2000 bytes of memory
		static byte[] CreateImageWithSectionVirtualSize(int sectionIndex, uint virtualSize) {
			var image = (byte[])Image.Clone();
			using (var peReader = new PEReader(ImmutableArray.Create(image))) {
				Assert.Equal(new[] { ".text", ".sdata", ".reloc" }, peReader.PEHeaders.SectionHeaders.Select(a => a.Name));
				int sectionHeaderOffset = peReader.PEHeaders.PEHeaderStartOffset + peReader.PEHeaders.CoffHeader.SizeOfOptionalHeader + sectionIndex * 0x28;
				LittleEndian.GetBytes(virtualSize).CopyTo(image, sectionHeaderOffset + 8);
			}
			return image;
		}

		static uint[] GetSectionRvas(byte[] image) {
			using var peReader = new PEReader(ImmutableArray.Create(image));
			return [.. peReader.PEHeaders.SectionHeaders.Select(a => (uint)a.VirtualAddress)];
		}

		// .text ends after both other sections: .sdata overlaps it, and so does .reloc, which starts after the end of
		// .sdata. Each section that overlaps an earlier section is an error, not only the first one.
		[Fact]
		public void EverySectionThatOverlapsAnEarlierSectionIsAnError() {
			var image = CreateImageWithSectionVirtualSize(0, 0x10000);
			using var module = ModuleDefMD.Load(image);
			var errors = new System.Collections.Generic.List<string>();
			var options = new NativeModuleWriterOptions(module, optimizeImageSize: true) { Logger = new ErrorCollector(errors) };
			var stream = new MemoryStream();
			module.NativeWrite(stream, options);

			Assert.Equal(2, errors.Count);
			Assert.Contains("Section .sdata (RVA ", errors[0], StringComparison.Ordinal);
			Assert.Contains("Section .reloc (RVA ", errors[1], StringComparison.Ordinal);
			Assert.Equal(GetSectionRvas(image), GetSectionRvas(stream.ToArray()).Take(3));
		}

		sealed class ErrorCollector : ILogger {
			readonly System.Collections.Generic.List<string> errors;
			public ErrorCollector(System.Collections.Generic.List<string> errors) => this.errors = errors;
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				if (loggerEvent == LoggerEvent.Error)
					errors.Add(string.Format(CultureInfo.InvariantCulture, format, args));
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent != LoggerEvent.Error;
		}

		// Fixed in this commit: it threw "Invalid section RVA" even if the logger ignores errors. The section keeps
		// its RVA so the RVAs of the data in it are still correct.
		[Theory]
		[InlineData(0, ".sdata")]
		[InlineData(1, ".reloc")]
		public void SectionThatOverlapsTheNextSectionInMemoryIsAnError(int sectionIndex, string overlappedSection) {
			var image = CreateImageWithSectionVirtualSize(sectionIndex, 0x10000);
			using var module = ModuleDefMD.Load(image);
			var exception = Assert.Throws<ModuleWriterException>(() => NativeWrite(module, optimizeImageSize: true));
			Assert.Contains($"Section {overlappedSection} (RVA ", exception.Message, StringComparison.Ordinal);
			Assert.Contains("overlaps the headers or another section in memory", exception.Message, StringComparison.Ordinal);

			var options = new NativeModuleWriterOptions(module, optimizeImageSize: true) { Logger = DummyLogger.NoThrowInstance };
			var stream = new MemoryStream();
			module.NativeWrite(stream, options);
			var written = stream.ToArray();

			var origRvas = GetSectionRvas(image);
			Assert.Equal(origRvas, GetSectionRvas(written).Take(origRvas.Length));
			using var writtenModule = ModuleDefMD.Load(written);
			ModuleComparer.AssertEqual(module, writtenModule, new ModuleDumpOptions { MaxStack = true });
		}

		// Fixed in this commit: the end of the section is past 4 GB, and computing the RVA of the new sections threw
		// "The image is too big" even if the logger ignores errors (v4.5.0 wrote a file). The section's virtual
		// size is now the size of its data in the file. If VirtualSize is 0, SizeOfRawData is the size in memory,
		// and it can be bogus too.
		[Theory]
		[InlineData(0xFFFFF000U, null)]
		[InlineData(0U, 0xFFFFF000U)]
		[InlineData(0xFFFFF000U, 0xFFFFF000U)]
		public void SectionThatEndsPast4GBInMemoryIsAnError(uint virtualSize, uint? sizeOfRawData) {
			var image = CreateImageWithSectionVirtualSize(2, virtualSize);
			uint dataSize;
			using (var peReader = new PEReader(ImmutableArray.Create(Image)))
				dataSize = (uint)peReader.PEHeaders.SectionHeaders[2].SizeOfRawData;
			if (sizeOfRawData is uint rawSize) {
				using var peReader = new PEReader(ImmutableArray.Create(image));
				int sectionHeaderOffset = peReader.PEHeaders.PEHeaderStartOffset + peReader.PEHeaders.CoffHeader.SizeOfOptionalHeader + 2 * 0x28;
				LittleEndian.GetBytes(rawSize).CopyTo(image, sectionHeaderOffset + 0x10);
			}
			using var module = ModuleDefMD.Load(image);
			var exception = Assert.Throws<ModuleWriterException>(() => NativeWrite(module, optimizeImageSize: true));
			// VirtualSize 0 means SizeOfRawData
			Assert.Contains("Section .reloc (RVA 00006000, VirtualSize FFFFF000) ends past 4 GB in memory", exception.Message, StringComparison.Ordinal);

			var stream = new MemoryStream();
			module.NativeWrite(stream, new NativeModuleWriterOptions(module, optimizeImageSize: true) { Logger = DummyLogger.NoThrowInstance });
			var written = stream.ToArray();

			using (var peReader = new PEReader(ImmutableArray.Create(written))) {
				var reloc = peReader.PEHeaders.SectionHeaders[2];
				Assert.Equal(".reloc", reloc.Name);
				Assert.Equal(0x6000, reloc.VirtualAddress);
				Assert.Equal((int)dataSize, reloc.SizeOfRawData);
				Assert.Equal((int)dataSize, reloc.VirtualSize);
			}
			using var writtenModule = ModuleDefMD.Load(written);
			ModuleComparer.AssertEqual(module, writtenModule, new ModuleDumpOptions { MaxStack = true });
		}

		// The fixture with FileAlignment 1 and the file data of every section 2 bytes later: a file offset in a section
		// is then 2 more than a multiple of 4 if the RVA is a multiple of 4
		static byte[] CreateImageWithUnalignedSectionData() {
			var image = (byte[])Image.Clone();
			int optionalHeaderOffset = GetOptionalHeaderOffset(image);
			using var peReader = new PEReader(ImmutableArray.Create(image));
			int firstSectionHeader = optionalHeaderOffset + peReader.PEHeaders.CoffHeader.SizeOfOptionalHeader;
			for (int i = 0; i < peReader.PEHeaders.SectionHeaders.Length; i++) {
				int pointerToRawDataOffset = firstSectionHeader + i * 0x28 + 0x14;
				LittleEndian.GetBytes(LittleEndian.ToUInt32(image, pointerToRawDataOffset) + 2).CopyTo(image, pointerToRawDataOffset);
			}
			LittleEndian.GetBytes(1U).CopyTo(image, optionalHeaderOffset + fileAlignmentOffset);
			int dataStart = peReader.PEHeaders.SectionHeaders[0].PointerToRawData;
			return [.. image.Take(dataStart), .. new byte[2], .. image.Skip(dataStart)];
		}

		// Fixed in this commit: the metadata is written where it was (it fits), and the file offsets of the heaps were
		// aligned to 4 but not their data. The offsets in the metadata header were 2 more than they should be: the
		// written file had no types (the #~ heap started with the bytes of the next field), and couldn't be written
		// again ("Missing global <Module> type").
		[Fact]
		public void MetadataInSectionDataThatIsNotAlignedLikeItsRvaIsWrittenWhereItWas() {
			var image = CreateImageWithUnalignedSectionData();
			byte[] writtenOnce, writtenTwice;
			using (var original = ModuleDefMD.Load(Image))
			using (var module = ModuleDefMD.Load(image)) {
				Assert.Equal(2, (int)module.Metadata.MetadataHeader.StartOffset & 3);
				ModuleComparer.AssertEqual(original, module, new ModuleDumpOptions { MaxStack = true });
				writtenOnce = NativeWrite(module, optimizeImageSize: true);
				using var written = ModuleDefMD.Load(writtenOnce);
				// Written where it was
				Assert.Equal(module.Metadata.MetadataHeader.StartOffset, written.Metadata.MetadataHeader.StartOffset);
				ModuleComparer.AssertEqual(module, written, new ModuleDumpOptions { MaxStack = true });
				writtenTwice = NativeWrite(written, optimizeImageSize: true);
			}
			Assert.Equal(writtenOnce, writtenTwice);
		}

		// Fixed in this commit: if the metadata isn't written where it was, it's written to a new section. The
		// FileAlignment is 1 so it was the error "Chunk alignment is too big": the chunks in a section are aligned by
		// RVA, their file offsets don't have to be aligned.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void MetadataInANewSectionIsWrittenIfFileAlignmentIs1(bool optimizeImageSize) {
			var image = CreateImageWithUnalignedSectionData();
			using var module = ModuleDefMD.Load(image);
			// It doesn't fit in the old location
			if (optimizeImageSize)
				module.Find("Exports.Functions", isReflectionName: true)!.Name = new string('a', 0x2000);
			var written = NativeWrite(module, optimizeImageSize);
			using var writtenModule = ModuleDefMD.Load(written);
			Assert.NotEqual(module.Metadata.MetadataHeader.StartOffset, writtenModule.Metadata.MetadataHeader.StartOffset);
			ModuleComparer.AssertEqual(module, writtenModule, new ModuleDumpOptions { MaxStack = true });
			var writtenTwice = NativeWrite(writtenModule, optimizeImageSize);
			using var writtenTwiceModule = ModuleDefMD.Load(writtenTwice);
			ModuleComparer.AssertEqual(module, writtenTwiceModule, new ModuleDumpOptions { MaxStack = true });
		}

		// The size of the debug directory and its data is only read if the old location can be used again. SizeOfData can be
		// any value: RVA + size didn't fit in 32 bits.
		[Theory]
		[InlineData(0xFFFFFFF0U)]
		[InlineData(uint.MaxValue)]
		public void DebugDataThatEndsAfter4GBIsNotReused(uint sizeOfData) {
			var image = CSharpCompiler.Compile("public static class C { public static void M() { } }").Image;
			int offset, count;
			uint endRva;
			using (var peReader = new PEReader(ImmutableArray.Create(image))) {
				var headers = peReader.PEHeaders;
				var directory = headers.PEHeader!.DebugTableDirectory;
				Assert.True(headers.TryGetDirectoryOffset(directory, out offset));
				count = directory.Size / 0x1C;
				endRva = (uint)(directory.RelativeVirtualAddress + directory.Size);
			}
			Assert.NotEqual(0, count);
			// Only the first entry has data, it's right after the directory
			for (int i = 0; i < count; i++) {
				LittleEndian.GetBytes(i == 0 ? sizeOfData : 0).CopyTo(image, offset + i * 0x1C + 16);
				LittleEndian.GetBytes(i == 0 ? endRva : 0).CopyTo(image, offset + i * 0x1C + 20);
			}

			using var module = ModuleDefMD.Load(image);
			var written = NativeWrite(module, optimizeImageSize: true);
			using var writtenModule = ModuleDefMD.Load(written);
			ModuleComparer.AssertEqual(module, writtenModule, new ModuleDumpOptions { MaxStack = true });
		}

		// The number of sections has 16 bits: 0 sections were written without an error (or it was an OverflowException in a checked
		// build)
		[Theory]
		[InlineData(65533, true, false, 0)]
		[InlineData(65533, true, true, 0)]
		[InlineData(65535, false, false, 0)]
		// The last event handler that can add sections adds some
		[InlineData(65533, false, false, 5)]
		[InlineData(65533, false, true, 5)]
		// The method body is in the last section: it's not reused since that section isn't written
		[InlineData(65535, false, true, 0)]
		public void TooManySectionsIsAnError(int sectionCount, bool isValid, bool bodyInLastSection, int addedSections) {
			var created = new CreatedModule();
			created.AddMethod("M", dnlib.DotNet.Emit.OpCodes.Nop.ToInstruction(), dnlib.DotNet.Emit.OpCodes.Ret.ToInstruction());
			var stream = new MemoryStream();
			var options = new ModuleWriterOptions(created.Module);
			// The headers have room for 65535 section headers
			options.PEHeadersOptions.SectionAlignment = 0x400000;
			options.PEHeadersOptions.FileAlignment = 0x400000;
			created.Module.Write(stream, options);
			var image = stream.ToArray();
			int peHeader = LittleEndian.ToInt32(image, 0x3C);
			int sectionHeaders = peHeader + 24 + LittleEndian.ToUInt16(image, peHeader + 20);
			uint endRva = LittleEndian.ToUInt32(image, peHeader + 24 + 56);
			for (int i = LittleEndian.ToUInt16(image, peHeader + 6); i < sectionCount; i++)
				LittleEndian.GetBytes(endRva).CopyTo(image, sectionHeaders + i * 40 + 12);
			if (bodyInLastSection) {
				uint bodyRva;
				using (var module2 = ModuleDefMD.Load(image))
					bodyRva = (uint)CreatedModule.GetType(module2).FindMethod("M")!.RVA;
				// The last section has the same data as the first one.
				int lastHeader = sectionHeaders + (sectionCount - 1) * 40;
				uint textRva = LittleEndian.ToUInt32(image, sectionHeaders + 12);
				Array.Copy(image, sectionHeaders, image, lastHeader, 40);
				LittleEndian.GetBytes(endRva).CopyTo(image, lastHeader + 12);
				LittleEndian.GetBytes(endRva + 0x400000).CopyTo(image, peHeader + 24 + 56);
				int textOffset = LittleEndian.ToInt32(image, sectionHeaders + 20);
				int rowOffset = Enumerable.Range(textOffset, image.Length - textOffset - 3).First(a => LittleEndian.ToUInt32(image, a) == bodyRva);
				LittleEndian.GetBytes(bodyRva - textRva + endRva).CopyTo(image, rowOffset);
			}
			LittleEndian.GetBytes((ushort)sectionCount).CopyTo(image, peHeader + 6);

			byte[] WriteSections(ModuleDefMD module, bool optimizeImageSize, ILogger? logger) {
				var writerOptions = new NativeModuleWriterOptions(module, optimizeImageSize) { Logger = logger };
				writerOptions.WriterEvent += (sender, e) => {
					if (e.Event == ModuleWriterEvent.BeginCalculateRvasAndFileOffsets) {
						for (int i = 0; i < addedSections; i++)
							e.Writer.Sections.Insert(0, new PESection(".added", 0x40000040));
					}
				};
				var output = new MemoryStream();
				module.NativeWrite(output, writerOptions);
				return output.ToArray();
			}

			using var module = ModuleDefMD.Load(image);
			Assert.Equal(2, CreatedModule.GetType(module).FindMethod("M")!.Body!.Instructions.Count);
			if (!isValid)
				Assert.Contains("too many sections", Assert.Throws<ModuleWriterException>(() => WriteSections(module, false, null)).Message, StringComparison.Ordinal);

			// A new method needs a new section, also if everything else is reused
			var newMethod = new MethodDefUser("New", MethodSig.CreateStatic(module.CorLibTypes.Void), MethodAttributes.Public | MethodAttributes.Static) { Body = new dnlib.DotNet.Emit.CilBody() };
			newMethod.Body.Instructions.Add(dnlib.DotNet.Emit.OpCodes.Ret.ToInstruction());
			CreatedModule.GetType(module).Methods.Add(newMethod);

			// If the error is ignored, the last original sections aren't written
			foreach (bool optimizeImageSize in new[] { false, true }) {
				using var written = ModuleDefMD.Load(WriteSections(module, optimizeImageSize, isValid ? null : DummyLogger.NoThrowInstance));
				Assert.Equal(2, CreatedModule.GetType(written).FindMethod("M")!.Body!.Instructions.Count);
				var sections = written.Metadata.PEImage.ImageSectionHeaders;
				Assert.Equal(".text", sections[0].DisplayName);
				Assert.Equal(Math.Min(sectionCount + 1 + addedSections, 65535), sections.Count);
				// The new section
				Assert.Equal(".text", sections[sections.Count - 1].DisplayName);
				Assert.NotEqual(0U, sections[sections.Count - 1].SizeOfRawData);
				// The RVAs of a section that isn't written aren't used by a new section: fields etc. can still have such an RVA
				if (bodyInLastSection)
					Assert.True((uint)sections[sections.Count - 1].VirtualAddress >= endRva + 0x400000);
				Assert.Single(CreatedModule.GetType(written).FindMethod("New")!.Body!.Instructions);
			}
		}

		// An event handler can change the original sections: the index that finds the section of an RVA must not have old data
		[Theory]
		[InlineData(false)]
		// The progress is updated between the events too, eg. while the method bodies are written
		[InlineData(true)]
		public void OriginalSectionsCanBeRemovedByAnEventHandler(bool isProgressHandler) {
			var created = new CreatedModule();
			created.AddMethod("M", dnlib.DotNet.Emit.OpCodes.Ret.ToInstruction());
			for (int i = 0; i < 200; i++)
				created.AddMethod("M" + i.ToString(CultureInfo.InvariantCulture), dnlib.DotNet.Emit.Instruction.CreateLdcI4(i), dnlib.DotNet.Emit.OpCodes.Pop.ToInstruction(), dnlib.DotNet.Emit.OpCodes.Ret.ToInstruction());
			var options = new ModuleWriterOptions(created.Module);
			options.PEHeadersOptions.SectionAlignment = 0x2000;
			// Smaller than SectionAlignment, so the file offsets of the sections aren't the same as their RVAs
			options.PEHeadersOptions.FileAlignment = 0x1000;
			var stream = new MemoryStream();
			created.Module.Write(stream, options);
			var image = stream.ToArray();
			int peHeader = LittleEndian.ToInt32(image, 0x3C);
			int sectionHeaders = peHeader + 24 + LittleEndian.ToUInt16(image, peHeader + 20);
			uint endRva = LittleEndian.ToUInt32(image, peHeader + 24 + 56);
			// Enough sections that the index is used. .text is after 45 empty sections.
			int sectionCount = LittleEndian.ToUInt16(image, peHeader + 6);
			uint textRva = LittleEndian.ToUInt32(image, sectionHeaders + 12);
			Array.Copy(image, sectionHeaders, image, sectionHeaders + 45 * 40, sectionCount * 40);
			Array.Clear(image, sectionHeaders, 45 * 40);
			for (int i = 0; i < 45; i++)
				LittleEndian.GetBytes(textRva).CopyTo(image, sectionHeaders + i * 40 + 12);
			for (int i = 45 + sectionCount; i < 80; i++)
				LittleEndian.GetBytes(endRva).CopyTo(image, sectionHeaders + i * 40 + 12);
			LittleEndian.GetBytes((ushort)80).CopyTo(image, peHeader + 6);

			using var module = ModuleDefMD.Load(image);
			var writerOptions = new NativeModuleWriterOptions(module, optimizeImageSize: true);
			int progressCount = -1;
			writerOptions.WriterEvent += (sender, e) => {
				// The locations that are reused have been checked, so the index has been created
				if (!isProgressHandler && e.Event == ModuleWriterEvent.MDEndCreateTables)
					((NativeModuleWriter)e.Writer).OrigSections.RemoveRange(0, 40);
				if (isProgressHandler && e.Event == ModuleWriterEvent.MDBeginWriteMethodBodies)
					progressCount = 0;
			};
			writerOptions.ProgressUpdated += (sender, e) => {
				if (progressCount >= 0 && ++progressCount == 3)
					((NativeModuleWriter)e.Writer).OrigSections.RemoveRange(0, 40);
			};
			var output = new MemoryStream();
			module.NativeWrite(output, writerOptions);
			using var written = ModuleDefMD.Load(output.ToArray());
			Assert.Single(CreatedModule.GetType(written).FindMethod("M")!.Body!.Instructions);
			for (int i = 0; i < 200; i++)
				Assert.Equal(i, CreatedModule.GetType(written).FindMethod("M" + i.ToString(CultureInfo.InvariantCulture))!.Body!.Instructions[0].GetLdcI4Value());
			Assert.Equal(40, written.Metadata.PEImage.ImageSectionHeaders.Count);
		}

		// A method body in a section that ends past 4 GB. It was an OverflowException in a checked build.
		[Fact]
		public void MethodBodyInASectionThatEndsPast4GB() {
			var created = new CreatedModule();
			created.AddMethod("M", dnlib.DotNet.Emit.OpCodes.Ret.ToInstruction());
			var image = created.Write();
			int peHeader = LittleEndian.ToInt32(image, 0x3C);
			int sectionHeaders = peHeader + 24 + LittleEndian.ToUInt16(image, peHeader + 20);
			int sectionCount = LittleEndian.ToUInt16(image, peHeader + 6);
			// One more section with the same data as .text
			uint textRva = LittleEndian.ToUInt32(image, sectionHeaders + 12);
			const uint newRva = 0xFFFFF000;
			int header = sectionHeaders + sectionCount * 40;
			Array.Copy(image, sectionHeaders, image, header, 40);
			LittleEndian.GetBytes(0x2000U).CopyTo(image, header + 8);
			LittleEndian.GetBytes(newRva).CopyTo(image, header + 12);
			LittleEndian.GetBytes(0x2000U).CopyTo(image, header + 16);
			LittleEndian.GetBytes((ushort)(sectionCount + 1)).CopyTo(image, peHeader + 6);
			LittleEndian.GetBytes(uint.MaxValue).CopyTo(image, peHeader + 24 + 56);
			Array.Resize(ref image, image.Length + 0x2000);
			uint bodyRva;
			using (var module = ModuleDefMD.Load(image))
				bodyRva = (uint)CreatedModule.GetType(module).FindMethod("M")!.RVA;
			int rowOffset = Enumerable.Range(header + 40, image.Length - header - 44).First(a => LittleEndian.ToUInt32(image, a) == bodyRva);
			LittleEndian.GetBytes(bodyRva - textRva + newRva).CopyTo(image, rowOffset);

			using (var module = ModuleDefMD.Load(image)) {
				var method = CreatedModule.GetType(module).FindMethod("M")!;
				Assert.Equal(bodyRva - textRva + newRva, (uint)method.RVA);
				Assert.Single(method.Body!.Instructions);
				// The new sections would be past 4 GB
				Assert.Throws<ModuleWriterException>(() => module.NativeWrite(new MemoryStream(), new(module, optimizeImageSize: true) { Logger = DummyLogger.NoThrowInstance }));
			}
		}

		// The old metadata ends at 4 GB. It was an OverflowException in a checked build.
		[Fact]
		public void MetadataThatEndsAt4GB() {
			var image = new CreatedModule().Write();
			using (var module = ModuleDefMD.Load(image)) {
				var peImage = module.Metadata.PEImage;
				var optionalHeader = peImage.ImageNTHeaders.OptionalHeader;
				var section = peImage.ImageSectionHeaders[0];
				uint size = optionalHeader.SectionAlignment;
				uint newRva = 0U - size;
				uint delta = newRva - (uint)section.VirtualAddress;
				int cor20Header = (int)module.Metadata.ImageCor20Header.StartOffset;
				uint metadataRva = (uint)module.Metadata.ImageCor20Header.Metadata.VirtualAddress + delta;
				void Write(long offset, uint value) => LittleEndian.GetBytes(value).CopyTo(image, (int)offset);
				Array.Resize(ref image, (int)(section.PointerToRawData + size));
				// Only the first section is used, and it's the last one in memory
				LittleEndian.GetBytes((ushort)1).CopyTo(image, (int)peImage.ImageNTHeaders.FileHeader.StartOffset + 2);
				Write((long)section.StartOffset + 8, size);
				Write((long)section.StartOffset + 12, newRva);
				Write((long)section.StartOffset + 16, size);
				for (int i = 0; i < 16; i++) {
					var directory = optionalHeader.DataDirectories[i];
					Write((long)directory.StartOffset, i == 14 ? (uint)directory.VirtualAddress + delta : 0);
					if (i != 14)
						Write((long)directory.StartOffset + 4, 0);
				}
				Write(cor20Header + 8, metadataRva);
				Write(cor20Header + 12, 0U - metadataRva);
			}

			using var newModule = ModuleDefMD.Load(image);
			// The new sections would be past 4 GB
			var exception = Assert.Throws<ModuleWriterException>(() => newModule.NativeWrite(new MemoryStream(), new(newModule, optimizeImageSize: true) { Logger = DummyLogger.NoThrowInstance }));
			Assert.Contains("The image is too big", exception.Message, StringComparison.Ordinal);
		}
	}
}
