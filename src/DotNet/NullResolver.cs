// dnlib: See LICENSE.txt for more info

namespace dnlib.DotNet {
	/// <summary>
	/// A resolver that always fails
	/// </summary>
	public sealed class NullResolver : IAssemblyResolver, IResolver {
		/// <summary>
		/// The one and only instance of this type
		/// </summary>
		public static readonly NullResolver Instance = new();

		NullResolver() {
		}

		/// <summary>
		/// Always <c>false</c>: <see cref="Instance"/> is shared, so setting it does nothing
		/// </summary>
		public bool ProjectWinMDRefs {
			get => false;
			set { }
		}

		/// <summary>
		/// Always <c>false</c>: <see cref="Instance"/> is shared, so setting it does nothing. Use a
		/// <see cref="Resolver"/> to resolve a reference to the global type.
		/// </summary>
		public bool TypeRefCanReferenceGlobalType {
			get => false;
			set { }
		}

		/// <inheritdoc/>
		public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) => null;

		/// <inheritdoc/>
		public TypeDef? Resolve(TypeRef? typeRef, ModuleDef? sourceModule) => null;

		/// <inheritdoc/>
		public IMemberForwarded? Resolve(MemberRef? memberRef) => null;
	}
}
