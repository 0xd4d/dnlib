// dnlib: See LICENSE.txt for more info

using System;
using System.Text;

namespace dnlib.DotNet {
	/// <summary>
	/// The assembly name in an <c>InternalsVisibleToAttribute</c>, parsed and checked like CoreCLR does it:
	/// <c>System.Reflection.AssemblyNameParser</c>, <c>AssemblySpec::CheckFriendAssemblyName()</c> and
	/// <c>BaseAssemblySpec::RefMatchesDef()</c>.
	/// </summary>
	readonly struct FriendAssemblyName {
		readonly string name;
		// The public key or null if there's none (no key, PublicKey=null or PublicKey=)
		readonly byte[]? publicKey;
		readonly bool isRetargetable;
		readonly bool isWindowsRuntime;

		FriendAssemblyName(string name, byte[]? publicKey, bool isRetargetable, bool isWindowsRuntime) {
			this.name = name;
			this.publicKey = publicKey;
			this.isRetargetable = isRetargetable;
			this.isWindowsRuntime = isWindowsRuntime;
		}

		/// <summary>
		/// Parses a friend assembly name. Returns <c>false</c> if the CLR throws when it reads it: the name can't be
		/// parsed, or it has a version, a culture (even <c>neutral</c>) or a public key token. Then no assembly
		/// is a friend of the assembly with the attribute.
		/// </summary>
		/// <param name="value">The attribute's string</param>
		/// <param name="result">Parsed name</param>
		public static bool TryParse(string value, out FriendAssemblyName result) {
			result = default;
			// The CLR passes the string as a null-terminated string to the parser
			int nul = value.IndexOf('\0');
			if (nul >= 0)
				value = value.Substring(0, nul);
			if (value.Length == 0)
				return false;

			var parser = new Parser(value);
			if (!parser.TryGetNextToken(out var name, out var token) || token != Token.String || name.Length == 0)
				return false;
			byte[]? publicKey = null;
			bool isRetargetable = false, isWindowsRuntime = false;
			bool seenKey = false, seenArch = false, seenRetargetable = false, seenContentType = false;
			if (!parser.TryGetNextToken(out _, out token))
				return false;
			while (token != Token.End) {
				if (token != Token.Comma)
					return false;
				if (!parser.TryGetNextToken(out var attrName, out token) || token != Token.String)
					return false;
				if (!parser.TryGetNextToken(out _, out token) || token != Token.Equals)
					return false;
				if (!parser.TryGetNextToken(out var attrValue, out token) || token != Token.String)
					return false;
				if (attrName.Length == 0)
					return false;

				// A version or culture is invalid in a friend assembly name, whether or not the value can be parsed
				if (IsAttribute(attrName, "Version") || IsAttribute(attrName, "Culture"))
					return false;
				if (IsAttribute(attrName, "PublicKeyToken")) {
					// A token is invalid; only 'null' or an empty value (= not strong named) is allowed
					if (seenKey || !IsNullKey(attrValue))
						return false;
					seenKey = true;
				}
				else if (IsAttribute(attrName, "PublicKey")) {
					if (seenKey)
						return false;
					seenKey = true;
					if (!IsNullKey(attrValue)) {
						publicKey = Utils.ParseBytes(attrValue);
						if (publicKey is null)
							return false;
					}
				}
				else if (IsAttribute(attrName, "ProcessorArchitecture")) {
					// CoreCLR ignores it, but the value must be valid
					if (seenArch || !IsProcessorArchitecture(attrValue))
						return false;
					seenArch = true;
				}
				else if (IsAttribute(attrName, "Retargetable")) {
					if (seenRetargetable)
						return false;
					seenRetargetable = true;
					if (attrValue.Equals("Yes", StringComparison.OrdinalIgnoreCase))
						isRetargetable = true;
					else if (!attrValue.Equals("No", StringComparison.OrdinalIgnoreCase))
						return false;
				}
				else if (IsAttribute(attrName, "ContentType")) {
					if (seenContentType || !attrValue.Equals("WindowsRuntime", StringComparison.OrdinalIgnoreCase))
						return false;
					seenContentType = true;
					isWindowsRuntime = true;
				}
				// Unknown attributes are ignored

				if (!parser.TryGetNextToken(out _, out token))
					return false;
			}

			result = new FriendAssemblyName(name, publicKey, isRetargetable, isWindowsRuntime);
			return true;
		}

		static bool IsAttribute(string candidate, string attributeName) =>
			candidate.Equals(attributeName, StringComparison.OrdinalIgnoreCase);

		static bool IsNullKey(string value) =>
			value.Length == 0 || value.Equals("null", StringComparison.OrdinalIgnoreCase);

		static bool IsProcessorArchitecture(string value) =>
			value.Equals("msil", StringComparison.OrdinalIgnoreCase) ||
			value.Equals("x86", StringComparison.OrdinalIgnoreCase) ||
			value.Equals("ia64", StringComparison.OrdinalIgnoreCase) ||
			value.Equals("amd64", StringComparison.OrdinalIgnoreCase) ||
			value.Equals("arm", StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// Checks if <paramref name="asm"/> is this friend assembly. Without a public key, only the names are compared
		/// (signed or unsigned assemblies). With a public key, the assembly must have that key, and the same
		/// <c>Retargetable</c> flag and (unless it's the default) content type.
		/// </summary>
		/// <param name="asm">The assembly</param>
		public bool Matches(AssemblyDef asm) {
			if (!StringComparer.OrdinalIgnoreCase.Equals(name, UTF8String.ToSystemStringOrEmpty(asm.Name)))
				return false;
			if (publicKey is null)
				return true;
			var asmKey = asm.PublicKey;
			if (PublicKeyBase.IsNullOrEmpty2(asmKey) || !Utils.Equals(publicKey, asmKey.Data))
				return false;
			// Like CompareRefToDef(): the flags must match except the processor architecture, content type and
			// debuggable bits
			const AssemblyAttributes ignored = AssemblyAttributes.PA_FullMask | AssemblyAttributes.ContentType_Mask |
				AssemblyAttributes.EnableJITcompileTracking | AssemblyAttributes.DisableJITcompileOptimizer;
			var refFlags = AssemblyAttributes.PublicKey | (isRetargetable ? AssemblyAttributes.Retargetable : 0);
			var defFlags = (asm.Attributes | AssemblyAttributes.PublicKey) & ~ignored;
			if (refFlags != defFlags)
				return false;
			if (isWindowsRuntime && asm.ContentType != AssemblyAttributes.ContentType_WindowsRuntime)
				return false;
			return true;
		}

		enum Token {
			Equals,
			Comma,
			String,
			End,
		}

		// Same as the tokenizer in System.Reflection.AssemblyNameParser
		struct Parser {
			readonly string input;
			int index;

			public Parser(string input) {
				this.input = input;
				index = 0;
			}

			// The input has no '\0' chars; '\0' is returned at the end
			char GetNextChar() => index < input.Length ? input[index++] : '\0';

			public bool TryGetNextToken(out string tokenString, out Token token) {
				tokenString = string.Empty;
				token = default;
				char c;
				while (true) {
					c = GetNextChar();
					switch (c) {
					case ',':
						token = Token.Comma;
						return true;
					case '=':
						token = Token.Equals;
						return true;
					case '\0':
						token = Token.End;
						return true;
					}
					if (!IsWhiteSpace(c))
						break;
				}

				// Almost no token has quotes or escaped chars: find its end first, a public key has hundreds of chars
				int start = index - 1;
				int end = input.IndexOfAny(specialChars, start);
				if (end < 0)
					end = input.Length;
				if (end == input.Length || input[end] is ',' or '=') {
					index = end;
					while (IsWhiteSpace(input[end - 1]))
						end--;
					tokenString = input.Substring(start, end - start);
					token = Token.String;
					return true;
				}

				var sb = new StringBuilder();
				char quoteChar = '\0';
				if (c is '\'' or '"') {
					quoteChar = c;
					c = GetNextChar();
				}
				for (; ; ) {
					if (c == '\0') {
						// Unclosed quotes is an error
						if (quoteChar != '\0')
							return false;
						break;
					}
					if (quoteChar != '\0' && c == quoteChar)
						break;
					if (quoteChar == '\0' && (c == ',' || c == '=')) {
						index--;
						break;
					}
					if (quoteChar == '\0' && (c == '\'' || c == '"'))
						return false;
					if (c == '\\') {
						c = GetNextChar();
						switch (c) {
						case '\\':
						case ',':
						case '=':
						case '\'':
						case '"':
							sb.Append(c);
							break;
						case 't':
							sb.Append('\t');
							break;
						case 'r':
							sb.Append('\r');
							break;
						case 'n':
							sb.Append('\n');
							break;
						default:
							return false;
						}
					}
					else
						sb.Append(c);
					c = GetNextChar();
				}

				int length = sb.Length;
				if (quoteChar == '\0') {
					while (length > 0 && IsWhiteSpace(sb[length - 1]))
						length--;
				}
				tokenString = sb.ToString(0, length);
				token = Token.String;
				return true;
			}

			static readonly char[] specialChars = [',', '=', '\'', '"', '\\'];

			static bool IsWhiteSpace(char c) => c is '\n' or '\r' or ' ' or '\t';
		}
	}
}
