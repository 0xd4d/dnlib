// dnlib: See LICENSE.txt for more info

using System.Diagnostics.CodeAnalysis;

namespace dnlib.DotNet {
	/// <summary>
	/// The invalid method reference. dnlib uses it instead of <c>null</c> where a method must exist (the method
	/// of a <see cref="MethodSpec"/>, the constructor of a <see cref="CustomAttribute"/>): when its token
	/// couldn't be read (invalid metadata), and when <c>null</c> is passed to a constructor or property setter
	/// that needs a method. It's not a <see cref="MethodDef"/> or a <see cref="MemberRef"/>, it has no name, no
	/// declaring type and no module, its signature is an invalid signature, its token can't be written, it's
	/// only equal to itself and the writer reports an error when it finds it. There's only one instance,
	/// every module uses it and it can't be changed: writes to it are ignored.
	/// Use <see cref="Extensions.IsInvalid(ICodedToken?)"/> to check for it.
	/// </summary>
	sealed class InvalidMethodDefOrRef : IMethodDefOrRef, IInvalidMetadataObject {
		/// <summary>
		/// The only instance
		/// </summary>
		public static readonly InvalidMethodDefOrRef Instance = new InvalidMethodDefOrRef();

		InvalidMethodDefOrRef() {
		}

		string IInvalidMetadataObject.InvalidObjectKind => "MethodDefOrRef";

		/// <summary>
		/// Returns <paramref name="method"/> or the invalid method reference if it's <c>null</c>
		/// </summary>
		/// <param name="method">A method or <c>null</c></param>
		public static IMethodDefOrRef IfNull(IMethodDefOrRef? method) => method ?? Instance;

		/// <summary>
		/// Returns <paramref name="ctor"/> or the invalid method reference if it's <c>null</c>
		/// </summary>
		/// <param name="ctor">A constructor or <c>null</c></param>
		public static ICustomAttributeType IfNull(ICustomAttributeType? ctor) => ctor ?? Instance;

		/// <summary>
		/// A token without a row (<see cref="MDToken.IsNull"/> is <c>true</c>) in a table that doesn't exist
		/// </summary>
		public MDToken MDToken => new MDToken(InvalidTypeDefOrRef.InvalidTable, 0);

		/// <summary>
		/// Always 0, it can't be changed
		/// </summary>
		public uint Rid {
			get => 0;
			set { }
		}

		/// <summary>-1: it has no tag</summary>
		public int MethodDefOrRefTag => -1;

		/// <summary>-1: it has no tag</summary>
		public int CustomAttributeTypeTag => -1;

		/// <summary>-1: it has no tag</summary>
		public int HasCustomAttributeTag => -1;

		/// <summary>
		/// Always a new empty list: what's added to it is ignored
		/// </summary>
		public CustomAttributeCollection CustomAttributes => new CustomAttributeCollection();

		/// <inheritdoc/>
		public bool HasCustomAttributes => false;

		/// <summary>
		/// Always a new invalid signature (see <see cref="CallingConventionSig.IsInvalid"/>): a signature can be
		/// changed so it isn't shared. It can't be set.
		/// </summary>
		public MethodSig? MethodSig {
			get => dnlib.DotNet.MethodSig.CreateInvalid();
			set { }
		}

		/// <inheritdoc/>
		public MethodSig MethodSigOrThrow => dnlib.DotNet.MethodSig.CreateInvalid();

		/// <summary>
		/// The name of a method that doesn't exist
		/// </summary>
		public string FullName => FullNameFactory.NULLVALUE;

		/// <summary>
		/// The name of a method that doesn't exist, it can't be changed
		/// </summary>
		[AllowNull]
		public UTF8String Name {
			get => invalidName;
			set { }
		}
		static readonly UTF8String invalidName = new UTF8String(FullNameFactory.NULLVALUE);

		/// <inheritdoc/>
		public ModuleDef? Module => null;

		/// <inheritdoc/>
		public ModuleDef ModuleOrThrow => OrThrowHelper.NotNullOptional(Module, nameof(Module));

		/// <inheritdoc/>
		public ITypeDefOrRef? DeclaringType => null;

		/// <inheritdoc/>
		public ITypeDefOrRef DeclaringTypeOrThrow => OrThrowHelper.NotNullOptional(DeclaringType, nameof(DeclaringType));

		/// <inheritdoc/>
		public int NumberOfGenericParameters => 0;

		/// <inheritdoc/>
		public bool IsType => false;

		/// <inheritdoc/>
		public bool IsMethod => true;

		/// <inheritdoc/>
		public bool IsField => false;

		/// <inheritdoc/>
		public bool IsTypeSpec => false;

		/// <inheritdoc/>
		public bool IsTypeRef => false;

		/// <inheritdoc/>
		public bool IsTypeDef => false;

		/// <inheritdoc/>
		public bool IsMethodSpec => false;

		/// <inheritdoc/>
		public bool IsMethodDef => false;

		/// <inheritdoc/>
		public bool IsMemberRef => false;

		/// <inheritdoc/>
		public bool IsFieldDef => false;

		/// <inheritdoc/>
		public bool IsPropertyDef => false;

		/// <inheritdoc/>
		public bool IsEventDef => false;

		/// <inheritdoc/>
		public bool IsGenericParam => false;

		/// <inheritdoc/>
		public override string ToString() => FullName;
	}

	/// <summary>
	/// The invalid implementation. dnlib uses it instead of <c>null</c> as the
	/// <see cref="ExportedType.Implementation"/> of an <see cref="ExportedType"/> whose implementation couldn't
	/// be read (invalid metadata) or was set to <c>null</c>. It's not a <see cref="FileDef"/>, an
	/// <see cref="AssemblyRef"/> or an <see cref="ExportedType"/>, it has no name, its token can't be written
	/// and the writer reports an error when it finds it. There's only one instance, every module uses it and it
	/// can't be changed: writes to it are ignored.
	/// Use <see cref="Extensions.IsInvalid(ICodedToken?)"/> to check for it.
	/// </summary>
	sealed class InvalidImplementation : IImplementation, IInvalidMetadataObject {
		/// <summary>
		/// The only instance
		/// </summary>
		public static readonly InvalidImplementation Instance = new InvalidImplementation();

		InvalidImplementation() {
		}

		string IInvalidMetadataObject.InvalidObjectKind => "Implementation";

		/// <summary>
		/// Returns <paramref name="implementation"/> or the invalid implementation if it's <c>null</c>
		/// </summary>
		/// <param name="implementation">An implementation or <c>null</c></param>
		public static IImplementation IfNull(IImplementation? implementation) => implementation ?? Instance;

		/// <summary>
		/// A token without a row (<see cref="MDToken.IsNull"/> is <c>true</c>) in a table that doesn't exist
		/// </summary>
		public MDToken MDToken => new MDToken(InvalidTypeDefOrRef.InvalidTable, 0);

		/// <summary>
		/// Always 0, it can't be changed
		/// </summary>
		public uint Rid {
			get => 0;
			set { }
		}

		/// <summary>-1: it has no tag</summary>
		public int ImplementationTag => -1;

		/// <summary>-1: it has no tag</summary>
		public int HasCustomAttributeTag => -1;

		/// <summary>
		/// Always a new empty list: what's added to it is ignored
		/// </summary>
		public CustomAttributeCollection CustomAttributes => new CustomAttributeCollection();

		/// <inheritdoc/>
		public bool HasCustomAttributes => false;

		/// <summary>
		/// The name of an implementation that doesn't exist
		/// </summary>
		public string FullName => FullNameFactory.NULLVALUE;

		/// <summary>
		/// The name of an implementation that doesn't exist, it can't be changed
		/// </summary>
		[AllowNull]
		public UTF8String Name {
			get => invalidName;
			set { }
		}
		static readonly UTF8String invalidName = new UTF8String(FullNameFactory.NULLVALUE);

		/// <inheritdoc/>
		public override string ToString() => FullName;
	}
}
