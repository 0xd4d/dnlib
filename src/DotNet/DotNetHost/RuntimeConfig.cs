// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace dnlib.DotNet.DotNetHost {
	// Same order as the host: from most restrictive to least restrictive
	enum VersionCompatibilityRange {
		Exact,
		Patch,
		Minor,
		Major,
	}

	/// <summary>
	/// A framework reference in a runtimeconfig.json file
	/// </summary>
	sealed class FxReference {
		public string Name = string.Empty;
		public string VersionString = string.Empty;
		public FxVersion Version = FxVersion.Empty;
		public VersionCompatibilityRange CompatibilityRange = VersionCompatibilityRange.Minor;
		public bool RollToHighestVersion;
		public bool PreferRelease;
		// The legacy applyPatches setting (.NET 12's host removed it and rollForwardOnNoCandidateFx, the hosts that
		// people run still read them: dnlib reads them like the .NET 10 host)
		public bool ApplyPatches = true;

		public FxReference Clone() => (FxReference)MemberwiseClone();

		public void SetVersion(string version) {
			VersionString = version;
			FxVersion.TryParse(version, out Version);
		}

		public void SetRollForward(DotNetRollForward value) {
			switch (value) {
			case DotNetRollForward.Disable:
				CompatibilityRange = VersionCompatibilityRange.Exact;
				RollToHighestVersion = false;
				break;
			case DotNetRollForward.LatestPatch:
				CompatibilityRange = VersionCompatibilityRange.Patch;
				RollToHighestVersion = false;
				break;
			case DotNetRollForward.Minor:
				CompatibilityRange = VersionCompatibilityRange.Minor;
				RollToHighestVersion = false;
				break;
			case DotNetRollForward.LatestMinor:
				CompatibilityRange = VersionCompatibilityRange.Minor;
				RollToHighestVersion = true;
				break;
			case DotNetRollForward.Major:
				CompatibilityRange = VersionCompatibilityRange.Major;
				RollToHighestVersion = false;
				break;
			case DotNetRollForward.LatestMajor:
				CompatibilityRange = VersionCompatibilityRange.Major;
				RollToHighestVersion = true;
				break;
			}
		}

		public bool IsCompatibleWithHigherVersion(FxVersion higherVersion) {
			if (Version == higherVersion)
				return true;
			if (Version.Major != higherVersion.Major && CompatibilityRange < VersionCompatibilityRange.Major)
				return false;
			if (Version.Minor != higherVersion.Minor && CompatibilityRange < VersionCompatibilityRange.Minor)
				return false;
			if (Version.Patch != higherVersion.Patch && CompatibilityRange == VersionCompatibilityRange.Patch && !ApplyPatches)
				return false;
			// A pre-release version can still roll to another pre-release with LatestPatch and applyPatches=false
			if (CompatibilityRange == VersionCompatibilityRange.Exact)
				return false;
			return true;
		}

		public void MergeRollForwardSettingsFrom(FxReference from) {
			if (from.CompatibilityRange < CompatibilityRange)
				CompatibilityRange = from.CompatibilityRange;
			if (from.RollToHighestVersion)
				RollToHighestVersion = true;
			if (!from.ApplyPatches)
				ApplyPatches = false;
			if (from.PreferRelease)
				PreferRelease = true;
		}

		// The host compares the version strings: two references whose versions only differ in the build metadata
		// ("+abc") replace each other until the retry limit. dnlib compares the versions (the build is ignored).
		public bool SameAs(FxReference other) =>
			StringComparer.Ordinal.Equals(Name, other.Name) &&
			Version == other.Version &&
			CompatibilityRange == other.CompatibilityRange &&
			RollToHighestVersion == other.RollToHighestVersion &&
			ApplyPatches == other.ApplyPatches &&
			PreferRelease == other.PreferRelease;
	}

	/// <summary>
	/// Settings the host reads from the environment and the command line
	/// </summary>
	sealed class HostSettings {
		// An override (the host's --roll-forward), it wins over DOTNET_ROLL_FORWARD and the runtimeconfig.json files
		public DotNetRollForward? OverrideRollForward;
		public bool? RollForwardToPrerelease;
		public bool UseEnvironmentVariables = true;
		public Func<string, string?>? EnvironmentVariables;
		public HostTestHooks? TestHooks;
		public string[] DisabledVersions = Array2.Empty<string>();

		public string? GetEnvironmentVariable(string name) {
			if (!UseEnvironmentVariables)
				return null;
			try {
				var value = EnvironmentVariables is not null ? EnvironmentVariables(name) : Environment.GetEnvironmentVariable(name);
				return String2.IsNullOrEmpty(value) ? null : value;
			}
			catch (System.Security.SecurityException) {
				return null;
			}
		}
	}

	/// <summary>
	/// A runtimeconfig.json file (and runtimeconfig.dev.json)
	/// </summary>
	sealed class RuntimeConfig {
		internal const int MaxFrameworkReferences = 16;

		public readonly string Path;
		public bool Exists;
		public bool IsValid;
		public bool IsFrameworkDependent;
		public readonly List<FxReference> Frameworks = new List<FxReference>();
		public readonly List<FxReference> IncludedFrameworks = new List<FxReference>();
		public readonly List<string> ProbePaths = new List<string>();
		public readonly Dictionary<string, string> Properties = new Dictionary<string, string>(StringComparer.Ordinal);
		public string? Tfm;

		// The .NET 10 host's order (.NET 12 removed rollForwardOnNoCandidateFx and applyPatches), the last one wins:
		// 0) the defaults (Minor, applyPatches=true)
		// 1) DOTNET_ROLL_FORWARD_ON_NO_CANDIDATE_FX
		// 2) "runtimeOptions" (dev config first, then the config)
		// 3) the framework reference
		// 4) DOTNET_ROLL_FORWARD
		// 5) the override (the host's --roll-forward)
		DotNetRollForward defaultRollForward = DotNetRollForward.Minor;
		bool defaultApplyPatches = true;
		SpecifiedSettings specifiedSettings;
		readonly bool rollForwardToPrerelease;
		readonly HostSettings settings;

		// rollForward can't be used with rollForwardOnNoCandidateFx or applyPatches in a config (and its dev config)
		[Flags]
		enum SpecifiedSettings {
			None = 0,
			RollForward = 1,
			RollForwardOnNoCandidateFxOrApplyPatches = 2,
		}

		bool MarkSpecifiedSetting(SpecifiedSettings setting) {
			if ((specifiedSettings & ~setting) != 0)
				return false;
			specifiedSettings |= setting;
			return true;
		}

		// The host's roll_fwd_on_no_candidate_fx_to_roll_forward(): 0 is LatestPatch, 1 Minor, 2 Major, other values
		// assert and are Disable in a release build
		static DotNetRollForward RollForwardOnNoCandidateFxToRollForward(int value) => value switch {
			0 => DotNetRollForward.LatestPatch,
			1 => DotNetRollForward.Minor,
			2 => DotNetRollForward.Major,
			_ => DotNetRollForward.Disable,
		};

		// rollForwardOnNoCandidateFx: null (the value is ignored) if it's not an integer that fits in an int
		static DotNetRollForward? GetRollForwardOnNoCandidateFx(JsonValue value) =>
			value.NumberText is string text && TryParseInt(text, out int n) ? RollForwardOnNoCandidateFxToRollForward(n) : null;

		// An optional sign and decimal digits (also whitespace around them) that fit in an int
		static bool TryParseInt(string s, out int value) =>
			int.TryParse(s, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

		RuntimeConfig(string path, HostSettings settings) {
			Path = path;
			this.settings = settings;
			// 1) DOTNET_ROLL_FORWARD_ON_NO_CANDIDATE_FX
			var noCandidateFx = settings.GetEnvironmentVariable("DOTNET_ROLL_FORWARD_ON_NO_CANDIDATE_FX");
			if (noCandidateFx is not null && TryParseInt(noCandidateFx, out int noCandidateFxValue))
				defaultRollForward = RollForwardOnNoCandidateFxToRollForward(noCandidateFxValue);
			if (settings.RollForwardToPrerelease is bool b)
				rollForwardToPrerelease = b;
			else {
				var env = settings.GetEnvironmentVariable("DOTNET_ROLL_FORWARD_TO_PRERELEASE");
				rollForwardToPrerelease = env is not null && TryParseInt(env, out int prerelease) && prerelease == 1;
			}
		}

		/// <summary>
		/// A runtime config that only has these framework references (a library has no runtimeconfig.json)
		/// </summary>
		public static RuntimeConfig CreateFrameworkDependent(HostSettings settings, IEnumerable<KeyValuePair<string, string>> frameworks, DotNetRollForward rollForward) {
			var config = new RuntimeConfig(string.Empty, settings);
			config.Exists = true;
			config.IsValid = true;
			config.IsFrameworkDependent = true;
			var effectiveRollForward = settings.OverrideRollForward ?? rollForward;
			foreach (var kv in frameworks) {
				var fx = new FxReference { Name = kv.Key };
				fx.SetVersion(kv.Value);
				if (!fx.Version.IsPrerelease && !config.rollForwardToPrerelease)
					fx.PreferRelease = true;
				fx.SetRollForward(effectiveRollForward);
				config.Frameworks.Add(fx);
			}
			return config;
		}

		// A config with one framework reference (Microsoft.NETCore.App of a framework that isn't installed)
		public static RuntimeConfig CreateFrameworkDependent(HostSettings settings, FxReference fxRef) {
			var config = new RuntimeConfig(string.Empty, settings);
			config.Exists = true;
			config.IsValid = true;
			config.IsFrameworkDependent = true;
			config.Frameworks.Add(fxRef);
			return config;
		}

		public static RuntimeConfig Read(string path, string devPath, HostSettings settings, JsonReadBudget? budget = null) {
			var config = new RuntimeConfig(path, settings);
			config.IsValid = config.Parse(devPath, budget);
			return config;
		}

		bool Parse(string devPath, JsonReadBudget? budget) {
			// The dev config is parsed first, its configProperties win. An invalid dev config is ignored.
			if (File2.Exists(devPath)) {
				var dev = JsonReader.TryReadFile(devPath, budget);
				if (dev?["runtimeOptions"] is JsonValue devOpts)
					ParseOptions(devOpts);
			}
			if (!File2.Exists(Path))
				return true;  // Not existing is not an error
			Exists = true;
			var json = JsonReader.TryReadFile(Path, budget);
			if (json is null)
				return false;
			if (json["runtimeOptions"] is JsonValue opts)
				return ParseOptions(opts);
			return false;
		}

		bool ParseOptions(JsonValue opts) {
			if (opts.Kind == JsonKind.Null)
				return true;
			if (!opts.IsObject)
				return false;

			if (opts["configProperties"] is JsonValue props && props.IsObject) {
				foreach (var kv in props.Members) {
					var name = JsonValue.CString(kv.Key);
					if (Properties.ContainsKey(name))
						continue;
					// The host serializes a value that isn't a string (eg. [true] is "[true]", it's not "true")
					Properties[name] = kv.Value.IsString ? kv.Value.String! : kv.Value.ToJsonText();
				}
			}

			if (opts["additionalProbingPaths"] is JsonValue probePaths) {
				if (probePaths.IsString)
					ProbePaths.Insert(0, probePaths.String!);
				else if (probePaths.IsArray) {
					var list = new List<string>(probePaths.Elements.Count);
					foreach (var elem in probePaths.Elements) {
						if (elem.String is not string s)
							return false;
						list.Add(s);
					}
					ProbePaths.InsertRange(0, list);
				}
				else
					return false;
			}

			// 2) "runtimeOptions"
			if (opts["rollForward"] is JsonValue rollForward) {
				if (!TryParseRollForward(rollForward.String, out var val))
					return false;
				defaultRollForward = val;
				if (!MarkSpecifiedSetting(SpecifiedSettings.RollForward))
					return false;
			}
			if (opts["applyPatches"] is JsonValue applyPatches) {
				// The host's GetBool(): only true is true
				defaultApplyPatches = applyPatches.Kind == JsonKind.True;
				if (!MarkSpecifiedSetting(SpecifiedSettings.RollForwardOnNoCandidateFxOrApplyPatches))
					return false;
			}
			if (opts["rollForwardOnNoCandidateFx"] is JsonValue noCandidateFx) {
				if (GetRollForwardOnNoCandidateFx(noCandidateFx) is DotNetRollForward val)
					defaultRollForward = val;
				if (!MarkSpecifiedSetting(SpecifiedSettings.RollForwardOnNoCandidateFxOrApplyPatches))
					return false;
			}

			if (opts["tfm"] is JsonValue tfm)
				Tfm = tfm.String;

			var framework = opts["framework"];
			var frameworks = opts["frameworks"];
			if (framework is not null || frameworks is not null)
				IsFrameworkDependent = true;

			if (framework is not null) {
				if (!ParseFramework(framework, nameAndVersionOnly: false, out var fx))
					return false;
				Frameworks.Add(fx);
			}

			if (frameworks is not null) {
				if (!ReadFrameworkArray(frameworks, nameAndVersionOnly: false, Frameworks))
					return false;
			}

			if (opts["includedFrameworks"] is JsonValue included) {
				if (IsFrameworkDependent)
					return false;
				if (!ReadFrameworkArray(included, nameAndVersionOnly: true, IncludedFrameworks))
					return false;
			}

			return true;
		}

		internal static bool TryParseRollForward(string? value, out DotNetRollForward rollForward) {
			rollForward = DotNetRollForward.Minor;
			if (value is null)
				return false;
			foreach (DotNetRollForward v in new[] { DotNetRollForward.Disable, DotNetRollForward.LatestPatch, DotNetRollForward.Minor,
					DotNetRollForward.LatestMinor, DotNetRollForward.Major, DotNetRollForward.LatestMajor }) {
				if (StringComparer.OrdinalIgnoreCase.Equals(v.ToString(), value)) {
					rollForward = v;
					return true;
				}
			}
			return false;
		}

		bool ParseFramework(JsonValue fxObj, bool nameAndVersionOnly, out FxReference fx) {
			fx = new FxReference();
			if (fxObj.GetString("name") is not string name)
				return false;
			fx.Name = name;
			if (fxObj.GetString("version") is not string version)
				return false;
			fx.SetVersion(version);
			// The host asserts that a framework version is valid but doesn't check it in a release build. An invalid
			// version (eg. "8.0") is empty (-1.-1.-1): no version matches it (unless the roll forward is Major) and
			// the host fails, dnlib uses the closest installed version (the oldest one).
			if (nameAndVersionOnly)
				return true;

			// A release version prefers release versions unless rollForwardToPrerelease is set
			if (!fx.Version.IsPrerelease && !rollForwardToPrerelease)
				fx.PreferRelease = true;

			// 0) to 2)
			fx.SetRollForward(defaultRollForward);
			fx.ApplyPatches = defaultApplyPatches;
			// 3) the framework reference
			if (fxObj["rollForward"] is JsonValue rollForward) {
				if (!TryParseRollForward(rollForward.String, out var val))
					return false;
				fx.SetRollForward(val);
				if (!MarkSpecifiedSetting(SpecifiedSettings.RollForward))
					return false;
			}
			if (fxObj["applyPatches"] is JsonValue applyPatches) {
				fx.ApplyPatches = applyPatches.Kind == JsonKind.True;
				if (!MarkSpecifiedSetting(SpecifiedSettings.RollForwardOnNoCandidateFxOrApplyPatches))
					return false;
			}
			if (fxObj["rollForwardOnNoCandidateFx"] is JsonValue noCandidateFx) {
				if (GetRollForwardOnNoCandidateFx(noCandidateFx) is DotNetRollForward val)
					fx.SetRollForward(val);
				if (!MarkSpecifiedSetting(SpecifiedSettings.RollForwardOnNoCandidateFxOrApplyPatches))
					return false;
			}
			// 4) DOTNET_ROLL_FORWARD
			var env = settings.GetEnvironmentVariable("DOTNET_ROLL_FORWARD");
			if (env is not null) {
				if (!TryParseRollForward(env, out var envValue))
					return false;
				fx.SetRollForward(envValue);
			}
			// 5) the override
			if (settings.OverrideRollForward is DotNetRollForward overrideValue)
				fx.SetRollForward(overrideValue);
			return true;
		}

		bool ReadFrameworkArray(JsonValue array, bool nameAndVersionOnly, List<FxReference> result) {
			if (!array.IsArray)
				return false;
			var names = new HashSet<string>(StringComparer.Ordinal);
			foreach (var item in result)
				names.Add(item.Name);
			foreach (var fxJson in array.Elements) {
				if (!ParseFramework(fxJson, nameAndVersionOnly, out var fx))
					return false;
				if (!names.Add(fx.Name))
					return false;
				// Real apps reference at most 3 frameworks, the rest is ignored (each one is resolved and read)
				if (result.Count < MaxFrameworkReferences)
					result.Add(fx);
			}
			return true;
		}
	}
}
