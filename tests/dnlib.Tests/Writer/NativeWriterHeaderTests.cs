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
	}
}
