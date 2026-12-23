// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using dnlib.DotNet.Pdb;
using dnlib.PE;

namespace dnlib.DotNet.Emit {
	/// <summary>
	/// Method body base class
	/// </summary>
	public abstract class MethodBody {
	}

	/// <summary>
	/// A native method body
	/// </summary>
	public sealed class NativeMethodBody : MethodBody {
		/// <summary>
		/// Gets/sets the RVA of the native method body
		/// </summary>
		public RVA RVA { get; set; }

		/// <summary>
		/// Default constructor
		/// </summary>
		public NativeMethodBody() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="rva">RVA of method body</param>
		public NativeMethodBody(RVA rva) => RVA = rva;
	}

	/// <summary>
	/// CIL (managed code) body
	/// </summary>
	public sealed class CilBody : MethodBody {

		/// <summary>
		/// Size of a small header
		/// </summary>
		public const byte SMALL_HEADER_SIZE = 1;

		/// <summary>
		/// Gets/sets a flag indicating whether the original max stack value should be used.
		/// </summary>
		public bool KeepOldMaxStack { get; set; }

		/// <summary>
		/// Gets/sets the init locals flag. This is only valid if the method has any locals.
		/// </summary>
		public bool InitLocals { get; set; }

		/// <summary>
		/// Gets/sets the size in bytes of the method body header. The instructions immediately follow
		/// the header.
		/// </summary>
		public byte HeaderSize { get; set; }

		/// <summary>
		/// <c>true</c> if it was a small body header (<see cref="HeaderSize"/> is <c>1</c>)
		/// </summary>
		public bool IsSmallHeader => HeaderSize == SMALL_HEADER_SIZE;

		/// <summary>
		/// <c>true</c> if it was a big body header
		/// </summary>
		public bool IsBigHeader => HeaderSize != SMALL_HEADER_SIZE;

		/// <summary>
		/// Gets/sets max stack value from the fat method header.
		/// </summary>
		public ushort MaxStack { get; set; }

		/// <summary>
		/// Gets/sets the locals metadata token
		/// </summary>
		public uint LocalVarSigTok { get; set; }

		/// <summary>
		/// <c>true</c> if <see cref="Instructions"/> is not empty
		/// </summary>
		public bool HasInstructions => Instructions.Count > 0;

		/// <summary>
		/// Gets the instructions
		/// </summary>
		public IList<Instruction> Instructions { get; }

		/// <summary>
		/// <c>true</c> if <see cref="ExceptionHandlers"/> is not empty
		/// </summary>
		public bool HasExceptionHandlers => ExceptionHandlers.Count > 0;

		/// <summary>
		/// Gets the exception handlers
		/// </summary>
		public IList<ExceptionHandler> ExceptionHandlers { get; }

		/// <summary>
		/// <c>true</c> if <see cref="Variables"/> is not empty
		/// </summary>
		public bool HasVariables => Variables.Count > 0;

		/// <summary>
		/// Gets the locals
		/// </summary>
		public LocalList Variables { get; }

		/// <summary>
		/// Gets/sets the PDB method. This is <c>null</c> if no PDB has been loaded or if there's
		/// no PDB info for this method.
		/// </summary>
		public PdbMethod? PdbMethod { get; set; }

		/// <summary>
		/// <c>true</c> if <see cref="PdbMethod"/> is not <c>null</c>
		/// </summary>
		[MemberNotNullWhen(true, nameof(PdbMethod))]
		public bool HasPdbMethod => PdbMethod is not null;

		// The sequence points of the instructions. An Instruction doesn't have a reference to its
		// sequence point (most instructions have none, and it's 8 bytes in every instruction).
		//
		// If the array has at most SmallSequencePointCount elements, the first sequencePointCount
		// elements are used and a linear search finds an instruction. Else it's a hash table (open
		// addressing, the length is a power of two, at most 3/4 of it is used) and the hash code
		// is Instruction.SequencePointId. An element that has been added is never removed, its
		// sequence point is set to null: it's dropped when the array is resized.
		struct SequencePointEntry {
			public Instruction? Instruction;
			public SequencePoint? SequencePoint;
		}
		const int SmallSequencePointCount = 8;
		SequencePointEntry[]? sequencePointEntries;
		int sequencePointCount;

		/// <summary>
		/// Gets the PDB sequence point of an instruction
		/// </summary>
		/// <param name="instr">An instruction, it doesn't have to be in <see cref="Instructions"/></param>
		/// <returns>The sequence point or <c>null</c> if <paramref name="instr"/> is <c>null</c> or has
		/// no sequence point in this method body</returns>
		[MethodImpl((MethodImplOptions)256)] // AggressiveInlining
		public SequencePoint? GetSequencePoint(Instruction? instr) {
			// Most instructions: no table is read. Only this check is inlined into the caller's loop.
			if (instr is null || instr.SequencePointId == 0)
				return null;
			return FindSequencePoint(instr);
		}

		SequencePoint? FindSequencePoint(Instruction instr) {
			var entries = sequencePointEntries;
			if (entries is null)
				return null;
			int index = FindSequencePointEntry(entries, instr);
			return index < 0 ? null : entries[index].SequencePoint;
		}

		/// <summary>
		/// Gets the instructions in <see cref="Instructions"/> that have a PDB sequence point, in the same
		/// order, and their sequence points
		/// </summary>
		/// <returns>The instruction (<see cref="KeyValuePair{TKey, TValue}.Key"/>) and its sequence point
		/// (<see cref="KeyValuePair{TKey, TValue}.Value"/>)</returns>
		public IEnumerable<KeyValuePair<Instruction, SequencePoint>> GetSequencePoints() {
			if (sequencePointEntries is null)
				yield break;
			var instructions = Instructions;
			for (int i = 0; i < instructions.Count; i++) {
				var instr = instructions[i];
				if (GetSequencePoint(instr) is SequencePoint sequencePoint)
					yield return new KeyValuePair<Instruction, SequencePoint>(instr, sequencePoint);
			}
		}

		/// <summary>
		/// Sets or removes the PDB sequence point of an instruction. Sequence points are stored in the
		/// method body: an instruction that is moved or copied to another method body has no sequence
		/// point there until this method is called on that body.
		/// </summary>
		/// <param name="instr">An instruction, it doesn't have to be in <see cref="Instructions"/></param>
		/// <param name="sequencePoint">The sequence point or <c>null</c> to remove it</param>
		public void SetSequencePoint(Instruction instr, SequencePoint? sequencePoint) {
			if (instr is null)
				throw new ArgumentNullException(nameof(instr));
			var entries = sequencePointEntries;
			if (instr.SequencePointId != 0 && entries is not null) {
				int index = FindSequencePointEntry(entries, instr);
				if (index >= 0) {
					entries[index].SequencePoint = sequencePoint;
					return;
				}
			}
			if (sequencePoint is null)
				return;

			if (entries is null)
				sequencePointEntries = entries = new SequencePointEntry[4];
			else if (entries.Length <= SmallSequencePointCount ? sequencePointCount == entries.Length : sequencePointCount >= entries.Length / 4 * 3)
				entries = ResizeSequencePointEntries(sequencePointCount + 1);
			if (instr.SequencePointId == 0) {
				// Instructions of a method get different numbers: the hash table has no collisions
				ushort id = unchecked((ushort)(sequencePointCount + 1));
				instr.SequencePointId = id == 0 ? (ushort)1 : id;
			}
			AddSequencePointEntry(entries, instr, sequencePoint);
			sequencePointCount++;
		}

		/// <summary>
		/// Removes all sequence points
		/// </summary>
		public void ClearSequencePoints() {
			sequencePointEntries = null;
			sequencePointCount = 0;
		}

		/// <summary>
		/// Makes room for sequence points that will be added with <see cref="SetSequencePoint"/>
		/// </summary>
		/// <param name="count">Number of sequence points that will be added</param>
		internal void ReserveSequencePoints(int count) {
			if (count <= 0 || sequencePointEntries is not null)
				return;
			sequencePointEntries = new SequencePointEntry[GetSequencePointEntriesLength(count)];
		}

		static int GetSequencePointEntriesLength(int count) {
			if (count <= SmallSequencePointCount)
				return count;
			// At most 3/4 is used: there's always a free element that ends a search
			int length = SmallSequencePointCount * 2;
			while ((uint)length / 4 * 3 < (uint)count)
				length <<= 1;
			return length;
		}

		// The ids are 16 bits and a method's ids are 1, 2, 3...: they're spread over a hash table of any
		// size (a method can have more sequence points than there are ids)
		[MethodImpl((MethodImplOptions)256)] // AggressiveInlining
		static int GetSequencePointSlot(Instruction instr) => unchecked((int)(((ulong)instr.SequencePointId * 0x9E3779B97F4A7C15) >> 36));

		// Returns the index of the instruction's element or -1
		int FindSequencePointEntry(SequencePointEntry[] entries, Instruction instr) {
			if (entries.Length <= SmallSequencePointCount) {
				int count = sequencePointCount;
				for (int i = 0; i < count && i < entries.Length; i++) {
					if (entries[i].Instruction == instr)
						return i;
				}
				return -1;
			}
			int mask = entries.Length - 1;
			int index = GetSequencePointSlot(instr) & mask;
			Instruction? other;
			while ((other = entries[index].Instruction) is not null) {
				if (other == instr)
					return index;
				index = (index + 1) & mask;
			}
			return -1;
		}

		// Adds an instruction that isn't in the array, there must be room for it
		void AddSequencePointEntry(SequencePointEntry[] entries, Instruction instr, SequencePoint sequencePoint) {
			int index;
			if (entries.Length <= SmallSequencePointCount)
				index = sequencePointCount;
			else {
				int mask = entries.Length - 1;
				index = GetSequencePointSlot(instr) & mask;
				while (entries[index].Instruction is not null)
					index = (index + 1) & mask;
			}
			entries[index].Instruction = instr;
			entries[index].SequencePoint = sequencePoint;
		}

		SequencePointEntry[] ResizeSequencePointEntries(int minCount) {
			var oldEntries = sequencePointEntries!;
			int used = 0;
			for (int i = 0; i < oldEntries.Length; i++) {
				if (oldEntries[i].SequencePoint is not null)
					used++;
			}
			// Room for twice as many as there are now: adding one at a time doesn't resize every time
			var entries = new SequencePointEntry[GetSequencePointEntriesLength(Math.Max(Math.Max(used * 2, minCount - (sequencePointCount - used)), 4))];
			sequencePointEntries = entries;
			sequencePointCount = 0;
			for (int i = 0; i < oldEntries.Length; i++) {
				if (oldEntries[i].SequencePoint is SequencePoint sequencePoint) {
					AddSequencePointEntry(entries, oldEntries[i].Instruction!, sequencePoint);
					sequencePointCount++;
				}
			}
			return entries;
		}

		/// <summary>
		/// Gets the total size of the body in the PE file, including header, IL bytes, and exception handlers.
		/// This property returns 0 if the size is unknown.
		/// </summary>
		internal uint MetadataBodySize { get; set; }

		/// <summary>
		/// The module this body was read from, or <c>null</c> if it wasn't read from an RVA in a module
		/// </summary>
		internal ModuleDefMD? MetadataBodyModule { get; set; }

		/// <summary>
		/// The RVA of this body in <see cref="MetadataBodyModule"/>. It isn't always the RVA of its method: a body can be
		/// moved to another method.
		/// </summary>
		internal RVA MetadataBodyRva { get; set; }

		/// <summary>
		/// Default constructor
		/// </summary>
		public CilBody() {
			InitLocals = true;
			Instructions = [];
			ExceptionHandlers = [];
			Variables = [];
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="initLocals">Init locals flag</param>
		/// <param name="instructions">All instructions. This instance will own the list.</param>
		/// <param name="exceptionHandlers">All exception handlers. This instance will own the list.</param>
		/// <param name="locals">All locals. This instance will own the locals in the list.</param>
		public CilBody(bool initLocals, IList<Instruction> instructions, IList<ExceptionHandler> exceptionHandlers, IList<Local> locals) {
			InitLocals = initLocals;
			Instructions = instructions;
			ExceptionHandlers = exceptionHandlers;
			Variables = new LocalList(locals);
		}

		/// <summary>
		/// Shorter instructions are converted to the longer form, eg. <c>Ldc_I4_1</c> is
		/// converted to <c>Ldc_I4</c> with a <c>1</c> as the operand.
		/// </summary>
		/// <param name="parameters">All method parameters, including the hidden 'this' parameter
		/// if it's an instance method. Use <see cref="MethodDef.Parameters"/>.</param>
		/// <exception cref="System.ArgumentException">If an instruction (eg. <c>Ldloc_2</c>) uses a local or a parameter
		/// that doesn't exist</exception>
		public void SimplifyMacros(IList<Parameter> parameters) => Instructions.SimplifyMacros(Variables, parameters);

		/// <summary>
		/// Optimizes instructions by using the shorter form if possible. Eg. <c>Ldc_I4</c> <c>1</c>
		/// will be replaced with <c>Ldc_I4_1</c>.
		/// </summary>
		public void OptimizeMacros() => Instructions.OptimizeMacros();

		/// <summary>
		/// Short branch instructions are converted to the long form, eg. <c>Beq_S</c> is
		/// converted to <c>Beq</c>.
		/// </summary>
		public void SimplifyBranches() => Instructions.SimplifyBranches();

		/// <summary>
		/// Optimizes branches by using the smallest possible branch
		/// </summary>
		public void OptimizeBranches() => Instructions.OptimizeBranches();

		/// <summary>
		/// Updates each instruction's offset
		/// </summary>
		/// <returns>Total size in bytes of all instructions</returns>
		public uint UpdateInstructionOffsets() => Instructions.UpdateInstructionOffsets();
	}
}
