// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.PE;
using dnlib.TestUtils;
using dnlib.TestUtils.Dumping;
using Microsoft.CodeAnalysis;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// <see cref="NativeModuleWriter"/> keeps the headers of the original file and only updates some of their values.
	/// </summary>
	public class NativeWriterHeaderTests {
		const string Source = "public static class Program { public static int Main() => 0; }";

		static byte[] Compile(Platform platform, OutputKind outputKind = OutputKind.ConsoleApplication) =>
			CSharpCompiler.Compile(Source, new CSharpCompilerOptions { OutputKind = outputKind, Platform = platform }).Image;

		sealed class WarningCounter : ILogger {
			public int Count { get; private set; }
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				Assert.Equal(LoggerEvent.Warning, loggerEvent);
				Count++;
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent > LoggerEvent.Warning;
		}

		static byte[] NativeWrite(ModuleDefMD module, bool optimizeImageSize, Action<NativeModuleWriterOptions>? initialize = null) {
			var options = new NativeModuleWriterOptions(module, optimizeImageSize);
			initialize?.Invoke(options);
			var stream = new MemoryStream();
			module.NativeWrite(stream, options);
			return stream.ToArray();
		}

		static T ReadHeaders<T>(byte[] image, Func<System.Reflection.PortableExecutable.PEHeaders, T> read) {
			using var peReader = new PEReader(ImmutableArray.Create(image));
			return read(peReader.PEHeaders);
		}

		static byte[] CreateMemoryLayout(byte[] fileImage) {
			var headers = ReadHeaders(fileImage, a => a);
			var memoryImage = new byte[headers.PEHeader!.SizeOfImage];
			Array.Copy(fileImage, memoryImage, headers.PEHeader.SizeOfHeaders);
			foreach (var section in headers.SectionHeaders)
				Array.Copy(fileImage, section.PointerToRawData, memoryImage, section.VirtualAddress, Math.Min(section.SizeOfRawData, section.VirtualSize));
			return memoryImage;
		}

		// Windows changes the 32-bit header of an AnyCPU file to a 64-bit header when a 64-bit process loads it, but the machine is
		// still I386. The written file had both, and Windows doesn't start it.
		[Theory, InlineData(false), InlineData(true)]
		public void AnyCpuModuleThatWasLoadedByA64BitProcessIsAnError(bool optimizeImageSize) {
			var memoryImage = CreateMemoryLayout(Compile(Platform.X64));
			LittleEndian.GetBytes((ushort)dnlib.PE.Machine.I386).CopyTo(memoryImage, ReadHeaders(Compile(Platform.X64), a => a.CoffHeaderStartOffset));

			using var module = ModuleDefMD.Load(new PEImage(memoryImage, ImageLayout.Memory, verify: true));
			var exception = Assert.Throws<ModuleWriterException>(() => NativeWrite(module, optimizeImageSize));
			Assert.Contains("Use Write()", exception.Message, StringComparison.Ordinal);

			// Write() creates new headers
			var stream = new MemoryStream();
			module.Write(stream);
			Assert.Equal(System.Reflection.PortableExecutable.PEMagic.PE32, ReadHeaders(stream.ToArray(), a => a.PEHeader!.Magic));

			// The header is right if it's written as an x64 file
			var written = NativeWrite(module, optimizeImageSize, options => options.PEHeadersOptions.Machine = dnlib.PE.Machine.AMD64);
			Assert.Equal(System.Reflection.PortableExecutable.Machine.Amd64, ReadHeaders(written, a => a.CoffHeader.Machine));
		}

		// Windows doesn't start a program that has the DLL flag. The flag was only updated by Write().
		[Theory]
		[InlineData(false, false)]
		[InlineData(false, true)]
		[InlineData(true, false)]
		[InlineData(true, true)]
		public void ANewModuleKindUpdatesTheDllFlag(bool toExe, bool setOption) {
			const System.Reflection.PortableExecutable.Characteristics dllFlag = System.Reflection.PortableExecutable.Characteristics.Dll;
			var image = Compile(Platform.AnyCpu, toExe ? OutputKind.DynamicallyLinkedLibrary : OutputKind.ConsoleApplication);
			var oldCharacteristics = ReadHeaders(image, a => a.CoffHeader.Characteristics);
			Assert.Equal(toExe, (oldCharacteristics & dllFlag) != 0);
			var newKind = toExe ? ModuleKind.Console : ModuleKind.Dll;

			byte[] written;
			using (var module = ModuleDefMD.Load(image)) {
				module.EntryPoint = toExe ? module.Find("Program", isReflectionName: true)!.FindMethod("Main") : null;
				if (!setOption)
					module.Kind = newKind;
				written = NativeWrite(module, optimizeImageSize: true, options => {
					if (setOption)
						options.ModuleKind = newKind;
				});
			}

			// Nothing else is changed
			Assert.Equal(oldCharacteristics ^ dllFlag, ReadHeaders(written, a => a.CoffHeader.Characteristics));
			using (var module = ModuleDefMD.Load(written))
				Assert.Equal(newKind, module.Kind);
			if (toExe)
				Assert.Equal(0, AssemblyRunner.RunEntryPoint(written));
		}

		// Some compilers don't set the DLL flag of a netmodule
		[Theory, InlineData(false), InlineData(true)]
		public void NetModuleKeepsItsDllFlag(bool hasFlag) {
			const System.Reflection.PortableExecutable.Characteristics dllFlag = System.Reflection.PortableExecutable.Characteristics.Dll;
			var image = Compile(Platform.AnyCpu, OutputKind.NetModule);
			var headers = ReadHeaders(image, a => a);
			LittleEndian.GetBytes((ushort)(hasFlag ? headers.CoffHeader.Characteristics | dllFlag : headers.CoffHeader.Characteristics & ~dllFlag)).CopyTo(image, headers.CoffHeaderStartOffset + 18);

			using var module = ModuleDefMD.Load(image);
			Assert.Equal(ModuleKind.NetModule, module.Kind);
			Assert.Equal(hasFlag, (ReadHeaders(NativeWrite(module, optimizeImageSize: true), a => a.CoffHeader.Characteristics) & dllFlag) != 0);

			// It gets the flag if it's changed to a DLL
			var written = NativeWrite(module, optimizeImageSize: true, options => options.ModuleKind = ModuleKind.Dll);
			Assert.NotEqual((System.Reflection.PortableExecutable.Characteristics)0, ReadHeaders(written, a => a.CoffHeader.Characteristics) & dllFlag);
		}

		[Theory]
		[InlineData(false, false)]
		[InlineData(false, true)]
		[InlineData(true, false)]
		[InlineData(true, true)]
		public void RemovedWin32ResourcesAreNotKept(bool keepWin32Resources, bool optimizeImageSize) {
			byte[] image;
			using (var module = ModuleDefMD.Load(Compile(Platform.AnyCpu))) {
				var root = new dnlib.W32Resources.ResourceDirectoryUser(new dnlib.W32Resources.ResourceName(0));
				var type = new dnlib.W32Resources.ResourceDirectoryUser(new dnlib.W32Resources.ResourceName(10));
				var name = new dnlib.W32Resources.ResourceDirectoryUser(new dnlib.W32Resources.ResourceName(1));
				var data = dnlib.IO.ByteArrayDataReaderFactory.Create([1, 2, 3], filename: null);
				name.Data.Add(new dnlib.W32Resources.ResourceData(new dnlib.W32Resources.ResourceName(0), data, 0, 3));
				type.Directories.Add(name);
				root.Directories.Add(type);
				module.Win32Resources = new dnlib.W32Resources.Win32ResourcesUser { Root = root };
				var stream = new MemoryStream();
				module.Write(stream);
				image = stream.ToArray();
			}
			Assert.NotEqual(0, ReadHeaders(image, a => a.PEHeader!.ResourceTableDirectory.Size));

			byte[] written;
			using (var module = ModuleDefMD.Load(image)) {
				Assert.NotNull(module.Win32Resources);
				module.Win32Resources = null;
				written = NativeWrite(module, optimizeImageSize, options => options.KeepWin32Resources = keepWin32Resources);
			}

			using (var module = ModuleDefMD.Load(written))
				Assert.Equal(keepWin32Resources, module.Win32Resources is not null);
		}

		// The file had a 32-bit header and the machine of a 64-bit file or vice versa, no runtime loads it. Now it keeps its machine.
		[Theory]
		[InlineData(Platform.AnyCpu, dnlib.PE.Machine.AMD64, false)]
		[InlineData(Platform.X64, dnlib.PE.Machine.I386, false)]
		[InlineData(Platform.AnyCpu, dnlib.PE.Machine.ARMNT, true)]
		[InlineData(Platform.X64, dnlib.PE.Machine.ARM64, true)]
		public void MachineThatNeedsAnotherHeaderIsAWarning(Platform platform, dnlib.PE.Machine machine, bool isValid) {
			using var module = ModuleDefMD.Load(Compile(platform));
			var originalMachine = module.Machine;
			module.Machine = machine;
			var warnings = new WarningCounter();
			var written = NativeWrite(module, optimizeImageSize: true, options => options.Logger = warnings);

			Assert.Equal(isValid ? 0 : 1, warnings.Count);
			Assert.Equal((System.Reflection.PortableExecutable.Machine)(isValid ? machine : originalMachine), ReadHeaders(written, a => a.CoffHeader.Machine));
			if (!isValid && platform == Platform.AnyCpu)
				Assert.Equal(0, AssemblyRunner.RunEntryPoint(written));
		}

		// The version was 0.0, and .NET Framework doesn't load the file
		[Theory, InlineData(false), InlineData(true)]
		public void RuntimeVersionOfTheOriginalHeaderIsUsedIfTheOptionsHaveNone(bool noOptions) {
			using var module = ModuleDefMD.Load(Compile(Platform.AnyCpu));
			var written = NativeWrite(module, optimizeImageSize: true, options => {
				if (noOptions)
					options.Cor20HeaderOptions = null;
				else
					options.Cor20HeaderOptions.MajorRuntimeVersion = options.Cor20HeaderOptions.MinorRuntimeVersion = null;
			});

			Assert.Equal((2, 5), ReadHeaders(written, a => ((int)a.CorHeader!.MajorRuntimeVersion, (int)a.CorHeader.MinorRuntimeVersion)));
			Assert.Equal(0, AssemblyRunner.RunEntryPoint(written));
		}

		// The C++ linker creates such an entry if /CETCOMPAT is used. Windows doesn't enable shadow stacks without it.
		[Theory]
		[InlineData(false, false)]
		[InlineData(false, true)]
		[InlineData(true, false)]
		[InlineData(true, true)]
		public void ExtraDllCharacteristicsAreKept(bool deterministic, bool optimizeImageSize) {
			byte[] image;
			using (var module = ModuleDefMD.Load(Compile(Platform.X64))) {
				var options = new ModuleWriterOptions(module) { PdbOptions = PdbWriterOptions.Deterministic };
				options.WriterEvent += (sender, e) => {
					if (e.Event == ModuleWriterEvent.EndWritePdb) {
						e.Writer.DebugDirectory!.Add([1, 2, 3, 4], ImageDebugType.VcFeature, 0, 0, 0);
						e.Writer.DebugDirectory!.Add([0x41, 0, 0, 0], (ImageDebugType)20, 0, 0, 0x12345678);
					}
				};
				var stream = new MemoryStream();
				module.Write(stream, options);
				image = stream.ToArray();
			}

			for (int i = 0; i < 2; i++) {
				using var module = ModuleDefMD.Load(image);
				image = NativeWrite(module, optimizeImageSize, options => options.PdbOptions = deterministic ? PdbWriterOptions.Deterministic : PdbWriterOptions.None);

				using var peReader = new PEReader(ImmutableArray.Create(image));
				var entries = peReader.ReadDebugDirectory();
				Assert.Equal(deterministic ? new[] { 16, 20 } : [20], entries.Select(a => (int)a.Type));
				var entry = entries[entries.Length - 1];
				Assert.Equal(0x12345678U, entry.Stamp);
				Assert.Equal(new byte[] { 0x41, 0, 0, 0 }, image.Skip(entry.DataPointer).Take(entry.DataSize));
				Assert.Equal(new byte[] { 0x41, 0, 0, 0 }, peReader.GetSectionData(entry.DataRelativeVirtualAddress).GetContent(0, 4));
			}
		}

		// Tools compare it with the .mvid section of another file to know if a reference assembly was changed
		[Theory, InlineData(false), InlineData(true)]
		public void MvidSectionHasTheNewMvid(bool optimizeImageSize) {
			byte[] image;
			using (var module = ModuleDefMD.Load(Compile(Platform.AnyCpu))) {
				var stream = new MemoryStream();
				module.Write(stream, new ModuleWriterOptions(module) { AddMvidSection = true });
				image = stream.ToArray();
			}
			var mvid = new Guid("11223344-5566-7788-99AA-BBCCDDEEFF00");

			byte[] written;
			using (var module = ModuleDefMD.Load(image)) {
				module.Mvid = mvid;
				written = NativeWrite(module, optimizeImageSize);
			}

			var section = ReadHeaders(written, a => a.SectionHeaders).Single(a => a.Name == ".mvid");
			Assert.Equal(mvid.ToByteArray(), written.Skip(section.PointerToRawData).Take(16));
			using (var module = ModuleDefMD.Load(written))
				Assert.Equal(mvid, module.Mvid);
		}

		// Old linkers and bind.exe write the directory after the section headers. The new section headers are written there.
		[Theory, InlineData(false), InlineData(true)]
		public void BoundImportDirectoryIsRemovedIfItIsOverwritten(bool optimizeImageSize) {
			var image = Compile(Platform.AnyCpu);
			var headers = ReadHeaders(image, a => a);
			int offset = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader + headers.SectionHeaders.Length * 40;
			var data = Enumerable.Range(1, 32).Select(a => (byte)a).ToArray();
			Assert.True(offset + data.Length <= headers.PEHeader!.SizeOfHeaders);
			data.CopyTo(image, offset);
			int directoryOffset = headers.PEHeaderStartOffset + 0x60 + 11 * 8;
			LittleEndian.GetBytes(offset).CopyTo(image, directoryOffset);
			LittleEndian.GetBytes(data.Length).CopyTo(image, directoryOffset + 4);

			byte[] written;
			using (var module = ModuleDefMD.Load(image))
				written = NativeWrite(module, optimizeImageSize);

			var directory = ReadHeaders(written, a => a.PEHeader!.BoundImportTableDirectory);
			if (ReadHeaders(written, a => a.SectionHeaders.Length) > headers.SectionHeaders.Length) {
				Assert.False(optimizeImageSize);
				Assert.Equal((0, 0), (directory.RelativeVirtualAddress, directory.Size));
			}
			else {
				Assert.True(optimizeImageSize);
				Assert.Equal((offset, data.Length), (directory.RelativeVirtualAddress, directory.Size));
				Assert.Equal(data, written.Skip(offset).Take(data.Length));
			}
		}

		// All addresses in the file are absolute: they're only right if the file is loaded at its image base. Windows updates them
		// if it's loaded somewhere else.
		[Theory]
		[InlineData(0x20000000UL, false)]
		[InlineData(0x20000000UL, true)]
		[InlineData(0x00010000UL, true)]
		// It doesn't fit in the header, the old one is kept
		[InlineData(0x100000000UL, true)]
		public void ANewImageBaseUpdatesAllAddresses(ulong imageBase, bool optimizeImageSize) {
			var image = IlAssembler.Assemble(@"
.assembly extern mscorlib { }
.assembly Addresses { }
.module Addresses.dll
.corflags 0x00000002
.data VAL = int32(42)
.data PTR = &(VAL)
.class public abstract sealed C extends [mscorlib]System.Object {
	.field public static int32 V at VAL
	.field public static int32 P at PTR
}").Image;
			uint originalImageBase = (uint)ReadHeaders(image, a => a.PEHeader!.ImageBase);
			Assert.NotEqual(imageBase, originalImageBase);
			static (uint, uint) GetAddresses(ModuleDefMD module) {
				var type = module.Find("C", isReflectionName: true)!;
				return ((uint)type.FindField("V")!.RVA, LittleEndian.ToUInt32(type.FindField("P")!.InitialValue!, 0));
			}

			byte[] written;
			uint rva;
			using (var module = ModuleDefMD.Load(image)) {
				(rva, uint address) = GetAddresses(module);
				Assert.Equal(originalImageBase + rva, address);
				written = NativeWrite(module, optimizeImageSize, options => options.PEHeadersOptions.ImageBase = imageBase);

				// The writer reads the addresses in the new file, which this stream can't do
				using var directory = new TempDirectory();
				var fileName = Path.Combine(directory.Path, "Addresses.dll");
				using (var writeOnly = new FileStream(fileName, FileMode.Create, FileAccess.Write)) {
					var options = new NativeModuleWriterOptions(module, optimizeImageSize);
					options.PEHeadersOptions.ImageBase = imageBase;
					module.NativeWrite(writeOnly, options);
				}
				Assert.Equal(written, File.ReadAllBytes(fileName));
			}

			uint expectedImageBase = imageBase > uint.MaxValue ? originalImageBase : (uint)imageBase;
			Assert.Equal(expectedImageBase, ReadHeaders(written, a => a.PEHeader!.ImageBase));
			using (var module = ModuleDefMD.Load(written))
				Assert.Equal((rva, expectedImageBase + rva), GetAddresses(module));
		}

		[Theory]
		[InlineData(Platform.X86, false, true)]
		[InlineData(Platform.X86, true, false)]
		// It has no native code
		[InlineData(Platform.X64, true, true)]
		public void TheImageBaseIsKeptIfTheAddressesAreNotKnown(Platform platform, bool removeRelocations, bool isValid) {
			var image = Compile(platform);
			if (removeRelocations) {
				var headers = ReadHeaders(image, a => a);
				Array.Clear(image, headers.PEHeaderStartOffset + (platform == Platform.X64 ? 0x70 : 0x60) + 5 * 8, 8);
			}
			using var module = ModuleDefMD.Load(image);
			var warnings = new WarningCounter();
			var written = NativeWrite(module, optimizeImageSize: true, options => {
				options.PEHeadersOptions.ImageBase = 0x20000000;
				options.Logger = warnings;
			});

			Assert.Equal(isValid ? 0 : 1, warnings.Count);
			Assert.Equal(isValid ? 0x20000000UL : ReadHeaders(image, a => a.PEHeader!.ImageBase), ReadHeaders(written, a => a.PEHeader!.ImageBase));
		}

		[Theory]
		[InlineData(null, null, 0)]
		[InlineData(0x2000U, 0x200U, 0)]
		[InlineData(0x1000U, null, 1)]
		[InlineData(null, 0x1000U, 1)]
		public void OtherAlignmentsAreAWarning(uint? sectionAlignment, uint? fileAlignment, int expectedWarnings) {
			using var module = ModuleDefMD.Load(Compile(Platform.AnyCpu));
			var warnings = new WarningCounter();
			var written = NativeWrite(module, optimizeImageSize: true, options => {
				options.PEHeadersOptions.SectionAlignment = sectionAlignment;
				options.PEHeadersOptions.FileAlignment = fileAlignment;
				options.Logger = warnings;
			});

			Assert.Equal((0x2000, 0x200), ReadHeaders(written, a => (a.PEHeader!.SectionAlignment, a.PEHeader.FileAlignment)));
			Assert.Equal(expectedWarnings, warnings.Count);
		}
	}
}
