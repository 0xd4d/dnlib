// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Writer;
using dnlib.PE;
using dnlib.Tests.Loading;
using dnlib.TestUtils;
using dnlib.TestUtils.Dumping;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// A Webcil file has the debug directory of the PE file, so it can have an embedded PDB or a PDB file. The file offsets in
	/// the debug directory are relative to the start of the Webcil payload, which is usually in a WebAssembly module.
	/// </summary>
	public class WebcilPdbTests {
		const string Source = @"
public static class Program {
	public static int Main() {
		int value = 0;
		for (int i = 0; i < 4; i++)
			value += i;
		return value;
	}
}
";
		static CompiledAssembly Compile(PdbKind pdbKind, string constant = "4") =>
			CSharpCompiler.Compile(Source.Replace("i < 4", "i < " + constant), new CSharpCompilerOptions { PdbKind = pdbKind, OutputKind = Microsoft.CodeAnalysis.OutputKind.ConsoleApplication, Optimize = false, SourcePath = "/src/Program.cs" });

		static readonly CompiledAssembly portable = Compile(PdbKind.Portable);
		static readonly CompiledAssembly embedded = Compile(PdbKind.Embedded);

		public static TheoryData<string> AllFormatsData => WebcilTests.AllFormatsData;

		static void AssertSameDebugInfo(ModuleDefMD original, ModuleDefMD module) {
			Assert.NotNull(original.PdbState);
			Assert.NotNull(module.PdbState);
			module.Characteristics = original.Characteristics;
			module.DllCharacteristics = original.DllCharacteristics;
			ModuleComparer.AssertEqual(original, module, new ModuleDumpOptions { Pdb = true });
		}

		[Theory]
		[MemberData(nameof(AllFormatsData))]
		public void DebugDirectoryIsTheSameAsInThePEFile(string format) {
			foreach (var image in new[] { portable.Image, embedded.Image }) {
				var webcil = WebcilTests.Convert(image, format);
				using var originalPEImage = new PEImage(image);
				using var peImage = new PEImage(webcil);
				Assert.NotEmpty(originalPEImage.ImageDebugDirectories);
				Assert.Equal(originalPEImage.ImageDebugDirectories.Count, peImage.ImageDebugDirectories.Count);
				for (int i = 0; i < peImage.ImageDebugDirectories.Count; i++) {
					var expected = originalPEImage.ImageDebugDirectories[i];
					var entry = peImage.ImageDebugDirectories[i];
					Assert.Equal(expected.Type, entry.Type);
					Assert.Equal(expected.TimeDateStamp, entry.TimeDateStamp);
					Assert.Equal(expected.MajorVersion, entry.MajorVersion);
					Assert.Equal(expected.MinorVersion, entry.MinorVersion);
					Assert.Equal(expected.SizeOfData, entry.SizeOfData);
					Assert.Equal(expected.AddressOfRawData, entry.AddressOfRawData);
					// Both addresses are the same data
					Assert.Equal(peImage.ToFileOffset(entry.AddressOfRawData), entry.PointerToRawData);
					Assert.Equal(
						image.Skip((int)expected.PointerToRawData).Take((int)expected.SizeOfData),
						webcil.Skip((int)entry.PointerToRawData).Take((int)entry.SizeOfData));
				}
			}
		}

		[Theory]
		[MemberData(nameof(AllFormatsData))]
		public void EmbeddedPdbIsLoaded(string format) {
			using var original = ModuleDefMD.Load(embedded.Image);
			using var module = ModuleDefMD.Load(WebcilTests.Convert(embedded.Image, format));
			Assert.Equal(PdbFileKind.EmbeddedPortablePDB, module.PdbState!.PdbFileKind);
			AssertSameDebugInfo(original, module);
		}

		[Theory]
		[MemberData(nameof(AllFormatsData))]
		public void PdbFileIsLoaded(string format) {
			var webcil = WebcilTests.Convert(portable.Image, format);
			using var original = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!);
			using (var module = RoundTrip.LoadWithPdb(webcil, portable.Pdb!))
				AssertSameDebugInfo(original, module);

			// The name of the module, and the name in the debug directory
			foreach (var pdbName in new[] { "Renamed.pdb", "TestAssembly.pdb" }) {
				using var directory = new TempDirectory();
				File.WriteAllBytes(directory.GetPath("Renamed.wasm"), webcil);
				File.WriteAllBytes(directory.GetPath(pdbName), portable.Pdb!);
				using var module = ModuleDefMD.Load(directory.GetPath("Renamed.wasm"));
				AssertSameDebugInfo(original, module);
			}
		}

		[Fact]
		public void PdbFileOfAnotherModuleIsNotLoaded() {
			using var module = ModuleDefMD.Load(WebcilTests.Convert(portable.Image, "v0-0"), new ModuleCreationOptions {
				PdbFileOrData = Compile(PdbKind.Portable, constant: "5").Pdb,
				TryToLoadPdbFromDisk = false,
			});
			Assert.Null(module.PdbState);
		}

		// The entries' file offset is wrong, or is only in the file and not in the payload: AddressOfRawData is used
		[Theory]
		[InlineData(0U)]
		[InlineData(1U)]
		[InlineData(0x7FFFFFFFU)]
		[InlineData(0xFFFFFFF0U)]
		public void WrongFileOffsetOfTheDebugData(uint pointer) {
			var webcil = WebcilTests.Convert(embedded.Image, "v0-0");
			using (var peImage = new PEImage(webcil)) {
				foreach (var entry in peImage.ImageDebugDirectories)
					LittleEndian.GetBytes(pointer).CopyTo(webcil, (int)entry.StartOffset + 0x18);
			}
			using (var peImage = new PEImage(webcil)) {
				if (pointer != 1)
					Assert.All(peImage.ImageDebugDirectories, a => Assert.Equal(0U, (uint)a.PointerToRawData));
			}
			using var original = ModuleDefMD.Load(embedded.Image);
			using var module = ModuleDefMD.Load(webcil);
			AssertSameDebugInfo(original, module);
		}

		[Fact]
		public void PdbFileWithAFingerprintIsFound() {
			// The file names of a published WebAssembly app
			using var directory = new TempDirectory();
			var path = directory.GetPath("Renamed.z6qijwf690.wasm");
			File.WriteAllBytes(path, WebcilTests.Convert(portable.Image, "v0-0"));
			// The PDB file of another build is first
			File.WriteAllBytes(directory.GetPath("TestAssembly.0a1b2c3d4e.pdb"), Compile(PdbKind.Portable, "5").Pdb!);
			using (var module = ModuleDefMD.Load(path))
				Assert.Null(module.PdbState);
			File.WriteAllBytes(directory.GetPath("TestAssembly.bn4l5b377n.pdb"), portable.Pdb!);
			using (var original = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!))
			using (var module = ModuleDefMD.Load(path))
				AssertSameDebugInfo(original, module);
			// An old PDB file with the normal name
			File.WriteAllBytes(directory.GetPath("TestAssembly.pdb"), Compile(PdbKind.Portable, "5").Pdb!);
			using (var original = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!))
			using (var module = ModuleDefMD.Load(path))
				AssertSameDebugInfo(original, module);
			// Only if it's a Webcil file
			var dllPath = directory.GetPath("Renamed.z6qijwf690.dll");
			File.WriteAllBytes(dllPath, portable.Image);
			using (var module = ModuleDefMD.Load(dllPath))
				Assert.Null(module.PdbState);
		}

		[Fact]
		public void PdbFileWithTheNormalNameIsFirst() {
			using var directory = new TempDirectory();
			var path = directory.GetPath("TestAssembly.z6qijwf690.wasm");
			File.WriteAllBytes(path, WebcilTests.Convert(portable.Image, "v0-0"));
			// Two PDB files with the ID of the module, the documents have different names
			File.WriteAllBytes(directory.GetPath("TestAssembly.pdb"), portable.Pdb!);
			File.WriteAllBytes(directory.GetPath("TestAssembly.0a1b2c3d4e.pdb"), ReplaceDocumentName(portable.Pdb!));
			using (var module = ModuleDefMD.Load(path))
				Assert.Equal("/src/Program.cs", Assert.Single(module.PdbState!.Documents).Url);
			File.Delete(directory.GetPath("TestAssembly.pdb"));
			using (var module = ModuleDefMD.Load(path))
				Assert.Equal("/src/Xrogram.cs", Assert.Single(module.PdbState!.Documents).Url);
		}

		static byte[] ReplaceDocumentName(byte[] pdb) {
			var name = System.Text.Encoding.ASCII.GetBytes("Program.cs");
			var result = (byte[])pdb.Clone();
			int count = 0;
			for (int i = 0; i + name.Length <= result.Length; i++) {
				if (result.Skip(i).Take(name.Length).SequenceEqual(name)) {
					result[i] = (byte)'X';
					count++;
				}
			}
			Assert.Equal(1, count);
			return result;
		}

		[Fact]
		public void WrittenFileHasTheDebugInfo() {
			using var original = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!);
			using (var module = RoundTrip.LoadWithPdb(WebcilTests.Convert(portable.Image, "v2-1"), portable.Pdb!)) {
				var written = RoundTrip.WriteWithPortablePdb(module);
				using var writtenModule = RoundTrip.LoadWithPdb(written.Image, written.Pdb!);
				AssertSameDebugInfo(original, writtenModule);
			}

			using var originalEmbedded = ModuleDefMD.Load(embedded.Image);
			using (var module = ModuleDefMD.Load(WebcilTests.Convert(embedded.Image, "v0-1"))) {
				var stream = new MemoryStream();
				module.Write(stream, new ModuleWriterOptions(module) { WritePdb = true });
				using var writtenModule = ModuleDefMD.Load(stream.ToArray());
				Assert.Equal(PdbFileKind.EmbeddedPortablePDB, writtenModule.PdbState!.PdbFileKind);
				AssertSameDebugInfo(originalEmbedded, writtenModule);
			}
		}

		[Fact]
		public void PdbChecksumIsWrittenIfTheOriginalFileHasIt() {
			using var original = ModuleDefMD.Load(portable.Image);
			using var module = ModuleDefMD.Load(WebcilTests.Convert(portable.Image, "v0-0"));
			var expected = new ModuleWriterOptions(original);
			var options = new ModuleWriterOptions(module);
			Assert.NotEqual(PdbWriterOptions.None, options.PdbOptions & PdbWriterOptions.PdbChecksum);
			Assert.Equal(expected.PdbOptions, options.PdbOptions);
			Assert.Equal(expected.PdbChecksumAlgorithm, options.PdbChecksumAlgorithm);
		}
	}
}
