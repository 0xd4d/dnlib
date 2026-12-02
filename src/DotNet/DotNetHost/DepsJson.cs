// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;

namespace dnlib.DotNet.DotNetHost {
	enum DepsAssetType {
		Runtime,
		Resources,
		Native,
	}

	sealed class DepsAsset {
		// File name without the extension
		public readonly string Name;
		// Relative path with the separators of this OS
		public readonly string RelativePath;
		public readonly DepsVersion AssemblyVersion;
		public readonly DepsVersion FileVersion;
		public readonly string LocalPath;

		public DepsAsset(string name, string relativePath, DepsVersion assemblyVersion, DepsVersion fileVersion, string localPath) {
			Name = name;
			RelativePath = DepsJson.NormalizeSeparators(relativePath);
			AssemblyVersion = assemblyVersion;
			FileVersion = fileVersion;
			LocalPath = localPath.Length == 0 ? string.Empty : DepsJson.NormalizeSeparators(localPath);
		}

		public DepsAsset WithName(string name) => new DepsAsset(name, RelativePath, AssemblyVersion, FileVersion, LocalPath);
	}

	/// <summary>
	/// An asset of a library in a deps.json file
	/// </summary>
	sealed class DepsEntry {
		public string LibraryName = string.Empty;
		public string LibraryVersion = string.Empty;
		public string LibraryType = string.Empty;
		public string LibraryPath = string.Empty;
		public DepsAssetType AssetType;
		public bool IsRidSpecific;
		public DepsAsset Asset = null!;

		// The host's deps_entry_t::to_dir_path()
		public string? ToDirPath(string baseDir) {
			if (Asset.LocalPath.Length != 0)
				return DepsJson.Combine(baseDir, Asset.LocalPath);
			if (LibraryType == "runtimepack")
				return DepsJson.Combine(baseDir, Asset.RelativePath);
			string relativePath;
			if (AssetType == DepsAssetType.Resources) {
				// <base>/<culture>/<name>.dll
				var ietfDir = DepsJson.GetHostDirectory(Asset.RelativePath);
				ietfDir = DepsJson.GetFileName(ietfDir.Substring(0, ietfDir.Length - 1));
				relativePath = DepsJson.Join(ietfDir, DepsJson.GetFileName(Asset.RelativePath));
			}
			else
				relativePath = DepsJson.GetFileName(Asset.RelativePath);
			return DepsJson.Combine(baseDir, relativePath);
		}

		// The host's deps_entry_t::to_package_path()
		public string? ToPackagePath(string baseDir) => DepsJson.Combine(baseDir, Asset.RelativePath);

		// The host's deps_entry_t::to_library_package_path()
		public string? ToLibraryPackagePath(string baseDir) {
			if (baseDir.Length == 0)
				return null;
			string? newBase;
			if (LibraryPath.Length == 0) {
				var dir = DepsJson.Combine(baseDir, LibraryName);
				newBase = dir is null ? null : DepsJson.Combine(dir, LibraryVersion);
			}
			else
				newBase = DepsJson.Combine(baseDir, LibraryPath);
			return newBase is null ? null : ToPackagePath(newBase);
		}
	}

	/// <summary>
	/// A deps.json file
	/// </summary>
	sealed class DepsJson {
		static readonly string[] knownAssetTypes = new string[] { "runtime", "resources", "native" };

		public readonly string Path;
		public bool Exists;
		public bool IsValid;
		readonly List<DepsEntry>[] entries = new List<DepsEntry>[] { new List<DepsEntry>(), new List<DepsEntry>(), new List<DepsEntry>() };
		// Libraries ("name/version") with assets
		readonly HashSet<string> packages = new HashSet<string>(StringComparer.Ordinal);

		DepsJson(string path) => Path = path;

		public List<DepsEntry> GetEntries(DepsAssetType type) => entries[(int)type];

		public bool HasPackage(string name, string version) => packages.Contains(name + "/" + version);

		internal static string NormalizeSeparators(string path) {
			char other = System.IO.Path.DirectorySeparatorChar == '/' ? '\\' : '/';
			return path.Replace(other, System.IO.Path.DirectorySeparatorChar);
		}

		// The host's append_path(): only joins the strings. Path.Combine() would return a rooted relativePath (eg.
		// "/etc/x.dll" or "\\\\server\\share\\x.dll" from a deps.json file) and leave the base directory.
		internal static string? Combine(string baseDir, string relativePath) {
			if (baseDir.Length == 0)
				return null;
			return Join(baseDir, relativePath);
		}

		internal static string Join(string path1, string path2) {
			if (path2.Length == 0)
				return path1;
			if (path1.Length == 0)
				return path2;
			char sep = System.IO.Path.DirectorySeparatorChar;
			if (path1[path1.Length - 1] != sep && path2[0] != sep)
				return path1 + sep.ToString() + path2;
			return path1 + path2;
		}

		// The host's get_directory(): the directory with a trailing separator; a path without a separator is
		// itself a directory (get_directory("x.dll") == "x.dll/")
		internal static string GetHostDirectory(string path) {
			char sep = System.IO.Path.DirectorySeparatorChar;
			int len = path.Length;
			while (len > 0 && path[len - 1] == sep)
				len--;
			int lastSep = path.LastIndexOf(sep, Math.Max(0, len - 1), len);
			if (lastSep >= 0) {
				len = lastSep;
				while (len > 0 && path[len - 1] == sep)
					len--;
			}
			return path.Substring(0, len) + sep.ToString();
		}

		// The host's to_lower(): each char_t is lowercased. Windows: a UTF-16 char (the Kelvin sign U+212A is 'k').
		// Linux/macOS: a UTF-8 byte, a non-ASCII char stays non-ASCII ("runtimepac\u212A" isn't "runtimepack"). Only
		// the ASCII result matters (the type is compared with "runtimepack"): U+0130 and U+212A are the only non-ASCII
		// chars that are an ASCII char in lowercase (ToLowerInvariant() on .NET Framework doesn't change U+212A).
		static string ToLowerHost(string s) {
			bool isWindows = System.IO.Path.DirectorySeparatorChar == '\\';
			var chars = s.ToCharArray();
			for (int i = 0; i < chars.Length; i++) {
				char c = chars[i];
				if (c >= 'A' && c <= 'Z')
					chars[i] = (char)(c + 0x20);
				else if (isWindows && c == '\u0130')
					chars[i] = 'i';
				else if (isWindows && c == '\u212A')
					chars[i] = 'k';
			}
			return new string(chars);
		}

		internal static string GetFileName(string path) {
			int i = path.LastIndexOfAny(dirSeparators);
			return i < 0 ? path : path.Substring(i + 1);
		}
		static readonly char[] separators = new char[] { '/', '\\' };
		// The host's get_filename() only splits at DIR_SEPARATOR: a '\' is a name char on Linux/macOS (eg. a file
		// named 0\Foo.dll isn't Foo.dll)
		static readonly char[] dirSeparators = HostEnvironment.GetOS(null) == HostOS.Windows ? separators : new char[] { '/' };

		// The host's get_filename_without_ext()
		static string GetFileNameWithoutExtension(string path) {
			if (path.Length == 0)
				return path;
			int namePos = path.LastIndexOfAny(separators);
			int dotPos = path.LastIndexOf('.');
			int startPos = namePos < 0 ? 0 : namePos + 1;
			if (dotPos < 0 || dotPos < startPos)
				return path.Substring(startPos);
			return path.Substring(startPos, dotPos - startPos);
		}

		/// <summary>
		/// Reads a deps.json file. A file that doesn't exist is valid (and empty).
		/// </summary>
		/// <param name="path">Path</param>
		/// <param name="isFrameworkDependent">true if RID-specific assets (runtimeTargets) are used</param>
		/// <param name="hostRids">The RIDs the host uses, best first, see <see cref="RuntimeIdentifier.GetHostRids"/>, or null to
		/// use <paramref name="ridFallbackGraph"/></param>
		/// <param name="hostRid">The RID of the host if <paramref name="ridFallbackGraph"/> is used</param>
		/// <param name="ridFallbackGraph">RID fallback graph (System.Runtime.Loader.UseRidGraph = true) or null</param>
		public static DepsJson Read(string path, bool isFrameworkDependent, IList<string>? hostRids, string? hostRid, Dictionary<string, List<string>>? ridFallbackGraph) {
			if (!File2.Exists(path)) {
				var deps = new DepsJson(path);
				deps.IsValid = true;
				return deps;
			}
			return Read(path, JsonReader.TryReadFile(path), isFrameworkDependent, hostRids, hostRid, ridFallbackGraph);
		}

		/// <summary>
		/// Reads a deps.json file that has already been parsed, or that couldn't be parsed (<paramref name="json"/> is null)
		/// </summary>
		public static DepsJson Read(string path, JsonValue? json, bool isFrameworkDependent, IList<string>? hostRids, string? hostRid, Dictionary<string, List<string>>? ridFallbackGraph) {
			var deps = new DepsJson(path);
			if (json is null) {
				// The file doesn't exist (valid) or it's invalid: the host fails, dnlib uses it like a missing file
				// (eg. all assemblies in the app's directory are used)
				deps.IsValid = !File2.Exists(path);
				return deps;
			}
			deps.Exists = true;
			deps.IsValid = deps.Load(json, isFrameworkDependent, hostRids, hostRid, ridFallbackGraph);
			if (!deps.IsValid) {
				deps.Exists = false;
				foreach (var list in deps.entries)
					list.Clear();
				deps.packages.Clear();
			}
			return deps;
		}

		internal static Dictionary<string, List<string>> ReadRidFallbackGraph(JsonValue json) {
			var graph = new Dictionary<string, List<string>>(StringComparer.Ordinal);
			if (json["runtimes"] is not JsonValue runtimes || !runtimes.IsObject)
				return graph;
			foreach (var kv in runtimes.Members) {
				var rid = JsonValue.CString(kv.Key);
				if (!graph.TryGetValue(rid, out var list))
					graph[rid] = list = new List<string>();
				foreach (var e in kv.Value.Elements) {
					if (e.String is string s)
						list.Add(s);
				}
			}
			return graph;
		}

		sealed class LibAssets {
			// Normal assets per asset type
			public readonly List<DepsAsset>?[] Assets = new List<DepsAsset>?[3];
			// RID-specific assets per asset type: rid -> assets (in file order)
			public readonly List<KeyValuePair<string, List<DepsAsset>>>?[] RidAssets = new List<KeyValuePair<string, List<DepsAsset>>>?[3];
			// rid -> assets in RidAssets (the host uses a hash map)
			public readonly Dictionary<string, List<DepsAsset>>?[] RidIndex = new Dictionary<string, List<DepsAsset>>?[3];
			// the names of the normal assets per asset type and of the RID-specific assets per asset type and RID. A
			// name that's repeated (eg. a hostile file with a million copies of a missing asset, each one is looked up
			// in each probe directory) is used once. The host uses each copy: only a later copy with a higher version
			// would change its version.
			public readonly HashSet<string>?[] Names = new HashSet<string>?[3];
			public readonly Dictionary<string, HashSet<string>>?[] RidNames = new Dictionary<string, HashSet<string>>?[3];
		}

		bool Load(JsonValue json, bool isFrameworkDependent, IList<string>? hostRids, string? hostRid, Dictionary<string, List<string>>? ridFallbackGraph) {
			var runtimeTarget = json["runtimeTarget"];
			string? targetName = runtimeTarget is null ? null : runtimeTarget.IsString ? runtimeTarget.String : runtimeTarget.GetString("name");
			if (targetName is null)
				return false;
			// A missing member is an empty object. dnlib: any other value that isn't an object is invalid (the host
			// doesn't check the type and reads null, true and false as empty objects).
			var target = json["targets"]?[targetName];
			if (target is not null && !target.IsObject)
				return false;

			var libs = new Dictionary<string, LibAssets>(StringComparer.Ordinal);
			if (target is not null) {
				if (isFrameworkDependent) {
					if (!ProcessRuntimeTargets(target, libs))
						return false;
					PerformRidFallback(libs, hostRids, hostRid, ridFallbackGraph);
				}
				if (!ProcessTargets(target, libs))
					return false;
			}

			// The host's has_package(): non-empty RID-specific assets or any normal asset type (even an empty one)
			foreach (var kv in libs) {
				bool hasPackage = false;
				for (int i = 0; i < knownAssetTypes.Length && !hasPackage; i++)
					hasPackage = kv.Value.RidAssets[i] is { Count: > 0 } || kv.Value.Assets[i] is not null;
				if (hasPackage)
					packages.Add(kv.Key);
			}

			var libraries = json["libraries"];
			if (libraries is not null && !libraries.IsObject)
				return false;
			// The host adds a library's assets for each copy of its name (a repeated name in a small hostile file made
			// assets x copies entries). dnlib uses the first one, real files don't repeat a name.
			var seenLibraries = new HashSet<string>(StringComparer.Ordinal);
			foreach (var library in libraries?.Members ?? Array2.Empty<KeyValuePair<string, JsonValue>>()) {
				var libName = JsonValue.CString(library.Key);
				if (!libs.TryGetValue(libName, out var libAssets))
					continue;
				if (!seenLibraries.Add(libName))
					continue;
				if (!library.Value.IsObject)
					return false;
				// The host's get_optional_path(): '/' becomes '\' on Windows, a '\' stays on Unix (assets replace both)
				var libraryPath = library.Value.GetString("path") ?? string.Empty;
				if (System.IO.Path.DirectorySeparatorChar != '/')
					libraryPath = libraryPath.Replace('/', System.IO.Path.DirectorySeparatorChar);
				if (library.Value.GetString("type") is not string libraryType)
					return false;
				libraryType = ToLowerHost(libraryType);
				int pos = libName.IndexOf('/');
				var libraryName = pos < 0 ? libName : libName.Substring(0, pos);
				// npos + 1 == 0: the whole name
				var libraryVersion = pos < 0 ? libName : libName.Substring(pos + 1);

				for (int i = 0; i < knownAssetTypes.Length; i++) {
					bool ridSpecific = false;
					List<DepsAsset>? assets = null;
					if (isFrameworkDependent && libAssets.RidAssets[i] is { Count: > 0 } ridAssets && ridAssets[0].Value.Count > 0) {
						ridSpecific = true;
						assets = ridAssets[0].Value;
					}
					else
						assets = libAssets.Assets[i];
					if (assets is null || assets.Count == 0)
						continue;
					foreach (var asset in assets) {
						var asset2 = asset;
						if (asset2.Name.EndsWith(".ni", StringComparison.OrdinalIgnoreCase))
							asset2 = asset2.WithName(asset2.Name.Substring(0, asset2.Name.Length - 3));
						entries[i].Add(new DepsEntry {
							LibraryName = libraryName,
							LibraryVersion = libraryVersion,
							LibraryType = libraryType,
							LibraryPath = libraryPath,
							AssetType = (DepsAssetType)i,
							IsRidSpecific = ridSpecific,
							Asset = asset2,
						});
					}
				}
			}
			return true;
		}

		// A value that isn't an object is invalid
		static bool TryCreateAsset(KeyValuePair<string, JsonValue> file, out DepsAsset asset) {
			asset = null!;
			if (!file.Value.IsObject)
				return false;
			var assemblyVersion = DepsVersion.Parse(file.Value.GetString("assemblyVersion"));
			var fileVersion = DepsVersion.Parse(file.Value.GetString("fileVersion"));
			var localPath = file.Value.GetString("localPath") ?? string.Empty;
			var fileName = JsonValue.CString(file.Key);
			asset = new DepsAsset(GetFileNameWithoutExtension(fileName), fileName, assemblyVersion, fileVersion, localPath);
			return true;
		}

		static LibAssets GetLibAssets(Dictionary<string, LibAssets> libs, string name) {
			if (!libs.TryGetValue(name, out var lib))
				libs.Add(name, lib = new LibAssets());
			return lib;
		}

		static bool ProcessRuntimeTargets(JsonValue target, Dictionary<string, LibAssets> libs) {
			foreach (var package in target.Members) {
				if (!package.Value.IsObject)
					return false;
				if (package.Value["runtimeTargets"] is not JsonValue runtimeTargets)
					continue;
				if (!runtimeTargets.IsObject)
					return false;
				foreach (var file in runtimeTargets.Members) {
					if (!file.Value.IsObject)
						return false;
					if (file.Value.GetString("assetType") is not string type)
						return false;
					for (int i = 0; i < knownAssetTypes.Length; i++) {
						if (!StringComparer.OrdinalIgnoreCase.Equals(type, knownAssetTypes[i]))
							continue;
						if (!TryCreateAsset(file, out var asset))
							return false;
						if (file.Value.GetString("rid") is not string rid)
							return false;
						var lib = GetLibAssets(libs, JsonValue.CString(package.Key));
						var ridNames = lib.RidNames[i] ??= new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
						if (!ridNames.TryGetValue(rid, out var names))
							ridNames.Add(rid, names = new HashSet<string>(StringComparer.Ordinal));
						if (!names.Add(JsonValue.CString(file.Key)))
							continue;
						var ridAssets = lib.RidAssets[i] ??= new List<KeyValuePair<string, List<DepsAsset>>>();
						var ridIndex = lib.RidIndex[i] ??= new Dictionary<string, List<DepsAsset>>(StringComparer.Ordinal);
						if (!ridIndex.TryGetValue(rid, out var list)) {
							ridIndex.Add(rid, list = new List<DepsAsset>());
							ridAssets.Add(new KeyValuePair<string, List<DepsAsset>>(rid, list));
						}
						list.Add(asset);
					}
				}
			}
			return true;
		}

		static void PerformRidFallback(Dictionary<string, LibAssets> libs, IList<string>? hostRids, string? hostRid, Dictionary<string, List<string>>? ridFallbackGraph) {
			// The RIDs in the order the host tries them: the host's RID list, or the host RID and its fallback RIDs
			// in the RID graph. It's created once: a hostile graph can have a long fallback list.
			var ridOrder = new Dictionary<string, int>(StringComparer.Ordinal);
			void AddRid(string rid) {
				if (!ridOrder.ContainsKey(rid))
					ridOrder.Add(rid, ridOrder.Count);
			}
			if (ridFallbackGraph is not null) {
				if (hostRid is not null) {
					AddRid(hostRid);
					if (ridFallbackGraph.TryGetValue(hostRid, out var fallbackRids)) {
						foreach (var rid in fallbackRids)
							AddRid(rid);
					}
				}
			}
			else if (hostRids is not null) {
				foreach (var rid in hostRids)
					AddRid(rid);
			}

			foreach (var lib in libs.Values) {
				for (int i = 0; i < knownAssetTypes.Length; i++) {
					var ridAssets = lib.RidAssets[i];
					if (ridAssets is null || ridAssets.Count == 0)
						continue;
					string? matchedRid = null;
					int matchedOrder = int.MaxValue;
					foreach (var kv in ridAssets) {
						if (ridOrder.TryGetValue(kv.Key, out int order) && order < matchedOrder) {
							matchedOrder = order;
							matchedRid = kv.Key;
						}
					}
					if (matchedRid is null) {
						ridAssets.Clear();
						continue;
					}
					ridAssets.RemoveAll(a => !StringComparer.Ordinal.Equals(a.Key, matchedRid));
				}
			}
		}

		static bool ProcessTargets(JsonValue target, Dictionary<string, LibAssets> libs) {
			foreach (var package in target.Members) {
				if (!package.Value.IsObject)
					return false;
				for (int i = 0; i < knownAssetTypes.Length; i++) {
					if (package.Value[knownAssetTypes[i]] is not JsonValue files)
						continue;
					if (!files.IsObject)
						return false;
					var lib = GetLibAssets(libs, JsonValue.CString(package.Key));
					var assets = lib.Assets[i] ??= new List<DepsAsset>();
					var names = lib.Names[i] ??= new HashSet<string>(StringComparer.Ordinal);
					foreach (var file in files.Members) {
						if (!TryCreateAsset(file, out var asset))
							return false;
						if (names.Add(JsonValue.CString(file.Key)))
							assets.Add(asset);
					}
				}
			}
			return true;
		}
	}
}
