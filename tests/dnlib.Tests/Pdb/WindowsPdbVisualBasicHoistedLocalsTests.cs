// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.SymbolStore;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.Symbols;
using dnlib.DotNet.Pdb.WindowsPdb;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using dnlib.Tests.Writer;
using Xunit;
using static dnlib.Tests.Pdb.CraftedWindowsPdb;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The locals of a VB iterator or async method that are fields of its state machine type. A Windows PDB has them as locals
	/// of the MoveNext method, but their index is the number of the field and not the index of an IL local.
	/// Fixed in this commit: a local was lost if there's no IL local with that index, also if nothing was changed, and the
	/// custom debug info with the scopes only existed if it was a portable PDB.
	/// </summary>
	public class WindowsPdbVisualBasicHoistedLocalsTests {
		const string Prefix = "$VB$ResumableLocal_";

		static void SkipUnlessWindows() =>
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "A Windows PDB can only be created on Windows");

		static ModuleDefMD Load(CompiledAssembly assembly, PdbReaderOptions options = PdbReaderOptions.None) {
			var module = ModuleDefMD.Load(assembly.Image, new ModuleCreationOptions { PdbFileOrData = assembly.Pdb, PdbOptions = options, TryToLoadPdbFromDisk = false });
			Assert.NotNull(module.PdbState);
			return module;
		}

		static IEnumerable<PdbScope> GetScopes(PdbScope scope) => scope.Scopes.SelectMany(GetScopes).Prepend(scope);

		static List<string> GetVariables(MethodDef method) =>
			[.. GetScopes(method.Body!.PdbMethod!.Scope!).SelectMany(a => a.Variables).Select(a => FormattableString.Invariant($"{a.Index}:{a.Name}"))];

		static string GetHoistedScopes(MethodDef method) =>
			string.Join(" ", method.CustomDebugInfos.OfType<PdbStateMachineHoistedLocalScopesCustomDebugInfo>().SelectMany(a => a.Scopes)
				.Select(a => a.IsSynthesizedLocal ? "-" : FormattableString.Invariant($"{a.Start?.Offset}-{a.End?.Offset}")));

		static Dictionary<string, string> GetHoistedScopes(ModuleDef module) =>
			module.GetTypes().SelectMany(a => a.Methods).Where(a => a.Name == "MoveNext").ToDictionary(a => a.DeclaringType!.Name.String, GetHoistedScopes);

		// Creates a module with a method with 10 nops and a ret and one IL local
		static ModuleDefMD LoadCrafted(byte language, Func<int, byte[]> createRecords) {
			var created = new CreatedModule();
			var method = created.AddMethod("MoveNext", [.. Enumerable.Range(0, 10).Select(a => OpCodes.Nop.ToInstruction()), OpCodes.Ret.ToInstruction()]);
			method.Body!.Variables.Add(new Local(created.Module.CorLibTypes.Int32));
			var module = ModuleDefMD.Load(created.Write());
			var strings = new Strings();
			var symbols = Compiler(0x113C, language);
			int offset = 4 + symbols.Length;
			module.LoadPdb(Read(CreateWithModuleStreams(strings, (Concat(symbols, Function(0x06000001, 0, 11, offset, createRecords(offset + 43))),
				Concat(FileInfo([strings.Add("a.vb")]), Lines(0, 11, [(0U, 0U, (uint)OneMethodLine)]))))));
			return module;
		}

		static byte[] Scope(ref int offset, uint start, uint end, params byte[][] records) {
			var data = Concat(records);
			offset += BlockSize + data.Length;
			// The end is inclusive
			return Concat(Block(offset, start, end - start - 1), data);
		}

		const byte VisualBasic = 11;
		const byte CSharp = 10;

		// The VB compiler of Visual Studio 2012 writes index 0, and the same number for locals in different scopes
		[Fact]
		public void ScopesAreCreatedFromTheLocals() {
			using var module = LoadCrafted(VisualBasic, offset => Concat(
				Scope(ref offset, 1, 3, Local(Prefix + "a$1", 0), Local("normal", 0)),
				Scope(ref offset, 5, 8, Local(Prefix + "b$1", 0), Local(Prefix + "c$4", 4)),
				Scope(ref offset, 9, 11, Local(Prefix + "$VB$Closure_$2", 2))));
			var method = CreatedModule.GetType(module).FindMethod("MoveNext")!;
			Assert.Equal("- 1-8 9- - 5-8", GetHoistedScopes(method));
			// These haven't changed
			Assert.Equal(["0:" + Prefix + "a$1", "0:normal", "0:" + Prefix + "b$1"], GetVariables(method));
		}

		[Fact]
		public void OtherNamesAndInvalidIndexesAreIgnored() {
			using var module = LoadCrafted(VisualBasic, offset => Scope(ref offset, 1, 3, Local(Prefix + "a", 0), Local(Prefix + "$1", 0), Local(Prefix + "b$", 0),
				Local(Prefix + "c$1x", 0), Local("x" + Prefix + "d$1", 0), Local(Prefix + "big$60000", 0), Local(Prefix + "big$99999999999", 0)));
			Assert.Empty(CreatedModule.GetType(module).FindMethod("MoveNext")!.CustomDebugInfos);
		}

		[Fact]
		public void CSharpLocalsAreNotChanged() {
			using var module = LoadCrafted(CSharp, offset => Scope(ref offset, 1, 3, Local(Prefix + "a$0", 0)));
			Assert.Empty(CreatedModule.GetType(module).FindMethod("MoveNext")!.CustomDebugInfos);
		}

		// The user removes an instruction before the infos are read
		[Fact]
		public void ScopesAreReadWithTheBody() {
			using var module = LoadCrafted(VisualBasic, offset => Scope(ref offset, 2, 5, Local(Prefix + "a$0", 0)));
			var method = CreatedModule.GetType(module).FindMethod("MoveNext")!;
			var instructions = method.Body!.Instructions;
			var expected = new[] { instructions[3], instructions[5] };
			instructions.RemoveAt(2);
			instructions.Insert(0, OpCodes.Nop.ToInstruction());
			method.Body.UpdateInstructionOffsets();
			var scope = Assert.Single(Assert.IsType<PdbStateMachineHoistedLocalScopesCustomDebugInfo>(Assert.Single(method.CustomDebugInfos)).Scopes);
			Assert.Equal(expected, [scope.Start!, scope.End!]);
		}

		// The infos were read before the user replaced the body: they have the instructions of the old body. The user didn't add the
		// scopes, so it's no error.
		[Theory]
		[InlineData("nothing")]
		[InlineData("new body")]
		[InlineData("no body")]
		[InlineData("start removed")]
		[InlineData("end removed")]
		[InlineData("end before start")]
		public void InvalidScopesAreAWarningIfAPortablePdbIsWritten(string change) {
			using var module = LoadCrafted(VisualBasic, offset => Scope(ref offset, 2, 5, Local(Prefix + "a$0", 0)));
			var method = CreatedModule.GetType(module).FindMethod("MoveNext")!;
			Assert.Single(method.CustomDebugInfos);
			var instructions = method.Body!.Instructions;
			// The scopes of the PDB method are the user's problem
			method.Body.PdbMethod = null;
			switch (change) {
			case "new body":
				method.Body = new CilBody();
				method.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
				break;
			case "no body":
				method.Body = null;
				method.IsAbstract = true;
				method.IsStatic = false;
				method.IsVirtual = true;
				break;
			case "start removed":
				instructions.RemoveAt(2);
				break;
			case "end removed":
				instructions.RemoveAt(5);
				break;
			case "end before start":
				var end = instructions[5];
				instructions.RemoveAt(5);
				instructions.Insert(0, end);
				break;
			}
			module.PdbState!.PdbFileKind = PdbFileKind.PortablePDB;
			var logger = new Logger();
			var written = RoundTrip.WriteWithPortablePdb(module, changeOptions: options => options.Logger = logger);
			using var writtenModule = Load(written);
			var writtenMethod = CreatedModule.GetType(writtenModule).FindMethod("MoveNext")!;
			if (change == "nothing") {
				Assert.Empty(logger.Messages);
				Assert.Equal("2-5", GetHoistedScopes(writtenMethod));
			}
			else {
				Assert.StartsWith("The hoisted local scopes aren't written", Assert.Single(logger.Messages), StringComparison.Ordinal);
				Assert.Empty(writtenMethod.CustomDebugInfos);
			}
		}

		[Theory]
		[InlineData(PdbReaderOptions.None, false)]
		[InlineData(PdbReaderOptions.None, true)]
		[InlineData(PdbReaderOptions.MicrosoftComReader, false)]
		[InlineData(PdbReaderOptions.MicrosoftComReader, true)]
		public void ScopesAreTheScopesOfThePortablePdb(PdbReaderOptions options, bool optimize) {
			SkipUnlessWindows();
			using var portable = Load(PortableToWindowsPdbTests.CompileVisualBasic(PdbKind.Portable, optimize, "Root"));
			using var windows = Load(PortableToWindowsPdbTests.CompileVisualBasic(PdbKind.Windows, optimize, "Root"), options);
			var expected = GetHoistedScopes(portable);
			Assert.Equal(3, expected.Count);
			// The compiler's portable PDB also has the locals without a name after the last named one
			Assert.Equal(expected.Select(a => (a.Key, a.Value.TrimEnd(' ', '-'))), GetHoistedScopes(windows).Select(a => (a.Key, a.Value.TrimEnd(' ', '-'))));

			// And if it's written with a portable PDB. The tuple names of a Windows PDB can't be written.
			foreach (var method in windows.GetTypes().SelectMany(a => a.Methods)) {
				foreach (var info in method.CustomDebugInfos.OfType<PdbTupleElementNamesCustomDebugInfo>().ToArray())
					method.CustomDebugInfos.Remove(info);
			}
			windows.PdbState!.PdbFileKind = PdbFileKind.PortablePDB;
			var written = RoundTrip.WriteWithPortablePdb(windows);
			using var writtenModule = Load(written);
			Assert.Equal(PdbFileKind.PortablePDB, writtenModule.PdbState!.PdbFileKind);
			Assert.Equal(GetHoistedScopes(windows), GetHoistedScopes(writtenModule));
		}

		[Theory]
		[InlineData(PdbReaderOptions.None, false)]
		[InlineData(PdbReaderOptions.None, true)]
		[InlineData(PdbReaderOptions.MicrosoftComReader, false)]
		[InlineData(PdbReaderOptions.MicrosoftComReader, true)]
		public void UnchangedLocalsAreWrittenLikeTheCompilerWroteThem(PdbReaderOptions options, bool optimize) {
			SkipUnlessWindows();
			var compiled = PortableToWindowsPdbTests.CompileVisualBasic(PdbKind.Windows, optimize, "Root");
			using var module = Load(compiled, options);
			Assert.Equal(PortableToWindowsPdbTests.Dump(compiled), PortableToWindowsPdbTests.Dump(PortableToWindowsPdbTests.Write(module)));
		}

		static ModuleDefMD LoadWithNegativeIndex() =>
			LoadCrafted(VisualBasic, offset => Scope(ref offset, 1, 3, Local(Prefix + "a$0", 0), Local(Prefix + "b$1", -2)));

		// It was an OverflowException in a checked build
		[Fact]
		public void NegativeIndexIsWritten() {
			using var module = LoadWithNegativeIndex();
			var metadata = Metadata.Create(module, new UniqueChunkList<ByteArrayChunk>(), new MethodBodyChunks(false), new NetResources(4));
			metadata.CreateTables();
			var symbolWriter = new LocalsSymbolWriter();
			using (var writer = new WindowsPdbWriter(symbolWriter, module.PdbState!, metadata) { Logger = new Logger() })
				writer.Write();
			Assert.Equal([(Prefix + "a$0", 0U), (Prefix + "b$1", 0xFFFFFFFE)], symbolWriter.Locals);
		}

		sealed class LocalsSymbolWriter : WindowsPdbWriterDisposeTests.FakeSymbolWriter {
			public readonly List<(string, uint)> Locals = [];
			public override ISymbolDocumentWriter? DefineDocument(string? url, Guid language, Guid languageVendor, Guid documentType) => new Document();
			public override void DefineLocalVariable(string name, uint attributes, uint sigToken, uint addrKind, uint addr1, uint addr2, uint addr3, uint startOffset, uint endOffset) =>
				Locals.Add((name, addr1));

			sealed class Document : ISymbolDocumentWriter {
				public void SetCheckSum(Guid algorithmId, byte[] checkSum) { }
				public void SetSource(byte[] source) { }
			}
		}

		// The same with the real writer
		[Fact]
		public void NegativeIndexIsWrittenToAWindowsPdb() {
			SkipUnlessWindows();
			using var module = LoadWithNegativeIndex();
			var logger = new Logger();
			var written = PortableToWindowsPdbTests.Write(module, logger);
			Assert.Empty(logger.Messages);
			Assert.Equal(["Type -2:" + Prefix + "b$1", "Type 0:" + Prefix + "a$0"], GetHoistedLocals(written));
		}

		// The names and indexes of the hoisted locals in the PDB file, and not only those that have an IL local
		static List<string> GetHoistedLocals(CompiledAssembly assembly) {
			var result = new List<string>();
			using var module = Load(assembly);
			using var reader = SymbolReaderFactory.Create(PdbReaderOptions.None, module.Metadata, assembly.Pdb!)!;
			reader.Initialize(module);
			static IEnumerable<SymbolScope> GetScopes(SymbolScope scope) => scope.Children.SelectMany(GetScopes).Prepend(scope);
			foreach (var method in module.GetTypes().SelectMany(a => a.Methods)) {
				if (reader.GetMethod(method, 1)?.RootScope is SymbolScope root) {
					result.AddRange(GetScopes(root).SelectMany(a => a.Locals).Where(a => a.Name!.StartsWith(Prefix, StringComparison.Ordinal))
						.Select(a => FormattableString.Invariant($"{method.DeclaringType!.Name} {a.Index}:{a.Name}")));
				}
			}
			result.Sort(StringComparer.Ordinal);
			return result;
		}

		// No local is lost or written twice if the user changes something
		[Theory]
		[InlineData("insert instruction", false)]
		[InlineData("insert instruction", true)]
		[InlineData("insert local", true)]
		[InlineData("remove PDB locals", true)]
		[InlineData("remove all locals", true)]
		[InlineData("remove scopes", true)]
		[InlineData("remove sequence points", true)]
		[InlineData("copy body", false)]
		[InlineData("copy body", true)]
		[InlineData("remove infos", true)]
		[InlineData("rename fields", true)]
		public void HoistedLocalsOfAChangedMethodAreWritten(string change, bool readInfosFirst) {
			SkipUnlessWindows();
			var compiled = PortableToWindowsPdbTests.CompileVisualBasic(PdbKind.Windows, optimize: false, "Root");
			var expected = GetHoistedLocals(compiled);
			Assert.True(expected.Count >= 7);
			using var module = Load(compiled);
			var pdbLocals = new List<string>();
			foreach (var method in module.GetTypes().SelectMany(a => a.Methods).Where(a => a.Name == "MoveNext")) {
				var body = method.Body!;
				if (readInfosFirst)
					Assert.NotEmpty(method.CustomDebugInfos);
				pdbLocals.AddRange(GetVariables(method).Where(a => a.Contains(Prefix)).Select(a => method.DeclaringType!.Name + " " + a));
				switch (change) {
				case "insert instruction":
					body.Instructions.Insert(0, OpCodes.Nop.ToInstruction());
					break;
				case "insert local":
					body.Variables.Insert(0, new Local(module.CorLibTypes.Int32));
					break;
				case "remove PDB locals":
					foreach (var scope in GetScopes(body.PdbMethod!.Scope!)) {
						foreach (var local in scope.Variables.Where(a => a.Name.StartsWith(Prefix, StringComparison.Ordinal)).ToArray())
							scope.Variables.Remove(local);
					}
					break;
				case "remove all locals":
					// Only the hoisted locals are left in the PDB, but their Local isn't a local of the method anymore
					foreach (var scope in GetScopes(body.PdbMethod!.Scope!)) {
						foreach (var local in scope.Variables.Where(a => !a.Name.StartsWith(Prefix, StringComparison.Ordinal)).ToArray())
							scope.Variables.Remove(local);
					}
					foreach (var instr in body.Instructions) {
						if (instr.GetLocal(body.Variables) is not null) {
							instr.OpCode = instr.IsLdloc() ? OpCodes.Ldc_I4_0 : OpCodes.Pop;
							instr.Operand = null;
						}
					}
					body.Variables.Clear();
					// The method isn't valid anymore
					body.KeepOldMaxStack = true;
					break;
				case "remove scopes":
					body.PdbMethod = null;
					break;
				case "remove sequence points":
					body.ClearSequencePoints();
					break;
				case "copy body":
					var newBody = new CilBody { InitLocals = body.InitLocals, MaxStack = body.MaxStack };
					foreach (var local in body.Variables)
						newBody.Variables.Add(new Local(local.Type, local.Name));
					var newInstructions = body.Instructions.ToDictionary(a => a, a => new Instruction(a.OpCode, a.Operand));
					foreach (var instr in newInstructions.Values) {
						instr.Operand = instr.Operand switch {
							Instruction target => newInstructions[target],
							Instruction[] targets => targets.Select(a => newInstructions[a]).ToArray(),
							Local local => newBody.Variables[local.Index],
							_ => instr.Operand,
						};
					}
					foreach (var instr in body.Instructions)
						newBody.Instructions.Add(newInstructions[instr]);
					foreach (var eh in body.ExceptionHandlers) {
						Instruction? Get(Instruction? instr) => instr is null ? null : newInstructions[instr];
						newBody.ExceptionHandlers.Add(new ExceptionHandler(eh.HandlerType) {
							TryStart = Get(eh.TryStart),
							TryEnd = Get(eh.TryEnd),
							HandlerStart = Get(eh.HandlerStart),
							HandlerEnd = Get(eh.HandlerEnd),
							FilterStart = Get(eh.FilterStart),
							CatchType = eh.CatchType,
						});
					}
					newBody.UpdateInstructionOffsets();
					if (!readInfosFirst)
						method.Body = newBody;
					else {
						// The user must update the infos that have already been read
						var info = method.CustomDebugInfos.OfType<PdbStateMachineHoistedLocalScopesCustomDebugInfo>().Single();
						for (int i = 0; i < info.Scopes.Count; i++) {
							var scope = info.Scopes[i];
							info.Scopes[i] = new(scope.Start is null ? null : newInstructions[scope.Start], scope.End is null ? null : newInstructions[scope.End]);
						}
						foreach (var other in method.CustomDebugInfos.Where(a => a != info).ToArray())
							method.CustomDebugInfos.Remove(other);
						method.Body = newBody;
					}
					break;
				case "remove infos":
					// Now it's only known what's in PdbScope.Variables
					method.CustomDebugInfos.Clear();
					break;
				case "rename fields":
					foreach (var field in method.DeclaringType!.Fields)
						field.Name = field.Name.String.Replace("_outside$", "_renamed$");
					break;
				}
			}
			if (change == "remove infos") {
				Assert.NotEmpty(pdbLocals);
				expected = pdbLocals;
				expected.Sort(StringComparer.Ordinal);
			}
			else if (change == "rename fields") {
				Assert.Contains(expected, a => a.Contains("_outside$"));
				expected = [.. expected.Select(a => a.Replace("_outside$", "_renamed$")).OrderBy(a => a, StringComparer.Ordinal)];
			}

			var logger = new Logger();
			var written = PortableToWindowsPdbTests.Write(module, logger);
			Assert.Empty(logger.Messages);
			Assert.Equal(expected, GetHoistedLocals(written));
		}

		sealed class Logger : ILogger {
			public readonly List<string> Messages = [];
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				var message = string.Format(CultureInfo.InvariantCulture, format, args);
				Assert.True(loggerEvent != LoggerEvent.Error, message);
				Messages.Add(message);
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent > LoggerEvent.Warning;
		}
	}
}
