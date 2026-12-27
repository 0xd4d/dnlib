// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Writer;
using dnlib.PE;
using dnlib.Tests.IO;
using dnlib.TestUtils;
using Xunit;
using static System.FormattableString;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The COM Windows PDB reader (<see cref="PdbReaderOptions.MicrosoftComReader"/>): which native reader it
	/// uses (Microsoft.DiaSymReader.Native, else diasymreader.dll of .NET Framework, else dnlib's managed reader),
	/// the PDBs it doesn't load, and debug info that only the COM reader reads in its own way.
	/// </summary>
	public class ComPdbReaderTests {
		static void SkipUnlessWindows() =>
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "The COM PDB reader only exists on Windows");

		static CompiledAssembly Windows => DebugInfoSource.CompiledWithWindowsPdb;

		static ModuleDefMD? TryLoad(byte[] image, byte[]? pdb, PdbReaderOptions options) => ModuleDefMD.Load(image, new ModuleCreationOptions {
			PdbFileOrData = pdb,
			PdbOptions = options,
			TryToLoadPdbFromDisk = false,
		});

		static ModuleDefMD Load(CompiledAssembly assembly, PdbReaderOptions options) {
			var module = TryLoad(assembly.Image, assembly.Pdb, options)!;
			Assert.NotNull(module.PdbState);
			return module;
		}

		static CompiledAssembly Write(ModuleDefMD module) {
			var options = new ModuleWriterOptions(module) { WritePdb = true, PdbStream = new MemoryStream(), PdbFileName = "written.pdb" };
			var image = new MemoryStream();
			module.Write(image, options);
			return new CompiledAssembly(image.ToArray(), ((MemoryStream)options.PdbStream).ToArray());
		}

		// The sequence points and the names of the locals and constants of all methods
		static string GetDebugInfo(ModuleDef module) {
			var text = new StringBuilder();
			foreach (var method in module.GetTypes().SelectMany(a => a.Methods)) {
				var body = method.Body;
				if (body is null)
					continue;
				text.AppendLine(method.FullName);
				foreach (var instr in body.Instructions) {
					var sp = body.GetSequencePoint(instr);
					if (sp is not null)
						text.AppendLine(Invariant($"  IL_{instr.Offset:X4} {sp.StartLine},{sp.StartColumn}-{sp.EndLine},{sp.EndColumn} {sp.Document.Url}"));
				}
				var scope = body.PdbMethod?.Scope;
				if (scope is not null) {
					foreach (var s in DebugInfoSource.GetScopes(scope)) {
						foreach (var local in s.Variables)
							text.AppendLine(Invariant($"  local {local.Name} {local.Index}"));
						foreach (var constant in s.Constants)
							text.AppendLine(Invariant($"  const {constant.Name}"));
					}
				}
			}
			return text.ToString();
		}

		// Without Microsoft.DiaSymReader.Native, the COM reader uses diasymreader.dll of .NET Framework. It reads
		// the same sequence points, locals and constants.
		[Fact]
		public void DiaSymReaderOfDotNetFrameworkReadsTheSameAsTheManagedReader() {
			SkipUnlessWindows();
			using var managed = Load(Windows, PdbReaderOptions.None);
			using var com = Load(Windows, PdbReaderOptions.MicrosoftComReader | PdbReaderOptions.NoDiaSymReader);
			Assert.Equal(GetDebugInfo(managed), GetDebugInfo(com));
		}

		// Without both native readers, dnlib's managed reader is used
		[Fact]
		public void ManagedReaderIsUsedIfNoNativeReaderMayBeUsed() {
			SkipUnlessWindows();
			using var managed = Load(Windows, PdbReaderOptions.None);
			using var com = Load(Windows, PdbReaderOptions.MicrosoftComReader | PdbReaderOptions.NoDiaSymReader | PdbReaderOptions.NoOldDiaSymReader);
			Assert.Equal(GetDebugInfo(managed), GetDebugInfo(com));
		}

#if NET
		// An app can enable built-in COM interop with its feature switch (it's disabled by default in trimmed
		// apps). Then the COM reader is used.
		[Fact]
		public void ComReaderIsUsedIfBuiltInComInteropIsEnabled() {
			SkipUnlessWindows();
			// It's enabled by default, so the switch doesn't change other tests that run at the same time
			AppContext.SetSwitch("System.Runtime.InteropServices.BuiltInComInterop.IsSupported", true);
			using var managed = Load(Windows, PdbReaderOptions.None);
			using var com = Load(Windows, PdbReaderOptions.MicrosoftComReader);
			Assert.Equal(GetDebugInfo(managed), GetDebugInfo(com));
		}
#endif

		static readonly Lazy<CompiledAssembly> otherAssembly = new(() =>
			CSharpCompiler.Compile("public static class Code { public static int Sum(int count) { return count; } }",
				new CSharpCompilerOptions { AssemblyName = "DebugInfo", PdbKind = PdbKind.Windows, Optimize = false }));

		// The PDB of another module (another GUID in the PE file's debug directory) isn't loaded.
		// Fixed in this commit: diasymreader.dll of .NET Framework (NoDiaSymReader) can't check the PDB (it has no
		// ISymUnmanagedReader4), so the PDB of another module was loaded. dnlib now compares the GUID and age in
		// the PDB info stream.
		[Theory]
		[InlineData(PdbReaderOptions.MicrosoftComReader)]
		[InlineData(PdbReaderOptions.MicrosoftComReader | PdbReaderOptions.NoDiaSymReader)]
		public void PdbOfAnotherModuleIsNotLoaded(PdbReaderOptions options) {
			SkipUnlessWindows();
			using var module = TryLoad(Windows.Image, otherAssembly.Value.Pdb, options)!;
			Assert.Null(module.PdbState);
		}

		// A PDB whose age (in the PDB info stream) isn't the age in the PE file's debug directory is another
		// version of the PDB and isn't loaded
		[Theory]
		[InlineData(PdbReaderOptions.MicrosoftComReader)]
		[InlineData(PdbReaderOptions.MicrosoftComReader | PdbReaderOptions.NoDiaSymReader)]
		public void PdbWithAnotherAgeIsNotLoaded(PdbReaderOptions options) {
			SkipUnlessWindows();
			var image = (byte[])Windows.Image.Clone();
			using (var peImage = new PEImage(Windows.Image)) {
				// RSDS, GUID, age
				int ageOffset = (int)peImage.ImageDebugDirectories.Single(a => a.Type == ImageDebugType.CodeView).PointerToRawData + 4 + 16;
				Assert.Equal(1U, LittleEndian.ToUInt32(image, ageOffset));
				LittleEndian.GetBytes(2).CopyTo(image, ageOffset);
			}
			using var module = TryLoad(image, Windows.Pdb, options)!;
			Assert.Null(module.PdbState);
		}

		// A file that starts like a Windows PDB but has no valid data isn't loaded
		[Fact]
		public void FileThatOnlyStartsLikeAPdbIsNotLoaded() {
			SkipUnlessWindows();
			var pdb = new byte[0x2000];
			Encoding.ASCII.GetBytes("Microsoft C/C++ MSF 7.00\r\n\u001ADS\0").CopyTo(pdb, 0);
			using var module = TryLoad(Windows.Image, pdb, PdbReaderOptions.MicrosoftComReader)!;
			Assert.Null(module.PdbState);
		}

		// The CodeView data in the debug directory starts with "RSDS". Without it, the GUID of the PDB isn't
		// known and the PDB isn't loaded.
		[Fact]
		public void PdbIsNotLoadedIfTheCodeViewDataHasAnotherSignature() {
			SkipUnlessWindows();
			var image = (byte[])Windows.Image.Clone();
			using (var peImage = new PEImage(Windows.Image)) {
				var codeView = peImage.ImageDebugDirectories.Single(a => a.Type == ImageDebugType.CodeView);
				int offset = (int)codeView.PointerToRawData;
				Assert.Equal("RSDS", Encoding.ASCII.GetString(image, offset, 4));
				image[offset] = (byte)'X';
			}
			using var module = TryLoad(image, Windows.Pdb, PdbReaderOptions.MicrosoftComReader)!;
			Assert.Null(module.PdbState);
		}

		// A local that the compiler created is hidden in the debugger. The COM reader reads that flag.
		[Theory]
		[InlineData(PdbReaderOptions.MicrosoftComReader)]
		[InlineData(PdbReaderOptions.MicrosoftComReader | PdbReaderOptions.NoDiaSymReader)]
		public void DebuggerHiddenLocalIsRead(PdbReaderOptions options) {
			SkipUnlessWindows();
			CompiledAssembly written;
			using (var module = Load(Windows, PdbReaderOptions.None)) {
				DebugInfoSource.GetLocal(module, "Sum", "twice").Attributes = PdbLocalAttributes.DebuggerHidden;
				written = Write(module);
			}

			using (var module = Load(written, options)) {
				Assert.True(DebugInfoSource.GetLocal(module, "Sum", "twice").IsDebuggerHidden);
				Assert.False(DebugInfoSource.GetLocal(module, "Sum", "sum").IsDebuggerHidden);
			}
		}

		// A constant without a type (no signature) is read with its value and without a type
		[Theory]
		[InlineData(PdbReaderOptions.MicrosoftComReader)]
		[InlineData(PdbReaderOptions.MicrosoftComReader | PdbReaderOptions.NoDiaSymReader)]
		public void ConstantWithoutATypeIsRead(PdbReaderOptions options) {
			SkipUnlessWindows();
			CompiledAssembly written;
			using (var module = Load(Windows, PdbReaderOptions.None)) {
				var scope = DebugInfoSource.GetScopes(DebugInfoSource.GetRootScope(module, "Constants")).First(a => a.Constants.Count != 0);
				scope.Constants.Add(new PdbConstant("NoType", null, 77));
				written = Write(module);
			}

			using (var module = Load(written, options)) {
				var constant = DebugInfoSource.GetScopes(DebugInfoSource.GetRootScope(module, "Constants")).SelectMany(a => a.Constants).Single(a => a.Name == "NoType");
				Assert.Null(constant.Type);
				Assert.Equal(77, constant.Value);
			}
		}

		// The type of a constant is the type of a field signature in the module. If that type can't be read,
		// the constant has no type (null), like a constant without a signature: it isn't the invalid type
		// (see TypeSig.IsInvalid) that other signatures have, since the writers write a constant without a type.
		// PdbReaderOptions.None is dnlib's own reader.
		[Theory]
		[InlineData(PdbReaderOptions.None)]
		[InlineData(PdbReaderOptions.MicrosoftComReader)]
		[InlineData(PdbReaderOptions.MicrosoftComReader | PdbReaderOptions.NoDiaSymReader)]
		public void ConstantWhoseTypeCanNotBeReadHasNoType(PdbReaderOptions options) {
			SkipUnlessWindows();
			CompiledAssembly written;
			using (var module = Load(Windows, PdbReaderOptions.None)) {
				var scope = DebugInfoSource.GetScopes(DebugInfoSource.GetRootScope(module, "Constants")).First(a => a.Constants.Count != 0);
				// A type that nothing else in the module uses, so the bytes of its signature are found below
				scope.Constants.Add(new PdbConstant("BadType", new PinnedSig(new PinnedSig(module.CorLibTypes.UInt16)), 77));
				written = Write(module);
			}
			// The blob of the field signature: length, FIELD, PINNED, PINNED, U2. Change the first PINNED to an
			// element type that doesn't exist.
			var image = written.Image;
			var positions = Enumerable.Range(0, image.Length - 4).Where(i => image[i] == 4 && image[i + 1] == 6 && image[i + 2] == 0x45 && image[i + 3] == 0x45 && image[i + 4] == 7).ToArray();
			int position = Assert.Single(positions);
			image[position + 2] = 0x7E;

			CompiledAssembly writtenAgain;
			using (var module = Load(written, options)) {
				var constant = DebugInfoSource.GetScopes(DebugInfoSource.GetRootScope(module, "Constants")).SelectMany(a => a.Constants).Single(a => a.Name == "BadType");
				Assert.Null(constant.Type);
				Assert.Equal(77, constant.Value);
				// It's written like a constant without a type: no error
				writtenAgain = Write(module);
			}

			using (var module = Load(writtenAgain, options)) {
				var constant = DebugInfoSource.GetScopes(DebugInfoSource.GetRootScope(module, "Constants")).SelectMany(a => a.Constants).Single(a => a.Name == "BadType");
				Assert.Null(constant.Type);
				Assert.Equal(77, constant.Value);
			}
		}

		// The name of a constant is never null: a constant that's created without a name has an empty name, and
		// the native writer gets an empty string (it used to get null)
		[Theory]
		[InlineData(PdbReaderOptions.None)]
		[InlineData(PdbReaderOptions.MicrosoftComReader)]
		[InlineData(PdbReaderOptions.MicrosoftComReader | PdbReaderOptions.NoDiaSymReader)]
		public void ConstantWithoutANameIsWrittenWithAnEmptyName(PdbReaderOptions options) {
			SkipUnlessWindows();
			CompiledAssembly written;
			int constantsBefore;
			using (var module = Load(Windows, PdbReaderOptions.None)) {
				var scope = DebugInfoSource.GetScopes(DebugInfoSource.GetRootScope(module, "Constants")).First(a => a.Constants.Count != 0);
				constantsBefore = DebugInfoSource.GetScopes(DebugInfoSource.GetRootScope(module, "Constants")).Sum(a => a.Constants.Count);
				var constant = new PdbConstant(null, module.CorLibTypes.Int32, 12345);
				Assert.Equal("", constant.Name);
				scope.Constants.Add(constant);
				written = Write(module);
			}

			using (var module = Load(written, options)) {
				var constants = DebugInfoSource.GetScopes(DebugInfoSource.GetRootScope(module, "Constants")).SelectMany(a => a.Constants).ToArray();
				Assert.Equal(constantsBefore + 1, constants.Length);
				var constant = Assert.Single(constants, a => a.Name == "");
				Assert.Equal(12345, constant.Value);
				// The other constants are still read
				Assert.Equal(constantsBefore, constants.Count(a => a.Name != ""));
			}
		}

		// The COM reader gets a copy of the #Blob heap. It can't be copied if it has more than 2 GB: it was an OverflowException in a
		// checked build, which isn't an error of the COM reader (the module couldn't be loaded).
		[Fact]
		public void ABlobHeapWithMoreThan2GBCanNotBeCopied() {
			var image = (byte[])DebugInfoSource.Compiled.Image.Clone();
			var name = Encoding.ASCII.GetBytes("#Blob\0");
			int nameOffset = Enumerable.Range(0, image.Length - name.Length).First(i => name.SequenceEqual(image.Skip(i).Take(name.Length)));
			LittleEndian.GetBytes(0x80000000U).CopyTo(image, nameOffset - 4);
			using var peImage = new PEImage(new HugeDataReaderFactory(0x90000000, 0, (0, image)), ImageLayout.File, verify: true);
			using var metadata = dnlib.DotNet.MD.MetadataFactory.CreateMetadata(peImage);
			Assert.Equal(0x80000000U, metadata.BlobStream.StreamLength);

			var exception = Assert.Throws<OutOfMemoryException>(() => new dnlib.DotNet.Pdb.Dss.ReaderMetaDataImport(metadata));
#pragma warning disable CA1416 // It only checks the type of the exception
			Assert.True(dnlib.DotNet.Pdb.Dss.SymbolReaderImpl.IsComReaderError(exception));
			// A native reader returned a negative size
			Assert.True(dnlib.DotNet.Pdb.Dss.SymbolReaderImpl.IsComReaderError(new OverflowException()));
#pragma warning restore CA1416
		}

		// The debug info of a method is read when it's needed, also if the method was removed, moved to another module or got
		// another rid before that. The tokens in its debug info were resolved in the method's current module.
		[Theory]
		[InlineData(PdbReaderOptions.None, "removed")]
		[InlineData(PdbReaderOptions.None, "moved")]
		[InlineData(PdbReaderOptions.None, "new rid")]
		[InlineData(PdbReaderOptions.MicrosoftComReader, "removed")]
		[InlineData(PdbReaderOptions.MicrosoftComReader, "moved")]
		[InlineData(PdbReaderOptions.MicrosoftComReader, "new rid")]
		[InlineData(PdbReaderOptions.MicrosoftComReader | PdbReaderOptions.NoDiaSymReader, "removed")]
		[InlineData(PdbReaderOptions.MicrosoftComReader | PdbReaderOptions.NoDiaSymReader, "moved")]
		[InlineData(PdbReaderOptions.MicrosoftComReader | PdbReaderOptions.NoDiaSymReader, "new rid")]
		public void DebugInfoOfAMethodThatWasChangedBeforeItIsRead(PdbReaderOptions options, string what) {
			SkipUnlessWindows();
			string expected;
			using (var module = Load(Windows, options))
				expected = Describe(GetMoveNext(module));

			using (var module = Load(Windows, options)) {
				var moveNext = GetMoveNext(module);
				var type = moveNext.DeclaringType!;
				switch (what) {
				case "removed":
					type.Methods.Remove(moveNext);
					break;
				case "moved":
					type.DeclaringType!.NestedTypes.Remove(type);
					new ModuleDefUser("Other.dll").Types.Add(type);
					break;
				case "new rid":
					moveNext.Rid = 1;
					break;
				}
				Assert.Equal(expected, Describe(moveNext));
				var info = moveNext.CustomDebugInfos.OfType<PdbAsyncMethodCustomDebugInfo>().SingleOrDefault();
				// The old native reader has no async info on .NET, also if the method wasn't changed
				if (info is null && (options & PdbReaderOptions.NoDiaSymReader) != 0)
					return;
				Assert.NotNull(info);
				Assert.Same(DebugInfoSource.GetMethod(module, "Async"), info.KickoffMethod);
				Assert.All(info.StepInfos, a => Assert.Same(moveNext, a.BreakpointMethod));
				Assert.NotEmpty(info.StepInfos);
			}

			static MethodDef GetMoveNext(ModuleDef module) =>
				module.Find("Code", isReflectionName: true)!.NestedTypes.Single(a => a.Name.StartsWith("<Async>")).FindMethod("MoveNext")!;
			static string Describe(MethodDef method) =>
				string.Join(" ", method.Body!.GetSequencePoints().Select(a => Invariant($"{a.Key.Offset:X4}:{a.Value.StartLine}"))) + " | " +
				string.Join(" ", method.CustomDebugInfos.Select(a => a.Kind));
		}
	}
}
