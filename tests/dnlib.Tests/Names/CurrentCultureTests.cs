// dnlib: See LICENSE.txt for more info

using System;
using System.Globalization;
using System.Threading;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using Xunit;

namespace dnlib.Tests.Names {
	/// <summary>
	/// The text that dnlib creates doesn't depend on the current culture. A culture can have another negative sign
	/// (sv-SE: U+2212) and another decimal separator (de-DE: a comma) than the invariant culture.
	/// </summary>
	public class CurrentCultureTests {
		// Runs the code with a culture whose numbers don't look like the invariant culture's numbers. It's not a
		// real culture: those don't exist when the runtime's globalization data isn't there.
		internal static T WithOtherCulture<T>(Func<T> func) {
			var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
			culture.NumberFormat.NegativeSign = "\u2212";
			culture.NumberFormat.NumberDecimalSeparator = ",";
			var thread = Thread.CurrentThread;
			var oldCulture = thread.CurrentCulture;
			thread.CurrentCulture = culture;
			try {
				Assert.Equal("\u22121,5", (-1.5).ToString(CultureInfo.CurrentCulture));
				return func();
			}
			finally {
				thread.CurrentCulture = oldCulture;
			}
		}

		// The lower bound and the upper bound of a dimension can be negative
		[Fact]
		public void FullNameOfAnArrayWithNegativeBounds() {
			var module = new ModuleDefUser("test.dll");
			var array = new ArraySig(module.CorLibTypes.Int32, 2U, new uint[] { 3, 20 }, new int[] { -5, -10 });

			Assert.Equal("System.Int32[-5..-3,-10..9]", array.FullName);
			Assert.Equal("System.Int32[-5..-3,-10..9]", WithOtherCulture(() => array.FullName));

			// The name can be parsed again
			var parsed = Assert.IsType<ArraySig>(WithOtherCulture(() => TypeNameParser.ParseAsTypeSigReflection(module, array.FullName, null)));
			Assert.Equal(new[] { -5, -10 }, parsed.LowerBounds);
			Assert.Equal(new uint[] { 3, 20 }, parsed.Sizes);
		}

		[Fact]
		public void TextOfAnInstructionWithANumber() {
			string Text(OpCode opCode, object operand) => WithOtherCulture(() => new Instruction(opCode, operand).ToString());

			Assert.Equal("IL_0000: ldc.i4 -5", Text(OpCodes.Ldc_I4, -5));
			Assert.Equal("IL_0000: ldc.i4.s -5", Text(OpCodes.Ldc_I4_S, (sbyte)-5));
			Assert.Equal("IL_0000: ldc.i8 -5", Text(OpCodes.Ldc_I8, -5L));
			Assert.Equal("IL_0000: ldc.r4 -1.5", Text(OpCodes.Ldc_R4, -1.5f));
			Assert.Equal("IL_0000: ldc.r8 -2.5", Text(OpCodes.Ldc_R8, -2.5));
		}

		// -1: the value isn't there
		[Fact]
		public void TextOfAMarshalTypeWithANumber() {
			Assert.Equal("FixedArray (-2, I4)", WithOtherCulture(() => new FixedArrayMarshalType(-2, NativeType.I4).ToString()));
			Assert.Equal("Array (I4, -1, -1, -1)", WithOtherCulture(() => new ArrayMarshalType(NativeType.I4, -1, -1, -1).ToString()));
			Assert.Equal("IUnknown (-1)", WithOtherCulture(() => new InterfaceMarshalType(NativeType.IUnknown, -1).ToString()));
		}
	}
}
