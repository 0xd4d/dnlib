// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// If the tokens are preserved, a reference (TypeSpec, MemberRef, MethodSpec, StandAloneSig) keeps its row only
	/// if it is the original row and still has its original columns. A row with a generic parameter of its user is a
	/// new object every time it's read: if one of these objects was changed, it gets a new row and the others keep
	/// the original row. A reference that the user created gets a new row.
	/// </summary>
	public class PreservedChangedRowTests {
		const string Source = @"
public static class A<T> {
	public static void X() { }
}
public static class H {
	public static void M<T>() { }
}
public class G<T> {
	public static void Calls() { A<T>.X(); A<T>.X(); H.M<T>(); H.M<T>(); }
}";

		static ModuleDefMD Load() => ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image);

		static MethodDef GetMethod(ModuleDef module, string name) => module.Find("G`1", isReflectionName: true)!.FindMethod(name)!;

		static byte[] WritePreservingTokens(ModuleDefMD module) {
			var options = new ModuleWriterOptions(module);
			options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
			var stream = new MemoryStream();
			module.Write(stream, options);
			return stream.ToArray();
		}

		static List<uint> GetOperandTokens(byte[] image, string method) {
			using (var module = ModuleDefMD.Load(image))
				return GetMethod(module, method).Body!.Instructions.Where(a => a.Operand is IMDTokenProvider).Select(a => ((IMDTokenProvider)a.Operand!).MDToken.Raw).ToList();
		}

		// Two calls of A<T>.X() use one MemberRef row. The second call's MemberRef is another object that is changed:
		// it gets a new row, the first call keeps the original row.
		[Fact]
		public void AChangedInstanceOfAGenericMemberRefGetsANewRow() {
			using (var module = Load()) {
				var instructions = GetMethod(module, "Calls").Body!.Instructions.Where(a => a.Operand is MemberRef).ToList();
				var first = (MemberRef)instructions[0].Operand!;
				var second = (MemberRef)instructions[1].Operand!;
				Assert.NotSame(first, second);
				Assert.Equal(first.MDToken, second.MDToken);
				uint rows = module.TablesStream.MemberRefTable.Rows;
				second.Name = "Y";

				var tokens = GetOperandTokens(WritePreservingTokens(module), "Calls");

				Assert.Equal(first.MDToken.Raw, tokens[0]);
				Assert.Equal(new MDToken(Table.MemberRef, rows + 1).Raw, tokens[1]);
			}
		}

		// Two calls of H.M<T>() use one MethodSpec row. The second call's MethodSpec is changed: it gets a new row.
		[Fact]
		public void AChangedInstanceOfAGenericMethodSpecGetsANewRow() {
			using (var module = Load()) {
				var instructions = GetMethod(module, "Calls").Body!.Instructions.Where(a => a.Operand is MethodSpec).ToList();
				var first = (MethodSpec)instructions[0].Operand!;
				var second = (MethodSpec)instructions[1].Operand!;
				Assert.NotSame(first, second);
				Assert.Equal(first.MDToken, second.MDToken);
				uint rows = module.TablesStream.MethodSpecTable.Rows;
				second.GenericInstMethodSig = new GenericInstMethodSig(module.CorLibTypes.Int32);

				var written = WritePreservingTokens(module);

				var tokens = GetOperandTokens(written, "Calls");
				Assert.Equal(first.MDToken.Raw, tokens[2]);
				Assert.Equal(new MDToken(Table.MethodSpec, rows + 1).Raw, tokens[3]);
				using (var writtenModule = ModuleDefMD.Load(written))
					Assert.Equal("System.Void H::M<System.Int32>()", writtenModule.ResolveMethodSpec(rows + 1)!.FullName);
			}
		}

		// The TypeSpec A<T> is the parent of both MemberRefs (one object per MemberRef). The second one's
		// TypeSpec is changed: it gets a new row.
		[Fact]
		public void AChangedInstanceOfAGenericTypeSpecGetsANewRow() {
			using (var module = Load()) {
				var instructions = GetMethod(module, "Calls").Body!.Instructions.Where(a => a.Operand is MemberRef).ToList();
				var first = (TypeSpec)((MemberRef)instructions[0].Operand!).Class!;
				var second = (TypeSpec)((MemberRef)instructions[1].Operand!).Class!;
				Assert.NotSame(first, second);
				Assert.Equal(first.MDToken, second.MDToken);
				uint rows = module.TablesStream.TypeSpecTable.Rows;
				var genericInst = (GenericInstSig)second.TypeSig!;
				second.TypeSig = new GenericInstSig(genericInst.GenericType, module.CorLibTypes.Int32);

				var written = WritePreservingTokens(module);

				using (var writtenModule = ModuleDefMD.Load(written)) {
					var calls = GetMethod(writtenModule, "Calls").Body!.Instructions.Where(a => a.Operand is MemberRef).Select(a => (MemberRef)a.Operand!).ToList();
					Assert.Equal(first.MDToken, calls[0].Class!.MDToken);
					Assert.Equal(new MDToken(Table.TypeSpec, rows + 1), calls[1].Class!.MDToken);
					Assert.Equal("A`1<System.Int32>", calls[1].Class!.FullName);
				}
			}
		}

		// A MethodSpec and a StandAloneSig that the user created get new rows. The same StandAloneSig object twice
		// has one row.
		[Fact]
		public void NewReferencesGetNewRows() {
			using (var module = Load()) {
				uint methodSpecs = module.TablesStream.MethodSpecTable.Rows;
				uint standAloneSigs = module.TablesStream.StandAloneSigTable.Rows;
				var body = GetMethod(module, "Calls").Body!;
				var methodSpec = (MethodSpec)body.Instructions.First(a => a.Operand is MethodSpec).Operand!;
				var newMethodSpec = new MethodSpecUser(methodSpec.Method, new GenericInstMethodSig(module.CorLibTypes.String));
				var signature = new StandAloneSigUser(new LocalSig(module.CorLibTypes.Int32));
				body.Instructions.Insert(0, OpCodes.Call.ToInstruction(newMethodSpec));
				body.Instructions.Insert(0, OpCodes.Pop.ToInstruction());
				body.Instructions.Insert(0, new Instruction(OpCodes.Ldtoken, signature));
				body.Instructions.Insert(0, OpCodes.Pop.ToInstruction());
				body.Instructions.Insert(0, new Instruction(OpCodes.Ldtoken, signature));

				var written = WritePreservingTokens(module);

				// The reader doesn't return a StandAloneSig operand, so the signature rows are counted
				var tokens = GetOperandTokens(written, "Calls");
				Assert.Equal(new MDToken(Table.MethodSpec, methodSpecs + 1).Raw, tokens[0]);
				using (var writtenModule = ModuleDefMD.Load(written)) {
					Assert.Equal(standAloneSigs + 1, writtenModule.TablesStream.StandAloneSigTable.Rows);
					Assert.Equal("System.Int32", ((LocalSig)writtenModule.ResolveStandAloneSig(standAloneSigs + 1)!.Signature!).Locals.Single().FullName);
					Assert.Equal("System.Void H::M<System.String>()", writtenModule.ResolveMethodSpec(methodSpecs + 1)!.FullName);
				}
			}
		}
	}
}
