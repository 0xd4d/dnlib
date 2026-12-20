// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// Reading the custom debug info of a Windows PDB (the records of a method, eg. the names of a tuple local or
	/// the class of a state machine) and the async method info. Both readers (the managed reader and the COM
	/// reader) use the same code for it. A record that can't be read is ignored, and a record that is longer than
	/// the data ends the data. The malformed records are made by patching a record that dnlib wrote.
	/// </summary>
	public class WindowsPdbCustomDebugInfoReaderTests {
		static void SkipUnlessWindows() =>
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "A Windows PDB can only be created on Windows");

		// The record before the patched record. Its data is the marker that's searched for in the PDB.
		const PdbCustomDebugInfoKind Before = (PdbCustomDebugInfoKind)201;
		// The record that's patched: its kind byte is changed after the PDB has been written
		const PdbCustomDebugInfoKind Patched = (PdbCustomDebugInfoKind)200;
		// The record after the patched record
		const PdbCustomDebugInfoKind After = (PdbCustomDebugInfoKind)202;
		static readonly byte[] Marker = { 0x4D, 0x61, 0x72, 0x6B, 0xC1, 0x7E, 0x93, 0x05, 0xA8, 0x3B, 0x11, 0xD6, 0x5A, 0xE2, 0x0F, 0x77 };

		static ModuleDefMD Load(CompiledAssembly assembly, PdbReaderOptions options) {
			var module = ModuleDefMD.Load(assembly.Image, new ModuleCreationOptions {
				PdbFileOrData = assembly.Pdb,
				PdbOptions = options,
				TryToLoadPdbFromDisk = false,
			});
			Assert.NotNull(module.PdbState);
			return module;
		}

		static CompiledAssembly Write(ModuleDefMD module) {
			var options = new ModuleWriterOptions(module) { WritePdb = true, PdbStream = new MemoryStream(), PdbFileName = "written.pdb" };
			var image = new MemoryStream();
			module.Write(image, options);
			return new CompiledAssembly(image.ToArray(), ((MemoryStream)options.PdbStream).ToArray());
		}

		static int IndexOf(byte[] data, byte[] value) {
			for (int i = 0; i + value.Length <= data.Length; i++) {
				int j = 0;
				while (j < value.Length && data[i + j] == value[j])
					j++;
				if (j == value.Length)
					return i;
			}
			return -1;
		}

		static byte[] Payload(Action<BinaryWriter> write) {
			var stream = new MemoryStream();
			using (var writer = new BinaryWriter(stream, Encoding.Unicode, leaveOpen: true))
				write(writer);
			// A multiple of 4: the record has no padding
			Assert.Equal(0, stream.Length % 4);
			return stream.ToArray();
		}

		// Writes the records of method Sum: Before, a record of kind `kind` with the payload, and After (if
		// withRecordAfter). patch gets the PDB and the offset of the header of the record of kind `kind`. Then
		// the PDB is read and check gets method Sum.
		static void ReadPatched(PdbReaderOptions readerOptions, PdbCustomDebugInfoKind kind, byte[] payload, bool withRecordAfter, Action<byte[], int>? patch, Action<MethodDef> check) {
			CompiledAssembly written;
			using (var module = Load(DebugInfoSource.CompiledWithWindowsPdb, PdbReaderOptions.None)) {
				var infos = DebugInfoSource.GetMethod(module, "Sum").CustomDebugInfos;
				infos.Clear();
				infos.Add(new PdbUnknownCustomDebugInfo(Before, Marker));
				infos.Add(new PdbUnknownCustomDebugInfo(Patched, payload));
				if (withRecordAfter)
					infos.Add(new PdbUnknownCustomDebugInfo(After, new byte[] { 1, 2, 3, 4 }));
				written = Write(module);
			}

			var pdb = written.Pdb!;
			int markerIndex = IndexOf(pdb, Marker);
			Assert.True(markerIndex >= 0);
			Assert.Equal(-1, IndexOf(pdb.Skip(markerIndex + 1).ToArray(), Marker));
			// Header: version, kind, 0, size of the padding, size of the record
			int header = markerIndex + Marker.Length;
			Assert.Equal((byte)Patched, pdb[header + 1]);
			Assert.Equal(8 + payload.Length, LittleEndian.ToInt32(pdb, header + 4));
			pdb[header + 1] = (byte)kind;
			patch?.Invoke(pdb, header);

			using (var module = Load(new CompiledAssembly(written.Image, pdb), readerOptions))
				check(DebugInfoSource.GetMethod(module, "Sum"));
		}

		static PdbCustomDebugInfoKind[] GetKinds(MethodDef method) => method.CustomDebugInfos.Select(a => a.Kind).ToArray();

		// The record of `kind` is ignored and the records before and after it are read
		static void AssertRecordIsIgnored(PdbReaderOptions readerOptions, PdbCustomDebugInfoKind kind, byte[] payload) =>
			ReadPatched(readerOptions, kind, payload, withRecordAfter: true, patch: null, method => Assert.Equal(new[] { Before, After }, GetKinds(method)));

		// The record of `kind` ends the data: only the record before it is read
		static void AssertRecordEndsTheData(PdbReaderOptions readerOptions, PdbCustomDebugInfoKind kind, byte[] payload, bool withRecordAfter = true, Action<byte[], int>? patch = null) =>
			ReadPatched(readerOptions, kind, payload, withRecordAfter, patch, method => Assert.Equal(new[] { Before }, GetKinds(method)));

		// The records are read again (the patching works)
		[Theory, InlineData(PdbReaderOptions.None), InlineData(PdbReaderOptions.MicrosoftComReader)]
		public void UnpatchedRecordsAreRead(PdbReaderOptions readerOptions) {
			SkipUnlessWindows();
			ReadPatched(readerOptions, Patched, new byte[] { 5, 6, 7, 8 }, withRecordAfter: true, patch: null, method => {
				Assert.Equal(new[] { Before, Patched, After }, GetKinds(method));
				Assert.Equal(Marker, ((PdbUnknownCustomDebugInfo)method.CustomDebugInfos[0]).Data);
				Assert.Equal(new byte[] { 5, 6, 7, 8 }, ((PdbUnknownCustomDebugInfo)method.CustomDebugInfos[1]).Data);
			});
		}

		// The data starts with its version (4). Data of another version has no records that dnlib knows.
		[Theory, InlineData(PdbReaderOptions.None), InlineData(PdbReaderOptions.MicrosoftComReader)]
		public void DataOfAnotherVersionHasNoRecords(PdbReaderOptions readerOptions) {
			SkipUnlessWindows();
			// The data header (version, count, 2 zeros) is followed by the header of the first record
			ReadPatched(readerOptions, Patched, new byte[4], withRecordAfter: true, (pdb, header) => pdb[header - Marker.Length - 8 - 4] = 5,
				method => Assert.Empty(GetKinds(method)));
		}

		// A record has at most 3 bytes of padding. A record with more ends the data.
		[Theory, InlineData(PdbReaderOptions.None), InlineData(PdbReaderOptions.MicrosoftComReader)]
		public void RecordWithMoreThanThreeBytesOfPaddingEndsTheData(PdbReaderOptions readerOptions) {
			SkipUnlessWindows();
			AssertRecordEndsTheData(readerOptions, PdbCustomDebugInfoKind.EditAndContinueLocalSlotMap, new byte[8], patch: (pdb, header) => pdb[header + 3] = 4);
		}

		// A record that reads more than its size ends the data, and so does a record that reads past the end of the data
		[Theory]
		[InlineData(PdbReaderOptions.None, true)]
		[InlineData(PdbReaderOptions.MicrosoftComReader, true)]
		[InlineData(PdbReaderOptions.None, false)]
		[InlineData(PdbReaderOptions.MicrosoftComReader, false)]
		public void RecordThatReadsPastItsEndEndsTheData(PdbReaderOptions readerOptions, bool withRecordAfter) {
			SkipUnlessWindows();
			// 3 using counts, but there's only room for 1
			AssertRecordEndsTheData(readerOptions, PdbCustomDebugInfoKind.UsingGroups, Payload(w => { w.Write((ushort)3); w.Write((ushort)1); }), withRecordAfter);
		}

		// A forwarded-module record with a token that isn't a method is ignored
		[Theory, InlineData(PdbReaderOptions.None), InlineData(PdbReaderOptions.MicrosoftComReader)]
		public void ForwardModuleInfoWithAnInvalidTokenIsIgnored(PdbReaderOptions readerOptions) {
			SkipUnlessWindows();
			AssertRecordIsIgnored(readerOptions, PdbCustomDebugInfoKind.ForwardModuleInfo, Payload(w => w.Write(0x06FFFFFF)));
		}

		// Hoisted local scopes: a negative count, a scope that ends before it starts or that starts at an offset
		// without an instruction is invalid
		[Theory]
		[InlineData(PdbReaderOptions.None, -1, 0, 0)]
		[InlineData(PdbReaderOptions.MicrosoftComReader, -1, 0, 0)]
		[InlineData(PdbReaderOptions.None, 1, 5, 2)]
		[InlineData(PdbReaderOptions.MicrosoftComReader, 1, 5, 2)]
		[InlineData(PdbReaderOptions.None, 1, 0x10000, 0x10001)]
		[InlineData(PdbReaderOptions.MicrosoftComReader, 1, 0x10000, 0x10001)]
		public void InvalidHoistedLocalScopesAreIgnored(PdbReaderOptions readerOptions, int count, int start, int end) {
			SkipUnlessWindows();
			AssertRecordIsIgnored(readerOptions, PdbCustomDebugInfoKind.StateMachineHoistedLocalScopes, Payload(w => { w.Write(count); w.Write(start); w.Write(end); }));
		}

		// The name of a state machine class ends with a zero char. A name without one is ignored.
		[Theory, InlineData(PdbReaderOptions.None), InlineData(PdbReaderOptions.MicrosoftComReader)]
		public void StateMachineTypeNameWithoutAZeroCharIsIgnored(PdbReaderOptions readerOptions) {
			SkipUnlessWindows();
			AssertRecordIsIgnored(readerOptions, PdbCustomDebugInfoKind.StateMachineTypeName, Payload(w => w.Write("ab".ToCharArray())));
		}

		// A dynamic local is 64 flag bytes, the number of flags, the index of the local and a name of 64 chars
		static byte[] DynamicLocals(int count, int flagsCount, int localIndex) => Payload(w => {
			w.Write(count);
			w.Write(new byte[64]);
			w.Write(flagsCount);
			w.Write(localIndex);
			w.Write(new byte[2 * 64]);
		});

		// Dynamic locals: more locals than fit in the record, more than 64 flags or an index of a local that
		// doesn't exist is invalid
		[Theory]
		[InlineData(PdbReaderOptions.None, 1000, 1, 0)]
		[InlineData(PdbReaderOptions.MicrosoftComReader, 1000, 1, 0)]
		[InlineData(PdbReaderOptions.None, 1, 65, 0)]
		[InlineData(PdbReaderOptions.MicrosoftComReader, 1, 65, 0)]
		[InlineData(PdbReaderOptions.None, 1, 1, 99)]
		[InlineData(PdbReaderOptions.MicrosoftComReader, 1, 1, 99)]
		public void InvalidDynamicLocalsAreIgnored(PdbReaderOptions readerOptions, int count, int flagsCount, int localIndex) {
			SkipUnlessWindows();
			AssertRecordIsIgnored(readerOptions, PdbCustomDebugInfoKind.DynamicLocals, DynamicLocals(count, flagsCount, localIndex));
		}

		// One tuple local: its element names, the index of the local (-1 = a constant), the scope of a
		// constant and the name, all strings are UTF-8 with a zero byte at the end
		static byte[] TupleNames(int localIndex, int scopeStart, int scopeEnd) => Payload(w => {
			w.Write(1);
			w.Write(1);
			w.Write(Encoding.UTF8.GetBytes("a\0"));
			w.Write(localIndex);
			w.Write(scopeStart);
			w.Write(scopeEnd);
			w.Write(Encoding.UTF8.GetBytes("c\0"));
		});

		// Tuple element names: a negative count, 10000 or more names, the index of a local that doesn't exist
		// or a constant whose scope doesn't start at an instruction is invalid
		[Theory]
		[InlineData(PdbReaderOptions.None, "negative count")]
		[InlineData(PdbReaderOptions.MicrosoftComReader, "negative count")]
		[InlineData(PdbReaderOptions.None, "10000 names")]
		[InlineData(PdbReaderOptions.MicrosoftComReader, "10000 names")]
		[InlineData(PdbReaderOptions.None, "local that doesn't exist")]
		[InlineData(PdbReaderOptions.MicrosoftComReader, "local that doesn't exist")]
		[InlineData(PdbReaderOptions.None, "scope without an instruction")]
		[InlineData(PdbReaderOptions.MicrosoftComReader, "scope without an instruction")]
		public void InvalidTupleElementNamesAreIgnored(PdbReaderOptions readerOptions, string what) {
			SkipUnlessWindows();
			var payload = what switch {
				"negative count" => Payload(w => w.Write(-1)),
				"10000 names" => Payload(w => { w.Write(1); w.Write(10000); }),
				"local that doesn't exist" => TupleNames(99, 0, 0),
				"scope without an instruction" => TupleNames(-1, 0x10000, 0x10001),
				_ => throw new InvalidOperationException(),
			};
			AssertRecordIsIgnored(readerOptions, PdbCustomDebugInfoKind.TupleElementNames, payload);
		}

		// A tuple name without a zero byte before the end of the data, or a name that starts after the end of
		// the record, ends the data
		[Theory]
		[InlineData(PdbReaderOptions.None, false)]
		[InlineData(PdbReaderOptions.MicrosoftComReader, false)]
		[InlineData(PdbReaderOptions.None, true)]
		[InlineData(PdbReaderOptions.MicrosoftComReader, true)]
		public void TupleNameThatDoesNotEndInTheRecordEndsTheData(PdbReaderOptions readerOptions, bool nameAfterTheRecord) {
			SkipUnlessWindows();
			if (nameAfterTheRecord) {
				// The index, the scope and the name of the local are after the end of the record
				AssertRecordEndsTheData(readerOptions, PdbCustomDebugInfoKind.TupleElementNames, Payload(w => { w.Write(1); w.Write(0); }));
			}
			else {
				// The record is the last one, so the data ends without a zero byte
				AssertRecordEndsTheData(readerOptions, PdbCustomDebugInfoKind.TupleElementNames, Payload(w => { w.Write(1); w.Write(1); w.Write(Encoding.UTF8.GetBytes("abcd")); }),
					withRecordAfter: false);
			}
		}

		const string StateMachineSource = @"
using System.Collections.Generic;
using System.Threading.Tasks;

public static class StateMachines {
	public static IEnumerable<T> Repeat<T>(T value) {
		yield return value;
		yield return value;
	}

	public static async void Fire() {
		await Task.Yield();
	}

	public static int TupleConstant() {
		const List<(int first, string second)> Pairs = null;
		return Pairs == null ? 1 : 0;
	}
}
";

		static readonly Lazy<CompiledAssembly> stateMachines = new Lazy<CompiledAssembly>(() =>
			CSharpCompiler.Compile(StateMachineSource, new CSharpCompilerOptions { AssemblyName = "StateMachines", PdbKind = PdbKind.Windows, Optimize = false }));

		static TypeDef GetType(ModuleDef module) => module.Find("StateMachines", isReflectionName: true)!;

		// The compiler writes the name of the class of a generic method's state machine without its generic
		// parameter count ("`1"), the class is found with it
		[Theory, InlineData(PdbReaderOptions.None), InlineData(PdbReaderOptions.MicrosoftComReader)]
		public void StateMachineClassOfAGenericMethodIsFound(PdbReaderOptions readerOptions) {
			SkipUnlessWindows();
			using (var module = Load(stateMachines.Value, readerOptions)) {
				var info = Assert.Single(GetType(module).FindMethod("Repeat")!.CustomDebugInfos.OfType<PdbStateMachineTypeNameCustomDebugInfo>());
				Assert.Equal("<Repeat>d__0`1", info.Type.Name);
			}
		}

		// Only a "`" followed by digits is a generic parameter count: a nested class with the same name followed by
		// "`x" isn't the state machine class
		[Theory, InlineData(PdbReaderOptions.None), InlineData(PdbReaderOptions.MicrosoftComReader)]
		public void StateMachineClassNameIsFollowedByDigitsOnly(PdbReaderOptions readerOptions) {
			SkipUnlessWindows();
			CompiledAssembly written;
			using (var module = Load(stateMachines.Value, PdbReaderOptions.None)) {
				var type = GetType(module);
				type.NestedTypes.Insert(0, new TypeDefUser("", "<Repeat>d__0`x", module.CorLibTypes.Object.TypeDefOrRef));
				written = Write(module);
			}

			using (var module = Load(written, readerOptions)) {
				var type = GetType(module);
				Assert.Equal("<Repeat>d__0`x", type.NestedTypes[0].Name);
				var info = Assert.Single(type.FindMethod("Repeat")!.CustomDebugInfos.OfType<PdbStateMachineTypeNameCustomDebugInfo>());
				Assert.Equal("<Repeat>d__0`1", info.Type.Name);
			}
		}

		// The compiler writes the catch handler of the state machine of an async void method (it passes the
		// exception to the synchronization context)
		[Theory, InlineData(PdbReaderOptions.None), InlineData(PdbReaderOptions.MicrosoftComReader)]
		public void CatchHandlerOfAnAsyncVoidMethodIsRead(PdbReaderOptions readerOptions) {
			SkipUnlessWindows();
			using (var module = Load(stateMachines.Value, readerOptions)) {
				var moveNext = GetType(module).NestedTypes.Single(a => a.Name.StartsWith("<Fire>")).FindMethod("MoveNext")!;
				var info = Assert.Single(moveNext.CustomDebugInfos.OfType<PdbAsyncMethodCustomDebugInfo>());
				Assert.Same(GetType(module).FindMethod("Fire"), info.KickoffMethod);
				Assert.NotNull(info.CatchHandlerInstruction);
				Assert.Contains(moveNext.Body!.ExceptionHandlers, a => a.HandlerStart == info.CatchHandlerInstruction && a.HandlerType == ExceptionHandlerType.Catch);
			}
		}

		// A constant has the scope that it's in. The compiler writes the tuple element names of a constant with
		// local index -1 and the constant's scope.
		[Theory, InlineData(PdbReaderOptions.None), InlineData(PdbReaderOptions.MicrosoftComReader)]
		public void TupleElementNamesOfAConstantHaveItsScope(PdbReaderOptions readerOptions) {
			SkipUnlessWindows();
			using (var module = Load(stateMachines.Value, readerOptions)) {
				var method = GetType(module).FindMethod("TupleConstant")!;
				var names = Assert.Single(Assert.Single(method.CustomDebugInfos.OfType<PdbTupleElementNamesCustomDebugInfo>()).Names);
				Assert.True(names.IsConstant);
				Assert.Equal("Pairs", names.Name);
				Assert.Equal(new[] { "first", "second" }, names.TupleElementNames);
				var instructions = method.Body!.Instructions;
				Assert.Same(instructions[0], names.ScopeStart);
				Assert.True(names.ScopeEnd is null || instructions.Contains(names.ScopeEnd));
			}
		}

		// A step of an async method can continue in another method than the one that waits
		[Theory, InlineData(PdbReaderOptions.None), InlineData(PdbReaderOptions.MicrosoftComReader)]
		public void AsyncStepCanContinueInAnotherMethod(PdbReaderOptions readerOptions) {
			SkipUnlessWindows();
			CompiledAssembly written;
			using (var module = Load(DebugInfoSource.CompiledWithWindowsPdb, PdbReaderOptions.None)) {
				var info = GetAsyncInfo(module);
				var other = DebugInfoSource.GetMethod(module, "NoLocals");
				var step = info.StepInfos[0];
				info.StepInfos[0] = new PdbAsyncStepInfo(step.YieldInstruction, other, other.Body!.Instructions[1]);
				written = Write(module);
			}

			using (var module = Load(written, readerOptions)) {
				var info = GetAsyncInfo(module);
				var other = DebugInfoSource.GetMethod(module, "NoLocals");
				Assert.Equal(2, info.StepInfos.Count);
				Assert.Same(other, info.StepInfos[0].BreakpointMethod);
				Assert.Same(other.Body!.Instructions[1], info.StepInfos[0].BreakpointInstruction);
				Assert.NotSame(other, info.StepInfos[1].BreakpointMethod);
			}
		}

		static MethodDef GetMoveNext(ModuleDef module) =>
			DebugInfoSource.GetMethod(module, "Async").DeclaringType!.NestedTypes.Single(a => a.Name.StartsWith("<Async>")).FindMethod("MoveNext")!;

		static PdbAsyncMethodCustomDebugInfo GetAsyncInfo(ModuleDef module) =>
			Assert.Single(GetMoveNext(module).CustomDebugInfos.OfType<PdbAsyncMethodCustomDebugInfo>());

		// The async info of a method (the "asyncMethodInfo" record of the PDB) has the token of the method that
		// created the state machine and the token of the method that each step continues in. Without a method
		// there's no async info, without the method of a step there's no step.
		[Theory]
		[InlineData(PdbReaderOptions.None, "kickoff method that doesn't exist")]
		[InlineData(PdbReaderOptions.MicrosoftComReader, "kickoff method that doesn't exist")]
		[InlineData(PdbReaderOptions.None, "step method that is a type")]
		[InlineData(PdbReaderOptions.MicrosoftComReader, "step method that is a type")]
		[InlineData(PdbReaderOptions.None, "step method that doesn't exist")]
		[InlineData(PdbReaderOptions.MicrosoftComReader, "step method that doesn't exist")]
		public void AsyncInfoWithoutItsMethodsIsIgnored(PdbReaderOptions readerOptions, string what) {
			SkipUnlessWindows();
			var pdb = (byte[])DebugInfoSource.CompiledWithWindowsPdb.Pdb!.Clone();
			var name = Encoding.Unicode.GetBytes("asyncMethodInfo\0");
			int index = IndexOf(pdb, name);
			Assert.True(index >= 0);
			Assert.Equal(-1, IndexOf(pdb.Skip(index + 1).ToArray(), name));
			// Kickoff method, catch handler offset, step count, the steps (yield offset, breakpoint method, breakpoint offset)
			int data = index + name.Length;
			using (var module = Load(DebugInfoSource.CompiledWithWindowsPdb, PdbReaderOptions.None)) {
				Assert.Equal(DebugInfoSource.GetMethod(module, "Async").MDToken.Raw, LittleEndian.ToUInt32(pdb, data));
				Assert.Equal(2, LittleEndian.ToInt32(pdb, data + 8));
				Assert.Equal(GetMoveNext(module).MDToken.Raw, LittleEndian.ToUInt32(pdb, data + 12 + 4));
			}
			switch (what) {
			case "kickoff method that doesn't exist": LittleEndian.GetBytes(0x06FFFFFF).CopyTo(pdb, data); break;
			case "step method that is a type": LittleEndian.GetBytes(0x02000001).CopyTo(pdb, data + 12 + 4); break;
			case "step method that doesn't exist": LittleEndian.GetBytes(0x06FFFFFF).CopyTo(pdb, data + 12 + 4); break;
			default: throw new ArgumentException(what);
			}

			using (var module = Load(new CompiledAssembly(DebugInfoSource.CompiledWithWindowsPdb.Image, pdb), readerOptions)) {
				var infos = GetMoveNext(module).CustomDebugInfos.OfType<PdbAsyncMethodCustomDebugInfo>().ToList();
				if (what.StartsWith("kickoff", StringComparison.Ordinal))
					Assert.Empty(infos);
				else {
					var step = Assert.Single(Assert.Single(infos).StepInfos);
					Assert.Same(GetMoveNext(module), step.BreakpointMethod);
				}
			}
		}
	}
}
