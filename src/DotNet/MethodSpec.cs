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
	/// A high-level representation of a row in the MethodSpec table
	/// </summary>
	public abstract class MethodSpec : IHasCustomAttribute, IHasCustomDebugInformation, IMethod, IContainsGenericParameter {
		/// <summary>
		/// The row id in its table
		/// </summary>
		protected uint rid;

		/// <inheritdoc/>
		public MDToken MDToken => new MDToken(Table.MethodSpec, rid);

		/// <inheritdoc/>
		public uint Rid {
			get => rid;
			set => rid = value;
		}

		/// <inheritdoc/>
		public int HasCustomAttributeTag => 21;

		/// <summary>
		/// From column MethodSpec.Method. It's never <c>null</c>, it's the invalid method reference
		/// (see <see cref="Extensions.IsInvalid(ICodedToken?)"/>) if it couldn't be read or if it was set to
		/// <c>null</c>.
		/// </summary>
		[AllowNull]
		public IMethodDefOrRef Method {
			get => method ?? InvalidMethodDefOrRef.Instance;
			set => method = value;
		}
		/// <summary>The method or <c>null</c> if there's none: the property then returns the invalid method reference. A subclass can write <c>null</c>.</summary>
		protected IMethodDefOrRef? method;

		/// <summary>
		/// From column MethodSpec.Instantiation. Obsolete, use <see cref="GenericInstMethodSig"/>.
		/// </summary>
		[Obsolete("Use " + nameof(GenericInstMethodSig) + " instead")]
		[EditorBrowsable(EditorBrowsableState.Never)]
		[AllowNull]
		public GenericInstMethodSig Instantiation {
			get => GenericInstMethodSig;
			set => GenericInstMethodSig = value;
		}
		/// <summary>The signature or <c>null</c> if there's no valid signature: the property then creates an invalid signature</summary>
		protected GenericInstMethodSig? instantiation;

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
			Interlocked.CompareExchange(ref customAttributes, new CustomAttributeCollection(), null);

		/// <inheritdoc/>
		public bool HasCustomAttributes => CustomAttributes.Count > 0;

		/// <inheritdoc/>
		public int HasCustomDebugInformationTag => 21;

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
			Interlocked.CompareExchange(ref customDebugInfos, new List<PdbCustomDebugInfo>(), null);

		/// <inheritdoc/>
		MethodSig? IMethod.MethodSig {
			get => Method.MethodSig;
			set {
				var m = Method;
				if (m is not null)
					m.MethodSig = value;
			}
		}

		// null if the method is a field reference
		MethodSig IMethod.MethodSigOrThrow => OrThrowHelper.NotNullOptional(Method.MethodSig, nameof(IMethod.MethodSig));

		/// <inheritdoc/>
		[AllowNull]
		public UTF8String Name {
			get {
				var m = Method;
				return m is null ? UTF8String.Empty : m.Name;
			}
			set {
				var m = Method;
				if (m is not null)
					m.Name = value;
			}
		}

		/// <inheritdoc/>
		public ITypeDefOrRef? DeclaringType => Method.DeclaringType;

		/// <summary>
		/// Same as <see cref="DeclaringType"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public ITypeDefOrRef DeclaringTypeOrThrow => OrThrowHelper.NotNullOptional(DeclaringType, nameof(DeclaringType));

		/// <summary>
		/// Gets/sets the generic instance method sig (column MethodSpec.Instantiation). It's never <c>null</c>: it's an invalid signature
		/// (see <see cref="CallingConventionSig.IsInvalid"/>) if it couldn't be read, if it isn't a generic method instantiation
		/// or if it was set to <c>null</c>.
		/// </summary>
		[AllowNull]
		public GenericInstMethodSig GenericInstMethodSig {
			get => instantiation ?? InitializeInvalidGenericInstMethodSig();
			set => instantiation = value;
		}

		GenericInstMethodSig InitializeInvalidGenericInstMethodSig() {
			// Don't read the field again: another thread could've written null to it
			var tmp = GenericInstMethodSig.CreateInvalid();
			return Interlocked.CompareExchange(ref instantiation, tmp, null) ?? tmp;
		}

		/// <inheritdoc/>
		int IGenericParameterProvider.NumberOfGenericParameters => GenericInstMethodSig.GenericArguments.Count;

		/// <inheritdoc/>
		public ModuleDef? Module => Method.Module;

		/// <summary>
		/// Same as <see cref="Module"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public ModuleDef ModuleOrThrow => OrThrowHelper.NotNullOptional(Module, nameof(Module));

		/// <summary>
		/// Gets the full name
		/// </summary>
		public string FullName {
			get {
				var methodGenArgs = GenericInstMethodSig.GenericArguments;
				var m = Method;
				if (m is MethodDef methodDef)
					return FullNameFactory.MethodFullName(methodDef.DeclaringType?.FullName, methodDef.Name, methodDef.MethodSig, null, methodGenArgs, null, null);

				if (m is MemberRef memberRef) {
					var methodSig = memberRef.MethodSig;
					if (methodSig is not null) {
						var gis = (memberRef.Class as TypeSpec)?.TypeSig as GenericInstSig;
						var typeGenArgs = gis?.GenericArguments;
						return FullNameFactory.MethodFullName(memberRef.GetDeclaringTypeFullName(), memberRef.Name, methodSig, typeGenArgs, methodGenArgs, null, null);
					}
				}

				// The invalid method reference has no name
				if (m.IsInvalid())
					return m.FullName;

				return string.Empty;
			}
		}

		bool IIsTypeOrMethod.IsType => false;
		bool IIsTypeOrMethod.IsMethod => true;
		bool IMemberRef.IsField => false;
		bool IMemberRef.IsTypeSpec => false;
		bool IMemberRef.IsTypeRef => false;
		bool IMemberRef.IsTypeDef => false;
		bool IMemberRef.IsMethodSpec => true;
		bool IMemberRef.IsMethodDef => false;
		bool IMemberRef.IsMemberRef => false;
		bool IMemberRef.IsFieldDef => false;
		bool IMemberRef.IsPropertyDef => false;
		bool IMemberRef.IsEventDef => false;
		bool IMemberRef.IsGenericParam => false;
		bool IContainsGenericParameter.ContainsGenericParameter => TypeHelper.ContainsGenericParameter(this);

		/// <inheritdoc/>
		public override string ToString() => FullName;
	}

	/// <summary>
	/// A MethodSpec row created by the user and not present in the original .NET file
	/// </summary>
	public class MethodSpecUser : MethodSpec {
		/// <summary>
		/// Default constructor
		/// </summary>
		public MethodSpecUser() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="method">The generic method</param>
		public MethodSpecUser(IMethodDefOrRef? method)
			: this(method, null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="method">The generic method</param>
		/// <param name="sig">The instantiated method sig</param>
		public MethodSpecUser(IMethodDefOrRef? method, GenericInstMethodSig? sig) {
			this.method = method;
			instantiation = sig;
		}
	}

	/// <summary>
	/// Created from a row in the MethodSpec table
	/// </summary>
	sealed class MethodSpecMD : MethodSpec, IMDTokenProviderMD, IContainsGenericParameter2 {
		/// <summary>The module where this instance is located</summary>
		readonly ModuleDefMD readerModule;

		readonly uint origRid;
		readonly GenericParamContext gpContext;

		/// <inheritdoc/>
		public uint OrigRid => origRid;

		/// <summary>
		/// Gets the module where this instance is located
		/// </summary>
		internal ModuleDefMD ReaderModule => readerModule;

		bool IContainsGenericParameter2.ContainsGenericParameter => TypeHelper.ContainsGenericParameter(this);

		/// <inheritdoc/>
		protected override void InitializeCustomAttributes() {
			// Attributes belong to the metadata row, not to its generic parameter context.
			var tmp = readerModule.GetSharedCustomAttributes(Table.MethodSpec, origRid);
			Interlocked.CompareExchange(ref customAttributes, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeCustomDebugInfos() {
			// Custom debug infos belong to the metadata row, not to its generic parameter context.
			var list = readerModule.GetSharedCustomDebugInfos(Table.MethodSpec, origRid);
			Interlocked.CompareExchange(ref customDebugInfos, list, null);
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="readerModule">The module which contains this <c>MethodSpec</c> row</param>
		/// <param name="rid">Row ID</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <exception cref="ArgumentNullException">If <paramref name="readerModule"/> is <c>null</c></exception>
		/// <exception cref="ArgumentException">If <paramref name="rid"/> is invalid</exception>
		public MethodSpecMD(ModuleDefMD readerModule, uint rid, GenericParamContext gpContext) {
#if DEBUG
			if (readerModule is null)
				throw new ArgumentNullException("readerModule");
			if (readerModule.TablesStream.MethodSpecTable.IsInvalidRID(rid))
				throw new BadImageFormatException($"MethodSpec rid {rid} does not exist");
#endif
			origRid = rid;
			this.rid = rid;
			this.readerModule = readerModule;
			this.gpContext = gpContext;
			bool b = readerModule.TablesStream.TryReadMethodSpecRow(origRid, out var row);
			Debug2.Assert(b);
			method = readerModule.ResolveMethodDefOrRef(row.Method, gpContext);
			// null if it can't be read or if it's not a generic method instantiation: it's then an invalid signature
			instantiation = readerModule.ReadSignature(row.Instantiation, gpContext) as GenericInstMethodSig;
		}
	}
}
