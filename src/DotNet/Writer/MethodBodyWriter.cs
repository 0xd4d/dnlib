// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.DotNet.Emit;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Returns tokens of token types, strings and signatures
	/// </summary>
	public interface ITokenProvider : IWriterError {
		/// <summary>
		/// Gets the token of <paramref name="o"/>
		/// </summary>
		/// <param name="o">A token type or a string or a signature</param>
		/// <returns>The token</returns>
		MDToken GetToken(object? o);

		/// <summary>
		/// Gets a <c>StandAloneSig</c> token
		/// </summary>
		/// <param name="locals">All locals</param>
		/// <param name="origToken">The original token or <c>0</c> if none</param>
		/// <returns>A <c>StandAloneSig</c> token or <c>0</c> if <paramref name="locals"/> is
		/// empty.</returns>
		MDToken GetToken(IList<TypeSig> locals, uint origToken);
	}

	/// <summary>
	/// Writes CIL method bodies
	/// </summary>
	public sealed class MethodBodyWriter : MethodBodyWriterBase {
		readonly ITokenProvider helper;
		CilBody cilBody = null!;
		bool keepMaxStack;
		uint codeSize;
		uint maxStack;

		/// <summary>
		/// Gets the code as a byte array. This is valid only after calling <see cref="Write()"/>.
		/// The size of this array is not necessarily a multiple of 4, even if there are exception
		/// handlers present. See also <see cref="GetFullMethodBody()"/>
		/// </summary>
		public byte[] Code { get; private set; } = null!;

		/// <summary>
		/// Gets the extra sections (exception handlers) as a byte array or <c>null</c> if there
		/// are no exception handlers. This is valid only after calling <see cref="Write()"/>
		/// </summary>
		public byte[]? ExtraSections { get; private set; }

		/// <summary>
		/// Gets the token of the locals
		/// </summary>
		public uint LocalVarSigTok { get; private set; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="helper">Helps this instance</param>
		/// <param name="method">The method</param>
		/// <exception cref="NullValueException">The method has no CIL body</exception>
		public MethodBodyWriter(ITokenProvider helper, MethodDef method)
			: this(helper, method, false) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="helper">Helps this instance</param>
		/// <param name="method">The method</param>
		/// <param name="keepMaxStack">Keep the original max stack value that has been initialized
		/// in <paramref name="method"/></param>
		/// <exception cref="NullValueException">The method has no CIL body</exception>
		public MethodBodyWriter(ITokenProvider helper, MethodDef method, bool keepMaxStack)
#pragma warning disable RS0030 // Throwing if there's no body is documented
			: this(helper, method.BodyOrThrow, keepMaxStack) {
#pragma warning restore RS0030
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="helper">Helps this instance</param>
		/// <param name="cilBody">The CIL method body</param>
		public MethodBodyWriter(ITokenProvider helper, CilBody cilBody)
			: this(helper, cilBody, false) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="helper">Helps this instance</param>
		/// <param name="cilBody">The CIL method body</param>
		/// <param name="keepMaxStack">Keep the original max stack value that has been initialized
		/// in <paramref name="cilBody"/></param>
		public MethodBodyWriter(ITokenProvider helper, CilBody cilBody, bool keepMaxStack)
			: base(cilBody.Instructions, cilBody.ExceptionHandlers) {
			this.helper = helper;
			this.cilBody = cilBody;
			this.keepMaxStack = keepMaxStack;
		}

		internal MethodBodyWriter(ITokenProvider helper) => this.helper = helper;

		/// <summary>
		/// <c>true</c> if <see cref="CilBody.LocalVarSigTok"/> isn't a token of the module that is written
		/// </summary>
		internal bool IgnoreOrigLocalVarSigTok { get; set; }

		internal void Reset(CilBody cilBody, bool keepMaxStack) {
			Reset(cilBody.Instructions, cilBody.ExceptionHandlers);
			this.cilBody = cilBody;
			this.keepMaxStack = keepMaxStack;
			codeSize = 0;
			maxStack = 0;
			Code = null!;
			ExtraSections = null;
			LocalVarSigTok = 0;
		}

		/// <summary>
		/// Writes the method body
		/// </summary>
		public void Write() {
			RemoveNullExceptionHandlers();
			codeSize = InitializeInstructionOffsets();
			maxStack = keepMaxStack ? cilBody.MaxStack : GetMaxStack();
			if (NeedFatHeader())
				WriteFatHeader();
			else
				WriteTinyHeader();
			if (exceptionHandlers.Count > 0)
				WriteExceptionHandlers();
		}

		/// <summary>
		/// Gets the code and (possible) exception handlers in one array. The exception handlers
		/// are 4-byte aligned.
		/// </summary>
		/// <returns>The code and any exception handlers</returns>
		public byte[] GetFullMethodBody() {
			int padding = Utils.AlignUp(Code.Length, 4) - Code.Length;
			var bytes = new byte[Code.Length + (ExtraSections is null ? 0 : padding + ExtraSections.Length)];
			Array.Copy(Code, 0, bytes, 0, Code.Length);
			if (ExtraSections is not null)
				Array.Copy(ExtraSections, 0, bytes, Code.Length + padding, ExtraSections.Length);
			return bytes;
		}

		bool NeedFatHeader() {
			//TODO: If locals has cust attrs or custom debug infos, we also need a fat header
			return codeSize > 0x3F ||
					exceptionHandlers.Count > 0 ||
					cilBody.HasVariables ||
					maxStack > 8 ||
					// A tiny header has no InitLocals bit, so the CLR wouldn't zero the localloc memory
					(cilBody.InitLocals && HasLocalloc());
		}

		bool HasLocalloc() {
			var instructions = this.instructions;
			for (int i = 0; i < instructions.Count; i++) {
				if (instructions[i]?.OpCode?.Code == Emit.Code.Localloc)
					return true;
			}
			return false;
		}

		void WriteFatHeader() {
			if (maxStack > ushort.MaxValue) {
				Error("MaxStack is too big");
				maxStack = ushort.MaxValue;
			}

			ushort flags = 0x3003;
			if (exceptionHandlers.Count > 0)
				flags |= 8;
			if (cilBody.InitLocals)
				flags |= 0x10;

			Code = new byte[12 + codeSize];
			var writer = new ArrayWriter(Code);
			writer.WriteUInt16(flags);
			writer.WriteUInt16((ushort)maxStack);
			writer.WriteUInt32(codeSize);
			writer.WriteUInt32(LocalVarSigTok = helper.GetToken(GetLocals(), IgnoreOrigLocalVarSigTok ? 0 : cilBody.LocalVarSigTok).Raw);
			if (WriteInstructions(ref writer) != codeSize)
				Error("Didn't write all code bytes");
		}

		TypeSig[] GetLocals() {
			var localsSig = new TypeSig[cilBody.Variables.Count];
			for (int i = 0; i < cilBody.Variables.Count; i++)
				localsSig[i] = cilBody.Variables[i].Type;
			return localsSig;
		}

		void WriteTinyHeader() {
			LocalVarSigTok = 0;
			Code = new byte[1 + codeSize];
			var writer = new ArrayWriter(Code);
			writer.WriteByte((byte)((codeSize << 2) | 2));
			if (WriteInstructions(ref writer) != codeSize)
				Error("Didn't write all code bytes");
		}

		void WriteExceptionHandlers() {
			if (NeedFatExceptionClauses())
				ExtraSections = WriteFatExceptionClauses();
			else
				ExtraSections = WriteSmallExceptionClauses();
		}

		// null in the list of exception handlers is an error. The other handlers are written.
		void RemoveNullExceptionHandlers() {
			var exceptionHandlers = this.exceptionHandlers;
			for (int i = 0; i < exceptionHandlers.Count; i++) {
				if (exceptionHandlers[i] is not null)
					continue;
				Error("Exception handler is null");
				var newList = new List<ExceptionHandler>(exceptionHandlers.Count);
				for (int j = 0; j < exceptionHandlers.Count; j++) {
					if (exceptionHandlers[j] is { } exceptionHandler)
						newList.Add(exceptionHandler);
				}
				this.exceptionHandlers = newList;
				return;
			}
		}

		bool NeedFatExceptionClauses() {
			// Size must fit in a byte, and since one small exception record is 12 bytes
			// and header is 4 bytes: x*12+4 <= 255 ==> x <= 20
			var exceptionHandlers = this.exceptionHandlers;
			if (exceptionHandlers.Count > 20)
				return true;

			for (int i = 0; i < exceptionHandlers.Count; i++) {
				var eh = exceptionHandlers[i];
				// Flags are 16 bits in a small exception clause
				if (unchecked((uint)eh.HandlerType) > ushort.MaxValue)
					return true;
				if (!FitsInSmallExceptionClause(eh.TryStart, eh.TryEnd))
					return true;
				if (!FitsInSmallExceptionClause(eh.HandlerStart, eh.HandlerEnd))
					return true;
			}

			return false;
		}

		bool FitsInSmallExceptionClause(Instruction? start, Instruction? end) {
			uint offs1 = GetOffset2(start);
			uint offs2 = GetOffset2(end);
			if (offs2 < offs1)
				return false;
			return offs1 <= ushort.MaxValue && offs2 - offs1 <= byte.MaxValue;
		}

		uint GetOffset2(Instruction? instr) {
			if (instr is null)
				return codeSize;
			return GetOffset(instr);
		}

		uint GetFilterOffset(ExceptionHandler eh) {
			// A null FilterStart would be the end of the method (like a null TryEnd), but a filter can't start there
			if (eh.FilterStart is null)
				Error("Exception handler: FilterStart is null");
			return GetOffset2(eh.FilterStart);
		}

		byte[] WriteFatExceptionClauses() {
			// The section's size can hold (0x00FFFFFF - 4) / 24 handlers, but the CLR (and the reader) only uses the low
			// 16 bits of the number of handlers
			const int maxExceptionHandlers = ushort.MaxValue;
			var exceptionHandlers = this.exceptionHandlers;
			int numExceptionHandlers = exceptionHandlers.Count;
			if (numExceptionHandlers > maxExceptionHandlers) {
				Error("Too many exception handlers");
				numExceptionHandlers = maxExceptionHandlers;
			}

			var data = new byte[numExceptionHandlers * 24 + 4];
			var writer = new ArrayWriter(data);
			writer.WriteUInt32((((uint)numExceptionHandlers * 24 + 4) << 8) | 0x41);
			for (int i = 0; i < numExceptionHandlers; i++) {
				var eh = exceptionHandlers[i];
				uint offs1, offs2;

				writer.WriteUInt32(unchecked((uint)eh.HandlerType));

				offs1 = GetOffset2(eh.TryStart);
				offs2 = GetOffset2(eh.TryEnd);
				if (offs2 <= offs1)
					Error("Exception handler: TryEnd <= TryStart");
				writer.WriteUInt32(offs1);
				writer.WriteUInt32(unchecked(offs2 - offs1));

				offs1 = GetOffset2(eh.HandlerStart);
				offs2 = GetOffset2(eh.HandlerEnd);
				if (offs2 <= offs1)
					Error("Exception handler: HandlerEnd <= HandlerStart");
				writer.WriteUInt32(offs1);
				writer.WriteUInt32(unchecked(offs2 - offs1));

				if (eh.IsCatch)
					writer.WriteUInt32(helper.GetToken(eh.CatchType).Raw);
				else if (eh.IsFilter)
					writer.WriteUInt32(GetFilterOffset(eh));
				else
					writer.WriteInt32(0);
			}

			if (writer.Position != data.Length)
				throw new InvalidOperationException();
			return data;
		}

		byte[] WriteSmallExceptionClauses() {
			const int maxExceptionHandlers = (0xFF - 4) / 12;
			var exceptionHandlers = this.exceptionHandlers;
			int numExceptionHandlers = exceptionHandlers.Count;
			if (numExceptionHandlers > maxExceptionHandlers) {
				Error("Too many exception handlers");
				numExceptionHandlers = maxExceptionHandlers;
			}

			var data = new byte[numExceptionHandlers * 12 + 4];
			var writer = new ArrayWriter(data);
			writer.WriteUInt32((((uint)numExceptionHandlers * 12 + 4) << 8) | 1);
			for (int i = 0; i < numExceptionHandlers; i++) {
				var eh = exceptionHandlers[i];
				uint offs1, offs2;

				writer.WriteUInt16((ushort)eh.HandlerType);

				offs1 = GetOffset2(eh.TryStart);
				offs2 = GetOffset2(eh.TryEnd);
				if (offs2 <= offs1)
					Error("Exception handler: TryEnd <= TryStart");
				writer.WriteUInt16((ushort)offs1);
				writer.WriteByte((byte)(offs2 - offs1));

				offs1 = GetOffset2(eh.HandlerStart);
				offs2 = GetOffset2(eh.HandlerEnd);
				if (offs2 <= offs1)
					Error("Exception handler: HandlerEnd <= HandlerStart");
				writer.WriteUInt16((ushort)offs1);
				writer.WriteByte((byte)(offs2 - offs1));

				if (eh.IsCatch)
					writer.WriteUInt32(helper.GetToken(eh.CatchType).Raw);
				else if (eh.IsFilter)
					writer.WriteUInt32(GetFilterOffset(eh));
				else
					writer.WriteInt32(0);
			}

			if (writer.Position != data.Length)
				throw new InvalidOperationException();
			return data;
		}

		/// <inheritdoc/>
		protected override void ErrorImpl(string message) => helper.Error(message);

		private protected override void Warning(string message) => (helper as Metadata)?.WarningFromMethodBodyWriter(message);

		void WriteToken(ref ArrayWriter writer, Instruction instr) {
			if (IsUnreachableAndHasNoOperand(instr))
				writer.WriteUInt32(uint.MaxValue);
			else
				writer.WriteUInt32(helper.GetToken(instr.Operand).Raw);
		}

		/// <inheritdoc/>
		protected override void WriteInlineField(ref ArrayWriter writer, Instruction instr) => WriteToken(ref writer, instr);

		/// <inheritdoc/>
		protected override void WriteInlineMethod(ref ArrayWriter writer, Instruction instr) => WriteToken(ref writer, instr);

		/// <inheritdoc/>
		protected override void WriteInlineSig(ref ArrayWriter writer, Instruction instr) => WriteToken(ref writer, instr);

		/// <inheritdoc/>
		protected override void WriteInlineString(ref ArrayWriter writer, Instruction instr) => WriteToken(ref writer, instr);

		/// <inheritdoc/>
		protected override void WriteInlineTok(ref ArrayWriter writer, Instruction instr) => WriteToken(ref writer, instr);

		/// <inheritdoc/>
		protected override void WriteInlineType(ref ArrayWriter writer, Instruction instr) => WriteToken(ref writer, instr);
	}
}
