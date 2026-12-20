// dnlib: See LICENSE.txt for more info

using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// The implementation flags of a method say what is at its address (RVA): IL code, native code, or nothing
	/// that dnlib reads (OPTIL, or a method that the runtime implements). The tests change the flags of a method
	/// with IL code.
	/// </summary>
	public class NativeMethodBodyTests {
		static readonly byte[] validImage = CSharpCompiler.Compile("public class C { public static int M() => 42; }").Image;

		static ModuleDefMD LoadWithCodeType(MethodImplAttributes codeType, out MethodDef method) {
			var patcher = new MetadataPatcher(validImage);
			uint rid = patcher.FindRow(Table.Method, "Name", "M");
			var module = ModuleDefMD.Load(patcher.SetCell(Table.Method, rid, "ImplFlags", (uint)codeType).ToArray());
			method = module.ResolveMethod(rid)!;
			Assert.Equal(codeType, method.ImplAttributes);
			Assert.NotEqual((dnlib.PE.RVA)0, method.RVA);
			return module;
		}

		[Fact]
		public void MethodWithILCodeHasACilBody() {
			using (LoadWithCodeType(MethodImplAttributes.IL, out var method))
				Assert.Equal(2, Assert.IsType<CilBody>(method.MethodBody).Instructions.Count);
		}

		// Found by mutation testing: the body of a method with native code only has the address of the code
		[Fact]
		public void MethodWithNativeCodeHasANativeBodyWithItsAddress() {
			using (LoadWithCodeType(MethodImplAttributes.Native, out var method)) {
				Assert.Equal(method.RVA, Assert.IsType<NativeMethodBody>(method.MethodBody).RVA);
				Assert.Null(method.Body);
				Assert.Equal(method.RVA, method.NativeBody!.RVA);
			}
		}

		// Found by mutation testing: the other code types have no body
		[Theory]
		[InlineData(MethodImplAttributes.OPTIL)]
		[InlineData(MethodImplAttributes.Runtime)]
		public void MethodWithAnotherCodeTypeHasNoBody(MethodImplAttributes codeType) {
			using (LoadWithCodeType(codeType, out var method))
				Assert.Null(method.MethodBody);
		}
	}
}
