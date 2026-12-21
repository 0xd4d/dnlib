// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Names {
	/// <summary>
	/// The names in the metadata are UTF-8 bytes, and not always valid UTF-8 (obfuscators). <see cref="UTF8String"/>
	/// keeps the bytes of a name, so a name that can't be shown as a string is still written back as it was, and
	/// two names are equal if their bytes are equal. It also has the methods of <see cref="string"/> that are
	/// used most.
	/// </summary>
	public class UTF8StringTests {
		[Fact]
		public void StringAndBytesAreTheSameText() {
			var fromString = new UTF8String("Größe");
			var fromBytes = new UTF8String(Encoding.UTF8.GetBytes("Größe"));

			Assert.Equal("Größe", fromString.String);
			Assert.Equal("Größe", fromBytes.String);
			Assert.Equal("Größe", fromBytes.ToString());
			Assert.Equal(Encoding.UTF8.GetBytes("Größe"), fromString.Data);
			// The number of chars, and the number of bytes
			Assert.Equal(5, fromString.Length);
			Assert.Equal(7, fromString.DataLength);
			Assert.True(fromString == fromBytes);
			Assert.Equal(fromString.GetHashCode(), fromBytes.GetHashCode());
		}

		// 0xFF isn't valid UTF-8. The string has a replacement char, the bytes are kept.
		[Fact]
		public void InvalidUtf8KeepsItsBytes() {
			var first = new UTF8String(new byte[] { (byte)'A', 0xFF });
			var second = new UTF8String(new byte[] { (byte)'A', 0xFE });

			Assert.Equal("A�", first.String);
			Assert.Equal("A�", second.String);
			Assert.Equal(new byte[] { (byte)'A', 0xFF }, first.Data);
			// They look the same as strings, but they're two names
			Assert.False(first == second);
			Assert.False(first.Equals(second));
			Assert.NotEqual(0, first.CompareTo(second));
		}

		[Fact]
		public void NullAndEmpty() {
			UTF8String? none = null;
			var noData = new UTF8String((byte[])null!);

			Assert.True(UTF8String.IsNull(none));
			Assert.True(UTF8String.IsNull(noData));
			Assert.False(UTF8String.IsNull(UTF8String.Empty));
			Assert.True(UTF8String.IsNullOrEmpty(none));
			Assert.True(UTF8String.IsNullOrEmpty(noData));
			Assert.True(UTF8String.IsNullOrEmpty(UTF8String.Empty));
			Assert.False(UTF8String.IsNullOrEmpty(new UTF8String("a")));
			Assert.Equal(0, noData.DataLength);
			// The string of a UTF8String without data is empty, never null (ToSystemString() returns null)
			Assert.Equal("", noData.String);
			Assert.Equal("", new UTF8String((string)null!).String);
			Assert.Equal("", noData.ToString());
			Assert.Equal(0, noData.Length);
			Assert.Equal(0, UTF8String.Empty.Length);

			Assert.Null(UTF8String.ToSystemString(none));
			Assert.Null(UTF8String.ToSystemString(noData));
			Assert.Equal("", UTF8String.ToSystemString(UTF8String.Empty));
			Assert.Equal("", UTF8String.ToSystemStringOrEmpty(none));
			Assert.Equal("a", UTF8String.ToSystemStringOrEmpty(new UTF8String("a")));
			Assert.Equal(0, UTF8String.GetHashCode(none));
			// No name and an empty name have the same hash code, but they aren't equal
			Assert.Equal(UTF8String.GetHashCode(none), UTF8String.GetHashCode(UTF8String.Empty));
			Assert.False(UTF8String.Equals(none, UTF8String.Empty));
			Assert.True(UTF8String.Equals(none, null));
		}

		[Fact]
		public void ConversionsFromAndToString() {
			UTF8String? fromString = "text";
			string? toString = new UTF8String("text");
			UTF8String? fromNull = (string?)null;
			string? toNull = (UTF8String?)null;

			Assert.Equal("text", fromString.String);
			Assert.Equal("text", toString);
			Assert.Null(fromNull);
			Assert.Null(toNull);
		}

		[Fact]
		public void ComparisonOperators() {
			var a = new UTF8String("a");
			var sameA = new UTF8String("a");
			var b = new UTF8String("b");
			UTF8String? none = null;

			Assert.True(a == sameA && !(a != sameA));
			Assert.True(a != b && !(a == b));
			Assert.True(a < b && a <= b && b > a && b >= a && a <= sameA && a >= sameA);
			Assert.False(a > b || b < a);
			// With a string on either side. The test is for these operators: a pattern (IDE0078) wouldn't call them.
#pragma warning disable IDE0078
			Assert.True(a == "a" && "a" == a && a != "b" && "b" != a);
			Assert.False(a == "b" || "b" == a || a != "a" || "a" != a);
			// null is less than every string, and equal to null
			Assert.True(none == (UTF8String?)null && none < a && a > none && none != a);
			Assert.True(none == (string?)null && (string?)null == none);
#pragma warning restore IDE0078

			Assert.True(a.Equals((object)sameA));
			Assert.False(a.Equals((object)b));
			// A string is converted to a UTF8String, but a string in an object variable is another kind of object
			Assert.True(a.Equals("a"));
			Assert.False(a.Equals((object)"a"));
			Assert.False(a.Equals((object?)null));
			Assert.True(a.CompareTo(b) < 0 && b.CompareTo(a) > 0 && a.CompareTo(sameA) == 0);
			Assert.True(a.CompareTo("b") < 0);
		}

		// The methods without a StringComparison or CultureInfo argument don't use the current culture (the methods of
		// System.String with the same name do). A culture's comparison ignores a soft hyphen (U+00AD) and has 'a'
		// before 'B', and the upper case 'i' of Turkish is U+0130.
		[Fact]
		public void MethodsWithoutACultureArgumentAreOrdinal() {
			var text = new UTF8String("ab\u00ADcd");

			Assert.False(text.StartsWith("\u00ADab"));
			Assert.False(text.StartsWith("abc"));
			Assert.True(text.StartsWith("ab\u00AD"));
			Assert.False(text.EndsWith("cd\u00AD"));
			Assert.False(text.EndsWith("bcd"));
			Assert.True(text.EndsWith("\u00ADcd"));
			Assert.Equal(2, text.IndexOf("\u00AD"));
			Assert.Equal(-1, text.IndexOf("bc"));
			Assert.Equal(-1, text.IndexOf("bc", 1));
			Assert.Equal(-1, text.IndexOf("bc", 1, 4));
			Assert.Equal(2, text.LastIndexOf("\u00AD"));
			Assert.Equal(-1, text.LastIndexOf("bc"));
			Assert.Equal(-1, text.LastIndexOf("bc", 4));
			Assert.Equal(-1, text.LastIndexOf("bc", 4, 5));
			Assert.True(new UTF8String("a").CompareTo("B") > 0);
			Assert.True(new UTF8String("ab").CompareTo("a\u00ADb") < 0);

			var thread = System.Threading.Thread.CurrentThread;
			var oldCulture = thread.CurrentCulture;
			thread.CurrentCulture = new CultureInfo("tr-TR");
			try {
				// The overloads without a culture are tested: they use the invariant culture
#pragma warning disable CA1304 // Specify CultureInfo
				Assert.Equal("I", new UTF8String("i").ToUpper().String);
				Assert.Equal("i", new UTF8String("I").ToLower().String);
#pragma warning restore CA1304
			}
			finally {
				thread.CurrentCulture = oldCulture;
			}
		}

		// The bytes are compared, not the chars: the order is the order of the Unicode code points
		[Fact]
		public void StringsAreOrderedByTheirBytes() {
			var names = new[] { "b", "B", "a", "ä", "", "ab" }.Select(a => new UTF8String(a)).ToList();

			names.Sort();

			Assert.Equal(new[] { "", "B", "a", "ab", "b", "ä" }, names.Select(a => a.String));
		}

		[Fact]
		public void CaseInsensitiveComparison() {
			Assert.True(UTF8String.CaseInsensitiveEquals(new UTF8String("Name"), new UTF8String("NAME")));
			Assert.False(UTF8String.CaseInsensitiveEquals(new UTF8String("Name"), new UTF8String("Names")));
			Assert.True(UTF8String.CaseInsensitiveEquals(null, null));
			Assert.False(UTF8String.CaseInsensitiveEquals(null, UTF8String.Empty));
			Assert.True(UTF8String.CaseInsensitiveCompareTo(null, new UTF8String("a")) < 0);
			Assert.True(UTF8String.CaseInsensitiveCompareTo(new UTF8String("a"), null) > 0);
			Assert.True(UTF8String.CaseInsensitiveCompareTo(new UTF8String("a"), new UTF8String("B")) < 0);
		}

		[Fact]
		public void EqualityComparerIsForDictionaries() {
			var dictionary = new Dictionary<UTF8String, int>(UTF8StringEqualityComparer.Instance) { { new UTF8String("key"), 1 } };

			Assert.Equal(1, dictionary[new UTF8String(Encoding.UTF8.GetBytes("key"))]);
			Assert.False(dictionary.ContainsKey(new UTF8String("Key")));
			Assert.True(UTF8StringEqualityComparer.Instance.Equals(null, null));
			Assert.Equal(0, UTF8StringEqualityComparer.Instance.GetHashCode(null));
		}

		// The methods with the names of string's methods do what string's methods do
		[Fact]
		public void StringMethods() {
			const string text = "Hello, hello";
			var name = new UTF8String(text);
			var invariant = CultureInfo.InvariantCulture;

			Assert.True(name.Contains("lo, h"));
			Assert.False(name.Contains("HELLO"));
			Assert.True(name.StartsWith("Hello") && !name.StartsWith("hello"));
			Assert.True(name.StartsWith("hello", ignoreCase: true, invariant));
			Assert.True(name.StartsWith("HELLO", StringComparison.OrdinalIgnoreCase));
			Assert.True(name.EndsWith("hello") && !name.EndsWith("Hello"));
			Assert.True(name.EndsWith("HELLO", ignoreCase: true, invariant));
			Assert.True(name.EndsWith("HELLO", StringComparison.OrdinalIgnoreCase));

			Assert.Equal(text.IndexOf('l'), name.IndexOf('l'));
			Assert.Equal(text.IndexOf('l', 4), name.IndexOf('l', 4));
			Assert.Equal(text.IndexOf('l', 4, 3), name.IndexOf('l', 4, 3));
			Assert.Equal(text.IndexOf("hello", StringComparison.Ordinal), name.IndexOf("hello"));
			Assert.Equal(text.IndexOf("ello", 2, StringComparison.Ordinal), name.IndexOf("ello", 2));
			Assert.Equal(text.IndexOf("ello", 2, 4, StringComparison.Ordinal), name.IndexOf("ello", 2, 4));
			Assert.Equal(0, name.IndexOf("HELLO", StringComparison.OrdinalIgnoreCase));
			Assert.Equal(7, name.IndexOf("HELLO", 1, StringComparison.OrdinalIgnoreCase));
			Assert.Equal(-1, name.IndexOf("HELLO", 1, 5, StringComparison.OrdinalIgnoreCase));

			Assert.Equal(text.LastIndexOf('l'), name.LastIndexOf('l'));
			Assert.Equal(text.LastIndexOf('l', 5), name.LastIndexOf('l', 5));
			Assert.Equal(text.LastIndexOf('l', 5, 2), name.LastIndexOf('l', 5, 2));
			Assert.Equal(text.LastIndexOf("ello", StringComparison.Ordinal), name.LastIndexOf("ello"));
			Assert.Equal(text.LastIndexOf("ello", 6, StringComparison.Ordinal), name.LastIndexOf("ello", 6));
			Assert.Equal(text.LastIndexOf("ello", 6, 6, StringComparison.Ordinal), name.LastIndexOf("ello", 6, 6));
			Assert.Equal(7, name.LastIndexOf("HELLO", StringComparison.OrdinalIgnoreCase));
			Assert.Equal(0, name.LastIndexOf("HELLO", 6, StringComparison.OrdinalIgnoreCase));
			Assert.Equal(-1, name.LastIndexOf("HELLO", 6, 3, StringComparison.OrdinalIgnoreCase));
		}

		// The methods that return a changed string return a new UTF8String
		[Fact]
		public void MethodsThatReturnAnotherString() {
			var name = new UTF8String(" Hello ");

			Assert.Equal("Hello", name.Trim().String);
			Assert.Equal(" He--llo ", name.Insert(3, "--").String);
			Assert.Equal(" He", name.Remove(3).String);
			Assert.Equal(" Heo ", name.Remove(3, 2).String);
			Assert.Equal(" HeLLo ", name.Replace('l', 'L').String);
			Assert.Equal(" Help ", name.Replace("lo", "p").String);
			Assert.Equal("llo ", name.Substring(3).String);
			Assert.Equal("ll", name.Substring(3, 2).String);
#pragma warning disable CA1304 // Specify CultureInfo: the overload without a culture is tested
			Assert.Equal(" hello ", name.ToLower().String);
#pragma warning restore CA1304
			Assert.Equal(" hello ", name.ToLower(CultureInfo.InvariantCulture).String);
			Assert.Equal(" hello ", name.ToLowerInvariant().String);
#pragma warning disable CA1304 // Specify CultureInfo: the overload without a culture is tested
			Assert.Equal(" HELLO ", name.ToUpper().String);
#pragma warning restore CA1304
			Assert.Equal(" HELLO ", name.ToUpper(CultureInfo.InvariantCulture).String);
			Assert.Equal(" HELLO ", name.ToUpperInvariant().String);
			// The original isn't changed
			Assert.Equal(" Hello ", name.String);
		}

		// Length is the length of String (UTF-16 code units), but the string isn't created to get it
		[Theory]
		[InlineData(new byte[0])]
		[InlineData(new byte[] { 0x61, 0x62, 0x63 })]
		[InlineData(new byte[] { 0xC3, 0xA9, 0x61 })]
		[InlineData(new byte[] { 0xE2, 0x82, 0xAC })]
		[InlineData(new byte[] { 0xF0, 0x9F, 0x98, 0x80, 0x61 })]
		[InlineData(new byte[] { 0x61, 0xFF, 0x62 })]
		[InlineData(new byte[] { 0xC3 })]
		[InlineData(new byte[] { 0xF0, 0x9F, 0x98 })]
		[InlineData(new byte[] { 0xED, 0xA0, 0x80 })]
		[InlineData(new byte[] { 0x80, 0x80, 0xE2, 0x82 })]
		[InlineData(new byte[] { 0x00, 0x61, 0x00 })]
		public void LengthIsTheLengthOfTheStringBeforeAndAfterTheStringIsCreated(byte[] data) {
			var utf8 = new UTF8String(data);
			int lengthBefore = utf8.Length;
			Assert.Equal(lengthBefore, utf8.Length);
			Assert.Equal(utf8.String.Length, lengthBefore);
			// Only data without bytes is an empty string
			Assert.Equal(data.Length == 0, new UTF8String(data).IsEmpty);
			Assert.Equal(utf8.String.Length == 0, utf8.IsEmpty);
			Assert.Equal(utf8.String.Length, utf8.Length);
			Assert.Equal(System.Text.Encoding.UTF8.GetString(data).Length, new UTF8String(data).Length);
		}

		[Fact]
		public void LengthOfAStringWithoutDataIsZero() {
			Assert.Equal(0, new UTF8String((byte[])null!).Length);
			Assert.Equal(0, UTF8String.Empty.Length);
			Assert.Equal(3, new UTF8String("abc").Length);
			Assert.True(new UTF8String((byte[])null!).IsEmpty);
			Assert.True(UTF8String.Empty.IsEmpty);
			Assert.True(new UTF8String("").IsEmpty);
			Assert.False(new UTF8String("abc").IsEmpty);
		}
	}
}
