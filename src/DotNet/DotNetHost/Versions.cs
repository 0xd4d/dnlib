// dnlib: See LICENSE.txt for more info

using System;

namespace dnlib.DotNet.DotNetHost {
	/// <summary>
	/// A framework version (SemVer 2.0)
	/// </summary>
	readonly struct FxVersion : IComparable<FxVersion>, IEquatable<FxVersion> {
		public readonly int Major;
		public readonly int Minor;
		public readonly int Patch;
		// Empty or "-" + the pre-release identifiers
		public readonly string Pre;
		// Empty or "+" + the build metadata, it's ignored when versions are compared
		public readonly string Build;

		public static readonly FxVersion Empty = new FxVersion(-1, -1, -1, string.Empty, string.Empty);

		public FxVersion(int major, int minor, int patch) : this(major, minor, patch, string.Empty, string.Empty) { }

		FxVersion(int major, int minor, int patch, string pre, string build) {
			Major = major;
			Minor = minor;
			Patch = patch;
			Pre = pre ?? string.Empty;
			Build = build ?? string.Empty;
		}

		public bool IsEmpty => Major == -1;
		public bool IsPrerelease => Pre.Length != 0;

		public override string ToString() => IsEmpty ? string.Empty : $"{Major}.{Minor}.{Patch}{Pre}{Build}";

		public static bool TryParse(string? s, out FxVersion version) {
			version = Empty;
			if (String2.IsNullOrEmpty(s))
				return false;
			int majDot = s.IndexOf('.');
			if (majDot < 0)
				return false;
			if (!TryParseVersionNumber(s, 0, majDot, out int major))
				return false;
			int minStart = majDot + 1;
			int minDot = s.IndexOf('.', minStart);
			if (minDot < 0)
				return false;
			if (!TryParseVersionNumber(s, minStart, minDot - minStart, out int minor))
				return false;
			int patStart = minDot + 1;
			int patNonNumeric = IndexOfNonNumeric(s, patStart, s.Length - patStart);
			if (patNonNumeric < 0) {
				if (!TryParseVersionNumber(s, patStart, s.Length - patStart, out int patch2))
					return false;
				version = new FxVersion(major, minor, patch2);
				return true;
			}
			if (!TryParseVersionNumber(s, patStart, patNonNumeric - patStart, out int patch))
				return false;
			int preStart = patNonNumeric;
			int buildStart = s.IndexOf('+', preStart);
			int preLen = buildStart >= 0 ? buildStart - preStart : s.Length - preStart;
			if (preLen > 0) {
				if (s[preStart] != '-')
					return false;
				if (!ValidateDotSeparatedIdentifiers(s, preStart + 1, preLen - 1, buildMeta: false))
					return false;
			}
			int buildLen = buildStart >= 0 ? s.Length - buildStart : 0;
			if (buildLen > 0 && !ValidateDotSeparatedIdentifiers(s, buildStart + 1, buildLen - 1, buildMeta: true))
				return false;
			version = new FxVersion(major, minor, patch, s.Substring(preStart, preLen), buildStart >= 0 ? s.Substring(buildStart) : string.Empty);
			return true;
		}

		// Returns the index of the first char outside [0-9] or -1
		static int IndexOfNonNumeric(string s, int start, int len) {
			for (int i = start; i - start < len && i < s.Length; i++) {
				if (s[i] < '0' || s[i] > '9')
					return i;
			}
			return -1;
		}

		// A decimal number without leading zeros that fits in an int
		static bool TryParseVersionNumber(string s, int start, int len, out int value) {
			value = 0;
			if (len <= 0 || (len > 1 && s[start] == '0'))
				return false;
			long v = 0;
			for (int i = start; i < start + len; i++) {
				char c = s[i];
				if (c < '0' || c > '9')
					return false;
				v = v * 10 + (c - '0');
				if (v > int.MaxValue)
					return false;
			}
			value = (int)v;
			return true;
		}

		static bool ValidIdentifierCharSet(string s, int start, int len) {
			for (int i = 0; i < len; i++) {
				char c = s[start + i];
				if (c >= 'A') {
					if ((c > 'Z' && c < 'a') || c > 'z')
						return false;
				}
				else {
					if ((c < '0' && c != '-') || c > '9')
						return false;
				}
			}
			return true;
		}

		static bool ValidIdentifier(string s, int start, int len, bool buildMeta) {
			if (len == 0)
				return false;
			if (!ValidIdentifierCharSet(s, start, len))
				return false;
			// Numeric pre-release identifiers must not be padded with 0s
			if (!buildMeta && s[start] == '0' && len > 1 && IndexOfNonNumeric(s, start + 1, len - 1) < 0)
				return false;
			return true;
		}

		static bool ValidateDotSeparatedIdentifiers(string s, int start, int len, bool buildMeta) {
			int idStart = start;
			for (int i = start; i <= start + len; i++) {
				if (i == start + len || s[i] == '.') {
					if (!ValidIdentifier(s, idStart, i - idStart, buildMeta))
						return false;
					idStart = i + 1;
				}
			}
			return true;
		}

		static int GetIdLen(string ids, int idStart) {
			int i = idStart;
			while (i < ids.Length && ids[i] != '.')
				i++;
			return i - idStart;
		}

		static char CharAt(string s, int i) => i < s.Length ? s[i] : '\0';

		// https://semver.org/#spec-item-11
		public int CompareTo(FxVersion other) {
			if (Major != other.Major)
				return Major > other.Major ? 1 : -1;
			if (Minor != other.Minor)
				return Minor > other.Minor ? 1 : -1;
			if (Patch != other.Patch)
				return Patch > other.Patch ? 1 : -1;
			bool aEmpty = Pre.Length == 0;
			bool bEmpty = other.Pre.Length == 0;
			if (aEmpty || bEmpty)
				return aEmpty ? (bEmpty ? 0 : 1) : -1;
			string a = Pre, b = other.Pre;
			int idStart = 1;
			for (int i = idStart; ; i++) {
				char ca = CharAt(a, i), cb = CharAt(b, i);
				if (ca != cb) {
					if (ca == '\0' && cb == '.')
						return -1;
					if (cb == '\0' && ca == '.')
						return 1;
					int idaLen = GetIdLen(a, idStart);
					int idbLen = GetIdLen(b, idStart);
					bool idaIsNum = IndexOfNonNumeric(a, idStart, idaLen) < 0;
					bool idbIsNum = IndexOfNonNumeric(b, idStart, idbLen) < 0;
					// Numeric identifiers have no leading zeros: the longer one is bigger, else the first different digit
					if (idaIsNum && idbIsNum)
						return idaLen != idbLen ? (idaLen > idbLen ? 1 : -1) : (ca > cb ? 1 : -1);
					if (idaIsNum || idbIsNum)
						return idbIsNum ? 1 : -1;
					int minLen = Math.Min(idaLen, idbLen);
					int cmp = string.CompareOrdinal(a, idStart, b, idStart, minLen);
					if (cmp != 0)
						return cmp;
					if (idaLen != idbLen)
						return idaLen > idbLen ? 1 : -1;
					return 0;
				}
				if (ca == '\0')
					break;
				if (ca == '.')
					idStart = i + 1;
			}
			return 0;
		}

		public bool Equals(FxVersion other) => CompareTo(other) == 0;
		public override bool Equals(object? obj) => obj is FxVersion other && Equals(other);
		public override int GetHashCode() => Major ^ (Minor << 8) ^ (Patch << 16) ^ StringComparer.Ordinal.GetHashCode(Pre);
		public static bool operator ==(FxVersion a, FxVersion b) => a.CompareTo(b) == 0;
		public static bool operator !=(FxVersion a, FxVersion b) => a.CompareTo(b) != 0;
		public static bool operator <(FxVersion a, FxVersion b) => a.CompareTo(b) < 0;
		public static bool operator >(FxVersion a, FxVersion b) => a.CompareTo(b) > 0;
		public static bool operator <=(FxVersion a, FxVersion b) => a.CompareTo(b) <= 0;
		public static bool operator >=(FxVersion a, FxVersion b) => a.CompareTo(b) >= 0;
		public static FxVersion Max(FxVersion a, FxVersion b) => a >= b ? a : b;
		public static FxVersion Min(FxVersion a, FxVersion b) => a <= b ? a : b;
	}

	/// <summary>
	/// An assembly or file version in a deps.json file: 2 to 4 numbers, a missing number is -1
	/// </summary>
	readonly struct DepsVersion : IComparable<DepsVersion> {
		public readonly int Major, Minor, Build, Revision;

		public static readonly DepsVersion Empty = new DepsVersion(-1, -1, -1, -1);

		public DepsVersion(int major, int minor, int build, int revision) {
			Major = major;
			Minor = minor;
			Build = build;
			Revision = revision;
		}

		public override string ToString() {
			if (Major < 0)
				return string.Empty;
			if (Minor < 0)
				return $"{Major}";
			if (Build < 0)
				return $"{Major}.{Minor}";
			if (Revision < 0)
				return $"{Major}.{Minor}.{Build}";
			return $"{Major}.{Minor}.{Build}.{Revision}";
		}

		// Returns Empty if it's not a valid version, like the host which keeps the empty version if parse() fails
		public static DepsVersion Parse(string? s) {
			if (String2.IsNullOrEmpty(s))
				return Empty;
			// 2 to 4 numbers. It's parsed without Split(): the string comes from a file (eg. 15 MiB of dots).
			var values = new int[4] { -1, -1, -1, -1 };
			int count = 0, start = 0;
			for (; ; ) {
				if (count == 4)
					return Empty;
				int end = s.IndexOf('.', start);
				int len = (end < 0 ? s.Length : end) - start;
				if (!TryStou(s, start, len, out values[count++]))
					return Empty;
				if (end < 0)
					break;
				start = end + 1;
			}
			if (count < 2)
				return Empty;
			return new DepsVersion(values[0], values[1], values[2], values[3]);
		}

		// All chars are digits and the value fits in an int
		static bool TryStou(string s, int start, int len, out int value) {
			value = -1;
			if (len == 0)
				return false;
			ulong v = 0;
			for (int i = start; i < start + len; i++) {
				char c = s[i];
				if (c < '0' || c > '9')
					return false;
				v = v * 10 + (uint)(c - '0');
				if (v > int.MaxValue)
					return false;
			}
			value = (int)v;
			return true;
		}

		public int CompareTo(DepsVersion other) {
			if (Major != other.Major)
				return Major > other.Major ? 1 : -1;
			if (Minor != other.Minor)
				return Minor > other.Minor ? 1 : -1;
			if (Build != other.Build)
				return Build > other.Build ? 1 : -1;
			if (Revision != other.Revision)
				return Revision > other.Revision ? 1 : -1;
			return 0;
		}
	}
}
