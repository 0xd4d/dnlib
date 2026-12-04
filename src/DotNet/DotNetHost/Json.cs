// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text;
using dnlib.IO;

namespace dnlib.DotNet.DotNetHost {
	enum JsonKind : byte {
		Null,
		False,
		True,
		Number,
		String,
		Array,
		Object,
	}

	/// <summary>
	/// A JSON value. Objects keep the order of their members and duplicate names: like the .NET host,
	/// <see cref="this[string]"/> returns the first member with the name.
	/// </summary>
	sealed class JsonValue {
		public static readonly JsonValue Null = new JsonValue(JsonKind.Null, null, null, null);
		public static readonly JsonValue False = new JsonValue(JsonKind.False, null, null, null);
		public static readonly JsonValue True = new JsonValue(JsonKind.True, null, null, null);
		public static readonly JsonValue EmptyObject = new JsonValue(JsonKind.Object, null, null, Array2.Empty<KeyValuePair<string, JsonValue>>());
		public static readonly JsonValue EmptyArray = new JsonValue(JsonKind.Array, null, Array2.Empty<JsonValue>(), null);

		public readonly JsonKind Kind;
		// The string or the number's text
		readonly string? text;
		readonly JsonValue[]? elements;
		readonly KeyValuePair<string, JsonValue>[]? members;
		Dictionary<string, JsonValue>? memberDict;

		JsonValue(JsonKind kind, string? text, JsonValue[]? elements, KeyValuePair<string, JsonValue>[]? members) {
			Kind = kind;
			this.text = text;
			this.elements = elements;
			this.members = members;
		}

		public static JsonValue CreateString(string value) => new JsonValue(JsonKind.String, value, null, null);
		public static JsonValue CreateNumber(string text) => new JsonValue(JsonKind.Number, text, null, null);
		public static JsonValue CreateArray(List<JsonValue> elements) => new JsonValue(JsonKind.Array, null, elements.ToArray(), null);
		public static JsonValue CreateObject(List<KeyValuePair<string, JsonValue>> members) => new JsonValue(JsonKind.Object, null, null, members.ToArray());

		public bool IsObject => Kind == JsonKind.Object;
		public bool IsArray => Kind == JsonKind.Array;
		[MemberNotNullWhen(true, nameof(String))]
		public bool IsString => Kind == JsonKind.String;
		public bool IsBool => Kind == JsonKind.True || Kind == JsonKind.False;

		/// <summary>
		/// The string or <c>null</c> if it's not a string. Like the host (it uses the C string), it ends at the
		/// first NUL char (<c>\u0000</c>).
		/// </summary>
		public string? String => Kind == JsonKind.String ? CString(text!) : null;

		/// <summary>
		/// A string as the host sees it in a C string: up to the first NUL char. Use it for a member name that
		/// is data (eg. a file name). A lookup (<see cref="this[string]"/>) compares the whole name like the host.
		/// </summary>
		public static string CString(string s) {
			int i = s.IndexOf('\0');
			return i < 0 ? s : s.Substring(0, i);
		}

		/// <summary>
		/// The text of a number or <c>null</c> if it's not a number
		/// </summary>
		public string? NumberText => Kind == JsonKind.Number ? text : null;

		/// <summary>
		/// The elements of an array (empty if it's not an array). Don't modify it, values are shared.
		/// </summary>
		public IList<JsonValue> Elements => elements ?? Array2.Empty<JsonValue>();

		/// <summary>
		/// The members of an object in file order (empty if it's not an object). Don't modify it, values are shared.
		/// </summary>
		public IList<KeyValuePair<string, JsonValue>> Members =>
			members ?? Array2.Empty<KeyValuePair<string, JsonValue>>();

		/// <summary>
		/// Gets the first member with the name (case sensitive) or <c>null</c> if it's not an object or there's no such member
		/// </summary>
		/// <param name="name">Name</param>
		/// <returns></returns>
		public JsonValue? this[string name] {
			get {
				if (members is null)
					return null;
				if (members.Length <= 8) {
					foreach (var kv in members) {
						if (StringComparer.Ordinal.Equals(kv.Key, name))
							return kv.Value;
					}
					return null;
				}
				if (memberDict is null) {
					var dict = new Dictionary<string, JsonValue>(members.Length, StringComparer.Ordinal);
					foreach (var kv in members) {
						if (!dict.ContainsKey(kv.Key))
							dict.Add(kv.Key, kv.Value);
					}
					memberDict = dict;
				}
				return memberDict.TryGetValue(name, out var value) ? value : null;
			}
		}

		/// <summary>
		/// Gets the string of a member or <c>null</c> if it doesn't exist or isn't a string
		/// </summary>
		/// <param name="name">Name</param>
		/// <returns></returns>
		public string? GetString(string name) => this[name]?.String;

		/// <summary>
		/// The compact JSON text of the value like the .NET host writes it (no spaces; '"', '\\' and control chars
		/// are escaped, other chars aren't). A number is its text in the file (the host writes the parsed value, eg.
		/// 1e5 is 100000.0).
		/// </summary>
		public string ToJsonText() {
			var sb = new StringBuilder();
			Write(sb);
			return sb.ToString();
		}

		void Write(StringBuilder sb) {
			switch (Kind) {
			case JsonKind.Null: sb.Append("null"); break;
			case JsonKind.False: sb.Append("false"); break;
			case JsonKind.True: sb.Append("true"); break;
			case JsonKind.Number: sb.Append(text); break;
			case JsonKind.String: WriteString(sb, text!); break;
			case JsonKind.Array:
				sb.Append('[');
				for (int i = 0; i < Elements.Count; i++) {
					if (i != 0)
						sb.Append(',');
					Elements[i].Write(sb);
				}
				sb.Append(']');
				break;
			case JsonKind.Object:
				sb.Append('{');
				for (int i = 0; i < Members.Count; i++) {
					if (i != 0)
						sb.Append(',');
					WriteString(sb, Members[i].Key);
					sb.Append(':');
					Members[i].Value.Write(sb);
				}
				sb.Append('}');
				break;
			}
		}

		static void WriteString(StringBuilder sb, string s) {
			sb.Append('"');
			foreach (var c in s) {
				switch (c) {
				case '"': sb.Append("\\\""); break;
				case '\\': sb.Append("\\\\"); break;
				case '\b': sb.Append("\\b"); break;
				case '\f': sb.Append("\\f"); break;
				case '\n': sb.Append("\\n"); break;
				case '\r': sb.Append("\\r"); break;
				case '\t': sb.Append("\\t"); break;
				default:
					if (c < 0x20)
						sb.Append("\\u00").Append(((int)c).ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
					else
						sb.Append(c);
					break;
				}
			}
			sb.Append('"');
		}
	}

	/// <summary>
	/// The number of bytes that the JSON files of a group (eg. the frameworks' files) may have together. Real files are
	/// small, a hostile .NET directory can have many frameworks whose files are links to one huge file.
	/// </summary>
	sealed class JsonReadBudget {
		public long Remaining;
		public JsonReadBudget(long bytes) => Remaining = bytes;
	}

	/// <summary>
	/// The last JSON file that was read: <see cref="AssemblyResolverFactory"/> reads an app's deps.json file to find the
	/// app and to check if it has a file, and then the resolver reads it. One file is kept (a directory can have many apps).
	/// </summary>
	sealed class JsonFileCache {
		string? lastPath;
		JsonValue? lastValue;

		/// <summary>
		/// The bytes that can still be read (a file that's bigger isn't read, it's <c>null</c>), or <c>null</c> if there's
		/// no limit. The factory reads the deps.json files of a directory's apps: a hostile directory can have many
		/// (eg. links to one 16 MiB file).
		/// </summary>
		public long? ReadBudget;

		public JsonValue? Read(string path) {
			string fullPath;
			try {
				fullPath = Path.GetFullPath(path);
			}
			catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is NotSupportedException || ex is System.Security.SecurityException) {
				return null;
			}
			if (!StringComparer.Ordinal.Equals(fullPath, lastPath)) {
				if (ReadBudget is long budget) {
					lastValue = JsonReader.TryReadFile(fullPath, ref budget);
					ReadBudget = budget;
				}
				else
					lastValue = JsonReader.TryReadFile(fullPath);
				lastPath = fullPath;
			}
			return lastValue;
		}

		/// <summary>
		/// No more read limit. A file that wasn't read because of the limit is read again.
		/// </summary>
		public void RemoveReadBudget() {
			ReadBudget = null;
			if (lastValue is null)
				lastPath = null;
		}

		public static JsonValue? Read(JsonFileCache? cache, string path) => cache is not null ? cache.Read(path) : JsonReader.TryReadFile(path);
	}

	/// <summary>
	/// Reads JSON like the .NET host does: UTF-8, an optional UTF-8 BOM, <c>//</c> and <c>/* */</c> comments, anything after the root value is
	/// ignored, and the root must be an object. The files are untrusted: nesting is limited and no exception
	/// other than <see cref="IOException"/>-like file errors escapes, a parse error returns <c>null</c>.
	/// </summary>
	static class JsonReader {
		// The host has no limit (it's recursive too). dnlib doesn't read a deeper file on purpose (a stack overflow can't be
		// caught). Real runtimeconfig.json and deps.json files nest less than 10 levels.
		internal const int MaxDepth = 128;

		// A runtimeconfig.json or deps.json larger than this isn't read. Real deps.json files are less than 1 MiB.
		internal const long MaxFileSize = 16 * 1024 * 1024;

		// Short numbers and strings that are in the file more than once are one JsonValue (they're immutable), and so
		// are empty objects and arrays: eg. a file with only "0," uses 8 bytes (a list element) per 2 bytes
		internal const int MaxSharedLength = 32;

		// More values than this isn't a real file (a 3 MiB deps.json has about 150,000), it limits the memory to about 100 MiB
		internal const int MaxValues = 1000000;

		/// <summary>
		/// Reads a JSON file. Returns <c>null</c> if the file doesn't exist, can't be read, is empty (eg. a FIFO), is too big or isn't valid.
		/// </summary>
		/// <param name="filename">Filename</param>
		/// <returns></returns>
		public static JsonValue? TryReadFile(string filename) {
			long budget = long.MaxValue;
			return TryReadFile(filename, ref budget);
		}

		/// <summary>
		/// Reads a JSON file if <paramref name="budget"/> is null or the file's size is at most its remaining bytes
		/// </summary>
		public static JsonValue? TryReadFile(string filename, JsonReadBudget? budget) =>
			budget is null ? TryReadFile(filename) : TryReadFile(filename, ref budget.Remaining);

		/// <summary>
		/// Reads a JSON file if its size is at most <paramref name="budget"/> bytes, its size is subtracted from it
		/// </summary>
		public static JsonValue? TryReadFile(string filename, ref long budget) {
			// Checked before the file is opened: opening a FIFO (size 0) or a link to a pipe blocks
			if (!RegularFile.HasData(filename))
				return null;
			byte[] data;
			try {
				using (var stream = new FileStream(filename, FileMode.Open, FileAccess.Read, FileShare.Read)) {
					if (stream.Length > MaxFileSize || stream.Length > budget)
						return null;
					budget -= stream.Length;
					data = new byte[stream.Length];
					int offset = 0;
					while (offset < data.Length) {
						int read = stream.Read(data, offset, data.Length - offset);
						if (read <= 0)
							return null;
						offset += read;
					}
				}
			}
			catch (IOException) {
				return null;
			}
			catch (UnauthorizedAccessException) {
				return null;
			}
			catch (ArgumentException) {
				// Invalid path chars
				return null;
			}
			catch (NotSupportedException) {
				// Eg. a ':' in the path on .NET Framework
				return null;
			}
			catch (System.Security.SecurityException) {
				return null;
			}
			return TryParse(data);
		}

		/// <summary>
		/// Parses JSON. Returns <c>null</c> if it's not valid or if the root isn't an object.
		/// </summary>
		/// <param name="data">UTF-8 data</param>
		/// <returns></returns>
		public static JsonValue? TryParse(byte[] data) {
			// The host skips a UTF-8 BOM, then RapidJSON's input stream skips the bytes EF, BB and BF if they're there
			// (each one, eg. a second BOM or only EF BB)
			int start = 0;
			if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
				start = 3;
			if (start < data.Length && data[start] == 0xEF)
				start++;
			if (start < data.Length && data[start] == 0xBB)
				start++;
			if (start < data.Length && data[start] == 0xBF)
				start++;
			var parser = new Parser(data, start);
			var value = parser.ParseRoot();
			if (value is null || !value.IsObject)
				return null;
			return value;
		}

		struct Parser {
			readonly byte[] data;
			int pos;
			StringBuilder? sb;
			byte[]? utf8Buffer;
			Dictionary<string, JsonValue>? sharedNumbers;
			Dictionary<string, JsonValue>? sharedStrings;
			int valueCount;

			public Parser(byte[] data, int pos) {
				this.data = data;
				this.pos = pos;
				sb = null;
				utf8Buffer = null;
				sharedNumbers = null;
				sharedStrings = null;
				valueCount = 0;
			}

			static JsonValue Share(ref Dictionary<string, JsonValue>? dict, string text, Func<string, JsonValue> create) {
				if (text.Length > MaxSharedLength)
					return create(text);
				dict ??= new Dictionary<string, JsonValue>(StringComparer.Ordinal);
				if (!dict.TryGetValue(text, out var value))
					dict.Add(text, value = create(text));
				return value;
			}

			public JsonValue? ParseRoot() {
				if (!SkipWhitespaceAndComments())
					return null;
				// kParseStopWhenDoneFlag: whatever follows the root value is ignored
				return ParseValue(0);
			}

			// Returns false if there's an unterminated or invalid comment
			bool SkipWhitespaceAndComments() {
				var d = data;
				while (pos < d.Length) {
					byte b = d[pos];
					if (b == ' ' || b == '\t' || b == '\n' || b == '\r') {
						pos++;
						continue;
					}
					if (b != '/')
						return true;
					if (pos + 1 >= d.Length)
						return false;
					if (d[pos + 1] == '*') {
						int i = pos + 2;
						for (; ; i++) {
							if (i + 1 >= d.Length)
								return false;
							if (d[i] == '*' && d[i + 1] == '/')
								break;
						}
						pos = i + 2;
					}
					else if (d[pos + 1] == '/') {
						int i = pos + 2;
						while (i < d.Length && d[i] != '\n')
							i++;
						pos = i;
					}
					else
						return false;
				}
				return true;
			}

			JsonValue? ParseValue(int depth) {
				if (pos >= data.Length || ++valueCount > MaxValues)
					return null;
				switch (data[pos]) {
				case (byte)'{': return depth >= MaxDepth ? null : ParseObject(depth + 1);
				case (byte)'[': return depth >= MaxDepth ? null : ParseArray(depth + 1);
				case (byte)'"':
					var s = ParseString();
					return s is null ? null : Share(ref sharedStrings, s, JsonValue.CreateString);
				case (byte)'t': return ParseLiteral("true", JsonValue.True);
				case (byte)'f': return ParseLiteral("false", JsonValue.False);
				case (byte)'n': return ParseLiteral("null", JsonValue.Null);
				default: return ParseNumber();
				}
			}

			JsonValue? ParseLiteral(string literal, JsonValue value) {
				if (data.Length - pos < literal.Length)
					return null;
				for (int i = 0; i < literal.Length; i++) {
					if (data[pos + i] != literal[i])
						return null;
				}
				pos += literal.Length;
				return value;
			}

			JsonValue? ParseObject(int depth) {
				pos++;  // '{'
				if (!SkipWhitespaceAndComments())
					return null;
				if (pos < data.Length && data[pos] == '}') {
					pos++;
					return JsonValue.EmptyObject;
				}
				var members = new List<KeyValuePair<string, JsonValue>>();
				for (; ; ) {
					if (pos >= data.Length || data[pos] != '"')
						return null;
					var name = ParseString();
					if (name is null)
						return null;
					if (!SkipWhitespaceAndComments())
						return null;
					if (pos >= data.Length || data[pos] != ':')
						return null;
					pos++;
					if (!SkipWhitespaceAndComments())
						return null;
					var value = ParseValue(depth);
					if (value is null)
						return null;
					members.Add(new KeyValuePair<string, JsonValue>(name, value));
					if (!SkipWhitespaceAndComments())
						return null;
					if (pos >= data.Length)
						return null;
					if (data[pos] == ',') {
						pos++;
						if (!SkipWhitespaceAndComments())
							return null;
						continue;
					}
					if (data[pos] == '}') {
						pos++;
						return JsonValue.CreateObject(members);
					}
					return null;
				}
			}

			JsonValue? ParseArray(int depth) {
				pos++;  // '['
				if (!SkipWhitespaceAndComments())
					return null;
				if (pos < data.Length && data[pos] == ']') {
					pos++;
					return JsonValue.EmptyArray;
				}
				var elements = new List<JsonValue>();
				for (; ; ) {
					var value = ParseValue(depth);
					if (value is null)
						return null;
					elements.Add(value);
					if (!SkipWhitespaceAndComments())
						return null;
					if (pos >= data.Length)
						return null;
					if (data[pos] == ',') {
						pos++;
						if (!SkipWhitespaceAndComments())
							return null;
						continue;
					}
					if (data[pos] == ']') {
						pos++;
						return JsonValue.CreateArray(elements);
					}
					return null;
				}
			}

			// -?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]+)?
			JsonValue? ParseNumber() {
				var d = data;
				int start = pos;
				int i = pos;
				if (i < d.Length && d[i] == '-')
					i++;
				if (i >= d.Length)
					return null;
				int intStart = i;
				if (d[i] == '0')
					i++;
				else if (d[i] >= '1' && d[i] <= '9') {
					while (i < d.Length && IsDigit(d[i]))
						i++;
				}
				else
					return null;
				int intEnd = i;
				int fracDigits = 0;
				if (i < d.Length && d[i] == '.') {
					i++;
					if (i >= d.Length || !IsDigit(d[i]))
						return null;
					while (i < d.Length && IsDigit(d[i])) {
						i++;
						fracDigits++;
					}
				}
				// Like the host: the integer digits are a double, too many is an error (the exponent can't make it
				// smaller), and so is a positive exponent > 308 + the fraction digits (eg. 0e400)
				if (intEnd - intStart > 308 && double.IsInfinity(ParseDouble(d, intStart, intEnd - intStart)))
					return null;
				if (i < d.Length && (d[i] == 'e' || d[i] == 'E')) {
					i++;
					bool expMinus = false;
					if (i < d.Length && (d[i] == '+' || d[i] == '-'))
						expMinus = d[i++] == '-';
					if (i >= d.Length || !IsDigit(d[i]))
						return null;
					long exp = 0;
					while (i < d.Length && IsDigit(d[i])) {
						if (exp < int.MaxValue)
							exp = exp * 10 + (d[i] - '0');
						i++;
					}
					if (!expMinus && exp > 308L + fracDigits)
						return null;
				}
				pos = i;
				var text = Encoding.ASCII.GetString(d, start, i - start);
				// Like the host: a number too big for a double is an error (.NET returns infinity, .NET Framework fails)
				if (!double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value) ||
					double.IsInfinity(value))
					return null;
				return Share(ref sharedNumbers, text, JsonValue.CreateNumber);
			}

			static bool IsDigit(byte b) => b >= '0' && b <= '9';

			static double ParseDouble(byte[] d, int start, int length) {
				double.TryParse(Encoding.ASCII.GetString(d, start, length), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value);
				// .NET Framework fails (0) instead of returning infinity
				return value == 0 && length > 1 ? double.PositiveInfinity : value;
			}

			// Returns null if it's invalid. Like the host, the UTF-8 bytes aren't validated, an invalid sequence
			// becomes U+FFFD.
			string? ParseString() {
				var d = data;
				pos++;  // '"'
				int start = pos;
				int i = pos;
				// Fast path: no escapes
				while (i < d.Length) {
					byte b = d[i];
					if (b == '"') {
						pos = i + 1;
						return Encoding.UTF8.GetString(d, start, i - start);
					}
					if (b == '\\')
						break;
					if (b < 0x20)
						return null;
					i++;
				}
				if (i >= d.Length)
					return null;

				// Slow path: decode escapes. Raw bytes are collected and decoded as UTF-8 so a multi-byte
				// sequence that is split by nothing is decoded correctly.
				var buf = utf8Buffer ??= new byte[64];
				int bufLen = 0;
				var result = sb ??= new StringBuilder();
				result.Length = 0;
				AppendBytes(ref buf, ref bufLen, d, start, i - start);
				while (i < d.Length) {
					byte b = d[i];
					if (b == '"') {
						FlushBytes(result, buf, ref bufLen);
						pos = i + 1;
						utf8Buffer = buf;
						return result.ToString();
					}
					if (b < 0x20)
						return null;
					if (b != '\\') {
						AppendBytes(ref buf, ref bufLen, d, i, 1);
						i++;
						continue;
					}
					if (i + 1 >= d.Length)
						return null;
					byte e = d[i + 1];
					i += 2;
					char c;
					switch (e) {
					case (byte)'"': c = '"'; break;
					case (byte)'\\': c = '\\'; break;
					case (byte)'/': c = '/'; break;
					case (byte)'b': c = '\b'; break;
					case (byte)'f': c = '\f'; break;
					case (byte)'n': c = '\n'; break;
					case (byte)'r': c = '\r'; break;
					case (byte)'t': c = '\t'; break;
					case (byte)'u':
						if (!TryReadHex4(d, i, out int cp))
							return null;
						i += 4;
						FlushBytes(result, buf, ref bufLen);
						if (cp >= 0xD800 && cp <= 0xDBFF) {
							// A high surrogate must be followed by \u and a low surrogate
							if (i + 6 > d.Length || d[i] != '\\' || d[i + 1] != 'u' || !TryReadHex4(d, i + 2, out int low) || low < 0xDC00 || low > 0xDFFF)
								return null;
							i += 6;
							result.Append((char)cp);
							result.Append((char)low);
						}
						else if (cp >= 0xDC00 && cp <= 0xDFFF)
							return null;
						else
							result.Append((char)cp);
						continue;
					default:
						return null;
					}
					FlushBytes(result, buf, ref bufLen);
					result.Append(c);
				}
				return null;
			}

			static bool TryReadHex4(byte[] d, int i, out int value) {
				value = 0;
				if (i + 4 > d.Length)
					return false;
				for (int j = 0; j < 4; j++) {
					int b = d[i + j];
					int v;
					if (b >= '0' && b <= '9')
						v = b - '0';
					else if (b >= 'a' && b <= 'f')
						v = b - 'a' + 10;
					else if (b >= 'A' && b <= 'F')
						v = b - 'A' + 10;
					else
						return false;
					value = (value << 4) | v;
				}
				return true;
			}

			static void AppendBytes(ref byte[] buf, ref int bufLen, byte[] src, int index, int count) {
				if (bufLen + count > buf.Length) {
					int newSize = Math.Max(buf.Length * 2, bufLen + count);
					var newBuf = new byte[newSize];
					Array.Copy(buf, 0, newBuf, 0, bufLen);
					buf = newBuf;
				}
				Array.Copy(src, index, buf, bufLen, count);
				bufLen += count;
			}

			static void FlushBytes(StringBuilder sb, byte[] buf, ref int bufLen) {
				if (bufLen == 0)
					return;
				sb.Append(Encoding.UTF8.GetString(buf, 0, bufLen));
				bufLen = 0;
			}
		}
	}
}
