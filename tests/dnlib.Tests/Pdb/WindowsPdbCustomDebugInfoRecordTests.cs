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
			return header.Concat(LittleEndian.GetBytes(8 + dataAndPadding.Length)).Concat(dataAndPadding).ToArray();
		}

		static List<PdbCustomDebugInfo> Read(params byte[][] records) {
			var module = new ModuleDefUser("test.dll");
			var type = new TypeDefUser("Type");
			module.Types.Add(type);
			var method = new MethodDefUser("Method", MethodSig.CreateStatic(module.CorLibTypes.Void));
			type.Methods.Add(method);
			var body = new CilBody();
			body.Instructions.Add(OpCodes.Ret.ToInstruction());
			method.Body = body;

			var data = new byte[] { 4, (byte)records.Length, 0, 0 }.Concat(records.SelectMany(a => a)).ToArray();
			var result = new List<PdbCustomDebugInfo>();
			PdbCustomDebugInfoReader.Read(method, body, result, data);
			return result;
		}

		static byte[] GetData(PdbCustomDebugInfo info) => Assert.IsType<PdbEditAndContinueLocalSlotMapCustomDebugInfo>(info).Data;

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
			foreach (var dataAndPadding in new[] { new byte[0], new byte[1], new byte[2] }) {
				var result = Read(
					Record(PdbCustomDebugInfoKind.EditAndContinueLocalSlotMap, 0, 1, 2, 3, 4),
					Record(kind, 3, dataAndPadding),
					Record(PdbCustomDebugInfoKind.EditAndContinueLocalSlotMap, 0, 5, 6, 7, 8));
				Assert.Equal(new byte[] { 1, 2, 3, 4 }, GetData(Assert.Single(result)));
			}
		}
	}
}
