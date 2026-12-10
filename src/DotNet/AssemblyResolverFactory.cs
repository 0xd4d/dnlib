// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using dnlib.DotNet.DotNetHost;
using dnlib.IO;

namespace dnlib.DotNet {
	/// <summary>
	/// Options of <see cref="AssemblyResolverFactory"/>
	/// </summary>
	public sealed class AssemblyResolverFactoryOptions {
		/// <summary>
		/// Options of a created <see cref="DotNetAssemblyResolver"/>
		/// </summary>
		public DotNetAssemblyResolverOptions DotNetOptions { get; set; } = new DotNetAssemblyResolverOptions();

		/// <summary>
		/// <c>true</c> (default) if a .NET Standard library that isn't in a .NET app's directory gets a
		/// <see cref="DotNetAssemblyResolver"/> (the latest installed .NET), <c>false</c> if it gets an
		/// <see cref="AssemblyResolver"/> (.NET Framework, Mono). A .NET Standard library in a directory with
		/// <c>mscorlib.dll</c> (eg. Unity's Managed directory) always gets an <see cref="AssemblyResolver"/>.
		/// </summary>
		public bool UseDotNetForNetStandard { get; set; } = true;

		/// <summary>
		/// Called when a resolver is created, eg. to add search paths (<see cref="ICachingAssemblyResolver.PreSearchPaths"/>,
		/// <see cref="ICachingAssemblyResolver.PostSearchPaths"/>), or <c>null</c>. It's an <see cref="AssemblyResolver"/>
		/// or a <see cref="DotNetAssemblyResolver"/>.
		/// </summary>
		public Action<ICachingAssemblyResolver>? ConfigureResolver { get; set; }
	}

	/// <summary>
	/// Creates an assembly resolver, either a .NET Framework / Mono assembly resolver (<see cref="AssemblyResolver"/>)
	/// or a .NET (Core) assembly resolver (<see cref="DotNetAssemblyResolver"/>).
	/// </summary>
	public static class AssemblyResolverFactory {
		/// <summary>
		/// Creates an assembly resolver for an assembly. If it's in a .NET app's directory (it has a
		/// <c>*.runtimeconfig.json</c> file), it resolves like that app (see <see cref="FindApp(string)"/>).
		/// Else the assembly's target framework (<see cref="TargetRuntimeDetector"/>) decides.
		/// <br/>
		/// <br/>
		/// NOTE: If you load the file, add its module to the resolver's cache
		/// (<see cref="ICachingAssemblyResolver.AddToCache(ModuleDef)"/>), or load it first and use
		/// <see cref="SetModuleContext(ModuleDef, AssemblyResolverFactoryOptions?)"/>.
		/// </summary>
		/// <param name="filename">The assembly</param>
		/// <param name="options">Options or <c>null</c></param>
		/// <returns>The resolver</returns>
		public static ICachingAssemblyResolver Create(string filename, AssemblyResolverFactoryOptions? options = null) {
			if (filename is null)
				throw new ArgumentNullException(nameof(filename));
			return Create(filename, null, searchApp: true, options ?? new AssemblyResolverFactoryOptions());
		}

		/// <summary>
		/// Creates an assembly resolver for a module. If its file (<see cref="ModuleDef.Location"/>) is in a .NET app's
		/// directory (it has a <c>*.runtimeconfig.json</c> file), it resolves like that app (see <see cref="FindApp(string)"/>).
		/// Else the module's target framework (<see cref="TargetRuntimeDetector"/>) decides. The module's assembly is
		/// added to the cache (<see cref="ICachingAssemblyResolver.Clear()"/> disposes it, use
		/// <see cref="ICachingAssemblyResolver.Remove(ModuleDef)"/> first if you don't want that).
		/// </summary>
		/// <param name="module">The module</param>
		/// <param name="options">Options or <c>null</c></param>
		/// <returns>The resolver</returns>
		public static ICachingAssemblyResolver Create(ModuleDef module, AssemblyResolverFactoryOptions? options = null) {
			if (module is null)
				throw new ArgumentNullException(nameof(module));
			var resolver = Create(DotNetAssemblyResolver.GetLocation(module), module, searchApp: true, options ?? new AssemblyResolverFactoryOptions());
			// A reference to the module's assembly (eg. from another assembly of the app) resolves to it, not to a second copy
			resolver.AddToCache(module);
			return resolver;
		}

		/// <summary>
		/// Creates an assembly resolver for an app. A .NET app (it has a runtimeconfig.json file, or it's a .NET
		/// assembly) gets a <see cref="DotNetAssemblyResolver"/>, any assembly in its directory then resolves like the
		/// app. A .NET Framework app gets an <see cref="AssemblyResolver"/> that resolves like the app
		/// (<see cref="AssemblyResolver.SetApplication(string)"/>: its directory, its <c>.config</c> file and its
		/// process architecture), and so does a .NET Framework EXE file in the other <c>Create</c> methods.
		/// </summary>
		/// <param name="appFilename">The app's main assembly, eg. <c>app.dll</c> next to <c>app.runtimeconfig.json</c> (or its app host:
		/// <c>app.exe</c>, or <c>app</c> on Linux and macOS, also one in another directory, see <see cref="FindApp(string)"/>)</param>
		/// <param name="options">Options or <c>null</c></param>
		/// <returns>The resolver</returns>
		public static ICachingAssemblyResolver CreateForApp(string appFilename, AssemblyResolverFactoryOptions? options = null) {
			if (appFilename is null)
				throw new ArgumentNullException(nameof(appFilename));
			return Create(appFilename, null, searchApp: false, options ?? new AssemblyResolverFactoryOptions());
		}

		/// <summary>
		/// Initializes the modules <see cref="ModuleDef.Context"/> with a new context
		/// that has a new assembly resolver (<see cref="Create(ModuleDef, AssemblyResolverFactoryOptions?)"/>).
		/// The module is also added to the new assembly resolver's cache.
		/// </summary>
		/// <param name="module">The module</param>
		/// <param name="options">Options or <c>null</c></param>
		/// <returns>The module's new context</returns>
		public static ModuleContext SetModuleContext(ModuleDef module, AssemblyResolverFactoryOptions? options = null) {
			var ctx = GetModuleContext(Create(module, options));
			module.Context = ctx;
			return ctx;
		}

		/// <summary>
		/// Gets the <see cref="ModuleContext"/> of an assembly resolver.
		/// <br/>
		/// <br/>
		/// It's <see cref="ICachingAssemblyResolver.DefaultModuleContext"/> if it exists,
		/// else a new context that uses the resolver, like <see cref="ModuleDef.CreateModuleContext()"/>.
		/// The resolver isn't changed (a new context isn't its default).
		/// </summary>
		/// <param name="assemblyResolver">The assembly resolver</param>
		/// <returns>The context</returns>
		public static ModuleContext GetModuleContext(IAssemblyResolver assemblyResolver) {
			if (assemblyResolver is null)
				throw new ArgumentNullException(nameof(assemblyResolver));
			if (assemblyResolver is ICachingAssemblyResolver { DefaultModuleContext: ModuleContext existing })
				return existing;
			return new ModuleContext(assemblyResolver, new Resolver(assemblyResolver));
		}

		static ICachingAssemblyResolver Create(string? filename, ModuleDef? module, bool searchApp, AssemblyResolverFactoryOptions options) {
			var resolver = CreateResolver(filename, module, searchApp, options);
			// The resolved modules get a context that uses the resolver (a DotNetAssemblyResolver already has one). It's
			// set before the configure callback, the callback can change it.
			resolver.DefaultModuleContext ??= new ModuleContext(resolver, new Resolver(resolver));
			options.ConfigureResolver?.Invoke(resolver);
			return resolver;
		}

		// A module that's only loaded to read its target framework, machine and references doesn't need its PDB (a
		// hostile file's embedded PDB can be hundreds of MiB). A new instance each time, the options are mutable.
		internal static ModuleCreationOptions NoPdbOptions => new() { TryToLoadPdbFromDisk = false };

		// The deps.json bytes that one app search reads (the files of up to MaxApps apps): a hostile directory's apps can
		// have 16 MiB deps.json files (eg. links to one file)
		const long MaxAppSearchJsonBytes = 32 * 1024 * 1024;

		static ICachingAssemblyResolver CreateResolver(string? filename, ModuleDef? module, bool searchApp, AssemblyResolverFactoryOptions options) {
			var dotNetOptions = options.DotNetOptions ?? new DotNetAssemblyResolverOptions();
			// The app search reads the deps.json files of a directory's apps (real files are less than 1 MiB). The
			// resolver's own reads have no limit.
			var jsonCache = new JsonFileCache { ReadBudget = MaxAppSearchJsonBytes };
			ModuleDefMD? loaded = null;
			try {
				ModuleDef? GetModule() {
					if (module is null && filename is not null) {
						try {
							module = loaded = ModuleDefMD.Load(filename, NoPdbOptions);
						}
						catch (Exception ex) when (ex is BadImageFormatException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException) {
						}
					}
					return module;
				}

				if (filename is not null) {
					var app = searchApp ? FindApp(filename, jsonCache) : AppContextBuilder.GetRealAppPath(filename) ?? (AppContextBuilder.HasRuntimeConfig(filename) ? filename : AppHost.TryGetAppPath(filename));
					jsonCache.RemoveReadBudget();
					if (app is not null) {
						if (IsSameFile(app, filename))
							return module is not null ? new DotNetAssemblyResolver(DotNetAssemblyResolver.GetLocation(module), module, dotNetOptions, jsonCache) : new DotNetAssemblyResolver(app, null, dotNetOptions, jsonCache);
						// A .NET Framework file that the app's deps.json doesn't have (eg. a .NET Framework exe next to a
						// .NET helper app) isn't the app's (the runtime wouldn't use it): its target framework decides.
						if (!(IsNotInDepsJson(app, filename, jsonCache) && TargetRuntimeDetector.Detect(GetModule()) == TargetRuntime.NetFramework))
							return new DotNetAssemblyResolver(app, null, dotNetOptions, jsonCache);
					}
					// A self-contained app without a runtimeconfig.json file
					else if (IsInSelfContainedAppDirectory(filename))
						return new DotNetAssemblyResolver(module is not null ? DotNetAssemblyResolver.GetLocation(module) : filename, module, dotNetOptions, jsonCache);
				}

				jsonCache.RemoveReadBudget();
				var kind = TargetRuntimeDetector.Detect(GetModule());
				bool useDotNet = kind == TargetRuntime.DotNet ||
					(kind == TargetRuntime.NetStandard && options.UseDotNetForNetStandard && !IsInMonoDirectory(filename));
				if (!useDotNet) {
					var resolver = new AssemblyResolver();
					// A .NET Framework app (CreateForApp(), or an EXE file): its directory, its config file
					// (app.exe.config) and its process architecture are used for all references
					if (module is not null && (!searchApp || module.Kind != ModuleKind.Dll)) {
						// A module that was loaded here has no context and is disposed, only its headers are read
						resolver.SetApplication(loaded is not null ? filename : module.Location, module);
					}
					return resolver;
				}
				// A module that couldn't be loaded is Unknown (an AssemblyResolver). The resolver doesn't keep the
				// module, a loaded module can be disposed.
				return new DotNetAssemblyResolver(filename, module, dotNetOptions, jsonCache);
			}
			finally {
				loaded?.Dispose();
			}
		}

		// true if the app has a deps.json file and it doesn't have the file (its file name or its relative path)
		static bool IsNotInDepsJson(string app, string filename, JsonFileCache jsonCache) {
			string depsPath, appDir, fullPath;
			try {
				fullPath = Path.GetFullPath(filename);
				appDir = Path.GetDirectoryName(Path.GetFullPath(app))!;
				depsPath = Path.Combine(appDir, AppContextBuilder.GetAppBaseName(app) + ".deps.json");
			}
			catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is NotSupportedException || ex is System.Security.SecurityException) {
				return false;
			}
			if (!File2.Exists(depsPath))
				return false;
			var fileName = Path.GetFileName(fullPath);
			if (DepsJsonHasFile(depsPath, fileName, jsonCache))
				return false;
			// A subdirectory (eg. runtimes/<rid>/lib/<tfm>/)
			// A root directory ("/", "C:\\") ends with a separator
			bool endsWithSeparator = appDir.Length > 0 && IsSeparator(appDir[appDir.Length - 1]);
			int relStart = endsWithSeparator ? appDir.Length : appDir.Length + 1;
			// The file must be in appDir (C:\x\binX.exe isn't in C:\x\bin)
			if (fullPath.Length > relStart && fullPath.StartsWith(appDir, DotNetAssemblyResolver.pathComparison) &&
				(endsWithSeparator || IsSeparator(fullPath[appDir.Length])) &&
				DepsJsonHasRelativePath(depsPath, fullPath.Substring(relStart).Replace('\\', '/'), jsonCache))
				return false;
			return true;
		}

		static bool IsSeparator(char c) => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar;

		static bool IsSameFile(string a, string b) {
			try {
				return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), DotNetAssemblyResolver.pathComparison) ||
					(RegularFile.GetRealPath(a) is string realA && string.Equals(realA, RegularFile.GetRealPath(b), DotNetAssemblyResolver.pathComparison));
			}
			catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is NotSupportedException || ex is System.Security.SecurityException) {
				return false;
			}
		}

		// A directory with mscorlib.dll (and without a .NET app, that's checked first), eg. Unity's Managed directory
		static bool IsInMonoDirectory(string? filename) {
			if (filename is null)
				return false;
			try {
				var dir = Path.GetDirectoryName(Path.GetFullPath(filename));
				return !String2.IsNullOrEmpty(dir) && File2.Exists(Path.Combine(dir, "mscorlib.dll"));
			}
			catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is NotSupportedException || ex is System.Security.SecurityException) {
				return false;
			}
		}

		static bool IsInSelfContainedAppDirectory(string filename) {
			try {
				var dir = Path.GetDirectoryName(Path.GetFullPath(filename));
				return !String2.IsNullOrEmpty(dir) && File2.Exists(Path.Combine(dir, "System.Private.CoreLib.dll"));
			}
			catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is NotSupportedException || ex is System.Security.SecurityException) {
				return false;
			}
		}

		/// <summary>
		/// Finds the .NET app that an assembly belongs to: the assembly itself if it has a runtimeconfig.json file
		/// (eg. <c>app.dll</c> and <c>app.runtimeconfig.json</c>), else the app of an app host (the path in the app host
		/// relative to its directory, eg. dnSpy's <c>dnSpy.exe</c> starts <c>bin\dnSpy.dll</c>), else an app in its
		/// directory. Of several apps, the ones whose deps.json file has the assembly are preferred, then the app whose
		/// name starts the assembly's name (<c>dnSpy.Analyzer.x.dll</c> is <c>dnSpy</c>'s), then the app with the shortest
		/// name (<c>dnSpy</c>, not <c>dnSpy-x86</c>), then the first one in name order. A satellite assembly
		/// (<c>*.resources.dll</c>) in a culture directory belongs to the app in the parent directory. A RID-specific
		/// assembly (<c>runtimes/&lt;rid&gt;/lib/&lt;tfm&gt;/</c>) belongs to the app in the directory of <c>runtimes</c> if
		/// its deps.json file has the assembly's relative path.
		/// </summary>
		/// <param name="filename">The assembly</param>
		/// <returns>The app's main assembly or <c>null</c> if it's not in an app's directory</returns>
		public static string? FindApp(string filename) {
			if (filename is null)
				throw new ArgumentNullException(nameof(filename));
			// The deps.json files of a directory's apps (a hostile directory can have 64 links to a big file)
			return FindApp(filename, new JsonFileCache { ReadBudget = MaxAppSearchJsonBytes });
		}

		static string? FindApp(string filename, JsonFileCache? jsonCache) {
			string fullPath;
			string? dir;
			try {
				fullPath = Path.GetFullPath(filename);
				dir = Path.GetDirectoryName(fullPath);
			}
			catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is NotSupportedException || ex is System.Security.SecurityException) {
				return null;
			}
			if (String2.IsNullOrEmpty(dir))
				return null;
			// Linux/macOS: a symbolic link to an app (the host follows it, TryGetAppPath() follows a link to an app host)
			if (AppContextBuilder.GetRealAppPath(fullPath) is string realPath)
				return realPath;
			if (AppContextBuilder.HasRuntimeConfig(fullPath))
				return fullPath;
			// An app host whose app isn't next to it (eg. dnSpy's bin\dnSpy.dll)
			if (AppHost.TryGetAppPath(fullPath) is string appOfAppHost)
				return appOfAppHost;
			var fileName = Path.GetFileName(fullPath);
			var app = FindAppInDirectory(dir, fileName, jsonCache);
			if (app is null && fileName.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase)) {
				string? parent;
				try {
					parent = Path.GetDirectoryName(dir);
				}
				catch (ArgumentException) {
					parent = null;
				}
				if (!String2.IsNullOrEmpty(parent))
					app = FindAppInDirectory(parent, fileName, jsonCache);
			}
			return app ?? FindAppInParentDirectories(dir, fileName, jsonCache);
		}

		// A RID-specific asset is in a subdirectory of the app (runtimes/<rid>/lib/<tfm>/x.dll, runtimes/<rid>/native/x.dll):
		// an app in the directory of the last "runtimes" directory whose deps.json has the asset's relative path.
		// Other directories aren't searched (eg. a DLL in the NuGet cache doesn't list all its parent directories).
		static string? FindAppInParentDirectories(string dir, string fileName, JsonFileCache? jsonCache) {
			var relativePath = fileName;
			var current = dir;
			// runtimes/<rid>/lib/<tfm>/ is the deepest
			for (int level = 0; level < 4; level++) {
				string? parent, name;
				try {
					parent = Path.GetDirectoryName(current);
					name = Path.GetFileName(current);
				}
				catch (Exception ex) when (ex is ArgumentException || ex is PathTooLongException) {
					return null;
				}
				if (String2.IsNullOrEmpty(parent))
					return null;
				relativePath = name + "/" + relativePath;
				if (StringComparer.OrdinalIgnoreCase.Equals(name, "runtimes")) {
					var apps = GetApps(parent);
					apps.RemoveAll(app => !DepsJsonHasRelativePath(Path.Combine(parent, Path.GetFileNameWithoutExtension(app) + ".deps.json"), relativePath, jsonCache));
					return ChooseApp(apps, fileName);
				}
				current = parent;
			}
			return null;
		}

		// A hostile directory can have thousands of apps, each app's deps.json is parsed
		const int MaxApps = 64;

		// The apps (eg. app.dll next to app.runtimeconfig.json) in a directory, the first MaxApps in name order
		static List<string> GetApps(string dir) {
			const string configSuffix = ".runtimeconfig.json";
			var apps = new List<string>();
			string[] configs;
			try {
				configs = Directory.GetFiles(dir, "*" + configSuffix);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is System.Security.SecurityException) {
				return apps;
			}
			Array.Sort(configs, StringComparer.Ordinal);
			foreach (var config in configs) {
				if (apps.Count >= MaxApps)
					break;
				var name = Path.GetFileName(config);
				// *.runtimeconfig.dev.json doesn't match the pattern, but a pattern can also match "x.runtimeconfig.jsonx" on Windows
				if (!name.EndsWith(configSuffix, StringComparison.OrdinalIgnoreCase))
					continue;
				var baseName = name.Substring(0, name.Length - configSuffix.Length);
				foreach (var ext in new[] { ".dll", ".exe" }) {
					var appPath = Path.Combine(dir, baseName + ext);
					if (File2.Exists(appPath)) {
						apps.Add(appPath);
						break;
					}
				}
			}
			return apps;
		}

		static string? FindAppInDirectory(string dir, string fileName, JsonFileCache? jsonCache) {
			var apps = GetApps(dir);
			if (apps.Count <= 1)
				return apps.Count == 0 ? null : apps[0];
			// The apps whose deps.json file has the file, else all apps
			var listing = apps.FindAll(app => DepsJsonHasFile(Path.Combine(dir, Path.GetFileNameWithoutExtension(app) + ".deps.json"), fileName, jsonCache));
			return ChooseApp(listing.Count != 0 ? listing : apps, fileName);
		}

		// The main app of a directory with several apps (eg. dnSpy, dnSpy-x86 and dnSpy.Console): the app whose name
		// starts the file's name (dnSpy.Analyzer.x.dll is dnSpy's, the longest name wins), else the app with the
		// shortest name (a variant of an app adds a suffix), else the first in name order (apps is sorted).
		static string? ChooseApp(List<string> apps, string fileName) {
			string? best = null;
			int bestPrefix = -1;
			foreach (var app in apps) {
				var name = Path.GetFileNameWithoutExtension(app);
				int prefix = fileName.Length > name.Length && fileName[name.Length] == '.' && fileName.StartsWith(name, StringComparison.OrdinalIgnoreCase) ? name.Length : -1;
				if (best is null || prefix > bestPrefix || (prefix == bestPrefix && name.Length < Path.GetFileNameWithoutExtension(best).Length)) {
					best = app;
					bestPrefix = prefix;
				}
			}
			return best;
		}

		// true if an asset (or its localPath) in the deps.json file is the relative path ('/' separators)
		static bool DepsJsonHasRelativePath(string depsPath, string relativePath, JsonFileCache? jsonCache) {
			if (!File2.Exists(depsPath))
				return false;
			var json = JsonFileCache.Read(jsonCache, depsPath);
			if (json?["targets"] is not JsonValue targets)
				return false;
			static string Normalize(string s) => s.Replace('\\', '/');
			foreach (var target in targets.Members) {
				foreach (var lib in target.Value.Members) {
					foreach (var assetType in new[] { "runtime", "resources", "native", "runtimeTargets" }) {
						foreach (var file in lib.Value[assetType]?.Members ?? Array2.Empty<KeyValuePair<string, JsonValue>>()) {
							if (StringComparer.OrdinalIgnoreCase.Equals(Normalize(JsonValue.CString(file.Key)), relativePath))
								return true;
							if (file.Value.GetString("localPath") is string localPath && StringComparer.OrdinalIgnoreCase.Equals(Normalize(localPath), relativePath))
								return true;
						}
					}
				}
			}
			return false;
		}

		// true if an asset in the deps.json file has the file name
		static bool DepsJsonHasFile(string depsPath, string fileName, JsonFileCache? jsonCache) {
			var json = JsonFileCache.Read(jsonCache, depsPath);
			if (json?["targets"] is not JsonValue targets)
				return false;
			foreach (var target in targets.Members) {
				foreach (var lib in target.Value.Members) {
					foreach (var assetType in new[] { "runtime", "resources", "runtimeTargets" }) {
						foreach (var file in lib.Value[assetType]?.Members ?? Array2.Empty<KeyValuePair<string, JsonValue>>()) {
							if (StringComparer.OrdinalIgnoreCase.Equals(DepsJson.GetFileName(JsonValue.CString(file.Key)), fileName))
								return true;
						}
					}
				}
			}
			return false;
		}
	}
}
