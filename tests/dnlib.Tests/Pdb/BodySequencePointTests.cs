// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using Xunit;
using SequencePoint = dnlib.DotNet.Pdb.SequencePoint;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The sequence points of a method are stored in its <see cref="CilBody"/>
	/// (<see cref="CilBody.GetSequencePoint"/>, <see cref="CilBody.SetSequencePoint"/>), an
	/// <see cref="Instruction"/> has no reference to its sequence point.
	/// </summary>
	public class BodySequencePointTests {
		static readonly PdbDocument document = new PdbDocument("a.cs", Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty, new byte[0]);

		static SequencePoint NewSequencePoint(int line) => new SequencePoint(document, line, 1, line, 2);

		[Fact]
		public void ASequencePointIsSetReplacedAndRemoved() {
			var body = new CilBody();
			var first = OpCodes.Nop.ToInstruction();
			var second = OpCodes.Ret.ToInstruction();
			body.Instructions.Add(first);
			body.Instructions.Add(second);
			Assert.Null(body.GetSequencePoint(first));

			var sequencePoint = NewSequencePoint(1);
			body.SetSequencePoint(first, sequencePoint);
			Assert.Same(sequencePoint, body.GetSequencePoint(first));
			Assert.Null(body.GetSequencePoint(second));

			var replaced = NewSequencePoint(2);
			body.SetSequencePoint(first, replaced);
			Assert.Same(replaced, body.GetSequencePoint(first));

			body.SetSequencePoint(first, null);
			Assert.Null(body.GetSequencePoint(first));
			body.SetSequencePoint(first, null);
			body.SetSequencePoint(second, null);
			Assert.Null(body.GetSequencePoint(second));

			body.SetSequencePoint(first, sequencePoint);
			body.SetSequencePoint(second, replaced);
			body.ClearSequencePoints();
			Assert.Null(body.GetSequencePoint(first));
			Assert.Null(body.GetSequencePoint(second));
			body.SetSequencePoint(second, sequencePoint);
			Assert.Same(sequencePoint, body.GetSequencePoint(second));
		}

		[Fact]
		public void NullInstructionHasNoSequencePointAndCanNotGetOne() {
			var body = new CilBody();
			Assert.Null(body.GetSequencePoint(null));
			Assert.Throws<ArgumentNullException>(() => body.SetSequencePoint(null!, NewSequencePoint(1)));
		}

		// The instruction doesn't have to be in the body, and a sequence point is only known to the
		// body it was added to
		[Fact]
		public void ASequencePointBelongsToTheBodyItWasAddedTo() {
			var body1 = new CilBody();
			var body2 = new CilBody();
			var instruction = OpCodes.Nop.ToInstruction();
			var sequencePoint1 = NewSequencePoint(1);
			var sequencePoint2 = NewSequencePoint(2);

			body1.SetSequencePoint(instruction, sequencePoint1);
			Assert.Null(body2.GetSequencePoint(instruction));
			body2.SetSequencePoint(instruction, sequencePoint2);
			Assert.Same(sequencePoint1, body1.GetSequencePoint(instruction));
			Assert.Same(sequencePoint2, body2.GetSequencePoint(instruction));
			body1.SetSequencePoint(instruction, null);
			Assert.Null(body1.GetSequencePoint(instruction));
			Assert.Same(sequencePoint2, body2.GetSequencePoint(instruction));

			// A clone is another instruction
			Assert.Null(body2.GetSequencePoint(instruction.Clone()));
		}

		// GetSequencePoints() returns the instructions of the body that have a sequence point, in the
		// order of the instructions (and not in the order the sequence points were added)
		[Fact]
		public void GetSequencePointsReturnsTheInstructionsOfTheBodyThatHaveOne() {
			var body = new CilBody();
			Assert.Empty(body.GetSequencePoints());
			var instructions = Enumerable.Range(0, 30).Select(a => OpCodes.Nop.ToInstruction()).ToArray();
			foreach (var instruction in instructions)
				body.Instructions.Add(instruction);
			Assert.Empty(body.GetSequencePoints());

			var sequencePoints = Enumerable.Range(0, 30).Select(a => NewSequencePoint(a + 1)).ToArray();
			foreach (int index in new[] { 20, 3, 29, 0, 11, 12, 5, 7, 9, 25, 26, 27 })
				body.SetSequencePoint(instructions[index], sequencePoints[index]);
			body.SetSequencePoint(instructions[12], null);
			// Not in the body's instructions
			body.SetSequencePoint(OpCodes.Nop.ToInstruction(), NewSequencePoint(100));

			var expected = new[] { 0, 3, 5, 7, 9, 11, 20, 25, 26, 27, 29 };
			Assert.Equal(expected.Select(a => instructions[a]), body.GetSequencePoints().Select(a => a.Key));
			Assert.Equal(expected.Select(a => sequencePoints[a]), body.GetSequencePoints().Select(a => a.Value));

			body.ClearSequencePoints();
			Assert.Empty(body.GetSequencePoints());
		}

		// Any number of sequence points, also more than the 65535 numbers the instructions get
		[Theory]
		[InlineData(1)]
		[InlineData(8)]
		[InlineData(9)]
		[InlineData(12)]
		[InlineData(13)]
		[InlineData(1000)]
		[InlineData(70000)]
		[InlineData(200000)]
		public void EveryInstructionOfABigMethodKeepsItsSequencePoint(int count) {
			var body = new CilBody();
			var instructions = new Instruction[count];
			var sequencePoints = new SequencePoint[count];
			for (int i = 0; i < count; i++) {
				instructions[i] = OpCodes.Nop.ToInstruction();
				sequencePoints[i] = NewSequencePoint(i + 1);
				body.SetSequencePoint(instructions[i], sequencePoints[i]);
			}
			var notAdded = OpCodes.Nop.ToInstruction();
			new CilBody().SetSequencePoint(notAdded, NewSequencePoint(1));

			for (int i = 0; i < count; i++)
				Assert.Same(sequencePoints[i], body.GetSequencePoint(instructions[i]));
			Assert.Null(body.GetSequencePoint(notAdded));
		}

		// Every operation gives the same result as a dictionary, in any order. Some instructions
		// already have a sequence point in another body.
		[Theory]
		[InlineData(1)]
		[InlineData(2)]
		[InlineData(3)]
		public void SequencePointsAreTheSameAsInADictionary(int seed) {
			var random = new Random(seed);
			var otherBody = new CilBody();
			for (int round = 0; round < 100; round++) {
				var body = new CilBody();
				var expected = new Dictionary<Instruction, SequencePoint>();
				var instructions = Enumerable.Range(0, random.Next(1, 60)).Select(a => OpCodes.Nop.ToInstruction()).ToArray();
				foreach (var instruction in instructions) {
					if (random.Next(0, 4) == 0)
						otherBody.SetSequencePoint(instruction, NewSequencePoint(1));
				}
				for (int step = 0; step < 300; step++) {
					var instruction = instructions[random.Next(0, instructions.Length)];
					switch (random.Next(0, 8)) {
					case 0:
					case 1:
					case 2:
						var sequencePoint = NewSequencePoint(step + 1);
						body.SetSequencePoint(instruction, sequencePoint);
						expected[instruction] = sequencePoint;
						break;
					case 3:
					case 4:
						body.SetSequencePoint(instruction, null);
						expected.Remove(instruction);
						break;
					case 5:
						if (random.Next(0, 50) == 0) {
							body.ClearSequencePoints();
							expected.Clear();
						}
						break;
					default:
						Assert.Same(expected.TryGetValue(instruction, out var value) ? value : null, body.GetSequencePoint(instruction));
						break;
					}
				}
				foreach (var instruction in instructions)
					Assert.Same(expected.TryGetValue(instruction, out var value) ? value : null, body.GetSequencePoint(instruction));
			}
		}

		// The old field is still there for the compiler: code that uses it gets an error that says
		// what to call. It can't work, an instruction doesn't know its method body.
		[Fact]
		public void InstructionSequencePointIsACompileErrorThatSaysWhatToUse() {
			var property = typeof(Instruction).GetProperty("SequencePoint")!;
			var obsolete = (ObsoleteAttribute)property.GetCustomAttributes(typeof(ObsoleteAttribute), false).Single();
			Assert.True(obsolete.IsError);
			Assert.Contains("body.GetSequencePoint(instr)", obsolete.Message, StringComparison.Ordinal);
			Assert.Contains("body.SetSequencePoint(instr, sequencePoint)", obsolete.Message, StringComparison.Ordinal);
			var ex = Assert.Throws<System.Reflection.TargetInvocationException>(() => property.GetValue(OpCodes.Nop.ToInstruction(), null));
			Assert.IsType<NotSupportedException>(ex.InnerException);
		}
	}
}
