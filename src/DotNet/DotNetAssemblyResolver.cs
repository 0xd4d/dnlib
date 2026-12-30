// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using dnlib.DotNet.DotNetHost;
using dnlib.IO;
using dnlib.Threading;

namespace dnlib.DotNet {
	/// <summary>
	/// A .NET (Core) assembly resolver. Use <see cref="AssemblyResolverFactory"/> to create an instance.
	///
	/// <para>
	/// Resolves assemblies like .NET (.NET Core, .NET 5 and later) does when it runs an app: the .NET host finds the
	/// app's frameworks (runtimeconfig.json, roll forward) and makes a list of assemblies from the app's and the
	/// frameworks' deps.json files, and the runtime finds an assembly by its simple name in that list. There's no GAC,
	/// no framework redirect and no probing of other directories.
	/// </para>
	/// <para>
	/// The app is the assembly given to the constructor. A DLL in an app's directory resolves like the app: create the
	/// resolver for the app (eg. <c>app.dll</c>, the file next to <c>app.runtimeconfig.json</c>) or use
	/// <see cref="AssemblyResolverFactory"/>. A library without a runtimeconfig.json file uses the frameworks of its
	/// target framework (<see cref="DotNetAssemblyResolverOptions.LibraryRollForward"/>,
	/// <see cref="DotNetAssemblyResolverOptions.LibraryFrameworkVersion"/>, <see cref="DotNetAssemblyResolverOptions.UseReferencePacks"/>),
	/// the assemblies in its deps.json file (if it has one) and all assemblies in its directory.
	/// Like .NET, the directory of the module with the reference isn't searched (use <see cref="PostSearchPaths"/>).
	/// A Webcil file (<c>.wasm</c>, eg. an assembly of a published Blazor WebAssembly app) is different: all of the app's
	/// assemblies, also the framework's, are in its directory, so that's searched first (<see cref="SearchWebcilFiles"/>).
	/// Create one resolver per app since each resolver reads the app's and the frameworks' files and has its own cache.
	/// </para>
	/// <para>
	/// Differences from .NET: if no installed framework matches the roll forward settings, .NET doesn't start the app,
	/// dnlib uses the closest framework version (and its assemblies even if their versions are lower than the requested
	/// versions). Like the host, an assembly in a deps.json file is only checked on disk if the app has probe paths
	/// (additionalProbingPaths): <see cref="AssemblyPaths"/> can have a file that doesn't exist (the runtime and
	/// <see cref="Resolve(IAssembly, ModuleDef)"/> then don't find the assembly). With probe paths, .NET doesn't start the
	/// app if a file is missing, dnlib leaves it out. A network path in additionalProbingPaths isn't used on Windows (a
	/// hostile file could make it connect to a server). Single-file apps (extract them first), the servicing directory,
	/// the shared store (<c>dotnet store</c>) and additional deps.json files (<c>DOTNET_ADDITIONAL_DEPS</c>, the
	/// host's <c>--additional-deps</c> option) aren't supported.
	/// </para>
	/// </summary>
	public sealed class DotNetAssemblyResolver : ICachingAssemblyResolver {
		readonly ReadOnlyCollection<DotNetFrameworkInfo> frameworks;
		readonly ReadOnlyCollection<string> assemblyPaths;
		readonly ReadOnlyCollection<string> resourceDirectories;
		// Simple name -> path of the TPA list
		readonly Dictionary<string, string> tpa;
		// true if the TPA list has the app's main assembly (AppPath)
		readonly bool isAppInTpa;
		// The runtime's AppPaths (Microsoft.NETCore.DotNetHostPolicy.SetAppPaths)
		readonly List<string> appPaths;
		readonly ResolverSearchPaths preSearchPaths = [];
		readonly ResolverSearchPaths postSearchPaths = [];
		// Simple name + culture -> assembly. .NET loads one assembly with a simple name.
		readonly Dictionary<string, AssemblyDef> cachedAssemblies = new(BinderNameComparer.Instance);
		// Paths that aren't assemblies, they're not loaded again. See GetPathKey().
		readonly HashSet<string> failedPaths = new(StringComparer.Ordinal);
		// Request + path of assemblies whose simple name or culture didn't match, they're only loaded again by the AppPaths (they
		// don't check the culture of a neutral request), the TPA list (a partial match, see ResolveLocked) and the
		// satellite fallback (it doesn't check them)
		readonly HashSet<string> mismatchedPaths = new(StringComparer.Ordinal);
		// Simple name + culture of assemblies that weren't found (like AssemblyResolver, they're not searched again,
		// eg. many TypeRefs to a missing assembly with PreSearchPaths, unless the search paths or the cache are changed)
		readonly HashSet<string> notFound = new(BinderNameComparer.Instance);
		// Directory of a Webcil file (see GetPathKey()) -> same as notFound, but for the references of the Webcil files in the directory.
		// It's case sensitive like WebcilFiles.directories: at worst, a failed search is repeated.
		readonly Dictionary<string, HashSet<string>> notFoundWebcil = new(StringComparer.Ordinal);
		// Assemblies whose version isn't checked: a framework's that doesn't match the roll forward settings (eg. .NET 9
		// if the app needs .NET 10) and satellite assemblies found by the runtime's fallback (it doesn't check them)
		readonly HashSet<AssemblyDef> anyVersionAssemblies = [];
		readonly string[] olderFrameworkDirs;
		readonly NonRecursiveLock theLock = NonRecursiveLock.Create();

		/// <summary>
		/// Creates a resolver for an app or a library
		/// </summary>
		/// <param name="filename">The app's main assembly (it has a runtimeconfig.json file, eg. <c>app.dll</c>), its app
		/// host (<c>app.exe</c>, or <c>app</c> on Linux and macOS) or a library</param>
		/// <param name="options">Options or <c>null</c></param>
		/// <remarks>Add the modules you load to the cache (<see cref="AddToCache(ModuleDef)"/>), else a reference of another
		/// module to one of them loads a second copy. <see cref="AssemblyResolverFactory.SetModuleContext(ModuleDef, AssemblyResolverFactoryOptions?)"/>
		/// does that.</remarks>
		public DotNetAssemblyResolver(string filename, DotNetAssemblyResolverOptions? options = null)
			: this(filename ?? throw new ArgumentNullException(nameof(filename)), null, options) {
		}

		/// <summary>
		/// Creates a resolver for an app or a library. <see cref="ModuleDef.Location"/> is the app's main assembly or
		/// a library. If it's empty (eg. the module was loaded from a byte array), only the frameworks are used.
		/// </summary>
		/// <param name="module">The app's main module or a library</param>
		/// <param name="options">Options or <c>null</c></param>
		/// <remarks>The module isn't added to the cache, call <see cref="AddToCache(ModuleDef)"/> (else a reference of another
		/// module to it loads a second copy), or use <see cref="AssemblyResolverFactory.SetModuleContext(ModuleDef, AssemblyResolverFactoryOptions?)"/>.</remarks>
		public DotNetAssemblyResolver(ModuleDef module, DotNetAssemblyResolverOptions? options = null)
			: this(GetLocation(module ?? throw new ArgumentNullException(nameof(module))), module, options) {
		}

		internal DotNetAssemblyResolver(string? filename, ModuleDef? module, DotNetAssemblyResolverOptions? options, JsonFileCache? jsonCache = null) {
			var appContext = AppContextBuilder.Create(filename, module, options ?? new DotNetAssemblyResolverOptions(), jsonCache);
			AppPath = appContext.AppPath;
			AppDirectory = appContext.AppDirectory;
			DotNetRoot = appContext.DotNetRoot;
			RuntimeIdentifier = appContext.Rid.Rid;
			IsSelfContained = appContext.IsSelfContained;
			IsTargetFrameworkGuess = appContext.IsGuessed;
			frameworks = appContext.Frameworks.Select(a => new DotNetFrameworkInfo(a.Name, a.RequestedVersion, a.FoundVersion, a.Directory, a.IsReferencePack, a.IsRollForwardMatch)).ToList().AsReadOnly();
			assemblyPaths = appContext.TpaPaths.AsReadOnly();
			resourceDirectories = appContext.ResourceRoots.AsReadOnly();
			tpa = appContext.Tpa;
			isAppInTpa = AppPath is not null && tpa.TryGetValue(Path.GetFileNameWithoutExtension(AppPath), out var tpaAppPath) && pathComparer.Equals(GetFullPath(tpaAppPath), GetFullPath(AppPath));
			appPaths = appContext.AppPaths;
			olderFrameworkDirs = [.. appContext.Frameworks.Where(a => !a.IsRollForwardMatch).Select(a => GetFullPath(a.Directory)).
				OfType<string>().Select(a => a.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar)];
			// The resolved modules resolve their references with this resolver (a source module's default context
			// would use the .NET Framework AssemblyResolver: the GAC and framework redirects)
			DefaultModuleContext = new ModuleContext(this, new Resolver(this));
		}

		// The path can be a TPA path, a search path's file (eg. a PostSearchPaths directory with other separators or
		// another case) or a satellite assembly. Both are full paths (GetFullPath() also removes "." and "..", eg.
		// from a deps.json file's relative path).
		bool IsInOlderFramework(string path) {
			if (olderFrameworkDirs.Length == 0 || GetFullPath(path) is not string fullPath)
				return false;
			foreach (var dir in olderFrameworkDirs) {
				if (fullPath.StartsWith(dir, pathComparison))
					return true;
			}
			return false;
		}

		static string? GetFullPath(string? path) {
			if (String2.IsNullOrEmpty(path))
				return null;
			try {
				return Path.GetFullPath(path);
			}
			catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) {
				return null;
			}
		}

		internal static string? GetLocation(ModuleDef module) {
			var location = module.Assembly?.ManifestModule?.Location ?? module.Location;
			return String2.IsNullOrEmpty(location) ? null : location;
		}

		/// <summary>
		/// Gets/sets the default <see cref="ModuleContext"/> of the resolved assemblies. The default is a context that
		/// uses this resolver. If it's <c>null</c>, the source module's context is used.
		/// </summary>
		public ModuleContext? DefaultModuleContext { get; set; }

		/// <summary>
		/// <c>true</c> (default) to enable the <see cref="TypeDef"/> cache of the resolved modules
		/// (<see cref="ModuleDef.EnableTypeDefFindCache"/>)
		/// </summary>
		public bool EnableTypeDefCache { get; set; } = true;

		/// <summary>
		/// <c>true</c> (default) to also search for Webcil files (<c>.wasm</c>, eg. the assemblies of a published Blazor
		/// WebAssembly app) if the module that needs the assembly is a Webcil file (<see cref="PE.PEImage.IsWebcil"/>). They're
		/// searched in <see cref="PreSearchPaths"/>, the module's directory and <see cref="AppDirectory"/> (before the app's
		/// and the frameworks' assemblies) and <see cref="PostSearchPaths"/>. The file name can have the .NET SDK's fingerprint, eg.
		/// <c>System.Linq.z6qijwf690.wasm</c>. If it's another module, only the other files are searched.
		/// <br/>
		/// <br/>
		/// A directory's files with a fingerprint are only read once: a new file isn't found until <see cref="Clear()"/> is called
		/// or the search paths are changed. An assembly that's already cached is used for all modules, also for a module with another
		/// <see cref="ModuleCreationOptions.Runtime"/>.
		/// </summary>
		public bool SearchWebcilFiles {
			get => searchWebcilFiles;
			set {
				if (searchWebcilFiles == value)
					return;
				searchWebcilFiles = value;
				isSearchChanged = true;
			}
		}
		volatile bool searchWebcilFiles = true;
		volatile bool isSearchChanged;
		internal readonly WebcilFiles webcilFiles = new();

		/// <summary>
		/// Directories that are searched before the app's assemblies. Add them before assemblies are resolved: an
		/// assembly that was already found isn't searched again (until <see cref="Clear()"/> is called).
		/// </summary>
		public IList<string> PreSearchPaths => preSearchPaths;

		/// <summary>
		/// Directories that are searched after the app's assemblies. Add them before assemblies are resolved: an
		/// assembly that was already found isn't searched again (until <see cref="Clear()"/> is called).
		/// </summary>
		public IList<string> PostSearchPaths => postSearchPaths;

		/// <summary>
		/// The full path of the app's main assembly (eg. <c>app.dll</c>, also if its app host or another assembly of
		/// the app was given to <see cref="AssemblyResolverFactory"/>) or the library, or <c>null</c> if it's unknown
		/// (eg. a module loaded from a byte array)
		/// </summary>
		public string? AppPath { get; }

		/// <summary>
		/// The app's directory (or the library's), or <c>null</c> if it's unknown
		/// </summary>
		public string? AppDirectory { get; }

		/// <summary>
		/// The .NET installation directory with the frameworks, or <c>null</c> if it's a self-contained app or if no
		/// installation was found
		/// </summary>
		public string? DotNetRoot { get; }

		/// <summary>
		/// The runtime identifier, eg. <c>linux-x64</c>
		/// </summary>
		public string RuntimeIdentifier { get; }

		/// <summary>
		/// <c>true</c> if it's a self-contained app (the runtime is in the app's directory)
		/// </summary>
		public bool IsSelfContained { get; }

		/// <summary>
		/// <c>true</c> if there's no runtimeconfig.json file (eg. it's a library) and the frameworks were found from
		/// the target framework
		/// </summary>
		public bool IsTargetFrameworkGuess { get; }

		/// <summary>
		/// The frameworks, the app's frameworks first and <c>Microsoft.NETCore.App</c> last (read-only)
		/// </summary>
		public IList<DotNetFrameworkInfo> Frameworks => frameworks;

		/// <summary>
		/// The paths of the app's assemblies and the frameworks' assemblies (the trusted platform assemblies, TPA). Like
		/// the host's list, a file in it may not exist if the app has no probe paths (additionalProbingPaths). (read-only)
		/// </summary>
		public IList<string> AssemblyPaths => assemblyPaths;

		/// <summary>
		/// The directories with the culture directories of satellite assemblies (read-only)
		/// </summary>
		public IList<string> ResourceDirectories => resourceDirectories;

		static bool IsNeutralCulture(UTF8String? culture) {
			var s = UTF8String.ToSystemStringOrEmpty(culture);
			return s.Length == 0 || StringComparer.OrdinalIgnoreCase.Equals(s, "neutral");
		}

		static string GetCultureName(UTF8String? culture) => IsNeutralCulture(culture) ? string.Empty : UTF8String.ToSystemStringOrEmpty(culture);
		static string GetKey(string simpleName, string culture) => culture.Length == 0 ? simpleName : simpleName + "\0" + culture;
		// An obfuscated Webcil file can fail to load with another Runtime
		static string GetPathKey(string path, ModuleCreationOptions options) => options.SpecifiedRuntime is { } runtime ? path + "\0" + runtime : path;
		// A .wasm file can be the file of two names: Acme.extensions.wasm is Acme.extensions or Acme with a fingerprint
		static string GetMismatchedKey(string key, string path) => key + "\0\0" + path;
		static string GetKey(AssemblyDef asm) => GetKey(UTF8String.ToSystemStringOrEmpty(asm.Name), GetCultureName(asm.Culture));

		/// <inheritdoc/>
		public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) {
			if (assembly is null)
				return null;
			var simpleName = UTF8String.ToSystemStringOrEmpty(assembly.Name);
			// .NET 5 and later can't load WinMD files
			if (assembly.IsContentTypeWindowsRuntime)
				return null;
			var culture = GetCultureName(assembly.Culture);
			var version = assembly.Version;
			// The runtime uses its CoreLib for any reference with its name, whatever the version or culture
			// (AssemblySpec::IsCoreLib())
			if (IsCoreLibName(simpleName)) {
				simpleName = CoreLibName;
				culture = string.Empty;
				version = null;
			}
			if (simpleName.Length == 0 || !IsFileName(simpleName))
				return null;
			// The culture is a directory name
			if (culture.Length != 0 && !IsFileName(culture))
				return null;

			// A reference to the module's own assembly: the runtime has already loaded it. It's not always in the cache
			// (the user adds it), and its file would be another copy, or it's not found if the assembly has no file or a
			// new name. But another assembly is better if some of its modules aren't loaded (eg. it was loaded from
			// memory), or if it didn't have this name when it was loaded: the module's own references with the name are
			// references to the assembly that already had it.
			var ownAssembly = sourceModule?.Assembly;
			if (ownAssembly is not null) {
				if (!IsMatch(ownAssembly, simpleName, culture, ProbeKind.Normal) || !IsCompatibleVersion(version, ownAssembly.Version))
					ownAssembly = null;
				else if (ownAssembly is not AssemblyDefMD ownAssemblyMD || (!ownAssemblyMD.HasMissingModule && IsMatch(ownAssemblyMD.OriginalAssembly, simpleName, culture, ProbeKind.Normal)))
					return ownAssembly;
			}

			theLock.Enter();
			try {
				// Both lists are always checked (no ||)
				if (isSearchChanged | preSearchPaths.ResetIsChanged() | postSearchPaths.ResetIsChanged()) {
					isSearchChanged = false;
					notFound.Clear();
					notFoundWebcil.Clear();
					webcilFiles.Clear();
				}
				// The directories aren't needed if it's cached (most calls). A cached satellite assembly's parent can be searched.
				var webcilDirs = culture.Length == 0 && cachedAssemblies.ContainsKey(simpleName) ? null : GetWebcilDirectories(sourceModule);
				return ResolveLocked(simpleName, culture, version, WebcilFiles.CreateOptions(DefaultModuleContext ?? sourceModule?.Context, sourceModule), webcilDirs) ?? ownAssembly;
			}
			finally {
				theLock.Exit();
			}
		}

		const string CoreLibName = "System.Private.CoreLib";

		// The runtime's BaseAssemblySpec::IsCoreLib(): the name (a C string) is System.Private.CoreLib.dll (case
		// insensitive, the invariant uppercase: U+0131 is I and U+017F is S), or starts with System.Private.CoreLib
		// (ASCII case insensitive) followed by nothing or a comma
		internal static bool IsCoreLibName(string name) {
			int nul = name.IndexOf('\0');
			if (nul >= 0)
				name = name.Substring(0, nul);
			const string CoreLibFileName = CoreLibName + ".dll";
			if (name.Length == CoreLibFileName.Length && StartsWithIgnoreCase(name, CoreLibFileName, invariantUpper: true))
				return true;
			return name.Length >= CoreLibName.Length && StartsWithIgnoreCase(name, CoreLibName, invariantUpper: false) &&
				(name.Length == CoreLibName.Length || name[CoreLibName.Length] == ',');
		}

		static bool StartsWithIgnoreCase(string s, string asciiPrefix, bool invariantUpper) {
			for (int i = 0; i < asciiPrefix.Length; i++) {
				if (ToUpper(s[i], invariantUpper) != ToUpper(asciiPrefix[i], invariantUpper))
					return false;
			}
			return true;
		}

		// The non-ASCII chars whose uppercase is an ASCII letter are U+0131 (I) and U+017F (S)
		static char ToUpper(char c, bool invariantUpper) {
			if (c is >= 'a' and <= 'z')
				return (char)(c - 0x20);
			if (invariantUpper) {
				if (c == '\u0131')
					return 'I';
				if (c == '\u017F')
					return 'S';
			}
			return c;
		}

		// The directories that are searched for Webcil files (not the search paths), or null if no Webcil files are searched
		List<string>? GetWebcilDirectories(ModuleDef? sourceModule) {
			if (!SearchWebcilFiles || !WebcilFiles.IsWebcil(sourceModule))
				return null;
			var dirs = new List<string>();
			if (GetDirectoryName(GetFullPath(GetLocation(sourceModule))) is string dir)
				dirs.Add(dir);
			if (AppDirectory is not null && !dirs.Contains(AppDirectory, pathComparer))
				dirs.Add(AppDirectory);
			return dirs;
		}

		// The lock is held. A Webcil file's directory is only searched for its own references.
		HashSet<string> GetNotFound(ModuleCreationOptions options, List<string>? webcilDirs) {
			if (webcilDirs is null)
				return notFound;
			var dir = GetPathKey(webcilDirs.Count == 0 ? string.Empty : webcilDirs[0], options);
			if (!notFoundWebcil.TryGetValue(dir, out var keys))
				notFoundWebcil.Add(dir, keys = new(BinderNameComparer.Instance));
			return keys;
		}

		// The lock is held. webcilDirs: see GetWebcilDirectories()
		AssemblyDef? ResolveLocked(string simpleName, string culture, Version? version, ModuleCreationOptions options, List<string>? webcilDirs) {
			var key = GetKey(simpleName, culture);
			if (cachedAssemblies.TryGetValue(key, out var cached)) {
				if (IsCompatibleVersion(version, cached.Version) || anyVersionAssemblies.Contains(cached))
					return cached;
				// The runtime's satellite fallback loads the same file again (eg. it was found in a resource root and
				// a later reference wants a higher version). Location can be any path to the file (it has a setter).
				if (culture.Length != 0 && GetFullPath(cached.ManifestModule?.Location) is string location &&
					GetSatelliteFallbackPaths(simpleName, culture, options, webcilDirs).Any(a => string.Equals(GetFullPath(a), location, pathComparison))) {
					anyVersionAssemblies.Add(cached);
					return cached;
				}
				return null;
			}

			var notFound = GetNotFound(options, webcilDirs);
			if (notFound.Contains(key))
				return null;
			// The assembly with the highest version that's too old, it's cached if no other file has a good version
			AssemblyDef? tooOld = null;
			// The loaded assembly that isn't cached or disposed yet
			AssemblyDef? asm = null;
			// The TPA assembly whose name or culture didn't match (the runtime's fPartialMatchOnTpa)
			AssemblyDef? partialTpaMatch = null;
			string? partialTpaMatchPath = null;
			try {
				bool foundAppPathsCandidate = false;
				foreach (var probe in GetPaths(simpleName, culture, options, webcilDirs)) {
					var path = probe.Path;
					// The runtime only uses the first assembly it finds in the AppPaths (E1.dll, else E1.exe)
					if (probe.Kind == ProbeKind.AppPaths && foundAppPathsCandidate)
						continue;
					// A mismatched TPA file is loaded again, it's needed if an AppPaths file has its name and culture
					if (failedPaths.Contains(GetPathKey(path, options)) || (probe.Kind == ProbeKind.Normal && mismatchedPaths.Contains(GetMismatchedKey(key, GetPathKey(path, options)))))
						continue;
					asm = TryLoad(path, options);
					if (asm is null) {
						failedPaths.Add(GetPathKey(path, options));
						continue;
					}
					if (probe.Kind == ProbeKind.AppPaths)
						foundAppPathsCandidate = true;
					// The runtime's satellite fallback doesn't check the name, culture or version
					bool isFallback = probe.Kind == ProbeKind.SatelliteFallback;
					if (!isFallback && !IsMatch(asm, simpleName, culture, probe.Kind)) {
						if (probe.Kind == ProbeKind.Tpa) {
							partialTpaMatch = asm;
							partialTpaMatchPath = path;
							asm = null;
						}
						else {
							mismatchedPaths.Add(GetMismatchedKey(key, GetPathKey(path, options)));
							DisposeAndClear(ref asm);
						}
						continue;
					}
					// The runtime: the TPA assembly didn't match the reference (eg. a neutral reference and a TPA
					// assembly with a culture), but the AppPaths assembly has the TPA assembly's name and culture: the
					// TPA assembly is used
					if (probe.Kind == ProbeKind.AppPaths && partialTpaMatch is not null && partialTpaMatchPath is not null &&
						BinderNameComparer.Instance.Equals(UTF8String.ToSystemStringOrEmpty(asm.Name), UTF8String.ToSystemStringOrEmpty(partialTpaMatch.Name)) &&
						BinderNameComparer.Instance.Equals(GetCultureName(asm.Culture), GetCultureName(partialTpaMatch.Culture))) {
						DisposeAndClear(ref asm);
						asm = partialTpaMatch;
						partialTpaMatch = null;
						path = partialTpaMatchPath;
					}
					bool isOlderFramework = IsInOlderFramework(path);
					// The runtime fails if the version is lower than the requested version. dnlib tries the other paths (eg. PostSearchPaths).
					if (!isFallback && !isOlderFramework && !IsCompatibleVersion(version, asm.Version)) {
						// The highest version is kept (a later reference may want a lower version)
						if (tooOld is null || Utils.CompareTo(asm.Version, tooOld.Version) > 0) {
							DisposeAndClear(ref tooOld);
							tooOld = asm;
							asm = null;
						}
						else
							DisposeAndClear(ref asm);
						continue;
					}
					DisposeAndClear(ref tooOld);
					var resolved = asm;
					asm = null;
					if (isOlderFramework || isFallback)
						anyVersionAssemblies.Add(resolved);
					AddResolved(key, resolved);
					return resolved;
				}
				if (tooOld is not null) {
					var resolved = tooOld;
					tooOld = null;
					AddResolved(key, resolved);
				}
				else
					notFound.Add(key);
				return null;
			}
			finally {
				// Something threw: the assemblies that weren't cached are disposed
				DisposeAndClear(ref asm);
				DisposeAndClear(ref tooOld);
				DisposeAndClear(ref partialTpaMatch);
			}
		}

		// The runtime checks the simple name and the culture (not the public key token) of the file's assembly. A neutral
		// request found in the AppPaths matches any culture (TestCandidateRefMatchesDef()).
		static bool IsMatch(AssemblyDef asm, string simpleName, string culture, ProbeKind kind) =>
			BinderNameComparer.Instance.Equals(UTF8String.ToSystemStringOrEmpty(asm.Name), simpleName) &&
			((kind == ProbeKind.AppPaths && culture.Length == 0) || BinderNameComparer.Instance.Equals(GetCultureName(asm.Culture), culture));

		// The lock is held
		void AddResolved(string key, AssemblyDef asm) {
			cachedAssemblies[key] = asm;
			if (EnableTypeDefCache) {
				foreach (var module in asm.Modules)
					module?.EnableTypeDefFindCache = true;
			}
		}

		static void DisposeAndClear(ref AssemblyDef? asm) {
			if (asm is null)
				return;
			var modules = asm.Modules;
			asm = null;
			foreach (var module in modules)
				module?.Dispose();
		}

		static bool IsFileName(string name) => name.IndexOfAny(invalidNameChars) < 0 && name != "." && name != "..";
		static readonly char[] invalidNameChars = [.. Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':' }).Distinct()];

		enum ProbeKind : byte {
			Normal,
			// The app's main assembly
			App,
			// The runtime's TPA list (a neutral reference)
			Tpa,
			// The runtime's AppPaths (Microsoft.NETCore.DotNetHostPolicy.SetAppPaths)
			AppPaths,
			// The runtime's satellite fallback: <parent dir>/<culture>/<name>.dll
			SatelliteFallback,
		}

		readonly struct ProbePath(string path, DotNetAssemblyResolver.ProbeKind kind) {
			public readonly string Path = path;
			public readonly ProbeKind Kind = kind;
		}

		// The lock is held
		IEnumerable<ProbePath> GetPaths(string simpleName, string culture, ModuleCreationOptions options, List<string>? webcilDirs) {
			if (webcilDirs is not null) {
				foreach (var path in GetWebcilFiles(preSearchPaths, simpleName, culture))
					yield return new ProbePath(path, ProbeKind.Normal);
			}
			foreach (var path in GetSearchPathFiles(preSearchPaths, simpleName, culture))
				yield return new ProbePath(path, ProbeKind.Normal);
			if (webcilDirs is not null) {
				foreach (var path in GetWebcilFiles(webcilDirs, simpleName, culture))
					yield return new ProbePath(path, ProbeKind.Normal);
			}
			if (culture.Length == 0) {
				bool isInTpa = tpa.TryGetValue(simpleName, out var tpaPath);
				// The runtime has already loaded the app's main assembly, and an assembly that's loaded is found by its name.
				// The TPA list normally has it, but not if the app's files were renamed (its deps.json still has the old name).
				if (AppPath is not null && !(isAppInTpa && isInTpa) && BinderNameComparer.Instance.Equals(GetAppAssemblyName(AppPath), simpleName))
					yield return new ProbePath(AppPath, ProbeKind.App);
				if (isInTpa)
					yield return new ProbePath(tpaPath!, ProbeKind.Tpa);
				// The runtime's AppPaths (Microsoft.NETCore.DotNetHostPolicy.SetAppPaths)
				foreach (var path in GetSearchPathFiles(appPaths, simpleName, culture))
					yield return new ProbePath(path, ProbeKind.AppPaths);
			}
			else {
				// Satellite assemblies: <resource root>/<culture>/<name>.dll
				foreach (var root in GetResourceRoots(culture)) {
					var path = Combine(Combine(root, culture), simpleName + ".dll");
					ResourceRootChecks++;
					if (path is not null && File2.Exists(path))
						yield return new ProbePath(path, ProbeKind.Normal);
				}
				foreach (var dir in appPaths) {
					var path = Combine(Combine(dir, culture), simpleName + ".dll");
					if (path is not null && File2.Exists(path))
						yield return new ProbePath(path, ProbeKind.Normal);
				}
				foreach (var path in GetSatelliteFallbackPaths(simpleName, culture, options, webcilDirs))
					yield return new ProbePath(path, ProbeKind.SatelliteFallback);
			}
			if (webcilDirs is not null) {
				foreach (var path in GetWebcilFiles(postSearchPaths, simpleName, culture))
					yield return new ProbePath(path, ProbeKind.Normal);
			}
			foreach (var path in GetSearchPathFiles(postSearchPaths, simpleName, culture))
				yield return new ProbePath(path, ProbeKind.Normal);
		}

		// The lock is held. The name of the app's main assembly, or an empty string if it's not an assembly. The file is
		// read once: it's needed for every assembly that isn't in the TPA list.
		string GetAppAssemblyName(string appPath) {
			if (appAssemblyName is null) {
				var asm = TryLoad(appPath, new ModuleCreationOptions());
				appAssemblyName = UTF8String.ToSystemStringOrEmpty(asm?.Name);
				DisposeAndClear(ref asm);
			}
			return appAssemblyName;
		}
		string? appAssemblyName;

		// The lock is held. The runtime's fallback (AssemblyLoadContext.ResolveSatelliteAssembly()): <name>.resources is
		// in the <culture> directory of its parent assembly <name> (a satellite assembly that the deps.json files don't
		// have). The lowercase culture is also tried if names are case sensitive. The runtime loads the file without
		// checking its simple name, culture or version.
		IEnumerable<string> GetSatelliteFallbackPaths(string simpleName, string culture, ModuleCreationOptions options, List<string>? webcilDirs) {
			const string satelliteSuffix = ".resources";
			if (simpleName.Length > satelliteSuffix.Length && simpleName.EndsWith(satelliteSuffix, StringComparison.Ordinal) &&
				ResolveLocked(simpleName.Substring(0, simpleName.Length - satelliteSuffix.Length), string.Empty, null, options, webcilDirs) is AssemblyDef parent &&
				GetDirectoryName(parent.ManifestModule?.Location) is string parentDir) {
				// The runtime uses AssemblyName.CultureName, the culture's name (eg. DE-de is de-DE)
				var cultureName = GetCultureInfoName(culture);
				var path = Combine(Combine(parentDir, cultureName), simpleName + ".dll");
				if (path is not null && File2.Exists(path))
					yield return path;
#pragma warning disable CA1862 // Not a case-insensitive comparison: it checks whether the name has an upper case char
				else if (!isCaseInsensitiveFileSystem && cultureName.ToLowerInvariant() != cultureName) {
#pragma warning restore CA1862
					path = Combine(Combine(parentDir, cultureName.ToLowerInvariant()), simpleName + ".dll");
					if (path is not null && File2.Exists(path))
						yield return path;
				}
			}
		}

		// The lock is held. The resource roots (in order) that may have a <culture> directory. A hostile deps.json can
		// have many roots (each asset's localPath can be a new one) and a module many satellite references: each root is
		// listed once, the first time, and a culture's lookup only checks the roots with an entry with its name (any
		// case, the path is still checked). Roots that exist but can't be listed are checked for each culture.
		IEnumerable<string> GetResourceRoots(string culture) {
			var roots = resourceDirectories;
			if (resourceRootsByEntry is null)
				IndexResourceRoots(roots);
			resourceRootsByEntry!.TryGetValue(culture, out var listed);
			var unlisted = unlistedResourceRoots!;
			int i = 0, j = 0;
			while (true) {
				int a = listed is not null && i < listed.Count ? listed[i] : int.MaxValue;
				int b = j < unlisted.Count ? unlisted[j] : int.MaxValue;
				if (a == int.MaxValue && b == int.MaxValue)
					break;
				if (a < b) {
					i++;
					yield return roots[a];
				}
				else {
					j++;
					yield return roots[b];
				}
			}
		}
		// For tests: the number of files that were checked in the resource roots
		internal int ResourceRootChecks;
		// Entry name (any case) -> indexes of the resource roots with the entry
		Dictionary<string, List<int>>? resourceRootsByEntry;
		List<int>? unlistedResourceRoots;
		// A real app's resource roots (the app directory, packages) have a few thousand entries. More roots aren't used.
		internal const int MaxResourceRootEntries = 256 * 1024;
		internal const int MaxUnlistedResourceRoots = 64;

		void IndexResourceRoots(IList<string> roots) {
			var byEntry = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
			var unlisted = new List<int>();
			int entries = 0;
			for (int i = 0; i < roots.Count && entries < MaxResourceRootEntries; i++) {
				string[] paths;
				try {
					paths = Directory.GetFileSystemEntries(roots[i]);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException or NotSupportedException) {
					// No permission to list it (a missing root or a file is ignored)
					if (unlisted.Count < MaxUnlistedResourceRoots && Directory.Exists(roots[i]))
						unlisted.Add(i);
					continue;
				}
				foreach (var path in paths) {
					if (entries >= MaxResourceRootEntries)
						break;
					entries++;
					var name = Path.GetFileName(path);
					if (!byEntry.TryGetValue(name, out var list))
						byEntry.Add(name, list = []);
					// The names of a directory are unique but they can differ only in case
					if (list.Count == 0 || list[list.Count - 1] != i)
						list.Add(i);
				}
			}
			resourceRootsByEntry = byEntry;
			unlistedResourceRoots = unlisted;
		}

		IEnumerable<string> GetWebcilFiles(ICollection<string> dirs, string simpleName, string culture) {
			foreach (var dir in dirs.ToArray()) {
				foreach (var path in webcilFiles.Find(dir, culture, simpleName))
					yield return path;
			}
		}

		static IEnumerable<string> GetSearchPathFiles(ICollection<string> dirs, string simpleName, string culture) {
			foreach (var dir in dirs.ToArray()) {
				var dir2 = culture.Length == 0 ? dir : Combine(dir, culture);
				if (dir2 is null)
					continue;
				foreach (var ext in extensions) {
					var path = Combine(dir2, simpleName + ext);
					if (path is not null && File2.Exists(path))
						yield return path;
				}
			}
		}
		static readonly string[] extensions = [".dll", ".exe"];

		// Windows and macOS (by default) don't compare names case sensitively (the runtime's PathInternal.IsCaseSensitive)
		static readonly bool isCaseInsensitiveFileSystem = HostEnvironment.GetOS(null) is HostOS.Windows or HostOS.MacOS;
		// After isCaseInsensitiveFileSystem: static fields are initialized in the order they're declared
		internal static readonly StringComparison pathComparison = isCaseInsensitiveFileSystem ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		internal static readonly StringComparer pathComparer = isCaseInsensitiveFileSystem ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

		// The casing of a culture's name (CultureInfo.Name, eg. DE-de is de-DE): BCP-47 rules, a lowercase language,
		// a title-case 4-letter script and an uppercase 2-letter region; after a 1-letter subtag (an extension, eg.
		// x-private) everything is lowercase. CultureInfo.GetCultureInfo() isn't used: with ICU it accepts any well-
		// formed name (eg. qq-1a from a hostile module) and caches it for the life of the process.
		internal static string GetCultureInfoName(string culture) {
			var parts = culture.Split('-');
			bool isExtension = false;
			for (int i = 0; i < parts.Length; i++) {
				var part = parts[i];
				if (part.Length == 1)
					isExtension = true;
				if (i == 0 || isExtension || !IsAsciiLetters(part))
					parts[i] = part.ToLowerInvariant();
				else if (part.Length == 2)
					parts[i] = part.ToUpperInvariant();
				else if (part.Length == 4)
					parts[i] = part.Substring(0, 1).ToUpperInvariant() + part.Substring(1).ToLowerInvariant();
				// The known names that don't follow the rules: ICU's en-US-POSIX and .NET's legacy zh-CHS and zh-CHT
				else if (StringComparer.OrdinalIgnoreCase.Equals(part, "POSIX") || StringComparer.OrdinalIgnoreCase.Equals(part, "CHS") || StringComparer.OrdinalIgnoreCase.Equals(part, "CHT"))
					parts[i] = part.ToUpperInvariant();
				else
					parts[i] = part.ToLowerInvariant();
			}
			return string.Join("-", parts);
		}

		static bool IsAsciiLetters(string s) {
			foreach (var c in s) {
				if (c is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z'))
					return false;
			}
			return true;
		}

		static string? GetDirectoryName(string? path) {
			if (String2.IsNullOrEmpty(path))
				return null;
			try {
				var dir = Path.GetDirectoryName(path);
				return String2.IsNullOrEmpty(dir) ? null : dir;
			}
			catch (Exception ex) when (ex is ArgumentException or PathTooLongException) {
				return null;
			}
		}

		static string? Combine(string? dir, string name) {
			if (dir is null)
				return null;
			try {
				return Path.Combine(dir, name);
			}
			catch (ArgumentException) {
				return null;
			}
		}

		static AssemblyDef? TryLoad(string path, ModuleCreationOptions options) {
			// A FIFO (eg. a *.dll in the app's directory) or a link to a pipe would block the load
			if (!RegularFile.HasData(path))
				return null;
			ModuleDefMD? module = null;
			try {
				module = ModuleDefMD.Load(path, options);
				if (module.Assembly is AssemblyDef asm) {
					module = null;
					return asm;
				}
			}
			catch {
			}
			finally {
				module?.Dispose();
			}
			return null;
		}

		/// <summary>
		/// The runtime's rule (src/coreclr/binder/assemblybindercommon.cpp, <c>IsCompatibleAssemblyVersion()</c>):
		/// the found version must be the requested version or higher. A missing version number (-1 or 65535, the
		/// metadata's value, eg. a reference without a version is 65535.65535.65535.65535) matches any number, a found
		/// missing number only matches a missing requested number.
		/// </summary>
		internal static bool IsCompatibleVersion(Version? requested, Version? found) {
			if (requested is null)
				return true;
			if (found is null)
				return false;
			int[] r = [requested.Major, requested.Minor, requested.Build, requested.Revision];
			int[] f = [found.Major, found.Minor, found.Build, found.Revision];
			for (int i = 0; i < 4; i++) {
				if (IsUnspecified(r[i]))
					return true;
				if (IsUnspecified(f[i]) || r[i] > f[i])
					return false;
				if (r[i] < f[i])
					return true;
			}
			return true;
		}
		static bool IsUnspecified(int value) => value is < 0 or ushort.MaxValue;

		/// <summary>
		/// Adds a module's assembly to the cache
		/// </summary>
		/// <param name="module">The module</param>
		/// <returns><c>true</c> if its assembly is cached, <c>false</c> if another assembly with the same simple name
		/// and culture is cached or if <paramref name="module"/> or its assembly is <c>null</c></returns>
		public bool AddToCache([NotNullWhen(true)] ModuleDef? module) => module is not null && AddToCache(module.Assembly);

		/// <summary>
		/// Adds an assembly to the cache
		/// </summary>
		/// <param name="asm">The assembly</param>
		/// <returns><c>true</c> if it's cached, <c>false</c> if another assembly with the same simple name and culture
		/// is cached or if <paramref name="asm"/> is <c>null</c></returns>
		public bool AddToCache([NotNullWhen(true)] AssemblyDef? asm) {
			if (asm is null)
				return false;
			var key = GetKey(asm);
			theLock.Enter();
			try {
				if (cachedAssemblies.TryGetValue(key, out var cached))
					return cached == asm;
				cachedAssemblies[key] = asm;
				// Also its satellite assemblies: they can be in its directory. The other missing assemblies aren't searched for
				// again: a tool can add many files.
				RemoveNotFound(notFound, key, asm);
				foreach (var keys in notFoundWebcil.Values)
					RemoveNotFound(keys, key, asm);
				return true;
			}
			finally {
				theLock.Exit();
			}
		}

		static void RemoveNotFound(HashSet<string> notFound, string key, AssemblyDef asm) {
			notFound.Remove(key);
			if (notFound.Count != 0) {
				var satelliteKey = UTF8String.ToSystemStringOrEmpty(asm.Name) + ".resources\0";
				notFound.RemoveWhere(a => a.Length > satelliteKey.Length && BinderNameComparer.Instance.Equals(a.Substring(0, satelliteKey.Length), satelliteKey));
			}
		}

		/// <summary>
		/// Removes a module's assembly from the cache
		/// </summary>
		/// <param name="module">The module</param>
		/// <returns><c>true</c> if it was removed</returns>
		public bool Remove([NotNullWhen(true)] ModuleDef? module) => module is not null && Remove(module.Assembly);

		/// <summary>
		/// Removes an assembly from the cache
		/// </summary>
		/// <param name="asm">The assembly</param>
		/// <returns><c>true</c> if it was removed</returns>
		public bool Remove([NotNullWhen(true)] AssemblyDef? asm) {
			if (asm is null)
				return false;
			theLock.Enter();
			try {
				// It can be cached under more than one name: the requested name (eg. a satellite assembly found by the runtime's
				// fallback, or a neutral request found in the AppPaths, has another name or culture), and its name when AddToCache()
				// was called
				string[] keys = [.. cachedAssemblies.Where(a => a.Value == asm).Select(a => a.Key)];
				foreach (var key in keys)
					cachedAssemblies.Remove(key);
				anyVersionAssemblies.Remove(asm);
				return keys.Length > 0;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>
		/// Clears the cache and calls <see cref="IDisposable.Dispose()"/> on each cached module. Use
		/// <see cref="Remove(AssemblyDef)"/> to remove the assemblies you added with <see cref="AddToCache(AssemblyDef)"/>
		/// first if you don't want them disposed.
		/// </summary>
		public void Clear() {
			List<AssemblyDef> asms;
			theLock.Enter();
			try {
				asms = [.. cachedAssemblies.Values];
				cachedAssemblies.Clear();
				failedPaths.Clear();
				mismatchedPaths.Clear();
				notFound.Clear();
				notFoundWebcil.Clear();
				anyVersionAssemblies.Clear();
				resourceRootsByEntry = null;
				unlistedResourceRoots = null;
				webcilFiles.Clear();
			}
			finally {
				theLock.Exit();
			}
			foreach (var asm in asms) {
				foreach (var mod in asm.Modules)
					mod?.Dispose();
			}
		}

		/// <summary>
		/// Gets the cached assemblies
		/// </summary>
		/// <returns>The cached assemblies</returns>
		public IEnumerable<AssemblyDef> GetCachedAssemblies() {
			theLock.Enter();
			try {
				return cachedAssemblies.Values.ToArray();
			}
			finally {
				theLock.Exit();
			}
		}
	}
}
