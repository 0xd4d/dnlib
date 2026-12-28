// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.Diagnostics;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;

namespace dnlib.DotNet.Writer {
	sealed class SerializerMethodContext {
		readonly Dictionary<Instruction, uint> toOffset;
		readonly IWriterError helper;
		MethodDef? method;
		CilBody? body;
		uint bodySize;
		bool dictInitd;

		public bool HasBody => body is not null;

		public SerializerMethodContext(IWriterError helper) {
			toOffset = [];
			this.helper = helper;
		}

		internal void SetBody(MethodDef? method) {
			if (this.method != method) {
				toOffset.Clear();
				this.method = method;
				body = method?.Body;
				dictInitd = false;
			}
		}

		public uint GetOffset(Instruction? instr) {
			if (!dictInitd) {
				Debug2.Assert(body is not null);
				if (body is null)
					return 0;
				InitializeDict();
			}
			if (instr is null)
				return bodySize;
			if (toOffset.TryGetValue(instr, out uint offset))
				return offset;
			helper.Error("Couldn't find an instruction, maybe it was removed. It's still being referenced by some code or by the PDB");
			return bodySize;
		}

		/// <summary>
		/// Checks whether the scopes can be written: their instructions must be in the body
		/// </summary>
		public bool IsValid(PdbStateMachineHoistedLocalScopesCustomDebugInfo info) {
			if (body is null)
				return false;
			if (!dictInitd)
				InitializeDict();
			foreach (var scope in info.Scopes) {
				if (scope.IsSynthesizedLocal)
					continue;
				uint endOffset = bodySize;
				if (scope.Start is null || !toOffset.TryGetValue(scope.Start, out uint startOffset) ||
					(scope.End is not null && !toOffset.TryGetValue(scope.End, out endOffset)) || startOffset > endOffset)
					return false;
			}
			return true;
		}

		public bool IsSameMethod(MethodDef? method) => this.method == method;

		void InitializeDict() {
			Debug2.Assert(body is not null);
			Debug2.Assert(toOffset.Count == 0);
			uint offset = 0;
			var instrs = body.Instructions;
			for (int i = 0; i < instrs.Count; i++) {
				var instr = instrs[i];
				// The method body writer doesn't write it either
				if (instr is null)
					continue;
				toOffset[instr] = offset;
				offset += (uint)instr.GetSize();
			}
			bodySize = offset;
			dictInitd = true;
		}
	}
}
