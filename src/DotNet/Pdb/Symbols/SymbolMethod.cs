// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using dnlib.DotNet.Emit;

namespace dnlib.DotNet.Pdb.Symbols {
	/// <summary>
	/// A method
	/// </summary>
	public abstract class SymbolMethod {
		/// <summary>
		/// Gets the method token
		/// </summary>
		public abstract int Token { get; }

		/// <summary>
		/// Gets the root scope
		/// </summary>
		public abstract SymbolScope? RootScope { get; }

		/// <summary>
		/// Gets all sequence points
		/// </summary>
		public abstract IList<SymbolSequencePoint> SequencePoints { get; }

		/// <summary>
		/// Reads custom debug info
		/// </summary>
		/// <param name="method">Method</param>
		/// <param name="body">Method body</param>
		/// <param name="result">Updated with custom debug info</param>
		public abstract void GetCustomDebugInfos(MethodDef method, CilBody body, IList<PdbCustomDebugInfo> result);

		/// <summary>
		/// Reads custom debug info
		/// </summary>
		/// <param name="method">Method</param>
		/// <param name="body">Method body or <c>null</c> if it has no CIL body</param>
		/// <param name="canReadOtherBodies"><c>false</c> if the body of another method can't be read (eg. to find the instruction of a
		/// breakpoint) because the lock of <paramref name="method"/>'s body is held</param>
		/// <param name="result">Updated with custom debug info</param>
		/// <returns><c>false</c> if the body of another method is needed. <paramref name="result"/> is then not complete.</returns>
		internal virtual bool TryGetCustomDebugInfos(MethodDef method, CilBody? body, bool canReadOtherBodies, IList<PdbCustomDebugInfo> result) {
			// It's a class of the user, and it's not known what it reads
			if (!canReadOtherBodies)
				return false;
			if (body is not null)
				GetCustomDebugInfos(method, body, result);
			return true;
		}
	}
}
