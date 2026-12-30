// dnlib: See LICENSE.txt for more info

using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace dnlib.DotNet.Pdb.WindowsPdb {
	/// <summary>
	/// What the native Windows PDB writer can write
	/// </summary>
	static class WindowsPdbLimits {
		// Microsoft.DiaSymReader.Native needs about 1.5 KB of native stack for each nested scope and crashes the
		// process (stack overflow) at about 680 levels on a 1.5 MB thread stack. The F# compiler's PDBs have up to 278 levels.
		public const int MaxScopeDepth = 350;

		// The size of the longest name (UTF-8) of a local or a constant (or a namespace of a scope) that the native writer
		// can store. A longer name can make it throw (an OutOfMemoryException from 2047 chars). Roslyn's limit
		// (MetadataWriter.PdbLengthLimit).
		public const int MaxNameSize = 2046;

		// A name is a zero terminated string in the PDB: it would end at the NUL char
		public static bool HasNulChar(string? name) => name is not null && name.IndexOf('\0') >= 0;

		public static bool IsTooLong(string? name, out int size) {
			size = 0;
			// UTF-8 uses at most 3 bytes per char
			if (name is null || name.Length <= MaxNameSize / 3)
				return false;
			size = Encoding.UTF8.GetByteCount(name);
			return size > MaxNameSize;
		}

		/// <summary>
		/// Returns <c>false</c> if it's an error to write it, see <see cref="WindowsPdbWriter"/>.WriteNamespace()
		/// </summary>
		public static bool IsValidNamespace([NotNullWhen(true)] string? ns) => ns is not null && !HasNulChar(ns) && !IsTooLong(ns, out _);
	}
}
