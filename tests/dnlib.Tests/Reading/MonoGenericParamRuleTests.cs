// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// The Number column of the GenericParam table. The CLR ignores it (see <see cref="ClrGenericParamRuleTests"/>), but in
	/// Mono it's the number of the parameter. The number in a signature (<c>!0</c>) is an index in both.
	/// </summary>
	/// <remarks>Fixed in this commit: dnlib used the index if the file is read like Mono reads it.</remarks>
	public sealed class MonoGenericParamRuleTests : IClassFixture<MonoGenericParamRuleTests.Fixture> {
		const string Source = "public class G<T, U> { public T F; }";

		// The number and the name of every parameter, and the parameter that is the type of the field
		const string ProgramSource = @"
using System;
using System.Linq;
using System.Reflection;
static class Program {
	static int Main(string[] args) {
		var type = Assembly.LoadFile(args[0]).GetType(""G`2"", true);
		Console.Write(""<result>"" + string.Join("" "", type.GetGenericArguments().Select(a => a.GenericParameterPosition + "":"" + a.Name).ToArray()) + "" F="" + type.GetField(""F"").FieldType.Name);
		return 0;
	}
}
";

		public sealed class Fixture : IDisposable {
			public MonoProgram Program { get; } = new MonoProgram(ProgramSource);
			public void Dispose() => Program.Dispose();
		}

		readonly Fixture fixture;

		public MonoGenericParamRuleTests(Fixture fixture) => this.fixture = fixture;

		static string ReadWithDnlib(byte[] image, CLRRuntimeReaderKind runtime) {
			using var module = ModuleDefMD.Load(image, new ModuleCreationOptions(runtime));
			var type = module.Find("G`2", isReflectionName: true)!;
			var field = (GenericSig)type.FindField("F")!.FieldType!;
			return string.Join(" ", type.GenericParameters.Select(a => a.Number + ":" + a.Name)) + " F=" + field.GenericParam?.Name;
		}

		[Theory]
		[InlineData(0, 1, "0:T 1:U F=T")]
		[InlineData(1, 0, "1:T 0:U F=T")]
		[InlineData(5, 6, "5:T 6:U F=T")]
		[InlineData(0, 0, "0:T 0:U F=T")]
		public void NumberIsTheColumnLikeInMono(uint number1, uint number2, string expected) {
			var patcher = new MetadataPatcher(CSharpCompiler.Compile(Source).Image);
			Assert.Equal(2U, patcher.GetRowCount(Table.GenericParam));
			patcher.SetCell(Table.GenericParam, 1, "Number", number1);
			patcher.SetCell(Table.GenericParam, 2, "Number", number2);
			var image = patcher.ToArray();

			Assert.Equal(expected, ReadWithDnlib(image, CLRRuntimeReaderKind.Mono));
			Assert.Equal("0:T 1:U F=T", ReadWithDnlib(image, CLRRuntimeReaderKind.CLR));

			// The rows must be written in the same order: the numbers in the signatures are their indexes
			var stream = new MemoryStream();
			using (var module = ModuleDefMD.Load(image, new ModuleCreationOptions(CLRRuntimeReaderKind.Mono)))
				module.Write(stream);
			Assert.Equal(expected, ReadWithDnlib(stream.ToArray(), CLRRuntimeReaderKind.Mono));
#if NETFRAMEWORK
			if (MonoRuntime.IsAvailable) {
				Assert.Equal(expected, fixture.Program.Run(image, "", mustSucceed: true));
				Assert.Equal(expected, fixture.Program.Run(stream.ToArray(), "", mustSucceed: true));
			}
#else
			_ = fixture;
#endif
		}

		// After an edit, a number in a signature is the parameter that was read from that row
		[Fact]
		public void SignatureUsesTheSameParameterAfterAnEdit() {
			var patcher = new MetadataPatcher(CSharpCompiler.Compile(Source).Image);
			patcher.SetCell(Table.GenericParam, 1, "Number", 1);
			patcher.SetCell(Table.GenericParam, 2, "Number", 0);
			using var module = ModuleDefMD.Load(patcher.ToArray(), new ModuleCreationOptions(CLRRuntimeReaderKind.Mono));
			var type = module.Find("G`2", isReflectionName: true)!;
			var field = (GenericSig)type.FindField("F")!.FieldType!;
			var t = type.GenericParameters[0];

			type.GenericParameters.RemoveAt(0);
			Assert.Null(field.GenericParam);
			type.GenericParameters.Add(t);
			Assert.Same(t, field.GenericParam);
			// A number that the user sets is used
			t.Number = 4;
			Assert.Null(field.GenericParam);
		}
	}
}
