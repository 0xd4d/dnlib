// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.Tests.Reading;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.CustomAttributes {
	/// <summary>
	/// An enum whose underlying type is <c>float</c> or <c>double</c> (or <c>bool</c> or <c>char</c>). C# doesn't
	/// have such enums, but the runtime loads them and creates attributes with their values.
	/// </summary>
	public class FloatingPointEnumTests {
		const string Source = @"
using System;
public enum E { }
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

		public static TheoryData<object> Values() => new TheoryData<object> { 1.5f, -2.25 };

		// Found by mutation testing: nothing read an enum whose underlying type is bool, the first of the primitive
		// types that are allowed. char is the other one that C# doesn't have.
		public static TheoryData<object> ValuesOfTypesThatCSharpDoesNotAllow() {
			var data = Values();
			data.Add(true);
			data.Add('x');
			return data;
		}

		static CorLibTypeSig GetUnderlyingType(ModuleDef module, object value) => value switch {
			bool => module.CorLibTypes.Boolean,
			char => module.CorLibTypes.Char,
			float => module.CorLibTypes.Single,
			_ => module.CorLibTypes.Double,
		};

		// Every class gets an attribute with the value: as an argument, in an array, boxed and as a named argument
		static byte[] CreateImage(object value) {
			using (var module = ModuleDefMD.Load(baseImage)) {
				var enumDef = module.Find("E", isReflectionName: true)!;
				enumDef.Fields.Single(a => !a.IsStatic).FieldSig!.Type = GetUnderlyingType(module, value);
				var enumType = enumDef.ToTypeSig();
				var attributeType = module.Find("A", isReflectionName: true)!;
				var enumValue = new CAArgument(enumType, value);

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
		[MemberData(nameof(ValuesOfTypesThatCSharpDoesNotAllow))]
		public void ValuesAreRead(object value) {
			using (var module = ModuleDefMD.Load(CreateImage(value))) {
				CustomAttribute Read(string typeName) {
					var attribute = module.Find(typeName, isReflectionName: true)!.CustomAttributes.Single();
					Assert.False(attribute.IsRawBlob);
					return attribute;
				}
				void Check(CAArgument argument) {
					Assert.Equal("E", argument.Type.FullName);
					Assert.Equal(value, argument.Value);
				}

				Check(Read("Argument").ConstructorArguments.Single());
				var elements = Assert.IsType<IList<CAArgument>>(Read("ArrayArgument").ConstructorArguments.Single().Value, exactMatch: false);
				Assert.Equal(2, elements.Count);
				Assert.All(elements, Check);
				Check(Read("BoxedArgument").ConstructorArguments.Single());
				Check(Read("NamedArgument").ConstructorArguments.Single());
				Check(Read("NamedArgument").NamedArguments.Single().Argument);
			}
		}

		[Theory]
		[MemberData(nameof(Values))]
		public void TheRuntimeCreatesTheAttributes(object value) {
			using (var loaded = new LoadedAssembly(CreateImage(value))) {
				object Create(string typeName) => loaded.Assembly.GetType(typeName, throwOnError: true)!.GetCustomAttributes(false).Single();
				object? GetValue(object attribute) => attribute.GetType().GetField("Value")!.GetValue(attribute);
				void Check(object? enumValue) {
					Assert.Equal("E", enumValue!.GetType().FullName);
					Assert.Equal(Convert.ToDouble(value, CultureInfo.InvariantCulture), Convert.ToDouble(enumValue, CultureInfo.InvariantCulture));
				}

				Check(GetValue(Create("Argument")));
				var elements = Assert.IsType<Array>(GetValue(Create("ArrayArgument")), exactMatch: false);
				Assert.Equal(2, elements.Length);
				foreach (var element in elements)
					Check(element);
				Check(GetValue(Create("BoxedArgument")));
				var named = Create("NamedArgument");
				Check(named.GetType().GetProperty("Named")!.GetValue(named, null));
			}
		}
	}
}
