// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using PEReader = System.Reflection.PortableExecutable.PEReader;
using System.Collections.Immutable;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.PE;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// A method with <see cref="MethodDef.ExportInfo"/> is exported like a function of a native DLL when the
	/// module is written: <see cref="ModuleWriter"/> creates the export directory, a vtable and a small native
	/// stub per method.
	/// </summary>
	public class ExportedMethodTests {
		const string Source = @"
public static class Functions {
	public static int First(int a) => a;
	public static int Second(int a) => a + 1;
	public static int NotExported(int a) => a + 2;
}";

		// Compiles the code above, exports First and Second, and writes the module for a CPU
		static byte[] WriteWithExports(Machine machine) =>
			WriteWithExports(machine, functions => {
				// Not in alphabetical order: the export directory must be sorted by name
				functions.FindMethod("Second")!.ExportInfo = new MethodExportInfo("ExportedSecond");
				functions.FindMethod("First")!.ExportInfo = new MethodExportInfo("ExportedFirst", 5);
			});

		// Compiles the code above and writes the module for a CPU
		// setExportInfo: gets the Functions class and sets the ExportInfo of its methods
		// logger: gets the writer's errors, the writer throws if it's null
		static byte[] WriteWithExports(Machine machine, Action<TypeDef> setExportInfo, ILogger? logger = null) {
			var image = CSharpCompiler.Compile(Source).Image;
			using (var module = ModuleDefMD.Load(image)) {
				setExportInfo(module.Find("Functions", isReflectionName: true)!);

				var options = new ModuleWriterOptions(module);
				options.Logger = logger;
				options.PEHeadersOptions.Machine = machine;
				// A module with native stubs isn't IL only
				options.Cor20HeaderOptions.Flags = ComImageFlags.Bit32Required;
				if (machine != Machine.I386) {
					options.Cor20HeaderOptions.Flags = 0;
					options.ModuleKind = ModuleKind.Dll;
				}
				var stream = new MemoryStream();
				module.Write(stream, options);
				return stream.ToArray();
			}
		}

		[Theory, InlineData(Machine.I386), InlineData(Machine.AMD64), InlineData(Machine.ARMNT), InlineData(Machine.ARM64), InlineData(Machine.IA64)]
		public void ExportDirectoryHasTheNamesSorted(Machine machine) {
			var written = WriteWithExports(machine);

			Assert.Equal(new[] { "ExportedFirst", "ExportedSecond" }, PEExports.GetNames(written));
		}

		[Theory, InlineData(Machine.I386), InlineData(Machine.AMD64), InlineData(Machine.ARMNT), InlineData(Machine.ARM64), InlineData(Machine.IA64)]
		public void ExportInfoIsReadFromTheWrittenFile(Machine machine) {
			using (var module = ModuleDefMD.Load(WriteWithExports(machine))) {
				var functions = module.Find("Functions", isReflectionName: true)!;

				Assert.False(module.IsILOnly);
				Assert.Equal(machine, module.Machine);
				var first = functions.FindMethod("First")!.ExportInfo;
				Assert.NotNull(first);
				Assert.Equal("ExportedFirst", first.Name);
				Assert.Equal((ushort)5, first.Ordinal);
				Assert.Equal("ExportedSecond", functions.FindMethod("Second")!.ExportInfo?.Name);
				Assert.Null(functions.FindMethod("NotExported")!.ExportInfo);
				// Every exported method has a vtable slot
				Assert.Equal(2, System.Linq.Enumerable.Sum(module.VTableFixups!.VTables, a => a.Methods.Count));
			}
		}

		[Fact]
		public void NamedExportWithoutAnOrdinalGetsTheNextOrdinal() {
			var written = WriteWithExports(Machine.I386);

			Assert.Equal(new Dictionary<int, string?> { { 5, "ExportedFirst" }, { 6, "ExportedSecond" } }, PEExports.GetFunctions(written));
		}

		// Fixed in 96cbcc25: the ordinal of an export that also has a name was ignored
		[Theory, InlineData(Machine.I386), InlineData(Machine.AMD64), InlineData(Machine.ARMNT), InlineData(Machine.ARM64), InlineData(Machine.IA64)]
		public void ExportsKeepTheirOrdinals(Machine machine) {
			var written = WriteWithExports(machine, functions => {
				functions.FindMethod("First")!.ExportInfo = new MethodExportInfo("ExportedFirst", 9);
				functions.FindMethod("Second")!.ExportInfo = new MethodExportInfo(7);
				functions.FindMethod("NotExported")!.ExportInfo = new MethodExportInfo("ExportedThird", 3);
			});

			Assert.Equal(new Dictionary<int, string?> { { 3, "ExportedThird" }, { 7, null }, { 9, "ExportedFirst" } }, PEExports.GetFunctions(written));
			// Fixed in 96cbcc25: the reader removed the ordinal of an export with a name
			using (var module = ModuleDefMD.Load(written)) {
				var functions = module.Find("Functions", isReflectionName: true)!;
				Assert.Equal((ushort)9, functions.FindMethod("First")!.ExportInfo!.Ordinal);
				Assert.Equal("ExportedFirst", functions.FindMethod("First")!.ExportInfo!.Name);
				Assert.Equal((ushort)7, functions.FindMethod("Second")!.ExportInfo!.Ordinal);
				Assert.Null(functions.FindMethod("Second")!.ExportInfo!.Name);
				Assert.Equal((ushort)3, functions.FindMethod("NotExported")!.ExportInfo!.Ordinal);
			}
		}

		static void ExportTwoMethodsWithTheSameOrdinal(TypeDef functions) {
			functions.FindMethod("First")!.ExportInfo = new MethodExportInfo("ExportedFirst", 4);
			functions.FindMethod("Second")!.ExportInfo = new MethodExportInfo("ExportedSecond", 4);
		}

		// Fixed in 12a8f130: the writer threw InvalidOperationException
		[Fact]
		public void TwoExportsWithTheSameOrdinalAreAWriterError() {
			var exception = Assert.Throws<ModuleWriterException>(() => WriteWithExports(Machine.I386, ExportTwoMethodsWithTheSameOrdinal));

			Assert.Contains("ordinal 4", exception.Message, StringComparison.Ordinal);
		}

		[Fact]
		public void FirstMethodKeepsTheOrdinalIfTheErrorIsIgnored() {
			var written = WriteWithExports(Machine.I386, ExportTwoMethodsWithTheSameOrdinal, DummyLogger.NoThrowInstance);

			Assert.Equal(new Dictionary<int, string?> { { 4, "ExportedFirst" } }, PEExports.GetFunctions(written));
		}

		// An export without a name and without an ordinal has the name of the method
		[Fact]
		public void ExportWithoutANameOrAnOrdinalHasTheNameOfTheMethod() {
			var written = WriteWithExports(Machine.I386, functions => functions.FindMethod("First")!.ExportInfo = new MethodExportInfo());

			Assert.Equal(new[] { "First" }, PEExports.GetNames(written));
		}

		// Two exports can't have the same name, and a name can't be empty. If the error is ignored, the method isn't
		// exported.
		[Theory]
		[InlineData("same name", "Exported method name Exported is used by more than one method")]
		[InlineData("empty name", "Exported method name is null or empty")]
		// Fixed in this commit: it was written without an error. The name in the file ends at the NUL char, so it
		// was read as "Exported", the name of the other export.
		[InlineData("name with a NUL char", "Exported method name contains a NUL char")]
		public void InvalidExportNameIsAWriterError(string what, string expectedError) {
			void SetExportInfo(TypeDef functions) {
				functions.FindMethod("First")!.ExportInfo = new MethodExportInfo("Exported");
				functions.FindMethod("Second")!.ExportInfo = new MethodExportInfo(what switch {
					"same name" => "Exported",
					"empty name" => string.Empty,
					_ => "Exported\0Second",
				});
			}

			var exception = Assert.Throws<ModuleWriterException>(() => WriteWithExports(Machine.I386, SetExportInfo));
			Assert.Contains(expectedError, exception.Message, StringComparison.Ordinal);

			var written = WriteWithExports(Machine.I386, SetExportInfo, DummyLogger.NoThrowInstance);
			Assert.Equal(new[] { "Exported" }, PEExports.GetNames(written));
		}

		// The export directory has an array of all functions from the smallest to the biggest ordinal, it can't have
		// more than 65536 functions. If the error is ignored, nothing is exported.
		[Fact]
		public void TooManyExportedFunctionsAreAWriterError() {
			static void SetExportInfo(TypeDef functions) {
				functions.FindMethod("First")!.ExportInfo = new MethodExportInfo("First", 0);
				functions.FindMethod("Second")!.ExportInfo = new MethodExportInfo("Second", 0xFFFF);
				// It gets the next ordinal, 0x10000
				functions.FindMethod("NotExported")!.ExportInfo = new MethodExportInfo("Third");
			}

			var exception = Assert.Throws<ModuleWriterException>(() => WriteWithExports(Machine.I386, SetExportInfo));
			Assert.Contains("Exported function array is too big", exception.Message, StringComparison.Ordinal);

			var written = WriteWithExports(Machine.I386, SetExportInfo, DummyLogger.NoThrowInstance);
			Assert.Empty(PEExports.GetNames(written));
		}

		// An export without an ordinal gets the ordinal after the highest one. Fixed in this commit: if the lowest
		// ordinal isn't 0, an ordinal greater than 65535 was written without an error. dnlib read it as ordinal 0.
		[Fact]
		public void OrdinalGreaterThan65535IsAWriterError() {
			static void SetExportInfo(TypeDef functions) {
				functions.FindMethod("First")!.ExportInfo = new MethodExportInfo("First", 0xFFFF);
				// It gets the next ordinal, 0x10000
				functions.FindMethod("Second")!.ExportInfo = new MethodExportInfo("Second");
			}

			var exception = Assert.Throws<ModuleWriterException>(() => WriteWithExports(Machine.I386, SetExportInfo));
			Assert.Contains("Exported function ordinal is greater than 65535", exception.Message, StringComparison.Ordinal);

			var written = WriteWithExports(Machine.I386, SetExportInfo, DummyLogger.NoThrowInstance);
			Assert.Empty(PEExports.GetNames(written));
		}

		// The export directory's name of the DLL is the module's name. If an export has the same name, both use
		// the same string.
		[Fact]
		public void ExportWithTheNameOfTheModuleUsesTheSameString() {
			var image = CSharpCompiler.Compile(Source).Image;
			byte[] written;
			using (var module = ModuleDefMD.Load(image)) {
				module.Name = "Exported";
				module.Find("Functions", isReflectionName: true)!.FindMethod("First")!.ExportInfo = new MethodExportInfo("Exported");
				var options = new ModuleWriterOptions(module);
				options.Cor20HeaderOptions.Flags = ComImageFlags.Bit32Required;
				var stream = new MemoryStream();
				module.Write(stream, options);
				written = stream.ToArray();
			}

			Assert.Equal(new[] { "Exported" }, PEExports.GetNames(written));
			using (var peReader = new PEReader(ImmutableArray.Create(written))) {
				var directory = peReader.GetSectionData(peReader.PEHeaders.PEHeader!.ExportTableDirectory.RelativeVirtualAddress).GetReader();
				// IMAGE_EXPORT_DIRECTORY: Name (the RVA of the DLL's name) is at offset 12, AddressOfNames at offset 32
				directory.Offset = 12;
				int nameRva = directory.ReadInt32();
				directory.Offset = 32;
				int addressOfNames = directory.ReadInt32();
				Assert.Equal(nameRva, peReader.GetSectionData(addressOfNames).GetReader().ReadInt32());
			}
		}

		// The DLL name in the export directory is the output file name (w/o path), like ilasm and native linkers
		// write it. If the output isn't a file, it's the module's name.
		[Fact]
		public void ExportDirectoryDllNameIsTheOutputFileName() {
			static string GetDllName(byte[] image) {
				using (var peReader = new PEReader(ImmutableArray.Create(image))) {
					var directory = peReader.GetSectionData(peReader.PEHeaders.PEHeader!.ExportTableDirectory.RelativeVirtualAddress).GetReader();
					// IMAGE_EXPORT_DIRECTORY: Name (the RVA of the DLL's name) is at offset 12
					directory.Offset = 12;
					var name = peReader.GetSectionData(directory.ReadInt32()).GetReader();
					var bytes = new List<byte>();
					for (byte b; (b = name.ReadByte()) != 0;)
						bytes.Add(b);
					return System.Text.Encoding.UTF8.GetString([.. bytes]);
				}
			}

			using var dir = new TempDirectory();
			var image = CSharpCompiler.Compile(Source).Image;
			using (var module = ModuleDefMD.Load(image)) {
				module.Name = "NameInMetadata.dll";
				module.Find("Functions", isReflectionName: true)!.FindMethod("First")!.ExportInfo = new MethodExportInfo("Exported");
				var options = new ModuleWriterOptions(module);
				options.Cor20HeaderOptions.Flags = ComImageFlags.Bit32Required;

				var file = dir.GetPath("Output.dll");
				module.Write(file, options);
				Assert.Equal("Output.dll", GetDllName(File.ReadAllBytes(file)));

				var stream = new MemoryStream();
				module.Write(stream, options);
				Assert.Equal("NameInMetadata.dll", GetDllName(stream.ToArray()));
			}
		}

		// While the module is written, the export directory and the vtable fixups are chunks of the PE headers and
		// of the .NET header, at the place where they're written
		[Fact]
		public void ExportDirectoryAndVTableFixupsAreChunksOfTheHeaders() {
			var image = CSharpCompiler.Compile(Source).Image;
			byte[] written;
			IChunk? exportDirectory = null, vtableFixups = null;
			using (var module = ModuleDefMD.Load(image)) {
				module.Find("Functions", isReflectionName: true)!.FindMethod("First")!.ExportInfo = new MethodExportInfo("Exported");
				var options = new ModuleWriterOptions(module);
				options.Cor20HeaderOptions.Flags = ComImageFlags.Bit32Required;
				options.WriterEvent += (sender, e) => {
					if (e.Event != ModuleWriterEvent.End)
						return;
					var writer = (ModuleWriter)e.Writer;
					exportDirectory = writer.PEHeaders.ExportDirectory;
					vtableFixups = writer.ImageCor20Header.VtableFixups;
				};
				var stream = new MemoryStream();
				module.Write(stream, options);
				written = stream.ToArray();
			}

			Assert.NotNull(exportDirectory);
			Assert.NotNull(vtableFixups);
			Assert.Equal(0U, exportDirectory!.CalculateAlignment());
			Assert.Equal(0U, vtableFixups!.CalculateAlignment());
			using (var peReader = new PEReader(ImmutableArray.Create(written))) {
				var exports = peReader.PEHeaders.PEHeader!.ExportTableDirectory;
				Assert.Equal(exports.RelativeVirtualAddress, (int)exportDirectory.RVA);
				Assert.Equal(exports.Size, (int)exportDirectory.GetFileLength());
				Assert.True(peReader.PEHeaders.TryGetDirectoryOffset(exports, out int offset));
				Assert.Equal(offset, (int)exportDirectory.FileOffset);
				Assert.Equal(peReader.PEHeaders.CorHeader!.VtableFixupsDirectory.RelativeVirtualAddress, (int)vtableFixups.RVA);
				Assert.True(peReader.PEHeaders.TryGetDirectoryOffset(peReader.PEHeaders.CorHeader.VtableFixupsDirectory, out offset));
				Assert.Equal(offset, (int)vtableFixups.FileOffset);
			}
		}

		[Fact]
		public void ModuleWithoutExportedMethodsHasNoExportDirectory() =>
			Assert.Empty(PEExports.GetNames(CSharpCompiler.Compile(Source).Image));

		// The ARM64 stubs have the address of their slot relative to the code, so nothing must be relocated when
		// the file is loaded at another address. The file has no relocations and no section for them: a section
		// can't be empty. Added for issue 165 (ARM64 exports).
		[Fact]
		public void Arm64FileWithExportsHasNoRelocations() {
			var written = WriteWithExports(Machine.ARM64);

			using (var peImage = new PEImage(written)) {
				Assert.DoesNotContain(peImage.ImageSectionHeaders, a => a.DisplayName == ".reloc");
				Assert.Contains(peImage.ImageSectionHeaders, a => a.DisplayName == ".sdata");
				Assert.All(peImage.ImageSectionHeaders, a => Assert.NotEqual(0U, a.VirtualSize));
				var relocations = peImage.ImageNTHeaders.OptionalHeader.DataDirectories[5];
				Assert.Equal(0U, (uint)relocations.VirtualAddress);
				Assert.Equal(0U, relocations.Size);
			}
		}

		[Theory, InlineData(Machine.I386), InlineData(Machine.AMD64), InlineData(Machine.ARMNT), InlineData(Machine.IA64)]
		public void FileWithExportsForOtherProcessorsHasRelocations(Machine machine) {
			var written = WriteWithExports(machine);

			using (var peImage = new PEImage(written)) {
				var section = Assert.Single(peImage.ImageSectionHeaders, a => a.DisplayName == ".reloc");
				var relocations = peImage.ImageNTHeaders.OptionalHeader.DataDirectories[5];
				Assert.Equal(section.VirtualAddress, relocations.VirtualAddress);
				Assert.NotEqual(0U, relocations.Size);
			}
		}

		// A file with exported methods isn't IL only: Windows calls its entry point, which is a stub that jumps
		// to the function of mscoree.dll that the file imports. Its address is the file's only imported address.
		[Theory, InlineData(Machine.I386), InlineData(Machine.AMD64), InlineData(Machine.ARMNT), InlineData(Machine.ARM64), InlineData(Machine.IA64)]
		public void EntryPointOfAFileWithExportsJumpsToTheImportedFunction(Machine machine) {
			var written = WriteWithExports(machine);

			using (var peImage = new PEImage(written)) {
				Assert.True(CpuArch.TryGetCpuArch(machine, out var cpuArch));
				var optionalHeader = peImage.ImageNTHeaders.OptionalHeader;
				var importedAddresses = optionalHeader.DataDirectories[12];
				Assert.NotEqual(0U, (uint)importedAddresses.VirtualAddress);
				Assert.NotEqual(0U, (uint)optionalHeader.AddressOfEntryPoint);
				var reader = peImage.CreateReader();
				reader.Position = (uint)peImage.ToFileOffset(optionalHeader.AddressOfEntryPoint);

				Assert.True(cpuArch.TryGetExportedRvaFromStub(ref reader, peImage, out uint slotRva));

				Assert.Equal((uint)importedAddresses.VirtualAddress, slotRva);
			}
		}

		// An exported method needs a few bytes of native code that jump to it. dnlib has that code for x86, x64,
		// ARM, ARM64 and Itanium, not for the other processors.
		[Fact]
		public void ExportedMethodForAProcessorWithoutNativeStubIsAnError() {
			var exception = Assert.Throws<ModuleWriterException>(() => WriteWithExports(Machine.RISCV64));
			Assert.Contains("the CPU architecture isn't supported", exception.Message, StringComparison.Ordinal);

			// If the error is ignored, the file has no export directory, but it's the same module
			var written = WriteWithExports(Machine.RISCV64, functions => functions.FindMethod("First")!.ExportInfo = new MethodExportInfo("ExportedFirst"),
				DummyLogger.NoThrowInstance);
			Assert.Empty(PEExports.GetNames(written));
			using (var module = ModuleDefMD.Load(written)) {
				Assert.Equal(Machine.RISCV64, module.Machine);
				Assert.NotNull(module.Find("Functions", isReflectionName: true)!.FindMethod("First"));
			}
		}

		// The options of an exported method are the flags of its vtable: methods with other options are in
		// other vtables
		[Fact]
		public void TheOptionsOfAnExportAreTheFlagsOfItsVTable() {
			var written = WriteWithExports(Machine.AMD64, functions => {
				functions.FindMethod("First")!.ExportInfo = new MethodExportInfo("ExportedFirst", null, MethodExportInfoOptions.FromUnmanaged | MethodExportInfoOptions.FromUnmanagedRetainAppDomain);
				functions.FindMethod("Second")!.ExportInfo = new MethodExportInfo("ExportedSecond", null, MethodExportInfoOptions.FromUnmanaged | MethodExportInfoOptions.CallMostDerived);
			});

			using (var module = ModuleDefMD.Load(written)) {
				var vtables = module.VTableFixups!.VTables;
				Assert.Equal(2, vtables.Count);
				Assert.Contains(vtables, a => (a.Flags & VTableFlags.FromUnmanagedRetainAppDomain) != 0);
				Assert.Contains(vtables, a => (a.Flags & VTableFlags.CallMostDerived) != 0);
				var functions = module.Find("Functions", isReflectionName: true)!;
				Assert.Equal(MethodExportInfoOptions.FromUnmanaged | MethodExportInfoOptions.FromUnmanagedRetainAppDomain, functions.FindMethod("First")!.ExportInfo!.Options);
				Assert.Equal(MethodExportInfoOptions.FromUnmanaged | MethodExportInfoOptions.CallMostDerived, functions.FindMethod("Second")!.ExportInfo!.Options);
			}
		}

		// Changes a 32-bit value of a written file with exports. 'field' is the name of the value: a field of the
		// export directory, its data directory, or the vtable fixups directory of the .NET header.
		static byte[] PatchExports(string field, uint value) {
			var image = WriteWithExports(Machine.AMD64);
			uint offset;
			using (var module = ModuleDefMD.Load(image)) {
				var peImage = module.Metadata.PEImage;
				var exportDirectory = peImage.ImageNTHeaders.OptionalHeader.DataDirectories[0];
				uint exportOffset = (uint)peImage.ToFileOffset(exportDirectory.VirtualAddress);
				offset = field switch {
					"export directory RVA" => (uint)exportDirectory.StartOffset,
					"export directory size" => (uint)exportDirectory.StartOffset + 4,
					"AddressOfFunctions" => exportOffset + 28,
					"AddressOfNames" => exportOffset + 32,
					"first name" => (uint)peImage.ToFileOffset((dnlib.PE.RVA)LittleEndian.ToUInt32(image, (int)exportOffset + 32)),
					// The vtable fixups directory is at offset 0x30 of the .NET header
					"vtable fixups RVA" => (uint)module.Metadata.ImageCor20Header.StartOffset + 0x30,
					_ => throw new ArgumentException(field),
				};
			}
			LittleEndian.GetBytes(value).CopyTo(image, (int)offset);
			return image;
		}

		static MethodExportInfo? GetExportInfo(ModuleDefMD module, string method) =>
			module.Find("Functions", isReflectionName: true)!.FindMethod(method)!.ExportInfo;

		// An export directory or a table of it that isn't in the file has no exports; the module is still read
		[Theory]
		[InlineData("export directory RVA", 0xFFFFFF00)]
		[InlineData("AddressOfFunctions", 0xFFFFFF00)]
		[InlineData("vtable fixups RVA", 0xFFFFFF00)]
		public void InvalidExportDirectoryHasNoExports(string field, uint value) {
			using (var module = ModuleDefMD.Load(PatchExports(field, value))) {
				Assert.Null(GetExportInfo(module, "First"));
				Assert.Null(GetExportInfo(module, "Second"));
			}
		}

		// Windows finds the exported functions (GetProcAddress()) whatever the size of the directory is
		[Theory]
		[InlineData(0)]
		[InlineData(0x10)]
		[InlineData(0x27)]
		[InlineData(0x28)]
		[InlineData(0xFFFFFFFF)]
		public void SizeOfTheExportDirectoryIsIgnored(uint size) {
			using (var module = ModuleDefMD.Load(PatchExports("export directory size", size))) {
				Assert.Equal("ExportedFirst", GetExportInfo(module, "First")!.Name);
				Assert.Equal("ExportedSecond", GetExportInfo(module, "Second")!.Name);
			}
		}

		// Without the table of names, the exports only have their ordinals. A name whose RVA is 0 is empty.
		[Fact]
		public void ExportWithoutANameKeepsItsOrdinal() {
			using (var module = ModuleDefMD.Load(PatchExports("AddressOfNames", 0xFFFFFF00))) {
				var first = GetExportInfo(module, "First")!;
				Assert.Null(first.Name);
				Assert.Equal((ushort)5, first.Ordinal);
				Assert.Null(GetExportInfo(module, "Second")!.Name);
			}
			using (var module = ModuleDefMD.Load(PatchExports("first name", 0))) {
				// The names are sorted: ExportedFirst is the first one
				Assert.Equal(string.Empty, GetExportInfo(module, "First")!.Name);
				Assert.Equal("ExportedSecond", GetExportInfo(module, "Second")!.Name);
			}
		}
	}
}
