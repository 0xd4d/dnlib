// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using dnlib.DotNet;
using dnlib.IO;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Loading {
	/// <summary>
	/// A module that is loaded from a file is read through a memory mapped view of the file. The tests load
	/// files that can't be mapped or that are in use.
	/// </summary>
	public sealed class FileAccessTests : IDisposable {
		readonly TempDirectory directory = new();

		public void Dispose() => directory.Dispose();

		static readonly byte[] image = CSharpCompiler.Compile("public class C { }").Image;

		string WriteFile(byte[] content, string name = "File.dll") {
			var file = directory.GetPath(name);
			File.WriteAllBytes(file, content);
			return file;
		}

		// An empty file can't be mapped: it's read like any other file that's too short
		[Theory]
		[InlineData(0)]
		[InlineData(1)]
		[InlineData(63)]
		[InlineData(64)]
		public void FileThatIsTooShortIsNotAModule(int length) {
			var file = WriteFile([.. image.Take(length)]);

			Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(file));
			Assert.Throws<BadImageFormatException>(() => AssemblyDef.Load(file));
			// The file isn't open or mapped after that
			File.Delete(file);
		}

		[Fact]
		public void FileThatDoesNotExistThrows() {
			Assert.ThrowsAny<IOException>(() => ModuleDefMD.Load(directory.GetPath("NoSuchFile.dll")));
			Assert.ThrowsAny<IOException>(() => ModuleDefMD.Load(Path.Combine(directory.GetPath("NoSuchDirectory"), "File.dll")));
			// A directory isn't a file
			Assert.ThrowsAny<Exception>(() => ModuleDefMD.Load(directory.Path));
		}

		// A FIFO (named pipe, eg. from an extracted tar file) blocks the open until another process writes to it: it's
		// read like an empty file
		[Fact]
		public void FifoIsReadLikeAnEmptyFile() {
			var fifo = directory.GetPath("Fifo.dll");
			Assert.SkipUnless(Fifo.TryCreate(fifo), "mkfifo is needed (Windows has no FIFOs)");
			var empty = WriteFile([], "Empty.dll");

			Assert.True(Fifo.RunWithTimeout(() => new[] {
				Record.Exception(() => ModuleDefMD.Load(fifo)),
				Record.Exception(() => AssemblyDef.Load(fifo)),
				Record.Exception(() => new dnlib.PE.PEImage(fifo)),
				Record.Exception(() => new StrongNameKey(fifo)),
				Record.Exception(() => new StrongNamePublicKey(fifo)),
			}, out var fifoErrors), "Reading a FIFO blocked");
			var emptyErrors = new[] {
				Record.Exception(() => ModuleDefMD.Load(empty)),
				Record.Exception(() => AssemblyDef.Load(empty)),
				Record.Exception(() => new dnlib.PE.PEImage(empty)),
				Record.Exception(() => new StrongNameKey(empty)),
				Record.Exception(() => new StrongNamePublicKey(empty)),
			};
			Assert.All(emptyErrors, a => Assert.NotNull(a));
			Assert.Equal(emptyErrors.Select(a => a!.GetType()), fifoErrors.Select(a => a?.GetType()));
		}

		// A PDB file, an app's .config file or an assembly that the resolver finds that's a FIFO isn't read
		[Fact]
		public void FifoNextToAModuleIsNotRead() {
			var file = WriteFile(image, "App.dll");
			var pdb = directory.GetPath("App.pdb");
			Assert.SkipUnless(Fifo.TryCreate(pdb), "mkfifo is needed (Windows has no FIFOs)");
			Assert.True(Fifo.TryCreate(file + ".config"));
			Assert.True(Fifo.TryCreate(directory.GetPath("Foo.dll")));

			Assert.True(Fifo.RunWithTimeout(() => {
				using var module = ModuleDefMD.Load(file, new ModuleCreationOptions { PdbFileOrData = pdb });
				var pdbState = module.PdbState;
				module.LoadPdb(pdb);
				var resolver = new AssemblyResolver { UseGAC = false };
				return (pdbState, module.PdbState, resolver.Resolve(new AssemblyRefUser("Foo"), module));
			}, out var result), "Reading a FIFO blocked");
			Assert.Null(result.Item1);
			Assert.Null(result.Item2);
			Assert.Null(result.Item3);
		}

		// A reserved device name opens the device (reading CON waits for keyboard input). A name with an extension
		// (eg. CON.dll) is a device before Windows 11, Windows decides (the full path is \\.\CON).
		[Theory]
		[InlineData("CON")]
		[InlineData("NUL")]
		[InlineData("CONIN$")]
		[InlineData("COM1")]
		[InlineData("CON.dll")]
		public void WindowsDeviceIsReadLikeAnEmptyFile(string name) {
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "Windows device names");
			var path = directory.GetPath(name);
			bool isDevice = Path.GetFullPath(path).StartsWith(@"\\.\", StringComparison.Ordinal);
			Assert.SkipWhen(!isDevice, "Not a device on this Windows version");
			Assert.True(RegularFile.IsEmpty(path));
			// A file that dnlib finds itself (eg. a PDB file next to a module) is never a device
			Assert.False(RegularFile.HasData(path));
			Assert.True(Fifo.RunWithTimeout(() => Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(path)), out _));
			Assert.Empty(RegularFile.ReadAllBytes(path));
		}

		// The size of a symbolic link is the link's, its target is checked (a FIFO blocks, /dev/zero never ends)
		[Theory]
		[InlineData("fifo")]
		[InlineData("link to fifo")]
		[InlineData("/dev/zero")]
		public void SymbolicLinkToAFifoOrADeviceIsReadLikeAnEmptyFile(string kind) {
			string target;
			if (kind == "/dev/zero")
				target = kind;
			else {
				target = directory.GetPath("Fifo");
				Assert.SkipUnless(Fifo.TryCreate(target), "mkfifo is needed (Windows has no FIFOs)");
			}
			var link = directory.GetPath("Link.dll");
			Assert.SkipUnless(Fifo.TryCreateSymbolicLink(link, target), "ln is needed");
			if (kind == "link to fifo") {
				var link2 = directory.GetPath("Link2.dll");
				Assert.True(Fifo.TryCreateSymbolicLink(link2, link));
				link = link2;
			}
			Assert.True(RegularFile.IsEmpty(link));
			Assert.True(Fifo.RunWithTimeout(() => Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(link)), out _));
			Assert.True(Fifo.RunWithTimeout(() => RegularFile.ReadAllBytes(link), out var bytes));
			Assert.Empty(bytes);
		}

		// A link whose target has ".." after another link (f.dll -> sub/../x.dll, sub -> deep/inner): the kernel opens
		// deep/x.dll (a FIFO), not the regular x.dll next to the link
		[Fact]
		public void ALinkTargetWithDotDotAfterALinkIsCheckedLikeTheKernelOpensIt() {
			Directory.CreateDirectory(directory.GetPath(Path.Combine("deep", "inner")));
			Assert.SkipUnless(Fifo.TryCreate(directory.GetPath(Path.Combine("deep", "x.dll"))), "mkfifo is needed (Windows has no FIFOs)");
			File.WriteAllBytes(directory.GetPath("x.dll"), new byte[100]);
			Assert.True(Fifo.TryCreateSymbolicLink(directory.GetPath("sub"), "deep/inner"));
			var link = directory.GetPath("f.dll");
			Assert.True(Fifo.TryCreateSymbolicLink(link, "sub/../x.dll"));
			Assert.False(RegularFile.HasData(link));
			Assert.True(RegularFile.IsEmpty(link));
			Assert.True(Fifo.RunWithTimeout(() => Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(link)), out _));
		}

		// An assembly's other module (a File row) is a file that dnlib finds: a FIFO or a link to a pipe (eg. /dev/stdin
		// while stdin is a pipe) isn't read
		[Theory]
		[InlineData("fifo")]
		[InlineData("link to pipe")]
		public void AnAssemblysModuleThatIsAPipeIsNotRead(string kind) {
			var mod = new ModuleDefUser("Evil.dll");
			var asm = new AssemblyDefUser("Evil", new Version(1, 0, 0, 0));
			asm.Modules.Add(mod);
			var file = new FileDefUser("evil.netmodule", dnlib.DotNet.FileAttributes.ContainsMetadata, Array2.Empty<byte>());
			mod.ExportedTypes.Add(new ExportedTypeUser(mod, 0, "N", "T", TypeAttributes.Public, file));
			var path = directory.GetPath("Evil.dll");
			mod.Write(path);
			var netmodule = directory.GetPath("evil.netmodule");
			using var pipe = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
			if (kind == "fifo")
				Assert.SkipUnless(Fifo.TryCreate(netmodule), "mkfifo is needed (Windows has no FIFOs)");
			else {
				var target = "/proc/self/fd/" + pipe.ClientSafePipeHandle.DangerousGetHandle().ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
				Assert.SkipUnless(File.Exists(target), "Linux /proc is needed");
				Assert.True(Fifo.TryCreateSymbolicLink(netmodule, target));
			}
			Assert.True(Fifo.RunWithTimeout(() => {
				using var module = ModuleDefMD.Load(path);
				return module.Assembly!.Modules[1].Name.String;
			}, out var name));
			// A module that can't be read
			Assert.Equal("INVALID", name);
		}

		// A link to a missing file or a link loop: not empty, opening it throws
		[Fact]
		public void BrokenSymbolicLinkThrows() {
			var link = directory.GetPath("Link.dll");
			Assert.SkipUnless(Fifo.TryCreateSymbolicLink(link, directory.GetPath("Missing.dll")), "ln is needed");
			var loop = directory.GetPath("Loop.dll");
			Assert.True(Fifo.TryCreateSymbolicLink(loop, loop));
			foreach (var path in new[] { link, loop }) {
				Assert.False(RegularFile.IsEmpty(path));
				Assert.ThrowsAny<IOException>(() => ModuleDefMD.Load(path));
			}
		}

		// A PDB path that the user gives is read even if it's a link to a pipe (eg. bash's process substitution,
		// "<(cat x.pdb)" is /dev/fd/63 -> pipe:[123]). A PDB file next to the module (dnlib found it) isn't read.
		[Fact]
		public void APdbFileThatIsALinkToAPipeIsOnlyReadIfTheUserGivesIt() {
			var compiled = CSharpCompiler.Compile("public class C { void M() { } }", new CSharpCompilerOptions { PdbKind = PdbKind.Portable });
			var file = WriteFile(compiled.Image, "Target.dll");
			using var pipe = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
			var target = "/proc/self/fd/" + pipe.ClientSafePipeHandle.DangerousGetHandle().ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
			Assert.SkipUnless(File.Exists(target), "Linux /proc is needed");
			Assert.True(Fifo.TryCreateSymbolicLink(directory.GetPath("Target.pdb"), target));
			Assert.True(Fifo.RunWithTimeout(() => {
				using var module = ModuleDefMD.Load(file);
				return module.PdbState is null;
			}, out bool noPdb));
			Assert.True(noPdb);

			var writer = new System.Threading.Thread(() => {
				pipe.Write(compiled.Pdb!, 0, compiled.Pdb!.Length);
				pipe.Dispose();
			}) { IsBackground = true };
			writer.Start();
			Assert.True(Fifo.RunWithTimeout(() => {
				using var module = ModuleDefMD.Load(file, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
				module.LoadPdb(target);
				return module.PdbState is not null;
			}, out bool loaded));
			Assert.True(loaded);
		}

		// A module or key file that the user gives can also be a link to a pipe
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void AModuleOrKeyFileThatIsALinkToAPipeIsRead(bool isKey) {
			byte[] data = image;
			if (isKey) {
				using var rsa = new System.Security.Cryptography.RSACryptoServiceProvider(2048);
				data = rsa.ExportCspBlob(includePrivateParameters: true);
			}
			using var pipe = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
			var path = "/proc/self/fd/" + pipe.ClientSafePipeHandle.DangerousGetHandle().ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
			Assert.SkipUnless(File.Exists(path), "Linux /proc is needed");
			var writer = new System.Threading.Thread(() => {
				pipe.Write(data, 0, data.Length);
				// Only this end: the path is the other end
				pipe.SafePipeHandle.Dispose();
			}) { IsBackground = true };
			writer.Start();
			Assert.True(Fifo.RunWithTimeout(() => {
				if (isKey)
					return new StrongNameKey(path).Modulus.Length == 256;
				using var module = ModuleDefMD.Load(path);
				return module.Find("C", isReflectionName: true) is not null;
			}, out bool isRead));
			Assert.True(isRead);
		}

#if NET
		// The size of a symbolic link on Windows is the link's (0): it isn't read like an empty file (a FIFO)
		[Fact]
		public void SymbolicLinksToAModuleAndItsPdbFileAreRead() {
			var compiled = CSharpCompiler.Compile("public class C { void M() { } }", new CSharpCompilerOptions { PdbKind = PdbKind.Portable });
			var file = WriteFile(compiled.Image, "Target.dll");
			var pdb = WriteFile(compiled.Pdb!, "Target.pdb");
			var fileLink = directory.GetPath("Link.dll");
			var pdbLink = directory.GetPath("Link.pdb");
			try {
				File.CreateSymbolicLink(fileLink, file);
				File.CreateSymbolicLink(pdbLink, pdb);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				Assert.Skip("A symbolic link can't be created: " + ex.Message);
			}

			using var module = ModuleDefMD.Load(fileLink, new ModuleCreationOptions { PdbFileOrData = pdbLink });
			Assert.NotNull(module.Find("C", isReflectionName: true));
			Assert.NotNull(module.PdbState);
		}
#endif

		// Other code that only reads the file doesn't keep it from being loaded
		[Fact]
		public void FileThatIsOpenForReadingIsLoaded() {
			var file = WriteFile(image);
			using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) {
				using var module = ModuleDefMD.Load(file);
				Assert.NotNull(module.Find("C", isReflectionName: true));
			}
		}

		// The file is opened for reading and other code may read it too, but not write to it: opening it fails if
		// nothing else may open it, and on Windows also if it's open for writing (other systems don't check that)
		[Theory]
		[InlineData(FileAccess.ReadWrite, FileShare.ReadWrite, false)]
		[InlineData(FileAccess.Read, FileShare.None, true)]
		public void FileThatIsInUseThrowsAnIOException(FileAccess access, FileShare share, bool throwsOnEverySystem) {
			var file = WriteFile(image);
			using (new FileStream(file, FileMode.Open, access, share)) {
				if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || (throwsOnEverySystem && !Reading.ClrReaderComparison.IsMono))
					Assert.ThrowsAny<IOException>(() => ModuleDefMD.Load(file));
				else if (!throwsOnEverySystem) {
					using var module = ModuleDefMD.Load(file);
					Assert.NotNull(module.Find("C", isReflectionName: true));
				}
				else {
					// Mono doesn't always know that the file is in use: it's loaded or it's an IOException
					try {
						ModuleDefMD.Load(file).Dispose();
					}
					catch (IOException) {
					}
				}
			}

			// It's loaded when the other code has closed it
			using (var module = ModuleDefMD.Load(file))
				Assert.NotNull(module.Find("C", isReflectionName: true));
		}

		// The view of the file is closed when the module is disposed: the file can then be deleted
		[Fact]
		public void FileIsNotInUseAfterTheModuleIsDisposed() {
			var file = WriteFile(image);
			var module = ModuleDefMD.Load(file);
			Assert.NotNull(module.Find("C", isReflectionName: true));

			module.Dispose();

			File.WriteAllBytes(file, new byte[1]);
			File.Delete(file);
			Assert.False(File.Exists(file));
		}

		// A PE file can't be bigger than 4 GB, but a file can have other data after it. The file of this test has no
		// data there (a "sparse" file: the file system doesn't store it), which Windows would still reserve room for.
		// Fixed in this commit: only the low 32 bits of the file's size were used, so a file with 4 GB and a few
		// bytes was a file with a few bytes.
		[Theory]
		[InlineData(0x100000000L + 16)]
		[InlineData(0x100000000L)]
		[InlineData(0xFFFFFFFFL)]
		[InlineData(0x180000000L)]
		public void FileWithMoreThan4GBIsLoaded(long fileSize) {
			// Set DNLIB_TESTS_BIG_FILES=1 to run it on Windows too
			Assert.SkipWhen(RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && Environment.GetEnvironmentVariable("DNLIB_TESTS_BIG_FILES") != "1", "The file would use 4 GB of the disk on Windows");
			Assert.SkipWhen(Reading.ClrReaderComparison.IsMono, "Mono can't map a file of this size");
			var file = WriteFile(image);
			using (var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite))
				stream.SetLength(fileSize);

			using var module = ModuleDefMD.Load(file);
			Assert.NotNull(module.Find("C", isReflectionName: true));
		}

		// Memory mapped I/O can be disabled: the file is copied to memory, the module can still be read and the
		// file can be overwritten. A module that's read from memory doesn't use memory mapped I/O.
		[Fact]
		public void MemoryMappedIOCanBeDisabled() {
			var file = WriteFile(image);
			using (var module = ModuleDefMD.Load(file)) {
				var peImage = (dnlib.PE.IInternalPEImage)module.Metadata.PEImage;
				Assert.True(peImage.IsMemoryMappedIO);

				peImage.UnsafeDisableMemoryMappedIO();
				Assert.False(peImage.IsMemoryMappedIO);
				// Nothing changes the second time
				peImage.UnsafeDisableMemoryMappedIO();
				Assert.False(peImage.IsMemoryMappedIO);

				File.WriteAllBytes(file, [1, 2, 3]);
				Assert.NotNull(module.Find("C", isReflectionName: true));
				Assert.Equal(image.Length, (int)peImage.CreateReader().Length);
			}
			using (var module = ModuleDefMD.Load(image))
				Assert.False(((dnlib.PE.IInternalPEImage)module.Metadata.PEImage).IsMemoryMappedIO);
		}

		// The real path of a file is its full path (Unix: without symbolic links). A path that isn't valid has none.
		// The native function returns UTF-8
		[Fact]
		public void RealPathOfAFileInADirectoryThatIsNotAscii() {
			var dir = Directory.CreateDirectory(directory.GetPath("\u65E5\u672C\U0001F600")).FullName;
			File.WriteAllBytes(Path.Combine(dir, "File.dll"), image);
			var link = directory.GetPath("link");
			Assert.SkipUnless(Fifo.TryCreateSymbolicLink(link, dir), "ln is needed");
			var expected = Path.Combine(RegularFile.GetRealPath(dir)!, "File.dll");
			Assert.Contains("\u65E5\u672C\U0001F600", expected, StringComparison.Ordinal);
			Assert.Equal(expected, RegularFile.GetRealPath(Path.Combine(link, "File.dll")));

			// The writer uses it too
			using var module = ModuleDefMD.Load(Path.Combine(dir, "File.dll"));
			Assert.Throws<IOException>(() => module.Write(Path.Combine(link, "File.dll")));
			Assert.Equal(image, File.ReadAllBytes(Path.Combine(dir, "File.dll")));
		}

		[Fact]
		public void RealPathOfAnInvalidPathIsNull() {
			var file = WriteFile(image);
			Assert.EndsWith("File.dll", RegularFile.GetRealPath(file), StringComparison.Ordinal);
			Assert.Null(RegularFile.GetRealPath(""));
			Assert.Null(RegularFile.GetRealPath("a\0b"));
		}
	}
}
