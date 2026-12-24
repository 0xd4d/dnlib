// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.PE;
using dnlib.TestUtils;
using dnlib.TestUtils.Dumping;
using Xunit;
using ImageLayout = dnlib.PE.ImageLayout;

namespace dnlib.Tests.Loading {
	/// <summary>
	/// A module can be read from a byte array, a file (it's memory mapped), a stream, or memory that isn't
	/// managed. The data is either a file as it is on disk, or a file that the OS loaded: its sections are then
	/// at their addresses in memory (<see cref="ImageLayout.Memory"/>). Every way must give the same module.
	/// </summary>
	public sealed class LoadPathTests : IDisposable {
		static byte[] Image => Fixtures.Fixtures.Features.Image;
		readonly ModuleDefMD expected = ModuleDefMD.Load(Image);

		public void Dispose() => expected.Dispose();

		void AssertIsTheExpectedModule(ModuleDefMD module) =>
			ModuleComparer.AssertEqual(expected, module, new ModuleDumpOptions { MaxStack = true });

		[Fact]
		public void FileName() {
			using (var directory = new TempDirectory()) {
				var file = directory.GetPath("Features.exe");
				File.WriteAllBytes(file, Image);

				using (var module = ModuleDefMD.Load(file)) {
					Assert.Equal(file, module.Location);
					AssertIsTheExpectedModule(module);
				}
				// The file isn't locked anymore
				File.Delete(file);
			}
		}

		[Fact]
		public void Stream() {
			using (var module = ModuleDefMD.Load(new MemoryStream(Image))) {
				Assert.Equal(string.Empty, module.Location);
				AssertIsTheExpectedModule(module);
			}
		}

		// The whole stream is read, whatever its position is
		[Fact]
		public void StreamThatIsNotAtItsStart() {
			var stream = new MemoryStream(Image);
			stream.Position = 100;

			using (var module = ModuleDefMD.Load(stream))
				AssertIsTheExpectedModule(module);
		}

		// A stream that says it's longer than 2 GB
		sealed class HugeStream : Stream {
			public override bool CanRead => true;
			public override bool CanSeek => true;
			public override bool CanWrite => false;
			public override long Length => (long)int.MaxValue + 1;
			public override long Position { get; set; }
			public override void Flush() { }
			public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
			public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
			public override void SetLength(long value) => throw new NotSupportedException();
			public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
		}

		// The stream is read into an array, so it can't be longer than an array
		[Fact]
		public void StreamLongerThanAnArrayIsRejected() {
			var exception = Assert.Throws<ArgumentException>(() => ModuleDefMD.Load(new HugeStream()));
			Assert.Equal("Stream is too big", exception.Message);
		}

		[Fact]
		public void PEImageOfAByteArray() {
			using (var module = ModuleDefMD.Load(new PEImage(Image)))
				AssertIsTheExpectedModule(module);
		}

		[Fact]
		public void UnmanagedMemoryWithTheFileLayout() {
			var memory = Marshal.AllocHGlobal(Image.Length);
			try {
				Marshal.Copy(Image, 0, memory, Image.Length);

				using (var module = ModuleDefMD.LoadUnsafe(memory, (ModuleCreationOptions?)null, ImageLayout.File))
					AssertIsTheExpectedModule(module);
			}
			finally {
				Marshal.FreeHGlobal(memory);
			}
		}

		// What the OS does when it loads a PE file: the headers stay at the start, and every section is copied
		// to its address (RVA)
		static byte[] CreateMemoryLayout(byte[] fileImage) {
			using (var peReader = new PEReader(ImmutableArray.Create(fileImage))) {
				var headers = peReader.PEHeaders;
				var memoryImage = new byte[headers.PEHeader!.SizeOfImage];
				Array.Copy(fileImage, memoryImage, headers.PEHeader.SizeOfHeaders);
				foreach (var section in headers.SectionHeaders)
					Array.Copy(fileImage, section.PointerToRawData, memoryImage, section.VirtualAddress, Math.Min(section.SizeOfRawData, section.VirtualSize));
				return memoryImage;
			}
		}

		[Fact]
		public void ByteArrayWithTheMemoryLayout() {
			var memoryImage = CreateMemoryLayout(Image);
			Assert.NotEqual(Image.Length, memoryImage.Length);

			using (var module = ModuleDefMD.Load(new PEImage(memoryImage, ImageLayout.Memory, verify: true)))
				AssertIsTheExpectedModule(module);
		}

		[Fact]
		public void UnmanagedMemoryWithTheMemoryLayout() {
			var memoryImage = CreateMemoryLayout(Image);
			var memory = Marshal.AllocHGlobal(memoryImage.Length);
			try {
				Marshal.Copy(memoryImage, 0, memory, memoryImage.Length);

				// The memory layout is the default for an address: it's where a loaded module is
				using (var module = ModuleDefMD.LoadUnsafe(memory))
					AssertIsTheExpectedModule(module);
				using (var module = ModuleDefMD.LoadUnsafe(memory, (ModuleCreationOptions?)null, ImageLayout.Memory))
					AssertIsTheExpectedModule(module);
			}
			finally {
				Marshal.FreeHGlobal(memory);
			}
		}

		// AssemblyDef.Load() reads the module at an address too and returns its assembly
		[Fact]
		public void AssemblyInUnmanagedMemory() {
			var memoryImage = CreateMemoryLayout(Image);
			var memory = Marshal.AllocHGlobal(memoryImage.Length);
			try {
				Marshal.Copy(memoryImage, 0, memory, memoryImage.Length);

				var assembly = AssemblyDef.LoadUnsafe(memory);
				using (assembly.ManifestModule) {
					AssertIsTheExpectedModule((ModuleDefMD)assembly.ManifestModule!);
					Assert.Same(assembly, assembly.ManifestModule!.Assembly);
				}
				var context = ModuleDef.CreateModuleContext();
				var assemblyWithContext = AssemblyDef.LoadUnsafe(memory, context);
				using (assemblyWithContext.ManifestModule)
					Assert.Same(context, assemblyWithContext.ManifestModule!.Context);
			}
			finally {
				Marshal.FreeHGlobal(memory);
			}
			Assert.Throws<ArgumentNullException>(() => AssemblyDef.LoadUnsafe(IntPtr.Zero));
		}

		// A module without an assembly (a .netmodule) isn't an assembly: the memory isn't kept
		[Fact]
		public void ModuleWithoutAnAssemblyInUnmanagedMemoryIsNotAnAssembly() {
			var netModule = CSharpCompiler.Compile("public class C { }", new CSharpCompilerOptions { OutputKind = Microsoft.CodeAnalysis.OutputKind.NetModule }).Image;
			var memoryImage = CreateMemoryLayout(netModule);
			var memory = Marshal.AllocHGlobal(memoryImage.Length);
			try {
				Marshal.Copy(memoryImage, 0, memory, memoryImage.Length);

				var exception = Assert.Throws<BadImageFormatException>(() => AssemblyDef.LoadUnsafe(memory));
				Assert.Contains("only a .NET module", exception.Message, StringComparison.Ordinal);
				using (var module = ModuleDefMD.LoadUnsafe(memory))
					Assert.Null(module.Assembly);
			}
			finally {
				Marshal.FreeHGlobal(memory);
			}
		}

		// Found by mutation testing: a file without an Assembly row is a netmodule, whatever its PE header says
		[Fact]
		public void ModuleWithoutAnAssemblyIsANetModule() {
			var netModule = CSharpCompiler.Compile("public class C { }", new CSharpCompilerOptions { OutputKind = Microsoft.CodeAnalysis.OutputKind.NetModule }).Image;

			using (var module = ModuleDefMD.Load(netModule)) {
				Assert.Equal(0U, module.TablesStream.AssemblyTable.Rows);
				Assert.Equal(ModuleKind.NetModule, module.Kind);
			}
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class C { }").Image))
				Assert.Equal(ModuleKind.Dll, module.Kind);
		}

		// A module that the runtime has loaded is read from the runtime's memory
		[Fact]
		public void ModuleOfTheRunningProgram() {
			var runtimeModule = typeof(LoadPathTests).Module;

			using (var fromRuntime = ModuleDefMD.LoadUnsafe(runtimeModule))
			using (var fromFile = ModuleDefMD.Load(File.ReadAllBytes(runtimeModule.FullyQualifiedName))) {
				ModuleComparer.AssertEqual(fromFile, fromRuntime, new ModuleDumpOptions { MaxStack = true });
			}
		}

		// Found by mutation testing: the module is read from the runtime's memory if the runtime has its address
		// (it then has no location), and only else from its file
		[Fact]
		public void ModuleOfTheRunningProgramIsReadFromMemoryIfTheRuntimeHasItsAddress() {
			var runtimeModule = typeof(LoadPathTests).Module;
			var handle = Marshal.GetHINSTANCE(runtimeModule);
			bool hasAddress = handle != IntPtr.Zero && handle != new IntPtr(-1);

			using (var fromRuntime = ModuleDefMD.LoadUnsafe(runtimeModule))
				Assert.Equal(hasAddress ? string.Empty : runtimeModule.FullyQualifiedName, fromRuntime.Location);
		}

		[Fact]
		public void ModuleWrittenToAFileIsReadFromTheFile() {
			using (var directory = new TempDirectory()) {
				var file = directory.GetPath("Written.exe");

				expected.Write(file);

				using (var module = ModuleDefMD.Load(file))
					ModuleComparer.AssertEqual(expected, module);
			}
		}

		[Fact]
		public void DataThatIsNotAPEFileIsRejected() {
			Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(new byte[100]));
			Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(new MemoryStream(new byte[] { (byte)'M', (byte)'Z', 0, 0 })));
			Assert.ThrowsAny<IOException>(() => ModuleDefMD.Load(Path.Combine(Path.GetTempPath(), "dnlib-test-file-that-does-not-exist.dll")));
		}

		// The overloads with a context or options: the module gets them
		[Fact]
		public void TheOverloadsWithAContextUseIt() {
			var context = new ModuleContext();
			var runtimeModule = typeof(LoadPathTests).Module;
			var memory = Marshal.AllocHGlobal(Image.Length);
			try {
				Marshal.Copy(Image, 0, memory, Image.Length);
				var modules = new[] {
					ModuleDefMD.LoadUnsafe(runtimeModule, context),
					ModuleDefMD.LoadUnsafe(runtimeModule, new ModuleCreationOptions(context)),
					ModuleDefMD.LoadUnsafe(runtimeModule, context, ImageLayout.Memory),
					ModuleDefMD.Load(new PEImage(Image), context),
					ModuleDefMD.Load(new PEImage(Image), new ModuleCreationOptions(context)),
					ModuleDefMD.LoadUnsafe(memory, context, ImageLayout.File),
				};
				foreach (var module in modules) {
					Assert.Same(context, module.Context);
					module.Dispose();
				}
				using (var module = ModuleDefMD.Load(new PEImage(Image)))
					AssertIsTheExpectedModule(module);
			}
			finally {
				Marshal.FreeHGlobal(memory);
			}
		}

		static int CountPropertiesOfC(ModuleDefMD module) {
			using (module)
				return module.Find("C", isReflectionName: true)!.Properties.Count;
		}

		// Found by mutation testing: the overloads with options read the metadata like the runtime of the options
		// does. The input has a property list that starts at row 0: the CLR reads it as if it started at row 1,
		// Mono reads no property.
		[Theory]
		[InlineData(CLRRuntimeReaderKind.CLR, 1)]
		[InlineData(CLRRuntimeReaderKind.Mono, 0)]
		public void TheOverloadsWithOptionsReadTheMetadataLikeTheRuntimeOfTheOptions(CLRRuntimeReaderKind runtime, int expectedProperties) {
			var compiled = CSharpCompiler.Compile("public class C { public int Property { get; set; } }").Image;
			var image = new MetadataPatcher(compiled).SetCell(Table.PropertyMap, 1, "PropertyList", 0).ToArray();
			var memoryImage = CreateMemoryLayout(image);
			var memory = Marshal.AllocHGlobal(memoryImage.Length);
			try {
				Marshal.Copy(memoryImage, 0, memory, memoryImage.Length);

				Assert.Equal(expectedProperties, CountPropertiesOfC(ModuleDefMD.Load(image, new ModuleCreationOptions { Runtime = runtime })));
				Assert.Equal(expectedProperties, CountPropertiesOfC(ModuleDefMD.Load(new PEImage(image), new ModuleCreationOptions { Runtime = runtime })));
				Assert.Equal(expectedProperties, CountPropertiesOfC(ModuleDefMD.LoadUnsafe(memory, new ModuleCreationOptions { Runtime = runtime })));
				Assert.Equal(expectedProperties, CountPropertiesOfC(ModuleDefMD.LoadUnsafe(memory, new ModuleCreationOptions { Runtime = runtime }, ImageLayout.Memory)));
			}
			finally {
				Marshal.FreeHGlobal(memory);
			}
		}

		// The layout of an address without a layout is found from where its .NET header and metadata are
		[Fact]
		public void AnAddressWithAFileIsReadAsAFileIfItIsNotALoadedImage() {
			// The memory layout reads up to SizeOfImage bytes, the rest are 0
			int size = Math.Max(CreateMemoryLayout(Image).Length, Image.Length);
			var memory = Marshal.AllocHGlobal(size);
			try {
				Marshal.Copy(new byte[size], 0, memory, size);
				Marshal.Copy(Image, 0, memory, Image.Length);

				using (var module = ModuleDefMD.LoadUnsafe(memory))
					AssertIsTheExpectedModule(module);
			}
			finally {
				Marshal.FreeHGlobal(memory);
			}
		}

		// Found by mutation testing: the PE headers are verified if the address has no layout. This file doesn't start with "MZ".
		[Fact]
		public void AnAddressWithAFileThatHasAnInvalidPEHeaderIsRejected() {
			var image = (byte[])Image.Clone();
			image[0] = (byte)'Z';
			image[1] = (byte)'M';
			// Without verification, the file can be read
			using (var module = ModuleDefMD.Load(new PEImage(image, verify: false)))
				AssertIsTheExpectedModule(module);
			int size = Math.Max(CreateMemoryLayout(Image).Length, image.Length);
			var memory = Marshal.AllocHGlobal(size);
			try {
				Marshal.Copy(new byte[size], 0, memory, size);
				Marshal.Copy(image, 0, memory, image.Length);

				Assert.Throws<BadImageFormatException>(() => ModuleDefMD.LoadUnsafe(memory));
			}
			finally {
				Marshal.FreeHGlobal(memory);
			}
		}

		// A PE file with .NET metadata that has no tables stream (it was renamed)
		static byte[] ImageWithoutTablesStream => new MetadataPatcher(Image).RenameStream("#~", "#X").ToArray();

		// A file whose metadata is invalid is rejected by every overload, also by those that create the PE image
		[Fact]
		public void InvalidMetadataIsRejectedByEveryOverload() {
			var image = ImageWithoutTablesStream;
			Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(image));

			var fileName = Path.Combine(Path.GetTempPath(), $"dnlib-test-{Guid.NewGuid()}.dll");
			try {
				File.WriteAllBytes(fileName, image);
				Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(fileName));
			}
			finally {
				File.Delete(fileName);
			}

			var memoryImage = CreateMemoryLayout(image);
			int size = Math.Max(memoryImage.Length, image.Length);
			var memory = Marshal.AllocHGlobal(size);
			try {
				Marshal.Copy(new byte[size], 0, memory, size);
				Marshal.Copy(memoryImage, 0, memory, memoryImage.Length);
				Assert.Throws<BadImageFormatException>(() => ModuleDefMD.LoadUnsafe(memory));
				Assert.Throws<BadImageFormatException>(() => ModuleDefMD.LoadUnsafe(memory, (ModuleCreationOptions?)null, ImageLayout.Memory));
			}
			finally {
				Marshal.FreeHGlobal(memory);
			}
		}

		// The overloads of an address without a layout: the image is a loaded image
		[Fact]
		public void AnAddressHasAnImageWithTheMemoryLayout() {
			var memoryImage = CreateMemoryLayout(Image);
			var memory = Marshal.AllocHGlobal(memoryImage.Length);
			try {
				Marshal.Copy(memoryImage, 0, memory, memoryImage.Length);
				var context = new ModuleContext();

				using (var module = ModuleDefMD.LoadUnsafe(memory))
					AssertIsTheExpectedModule(module);
				using (var module = ModuleDefMD.LoadUnsafe(memory, context)) {
					Assert.Same(context, module.Context);
					AssertIsTheExpectedModule(module);
				}
			}
			finally {
				Marshal.FreeHGlobal(memory);
			}
		}

		// A module that was created in memory (System.Reflection.Emit) has no file and no PE image.
		// Fixed in this commit: on .NET, dnlib tried to read a file with the name of the module (FileNotFoundException).
		[Fact]
		public void ADynamicModuleCanNotBeRead() {
			var assemblyBuilder = System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(new System.Reflection.AssemblyName("Dynamic"), System.Reflection.Emit.AssemblyBuilderAccess.Run);
			var moduleBuilder = assemblyBuilder.DefineDynamicModule("Dynamic");

			Assert.Throws<InvalidOperationException>(() => ModuleDefMD.LoadUnsafe(moduleBuilder));
		}

		// The layout of an image in memory is found from where its .NET header and metadata are
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void TheLayoutOfAnImageInMemoryIsFound(bool canHaveHoles) {
			foreach (var (image, layout) in new[] { (Image, ImageLayout.File), (CreateMemoryLayout(Image), ImageLayout.Memory) }) {
				var memory = Marshal.AllocHGlobal(image.Length);
				try {
					Marshal.Copy(image, 0, memory, image.Length);
					Assert.Equal(layout, ModuleDefMD.GetImageLayout(memory, canHaveHoles));
				}
				finally {
					Marshal.FreeHGlobal(memory);
				}
			}
		}

		// Some C++/CLI files (eg. Microsoft.AppV.AppvClientComConsumer.dll): the first section, with the .NET data, has the same
		// position in both layouts, but the next section doesn't. dnlib returned the memory layout and read the wrong Win32 resources.
		[Theory]
		[InlineData(false, false)]
		[InlineData(false, true)]
		[InlineData(true, false)]
		[InlineData(true, true)]
		public void TheLayoutIsFoundIfOnlyTheNativeDataHasDifferentPositions(bool canHaveHoles, bool useResources) {
			var file = CreateImageWithTheSameDotNetPositions(useResources ? 2 : 5);
			using (var peImage = new PEImage(file)) {
				var dataDirs = peImage.ImageNTHeaders.OptionalHeader.DataDirectories;
				Assert.Equal((uint)dataDirs[14].VirtualAddress, (uint)peImage.ToFileOffset(dataDirs[14].VirtualAddress));
				Assert.NotEqual((uint)dataDirs[useResources ? 2 : 5].VirtualAddress, (uint)peImage.ToFileOffset(dataDirs[useResources ? 2 : 5].VirtualAddress));
			}
			foreach (var (image, layout) in new[] { (file, ImageLayout.File), (CreateMemoryLayout(file), ImageLayout.Memory) }) {
				var memory = Marshal.AllocHGlobal(image.Length);
				try {
					Marshal.Copy(image, 0, memory, image.Length);
					Assert.Equal(layout, ModuleDefMD.GetImageLayout(memory, canHaveHoles));
					using (var module = ModuleDefMD.LoadUnsafe(memory))
						AssertIsTheExpectedModule(module);
				}
				finally {
					Marshal.FreeHGlobal(memory);
				}
			}
		}

		// The first section is at its RVA in the file. The second one, with the native data, isn't: its file offset is in the last page
		// of the first section if the image is loaded, so it can always be read.
		static byte[] CreateImageWithTheSameDotNetPositions(int nativeDirectory) {
			using (var peReader = new PEReader(ImmutableArray.Create(Image))) {
				var headers = peReader.PEHeaders;
				var text = headers.SectionHeaders[0];
				Assert.True(headers.SectionHeaders.Length >= 2);
				Assert.True(text.PointerToRawData < text.VirtualAddress);
				int textSize = (text.SizeOfRawData + 0xFFF) / 0x1000 * 0x1000 + 0x200;
				int nativeOffset = text.VirtualAddress + textSize;
				int nativeRva = (nativeOffset + 0x3FFF) / 0x2000 * 0x2000;
				const int nativeSize = 0x200;

				var image = new byte[nativeOffset + nativeSize];
				Array.Copy(Image, 0, image, 0, headers.PEHeader!.SizeOfHeaders);
				Array.Copy(Image, text.PointerToRawData, image, text.VirtualAddress, text.SizeOfRawData);
				void Write(int offset, int value) => LittleEndian.GetBytes(value).CopyTo(image, offset);

				if (nativeDirectory == 2) {
					// One type: RT_VERSION
					image[nativeOffset + 14] = 1;
					Write(nativeOffset + 16, 16);
					Write(nativeOffset + 20, unchecked((int)0x80000018));
				}
				else {
					Write(nativeOffset, text.VirtualAddress);
					Write(nativeOffset + 4, 12);
				}

				image[headers.CoffHeaderStartOffset + 2] = 2;
				Write(headers.PEHeaderStartOffset + 56, nativeRva + 0x2000);
				int dataDirectories = headers.PEHeaderStartOffset + (headers.PEHeader.Magic == PEMagic.PE32Plus ? 112 : 96);
				Array.Clear(image, dataDirectories + 2 * 8, 8);
				Array.Clear(image, dataDirectories + 5 * 8, 8);
				Write(dataDirectories + nativeDirectory * 8, nativeRva);
				Write(dataDirectories + nativeDirectory * 8 + 4, 0x18);

				int sectionTable = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader;
				Write(sectionTable + 8, textSize);
				Write(sectionTable + 16, textSize);
				Write(sectionTable + 20, text.VirtualAddress);
				Write(sectionTable + 40 + 8, nativeSize);
				Write(sectionTable + 40 + 12, nativeRva);
				Write(sectionTable + 40 + 16, nativeSize);
				Write(sectionTable + 40 + 20, nativeOffset);
				return image;
			}
		}

		// Found by mutation testing: the PE headers are verified when the layout is found. This file doesn't start
		// with "MZ", so it's not an image with the file layout: the result is the default, the memory layout.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void TheLayoutOfAnImageWithAnInvalidPEHeaderIsTheMemoryLayout(bool canHaveHoles) {
			var image = (byte[])Image.Clone();
			image[0] = (byte)'Z';
			image[1] = (byte)'M';
			var memory = Marshal.AllocHGlobal(image.Length);
			try {
				Marshal.Copy(image, 0, memory, image.Length);
				Assert.Equal(ImageLayout.Memory, ModuleDefMD.GetImageLayout(memory, canHaveHoles));
			}
			finally {
				Marshal.FreeHGlobal(memory);
			}
		}

		// Calls the action with the address of the data. There's no readable memory after the data, and none in
		// [holeStart, holeEnd): reading it kills the process.
		static void WithGuardedMemory(byte[] data, int holeStart, int holeEnd, Action<IntPtr> action) {
			const int PROT_NONE = 0, PROT_READ_WRITE = 3, MAP_PRIVATE_ANONYMOUS = 0x22;
			int pageSize = Environment.SystemPageSize;
			int size = (data.Length + pageSize - 1) / pageSize * pageSize;
			var memory = mmap(IntPtr.Zero, new IntPtr(size + pageSize), PROT_READ_WRITE, MAP_PRIVATE_ANONYMOUS, -1, IntPtr.Zero);
			Assert.NotEqual(new IntPtr(-1), memory);
			try {
				Assert.Equal(0, mprotect(memory + size, new IntPtr(pageSize), PROT_NONE));
				// With a hole, the data starts at a page. Without a hole, it ends at the end of the last page.
				var address = holeStart == holeEnd ? memory + (size - data.Length) : memory;
				Marshal.Copy(data, 0, address, data.Length);
				if (holeStart != holeEnd)
					Assert.Equal(0, mprotect(memory + holeStart, new IntPtr(holeEnd - holeStart), PROT_NONE));
				action(address);
			}
			finally {
				munmap(memory, new IntPtr(size + pageSize));
			}
		}

		[DllImport("libc")]
		static extern IntPtr mmap(IntPtr addr, IntPtr length, int prot, int flags, int fd, IntPtr offset);
		[DllImport("libc")]
		static extern int mprotect(IntPtr addr, IntPtr length, int prot);
		[DllImport("libc")]
		static extern int munmap(IntPtr addr, IntPtr length);

		// Fixed in this commit: dnlib tried the memory layout first and read up to SizeOfImage bytes. An image with the file
		// layout is smaller, and the access violation killed the process.
		[Fact]
		public void AnAddressCanHaveAnImageWithTheFileLayout() {
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Linux), "Uses Linux system calls");
			WithGuardedMemory(Image, 0, 0, address => {
				using (var module = ModuleDefMD.LoadUnsafe(address))
					AssertIsTheExpectedModule(module);
			});
		}

		// The OS loader leaves pages without memory between the headers and the first section if the section alignment is bigger
		// than a page: the file offset of the metadata can be there.
		[Fact]
		public void AnImageWithTheMemoryLayoutCanHaveHoles() {
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && Environment.SystemPageSize == 0x1000, "Uses Linux system calls and 4 KB pages");
			using (var peImage = new PEImage(Image))
				Assert.Equal(0x2000U, (uint)peImage.ImageSectionHeaders[0].VirtualAddress);
			WithGuardedMemory(CreateMemoryLayout(Image), 0x1000, 0x2000, address => {
				using (var module = ModuleDefMD.LoadUnsafe(address))
					AssertIsTheExpectedModule(module);
			});
		}

		// Fixed in this commit: if a loaded image had invalid metadata, it was read again with the file layout. The file offset of
		// the .NET header can be in a page without memory.
		[Fact]
		public void AnInvalidImageWithTheMemoryLayoutIsNotReadWithTheFileLayout() {
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && Environment.SystemPageSize == 0x1000, "Uses Linux system calls and 4 KB pages");
			var image = MoveSectionData(ImageWithoutTablesStream, 0x1000);
			using (var peImage = new PEImage(image)) {
				Assert.Equal(0x2000U, (uint)peImage.ImageSectionHeaders[0].VirtualAddress);
				Assert.InRange((uint)peImage.ToFileOffset(peImage.ImageNTHeaders.OptionalHeader.DataDirectories[14].VirtualAddress), 0x1000U, 0x1FFFU);
			}
			WithGuardedMemory(CreateMemoryLayout(image), 0x1000, 0x2000, address =>
				Assert.Throws<BadImageFormatException>(() => ModuleDefMD.LoadUnsafe(address)));
		}

		// Mono ignores the size field of the .NET header
		[Fact]
		public void TheLayoutIsFoundIfTheSizeOfTheDotNetHeaderIsInvalid() {
			var image = (byte[])Image.Clone();
			using (var peImage = new PEImage(image))
				Array.Clear(image, (int)peImage.ToFileOffset(peImage.ImageNTHeaders.OptionalHeader.DataDirectories[14].VirtualAddress), 4);
			foreach (var (data, layout) in new[] { (image, ImageLayout.File), (CreateMemoryLayout(image), ImageLayout.Memory) }) {
				var memory = Marshal.AllocHGlobal(data.Length);
				try {
					Marshal.Copy(data, 0, memory, data.Length);
					Assert.Equal(layout, ModuleDefMD.GetImageLayout(memory, canHaveHoles: true));
					using (var module = ModuleDefMD.LoadUnsafe(memory, new ModuleCreationOptions { Runtime = CLRRuntimeReaderKind.Mono }))
						AssertIsTheExpectedModule(module);
				}
				finally {
					Marshal.FreeHGlobal(memory);
				}
			}
		}

		// Adds bytes before the data of the first section in the file
		static byte[] MoveSectionData(byte[] file, int gap) {
			using (var peReader = new PEReader(ImmutableArray.Create(file))) {
				var headers = peReader.PEHeaders;
				int first = headers.SectionHeaders[0].PointerToRawData;
				var image = new byte[file.Length + gap];
				Array.Copy(file, 0, image, 0, first);
				Array.Copy(file, first, image, first + gap, file.Length - first);
				int sectionTable = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader;
				for (int i = 0; i < headers.SectionHeaders.Length; i++) {
					if (headers.SectionHeaders[i].SizeOfRawData != 0)
						LittleEndian.GetBytes(headers.SectionHeaders[i].PointerToRawData + gap).CopyTo(image, sectionTable + i * 40 + 20);
				}
				return image;
			}
		}

		// The data of a section can be after SizeOfImage in the file
		[Fact]
		public void SectionDataOfAnImageWithTheFileLayoutCanBeAfterTheImageSize() {
			byte[] image;
			using (var peImage = new PEImage(Image))
				image = MoveSectionData(Image, (int)(peImage.ImageNTHeaders.OptionalHeader.SizeOfImage + 0xFFF) & ~0xFFF);
			var memory = Marshal.AllocHGlobal(image.Length);
			try {
				Marshal.Copy(image, 0, memory, image.Length);
				using (var module = ModuleDefMD.LoadUnsafe(memory, (ModuleCreationOptions?)null, ImageLayout.File))
					Assert.Equal(expected.GetTypes().Select(a => a.FullName), module.GetTypes().Select(a => a.FullName));
			}
			finally {
				Marshal.FreeHGlobal(memory);
			}
		}

		// The methods were renamed to LoadUnsafe(), the old ones call them
		[Fact]
		public void ObsoleteMethodsCallLoadUnsafe() {
			var memoryImage = CreateMemoryLayout(Image);
			var memory = Marshal.AllocHGlobal(memoryImage.Length);
			try {
				Marshal.Copy(memoryImage, 0, memory, memoryImage.Length);
				var context = new ModuleContext();
				var options = new ModuleCreationOptions(context);
				var runtimeModule = typeof(LoadPathTests).Module;
				string name = runtimeModule.ScopeName;
				void Check(ModuleDefMD module, string? expectedName, bool hasContext) {
					using (module) {
						if (expectedName is null)
							AssertIsTheExpectedModule(module);
						else
							Assert.Equal(expectedName, module.Name);
						Assert.Equal(hasContext, module.Context == context);
					}
				}
#pragma warning disable CS0618 // Type or member is obsolete
				Check(ModuleDefMD.Load(memory), null, false);
				Check(ModuleDefMD.Load(memory, context), null, true);
				Check(ModuleDefMD.Load(memory, options), null, true);
				Check(ModuleDefMD.Load(memory, context, ImageLayout.Memory), null, true);
				Check(ModuleDefMD.Load(memory, options, ImageLayout.Memory), null, true);
				Check((ModuleDefMD)AssemblyDef.Load(memory).ManifestModule!, null, false);
				Check((ModuleDefMD)AssemblyDef.Load(memory, context).ManifestModule!, null, true);
				Check((ModuleDefMD)AssemblyDef.Load(memory, options).ManifestModule!, null, true);
				Check(ModuleDefMD.Load(new PEImage(memory)), null, false);
				Check(ModuleDefMD.Load(new PEImage(memory, true)), null, false);
				Check(ModuleDefMD.Load(new PEImage(memory, ImageLayout.Memory, true)), null, false);
				Check(ModuleDefMD.Load(runtimeModule), name, false);
				Check(ModuleDefMD.Load(runtimeModule, context), name, true);
				Check(ModuleDefMD.Load(runtimeModule, options), name, true);
				Check(ModuleDefMD.Load(runtimeModule, context, ImageLayout.Memory), name, true);
				Check(ModuleDefMD.Load(runtimeModule, options, ImageLayout.Memory), name, true);
#pragma warning restore CS0618 // Type or member is obsolete
			}
			finally {
				Marshal.FreeHGlobal(memory);
			}
		}

		[Fact]
		public void PEImageOfAnAddress() {
			var memoryImage = CreateMemoryLayout(Image);
			foreach (var (image, layout) in new[] { (memoryImage, ImageLayout.Memory), (Image, ImageLayout.File) }) {
				var memory = Marshal.AllocHGlobal(image.Length);
				try {
					Marshal.Copy(image, 0, memory, image.Length);
					using (var module = ModuleDefMD.Load(PEImage.LoadUnsafe(memory, layout, verify: true)))
						AssertIsTheExpectedModule(module);
					if (layout == ImageLayout.Memory) {
						using (var module = ModuleDefMD.Load(PEImage.LoadUnsafe(memory)))
							AssertIsTheExpectedModule(module);
						using (var module = ModuleDefMD.Load(PEImage.LoadUnsafe(memory, verify: false)))
							AssertIsTheExpectedModule(module);
					}
				}
				finally {
					Marshal.FreeHGlobal(memory);
				}
			}
		}

		// Sets IMAGE_SCN_MEM_WRITE of the .rsrc section (the loader rejects a writable .text or .reloc section)
		static byte[] WithAWritableSection(byte[] image) {
			image = (byte[])image.Clone();
			using (var peReader = new PEReader(ImmutableArray.Create(image))) {
				var headers = peReader.PEHeaders;
				int index = headers.SectionHeaders.IndexOf(headers.SectionHeaders.First(a => a.Name == ".rsrc"));
				int sectionHeader = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader + index * 40;
				int characteristics = sectionHeader + 36;
				var value = LittleEndian.ToUInt32(image, characteristics) | 0x80000000;
				LittleEndian.GetBytes(value).CopyTo(image, characteristics);
			}
			return image;
		}

		// A module that the runtime loaded from a byte array. There's no file: the module is read from the runtime's
		// memory if the runtime has its address (Windows), else it can't be read. The runtime (CoreCLR) keeps an image
		// as it is in the byte array (file layout) unless it has a writable section: then it's loaded like a file is
		// (memory layout). Fixed in this commit: dnlib used the file layout for every module of a byte array.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ModuleThatTheRuntimeLoadedFromABytesArray(bool writableSection) {
			var name = "LoadedFromBytes" + (writableSection ? "Writable" : "");
			var image = CSharpCompiler.Compile("public class C { public static int M() => 42; }", new CSharpCompilerOptions { AssemblyName = name, Win32Resources = true }).Image;
			if (writableSection) {
				// CoreCLR on other OSes (and Mono) doesn't load such an image from a byte array
				Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "Only Windows loads an image with a writable section from a byte array");
				image = WithAWritableSection(image);
			}
			using (var fromBytes = ModuleDefMD.Load(image))
			using (var loaded = new LoadedAssembly(image)) {
				var runtimeModule = loaded.Assembly.ManifestModule;
				var handle = Marshal.GetHINSTANCE(runtimeModule);
				if (handle == IntPtr.Zero || handle == new IntPtr(-1)) {
					Assert.Throws<InvalidOperationException>(() => ModuleDefMD.LoadUnsafe(runtimeModule));
					return;
				}
				using (var fromRuntime = ModuleDefMD.LoadUnsafe(runtimeModule))
					ModuleComparer.AssertEqual(fromBytes, fromRuntime, new ModuleDumpOptions { MaxStack = true });
			}
		}

		// The resources of an image in memory are only read if the resources directory is in a section, like the
		// CLR checks it: outside the sections, there can be pages without memory (eg. between the headers and the first
		// section), and .NET can't catch an access violation. Fixed in this commit: dnlib read the resource (and
		// caught an access violation, which only .NET Framework can do).
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ResourcesOfAnImageInMemoryMustBeInASection(bool moveResourcesOutOfTheSections) {
			var data = new byte[] { 1, 2, 3, 4, 5 };
			var options = new CSharpCompilerOptions { AssemblyName = "WithAResource" };
			options.Resources.Add("Resource", data);
			var image = CreateMemoryLayout(CSharpCompiler.Compile("public class C { }", options).Image);
			if (moveResourcesOutOfTheSections) {
				using (var peReader = new PEReader(new MemoryStream(image), PEStreamOptions.IsLoadedImage)) {
					var headers = peReader.PEHeaders;
					var resources = headers.CorHeader!.ResourcesDirectory;
					// Between the headers and the first section: the memory exists here, but it's in no section
					int gap = headers.PEHeader!.SizeOfHeaders;
					Assert.True(gap + resources.Size <= headers.SectionHeaders[0].VirtualAddress);
					Array.Copy(image, resources.RelativeVirtualAddress, image, gap, resources.Size);
					// IMAGE_COR20_HEADER.Resources.VirtualAddress
					int corHeader = headers.CorHeaderStartOffset;
					LittleEndian.GetBytes(gap).CopyTo(image, corHeader + 24);
				}
			}
			var memory = Marshal.AllocHGlobal(image.Length);
			try {
				Marshal.Copy(image, 0, memory, image.Length);
				using (var module = ModuleDefMD.LoadUnsafe(memory, (ModuleContext?)null, ImageLayout.Memory)) {
					var resource = Assert.IsType<EmbeddedResource>(Assert.Single(module.Resources), exactMatch: false);
					Assert.Equal(moveResourcesOutOfTheSections ? new byte[0] : data, resource.CreateReader().ToArray());
				}
			}
			finally {
				Marshal.FreeHGlobal(memory);
			}
		}

		// Found by mutation testing: the resources start exactly where a section ends in memory, so they're in the
		// next section. The section with the resources is split into two sections for this test: the first one ends
		// where the resources start.
		[Fact]
		public void ResourcesOfAnImageInMemoryCanStartWhereAnotherSectionEnds() {
			var data = new byte[] { 1, 2, 3, 4, 5 };
			var options = new CSharpCompilerOptions { AssemblyName = "WithAResource" };
			options.Resources.Add("Resource", data);
			var image = CreateMemoryLayout(CSharpCompiler.Compile("public class C { }", options).Image);
			using (var peReader = new PEReader(new MemoryStream((byte[])image.Clone()), PEStreamOptions.IsLoadedImage)) {
				var headers = peReader.PEHeaders;
				// .text and .reloc, which isn't needed
				Assert.Equal(2, headers.SectionHeaders.Length);
				var text = headers.SectionHeaders[0];
				int resourcesRva = headers.CorHeader!.ResourcesDirectory.RelativeVirtualAddress;
				Assert.InRange(resourcesRva, text.VirtualAddress + 1, text.VirtualAddress + text.VirtualSize - 1);
				const int sectionHeaderSize = 40, virtualSizeOffset = 8, virtualAddressOffset = 12;
				int firstHeader = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader;
				int secondHeader = firstHeader + sectionHeaderSize;
				Array.Copy(image, firstHeader, image, secondHeader, sectionHeaderSize);
				int firstSize = resourcesRva - text.VirtualAddress;
				LittleEndian.GetBytes(firstSize).CopyTo(image, firstHeader + virtualSizeOffset);
				LittleEndian.GetBytes(text.VirtualSize - firstSize).CopyTo(image, secondHeader + virtualSizeOffset);
				LittleEndian.GetBytes(resourcesRva).CopyTo(image, secondHeader + virtualAddressOffset);
			}
			var memory = Marshal.AllocHGlobal(image.Length);
			try {
				Marshal.Copy(image, 0, memory, image.Length);
				using (var module = ModuleDefMD.LoadUnsafe(memory, (ModuleContext?)null, ImageLayout.Memory)) {
					var resource = Assert.IsType<EmbeddedResource>(Assert.Single(module.Resources), exactMatch: false);
					Assert.Equal(data, resource.CreateReader().ToArray());
				}
			}
			finally {
				Marshal.FreeHGlobal(memory);
			}
		}
	}
}
