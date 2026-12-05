// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using SR = System.Reflection;
using System.Reflection.Emit;
using System.IO;
using dnlib.DotNet.MD;
using dnlib.IO;

namespace dnlib.DotNet.Emit {
	/// <summary>
	/// <see cref="DynamicMethodBodyReader"/> options
	/// </summary>
	[Flags]
	public enum DynamicMethodBodyReaderOptions {
		/// <summary>
		/// No option is enabled
		/// </summary>
		None                        = 0,

		/// <summary>
		/// Some fields/methods have an unknown declaring type and don't have a context with
		/// that information. If this is enabled, the reader will try to guess it but it doesn't
		/// always work. If you get an <see cref="ArgumentException"/>, try enabling this option.
		/// <para>
		/// This happens when the dynamic method's IL was created with
		/// <c>DynamicILInfo.GetTokenFor(RuntimeFieldHandle)</c> or <c>DynamicILInfo.GetTokenFor(RuntimeMethodHandle)</c>
		/// instead of the overloads that also take a <see cref="RuntimeTypeHandle"/> context (eg. because older
		/// .NET Framework versions don't have them) and the field/method is declared in a generic type.
		/// The runtime doesn't need the declaring type to execute the method, but it's needed to get the
		/// <see cref="System.Reflection.FieldInfo"/>/<see cref="System.Reflection.MethodBase"/>.
		/// </para>
		/// </summary>
		GuessDeclaringType          = 0x00000001,

		/// <summary>
		/// Use <see cref="GuessDeclaringType"/> instead
		/// </summary>
		[Obsolete("Use " + nameof(GuessDeclaringType) + " instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		UnknownDeclaringType        = GuessDeclaringType,
	}

	/// <summary>
	/// Reads code from a DynamicMethod
	/// </summary>
	[RequiresUnreferencedCode("Reads private fields of runtime types (eg. DynamicResolver) which can be removed by trimming")]
	[RequiresDynamicCode("Some type handles are converted to types by emitting code in a dynamic assembly")]
	public class DynamicMethodBodyReader : MethodBodyReaderBase, ISignatureReaderHelper {
		static readonly ReflectionFieldInfo rtdmOwnerFieldInfo = new ReflectionFieldInfo("m_owner");
		static readonly ReflectionFieldInfo dmResolverFieldInfo = new ReflectionFieldInfo("m_resolver", "_resolver");
		static readonly ReflectionFieldInfo rslvCodeFieldInfo = new ReflectionFieldInfo("m_code");
		static readonly ReflectionFieldInfo rslvDynamicScopeFieldInfo = new ReflectionFieldInfo("m_scope");
		static readonly ReflectionFieldInfo rslvMethodFieldInfo = new ReflectionFieldInfo("m_method");
		static readonly ReflectionFieldInfo rslvLocalsFieldInfo = new ReflectionFieldInfo("m_localSignature");
		static readonly ReflectionFieldInfo rslvMaxStackFieldInfo = new ReflectionFieldInfo("m_stackSize");
		static readonly ReflectionFieldInfo rslvExceptionsFieldInfo = new ReflectionFieldInfo("m_exceptions");
		static readonly ReflectionFieldInfo rslvExceptionHeaderFieldInfo = new ReflectionFieldInfo("m_exceptionHeader");
		static readonly ReflectionFieldInfo scopeTokensFieldInfo = new ReflectionFieldInfo("m_tokens");
		static readonly ReflectionFieldInfo gfiFieldHandleFieldInfo = new ReflectionFieldInfo("m_field", "m_fieldHandle");
		static readonly ReflectionFieldInfo gfiContextFieldInfo = new ReflectionFieldInfo("m_context");
		static readonly ReflectionFieldInfo gmiMethodHandleFieldInfo = new ReflectionFieldInfo("m_method", "m_methodHandle");
		static readonly ReflectionFieldInfo gmiContextFieldInfo = new ReflectionFieldInfo("m_context");
		static readonly ReflectionFieldInfo ehCatchAddrFieldInfo = new ReflectionFieldInfo("m_catchAddr");
		static readonly ReflectionFieldInfo ehCatchClassFieldInfo = new ReflectionFieldInfo("m_catchClass");
		static readonly ReflectionFieldInfo ehCatchEndAddrFieldInfo = new ReflectionFieldInfo("m_catchEndAddr");
		static readonly ReflectionFieldInfo ehFilterAddrFieldInfo = new ReflectionFieldInfo("m_filterAddr");
		static readonly ReflectionFieldInfo ehCurrentCatchFieldInfo = new ReflectionFieldInfo("m_currentCatch");
		static readonly ReflectionFieldInfo ehTypeFieldInfo = new ReflectionFieldInfo("m_type");
		static readonly ReflectionFieldInfo ehStartAddrFieldInfo = new ReflectionFieldInfo("m_startAddr");
		static readonly ReflectionFieldInfo ehEndAddrFieldInfo = new ReflectionFieldInfo("m_endAddr");
		static readonly ReflectionFieldInfo ehEndFinallyFieldInfo = new ReflectionFieldInfo("m_endFinally");
		static readonly ReflectionFieldInfo vamMethodFieldInfo = new ReflectionFieldInfo("m_method");
		static readonly ReflectionFieldInfo vamDynamicMethodFieldInfo = new ReflectionFieldInfo("m_dynamicMethod");
		static readonly ReflectionFieldInfo vamSignatureFieldInfo = new ReflectionFieldInfo("m_signature");
		static readonly ReflectionFieldInfo dmDynamicILInfoFieldInfo = new ReflectionFieldInfo("m_DynamicILInfo", "_dynamicILInfo");
		static readonly ReflectionFieldInfo dynILInfoMaxStackFieldInfo = new ReflectionFieldInfo("m_maxStackSize");

		readonly ModuleDef module;
		readonly Importer importer;
		readonly GenericParamContext gpContext;
		readonly MethodDef method;
		readonly int codeSize;
		readonly int maxStack;
		readonly bool initLocals;
		readonly List<object?> tokens;
		readonly IList<object>? ehInfos;
		readonly byte[]? ehHeader;
		readonly string? methodName;
		readonly DynamicMethodBodyReaderOptions options;

		class ReflectionFieldInfo {
			// The instances are static and some of them are used with more than one type (eg. "m_code" is a field
			// of DynamicResolver and of DynamicILInfo), so the field is cached together with its type. It's replaced
			// with one write so other threads never see a field of another type.
			sealed class CachedField {
				public readonly Type Type;
				public readonly SR.FieldInfo? FieldInfo;
				public CachedField(Type type, SR.FieldInfo? fieldInfo) {
					Type = type;
					FieldInfo = fieldInfo;
				}
			}

			volatile CachedField? cachedField;
			readonly string fieldName1;
			readonly string? fieldName2;

			public ReflectionFieldInfo(string fieldName) => fieldName1 = fieldName;

			public ReflectionFieldInfo(string fieldName1, string fieldName2) {
				this.fieldName1 = fieldName1;
				this.fieldName2 = fieldName2;
			}

			public object? Read(object instance) {
				var fieldInfo = GetField(instance.GetType());
				if (fieldInfo is null)
					throw new Exception($"Couldn't find field '{fieldName1}' or '{fieldName2}'");

				return fieldInfo.GetValue(instance);
			}

			public bool Exists(object instance) => GetField(instance.GetType()) is not null;

			[UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Only used by DynamicMethodBodyReader which has [RequiresUnreferencedCode]")]
			SR.FieldInfo? GetField(Type type) {
				var cached = cachedField;
				if (cached is not null && cached.Type == type)
					return cached.FieldInfo;

				const SR.BindingFlags flags = SR.BindingFlags.Instance | SR.BindingFlags.Public | SR.BindingFlags.NonPublic;
				var fieldInfo = type.GetField(fieldName1, flags);
				if (fieldInfo is null && fieldName2 is not null)
					fieldInfo = type.GetField(fieldName2, flags);
				cachedField = new CachedField(type, fieldInfo);
				return fieldInfo;
			}
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">Module that will own the method body</param>
		/// <param name="obj">This can be one of several supported types: the delegate instance
		/// created by DynamicMethod.CreateDelegate(), a DynamicMethod instance, a RTDynamicMethod
		/// instance or a DynamicResolver instance.</param>
		public DynamicMethodBodyReader(ModuleDef module, object obj)
			: this(module, obj, new GenericParamContext()) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">Module that will own the method body</param>
		/// <param name="obj">This can be one of several supported types: the delegate instance
		/// created by DynamicMethod.CreateDelegate(), a DynamicMethod instance, a RTDynamicMethod
		/// instance or a DynamicResolver instance.</param>
		/// <param name="gpContext">Generic parameter context</param>
		public DynamicMethodBodyReader(ModuleDef module, object obj, GenericParamContext gpContext)
			: this(module, obj, new Importer(module, ImporterOptions.TryToUseDefs, gpContext), DynamicMethodBodyReaderOptions.None) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">Module that will own the method body</param>
		/// <param name="obj">This can be one of several supported types: the delegate instance
		/// created by DynamicMethod.CreateDelegate(), a DynamicMethod instance, a RTDynamicMethod
		/// instance or a DynamicResolver instance.</param>
		/// <param name="importer">Importer</param>
		public DynamicMethodBodyReader(ModuleDef module, object obj, Importer importer)
			: this(module, obj, importer, DynamicMethodBodyReaderOptions.None) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">Module that will own the method body</param>
		/// <param name="obj">This can be one of several supported types: the delegate instance
		/// created by DynamicMethod.CreateDelegate(), a DynamicMethod instance, a RTDynamicMethod
		/// instance or a DynamicResolver instance.</param>
		/// <param name="importer">Importer</param>
		/// <param name="options">Options</param>
		public DynamicMethodBodyReader(ModuleDef module, object obj, Importer importer, DynamicMethodBodyReaderOptions options)
			: base(module.Context) {
			this.module = module;
			this.importer = importer;
			this.options = options;
			gpContext = importer.gpContext;
			methodName = null;

			if (obj is null)
				throw new ArgumentNullException(nameof(obj));

			if (obj is Delegate del) {
				obj = del.Method;
				if (obj is null)
					throw new Exception("Delegate.Method is null");
			}

			if (obj.GetType().ToString() == "System.Reflection.Emit.DynamicMethod+RTDynamicMethod") {
				obj = rtdmOwnerFieldInfo.Read(obj) as DynamicMethod ?? throw new Exception("RTDynamicMethod.m_owner is null or invalid");
			}

			if (obj is DynamicMethod dynMethod) {
				methodName = dynMethod.Name;
				obj = dmResolverFieldInfo.Read(obj) ?? dmDynamicILInfoFieldInfo.Read(obj) ?? throw new Exception("No resolver found");
			}

			string objTypeName = obj.GetType().ToString();
			bool isILInfo = objTypeName == "System.Reflection.Emit.DynamicILInfo";
			if (objTypeName != "System.Reflection.Emit.DynamicResolver" && !isILInfo)
				throw new Exception("Couldn't find DynamicResolver or DynamicILInfo");

			var code = rslvCodeFieldInfo.Read(obj) as byte[];
			if (code is null)
				throw new Exception("No code");
			codeSize = code.Length;
			var delMethod = rslvMethodFieldInfo.Read(obj) as DynamicMethod;
			if (delMethod is null)
				throw new Exception("No method");
			initLocals = delMethod.InitLocals;
			maxStack = isILInfo ? (int)dynILInfoMaxStackFieldInfo.Read(obj)! : (int)rslvMaxStackFieldInfo.Read(obj)!;

			var scope = rslvDynamicScopeFieldInfo.Read(obj);
			if (scope is null)
				throw new Exception("No scope");
			var tokensList = scopeTokensFieldInfo.Read(scope) as System.Collections.IList;
			if (tokensList is null)
				throw new Exception("No tokens");
			tokens = new List<object?>(tokensList.Count);
			for (int i = 0; i < tokensList.Count; i++)
				tokens.Add(tokensList[i]);

			if (isILInfo)
				ehHeader = rslvExceptionsFieldInfo.Read(obj) as byte[];
			else {
				ehInfos = (IList<object>?)rslvExceptionsFieldInfo.Read(obj);
				ehHeader = rslvExceptionHeaderFieldInfo.Read(obj) as byte[];
			}

			UpdateLocals(rslvLocalsFieldInfo.Read(obj) as byte[]);
			reader = ByteArrayDataReaderFactory.CreateReader(code);
			method = CreateMethodDef(delMethod);
			parameters = method.Parameters;
		}

		class ExceptionInfo {
			public int[] CatchAddr = null!;
			public Type[] CatchClass = null!;
			public int[] CatchEndAddr = null!;
			public int[]? FilterAddr;
			public int CurrentCatch;
			public int[] Type = null!;
			public int StartAddr;
			public int EndAddr;
			public int EndFinally;
		}

		static List<ExceptionInfo> CreateExceptionInfos(IList<object>? ehInfos) {
			if (ehInfos is null)
				return new List<ExceptionInfo>();

			var infos = new List<ExceptionInfo>(ehInfos.Count);

			int count = ehInfos.Count;
			for (int i = 0; i < count; i++) {
				var ehInfo = ehInfos[i];
				var eh = new ExceptionInfo {
					CatchAddr = (int[])ehCatchAddrFieldInfo.Read(ehInfo)!,
					CatchClass = (Type[])ehCatchClassFieldInfo.Read(ehInfo)!,
					CatchEndAddr = (int[])ehCatchEndAddrFieldInfo.Read(ehInfo)!,
					FilterAddr = ehFilterAddrFieldInfo.Exists(ehInfo) ? ehFilterAddrFieldInfo.Read(ehInfo) as int[] : null,
					CurrentCatch = (int)ehCurrentCatchFieldInfo.Read(ehInfo)!,
					Type = (int[])ehTypeFieldInfo.Read(ehInfo)!,
					StartAddr = (int)ehStartAddrFieldInfo.Read(ehInfo)!,
					EndAddr = (int)ehEndAddrFieldInfo.Read(ehInfo)!,
					EndFinally = (int)ehEndFinallyFieldInfo.Read(ehInfo)!,
				};
				infos.Add(eh);
			}

			return infos;
		}

		void UpdateLocals(byte[]? localsSig) {
			if (localsSig is null || localsSig.Length == 0)
				return;

			var sig = SignatureReader.ReadSig(this, module.CorLibTypes, localsSig, gpContext) as LocalSig;
			if (sig is null)
				return;

			var sigLocals = sig.Locals;
			int count = sigLocals.Count;
			for (int i = 0; i < count; i++)
				locals.Add(new Local(sigLocals[i]));
		}

		MethodDef CreateMethodDef(SR.MethodBase delMethod) {
			bool isStatic = true;
			var method = new MethodDefUser();

			var retType = GetReturnType(delMethod);
			var pms = GetParameters(delMethod);
			if (isStatic)
				method.MethodSig = MethodSig.CreateStatic(retType, pms.ToArray());
			else
				method.MethodSig = MethodSig.CreateInstance(retType, pms.ToArray());

			method.Parameters.UpdateParameterTypes();
			method.ImplAttributes = MethodImplAttributes.IL;
			method.Attributes = MethodAttributes.PrivateScope;
			if (isStatic)
				method.Attributes |= MethodAttributes.Static;

			return module.UpdateRowId(method);
		}

		TypeSig? GetReturnType(SR.MethodBase mb) {
			if (mb is SR.MethodInfo mi)
				return importer.ImportAsTypeSigOrNull(mi.ReturnType);
			return module.CorLibTypes.Void;
		}

		List<TypeSig> GetParameters(SR.MethodBase delMethod) {
			var pms = new List<TypeSig>();
			foreach (var param in delMethod.GetParameters())
				pms.Add(InvalidTypeSig.IfNull(importer.ImportAsTypeSigOrNull(param.ParameterType)));
			return pms;
		}

		/// <summary>
		/// Reads the code
		/// </summary>
		/// <returns></returns>
		public bool Read() {
			ReadInstructionsNumBytes((uint)codeSize);
			CreateExceptionHandlers();

			return true;
		}

		void CreateExceptionHandlers() {
			if (ehHeader is not null) {
				if (ehHeader.Length < 4)
					return;
				var reader = new BinaryReader(new MemoryStream(ehHeader));
				byte b = reader.ReadByte();
				if ((b & 0x40) == 0) { // DynamicResolver only checks bit 6
									   // Calculate num ehs exactly the same way that DynamicResolver does
					int numHandlers = (ushort)((reader.ReadByte() - 2) / 12);
					reader.ReadUInt16();
					for (int i = 0; i < numHandlers; i++) {
						if (reader.BaseStream.Position + 12 > reader.BaseStream.Length)
							break;
						var eh = new ExceptionHandler();
						eh.HandlerType = (ExceptionHandlerType)reader.ReadUInt16();
						int offs = reader.ReadUInt16();
						eh.TryStart = GetInstructionOrThrow((uint)offs);
						eh.TryEnd = GetInstruction((uint)(reader.ReadByte() + offs));
						offs = reader.ReadUInt16();
						eh.HandlerStart = GetInstructionOrThrow((uint)offs);
						eh.HandlerEnd = GetInstruction((uint)(reader.ReadByte() + offs));

						if (eh.IsCatch)
							eh.CatchType = ReadToken(reader.ReadUInt32()) as ITypeDefOrRef;
						else if (eh.IsFilter)
							eh.FilterStart = GetInstruction(reader.ReadUInt32());
						else
							reader.ReadUInt32();

						exceptionHandlers.Add(eh);
					}
				}
				else {
					reader.BaseStream.Position--;
					int numHandlers = (ushort)(((reader.ReadUInt32() >> 8) - 4) / 24);
					for (int i = 0; i < numHandlers; i++) {
						if (reader.BaseStream.Position + 24 > reader.BaseStream.Length)
							break;
						var eh = new ExceptionHandler();
						eh.HandlerType = (ExceptionHandlerType)reader.ReadUInt32();
						var offs = reader.ReadUInt32();
						eh.TryStart = GetInstructionOrThrow((uint)offs);
						eh.TryEnd = GetInstruction((uint)(reader.ReadUInt32() + offs));
						offs = reader.ReadUInt32();
						eh.HandlerStart = GetInstructionOrThrow((uint)offs);
						eh.HandlerEnd = GetInstruction((uint)(reader.ReadUInt32() + offs));

						if (eh.IsCatch)
							eh.CatchType = ReadToken(reader.ReadUInt32()) as ITypeDefOrRef;
						else if (eh.IsFilter)
							eh.FilterStart = GetInstruction(reader.ReadUInt32());
						else
							reader.ReadUInt32();

						exceptionHandlers.Add(eh);
					}
				}
			}
			else if (ehInfos is not null) {
				foreach (var ehInfo in CreateExceptionInfos(ehInfos)) {
					var tryStart = GetInstructionOrThrow((uint)ehInfo.StartAddr);
					var tryEnd = GetInstruction((uint)ehInfo.EndAddr);
					var endFinally = ehInfo.EndFinally < 0 ? null : GetInstruction((uint)ehInfo.EndFinally);
					for (int i = 0; i < ehInfo.CurrentCatch; i++) {
						var eh = new ExceptionHandler();
						eh.HandlerType = (ExceptionHandlerType)ehInfo.Type[i];
						eh.TryStart = tryStart;
						eh.TryEnd = eh.IsFinally ? endFinally : tryEnd;
						// .NET Framework's DynamicMethod.ILGenerator doesn't support filters, .NET does. The filter's
						// offset is in m_filterAddr (a catch handler's class token is stored there too).
						eh.FilterStart = eh.IsFilter && ehInfo.FilterAddr is int[] filterAddr && (uint)i < (uint)filterAddr.Length ? GetInstruction((uint)filterAddr[i]) : null;
						eh.HandlerStart = GetInstructionOrThrow((uint)ehInfo.CatchAddr[i]);
						eh.HandlerEnd = GetInstruction((uint)ehInfo.CatchEndAddr[i]);
						eh.CatchType = importer.ImportAsOperandOrNull(ehInfo.CatchClass[i]);
						exceptionHandlers.Add(eh);
					}
				}
			}
		}

		/// <summary>
		/// Returns the created method. Must be called after <see cref="Read()"/>.
		/// </summary>
		/// <returns>A new <see cref="CilBody"/> instance</returns>
		public MethodDef GetMethod() {
			var cilBody = new CilBody(initLocals, instructions, exceptionHandlers, locals);
			cilBody.MaxStack = (ushort)Math.Min(maxStack, ushort.MaxValue);
			instructions = Array2.Empty<Instruction>();
			exceptionHandlers = Array2.Empty<ExceptionHandler>();
			locals = Array2.Empty<Local>();
			method.Body = cilBody;
			method.Name = methodName;
			return method;
		}

		/// <inheritdoc/>
		protected override IField? ReadInlineField(Instruction instr) => ReadToken(reader.ReadUInt32()) as IField;

		/// <inheritdoc/>
		protected override IMethod? ReadInlineMethod(Instruction instr) => ReadToken(reader.ReadUInt32()) as IMethod;

		/// <inheritdoc/>
		protected override MethodSig? ReadInlineSig(Instruction instr) {
			uint token = reader.ReadUInt32();
			if (ReadToken(token) is MethodSig sig)
				return sig;
			// The CLR reads it as a method sig even if it has a non-method calling convention
			if ((token >> 24) == 0x11 && Resolve(token & 0x00FFFFFF) is byte[] sigData)
				return SignatureReader.ReadCalliSig(this, module.CorLibTypes, sigData, gpContext);
			return null;
		}

		/// <inheritdoc/>
		protected override string ReadInlineString(Instruction instr) => ReadToken(reader.ReadUInt32()) as string ?? string.Empty;

		/// <inheritdoc/>
		// Reflection returns the same Type for typeof(My<>) and typeof(My<T>) (inside My<T>) so we can't know which
		// one it is. Importer.ImportAsOperandOrNull() returns My<T> which is much more common (and is the only one used
		// by the compiler for ldtoken method/field, eg. expression trees).
		protected override ITokenOperand? ReadInlineTok(Instruction instr) => ReadToken(reader.ReadUInt32()) as ITokenOperand;

		/// <inheritdoc/>
		protected override ITypeDefOrRef? ReadInlineType(Instruction instr) => ReadToken(reader.ReadUInt32()) as ITypeDefOrRef;

		object? ReadToken(uint token) {
			uint rid = token & 0x00FFFFFF;
			switch (token >> 24) {
			case 0x02:
				return ImportType(rid);

			case 0x04:
				return ImportField(rid);

			case 0x06:
			case 0x0A:
				return ImportMethod(rid);

			case 0x11:
				return ImportSignature(rid);

			case 0x70:
				return Resolve(rid) as string;

			default:
				return null;
			}
		}

		IMethod? ImportMethod(uint rid) {
			var obj = Resolve(rid);
			if (obj is null)
				return null;

			if (obj is RuntimeMethodHandle) {
				if ((options & DynamicMethodBodyReaderOptions.GuessDeclaringType) != 0) {
					// Sometimes it's a generic type but obj != `GenericMethodInfo`, so pass in 'default' and the
					// runtime will try to figure out the declaring type. https://github.com/0xd4d/dnlib/issues/298
					return importer.ImportAsOperandOrNull(SR.MethodBase.GetMethodFromHandle((RuntimeMethodHandle)obj, default));
				}
				else
					return importer.ImportAsOperandOrNull(SR.MethodBase.GetMethodFromHandle((RuntimeMethodHandle)obj));
			}

			if (obj.GetType().ToString() == "System.Reflection.Emit.GenericMethodInfo") {
				var context = (RuntimeTypeHandle)gmiContextFieldInfo.Read(obj)!;
				var method = SR.MethodBase.GetMethodFromHandle((RuntimeMethodHandle)gmiMethodHandleFieldInfo.Read(obj)!, context);
				return importer.ImportAsOperandOrNull(method);
			}

			if (obj.GetType().ToString() == "System.Reflection.Emit.VarArgMethod") {
				var method = GetVarArgMethod(obj);
				if (!(method is DynamicMethod))
					return CreateVarArgCallReference(importer.ImportAsOperandOrNull(method), obj);
				obj = method;
			}

			if (obj is DynamicMethod dm)
				throw new Exception("DynamicMethod calls another DynamicMethod");

			return null;
		}

		// A call of a vararg method references the method with the signature of the call: it has the types of the
		// extra arguments after the sentinel. The CLR gets that signature from the VarArgMethod's SignatureHelper.
		IMethod? CreateVarArgCallReference(IMethod? method, object varArgMethod) {
			if (method is null || !vamSignatureFieldInfo.Exists(varArgMethod))
				return method;
			if (vamSignatureFieldInfo.Read(varArgMethod) is not SignatureHelper sigHelper)
				return method;
			if (SignatureReader.ReadSig(this, module.CorLibTypes, sigHelper.GetSignature(), gpContext) is not MethodSig callSig)
				return method;
			var parent = method is MemberRef mr ? mr.Class : method as MethodDef;
			if (parent is null)
				return method;
			return module.UpdateRowId(new MemberRefUser(module, method.Name, callSig, parent));
		}

		SR.MethodInfo? GetVarArgMethod(object obj) {
			if (vamDynamicMethodFieldInfo.Exists(obj)) {
				// .NET Framework 4.0+
				var method = vamMethodFieldInfo.Read(obj) as SR.MethodInfo;
				var dynMethod = vamDynamicMethodFieldInfo.Read(obj) as DynamicMethod;
				return dynMethod ?? method;
			}
			else {
				// .NET Framework 2.0
				// This is either a DynamicMethod or a MethodInfo
				return vamMethodFieldInfo.Read(obj) as SR.MethodInfo;
			}
		}

		IField? ImportField(uint rid) {
			var obj = Resolve(rid);
			if (obj is null)
				return null;

			if (obj is RuntimeFieldHandle) {
				if ((options & DynamicMethodBodyReaderOptions.GuessDeclaringType) != 0) {
					// Sometimes it's a generic type but obj != `GenericFieldInfo`, so pass in 'default' and the
					// runtime will try to figure out the declaring type. https://github.com/0xd4d/dnlib/issues/298
					return importer.ImportAsOperandOrNull(SR.FieldInfo.GetFieldFromHandle((RuntimeFieldHandle)obj, default));
				}
				else
					return importer.ImportAsOperandOrNull(SR.FieldInfo.GetFieldFromHandle((RuntimeFieldHandle)obj));
			}

			if (obj.GetType().ToString() == "System.Reflection.Emit.GenericFieldInfo") {
				var context = (RuntimeTypeHandle)gfiContextFieldInfo.Read(obj)!;
				var field = SR.FieldInfo.GetFieldFromHandle((RuntimeFieldHandle)gfiFieldHandleFieldInfo.Read(obj)!, context);
				return importer.ImportAsOperandOrNull(field);
			}

			return null;
		}

		ITypeDefOrRef? ImportType(uint rid) {
			var obj = Resolve(rid);
			if (obj is RuntimeTypeHandle)
				return importer.ImportAsOperandOrNull(Type.GetTypeFromHandle((RuntimeTypeHandle)obj));

			return null;
		}

		CallingConventionSig? ImportSignature(uint rid) {
			var sig = Resolve(rid) as byte[];
			if (sig is null)
				return null;

			return SignatureReader.ReadSig(this, module.CorLibTypes, sig, gpContext);
		}

		object? Resolve(uint index) {
			if (index >= (uint)tokens.Count)
				return null;
			return tokens[(int)index];
		}

		/// <inheritdoc />
		public override void RestoreMethod(MethodDef method) {
			base.RestoreMethod(method);

			// The base method has thrown if there's no body
			var body = method.Body!;
			body.InitLocals = initLocals;
			body.MaxStack = (ushort)Math.Min(maxStack, ushort.MaxValue);

			// The operands are the parameters of the method this reader created: use the same parameters of the method
			if (method != this.method) {
				var parameters = method.Parameters;
				var instructions = body.Instructions;
				int count = instructions.Count;
				for (int i = 0; i < count; i++) {
					if (instructions[i].Operand is Parameter p && p.Method == this.method && (uint)p.Index < (uint)parameters.Count)
						instructions[i].Operand = parameters[p.Index];
				}
			}
		}

		ITypeDefOrRef? ISignatureReaderHelper.ResolveTypeDefOrRef(uint codedToken, GenericParamContext gpContext) {
			if (!CodedToken.TypeDefOrRef.Decode(codedToken, out uint token))
				return null;
			switch (MDToken.ToTable(token)) {
			case Table.TypeDef:
			case Table.TypeRef:
			case Table.TypeSpec:
				return module.ResolveToken(token) as ITypeDefOrRef;
			}
			return null;
		}

		TypeSig? ISignatureReaderHelper.ConvertRTInternalAddress(IntPtr address) => importer.ImportAsTypeSigOrNull(MethodTableToTypeConverter.Convert(address));
	}
}
