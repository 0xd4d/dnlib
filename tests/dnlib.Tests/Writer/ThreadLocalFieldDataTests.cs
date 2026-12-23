// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.PE;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// Data of fields that's in the TLS directory of the file (<c>.data tls</c> in IL code): each thread has its own copy.
	/// Fixed in this commit: <see cref="ModuleWriter"/> wrote it as normal data, so all threads used the same field.
	/// </summary>
	public class ThreadLocalFieldDataTests {
		// Exit code 57: each thread has its own X. 77: both threads use the same X.
		const string Source = @"
.assembly extern mscorlib { .publickeytoken = (B7 7A 5C 56 19 34 E0 89) .ver 4:0:0:0 }
.assembly Tls { }
.module Tls.exe
.data tls D1 = int32(5)
.data tls D2 = int64(0x1122334455667788)
.data D3 = int32(9)
.class public C {
	.field public static int32 X at D1
	.field public static int64 Y at D2
	.field public static int32 Normal at D3
	.field public static int32 Seen
	.method public static void T() cil managed { ldsfld int32 C::X stsfld int32 C::Seen ret }
	.method public static int32 Main() cil managed {
		.entrypoint
		.maxstack 4
		.locals init (class [mscorlib]System.Threading.Thread t)
		ldc.i4.7
		stsfld int32 C::X
		ldnull
		ldftn void C::T()
		newobj instance void [mscorlib]System.Threading.ThreadStart::.ctor(object, native int)
		newobj instance void [mscorlib]System.Threading.Thread::.ctor(class [mscorlib]System.Threading.ThreadStart)
		stloc.0
		ldloc.0
		callvirt instance void [mscorlib]System.Threading.Thread::Start()
		ldloc.0
		callvirt instance void [mscorlib]System.Threading.Thread::Join()
		ldsfld int64 C::Y
		ldc.i8 0x1122334455667788
		bne.un.s FAIL
		ldsfld int32 C::Seen
		ldc.i4.s 10
		mul
		ldsfld int32 C::X
		add
		ret
	FAIL:
		ldc.i4.1
		ret
	}
}
";

		static byte[] Assemble(bool is64bit) {
			// 0 = not IL-only
			var options = new IlAssemblerOptions { Dll = false };
			options.ExtraArguments.Add("-FLAGS=0");
			if (is64bit) {
				options.ExtraArguments.Add("-PE64");
				options.ExtraArguments.Add("-X64");
			}
			return IlAssembler.Assemble(Source, options).Image;
		}

		sealed class ErrorCollector : ILogger {
			public readonly List<string> Errors = new List<string>();
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) => Errors.Add(string.Format(CultureInfo.InvariantCulture, format, args));
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent != LoggerEvent.Error;
		}

		static FieldDef GetField(ModuleDef module, string name) => module.Find("C", isReflectionName: true)!.FindField(name)!;

		// The start and end RVA of the thread-local data
		static (uint Start, uint End) GetThreadLocalRange(ModuleDefMD module) {
			var image = module.Metadata.PEImage;
			var header = image.ImageNTHeaders.OptionalHeader;
			var directory = header.DataDirectories[9];
			if (directory.VirtualAddress == 0)
				return default;
			bool is64bit = header is ImageOptionalHeader64;
			Assert.Equal(is64bit ? 40U : 24, directory.Size);
			var reader = image.CreateReader(directory.VirtualAddress, directory.Size);
			uint ReadRva() => checked((uint)((is64bit ? reader.ReadUInt64() : reader.ReadUInt32()) - header.ImageBase));
			var range = (Start: ReadRva(), End: ReadRva());
			uint index = ReadRva();
			// The OS writes the index
			var section = image.ImageSectionHeaders.Single(a => index >= (uint)a.VirtualAddress && index < (uint)a.VirtualAddress + a.VirtualSize);
			Assert.NotEqual(0U, section.Characteristics & 0x80000000);
			// The addresses have relocations
			var relocs = GetRelocations(module);
			for (uint i = 0; i < 3; i++)
				Assert.Contains((uint)directory.VirtualAddress + i * (is64bit ? 8U : 4), relocs);
			return range;
		}

		static HashSet<uint> GetRelocations(ModuleDefMD module) {
			var image = module.Metadata.PEImage;
			var directory = image.ImageNTHeaders.OptionalHeader.DataDirectories[5];
			var reader = image.CreateReader(directory.VirtualAddress, directory.Size);
			var result = new HashSet<uint>();
			while (reader.BytesLeft >= 8) {
				uint page = reader.ReadUInt32();
				uint size = reader.ReadUInt32();
				for (uint i = 8; i < size; i += 2) {
					ushort value = reader.ReadUInt16();
					if (value >> 12 != 0)
						result.Add(page + (value & 0xFFFU));
				}
			}
			return result;
		}

		static void AssertIsThreadLocal(ModuleDefMD module, string name, bool expected) {
			var range = GetThreadLocalRange(module);
			uint rva = (uint)GetField(module, name).RVA;
			Assert.Equal(expected, rva >= range.Start && rva < range.End);
		}

		static byte[] Write(ModuleDefMD module, MetadataFlags flags = 0, ILogger? logger = null) {
			var options = new ModuleWriterOptions(module);
			options.MetadataOptions.Flags |= flags;
			if (logger is not null)
				options.Logger = logger;
			var stream = new MemoryStream();
			module.Write(stream, options);
			return stream.ToArray();
		}

		[Theory]
		[InlineData(false, (MetadataFlags)0)]
		[InlineData(true, (MetadataFlags)0)]
		[InlineData(false, MetadataFlags.PreserveAll)]
		[InlineData(true, MetadataFlags.PreserveAll)]
		public void ThreadLocalDataIsStillThreadLocal(bool is64bit, MetadataFlags flags) {
			byte[] written;
			using (var module = ModuleDefMD.Load(Assemble(is64bit))) {
				Assert.False(module.IsILOnly);
				AssertIsThreadLocal(module, "X", true);
				AssertIsThreadLocal(module, "Normal", false);
				GetField(module, "Y").InitialValue = new byte[] { 0x88, 0x77, 0x66, 0x55, 0x44, 0x33, 0x22, 0x11 };
				written = Write(module, flags);
			}
			// The file that was written can be written again
			for (int i = 0; i < 2; i++) {
				using (var module = ModuleDefMD.Load(written)) {
					Assert.False(module.IsILOnly);
					AssertIsThreadLocal(module, "X", true);
					AssertIsThreadLocal(module, "Y", true);
					AssertIsThreadLocal(module, "Normal", false);
					Assert.Equal(new byte[] { 5, 0, 0, 0 }, GetField(module, "X").InitialValue);
					Assert.Equal(new byte[] { 0x88, 0x77, 0x66, 0x55, 0x44, 0x33, 0x22, 0x11 }, GetField(module, "Y").InitialValue);
					Assert.Equal(new byte[] { 9, 0, 0, 0 }, GetField(module, "Normal").InitialValue);
					// Windows needs it to start the runtime
					Assert.NotEqual(0U, (uint)module.Metadata.PEImage.ImageNTHeaders.OptionalHeader.AddressOfEntryPoint);
					written = Write(module, flags);
				}
			}
		}

#if NETFRAMEWORK
		// Runs the original and the written file
		[Theory]
		[InlineData(false, false)]
		[InlineData(true, false)]
		[InlineData(false, true)]
		[InlineData(true, true)]
		public void EachThreadHasItsOwnData(bool is64bit, bool preserveAll) {
			Assert.SkipUnless(System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows) && !TestRuntime.IsMono,
				"Only .NET Framework on Windows supports thread-local data of fields");
			Assert.SkipUnless(!is64bit || Environment.Is64BitOperatingSystem, "It's a 64-bit file");
			var image = Assemble(is64bit);
			byte[] written;
			using (var module = ModuleDefMD.Load(image))
				written = Write(module, preserveAll ? MetadataFlags.PreserveAll : 0);
			foreach (var data in new[] { image, written }) {
				var directory = Path.Combine(Path.GetTempPath(), "dnlib-" + Guid.NewGuid().ToString("N"));
				Directory.CreateDirectory(directory);
				try {
					var file = Path.Combine(directory, "Tls.exe");
					File.WriteAllBytes(file, data);
					using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true })) {
						Assert.True(process.WaitForExit(60000));
						Assert.Equal(57, process.ExitCode);
					}
				}
				finally {
					Directory.Delete(directory, recursive: true);
				}
			}
		}
#endif

		// The image base is the original file's, it can be invalid. The addresses wrap around.
		// Fixed in this commit: an overflow in a checked build, and the data in the new file wasn't thread-local
		[Theory]
		[InlineData(false, 0xFFFFE000)]
		[InlineData(true, 0xFFFFFFFFFFFFE000)]
		public void ImageBaseCanBeTooHigh(bool is64bit, ulong imageBase) {
			byte[] written;
			using (var module = ModuleDefMD.Load(Assemble(is64bit))) {
				var options = new ModuleWriterOptions(module);
				options.PEHeadersOptions.ImageBase = imageBase;
				var stream = new MemoryStream();
				module.Write(stream, options);
				written = stream.ToArray();
			}
			using (var module = ModuleDefMD.Load(written)) {
				Assert.Equal(imageBase, module.Metadata.PEImage.ImageNTHeaders.OptionalHeader.ImageBase);
				Assert.True(((FieldDefMD)GetField(module, "X")).IsOrigDataThreadLocal);
				Assert.True(((FieldDefMD)GetField(module, "Y")).IsOrigDataThreadLocal);
				Assert.False(((FieldDefMD)GetField(module, "Normal")).IsOrigDataThreadLocal);
			}
		}

		// The CLR ignores the TLS directory of an IL-only file and Windows doesn't load the file
		[Fact]
		public void ThreadLocalDataInAnILOnlyFileIsAnError() {
			var logger = new ErrorCollector();
			byte[] written;
			using (var module = ModuleDefMD.Load(Assemble(is64bit: false))) {
				module.IsILOnly = true;
				written = Write(module, logger: logger);
			}
			Assert.Equal(2, logger.Errors.Count);
			Assert.All(logger.Errors, a => Assert.Contains("An IL-only file can't have thread-local data", a, StringComparison.Ordinal));
			using (var module = ModuleDefMD.Load(written)) {
				Assert.Equal(default, GetThreadLocalRange(module));
				Assert.Equal(new byte[] { 5, 0, 0, 0 }, GetField(module, "X").InitialValue);
			}
		}

		// The TLS directory of an IL-only file isn't used
		[Fact]
		public void DataInTheTlsDirectoryOfAnILOnlyFileIsNormalData() {
			var image = Assemble(is64bit: false);
			using (var module = ModuleDefMD.Load(image))
				image[(int)module.Metadata.PEImage.ToFileOffset(module.Metadata.PEImage.ImageNTHeaders.OptionalHeader.DataDirectories[14].VirtualAddress) + 16] |= 1;
			using (var module = ModuleDefMD.Load(image)) {
				Assert.True(module.IsILOnly);
				using (var written = ModuleDefMD.Load(Write(module)))
					Assert.Equal(default, GetThreadLocalRange(written));
			}
		}

		// The native writer keeps the data where it is, but it can't add thread-local data
		[Fact]
		public void NativeWriterKeepsThreadLocalDataButCanNotAddIt() {
			using (var module = ModuleDefMD.Load(Assemble(is64bit: false)))
			using (var other = ModuleDefMD.Load(Assemble(is64bit: false))) {
				var logger = new ErrorCollector();
				byte[] NativeWrite() {
					var stream = new MemoryStream();
					module.NativeWrite(stream, new NativeModuleWriterOptions(module, optimizeImageSize: true) { Logger = logger });
					return stream.ToArray();
				}

				using (var written = ModuleDefMD.Load(NativeWrite()))
					AssertIsThreadLocal(written, "X", true);
				Assert.Empty(logger.Errors);

				var field = GetField(other, "X");
				field.DeclaringType = null;
				field.Name = "Moved";
				module.Find("C", isReflectionName: true)!.Fields.Add(field);
				NativeWrite();
				Assert.Contains("NativeModuleWriter can't add thread-local data", Assert.Single(logger.Errors), StringComparison.Ordinal);
			}
		}
	}
}
