// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// <see cref="TypeDef.Module"/> of a nested type is the module of its outermost declaring type
	/// </summary>
	public class TypeDefModuleTests {
		// It used to stop after 100 declaring types and return null
		[Fact]
		public void TypeNestedInMoreThan100Types() {
			var module = new ModuleDefUser("deep.dll");
			var assembly = new AssemblyDefUser("deep");
			assembly.Modules.Add(module);
			TypeDef type = new TypeDefUser("Ns", "T0");
			module.Types.Add(type);
			for (int i = 1; i <= 1000; i++) {
				var nested = new TypeDefUser("T" + i.ToString(CultureInfo.InvariantCulture));
				type.NestedTypes.Add(nested);
				type = nested;
			}
			Assert.Same(module, type.Module);
			Assert.Same(assembly, type.DefinitionAssembly);
		}

		// The NestedClass table of a corrupt file can make declaring types that form a cycle. The types have
		// no module.
		[Theory]
		[InlineData("B in B")]
		[InlineData("B in D,D in B")]
		[InlineData("B in D,D in F,F in D")]
		public void DeclaringTypesThatFormACycle(string changes) {
			byte[] image;
			const string source = "public class A { public class B { } } public class C { public class D { } } public class E { public class F { } }";
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile(source).Image)) {
				var stream = new MemoryStream();
				module.Write(stream);
				image = stream.ToArray();
			}
			var patcher = new MetadataPatcher(image);
			uint NestedClassRow(uint nested) =>
				Enumerable.Range(1, (int)patcher.GetRowCount(Table.NestedClass)).Select(a => (uint)a).Single(a => patcher.GetCell(Table.NestedClass, a, "NestedClass") == nested);
			foreach (var change in changes.Split(',')) {
				var names = change.Split(new[] { " in " }, System.StringSplitOptions.None);
				uint nested = patcher.FindRow(Table.TypeDef, "Name", names[0]);
				patcher.SetCell(Table.NestedClass, NestedClassRow(nested), "EnclosingClass", patcher.FindRow(Table.TypeDef, "Name", names[1]));
			}

			using (var module = ModuleDefMD.Load(patcher.ToArray())) {
				foreach (var name in new[] { "B", "D", "F" }) {
					var type = module.ResolveTypeDef(patcher.FindRow(Table.TypeDef, "Name", name))!;
					// B in the last case isn't in the cycle, but its declaring types lead to it
					bool inCycle = changes.Contains(name + " in");
					Assert.Equal(inCycle ? null : module, type.Module);
				}
				Assert.Same(module, module.Find("A", isReflectionName: false)!.Module);
			}
		}
	}
}
