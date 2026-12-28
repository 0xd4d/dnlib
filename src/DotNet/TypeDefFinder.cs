// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Text;
using dnlib.Threading;
using dnlib.Utils;

namespace dnlib.DotNet {
	/// <summary>
	/// Finds <see cref="TypeDef"/>s
	/// </summary>
	sealed class TypeDefFinder : ITypeDefFinder, IDisposable {
		// A TypeRef doesn't match the global type or a type nested in it, like the CLR: its type hash table
		// (clsload.cpp PopulateAvailableClassHashTable()) doesn't have them
		// The names are the names in the file: the Resolver has already projected a reference to a type of a WinMD file.
		internal const SigComparerOptions TypeComparerOptions = SigComparerOptions.DontCompareTypeScope | SigComparerOptions.DontProjectWinMDRefs;
		const SigComparerOptions GlobalTypeComparerOptions = TypeComparerOptions | SigComparerOptions.TypeRefCanReferenceGlobalType;
		Dictionary<ITypeDefOrRef, TypeDef> typeRefCache = new(new TypeEqualityComparer(TypeComparerOptions));
		Dictionary<string, TypeDef> normalNameCache = new(StringComparer.Ordinal);
		Dictionary<string, TypeDef> reflectionNameCache = new(StringComparer.Ordinal);
		readonly StringBuilder sb = new();
		IEnumerator<TypeDef>? typeEnumerator;
		readonly IList<TypeDef> rootTypes;
		readonly NonRecursiveLock theLock = NonRecursiveLock.Create();

		/// <summary>
		/// <c>true</c> if the <see cref="TypeDef"/> cache is enabled. <c>false</c> if the cache
		/// is disabled and a slower <c>O(n)</c> lookup is performed.
		/// </summary>
		public bool IsCacheEnabled {
			get {
				theLock.Enter();
				try {
					return IsCacheEnabled_NoLock;
				}
				finally {
					theLock.Exit();
				}
			}
			set {
				theLock.Enter();
				try {
					IsCacheEnabled_NoLock = value;
				}
				finally {
					theLock.Exit();
				}
			}
		}

		bool IsCacheEnabled_NoLock {
			get;
			set {
				if (field == value)
					return;
				typeEnumerator?.Dispose();
				typeEnumerator = null;

				typeRefCache.Clear();
				normalNameCache.Clear();
				reflectionNameCache.Clear();

				if (value)
					InitializeTypeEnumerator();

				field = value;
			}
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="rootTypes">All root types. All their nested types are also included.</param>
		/// <exception cref="ArgumentNullException">If <paramref name="rootTypes"/> is <c>null</c></exception>
		public TypeDefFinder(IList<TypeDef> rootTypes) => this.rootTypes = rootTypes ?? throw new ArgumentNullException(nameof(rootTypes));

		void InitializeTypeEnumerator() {
			typeEnumerator?.Dispose();
			typeEnumerator = null;
			// The CLR uses the last type if several have the same name, so search from the end
			typeEnumerator = AllTypesHelper.TypesReverse(rootTypes).GetEnumerator();
		}

		/// <summary>
		/// Resets the cache (clears all cached elements). Use this method if the cache is
		/// enabled but some of the types have been modified (eg. removed, added, renamed).
		/// </summary>
		public void ResetCache() {
			theLock.Enter();
			try {
				bool old = IsCacheEnabled_NoLock;
				IsCacheEnabled_NoLock = false;
				IsCacheEnabled_NoLock = old;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <inheritdoc/>
		public TypeDef? Find(string fullName, bool isReflectionName) {
			if (fullName is null)
				return null;
			theLock.Enter();
			try {
				if (IsCacheEnabled_NoLock)
					return isReflectionName ? FindCacheReflection(fullName) : FindCacheNormal(fullName);
				return isReflectionName ? FindSlowReflection(fullName) : FindSlowNormal(fullName);
			}
			finally {
				theLock.Exit();
			}
		}

		/// <inheritdoc/>
		public TypeDef? Find(TypeRef? typeRef) => Find(typeRef, false);

		/// <summary>
		/// Finds a type
		/// </summary>
		/// <param name="typeRef">The type</param>
		/// <param name="canReferenceGlobalType"><c>true</c> if <paramref name="typeRef"/> can reference the global type
		/// or a type nested in it (see <see cref="Resolver.TypeRefCanReferenceGlobalType"/>)</param>
		/// <returns>The type or <c>null</c> if it wasn't found</returns>
		internal TypeDef? Find(TypeRef? typeRef, bool canReferenceGlobalType) {
			if (typeRef is null)
				return null;
			theLock.Enter();
			try {
				var type = IsCacheEnabled_NoLock ? FindCache(typeRef) : FindSlow(typeRef);
				if (type is null && canReferenceGlobalType)
					type = FindInGlobalType(typeRef);
				return type;
			}
			finally {
				theLock.Exit();
			}
		}

		// Finds the global type or a type nested in it. The normal search doesn't find them, so only they are
		// checked, the last one first like the normal search.
		TypeDef? FindInGlobalType(TypeRef typeRef) {
			if (rootTypes.Count == 0 || rootTypes[0] is not TypeDef globalType)
				return null;
			var comparer = new SigComparer(GlobalTypeComparerOptions);
			foreach (var type in AllTypesHelper.TypesReverse([globalType])) {
				if (comparer.Equals(type, typeRef))
					return type;
			}
			return null;
		}

		TypeDef? FindCache(TypeRef typeRef) {
			if (typeRefCache.TryGetValue(typeRef, out var cachedType))
				return cachedType;

			// Build the cache lazily
			var comparer = new SigComparer(TypeComparerOptions);
			while (true) {
				cachedType = GetNextTypeDefCache();
				if (cachedType is null || comparer.Equals(cachedType, typeRef))
					return cachedType;
			}
		}

		TypeDef? FindCacheReflection(string fullName) {
			if (reflectionNameCache.TryGetValue(fullName, out var cachedType))
				return cachedType;

			// Build the cache lazily
			while (true) {
				cachedType = GetNextTypeDefCache();
				if (cachedType is null)
					return cachedType;
				sb.Length = 0;
				if (FullNameFactory.FullName(cachedType, true, null, sb) == fullName)
					return cachedType;
			}
		}

		TypeDef? FindCacheNormal(string fullName) {
			if (normalNameCache.TryGetValue(fullName, out var cachedType))
				return cachedType;

			// Build the cache lazily
			while (true) {
				cachedType = GetNextTypeDefCache();
				if (cachedType is null)
					return cachedType;
				sb.Length = 0;
				if (FullNameFactory.FullName(cachedType, false, null, sb) == fullName)
					return cachedType;
			}
		}

		TypeDef? FindSlow(TypeRef typeRef) {
			var comparer = new SigComparer(TypeComparerOptions);
			if (GetTypeRefAndEnclosingTypes(typeRef) is TypeRef[] typeRefs)
				return FindLastType(ref comparer, rootTypes, typeRefs, 0);

			// Too many enclosing types
			InitializeTypeEnumerator();
			while (true) {
				var type = GetNextTypeDef();
				if (type is null || comparer.Equals(type, typeRef))
					return type;
			}
		}

		/// <summary>
		/// Finds the same type as a search of all types and their nested types from the end, but only the names of most types
		/// are compared, and only the nested types of the enclosing types are checked
		/// </summary>
		/// <param name="comparer">Created with <see cref="TypeComparerOptions"/></param>
		/// <param name="types">The types to search</param>
		/// <param name="typeRefs">See <see cref="GetTypeRefAndEnclosingTypes"/></param>
		/// <param name="level">Index in <paramref name="typeRefs"/> of the type that <paramref name="types"/> could have</param>
		internal static TypeDef? FindLastType(ref SigComparer comparer, IList<TypeDef> types, TypeRef[] typeRefs, int level) {
			var typeRef = typeRefs[level];
			var name = typeRef.Name;
			int index = int.MaxValue;
			while (LazyListUtils.FindPrevious(types, ref index, a => UTF8String.Equals(a.Name, name)) is TypeDef type) {
				if (!comparer.Equals(type, typeRef))
					continue;
				var result = level == typeRefs.Length - 1 ? type : FindLastType(ref comparer, type.NestedTypes, typeRefs, level + 1);
				if (result is not null)
					return result;
			}
			return null;
		}

		// Gets the type and all its enclosing types, starting with the non-nested type, or null if there are too many
		internal static TypeRef[]? GetTypeRefAndEnclosingTypes(TypeRef typeRef) {
			const int MaxNestedLevels = 50;
			int levels = 1;
			for (var tr = typeRef; tr.ResolutionScope is TypeRef enclosingType; tr = enclosingType) {
				if (++levels > MaxNestedLevels)
					return null;
			}
			var typeRefs = new TypeRef[levels];
			typeRefs[levels - 1] = typeRef;
			for (int i = levels - 2; i >= 0; i--)
				typeRefs[i] = (TypeRef)typeRefs[i + 1].ResolutionScope!;
			return typeRefs;
		}

		TypeDef? FindSlowReflection(string fullName) {
			InitializeTypeEnumerator();
			while (true) {
				var type = GetNextTypeDef();
				if (type is null)
					return type;
				sb.Length = 0;
				if (FullNameFactory.FullName(type, true, null, sb) == fullName)
					return type;
			}
		}

		TypeDef? FindSlowNormal(string fullName) {
			InitializeTypeEnumerator();
			while (true) {
				var type = GetNextTypeDef();
				if (type is null)
					return type;
				sb.Length = 0;
				if (FullNameFactory.FullName(type, false, null, sb) == fullName)
					return type;
			}
		}

		/// <summary>
		/// Gets the next <see cref="TypeDef"/> or <c>null</c> if there are no more left
		/// </summary>
		/// <returns>The next <see cref="TypeDef"/> or <c>null</c> if none</returns>
		TypeDef? GetNextTypeDef() {
			while (typeEnumerator!.MoveNext()) {
				var type = typeEnumerator.Current;
				if (type is not null)
					return type;
			}
			return null;
		}

		/// <summary>
		/// Gets the next <see cref="TypeDef"/> or <c>null</c> if there are no more left.
		/// The cache is updated with the returned <see cref="TypeDef"/> before the method
		/// returns.
		/// </summary>
		/// <returns>The next <see cref="TypeDef"/> or <c>null</c> if none</returns>
		TypeDef? GetNextTypeDefCache() {
			var type = GetNextTypeDef();
			if (type is null)
				return null;

			// Only insert it if another type with the exact same sig/name isn't already in the cache: the
			// types are read from the end, so the type that's already there is the last one, which the CLR
			// uses. This should only happen with some obfuscated assemblies.

			if (!typeRefCache.ContainsKey(type))
				typeRefCache[type] = type;
			string fn;
			sb.Length = 0;
			if (!normalNameCache.ContainsKey(fn = FullNameFactory.FullName(type, false, null, sb)))
				normalNameCache[fn] = type;
			sb.Length = 0;
			if (!reflectionNameCache.ContainsKey(fn = FullNameFactory.FullName(type, true, null, sb)))
				reflectionNameCache[fn] = type;

			return type;
		}

		/// <inheritdoc/>
		public void Dispose() {
			theLock.Enter();
			try {
				typeEnumerator?.Dispose();
				typeEnumerator = null;
				typeRefCache = null!;
				normalNameCache = null!;
				reflectionNameCache = null!;
			}
			finally {
				theLock.Exit();
			}
		}
	}
}
