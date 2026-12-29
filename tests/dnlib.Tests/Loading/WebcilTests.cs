// dnlib: See LICENSE.txt for more info

using System;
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
				}
				using (var module = ModuleDefMD.Load(Convert(smallExeImage, format))) {
					Assert.Equal(ModuleKind.Console, module.Kind);
					Assert.Equal("Main", module.EntryPoint!.Name);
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
				// The size of segment 0 is too big, and it has too many bits or bytes
				[2, 1, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F, 1, 0],
				[2, 1, 0x80, 0x80, 0x80, 0x80, 0x10, 1, 0],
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

		[Fact]
		public void SectionWithDataAfterThePayloadIsCut() {
			var payload = WebcilBuilder.CreatePayload(smallImage, version: 0);
			// SizeOfRawData of the last section
			int lastSection = 28 + (payload[8] - 1) * 16;
			LittleEndian.GetBytes(0xFFFFFFFF).CopyTo(payload, lastSection + 8);
			using (var peImage = new PEImage(WebcilBuilder.Wrap(payload, WebcilWrapper.Version0))) {
				var section = peImage.ImageSectionHeaders[peImage.ImageSectionHeaders.Count - 1];
				Assert.Equal((uint)payload.Length - LittleEndian.ToUInt32(payload, lastSection + 12), section.SizeOfRawData);
			}
			// PointerToRawData
			LittleEndian.GetBytes(0xFFFFFFFF).CopyTo(payload, lastSection + 12);
			using (var peImage = new PEImage(WebcilBuilder.Wrap(payload, WebcilWrapper.Version0))) {
				var section = peImage.ImageSectionHeaders[peImage.ImageSectionHeaders.Count - 1];
				Assert.Equal(0U, section.SizeOfRawData);
				Assert.Equal(0U, section.VirtualSize);
				Assert.Equal((FileOffset)0, peImage.ToFileOffset(section.VirtualAddress));
			}
		}

		[Fact]
		public void MoreThan16SectionsCanBeRead() {
			// The CLR has a limit, Mono doesn't
			var payload = WebcilBuilder.CreatePayload(smallImage, version: 0);
			int count = payload[8];
			const int extraSections = 40;
			var newPayload = payload.Take(28 + count * 16).Concat(new byte[extraSections * 16]).Concat(payload.Skip(28 + count * 16)).ToArray();
			newPayload[8] = (byte)(count + extraSections);
			for (int i = 0; i < count; i++) {
				int offset = 28 + i * 16 + 12;
				LittleEndian.GetBytes(LittleEndian.ToInt32(newPayload, offset) + extraSections * 16).CopyTo(newPayload, offset);
			}
			using var original = ModuleDefMD.Load(payload);
			using var module = ModuleDefMD.Load(newPayload);
			ModuleComparer.AssertEqual(original, module);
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
