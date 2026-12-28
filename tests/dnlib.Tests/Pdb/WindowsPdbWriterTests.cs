// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.Dss;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The Windows PDB writer: the debug info that it writes with the native COM writer, the streams and files
	/// that it writes to, and the debug info that it can't write. A writer error is reported to the logger of the
	/// options. If the logger doesn't throw, the debug info that can't be written is skipped and the rest of the
	/// PDB is written.
	/// </summary>
	public class WindowsPdbWriterTests {
		static void SkipUnlessWindows() =>
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "A Windows PDB can only be created on Windows");

		static ModuleDefMD Load() =>
			ModuleDefMD.Load(DebugInfoSource.CompiledWithWindowsPdb.Image, new ModuleCreationOptions {
				PdbFileOrData = DebugInfoSource.CompiledWithWindowsPdb.Pdb,
				TryToLoadPdbFromDisk = false,
			});

		sealed class ErrorCollector : ILogger {
			public readonly List<string> Errors = [];
			public readonly List<string> Warnings = [];
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				if (loggerEvent == LoggerEvent.Error)
					Errors.Add(string.Format(CultureInfo.InvariantCulture, format, args));
				else if (loggerEvent == LoggerEvent.Warning)
					Warnings.Add(string.Format(CultureInfo.InvariantCulture, format, args));
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent is not (LoggerEvent.Error or LoggerEvent.Warning);
		}

		static ModuleWriterOptions CreateOptions(ModuleDef module, ILogger? logger, PdbWriterOptions pdbOptions = PdbWriterOptions.None) {
			var options = new ModuleWriterOptions(module) { WritePdb = true, PdbFileName = "written.pdb", PdbOptions = pdbOptions };
			if (logger is not null)
				options.Logger = logger;
			return options;
		}

		// Writes the module and a Windows PDB to memory
		static CompiledAssembly Write(ModuleDef module, ILogger? logger = null, PdbWriterOptions pdbOptions = PdbWriterOptions.None) {
			var options = CreateOptions(module, logger, pdbOptions);
			var pdb = new MemoryStream();
			options.PdbStream = pdb;
			var image = new MemoryStream();
			module.Write(image, options);
			return new CompiledAssembly(image.ToArray(), pdb.ToArray());
		}

		static ModuleDefMD LoadWritten(CompiledAssembly written) => RoundTrip.LoadWithPdb(written.Image, written.Pdb!);

		// The lines of the sequence points of a method, in the order of its instructions
		static string GetLines(MethodDef method) =>
			string.Join(",", method.Body!.GetSequencePoints().Select(a => a.Value.StartLine));

		static T GetInfo<T>(MethodDef method) where T : PdbCustomDebugInfo => method.CustomDebugInfos.OfType<T>().Single();

		static MethodDef GetStateMachineMethod(ModuleDef module) =>
			module.GetTypes().SelectMany(a => a.Methods).Single(a => a.CustomDebugInfos.OfType<PdbAsyncMethodCustomDebugInfo>().Any());

		// The debug info that the writer can't write is an error. If the error is ignored, the rest of the
		// method's debug info and the other methods are written.
		[Theory]
		[InlineData("null info", "Custom debug info is null")]
		[InlineData("async method without the method it was created for", "KickoffMethod is null")]
		[InlineData("async method of another module", "is not defined in this module")]
		[InlineData("async step without a yield instruction", "YieldInstruction is null")]
		[InlineData("async step without a method", "BreakpointMethod is null")]
		[InlineData("async step without an instruction to continue at", "BreakpointInstruction is null")]
		[InlineData("two async steps at the same yield instruction", "same yield instruction")]
		[InlineData("async step that continues in a method without a body", "Method body is null")]
		[InlineData("async step that continues at an instruction of another method", "Async method instruction has been removed")]
		[InlineData("entry point of another module", "PDB user entry point method")]
		[InlineData("null scope", "PDB scope is null")]
		[InlineData("scope that is in the method twice", "PDB scope is used more than once in the method")]
		[InlineData("root scope that is its own child", "PDB scope is used more than once in the method")]
		[InlineData("scope that ends before it starts", "PDB scope's end instruction is before its start instruction")]
		[InlineData("scope that isn't in its parent", "PDB scope isn't inside its parent scope")]
		[InlineData("scope with an instruction of another method", "Instruction was removed from the body but is referenced from PdbScope")]
		[InlineData("351 nested scopes", "Too many PdbScopes")]
		[InlineData("null local", "PDB local is null")]
		[InlineData("local without a local", "has no local (PdbLocal.Local is null)")]
		[InlineData("local that isn't in the body", "isn't a local of the method body")]
		[InlineData("local of a method without locals", "has no local signature token")]
		// Fixed in this commit: NullReferenceException
		[InlineData("null constant", "PDB constant is null")]
		[InlineData("more than 65535 using counts", "UsingCounts contains more than 0xFFFF elements")]
		[InlineData("forwarded to a null method", "Method is null")]
		[InlineData("forwarded to a field", "Not a method")]
		[InlineData("hoisted local scope without a start", "Instruction is null")]
		[InlineData("hoisted local scope with an instruction of another method", "Instruction is missing in body")]
		[InlineData("state machine without a type", "State machine type is null")]
		[InlineData("state machine type name with a zero character", "String contains a NUL char")]
		[InlineData("null dynamic local", "Dynamic local is null")]
		[InlineData("null tuple names", "Tuple name info is null")]
		[InlineData("null tuple element name", "String is null")]
		[InlineData("tuple element name with a zero character", "String contains a NUL char")]
		[InlineData("state machine state that can't be encoded", "state or syntax offset that can't be encoded")]
		// Fixed in this commit: the value was changed without an error
		[InlineData("local with a zero character", "Local name contains a NUL char")]
		[InlineData("constant with a zero character", "Constant name contains a NUL char")]
		[InlineData("namespace with a zero character", "Namespace (using) contains a NUL char")]
		[InlineData("IntPtr constant with more than 32 bits", "too big for a Windows PDB")]
		[InlineData("UIntPtr constant with more than 32 bits", "too big for a Windows PDB")]
		// Fixed in this commit: an exception of the native writer or of the COM marshaler
		[InlineData("byte array constant", "has an unsupported type: System.Byte[]")]
		[InlineData("Guid constant", "has an unsupported type: System.Guid")]
		[InlineData("TimeSpan constant", "has an unsupported type: System.TimeSpan")]
		[InlineData("DBNull constant", "has an unsupported type: System.DBNull")]
		[InlineData("object constant", "has an unsupported type: System.Object")]
		[InlineData("null namespace", "Namespace (using) is null")]
		[InlineData("null document name", "Document name is null")]
		// Fixed in this commit: NullReferenceException
		[InlineData("null source code", "Source code blob is null")]
		[InlineData("65508 bytes of custom debug info", "too much custom debug info")]
		[InlineData("5456 async steps", "too many steps")]
		public void DebugInfoThatCanNotBeWrittenIsSkippedIfTheErrorIsIgnored(string what, string expectedError) {
			SkipUnlessWindows();
			string sumLines, lambdaLines;
			var logger = new ErrorCollector();
			CompiledAssembly written;
			using (var module = Load())
			using (var otherModule = Load()) {
				var method = DebugInfoSource.GetMethod(module, "Sum");
				var otherMethod = DebugInfoSource.GetMethod(module, "NoLocals");
				var methodOfOtherModule = DebugInfoSource.GetMethod(otherModule, "Sum");
				var instructions = method.Body!.Instructions;
				var root = DebugInfoSource.GetRootScope(module, "Sum");
				var infos = method.CustomDebugInfos;
				sumLines = GetLines(method);
				lambdaLines = GetLines(DebugInfoSource.GetMethod(module, "Lambda"));
				void AddAsyncStep(PdbAsyncStepInfo step) {
					var asyncMethod = new PdbAsyncMethodCustomDebugInfo(otherMethod);
					asyncMethod.StepInfos.Add(step);
					infos.Add(asyncMethod);
				}
				PdbDynamicLocalsCustomDebugInfo dynamicLocals;
				PdbTupleElementNamesCustomDebugInfo tupleNames;
				PdbTupleElementNames names;
				switch (what) {
				case "null info":
					infos.Add(null!);
					break;
				case "async method without the method it was created for":
					infos.Add(new PdbAsyncMethodCustomDebugInfo(null!));
					break;
				case "async method of another module":
					infos.Add(new PdbAsyncMethodCustomDebugInfo(methodOfOtherModule));
					break;
				case "async step without a yield instruction":
					AddAsyncStep(new PdbAsyncStepInfo(null!, method, instructions[1]));
					break;
				case "async step without a method":
					AddAsyncStep(new PdbAsyncStepInfo(instructions[0], null!, instructions[1]));
					break;
				case "async step without an instruction to continue at":
					AddAsyncStep(new PdbAsyncStepInfo(instructions[0], method, null!));
					break;
				case "two async steps at the same yield instruction":
					AddAsyncStep(new PdbAsyncStepInfo(instructions[0], method, instructions[1]));
					GetInfo<PdbAsyncMethodCustomDebugInfo>(method).StepInfos.Add(new PdbAsyncStepInfo(instructions[0], method, instructions[2]));
					break;
				case "async step that continues in a method without a body":
					var constants = DebugInfoSource.GetMethod(module, "Constants");
					constants.Body = null;
					AddAsyncStep(new PdbAsyncStepInfo(instructions[0], constants, instructions[1]));
					break;
				case "async step that continues at an instruction of another method":
					AddAsyncStep(new PdbAsyncStepInfo(instructions[0], otherMethod, instructions[1]));
					break;
				case "entry point of another module":
					module.PdbState!.UserEntryPoint = methodOfOtherModule;
					break;
				case "null scope":
					root.Scopes.Add(null!);
					break;
				case "scope that is in the method twice":
					var twice = new PdbScope { Start = instructions[1], End = instructions[2] };
					root.Scopes.Add(twice);
					root.Scopes.Add(twice);
					break;
				case "root scope that is its own child":
					// An empty root scope with one scope that covers the whole method, like the readers return it
					root.Variables.Clear();
					root.Constants.Clear();
					root.Namespaces.Clear();
					root.Scopes.Clear();
					root.Start = instructions[0];
					root.End = null;
					root.Scopes.Add(root);
					break;
				case "scope that ends before it starts":
					root.Scopes.Add(new PdbScope { Start = instructions[3], End = instructions[1] });
					break;
				case "scope that isn't in its parent":
					var parent = new PdbScope { Start = instructions[2], End = instructions[3] };
					parent.Scopes.Add(new PdbScope { Start = instructions[1], End = instructions[4] });
					root.Scopes.Add(parent);
					break;
				case "scope with an instruction of another method":
					root.Scopes.Add(new PdbScope { Start = instructions[1], End = otherMethod.Body!.Instructions[0] });
					break;
				case "351 nested scopes":
					AddNestedScopes(root, instructions[0], 350);
					break;
				case "null local":
					root.Variables.Add(null!);
					break;
				case "null constant":
					root.Constants.Add(null!);
					break;
				case "local without a local":
					root.Variables.Add(new PdbLocal(null!, "noLocal", PdbLocalAttributes.None));
					break;
				case "local that isn't in the body":
					root.Variables.Add(new PdbLocal(new Local(module.CorLibTypes.Int32), "notInBody", PdbLocalAttributes.None));
					break;
				case "local of a method without locals":
					var noLocals = DebugInfoSource.GetMethod(module, "Constants");
					Assert.Empty(noLocals.Body!.Variables);
					DebugInfoSource.GetRootScope(module, "Constants").Variables.Add(new PdbLocal(method.Body.Variables[0], "local", PdbLocalAttributes.None));
					break;
				case "more than 65535 using counts":
					var usingGroups = new PdbUsingGroupsCustomDebugInfo();
					for (int i = 0; i < 0x10000; i++)
						usingGroups.UsingCounts.Add(1);
					infos.Add(usingGroups);
					break;
				case "forwarded to a null method":
					infos.Add(new PdbForwardMethodInfoCustomDebugInfo(null!));
					break;
				case "forwarded to a field":
					var field = new MemberRefUser(module, "Field", new FieldSig(module.CorLibTypes.Int32), method.DeclaringType);
					infos.Add(new PdbForwardMethodInfoCustomDebugInfo(field));
					break;
				case "hoisted local scope without a start":
					var hoisted = new PdbStateMachineHoistedLocalScopesCustomDebugInfo();
					hoisted.Scopes.Add(new StateMachineHoistedLocalScope(null, instructions[1]));
					infos.Add(hoisted);
					break;
				case "hoisted local scope with an instruction of another method":
					hoisted = new PdbStateMachineHoistedLocalScopesCustomDebugInfo();
					hoisted.Scopes.Add(new StateMachineHoistedLocalScope(otherMethod.Body!.Instructions[0], instructions[1]));
					infos.Add(hoisted);
					break;
				case "state machine without a type":
					infos.Add(new PdbStateMachineTypeNameCustomDebugInfo(null!));
					break;
				case "state machine type name with a zero character":
					infos.Add(new PdbStateMachineTypeNameCustomDebugInfo(new TypeDefUser("a\0b")));
					break;
				case "null dynamic local":
					dynamicLocals = new PdbDynamicLocalsCustomDebugInfo();
					dynamicLocals.Locals.Add(null!);
					infos.Add(dynamicLocals);
					break;
				case "null tuple names":
					tupleNames = new PdbTupleElementNamesCustomDebugInfo();
					tupleNames.Names.Add(null!);
					infos.Add(tupleNames);
					break;
				case "null tuple element name":
				case "tuple element name with a zero character":
					tupleNames = new PdbTupleElementNamesCustomDebugInfo();
					names = new PdbTupleElementNames { Name = "local", Local = method.Body.Variables[0] };
					names.TupleElementNames.Add(what == "null tuple element name" ? null! : "a\0b");
					tupleNames.Names.Add(names);
					infos.Add(tupleNames);
					break;
				case "local with a zero character":
					root.Variables.Add(new PdbLocal(method.Body.Variables[0], "a\0b", PdbLocalAttributes.None));
					break;
				case "constant with a zero character":
					root.Constants.Add(new PdbConstant("a\0b", module.CorLibTypes.Int32, 1));
					break;
				case "namespace with a zero character":
					root.Namespaces.Add("Ua\0b");
					break;
				case "IntPtr constant with more than 32 bits":
					Assert.SkipWhen(IntPtr.Size == 4, "IntPtr has 32 bits in a 32-bit process");
					root.Constants.Add(new PdbConstant("big", module.CorLibTypes.IntPtr, new IntPtr(0x123456789A)));
					break;
				case "UIntPtr constant with more than 32 bits":
					Assert.SkipWhen(IntPtr.Size == 4, "UIntPtr has 32 bits in a 32-bit process");
					root.Constants.Add(new PdbConstant("big", module.CorLibTypes.UIntPtr, new UIntPtr(0x123456789A)));
					break;
				case "byte array constant":
					root.Constants.Add(new PdbConstant("bad", module.CorLibTypes.Object, new byte[] { 1, 2 }));
					break;
				case "Guid constant":
					root.Constants.Add(new PdbConstant("bad", module.CorLibTypes.Object, Guid.Empty));
					break;
				case "TimeSpan constant":
					root.Constants.Add(new PdbConstant("bad", module.CorLibTypes.Object, TimeSpan.Zero));
					break;
				case "DBNull constant":
					root.Constants.Add(new PdbConstant("bad", module.CorLibTypes.Object, DBNull.Value));
					break;
				case "object constant":
					root.Constants.Add(new PdbConstant("bad", module.CorLibTypes.Object, new object()));
					break;
				case "null namespace":
					root.Namespaces.Add(null!);
					break;
				case "null document name":
					module.PdbState!.Add(new PdbDocument { Url = null! });
					break;
				case "null source code":
					module.PdbState!.Documents.First().CustomDebugInfos.Add(new PdbEmbeddedSourceCustomDebugInfo(null!));
					break;
				case "65508 bytes of custom debug info":
					infos.Add(new PdbEditAndContinueLocalSlotMapCustomDebugInfo(new byte[65508 - 12]));
					break;
				case "5456 async steps":
					AddAsyncSteps(otherMethod, method, 5456);
					break;
				case "state machine state that can't be encoded":
					var stateMap = new PdbEditAndContinueStateMachineStateMapDebugInfo();
					stateMap.StateMachineStates.Add(new StateMachineStateInfo(0, (StateMachineState)0x10000000));
					infos.Add(stateMap);
					break;
				default:
					throw new InvalidOperationException();
				}

				written = Write(module, logger);
			}

			Assert.Contains(logger.Errors, a => a.Contains(expectedError));
			// The managed reader reads at most 100 nested scopes
			var readerOptions = what == "351 nested scopes" ? PdbReaderOptions.MicrosoftComReader : PdbReaderOptions.None;
			using (var module = ModuleDefMD.Load(written.Image, new ModuleCreationOptions { PdbFileOrData = written.Pdb, PdbOptions = readerOptions, TryToLoadPdbFromDisk = false })) {
				Assert.Equal(sumLines, GetLines(DebugInfoSource.GetMethod(module, "Sum")));
				Assert.Equal(lambdaLines, GetLines(DebugInfoSource.GetMethod(module, "Lambda")));
			}
		}

		// Fixed in this commit: the upper bits were ignored without an error, eg. line 0x1000005 was read as line 5
		[Theory]
		[InlineData(0xFFFFFF, 0xFFFF, 0xFFFFFF, 0xFFFF, 0xFFFFFF, 0xFFFF, 0xFFFFFF, 0xFFFF, false)]
		[InlineData(0x1000005, 70000, 0x1000005, 70001, 0xFFFFFF, 0xFFFF, 0xFFFFFF, 0xFFFF, true)]
		[InlineData(5, 65535, 5, 65536, 5, 65535, 5, 65535, true)]
		[InlineData(-1, -1, 5, -1, 0, 0, 5, 0, true)]
		public void LinesAndColumnsThatDoNotFitAreErrors(int startLine, int startColumn, int endLine, int endColumn,
			int newStartLine, int newStartColumn, int newEndLine, int newEndColumn, bool isError) {
			SkipUnlessWindows();
			var logger = new ErrorCollector();
			CompiledAssembly written;
			using (var module = Load()) {
				var body = DebugInfoSource.GetMethod(module, "Sum").Body!;
				body.SetSequencePoint(body.Instructions[0], new SequencePoint(module.PdbState!.Documents.First(), startLine, startColumn, endLine, endColumn));
				written = Write(module, logger);
			}

			Assert.Equal(isError ? 1 : 0, logger.Errors.Count);
			if (isError)
				Assert.Contains("Invalid sequence point", logger.Errors[0], StringComparison.Ordinal);
			using (var module = LoadWritten(written)) {
				var body = DebugInfoSource.GetMethod(module, "Sum").Body!;
				var point = body.GetSequencePoint(body.Instructions[0])!;
				Assert.Equal((newStartLine, newStartColumn, newEndLine, newEndColumn), (point.StartLine, point.StartColumn, point.EndLine, point.EndColumn));
			}
		}

		// Fixed in this commit: the name was cut without an error
		[Fact]
		public void DocumentNameWithAZeroCharacterIsAnError() {
			SkipUnlessWindows();
			var logger = new ErrorCollector();
			CompiledAssembly written;
			using (var module = Load()) {
				module.PdbState!.Documents.First().Url = "ab\0cd.cs";
				written = Write(module, logger);
			}

			Assert.Contains("Document name contains a NUL char", Assert.Single(logger.Errors), StringComparison.Ordinal);
			using (var module = LoadWritten(written))
				Assert.Contains(module.PdbState!.Documents, a => a.Url == "ab");
		}

		static void AddAsyncSteps(MethodDef method, MethodDef kickoffMethod, int count) {
			for (int i = 0; i <= count; i++)
				method.Body!.Instructions.Insert(0, OpCodes.Nop.ToInstruction());
			var info = new PdbAsyncMethodCustomDebugInfo(kickoffMethod);
			for (int i = 0; i < count; i++)
				info.StepInfos.Add(new PdbAsyncStepInfo(method.Body!.Instructions[i], method, method.Body.Instructions[i + 1]));
			method.CustomDebugInfos.Add(info);
		}

		[Fact]
		public void BiggestCustomDebugInfoAndMostAsyncStepsAreWritten() {
			SkipUnlessWindows();
			CompiledAssembly written;
			using (var module = Load()) {
				AddAsyncSteps(DebugInfoSource.GetMethod(module, "NoLocals"), DebugInfoSource.GetMethod(module, "Sum"), 5455);
				var infos = DebugInfoSource.GetMethod(module, "Lambda").CustomDebugInfos;
				infos.Clear();
				infos.Add(new PdbEditAndContinueLocalSlotMapCustomDebugInfo(new byte[65504 - 12]));
				written = Write(module);
			}

			using (var module = LoadWritten(written)) {
				Assert.Equal(65504 - 12, GetInfo<PdbEditAndContinueLocalSlotMapCustomDebugInfo>(DebugInfoSource.GetMethod(module, "Lambda")).Data.Length);
				Assert.Equal(5455, GetInfo<PdbAsyncMethodCustomDebugInfo>(DebugInfoSource.GetMethod(module, "NoLocals")).StepInfos.Count);
			}
		}

		// The PDB of a C++/CLI file can have more than one, but the native writer can only write one
		[Fact]
		public void OnlyTheFirstSourceLinkIsWrittenWithAWarning() {
			SkipUnlessWindows();
			var logger = new ErrorCollector();
			CompiledAssembly written;
			using (var module = Load()) {
				module.CustomDebugInfos.Add(new PdbSourceLinkCustomDebugInfo([1, 2]));
				Write(module, logger);
				Assert.Empty(logger.Warnings);
				module.CustomDebugInfos.Add(new PdbSourceLinkCustomDebugInfo([3]));
				written = Write(module, logger);
			}
			Assert.Empty(logger.Errors);
			Assert.Contains("more than one source link", Assert.Single(logger.Warnings), StringComparison.Ordinal);
			using (var module = LoadWritten(written))
				Assert.Equal(new byte[] { 1, 2 }, module.CustomDebugInfos.OfType<PdbSourceLinkCustomDebugInfo>().Single().FileBlob);
		}

		// Adds scopes to a scope, each one in the one before it
		static void AddNestedScopes(PdbScope scope, Instruction start, int count) {
			for (int i = 0; i < count; i++) {
				var inner = new PdbScope { Start = start, End = null };
				scope.Scopes.Add(inner);
				scope = inner;
			}
		}

		// Fixed in this commit: COMException from the native writer
		[Fact, Trait(TestCategories.Name, TestCategories.Slow)]
		public void TooManyTypesWithDebugInfoAreAnError() {
			SkipUnlessWindows();
			var module = new ModuleDefUser("Types.dll");
			new AssemblyDefUser("Types").Modules.Add(module);
			module.CreatePdbState(PdbFileKind.WindowsPDB);
			var document = new PdbDocument("a.cs", PdbDocumentConstants.LanguageCSharp, PdbDocumentConstants.LanguageVendorMicrosoft, PdbDocumentConstants.DocumentTypeText, Guid.Empty, []);
			for (int i = 0; i < 66000; i++) {
				var type = new TypeDefUser("N", "T" + i.ToString(CultureInfo.InvariantCulture), module.CorLibTypes.Object.TypeDefOrRef);
				var method = new MethodDefUser("M", MethodSig.CreateStatic(module.CorLibTypes.Void), MethodAttributes.Static) { Body = new CilBody() };
				method.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
				method.Body.SetSequencePoint(method.Body.Instructions[0], new SequencePoint(document, 1, 1, 1, 2));
				type.Methods.Add(method);
				module.Types.Add(type);
			}
			var logger = new ErrorCollector();
			Write(module, logger);
			Assert.Contains("the PDB could be too big", Assert.Single(logger.Errors), StringComparison.Ordinal);
		}

		// A method can have 256 levels of scopes (the root scope and 255 nested scopes). The native writer needs
		// stack for each level.
		// Fixed in this commit: the limit was 1000 levels, and about 680 levels crashed the process with a stack
		// overflow in the native writer. 351 or more levels are an error now (see above).
		[Fact]
		public void MethodCanHave350LevelsOfScopes() {
			SkipUnlessWindows();
			var logger = new ErrorCollector();
			CompiledAssembly written;
			using (var module = Load()) {
				var method = DebugInfoSource.GetMethod(module, "Sum");
				AddNestedScopes(DebugInfoSource.GetRootScope(module, "Sum"), method.Body!.Instructions[0], 349);
				written = Write(module, logger);
			}

			Assert.Empty(logger.Errors);
			// The managed reader reads at most 100 nested scopes
			using (var module = ModuleDefMD.Load(written.Image, new ModuleCreationOptions { PdbFileOrData = written.Pdb, PdbOptions = PdbReaderOptions.MicrosoftComReader, TryToLoadPdbFromDisk = false })) {
				var scope = DebugInfoSource.GetRootScope(module, "Sum");
				int depth = 0;
				while (scope.Scopes.Count != 0) {
					scope = scope.Scopes[scope.Scopes.Count - 1];
					depth++;
				}
				Assert.Equal(349, depth);
			}
		}

		// A method is written to the PDB if it has debug info, even without a PdbMethod: a local with a name or
		// with attributes, or a sequence point
		[Theory]
		[InlineData("local with a name")]
		[InlineData("local with attributes")]
		[InlineData("sequence points")]
		public void MethodWithoutAPdbMethodIsWrittenIfItHasDebugInfo(string what) {
			SkipUnlessWindows();
			string lines;
			CompiledAssembly written;
			using (var module = Load()) {
				var method = DebugInfoSource.GetMethod(module, "Sum");
				var body = method.Body!;
				lines = GetLines(method);
				body.PdbMethod = null;
				Assert.NotNull(body.Variables[0].Name);
				if (what != "local with a name") {
					foreach (var local in body.Variables)
						local.Name = null;
					if (what == "local with attributes")
						body.Variables[0].Attributes = PdbLocalAttributes.DebuggerHidden;
				}
				written = Write(module);
			}

			using (var module = LoadWritten(written)) {
				var method = DebugInfoSource.GetMethod(module, "Sum");
				Assert.NotNull(method.Body!.PdbMethod);
				Assert.Equal(lines, GetLines(method));
			}
		}

		// A local of a scope is written if it has a name or attributes. One without both isn't written: it has
		// nothing that a debugger could show. One with attributes but without a name has an empty name.
		[Theory]
		[InlineData("name", PdbLocalAttributes.None, "name:None")]
		[InlineData("name", PdbLocalAttributes.DebuggerHidden, "name:DebuggerHidden")]
		[InlineData(null, PdbLocalAttributes.DebuggerHidden, ":DebuggerHidden")]
		[InlineData(null, PdbLocalAttributes.None, "not written")]
		// An empty name is no name: such a local was written until the name of a local could no longer be null
		[InlineData("", PdbLocalAttributes.DebuggerHidden, ":DebuggerHidden")]
		[InlineData("", PdbLocalAttributes.None, "not written")]
		public void LocalIsWrittenIfItHasANameOrAttributes(string? name, PdbLocalAttributes attributes, string expected) {
			SkipUnlessWindows();
			CompiledAssembly written;
			int index, localsBefore;
			using (var module = Load()) {
				var root = DebugInfoSource.GetRootScope(module, "Sum");
				var all = DebugInfoSource.GetScopes(root).SelectMany(a => a.Variables).ToArray();
				localsBefore = all.Length;
				var local = all[0];
				index = local.Index;
				local.Name = name;
				local.Attributes = attributes;
				written = Write(module);
			}

			using (var module = LoadWritten(written)) {
				var all = DebugInfoSource.GetScopes(DebugInfoSource.GetRootScope(module, "Sum")).SelectMany(a => a.Variables).ToArray();
				var local = all.SingleOrDefault(a => a.Index == index);
				Assert.Equal(expected, local is null ? "not written" : local.Name + ":" + local.Attributes);
				// The other locals are still written
				Assert.Equal(localsBefore - (local is null ? 1 : 0), all.Length);
			}
		}

		// A scope without an end instruction ends at the end of the method
		[Fact]
		public void ScopeWithoutAnEndEndsAtTheEndOfTheMethod() {
			SkipUnlessWindows();
			CompiledAssembly written;
			uint startOffset;
			using (var module = Load()) {
				var method = DebugInfoSource.GetMethod(module, "Sum");
				var instructions = method.Body!.Instructions;
				var root = DebugInfoSource.GetRootScope(module, "Sum");
				var scope = new PdbScope { Start = instructions[2], End = null };
				scope.Variables.Add(new PdbLocal(method.Body.Variables[0], "toTheEnd", PdbLocalAttributes.None));
				root.Scopes.Add(scope);
				startOffset = (uint)instructions.Take(2).Sum(a => a.GetSize());
				written = Write(module);
			}

			using (var module = LoadWritten(written)) {
				var scope = DebugInfoSource.GetScopes(DebugInfoSource.GetRootScope(module, "Sum")).Single(a => a.Variables.Any(b => b.Name == "toTheEnd"));
				Assert.Equal(startOffset, scope.Start!.Offset);
				Assert.Null(scope.End);
			}
		}

		// Fixed in this commit: they were written in the user's order, and Pdb2Pdb ignored the scopes that aren't sorted
		[Fact]
		public void ScopesAreSorted() {
			SkipUnlessWindows();
			CompiledAssembly written;
			using (var module = Load()) {
				var root = DebugInfoSource.GetRootScope(module, "Sum");
				var instructions = DebugInfoSource.GetMethod(module, "Sum").Body!.Instructions;
				var parent = new PdbScope { Start = instructions[0], End = null };
				root.Scopes.Clear();
				root.Scopes.Add(parent);
				foreach (var (start, end) in new[] { (4, 5), (1, 2), (2, 3), (2, 4), (0, 1) }) {
					var scope = new PdbScope { Start = instructions[start], End = instructions[end] };
					scope.Constants.Add(new PdbConstant($"c{start}_{end}", module.CorLibTypes.Int32, 1));
					parent.Scopes.Add(scope);
				}
				written = Write(module);
				// The user's list isn't changed
				Assert.Equal("c4_5", parent.Scopes[0].Constants[0].Name);
			}

			using (var module = LoadWritten(written)) {
				var names = new List<string>();
				void AddNames(PdbScope scope) {
					names.AddRange(scope.Constants.Select(a => a.Name).Where(a => a.Length == 4 && a[2] == '_'));
					foreach (var child in scope.Scopes)
						AddNames(child);
				}
				AddNames(DebugInfoSource.GetRootScope(module, "Sum"));
				Assert.Equal(new[] { "c0_1", "c1_2", "c2_3", "c2_4", "c4_5" }, names);
			}
		}

		// A local that the debugger hides is a compiler generated local in a Windows PDB
		[Fact]
		public void HiddenLocalIsWrittenAsACompilerGeneratedLocal() {
			SkipUnlessWindows();
			CompiledAssembly written;
			using (var module = Load()) {
				var local = DebugInfoSource.GetLocal(module, "Sum", "sum");
				Assert.Equal(PdbLocalAttributes.None, local.Attributes);
				local.Attributes = PdbLocalAttributes.DebuggerHidden;
				written = Write(module);
			}

			using (var module = LoadWritten(written)) {
				Assert.Equal(PdbLocalAttributes.DebuggerHidden, DebugInfoSource.GetLocal(module, "Sum", "sum").Attributes);
				Assert.Equal(PdbLocalAttributes.None, DebugInfoSource.GetLocal(module, "Sum", "i").Attributes);
			}
		}

		// The async debug info has the catch handler that the compiler adds to the state machine and a step can
		// continue in another method
		[Fact]
		public void CatchHandlerAndAStepThatContinuesInAnotherMethodAreWritten() {
			SkipUnlessWindows();
			CompiledAssembly written;
			string moveNextName;
			uint catchOffset, otherOffset;
			using (var module = Load()) {
				var moveNext = GetStateMachineMethod(module);
				moveNextName = moveNext.FullName;
				var asyncInfo = GetInfo<PdbAsyncMethodCustomDebugInfo>(moveNext);
				var handler = moveNext.Body!.ExceptionHandlers.Last();
				asyncInfo.CatchHandlerInstruction = handler.HandlerStart;
				catchOffset = handler.HandlerStart!.Offset;
				var otherMethod = DebugInfoSource.GetMethod(module, "Sum");
				var otherInstruction = otherMethod.Body!.Instructions[3];
				otherOffset = otherInstruction.Offset;
				var step = asyncInfo.StepInfos[0];
				asyncInfo.StepInfos[0] = new PdbAsyncStepInfo(step.YieldInstruction, otherMethod, otherInstruction);
				written = Write(module);
			}

			using (var module = LoadWritten(written)) {
				var moveNext = module.GetTypes().SelectMany(a => a.Methods).Single(a => a.FullName == moveNextName);
				var asyncInfo = GetInfo<PdbAsyncMethodCustomDebugInfo>(moveNext);
				Assert.Equal(catchOffset, asyncInfo.CatchHandlerInstruction!.Offset);
				Assert.Equal("Sum", asyncInfo.StepInfos[0].BreakpointMethod.Name);
				Assert.Equal(otherOffset, asyncInfo.StepInfos[0].BreakpointInstruction.Offset);
				Assert.Same(moveNext, asyncInfo.StepInfos[1].BreakpointMethod);
			}
		}

		// The tuple element names of a constant have the scope of the constant
		[Fact]
		public void TupleElementNamesOfAConstantHaveItsScope() {
			SkipUnlessWindows();
			CompiledAssembly written;
			uint startOffset, endOffset;
			using (var module = Load()) {
				var method = DebugInfoSource.GetMethod(module, "Sum");
				var instructions = method.Body!.Instructions;
				var tupleNames = new PdbTupleElementNamesCustomDebugInfo();
				var names = new PdbTupleElementNames { Name = "constant", ScopeStart = instructions[1], ScopeEnd = instructions[4] };
				names.TupleElementNames.Add("first");
				names.TupleElementNames.Add("second");
				tupleNames.Names.Add(names);
				method.CustomDebugInfos.Add(tupleNames);
				startOffset = instructions[1].Offset;
				endOffset = instructions[4].Offset;
				written = Write(module);
			}

			using (var module = LoadWritten(written)) {
				var names = GetInfo<PdbTupleElementNamesCustomDebugInfo>(DebugInfoSource.GetMethod(module, "Sum")).Names.Single();
				Assert.True(names.IsConstant);
				Assert.Equal("constant", names.Name);
				Assert.Equal(new[] { "first", "second" }, names.TupleElementNames);
				Assert.Equal(startOffset, names.ScopeStart!.Offset);
				Assert.Equal(endOffset, names.ScopeEnd!.Offset);
			}
		}

		// The name of a generic state machine type is written without its number of generic parameters, like the
		// compiler writes it. The reader finds the type with the number.
		[Fact]
		public void StateMachineTypeNameIsWrittenWithoutTheGenericArity() {
			SkipUnlessWindows();
			CompiledAssembly written;
			string typeName;
			using (var module = Load()) {
				var kickoff = DebugInfoSource.GetMethod(module, "Async");
				var type = GetInfo<PdbStateMachineTypeNameCustomDebugInfo>(kickoff).Type;
				type.Name = type.Name + "`1";
				typeName = type.Name;
				written = Write(module);
			}

			using (var module = LoadWritten(written)) {
				var kickoff = DebugInfoSource.GetMethod(module, "Async");
				Assert.Equal(typeName, GetInfo<PdbStateMachineTypeNameCustomDebugInfo>(kickoff).Type.Name);
			}
		}

		// Fixed in this commit: everything after the last ` was removed, so the type wasn't found
		[Theory]
		[InlineData("a`b")]
		[InlineData("a`")]
		[InlineData("a`b`1")]
		[InlineData("a`1b")]
		public void StateMachineTypeNameCanHaveABacktick(string name) {
			SkipUnlessWindows();
			CompiledAssembly written;
			using (var module = Load()) {
				GetInfo<PdbStateMachineTypeNameCustomDebugInfo>(DebugInfoSource.GetMethod(module, "Async")).Type.Name = name;
				written = Write(module);
			}

			using (var module = LoadWritten(written))
				Assert.Equal(name, GetInfo<PdbStateMachineTypeNameCustomDebugInfo>(DebugInfoSource.GetMethod(module, "Async")).Type.Name);
		}

		// The PDB only has the name of the nested type.
		// Fixed in this commit: there was no message
		[Fact]
		public void StateMachineTypeThatIsNotANestedTypeIsAWarning() {
			SkipUnlessWindows();
			var logger = new ErrorCollector();
			using var module = Load();
			var type = GetInfo<PdbStateMachineTypeNameCustomDebugInfo>(DebugInfoSource.GetMethod(module, "Async")).Type;
			type.DeclaringType!.NestedTypes.Remove(type);
			type.Attributes = TypeAttributes.NotPublic;
			module.Types.Add(type);
			Write(module, logger);
			Assert.Empty(logger.Errors);
			Assert.Contains("isn't a nested type of the type of its method", Assert.Single(logger.Warnings), StringComparison.Ordinal);
		}

		// Fixed in this commit: there was no message
		[Fact]
		public void SequencePointWithoutADocumentIsAWarning() {
			SkipUnlessWindows();
			var logger = new ErrorCollector();
			using var module = Load();
			var body = DebugInfoSource.GetMethod(module, "NoLocals").Body!;
			body.SetSequencePoint(body.Instructions[0], new SequencePoint(null!, 1, 1, 1, 2));
			body.SetSequencePoint(body.Instructions[1], new SequencePoint(null!, 2, 1, 2, 2));
			Write(module, logger);
			Assert.Empty(logger.Errors);
			Assert.Contains("their document is null", Assert.Single(logger.Warnings), StringComparison.Ordinal);
		}

		// Old compilers split the name of the state machine type of an explicitly implemented method into a namespace
		// and a name. The PDB has the full name.
		// Fixed in this commit: only the name was written, so the type wasn't found when the PDB was read
		[Theory]
		[InlineData("")]
		[InlineData("`1")]
		public void StateMachineTypeNameIsWrittenWithTheNamespace(string arity) {
			SkipUnlessWindows();
			CompiledAssembly written;
			using (var module = Load()) {
				var type = GetInfo<PdbStateMachineTypeNameCustomDebugInfo>(DebugInfoSource.GetMethod(module, "Async")).Type;
				type.Namespace = "<System.Collections.IEnumerable";
				type.Name = "GetEnumerator>d__0" + arity;
				written = Write(module);
			}

			using (var module = LoadWritten(written)) {
				var type = GetInfo<PdbStateMachineTypeNameCustomDebugInfo>(DebugInfoSource.GetMethod(module, "Async")).Type;
				Assert.Equal("<System.Collections.IEnumerable", type.Namespace);
				Assert.Equal("GetEnumerator>d__0" + arity, type.Name);
			}
		}

		// The debug info that a Windows PDB can't have is a warning.
		// Fixed in this commit: there was no message
		[Theory]
		[InlineData("two documents with the same name", "Two documents have the same name")]
		[InlineData("two documents with another case", "Two documents have the same name")]
		[InlineData("two documents with the same checksum", null)]
		[InlineData("import scope", "PdbScope.ImportScope isn't written")]
		[InlineData("scope without a start", "PdbScope.Start is null")]
		[InlineData("empty scope at the end", null)]
		[InlineData("entry point without a body", "PDB user entry point method")]
		public void LostDebugInfoIsAWarning(string what, string? expectedWarning) {
			SkipUnlessWindows();
			var logger = new ErrorCollector();
			using var module = Load();
			var root = DebugInfoSource.GetRootScope(module, "Sum");
			switch (what) {
			case "two documents with the same name":
			case "two documents with another case":
			case "two documents with the same checksum":
				var doc = module.PdbState!.Documents.First(a => a.CheckSum?.Length > 0);
				module.PdbState.Add(new PdbDocument(what == "two documents with the same name" ? doc.Url : doc.Url.ToUpperInvariant(), doc.Language, doc.LanguageVendor, doc.DocumentType, doc.CheckSumAlgorithmId,
					what == "two documents with the same checksum" ? doc.CheckSum : new byte[doc.CheckSum!.Length]));
				break;
			case "import scope":
				root.ImportScope = new PdbImportScope();
				root.ImportScope.Imports.Add(new PdbImportNamespace("New"));
				break;
			case "scope without a start":
			case "empty scope at the end":
				var scope = new PdbScope();
				if (what == "scope without a start")
					scope.Constants.Add(new PdbConstant("c", module.CorLibTypes.Int32, 1));
				root.Scopes.Add(scope);
				break;
			case "entry point without a body":
				var method = new MethodDefUser("PInvoke", MethodSig.CreateStatic(module.CorLibTypes.Void), MethodAttributes.Static | MethodAttributes.PinvokeImpl) {
					ImplMap = new ImplMapUser(new ModuleRefUser(module, "native.dll"), "PInvoke", 0),
				};
				module.GlobalType!.Methods.Add(method);
				module.PdbState!.UserEntryPoint = method;
				break;
			default:
				throw new InvalidOperationException();
			}
			Write(module, logger);
			Assert.Empty(logger.Errors);
			if (expectedWarning is null)
				Assert.Empty(logger.Warnings);
			else
				Assert.Contains(expectedWarning, Assert.Single(logger.Warnings), StringComparison.Ordinal);
		}

		// The native writer has one language, checksum and source code for documents whose names only differ in case.
		// Fixed in this commit: the next document overwrote them, also if it had no checksum or source code
		[Theory]
		[InlineData("info of the first", PdbReaderOptions.None)]
		[InlineData("info of the first", PdbReaderOptions.MicrosoftComReader)]
		[InlineData("info of the second", PdbReaderOptions.None)]
		[InlineData("info of the second", PdbReaderOptions.MicrosoftComReader)]
		public void DocumentWithTheSameNameDoesNotRemoveTheCheckSum(string what, PdbReaderOptions readerOptions) {
			SkipUnlessWindows();
			byte[] checkSum = [.. Enumerable.Range(1, 32).Select(a => (byte)a)];
			byte[] source = [1, 2, 3, 4, 5];
			var logger = new ErrorCollector();
			CompiledAssembly written;
			using (var module = Load()) {
				PdbDocument Add(string name, Guid language, bool hasInfo) {
					var doc = new PdbDocument(name, language, PdbDocumentConstants.LanguageVendorMicrosoft, PdbDocumentConstants.DocumentTypeText,
						hasInfo ? PdbDocumentConstants.HashSHA256 : Guid.Empty, hasInfo ? checkSum : []);
					if (hasInfo)
						doc.CustomDebugInfos.Add(new PdbEmbeddedSourceCustomDebugInfo(source));
					return module.PdbState!.Add(doc);
				}
				Add(@"C:\x\a.cs", PdbDocumentConstants.LanguageCSharp, what == "info of the first");
				Add(@"c:\x\a.cs", PdbDocumentConstants.LanguageCPlusPlus, what == "info of the second");
				Add(@"C:\X\A.cs", PdbDocumentConstants.LanguageCPlusPlus, false);
				written = Write(module, logger);
			}
			Assert.Empty(logger.Errors);
			Assert.Empty(logger.Warnings);

			using (var module = ModuleDefMD.Load(written.Image, new ModuleCreationOptions { PdbFileOrData = written.Pdb, PdbOptions = readerOptions, TryToLoadPdbFromDisk = false })) {
				var docs = module.PdbState!.Documents.Where(a => a.Url.EndsWith(@"\a.cs", StringComparison.OrdinalIgnoreCase)).ToList();
				Assert.Equal([@"C:\X\A.cs", @"C:\x\a.cs", @"c:\x\a.cs"], docs.Select(a => a.Url).OrderBy(a => a, StringComparer.Ordinal));
				foreach (var doc in docs) {
					Assert.Equal(checkSum, doc.CheckSum);
					Assert.Equal(PdbDocumentConstants.HashSHA256, doc.CheckSumAlgorithmId);
					Assert.Equal(PdbDocumentConstants.LanguageCSharp, doc.Language);
					Assert.Equal(source, Assert.Single(doc.CustomDebugInfos.OfType<PdbEmbeddedSourceCustomDebugInfo>()).SourceCodeBlob);
				}
			}
		}

		// Fixed in this commit: the PDB had no entry point if the method had no other debug info
		[Theory]
		[InlineData(PdbReaderOptions.None)]
		[InlineData(PdbReaderOptions.MicrosoftComReader)]
		public void UserEntryPointWithoutDebugInfoIsWritten(PdbReaderOptions readerOptions) {
			SkipUnlessWindows();
			CompiledAssembly written;
			using (var module = Load()) {
				var method = new MethodDefUser("EntryPoint", MethodSig.CreateStatic(module.CorLibTypes.Void), MethodAttributes.Public | MethodAttributes.Static) { Body = new CilBody() };
				method.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
				DebugInfoSource.GetMethod(module, "Sum").DeclaringType!.Methods.Add(method);
				module.PdbState!.UserEntryPoint = method;
				written = Write(module);
			}

			using (var module = ModuleDefMD.Load(written.Image, new ModuleCreationOptions { PdbFileOrData = written.Pdb, PdbOptions = readerOptions, TryToLoadPdbFromDisk = false }))
				Assert.Equal("EntryPoint", module.PdbState!.UserEntryPoint?.Name);
		}

		static readonly Lazy<CompiledAssembly> vbWithImports = new(() =>
			VisualBasicCompiler.Compile(@"
Imports System
Imports System.Collections.Generic
Public Class C
	Public Shared Sub First()
		Dim a As Integer = 1
		Console.WriteLine(a)
	End Sub
	Public Shared Sub Second()
		Dim b As Integer = 2
		Console.WriteLine(b)
	End Sub
	Public Shared Sub Third()
		Dim c As Integer = 3
		Console.WriteLine(c)
	End Sub
End Class
", new VisualBasicCompilerOptions { AssemblyName = "VbImports", PdbKind = PdbKind.Windows, Optimize = false }));

		// The namespaces are in the first scope that has any
		static List<string> GetNamespaces(MethodDef method) {
			var scope = method.Body!.PdbMethod!.Scope!;
			return [.. (scope.Namespaces.Count == 0 && scope.Scopes.Count != 0 ? scope.Scopes[0] : scope).Namespaces];
		}

		static MethodDef GetForwardedMethod(MethodDef method) {
			var ns = Assert.Single(GetNamespaces(method));
			Assert.StartsWith("@", ns, StringComparison.Ordinal);
			return Assert.IsType<MethodDef>(((ModuleDefMD)method.Module!).ResolveToken(uint.Parse(ns.Substring(1), CultureInfo.InvariantCulture)), exactMatch: false);
		}

		// The VB compiler writes the imports to one method. The other methods have the string "@<method token>".
		// Fixed in this commit: the old token was written if the method got a new token, so the debugger used the
		// imports of another method. The string was also written if the method was removed.
		[Theory]
		[InlineData("renumbered")]
		[InlineData("removed")]
		[InlineData("without debug info")]
		public void VisualBasicImportsOfAnotherMethodAreWritten(string what) {
			SkipUnlessWindows();
			var logger = new ErrorCollector();
			CompiledAssembly written;
			List<string> namespaces;
			string[] others;
			string nameWithNamespaces;
			using (var module = LoadWritten(vbWithImports.Value)) {
				var type = module.Find("C", isReflectionName: true)!;
				var withNamespaces = type.FindMethod("First")!;
				if (GetNamespaces(withNamespaces).Count == 1)
					withNamespaces = GetForwardedMethod(withNamespaces);
				Assert.Same(type, withNamespaces.DeclaringType);
				nameWithNamespaces = withNamespaces.Name;
				namespaces = GetNamespaces(withNamespaces);
				Assert.Contains("@F:System.Collections.Generic", namespaces);
				others = [.. new[] { "First", "Second", "Third" }.Where(a => a != nameWithNamespaces)];
				foreach (var other in others)
					Assert.Same(withNamespaces, GetForwardedMethod(type.FindMethod(other)!));

				switch (what) {
				case "renumbered":
					var added = new MethodDefUser("Added", MethodSig.CreateStatic(module.CorLibTypes.Void), MethodAttributes.Public | MethodAttributes.Static) { Body = new CilBody() };
					added.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
					type.Methods.Insert(0, added);
					break;
				case "removed":
					type.Methods.Remove(withNamespaces);
					break;
				case "without debug info":
					withNamespaces.Body!.PdbMethod = null;
					break;
				default:
					throw new InvalidOperationException();
				}
				written = Write(module, logger);
			}

			Assert.Empty(logger.Errors);
			Assert.Equal(what == "without debug info" ? 2 : 0, logger.Warnings.Count(a => a.Contains("whose debug info was removed")));
			using (var module = LoadWritten(written)) {
				var type = module.Find("C", isReflectionName: true)!;
				foreach (var other in others) {
					var method = type.FindMethod(other)!;
					if (what == "renumbered") {
						Assert.Equal(nameWithNamespaces, GetForwardedMethod(method).Name);
						Assert.Equal(namespaces, GetNamespaces(GetForwardedMethod(method)));
					}
					else
						Assert.Equal(what == "removed" ? namespaces : [], GetNamespaces(method));
				}
			}
		}

		// The method that a method's debug info is forwarded to can be a method reference
		[Fact]
		public void DebugInfoCanBeForwardedToAMethodReference() {
			SkipUnlessWindows();
			CompiledAssembly written;
			string methodName;
			using (var module = Load()) {
				var memberRef = module.GetTypes().SelectMany(a => a.Methods).Where(a => a.HasBody).SelectMany(a => a.Body!.Instructions)
					.Select(a => a.Operand).OfType<MemberRef>().First(a => a.IsMethodRef);
				methodName = memberRef.FullName;
				var method = DebugInfoSource.GetMethod(module, "Sum");
				method.CustomDebugInfos.Clear();
				method.CustomDebugInfos.Add(new PdbForwardMethodInfoCustomDebugInfo(memberRef));
				written = Write(module);
			}

			using (var module = LoadWritten(written)) {
				var info = GetInfo<PdbForwardMethodInfoCustomDebugInfo>(DebugInfoSource.GetMethod(module, "Sum"));
				Assert.Equal(methodName, Assert.IsType<MemberRef>(info.Method, exactMatch: false).FullName);
			}
		}

		static readonly Lazy<CompiledAssembly> dynamicAndTuples = new(() => {
			var options = new CSharpCompilerOptions { AssemblyName = "Locals", PdbKind = PdbKind.Windows, Optimize = false };
#if NETFRAMEWORK
			// Needed by dynamic, it's not one of the default references
			options.References.Add(File.ReadAllBytes(System.Reflection.Assembly.Load("Microsoft.CSharp, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a").Location));
#endif
			return CSharpCompiler.Compile(@"
public class C {
	public static object M(object p) { dynamic d1 = p; dynamic d2 = p; (int a1, int b1) t1 = (1, 2); (int a2, int b2) t2 = (3, 4); return p; }
}
", options);
		});

		// The dynamic flags and tuple element names of a Windows PDB are custom debug info of the method.
		// Fixed in this commit: a removed local had index -1, a renamed local had its old name in the custom debug info so its
		// flags weren't found, and a long name was an error that removed all custom debug info of the method.
		[Theory]
		[InlineData("nothing", "d1=0 d2=1 t1=2 t2=3", 0)]
		[InlineData("PDB local renamed", "new1=0 d2=1 new2=2 t2=3", 0)]
		[InlineData("local renamed", "d1=0 d2=1 t1=2 t2=3", 0)]
		[InlineData("name with 64 chars", "NAME=0 d2=1 t1=2 t2=3", 0)]
		[InlineData("name with 65 chars", "d2=1 t1=2 t2=3", 1)]
		[InlineData("65 flags", "d2=1 t1=2 t2=3", 1)]
		[InlineData("locals removed", "d2=0 t2=1", 2)]
		[InlineData("new body", "", 4)]
		public void DynamicFlagsAndTupleElementNamesOfAChangedMethodAreWritten(string what, string expected, int warnings) {
			SkipUnlessWindows();
			var logger = new ErrorCollector();
			CompiledAssembly written;
			using (var module = LoadWritten(dynamicAndTuples.Value)) {
				var method = module.Find("C", isReflectionName: true)!.FindMethod("M")!;
				var dynamicLocals = GetInfo<PdbDynamicLocalsCustomDebugInfo>(method).Locals;
				Assert.Equal(2, dynamicLocals.Count);
				Assert.Equal(2, GetInfo<PdbTupleElementNamesCustomDebugInfo>(method).Names.Count);
				var body = method.Body!;
				var pdbLocals = body.PdbMethod!.Scope!.Scopes[0].Variables;
				switch (what) {
				case "nothing":
					break;
				case "PDB local renamed":
					pdbLocals.Single(a => a.Name == "d1").Name = "new1";
					pdbLocals.Single(a => a.Name == "t1").Name = "new2";
					break;
				case "local renamed":
					body.Variables[0].Name = "other";
					body.Variables[2].Name = "other";
					break;
				case "name with 64 chars":
				case "name with 65 chars":
					pdbLocals.Single(a => a.Name == "d1").Name = new string('a', what == "name with 64 chars" ? 64 : 65);
					break;
				case "65 flags":
					while (dynamicLocals[0].Flags.Count < 65)
						dynamicLocals[0].Flags.Add(0);
					break;
				case "locals removed":
					foreach (int index in new[] { 2, 0 }) {
						var local = body.Variables[index];
						pdbLocals.Remove(pdbLocals.Single(a => a.Local == local));
						foreach (var instr in body.Instructions) {
							if (instr.GetLocal(body.Variables) == local) {
								instr.OpCode = OpCodes.Nop;
								instr.Operand = null;
							}
						}
						body.SimplifyMacros(method.Parameters);
						body.Variables.RemoveAt(index);
					}
					break;
				case "new body":
					method.Body = new CilBody();
					method.Body.Instructions.Add(OpCodes.Ldnull.ToInstruction());
					method.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
					break;
				default:
					throw new InvalidOperationException();
				}
				written = Write(module, logger);
			}
			Assert.Empty(logger.Errors);
			Assert.Equal(warnings, logger.Warnings.Count);

			using (var module = LoadWritten(written)) {
				var method = module.Find("C", isReflectionName: true)!.FindMethod("M")!;
				var infos = method.CustomDebugInfos;
				var actual = infos.OfType<PdbDynamicLocalsCustomDebugInfo>().SelectMany(a => a.Locals).Select(a => a.Name + "=" + a.Local?.Index)
					.Concat(infos.OfType<PdbTupleElementNamesCustomDebugInfo>().SelectMany(a => a.Names).Select(a => a.Name + "=" + a.Local?.Index));
				Assert.Equal(expected.Replace("NAME", new string('a', 64)), string.Join(" ", actual));
			}
		}

		// A dynamic local without a name is written with an empty name
		[Fact]
		public void DynamicLocalWithoutANameIsWritten() {
			SkipUnlessWindows();
			CompiledAssembly written;
			using (var module = Load()) {
				var method = DebugInfoSource.GetMethod(module, "Sum");
				var dynamicLocals = new PdbDynamicLocalsCustomDebugInfo();
				// A local that the compiler created has no name
				var local = new PdbDynamicLocal { Name = null, Local = method.Body!.Variables.First(a => a.Name is null) };
				local.Flags.Add(1);
				dynamicLocals.Locals.Add(local);
				method.CustomDebugInfos.Add(dynamicLocals);
				written = Write(module);
			}

			using (var module = LoadWritten(written)) {
				var method = DebugInfoSource.GetMethod(module, "Sum");
				var local = GetInfo<PdbDynamicLocalsCustomDebugInfo>(method).Locals.Single();
				Assert.Equal(new byte[] { 1 }, local.Flags);
				Assert.Same(method.Body!.Variables.First(a => a.Name is null), local.Local);
			}
		}

		// Source link and source server info without data isn't written
		[Fact]
		public void SourceLinkAndSourceServerWithoutDataAreNotWritten() {
			SkipUnlessWindows();
			CompiledAssembly written;
			using (var module = Load()) {
				module.CustomDebugInfos.Add(new PdbSourceLinkCustomDebugInfo(null!));
				module.CustomDebugInfos.Add(new PdbSourceServerCustomDebugInfo(null!));
				written = Write(module);
			}

			using (var module = LoadWritten(written)) {
				Assert.DoesNotContain(module.CustomDebugInfos, a => a is PdbSourceLinkCustomDebugInfo or PdbSourceServerCustomDebugInfo);
				Assert.NotEqual(string.Empty, GetLines(DebugInfoSource.GetMethod(module, "Sum")));
			}
		}

		// The native writer reads, seeks and writes. A stream that can't do that gets the PDB when it's done, and
		// the old data after it is removed.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void PdbIsWrittenToAStreamThatCanNotBeRead(bool isFile) {
			SkipUnlessWindows();
			using var directory = new TempDirectory();
			using var module = Load();
			var options = CreateOptions(module, null);
			var file = directory.GetPath("written.pdb");
			byte[] pdb;
			var image = new MemoryStream();
			if (isFile) {
				// An old file that's bigger than the PDB
				File.WriteAllBytes(file, [.. Enumerable.Repeat((byte)0xFF, 1024 * 1024)]);
				using (var stream = new FileStream(file, FileMode.Open, FileAccess.Write)) {
					options.PdbStream = stream;
					module.Write(image, options);
				}
				pdb = File.ReadAllBytes(file);
				Assert.True(pdb.Length < 1024 * 1024);
			}
			else {
				var stream = new WriteOnlyStream();
				options.PdbStream = stream;
				module.Write(image, options);
				pdb = stream.GetWrittenData();
			}

			using var written = LoadWritten(new CompiledAssembly(image.ToArray(), pdb));
			Assert.Equal(GetLines(DebugInfoSource.GetMethod(module, "Sum")), GetLines(DebugInfoSource.GetMethod(written, "Sum")));
		}

		// The PDB file replaces an old file with that name
		[Fact]
		public void OldPdbFileIsReplaced() {
			SkipUnlessWindows();
			using var directory = new TempDirectory();
			using var module = Load();
			var pdbFile = directory.GetPath("written.pdb");
			File.WriteAllBytes(pdbFile, [.. Enumerable.Repeat((byte)0xFF, 1024 * 1024)]);
			var options = CreateOptions(module, null);
			options.PdbFileName = pdbFile;
			var image = new MemoryStream();

			module.Write(image, options);

			var pdb = File.ReadAllBytes(pdbFile);
			Assert.True(pdb.Length < 1024 * 1024);
			using var written = LoadWritten(new CompiledAssembly(image.ToArray(), pdb));
			Assert.Equal(GetLines(DebugInfoSource.GetMethod(module, "Sum")), GetLines(DebugInfoSource.GetMethod(written, "Sum")));
		}

		// If the PDB file can't be created, the write fails with the exception and no file is left behind
		[Fact]
		public void PdbFileThatCanNotBeCreatedFailsTheWrite() {
			SkipUnlessWindows();
			using var directory = new TempDirectory();
			using var module = Load();
			var pdbFile = directory.GetPath("written.pdb");
			Directory.CreateDirectory(pdbFile);
			var moduleFile = directory.GetPath("written.dll");
			var options = CreateOptions(module, null);
			options.PdbFileName = pdbFile;

			Assert.Throws<UnauthorizedAccessException>(() => module.Write(moduleFile, options));

			Assert.True(Directory.Exists(pdbFile));
			Assert.False(File.Exists(moduleFile));
		}

		// NoDiaSymReader: the PDB is written by the old writer of .NET Framework (diasymreader.dll). The version
		// that COM loads in a .NET (Core) process can't write the debug info of async methods: it's an error and
		// the rest is written.
		[Fact]
		public void OldDiaSymReaderWritesThePdb() {
			SkipUnlessWindows();
			var logger = new ErrorCollector();
			CompiledAssembly written;
			string lines, moveNextName;
			using (var module = Load()) {
				lines = GetLines(DebugInfoSource.GetMethod(module, "Sum"));
				moveNextName = GetStateMachineMethod(module).FullName;
				written = Write(module, logger, PdbWriterOptions.NoDiaSymReader);
			}

			bool writesAsyncMethods = logger.Errors.Count == 0;
			if (!writesAsyncMethods)
				Assert.Equal(new[] { "PDB symbol writer doesn't support writing async methods" }, logger.Errors);
			using (var module = LoadWritten(written)) {
				Assert.Equal(lines, GetLines(DebugInfoSource.GetMethod(module, "Sum")));
				var moveNext = module.GetTypes().SelectMany(a => a.Methods).Single(a => a.FullName == moveNextName);
				Assert.Equal(writesAsyncMethods, moveNext.CustomDebugInfos.Any(a => a is PdbAsyncMethodCustomDebugInfo));
				Assert.NotEqual(string.Empty, GetLines(moveNext));
			}
		}

		// Without both COM writers, no PDB can be written
		[Fact]
		public void NoPdbWriterIsAnError() {
			SkipUnlessWindows();
			var logger = new ErrorCollector();
			using (var module = Load())
				Write(module, logger, PdbWriterOptions.NoDiaSymReader | PdbWriterOptions.NoOldDiaSymReader);

			Assert.Contains(logger.Errors, a => a.Contains("Could not create a PDB symbol writer"));
		}

		// Without both COM writers, a PDB file isn't created and an old PDB file isn't deleted
		[Fact]
		public void NoPdbWriterDoesNotDeleteAnOldPdbFile() {
			SkipUnlessWindows();
			using var directory = new TempDirectory();
			var pdbFile = directory.GetPath("Old.pdb");
			File.WriteAllBytes(pdbFile, [1, 2, 3]);
			var logger = new ErrorCollector();
			using (var module = Load()) {
				var options = CreateOptions(module, logger, PdbWriterOptions.NoDiaSymReader | PdbWriterOptions.NoOldDiaSymReader);
				options.PdbFileName = pdbFile;
				module.Write(new MemoryStream(), options);
			}

			Assert.Contains(logger.Errors, a => a.Contains("Could not create a PDB symbol writer"));
			Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(pdbFile));
		}

		// The COM IStream that the native writer writes to copies at most 2 GB at once, and never more than the
		// rest of the stream. Plain .NET code, so it's tested on every OS.
		[Fact]
		public void PdbStreamCopiesTheRestOfTheStreamIfMoreThan2GBAreAsked() {
			var source = new StreamIStream(new MemoryStream([1, 2, 3, 4, 5]));
			var destinationStream = new MemoryStream();
			source.CopyTo(new StreamIStream(destinationStream), long.MaxValue, IntPtr.Zero, IntPtr.Zero);

			Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, destinationStream.ToArray());
		}

		// The metadata that the native writer reads while the module is written returns the base type of a type.
		// Plain .NET code, so it's tested on every OS.
		[Fact]
		public unsafe void PdbWriterMetadataReturnsTheBaseTypeOfAType() {
			using var module = DebugInfoSource.Load();
			var options = new ModuleWriterOptions(module);
			uint extends = 0, expected = 1;
			options.WriterEvent += (sender, e) => {
				if (e.Event != ModuleWriterEvent.End)
					return;
				var metadata = e.Writer.Metadata;
				uint rid = metadata.GetRid(module.Find("Code", isReflectionName: true)!);
				expected = metadata.TablesHeap.TypeDefTable[rid].Extends;
				uint value = 0;
				new MDEmitter(metadata).GetTypeDefProps(new MDToken(Table.TypeDef, rid).Raw, null, 0, null, null, &value);
				extends = value;
			};
			module.Write(new MemoryStream(), options);

			Assert.NotEqual(0U, expected);
			Assert.Equal(expected, extends);
		}
	}
}
