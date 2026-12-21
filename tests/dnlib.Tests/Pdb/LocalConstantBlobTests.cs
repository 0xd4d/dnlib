// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The blob of a constant in a portable PDB, written byte by byte: blobs that the C# compiler and dnlib's
	/// writer don't write, eg. a pointer type at the top of the blob, or values that are invalid. A constant
	/// whose blob can't be read is ignored, the other constants are read.
	/// </summary>
	public class LocalConstantBlobTests {
		const string Source = @"
public struct MyStruct { public int X; }
public enum ByteEnum : byte { }
public class Outer<T> { public enum NestedEnum { } public struct NestedStruct { } public class NestedClass { } }

public static class Code {
	public static object Method(decimal d, System.DateTime t, MyStruct s) {
		return new object[] {
			typeof(int), typeof(void), typeof(string), typeof(int[]), typeof(int*),
			typeof(Outer<int>.NestedEnum), typeof(Outer<int>.NestedStruct), typeof(Outer<int>.NestedClass),
		};
	}

	public static object Generic<TStruct, TClass>() where TStruct : struct where TClass : class {
		return typeof(TStruct).ToString() + typeof(TClass).ToString();
	}
}
";

		static readonly Lazy<CompiledAssembly> compiled = new Lazy<CompiledAssembly>(() =>
			CSharpCompiler.Compile(Source, new CSharpCompilerOptions { AssemblyName = "ConstantBlobs", PdbKind = PdbKind.Portable }));

		// The element types of the blob
		const byte I4 = 0x08, Ptr = 0x0F, ByRef = 0x10, ValueType = 0x11, Class = 0x12, CModOpt = 0x20;

		// Coded TypeDefOrRef tokens of types of the module: Decimal, DateTime, Int32 (TypeRefs), MyStruct (a TypeDef)
		static readonly Lazy<Dictionary<string, int>> types = new Lazy<Dictionary<string, int>>(() => {
			using (var peReader = new PEReader(ImmutableArray.Create(compiled.Value.Image))) {
				var metadata = peReader.GetMetadataReader();
				var result = new Dictionary<string, int>();
				foreach (var handle in metadata.TypeReferences)
					result[metadata.GetString(metadata.GetTypeReference(handle).Name)] = (MetadataTokens.GetRowNumber(handle) << 2) | 1;
				// The generic parameters of a method are TypeSpecs: MVAR and the index
				for (int rid = 1; rid <= metadata.GetTableRowCount(TableIndex.TypeSpec); rid++) {
					var handle = MetadataTokens.TypeSpecificationHandle(rid);
					var sig = metadata.GetBlobBytes(metadata.GetTypeSpecification(handle).Signature);
					int token = (MetadataTokens.GetRowNumber(handle) << 2) | 2;
					if (sig.Length == 2 && sig[0] == 0x1E)
						result["!!" + sig[1]] = token;
					else
						result["TypeSpec" + rid] = token;
				}
				foreach (var handle in metadata.TypeDefinitions)
					result[metadata.GetString(metadata.GetTypeDefinition(handle).Name)] = MetadataTokens.GetRowNumber(handle) << 2;
				return result;
			}
		});

		static byte[] Blob(Action<BlobBuilder, Dictionary<string, int>> write) {
			var blob = new BlobBuilder();
			write(blob, types.Value);
			return blob.ToArray();
		}

		// Writes a PDB with one scope in Code.Method that has the constants, and returns the constants that
		// dnlib reads (name -> constant)
		static Dictionary<string, PdbConstant> Read(params (string name, byte[] blob)[] constants) {
			Dictionary<string, PdbConstant>? result = null;
			Read("Method", (module, read) => result = read, constants);
			return result!;
		}

		// check gets the constants while the module isn't disposed
		static void Read(string methodName, Action<ModuleDefMD, Dictionary<string, PdbConstant>> check, params (string name, byte[] blob)[] constants) =>
			Read(compiled.Value.Image, methodName, check, constants);

		static void Read(byte[] image, string methodName, Action<ModuleDefMD, Dictionary<string, PdbConstant>> check, params (string name, byte[] blob)[] constants) {
			var pdb = RawPortablePdb.Write(compiled.Value, (builder, metadata) => {
				builder.AddLocalScope(RawPortablePdb.GetMethod(metadata, methodName), default, MetadataTokens.LocalVariableHandle(1), MetadataTokens.LocalConstantHandle(1), 0, 1);
				foreach (var (name, blob) in constants)
					builder.AddLocalConstant(builder.GetOrAddString(name), builder.GetOrAddBlob(blob));
			});

			using (var module = RoundTrip.LoadWithPdb(image, pdb)) {
				var scope = module.Find("Code", isReflectionName: true)!.FindMethod(methodName)!.Body!.PdbMethod!.Scope!;
				check(module, scope.Constants.ToDictionary(a => a.Name));
			}
		}

		// A valid constant that every test adds, so it's known that the PDB was read
		static (string, byte[]) ValidConstant() => ("Valid", Blob((b, t) => { b.WriteByte(I4); b.WriteInt32(5); }));

		static void AssertIsValid(Dictionary<string, PdbConstant> constants) => Assert.Equal(5, constants["Valid"].Value);

		// Compilers write a pointer or a by-ref type as a TypeSpec. The format also allows them at the top of
		// the blob, in front of the type and the value.
		[Fact]
		public void PointerAndByRefAtTheTopOfTheBlob() {
			var constants = Read(
				("Pointer", Blob((b, t) => { b.WriteByte(Ptr); b.WriteByte(I4); b.WriteInt32(1); })),
				("ByRef", Blob((b, t) => { b.WriteByte(ByRef); b.WriteByte(I4); b.WriteInt32(2); })),
				("PointerToInvalid", Blob((b, t) => { b.WriteByte(Ptr); b.WriteByte(0x01); })),
				ValidConstant());

			Assert.Equal("System.Int32*", constants["Pointer"].Type!.FullName);
			Assert.Equal(1, constants["Pointer"].Value);
			Assert.Equal("System.Int32&", constants["ByRef"].Type!.FullName);
			Assert.Equal(2, constants["ByRef"].Value);
			// VOID isn't a type of a constant
			Assert.False(constants.ContainsKey("PointerToInvalid"));
			AssertIsValid(constants);
		}

		// A Decimal is a byte (sign and scale) and 3 ints, a DateTime is its ticks. A value that can't be a
		// Decimal or a DateTime (a scale above 28, too many ticks) is invalid, and the constant is ignored.
		[Fact]
		public void DecimalOrDateTimeThatIsInvalidIsIgnored() {
			var constants = Read(
				("Decimal", Blob((b, t) => { b.WriteByte(ValueType); b.WriteCompressedInteger(t["Decimal"]); b.WriteByte(0x80 | 28); b.WriteInt32(5); b.WriteInt32(0); b.WriteInt32(0); })),
				("BigScale", Blob((b, t) => { b.WriteByte(ValueType); b.WriteCompressedInteger(t["Decimal"]); b.WriteByte(29); b.WriteInt32(5); b.WriteInt32(0); b.WriteInt32(0); })),
				("DateTime", Blob((b, t) => { b.WriteByte(ValueType); b.WriteCompressedInteger(t["DateTime"]); b.WriteInt64(DateTime.MaxValue.Ticks); })),
				("TooManyTicks", Blob((b, t) => { b.WriteByte(ValueType); b.WriteCompressedInteger(t["DateTime"]); b.WriteInt64(DateTime.MaxValue.Ticks + 1); })),
				ValidConstant());

			Assert.Equal(-0.0000000000000000000000000005m, constants["Decimal"].Value);
			Assert.Equal(DateTime.MaxValue, constants["DateTime"].Value);
			Assert.False(constants.ContainsKey("BigScale"));
			Assert.False(constants.ContainsKey("TooManyTicks"));
			AssertIsValid(constants);
		}

		// A struct of the module is a TypeDef, its value is its bytes. A VALUETYPE whose type is Int32 is an Int32.
		[Fact]
		public void ValueTypesOfTheModuleAndOfTheCoreLibrary() {
			var constants = Read(
				("Struct", Blob((b, t) => { b.WriteByte(ValueType); b.WriteCompressedInteger(t["MyStruct"]); b.WriteInt32(7); })),
				("Int32", Blob((b, t) => { b.WriteByte(ValueType); b.WriteCompressedInteger(t["Int32"]); })),
				("NoType", Blob((b, t) => b.WriteByte(ValueType))),
				ValidConstant());

			Assert.Equal("MyStruct", constants["Struct"].Type!.FullName);
			Assert.True(constants["Struct"].Type!.IsValueType);
			Assert.Equal(new byte[] { 7, 0, 0, 0 }, constants["Struct"].Value);
			Assert.Equal(ElementType.I4, constants["Int32"].Type!.ElementType);
			Assert.Null(constants["Int32"].Value);
			Assert.Null(constants["NoType"].Type);
			AssertIsValid(constants);
		}

		// Bytes after the type have no meaning if the type isn't Decimal or DateTime, but they're read, and they were an
		// error when they were written again. A type without a value is also written again.
		[Fact]
		public void BytesOfATypeThatHasNoBytesAreWrittenAgain() {
			var names = new[] { "Int32", "Object", "String", "Void", "ByteEnum", "MyStruct" };
			var constants = names.SelectMany(name => new[] {
				(name, Blob((b, t) => { b.WriteByte(ValueType); b.WriteCompressedInteger(t[name]); })),
				(name + "Bytes", Blob((b, t) => { b.WriteByte(ValueType); b.WriteCompressedInteger(t[name]); b.WriteBytes(new byte[] { 1, 2, 3 }); })),
			}).ToArray();

			Read(compiled.Value.Image, "Method", (module, read) => {
				Check(read);
				var written = RoundTrip.WriteWithPortablePdb(module, preserveMetadata: true);
				using (var writtenModule = RoundTrip.LoadWithPdb(written.Image, written.Pdb!))
					Check(writtenModule.Find("Code", isReflectionName: true)!.FindMethod("Method")!.Body!.PdbMethod!.Scope!.Constants.ToDictionary(a => a.Name));
			}, constants);

			void Check(Dictionary<string, PdbConstant> read) {
				foreach (var name in names) {
					Assert.Equal(name, read[name].Type!.TypeName);
					Assert.Null(read[name].Value);
					Assert.Equal(name, read[name + "Bytes"].Type!.TypeName);
					Assert.Equal(new byte[] { 1, 2, 3 }, read[name + "Bytes"].Value);
				}
			}
		}

		// Every constant that can be read can be written: all combinations of modifiers, type codes, values and types, also
		// those the format doesn't allow, eg. a pointer type in front of a value, or an enum constant whose type isn't an
		// enum or has another underlying type.
		[Fact]
		public void EveryConstantThatCanBeReadIsWrittenAgain() {
			var tokens = types.Value.Where(a => a.Key != "<Module>").ToArray();
			// int[], int*, Outer<int>.NestedEnum, ...
			Assert.InRange(tokens.Count(a => a.Key.StartsWith("TypeSpec", StringComparison.Ordinal)), 5, 100);
			var cores = new List<(string, byte[])>();
			void Add(string name, Action<BlobBuilder> write) => cores.Add((name, Blob((b, t) => write(b))));
			for (byte code = 0x02; code <= 0x0D; code++) {
				byte typeCode = code;
				int size = code <= 0x05 && code != 0x03 ? 1 : code <= 0x07 ? 2 : code <= 0x09 || code == 0x0C ? 4 : 8;
				var value = Enumerable.Range(0, size).Select(i => i == 0 ? (byte)1 : (byte)0).ToArray();
				Add($"{code:X2}", b => { b.WriteByte(typeCode); b.WriteBytes(value); });
				// The types after a floating point value are ignored
				foreach (var token in tokens)
					Add($"{code:X2} {token.Key}", b => { b.WriteByte(typeCode); b.WriteBytes(value); b.WriteCompressedInteger(token.Value); });
			}
			Add("String", b => { b.WriteByte(0x0E); b.WriteUTF16("text"); });
			Add("String null", b => { b.WriteByte(0x0E); b.WriteByte(0xFF); });
			Add("Object", b => b.WriteByte(0x1C));
			foreach (var typeCode in new[] { ValueType, Class }) {
				foreach (var token in tokens) {
					// The number of bytes of a Decimal, a DateTime and a value that is neither
					foreach (int size in new[] { 0, 3, 8, 13 })
						Add($"{typeCode:X2} {token.Key} {size}", b => { b.WriteByte(typeCode); b.WriteCompressedInteger(token.Value); b.WriteBytes(new byte[size]); });
				}
			}
			var modifier = Blob((b, t) => { b.WriteByte(CModOpt); b.WriteCompressedInteger(t["MyStruct"]); });
			var prefixes = new[] {
				new byte[0], modifier, new byte[] { Ptr }, new byte[] { ByRef }, new byte[] { Ptr, Ptr },
				modifier.Concat(new byte[] { Ptr }).ToArray(), new byte[] { Ptr }.Concat(modifier).ToArray(),
			};
			var constants = prefixes.SelectMany((prefix, i) => cores.Select(a => ($"{i} {a.Item1}", prefix.Concat(a.Item2).ToArray()))).ToArray();

			Read(compiled.Value.Image, "Method", (module, read) => {
				// Only a Decimal or a DateTime without a valid value can't be read
				Assert.InRange(read.Count, constants.Length * 9 / 10, constants.Length);
				// Throws if there's a writer error
				var written = RoundTrip.WriteWithPortablePdb(module, preserveMetadata: true);
				using (var writtenModule = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
					var readAgain = writtenModule.Find("Code", isReflectionName: true)!.FindMethod("Method")!.Body!.PdbMethod!.Scope!.Constants.ToDictionary(a => a.Name);
					Assert.Equal(read.Count, readAgain.Count);
					foreach (var kv in read) {
						Assert.True(kv.Value.Type is not null, kv.Key);
						Assert.Equal($"{kv.Key}: {kv.Value.Type!.FullName}", $"{kv.Key}: {readAgain[kv.Key].Type?.FullName}");
						// A Windows PDB stores the value of a byte enum as an Int16, and the writer converts it to a byte
						var value = kv.Value.Value is short number && kv.Value.Type.FullName.Contains("ByteEnum") ? (byte)number : kv.Value.Value;
						Assert.True(Equals(value, readAgain[kv.Key].Value) || (value is byte[] bytes && bytes.SequenceEqual((byte[])readAgain[kv.Key].Value!)), kv.Key);
					}
				}
			}, constants);
		}

		// A primitive value followed by a type is an enum constant. If the type can't be read, the constant has
		// the value and no type.
		[Fact]
		public void EnumConstantsWithUnusualTypes() {
			var constants = Read(
				("CoreLibraryType", Blob((b, t) => { b.WriteByte(I4); b.WriteInt32(1); b.WriteCompressedInteger(t["Int32"]); })),
				("TypeNotInTheModule", Blob((b, t) => { b.WriteByte(I4); b.WriteInt32(2); b.WriteCompressedInteger((999 << 2) | 1); })),
				("InvalidCompressedToken", Blob((b, t) => { b.WriteByte(I4); b.WriteInt32(3); b.WriteByte(0xFF); })),
				ValidConstant());

			Assert.Equal(ElementType.I4, constants["CoreLibraryType"].Type!.ElementType);
			Assert.Equal(1, constants["CoreLibraryType"].Value);
			Assert.Null(constants["TypeNotInTheModule"].Type);
			Assert.Equal(2, constants["TypeNotInTheModule"].Value);
			Assert.Null(constants["InvalidCompressedToken"].Type);
			Assert.Equal(3, constants["InvalidCompressedToken"].Value);
			AssertIsValid(constants);
		}

		// The type of a constant can be a TypeSpec. If the signature of the TypeSpec can't be read, the constant is
		// read like before there was an invalid type (see TypeSig.IsInvalid): an enum constant has no type (null,
		// the writer then uses the type of the value), and a class or value type constant has the TypeSpec as its type.
		[Fact]
		public void TypeSpecWhoseSignatureCanNotBeReadIsNotTheTypeOfAConstant() {
			// The signature of the TypeSpec of the second generic parameter (MVAR 1) is the blob 02 1E 01:
			// change MVAR to an element type that doesn't exist
			var image = (byte[])compiled.Value.Image.Clone();
			var positions = Enumerable.Range(0, image.Length - 2).Where(i => image[i] == 2 && image[i + 1] == 0x1E && image[i + 2] == 1).ToArray();
			int position = Assert.Single(positions);
			image[position + 1] = 0x7E;

			Read(image, "Generic", (module, constants) => {
				var typeSpec = Assert.IsType<TypeSpec>(module.ResolveToken(0x1B000000 + (uint)(types.Value["!!1"] >> 2)), exactMatch: false);
				Assert.True(typeSpec.TypeSig.IsInvalid);

				Assert.Null(constants["Enum"].Type);
				Assert.Equal(1, constants["Enum"].Value);
				Assert.Same(typeSpec, Assert.IsType<ValueTypeSig>(constants["Struct"].Type).TypeDefOrRef);
				Assert.Same(typeSpec, Assert.IsType<ClassSig>(constants["Class"].Type).TypeDefOrRef);
				AssertIsValid(constants);
			},
			("Enum", Blob((b, t) => { b.WriteByte(I4); b.WriteInt32(1); b.WriteCompressedInteger(t["!!1"]); })),
			("Struct", Blob((b, t) => { b.WriteByte(ValueType); b.WriteCompressedInteger(t["!!1"]); })),
			("Class", Blob((b, t) => { b.WriteByte(Class); b.WriteCompressedInteger(t["!!1"]); })),
			ValidConstant());
		}

		// Custom modifiers can be nested, but not deeper than dnlib's recursion limit (100)
		[Theory]
		[InlineData(98, true)]
		[InlineData(100, false)]
		public void ConstantWithTooManyCustomModifiersIsIgnored(int modifiers, bool valid) {
			var constants = Read(
				("Modified", Blob((b, t) => {
					for (int i = 0; i < modifiers; i++) {
						b.WriteByte(CModOpt);
						b.WriteCompressedInteger(t["Int32"]);
					}
					b.WriteByte(I4);
					b.WriteInt32(9);
				})),
				ValidConstant());

			if (valid) {
				Assert.Equal(9, constants["Modified"].Value);
				var type = constants["Modified"].Type;
				int count = 0;
				for (; type is CModOptSig modOpt; type = modOpt.Next)
					count++;
				Assert.Equal(modifiers, count);
				Assert.Equal(ElementType.I4, type!.ElementType);
			}
			else
				Assert.False(constants.ContainsKey("Modified"));
			AssertIsValid(constants);
		}

		// A constant whose type is a generic parameter of the method (only possible in IL, C# has no such
		// constants) has no value. Its type is the method's generic parameter, so the writer knows if it's a
		// value type.
		// Fixed in this commit: the TypeSpec of the type was read without the method, and the type had no
		// generic parameter. The writer then wrote a constant of a struct type parameter as a class.
		[Fact]
		public void ConstantsWhoseTypesAreGenericParametersOfTheMethod() {
			Read("Generic", (module, constants) => {
				var method = module.Find("Code", isReflectionName: true)!.FindMethod("Generic")!;
				var structType = Assert.IsType<GenericMVar>(constants["Struct"].Type);
				Assert.Same(method.GenericParameters[0], structType.GenericParam);
				Assert.Null(constants["Struct"].Value);
				var classType = Assert.IsType<GenericMVar>(constants["Class"].Type);
				Assert.Same(method.GenericParameters[1], classType.GenericParam);
				Assert.Null(constants["Class"].Value);

				var written = RoundTrip.WriteWithPortablePdb(module, preserveMetadata: true);
				using (var writtenModule = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
					var writtenConstants = writtenModule.Find("Code", isReflectionName: true)!.FindMethod("Generic")!.Body!.PdbMethod!.Scope!.Constants;
					Assert.Equal(new[] { "Struct: TStruct", "Class: TClass" }, writtenConstants.Select(a => $"{a.Name}: {a.Type!.FullName}"));
				}
				using (var provider = MetadataReaderProvider.FromPortablePdbImage(ImmutableArray.Create(written.Pdb))) {
					var reader = provider.GetMetadataReader();
					// The first byte of the blobs: VALUETYPE and CLASS
					Assert.Equal(new byte[] { ValueType, Class }, reader.LocalConstants.Select(a => reader.GetBlobBytes(reader.GetLocalConstant(a).Signature)[0]));
				}
			},
				("Struct", Blob((b, t) => { b.WriteByte(ValueType); b.WriteCompressedInteger(t["!!0"]); })),
				("Class", Blob((b, t) => { b.WriteByte(Class); b.WriteCompressedInteger(t["!!1"]); })));
		}
	}
}
