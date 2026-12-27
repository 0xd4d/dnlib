// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.IO;
using dnlib.PE;
using dnlib.Tests.IO;
using dnlib.TestUtils;
using dnlib.W32Resources;
using Xunit;

namespace dnlib.Tests.Win32Resources {
	/// <summary>
	/// Win32 resources are the resources of native programs: version info, manifest, icons. They're a tree of
	/// directories with 3 levels (type, name, language). What dnlib writes is read by <see cref="PEWin32Resources"/>.
	/// </summary>
	public class Win32ResourcesTests {
		const string Source = "public class Program { public static void Main() { } }";
		// The C# compiler can add a version resource (type 16), and a manifest (type 24) if it's an EXE
		static readonly Lazy<byte[]> compiledExe = new(() =>
			CSharpCompiler.Compile(Source, new CSharpCompilerOptions { OutputKind = Microsoft.CodeAnalysis.OutputKind.ConsoleApplication, Win32Resources = true }).Image);

		const int versionType = 16;
		const int manifestType = 24;

		static string[] GetPaths(byte[] image) => [.. PEWin32Resources.Read(image).Select(a => a.Path)];

		static byte[] Write(ModuleDef module, Action<ModuleWriterOptions>? changeOptions = null) {
			var options = new ModuleWriterOptions(module);
			changeOptions?.Invoke(options);
			var stream = new MemoryStream();
			module.Write(stream, options);
			return stream.ToArray();
		}

		static ResourceData CreateData(ResourceName language, byte[] data) =>
			new(language, ByteArrayDataReaderFactory.Create(data, filename: null), 0, (uint)data.Length);

		// Adds a resource to the tree and creates its type and name directories if they don't exist
		static void Add(ResourceDirectory root, ResourceName type, ResourceName name, ResourceData data) {
			var typeDirectory = root.FindDirectory(type);
			if (typeDirectory is null)
				root.Directories.Add(typeDirectory = new ResourceDirectoryUser(type));
			var nameDirectory = typeDirectory.FindDirectory(name);
			if (nameDirectory is null)
				typeDirectory.Directories.Add(nameDirectory = new ResourceDirectoryUser(name));
			nameDirectory.Data.Add(data);
		}

		[Fact]
		public void CompilersResourcesAreRead() {
			Assert.Equal(new[] { "16/1/0", "24/1/0" }, GetPaths(compiledExe.Value));
			var expected = PEWin32Resources.Read(compiledExe.Value);

			using var module = ModuleDefMD.Load(compiledExe.Value);
			var resources = module.Win32Resources!;
			Assert.Equal(new[] { versionType, manifestType }, resources.Root!.Directories.Select(a => a.Name.Id));
			var version = resources.Find(versionType, 1, 0)!;
			Assert.Equal(expected[0].Data, version.CreateReader().ToArray());
			var manifest = module.FindWin32ResourceData(manifestType, 1, 0)!;
			Assert.Equal(expected[1].Data, manifest.CreateReader().ToArray());
			Assert.Contains("<assembly", System.Text.Encoding.UTF8.GetString(manifest.CreateReader().ToArray()), StringComparison.Ordinal);

			Assert.Null(resources.Find(3));
			Assert.Null(resources.Find(versionType, 2));
			Assert.Null(resources.Find(versionType, 1, 1033));
		}

		// Windows doesn't use the size of the resources in the data directory
		[Theory]
		[InlineData(0U)]
		[InlineData(0x18U)]
		[InlineData(0x7FFFFFFFU)]
		public void TheSizeInTheDataDirectoryIsIgnored(uint size) {
			var expected = PEWin32Resources.Read(compiledExe.Value);
			var image = (byte[])compiledExe.Value.Clone();
			using (var peImage = new PEImage(image)) {
				// PE32: the third data directory
				Assert.Equal(0x10B, peImage.ImageNTHeaders.OptionalHeader.Magic);
				LittleEndian.GetBytes(size).CopyTo(image, (int)peImage.ImageNTHeaders.OptionalHeader.StartOffset + 96 + 2 * 8 + 4);
			}

			using var module = ModuleDefMD.Load(image);
			Assert.Equal(expected.Select(a => a.Data), new[] { versionType, manifestType }.Select(a => module.FindWin32ResourceData(a, 1, 0)!.CreateReader().ToArray()));
		}

		[Fact]
		public void ResourcesSurviveAWrite() {
			var expected = PEWin32Resources.Read(compiledExe.Value);
			using var module = ModuleDefMD.Load(compiledExe.Value);
			var written = PEWin32Resources.Read(Write(module));

			Assert.Equal(expected.Select(a => a.Path), written.Select(a => a.Path));
			Assert.Equal(expected.Select(a => a.Data), written.Select(a => a.Data));
			Assert.Equal(expected.Select(a => a.CodePage), written.Select(a => a.CodePage));
		}

		// Fixed in this commit: the resources are aligned by RVA. If FileAlignment is less than 4, their file offset
		// doesn't have to be 4-byte aligned (it was the error "Chunk alignment is too big").
		[Theory]
		[InlineData(1U)]
		[InlineData(2U)]
		public void ResourcesSurviveAWriteWithASmallFileAlignment(uint fileAlignment) {
			var expected = PEWin32Resources.Read(compiledExe.Value);
			using var module = ModuleDefMD.Load(compiledExe.Value);
			var image = Write(module, options => options.PEHeadersOptions.FileAlignment = fileAlignment);
			var written = PEWin32Resources.Read(image);
			Assert.Equal(expected.Select(a => a.Path), written.Select(a => a.Path));
			Assert.Equal(expected.Select(a => a.Data), written.Select(a => a.Data));
			using var writtenModule = ModuleDefMD.Load(image);
			Assert.Equal(expected.Select(a => a.Data), new[] { versionType, manifestType }.Select(a => writtenModule.FindWin32ResourceData(a, 1, 0)!.CreateReader().ToArray()));
		}

		[Fact]
		public void NoWin32ResourcesOptionRemovesThem() {
			using var module = ModuleDefMD.Load(compiledExe.Value);
			Assert.Empty(PEWin32Resources.Read(Write(module, options => options.NoWin32Resources = true)));
		}

		[Fact]
		public void ResourcesInTheOptionsReplaceTheModulesResources() {
			var newResources = new Win32ResourcesUser { Root = new ResourceDirectoryUser(0) };
			Add(newResources.Root, 10, "CUSTOM", CreateData(1033, [1, 2, 3]));
			using var module = ModuleDefMD.Load(compiledExe.Value);
			var written = PEWin32Resources.Read(Write(module, options => options.Win32Resources = newResources));

			var resource = Assert.Single(written);
			Assert.Equal("10/\"CUSTOM\"/1033", resource.Path);
			Assert.Equal(new byte[] { 1, 2, 3 }, resource.Data);
		}

		// Windows finds a resource with a binary search: in every directory, the entries with a name come first,
		// sorted by name, then the entries with an ID, sorted by ID
		[Fact]
		public void DirectoryEntriesAreSortedNamesFirst() {
			using var module = ModuleDefMD.Load(compiledExe.Value);
			var root = module.Win32Resources!.Root!;
			Add(root, 3, 2, CreateData(0, [1]));
			Add(root, 3, 1, CreateData(1033, [2]));
			Add(root, 3, 1, CreateData(1031, [3]));
			Add(root, 3, "ZNAME", CreateData(0, [4]));
			Add(root, 3, "ANAME", CreateData(0, [5]));
			Add(root, "TYPENAME", 1, CreateData(0, [6]));

			var written = Write(module);

			Assert.Equal(new[] {
					"\"TYPENAME\"/1/0",
					"3/\"ANAME\"/0",
					"3/\"ZNAME\"/0",
					"3/1/1031",
					"3/1/1033",
					"3/2/0",
					"16/1/0",
					"24/1/0",
				}, GetPaths(written));
			using var writtenModule = ModuleDefMD.Load(written);
			Assert.Equal(new byte[] { 5 }, writtenModule.FindWin32ResourceData(3, "ANAME", 0)!.CreateReader().ToArray());
		}

		// Fixed in b57bea79: the names were compared with the rules of the current culture, so the order
		// depended on the computer's language. In Turkish, "i" and "I" aren't the same letter.
		[Fact]
		public void OrderOfNamesDoesNotDependOnTheCulture() {
			static byte[] WriteWithCulture(string cultureName) {
				var oldCulture = CultureInfo.CurrentCulture;
				CultureInfo.CurrentCulture = new CultureInfo(cultureName);
				try {
					using var module = ModuleDefMD.Load(compiledExe.Value);
					var root = module.Win32Resources!.Root!;
					foreach (var name in new[] { "TITLE", "TIP", "Tj", "T_", "ti", "tI" })
						Add(root, 3, name, CreateData(0, [1]));
					return Write(module);
				}
				finally {
					CultureInfo.CurrentCulture = oldCulture;
				}
			}

			Assert.Equal(GetPaths(WriteWithCulture("en-US")), GetPaths(WriteWithCulture("tr-TR")));
		}

		// Windows uppercases the name it searches for, but not the names in the file, and compares their chars. The entries
		// were sorted by their upper case names, so Windows didn't find ZED: it's after abc if the case is ignored.
		[Fact]
		public void NamesAreSortedByTheirCharsAndNotByTheirUpperCaseChars() {
			using var module = ModuleDefMD.Load(compiledExe.Value);
			var root = module.Win32Resources!.Root!;
			foreach (var name in new[] { "abc", "ZED", "Ab", "AC", "A_" })
				Add(root, 3, name, CreateData(0, [1]));

			var written = GetPaths(Write(module)).Where(a => a.StartsWith("3/", StringComparison.Ordinal));

			Assert.Equal(new[] { "3/\"AC\"/0", "3/\"A_\"/0", "3/\"Ab\"/0", "3/\"ZED\"/0", "3/\"abc\"/0" }, written);
		}

		// Fixed in bd1e676b: entries with the same name or the same ID aren't valid,
		// but they were written in another order every time
		[Fact]
		public void EntriesWithTheSameNameKeepTheirOrder() {
			const int count = 40;
			using var module = ModuleDefMD.Load(compiledExe.Value);
			var typeDirectory = new ResourceDirectoryUser(3);
			module.Win32Resources!.Root!.Directories.Add(typeDirectory);
			for (int i = 0; i < count; i++) {
				var nameDirectory = new ResourceDirectoryUser("SAME");
				nameDirectory.Data.Add(CreateData(0, [(byte)i]));
				typeDirectory.Directories.Add(nameDirectory);
			}

			var written = PEWin32Resources.Read(Write(module)).Where(a => a.Path.StartsWith("3/", StringComparison.Ordinal)).ToList();

			Assert.Equal(Enumerable.Range(0, count), written.Select(a => (int)a.Data[0]));
		}

		// Fixed in bb32c99a: the reader creates a ResourceData for every entry, and the writer wrote the data
		// of each of them. A small file whose entries all use the same big data became a huge file.
		[Fact]
		public void DataThatIsUsedByManyEntriesIsWrittenOnce() {
			const int entryCount = 200;
			var bigData = new byte[0x10000];
			for (int i = 0; i < bigData.Length; i++)
				bigData[i] = (byte)(i * 7);

			// All entries use the same bytes of the same data source
			byte[] image;
			using (var module = ModuleDefMD.Load(compiledExe.Value)) {
				var source = ByteArrayDataReaderFactory.Create(bigData, filename: null);
				for (int i = 0; i < entryCount; i++)
					Add(module.Win32Resources!.Root!, 10, i + 1, new ResourceData(0, source, 0, (uint)bigData.Length));
				image = Write(module);
			}
			Assert.True(image.Length < 2 * bigData.Length, $"The file has {image.Length} bytes");

			// And they still do when the file is read and written again
			byte[] writtenAgain;
			using (var module = ModuleDefMD.Load(image))
				writtenAgain = Write(module);

			Assert.True(writtenAgain.Length < 2 * bigData.Length, $"The file has {writtenAgain.Length} bytes");
			var resources = PEWin32Resources.Read(writtenAgain).Where(a => a.Path.StartsWith("10/", StringComparison.Ordinal)).ToList();
			Assert.Equal(entryCount, resources.Count);
			Assert.All(resources, a => Assert.Equal(bigData, a.Data));
			Assert.Single(resources.Select(a => a.DataRva).Distinct());
		}

		static byte[] NativeWrite(ModuleDefMD module, Action<NativeModuleWriterOptions> changeOptions) {
			var options = new NativeModuleWriterOptions(module, optimizeImageSize: true);
			changeOptions(options);
			var stream = new MemoryStream();
			module.NativeWrite(stream, options);
			return stream.ToArray();
		}

		[Fact]
		public void NativeWriterKeepsTheResources() {
			using var module = ModuleDefMD.Load(compiledExe.Value);
			Assert.Equal(new[] { "16/1/0", "24/1/0" }, GetPaths(NativeWrite(module, options => { })));
		}

		// Fixed in ec6462be: the original resources were still in the file
		[Fact]
		public void NativeWriterRemovesTheResourcesIfNoWin32ResourcesIsSet() {
			using var module = ModuleDefMD.Load(compiledExe.Value);
			Assert.Empty(GetPaths(NativeWrite(module, options => options.NoWin32Resources = true)));
		}

		[Fact]
		public void KeepWin32ResourcesWinsOverNoWin32Resources() {
			using var module = ModuleDefMD.Load(compiledExe.Value);
			var written = NativeWrite(module, options => {
				options.NoWin32Resources = true;
				options.KeepWin32Resources = true;
			});

			Assert.Equal(new[] { "16/1/0", "24/1/0" }, GetPaths(written));
		}

		[Fact]
		public void ResourceNamesAreComparedWithoutCase() {
			Assert.Equal(new ResourceName("Name"), new ResourceName("NAME"));
			Assert.Equal(new ResourceName("Name").GetHashCode(), new ResourceName("NAME").GetHashCode());
			Assert.NotEqual(new ResourceName("Name"), new ResourceName("Other"));
			Assert.Equal(new ResourceName(5), new ResourceName(5));
			Assert.NotEqual(new ResourceName(5), new ResourceName("5"));
			// Names are before IDs
			Assert.True(new ResourceName("Z") < new ResourceName(0));
			Assert.True(new ResourceName(1) < new ResourceName(2));
			Assert.True(new ResourceName("A") < new ResourceName("b"));
			Assert.True(new ResourceName("a") < new ResourceName("B"));
			// The other comparison operators
			Assert.True(new ResourceName(1) <= new ResourceName(1));
			Assert.True(new ResourceName(2) > new ResourceName(1));
			Assert.True(new ResourceName(2) >= new ResourceName(2));
			Assert.True(new ResourceName(1) != new ResourceName(2));
			Assert.False(new ResourceName("a") != new ResourceName("A"));
		}

		// Names are compared like their ToUpperInvariant() strings. Fixed: both names were uppercased in every
		// comparison; now only names that aren't ASCII are.
		[Fact]
		public void NamesAreComparedLikeTheirUppercasedStrings() {
			// Non-ASCII chars that ToUpperInvariant() turns into ASCII chars (dotless i, long s), the Kelvin sign
			// (its own uppercase), chars that only differ by case, a surrogate pair (Deseret)
			var chars = new[] { "a", "A", "z", "Z", "i", "I", "s", "S", "k", "K", "\u0131", "\u017F", "\u212A", "\u00E9", "\u00C9", "_", "~", "\uD801\uDC28", "\uD801\uDC00", "" };
			var names = new List<string>();
			foreach (var a in chars) {
				foreach (var b in chars)
					names.Add(a + b);
			}
			names.Add("ResourceName");
			names.Add("RESOURCENAME");
			names.Add("RESOURCENAMEX");
			foreach (var a in names) {
				foreach (var b in names) {
					int expected = Math.Sign(string.CompareOrdinal(a.ToUpperInvariant(), b.ToUpperInvariant()));
					Assert.Equal(expected, Math.Sign(new ResourceName(a).CompareTo(new ResourceName(b))));
					Assert.Equal(expected == 0, new ResourceName(a).Equals(new ResourceName(b)));
					if (expected == 0)
						Assert.Equal(new ResourceName(a).GetHashCode(), new ResourceName(b).GetHashCode());
				}
			}
		}

#if NET
		[Fact]
		public void AsciiNamesAreComparedWithoutAllocating() {
			var a = new ResourceName(new string('a', 1000));
			var b = new ResourceName(new string('A', 1000));
			bool same = a == b && a.GetHashCode() == b.GetHashCode();
			long before = GC.GetAllocatedBytesForCurrentThread();
			for (int i = 0; i < 100; i++)
				same &= a == b && a.GetHashCode() == b.GetHashCode();
			long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
			Assert.True(same);
			// Uppercasing the names would allocate about 2 KB per call, about 400 KB here. The limit leaves room for
			// the runtime's own allocations on this thread (JIT/OSR, the coverage profiler).
			Assert.InRange(allocated, 0, 32 * 1024);
		}
#endif

		// The data of a resource of the PE image is found by its type, name and language, and an entry is shown
		// with its name
		[Fact]
		public void TheDataOfAResourceIsFoundInThePEImage() {
			using var module = ModuleDefMD.Load(compiledExe.Value);
			var peImage = module.Metadata.PEImage;
			var version = peImage.Win32Resources!.Find(versionType)!;
			var name = Assert.IsType<ResourceDirectory>(version.Directories[0], exactMatch: false);
			var data = name.Data[0];

			Assert.Same(data, peImage.FindWin32ResourceData(versionType, name.Name, data.Name));
			Assert.Null(peImage.FindWin32ResourceData(99, 1, 0));
			Assert.Equal(name.Name.ToString(), name.ToString());
		}

		[Fact]
		public void ResourcesAreFoundByTypeNameAndLanguage() {
			using var module = ModuleDefMD.Load(compiledExe.Value);
			var resources = module.Win32Resources!;
			Add(resources.Root!, 3, "NAME", CreateData(1033, [1, 2, 3]));

			Assert.Equal(new ResourceName(3), resources.Find(3)!.Name);
			Assert.Equal(new ResourceName("NAME"), resources.Find(3, "NAME")!.Name);
			Assert.Equal(new byte[] { 1, 2, 3 }, resources.Find(3, "NAME", 1033)!.CreateReader().ToArray());
			Assert.Null(resources.Find(3, "NAME", 1031));
			Assert.Null(resources.Find(3, "OTHER"));
			Assert.Null(resources.Find(3, "OTHER", 1033));
			Assert.Null(resources.Find(99));
			Assert.Null(resources.Find(99, 1));
			Assert.Null(resources.Find(99, 1, 0));
		}

		// After a write, the writer knows where it wrote every directory, every data entry and every name
		[Fact]
		public void WriterKnowsWhereEveryPartOfTheTreeWasWritten() {
			using var module = ModuleDefMD.Load(compiledExe.Value);
			var root = module.Win32Resources!.Root!;
			var data = CreateData(1033, [1, 2, 3, 4, 5]);
			Add(root, 3, "SOMENAME", data);
			var writer = new ModuleWriter(module, new ModuleWriterOptions(module));
			var stream = new MemoryStream();

			writer.Write(stream);

			var image = stream.ToArray();
			var chunk = writer.Win32Resources!;
			// The root directory is the start of the resources. A directory has the number of its entries
			// with a name at offset 12, and the number of those with an ID at offset 14.
			Assert.True(chunk.GetFileOffsetAndRvaOf(root, out var rootOffset, out var rootRva));
			Assert.Equal(chunk.FileOffset, rootOffset);
			Assert.Equal(chunk.RVA, rootRva);
			Assert.Equal(root.Directories.Count, LittleEndian.ToUInt16(image, (int)rootOffset + 12) + LittleEndian.ToUInt16(image, (int)rootOffset + 14));
			var typeDirectory = root.FindDirectory(3)!;
			Assert.True(chunk.GetFileOffset(typeDirectory) > rootOffset);
			Assert.Equal((uint)chunk.GetFileOffset(typeDirectory) - (uint)rootOffset, (uint)chunk.GetRVA(typeDirectory) - (uint)rootRva);
			// The same through the base class of directories and data entries
			Assert.Equal(chunk.GetFileOffset(typeDirectory), chunk.GetFileOffset((ResourceDirectoryEntry)typeDirectory));
			Assert.Equal(chunk.GetRVA(typeDirectory), chunk.GetRVA((ResourceDirectoryEntry)typeDirectory));

			// A data entry is the RVA and the size of its data
			int dataEntryOffset = (int)chunk.GetFileOffset(data);
			Assert.Equal(5U, LittleEndian.ToUInt32(image, dataEntryOffset + 4));
			Assert.Equal(chunk.GetFileOffset(data), chunk.GetFileOffset((ResourceDirectoryEntry)data));
			Assert.NotEqual(0U, (uint)chunk.GetRVA(data));

			// A name is its length and its UTF-16 chars
			int nameOffset = (int)chunk.GetFileOffset("SOMENAME");
			Assert.Equal(8, LittleEndian.ToUInt16(image, nameOffset));
			Assert.Equal("SOMENAME", System.Text.Encoding.Unicode.GetString(image, nameOffset + 2, 16));
			Assert.NotEqual(0U, (uint)chunk.GetRVA("SOMENAME"));

			// Things that aren't in the tree
			Assert.False(chunk.GetFileOffsetAndRvaOf(new ResourceDirectoryUser(5), out var noOffset, out var noRva));
			Assert.Equal(0U, (uint)noOffset + (uint)noRva);
			Assert.False(chunk.GetFileOffsetAndRvaOf(CreateData(0, new byte[1]), out _, out _));
			Assert.False(chunk.GetFileOffsetAndRvaOf("OTHERNAME", out _, out _));
			Assert.False(chunk.GetFileOffsetAndRvaOf((ResourceDirectoryEntry?)null, out _, out _));
			Assert.Equal(0U, (uint)chunk.GetFileOffset("OTHERNAME"));
			Assert.Equal(0U, (uint)chunk.GetRVA((ResourceData?)null));
		}

		// A name that can't be read (its offset or its length is past the end of the resources) is an empty name
		[Theory]
		[InlineData("length past the end")]
		[InlineData("offset past the end")]
		[InlineData("offset of the last byte")]
		public void NameThatCanNotBeReadIsEmpty(string what) {
			byte[] image;
			using (var module = ModuleDefMD.Load(compiledExe.Value)) {
				var root = module.Win32Resources!.Root!;
				Add(root, 3, "SOMENAME", CreateData(1033, [1, 2, 3]));
				var writer = new ModuleWriter(module, new ModuleWriterOptions(module));
				var stream = new MemoryStream();
				writer.Write(stream);
				image = stream.ToArray();

				var chunk = writer.Win32Resources!;
				// Everything up to the end of the section can be read
				uint resourcesLength;
				using (var peImage = new PEImage(image)) {
					var section = peImage.ImageSectionHeaders.Single(a => a.PointerToRawData <= (uint)chunk.FileOffset && (uint)chunk.FileOffset < a.PointerToRawData + a.SizeOfRawData);
					resourcesLength = section.PointerToRawData + section.SizeOfRawData - (uint)chunk.FileOffset;
				}
				// The type directory has one entry, it has a name. A directory entry is 16 bytes, followed by its
				// entries: the offset of the name (with the high bit set) and the offset of the name's directory.
				int entryOffset = (int)chunk.GetFileOffset(root.FindDirectory(3)!) + 16;
				uint nameOffset = (uint)chunk.GetFileOffset("SOMENAME") - (uint)chunk.FileOffset;
				Assert.Equal(0x80000000 | nameOffset, LittleEndian.ToUInt32(image, entryOffset));
				switch (what) {
				case "length past the end":
					image[(int)chunk.GetFileOffset("SOMENAME")] = 0xFF;
					image[(int)chunk.GetFileOffset("SOMENAME") + 1] = 0x7F;
					break;
				case "offset past the end":
					Array.Copy(LittleEndian.GetBytes(0x80000000 | (resourcesLength + 1)), 0, image, entryOffset, 4);
					break;
				case "offset of the last byte":
					Array.Copy(LittleEndian.GetBytes(0x80000000 | (resourcesLength - 1)), 0, image, entryOffset, 4);
					break;
				default:
					throw new ArgumentException(what);
				}
			}

			using (var module = ModuleDefMD.Load(image)) {
				var nameDirectory = Assert.Single(module.Win32Resources!.Find(3)!.Directories);
				Assert.Equal(new ResourceName(string.Empty), nameDirectory.Name);
				Assert.Equal(new byte[] { 1, 2, 3 }, ((ResourceDirectory)nameDirectory).Data[0].CreateReader().ToArray());
			}
		}

		// The same name in two directories is read once from the written file, and both directories have it
		[Fact]
		public void ANameThatIsInTwoDirectoriesIsReadForBoth() {
			byte[] written;
			using (var module = ModuleDefMD.Load(compiledExe.Value)) {
				var root = module.Win32Resources!.Root!;
				Add(root, "FIRSTTYPE", "SHARED", CreateData(1033, [1]));
				Add(root, "SECONDTYPE", "SHARED", CreateData(1033, [2]));
				written = Write(module);
			}

			using (var module = ModuleDefMD.Load(written)) {
				var resources = module.Win32Resources!;
				Assert.Equal(new byte[] { 1 }, resources.Find("FIRSTTYPE", "SHARED", 1033)!.CreateReader().ToArray());
				Assert.Equal(new byte[] { 2 }, resources.Find("SECONDTYPE", "SHARED", 1033)!.CreateReader().ToArray());
			}
		}

		// Win32 resources created with the API: setting the same root again changes nothing, without a root
		// nothing is found, and they can be disposed twice
		[Fact]
		public void ResourcesCreatedWithTheApi() {
			var resources = new Win32ResourcesUser();
			Assert.Null(resources.Find(3));
			var root = new ResourceDirectoryUser(new ResourceName("root"));
			resources.Root = root;
			resources.Root = root;
			Assert.Same(root, resources.Root);
			Assert.Null(resources.Find(3));

			resources.Dispose();
			resources.Dispose();
		}

		// A tree that can't be written is an error. Fixed in this commit: the writer threw even if the logger ignores
		// errors. Now, if errors are ignored, what can't be written is left out (or the name is truncated). The
		// native writer, which places the resources twice, reports each error once.
		[Theory]
		[InlineData("no root directory", "Win32 resources root directory is null")]
		[InlineData("name with 65536 chars", "has more than 65535 chars")]
		[InlineData("65536 entries in a directory", "more than 65535 named or id entries")]
		public void ResourcesThatCanNotBeWrittenAreAnError(string what, string expectedError) {
			foreach (bool native in new[] { false, true }) {
				var resources = CreateResourcesThatCanNotBeWritten(what);
				using var module = ModuleDefMD.Load(compiledExe.Value);
				Action<ModuleWriterOptionsBase> setResources = options => options.Win32Resources = resources;
				var exception = Assert.Throws<ModuleWriterException>(() => WriteAny(module, native, setResources, null));
				Assert.Contains(expectedError, exception.Message, StringComparison.Ordinal);

				var logger = new ErrorCollector();
				var image = WriteAny(module, native, setResources, logger);
				Assert.Contains(expectedError, Assert.Single(logger.Errors), StringComparison.Ordinal);
				var paths = GetPaths(image);
				switch (what) {
				case "no root directory":
					Assert.Empty(paths);
					break;
				case "name with 65536 chars":
					Assert.Equal(new[] { "\"" + new string('a', 0xFFFF) + "\"/1/1033" }, paths);
					break;
				case "65536 entries in a directory":
					// The ids are sorted, the last one isn't written
					Assert.Equal(Enumerable.Range(0, 0xFFFF).Select(i => "16/" + i), paths);
					break;
				}
			}
		}

		// The high bit of an ID says that it's the offset of a name, so it can't be written
		[Theory, InlineData(false), InlineData(true)]
		public void ANegativeIdIsAWarning(bool native) {
			var resources = new Win32ResourcesUser();
			Add(resources.Root!, new ResourceName(versionType), new ResourceName(-1), CreateData(new ResourceName(-2), [1]));
			using var module = ModuleDefMD.Load(compiledExe.Value);

			// It's not an error: it doesn't throw if there's no logger
			Assert.Equal(new[] { "16/2147483647/2147483646" }, GetPaths(WriteAny(module, native, options => options.Win32Resources = resources, null)));
			var logger = new ErrorCollector(LoggerEvent.Warning);
			WriteAny(module, native, options => options.Win32Resources = resources, logger);
			Assert.Equal(2, logger.Errors.Count);
			Assert.Contains(logger.Errors, a => a.Contains("ID is negative: -1"));
			Assert.Contains(logger.Errors, a => a.Contains("ID is negative: -2"));
		}

		static Win32ResourcesUser CreateResourcesThatCanNotBeWritten(string what) {
			var resources = new Win32ResourcesUser();
			var root = resources.Root!;
			var data = CreateData(new ResourceName(1033), [1, 2, 3]);
			switch (what) {
			case "no root directory": resources.Root = null; break;
			case "name with 65536 chars": Add(root, new ResourceName(new string('a', 0x10000)), new ResourceName(1), data); break;
			case "65536 entries in a directory": {
				var typeDirectory = new ResourceDirectoryUser(new ResourceName(versionType));
				root.Directories.Add(typeDirectory);
				for (int i = 0x10000 - 1; i >= 0; i--)
					typeDirectory.Data.Add(CreateData(new ResourceName(i), [1]));
				break;
			}
			default: throw new ArgumentException(what);
			}
			return resources;
		}

		static byte[] WriteAny(ModuleDefMD module, bool native, Action<ModuleWriterOptionsBase> changeOptions, ILogger? logger) {
			if (native) {
				return NativeWrite(module, options => {
					changeOptions(options);
					options.Logger = logger;
				});
			}
			return Write(module, options => {
				changeOptions(options);
				options.Logger = logger;
			});
		}

		sealed class ErrorCollector(LoggerEvent collectedEvent = LoggerEvent.Error) : ILogger {
			public readonly List<string> Errors = [];
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				if (loggerEvent == collectedEvent)
					Errors.Add(string.Format(CultureInfo.InvariantCulture, format, args));
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent != collectedEvent;
		}

		// The resources are 4-byte aligned (their directories and data are): their RVA must be. Everything in them is
		// aligned relative to their start, so their file offset doesn't have to be (it was checked instead of the RVA).
		[Fact]
		public void ResourcesMustBe4ByteAligned() {
			var chunk = new Win32ResourcesChunk(new Win32ResourcesUser());
			var exception = Assert.Throws<ModuleWriterException>(() => chunk.SetOffset((FileOffset)0x200, (RVA)0x2002));
			Assert.Contains("Win32 resources section isn't 4-byte aligned", exception.Message, StringComparison.Ordinal);

			var unalignedFileOffset = new Win32ResourcesChunk(new Win32ResourcesUser());
			unalignedFileOffset.SetOffset((FileOffset)0x202, (RVA)0x2000);
			Assert.Equal(16U, unalignedFileOffset.GetFileLength());

			// Without resources, it's empty
			var empty = new Win32ResourcesChunk(null!);
			empty.SetOffset((FileOffset)0x202, (RVA)0x2002);
			Assert.Equal(0U, empty.GetFileLength());
		}

		// The resources can be read from readers that the caller created: one for the resource section (directories
		// and data entries) and one for the PE image (the data). If they're owned, they're disposed with the resources.
		[Fact]
		public void ResourcesAreReadFromTheCallersReaders() {
			var image = compiledExe.Value;
			using var peImage = new PEImage(image);
			var dataDir = peImage.ImageNTHeaders.OptionalHeader.DataDirectories[2];
			uint rsrcOffset = (uint)peImage.ToFileOffset(dataDir.VirtualAddress);
			var expected = peImage.Win32Resources!.Find(versionType)!.Directories[0];
			var expectedData = ((ResourceDirectory)expected).Data[0];
			var expectedBytes = expectedData.CreateReader().ToArray();

			var resources = new Win32ResourcesPE(peImage, ByteArrayDataReaderFactory.Create(image, filename: null), 0, (uint)image.Length, false,
					ByteArrayDataReaderFactory.Create(image, filename: null), 0, (uint)image.Length, true);
			resources.Dispose();
			// The resource section reader starts at the section
			using (resources = new Win32ResourcesPE(peImage, ByteArrayDataReaderFactory.Create(image, filename: null), rsrcOffset, dataDir.Size, true,
				ByteArrayDataReaderFactory.Create(image, filename: null), 0, (uint)image.Length, true)) {
				var data = ((ResourceDirectory)resources.Find(versionType)!.Directories[0]).Data[0];
				Assert.Equal(expectedData.Name, data.Name);
				Assert.Equal(expectedBytes, data.CreateReader().ToArray());
				Assert.Equal(expectedBytes, resources.CreateReader(peImage.ToRVA((FileOffset)data.CreateReader().StartOffset), (uint)expectedBytes.Length).ToArray());
			}
			// Only the resource section reader is the caller's
			using (resources = new Win32ResourcesPE(peImage, ByteArrayDataReaderFactory.Create(image, filename: null), rsrcOffset, dataDir.Size, true)) {
				var data = ((ResourceDirectory)resources.Find(versionType)!.Directories[0]).Data[0];
				Assert.Equal(expectedBytes, data.CreateReader().ToArray());
			}

			Assert.Throws<ArgumentNullException>(() => new Win32ResourcesPE(null!, ByteArrayDataReaderFactory.Create(image, filename: null), 0, 0, false, ByteArrayDataReaderFactory.Create(image, filename: null), 0, 0, false));
			Assert.Throws<ArgumentNullException>(() => new Win32ResourcesPE(peImage, null!, 0, 0, false, ByteArrayDataReaderFactory.Create(image, filename: null), 0, 0, false));
			Assert.Throws<ArgumentNullException>(() => new Win32ResourcesPE(peImage, ByteArrayDataReaderFactory.Create(image, filename: null), 0, 0, false, null!, 0, 0, false));
			Assert.Throws<ArgumentNullException>(() => new Win32ResourcesPE(null!));
		}

		// A PE image without a resource section has an empty resource tree. Disposed resources have no tree.
		[Fact]
		public void ImageWithoutResourcesHasAnEmptyTree() {
			using var peImage = new PEImage(CSharpCompiler.Compile(Source).Image);
			Assert.Equal(0U, (uint)peImage.ImageNTHeaders.OptionalHeader.DataDirectories[2].VirtualAddress);
			var resources = new Win32ResourcesPE(peImage);
			var root = resources.Root!;
			Assert.Empty(root.Directories);
			Assert.Empty(root.Data);
			// Setting the same tree changes nothing
			resources.Root = root;
			Assert.Same(root, resources.Root);

			resources.Dispose();
			Assert.Null(resources.Root);
			Assert.Null(resources.Find(versionType));
		}

		// Every block of data is in another reader factory so all of them are written. The offsets were calculated with 32 bits before
		// the total size was checked: it was an OverflowException in a checked build.
		[Theory, InlineData(false), InlineData(true)]
		public void MoreThan4GBOfResourcesIsAnError(bool dataInTheLastBlock) {
			const uint blockSize = 0x60000000;
			using var module = ModuleDefMD.Load(compiledExe.Value);
			var root = new ResourceDirectoryUser(new ResourceName("root"));
			HugeDataReaderFactory? factory = null;
			for (int i = 0; i < (dataInTheLastBlock ? 3 : 4); i++) {
				factory = new HugeDataReaderFactory(blockSize, 0);
				root.Data.Add(new ResourceData(new ResourceName(i + 1), factory, 0, blockSize));
			}
			if (dataInTheLastBlock)
				root.Data.Add(new ResourceData(new ResourceName(100), factory!, 0x50000000, 0x10000000));
			module.Win32Resources = new Win32ResourcesUser { Root = root };

			Assert.Contains("too big", Assert.Throws<ModuleWriterException>(() => Write(module)).Message, StringComparison.Ordinal);
			Assert.Empty(GetPaths(Write(module, options => options.Logger = DummyLogger.NoThrowInstance)));
		}

		// The original resource directory has an invalid RVA: the data of the new resources was written twice
		[Fact]
		public void NativeWriterWritesNewResourcesOnceIfTheOriginalDirectoryIsInvalid() {
			var image = (byte[])compiledExe.Value.Clone();
			int peHeader = LittleEndian.ToInt32(image, 0x3C);
			// The resource directory is the third data directory of a PE32 file
			int directory = peHeader + 24 + 96 + 2 * 8;
			LittleEndian.GetBytes(0x00700000U).CopyTo(image, directory);
			LittleEndian.GetBytes(0x100U).CopyTo(image, directory + 4);
			var data = Enumerable.Repeat((byte)0xAB, 0x1000).ToArray();

			using var module = ModuleDefMD.Load(image);
			var written = NativeWrite(module, options => {
				var root = new ResourceDirectoryUser(new ResourceName("root"));
				Add(root, new ResourceName(10), new ResourceName(1), CreateData(new ResourceName(0), data));
				options.Win32Resources = new Win32ResourcesUser { Root = root };
			});

			Assert.Equal(data, Assert.Single(PEWin32Resources.Read(written)).Data);
			Assert.InRange(written.Count(a => a == 0xAB), 0x1000, 0x1100);
		}
	}
}
