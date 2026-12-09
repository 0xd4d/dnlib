// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The PDB readers find the instruction at an IL offset (eg. a yield or a scope start in custom debug info)
	/// with a binary search over the method's instructions. The custom debug info is read when it's first used,
	/// and the user may have added a null instruction to the body before that.
	/// </summary>
	public class PdbInstructionLookupTests {
		static Instruction? FindLinearly(IList<Instruction> instructions, uint offset) =>
			instructions.FirstOrDefault(a => a is not null && a.Offset == offset);

		// Fixed in this commit: a null instruction threw a NullReferenceException
		[Fact]
		public void InstructionIsFoundEvenIfTheListHasNullInstructions() {
			var random = new Random(1);
			for (int test = 0; test < 2000; test++) {
				var instructions = new List<Instruction>();
				uint offset = 0;
				int count = random.Next(0, 20);
				for (int i = 0; i < count; i++) {
					if (random.Next(3) == 0)
						instructions.Add(null!);
					else {
						instructions.Add(new Instruction(OpCodes.Nop) { Offset = offset });
						offset += (uint)random.Next(1, 4);
					}
				}

				for (uint o = 0; o <= offset + 1; o++)
					Assert.Same(FindLinearly(instructions, o), PdbUtils.GetInstruction(instructions, o));
			}
		}

		[Fact]
		public void ListWithOnlyNullInstructionsHasNoInstruction() =>
			Assert.Null(PdbUtils.GetInstruction(new Instruction[] { null!, null!, null! }, 0));
	}
}
