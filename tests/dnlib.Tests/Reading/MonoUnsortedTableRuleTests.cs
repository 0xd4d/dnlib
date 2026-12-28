// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// Tables with more than one row per owner (eg. the interfaces of a type) whose rows aren't sorted by the owner. Mono
	/// does a binary search and then uses the rows of the same owner that are next to the row it found, like the CLR does
	/// if the metadata is compressed, but its binary search isn't the CLR's: it finds other rows. A small program that the
	/// <c>mono</c> command runs reads the same rows.
	/// </summary>
	/// <remarks>
	/// Fixed in this commit: dnlib used the CLR's search if the file is read like Mono reads it.
	///
	/// Mono 6 reads the whole GenericParamConstraint table, it doesn't do a binary search there.
	/// </remarks>
	public sealed class MonoUnsortedTableRuleTests : IClassFixture<MonoUnsortedTableRuleTests.Fixture> {
		const string Source = @"
[System.AttributeUsage(System.AttributeTargets.All, AllowMultiple = true)]
public class MarkAttribute : System.Attribute { public MarkAttribute(string s) { } }
public interface I1 { }
public interface I2 { }
[Mark(""a1""), Mark(""a2"")] public class A : I1, I2 { public int PA { get { return 0; } set { } } }
[Mark(""b1""), Mark(""b2"")] public class B : I1, I2 { public int PB { get { return 0; } set { } } }
[Mark(""c1""), Mark(""c2"")] public class C : I1, I2 { public int PC { get { return 0; } set { } } }
[Mark(""d1""), Mark(""d2"")] public class D : I1, I2 { public int PD { get { return 0; } set { } } }
[Mark(""e1""), Mark(""e2"")] public class E : I1 { public int PE { get { return 0; } set { } } }
public class G1<T1, U1> where T1 : I1, I2 { }
public class G2<T2, U2> where T2 : I1, I2 { }
public class G3<T3, U3> where T3 : I1, I2 { }
public class G4<T4, U4> where T4 : I1, I2 { }
public class G5<T5> where T5 : I1 { }
";

		const string ProgramSource = @"
using System;
using System.Linq;
using System.Reflection;
static class Program {
	static string Join(System.Collections.Generic.IEnumerable<string> names) {
		return string.Join("","", names.OrderBy(a => a, StringComparer.Ordinal).ToArray());
	}

	static string Read(Type type, string what) {
		switch (what) {
		case ""InterfaceImpl"":
			return Join(type.GetInterfaces().Select(a => a.Name));
		case ""CustomAttribute"":
			return Join(CustomAttributeData.GetCustomAttributes(type).Select(a => (string)a.ConstructorArguments[0].Value));
		case ""MethodSemantics"":
			return Join(type.GetProperties().SelectMany(a => a.GetAccessors()).Select(a => a.Name));
		case ""GenericParam"":
			return Join(type.GetGenericArguments().Select(a => a.Name));
		default:
			return Join(type.GetGenericArguments().SelectMany(a => a.GetGenericParameterConstraints().Select(b => a.Name + "":"" + b.Name)));
		}
	}

	static int Main(string[] args) {
		var assembly = Assembly.LoadFile(args[0]);
		Console.Write(""<result>"" + string.Join("" "", args[2].Split(',').Select(name => {
			try {
				return name + ""["" + Read(assembly.GetType(name, true), args[1]) + ""]"";
			}
			catch (Exception ex) {
				return name + ""[throws "" + ex.GetType().Name + ""]"";
			}
		}).ToArray()));
		return 0;
	}
}
";

		public sealed class Fixture : IDisposable {
			public MonoProgram Program { get; } = new MonoProgram(ProgramSource);
			public void Dispose() => Program.Dispose();
		}

		readonly Fixture fixture;

		public MonoUnsortedTableRuleTests(Fixture fixture) => this.fixture = fixture;

		static readonly byte[] baseImage = Compile();

		// The rows that are found depend on the number of rows, so the file must only have the types and the attributes of
		// the source code: the compiler can add others
		static byte[] Compile() {
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image);
			foreach (var type in module.Types.Where(a => !a.IsGlobalModuleType && a.Name.Length > 4 && a.Name != "MarkAttribute").ToArray())
				module.Types.Remove(type);
			var attributes = module.GetTypes().Cast<IHasCustomAttribute>().Concat(module.GetTypes().SelectMany(a => a.Methods)).ToList();
			attributes.Add(module);
			attributes.Add(module.Assembly!);
			foreach (var owner in attributes) {
				foreach (var attribute in owner.CustomAttributes.Where(a => a.AttributeType!.Name != "MarkAttribute").ToArray())
					owner.CustomAttributes.Remove(attribute);
			}
			var stream = new MemoryStream();
			module.Write(stream);
			return stream.ToArray();
		}

		// "reverse": the rows are in the opposite order, "rotate": the last row is the first one,
		// "both": the opposite order rotated by 4 rows, where the CLR's and Mono's binary searches find other rows
		static byte[] CreateImage(Table table, string order, bool uncompressed) {
			var original = new MetadataPatcher(baseImage);
			var patcher = new MetadataPatcher(baseImage);
			uint rows = original.GetRowCount(table);
			foreach (var column in original.GetColumnNames(table)) {
				for (uint rid = 1; rid <= rows; rid++) {
					uint from = order switch {
						"reverse" => rows + 1 - rid,
						"rotate" => rid == 1 ? rows : rid - 1,
						_ => rows - (rid - 1 + rows - 4) % rows,
					};
					patcher.SetCell(table, rid, column, original.GetCell(table, from, column));
				}
			}
			var image = patcher.ToArray();
			return uncompressed ? new MetadataPatcher(image).RenameStream("#~", "#-").ToArray() : image;
		}

		static string ReadWithDnlib(byte[] image, Table table, string[] types) {
			using var module = ModuleDefMD.Load(image, new ModuleCreationOptions(CLRRuntimeReaderKind.Mono));
			static string Join(IEnumerable<string> names) => string.Join(",", names.OrderBy(a => a, StringComparer.Ordinal));
			return string.Join(" ", types.Select(name => {
				var type = module.Find(name, isReflectionName: true)!;
				return name + "[" + table switch {
					Table.InterfaceImpl => Join(type.Interfaces.Select(a => a.Interface!.Name.String)),
					Table.CustomAttribute => Join(type.CustomAttributes.Select(a => a.ConstructorArguments[0].Value!.ToString()!)),
					Table.MethodSemantics => Join(type.Properties.SelectMany(a => a.GetMethods.Concat(a.SetMethods)).Select(a => a.Name.String)),
					Table.GenericParam => Join(type.GenericParameters.Select(a => a.Name.String)),
					_ => Join(type.GenericParameters.SelectMany(a => a.GenericParamConstraints.Select(b => a.Name + ":" + b.Constraint!.Name))),
				} + "]";
			}));
		}

		[Theory]
		[InlineData(Table.InterfaceImpl, "reverse", "A[] B[] C[I1,I2] D[] E[]")]
		[InlineData(Table.InterfaceImpl, "rotate", "A[I1,I2] B[I1,I2] C[I1,I2] D[I1,I2] E[]")]
		[InlineData(Table.InterfaceImpl, "both", "A[I1,I2] B[] C[] D[] E[I1]")]
		[InlineData(Table.CustomAttribute, "reverse", "A[] B[] C[c1,c2] D[] E[]")]
		[InlineData(Table.CustomAttribute, "rotate", "A[a1,a2] B[b1,b2] C[c1,c2] D[d1,d2] E[e1]")]
		[InlineData(Table.CustomAttribute, "both", "A[a1,a2] B[] C[] D[] E[e1,e2]")]
		[InlineData(Table.MethodSemantics, "reverse", "A[] B[] C[get_PC,set_PC] D[] E[]")]
		[InlineData(Table.MethodSemantics, "rotate", "A[get_PA,set_PA] B[get_PB,set_PB] C[get_PC,set_PC] D[get_PD,set_PD] E[get_PE]")]
		[InlineData(Table.MethodSemantics, "both", "A[get_PA,set_PA] B[] C[] D[] E[get_PE,set_PE]")]
		[InlineData(Table.GenericParam, "reverse", "G1`2[] G2`2[] G3`2[T3,U3] G4`2[] G5`1[]")]
		[InlineData(Table.GenericParam, "rotate", "G1`2[T1,U1] G2`2[T2,U2] G3`2[T3,U3] G4`2[T4,U4] G5`1[]")]
		[InlineData(Table.GenericParam, "both", "G1`2[T1,U1] G2`2[] G3`2[] G4`2[] G5`1[T5]")]
		[InlineData(Table.GenericParamConstraint, "reverse", "G1`2[T1:I1,T1:I2] G2`2[T2:I1,T2:I2] G3`2[T3:I1,T3:I2] G4`2[T4:I1,T4:I2] G5`1[T5:I1]")]
		[InlineData(Table.GenericParamConstraint, "rotate", "G1`2[T1:I1,T1:I2] G2`2[T2:I1,T2:I2] G3`2[T3:I1,T3:I2] G4`2[T4:I1,T4:I2] G5`1[T5:I1]")]
		[InlineData(Table.GenericParamConstraint, "both", "G1`2[T1:I1,T1:I2] G2`2[T2:I1,T2:I2] G3`2[T3:I1,T3:I2] G4`2[T4:I1,T4:I2] G5`1[T5:I1]")]
		public void RowsAreTheOnesThatMonoFinds(Table table, string order, string expected) {
			string[] types = table is Table.GenericParam or Table.GenericParamConstraint ? ["G1`2", "G2`2", "G3`2", "G4`2", "G5`1"] : ["A", "B", "C", "D", "E"];
			// Mono reads uncompressed metadata (#-) in the same way
			foreach (bool uncompressed in new[] { false, true }) {
				var image = CreateImage(table, order, uncompressed);

				Assert.Equal(expected, ReadWithDnlib(image, table, types));
#if NETFRAMEWORK
				if (MonoRuntime.IsAvailable)
					Assert.Equal(expected, fixture.Program.Run(image, $"{table} {string.Join(",", types)}", mustSucceed: true));
#else
				_ = fixture;
#endif
			}
		}
	}
}
