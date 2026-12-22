// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The <see cref="TypeDef"/> properties that say whether it has members of some kind (<c>HasFields</c> etc.)
	/// and what kind of type it is (value type, delegate), its reflection name, its string format and an enum's
	/// underlying type. All types are created by the tests.
	/// </summary>
	public class TypeDefCountAndKindTests {
		readonly ModuleDefUser module;

		ICorLibTypes CorLib => module.CorLibTypes;

		public TypeDefCountAndKindTests() {
			module = new ModuleDefUser("Created.dll") { Kind = ModuleKind.Dll };
			new AssemblyDefUser("Created", new Version(1, 0, 0, 0)).Modules.Add(module);
		}

		// Found by mutation testing: ReflectionName escapes the characters that have a meaning in a reflection
		// type name, Name doesn't
		[Fact]
		public void ReflectionNameEscapesSpecialCharacters() {
			var type = new TypeDefUser("Ns", "A+B,C[D]");

			Assert.Equal(@"A\+B\,C\[D\]", type.ReflectionName);
			Assert.Equal("A+B,C[D]", type.Name);
		}

		// Found by mutation testing: nothing checked the Has* properties of a type without members
		[Fact]
		public void NewTypeHasNoMembers() {
			var type = new TypeDefUser("Ns", "Empty");

			Assert.False(type.HasDeclSecurities);
			Assert.False(type.HasCustomAttributes);
			Assert.False(type.HasFields);
			Assert.False(type.HasMethods);
			Assert.False(type.HasGenericParameters);
			Assert.False(type.HasEvents);
			Assert.False(type.HasProperties);
			Assert.False(type.HasNestedTypes);
			Assert.False(type.HasInterfaces);
		}

		// Found by mutation testing: a Has* property is true as soon as there's one member
		[Fact]
		public void TypeWithOneMemberOfEachKindHasMembers() {
			var type = new TypeDefUser("Ns", "Full");
			type.DeclSecurities.Add(new DeclSecurityUser());
			type.CustomAttributes.Add(new CustomAttribute(null));
			type.Fields.Add(new FieldDefUser("Field"));
			type.Methods.Add(new MethodDefUser("Method"));
			type.GenericParameters.Add(new GenericParamUser(0));
			type.Events.Add(new EventDefUser("Event"));
			type.Properties.Add(new PropertyDefUser("Property"));
			type.NestedTypes.Add(new TypeDefUser("Nested"));
			type.Interfaces.Add(new InterfaceImplUser(CorLib.GetTypeRef("System", "IDisposable")));

			Assert.True(type.HasDeclSecurities);
			Assert.True(type.HasCustomAttributes);
			Assert.True(type.HasFields);
			Assert.True(type.HasMethods);
			Assert.True(type.HasGenericParameters);
			Assert.True(type.HasEvents);
			Assert.True(type.HasProperties);
			Assert.True(type.HasNestedTypes);
			Assert.True(type.HasInterfaces);
		}

		// Found by mutation testing: a base type that is a TypeSpec is never System.ValueType or System.Enum,
		// also if it's a type of the core library
		[Fact]
		public void TypeWithAGenericBaseTypeOfTheCoreLibraryIsNoValueType() {
			var list = new GenericInstSig(new ClassSig(CorLib.GetTypeRef("System.Collections.Generic", "List`1")), CorLib.Int32);
			var type = new TypeDefUser("Ns", "Numbers", new TypeSpecUser(list));
			module.Types.Add(type);

			Assert.True(type.BaseType!.DefinitionAssembly.IsCorLib());
			Assert.False(type.IsValueType);
		}

		// Found by mutation testing: the base type of a value type must be in the System namespace
		[Theory]
		[InlineData("System", "ValueType", true)]
		[InlineData("System", "Enum", true)]
		[InlineData("Other", "ValueType", false)]
		[InlineData("System.Collections", "Enum", false)]
		public void BaseTypeOfAValueTypeIsInTheSystemNamespace(string baseNamespace, string baseName, bool expected) {
			var type = new TypeDefUser("Ns", "Value", CorLib.GetTypeRef(baseNamespace, baseName));
			module.Types.Add(type);

			Assert.Equal(expected, type.IsValueType);
		}

		// Found by mutation testing: in the core library itself every type that derives from System.ValueType or
		// System.Enum is a value type, except System.Enum (a class that derives from System.ValueType)
		[Theory]
		[InlineData("System", "Int32", "ValueType", true)]
		[InlineData("System", "DayOfWeek", "Enum", true)]
		[InlineData("System", "Enum", "ValueType", false)]
		// Only the full name System.Enum is special
		[InlineData("Other", "Enum", "ValueType", true)]
		[InlineData("Other", "Int32", "ValueType", true)]
		public void ValueTypesOfTheCoreLibrary(string @namespace, string name, string baseName, bool expected) {
			var coreModule = new ModuleDefUser("mscorlib.dll") { Kind = ModuleKind.Dll };
			new AssemblyDefUser("mscorlib", new Version(4, 0, 0, 0)).Modules.Add(coreModule);
			var objectType = new TypeDefUser("System", "Object");
			var valueType = new TypeDefUser("System", "ValueType", objectType);
			var enumType = new TypeDefUser("System", "Enum", valueType);
			coreModule.Types.Add(objectType);
			coreModule.Types.Add(valueType);
			coreModule.Types.Add(enumType);
			Assert.True(coreModule.Assembly.IsCorLib());

			TypeDef type;
			if (@namespace == "System" && name == "Enum")
				type = enumType;
			else {
				type = new TypeDefUser(@namespace, name, baseName == "Enum" ? enumType : valueType);
				coreModule.Types.Add(type);
			}

			Assert.Equal(expected, type.IsValueType);
		}

		// Found by mutation testing: a type without a base type is no delegate (and no value type or enum)
		[Fact]
		public void TypeWithoutABaseTypeIsNoDelegate() {
			var type = new TypeDefUser("Ns", "NoBase");
			module.Types.Add(type);

			Assert.Null(type.BaseType);
			Assert.False(type.IsDelegate);
			Assert.False(type.IsValueType);
			Assert.False(type.IsEnum);
		}

		// Found by mutation testing: the StringFormat setter replaces the string format bits and keeps all other bits
		[Fact]
		public void StringFormatSetterKeepsTheOtherBits() {
			var type = new TypeDefUser("Ns", "Text") {
				Attributes = TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.UnicodeClass | TypeAttributes.BeforeFieldInit,
			};

			type.StringFormat = TypeAttributes.AutoClass;

			Assert.Equal(TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.AutoClass | TypeAttributes.BeforeFieldInit, type.Attributes);
			Assert.Equal(TypeAttributes.AutoClass, type.StringFormat);

			// Bits of the value that aren't string format bits are ignored
			type.StringFormat = TypeAttributes.AnsiClass | TypeAttributes.Abstract;

			Assert.Equal(TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit, type.Attributes);
		}

		// Found by mutation testing: an enum's underlying type is the type of its first instance field. A static
		// field that isn't a literal is no instance field either.
		[Fact]
		public void EnumUnderlyingTypeIsTheTypeOfTheFirstInstanceField() {
			var type = new TypeDefUser("Ns", "Color", CorLib.GetTypeRef("System", "Enum")) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed };
			module.Types.Add(type);
			type.Fields.Add(new FieldDefUser("Shared", new FieldSig(CorLib.String), FieldAttributes.Public | FieldAttributes.Static));
			type.Fields.Add(new FieldDefUser("Red", new FieldSig(new ValueTypeSig(type)), FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal));
			// Not valid (a literal field is static), but it's no instance field for dnlib
			type.Fields.Add(new FieldDefUser("Odd", new FieldSig(CorLib.Int64), FieldAttributes.Public | FieldAttributes.Literal));
			type.Fields.Add(new FieldDefUser("value__", new FieldSig(CorLib.Byte), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName));

			Assert.Same(CorLib.Byte, type.GetEnumUnderlyingType());
		}
	}
}
