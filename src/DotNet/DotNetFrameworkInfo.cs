// dnlib: See LICENSE.txt for more info

namespace dnlib.DotNet {
	/// <summary>
	/// A framework that a <see cref="DotNetAssemblyResolver"/> uses
	/// </summary>
	public sealed class DotNetFrameworkInfo {
		/// <summary>
		/// Name, eg. <c>Microsoft.NETCore.App</c>
		/// </summary>
		public string Name { get; }

		/// <summary>
		/// The lowest version that was requested, eg. <c>8.0.0</c>
		/// </summary>
		public string RequestedVersion { get; }

		/// <summary>
		/// The version that was found, eg. <c>8.0.11</c>. It's a string (a directory name), not a <see cref="System.Version"/>:
		/// a SemVer version can have a pre-release part, eg. <c>11.0.0-rc.3.25603.106</c>.
		/// </summary>
		public string Version { get; }

		/// <summary>
		/// The framework's directory (a reference pack's <c>ref/&lt;tfm&gt;</c> directory if <see cref="IsReferencePack"/> is <c>true</c>)
		/// </summary>
		public string Directory { get; }

		/// <summary>
		/// <c>true</c> if it's a reference pack of the .NET SDK (<see cref="DotNetAssemblyResolverOptions.UseReferencePacks"/>)
		/// and not the runtime's framework
		/// </summary>
		public bool IsReferencePack { get; }

		/// <summary>
		/// <c>true</c> if the version matches the roll forward settings, <c>false</c> if no installed version matches
		/// them and dnlib uses the closest version, or if two references to the framework aren't compatible (eg. 8.0.0
		/// and 9.0.0 with roll forward Minor) and dnlib uses the higher one (the .NET host fails to start the app)
		/// </summary>
		public bool IsRollForwardMatch { get; }

		internal DotNetFrameworkInfo(string name, string requestedVersion, string version, string directory, bool isReferencePack, bool isRollForwardMatch) {
			Name = name;
			RequestedVersion = requestedVersion;
			Version = version;
			Directory = directory;
			IsReferencePack = isReferencePack;
			IsRollForwardMatch = isRollForwardMatch;
		}

		/// <inheritdoc/>
		public override string ToString() => $"{Name} {Version}";
	}
}
