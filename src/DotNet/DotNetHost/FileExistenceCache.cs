// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;

namespace dnlib.DotNet.DotNetHost {
	/// <summary>
	/// Checks if files exist by listing each existing directory once. A path is checked from the top down, from a
	/// known root (a probe, app or framework directory, or the path's root) to the first part that's missing: a hostile
	/// deps.json with many (or deeply nested) assets that don't exist (each one is looked up in each probe directory)
	/// costs no disk access and nothing is cached for a missing path. A directory that can't be listed is cached, a file
	/// in it (or in a subdirectory) costs a File.Exists() call.
	/// <para>
	/// A path is made full with <see cref="Path.GetFullPath(string)"/>, which removes <c>..</c> from the text. On Linux
	/// and macOS the kernel (the host's stat()) handles <c>..</c> after the directory before it: <c>a/missing/../x.dll</c>
	/// doesn't exist there, and <c>a/link/../x.dll</c> is in the link target's parent. Only a name with <c>..</c> in a
	/// deps.json file and probe paths (additionalProbingPaths) get here; real files don't have such names. Windows
	/// works like this class.
	/// </para>
	/// </summary>
	sealed class FileExistenceCache {
		readonly Dictionary<string, HashSet<string>> listings;
		readonly StringComparer nameComparer;
		readonly StringComparison nameComparison;
		readonly List<string> roots = new List<string>();

		// Tests: the number of directories that the walks have looked at
		internal int WalkSteps;

		// The listings are keyed by the path's text: the same directory can be reached with many paths (eg. links to
		// "." or /proc/<pid>/root/...), each one is listed again. The cached chars (the paths and the names) have a
		// limit, then a directory isn't cached and a file is checked with File.Exists().
		internal long MaxCachedChars = 16 * 1024 * 1024;
		long cachedChars;
		internal long CachedChars => cachedChars;

		// A directory that exists but can't be listed (eg. no read permission, but a file in it can still exist)
		static readonly HashSet<string> unlistable = new HashSet<string>();

		public FileExistenceCache() {
			// Windows and macOS (by default) don't compare names case sensitively
			var os = HostEnvironment.GetOS(null);
			bool ignoreCase = os == HostOS.Windows || os == HostOS.MacOS;
			nameComparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
			nameComparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
			listings = new Dictionary<string, HashSet<string>>(nameComparer);
		}

		/// <summary>
		/// A directory that exists: a path in it is checked from it, not from the path's root
		/// </summary>
		public void AddRoot(string dir) {
			var full = Normalize(dir);
			// A drive or file system root stays "C:\" or "/" ("C:" is the current directory of drive C)
			if (full is not null && (full.Length == 0 || full[full.Length - 1] == ':')) {
				try {
					full = Path.GetPathRoot(Path.GetFullPath(dir));
				}
				catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is NotSupportedException || ex is System.Security.SecurityException) {
					full = null;
				}
			}
			if (full is not null && full.Length != 0) {
				foreach (var root in roots) {
					if (nameComparer.Equals(root, full))
						return;
				}
				roots.Add(full);
			}
		}

		static string? Normalize(string path) {
			try {
				// GetFullPath() removes "." and ".." and repeated separators (eg. from a joined deps.json path)
				return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
			}
			catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is NotSupportedException || ex is System.Security.SecurityException) {
				return null;
			}
		}

		/// <summary>
		/// <c>true</c> if the path is in a Linux/macOS automount directory (<c>/net/&lt;host&gt;/</c>) that no root is in
		/// </summary>
		public bool IsOtherAutomountPath(string path) {
			// Most paths don't have it ("/net" is also the start of "/Network"), GetFullPath() isn't needed
			if (path.IndexOf("/net", StringComparison.OrdinalIgnoreCase) < 0)
				return false;
			var full = Normalize(path);
			return full is not null && HostEnvironment.IsOtherAutomountPath(full, roots);
		}

		public bool FileExists(string path) {
			var full = Normalize(path);
			if (full is null || full.Length == 0)
				return false;
			// A deps.json path (eg. "../../../net/host/x.dll") would mount a network share
			if (HostEnvironment.IsOtherAutomountPath(full, roots))
				return false;

			// The parent directory was already listed: one lookup (many files are in the same directory)
			int nameStart = full.Length;
			while (nameStart > 0 && !IsSeparator(full[nameStart - 1]))
				nameStart--;
			if (nameStart > 0 && nameStart < full.Length) {
				int dirEnd = nameStart - 1;
				// "/x.dll" or "C:\x.dll": the root's listing is "/" or "C:\"
				var parent = dirEnd == 0 || full[dirEnd - 1] == ':' ? full.Substring(0, nameStart) : full.Substring(0, dirEnd);
				if (listings.TryGetValue(parent, out var parentNames)) {
					if (parentNames == unlistable)
						return File2.Exists(full);
					return parentNames.Contains(full.Substring(nameStart)) && File2.Exists(full);
				}
			}

			// The longest root that has the path (eg. a framework directory in the .NET root)
			string? start = null;
			foreach (var root in roots) {
				if (full.Length <= root.Length || !full.StartsWith(root, nameComparison))
					continue;
				// A root that ends with a separator ("/", "C:\") or a separator after it
				if (!IsSeparator(root[root.Length - 1]) && !IsSeparator(full[root.Length]))
					continue;
				if (start is null || root.Length > start.Length)
					start = root;
			}
			if (start is null) {
				string? pathRoot;
				try {
					pathRoot = Path.GetPathRoot(full);
				}
				catch (ArgumentException) {
					return false;
				}
				if (String2.IsNullOrEmpty(pathRoot) || full.Length <= pathRoot.Length)
					return File2.Exists(full);
				// "/" or "C:\" (not "C:", it's the current directory of drive C)
				start = pathRoot;
			}

			// Each part from the top down: "start/a/b/x.dll" is a, b, x.dll
			var dir = start;
			int pos = start.Length;
			// The deepest directory of the path that's already listed: the walk starts there (each step of the walk copies
			// the path, a deep directory chain from the root costs depth * length). A directory is only listed after its
			// parent (from a root, and start is the longest root of the path), so the listed directories are a chain
			// from start: a binary search finds the deepest one.
			var seps = new List<int>();
			for (int i = pos + 1; i < nameStart - 1; i++) {
				if (IsSeparator(full[i]))
					seps.Add(i);
			}
			int lo = 0, hi = seps.Count - 1, deepest = -1;
			HashSet<string>? deepestNames = null;
			while (lo <= hi) {
				int mid = lo + (hi - lo) / 2;
				if (listings.TryGetValue(full.Substring(0, seps[mid]), out var midNames)) {
					deepest = mid;
					deepestNames = midNames;
					lo = mid + 1;
				}
				else
					hi = mid - 1;
			}
			if (deepest >= 0) {
				// The rest is checked with File.Exists()
				if (deepestNames == unlistable)
					return File2.Exists(full);
				pos = seps[deepest];
				dir = full.Substring(0, pos);
			}
			for (; ; ) {
				WalkSteps++;
				while (pos < full.Length && IsSeparator(full[pos]))
					pos++;
				if (pos >= full.Length)
					return false;
				int end = pos;
				while (end < full.Length && !IsSeparator(full[end]))
					end++;
				var name = full.Substring(pos, end - pos);
				var names = GetListing(dir);
				// Not listed: the rest is checked with File.Exists() (it doesn't throw)
				if (names == unlistable)
					return File2.Exists(full);
				if (!names.Contains(name))
					return false;
				if (end >= full.Length) {
					// The listing also has directories
					return File2.Exists(full);
				}
				dir = full.Substring(0, end);
				pos = end;
			}
		}

		static bool IsSeparator(char c) => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar;

		// The names in a directory (it's in its parent's listing or it's a root), or unlistable
		HashSet<string> GetListing(string dir) {
			if (listings.TryGetValue(dir, out var names))
				return names;
			if (cachedChars >= MaxCachedChars)
				return unlistable;
			try {
				var list = new HashSet<string>(nameComparer);
				long chars = dir.Length;
				foreach (var entry in Directory.GetFileSystemEntries(dir)) {
					var name = Path.GetFileName(entry);
					list.Add(name);
					// A string and a set entry
					chars += name.Length + 16;
				}
				cachedChars += chars;
				if (cachedChars > MaxCachedChars)
					return unlistable;
				names = list;
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is System.Security.SecurityException || ex is NotSupportedException) {
				// No permission, or it's a file (or it was removed): it's cached (only a name in a listing or a root
				// gets here, a lookup would throw again), and File.Exists() answers
				names = unlistable;
				cachedChars += dir.Length;
			}
			listings.Add(dir, names);
			return names;
		}
	}
}
