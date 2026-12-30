// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// Blobs with type names and some lists of a member are read when they're needed. The names and tokens in the file
	/// are the original ones, so the module can be edited before they're read. Each test does the same edit with a
	/// module that has read nothing and with one that has read everything.
	/// </summary>
	public class EditBeforeLazyReadTests {
		const string Source = @"
using System;
[assembly: A(typeof(N.Old))]
[AttributeUsage(AttributeTargets.All, AllowMultiple = true)]
public class A : Attribute {
	public A(Type t) { }
	public A(N.E e) { }
	public A(object o) { }
}
namespace N {
	public class Old { public class Nested { } }
	public class Gen<T> { }
	public class Other { }
	public interface I { void F(); int P { get; set; } event Action Ev; }
	public class Impl : I {
		void I.F() { }
		int I.P { get => 1; set { } }
		event Action I.Ev { add { } remove { } }
	}
	public enum E : byte { V = 2, Big = 200 }
	public enum Removed : byte { }
	public class Owner<T> { public enum Nested : short { V = 0x0102 } }
	public class User {
		[A(typeof(Old))] public int Type;
		[A(typeof(Old[]))] public int Array;
		[A(typeof(Gen<Old>))] public int Generic;
		[A(typeof(Old.Nested))] public int Nested;
		[A(E.V)] public int Enum;
		[A((object)E.V)] public int BoxedEnum;
		[A(E.Big)] public int BigEnum;
		[A(typeof(string))] public int CorLib;
		[A((object)Owner<Removed>.Nested.V)] public int EnumOfGenericType;
	}
}
";
		static readonly byte[] image = CreateImage();

		static byte[] CreateImage() {
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image);
			var user = Find(module, "N.User");
			var old = Find(module, "N.Old");
			user.Fields.Add(new FieldDefUser("Marshaled", new FieldSig(module.CorLibTypes.Object), FieldAttributes.Public | FieldAttributes.HasFieldMarshal) {
				MarshalType = new CustomMarshalType("", "", null, old, "cookie"),
			});
			user.DeclSecurities.Add(new DeclSecurityUser(SecurityAction.Demand, [new SecurityAttribute(old)]));
			user.HasSecurity = true;
			return Write(module);
		}

		static byte[] Write(ModuleDef module) {
			var stream = new MemoryStream();
			module.Write(stream);
			return stream.ToArray();
		}

		static TypeDef Find(ModuleDef module, string name) => module.Find(name, isReflectionName: true)!;

		// Everything in the module that's read from a blob with type names
		static string[] GetBlobValues(ModuleDef module) {
			var user = Find(module, "N.User");
			var marshalType = (CustomMarshalType)user.FindField("Marshaled")!.MarshalType!;
			return [
				.. user.Fields.Where(a => a.HasCustomAttributes).Select(a => $"{a.Name}: {ToString(a.CustomAttributes[0])}"),
				"assembly: " + ToString(module.Assembly!.CustomAttributes.Find("A")!),
				"marshal: " + ToString(marshalType.CustomMarshaler),
				"security: " + ToString(user.DeclSecurities[0].SecurityAttributes[0].AttributeType),
			];
		}

		static string ToString(CustomAttribute ca) => ca.IsRawBlob ? "raw" : ToString(ca.ConstructorArguments[0].Value);

		static string ToString(object? value) => value switch {
			CAArgument arg => $"{arg.Type.FullName} {ToString(arg.Value)}",
			TypeSig sig => sig.AssemblyQualifiedName,
			IType type => type.AssemblyQualifiedName,
			_ => $"{value?.GetType().Name} {value}",
		};

		static void VerifySameAsAfterLoadEverything(Action<ModuleDefMD> edit, bool cache = false) {
			using var expected = ModuleDefMD.Load(image);
			expected.LoadEverything();
			edit(expected);
			using var actual = ModuleDefMD.Load(image);
			actual.EnableTypeDefFindCache = cache;
			if (cache)
				Assert.NotNull(Find(actual, "N.Old"));
			edit(actual);

			var values = GetBlobValues(actual);
			Assert.Equal(GetBlobValues(expected), values);
			Assert.DoesNotContain(values, a => a.EndsWith("raw", StringComparison.Ordinal));
			Assert.Equal(Write(expected).Length, Write(actual).Length);
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ATypeCanBeRenamed(bool cache) {
			VerifySameAsAfterLoadEverything(m => Find(m, "N.Old").Name = "New", cache);
			VerifySameAsAfterLoadEverything(m => Find(m, "N.Old").Namespace = "Z", cache);
			VerifySameAsAfterLoadEverything(m => Find(m, "N.Old+Nested").Name = "New", cache);
			VerifySameAsAfterLoadEverything(m => Find(m, "N.Gen`1").Name = "New`1", cache);
			VerifySameAsAfterLoadEverything(m => Find(m, "N.E").Name = "New", cache);
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void TwoTypesCanSwapTheirNames(bool cache) =>
			VerifySameAsAfterLoadEverything(m => {
				var (old, other) = (Find(m, "N.Old"), Find(m, "N.Other"));
				old.Name = "Other";
				other.Name = "Old";
			}, cache);

		// The attribute has the core library's type, not a type that got its name later
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ATypeCanGetTheNameOfACoreLibraryType(bool cache) =>
			VerifySameAsAfterLoadEverything(m => {
				var other = Find(m, "N.Other");
				other.Namespace = "System";
				other.Name = "String";
			}, cache);

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ATypeCanBeMoved(bool cache) {
			VerifySameAsAfterLoadEverything(m => {
				var type = Find(m, "N.Old");
				m.Types.Remove(type);
				type.Visibility = TypeAttributes.NestedPublic;
				Find(m, "N.Other").NestedTypes.Add(type);
			}, cache);
			VerifySameAsAfterLoadEverything(m => {
				var type = Find(m, "N.Old+Nested");
				type.DeclaringType = null;
				type.Visibility = TypeAttributes.Public;
				m.Types.Add(type);
			}, cache);
		}

		[Fact]
		public void TheAssemblyCanBeRenamed() {
			VerifySameAsAfterLoadEverything(m => m.Assembly!.Name = "New");
			VerifySameAsAfterLoadEverything(m => m.Assembly!.Version = new Version(9, 8, 7, 6));
			VerifySameAsAfterLoadEverything(m => {
				m.Assembly!.Name = "New";
				Find(m, "N.Old").Name = "New";
			});
		}

		[Fact]
		public void ATypeOfANetModuleCanBeRenamed() {
			var netModule = CSharpCompiler.Compile("public class A : System.Attribute { public A(System.Type t) { } } public class Old { } [A(typeof(Old))] public class User { }",
				new CSharpCompilerOptions { OutputKind = Microsoft.CodeAnalysis.OutputKind.NetModule }).Image;
			using var module = ModuleDefMD.Load(netModule);
			Assert.Null(module.Assembly);
			Find(module, "Old").Name = "New";
			using var read = ModuleDefMD.Load(Write(module));
			Assert.Equal("New", ((TypeSig)Find(read, "User").CustomAttributes[0].ConstructorArguments[0].Value!).ReflectionFullName);
		}

		[Fact]
		public void AnEnumOfANetModuleCanBeReplacedWithAnEnumOfAnotherType() {
			var netModule = CSharpCompiler.Compile("public class A : System.Attribute { public A(object o) { } } public enum E : byte { V = 2 } [A(E.V)] public class User { }",
				new CSharpCompilerOptions { OutputKind = Microsoft.CodeAnalysis.OutputKind.NetModule }).Image;
			using var module = ModuleDefMD.Load(netModule);
			Assert.Null(module.Assembly);
			ReplaceEnum(module, "", "E");
			Assert.Equal(2L, Find(module, "User").CustomAttributes[0].ConstructorArguments[0].Value);

			var stream = new MemoryStream();
			module.Write(stream);
			using var read = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(2L, Find(read, "User").CustomAttributes[0].ConstructorArguments[0].Value);
		}

		// The new enum's type is Int64
		static void ReplaceEnum(ModuleDef module, string ns, string name) {
			module.Types.Remove(Find(module, ns.Length == 0 ? name : ns + "." + name));
			var newEnum = new TypeDefUser(ns, name, new TypeRefUser(module, "System", "Enum", module.CorLibTypes.AssemblyRef)) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed };
			newEnum.Fields.Add(new FieldDefUser("value__", new FieldSig(module.CorLibTypes.Int64), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName));
			module.Types.Add(newEnum);
		}

		// The manifest module has an ExportedType row with the name and token of each public type of its netmodules
		[Theory]
		[InlineData(false, false)]
		[InlineData(false, true)]
		[InlineData(true, false)]
		[InlineData(true, true)]
		public void AnExportedTypeOfANetModuleCanBeRenamed(bool hasToken, bool replace) {
			const string source = @"
namespace N {
	public class A : System.Attribute { public A(object o) { } }
	public enum E : byte { V = 7 }
	public class Outer { public enum Nested : byte { V = 8 } }
	[A(E.V)] public class User1 { }
	[A(Outer.Nested.V)] public class User2 { }
}";
			var netModule = CSharpCompiler.Compile(source, new CSharpCompilerOptions { AssemblyName = "Net", OutputKind = Microsoft.CodeAnalysis.OutputKind.NetModule }).Image;
			using var directory = new TempDirectory();
			System.IO.File.WriteAllBytes(directory.GetPath("Net.netmodule"), netModule);
			var options = new CSharpCompilerOptions();
			options.ModuleReferences.Add(netModule);
			var patcher = new MetadataPatcher(CSharpCompiler.Compile("class Main { }", options).Image);
			uint rows = patcher.GetRowCount(dnlib.DotNet.MD.Table.ExportedType);
			Assert.Equal(6U, rows);
			for (uint rid = 1; !hasToken && rid <= rows; rid++)
				patcher.SetCell(dnlib.DotNet.MD.Table.ExportedType, rid, "TypeDefId", 0);
			var fileName = directory.GetPath("Main.dll");
			System.IO.File.WriteAllBytes(fileName, patcher.ToArray());

			using var main = ModuleDefMD.Load(fileName);
			using var module = (ModuleDefMD)main.Assembly!.Modules[1];
			var types = new[] { Find(module, "N.E"), Find(module, "N.Outer+Nested") };
			foreach (var (type, name) in new[] { (types[0], "E"), (Find(module, "N.Outer"), "Outer") }) {
				type.Name = "New" + name;
				main.ExportedTypes.Single(a => a.TypeName == name).TypeName = "New" + name;
			}
			if (replace) {
				var newType = new TypeDefUser("N", "E", module.CorLibTypes.GetTypeRef("System", "Enum")) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed };
				newType.Fields.Add(new FieldDefUser("value__", new FieldSig(module.CorLibTypes.Int64), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName));
				module.Types.Add(newType);
			}

			for (int i = 0; i < types.Length; i++) {
				var ca = Find(module, "N.User" + (i + 1)).CustomAttributes[0];
				Assert.False(ca.IsRawBlob);
				var arg = ca.ConstructorArguments[0];
				Assert.Same(types[i], arg.Type.ToTypeDefOrRef());
				Assert.Equal((byte)(7 + i), arg.Value);
			}
		}

		// The new type isn't the one in the file
		[Fact]
		public void ATypeWithTheSameNameCanBeAdded() =>
			VerifySameAsAfterLoadEverything(m => {
				Find(m, "N.Old").Name = "New";
				m.Types.Add(new TypeDefUser("N", "Old", m.CorLibTypes.Object.TypeDefOrRef));
			});

		// There's no type anymore, so the name is a reference to a type in this assembly, or a new type with the name
		[Fact]
		public void ATypeCanBeRemovedOrReplaced() {
			using var module = ModuleDefMD.Load(image);
			module.Types.Remove(Find(module, "N.Old"));
			module.Assembly!.Name = "New";
			var type = Assert.IsType<TypeRefUser>(((TypeSig)Find(module, "N.User").FindField("Type")!.CustomAttributes[0].ConstructorArguments[0].Value!).ToTypeDefOrRef(), exactMatch: false);
			Assert.Equal("N.Old", type.FullName);
			Assert.Equal("New", type.DefinitionAssembly!.Name.String);

			var newType = new TypeDefUser("N", "Old", module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(newType);
			var array = (SZArraySig)Find(module, "N.User").FindField("Array")!.CustomAttributes[0].ConstructorArguments[0].Value!;
			Assert.Same(newType, array.Next.ToTypeDefOrRef());
		}

		static object GetValue(ModuleDef module, string field) => Find(module, "N.User").FindField(field)!.CustomAttributes[0].ConstructorArguments[0].Value!;

		// The argument was written with the old type, so it must be read with it. The value then gets the new type.
		[Fact]
		public void TheTypeOfAnEnumCanBeChanged() {
			using var module = ModuleDefMD.Load(image);
			Find(module, "N.E").Fields.Single(a => !a.IsStatic).FieldType = module.CorLibTypes.Int32;
			using (var written = ModuleDefMD.Load(Write(module))) {
				Assert.Equal(2, GetValue(written, "Enum"));
				Assert.Equal(2, GetValue(written, "BoxedEnum"));
				Assert.Equal(200, GetValue(written, "BigEnum"));
			}
			Assert.Equal(2, GetValue(module, "Enum"));
		}

		// The original blob is written if the value doesn't fit
		[Fact]
		public void TheTypeOfAnEnumCanBeChangedToATypeThatIsTooSmall() {
			using var module = ModuleDefMD.Load(image);
			Find(module, "N.E").Fields.Single(a => !a.IsStatic).FieldType = module.CorLibTypes.SByte;
			// The new value of BigEnum isn't 200
			using var written = WriteWithWarningsAndRead(module, warnings: 1);
			Assert.Equal((sbyte)2, GetValue(module, "Enum"));
			Assert.Equal([1, 0, 200, 0, 0], Find(module, "N.User").FindField("BigEnum")!.CustomAttributes[0].RawData);
			Assert.Equal((sbyte)2, GetValue(written, "BoxedEnum"));
		}

		static object?[][] GetEnumConversions() => [
			// The old value and the new value. It's the type if the value can't be converted to it.
			[(byte)1, true], [0L, false], [1f, true], [2, ElementType.Boolean], [0.5, ElementType.Boolean], [double.NaN, ElementType.Boolean],
			[(byte)0, false], [true, 1], [false, 0UL], [true, 1f], [true, '\x0001'],
			['a', (byte)97], ['a', 97L], ['a', 97f], ['\uFFFF', (ushort)0xFFFF], ['\uFFFF', ElementType.I2], ['\x0002', ElementType.Boolean],
			[97, 'a'], [97.0, 'a'], [-1, ElementType.Char], [0x10000, ElementType.Char],
			[200, ElementType.I1], [(short)-1, ElementType.U8], [ulong.MaxValue, ElementType.I8],
			// The biggest integer without gaps
			[1 << 24, (float)(1 << 24)], [(1 << 24) + 1, ElementType.R4], [(1 << 24) + 1, (double)((1 << 24) + 1)],
			[1L << 53, (double)(1L << 53)], [(1L << 53) + 1, ElementType.R8], [-(1L << 53) - 1, ElementType.R8], [(1L << 53) + 1, ElementType.R4],
			[long.MinValue, (double)long.MinValue], [long.MinValue, (float)long.MinValue], [long.MaxValue, ElementType.R8], [ulong.MaxValue, ElementType.R8], [ulong.MaxValue, ElementType.R4],
			[1UL << 63, (double)(1UL << 63)],
			[(double)long.MinValue, long.MinValue], [(double)(1UL << 63), ElementType.I8], [(double)(1UL << 63), 1UL << 63], [18446744073709551616.0, ElementType.U8],
			// It has more digits than a decimal gets from a double
			[1234567890123456789.0, 1234567890123456768L],
			[-3f, (sbyte)-3], [-3.0, ElementType.U4], [2.5f, ElementType.I4], [256.0, ElementType.U1], [255.0, (byte)255],
			[1.5f, 1.5], [1.5, 1.5f], [0.1, ElementType.R4], [0.1f, (double)0.1f], [1e300, ElementType.R4], [1e300, ElementType.I8], [-1e300, ElementType.U8],
			[double.NaN, float.NaN], [float.NaN, double.NaN], [double.NaN, ElementType.I4],
			[double.PositiveInfinity, float.PositiveInfinity], [float.NegativeInfinity, double.NegativeInfinity], [double.PositiveInfinity, ElementType.I8], [float.NegativeInfinity, ElementType.U8],
		];

		static ElementType GetElementType(object value) => value switch {
			ElementType type => type,
			bool => ElementType.Boolean,
			char => ElementType.Char,
			sbyte => ElementType.I1,
			byte => ElementType.U1,
			short => ElementType.I2,
			ushort => ElementType.U2,
			int => ElementType.I4,
			uint => ElementType.U4,
			long => ElementType.I8,
			ulong => ElementType.U8,
			float => ElementType.R4,
			double => ElementType.R8,
			_ => throw new ArgumentOutOfRangeException(nameof(value)),
		};

		static void SetEnumType(ModuleDef module, ElementType type) =>
			Find(module, "N.E").Fields.Single(a => !a.IsStatic).FieldType = type switch {
				ElementType.Boolean => module.CorLibTypes.Boolean,
				ElementType.Char => module.CorLibTypes.Char,
				ElementType.I1 => module.CorLibTypes.SByte,
				ElementType.U1 => module.CorLibTypes.Byte,
				ElementType.I2 => module.CorLibTypes.Int16,
				ElementType.U2 => module.CorLibTypes.UInt16,
				ElementType.I4 => module.CorLibTypes.Int32,
				ElementType.U4 => module.CorLibTypes.UInt32,
				ElementType.I8 => module.CorLibTypes.Int64,
				ElementType.U8 => module.CorLibTypes.UInt64,
				ElementType.R4 => module.CorLibTypes.Single,
				_ => module.CorLibTypes.Double,
			};

		// C# only allows integers but the CLR also allows Boolean, Char, R4 and R8
		[Fact]
		public void TheValueOfAnEnumIsConvertedIfItsTypeIsChanged() {
			foreach (var info in GetEnumConversions()) {
				object oldValue = info[0]!, newValue = info[1]!;
				byte[] original;
				using (var module = ModuleDefMD.Load(image)) {
					module.LoadEverything();
					SetEnumType(module, GetElementType(oldValue));
					foreach (var name in new[] { "Enum", "BoxedEnum", "BigEnum" }) {
						var args = Find(module, "N.User").FindField(name)!.CustomAttributes[0].ConstructorArguments;
						args[0] = args[0].Value is CAArgument boxed ? new CAArgument(args[0].Type, new CAArgument(boxed.Type, oldValue)) : new CAArgument(args[0].Type, oldValue);
					}
					original = Write(module);
				}

				using var changed = ModuleDefMD.Load(original);
				SetEnumType(changed, GetElementType(newValue));
				bool isConverted = newValue is not ElementType;
				using var written = WriteWithWarningsAndRead(changed, isConverted ? 0 : 3);
				foreach (var name in new[] { "Enum", "BoxedEnum" }) {
					var ca = Find(changed, "N.User").FindField(name)!.CustomAttributes[0];
					Assert.True(ca.IsRawBlob == !isConverted, $"{oldValue.GetType()} {oldValue} -> {GetElementType(newValue)}");
					if (isConverted) {
						Assert.Equal(newValue, GetValue(changed, name));
						Assert.Equal(newValue, GetValue(written, name));
					}
				}
			}
		}

		// data: the new value of the attribute of N.User.Enum
		static byte[] CreateImage(byte[] data, Action<ModuleDefMD, MemberRefUser> edit) {
			using var module = ModuleDefMD.Load(image);
			var ctor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void), Find(module, "A"));
			edit(module, ctor);
			var field = Find(module, "N.User").FindField("Enum")!;
			field.CustomAttributes.Clear();
			field.CustomAttributes.Add(new CustomAttribute(ctor, data));
			return Write(module);
		}

		// The enum value can be converted, but another argument can't be read, so the attribute can't be converted
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void AnAttributeThatCanNotBeReadHasTheOldEnumValue(bool changeType) {
			byte[] data = [1, 0, 2, 7, 0, 0];
			using var module = ModuleDefMD.Load(CreateImage(data, (m, ctor) => {
				ctor.MethodSig!.Params.Add(Find(m, "N.E").ToTypeSig()!);
				ctor.MethodSig!.Params.Add(new ValueTypeSig(new TypeRefUser(m, "X", "Unknown", new AssemblyRefUser("Missing"))));
			}));
			if (changeType)
				SetEnumType(module, ElementType.I4);
			using var written = WriteWithWarningsAndRead(module, changeType ? 1 : 0);
			Assert.Equal(data, Find(module, "N.User").FindField("Enum")!.CustomAttributes[0].RawData);
			Assert.Equal(data, Find(written, "N.User").FindField("Enum")!.CustomAttributes[0].RawData);
		}

		// If there are more than 0x7FFF named arguments and they can't be read, there are none, but not if it's because of the enum
		[Theory]
		[InlineData(ElementType.I1, true)]
		[InlineData(ElementType.I4, false)]
		public void ManyNamedArgumentsWithAnOldEnumValue(ElementType type, bool isRaw) {
			byte[] data = [1, 0, 0x00, 0x80, 0x53, 0x55, 3, (byte)'N', (byte)'.', (byte)'E', 1, (byte)'F', 200, .. new byte[0x8000 * 4]];
			using var module = ModuleDefMD.Load(CreateImage(data, (m, ctor) => { }));
			SetEnumType(module, type);
			// The attribute of BigEnum has the value 200 too
			using var written = WriteWithWarningsAndRead(module, isRaw ? 2 : 0);
			var ca = Find(module, "N.User").FindField("Enum")!.CustomAttributes[0];
			Assert.Equal(isRaw, ca.IsRawBlob);
			Assert.Empty(ca.NamedArguments);
		}

		static TypeDefUser CreateEnum(ModuleDef module, string name, TypeSig type) => new("N", name, module.CorLibTypes.GetTypeRef("System", "Enum")) {
			Attributes = TypeAttributes.Public | TypeAttributes.Sealed,
			Fields = { new FieldDefUser("value__", new FieldSig(type), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName) },
		};

		// The type of an enum's field can be another enum, which can be in another module. No compiler creates such an enum.
		[Theory]
		[InlineData("same module", "E")]
		[InlineData("same module", "Inner")]
		[InlineData("same module", "Inner is replaced")]
		[InlineData("same module", "nothing")]
		[InlineData("generic type", "E")]
		[InlineData("generic type", "Inner")]
		[InlineData("other module", "E")]
		[InlineData("other module", "Inner")]
		[InlineData("other module", "nothing")]
		// `valuetype System.Int16`
		[InlineData("core library", "E")]
		[InlineData("core library", "nothing")]
		public void TheTypeOfAnEnumOrOfItsUnderlyingEnumCanBeChanged(string kind, string changed) {
			byte[] otherImage;
			using (var other = new ModuleDefUser("Other.dll") { Kind = ModuleKind.Dll }) {
				new AssemblyDefUser("Other", new Version(1, 0, 0, 0)).Modules.Add(other);
				other.Types.Add(CreateEnum(other, "Inner", other.CorLibTypes.Int16));
				otherImage = Write(other);
			}

			foreach (var newType in new[] { ElementType.I8, ElementType.I1 }) {
				using var other = ModuleDefMD.Load(otherImage);
				var resolver = new AssemblyResolver();
				resolver.AddToCache(other);
				var context = new ModuleContext(resolver);
				byte[] original;
				using (var module = ModuleDefMD.Load(image, context)) {
					module.LoadEverything();
					var inner = CreateEnum(module, "Inner", module.CorLibTypes.Int16);
					TypeSig fieldType = new ValueTypeSig(inner);
					switch (kind) {
					case "same module":
						module.Types.Add(inner);
						break;
					case "generic type":
						inner.Attributes = TypeAttributes.NestedPublic | TypeAttributes.Sealed;
						inner.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
						Find(module, "N.Gen`1").NestedTypes.Add(inner);
						fieldType = new GenericInstSig(new ValueTypeSig(inner), module.CorLibTypes.String);
						break;
					case "other module":
						fieldType = new ValueTypeSig(new TypeRefUser(module, "N", "Inner", new AssemblyRefUser(other.Assembly!)));
						break;
					case "core library":
						fieldType = new ValueTypeSig(module.CorLibTypes.Int16.TypeDefOrRef);
						break;
					}
					Find(module, "N.E").Fields.Single(a => !a.IsStatic).FieldType = fieldType;
					foreach (var name in new[] { "Enum", "BoxedEnum", "BigEnum" }) {
						var args = Find(module, "N.User").FindField(name)!.CustomAttributes[0].ConstructorArguments;
						args[0] = args[0].Value is CAArgument boxed ? new CAArgument(args[0].Type, new CAArgument(boxed.Type, (short)0x0102)) : new CAArgument(args[0].Type, (short)0x0102);
					}
					original = Write(module);
				}

				using var read = ModuleDefMD.Load(original, context);
				var enumType = (TypeDefMD)Find(read, "N.E");
				Assert.Equal(ElementType.I2, enumType.GetEnumUnderlyingType()!.ElementType);
				Assert.Equal(ElementType.I2, enumType.GetOriginalEnumElementType());
				var innerModule = kind == "other module" ? other : read;
				switch (changed) {
				case "E":
					SetEnumType(read, newType);
					break;
				case "Inner":
					var readInner = Find(innerModule, kind == "generic type" ? "N.Gen`1+N.Inner" : "N.Inner");
					readInner.Fields[0].FieldType = newType == ElementType.I8 ? innerModule.CorLibTypes.Int64 : innerModule.CorLibTypes.SByte;
					break;
				case "Inner is replaced":
					read.Types.Remove(Find(read, "N.Inner"));
					var newInner = CreateEnum(read, "Inner", newType == ElementType.I8 ? read.CorLibTypes.Int64 : read.CorLibTypes.SByte);
					read.Types.Add(newInner);
					enumType.Fields.Single(a => !a.IsStatic).FieldType = new ValueTypeSig(newInner);
					break;
				}
				Assert.Equal(ElementType.I2, enumType.GetOriginalEnumElementType());

				bool isRaw = changed != "nothing" && newType == ElementType.I1;
				using var written = WriteWithWarningsAndRead(read, isRaw ? 3 : 0);
				foreach (var name in new[] { "Enum", "BoxedEnum" }) {
					Assert.Equal(isRaw, Find(read, "N.User").FindField(name)!.CustomAttributes[0].IsRawBlob);
					if (!isRaw)
						Assert.Equal(changed == "nothing" ? (short)0x0102 : (object)0x0102L, GetValue(read, name));
				}
			}
		}

		// If the original or the new type isn't known, the value can't be converted. The second argument was read from the wrong
		// position if the new type had another size.
		[Theory]
		[InlineData(ElementType.End, ElementType.End, false)]
		[InlineData(ElementType.End, ElementType.I2, true)]
		[InlineData(ElementType.End, ElementType.I4, true)]
		[InlineData(ElementType.End, ElementType.I8, true)]
		[InlineData(ElementType.U1, ElementType.End, true)]
		[InlineData(ElementType.I8, ElementType.End, true)]
		// An enum with an unknown type is read as an Int32
		[InlineData(ElementType.I4, ElementType.End, false)]
		public void TheOriginalOrTheNewTypeOfAnEnumIsNotKnown(ElementType oldType, ElementType newType, bool isRaw) {
			byte[] value = oldType switch { ElementType.U1 => [5], ElementType.I8 => [5, 0, 0, 0, 0, 0, 0, 0], _ => [5, 0, 0, 0] };
			byte[] data = [1, 0, .. value, 7, 0, 0, 0, 0, 0];
			static void SetType(ModuleDef m, ElementType type) {
				if (type == ElementType.End)
					Find(m, "N.E").Fields.Single(a => !a.IsStatic).FieldType = new ValueTypeSig(new TypeRefUser(m, "X", "Unknown", new AssemblyRefUser("Missing")));
				else
					SetEnumType(m, type);
			}
			using var module = ModuleDefMD.Load(CreateImage(data, (m, ctor) => {
				m.LoadEverything();
				var user = Find(m, "N.User");
				user.FindField("BoxedEnum")!.CustomAttributes.Clear();
				user.FindField("BigEnum")!.CustomAttributes.Clear();
				ctor.MethodSig!.Params.Add(Find(m, "N.E").ToTypeSig()!);
				ctor.MethodSig!.Params.Add(m.CorLibTypes.Int32);
				SetType(m, oldType);
			}));
			SetType(module, newType);
			using var written = WriteWithWarningsAndRead(module, isRaw ? 1 : 0);
			var ca = Find(module, "N.User").FindField("Enum")!.CustomAttributes[0];
			Assert.Equal(isRaw, ca.IsRawBlob);
			if (isRaw)
				Assert.Equal(data, ca.RawData);
			else
				Assert.Equal(new object?[] { 5, 7 }, ca.ConstructorArguments.Select(a => a.Value));
		}

		// The other enum is a new type: it only has its current type
		[Theory]
		[InlineData("Inner", ElementType.I2)]
		[InlineData("Struct", ElementType.End)]
		public void TheOriginalTypeIsATypeOfANewModule(string name, ElementType expected) {
			using var other = new ModuleDefUser("Other.dll") { Kind = ModuleKind.Dll };
			new AssemblyDefUser("Other", new Version(1, 0, 0, 0)).Modules.Add(other);
			other.Types.Add(CreateEnum(other, "Inner", other.CorLibTypes.Int16));
			var type = CreateEnum(other, "Struct", other.CorLibTypes.Int16);
			type.BaseType = other.CorLibTypes.GetTypeRef("System", "ValueType");
			other.Types.Add(type);
			var resolver = new AssemblyResolver();
			resolver.AddToCache(other);
			var context = new ModuleContext(resolver);
			byte[] original;
			using (var module = ModuleDefMD.Load(image, context)) {
				module.Types.Add(CreateEnum(module, "Outer", new ValueTypeSig(new TypeRefUser(module, "N", name, new AssemblyRefUser(other.Assembly!)))));
				original = Write(module);
			}
			using var read = ModuleDefMD.Load(original, context);
			Assert.Equal(expected, ((TypeDefMD)Find(read, "N.Outer")).GetOriginalEnumElementType());
		}

		// The type of an enum that wasn't changed must be the same type, or its values would be converted
		[Theory]
		[InlineData(CLRRuntimeReaderKind.CLR)]
		[InlineData(CLRRuntimeReaderKind.Mono)]
		public void TheOriginalTypeOfAnEnumThatWasNotChanged(CLRRuntimeReaderKind runtime) {
			var created = new dnlib.Tests.Writer.CreatedModule();
			var module = created.Module;
			var types = module.CorLibTypes;
			TypeSig Add(string name, TypeSig type) {
				var enumType = CreateEnum(module, name, type);
				module.Types.Add(enumType);
				return new ValueTypeSig(enumType);
			}
			// Longer than the limit
			TypeSig last = types.Byte;
			for (int i = 0; i < 15; i++)
				last = Add("Chain" + i, last);
			var cycle = Add("Cycle", types.Byte);
			((ValueTypeSig)cycle).TypeDef!.Fields[0].FieldType = cycle;
			Add("Modifier", new CModOptSig(types.Object.TypeDefOrRef, types.Int16));
			Add("ModifierAndEnum", new CModOptSig(types.Object.TypeDefOrRef, Add("Modified", types.Char)));
			foreach (var type in new TypeSig[] { types.Boolean, types.Char, types.Int32, types.Double, types.IntPtr, types.String, types.Object })
				Add("ValueType" + type.TypeName, new ValueTypeSig(((CorLibTypeSig)type).TypeDefOrRef));
			Add("IntPtr", types.IntPtr);
			Add("String", types.String);
			Add("Struct", new ValueTypeSig(created.Type));
			Add("Unknown", new ValueTypeSig(new TypeRefUser(module, "N", "Unknown", new AssemblyRefUser("Missing"))));
			Add("Literal", Add("InnerLiteral", types.Int64));
			module.Find("N.InnerLiteral", isReflectionName: true)!.Fields.Insert(0, new FieldDefUser("literal", new FieldSig(types.Byte), FieldAttributes.Public | FieldAttributes.Literal));

			using var read = ModuleDefMD.Load(created.Write(), new ModuleCreationOptions { Runtime = runtime });
			int primitives = 0;
			foreach (var type in read.Types.Where(a => a.IsEnum)) {
				var expected = type.GetEnumUnderlyingType()?.ElementType is >= ElementType.Boolean and <= ElementType.R8 and var elementType ? elementType : ElementType.End;
				Assert.Equal((type.Name.String, expected), (type.Name.String, ((TypeDefMD)type).GetOriginalEnumElementType()));
				if (expected != ElementType.End)
					primitives++;
			}
			// Chain0 - Chain10, 3 with a modifier, 4 value types, 2 literals
			Assert.Equal(20, primitives);
			Assert.Equal(runtime == CLRRuntimeReaderKind.Mono ? ElementType.U1 : ElementType.I8, ((TypeDefMD)Find(read, "N.Literal")).GetOriginalEnumElementType());
		}

		// The byte of a Boolean can have any value, and .NET returns it if it's the value of an enum
		[Fact]
		public void TheByteOfABooleanEnumIsNotChanged() {
			byte[] original;
			using (var module = ModuleDefMD.Load(image)) {
				SetEnumType(module, ElementType.Boolean);
				original = Write(module);
			}
			using (var module = ModuleDefMD.Load(original)) {
				// It couldn't be converted, so it still has the original byte
				var ca = Find(module, "N.User").FindField("BigEnum")!.CustomAttributes[0];
				Assert.True((bool)ca.ConstructorArguments[0].Value!);
			}
			using var changed = ModuleDefMD.Load(original);
			SetEnumType(changed, ElementType.I4);
			Assert.Equal(200, GetValue(changed, "BigEnum"));
			Assert.Equal(2, GetValue(changed, "BoxedEnum"));
		}

		[Fact]
		public void AnEnumCanBeReplacedWithAnEnumOfAnotherType() {
			using var module = ModuleDefMD.Load(image);
			ReplaceEnum(module, "N", "E");
			Assert.Equal(2L, GetValue(module, "BoxedEnum"));
		}

		// The value was read with the type of the generic argument
		[Fact]
		public void AnEnumThatIsAGenericArgumentCanBeRemoved() {
			using var module = ModuleDefMD.Load(image);
			module.Types.Remove(Find(module, "N.Removed"));
			Assert.Equal((short)0x0102, GetValue(module, "EnumOfGenericType"));
			Assert.Equal("N.Owner`1/Nested<N.Removed>", Find(module, "N.User").FindField("EnumOfGenericType")!.CustomAttributes[0].ConstructorArguments[0].Type.FullName);
		}

		// Only Mono uses a literal instance field as the enum's field. The enum wasn't changed, so its value isn't converted.
		[Theory]
		[InlineData(CLRRuntimeReaderKind.CLR, 0x01020304)]
		[InlineData(CLRRuntimeReaderKind.Mono, 0x04)]
		public void AnEnumWithALiteralInstanceField(CLRRuntimeReaderKind runtime, int expected) {
			var created = new dnlib.Tests.Writer.CreatedModule();
			var module = created.Module;
			var enumType = new TypeDefUser("N", "E", module.CorLibTypes.GetTypeRef("System", "Enum")) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed };
			enumType.Fields.Add(new FieldDefUser("literal", new FieldSig(module.CorLibTypes.Byte), FieldAttributes.Public | FieldAttributes.Literal));
			enumType.Fields.Add(new FieldDefUser("value__", new FieldSig(module.CorLibTypes.Int32), FieldAttributes.Public));
			module.Types.Add(enumType);
			var ctor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, new ValueTypeSig(enumType)), module.CorLibTypes.GetTypeRef("System", "SomeAttribute"));
			created.Type.CustomAttributes.Add(new CustomAttribute(ctor, runtime == CLRRuntimeReaderKind.Mono ? [1, 0, 4, 0, 0] : [1, 0, 4, 3, 2, 1, 0, 0]));

			using var read = ModuleDefMD.Load(created.Write(), new ModuleCreationOptions { Runtime = runtime });
			Assert.Equal(expected, Convert.ToInt32(dnlib.Tests.Writer.CreatedModule.GetType(read).CustomAttributes[0].ConstructorArguments[0].Value, System.Globalization.CultureInfo.InvariantCulture));
		}

		// The name in the file isn't the name of a type forwarder that was added later
		[Fact]
		public void AForwarderWithTheOldNameCanBeAdded() =>
			VerifySameAsAfterLoadEverything(m => {
				Find(m, "N.Old").Name = "New";
				m.ExportedTypes.Add(new ExportedTypeUser(m, 0, "N", "Old", TypeAttributes.Public | TypeAttributes.Forwarder, m.CorLibTypes.AssemblyRef));
			});

		// If more than one type has the name, it's the type that the normal search finds
		[Theory]
		[InlineData("Dup", 3)]
		[InlineData("Dup+A", 3)]
		[InlineData("Dup+B", 2)]
		[InlineData("Dup+A+C", 1)]
		public void ANameOfMoreThanOneType(string name, int expected) {
			var created = new dnlib.Tests.Writer.CreatedModule();
			var module = created.Module;
			TypeDefUser Create(string typeName, int number) => new("", typeName, module.CorLibTypes.Object.TypeDefOrRef) {
				Attributes = TypeAttributes.NestedPublic,
				Fields = { new FieldDefUser("F" + number, new FieldSig(module.CorLibTypes.Int32), FieldAttributes.Public) },
			};
			for (int i = 1; i <= 3; i++) {
				var type = Create("Dup", i);
				type.Attributes = TypeAttributes.Public;
				type.NestedTypes.Add(Create("A", 0));
				type.NestedTypes.Add(Create("A", i));
				if (i == 1)
					type.NestedTypes[1].NestedTypes.Add(Create("C", i));
				if (i <= 2)
					type.NestedTypes.Add(Create("B", i));
				module.Types.Add(type);
			}
			var attributeType = module.CorLibTypes.GetTypeRef("System", "SomeAttribute");
			var ctor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, new ClassSig(module.CorLibTypes.GetTypeRef("System", "Type"))), attributeType);
			var blob = new byte[] { 1, 0, (byte)name.Length }.Concat(name.Select(a => (byte)a)).Concat(new byte[2]).ToArray();
			created.Type.CustomAttributes.Add(new CustomAttribute(ctor, blob));

			using var read = created.WriteAndRead();
			var found = ((TypeSig)dnlib.Tests.Writer.CreatedModule.GetType(read).CustomAttributes[0].ConstructorArguments[0].Value!).ToTypeDefOrRef();
			Assert.Same(Find(read, name), found);
			Assert.Equal("F" + expected, ((TypeDef)found).Fields[0].Name);
		}

		static string[] GetMemberValues(ModuleDef module) => [
			.. module.GetTypes().SelectMany(a => a.Methods).OrderBy(a => a.Name.String, StringComparer.Ordinal).ThenBy(a => ((IMDTokenProviderMD)a).OrigRid)
				.Select(a => $"{a.FullName} {a.SemanticsAttributes} overrides {string.Join(", ", a.Overrides.Select(b => $"{b.MethodBody} -> {b.MethodDeclaration}"))}"),
			.. module.GetTypes().SelectMany(a => a.Properties).Select(a => $"{a.FullName} {a.GetMethod} {a.SetMethod}"),
			.. module.GetTypes().SelectMany(a => a.Events).Select(a => $"{a.FullName} {a.AddMethod} {a.RemoveMethod}"),
		];

		static void VerifySameMembersAsAfterLoadEverything(Action<ModuleDefMD> edit) {
			using var expected = ModuleDefMD.Load(image);
			expected.LoadEverything();
			edit(expected);
			using var actual = ModuleDefMD.Load(image);
			edit(actual);

			var values = GetMemberValues(actual);
			Assert.Equal(GetMemberValues(expected), values);
			Assert.Equal(5, values.Count(a => a.Contains(" -> ", StringComparison.Ordinal)));
			Assert.Contains(values, a => a.Contains("get_P() Getter", StringComparison.Ordinal));
		}

		static void MoveMembers(ModuleDefMD module, TypeDef newType) {
			var type = Find(module, "N.Impl");
			foreach (var property in type.Properties.ToArray()) {
				type.Properties.Remove(property);
				newType.Properties.Add(property);
			}
			foreach (var evt in type.Events.ToArray()) {
				type.Events.Remove(evt);
				newType.Events.Add(evt);
			}
			foreach (var method in type.Methods.Where(a => !a.IsConstructor).ToArray()) {
				type.Methods.Remove(method);
				newType.Methods.Add(method);
			}
		}

		[Fact]
		public void MembersCanBeMovedToAnotherType() {
			VerifySameMembersAsAfterLoadEverything(m => MoveMembers(m, Find(m, "N.Other")));
			VerifySameMembersAsAfterLoadEverything(m => {
				var type = new TypeDefUser("N", "New", m.CorLibTypes.Object.TypeDefOrRef);
				m.Types.Add(type);
				MoveMembers(m, type);
			});
		}

		[Fact]
		public void MembersCanBeMovedToATypeOfAnotherModule() {
			using var module = ModuleDefMD.Load(image);
			using var other = ModuleDefMD.Load(image);
			var type = Find(other, "N.Other");
			MoveMembers(module, type);
			Assert.All(type.Methods.Where(a => !a.IsConstructor), a => Assert.Same(a, Assert.Single(a.Overrides).MethodBody));
			Assert.Same(type.Methods.Single(a => a.IsGetter), type.Properties[0].GetMethod);
			Assert.Same(type.Methods.Single(a => a.IsAddOn), type.Events[0].AddMethod);
		}

		static ModuleDefMD WriteWithWarningsAndRead(ModuleDefMD module, int warnings, bool native = false) {
			int count = 0;
			ModuleWriterOptionsBase options = native ? new NativeModuleWriterOptions(module, optimizeImageSize: true) : new ModuleWriterOptions(module);
			options.MetadataLogger = new CountingLogger(() => count++);
			var stream = new MemoryStream();
			if (native)
				module.NativeWrite(stream, (NativeModuleWriterOptions)options);
			else
				module.Write(stream, (ModuleWriterOptions)options);
			Assert.Equal(warnings, count);
			return ModuleDefMD.Load(stream.ToArray());
		}

		sealed class CountingLogger(Action onWarning) : ILogger {
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				Assert.NotEqual(LoggerEvent.Error, loggerEvent);
				if (loggerEvent == LoggerEvent.Warning)
					onWarning();
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent > LoggerEvent.Warning;
		}

		// Code that moves a member and removes the interface doesn't know that the member still has an override, because it
		// was never read
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void AMethodCanBeMovedIfTheMethodsThatItOverridesAreRemoved(bool newType) {
			using var module = ModuleDefMD.Load(image);
			TypeDef type = newType ? new TypeDefUser("N", "New", module.CorLibTypes.Object.TypeDefOrRef) : Find(module, "N.Other");
			if (newType)
				module.Types.Add(type);
			MoveMembers(module, type);
			Find(module, "N.Impl").Interfaces.Clear();
			module.Types.Remove(Find(module, "N.I"));
			using var written = WriteWithWarningsAndRead(module, 5);
			Assert.All(Find(written, type.ReflectionFullName).Methods, a => Assert.Empty(a.Overrides));
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void AMovedPropertyOrEventCanLoseItsAccessors(bool newType) {
			using var module = ModuleDefMD.Load(image);
			TypeDef type = newType ? new TypeDefUser("N", "New", module.CorLibTypes.Object.TypeDefOrRef) : Find(module, "N.Other");
			if (newType)
				module.Types.Add(type);
			MoveMembers(module, type);
			type.Methods.Remove(type.Methods.First(a => a.Name.EndsWith("get_P")));
			type.Methods.Remove(type.Methods.First(a => a.Name.EndsWith("add_Ev")));
			using var written = WriteWithWarningsAndRead(module, 2);
			var writtenType = Find(written, type.ReflectionFullName);
			Assert.Null(writtenType.Properties[0].GetMethod);
			Assert.NotNull(writtenType.Properties[0].SetMethod);
			Assert.Null(writtenType.Events[0].AddMethod);
			Assert.NotNull(writtenType.Events[0].RemoveMethod);
		}

		// Code that removes an accessor and never reads the property or event doesn't know that it's an accessor
		[Theory]
		[InlineData("remove", 2, false)]
		[InlineData("remove, then read the accessors", 2, false)]
		[InlineData("move to another module", 2, false)]
		[InlineData("move to a type that's removed", 2, false)]
		// The method is still in the module, or the user has replaced it
		[InlineData("remove and add", 0, true)]
		[InlineData("remove, read the accessors, add", 0, true)]
		[InlineData("remove, read the accessors, add to another type", 0, true)]
		[InlineData("remove and set to null", 0, false)]
		[InlineData("remove and replace", 0, true)]
		public void AnAccessorCanBeRemovedBeforeThePropertyOrEventIsRead(string what, int warnings, bool hasAccessors) {
			foreach (bool native in new[] { false, true }) {
				using var module = ModuleDefMD.Load(image);
				var type = Find(module, "N.Impl");
				var getter = type.Methods.First(a => a.Name.EndsWith("get_P"));
				var adder = type.Methods.First(a => a.Name.EndsWith("add_Ev"));
				type.Methods.Remove(getter);
				type.Methods.Remove(adder);
				if (what.Contains("read"))
					Assert.Equal([getter, adder], new[] { type.Properties[0].GetMethod, type.Events[0].AddMethod });
				var newType = what switch {
					"remove and add" or "remove, read the accessors, add" => type,
					"remove, read the accessors, add to another type" or "move to a type that's removed" => Find(module, "N.Other"),
					"move to another module" => new ModuleDefUser("Other").GlobalType,
					_ => null,
				};
				newType?.Methods.Add(getter);
				newType?.Methods.Add(adder);
				if (what == "move to a type that's removed")
					module.Types.Remove(newType!);
				if (what == "remove and set to null") {
					type.Properties[0].GetMethod = null;
					type.Events[0].AddMethod = null;
				}
				if (what == "remove and replace") {
					type.Properties[0].GetMethod = new MethodDefUser("get_New", getter.MethodSig) { DeclaringType = type };
					type.Events[0].AddMethod = new MethodDefUser("add_New", adder.MethodSig) { DeclaringType = type };
				}

				using var written = WriteWithWarningsAndRead(module, warnings, native);
				var writtenType = Find(written, "N.Impl");
				Assert.Equal(hasAccessors, writtenType.Properties[0].GetMethod is not null);
				Assert.NotNull(writtenType.Properties[0].SetMethod);
				Assert.Equal(hasAccessors, writtenType.Events[0].AddMethod is not null);
				Assert.NotNull(writtenType.Events[0].RemoveMethod);
			}
		}

		[Theory]
		[InlineData("get_P")]
		[InlineData("add_Ev")]
		public void AnAccessorThatWasReadCanNotBeRemoved(string name) {
			using var module = ModuleDefMD.Load(image);
			var type = Find(module, "N.Impl");
			Assert.NotNull(type.Properties[0].GetMethod);
			Assert.NotNull(type.Events[0].AddMethod);
			type.Methods.Remove(type.Methods.First(a => a.Name.EndsWith(name)));
			Assert.Throws<ModuleWriterException>(() => Write(module));
		}

		[Fact]
		public void ARemovedMethodHasItsOverrides() {
			using var module = ModuleDefMD.Load(image);
			var type = Find(module, "N.Impl");
			var method = type.Methods.First(a => !a.IsConstructor);
			type.Methods.Remove(method);
			Assert.Same(method, Assert.Single(method.Overrides).MethodBody);
		}

		// !0 in the file is the generic parameter of the original type, not of the type that has the method now
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void AMovedMethodUsesTheGenericParametersOfItsOriginalType(bool remove) {
			const string source = @"
public interface I<T> { void F(T value); }
public class Original<TOriginal> : I<TOriginal> { void I<TOriginal>.F(TOriginal value) { object o = new TOriginal[1]; } }
public class New<TNew> { }
";
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile(source).Image);
			var type = Find(module, "Original`1");
			var method = type.Methods.First(a => !a.IsConstructor);
			type.Methods.Remove(method);
			if (!remove)
				Find(module, "New`1").Methods.Add(method);

			Assert.Equal("System.Void I`1<TOriginal>::F(TOriginal)", Assert.Single(method.Overrides).MethodDeclaration.FullName);
			Assert.Equal("TOriginal", ((IFullName)method.Body!.Instructions.Single(a => a.OpCode == OpCodes.Newarr).Operand!).FullName);
		}

		[Fact]
		public void MethodsCanGetAnotherRid() =>
			VerifySameMembersAsAfterLoadEverything(m => {
				foreach (var method in m.GetTypes().SelectMany(a => a.Methods))
					method.Rid += 1000;
			});

		// The body of a MethodImpl row can be a MemberRef: the method is found by its name and signature
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void AMethodThatIsFoundByItsNameInAMethodImplRowCanBeChanged(bool typeRef) {
			byte[] data;
			using (var module = ModuleDefMD.Load(image)) {
				var impl = Find(module, "N.Impl");
				var method = impl.Methods.Single(a => a.Name.String.EndsWith(".F", StringComparison.Ordinal));
				IMemberRefParent parent = typeRef ? new TypeRefUser(module, "N", "Impl", module) : impl;
				method.Overrides[0] = new MethodOverride(new MemberRefUser(module, method.Name, method.MethodSig.Clone(), parent), method.Overrides[0].MethodDeclaration);
				data = Write(module);
			}

			using var read = ModuleDefMD.Load(data);
			var type = Find(read, "N.Impl");
			var readMethod = type.Methods.Single(a => a.Name.String.EndsWith(".F", StringComparison.Ordinal));
			readMethod.Name = "New";
			readMethod.MethodSig.Params.Add(read.CorLibTypes.Int32);
			type.Name = "NewImpl";
			Assert.IsType<MemberRef>(Assert.Single(readMethod.Overrides).MethodBody, exactMatch: false);
		}

		// The body must be a method of the type with the MethodImpl row, not of the last type with that name
		[Fact]
		public void ARenamedTypeWithTheNameOfAnotherTypeHasItsOverrides() {
			byte[] data;
			using (var module = ModuleDefMD.Load(image)) {
				var impl = Find(module, "N.Impl");
				var method = impl.Methods.Single(a => a.Name.String.EndsWith(".F", StringComparison.Ordinal));
				method.Overrides[0] = new MethodOverride(new MemberRefUser(module, method.Name, method.MethodSig.Clone(), new TypeRefUser(module, "N", "Impl", module)), method.Overrides[0].MethodDeclaration);
				module.Types.Add(new TypeDefUser("N", "Impl", module.CorLibTypes.Object.TypeDefOrRef));
				data = Write(module);
			}

			using var read = ModuleDefMD.Load(data);
			var type = read.Types.First(a => a.Name == "Impl");
			type.Name = "New";
			Assert.Single(type.Methods.Single(a => a.Name.String.EndsWith(".F", StringComparison.Ordinal)).Overrides);
		}

		// Names in a blob that isn't in the module are looked up in the module as it is now
		[Fact]
		public void ABlobOfTheUserHasTheCurrentNames() {
			using var module = ModuleDefMD.Load(image);
			var type = Find(module, "N.Old");
			type.Name = "New";
			var ctor = Find(module, "A").FindInstanceConstructors().First(a => a.MethodSig.Params[0].FullName == "System.Type");
			var ca = CustomAttributeReader.Read(module, [1, 0, 5, (byte)'N', (byte)'.', (byte)'N', (byte)'e', (byte)'w', 0, 0], ctor);
			Assert.Same(type, ((TypeSig)ca.ConstructorArguments[0].Value!).ToTypeDefOrRef());
		}
	}
}
