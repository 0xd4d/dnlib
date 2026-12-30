// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.IO;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The module writer can create the PDB file itself (<see cref="ModuleWriterOptionsBase.PdbFileName"/>). These tests check which files exist after
	/// a write that worked and after a write that failed. They write portable PDB files; the same code
	/// decides about a Windows PDB file.
	/// </summary>
	public class PdbFileTests {
		static ModuleWriterOptions CreateOptions(ModuleDefMD module) =>
			new(module) { WritePdb = true, PdbOptions = PdbWriterOptions.None };

		[Fact]
		public void BothFilesAreCreated() {
			using var directory = new TempDirectory();
			using var module = DebugInfoSource.Load();
			var options = CreateOptions(module);
			options.PdbFileName = directory.GetPath("written.pdb");
			module.Write(directory.GetPath("written.dll"), options);

			Assert.True(File.Exists(directory.GetPath("written.dll")));
			var pdb = File.ReadAllBytes(directory.GetPath("written.pdb"));
			using var written = RoundTrip.LoadWithPdb(File.ReadAllBytes(directory.GetPath("written.dll")), pdb);
			Assert.NotEmpty(written.PdbState!.Documents);
		}

		[Fact]
		public void PdbFileNameOptionIsTheNameOfThePdbFile() {
			using var directory = new TempDirectory();
			using var module = DebugInfoSource.Load();
			var options = CreateOptions(module);
			options.PdbFileName = directory.GetPath("other-name.pdb");

			module.Write(directory.GetPath("written.dll"), options);

			Assert.True(File.Exists(directory.GetPath("other-name.pdb")));
			Assert.False(File.Exists(directory.GetPath("written.pdb")));
		}

		sealed class WriteFailedException : Exception {
		}

		// Fixed in 24e94420: the module file was deleted but the PDB file of the module that wasn't written
		// was left behind
		[Fact]
		public void BothFilesAreDeletedIfWritingFailsAfterThePdbWasWritten() {
			using var directory = new TempDirectory();
			using var module = DebugInfoSource.Load();
			var options = CreateOptions(module);
			options.PdbFileName = directory.GetPath("written.pdb");
			bool pdbExistedWhenWritingFailed = false;
			options.WriterEvent += (sender, e) => {
				if (e.Event == ModuleWriterEvent.End) {
					pdbExistedWhenWritingFailed = File.Exists(directory.GetPath("written.pdb"));
					throw new WriteFailedException();
				}
			};

			Assert.Throws<WriteFailedException>(() => module.Write(directory.GetPath("written.dll"), options));

			Assert.True(pdbExistedWhenWritingFailed);
			Assert.False(File.Exists(directory.GetPath("written.dll")));
			Assert.False(File.Exists(directory.GetPath("written.pdb")));
		}

		// Fixed in 24e94420: a PDB file that the writer couldn't replace was deleted after the failed write
		[Fact]
		public void ExistingPdbFileThatCanNotBeReplacedIsNotDeleted() {
			using var directory = new TempDirectory();
			using var module = DebugInfoSource.Load();
			string pdbFileName = directory.GetPath("written.pdb");
			File.WriteAllText(pdbFileName, "an older file");
			File.SetAttributes(pdbFileName, System.IO.FileAttributes.ReadOnly);
			try {
				Assert.SkipWhen(CanWrite(pdbFileName), "This user can write to a read-only file (root)");
				var options = CreateOptions(module);
				options.PdbFileName = pdbFileName;
				Assert.ThrowsAny<Exception>(() => module.Write(directory.GetPath("written.dll"), options));

				Assert.Equal("an older file", File.ReadAllText(pdbFileName));
				Assert.False(File.Exists(directory.GetPath("written.dll")));
			}
			finally {
				File.SetAttributes(pdbFileName, System.IO.FileAttributes.Normal);
			}
		}

		static bool CanWrite(string fileName) {
			try {
				using (new FileStream(fileName, FileMode.Open, FileAccess.Write))
					return true;
			}
			catch (UnauthorizedAccessException) {
				return false;
			}
		}

		// Fixed in 24e94420: the writer remembered the PDB file of an earlier write and deleted it when a
		// later write failed before it had created a PDB file. A writer can now only write once, and the
		// second write throws before it can delete anything.
		[Fact]
		public void PdbFileOfAnEarlierWriteIsNotDeletedByASecondWrite() {
			using var directory = new TempDirectory();
			using var module = DebugInfoSource.Load();
			var options = CreateOptions(module);
			options.PdbFileName = directory.GetPath("written.pdb");
			var writer = new ModuleWriter(module, options);
			writer.Write(new MemoryStream());
			Assert.True(File.Exists(directory.GetPath("written.pdb")));

			Assert.Throws<InvalidOperationException>(() => writer.Write(new MemoryStream()));

			Assert.True(File.Exists(directory.GetPath("written.pdb")));
		}

		sealed class ErrorCollector : ILogger {
			public readonly System.Collections.Generic.List<string> Errors = [];
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				if (loggerEvent == LoggerEvent.Error)
					Errors.Add(string.Format(CultureInfo.InvariantCulture, format, args));
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent != LoggerEvent.Error;
		}

		// There's no default PDB file name. The module's name isn't used: an untrusted module would decide which file is
		// overwritten.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ThereIsNoDefaultPdbFileNameIfTheModuleIsWrittenToAStream(bool native) {
			using var module = DebugInfoSource.Load();
			var name = "dnlib-" + Guid.NewGuid().ToString("N");
			module.Name = name + ".dll";
			var pdbFile = Path.GetFullPath(name + ".pdb");
			File.WriteAllText(pdbFile, "other file");
			try {
				ModuleWriterOptionsBase CreateWriterOptions() {
					ModuleWriterOptionsBase options = native ? new NativeModuleWriterOptions(module, optimizeImageSize: true) : new ModuleWriterOptions(module);
					options.WritePdb = true;
					return options;
				}
				MemoryStream WriteToStream(ModuleWriterOptionsBase options, MemoryStream? stream = null) {
					stream ??= new MemoryStream();
					if (native)
						module.NativeWrite(stream, (NativeModuleWriterOptions)options);
					else
						module.Write(stream, (ModuleWriterOptions)options);
					return stream;
				}

				// It isn't a logger error, so a logger can't ignore it
				foreach (var pdbFileName in new[] { null, "" }) {
					var logger = new ErrorCollector();
					var options = CreateWriterOptions();
					options.Logger = logger;
					options.MetadataLogger = logger;
					options.PdbFileName = pdbFileName;
					// It's only the name in the debug directory
					options.PdbFileNameInDebugDirectory = name + ".pdb";
					var stream = new MemoryStream();
					var exception = Assert.Throws<InvalidOperationException>(() => WriteToStream(options, stream));
					Assert.Contains("Set PdbFileName or PdbStream", exception.Message, StringComparison.Ordinal);
					Assert.Empty(logger.Errors);
					Assert.Equal(0, stream.Length);
				}
				Assert.Equal("other file", File.ReadAllText(pdbFile));

				// No file is created if there's a stream or if the PDB is embedded
				var streamOptions = CreateWriterOptions();
				streamOptions.PdbStream = new MemoryStream();
				WriteToStream(streamOptions);
				Assert.NotEqual(0, streamOptions.PdbStream.Length);
				module.PdbState!.PdbFileKind = PdbFileKind.EmbeddedPortablePDB;
				WriteToStream(CreateWriterOptions());
				Assert.Equal("other file", File.ReadAllText(pdbFile));
			}
			finally {
				File.Delete(pdbFile);
			}
		}

		// The exception is thrown before the module's file is opened: it would be truncated, and deleted because the write
		// failed
		[Theory]
		[InlineData(false, PdbFileKind.PortablePDB)]
		[InlineData(true, PdbFileKind.PortablePDB)]
		[InlineData(false, PdbFileKind.WindowsPDB)]
		[InlineData(true, PdbFileKind.WindowsPDB)]
		public void ThereIsNoDefaultPdbFileNameIfTheModuleIsWrittenToAFile(bool native, PdbFileKind kind) {
			using var directory = new TempDirectory();
			using var module = DebugInfoSource.Load();
			module.PdbState!.PdbFileKind = kind;
			var file = directory.GetPath("written.dll");
			void Write(bool toStream, string? pdbFileName) {
				ModuleWriterOptionsBase options = native ? new NativeModuleWriterOptions(module, optimizeImageSize: true) : new ModuleWriterOptions(module);
				options.WritePdb = true;
				options.PdbFileName = pdbFileName;
				if (toStream) {
					using var stream = File.Open(file, FileMode.Open, FileAccess.ReadWrite);
					if (native)
						module.NativeWrite(stream, (NativeModuleWriterOptions)options);
					else
						module.Write(stream, (ModuleWriterOptions)options);
				}
				else if (native)
					module.NativeWrite(file, (NativeModuleWriterOptions)options);
				else
					module.Write(file, (ModuleWriterOptions)options);
			}

			// No file is created
			Assert.Throws<InvalidOperationException>(() => Write(toStream: false, null));
			Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!));

			// No file is changed
			File.WriteAllText(file, "old module");
			File.WriteAllText(directory.GetPath("written.pdb"), "old PDB");
			foreach (bool toStream in new[] { false, true }) {
				var exception = Assert.Throws<InvalidOperationException>(() => Write(toStream, null));
				Assert.Contains("Set PdbFileName or PdbStream", exception.Message, StringComparison.Ordinal);
				Assert.Equal("old module", File.ReadAllText(file));
				Assert.Equal("old PDB", File.ReadAllText(directory.GetPath("written.pdb")));
			}

			if (kind == PdbFileKind.PortablePDB) {
				Write(toStream: false, directory.GetPath("written.pdb"));
				Assert.NotEqual("old PDB", File.ReadAllText(directory.GetPath("written.pdb")));
			}
		}

		// The writer wasn't used, so it can write the module after the name was set
		[Fact]
		public void PdbFileNameCanBeSetAfterTheException() {
			using var directory = new TempDirectory();
			using var module = DebugInfoSource.Load();
			var options = CreateOptions(module);
			var writer = new ModuleWriter(module, options);
			Assert.Throws<InvalidOperationException>(() => writer.Write(new MemoryStream()));
			Assert.Throws<InvalidOperationException>(() => writer.Write(directory.GetPath("written.dll")));
			options.PdbFileName = directory.GetPath("written.pdb");
			writer.Write(directory.GetPath("written.dll"));
			Assert.True(File.Exists(directory.GetPath("written.pdb")));
		}

		// An event handler can change the options after the first check
		[Fact]
		public void PdbFileNameIsRemovedByAnEventHandler() {
			using var directory = new TempDirectory();
			using var module = DebugInfoSource.Load();
			var options = CreateOptions(module);
			options.PdbFileName = directory.GetPath("written.pdb");
			options.WriterEvent += (sender, e) => {
				if (e.Event == ModuleWriterEvent.BeginWritePdb)
					options.PdbFileName = null;
			};
			Assert.Throws<InvalidOperationException>(() => module.Write(directory.GetPath("written.dll"), options));
			Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(directory.GetPath("written.dll"))!));
		}

		// A PDB file name isn't needed if no PDB file is created
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void AnEmbeddedPdbNeedsNoFileName(bool native) {
			using var directory = new TempDirectory();
			using var module = DebugInfoSource.Load();
			module.PdbState!.PdbFileKind = PdbFileKind.EmbeddedPortablePDB;
			var file = directory.GetPath("written.dll");
			if (native)
				module.NativeWrite(file, new NativeModuleWriterOptions(module, optimizeImageSize: true) { WritePdb = true });
			else
				module.Write(file, new ModuleWriterOptions(module) { WritePdb = true });
			Assert.Equal(file, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!)));
			using var written = ModuleDefMD.Load(File.ReadAllBytes(file));
			Assert.Equal(PdbFileKind.EmbeddedPortablePDB, written.PdbState!.PdbFileKind);
		}

		// No PDB is written if WritePdb is false, also if the other PDB options are set
		[Theory]
		[InlineData(false, PdbFileKind.PortablePDB)]
		[InlineData(true, PdbFileKind.PortablePDB)]
		[InlineData(false, PdbFileKind.EmbeddedPortablePDB)]
		[InlineData(true, PdbFileKind.EmbeddedPortablePDB)]
		[InlineData(false, PdbFileKind.WindowsPDB)]
		[InlineData(true, PdbFileKind.WindowsPDB)]
		public void NoPdbIsWrittenIfWritePdbIsFalse(bool native, PdbFileKind kind) {
			using var directory = new TempDirectory();
			using var module = DebugInfoSource.Load();
			module.PdbState!.PdbFileKind = kind;
			var file = directory.GetPath("written.dll");
			var pdbStream = new MemoryStream();
			foreach (bool toStream in new[] { false, true }) {
				foreach (bool setPdbOptions in new[] { false, true }) {
					ModuleWriterOptionsBase options = native ? new NativeModuleWriterOptions(module, optimizeImageSize: true) : new ModuleWriterOptions(module);
					Assert.False(options.WritePdb);
					if (setPdbOptions) {
						options.PdbFileName = directory.GetPath("option.pdb");
						options.PdbStream = pdbStream;
						options.PdbFileNameInDebugDirectory = "debug.pdb";
					}
					if (toStream) {
						using var stream = File.Create(file);
						if (native)
							module.NativeWrite(stream, (NativeModuleWriterOptions)options);
						else
							module.Write(stream, (ModuleWriterOptions)options);
					}
					else if (native)
						module.NativeWrite(file, (NativeModuleWriterOptions)options);
					else
						module.Write(file, (ModuleWriterOptions)options);

					Assert.Equal(file, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!)));
					Assert.Equal(0, pdbStream.Length);
					using var peImage = new dnlib.PE.PEImage(File.ReadAllBytes(file));
					Assert.DoesNotContain(peImage.ImageDebugDirectories, a => a.Type is dnlib.PE.ImageDebugType.CodeView or dnlib.PE.ImageDebugType.EmbeddedPortablePdb or dnlib.PE.ImageDebugType.PdbChecksum);
				}
			}
		}

		// The name of a FileStream that was created from a handle can be "[Unknown]"
		[Fact]
		public void NameOfAFileStreamWithoutAFileNameIsNotUsed() {
			using var directory = new TempDirectory();
			using var module = DebugInfoSource.Load();
			module.Name = "Module.dll";
			var options = CreateOptions(module);
			options.PdbStream = new MemoryStream();
			using var file = File.Create(directory.GetPath("written.dll"));
			using var handle = new Microsoft.Win32.SafeHandles.SafeFileHandle(file.SafeFileHandle.DangerousGetHandle(), ownsHandle: false);
			using var stream = new FileStream(handle, FileAccess.ReadWrite);
			Assert.False(Path.IsPathRooted(stream.Name));
			module.Write(stream, options);

			var data = new MemoryStream();
			stream.Position = 0;
			stream.CopyTo(data);
			Assert.Equal("Module.pdb", GetCodeViewPath(data));
		}

		// Fixed in this commit: with a PdbStream that isn't a file, the name for the debug directory comes from the
		// module. If there was none and the error was ignored, writing the CodeView entry threw a
		// NullReferenceException. Now no PDB is written and the user's stream isn't touched.
		[Fact]
		public void PdbStreamWithoutAFileNameIsAnError() {
			using var module = DebugInfoSource.Load();
			module.Name = "";
			var options = CreateOptions(module);
			options.PdbStream = new MemoryStream();

			var exception = Assert.Throws<ModuleWriterException>(() => module.Write(new MemoryStream(), options));
			Assert.Contains("it's not possible to guess the default PDB file name", exception.Message, StringComparison.Ordinal);

			var logger = new ErrorCollector();
			options.Logger = logger;
			var stream = new MemoryStream();
			module.Write(stream, options);
			Assert.Contains("it's not possible to guess the default PDB file name", Assert.Single(logger.Errors), StringComparison.Ordinal);
			Assert.Equal(0, options.PdbStream.Length);
			AssertNoPdbDebugDirectoryEntries(stream, deterministic: false);
		}

		// With a PdbStream, the name is only used in the debug directory. It isn't needed if PdbFileNameInDebugDirectory
		// is set.
		[Fact]
		public void PdbStreamWithPdbFileNameInDebugDirectoryNeedsNoFileName() {
			using var module = DebugInfoSource.Load();
			module.Name = "";
			var options = CreateOptions(module);
			options.PdbStream = new MemoryStream();
			options.PdbFileNameInDebugDirectory = "InDebugDirectory.pdb";
			var stream = new MemoryStream();
			module.Write(stream, options);

			Assert.NotEqual(0, options.PdbStream.Length);
			Assert.Equal("InDebugDirectory.pdb", GetCodeViewPath(stream));
		}

		static string GetCodeViewPath(MemoryStream stream) {
			using var peReader = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(stream.ToArray()));
			var codeView = System.Linq.Enumerable.Single(peReader.ReadDebugDirectory(), a => a.Type == System.Reflection.PortableExecutable.DebugDirectoryEntryType.CodeView);
			return peReader.ReadCodeViewDebugDirectoryData(codeView).Path;
		}

		static void AssertNoPdbDebugDirectoryEntries(MemoryStream stream, bool deterministic) {
			using var peImage = new dnlib.PE.PEImage(stream.ToArray());
			Assert.DoesNotContain(peImage.ImageDebugDirectories, a => a.Type == dnlib.PE.ImageDebugType.CodeView);
			Assert.DoesNotContain(peImage.ImageDebugDirectories, a => a.Type == dnlib.PE.ImageDebugType.PdbChecksum);
			Assert.Equal(deterministic, System.Linq.Enumerable.Any(peImage.ImageDebugDirectories, a => a.Type == dnlib.PE.ImageDebugType.Reproducible));
		}

		// If the module is written to a stream that isn't a file, the PDB's name in the debug directory is the module's
		// name with the extension .pdb. A name that isn't a module file name (.dll, .exe, .netmodule) keeps its extension.
		[Theory]
		[InlineData("Module.dll", "Module.pdb")]
		[InlineData("Module.netmodule", "Module.pdb")]
		[InlineData("Module", "Module.pdb")]
		[InlineData("Module.v2", "Module.v2.pdb")]
		[InlineData("dir/Module.exe", "Module.pdb")]
		// Fixed in this commit: on .NET Framework, a char that a path can't have threw an ArgumentException
		[InlineData("a<b>|\"c.dll", "a<b>|\"c.pdb")]
		[InlineData("tab\there.v2", "tab\there.v2.pdb")]
		public void PdbNameInTheDebugDirectoryIsTheModulesName(string moduleName, string expectedPdbName) {
			foreach (bool embedded in new[] { false, true })
				AssertPdbNameInTheDebugDirectory(moduleName, expectedPdbName, embedded);
		}

		// An empty PdbFileName is the same as no PdbFileName: the name comes from the module
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void EmptyPdbFileNameIsNotUsedInTheDebugDirectory(bool embedded) {
			using var module = DebugInfoSource.Load();
			module.Name = "Module.dll";
			var options = CreateOptions(module);
			options.PdbFileName = string.Empty;
			if (embedded)
				module.PdbState!.PdbFileKind = PdbFileKind.EmbeddedPortablePDB;
			else
				options.PdbStream = new MemoryStream();
			var stream = new MemoryStream();
			module.Write(stream, options);

			Assert.Equal("Module.pdb", GetCodeViewPath(stream));
		}

		static void AssertPdbNameInTheDebugDirectory(string moduleName, string expectedPdbName, bool embedded) {
			using var module = DebugInfoSource.Load();
			module.Name = moduleName;
			var options = CreateOptions(module);
			if (embedded)
				module.PdbState!.PdbFileKind = PdbFileKind.EmbeddedPortablePDB;
			else
				options.PdbStream = new MemoryStream();
			var stream = new MemoryStream();
			module.Write(stream, options);

			Assert.Equal(expectedPdbName, GetCodeViewPath(stream));
		}

		// A Windows PDB file is written to a file. Without PdbFileName and a file name of the module, there's no file
		// name: the PDB isn't written. Fixed in this commit: a second error said that a Windows OS might be required,
		// and with a PdbStream, a null name was given to the COM writer and the CodeView entry
		// (NullReferenceException).
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void WindowsPdbIsNotWrittenWithoutAFileName(bool usePdbStream) {
			Assert.SkipUnless(System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows), "The Windows PDB writer needs Windows");
			var module = new Writer.CreatedModule().Module;
			module.Name = "";
			module.CreatePdbState(dnlib.DotNet.Pdb.PdbFileKind.WindowsPDB);
			var options = new ModuleWriterOptions(module) { WritePdb = true, PdbOptions = PdbWriterOptions.None };
			if (usePdbStream)
				options.PdbStream = new MemoryStream();
			var logger = new ErrorCollector();
			options.Logger = logger;

			var stream = new MemoryStream();
			if (!usePdbStream) {
				Assert.Throws<InvalidOperationException>(() => module.Write(stream, options));
				Assert.Empty(logger.Errors);
				return;
			}
			module.Write(stream, options);

			Assert.Contains("it's not possible to guess the default PDB file name", Assert.Single(logger.Errors), StringComparison.Ordinal);
			Assert.Equal(0, options.PdbStream!.Length);
			AssertNoPdbDebugDirectoryEntries(stream, deterministic: false);
		}

		// With a PdbStream, a Windows PDB doesn't need a file name if PdbFileNameInDebugDirectory is set
		[Fact]
		public void WindowsPdbStreamWithPdbFileNameInDebugDirectoryNeedsNoFileName() {
			Assert.SkipUnless(System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows), "The Windows PDB writer needs Windows");
			var module = new Writer.CreatedModule().Module;
			module.Name = "";
			module.CreatePdbState(dnlib.DotNet.Pdb.PdbFileKind.WindowsPDB);
			var options = new ModuleWriterOptions(module) { WritePdb = true, PdbOptions = PdbWriterOptions.None };
			options.PdbStream = new MemoryStream();
			options.PdbFileNameInDebugDirectory = "InDebugDirectory.pdb";

			var stream = new MemoryStream();
			module.Write(stream, options);

			Assert.NotEqual(0, options.PdbStream.Length);
			Assert.Equal("InDebugDirectory.pdb", GetCodeViewPath(stream));
		}

		// A Windows PDB file is written with the COM writer of Windows: on other OSes it's an error and no PDB is
		// written. Fixed in this commit: the .NET Framework builds (on Mono) didn't check the OS, loading the COM
		// writer threw an exception.
		[Fact]
		public void AWindowsPdbCanNotBeWrittenOnOtherOSes() {
			Assert.SkipWhen(System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows), "A Windows PDB can be written on Windows");
			using var directory = new TempDirectory();
			var module = new Writer.CreatedModule().Module;
			module.CreatePdbState(dnlib.DotNet.Pdb.PdbFileKind.WindowsPDB);
			var options = new ModuleWriterOptions(module) { WritePdb = true, PdbOptions = PdbWriterOptions.None };
			options.PdbFileName = directory.GetPath("written.pdb");

			var exception = Assert.Throws<ModuleWriterException>(() => module.Write(new MemoryStream(), options));
			Assert.Contains("Could not create a PDB symbol writer", exception.Message, StringComparison.Ordinal);

			// If the error is ignored, the module is written without a PDB
			options.Logger = DummyLogger.NoThrowInstance;
			var stream = new MemoryStream();
			module.Write(stream, options);
			Assert.False(File.Exists(directory.GetPath("written.pdb")));
			using var peImage = new dnlib.PE.PEImage(stream.ToArray());
			Assert.DoesNotContain(peImage.ImageDebugDirectories, a => a.Type == dnlib.PE.ImageDebugType.CodeView);
		}

		// A PDB file kind that isn't one of the enum's values is an error, no PDB is written. It's checked before the
		// PDB file name (the module has no name that can be used).
		[Fact]
		public void UnknownPdbFileKindIsAnError() {
			var module = new Writer.CreatedModule().Module;
			module.Name = "";
			module.CreatePdbState((dnlib.DotNet.Pdb.PdbFileKind)0x1234);
			var options = new ModuleWriterOptions(module) { WritePdb = true, PdbOptions = PdbWriterOptions.None };

			var exception = Assert.Throws<ModuleWriterException>(() => module.Write(new MemoryStream(), options));
			Assert.Contains("Invalid PDB file kind", exception.Message, StringComparison.Ordinal);

			options.Logger = DummyLogger.NoThrowInstance;
			var stream = new MemoryStream();
			module.Write(stream, options);
			using var peImage = new dnlib.PE.PEImage(stream.ToArray());
			Assert.DoesNotContain(peImage.ImageDebugDirectories, a => a.Type == dnlib.PE.ImageDebugType.CodeView);
		}
	}
}
