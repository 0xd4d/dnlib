// dnlib: See LICENSE.txt for more info

using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.Tests.Reading;
using dnlib.Tests.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Signatures {
	/// <summary>
	/// The signature of a generic method has the number of its generic parameters. The CLR ignores that number: it
	/// uses the GenericParam rows of the method, so a method whose signature has another number can be called. (A
	/// MemberRef's signature must have the same number as the method's.)
	/// </summary>
	public class GenericParameterCountTests {
		// static int Method<T>(int value) => value + 1, and Run() that returns Method<string>(41) with `call` or `calli`
		static byte[] Create(uint count, bool useCalli) {
			var created = new CreatedModule();
			var types = created.Module.CorLibTypes;
			var method = created.AddMethod("Method", OpCodes.Ldarg_0.ToInstruction(), OpCodes.Ldc_I4_1.ToInstruction(), OpCodes.Add.ToInstruction(), OpCodes.Ret.ToInstruction());
			method.MethodSig = MethodSig.CreateStaticGeneric(count, types.Int32, types.Int32);
			method.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			var instantiation = new MethodSpecUser(method, new GenericInstMethodSig(types.String));
			var run = useCalli ?
				created.AddMethod("Run", Instruction.CreateLdcI4(41), OpCodes.Ldftn.ToInstruction(instantiation), OpCodes.Calli.ToInstruction(MethodSig.CreateStaticGeneric(count, types.Int32, types.Int32)), OpCodes.Ret.ToInstruction()) :
				created.AddMethod("Run", Instruction.CreateLdcI4(41), OpCodes.Call.ToInstruction(instantiation), OpCodes.Ret.ToInstruction());
			run.MethodSig = MethodSig.CreateStatic(types.Int32);
			return created.Write();
		}

		static void AssertRuns(byte[] image) {
			// Mono doesn't ignore the number: "Could not resolve signature of method"
			if (ClrReaderComparison.IsMono)
				return;
			using (var assembly = new LoadedAssembly(image))
				Assert.Equal(42, assembly.Assembly.GetType("Ns.Type", throwOnError: true)!.GetMethod("Run")!.Invoke(null, null));
		}

		// Fixed in this commit: dnlib couldn't read the signatures if the number was bigger than 0xFFFF, and the module
		// couldn't be written
		[Theory]
		[InlineData(1, false)]
		[InlineData(0x10000, false)]
		[InlineData(0x1FFFFFFF, false)]
		[InlineData(0x10000, true)]
		[InlineData(0x1FFFFFFF, true)]
		public void MethodWithAnotherGenericParameterCountInItsSignatureCanBeCalled(int count, bool useCalli) {
			var image = Create((uint)count, useCalli);
			AssertRuns(image);

			using (var module = ModuleDefMD.Load(image)) {
				var type = CreatedModule.GetType(module);
				var method = type.FindMethod("Method")!;
				Assert.Equal((uint)count, method.MethodSig!.GenParamCount);
				Assert.Equal("System.Int32", Assert.Single(method.MethodSig.Params).FullName);
				Assert.Single(method.GenericParameters);
				if (useCalli) {
					var calli = type.FindMethod("Run")!.Body!.Instructions.Single(a => a.OpCode.Code == Code.Calli);
					Assert.Equal((uint)count, Assert.IsType<MethodSig>(calli.Operand).GenParamCount);
				}
			}

			AssertRuns(RoundTrip.CheckWithNewMetadata(image));
			AssertRuns(RoundTrip.CheckWithPreservedMetadata(image));
		}
	}
}
