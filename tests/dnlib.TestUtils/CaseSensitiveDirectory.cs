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
		/// version.
		/// </summary>
		/// <param name="dir">The directory</param>
		/// <returns><c>true</c> if the names in the directory are case sensitive</returns>
		public static bool TryEnable(string dir) {
			TryEnableCore(dir);
			var lower = Path.Combine(dir, "case-test");
			Directory.CreateDirectory(lower);
			try {
				return !Directory.Exists(Path.Combine(dir, "CASE-TEST"));
			}
			finally {
				Directory.Delete(lower);
			}
		}

		static void TryEnableCore(string dir) {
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
