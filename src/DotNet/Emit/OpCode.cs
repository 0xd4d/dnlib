// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace dnlib.DotNet.Emit {
	/// <summary>
	/// A CIL opcode
	/// </summary>
	public sealed class OpCode {
		/// <summary>
		/// The opcode name
		/// </summary>
		public readonly string Name;

		/// <summary>
		/// The opcode as a <see cref="Code"/> enum
		/// </summary>
		public readonly Code Code;

		/// <summary>
		/// Operand type
		/// </summary>
		public readonly OperandType OperandType;

		/// <summary>
		/// Flow control info
		/// </summary>
		public readonly FlowControl FlowControl;

		/// <summary>
		/// Opcode type
		/// </summary>
		public readonly OpCodeType OpCodeType;

		/// <summary>
		/// Push stack behavior
		/// </summary>
		public readonly StackBehaviour StackBehaviourPush;

		/// <summary>
		/// Pop stack behavior
		/// </summary>
		public readonly StackBehaviour StackBehaviourPop;

		// An Instruction stores this index and not a reference to its OpCode (it's two bytes). Index 0
		// is null. The opcodes of OpCodes get their index when they're created, an opcode created by
		// someone else the first time it's stored in an instruction (most of them never are).
		ushort index;
		// Index 0 and all one-byte and two-byte opcodes, see OpCodes' static constructor. It only grows if someone else creates opcodes.
		static volatile OpCode?[] opCodesByIndex = new OpCode?[1 + 0x100 + 0x100];
		static int opCodesByIndexCount = 1;
		static readonly object opCodesByIndexLock = new();

		internal ushort Index => index != 0 ? index : CreateIndex();

		ushort CreateIndex() {
			lock (opCodesByIndexLock) {
				if (index != 0)
					return index;
				int newIndex = opCodesByIndexCount;
				if (newIndex > ushort.MaxValue)
					throw new InvalidOperationException("Too many OpCode instances were stored in instructions (65535)");
				var array = opCodesByIndex;
				if (newIndex >= array.Length) {
					var newArray = new OpCode?[Math.Min(array.Length * 2, ushort.MaxValue + 1)];
					Array.Copy(array, 0, newArray, 0, array.Length);
					newArray[newIndex] = this;
					// Published after the element is written: a reader that sees the index sees the element
					opCodesByIndex = newArray;
				}
				else
					array[newIndex] = this;
				opCodesByIndexCount = newIndex + 1;
				return index = (ushort)newIndex;
			}
		}

		[MethodImpl((MethodImplOptions)256)] // AggressiveInlining
		internal static OpCode? FromIndex(ushort index) {
			var array = opCodesByIndex;
			// An index is always valid, but the array could be the old one if it was just replaced
			if (index < array.Length)
				return array[index];
			return FromIndexSlow(index);
		}

		static OpCode? FromIndexSlow(ushort index) {
			lock (opCodesByIndexLock)
				return opCodesByIndex[index];
		}

		/// <summary>
		/// <see cref="StackPopCount"/> value if all values are popped (eg. <c>leave</c>)
		/// </summary>
		internal const sbyte PopAllCount = -1;

		/// <summary>
		/// <see cref="StackPopCount"/> value if the number of popped values depends on the
		/// operand or the method (<c>call</c>, <c>calli</c>, <c>callvirt</c>, <c>newobj</c>, <c>ret</c>)
		/// </summary>
		internal const sbyte VarPopCount = -2;

		/// <summary>
		/// Number of values <see cref="StackBehaviourPush"/> pushes, 0 if it's <see cref="StackBehaviour.Varpush"/>
		/// </summary>
		internal readonly sbyte StackPushCount;

		/// <summary>
		/// Number of values <see cref="StackBehaviourPop"/> pops, or <see cref="PopAllCount"/> or
		/// <see cref="VarPopCount"/>
		/// </summary>
		internal readonly sbyte StackPopCount;

		/// <summary>
		/// Gets the value which is compatible with <see cref="System.Reflection.Emit.OpCode.Value"/>
		/// </summary>
		public short Value => unchecked((short)Code);

		/// <summary>
		/// Gets the size of the opcode. It's either 1 or 2 bytes.
		/// </summary>
		public int Size => Code < (Code)0x100 ? 1 : 2;

		/// <summary>
		/// Constructs an experimental opcode.
		/// </summary>
		public OpCode(string name, byte first, byte second, OperandType operandType, FlowControl flowControl, StackBehaviour push, StackBehaviour pop)
			: this(name, (Code)((first << 8) | second), operandType, flowControl, OpCodeType.Experimental, push, pop, true) {
		}

		internal OpCode(string name, Code code, OperandType operandType, FlowControl flowControl, OpCodeType opCodeType, StackBehaviour push, StackBehaviour pop, bool experimental = false) {
			Name = name;
			Code = code;
			OperandType = operandType;
			FlowControl = flowControl;
			OpCodeType = opCodeType;
			StackBehaviourPush = push;
			StackBehaviourPop = pop;
			StackPushCount = GetPushCount(push);
			StackPopCount = GetPopCount(pop);
			if (!experimental) {
				CreateIndex();
				if (((ushort)code >> 8) == 0)
					OpCodes.OneByteOpCodes[unchecked((byte)code)] = this;
				else if (((ushort)code >> 8) == 0xFE)
					OpCodes.TwoByteOpCodes[unchecked((byte)code)] = this;
			}
		}

		static sbyte GetPushCount(StackBehaviour push) =>
			push switch {
				StackBehaviour.Push0 => 0,
				StackBehaviour.Push1 or StackBehaviour.Pushi or StackBehaviour.Pushi8 or StackBehaviour.Pushr4 or StackBehaviour.Pushr8 or
					StackBehaviour.Pushref => 1,
				StackBehaviour.Push1_push1 => 2,
				// only call, calli, callvirt which are handled elsewhere
				_ => 0,
			};

		static sbyte GetPopCount(StackBehaviour pop) =>
			pop switch {
				StackBehaviour.Pop0 => 0,
				StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
				StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi or StackBehaviour.Popi_popi8 or
					StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8 or StackBehaviour.Popref_pop1 or StackBehaviour.Popref_popi => 2,
				StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8 or
					StackBehaviour.Popref_popi_popr4 or StackBehaviour.Popref_popi_popr8 or StackBehaviour.Popref_popi_popref or
					StackBehaviour.Popref_popi_pop1 => 3,
				StackBehaviour.PopAll => PopAllCount,
				// call, calli, callvirt, newobj (all handled elsewhere), and ret
				StackBehaviour.Varpop => VarPopCount,
				_ => 0,
			};

		/// <summary>
		/// Creates a new instruction with no operand
		/// </summary>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction() => Instruction.Create(this);

		/// <summary>
		/// Creates a new instruction with a <see cref="byte"/> operand
		/// </summary>
		/// <param name="value">The value</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(byte value) => Instruction.Create(this, value);

		/// <summary>
		/// Creates a new instruction with a <see cref="sbyte"/> operand
		/// </summary>
		/// <param name="value">The value</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(sbyte value) => Instruction.Create(this, value);

		/// <summary>
		/// Creates a new instruction with an <see cref="int"/> operand
		/// </summary>
		/// <param name="value">The value</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(int value) => Instruction.Create(this, value);

		/// <summary>
		/// Creates a new instruction with a <see cref="long"/> operand
		/// </summary>
		/// <param name="value">The value</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(long value) => Instruction.Create(this, value);

		/// <summary>
		/// Creates a new instruction with a <see cref="float"/> operand
		/// </summary>
		/// <param name="value">The value</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(float value) => Instruction.Create(this, value);

		/// <summary>
		/// Creates a new instruction with a <see cref="double"/> operand
		/// </summary>
		/// <param name="value">The value</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(double value) => Instruction.Create(this, value);

		/// <summary>
		/// Creates a new instruction with a string operand
		/// </summary>
		/// <param name="s">The string</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(string s) => Instruction.Create(this, s);

		/// <summary>
		/// Creates a new instruction with an instruction target operand
		/// </summary>
		/// <param name="target">Target instruction</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(Instruction target) => Instruction.Create(this, target);

		/// <summary>
		/// Creates a new instruction with an instruction target list operand
		/// </summary>
		/// <param name="targets">The targets</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(IList<Instruction> targets) => Instruction.Create(this, targets);

		/// <summary>
		/// Creates a new instruction with a type operand
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(ITypeDefOrRef type) => Instruction.Create(this, type);

		/// <summary>
		/// Creates a new instruction with a type operand
		/// </summary>
		/// <param name="type">The type</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(CorLibTypeSig type) => Instruction.Create(this, type.TypeDefOrRef);

		/// <summary>
		/// Creates a new instruction with a method/field operand
		/// </summary>
		/// <param name="mr">The method/field</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(MemberRef mr) => Instruction.Create(this, mr);

		/// <summary>
		/// Creates a new instruction with a field operand
		/// </summary>
		/// <param name="field">The field</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(IField field) => Instruction.Create(this, field);

		/// <summary>
		/// Creates a new instruction with a method operand
		/// </summary>
		/// <param name="method">The method</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(IMethod method) => Instruction.Create(this, method);

		/// <summary>
		/// Creates a new instruction with a token operand
		/// </summary>
		/// <param name="token">The token</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(ITokenOperand token) => Instruction.Create(this, token);

		/// <summary>
		/// Creates a new instruction with a method signature operand
		/// </summary>
		/// <param name="methodSig">The method signature</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(MethodSig methodSig) => Instruction.Create(this, methodSig);

		/// <summary>
		/// Creates a new instruction with a method parameter operand
		/// </summary>
		/// <param name="parameter">The method parameter</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(Parameter parameter) => Instruction.Create(this, parameter);

		/// <summary>
		/// Creates a new instruction with a method local operand
		/// </summary>
		/// <param name="local">The method local</param>
		/// <returns>A new <see cref="Instruction"/> instance</returns>
		public Instruction ToInstruction(Local local) => Instruction.Create(this, local);

		/// <inheritdoc/>
		public override string ToString() => Name;
	}
}
