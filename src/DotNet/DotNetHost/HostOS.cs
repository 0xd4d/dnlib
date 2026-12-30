// dnlib: See LICENSE.txt for more info

#if NETSTANDARD || NETCOREAPP
using System.Runtime.InteropServices;
#else
using System.IO;
#endif

namespace dnlib.DotNet.DotNetHost {
	enum HostOS {
		Windows,
		MacOS,
		Linux,
		FreeBSD,
		Other,
	}

	static class HostOSUtils {
		/// <summary>
		/// The OS of this computer
		/// </summary>
		public static HostOS CurrentOS {
			get {
#if NETSTANDARD || NETCOREAPP
				if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
					return HostOS.Windows;
				if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
					return HostOS.MacOS;
				if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
					return HostOS.Linux;
				// OSPlatform.FreeBSD is .NET Core 3.0 and later
				if (RuntimeInformation.IsOSPlatform(OSPlatform.Create("FREEBSD")))
					return HostOS.FreeBSD;
				return HostOS.Other;
#else
				if (Path.DirectorySeparatorChar == '\\')
					return HostOS.Windows;
				// Mono on macOS says it's Unix
				if (Directory.Exists("/System/Library/CoreServices"))
					return HostOS.MacOS;
				if (Directory.Exists("/proc"))
					return HostOS.Linux;
				return HostOS.Other;
#endif
			}
		}
	}
}
