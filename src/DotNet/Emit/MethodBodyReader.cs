// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using dnlib.DotNet.Writer;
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
		/// Don't read a <c>starg</c> or <c>ldarg</c> instruction that uses a local variable as <c>stloc</c> or <c>ldloc</c>:
		/// the operand of <c>starg</c>, <c>starg.s</c>, <c>ldarg</c> and <c>ldarg.s</c> is <c>null</c>. By default,
		/// <c>starg</c> with the index <c>number of parameters + N</c> is read as <c>stloc N</c> if that local exists, because the CLR's JIT doesn't check the index and stores to that local.
		/// <c>ldarg</c> is read as <c>ldloc N</c>: the x86 JIT of .NET Framework 2.0-3.5 doesn't check its index.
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
		// Handlers that only some runtimes use, or null if there are none
		HashSet<ExceptionHandler>? uncommonHandlers;
		bool isUncommonSection;
		readonly GenericParamContext gpContext;
		readonly MethodBodyReaderOptions options;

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
				return new CilBody();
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
				return new CilBody();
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
				RemoveInvalidUncommonHandlers();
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
				reader.Position = reader.Position - 12 + headerSize * 4U;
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
			if (localSig is null || localSig.IsInvalid) {
				localSig = module?.ReadLocalSig(localVarSigTok, gpContext);
				if (localSig is null || !SignatureChecker.IsValid(localSig))
					return null;
			}
			return localSig.Locals;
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
				ehReader.Position = (ehReader.Position + 3) & ~3U;
			}
			if (readLikeMono)
				ReadMonoSections(ref ehReader);
			else {
				// Only read the first one. Any others aren't used.
				byte b = ehReader.ReadByte();
				if ((b & 0x3F) != 1) {
					totalBodySize = startOfHeader == uint.MaxValue ? 0 : reader.Position - startOfHeader;
					return; // Not exception handler clauses
				}
				if ((b & 0x40) != 0)
					ReadFatExceptionHandlers(ref ehReader);
				else
					ReadSmallExceptionHandlers(ref ehReader);
			}
			if (canSaveTotalBodySize)
				totalBodySize = startOfHeader == uint.MaxValue ? 0 : ehReader.Position - startOfHeader;
			else
				totalBodySize = 0;
		}

		// Mono reads all sections. Those whose kind is an odd number have exception handlers, only the last ones are used.
		// See mono: metadata/metadata.c / parse_section_data()
		void ReadMonoSections(ref DataReader ehReader) {
			for (bool isFirst = true; ; isFirst = false) {
				uint start = ehReader.Position;
				byte kind = ehReader.ReadByte();
				// Other runtimes don't use these handlers
				isUncommonSection = !isFirst || (kind & 0x3F) != 1 || (flags >> 12) != 3;
				bool isFat = (kind & 0x40) != 0;
				ehReader.Position = start;
				uint size = isFat ? ehReader.ReadUInt32() >> 8 : (uint)ehReader.ReadUInt16() >> 8;
				if ((kind & 1) != 0) {
					exceptionHandlers.Clear();
					ehReader.Position = start + 1;
					if (isFat)
						ReadFatExceptionHandlers(ref ehReader);
					else
						ReadSmallExceptionHandlers(ref ehReader);
				}
				// The size includes the header (4 bytes), Mono reads invalid memory if it's less than that
				if ((kind & 0x80) == 0 || size < 4)
					return;
				uint next = (start + (isFat ? size : size - 2) + 3) & ~3U;
				if (next >= ehReader.Length)
					return;
				ehReader.Position = next;
			}
		}

		void ReadFatExceptionHandlers(ref DataReader ehReader) {
			ehReader.Position--;
			uint fullCount = (ehReader.ReadUInt32() >> 8) / 24;
			// The CLR only passes the low 16 bits of the count to the JIT (getMethodInfoILMethodHeaderHelper), Mono uses all
			// bits. More than 0xFFFF handlers can't be written.
			int num = (int)(readLikeMono ? Math.Min(fullCount, 0xFFFF) : fullCount & 0xFFFF);
			for (int i = 0; i < num; i++) {
				var eh = new ExceptionHandler(unchecked((ExceptionHandlerType)ehReader.ReadUInt32()));
				uint offs = ehReader.ReadUInt32();
				eh.TryStart = GetInstruction(offs);
				bool isUncommon = false;
				bool valid = TryGetEndInstruction(unchecked(offs + ehReader.ReadUInt32()), out var tryEnd, ref isUncommon);
				eh.TryEnd = tryEnd;
				offs = ehReader.ReadUInt32();
				eh.HandlerStart = GetInstruction(offs);
				valid &= TryGetEndInstruction(unchecked(offs + ehReader.ReadUInt32()), out var handlerEnd, ref isUncommon);
				eh.HandlerEnd = handlerEnd;
				if (eh.IsCatch)
					eh.CatchType = opResolver.ResolveToken(ehReader.ReadUInt32(), gpContext) as ITypeDefOrRef;
				else if (eh.IsFilter)
					eh.FilterStart = GetInstruction(ehReader.ReadUInt32());
				else
					ehReader.ReadUInt32();
				if (valid)
					Add(eh, isUncommon);
			}
		}

		void ReadSmallExceptionHandlers(ref DataReader ehReader) {
			int num = (int)((uint)ehReader.ReadByte() / 12);
			ehReader.Position += 2;
			for (int i = 0; i < num; i++) {
				var eh = new ExceptionHandler((ExceptionHandlerType)ehReader.ReadUInt16());
				uint offs = ehReader.ReadUInt16();
				eh.TryStart = GetInstruction(offs);
				bool isUncommon = false;
				bool valid = TryGetEndInstruction(offs + ehReader.ReadByte(), out var tryEnd, ref isUncommon);
				eh.TryEnd = tryEnd;
				offs = ehReader.ReadUInt16();
				eh.HandlerStart = GetInstruction(offs);
				valid &= TryGetEndInstruction(offs + ehReader.ReadByte(), out var handlerEnd, ref isUncommon);
				eh.HandlerEnd = handlerEnd;
				if (eh.IsCatch)
					eh.CatchType = opResolver.ResolveToken(ehReader.ReadUInt32(), gpContext) as ITypeDefOrRef;
				else if (eh.IsFilter)
					eh.FilterStart = GetInstruction(ehReader.ReadUInt32());
				else
					ehReader.ReadUInt32();
				if (valid)
					Add(eh, isUncommon);
			}
		}

		// The end of a try block or a handler is an instruction or the end of the code (null). If it's inside an instruction,
		// it's the end of that instruction. An end after the code makes the handler invalid (the JIT rejects it): it's not
		// "the end of the method". Mono doesn't check it.
		bool TryGetEndInstruction(uint offset, out Instruction? instr, ref bool isUncommon) {
			instr = GetInstructionAtOrAfter(offset);
			uint end = GetOffset(instr);
			if (offset != end)
				isUncommon = true;
			return readLikeMono || offset <= end;
		}

		void Add(ExceptionHandler eh, bool isUncommon) {
			if (Add(eh) && (isUncommon || isUncommonSection || (readLikeMono && OverlapsTryBlock(eh))))
				(uncommonHandlers ??= []).Add(eh);
		}

		// Most runtimes reject a method with an uncommon handler, and obfuscators can add such handlers that don't make any
		// sense. The module must still be writable: they're left out if the writer would report an error because of them.
		void RemoveInvalidUncommonHandlers() {
			if (uncommonHandlers is null)
				return;
			var removed = new HashSet<ExceptionHandler>();
			foreach (var eh in uncommonHandlers) {
				if (eh.IsCatch && !SignatureChecker.IsValid(eh.CatchType))
					removed.Add(eh);
			}
			if (!CanCalculateMaxStack(removed)) {
				var allRemoved = new HashSet<ExceptionHandler>(removed);
				allRemoved.UnionWith(uncommonHandlers);
				// If the max stack can't be calculated without them either, they're not the reason
				if (CanCalculateMaxStack(allRemoved)) {
					// Add them one by one, but not if there are too many: every one needs a new calculation
					int maxCalculations = instructions.Count + exceptionHandlers.Count < 5000 ? 32 : 4;
					foreach (var eh in exceptionHandlers) {
						if (removed.Contains(eh) || !allRemoved.Remove(eh))
							continue;
						if (--maxCalculations < 0 || !CanCalculateMaxStack(allRemoved))
							allRemoved.Add(eh);
					}
					removed = allRemoved;
				}
			}
			if (removed.Count != 0)
				exceptionHandlers = GetHandlers(removed);
		}

		bool CanCalculateMaxStack(HashSet<ExceptionHandler> removed) => MaxStackCalculator.GetMaxStack(instructions, GetHandlers(removed), out _);

		List<ExceptionHandler> GetHandlers(HashSet<ExceptionHandler> removed) {
			var handlers = new List<ExceptionHandler>(exceptionHandlers.Count);
			foreach (var eh in exceptionHandlers) {
				if (!removed.Contains(eh))
					handlers.Add(eh);
			}
			return handlers;
		}

		// Checks if the writer can write a type or a signature without an error. It's only used for data that most runtimes
		// reject: it's ignored if it's not valid, or the module couldn't be written.
		sealed class SignatureChecker : ISignatureWriterHelper {
			const int MaxTypeSpecs = 1000;
			const int MaxScopes = 1000;
			const int MaxDepth = 100;
			bool isInvalid;
			int typeSpecs;
			int depth;

			public static bool IsValid(ITypeDefOrRef? type) {
				var checker = new SignatureChecker();
				checker.Check(type);
				return !checker.isInvalid;
			}

			public static bool IsValid(CallingConventionSig sig) {
				var checker = new SignatureChecker();
				SignatureWriter.Write(checker, sig);
				return !checker.isInvalid;
			}

			void Check(ITypeDefOrRef? type) {
				if (isInvalid)
					return;
				if (type is null || type.IsInvalid()) {
					isInvalid = true;
					return;
				}
				if (type is TypeSpec typeSpec) {
					// It can contain itself
					if (++typeSpecs > MaxTypeSpecs || ++depth > MaxDepth)
						isInvalid = true;
					else
						SignatureWriter.Write(this, typeSpec.TypeSig);
					depth--;
				}
				// The scopes can be an infinite loop
				int scopes = 0;
				for (var scope = type as TypeRef; scope is not null; scope = scope.ResolutionScope as TypeRef) {
					if (++scopes > MaxScopes) {
						isInvalid = true;
						return;
					}
				}
			}

			uint ISignatureWriterHelper.ToEncodedToken(ITypeDefOrRef typeDefOrRef) {
				Check(typeDefOrRef);
				return 0;
			}

			void IWriterError.Error(string message) => isInvalid = true;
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
