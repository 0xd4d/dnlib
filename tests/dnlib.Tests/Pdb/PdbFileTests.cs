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
	/// The module writer can create the PDB file itself (<see cref="ModuleWriterOptionsBase.PdbFileName"/>, or
	/// the name of the module file with the extension <c>.pdb</c>). These tests check which files exist after
	/// a write that worked and after a write that failed. They write portable PDB files; the same code
	/// decides about a Windows PDB file.
	/// </summary>
	public class PdbFileTests {
		static ModuleWriterOptions CreateOptions(ModuleDefMD module) =>
			new ModuleWriterOptions(module) { WritePdb = true, PdbOptions = PdbWriterOptions.None };

		[Fact]
		public void PdbFileIsCreatedNextToTheModuleByDefault() {
			using (var directory = new TempDirectory())
			using (var module = DebugInfoSource.Load()) {
				module.Write(directory.GetPath("written.dll"), CreateOptions(module));

				Assert.True(File.Exists(directory.GetPath("written.dll")));
				var pdb = File.ReadAllBytes(directory.GetPath("written.pdb"));
				using (var written = RoundTrip.LoadWithPdb(File.ReadAllBytes(directory.GetPath("written.dll")), pdb))
					Assert.NotEmpty(written.PdbState!.Documents);
			}
		}

		[Fact]
		public void PdbFileNameOptionIsTheNameOfThePdbFile() {
			using (var directory = new TempDirectory())
			using (var module = DebugInfoSource.Load()) {
				var options = CreateOptions(module);
				options.PdbFileName = directory.GetPath("other-name.pdb");

				module.Write(directory.GetPath("written.dll"), options);

				Assert.True(File.Exists(directory.GetPath("other-name.pdb")));
				Assert.False(File.Exists(directory.GetPath("written.pdb")));
			}
		}

		sealed class WriteFailedException : Exception {
		}

		// Fixed in 24e94420: the module file was deleted but the PDB file of the module that wasn't written
		// was left behind
		[Fact]
		public void BothFilesAreDeletedIfWritingFailsAfterThePdbWasWritten() {
			using (var directory = new TempDirectory())
			using (var module = DebugInfoSource.Load()) {
				var options = CreateOptions(module);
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
		}

		// Fixed in 24e94420: a PDB file that the writer couldn't replace was deleted after the failed write
		[Fact]
		public void ExistingPdbFileThatCanNotBeReplacedIsNotDeleted() {
			using (var directory = new TempDirectory())
			using (var module = DebugInfoSource.Load()) {
				string pdbFileName = directory.GetPath("written.pdb");
				File.WriteAllText(pdbFileName, "an older file");
				File.SetAttributes(pdbFileName, System.IO.FileAttributes.ReadOnly);
				try {
					Assert.SkipWhen(CanWrite(pdbFileName), "This user can write to a read-only file (root)");
					Assert.ThrowsAny<Exception>(() => module.Write(directory.GetPath("written.dll"), CreateOptions(module)));

					Assert.Equal("an older file", File.ReadAllText(pdbFileName));
					Assert.False(File.Exists(directory.GetPath("written.dll")));
				}
				finally {
					File.SetAttributes(pdbFileName, System.IO.FileAttributes.Normal);
				}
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
			using (var directory = new TempDirectory())
			using (var module = DebugInfoSource.Load()) {
				var options = CreateOptions(module);
				options.PdbFileName = directory.GetPath("written.pdb");
				var writer = new ModuleWriter(module, options);
				writer.Write(new MemoryStream());
				Assert.True(File.Exists(directory.GetPath("written.pdb")));

				Assert.Throws<InvalidOperationException>(() => writer.Write(new MemoryStream()));

				Assert.True(File.Exists(directory.GetPath("written.pdb")));
			}
		}

		sealed class ErrorCollector : ILogger {
			public readonly System.Collections.Generic.List<string> Errors = new System.Collections.Generic.List<string>();
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				if (loggerEvent == LoggerEvent.Error)
					Errors.Add(string.Format(CultureInfo.InvariantCulture, format, args));
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent != LoggerEvent.Error;
		}

		// Without PdbFileName, the PDB file has the name of the module file. If the module is written to a stream
		// that isn't a file, the module's name is used, and if it's not a file name either, there's no PDB file name.
		[Theory]
		[InlineData("")]
		[InlineData("dir/")]
		[InlineData("..")]
		public void ThereIsNoDefaultPdbFileNameIfTheModuleHasNoFileName(string moduleName) {
			using (var module = DebugInfoSource.Load()) {
				module.Name = moduleName;
				var options = CreateOptions(module);

				var exception = Assert.Throws<ModuleWriterException>(() => module.Write(new MemoryStream(), options));
				Assert.Contains("it's not possible to guess the default PDB file name", exception.Message, StringComparison.Ordinal);

				// Fixed in this commit: if the error was ignored, the writer threw anyway. Now the module is written
				// without a PDB, like when a PDB can't be written. A deterministic module keeps its Reproducible entry.
				foreach (bool deterministic in new[] { false, true }) {
					var logger = new ErrorCollector();
					options.Logger = logger;
					options.PdbOptions = deterministic ? PdbWriterOptions.Deterministic : PdbWriterOptions.None;
					var stream = new MemoryStream();
					module.Write(stream, options);
					Assert.Contains("it's not possible to guess the default PDB file name", Assert.Single(logger.Errors), StringComparison.Ordinal);
					AssertNoPdbDebugDirectoryEntries(stream, deterministic);
				}
			}
		}

		// Fixed in this commit: with a PdbStream that isn't a file, the name for the debug directory comes from the
		// module. If there was none and the error was ignored, writing the CodeView entry threw a
		// NullReferenceException. Now no PDB is written and the user's stream isn't touched.
		[Fact]
		public void PdbStreamWithoutAFileNameIsAnError() {
			using (var module = DebugInfoSource.Load()) {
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
		}

		// With a PdbStream, the name is only used in the debug directory. It isn't needed if PdbFileNameInDebugDirectory
		// is set.
		[Fact]
		public void PdbStreamWithPdbFileNameInDebugDirectoryNeedsNoFileName() {
			using (var module = DebugInfoSource.Load()) {
				module.Name = "";
				var options = CreateOptions(module);
				options.PdbStream = new MemoryStream();
				options.PdbFileNameInDebugDirectory = "InDebugDirectory.pdb";
				var stream = new MemoryStream();
				module.Write(stream, options);

				Assert.NotEqual(0, options.PdbStream.Length);
				Assert.Equal("InDebugDirectory.pdb", GetCodeViewPath(stream));
			}
		}

		static string GetCodeViewPath(MemoryStream stream) {
			using (var peReader = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(stream.ToArray()))) {
				var codeView = System.Linq.Enumerable.Single(peReader.ReadDebugDirectory(), a => a.Type == System.Reflection.PortableExecutable.DebugDirectoryEntryType.CodeView);
				return peReader.ReadCodeViewDebugDirectoryData(codeView).Path;
			}
		}

		static void AssertNoPdbDebugDirectoryEntries(MemoryStream stream, bool deterministic) {
			using (var peImage = new dnlib.PE.PEImage(stream.ToArray())) {
				Assert.DoesNotContain(peImage.ImageDebugDirectories, a => a.Type == dnlib.PE.ImageDebugType.CodeView);
				Assert.DoesNotContain(peImage.ImageDebugDirectories, a => a.Type == dnlib.PE.ImageDebugType.PdbChecksum);
				Assert.Equal(deterministic, System.Linq.Enumerable.Any(peImage.ImageDebugDirectories, a => a.Type == dnlib.PE.ImageDebugType.Reproducible));
			}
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
			using (var module = DebugInfoSource.Load()) {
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
		}

		static void AssertPdbNameInTheDebugDirectory(string moduleName, string expectedPdbName, bool embedded) {
			using (var module = DebugInfoSource.Load()) {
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
			module.Write(stream, options);

			Assert.Contains("it's not possible to guess the default PDB file name", Assert.Single(logger.Errors), StringComparison.Ordinal);
			if (usePdbStream)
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
			using (var directory = new TempDirectory()) {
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
				using (var peImage = new dnlib.PE.PEImage(stream.ToArray()))
					Assert.DoesNotContain(peImage.ImageDebugDirectories, a => a.Type == dnlib.PE.ImageDebugType.CodeView);
			}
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
			using (var peImage = new dnlib.PE.PEImage(stream.ToArray()))
				Assert.DoesNotContain(peImage.ImageDebugDirectories, a => a.Type == dnlib.PE.ImageDebugType.CodeView);
		}
	}
}
