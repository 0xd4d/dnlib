// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.Tests.Writer;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// Properties of a <see cref="TypeSpec"/> that depend on its signature, and the exact limits of the reader
	/// when the signature of a TypeSpec row uses another TypeSpec row (see <c>TypeSpecChainTests</c>)
	/// </summary>
	public class TypeSpecPropertyAndNestingLimitTests {
		// Found by mutation testing: IsValueType and IsPrimitive are those of the signature.
		[Fact]
		public void IsValueTypeAndIsPrimitiveAreThoseOfTheSignature() {
			var module = new ModuleDefUser("Main.dll");
			var int32 = new TypeSpecUser(module.CorLibTypes.Int32);
			var valueType = new TypeSpecUser(new ValueTypeSig(new TypeRefUser(module, "Ns", "Struct")));
			var @string = new TypeSpecUser(module.CorLibTypes.String);
			var withoutSignature = new TypeSpecUser();

			Assert.True(int32.IsValueType);
			Assert.True(int32.IsPrimitive);
			Assert.True(valueType.IsValueType);
			Assert.False(valueType.IsPrimitive);
			Assert.False(@string.IsValueType);
			Assert.False(@string.IsPrimitive);
			Assert.False(withoutSignature.IsValueType);
			Assert.False(withoutSignature.IsPrimitive);
		}

		// Found by mutation testing: ReflectionName escapes the chars that have a meaning in a reflection type name.
		[Fact]
		public void ReflectionNameIsEscaped() {
			var typeSpec = new TypeSpecUser(new SZArraySig(new ClassSig(new TypeRefUser(null, "Ns", "A+B"))));

			Assert.Equal("A+B[]", typeSpec.TypeName);
			Assert.Equal(@"A\+B[]", typeSpec.ReflectionName);
		}

		// Found by mutation testing: HasCustomDebugInfos is true if there's one.
		[Fact]
		public void HasCustomDebugInfosIsTrueIfThereIsOne() {
			var typeSpec = new TypeSpecUser();
			Assert.False(typeSpec.HasCustomDebugInfos);

			typeSpec.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(Guid.NewGuid(), new byte[] { 1 }));

			Assert.True(typeSpec.HasCustomDebugInfos);
		}

		sealed class TypeSpecWithALazySignature : TypeSpec {
			readonly TypeSig signature;
			public TypeSpecWithALazySignature(TypeSig signature) => this.signature = signature;

			protected override TypeSig? GetTypeSigAndExtraData_NoLock(out byte[]? extraData) {
				extraData = new byte[] { 1, 2, 3 };
				return signature;
			}
		}

		// Found by mutation testing: a subclass gives the signature and the extra data together. The extra data is
		// read from it also if ExtraData is used before TypeSig.
		[Fact]
		public void ExtraDataOfASubclassIsReadBeforeTheSignatureIsUsed() {
			var module = new ModuleDefUser("Main.dll");

			var typeSpec = new TypeSpecWithALazySignature(module.CorLibTypes.Int32);

			Assert.Equal(new byte[] { 1, 2, 3 }, typeSpec.ExtraData);
			Assert.Same(module.CorLibTypes.Int32, typeSpec.TypeSig);
		}

		// Creates a field whose type is 'int32 modopt(TypeSpec 1)', where TypeSpec 1 is
		// 'int32 modopt(TypeSpec 2)', ..., and the last TypeSpec is 'int32 modopt(System.Object)'.
		// Returns the number of TypeSpecs that dnlib reads when the written module is read.
		static int WriteAndCountTypeSpecs(int typeSpecCount) {
			var created = new CreatedModule();
			var int32 = created.Module.CorLibTypes.Int32;
			ITypeDefOrRef modifier = created.Module.CorLibTypes.Object.TypeDefOrRef;
			for (int i = 0; i < typeSpecCount; i++)
				modifier = new TypeSpecUser(new CModOptSig(modifier, int32));
			created.AddField("Field", new CModOptSig(modifier, int32));

			using (var module = created.WriteAndRead()) {
				Assert.Equal((uint)typeSpecCount, module.TablesStream.TypeSpecTable.Rows);
				int count = 0;
				var signature = CreatedModule.GetType(module).FindField("Field")!.FieldSig.Type as CModOptSig;
				while (signature?.Modifier is TypeSpec typeSpec) {
					count++;
					signature = typeSpec.TypeSig as CModOptSig;
				}
				return count;
			}
		}

		// Found by mutation testing: the limit is exactly 32 TypeSpec signatures that are being read at the same
		// time. The 33rd TypeSpec of a chain isn't read (the modifier that references it is null).
		[Theory]
		[InlineData(32, 32)]
		[InlineData(33, 32)]
		[InlineData(34, 32)]
		public void ChainOfTypeSpecsEndsAfter32(int typeSpecCount, int expectedCount) =>
			Assert.Equal(expectedCount, WriteAndCountTypeSpecs(typeSpecCount));

		static TypeSpec GetOuter(ModuleDef module) =>
			Assert.IsType<TypeSpec>(((CModOptSig)CreatedModule.GetType(module).FindField("Outer")!.FieldSig.Type).Modifier, exactMatch: false);

		static int CountArrays(TypeSig signature, out TypeSig elementType) {
			int count = 0;
			while (signature is SZArraySig array) {
				count++;
				signature = array.Next;
			}
			elementType = signature;
			return count;
		}

		// Found by mutation testing: a TypeSpec whose signature is read because another TypeSpec's signature uses it
		// continues at the depth of that signature, so that the total depth of all of them is limited. 'outer' is
		// 60 arrays deep and then uses 'inner', which is 60 arrays deep too: each one alone is below the limit of
		// 100, but 'inner' is read at the depth of the modifier and its innermost types are too deep. When it's read
		// first, on its own, it's read completely.
		[Fact]
		public void NestedTypeSpecIsReadAtTheDepthOfTheSignatureThatUsesIt() {
			const int arrayCount = 60;
			var created = new CreatedModule();
			var int32 = created.Module.CorLibTypes.Int32;
			TypeSig innerSignature = int32;
			for (int i = 0; i < arrayCount; i++)
				innerSignature = new SZArraySig(innerSignature);
			TypeSig outerSignature = new CModOptSig(new TypeSpecUser(innerSignature), int32);
			for (int i = 0; i < arrayCount; i++)
				outerSignature = new SZArraySig(outerSignature);
			created.AddField("Outer", new CModOptSig(new TypeSpecUser(outerSignature), int32));
			var image = created.Write();

			uint innerRid;
			using (var module = ModuleDefMD.Load(image)) {
				var outer = GetOuter(module);
				Assert.Equal(arrayCount, CountArrays(outer.TypeSig, out var outerElementType));
				var inner = Assert.IsType<TypeSpec>(Assert.IsType<CModOptSig>(outerElementType).Modifier, exactMatch: false);
				innerRid = inner.Rid;

				// RecursionCounter.MAX_RECURSION_COUNT (100) - the depth of the modifier in 'outer' (61)
				Assert.Equal(39, CountArrays(inner.TypeSig, out var innerElementType));
				Assert.True(innerElementType.IsInvalid);
			}

			using (var module = ModuleDefMD.Load(image)) {
				var inner = module.ResolveTypeSpec(innerRid)!;
				Assert.Equal(arrayCount, CountArrays(inner.TypeSig, out var innerElementType));
				Assert.Equal(ElementType.I4, innerElementType.ElementType);

				// It's not read again
				Assert.Equal(arrayCount, CountArrays(GetOuter(module).TypeSig, out var outerElementType));
				Assert.Same(inner, Assert.IsType<CModOptSig>(outerElementType).Modifier);
			}
		}
	}
}
