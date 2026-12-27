// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.Diagnostics;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb.Symbols;

namespace dnlib.DotNet.Pdb.WindowsPdb {
	static class PseudoCustomDebugInfoFactory {
		public static PdbAsyncMethodCustomDebugInfo? TryCreateAsyncMethod(ModuleDef module, MethodDef method, CilBody? body, int asyncKickoffMethod, IList<SymbolAsyncStepInfo> asyncStepInfos, uint? asyncCatchHandlerILOffset, bool canReadOtherBodies, out bool needsOtherBody) {
			needsOtherBody = false;
			if (body is null)
				return null;
			var kickoffToken = new MDToken(asyncKickoffMethod);
			if (kickoffToken.Table != Table.Method)
				return null;
			if (module.ResolveToken(kickoffToken) is not MethodDef kickoffMethod)
				return null;

			var asyncMethod = new PdbAsyncMethodCustomDebugInfo(kickoffMethod, asyncStepInfos.Count);
			// See PdbUtils.GetInstruction()
			int bodySorted = 0, otherBodySorted = 0;
			CilBody? otherBody = null;

			if (asyncCatchHandlerILOffset is not null) {
				asyncMethod.CatchHandlerInstruction = GetInstruction(body, asyncCatchHandlerILOffset.Value, ref bodySorted);
				Debug2.AssertInput(asyncMethod.CatchHandlerInstruction is not null);
			}

			int count = asyncStepInfos.Count;
			for (int i = 0; i < count; i++) {
				var rawInfo = asyncStepInfos[i];
				var yieldInstruction = GetInstruction(body, rawInfo.YieldOffset, ref bodySorted);
				Debug2.AssertInput(yieldInstruction is not null);
				if (yieldInstruction is null)
					continue;
				MethodDef? breakpointMethod;
				Instruction? breakpointInstruction;
				if (PdbUtils.GetOriginalToken(method).Raw == rawInfo.BreakpointMethod) {
					breakpointMethod = method;
					breakpointInstruction = GetInstruction(body, rawInfo.BreakpointOffset, ref bodySorted);
				}
				else {
					var breakpointMethodToken = new MDToken(rawInfo.BreakpointMethod);
					Debug2.AssertInput(breakpointMethodToken.Table == Table.Method);
					if (breakpointMethodToken.Table != Table.Method)
						continue;
					breakpointMethod = module.ResolveToken(breakpointMethodToken) as MethodDef;
					Debug2.AssertInput(breakpointMethod is not null);
					if (breakpointMethod is null)
						continue;
					if (!canReadOtherBodies) {
						needsOtherBody = true;
						return null;
					}
					var breakpointBody = breakpointMethod.Body;
					if (breakpointBody != otherBody) {
						otherBody = breakpointBody;
						otherBodySorted = 0;
					}
					breakpointInstruction = GetInstruction(breakpointBody, rawInfo.BreakpointOffset, ref otherBodySorted);
				}
				Debug2.AssertInput(breakpointInstruction is not null);
				if (breakpointInstruction is null)
					continue;

				asyncMethod.StepInfos.Add(new PdbAsyncStepInfo(yieldInstruction, breakpointMethod, breakpointInstruction));
			}

			return asyncMethod;
		}

		static Instruction? GetInstruction(CilBody? body, uint offset, ref int sorted) {
			if (body is null)
				return null;
			return PdbUtils.GetInstruction(body.Instructions, offset, ref sorted);
		}
	}
}
