// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Diagnostics.CodeAnalysis;

namespace dnlib.W32Resources {
	/// <summary>
	/// A Win32 resource name. It can be either an integer or a string.
	/// </summary>
	public readonly struct ResourceName : IComparable<ResourceName>, IEquatable<ResourceName> {
		readonly int id;
		readonly string? name;

		/// <summary>
		/// <c>true</c> if <see cref="Id"/> is valid
		/// </summary>
		[MemberNotNullWhen(false, nameof(name), nameof(Name))]
		public bool HasId => name is null;

		/// <summary>
		/// <c>true</c> if <see cref="Name"/> is valid
		/// </summary>
		[MemberNotNullWhen(true, nameof(name), nameof(Name))]
		public bool HasName => name is not null;

		/// <summary>
		/// The ID. It's only valid if <see cref="HasId"/> is <c>true</c>
		/// </summary>
		public int Id => id;

		/// <summary>
		/// The name. It's only valid if <see cref="HasName"/> is <c>true</c>
		/// </summary>
		public string? Name => name;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="id">ID</param>
		public ResourceName(int id) {
			this.id = id;
			name = null;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name</param>
		public ResourceName(string name) {
			id = 0;
			this.name = name;
		}

		/// <summary>Converts input to a <see cref="ResourceName"/></summary>
		public static implicit operator ResourceName(int id) => new(id);

		/// <summary>Converts input to a <see cref="ResourceName"/></summary>
		public static implicit operator ResourceName(string name) => new(name);

		/// <summary>Overloaded operator</summary>
		public static bool operator <(ResourceName left, ResourceName right) => left.CompareTo(right) < 0;

		/// <summary>Overloaded operator</summary>
		public static bool operator <=(ResourceName left, ResourceName right) => left.CompareTo(right) <= 0;

		/// <summary>Overloaded operator</summary>
		public static bool operator >(ResourceName left, ResourceName right) => left.CompareTo(right) > 0;

		/// <summary>Overloaded operator</summary>
		public static bool operator >=(ResourceName left, ResourceName right) => left.CompareTo(right) >= 0;

		/// <summary>Overloaded operator</summary>
		public static bool operator ==(ResourceName left, ResourceName right) => left.Equals(right);

		/// <summary>Overloaded operator</summary>
		public static bool operator !=(ResourceName left, ResourceName right) => !left.Equals(right);

		/// <inheritdoc/>
		public int CompareTo(ResourceName other) {
			if (HasId != other.HasId) {
				// Sort names before ids
				return HasName ? -1 : 1;
			}
			if (HasId)
				return id.CompareTo(other.id);
			return CompareNames(name, other.name!);
		}

		// Same result as string.CompareOrdinal(a.ToUpperInvariant(), b.ToUpperInvariant()) but it only
		// allocates if a name isn't ASCII: ToUpperInvariant() only changes a-z in an ASCII string.
		static int CompareNames(string a, string b) {
			if ((object)a == b)
				return 0;
			if (!IsAscii(a) || !IsAscii(b))
				return string.CompareOrdinal(a.ToUpperInvariant(), b.ToUpperInvariant());
			int length = Math.Min(a.Length, b.Length);
			for (int i = 0; i < length; i++) {
				int diff = ToUpperAscii(a[i]) - ToUpperAscii(b[i]);
				if (diff != 0)
					return diff;
			}
			return a.Length - b.Length;
		}

		static bool IsAscii(string s) {
			foreach (char c in s) {
				if (c >= 0x80)
					return false;
			}
			return true;
		}

		static char ToUpperAscii(char c) => c is >= 'a' and <= 'z' ? (char)(c - ('a' - 'A')) : c;

		/// <inheritdoc/>
		public bool Equals(ResourceName other) => CompareTo(other) == 0;

		/// <inheritdoc/>
		public override bool Equals(object? obj) {
			if (obj is not ResourceName)
				return false;
			return Equals((ResourceName)obj);
		}

		/// <inheritdoc/>
		public override int GetHashCode() {
			if (HasId)
				return id;
			// Names are compared without case, see CompareTo(): the hash of the uppercased name, which is only
			// created if the name isn't ASCII
			bool isAscii = IsAscii(name);
			var upper = isAscii ? name : name.ToUpperInvariant();
			uint hash = 2166136261;
			foreach (char c in upper)
				hash = unchecked((hash ^ (isAscii ? ToUpperAscii(c) : c)) * 16777619);
			return unchecked((int)hash);
		}

		/// <inheritdoc/>
		public override string ToString() => HasId ? id.ToString(CultureInfo.InvariantCulture) : name;
	}
}
