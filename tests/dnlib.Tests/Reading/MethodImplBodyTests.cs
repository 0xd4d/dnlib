// dnlib: See LICENSE.txt for more info

using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// The body of a <c>MethodImpl</c> row (the method that implements another one) is a method of the type. It's
	/// usually a <c>MethodDef</c> token, but it can also be a <c>MemberRef</c> whose class is the type itself:
	/// a <c>TypeRef</c>, or a <c>TypeSpec</c> with a generic instance or just <c>class Type</c>.
	/// </summary>
	public class MethodImplBodyTests {
		// ilasm writes the body of an .override directive that's in the class scope as a MemberRef whose class is a
		// TypeSpec with the signature `class C`
		const string Source = @"
.assembly extern mscorlib { }
.assembly TestAssembly { }
.module TestAssembly.dll

.class interface public abstract auto ansi I`1<T>
{
  .method public hidebysig newslot abstract virtual instance int32 M(!T t) cil managed { }
}

.class public auto ansi beforefieldinit C extends [mscorlib]System.Object implements class I`1<string>
{
  .override method instance int32 class I`1<string>::M(!0) with method instance int32 class C::MInC(string)

  .method public hidebysig newslot virtual instance int32 MInC(string t) cil managed
  {
    ldc.i4.5
    ret
  }

  .method public hidebysig specialname rtspecialname instance void .ctor() cil managed
  {
    ldarg.0
    call instance void [mscorlib]System.Object::.ctor()
    ret
  }
}";

		static readonly byte[] image = IlAssembler.Assemble(Source).Image;

		static void AssertOverride(ModuleDef module) {
			var method = module.Find("C", isReflectionName: true)!.FindMethod("MInC")!;
			var methodOverride = Assert.Single(method.Overrides);
			// The override keeps the reference that the file has
			Assert.Equal(method.FullName, methodOverride.MethodBody.FullName);
			Assert.Equal("System.Int32 I`1<System.String>::M(System.String)", methodOverride.MethodDeclaration.FullName);
		}

		[Fact]
		public void BodyIsAMemberRefOfATypeSpecWithAClassSignature() {
			using var module = ModuleDefMD.Load(image);
			Assert.True(module.TablesStream.TryReadMethodImplRow(1, out var row));
			var body = Assert.IsType<MemberRef>(module.ResolveToken(new MDToken(dnlib.DotNet.MD.CodedToken.MethodDefOrRef.Decode(row.MethodBody))), exactMatch: false);
			Assert.IsType<ClassSig>(Assert.IsType<TypeSpec>(body.Class, exactMatch: false).TypeSig);
		}

		// .NET 10 or later loads an assembly with two types with the same name. The method must be a method of the type
		// that has the MethodImpl row. The other type was used for the first type, and its method had no override.
		[Fact]
		public void BodyIsAMemberRefOfATypeRefAndAnotherTypeHasTheSameName() {
			var module = new ModuleDefUser("Test.dll") { Kind = ModuleKind.Dll };
			var corLib = module.CorLibTypes;
			var iface = new TypeDefUser("", "I", null) { Attributes = TypeAttributes.Interface | TypeAttributes.Abstract };
			module.Types.Add(iface);
			var sig = MethodSig.CreateInstance(corLib.Void);
			var declaration = new MethodDefUser("M", sig, MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Abstract | MethodAttributes.NewSlot);
			iface.Methods.Add(declaration);
			for (int i = 0; i < 2; i++) {
				var outer = new TypeDefUser("Ns", "Outer", corLib.Object.TypeDefOrRef);
				var type = new TypeDefUser("", "A", corLib.Object.TypeDefOrRef) { Attributes = TypeAttributes.NestedPublic };
				type.Interfaces.Add(new InterfaceImplUser(iface));
				var method = new MethodDefUser("X", sig, MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot) { Body = new dnlib.DotNet.Emit.CilBody() };
				method.Body.Instructions.Add(dnlib.DotNet.Emit.OpCodes.Ret.ToInstruction());
				type.Methods.Add(method);
				var typeRef = new TypeRefUser(module, "", "A", new TypeRefUser(module, "Ns", "Outer", module));
				method.Overrides.Add(new MethodOverride(new MemberRefUser(module, "X", sig, typeRef), declaration));
				module.Types.Add(outer);
				outer.NestedTypes.Add(type);
			}
			var stream = new MemoryStream();
			module.Write(stream);

			using var read = ModuleDefMD.Load(stream.ToArray());
			var types = read.Types.Where(a => a.Name == "Outer").Select(a => a.NestedTypes.Single()).ToArray();
			Assert.Equal(2, types.Length);
			Assert.All(types, type => Assert.Single(Assert.Single(type.Methods).Overrides));
		}

		// Fixed in this commit: only a generic instance TypeSpec was accepted, so the method had no override, and
		// the written file had no MethodImpl row: the CLR couldn't load the type anymore
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void OverrideIsReadAndWritten(bool preserveTokens) {
			using var module = ModuleDefMD.Load(image);
			AssertOverride(module);

			var options = new dnlib.DotNet.Writer.ModuleWriterOptions(module);
			if (preserveTokens)
				options.MetadataOptions.Flags |= dnlib.DotNet.Writer.MetadataFlags.PreserveAll;
			var stream = new MemoryStream();
			module.Write(stream, options);
			using var written = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(1U, written.TablesStream.MethodImplTable.Rows);
			AssertOverride(written);
		}
	}
}
