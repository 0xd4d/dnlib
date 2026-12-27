// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;

namespace dnlib.DotNet.DotNetHost {
	/// <summary>
	/// A resolved framework
	/// </summary>
	sealed class FxDefinition(string name, string directory, string requestedVersion, string foundVersion, bool isRollForwardMatch, bool isReferencePack = false) {
		public readonly string Name = name;
		public readonly string Directory = directory;
		// The lowest version that any runtimeconfig.json asked for
		public readonly string RequestedVersion = requestedVersion;
		public readonly string FoundVersion = foundVersion;
		// false if it was found by dnlib's fallback or its references aren't compatible (the host would have failed)
		public bool IsRollForwardMatch = isRollForwardMatch;
		// Directory is a reference pack's ref/<tfm>/ directory (it has no deps.json)
		public readonly bool IsReferencePack = isReferencePack;
		public RuntimeConfig? RuntimeConfig;
	}

	/// <summary>
	/// Resolves the framework references of an app. The host fails if a framework is missing or two references
	/// aren't compatible. dnlib doesn't fail: a missing framework is replaced by the closest installed version
	/// (<see cref="FxDefinition.IsRollForwardMatch"/> is false) or left out if none is installed.
	/// </summary>
	sealed class FrameworkResolver {
		const int MaxFrameworkResolveRetries = 100;
		// A framework references other frameworks, the host has no limit. 3 levels exist (WindowsDesktop/AspNetCore -> NETCore.App).
		const int MaxFrameworkDepth = 32;

		enum Status {
			Success,
			Retry,
		}

		readonly string? dotnetRoot;
		readonly HostSettings settings;
		readonly bool useReferencePacks;
		readonly Dictionary<string, FxReference> effectiveFxReferences = new(StringComparer.Ordinal);
		readonly Dictionary<string, FxReference> oldestFxReferences = new(StringComparer.Ordinal);
		// Frameworks that were missing (no version at all), they're not searched again in a retry
		readonly HashSet<string> missingFrameworks = new(StringComparer.Ordinal);
		// Missing frameworks that are replaced by Microsoft.NETCore.App (also in a retry)
		readonly HashSet<string> notInstalledFrameworks = new(StringComparer.Ordinal);
		// Frameworks with incompatible references (eg. 8.0.0 and 9.0.0 with roll forward Minor), the host fails
		readonly HashSet<string> incompatibleFrameworks = new(StringComparer.Ordinal);
		// The versions of a framework directory that have a .deps.json file, a framework is resolved again for
		// each reference and retry (the lists aren't modified)
		readonly Dictionary<string, List<FxVersion>> versionsWithDepsJson = new(StringComparer.Ordinal);
		// All versions of these directories (the lists aren't modified)
		readonly Dictionary<string, List<FxVersion>> allVersions = new(StringComparer.Ordinal);
		// The versions of a reference pack directory that have a ref/<tfm>/ directory (the lists aren't modified)
		readonly Dictionary<string, List<FxVersion>> refPackVersions = new(StringComparer.Ordinal);
		// The frameworks' runtimeconfig.json files (they aren't modified)
		readonly Dictionary<string, RuntimeConfig> fxConfigs = new(StringComparer.Ordinal);
		const string BaseFrameworkName = "Microsoft.NETCore.App";

		// The frameworks' runtimeconfig.json files (and deps.json files later)
		readonly JsonReadBudget? budget;
		// The frameworks' directories, another name of a resolved framework is ignored
		readonly HashSet<string> fxDirectories = new(DotNetAssemblyResolver.pathComparer);
		// A real app has at most 3 frameworks (eg. the app, Microsoft.AspNetCore.App, Microsoft.NETCore.App). A
		// hostile .NET directory can have frameworks that reference each other in a wide tree.
		internal const int MaxFrameworks = 16;
		// Directories of uninstalled versions that still have some files
		const int MaxVersionsWithoutDepsJson = 32;

		FrameworkResolver(string? dotnetRoot, HostSettings settings, JsonReadBudget? budget, bool useReferencePacks) {
			this.dotnetRoot = dotnetRoot;
			this.settings = settings;
			this.budget = budget;
			this.useReferencePacks = useReferencePacks;
		}

		/// <summary>
		/// Resolves the frameworks. The result is in dependency order: the app's frameworks first, the root
		/// framework (Microsoft.NETCore.App) last. The app isn't in the list.
		/// </summary>
		/// <param name="dotnetRoot">The .NET root or null</param>
		/// <param name="appConfig">The app's runtimeconfig.json</param>
		/// <param name="settings">Settings</param>
		/// <param name="budget">The bytes of the frameworks' runtimeconfig.json files, or null</param>
		/// <param name="useReferencePacks">A framework's reference pack is used if it's installed</param>
		public static List<FxDefinition> Resolve(string? dotnetRoot, RuntimeConfig appConfig, HostSettings settings, JsonReadBudget? budget = null, bool useReferencePacks = false) {
			var resolver = new FrameworkResolver(dotnetRoot, settings, budget, useReferencePacks);
			var fxDefinitions = new List<FxDefinition>();
			for (int retry = 0; ; retry++) {
				fxDefinitions.Clear();
				resolver.fxDirectories.Clear();
				var status = resolver.ReadFramework(appConfig, null, fxDefinitions, 0);
				if (status == Status.Success || retry >= MaxFrameworkResolveRetries)
					break;
			}
			foreach (var fx in fxDefinitions) {
				if (resolver.incompatibleFrameworks.Contains(fx.Name))
					fx.IsRollForwardMatch = false;
			}
			return fxDefinitions;
		}

		void UpdateNewestReferences(RuntimeConfig config) {
			foreach (var fxRef in config.Frameworks) {
				if (!effectiveFxReferences.ContainsKey(fxRef.Name)) {
					effectiveFxReferences[fxRef.Name] = fxRef;
					oldestFxReferences[fxRef.Name] = fxRef;
				}
				else if (fxRef.Version < oldestFxReferences[fxRef.Name].Version)
					oldestFxReferences[fxRef.Name] = fxRef;
			}
		}

		// The host's reconcile_fx_references(). Incompatible references are an error in the host; dnlib uses the higher one
		// (the framework isn't a roll forward match).
		FxReference ReconcileFxReferences(FxReference a, FxReference b) {
			bool isAHigherThanB = a.Version >= b.Version;
			var lower = isAHigherThanB ? b : a;
			var higher = isAHigherThanB ? a : b;
			if (!lower.IsCompatibleWithHigherVersion(higher.Version))
				incompatibleFrameworks.Add(a.Name);
			var effective = higher.Clone();
			effective.MergeRollForwardSettingsFrom(lower);
			return effective;
		}

		Status ReadFramework(RuntimeConfig config, FxReference? effectiveParentFxRef, List<FxDefinition> fxDefinitions, int depth) {
			if (depth > MaxFrameworkDepth)
				return Status.Success;
			UpdateNewestReferences(config);

			foreach (var originalFxRef in config.Frameworks) {
				var fxRef = originalFxRef.Clone();
				// Propagate roll_to_highest_version into all framework references inside the framework
				if (effectiveParentFxRef is not null && effectiveParentFxRef.RollToHighestVersion)
					fxRef.RollToHighestVersion = true;

				var fxName = fxRef.Name;
				var currentEffectiveFxRef = effectiveFxReferences[fxName];
				var newEffectiveFxRef = ReconcileFxReferences(fxRef, currentEffectiveFxRef);

				int existingIndex = fxDefinitions.FindIndex(a => StringComparer.Ordinal.Equals(a.Name, fxName));
				if (existingIndex < 0) {
					// The other frameworks aren't used
					if (fxDefinitions.Count >= MaxFrameworks)
						return Status.Success;
					effectiveFxReferences[fxName] = newEffectiveFxRef;
					FxDefinition? fx = null;
					if (!missingFrameworks.Contains(fxName)) {
						fx = ResolveFrameworkReference(newEffectiveFxRef, oldestFxReferences[fxName].VersionString);
						if (fx is null) {
							missingFrameworks.Add(fxName);
							if (IsValidFrameworkName(fxName) && !StringComparer.Ordinal.Equals(fxName, BaseFrameworkName))
								notInstalledFrameworks.Add(fxName);
						}
						// Another name of a framework that was already resolved is ignored
						else if (!fxDirectories.Add(GetDirectoryKey(fx.Directory))) {
							fx = null;
							missingFrameworks.Add(fxName);
						}
					}
					if (fx is null) {
						// The host fails. dnlib continues without the framework. A framework that isn't installed (eg.
						// WindowsDesktop on Linux, or only the runtime is installed) references Microsoft.NETCore.App of its
						// own version (every framework does): it's used (an app's runtimeconfig.json only has its framework).
						if (notInstalledFrameworks.Contains(fxName)) {
							var baseFxRef = newEffectiveFxRef.Clone();
							baseFxRef.Name = BaseFrameworkName;
							var baseStatus = ReadFramework(RuntimeConfig.CreateFrameworkDependent(settings, baseFxRef), newEffectiveFxRef, fxDefinitions, depth + 1);
							if (baseStatus != Status.Success)
								return baseStatus;
						}
						continue;
					}

					GetRuntimeConfigPaths(fx.Directory, fxName, out var configFile, out var devConfigFile);
					if (!fxConfigs.TryGetValue(configFile, out var newConfig))
						fxConfigs.Add(configFile, newConfig = RuntimeConfig.Read(configFile, devConfigFile, settings, budget));
					fx.RuntimeConfig = newConfig;
					fxDefinitions.Add(fx);
					// The host fails if the framework's runtimeconfig.json is invalid. dnlib uses the framework
					// without its framework references.
					if (!newConfig.IsValid)
						continue;
					var status = ReadFramework(newConfig, newEffectiveFxRef, fxDefinitions, depth + 1);
					if (status != Status.Success)
						return status;
				}
				else {
					if (!newEffectiveFxRef.SameAs(currentEffectiveFxRef)) {
						effectiveFxReferences[fxName] = newEffectiveFxRef;
						return Status.Retry;
					}
					// Move it to the end so lower-level frameworks come last
					var existing = fxDefinitions[existingIndex];
					fxDefinitions.RemoveAt(existingIndex);
					fxDefinitions.Add(existing);
				}
			}
			return Status.Success;
		}

		// The full path without a trailing separator (the set compares the case on Windows)
		static string GetDirectoryKey(string dir) {
			try {
				dir = Path.GetFullPath(dir);
			}
			catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) {
			}
			return dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
		}

		internal static void GetRuntimeConfigPaths(string dir, string name, out string configFile, out string devConfigFile) {
			configFile = DepsJson.Join(dir, name + ".runtimeconfig.json");
			devConfigFile = DepsJson.Join(dir, name + ".runtimeconfig.dev.json");
		}

		// A framework name is a directory name in the .NET root's shared directory (the host also uses a name
		// with separators or "..", eg. a directory outside the .NET root)
		internal static bool IsValidFrameworkName(string name) =>
			name.Length != 0 && name != "." && name != ".." &&
			name.IndexOf('/') < 0 && name.IndexOf('\\') < 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

		FxDefinition? ResolveFrameworkReference(FxReference fxRef, string oldestRequestedVersion) {
			if (dotnetRoot is null || !IsValidFrameworkName(fxRef.Name))
				return null;
			if (useReferencePacks && ResolveReferencePack(fxRef, oldestRequestedVersion) is FxDefinition pack)
				return pack;
			var depsFileName = fxRef.Name + ".deps.json";
			// The name and version are joined like the host joins them, a rooted name stays in the shared directory
			var fxDir = DepsJson.Join(DepsJson.Join(dotnetRoot, "shared"), fxRef.Name);

			if (IsRollForwardDisabled(fxRef)) {
				var dir = DepsJson.Join(fxDir, fxRef.VersionString);
				// The version is a directory name (the host also uses eg. "../../x", a directory outside the
				// framework's directory)
				if (IsValidFrameworkName(fxRef.VersionString) && File2.Exists(DepsJson.Join(dir, depsFileName)) && Array.IndexOf(settings.DisabledVersions, fxRef.VersionString) < 0)
					return new FxDefinition(fxRef.Name, dir, oldestRequestedVersion, fxRef.VersionString, true);
				return ResolveClosest(fxRef, oldestRequestedVersion, fxDir, GetVersionsWithDepsJson(fxDir, depsFileName));
			}

			// The host resolves, and if the version has no .deps.json file, removes it and resolves again. Removing the
			// versions without a .deps.json file first isn't always the same: a release version without the file can decide
			// that the latest patch of its minor version is used and not a pre-release version. It's quadratic with many
			// version directories, so dnlib removes the rest of them after a few tries.
			var versions = GetVersionsWithDepsJson(fxDir, depsFileName);
			var resolvedVer = FxVersion.Empty;
			if (versions.Count != 0) {
				var remaining = new List<FxVersion>(allVersions[fxDir]);
				for (int i = 0; ; i++) {
					resolvedVer = ResolveFrameworkReferenceFromVersionList(remaining, fxRef);
					if (resolvedVer.IsEmpty || versions.Contains(resolvedVer))
						break;
					if (i < MaxVersionsWithoutDepsJson)
						remaining.Remove(resolvedVer);
					else
						remaining = versions;
				}
			}
			if (!resolvedVer.IsEmpty) {
				var resolvedVerStr = resolvedVer.ToString();
				return new FxDefinition(fxRef.Name, DepsJson.Join(fxDir, resolvedVerStr), oldestRequestedVersion, resolvedVerStr, true);
			}
			return ResolveClosest(fxRef, oldestRequestedVersion, fxDir, versions);
		}

		// Disable, or LatestPatch with applyPatches=false and a release version (a pre-release version still rolls
		// forward to another pre-release)
		static bool IsRollForwardDisabled(FxReference fxRef) =>
			fxRef.CompatibilityRange == VersionCompatibilityRange.Exact ||
			(fxRef.CompatibilityRange == VersionCompatibilityRange.Patch && !fxRef.ApplyPatches && !fxRef.Version.IsPrerelease);

		// The SDK's reference pack (packs/<name>.Ref/<version>/ref/<tfm>/), its version is picked like a
		// framework's version. Null if no version of the pack is installed.
		FxDefinition? ResolveReferencePack(FxReference fxRef, string oldestRequestedVersion) {
			var packDir = DepsJson.Join(DepsJson.Join(dotnetRoot!, "packs"), fxRef.Name + ".Ref");
			// DOTNET_DISABLE_RUNTIME_VERSIONS is only for runtime versions. Each version's ref/ directory is listed: the
			// list is read once (a framework is resolved again for each reference and retry).
			if (!refPackVersions.TryGetValue(packDir, out var versions)) {
				versions = GetVersions(packDir, useDisabledVersions: false);
				versions.RemoveAll(a => GetReferencePackDirectory(DepsJson.Join(packDir, a.ToString()), a) is null);
				refPackVersions.Add(packDir, versions);
			}
			if (versions.Count == 0)
				return null;
			FxDefinition? fx;
			if (IsRollForwardDisabled(fxRef) && versions.Contains(fxRef.Version))
				fx = new FxDefinition(fxRef.Name, DepsJson.Join(packDir, fxRef.Version.ToString()), oldestRequestedVersion, fxRef.Version.ToString(), true);
			else {
				var resolvedVer = IsRollForwardDisabled(fxRef) ? FxVersion.Empty : ResolveFrameworkReferenceFromVersionList(versions, fxRef);
				fx = !resolvedVer.IsEmpty ?
					new FxDefinition(fxRef.Name, DepsJson.Join(packDir, resolvedVer.ToString()), oldestRequestedVersion, resolvedVer.ToString(), true) :
					ResolveClosest(fxRef, oldestRequestedVersion, packDir, versions);
			}
			if (fx is null || !FxVersion.TryParse(fx.FoundVersion, out var foundVersion) || GetReferencePackDirectory(fx.Directory, foundVersion) is not string refDir)
				return null;
			return new FxDefinition(fx.Name, refDir, fx.RequestedVersion, fx.FoundVersion, fx.IsRollForwardMatch, isReferencePack: true);
		}

		// The ref/<tfm>/ directory of a reference pack version: ref/net<major>.<minor>/, else the only directory in ref/
		// (eg. ref/netcoreapp3.1/)
		static string? GetReferencePackDirectory(string versionDir, FxVersion version) {
			var refDir = DepsJson.Join(versionDir, "ref");
			var tfmDir = DepsJson.Join(refDir, "net" + version.Major.ToString(System.Globalization.CultureInfo.InvariantCulture) + "." + version.Minor.ToString(System.Globalization.CultureInfo.InvariantCulture));
			if (Directory.Exists(tfmDir))
				return tfmDir;
			var names = GetDirectoryNames(refDir);
			return names.Count == 1 ? DepsJson.Join(refDir, names[0]) : null;
		}

		// No version matches the roll forward policy (the host fails). Use the lowest higher release
		// version (a newer runtime runs most old code), else the highest version.
		List<FxVersion> GetVersionsWithDepsJson(string fxDir, string depsFileName) {
			var key = fxDir + "\0" + depsFileName;
			if (versionsWithDepsJson.TryGetValue(key, out var versions))
				return versions;
			versions = GetVersions(fxDir);
			allVersions[fxDir] = [.. versions];
			versions.RemoveAll(a => !File2.Exists(DepsJson.Join(DepsJson.Join(fxDir, a.ToString()), depsFileName)));
			versionsWithDepsJson.Add(key, versions);
			return versions;
		}

		static FxDefinition? ResolveClosest(FxReference fxRef, string oldestRequestedVersion, string fxDir, List<FxVersion> versions) {
			if (versions.Count == 0)
				return null;
			// The lowest higher version (release versions first), then its latest patch
			var best = FxVersion.Empty;
			for (int pass = 0; pass < 2 && best.IsEmpty; pass++) {
				bool releaseOnly = pass == 0;
				foreach (var ver in versions) {
					if (releaseOnly && ver.IsPrerelease)
						continue;
					if (ver >= fxRef.Version && (best.IsEmpty || ver < best))
						best = ver;
				}
			}
			if (!best.IsEmpty && !best.IsPrerelease) {
				foreach (var ver in versions) {
					if (!ver.IsPrerelease && ver.Major == best.Major && ver.Minor == best.Minor && ver > best)
						best = ver;
				}
			}
			if (best.IsEmpty) {
				foreach (var ver in versions) {
					if (best.IsEmpty || ver > best)
						best = ver;
				}
			}
			return new FxDefinition(fxRef.Name, DepsJson.Join(fxDir, best.ToString()), oldestRequestedVersion, best.ToString(), false);
		}

		List<FxVersion> GetVersions(string fxDir, bool useDisabledVersions = true) {
			var versions = new List<FxVersion>();
			foreach (var name in GetDirectoryNames(fxDir)) {
				if (!FxVersion.TryParse(name, out var ver))
					continue;
				if (useDisabledVersions && Array.IndexOf(settings.DisabledVersions, name) >= 0)
					continue;
				versions.Add(ver);
			}
			return versions;
		}

		internal static List<string> GetDirectoryNames(string dir) {
			var list = new List<string>();
			try {
				if (!Directory.Exists(dir))
					return list;
				foreach (var d in new DirectoryInfo(dir).GetDirectories())
					list.Add(d.Name);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) {
			}
			return list;
		}

		static FxVersion SearchForBestFrameworkMatchWithoutRollToLatestPatch(List<FxVersion> versions, FxReference fxRef, bool releaseOnly) {
			var best = FxVersion.Empty;
			if (fxRef.CompatibilityRange >= VersionCompatibilityRange.Patch) {
				bool rollToHighestVersion = fxRef.CompatibilityRange != VersionCompatibilityRange.Patch && fxRef.RollToHighestVersion;
				foreach (var ver in versions) {
					if ((!releaseOnly || !ver.IsPrerelease) && ver >= fxRef.Version) {
						if (!fxRef.IsCompatibleWithHigherVersion(ver))
							continue;
						best = best.IsEmpty ? ver : (rollToHighestVersion ? FxVersion.Max(best, ver) : FxVersion.Min(best, ver));
					}
				}
			}
			return best;
		}

		static FxVersion AutomaticRollToLatestPatch(List<FxVersion> versions, FxReference fxRef, FxVersion startWithVersion, bool releaseOnly) {
			var best = startWithVersion;
			if (fxRef.CompatibilityRange >= VersionCompatibilityRange.Patch && !best.IsPrerelease) {
				var applyPatchFromVersion = startWithVersion;
				if (applyPatchFromVersion.IsEmpty)
					applyPatchFromVersion = fxRef.Version;
				foreach (var ver in versions) {
					if ((!releaseOnly || !ver.IsPrerelease) &&
						(fxRef.ApplyPatches || ver.Patch == applyPatchFromVersion.Patch) &&
						ver >= applyPatchFromVersion &&
						ver.Major == applyPatchFromVersion.Major &&
						ver.Minor == applyPatchFromVersion.Minor) {
						best = FxVersion.Max(ver, best);
					}
				}
			}
			return best;
		}

		static FxVersion SearchForBestFrameworkMatch(List<FxVersion> versions, FxReference fxRef, bool releaseOnly) {
			var best = SearchForBestFrameworkMatchWithoutRollToLatestPatch(versions, fxRef, releaseOnly);
			if (!best.IsEmpty)
				best = AutomaticRollToLatestPatch(versions, fxRef, best, releaseOnly);
			return best;
		}

		internal static FxVersion ResolveFrameworkReferenceFromVersionList(List<FxVersion> versions, FxReference fxRef) {
			if (fxRef.PreferRelease) {
				var bestReleaseOnly = SearchForBestFrameworkMatch(versions, fxRef, releaseOnly: true);
				if (!bestReleaseOnly.IsEmpty)
					return bestReleaseOnly;
			}
			return SearchForBestFrameworkMatch(versions, fxRef, releaseOnly: false);
		}
	}
}
