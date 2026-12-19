// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using dnlib.DotNet;
using dnlib.Tests.Reading;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.CustomAttributes {
	/// <summary>
	/// An enum whose underlying type (the type of its instance field) is another enum. No compiler creates one,
	/// but the runtime loads it: its values are stored like the values of the other enum. The other enum can be
	/// nested in a generic type, then the field's type is a generic instance.
	/// </summary>
	public class EnumOfEnumTests {
		const string Source = @"
using System;
public enum E { }
public enum Middle { }
public enum Inner : short { }
public class G<T> { public enum Nested : short { } }
public class A : Attribute {
	public object Value;
	public E Named { get; set; }
	public A(E value) => Value = value;
	public A(E[] value) => Value = value;
	public A(object value) => Value = value;
}
public class Argument { }
public class ArrayArgument { }
public class BoxedArgument { }
public class NamedArgument { }
";
		static readonly byte[] baseImage = ClrReaderComparison.CreateBaseImage(Source);
		const short Value = 0x1234;

		static FieldDef GetValueField(ModuleDef module, string enumName) => module.Find(enumName, isReflectionName: true)!.Fields.Single(a => !a.IsStatic);

		static void SetUnderlyingType(ModuleDef module, string enumName, string underlyingEnumName) =>
			GetValueField(module, enumName).FieldSig!.Type = module.Find(underlyingEnumName, isReflectionName: true)!.ToTypeSig();

		// E's underlying type is Middle. Middle's underlying type is Inner (a normal enum), or G<int>.Nested (a
		// normal enum in a generic type) if 'generic' is true. Every class gets an attribute with the value: as an
		// argument, in an array, boxed and as a named argument.
		static byte[] CreateImage(bool generic) {
			using (var module = ModuleDefMD.Load(baseImage)) {
				// .NET Framework remembers the assembly that an AssemblyResolve handler returned for a name
				module.Assembly!.Name = generic ? "EnumOfGenericEnum" : "EnumOfEnum";
				SetUnderlyingType(module, "E", "Middle");
				if (generic) {
					var nested = new ValueTypeSig(module.Find("G`1+Nested", isReflectionName: true)!);
					GetValueField(module, "Middle").FieldSig!.Type = new GenericInstSig(nested, module.CorLibTypes.Int32);
				}
				else
					SetUnderlyingType(module, "Middle", "Inner");
				var enumType = module.Find("E", isReflectionName: true)!.ToTypeSig();
				var attributeType = module.Find("A", isReflectionName: true)!;
				var enumValue = new CAArgument(enumType, Value);

				CustomAttribute Add(string typeName, Func<TypeSig, bool> isParameterType, CAArgument argument) {
					var constructor = attributeType.FindConstructors().Single(a => isParameterType(a.MethodSig!.Params[0]));
					var attribute = new CustomAttribute(constructor, new[] { argument });
					module.Find(typeName, isReflectionName: true)!.CustomAttributes.Add(attribute);
					return attribute;
				}

				Add("Argument", a => a is ValueTypeSig, enumValue);
				Add("ArrayArgument", a => a is SZArraySig, new CAArgument(new SZArraySig(enumType), new List<CAArgument> { enumValue, enumValue }));
				Add("BoxedArgument", a => a.ElementType == ElementType.Object, enumValue);
				Add("NamedArgument", a => a is ValueTypeSig, enumValue).NamedArguments.Add(new CANamedArgument(false, enumType, "Named", enumValue));

				// Throws if there's a writer error
				var stream = new MemoryStream();
				module.Write(stream);
				return stream.ToArray();
			}
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ValuesAreRead(bool generic) {
			using (var module = ModuleDefMD.Load(CreateImage(generic))) {
				CustomAttribute Read(string typeName) {
					var attribute = module.Find(typeName, isReflectionName: true)!.CustomAttributes.Single();
					Assert.False(attribute.IsRawBlob);
					return attribute;
				}
				void Check(CAArgument argument) {
					Assert.Equal("E", argument.Type.FullName);
					Assert.Equal(Value, argument.Value);
				}

				Check(Read("Argument").ConstructorArguments.Single());
				var elements = Assert.IsAssignableFrom<IList<CAArgument>>(Read("ArrayArgument").ConstructorArguments.Single().Value);
				Assert.Equal(2, elements.Count);
				Assert.All(elements, Check);
				Check(Read("BoxedArgument").ConstructorArguments.Single());
				Check(Read("NamedArgument").ConstructorArguments.Single());
				Check(Read("NamedArgument").NamedArguments.Single().Argument);
			}
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ReflectionReadsTheValues(bool generic) {
			Assert.SkipWhen(Type.GetType("Mono.Runtime") is not null, "Mono hangs when it loads an enum whose underlying type is an enum");
			using (var loaded = new LoadedAssembly(CreateImage(generic))) {
				// .NET Framework loads the assembly of an enum argument's type by name, and it doesn't find an
				// assembly that was loaded from bytes
				ResolveEventHandler resolve = (sender, e) => e.Name == loaded.Assembly.FullName ? loaded.Assembly : null;
				AppDomain.CurrentDomain.AssemblyResolve += resolve;
				try {
					CustomAttributeData Read(string typeName) => loaded.Assembly.GetType(typeName, throwOnError: true)!.GetCustomAttributesData().Single();
					void Check(CustomAttributeTypedArgument argument) {
						Assert.Equal("E", argument.ArgumentType.FullName);
						Assert.Same(loaded.Assembly, argument.ArgumentType.Assembly);
						Assert.Equal(Value, argument.Value);
					}

					Check(Read("Argument").ConstructorArguments.Single());
					var elements = Assert.IsAssignableFrom<IList<CustomAttributeTypedArgument>>(Read("ArrayArgument").ConstructorArguments.Single().Value);
					Assert.Equal(2, elements.Count);
					Assert.All(elements, Check);
					Check(Read("BoxedArgument").ConstructorArguments.Single());
					Check(Read("NamedArgument").ConstructorArguments.Single());
					Check(Read("NamedArgument").NamedArguments.Single().TypedValue);
				}
				finally {
					AppDomain.CurrentDomain.AssemblyResolve -= resolve;
				}
			}
		}

		// An enum that is its own underlying type can't be loaded by the runtime. The attribute stays a blob.
		[Fact]
		public void EnumThatIsItsOwnUnderlyingTypeIsNotRead() {
			byte[] image;
			using (var module = ModuleDefMD.Load(CreateImage(generic: false))) {
				SetUnderlyingType(module, "Middle", "E");
				var stream = new MemoryStream();
				module.Write(stream);
				image = stream.ToArray();
			}
			using (var module = ModuleDefMD.Load(image))
				Assert.True(module.Find("Argument", isReflectionName: true)!.CustomAttributes.Single().IsRawBlob);
		}

		// The underlying type is a value type of an assembly that can't be found: it could be an enum. The value is
		// read like the value of an enum that can't be found: as an Int32. If the value has another size, the
		// attribute stays a blob.
		[Theory]
		[InlineData(false, 4)]
		[InlineData(true, 4)]
		[InlineData(false, 2)]
		[InlineData(true, 2)]
		[InlineData(false, 8)]
		[InlineData(true, 8)]
		public void UnderlyingTypeThatCanNotBeFoundIsReadAsAnInt32(bool generic, int valueSize) {
			object value = valueSize == 2 ? (short)0x1234 : valueSize == 4 ? 0x12345678 : (object)0x123456789ABCDEF0;
			byte[] image;
			using (var module = ModuleDefMD.Load(baseImage)) {
				var missingAssembly = new AssemblyRefUser("MissingAssembly", new Version(1, 0, 0, 0));
				TypeSig missing = new ValueTypeSig(new TypeRefUser(module, "Missing", "SomeType", missingAssembly));
				if (generic)
					missing = new GenericInstSig((ValueTypeSig)missing, module.CorLibTypes.Int32);
				GetValueField(module, "E").FieldSig!.Type = missing;
				var enumType = module.Find("E", isReflectionName: true)!.ToTypeSig();
				var constructor = module.Find("A", isReflectionName: true)!.FindConstructors().Single(a => a.MethodSig!.Params[0] is ValueTypeSig);
				module.Find("Argument", isReflectionName: true)!.CustomAttributes.Add(new CustomAttribute(constructor, new[] { new CAArgument(enumType, value) }));
				// Throws if there's a writer error
				var stream = new MemoryStream();
				module.Write(stream);
				image = stream.ToArray();
			}
			using (var module = ModuleDefMD.Load(image)) {
				var attribute = module.Find("Argument", isReflectionName: true)!.CustomAttributes.Single();
				if (valueSize != 4) {
					Assert.True(attribute.IsRawBlob);
					var valueBytes = valueSize == 2 ? new byte[] { 0x34, 0x12 } : new byte[] { 0xF0, 0xDE, 0xBC, 0x9A, 0x78, 0x56, 0x34, 0x12 };
					Assert.Equal(new byte[] { 1, 0 }.Concat(valueBytes).Concat(new byte[] { 0, 0 }), attribute.RawData);
				}
				else {
					Assert.False(attribute.IsRawBlob);
					var argument = attribute.ConstructorArguments.Single();
					Assert.Equal("E", argument.Type.FullName);
					Assert.Equal(0x12345678, argument.Value);
				}
			}
		}
	}
}
