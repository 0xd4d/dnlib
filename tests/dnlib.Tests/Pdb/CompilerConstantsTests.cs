// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// Every kind of local constant that the compilers write (C# and Visual Basic: every primitive type, decimal,
	/// Date, strings, null of every kind of reference type, enums, native ints, NaN and infinities, min and max
	/// values) must survive a write of the PDB. Roslyn compiles the source with a portable PDB; dnlib writes it as a
	/// portable PDB and as a Windows PDB. A Windows PDB stores a constant as a VARIANT: each kind of value has its own
	/// conversion, which is why every kind is checked (a Date was written as an OLE Automation date instead of its
	/// tick count, and was read back as null).
	/// </summary>
	public class CompilerConstantsTests {
		const string CSharpSource = @"
public enum ByteEnum : byte { A = 1, B = 200 }
public enum LongEnum : long { Min = long.MinValue }
public static class Constants {
	public static int Method() {
		const bool True = true, False = false;
		const char Char = 'x', Char0 = '\0', CharMax = '￿';
		const sbyte SByte = -128;
		const byte Byte = 255;
		const short Short = short.MinValue;
		const ushort UShort = ushort.MaxValue;
		const int Int = int.MinValue, Int0 = 0;
		const uint UInt = uint.MaxValue;
		const long Long = long.MinValue;
		const ulong ULong = ulong.MaxValue;
		const float Float = 1.5f, FloatNaN = float.NaN, FloatInfinity = float.NegativeInfinity, FloatMax = float.MaxValue;
		const double Double = -2.25, DoubleNaN = double.NaN, DoubleInfinity = double.PositiveInfinity, DoubleEpsilon = double.Epsilon;
		const decimal Decimal = 12.5m, DecimalMax = decimal.MaxValue, DecimalSmall = -0.0000000001m;
		const string Text = ""text"", EmptyText = """", NullText = null, Unicode = ""å中\U0001F600"";
		const object NullObject = null;
		const int[] NullArray = null;
		const int[,] NullArray2 = null;
		const System.Collections.Generic.List<string> NullGenericClass = null;
		const System.Action NullDelegate = null;
		const ByteEnum ByteEnumValue = ByteEnum.B;
		const LongEnum LongEnumValue = LongEnum.Min;
		const System.DayOfWeek EnumOfAnotherAssembly = System.DayOfWeek.Friday;
		const System.AttributeTargets FlagsEnum = System.AttributeTargets.Class | System.AttributeTargets.Method;
		const nint NativeInt = -5;
		const nuint NativeUInt = 5;
		return 0;
	}
}
";

		const string VisualBasicSource = @"
Public Module Constants
	Public Function Method() As Integer
		Const Day As Date = #2/29/2024 1:45:12 PM#
		Const MinDay As Date = #1/1/0001#
		Const MaxDay As Date = #12/31/9999 11:59:59 PM#
		Const Price As Decimal = 79228162514264337593543950335D
		Const Nothing1 As Object = Nothing
		Const NoText As String = Nothing
		Const Text As String = ""title""
		Const Flag As Boolean = True
		Const Letter As Char = ""x""c
		Const SmallInt As SByte = -1
		Const Big As ULong = 18446744073709551615UL
		Const Single1 As Single = 0.1F
		Return 0
	End Function
End Module
";

		static CompiledAssembly Compile(bool visualBasic, PdbKind pdbKind) =>
			visualBasic ?
				VisualBasicCompiler.Compile(VisualBasicSource, new VisualBasicCompilerOptions { AssemblyName = "VbConstants", PdbKind = pdbKind, Optimize = false }) :
				CSharpCompiler.Compile(CSharpSource, new CSharpCompilerOptions { AssemblyName = "CsConstants", PdbKind = pdbKind, Optimize = false });

		static ModuleDefMD Load(CompiledAssembly assembly, PdbReaderOptions options = PdbReaderOptions.None) {
			var module = ModuleDefMD.Load(assembly.Image, new ModuleCreationOptions {
				PdbFileOrData = assembly.Pdb,
				PdbOptions = options,
				TryToLoadPdbFromDisk = false,
			});
			Assert.NotNull(module.PdbState);
			return module;
		}

		static CompiledAssembly Write(ModuleDefMD module, PdbFileKind pdbKind, ILogger? logger = null) {
			module.PdbState!.PdbFileKind = pdbKind;
			var options = new ModuleWriterOptions(module) {
				WritePdb = true,
				PdbStream = new MemoryStream(),
				PdbFileName = "written.pdb",
			};
			if (logger is not null)
				options.Logger = logger;
			var image = new MemoryStream();
			module.Write(image, options);
			return new CompiledAssembly(image.ToArray(), ((MemoryStream)options.PdbStream).ToArray());
		}

		static IEnumerable<PdbScope> GetScopes(PdbScope scope) {
			yield return scope;
			foreach (var child in scope.Scopes) {
				foreach (var s in GetScopes(child))
					yield return s;
			}
		}

		// name -> "type = value type: value" of every constant of the method
		static SortedDictionary<string, string> GetConstants(ModuleDef module) {
			var type = module.Find("Constants", isReflectionName: true)!;
			var scope = type.FindMethod("Method")!.Body!.PdbMethod!.Scope!;
			var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
			foreach (var constant in GetScopes(scope).SelectMany(a => a.Constants))
				result.Add(constant.Name, $"{constant.Type?.FullName} = {Format(constant.Value)}");
			return result;
		}

		static string Format(object? value) => value switch {
			null => "null",
			float f => "Single:" + BitConverter.ToInt32(BitConverter.GetBytes(f), 0).ToString("X8", CultureInfo.InvariantCulture),
			double d => "Double:" + BitConverter.DoubleToInt64Bits(d).ToString("X16", CultureInfo.InvariantCulture),
			DateTime dt => "DateTime:" + dt.Ticks.ToString(CultureInfo.InvariantCulture),
			IFormattable f => value.GetType().Name + ":" + f.ToString(null, CultureInfo.InvariantCulture),
			_ => value.GetType().Name + ":" + value,
		};

		// Shows only the constants that are different
		static void AssertSameConstants(SortedDictionary<string, string> expected, SortedDictionary<string, string> actual) {
			var differences = expected.Keys.Union(actual.Keys).Where(a => !expected.TryGetValue(a, out var e) || !actual.TryGetValue(a, out var b) || e != b)
				.Select(a => $"{a}: {(expected.TryGetValue(a, out var e) ? e : "<missing>")} / {(actual.TryGetValue(a, out var b) ? b : "<missing>")}");
			Assert.Equal("", string.Join(Environment.NewLine, differences));
		}

		// The constants that the source has (a constant that the compiler didn't write would make the tests useless)
		static void AssertHasAllConstants(SortedDictionary<string, string> constants, bool visualBasic) =>
			Assert.Equal(visualBasic ? 12 : 40, constants.Count);

		// Fixed in 1aed1387 (Windows PDB: Date)
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void EveryKindOfConstantSurvivesAPortablePdbWrite(bool visualBasic) {
			SortedDictionary<string, string> expected;
			CompiledAssembly written;
			using (var module = Load(Compile(visualBasic, PdbKind.Portable))) {
				expected = GetConstants(module);
				AssertHasAllConstants(expected, visualBasic);
				written = Write(module, PdbFileKind.PortablePDB);
			}
			using (var module = Load(written))
				AssertSameConstants(expected, GetConstants(module));
		}

		static void SkipUnlessWindows() =>
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "A Windows PDB can only be created on Windows");

		// dnlib writes a Windows PDB like Roslyn: reading the PDB that dnlib wrote from the portable PDB gives the same
		// constants as reading the Windows PDB that Roslyn wrote, with both readers. Fixed in 1aed1387: a Date.
		[Theory]
		[InlineData(false, PdbReaderOptions.None)]
		[InlineData(false, PdbReaderOptions.MicrosoftComReader)]
		[InlineData(true, PdbReaderOptions.None)]
		[InlineData(true, PdbReaderOptions.MicrosoftComReader)]
		public void EveryKindOfConstantOfAPortablePdbIsWrittenToAWindowsPdbLikeRoslynWritesIt(bool visualBasic, PdbReaderOptions readerOptions) {
			SkipUnlessWindows();
			SortedDictionary<string, string> expected;
			using (var module = Load(Compile(visualBasic, PdbKind.Windows), readerOptions)) {
				expected = GetConstants(module);
				AssertHasAllConstants(expected, visualBasic);
			}
			// A portable PDB doesn't have the type of a native int constant: Roslyn writes the type of its value
			foreach (var name in expected.Keys.ToList())
				expected[name] = expected[name].Replace("System.IntPtr = Int32:", "System.Int32 = Int32:").Replace("System.UIntPtr = UInt32:", "System.UInt32 = UInt32:");
			CompiledAssembly written;
			using (var module = Load(Compile(visualBasic, PdbKind.Portable)))
				written = Write(module, PdbFileKind.WindowsPDB);
			using (var module = Load(written, readerOptions))
				AssertSameConstants(expected, GetConstants(module));
		}

		// A Windows PDB that Roslyn wrote is written again with the same constants
		[Theory]
		[InlineData(false, PdbReaderOptions.None)]
		[InlineData(false, PdbReaderOptions.MicrosoftComReader)]
		[InlineData(true, PdbReaderOptions.None)]
		[InlineData(true, PdbReaderOptions.MicrosoftComReader)]
		public void EveryKindOfConstantSurvivesAWindowsPdbWrite(bool visualBasic, PdbReaderOptions readerOptions) {
			SkipUnlessWindows();
			SortedDictionary<string, string> expected;
			CompiledAssembly written;
			using (var module = Load(Compile(visualBasic, PdbKind.Windows), readerOptions)) {
				expected = GetConstants(module);
				AssertHasAllConstants(expected, visualBasic);
				written = Write(module, PdbFileKind.WindowsPDB);
			}
			using (var module = Load(written, readerOptions))
				AssertSameConstants(expected, GetConstants(module));
		}

		// A Windows PDB that Roslyn wrote is written as a portable PDB: it has the constants of the portable PDB that
		// Roslyn writes. The custom debug info that only a Windows PDB has (eg. C#'s using groups) is an error that is
		// ignored (see WindowsPdbTests.WritingAsTheOtherFormatReportsCustomDebugInfoItCanNotStore).
		[Theory]
		[InlineData(false, PdbReaderOptions.None)]
		[InlineData(false, PdbReaderOptions.MicrosoftComReader)]
		[InlineData(true, PdbReaderOptions.None)]
		[InlineData(true, PdbReaderOptions.MicrosoftComReader)]
		public void EveryKindOfConstantOfAWindowsPdbIsWrittenToAPortablePdbLikeRoslynWritesIt(bool visualBasic, PdbReaderOptions readerOptions) {
			SkipUnlessWindows();
			SortedDictionary<string, string> expected;
			using (var module = Load(Compile(visualBasic, PdbKind.Portable)))
				expected = GetConstants(module);
			CompiledAssembly written;
			using (var module = Load(Compile(visualBasic, PdbKind.Windows), readerOptions))
				written = Write(module, PdbFileKind.PortablePDB, DummyLogger.NoThrowInstance);
			using (var module = Load(written))
				AssertSameConstants(expected, GetConstants(module));
		}
	}
}
