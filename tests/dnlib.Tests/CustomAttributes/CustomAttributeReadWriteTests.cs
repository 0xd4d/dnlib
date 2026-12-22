// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.Tests.Reading;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.CustomAttributes {
	/// <summary>
	/// The writer can write every custom attribute that the reader can read: it writes the same bytes and reports
	/// no error. All of these were errors, or were written as another blob without an error.
	/// </summary>
	public class CustomAttributeReadWriteTests {
		const byte SzArray = 0x1D, BoxedObject = 0x51, Enum = 0x55, I4 = 0x08, String = 0x0E;
		// The type name parser creates a ClassSig since it can't know that it's an enum
		const string UnresolvedEnum = "Ns.Enum, Missing, Culture=neutral, PublicKeyToken=null";
		const string UnresolvedGenericEnum = "Ns.Outer`1+Enum[[Ns.Arg, Missing, Culture=neutral, PublicKeyToken=null]], Missing, Culture=neutral, PublicKeyToken=null";

		readonly ModuleDefUser module;
		readonly List<string> errors = new List<string>();

		public CustomAttributeReadWriteTests() => module = CreateModule(canResolveCorLib: false);

		static ModuleDefUser CreateModule(bool canResolveCorLib) {
			var module = new ModuleDefUser("Test.dll", Guid.NewGuid(), new AssemblyRefUser(typeof(object).Assembly.GetName()));
			if (canResolveCorLib) {
				module.Context = ModuleDef.CreateModuleContext();
				var corLib = ModuleDefMD.Load(typeof(object).Assembly.Location, module.Context);
				Assert.True(((AssemblyResolver)module.Context.AssemblyResolver).AddToCache(corLib));
			}
			return module;
		}

		sealed class Helper : ICustomAttributeWriterHelper {
			readonly List<string> errors;
			public Helper(List<string> errors) => this.errors = errors;
			public void Error(string message) => errors.Add(message);
			public bool MustUseAssemblyName(IType? type) => true;
		}

		static byte[] Text(string text) {
			var bytes = Encoding.UTF8.GetBytes(text);
			var length = bytes.Length < 0x80 ? new[] { (byte)bytes.Length } : new[] { (byte)(0x80 | (bytes.Length >> 8)), (byte)bytes.Length };
			return length.Concat(bytes).ToArray();
		}

		// The prolog, the argument and no named arguments
		static byte[] Blob(params byte[][] argument) =>
			new byte[] { 1, 0 }.Concat(argument.SelectMany(a => a)).Concat(new byte[] { 0, 0 }).ToArray();

		static ICustomAttributeType CreateConstructor(ModuleDef module, params TypeSig[] parameters) =>
			new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, parameters), new TypeRefUser(module, "Ns", "SomeAttribute", module));

		CustomAttribute AssertIsWrittenAgain(ModuleDef module, byte[] blob, params TypeSig[] parameters) {
			var attribute = CustomAttributeReader.Read(module, blob, CreateConstructor(module, parameters));
			Assert.False(attribute.IsRawBlob);
			var written = CustomAttributeWriter.Write(new Helper(errors), attribute);
			Assert.Empty(errors);
			Assert.Equal(blob, written);
			return attribute;
		}

		// CLASS System.String and CLASS System.Object instead of STRING and OBJECT. If System.String could be resolved,
		// a type was written before the string without an error.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void StringAndObjectParametersThatAreClasses(bool canResolveCorLib) {
			var module = CreateModule(canResolveCorLib);
			TypeSig Class(string name) {
				var typeRef = module.CorLibTypes.GetTypeRef("System", name);
				Assert.Equal(canResolveCorLib, typeRef.Resolve() is not null);
				return new ClassSig(typeRef);
			}

			var attribute = AssertIsWrittenAgain(module, Blob(Text("abc")), Class("String"));
			Assert.Equal("abc", ((UTF8String)attribute.ConstructorArguments.Single().Value!).String);
			AssertIsWrittenAgain(module, Blob(new byte[] { 0xFF }), Class("String"));
			AssertIsWrittenAgain(module, Blob(new[] { String }, Text("abc")), Class("Object"));
			AssertIsWrittenAgain(module, Blob(new byte[] { BoxedObject, I4, 1, 0, 0, 0 }), Class("Object"));
		}

		[Fact]
		public void TheRuntimeCreatesAnAttributeWithAStringParameterThatIsAClass() {
			Assert.SkipUnless(TestRuntime.IsCoreClr, "Only tested on .NET");
			var baseImage = ClrReaderComparison.CreateBaseImage("public class A : System.Attribute { public string Value; public A(string value) => Value = value; } [A(\"abc\")] public class C { }");
			byte[] image;
			using (var module = ModuleDefMD.Load(baseImage)) {
				var constructor = module.Find("A", isReflectionName: true)!.FindConstructors().Single();
				var attribute = module.Find("C", isReflectionName: true)!.CustomAttributes.Single(a => a.Constructor == constructor);
				Assert.Equal("abc", ((UTF8String)attribute.ConstructorArguments.Single().Value!).String);
				constructor.MethodSig!.Params[0] = new ClassSig(module.CorLibTypes.String.TypeDefOrRef);
				var stream = new System.IO.MemoryStream();
				module.Write(stream);
				image = stream.ToArray();
			}
			using (var loaded = new LoadedAssembly(image)) {
				var attribute = loaded.Assembly.GetType("C", throwOnError: true)!.GetCustomAttributes(false).Single(a => a.GetType().Name == "A");
				Assert.Equal("abc", attribute.GetType().GetField("Value")!.GetValue(attribute));
			}
		}

		// Parameters whose arguments are read like a System.Object argument
		IEnumerable<TypeSig> BoxedParameterTypes() {
			var someClass = new TypeDefUser("Ns", "SomeClass", module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(someClass);
			var genericClass = new TypeDefUser("Ns", "GenericClass`1", module.CorLibTypes.Object.TypeDefOrRef);
			genericClass.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			module.Types.Add(genericClass);
			yield return module.CorLibTypes.Object;
			yield return new ClassSig(someClass);
			yield return new GenericInstSig(new ClassSig(genericClass), module.CorLibTypes.Int32);
			yield return new PtrSig(module.CorLibTypes.Int32);
			yield return new ByRefSig(module.CorLibTypes.Int32);
			yield return new CanonZapSig(module);
		}

		[Theory]
		[InlineData(UnresolvedEnum)]
		[InlineData(UnresolvedGenericEnum)]
		public void BoxedValueOfAnEnumThatCannotBeResolved(string enumName) {
			foreach (var type in BoxedParameterTypes())
				AssertIsWrittenAgain(module, Blob(new[] { Enum }, Text(enumName), new byte[] { 1, 0, 0, 0 }), type);
		}

		// The name of an enum that is the name of another type: it can't be an enum, and the writer can't write it or would
		// write other bytes. The attribute is a raw blob.
		[Theory]
		[InlineData("Ns.Enum*")]
		[InlineData("Ns.Enum&")]
		[InlineData("Ns.Enum[]")]
		[InlineData("Ns.Enum[,]")]
		[InlineData("Ns.Enum[][]")]
		[InlineData("System.Type")]
		[InlineData("System.String")]
		[InlineData("System.Object")]
		[InlineData("System.Void")]
		[InlineData("System.IntPtr")]
		[InlineData("System.TypedReference")]
		public void ATypeThatCannotBeAnEnumIsARawBlob(string typeName) {
			foreach (var canResolveCorLib in new[] { false, true }) {
				var module = CreateModule(canResolveCorLib);
				// A null array, string or type
				foreach (var value in new[] { new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, new byte[] { 0xFF }, new byte[] { I4, 1, 0, 0, 0 } }) {
					var type = new[] { Enum }.Concat(Text(typeName + ", " + module.CorLibTypes.AssemblyRef.FullName)).ToArray();
					// A named argument, an array of them that is null, and a boxed argument
					var named = new byte[] { 1, 0, 1, 0, 0x53 }.Concat(type).Concat(Text("F")).Concat(value).ToArray();
					var namedArray = new byte[] { 1, 0, 1, 0, 0x53, SzArray }.Concat(type).Concat(Text("F")).Concat(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }).ToArray();
					Check(named);
					Check(namedArray);
					Check(Blob(type, value), module.CorLibTypes.Object);
				}

				void Check(byte[] blob, params TypeSig[] parameters) {
					var attribute = CustomAttributeReader.Read(module, blob, CreateConstructor(module, parameters));
					Assert.True(attribute.IsRawBlob);
					Assert.Equal(blob, CustomAttributeWriter.Write(new Helper(errors), attribute));
					Assert.Empty(errors);
				}
			}
		}

		// The CLR reads a value of an enum type that is really a primitive type (reflection doesn't). It's written with the
		// primitive type's own code.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void APrimitiveTypeCanBeTheTypeOfAnEnumValue(bool canResolveCorLib) {
			var module = CreateModule(canResolveCorLib);
			var type = new[] { Enum }.Concat(Text("System.Byte, " + module.CorLibTypes.AssemblyRef.FullName)).ToArray();

			var attribute = CustomAttributeReader.Read(module, Blob(type, new byte[] { 7 }), CreateConstructor(module, module.CorLibTypes.Object));

			Assert.False(attribute.IsRawBlob);
			var value = attribute.ConstructorArguments.Single();
			Assert.Equal((byte)7, value.Value);
			Assert.Equal(ElementType.U1, value.Type.ElementType);
			Assert.Equal(new byte[] { 1, 0, 2 + 3, 7, 0, 0 }, CustomAttributeWriter.Write(new Helper(errors), attribute));
			Assert.Empty(errors);
		}

		// An argument that is created by the user can also have the type CLASS System.String or CLASS System.Object
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void TypeOfAValueThatIsAClass(bool canResolveCorLib) {
			var module = CreateModule(canResolveCorLib);
			var types = module.CorLibTypes;
			var someClass = new TypeDefUser("Ns", "SomeClass", types.Object.TypeDefOrRef);
			module.Types.Add(someClass);
			var stringClass = new ClassSig(types.GetTypeRef("System", "String"));
			var objectClass = new ClassSig(types.GetTypeRef("System", "Object"));
			var parameters = new TypeSig[] { types.String, stringClass, types.Object, objectClass, new ClassSig(someClass) };

			foreach (var parameter in parameters) {
				bool isString = parameter == types.String || parameter == stringClass;
				Check(parameter, new CAArgument(stringClass, "abc"), isString ? Text("abc") : new[] { String }.Concat(Text("abc")).ToArray());
				if (!isString)
					Check(parameter, new CAArgument(objectClass, new CAArgument(types.Int32, 1)), new byte[] { BoxedObject, I4, 1, 0, 0, 0 });
			}

			void Check(TypeSig parameter, CAArgument argument, byte[] expected) {
				var attribute = new CustomAttribute(CreateConstructor(module, parameter), new[] { argument });
				var written = CustomAttributeWriter.Write(new Helper(errors), attribute);
				Assert.Empty(errors);
				Assert.Equal(Blob(expected), written);
			}
		}

		// The error was reported twice
		[Fact]
		public void AStringArgumentOfAnotherTypeIsOneError() {
			var attribute = new CustomAttribute(CreateConstructor(module, module.CorLibTypes.String), new[] { new CAArgument(module.CorLibTypes.Int32, 1) });
			CustomAttributeWriter.Write(new Helper(errors), attribute);
			Assert.Single(errors);
		}

		// The type System.Object was written twice if the parameter's type wasn't System.Object
		[Fact]
		public void BoxedValueInABoxedValue() {
			foreach (var type in BoxedParameterTypes())
				AssertIsWrittenAgain(module, Blob(new byte[] { BoxedObject, BoxedObject, I4, 1, 0, 0, 0 }), type);
		}

		// The same interface as a reference to another assembly that can be resolved: only the 4 bytes of the enum value
		// were written without an error
		[Fact]
		public void BoxedValueOfAnEnumThatCannotBeResolvedAndAnInterfaceOfAnotherAssembly() {
			var module = CreateModule(canResolveCorLib: true);

			AssertIsWrittenAgain(module, Blob(new[] { Enum }, Text(UnresolvedEnum), new byte[] { 1, 0, 0, 0 }), new ClassSig(module.CorLibTypes.GetTypeRef("System", "IComparable")));
		}

		// object[] { object[] { ... } }: the writer counted each array twice, so it failed on arrays the reader can read
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void EveryNestedArrayThatCanBeReadCanBeWritten(bool isNamedArgument) {
			int depth = 1;
			for (; ; depth++) {
				Assert.InRange(depth, 1, 200);
				var value = Enumerable.Repeat(new byte[] { SzArray, BoxedObject, 1, 0, 0, 0 }, depth).SelectMany(a => a).Concat(new byte[] { I4, 7, 0, 0, 0 }).ToArray();
				// One named argument: FIELD, its type, its name, its value
				var blob = isNamedArgument ?
					new byte[] { 1, 0, 1, 0, 0x53, BoxedObject }.Concat(Text("F")).Concat(value).ToArray() :
					Blob(value);
				var parameters = isNamedArgument ? Array.Empty<TypeSig>() : new TypeSig[] { module.CorLibTypes.Object };
				if (CustomAttributeReader.Read(module, blob, CreateConstructor(module, parameters)).IsRawBlob)
					break;
				AssertIsWrittenAgain(module, blob, parameters);
			}
			Assert.InRange(depth, 30, 200);
		}
	}
}
