// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.IO;
using dnlib.PE;
using dnlib.Tests.InvalidMetadata;
using dnlib.TestUtils;
using dnlib.TestUtils.Dumping;
using Microsoft.CodeAnalysis;
using Xunit;

namespace dnlib.Tests.Loading {
	/// <summary>
	/// Webcil files: .NET modules without PE headers, usually in a WebAssembly module (<c>.wasm</c>). The tests convert a PE
	/// file to all versions of the format (see <see cref="WebcilBuilder"/>) and dnlib must read the same module.
	/// </summary>
	public class WebcilTests {
		const string Source = @"
using System;
public static class Program {
	public static byte[] Data = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17 };
	public static int Main() {
		int sum = 0;
		foreach (var b in Data)
			sum += b;
		return sum;
	}
}
";
		static readonly byte[] resourceData = [10, 20, 30, 40, 50];

		static byte[] Compile(OutputKind outputKind, bool addResource = true) {
			var options = new CSharpCompilerOptions { OutputKind = outputKind };
			if (addResource)
				options.Resources.Add("Resource", resourceData);
			return CSharpCompiler.Compile(Source, options).Image;
		}

		static readonly byte[] smallImage = Compile(OutputKind.DynamicallyLinkedLibrary);
		static readonly byte[] smallExeImage = Compile(OutputKind.ConsoleApplication);

		/// <summary>
		/// All versions that some .NET SDK writes
		/// </summary>
		public static readonly string[] AllFormats = ["raw-0-unaligned", "raw-0", "raw-1", "v0-0-unaligned", "v0-0", "v0-1", "v1-1", "v1-1-reloc", "v2-1", "v2-1-memory64"];
		public static TheoryData<string> AllFormatsData => [.. AllFormats];

		public static byte[] Convert(byte[] image, string format) {
			var payload = WebcilBuilder.CreatePayload(image, version: format.Contains("-0") ? 0 : 1, alignSections: !format.EndsWith("-unaligned", StringComparison.Ordinal), addRelocations: format.EndsWith("-reloc", StringComparison.Ordinal));
			return WebcilBuilder.Wrap(payload, GetWrapper(format));
		}

		static WebcilWrapper GetWrapper(string format) =>
			format.EndsWith("-memory64", StringComparison.Ordinal) ? WebcilWrapper.Version2Memory64 :
			format.StartsWith("raw-", StringComparison.Ordinal) ? WebcilWrapper.None :
			format.StartsWith("v0-", StringComparison.Ordinal) ? WebcilWrapper.Version0 :
			format.StartsWith("v1-", StringComparison.Ordinal) ? WebcilWrapper.Version1 : WebcilWrapper.Version2;

		static PEImage GetPEImage(ModuleDefMD module) => Assert.IsType<PEImage>(module.Metadata.PEImage);

		// Values that a Webcil file doesn't have
		static void CopyPEHeaderValues(ModuleDef from, ModuleDef to) {
			to.Characteristics = from.Characteristics;
			to.DllCharacteristics = from.DllCharacteristics;
		}

		[Theory]
		[MemberData(nameof(AllFormatsData))]
		public void ModuleIsTheSameAsInThePEFile(string format) {
			foreach (var image in new[] { Fixtures.Fixtures.Features.Image, smallImage }) {
				using var original = ModuleDefMD.Load(image);
				using var module = ModuleDefMD.Load(Convert(image, format));
				Assert.True(GetPEImage(module).IsWebcil);
				Assert.False(GetPEImage(original).IsWebcil);
				Assert.Equal(original.Kind, module.Kind);
				Assert.Equal(Machine.I386, module.Machine);
				CopyPEHeaderValues(original, module);
				ModuleComparer.AssertEqual(original, module, new ModuleDumpOptions { MaxStack = true });
			}
		}

		[Theory]
		[MemberData(nameof(AllFormatsData))]
		public void WrittenFileIsAPEFile(string format) {
			var image = Fixtures.Fixtures.Features.Image;
			foreach (bool preserveMetadata in new[] { false, true }) {
				var webcil = Convert(image, format);
				var written = preserveMetadata ? RoundTrip.CheckWithPreservedMetadata(webcil) : RoundTrip.CheckWithNewMetadata(webcil);
				using var original = ModuleDefMD.Load(image);
				using var module = ModuleDefMD.Load(written);
				Assert.False(GetPEImage(module).IsWebcil);
				CopyPEHeaderValues(original, module);
				ModuleComparer.AssertEqual(original, module);
				Assert.Equal(0, AssemblyRunner.RunEntryPoint(written));
			}
		}

		[Theory]
		[MemberData(nameof(AllFormatsData))]
		public void FileOffsetsAreOffsetsInTheFile(string format) {
			var webcil = Convert(smallImage, format);
			using var originalPEImage = new PEImage(smallImage);
			using var peImage = new PEImage(webcil);
			Assert.True(peImage.IsWebcil);
			Assert.True(peImage.IsFileImageLayout);
			int extraSections = format.EndsWith("-reloc", StringComparison.Ordinal) ? 1 : 0;
			Assert.Equal(originalPEImage.ImageSectionHeaders.Count + extraSections, peImage.ImageSectionHeaders.Count);
			Assert.Equal(peImage.ImageSectionHeaders.Count, peImage.ImageNTHeaders.FileHeader.NumberOfSections);
			for (int i = 0; i < originalPEImage.ImageSectionHeaders.Count; i++) {
				var expected = originalPEImage.ImageSectionHeaders[i];
				var section = peImage.ImageSectionHeaders[i];
				Assert.Equal(expected.VirtualAddress, section.VirtualAddress);
				Assert.Equal(expected.VirtualSize, section.VirtualSize);
				Assert.Equal(expected.SizeOfRawData, section.SizeOfRawData);
				Assert.Equal(string.Empty, section.DisplayName);
				// The header is in the file
				Assert.Equal(expected.VirtualSize, LittleEndian.ToUInt32(webcil, (int)section.StartOffset));
				Assert.Equal(
					smallImage.Skip((int)expected.PointerToRawData).Take((int)expected.SizeOfRawData),
					webcil.Skip((int)section.PointerToRawData).Take((int)section.SizeOfRawData));
				Assert.Equal((FileOffset)section.PointerToRawData, peImage.ToFileOffset(section.VirtualAddress));
				Assert.Equal(section.VirtualAddress, peImage.ToRVA((FileOffset)section.PointerToRawData));
			}
		}

		[Fact]
		public void RvaOfAFileOffsetIsConvertedBack() {
			foreach (var format in AllFormats) {
				var webcil = Convert(smallImage, format);
				using var peImage = new PEImage(webcil);
				for (uint offset = 0; offset < webcil.Length; offset++) {
					var rva = peImage.ToRVA((FileOffset)offset);
					if (rva != 0)
						Assert.Equal((FileOffset)offset, peImage.ToFileOffset(rva));
				}
				foreach (var section in peImage.ImageSectionHeaders) {
					Assert.Equal(section.VirtualAddress + section.VirtualSize - 1, peImage.ToRVA((FileOffset)(section.PointerToRawData + section.VirtualSize - 1)));
					// Only the CLR can load version 2, and it doesn't use the padding
					if (format.StartsWith("v2-", StringComparison.Ordinal) && section.VirtualSize < section.SizeOfRawData)
						Assert.Equal((RVA)0, peImage.ToRVA((FileOffset)(section.PointerToRawData + section.VirtualSize)));
				}
			}
		}

		[Fact]
		public void HeadersHaveNoRva() {
			foreach (var format in AllFormats) {
				using var peImage = new PEImage(Convert(smallImage, format));
				var firstSection = peImage.ImageSectionHeaders[0];
				foreach (uint rva in new uint[] { 0, 1, 0x20, 0x100, (uint)firstSection.VirtualAddress - 1, 0x7FFFFFFF, 0xFFFFFFFF }) {
					Assert.Equal((FileOffset)0, peImage.ToFileOffset((RVA)rva));
					if (rva != 0)
						Assert.Equal(0U, peImage.CreateReader((RVA)rva).Length);
				}
				// The sections aren't aligned: nothing is between two sections
				Assert.True(firstSection.VirtualAddress + firstSection.VirtualSize < peImage.ImageSectionHeaders[1].VirtualAddress);
				Assert.Equal((FileOffset)0, peImage.ToFileOffset(peImage.ImageSectionHeaders[1].VirtualAddress - 1));
				Assert.Null(peImage.ToImageSectionHeader(peImage.ImageSectionHeaders[1].VirtualAddress - 1));
				Assert.Equal((RVA)0, peImage.ToRVA((FileOffset)firstSection.PointerToRawData - 1));
				Assert.Equal((RVA)0, peImage.ToRVA((FileOffset)4));
			}
		}

		[Fact]
		public void FieldAndMethodOutsideOfTheSectionsHaveNoData() {
			using var original = ModuleDefMD.Load(smallImage);
			var field = original.GetTypes().SelectMany(a => a.Fields).Single(a => a.HasFieldRVA);
			// The address is in the FieldRVA table. The CLR uses it as a file offset if it's a PE file.
			Assert.True(original.TablesStream.TryReadFieldRVARow(1, out var row));
			Assert.Equal((uint)field.RVA, row.RVA);
			int offset = (int)original.TablesStream.FieldRVATable.StartOffset;
			var image = (byte[])smallImage.Clone();
			LittleEndian.GetBytes(0x40U).CopyTo(image, offset);

			using (var module = ModuleDefMD.Load(image))
				Assert.NotNull(module.GetTypes().SelectMany(a => a.Fields).Single(a => a.HasFieldRVA).InitialValue);
			using (var module = ModuleDefMD.Load(Convert(image, "v0-0")))
				Assert.Null(module.GetTypes().SelectMany(a => a.Fields).Single(a => a.HasFieldRVA).InitialValue);
		}

		[Fact]
		public void KindDependsOnTheEntryPoint() {
			foreach (var format in AllFormats) {
				using (var module = ModuleDefMD.Load(Convert(smallImage, format))) {
					Assert.Equal(ModuleKind.Dll, module.Kind);
					Assert.Null(module.EntryPoint);
					Assert.Equal(0x10000000U, module.Metadata.PEImage.ImageNTHeaders.OptionalHeader.ImageBase);
				}
				using (var module = ModuleDefMD.Load(Convert(smallExeImage, format))) {
					Assert.Equal(ModuleKind.Console, module.Kind);
					Assert.Equal("Main", module.EntryPoint!.Name);
					Assert.Equal(0x00400000U, module.Metadata.PEImage.ImageNTHeaders.OptionalHeader.ImageBase);
				}
			}
			// An RVA and not a token
			var nativeEntryPoint = (byte[])smallExeImage.Clone();
			using (var peImage = new PEImage(smallExeImage))
				nativeEntryPoint[(int)peImage.ToFileOffset(peImage.ImageNTHeaders.OptionalHeader.DataDirectories[14].VirtualAddress) + 16] |= (byte)ComImageFlags.NativeEntryPoint;
			using (var peImage = new PEImage(Convert(nativeEntryPoint, "v0-0")))
				Assert.NotEqual((Characteristics)0, peImage.ImageNTHeaders.FileHeader.Characteristics & Characteristics.Dll);

			var netModule = Compile(OutputKind.NetModule, addResource: false);
			using (var module = ModuleDefMD.Load(Convert(netModule, "v0-0")))
				Assert.Equal(ModuleKind.NetModule, module.Kind);
		}

		[Fact]
		public void RelocationsAreInTheDataDirectory() {
			using (var peImage = new PEImage(Convert(smallImage, "v1-1")))
				Assert.Equal((RVA)0, peImage.ImageNTHeaders.OptionalHeader.DataDirectories[5].VirtualAddress);
			using (var peImage = new PEImage(Convert(smallImage, "v1-1-reloc"))) {
				var directory = peImage.ImageNTHeaders.OptionalHeader.DataDirectories[5];
				Assert.Equal(12U, directory.Size);
				var reader = peImage.CreateReader(directory.VirtualAddress, directory.Size);
				Assert.Equal((uint)peImage.ImageSectionHeaders[0].VirtualAddress, reader.ReadUInt32());
				Assert.Equal(12U, reader.ReadUInt32());
			}
			// It's ignored if there's no such section
			var payload = WebcilBuilder.CreatePayload(smallImage, version: 1);
			payload[10] = 200;
			using (var peImage = new PEImage(payload))
				Assert.Equal((RVA)0, peImage.ImageNTHeaders.OptionalHeader.DataDirectories[5].VirtualAddress);
		}

		[Fact]
		public void EveryWayToLoadAFile() {
			var webcil = Convert(smallImage, "v0-0");
			using var directory = new TempDirectory();
			var path = directory.GetPath("Test.wasm");
			File.WriteAllBytes(path, webcil);
			using (var module = ModuleDefMD.Load(path)) {
				Assert.Equal(path, module.Location);
				Assert.True(GetPEImage(module).IsWebcil);
				Assert.NotEmpty(module.Find("Program", isReflectionName: true)!.FindMethod("Main")!.Body!.Instructions);
			}
			using (var module = ModuleDefMD.Load(new MemoryStream(webcil)))
				Assert.True(GetPEImage(module).IsWebcil);
			using (var module = ModuleDefMD.Load(new PEImage(path)))
				Assert.True(GetPEImage(module).IsWebcil);
			using (var assembly = AssemblyDef.Load(path).ManifestModule)
				Assert.Equal("TestAssembly", assembly!.Assembly!.Name);
			using (var module = ModuleDefMD.Load(webcil, new ModuleCreationOptions { Runtime = CLRRuntimeReaderKind.Mono }))
				Assert.Equal("TestAssembly", module.Assembly!.Name);
		}

		[Fact]
		public void ItIsNotAWebcilFileIfItHasTheMemoryLayout() =>
			Assert.Throws<BadImageFormatException>(() => new PEImage(Convert(smallImage, "raw-0"), ImageLayout.Memory, verify: true));

		[Fact]
		public void NativeWriterThrows() {
			using var module = ModuleDefMD.Load(Convert(smallImage, "v0-0"));
			var ex = Assert.Throws<NotSupportedException>(() => module.NativeWrite(new MemoryStream()));
			Assert.Contains("Webcil", ex.Message, StringComparison.Ordinal);
			using var directory = new TempDirectory();
			var path = directory.GetPath("Written.dll");
			Assert.Throws<NotSupportedException>(() => module.NativeWrite(path));
			Assert.False(File.Exists(path));
			// The options can be created, eg. a program can use the same code for all modules
			Assert.NotNull(new NativeModuleWriterOptions(module, optimizeImageSize: true));
		}

		static string GetError(byte[] file) {
			Assert.Throws<BadImageFormatException>(() => new PEImage(file));
			return Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(file)).Message;
		}

		[Theory]
		[InlineData(0, 1)]
		[InlineData(1, 1)]
		[InlineData(2, 0)]
		[InlineData(256, 0)]
		public void UnknownVersionIsAnError(int major, int minor) {
			var payload = WebcilBuilder.CreatePayload(smallImage, version: 1);
			LittleEndian.GetBytes((ushort)major).CopyTo(payload, 4);
			LittleEndian.GetBytes((ushort)minor).CopyTo(payload, 6);
			foreach (var wrapper in new[] { WebcilWrapper.None, WebcilWrapper.Version2 })
				Assert.Contains($"version: {major}.{minor}", GetError(WebcilBuilder.Wrap(payload, wrapper)), StringComparison.Ordinal);
		}

		[Fact]
		public void BundleIsAnError() {
			var payload = WebcilBuilder.CreatePayload(smallImage, version: 1);
			var bundle = WebcilBuilder.CreateBundlePayload(new("a.dll", payload), new("de/b.dll", payload));
			Assert.Contains("bundle", GetError(WebcilBuilder.Wrap(bundle, WebcilWrapper.Version2)), StringComparison.Ordinal);
		}

		static readonly byte[] wasmHeader = [0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00];

		// data: the content of the data section, or null if there's none
		static byte[] CreateWasmModule(byte[]? data) =>
			data is null ? [.. wasmHeader, .. WebcilBuilder.CreateCustomSection("name", [1, 2, 3])] :
			[.. wasmHeader, .. WebcilBuilder.CreateCustomSection("name", [1, 2, 3]), 11, .. WebcilBuilder.GetLeb128((uint)data.Length), .. data];

		[Fact]
		public void OtherWebAssemblyModulesAreAnError() {
			const string noDotNet = "without a .NET module";
			Assert.Contains(noDotNet, GetError(wasmHeader), StringComparison.Ordinal);
			Assert.Contains(noDotNet, GetError(CreateWasmModule(null)), StringComparison.Ordinal);
			Assert.Contains(noDotNet, GetError(CreateWasmModule([0])), StringComparison.Ordinal);
			Assert.Contains(noDotNet, GetError(CreateWasmModule([1, 1, 2, 0, 0])), StringComparison.Ordinal);
			Assert.Contains(noDotNet, GetError(CreateWasmModule([2, 1, 0, 1, 0])), StringComparison.Ordinal);
			Assert.Contains(noDotNet, GetError(CreateWasmModule([2, 1, 0, 1, 5, 1, 2, 3, 4, 5])), StringComparison.Ordinal);
			// A component and not a module
			Assert.Contains("WebAssembly version", GetError([0x00, 0x61, 0x73, 0x6D, 0x0D, 0x00, 0x01, 0x00]), StringComparison.Ordinal);
		}

		[Fact]
		public void InvalidWebAssemblyModulesAreAnError() {
			byte[][] sections = [
				// The segment's mode
				[2, 3, 0, 1, 0],
				// The opcode of the address
				[2, 0, 0x44, 0, 0x0B, 0, 1, 0],
				// No end of the address
				[2, 0, 0x41, 0],
				// The integer of the address has more than 10 bytes
				[2, 0, 0x42, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0, 0x0B, 0, 1, 0],
				// The size of segment 0 is too big, and it has too many bytes
				[2, 1, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F, 1, 0],
				[2, 1, 0x80, 0x80, 0x80, 0x80, 0x80, 0, 1, 0],
				// Many segments
				[0xFF, 0xFF, 0xFF, 0xFF, 0x0F, 1, 0],
				[0xFF, 0xFF, 0xFF, 0xFF, 0x0F],
			];
			foreach (var section in sections)
				GetError(CreateWasmModule(section));
			// The section before the data section
			GetError([.. wasmHeader, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F, 1, 2, 3]);
			GetError([.. wasmHeader, 0, 0x80]);
			GetError([.. wasmHeader, 0]);
		}

		[Fact]
		public void EveryAddressOfAnActiveSegment() {
			var payload = WebcilBuilder.CreatePayload(smallImage, version: 1);
			byte[] size = WebcilBuilder.GetLeb128((uint)payload.Length);
			byte[][] addresses = [
				[0, 0x23, 0, 0x0B],
				[0, 0x23, 0x85, 0x02, 0x0B],
				[0, 0x41, 0x80, 0x80, 0x04, 0x0B],
				[0, 0x42, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x7F, 0x0B],
				// With a memory index
				[2, 0, 0x23, 1, 0x0B],
				// global.get 0, i32.const 16, i32.add
				[0, 0x23, 0, 0x41, 16, 0x6A, 0x0B],
				// global.get 0, i64.const 16, i64.add
				[0, 0x23, 0, 0x42, 16, 0x7C, 0x0B],
			];
			foreach (var address in addresses) {
				// Mono only allows two segments
				foreach (byte count in new byte[] { 2, 3 }) {
					byte[] section = [count, .. address, 4, 1, 2, 3, 4, .. address, .. size, .. payload, .. (count == 3 ? new byte[] { 1, 1, 0 } : [])];
					using var module = ModuleDefMD.Load(CreateWasmModule(section));
					Assert.Equal("TestAssembly", module.Assembly!.Name);
				}
			}
		}

		static byte[] PassiveSegment(byte[] data) => [1, .. WebcilBuilder.GetLeb128((uint)data.Length), .. data];
		// The address is global.get 0 + offset
		static byte[] ActiveSegment(byte[] data, byte offset = 0) => [0, 0x23, 0, 0x41, offset, 0x6A, 0x0B, .. WebcilBuilder.GetLeb128((uint)data.Length), .. data];
		// The same address as ActiveSegment(data), but with a memory index
		static byte[] MemorySegment(byte memory, byte[] data) => [2, memory, .. ActiveSegment(data).Skip(1)];
		static byte[] CreateSegments(params byte[][] segments) => CreateWasmModule([(byte)segments.Length, .. segments.SelectMany(a => a)]);

		static void CheckSmallModule(byte[] file, CLRRuntimeReaderKind? runtime = null) {
			using var original = ModuleDefMD.Load(smallImage);
			using var module = ModuleDefMD.Load(file, new ModuleCreationOptions { SpecifiedRuntime = runtime });
			CopyPEHeaderValues(original, module);
			ModuleComparer.AssertEqual(original, module);
		}

		static readonly byte[] payload0 = WebcilBuilder.CreatePayload(smallImage, version: 0);
		static readonly byte[] payload1 = WebcilBuilder.CreatePayload(smallImage, version: 1);
		static readonly byte[] sizeData = [1, 2, 3, 4];

		[Fact]
		public void IntegerWithTooManyBits() {
			// Mono ignores the bits that don't fit in 32 bits
			var size = WebcilBuilder.GetLeb128((uint)payload0.Length, 5);
			size[4] |= 0x70;
			CheckSmallModule(CreateWasmModule([2, .. PassiveSegment(sizeData), 1, .. size, .. payload0]));
			CheckSmallModule(CreateWasmModule([0x82, 0x80, 0x80, 0x80, 0x10, .. PassiveSegment(sizeData), .. PassiveSegment(payload0)]));
			// Mono doesn't allow 6 bytes
			GetError(CreateWasmModule([2, .. PassiveSegment(sizeData), 1, 0x80, 0x80, 0x80, 0x80, 0x80, 0, .. payload0]));
		}

		[Theory]
		[InlineData(0U)]
		[InlineData(3U)]
		[InlineData(100U)]
		[InlineData(0x7FFFFFFFU)]
		[InlineData(0xFFFFFFFFU)]
		public void MonoIgnoresTheSizeOfTheSegment(uint size) {
			CheckSmallModule(CreateWasmModule([2, .. PassiveSegment(sizeData), 1, .. WebcilBuilder.GetLeb128(size), .. payload0]));
			// The size of the data section
			CheckSmallModule([.. wasmHeader, 11, 0, 2, .. PassiveSegment(sizeData), 1, .. WebcilBuilder.GetLeb128(size), .. payload0]);
		}

		[Fact]
		public void MonoReadsSectionDataAfterTheSegment() {
			int headerSize = 28 + payload0[8] * 16;
			byte[] headers = [.. payload0.Take(headerSize)];
			byte[] middle = [0, .. WebcilBuilder.GetLeb128((uint)(payload0.Length - headerSize + 2), 5), 1, (byte)'a'];
			for (int i = 28 + 12; i < headerSize; i += 16)
				LittleEndian.GetBytes(LittleEndian.ToInt32(headers, i) + middle.Length).CopyTo(headers, i);
			// The data is in a custom section after the data section. CoreCLR's module could copy anything.
			byte[] file = [.. CreateSegments(PassiveSegment(sizeData), PassiveSegment(headers)), .. middle, .. payload0.Skip(headerSize)];
			CheckSplitError(file, canMonoLoadIt: true);
			CheckSmallModule(file, CLRRuntimeReaderKind.Mono);
		}

		[Fact]
		public void PayloadIsInAnySegment() {
			foreach (var payload in new[] { payload0, payload1 }) {
				foreach (var create in new Func<byte[], byte[]>[] { PassiveSegment, a => ActiveSegment(a) }) {
					CheckSmallModule(CreateSegments(create(payload)));
					CheckSmallModule(CreateSegments(create(payload), create([])));
					CheckSmallModule(CreateSegments(create(sizeData), create(payload)));
					CheckSmallModule(CreateSegments(create(sizeData), create([]), create(payload), create([])));
				}
				CheckSmallModule(CreateSegments(PassiveSegment(payload), PassiveSegment(sizeData)));
				CheckSmallModule(CreateSegments(PassiveSegment(sizeData), PassiveSegment([]), PassiveSegment(payload), PassiveSegment(sizeData)));
			}
			var bundle = WebcilBuilder.CreateBundlePayload(new KeyValuePair<string, byte[]>("a.dll", payload1));
			Assert.Contains("bundle", GetError(CreateSegments(PassiveSegment(sizeData), PassiveSegment(sizeData), PassiveSegment(bundle))), StringComparison.Ordinal);
		}

		[Fact]
		public void MoreThanOnePayloadIsAnError() {
			const string message = "more than one Webcil payload";
			byte[] fake = [.. payload1.Take(4)];
			var bundle = WebcilBuilder.CreateBundlePayload(new KeyValuePair<string, byte[]>("a.dll", payload1));
			foreach (var create in new Func<byte[], byte[]>[] { PassiveSegment, a => ActiveSegment(a) }) {
				// A bundle isn't used if there's a payload
				CheckSmallModule(CreateSegments(create(bundle), create(payload0)));
				foreach (var other in new[] { fake, payload0 }) {
					Assert.Contains(message, GetError(CreateSegments(create(other), create(payload0))), StringComparison.Ordinal);
					Assert.Contains(message, GetError(CreateSegments(create(payload0), create(other))), StringComparison.Ordinal);
					Assert.Contains(message, GetError(CreateSegments(create(sizeData), create(payload0), create(sizeData), create(other))), StringComparison.Ordinal);
				}
			}
			CheckSmallModule(CreateSegments(PassiveSegment(payload0), PassiveSegment(sizeData), PassiveSegment(bundle)));
			// Mono ignores the size of segment 1
			Assert.Contains(message, GetError(CreateWasmModule([2, .. PassiveSegment(fake), 1, 0, .. payload0])), StringComparison.Ordinal);
			// It has no payload if it's not segment 1 of Mono's layout
			CheckSmallModule(CreateWasmModule([3, .. PassiveSegment(payload0), 1, 0, .. PassiveSegment([.. fake.Take(3)])]));
			// The size of segment 0 is wrong: Mono adds it to a 32-bit address and finds segment 1 somewhere else
			foreach (uint size in new[] { 0x7FFFFFFFU, 0xFFFFF000 })
				GetError(CreateWasmModule([2, 1, .. WebcilBuilder.GetLeb128(size), .. payload0, .. PassiveSegment(payload0)]));
			// It's not known what's in an invalid segment
			GetError(CreateWasmModule([3, .. PassiveSegment(sizeData), .. PassiveSegment(payload0), 3, .. payload0]));
			// But the other segments of a truncated file are missing
			CheckSmallModule(CreateWasmModule([3, .. PassiveSegment(sizeData), .. PassiveSegment(payload0)]));
		}

		[Fact]
		public void PayloadThatOtherSegmentsCanChangeIsAnError() {
			byte[] start = [.. payload1.Take(2)], end = [.. payload1.Skip(2)];
			byte[][] files = [
				// The segment overwrites a part of the payload
				CreateSegments(PassiveSegment(sizeData), ActiveSegment(payload1), ActiveSegment(sizeData, 60)),
				CreateSegments(ActiveSegment(payload1), PassiveSegment(sizeData), ActiveSegment(sizeData)),
				// The first two segments are the real payload
				CreateSegments(ActiveSegment(start), ActiveSegment(end, 2), PassiveSegment(payload0)),
				CreateSegments(ActiveSegment(start), ActiveSegment(end, 2), ActiveSegment(payload0, 60)),
				CreateSegments(PassiveSegment(payload0), ActiveSegment(start), ActiveSegment(end, 2)),
				CreateSegments(PassiveSegment(payload0), ActiveSegment(sizeData)),
				CreateSegments(ActiveSegment(sizeData), PassiveSegment(payload0)),
				// The same address in another memory. The first two segments are the real payload.
				CreateSegments(ActiveSegment([0, 0, .. end]), ActiveSegment(start), MemorySegment(1, payload0)),
				CreateSegments(MemorySegment(0, [0, 0, .. end]), MemorySegment(0, start), MemorySegment(1, payload0)),
			];
			foreach (var file in files) {
				foreach (var runtime in new CLRRuntimeReaderKind?[] { null, CLRRuntimeReaderKind.CLR, CLRRuntimeReaderKind.Mono }) {
					var message = Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(file, new ModuleCreationOptions { SpecifiedRuntime = runtime })).Message;
					Assert.Contains("Other data segments", message, StringComparison.Ordinal);
				}
			}
			// The payload overwrites the first segment
			CheckSmallModule(CreateSegments(MemorySegment(0, sizeData), MemorySegment(0, payload1)));
			// Empty segments change nothing
			CheckSmallModule(CreateSegments(ActiveSegment([], 1), ActiveSegment(payload1), ActiveSegment([], 2)));
			CheckSmallModule(CreateSegments(ActiveSegment([], 1), PassiveSegment(payload1), ActiveSegment([], 2)));
		}

		static void CheckSplitError(byte[] file, bool canMonoLoadIt) {
			new PEImage(file).Dispose();
			foreach (var runtime in new CLRRuntimeReaderKind?[] { null, CLRRuntimeReaderKind.CLR, CLRRuntimeReaderKind.Mono }) {
				if (canMonoLoadIt && runtime == CLRRuntimeReaderKind.Mono)
					continue;
				var message = Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(file, new ModuleCreationOptions { SpecifiedRuntime = runtime })).Message;
				Assert.Contains("payload isn't complete", message, StringComparison.Ordinal);
				Assert.Equal(canMonoLoadIt, message.Contains("set ModuleCreationOptions.Runtime to CLRRuntimeReaderKind.Mono"));
			}
		}

		[Fact]
		public void SplitPayloadIsAnError() {
			foreach (var payload in new[] { payload0, payload1 }) {
				foreach (int length in new[] { 100, 1000, payload.Length - 1 }) {
					byte[] start = [.. payload.Take(length)], end = [.. payload.Skip(length)];
					CheckSplitError(CreateSegments(PassiveSegment(sizeData), PassiveSegment(start), PassiveSegment(end)), canMonoLoadIt: false);
					CheckSplitError(CreateSegments(ActiveSegment(sizeData), ActiveSegment(start), ActiveSegment(end, 100)), canMonoLoadIt: false);
					CheckSplitError(CreateSegments(ActiveSegment(start), ActiveSegment(end, 100)), canMonoLoadIt: false);
					CheckSplitError(CreateSegments(PassiveSegment(start), PassiveSegment(end)), canMonoLoadIt: false);
					// Mono only reads the file if both segments are passive
					CheckSplitError(CreateSegments(ActiveSegment(sizeData), ActiveSegment(start)), canMonoLoadIt: false);
					CheckSplitError(CreateSegments(ActiveSegment(sizeData), PassiveSegment(start)), canMonoLoadIt: false);
					CheckSplitError(CreateSegments(PassiveSegment(sizeData), ActiveSegment(start)), canMonoLoadIt: false);

					// Mono reads the bytes after segment 1. The other bytes can be in segment 0 and its size doesn't matter.
					foreach (var segment0 in new[] { sizeData, end, [.. end.Skip(1)], new byte[payload.Length * 2] }) {
						byte[] file = [.. CreateSegments(PassiveSegment(segment0), PassiveSegment(start)), .. end];
						CheckSplitError(file, canMonoLoadIt: true);
						CheckSmallModule(file, CLRRuntimeReaderKind.Mono);
						// An engine doesn't load the file if the last segment doesn't end at the end of the data section
						CheckSmallModule(CreateWasmModule([2, .. PassiveSegment(segment0), 1, .. WebcilBuilder.GetLeb128((uint)length), .. payload]));
					}
				}

				// A section without data in the file that is bigger than segment 0
				var bigPayload = AddSections(payload, [[0, 0x900000, 0x100000, 0x80000]]);
				CheckSplitError(CreateSegments(PassiveSegment(sizeData), PassiveSegment(bigPayload)), canMonoLoadIt: true);
				CheckSmallModule(CreateSegments(PassiveSegment(sizeData), PassiveSegment(bigPayload)), CLRRuntimeReaderKind.Mono);
			}
			// A section with data that ends after 4 GB
			var bigSection = (byte[])payload1.Clone();
			LittleEndian.GetBytes(0xFFFFFFF0).CopyTo(bigSection, 32 + (bigSection[8] - 1) * 16 + 8);
			CheckSplitError(CreateSegments(ActiveSegment(bigSection)), canMonoLoadIt: false);
			// The file is truncated: it's not known if there was more data
			byte[] truncated = CreateSegments(PassiveSegment(sizeData), PassiveSegment(sizeData), PassiveSegment(bigSection));
			LittleEndian.GetBytes(0x1000).CopyTo(truncated, truncated.Length - bigSection.Length + 32 + (bigSection[8] - 1) * 16 + 8);
			CheckSmallModule([.. truncated.Take(truncated.Length - 1)]);
			// A section without data
			var noData = WebcilBuilder.CreatePayload(smallImage, version: 1, addRelocations: true);
			int lastSection = 32 + (noData[8] - 1) * 16;
			LittleEndian.GetBytes(0).CopyTo(noData, lastSection + 8);
			LittleEndian.GetBytes(0xFFFFFFFF).CopyTo(noData, lastSection + 12);
			CheckSmallModule(CreateSegments(ActiveSegment(noData)));
		}

		[Fact]
		public void SectionWithDataAfterTheFileIsCut() {
			var payload = (byte[])payload0.Clone();
			// SizeOfRawData of the last section
			int lastSection = 28 + (payload[8] - 1) * 16;
			LittleEndian.GetBytes(0xFFFFFFFF).CopyTo(payload, lastSection + 8);
			foreach (var wrapper in new[] { WebcilWrapper.None, WebcilWrapper.Version0 }) {
				var file = WebcilBuilder.Wrap(payload, wrapper);
				using var peImage = new PEImage(file);
				var section = peImage.ImageSectionHeaders[peImage.ImageSectionHeaders.Count - 1];
				Assert.Equal((uint)file.Length - section.PointerToRawData, section.SizeOfRawData);
			}
			// PointerToRawData
			LittleEndian.GetBytes(0x10000000).CopyTo(payload, lastSection + 8);
			LittleEndian.GetBytes(0x10000000).CopyTo(payload, lastSection + 12);
			using (var peImage = new PEImage(WebcilBuilder.Wrap(payload, WebcilWrapper.Version0))) {
				var section = peImage.ImageSectionHeaders[peImage.ImageSectionHeaders.Count - 1];
				Assert.Equal(0U, section.SizeOfRawData);
				Assert.Equal((FileOffset)0, peImage.ToFileOffset(section.VirtualAddress));
			}
		}

		[Fact]
		public void SectionDataBeforeThePayloadIsAnError() {
			// Mono adds the 32-bit integers, and the address of the data can be before the payload
			const string message = "address of a section's data";
			foreach (var (rawSize, rawPointer) in new[] { (0x200U, 0xFFFFFF00U), (0x200U, 0x80000000U), (0x70000000U, 0x70000000U), (0xF0000000U, 0U) }) {
				foreach (var payload in new[] { payload0, payload1 }) {
					var file = AddSections(payload, [[0x100, 0x1000, rawSize, rawPointer]]);
					Assert.Contains(message, GetError(file), StringComparison.Ordinal);
					Assert.Contains(message, GetError(CreateSegments(PassiveSegment(sizeData), PassiveSegment(file))), StringComparison.Ordinal);
				}
			}
			CheckSmallModule(AddSections(payload0, [[0x100, 0x1000, 0, 0xFFFFFF00]]));
		}

		// Adds sections before the other sections: VirtualSize, VirtualAddress, SizeOfRawData, PointerToRawData
		static byte[] AddSections(byte[] payload, uint[][] sections) {
			int headerSize = payload[4] == 0 ? 28 : 32;
			int count = payload[8], extraSize = sections.Length * 16;
			byte[] newPayload = [
				.. payload.Take(headerSize), .. sections.SelectMany(a => a.SelectMany(b => LittleEndian.GetBytes(b))), .. payload.Skip(headerSize),
			];
			LittleEndian.GetBytes((ushort)(count + sections.Length)).CopyTo(newPayload, 8);
			for (int i = 0; i < count; i++) {
				int offset = headerSize + extraSize + i * 16 + 12;
				LittleEndian.GetBytes(LittleEndian.ToInt32(newPayload, offset) + extraSize).CopyTo(newPayload, offset);
			}
			return newPayload;
		}

		[Fact]
		public void MonoAllowsHeadersAtRvaZero() {
			foreach (var original in new[] { payload0, payload1 }) {
				uint headerRva = LittleEndian.ToUInt32(original, 12);
				uint header, metadataRva, metadata, metadataSize;
				using (var module = ModuleDefMD.Load(original)) {
					header = (uint)module.Metadata.PEImage.ToFileOffset((RVA)headerRva);
					metadataRva = (uint)module.Metadata.ImageCor20Header.Metadata.VirtualAddress;
					metadataSize = module.Metadata.ImageCor20Header.Metadata.Size;
					metadata = (uint)module.Metadata.PEImage.ToFileOffset((RVA)metadataRva);
				}
				// A new section header (0x10 bytes) moves the data
				var headerAtZero = AddSections(original, [[0x48, 0, 0x48, header + 0x10]]);
				LittleEndian.GetBytes(0).CopyTo(headerAtZero, 12);
				var metadataAtZero = AddSections(original, [[metadataSize, 0, metadataSize, metadata + 0x10]]);
				LittleEndian.GetBytes(0).CopyTo(metadataAtZero, (int)header + 0x10 + 8);
				foreach (var payload in new[] { headerAtZero, metadataAtZero }) {
					foreach (var file in new[] { payload, WebcilBuilder.Wrap(payload, WebcilWrapper.Version0) }) {
						CheckSmallModule(file, CLRRuntimeReaderKind.Mono);
						// The CLR doesn't load it
						foreach (var runtime in new CLRRuntimeReaderKind?[] { null, CLRRuntimeReaderKind.CLR }) {
							var message = Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(file, new ModuleCreationOptions { SpecifiedRuntime = runtime })).Message;
							Assert.EndsWith("RVA is 0", message, StringComparison.Ordinal);
						}
					}
				}
				// No section starts at RVA 0
				var noSection = (byte[])original.Clone();
				LittleEndian.GetBytes(0).CopyTo(noSection, 12);
				Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(noSection, new ModuleCreationOptions { SpecifiedRuntime = CLRRuntimeReaderKind.Mono }));
			}
		}

		// Mono doesn't check the size in the .NET header
		[Fact]
		public void MonoIgnoresTheSizeInTheHeader() {
			var payload = (byte[])payload1.Clone();
			int header;
			using (var module = ModuleDefMD.Load(payload))
				header = (int)module.Metadata.PEImage.ToFileOffset((RVA)LittleEndian.ToUInt32(payload, 12));
			LittleEndian.GetBytes(0).CopyTo(payload, header);
			CheckSmallModule(payload, CLRRuntimeReaderKind.Mono);
			Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(payload));
		}

		// The PE image can be created: the runtime is only known when the metadata is created
		static void CheckOverlapError(byte[] file) {
			new PEImage(file).Dispose();
			var message = Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(file)).Message;
			Assert.Contains("Mono don't use the same data", message, StringComparison.Ordinal);
			Assert.Contains("ModuleCreationOptions.Runtime", message, StringComparison.Ordinal);
			Assert.Contains("CLRRuntimeReaderKind.CLR", message, StringComparison.Ordinal);
			Assert.Contains("CLRRuntimeReaderKind.Mono", message, StringComparison.Ordinal);
		}

		// Two sections have the same RVA: Mono uses the first one and the CLR the second one. Only one of them has an entry point,
		// and the timestamp of its first debug directory entry is 1.
		internal static byte[] CreateFileWithTwoSections(int version, bool monoHasEntryPoint) {
			var payload = WebcilBuilder.CreatePayload(smallExeImage, version);
			int section = version == 0 ? 28 : 32;
			uint virtualSize = LittleEndian.ToUInt32(payload, section), rva = LittleEndian.ToUInt32(payload, section + 4);
			uint size = LittleEndian.ToUInt32(payload, section + 8), offset = LittleEndian.ToUInt32(payload, section + 12);
			byte[] data = [.. payload.Skip((int)offset).Take((int)size)];
			var otherData = (byte[])data.Clone();
			LittleEndian.GetBytes(1).CopyTo(data, (int)(LittleEndian.ToUInt32(payload, 20) - rva) + 4);
			LittleEndian.GetBytes(0).CopyTo(otherData, (int)(LittleEndian.ToUInt32(payload, 12) - rva) + 20);
			uint end = (uint)payload.Length + 32;
			// Offset 0 of the first section must be the same: it has a virtual size of 1
			uint[] first = [1, rva, size, monoHasEntryPoint ? end : end + size], second = [virtualSize, rva, size, monoHasEntryPoint ? end + size : end];
			return [.. AddSections(payload, [first, second]), .. data, .. otherData];
		}

		[Fact]
		public void RuntimeSelectsTheSection() {
			foreach (int version in new[] { 0, 1 }) {
				foreach (bool monoHasEntryPoint in new[] { false, true }) {
					var file = CreateFileWithTwoSections(version, monoHasEntryPoint);
					CheckOverlapError(file);
					CheckOverlapError(CreateSegments(PassiveSegment(sizeData), PassiveSegment(file)));
					Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(new PEImage(file)));
					Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(file, new ModuleCreationOptions(new ModuleContext())));
					using (var peImage = new PEImage(file)) {
						Assert.Throws<BadImageFormatException>(() => MetadataFactory.CreateMetadata(peImage));
						Assert.Throws<BadImageFormatException>(() => MetadataFactory.CreateMetadata(peImage, verify: false));
					}

					using var directory = new TempDirectory();
					var path = directory.GetPath("Test.wasm");
					File.WriteAllBytes(path, file);
					foreach (var runtime in new[] { CLRRuntimeReaderKind.CLR, CLRRuntimeReaderKind.Mono }) {
						bool hasEntryPoint = runtime == CLRRuntimeReaderKind.Mono == monoHasEntryPoint;
						void Check(ModuleDefMD module) {
							Assert.Equal(hasEntryPoint ? ModuleKind.Console : ModuleKind.Dll, module.Kind);
							Assert.Equal(hasEntryPoint, module.EntryPoint is not null);
							Assert.Equal(hasEntryPoint, module.Metadata.PEImage.ImageDebugDirectories[0].TimeDateStamp == 1);
							Assert.NotEmpty(module.Find("Program", isReflectionName: true)!.FindMethod("Main")!.Body!.Instructions);
							module.Dispose();
						}
						Check(ModuleDefMD.Load(file, new ModuleCreationOptions(runtime)));
						Check(ModuleDefMD.Load(path, new ModuleCreationOptions { Runtime = runtime }));
						Check(ModuleDefMD.Load(CreateSegments(PassiveSegment(sizeData), PassiveSegment(file)), new ModuleCreationOptions(null, runtime)));
						// The CLR's rule is used before the runtime is known
						var peImage = new PEImage(file);
						Assert.Equal(!monoHasEntryPoint, peImage.ImageDebugDirectories[0].TimeDateStamp == 1);
						Assert.Equal(!monoHasEntryPoint, (peImage.ImageNTHeaders.FileHeader.Characteristics & Characteristics.Dll) == 0);
						Check(ModuleDefMD.Load(peImage, new ModuleCreationOptions(runtime)));

						foreach (bool verify in new[] { false, true }) {
							using var metadata = MetadataFactory.CreateMetadata(new PEImage(file), runtime, verify);
							Assert.Equal(hasEntryPoint, metadata.ImageCor20Header.EntryPointToken_or_RVA != 0);
						}
						using (var metadata = MetadataFactory.CreateMetadata(new PEImage(file), runtime))
							Assert.Equal(hasEntryPoint, metadata.ImageCor20Header.EntryPointToken_or_RVA != 0);
					}
				}
			}
		}

		[Fact]
		public void RuntimeIsOnlySetIfTheCallerSetsIt() {
			var options = new ModuleCreationOptions(new ModuleContext());
			Assert.Equal(CLRRuntimeReaderKind.CLR, options.Runtime);
			Assert.Null(options.SpecifiedRuntime);
			// The other modules of an assembly
			using (var module = ModuleDefMD.Load(payload0, options))
				Assert.Null(module.SpecifiedRuntime);
			options.Runtime = CLRRuntimeReaderKind.CLR;
			Assert.Equal(CLRRuntimeReaderKind.CLR, options.SpecifiedRuntime);
			using (var module = ModuleDefMD.Load(payload0, options))
				Assert.Equal(CLRRuntimeReaderKind.CLR, module.SpecifiedRuntime);
		}

		[Theory]
		[InlineData(1)]
		[InlineData(40)]
		// Mono has no limit, the CLR has (16)
		[InlineData(65000)]
		public void OverlappingSections(int count) {
			foreach (var payload in new[] { payload0, payload1 }) {
				int version = payload[4];
				// They have the RVAs of the first section
				uint rva = LittleEndian.ToUInt32(payload, (version == 0 ? 28 : 32) + 4);
				uint[][] Create(uint virtualSize, uint rawSize) => [.. Enumerable.Repeat(new[] { virtualSize, rva, rawSize, 0U }, count)];

				// The runtimes find no data in these sections: no data, and Mono's 32-bit addition wraps around
				CheckSmallModule(AddSections(payload, Create(0x2000, 0)));
				CheckSmallModule(AddSections(payload, Create(0, 0xFFFFFFFF)));
				CheckSmallModule(AddSections(payload, Create(0, 0U - rva)));
				foreach (uint rawSize in new[] { 0xFFFFFFFF, 0U - rva }) {
					using var module = ModuleDefMD.Load(AddSections(payload, Create(0x2000, rawSize)), new ModuleCreationOptions(CLRRuntimeReaderKind.Mono));
					Assert.Equal("TestAssembly", module.Assembly!.Name);
				}

				// Only Mono uses the data that isn't in the section's virtual size
				foreach (uint virtualSize in new uint[] { 0, 1 }) {
					foreach (uint rawSize in new[] { 0x400U, 0x70000000U }) {
						var file = AddSections(payload, Create(virtualSize, rawSize));
						CheckOverlapError(file);
						if (rawSize != 0x400)
							continue;
						CheckOverlapError(CreateSegments(PassiveSegment(sizeData), PassiveSegment(file)));
						// It has too many segments for Mono
						CheckSmallModule(CreateSegments(PassiveSegment(sizeData), PassiveSegment(sizeData), PassiveSegment(file)));
					}
				}
				// The rest of the section is somewhere else: the result only changes after the virtual size
				uint sectionData = LittleEndian.ToUInt32(payload, (version == 0 ? 28 : 32) + 12) + (uint)count * 16;
				CheckOverlapError(AddSections(payload, [[0x10, rva, 0x10, sectionData], .. Create(1, 0x400)]));
				// It only changes at the start of the real section
				CheckOverlapError(AddSections(payload, [[1, rva - 0x100, 0x500, 0]]));
				// It only changes after the raw data of the first section
				CheckOverlapError(AddSections(payload, [[1, rva, 0x10, LittleEndian.ToUInt32(payload, (version == 0 ? 28 : 32) + 12) + 32], [1, rva, 0x400, 0]]));
				// Both find the same data
				CheckSmallModule(AddSections(payload, [.. Create(1, 0x400).Select(a => new[] { a[0], a[1], a[2], sectionData })]));
				// Both use the first section
				using (var peImage = new PEImage(AddSections(payload, Create(0x400, 0x400))))
					Assert.Equal((FileOffset)8, peImage.ToFileOffset((RVA)rva + 8));
				// It has the RVA but the data isn't in the file: the data of the other section isn't used
				using (var peImage = new PEImage(AddSections(payload, [.. Create(0x400, 0x400).Select(a => new[] { a[0], a[1], a[2], 0x10000000U })])))
					Assert.Equal((FileOffset)0, peImage.ToFileOffset((RVA)rva + 8));
			}
		}

		[Fact]
		public void EverythingCanContinueAfterTheDataOfASection() {
			using var original = new PEImage(smallImage);
			foreach (var payload in new[] { payload0, payload1 }) {
				int section = payload[4] == 0 ? 28 : 32;
				uint rva = LittleEndian.ToUInt32(payload, section + 4), size = LittleEndian.ToUInt32(payload, section + 8), data = LittleEndian.ToUInt32(payload, section + 12);
				// The first section only has the first bytes but it has a bigger virtual size. The .NET header, a method, the metadata
				// or a resource can start there, and the rest of it is the next bytes of the file.
				for (uint rawSize = 4; rawSize < size; rawSize += 4) {
					var file = AddSections(payload, [[size, rva, rawSize, data + 16]]);
					CheckSmallModule(file);
					using var peImage = new PEImage(file);
					Assert.Equal(original.ImageDebugDirectories.Count, peImage.ImageDebugDirectories.Count);
				}
			}
		}

		[Fact]
		public void DataContinuesInTheFileAndNotInTheNextSection() {
			foreach (var payload in new[] { payload0, payload1 }) {
				int section = payload[4] == 0 ? 28 : 32;
				uint rva = LittleEndian.ToUInt32(payload, section + 4), data = LittleEndian.ToUInt32(payload, section + 12);
				using var original = ModuleDefMD.Load(payload);
				uint resource = (uint)original.Metadata.ImageCor20Header.Resources.VirtualAddress - rva;
				uint field = (uint)original.GetTypes().SelectMany(a => a.Fields).Single(a => a.HasFieldRVA).RVA - rva;
				// The data of the first section ends after the size of the resource or after the first bytes of the field. The next
				// section has other data.
				foreach (uint size in new[] { resource + 4, field + 4 }) {
					using var module = ModuleDefMD.Load(AddSections(payload, [[size, rva, size, data + 32], [8, rva + size, 8, 0]]));
					Assert.Equal(resourceData, module.Resources.FindEmbeddedResource("Resource")!.CreateReader().ToArray());
					Assert.Equal(Enumerable.Range(1, 17).Select(a => (byte)a), module.GetTypes().SelectMany(a => a.Fields).Single(a => a.HasFieldRVA).InitialValue);
				}
			}
		}

		[Fact]
		public void OnlyMonoReadsTheBytesAfterTheSegment() {
			foreach (var payload in new[] { payload0, payload1 }) {
				int section = payload[4] == 0 ? 28 : 32;
				uint rva = LittleEndian.ToUInt32(payload, section + 4), data = LittleEndian.ToUInt32(payload, section + 12);
				uint fieldRva, methodRva, resourceRva;
				using (var original = ModuleDefMD.Load(payload)) {
					fieldRva = (uint)original.GetTypes().SelectMany(a => a.Fields).Single(a => a.HasFieldRVA).RVA;
					methodRva = (uint)original.Find("Program", isReflectionName: true)!.FindMethod("Main")!.RVA;
					resourceRva = (uint)original.Metadata.ImageCor20Header.Resources.VirtualAddress;
				}
				// The first bytes of something are the last bytes of the segment. No section has data after the segment.
				byte[] Create(uint itemRva, uint size) {
					var item = payload.Skip((int)(data + itemRva - rva)).ToArray();
					byte[] newPayload = [.. AddSections(payload, [[size, itemRva, size, (uint)payload.Length + 16]]), .. item.Take((int)size)];
					return [.. CreateSegments(PassiveSegment(sizeData), PassiveSegment(newPayload)), .. item.Skip((int)size)];
				}
				foreach (var runtime in new CLRRuntimeReaderKind?[] { null, CLRRuntimeReaderKind.CLR, CLRRuntimeReaderKind.Mono }) {
					bool isMono = runtime == CLRRuntimeReaderKind.Mono;
					var options = new ModuleCreationOptions { SpecifiedRuntime = runtime };
					using (var module = ModuleDefMD.Load(Create(fieldRva, 4), options)) {
						var field = module.GetTypes().SelectMany(a => a.Fields).Single(a => a.HasFieldRVA);
						Assert.Equal(isMono ? Enumerable.Range(1, 17).Select(a => (byte)a) : null, field.InitialValue);
						if (!isMono)
							Assert.Equal(4U, module.Metadata.PEImage.CreateReader(field.RVA).Length);
					}
					using (var module = ModuleDefMD.Load(Create(methodRva, 13), options))
						Assert.Equal(isMono, module.Find("Program", isReflectionName: true)!.FindMethod("Main")!.Body!.Instructions.Count > 1);
					using (var module = ModuleDefMD.Load(Create(resourceRva, 4), options))
						Assert.Equal(isMono, module.Resources.FindEmbeddedResource("Resource")!.CreateReader().Length == resourceData.Length);
				}
				// The section headers
				byte[] file = [.. CreateSegments(PassiveSegment(sizeData), PassiveSegment([.. payload.Take(section + 16)])), .. payload.Skip(section + 16)];
				CheckSplitError(file, canMonoLoadIt: true);
			}
		}

		[Fact]
		public void SectionWithAllDataAfterTheSegmentHasNoData() {
			// Only Mono uses the data, and new PEImage() doesn't know the runtime
			const uint rva = 0x100000;
			var payload = AddSections(payload0, [[16, rva, 16, (uint)payload0.Length + 16 + 8]]);
			byte[] file = [.. CreateSegments(PassiveSegment(sizeData), PassiveSegment(payload)), .. new byte[8], .. Enumerable.Range(1, 16).Select(a => (byte)a)];
			using var peImage = new PEImage(file);
			Assert.Equal(0U, peImage.CreateReader((RVA)rva).Length);
			Assert.Equal(0U, peImage.CreateReader((RVA)rva, 16).Length);
			using var module = ModuleDefMD.Load(file, new ModuleCreationOptions(CLRRuntimeReaderKind.Mono));
			Assert.Equal(Enumerable.Range(1, 16).Select(a => (byte)a), module.ReadDataAt((RVA)rva, 16));
		}

		// The file isn't mapped: the runtimes align the address of the data and not the RVA. The start of the payload is aligned.
		[Theory]
		[InlineData(0U)]
		[InlineData(1U)]
		[InlineData(2U)]
		[InlineData(3U)]
		public void ExceptionHandlersAreAlignedInThePayload(uint rvaAlign) {
			var image = CSharpCompiler.Compile("public class C { public static int M(string s) { try { return int.Parse(s); } catch (System.FormatException) { return -1; } } }").Image;
			foreach (int version in new[] { 0, 1 }) {
				var original = WebcilBuilder.CreatePayload(image, version);
				uint offset, rowOffset;
				using (var module = ModuleDefMD.Load(original)) {
					var method = module.Find("C", isReflectionName: true)!.FindMethod("M")!;
					Assert.Single(method.Body!.ExceptionHandlers);
					offset = (uint)module.Metadata.PEImage.ToFileOffset(method.RVA);
					var table = module.TablesStream.MethodTable;
					rowOffset = (uint)table.StartOffset + (method.Rid - 1) * table.RowSize;
				}
				Assert.Equal(0U, offset & 3);
				// A new section has the method. The size of its header is 0x10 bytes.
				uint rva = 0x100000 + rvaAlign;
				var payload = AddSections(original, [[0x100, rva, 0x100, offset + 0x10]]);
				LittleEndian.GetBytes(rva).CopyTo(payload, (int)rowOffset + 0x10);
				byte[][] files = [
					payload,
					WebcilBuilder.Wrap(payload, WebcilWrapper.Version0),
					WebcilBuilder.Wrap(payload, WebcilWrapper.Version2),
					// The file offset of the payload isn't aligned
					CreateSegments(PassiveSegment(sizeData), PassiveSegment(payload)),
					CreateSegments(PassiveSegment([.. sizeData, 0]), PassiveSegment(payload)),
				];
				foreach (var file in files) {
					using var module = ModuleDefMD.Load(file);
					var method = module.Find("C", isReflectionName: true)!.FindMethod("M")!;
					Assert.Equal((RVA)rva, method.RVA);
					Assert.Equal("System.FormatException", Assert.Single(method.Body!.ExceptionHandlers).CatchType!.FullName);
				}
			}
		}

		[Fact]
		public void NoZerosAfterTheDataOfASection() {
			foreach (var original in new[] { payload0, payload1 }) {
				var payload = original;
				int sections = payload[4] == 0 ? 28 : 32;
				uint rva, data;
				using (var module = ModuleDefMD.Load(payload)) {
					rva = (uint)module.GetTypes().SelectMany(a => a.Fields).Single(a => a.HasFieldRVA).RVA;
					data = rva - LittleEndian.ToUInt32(payload, sections + 4);
				}
				// A new first section ends 4 bytes after the start of the field's data, but its virtual size is bigger
				uint oldData = LittleEndian.ToUInt32(payload, sections + 12);
				var newFile = AddSections(original, [[0x800, rva - data, data + 4, oldData + 16]]);
				using (var module = ModuleDefMD.Load(newFile)) {
					var field = module.GetTypes().SelectMany(a => a.Fields).Single(a => a.HasFieldRVA);
					Assert.Equal(Enumerable.Range(1, 17).Select(a => (byte)a), field.InitialValue);
				}
				// Nothing is after the data of the last section
				var last = AddSections(original, []);
				int lastSection = sections + (last[8] - 1) * 16;
				LittleEndian.GetBytes(0x10000).CopyTo(last, lastSection);
				uint end = LittleEndian.ToUInt32(last, lastSection + 4) + LittleEndian.ToUInt32(last, lastSection + 8);
				using (var module = ModuleDefMD.Load(last)) {
					Assert.NotNull(module.ReadDataAt((RVA)end - 4, 4));
					Assert.Null(module.ReadDataAt((RVA)end - 4, 5));
					Assert.Null(module.ReadDataAt((RVA)end, 1));
					Assert.Null(module.ReadDataAt(0, 1));
				}
				// The code of a method ends after the end of the file
				using (var module = ModuleDefMD.Load(original)) {
					var method = module.Find("Program", isReflectionName: true)!.FindMethod("Main")!;
					Assert.NotEmpty(method.Body!.Instructions);
					int offset = (int)module.Metadata.PEImage.ToFileOffset(method.RVA);
					byte[] cutMethod = [.. AddSections(original, [[0x1000, (uint)method.RVA, 16, (uint)original.Length + 16]]), .. original.Skip(offset).Take(16)];
					using var cutModule = ModuleDefMD.Load(cutMethod);
					Assert.Empty(cutModule.Find("Program", isReflectionName: true)!.FindMethod("Main")!.Body!.Instructions);
				}
				// It's not the data of the next segment
				using (var module = ModuleDefMD.Load(CreateSegments(ActiveSegment(last), PassiveSegment(new byte[100]))))
					Assert.Null(module.ReadDataAt((RVA)end - 4, 5));
			}
		}

		[Fact]
		public void VirtualSizeIsTooSmall() {
			// Mono ignores it
			foreach (uint virtualSize in new uint[] { 0, 1 }) {
				foreach (var original in new[] { payload0, payload1 }) {
					var payload = (byte[])original.Clone();
					for (int i = 0; i < payload[8]; i++)
						LittleEndian.GetBytes(virtualSize).CopyTo(payload, (payload[4] == 0 ? 28 : 32) + i * 16);
					CheckSmallModule(payload);
					using var module = ModuleDefMD.Load(payload);
					var field = module.GetTypes().SelectMany(a => a.Fields).Single(a => a.HasFieldRVA);
					Assert.Equal((byte)1, field.InitialValue![0]);
					// The CLR doesn't, and Mono can't load a file with 3 segments
					Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(CreateSegments(PassiveSegment(sizeData), PassiveSegment(sizeData), PassiveSegment(payload))));
				}
			}
		}

		[Fact]
		public void MoreThan16SectionsCanBeRead() {
			// The CLR has a limit, Mono doesn't
			var sections = new uint[40][];
			for (int i = 0; i < sections.Length; i++)
				sections[i] = new uint[4];
			CheckSmallModule(AddSections(payload0, sections));
		}

		[Fact, Trait(TestCategories.Name, TestCategories.SlowOnEmulatedCpu)]
		public void TruncatedFiles() {
			foreach (var format in new[] { "raw-0", "v0-0", "v1-1-reloc", "v2-1" }) {
				var webcil = Convert(smallImage, format);
				for (int length = 0; length < webcil.Length; length++)
					InvalidFileChecker.ReadAndWrite(webcil, [.. webcil.Take(length)], $"{format}: the first {length} bytes");
			}
		}

		[Fact, Trait(TestCategories.Name, TestCategories.SlowOnEmulatedCpu)]
		public void PatchedHeaders() {
			foreach (var format in new[] { "raw-0", "v0-0", "v1-1-reloc", "v2-1" }) {
				var webcil = Convert(smallImage, format);
				int end;
				using (var peImage = new PEImage(webcil))
					end = (int)peImage.ImageSectionHeaders[peImage.ImageSectionHeaders.Count - 1].EndOffset;
				for (int offset = 0; offset < end; offset++) {
					foreach (byte value in new byte[] { 0, 1, 2, 0x7F, 0x80, 0xFF, (byte)(webcil[offset] ^ 1) }) {
						if (value == webcil[offset])
							continue;
						var patched = (byte[])webcil.Clone();
						patched[offset] = value;
						InvalidFileChecker.ReadAndWrite(webcil, patched, $"{format}: byte 0x{value:X2} at 0x{offset:X}");
					}
				}
			}
		}

		// A module with a native int field that has data
		static byte[] CreateNativeIntFieldImage(bool isILOnly) {
			var created = new dnlib.Tests.Writer.CreatedModule();
			var field = created.AddField("Field", created.Module.CorLibTypes.IntPtr);
			field.Attributes |= FieldAttributes.HasFieldRVA;
			field.InitialValue = [1, 2, 3, 4, 5, 6, 7, 8];
			var image = created.Write();
			if (!isILOnly) {
				using var module = ModuleDefMD.Load(image);
				// ILLibrary and not ILOnly, like in a ReadyToRun file
				LittleEndian.GetBytes(4).CopyTo(image, (int)module.Metadata.ImageCor20Header.StartOffset + 16);
			}
			return image;
		}

		static void CheckPointerSize(byte[] webcil, int pointerSize) {
			using var module = ModuleDefMD.Load(webcil);
			Assert.True(GetPEImage(module).IsWebcil);
			Assert.Equal(Machine.I386, module.Machine);
			Assert.Equal(pointerSize, module.GetPointerSize());
			Assert.Equal(pointerSize, module.GetPointerSize(4));
			Assert.Equal(pointerSize, module.GetPointerSize(8));
			var field = dnlib.Tests.Writer.CreatedModule.GetType(module).FindField("Field")!;
			Assert.Equal((uint)pointerSize, field.GetFieldSize());
			Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }.Take(pointerSize), field.InitialValue!);
		}

		// The native code of a ReadyToRun file is 64-bit if the WebAssembly module has a 64-bit memory
		[Theory]
		[MemberData(nameof(AllFormatsData))]
		public void PointerSizeOfAReadyToRunFile(string format) =>
			CheckPointerSize(Convert(CreateNativeIntFieldImage(isILOnly: false), format), format.EndsWith("-memory64", StringComparison.Ordinal) ? 8 : 4);

		// It's an AnyCPU module: Write() creates a file that can be used by a 32-bit and a 64-bit process
		[Theory]
		[MemberData(nameof(AllFormatsData))]
		public void PointerSizeOfAnILOnlyFileIsNotKnown(string format) {
			using var module = ModuleDefMD.Load(Convert(CreateNativeIntFieldImage(isILOnly: true), format));
			Assert.Equal(8, module.GetPointerSize());
			Assert.Equal(4, module.GetPointerSize(4));
			Assert.Equal(8, dnlib.Tests.Writer.CreatedModule.GetType(module).FindField("Field")!.InitialValue!.Length);
		}

		public static TheoryData<string, byte[], int> MemoryTypes => new() {
			{ "no sections", [], 4 },
			{ "no imports", CreateSection(2, 0), 4 },
			{ "memory32", CreateSection(2, 1, 1, (byte)'m', 1, (byte)'n', 2, 0, 1), 4 },
			{ "memory32 with a maximum", CreateSection(2, 1, 0, 0, 2, 1, 1, 2), 4 },
			{ "memory64", CreateSection(2, 1, 1, (byte)'m', 1, (byte)'n', 2, 4, 1), 8 },
			{ "memory64 with a maximum", CreateSection(2, 1, 0, 0, 2, 5, 1, 2), 8 },
			// Function, table, table with a maximum and a 5 byte minimum, global, tag and memory. All sizes are different.
			{ "memory64 is the last import", CreateSection(2, 6, 0, 0, 0, 0x85, 1, 0, 0, 1, 0x70, 4, 1, 0, 0, 1, 0x70, 1, 0x80, 0x80, 0x80, 0x80, 1, 0x80, 1, 0, 0, 3, 0x7E, 1, 0, 0, 4, 0, 0x85, 1, 0, 0, 2, 4, 1), 8 },
			{ "table64 and memory32", CreateSection(2, 2, 0, 0, 1, 0x70, 4, 1, 0, 0, 2, 0, 1), 4 },
			{ "the first memory is used", CreateSection(2, 2, 0, 0, 2, 0, 1, 0, 0, 2, 4, 1), 4 },
			{ "own memory64", CreateSection(5, 1, 4, 1), 8 },
			{ "own memory32", CreateSection(5, 1, 0, 1), 4 },
			{ "imported table and own memory64", [.. CreateSection(2, 1, 0, 0, 1, 0x70, 0, 1), .. CreateSection(5, 1, 4, 1)], 8 },
			{ "no own memory", CreateSection(5, 0, 4, 1), 4 },
			{ "two import sections", [.. CreateSection(2, 1, 0, 0, 3, 0x7F, 0), .. CreateSection(2, 1, 0, 0, 2, 4, 1)], 8 },
			// Invalid modules can still be read
			{ "import after the end of its section", [2, 3, 1, 0, 0, 2, 4, 1], 4 },
			{ "memory after the end of its section", [5, 1, 1, 4, 1, 0], 4 },
			{ "unknown import", CreateSection(2, 2, 0, 0, 5, 0, 0, 2, 4, 1), 4 },
			{ "name is too long", CreateSection(2, 1, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F, 2, 4, 1), 4 },
			// A function and an import with a name whose size is -8. If the position wrapped around, it would be the position of the
			// function's kind, and the second import would be read 4294967294 times.
			{ "endless loop", CreateSection(2, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F, 0, 0, 0, 0, 0, 0xF8, 0xFF, 0xFF, 0xFF, 0x0F), 4 },
		};

		static byte[] CreateSection(byte id, params byte[] data) => [id, (byte)data.Length, .. data];

		[Theory]
		[MemberData(nameof(MemoryTypes))]
		public void TheMemoryTypeIsReadFromTheWebAssemblyModule(string name, byte[] sections, int pointerSize) {
			Assert.NotNull(name);
			// It has no memory
			var webcil = Convert(CreateNativeIntFieldImage(isILOnly: false), "v1-1");
			CheckPointerSize([.. webcil.Take(8), .. sections, .. webcil.Skip(8)], pointerSize);
		}

		// The first import of every import section has a name that ends at the start of the same big section, and all its other
		// imports are in that section
		[Fact]
		public void ManyImportSectionsWithTheSameImports() {
			const int sections = 60000, imports = 250000, sectionSize = 12;
			var data = new List<byte>();
			for (int i = 0; i < sections; i++) {
				// The id, the size, the number of imports and the size of the module's name: the big section has a 6 byte header
				data.AddRange([2, sectionSize - 2, .. WebcilBuilder.GetLeb128(imports, 5), .. WebcilBuilder.GetLeb128((uint)((sections - i - 1) * sectionSize + 6), 5)]);
			}
			// Two empty names and a function
			data.AddRange([0, .. WebcilBuilder.GetLeb128(imports * 4, 5), .. new byte[imports * 4]]);
			var webcil = Convert(CreateNativeIntFieldImage(isILOnly: false), "v1-1");
			webcil = [.. webcil.Take(8), .. data, .. webcil.Skip(8)];
			// 15,000,000,000 imports if every section can read all of them
			var stopwatch = System.Diagnostics.Stopwatch.StartNew();
			CheckPointerSize(webcil, 4);
			Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), stopwatch.Elapsed.ToString());
		}

		// The import and memory sections are before the data section. What's after it isn't needed.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void TheMemoryTypeOfADamagedFileIsRead(bool isImported) {
			byte[] section = isImported ? CreateSection(2, 1, 0, 0, 2, 4, 1) : CreateSection(5, 1, 4, 1);
			var webcil = Convert(CreateNativeIntFieldImage(isILOnly: false), "v1-1");
			// There's a custom section after the data section
			webcil = [.. webcil.Take(8), .. section, .. webcil.Skip(8)];
			CheckPointerSize(webcil, 8);
			CheckPointerSize([.. webcil.Take(webcil.Length - 1)], 8);
			CheckPointerSize([.. webcil, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], 8);
		}

		// crossgen2 writes ReadyToRun files in this format. See StrippedILBodiesTests, which does the same with a PE file.
		[Theory]
		[InlineData(0x0028U, false)]
		[InlineData(0x0228U, true)]
		public void ReadyToRunFile(uint flags, bool strippedILBodies) {
			// "RTR\0", version 18.5
			byte[] header = [0x52, 0x54, 0x52, 0x00, 18, 0, 5, 0, .. LittleEndian.GetBytes(flags), 0, 0, 0, 0];
			var image = (byte[])smallImage.Clone();
			using (var original = ModuleDefMD.Load(smallImage)) {
				var field = original.GetTypes().SelectMany(a => a.Fields).Single(a => a.HasFieldRVA);
				header.CopyTo(image, (int)original.Metadata.PEImage.ToFileOffset(field.RVA));
				int cor20Header = (int)original.Metadata.ImageCor20Header.StartOffset;
				LittleEndian.GetBytes((uint)field.RVA).CopyTo(image, cor20Header + 64);
				LittleEndian.GetBytes(header.Length).CopyTo(image, cor20Header + 68);
				// ILLibrary and not ILOnly
				LittleEndian.GetBytes(4).CopyTo(image, cor20Header + 16);
			}
			using var module = ModuleDefMD.Load(Convert(image, "v1-1-reloc"));
			Assert.Equal(strippedILBodies, module.HasStrippedILBodies);
			Assert.Equal(ComImageFlags.ILOnly, new ModuleWriterOptions(module).Cor20HeaderOptions.Flags);
			var stream = new MemoryStream();
			module.Write(stream);
			using var written = ModuleDefMD.Load(stream.ToArray());
			Assert.True(written.IsILOnly);
			Assert.False(written.HasStrippedILBodies);
		}
	}
}
