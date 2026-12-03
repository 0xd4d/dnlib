// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace dnlib.DotNet {
	/// <summary>
	/// An assembly resolver that caches the assemblies it resolves (<see cref="AssemblyResolver"/> and
	/// <see cref="DotNetAssemblyResolver"/>)
	/// </summary>
	public interface ICachingAssemblyResolver : IAssemblyResolver {
		/// <summary>
		/// Gets/sets the <see cref="ModuleContext"/> of the resolved assemblies. If it's <c>null</c>, the
		/// source module's context is used.
		/// </summary>
		ModuleContext? DefaultModuleContext { get; set; }

		/// <summary>
		/// <c>true</c> to enable the <see cref="TypeDef"/> cache of the resolved modules
		/// (<see cref="ModuleDef.EnableTypeDefFindCache"/>)
		/// </summary>
		bool EnableTypeDefCache { get; set; }

		/// <summary>
		/// Directories that are searched before the standard locations
		/// </summary>
		IList<string> PreSearchPaths { get; }

		/// <summary>
		/// Directories that are searched after the standard locations
		/// </summary>
		IList<string> PostSearchPaths { get; }

		/// <summary>
		/// Adds a module's assembly to the cache
		/// </summary>
		/// <param name="module">The module</param>
		/// <returns><c>true</c> if its assembly is cached, <c>false</c> if another assembly with the same name is
		/// cached or if <paramref name="module"/> or its assembly is <c>null</c></returns>
		bool AddToCache([NotNullWhen(true)] ModuleDef? module);

		/// <summary>
		/// Adds an assembly to the cache
		/// </summary>
		/// <param name="asm">The assembly</param>
		/// <returns><c>true</c> if it's cached, <c>false</c> if another assembly with the same name is cached or if
		/// <paramref name="asm"/> is <c>null</c></returns>
		bool AddToCache([NotNullWhen(true)] AssemblyDef? asm);

		/// <summary>
		/// Removes a module's assembly from the cache
		/// </summary>
		/// <param name="module">The module</param>
		/// <returns><c>true</c> if it was removed</returns>
		bool Remove([NotNullWhen(true)] ModuleDef? module);

		/// <summary>
		/// Removes an assembly from the cache
		/// </summary>
		/// <param name="asm">The assembly</param>
		/// <returns><c>true</c> if it was removed</returns>
		bool Remove([NotNullWhen(true)] AssemblyDef? asm);

		/// <summary>
		/// Clears the cache and calls <see cref="IDisposable.Dispose()"/> on each cached module.
		/// <br/>
		/// <br/>
		/// NOTE: This will dispose of the main module too if you added it to the cache or if it was
		/// added by <see cref="AssemblyResolverFactory.Create(ModuleDef, AssemblyResolverFactoryOptions?)"/>.
		/// Call <see cref="Remove(ModuleDef?)"/> to remove the module if you don't want to dispose of it.
		/// </summary>
		void Clear();

		/// <summary>
		/// Gets the cached assemblies
		/// </summary>
		/// <returns>The cached assemblies</returns>
		IEnumerable<AssemblyDef> GetCachedAssemblies();
	}
}
