// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using dnlib.DotNet.DotNetHost;

namespace dnlib.IO {
	/// <summary>
	/// Paths and file names. The methods don't throw if a path is invalid.
	/// </summary>
	static class PathUtils {
		/// <summary>
		/// <c>true</c> if the names of files usually have no case: Windows and macOS (the runtime's
		/// <c>PathInternal.IsCaseSensitive</c>). A directory can still be case sensitive.
		/// </summary>
		public static readonly bool IsCaseInsensitive = HostEnvironment.GetOS(null) is HostOS.Windows or HostOS.MacOS;

		// The fields below must be after IsCaseInsensitive: static fields are initialized in the order they're declared

		/// <summary>
		/// Compares paths or file names that could be the same file: it ignores the case on Windows and macOS. Use
		/// <see cref="DirectoryKeyComparer"/> if it's the key of a cache or if duplicate directories are removed.
		/// </summary>
		public static readonly StringComparison PathComparison = IsCaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

		/// <inheritdoc cref="PathComparison"/>
		public static readonly StringComparer PathComparer = IsCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

		/// <summary>
		/// Compares directories that are the keys of a cache, or that are in a list where every directory should only be once.
		/// <para>
		/// It's case sensitive on purpose, <b>also on Windows and macOS</b>. Don't replace it with <see cref="PathComparer"/>:
		/// these OSes can have case sensitive directories (Windows: <c>fsutil file setCaseSensitiveInfo</c>, eg. used by WSL;
		/// macOS: a case sensitive APFS volume), and then <c>C:\dir</c> and <c>C:\DIR</c> can be two directories. If they were the
		/// same key, the second one would get the files of the first one or it wouldn't be searched, and files aren't found. If
		/// two names of one directory are two keys, it's only searched twice: that's slower, but the result is the same.
		/// </para>
		/// <para>
		/// <see cref="PathComparer"/> is for the opposite: the result is wrong if another name of the same file or directory
		/// isn't found.
		/// </para>
		/// </summary>
		public static readonly StringComparer DirectoryKeyComparer = StringComparer.Ordinal;

		/// <inheritdoc cref="DirectoryKeyComparer"/>
		public const StringComparison DirectoryKeyComparison = StringComparison.Ordinal;

		static readonly char[] invalidFileNameChars = [.. Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':' }).Distinct()];

		/// <summary>
		/// <see cref="Path.GetFullPath(string)"/>, or <c>null</c> if there's no path or if it's invalid
		/// </summary>
		public static string? GetFullPathOrNull(string? path) {
			if (String2.IsNullOrEmpty(path))
				return null;
			try {
				return Path.GetFullPath(path);
			}
			catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) {
				return null;
			}
		}

		/// <summary>
		/// <see cref="Path.GetDirectoryName(string)"/>, or <c>null</c> if the path has no directory or if it's invalid
		/// </summary>
		public static string? GetDirectoryNameOrNull(string? path) {
			if (String2.IsNullOrEmpty(path))
				return null;
			try {
				var dir = Path.GetDirectoryName(path);
				return String2.IsNullOrEmpty(dir) ? null : dir;
			}
			catch (Exception ex) when (ex is ArgumentException or PathTooLongException) {
				return null;
			}
		}

		/// <summary>
		/// <see cref="Path.Combine(string, string)"/>, or <c>null</c> if there's no directory or if a path is invalid
		/// </summary>
		public static string? CombineOrNull(string? dir, string name) {
			if (dir is null)
				return null;
			try {
				return Path.Combine(dir, name);
			}
			catch (ArgumentException) {
				return null;
			}
		}

		/// <summary>
		/// <c>true</c> if this OS uses the char to separate the names in a path
		/// </summary>
		public static bool IsSeparator(char c) => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar;

		/// <summary>
		/// <c>X:\</c> or <c>X:/</c> (and not <c>\\server</c>, <c>\\?\</c>, <c>\??\</c>, a relative path, ...)
		/// </summary>
		public static bool IsDrivePath(string path) =>
			path.Length >= 3 && ((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) &&
			path[1] == ':' && (path[2] == '\\' || path[2] == '/');

		/// <summary>
		/// <c>\\server\share</c>, <c>\\?\C:\</c>, <c>\\.\pipe\name</c>, <c>\??\UNC\server\share</c> (an NT path, Windows passes
		/// it on as it is), also with <c>/</c>
		/// </summary>
		public static bool IsNetworkOrDevicePath(string path) {
			static bool IsAnySeparator(char c) => c is '\\' or '/';
			if (path.Length >= 2 && IsAnySeparator(path[0]) && IsAnySeparator(path[1]))
				return true;
			return path.Length >= 4 && IsAnySeparator(path[0]) && path[1] == '?' && path[2] == '?' && IsAnySeparator(path[3]);
		}

		/// <summary>
		/// <c>true</c> if the file or directory is in the directory (or in a subdirectory of it). Both are full paths.
		/// </summary>
		public static bool IsInDirectory(string fullPath, string directory) {
			if (directory.Length == 0)
				return false;
			// A root directory ("/", "C:\\") ends with a separator
			if (!IsSeparator(directory[directory.Length - 1]))
				directory += Path.DirectorySeparatorChar;
			return fullPath.Length > directory.Length && fullPath.StartsWith(directory, PathComparison);
		}

		/// <summary>
		/// <c>true</c> if both are paths to the same file, also if one of them is a symbolic link (Linux and macOS)
		/// </summary>
		public static bool IsSameFile(string a, string b) {
			try {
				return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), PathComparison) ||
					(RegularFile.GetRealPath(a) is string realA && string.Equals(realA, RegularFile.GetRealPath(b), PathComparison));
			}
			catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) {
				return false;
			}
		}

		/// <summary>
		/// The name of an assembly is used as the name of its file (and of a directory). Returns <c>false</c> if the name
		/// has a directory, is a full path (it could also be a path to another computer) or only has periods and
		/// spaces: the CLR never loads such a file, and no file outside the search paths must be opened. A directory
		/// with the name . or .. is the directory itself or its parent, and .NET Framework removes the periods and
		/// spaces at the end of a name first: "..." and ".. " are the parent directory too.
		/// <para>
		/// Other invalid chars are allowed, see <see cref="IsValidFileName(string)"/>.
		/// </para>
		/// </summary>
		public static bool IsFileName(string name) {
			if (name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0)
				return false;
			if (name.Length != 0 && name.Trim('.', ' ').Length == 0)
				return false;
			try {
				return !Path.IsPathRooted(name);
			}
			catch (ArgumentException) {
				// Invalid path chars
				return false;
			}
		}

		/// <summary>
		/// <c>true</c> if the name has no char that is invalid in a file name on this OS (or a separator of another OS) and
		/// if it's not <c>.</c> or <c>..</c>
		/// </summary>
		public static bool IsValidFileName(string name) => name.IndexOfAny(invalidFileNameChars) < 0 && name != "." && name != "..";
	}
}
