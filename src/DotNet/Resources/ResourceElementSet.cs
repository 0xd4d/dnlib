// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;

namespace dnlib.DotNet.Resources {
	/// <summary>
	/// Resource element set
	/// </summary>
	public sealed class ResourceElementSet {
		const string DefaultReaderTypeName = "System.Resources.ResourceReader";
		const string DeserializingReaderTypeName = "System.Resources.Extensions.DeserializingResourceReader";
		const string ResourcesExtensionsAssemblyName = "System.Resources.Extensions";

		/// <summary>
		/// Gets the reader type of a reader type name in the header of a .resources file, or <c>null</c> if it's
		/// another reader. Like the CLR (<c>ResourceManager.IsDefaultType()</c>): the type name is case sensitive,
		/// the assembly's simple name isn't and the rest of the assembly name (version, public key token) is ignored.
		/// The default reader is <c>System.Resources.ResourceReader</c> in <c>mscorlib</c> or without an
		/// assembly name. It's always <c>mscorlib</c>, also on .NET where the type is in System.Private.CoreLib: the
		/// name is a magic string, the CLR doesn't load the type.
		/// </summary>
		internal static ResourceReaderType? GetReaderType(string asmTypeName) {
			if (IsType(asmTypeName, DefaultReaderTypeName, "mscorlib", noAssemblyName: true))
				return ResourceReaderType.ResourceReader;
			// Not a default type: the CLR loads it with Type.GetType()
			if (IsType(asmTypeName, DeserializingReaderTypeName, ResourcesExtensionsAssemblyName, noAssemblyName: false))
				return ResourceReaderType.DeserializingResourceReader;
			return null;
		}

		static bool IsType(string asmTypeName, string typeName, string assemblySimpleName, bool noAssemblyName) {
			// Type.GetType() ignores white space before the name
			asmTypeName = asmTypeName.TrimStart();
			int firstComma = asmTypeName.IndexOf(',');
			int typeNameLength = firstComma >= 0 ? firstComma : asmTypeName.Length;
			if (typeNameLength != typeName.Length || string.CompareOrdinal(asmTypeName, 0, typeName, 0, typeNameLength) != 0)
				return false;
			if (firstComma < 0)
				return noAssemblyName;
			int secondComma = asmTypeName.IndexOf(',', firstComma + 1);
			int end = secondComma >= 0 ? secondComma : asmTypeName.Length;
			var simpleName = asmTypeName.Substring(firstComma + 1, end - (firstComma + 1)).Trim();
			return StringComparer.OrdinalIgnoreCase.Equals(simpleName, assemblySimpleName);
		}

		// An element is null if it was replaced by a renamed element that's already in the set
		readonly List<ResourceElement?> elements = [];
		// Name -> index in elements. An element can be renamed after it was added, so the name can be an old name.
		readonly Dictionary<string, int> nameToIndex = new(StringComparer.Ordinal);
		readonly Dictionary<ResourceElement, int> elementToIndex = [];

		/// <summary>
		/// The ResourceReader type name used by this set
		/// </summary>
		public string ResourceReaderTypeName { get; }

		/// <summary>
		/// The ResourceSet type name used by this set
		/// </summary>
		public string ResourceSetTypeName { get; }

		/// <summary>
		/// The type of resource reader used to read this set
		/// </summary>
		public ResourceReaderType ReaderType { get; }

		/// <summary>
		/// <c>true</c> if the file that was read has invalid resources, eg. with an offset that's not in the file or with
		/// data that can't be read. They're not in this set, so they're lost if the resources are written again. The CLR
		/// only throws when it reads such a resource.
		/// </summary>
		public bool HasInvalidResources { get; internal set; }

		/// <summary>
		/// Format version of the resource set
		/// </summary>
		public int FormatVersion { get; internal set; }

		/// <summary>
		///	Creates a new <see cref="ResourceElementSet"/> instance
		/// </summary>
		/// <param name="resourceReaderTypeName">The ResourceReader type name to use</param>
		/// <param name="resourceSetTypeName">The ResourceSet type name to use</param>
		/// <param name="readerType"></param>
		internal ResourceElementSet(string resourceReaderTypeName, string resourceSetTypeName, ResourceReaderType readerType) {
			ResourceReaderTypeName = resourceReaderTypeName;
			ResourceSetTypeName = resourceSetTypeName;
			ReaderType = readerType;
		}

		/// <summary>
		/// Gets the number of elements in the set
		/// </summary>
		public int Count => elementToIndex.Count;

		/// <summary>
		/// Gets all resource elements
		/// </summary>
		public IEnumerable<ResourceElement> ResourceElements {
			get {
				// The caller can replace elements in the loop, but new elements aren't returned
				int count = elements.Count;
				for (int i = 0; i < count; i++) {
					if (elements[i] is ResourceElement elem)
						yield return elem;
				}
			}
		}

		/// <summary>
		/// Adds a new resource to the set, overwriting any existing resource with the same name.
		/// If a resource in the set is renamed, add it again.
		/// </summary>
		/// <param name="elem"></param>
		public void Add(ResourceElement elem) {
			bool isInSet = elementToIndex.TryGetValue(elem, out int index);
			if (nameToIndex.TryGetValue(elem.Name, out int oldIndex) && elements[oldIndex] is ResourceElement oldElem && !ReferenceEquals(oldElem, elem)) {
				if (oldElem.Name == elem.Name) {
					elementToIndex.Remove(oldElem);
					if (isInSet)
						elements[oldIndex] = null;
					else {
						elements[oldIndex] = elem;
						elementToIndex.Add(elem, oldIndex);
						return;
					}
				}
				// The old element was renamed: it's another resource now
				else if (!nameToIndex.TryGetValue(oldElem.Name, out int otherIndex) || elements[otherIndex] is null)
					nameToIndex[oldElem.Name] = oldIndex;
			}
			if (!isInSet) {
				index = elements.Count;
				elements.Add(elem);
				elementToIndex.Add(elem, index);
			}
			nameToIndex[elem.Name] = index;
		}

		/// <summary>
		/// Creates a new <see cref="ResourceElementSet"/> instance for a DeserializingResourceReader
		/// </summary>
		/// <param name="extensionAssemblyVersion">Version of System.Resources.Extensions assembly to use</param>
		/// <param name="formatVersion">Resource format version, the default is 2</param>
		public static ResourceElementSet CreateForDeserializingResourceReader(Version extensionAssemblyVersion, int formatVersion = 2) {
			var extensionAssemblyFullName = $"System.Resources.Extensions, Version={extensionAssemblyVersion.ToString(4)}, Culture=neutral, PublicKeyToken=cc7b13ffcd2ddd51";
			return new ResourceElementSet($"System.Resources.Extensions.DeserializingResourceReader, {extensionAssemblyFullName}", $"System.Resources.Extensions.RuntimeResourceSet, {extensionAssemblyFullName}", ResourceReaderType.DeserializingResourceReader) {
				FormatVersion = formatVersion
			};
		}

		/// <summary>
		/// Creates a new <see cref="ResourceElementSet"/> instance for a ResourceReader
		/// </summary>
		/// <param name="module">Module in which the set will reside</param>
		/// /// <param name="formatVersion">Resource format version, the default is 2</param>
		public static ResourceElementSet CreateForResourceReader(ModuleDef module, int formatVersion = 2) {
			// It must be mscorlib, not the corlib of the module (eg. System.Runtime): the CLR only uses its
			// ResourceReader if the assembly's simple name is mscorlib (see GetReaderType()). MSBuild also writes
			// mscorlib 4.0.0.0 for .NET Core and .NET 5+.
			string mscorlibFullName;
			if (module.CorLibTypes.AssemblyRef.Name == "mscorlib")
				mscorlibFullName = module.CorLibTypes.AssemblyRef.FullName;
			else
				mscorlibFullName = "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
			return new ResourceElementSet($"{DefaultReaderTypeName}, {mscorlibFullName}", "System.Resources.RuntimeResourceSet", ResourceReaderType.ResourceReader) {
				FormatVersion = formatVersion
			};
		}

		/// <summary>
		/// Creates a new <see cref="ResourceElementSet"/> instance for a ResourceReader
		/// </summary>
		/// <param name="mscorlibVersion">mscorlib assembly version</param>
		/// <param name="formatVersion">Resource format version, the default is 2</param>
		public static ResourceElementSet CreateForResourceReader(Version mscorlibVersion, int formatVersion = 2) =>
			new(
				$"System.Resources.ResourceReader, mscorlib, Version={mscorlibVersion.ToString(4)}, Culture=neutral, PublicKeyToken=b77a5c561934e089",
				"System.Resources.RuntimeResourceSet", ResourceReaderType.ResourceReader) {
				FormatVersion = formatVersion
			};

		/// <summary>
		/// Creates a new <see cref="ResourceElementSet"/> instance based on this instance
		/// </summary>
		/// <returns></returns>
		public ResourceElementSet Clone() => new(ResourceReaderTypeName, ResourceSetTypeName, ReaderType) {
			FormatVersion = FormatVersion
		};
	}
}
