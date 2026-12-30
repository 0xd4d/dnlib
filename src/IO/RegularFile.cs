// dnlib: See LICENSE.txt for more info

using System;
using System.IO;

namespace dnlib.IO {
	/// <summary>
	/// A file is checked before it's opened: a FIFO (named pipe, eg. from an extracted tar file) or a link to a
	/// device (eg. /dev/tty) blocks the open (or the read) until another process writes to it. Their size is 0 (and
	/// getting it doesn't block), so they're read like an empty file. On Windows, a reserved device name (eg.
	/// <c>CON</c>, <c>NUL</c>, <c>COM1</c>, and before Windows 11 also with an extension, eg. <c>CON.dll</c>) opens
	/// the device (reading <c>CON</c> waits for keyboard input), it's also read like an empty file.
	/// </summary>
	static class RegularFile {
		static readonly bool isWindows = Path.DirectorySeparatorChar == '\\';

		/// <summary>
		/// <c>true</c> if the file exists and its size is 0 (eg. a FIFO or a device) or it's a Windows device name: it
		/// shouldn't be opened. A file that doesn't exist or can't be checked returns <c>false</c> (opening it throws
		/// the right exception).
		/// </summary>
		public static bool IsEmpty(string path) {
			try {
				if (isWindows && IsWindowsDevice(path))
					return true;
				var info = new FileInfo(path);
				if ((info.Attributes & FileAttributes.ReparsePoint) != 0) {
					// The size of a symbolic link is the link's, not its target's. Windows has no FIFOs in
					// directories: the link is opened.
					if (isWindows)
						return false;
					// Unix: the target's (eg. a FIFO or /dev/zero). A link that can't be followed (a loop, a missing
					// target) can't be opened.
					var target = GetLinkTarget(info);
					if (target is null)
						return false;
					info = new FileInfo(target);
				}
				return info.Length == 0;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) {
				return false;
			}
		}

		/// <summary>
		/// The strict check of a file that dnlib found itself (eg. a resolved assembly, a deps.json file, a PDB file next
		/// to a module): <c>true</c> if it (or a symbolic link's final target) is an existing file with data. A link that
		/// can't be resolved isn't read: eg. <c>/dev/stdin</c> is <c>/proc/self/fd/0</c>, which is <c>pipe:[123]</c>
		/// if stdin is a pipe (reading it blocks). <see cref="IsEmpty(string)"/> (a file the user gave) reads such a
		/// link, eg. bash's process substitution (<c>&lt;(cmd)</c>) is one.
		/// </summary>
		public static bool HasData(string path) {
			try {
				if (isWindows && IsWindowsDevice(path))
					return false;
				var info = new FileInfo(path);
				// Windows: the size of a link is 0, the link is opened (no FIFOs in directories)
				if (!isWindows && (info.Attributes & FileAttributes.ReparsePoint) != 0) {
					var target = GetLinkTarget(info);
					if (target is null)
						return false;
					info = new FileInfo(target);
				}
				else if (isWindows && info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0)
					return true;
				return info.Exists && info.Length != 0;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) {
				return false;
			}
		}

		// The final target of a symbolic link (Unix) or null. The kernel's path (realpath()): a link's target with ".."
		// (f.dll -> sub/../x.dll) is resolved after the links before it (sub -> deep/inner: deep/x.dll), the text
		// (FileSystemInfo.ResolveLinkTarget()) would give x.dll next to the link (eg. a regular file instead of a FIFO).
		static string? GetLinkTarget(FileInfo info) => RealPath(info.FullName);

		/// <summary>
		/// Linux/macOS: the full path without symbolic links (the .NET host's <c>realpath()</c> of an app or an app
		/// host), or <c>null</c> if it can't be resolved (eg. it doesn't exist). Windows: the full path.
		/// </summary>
		public static string? GetRealPath(string path) {
			try {
				path = Path.GetFullPath(path);
			}
			catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or System.Security.SecurityException) {
				return null;
			}
			return isWindows ? path : RealPath(path);
		}

		static string? RealPath(string path) {
			try {
				return CallRealPath(path);
			}
			catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) {
				return null;
			}
		}

		// A separate method: the exceptions above can be thrown when a method that calls a native method is compiled
		static string? CallRealPath(string path) {
			// It allocates the returned string
			var resolved = realpath(path, IntPtr.Zero);
			if (resolved == IntPtr.Zero)
				return null;
			try {
				// It's UTF-8 on Unix
				return System.Runtime.InteropServices.Marshal.PtrToStringAnsi(resolved);
			}
			finally {
				free(resolved);
			}
		}

		[System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
		static extern IntPtr realpath(string path, IntPtr resolvedPath);
		[System.Runtime.InteropServices.DllImport("libc")]
		static extern void free(IntPtr ptr);

		// Windows makes the full path of a device name \\.\CON (the rule depends on the Windows version, eg. CON.dll
		// is a file on Windows 11). A path that is already a \\.\ path is the caller's choice.
		static bool IsWindowsDevice(string path) =>
			!path.StartsWith(@"\\.\", StringComparison.Ordinal) &&
			Path.GetFullPath(path).StartsWith(@"\\.\", StringComparison.Ordinal);

		/// <summary>
		/// Reads a file like <see cref="File.ReadAllBytes(string)"/> (same exceptions), but an empty file (eg. a FIFO)
		/// isn't opened, and a link to a pipe (see <see cref="HasData(string)"/>) is read to the end
		/// </summary>
		public static byte[] ReadAllBytes(string path) {
			if (IsEmpty(path))
				return Array2.Empty<byte>();
			// A pipe can't seek (Mono's File.ReadAllBytes() throws)
			using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
			if (stream.CanSeek)
				return File.ReadAllBytes(path);
			var memory = new MemoryStream();
			var buffer = new byte[0x10000];
			int read;
			while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
				memory.Write(buffer, 0, read);
			return memory.ToArray();
		}
	}
}
