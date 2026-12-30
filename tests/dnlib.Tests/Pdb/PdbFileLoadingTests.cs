// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Writer;
using dnlib.IO;
using dnlib.Tests.IO;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// Where the PDB of a module comes from. By default it's a file in the directory of the module: the file
	/// with the name that's in the module's debug directory, or else the name of the module with the extension
	/// <c>pdb</c>. The options and <c>LoadPdb()</c> take a file name, the bytes of a PDB or a stream. The writer
	/// creates the PDB file next to the file it writes.
	/// </summary>
	public sealed class PdbFileLoadingTests : IDisposable {
		const string Source = @"
public static class Program {
	public static int Main() {
		int value = 5;
		return value - 5;
	}
}
";

		static readonly CompiledAssembly compiled = CSharpCompiler.Compile(Source,
			new CSharpCompilerOptions { PdbKind = PdbKind.Portable, OutputKind = Microsoft.CodeAnalysis.OutputKind.ConsoleApplication, Optimize = false, SourcePath = "/src/Program.cs" });

		// The name of the PDB file that the compiler stored in the PE file
		static string GetPdbNameInTheDebugDirectory(byte[] image) {
			using var peReader = new PEReader(new MemoryStream(image));
			var entry = peReader.ReadDebugDirectory().Single(a => a.Type == DebugDirectoryEntryType.CodeView);
			return peReader.ReadCodeViewDebugDirectoryData(entry).Path;
		}

		readonly TempDirectory directory = new();

		public void Dispose() => directory.Dispose();

		string PathOf(string name) => Path.Combine(directory.Path, name);

		string WriteFile(string name, byte[] content) {
			File.WriteAllBytes(PathOf(name), content);
			return PathOf(name);
		}

		static void AssertHasDebugInfo(ModuleDefMD module) {
			Assert.NotNull(module.PdbState);
			Assert.Equal(PdbFileKind.PortablePDB, module.PdbState.PdbFileKind);
			Assert.Equal("/src/Program.cs", Assert.Single(module.PdbState.Documents).Url);
			var main = module.Find("Program", isReflectionName: true)!.FindMethod("Main")!;
			Assert.Contains(main.Body!.GetSequencePointOfEveryInstruction(), a => a is not null);
			Assert.Contains(main.Body!.Variables, a => a.Name == "value");
		}

		[Fact]
		public void PdbWithTheNameInTheDebugDirectoryIsLoaded() {
			string pdbName = GetPdbNameInTheDebugDirectory(compiled.Image);
			Assert.Equal("TestAssembly.pdb", pdbName);
			string modulePath = WriteFile("Renamed.exe", compiled.Image);
			WriteFile(pdbName, compiled.Pdb!);

			using var module = ModuleDefMD.Load(modulePath);
			AssertHasDebugInfo(module);
		}

		// The CodeView entry of the debug directory: "RSDS", a GUID, the age and then the name of the PDB file,
		// 24 bytes before the name. Returns the file with another size of that data, and another name if
		// newName isn't null (it's written over the start of the old name; it's shorter).
		static byte[] ChangeCodeViewData(int newSize, byte[]? newName = null) {
			var image = (byte[])compiled.Image.Clone();
			using (var peReader = new PEReader(new MemoryStream(compiled.Image))) {
				var entries = peReader.ReadDebugDirectory();
				int index = entries.IndexOf(entries.Single(a => a.Type == DebugDirectoryEntryType.CodeView));
				Assert.True(newSize <= entries[index].DataSize);
				Assert.True(peReader.PEHeaders.TryGetDirectoryOffset(peReader.PEHeaders.PEHeader!.DebugTableDirectory, out int tableOffset));
				// An entry has 28 bytes, the size of its data is at offset 16
				LittleEndian.GetBytes(newSize).CopyTo(image, tableOffset + index * 28 + 16);
				newName?.CopyTo(image, entries[index].DataPointer + CodeViewNameOffset);
			}
			return image;
		}
		const int CodeViewNameOffset = 24;
		const string CodeViewName = "TestAssembly.pdb";

		// Fixed in 0d73bed1: dnlib needed a zero byte after the name. Without it, it read
		// no PDB file at all, also not one that was passed to it. Like System.Reflection.Metadata, the name now
		// ends where the data ends.
		[Fact]
		public void NameInTheDebugDirectoryCanEndWithoutAZeroByte() {
			var image = ChangeCodeViewData(CodeViewNameOffset + CodeViewName.Length);
			Assert.Equal(CodeViewName, GetPdbNameInTheDebugDirectory(image));
			string modulePath = WriteFile("Renamed.exe", image);
			WriteFile(CodeViewName, compiled.Pdb!);

			using (var module = ModuleDefMD.Load(modulePath))
				AssertHasDebugInfo(module);
			using (var module = ModuleDefMD.Load(image, new ModuleCreationOptions { PdbFileOrData = compiled.Pdb, TryToLoadPdbFromDisk = false }))
				AssertHasDebugInfo(module);
		}

		// The size of the CodeView data can be more than 2 GB in a file that is big enough. Without a zero byte, it's no name: it was
		// an exception (an OverflowException in a checked build), so the module couldn't be loaded.
		[Fact]
		public void NameInTheDebugDirectoryWithMoreThan2GBIsNoName() {
			var image = (byte[])compiled.Image.Clone();
			int entryOffset, dataOffset;
			using (var peReader = new PEReader(new MemoryStream(image))) {
				var entries = peReader.ReadDebugDirectory();
				int index = entries.IndexOf(entries.Single(a => a.Type == DebugDirectoryEntryType.CodeView));
				Assert.True(peReader.PEHeaders.TryGetDirectoryOffset(peReader.PEHeaders.PEHeader!.DebugTableDirectory, out int tableOffset));
				entryOffset = tableOffset + index * 28;
				dataOffset = entries[index].DataPointer;
			}
			var codeView = image.Skip(dataOffset).Take(CodeViewNameOffset).ToArray();
			// The size, no RVA, and the file offset
			LittleEndian.GetBytes(0x90000000U).CopyTo(image, entryOffset + 16);
			LittleEndian.GetBytes(0U).CopyTo(image, entryOffset + 20);
			LittleEndian.GetBytes(image.Length).CopyTo(image, entryOffset + 24);
			var factory = new HugeDataReaderFactory(0xA0000000, (byte)'a', (0, image), ((uint)image.Length, codeView));

			using var peImage = new dnlib.PE.PEImage(factory, dnlib.PE.ImageLayout.File, verify: true);
			var context = new dnlib.DotNet.Pdb.PdbReaderContext(peImage, dnlib.DotNet.Pdb.PdbReaderOptions.None);
			Assert.False(context.TryGetCodeViewData(out _, out _, out var name));
			Assert.Null(name);
		}

		// The name ends at the first zero byte, whatever follows it
		[Fact]
		public void BytesAfterTheNameInTheDebugDirectoryAreIgnored() {
			var image = ChangeCodeViewData(CodeViewNameOffset + CodeViewName.Length + 1, [(byte)'x', 0, 0x20, 0xFF]);
			Assert.Equal("x", GetPdbNameInTheDebugDirectory(image));
			string modulePath = WriteFile("Renamed.exe", image);
			WriteFile("x", compiled.Pdb!);

			using var module = ModuleDefMD.Load(modulePath);
			AssertHasDebugInfo(module);
		}

		// No name at all: the PDB file has the name of the module
		[Fact]
		public void DebugDirectoryWithoutANameOfThePdbFile() {
			var image = ChangeCodeViewData(CodeViewNameOffset);
			Assert.Equal("", GetPdbNameInTheDebugDirectory(image));
			string modulePath = WriteFile("Renamed.exe", image);
			WriteFile("Renamed.pdb", compiled.Pdb!);

			using var module = ModuleDefMD.Load(modulePath);
			AssertHasDebugInfo(module);
		}

		// The data ends in the GUID or in the age: without them, dnlib can't know that a PDB file is the
		// module's file, and reads none
		[Theory]
		[InlineData(CodeViewNameOffset - 1)]
		[InlineData(4)]
		[InlineData(1)]
		public void NoPdbIsLoadedIfTheDebugDirectoryHasNoIdOfThePdbFile(int size) {
			var image = ChangeCodeViewData(size);
			string modulePath = WriteFile("Renamed.exe", image);
			WriteFile("Renamed.pdb", compiled.Pdb!);
			WriteFile(CodeViewName, compiled.Pdb!);

			using (var module = ModuleDefMD.Load(modulePath))
				Assert.Null(module.PdbState);
			using (var module = ModuleDefMD.Load(image, new ModuleCreationOptions { PdbFileOrData = compiled.Pdb, TryToLoadPdbFromDisk = false }))
				Assert.Null(module.PdbState);
		}

		// The CodeView entry of the debug directory must start with "RSDS" and its data must be in the file.
		// Else dnlib doesn't know the ID of the PDB file and reads none.
		[Theory]
		[InlineData("another signature")]
		[InlineData("addresses of the data aren't in the file")]
		[InlineData("data ends after the end of the file")]
		public void NoPdbIsLoadedIfTheCodeViewDataIsInvalid(string change) {
			var image = (byte[])compiled.Image.Clone();
			using (var peReader = new PEReader(new MemoryStream(compiled.Image))) {
				var entries = peReader.ReadDebugDirectory();
				int index = entries.IndexOf(entries.Single(a => a.Type == DebugDirectoryEntryType.CodeView));
				Assert.True(peReader.PEHeaders.TryGetDirectoryOffset(peReader.PEHeaders.PEHeader!.DebugTableDirectory, out int tableOffset));
				// An entry has 28 bytes, the size of its data is at offset 16, its RVA at offset 20 and its file offset at offset 24
				int entryOffset = tableOffset + index * 28;
				switch (change) {
				case "another signature": image[entries[index].DataPointer] = (byte)'X'; break;
				case "addresses of the data aren't in the file":
					LittleEndian.GetBytes(0x7FFF0000).CopyTo(image, entryOffset + 20);
					LittleEndian.GetBytes(0x7FFF0000).CopyTo(image, entryOffset + 24);
					break;
				case "data ends after the end of the file": LittleEndian.GetBytes(0x01000000).CopyTo(image, entryOffset + 16); break;
				default: throw new ArgumentException(change);
				}
			}
			string modulePath = WriteFile("TestAssembly.exe", image);
			WriteFile(CodeViewName, compiled.Pdb!);

			using (var module = ModuleDefMD.Load(modulePath))
				Assert.Null(module.PdbState);
			using (var module = ModuleDefMD.Load(image, new ModuleCreationOptions { PdbFileOrData = compiled.Pdb, TryToLoadPdbFromDisk = false }))
				Assert.Null(module.PdbState);
		}

		// Some compilers don't write the RVA of the data (offset 20), only its file offset. The runtime and
		// System.Reflection.Metadata use the file offset.
		[Fact]
		public void DebugDirectoryDataWithoutAnRvaIsReadFromItsFileOffset() {
			var image = (byte[])compiled.Image.Clone();
			using (var peReader = new PEReader(new MemoryStream(compiled.Image))) {
				Assert.True(peReader.PEHeaders.TryGetDirectoryOffset(peReader.PEHeaders.PEHeader!.DebugTableDirectory, out int tableOffset));
				for (int i = 0; i < peReader.ReadDebugDirectory().Length; i++)
					Array.Clear(image, tableOffset + i * 28 + 20, 4);
			}
			string modulePath = WriteFile("TestAssembly.exe", image);
			WriteFile(CodeViewName, compiled.Pdb!);

			using var module = ModuleDefMD.Load(modulePath);
			AssertHasDebugInfo(module);
		}

		// Returns the file with other entries in its debug directory. The data is added to the end of the file.
		static byte[] ReplaceDebugDirectory(params (ushort minorVersion, uint stamp, byte[] data)[] codeViewEntries) {
			using var peReader = new PEReader(new MemoryStream(compiled.Image));
			Assert.True(codeViewEntries.Length <= peReader.ReadDebugDirectory().Length);
			Assert.True(peReader.PEHeaders.TryGetDirectoryOffset(peReader.PEHeaders.PEHeader!.DebugTableDirectory, out int tableOffset));
			var image = compiled.Image.ToList();
			var table = new byte[peReader.ReadDebugDirectory().Length * 28];
			for (int i = 0; i < codeViewEntries.Length; i++) {
				var (minorVersion, stamp, data) = codeViewEntries[i];
				int offset = i * 28;
				LittleEndian.GetBytes(stamp).CopyTo(table, offset + 4);
				LittleEndian.GetBytes(0x0100 | ((uint)minorVersion << 16)).CopyTo(table, offset + 8);
				LittleEndian.GetBytes((int)DebugDirectoryEntryType.CodeView).CopyTo(table, offset + 12);
				LittleEndian.GetBytes(data.Length).CopyTo(table, offset + 16);
				LittleEndian.GetBytes(image.Count).CopyTo(table, offset + 24);
				image.AddRange(data);
			}
			var result = image.ToArray();
			table.CopyTo(result, tableOffset);
			return result;
		}

		// NGEN and crossgen2 add a CodeView entry for the PDB of the native code (eg. System.Linq.ni.pdb), before the
		// module's own entry. dnlib used the first entry and read no PDB.
		// P = the module's entry, marked as portable, W = the same entry without the mark (a converted Windows PDB),
		// N = the entry of the native code's PDB, X = an entry with invalid data
		[Theory]
		[InlineData("P")]
		[InlineData("NP")]
		[InlineData("PN")]
		[InlineData("WP")]
		[InlineData("W")]
		[InlineData("NW")]
		[InlineData("NWX")]
		public void CodeViewEntryOfTheModuleIsUsed(string entries) {
			const ushort PortableMinorVersion = 0x504D;
			byte[] data;
			uint stamp;
			using (var peReader = new PEReader(new MemoryStream(compiled.Image))) {
				var entry = peReader.ReadDebugDirectory().Single(a => a.Type == DebugDirectoryEntryType.CodeView);
				data = [.. compiled.Image.Skip(entry.DataPointer).Take(entry.DataSize)];
				stamp = entry.Stamp;
			}
			var nativeData = (byte[])data.Clone();
			// Another GUID and another name
			nativeData[4] ^= 0xFF;
			nativeData[CodeViewNameOffset] = (byte)'N';
			var image = ReplaceDebugDirectory([.. entries.Select(a => a switch {
				'P' => (PortableMinorVersion, stamp, data),
				'W' => ((ushort)0, stamp, data),
				'N' => ((ushort)0, stamp, nativeData),
				'X' => ((ushort)0, stamp, new byte[data.Length]),
				_ => throw new ArgumentException(entries),
			})]);
			string modulePath = WriteFile("Renamed.exe", image);
			WriteFile(CodeViewName, compiled.Pdb!);

			using (var module = ModuleDefMD.Load(modulePath))
				AssertHasDebugInfo(module);
			using (var module = ModuleDefMD.Load(image, new ModuleCreationOptions { PdbFileOrData = compiled.Pdb, TryToLoadPdbFromDisk = false }))
				AssertHasDebugInfo(module);
		}

		[Fact]
		public void PdbWithTheNameOfTheModuleIsLoaded() {
			string modulePath = WriteFile("Renamed.exe", compiled.Image);
			WriteFile("Renamed.pdb", compiled.Pdb!);

			using var module = ModuleDefMD.Load(modulePath);
			AssertHasDebugInfo(module);
		}

		[Fact]
		public void ModuleWithoutAPdbFileHasNoDebugInfo() {
			string modulePath = WriteFile("Renamed.exe", compiled.Image);
			WriteFile("Other.pdb", compiled.Pdb!);

			using var module = ModuleDefMD.Load(modulePath);
			Assert.Null(module.PdbState);
			Assert.Equal(0, module.Find("Program", isReflectionName: true)!.FindMethod("Main")!.Body!.Variables.Count(a => a.Name == "value"));
		}

		[Fact]
		public void PdbFileIsNotLoadedIfTryToLoadPdbFromDiskIsFalse() {
			string modulePath = WriteFile("TestAssembly.exe", compiled.Image);
			WriteFile("TestAssembly.pdb", compiled.Pdb!);

			using var module = ModuleDefMD.Load(modulePath, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			Assert.Null(module.PdbState);

			// LoadPdb() without a file name looks for the same file
			module.LoadPdb();
			AssertHasDebugInfo(module);
		}

		// A file that isn't a PDB, and an empty file
		[Theory]
		[InlineData(new byte[0])]
		[InlineData(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 })]
		public void FileThatIsNotAPdbIsNotLoaded(byte[] content) {
			string modulePath = WriteFile("TestAssembly.exe", compiled.Image);
			WriteFile("TestAssembly.pdb", content);

			using var module = ModuleDefMD.Load(modulePath);
			Assert.Null(module.PdbState);
		}

		[Fact]
		public void PdbFileOfTheOptionsIsLoaded() {
			string modulePath = WriteFile("TestAssembly.exe", compiled.Image);
			Directory.CreateDirectory(PathOf("symbols"));
			string pdbPath = WriteFile(Path.Combine("symbols", "Some.pdb"), compiled.Pdb!);

			using (var module = ModuleDefMD.Load(modulePath, new ModuleCreationOptions { PdbFileOrData = pdbPath }))
				AssertHasDebugInfo(module);
			using (var module = ModuleDefMD.Load(compiled.Image, new ModuleCreationOptions { PdbFileOrData = pdbPath }))
				AssertHasDebugInfo(module);
			// A file that doesn't exist
			using (var module = ModuleDefMD.Load(modulePath, new ModuleCreationOptions { PdbFileOrData = PathOf("DoesNotExist.pdb") }))
				Assert.Null(module.PdbState);
		}

		// If the file of the options doesn't exist, the PDB file next to the module is still loaded
		[Fact]
		public void PdbNextToTheModuleIsLoadedIfTheFileOfTheOptionsDoesNotExist() {
			string modulePath = WriteFile("TestAssembly.exe", compiled.Image);
			WriteFile("TestAssembly.pdb", compiled.Pdb!);

			using (var module = ModuleDefMD.Load(modulePath, new ModuleCreationOptions { PdbFileOrData = PathOf("DoesNotExist.pdb") }))
				AssertHasDebugInfo(module);
			using (var module = ModuleDefMD.Load(modulePath, new ModuleCreationOptions { PdbFileOrData = PathOf("DoesNotExist.pdb"), TryToLoadPdbFromDisk = false }))
				Assert.Null(module.PdbState);
		}

		// A PDB file that another program has opened without sharing it can't be read, and isn't loaded
		[Fact]
		public void PdbFileThatIsOpenedWithoutSharingIsNotLoaded() {
			Assert.SkipWhen(Type.GetType("Mono.Runtime") is not null, "Mono doesn't lock files on Unix");
			string modulePath = WriteFile("TestAssembly.exe", compiled.Image);
			string pdbPath = WriteFile("TestAssembly.pdb", compiled.Pdb!);

			using (new FileStream(pdbPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
				using var module = ModuleDefMD.Load(modulePath);
				Assert.Null(module.PdbState);
			}
			using (var module = ModuleDefMD.Load(modulePath))
				AssertHasDebugInfo(module);
		}

		// A module without a CodeView entry in its debug directory has no PDB: a PDB that is passed to it isn't read
		[Fact]
		public void PdbIsNotLoadedForAModuleWithoutACodeViewDebugDirectoryEntry() {
			var noPdb = CSharpCompiler.Compile(Source, new CSharpCompilerOptions { PdbKind = PdbKind.None, OutputKind = Microsoft.CodeAnalysis.OutputKind.ConsoleApplication });
			string pdbPath = WriteFile("TestAssembly.pdb", compiled.Pdb!);
			using (var peImage = new dnlib.PE.PEImage(noPdb.Image))
				Assert.DoesNotContain(peImage.ImageDebugDirectories, a => a.Type == dnlib.PE.ImageDebugType.CodeView);

			using var module = ModuleDefMD.Load(noPdb.Image);
			module.LoadPdb(pdbPath);
			Assert.Null(module.PdbState);
			module.LoadPdb(compiled.Pdb!);
			Assert.Null(module.PdbState);
			module.LoadPdb(ByteArrayDataReaderFactory.Create(compiled.Pdb!, filename: null));
			Assert.Null(module.PdbState);
		}

		[Fact]
		public void PdbStreamOfTheOptionsIsLoaded() {
			var options = new ModuleCreationOptions { PdbFileOrData = ByteArrayDataReaderFactory.Create(compiled.Pdb!, filename: null) };

			using var module = ModuleDefMD.Load(compiled.Image, options);
			AssertHasDebugInfo(module);
		}

		public static TheoryData<string> LoadPdbOverloads => ["file name", "bytes", "stream", "file name and options", "bytes and options", "stream and options"];

		[Theory, MemberData(nameof(LoadPdbOverloads))]
		public void PdbCanBeLoadedAfterTheModule(string overload) {
			string pdbPath = WriteFile("Some.pdb", compiled.Pdb!);
			using var module = ModuleDefMD.Load(compiled.Image);
			Assert.Null(module.PdbState);

			switch (overload) {
			case "file name": module.LoadPdb(pdbPath); break;
			case "bytes": module.LoadPdb(compiled.Pdb!); break;
			case "stream": module.LoadPdb(ByteArrayDataReaderFactory.Create(compiled.Pdb!, filename: null)); break;
			case "file name and options": module.LoadPdb(PdbReaderOptions.NoDiaSymReader, pdbPath); break;
			case "bytes and options": module.LoadPdb(PdbReaderOptions.NoDiaSymReader, compiled.Pdb!); break;
			case "stream and options": module.LoadPdb(PdbReaderOptions.NoDiaSymReader, ByteArrayDataReaderFactory.Create(compiled.Pdb!, filename: null)); break;
			default: throw new ArgumentException(overload);
			}

			AssertHasDebugInfo(module);
			// A module has one PDB
			Assert.Throws<InvalidOperationException>(() => module.LoadPdb(compiled.Pdb!));
		}

		[Fact]
		public void PdbThatCanNotBeLoadedLaterIsIgnored() {
			using var module = ModuleDefMD.Load(compiled.Image);
			module.LoadPdb(PathOf("DoesNotExist.pdb"));
			Assert.Null(module.PdbState);
			module.LoadPdb([1, 2, 3, 4, 5, 6, 7, 8]);
			Assert.Null(module.PdbState);
			module.LoadPdb((dnlib.DotNet.Pdb.Symbols.SymbolReader?)null);
			Assert.Null(module.PdbState);
			// No file name is known for a module that was loaded from bytes
			module.LoadPdb();
			Assert.Null(module.PdbState);

			module.LoadPdb(compiled.Pdb!);
			AssertHasDebugInfo(module);
		}

		// The files of a module that was disposed can be deleted (Windows doesn't delete a file that's open)
		[Fact]
		public void DisposedModuleHasClosedItsPdbFile() {
			string modulePath = WriteFile("TestAssembly.exe", compiled.Image);
			string pdbPath = WriteFile("TestAssembly.pdb", compiled.Pdb!);

			using (var module = ModuleDefMD.Load(modulePath))
				AssertHasDebugInfo(module);

			File.Delete(pdbPath);
			File.Delete(modulePath);
			Assert.False(File.Exists(pdbPath));
			Assert.False(File.Exists(modulePath));
		}

		[Fact]
		public void APdbFileNextToTheWrittenFileIsLoaded() {
			string writtenPath = PathOf("Written.exe");
			using (var module = RoundTrip.LoadWithPdb(compiled.Image, compiled.Pdb!))
				module.Write(writtenPath, new ModuleWriterOptions(module) { WritePdb = true, PdbFileName = PathOf("Written.pdb") });

			Assert.True(File.Exists(PathOf("Written.pdb")));
			Assert.Equal(PathOf("Written.pdb"), GetPdbNameInTheDebugDirectory(File.ReadAllBytes(writtenPath)));
			using (var written = ModuleDefMD.Load(writtenPath))
				AssertHasDebugInfo(written);
			Assert.Equal(new[] { "Written.exe", "Written.pdb" }, Directory.GetFiles(directory.Path).Select(Path.GetFileName).OrderBy(a => a).ToArray());
		}

		[Fact]
		public void WriterCreatesThePdbFileOfTheOptions() {
			string writtenPath = PathOf("Written.exe");
			string pdbPath = PathOf("Symbols.pdb");
			using (var module = RoundTrip.LoadWithPdb(compiled.Image, compiled.Pdb!)) {
				var options = new ModuleWriterOptions(module) { WritePdb = true, PdbFileName = pdbPath, PdbFileNameInDebugDirectory = "InDebugDirectory.pdb" };
				module.Write(writtenPath, options);
			}

			Assert.True(File.Exists(pdbPath));
			Assert.False(File.Exists(PathOf("Written.pdb")));
			Assert.Equal("InDebugDirectory.pdb", GetPdbNameInTheDebugDirectory(File.ReadAllBytes(writtenPath)));
			// Neither "InDebugDirectory.pdb" nor "Written.pdb" exists
			using (var written = ModuleDefMD.Load(writtenPath))
				Assert.Null(written.PdbState);
			using (var written = ModuleDefMD.Load(writtenPath, new ModuleCreationOptions { PdbFileOrData = pdbPath }))
				AssertHasDebugInfo(written);
		}

		// No PDB file is created if the module has no debug info or if WritePdb isn't set
		[Fact]
		public void WriterCreatesNoPdbFileWithoutDebugInfo() {
			using (var module = ModuleDefMD.Load(compiled.Image))
				module.Write(PathOf("NoDebugInfo.exe"), new ModuleWriterOptions(module) { WritePdb = true });
			using (var module = RoundTrip.LoadWithPdb(compiled.Image, compiled.Pdb!))
				module.Write(PathOf("NoWritePdb.exe"));

			Assert.Equal(new[] { "NoDebugInfo.exe", "NoWritePdb.exe" }, Directory.GetFiles(directory.Path).Select(Path.GetFileName).OrderBy(a => a).ToArray());
		}
	}

	// The tests change the current directory
	[Collection(Examples.CurrentDirectoryCollection.Name)]
	public sealed class PdbFileNameWithADriveTests : IDisposable {
		readonly TempDirectory directory = new();
		readonly string oldCurrentDirectory = Environment.CurrentDirectory;

		public void Dispose() {
			Environment.CurrentDirectory = oldCurrentDirectory;
			directory.Dispose();
		}

		// Windows: the debug directory's "C:Dbg.pdb" is Dbg.pdb in the current directory of drive C:. Only its name is
		// used, the file next to the module is read.
		[Fact]
		public void ADriveInThePdbNameIsNotUsed() {
			Assert.SkipUnless(Path.DirectorySeparatorChar == '\\', "A drive-relative path is a Windows path");
			var compiled = CSharpCompiler.Compile("public class C { }", new CSharpCompilerOptions { PdbKind = PdbKind.Portable, SourcePath = "/src/C.cs" });
			var name = directory.Path.Substring(0, 2) + "Dbg.pdb\0";
			Assert.Equal(':', name[1]);
			var image = (byte[])compiled.Image.Clone();
			using (var peReader = new PEReader(new MemoryStream(compiled.Image))) {
				var entry = peReader.ReadDebugDirectory().Single(a => a.Type == DebugDirectoryEntryType.CodeView);
				System.Text.Encoding.ASCII.GetBytes(name).CopyTo(image, entry.DataPointer + 24);
			}
			var moduleDir = Path.Combine(directory.Path, "module");
			var otherDir = Path.Combine(directory.Path, "other");
			Directory.CreateDirectory(moduleDir);
			Directory.CreateDirectory(otherDir);
			var modulePath = Path.Combine(moduleDir, "M.dll");
			File.WriteAllBytes(modulePath, image);
			File.WriteAllBytes(Path.Combine(moduleDir, "Dbg.pdb"), compiled.Pdb!);
			File.WriteAllBytes(Path.Combine(otherDir, "Dbg.pdb"), new byte[100]);
			Environment.CurrentDirectory = otherDir;
			using var module = ModuleDefMD.Load(modulePath);
			Assert.Equal("/src/C.cs", Assert.Single(module.PdbState!.Documents).Url);
		}
	}
}
