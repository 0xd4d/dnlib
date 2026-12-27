// dnlib: See LICENSE.txt for more info

namespace dnlib.DotNet {
	/// <summary>
	/// Interface to get the full name of a type
	/// </summary>
	public interface IType : IFullName, IOwnerModule, ICodedToken, IGenericParameterProvider, IContainsGenericParameter {
		/// <summary>
		/// <c>true</c> if it's a value type
		/// </summary>
		/// <remarks>It's always <c>false</c> if it's a generic parameter, also if it has the <c>struct</c> constraint (see
		/// <see cref="GenericParam.HasNotNullableValueTypeConstraint"/>): the owner of a generic parameter isn't always known.</remarks>
		bool IsValueType { get; }

		/// <summary>
		/// Returns the name of this type
		/// </summary>
		string TypeName { get; }

		/// <summary>
		/// Returns the reflection name of this type
		/// </summary>
		string ReflectionName { get; }

		/// <summary>
		/// Returns the namespace of this type
		/// </summary>
		string Namespace { get; }

		/// <summary>
		/// Returns the reflection namespace of this type. Like <see cref="System.Type.Namespace"/>, the namespace of a
		/// nested type is the namespace of its outermost declaring type, and the namespace of a generic parameter with
		/// a known owner is the namespace of the type that declares it. It's an empty string if there's no namespace
		/// (<see cref="System.Type.Namespace"/> is <c>null</c> then).
		/// </summary>
		string ReflectionNamespace { get; }

		/// <summary>
		/// Returns the reflection full name of this type. It's an empty string if it's a generic parameter or a type
		/// made of one, eg. <c>T[]</c> or <c>List&lt;T&gt;</c> (<see cref="System.Type.FullName"/> is <c>null</c> then).
		/// A generic type with its own type parameters (eg. <c>G&lt;T&gt;</c> in <c>G&lt;T&gt;</c>) is the generic
		/// type definition in reflection, and its name is the generic type's name (eg. <c>G`1</c>, and <c>G`1[]</c>
		/// for an array of it). See also <see cref="AssemblyQualifiedName"/>.
		/// </summary>
		string ReflectionFullName { get; }

		/// <summary>
		/// Returns the reflection name of this type, and includes the assembly name where the
		/// type is located. It can be passed to <see cref="System.Type.GetType(string)"/> to
		/// load the type. It's an empty string if <see cref="ReflectionFullName"/> is (a generic parameter or a type
		/// made of one, except a generic type with its own type parameters: <see cref="System.Type.AssemblyQualifiedName"/>
		/// is <c>null</c> then).
		/// </summary>
		string AssemblyQualifiedName { get; }

		/// <summary>
		/// Gets the assembly where this type is defined
		/// </summary>
		IAssembly? DefinitionAssembly { get; }

		/// <summary>
		/// Gets the scope, which is different from <see cref="DefinitionAssembly"/> since it
		/// can differentiate between modules within the same assembly.
		/// </summary>
		IScope? Scope { get; }

		/// <summary>
		/// Gets the type whose scope is returned by <see cref="Scope"/> and whose assembly
		/// is returned by <see cref="DefinitionAssembly"/>. This is always a
		/// <see cref="TypeDef"/>, <see cref="TypeRef"/> or <c>null</c>. It can also be a
		/// nested <see cref="TypeRef"/>.
		/// For example, if this type is a System.String&amp;, then this value is a System.String.
		/// If it's a generic instance type (eg. List&lt;int&gt;), then the generic type is
		/// returned (eg. List&lt;T&gt;). In other words, the first <see cref="TypeDef"/> or
		/// <see cref="TypeRef"/> that is found (without searching generic arguments) is returned.
		/// </summary>
		ITypeDefOrRef? ScopeType { get; }

		/// <summary>
		/// <c>true</c> if it's an integer or a floating point type
		/// </summary>
		bool IsPrimitive { get; }
	}

	/// <summary>
	/// Implemented by types and calling convention signatures.
	/// </summary>
	public interface IContainsGenericParameter {
		/// <summary>
		/// <c>true</c> if this contains a <see cref="GenericVar"/> or a <see cref="GenericMVar"/>.
		/// </summary>
		bool ContainsGenericParameter { get; }
	}
	interface IContainsGenericParameter2 {
		bool ContainsGenericParameter { get; }
	}

	public static partial class Extensions {
		/// <summary>
		/// Returns <see cref="IType.ScopeType"/>, but if it's a nested <see cref="TypeRef"/>,
		/// return the non-nested <see cref="TypeRef"/>
		/// </summary>
		/// <param name="type">this</param>
		/// <returns>The scope type or <c>null</c> if the enclosing <see cref="TypeRef"/>s form a cycle or there are too
		/// many of them (like the CLR, a <see cref="TypeRef"/> and its enclosing <see cref="TypeRef"/>s can be at most 1000)</returns>
		public static ITypeDefOrRef? GetNonNestedTypeRefScope(this IType? type) {
			if (type is null)
				return null;
			var scopeType = type.ScopeType;
			if (scopeType is not TypeRef tr)
				return scopeType;
			return TypeRef.GetNonNestedTypeRef(tr);
		}
	}
}
