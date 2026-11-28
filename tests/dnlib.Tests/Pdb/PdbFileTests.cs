// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using dnlib.DotNet;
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
		// later write failed before it had created a PDB file
		[Fact]
		public void PdbFileOfAnEarlierWriteIsNotDeletedIfALaterWriteFails() {
			using (var directory = new TempDirectory())
			using (var module = DebugInfoSource.Load()) {
				var options = CreateOptions(module);
				options.PdbFileName = directory.GetPath("written.pdb");
				var writer = new ModuleWriter(module, options);
				writer.Write(new MemoryStream());
				Assert.True(File.Exists(directory.GetPath("written.pdb")));

				options.WriterEvent += (sender, e) => {
					if (e.Event == ModuleWriterEvent.Begin)
						throw new WriteFailedException();
				};
				Assert.Throws<WriteFailedException>(() => writer.Write(new MemoryStream()));

				Assert.True(File.Exists(directory.GetPath("written.pdb")));
			}
		}

		sealed class ErrorCollector : ILogger {
			public readonly System.Collections.Generic.List<string> Errors = new System.Collections.Generic.List<string>();
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				if (loggerEvent == LoggerEvent.Error)
					Errors.Add(string.Format(format, args));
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
				Assert.Contains("it's not possible to guess the default PDB file name", exception.Message);

				// If the error is ignored, the PDB can't be written
				var logger = new ErrorCollector();
				options.Logger = logger;
				exception = Assert.Throws<ModuleWriterException>(() => module.Write(new MemoryStream(), options));
				Assert.Contains("Couldn't create a PDB stream", exception.Message);
				Assert.Contains(logger.Errors, a => a.Contains("it's not possible to guess the default PDB file name"));
			}
		}

		// A Windows PDB file is written with the COM writer of Windows: on other OSes it's an error and no PDB is
		// written. The .NET Framework build doesn't check the OS (it tries to load the COM writer).
		[Fact]
		public void AWindowsPdbCanNotBeWrittenOnOtherOSes() {
			Assert.SkipWhen(Type.GetType("Mono.Runtime") is not null, "The .NET Framework build doesn't check the OS");
			Assert.SkipWhen(System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows), "A Windows PDB can be written on Windows");
			using (var directory = new TempDirectory()) {
				var module = new Writer.CreatedModule().Module;
				module.CreatePdbState(dnlib.DotNet.Pdb.PdbFileKind.WindowsPDB);
				var options = new ModuleWriterOptions(module) { WritePdb = true, PdbOptions = PdbWriterOptions.None };
				options.PdbFileName = directory.GetPath("written.pdb");

				var exception = Assert.Throws<ModuleWriterException>(() => module.Write(new MemoryStream(), options));
				Assert.Contains("Could not create a PDB symbol writer", exception.Message);

				// If the error is ignored, the module is written without a PDB
				options.Logger = DummyLogger.NoThrowInstance;
				var stream = new MemoryStream();
				module.Write(stream, options);
				Assert.False(File.Exists(directory.GetPath("written.pdb")));
				using (var peImage = new dnlib.PE.PEImage(stream.ToArray()))
					Assert.DoesNotContain(peImage.ImageDebugDirectories, a => a.Type == dnlib.PE.ImageDebugType.CodeView);
			}
		}

		// A PDB file kind that isn't one of the enum's values is an error, no PDB is written
		[Fact]
		public void UnknownPdbFileKindIsAnError() {
			var module = new Writer.CreatedModule().Module;
			module.CreatePdbState((dnlib.DotNet.Pdb.PdbFileKind)0x1234);
			var options = new ModuleWriterOptions(module) { WritePdb = true, PdbOptions = PdbWriterOptions.None };

			var exception = Assert.Throws<ModuleWriterException>(() => module.Write(new MemoryStream(), options));
			Assert.Contains("Invalid PDB file kind", exception.Message);

			options.Logger = DummyLogger.NoThrowInstance;
			var stream = new MemoryStream();
			module.Write(stream, options);
			using (var peImage = new dnlib.PE.PEImage(stream.ToArray()))
				Assert.DoesNotContain(peImage.ImageDebugDirectories, a => a.Type == dnlib.PE.ImageDebugType.CodeView);
		}
	}
}
