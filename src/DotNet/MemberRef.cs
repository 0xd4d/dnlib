// dnlib: See LICENSE.txt for more info

using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb;

namespace dnlib.DotNet {
	/// <summary>
	/// A high-level representation of a row in the MemberRef table
	/// </summary>
	public abstract class MemberRef : IHasCustomAttribute, IMethodDefOrRef, ICustomAttributeType, IField, IContainsGenericParameter, IHasCustomDebugInformation {
		/// <summary>
		/// The row id in its table
		/// </summary>
		protected uint rid;

		/// <summary>
		/// The owner module
		/// </summary>
		protected ModuleDef? module;

		/// <inheritdoc/>
		public MDToken MDToken => new(Table.MemberRef, rid);

		/// <inheritdoc/>
		public uint Rid {
			get => rid;
			set => rid = value;
		}

		/// <inheritdoc/>
		public int HasCustomAttributeTag => 6;

		/// <inheritdoc/>
		public int MethodDefOrRefTag => 1;

		/// <inheritdoc/>
		public int CustomAttributeTypeTag => 3;

		/// <summary>
		/// From column MemberRef.Class. It's never <c>null</c>, it's the invalid type reference
		/// (see <see cref="Extensions.IsInvalid(ICodedToken?)"/>) if it couldn't be read or if it was set to
		/// <c>null</c>. <see cref="DeclaringType"/> is then <c>null</c>.
		/// </summary>
		[AllowNull]
		public IMemberRefParent Class {
			get => @class ?? InvalidTypeDefOrRef.Instance;
			set => @class = value;
		}
		/// <summary>The class or <c>null</c> if there's none: the property then returns the invalid type reference. A subclass can write <c>null</c>.</summary>
		protected IMemberRefParent? @class;

		/// <summary>
		/// From column MemberRef.Name
		/// </summary>
		[AllowNull]
		public UTF8String Name {
			get => name;
			set => name = UTF8String.EmptyIfNull(value);
		}
		/// <summary>Name. Never <c>null</c>: a subclass that writes it must use <see cref="UTF8String.Empty"/> instead of <c>null</c></summary>
		protected UTF8String name = UTF8String.Empty;

		/// <summary>
		/// From column MemberRef.Signature. It's a <see cref="dnlib.DotNet.MethodSig"/> or a
		/// <see cref="dnlib.DotNet.FieldSig"/> and it's never <c>null</c>: it's an invalid method signature
		/// (see <see cref="CallingConventionSig.IsInvalid"/>) if it couldn't be read, if the metadata has another
		/// kind of signature or if it was set to <c>null</c>. Most references are method references, so a
		/// reference without a valid signature is a method reference.
		/// </summary>
		/// <exception cref="ArgumentException">It's set to a signature that isn't a method or a field signature</exception>
		[AllowNull]
		public CallingConventionSig Signature {
			get => signature ?? InitializeInvalidSignature();
			set {
				if (value is not null && GetValidSignature(value) is null)
					throw new ArgumentException("The signature of a MemberRef must be a MethodSig or a FieldSig", nameof(value));
				signature = value;
			}
		}

		CallingConventionSig InitializeInvalidSignature() {
			// Don't read the field again: another thread could've written null to it
			var tmp = dnlib.DotNet.MethodSig.CreateInvalid();
			return Interlocked.CompareExchange(ref signature, tmp, null) ?? tmp;
		}

		/// <summary>
		/// Returns <paramref name="sig"/> if it's a method or a field signature, else <c>null</c>
		/// </summary>
		/// <param name="sig">A signature or <c>null</c></param>
		internal static CallingConventionSig? GetValidSignature(CallingConventionSig? sig) =>
			sig is dnlib.DotNet.MethodSig or dnlib.DotNet.FieldSig ? sig : null;

		/// <summary>The signature (a method or a field signature) or <c>null</c> if there's no valid signature: the property then creates an invalid method signature</summary>
		protected CallingConventionSig? signature;

		/// <summary>
		/// Gets all custom attributes
		/// </summary>
		public CustomAttributeCollection CustomAttributes {
			get {
				if (customAttributes is null)
					InitializeCustomAttributes();
				return customAttributes;
			}
		}
		/// <summary/>
		protected CustomAttributeCollection? customAttributes;
		/// <summary>Initializes <see cref="customAttributes"/></summary>
		[MemberNotNull(nameof(customAttributes))]
		protected virtual void InitializeCustomAttributes() =>
			Interlocked.CompareExchange(ref customAttributes, [], null);

		/// <inheritdoc/>
		public bool HasCustomAttributes => CustomAttributes.Count > 0;

		/// <inheritdoc/>
		public int HasCustomDebugInformationTag => 6;

		/// <inheritdoc/>
		public bool HasCustomDebugInfos => CustomDebugInfos.Count > 0;

		/// <summary>
		/// Gets all custom debug infos
		/// </summary>
		public IList<PdbCustomDebugInfo> CustomDebugInfos {
			get {
				if (customDebugInfos is null)
					InitializeCustomDebugInfos();
				return customDebugInfos;
			}
		}
		/// <summary/>
		protected IList<PdbCustomDebugInfo>? customDebugInfos;
		/// <summary>Initializes <see cref="customDebugInfos"/></summary>
		[MemberNotNull(nameof(customDebugInfos))]
		protected virtual void InitializeCustomDebugInfos() =>
			Interlocked.CompareExchange(ref customDebugInfos, [], null);

		/// <inheritdoc/>
		public ITypeDefOrRef? DeclaringType {
			get {
				var owner = @class;

				// No declaring type if the class isn't known
				if (owner is InvalidTypeDefOrRef)
					return null;

				if (owner is ITypeDefOrRef tdr)
					return tdr;

				if (owner is MethodDef method)
					return method.DeclaringType;

				if (owner is ModuleRef mr) {
					var tr = GetGlobalTypeRef(mr);
					if (module is not null)
						return module.UpdateRowId(tr);
					return tr;
				}

				return null;
			}
		}

		/// <summary>
		/// Same as <see cref="DeclaringType"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public ITypeDefOrRef DeclaringTypeOrThrow => OrThrowHelper.NotNullOptional(DeclaringType, nameof(DeclaringType));

		TypeRefUser GetGlobalTypeRef(ModuleRef mr) {
			if (module is null)
				return CreateDefaultGlobalTypeRef(mr);
			var globalType = module.GlobalType;
			if (globalType is not null && new SigComparer().Equals(module, mr))
				return new TypeRefUser(module, globalType.Namespace, globalType.Name, mr);
			var asm = module.Assembly;
			if (asm is null)
				return CreateDefaultGlobalTypeRef(mr);
			var mod = asm.FindModule(mr);
			if (mod is null)
				return CreateDefaultGlobalTypeRef(mr);
			globalType = mod.GlobalType;
			if (globalType is null)
				return CreateDefaultGlobalTypeRef(mr);
			return new TypeRefUser(module, globalType.Namespace, globalType.Name, mr);
		}

		TypeRefUser CreateDefaultGlobalTypeRef(ModuleRef mr) {
			var tr = new TypeRefUser(module, string.Empty, "<Module>", mr);
			module?.UpdateRowId(tr);
			return tr;
		}

		bool IIsTypeOrMethod.IsType => false;
		bool IIsTypeOrMethod.IsMethod => IsMethodRef;
		bool IMemberRef.IsField => IsFieldRef;
		bool IMemberRef.IsTypeSpec => false;
		bool IMemberRef.IsTypeRef => false;
		bool IMemberRef.IsTypeDef => false;
		bool IMemberRef.IsMethodSpec => false;
		bool IMemberRef.IsMethodDef => false;
		bool IMemberRef.IsMemberRef => true;
		bool IMemberRef.IsFieldDef => false;
		bool IMemberRef.IsPropertyDef => false;
		bool IMemberRef.IsEventDef => false;
		bool IMemberRef.IsGenericParam => false;

		/// <summary>
		/// <c>true</c> if this is a method reference (<see cref="MethodSig"/> != <c>null</c>)
		/// </summary>
		[MemberNotNullWhen(true, nameof(MethodSig))]
		public bool IsMethodRef => MethodSig is not null;

		/// <summary>
		/// <c>true</c> if this is a field reference (<see cref="FieldSig"/> != <c>null</c>)
		/// </summary>
		[MemberNotNullWhen(true, nameof(FieldSig))]
		public bool IsFieldRef => FieldSig is not null;

		/// <summary>
		/// Gets/sets the method sig
		/// </summary>
		public MethodSig? MethodSig {
			get => Signature as MethodSig;
			set {
				// Setting it to null only removes the signature if it's this kind of signature
				if (value is not null || signature is MethodSig)
					signature = value;
			}
		}

		/// <summary>
		/// Same as <see cref="MethodSig"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>, ie.
		/// if this is a field reference
		/// </summary>
		public MethodSig MethodSigOrThrow => OrThrowHelper.NotNullOptional(MethodSig, nameof(MethodSig));

		/// <summary>
		/// Gets/sets the field sig
		/// </summary>
		public FieldSig? FieldSig {
			get => Signature as FieldSig;
			set {
				// Setting it to null only removes the signature if it's this kind of signature
				if (value is not null || signature is FieldSig)
					signature = value;
			}
		}

		/// <summary>
		/// Same as <see cref="FieldSig"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>, ie.
		/// if this is a method reference
		/// </summary>
		public FieldSig FieldSigOrThrow => OrThrowHelper.NotNullOptional(FieldSig, nameof(FieldSig));

		/// <inheritdoc/>
		public ModuleDef? Module => module;

		/// <summary>
		/// Same as <see cref="Module"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public ModuleDef ModuleOrThrow => OrThrowHelper.NotNullOptional(Module, nameof(Module));

		/// <summary>
		/// <c>true</c> if the method has a hidden 'this' parameter
		/// </summary>
		public bool HasThis {
			get {
				var ms = MethodSig;
				return ms is not null && ms.HasThis;
			}
		}

		/// <summary>
		/// <c>true</c> if the method has an explicit 'this' parameter
		/// </summary>
		public bool ExplicitThis {
			get {
				var ms = MethodSig;
				return ms is not null && ms.ExplicitThis;
			}
		}

		/// <summary>
		/// Gets the calling convention
		/// </summary>
		public CallingConvention CallingConvention {
			get {
				var ms = MethodSig;
				return ms is null ? 0 : ms.CallingConvention & CallingConvention.Mask;
			}
		}

		/// <summary>
		/// Gets/sets the method return type
		/// </summary>
		public TypeSig? ReturnType {
			get => MethodSig?.RetType;
			set {
				var ms = MethodSig;
				ms?.RetType = value;
			}
		}

		/// <summary>
		/// Same as <see cref="ReturnType"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>, ie.
		/// if this is a field reference
		/// </summary>
		public TypeSig ReturnTypeOrThrow => OrThrowHelper.NotNullOptional(MethodSig?.RetType, nameof(ReturnType));

		/// <inheritdoc/>
		int IGenericParameterProvider.NumberOfGenericParameters => (int)(MethodSig?.GenParamCount ?? 0);

		/// <summary>
		/// Gets the full name
		/// </summary>
		public string FullName {
			get {
				var parent = @class;
				IList<TypeSig>? typeGenArgs = null;
				if (parent is TypeSpec typeSpec) {
					if (typeSpec.TypeSig.RemovePinnedAndModifiers() is GenericInstSig sig)
						typeGenArgs = sig.GenericArguments;
				}
				// It's always a field or a method signature
				if (Signature is FieldSig fieldSig)
					return FullNameFactory.FieldFullName(GetDeclaringTypeFullName(parent), name, fieldSig, typeGenArgs, null);
				return FullNameFactory.MethodFullName(GetDeclaringTypeFullName(parent), name, MethodSig, typeGenArgs, null, null, null);
			}
		}

		/// <summary>
		/// Get the declaring type's full name
		/// </summary>
		/// <returns>Full name or <c>null</c> if there's no declaring type</returns>
		public string? GetDeclaringTypeFullName() => GetDeclaringTypeFullName(@class);

		static string? GetDeclaringTypeFullName(IMemberRefParent? parent) {
			if (parent is null or InvalidTypeDefOrRef)
				return null;
			if (parent is ITypeDefOrRef type)
				return type.FullName;
			if (parent is ModuleRef moduleRef)
				return $"[module:{moduleRef}]<Module>";
			if (parent is MethodDef method) {
				var declaringType = method.DeclaringType;
				return declaringType?.FullName;
			}
			return null;    // Should never be reached
		}

		/// <summary>
		/// Get the declaring type's name
		/// </summary>
		/// <returns>Name or <c>null</c> if there's no declaring type</returns>
		internal string? GetDeclaringTypeName() => GetDeclaringTypeName(@class);

		static string? GetDeclaringTypeName(IMemberRefParent? parent) {
			if (parent is null or InvalidTypeDefOrRef)
				return null;
			if (parent is ITypeDefOrRef type)
				return type.Name;
			if (parent is ModuleRef)
				return $"<Module>";
			if (parent is MethodDef method) {
				var declaringType = method.DeclaringType;
				return declaringType?.Name;
			}
			return null;    // Should never be reached
		}

		/// <summary>
		/// Resolves the method/field
		/// </summary>
		/// <returns>A <see cref="MethodDef"/> or a <see cref="FieldDef"/> instance or <c>null</c>
		/// if it couldn't be resolved.</returns>
		public IMemberForwarded? Resolve() {
			if (module is null)
				return null;
			return module.Context.Resolver.Resolve(this);
		}

		/// <summary>
		/// Resolves the method/field
		/// </summary>
		/// <returns>A <see cref="MethodDef"/> or a <see cref="FieldDef"/> instance</returns>
		/// <exception cref="MemberRefResolveException">If the method/field couldn't be resolved</exception>
		public IMemberForwarded ResolveOrThrow() {
			var memberDef = Resolve();
			if (memberDef is not null)
				return memberDef;
			throw new MemberRefResolveException($"Could not resolve method/field: {this} ({this.GetDefinitionAssembly()})");
		}

		/// <summary>
		/// Resolves the method/field
		/// </summary>
		/// <returns>A <see cref="MethodDef"/> or a <see cref="FieldDef"/> instance</returns>
		/// <exception cref="MemberRefResolveException">If the method/field couldn't be resolved</exception>
		[Obsolete("Use " + nameof(ResolveOrThrow) + "() instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public IMemberForwarded ResolveThrow() => ResolveOrThrow();

		/// <summary>
		/// Resolves the field
		/// </summary>
		/// <returns>A <see cref="FieldDef"/> instance or <c>null</c> if it couldn't be resolved.</returns>
		public FieldDef? ResolveField() => Resolve() as FieldDef;

		/// <summary>
		/// Resolves the field
		/// </summary>
		/// <returns>A <see cref="FieldDef"/> instance</returns>
		/// <exception cref="MemberRefResolveException">If the field couldn't be resolved</exception>
		public FieldDef ResolveFieldOrThrow() {
			var field = ResolveField();
			if (field is not null)
				return field;
			throw new MemberRefResolveException($"Could not resolve field: {this} ({this.GetDefinitionAssembly()})");
		}

		/// <summary>
		/// Resolves the field
		/// </summary>
		/// <returns>A <see cref="FieldDef"/> instance</returns>
		/// <exception cref="MemberRefResolveException">If the field couldn't be resolved</exception>
		[Obsolete("Use " + nameof(ResolveFieldOrThrow) + "() instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public FieldDef ResolveFieldThrow() => ResolveFieldOrThrow();

		/// <summary>
		/// Resolves the method
		/// </summary>
		/// <returns>A <see cref="MethodDef"/> instance or <c>null</c> if it couldn't be resolved.</returns>
		public MethodDef? ResolveMethod() => Resolve() as MethodDef;

		/// <summary>
		/// Resolves the method
		/// </summary>
		/// <returns>A <see cref="MethodDef"/> instance</returns>
		/// <exception cref="MemberRefResolveException">If the method couldn't be resolved</exception>
		public MethodDef ResolveMethodOrThrow() {
			var method = ResolveMethod();
			if (method is not null)
				return method;
			throw new MemberRefResolveException($"Could not resolve method: {this} ({this.GetDefinitionAssembly()})");
		}

		/// <summary>
		/// Resolves the method
		/// </summary>
		/// <returns>A <see cref="MethodDef"/> instance</returns>
		/// <exception cref="MemberRefResolveException">If the method couldn't be resolved</exception>
		[Obsolete("Use " + nameof(ResolveMethodOrThrow) + "() instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		public MethodDef ResolveMethodThrow() => ResolveMethodOrThrow();

		bool IContainsGenericParameter.ContainsGenericParameter => TypeHelper.ContainsGenericParameter(this);

		/// <summary>
		/// Gets a <see cref="GenericParamContext"/> that can be used as signature context
		/// </summary>
		/// <param name="gpContext">Context passed to the constructor</param>
		/// <param name="class">Field/method class owner</param>
		/// <returns></returns>
		protected static GenericParamContext GetSignatureGenericParamContext(GenericParamContext gpContext, IMemberRefParent? @class) =>
			GetSignatureContext(gpContext, @class);

		/// <summary>
		/// Gets the owners of the generic parameters in the signature of a member reference. It's the signature
		/// of the referenced member: <c>!0</c> is a parameter of the member's type and <c>!!0</c> is a parameter
		/// of the referenced method. They're never parameters of the method that uses the reference.
		/// </summary>
		/// <param name="gpContext">Context of the code that uses the member reference</param>
		/// <param name="class">Class of the member reference</param>
		internal static GenericParamContext GetSignatureContext(GenericParamContext gpContext, IMemberRefParent? @class) {
			if (@class is TypeSpec ts) {
				return ts.TypeSig.RemovePinnedAndModifiers() switch {
					// The method isn't known until the reference is resolved
					GenericInstSig gis => new GenericParamContext(gis.GenericType.ToTypeDefOrRef().ResolveTypeDef()),
					// CLASS or VALUETYPE and a token is the same as the token as the class
					TypeDefOrRefSig sig => new GenericParamContext(sig.TypeDefOrRef as TypeDef),
					// The runtime creates the methods of an array type (eg. !0[,]::Get()). They have no generic parameters,
					// so their signatures use the same ones as the array type: those of the caller.
					ArraySigBase => gpContext,
					_ => new GenericParamContext(),
				};
			}
			return @class switch {
				TypeDef td => new GenericParamContext(td),
				// The call site signature of a vararg method
				MethodDef md => GenericParamContext.Create(md),
				_ => new GenericParamContext(),
			};
		}

		/// <inheritdoc/>
		public override string ToString() => FullName;
	}

	/// <summary>
	/// A MemberRef row created by the user and not present in the original .NET file
	/// </summary>
	public class MemberRefUser : MemberRef {
		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">Owner module</param>
		public MemberRefUser(ModuleDef? module) => this.module = module;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="name">Name of ref</param>
		public MemberRefUser(ModuleDef? module, UTF8String? name) {
			this.module = module;
			this.name = UTF8String.EmptyIfNull(name);
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="name">Name of field ref</param>
		/// <param name="sig">Field sig</param>
		public MemberRefUser(ModuleDef? module, UTF8String? name, FieldSig? sig)
			: this(module, name, sig, null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="name">Name of field ref</param>
		/// <param name="sig">Field sig</param>
		/// <param name="class">Owner of field</param>
		public MemberRefUser(ModuleDef? module, UTF8String? name, FieldSig? sig, IMemberRefParent? @class) {
			this.module = module;
			this.name = UTF8String.EmptyIfNull(name);
			this.@class = @class;
			signature = sig;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="name">Name of method ref</param>
		/// <param name="sig">Method sig</param>
		public MemberRefUser(ModuleDef? module, UTF8String? name, MethodSig? sig)
			: this(module, name, sig, null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="module">Owner module</param>
		/// <param name="name">Name of method ref</param>
		/// <param name="sig">Method sig</param>
		/// <param name="class">Owner of method</param>
		public MemberRefUser(ModuleDef? module, UTF8String? name, MethodSig? sig, IMemberRefParent? @class) {
			this.module = module;
			this.name = UTF8String.EmptyIfNull(name);
			this.@class = @class;
			signature = sig;
		}
	}

	/// <summary>
	/// Created from a row in the MemberRef table
	/// </summary>
	sealed class MemberRefMD : MemberRef, IMDTokenProviderMD, IContainsGenericParameter2 {

		/// <inheritdoc/>
		public uint OrigRid { get; }

		/// <summary>
		/// Gets the module where this instance is located
		/// </summary>
		internal ModuleDefMD ReaderModule { get; }

		bool IContainsGenericParameter2.ContainsGenericParameter => TypeHelper.ContainsGenericParameter(this);

		/// <inheritdoc/>
		protected override void InitializeCustomAttributes() {
			// Attributes belong to the metadata row, not to its generic parameter context.
			var tmp = ReaderModule.GetSharedCustomAttributes(Table.MemberRef, OrigRid);
			Interlocked.CompareExchange(ref customAttributes, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeCustomDebugInfos() {
			// Custom debug infos belong to the metadata row, not to its generic parameter context.
			var list = ReaderModule.GetSharedCustomDebugInfos(Table.MemberRef, OrigRid);
			Interlocked.CompareExchange(ref customDebugInfos, list, null);
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="readerModule">The module which contains this <c>MemberRef</c> row</param>
		/// <param name="rid">Row ID</param>
		/// <param name="gpContext">Generic parameter context</param>
		public MemberRefMD(ModuleDefMD readerModule, uint rid, GenericParamContext gpContext) {
			OrigRid = rid;
			this.rid = rid;
			ReaderModule = readerModule;
			module = readerModule;
			bool b = readerModule.TablesStream.TryReadMemberRefRow(OrigRid, out var row);
			Debug2.Assert(b);
			name = readerModule.StringsStream.ReadNoNull(row.Name);
			@class = readerModule.ResolveMemberRefParent(row.Class, gpContext);
			// null if it can't be read or if it's not a method or field signature: it's then an invalid method signature
			signature = GetValidSignature(readerModule.ReadSignature(row.Signature, GetSignatureGenericParamContext(gpContext, @class)));
		}
	}
}
