// dnlib: See LICENSE.txt for more info

using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// A <see cref="MethodDef"/> that was read from a file: the questions it answers without creating its
	/// collections, and a <c>Method</c> row that is in the method list of two types.
	/// </summary>
	public class MethodDefReaderTests {
		// Static classes: they have no constructor
		const string Source = @"
public static class A {
	public static void MA1() { }
	public static void MA2() { }
}
public static class B {
	public static void MB1() { }
	public static void MB2() { }
}
public static class C {
	public static T MC1<T>(T value) { return value; }
	[System.Obsolete]
	public static void MC2() { }
}
";
		static readonly byte[] image = CSharpCompiler.Compile(Source).Image;

		// Found by mutation testing: a method remembers that the file has no custom attributes, generic
		// parameters and security attributes for it, and the next answer is the same
		[Fact]
		public void HasPropertiesGiveTheSameAnswerEveryTime() {
			using (var module = ModuleDefMD.Load(image)) {
				var plain = module.Find("A", isReflectionName: true)!.FindMethod("MA1")!;
				var generic = module.Find("C", isReflectionName: true)!.FindMethod("MC1")!;
				var withAttribute = module.Find("C", isReflectionName: true)!.FindMethod("MC2")!;

				for (int i = 0; i < 3; i++) {
					Assert.False(plain.HasCustomAttributes);
					Assert.False(plain.HasGenericParameters);
					Assert.False(plain.HasDeclSecurities);
					Assert.True(generic.HasGenericParameters);
					Assert.False(generic.HasCustomAttributes);
					Assert.True(withAttribute.HasCustomAttributes);
					Assert.False(withAttribute.HasGenericParameters);
				}

				Assert.Empty(plain.CustomAttributes);
				Assert.Empty(plain.GenericParameters);
				Assert.Empty(plain.DeclSecurities);
				Assert.Equal("T", Assert.Single(generic.GenericParameters).Name);
				Assert.Equal("System.ObsoleteAttribute", Assert.Single(withAttribute.CustomAttributes).TypeFullName);
			}
		}

		// Found by mutation testing: invalid metadata can have a Method row that is in the method list of two
		// types. Each type gets its own MethodDef for the row, and each of them owns its params and its generic
		// parameters: they aren't the ones of the other MethodDef.
		[Fact]
		public void AMethodRowOfTwoTypesGetsItsOwnGenericParamsAndParams() {
			// The method list of A ends where the one of B starts: after MC1, the first method of C. The method
			// list of B is then empty (the next one, C's, starts before it), and MC1 is a method of A and of C.
			var patcher = new MetadataPatcher(image);
			uint firstMethodOfC = patcher.GetCell(Table.TypeDef, patcher.FindRow(Table.TypeDef, "Name", "C"), "MethodList");
			patcher.SetCell(Table.TypeDef, patcher.FindRow(Table.TypeDef, "Name", "B"), "MethodList", firstMethodOfC + 1);

			using (var module = ModuleDefMD.Load(patcher.ToArray())) {
				var typeA = module.Find("A", isReflectionName: true)!;
				var typeC = module.Find("C", isReflectionName: true)!;
				Assert.Equal(new[] { "MA1", "MA2", "MB1", "MB2", "MC1" }, typeA.Methods.Select(a => a.Name.String));
				Assert.Equal(new[] { "MC1", "MC2" }, typeC.Methods.Select(a => a.Name.String));
				Assert.Empty(module.Find("B", isReflectionName: true)!.Methods);

				var methodOfA = typeA.FindMethod("MC1")!;
				var methodOfC = typeC.FindMethod("MC1")!;
				Assert.NotSame(methodOfA, methodOfC);
				Assert.Same(typeA, methodOfA.DeclaringType);
				Assert.Same(typeC, methodOfC.DeclaringType);

				foreach (var method in new[] { methodOfA, methodOfC }) {
					Assert.True(method.HasGenericParameters);
					var genericParam = Assert.Single(method.GenericParameters);
					Assert.Equal("T", genericParam.Name);
					Assert.Same(method, genericParam.Owner);
					var param = Assert.Single(method.ParamDefs);
					Assert.Equal("value", param.Name);
					Assert.Same(method, param.DeclaringMethod);
				}
				Assert.NotSame(methodOfA.GenericParameters[0], methodOfC.GenericParameters[0]);
				Assert.NotSame(methodOfA.ParamDefs[0], methodOfC.ParamDefs[0]);
			}
		}
	}
}
