// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace dnlib.TestUtils {
	/// <summary>
	/// A FIFO (named pipe): opening it for reading blocks until another process opens it for writing
	/// </summary>
	public static class Fifo {
		/// <summary>
		/// Creates a FIFO with mkfifo. Returns <c>false</c> on Windows (it has no FIFOs) or if it failed.
		/// </summary>
		public static bool TryCreate(string path) {
			if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
				return false;
			try {
				using (var process = Process.Start(new ProcessStartInfo("mkfifo", "\"" + path + "\"") { UseShellExecute = false })!) {
					process.WaitForExit();
					return process.ExitCode == 0;
				}
			}
			catch (System.ComponentModel.Win32Exception) {
				return false;
			}
		}

		/// <summary>
		/// Creates a symbolic link with ln (Unix only, all target frameworks). Returns <c>false</c> on Windows or if it failed.
		/// </summary>
		public static bool TryCreateSymbolicLink(string link, string target) {
			if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
				return false;
			try {
				using (var process = Process.Start(new ProcessStartInfo("ln", "-s \"" + target + "\" \"" + link + "\"") { UseShellExecute = false })!) {
					process.WaitForExit();
					return process.ExitCode == 0;
				}
			}
			catch (System.ComponentModel.Win32Exception) {
				return false;
			}
		}

		/// <summary>
		/// Runs code that reads a FIFO. Returns <c>false</c> if it's still blocked after a minute: the thread stays
		/// blocked, but it doesn't keep the test process running. An exception is rethrown.
		/// </summary>
		public static bool RunWithTimeout<T>(Func<T> func, out T result) {
			T value = default!;
			Exception? error = null;
			var thread = new Thread(() => {
				try {
					value = func();
				}
				catch (Exception ex) {
					error = ex;
				}
			}) { IsBackground = true };
			thread.Start();
			if (!thread.Join(TimeSpan.FromSeconds(60))) {
				result = default!;
				return false;
			}
			if (error is not null)
				throw error;
			result = value;
			return true;
		}
	}
}
