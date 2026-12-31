// dnlib: See LICENSE.txt for more info

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using dnlib.DotNet;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// <see cref="FieldDef.GetFieldSize()"/> of structs without a size in their layout (or with a size that is too small)
	/// is the size that the runtime calculates from the fields. The sizes are compared with <c>sizeof</c> in the compiled
	/// program itself.
	/// </summary>
	public class FieldLayoutSizeTests {
		const string Source = @"
using System;
using System.Runtime.InteropServices;
#pragma warning disable CS8500

public enum ByteEnum : byte { A }
public enum LongEnum : long { A }
public struct ByteLong { public byte A; public long B; }
public struct LongByte { public long A; public byte B; public const int C = 1; public static long D; }
public struct Three { public byte A, B, C; }
[StructLayout(LayoutKind.Sequential, Pack = 1)] public struct Packed1 { public byte A; public long B; public short C; }
[StructLayout(LayoutKind.Sequential, Pack = 2)] public struct Packed2 { public byte A; public long B; public byte C; }
public struct Nested { public byte A; public ByteLong B; public byte C; }
public struct NestedPacked { public byte A; public Packed2 B; public byte C; }
[StructLayout(LayoutKind.Sequential, Size = 1)] public struct TooSmallSize { public byte A; public ByteLong B; public byte C; }
[StructLayout(LayoutKind.Explicit)] public struct Union { [FieldOffset(0)] public int A; [FieldOffset(0)] public long B; [FieldOffset(6)] public int C; }
[StructLayout(LayoutKind.Explicit, Pack = 1)] public struct PackedUnion { [FieldOffset(1)] public long A; [FieldOffset(3)] public Three B; }
[StructLayout(LayoutKind.Explicit, Size = 3)] public struct TooSmallUnion { [FieldOffset(5)] public ByteLong A; }
[StructLayout(LayoutKind.Auto)] public struct AutoPrimitives { public byte A; public long B; public byte C; public int D; }
[StructLayout(LayoutKind.Auto)] public struct AutoThree { public byte A; public short B; }
[StructLayout(LayoutKind.Auto)] public struct AutoStructs { public byte A; public Three B; public ByteLong C; public ByteEnum D; }
[StructLayout(LayoutKind.Auto)] public struct AutoOfStruct { public Three A; public Three B; public Three C; }
[StructLayout(LayoutKind.Auto)] public struct AutoEmpty { }
[StructLayout(LayoutKind.Auto, Size = 64)] public struct AutoSize { public int A; }
public struct OfEnums { public ByteEnum A; public LongEnum B; public ByteEnum C; }
public struct OfAuto { public byte A; public AutoThree B; public AutoPrimitives C; }
public struct Generic<T> { public byte A; public T B; public byte C; }
public struct GenericOfGeneric<T> { public T A; public Generic<Generic<T>> B; }
public struct Reference { public byte A; public string B; public byte C; }
[StructLayout(LayoutKind.Sequential, Size = 64)] public struct ReferenceSize { public object A; }
[StructLayout(LayoutKind.Explicit)] public struct ReferenceUnion { [FieldOffset(0)] public string A; [FieldOffset(8)] public byte B; }
[StructLayout(LayoutKind.Explicit, Size = 1)] public struct ReferenceUnionTooSmall { [FieldOffset(0)] public string A; [FieldOffset(8)] public short B; }
[StructLayout(LayoutKind.Explicit, Size = 33)] public struct ReferenceUnionSize { [FieldOffset(16)] public object A; }
[StructLayout(LayoutKind.Explicit, Pack = 1)] public struct PackedReferenceUnion { [FieldOffset(0)] public string A; [FieldOffset(9)] public byte B; }
public struct OfReferenceUnions { public byte A; public ReferenceUnionSize B; public byte C; }
public struct OfReferences { public Three A; public Reference B; public int[] C; public Generic<string> D; public Action<int> E; }
public struct OfCorLibTypes { public byte A; public Guid B; public decimal C; public DateTime D; public DayOfWeek E; public int? F; public IntPtr G; }
public unsafe struct Pointers { public byte A; public int* B; public UIntPtr C; public byte D; }
public unsafe struct Buffer { public byte A; public fixed short B[5]; public long C; }

public unsafe class Fields {
FIELDS
	public static int SizeOf(string field) {
		switch (field) {
SIZES
		default: return -1;
		}
	}
}
";
		// The other ones have the size that all runtimes use
		static readonly string[] dotNetTypes = ["AutoEmpty", "TooSmallSize", "TooSmallUnion", "AutoPrimitives", "AutoStructs", "AutoOfStruct", "AutoSize", "OfEnums", "OfAuto", "Reference", "ReferenceSize", "ReferenceUnion", "ReferenceUnionTooSmall", "ReferenceUnionSize", "PackedReferenceUnion", "OfReferenceUnions", "OfReferences", "OfCorLibTypes", "AutoThree"];
		static readonly string[] types = [
			"ByteLong", "LongByte", "Three", "Packed1", "Packed2", "Nested", "NestedPacked", "Union", "PackedUnion",
			"Generic<int>", "Generic<Three>", "Generic<Generic<long>>", "GenericOfGeneric<short>", "GenericOfGeneric<ByteLong>", "Pointers", "Buffer",
			"Guid", "decimal", "TimeSpan",
		];
		const string NewCorLibTypes = @"
public struct Int128Struct { public byte A; public Int128 B; public byte C; }
public struct Vectors { public byte A; public System.Runtime.Intrinsics.Vector64<byte> B; public byte C; public System.Runtime.Intrinsics.Vector128<int> D; public byte E; }
public struct Vector256Struct { public byte A; public System.Runtime.Intrinsics.Vector256<int> B; }
public struct Vector512Struct { public byte A; public System.Runtime.Intrinsics.Vector512<int> B; }
[System.Runtime.CompilerServices.InlineArray(5)] public struct InlineArray { public ByteLong A; }
[System.Runtime.CompilerServices.InlineArray(3)] public struct InlineArrayOfReferences { public Reference A; }
[StructLayout(LayoutKind.Auto)] [System.Runtime.CompilerServices.InlineArray(8)] public struct AutoInlineArray8 { public byte A; }
[StructLayout(LayoutKind.Auto)] [System.Runtime.CompilerServices.InlineArray(5)] public struct AutoInlineArray10 { public short A; }
[StructLayout(LayoutKind.Auto)] [System.Runtime.CompilerServices.InlineArray(3)] public struct AutoInlineArray3 { public byte A; }
[StructLayout(LayoutKind.Auto)] [System.Runtime.CompilerServices.InlineArray(3)] public struct AutoInlineArray6 { public short A; }
public struct OfAutoInlineArray8 { public byte A; public AutoInlineArray8 B; }
public struct OfAutoInlineArray10 { public byte A; public AutoInlineArray10 B; public int C; }
// The alignment of the inline array is 3 or 6
[StructLayout(LayoutKind.Auto)] public struct OfAutoInlineArray3 { public AutoInlineArray3 A; public byte B; }
[StructLayout(LayoutKind.Auto)] public unsafe struct OfAutoInlineArray6 { public AutoInlineArray6 A; public short B; public void* C; }
public struct OfInlineArray { public int A; public InlineArray B; public InlineArrayOfReferences C; }
";
		static readonly string[] newTypes = ["UInt128", "Int128Struct", "Vectors", "Vector256Struct", "Vector512Struct", "InlineArray", "InlineArrayOfReferences", "OfInlineArray", "AutoInlineArray8", "AutoInlineArray10", "AutoInlineArray3", "AutoInlineArray6", "OfAutoInlineArray8", "OfAutoInlineArray10", "OfAutoInlineArray3", "OfAutoInlineArray6"];

		static ModuleContext CreateContext() {
			var context = ModuleDef.CreateModuleContext();
			((AssemblyResolver)context.AssemblyResolver).PreSearchPaths.Insert(0, Path.GetDirectoryName(typeof(object).Assembly.Location)!);
			return context;
		}

		[Fact]
		public void SizeOfAStructIsWhatSizeofReturnsInTheProgram() {
			Assert.SkipUnless(System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64, "The sizes of a 64-bit x64 process are compared");

			var source = Source;
			var names = types.ToList();
			if (TestRuntime.IsCoreClr) {
				names.AddRange(dotNetTypes);
				if (typeof(object).Assembly.GetType("System.Runtime.Intrinsics.Vector512") is not null) {
					names.AddRange(newTypes);
					source = source.Replace("public enum ByteEnum", NewCorLibTypes + "public enum ByteEnum");
				}
			}
			var fields = new StringBuilder();
			var sizes = new StringBuilder();
			for (int i = 0; i < names.Count; i++) {
				var number = i.ToString(CultureInfo.InvariantCulture);
				fields.Append("	public ").Append(names[i]).Append(" F").Append(number).Append(";\n");
				sizes.Append("		case \"F").Append(number).Append("\": return sizeof(").Append(names[i]).Append(");\n");
			}
			var image = CSharpCompiler.Compile(source.Replace("FIELDS", fields.ToString()).Replace("SIZES", sizes.ToString())).Image;
			using var loaded = new LoadedAssembly(image);
			using var module = ModuleDefMD.Load(image, CreateContext());
			var sizeOf = loaded.Assembly.GetType("Fields")!.GetMethod("SizeOf")!;
			var type = module.Find("Fields", isReflectionName: true)!;

			var errors = new StringBuilder();
			for (int i = 0; i < names.Count; i++) {
				int expected = (int)sizeOf.Invoke(null, ["F" + i.ToString(CultureInfo.InvariantCulture)])!;
				bool isKnown = type.Fields[i].GetFieldSize(out uint size);
				if (!isKnown || size != (uint)expected)
					errors.Append(names[i]).Append(": sizeof is ").Append(expected.ToString(CultureInfo.InvariantCulture)).Append(", GetFieldSize() returns ").Append(size.ToString(CultureInfo.InvariantCulture)).Append("; ");
			}
			Assert.Equal("", errors.ToString());
		}

		// The runtime puts a `valuetype System.Int32` field after the primitive fields if the struct has auto layout
		[Fact]
		public void ValueTypeSystemInt32IsAStruct() {
			using var corLib = ModuleDefMD.Load(typeof(object).Assembly.Location);
			var int32 = new ValueTypeSig(corLib.Find("System.Int32", isReflectionName: true));
			var type = AddStruct("Struct", module.CorLibTypes.Char, module.CorLibTypes.Byte, int32, new ValueTypeSig(AddStruct("Empty")));
			type.Layout = TypeAttributes.AutoLayout;
			// char, byte, int, Empty (1 byte): 9 bytes, rounded up. It's 8 bytes if the int is the first field.
			Assert.Equal(16U, GetSize(new ValueTypeSig(type)));
		}

		readonly ModuleDefUser module = new("Test.dll");

		TypeDefUser AddStruct(string name, params TypeSig[] fieldTypes) {
			var type = new TypeDefUser("", name, module.CorLibTypes.GetTypeRef("System", "ValueType")) { Attributes = TypeAttributes.Public | TypeAttributes.SequentialLayout };
			foreach (var fieldType in fieldTypes)
				type.Fields.Add(new FieldDefUser("F" + type.Fields.Count.ToString(CultureInfo.InvariantCulture), new FieldSig(fieldType), FieldAttributes.Public));
			module.Types.Add(type);
			return type;
		}

		static uint? GetSize(TypeSig type) => new FieldDefUser("Field", new FieldSig(type)).GetFieldSize(out uint size) ? size : null;

		// .NET Framework uses auto layout (24 bytes) if a struct has a function pointer, .NET doesn't (18 bytes)
		[Theory]
		[InlineData(true, 24)]
		[InlineData(false, 18)]
		public void InitialValueHasEnoughDataForDotNetFramework(bool isFunctionPointer, int expectedLength) {
			var corLib = module.CorLibTypes;
			new AssemblyDefUser("Test").Modules.Add(module);
			TypeSig pointer = isFunctionPointer ? new FnPtrSig(MethodSig.CreateStatic(corLib.Void)) : new PtrSig(corLib.Void);
			var type = AddStruct("Struct", corLib.Byte, pointer, corLib.Double);
			type.ClassLayout = new ClassLayoutUser(2, 0);
			byte[] data = [.. Enumerable.Range(1, 24).Select(a => (byte)a)];
			var field = new FieldDefUser("Field", new FieldSig(new ValueTypeSig(type)), FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.HasFieldRVA) { InitialValue = data };
			module.GlobalType!.Fields.Add(field);
			Assert.Equal(18U, field.GetFieldSize());

			var stream = new MemoryStream();
			module.Write(stream);
			using var written = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(data.Take(expectedLength), written.GlobalType!.Fields.Single(a => a.Name == "Field").InitialValue);
		}

		[Fact]
		public void SizeIsUnknownIfAFieldIsUnknown() {
			var corLib = module.CorLibTypes;
			var missing = new ValueTypeSig(new TypeRefUser(module, "Ns", "Missing", new AssemblyRefUser("Missing")));
			var type = AddStruct("Struct", corLib.Int64, missing, corLib.Byte);

			Assert.Null(GetSize(missing));
			Assert.Null(GetSize(new ValueTypeSig(type)));
			Assert.Null(GetSize(new ValueTypeSig(AddStruct("Outer", new ValueTypeSig(type)))));
			// The size in the ClassLayout is the size of the struct, but only if it's not less than the size of the known fields
			type.ClassLayout = new ClassLayoutUser(0, 40);
			Assert.Equal(40U, GetSize(new ValueTypeSig(type)));
			type.ClassLayout = new ClassLayoutUser(0, 1);
			Assert.Equal(9U, GetSize(new ValueTypeSig(type)));
		}

		[Fact]
		public void SizeOfAnOpenGenericStructIsUnknown() {
			var type = AddStruct("Struct", new GenericVar(0));
			Assert.Null(GetSize(new ValueTypeSig(type)));
			Assert.Null(GetSize(new GenericInstSig(new ValueTypeSig(type), new GenericVar(0))));
			Assert.Null(GetSize(new GenericInstSig(new ValueTypeSig(type))));
			Assert.Equal(2U, GetSize(new GenericInstSig(new ValueTypeSig(type), module.CorLibTypes.Char)));
		}

		// The size of G<int> depends on the offset of its field G<T>, which is the same field. The offset was read with the
		// field's lock held: a LockException.
		[Theory]
		[InlineData(true, 0)]
		[InlineData(true, 8)]
		[InlineData(false, 0)]
		[InlineData(false, 8)]
		public void InitialValueOfAFieldOfItsOwnType(bool isGeneric, int classSize) {
			var type = AddStruct("Struct");
			type.Layout = TypeAttributes.ExplicitLayout;
			if (classSize != 0)
				type.ClassLayout = new ClassLayoutUser(0, (uint)classSize);
			TypeSig fieldType = new ValueTypeSig(type);
			if (isGeneric) {
				type.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
				fieldType = new GenericInstSig((ValueTypeSig)fieldType, new GenericVar(0));
			}
			type.Fields.Add(new FieldDefUser("Field", new FieldSig(fieldType), FieldAttributes.Public | FieldAttributes.HasFieldRVA) { FieldOffset = 0, InitialValue = new byte[16] });
			var stream = new MemoryStream();
			module.Write(stream, new dnlib.DotNet.Writer.ModuleWriterOptions(module) { Logger = DummyLogger.NoThrowInstance });

			using var read = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(classSize == 0 ? null : classSize, read.Find("Struct", isReflectionName: true)!.Fields[0].InitialValue?.Length);
		}

		// S<T> has two fields of S<S<T>>
		[Fact]
		public void EndlessGenericInstancesAreFoundQuickly() {
			var type = AddStruct("Struct");
			var valueType = new ValueTypeSig(type);
			var instance = new GenericInstSig(valueType, new GenericInstSig(valueType, new GenericVar(0)));
			type.Fields.Add(new FieldDefUser("A", new FieldSig(instance), FieldAttributes.Public));
			type.Fields.Add(new FieldDefUser("B", new FieldSig(instance), FieldAttributes.Public));

			Assert.Null(GetSize(new GenericInstSig(valueType, module.CorLibTypes.Int32)));
			type.ClassLayout = new ClassLayoutUser(0, 8);
			Assert.NotNull(GetSize(new GenericInstSig(valueType, module.CorLibTypes.Int32)));
		}

		// The structs in a reference assembly don't have the real private fields
		[Fact]
		public void SizeOfAStructInAReferenceAssemblyIsUnknown() {
			var type = AddStruct("Struct", module.CorLibTypes.Int32);
			var assembly = new AssemblyDefUser("Test", new Version(1, 0, 0, 0));
			assembly.Modules.Add(module);
			Assert.Equal(4U, GetSize(new ValueTypeSig(type)));

			var attribute = module.CorLibTypes.GetTypeRef("System.Runtime.CompilerServices", "ReferenceAssemblyAttribute");
			assembly.CustomAttributes.Add(new CustomAttribute(new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void), attribute)));
			Assert.Null(GetSize(new ValueTypeSig(type)));
			type.ClassLayout = new ClassLayoutUser(0, 16);
			Assert.Equal(16U, GetSize(new ValueTypeSig(type)));
		}

		[Theory]
		[InlineData(0, 24U)]
		[InlineData(1, 8U)]
		[InlineData(2, null)]
		public void ExtendedLayout(int kind, uint? expected) {
			var corLib = module.CorLibTypes;
			var type = AddStruct("Struct", corLib.Byte, corLib.Int64, corLib.Byte);
			type.Layout = TypeAttributes.ExtendedLayout;
			// It's ignored
			type.ClassLayout = new ClassLayoutUser(1, 100);
			Assert.Null(GetSize(new ValueTypeSig(type)));

			var attribute = corLib.GetTypeRef("System.Runtime.InteropServices", "ExtendedLayoutAttribute");
			var kindType = new ValueTypeSig(corLib.GetTypeRef("System.Runtime.InteropServices", "ExtendedLayoutKind"));
			var constructor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(corLib.Void, kindType), attribute);
			type.CustomAttributes.Add(new CustomAttribute(constructor, new[] { new CAArgument(kindType, kind) }));
			Assert.Equal(expected, GetSize(new ValueTypeSig(type)));
		}
	}
}
