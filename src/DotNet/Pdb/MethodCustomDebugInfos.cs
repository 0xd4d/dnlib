// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using dnlib.DotNet.Emit;

namespace dnlib.DotNet.Pdb {
	/// <summary>
	/// The custom debug infos of a method that were read together with its body
	/// </summary>
	sealed class MethodCustomDebugInfos : List<PdbCustomDebugInfo> {
		// The instructions the body had when the infos were read, or null if no info depends on the body
		Instruction[]? originalInstructions;

		/// <summary>
		/// Checks whether any info has instructions or locals of the method's body
		/// </summary>
		/// <param name="infos">Custom debug infos of a method</param>
		public static bool DependOnBody(IList<PdbCustomDebugInfo> infos) {
			for (int i = 0; i < infos.Count; i++) {
				if (DependsOnBody(infos[i]))
					return true;
			}
			return false;
		}

		static bool DependsOnBody(PdbCustomDebugInfo info) =>
			info is PdbAsyncMethodCustomDebugInfo or PdbStateMachineHoistedLocalScopesCustomDebugInfo or
				PdbDynamicLocalsCustomDebugInfo or PdbTupleElementNamesCustomDebugInfo;

		/// <summary>
		/// Called when all infos have been read
		/// </summary>
		/// <param name="body">The original body, it must not have been changed yet</param>
		public void SetOriginalBody(CilBody body) {
			if (DependOnBody(this))
				originalInstructions = [.. body.Instructions];
		}

		/// <summary>
		/// Gets the infos for the current body. An instruction or a local that isn't in the body anymore can't be written, so what
		/// uses it is left out. The infos can get updated.
		/// </summary>
		/// <param name="body">Current body or <c>null</c> if the method has no CIL body</param>
		/// <returns>The infos, or <c>null</c> if the body was replaced with a body that has none of the original instructions, eg.
		/// a copy with new instructions and locals (dnSpyEx creates one if a body is edited)</returns>
		public List<PdbCustomDebugInfo>? GetInfosOfBody(CilBody? body) {
			if (originalInstructions is null)
				return [.. this];
			if (body is null)
				return FindAll(a => !DependsOnBody(a));

			// The value is the instruction, or the next one that wasn't removed, or null if there's none
			var currentOrNext = new Dictionary<Instruction, Instruction?>(originalInstructions.Length);
			var instructions = new HashSet<Instruction?>(body.Instructions);
			Instruction? next = null;
			for (int i = originalInstructions.Length - 1; i >= 0; i--) {
				var instr = originalInstructions[i];
				if (instructions.Contains(instr))
					next = instr;
				currentOrNext[instr] = next;
			}
			if (next is null && originalInstructions.Length != 0)
				return null;

			instructions.Add(null);
			var locals = new HashSet<Local?>(body.Variables) { null };
			return FindAll(info => UpdateInfo(info, instructions, currentOrNext, locals));
		}

		/// <summary>
		/// Fixes the scopes of infos that were read again with another body: a scope that ended at the end of the original body
		/// still ends at the end of the method, and not at the instruction that now has that offset
		/// </summary>
		/// <param name="newInfos">The same infos, but with instructions of the new body</param>
		public void FixEndsOfScopes(List<PdbCustomDebugInfo> newInfos) {
			if (Find(a => a is PdbStateMachineHoistedLocalScopesCustomDebugInfo) is not PdbStateMachineHoistedLocalScopesCustomDebugInfo oldInfo ||
				newInfos.Find(a => a is PdbStateMachineHoistedLocalScopesCustomDebugInfo) is not PdbStateMachineHoistedLocalScopesCustomDebugInfo newInfo)
				return;
			for (int i = 0; i < oldInfo.Scopes.Count && i < newInfo.Scopes.Count; i++) {
				if (oldInfo.Scopes[i].End is null)
					newInfo.Scopes[i] = new StateMachineHoistedLocalScope(newInfo.Scopes[i].Start, null);
			}
		}

		// Returns false if the info must be left out
		static bool UpdateInfo(PdbCustomDebugInfo info, HashSet<Instruction?> instructions, Dictionary<Instruction, Instruction?> currentOrNext, HashSet<Local?> locals) {
			switch (info) {
			case PdbAsyncMethodCustomDebugInfo asyncMethod:
				// The kickoff method is still correct if there are no steps
				if (!instructions.Contains(asyncMethod.CatchHandlerInstruction))
					asyncMethod.CatchHandlerInstruction = null;
				RemoveAll(asyncMethod.StepInfos, a => !instructions.Contains(a.YieldInstruction) || !instructions.Contains(a.BreakpointInstruction));
				return true;

			case PdbStateMachineHoistedLocalScopesCustomDebugInfo hoistedScopes:
				// The index of a scope is the index of its local, so a scope can't be removed
				var scopes = hoistedScopes.Scopes;
				for (int i = 0; i < scopes.Count; i++) {
					// It's also null if no instruction of the scope is left
					if (scopes[i].Start is Instruction start)
						scopes[i] = currentOrNext[start] is Instruction newStart ?
							new StateMachineHoistedLocalScope(newStart, scopes[i].End is Instruction end ? currentOrNext[end] : null) : new StateMachineHoistedLocalScope();
				}
				return true;

			case PdbDynamicLocalsCustomDebugInfo dynamicLocals:
				RemoveAll(dynamicLocals.Locals, a => !locals.Contains(a.Local));
				return dynamicLocals.Locals.Count != 0;

			case PdbTupleElementNamesCustomDebugInfo tupleNames:
				RemoveAll(tupleNames.Names, a => !locals.Contains(a.Local) || !instructions.Contains(a.ScopeStart) || !instructions.Contains(a.ScopeEnd));
				return tupleNames.Names.Count != 0;

			default:
				return true;
			}
		}

		static void RemoveAll<T>(IList<T> list, System.Predicate<T> match) {
			for (int i = list.Count - 1; i >= 0; i--) {
				if (match(list[i]))
					list.RemoveAt(i);
			}
		}
	}
}
