// dnlib: See LICENSE.txt for more info

using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The body of a method is read from the file when <see cref="MethodDef.Body"/> is used the first time, and
	/// the method then keeps it. <see cref="MethodDef.FreeMethodBody"/> makes the method forget it (to save
	/// memory): the next use reads it from the file again.
	/// </summary>
	public class FreeMethodBodyTests {
		static MethodDef GetMain(ModuleDefMD module) => module.Find("Features.Program", isReflectionName: true)!.FindMethod("Main")!;

		[Fact]
		public void FreedBodyIsReadAgainFromTheFile() {
			using (var module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image)) {
				var main = GetMain(module);
				var body = main.Body!;
				var codes = body.Instructions.Select(a => a.OpCode.Code).ToList();
				Assert.Same(body, main.Body);

				main.FreeMethodBody();

				Assert.NotSame(body, main.Body);
				Assert.Equal(codes.ToArray(), main.Body!.Instructions.Select(a => a.OpCode.Code).ToArray());
				Assert.Same(main.Body, main.Body);
			}
		}

		// The changes of a body that's freed are lost: it's the caller's job not to free such a body
		[Fact]
		public void ChangedBodyThatIsFreedIsTheOriginalBodyAgain() {
			using (var module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image)) {
				var main = GetMain(module);
				int originalCount = main.Body!.Instructions.Count;
				main.Body.Instructions.Insert(0, OpCodes.Nop.ToInstruction());

				main.FreeMethodBody();

				Assert.Equal(originalCount, main.Body.Instructions.Count);
			}
		}

		[Fact]
		public void FreeingABodyThatWasNotReadDoesNothing() {
			using (var module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image)) {
				var main = GetMain(module);

				main.FreeMethodBody();
				main.FreeMethodBody();

				Assert.NotEmpty(main.Body!.Instructions);
			}
		}

		// The body of a method created with the API can't be read again from a file, so it isn't freed.
		// Fixed in this commit: FreeMethodBody() set it to null for good.
		[Fact]
		public void TheBodyOfACreatedMethodIsNotFreed() {
			var module = new ModuleDefUser("Test.dll");
			var method = new MethodDefUser("Method", MethodSig.CreateStatic(module.CorLibTypes.Void));
			var body = new CilBody();
			body.Instructions.Add(OpCodes.Ret.ToInstruction());
			method.Body = body;

			method.FreeMethodBody();

			Assert.Same(body, method.Body);
			Assert.True(method.HasBody);
		}

		// The native body is read with the IL body: a method with an IL body has no native body
		[Fact]
		public void NativeBodyOfAReadMethodIsReadWithItsBody() {
			using (var module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image)) {
				var main = GetMain(module);

				Assert.Null(main.NativeBody);
				Assert.NotNull(main.Body);
			}
		}
	}
}
