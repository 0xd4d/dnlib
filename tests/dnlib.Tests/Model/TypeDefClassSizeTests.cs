// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The size of a field whose type is a <see cref="TypeDef"/> (see <see cref="FieldDef.GetFieldSize(out uint)"/>)
	/// when the type has no size that dnlib knows. A compiler doesn't write these types.
	/// </summary>
	public class TypeDefClassSizeTests {
		readonly ModuleDefUser module;
		readonly TypeDefUser holder;

		ICorLibTypes CorLib => module.CorLibTypes;

		public TypeDefClassSizeTests() {
			module = new ModuleDefUser("Created.dll") { Kind = ModuleKind.Dll };
			new AssemblyDefUser("Created", new Version(1, 0, 0, 0)).Modules.Add(module);
			holder = new TypeDefUser("", "Holder", CorLib.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public };
			module.Types.Add(holder);
		}

		TypeDefUser AddType(string name, string baseTypeName, TypeAttributes layout) {
			var type = new TypeDefUser("", name, CorLib.GetTypeRef("System", baseTypeName)) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed | layout };
			module.Types.Add(type);
			return type;
		}

		// Adds a field whose signature says that the type is a value type
		FieldDef AddFieldOfType(TypeDef type) {
			var field = new FieldDefUser("Field" + holder.Fields.Count, new FieldSig(new ValueTypeSig(type)), FieldAttributes.Public);
			holder.Fields.Add(field);
			return field;
		}

		static void AssertNoSize(FieldDef field) {
			Assert.False(field.GetFieldSize(out uint size));
			Assert.Equal(0U, size);
		}

		// Found by mutation testing: a signature can say 'valuetype' and name a class: the class has no size
		[Fact]
		public void ClassInAValueTypeSignatureHasNoSize() {
			var type = AddType("Class", "Object", TypeAttributes.SequentialLayout);
			type.ClassLayout = new ClassLayoutUser(0, 16);

			AssertNoSize(AddFieldOfType(type));
		}

		// Found by mutation testing: a struct with sequential or explicit layout only has a size that dnlib
		// knows if its ClassLayout row has one
		[Theory]
		[InlineData(TypeAttributes.SequentialLayout)]
		[InlineData(TypeAttributes.ExplicitLayout)]
		public void StructWithALayoutButNoSizeInItHasNoSize(TypeAttributes layout) {
			var type = AddType("Struct", "ValueType", layout);
			type.Fields.Add(new FieldDefUser("Value", new FieldSig(CorLib.Int32), FieldAttributes.Public));
			var field = AddFieldOfType(type);

			// No ClassLayout row
			AssertNoSize(field);

			type.ClassLayout = new ClassLayoutUser(4, 0);
			AssertNoSize(field);

			type.ClassLayout = new ClassLayoutUser(4, 12);
			Assert.True(field.GetFieldSize(out uint size));
			Assert.Equal(12U, size);
		}
	}
}
