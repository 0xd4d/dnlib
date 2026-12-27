// dnlib: See LICENSE.txt for more info

namespace dnlib.DotNet {
	/// <summary>
	/// Finds a cycle of type forwarders. Each step searches the <c>ExportedType</c> rows of an assembly and calls the assembly
	/// resolver, so a cycle must be found long before <see cref="MaxForwarders"/>. It's Brent's algorithm, see
	/// <c>CycleDetector</c>.
	/// </summary>
	struct ForwarderCycleDetector {
		/// <summary>
		/// Same limit as the CLR, see coreclr: vm/clsload.cpp (const_cMaxTypeForwardingChainSize)
		/// </summary>
		public const int MaxForwarders = 1024;

		// Null until the first forwarder has been saved
		IAssemblyResolver? savedResolver;
		// Null if the forwarder's Implementation is invalid. The resolver can return an assembly for it.
		IAssembly? savedAssembly;
		ModuleDef? savedSourceModule;
		int savedIndex;
		int index;

		/// <summary>
		/// Called with the arguments of the assembly resolver before each call. Returns <c>true</c> if the forwarders are a
		/// cycle. A resolver that doesn't cache returns new assemblies each time, so the references are compared: the same
		/// arguments give the same assembly, and it has the same forwarder.
		/// </summary>
		/// <param name="assembly">The assembly that the type was moved to</param>
		/// <param name="resolver">The assembly resolver</param>
		/// <param name="sourceModule">The source module</param>
		public bool IsCycle(IAssembly? assembly, IAssemblyResolver resolver, ModuleDef? sourceModule) {
			if (resolver == savedResolver && AssemblyNameComparer.CompareAll.Equals(assembly, savedAssembly) && IsSameModule(sourceModule, savedSourceModule))
				return true;
			if (index >= savedIndex * 2) {
				savedAssembly = assembly;
				savedResolver = resolver;
				savedSourceModule = sourceModule;
				savedIndex = index;
			}
			index++;
			return false;
		}

		// The source module can also be a module of an assembly that the resolver returned, and it's a new object each time if
		// the resolver doesn't cache. This checks if it's the same file, not if a reference matches it like SigComparer does, so
		// it's strict (case sensitive): if it's wrong, a cycle is found later, but a valid chain is never stopped.
		static bool IsSameModule(ModuleDef? a, ModuleDef? b) =>
			a == b || (a is not null && b is not null && UTF8String.Equals(a.Name, b.Name) && a.Location == b.Location &&
				AssemblyNameComparer.CompareAll.Equals(a.Assembly, b.Assembly));
	}
}
