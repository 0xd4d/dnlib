// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using dnlib.IO;
using Xunit;

namespace dnlib.Tests.CustomAttributes {
	/// <summary>
	/// <see cref="CustomAttributeReader"/> reads the blob of a custom attribute with the types of its constructor's
	/// parameters. A blob that can't be read (a type that can't be an argument, too much nesting, an enum whose
	/// underlying type isn't an integer) is kept as raw bytes, so it can be written again as it is.
	/// </summary>
	public class CustomAttributeBlobReaderTests {
		readonly ModuleDefUser module = new("Test.dll");

		ICorLibTypes Types => module.CorLibTypes;

		MemberRefUser Ctor(params TypeSig?[] parameters) =>
			new(module, ".ctor", new MethodSig(CallingConvention.HasThis, 0, Types.Void, parameters), new TypeRefUser(module, "Ns", "SomeAttribute", module));

		// The prolog (1, 0), the fixed arguments, and the number of named arguments
		static byte[] Blob(params byte[] arguments) => [1, 0, .. arguments];
		static byte[] SerString(string value) => [(byte)value.Length, .. System.Text.Encoding.UTF8.GetBytes(value)];

		CustomAttribute Read(byte[] blob, ICustomAttributeType ctor) => CustomAttributeReader.Read(module, blob, ctor);

		sealed class WriterHelper : dnlib.DotNet.Writer.ICustomAttributeWriterHelper {
			public List<string> Errors { get; } = [];
			public void Error(string message) => Errors.Add(message);
			public bool MustUseAssemblyName(IType? type) => false;
		}

		// System.String and System.Object of the core library as a class (not as the element types STRING and
		// OBJECT) are read like those element types
		[Fact]
		public void StringAndObjectAsAClassAreReadLikeTheirElementTypes() {
			var stringClass = new ClassSig(Types.GetTypeRef("System", "String"));
			var objectClass = new ClassSig(Types.GetTypeRef("System", "Object"));
			// "hi", then a boxed int (0x08) 5
			var blob = Blob([.. SerString("hi"), 0x08, 5, 0, 0, 0, 0, 0]);

			var ca = Read(blob, Ctor(stringClass, objectClass));

			Assert.False(ca.IsRawBlob);
			Assert.Equal("hi", ((UTF8String)ca.ConstructorArguments[0].Value!).String);
			// The argument has the type of the boxed value
			Assert.Equal(5, ca.ConstructorArguments[1].Value);
			Assert.Equal(ElementType.I4, ca.ConstructorArguments[1].Type.ElementType);
		}

		// Found by mutation testing: only System.String, System.Type and System.Object of the core library are read like
		// that. A class of the module with such a name is like any other class: it's read like a System.Object
		// argument. A core library type with that name in another namespace that can't be found is read as an enum.
		[Theory]
		[InlineData("String")]
		[InlineData("Type")]
		[InlineData("Object")]
		public void OnlyTheCoreLibraryTypesInTheSystemNamespaceAreSpecial(string name) {
			var ownClass = new TypeDefUser("System", name, Types.Object.TypeDefOrRef);
			module.Types.Add(ownClass);
			var otherNamespace = new ClassSig(Types.GetTypeRef("System.Other", name));
			// A boxed int (0x08) 5, then the int 7
			var blob = Blob(0x08, 5, 0, 0, 0, 7, 0, 0, 0, 0, 0);

			var ca = Read(blob, Ctor(new ClassSig(ownClass), otherNamespace));

			Assert.False(ca.IsRawBlob);
			Assert.Equal(5, ca.ConstructorArguments[0].Value);
			Assert.Equal(ElementType.I4, ca.ConstructorArguments[0].Type.ElementType);
			Assert.Equal(7, ca.ConstructorArguments[1].Value);
			Assert.Equal("System.Other." + name, ca.ConstructorArguments[1].Type.FullName);
		}

		// A named argument of an enum type has the type name after ENUM (0x55)
		[Fact]
		public void ANamedEnumArgumentHasItsTypeName() {
			// 1 named argument: a field (0x53) of type enum (0x55) 'Ns.Color' named 'Color' with value 2 (an int: the
			// enum can't be resolved, its value has the size of an int)
			var blob = Blob([1, 0, 0x53, 0x55, .. SerString("Ns.Color"), .. SerString("Color"), 2, 0, 0, 0]);

			var ca = Read(blob, Ctor());

			var named = Assert.Single(ca.NamedArguments);
			Assert.True(named.IsField);
			Assert.Equal("Color", named.Name);
			Assert.Equal("Ns.Color", named.Type.FullName);
			Assert.Equal(2, named.Argument.Value);
		}

		// The overloads with a byte array, a DataReader and a generic parameter context read the same
		[Fact]
		public void EveryOverloadReadsTheSameAttribute() {
			var blob = Blob([7, 0, 0, 0, 0, 0]);
			var ctor = Ctor(Types.Int32);

			var attributes = new[] {
				CustomAttributeReader.Read(module, blob, ctor),
				CustomAttributeReader.Read(module, blob, ctor, new GenericParamContext()),
				CustomAttributeReader.Read(module, ByteArrayDataReaderFactory.CreateReader(blob), ctor),
				CustomAttributeReader.Read(module, ByteArrayDataReaderFactory.CreateReader(blob), ctor, new GenericParamContext()),
			};

			Assert.All(attributes, a => Assert.Equal(7, a.ConstructorArguments[0].Value));
		}

		// Blobs that can't be read with the constructor's parameter types: the attribute keeps the bytes
		[Fact]
		public void ABlobThatCanNotBeReadIsKeptAsItIs() {
			var blob = Blob([1, 2, 3, 4, 0, 0]);
			var valueTypeEnum = new ValueTypeSig(new TypeRefUser(module, "Ns", "Unknown", module));
			var genericValueType = new GenericInstSig(new ValueTypeSig(new TypeDefUser("Ns", "Struct`1", Types.GetTypeRef("System", "ValueType"))), Types.Int32);

			foreach (var ctor in new[] {
				// A parameter without a type
				Ctor((TypeSig?)null),
				// A type that can't be an argument
				Ctor(new PtrSig(Types.Int32)),
				Ctor(new FnPtrSig(MethodSig.CreateStatic(Types.Void))),
				// A generic instance of a value type that isn't an enum
				Ctor(genericValueType),
			}) {
				var ca = Read(blob, ctor);
				Assert.True(ca.IsRawBlob);
				Assert.Equal(blob, ca.RawData);
				Assert.Same(ctor, ca.Constructor);
			}

			// Without a constructor, the blob can't be read either
			var withoutConstructor = CustomAttributeReader.Read(module, blob, null);
			Assert.True(withoutConstructor.IsRawBlob);
			// An enum that can't be resolved is read as an int
			Assert.Equal(0x04030201, Read(blob, Ctor(valueTypeEnum)).ConstructorArguments[0].Value);
		}

		// An enum whose underlying type isn't an integer (its value__ field is a string)
		[Fact]
		public void AnEnumWhoseUnderlyingTypeIsNotAnIntegerCanNotBeRead() {
			var enumType = new TypeDefUser("Ns", "BadEnum", Types.GetTypeRef("System", "Enum")) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed };
			enumType.Fields.Add(new FieldDefUser("value__", new FieldSig(Types.String), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName));
			module.Types.Add(enumType);
			var blob = Blob([1, 0, 0, 0, 0, 0]);

			var ca = Read(blob, Ctor(new ValueTypeSig(enumType)));

			Assert.True(ca.IsRawBlob);
		}

		// object[] { object[] { ... { 1 } } }: an object argument is a type and a value. The type is SZARRAY (0x1D)
		// of boxed objects (0x51), the value is the number of elements and the elements.
		static byte[] NestedArrays(int depth) {
			var arguments = new System.Collections.Generic.List<byte>();
			for (int i = 0; i < depth; i++)
				arguments.AddRange(new byte[] { 0x1D, 0x51, 1, 0, 0, 0 });
			arguments.AddRange(new byte[] { 0x08, 1, 0, 0, 0 });
			return Blob([.. arguments, 0, 0]);
		}

		// Nested arrays are read, but not when they're nested too deeply
		[Theory, InlineData(3, false), InlineData(200, true)]
		public void ArgumentsNestedTooDeeplyCanNotBeRead(int depth, bool isRaw) {
			var ca = Read(NestedArrays(depth), Ctor(Types.Object));

			Assert.Equal(isRaw, ca.IsRawBlob);
		}

		// A boxed enum in an object argument: ENUM (0x55), the enum's type name, the value (an int: the enum can't
		// be resolved)
		[Fact]
		public void ABoxedEnumHasItsTypeName() {
			var blob = Blob([0x55, .. SerString("Ns.Color"), 3, 0, 0, 0, 0, 0]);

			var ca = Read(blob, Ctor(Types.Object));

			Assert.False(ca.IsRawBlob);
			var argument = ca.ConstructorArguments[0];
			Assert.Equal("Ns.Color", argument.Type.FullName);
			Assert.Equal(3, argument.Value);
		}

		// A blob that ends inside an argument, an array without an element type and a string whose length is
		// truncated can't be read: the bytes are kept. A value type that's a TypeSpec is an enum that can't be
		// found: its value is read as an int.
		[Fact]
		public void TruncatedOrInvalidArgumentsAreKeptAsTheBlob() {
			var cases = new (byte[] Blob, MemberRefUser Ctor)[] {
				// An int with only two bytes
				(Blob(7, 0), Ctor(Types.Int32)),
				// One element of no type
				(Blob(1, 0, 0, 0, 0, 0), Ctor(new SZArraySig(null))),
				// 0x80 is the first byte of a two-byte compressed length
				(Blob(0x80), Ctor(Types.String)),
			};

			foreach (var (blob, ctor) in cases) {
				var ca = Read(blob, ctor);
				Assert.True(ca.IsRawBlob, ctor.FullName);
				Assert.Equal(blob, ca.RawData);
			}
			Assert.Equal(1, Read(Blob(1, 0, 0, 0, 0, 0), Ctor(new ValueTypeSig(new TypeSpecUser(Types.Int32)))).ConstructorArguments[0].Value);
		}

		// The CLR and reflection don't read a blob with fewer named arguments than its count says: it's kept as it is
		[Fact]
		public void FewerNamedArgumentsThanTheCountSaysCanNotBeRead() {
			// Two named arguments, but only one: a field (0x53) of type int (0x08) named 'F' with value 7
			var blob = Blob([2, 0, 0x53, 0x08, .. SerString("F"), 7, 0, 0, 0]);

			var ca = Read(blob, Ctor());

			Assert.True(ca.IsRawBlob);
			Assert.Equal(blob, ca.RawData);
			// The same named argument with the right count
			blob[2] = 1;
			Assert.Equal(7, Assert.Single(Read(blob, Ctor()).NamedArguments).Argument.Value);
		}

		// Reflection reads the number of named arguments as an Int16: if it's negative, there are no named arguments
		[Theory]
		[InlineData(0x8000)]
		[InlineData(0xFFFF)]
		public void NegativeNumberOfNamedArgumentsIsNoNamedArguments(int count) {
			var blob = Blob([5, 0, 0, 0, (byte)count, (byte)(count >> 8), 0x53, 0x08, .. SerString("F"), 7, 0, 0, 0]);

			var ca = Read(blob, Ctor(Types.Int32));

			Assert.False(ca.IsRawBlob);
			Assert.Equal(5, ca.ConstructorArguments[0].Value);
			Assert.Empty(ca.NamedArguments);
		}

		// A boxed value whose type is System.Object (0x51): the CLR reads the next boxed value (older CLRs create an empty
		// System.Object, reflection throws). dnlib keeps the extra box so the same bytes are written again. That's also
		// true for an element of an object[] and a named argument.
		[Fact]
		public void ABoxedValueThatIsBoxedAgainIsWrittenAgain() {
			var cases = new[] {
				(Blob(0x51, 0x08, 5, 0, 0, 0, 0, 0), Ctor(Types.Object), 1),
				(Blob(0x51, 0x51, 0x08, 5, 0, 0, 0, 0, 0), Ctor(Types.Object), 2),
				// object[] with 1 element
				(Blob(1, 0, 0, 0, 0x51, 0x08, 5, 0, 0, 0, 0, 0), Ctor(new SZArraySig(Types.Object)), 1),
				// A named argument: a field of type object (0x51) named 'F'
				(Blob([1, 0, 0x53, 0x51, .. SerString("F"), 0x51, 0x08, 5, 0, 0, 0]), Ctor(), 1),
			};

			foreach (var (blob, ctor, boxes) in cases) {
				var ca = Read(blob, ctor);
				Assert.False(ca.IsRawBlob, BitConverter.ToString(blob));
				var value = ca.ConstructorArguments.Count != 0 ? ca.ConstructorArguments[0] : ca.NamedArguments[0].Argument;
				if (value.Value is IList<CAArgument> elements)
					value = Assert.Single(elements);
				for (int i = 0; i < boxes; i++) {
					Assert.Equal(ElementType.Object, value.Type.ElementType);
					value = Assert.IsType<CAArgument>(value.Value);
				}
				Assert.Equal(ElementType.I4, value.Type.ElementType);
				Assert.Equal(5, value.Value);
				var helper = new WriterHelper();
				Assert.Equal(blob, dnlib.DotNet.Writer.CustomAttributeWriter.Write(helper, ca));
				Assert.Empty(helper.Errors);
			}
		}

		// The type after ENUM (0x55) must be an enum: the CLR and reflection don't read a class or a struct that isn't an
		// enum (the CLR even crashes for a struct). An enum that can't be resolved is read with a guessed underlying type.
		[Fact]
		public void AnEnumTypeThatIsNotAnEnumCanNotBeRead() {
			// The types are found by resolving their names
			new AssemblyDefUser("Test").Modules.Add(module);
			var resolver = new AssemblyResolver();
			module.Context = new ModuleContext(resolver, new Resolver(resolver));
			resolver.AddToCache(module);
			var myClass = new TypeDefUser("Ns", "MyClass", Types.Object.TypeDefOrRef);
			var myStruct = new TypeDefUser("Ns", "MyStruct", new TypeRefUser(module, "System", "ValueType", Types.AssemblyRef)) { Attributes = TypeAttributes.Sealed };
			var myEnum = new TypeDefUser("Ns", "MyEnum", new TypeRefUser(module, "System", "Enum", Types.AssemblyRef)) { Attributes = TypeAttributes.Sealed };
			myEnum.Fields.Add(new FieldDefUser("value__", new FieldSig(Types.Int32), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName));
			module.Types.Add(myClass);
			module.Types.Add(myStruct);
			module.Types.Add(myEnum);

			foreach (var name in new[] { "Ns.MyClass", "Ns.MyStruct" }) {
				// A boxed enum value (0x55), and the same value boxed again (0x08) like dnlib read it for a class
				foreach (var value in new byte[][] { [5, 0, 0, 0], [0x08, 5, 0, 0, 0] }) {
					var boxed = Blob([0x55, .. SerString(name), .. value, 0, 0]);
					Assert.True(Read(boxed, Ctor(Types.Object)).IsRawBlob, name);
					// A named argument: a field of type enum named 'F'
					var named = Blob([1, 0, 0x53, 0x55, .. SerString(name), .. SerString("F"), .. value]);
					Assert.True(Read(named, Ctor()).IsRawBlob, name);
				}
			}

			var ca = Read(Blob([0x55, .. SerString("Ns.MyEnum"), 5, 0, 0, 0, 0, 0]), Ctor(Types.Object));
			Assert.False(ca.IsRawBlob);
			Assert.Same(myEnum, ca.ConstructorArguments[0].Type.ToTypeDefOrRef().ResolveTypeDef());
			Assert.Equal(5, ca.ConstructorArguments[0].Value);
		}

		// Fixed in this commit: the raw blob was all data of the reader, also the data before the blob
		[Fact]
		public void RawBlobStartsAtThePositionOfTheReader() {
			// The length of the array is too big
			var blob = Blob(0xFF, 0xFF, 0xFF, 0x7F, 1, 2);
			var ctor = Ctor(new SZArraySig(Types.Int32));
			var reader = ByteArrayDataReaderFactory.CreateReader([9, 8, 7, .. blob]);
			reader.Position = 3;

			foreach (var ca in new[] {
				CustomAttributeReader.Read(module, reader, ctor),
				CustomAttributeReader.Read(module, reader, ctor, new GenericParamContext()),
				CustomAttributeReader.Read(module, reader, null),
			}) {
				Assert.True(ca.IsRawBlob);
				Assert.Equal(blob, ca.RawData);
			}
		}

		TypeDefUser AddEnum(string name, TypeSig underlyingType) {
			var type = new TypeDefUser("Ns", name, Types.GetTypeRef("System", "Enum")) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed };
			type.Fields.Add(new FieldDefUser("value__", new FieldSig(underlyingType), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName));
			module.Types.Add(type);
			return type;
		}

		// Reads the arguments, writes the attribute and checks that it's the same blob
		CustomAttribute ReadAndWrite(byte[] blob, ICustomAttributeType ctor) {
			var ca = Read(blob, ctor);
			Assert.False(ca.IsRawBlob);
			var helper = new WriterHelper();
			Assert.Equal(blob, dnlib.DotNet.Writer.CustomAttributeWriter.Write(helper, ca));
			Assert.Empty(helper.Errors);
			return ca;
		}

		// If the metadata version is 1.x, the CLR doesn't check that a CLASS is a class and that a VALUETYPE is a value type.
		// Fixed in this commit: an enum that is a CLASS was read as an Int32 (a raw blob if it has another size), and
		// writing it was an error
		[Fact]
		public void EnumAsAClassIsReadWithItsUnderlyingType() {
			var byteEnum = new ClassSig(AddEnum("ByteEnum", Types.Byte));
			var int32Enum = new ClassSig(AddEnum("Int32Enum", Types.Int32));

			var ca = ReadAndWrite(Blob([7, 5, 0, 0, 0, 2, 0, 0, 0, 1, 2, 0, 0]), Ctor(byteEnum, int32Enum, new SZArraySig(byteEnum)));

			Assert.Equal((byte)7, ca.ConstructorArguments[0].Value);
			Assert.Equal("Ns.ByteEnum", ca.ConstructorArguments[0].Type.FullName);
			Assert.Equal(5, ca.ConstructorArguments[1].Value);
			Assert.Equal([(byte)1, (byte)2], ((IList<CAArgument>)ca.ConstructorArguments[2].Value!).Select(a => a.Value).ToArray());
		}

		// The enum of a file got another underlying type before the attribute was read: the value is converted to it, like the
		// value of an enum that's a VALUETYPE
		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void EnumOfAFileThatIsAClassCanGetAnotherUnderlyingType(bool isClass) {
			new AssemblyDefUser("Test", new Version(1, 0, 0, 0)).Modules.Add(module);
			var byteEnum = AddEnum("ByteEnum", Types.Byte);
			var ctor = Ctor(isClass ? new ClassSig(byteEnum) : new ValueTypeSig(byteEnum));
			byteEnum.CustomAttributes.Add(new CustomAttribute(ctor, Blob([7, 0, 0])));
			var stream = new System.IO.MemoryStream();
			module.Write(stream);
			using var read = ModuleDefMD.Load(stream.ToArray());
			var readEnum = read.Find("Ns.ByteEnum", isReflectionName: true)!;

			readEnum.Fields[0].FieldSig!.Type = read.CorLibTypes.Int64;

			Assert.Equal(7L, Assert.Single(readEnum.CustomAttributes[0].ConstructorArguments).Value);
		}

		// Fixed in this commit: they were read as an Int32 enum, so "abc" could be a number
		[Fact]
		public void ClassAsAValueTypeIsReadLikeTheClass() {
			var stringType = new ValueTypeSig(Types.GetTypeRef("System", "String"));
			var objectType = new ValueTypeSig(Types.GetTypeRef("System", "Object"));
			var systemType = new ValueTypeSig(Types.GetTypeRef("System", "Type"));
			AddEnum("ByteEnum", Types.Byte);
			var ownClass = new TypeDefUser("Ns", "Class", Types.Object.TypeDefOrRef);
			module.Types.Add(ownClass);

			var ca = ReadAndWrite(Blob([.. SerString("abc"), 0, 0]), Ctor(stringType));
			Assert.Equal("abc", ((UTF8String)ca.ConstructorArguments[0].Value!).String);
			// A boxed int (0x08) 5
			ca = ReadAndWrite(Blob([8, 5, 0, 0, 0, 0, 0]), Ctor(objectType));
			Assert.Equal(5, ca.ConstructorArguments[0].Value);
			Assert.Equal(ElementType.I4, ca.ConstructorArguments[0].Type.ElementType);
			ca = ReadAndWrite(Blob([8, 5, 0, 0, 0, 0, 0]), Ctor(new ValueTypeSig(ownClass)));
			Assert.Equal(5, ca.ConstructorArguments[0].Value);
			ca = ReadAndWrite(Blob([.. SerString("Ns.ByteEnum"), 0, 0]), Ctor(systemType));
			Assert.Equal("Ns.ByteEnum", Assert.IsType<TypeSig>(ca.ConstructorArguments[0].Value, exactMatch: false).FullName);
			// A boxed false (02 00) and no named arguments, but there are 2 more bytes: it's the value 2 of an Int32 enum, and
			// the type is a class in the version of the assembly that was found
			ca = Read(Blob([2, 0, 0, 0, 0, 0]), Ctor(new ValueTypeSig(ownClass)));
			Assert.True(ca.IsRawBlob);
			ca = ReadAndWrite(Blob([1, 0, 0, 0, .. SerString("abc"), 0, 0]), Ctor(new SZArraySig(stringType)));
			Assert.Equal("abc", ((UTF8String)((IList<CAArgument>)ca.ConstructorArguments[0].Value!)[0].Value!).String);
		}

		// A type whose base type is <baseName> of another assembly, and the two ways to use it as a parameter: the type itself
		// (isTypeRef is false) or a reference to it from another module
		ClassOrValueTypeSig TypeWithBaseType(string baseName, IResolutionScope baseScope, bool isClass, bool isTypeRef) {
			var owner = module;
			if (isTypeRef) {
				owner = new ModuleDefUser("Other.dll") { Context = module.Context };
				new AssemblyDefUser("Other", new Version(1, 0, 0, 0)).Modules.Add(owner);
				((MemoryAssemblyResolver)module.Context.AssemblyResolver!).Assemblies.Add(owner.Assembly!);
			}
			var type = new TypeDefUser("Ns", "Kind", new TypeRefUser(owner, "System", baseName, baseScope)) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed };
			type.Fields.Add(new FieldDefUser("value__", new FieldSig(owner.CorLibTypes.Int16), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName));
			owner.Types.Add(type);
			ITypeDefOrRef parameter = isTypeRef ? new TypeRefUser(module, "Ns", "Kind", new AssemblyRefUser(owner.Assembly!)) : type;
			Assert.Same(type, parameter.ResolveTypeDef());
			return isClass ? new ClassSig(parameter) : new ValueTypeSig(parameter);
		}

		sealed class MemoryAssemblyResolver : IAssemblyResolver {
			public List<AssemblyDef> Assemblies { get; } = [];
			public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) => Assemblies.FirstOrDefault(a => a.Name == assembly?.Name);
		}

		void AddMemoryResolver() {
			new AssemblyDefUser("Test", new Version(1, 0, 0, 0)).Modules.Add(module);
			module.Context = new ModuleContext(new MemoryAssemblyResolver());
		}

		// Fixed in this commit: IsEnum is false if the assembly of the base type System.Enum can't be found. The value 5 of the
		// Int16 enum (05 00) was read like a System.Object argument: a boxed byte (05) with the value 0.
		[Theory]
		[InlineData("Enum", false, false)]
		[InlineData("Enum", false, true)]
		[InlineData("Enum", true, false)]
		[InlineData("Enum", true, true)]
		[InlineData("ValueType", false, false)]
		[InlineData("ValueType", true, true)]
		public void ValueOfATypeThatCouldBeAnEnumIsNotReadLikeABoxedValue(string baseName, bool isClass, bool isTypeRef) {
			AddMemoryResolver();
			var type = TypeWithBaseType(baseName, new AssemblyRefUser("Unknown"), isClass, isTypeRef);
			Assert.False(type.TypeDefOrRef.ResolveTypeDef()!.IsEnum);

			foreach (var (parameter, blob) in new (TypeSig, byte[])[] {
				(type, Blob(5, 0, 0, 0)),
				(new SZArraySig(type), Blob(1, 0, 0, 0, 5, 0, 0, 0)),
				// An enum nested in a generic type
				(new GenericInstSig(type, Types.Int32), Blob(5, 0, 0, 0)),
			}) {
				var ca = Read(blob, Ctor(parameter));
				Assert.True(ca.IsRawBlob);
				Assert.Equal(blob, ca.RawData);
			}

			// A named argument: the property (0x54) P of the enum type (0x55) Ns.Kind
			var name = isTypeRef ? "Ns.Kind, Other" : "Ns.Kind";
			byte[] namedBlob = [1, 0, 1, 0, 0x54, 0x55, .. SerString(name), .. SerString("P"), 5, 0];
			Assert.True(Read(namedBlob, Ctor()).IsRawBlob);
		}

		// The type is known to be a class: its base type is a class called System.Enum of an assembly that isn't the core
		// library, or an unknown type with another name
		[Theory]
		[InlineData("Enum", false, false)]
		[InlineData("Enum", true, false)]
		[InlineData("Enum", false, true)]
		[InlineData("Other", false, false)]
		[InlineData("Other", true, true)]
		public void ClassWhoseBaseTypeIsNotTheCoreLibrarysEnumIsReadLikeAnObject(string baseName, bool isClass, bool isTypeRef) {
			AddMemoryResolver();
			var library = new ModuleDefUser("Library.dll");
			new AssemblyDefUser("Library", new Version(1, 0, 0, 0)).Modules.Add(library);
			library.Types.Add(new TypeDefUser("System", "Enum", library.CorLibTypes.Object.TypeDefOrRef));
			((MemoryAssemblyResolver)module.Context.AssemblyResolver!).Assemblies.Add(library.Assembly!);
			var type = TypeWithBaseType(baseName, new AssemblyRefUser("Library"), isClass, isTypeRef);

			// A boxed int (0x08) 5
			var ca = ReadAndWrite(Blob([8, 5, 0, 0, 0, 0, 0]), Ctor(type));
			Assert.Equal(5, ca.ConstructorArguments[0].Value);
			Assert.Equal(ElementType.I4, ca.ConstructorArguments[0].Type.ElementType);
		}

		// The writer also doesn't write a boxed value if the type could be an enum
		[Fact]
		public void NumberIsNotBoxedIfTheParameterCouldBeAnEnum() {
			AddMemoryResolver();
			var type = TypeWithBaseType("Enum", new AssemblyRefUser("Unknown"), isClass: false, isTypeRef: true);

			foreach (var argumentType in new TypeSig[] { type, Types.Int16 }) {
				var helper = new WriterHelper();
				var ca = new CustomAttribute(Ctor(type), [new CAArgument(argumentType, (short)5)]);
				Assert.Equal(Blob(5, 0, 0, 0), dnlib.DotNet.Writer.CustomAttributeWriter.Write(helper, ca));
				Assert.Empty(helper.Errors);
			}
		}

		// Fixed in this commit: writing the value was an error if the base type of the enum in another module was changed after
		// the value was read and the signature has CLASS
		[Theory]
		[InlineData(true, false)]
		[InlineData(true, true)]
		[InlineData(false, false)]
		[InlineData(false, true)]
		public void ValueIsWrittenIfTheEnumOfAnotherModuleIsChangedAfterItWasRead(bool isClass, bool isUnknownBaseType) {
			AddMemoryResolver();
			var type = TypeWithBaseType("Enum", Types.AssemblyRef, isClass, isTypeRef: true);
			var enumType = type.TypeDefOrRef.ResolveTypeDef()!;
			var blob = Blob(5, 0, 1, 0, 0, 0, 6, 0, 0, 0);
			var ca = Read(blob, Ctor(type, new SZArraySig(type)));
			Assert.Equal((short)5, ca.ConstructorArguments[0].Value);

			enumType.BaseType = isUnknownBaseType ? new TypeRefUser(enumType.Module, "System", "Enum", new AssemblyRefUser("Unknown")) : enumType.Module!.CorLibTypes.Object.TypeDefOrRef;

			var helper = new WriterHelper();
			Assert.Equal(blob, dnlib.DotNet.Writer.CustomAttributeWriter.Write(helper, ca));
			Assert.Empty(helper.Errors);
		}

		// A boxed value of that enum can't be written without its type: it's still an error, and not an unboxed value
		[Fact]
		public void BoxedValueIsAnErrorIfItsEnumIsChangedToAClass() {
			AddMemoryResolver();
			var type = TypeWithBaseType("Enum", Types.AssemblyRef, isClass: true, isTypeRef: true);
			var otherClass = new TypeDefUser("Ns", "Class", Types.Object.TypeDefOrRef);
			module.Types.Add(otherClass);
			type.TypeDefOrRef.ResolveTypeDef()!.BaseType = Types.Object.TypeDefOrRef;

			foreach (var parameter in new[] { Types.GetTypeRef("System", "Object"), new TypeRefUser(module, "Ns", "Class", module) }) {
				var helper = new WriterHelper();
				dnlib.DotNet.Writer.CustomAttributeWriter.Write(helper, new CustomAttribute(Ctor(new ClassSig(parameter)), [new CAArgument(type, (short)5)]));
				Assert.NotEmpty(helper.Errors);
			}
		}

		// The type of the parameter and the value don't match, but it's not an error: the number is written like the value of
		// an enum that couldn't be resolved
		[Fact]
		public void NumberIsWrittenEvenIfTheParameterIsAClassOrAnotherEnum() {
			new AssemblyDefUser("Test", new Version(1, 0, 0, 0)).Modules.Add(module);
			module.Context = ModuleDef.CreateModuleContext();
			var ownClass = new TypeDefUser("Ns", "Class", Types.Object.TypeDefOrRef);
			module.Types.Add(ownClass);
			AddEnum("ByteEnum", Types.Byte);
			var classRef = new ValueTypeSig(new TypeRefUser(module, "Ns", "Class", module));
			var enumRef = new ClassSig(new TypeRefUser(module, "Ns", "ByteEnum", module));
			var stringRef = new ValueTypeSig(Types.GetTypeRef("System", "String"));
			var objectRef = new ValueTypeSig(Types.GetTypeRef("System", "Object"));
			var typeRef = new ValueTypeSig(Types.GetTypeRef("System", "Type"));
			Assert.NotNull(classRef.TypeRef!.Resolve());

			foreach (var (parameter, argument) in new[] {
				(classRef, new CAArgument(classRef, 5)),
				(enumRef, new CAArgument(enumRef, 5)),
				(enumRef, new CAArgument(Types.Byte, 5)),
				(stringRef, new CAArgument(stringRef, 5)),
				(stringRef, new CAArgument(Types.Int32, 5)),
				(typeRef, new CAArgument(typeRef, 5)),
				(objectRef, new CAArgument(objectRef, 5)),
				(objectRef, new CAArgument(Types.Object, 5)),
				(objectRef, new CAArgument(Types.Byte, 5)),
				((TypeSig)classRef, new CAArgument(new SZArraySig(Types.Int32), 5)),
			}) {
				var ca = new CustomAttribute(Ctor(parameter), [argument]);
				var helper = new WriterHelper();
				Assert.Equal(Blob(5, 0, 0, 0, 0, 0), dnlib.DotNet.Writer.CustomAttributeWriter.Write(helper, ca));
				Assert.Empty(helper.Errors);
			}
		}
	}
}
