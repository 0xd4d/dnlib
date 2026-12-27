// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.DotNetHost {
	/// <summary>
	/// What the .NET host gives the runtime when an app starts: the trusted platform assemblies (TPA) and the
	/// directories with satellite assemblies
	/// </summary>
	sealed class DotNetAppContext {
		public string? AppDirectory;
		public string? AppPath;
		public string? DotNetRoot;
		public RuntimeIdentifier Rid = null!;
		public bool IsSelfContained;
		// No runtimeconfig.json: the frameworks were guessed from the target framework
		public bool IsGuessed;
		public readonly List<FxDefinition> Frameworks = [];
		// Simple name -> path, in host order
		public readonly Dictionary<string, string> Tpa = new(BinderNameComparer.Instance);
		public readonly List<string> TpaPaths = [];
		public readonly List<string> ResourceRoots = [];
		// Microsoft.NETCore.DotNetHostPolicy.SetAppPaths = true: the app directory, the runtime looks for <name>.dll and
		// <name>.exe (satellite assemblies: <culture>/<name>.dll) that aren't in the TPA list there
		public readonly List<string> AppPaths = [];
	}

	/// <summary>
	/// The app's (or library's) module: the given one, or the file loaded once when it's needed
	/// </summary>
	sealed class LazyModule : IDisposable {
		readonly string? path;
		// The app's <name>.dll if path is its app host (a native file)
		readonly string? fallbackPath;
		ModuleDefMD? loaded;
		bool triedToLoad;

		public LazyModule(string? path, ModuleDef? module, string? fallbackPath = null) {
			this.path = path;
			Module = module;
			this.fallbackPath = fallbackPath;
		}

		public ModuleDef? Module {
			get {
				if (field is null && !triedToLoad) {
					triedToLoad = true;
					field = loaded = TryLoad(path) ?? TryLoad(fallbackPath);
				}
				return field;
			}

			private set;
		}

		static ModuleDefMD? TryLoad(string? path) {
			if (String2.IsNullOrEmpty(path) || !RegularFile.HasData(path))
				return null;
			try {
				return ModuleDefMD.Load(path, AssemblyResolverFactory.NoPdbOptions);
			}
			catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
				return null;
			}
		}

		public void Dispose() => loaded?.Dispose();
	}

	static class AppContextBuilder {
		const string NetCoreApp = "Microsoft.NETCore.App";
		const string AspNetCoreApp = "Microsoft.AspNetCore.App";
		const string WindowsDesktopApp = "Microsoft.WindowsDesktop.App";

		static HostSettings CreateSettings(DotNetAssemblyResolverOptions options) {
			var settings = new HostSettings {
				OverrideRollForward = options.RollForward,
				RollForwardToPrerelease = options.RollForwardToPrerelease,
				UseEnvironmentVariables = options.UseEnvironmentVariables,
				EnvironmentVariables = options.EnvironmentVariables,
				TestHooks = options.TestHooks,
			};
			var disabled = settings.GetEnvironmentVariable("DOTNET_DISABLE_RUNTIME_VERSIONS");
			if (disabled is not null)
				settings.DisabledVersions = disabled.Split([';'], StringSplitOptions.RemoveEmptyEntries);
			return settings;
		}

		// An app host (app.exe, or app on Linux and macOS) is a native file, the app's main assembly is <name>.dll
		static string? GetAppDllPath(string? appPath) {
			if (String2.IsNullOrEmpty(appPath) || appPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
				return null;
			try {
				var dir = Path.GetDirectoryName(appPath);
				return String2.IsNullOrEmpty(dir) ? GetAppBaseName(appPath) + ".dll" : Path.Combine(dir, GetAppBaseName(appPath) + ".dll");
			}
			catch (Exception ex) when (ex is ArgumentException or PathTooLongException) {
				return null;
			}
		}

		/// <summary>
		/// Linux/macOS: the host follows symbolic links (<c>realpath()</c>) of the app host and the app, eg. a link in
		/// <c>/usr/bin</c> to an app. Returns the path without links if it's an app (a runtimeconfig.json file is next to
		/// it), else <c>null</c> (eg. a link to a library, or the path has no links). A link to an app host is followed by
		/// <see cref="AppHost.TryGetAppPath(string)"/> (the file is read once).
		/// </summary>
		internal static string? GetRealAppPath(string path) {
			if (HostEnvironment.GetOS(null) == HostOS.Windows || String2.IsNullOrEmpty(path))
				return null;
			var real = RegularFile.GetRealPath(path);
			if (real is null || StringComparer.Ordinal.Equals(real, GetFullPath(path)))
				return null;
			return HasRuntimeConfig(real) ? real : null;
		}

		// <name>.runtimeconfig.json is next to the file
		internal static bool HasRuntimeConfig(string path) {
			try {
				var dir = Path.GetDirectoryName(Path.GetFullPath(path));
				return !String2.IsNullOrEmpty(dir) && File2.Exists(Path.Combine(dir, GetAppBaseName(path) + ".runtimeconfig.json"));
			}
			catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) {
				return false;
			}
		}

		/// <summary>
		/// The name of an app's runtimeconfig.json and deps.json files without the extension: the file name without
		/// <c>.dll</c> or <c>.exe</c>. A Linux/macOS app host has no extension (<c>My.App</c> is <c>My.App.dll</c>'s app host).
		/// </summary>
		internal static string GetAppBaseName(string path) {
			var name = Path.GetFileName(path);
			if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
				return name.Substring(0, name.Length - 4);
			return name;
		}

		static string? GetFullPath(string path) {
			try {
				return Path.GetFullPath(path);
			}
			catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) {
			}
			return null;
		}

		/// <summary>
		/// Creates the context of an app (its runtimeconfig.json and deps.json are next to it), or of a library if
		/// there's no runtimeconfig.json (the frameworks are then guessed from <paramref name="module"/>'s target framework)
		/// </summary>
		/// <param name="appPath">The app's main assembly or a library or null if unknown</param>
		/// <param name="module">The module of <paramref name="appPath"/> if it's already loaded, or null</param>
		/// <param name="options">Options</param>
		/// <param name="jsonCache">The factory's last read JSON file or null</param>
		public static DotNetAppContext Create(string? appPath, ModuleDef? module, DotNetAssemblyResolverOptions options, JsonFileCache? jsonCache = null) {
			if (!String2.IsNullOrEmpty(appPath) && GetRealAppPath(appPath) is string realAppPath)
				appPath = realAppPath;
			// An app host whose app isn't next to it (eg. dnSpy's bin\dnSpy.dll): the app it starts
			string? appHostPath = null;
			if (module is null && !String2.IsNullOrEmpty(appPath) && !HasRuntimeConfig(appPath) && AppHost.TryGetAppPath(appPath) is string appOfAppHost) {
				appHostPath = appPath;
				appPath = appOfAppHost;
			}
			using var lazyModule = new LazyModule(appPath, module, GetAppDllPath(appPath));
			return Create(appPath, appHostPath, lazyModule, options, jsonCache);
		}

		// The app host of an app: the given one, else the one next to the app (app.exe, or app on Linux and macOS)
		static IEnumerable<string> GetAppHostCandidates(string? appPath, string? appHostPath) {
			if (appHostPath is not null) {
				yield return appHostPath;
				yield break;
			}
			if (String2.IsNullOrEmpty(appPath))
				yield break;
			if (!appPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) {
				yield return appPath;
				yield break;
			}
			string? dir;
			try {
				dir = Path.GetDirectoryName(appPath);
			}
			catch (Exception ex) when (ex is ArgumentException or PathTooLongException) {
				yield break;
			}
			if (String2.IsNullOrEmpty(dir))
				yield break;
			var baseName = GetAppBaseName(appPath);
			foreach (var name in new[] { baseName + ".exe", baseName }) {
				var path = Path.Combine(dir, name);
				if (File2.Exists(path))
					yield return path;
			}
		}

		// The frameworks' runtimeconfig.json and deps.json files together. A real framework's files have about 30 KiB
		// (a real .NET root's about 50 KiB), a hostile .NET directory (eg. an app's own app-relative .NET) can have
		// frameworks whose files are links to one big file.
		const long MaxFrameworkJsonBytes = 4 * 1024 * 1024;

		static DotNetAppContext Create(string? appPath, string? appHostPath, LazyModule module, DotNetAssemblyResolverOptions options, JsonFileCache? jsonCache) {
			var settings = CreateSettings(options);
			var ctx = new DotNetAppContext();

			string? appDir = null, configPath = null, devConfigPath = null, depsPath = null;
			if (!String2.IsNullOrEmpty(appPath) && GetFullPath(appPath) is string fullAppPath) {
				// An app host next to its app: the app's main assembly
				ctx.AppPath = GetAppDllPath(fullAppPath) is string dllPath && File2.Exists(dllPath) ? dllPath : fullAppPath;
				appDir = Path.GetDirectoryName(fullAppPath);
				var baseName = GetAppBaseName(fullAppPath);
				if (!String2.IsNullOrEmpty(appDir)) {
					configPath = Path.Combine(appDir, baseName + ".runtimeconfig.json");
					devConfigPath = Path.Combine(appDir, baseName + ".runtimeconfig.dev.json");
					depsPath = Path.Combine(appDir, baseName + ".deps.json");
				}
				else
					appDir = null;
			}
			ctx.AppDirectory = appDir;

			RuntimeConfig? config = null;
			if (configPath is not null && devConfigPath is not null) {
				config = RuntimeConfig.Read(configPath, devConfigPath, settings);
				if (!config.Exists || !config.IsValid)
					config = null;
			}

			// A runtimeconfig.json without frameworks is a self-contained app's, the runtime is in the app directory
			// (or in its deps.json). If there's no runtime, the host fails, dnlib guesses the frameworks.
			if (config is not null && !config.IsFrameworkDependent && (appDir is null ||
				(!File2.Exists(Path.Combine(appDir, "System.Private.CoreLib.dll")) && (depsPath is null || !File2.Exists(depsPath)))))
				config = null;

			bool isSelfContained;
			if (config is not null)
				isSelfContained = !config.IsFrameworkDependent;
			else if (appDir is not null && File2.Exists(Path.Combine(appDir, "System.Private.CoreLib.dll"))) {
				// The host: no runtimeconfig.json but the runtime is in the app directory
				isSelfContained = true;
				config = RuntimeConfig.Read(string.Empty, string.Empty, settings);
			}
			else {
				isSelfContained = false;
				ctx.IsGuessed = true;
			}
			ctx.IsSelfContained = isSelfContained;

			var appDepsJson = depsPath is null ? null : JsonFileCache.Read(jsonCache, depsPath);
			ctx.Rid = GetRuntimeIdentifier(options, settings, appDepsJson, module);

			// The frameworks' JSON files are read once (the root framework's deps.json first)
			var fxBudget = new JsonReadBudget(settings.TestHooks?.FrameworkJsonBytes ?? MaxFrameworkJsonBytes);
			if (!isSelfContained) {
				var dotnetRoot = options.DotNetRoot;
				if (!String2.IsNullOrEmpty(dotnetRoot))
					dotnetRoot = GetFullPath(dotnetRoot);
				else {
					// The app host's .NET search options (.NET 9+): an app-relative .NET directory is searched first.
					// dnlib: if it doesn't exist, the normal search is used (the host may skip DOTNET_ROOT or the global location).
					foreach (var appHost in GetAppHostCandidates(appPath, appHostPath)) {
						if ((dotnetRoot = AppHost.TryGetAppRelativeDotNetRoot(appHost, appDir)) is not null)
							break;
					}
					dotnetRoot ??= HostEnvironment.FindDotNetRoot(ctx.Rid, settings);
				}
				ctx.DotNetRoot = dotnetRoot;
				config ??= CreateGuessedConfig(module.Module, options, settings, dotnetRoot);
				ctx.Frameworks.AddRange(FrameworkResolver.Resolve(dotnetRoot, config, settings, fxBudget, useReferencePacks: ctx.IsGuessed && options.UseReferencePacks));
			}
			config ??= RuntimeConfig.Read(string.Empty, string.Empty, settings);

			// The root framework's deps.json is read once (it's also read below)
			JsonValue? rootFxDepsJson = null;
			if (ctx.Frameworks.Count != 0) {
				var rootFx = ctx.Frameworks[ctx.Frameworks.Count - 1];
				if (!rootFx.IsReferencePack)
					rootFxDepsJson = JsonReader.TryReadFile(DepsJson.Join(rootFx.Directory, rootFx.Name + ".deps.json"), fxBudget);
			}

			// The host's RIDs are built into it: the RID its .NET was built for first. A distro's .NET (eg. Arch,
			// Fedora, Alpine) has its own RID (eg. arch-x64, its assets are used before linux-x64's), it's in the root
			// framework's deps.json. The host ignores the app's RID (eg. linux-x64 in its deps.json). dnlib: not if the
			// RID option is set or the app's RID isn't in the distro RID's list (eg. linux-musl-x64 or win-x64: dnlib
			// resolves the app like on the computer it was published for).
			string hostRidOS = HostEnvironment.GetPortableOS(settings);
			if (String2.IsNullOrEmpty(options.RuntimeIdentifier) && GetTargetRid(rootFxDepsJson) is string fxRidName) {
				var fxRid = RuntimeIdentifier.Parse(fxRidName);
				if (fxRid.HostOS == HostEnvironment.GetOS(settings) && fxRid.HostOS == ctx.Rid.HostOS &&
					StringComparer.Ordinal.Equals(fxRid.Architecture, ctx.Rid.Architecture) && fxRid.GetHostRids().Contains(ctx.Rid.Rid)) {
					ctx.Rid = fxRid;
					hostRidOS = fxRid.OS;
				}
			}
			var hostRids = ctx.Rid.GetHostRids();
			// The RID option is the computer the app runs on, this computer's DOTNET_RUNTIME_ID isn't used
			if (String2.IsNullOrEmpty(options.RuntimeIdentifier) && settings.GetEnvironmentVariable("DOTNET_RUNTIME_ID") is string envRid)
				hostRids.Insert(0, envRid);

			var properties = GetCombinedProperties(config, ctx.Frameworks);
			// The host's hostpolicy_context_t::initialize(): the last key wins, the name isn't case sensitive
			if (appDir is not null) {
				bool setAppPaths = false;
				foreach (var kv in properties) {
					if (StringComparer.OrdinalIgnoreCase.Equals(kv.Key, "Microsoft.NETCore.DotNetHostPolicy.SetAppPaths"))
						setAppPaths = StringComparer.OrdinalIgnoreCase.Equals(kv.Value, "true");
				}
				if (setAppPaths)
					ctx.AppPaths.Add(appDir);
			}

			// The RID graph is in the root framework's deps.json (or the app's if self-contained). .NET 7 and older always use
			// it, later versions only if System.Runtime.Loader.UseRidGraph is true.
			Dictionary<string, List<string>>? ridGraph = null;
			string? graphRid = null;
			bool alwaysUsesRidGraph = GetRuntimeVersion(ctx, config) is { Major: <= 7 };
			if (alwaysUsesRidGraph || (properties.TryGetValue("System.Runtime.Loader.UseRidGraph", out var useRidGraph) &&
				StringComparer.OrdinalIgnoreCase.Equals(useRidGraph, "true"))) {
				var rootDepsJson = ctx.Frameworks.Count != 0 ? rootFxDepsJson : appDepsJson;
				ridGraph = rootDepsJson is null ? [] : DepsJson.ReadRidFallbackGraph(rootDepsJson);
				// The host's get_current_machine_rid(): DOTNET_RUNTIME_ID, else this OS's RID (eg. a Linux distro's),
				// else (not in the graph) the host's own RID (eg. linux-x64, or a distro's .NET's arch-x64). dnlib: the RID
				// option is this computer's RID, and an app that was published for another OS is resolved like on that OS.
				// On Windows both are win10 (also on Windows 11). On other OSes the host uses a versioned RID (eg. osx.13,
				// freebsd.14), dnlib the portable RID (osx, freebsd): the graph doesn't have the RIDs of new versions and the
				// host then uses the portable RID too. Use the RID option to get a versioned RID.
				var arch = ctx.Rid.Architecture.Length == 0 ? HostEnvironment.GetOSArchitecture(settings) : ctx.Rid.Architecture;
				bool isWindows = HostEnvironment.GetOS(settings) == HostOS.Windows;
				string? envRid2 = null;
				if (String2.IsNullOrEmpty(options.RuntimeIdentifier))
					envRid2 = settings.GetEnvironmentVariable("DOTNET_RUNTIME_ID");
				bool isThisComputer = envRid2 is not null || (String2.IsNullOrEmpty(options.RuntimeIdentifier) && StringComparer.Ordinal.Equals(ctx.Rid.OS, hostRidOS));
				if (isThisComputer && rootDepsJson is not null) {
					graphRid = envRid2 ?? (isWindows ? "win10" : HostEnvironment.GetOSRid(settings)) + "-" + arch;
					// If the graph doesn't have the host's own RID either, only assets with exactly that RID are used
					if (!ridGraph.ContainsKey(graphRid))
						graphRid = (isWindows ? "win10" : hostRidOS) + "-" + arch;
				}
				else {
					graphRid = envRid2 ?? ctx.Rid.Rid;
					if (!ridGraph.ContainsKey(graphRid))
						graphRid = ctx.Rid.GetHostRids().Find(ridGraph.ContainsKey) ?? hostRidOS + "-" + arch;
					if (StringComparer.Ordinal.Equals(graphRid, "win-" + arch) && ridGraph.ContainsKey("win10-" + arch))
						graphRid = "win10-" + arch;
					// No host has this RID or graph: use the RIDs of a later version
					if (alwaysUsesRidGraph && !ridGraph.ContainsKey(graphRid)) {
						graphRid = null;
						ridGraph = null;
					}
				}
			}

			// The app's deps.json is index 0, then the frameworks. The lowest (root) framework is read as self-contained.
			var allDeps = new List<DepsJson>();
			bool appIsFrameworkDependent = ctx.Frameworks.Count != 0 || config.IsFrameworkDependent;
			allDeps.Add(depsPath is null ? DepsJson.Read(string.Empty, appIsFrameworkDependent, hostRids, graphRid, ridGraph) :
				DepsJson.Read(depsPath, appDepsJson, appIsFrameworkDependent, hostRids, graphRid, ridGraph));
			for (int i = 0; i < ctx.Frameworks.Count; i++) {
				var fx = ctx.Frameworks[i];
				bool isLowest = i == ctx.Frameworks.Count - 1;
				var fxDepsPath = DepsJson.Join(fx.Directory, fx.Name + ".deps.json");
				allDeps.Add(isLowest && rootFxDepsJson is not null ?
					DepsJson.Read(fxDepsPath, rootFxDepsJson, false, hostRids, graphRid, ridGraph) :
					DepsJson.Read(fxDepsPath, JsonReader.TryReadFile(fxDepsPath, fxBudget), !isLowest, hostRids, graphRid, ridGraph));
			}

			var resolver = new DepsResolver(ctx, appDir, allDeps, GetProbePaths(config, ctx), UsesNativeImageNames(ctx, config));
			resolver.ResolveTpaList();
			resolver.ResolveResourceRoots();
			resolver.AddCoreLib();
			return ctx;
		}

		// .NET 10 and older: X.ni.dll (and X.ni.exe) is a native image of X, it's used instead of X.dll (removed in .NET 11).
		// Unknown: .NET 11 and later.
		static bool UsesNativeImageNames(DotNetAppContext ctx, RuntimeConfig config) =>
			GetRuntimeVersion(ctx, config) is { Major: <= 10 };

		// The runtime is the root framework's (the requested version if it's missing) or a self-contained app's
		// (includedFrameworks). Null if it's unknown.
		static FxVersion? GetRuntimeVersion(DotNetAppContext ctx, RuntimeConfig config) {
			string? version = null;
			for (int i = ctx.Frameworks.Count - 1; i >= 0 && version is null; i--) {
				if (StringComparer.Ordinal.Equals(ctx.Frameworks[i].Name, NetCoreApp))
					version = ctx.Frameworks[i].FoundVersion;
			}
			foreach (var fx in ctx.IsSelfContained ? config.IncludedFrameworks : config.Frameworks) {
				if (version is null && StringComparer.Ordinal.Equals(fx.Name, NetCoreApp))
					version = fx.VersionString;
			}
			return FxVersion.TryParse(version, out var v) ? v : null;
		}

		// The host's corehost_init_t: the configProperties of the app and its frameworks, the first one wins (the app,
		// then the frameworks from the highest to the root framework)
		static Dictionary<string, string> GetCombinedProperties(RuntimeConfig appConfig, List<FxDefinition> frameworks) {
			var result = new Dictionary<string, string>(StringComparer.Ordinal);
			var configs = new List<RuntimeConfig> { appConfig };
			foreach (var fx in frameworks) {
				if (fx.RuntimeConfig is RuntimeConfig fxConfig && fxConfig.IsValid)
					configs.Add(fxConfig);
			}
			foreach (var config in configs) {
				foreach (var kv in config.Properties) {
					if (!result.ContainsKey(kv.Key))
						result.Add(kv.Key, kv.Value);
				}
			}
			return result;
		}

		// The host's get_probe_fullpaths(): the app's and then each framework's additionalProbingPaths.
		// A path is made full (relative to the current directory) and must exist, else |arch|/|tfm| (or
		// |arch|\|tfm|) is replaced by the architecture and the app's TFM and that path must exist.
		// dnlib: real apps have a few (eg. the NuGet cache), each missing asset is looked up in each of them
		const int MaxProbePaths = 16;
		// Each path is checked on disk (a missing one too, eg. 900k missing paths took seconds)
		internal const int MaxProbePathChecks = 64;

		static List<string> GetProbePaths(RuntimeConfig appConfig, DotNetAppContext ctx) {
			var result = new List<string>();
			// A path that's already in the list can't find anything new (the first match is used)
			var unique = new HashSet<string>(DotNetAssemblyResolver.pathComparer);
			void Add(string full) {
				if (result.Count < MaxProbePaths && unique.Add(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))
					result.Add(full);
			}
			var arch = ctx.Rid.Architecture;
			var tfm = appConfig.Tfm ?? string.Empty;
			var configs = new List<RuntimeConfig> { appConfig };
			foreach (var fx in ctx.Frameworks) {
				if (fx.RuntimeConfig is RuntimeConfig fxConfig && fxConfig.IsValid)
					configs.Add(fxConfig);
			}
			// The same string isn't checked on disk again
			var seen = new HashSet<string>(StringComparer.Ordinal);
			int checks = 0;
			foreach (var config in configs) {
				foreach (var path in config.ProbePaths) {
					if (result.Count >= MaxProbePaths || checks >= MaxProbePathChecks)
						return result;
					if (!seen.Add(path))
						continue;
					checks++;
					if (GetExistingFullPath(path, ctx) is string full) {
						Add(full);
						continue;
					}
					foreach (var placeholder in new[] { "|arch|\\|tfm|", "|arch|/|tfm|" }) {
						int index = path.IndexOf(placeholder, StringComparison.Ordinal);
						if (index < 0)
							continue;
						var replaced = path.Substring(0, index) + arch + Path.DirectorySeparatorChar + tfm + path.Substring(index + placeholder.Length);
						if (GetExistingFullPath(replaced, ctx) is string full2)
							Add(full2);
						break;
					}
				}
			}
			return result;
		}

		static string? GetExistingFullPath(string path, DotNetAppContext ctx) {
			if (path.Length == 0)
				return null;
			var full = GetFullPath(path);
			// Linux and macOS: a path in /net/<host>/ mounts a network share (not if the app is on that host)
			if (full is not null && HostEnvironment.IsOtherAutomountPath(full, new[] { ctx.AppDirectory }))
				return null;
			// A runtimeconfig.json file is untrusted (the host runs a trusted app). On Windows a network path
			// (\\server\share, //server/share, \\?\UNC\..., \??\UNC\...) would connect to the server, which can
			// leak the user's NTLM hash. Only a path on a drive (X:\) is used.
			if (full is not null && HostEnvironment.GetOS(null) == HostOS.Windows && !IsDrivePath(full))
				return null;
			try {
				return full is not null && Directory.Exists(full) ? full : null;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) {
				return null;
			}
		}

		// X:\ or X:/ (and not \\server, \\?\, \??\, a relative path, ...)
		internal static bool IsDrivePath(string path) =>
			path.Length >= 3 && ((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) &&
			path[1] == ':' && (path[2] == '\\' || path[2] == '/');

		static RuntimeIdentifier GetRuntimeIdentifier(DotNetAssemblyResolverOptions options, HostSettings settings, JsonValue? appDepsJson, LazyModule module) {
			string GetArch() => (module.Module is ModuleDef mod ? GetArchitecture(mod) : null) ?? HostEnvironment.GetOSArchitecture(settings);
			if (!String2.IsNullOrEmpty(options.RuntimeIdentifier)) {
				var rid = RuntimeIdentifier.Parse(options.RuntimeIdentifier);
				// A RID without an architecture (eg. "linux"): the app's (eg. linux-x64 assets, the |arch| probe path)
				return rid.Architecture.Length == 0 ? rid.WithArchitecture(GetArch()) : rid;
			}
			// An app published for a RID: ".NETCoreApp,Version=v8.0/win-x64"
			if (GetTargetRid(appDepsJson) is string targetRid)
				return RuntimeIdentifier.Parse(targetRid);
			return RuntimeIdentifier.Create(HostEnvironment.GetPortableOS(settings), GetArch());
		}

		// The RID of a deps.json's runtimeTarget (".NETCoreApp,Version=v8.0/win-x64") or null
		static string? GetTargetRid(JsonValue? depsJson) {
			var runtimeTarget = depsJson?["runtimeTarget"];
			var targetName = runtimeTarget is null ? null : runtimeTarget.IsString ? runtimeTarget.String : runtimeTarget.GetString("name");
			if (targetName is null)
				return null;
			int slash = targetName.IndexOf('/');
			return slash >= 0 && slash + 1 < targetName.Length ? targetName.Substring(slash + 1) : null;
		}

		// The architecture of the app's main module, or null if it's AnyCPU or unknown
		static string? GetArchitecture(ModuleDef module) => module.Machine switch {
			Machine.AMD64 => "x64",
			Machine.ARM64 => "arm64",
			Machine.ARMNT => "arm",
			Machine.I386 => module.Is32BitRequired ? "x86" : null,
			_ => null,
		};

		// true if the module references an assembly that's in an installed version of the framework and in no
		// installed version of Microsoft.NETCore.App (eg. WindowsBase is in both)
		static bool References(ModuleDef? module, string? dotnetRoot, string frameworkName, ref HashSet<string>? netCoreNames) {
			if (module is null || dotnetRoot is null)
				return false;
			var fxDirs = GetFrameworkDirectories(dotnetRoot, frameworkName);
			if (fxDirs.Count == 0)
				return false;
			// Each directory is listed once (a module can have many AssemblyRefs)
			var fxNames = GetDllNames(fxDirs);
			netCoreNames ??= GetDllNames(GetFrameworkDirectories(dotnetRoot, NetCoreApp));
			fxNames.ExceptWith(netCoreNames);
			if (fxNames.Count == 0)
				return false;
			foreach (var asmRef in module.GetAssemblyRefs()) {
				if (fxNames.Contains(UTF8String.ToSystemStringOrEmpty(asmRef.Name)))
					return true;
			}
			return false;
		}

		// The names of the *.dll files (without the extension), case insensitive like a file system on Windows/macOS
		static HashSet<string> GetDllNames(List<string> dirs) {
			var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var dir in dirs) {
				try {
					foreach (var file in Directory.GetFiles(dir, "*.dll"))
						names.Add(Path.GetFileNameWithoutExtension(file));
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) {
				}
			}
			return names;
		}

		static List<string> GetFrameworkDirectories(string dotnetRoot, string frameworkName) {
			var result = new List<string>();
			string fxDir;
			try {
				fxDir = Path.Combine(Path.Combine(dotnetRoot, "shared"), frameworkName);
			}
			catch (ArgumentException) {
				return result;
			}
			foreach (var name in FrameworkResolver.GetDirectoryNames(fxDir)) {
				var dir = Path.Combine(fxDir, name);
				if (FxVersion.TryParse(name, out _) && File2.Exists(Path.Combine(dir, frameworkName + ".deps.json")))
					result.Add(dir);
			}
			return result;
		}

		/// <summary>
		/// A library has no runtimeconfig.json: its frameworks are guessed from its target framework
		/// </summary>
		static RuntimeConfig CreateGuessedConfig(ModuleDef? module, DotNetAssemblyResolverOptions options, HostSettings settings, string? dotnetRoot) {
			var frameworks = new List<KeyValuePair<string, string>>();
			var kind = TargetRuntimeDetector.Detect(module);
			var version = options.LibraryFrameworkVersion;
			if (version is null && kind == TargetRuntime.DotNet) {
				if (module?.Assembly?.TryGetOriginalTargetFrameworkAttribute(out var framework, out var tfaVersion, out _) == true &&
					StringComparer.OrdinalIgnoreCase.Equals(framework, ".NETCoreApp"))
					version = tfaVersion;
				// No TargetFrameworkAttribute: System.Runtime 5.0.0.0 and later is the .NET version
				else if (module?.CorLibTypes.AssemblyRef.Version is Version corLibVersion && corLibVersion.Major >= 5)
					version = new Version(corLibVersion.Major, corLibVersion.Minor, 0);
			}
			// ASP.NET Core and WindowsDesktop only if the module references one of their assemblies: they reference
			// their own Microsoft.NETCore.App version, eg. only ASP.NET Core 10 is installed and the library is a .NET 8 library
			HashSet<string>? netCoreNames = null;
			bool useAspNetCore = References(module, dotnetRoot, AspNetCoreApp, ref netCoreNames);
			bool useWindowsDesktop = References(module, dotnetRoot, WindowsDesktopApp, ref netCoreNames);
			if (version is not null) {
				var v = $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
				if (useAspNetCore)
					frameworks.Add(new(AspNetCoreApp, v));
				if (useWindowsDesktop)
					frameworks.Add(new(WindowsDesktopApp, v));
				frameworks.Add(new(NetCoreApp, v));
				return RuntimeConfig.CreateFrameworkDependent(settings, frameworks, options.LibraryRollForward);
			}
			// .NET Standard (or an unknown .NET version, or a .NET Framework library): the latest installed .NET
			if (useAspNetCore && kind != TargetRuntime.NetFramework)
				frameworks.Add(new(AspNetCoreApp, "0.0.0"));
			if (useWindowsDesktop)
				frameworks.Add(new(WindowsDesktopApp, "0.0.0"));
			frameworks.Add(new(NetCoreApp, "0.0.0"));
			return RuntimeConfig.CreateFrameworkDependent(settings, frameworks, DotNetRollForward.LatestMajor);
		}
	}

	/// <summary>
	/// Resolves the TPA list and the resource directories
	/// </summary>
	sealed class DepsResolver {
		const int AppFxLevel = 0;

		enum ProbeKind {
			App,
			Framework,
			Lookup,
		}

		sealed class ProbeConfig {
			public ProbeKind Kind;
			public string Dir = string.Empty;
			public int FxLevel;
			public DepsJson? DepsJson;
		}

		sealed class ResolvedAsset {
			public string Path = string.Empty;
			public DepsVersion AssemblyVersion = DepsVersion.Empty;
			public DepsVersion FileVersion = DepsVersion.Empty;
		}

		readonly DotNetAppContext ctx;
		readonly string? appDir;
		readonly List<DepsJson> allDeps;
		readonly List<ProbeConfig> probes = [];
		readonly bool needsFileExistenceChecks;
		// .NET 10 and older: X.ni.dll is X and it's used instead of X.dll
		readonly bool useNativeImageNames;
		// The simple names of the native images in the TPA map
		readonly HashSet<string> nativeImageNames = new(BinderNameComparer.Instance);

		public DepsResolver(DotNetAppContext ctx, string? appDir, List<DepsJson> allDeps, List<string> additionalProbePaths, bool useNativeImageNames = false) {
			this.ctx = ctx;
			this.appDir = appDir;
			this.useNativeImageNames = useNativeImageNames;
			this.allDeps = allDeps;

			// The host's setup_probe_config(). The servicing directory (Windows, .NET Core 1.x/2.x) and the shared
			// store (dotnet store) aren't supported.
			probes.Add(new ProbeConfig { Kind = ProbeKind.App });
			for (int i = 0; i < ctx.Frameworks.Count; i++) {
				var dir = ctx.Frameworks[i].Directory;
				if (Directory.Exists(dir))
					probes.Add(new ProbeConfig { Kind = ProbeKind.Framework, Dir = dir, FxLevel = i + 1, DepsJson = allDeps[i + 1] });
			}
			// Full paths of existing directories
			foreach (var dir in additionalProbePaths) {
				probes.Add(new ProbeConfig { Kind = ProbeKind.Lookup, Dir = dir });
				fileCache.AddRoot(dir);
			}
			needsFileExistenceChecks = additionalProbePaths.Count != 0;
			if (appDir is not null)
				fileCache.AddRoot(appDir);
			foreach (var fx in ctx.Frameworks)
				fileCache.AddRoot(fx.Directory);
		}

		readonly FileExistenceCache fileCache = new();

		// Without probe paths, the host doesn't check if a file exists. dnlib: a path in another host's /net/<host>/
		// (eg. "../../../net/host/x.dll" in a deps.json file) isn't used, it would mount a network share when it's loaded.
		bool Exists(string? path) => path is not null && (needsFileExistenceChecks ? fileCache.FileExists(path) : !fileCache.IsOtherAutomountPath(path));

		// The host's probe_deps_entry()
		string? ProbeDepsEntry(DepsEntry entry, string? depsDir, int fxLevel) {
			foreach (var config in probes) {
				switch (config.Kind) {
				case ProbeKind.App:
					if (fxLevel != AppFxLevel || depsDir is null)
						continue;
					var path = entry.IsRidSpecific && entry.Asset.LocalPath.Length == 0 ? entry.ToPackagePath(depsDir) : entry.ToDirPath(depsDir);
					if (Exists(path))
						return path;
					break;

				case ProbeKind.Framework:
					if (fxLevel > config.FxLevel)
						continue;
					if (config.DepsJson!.HasPackage(entry.LibraryName, entry.LibraryVersion)) {
						var fxPath = entry.ToDirPath(config.Dir);
						if (Exists(fxPath))
							return fxPath;
					}
					break;

				case ProbeKind.Lookup:
					var lookupPath = entry.ToLibraryPackagePath(config.Dir);
					if (lookupPath is not null && fileCache.FileExists(lookupPath))
						return lookupPath;
					break;
				}
			}
			return null;
		}

		static bool IsPlaceholder(DepsEntry entry) =>
			entry.Asset.RelativePath.EndsWith(System.IO.Path.DirectorySeparatorChar + "_._", StringComparison.OrdinalIgnoreCase);

		public void ResolveTpaList() {
			// The host's map is case sensitive, but the TPA list it makes is in hash map order and the runtime's
			// TPA map is case insensitive: two names that only differ in case are the same assembly and the
			// runtime's pick is arbitrary. dnlib's map is case insensitive (a newer version wins, deterministic).
			var items = new Dictionary<string, ResolvedAsset>(StringComparer.OrdinalIgnoreCase);
			var order = new List<string>();

			void ProcessEntry(string? depsDir, DepsEntry entry, int fxLevel) {
				if (IsPlaceholder(entry))
					return;
				var name = entry.Asset.Name;
				if (!items.TryGetValue(name, out var existing)) {
					var path = ProbeDepsEntry(entry, depsDir, fxLevel);
					// Not found: the host fails (it's a missing assembly). dnlib continues without it.
					if (path is null)
						return;
					items.Add(name, new ResolvedAsset { Path = path, AssemblyVersion = entry.Asset.AssemblyVersion, FileVersion = entry.Asset.FileVersion });
					order.Add(name);
					return;
				}
				// The host fails if the extension differs from the previous entry's
				if (!StringComparer.Ordinal.Equals(DepsJson.GetFileName(entry.Asset.RelativePath), DepsJson.GetFileName(existing.Path)))
					return;
				if (IsSameOrNewer(entry.Asset.AssemblyVersion, entry.Asset.FileVersion, existing)) {
					var path = ProbeDepsEntry(entry, depsDir, fxLevel);
					if (path is not null && !StringComparer.Ordinal.Equals(path, existing.Path)) {
						existing.Path = path;
						existing.AssemblyVersion = entry.Asset.AssemblyVersion;
						existing.FileVersion = entry.Asset.FileVersion;
					}
				}
			}

			var appDeps = allDeps[0];
			foreach (var entry in appDeps.GetEntries(DepsAssetType.Runtime))
				ProcessEntry(appDir, entry, AppFxLevel);
			// No deps.json: all assemblies in the app directory. dnlib: also if the frameworks are guessed (a library
			// without a runtimeconfig.json, eg. an SDK-built library has a deps.json): its deps.json's assemblies first.
			if ((!appDeps.Exists || ctx.IsGuessed) && appDir is not null)
				AddDirAssemblies(appDir, items, order, useNativeImageNames);

			for (int i = 0; i < ctx.Frameworks.Count; i++) {
				// A reference pack has no deps.json
				if (ctx.Frameworks[i].IsReferencePack) {
					AddReferencePackAssemblies(ctx.Frameworks[i].Directory, items, order);
					continue;
				}
				foreach (var entry in allDeps[i + 1].GetEntries(DepsAssetType.Runtime))
					ProcessEntry(ctx.Frameworks[i].Directory, entry, i + 1);
			}

			foreach (var name in order) {
				var path = items[name].Path;
				ctx.TpaPaths.Add(path);
				AddTpaName(path);
			}
		}

		// A newer (or the same) version replaces an assembly (an assembly in the app directory has no version)
		static bool IsSameOrNewer(DepsVersion assemblyVersion, DepsVersion fileVersion, ResolvedAsset existing) {
			int c = assemblyVersion.CompareTo(existing.AssemblyVersion);
			return c > 0 || (c == 0 && fileVersion.CompareTo(existing.FileVersion) >= 0);
		}

		// A reference pack's assemblies (the *.dll files in its ref/<tfm>/ directory) with the versions in the pack's
		// data/FrameworkList.xml, merged like a framework's deps.json entries: eg. an older copy in the library's
		// directory is replaced
		static void AddReferencePackAssemblies(string refDir, Dictionary<string, ResolvedAsset> items, List<string> order) {
			string[] files;
			try {
				files = Directory.GetFiles(refDir, "*.dll");
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) {
				return;
			}
			Array.Sort(files, StringComparer.Ordinal);
			var versions = ReadFrameworkList(GetDirectory(GetDirectory(refDir)));
			foreach (var file in files) {
				var fileName = Path.GetFileName(file);
				// The pattern also matches "x.dllx" on Windows
				if (fileName.Length <= 4 || !fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
					continue;
				var name = fileName.Substring(0, fileName.Length - 4);
				var assemblyVersion = DepsVersion.Empty;
				var fileVersion = DepsVersion.Empty;
				if (versions.TryGetValue(fileName, out var listed)) {
					assemblyVersion = listed.Key;
					fileVersion = listed.Value;
				}
				if (!items.TryGetValue(name, out var existing)) {
					items.Add(name, new ResolvedAsset { Path = file, AssemblyVersion = assemblyVersion, FileVersion = fileVersion });
					order.Add(name);
				}
				else if (StringComparer.Ordinal.Equals(fileName, DepsJson.GetFileName(existing.Path)) && IsSameOrNewer(assemblyVersion, fileVersion, existing)) {
					existing.Path = file;
					existing.AssemblyVersion = assemblyVersion;
					existing.FileVersion = fileVersion;
				}
			}
		}

		// The assembly and file versions of the managed files in a reference pack's data/FrameworkList.xml, by file name
		static Dictionary<string, KeyValuePair<DepsVersion, DepsVersion>> ReadFrameworkList(string? packVersionDir) {
			var result = new Dictionary<string, KeyValuePair<DepsVersion, DepsVersion>>(StringComparer.OrdinalIgnoreCase);
			if (packVersionDir is null)
				return result;
			var path = Path.Combine(Path.Combine(packVersionDir, "data"), "FrameworkList.xml");
			if (!RegularFile.HasData(path))
				return result;
			try {
				// The default settings don't allow a DTD
				using var reader = XmlReader.Create(path, new XmlReaderSettings { IgnoreComments = true, IgnoreWhitespace = true });
				while (reader.Read()) {
					if (reader.NodeType != XmlNodeType.Element || reader.Name != "File" || reader.GetAttribute("Type") != "Managed")
						continue;
					var filePath = reader.GetAttribute("Path");
					if (String2.IsNullOrEmpty(filePath))
						continue;
					var fileName = filePath.Substring(filePath.LastIndexOfAny(['/', '\\']) + 1);
					result[fileName] = new KeyValuePair<DepsVersion, DepsVersion>(DepsVersion.Parse(reader.GetAttribute("AssemblyVersion")), DepsVersion.Parse(reader.GetAttribute("FileVersion")));
				}
			}
			catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) {
			}
			return result;
		}

		// The runtime's TPA map: the file name without .dll or .exe (eg. a localPath or a .ni.dll asset
		// isn't the asset's name), case insensitive, the first one wins. The runtime fails with another
		// extension, dnlib ignores the file. .NET 10 and older: the name of X.ni.dll and X.ni.exe is X,
		// the first native image wins over any X.dll.
		void AddTpaName(string path) {
			var fileName = DepsJson.GetFileName(path);
			if (useNativeImageNames && fileName.Length > 7 &&
				(fileName.EndsWith(".ni.dll", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".ni.exe", StringComparison.OrdinalIgnoreCase))) {
				var niName = fileName.Substring(0, fileName.Length - 7);
				if (nativeImageNames.Add(niName))
					ctx.Tpa[niName] = path;
				return;
			}
			if (fileName.Length <= 4 || !(fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
				return;
			var name = fileName.Substring(0, fileName.Length - 4);
			if (!ctx.Tpa.ContainsKey(name))
				ctx.Tpa.Add(name, path);
		}

		static readonly string[] dirAssemblyExtensions = [".dll", ".exe"];
		static readonly string[] dirAssemblyExtensionsWithNativeImages = [".ni.dll", ".dll", ".ni.exe", ".exe"];

		// The host's get_dir_assemblies(): *.dll, then *.exe (.NET 10 and older: *.ni.dll, *.dll, *.ni.exe, *.exe)
		static void AddDirAssemblies(string dir, Dictionary<string, ResolvedAsset> items, List<string> order, bool useNativeImageNames) {
			string[] files;
			try {
				files = Directory.GetFiles(dir);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) {
				return;
			}
			Array.Sort(files, StringComparer.Ordinal);
			foreach (var ext in useNativeImageNames ? dirAssemblyExtensionsWithNativeImages : dirAssemblyExtensions) {
				foreach (var file in files) {
					var fileName = Path.GetFileName(file);
					if (fileName.Length <= ext.Length || !fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
						continue;
					var name = fileName.Substring(0, fileName.Length - ext.Length);
					if (items.ContainsKey(name))
						continue;
					items.Add(name, new ResolvedAsset { Path = file });
					order.Add(name);
				}
			}
		}

		static readonly string[] coreClrNames = ["libcoreclr.so", "coreclr.dll", "libcoreclr.dylib"];

		static bool IsCoreClr(string path) {
			foreach (var name in coreClrNames) {
				if (path.EndsWith(System.IO.Path.DirectorySeparatorChar + name, StringComparison.OrdinalIgnoreCase))
					return true;
			}
			return false;
		}

		// The host adds System.Private.CoreLib.dll in the directory of coreclr (the first coreclr in the native
		// assets, or in the app directory if there's no deps.json) to the TPA list
		public void AddCoreLib() {
			const string coreLibName = "System.Private.CoreLib";
			string? coreClrPath = null;
			var appDeps = allDeps[0];
			foreach (var entry in appDeps.GetEntries(DepsAssetType.Native)) {
				if (IsPlaceholder(entry))
					continue;
				var path = ProbeDepsEntry(entry, appDir, AppFxLevel);
				if (path is not null && IsCoreClr(path)) {
					coreClrPath = path;
					break;
				}
			}
			if (coreClrPath is null && !appDeps.Exists && appDir is not null) {
				foreach (var name in coreClrNames) {
					var path = Path.Combine(appDir, name);
					if (File2.Exists(path)) {
						coreClrPath = path;
						break;
					}
				}
			}
			for (int i = 0; coreClrPath is null && i < ctx.Frameworks.Count; i++) {
				foreach (var entry in allDeps[i + 1].GetEntries(DepsAssetType.Native)) {
					if (IsPlaceholder(entry))
						continue;
					var path = ProbeDepsEntry(entry, ctx.Frameworks[i].Directory, i + 1);
					if (path is not null && IsCoreClr(path)) {
						coreClrPath = path;
						break;
					}
				}
			}
			// The root framework's directory (eg. its deps.json is missing the native assets)
			string? dir = coreClrPath is not null ? GetDirectory(coreClrPath) :
				ctx.Frameworks.Count != 0 ? ctx.Frameworks[ctx.Frameworks.Count - 1].Directory :
				ctx.IsSelfContained ? appDir : null;
			if (dir is null)
				return;
			var coreLibPath = Path.Combine(dir, coreLibName + ".dll");
			if (coreClrPath is null && !File2.Exists(coreLibPath))
				return;
			if (!ctx.Tpa.ContainsKey(coreLibName)) {
				ctx.TpaPaths.Add(coreLibPath);
				AddTpaName(coreLibPath);
			}
		}

		// The host's resolve_probe_dirs() for resources: the directories that have the culture directories
		public void ResolveResourceRoots() {
			var unique = new HashSet<string>(StringComparer.Ordinal);
			void Add(string? dir) {
				if (!String2.IsNullOrEmpty(dir) && unique.Add(dir))
					ctx.ResourceRoots.Add(dir);
			}
			void AddEntry(DepsEntry entry, string? depsDir, int fxLevel) {
				if (IsPlaceholder(entry))
					return;
				var path = ProbeDepsEntry(entry, depsDir, fxLevel);
				if (path is null)
					return;
				Add(GetDirectory(GetDirectory(path)));
			}

			var appDeps = allDeps[0];
			foreach (var entry in appDeps.GetEntries(DepsAssetType.Resources))
				AddEntry(entry, appDir, AppFxLevel);
			if (!appDeps.Exists || ctx.IsGuessed)
				Add(appDir);
			for (int i = 0; i < ctx.Frameworks.Count; i++) {
				foreach (var entry in allDeps[i + 1].GetEntries(DepsAssetType.Resources))
					AddEntry(entry, ctx.Frameworks[i].Directory, i + 1);
			}
		}

		static string? GetDirectory(string? path) {
			if (String2.IsNullOrEmpty(path))
				return null;
			try {
				return Path.GetDirectoryName(path);
			}
			catch (ArgumentException) {
				return null;
			}
			catch (PathTooLongException) {
				// .NET Framework
				return null;
			}
		}
	}

	/// <summary>
	/// The runtime binder's case insensitive name comparison (the TPA map, SString::_wcsicmp()): each UTF-16 char's
	/// invariant uppercase. Unlike <see cref="StringComparer.OrdinalIgnoreCase"/>, U+0131 (dotless i) is I and U+017F
	/// (long s) is S.
	/// </summary>
	sealed class BinderNameComparer : IEqualityComparer<string> {
		public static readonly BinderNameComparer Instance = new();

		static char ToUpper(char c) {
			if (c < 0x80)
				return c is >= 'a' and <= 'z' ? (char)(c - 0x20) : c;
			if (c == '\u0131')
				return 'I';
			if (c == '\u017F')
				return 'S';
			return char.ToUpperInvariant(c);
		}

		public bool Equals(string? x, string? y) {
			if (ReferenceEquals(x, y))
				return true;
			if (x is null || y is null || x.Length != y.Length)
				return false;
			for (int i = 0; i < x.Length; i++) {
				if (x[i] != y[i] && ToUpper(x[i]) != ToUpper(y[i]))
					return false;
			}
			return true;
		}

		// xxHash32 steps: h * 31 + c made it easy to create many names with the same hash (eg. "AA" and "B\"",
		// and every name made of these two parts)
		public int GetHashCode(string obj) {
			uint h = unchecked(HashCodeCombiner.Prime5 + (uint)obj.Length);
			foreach (var c in obj)
				h = unchecked(HashCodeCombiner.RotateLeft(h + ToUpper(c) * HashCodeCombiner.Prime3, 17) * HashCodeCombiner.Prime4);
			return HashCodeCombiner.Finish(h);
		}
	}
}
