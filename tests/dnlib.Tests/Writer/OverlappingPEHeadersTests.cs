// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.PE;
using dnlib.TestUtils;
using dnlib.TestUtils.Dumping;
using Microsoft.CodeAnalysis;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// The NT headers of tiny PE files can start in the DOS header. The last field of the DOS header (<c>e_lfanew</c> at offset 0x3C, the
	/// offset of the NT headers) is then also a field of the NT headers.
	/// </summary>
	public class OverlappingPEHeadersTests {
		static readonly byte[] pe32 = Compile(Platform.AnyCpu);
		static readonly byte[] pe32Plus = Compile(Platform.X64);

		static byte[] Compile(Platform platform) => CSharpCompiler.Compile(@"
public class Program {
	static readonly byte[] data = { 1, 2, 3, 4, 5, 6, 7, 8, 9 };
	public static int Main() => data.Length;
}
", new CSharpCompilerOptions { OutputKind = OutputKind.ConsoleApplication, Platform = platform }).Image;

		// Moves the NT headers and the section headers
		static byte[] CreateImage(bool isPE32Plus, int ntHeadersOffset) {
			var image = (byte[])(isPE32Plus ? pe32Plus : pe32).Clone();
			int origOffset = LittleEndian.ToInt32(image, 0x3C);
			int size = 0x18 + LittleEndian.ToUInt16(image, origOffset + 0x14) + LittleEndian.ToUInt16(image, origOffset + 6) * 0x28;
			var headers = new byte[size];
			Array.Copy(image, origOffset, headers, 0, size);
			Array.Clear(image, 2, origOffset + size - 2);
			headers.CopyTo(image, ntHeadersOffset);
			LittleEndian.GetBytes(ntHeadersOffset).CopyTo(image, 0x3C);
			return image;
		}

		// Fixed in this commit: NativeWrite() overwrote e_lfanew with the new value of the other field and the file couldn't be read
		[Theory]
		[InlineData(0x10)] // BaseOfCode
		[InlineData(0x18)] // SizeOfUninitializedData
		[InlineData(0x1C)] // SizeOfInitializedData
		[InlineData(0x20)] // SizeOfCode
		[InlineData(0x30)] // PointerToSymbolTable
		[InlineData(0x34)] // TimeDateStamp
		public void NTHeadersInTheDosHeader(int ntHeadersOffset) {
			foreach (bool isPE32Plus in new[] { false, true }) {
				var image = CreateImage(isPE32Plus, ntHeadersOffset);
				using var original = ModuleDefMD.Load(image);
				Assert.Equal((uint)ntHeadersOffset, original.Metadata.PEImage.ImageDosHeader.NTHeadersOffset);

				foreach (bool optimizeImageSize in new[] { false, true }) {
					var options = new NativeModuleWriterOptions(original, optimizeImageSize);
					options.PEHeadersOptions.TimeDateStamp = 0x12345678;
					options.PEHeadersOptions.PointerToSymbolTable = 0x12345678;
					Check(options);

					// The timestamp is a hash and it's written later
					options = new NativeModuleWriterOptions(original, optimizeImageSize) { PdbOptions = PdbWriterOptions.Deterministic, AddCheckSum = true };
					Check(options);
				}

				var stream = new MemoryStream();
				original.Write(stream);
				AssertIsSameModule(stream.ToArray());

				void Check(NativeModuleWriterOptions options) {
					var stream = new MemoryStream();
					original.NativeWrite(stream, options);
					AssertIsSameModule(stream.ToArray());
					using var peImage = new PEImage(stream.ToArray());
					Assert.Equal((uint)ntHeadersOffset, peImage.ImageDosHeader.NTHeadersOffset);
					Assert.Equal(isPE32Plus, peImage.ImageNTHeaders.OptionalHeader is ImageOptionalHeader64);
				}

				void AssertIsSameModule(byte[] written) {
					using var module = ModuleDefMD.Load(written);
					ModuleComparer.AssertEqual(original, module, new ModuleDumpOptions { MaxStack = true });
				}
			}
		}
	}
}
