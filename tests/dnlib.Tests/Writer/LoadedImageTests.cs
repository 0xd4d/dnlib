// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Writer;
using dnlib.PE;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// Windows only maps the pages of a module that have data of a section. If an address in the headers of a loaded module is wrong, it can
	/// be in the memory between two sections: reading it terminates the process. The tests have valid data there, and it must not be used.
	/// </summary>
	public class LoadedImageTests {
		sealed class LogCollector : ILogger {
			public readonly List<string> Messages = [];
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) =>
				Messages.Add(string.Format(CultureInfo.InvariantCulture, format, args));
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent > LoggerEvent.Warning;
		}

		const int gapSize = 0x1000;

		// Loads the image like Windows. Returns the RVA of memory after the first section that isn't mapped.
		static byte[] LoadImage(byte[] fileImage, out int gapRva) {
			using var peReader = new PEReader(ImmutableArray.Create(fileImage));
			var headers = peReader.PEHeaders;
			var memoryImage = new byte[headers.PEHeader!.SizeOfImage];
			Array.Copy(fileImage, memoryImage, headers.PEHeader.SizeOfHeaders);
			foreach (var section in headers.SectionHeaders)
				Array.Copy(fileImage, section.PointerToRawData, memoryImage, section.VirtualAddress, Math.Min(section.SizeOfRawData, section.VirtualSize));
			var first = headers.SectionHeaders[0];
			gapRva = (first.VirtualAddress + first.VirtualSize + 0xFFF) & ~0xFFF;
			Assert.True(gapRva + gapSize <= headers.SectionHeaders[1].VirtualAddress);
			return memoryImage;
		}

		static int GetDataDirectoryOffset(byte[] image, int index) {
			int optionalHeader = LittleEndian.ToInt32(image, 0x3C) + 24;
			return optionalHeader + (LittleEndian.ToUInt16(image, optionalHeader) == (ushort)PEMagic.PE32 ? 0x60 : 0x70) + index * 8;
		}

		// Moves the data of a data directory to memory that isn't mapped
		static void MoveDirectory(byte[] memoryImage, int index, int gapRva) {
			int offset = GetDataDirectoryOffset(memoryImage, index);
			int rva = LittleEndian.ToInt32(memoryImage, offset), size = LittleEndian.ToInt32(memoryImage, offset + 4);
			Assert.InRange(size, 1, gapSize);
			Array.Copy(memoryImage, rva, memoryImage, gapRva, size);
			LittleEndian.GetBytes(gapRva).CopyTo(memoryImage, offset);
		}

		// Moves the data of a debug directory entry to memory that isn't mapped
		static void MoveDebugData(byte[] memoryImage, int type, int gapRva) {
			int offset = GetDataDirectoryOffset(memoryImage, 6);
			int rva = LittleEndian.ToInt32(memoryImage, offset), size = LittleEndian.ToInt32(memoryImage, offset + 4);
			int entry = Enumerable.Range(0, size / 28).Select(a => rva + a * 28).Single(a => LittleEndian.ToInt32(memoryImage, a + 12) == type);
			Array.Copy(memoryImage, LittleEndian.ToInt32(memoryImage, entry + 20), memoryImage, gapRva, LittleEndian.ToInt32(memoryImage, entry + 16));
			LittleEndian.GetBytes(gapRva).CopyTo(memoryImage, entry + 20);
		}

		// The image is the memory of this process or a dump of the memory. All of a dump can be read.
		static unsafe void UseModule(byte[] memoryImage, bool isDump, Action<ModuleDefMD> action) {
			fixed (byte* p = memoryImage) {
				using var module = ModuleDefMD.Load(isDump ? new PEImage(memoryImage, ImageLayout.Memory, verify: true) :
					new PEImage((IntPtr)p, (uint)memoryImage.Length, ImageLayout.Memory, verify: true));
				action(module);
			}
		}

		// The debug directory has entry 20, and a PDB checksum that isn't the default one
		static byte[] CreateImageWithDebugDirectory() {
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class C { }").Image);
			module.CreatePdbState(PdbFileKind.PortablePDB);
			var options = new ModuleWriterOptions(module) {
				WritePdb = true,
				PdbStream = new MemoryStream(),
				PdbFileName = "C.pdb",
				PdbOptions = PdbWriterOptions.PdbChecksum,
				PdbChecksumAlgorithm = ChecksumAlgorithm.SHA384,
			};
			options.WriterEvent += (sender, e) => {
				if (e.Event == ModuleWriterEvent.EndWritePdb)
					e.Writer.DebugDirectory!.Add([0x41, 0, 0, 0], (ImageDebugType)20, 0, 0, 0);
			};
			var stream = new MemoryStream();
			module.Write(stream, options);
			return stream.ToArray();
		}

		[Theory, InlineData(false), InlineData(true)]
		public void DebugDirectoryThatIsNotMapped(bool isDump) {
			var memoryImage = LoadImage(CreateImageWithDebugDirectory(), out int gapRva);
			MoveDirectory(memoryImage, 6, gapRva);

			UseModule(memoryImage, isDump, module => Assert.Equal(isDump ? 3 : 0, module.Metadata.PEImage.ImageDebugDirectories.Count));
		}

		[Theory, InlineData(false), InlineData(true)]
		public void PdbChecksumThatIsNotMapped(bool isDump) {
			var memoryImage = LoadImage(CreateImageWithDebugDirectory(), out int gapRva);
			UseModule(memoryImage, isDump, module => Assert.Equal(ChecksumAlgorithm.SHA384, new ModuleWriterOptions(module).PdbChecksumAlgorithm));
			MoveDebugData(memoryImage, (int)ImageDebugType.PdbChecksum, gapRva);

			UseModule(memoryImage, isDump, module => Assert.Equal(isDump ? ChecksumAlgorithm.SHA384 : ChecksumAlgorithm.SHA256, new ModuleWriterOptions(module).PdbChecksumAlgorithm));
		}

		// Reads the PDB's file name
		[Theory, InlineData(false), InlineData(true)]
		public void CodeViewDataThatIsNotMapped(bool isDump) {
			var memoryImage = LoadImage(CreateImageWithDebugDirectory(), out int gapRva);
			MoveDebugData(memoryImage, (int)ImageDebugType.CodeView, gapRva);

			UseModule(memoryImage, isDump, module => Assert.Equal(isDump, new PdbReaderContext(module.Metadata.PEImage, 0).TryGetCodeViewData(out _, out _)));
		}

		static byte[] CreateImageWithAddresses() => IlAssembler.Assemble(@"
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

		// Write() looks for addresses in the data of the fields
		[Theory, InlineData(false), InlineData(true)]
		public void RelocationsThatAreNotMappedAreNotUsedByModuleWriter(bool isDump) {
			var memoryImage = LoadImage(CreateImageWithAddresses(), out int gapRva);
			MoveDirectory(memoryImage, 5, gapRva);

			var logger = new LogCollector();
			UseModule(memoryImage, isDump, module => module.Write(new MemoryStream(), new ModuleWriterOptions(module) { Logger = logger }));
			Assert.Equal(isDump, logger.Messages.Any(a => a.Contains("has the address of other data", StringComparison.Ordinal)));
		}

		[Theory, InlineData(false), InlineData(true)]
		public void ExtraDllCharacteristicsThatAreNotMapped(bool isDump) {
			var memoryImage = LoadImage(CreateImageWithDebugDirectory(), out int gapRva);
			MoveDebugData(memoryImage, 20, gapRva);

			UseModule(memoryImage, isDump, module => {
				var stream = new MemoryStream();
				module.NativeWrite(stream);
				using var peReader = new PEReader(ImmutableArray.Create(stream.ToArray()));
				Assert.Equal(isDump ? 1 : 0, peReader.ReadDebugDirectory().Count(a => (int)a.Type == 20));
			});
		}

		[Theory, InlineData(false), InlineData(true)]
		public void RelocationsThatAreNotMappedAreNotUsedByNativeModuleWriter(bool isDump) {
			var memoryImage = LoadImage(CreateImageWithAddresses(), out int gapRva);
			MoveDirectory(memoryImage, 5, gapRva);

			var logger = new LogCollector();
			UseModule(memoryImage, isDump, module => {
				ulong oldImageBase = module.Metadata.PEImage.ImageNTHeaders.OptionalHeader.ImageBase;
				var options = new NativeModuleWriterOptions(module, optimizeImageSize: true) { Logger = logger };
				options.PEHeadersOptions.ImageBase = 0x20000000;
				var stream = new MemoryStream();
				module.NativeWrite(stream, options);
				using var peReader = new PEReader(ImmutableArray.Create(stream.ToArray()));
				Assert.Equal(isDump ? 0x20000000 : oldImageBase, peReader.PEHeaders.PEHeader!.ImageBase);
			});
			Assert.Equal(isDump ? 0 : 1, logger.Messages.Count);
		}
	}
}
