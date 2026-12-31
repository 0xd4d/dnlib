// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.IO;

namespace dnlib.DotNet.Emit {
	/// <summary>
	/// <see cref="MethodBodyReader"/> options
	/// </summary>
	[Flags]
	public enum MethodBodyReaderOptions {
		/// <summary>
		/// No option is enabled
		/// </summary>
		None                         = 0,

		/// <summary>
		/// Don't allow a fat header whose size is less than 3 dwords: the method gets an empty body, like
		/// the CLR which rejects such method bodies in PE files. By default, the code starts inside the
		/// method header and no extra sections (eg. exception handlers) are read, which is what the CLR
		/// does with IL that doesn't come from a PE file, eg. IL set by a profiler.
		/// </summary>
		DontAllowCodeInsideFatHeader = 0x00000001,

		/// <summary>
		/// Don't allow a fat header that isn't 4-byte aligned: the method gets an empty body, like the
		/// 64-bit CLR which doesn't decode such a header (the JIT then fails to compile the method).
		/// By default, the header is read, like the 32-bit CLR.
		/// </summary>
		DontAllowUnalignedFatHeader  = 0x00000002,

		/// <summary>
		/// The <c>no.</c> prefix (<c>FE 19</c>) has no operand (<see cref="OpCodes.NoWithoutOperand"/>), like in the CLR
		/// where it's an unused opcode: a method can only have it in code that isn't reachable. By default, it has a
		/// 1-byte operand (<see cref="OpCodes.No"/>), like in ECMA-335 and Mono.
		/// <see cref="ModuleDefMD"/> always uses this option if the module is read with
		/// <see cref="CLRRuntimeReaderKind.CLR"/> (the default).
		/// </summary>
		NoPrefixHasNoOperand         = 0x00000004,

		/// <summary>
		/// Don't read a <c>starg</c> instruction that stores to a local variable as <c>stloc</c>: it's a <c>starg</c>
		/// instruction without an operand (<c>null</c>). By default, <c>starg</c> with the index <c>number of parameters + N</c>
		/// is read as <c>stloc N</c> if that local exists, because the CLR's JIT doesn't check the index and stores to that local.
		/// <see cref="ModuleDefMD"/> always uses this option if the module is read with
		/// <see cref="CLRRuntimeReaderKind.Mono"/>: Mono can't compile such a method.
		/// </summary>
		DontReadStargAsStloc         = 0x00000008,
	}

	/// <summary>
	/// Reads strings from #US heap
	/// </summary>
	public interface IStringResolver {
		/// <summary>
		/// Reads a string from the #US heap
		/// </summary>
		/// <param name="token">String token</param>
		/// <returns>A string</returns>
		string ReadUserString(uint token);
	}

	/// <summary>
	/// Resolves instruction operands. A class that implements this interface should also implement
	/// <see cref="ITokenResolver2"/>, but it's optional.
	/// </summary>
	public interface IInstructionOperandResolver : ITokenResolver, IStringResolver {
	}

	public static partial class Extensions {
		/// <summary>
		/// Resolves a token
		/// </summary>
		/// <param name="self">An <see cref="IInstructionOperandResolver"/> object</param>
		/// <param name="token">The metadata token</param>
		/// <returns>A <see cref="IMDTokenProvider"/> or <c>null</c> if <paramref name="token"/> is invalid</returns>
		public static IMDTokenProvider? ResolveToken(this IInstructionOperandResolver self, uint token) =>
			self.ResolveToken(token, new GenericParamContext());
	}

	/// <summary>
	/// Reads a .NET method body (header, locals, instructions, exception handlers)
	/// </summary>
	public sealed class MethodBodyReader : MethodBodyReaderBase {
		readonly IInstructionOperandResolver opResolver;
		readonly ModuleDefMD? module;
		bool hasReadHeader;
		byte headerSize;
		ushort flags;
		ushort maxStack;
		uint codeSize;
		uint localVarSigTok;
		uint startOfHeader;
		uint totalBodySize;
		DataReader? exceptionsReader;
		readonly GenericParamContext gpContext;
		readonly MethodBodyReaderOptions options;
		readonly bool readLikeMono;

		/// <summary>
		/// Creates a CIL method body or returns an empty one if <paramref name="reader"/> doesn't
		/// point to the start of a valid CIL method body.
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="reader">A reader positioned at the start of a .NET method body</param>
		/// <param name="method">Use parameters from this method</param>
		public static CilBody CreateCilBody(IInstructionOperandResolver opResolver, DataReader reader, MethodDef method) =>
			CreateCilBody(opResolver, reader, null, method.Parameters, new GenericParamContext());

		/// <summary>
		/// Creates a CIL method body or returns an empty one if <paramref name="reader"/> doesn't
		/// point to the start of a valid CIL method body.
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="reader">A reader positioned at the start of a .NET method body</param>
		/// <param name="method">Use parameters from this method</param>
		/// <param name="gpContext">Generic parameter context</param>
		public static CilBody CreateCilBody(IInstructionOperandResolver opResolver, DataReader reader, MethodDef method, GenericParamContext gpContext) =>
			CreateCilBody(opResolver, reader, null, method.Parameters, gpContext);

		/// <summary>
		/// Creates a CIL method body or returns an empty one if <paramref name="reader"/> doesn't
		/// point to the start of a valid CIL method body.
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="reader">A reader positioned at the start of a .NET method body</param>
		/// <param name="parameters">Method parameters</param>
		public static CilBody CreateCilBody(IInstructionOperandResolver opResolver, DataReader reader, IList<Parameter> parameters) =>
			CreateCilBody(opResolver, reader, null, parameters, new GenericParamContext());

		/// <summary>
		/// Creates a CIL method body or returns an empty one if <paramref name="reader"/> doesn't
		/// point to the start of a valid CIL method body.
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="reader">A reader positioned at the start of a .NET method body</param>
		/// <param name="parameters">Method parameters</param>
		/// <param name="gpContext">Generic parameter context</param>
		public static CilBody CreateCilBody(IInstructionOperandResolver opResolver, DataReader reader, IList<Parameter> parameters, GenericParamContext gpContext) =>
			CreateCilBody(opResolver, reader, null, parameters, gpContext);

		/// <summary>
		/// Creates a CIL method body or returns an empty one if <paramref name="reader"/> doesn't
		/// point to the start of a valid CIL method body.
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="reader">A reader positioned at the start of a .NET method body</param>
		/// <param name="parameters">Method parameters</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <param name="context">The module context</param>
		public static CilBody CreateCilBody(IInstructionOperandResolver opResolver, DataReader reader, IList<Parameter> parameters, GenericParamContext gpContext, ModuleContext? context) =>
			CreateCilBody(opResolver, reader, null, parameters, gpContext, context);

		/// <summary>
		/// Creates a CIL method body or returns an empty one if <paramref name="code"/> is not
		/// a valid CIL method body.
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="code">All code</param>
		/// <param name="exceptions">Exceptions or <c>null</c> if all exception handlers are in
		/// <paramref name="code"/></param>
		/// <param name="parameters">Method parameters</param>
		public static CilBody CreateCilBody(IInstructionOperandResolver opResolver, byte[] code, byte[]? exceptions, IList<Parameter> parameters) =>
			CreateCilBody(opResolver, ByteArrayDataReaderFactory.CreateReader(code), exceptions is null ? (DataReader?)null : ByteArrayDataReaderFactory.CreateReader(exceptions), parameters, new GenericParamContext());

		/// <summary>
		/// Creates a CIL method body or returns an empty one if <paramref name="code"/> is not
		/// a valid CIL method body.
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="code">All code</param>
		/// <param name="exceptions">Exceptions or <c>null</c> if all exception handlers are in
		/// <paramref name="code"/></param>
		/// <param name="parameters">Method parameters</param>
		/// <param name="gpContext">Generic parameter context</param>
		public static CilBody CreateCilBody(IInstructionOperandResolver opResolver, byte[] code, byte[]? exceptions, IList<Parameter> parameters, GenericParamContext gpContext) =>
			CreateCilBody(opResolver, ByteArrayDataReaderFactory.CreateReader(code), exceptions is null ? (DataReader?)null : ByteArrayDataReaderFactory.CreateReader(exceptions), parameters, gpContext);

		/// <summary>
		/// Creates a CIL method body or returns an empty one if <paramref name="codeReader"/> doesn't
		/// point to the start of a valid CIL method body.
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="codeReader">A reader positioned at the start of a .NET method body</param>
		/// <param name="ehReader">Exception handler reader or <c>null</c> if exceptions aren't
		/// present or if <paramref name="codeReader"/> contains the exception handlers</param>
		/// <param name="parameters">Method parameters</param>
		public static CilBody CreateCilBody(IInstructionOperandResolver opResolver, DataReader codeReader, DataReader? ehReader, IList<Parameter> parameters) =>
			CreateCilBody(opResolver, codeReader, ehReader, parameters, new GenericParamContext());

		/// <summary>
		/// Creates a CIL method body or returns an empty one if <paramref name="codeReader"/> doesn't
		/// point to the start of a valid CIL method body.
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="codeReader">A reader positioned at the start of a .NET method body</param>
		/// <param name="ehReader">Exception handler reader or <c>null</c> if exceptions aren't
		/// present or if <paramref name="codeReader"/> contains the exception handlers</param>
		/// <param name="parameters">Method parameters</param>
		/// <param name="gpContext">Generic parameter context</param>
		public static CilBody CreateCilBody(IInstructionOperandResolver opResolver, DataReader codeReader, DataReader? ehReader, IList<Parameter> parameters, GenericParamContext gpContext) =>
			CreateCilBody(opResolver, codeReader, ehReader, parameters, gpContext, null);

		/// <summary>
		/// Creates a CIL method body or returns an empty one if <paramref name="codeReader"/> doesn't
		/// point to the start of a valid CIL method body.
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="codeReader">A reader positioned at the start of a .NET method body</param>
		/// <param name="ehReader">Exception handler reader or <c>null</c> if exceptions aren't
		/// present or if <paramref name="codeReader"/> contains the exception handlers</param>
		/// <param name="parameters">Method parameters</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <param name="context">The module context</param>
		public static CilBody CreateCilBody(IInstructionOperandResolver opResolver, DataReader codeReader, DataReader? ehReader, IList<Parameter> parameters, GenericParamContext gpContext, ModuleContext? context) =>
			CreateCilBody(opResolver, codeReader, ehReader, parameters, gpContext, context, MethodBodyReaderOptions.None);

		/// <summary>
		/// Creates a CIL method body or returns an empty one if <paramref name="codeReader"/> doesn't
		/// point to the start of a valid CIL method body.
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="codeReader">A reader positioned at the start of a .NET method body</param>
		/// <param name="ehReader">Exception handler reader or <c>null</c> if exceptions aren't
		/// present or if <paramref name="codeReader"/> contains the exception handlers</param>
		/// <param name="parameters">Method parameters</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <param name="context">The module context</param>
		/// <param name="options">Options</param>
		public static CilBody CreateCilBody(IInstructionOperandResolver opResolver, DataReader codeReader, DataReader? ehReader, IList<Parameter> parameters, GenericParamContext gpContext, ModuleContext? context, MethodBodyReaderOptions options) {
			var mbReader = new MethodBodyReader(opResolver, codeReader, ehReader, parameters, gpContext, context, options);
			if (!mbReader.Read())
				return new();
			return mbReader.CreateCilBody();
		}

		/// <summary>
		/// Creates a CIL method body or returns an empty one if <paramref name="code"/> is not
		/// a valid CIL method body.
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="code">All code</param>
		/// <param name="exceptions">Exceptions or <c>null</c> if all exception handlers are in
		/// <paramref name="code"/></param>
		/// <param name="parameters">Method parameters</param>
		/// <param name="flags">Method header flags, eg. 2 if tiny method</param>
		/// <param name="maxStack">Max stack</param>
		/// <param name="codeSize">Code size</param>
		/// <param name="localVarSigTok">Local variable signature token or 0 if none</param>
		public static CilBody CreateCilBody(IInstructionOperandResolver opResolver, byte[] code, byte[]? exceptions, IList<Parameter> parameters, ushort flags, ushort maxStack, uint codeSize, uint localVarSigTok) =>
			CreateCilBody(opResolver, code, exceptions, parameters, flags, maxStack, codeSize, localVarSigTok, new GenericParamContext());

		/// <summary>
		/// Creates a CIL method body or returns an empty one if <paramref name="code"/> is not
		/// a valid CIL method body.
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="code">All code</param>
		/// <param name="exceptions">Exceptions or <c>null</c> if all exception handlers are in
		/// <paramref name="code"/></param>
		/// <param name="parameters">Method parameters</param>
		/// <param name="flags">Method header flags, eg. 2 if tiny method</param>
		/// <param name="maxStack">Max stack</param>
		/// <param name="codeSize">Code size</param>
		/// <param name="localVarSigTok">Local variable signature token or 0 if none</param>
		/// <param name="gpContext">Generic parameter context</param>
		public static CilBody CreateCilBody(IInstructionOperandResolver opResolver, byte[] code, byte[]? exceptions, IList<Parameter> parameters, ushort flags, ushort maxStack, uint codeSize, uint localVarSigTok, GenericParamContext gpContext) =>
			CreateCilBody(opResolver, code, exceptions, parameters, flags, maxStack, codeSize, localVarSigTok, gpContext, null);

		/// <summary>
		/// Creates a CIL method body or returns an empty one if <paramref name="code"/> is not
		/// a valid CIL method body.
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="code">All code</param>
		/// <param name="exceptions">Exceptions or <c>null</c> if all exception handlers are in
		/// <paramref name="code"/></param>
		/// <param name="parameters">Method parameters</param>
		/// <param name="flags">Method header flags, eg. 2 if tiny method</param>
		/// <param name="maxStack">Max stack</param>
		/// <param name="codeSize">Code size</param>
		/// <param name="localVarSigTok">Local variable signature token or 0 if none</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <param name="context">The module context</param>
		public static CilBody CreateCilBody(IInstructionOperandResolver opResolver, byte[] code, byte[]? exceptions, IList<Parameter> parameters, ushort flags, ushort maxStack, uint codeSize, uint localVarSigTok, GenericParamContext gpContext, ModuleContext? context) {
			var codeReader = ByteArrayDataReaderFactory.CreateReader(code);
			var ehReader = exceptions is null ? (DataReader?)null : ByteArrayDataReaderFactory.CreateReader(exceptions);
			var mbReader = new MethodBodyReader(opResolver, codeReader, ehReader, parameters, gpContext, context);
			mbReader.SetHeader(flags, maxStack, codeSize, localVarSigTok);
			if (!mbReader.Read())
				return new();
			return mbReader.CreateCilBody();
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="reader">A reader positioned at the start of a .NET method body</param>
		/// <param name="method">Use parameters from this method</param>
		public MethodBodyReader(IInstructionOperandResolver opResolver, DataReader reader, MethodDef method)
			: this(opResolver, reader, null, method.Parameters, new GenericParamContext()) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="reader">A reader positioned at the start of a .NET method body</param>
		/// <param name="method">Use parameters from this method</param>
		/// <param name="gpContext">Generic parameter context</param>
		public MethodBodyReader(IInstructionOperandResolver opResolver, DataReader reader, MethodDef method, GenericParamContext gpContext)
			: this(opResolver, reader, null, method.Parameters, gpContext) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="reader">A reader positioned at the start of a .NET method body</param>
		/// <param name="parameters">Method parameters</param>
		public MethodBodyReader(IInstructionOperandResolver opResolver, DataReader reader, IList<Parameter> parameters)
			: this(opResolver, reader, null, parameters, new GenericParamContext()) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="reader">A reader positioned at the start of a .NET method body</param>
		/// <param name="parameters">Method parameters</param>
		/// <param name="gpContext">Generic parameter context</param>
		public MethodBodyReader(IInstructionOperandResolver opResolver, DataReader reader, IList<Parameter> parameters, GenericParamContext gpContext)
			: this(opResolver, reader, null, parameters, gpContext) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="codeReader">A reader positioned at the start of a .NET method body</param>
		/// <param name="ehReader">Exception handler reader or <c>null</c> if exceptions aren't
		/// present or if <paramref name="codeReader"/> contains the exception handlers</param>
		/// <param name="parameters">Method parameters</param>
		public MethodBodyReader(IInstructionOperandResolver opResolver, DataReader codeReader, DataReader? ehReader, IList<Parameter> parameters)
			: this(opResolver, codeReader, ehReader, parameters, new GenericParamContext()) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="codeReader">A reader positioned at the start of a .NET method body</param>
		/// <param name="ehReader">Exception handler reader or <c>null</c> if exceptions aren't
		/// present or if <paramref name="codeReader"/> contains the exception handlers</param>
		/// <param name="parameters">Method parameters</param>
		/// <param name="gpContext">Generic parameter context</param>
		public MethodBodyReader(IInstructionOperandResolver opResolver, DataReader codeReader, DataReader? ehReader, IList<Parameter> parameters, GenericParamContext gpContext)
			: this(opResolver, codeReader, ehReader, parameters, gpContext, null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="codeReader">A reader positioned at the start of a .NET method body</param>
		/// <param name="ehReader">Exception handler reader or <c>null</c> if exceptions aren't
		/// present or if <paramref name="codeReader"/> contains the exception handlers</param>
		/// <param name="parameters">Method parameters</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <param name="context">Module context</param>
		public MethodBodyReader(IInstructionOperandResolver opResolver, DataReader codeReader, DataReader? ehReader, IList<Parameter> parameters, GenericParamContext gpContext, ModuleContext? context)
			: this(opResolver, codeReader, ehReader, parameters, gpContext, context, MethodBodyReaderOptions.None) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="opResolver">The operand resolver</param>
		/// <param name="codeReader">A reader positioned at the start of a .NET method body</param>
		/// <param name="ehReader">Exception handler reader or <c>null</c> if exceptions aren't
		/// present or if <paramref name="codeReader"/> contains the exception handlers</param>
		/// <param name="parameters">Method parameters</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <param name="context">Module context</param>
		/// <param name="options">Options</param>
		public MethodBodyReader(IInstructionOperandResolver opResolver, DataReader codeReader, DataReader? ehReader, IList<Parameter> parameters, GenericParamContext gpContext, ModuleContext? context, MethodBodyReaderOptions options)
			: base(codeReader, parameters, context) {
			this.opResolver = opResolver;
			module = opResolver as ModuleDefMD;
			readLikeMono = module?.IsReadLikeMono == true;
			exceptionsReader = ehReader;
			this.gpContext = gpContext;
			this.options = options;
			noPrefixHasNoOperand = (options & MethodBodyReaderOptions.NoPrefixHasNoOperand) != 0;
			dontReadStargAsStloc = (options & MethodBodyReaderOptions.DontReadStargAsStloc) != 0;
			startOfHeader = uint.MaxValue;
		}

		/// <summary>
		/// Initializes the method header
		/// </summary>
		/// <param name="flags">Header flags, eg. 2 if it's a tiny method</param>
		/// <param name="maxStack">Max stack</param>
		/// <param name="codeSize">Code size</param>
		/// <param name="localVarSigTok">Local variable signature token</param>
		void SetHeader(ushort flags, ushort maxStack, uint codeSize, uint localVarSigTok) {
			hasReadHeader = true;
			this.flags = flags;
			this.maxStack = maxStack;
			this.codeSize = codeSize;
			this.localVarSigTok = localVarSigTok;
		}

		/// <summary>
		/// Reads the method body header, locals, all instructions, and the exception handlers (if any)
		/// </summary>
		/// <returns><c>true</c> if it worked, and <c>false</c> if something failed</returns>
		public bool Read() {
			try {
				if (!ReadHeader())
					return false;
				SetLocals(ReadLocals());
				ReadInstructions();
				ReadExceptionHandlers(out totalBodySize);
				return true;
			}
			catch (Exception ex) when (ex is InvalidMethodException or IOException) {
				return false;
			}
		}

		/// <summary>
		/// Reads the method header
		/// </summary>
		bool ReadHeader() {
			if (hasReadHeader)
				return true;
			hasReadHeader = true;

			startOfHeader = reader.Position;
			byte b = reader.ReadByte();
			switch (b & 7) {
			case 2:
			case 6:
				// Tiny header. [7:2] = code size, max stack is 8, no locals or exception handlers
				flags = 2;
				maxStack = 8;
				codeSize = (uint)(b >> 2);
				localVarSigTok = 0;
				headerSize = 1;
				break;

			case 3:
				// Fat header. Can have locals and exception handlers

				// The 64-bit CLR (DecoderInit) only decodes a fat header if it's 4-byte aligned,
				// else the method gets an empty body (code size 0) and the JIT fails to compile it.
				// The 32-bit CLR doesn't verify it so it's read by default.
				if ((startOfHeader & 3) != 0 && (options & MethodBodyReaderOptions.DontAllowUnalignedFatHeader) != 0)
					return false;
				flags = (ushort)((reader.ReadByte() << 8) | b);
				// Mono ignores the size: the code is always after the 3 dwords
				headerSize = readLikeMono ? (byte)3 : (byte)(flags >> 12);
				maxStack = reader.ReadUInt16();
				codeSize = reader.ReadUInt32();
				localVarSigTok = reader.ReadUInt32();

				// The CLR rejects method bodies in PE files if the header size is less than 3 dwords
				// (CheckILMethod). IL that doesn't come from a PE file (eg. IL set by a profiler) is
				// only decoded by DecoderInit, which allows the code to start inside the method
				// header but doesn't read any extra sections. That's what we do by default.
				if (headerSize < 3) {
					if ((options & MethodBodyReaderOptions.DontAllowCodeInsideFatHeader) != 0)
						return false;
					flags &= 0xFFF7;
				}
				SetPosition(ref reader, (ulong)reader.Position - 12 + headerSize * 4U);
				headerSize *= 4;
				break;

			default:
				return false;
			}

			if ((ulong)reader.Position + codeSize > reader.Length)
				return false;

			return true;
		}

		/// <summary>
		/// Reads the locals
		/// </summary>
		/// <returns>All locals or <c>null</c> if there are none</returns>
		IList<TypeSig>? ReadLocals() {
			var localSig = (opResolver.ResolveToken(localVarSigTok, gpContext) as StandAloneSig)?.LocalSig;
			if (readLikeMono && (localSig is null || localSig.IsInvalid)) {
				localSig = module!.ReadMonoLocalSig(localVarSigTok, gpContext);
				// The module couldn't be written if a type is invalid
				if (localSig is not null && localSig.Locals.Any(a => a.IsInvalid))
					return null;
			}
			return localSig?.Locals;
		}

		/// <summary>
		/// Reads all instructions
		/// </summary>
		void ReadInstructions() => ReadInstructionsNumBytes(codeSize);

		/// <inheritdoc/>
		protected override IField? ReadInlineField(Instruction instr) => opResolver.ResolveToken(reader.ReadUInt32(), gpContext) as IField;

		/// <inheritdoc/>
		protected override IMethod? ReadInlineMethod(Instruction instr) => opResolver.ResolveToken(reader.ReadUInt32(), gpContext) as IMethod;

		/// <inheritdoc/>
		protected override MethodSig? ReadInlineSig(Instruction instr) {
			uint token = reader.ReadUInt32();
			if (opResolver.ResolveToken(token, gpContext) is not StandAloneSig standAloneSig)
				return (opResolver as ITokenResolver2)?.ReadCalliSig(token, gpContext);
			var sig = standAloneSig.MethodSig;
			// The CLR reads it as a method sig even if it has a non-method calling convention
			if (sig is null && standAloneSig is StandAloneSigMD standAloneSigMD)
				sig = standAloneSigMD.ReadCalliSig(gpContext);
			sig?.OriginalToken = standAloneSig.MDToken.Raw;
			return sig;
		}

		/// <inheritdoc/>
		protected override string ReadInlineString(Instruction instr) => opResolver.ReadUserString(reader.ReadUInt32()) ?? string.Empty;

		/// <inheritdoc/>
		protected override ITokenOperand? ReadInlineTok(Instruction instr) => opResolver.ResolveToken(reader.ReadUInt32(), gpContext) as ITokenOperand;

		/// <inheritdoc/>
		protected override ITypeDefOrRef? ReadInlineType(Instruction instr) => opResolver.ResolveToken(reader.ReadUInt32(), gpContext) as ITypeDefOrRef;

		/// <summary>
		/// Reads all exception handlers
		/// </summary>
		void ReadExceptionHandlers(out uint totalBodySize) {
			if ((flags & 8) == 0) {
				totalBodySize = startOfHeader == uint.MaxValue ? 0 : reader.Position - startOfHeader;
				return;
			}
			bool canSaveTotalBodySize;
			DataReader ehReader;
			if (exceptionsReader is not null) {
				canSaveTotalBodySize = false;
				ehReader = exceptionsReader.Value;
			}
			else {
				canSaveTotalBodySize = true;
				ehReader = reader;
				SetPosition(ref ehReader, ((ulong)ehReader.Position + 3) & ~3UL);
			}
			if (readLikeMono)
				SkipToLastMonoHandlerSection(ref ehReader);
			// Only read this one. Any others aren't used.
			byte b = ehReader.ReadByte();
			// Mono only checks the lowest bit of the kind
			if (readLikeMono)
				b &= 0x41;
			if ((b & 0x3F) != 1) {
				totalBodySize = startOfHeader == uint.MaxValue ? 0 : reader.Position - startOfHeader;
				return; // Not exception handler clauses
			}
			if ((b & 0x40) != 0)
				ReadFatExceptionHandlers(ref ehReader);
			else
				ReadSmallExceptionHandlers(ref ehReader);
			if (canSaveTotalBodySize)
				totalBodySize = startOfHeader == uint.MaxValue ? 0 : ehReader.Position - startOfHeader;
			else
				totalBodySize = 0;
		}

		// If the method is at the end of a 4 GB file, a 32-bit position would wrap around to the start of the file
		static void SetPosition(ref DataReader reader, ulong position) {
			if (position > reader.Length)
				throw new InvalidMethodException("The method body ends after the end of the file");
			reader.Position = (uint)position;
		}

		// Mono reads all sections. Those whose kind is an odd number have exception handlers, only the last ones are used.
		// See mono: metadata/metadata.c / parse_section_data()
		static void SkipToLastMonoHandlerSection(ref DataReader ehReader) {
			uint result = ehReader.Position;
			// 64 bits: the size of a section can be 16 MB, and 256 of them would wrap around to the first one (an endless loop)
			for (ulong start = result; start < ehReader.Length;) {
				ehReader.Position = (uint)start;
				byte kind = ehReader.ReadByte();
				bool isFat = (kind & 0x40) != 0;
				if ((kind & 1) != 0)
					result = (uint)start;
				ehReader.Position = (uint)start;
				uint size = isFat ? ehReader.ReadUInt32() >> 8 : (uint)ehReader.ReadUInt16() >> 8;
				if ((kind & 0x80) == 0 || size < 4)
					break;
				start = (start + (isFat ? size : size - 2) + 3) & ~3UL;
			}
			ehReader.Position = result;
		}

		void ReadFatExceptionHandlers(ref DataReader ehReader) {
			ehReader.Position--;
			uint fullCount = (ehReader.ReadUInt32() >> 8) / 24;
			// The CLR only passes the low 16 bits of the count to the JIT (getMethodInfoILMethodHeaderHelper)
			int num = (int)(fullCount & 0xFFFF);
			for (int i = 0; i < num; i++) {
				var eh = new ExceptionHandler(unchecked((ExceptionHandlerType)ehReader.ReadUInt32()));
				uint offs = ehReader.ReadUInt32();
				eh.TryStart = GetInstruction(offs);
				bool valid = TryGetEndInstruction(unchecked(offs + ehReader.ReadUInt32()), out var tryEnd);
				eh.TryEnd = tryEnd;
				offs = ehReader.ReadUInt32();
				eh.HandlerStart = GetInstruction(offs);
				valid &= TryGetEndInstruction(unchecked(offs + ehReader.ReadUInt32()), out var handlerEnd);
				eh.HandlerEnd = handlerEnd;
				if (eh.IsCatch)
					eh.CatchType = opResolver.ResolveToken(ehReader.ReadUInt32(), gpContext) as ITypeDefOrRef;
				else if (eh.IsFilter)
					eh.FilterStart = GetInstruction(ehReader.ReadUInt32());
				else
					ehReader.ReadUInt32();
				if (valid)
					Add(eh);
			}
		}

		void ReadSmallExceptionHandlers(ref DataReader ehReader) {
			int num = (int)((uint)ehReader.ReadByte() / 12);
			// Reserved
			ehReader.ReadUInt16();
			for (int i = 0; i < num; i++) {
				var eh = new ExceptionHandler((ExceptionHandlerType)ehReader.ReadUInt16());
				uint offs = ehReader.ReadUInt16();
				eh.TryStart = GetInstruction(offs);
				bool valid = TryGetEndInstruction(offs + ehReader.ReadByte(), out var tryEnd);
				eh.TryEnd = tryEnd;
				offs = ehReader.ReadUInt16();
				eh.HandlerStart = GetInstruction(offs);
				valid &= TryGetEndInstruction(offs + ehReader.ReadByte(), out var handlerEnd);
				eh.HandlerEnd = handlerEnd;
				if (eh.IsCatch)
					eh.CatchType = opResolver.ResolveToken(ehReader.ReadUInt32(), gpContext) as ITypeDefOrRef;
				else if (eh.IsFilter)
					eh.FilterStart = GetInstruction(ehReader.ReadUInt32());
				else
					ehReader.ReadUInt32();
				if (valid)
					Add(eh);
			}
		}

		// The end of a try block or a handler is an instruction or the end of the code (null). Another offset (inside an
		// instruction or after the code) makes the handler invalid (the JIT rejects it): it's not "the end of the method".
		bool TryGetEndInstruction(uint offset, out Instruction? instr) {
			instr = GetInstruction(offset);
			if (instr is not null)
				return true;
			var instructions = this.instructions;
			uint end = 0;
			if (instructions.Count != 0) {
				var last = instructions[instructions.Count - 1];
				end = last.Offset + (uint)last.GetSize();
			}
			return offset == end;
		}

		// true if it's the body of the method that has the parameters, and it's read from the method's RVA in the file
		internal bool IsOriginalBody { get; set; }

		private protected override int? GetParameterCountOfCode() {
			if (Parameters is not ParameterList { Method: MethodDefMD method } || method.ReaderModule != module)
				return base.GetParameterCountOfCode();
			// The user could've added or removed parameters before the body is read, and it still has the old indexes. If it's
			// code that the user has, it's not known which parameters it uses.
			var count = method.GetOriginalParameterCount();
			return IsOriginalBody || count == Parameters.Count ? count : null;
		}

		bool HasLocalloc() {
			var instructions = this.instructions;
			for (int i = 0; i < instructions.Count; i++) {
				if (instructions[i].OpCode.Code == Code.Localloc)
					return true;
			}
			return false;
		}

		/// <summary>
		/// Creates a CIL body. Must be called after <see cref="Read()"/>, and can only be
		/// called once.
		/// </summary>
		/// <returns>A new <see cref="CilBody"/> instance</returns>
		public CilBody CreateCilBody() {
			// A tiny header has no init locals bit, so the CLR never zeros locals or localloc memory.
			// A tiny method has no locals, so the bit only matters if it has a localloc instruction.
			// Without one, it's set so locals that are later added to the method get initialized.
			bool initLocals = flags == 2 ? !HasLocalloc() : (flags & 0x10) != 0;
			var cilBody = new CilBody(initLocals, instructions, exceptionHandlers, locals);
			cilBody.HeaderSize = headerSize;
			cilBody.MaxStack = maxStack;
			cilBody.LocalVarSigTok = localVarSigTok;
			cilBody.MetadataBodySize = totalBodySize;
			instructions = Array2.Empty<Instruction>();
			exceptionHandlers = Array2.Empty<ExceptionHandler>();
			locals = Array2.Empty<Local>();
			return cilBody;
		}
	}
}
