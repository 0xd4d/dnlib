// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using dnlib.PE;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// <c>crossgen2 --composite --strip-il-bodies</c> replaces the IL code of the methods it compiled with <c>FE 24</c> and sets
	/// a flag in the ReadyToRun header. The tests add a ReadyToRun header to a normal file.
	/// </summary>
	public class StrippedILBodiesTests {
		const uint StrippedILBodies = 0x0200;
		// Component, NonSharedPInvokeStubs
		const uint OtherFlags = 0x0028;
		const int HeaderSize = 16;

		// READYTORUN_HEADER: Signature, MajorVersion, MinorVersion, Flags, NumberOfSections
		static readonly byte[] emptyHeader = [0x52, 0x54, 0x52, 0x00, 18, 0, 5, 0, 0, 0, 0, 0, 0, 0, 0, 0];

		// The header is the initial value of a field. It has more bytes than the header so the compiler creates a field.
		static readonly byte[] baseImage = CSharpCompiler.Compile(@"
public class C {
	public static byte[] Header = new byte[] { 0x52, 0x54, 0x52, 0x00, 18, 0, 5, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF };
	public static int Stripped() { return 12345678; }
	public static int NotStripped() { return 1; }
}
").Image;

		static void SetBytes(byte[] image, long offset, byte[] bytes) => Array.Copy(bytes, 0, image, (int)offset, bytes.Length);

		static void SetManagedNativeHeader(byte[] image, uint rva, uint size) {
			long offset;
			using (var module = ModuleDefMD.Load(baseImage))
				offset = (long)module.Metadata.ImageCor20Header.StartOffset + 64;
			SetBytes(image, offset, LittleEndian.GetBytes(rva));
			SetBytes(image, offset + 4, LittleEndian.GetBytes(size));
		}

		static byte[] CreateImage(uint flags, uint headerSize = HeaderSize, bool validSignature = true) {
			var image = (byte[])baseImage.Clone();
			using var module = ModuleDefMD.Load(baseImage);
			var peImage = module.Metadata.PEImage;
			var field = module.GetTypes().SelectMany(a => a.Fields).Single(a => a.HasFieldRVA);
			long offset = (long)peImage.ToFileOffset(field.RVA);
			Assert.Equal(emptyHeader, image.Skip((int)offset).Take(emptyHeader.Length));
			if (!validSignature)
				image[(int)offset] ^= 1;
			SetBytes(image, offset + 8, LittleEndian.GetBytes(flags));
			SetManagedNativeHeader(image, (uint)field.RVA, headerSize);

			var method = module.Find("C", isReflectionName: true)!.FindMethod("Stripped")!;
			SetBytes(image, (long)peImage.ToFileOffset(method.RVA), [0x0A, 0xFE, 0x24]);
			return image;
		}

		sealed class LogCollector : ILogger {
			public readonly List<string> Messages = [];
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) =>
				Messages.Add(loggerEvent + ": " + string.Format(CultureInfo.InvariantCulture, format, args));
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent > LoggerEvent.Warning;
		}

		static List<string> Write(ModuleDefMD module, out byte[] image, bool preserveMetadata = false) {
			var logger = new LogCollector();
			var options = new ModuleWriterOptions(module) { Logger = logger };
			if (preserveMetadata)
				options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
			var stream = new MemoryStream();
			module.Write(stream, options);
			image = stream.ToArray();
			return logger.Messages;
		}

		static List<string> NativeWrite(ModuleDefMD module) {
			var logger = new LogCollector();
			module.NativeWrite(new MemoryStream(), new NativeModuleWriterOptions(module, optimizeImageSize: true) { Logger = logger });
			return logger.Messages;
		}

		static void CheckStrippedBody(ModuleDefMD module) {
			var type = module.Find("C", isReflectionName: true)!;
			var instruction = Assert.Single(type.FindMethod("Stripped")!.Body!.Instructions);
			Assert.Equal(unchecked((Code)0xFE24), instruction.OpCode!.Code);
			Assert.Equal(1, type.FindMethod("NotStripped")!.Body!.Instructions[0].GetLdcI4Value());
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void WriteWarnsOnce(bool preserveMetadata) {
			using var module = ModuleDefMD.Load(CreateImage(OtherFlags | StrippedILBodies));
			Assert.True(module.HasStrippedILBodies);
			CheckStrippedBody(module);
			var message = Assert.Single(Write(module, out var written, preserveMetadata));
			Assert.StartsWith("Warning: This is a ReadyToRun file and the IL code of compiled methods may have been removed", message, StringComparison.Ordinal);

			// The new file has no ReadyToRun header
			using var writtenModule = ModuleDefMD.Load(written);
			Assert.False(writtenModule.HasStrippedILBodies);
			CheckStrippedBody(writtenModule);
			var method = writtenModule.Find("C", isReflectionName: true)!.FindMethod("Stripped")!;
			int offset = (int)writtenModule.Metadata.PEImage.ToFileOffset(method.RVA);
			Assert.Equal([0x0A, 0xFE, 0x24], written.Skip(offset).Take(3));
			Assert.Empty(Write(writtenModule, out _));
		}

		// It keeps the ReadyToRun header, and it always warns if it's a ReadyToRun file
		[Fact]
		public void NativeWriteOnlyHasTheReadyToRunWarning() {
			using var module = ModuleDefMD.Load(CreateImage(OtherFlags | StrippedILBodies));
			var message = Assert.Single(NativeWrite(module));
			Assert.Contains("This is a ReadyToRun file", message, StringComparison.Ordinal);
			// Write() is only a good idea if the file has all IL code
			Assert.DoesNotContain("Use Write()", message, StringComparison.Ordinal);
		}

		[Theory]
		// The other flags
		[InlineData(~StrippedILBodies, HeaderSize, true)]
		// Not a ReadyToRun file
		[InlineData(StrippedILBodies, HeaderSize, false)]
		// The flags aren't in the header
		[InlineData(StrippedILBodies, 0, true)]
		[InlineData(StrippedILBodies, 4, true)]
		[InlineData(StrippedILBodies, 11, true)]
		public void NoWarningWithoutTheFlag(uint flags, uint headerSize, bool validSignature) {
			using var module = ModuleDefMD.Load(CreateImage(flags, headerSize, validSignature));
			Assert.False(module.HasStrippedILBodies);
			Assert.Empty(Write(module, out _));
		}

		[Fact]
		public void NoReadyToRunHeader() {
			using var module = ModuleDefMD.Load(baseImage);
			Assert.False(module.HasStrippedILBodies);
			Assert.Empty(Write(module, out _));
		}

		// Only the first 8 bytes of the header are in the file, or none
		[Theory]
		[InlineData(8, true)]
		[InlineData(0, false)]
		public void HeaderIsNotInTheFile(int bytesInFile, bool isReadyToRun) {
			var image = (byte[])baseImage.Clone();
			ImageSectionHeader section;
			using (var module = ModuleDefMD.Load(baseImage))
				section = module.Metadata.PEImage.ImageSectionHeaders.Last();
			Assert.Equal((long)image.Length, (long)section.PointerToRawData + section.SizeOfRawData);
			Array.Copy(emptyHeader, 0, image, image.Length - bytesInFile, bytesInFile);
			SetManagedNativeHeader(image, (uint)section.VirtualAddress + section.SizeOfRawData - (uint)bytesInFile, HeaderSize);
			using (var module = ModuleDefMD.Load(image)) {
				Assert.False(module.HasStrippedILBodies);
				Assert.Equal(isReadyToRun ? 1 : 0, NativeWrite(module).Count(a => a.Contains("Use Write() to write a file with only IL code")));
				Assert.Empty(Write(module, out _));
			}
		}

#if NET
		// The runtime's own files have all IL code
		[Fact]
		public void NoWarningIfItIsANormalReadyToRunFile() {
			using var module = ModuleDefMD.Load(Path.Combine(FrameworkCorpus.RuntimeDirectory, "System.Linq.dll"));
			if (module.IsILOnly)
				Assert.Skip("Not a ReadyToRun file");
			Assert.False(module.HasStrippedILBodies);
			Assert.Empty(Write(module, out _));
		}
#endif
	}
}
