// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The size of a field whose type is a <see cref="TypeDef"/> (see <see cref="FieldDef.GetFieldSize(out uint)"/>)
	/// when a compiler doesn't write such a type.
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

		// The size of a struct with sequential or explicit layout is calculated if it has no size in its ClassLayout row
		[Theory]
		[InlineData(TypeAttributes.SequentialLayout)]
		[InlineData(TypeAttributes.ExplicitLayout)]
		public void StructWithALayoutButNoSizeInItHasTheSizeOfItsFields(TypeAttributes layout) {
			var type = AddType("Struct", "ValueType", layout);
			type.Fields.Add(new FieldDefUser("Value", new FieldSig(CorLib.Int32), FieldAttributes.Public) { FieldOffset = layout == TypeAttributes.ExplicitLayout ? 0U : null });
			var field = AddFieldOfType(type);

			// No ClassLayout row
			Assert.True(field.GetFieldSize(out uint size));
			Assert.Equal(4U, size);

			type.ClassLayout = new ClassLayoutUser(4, 0);
			Assert.True(field.GetFieldSize(out size));
			Assert.Equal(4U, size);

			type.ClassLayout = new ClassLayoutUser(4, 12);
			Assert.True(field.GetFieldSize(out size));
			Assert.Equal(12U, size);
		}

		// The CLR uses the end of the last field if the size in the ClassLayout row is less than that
		[Theory]
		[InlineData(TypeAttributes.SequentialLayout, 0, 1, 24U)]
		[InlineData(TypeAttributes.SequentialLayout, 1, 1, 17U)]
		[InlineData(TypeAttributes.SequentialLayout, 0, 23, 24U)]
		[InlineData(TypeAttributes.SequentialLayout, 0, 40, 40U)]
		[InlineData(TypeAttributes.ExplicitLayout, 0, 1, 18U)]
		[InlineData(TypeAttributes.ExplicitLayout, 0, 40, 40U)]
		public void SizeInTheClassLayoutThatIsLessThanTheFieldsIsIgnored(TypeAttributes layout, int packingSize, int classSize, uint expected) {
			var type = AddType("Struct", "ValueType", layout);
			var types = new TypeSig[] { CorLib.Int64, CorLib.Byte, CorLib.Int64 };
			for (int i = 0; i < types.Length; i++)
				type.Fields.Add(new FieldDefUser("F" + i, new FieldSig(types[i]), FieldAttributes.Public) { FieldOffset = layout == TypeAttributes.ExplicitLayout ? (uint)i * 5 : null });
			type.Fields.Add(new FieldDefUser("Static", new FieldSig(CorLib.Int64), FieldAttributes.Public | FieldAttributes.Static));
			type.ClassLayout = new ClassLayoutUser((ushort)packingSize, (uint)classSize);

			Assert.True(AddFieldOfType(type).GetFieldSize(out uint size));
			Assert.Equal(expected, size);
		}

		// The fields can be enums and structs, with or without a ClassLayout
		[Fact]
		public void SizeInTheClassLayoutThatIsLessThanItsStructFieldsIsIgnored() {
			var enumType = AddType("Enum", "Enum", TypeAttributes.AutoLayout);
			enumType.Fields.Add(new FieldDefUser("value__", new FieldSig(CorLib.Int64), FieldAttributes.Public));
			var inner = AddType("Inner", "ValueType", TypeAttributes.SequentialLayout);
			inner.Fields.Add(new FieldDefUser("A", new FieldSig(CorLib.Int32), FieldAttributes.Public));
			inner.Fields.Add(new FieldDefUser("B", new FieldSig(CorLib.Int32), FieldAttributes.Public));
			module.Context = ModuleDef.CreateModuleContext();
			var innerRef = new TypeRefUser(module, "", "Inner", module);
			var outer = AddType("Outer", "ValueType", TypeAttributes.SequentialLayout);
			outer.Fields.Add(new FieldDefUser("A", new FieldSig(new ValueTypeSig(enumType)), FieldAttributes.Public));
			outer.Fields.Add(new FieldDefUser("B", new FieldSig(new ValueTypeSig(inner)), FieldAttributes.Public));
			outer.Fields.Add(new FieldDefUser("C", new FieldSig(new ValueTypeSig(innerRef)), FieldAttributes.Public));
			outer.ClassLayout = new ClassLayoutUser(0, 1);
			var field = AddFieldOfType(outer);

			Assert.True(field.GetFieldSize(out uint size));
			Assert.Equal(24U, size);
			outer.ClassLayout = new ClassLayoutUser(0, 100);
			Assert.True(field.GetFieldSize(out size));
			Assert.Equal(100U, size);
		}

		// Each struct has two fields of the next one, and the last one has a field of the first one
		[Fact]
		public void SizeOfNestedStructsIsFoundQuickly() {
			var types = new TypeDefUser[50];
			for (int i = 0; i < types.Length; i++)
				types[i] = AddType("S" + i, "ValueType", TypeAttributes.SequentialLayout);
			for (int i = 0; i < types.Length; i++) {
				for (int j = 0; j < 2; j++)
					types[i].Fields.Add(new FieldDefUser("F" + j, new FieldSig(new ValueTypeSig(types[(i + 1) % types.Length])), FieldAttributes.Public));
				types[i].ClassLayout = new ClassLayoutUser(0, 1);
			}

			Assert.True(AddFieldOfType(types[types.Length - 1]).GetFieldSize(out _));
			Assert.True(AddFieldOfType(types[0]).GetFieldSize(out _));
		}

		sealed class NewObjectsResolver : IAssemblyResolver {
			public const int TypeCount = 60;
			public int Count;

			// Each struct has two fields of the next one
			public AssemblyDef Resolve(IAssembly? assembly, ModuleDef? sourceModule) {
				Count++;
				var module = new ModuleDefUser("Structs.dll") { Kind = ModuleKind.Dll, Context = new ModuleContext(this) };
				var result = new AssemblyDefUser("Structs", new Version(1, 0, 0, 0));
				result.Modules.Add(module);
				var assemblyRef = new AssemblyRefUser("Structs", new Version(1, 0, 0, 0));
				for (int i = 0; i < TypeCount; i++) {
					var type = new TypeDefUser("", "S" + i, module.CorLibTypes.GetTypeRef("System", "ValueType")) { Attributes = TypeAttributes.Public | TypeAttributes.SequentialLayout };
					for (int j = 0; j < 2; j++)
						type.Fields.Add(new FieldDefUser("F" + j, new FieldSig(new ValueTypeSig(new TypeRefUser(module, "", "S" + (i + 1), assemblyRef))), FieldAttributes.Public));
					type.ClassLayout = new ClassLayoutUser(0, 1);
					module.Types.Add(type);
				}
				return result;
			}
		}

		// Fixed in this commit: exponential time if the assembly resolver doesn't cache the assemblies
		[Fact]
		public void SizeOfNestedStructsIsFoundQuicklyIfTheResolverReturnsNewObjects() {
			var resolver = new NewObjectsResolver();
			module.Context = new ModuleContext(resolver);
			var field = new FieldDefUser("Field", new FieldSig(new ValueTypeSig(new TypeRefUser(module, "", "S0", new AssemblyRefUser("Structs", new Version(1, 0, 0, 0))))), FieldAttributes.Public);
			holder.Fields.Add(field);

			Assert.True(field.GetFieldSize(out _));
			Assert.InRange(resolver.Count, 1000, 3000);
		}

		// Fixed in this commit: TypeDef rows can share a list of fields. The type of each field is another struct with the same
		// fields, so all of them were checked again for every struct.
		[Fact]
		public void SizeOfStructsThatShareTheirFieldsIsFoundQuickly() {
			const int structCount = 500, dataFieldCount = 2000;
			var types = new TypeDefUser[structCount * 2];
			for (int i = 0; i < types.Length; i++) {
				types[i] = AddType("S" + i, "ValueType", TypeAttributes.SequentialLayout);
				types[i].ClassLayout = new ClassLayoutUser(0, 1);
			}
			for (int i = 0; i < structCount; i++)
				types[0].Fields.Add(new FieldDefUser("F" + i, new FieldSig(new ValueTypeSig(types[i * 2])), FieldAttributes.Public));
			// The fields of the last types in the TypeDef table are after them
			module.Types.Remove(holder);
			module.Types.Add(holder);
			var data = new byte[AddFieldOfType(types[0]).GetFieldSize()];
			holder.Fields.Clear();
			for (int i = 0; i < dataFieldCount; i++) {
				var field = AddFieldOfType(types[0]);
				field.Attributes = FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.HasFieldRVA;
				field.InitialValue = data;
			}
			var stream = new MemoryStream();
			module.Write(stream);
			var patcher = new MetadataPatcher(stream.ToArray());
			uint firstRid = patcher.FindRow(Table.TypeDef, "Name", "S0");
			for (int i = 0; i < types.Length; i++)
				patcher.SetCell(Table.TypeDef, firstRid + (uint)i, "FieldList", i % 2 == 0 ? 1U : structCount + 1);

			using var readModule = ModuleDefMD.Load(patcher.ToArray());
			Assert.Equal(structCount, readModule.Find("S0", isReflectionName: true)!.Fields.Count);
			Assert.Equal(structCount, readModule.Find("S2", isReflectionName: true)!.Fields.Count);
			var fields = readModule.Find("Holder", isReflectionName: true)!.Fields;
			Assert.Equal(dataFieldCount, fields.Count);
			foreach (var field in fields)
				_ = field.InitialValue;
			Assert.True(fields[0].GetFieldSize(out _));
		}

		// The field of an inline array is repeated
		[Theory]
		[InlineData(5, 20U)]
		[InlineData(int.MaxValue, 0U)]
		[InlineData(0, 0U)]
		public void InlineArrayWithAutoLayout(int length, uint expected) {
			var type = AddType("InlineArray", "ValueType", TypeAttributes.AutoLayout);
			type.Fields.Add(new FieldDefUser("Value", new FieldSig(CorLib.Int32), FieldAttributes.Public));
			var constructor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(CorLib.Void, CorLib.Int32), CorLib.GetTypeRef("System.Runtime.CompilerServices", "InlineArrayAttribute"));
			type.CustomAttributes.Add(new CustomAttribute(constructor, new[] { new CAArgument(CorLib.Int32, length) }));
			var field = AddFieldOfType(type);

			if (expected == 0)
				AssertNoSize(field);
			else {
				Assert.True(field.GetFieldSize(out uint size));
				Assert.Equal(expected, size);
			}
		}

		// Activator.CreateInstance() doesn't call a vararg constructor
		[Fact]
		public void VarArgConstructorIsNotTheDefaultConstructor() {
			const MethodAttributes attributes = MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName;
			var constructor = new MethodDefUser(".ctor", MethodSig.CreateInstance(CorLib.Void), attributes);
			holder.Methods.Add(constructor);
			var varArgSig = MethodSig.CreateInstance(CorLib.Void);
			varArgSig.CallingConvention |= CallingConvention.VarArg;
			holder.Methods.Add(new MethodDefUser(".ctor", varArgSig, attributes));

			Assert.Same(constructor, holder.FindDefaultConstructor());
		}
	}
}
