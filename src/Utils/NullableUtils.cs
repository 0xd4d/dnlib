// dnlib: See LICENSE.txt for more info

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

// These methods are annotated in .NET but not in .NET Framework and .NET Standard 2.0. Call these instead so
// the compiler knows the nullable state of the argument in all builds.

namespace System {
	static class String2 {
		[MethodImpl((MethodImplOptions)256)] // AggressiveInlining
		public static bool IsNullOrEmpty([NotNullWhen(false)] string? value) => string.IsNullOrEmpty(value);
	}
}

namespace System.Diagnostics {
	static class Debug2 {
		[Conditional("DEBUG")]
		public static void Assert([DoesNotReturnIf(false)] bool condition) => Debug.Assert(condition);

		[Conditional("DEBUG")]
		public static void Assert([DoesNotReturnIf(false)] bool condition, string? message) => Debug.Assert(condition, message);

		// An assert that doesn't check dnlib's own code but what it was given: a file with data that dnlib doesn't
		// know or that a compiler wouldn't write (eg. an unknown custom debug info kind), or unusual writer options.
		// The code after it handles the case. In a debug build it tells a developer that there's something dnlib
		// could support; the checked build (DnlibChecked, used by the tests and fuzzers that read invalid files on
		// purpose) ignores it so the other asserts can be enabled there.
		[Conditional("DEBUG")]
		public static void AssertInput(bool condition) {
#if !DNLIB_CHECKED
			Debug.Assert(condition);
#endif
		}

		[Conditional("DEBUG")]
		public static void AssertInput(bool condition, string? message) {
#if !DNLIB_CHECKED
			Debug.Assert(condition, message);
#endif
		}

		[Conditional("DEBUG")]
		public static void FailInput(string? message) {
#if !DNLIB_CHECKED
			Debug.Fail(message);
#endif
		}
	}
}

namespace System.IO {
	static class File2 {
		[MethodImpl((MethodImplOptions)256)] // AggressiveInlining
		public static bool Exists([NotNullWhen(true)] string? path) => File.Exists(path);
	}
}
