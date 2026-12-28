// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.ComponentModel;
using dnlib.DotNet.Pdb;

namespace dnlib.DotNet.Emit {
	/// <summary>
	/// A CIL instruction (opcode + operand)
	/// </summary>
	public sealed class Instruction {
		/// <summary>
		/// The opcode
		/// </summary>
		/// <remarks>It can be set to <c>null</c>, eg. in an instruction that is a placeholder, and is then <c>null</c>. It must have an
		/// opcode before the method body is written: a missing opcode is an error.</remarks>
		public OpCode OpCode {
			get => OpCode.FromIndex(opCodeIndex)!;
			set => opCodeIndex = value is null ? (ushort)0 : value.Index;
		}
		// An instance is 32 bytes in a 64-bit process (it was 48 bytes: an OpCode and a SequencePoint
		// reference), and a module that was read has a lot of instances. The OpCode is stored as an
		// index (see OpCode.Index, 0 is null), and the sequence point, which most instructions don't
		// have, is stored in the method body (CilBody.GetSequencePoint()).
		ushort opCodeIndex;
		// 0 if no method body has ever stored a sequence point for this instruction, else a number
		// that never changes again. It's the hash code of the instruction in CilBody's table: it's
		// a lot faster than the runtime's hash code of the object.
		internal ushort SequencePointId;

		/// <summary>
		/// The opcode operand. A branch target (<see cref="OperandType.InlineBrTarget"/>,
		/// <see cref="OperandType.ShortInlineBrTarget"/>) is an <see cref="Instruction"/> and a
		/// <see cref="OperandType.InlineSwitch"/> operand is a list of <see cref="Instruction"/>s, but the
		/// method body reader sets the target (or the list element) to <see langword="null"/> if the target
		/// offset isn't the start of an instruction (invalid metadata). Use <c>Operand as Instruction</c> and
		/// <c>Operand as IList&lt;Instruction?&gt;</c> and check the targets for <see langword="null"/>.
		/// </summary>
		public object? Operand;

		/// <summary>
		/// Offset of the instruction in the method body
		/// </summary>
		public uint Offset;

		/// <summary>
		/// Not supported: the sequence points are stored in the method body. Use
		/// <see cref="CilBody.GetSequencePoint(Instruction)"/> and <see cref="CilBody.SetSequencePoint(Instruction, SequencePoint)"/>.
		/// </summary>
		[Obsolete(SequencePointObsoleteMessage, true)]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public SequencePoint? SequencePoint {
			get => throw new NotSupportedException(SequencePointObsoleteMessage);
			set => throw new NotSupportedException(SequencePointObsoleteMessage);
		}
		internal const string SequencePointObsoleteMessage = "Sequence points are stored in the method body: use body.GetSequencePoint(instr) and body.SetSequencePoint(instr, sequencePoint) instead (CilBody methods)";

		/// <summary>
		/// Default constructor. <see cref="OpCode"/> is initialized to <see cref="OpCodes.Nop"/>.
		/// </summary>
		public Instruction() => OpCode = OpCodes.Nop;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="opCode">Opcode</param>
		public Instruction(OpCode opCode) => OpCode = opCode;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="opCode">Opcode</param>
		/// <param name="operand">The operand</param>
		public Instruction(OpCode opCode, object? operand) {
			OpCode = opCode;
			Operand = operand;
		}

		/// <summary>
		/// Creates a new instruction with no operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode) {
			if (opCode.OperandType != OperandType.InlineNone)
				throw new ArgumentException("Must be a no-operand opcode", nameof(opCode));
			return new Instruction(opCode);
		}

		/// <summary>
		/// Creates a new instruction with a <see cref="byte"/> operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="value">The value</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, byte value) {
			// unaligned. and no. (ldc.i4.s has an sbyte operand, and the CLR's form of no. has no operand)
			if (opCode.OperandType != OperandType.ShortInlineI || opCode.Code == Code.Ldc_I4_S)
				throw new ArgumentException("Opcode does not have a byte operand", nameof(opCode));
			return new Instruction(opCode, value);
		}

		/// <summary>
		/// Creates a new instruction with a <see cref="sbyte"/> operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="value">The value</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, sbyte value) {
			if (opCode.Code != Code.Ldc_I4_S)
				throw new ArgumentException("Opcode does not have a sbyte operand", nameof(opCode));
			return new Instruction(opCode, value);
		}

		/// <summary>
		/// Creates a new instruction with an <see cref="int"/> operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="value">The value</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, int value) {
			if (opCode.OperandType != OperandType.InlineI)
				throw new ArgumentException("Opcode does not have an int32 operand", nameof(opCode));
			return new Instruction(opCode, value);
		}

		/// <summary>
		/// Creates a new instruction with a <see cref="long"/> operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="value">The value</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, long value) {
			if (opCode.OperandType != OperandType.InlineI8)
				throw new ArgumentException("Opcode does not have an int64 operand", nameof(opCode));
			return new Instruction(opCode, value);
		}

		/// <summary>
		/// Creates a new instruction with a <see cref="float"/> operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="value">The value</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, float value) {
			if (opCode.OperandType != OperandType.ShortInlineR)
				throw new ArgumentException("Opcode does not have a real4 operand", nameof(opCode));
			return new Instruction(opCode, value);
		}

		/// <summary>
		/// Creates a new instruction with a <see cref="double"/> operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="value">The value</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, double value) {
			if (opCode.OperandType != OperandType.InlineR)
				throw new ArgumentException("Opcode does not have a real8 operand", nameof(opCode));
			return new Instruction(opCode, value);
		}

		/// <summary>
		/// Creates a new instruction with a string operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="s">The string</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, string s) {
			if (opCode.OperandType != OperandType.InlineString)
				throw new ArgumentException("Opcode does not have a string operand", nameof(opCode));
			return new Instruction(opCode, s);
		}

		/// <summary>
		/// Creates a new instruction with an instruction target operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="target">Target instruction</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, Instruction target) {
			if (opCode.OperandType is not OperandType.ShortInlineBrTarget and not OperandType.InlineBrTarget)
				throw new ArgumentException("Opcode does not have an instruction operand", nameof(opCode));
			return new Instruction(opCode, target);
		}

		/// <summary>
		/// Creates a new instruction with an instruction target list operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="targets">The targets</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, IList<Instruction> targets) {
			if (opCode.OperandType != OperandType.InlineSwitch)
				throw new ArgumentException("Opcode does not have a targets array operand", nameof(opCode));
			return new Instruction(opCode, targets);
		}

		/// <summary>
		/// Creates a new instruction with a type operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="type">The type</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, ITypeDefOrRef type) {
			if (opCode.OperandType is not OperandType.InlineType and not OperandType.InlineTok)
				throw new ArgumentException("Opcode does not have a type operand", nameof(opCode));
			return new Instruction(opCode, type);
		}

		/// <summary>
		/// Creates a new instruction with a type operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="type">The type</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, CorLibTypeSig type) => Create(opCode, type.TypeDefOrRef);

		/// <summary>
		/// Creates a new instruction with a method/field operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="mr">The method/field</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, MemberRef mr) {
			if (opCode.OperandType is not OperandType.InlineField and not OperandType.InlineMethod and not OperandType.InlineTok)
				throw new ArgumentException("Opcode does not have a field operand", nameof(opCode));
			return new Instruction(opCode, mr);
		}

		/// <summary>
		/// Creates a new instruction with a field operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="field">The field</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, IField field) {
			if (opCode.OperandType is not OperandType.InlineField and not OperandType.InlineTok)
				throw new ArgumentException("Opcode does not have a field operand", nameof(opCode));
			return new Instruction(opCode, field);
		}

		/// <summary>
		/// Creates a new instruction with a method operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="method">The method</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, IMethod method) {
			if (opCode.OperandType is not OperandType.InlineMethod and not OperandType.InlineTok)
				throw new ArgumentException("Opcode does not have a method operand", nameof(opCode));
			return new Instruction(opCode, method);
		}

		/// <summary>
		/// Creates a new instruction with a token operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="token">The token</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, ITokenOperand token) {
			if (opCode.OperandType != OperandType.InlineTok)
				throw new ArgumentException("Opcode does not have a token operand", nameof(opCode));
			return new Instruction(opCode, token);
		}

		/// <summary>
		/// Creates a new instruction with a method signature operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="methodSig">The method signature</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, MethodSig methodSig) {
			if (opCode.OperandType != OperandType.InlineSig)
				throw new ArgumentException("Opcode does not have a method sig operand", nameof(opCode));
			return new Instruction(opCode, methodSig);
		}

		/// <summary>
		/// Creates a new instruction with a method parameter operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="parameter">The method parameter</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, Parameter parameter) {
			if (opCode.OperandType is not OperandType.ShortInlineVar and not OperandType.InlineVar)
				throw new ArgumentException("Opcode does not have a method parameter operand", nameof(opCode));
			return new Instruction(opCode, parameter);
		}

		/// <summary>
		/// Creates a new instruction with a method local operand
		/// </summary>
		/// <param name="opCode">The opcode</param>
		/// <param name="local">The method local</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction Create(OpCode opCode, Local local) {
			if (opCode.OperandType is not OperandType.ShortInlineVar and not OperandType.InlineVar)
				throw new ArgumentException("Opcode does not have a method local operand", nameof(opCode));
			return new Instruction(opCode, local);
		}

		/// <summary>
		/// Creates a <c>ldci4</c> instruction
		/// </summary>
		/// <param name="value">Operand value</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public static Instruction CreateLdcI4(int value) {
			switch (value) {
			case -1: return OpCodes.Ldc_I4_M1.ToInstruction();
			case 0: return OpCodes.Ldc_I4_0.ToInstruction();
			case 1: return OpCodes.Ldc_I4_1.ToInstruction();
			case 2: return OpCodes.Ldc_I4_2.ToInstruction();
			case 3: return OpCodes.Ldc_I4_3.ToInstruction();
			case 4: return OpCodes.Ldc_I4_4.ToInstruction();
			case 5: return OpCodes.Ldc_I4_5.ToInstruction();
			case 6: return OpCodes.Ldc_I4_6.ToInstruction();
			case 7: return OpCodes.Ldc_I4_7.ToInstruction();
			case 8: return OpCodes.Ldc_I4_8.ToInstruction();
			}
			if (value is >= sbyte.MinValue and <= sbyte.MaxValue)
				return new Instruction(OpCodes.Ldc_I4_S, (sbyte)value);
			return new Instruction(OpCodes.Ldc_I4, value);
		}

		/// <summary>
		/// Gets the size in bytes of the instruction. It's 0 if it has no opcode (the writer doesn't write it).
		/// </summary>
		/// <returns></returns>
		public int GetSize() {
			var opCode = OpCode;
			if (opCode is null)
				return 0;
			return GetSize(opCode);
		}

		// opCode is this instruction's OpCode
		internal int GetSize(OpCode opCode) {
			return opCode.OperandType switch {
				OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineI or OperandType.InlineMethod or OperandType.InlineSig or
					OperandType.InlineString or OperandType.InlineTok or OperandType.InlineType or OperandType.ShortInlineR => opCode.Size + 4,
				OperandType.InlineI8 or OperandType.InlineR => opCode.Size + 8,
				OperandType.InlineSwitch => opCode.Size + 4 + (Operand is not IList<Instruction?> targets ? 0 : targets.Count * 4),
				OperandType.InlineVar => opCode.Size + 2,
				OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => opCode.Size + 1,
				_ => opCode.Size,
			};
		}

		/// <summary>
		/// Updates <paramref name="stack"/> with the new stack size
		/// </summary>
		/// <param name="stack">Current stack size</param>
		public void UpdateStack(ref int stack) => UpdateStack(ref stack, false);

		/// <summary>
		/// Updates <paramref name="stack"/> with the new stack size
		/// </summary>
		/// <param name="stack">Current stack size</param>
		/// <param name="methodHasReturnValue"><c>true</c> if the method has a return value,
		/// <c>false</c> otherwise</param>
		public void UpdateStack(ref int stack, bool methodHasReturnValue) {
			CalculateStackUsage(methodHasReturnValue, out int pushes, out int pops);
			if (pops == -1)
				stack = 0;
			else
				stack += pushes - pops;
		}

		/// <summary>
		/// Calculates stack usage
		/// </summary>
		/// <param name="pushes">Updated with number of stack pushes</param>
		/// <param name="pops">Updated with number of stack pops or <c>-1</c> if the stack should
		/// be cleared.</param>
		public void CalculateStackUsage(out int pushes, out int pops) => CalculateStackUsage(false, out pushes, out pops);

		/// <summary>
		/// Calculates stack usage
		/// </summary>
		/// <param name="methodHasReturnValue"><c>true</c> if method has a return value</param>
		/// <param name="pushes">Updated with number of stack pushes</param>
		/// <param name="pops">Updated with number of stack pops or <c>-1</c> if the stack should
		/// be cleared.</param>
		public void CalculateStackUsage(bool methodHasReturnValue, out int pushes, out int pops) {
			var opCode = OpCode;
			if (opCode.FlowControl == FlowControl.Call)
				CalculateStackUsageCall(opCode.Code, out pushes, out pops);
			else
				CalculateStackUsageNonCall(opCode, methodHasReturnValue, out pushes, out pops);
		}

		void CalculateStackUsageCall(Code code, out int pushes, out int pops) {
			pushes = 0;
			pops = 0;

			// It doesn't push or pop anything. The stack should be empty when JMP is executed.
			if (code == Code.Jmp)
				return;

			MethodSig? sig;
			var op = Operand;
			if (op is IMethod method)
				sig = method.MethodSig;
			else
				sig = op as MethodSig ?? (op as StandAloneSig)?.MethodSig;  // calli instruction

			// Nothing is known about the stack without a valid signature
			if (sig is null || sig.IsInvalid)
				return;
			bool implicitThis = sig.ImplicitThis;
			if (!sig.RetType.IsSystemVoid() || (code == Code.Newobj && sig.HasThis))
				pushes++;

			pops += sig.Params.Count;
			var paramsAfterSentinel = sig.ParamsAfterSentinel;
			if (paramsAfterSentinel is not null)
				pops += paramsAfterSentinel.Count;
			if (implicitThis && code != Code.Newobj)
				pops++;
			if (code == Code.Calli)
				pops++;
		}

		static void CalculateStackUsageNonCall(OpCode opCode, bool hasReturnValue, out int pushes, out int pops) {
			pushes = opCode.StackPushCount;
			pops = opCode.StackPopCount;
			if (pops == OpCode.VarPopCount)
				pops = hasReturnValue ? 1 : 0;
		}

		/// <summary>
		/// Checks whether it's one of the <c>leave</c> instructions
		/// </summary>
		public bool IsLeave() => OpCode == OpCodes.Leave || OpCode == OpCodes.Leave_S;

		/// <summary>
		/// Checks whether it's one of the <c>br</c> instructions
		/// </summary>
		public bool IsBr() => OpCode == OpCodes.Br || OpCode == OpCodes.Br_S;

		/// <summary>
		/// Checks whether it's one of the <c>brfalse</c> instructions
		/// </summary>
		public bool IsBrfalse() => OpCode == OpCodes.Brfalse || OpCode == OpCodes.Brfalse_S;

		/// <summary>
		/// Checks whether it's one of the <c>brtrue</c> instructions
		/// </summary>
		public bool IsBrtrue() => OpCode == OpCodes.Brtrue || OpCode == OpCodes.Brtrue_S;

		/// <summary>
		/// Checks whether it's one of the conditional branch instructions (bcc, brtrue, brfalse)
		/// </summary>
		public bool IsConditionalBranch() => OpCode.Code switch {
			Code.Bge or Code.Bge_S or Code.Bge_Un or Code.Bge_Un_S or Code.Blt or Code.Blt_S or Code.Blt_Un or Code.Blt_Un_S or Code.Bgt or
				Code.Bgt_S or Code.Bgt_Un or Code.Bgt_Un_S or Code.Ble or Code.Ble_S or Code.Ble_Un or Code.Ble_Un_S or Code.Brfalse or
				Code.Brfalse_S or Code.Brtrue or Code.Brtrue_S or Code.Beq or Code.Beq_S or Code.Bne_Un or Code.Bne_Un_S => true,
			_ => false,
		};

		/// <summary>
		/// Checks whether this is one of the <c>ldc.i4</c> instructions
		/// </summary>
		public bool IsLdcI4() => OpCode.Code switch {
			Code.Ldc_I4_M1 or Code.Ldc_I4_0 or Code.Ldc_I4_1 or Code.Ldc_I4_2 or Code.Ldc_I4_3 or Code.Ldc_I4_4 or Code.Ldc_I4_5 or Code.Ldc_I4_6 or
				Code.Ldc_I4_7 or Code.Ldc_I4_8 or Code.Ldc_I4_S or Code.Ldc_I4 => true,
			_ => false,
		};

		/// <summary>
		/// Returns a <c>ldc.i4</c> instruction's operand
		/// </summary>
		/// <returns>The integer value</returns>
		/// <exception cref="InvalidOperationException"><see cref="OpCode"/> isn't one of the
		/// <c>ldc.i4</c> opcodes</exception>
		public int GetLdcI4Value() =>
			OpCode.Code switch {
				Code.Ldc_I4_M1 => -1,
				Code.Ldc_I4_0 => 0,
				Code.Ldc_I4_1 => 1,
				Code.Ldc_I4_2 => 2,
				Code.Ldc_I4_3 => 3,
				Code.Ldc_I4_4 => 4,
				Code.Ldc_I4_5 => 5,
				Code.Ldc_I4_6 => 6,
				Code.Ldc_I4_7 => 7,
				Code.Ldc_I4_8 => 8,
				// The writer also writes a Byte operand: it's the same byte
				Code.Ldc_I4_S => Operand is byte b ? unchecked((sbyte)b) : (sbyte)Operand!,
				Code.Ldc_I4 => (int)Operand!,
				_ => throw new InvalidOperationException($"Not a ldc.i4 instruction: {this}"),
			};

		/// <summary>
		/// Checks whether it's one of the <c>ldarg</c> instructions, but does <c>not</c> check
		/// whether it's one of the <c>ldarga</c> instructions.
		/// </summary>
		public bool IsLdarg() => OpCode.Code switch {
			Code.Ldarg or Code.Ldarg_S or Code.Ldarg_0 or Code.Ldarg_1 or Code.Ldarg_2 or Code.Ldarg_3 => true,
			_ => false,
		};

		/// <summary>
		/// Checks whether it's one of the <c>ldloc</c> instructions, but does <c>not</c> check
		/// whether it's one of the <c>ldloca</c> instructions.
		/// </summary>
		public bool IsLdloc() => OpCode.Code switch {
			Code.Ldloc or Code.Ldloc_0 or Code.Ldloc_1 or Code.Ldloc_2 or Code.Ldloc_3 or Code.Ldloc_S => true,
			_ => false,
		};

		/// <summary>
		/// Checks whether it's one of the <c>starg</c> instructions
		/// </summary>
		public bool IsStarg() => OpCode.Code switch {
			Code.Starg or Code.Starg_S => true,
			_ => false,
		};

		/// <summary>
		/// Checks whether it's one of the <c>stloc</c> instructions
		/// </summary>
		public bool IsStloc() => OpCode.Code switch {
			Code.Stloc or Code.Stloc_0 or Code.Stloc_1 or Code.Stloc_2 or Code.Stloc_3 or Code.Stloc_S => true,
			_ => false,
		};

		/// <summary>
		/// Returns the local if it's a <c>ldloc</c>, <c>stloc</c> or <c>ldloca</c> instruction
		/// </summary>
		/// <param name="locals">The locals</param>
		/// <returns>The local or <c>null</c> if it's not a <c>ldloc</c>, <c>stloc</c> or <c>ldloca</c>
		/// instruction or if the local doesn't exist.</returns>
		public Local? GetLocal(IList<Local> locals) {
			int index;
			var code = OpCode.Code;
			switch (code) {
			case Code.Ldloc:
			case Code.Ldloc_S:
			case Code.Stloc:
			case Code.Stloc_S:
			case Code.Ldloca:
			case Code.Ldloca_S:
				return Operand as Local;

			case Code.Ldloc_0:
			case Code.Ldloc_1:
			case Code.Ldloc_2:
			case Code.Ldloc_3:
				index = code - Code.Ldloc_0;
				break;

			case Code.Stloc_0:
			case Code.Stloc_1:
			case Code.Stloc_2:
			case Code.Stloc_3:
				index = code - Code.Stloc_0;
				break;

			default:
				return null;
			}

			if (unchecked((uint)index) < (uint)locals.Count)
				return locals[index];
			return null;
		}

		/// <summary>
		/// Gets the index of the instruction's parameter operand or <c>-1</c> if the parameter
		/// is missing or if it's not an instruction with a parameter operand.
		/// </summary>
		public int GetParameterIndex() {
			switch (OpCode.Code) {
			case Code.Ldarg_0: return 0;
			case Code.Ldarg_1: return 1;
			case Code.Ldarg_2: return 2;
			case Code.Ldarg_3: return 3;

			case Code.Starg:
			case Code.Starg_S:
			case Code.Ldarga:
			case Code.Ldarga_S:
			case Code.Ldarg:
			case Code.Ldarg_S:
				var parameter = Operand as Parameter;
				if (parameter is not null)
					return parameter.Index;
				break;
			}

			return -1;
		}

		/// <summary>
		/// Returns a method parameter
		/// </summary>
		/// <param name="parameters">All parameters</param>
		/// <returns>A parameter or <c>null</c> if it doesn't exist</returns>
		public Parameter? GetParameter(IList<Parameter> parameters) {
			int i = GetParameterIndex();
			if (unchecked((uint)i) < (uint)parameters.Count)
				return parameters[i];
			return null;
		}

		/// <summary>
		/// Returns an argument type
		/// </summary>
		/// <param name="methodSig">Method signature</param>
		/// <param name="declaringType">Declaring type (only needed if it's an instance method)</param>
		/// <returns>The type or <c>null</c> if it doesn't exist</returns>
		public TypeSig? GetArgumentType(MethodSig? methodSig, ITypeDefOrRef? declaringType) {
			if (methodSig is null)
				return null;
			int index = GetParameterIndex();
			if (index == 0 && methodSig.ImplicitThis) {
				if (declaringType is null)
					return null;
				TypeSig declSig;
				bool isValueType;
				if (declaringType is TypeSpec spec) {
					var specSig = spec.TypeSig;
					// 'this' has no type if the declaring type has no valid signature
					if (specSig.IsInvalid)
						return null;
					declSig = specSig;
					isValueType = declSig.IsValueType;
				}
				else {
					// Consistent with ParameterList.UpdateThisParameterType
					var td = declaringType.ResolveTypeDef();
					if (td is null)
						return declaringType.ToTypeSig();
					isValueType = td.IsValueType;
					ClassOrValueTypeSig cvSig = isValueType ? new ValueTypeSig(td) : new ClassSig(td);
					if (td.HasGenericParameters) {
						int gpCount = td.GenericParameters.Count;
						var genArgs = new List<TypeSig>(gpCount);
						for (int i = 0; i < gpCount; i++)
							genArgs.Add(new GenericVar(i, td));
						declSig = new GenericInstSig(cvSig, genArgs);
					}
					else
						declSig = cvSig;
				}
				return isValueType ? new ByRefSig(declSig) : declSig;
			}
			if (methodSig.ImplicitThis)
				index--;
			if (unchecked((uint)index) < (uint)methodSig.Params.Count)
				return methodSig.Params[index];
			return null;
		}

		/// <summary>
		/// Clone this instance. The <see cref="Operand"/> is shared by this instance and the created
		/// instance. The sequence point isn't copied: it's stored in the method body, see
		/// <see cref="CilBody.GetSequencePoint(Instruction)"/>.
		/// </summary>
		public Instruction Clone() =>
			new() {
				Offset = Offset,
				OpCode = OpCode,
				Operand = Operand,
			};

		/// <inheritdoc/>
		public override string ToString() => InstructionPrinter.ToString(this);
	}

	static partial class Extensions {
		/// <summary>
		/// Gets the opcode or <see cref="OpCodes.Nop"/> if <paramref name="self"/> is <c>null</c>
		/// </summary>
		/// <param name="self">this</param>
		/// <returns></returns>
		public static OpCode GetOpCode(this Instruction? self) => self?.OpCode ?? OpCodes.Nop;

		/// <summary>
		/// Gets the operand or <c>null</c> if <paramref name="self"/> is <c>null</c>
		/// </summary>
		/// <param name="self">this</param>
		/// <returns></returns>
		public static object? GetOperand(this Instruction? self) => self?.Operand;

		/// <summary>
		/// Gets the offset or 0 if <paramref name="self"/> is <c>null</c>
		/// </summary>
		/// <param name="self">this</param>
		/// <returns></returns>
		public static uint GetOffset(this Instruction? self) => self?.Offset ?? 0;

		/// <summary>
		/// Not supported: the sequence points are stored in the method body. Use
		/// <see cref="CilBody.GetSequencePoint(Instruction)"/>.
		/// </summary>
		/// <param name="self">this</param>
		/// <returns></returns>
		[Obsolete(Instruction.SequencePointObsoleteMessage, true)]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public static dnlib.DotNet.Pdb.SequencePoint? GetSequencePoint(this Instruction? self) => throw new NotSupportedException(Instruction.SequencePointObsoleteMessage);
	}
}
