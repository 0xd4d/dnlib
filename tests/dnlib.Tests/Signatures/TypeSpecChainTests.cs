// dnlib: See LICENSE.txt for more info

using dnlib.DotNet;
using dnlib.Tests.Writer;
using Xunit;

namespace dnlib.Tests.Signatures {
	/// <summary>
	/// A signature can use a TypeSpec row (eg. as a custom modifier), whose signature can use another TypeSpec
	/// row, and so on
	/// </summary>
	public class TypeSpecChainTests {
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

		// Fixed in e1d7e07f: only 4 were read
		[Theory, InlineData(1), InlineData(5), InlineData(32)]
		public void ChainOfTypeSpecsIsRead(int typeSpecCount) =>
			Assert.Equal(typeSpecCount, WriteAndCountTypeSpecs(typeSpecCount));

		// The chain could also be a loop, so there's a limit
		[Fact]
		public void VeryLongChainOfTypeSpecsEndsAtALimit() {
			int count = WriteAndCountTypeSpecs(500);

			Assert.InRange(count, 32, 499);
		}

		// Creates a chain of TypeSpecs where every TypeSpec references the next one twice:
		// 'T modopt(next TypeSpec) modopt(next TypeSpec)', and T is int32 or the generic parameter !0.
		// The last TypeSpec is 'T[]'. Returns the first TypeSpec.
		static TypeSpec CreateDoubleChain(ModuleDef module, int typeSpecCount, bool genericParameter) {
			TypeSpec next = new TypeSpecUser(new SZArraySig(CreateLeaf(module, genericParameter)));
			for (int i = 1; i < typeSpecCount; i++)
				next = new TypeSpecUser(new CModOptSig(next, new CModOptSig(next, CreateLeaf(module, genericParameter))));
			return next;
		}

		static TypeSig CreateLeaf(ModuleDef module, bool genericParameter) =>
			genericParameter ? new GenericVar(0) : module.CorLibTypes.Int32;

		// Before the fix, the signatures of all later TypeSpecs were checked for generic parameters every
		// time a TypeSpec was created, and a TypeSpec with a generic parameter was created again (and its
		// signature read again) every time it was referenced: 2^30 steps for this 2 KB file.
		[Theory, InlineData(false), InlineData(true)]
		public void ChainThatReferencesEveryTypeSpecTwiceIsReadOnce(bool genericParameter) {
			const int typeSpecCount = 30;
			var created = new CreatedModule();
			var first = CreateDoubleChain(created.Module, typeSpecCount, genericParameter);
			created.AddField("Field", new CModOptSig(first, created.Module.CorLibTypes.Int32));

			using (var module = created.WriteAndRead()) {
				Assert.Equal((uint)typeSpecCount, module.TablesStream.TypeSpecTable.Rows);
				var typeSpec = Assert.IsType<TypeSpec>(
					Assert.IsType<CModOptSig>(CreatedModule.GetType(module).FindField("Field")!.FieldSig.Type).Modifier, exactMatch: false);
				int count = 1;
				while (typeSpec.TypeSig is CModOptSig outer) {
					Assert.Equal(genericParameter, typeSpec.ContainsGenericParameter);
					var inner = Assert.IsType<CModOptSig>(outer.Next);
					// Both modifiers are the same TypeSpec, also when it has a generic parameter (such a
					// TypeSpec isn't cached by the module)
					Assert.Same(outer.Modifier, inner.Modifier);
					typeSpec = Assert.IsType<TypeSpec>(outer.Modifier, exactMatch: false);
					count++;
				}
				Assert.Equal(typeSpecCount, count);
				Assert.IsType<SZArraySig>(typeSpec.TypeSig);
				Assert.Equal(genericParameter, typeSpec.ContainsGenericParameter);
			}
		}

		// A TypeSpec with a generic parameter is still created again when it's resolved again
		[Fact]
		public void TypeSpecWithGenericParameterIsNotCachedByTheModule() {
			var created = new CreatedModule();
			var first = CreateDoubleChain(created.Module, 3, genericParameter: true);
			created.AddField("Field", new CModOptSig(first, created.Module.CorLibTypes.Int32));

			using (var module = created.WriteAndRead()) {
				for (uint rid = 1; rid <= 3; rid++) {
					var typeSpec = module.ResolveTypeSpec(rid)!;
					Assert.True(typeSpec.ContainsGenericParameter);
					Assert.NotSame(typeSpec, module.ResolveTypeSpec(rid));
				}
			}
		}

		// Before the fix, a TypeSpec was checked again every time it was referenced: 2^60 steps
		[Theory, InlineData(false), InlineData(true)]
		public void ContainsGenericParameterChecksASharedTypeSpecOnce(bool genericParameter) {
			var created = new CreatedModule();
			var first = CreateDoubleChain(created.Module, 60, genericParameter: false);
			TypeSig signature = new CModOptSig(first, new CModOptSig(first, CreateLeaf(created.Module, genericParameter)));

			Assert.False(first.ContainsGenericParameter);
			Assert.Equal(genericParameter, signature.ContainsGenericParameter);
			Assert.Equal(genericParameter, new TypeSpecUser(signature).ContainsGenericParameter);
		}

		// The generic parameter is in the last TypeSpec of the chain
		[Fact]
		public void ContainsGenericParameterFindsItInASharedTypeSpec() {
			var created = new CreatedModule();
			var first = CreateDoubleChain(created.Module, 20, genericParameter: false);
			var last = first;
			while (last.TypeSig is CModOptSig modifier)
				last = (TypeSpec)modifier.Modifier;
			Assert.False(first.ContainsGenericParameter);

			last.TypeSig = new SZArraySig(new GenericVar(0));

			Assert.True(first.ContainsGenericParameter);
		}

		// The first reference to 'shared' is so deep that the recursion limit is hit before its generic
		// parameter is found, the second one isn't: the first result must not be used for the second.
		[Fact]
		public void ContainsGenericParameterChecksATypeSpecAgainAtASmallerDepth() {
			var created = new CreatedModule();
			var int32 = created.Module.CorLibTypes.Int32;
			TypeSig deep = new GenericVar(0);
			for (int i = 0; i < 60; i++)
				deep = new SZArraySig(deep);
			var shared = new TypeSpecUser(deep);
			Assert.True(shared.ContainsGenericParameter);
			ITypeDefOrRef deepReference = shared;
			for (int i = 0; i < 30; i++)
				deepReference = new TypeSpecUser(new CModOptSig(deepReference, int32));
			Assert.False(deepReference.ContainsGenericParameter);

			var both = new TypeSpecUser(new CModOptSig(deepReference, new CModOptSig(shared, int32)));

			Assert.True(both.ContainsGenericParameter);
		}

		// 'shared' is first checked so deep that the recursion limit is hit before its generic parameter is
		// found. Then 'user' (which references 'shared') is checked at a depth where that result is reused:
		// the result for 'user' is limited too and must not be used for the last, shallow reference to it.
		[Fact]
		public void ContainsGenericParameterChecksAUserOfALimitedTypeSpecAgainAtASmallerDepth() {
			var created = new CreatedModule();
			var int32 = created.Module.CorLibTypes.Int32;
			TypeSig deep = new GenericVar(0);
			for (int i = 0; i < 60; i++)
				deep = new SZArraySig(deep);
			var shared = new TypeSpecUser(deep);
			var user = new TypeSpecUser(new CModOptSig(shared, int32));
			Assert.True(user.ContainsGenericParameter);
			ITypeDefOrRef deepShared = shared;
			ITypeDefOrRef deepUser = user;
			for (int i = 0; i < 30; i++) {
				deepShared = new TypeSpecUser(new CModOptSig(deepShared, int32));
				deepUser = new TypeSpecUser(new CModOptSig(deepUser, int32));
			}
			Assert.False(deepShared.ContainsGenericParameter);
			Assert.False(deepUser.ContainsGenericParameter);

			var all = new TypeSpecUser(new CModOptSig(deepShared, new CModOptSig(deepUser, new CModOptSig(user, int32))));

			Assert.True(all.ContainsGenericParameter);
		}
	}
}
