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

public static class Code {
	public static object Method(decimal d, System.DateTime t, MyStruct s) {
		return typeof(int);
	}
}
";

		static readonly Lazy<CompiledAssembly> compiled = new Lazy<CompiledAssembly>(() =>
			CSharpCompiler.Compile(Source, new CSharpCompilerOptions { AssemblyName = "ConstantBlobs", PdbKind = PdbKind.Portable }));

		// The element types of the blob
		const byte I4 = 0x08, Ptr = 0x0F, ByRef = 0x10, ValueType = 0x11, CModOpt = 0x20;

		// Coded TypeDefOrRef tokens of types of the module: Decimal, DateTime, Int32 (TypeRefs), MyStruct (a TypeDef)
		static readonly Lazy<Dictionary<string, int>> types = new Lazy<Dictionary<string, int>>(() => {
			using (var peReader = new PEReader(ImmutableArray.Create(compiled.Value.Image))) {
				var metadata = peReader.GetMetadataReader();
				var result = new Dictionary<string, int>();
				foreach (var handle in metadata.TypeReferences)
					result[metadata.GetString(metadata.GetTypeReference(handle).Name)] = (MetadataTokens.GetRowNumber(handle) << 2) | 1;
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
			var image = compiled.Value.Image;
			var builder = new MetadataBuilder();
			ImmutableArray<int> moduleRowCounts;
			using (var peReader = new PEReader(ImmutableArray.Create(image))) {
				var metadata = peReader.GetMetadataReader();
				moduleRowCounts = Enumerable.Range(0, MetadataTokens.TableCount).Select(a => metadata.GetTableRowCount((TableIndex)a)).ToImmutableArray();
				var method = metadata.MethodDefinitions.Single(a => metadata.GetString(metadata.GetMethodDefinition(a).Name) == "Method");
				builder.AddLocalScope(method, default, MetadataTokens.LocalVariableHandle(1), MetadataTokens.LocalConstantHandle(1), 0, 1);
				foreach (var (name, blob) in constants)
					builder.AddLocalConstant(builder.GetOrAddString(name), builder.GetOrAddBlob(blob));
			}

			// dnlib only uses a PDB that has the ID that's stored in the PE file
			BlobContentId pdbId;
			using (var originalPdb = MetadataReaderProvider.FromPortablePdbImage(ImmutableArray.Create(compiled.Value.Pdb)))
				pdbId = new BlobContentId(originalPdb.GetMetadataReader().DebugMetadataHeader!.Id);
			var pdbBuilder = new PortablePdbBuilder(builder, moduleRowCounts, entryPoint: default, idProvider: _ => pdbId);
			var pdb = new BlobBuilder();
			pdbBuilder.Serialize(pdb);

			using (var module = RoundTrip.LoadWithPdb(image, pdb.ToArray())) {
				var scope = module.Find("Code", isReflectionName: true)!.FindMethod("Method")!.Body!.PdbMethod!.Scope!;
				return scope.Constants.ToDictionary(a => a.Name!);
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
	}
}
