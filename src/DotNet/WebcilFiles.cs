// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet {
	/// <summary>
	/// Finds the Webcil files (<c>.wasm</c>) of a WebAssembly app's assemblies. The file name is the assembly's name, and since
	/// .NET 9 a published file also has a fingerprint, eg. <c>System.Linq.z6qijwf690.wasm</c>.
	/// </summary>
	sealed class WebcilFiles {
		const string Extension = ".wasm";
		// The .NET SDK's fingerprint of a static web asset: 10 base 36 digits of the file's hash, lower case
		// (Microsoft.NET.Sdk.StaticWebAssets.Tasks: FileHasher.ToBase36())
		const int FingerprintLength = 10;

		// Directory -> assembly name -> files with a fingerprint. A directory is only listed once. The names of two directories can
		// differ only in case, also on Windows and macOS, so they're case sensitive: at worst, a directory is listed again.
		readonly Dictionary<string, Dictionary<string, List<string>>> directories = new(StringComparer.Ordinal);

		// For tests: the number of directories that were listed
		internal int ListedDirectories;

		/// <summary>
		/// <c>true</c> if the module was read from a Webcil file. A disposed module has no metadata.
		/// </summary>
		public static bool IsWebcil([NotNullWhen(true)] ModuleDef? module) => module is ModuleDefMD { Metadata.PEImage: PEImage { IsWebcil: true } };

		/// <summary>
		/// Creates the options of a referenced assembly. If the module with the reference is a Webcil file, both are files of the
		/// same app: they're read like the same runtime reads them.
		/// </summary>
		public static ModuleCreationOptions CreateOptions(ModuleContext? context, ModuleDef? sourceModule) =>
			new(context) { SpecifiedRuntime = IsWebcil(sourceModule) ? ((ModuleDefMD)sourceModule).SpecifiedRuntime : null };

		public void Clear() => directories.Clear();

		/// <summary>
		/// Finds the files in a directory: <c>name.wasm</c>, then the ones with a fingerprint, the newest one first
		/// </summary>
		/// <param name="dir">The directory</param>
		/// <param name="culture">The culture (a subdirectory) or an empty string</param>
		/// <param name="simpleName">The assembly's name. It must be a valid file name.</param>
		public IEnumerable<string> Find(string dir, string culture, string simpleName) {
			string path;
			try {
				if (culture.Length != 0)
					dir = Path.Combine(dir, culture);
				path = Path.Combine(dir, simpleName + Extension);
			}
			catch (ArgumentException) {
				// Invalid path chars
				yield break;
			}
			if (File2.Exists(path))
				yield return path;
			if (!directories.TryGetValue(dir, out var files)) {
				ListedDirectories++;
				directories.Add(dir, files = GetFilesWithFingerprint(dir, Extension));
			}
			if (files.TryGetValue(simpleName, out var paths)) {
				foreach (var p in paths)
					yield return p;
			}
		}

		/// <summary>
		/// Gets the files in a directory that have a fingerprint (<c>name.fingerprint.ext</c>). The key is the file name without
		/// the fingerprint and the extension, the files are sorted by time (the newest one is first) and name.
		/// </summary>
		/// <param name="dir">The directory</param>
		/// <param name="extension">The extension, eg. <c>.wasm</c></param>
		public static Dictionary<string, List<string>> GetFilesWithFingerprint(string dir, string extension) {
			var result = new Dictionary<string, List<string>>(PathUtils.PathComparer);
			string[] paths;
			try {
				if (!Directory.Exists(dir))
					return result;
				paths = Directory.GetFiles(dir, "*" + extension);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException or NotSupportedException) {
				return result;
			}
			Array.Sort(paths, StringComparer.Ordinal);
			foreach (var path in paths) {
				if (GetNameWithoutFingerprint(Path.GetFileName(path), extension) is not string name)
					continue;
				if (!result.TryGetValue(name, out var list))
					result.Add(name, list = []);
				list.Add(path);
			}
			// If an app is published to the same directory again, the files of the previous build aren't always deleted
			foreach (var list in result.Values) {
				if (list.Count == 1)
					continue;
				var sorted = list.OrderByDescending(GetLastWriteTime).ToArray();
				list.Clear();
				list.AddRange(sorted);
			}
			return result;
		}

		static DateTime GetLastWriteTime(string path) {
			try {
				return File.GetLastWriteTimeUtc(path);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
				return DateTime.MinValue;
			}
		}

		static string? GetNameWithoutFingerprint(string fileName, string extension) {
			// The '.' before the fingerprint
			int index = fileName.Length - extension.Length - FingerprintLength - 1;
			if (index <= 0 || fileName[index] != '.' || !fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
				return null;
			for (int i = 0; i < FingerprintLength; i++) {
				if (fileName[index + 1 + i] is not ((>= '0' and <= '9') or (>= 'a' and <= 'z')))
					return null;
			}
			return fileName.Substring(0, index);
		}
	}
}
