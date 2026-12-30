// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The constants of a method (<c>const int x = 1;</c>) only exist in the PDB: a name, a type and a value.
	/// In a portable PDB the type and the value are one blob. The tests add constants of every kind of type
	/// to a method, write a portable PDB and read it again.
	/// </summary>
	public class LocalConstantTests {
		sealed class Constant {
			public readonly string Name;
			public readonly TypeSig Type;
			public readonly object? Value;

			public Constant(string name, TypeSig type, object? value) {
				Name = name;
				Type = type;
				Value = value;
			}
		}

		// Adds the constants to the method Sum, writes the module and its PDB, and returns the constants of
		// the method that are read from the written files (name -> constant)
		static Dictionary<string, PdbConstant> WriteAndRead(Func<ModuleDef, IEnumerable<Constant>> createConstants, out ModuleDefMD writtenModule) {
			CompiledAssembly written;
			using (var module = DebugInfoSource.Load()) {
				var constants = DebugInfoSource.GetRootScope(module, "Sum").Constants;
				foreach (var constant in createConstants(module))
					constants.Add(new PdbConstant(constant.Name, constant.Type, constant.Value));
				written = RoundTrip.WriteWithPortablePdb(module, preserveMetadata: true);
			}
			writtenModule = RoundTrip.LoadWithPdb(written.Image, written.Pdb!);
			return DebugInfoSource.GetRootScope(writtenModule, "Sum").Constants.ToDictionary(a => a.Name);
		}

		static TypeSig CoreLibraryType(ModuleDef module, string name, bool isValueType) {
			var type = module.CorLibTypes.GetTypeRef("System", name);
			return isValueType ? new ValueTypeSig(type) : (TypeSig)new ClassSig(type);
		}

		[Fact]
		public void ConstantsOfTypesWithAValue() {
			var constants = WriteAndRead(module => {
				var types = module.CorLibTypes;
				return new[] {
					new Constant("Bool", types.Boolean, true),
					new Constant("Char", types.Char, 'x'),
					new Constant("SByte", types.SByte, (sbyte)-1),
					new Constant("Byte", types.Byte, (byte)200),
					new Constant("Short", types.Int16, (short)-2),
					new Constant("UShort", types.UInt16, (ushort)60000),
					new Constant("Int", types.Int32, -3),
					new Constant("UInt", types.UInt32, 4000000000),
					new Constant("Long", types.Int64, -4L),
					new Constant("ULong", types.UInt64, ulong.MaxValue),
					new Constant("Float", types.Single, 1.5f),
					new Constant("Double", types.Double, -2.25),
					new Constant("Text", types.String, "text"),
					new Constant("EmptyText", types.String, ""),
					new Constant("Decimal", CoreLibraryType(module, "Decimal", isValueType: true), -12.345m),
					new Constant("Date", CoreLibraryType(module, "DateTime", isValueType: true), new DateTime(2001, 2, 3, 4, 5, 6)),
					// A native int constant is written with the type of its value: the blob of a native int has
					// no value (see PortablePdbWriterTests.NativeIntConstantIsWrittenAsItsValuesType)
					new Constant("NativeInt", types.IntPtr, 5),
					new Constant("NativeUInt", types.UIntPtr, 6U),
					// An int with a custom modifier
					new Constant("Modified", new CModOptSig(types.GetTypeRef("System.Runtime.CompilerServices", "IsConst"), types.Int32), 7),
				};
			}, out var writtenModule);

			using (writtenModule) {
				Assert.Equal(true, constants["Bool"].Value);
				Assert.Equal('x', constants["Char"].Value);
				Assert.Equal((sbyte)-1, constants["SByte"].Value);
				Assert.Equal((byte)200, constants["Byte"].Value);
				Assert.Equal((short)-2, constants["Short"].Value);
				Assert.Equal((ushort)60000, constants["UShort"].Value);
				Assert.Equal(-3, constants["Int"].Value);
				Assert.Equal(4000000000, constants["UInt"].Value);
				Assert.Equal(-4L, constants["Long"].Value);
				Assert.Equal(ulong.MaxValue, constants["ULong"].Value);
				Assert.Equal(1.5f, constants["Float"].Value);
				Assert.Equal(-2.25, constants["Double"].Value);
				Assert.Equal("text", constants["Text"].Value);
				Assert.Equal("", constants["EmptyText"].Value);
				Assert.Equal(-12.345m, constants["Decimal"].Value);
				Assert.Equal("System.Decimal", constants["Decimal"].Type!.FullName);
				Assert.Equal(new DateTime(2001, 2, 3, 4, 5, 6), constants["Date"].Value);
				Assert.Equal(5, constants["NativeInt"].Value);
				Assert.Equal(ElementType.I4, constants["NativeInt"].Type!.ElementType);
				Assert.Equal(6U, constants["NativeUInt"].Value);
				Assert.Equal(ElementType.U4, constants["NativeUInt"].Type!.ElementType);
				Assert.Equal(7, constants["Modified"].Value);
				Assert.Equal("System.Int32 modopt(System.Runtime.CompilerServices.IsConst)", constants["Modified"].Type!.FullName);
			}
		}

		// A constant of a reference type can only be null (except a string)
		[Fact]
		public void NullConstantsKeepTheirType() {
			var constants = WriteAndRead(module => {
				var types = module.CorLibTypes;
				var list = new ClassSig(types.GetTypeRef("System.Collections.Generic", "List`1"));
				return new[] {
					new Constant("NullText", types.String, null),
					new Constant("NullObject", types.Object, null),
					new Constant("NullClass", CoreLibraryType(module, "Exception", isValueType: false), null),
					new Constant("NullArray", new SZArraySig(types.Int32), null),
					new Constant("NullMatrix", new ArraySig(types.Int32, 2), null),
					new Constant("NullGeneric", new GenericInstSig(list, types.String), null),
					new Constant("NullPointer", new PtrSig(types.Byte), null),
					new Constant("NullTypeParameter", new GenericVar(0), null),
					new Constant("NullMethodTypeParameter", new GenericMVar(0), null),
				};
			}, out var writtenModule);

			using (writtenModule) {
				Assert.All(constants.Where(a => a.Key.StartsWith("Null", StringComparison.Ordinal)), a => Assert.Null(a.Value.Value));
				Assert.Equal("System.String", constants["NullText"].Type!.FullName);
				Assert.Equal("System.Object", constants["NullObject"].Type!.FullName);
				Assert.Equal("System.Exception", constants["NullClass"].Type!.FullName);
				Assert.Equal("System.Int32[]", constants["NullArray"].Type!.FullName);
				Assert.Equal("System.Int32[,]", constants["NullMatrix"].Type!.FullName);
				Assert.Equal("System.Collections.Generic.List`1<System.String>", constants["NullGeneric"].Type!.FullName);
				Assert.Equal("System.Byte*", constants["NullPointer"].Type!.FullName);
				Assert.Equal(ElementType.Var, constants["NullTypeParameter"].Type!.ElementType);
				Assert.Equal(ElementType.MVar, constants["NullMethodTypeParameter"].Type!.ElementType);
			}
		}

		// The default value of a struct (default(Guid)) has no value in the blob, a reader gets null
		[Fact]
		public void DefaultValueOfAStruct() {
			var constants = WriteAndRead(module => new[] {
				new Constant("DefaultStruct", CoreLibraryType(module, "Guid", isValueType: true), null),
				new Constant("DefaultNullable", new GenericInstSig(new ValueTypeSig(module.CorLibTypes.GetTypeRef("System", "Nullable`1")), module.CorLibTypes.Int32), null),
			}, out var writtenModule);

			using (writtenModule) {
				Assert.Null(constants["DefaultStruct"].Value);
				Assert.Equal("System.Guid", constants["DefaultStruct"].Type!.FullName);
				Assert.Null(constants["DefaultNullable"].Value);
				Assert.Equal("System.Nullable`1<System.Int32>", constants["DefaultNullable"].Type!.FullName);
			}
		}

		// Fixed in this commit: a constant of a primitive type or an enum without a value was an error when it was written,
		// but it can be read. The format allows it (VALUETYPE and the type): it's the default value of the type.
		[Fact]
		public void DefaultValueOfAPrimitiveTypeOrAnEnum() {
			var names = new[] { "Boolean", "Char", "SByte", "Byte", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Single", "Double", "IntPtr", "UIntPtr" };
			var constants = WriteAndRead(module => {
				var isConst = module.CorLibTypes.GetTypeRef("System.Runtime.CompilerServices", "IsConst");
				var missing = new AssemblyRefUser("Missing");
				var genericEnum = new TypeDefUser("Ns", "GenericEnum`1", module.CorLibTypes.GetTypeRef("System", "Enum"));
				genericEnum.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
				genericEnum.Fields.Add(new FieldDefUser("value__", new FieldSig(module.CorLibTypes.Int32), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName));
				module.Types.Add(genericEnum);
				return names.Select(a => new Constant(a, module.CorLibTypes.GetCorLibTypeSig(module.CorLibTypes.GetTypeRef("System", a))!, null)).Concat(new[] {
					new Constant("Modifier", new CModOptSig(isConst, module.CorLibTypes.Int32), null),
					new Constant("Enum", CreateEnum(module, "ByteEnum", module.CorLibTypes.Byte), null),
					new Constant("UnresolvedEnum", new ValueTypeSig(new TypeRefUser(module, "Ns", "Unresolved", missing)), null),
					new Constant("GenericEnum", new GenericInstSig(new ValueTypeSig(genericEnum), module.CorLibTypes.String), null),
				}).ToArray();
			}, out var writtenModule);

			using (writtenModule) {
				void Check(Dictionary<string, PdbConstant> constants) {
					foreach (var name in names) {
						Assert.Equal("System." + name, constants[name].Type!.FullName);
						Assert.IsType<CorLibTypeSig>(constants[name].Type, exactMatch: false);
						Assert.Null(constants[name].Value);
					}
					foreach (var (name, type) in new[] {
						("Modifier", "System.Int32 modopt(System.Runtime.CompilerServices.IsConst)"),
						("Enum", "Ns.ByteEnum"),
						("UnresolvedEnum", "Ns.Unresolved"),
						("GenericEnum", "Ns.GenericEnum`1<System.String>"),
					}) {
						Assert.Equal(type, constants[name].Type!.FullName);
						Assert.Null(constants[name].Value);
					}
				}

				Check(constants);
				// The constants that were read are written again
				var writtenAgain = RoundTrip.WriteWithPortablePdb(writtenModule, preserveMetadata: true);
				using var module = RoundTrip.LoadWithPdb(writtenAgain.Image, writtenAgain.Pdb!);
				Check(DebugInfoSource.GetRootScope(module, "Sum").Constants.ToDictionary(a => a.Name));
			}
		}

		// The format says that a Decimal and a DateTime must have a value
		[Theory]
		[InlineData("Decimal")]
		[InlineData("DateTime")]
		public void DecimalOrDateTimeWithoutAValueIsAnError(string name) {
			var exception = Assert.Throws<ModuleWriterException>(() => WriteAndRead(module => new[] { new Constant("Null", CoreLibraryType(module, name, isValueType: true), null) }, out _));
			Assert.Contains($"Expected a {name} constant", exception.Message, StringComparison.Ordinal);
		}

		public static TheoryData<object?, string> ValuesOfEveryConstantType() => new() {
			{ true, "System.Boolean" },
			{ 'c', "System.Char" },
			{ (sbyte)-1, "System.SByte" },
			{ (byte)1, "System.Byte" },
			{ (short)-2, "System.Int16" },
			{ (ushort)2, "System.UInt16" },
			{ -3, "System.Int32" },
			{ 3U, "System.UInt32" },
			{ -4L, "System.Int64" },
			{ 4UL, "System.UInt64" },
			{ 1.5f, "System.Single" },
			{ 2.5, "System.Double" },
			{ "text", "System.String" },
			{ 12.34m, "System.Decimal" },
			{ new DateTime(2001, 2, 3, 4, 5, 6), "System.DateTime" },
			{ null, "System.Object" },
		};

		// A constant from a Windows PDB can have no type. A portable PDB needs one: the type of the value.
		[Theory]
		[MemberData(nameof(ValuesOfEveryConstantType))]
		public void ConstantWithoutATypeGetsTheTypeOfItsValue(object? value, string expectedType) {
			CompiledAssembly written;
			using (var module = DebugInfoSource.Load()) {
				DebugInfoSource.GetRootScope(module, "Sum").Constants.Add(new PdbConstant("NoType", null, value));
				written = RoundTrip.WriteWithPortablePdb(module, preserveMetadata: true);
			}

			using var writtenModule = RoundTrip.LoadWithPdb(written.Image, written.Pdb!);
			var constant = DebugInfoSource.GetRootScope(writtenModule, "Sum").Constants.Single(a => a.Name == "NoType");
			Assert.Equal(expectedType, constant.Type!.FullName);
			Assert.Equal(value, constant.Value);
		}

		// The type of a constant can have custom modifiers (C# doesn't write them, C++/CLI does for 'const')
		[Fact]
		public void ConstantWhoseTypeHasCustomModifiers() {
			var constants = WriteAndRead(module => {
				var isConst = module.CorLibTypes.GetTypeRef("System.Runtime.CompilerServices", "IsConst");
				var isVolatile = module.CorLibTypes.GetTypeRef("System.Runtime.CompilerServices", "IsVolatile");
				return new[] {
					new Constant("Required", new CModReqdSig(isVolatile, module.CorLibTypes.Int32), 5),
					new Constant("Optional", new CModOptSig(isConst, module.CorLibTypes.String), "text"),
					new Constant("Both", new CModOptSig(isConst, new CModReqdSig(isVolatile, module.CorLibTypes.Int64)), 6L),
				};
			}, out var writtenModule);

			using (writtenModule) {
				Assert.Equal(5, constants["Required"].Value);
				Assert.Equal("System.Int32 modreq(System.Runtime.CompilerServices.IsVolatile)", constants["Required"].Type!.FullName);
				Assert.Equal("text", constants["Optional"].Value);
				Assert.Equal("System.String modopt(System.Runtime.CompilerServices.IsConst)", constants["Optional"].Type!.FullName);
				Assert.Equal(6L, constants["Both"].Value);
				Assert.Equal("System.Int64 modreq(System.Runtime.CompilerServices.IsVolatile) modopt(System.Runtime.CompilerServices.IsConst)", constants["Both"].Type!.FullName);
			}
		}

		// A pinned type is the type of a local, never of a constant
		[Fact]
		public void ConstantWithATypeThatCanNotBeStoredIsAnError() {
			using var module = DebugInfoSource.Load();
			DebugInfoSource.GetRootScope(module, "Sum").Constants.Add(new PdbConstant("Pinned", new PinnedSig(module.CorLibTypes.Int32), 5));

			var exception = Assert.Throws<ModuleWriterException>(() => RoundTrip.WriteWithPortablePdb(module, preserveMetadata: true));

			Assert.Contains("Unsupported element type in LocalConstant sig blob", exception.Message, StringComparison.Ordinal);
		}

		public static TheoryData<string, object, string> ValuesOfTheWrongType() => new() {
			{ "Int32", "text", "Expected an Int32 constant" },
			{ "Boolean", 1, "Expected a Boolean constant" },
			{ "Single", 1.5, "Expected a Single constant" },
			{ "Double", 1.5f, "Expected a Double constant" },
			{ "String", 5, "Expected a String constant" },
			{ "Object", 5, "Expected a null constant" },
			{ "Char", 5, "Expected a Char constant" },
			{ "SByte", 5, "Expected a SByte constant" },
			{ "Byte", 5, "Expected a Byte constant" },
			{ "Int16", 5, "Expected an Int16 constant" },
			{ "UInt16", 5, "Expected a UInt16 constant" },
			{ "UInt32", 5, "Expected a UInt32 constant" },
			{ "Int64", 5, "Expected an Int64 constant" },
			{ "UInt64", 5, "Expected a UInt64 constant" },
		};

		// A value that doesn't have the constant's type is an error. If the logger ignores it, the PDB is
		// still written.
		[Theory]
		[MemberData(nameof(ValuesOfTheWrongType))]
		public void ValueOfAnotherTypeThanTheConstantIsAnError(string typeName, object value, string expectedMessage) {
			using var module = DebugInfoSource.Load();
			var type = module.CorLibTypes.GetCorLibTypeSig(module.CorLibTypes.GetTypeRef("System", typeName));
			DebugInfoSource.GetRootScope(module, "Sum").Constants.Add(new PdbConstant("Wrong", type, value));

			var exception = Assert.Throws<ModuleWriterException>(() => RoundTrip.WriteWithPortablePdb(module, preserveMetadata: true));
			Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);

			var written = RoundTrip.WriteWithPortablePdb(module, preserveMetadata: true, options => options.Logger = DummyLogger.NoThrowInstance);
			using var writtenModule = RoundTrip.LoadWithPdb(written.Image, written.Pdb!);
			Assert.Contains(DebugInfoSource.GetRootScope(writtenModule, "Sum").Constants, a => a.Name == "Wrong");
		}

		// An enum type of the module with the underlying type
		static TypeSig CreateEnum(ModuleDef module, string name, TypeSig underlyingType) {
			var type = new TypeDefUser("Ns", name, module.CorLibTypes.GetTypeRef("System", "Enum")) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed };
			type.Fields.Add(new FieldDefUser("value__", new FieldSig(underlyingType), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName));
			module.Types.Add(type);
			return new ValueTypeSig(type);
		}

		static TypeSig CreateStruct(ModuleDef module, string name) {
			var type = new TypeDefUser("Ns", name, module.CorLibTypes.GetTypeRef("System", "ValueType")) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed };
			module.Types.Add(type);
			return new ValueTypeSig(type);
		}

		// The value of an enum constant is stored as its underlying type, followed by the enum type
		[Fact]
		public void ConstantsOfEnumsWithEveryUnderlyingType() {
			var constants = WriteAndRead(module => {
				var types = module.CorLibTypes;
				return new[] {
					new Constant("BoolEnum", CreateEnum(module, "BoolEnum", types.Boolean), true),
					new Constant("CharEnum", CreateEnum(module, "CharEnum", types.Char), 'c'),
					new Constant("SByteEnum", CreateEnum(module, "SByteEnum", types.SByte), (sbyte)-1),
					new Constant("ByteEnum", CreateEnum(module, "ByteEnum", types.Byte), (byte)1),
					new Constant("ShortEnum", CreateEnum(module, "ShortEnum", types.Int16), (short)-2),
					new Constant("UShortEnum", CreateEnum(module, "UShortEnum", types.UInt16), (ushort)2),
					new Constant("IntEnum", CreateEnum(module, "IntEnum", types.Int32), -3),
					new Constant("UIntEnum", CreateEnum(module, "UIntEnum", types.UInt32), 3U),
					new Constant("LongEnum", CreateEnum(module, "LongEnum", types.Int64), -4L),
					new Constant("ULongEnum", CreateEnum(module, "ULongEnum", types.UInt64), 4UL),
					// An enum of another assembly that can't be resolved: the value says what the underlying type is
					new Constant("UnresolvedEnum", new ValueTypeSig(new TypeRefUser(module, "Ns", "Unresolved", new AssemblyRefUser("Missing"))), (short)9),
				};
			}, out var writtenModule);

			using (writtenModule) {
				Assert.Equal(true, constants["BoolEnum"].Value);
				Assert.Equal('c', constants["CharEnum"].Value);
				Assert.Equal((sbyte)-1, constants["SByteEnum"].Value);
				Assert.Equal((byte)1, constants["ByteEnum"].Value);
				Assert.Equal((short)-2, constants["ShortEnum"].Value);
				Assert.Equal((ushort)2, constants["UShortEnum"].Value);
				Assert.Equal(-3, constants["IntEnum"].Value);
				Assert.Equal(3U, constants["UIntEnum"].Value);
				Assert.Equal(-4L, constants["LongEnum"].Value);
				Assert.Equal(4UL, constants["ULongEnum"].Value);
				Assert.Equal((short)9, constants["UnresolvedEnum"].Value);
				Assert.Equal("Ns.IntEnum", constants["IntEnum"].Type!.FullName);
				Assert.Equal("Ns.Unresolved", constants["UnresolvedEnum"].Type!.FullName);
			}
		}

		// A Windows PDB stores an SByte or Byte enum constant as an Int16, and the reader doesn't convert it if the enum is in
		// another assembly: the writer does. A value that's too big (an invalid PDB) is truncated, it was an
		// OverflowException in a checked build.
		[Theory]
		[InlineData(5)]
		[InlineData(200)]
		[InlineData(0x1234)]
		[InlineData(-1)]
		public void Int16ValueOfASmallEnumIsConverted(int value) {
			var constants = WriteAndRead(module => {
				var types = module.CorLibTypes;
				return new[] {
					new Constant("SByteEnum", CreateEnum(module, "SByteEnum", types.SByte), (short)value),
					new Constant("ByteEnum", CreateEnum(module, "ByteEnum", types.Byte), (short)value),
				};
			}, out var writtenModule);

			using (writtenModule) {
				Assert.Equal(unchecked((sbyte)value), constants["SByteEnum"].Value);
				Assert.Equal(unchecked((byte)value), constants["ByteEnum"].Value);
			}
		}

		// A pointer or a by-ref constant (only possible in IL) has the type it points to, and no value (null)
		[Fact]
		public void PointerAndByRefConstants() {
			var constants = WriteAndRead(module => new[] {
				new Constant("Pointer", new PtrSig(module.CorLibTypes.Int32), null),
				new Constant("ByRef", new ByRefSig(module.CorLibTypes.Int64), null),
			}, out var writtenModule);

			using (writtenModule) {
				Assert.Equal("System.Int32*", constants["Pointer"].Type!.FullName);
				Assert.Equal("System.Int64&", constants["ByRef"].Type!.FullName);
				Assert.Null(constants["Pointer"].Value);
			}
		}

		// The value of a Decimal or DateTime constant must be a decimal or a DateTime, and the value of another
		// struct can only be its bytes
		[Theory]
		[InlineData("Decimal", "Expected a Decimal constant")]
		[InlineData("DateTime", "Expected a DateTime constant")]
		[InlineData("Guid", "Unsupported constant")]
		public void ValueOfAStructThatIsNotItsTypeIsAnError(string typeName, string expectedMessage) {
			using var module = DebugInfoSource.Load();
			DebugInfoSource.GetRootScope(module, "Sum").Constants.Add(new PdbConstant("Wrong", CoreLibraryType(module, typeName, isValueType: true), "text"));

			var exception = Assert.Throws<ModuleWriterException>(() => RoundTrip.WriteWithPortablePdb(module, preserveMetadata: true));
			Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);

			var written = RoundTrip.WriteWithPortablePdb(module, preserveMetadata: true, options => options.Logger = DummyLogger.NoThrowInstance);
			using var writtenModule = RoundTrip.LoadWithPdb(written.Image, written.Pdb!);
			Assert.Contains(DebugInfoSource.GetRootScope(writtenModule, "Sum").Constants, a => a.Name == "Wrong");
		}

		// The value of another struct, or of a class (it's null in C#), can be its bytes. A struct of the module
		// (it's resolved, and it's not an enum) is the same.
		[Fact]
		public void BytesAreTheValueOfAStructOrAClass() {
			var constants = WriteAndRead(module => {
				var moduleStruct = new TypeDefUser("Ns", "ModuleStruct", module.CorLibTypes.GetTypeRef("System", "ValueType")) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed };
				module.Types.Add(moduleStruct);
				return new[] {
					new Constant("Struct", CoreLibraryType(module, "Guid", isValueType: true), new byte[16]),
					new Constant("Class", CoreLibraryType(module, "Version", isValueType: false), new byte[] { 1, 2 }),
					new Constant("ModuleStruct", new ValueTypeSig(moduleStruct), new byte[] { 3, 4, 5 }),
				};
			}, out var writtenModule);

			using (writtenModule) {
				Assert.Equal(new byte[] { 3, 4, 5 }, constants["ModuleStruct"].Value);
				Assert.Equal("Ns.ModuleStruct", constants["ModuleStruct"].Type!.FullName);
				Assert.Equal(new byte[16], constants["Struct"].Value);
				Assert.Equal("System.Guid", constants["Struct"].Type!.FullName);
				Assert.Equal(new byte[] { 1, 2 }, constants["Class"].Value);
			}
		}

		// A native int constant is written as the primitive type of its value, like Roslyn does, so it's read
		// with that type. Without a value it's the default value of IntPtr or UIntPtr.
		[Fact]
		public void NativeIntConstantsHaveTheTypeOfTheirValue() {
			var constants = WriteAndRead(module => {
				var types = module.CorLibTypes;
				return new[] {
					new Constant("Boolean", types.IntPtr, true),
					new Constant("Char", types.IntPtr, 'c'),
					new Constant("SByte", types.IntPtr, (sbyte)-1),
					new Constant("Byte", types.UIntPtr, (byte)1),
					new Constant("UInt16", types.UIntPtr, (ushort)2),
					new Constant("Int64", types.IntPtr, -4L),
					new Constant("UInt64", types.UIntPtr, 4UL),
					new Constant("NoValue", types.IntPtr, null),
					new Constant("UNoValue", types.UIntPtr, null),
				};
			}, out var writtenModule);

			using (writtenModule) {
				Assert.Equal(true, constants["Boolean"].Value);
				Assert.Equal("System.Boolean", constants["Boolean"].Type!.FullName);
				Assert.Equal('c', constants["Char"].Value);
				Assert.Equal((sbyte)-1, constants["SByte"].Value);
				Assert.Equal((byte)1, constants["Byte"].Value);
				Assert.Equal((ushort)2, constants["UInt16"].Value);
				Assert.Equal(-4L, constants["Int64"].Value);
				Assert.Equal("System.Int64", constants["Int64"].Type!.FullName);
				Assert.Equal(4UL, constants["UInt64"].Value);
				Assert.Null(constants["NoValue"].Value);
				Assert.Equal("System.IntPtr", constants["NoValue"].Type!.FullName);
				Assert.Equal("System.UIntPtr", constants["UNoValue"].Type!.FullName);
			}
		}

		// A TypedReference constant (only possible in IL) has no value
		[Fact]
		public void TypedReferenceConstant() {
			var constants = WriteAndRead(module => new[] {
				new Constant("TypedRef", module.CorLibTypes.TypedReference, null),
			}, out var writtenModule);

			using (writtenModule) {
				Assert.Equal(ElementType.TypedByRef, constants["TypedRef"].Type!.ElementType);
				Assert.Null(constants["TypedRef"].Value);
			}
		}

		// The CLR allows enums with a floating point type, but the enum constants of a portable PDB can't have such a value
		[Theory]
		[InlineData(1.5f, false)]
		[InlineData(1.5f, true)]
		[InlineData(-2.5, false)]
		[InlineData(-2.5, true)]
		public void AFloatingPointEnumConstantHasTheTypeOfItsValue(object value, bool isOriginal) {
			using var otherModule = new ModuleDefUser("Other.dll") { Kind = ModuleKind.Dll };
			new AssemblyDefUser("Other", new Version(1, 0, 0, 0)).Modules.Add(otherModule);
			using var module = DebugInfoSource.Load();
			var assemblyResolver = new AssemblyResolver();
			assemblyResolver.AddToCache(otherModule);
			module.Context = new ModuleContext(assemblyResolver);
			TypeSig GetPrimitive(ModuleDef m) => value is float ? m.CorLibTypes.Single : m.CorLibTypes.Double;
			CreateEnum(otherModule, "OtherEnum", GetPrimitive(otherModule));
			var otherEnum = new TypeRefUser(module, "Ns", "OtherEnum", new AssemblyRefUser(otherModule.Assembly!));
			Assert.NotNull(otherEnum.Resolve());
			var unknownEnum = new TypeRefUser(module, "Ns", "Unknown", new AssemblyRefUser("Missing"));
			TypeSig[] types = [
				CreateEnum(module, "Enum", GetPrimitive(module)),
				new GenericInstSig((ValueTypeSig)CreateEnum(module, "GenericEnum", GetPrimitive(module)), module.CorLibTypes.Int32),
				CreateEnum(module, "EnumOfUnknownEnum", new ValueTypeSig(unknownEnum)),
				new ValueTypeSig(otherEnum),
				new ValueTypeSig(unknownEnum),
			];
			var constants = DebugInfoSource.GetRootScope(module, "Sum").Constants;
			constants.Clear();
			for (int i = 0; i < types.Length; i++)
				constants.Add(new PdbConstant("C" + i, types[i], value) { IsOriginal = isOriginal });

			var logger = new WarningLogger();
			var written = RoundTrip.WriteWithPortablePdb(module, preserveMetadata: true, options => options.MetadataLogger = logger);
			// The type is lost, so it's also reported if it was read from a Windows PDB and wasn't changed
			Assert.Equal(types.Length, logger.Warnings.Count(a => a.Contains("can't store a floating point value of an enum", StringComparison.Ordinal)));
			using var writtenModule = RoundTrip.LoadWithPdb(written.Image, written.Pdb!);
			var writtenConstants = DebugInfoSource.GetRootScope(writtenModule, "Sum").Constants;
			Assert.Equal(types.Length, writtenConstants.Count);
			Assert.All(writtenConstants, a => {
				Assert.Equal(value, a.Value);
				Assert.Equal(value is float ? ElementType.R4 : ElementType.R8, a.Type!.ElementType);
			});
		}

		sealed class WarningLogger : ILogger {
			public readonly List<string> Warnings = [];
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				Assert.NotEqual(LoggerEvent.Error, loggerEvent);
				if (loggerEvent == LoggerEvent.Warning)
					Warnings.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, format, args));
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => false;
		}

		public static TheoryData<string, string> InvalidConstants => new() {
			{ "enum with a String underlying type", "Invalid enum underlying type" },
			{ "enum with an Int32 underlying type and a Single value", "Expected an Int32 constant" },
			{ "struct with a Single value", "Unsupported constant: System.Single" },
			{ "array as a value type with a Single value", "Unsupported constant: System.Single" },
			{ "class with a string value", "Expected a null constant" },
			{ "sentinel", "Unsupported element type in LocalConstant sig blob" },
		};

		// Constants that can't be written to a portable PDB. They're errors; if the logger ignores them, the
		// rest of the PDB is still written.
		[Theory, MemberData(nameof(InvalidConstants))]
		public void ConstantThatCanNotBeWrittenIsAnError(string kind, string expectedMessage) {
			using var module = DebugInfoSource.Load();
			var types = module.CorLibTypes;
			var (type, value) = kind switch {
				"enum with a String underlying type" => (CreateEnum(module, "StringEnum", types.String), (object?)1.5f),
				"enum with an Int32 underlying type and a Single value" => (CreateEnum(module, "IntEnum", types.Int32), 1.5f),
				"struct with a Single value" => (CreateStruct(module, "Struct"), 1.5f),
				"array as a value type with a Single value" => (new ValueTypeSig(new TypeSpecUser(new SZArraySig(types.Int32))), 1.5f),
				"class with a string value" => (CoreLibraryType(module, "Version", isValueType: false), "text"),
				"sentinel" => ((TypeSig)new SentinelSig(), null),
				_ => throw new ArgumentException(kind),
			};
			DebugInfoSource.GetRootScope(module, "Sum").Constants.Add(new PdbConstant("Invalid", type, value));

			var exception = Assert.Throws<ModuleWriterException>(() => RoundTrip.WriteWithPortablePdb(module, preserveMetadata: true));
			Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);

			var written = RoundTrip.WriteWithPortablePdb(module, preserveMetadata: true, options => options.Logger = DummyLogger.NoThrowInstance);
			using var writtenModule = RoundTrip.LoadWithPdb(written.Image, written.Pdb!);
			Assert.Contains(DebugInfoSource.GetRootScope(writtenModule, "Sum").Variables, a => a.Name == "sum");
		}
	}
}
