// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;

namespace dnlib.TestUtils {
	/// <summary>
	/// The sequence points of a method body. They're stored in the <see cref="CilBody"/> and not in the
	/// instructions, so a test that wants one value per instruction needs this
	/// (<see cref="CilBody.GetSequencePoints"/> only returns the instructions that have one).
	/// </summary>
	public static class SequencePointExtensions {
		/// <summary>
		/// The sequence point of every instruction, in order: <c>null</c> if the instruction has none
		/// </summary>
		public static IEnumerable<SequencePoint?> GetSequencePointOfEveryInstruction(this CilBody body) {
			foreach (var instruction in body.Instructions)
				yield return body.GetSequencePoint(instruction);
		}
	}
}
