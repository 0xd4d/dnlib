// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;
using static dnlib.Tests.Pdb.CraftedWindowsPdb;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The custom debug infos of a method have instructions and locals of its body, but a PDB file has their offsets and
	/// indexes in the original body. MethodDef.CustomDebugInfos is initialized when it's used the first time (often by the
	/// writer): the body could've been changed, replaced or freed before that.
	/// </summary>
	public class MethodCustomDebugInfosTests {
		static MethodDef GetMoveNext(ModuleDef module) =>
			module.Find("Code", isReflectionName: true)!.NestedTypes.Single(a => a.Name.Contains("<Async>")).FindMethod("MoveNext")!;

		static ModuleDefMD Load(CompiledAssembly assembly) => RoundTrip.LoadWithPdb(assembly.Image, assembly.Pdb!);

		// The infos with the indexes that the instructions and locals had in the original body
		static string[] Describe(MethodDef method, IList<Instruction> instructions, IList<Local> locals) {
			string Instr(Instruction? instr) => instr is null ? "null" : "i" + instructions.IndexOf(instr).ToString(CultureInfo.InvariantCulture);
			string Var(Local? local) => local is null ? "null" : "v" + locals.IndexOf(local).ToString(CultureInfo.InvariantCulture);
			return [.. method.CustomDebugInfos.Select(info => info switch {
				PdbAsyncMethodCustomDebugInfo a => $"async {a.KickoffMethod?.Name} {Instr(a.CatchHandlerInstruction)} " + string.Join(" ", a.StepInfos.Select(b => $"{Instr(b.YieldInstruction)}-{Instr(b.BreakpointInstruction)}")),
				PdbStateMachineHoistedLocalScopesCustomDebugInfo h => "hoisted " + string.Join(" ", h.Scopes.Select(b => $"{Instr(b.Start)}-{Instr(b.End)}")),
				PdbDynamicLocalsCustomDebugInfo d => "dynamic " + string.Join(" ", d.Locals.Select(b => Var(b.Local))),
				PdbTupleElementNamesCustomDebugInfo t => "tuple " + string.Join(" ", t.Names.Select(b => $"{Var(b.Local)} {Instr(b.ScopeStart)}-{Instr(b.ScopeEnd)}")),
				_ => info.Kind.ToString(),
			})];
		}

		static void ChangeBody(MethodDef method, string change) {
			var body = method.Body!;
			switch (change) {
			case "new instruction":
				body.Instructions.Insert(0, OpCodes.Nop.ToInstruction());
				break;
			case "new instruction and new offsets":
				body.Instructions.Insert(0, OpCodes.Nop.ToInstruction());
				body.UpdateInstructionOffsets();
				break;
			case "new local":
				body.Variables.Insert(0, new Local(method.Module!.CorLibTypes.Int32, "new"));
				break;
			case "same instructions in a new body":
				var newBody = new CilBody { InitLocals = body.InitLocals, PdbMethod = body.PdbMethod };
				newBody.Instructions.Add(OpCodes.Nop.ToInstruction());
				foreach (var instr in body.Instructions)
					newBody.Instructions.Add(instr);
				foreach (var handler in body.ExceptionHandlers)
					newBody.ExceptionHandlers.Add(handler);
				foreach (var local in body.Variables.ToArray()) {
					body.Variables.Remove(local);
					newBody.Variables.Add(local);
				}
				newBody.UpdateInstructionOffsets();
				method.Body = newBody;
				break;
			default:
				throw new InvalidOperationException();
			}
		}

		static CompiledAssembly WriteNative(ModuleDefMD module) {
			var options = new NativeModuleWriterOptions(module, optimizeImageSize: false) { WritePdb = true, PdbStream = new MemoryStream(), PdbFileName = "written.pdb" };
			var image = new MemoryStream();
			module.NativeWrite(image, options);
			return new CompiledAssembly(image.ToArray(), ((MemoryStream)options.PdbStream).ToArray());
		}

		// Fixed in this commit: the offsets were looked up in the changed body. The infos were lost or had other instructions.
		[Theory]
		[InlineData("new instruction")]
		[InlineData("new instruction and new offsets")]
		[InlineData("new local")]
		[InlineData("same instructions in a new body")]
		public void BodyIsChangedBeforeTheInfosAreUsed(string change) {
			using var module = DebugInfoSource.Load();
			using var module2 = DebugInfoSource.Load();
			var method = GetMoveNext(module);
			var method2 = GetMoveNext(module2);
			var expected = Describe(method2, method2.Body!.Instructions, method2.Body.Variables);
			Assert.Contains(expected, a => a.StartsWith("async Async null i", StringComparison.Ordinal));
			Assert.Contains(expected, a => a.StartsWith("hoisted i", StringComparison.Ordinal));

			var instructions = method.Body!.Instructions.ToArray();
			var locals = method.Body.Variables.ToArray();
			ChangeBody(method, change);
			ChangeBody(method2, change);
			// The writer uses them the first time
			foreach (bool native in new[] { false, true }) {
				CompiledAssembly written, written2;
				using (var copy = DebugInfoSource.Load()) {
					ChangeBody(GetMoveNext(copy), change);
					written = native ? WriteNative(copy) : RoundTrip.WriteWithPortablePdb(copy);
				}
				written2 = native ? WriteNative(module2) : RoundTrip.WriteWithPortablePdb(module2);
				using var read = Load(written);
				using var read2 = Load(written2);
				var body = GetMoveNext(read).Body!;
				var body2 = GetMoveNext(read2).Body!;
				Assert.Equal(Describe(GetMoveNext(read2), body2.Instructions, body2.Variables), Describe(GetMoveNext(read), body.Instructions, body.Variables));
			}
			Assert.Equal(expected, Describe(method, instructions, locals));
		}

		// Replaces the body with a copy that has new instructions and locals, like dnSpyEx does it if a body is edited. Returns the
		// new instructions and locals in the order of the original ones. If one was removed, it's still in the array.
		static (Instruction[] instructions, Local[] locals) CopyBody(MethodDef method, CilBody body, string change) {
			var locals = body.Variables.Select(a => new Local(a.Type, a.Name)).ToArray();
			var instructions = body.Instructions.Select(a => new Instruction(a.OpCode, a.Operand)).ToArray();
			Instruction Copy(Instruction instr) => instructions[body.Instructions.IndexOf(instr)];
			foreach (var instr in instructions) {
				instr.Operand = instr.Operand switch {
					Local local => locals[local.Index],
					Instruction target => Copy(target),
					IList<Instruction> targets => targets.Select(Copy).ToArray(),
					var operand => operand,
				};
			}
			var newBody = new CilBody();
			foreach (var instr in instructions)
				newBody.Instructions.Add(instr);
			foreach (var local in locals)
				newBody.Variables.Add(local);
			for (int i = 0; i < instructions.Length; i++) {
				if (body.GetSequencePoint(body.Instructions[i]) is SequencePoint sequencePoint)
					newBody.SetSequencePoint(instructions[i], sequencePoint);
			}

			// The infos of the Windows PDB use instructions 1-3 and local 1
			var list = newBody.Instructions;
			switch (change) {
			case "nothing": break;
			case "no offsets": break;
			case "new instruction at the start": list.Insert(0, OpCodes.Nop.ToInstruction()); break;
			case "new instruction between them": list.Insert(3, OpCodes.Nop.ToInstruction()); break;
			case "new instruction at the end": list.Add(OpCodes.Nop.ToInstruction()); break;
			case "first instruction removed": list.RemoveAt(0); break;
			case "instruction replaced":
				instructions[2] = OpCodes.Pop.ToInstruction();
				list[2] = instructions[2];
				break;
			case "new local": newBody.Variables.Insert(0, new Local(method.Module!.CorLibTypes.Int32)); break;
			case "locals in another order":
				newBody.Variables.Clear();
				foreach (var local in Enumerable.Reverse(locals))
					newBody.Variables.Add(local);
				break;
			default: throw new InvalidOperationException();
			}
			if (change != "no offsets")
				newBody.UpdateInstructionOffsets();
			method.Body = newBody;
			return (instructions, locals);
		}

		// The body has none of the original instructions: the offsets and indexes in the PDB are looked up in the new body. They're
		// correct if the edit didn't move the code. The infos aren't lost, that's also what dnlib 5.0.0 did.
		[Theory]
		[InlineData("nothing", "async M i3 i1-i2", "hoisted i1-i3", "dynamic v1", "tuple v1 null-null")]
		[InlineData("instruction replaced", "async M i3 i1-i2", "hoisted i1-i3", "dynamic v1", "tuple v1 null-null")]
		[InlineData("new instruction at the end", "async M i3 i1-i2", "hoisted i1-i3", "dynamic v1", "tuple v1 null-null")]
		[InlineData("new instruction at the start", "async M i2 i0-i1", "hoisted i0-i2", "dynamic v1", "tuple v1 null-null")]
		// i-1 is the new instruction
		[InlineData("new instruction between them", "async M i-1 i1-i2", "hoisted i1-i-1", "dynamic v1", "tuple v1 null-null")]
		[InlineData("first instruction removed", "async M i4 i2-i3", "hoisted i2-i4", "dynamic v1", "tuple v1 null-null")]
		[InlineData("no offsets", "async M null ", "dynamic v1", "tuple v1 null-null")]
		[InlineData("new local", "async M i3 i1-i2", "hoisted i1-i3", "dynamic v0", "tuple v0 null-null")]
		[InlineData("locals in another order", "async M i3 i1-i2", "hoisted i1-i3", "dynamic v0", "tuple v0 null-null")]
		public void BodyIsReplacedWithACopy(string change, params string[] expected) {
			foreach (bool readBody in new[] { true, false }) {
				var method = LoadWindowsPdb(out var module);
				using (module)
				using (var other = ModuleDefMD.Load(windowsImage, new ModuleCreationOptions { TryToLoadPdbFromDisk = false })) {
					var body = readBody ? method.Body! : other.Find("C", isReflectionName: true)!.FindMethod("M")!.Body!;
					var (instructions, locals) = CopyBody(method, body, change);
					Assert.Equal(expected, Describe(method, instructions, locals));
				}
			}
		}

		[Fact]
		public void BodyOfAPortablePdbIsReplacedWithACopy() {
			using var module = DebugInfoSource.Load();
			using var original = DebugInfoSource.Load();
			var method = GetMoveNext(module);
			var originalMethod = GetMoveNext(original);
			var (instructions, locals) = CopyBody(method, method.Body!, "nothing");
			Assert.Equal(Describe(originalMethod, originalMethod.Body!.Instructions, originalMethod.Body.Variables), Describe(method, instructions, locals));
		}

		// The scope ended at the end of the method, and there's now an instruction at that offset
		[Fact]
		public void ScopeStillEndsAtTheEndOfAReplacedBody() {
			using var module = DebugInfoSource.Load();
			using var original = DebugInfoSource.Load();
			static IEnumerable<bool> GetEnds(MethodDef method) =>
				method.CustomDebugInfos.OfType<PdbStateMachineHoistedLocalScopesCustomDebugInfo>().Single().Scopes.Where(a => a.Start is not null).Select(a => a.End is null);
			var method = GetMoveNext(module);
			CopyBody(method, method.Body!, "new instruction at the end");
			var expected = GetEnds(GetMoveNext(original)).ToArray();
			Assert.Contains(true, expected);
			Assert.Equal(expected, GetEnds(method));
		}

		// The PDB is loaded after the body was read and replaced, or it's from an IMethodDecrypter: the offsets are looked up in the
		// body that the method has
		[Theory, InlineData(false), InlineData(true)]
		public void PdbIsLoadedAfterTheBodyWasReplaced(bool decrypter) {
			using var module = ModuleDefMD.Load(windowsImage, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			using var other = ModuleDefMD.Load(windowsImage, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			var method = module.Find("C", isReflectionName: true)!.FindMethod("M")!;
			if (decrypter)
				module.MethodDecrypter = new CopyDecrypter(other);
			else
				CopyBody(method, method.Body!, "nothing");
			var body = method.Body!;
			module.LoadPdb(Read(CreateWindowsPdb()));
			Assert.Equal(windowsInfos, Describe(method, body.Instructions, body.Variables));
		}

		sealed class CopyDecrypter(ModuleDefMD source) : IMethodDecrypter {
			public bool GetMethodBody(uint rid, dnlib.PE.RVA rva, IList<Parameter> parameters, GenericParamContext gpContext, out dnlib.DotNet.Emit.MethodBody methodBody) {
				var method = source.ResolveMethod(rid)!;
				CopyBody(method, method.Body!, "nothing");
				methodBody = method.Body!;
				return true;
			}
		}

		// The index of a local is its index in the list that was changed last
		[Fact]
		public void LocalIsAlsoInAnotherList() {
			var method = LoadWindowsPdb(out var module);
			using (module) {
				var body = method.Body!;
				var other = new CilBody();
				for (int i = 0; i < 5; i++)
					other.Variables.Add(new Local(module.CorLibTypes.Int32));
				other.Variables.Add(body.Variables[1]);
				Assert.Equal(5, body.Variables[1].Index);
				Assert.Equal(windowsInfos, Describe(method, body.Instructions, body.Variables));
			}
		}

		// Infos that were left out are read again if the original body is used again
		[Fact]
		public void LeftOutInfosAreReadAgainIfTheBodyIsFreed() {
			var method = LoadWindowsPdb(out var module);
			using (module) {
				_ = method.Body;
				var newBody = new CilBody();
				newBody.Instructions.Add(OpCodes.Ret.ToInstruction());
				method.Body = newBody;
				Assert.Equal(new[] { "async M null " }, Describe(method, newBody.Instructions, newBody.Variables));
				method.FreeMethodBody();
				Assert.Equal(windowsInfos, Describe(method, method.Body.Instructions, method.Body.Variables));
			}
		}

		// What uses an instruction that isn't in the body anymore is left out, and that's not an error. The method is still an
		// async method if it has no steps.
		[Theory]
		[InlineData("all instructions are replaced", true)]
		[InlineData("the body is replaced", true)]
		[InlineData("the body is replaced after LoadEverything", true)]
		[InlineData("the body is replaced before it's read", true)]
		[InlineData("the body is removed", false)]
		public void InfosOfInstructionsThatWereRemovedAreLeftOut(string change, bool isStateMachine) {
			CompiledAssembly written;
			using (var module = DebugInfoSource.Load()) {
				var method = GetMoveNext(module);
				var newBody = new CilBody();
				newBody.Instructions.Add(OpCodes.Nop.ToInstruction());
				newBody.Instructions.Add(OpCodes.Ret.ToInstruction());
				switch (change) {
				case "all instructions are replaced":
					var body = method.Body!;
					body.ExceptionHandlers.Clear();
					body.Instructions.Clear();
					body.Instructions.Add(OpCodes.Ret.ToInstruction());
					body.PdbMethod = null;
					break;
				case "the body is replaced":
					_ = method.Body;
					method.Body = newBody;
					break;
				case "the body is replaced after LoadEverything":
					module.LoadEverything();
					method.Body = newBody;
					break;
				case "the body is replaced before it's read":
					method.Body = newBody;
					break;
				case "the body is removed":
					_ = method.Body;
					method.Body = null;
					method.RVA = 0;
					break;
				}
				written = RoundTrip.WriteWithPortablePdb(module);
				// A scope that starts at offset 0 is found in a new body
				Assert.All(method.CustomDebugInfos.OfType<PdbStateMachineHoistedLocalScopesCustomDebugInfo>().SelectMany(a => a.Scopes), a => Assert.True(a.Start is null || method.Body!.Instructions.Contains(a.Start)));
				Assert.DoesNotContain(method.CustomDebugInfos.OfType<PdbAsyncMethodCustomDebugInfo>(), a => a.StepInfos.Count != 0);
			}
			using (var module = Load(written)) {
				var kickoffMethods = GetMoveNext(module).CustomDebugInfos.Select(a => (a as PdbAsyncMethodCustomDebugInfo)?.KickoffMethod ?? (a as PdbIteratorMethodCustomDebugInfo)?.KickoffMethod).Where(a => a is not null);
				Assert.Equal(isStateMachine ? new[] { DebugInfoSource.GetMethod(module, "Async") } : [], kickoffMethods);
			}
		}

		// Only the step whose instruction was removed is lost
		[Fact]
		public void OneStepIsLeftOutIfItsInstructionWasRemoved() {
			using var module = DebugInfoSource.Load();
			using var module2 = DebugInfoSource.Load();
			var steps = GetMoveNext(module2).CustomDebugInfos.OfType<PdbAsyncMethodCustomDebugInfo>().Single().StepInfos;
			Assert.Equal(2, steps.Count);
			int index = GetMoveNext(module2).Body!.Instructions.IndexOf(steps[0].YieldInstruction);
			int index2 = GetMoveNext(module2).Body!.Instructions.IndexOf(steps[1].YieldInstruction);

			var instructions = GetMoveNext(module).Body!.Instructions;
			var expected = instructions[index2];
			instructions.RemoveAt(index);
			Assert.Same(expected, Assert.Single(GetMoveNext(module).CustomDebugInfos.OfType<PdbAsyncMethodCustomDebugInfo>().Single().StepInfos).YieldInstruction);
		}

		// Fixed in this commit: the infos still had the instructions of the freed body, and the module couldn't be written
		[Fact]
		public void InfosAreReadAgainIfTheBodyIsFreed() {
			using var module = DebugInfoSource.Load();
			var method = GetMoveNext(module);
			var expected = Describe(method, method.Body!.Instructions, method.Body.Variables);
			method.FreeMethodBody();
			Assert.Equal(expected, Describe(method, method.Body!.Instructions, method.Body.Variables));

			foreach (var type in module.GetTypes()) {
				foreach (var m in type.Methods) {
					_ = m.CustomDebugInfos;
					m.FreeMethodBody();
				}
			}
			using var written = Load(RoundTrip.WriteWithPortablePdb(module));
			var method2 = GetMoveNext(written);
			Assert.Equal(expected, Describe(method2, method2.Body!.Instructions, method2.Body.Variables));
		}

		// Freeing the body doesn't remove infos that the user added to a method whose infos don't need the body
		[Fact]
		public void AddedInfoIsKeptIfTheBodyIsFreed() {
			using var module = DebugInfoSource.Load();
			var method = DebugInfoSource.GetMethod(module, "Sum");
			_ = method.Body;
			var info = new PdbUnknownCustomDebugInfo(new Guid("0B3F2C0E-6D0E-4A56-9D8E-0D6B6F0F2B11"), [1]);
			method.CustomDebugInfos.Add(info);
			method.FreeMethodBody();
			_ = method.Body;
			Assert.Contains(info, method.CustomDebugInfos);
		}

		// Fixed in this commit: the infos of a method without a CIL body were written but not read
		[Fact]
		public void InfosOfAMethodWithoutABodyAreRead() {
			var guid = new Guid("5C1B1B0C-2E2C-4F43-8F7B-6D9A7F2D4E55");
			CompiledAssembly written;
			using (var module = DebugInfoSource.Load()) {
				var method = new MethodDefUser("NoBody", MethodSig.CreateInstance(module.CorLibTypes.Void), MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual | MethodAttributes.NewSlot);
				var type = new TypeDefUser("NoBodyType", module.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public | TypeAttributes.Abstract };
				type.Methods.Add(method);
				module.Types.Add(type);
				method.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(guid, [1, 2]));
				written = RoundTrip.WriteWithPortablePdb(module);
			}
			using (var module = Load(written)) {
				var info = Assert.Single(module.Find("NoBodyType", isReflectionName: true)!.FindMethod("NoBody")!.CustomDebugInfos);
				Assert.Equal(guid, Assert.IsType<PdbUnknownCustomDebugInfo>(info).Guid);
			}
		}

		// The PDB is loaded after the body was read: the infos are still found
		[Fact]
		public void PdbIsLoadedAfterTheBodyWasRead() {
			using var module = ModuleDefMD.Load(DebugInfoSource.Compiled.Image, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			var method = GetMoveNext(module);
			_ = method.Body;
			module.LoadPdb(DebugInfoSource.Compiled.Pdb!);
			Assert.NotEmpty(Assert.Single(method.CustomDebugInfos.OfType<PdbAsyncMethodCustomDebugInfo>()).StepInfos);
		}

		// Two async methods with a breakpoint in the other one. The body of another method must not be read while the
		// lock of a body is held: two threads would wait for each other.
		[Fact]
		public void MethodsWithBreakpointsInEachOtherCanBeReadByTwoThreads() {
			CompiledAssembly written;
			string[] names = ["Sum", "NoLocals"];
			using (var module = DebugInfoSource.Load()) {
				for (int i = 0; i < 2; i++) {
					var method = DebugInfoSource.GetMethod(module, names[i]);
					var other = DebugInfoSource.GetMethod(module, names[1 - i]);
					var info = new PdbAsyncMethodCustomDebugInfo(method);
					info.StepInfos.Add(new PdbAsyncStepInfo(method.Body!.Instructions[0], other, other.Body!.Instructions[1]));
					method.CustomDebugInfos.Add(info);
				}
				written = RoundTrip.WriteWithPortablePdb(module);
			}

			for (int i = 0; i < 50; i++) {
				using var module = Load(written);
				var methods = names.Select(a => DebugInfoSource.GetMethod(module, a)).ToArray();
				RunThreads(j => _ = methods[j].CustomDebugInfos, j => _ = methods[1 - j].Body);
				for (int j = 0; j < 2; j++) {
					var step = Assert.Single(Assert.Single(methods[j].CustomDebugInfos.OfType<PdbAsyncMethodCustomDebugInfo>()).StepInfos);
					Assert.Same(methods[1 - j], step.BreakpointMethod);
					Assert.Same(methods[1 - j].Body!.Instructions[1], step.BreakpointInstruction);
				}
			}
		}

		// The infos are never null and always complete, also if another thread frees the body
		[Fact]
		public void BodyIsFreedByAnotherThread() {
			using var module = DebugInfoSource.Load();
			var method = GetMoveNext(module);
			int count = method.CustomDebugInfos.Count;
			RunThreads(_ => {
				for (int i = 0; i < 2000; i++)
					Assert.Equal(count, method.CustomDebugInfos.Count);
			}, _ => {
				for (int i = 0; i < 2000; i++)
					method.FreeMethodBody();
			});
			// The infos and the body belong together
			var instructions = method.Body!.Instructions;
			Assert.All(method.CustomDebugInfos.OfType<PdbAsyncMethodCustomDebugInfo>().Single().StepInfos, a => Assert.Contains(a.YieldInstruction, instructions));
		}

		// Starts two threads for each action
		static void RunThreads(params Action<int>[] actions) {
			var exceptions = new List<Exception>();
			var threads = new List<Thread>();
			for (int i = 0; i < 2 * actions.Length; i++) {
				int index = i;
				var thread = new Thread(() => {
					try {
						actions[index / 2](index % 2);
					}
					catch (Exception ex) {
						lock (exceptions)
							exceptions.Add(ex);
					}
				}) { IsBackground = true };
				threads.Add(thread);
				thread.Start();
			}
			foreach (var thread in threads)
				Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "The threads wait for each other");
			Assert.Empty(exceptions);
		}

		static readonly byte[] windowsImage = CSharpCompiler.Compile(@"
public class C {
	public static object M(object a) {
		object b = a;
		System.Console.WriteLine(b);
		return b;
	}
}
", new CSharpCompilerOptions { Optimize = false }).Image;

		// A Windows PDB with every kind of info that has offsets or indexes
		static byte[] CreateWindowsPdb() {
			using var module = ModuleDefMD.Load(windowsImage, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			var method = module.Find("C", isReflectionName: true)!.FindMethod("M")!;
			var body = method.Body!;
			uint Offset(int index) => body.Instructions[index].Offset;
			var last = body.Instructions.Last();
			uint codeSize = last.Offset + (uint)last.GetSize();
			static byte[] Ints(params uint[] values) => Concat([.. values.Select(a => LittleEndian.GetBytes(a))]);
			static byte[] Record(byte kind, byte[] payload) => Concat([4, kind, 0, 0], LittleEndian.GetBytes(8 + payload.Length), payload);

			var async = Attribute("asyncMethodInfo", Ints(method.MDToken.Raw, Offset(3), 1, Offset(1), method.MDToken.Raw, Offset(2)));
			var infos = Attribute("MD2", Concat([4, 3, 0, 0],
				Record(3, Ints(1, Offset(1), Offset(3) - 1)),
				Record(5, Concat(Ints(1), [1], new byte[63], Ints(1, 1), Encoding.Unicode.GetBytes("x".PadRight(64, '\0')))),
				// One element name "n\0", the local's index, no scope, the local's name "y\0"
				Record(8, Concat(Ints(1, 1), Encoding.ASCII.GetBytes("n\0"), Ints(1, 0, 0), Encoding.ASCII.GetBytes("y\0")))));
			var strings = new Strings();
			var function = Function(method.MDToken.Raw, 0, codeSize, 4, async, infos);
			var lines = Concat(FileInfo([strings.Add("a.cs")]), Lines(0, codeSize, [(0U, 0U, 1U)]));
			return Create(Encoding.ASCII.GetBytes("/names\0"), [new NamedStream(0, StringTableStream)], strings.ToTable(), function, lines);
		}

		static readonly string[] windowsInfos = ["async M i3 i1-i2", "hoisted i1-i3", "dynamic v1", "tuple v1 null-null"];

		static MethodDef LoadWindowsPdb(out ModuleDefMD module) {
			module = ModuleDefMD.Load(windowsImage, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			module.LoadPdb(Read(CreateWindowsPdb()));
			return module.Find("C", isReflectionName: true)!.FindMethod("M")!;
		}

		// Fixed in this commit: as above. A Windows PDB also has the indexes of locals.
		[Theory]
		[InlineData("new instruction")]
		[InlineData("new instruction and new offsets")]
		[InlineData("new local")]
		[InlineData("same instructions in a new body")]
		public void BodyIsChangedBeforeTheInfosOfAWindowsPdbAreUsed(string change) {
			var method = LoadWindowsPdb(out var module);
			using (module) {
				var instructions = method.Body!.Instructions.ToArray();
				var locals = method.Body.Variables.ToArray();
				ChangeBody(method, change);
				Assert.Equal(windowsInfos, Describe(method, instructions, locals));

				method.FreeMethodBody();
				Assert.Equal(windowsInfos, Describe(method, method.Body!.Instructions, method.Body.Variables));
			}
		}

		[Theory]
		[InlineData("remove the local", new[] { "async M i3 i1-i2", "hoisted i1-i3" })]
		[InlineData("remove instruction 1", new[] { "async M i3 ", "hoisted i2-i3", "dynamic v1", "tuple v1 null-null" })]
		[InlineData("remove instruction 3", new[] { "async M null i1-i2", "hoisted i1-i4", "dynamic v1", "tuple v1 null-null" })]
		[InlineData("remove instructions 1 and 2", new[] { "async M i3 ", "hoisted i3-i3", "dynamic v1", "tuple v1 null-null" })]
		[InlineData("remove the body", new string[0])]
		public void InfosOfAWindowsPdbAreLeftOutIfTheirInstructionsOrLocalsWereRemoved(string change, string[] expected) {
			var method = LoadWindowsPdb(out var module);
			using (module) {
				var instructions = method.Body!.Instructions.ToArray();
				var locals = method.Body.Variables.ToArray();
				switch (change) {
				case "remove the local":
					method.Body.Variables.RemoveAt(1);
					break;
				case "remove instruction 1":
					method.Body.Instructions.RemoveAt(1);
					break;
				case "remove instructions 1 and 2":
					method.Body.Instructions.RemoveAt(1);
					method.Body.Instructions.RemoveAt(1);
					break;
				case "remove instruction 3":
					method.Body.Instructions.RemoveAt(3);
					break;
				case "remove the body":
					method.Body = null;
					break;
				}
				Assert.Equal(expected, Describe(method, instructions, locals));
			}
		}
	}
}
