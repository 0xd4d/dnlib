// dnlib: See LICENSE.txt for more info

using System;

namespace dnlib {
	/// <summary>
	/// dnlib settings
	/// </summary>
	public static class Settings {
		/// <summary>
		/// Always <c>true</c>: dnlib is always thread safe
		/// </summary>
		[Obsolete("dnlib is always thread safe")]
		public static bool IsThreadSafe => true;
	}
}
