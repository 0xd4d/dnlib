// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;

namespace dnlib.DotNet.Pdb {
	static class PdbUtils {
		/// <summary>
		/// Gets the module that <paramref name="method"/> was read from. The tokens in the PDB are tokens of that module, but the
		/// method could've been removed or moved to another module before its debug info is read.
		/// </summary>
		/// <param name="method">Method</param>
		public static ModuleDef GetOriginalModule(MethodDef method) => (method as MethodDefMD)?.ReaderModule ?? method.Module!;

		/// <summary>
		/// Gets the token that <paramref name="method"/> has in the file and the PDB, also if the user changed its rid
		/// </summary>
		/// <param name="method">Method</param>
		public static MDToken GetOriginalToken(MethodDef method) => method is MethodDefMD md ? new MDToken(Table.Method, md.OrigRid) : method.MDToken;

		/// <summary>
		/// Finds the instruction at IL offset <paramref name="offset"/>. The instructions of a body that was read
		/// are sorted by offset, but those of a body from an <see cref="IMethodDecrypter"/> might not be: if the
		/// binary search finds nothing and the offsets aren't sorted, every instruction is checked.
		/// A null instruction (added by the user) is skipped.
		/// </summary>
		/// <param name="instructions">Instructions</param>
		/// <param name="offset">IL offset</param>
		/// <param name="sorted">Initialize it to 0 and pass the same variable to every call that has the same
		/// <paramref name="instructions"/>: it's set to 1 if the offsets are sorted and to 2 if they're not, so
		/// that's only checked once</param>
		/// <returns>The instruction or <c>null</c> if no instruction has that offset</returns>
		public static Instruction? GetInstruction(IList<Instruction> instructions, uint offset, ref int sorted) {
			if (sorted != 2) {
				var instr = GetInstructionSorted(instructions, offset);
				if (instr is not null)
					return instr;
				if (sorted == 0)
					sorted = AreOffsetsSorted(instructions) ? 1 : 2;
				if (sorted == 1)
					return null;
			}
			int count = instructions.Count;
			for (int i = 0; i < count; i++) {
				var instr = instructions[i];
				if (instr is not null && instr.Offset == offset)
					return instr;
			}
			return null;
		}

		/// <summary>
		/// Finds the first instruction that isn't in a scope that ends at IL offset <paramref name="offset"/> (exclusive). The
		/// offset can be inside of the scope's last instruction, eg. Mono.Cecil writes such scopes.
		/// </summary>
		/// <param name="instructions">Instructions</param>
		/// <param name="offset">End offset of the scope</param>
		/// <param name="sorted">See <see cref="GetInstruction"/></param>
		/// <returns>The instruction or <c>null</c> if it's the end of the method</returns>
		public static Instruction? GetEndInstruction(IList<Instruction> instructions, uint offset, ref int sorted) {
			var result = GetInstruction(instructions, offset, ref sorted);
			if (result is not null)
				return result;
			int count = instructions.Count;
			int start = 0;
			if (sorted == 1) {
				// Find the first instruction after the offset. A null instruction is skipped by the loop below.
				int lo = 0, hi = count - 1;
				while (lo <= hi) {
					int mid = lo + (hi - lo) / 2;
					int j = mid;
					while (j >= lo && instructions[j] is null)
						j--;
					if (j < lo || instructions[j].Offset < offset)
						lo = mid + 1;
					else
						hi = j - 1;
				}
				start = lo;
			}
			for (int i = start; i < count; i++) {
				var instr = instructions[i];
				if (instr is not null && instr.Offset > offset && (result is null || instr.Offset < result.Offset)) {
					result = instr;
					if (sorted == 1)
						break;
				}
			}
			return result;
		}

		static bool AreOffsetsSorted(IList<Instruction> instructions) {
			int count = instructions.Count;
			Instruction? prev = null;
			for (int i = 0; i < count; i++) {
				var instr = instructions[i];
				if (instr is null)
					continue;
				if (prev is not null && prev.Offset >= instr.Offset)
					return false;
				prev = instr;
			}
			return true;
		}

		static Instruction? GetInstructionSorted(IList<Instruction> instructions, uint offset) {
			int lo = 0, hi = instructions.Count - 1;
			while (lo <= hi) {
				int i = lo + (hi - lo) / 2;
				var instr = instructions[i];
				if (instr is null) {
					// Use the closest instruction in [lo, hi] that isn't null
					int j = i - 1;
					while (j >= lo && instructions[j] is null)
						j--;
					if (j < lo) {
						j = i + 1;
						while (j <= hi && instructions[j] is null)
							j++;
						if (j > hi)
							return null;
					}
					i = j;
					instr = instructions[i];
				}
				if (instr.Offset == offset)
					return instr;
				if (offset < instr.Offset)
					hi = i - 1;
				else
					lo = i + 1;
			}
			return null;
		}

		/// <summary>
		/// Gets the language of the first sequence point that has a document with a language, or an empty <see cref="Guid"/> if
		/// there's none
		/// </summary>
		public static Guid GetLanguage(CilBody body) {
			var instrs = body.Instructions;
			for (int i = 0; i < instrs.Count; i++) {
				if (body.GetSequencePoint(instrs[i])?.Document is PdbDocument doc && doc.Language != Guid.Empty)
					return doc.Language;
			}
			return Guid.Empty;
		}

		public static bool IsEndInclusive(PdbFileKind pdbFileKind, Compiler compiler) =>
			pdbFileKind == PdbFileKind.WindowsPDB && (compiler is Compiler.VisualBasic or Compiler.CSharp1);

		/// <summary>
		/// Checks whether a PDB writer can write <paramref name="pdbLocal"/>: its <see cref="PdbLocal.Local"/>
		/// must be a local of <paramref name="body"/>
		/// </summary>
		/// <param name="pdbLocal">PDB local, not null</param>
		/// <param name="body">Body of the method that owns the PDB local</param>
		/// <param name="errorMessage">Error message if it's not valid. <c>{0}</c> is the name of the PDB local</param>
		/// <returns><c>true</c> if it can be written</returns>
		public static bool IsValidLocal(PdbLocal pdbLocal, CilBody? body, [NotNullWhen(false)] out string? errorMessage) {
			var local = pdbLocal.Local;
			if (local is null) {
				errorMessage = "PDB local '{0}' has no local (PdbLocal.Local is null)";
				return false;
			}
			var variables = body?.Variables;
			int index = local.Index;
			if (variables is null || unchecked((uint)index) >= (uint)variables.Count || variables[index] != local) {
				errorMessage = "The local of PDB local '{0}' isn't a local of the method body, maybe it was removed";
				return false;
			}
			errorMessage = null;
			return true;
		}
	}

	/// <summary>
	/// Offsets of the instructions of methods other than the method being written, eg. async step info
	/// breakpoint methods. One instance is used for the whole PDB write. The first lookup in a method scans
	/// its instructions, the second one creates a dictionary that all later lookups use.
	/// </summary>
	sealed class InstructionOffsetCache {
		// The value is null if the method has only been scanned once
		readonly Dictionary<MethodDef, Dictionary<Instruction, uint>?> cache = [];

		/// <summary>
		/// Gets the offset of <paramref name="instr"/> in <paramref name="body"/>. If the instruction is in the
		/// body more than once, its first offset is returned.
		/// </summary>
		/// <param name="method">Method, not null</param>
		/// <param name="body">Body of <paramref name="method"/>, not null</param>
		/// <param name="instr">Instruction, not null</param>
		/// <param name="offset">Updated with the offset of <paramref name="instr"/></param>
		/// <returns><c>false</c> if <paramref name="instr"/> isn't in the body</returns>
		public bool TryGetOffset(MethodDef method, CilBody body, Instruction instr, out uint offset) {
			var instrs = body.Instructions;
			if (cache.TryGetValue(method, out var offsets)) {
				if (offsets is null) {
					offsets = new Dictionary<Instruction, uint>(instrs.Count);
					uint currOffset = 0;
					for (int i = 0; i < instrs.Count; i++) {
						var currInstr = instrs[i];
						if (currInstr is null)
							continue;
						if (!offsets.ContainsKey(currInstr))
							offsets.Add(currInstr, currOffset);
						currOffset += (uint)currInstr.GetSize();
					}
					cache[method] = offsets;
				}
				return offsets.TryGetValue(instr, out offset);
			}

			cache.Add(method, null);
			offset = 0;
			for (int i = 0; i < instrs.Count; i++) {
				var currInstr = instrs[i];
				if (currInstr is null)
					continue;
				if (currInstr == instr)
					return true;
				offset += (uint)currInstr.GetSize();
			}
			offset = 0;
			return false;
		}
	}
}
