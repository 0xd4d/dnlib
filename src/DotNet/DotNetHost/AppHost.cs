// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using dnlib.IO;

namespace dnlib.DotNet.DotNetHost {
	/// <summary>
	/// Finds the app (<c>app.dll</c>) of an app host (<c>app.exe</c>, or <c>app</c> on Linux and macOS). The SDK writes the
	/// app's path (UTF-8, relative to the app host's directory) into a 1024-byte buffer of the app host, the host reads
	/// it from there. Nothing marks the buffer, so the strings that end with <c>.dll</c> are checked: the app exists and
	/// has a runtimeconfig.json file (the app host's imported DLLs don't). A tool can change the path, eg. dnSpy's app
	/// host is in the parent directory of its app (<c>bin\dnSpy.dll</c>).
	/// </summary>
	static class AppHost {
		// An app host is about 150 KiB, a single-file app (not supported) is bigger
		const long MaxFileSize = 16 * 1024 * 1024;
		// The host's buffer has 1024 bytes
		const int MaxPathLength = 1024;
		// A hostile file can have many ".dll" strings, each one is checked on disk
		const int MaxCandidates = 64;

		static readonly byte[] dllSuffix = Encoding.ASCII.GetBytes(".dll");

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

		/// <summary>
		/// Returns the full path of the app of an app host or <c>null</c> if it's not an app host
		/// </summary>
		/// <param name="appHostPath">The app host</param>
		public static string? TryGetAppPath(string? appHostPath) {
			if (String2.IsNullOrEmpty(appHostPath) || appHostPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
				return null;
			// Linux/macOS: the host uses the app host's path without symbolic links
			string fullPath, dir;
			try {
				fullPath = RegularFile.GetRealPath(appHostPath) ?? Path.GetFullPath(appHostPath);
				dir = Path.GetDirectoryName(fullPath) ?? string.Empty;
			}
			catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) {
				return null;
			}
			if (dir.Length == 0)
				return null;
			var data = ReadFile(fullPath);
			if (data is null || !IsNativeExecutable(data))
				return null;

			// The SDK writes <app host name>.dll, check those first (in file order), then the others
			var ownName = GetAppBaseName(fullPath) + ".dll";
			var candidates = new List<string>();
			var others = new List<string>();
			// Every ".dll" counts, also one that isn't a path (eg. a hostile file with millions of invalid UTF-8 strings)
			int count = 0;
			for (int i = FindDll(data, 0); i >= 0 && count < MaxCandidates; i = FindDll(data, i + dllSuffix.Length), count++) {
				var path = GetString(data, i + dllSuffix.Length);
				if (path is null)
					continue;
				var fileName = path.Substring(path.LastIndexOfAny(['/', '\\']) + 1);
				(StringComparer.OrdinalIgnoreCase.Equals(fileName, ownName) ? candidates : others).Add(path);
			}
			candidates.AddRange(others);
			foreach (var path in candidates) {
				// The host uses the app's path without symbolic links (Linux/macOS)
				if (GetAppPath(dir, path) is string appPath)
					return RegularFile.GetRealPath(appPath) ?? appPath;
			}
			return null;
		}

		// The .NET search options (.NET 9 and later): the SDK replaces this placeholder (AppHostDotNetSearch,
		// AppHostRelativeDotNet) with the search location flags, a NUL, the app-relative .NET directory
		// (UTF-8) and NULs. The buffer has 512 bytes.
		static readonly byte[] dotNetSearchPlaceholder = Encoding.ASCII.GetBytes("\0\019ff3e9c3602ae8e841925bb461a0adb064a1f1903667a5e0d87e8f608f425ac");
		const int DotNetSearchSize = 512;
		const byte SearchLocationAppRelative = 1 << 1;
		const byte SearchLocationAll = 0x0F;

		/// <summary>
		/// The .NET directory of an app host whose .NET search options have an app-relative .NET directory (eg. an app
		/// that ships its .NET in <c>../dotnet</c>), or <c>null</c>. The directory must have a <c>shared</c> directory.
		/// </summary>
		/// <param name="appHostPath">The app host</param>
		/// <param name="appDir">The directory of the app (the host's app_root, eg. <c>bin</c> if the app host starts
		/// <c>bin/app.dll</c>), the path is relative to it</param>
		public static string? TryGetAppRelativeDotNetRoot(string? appHostPath, string? appDir) {
			if (String2.IsNullOrEmpty(appHostPath) || String2.IsNullOrEmpty(appDir) || appHostPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
				return null;
			string fullPath, dir;
			try {
				fullPath = RegularFile.GetRealPath(appHostPath) ?? Path.GetFullPath(appHostPath);
				dir = Path.GetFullPath(appDir);
			}
			catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) {
				return null;
			}
			var data = ReadFile(fullPath);
			if (data is null || !IsNativeExecutable(data))
				return null;
			// Not patched: the default search
			if (IndexOf(data, dotNetSearchPlaceholder, 0) >= 0)
				return null;

			// Nothing marks the patched buffer: the flags (with the app-relative flag), a NUL, a path and NULs to the end of
			// the 512-byte buffer
			int count = 0;
			for (int i = 0; i + DotNetSearchSize <= data.Length && count < MaxCandidates; i++) {
				byte flags = data[i];
				if ((flags & SearchLocationAppRelative) == 0 || flags > SearchLocationAll || data[i + 1] != 0 || data[i + 2] == 0)
					continue;
				int end = Array.IndexOf(data, (byte)0, i + 2, DotNetSearchSize - 2);
				if (end < 0 || !IsZero(data, end, i + DotNetSearchSize))
					continue;
				count++;
				var relPath = utf8.GetString(data, i + 2, end - (i + 2));
				if (relPath.IndexOf('\uFFFD') >= 0)
					continue;
				if (GetDotNetRoot(dir, relPath) is string root)
					return root;
			}
			return null;
		}

		static bool IsZero(byte[] data, int start, int end) {
			for (int i = start; i < end; i++) {
				if (data[i] != 0)
					return false;
			}
			return true;
		}

		static int IndexOf(byte[] data, byte[] pattern, int start) {
			for (int i = start; i + pattern.Length <= data.Length; i++) {
				i = Array.IndexOf(data, pattern[0], i, data.Length - pattern.Length + 1 - i);
				if (i < 0)
					return -1;
				int j = 1;
				while (j < pattern.Length && data[i + j] == pattern[j])
					j++;
				if (j == pattern.Length)
					return i;
			}
			return -1;
		}

		// A relative path (the SDK doesn't allow a rooted one, ".." is allowed, eg. "../dotnet") to a .NET directory
		static string? GetDotNetRoot(string dir, string relPath) {
			foreach (var part in relPath.Split('/', '\\')) {
				if (part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.IndexOf(':') >= 0)
					return null;
			}
			try {
				if (Path.IsPathRooted(relPath))
					return null;
				// Like the host: a '\' is part of a name on Linux/macOS
				var full = Path.GetFullPath(Path.Combine(dir, relPath));
				// Windows: not a network path (it would connect to the server) unless the app is on the same share.
				// Linux/macOS: not another host's /net/<host>/.
				if (HostEnvironment.GetOS(null) == HostOS.Windows ? !PathUtils.IsDrivePath(full) && !IsOnSameShare(full, dir) : HostEnvironment.IsOtherAutomountPath(full, new[] { dir }))
					return null;
				return Directory.Exists(Path.Combine(full, "shared")) ? full : null;
			}
			catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException or System.Security.SecurityException) {
				return null;
			}
		}

		// Windows: both paths are on the same network share (\\server\share)
		static bool IsOnSameShare(string path, string dir) {
			var root = Path.GetPathRoot(path);
			return !String2.IsNullOrEmpty(root) && root.StartsWith(@"\\", StringComparison.Ordinal) &&
				StringComparer.OrdinalIgnoreCase.Equals(root.TrimEnd('\\'), Path.GetPathRoot(dir)?.TrimEnd('\\'));
		}

		static byte[]? ReadFile(string path) {
			if (!RegularFile.HasData(path))
				return null;
			try {
				using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
				if (stream.Length is > MaxFileSize or < 64)
					return null;
				var data = new byte[stream.Length];
				int offset = 0;
				while (offset < data.Length) {
					int read = stream.Read(data, offset, data.Length - offset);
					if (read <= 0)
						return null;
					offset += read;
				}
				return data;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) {
				return null;
			}
		}

		// PE (MZ), ELF, Mach-O (32/64-bit, both byte orders) and a universal Mach-O file
		static bool IsNativeExecutable(byte[] data) {
			if (data.Length < 4)
				return false;
			if (data[0] == 'M' && data[1] == 'Z')
				return true;
			if (data[0] == 0x7F && data[1] == 'E' && data[2] == 'L' && data[3] == 'F')
				return true;
			uint magic = unchecked((uint)(data[0] | data[1] << 8 | data[2] << 16 | data[3] << 24));
			return magic is 0xFEEDFACE or 0xFEEDFACF or 0xCEFAEDFE or 0xCFFAEDFE or 0xBEBAFECA;
		}

		// The index of the next ".dll" that a NUL byte follows
		static int FindDll(byte[] data, int start) {
			for (int i = start; i + dllSuffix.Length < data.Length; i++) {
				i = Array.IndexOf(data, (byte)'.', i, data.Length - dllSuffix.Length - i);
				if (i < 0)
					return -1;
				if ((data[i + 1] | 0x20) == 'd' && (data[i + 2] | 0x20) == 'l' && (data[i + 3] | 0x20) == 'l' && data[i + 4] == 0)
					return i;
			}
			return -1;
		}

		// The NUL-terminated UTF-8 string that ends at end (exclusive)
		static string? GetString(byte[] data, int end) {
			int start = end;
			while (start > 0 && data[start - 1] != 0 && end - start < MaxPathLength)
				start--;
			if (start > 0 && data[start - 1] != 0)
				return null;
			// Invalid UTF-8 (decoded without an exception) isn't a path
			var s = utf8.GetString(data, start, end - start);
			return s.IndexOf('\uFFFD') >= 0 ? null : s;
		}
		static readonly UTF8Encoding utf8 = new(false, false);

		// A relative path in the app host's directory (no "..", not rooted: a hostile app host can't make dnlib read a
		// network path or another directory) to an app with a runtimeconfig.json file
		static string? GetAppPath(string dir, string path) {
			var parts = path.Split('/', '\\');
			foreach (var part in parts) {
				if (part.Length == 0 || part == "." || part == ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.IndexOf(':') >= 0)
					return null;
			}
			try {
				var appPath = Path.Combine(dir, string.Join(Path.DirectorySeparatorChar.ToString(), parts));
				if (!File2.Exists(appPath))
					return null;
				var config = Path.Combine(Path.GetDirectoryName(appPath)!, GetAppBaseName(appPath) + ".runtimeconfig.json");
				return File2.Exists(config) ? appPath : null;
			}
			catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) {
				return null;
			}
		}
	}
}
