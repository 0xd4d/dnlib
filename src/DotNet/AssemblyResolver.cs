// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using dnlib.DotNet.MD;
using dnlib.IO;
using dnlib.PE;
using dnlib.Threading;

namespace dnlib.DotNet {
	/// <summary>
	/// Resolves assemblies
	/// </summary>
	public class AssemblyResolver : ICachingAssemblyResolver {
		// DLL files are searched before EXE files
		static readonly string[] assemblyExtensions = [".dll", ".exe"];
		static readonly string[] winMDAssemblyExtensions = [".winmd"];

		static readonly List<GacInfo> gacInfos;
		static readonly string[]? extraMonoPaths;
		// The directories in the MONO_PATH environment variable
		static readonly string[] monoPathDirs = [];
		static readonly string[] monoVerDirs = [
			// The "-api" dirs are reference assembly dirs.
			"4.5", @"4.5\Facades", "4.5-api", @"4.5-api\Facades", "4.0", "4.0-api",
			"3.5", "3.5-api", "3.0", "3.0-api", "2.0", "2.0-api",
			"1.1", "1.0",
		];
		// The module has its search paths (ModuleDef.CachedSearchPaths), so this resolver doesn't keep it alive. They're only
		// valid if they have this token.
		object searchPathsToken = new();
		// The search paths if there's no module
		List<string>? noModuleSearchPaths;
		// An assembly that wasn't found is a null value: it's not searched for again (see RemoveFailedResolves())
		readonly Dictionary<string, AssemblyDef?> cachedAssemblies = new(StringComparer.OrdinalIgnoreCase);
		// Simple name -> keys of the null values in cachedAssemblies
		readonly Dictionary<string, List<string>> failedResolves = new(StringComparer.OrdinalIgnoreCase);
		// true if a property that decides where an assembly is found was changed
		volatile bool isSearchChanged;
		readonly ResolverSearchPaths preSearchPaths = [];
		readonly ResolverSearchPaths postSearchPaths = [];

		// Replaced (never changed) when the application is changed: it's read without the lock
		volatile Application? application;
		readonly NonRecursiveLock theLock = NonRecursiveLock.Create();

		sealed class GacInfo {
			public readonly int Version;
			public readonly string Path;
			public readonly string Prefix;
			// The directories in the order a 32-bit and a 64-bit process use them
			readonly string[] subDirs32;
			readonly string[] subDirs64;

			public GacInfo(int version, string prefix, string path, string[] subDirs) {
				Version = version;
				Prefix = prefix;
				Path = path;
				subDirs32 = GetGacSubDirs(subDirs, is64Bit: false);
				subDirs64 = GetGacSubDirs(subDirs, is64Bit: true);
			}

			public string[] GetSubDirs(bool is64Bit) => is64Bit ? subDirs64 : subDirs32;
		}

		// The settings of the application (see SetApplication()). The config file is read when it's first needed.
		sealed class Application {
			// Full paths
			public readonly string? BaseDirectory;
			public readonly string? ConfigurationFile;
			// The CLR that runs the application (eg. v4.0.30319) or null if it's not known
			public readonly string? RuntimeVersion;
			// 4, 2 or 0 if it's not known, see AssemblyResolver.GetClrVersion()
			public readonly int ClrVersion;
			readonly string? effectiveBaseDirectory;
			volatile AppConfigFile? config;
			volatile SearchPathList? searchPaths;

			public Application(string? baseDirectory, string? configurationFile, string? runtimeVersion) {
				BaseDirectory = baseDirectory;
				ConfigurationFile = configurationFile;
				RuntimeVersion = runtimeVersion;
				ClrVersion = GetClrVersion(runtimeVersion);
				effectiveBaseDirectory = baseDirectory;
				if (effectiveBaseDirectory is null && configurationFile is not null) {
					try {
						effectiveBaseDirectory = Path.GetDirectoryName(configurationFile);
					}
					catch (ArgumentException) {
					}
				}
			}

			// Two threads can read the file at the same time, both get the same settings
			public AppConfigFile Config => config ??= ConfigurationFile is null ? AppConfigFile.Empty :
				AppConfigFile.Load(ConfigurationFile, RuntimeVersion ?? MDHeaderRuntimeVersion.MS_CLR_40);

			// The application's directory, or the directory of its config file if only that is known
			public string? GetBaseDirectory() => effectiveBaseDirectory;

			// The application's directory and its private paths. It's created once: a config file can have
			// thousands of private paths and every module's references are searched for in them.
			public SearchPathList SearchPaths {
				get {
					if (searchPaths is { } list)
						return list;
					var paths = new List<string>();
					var seen = new HashSet<string>(StringComparer.Ordinal);
					if (effectiveBaseDirectory is string baseDir) {
						paths.Add(baseDir);
						seen.Add(baseDir);
						AddPrivatePaths(paths, seen, baseDir, baseDir, Config);
					}
					return searchPaths = new SearchPathList([.. paths], seen);
				}
			}
		}

		sealed class SearchPathList {
			public readonly string[] Paths;
			readonly HashSet<string> set;

			public SearchPathList(string[] paths, HashSet<string> set) {
				Paths = paths;
				this.set = set;
			}

			public bool Contains(string path) => set.Contains(path);
		}

		/// <summary>
		/// Sorts the directories of a GAC like the CLR uses them: the directory of the process' architecture
		/// (<c>GAC_64</c> or <c>GAC_32</c>), then <c>GAC_MSIL</c>. The directory of the other architecture (the CLR
		/// never uses it) and all other directories are last, in their old order.
		/// </summary>
		internal static string[] GetGacSubDirs(string[] subDirs, bool is64Bit) {
			var result = new List<string>(subDirs.Length);
			foreach (var wanted in new[] { is64Bit ? "GAC_64" : "GAC_32", "GAC_MSIL" }) {
				foreach (var subDir in subDirs) {
					if (subDir == wanted)
						result.Add(subDir);
				}
			}
			foreach (var subDir in subDirs) {
				if (!result.Contains(subDir))
					result.Add(subDir);
			}
			return [.. result];
		}

		/// <summary>
		/// <c>true</c> if a process that is started from this module is a 64-bit process on a 64-bit OS: its files
		/// are compiled for a 64-bit CPU or for any CPU (and 32-bit isn't preferred)
		/// </summary>
		internal static bool IsStartedAs64BitProcess(ModuleDef module) {
			var machine = module.Machine;
			if (machine.Is64Bit())
				return true;
			if (!machine.IsI386())
				return false;
			return module.IsILOnly && !module.Is32BitRequired;
		}

		static AssemblyResolver() {
			gacInfos = [];

			if (Type.GetType("Mono.Runtime") is not null) {
				var dirs = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
				var extraMonoPathsList = new List<string>();
				foreach (var prefix in FindMonoPrefixes()) {
					var dir = Path.Combine(Path.Combine(Path.Combine(prefix, "lib"), "mono"), "gac");
					if (dirs.ContainsKey(dir))
						continue;
					dirs[dir] = true;

					if (Directory.Exists(dir)) {
						gacInfos.Add(new GacInfo(-1, "", Path.GetDirectoryName(dir)!, [
							Path.GetFileName(dir)
						]));
					}

					dir = Path.GetDirectoryName(dir)!;
					foreach (var verDir in monoVerDirs) {
						var dir2 = dir;
						foreach (var d in verDir.Split('\\'))
							dir2 = Path.Combine(dir2, d);
						if (Directory.Exists(dir2))
							extraMonoPathsList.Add(dir2);
					}
				}

				var paths = Environment.GetEnvironmentVariable("MONO_PATH");
				if (paths is not null) {
					var monoPathDirsList = new List<string>();
					foreach (var tmp in paths.Split(Path.PathSeparator)) {
						var path = tmp.Trim();
						if (path.Length != 0 && Directory.Exists(path))
							monoPathDirsList.Add(path);
					}
					monoPathDirs = [.. monoPathDirsList];
				}
				extraMonoPaths = [.. extraMonoPathsList];
			}
			else {
				var windir = Environment.GetEnvironmentVariable("WINDIR");
				if (!String2.IsNullOrEmpty(windir)) {
					string path;

					// .NET Framework 1.x and 2.x
					path = Path.Combine(windir, "assembly");
					if (Directory.Exists(path)) {
						gacInfos.Add(new GacInfo(2, "", path, [
							"GAC_32", "GAC_64", "GAC_MSIL", "GAC"
						]));
					}

					// .NET Framework 4.x
					path = Path.Combine(Path.Combine(windir, "Microsoft.NET"), "assembly");
					if (Directory.Exists(path)) {
						gacInfos.Add(new GacInfo(4, "v4.0_", path, [
							"GAC_32", "GAC_64", "GAC_MSIL"
						]));
					}
				}
			}
		}

		[UnconditionalSuppressMessage("SingleFile", "IL3002", Justification = "Only called when running on Mono, which has no single-file apps")]
		static string? GetCurrentMonoPrefix() => GetMonoPrefix(typeof(object).Module.FullyQualifiedName);

		/// <summary>
		/// Returns the Mono prefix (the directory with <c>lib/mono</c>) or <c>null</c> if the corlib isn't at
		/// <c>prefix/lib/mono/version/mscorlib.dll</c>, eg. it's less than 4 directories deep or it's a bundled
		/// app and the module has no file name (it's eg. <c>&lt;Unknown&gt;</c>). This runs in the static
		/// constructor, it must not throw.
		/// </summary>
		internal static string? GetMonoPrefix(string? corLibFilename) {
			string? path = corLibFilename;
			try {
				for (int i = 0; i < 4 && !String2.IsNullOrEmpty(path); i++)
					path = Path.GetDirectoryName(path);
			}
			catch (ArgumentException) {
				// Invalid path chars (eg. '<' on Windows) or an invalid path
				return null;
			}
			return String2.IsNullOrEmpty(path) ? null : path;
		}

		static IEnumerable<string> FindMonoPrefixes() {
			var currentPrefix = GetCurrentMonoPrefix();
			if (currentPrefix is not null)
				yield return currentPrefix;

			var prefixes = Environment.GetEnvironmentVariable("MONO_GAC_PREFIX");
			if (!String2.IsNullOrEmpty(prefixes)) {
				foreach (var tmp in prefixes.Split(Path.PathSeparator)) {
					var prefix = tmp.Trim();
					if (prefix.Length != 0)
						yield return prefix;
				}
			}
		}

		/// <summary>
		/// Gets/sets the default <see cref="ModuleContext"/>
		/// </summary>
		public ModuleContext? DefaultModuleContext { get; set; }

		/// <summary>
		/// <c>true</c> if <see cref="Resolve"/> should find an assembly that matches exactly.
		/// <c>false</c> if it first tries to match exactly, and if that fails, it picks an
		/// assembly that is closest to the requested assembly.
		/// </summary>
		/// <remarks>A version number of the requested assembly that is 65535 (or that is missing in its
		/// <see cref="Version"/>) has no value: like in the CLR, an assembly with any number there, and with
		/// any numbers after it, matches exactly. Eg. a reference with version 1.2.65535.65535 matches
		/// assemblies with version 1.2.0.0 and 1.2.3.4, and 65535.65535.65535.65535 matches every version.
		/// <br/>
		/// <br/>
		/// A reference without a public key (token) is a reference to an assembly without a strong name. Like in the
		/// CLR, its version isn't checked: every version of that assembly matches exactly, and the first one that's
		/// found is used.
		/// <br/>
		/// <br/>
		/// A reference without a version and with a public key token doesn't exist in metadata, but a type name in a
		/// string or in a custom attribute can have a partial name (eg. <c>Ns.Type, Lib</c>). If the directories have more
		/// than one version of that assembly, the one with the highest version can be found, the CLR uses the first file.
		/// <br/>
		/// <br/>
		/// It's not always the assembly that the CLR loads if this is <c>true</c>: framework redirects are ignored
		/// (<see cref="EnableFrameworkRedirect"/>), so a reference to another version of a .NET Framework assembly that
		/// the CLR redirects isn't found.</remarks>
		public bool FindExactMatch {
			get => findExactMatch;
			set {
				if (findExactMatch == value)
					return;
				findExactMatch = value;
				isSearchChanged = true;
			}
		}
		volatile bool findExactMatch;

		/// <summary>
		/// <c>true</c> if resolved .NET framework assemblies can be redirected to the source
		/// module's framework assembly version. Eg. if a resolved .NET Framework 3.5 assembly can be
		/// redirected to a .NET Framework 4.0 assembly if the source module is a .NET Framework 4.0 assembly. This is
		/// ignored if <see cref="FindExactMatch"/> is <c>true</c>. An assembly reference in a .NET (Core) module
		/// (see <see cref="TargetRuntimeDetector"/>) is never redirected, .NET has no framework redirects.
		/// <br/>
		/// <br/>
		/// If the application is known (<see cref="SetApplication(string)"/>) and it's a CLR 4.0 application, the references
		/// of all its assemblies are redirected to the .NET Framework 4.x assemblies, also the ones of an assembly that was
		/// built for .NET Framework 1.x-3.5: a process has one CLR.
		/// <br/>
		/// <br/>
		/// Like in the CLR, a reference to a newer major or minor version than the one of .NET Framework 4.8.1 (3.5 if it's
		/// CLR 2.0) isn't redirected, eg. <c>Microsoft.Build.Framework</c> 15.1.0.0.
		/// </summary>
		public bool EnableFrameworkRedirect { get; set; }

		/// <summary>
		/// The .NET Framework version whose reference assembly versions are used when an assembly reference in a CLR 4.0
		/// module is redirected: set it if the search paths have the reference assemblies of that version. It's ignored
		/// if it's older than <see cref="DotNet.FrameworkRedirectVersion.Net40"/>.
		/// If it's <c>null</c> (default), the .NET Framework 4.0/4.5 versions are used unless
		/// <see cref="UseTargetFrameworkForFrameworkRedirect"/> is <c>true</c>.
		/// Only used if <see cref="EnableFrameworkRedirect"/> is <c>true</c>.
		/// <br/>
		/// <br/>
		/// Don't set it to use the assemblies of an installed .NET Framework (the GAC): their versions are the default ones,
		/// 4.0.0.0, in all 4.x versions, also if the reference assembly has another version (eg. <c>System.Net.Http</c>
		/// is 4.2.0.0 in the .NET Framework 4.8 reference assemblies). An application's own file with that name could then be
		/// found instead of the GAC's.
		/// </summary>
		public FrameworkRedirectVersion? FrameworkRedirectVersion { get; set; }

		/// <summary>
		/// <c>true</c> to use the .NET Framework version in the source module's
		/// <c>System.Runtime.Versioning.TargetFrameworkAttribute</c> when an assembly reference in a CLR 4.0
		/// .NET Framework module is redirected (see <see cref="FrameworkRedirect.TryGetFrameworkRedirectVersion"/>).
		/// The versions are the ones of the reference assemblies, not of an installed .NET Framework (see
		/// <see cref="FrameworkRedirectVersion"/>).
		/// It's ignored if <see cref="FrameworkRedirectVersion"/> isn't <c>null</c>. Default value is <c>false</c>.
		/// Only used if <see cref="EnableFrameworkRedirect"/> is <c>true</c>.
		/// </summary>
		public bool UseTargetFrameworkForFrameworkRedirect { get; set; }

		/// <summary>
		/// If <c>true</c>, all modules in newly resolved assemblies will have their
		/// <see cref="ModuleDef.EnableTypeDefFindCache"/> property set to <c>true</c>. This is
		/// enabled by default since these modules shouldn't be modified by the user.
		/// </summary>
		public bool EnableTypeDefCache { get; set; } = true;

		/// <summary>
		/// true to search the Global Assembly Cache. Default value is true.
		/// </summary>
		public bool UseGAC {
			get => useGAC;
			set {
				if (useGAC == value)
					return;
				useGAC = value;
				isSearchChanged = true;
			}
		}
		volatile bool useGAC = true;

		/// <summary>
		/// <c>true</c> (default) to also search for Webcil files (<c>.wasm</c>, eg. the assemblies of a published Blazor
		/// WebAssembly app) if the module that needs the assembly is a Webcil file (<see cref="PE.PEImage.IsWebcil"/>). They're
		/// searched in the same directories: in <see cref="PreSearchPaths"/> before the <c>.dll</c> and <c>.exe</c> files there, then
		/// in the module's and the application's directories before the GAC and the <c>.dll</c> and <c>.exe</c> files there, then in
		/// <see cref="PostSearchPaths"/> in the same way. The file name can have the .NET SDK's fingerprint, eg.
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
		internal readonly WebcilFiles webcilFiles = new();

		// The source module is a Webcil file: more files are searched than for another module
		bool IsWebcilSearch([NotNullWhen(true)] ModuleDef? sourceModule) => SearchWebcilFiles && WebcilFiles.IsWebcil(sourceModule);

		/// <summary>
		/// The directory of the .NET Framework application whose assemblies are resolved (its <c>.exe</c> file's
		/// directory), or <c>null</c> (default) if it's not known. See also <see cref="SetApplication(string)"/>.
		/// <br/>
		/// <br/>
		/// If it's set, every assembly reference is searched for like the CLR does it in a process of that
		/// application: in this directory (and in a directory with the assembly's name), then in the private paths of
		/// <see cref="ConfigurationFile"/>. The directory of the module that has the reference is searched last (the
		/// CLR only does that if the module was loaded from another directory, eg. a plugin), and that module's own
		/// <c>.config</c> file isn't read.
		/// <br/>
		/// <br/>
		/// If it's <c>null</c> and <see cref="ConfigurationFile"/> isn't, it's the directory of that file. If both
		/// are <c>null</c>, only the directory of the module that has the reference is searched, and the private
		/// paths of that module's <c>.config</c> file (eg. <c>lib.dll.config</c>).
		/// <br/>
		/// <br/>
		/// Set it before any assembly is resolved: assemblies that are already resolved stay in the cache.
		/// </summary>
		public string? ApplicationBase {
			get => application?.BaseDirectory;
			set => SetApplicationCore(value, application?.ConfigurationFile, application?.RuntimeVersion);
		}

		/// <summary>
		/// The configuration file of the .NET Framework application whose assemblies are resolved (eg.
		/// <c>app.exe.config</c>), or <c>null</c> (default) if there's none. A file that doesn't exist or that can't
		/// be read is ignored. See also <see cref="SetApplication(string)"/>.
		/// <br/>
		/// <br/>
		/// These settings of <c>&lt;configuration&gt;&lt;runtime&gt;&lt;assemblyBinding xmlns="urn:schemas-microsoft-com:asm.v1"&gt;</c>
		/// are used for every assembly reference, like .NET Framework 4.8 does it (elements that it ignores are
		/// ignored, eg. one without the XML namespace, a version without four numbers, or a
		/// <c>&lt;dependentAssembly&gt;</c> with a <c>processorArchitecture</c> that isn't the process' CPU, see
		/// <see cref="Is64BitProcess"/>):
		/// <br/>
		/// - <c>&lt;probing privatePath&gt;</c>: more directories of the application (see <see cref="ApplicationBase"/>).
		/// Only the first one with a path is used.
		/// <br/>
		/// - <c>&lt;bindingRedirect&gt;</c>: a reference to a strong named assembly gets the new version. It's done
		/// before a framework redirect (<see cref="EnableFrameworkRedirect"/>) and also if <see cref="FindExactMatch"/>
		/// is <c>true</c> (the new version must then match exactly).
		/// <br/>
		/// - <c>&lt;codeBase&gt;</c>: the file of an assembly. It's used after the GAC and before the application's
		/// directories. The <c>href</c> must be a path or a <c>file:</c> URL of a local file (nothing is downloaded
		/// and no file of another computer is opened). The file of an assembly without a strong name must be in the
		/// application's directory or in a subdirectory of it. Like in the CLR, the application's directories aren't
		/// searched if the file doesn't exist or isn't that assembly (but a file with another version can still be
		/// found there if <see cref="FindExactMatch"/> is <c>false</c>).
		/// <br/>
		/// <br/>
		/// An <c>&lt;assemblyBinding appliesTo="..."&gt;</c> is only used if it's the version of the CLR that runs the
		/// application: the version in the application's file if <see cref="SetApplication(string)"/> was called (eg.
		/// <c>v2.0.50727</c>), else <c>v4.0.30319</c>. <c>&lt;startup&gt;&lt;supportedRuntime&gt;</c> isn't used: an
		/// application that was compiled for CLR 2.0 but runs on CLR 4.0 because of it is resolved like it runs on CLR 2.0.
		/// <br/>
		/// <br/>
		/// Publisher policy assemblies, <c>machine.config</c>, <c>&lt;linkedConfiguration&gt;</c> (another file with
		/// settings) and <c>&lt;qualifyAssembly&gt;</c> (the full name of a partial name) aren't supported.
		/// A file that is bigger than 1 MiB isn't read. A relative path is made a full path when it's set, and a path that
		/// isn't valid is <c>null</c>.
		/// Set it before any assembly is resolved: assemblies that are already resolved stay in the cache.
		/// </summary>
		public string? ConfigurationFile {
			get => application?.ConfigurationFile;
			set => SetApplicationCore(application?.BaseDirectory, value, application?.RuntimeVersion);
		}

		/// <summary>
		/// <c>true</c> if the application runs as a 64-bit process, <c>false</c> if it runs as a 32-bit process:
		/// the GAC has directories for both (<c>GAC_64</c>, <c>GAC_32</c>) and the CLR only uses the one of the process
		/// (and <c>GAC_MSIL</c>), eg. <c>mscorlib.dll</c> and <c>System.Data.dll</c> are in both of them. The directory
		/// of the other architecture is searched last. <see cref="SetApplication(string)"/> sets it.
		/// <br/>
		/// <br/>
		/// If it's <c>null</c> (default), the module that has the reference decides: it's 32-bit if the module is
		/// compiled for a 32-bit CPU (or it's a module for any CPU that prefers or requires 32-bit), else it's
		/// 64-bit (also if there's no module).
		/// <br/>
		/// <br/>
		/// It also decides which <c>&lt;dependentAssembly&gt;</c> elements of <see cref="ConfigurationFile"/> with a
		/// <c>processorArchitecture</c> (<c>amd64</c> or <c>x86</c>) are used.
		/// </summary>
		public bool? Is64BitProcess { get; set; }

		/// <summary>
		/// Gets paths searched before trying the standard locations
		/// </summary>
		public IList<string> PreSearchPaths => preSearchPaths;

		/// <summary>
		/// Gets paths searched after trying the standard locations
		/// </summary>
		public IList<string> PostSearchPaths => postSearchPaths;

		/// <summary>
		/// Default constructor
		/// </summary>
		public AssemblyResolver()
			: this(null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="defaultModuleContext">Module context for all resolved assemblies</param>
		public AssemblyResolver(ModuleContext? defaultModuleContext) {
			DefaultModuleContext = defaultModuleContext;
			EnableFrameworkRedirect = true;
		}

		/// <summary>
		/// Sets the .NET Framework application whose assemblies are resolved: <see cref="ApplicationBase"/> is the
		/// file's directory, <see cref="ConfigurationFile"/> is the file's <c>.config</c> file (eg.
		/// <c>app.exe.config</c>) and <see cref="Is64BitProcess"/> is read from the file (<c>null</c> if it can't be
		/// read). An application for any CPU is a 64-bit process (the OS is assumed to be 64-bit) unless it
		/// prefers 32-bit.
		/// </summary>
		/// <param name="appFilename">The application's <c>.exe</c> file</param>
		public void SetApplication(string appFilename) {
			if (appFilename is null)
				throw new ArgumentNullException(nameof(appFilename));
			bool? is64Bit = null;
			string? runtimeVersion = null;
			try {
				if (File2.Exists(appFilename) && RegularFile.HasData(appFilename)) {
					using var module = ModuleDefMD.Load(appFilename, AssemblyResolverFactory.NoPdbOptions);
					is64Bit = IsStartedAs64BitProcess(module);
					runtimeVersion = module.RuntimeVersion;
				}
			}
			catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
			}
			SetApplication(appFilename, is64Bit, runtimeVersion);
		}

		/// <summary>
		/// Sets the .NET Framework application whose assemblies are resolved, see <see cref="SetApplication(string)"/>.
		/// If the module has no file (<see cref="ModuleDef.Location"/>), only <see cref="Is64BitProcess"/> is set
		/// (<see cref="ApplicationBase"/> and <see cref="ConfigurationFile"/> aren't changed).
		/// </summary>
		/// <param name="appModule">The module of the application's <c>.exe</c> file</param>
		public void SetApplication(ModuleDef appModule) {
			if (appModule is null)
				throw new ArgumentNullException(nameof(appModule));
			SetApplication(appModule.Location, appModule);
		}

		// The module of the file (it can be a module that was only loaded to read this)
		internal void SetApplication(string? appFilename, ModuleDef appModule) =>
			SetApplication(appFilename, IsStartedAs64BitProcess(appModule), appModule.RuntimeVersion);

		// If there's no file name or it's not a valid path, the application's directory and config file aren't changed
		void SetApplication(string? appFilename, bool? is64Bit, string? runtimeVersion) {
			if (!String2.IsNullOrEmpty(appFilename)) {
				try {
					var fullPath = Path.GetFullPath(appFilename);
					SetApplicationCore(Path.GetDirectoryName(fullPath), fullPath + ".config", runtimeVersion);
				}
				catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) {
				}
			}
			Is64BitProcess = is64Bit;
		}

		// A relative path is relative to the current directory now, not when the path is first used
		static string? GetFullPathOrNull(string? path) {
			if (String2.IsNullOrEmpty(path))
				return null;
			try {
				return Path.GetFullPath(path);
			}
			catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) {
				return null;
			}
		}

		void SetApplicationCore(string? baseDirectory, string? configurationFile, string? runtimeVersion) {
			baseDirectory = GetFullPathOrNull(baseDirectory);
			configurationFile = GetFullPathOrNull(configurationFile);
			theLock.Enter();
			try {
				application = baseDirectory is null && configurationFile is null ? null : new Application(baseDirectory, configurationFile, runtimeVersion);
				// They can have the paths of the old application
				ClearModuleSearchPaths();
				RemoveFailedResolves();
			}
			finally {
				theLock.Exit();
			}
		}

		static int GetClrVersion(string? runtimeVersion) {
			if (runtimeVersion is null)
				return 0;
			if (runtimeVersion.StartsWith(MDHeaderRuntimeVersion.MS_CLR_40_PREFIX, StringComparison.Ordinal))
				return 4;
			if (runtimeVersion.StartsWith(MDHeaderRuntimeVersion.MS_CLR_20_PREFIX, StringComparison.Ordinal))
				return 2;
			return 0;
		}

		// The CLR that runs the module's code: 4 (.NET Framework 4.x), 2 (.NET Framework 2.0-3.5) or 0 if it's not
		// known. A process has one CLR, the application's, and it also loads the assemblies that were built for an
		// older CLR: their references are references to its own framework assemblies. A CLR can't load an assembly that
		// was built for a newer one: the application then runs on the newer one (<supportedRuntime> in its config file).
		int GetClrVersion(ModuleDef? module) =>
			Math.Max(GetClrVersion(module?.RuntimeVersion), application?.ClrVersion ?? 0);

		// sourceModule isn't a .NET module (Resolve() checked it), clrVersion is 4 or 2
		void ApplyFrameworkRedirect(ref IAssembly assembly, ModuleDef sourceModule, int clrVersion) {
			if (clrVersion == 4) {
				if (FrameworkRedirectVersion is { } version) {
					if (version >= DotNet.FrameworkRedirectVersion.Net40) {
						FrameworkRedirect.ApplyFrameworkRedirect(ref assembly, version);
						return;
					}
				}
				else if (UseTargetFrameworkForFrameworkRedirect &&
					FrameworkRedirect.TryGetFrameworkRedirectVersion(sourceModule, out version) &&
					version >= DotNet.FrameworkRedirectVersion.Net40) {
					FrameworkRedirect.ApplyFrameworkRedirect(ref assembly, version);
					return;
				}
			}
			FrameworkRedirect.ApplyFrameworkRedirect(ref assembly, clrVersion == 4 ? DotNet.FrameworkRedirectVersion.Net40 : DotNet.FrameworkRedirectVersion.Net20);
		}

		/// <inheritdoc/>
		public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) {
			if (assembly is null)
				return null;

			// A reference to an assembly of another framework (the Retargetable flag, Silverlight) is a reference to
			// the assembly of .NET Framework. Then the application's <bindingRedirect>, then the framework's.
			string? architecture = null;
			IAssembly? retargetedAssembly = null, originalAssembly = null;
			var app = application;
			int clrVersion = GetClrVersion(sourceModule);
			if (FrameworkRetarget.IsCandidate(assembly) && (sourceModule is null || FrameworkRetarget.IsModuleOfNetFramework(sourceModule))) {
				var config = app?.Config;
				var oldAssembly = assembly;
				assembly = FrameworkRetarget.Apply(assembly, sourceModule is null || clrVersion == 4,
					config is null || config.SupportsPlatformPortability, config is null || config.SupportsLibraryPortability);
				// The CLR has one mscorlib
				if (sourceModule is not null && clrVersion != 0)
					assembly = FrameworkRetarget.ApplyCorLib(assembly, clrVersion == 4 ? corLibVersion40 : corLibVersion20);
				if (assembly != oldAssembly) {
					retargetedAssembly = assembly;
					originalAssembly = oldAssembly;
				}
			}
			if (app is not null)
				assembly = app.Config.ApplyBindingRedirect(assembly, IsGac64Bit(sourceModule), out architecture);

			// Only the references of a module that runs on CLR 2.0/4.0 are redirected. FrameworkRedirect's methods with a
			// FrameworkRedirectVersion don't check if it's a .NET module, so it's checked here (last, it's the slowest
			// check). A newer version than .NET Framework's isn't redirected, eg. Microsoft.Build.Framework 15.1.0.0 is a
			// file of the application. A retargeted reference has a .NET Framework 4.0 version, also in a CLR 2.0 module.
			if (EnableFrameworkRedirect && !FindExactMatch && sourceModule is not null && clrVersion != 0 &&
				(assembly == retargetedAssembly || !FrameworkRedirect.IsNewerThanFramework(assembly, clrVersion == 4)) &&
				TargetRuntimeDetector.Detect(sourceModule) != TargetRuntime.DotNet)
				ApplyFrameworkRedirect(ref assembly, sourceModule, clrVersion);

			// A reference to the module's own assembly: the runtime has already loaded it. It's not always in the cache
			// (the user adds it), and its file would be another copy, or it's not found if the assembly has no file or a
			// new name. But another assembly is better if some of its modules aren't loaded (eg. it was loaded from
			// memory), or if it didn't have this name when it was loaded: the module's own references with the name are
			// references to the assembly that already had it.
			var ownAssembly = sourceModule?.Assembly;
			if (ownAssembly is not null) {
				if (!IsExactMatch(assembly, ownAssembly, sourceModule))
					ownAssembly = null;
				else if (ownAssembly is not AssemblyDefMD ownAssemblyMD || (!ownAssemblyMD.HasMissingModule && IsExactMatch(assembly, ownAssemblyMD.OriginalAssembly, sourceModule)))
					return ownAssembly;
			}

			theLock.Enter();
			try {
				// Both lists are always checked (no ||)
				if (isSearchChanged | preSearchPaths.ResetIsChanged() | postSearchPaths.ResetIsChanged()) {
					isSearchChanged = false;
					RemoveFailedResolves();
					webcilFiles.Clear();
				}
				var resolvedAssembly = Resolve2(assembly, sourceModule, architecture);
				if (resolvedAssembly is null) {
					string asmName = UTF8String.ToSystemStringOrEmpty(assembly.Name);
					string asmNameTrimmed = asmName.Trim();
					if (asmName != asmNameTrimmed) {
						assembly = new AssemblyNameInfo {
							Name = asmNameTrimmed,
							Version = assembly.Version,
							PublicKeyOrToken = assembly.PublicKeyOrToken,
							Culture = assembly.Culture,
							Attributes = assembly.Attributes,
						};
						resolvedAssembly = Resolve2(assembly, sourceModule, architecture);
					}
				}

				if (resolvedAssembly is null) {
					// Make sure we don't search for this assembly again. This speeds up callers who
					// keep asking for this assembly when trying to resolve many different TypeRefs
					AddFailedResolve(assembly, sourceModule);
					// If it's an application of .NET Framework, the CLR doesn't find it either
					if (originalAssembly is null || app is not null || ownAssembly is not null)
						return ownAssembly;
					// The module can also be a portable library of another framework's application (Silverlight, Xamarin): that
					// framework's assembly has the original name, usually without the Retargetable flag
					foreach (var original in new[] { originalAssembly, new AssemblyNameInfo(originalAssembly) { IsRetargetable = false } }) {
						assembly = original;
						resolvedAssembly = Resolve2(assembly, sourceModule, null);
						if (resolvedAssembly is not null)
							break;
						AddFailedResolve(assembly, sourceModule);
					}
					if (resolvedAssembly is null)
						return null;
				}

				var key1 = GetAssemblyNameKey(resolvedAssembly);
				var key2 = GetAssemblyNameKey(assembly);
				cachedAssemblies.TryGetValue(key1, out var asm1);
				cachedAssemblies.TryGetValue(key2, out var asm2);

				if (asm1 != resolvedAssembly && asm2 != resolvedAssembly) {
					// This assembly was just resolved
					if (EnableTypeDefCache) {
						var modules = resolvedAssembly.Modules;
						int count = modules.Count;
						for (int i = 0; i < count; i++) {
							var module = modules[i];
							module?.EnableTypeDefFindCache = true;
						}
					}
				}

				// A null value: another module's search failed, but it didn't search for Webcil files
				bool replaceNull = IsWebcilSearch(sourceModule);
				bool inserted = false;
				if (!cachedAssemblies.ContainsKey(key1) || (replaceNull && asm1 is null)) {
					cachedAssemblies[key1] = resolvedAssembly;
					inserted = true;
				}
				if (!cachedAssemblies.ContainsKey(key2) || (replaceNull && asm2 is null)) {
					cachedAssemblies[key2] = resolvedAssembly;
					inserted = true;
				}
				if (inserted || asm1 == resolvedAssembly || asm2 == resolvedAssembly)
					return resolvedAssembly;

				// Dupe assembly. Don't insert it.
				var dupeModule = resolvedAssembly.ManifestModule;
				dupeModule?.Dispose();
				return asm1 ?? asm2;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>
		/// Add a module's assembly to the assembly cache
		/// </summary>
		/// <param name="module">The module whose assembly should be cached</param>
		/// <returns><c>true</c> if <paramref name="module"/>'s assembly is cached, <c>false</c>
		/// if it's not cached because some other assembly with the exact same full name has
		/// already been cached or if <paramref name="module"/> or its assembly is <c>null</c>.</returns>
		public bool AddToCache([NotNullWhen(true)] ModuleDef? module) => module is not null && AddToCache(module.Assembly);

		/// <summary>
		/// Add an assembly to the assembly cache
		/// </summary>
		/// <param name="asm">The assembly</param>
		/// <returns><c>true</c> if <paramref name="asm"/> is cached, <c>false</c> if it's not
		/// cached because some other assembly with the exact same full name has already been
		/// cached or if <paramref name="asm"/> is <c>null</c>.</returns>
		public bool AddToCache([NotNullWhen(true)] AssemblyDef? asm) {
			if (asm is null)
				return false;
			var asmKey = GetAssemblyNameKey(asm);
			theLock.Enter();
			try {
				if (cachedAssemblies.TryGetValue(asmKey, out var cachedAsm) && cachedAsm is not null)
					return asm == cachedAsm;
				// It can be the closest assembly of a reference with another version. Only a reference with its name can find it,
				// the other missing assemblies aren't searched for again: a tool can add many files.
				RemoveFailedResolves(UTF8String.ToSystemStringOrEmpty(asm.Name));
				cachedAssemblies[asmKey] = asm;
				return true;
			}
			finally {
				theLock.Exit();
			}
		}

		// The lock is held. The assemblies that weren't found could be found now: search for them again.
		void RemoveFailedResolves() {
			if (failedResolves.Count == 0)
				return;
			string[] names = [.. failedResolves.Keys];
			foreach (string name in names)
				RemoveFailedResolves(name);
		}

		void RemoveFailedResolves(string name) {
			if (!failedResolves.TryGetValue(name, out var keys))
				return;
			failedResolves.Remove(name);
			foreach (string key in keys) {
				if (cachedAssemblies.TryGetValue(key, out var asm) && asm is null)
					cachedAssemblies.Remove(key);
			}
		}

		// A failed search for Webcil files has its own key, another module's search doesn't find them. An obfuscated file can
		// fail to load with another Runtime.
		static string GetFailedWebcilKey(IAssembly assembly, ModuleDef? sourceModule) => GetAssemblyNameKey(assembly) + "\0.wasm" + (sourceModule as ModuleDefMD)?.SpecifiedRuntime;

		void AddFailedResolve(IAssembly assembly, ModuleDef? sourceModule) {
			var key = IsWebcilSearch(sourceModule) ? GetFailedWebcilKey(assembly, sourceModule) : GetAssemblyNameKey(assembly);
			if (cachedAssemblies.ContainsKey(key))
				return;
			cachedAssemblies.Add(key, null);
			var name = UTF8String.ToSystemStringOrEmpty(assembly.Name);
			if (!failedResolves.TryGetValue(name, out var keys))
				failedResolves.Add(name, keys = []);
			keys.Add(key);
		}

		/// <summary>
		/// Removes a module's assembly from the cache
		/// </summary>
		/// <param name="module">The module</param>
		/// <returns><c>true</c> if its assembly was removed, <c>false</c> if it wasn't removed
		/// since it wasn't in the cache, it has no assembly, or <paramref name="module"/> was
		/// <c>null</c></returns>
		public bool Remove([NotNullWhen(true)] ModuleDef? module) => module is not null && Remove(module.Assembly);

		/// <summary>
		/// Removes the assembly from the cache
		/// </summary>
		/// <param name="asm">The assembly</param>
		/// <returns><c>true</c> if it was removed, <c>false</c> if it wasn't removed since it
		/// wasn't in the cache or if <paramref name="asm"/> was <c>null</c></returns>
		public bool Remove([NotNullWhen(true)] AssemblyDef? asm) {
			if (asm is null)
				return false;
			var asmKey = GetAssemblyNameKey(asm);
			theLock.Enter();
			try {
				ClearModuleSearchPaths();
				// It can also be the assembly of references with other versions (a version number without a value, or a
				// reference without a public key token)
				string[] keys = [.. cachedAssemblies.Where(x => x.Value == asm).Select(x => x.Key)];
				foreach (string key in keys)
					cachedAssemblies.Remove(key);
				return keys.Length > 0;
			}
			finally {
				theLock.Exit();
			}
		}

		/// <summary>
		/// Clears the cache and calls <see cref="IDisposable.Dispose()"/> on each cached module.
		/// Use <see cref="Remove(AssemblyDef)"/> to remove any assemblies you added yourself
		/// using <see cref="AddToCache(AssemblyDef)"/> before calling this method if you don't want
		/// them disposed.
		/// </summary>
		public void Clear() {
			List<AssemblyDef?> asms;
			theLock.Enter();
			try {
				asms = [.. cachedAssemblies.Values];
				cachedAssemblies.Clear();
				failedResolves.Clear();
				ClearModuleSearchPaths();
				webcilFiles.Clear();
			}
			finally {
				theLock.Exit();
			}
			foreach (var asm in asms) {
				if (asm is null)
					continue;
				foreach (var mod in asm.Modules)
					mod.Dispose();
			}
		}

		/// <summary>
		/// Gets the cached assemblies in this resolver.
		/// </summary>
		/// <returns>The cached assemblies.</returns>
		public IEnumerable<AssemblyDef> GetCachedAssemblies() {
			AssemblyDef[] assemblies;
			theLock.Enter();
			try {
				// A failed resolve is cached as a null value
				assemblies = cachedAssemblies.Values.Where(a => a is not null).ToArray()!;
			}
			finally {
				theLock.Exit();
			}
			return assemblies;
		}

		static string GetAssemblyNameKey(IAssembly asmName) {
			// Make sure the name contains PublicKeyToken= and not PublicKey=
			return asmName.FullNameToken;
		}

		// architecture: the processorArchitecture of the config file's <dependentAssembly> that redirected the
		// reference, or null
		AssemblyDef? Resolve2(IAssembly assembly, ModuleDef? sourceModule, string? architecture) {
			bool isWebcilSearch = IsWebcilSearch(sourceModule);
			if (cachedAssemblies.TryGetValue(GetAssemblyNameKey(assembly), out var resolvedAssembly) && (resolvedAssembly is not null || !isWebcilSearch))
				return resolvedAssembly;
			if (isWebcilSearch && cachedAssemblies.ContainsKey(GetFailedWebcilKey(assembly, sourceModule)))
				return null;

			var moduleContext = DefaultModuleContext;
			if (moduleContext is null && sourceModule is not null)
				moduleContext = sourceModule.Context;

			// If a version number of the requested assembly has no value, more than one version matches
			// exactly: it can then be an assembly that's already cached or one in another directory of the GAC
			bool hasOneVersion = !Utils.HasVersionNumberWithoutValue(assembly.Version);
			// A reference without a public key (token) is a reference to any version
			if (!hasOneVersion || PublicKeyBase.IsNullOrEmpty2(assembly.PublicKeyOrToken)) {
				foreach (var kv in cachedAssemblies) {
					if (kv.Value is { } asm && IsExactMatch(assembly, asm, sourceModule))
						return asm;
				}
			}
			// The reference was redirected by a <dependentAssembly> with a processorArchitecture: like the CLR, only
			// an assembly for that CPU is the assembly, unless its file is the <codeBase> of a <dependentAssembly>
			// without a processorArchitecture
			if (architecture is not null && application is { } app &&
				app.Config.GetCodeBases(assembly, true, IsGac64Bit(sourceModule), out var codeBaseArchitecture) is not null && codeBaseArchitecture is null)
				architecture = null;
			resolvedAssembly = FindExactAssembly(assembly, PreFindAssemblies(assembly, sourceModule, hasOneVersion), sourceModule, moduleContext, architecture) ??
					FindExactAssembly(assembly, FindAssemblies(assembly, sourceModule, hasOneVersion), sourceModule, moduleContext, architecture) ??
					FindExactAssembly(assembly, PostFindAssemblies(assembly, sourceModule, hasOneVersion), sourceModule, moduleContext, architecture);
			if (resolvedAssembly is not null)
				return resolvedAssembly;

			if (!FindExactMatch) {
				resolvedAssembly = FindClosestAssembly(assembly);
				resolvedAssembly = FindClosestAssembly(assembly, resolvedAssembly, PreFindAssemblies(assembly, sourceModule, false), sourceModule, moduleContext);
				resolvedAssembly = FindClosestAssembly(assembly, resolvedAssembly, FindAssemblies(assembly, sourceModule, false), sourceModule, moduleContext);
				resolvedAssembly = FindClosestAssembly(assembly, resolvedAssembly, PostFindAssemblies(assembly, sourceModule, false), sourceModule, moduleContext);
			}

			return resolvedAssembly;
		}

		/// <summary>
		/// Finds an assembly that exactly matches the requested assembly
		/// </summary>
		/// <param name="assembly">Assembly to find</param>
		/// <param name="paths">Search paths or <c>null</c> if none</param>
		/// <param name="sourceModule">The module that needs to resolve the assembly or <c>null</c></param>
		/// <param name="moduleContext">Module context</param>
		/// <param name="architecture">The CPU that the assembly must be compiled for (see
		/// <see cref="HasProcessorArchitecture"/>) or <c>null</c> if it can be any</param>
		/// <returns>An <see cref="AssemblyDef"/> instance or <c>null</c> if an exact match
		/// couldn't be found.</returns>
		static AssemblyDef? FindExactAssembly(IAssembly assembly, IEnumerable<string>? paths, ModuleDef? sourceModule, ModuleContext? moduleContext, string? architecture = null) {
			if (paths is null)
				return null;
			foreach (var path in paths) {
				// A found file (eg. a link to a pipe would block the load)
				if (!RegularFile.HasData(path))
					continue;
				ModuleDefMD? mod = null;
				try {
					mod = ModuleDefMD.Load(path, WebcilFiles.CreateOptions(moduleContext, sourceModule));
					var asm = mod.Assembly;
					if (asm is not null && IsExactMatch(assembly, asm, sourceModule) && (architecture is null || HasProcessorArchitecture(mod, architecture))) {
						mod = null;
						return asm;
					}
				}
				catch {
				}
				finally {
					mod?.Dispose();
				}
			}
			return null;
		}

		/// <summary>
		/// <c>true</c> if the module is compiled for the CPU of a config file's <c>processorArchitecture</c>:
		/// <c>msil</c> (any CPU), <c>amd64</c> or <c>x86</c>
		/// </summary>
		internal static bool HasProcessorArchitecture(ModuleDef module, string architecture) {
			var machine = module.Machine;
			bool isAnyCpu = machine.IsI386() && module.IsILOnly && (!module.Is32BitRequired || module.Is32BitPreferred);
			return architecture switch {
				AppConfigFile.Msil => isAnyCpu,
				AppConfigFile.Amd64 => machine.IsAMD64(),
				AppConfigFile.X86 => machine.IsI386() && !isAnyCpu,
				_ => false,
			};
		}

		// A requested version number that has no value (65535) matches any number, and so do the numbers
		// after it, like in the CLR. And the CLR doesn't check the version of a reference without a public key
		// (token): any version of the assembly (it has no strong name) is the assembly.
		internal static bool IsExactMatch(IAssembly requested, AssemblyDef assembly, ModuleDef? sourceModule) {
			if (PublicKeyBase.IsNullOrEmpty2(requested.PublicKeyOrToken))
				return allExceptVersionComparer.Equals(requested, assembly);
			// A reference with the Retargetable flag is a reference to an assembly of another framework: the CLR of
			// .NET Framework doesn't load an assembly without the flag for it, and the other way around. A reference
			// that it redirects to an assembly of .NET Framework has no flag any more (see FrameworkRetarget). Other
			// runtimes ignore the flag.
			if (((requested.Attributes ^ assembly.Attributes) & AssemblyAttributes.Retargetable) != 0 &&
				(sourceModule is null || FrameworkRetarget.IsModuleOfNetFramework(sourceModule)))
				return false;
			if (!Utils.HasVersionNumberWithoutValue(requested.Version))
				return AssemblyNameComparer.CompareAll.Equals(requested, assembly);
			if (!allExceptVersionComparer.Equals(requested, assembly))
				return false;
			Utils.GetRequestedVersionRange(requested.Version, out var lowest, out var highest);
			return Utils.CompareTo(assembly.Version, lowest) >= 0 && Utils.CompareTo(assembly.Version, highest) <= 0;
		}
		static readonly Version corLibVersion40 = new(4, 0, 0, 0);
		static readonly Version corLibVersion20 = new(2, 0, 0, 0);
		static readonly AssemblyNameComparer allExceptVersionComparer = new(AssemblyNameComparerFlags.All & ~AssemblyNameComparerFlags.Version);

		/// <summary>
		/// Finds the closest assembly from the already cached assemblies
		/// </summary>
		/// <param name="assembly">Assembly to find</param>
		/// <returns>The closest <see cref="AssemblyDef"/> or <c>null</c> if none found</returns>
		AssemblyDef? FindClosestAssembly(IAssembly assembly) {
			AssemblyDef? closest = null;
			var asmComparer = AssemblyNameComparer.CompareAll;
			foreach (var kv in cachedAssemblies) {
				var asm = kv.Value;
				if (asm is null)
					continue;
				if (asmComparer.CompareClosest(assembly, closest, asm) == 1)
					closest = asm;
			}
			return closest;
		}

		AssemblyDef? FindClosestAssembly(IAssembly assembly, AssemblyDef? closest, IEnumerable<string>? paths, ModuleDef? sourceModule, ModuleContext? moduleContext) {
			if (paths is null)
				return closest;
			var asmComparer = AssemblyNameComparer.CompareAll;
			foreach (var path in paths) {
				// A found file (eg. a link to a pipe would block the load)
				if (!RegularFile.HasData(path))
					continue;
				ModuleDefMD? mod = null;
				try {
					mod = ModuleDefMD.Load(path, WebcilFiles.CreateOptions(moduleContext, sourceModule));
					var asm = mod.Assembly;
					if (asm is not null && asmComparer.CompareClosest(assembly, closest, asm) == 1) {
						if (!IsCached(closest) && closest is not null) {
							var closeMod = closest.ManifestModule;
							closeMod?.Dispose();
						}
						closest = asm;
						mod = null;
					}
				}
				catch {
				}
				finally {
					mod?.Dispose();
				}
			}

			return closest;
		}

		/// <summary>
		/// Returns <c>true</c> if <paramref name="asm"/> is inserted in <see cref="cachedAssemblies"/>
		/// </summary>
		/// <param name="asm">Assembly to check</param>
		bool IsCached(AssemblyDef? asm) {
			if (asm is null)
				return false;
			// It can be cached under the name of a reference only, eg. if its own name is a failed resolve or
			// another assembly with the same name
			foreach (var cachedAsm in cachedAssemblies.Values) {
				if (cachedAsm == asm)
					return true;
			}
			return false;
		}

		static IEnumerable<string> FindAssemblies2(IAssembly assembly, IEnumerable<string>? paths) {
			if (paths is not null) {
				var asmSimpleName = UTF8String.ToSystemStringOrEmpty(assembly.Name);
				if (!IsFileName(asmSimpleName))
					yield break;
				var exts = assembly.IsContentTypeWindowsRuntime ? winMDAssemblyExtensions : assemblyExtensions;
				// An assembly with a culture is in a directory with the name of the culture
				var culture = GetCultureDirectory(assembly);
				foreach (var ext in exts) {
					foreach (var path in paths) {
						for (int i = culture is null ? 1 : 0; i < 2; i++) {
							string fullPath;
							try {
								fullPath = Path.Combine(i == 0 ? Path.Combine(path, culture!) : path, asmSimpleName + ext);
							}
							catch (ArgumentException) {
								// Invalid path chars
								yield break;
							}
							if (File2.Exists(fullPath))
								yield return fullPath;
						}
					}
				}
			}
		}

		// Only if the source module is a Webcil file, else nothing is searched
		IEnumerable<string> FindWebcilAssemblies(IAssembly assembly, ModuleDef? sourceModule, IEnumerable<string> paths) {
			if (assembly.IsContentTypeWindowsRuntime || !IsWebcilSearch(sourceModule))
				yield break;
			var asmSimpleName = UTF8String.ToSystemStringOrEmpty(assembly.Name);
			if (asmSimpleName.Length == 0 || !IsFileName(asmSimpleName))
				yield break;
			var culture = GetCultureDirectory(assembly);
			foreach (var path in paths) {
				if (culture is not null) {
					foreach (var file in webcilFiles.Find(path, culture, asmSimpleName))
						yield return file;
				}
				foreach (var file in webcilFiles.Find(path, string.Empty, asmSimpleName))
					yield return file;
			}
		}

		/// <summary>
		/// Called before <see cref="FindAssemblies"/>
		/// </summary>
		/// <param name="assembly">Assembly to find</param>
		/// <param name="sourceModule">The module that needs to resolve an assembly or <c>null</c></param>
		/// <param name="matchExactly">We're trying to find an exact match</param>
		/// <returns><c>null</c> or an enumerable of full paths to try</returns>
		protected virtual IEnumerable<string>? PreFindAssemblies(IAssembly assembly, ModuleDef? sourceModule, bool matchExactly) {
			foreach (var path in FindWebcilAssemblies(assembly, sourceModule, preSearchPaths))
				yield return path;
			foreach (var path in FindAssemblies2(assembly, preSearchPaths))
				yield return path;
		}

		/// <summary>
		/// Called after <see cref="FindAssemblies"/> (if it fails)
		/// </summary>
		/// <param name="assembly">Assembly to find</param>
		/// <param name="sourceModule">The module that needs to resolve an assembly or <c>null</c></param>
		/// <param name="matchExactly">We're trying to find an exact match</param>
		/// <returns><c>null</c> or an enumerable of full paths to try</returns>
		protected virtual IEnumerable<string>? PostFindAssemblies(IAssembly assembly, ModuleDef? sourceModule, bool matchExactly) {
			foreach (var path in FindWebcilAssemblies(assembly, sourceModule, postSearchPaths))
				yield return path;
			foreach (var path in FindAssemblies2(assembly, postSearchPaths))
				yield return path;
		}

		/// <summary>
		/// Called after <see cref="PreFindAssemblies"/> (if it fails)
		/// </summary>
		/// <param name="assembly">Assembly to find</param>
		/// <param name="sourceModule">The module that needs to resolve an assembly or <c>null</c></param>
		/// <param name="matchExactly">We're trying to find an exact match</param>
		/// <returns><c>null</c> or an enumerable of full paths to try</returns>
		protected virtual IEnumerable<string>? FindAssemblies(IAssembly assembly, ModuleDef? sourceModule, bool matchExactly) {
			if (!IsFileName(UTF8String.ToSystemStringOrEmpty(assembly.Name)))
				yield break;
			// A WebAssembly app has its framework, the GAC's assemblies are another one's: the GAC isn't searched if the app has
			// the file, also if it has another version (eg. a reference to netstandard 2.0 and the app has netstandard 2.1)
			bool foundWebcilFile = false;
			foreach (var path in FindWebcilAssemblies(assembly, sourceModule, GetAllSearchPaths(sourceModule))) {
				foundWebcilFile = true;
				yield return path;
			}
			if (assembly.IsContentTypeWindowsRuntime) {
				string? path;
				try {
					path = Path.Combine(Path.Combine(Environment.SystemDirectory, "WinMetadata"), assembly.Name + ".winmd");
				}
				catch (ArgumentException) {
					// Invalid path chars
					path = null;
				}
				if (File2.Exists(path))
					yield return path;
			}
			else {
				if (UseGAC && !foundWebcilFile) {
					foreach (var path in FindAssembliesGac(assembly, sourceModule, matchExactly))
						yield return path;
				}
			}
			var codeBaseFiles = GetCodeBaseFiles(assembly, sourceModule, matchExactly, out bool hasCodeBase);
			if (codeBaseFiles is not null) {
				foreach (var path in codeBaseFiles)
					yield return path;
			}
			// Like the CLR, the application's directories aren't searched if the config file says where the file is
			if (hasCodeBase && matchExactly)
				yield break;
			foreach (var path in FindAssembliesModuleSearchPaths(assembly, sourceModule, matchExactly))
				yield return path;
		}

		// The files of the application config file's <codeBase> elements that exist. matchExactly: only the one that
		// the CLR uses (hasCodeBase is true if there's one, also if its file doesn't exist), else the ones of all
		// versions.
		List<string>? GetCodeBaseFiles(IAssembly assembly, ModuleDef? sourceModule, bool matchExactly, out bool hasCodeBase) {
			hasCodeBase = false;
			if (application is not { } app)
				return null;
			var hrefs = app.Config.GetCodeBases(assembly, matchExactly, IsGac64Bit(sourceModule), out _);
			if (hrefs is null)
				return null;
			hasCodeBase = true;
			bool isStrongNamed = !PublicKeyBase.IsNullOrEmpty2(assembly.PublicKeyOrToken);
			var baseDirectory = app.GetBaseDirectory();
			var files = new List<string>();
			// A file is only tried once (a config file can have thousands of elements with the same file)
			HashSet<string>? tried = null;
			foreach (var href in hrefs) {
				var path = GetCodeBasePath(href, baseDirectory, mustBeInBaseDirectory: !isStrongNamed);
				if (path is null)
					continue;
				if (hrefs.Count > 1 && !(tried ??= new(StringComparer.Ordinal)).Add(path))
					continue;
				if (File2.Exists(path))
					files.Add(path);
			}
			return files;
		}

		/// <summary>
		/// Gets the local file of a <c>&lt;codeBase href&gt;</c>: a path (a relative path is relative to the
		/// application's directory) or a <c>file:</c> URL. It's <c>null</c> if it's another URL (nothing is
		/// downloaded), a file of another computer or a device (a hostile config file could make Windows log in
		/// to a server), or if it must be in the application's directory and isn't.
		/// </summary>
		internal static string? GetCodeBasePath(string href, string? baseDirectory, bool mustBeInBaseDirectory) {
			try {
				string path;
				// A URL: "scheme://", and the CLR also reads "file:C:\\dir\\file.dll"
				if (href.IndexOf("://", StringComparison.Ordinal) >= 0 || href.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) {
					if (!Uri.TryCreate(href, UriKind.Absolute, out var uri) || !uri.IsFile || uri.IsUnc || !String2.IsNullOrEmpty(uri.Host))
						return null;
					path = uri.LocalPath;
				}
				else
					path = href.Replace('\\', Path.DirectorySeparatorChar);
				if (IsNetworkOrDevicePath(href) || IsNetworkOrDevicePath(path))
					return null;
				if (!Path.IsPathRooted(path)) {
					if (baseDirectory is null)
						return null;
					path = Path.Combine(baseDirectory, path);
				}
				path = Path.GetFullPath(path);
				if (IsNetworkOrDevicePath(path))
					return null;
				if (mustBeInBaseDirectory && (baseDirectory is null || !IsInDirectory(path, baseDirectory)))
					return null;
				return path;
			}
			catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UriFormatException or System.Security.SecurityException) {
				return null;
			}
		}

		// \\server\share, \\?\C:\, \\.\pipe\name, \??\UNC\server\share (an NT path, Windows passes it on as it is)
		// (also with '/')
		static bool IsNetworkOrDevicePath(string path) {
			static bool IsSeparator(char c) => c is '\\' or '/';
			if (path.Length >= 2 && IsSeparator(path[0]) && IsSeparator(path[1]))
				return true;
			return path.Length >= 4 && IsSeparator(path[0]) && path[1] == '?' && path[2] == '?' && IsSeparator(path[3]);
		}

		// true if the file or directory is in the directory (or in a subdirectory of it). Both are full paths. The
		// characters are compared (no culture: it ignores some characters), without case on Windows.
		static bool IsInDirectory(string fullPath, string directory) {
			if (directory.Length == 0)
				return false;
			// A root directory ("/", "C:\\") ends with a separator
			char last = directory[directory.Length - 1];
			if (last != Path.DirectorySeparatorChar && last != Path.AltDirectorySeparatorChar)
				directory += Path.DirectorySeparatorChar;
			bool isWindows = Path.DirectorySeparatorChar == '\\';
			return fullPath.Length > directory.Length && fullPath.StartsWith(directory, isWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
		}

		IEnumerable<string> FindAssembliesGac(IAssembly assembly, ModuleDef? sourceModule, bool matchExactly) {
			if (matchExactly)
				return FindAssembliesGacExactly(assembly, sourceModule);
			return FindAssembliesGacAny(assembly, sourceModule);
		}

		IEnumerable<GacInfo> GetGacInfos(ModuleDef? sourceModule) {
			int version = GetClrVersion(sourceModule);
			// CLR 1.x assemblies are in the GAC of CLR 2.0
			if (version == 0 && sourceModule is not null)
				version = 2;
			// Try the correct GAC first (eg. GAC4 if it's a .NET Framework 4 assembly)
			foreach (var gacInfo in gacInfos) {
				if (gacInfo.Version == version)
					yield return gacInfo;
			}
			foreach (var gacInfo in gacInfos) {
				if (gacInfo.Version != version)
					yield return gacInfo;
			}
		}

		IEnumerable<string> FindAssembliesGacExactly(IAssembly assembly, ModuleDef? sourceModule) {
			foreach (var path in GetMonoPaths(monoPathDirs, assembly))
				yield return path;
			foreach (var gacInfo in GetGacInfos(sourceModule)) {
				foreach (var path in FindAssembliesGacExactly(gacInfo, assembly, sourceModule))
					yield return path;
			}
			if (extraMonoPaths is not null) {
				foreach (var path in GetMonoPaths(extraMonoPaths, assembly))
					yield return path;
			}
		}

		// Mono searches the MONO_PATH directories before the GAC. dnlib searches Mono's other directories after the GAC.
		static IEnumerable<string> GetMonoPaths(string[] directories, IAssembly assembly) {
			if (directories.Length == 0)
				yield break;
			var asmSimpleName = UTF8String.ToSystemStringOrEmpty(assembly.Name);
			if (!IsFileName(asmSimpleName))
				yield break;
			foreach (var dir in directories) {
				var file = Path.Combine(dir, asmSimpleName + ".dll");
				if (File2.Exists(file))
					yield return file;
			}
		}

		// true if the references of the module are resolved for a 64-bit process (its GAC directories, and the
		// <dependentAssembly> elements of its CPU)
		bool IsGac64Bit(ModuleDef? sourceModule) {
			if (Is64BitProcess is bool is64Bit)
				return is64Bit;
			if (sourceModule is null)
				return true;
			return IsStartedAs64BitProcess(sourceModule);
		}

		IEnumerable<string> FindAssembliesGacExactly(GacInfo gacInfo, IAssembly assembly, ModuleDef? sourceModule) {
			var pkt = PublicKeyBase.ToPublicKeyToken(assembly.PublicKeyOrToken);
			if (gacInfo is not null && pkt is not null) {
				string pktString = pkt.ToString();
				string verString = Utils.CreateVersionWithNoUndefinedValues(assembly.Version).ToString();
				// The name and the culture are part of the path: a directory or an invalid path char in them must not
				// open a file outside the GAC or throw
				var asmSimpleName = UTF8String.ToSystemStringOrEmpty(assembly.Name);
				if (!IsFileName(asmSimpleName))
					yield break;
				string cultureString;
				if (UTF8String.IsNullOrEmpty(assembly.Culture) || UTF8String.ToSystemStringOrEmpty(assembly.Culture).Equals("neutral", StringComparison.OrdinalIgnoreCase))
					cultureString = string.Empty;
				else if (GetCultureDirectory(assembly) is { } culture)
					cultureString = culture;
				else
					yield break;
				foreach (var subDir in gacInfo.GetSubDirs(IsGac64Bit(sourceModule))) {
					var baseDir = Path.Combine(Path.Combine(gacInfo.Path, subDir), asmSimpleName);
					baseDir = Path.Combine(baseDir, $"{gacInfo.Prefix}{verString}_{cultureString}_{pktString}");
					// An EXE file can be in the GAC too
					foreach (var ext in assemblyExtensions) {
						var pathName = Path.Combine(baseDir, asmSimpleName + ext);
						if (File2.Exists(pathName))
							yield return pathName;
					}
				}
			}
		}

		IEnumerable<string> FindAssembliesGacAny(IAssembly assembly, ModuleDef? sourceModule) {
			foreach (var path in GetMonoPaths(monoPathDirs, assembly))
				yield return path;
			foreach (var gacInfo in GetGacInfos(sourceModule)) {
				foreach (var path in FindAssembliesGacAny(gacInfo, assembly, sourceModule))
					yield return path;
			}
			if (extraMonoPaths is not null) {
				foreach (var path in GetMonoPaths(extraMonoPaths, assembly))
					yield return path;
			}
		}

		IEnumerable<string> FindAssembliesGacAny(GacInfo gacInfo, IAssembly assembly, ModuleDef? sourceModule) {
			if (gacInfo is not null) {
				var asmSimpleName = UTF8String.ToSystemStringOrEmpty(assembly.Name);
				if (!IsFileName(asmSimpleName))
					yield break;
				foreach (var subDir in gacInfo.GetSubDirs(IsGac64Bit(sourceModule))) {
					var baseDir = Path.Combine(Path.Combine(gacInfo.Path, subDir), asmSimpleName);
					foreach (var dir in GetDirs(baseDir)) {
						foreach (var ext in assemblyExtensions) {
							var pathName = Path.Combine(dir, asmSimpleName + ext);
							if (File2.Exists(pathName))
								yield return pathName;
						}
					}
				}
			}
		}

		static IEnumerable<string> GetDirs(string baseDir) {
			if (!Directory.Exists(baseDir))
				return Array2.Empty<string>();
			var dirs = new List<string>();
			try {
				foreach (var di in new DirectoryInfo(baseDir).GetDirectories())
					dirs.Add(di.FullName);
			}
			catch {
			}
			return dirs;
		}

		// The name of an assembly is used as the name of its file (and of a directory). Returns false if the name
		// has a directory, is a full path (it could also be a path to another computer) or only has periods and
		// spaces: the CLR never loads such a file, and no file outside the search paths must be opened. A directory
		// with the name . or .. is the directory itself or its parent, and .NET Framework removes the periods and
		// spaces at the end of a name first: "..." and ".. " are the parent directory too.
		internal static bool IsFileName(string asmSimpleName) {
			if (asmSimpleName.IndexOf('/') >= 0 || asmSimpleName.IndexOf('\\') >= 0)
				return false;
			if (asmSimpleName.Length != 0 && asmSimpleName.Trim('.', ' ').Length == 0)
				return false;
			try {
				return !Path.IsPathRooted(asmSimpleName);
			}
			catch (ArgumentException) {
				// Invalid path chars
				return false;
			}
		}

		// Returns the culture of the assembly if it has one and it can be the name of a directory, else null
		static string? GetCultureDirectory(IAssembly assembly) {
			var culture = UTF8String.ToSystemStringOrEmpty(assembly.Culture);
			if (culture.Length == 0 || culture.Equals("neutral", StringComparison.OrdinalIgnoreCase))
				return null;
			foreach (char c in culture) {
				if (c is not (>= 'a' and <= 'z') and not (>= 'A' and <= 'Z') and not (>= '0' and <= '9') and not '-' and not '_')
					return null;
			}
			return culture;
		}

		IEnumerable<string> FindAssembliesModuleSearchPaths(IAssembly assembly, ModuleDef? sourceModule, bool matchExactly) {
			string asmSimpleName = UTF8String.ToSystemStringOrEmpty(assembly.Name);
			if (!IsFileName(asmSimpleName))
				yield break;
			var searchPaths = GetAllSearchPaths(sourceModule);
			var exts = assembly.IsContentTypeWindowsRuntime ? winMDAssemblyExtensions : assemblyExtensions;
			// The CLR looks for an assembly with a culture (eg. a satellite assembly with resources) in a directory
			// with the name of the culture
			var culture = GetCultureDirectory(assembly);
			foreach (var ext in exts) {
				foreach (var path in searchPaths) {
					for (int i = culture is null ? 2 : 0; i < 4; i++) {
						string path2;
						try {
							var path1 = i < 2 ? Path.Combine(path, culture!) : path;
							if ((i & 1) == 0)
								path2 = Path.Combine(path1, asmSimpleName + ext);
							else
								path2 = Path.Combine(Path.Combine(path1, asmSimpleName), asmSimpleName + ext);
						}
						catch (ArgumentException) {
							// Invalid path chars
							yield break;
						}
						if (File2.Exists(path2)) {
							yield return path2;
							// Like the CLR, the first file that's found is the assembly's file or the assembly isn't
							// found: the next directories aren't searched
							if (matchExactly)
								yield break;
						}
					}
				}
			}
		}

		// The application's paths (the same array for all modules), then the module's paths
		IEnumerable<string> GetAllSearchPaths(ModuleDef? module) {
			var modulePaths = GetSearchPaths(module);
			var appPaths = application?.SearchPaths;
			if (appPaths is not null) {
				foreach (var path in appPaths.Paths)
					yield return path;
			}
			foreach (var path in modulePaths) {
				if (appPaths is null || !appPaths.Contains(path))
					yield return path;
			}
		}

		/// <summary>
		/// Gets all search paths to use for this module
		/// </summary>
		/// <param name="module">The module or <c>null</c> if unknown</param>
		/// <returns>A list of all search paths to use for this module</returns>
		List<string> GetSearchPaths(ModuleDef? module) {
			if (module is null)
				return noModuleSearchPaths ??= [.. GetModuleSearchPaths(null)];
			if (module.CachedSearchPaths is { } cached && cached.Token == searchPathsToken)
				return cached.Paths;
			List<string> searchPaths = [.. GetModuleSearchPaths(module)];
			module.CachedSearchPaths = new CachedModuleSearchPaths(searchPathsToken, searchPaths);
			return searchPaths;
		}

		// The lock is held
		void ClearModuleSearchPaths() {
			searchPathsToken = new();
			noModuleSearchPaths = null;
		}

		/// <summary>
		/// The search paths of a module. It never changes: two resolvers can use the module at the same time.
		/// </summary>
		internal sealed class CachedModuleSearchPaths(object token, List<string> paths) {
			/// <summary>
			/// Token of the resolver that created it. It's not the resolver: the module would keep it and its assemblies alive.
			/// </summary>
			public object Token { get; } = token;

			/// <summary>
			/// The search paths
			/// </summary>
			public List<string> Paths { get; } = paths;
		}

		/// <summary>
		/// Gets all module search paths. This is usually empty unless its assembly has
		/// a <c>.config</c> file specifying any additional private search paths in a
		/// &lt;probing/&gt; element.
		/// </summary>
		/// <param name="module">The module or <c>null</c> if unknown</param>
		/// <returns>A list of search paths</returns>
		protected virtual IEnumerable<string> GetModuleSearchPaths(ModuleDef? module) => GetModulePrivateSearchPaths(module);

		/// <summary>
		/// Gets all private assembly search paths as found in the module's <c>.config</c> file. If there's an
		/// application (<see cref="ApplicationBase"/>, <see cref="ConfigurationFile"/>), it's only the module's
		/// directory: the application's directories are always searched first.
		/// </summary>
		/// <param name="module">The module or <c>null</c> if unknown</param>
		/// <returns>A list of search paths</returns>
		protected IEnumerable<string> GetModulePrivateSearchPaths(ModuleDef? module) {
			if (module is null)
				return Array2.Empty<string>();
			var asm = module.Assembly;
			if (asm is null)
				return Array2.Empty<string>();
			module = asm.ManifestModule;
			if (module is null)
				return Array2.Empty<string>();  // Should never happen

			// If there's an application, its config file is used and not the module's
			bool hasApplication = application is not null;
			string? baseDir = null;
			try {
				var imageName = module.Location;
				if (imageName.Length != 0) {
					var directoryInfo = Directory.GetParent(imageName);
					if (directoryInfo is not null) {
						baseDir = directoryInfo.FullName;
						if (hasApplication)
							return new List<string> { baseDir };
						var configName = imageName + ".config";
						if (File2.Exists(configName))
							return GetPrivatePaths(baseDir, configName);
					}
				}
			}
			catch {
			}
			if (baseDir is not null)
				return new List<string> { baseDir };
			return Array2.Empty<string>();
		}

		static List<string> GetPrivatePaths(string baseDir, string configFileName) {
			var searchPaths = new List<string>();

			try {
				var dirName = Path.GetDirectoryName(Path.GetFullPath(configFileName))!;
				searchPaths.Add(dirName);
				// A module's config file has no <assemblyBinding appliesTo> that is used
				var config = AppConfigFile.Load(configFileName, MDHeaderRuntimeVersion.MS_CLR_40);
				AddPrivatePaths(searchPaths, new(StringComparer.Ordinal) { dirName }, dirName, baseDir, config);
			}
			catch (Exception ex) when (ex is ArgumentException or IOException) {
			}

			return searchPaths;
		}

		// Adds the private paths that exist and that are in the application's directory (baseDir), every directory once
		static void AddPrivatePaths(List<string> searchPaths, HashSet<string> seen, string dirName, string baseDir, AppConfigFile config) {
			foreach (var path in config.PrivatePaths) {
				try {
					// A path (relative to the application's directory) or a file: URL, like a <codeBase href>
					var newPath = GetCodeBasePath(path, dirName, mustBeInBaseDirectory: false);
					if (newPath is not null && IsInDirectory(newPath, baseDir) && !seen.Contains(newPath) && Directory.Exists(newPath)) {
						seen.Add(newPath);
						searchPaths.Add(newPath);
					}
				}
				catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) {
				}
			}
		}
	}
}
