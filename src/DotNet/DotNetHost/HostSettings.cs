// dnlib: See LICENSE.txt for more info

using System;

namespace dnlib.DotNet.DotNetHost {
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
}
