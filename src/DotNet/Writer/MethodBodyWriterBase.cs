// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.DotNet.Emit;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Base class of all CIL method body writers
	/// </summary>
	public abstract class MethodBodyWriterBase {
		/// <summary/>
		protected IList<Instruction> instructions = null!;
		/// <summary/>
		protected IList<ExceptionHandler> exceptionHandlers = null!;
		// The arrays and dictionaries are reused by the next method if they're not bigger than this (number of elements)
		const int MaxCachedOffsetsCount = 0x10000;

		// The new offset of every instruction, there are two ways to find it:
		// - offsetsByIndex (useOffsetsByIndex is true): the instructions are sorted by Instruction.Offset
		//   (strictly increasing, no null instructions), which is the case if they were read from a file
		//   and no instruction was added. A binary search finds the index of an instruction, and since
		//   no two instructions have the same offset, it's the only index it can be at.
		// - offsets (useOffsetsByIndex is false): all other methods. Its identity hash codes are slow
		//   (the first one of every instruction is created by the runtime) and Clear() clears the
		//   whole table, even if it was a huge method that needed it.
		Dictionary<Instruction, uint>? offsets;
		uint[]? offsetsByIndex;
		int offsetsByIndexCount;
		bool useOffsetsByIndex;
		uint firstInstructionOffset;
		int errors;
		MaxStackCalculator maxStackCalculator = MaxStackCalculator.Create();
		// Only created if an instruction has no operand
		HashSet<Instruction>? reachableInstructions;
		bool hasWarnedAboutOperand;

		/// <summary>
		/// <c>true</c> if there was at least one error
		/// </summary>
		public bool ErrorDetected => errors > 0;

		internal MethodBodyWriterBase() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="instructions">All instructions</param>
		/// <param name="exceptionHandlers">All exception handlers</param>
		protected MethodBodyWriterBase(IList<Instruction> instructions, IList<ExceptionHandler> exceptionHandlers) {
			this.instructions = instructions;
			this.exceptionHandlers = exceptionHandlers;
		}

		internal void Reset(IList<Instruction> instructions, IList<ExceptionHandler> exceptionHandlers) {
			this.instructions = instructions;
			this.exceptionHandlers = exceptionHandlers;
			ResetOffsets();
			firstInstructionOffset = 0;
			errors = 0;
			reachableInstructions = null;
			hasWarnedAboutOperand = false;
		}

		/// <summary>
		/// Called when an error is detected (eg. a null pointer). The error can be
		/// ignored but the method won't be valid.
		/// </summary>
		/// <param name="message">Error message</param>
		protected void Error(string message) {
			errors++;
			ErrorImpl(message);
		}

		/// <summary>
		/// Called when an error is detected (eg. a null pointer). The error can be
		/// ignored but the method won't be valid.
		/// </summary>
		/// <param name="message">Error message</param>
		protected virtual void ErrorImpl(string message) {
		}

		private protected virtual void Warning(string message) {
		}

		// One warning per method is enough, there can be many such instructions
		void WarnAboutUnreachableOperand() {
			if (hasWarnedAboutOperand)
				return;
			hasWarnedAboutOperand = true;
			Warning("An instruction that can't be reached has no operand or an invalid operand (null)");
		}

		/// <summary>
		/// Checks if an instruction has no operand and can't be reached, and logs a warning if so. Obfuscators add code
		/// that is never executed and has invalid tokens, indexes of locals, etc. The reader sets such an operand
		/// to <c>null</c>. The runtimes don't compile the code, so any value can be written.
		/// </summary>
		/// <param name="instr">Instruction</param>
		private protected bool IsUnreachableAndHasNoOperand(Instruction instr) {
			if (instr.Operand is not null || CanBeReached(instr))
				return false;
			WarnAboutUnreachableOperand();
			return true;
		}

		bool CanBeReached(Instruction instr) {
			if (reachableInstructions is null) {
				reachableInstructions = [];
				maxStackCalculator.Reset(instructions, exceptionHandlers);
				maxStackCalculator.Calculate(out _, reachableInstructions);
			}
			return reachableInstructions.Contains(instr);
		}

		/// <summary>
		/// Gets max stack value
		/// </summary>
		protected uint GetMaxStack() {
			if (instructions.Count == 0)
				return 0;
			maxStackCalculator.Reset(instructions, exceptionHandlers);
			if (!maxStackCalculator.Calculate(out uint maxStack)) {
				Error("Error calculating max stack value. If the method's obfuscated, set CilBody.KeepOldMaxStack or MetadataOptions.Flags (KeepOldMaxStack, global option) to ignore this error. Otherwise fix your generated CIL code so it conforms to the ECMA standard.");
				maxStack += 8;
			}
			return maxStack;
		}

		/// <summary>
		/// Gets the offset of an instruction
		/// </summary>
		/// <param name="instr">The instruction</param>
		/// <returns>The offset or <c>0</c> if <paramref name="instr"/> is <c>null</c> or not
		/// present in the list of all instructions.</returns>
		protected uint GetOffset(Instruction? instr) {
			if (instr is null) {
				Error("Instruction is null");
				return 0;
			}
			if (useOffsetsByIndex) {
				int index = GetIndexByOffset(instr);
				if (index >= 0)
					return offsetsByIndex![index];
			}
			else if (offsets is not null && offsets.TryGetValue(instr, out uint offset))
				return offset;
			Error("Found some other method's instruction or a removed instruction. You probably removed an instruction that is the target of a branch instruction or an instruction that's the first/last instruction in an exception handler.");
			return 0;
		}

		/// <summary>
		/// Initializes instruction offsets and returns the total code size
		/// </summary>
		/// <returns>Size of code</returns>
		protected uint InitializeInstructionOffsets() {
			ResetOffsets();
			uint offset = 0;
			var instructions = this.instructions;
			var list = instructions as List<Instruction>;
			int count = instructions.Count;
			var offsetsByIndex = this.offsetsByIndex;
			if (offsetsByIndex is null || offsetsByIndex.Length < count)
				this.offsetsByIndex = offsetsByIndex = new uint[count];

			int i = 0;
			long prevOffset = -1;
			for (; i < count; i++) {
				var instr = list is not null ? list[i] : instructions[i];
				if (instr is null || instr.Offset <= prevOffset)
					break;
				prevOffset = instr.Offset;
				offsetsByIndex[i] = offset;
				offset += GetSizeOfInstruction(instr);
			}
			if (i == count) {
				offsetsByIndexCount = count;
				useOffsetsByIndex = true;
				return offset;
			}

			// Not sorted by Instruction.Offset
			var offsets = this.offsets ??= [];
			for (int j = 0; j < i; j++)
				offsets[(list is not null ? list[j] : instructions[j])] = offsetsByIndex[j];
			if (offsetsByIndex.Length > MaxCachedOffsetsCount)
				this.offsetsByIndex = null;
			// Count is read again, like the code did before: GetSizeOfInstruction() is virtual
			for (; i < instructions.Count; i++) {
				var instr = instructions[i];
				if (instr is null)
					continue;
				offsets[instr] = offset;
				offset += GetSizeOfInstruction(instr);
			}
			return offset;
		}

		void ResetOffsets() {
			useOffsetsByIndex = false;
			offsetsByIndexCount = 0;
			if (offsetsByIndex is not null && offsetsByIndex.Length > MaxCachedOffsetsCount)
				offsetsByIndex = null;
			var offsets = this.offsets;
			if (offsets is not null && offsets.Count != 0) {
				// Clear() clears the whole table: every method after a huge method would pay for it
				if (offsets.Count > MaxCachedOffsetsCount)
					this.offsets = null;
				else
					offsets.Clear();
			}
		}

		/// <summary>
		/// Gets the index of an instruction. Only called if the instructions are sorted by
		/// <see cref="Instruction.Offset"/> (strictly increasing).
		/// </summary>
		/// <param name="instr">Instruction</param>
		/// <returns>The index or -1 if it's not one of the method's instructions</returns>
		int GetIndexByOffset(Instruction instr) {
			var instructions = this.instructions;
			var list = instructions as List<Instruction>;
			uint offset = instr.Offset;
			int lo = 0;
			// The list isn't changed by the writer, but don't read outside of it if someone else did
			int hi = Math.Min(offsetsByIndexCount, list is not null ? list.Count : instructions.Count) - 1;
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
			return -1;
		}

		/// <summary>
		/// Gets the size of an instruction
		/// </summary>
		/// <param name="instr">The instruction</param>
		/// <returns>Size of the instruction in bytes</returns>
		protected virtual uint GetSizeOfInstruction(Instruction instr) => (uint)instr.GetSize();

		/// <summary>
		/// Writes all instructions to <paramref name="writer"/> at its current offset
		/// </summary>
		/// <param name="writer">The instruction writer</param>
		/// <returns>Number of bytes written</returns>
		protected uint WriteInstructions(ref ArrayWriter writer) {
			firstInstructionOffset = (uint)writer.Position;
			var instructions = this.instructions;
			for (int i = 0; i < instructions.Count; i++) {
				var instr = instructions[i];
				if (instr is null)
					continue;
				// Its size is 0, see Instruction.GetSize()
				if (instr.OpCode is null) {
					Error("Instruction has no opcode");
					continue;
				}
				WriteInstruction(ref writer, instr);
			}
			return ToInstructionOffset(ref writer);
		}

		/// <summary>
		/// Gets the current offset in the instruction stream. This offset is relative to
		/// the first written instruction.
		/// </summary>
		/// <param name="writer">The instruction writer</param>
		/// <returns>Current offset, relative to the first written instruction</returns>
		protected uint ToInstructionOffset(ref ArrayWriter writer) => (uint)writer.Position - firstInstructionOffset;

		/// <summary>
		/// Writes an instruction
		/// </summary>
		/// <param name="writer">The instruction writer</param>
		/// <param name="instr">The instruction</param>
		protected virtual void WriteInstruction(ref ArrayWriter writer, Instruction instr) {
			WriteOpCode(ref writer, instr);
			WriteOperand(ref writer, instr);
		}

		/// <summary>
		/// Writes an instruction's opcode
		/// </summary>
		/// <param name="writer">The instruction writer</param>
		/// <param name="instr">The instruction</param>
		protected void WriteOpCode(ref ArrayWriter writer, Instruction instr) {
			var code = instr.OpCode.Code;
			var hi = (ushort)code >> 8;
			if ((ushort)code <= 0xFF)
				writer.WriteByte(unchecked((byte)code));
			else if (hi is 0xFE or >= 0xF0 and <= 0xFB) {
				writer.WriteByte(unchecked((byte)((ushort)code >> 8)));
				writer.WriteByte(unchecked((byte)code));
			}
			else {
				Error("Unknown instruction");
				// It's a two-byte opcode, the instructions after it must be at their offsets
				writer.WriteByte((byte)Code.Nop);
				writer.WriteByte((byte)Code.Nop);
			}
		}

		/// <summary>
		/// Writes an instruction's operand
		/// </summary>
		/// <param name="writer">The instruction writer</param>
		/// <param name="instr">The instruction</param>
		protected void WriteOperand(ref ArrayWriter writer, Instruction instr) {
			switch (instr.OpCode.OperandType) {
			case OperandType.InlineBrTarget: WriteInlineBrTarget(ref writer, instr); break;
			case OperandType.InlineField: WriteInlineField(ref writer, instr); break;
			case OperandType.InlineI: WriteInlineI(ref writer, instr); break;
			case OperandType.InlineI8: WriteInlineI8(ref writer, instr); break;
			case OperandType.InlineMethod: WriteInlineMethod(ref writer, instr); break;
			case OperandType.InlineNone: WriteInlineNone(ref writer, instr); break;
			case OperandType.InlinePhi: WriteInlinePhi(ref writer, instr); break;
			case OperandType.InlineR: WriteInlineR(ref writer, instr); break;
			case OperandType.InlineSig: WriteInlineSig(ref writer, instr); break;
			case OperandType.InlineString: WriteInlineString(ref writer, instr); break;
			case OperandType.InlineSwitch: WriteInlineSwitch(ref writer, instr); break;
			case OperandType.InlineTok: WriteInlineTok(ref writer, instr); break;
			case OperandType.InlineType: WriteInlineType(ref writer, instr); break;
			case OperandType.InlineVar: WriteInlineVar(ref writer, instr); break;
			case OperandType.ShortInlineBrTarget: WriteShortInlineBrTarget(ref writer, instr); break;
			case OperandType.ShortInlineI: WriteShortInlineI(ref writer, instr); break;
			case OperandType.ShortInlineR: WriteShortInlineR(ref writer, instr); break;
			case OperandType.ShortInlineVar: WriteShortInlineVar(ref writer, instr); break;

			default:
				Error("Unknown operand type");
				break;
			}
		}

		/// <summary>
		/// Writes an <see cref="OperandType.InlineBrTarget"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected virtual void WriteInlineBrTarget(ref ArrayWriter writer, Instruction instr) {
			if (IsUnreachableAndHasNoOperand(instr)) {
				WriteBranchToItself(ref writer, instr);
				return;
			}
			uint displ = unchecked(GetOffset(instr.Operand as Instruction) - (ToInstructionOffset(ref writer) + 4));
			writer.WriteUInt32(displ);
		}

		// The runtimes check the target of all branches, also those that can't be reached: it must be an instruction
		static void WriteBranchToItself(ref ArrayWriter writer, Instruction instr) => writer.WriteInt32(-instr.GetSize());

		/// <summary>
		/// Writes an <see cref="OperandType.InlineField"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected abstract void WriteInlineField(ref ArrayWriter writer, Instruction instr);

		/// <summary>
		/// Writes an <see cref="OperandType.InlineI"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected virtual void WriteInlineI(ref ArrayWriter writer, Instruction instr) {
			if (instr.Operand is int i4)
				writer.WriteInt32(i4);
			else {
				Error("Operand is not an Int32");
				writer.WriteInt32(0);
			}
		}

		/// <summary>
		/// Writes an <see cref="OperandType.InlineI8"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected virtual void WriteInlineI8(ref ArrayWriter writer, Instruction instr) {
			if (instr.Operand is long i8)
				writer.WriteInt64(i8);
			else {
				Error("Operand is not an Int64");
				writer.WriteInt64(0);
			}
		}

		/// <summary>
		/// Writes an <see cref="OperandType.InlineMethod"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected abstract void WriteInlineMethod(ref ArrayWriter writer, Instruction instr);

		/// <summary>
		/// Writes an <see cref="OperandType.InlineNone"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected virtual void WriteInlineNone(ref ArrayWriter writer, Instruction instr) {
		}

		/// <summary>
		/// Writes an <see cref="OperandType.InlinePhi"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected virtual void WriteInlinePhi(ref ArrayWriter writer, Instruction instr) {
		}

		/// <summary>
		/// Writes an <see cref="OperandType.InlineR"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected virtual void WriteInlineR(ref ArrayWriter writer, Instruction instr) {
			if (instr.Operand is double r8)
				writer.WriteDouble(r8);
			else {
				Error("Operand is not a Double");
				writer.WriteDouble(0);
			}
		}

		/// <summary>
		/// Writes an <see cref="OperandType.InlineSig"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected abstract void WriteInlineSig(ref ArrayWriter writer, Instruction instr);

		/// <summary>
		/// Writes an <see cref="OperandType.InlineString"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected abstract void WriteInlineString(ref ArrayWriter writer, Instruction instr);

		/// <summary>
		/// Writes an <see cref="OperandType.InlineSwitch"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected virtual void WriteInlineSwitch(ref ArrayWriter writer, Instruction instr) {
			if (instr.Operand is not IList<Instruction?> targets) {
				if (!IsUnreachableAndHasNoOperand(instr))
					Error("switch operand is not a list of instructions");
				writer.WriteInt32(0);
			}
			else {
				uint offsetAfter = ToInstructionOffset(ref writer) + 4 + (uint)targets.Count * 4;
				writer.WriteInt32(targets.Count);
				for (int i = 0; i < targets.Count; i++) {
					var target = targets[i];
					if (target is null && !CanBeReached(instr)) {
						WarnAboutUnreachableOperand();
						WriteBranchToItself(ref writer, instr);
					}
					else
						writer.WriteUInt32(unchecked(GetOffset(target) - offsetAfter));
				}
			}
		}

		/// <summary>
		/// Writes an <see cref="OperandType.InlineTok"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected abstract void WriteInlineTok(ref ArrayWriter writer, Instruction instr);

		/// <summary>
		/// Writes an <see cref="OperandType.InlineType"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected abstract void WriteInlineType(ref ArrayWriter writer, Instruction instr);

		/// <summary>
		/// Writes an <see cref="OperandType.InlineVar"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected virtual void WriteInlineVar(ref ArrayWriter writer, Instruction instr) {
			if (instr.Operand is not IVariable variable) {
				if (!IsUnreachableAndHasNoOperand(instr))
					Error("Operand is not a local/arg");
				writer.WriteUInt16(0);
			}
			else {
				int index = variable.Index;
				if (index is >= ushort.MinValue and <= ushort.MaxValue)
					writer.WriteUInt16((ushort)index);
				else {
					Error("Local/arg index doesn't fit in a UInt16");
					writer.WriteUInt16(0);
				}
			}
		}

		/// <summary>
		/// Writes a <see cref="OperandType.ShortInlineBrTarget"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected virtual void WriteShortInlineBrTarget(ref ArrayWriter writer, Instruction instr) {
			if (IsUnreachableAndHasNoOperand(instr)) {
				writer.WriteSByte((sbyte)-instr.GetSize());
				return;
			}
			int displ = unchecked((int)(GetOffset(instr.Operand as Instruction) - (ToInstructionOffset(ref writer) + 1)));
			if (displ is >= sbyte.MinValue and <= sbyte.MaxValue)
				writer.WriteSByte((sbyte)displ);
			else {
				Error("Target instruction is too far away for a short branch. Use the long branch or call CilBody.SimplifyBranches() and CilBody.OptimizeBranches()");
				writer.WriteByte(0);
			}
		}

		/// <summary>
		/// Writes a <see cref="OperandType.ShortInlineI"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected virtual void WriteShortInlineI(ref ArrayWriter writer, Instruction instr) {
			if (instr.Operand is sbyte i1)
				writer.WriteSByte(i1);
			else if (instr.Operand is byte u1)
				writer.WriteByte(u1);
			else {
				Error("Operand is not a Byte or a SByte");
				writer.WriteByte(0);
			}
		}

		/// <summary>
		/// Writes a <see cref="OperandType.ShortInlineR"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected virtual void WriteShortInlineR(ref ArrayWriter writer, Instruction instr) {
			if (instr.Operand is float r4)
				writer.WriteSingle(r4);
			else {
				Error("Operand is not a Single");
				writer.WriteSingle(0);
			}
		}

		/// <summary>
		/// Writes a <see cref="OperandType.ShortInlineVar"/> operand
		/// </summary>
		/// <param name="writer">Instruction writer</param>
		/// <param name="instr">Instruction</param>
		protected virtual void WriteShortInlineVar(ref ArrayWriter writer, Instruction instr) {
			if (instr.Operand is not IVariable variable) {
				if (!IsUnreachableAndHasNoOperand(instr))
					Error("Operand is not a local/arg");
				writer.WriteByte(0);
			}
			else {
				int index = variable.Index;
				if (index is >= byte.MinValue and <= byte.MaxValue)
					writer.WriteByte((byte)index);
				else {
					Error("Local/arg index doesn't fit in a Byte. Use the longer ldloc/ldarg/stloc/starg instruction.");
					writer.WriteByte(0);
				}
			}
		}
	}
}
