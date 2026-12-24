// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// <see cref="TypeDef.Resolve(MemberRef, SigComparerOptions)"/> with a field reference: how the name is
	/// compared and which fields are skipped. The types are created by the tests and nothing is loaded by the
	/// runtime: <see cref="ClrMemberRefResolutionRuleTests"/> has the same cases and asks the runtime too (it
	/// finds the same fields), and <see cref="DuplicateMemberResolutionTests"/> compares the order with the
	/// runtime's.
	/// </summary>
	public class TypeDefResolveFieldTests {
		readonly ModuleDefUser module;
		readonly TypeDefUser type;

		ICorLibTypes CorLib => module.CorLibTypes;

		public TypeDefResolveFieldTests() {
			module = new ModuleDefUser("Created.dll") { Kind = ModuleKind.Dll };
			new AssemblyDefUser("Created", new Version(1, 0, 0, 0)).Modules.Add(module);
			type = new TypeDefUser("", "Holder", CorLib.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public };
			module.Types.Add(type);
		}

		FieldDefUser AddField(string name, TypeSig fieldType, FieldAttributes attributes) {
			var field = new FieldDefUser(name, new FieldSig(fieldType), attributes);
			type.Fields.Add(field);
			return field;
		}

		IMemberForwarded? Resolve(string name, TypeSig fieldType, SigComparerOptions options = 0) =>
			type.Resolve(new MemberRefUser(module, name, new FieldSig(fieldType), type), options);

		// Found by mutation testing: field names are case sensitive
		[Fact]
		public void FieldNamesAreCaseSensitive() {
			var field = AddField("Field", CorLib.Int32, FieldAttributes.Public);

			Assert.Same(field, Resolve("Field", CorLib.Int32));
			Assert.Null(Resolve("FIELD", CorLib.Int32));
			Assert.Null(Resolve("field", CorLib.Int32));
		}

		// Found by mutation testing: the caller's options are used, eg. names can be compared without case
		[Fact]
		public void FieldNamesAreNotCaseSensitiveIfTheOptionIsUsed() {
			var field = AddField("Field", CorLib.Int32, FieldAttributes.Public);

			Assert.Same(field, Resolve("FIELD", CorLib.Int32, SigComparerOptions.CaseInsensitiveMethodFieldNames));
			Assert.Same(field, Resolve("field", CorLib.Int32, SigComparerOptions.CaseInsensitiveMethodFieldNames | SigComparerOptions.PrivateScopeIsComparable));
			// The type of the field is still compared
			Assert.Null(Resolve("FIELD", CorLib.String, SigComparerOptions.CaseInsensitiveMethodFieldNames));
		}

		// Found by mutation testing: a literal field (a constant) is never found
		[Fact]
		public void LiteralFieldIsNotFound() {
			AddField("Field", CorLib.Int32, FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal);

			Assert.Null(Resolve("Field", CorLib.Int32));
		}

		// Found by mutation testing: a literal field is also skipped if several static fields match
		[Fact]
		public void LiteralFieldIsSkippedIfSeveralStaticFieldsMatch() {
			AddField("Field", CorLib.Int32, FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal);
			var first = AddField("Field", CorLib.Int32, FieldAttributes.Public | FieldAttributes.Static);
			AddField("Field", CorLib.Int32, FieldAttributes.PrivateScope | FieldAttributes.Static);

			Assert.Same(first, Resolve("Field", CorLib.Int32));
		}

		// Found by mutation testing: a field with the same name and another type is also skipped if several
		// static fields match
		[Fact]
		public void FieldWithAnotherTypeIsSkippedIfSeveralStaticFieldsMatch() {
			AddField("Field", CorLib.String, FieldAttributes.Public | FieldAttributes.Static);
			var first = AddField("Field", CorLib.Int32, FieldAttributes.Public | FieldAttributes.Static);
			AddField("Field", CorLib.Int32, FieldAttributes.PrivateScope | FieldAttributes.Static);

			Assert.Same(first, Resolve("Field", CorLib.Int32));
		}
	}
}
