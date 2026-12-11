// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;

namespace dnlib.TestUtils {
	/// <summary>
	/// The sequence points of a method body. They're stored in the <see cref="CilBody"/> and not in the
	/// instructions, so a test that only has the body needs these.
	/// </summary>
	public static class SequencePointExtensions {
		/// <summary>
		/// The sequence point of every instruction, in order: <c>null</c> if the instruction has none
		/// </summary>
		public static IEnumerable<SequencePoint?> GetSequencePoints(this CilBody body) {
			foreach (var instruction in body.Instructions)
				yield return body.GetSequencePoint(instruction);
		}

		/// <summary>
		/// The instructions that have a sequence point and their sequence points, in order
		/// </summary>
		public static IEnumerable<KeyValuePair<Instruction, SequencePoint>> GetInstructionsWithSequencePoint(this CilBody body) {
			foreach (var instruction in body.Instructions) {
				if (body.GetSequencePoint(instruction) is SequencePoint sequencePoint)
					yield return new KeyValuePair<Instruction, SequencePoint>(instruction, sequencePoint);
			}
		}

		/// <summary>
		/// Removes the sequence points of all instructions
		/// </summary>
		public static void RemoveSequencePoints(this CilBody body) => body.ClearSequencePoints();
	}
}
