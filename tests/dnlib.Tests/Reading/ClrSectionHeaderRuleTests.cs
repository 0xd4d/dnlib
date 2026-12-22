// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using dnlib.DotNet;
using dnlib.PE;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// What the CLR checks in the section headers of a PE file (<c>PEDecoder::CheckNTHeaders()</c> and
	/// <c>CheckSection()</c> in <c>utilcode/pedecoder.cpp</c> in the runtime's source code)
	/// </summary>
	public class ClrSectionHeaderRuleTests {
		const string Source = @"
public static class Marker {
	public static string Text() => ""UserString"";
}
";
		const int sectionHeaderSize = 0x28;
		const uint newSizeOfHeaders = 0x400;

		static readonly byte[] baseImage = ClrReaderComparison.CreateBaseImage(Source);

		static uint ReadUInt32(byte[] data, int offset) => LittleEndian.ToUInt32(data, offset);
		static void Write(byte[] data, int offset, uint value) => LittleEndian.GetBytes(value).CopyTo(data, offset);

		// Adds section headers without data before the real ones. The headers don't fit in 0x200 bytes, so they
		// get 0x400 bytes and the data of every real section is moved.
		static byte[] AddEmptySections(int count, uint pointerToRawData) {
			int sectionHeadersOffset, fileHeaderOffset, optionalHeaderOffset, realCount;
			uint oldSizeOfHeaders;
			using (var peImage = new PEImage(baseImage)) {
				var ntHeaders = peImage.ImageNTHeaders;
				fileHeaderOffset = (int)ntHeaders.FileHeader.StartOffset;
				optionalHeaderOffset = (int)ntHeaders.OptionalHeader.StartOffset;
				sectionHeadersOffset = optionalHeaderOffset + (int)ntHeaders.FileHeader.SizeOfOptionalHeader;
				realCount = ntHeaders.FileHeader.NumberOfSections;
				oldSizeOfHeaders = ntHeaders.OptionalHeader.SizeOfHeaders;
			}
			Assert.True(oldSizeOfHeaders < newSizeOfHeaders);
			int newHeadersEnd = sectionHeadersOffset + (count + realCount) * sectionHeaderSize;
			Assert.True(newHeadersEnd <= newSizeOfHeaders);

			uint moved = newSizeOfHeaders - oldSizeOfHeaders;
			var image = new byte[baseImage.Length + (int)moved];
			Array.Copy(baseImage, image, sectionHeadersOffset);
			Array.Copy(baseImage, (int)oldSizeOfHeaders, image, (int)newSizeOfHeaders, baseImage.Length - (int)oldSizeOfHeaders);
			uint firstAddress = ReadUInt32(baseImage, sectionHeadersOffset + 12);
			for (int i = 0; i < count; i++) {
				int offset = sectionHeadersOffset + i * sectionHeaderSize;
				image[offset] = (byte)'e';
				Write(image, offset + 12, firstAddress);
				Write(image, offset + 20, pointerToRawData);
				Write(image, offset + 36, 0x40000040);
			}
			for (int i = 0; i < realCount; i++) {
				int offset = sectionHeadersOffset + (count + i) * sectionHeaderSize;
				Array.Copy(baseImage, sectionHeadersOffset + i * sectionHeaderSize, image, offset, sectionHeaderSize);
				Write(image, offset + 20, ReadUInt32(image, offset + 20) + moved);
			}
			LittleEndian.GetBytes((ushort)(count + realCount)).CopyTo(image, fileHeaderOffset + 2);
			Write(image, optionalHeaderOffset + 60, newSizeOfHeaders);
			return image;
		}

		static string ReadWithDnlib(byte[] image) {
			using (var module = ModuleDefMD.Load(image))
				return (string)module.Find("Marker", isReflectionName: true)!.FindMethod("Text")!.Body!.Instructions.First(a => a.Operand is string).Operand!;
		}

		static string ReadWithTheRuntime(byte[] image) {
			var method = Assembly.Load(image).GetType("Marker", throwOnError: true)!.GetMethod("Text")!;
			return (string)method.Invoke(null, null)!;
		}

		// The CLR only compares PointerToRawData with the end of the previous section's data if the section has
		// data. dnlib read only the headers that have room before the first section's PointerToRawData, even if
		// that section has no data: the real sections were missing and the file couldn't be loaded.
		[Theory]
		[InlineData(1, 0x200)]
		[InlineData(4, 0)]
		[InlineData(4, 0x200)]
		[InlineData(4, 0x400)]
		[InlineData(10, 0x200)]
		public void PointerToRawDataOfASectionWithoutDataIsIgnored(int count, uint pointerToRawData) {
			var image = AddEmptySections(count, pointerToRawData);

			using (var peImage = new PEImage(image)) {
				Assert.Equal(peImage.ImageNTHeaders.FileHeader.NumberOfSections, peImage.ImageSectionHeaders.Count);
				Assert.All(peImage.ImageSectionHeaders.Take(count), a => Assert.Equal(0U, a.SizeOfRawData));
				Assert.All(peImage.ImageSectionHeaders.Skip(count), a => Assert.NotEqual(0U, a.SizeOfRawData));
			}
			ClrReaderComparison.AssertRead("UserString", ReadWithDnlib(image), "UserString", () => ReadWithTheRuntime(image));
		}
	}
}
