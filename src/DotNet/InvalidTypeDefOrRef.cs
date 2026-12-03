// dnlib: See LICENSE.txt for more info

using System.Diagnostics.CodeAnalysis;
using dnlib.DotNet.MD;

namespace dnlib.DotNet {
	/// <summary>
	/// The invalid type reference. dnlib uses it instead of <c>null</c> where a <see cref="ITypeDefOrRef"/> must
	/// exist: when a type token couldn't be read (invalid metadata), and when <c>null</c> is passed to a
	/// constructor or property setter that needs a type. It's not a <see cref="TypeDef"/>, a
	/// <see cref="TypeRef"/> or a <see cref="TypeSpec"/>, it has no name, no module and no token that can be
	/// written, it's only equal to itself and the writer reports an error when it finds it. There's only one
	/// instance, every module uses it and it can't be changed: writes to it are ignored.
	/// Use <see cref="Extensions.IsInvalid(ICodedToken?)"/> to check for it.
	/// </summary>
	sealed class InvalidTypeDefOrRef : ITypeDefOrRef, IInvalidMetadataObject {
		/// <summary>
		/// The only instance
		/// </summary>
		public static readonly InvalidTypeDefOrRef Instance = new InvalidTypeDefOrRef();

		// A table that doesn't exist: code that checks the table of a token finds no table it knows (like
		// it finds no object if it gets null), and the token can't be encoded as a coded token
		internal const Table InvalidTable = (Table)0xFF;

		string IInvalidMetadataObject.InvalidObjectKind => "TypeDefOrRef";

		InvalidTypeDefOrRef() {
		}

		/// <summary>
		/// Returns <paramref name="type"/> or the invalid type reference if it's <c>null</c>
		/// </summary>
		/// <param name="type">A type or <c>null</c></param>
		public static ITypeDefOrRef IfNull(ITypeDefOrRef? type) => type ?? Instance;

		/// <summary>
		/// Returns <paramref name="type"/> or <c>null</c> if it's the invalid type reference. Used where a
		/// type is optional and <c>null</c> means that there's no type.
		/// </summary>
		/// <param name="type">A type or <c>null</c></param>
		public static ITypeDefOrRef? ToNull(ITypeDefOrRef? type) => type is InvalidTypeDefOrRef ? null : type;

		/// <summary>
		/// A token without a row (<see cref="MDToken.IsNull"/> is <c>true</c>) in a table that doesn't exist
		/// </summary>
		public MDToken MDToken => new MDToken(InvalidTable, 0);

		/// <summary>
		/// Always 0, it can't be changed
		/// </summary>
		public uint Rid {
			get => 0;
			set { }
		}

		/// <summary>-1: it has no tag</summary>
		public int TypeDefOrRefTag => -1;

		/// <summary>-1: it has no tag</summary>
		public int HasCustomAttributeTag => -1;

		/// <summary>-1: it has no tag</summary>
		public int MemberRefParentTag => -1;

		/// <summary>
		/// Always a new empty list: what's added to it is ignored
		/// </summary>
		public CustomAttributeCollection CustomAttributes => new CustomAttributeCollection();

		/// <inheritdoc/>
		public bool HasCustomAttributes => false;

		/// <inheritdoc/>
		public string FullName => FullNameFactory.FullName(this, false, null, null);

		/// <summary>
		/// The name of a type that doesn't exist, it can't be changed
		/// </summary>
		[AllowNull]
		public UTF8String Name {
			get => invalidName;
			set { }
		}
		static readonly UTF8String invalidName = new UTF8String(FullNameFactory.NULLVALUE);

		/// <inheritdoc/>
		public string TypeName => FullNameFactory.Name(this, false, null);

		/// <inheritdoc/>
		public string ReflectionName => FullNameFactory.Name(this, true, null);

		/// <summary>
		/// An empty string: only the name says that the type doesn't exist
		/// </summary>
		public string Namespace => string.Empty;

		/// <summary>
		/// An empty string: only the name says that the type doesn't exist
		/// </summary>
		public string ReflectionNamespace => string.Empty;

		/// <inheritdoc/>
		public string ReflectionFullName => FullNameFactory.FullName(this, true, null, null);

		/// <inheritdoc/>
		public string AssemblyQualifiedName => FullNameFactory.AssemblyQualifiedName(this, null, null);

		/// <inheritdoc/>
		public IAssembly? DefinitionAssembly => null;

		/// <inheritdoc/>
		public IScope? Scope => null;

		/// <inheritdoc/>
		public ITypeDefOrRef? ScopeType => null;

		/// <inheritdoc/>
		public ModuleDef? Module => null;

		/// <inheritdoc/>
		public ModuleDef ModuleOrThrow => OrThrowHelper.NotNullOptional(Module, nameof(Module));

		/// <inheritdoc/>
		public ITypeDefOrRef? DeclaringType => null;

		/// <inheritdoc/>
		public ITypeDefOrRef DeclaringTypeOrThrow => OrThrowHelper.NotNullOptional(DeclaringType, nameof(DeclaringType));

		/// <inheritdoc/>
		public bool IsValueType => false;

		/// <inheritdoc/>
		public bool IsPrimitive => false;

		/// <inheritdoc/>
		public bool ContainsGenericParameter => false;

		/// <inheritdoc/>
		public int NumberOfGenericParameters => 0;

		/// <inheritdoc/>
		public bool IsType => true;

		/// <inheritdoc/>
		public bool IsMethod => false;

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
	/// Implemented by the objects that dnlib uses instead of <c>null</c> where a value must exist, see
	/// <see cref="Extensions.IsInvalid(ICodedToken?)"/>
	/// </summary>
	interface IInvalidMetadataObject {
		/// <summary>
		/// What it is, for the writer's error message, eg. <c>TypeDefOrRef</c>
		/// </summary>
		string InvalidObjectKind { get; }
	}

	public static partial class Extensions {
		/// <summary>
		/// Returns <c>true</c> if it's an invalid object. dnlib uses one instead of <c>null</c> where a value
		/// must exist (eg. the type of a <see cref="ClassSig"/>, an implemented interface, a custom modifier,
		/// the class of a <see cref="MemberRef"/>): when its token couldn't be read (invalid metadata), and when
		/// <c>null</c> is passed to a constructor or property setter that needs a value. An invalid object is
		/// none of the classes that the value can be (eg. the invalid type reference isn't a
		/// <see cref="TypeDef"/>, a <see cref="TypeRef"/> or a <see cref="TypeSpec"/>), it has no name and no
		/// module, it's only equal to itself, it can't be changed and it can't be written to a file: the writer
		/// reports an error. <c>null</c> is not an invalid object: a value that's optional (eg. a base type)
		/// is still <c>null</c> if there's none. It also returns <c>true</c> for the invalid type, like
		/// <see cref="TypeSig.IsInvalid"/>.
		/// </summary>
		/// <param name="token">The object or <c>null</c></param>
		/// <returns><c>true</c> if it's an invalid object, <c>false</c> if it's <c>null</c> or any other object</returns>
		public static bool IsInvalid([NotNullWhen(true)] this ICodedToken? token) => token is IInvalidMetadataObject;
	}
}
