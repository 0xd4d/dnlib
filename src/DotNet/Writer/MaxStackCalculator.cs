// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using dnlib.DotNet.Emit;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Calculates max stack usage by following the control flow of the method, like the CLR does.
	/// This value can be placed in the fat method header's MaxStack field.
	/// </summary>
	/// <remarks>
	/// The stack height of an instruction comes from the instruction that jumps to it or falls
	/// through to it, never from its position in the method. ECMA-335's backward branch constraints
	/// (III.1.7.5), which made a single pass over the instructions in order possible, aren't
	/// enforced by .NET or .NET Framework (Mono does enforce them) and were deleted from the spec
	/// (see <c>Ecma-335-Augments.md</c> in dotnet/runtime). Obfuscated methods often don't follow them.
	///
	/// Code that can't be reached is ignored, like the CLR does: it can't raise the max stack
	/// value and it can't cause an error. All exception handlers and filters are followed.
	/// </remarks>
	public struct MaxStackCalculator {
		// The arrays are reused by the next method if they're not bigger than this (number of elements)
		const int MaxCachedArrayLength = 0x10000;

		IList<Instruction> instructions;
		IList<ExceptionHandler> exceptionHandlers;
		// Same as instructions if it's a List<T>: its indexer is called without an interface call
		List<Instruction>? instructionsList;
		int instructionCount;
		// Indexed by instruction index: 0 if the instruction hasn't been seen yet, else the stack
		// height before the instruction is executed + 1
		int[]? stackHeights;
		// Indexes of instructions with a known stack height that haven't been followed yet
		int[]? pending;
		int pendingCount;
		// Hash table (open addressing) that is used to get the index of an instruction: 0 if the
		// element is free, else an instruction index + 1. Only the first indexesMask + 1 elements
		// are used. It's only initialized if a branch target isn't found using Instruction.Offset.
		int[]? indexes;
		int indexesMask;
		bool useIndexes;
		bool hasError;
		int currentMaxStack;

		/// <summary>
		/// Gets max stack value
		/// </summary>
		/// <param name="instructions">All instructions</param>
		/// <param name="exceptionHandlers">All exception handlers</param>
		/// <returns>Max stack value</returns>
		public static uint GetMaxStack(IList<Instruction> instructions, IList<ExceptionHandler> exceptionHandlers) {
			GetMaxStack(instructions, exceptionHandlers, out uint maxStack);
			return maxStack;
		}

		/// <summary>
		/// Gets max stack value
		/// </summary>
		/// <param name="instructions">All instructions</param>
		/// <param name="exceptionHandlers">All exception handlers</param>
		/// <param name="maxStack">Updated with max stack value</param>
		/// <returns><c>true</c> if no errors were detected, <c>false</c> otherwise</returns>
		public static bool GetMaxStack(IList<Instruction> instructions, IList<ExceptionHandler> exceptionHandlers, out uint maxStack) {
			var calculator = Create();
			calculator.Reset(instructions, exceptionHandlers);
			return calculator.Calculate(out maxStack);
		}

		internal static MaxStackCalculator Create() => default;

		internal void Reset(IList<Instruction> instructions, IList<ExceptionHandler> exceptionHandlers) {
			this.instructions = instructions;
			this.exceptionHandlers = exceptionHandlers;
			instructionsList = instructions as List<Instruction>;
		}

		internal bool Calculate(out uint maxStack) => Calculate(out maxStack, null);

		// reachable: updated with all instructions that can be reached from the start of the method, a handler or a filter
		internal bool Calculate(out uint maxStack, HashSet<Instruction>? reachable) {
			int count = instructions.Count;
			instructionCount = count;
			pendingCount = 0;
			useIndexes = false;
			hasError = false;
			currentMaxStack = 0;
			if (count == 0) {
				maxStack = 0;
				return true;
			}

			var stackHeights = this.stackHeights;
			if (stackHeights is null || stackHeights.Length < count)
				this.stackHeights = stackHeights = new int[GetNewLength(stackHeights, count)];
			else
				Array.Clear(stackHeights, 0, count);

			// Code that the CLR executes: the first instruction and all handlers and filters.
			// The CLR passes the exception to catch handlers and filters.
			AddTarget(0, 0);
			var exceptionHandlers = this.exceptionHandlers;
			int handlerCount = exceptionHandlers.Count;
			for (int i = 0; i < handlerCount; i++) {
				var eh = exceptionHandlers[i];
				if (eh is null)
					continue;
				Instruction? instr;
				int index;
				if ((instr = eh.FilterStart) is not null && (index = GetIndex(instr, 0, 0)) >= 0)
					AddTarget(index, 1);
				if ((instr = eh.HandlerStart) is not null && (index = GetIndex(instr, 0, 0)) >= 0)
					AddTarget(index, eh.IsCatch || eh.IsFilter ? 1 : 0);
			}
			Follow();

			// A try block can only be entered with an empty stack
			for (int i = 0; i < handlerCount; i++) {
				var instr = exceptionHandlers[i]?.TryStart;
				int index;
				if (instr is not null && (index = GetIndex(instr, 0, 0)) >= 0 && stackHeights[index] > 1)
					hasError = true;
			}

			if (reachable is not null) {
				for (int i = 0; i < count; i++) {
					if (stackHeights[i] != 0 && instructions[i] is { } instr)
						reachable.Add(instr);
				}
			}

			if (stackHeights.Length > MaxCachedArrayLength)
				this.stackHeights = null;
			if (pending!.Length > MaxCachedArrayLength)
				pending = null;
			if (indexes is not null && indexes.Length > MaxCachedArrayLength)
				indexes = null;

			maxStack = (uint)currentMaxStack;
			return !hasError;
		}

		// The array grows so that methods that each have a few more instructions than the last one
		// don't all need a new array, but not if it won't be kept anyway
		static int GetNewLength(int[]? array, int minLength) {
			if (minLength >= MaxCachedArrayLength)
				return minLength;
			return Math.Min(MaxCachedArrayLength, Math.Max(minLength, array is null ? 64 : array.Length * 2));
		}

		/// <summary>
		/// Follows the code from every pending instruction until it reaches an instruction that has
		/// already been seen or code that doesn't continue (eg. <c>ret</c>)
		/// </summary>
		void Follow() {
			var stackHeights = this.stackHeights!;
			var list = instructionsList;
			var instructions = this.instructions;
			int count = instructionCount;
			int maxStack = currentMaxStack;
			bool error = false;
			while (pendingCount > 0) {
				int index = pending![--pendingCount];
				int stack = stackHeights[index] - 1;
				for (; ; ) {
					// The instruction that is executed after this one, or -1 if there's none or it's unknown
					int next = index + 1;
					var instr = list is not null ? list[index] : instructions[index];
					// An instruction without an opcode isn't written (an error), so it's like it isn't there
					if (instr is not null && instr.OpCode is OpCode opCode) {
						var code = opCode.Code;
						if (code == Code.Jmp) {
							if (stack != 0)
								error = true;
						}
						else {
							instr.CalculateStackUsage(out int pushes, out int pops);
							if (pops == -1)
								stack = 0;
							else {
								stack -= pops;
								if (stack < 0) {
									error = true;
									stack = 0;
								}
								stack += pushes;
								if (stack > maxStack)
									maxStack = stack;
							}
						}

						switch (opCode.FlowControl) {
						case FlowControl.Branch:
							if (instr.Operand is Instruction target)
								next = GetIndex(target, index, instr.Offset);
							else {
								error = true;
								next = -1;
							}
							break;

						case FlowControl.Cond_Branch:
							if (opCode.OperandType == OperandType.InlineSwitch) {
								if (instr.Operand is IList<Instruction?> targets) {
									Instruction? lastTarget = null;
									for (int i = 0; i < targets.Count; i++) {
										// Don't look up the same target again, eg. the default case can be used many times
										var switchTarget = targets[i];
										if (switchTarget == lastTarget && switchTarget is not null)
											continue;
										lastTarget = switchTarget;
										if (switchTarget is null || !AddTarget(GetIndex(switchTarget, index, instr.Offset), stack))
											error = true;
									}
								}
							}
							else if (instr.Operand is not Instruction condTarget || !AddTarget(GetIndex(condTarget, index, instr.Offset), stack))
								error = true;
							break;

						case FlowControl.Call:
							if (code == Code.Jmp)
								next = -1;
							break;

						case FlowControl.Return:
						case FlowControl.Throw:
							next = -1;
							break;
						}
					}

					// Also true if it was the last instruction
					if (unchecked((uint)next) >= (uint)count)
						break;
					int height = stackHeights[next];
					if (height != 0) {
						// It has been followed already or it's pending
						if (height != stack + 1)
							error = true;
						break;
					}
					stackHeights[next] = stack + 1;
					index = next;
				}
			}
			currentMaxStack = maxStack;
			if (error)
				hasError = true;
		}

		/// <summary>
		/// Sets the stack height of an instruction and follows it later, unless it has been seen already
		/// </summary>
		/// <param name="index">Instruction index or -1 if it's not one of the method's instructions.
		/// That's not an error here, the writer reports it when it writes the operand.</param>
		/// <param name="stack">Stack height before the instruction is executed</param>
		/// <returns><c>false</c> if it has been seen with another stack height</returns>
		bool AddTarget(int index, int stack) {
			if (index < 0)
				return true;
			var stackHeights = this.stackHeights!;
			int height = stackHeights[index];
			if (height != 0)
				return height == stack + 1;
			stackHeights[index] = stack + 1;
			// Needed by catch handlers and filters. Follow() has already counted its own values.
			if (stack > currentMaxStack)
				currentMaxStack = stack;

			var pending = this.pending;
			if (pending is null)
				this.pending = pending = new int[16];
			else if (pendingCount == pending.Length) {
				Array.Resize(ref pending, pending.Length * 2);
				this.pending = pending;
			}
			pending[pendingCount++] = index;
			return true;
		}

		/// <summary>
		/// Gets the index of an instruction
		/// </summary>
		/// <param name="instr">Instruction</param>
		/// <param name="nearIndex">Index of an instruction that is probably close to it</param>
		/// <param name="nearOffset">Offset of the instruction at <paramref name="nearIndex"/></param>
		/// <returns>The index or -1 if it's not one of the method's instructions</returns>
		int GetIndex(Instruction instr, int nearIndex, uint nearOffset) {
			var list = instructionsList;
			var instructions = this.instructions;
			if (!useIndexes) {
				// If the instructions were read from a file and haven't been changed much, they're
				// sorted by offset: use a binary search. Every instruction is at least one byte, so
				// it can't be further away from the other instruction than the difference of the
				// offsets. The result is verified, so wrong offsets only cost time.
				uint offset = instr.Offset;
				int lo, hi;
				if (offset >= nearOffset) {
					lo = nearIndex;
					hi = (int)Math.Min((uint)instructionCount - 1, (ulong)(uint)nearIndex + (offset - nearOffset));
				}
				else {
					lo = (int)Math.Max(0, (long)nearIndex - (nearOffset - offset));
					hi = nearIndex - 1;
				}
				while (lo <= hi) {
					int mid = (int)(((uint)lo + (uint)hi) >> 1);
					var other = list is not null ? list[mid] : instructions[mid];
					if (other == instr)
						return mid;
					if (other is null)
						break;
					if (other.Offset < offset)
						lo = mid + 1;
					else
						hi = mid - 1;
				}
				InitializeIndexes();
			}

			var indexes = this.indexes!;
			int mask = indexesMask;
			int slot = GetHash(instr) & mask;
			int value;
			while ((value = indexes[slot]) != 0) {
				if ((list is not null ? list[value - 1] : instructions[value - 1]) == instr)
					return value - 1;
				slot = (slot + 1) & mask;
			}
			return -1;
		}

		// The hash codes of the runtimes don't use all 32 bits
		static int GetHash(Instruction instr) => unchecked((int)(((uint)RuntimeHelpers.GetHashCode(instr) * 0x9E3779B1) >> 3));

		void InitializeIndexes() {
			useIndexes = true;
			int count = instructionCount;
			// At most half of the elements are used
			int size = 16;
			while ((uint)size < (uint)count * 2UL)
				size <<= 1;
			var indexes = this.indexes;
			if (indexes is null || indexes.Length < size)
				this.indexes = indexes = new int[size];
			else
				Array.Clear(indexes, 0, size);
			int mask = size - 1;
			indexesMask = mask;

			var list = instructionsList;
			var instructions = this.instructions;
			for (int i = 0; i < count; i++) {
				var instr = list is not null ? list[i] : instructions[i];
				if (instr is null)
					continue;
				int slot = GetHash(instr) & mask;
				int value;
				while ((value = indexes[slot]) != 0) {
					// If the instruction is in the list more than once, the last one is used
					if ((list is not null ? list[value - 1] : instructions[value - 1]) == instr)
						break;
					slot = (slot + 1) & mask;
				}
				indexes[slot] = i + 1;
			}
		}
	}
}
