// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace dnlib.DotNet.Emit {
	/// <summary>
	/// Instruction utility methods
	/// </summary>
	public static class MethodUtils {
		/// <summary>
		/// Shorter instructions are converted to the longer form, eg. <c>Ldc_I4_1</c> is
		/// converted to <c>Ldc_I4</c> with a <c>1</c> as the operand.
		/// </summary>
		/// <param name="instructions">All instructions</param>
		/// <param name="locals">All locals</param>
		/// <param name="parameters">All method parameters, including the hidden 'this' parameter
		/// if it's an instance method. Use <see cref="MethodDef.Parameters"/>.</param>
		/// <returns><paramref name="instructions"/></returns>
		/// <exception cref="ArgumentException">If an instruction (eg. <c>Ldloc_2</c>) uses a local or a parameter
		/// that doesn't exist. The instructions before it have been converted.</exception>
		public static IList<Instruction> SimplifyMacros(this IList<Instruction> instructions, IList<Local> locals, IList<Parameter> parameters) {
			int count = instructions.Count;
			for (int i = 0; i < count; i++) {
				var instr = instructions[i];
				// A null instruction isn't written by the method body writer
				if (instr?.OpCode is null)
					continue;
				switch (instr.OpCode.Code) {
				case Code.Beq_S:
					instr.OpCode = OpCodes.Beq;
					break;

				case Code.Bge_S:
					instr.OpCode = OpCodes.Bge;
					break;

				case Code.Bge_Un_S:
					instr.OpCode = OpCodes.Bge_Un;
					break;

				case Code.Bgt_S:
					instr.OpCode = OpCodes.Bgt;
					break;

				case Code.Bgt_Un_S:
					instr.OpCode = OpCodes.Bgt_Un;
					break;

				case Code.Ble_S:
					instr.OpCode = OpCodes.Ble;
					break;

				case Code.Ble_Un_S:
					instr.OpCode = OpCodes.Ble_Un;
					break;

				case Code.Blt_S:
					instr.OpCode = OpCodes.Blt;
					break;

				case Code.Blt_Un_S:
					instr.OpCode = OpCodes.Blt_Un;
					break;

				case Code.Bne_Un_S:
					instr.OpCode = OpCodes.Bne_Un;
					break;

				case Code.Br_S:
					instr.OpCode = OpCodes.Br;
					break;

				case Code.Brfalse_S:
					instr.OpCode = OpCodes.Brfalse;
					break;

				case Code.Brtrue_S:
					instr.OpCode = OpCodes.Brtrue;
					break;

				case Code.Ldarg_0:
					instr.Operand = ReadList(parameters, 0, instr);
					instr.OpCode = OpCodes.Ldarg;
					break;

				case Code.Ldarg_1:
					instr.Operand = ReadList(parameters, 1, instr);
					instr.OpCode = OpCodes.Ldarg;
					break;

				case Code.Ldarg_2:
					instr.Operand = ReadList(parameters, 2, instr);
					instr.OpCode = OpCodes.Ldarg;
					break;

				case Code.Ldarg_3:
					instr.Operand = ReadList(parameters, 3, instr);
					instr.OpCode = OpCodes.Ldarg;
					break;

				case Code.Ldarg_S:
					instr.OpCode = OpCodes.Ldarg;
					break;

				case Code.Ldarga_S:
					instr.OpCode = OpCodes.Ldarga;
					break;

				case Code.Ldc_I4_0:
					instr.OpCode = OpCodes.Ldc_I4;
					instr.Operand = 0;
					break;

				case Code.Ldc_I4_1:
					instr.OpCode = OpCodes.Ldc_I4;
					instr.Operand = 1;
					break;

				case Code.Ldc_I4_2:
					instr.OpCode = OpCodes.Ldc_I4;
					instr.Operand = 2;
					break;

				case Code.Ldc_I4_3:
					instr.OpCode = OpCodes.Ldc_I4;
					instr.Operand = 3;
					break;

				case Code.Ldc_I4_4:
					instr.OpCode = OpCodes.Ldc_I4;
					instr.Operand = 4;
					break;

				case Code.Ldc_I4_5:
					instr.OpCode = OpCodes.Ldc_I4;
					instr.Operand = 5;
					break;

				case Code.Ldc_I4_6:
					instr.OpCode = OpCodes.Ldc_I4;
					instr.Operand = 6;
					break;

				case Code.Ldc_I4_7:
					instr.OpCode = OpCodes.Ldc_I4;
					instr.Operand = 7;
					break;

				case Code.Ldc_I4_8:
					instr.OpCode = OpCodes.Ldc_I4;
					instr.Operand = 8;
					break;

				case Code.Ldc_I4_M1:
					instr.OpCode = OpCodes.Ldc_I4;
					instr.Operand = -1;
					break;

				case Code.Ldc_I4_S:
					instr.Operand = instr.GetLdcI4Value();
					instr.OpCode = OpCodes.Ldc_I4;
					break;

				case Code.Ldloc_0:
					instr.Operand = ReadList(locals, 0, instr);
					instr.OpCode = OpCodes.Ldloc;
					break;

				case Code.Ldloc_1:
					instr.Operand = ReadList(locals, 1, instr);
					instr.OpCode = OpCodes.Ldloc;
					break;

				case Code.Ldloc_2:
					instr.Operand = ReadList(locals, 2, instr);
					instr.OpCode = OpCodes.Ldloc;
					break;

				case Code.Ldloc_3:
					instr.Operand = ReadList(locals, 3, instr);
					instr.OpCode = OpCodes.Ldloc;
					break;

				case Code.Ldloc_S:
					instr.OpCode = OpCodes.Ldloc;
					break;

				case Code.Ldloca_S:
					instr.OpCode = OpCodes.Ldloca;
					break;

				case Code.Leave_S:
					instr.OpCode = OpCodes.Leave;
					break;

				case Code.Starg_S:
					instr.OpCode = OpCodes.Starg;
					break;

				case Code.Stloc_0:
					instr.Operand = ReadList(locals, 0, instr);
					instr.OpCode = OpCodes.Stloc;
					break;

				case Code.Stloc_1:
					instr.Operand = ReadList(locals, 1, instr);
					instr.OpCode = OpCodes.Stloc;
					break;

				case Code.Stloc_2:
					instr.Operand = ReadList(locals, 2, instr);
					instr.OpCode = OpCodes.Stloc;
					break;

				case Code.Stloc_3:
					instr.Operand = ReadList(locals, 3, instr);
					instr.OpCode = OpCodes.Stloc;
					break;

				case Code.Stloc_S:
					instr.OpCode = OpCodes.Stloc;
					break;
				}
			}
			return instructions;
		}

		// The instruction isn't changed if it throws (the caller changes the opcode after this)
		static T ReadList<T>(IList<T>? list, int index, Instruction instr) where T : class {
			if (list is not null && unchecked((uint)index) < (uint)list.Count)
				return list[index];
			var kind = typeof(T) == typeof(Local) ? "local" : "parameter";
			throw new ArgumentException($"{instr.OpCode} uses {kind} {index} but there are only {list?.Count ?? 0} {kind}s");
		}

		/// <summary>
		/// Optimizes instructions by using the shorter form if possible. Eg. <c>Ldc_I4</c> <c>1</c>
		/// will be replaced with <c>Ldc_I4_1</c>.
		/// </summary>
		/// <param name="instructions">All instructions</param>
		/// <returns><paramref name="instructions"/></returns>
		public static IList<Instruction> OptimizeMacros(this IList<Instruction> instructions) {
			int count = instructions.Count;
			for (int i = 0; i < count; i++) {
				var instr = instructions[i];
				if (instr?.OpCode is null)
					continue;
				Parameter? arg;
				Local? local;
				switch (instr.OpCode.Code) {
				case Code.Ldarg:
				case Code.Ldarg_S:
					arg = instr.Operand as Parameter;
					if (arg is null)
						break;
					if (arg.Index == 0) {
						instr.OpCode = OpCodes.Ldarg_0;
						instr.Operand = null;
					}
					else if (arg.Index == 1) {
						instr.OpCode = OpCodes.Ldarg_1;
						instr.Operand = null;
					}
					else if (arg.Index == 2) {
						instr.OpCode = OpCodes.Ldarg_2;
						instr.Operand = null;
					}
					else if (arg.Index == 3) {
						instr.OpCode = OpCodes.Ldarg_3;
						instr.Operand = null;
					}
					else if (arg.Index is >= byte.MinValue and <= byte.MaxValue)
						instr.OpCode = OpCodes.Ldarg_S;
					break;

				case Code.Ldarga:
					arg = instr.Operand as Parameter;
					if (arg is null)
						break;
					if (arg.Index is >= byte.MinValue and <= byte.MaxValue)
						instr.OpCode = OpCodes.Ldarga_S;
					break;

				case Code.Ldc_I4:
				case Code.Ldc_I4_S:
					int i4;
					if (instr.Operand is int operand)
						i4 = operand;
					else if (instr.Operand is sbyte i1)
						i4 = i1;
					else if (instr.Operand is byte && instr.OpCode.Code == Code.Ldc_I4_S)
						i4 = instr.GetLdcI4Value();
					else
						break;
					switch (i4) {
					case 0:
						instr.OpCode = OpCodes.Ldc_I4_0;
						instr.Operand = null;
						break;

					case 1:
						instr.OpCode = OpCodes.Ldc_I4_1;
						instr.Operand = null;
						break;

					case 2:
						instr.OpCode = OpCodes.Ldc_I4_2;
						instr.Operand = null;
						break;

					case 3:
						instr.OpCode = OpCodes.Ldc_I4_3;
						instr.Operand = null;
						break;

					case 4:
						instr.OpCode = OpCodes.Ldc_I4_4;
						instr.Operand = null;
						break;

					case 5:
						instr.OpCode = OpCodes.Ldc_I4_5;
						instr.Operand = null;
						break;

					case 6:
						instr.OpCode = OpCodes.Ldc_I4_6;
						instr.Operand = null;
						break;

					case 7:
						instr.OpCode = OpCodes.Ldc_I4_7;
						instr.Operand = null;
						break;

					case 8:
						instr.OpCode = OpCodes.Ldc_I4_8;
						instr.Operand = null;
						break;

					case -1:
						instr.OpCode = OpCodes.Ldc_I4_M1;
						instr.Operand = null;
						break;

					default:
						if (i4 is >= sbyte.MinValue and <= sbyte.MaxValue) {
							instr.OpCode = OpCodes.Ldc_I4_S;
							instr.Operand = (sbyte)i4;
						}
						break;
					}
					break;

				case Code.Ldloc:
				case Code.Ldloc_S:
					local = instr.Operand as Local;
					if (local is null)
						break;
					if (local.Index == 0) {
						instr.OpCode = OpCodes.Ldloc_0;
						instr.Operand = null;
					}
					else if (local.Index == 1) {
						instr.OpCode = OpCodes.Ldloc_1;
						instr.Operand = null;
					}
					else if (local.Index == 2) {
						instr.OpCode = OpCodes.Ldloc_2;
						instr.Operand = null;
					}
					else if (local.Index == 3) {
						instr.OpCode = OpCodes.Ldloc_3;
						instr.Operand = null;
					}
					else if (local.Index is >= byte.MinValue and <= byte.MaxValue)
						instr.OpCode = OpCodes.Ldloc_S;
					break;

				case Code.Ldloca:
					local = instr.Operand as Local;
					if (local is null)
						break;
					if (local.Index is >= byte.MinValue and <= byte.MaxValue)
						instr.OpCode = OpCodes.Ldloca_S;
					break;

				case Code.Starg:
					arg = instr.Operand as Parameter;
					if (arg is null)
						break;
					if (arg.Index is >= byte.MinValue and <= byte.MaxValue)
						instr.OpCode = OpCodes.Starg_S;
					break;

				case Code.Stloc:
				case Code.Stloc_S:
					local = instr.Operand as Local;
					if (local is null)
						break;
					if (local.Index == 0) {
						instr.OpCode = OpCodes.Stloc_0;
						instr.Operand = null;
					}
					else if (local.Index == 1) {
						instr.OpCode = OpCodes.Stloc_1;
						instr.Operand = null;
					}
					else if (local.Index == 2) {
						instr.OpCode = OpCodes.Stloc_2;
						instr.Operand = null;
					}
					else if (local.Index == 3) {
						instr.OpCode = OpCodes.Stloc_3;
						instr.Operand = null;
					}
					else if (local.Index is >= byte.MinValue and <= byte.MaxValue)
						instr.OpCode = OpCodes.Stloc_S;
					break;
				}
			}

			return OptimizeBranches(instructions);
		}

		/// <summary>
		/// Short branch instructions are converted to the long form, eg. <c>Beq_S</c> is
		/// converted to <c>Beq</c>.
		/// </summary>
		/// <param name="instructions">All instructions</param>
		/// <returns><paramref name="instructions"/></returns>
		public static IList<Instruction> SimplifyBranches(this IList<Instruction> instructions) {
			int count = instructions.Count;
			for (int i = 0; i < count; i++) {
				var instr = instructions[i];
				if (instr?.OpCode is null)
					continue;
				switch (instr.OpCode.Code) {
				case Code.Beq_S: instr.OpCode = OpCodes.Beq; break;
				case Code.Bge_S: instr.OpCode = OpCodes.Bge; break;
				case Code.Bgt_S: instr.OpCode = OpCodes.Bgt; break;
				case Code.Ble_S: instr.OpCode = OpCodes.Ble; break;
				case Code.Blt_S: instr.OpCode = OpCodes.Blt; break;
				case Code.Bne_Un_S: instr.OpCode = OpCodes.Bne_Un; break;
				case Code.Bge_Un_S: instr.OpCode = OpCodes.Bge_Un; break;
				case Code.Bgt_Un_S: instr.OpCode = OpCodes.Bgt_Un; break;
				case Code.Ble_Un_S: instr.OpCode = OpCodes.Ble_Un; break;
				case Code.Blt_Un_S: instr.OpCode = OpCodes.Blt_Un; break;
				case Code.Br_S: instr.OpCode = OpCodes.Br; break;
				case Code.Brfalse_S: instr.OpCode = OpCodes.Brfalse; break;
				case Code.Brtrue_S: instr.OpCode = OpCodes.Brtrue; break;
				case Code.Leave_S: instr.OpCode = OpCodes.Leave; break;
				}
			}
			return instructions;
		}

		/// <summary>
		/// Optimizes branches by using the smallest possible branch
		/// </summary>
		/// <param name="instructions">All instructions</param>
		/// <returns><paramref name="instructions"/></returns>
		public static IList<Instruction> OptimizeBranches(this IList<Instruction> instructions) {
			// A short branch only makes the distances that span it shorter, so a branch that fits keeps fitting
			// and the branches that end up short don't depend on the order they're shortened in. The forward
			// branches are checked from the last instruction: the sizes of the instructions after a branch
			// are then final in that sweep and a chain of branches that only fit after the next one is
			// shortened is done in one sweep. The backward branches are checked the other way around.
			// Shortening a branch once per pass over all instructions took O(n^2) time for such a chain, but it's faster for
			// normal methods: one or two passes are usually enough. A chain in a small method takes about
			// 0.2 ms. The result is the same.

			int count = instructions.Count;
			if (count < 200)
				return OptimizeBranchesOnePassAtATime(instructions);
			// The offset of an instruction is its index until the end, so the index of a target is found
			for (int i = 0; i < count; i++) {
				var instr = instructions[i];
				if (instr?.OpCode is null)
					return OptimizeBranchesOnePassAtATime(instructions);
				instr.Offset = (uint)i;
			}
			var sizes = new int[count];
			bool hasLongBranch = false;
			for (int i = 0; i < count; i++) {
				var instr = instructions[i];
				// The same instruction is in the list more than once
				if (instr.Offset != (uint)i)
					return OptimizeBranchesOnePassAtATime(instructions);
				sizes[i] = instr.GetSize();
				if (TryGetShortBranch(instr.OpCode.Code, out _) && instr.Operand is Instruction target) {
					// The target isn't in the list: the old algorithm uses its offset, whatever it is
					if (target.Offset >= (uint)count || instructions[(int)target.Offset] != target)
						return OptimizeBranchesOnePassAtATime(instructions);
					hasLongBranch = true;
				}
			}

			if (hasLongBranch) {
				var sums = new long[count + 1];
				while (true) {
					// Forward branches and branches to themselves. sums[k] = size of instructions k..count-1
					sums[count] = 0;
					for (int i = count - 1; i >= 0; i--) {
						var instr = instructions[i];
						if (TryGetShortBranch(instr.OpCode.Code, out var shortOpCode) && instr.Operand is Instruction target) {
							int t = (int)target.Offset;
							// The displacement is the size of the instructions between the branch and its target
							if (t == i || (t > i && sums[i + 1] - sums[t] <= sbyte.MaxValue)) {
								instr.OpCode = shortOpCode;
								sizes[i] = instr.GetSize();
							}
						}
						sums[i] = sums[i + 1] + sizes[i];
					}

					// Backward branches. sums[k] = size of instructions 0..k-1
					bool modified = false;
					sums[0] = 0;
					for (int i = 0; i < count; i++) {
						var instr = instructions[i];
						if (TryGetShortBranch(instr.OpCode.Code, out var shortOpCode) && instr.Operand is Instruction target) {
							int t = (int)target.Offset;
							// The displacement is from the end of the short branch
							const int operandSize = 1;
							if (t < i && sums[i] - sums[t] + shortOpCode.Size + operandSize <= -sbyte.MinValue) {
								instr.OpCode = shortOpCode;
								sizes[i] = instr.GetSize();
								modified = true;
							}
						}
						sums[i + 1] = sums[i] + sizes[i];
					}
					// A shortened forward branch was seen by the backward branches after it, but a shortened
					// backward branch can make a forward branch fit
					if (!modified)
						break;
				}
			}

			UpdateInstructionOffsets(instructions);
			return instructions;
		}

		static bool TryGetShortBranch(Code code, [NotNullWhen(true)] out OpCode? shortOpCode) {
			switch (code) {
			case Code.Beq: shortOpCode = OpCodes.Beq_S; return true;
			case Code.Bge: shortOpCode = OpCodes.Bge_S; return true;
			case Code.Bge_Un: shortOpCode = OpCodes.Bge_Un_S; return true;
			case Code.Bgt: shortOpCode = OpCodes.Bgt_S; return true;
			case Code.Bgt_Un: shortOpCode = OpCodes.Bgt_Un_S; return true;
			case Code.Ble: shortOpCode = OpCodes.Ble_S; return true;
			case Code.Ble_Un: shortOpCode = OpCodes.Ble_Un_S; return true;
			case Code.Blt: shortOpCode = OpCodes.Blt_S; return true;
			case Code.Blt_Un: shortOpCode = OpCodes.Blt_Un_S; return true;
			case Code.Bne_Un: shortOpCode = OpCodes.Bne_Un_S; return true;
			case Code.Br: shortOpCode = OpCodes.Br_S; return true;
			case Code.Brfalse: shortOpCode = OpCodes.Brfalse_S; return true;
			case Code.Brtrue: shortOpCode = OpCodes.Brtrue_S; return true;
			case Code.Leave: shortOpCode = OpCodes.Leave_S; return true;
			default: shortOpCode = null; return false;
			}
		}

		// Used if the method is small, if an instruction is null or in the list more than once, or if a target isn't in the list:
		// each pass shortens all the branches that fit with the offsets at the start of the pass
		static IList<Instruction> OptimizeBranchesOnePassAtATime(IList<Instruction> instructions) {
			while (true) {
				UpdateInstructionOffsets(instructions);

				bool modified = false;
				int count = instructions.Count;
				for (int i = 0; i < count; i++) {
					var instr = instructions[i];
					if (instr?.OpCode is null)
						continue;
					if (!TryGetShortBranch(instr.OpCode.Code, out var shortOpCode))
						continue;
					if (instr.Operand is not Instruction targetInstr)
						continue;

					int afterShortInstr;
					if (targetInstr.Offset >= instr.Offset) {
						// Target is >= this instruction so use the offset after
						// current instruction
						afterShortInstr = (int)instr.Offset + instr.GetSize();
					}
					else {
						// Target is < this instruction so use the offset after
						// the short instruction
						const int operandSize = 1;
						afterShortInstr = (int)instr.Offset + shortOpCode.Size + operandSize;
					}

					// A target that isn't in the list can have any offset
					long displ = (long)targetInstr.Offset - afterShortInstr;
					if (displ is >= sbyte.MinValue and <= sbyte.MaxValue) {
						instr.OpCode = shortOpCode;
						modified = true;
					}
				}
				if (!modified)
					return instructions;
			}
		}

		/// <summary>
		/// Updates each instruction's offset
		/// </summary>
		/// <param name="instructions">All instructions</param>
		/// <returns>Total size in bytes of all instructions</returns>
		public static uint UpdateInstructionOffsets(this IList<Instruction> instructions) {
			uint offset = 0;
			int count = instructions.Count;
			for (int i = 0; i < count; i++) {
				var instr = instructions[i];
				// A null instruction isn't written by the method body writer: it has no size
				if (instr is null)
					continue;
				instr.Offset = offset;
				offset += (uint)instr.GetSize();
			}
			return offset;
		}
	}
}
