// dnlib: See LICENSE.txt for more info

using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace dnlib.TestUtils {
	/// <summary>
	/// Windows can have directories whose names are case sensitive
	/// </summary>
	public static class CaseSensitiveDirectory {
		/// <summary>
		/// Makes the names in an empty directory case sensitive if it's Windows. It can fail, eg. it's not NTFS or an old Windows
		/// version. The caller must check if the names are case sensitive.
		/// </summary>
		public static void TryEnable(string dir) {
			if (Path.DirectorySeparatorChar != '\\')
				return;
			var startInfo = new ProcessStartInfo("fsutil.exe", $"file setCaseSensitiveInfo \"{Path.GetFullPath(dir).TrimEnd('\\')}\" enable") {
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
			};
			try {
				using var process = Process.Start(startInfo)!;
				process.StandardOutput.ReadToEnd();
				process.WaitForExit();
			}
			catch (Win32Exception) {
				// There's no fsutil.exe
			}
		}
	}
}
