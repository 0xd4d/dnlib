// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using dnlib.Utils;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb;
using System.Collections.Generic;

namespace dnlib.DotNet {
	/// <summary>
	/// A high-level representation of a row in the GenericParam table
	/// </summary>
	[DebuggerDisplay("{Name.String}")]
	public abstract class GenericParam : IHasCustomAttribute, IHasCustomDebugInformation, IMemberDef, IListListener<GenericParamConstraint> {
		/// <summary>
		/// The row id in its table
		/// </summary>
		protected uint rid;

		/// <inheritdoc/>
		public MDToken MDToken => new(Table.GenericParam, rid);

		/// <inheritdoc/>
		public uint Rid {
			get => rid;
			set => rid = value;
		}

		/// <inheritdoc/>
		public int HasCustomAttributeTag => 19;

		/// <summary>
		/// Gets the owner type/method
		/// </summary>
		public ITypeOrMethodDef? Owner {
			get => owner;
			internal set => owner = value;
		}
		/// <summary/>
		protected ITypeOrMethodDef? owner;

		/// <summary>
		/// Gets the declaring type or <c>null</c> if none or if <see cref="Owner"/> is
		/// not a <see cref="TypeDef"/>
		/// </summary>
		public TypeDef? DeclaringType => owner as TypeDef;

		/// <summary>
		/// Same as <see cref="DeclaringType"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public TypeDef DeclaringTypeOrThrow => OrThrowHelper.NotNullOptional(DeclaringType, nameof(DeclaringType));

#pragma warning disable RS0030 // Implements the OrThrow interface member
		ITypeDefOrRef IMemberRef.DeclaringTypeOrThrow => DeclaringTypeOrThrow;
#pragma warning restore RS0030

		/// <inheritdoc/>
		ITypeDefOrRef? IMemberRef.DeclaringType => owner as TypeDef;

		/// <summary>
		/// Gets the declaring method or <c>null</c> if none or if <see cref="Owner"/> is
		/// not a <see cref="MethodDef"/>
		/// </summary>
		public MethodDef? DeclaringMethod => owner as MethodDef;

		/// <summary>
		/// From column GenericParam.Number
		/// </summary>
		public ushort Number {
			get => number;
			set => number = value;
		}
		/// <summary/>
		protected ushort number;

		/// <summary>
		/// The number that a signature (eg. <c>!0</c>) uses. It's <see cref="Number"/> unless it's a file with other
		/// numbers in the GenericParam table and it's read like Mono reads it.
		/// </summary>
		internal virtual ushort SignatureNumber => number;

		/// <summary>
		/// From column GenericParam.Flags
		/// </summary>
		public GenericParamAttributes Flags {
			get => (GenericParamAttributes)attributes;
			set => attributes = (int)value;
		}
		/// <summary>Attributes</summary>
		protected int attributes;

		/// <summary>
		/// From column GenericParam.Name
		/// </summary>
		[AllowNull]
		public UTF8String Name {
			get => name;
			set => name = UTF8String.EmptyIfNull(value);
		}
		/// <summary>Name. Never <c>null</c>: a subclass that writes it must use <see cref="UTF8String.Empty"/> instead of <c>null</c></summary>
		protected UTF8String name = UTF8String.Empty;

		/// <summary>
		/// From column GenericParam.Kind (v1.1 only)
		/// </summary>
		public ITypeDefOrRef? Kind {
			get => kind;
			set => kind = value;
		}
		/// <summary/>
		protected ITypeDefOrRef? kind;

		/// <summary>
		/// Gets the generic param constraints
		/// </summary>
		public IList<GenericParamConstraint> GenericParamConstraints {
			get {
				if (genericParamConstraints is null)
					InitializeGenericParamConstraints();
				return genericParamConstraints;
			}
		}
		/// <summary/>
		protected LazyList<GenericParamConstraint>? genericParamConstraints;
		/// <summary>Initializes <see cref="genericParamConstraints"/></summary>
		[MemberNotNull(nameof(genericParamConstraints))]
		protected virtual void InitializeGenericParamConstraints() =>
			Interlocked.CompareExchange(ref genericParamConstraints, new(this), null);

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
		public bool HasCustomAttributes => customAttributes is CustomAttributeCollection cas ? cas.Count > 0 : HasCustomAttributes_NoCollection();

		// Called if the collection hasn't been created yet. A class that knows the answer without it
		// doesn't create it: most rows of a file have no custom attributes, and a collection for every
		// one of them that is only asked this question is a lot of memory.
		private protected virtual bool HasCustomAttributes_NoCollection() => CustomAttributes.Count > 0;

		/// <inheritdoc/>
		public int HasCustomDebugInformationTag => 19;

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

		/// <summary>
		/// <c>true</c> if <see cref="GenericParamConstraints"/> is not empty
		/// </summary>
		public bool HasGenericParamConstraints => GenericParamConstraints.Count > 0;

		/// <inheritdoc/>
		public ModuleDef? Module => owner?.Module;

		/// <summary>
		/// Same as <see cref="Module"/> but throws a <see cref="NullValueException"/> if it's <c>null</c>
		/// </summary>
		public ModuleDef ModuleOrThrow => OrThrowHelper.NotNullOptional(Module, nameof(Module));

		/// <inheritdoc/>
		public string FullName => UTF8String.ToSystemStringOrEmpty(name);

		bool IIsTypeOrMethod.IsType => false;
		bool IIsTypeOrMethod.IsMethod => false;
		bool IMemberRef.IsField => false;
		bool IMemberRef.IsTypeSpec => false;
		bool IMemberRef.IsTypeRef => false;
		bool IMemberRef.IsTypeDef => false;
		bool IMemberRef.IsMethodSpec => false;
		bool IMemberRef.IsMethodDef => false;
		bool IMemberRef.IsMemberRef => false;
		bool IMemberRef.IsFieldDef => false;
		bool IMemberRef.IsPropertyDef => false;
		bool IMemberRef.IsEventDef => false;
		bool IMemberRef.IsGenericParam => true;

		/// <summary>
		/// Modify <see cref="attributes"/> property: <see cref="attributes"/> =
		/// (<see cref="attributes"/> &amp; <paramref name="andMask"/>) | <paramref name="orMask"/>.
		/// </summary>
		/// <param name="andMask">Value to <c>AND</c></param>
		/// <param name="orMask">Value to OR</param>
		void ModifyAttributes(GenericParamAttributes andMask, GenericParamAttributes orMask) =>
			attributes = (attributes & (int)andMask) | (int)orMask;

		/// <summary>
		/// Set or clear flags in <see cref="attributes"/>
		/// </summary>
		/// <param name="set"><c>true</c> if flags should be set, <c>false</c> if flags should
		/// be cleared</param>
		/// <param name="flags">Flags to set or clear</param>
		void ModifyAttributes(bool set, GenericParamAttributes flags) {
			if (set)
				attributes |= (int)flags;
			else
				attributes &= ~(int)flags;
		}

		/// <summary>
		/// Gets/sets variance (non, contra, co)
		/// </summary>
		public GenericParamAttributes Variance {
			get => (GenericParamAttributes)attributes & GenericParamAttributes.VarianceMask;
			set => ModifyAttributes(~GenericParamAttributes.VarianceMask, value & GenericParamAttributes.VarianceMask);
		}

		/// <summary>
		/// <c>true</c> if <see cref="GenericParamAttributes.NonVariant"/> is set
		/// </summary>
		public bool IsNonVariant => Variance == GenericParamAttributes.NonVariant;

		/// <summary>
		/// <c>true</c> if <see cref="GenericParamAttributes.Covariant"/> is set
		/// </summary>
		public bool IsCovariant => Variance == GenericParamAttributes.Covariant;

		/// <summary>
		/// <c>true</c> if <see cref="GenericParamAttributes.Contravariant"/> is set
		/// </summary>
		public bool IsContravariant => Variance == GenericParamAttributes.Contravariant;

		/// <summary>
		/// Gets/sets the special constraint
		/// </summary>
		public GenericParamAttributes SpecialConstraint {
			get => (GenericParamAttributes)attributes & GenericParamAttributes.SpecialConstraintMask;
			set => ModifyAttributes(~GenericParamAttributes.SpecialConstraintMask, value & GenericParamAttributes.SpecialConstraintMask);
		}

		/// <summary>
		/// <c>true</c> if there are no special constraints
		/// </summary>
		public bool HasNoSpecialConstraint => ((GenericParamAttributes)attributes & GenericParamAttributes.SpecialConstraintMask) == GenericParamAttributes.NoSpecialConstraint;

		/// <summary>
		/// Gets/sets the <see cref="GenericParamAttributes.ReferenceTypeConstraint"/> bit
		/// </summary>
		public bool HasReferenceTypeConstraint {
			get => ((GenericParamAttributes)attributes & GenericParamAttributes.ReferenceTypeConstraint) != 0;
			set => ModifyAttributes(value, GenericParamAttributes.ReferenceTypeConstraint);
		}

		/// <summary>
		/// Gets/sets the <see cref="GenericParamAttributes.NotNullableValueTypeConstraint"/> bit
		/// </summary>
		public bool HasNotNullableValueTypeConstraint {
			get => ((GenericParamAttributes)attributes & GenericParamAttributes.NotNullableValueTypeConstraint) != 0;
			set => ModifyAttributes(value, GenericParamAttributes.NotNullableValueTypeConstraint);
		}

		/// <summary>
		/// Gets/sets the <see cref="GenericParamAttributes.DefaultConstructorConstraint"/> bit
		/// </summary>
		public bool HasDefaultConstructorConstraint {
			get => ((GenericParamAttributes)attributes & GenericParamAttributes.DefaultConstructorConstraint) != 0;
			set => ModifyAttributes(value, GenericParamAttributes.DefaultConstructorConstraint);
		}

		/// <summary>
		/// Gets/sets the <see cref="GenericParamAttributes.AllowByRefLike"/> bit
		/// </summary>
		public bool AllowsByRefLike {
			get => ((GenericParamAttributes)attributes & GenericParamAttributes.AllowByRefLike) != 0;
			set => ModifyAttributes(value, GenericParamAttributes.AllowByRefLike);
		}

		/// <inheritdoc/>
		void IListListener<GenericParamConstraint>.OnLazyAdd(int index, ref GenericParamConstraint value) => OnLazyAdd2(index, ref value);

		internal virtual void OnLazyAdd2(int index, ref GenericParamConstraint value) {
#if DEBUG
			if (value.Owner != this)
				throw new InvalidOperationException("Added generic param constraint's Owner != this");
#endif
		}

		/// <inheritdoc/>
		void IListListener<GenericParamConstraint>.OnAdd(int index, GenericParamConstraint value) {
			if (value.Owner is not null)
				throw new InvalidOperationException("Generic param constraint is already owned by another generic param. Set Owner to null first.");
			value.Owner = this;
		}

		/// <inheritdoc/>
		void IListListener<GenericParamConstraint>.OnRemove(int index, GenericParamConstraint value) => value.Owner = null;

		/// <inheritdoc/>
		void IListListener<GenericParamConstraint>.OnResize(int index) {
		}

		/// <inheritdoc/>
		void IListListener<GenericParamConstraint>.OnClear() {
			foreach (var gpc in genericParamConstraints!.GetEnumerable_NoLock())
				gpc.Owner = null;
		}

		/// <inheritdoc/>
		public override string ToString() {
			var o = owner;
			if (o is TypeDef)
				return $"!{number}";
			if (o is MethodDef)
				return $"!!{number}";
			return $"??{number}";
		}
	}

	/// <summary>
	/// A GenericParam row created by the user and not present in the original .NET file
	/// </summary>
	public class GenericParamUser : GenericParam {
		/// <summary>
		/// Default constructor
		/// </summary>
		public GenericParamUser() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="number">The generic param number</param>
		public GenericParamUser(ushort number)
			: this(number, 0) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="number">The generic param number</param>
		/// <param name="flags">Flags</param>
		public GenericParamUser(ushort number, GenericParamAttributes flags)
			: this(number, flags, UTF8String.Empty) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="number">The generic param number</param>
		/// <param name="flags">Flags</param>
		/// <param name="name">Name</param>
		public GenericParamUser(ushort number, GenericParamAttributes flags, UTF8String? name) {
			genericParamConstraints = new(this);
			this.number = number;
			attributes = (int)flags;
			this.name = UTF8String.EmptyIfNull(name);
		}
	}

	/// <summary>
	/// Created from a row in the GenericParam table
	/// </summary>
	sealed class GenericParamMD : GenericParam, IMDTokenProviderMD {
		/// <summary>The module where this instance is located</summary>
		readonly ModuleDefMD readerModule;

		/// <inheritdoc/>
		public uint OrigRid { get; }

		private protected override bool HasCustomAttributes_NoCollection() {
			// The collection is created if it won't be empty: the rows are only searched for once
			var tmp = readerModule.TryCreateCustomAttributeCollection(Table.GenericParam, OrigRid);
			if (tmp is null)
				return false;
			return (Interlocked.CompareExchange(ref customAttributes, tmp, null) ?? tmp).Count > 0;
		}

		/// <inheritdoc/>
		protected override void InitializeCustomAttributes() {
			var tmp = readerModule.CreateCustomAttributeCollection(Table.GenericParam, OrigRid);
			Interlocked.CompareExchange(ref customAttributes, tmp, null);
		}

		/// <inheritdoc/>
		protected override void InitializeCustomDebugInfos() {
			var list = new List<PdbCustomDebugInfo>();
			readerModule.InitializeCustomDebugInfos(new MDToken(MDToken.Table, OrigRid), GetGenericParamContext(owner), list);
			Interlocked.CompareExchange(ref customDebugInfos, list, null);
		}

		/// <inheritdoc/>
		protected override void InitializeGenericParamConstraints() {
			var list = readerModule.Metadata.GetGenericParamConstraintRidList(OrigRid);
			var tmp = list.Count == 0 ? new LazyList<GenericParamConstraint>(this) :
				new LazyList<GenericParamConstraint, RidList>(list.Count, this, list, (list2, index) => readerModule.ResolveGenericParamConstraint(list2[index], GetGenericParamContext(owner))!);
			Interlocked.CompareExchange(ref genericParamConstraints, tmp, null);
		}

		static GenericParamContext GetGenericParamContext(ITypeOrMethodDef? tmOwner) {
			if (tmOwner is MethodDef md)
				return GenericParamContext.Create(md);
			return new GenericParamContext(tmOwner as TypeDef);
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="readerModule">The module which contains this <c>GenericParam</c> row</param>
		/// <param name="rid">Row ID</param>
		public GenericParamMD(ModuleDefMD readerModule, uint rid) {
			OrigRid = rid;
			this.rid = rid;
			this.readerModule = readerModule;
			bool b = readerModule.TablesStream.TryReadGenericParamRow(OrigRid, out var row);
			Debug2.Assert(b);
			number = row.Number;
			attributes = row.Flags;
			name = readerModule.StringsStream.ReadNoNull(row.Name);
			owner = readerModule.GetOwner(this);
			// The CLR doesn't use the Number column: the number of a generic parameter is its index in the
			// rows of its owner. The numbers are the same in a file that a compiler wrote. Mono uses the column.
			// See mono: metadata/metadata.c / mono_metadata_load_generic_params()
			if (owner is not null && readerModule.TryGetGenericParamIndex(this, out ushort index)) {
				if (!readerModule.IsReadLikeMono)
					number = index;
				else if (number != index) {
					monoNumber = number;
					monoIndex = index;
				}
			}
			if (row.Kind != 0)
				kind = readerModule.ResolveTypeDefOrRef(row.Kind, GetGenericParamContext(owner));
		}

		// The number that was read from the column if it's not the number that a signature uses (only if it's read like
		// Mono reads it), else -1
		readonly int monoNumber = -1;
		readonly ushort monoIndex;

		/// <inheritdoc/>
		internal override ushort SignatureNumber => number == monoNumber ? monoIndex : number;

		internal GenericParamMD InitializeAll() {
			MemberMDInitializer.Initialize(Owner);
			MemberMDInitializer.Initialize(Number);
			MemberMDInitializer.Initialize(Flags);
			MemberMDInitializer.Initialize(Name);
			MemberMDInitializer.Initialize(Kind);
			// CustomAttributes isn't initialized: this is called by the owner's list (holding its lock) when there's more
			// than one owner, and reading a CA can read other lists, eg. an enum's fields (recursive lock).
			MemberMDInitializer.Initialize(GenericParamConstraints);
			return this;
		}

		/// <inheritdoc/>
		internal override void OnLazyAdd2(int index, ref GenericParamConstraint value) {
			if (value.Owner != this) {
				// More than one owner... This module has invalid metadata.
				value = readerModule.ForceUpdateRowId(readerModule.ReadGenericParamConstraint(value.Rid, GetGenericParamContext(owner)).InitializeAll());
				value.Owner = this;
			}
		}
	}
}
