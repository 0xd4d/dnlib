// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.PE;
using dnlib.TestUtils;
using dnlib.TestUtils.Dumping;
using Microsoft.CodeAnalysis;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// <c>NumberOfRvaAndSizes</c> is the number of data directories in the PE optional header. It's normally 16, but obfuscators
	/// write other values, and the .NET directory (index 14) is used even if the value is less than 15.
	/// <code>
	/// These values work (tested 2026-12-31 with a small program):
	///   .NET Framework 3.5 and 4.8, loaded by a process: 0-16. Only 15-16 if it's a 3.5 DLL in a 64-bit process.
	///   .NET Framework 3.5 and 4.8, started by Windows: x64: 15-16. x86: 6-16. AnyCPU: 6-16, but it's a 32-bit process if it's less than 15.
	///   .NET 10, Windows: x64: 0-16. AnyCPU: 15-16.
	///   .NET 10, Linux: 0-16.
	///   Mono: all values.
	/// </code>
	/// dnlib reads and writes all values.
	/// </summary>
	public class NumberOfRvaAndSizesTests {
		static readonly byte[] pe32 = Compile(Platform.AnyCpu);
		static readonly byte[] pe32Plus = Compile(Platform.X64);

		static byte[] Compile(Platform platform) => CSharpCompiler.Compile(@"
public class Program {
	static readonly byte[] data = { 1, 2, 3, 4, 5, 6, 7, 8, 9 };
	public static int Main() => data.Length;
}
", new CSharpCompilerOptions { OutputKind = OutputKind.ConsoleApplication, Platform = platform }).Image;

		static byte[] GetImage(bool isPE32Plus) => isPE32Plus ? pe32Plus : pe32;

		static int GetOffset(byte[] image) {
			int optionalHeader = LittleEndian.ToInt32(image, 0x3C) + 24;
			return optionalHeader + (LittleEndian.ToUInt16(image, optionalHeader) == 0x20B ? 108 : 92);
		}

		static byte[] CreateImage(bool isPE32Plus, uint value) {
			var image = (byte[])GetImage(isPE32Plus).Clone();
			int offset = GetOffset(image);
			Assert.Equal(16U, LittleEndian.ToUInt32(image, offset));
			LittleEndian.GetBytes(value).CopyTo(image, offset);
			return image;
		}

		public static TheoryData<bool, uint> Values {
			get {
				var data = new TheoryData<bool, uint>();
				foreach (bool isPE32Plus in new[] { false, true }) {
					for (uint value = 0; value <= 17; value++)
						data.Add(isPE32Plus, value);
					data.Add(isPE32Plus, 0x7FFFFFFF);
					data.Add(isPE32Plus, uint.MaxValue);
				}
				return data;
			}
		}

		static void AssertIsSameModule(byte[] expectedImage, byte[] image) {
			using var expected = ModuleDefMD.Load(expectedImage);
			using var module = ModuleDefMD.Load(image);
			ModuleComparer.AssertEqual(expected, module, new ModuleDumpOptions { MaxStack = true });
		}

		[Theory, MemberData(nameof(Values))]
		public void AllValuesCanBeRead(bool isPE32Plus, uint value) {
			var image = CreateImage(isPE32Plus, value);
			AssertIsSameModule(GetImage(isPE32Plus), image);

			using var original = new PEImage(GetImage(isPE32Plus));
			using var peImage = new PEImage(image);
			var header = peImage.ImageNTHeaders.OptionalHeader;
			Assert.Equal(isPE32Plus, header is ImageOptionalHeader64);
			Assert.Equal(value, header.NumberOfRvaAndSizes);
			// All of them are read
			Assert.Equal(16, header.DataDirectories.Length);
			Assert.Equal(original.ImageNTHeaders.OptionalHeader.DataDirectories.Select(a => (a.VirtualAddress, a.Size)), header.DataDirectories.Select(a => (a.VirtualAddress, a.Size)));
			Assert.NotEqual(0U, header.DataDirectories[14].Size);
		}

		// Fixed in this commit: NativeWrite() only allowed 15 and 16, it was an error if it was another value
		[Theory, MemberData(nameof(Values))]
		public void AllValuesCanBeWritten(bool isPE32Plus, uint value) {
			var image = GetImage(isPE32Plus);
			using var module = ModuleDefMD.Load(image);

			// The default logger throws if there's an error
			var options = new ModuleWriterOptions(module);
			options.PEHeadersOptions.NumberOfRvaAndSizes = value;
			var stream = new MemoryStream();
			module.Write(stream, options);
			Check(stream.ToArray());

			foreach (bool optimizeImageSize in new[] { false, true }) {
				var nativeOptions = new NativeModuleWriterOptions(module, optimizeImageSize);
				nativeOptions.PEHeadersOptions.NumberOfRvaAndSizes = value;
				stream = new MemoryStream();
				module.NativeWrite(stream, nativeOptions);
				Check(stream.ToArray());
			}

			void Check(byte[] written) {
				Assert.Equal(value, LittleEndian.ToUInt32(written, GetOffset(written)));
				AssertIsSameModule(image, written);
			}
		}

		// Write() creates new headers, NativeWrite() keeps the original ones
		[Theory, MemberData(nameof(Values))]
		public void DefaultValue(bool isPE32Plus, uint value) {
			using var module = ModuleDefMD.Load(CreateImage(isPE32Plus, value));
			var stream = new MemoryStream();
			module.Write(stream);
			Assert.Equal(16U, LittleEndian.ToUInt32(stream.ToArray(), GetOffset(stream.ToArray())));
			AssertIsSameModule(GetImage(isPE32Plus), stream.ToArray());

			stream = new MemoryStream();
			module.NativeWrite(stream);
			Assert.Equal(value, LittleEndian.ToUInt32(stream.ToArray(), GetOffset(stream.ToArray())));
			AssertIsSameModule(GetImage(isPE32Plus), stream.ToArray());
		}
	}
}
