// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.CustomAttributes {
	/// <summary>
	/// Generic custom attributes (C# 11, eg. <c>[Generic&lt;int&gt;(5)]</c>) and custom attribute arguments
	/// whose type is an enum that's nested in a generic type. The attributes are on
	/// <c>Features.GenericAttributeUser</c> in Fixtures/Sources/Features.cs.
	/// </summary>
	public class GenericAttributeTests {
		static ModuleDefMD LoadFeatures() => ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);

		static ModuleDefMD LoadWrittenFeatures() => ModuleDefMD.Load(RoundTrip.CheckWithNewMetadata(Fixtures.Fixtures.Features.Image));

		// The tests run with the original module and with the module after dnlib wrote it
		public static TheoryData<bool> OriginalAndWritten => [false, true];

		static ModuleDefMD Load(bool written) => written ? LoadWrittenFeatures() : LoadFeatures();

		static List<CustomAttribute> GetAttributes(ModuleDef module, string attributeTypeFullName) {
			var user = module.Find("Features.GenericAttributeUser", isReflectionName: true);
			Assert.NotNull(user);
			return [.. user.CustomAttributes.Where(a => a.AttributeType?.FullName == attributeTypeFullName)];
		}

		static CustomAttribute GetAttribute(ModuleDef module, string attributeTypeFullName) =>
			Assert.Single(GetAttributes(module, attributeTypeFullName));

		[Theory, MemberData(nameof(OriginalAndWritten))]
		public void NoCustomAttributeInTheModuleIsARawBlob(bool written) {
			// dnlib keeps the bytes of a custom attribute it can't decode. Everything in this module can be decoded
			// without loading other assemblies.
			using var module = Load(written);
			foreach (var type in module.GetTypes()) {
				Assert.DoesNotContain(type.CustomAttributes, a => a.IsRawBlob);
				foreach (var method in type.Methods)
					Assert.DoesNotContain(method.CustomAttributes, a => a.IsRawBlob);
				foreach (var field in type.Fields)
					Assert.DoesNotContain(field.CustomAttributes, a => a.IsRawBlob);
			}
		}

		[Theory, MemberData(nameof(OriginalAndWritten))]
		public void ArgumentTypesAreTheGenericArguments(bool written) {
			using var module = Load(written);
			// [Generic<int>(5, Property = 6)]
			var attribute = GetAttribute(module, "Features.GenericAttribute`1<System.Int32>");

			var argument = Assert.Single(attribute.ConstructorArguments);
			Assert.Equal("System.Int32", argument.Type?.FullName);
			Assert.Equal(5, argument.Value);
			var property = Assert.Single(attribute.NamedArguments);
			Assert.Equal("Property", property.Name);
			Assert.False(property.IsField);
			Assert.Equal("System.Int32", property.Type?.FullName);
			Assert.Equal(6, property.Value);
		}

		// The type of an attribute can have a modifier. The CLR ignores it.
		// Fixed in this commit: the attribute was a raw blob
		[Fact]
		public void TypeOfTheAttributeCanHaveAModifier() {
			byte[] image;
			using (var module = LoadFeatures()) {
				var attribute = GetAttribute(module, "Features.GenericAttribute`1<System.Int32>");
				var constructor = (MemberRef)attribute.Constructor!;
				constructor.Class = new TypeSpecUser(new CModOptSig(module.CorLibTypes.Object.TypeDefOrRef, ((TypeSpec)constructor.Class!).TypeSig!));
				var stream = new System.IO.MemoryStream();
				module.Write(stream);
				image = stream.ToArray();
			}
			using (var module = ModuleDefMD.Load(image)) {
				var user = module.Find("Features.GenericAttributeUser", isReflectionName: true)!;
				var attribute = Assert.Single(user.CustomAttributes, a => a.Constructor is MemberRef { Class: TypeSpec { TypeSig: CModOptSig } });

				Assert.False(attribute.IsRawBlob);
				Assert.Equal("System.Int32", attribute.ConstructorArguments[0].Type.FullName);
				Assert.Equal(5, attribute.ConstructorArguments[0].Value);
				Assert.Contains(attribute, user.CustomAttributes.FindAll("Features.GenericAttribute`1"));
			}
		}

		[Theory, MemberData(nameof(OriginalAndWritten))]
		public void ArrayArgumentHasTheGenericArgumentAsElementType(bool written) {
			using var module = Load(written);
			// [Generic<string>(new[] { "a", null }, 1.5, Field = new[] { "b" })]
			var attribute = GetAttribute(module, "Features.GenericAttribute`1<System.String>");

			Assert.Equal(2, attribute.ConstructorArguments.Count);
			Assert.Equal("System.String[]", attribute.ConstructorArguments[0].Type?.FullName);
			var elements = Assert.IsType<IList<CAArgument>>(attribute.ConstructorArguments[0].Value, exactMatch: false);
			Assert.Equal(2, elements.Count);
			Assert.Equal("a", (UTF8String?)elements[0].Value);
			Assert.Null(elements[1].Value);

			// The second parameter's type is object. dnlib gives the argument the type of the value.
			var boxed = attribute.ConstructorArguments[1];
			Assert.Equal("System.Double", boxed.Type?.FullName);
			Assert.Equal(1.5, boxed.Value);

			var field = Assert.Single(attribute.NamedArguments);
			Assert.True(field.IsField);
			Assert.Equal("System.String[]", field.Type?.FullName);
		}

		[Theory, MemberData(nameof(OriginalAndWritten))]
		public void TypeArgumentIsAType(bool written) {
			using var module = Load(written);
			// [Generic<Type>(typeof(List<>), Property = typeof(Dictionary<int, string[]>))]
			var attribute = GetAttribute(module, "Features.GenericAttribute`1<System.Type>");

			var argument = Assert.Single(attribute.ConstructorArguments);
			Assert.Equal("System.Collections.Generic.List`1", Assert.IsType<TypeSig>(argument.Value, exactMatch: false).FullName);
			var property = Assert.Single(attribute.NamedArguments);
			Assert.Equal("System.Collections.Generic.Dictionary`2<System.Int32,System.String[]>", Assert.IsType<TypeSig>(property.Value, exactMatch: false).FullName);
		}

		[Theory, MemberData(nameof(OriginalAndWritten))]
		public void EnumArgumentIsReadAsItsUnderlyingType(bool written) {
			using var module = Load(written);
			// [Generic<Color>(Color.Blue, Field = new[] { Color.Red, Color.Green })], Color is a byte enum
			var attribute = GetAttribute(module, "Features.GenericAttribute`1<Features.Color>");

			var argument = Assert.Single(attribute.ConstructorArguments);
			Assert.Equal("Features.Color", argument.Type?.FullName);
			Assert.Equal((byte)4, argument.Value);
			var field = Assert.Single(attribute.NamedArguments);
			var elements = Assert.IsType<IList<CAArgument>>(field.Value, exactMatch: false);
			Assert.Equal([(byte)1, (byte)2], elements.Select(a => a.Value).ToArray());
		}

		[Theory, MemberData(nameof(OriginalAndWritten))]
		public void AttributeWithTwoGenericArguments(bool written) {
			using var module = Load(written);
			// [Generic<string, long>("key", long.MinValue, new long[] { 1, 2 })]
			var attribute = GetAttribute(module, "Features.GenericAttribute`2<System.String,System.Int64>");

			Assert.Equal(3, attribute.ConstructorArguments.Count);
			Assert.Equal("key", (UTF8String?)attribute.ConstructorArguments[0].Value);
			Assert.Equal(long.MinValue, attribute.ConstructorArguments[1].Value);
			Assert.Equal("System.Int64[]", attribute.ConstructorArguments[2].Type?.FullName);
		}

		[Theory, MemberData(nameof(OriginalAndWritten))]
		public void EnumNestedInAGenericTypeIsReadAsAnEnum(bool written) {
			using var module = Load(written);
			// [Everything(typeof(GenericOwner<int>.Kind), Color.Red, GenericOwner<string>.Kind.Second)]
			// Kind is a short enum
			var attribute = GetAttributes(module, "Features.EverythingAttribute").Single(a => a.ConstructorArguments.Count == 3);

			var type = Assert.IsType<TypeSig>(attribute.ConstructorArguments[0].Value, exactMatch: false);
			Assert.Equal("Features.GenericOwner`1/Kind<System.Int32>", type.FullName);
			// The third parameter's type is object. dnlib gives the argument the type of the value.
			var boxed = attribute.ConstructorArguments[2];
			Assert.Equal("Features.GenericOwner`1/Kind<System.String>", boxed.Type?.FullName);
			Assert.Equal((short)5, boxed.Value);
		}

		[Theory, MemberData(nameof(OriginalAndWritten))]
		public void EnumNestedInAGenericTypeInAnObjectArray(bool written) {
			using var module = Load(written);
			// [Everything(null, null, null, new object[] { GenericOwner<int>.Kind.Second, new[] { GenericOwner<int>.Kind.First } })]
			var attribute = GetAttributes(module, "Features.EverythingAttribute").Single(a => a.ConstructorArguments.Count == 4);

			var objects = Assert.IsType<IList<CAArgument>>(attribute.ConstructorArguments[3].Value, exactMatch: false);
			Assert.Equal(2, objects.Count);
			var first = objects[0];
			Assert.Equal("Features.GenericOwner`1/Kind<System.Int32>", first.Type?.FullName);
			Assert.Equal((short)5, first.Value);
			var second = objects[1];
			Assert.Equal("Features.GenericOwner`1/Kind<System.Int32>[]", second.Type?.FullName);
			var elements = Assert.IsType<IList<CAArgument>>(second.Value, exactMatch: false);
			Assert.Equal((short)0, Assert.Single(elements).Value);
		}

		const string GenericParameterInParameterTypeSource = @"
using System;
public class Owner<T> {
	public enum Kind : byte { First, Second = 5 }
}
public sealed class MyAttribute<T> : Attribute {
	public MyAttribute(Owner<T>.Kind kind, Owner<T>.Kind[] kinds) { }
	public MyAttribute(T[] values) { }
}
[My<int>(Owner<int>.Kind.Second, new[] { Owner<int>.Kind.First })]
public class C { }
[My<string>(new[] { ""a"" })]
public class D { }
";

		// Fixed in this commit: only a parameter type T was replaced with the generic argument, so the type of the first
		// argument was Owner<T>.Kind and not Owner<int>.Kind, unlike the type of the same value in a named argument
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void GenericParameterCanBeAnywhereInTheTypeOfAParameter(bool written) {
			var image = CSharpCompiler.Compile(GenericParameterInParameterTypeSource).Image;
			if (written)
				image = RoundTrip.CheckWithNewMetadata(image);
			using var module = ModuleDefMD.Load(image);

			var arguments = Assert.Single(module.Find("C", isReflectionName: true)!.CustomAttributes).ConstructorArguments;
			Assert.Equal(new[] { "Owner`1/Kind<System.Int32>", "Owner`1/Kind<System.Int32>[]" }, arguments.Select(a => a.Type.FullName));
			Assert.Equal((byte)5, arguments[0].Value);
			var element = Assert.Single(Assert.IsType<IList<CAArgument>>(arguments[1].Value, exactMatch: false));
			Assert.Equal("Owner`1/Kind<System.Int32>", element.Type.FullName);
			Assert.Equal((byte)0, element.Value);
			var strings = Assert.Single(Assert.Single(module.Find("D", isReflectionName: true)!.CustomAttributes).ConstructorArguments);
			Assert.Equal("System.String[]", strings.Type.FullName);
			// The constructor isn't changed
			var constructor = module.Find("C", isReflectionName: true)!.CustomAttributes[0].Constructor!;
			Assert.IsType<GenericVar>(Assert.IsType<GenericInstSig>(constructor.MethodSig!.Params[0]).GenericArguments[0]);
		}

		// Creates a module whose attributes all have the same constructor: MyAttribute<int>(ParamType)
		static ModuleDefMD CreateModuleWithGenericAttributes(int attributeCount, System.Func<ModuleDef, TypeSig> createParamType) {
			var module = new ModuleDefUser("Test.dll");
			new AssemblyDefUser("Test", new System.Version(1, 0, 0, 0)).Modules.Add(module);
			var attributeType = new TypeDefUser("Ns", "MyAttribute`1", module.CorLibTypes.GetTypeRef("System", "Attribute"));
			attributeType.GenericParameters.Add(new GenericParamUser(0, 0, "T"));
			module.Types.Add(attributeType);
			var constructor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, createParamType(module)),
				new TypeSpecUser(new GenericInstSig(new ClassSig(attributeType), module.CorLibTypes.Int32)));
			for (int i = 0; i < attributeCount; i++)
				module.CustomAttributes.Add(new CustomAttribute(constructor, [1, 0, 5, 0, 0, 0, 0, 0]));
			var stream = new System.IO.MemoryStream();
			module.Write(stream);
			return ModuleDefMD.Load(stream.ToArray());
		}

		// Fixed in this commit: every attribute read the constructor again, so a file with 62 KB needed 3.4 GB
		[Fact]
		public void AttributesShareTheirGenericConstructor() {
			using var module = CreateModuleWithGenericAttributes(1000, module => {
				var enumType = new TypeDefUser("Ns", "Enum`1", module.CorLibTypes.GetTypeRef("System", "Enum")) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed };
				enumType.Fields.Add(new FieldDefUser("value__", new FieldSig(module.CorLibTypes.Int32), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName));
				module.Types.Add(enumType);
				return new GenericInstSig(new ValueTypeSig(enumType), [.. Enumerable.Repeat<TypeSig>(new GenericVar(0), 10000)]);
			});

#if NET
			long before = System.GC.GetAllocatedBytesForCurrentThread();
#endif
			var attributes = module.CustomAttributes.ToList();
#if NET
			Assert.InRange(System.GC.GetAllocatedBytesForCurrentThread() - before, 0, 20 * 1024 * 1024);
#endif

			Assert.Equal(1000, attributes.Count);
			Assert.All(attributes, a => {
				Assert.Same(attributes[0].Constructor, a.Constructor);
				Assert.Same(attributes[0].ConstructorArguments[0].Type, a.ConstructorArguments[0].Type);
				Assert.Equal(5, a.ConstructorArguments[0].Value);
			});
			Assert.Equal(ElementType.I4, ((GenericInstSig)attributes[0].ConstructorArguments[0].Type).GenericArguments[9999].ElementType);
		}

		// The shared types aren't used if the user changed the constructor before the next attribute was read
		[Fact]
		public void ChangedGenericConstructorIsUsedByTheNextAttribute() {
			using var module = CreateModuleWithGenericAttributes(3, _ => new GenericVar(0));
			var types = module.CorLibTypes;
			var constructor = (MemberRef)module.CustomAttributes[0].Constructor!;
			Assert.Equal(5, module.CustomAttributes[0].ConstructorArguments[0].Value);

			((GenericInstSig)((TypeSpec)constructor.Class!).TypeSig!).GenericArguments[0] = types.UInt32;
			Assert.Equal(5U, module.CustomAttributes[1].ConstructorArguments[0].Value);
			constructor.MethodSig!.Params[0] = types.Single;
			Assert.IsType<float>(module.CustomAttributes[2].ConstructorArguments[0].Value);
		}
	}
}
