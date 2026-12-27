// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.TestUtils;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.WindowsPdb;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The custom debug info of a method in a Windows PDB: a 4-byte header (version, record count) and records.
	/// A record is a version, a kind, a byte that isn't used, the size of the padding at the end of the record
	/// (only newer kinds have padding), the size of the record (with this 8-byte header) and the data. The
	/// tests give the reader the bytes, so they run on every OS.
	/// </summary>
	public class WindowsPdbCustomDebugInfoRecordTests {
		static byte[] Record(PdbCustomDebugInfoKind kind, int paddingSize, params byte[] dataAndPadding) {
			var header = new byte[] { 4, (byte)kind, 0, (byte)paddingSize };
			return [.. header, .. LittleEndian.GetBytes(8 + dataAndPadding.Length), .. dataAndPadding];
		}

		static List<PdbCustomDebugInfo> Read(params byte[][] records) {
			var body = new CilBody();
			body.Instructions.Add(OpCodes.Ret.ToInstruction());
			return Read(body, records);
		}

		static List<PdbCustomDebugInfo> Read(CilBody body, params byte[][] records) {
			var module = new ModuleDefUser("test.dll");
			var type = new TypeDefUser("Type");
			module.Types.Add(type);
			var method = new MethodDefUser("Method", MethodSig.CreateStatic(module.CorLibTypes.Void));
			type.Methods.Add(method);
			method.Body = body;

			var data = new byte[] { 4, (byte)records.Length, 0, 0 }.Concat(records.SelectMany(a => a)).ToArray();
			var result = new List<PdbCustomDebugInfo>();
			PdbCustomDebugInfoReader.Read(method, body, result, data);
			return result;
		}

		static byte[] GetData(PdbCustomDebugInfo info) => Assert.IsType<PdbEditAndContinueLocalSlotMapCustomDebugInfo>(info).Data;

		// The end is inclusive. Files that were written by Mono.Cecil have a scope { 0, 1 } if the local was created by the compiler.
		// Fixed in this commit: it was the end of the method if it's inside an instruction
		[Theory]
		[InlineData(0, 0, -1, -1)]
		[InlineData(0, 1, 0, 1)]
		[InlineData(0, 4, 0, 1)]
		[InlineData(0, 5, 0, 2)]
		[InlineData(5, 5, 1, 2)]
		[InlineData(5, 6, 1, 3)]
		[InlineData(5, 7, 1, 3)]
		[InlineData(5, 9, 1, 4)]
		[InlineData(5, 10, 1, -1)]
		[InlineData(5, 100, 1, -1)]
		public void EndOfAHoistedLocalScopeCanBeInsideAnInstruction(int start, int end, int startIndex, int endIndex) {
			var body = new CilBody();
			body.Instructions.Add(OpCodes.Ldc_I4.ToInstruction(0x12345678)); // 0
			body.Instructions.Add(OpCodes.Pop.ToInstruction()); // 5

			body.Instructions.Add(OpCodes.Ldc_I4_S.ToInstruction((sbyte)1)); // 6

			body.Instructions.Add(OpCodes.Ldc_I4_S.ToInstruction((sbyte)1)); // 8

			body.Instructions.Add(OpCodes.Ret.ToInstruction()); // 10

			body.UpdateInstructionOffsets();
			var info = Read(body, Record(PdbCustomDebugInfoKind.StateMachineHoistedLocalScopes, 0, [.. LittleEndian.GetBytes(1), .. LittleEndian.GetBytes(start), .. LittleEndian.GetBytes(end)]));
			var scope = Assert.Single(Assert.IsType<PdbStateMachineHoistedLocalScopesCustomDebugInfo>(Assert.Single(info)).Scopes);
			Assert.Same(startIndex < 0 ? null : body.Instructions[startIndex], scope.Start);
			Assert.Same(endIndex < 0 ? null : body.Instructions[endIndex], scope.End);
		}

		[Fact]
		public void PaddingIsNotPartOfTheData() {
			var result = Read(
				Record(PdbCustomDebugInfoKind.EditAndContinueLocalSlotMap, 3, 1, 0, 0, 0),
				Record(PdbCustomDebugInfoKind.EditAndContinueLocalSlotMap, 0, 2, 3, 4, 5));
			Assert.Equal(2, result.Count);
			Assert.Equal(new byte[] { 1 }, GetData(result[0]));
			Assert.Equal(new byte[] { 2, 3, 4, 5 }, GetData(result[1]));
		}

		// The records before it are returned, the record and the records after it aren't read. Only the kinds after
		// DynamicLocals have padding.
		[Theory]
		[InlineData(PdbCustomDebugInfoKind.EditAndContinueLocalSlotMap)]
		[InlineData(PdbCustomDebugInfoKind.EditAndContinueLambdaMap)]
		[InlineData(PdbCustomDebugInfoKind.TupleElementNames)]
		[InlineData((PdbCustomDebugInfoKind)200)]
		public void RecordWhosePaddingIsBiggerThanItsDataEndsTheData(PdbCustomDebugInfoKind kind) {
			foreach (var dataAndPadding in new[] { [], new byte[1], new byte[2] }) {
				var result = Read(
					Record(PdbCustomDebugInfoKind.EditAndContinueLocalSlotMap, 0, 1, 2, 3, 4),
					Record(kind, 3, dataAndPadding),
					Record(PdbCustomDebugInfoKind.EditAndContinueLocalSlotMap, 0, 5, 6, 7, 8));
				Assert.Equal(new byte[] { 1, 2, 3, 4 }, GetData(Assert.Single(result)));
			}
		}
	}
}
