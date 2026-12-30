// dnlib: See LICENSE.txt for more info

namespace dnlib.DotNet {
	/// <summary>
	/// Compares the locales (cultures) of assemblies
	/// </summary>
	static class LocaleUtils {
		/// <summary>
		/// Compares two locales (cultures)
		/// </summary>
		/// <param name="a">First</param>
		/// <param name="b">Second</param>
		/// <returns>&lt; 0 if a &lt; b, 0 if a == b, &gt; 0 if a &gt; b</returns>
		public static int CompareTo(UTF8String? a, UTF8String? b) => string.CompareOrdinal(GetCanonicalLocale(a), GetCanonicalLocale(b));

		/// <summary>
		/// Compares two locales (cultures)
		/// </summary>
		/// <param name="a">First</param>
		/// <param name="b">Second</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public static bool Equals(UTF8String? a, UTF8String? b) => CompareTo(a, b) == 0;

		/// <summary>
		/// Compares two locales (cultures)
		/// </summary>
		/// <param name="a">First</param>
		/// <param name="b">Second</param>
		/// <returns>&lt; 0 if a &lt; b, 0 if a == b, &gt; 0 if a &gt; b</returns>
		public static int CompareTo(UTF8String? a, string b) => string.CompareOrdinal(GetCanonicalLocale(a), GetCanonicalLocale(b));

		/// <summary>
		/// Compares two locales (cultures)
		/// </summary>
		/// <param name="a">First</param>
		/// <param name="b">Second</param>
		/// <returns><c>true</c> if same, <c>false</c> otherwise</returns>
		public static bool Equals(UTF8String? a, string b) => CompareTo(a, b) == 0;

		/// <summary>
		/// Gets the hash code of a locale
		/// </summary>
		/// <param name="a">Value</param>
		/// <returns>The hash code</returns>
		public static int GetHashCode(UTF8String? a) => GetCanonicalLocale(a).GetHashCode();

		static string GetCanonicalLocale(UTF8String? locale) => GetCanonicalLocale(UTF8String.ToSystemStringOrEmpty(locale));

		// The CLR's binder only uses the text before the first ';' of an assembly's culture
		// (AssemblyName::Init() in the runtime's binder/assemblyname.cpp)
		static string GetCanonicalLocale(string locale) {
			int index = locale.IndexOf(';');
			if (index >= 0)
				locale = locale.Substring(0, index);
			var s = locale.ToUpperInvariant();
			if (s == "NEUTRAL")
				s = string.Empty;
			return s;
		}
	}
}
