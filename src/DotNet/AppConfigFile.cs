// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using dnlib.IO;

namespace dnlib.DotNet {
	/// <summary>
	/// The assembly binding settings of a .NET Framework application configuration file (<c>app.exe.config</c>):
	/// the private paths (<c>&lt;probing&gt;</c>), the version redirects (<c>&lt;bindingRedirect&gt;</c>) and the
	/// locations of assemblies (<c>&lt;codeBase&gt;</c>). An instance is never changed after it's been created.
	/// The rules are the ones of .NET Framework 4.8 (see the tests in ClrAppConfigBindingRuleTests).
	/// </summary>
	sealed class AppConfigFile {
		const string AsmV1Namespace = "urn:schemas-microsoft-com:asm.v1";

		// Real files are a few KiB, and IIS doesn't read a web.config file that is bigger than 250 KiB (its default
		// limit). A hostile file can't have more elements (work for every resolved reference) than this size allows.
		const long MaxFileSize = 1024 * 1024;

		/// <summary>
		/// <c>processorArchitecture</c> of an assembly for any CPU
		/// </summary>
		public const string Msil = "msil";
		/// <summary>
		/// <c>processorArchitecture</c> of an assembly that only a 64-bit (x64) process loads
		/// </summary>
		public const string Amd64 = "amd64";
		/// <summary>
		/// <c>processorArchitecture</c> of an assembly that only a 32-bit (x86) process loads
		/// </summary>
		public const string X86 = "x86";

		/// <summary>
		/// A file without any settings
		/// </summary>
		public static readonly AppConfigFile Empty = new AppConfigFile();

		readonly List<string> privatePaths = new List<string>();
		// Key is the simple name of the assembly, then its culture and public key token (GetIdentityKey())
		readonly Dictionary<string, Dictionary<string, DependentAssembly>> dependentAssemblies = new Dictionary<string, Dictionary<string, DependentAssembly>>(StringComparer.OrdinalIgnoreCase);

		// All <dependentAssembly> elements of one assembly (same name, culture and public key token)
		sealed class DependentAssembly {
			// The elements in file order, null after Freeze()
			List<DependentAssemblyElement>? elements = new List<DependentAssemblyElement>();
			// The elements that a 64-bit and a 32-bit process use
			DependentAssemblyView view64 = DependentAssemblyView.Empty;
			DependentAssemblyView view32 = DependentAssemblyView.Empty;

			public void Add(DependentAssemblyElement element) => elements!.Add(element);

			public void Freeze() {
				var all = elements;
				if (all is null)
					return;
				elements = null;
				view64 = new DependentAssemblyView(all, Amd64);
				// Most files have no element with a processorArchitecture
				view32 = all.TrueForAll(a => a.Architecture is null) ? view64 : new DependentAssemblyView(all, X86);
			}

			public DependentAssemblyView GetView(bool is64BitProcess) => is64BitProcess ? view64 : view32;
		}

		// A <dependentAssembly>
		sealed class DependentAssemblyElement {
			// The processorArchitecture of its <assemblyIdentity> (Msil, Amd64, X86) or null if it has none
			public string? Architecture;
			public readonly List<BindingRedirect> Redirects = new List<BindingRedirect>();
			public readonly List<CodeBase> CodeBases = new List<CodeBase>();
		}

		// The <dependentAssembly> elements of an assembly that a process uses: the ones without a processorArchitecture,
		// the ones for any CPU, and the ones for the CPU of the process. Like in the CLR, the first element in the
		// file with a redirect of a version (or with a <codeBase> of it) is used.
		sealed class DependentAssemblyView {
			public static readonly DependentAssemblyView Empty = new DependentAssemblyView(new List<DependentAssemblyElement>(), Amd64);

			public readonly List<CodeBase> CodeBases = new List<CodeBase>();

			// The redirects as version ranges that don't overlap: range i starts at rangeStarts[i] and ends before
			// rangeStarts[i + 1], its versions are redirected by rangeRedirects[i] (null if they aren't redirected).
			// A file can have thousands of redirects of one assembly and every Resolve() call needs the redirect.
			readonly ulong[] rangeStarts = Array2.Empty<ulong>();
			readonly BindingRedirect?[] rangeRedirects = Array2.Empty<BindingRedirect?>();

			public DependentAssemblyView(List<DependentAssemblyElement> elements, string processArchitecture) {
				var redirects = new List<BindingRedirect>();
				foreach (var element in elements) {
					if (element.Architecture is not null && element.Architecture != Msil && element.Architecture != processArchitecture)
						continue;
					CodeBases.AddRange(element.CodeBases);
					// A redirect whose lowest version is greater than its highest version has no versions
					foreach (var redirect in element.Redirects) {
						if (redirect.OldLowest <= redirect.OldHighest)
							redirects.Add(redirect);
					}
				}
				if (redirects.Count == 0)
					return;

				var starts = new List<ulong>(redirects.Count * 2);
				foreach (var redirect in redirects) {
					starts.Add(redirect.OldLowest);
					if (redirect.OldHighest != ulong.MaxValue)
						starts.Add(redirect.OldHighest + 1);
				}
				starts.Sort();
				int count = 0;
				for (int i = 0; i < starts.Count; i++) {
					if (i == 0 || starts[i] != starts[i - 1])
						starts[count++] = starts[i];
				}
				starts.RemoveRange(count, starts.Count - count);

				// The first redirect in the file that has a version is that version's redirect. All versions of a
				// range have the same redirects (every redirect starts and ends at a range start).
				var byLowest = new int[redirects.Count];
				for (int i = 0; i < byLowest.Length; i++)
					byLowest[i] = i;
				Array.Sort(byLowest, (a, b) => redirects[a].OldLowest.CompareTo(redirects[b].OldLowest));
				// The redirects that start at or before the current range, by file order. One that has ended is
				// removed when it's the first one.
				var active = new SortedDictionary<int, ulong>();
				var rangeRedirects = new BindingRedirect?[starts.Count];
				int next = 0;
				for (int i = 0; i < starts.Count; i++) {
					ulong start = starts[i];
					for (; next < byLowest.Length && redirects[byLowest[next]].OldLowest <= start; next++)
						active[byLowest[next]] = redirects[byLowest[next]].OldHighest;
					while (active.Count != 0) {
						int first = -1;
						ulong highest = 0;
						foreach (var kv in active) {
							first = kv.Key;
							highest = kv.Value;
							break;
						}
						if (highest >= start) {
							rangeRedirects[i] = redirects[first];
							break;
						}
						active.Remove(first);
					}
				}
				rangeStarts = starts.ToArray();
				this.rangeRedirects = rangeRedirects;
			}

			public BindingRedirect? GetRedirect(ulong version) {
				int index = Array.BinarySearch(rangeStarts, version);
				if (index < 0)
					index = ~index - 1;
				return index < 0 ? null : rangeRedirects[index];
			}
		}

		sealed class BindingRedirect {
			public readonly ulong OldLowest;
			public readonly ulong OldHighest;
			public readonly Version NewVersion;
			// The processorArchitecture of its <dependentAssembly> or null
			public string? Architecture;

			public BindingRedirect(ulong oldLowest, ulong oldHighest, Version newVersion) {
				OldLowest = oldLowest;
				OldHighest = oldHighest;
				NewVersion = newVersion;
			}
		}

		sealed class CodeBase {
			public readonly Version? Version;
			public readonly string Href;
			// The processorArchitecture of its <dependentAssembly> or null
			public string? Architecture;

			public CodeBase(Version? version, string href) {
				Version = version;
				Href = href;
			}
		}

		AppConfigFile() {
		}

		/// <summary>
		/// <c>false</c> if <c>&lt;supportPortability PKT="7cec85d7bea7798e" enable="false"/&gt;</c> turns the redirect of
		/// references to Silverlight platform assemblies off (see <see cref="FrameworkRetarget"/>)
		/// </summary>
		public bool SupportsPlatformPortability { get; private set; } = true;

		/// <summary>
		/// <c>false</c> if <c>&lt;supportPortability PKT="31bf3856ad364e35" enable="false"/&gt;</c> turns the redirect of
		/// references to Silverlight library assemblies off (see <see cref="FrameworkRetarget"/>)
		/// </summary>
		public bool SupportsLibraryPortability { get; private set; } = true;

		/// <summary>
		/// The paths of the first <c>&lt;probing privatePath="..."&gt;</c> element: not empty, in file order, every
		/// path once, and as they're written in the file (they're relative to the application's directory)
		/// </summary>
		public IList<string> PrivatePaths => privatePaths;

		/// <summary>
		/// Reads a file. A file that doesn't exist, that can't be read or parsed, or that is too big has no settings.
		/// </summary>
		/// <param name="fileName">The file</param>
		/// <param name="runtimeVersion">The version of the CLR that runs the application (eg. <c>v4.0.30319</c>): an
		/// <c>&lt;assemblyBinding appliesTo="..."&gt;</c> of another version is ignored</param>
		/// <returns>The settings, never <c>null</c></returns>
		public static AppConfigFile Load(string fileName, string runtimeVersion) {
			try {
				// An empty file has no settings, and a FIFO (its size is 0) would block the open
				if (!File2.Exists(fileName) || !RegularFile.HasData(fileName))
					return Empty;
				var config = new AppConfigFile();
				using (var xmlStream = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.Read)) {
					if (xmlStream.Length > MaxFileSize)
						return Empty;
					// A file with a DTD isn't read (the default setting). Nothing else is opened.
					var settings = new XmlReaderSettings { XmlResolver = null, CloseInput = false };
					using (var reader = XmlReader.Create(xmlStream, settings))
						config.Read(reader, runtimeVersion);
				}
				foreach (var byIdentity in config.dependentAssemblies.Values) {
					foreach (var info in byIdentity.Values)
						info.Freeze();
				}
				return config;
			}
			catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is XmlException || ex is UnauthorizedAccessException ||
				ex is NotSupportedException || ex is System.Security.SecurityException) {
				return Empty;
			}
		}

		// The elements are read one by one, there's no tree of the file in memory (a file can be 1 MiB of nested
		// elements). The CLR only reads <configuration><runtime><assemblyBinding xmlns="urn:schemas-microsoft-com:asm.v1">
		// and the <probing> and <dependentAssembly> elements in it: an element without the XML namespace or somewhere
		// else in the file is ignored.
		void Read(XmlReader reader, string runtimeVersion) {
			bool inConfiguration = false, inRuntime = false, inAssemblyBinding = false;
			bool hasProbing = false;
			// The <dependentAssembly> that's being read (null if there's none), it's added when it ends
			PendingDependentAssembly? current = null;
			while (reader.Read()) {
				if (reader.NodeType != XmlNodeType.Element)
					continue;
				int depth = reader.Depth;
				// A new element ends the elements at its depth and all their children
				if (depth <= 3) {
					Add(current);
					current = null;
				}
				if (depth <= 2)
					inAssemblyBinding = false;
				if (depth <= 1)
					inRuntime = false;
				if (depth == 0)
					inConfiguration = false;

				var name = reader.LocalName;
				var ns = reader.NamespaceURI;
				switch (depth) {
				case 0:
					inConfiguration = name == "configuration" && ns.Length == 0;
					break;
				case 1:
					inRuntime = inConfiguration && name == "runtime" && ns.Length == 0;
					break;
				case 2:
					if (inRuntime && name == "assemblyBinding" && ns == AsmV1Namespace) {
						// The settings of one CLR version (an empty value is no version's)
						var appliesTo = reader.GetAttribute("appliesTo");
						inAssemblyBinding = appliesTo is null || appliesTo.Trim().Equals(runtimeVersion, StringComparison.OrdinalIgnoreCase);
					}
					break;
				case 3:
					if (!inAssemblyBinding || ns != AsmV1Namespace)
						break;
					if (name == "dependentAssembly")
						current = new PendingDependentAssembly();
					else if (name == "supportPortability") {
						var enable = reader.GetAttribute("enable");
						bool? isEnabled = "true".Equals(enable, StringComparison.OrdinalIgnoreCase) ? true : "false".Equals(enable, StringComparison.OrdinalIgnoreCase) ? false : (bool?)null;
						var pkt = reader.GetAttribute("PKT");
						if (isEnabled is bool value && pkt is not null) {
							if (pkt.Equals("7cec85d7bea7798e", StringComparison.OrdinalIgnoreCase))
								SupportsPlatformPortability = value;
							else if (pkt.Equals("31bf3856ad364e35", StringComparison.OrdinalIgnoreCase))
								SupportsLibraryPortability = value;
						}
					}
					else if (name == "probing" && !hasProbing) {
						// Only the first <probing> with a path is used
						var privatePath = reader.GetAttribute("privatePath");
						if (!String2.IsNullOrEmpty(privatePath)) {
							hasProbing = true;
							ReadProbing(privatePath);
						}
					}
					break;
				case 4:
					if (current is null || ns != AsmV1Namespace)
						break;
					if (name == "assemblyIdentity")
						ReadAssemblyIdentity(reader, current);
					else if (name == "bindingRedirect")
						ReadBindingRedirect(reader, current.Element);
					else if (name == "codeBase")
						ReadCodeBase(reader, current.Element);
					break;
				}
			}
			Add(current);
		}

		// The elements of a <dependentAssembly>. It needs one <assemblyIdentity>, before or after the other elements.
		sealed class PendingDependentAssembly {
			public readonly DependentAssemblyElement Element = new DependentAssemblyElement();
			public int IdentityCount;
			public string? Name;
			public string? IdentityKey;
		}

		void Add(PendingDependentAssembly? pending) {
			// The CLR ignores a <dependentAssembly> with two <assemblyIdentity>
			if (pending is null || pending.IdentityCount != 1 || pending.Name is null || pending.IdentityKey is null)
				return;
			var element = pending.Element;
			if (element.Redirects.Count == 0 && element.CodeBases.Count == 0)
				return;
			foreach (var redirect in element.Redirects)
				redirect.Architecture = element.Architecture;
			foreach (var codeBase in element.CodeBases)
				codeBase.Architecture = element.Architecture;
			if (!dependentAssemblies.TryGetValue(pending.Name, out var byIdentity))
				dependentAssemblies.Add(pending.Name, byIdentity = new Dictionary<string, DependentAssembly>(StringComparer.Ordinal));
			if (!byIdentity.TryGetValue(pending.IdentityKey, out var info))
				byIdentity.Add(pending.IdentityKey, info = new DependentAssembly());
			// All <dependentAssembly> of an assembly are used, in file order
			info.Add(element);
		}

		void ReadProbing(string privatePath) {
			var seenPrivatePaths = new HashSet<string>(StringComparer.Ordinal);
			foreach (var path in privatePath.Split(';')) {
				// Like the CLR, spaces aren't removed: " lib " isn't the directory "lib"
				if (path.Length != 0 && seenPrivatePaths.Add(path))
					privatePaths.Add(path);
			}
		}

		// The name, the culture and the public key token must be the reference's: the CLR doesn't remove spaces
		static void ReadAssemblyIdentity(XmlReader reader, PendingDependentAssembly pending) {
			var name = reader.GetAttribute("name");
			// The CLR ignores an <assemblyIdentity> without a name
			if (String2.IsNullOrEmpty(name))
				return;
			pending.IdentityCount++;
			if (pending.IdentityCount != 1)
				return;
			// The CPU of the assembly: "msil" (any CPU), or the CPU of the processes that can load it. An empty
			// value is no CPU (.NET Framework 4.8 then stops the process: an access violation).
			var architecture = reader.GetAttribute("processorArchitecture")?.ToLowerInvariant();
			if (String2.IsNullOrEmpty(architecture))
				architecture = null;
			else if (architecture != Msil && architecture != Amd64 && architecture != X86)
				return;
			PublicKeyToken? publicKeyToken = null;
			var token = reader.GetAttribute("publicKeyToken");
			if (!String2.IsNullOrEmpty(token) && !token.Equals("null", StringComparison.OrdinalIgnoreCase)) {
				var tokenData = Utils.ParseBytes(token);
				// Not a public key token: it's no assembly's
				if (tokenData is null || tokenData.Length != 8)
					return;
				publicKeyToken = new PublicKeyToken(tokenData);
			}
			pending.Name = name;
			pending.Element.Architecture = architecture;
			pending.IdentityKey = GetIdentityKey(publicKeyToken, GetCulture(reader.GetAttribute("culture")));
		}

		static void ReadBindingRedirect(XmlReader reader, DependentAssemblyElement element) {
			var newVersion = ParseVersion(reader.GetAttribute("newVersion")?.Trim(), allowLeadingZeros: true);
			var oldVersion = reader.GetAttribute("oldVersion") ?? string.Empty;
			Version? lowest, highest;
			int index = oldVersion.IndexOf('-');
			if (index < 0)
				lowest = highest = ParseVersion(oldVersion.Trim(), allowLeadingZeros: false);
			else {
				lowest = ParseVersion(oldVersion.Substring(0, index).Trim(), allowLeadingZeros: true);
				highest = ParseVersion(oldVersion.Substring(index + 1).Trim(), allowLeadingZeros: true);
			}
			if (newVersion is null || lowest is null || highest is null)
				return;
			if (TryGetVersionNumber(lowest, out ulong lowestNumber) && TryGetVersionNumber(highest, out ulong highestNumber))
				element.Redirects.Add(new BindingRedirect(lowestNumber, highestNumber, newVersion));
		}

		static void ReadCodeBase(XmlReader reader, DependentAssemblyElement element) {
			// Like the CLR, spaces aren't removed
			var href = reader.GetAttribute("href");
			if (String2.IsNullOrEmpty(href))
				return;
			element.CodeBases.Add(new CodeBase(ParseVersion(reader.GetAttribute("version"), allowLeadingZeros: false), href));
		}

		// A version in the config file: four numbers from 0 to 65535, like the CLR wants it. It's not a version of an
		// assembly name, where 65535 is "no value": oldVersion="0.0.0.0-65535.65535.65535.65535" is all versions.
		// The CLR reads a number like "01" in a range of versions and in a new version, but a version that isn't a
		// range (oldVersion="1.2.3.4", <codeBase version>) must be written like the version of the reference.
		static Version? ParseVersion(string? s, bool allowLeadingZeros) {
			if (s is null)
				return null;
			var parts = s.Split('.');
			if (parts.Length != 4)
				return null;
			var numbers = new ushort[4];
			for (int i = 0; i < parts.Length; i++) {
				if (!allowLeadingZeros && parts[i].Length > 1 && parts[i][0] == '0')
					return null;
				if (!ushort.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.NumberFormatInfo.InvariantInfo, out numbers[i]))
					return null;
			}
			return new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
		}

		// All four numbers of a version in one number. false if a number isn't 0-65535 (no assembly has that version).
		static bool TryGetVersionNumber(Version version, out ulong number) {
			number = 0;
			if ((uint)version.Major > ushort.MaxValue || (uint)version.Minor > ushort.MaxValue ||
				(uint)version.Build > ushort.MaxValue || (uint)version.Revision > ushort.MaxValue)
				return false;
			number = ((ulong)version.Major << 48) | ((ulong)version.Minor << 32) | ((ulong)version.Build << 16) | (uint)version.Revision;
			return true;
		}

		// An assembly without a culture has the culture "neutral" or no culture
		static string GetCulture(string? culture) {
			culture ??= string.Empty;
			return culture.Equals("neutral", StringComparison.OrdinalIgnoreCase) ? string.Empty : culture;
		}

		static string GetIdentityKey(PublicKeyToken? token, string culture) =>
			culture.ToUpperInvariant() + "\0" + (PublicKeyBase.IsNullOrEmpty2(token) ? string.Empty : token.ToString());

		DependentAssemblyView? GetDependentAssembly(IAssembly assembly, bool is64BitProcess, out bool isStrongNamed) {
			isStrongNamed = false;
			if (dependentAssemblies.Count == 0)
				return null;
			if (!dependentAssemblies.TryGetValue(UTF8String.ToSystemStringOrEmpty(assembly.Name), out var byIdentity))
				return null;
			var token = PublicKeyBase.ToPublicKeyToken(assembly.PublicKeyOrToken);
			isStrongNamed = !PublicKeyBase.IsNullOrEmpty2(token);
			if (!byIdentity.TryGetValue(GetIdentityKey(token, GetCulture(UTF8String.ToSystemStringOrEmpty(assembly.Culture))), out var info))
				return null;
			return info.GetView(is64BitProcess);
		}

		/// <summary>
		/// Gets the version that a reference to a strong named assembly is redirected to. Like in the CLR, the first
		/// <c>&lt;bindingRedirect&gt;</c> with the reference's version is used, the new version isn't redirected again,
		/// and a reference without a public key (token) is never redirected.
		/// </summary>
		/// <param name="assembly">The reference</param>
		/// <param name="is64BitProcess"><c>true</c> if the application is a 64-bit process: a
		/// <c>&lt;dependentAssembly&gt;</c> with a <c>processorArchitecture</c> is only used by processes with that CPU</param>
		/// <param name="architecture">Set to the <c>processorArchitecture</c> of the <c>&lt;dependentAssembly&gt;</c> with the
		/// redirect (<see cref="Msil"/>, <see cref="Amd64"/> or <see cref="X86"/>). It's <c>null</c> if it has none or
		/// if there's no redirect of the reference's version.</param>
		/// <returns>The reference with the new version, or <paramref name="assembly"/> if it's not redirected</returns>
		public IAssembly ApplyBindingRedirect(IAssembly assembly, bool is64BitProcess, out string? architecture) {
			architecture = null;
			var view = GetDependentAssembly(assembly, is64BitProcess, out bool isStrongNamed);
			if (view is null || !isStrongNamed)
				return assembly;
			var version = Utils.CreateVersionWithNoUndefinedValues(assembly.Version);
			if (!TryGetVersionNumber(version, out ulong number))
				return assembly;
			var redirect = view.GetRedirect(number);
			if (redirect is null)
				return assembly;
			architecture = redirect.Architecture;
			if (Utils.CompareTo(version, redirect.NewVersion) == 0)
				return assembly;
			return new AssemblyNameInfo(assembly) { Version = redirect.NewVersion };
		}

		/// <summary>
		/// Gets the <c>href</c> of the <c>&lt;codeBase&gt;</c> elements of an assembly. A strong named assembly has
		/// one for each version. An assembly without a strong name has one, its version isn't used.
		/// </summary>
		/// <param name="assembly">The reference (already redirected)</param>
		/// <param name="matchVersion"><c>true</c> if the <c>&lt;codeBase&gt;</c> that the CLR uses is wanted (the first one
		/// in the file with the reference's version), <c>false</c> if the ones of all versions are wanted (that one is
		/// first)</param>
		/// <param name="is64BitProcess"><c>true</c> if the application is a 64-bit process</param>
		/// <param name="architecture">Set to the <c>processorArchitecture</c> of the <c>&lt;dependentAssembly&gt;</c> with the
		/// <c>&lt;codeBase&gt;</c> that the CLR uses, or <c>null</c> if it has none or if there's no such <c>&lt;codeBase&gt;</c></param>
		/// <returns>The <c>href</c> attributes or <c>null</c> if there are none</returns>
		public List<string>? GetCodeBases(IAssembly assembly, bool matchVersion, bool is64BitProcess, out string? architecture) {
			architecture = null;
			var view = GetDependentAssembly(assembly, is64BitProcess, out bool isStrongNamed);
			if (view is null || view.CodeBases.Count == 0)
				return null;
			var version = Utils.CreateVersionWithNoUndefinedValues(assembly.Version);
			List<string>? hrefs = null;
			List<string>? others = null;
			foreach (var codeBase in view.CodeBases) {
				// The first one of an assembly without a strong name is used, its version is ignored
				if (hrefs is null && (!isStrongNamed || (codeBase.Version is not null && Utils.CompareTo(version, codeBase.Version) == 0))) {
					hrefs = new List<string> { codeBase.Href };
					architecture = codeBase.Architecture;
					if (matchVersion)
						return hrefs;
				}
				else if (!matchVersion)
					(others ??= new List<string>()).Add(codeBase.Href);
			}
			if (hrefs is null)
				return others;
			if (others is not null)
				hrefs.AddRange(others);
			return hrefs;
		}
	}
}
