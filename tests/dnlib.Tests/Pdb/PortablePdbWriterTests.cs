// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.InteropServices;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;
using SequencePoint = dnlib.DotNet.Pdb.SequencePoint;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// Changes debug info with dnlib's API, writes a portable PDB and checks the file. The file is read with
	/// System.Reflection.Metadata (SRM), which is also what the C# compiler and the debuggers use.
	/// </summary>
	public class PortablePdbWriterTests {
		static MetadataReaderProvider OpenWithSrm(byte[] pdb) => MetadataReaderProvider.FromPortablePdbImage(ImmutableArray.Create(pdb));

		// Changes the module that DebugInfoSource creates and writes it. The methods keep their tokens.
		static CompiledAssembly ChangeAndWrite(Action<ModuleDefMD> change, Action<ModuleWriterOptions>? changeOptions = null) {
			using var module = DebugInfoSource.Load();
			change(module);
			return RoundTrip.WriteWithPortablePdb(module, preserveMetadata: true, changeOptions);
		}

		static uint GetMethodRid(string methodName) {
			using var module = DebugInfoSource.Load();
			return DebugInfoSource.GetMethod(module, methodName).Rid;
		}

		// Fixed in 155e7de3: the MethodDebugInformation table was empty if no method had sequence points. That's
		// valid, but many readers then don't read the scopes and locals.
		[Fact]
		public void EveryMethodHasADebugInformationRowIfThereAreNoSequencePoints() {
			int methodCount = 0;
			var written = ChangeAndWrite(module => {
				foreach (var method in module.GetTypes().SelectMany(a => a.Methods)) {
					methodCount++;
					method.Body!.ClearSequencePoints();
				}
			});

			using (var pdb = OpenWithSrm(written.Pdb!)) {
				var reader = pdb.GetMetadataReader();
				Assert.Equal(methodCount, reader.MethodDebugInformation.Count);
				Assert.All(reader.MethodDebugInformation, a => Assert.True(reader.GetMethodDebugInformation(a).SequencePointsBlob.IsNil));
			}
			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!))
				Assert.Equal("sum", DebugInfoSource.GetRootScope(module, "Sum").Variables.Single().Name);
		}

		// Fixed in 2f77c12f: a sequence point with no width (same start and end) was written as the two zeros
		// that mean "hidden sequence point", so the statement's line was lost. Microsoft's PDB converter writes
		// the whole line if the column is 0 (C++/CLI does that), and one column else.
		[Fact]
		public void SequencePointWithoutWidthIsNotWrittenAsAHiddenOne() {
			var written = ChangeAndWrite(module => {
				var sequencePoints = DebugInfoSource.GetMethod(module, "Sum").Body!.GetSequencePointOfEveryInstruction().OfType<SequencePoint>().ToList();
				SetPosition(sequencePoints[0], line: 20, column: 0);
				SetPosition(sequencePoints[1], line: 21, column: 7);
			});

			using (var pdb = OpenWithSrm(written.Pdb!)) {
				var reader = pdb.GetMetadataReader();
				var debugInformation = reader.GetMethodDebugInformation(MetadataTokens.MethodDebugInformationHandle((int)GetMethodRid("Sum")));
				var sequencePoints = debugInformation.GetSequencePoints().ToList();

				Assert.False(sequencePoints[0].IsHidden);
				Assert.Equal((20, 0, 20, 0xFFFE), (sequencePoints[0].StartLine, sequencePoints[0].StartColumn, sequencePoints[0].EndLine, sequencePoints[0].EndColumn));
				Assert.False(sequencePoints[1].IsHidden);
				Assert.Equal((21, 7, 21, 8), (sequencePoints[1].StartLine, sequencePoints[1].StartColumn, sequencePoints[1].EndLine, sequencePoints[1].EndColumn));
			}
		}

		// A sequence point that a portable PDB can't store is an error: a line or column that's negative or too
		// big, or an end before the start. If the error is ignored, the values are changed to valid ones like
		// Microsoft's PDB converter does it.
		// Fixed in f712362a: too big lines became 0xFEEFED, the biggest line that System.Reflection.Metadata before
		// .NET 12 reads. They're now the biggest valid line, so the written file is read with dnlib.
		[Theory]
		[InlineData(-1, 5, 10, 6, 0, 5, 10, 6)]                             // negative line
		[InlineData(10, -3, 11, -1, 10, 0, 11, 0)]                          // negative columns
		[InlineData(10, 5, 9, 6, 10, 5, 10, 6)]                             // ends on an earlier line
		[InlineData(10, 9, 10, 4, 10, 9, 10, 10)]                           // ends at an earlier column
		[InlineData(10, 5, 0xFEEFEE, 6, 10, 5, 0xFEEFED, 6)]                // the end line is the "hidden" line
		[InlineData(0x20000000, 1, 0x20000001, 2, 0x1FFFFFFF, 1, 0x1FFFFFFF, 2)]    // lines are too big
		[InlineData(10, 0x10000, 11, 0x20000, 10, 0xFFFE, 11, 0xFFFE)]      // columns are too big
		[InlineData(10, 0x10000, 10, 0x20000, 10, 0xFFFD, 10, 0xFFFE)]      // and nothing is left of its width
		public void InvalidSequencePointIsAnErrorAndIsWrittenWithValidValues(int startLine, int startColumn, int endLine, int endColumn,
				int writtenStartLine, int writtenStartColumn, int writtenEndLine, int writtenEndColumn) {
			void Change(ModuleDefMD module) {
				var sequencePoint = DebugInfoSource.GetMethod(module, "Sum").Body!.GetSequencePointOfEveryInstruction().OfType<SequencePoint>().First();
				sequencePoint.StartLine = startLine;
				sequencePoint.StartColumn = startColumn;
				sequencePoint.EndLine = endLine;
				sequencePoint.EndColumn = endColumn;
			}

			var exception = Assert.Throws<ModuleWriterException>(() => ChangeAndWrite(Change));
			Assert.Contains("Invalid sequence point", exception.Message, StringComparison.Ordinal);

			var written = ChangeAndWrite(Change, options => options.Logger = DummyLogger.NoThrowInstance);
			AssertFirstSequencePointOfSum(written, writtenStartLine, writtenStartColumn, writtenEndLine, writtenEndColumn);
		}

		static void AssertFirstSequencePointOfSum(CompiledAssembly written, int startLine, int startColumn, int endLine, int endColumn) {
			using var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!);
			var sequencePoint = DebugInfoSource.GetMethod(module, "Sum").Body!.GetSequencePointOfEveryInstruction().OfType<SequencePoint>().First();

			Assert.Equal((startLine, startColumn, endLine, endColumn),
				(sequencePoint.StartLine, sequencePoint.StartColumn, sequencePoint.EndLine, sequencePoint.EndColumn));
		}

		// Fixed in this commit: column 0xFFFF is valid, but System.Reflection.Metadata before .NET 12 then reads no sequence point of
		// the method. It's written as 0xFFFE, like Roslyn does it.
		[Theory]
		[InlineData(10, 5, 10, 0xFFFF, 10, 5, 10, 0xFFFE)]
		[InlineData(10, 0xFFFF, 11, 2, 10, 0xFFFE, 11, 2)]
		[InlineData(10, 0xFFFE, 10, 0xFFFF, 10, 0xFFFD, 10, 0xFFFE)]
		[InlineData(10, 0xFFFF, 10, 0xFFFF, 10, 0xFFFD, 10, 0xFFFE)]
		public void ColumnFFFFIsWrittenAsFFFE(int startLine, int startColumn, int endLine, int endColumn,
				int writtenStartLine, int writtenStartColumn, int writtenEndLine, int writtenEndColumn) {
			var written = ChangeAndWrite(module => {
				var sequencePoint = DebugInfoSource.GetMethod(module, "Sum").Body!.GetSequencePointOfEveryInstruction().OfType<SequencePoint>().First();
				(sequencePoint.StartLine, sequencePoint.StartColumn, sequencePoint.EndLine, sequencePoint.EndColumn) = (startLine, startColumn, endLine, endColumn);
			});
			AssertFirstSequencePointOfSum(written, writtenStartLine, writtenStartColumn, writtenEndLine, writtenEndColumn);
		}

		// The biggest lines and columns, and the lines next to the "hidden" line, are written as they are
		[Theory]
		[InlineData(0x1FFFFFFE, 0xFFFE, 0x1FFFFFFF, 0xFFFE)]
		[InlineData(0x1FFFFFFF, 0xFFFD, 0x1FFFFFFF, 0xFFFE)]
		[InlineData(0xFEEFED, 0, 0xFEEFEF, 0)]
		[InlineData(0xFEEFEF, 1, 0xFEEFEF, 2)]
		[InlineData(0, 0, 0, 1)]
		public void SequencePointWithTheBiggestOrSmallestValuesIsWritten(int startLine, int startColumn, int endLine, int endColumn) {
			var written = ChangeAndWrite(module => {
				// Only the first sequence point is kept: a start line is written as the difference to the last
				// one, and that's a smaller number (see the next test)
				var body = DebugInfoSource.GetMethod(module, "Sum").Body!;
				var sequencePoint = body.GetSequencePointOfEveryInstruction().OfType<SequencePoint>().First();
				foreach (var instruction in body.Instructions.Where(a => body.GetSequencePoint(a) != sequencePoint))
					body.SetSequencePoint(instruction, null);
				sequencePoint.StartLine = startLine;
				sequencePoint.StartColumn = startColumn;
				sequencePoint.EndLine = endLine;
				sequencePoint.EndColumn = endColumn;
			});

			AssertFirstSequencePointOfSum(written, startLine, startColumn, endLine, endColumn);
		}

		// A start line is stored as the difference to the start line of the sequence point before it, a signed
		// number of 29 bits. Two valid lines can be further apart: that's an error, and if it's ignored, the
		// second sequence point is written as a hidden one.
		[Fact]
		public void StartLineThatIsTooFarFromTheLastOneIsAnErrorAndIsWrittenAsAHiddenSequencePoint() {
			static void Change(ModuleDefMD module) {
				var sequencePoints = DebugInfoSource.GetMethod(module, "Sum").Body!.GetSequencePointOfEveryInstruction().OfType<SequencePoint>().ToList();
				SetPosition(sequencePoints[0], line: 1, column: 1);
				sequencePoints[0].EndColumn = 2;
				SetPosition(sequencePoints[1], line: 0x10000001, column: 1);
				sequencePoints[1].EndColumn = 2;
				SetPosition(sequencePoints[2], line: 0x10000000, column: 1);
				sequencePoints[2].EndColumn = 2;
			}

			var exception = Assert.Throws<ModuleWriterException>(() => ChangeAndWrite(Change));
			Assert.Contains("can't be encoded", exception.Message, StringComparison.Ordinal);

			var written = ChangeAndWrite(Change, options => options.Logger = DummyLogger.NoThrowInstance);
			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				var sequencePoints = DebugInfoSource.GetMethod(module, "Sum").Body!.GetSequencePointOfEveryInstruction().OfType<SequencePoint>().ToList();

				Assert.Equal(1, sequencePoints[0].StartLine);
				Assert.Equal(0xFEEFEE, sequencePoints[1].StartLine);
				// 0x0FFFFFFF lines after the first one: the biggest difference
				Assert.Equal(0x10000000, sequencePoints[2].StartLine);
			}
		}

		static void SetPosition(SequencePoint sequencePoint, int line, int column) {
			sequencePoint.StartLine = line;
			sequencePoint.EndLine = line;
			sequencePoint.StartColumn = column;
			sequencePoint.EndColumn = column;
		}

		// Writes the PDB with a changed document (there's only one) and returns the PDB file
		static byte[] WriteWithChangedDocument(Action<PdbDocument> change) =>
			ChangeAndWrite(module => change(module.PdbState!.Documents.Single())).Pdb!;

		// Fixed in 255b9f7b: a name is stored as its parts and the separator between them. The writer used the
		// separator of the OS it ran on, so the file depended on the OS. Now it does what SRM does: '/' unless
		// the name has more '\'.
		[Theory]
		[InlineData(@"C:\src\project\File.cs", '\\')]
		[InlineData("/src/project/File.cs", '/')]
		[InlineData(@"C:\src/project/sub/File.cs", '/')]
		[InlineData(@"\\server\share/File.cs", '\\')]
		[InlineData("File.cs", '/')]
		public void DocumentNameIsSplitAtTheSeparatorItUsesMost(string name, char separator) {
			var writtenPdb = WriteWithChangedDocument(document => document.Url = name);

			using (var pdb = OpenWithSrm(writtenPdb)) {
				var reader = pdb.GetMetadataReader();
				var document = reader.GetDocument(reader.Documents.Single());
				Assert.Equal(name, reader.GetString(document.Name));
				Assert.Equal((byte)separator, reader.GetBlobBytes(document.Name)[0]);
			}
		}

		// Fixed in 1b491f3a: an all-zero GUID was added to the #GUID heap. The compiler writes "no GUID".
		[Fact]
		public void DocumentWithoutLanguageAndHashHasNoGuids() {
			var writtenPdb = WriteWithChangedDocument(document => {
				document.Language = Guid.Empty;
				document.CheckSumAlgorithmId = Guid.Empty;
				document.CheckSum = Array.Empty<byte>();
			});

			using (var pdb = OpenWithSrm(writtenPdb)) {
				var reader = pdb.GetMetadataReader();
				var document = reader.GetDocument(reader.Documents.Single());
				Assert.True(document.Language.IsNil);
				Assert.True(document.HashAlgorithm.IsNil);
				Assert.True(document.Hash.IsNil);
			}
		}

		// Fixed in 2f20e7b3: half of a surrogate pair isn't valid UTF-16. The compiler writes it as if it were a
		// normal character (3 bytes), dnlib wrote U+FFFD (replacement character).
		[Fact]
		public void HalfASurrogatePairInADocumentNameIsKept() {
			var writtenPdb = WriteWithChangedDocument(document => document.Url = "half\uD800pair.cs");

			var expectedBytes = Encoding.ASCII.GetBytes("half").Concat(new byte[] { 0xED, 0xA0, 0x80 }).Concat(Encoding.ASCII.GetBytes("pair.cs")).ToArray();
			Assert.True(Contains(writtenPdb, expectedBytes));
		}

		// The other chars of a name with half a surrogate pair are UTF-8: 2 or 3 bytes, and 4 for a surrogate pair
		[Fact]
		public void NameWithHalfASurrogatePairIsUtf8() {
			var writtenPdb = WriteWithChangedDocument(document => document.Url = "\u00e9\u4e2d\U0001F600\uD800.cs");

			var expectedBytes = new byte[] { 0xC3, 0xA9, 0xE4, 0xB8, 0xAD, 0xF0, 0x9F, 0x98, 0x80, 0xED, 0xA0, 0x80, (byte)'.', (byte)'c', (byte)'s' };
			Assert.True(Contains(writtenPdb, expectedBytes));
		}

		static bool Contains(byte[] data, byte[] part) {
			for (int i = 0; i + part.Length <= data.Length; i++) {
				if (data.Skip(i).Take(part.Length).SequenceEqual(part))
					return true;
			}
			return false;
		}

		// Gets the data of the only custom debug info of a local variable
		static byte[] GetCustomDebugInfoOfLocal(MetadataReader reader, string localName) {
			var local = reader.LocalVariables.Single(a => reader.GetString(reader.GetLocalVariable(a).Name) == localName);
			var customDebugInfo = reader.GetCustomDebugInformation(reader.GetCustomDebugInformation(local).Single());
			return reader.GetBlobBytes(customDebugInfo.Value);
		}

		// Fixed in bb93b4b6 and 390e1244: flags at the end that are false aren't written, but one byte always is:
		// the compiler's reader can't use empty data.
		[Theory]
		[InlineData(new[] { true }, new byte[] { 0x01 })]
		[InlineData(new[] { false, true, false, false, false, false, false, false, true }, new byte[] { 0x02, 0x01 })]
		[InlineData(new[] { true, false, false, false, false, false, false, false, false, false }, new byte[] { 0x01 })]
		[InlineData(new[] { false, false, false }, new byte[] { 0x00 })]
		[InlineData(new bool[0], new byte[] { 0x00 })]
		public void DynamicFlagsAreWrittenWithoutFalseFlagsAtTheEnd(bool[] flags, byte[] expectedData) {
			var written = ChangeAndWrite(module => {
				var local = DebugInfoSource.GetLocal(module, "SpecialLocals", "anything");
				((PdbDynamicLocalVariablesCustomDebugInfo)local.CustomDebugInfos.Single()).Flags = flags;
			});

			using var pdb = OpenWithSrm(written.Pdb!);
			Assert.Equal(expectedData, GetCustomDebugInfoOfLocal(pdb.GetMetadataReader(), "anything"));
		}

		// Fixed in 9ebc3145: a null name was a writer error. The compiler writes an empty string for a tuple
		// element without a name.
		[Fact]
		public void TupleElementWithoutANameIsAnEmptyString() {
			var written = ChangeAndWrite(module => {
				var local = DebugInfoSource.GetLocal(module, "SpecialLocals", "pair");
				((PortablePdbTupleElementNamesCustomDebugInfo)local.CustomDebugInfos.Single()).Names[0] = null!;
			});

			using var pdb = OpenWithSrm(written.Pdb!);
			Assert.Equal(Encoding.ASCII.GetBytes("\0second\0"), GetCustomDebugInfoOfLocal(pdb.GetMetadataReader(), "pair"));
		}

		static byte[] GetConstantSignature(MetadataReader reader, string constantName) {
			var constant = reader.LocalConstants.Select(a => reader.GetLocalConstant(a)).Single(a => reader.GetString(a.Name) == constantName);
			return reader.GetBlobBytes(constant.Signature);
		}

		// Fixed in 0f11b68b: these constants can't be created with C#, but a Windows PDB can have them. The
		// file format only allows a few types at the start of a constant's signature. The compiler writes the
		// other types as "class" + a TypeSpec, dnlib wrote them like in other signatures and nothing could read
		// them.
		[Fact]
		public void PointerConstantIsWrittenAsATypeSpec() {
			var written = ChangeAndWrite(module => {
				var pointerType = new PtrSig(module.CorLibTypes.Int32);
				DebugInfoSource.GetRootScope(module, "Sum").Constants.Add(new PdbConstant("NoPointer", pointerType, null));
			});

			using (var pdb = OpenWithSrm(written.Pdb!)) {
				var signature = GetConstantSignature(pdb.GetMetadataReader(), "NoPointer");
				Assert.Equal((byte)ElementType.Class, signature[0]);
				// The rest is the compressed TypeSpec token and no value (it's null)
				unsafe {
					fixed (byte* p = signature) {
						var blobReader = new BlobReader(p + 1, signature.Length - 1);
						Assert.Equal(HandleKind.TypeSpecification, blobReader.ReadTypeHandle().Kind);
						Assert.Equal(0, blobReader.RemainingBytes);
					}
				}
			}
			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				var constant = DebugInfoSource.GetRootScope(module, "Sum").Constants.Single(a => a.Name == "NoPointer");
				Assert.Equal("System.Int32*", constant.Type!.FullName);
				Assert.Null(constant.Value);
			}
		}

		// Fixed in 0f11b68b: like the compiler, a native int constant is written as the type of its value
		[Fact]
		public void NativeIntConstantIsWrittenAsItsValuesType() {
			var written = ChangeAndWrite(module =>
				DebugInfoSource.GetRootScope(module, "Sum").Constants.Add(new PdbConstant("Native", module.CorLibTypes.IntPtr, 0x12345678)));

			using var pdb = OpenWithSrm(written.Pdb!);
			var signature = GetConstantSignature(pdb.GetMetadataReader(), "Native");
			Assert.Equal(new byte[] { (byte)ElementType.I4, 0x78, 0x56, 0x34, 0x12 }, signature);
		}

		const string EnumLibrarySource = @"
public enum SmallEnum : byte { Zero, One, Two, Three }
public enum SignedEnum : sbyte { MinusTwo = -2 }
public enum BoolEnum : byte { }
public enum CharEnum : ushort { }
";

		// The enums above. C# has no bool and char enums, but IL has: their underlying types are changed.
		static ModuleDefMD LoadEnumLibrary() {
			var module = ModuleDefMD.Load(CSharpCompiler.Compile(EnumLibrarySource, new CSharpCompilerOptions { AssemblyName = "EnumLibrary" }).Image);
			SetUnderlyingType(module, "BoolEnum", module.CorLibTypes.Boolean);
			SetUnderlyingType(module, "CharEnum", module.CorLibTypes.Char);
			return module;
		}

		static void SetUnderlyingType(ModuleDef module, string enumName, TypeSig underlyingType) {
			// The type of an enum's only instance field
			var valueField = module.Find(enumName, isReflectionName: true)!.Fields.Single(a => !a.IsStatic);
			valueField.FieldSig.Type = underlyingType;
		}

		// An assembly resolver that only knows one assembly
		sealed class OneAssemblyResolver : IAssemblyResolver {
			readonly AssemblyDef assembly;
			public OneAssemblyResolver(AssemblyDef assembly) => this.assembly = assembly;
			public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) =>
				assembly?.Name == this.assembly.Name ? this.assembly : null;
		}

		// A Windows PDB stores a Boolean, Char, SByte or Byte constant as a 16-bit number, and that's what the
		// constant's value is if dnlib can't know that its type is an enum: the enum is in another assembly, and
		// no other assemblies are read when a PDB is read. The portable PDB writer knows the enum's underlying
		// type if it finds the assembly. The compiler writes the underlying type, the value and the enum type.
		[Theory]
		[InlineData("SmallEnum", (short)3, new byte[] { (byte)ElementType.U1, 3 })]
		[InlineData("SignedEnum", (short)-2, new byte[] { (byte)ElementType.I1, 0xFE })]
		[InlineData("BoolEnum", (short)1, new byte[] { (byte)ElementType.Boolean, 1 })]
		[InlineData("CharEnum", (ushort)'x', new byte[] { (byte)ElementType.Char, (byte)'x', 0 })]
		public void EnumConstantWithA16BitValueIsWrittenAsItsUnderlyingType(string enumName, object valueInWindowsPdb, byte[] expectedStart) {
			using var library = LoadEnumLibrary();
			var written = ChangeAndWrite(module => {
				module.Context = new ModuleContext(new OneAssemblyResolver(library.Assembly!));
				module.Context.Resolver = new Resolver(module.Context.AssemblyResolver);
				var enumType = new TypeRefUser(module, string.Empty, enumName, library.Assembly.ToAssemblyRef());
				DebugInfoSource.GetRootScope(module, "Sum").Constants.Add(new PdbConstant("EnumConstant", new ValueTypeSig(enumType), valueInWindowsPdb));
			});

			using var pdb = OpenWithSrm(written.Pdb!);
			var signature = GetConstantSignature(pdb.GetMetadataReader(), "EnumConstant");
			Assert.Equal(expectedStart, signature.Take(expectedStart.Length));
			// The rest is the compressed token of the enum type (1 or 2 bytes)
			unsafe {
				fixed (byte* p = signature) {
					var blobReader = new BlobReader(p + expectedStart.Length, signature.Length - expectedStart.Length);
					Assert.Equal(HandleKind.TypeReference, blobReader.ReadTypeHandle().Kind);
					Assert.Equal(0, blobReader.RemainingBytes);
				}
			}
		}

		// Fixed in this commit: there was no warning, but a debugger ignores such a constant and the constants after it
		[Fact]
		public void NewEnumConstantWithAValueOfAnotherTypeIsAWarning() {
			static PdbConstant Add(ModuleDefMD module, object value) {
				var type = new TypeDefUser("NewEnum", module.CorLibTypes.GetTypeRef("System", "Enum")) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed };
				type.Fields.Add(new FieldDefUser("value__", new FieldSig(module.CorLibTypes.Int32), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName));
				module.Types.Add(type);
				var constant = new PdbConstant("EnumConstant", new ValueTypeSig(type), value);
				DebugInfoSource.GetRootScope(module, "Sum").Constants.Add(constant);
				return constant;
			}
			const string expected = "PDB constant 'EnumConstant': The type of the value is I8, but the underlying type of the enum is I4";
			var warnings = new List<string>();
			var written = ChangeAndWrite(module => Add(module, 5L), options => options.Logger = new WarningCollector(warnings));
			Assert.Contains(expected, Assert.Single(warnings), StringComparison.Ordinal);

			// The value is written, and nothing is reported if the constant was read from a file, unless it was changed
			using var writtenModule = RoundTrip.LoadWithPdb(written.Image, written.Pdb!);
			var constant = DebugInfoSource.GetRootScope(writtenModule, "Sum").Constants.Single(a => a.Name == "EnumConstant");
			Assert.Equal(5L, constant.Value);
			warnings.Clear();
			RoundTrip.WriteWithPortablePdb(writtenModule, changeOptions: options => options.Logger = new WarningCollector(warnings));
			Assert.Empty(warnings);
			constant.Value = 6L;
			RoundTrip.WriteWithPortablePdb(writtenModule, changeOptions: options => options.Logger = new WarningCollector(warnings));
			Assert.Contains(expected, Assert.Single(warnings), StringComparison.Ordinal);
		}

		// Added in this commit. Compilers don't write such a constant. A Windows PDB has the value 0, and a portable PDB has no value.
		[Theory]
		[InlineData(PdbFileKind.PortablePDB)]
		[InlineData(PdbFileKind.WindowsPDB)]
		public void NewPrimitiveConstantWithoutAValueIsAWarning(PdbFileKind pdbKind) {
			Assert.SkipUnless(pdbKind != PdbFileKind.WindowsPDB || RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "A Windows PDB can only be created on Windows");
			using var module = DebugInfoSource.Load();
			module.PdbState!.PdbFileKind = pdbKind;
			var constants = DebugInfoSource.GetRootScope(module, "Sum").Constants;
			var corLibTypes = module.CorLibTypes;
			constants.Add(new PdbConstant("Int", corLibTypes.Int32, null));
			constants.Add(new PdbConstant("Double", new CModOptSig(corLibTypes.Object.TypeDefOrRef, corLibTypes.Double), null));
			// These aren't primitive types, or have a value
			constants.Add(new PdbConstant("Object", corLibTypes.Object, null));
			constants.Add(new PdbConstant("String", corLibTypes.String, null));
			constants.Add(new PdbConstant("Array", new SZArraySig(corLibTypes.Int32), null));
			constants.Add(new PdbConstant("Value", corLibTypes.Int32, 0));
			constants.Add(new PdbConstant("NoType", null, null));

			var warnings = new List<string>();
			var written = RoundTrip.WriteWithPortablePdb(module, changeOptions: options => options.Logger = new WarningCollector(warnings));
			Assert.Equal(2, warnings.Count);
			Assert.Contains("PDB constant 'Int': The value is null, but the type is I4", warnings[0], StringComparison.Ordinal);
			Assert.Contains("PDB constant 'Double': The value is null, but the type is R8", warnings[1], StringComparison.Ordinal);

			// Nothing is reported if it was read from a file
			using var writtenModule = RoundTrip.LoadWithPdb(written.Image, written.Pdb!);
			warnings.Clear();
			RoundTrip.WriteWithPortablePdb(writtenModule, changeOptions: options => options.Logger = new WarningCollector(warnings));
			Assert.Empty(warnings);
		}

		// Fixed in 482ed58b: a constant from a Windows PDB can have no type (Microsoft's PDB converter writes
		// such constants). A portable PDB needs one, so the type of the value is written. Null is a null object.
		[Fact]
		public void ConstantWithoutATypeIsWrittenWithTheTypeOfItsValue() {
			var written = ChangeAndWrite(module => {
				var constants = DebugInfoSource.GetRootScope(module, "Sum").Constants;
				constants.Add(new PdbConstant("NoTypeNumber", null, 0x12345678));
				constants.Add(new PdbConstant("NoTypeText", null, "ab"));
				constants.Add(new PdbConstant("NoTypeNull", null, null));
			});

			using (var pdb = OpenWithSrm(written.Pdb!)) {
				var reader = pdb.GetMetadataReader();
				Assert.Equal(new byte[] { (byte)ElementType.I4, 0x78, 0x56, 0x34, 0x12 }, GetConstantSignature(reader, "NoTypeNumber"));
				Assert.Equal(new byte[] { (byte)ElementType.String, (byte)'a', 0, (byte)'b', 0 }, GetConstantSignature(reader, "NoTypeText"));
				Assert.Equal(new byte[] { (byte)ElementType.Object }, GetConstantSignature(reader, "NoTypeNull"));
			}
			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				var constants = DebugInfoSource.GetRootScope(module, "Sum").Constants.ToDictionary(a => a.Name);
				Assert.Equal(0x12345678, constants["NoTypeNumber"].Value);
				Assert.Equal(ElementType.I4, constants["NoTypeNumber"].Type!.ElementType);
				Assert.Equal("ab", constants["NoTypeText"].Value);
				Assert.Null(constants["NoTypeNull"].Value);
			}
		}

		// The scopes of a method are a tree. A scope that's in it twice (or a scope that contains itself, which
		// would never end) is an error, and so is a null scope. Each scope is written once if the error is ignored.
		[Theory]
		[InlineData("the root scope is in a scope", "PDB scope is used more than once")]
		[InlineData("a scope is in the root scope twice", "PDB scope is used more than once")]
		[InlineData("a scope is null", "PDB scope is null")]
		public void ScopeTreeThatIsNotATreeIsAnError(string change, string expectedError) {
			void Change(ModuleDefMD module) {
				var root = DebugInfoSource.GetRootScope(module, "Sum");
				var scope = new PdbScope { Start = root.Start, End = root.End };
				root.Scopes.Add(scope);
				switch (change) {
				case "the root scope is in a scope": scope.Scopes.Add(root); break;
				case "a scope is in the root scope twice": root.Scopes.Add(scope); break;
				case "a scope is null": root.Scopes.Add(null!); break;
				default: throw new ArgumentException(change);
				}
			}
			// The number of scopes in a scope, at any depth
			int CountScopes(PdbScope scope) => scope.Scopes.Sum(a => 1 + CountScopes(a));
			int originalScopeCount;
			using (var module = DebugInfoSource.Load())
				originalScopeCount = CountScopes(DebugInfoSource.GetRootScope(module, "Sum"));

			var exception = Assert.Throws<ModuleWriterException>(() => ChangeAndWrite(Change));
			Assert.Contains(expectedError, exception.Message, StringComparison.Ordinal);

			var written = ChangeAndWrite(Change, options => options.Logger = DummyLogger.NoThrowInstance);
			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!))
				Assert.Equal(originalScopeCount + 1, CountScopes(DebugInfoSource.GetRootScope(module, "Sum")));
		}

		// Fixed in this commit: a debugger uses the import scope of the innermost scope, so a new scope without one hid the
		// imports of its parent scope
		[Fact]
		public void ScopeWithoutAnImportScopeHasTheImportScopeOfItsParent() {
			var written = ChangeAndWrite(module => {
				var body = DebugInfoSource.GetMethod(module, "Sum").Body!;
				var root = body.PdbMethod!.Scope!;
				root.Scopes.Clear();
				var scope = new PdbScope { Start = body.Instructions[1], End = body.Instructions[4] };
				scope.Scopes.Add(new PdbScope { Start = body.Instructions[2], End = body.Instructions[3] });
				root.Scopes.Add(scope);
				root.Scopes.Add(new PdbScope { Start = body.Instructions[4], End = body.Instructions[5], ImportScope = new PdbImportScope() });
			});

			using var writtenModule = RoundTrip.LoadWithPdb(written.Image, written.Pdb!);
			var writtenRoot = DebugInfoSource.GetRootScope(writtenModule, "Sum");
			Assert.NotNull(writtenRoot.ImportScope);
			Assert.Equal(2, writtenRoot.Scopes.Count);
			Assert.Same(writtenRoot.ImportScope, writtenRoot.Scopes[0].ImportScope);
			Assert.Same(writtenRoot.ImportScope, Assert.Single(writtenRoot.Scopes[0].Scopes).ImportScope);
			Assert.NotSame(writtenRoot.ImportScope, writtenRoot.Scopes[1].ImportScope);
		}

		// Fixed in this commit: the scope was lost without a warning
		[Fact]
		public void ScopeWithoutAStartInstructionIsAWarning() {
			var warnings = new List<string>();
			void Add(PdbScope scope) => ChangeAndWrite(module => DebugInfoSource.GetRootScope(module, "Sum").Scopes.Add(scope), options => options.Logger = new WarningCollector(warnings));
			Add(new PdbScope());
			Assert.Empty(warnings);
			Add(new PdbScope { Constants = { new PdbConstant("Lost", null, 1) } });
			Assert.Contains("PdbScope.Start is null", Assert.Single(warnings), StringComparison.Ordinal);
		}

		sealed class WarningCollector : ILogger {
			readonly List<string> warnings;
			public WarningCollector(List<string> warnings) => this.warnings = warnings;
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				Assert.NotEqual(LoggerEvent.Error, loggerEvent);
				if (loggerEvent == LoggerEvent.Warning)
					warnings.Add(string.Format(CultureInfo.InvariantCulture, format, args));
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent > LoggerEvent.Warning;
		}

		// Custom debug info of a kind that dnlib doesn't know
		sealed class UnknownKindOfInfo : PdbCustomDebugInfo {
			public override PdbCustomDebugInfoKind Kind => (PdbCustomDebugInfoKind)12345;
			public override Guid Guid => Guid.Empty;
		}

		static void MakePdbInfoInvalid(ModuleDefMD module, string what) {
			var method = DebugInfoSource.GetMethod(module, "Sum");
			var instructions = method.Body!.Instructions;
			var root = DebugInfoSource.GetRootScope(module, "Sum");
			switch (what) {
			case "scope that ends before it starts":
				root.Scopes.Add(new PdbScope { Start = instructions[3], End = instructions[1] });
				break;
			case "import scopes that are each other's parent": {
				var first = new PdbImportScope();
				var second = new PdbImportScope { Parent = first };
				first.Parent = second;
				root.ImportScope = first;
				break;
			}
			case "document without a name":
				module.PdbState!.Documents.First().Url = null!;
				break;
			case "iterator method without the method it was created for":
				method.CustomDebugInfos.Add(new PdbIteratorMethodCustomDebugInfo(null!));
				break;
			case "custom debug info of an unknown kind":
				method.CustomDebugInfos.Add(new UnknownKindOfInfo());
				break;
			case "null instead of a custom debug info":
				method.CustomDebugInfos.Add(null!);
				break;
			case "sequence point without a document":
				DebugInfoSource.GetMethod(module, "NoLocals").Body!.GetSequencePointOfEveryInstruction().First(a => a is not null)!.Document = null!;
				break;
			case "null instead of a local":
				root.Variables.Add(null!);
				break;
			case "null instead of a constant":
				root.Constants.Add(null!);
				break;
			case "null instead of an import":
				root.ImportScope ??= new PdbImportScope();
				root.ImportScope.Imports.Add(null!);
				break;
			case "null instead of a metadata reference": {
				var info = new PdbCompilationMetadataReferencesCustomDebugInfo();
				info.References.Add(null!);
				module.CustomDebugInfos.Add(info);
				break;
			}
			case "null instead of a type's document": {
				var info = new PdbTypeDefinitionDocumentsDebugInfo();
				info.Documents.Add(null!);
				method.DeclaringType!.CustomDebugInfos.Add(info);
				break;
			}
			case "instruction without an opcode":
				instructions[1].OpCode = null!;
				break;
			case "local with a NUL byte in its name":
				root.Variables[0].Name = "na\0me";
				break;
			case "constant with a NUL byte in its name":
				root.Constants.Add(new PdbConstant("na\0me", module.CorLibTypes.Int32, 1));
				break;
			case "constant without a type whose value isn't a constant":
				root.Constants.Add(new PdbConstant("NoType", null, new object()));
				break;
			case "hoisted local scope with an instruction that isn't in the method": {
				var info = new PdbStateMachineHoistedLocalScopesCustomDebugInfo();
				info.Scopes.Add(new StateMachineHoistedLocalScope(dnlib.DotNet.Emit.OpCodes.Nop.ToInstruction(), instructions[1]));
				method.CustomDebugInfos.Add(info);
				break;
			}
			default:
				throw new ArgumentException(what);
			}
		}

		[Theory]
		[InlineData("scope that ends before it starts", "PDB scope's end instruction is before its start instruction")]
		[InlineData("import scopes that are each other's parent", "PdbImportScope has an infinite Parent loop")]
		[InlineData("document without a name", "Document name is null")]
		[InlineData("iterator method without the method it was created for", "KickoffMethod is null")]
		[InlineData("custom debug info of an unknown kind", "Unknown custom debug info")]
		[InlineData("null instead of a custom debug info", "Custom debug info is null")]
		[InlineData("sequence point without a document", "PDB document is null")]
		[InlineData("null instead of a local", "PDB local is null")]
		[InlineData("null instead of a constant", "PDB constant is null")]
		// Fixed in this commit: NullReferenceException
		[InlineData("null instead of an import", "PDB import is null")]
		[InlineData("null instead of a metadata reference", "Metadata reference is null")]
		[InlineData("null instead of a type's document", "PDB document is null")]
		// Fixed in this commit: NullReferenceException (also without a PDB). The instruction isn't written.
		[InlineData("instruction without an opcode", "Instruction has no opcode")]
		[InlineData("local with a NUL byte in its name", "String 'na\\0me' contains a NUL byte")]
		[InlineData("constant with a NUL byte in its name", "String 'na\\0me' contains a NUL byte")]
		[InlineData("constant without a type whose value isn't a constant", "PDB constant NoType has no type and its type can't be determined from its value")]
		[InlineData("hoisted local scope with an instruction that isn't in the method", "Couldn't find an instruction")]
		public void DebugInfoThatCanNotBeWrittenIsAnError(string what, string expectedError) {
			var exception = Assert.Throws<ModuleWriterException>(() => ChangeAndWrite(module => MakePdbInfoInvalid(module, what)));
			Assert.Contains(expectedError, exception.Message, StringComparison.Ordinal);

			// If the error is ignored, the PDB is written and can be read
			var written = ChangeAndWrite(module => MakePdbInfoInvalid(module, what), options => options.Logger = DummyLogger.NoThrowInstance);
			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!))
				Assert.Contains(DebugInfoSource.GetMethod(module, "Sum").Body!.GetSequencePointOfEveryInstruction(), a => a is not null);
			using var pdb = OpenWithSrm(written.Pdb!);
			Assert.True(pdb.GetMetadataReader().MethodDebugInformation.Count > 0);
		}

		// Fixed in this commit: a sequence point without a document is an error, and then none of the method's sequence
		// points were written. Now only that one is left out, like the Windows PDB writer does.
		[Fact]
		public void OnlyTheSequencePointWithoutADocumentIsLeftOut() {
			static string[] GetSequencePoints(ModuleDef module) =>
				[.. DebugInfoSource.GetMethod(module, "Sum").Body!.GetSequencePoints().Select(a => $"{a.Key.OpCode} {a.Value.StartLine}")];
			string[] expected;
			using (var module = DebugInfoSource.Load()) {
				var all = GetSequencePoints(module);
				Assert.True(all.Length >= 3);
				expected = [.. all.Where((a, i) => i != 1)];
			}

			var written = ChangeAndWrite(module => DebugInfoSource.GetMethod(module, "Sum").Body!.GetSequencePoints().ElementAt(1).Value.Document = null!,
				options => options.Logger = DummyLogger.NoThrowInstance);
			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!))
				Assert.Equal(expected, GetSequencePoints(module));
		}

		const string MembersSource = @"
public class Members {
	public int Field1, Field2;
	public int Property1 { get { return Field1; } }
	public int Property2 { get { return Field2; } }
	public event System.Action Event1 { add { } remove { } }
	public event System.Action Event2 { add { } remove { } }
	public static int Method1(int a, int b) { int c = a + b; return c; }
	public static int Method2(int a, int b) { int c = a - b; return c; }
	public static int Method3(int a, int b) { int c = a * b; return c; }
}
";

		static readonly CompiledAssembly members = CSharpCompiler.Compile(MembersSource, new CSharpCompilerOptions { PdbKind = PdbKind.Portable, Optimize = false, SourcePath = "/src/Members.cs" });

		static CompiledAssembly ChangeMembersAndWrite(Action<TypeDef> change) {
			using var module = RoundTrip.LoadWithPdb(members.Image, members.Pdb!);
			change(module.Find("Members", isReflectionName: true)!);
			return RoundTrip.WriteWithPortablePdb(module, preserveMetadata: true);
		}

		// The start line of the first sequence point of every method with a body, read with SRM
		static Dictionary<string, int> GetStartLines(CompiledAssembly assembly) {
			using var pe = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(assembly.Image));
			using var pdb = OpenWithSrm(assembly.Pdb!);
			var reader = pe.GetMetadataReader();
			var pdbReader = pdb.GetMetadataReader();
			Assert.Equal(reader.GetTableRowCount(TableIndex.MethodDef), pdbReader.MethodDebugInformation.Count);
			return reader.MethodDefinitions.Where(a => reader.GetMethodDefinition(a).RelativeVirtualAddress != 0)
				.Select(a => (name: reader.GetString(reader.GetMethodDefinition(a).Name), points: pdbReader.GetMethodDebugInformation(a).GetSequencePoints().ToList()))
				.Where(a => a.points.Count != 0)
				.ToDictionary(a => a.name, a => a.points[0].StartLine);
		}

		static void Reverse<T>(IList<T> list) {
			var items = list.Reverse().ToList();
			list.Clear();
			foreach (var item in items)
				list.Add(item);
		}

		// Fixed in this commit: if the tokens are kept, members in another order need a pointer table (eg. FieldPtr). Its
		// number of rows was in the #Pdb stream, and SRM (and so the runtime's stack traces) rejected the PDB.
		[Theory]
		[InlineData(TableIndex.FieldPtr)]
		[InlineData(TableIndex.MethodPtr)]
		[InlineData(TableIndex.ParamPtr)]
		[InlineData(TableIndex.EventPtr)]
		[InlineData(TableIndex.PropertyPtr)]
		public void PdbOfAModuleWithAPointerTableCanBeRead(TableIndex table) {
			var written = ChangeMembersAndWrite(type => {
				switch (table) {
				case TableIndex.FieldPtr: Reverse(type.Fields); break;
				case TableIndex.MethodPtr: Reverse(type.Methods); break;
				case TableIndex.ParamPtr:
					// The runtime needs the ParamDefs in order, so move a method's ParamDefs behind the others
					var method = type.FindMethod("Method1")!;
					foreach (var paramDef in method.ParamDefs.ToList()) {
						method.ParamDefs.Remove(paramDef);
						method.ParamDefs.Add(new ParamDefUser(paramDef.Name, paramDef.Sequence, paramDef.Attributes));
					}
					break;
				case TableIndex.EventPtr: Reverse(type.Events); break;
				case TableIndex.PropertyPtr: Reverse(type.Properties); break;
				default: throw new ArgumentException(table.ToString());
				}
			});
			using (var module = ModuleDefMD.Load(written.Image))
				Assert.NotEqual(0U, module.TablesStream.Get((dnlib.DotNet.MD.Table)table)!.Rows);
			Assert.Equal(GetStartLines(members), GetStartLines(written));
		}

		// Fixed in this commit: if the tokens are kept, a deleted method still has a row in the Method table, but the PDB's table
		// had one row less. It threw an ArgumentOutOfRangeException if the last method had sequence points.
		[Theory]
		[InlineData("Method1")]
		[InlineData("Method2")]
		[InlineData("Method3")]
		[InlineData("Method1", "Method2")]
		public void DeletedMethodHasADebugInformationRowIfTheTokensAreKept(params string[] names) {
			var written = ChangeMembersAndWrite(type => {
				foreach (var name in names)
					type.Methods.Remove(type.FindMethod(name)!);
			});
			var expected = GetStartLines(members);
			foreach (var name in names)
				Assert.True(expected.Remove(name));
			Assert.Equal(expected, GetStartLines(written));
		}

		// If the tokens are kept and there's a ParamPtr table, a dummy method is added for every deleted parameter
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void DummyMethodOfADeletedParameterHasADebugInformationRow(bool deleteMethod) {
			var written = ChangeMembersAndWrite(type => {
				type.FindMethod("Method2")!.ParamDefs.Clear();
				Reverse(type.FindMethod("Method3")!.ParamDefs);
				var method = type.FindMethod("Method1")!;
				method.ParamDefs.Add(new ParamDefUser("c", 3));
				if (deleteMethod)
					type.Methods.Remove(type.FindMethod("Method2")!);
			});
			using (var module = ModuleDefMD.Load(written.Image))
				Assert.Contains(module.GetTypes(), a => a.Name == "dummy_ptr" || a.Namespace == "dummy_ptr");
			var expected = GetStartLines(members);
			if (deleteMethod)
				expected.Remove("Method2");
			Assert.Equal(expected, GetStartLines(written));
		}

		// Fixed in this commit: the token was 0x06000000 if the error was ignored, and SRM then rejects the PDB
		[Fact]
		public void EntryPointThatIsNotInTheModuleIsAnErrorAndIsNotWritten() {
			static void Change(ModuleDefMD module) {
				module.PdbState!.UserEntryPoint = DebugInfoSource.GetMethod(module, "NoLocals");
				module.PdbState.UserEntryPoint.DeclaringType!.Methods.Remove(module.PdbState.UserEntryPoint);
			}
			Assert.Throws<ModuleWriterException>(() => ChangeAndWrite(Change));
			var written = ChangeAndWrite(Change, options => options.Logger = DummyLogger.NoThrowInstance);
			using var pdb = OpenWithSrm(written.Pdb!);
			Assert.True(pdb.GetMetadataReader().DebugMetadataHeader!.EntryPoint.IsNil);
		}

		// Fixed in this commit: it was only an error if another sequence point of the method had a document
		[Fact]
		public void SequencePointsWithoutAnyDocumentAreAnError() {
			static void Change(ModuleDefMD module) {
				foreach (var sequencePoint in DebugInfoSource.GetMethod(module, "Sum").Body!.GetSequencePoints())
					sequencePoint.Value.Document = null!;
			}
			var exception = Assert.Throws<ModuleWriterException>(() => ChangeAndWrite(Change));
			Assert.Contains("PDB document is null", exception.Message, StringComparison.Ordinal);
			var written = ChangeAndWrite(Change, options => options.Logger = DummyLogger.NoThrowInstance);
			using var pdb = OpenWithSrm(written.Pdb!);
			Assert.True(pdb.GetMetadataReader().GetMethodDebugInformation(MetadataTokens.MethodDebugInformationHandle((int)GetMethodRid("Sum"))).SequencePointsBlob.IsNil);
		}

		// Fixed in this commit: it threw an ArgumentException. Without a PDB, the module could be written.
		[Fact]
		public void MethodsWithTheSameBodyHaveTheSameLocalsAndConstants() {
			var written = ChangeAndWrite(module => {
				DebugInfoSource.GetMethod(module, "NoLocals").Body = DebugInfoSource.GetMethod(module, "Constants").Body;
				DebugInfoSource.GetRootScope(module, "Constants").Variables.Clear();
				var sum = DebugInfoSource.GetMethod(module, "Sum");
				var copy = new MethodDefUser("Copy", sum.MethodSig, sum.ImplAttributes, sum.Attributes) { Body = sum.Body };
				sum.DeclaringType!.Methods.Add(copy);
			});
			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				Assert.Equal("sum", DebugInfoSource.GetRootScope(module, "Sum").Variables.Single().Name);
				Assert.Equal("sum", DebugInfoSource.GetRootScope(module, "Copy").Variables.Single().Name);
				static string[] GetConstants(ModuleDef module, string name) =>
					[.. DebugInfoSource.GetScopes(DebugInfoSource.GetRootScope(module, name)).SelectMany(a => a.Constants).Select(a => $"{a.Name} {a.Value}")];
				Assert.NotEmpty(GetConstants(module, "Constants"));
				Assert.Equal(GetConstants(module, "Constants"), GetConstants(module, "NoLocals"));
			}
		}

		// Fixed in this commit: the row of the type was used as the row of a method, so an unrelated method was the
		// iterator's or async method's MoveNext method
		[Theory]
		[InlineData(PdbCustomDebugInfoKind.IteratorMethod)]
		[InlineData(PdbCustomDebugInfoKind.AsyncMethod)]
		[InlineData(PdbCustomDebugInfoKind.StateMachineTypeName)]
		public void StateMachineInfoOfATypeIsAnError(PdbCustomDebugInfoKind kind) {
			void Change(ModuleDefMD module) {
				var method = DebugInfoSource.GetMethod(module, "NoLocals");
				var stateMachine = module.GetTypes().First(a => a.FindMethod("MoveNext") is not null);
				stateMachine.FindMethod("MoveNext")!.CustomDebugInfos.Clear();
				method.DeclaringType!.CustomDebugInfos.Add(kind switch {
					PdbCustomDebugInfoKind.IteratorMethod => new PdbIteratorMethodCustomDebugInfo(method),
					PdbCustomDebugInfoKind.AsyncMethod => new PdbAsyncMethodCustomDebugInfo(method),
					_ => new PdbStateMachineTypeNameCustomDebugInfo(stateMachine),
				});
			}
			var exception = Assert.Throws<ModuleWriterException>(() => ChangeAndWrite(Change));
			Assert.Contains($"Custom debug info {kind} is only allowed on a method", exception.Message, StringComparison.Ordinal);
			var written = ChangeAndWrite(Change, options => options.Logger = DummyLogger.NoThrowInstance);
			using var pdb = OpenWithSrm(written.Pdb!);
			var reader = pdb.GetMetadataReader();
			Assert.All(reader.MethodDebugInformation, a => Assert.True(reader.GetMethodDebugInformation(a).GetStateMachineKickoffMethod().IsNil));
		}

		// The method body writer leaves out a null instruction. Fixed in this commit: the PDB writer threw a
		// NullReferenceException or an ArgumentNullException.
		[Fact]
		public void NullInstructionIsLeftOutAndTheSequencePointsKeepTheirInstructions() {
			static string[] GetSequencePoints(ModuleDef module) =>
				[.. DebugInfoSource.GetMethod(module, "Sum").Body!.GetSequencePoints().Select(a => $"{a.Key.OpCode} {a.Value.StartLine}")];
			string[] expected;
			using (var module = DebugInfoSource.Load())
				expected = GetSequencePoints(module);

			var written = ChangeAndWrite(module => {
				var instructions = DebugInfoSource.GetMethod(module, "Sum").Body!.Instructions;
				instructions.Insert(0, null!);
				instructions.Insert(instructions.Count - 1, null!);
			});

			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!))
				Assert.Equal(expected, GetSequencePoints(module));
		}

		// Fixed in 5ea0663e: the LocalScope rows of a method are sorted by where they start and by their length.
		// A reader puts a scope into the scope before it if it has the same range, but the writer didn't keep
		// such scopes in their order: the locals and constants of a scope moved to another scope.
		[Fact]
		public void NestedScopesWithTheSameRangeStayInTheirOrder() {
			const int depth = 40;
			var written = ChangeAndWrite(module => {
				var scope = DebugInfoSource.GetRootScope(module, "Sum");
				for (int i = 1; i <= depth; i++) {
					var child = new PdbScope { Start = scope.Start, End = scope.End };
					child.Constants.Add(new PdbConstant("Depth" + i, module.CorLibTypes.Int32, i));
					scope.Scopes.Add(child);
					scope = child;
				}
			});

			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				var scope = DebugInfoSource.GetRootScope(module, "Sum");
				Assert.Equal("sum", scope.Variables.Single().Name);
				for (int i = 1; i <= depth; i++) {
					scope = scope.Scopes.Single(a => a.Constants.Count != 0);
					Assert.Equal("Depth" + i, scope.Constants.Single().Name);
				}
			}
		}

		// The start and the length of the LocalScope rows of the method Sum, in the order of the table
		static (int start, int length)[] GetScopeRangesOfSum(byte[] pdb) {
			uint rid = GetMethodRid("Sum");
			using var provider = OpenWithSrm(pdb);
			var reader = provider.GetMetadataReader();
			return [.. reader.GetLocalScopes(MetadataTokens.MethodDefinitionHandle((int)rid)).Select(a => reader.GetLocalScope(a)).Select(a => (a.StartOffset, a.Length))];
		}

		static int GetCodeSizeOfSum() {
			using var module = DebugInfoSource.Load();
			var last = DebugInfoSource.GetMethod(module, "Sum").Body!.Instructions.Last();
			return (int)last.Offset + last.GetSize();
		}

		// The first scope of a method must span all of its instructions. The root scope of the method is
		// written like that, whatever its first and last instructions are (they are the wrong ones if eg.
		// instructions were added at the start of the method).
		// Fixed in 79321c9e: the scope was written from its first to its last instruction.
		[Fact]
		public void RootScopeIsWrittenWithAllInstructionsOfTheMethod() {
			var written = ChangeAndWrite(module => {
				var instructions = DebugInfoSource.GetMethod(module, "Sum").Body!.Instructions;
				var root = DebugInfoSource.GetRootScope(module, "Sum");
				root.Start = instructions[2];
				root.End = instructions[instructions.Count - 2];
			});

			var ranges = GetScopeRangesOfSum(written.Pdb!);
			Assert.Equal((0, GetCodeSizeOfSum()), ranges[0]);
			Assert.All(ranges, a => Assert.True(a.length > 0));
		}

		// The length of a scope can't be 0, so a scope without instructions isn't written. It's not an error:
		// the scope is what's left if its instructions were removed.
		// Fixed in 79321c9e: it was written with a length of 0.
		[Fact]
		public void ScopeWithoutInstructionsIsNotWritten() {
			var original = GetScopeRangesOfSum(DebugInfoSource.Compiled.Pdb!);
			var written = ChangeAndWrite(module => {
				var instructions = DebugInfoSource.GetMethod(module, "Sum").Body!.Instructions;
				var empty = new PdbScope { Start = instructions[2], End = instructions[2] };
				empty.Constants.Add(new PdbConstant("InEmptyScope", module.CorLibTypes.Int32, 1));
				// A scope in it has no instructions either
				empty.Scopes.Add(new PdbScope { Start = instructions[2], End = instructions[2] });
				DebugInfoSource.GetRootScope(module, "Sum").Scopes.Add(empty);
			});

			Assert.Equal(original, GetScopeRangesOfSum(written.Pdb!));
			using var provider = OpenWithSrm(written.Pdb!);
			var reader = provider.GetMetadataReader();
			Assert.DoesNotContain(reader.LocalConstants, a => reader.GetString(reader.GetLocalConstant(a).Name) == "InEmptyScope");
		}

		// A root scope without anything in it (no locals, constants, namespaces, import scope, scopes, custom debug
		// infos, and it starts at the first instruction and has no end) isn't written. A root scope with only one
		// of these is written. A root scope whose scopes are all null is an error.
		[Theory]
		[InlineData("nothing", 0, null)]
		[InlineData("a namespace", 1, null)]
		[InlineData("a custom debug info", 1, null)]
		[InlineData("an end", 1, null)]
		[InlineData("a null scope", 0, "PDB scope is null")]
		public void EmptyRootScopeIsNotWritten(string what, int expectedScopes, string? expectedError) {
			void Change(ModuleDefMD module) {
				var body = DebugInfoSource.GetMethod(module, "Sum").Body!;
				var root = new PdbScope { Start = body.Instructions[0] };
				switch (what) {
				case "nothing": break;
				case "a namespace": root.Namespaces.Add("System"); break;
				case "a custom debug info": root.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(new Guid("8C5A1B7E-4F0C-4C8B-9F57-6C1E0B2D3A49"), [1])); break;
				case "an end": root.End = body.Instructions[body.Instructions.Count - 1]; break;
				case "a null scope": root.Scopes.Add(null!); break;
				default: throw new ArgumentException(what);
				}
				body.PdbMethod!.Scope = root;
			}

			if (expectedError is not null) {
				var exception = Assert.Throws<ModuleWriterException>(() => ChangeAndWrite(Change));
				Assert.Contains(expectedError, exception.Message, StringComparison.Ordinal);
			}
			var written = ChangeAndWrite(Change, options => options.Logger = DummyLogger.NoThrowInstance);
			Assert.Equal(expectedScopes, GetScopeRangesOfSum(written.Pdb!).Length);
		}

		// Two scopes of a method are either one inside the other or they have no instruction in common. A scope
		// that starts in another scope and ends after it is an error. If the error is ignored, it's written
		// with the end of that other scope.
		// Fixed in 79321c9e: the scopes were written as they were.
		[Theory]
		[InlineData("scope that ends after its parent scope")]
		[InlineData("scope that starts in the scope before it")]
		public void ScopesThatOverlapAreAnErrorAndTheSecondOneIsWrittenShorter(string what) {
			int firstStart = 0, firstEnd = 0, secondStart = 0;
			void Change(ModuleDefMD module) {
				var instructions = DebugInfoSource.GetMethod(module, "Sum").Body!.Instructions;
				firstStart = (int)instructions[1].Offset;
				firstEnd = (int)instructions[4].Offset;
				secondStart = (int)instructions[2].Offset;
				var root = DebugInfoSource.GetRootScope(module, "Sum");
				root.Scopes.Clear();
				var first = new PdbScope { Start = instructions[1], End = instructions[4] };
				var second = new PdbScope { Start = instructions[2], End = instructions[6] };
				root.Scopes.Add(first);
				switch (what) {
				case "scope that ends after its parent scope": first.Scopes.Add(second); break;
				case "scope that starts in the scope before it": root.Scopes.Add(second); break;
				default: throw new ArgumentException(what);
				}
			}

			var exception = Assert.Throws<ModuleWriterException>(() => ChangeAndWrite(Change));
			// Changed in this commit: a scope that isn't inside its parent is reported first
			Assert.Contains(what == "scope that ends after its parent scope" ? "PDB scope isn't inside its parent scope" : "PDB scope overlaps another scope", exception.Message, StringComparison.Ordinal);

			var written = ChangeAndWrite(Change, options => options.Logger = DummyLogger.NoThrowInstance);
			Assert.Equal(new[] { (0, GetCodeSizeOfSum()), (firstStart, firstEnd - firstStart), (secondStart, firstEnd - secondStart) },
				GetScopeRangesOfSum(written.Pdb!));
		}

		// A scope that's in the list of another scope, but not inside its range. The file has no tree, only the
		// ranges, and these are valid: it's written if the error is ignored. Changed in this commit: it's an
		// error, like in the Windows PDB writer (a reader doesn't make it a child of that scope again).
		[Fact]
		public void ScopeThatIsAfterItsParentScopeIsAnErrorAndIsWritten() {
			static void Change(ModuleDefMD module) {
				var instructions = DebugInfoSource.GetMethod(module, "Sum").Body!.Instructions;
				var root = DebugInfoSource.GetRootScope(module, "Sum");
				root.Scopes.Clear();
				var first = new PdbScope { Start = instructions[1], End = instructions[4] };
				first.Scopes.Add(new PdbScope { Start = instructions[4], End = instructions[6] });
				root.Scopes.Add(first);
			}

			var exception = Assert.Throws<ModuleWriterException>(() => ChangeAndWrite(Change));
			Assert.Contains("PDB scope isn't inside its parent scope", exception.Message, StringComparison.Ordinal);

			var written = ChangeAndWrite(Change, options => options.Logger = DummyLogger.NoThrowInstance);
			Assert.Equal(3, GetScopeRangesOfSum(written.Pdb!).Length);
		}

		// Fixed in this commit: a scope that starts before its parent and ends after it was written without an
		// error, and a reader made it the parent of its parent
		[Fact]
		public void ScopeThatIsBiggerThanItsParentIsAnError() {
			var exception = Assert.Throws<ModuleWriterException>(() => ChangeAndWrite(module => {
				var instructions = DebugInfoSource.GetMethod(module, "Sum").Body!.Instructions;
				var root = DebugInfoSource.GetRootScope(module, "Sum");
				root.Scopes.Clear();
				var parent = new PdbScope { Start = instructions[2], End = instructions[3] };
				parent.Scopes.Add(new PdbScope { Start = instructions[1], End = instructions[4] });
				root.Scopes.Add(parent);
			}));
			Assert.Contains("PDB scope isn't inside its parent scope", exception.Message, StringComparison.Ordinal);
		}

		// The attributes of a local are 16 bits, and only one of them has a meaning now. The others are kept.
		// Fixed in af20934b: dnlib only read the DebuggerHidden bit.
		[Fact]
		public void AllAttributeBitsOfALocalAreReadAndWritten() {
			const PdbLocalAttributes attributes = (PdbLocalAttributes)0x8003;
			var written = ChangeAndWrite(module => DebugInfoSource.GetRootScope(module, "Sum").Variables.Single().Attributes = attributes);

			using (var provider = OpenWithSrm(written.Pdb!)) {
				var reader = provider.GetMetadataReader();
				var local = reader.LocalVariables.Select(a => reader.GetLocalVariable(a)).Single(a => (int)a.Attributes == 0x8003);
				Assert.Equal("sum", reader.GetString(local.Name));
			}
			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				var local = DebugInfoSource.GetRootScope(module, "Sum").Variables.Single();
				Assert.Equal(attributes, local.Attributes);
				Assert.True(local.IsDebuggerHidden);
			}
		}

		// IsDebuggerHidden is the DebuggerHidden bit of the attributes, the other bits don't change
		[Fact]
		public void DebuggerHiddenSetsOnlyItsBit() {
			var written = ChangeAndWrite(module => {
				var local = DebugInfoSource.GetRootScope(module, "Sum").Variables.Single();
				local.Attributes = (PdbLocalAttributes)0x8000;
				local.IsDebuggerHidden = true;
				Assert.Equal((PdbLocalAttributes)0x8001, local.Attributes);
			});

			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				var local = DebugInfoSource.GetRootScope(module, "Sum").Variables.Single();
				Assert.True(local.IsDebuggerHidden);
				local.IsDebuggerHidden = false;
				Assert.Equal((PdbLocalAttributes)0x8000, local.Attributes);
			}
		}

		// A PDB local must be a local of the method body: one without a local, or with a local that was removed
		// from the body, is an error. If the logger ignores it, the other locals are written.
		[Theory]
		[InlineData(false, "has no local (PdbLocal.Local is null)")]
		[InlineData(true, "isn't a local of the method body")]
		public void PdbLocalThatIsNotALocalOfTheBodyIsAnError(bool removed, string expectedMessage) {
			void Change(ModuleDefMD module) {
				var root = DebugInfoSource.GetRootScope(module, "Sum");
				var local = root.Variables.Single();
				if (removed)
					DebugInfoSource.GetMethod(module, "Sum").Body!.Variables.Remove(local.Local);
				else
					local.Local = null!;
			}

			var exception = Assert.Throws<ModuleWriterException>(() => ChangeAndWrite(Change));
			Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);
			Assert.Contains("'sum'", exception.Message, StringComparison.Ordinal);

			var written = ChangeAndWrite(Change, options => options.Logger = DummyLogger.NoThrowInstance);
			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				Assert.Empty(DebugInfoSource.GetRootScope(module, "Sum").Variables);
				Assert.Contains(DebugInfoSource.GetScopes(DebugInfoSource.GetRootScope(module, "Sum")).SelectMany(a => a.Variables), a => a.Name == "twice");
			}
		}

		// The names of the streams (the tables and the heaps) in a metadata file
		static List<string> GetStreamNames(byte[] metadata) {
			var reader = new BinaryReader(new MemoryStream(metadata));
			// Signature, major and minor version, reserved
			reader.BaseStream.Position = 4 + 2 + 2 + 4;
			int versionLength = reader.ReadInt32();
			reader.BaseStream.Position += versionLength;
			// Flags
			reader.BaseStream.Position += 2;
			int streamCount = reader.ReadUInt16();
			var names = new List<string>();
			for (int i = 0; i < streamCount; i++) {
				// Offset and size
				reader.BaseStream.Position += 4 + 4;
				// The name ends with a zero and is followed by zeros until the next offset that's a multiple of 4
				var name = new StringBuilder();
				for (byte b = reader.ReadByte(); b != 0; b = reader.ReadByte())
					name.Append((char)b);
				reader.BaseStream.Position = (reader.BaseStream.Position + 3) & ~3;
				names.Add(name.ToString());
			}
			return names;
		}

		// Fixed in c71c4f28: an empty heap wasn't written, and some readers (eg. Unity's Mono) need all of them.
		// A PDB never has user strings (#US).
		[Fact]
		public void AllHeapsAreWrittenByDefault() {
			var written = ChangeAndWrite(module => { });

			Assert.Equal(new[] { "#Blob", "#GUID", "#Pdb", "#Strings", "#US", "#~" }, GetStreamNames(written.Pdb!).OrderBy(a => a, StringComparer.Ordinal));
		}

		[Fact]
		public void EmptyHeapsAreNotWrittenIfTheDebugFlagsAreCleared() {
			var written = ChangeAndWrite(module => { }, options => options.MetadataOptions.DebugFlags = 0);

			Assert.Equal(new[] { "#Blob", "#GUID", "#Pdb", "#Strings", "#~" }, GetStreamNames(written.Pdb!).OrderBy(a => a, StringComparer.Ordinal));
		}

		// Fixed in d99579cd: the PDB stream had to be empty. If it wasn't, the PDB ID was written to the wrong
		// place, the PDB's checksum included the data before it, and old data after it stayed in the stream.
		[Fact]
		public void PdbIsWrittenAtTheStreamsPosition() {
			var expected = ChangeAndWrite(module => { });
			var stream = new MemoryStream();
			var dataBeforePdb = Enumerable.Repeat((byte)0xAA, 10).ToArray();
			stream.Write(dataBeforePdb, 0, dataBeforePdb.Length);
			// Old data that's longer than the PDB
			stream.Write(new byte[expected.Pdb!.Length * 2], 0, expected.Pdb.Length * 2);
			stream.Position = dataBeforePdb.Length;

			var written = ChangeAndWrite(module => { }, options => options.PdbStream = stream);

			Assert.Equal(expected.Image, written.Image);
			Assert.Equal(dataBeforePdb.Concat(expected.Pdb), stream.ToArray());
			Assert.Equal(stream.Length, stream.Position);
		}

		// Fixed in d99579cd: the writer threw
		[Fact]
		public void PdbCanBeWrittenToAStreamThatCanNotSeek() {
			var expected = ChangeAndWrite(module => { });
			var stream = new WriteOnlyStream();

			ChangeAndWrite(module => { }, options => options.PdbStream = stream);

			Assert.Equal(expected.Pdb, stream.GetWrittenData());
		}

		// A deterministic PDB is written to memory first if the stream can't be read (its ID is a hash of the PDB),
		// and copied to the stream. A file that had more data is made shorter.
		[Fact]
		public void DeterministicPdbIsWrittenToAStreamThatCanNotBeRead() {
			var expected = ChangeAndWrite(module => { }, options => options.PdbOptions |= PdbWriterOptions.Deterministic);
			using var directory = new TempDirectory();
			var path = directory.GetPath("written.pdb");
			File.WriteAllBytes(path, new byte[expected.Pdb!.Length + 1000]);
			using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write)) {
				Assert.False(stream.CanRead);
				ChangeAndWrite(module => { }, options => {
					options.PdbOptions |= PdbWriterOptions.Deterministic;
					options.PdbStream = stream;
				});
			}

			Assert.Equal(expected.Pdb, File.ReadAllBytes(path));
		}

		// The PDB's ID is in the PE file, and a checksum of the PDB too if the original file had one. dnlib
		// checks both when it reads the files.
		[Fact]
		public void WrittenPdbHasTheIdAndTheChecksumThatAreInThePEFile() {
			var written = ChangeAndWrite(module => { });

			var options = new ModuleCreationOptions {
				PdbFileOrData = written.Pdb,
				PdbOptions = PdbReaderOptions.ValidatePdbChecksum,
				TryToLoadPdbFromDisk = false,
			};
			using (var module = ModuleDefMD.Load(written.Image, options))
				Assert.NotNull(module.PdbState);

			options.PdbFileOrData = ChangeTheNameOfTheSourceFile(written.Pdb!);
			using (var module = ModuleDefMD.Load(written.Image, options))
				Assert.Null(module.PdbState);
		}

		// Returns a copy of the PDB with another first letter in the name of the source file (DebugInfo.cs).
		// It's still a PDB that can be read.
		static byte[] ChangeTheNameOfTheSourceFile(byte[] pdb) {
			var changedPdb = (byte[])pdb.Clone();
			var name = System.Text.Encoding.UTF8.GetBytes("DebugInfo");
			int index = Enumerable.Range(0, pdb.Length - name.Length).First(i => name.Select((b, j) => pdb[i + j] == b).All(a => a));
			changedPdb[index] = (byte)'X';
			return changedPdb;
		}

		[Theory]
		[InlineData(ChecksumAlgorithm.SHA1, "SHA1", 20)]
		[InlineData(ChecksumAlgorithm.SHA256, "SHA256", 32)]
		[InlineData(ChecksumAlgorithm.SHA384, "SHA384", 48)]
		[InlineData(ChecksumAlgorithm.SHA512, "SHA512", 64)]
		public void PdbChecksumAlgorithmOfTheOptionsIsUsed(ChecksumAlgorithm algorithm, string expectedName, int expectedSize) {
			var written = ChangeAndWrite(module => { }, options => {
				options.PdbOptions |= PdbWriterOptions.PdbChecksum;
				options.PdbChecksumAlgorithm = algorithm;
			});

			// The entry is the name of the algorithm, a zero byte and the checksum
			using (var peImage = new dnlib.PE.PEImage(written.Image)) {
				var entry = Assert.Single(peImage.ImageDebugDirectories, a => a.Type == dnlib.PE.ImageDebugType.PdbChecksum);
				var data = peImage.CreateReader(entry.AddressOfRawData, entry.SizeOfData).ToArray();
				Assert.Equal(expectedName, System.Text.Encoding.ASCII.GetString(data, 0, expectedName.Length));
				Assert.Equal(0, data[expectedName.Length]);
				Assert.Equal(expectedName.Length + 1 + expectedSize, data.Length);
			}
			var options = new ModuleCreationOptions { PdbFileOrData = written.Pdb, PdbOptions = PdbReaderOptions.ValidatePdbChecksum, TryToLoadPdbFromDisk = false };
			using (var module = ModuleDefMD.Load(written.Image, options))
				Assert.NotNull(module.PdbState);
		}

		// The writer options of a module that was read from a file use the checksum algorithm of the file's PDB
		// checksum entry. With an algorithm that dnlib doesn't know, SHA256 is used.
		[Fact]
		public void WriterOptionsUseTheChecksumAlgorithmOfTheFile() {
			var written = ChangeAndWrite(module => { }, options => {
				options.PdbOptions |= PdbWriterOptions.PdbChecksum;
				options.PdbChecksumAlgorithm = ChecksumAlgorithm.SHA1;
			});
			using (var module = ModuleDefMD.Load(written.Image))
				Assert.Equal(ChecksumAlgorithm.SHA1, new ModuleWriterOptions(module).PdbChecksumAlgorithm);

			var image = (byte[])written.Image.Clone();
			using (var peImage = new dnlib.PE.PEImage(written.Image)) {
				var entry = Assert.Single(peImage.ImageDebugDirectories, a => a.Type == dnlib.PE.ImageDebugType.PdbChecksum);
				// "SHA1" becomes "XHA1"
				image[(int)peImage.ToFileOffset(entry.AddressOfRawData)] = (byte)'X';
			}
			using (var module = ModuleDefMD.Load(image))
				Assert.Equal(ChecksumAlgorithm.SHA256, new ModuleWriterOptions(module).PdbChecksumAlgorithm);
		}

		// A checksum algorithm that isn't one of the enum's values can't be used
		[Fact]
		public void UnknownPdbChecksumAlgorithmIsRejected() {
			Assert.Throws<ArgumentOutOfRangeException>(() => ChangeAndWrite(module => { }, options => {
				options.PdbOptions |= PdbWriterOptions.PdbChecksum;
				options.PdbChecksumAlgorithm = (ChecksumAlgorithm)0x1234;
			}));
		}

		// The checksum is only checked if the reader is asked to
		[Fact]
		public void ChangedPdbIsOnlyRejectedIfTheChecksumIsValidated() {
			var written = ChangeAndWrite(module => { }, options => options.PdbOptions |= PdbWriterOptions.PdbChecksum);

			bool IsLoadedWithAChangedPdb(PdbReaderOptions pdbOptions) {
				var changedPdb = ChangeTheNameOfTheSourceFile(written.Pdb!);
				var options = new ModuleCreationOptions { PdbFileOrData = changedPdb, PdbOptions = pdbOptions, TryToLoadPdbFromDisk = false };
				using var module = ModuleDefMD.Load(written.Image, options);
				return module.PdbState is not null;
			}

			Assert.False(IsLoadedWithAChangedPdb(PdbReaderOptions.ValidatePdbChecksum));
			Assert.True(IsLoadedWithAChangedPdb(PdbReaderOptions.None));
		}

		// The data of a checksum entry is the name of the algorithm, a zero byte and the checksum. An entry
		// that can't be read (these are the ones System.Reflection.Metadata throws for, and some more) is
		// ignored like an entry of a debug directory type that dnlib doesn't know: with no other checksum
		// entry, there's nothing a PDB can be compared with, and a changed PDB is loaded.
		[Theory]
		[InlineData("no data")]
		[InlineData("only a zero byte")]
		[InlineData("only one byte of the name")]
		[InlineData("name without a zero byte")]
		[InlineData("name without a checksum")]
		[InlineData("checksum is cut off")]
		[InlineData("unknown algorithm")]
		public void ChecksumEntryThatCanNotBeReadIsIgnored(string change) {
			var written = ChangeAndWrite(module => { }, options => options.PdbOptions |= PdbWriterOptions.PdbChecksum);
			var image = (byte[])written.Image.Clone();
			using (var peReader = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(written.Image))) {
				var entries = peReader.ReadDebugDirectory();
				int index = entries.IndexOf(entries.Single(a => a.Type == System.Reflection.PortableExecutable.DebugDirectoryEntryType.PdbChecksum));
				int dataOffset = entries[index].DataPointer;
				Assert.Equal("SHA256\0", Encoding.ASCII.GetString(image, dataOffset, 7));
				Assert.Equal(7 + 32, entries[index].DataSize);
				Assert.True(peReader.PEHeaders.TryGetDirectoryOffset(peReader.PEHeaders.PEHeader!.DebugTableDirectory, out int tableOffset));
				// An entry of the debug directory has 28 bytes, the size of its data is at offset 16
				void SetDataSize(int size) => LittleEndian.GetBytes(size).CopyTo(image, tableOffset + index * 28 + 16);
				switch (change) {
				case "no data": SetDataSize(0); break;
				case "only a zero byte": image[dataOffset] = 0; SetDataSize(1); break;
				case "only one byte of the name": SetDataSize(1); break;
				case "name without a zero byte": SetDataSize(6); break;
				case "name without a checksum": SetDataSize(7); break;
				case "checksum is cut off": SetDataSize(7 + 31); break;
				case "unknown algorithm": image[dataOffset] = (byte)'X'; break;
				default: throw new ArgumentException(change);
				}
			}

			var changedPdb = ChangeTheNameOfTheSourceFile(written.Pdb!);
			var options = new ModuleCreationOptions { PdbFileOrData = changedPdb, PdbOptions = PdbReaderOptions.ValidatePdbChecksum, TryToLoadPdbFromDisk = false };
			using (var module = ModuleDefMD.Load(image, options))
				Assert.NotNull(module.PdbState);
		}

		// The CustomDebugInformation table is sorted when the tables are created. A new row that is first used after
		// that (eg. by a GetToken() call like here) can't get its custom debug info. Fixed in this commit: it threw
		// "Adding a row after it's been sorted" even if the logger ignores errors.
		[Fact]
		public void CustomDebugInfoOfARowThatIsAddedAfterTheTablesAreCreatedIsAnError() {
			var errors = new List<string>();
			MDToken token = default;
			CompiledAssembly Write(ILogger? logger) =>
				ChangeAndWrite(_ => { }, options => {
					options.Logger = logger;
					options.MetadataLogger = logger;
					options.WriterEvent += (s, e) => {
						if (e.Event != ModuleWriterEvent.MDEndCreateTables)
							return;
						var typeRef = new TypeRefUser(e.Writer.Module, "Ns", "AddedLater", e.Writer.Module.CorLibTypes.AssemblyRef);
						typeRef.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(Guid.NewGuid(), [1]));
						token = e.Writer.Metadata.GetToken(typeRef);
					};
				});

			var exception = Assert.Throws<ModuleWriterException>(() => Write(null));
			Assert.Contains("Custom debug info of row 0x01", exception.Message, StringComparison.Ordinal);
			Assert.Contains("the CustomDebugInformation table has already been created", exception.Message, StringComparison.Ordinal);

			var written = Write(new ErrorCollector(errors));
			Assert.Single(errors);
			using var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!);
			Assert.Equal("Ns.AddedLater", ((TypeRef)module.ResolveToken(token)!).FullName);
		}

		sealed class ErrorCollector : ILogger {
			readonly List<string> errors;
			public ErrorCollector(List<string> errors) => this.errors = errors;
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				if (loggerEvent == LoggerEvent.Error)
					errors.Add(string.Format(CultureInfo.InvariantCulture, format, args));
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent != LoggerEvent.Error;
		}

		// The attributes have 16 bits in the file. More bits are lost, that's a warning.
		[Theory]
		[InlineData(0x10001)]
		[InlineData(int.MinValue + 1)]
		public void AttributesOfALocalWithMoreThan16Bits(int attributes) {
			void Change(ModuleDefMD module) => DebugInfoSource.GetLocal(module, "Sum", "sum").Attributes = (PdbLocalAttributes)attributes;
			var warnings = new List<string>();
			var written = ChangeAndWrite(Change, options => options.Logger = new WarningCollector(warnings));
			Assert.Contains(FormattableString.Invariant($"PDB local 'sum' has attributes with more than 16 bits: 0x{attributes:X}"), Assert.Single(warnings), StringComparison.Ordinal);

			using var writtenModule = RoundTrip.LoadWithPdb(written.Image, written.Pdb!);
			Assert.Equal(PdbLocalAttributes.DebuggerHidden, DebugInfoSource.GetLocal(writtenModule, "Sum", "sum").Attributes);
		}

		// The index of a local also has 16 bits. More locals than that is an error. If it's ignored, a local that can't be written
		// isn't written (its index was the index of another local, or it was an OverflowException in a checked build).
		[Fact]
		public void LocalWithAnIndexWithMoreThan16BitsIsNotWritten() {
			var written = ChangeAndWrite(module => {
				var body = DebugInfoSource.GetMethod(module, "Sum").Body!;
				while (body.Variables.Count <= 0x10000)
					body.Variables.Add(new dnlib.DotNet.Emit.Local(module.CorLibTypes.Int32));
				body.PdbMethod!.Scope!.Variables.Add(new PdbLocal(body.Variables[0x10000], "tooBig", PdbLocalAttributes.None));
			}, options => options.Logger = DummyLogger.NoThrowInstance);

			using var pdb = OpenWithSrm(written.Pdb!);
			var reader = pdb.GetMetadataReader();
			var names = reader.LocalVariables.Select(a => reader.GetString(reader.GetLocalVariable(a).Name)).ToArray();
			Assert.Contains("sum", names);
			Assert.DoesNotContain("tooBig", names);
		}
	}
}
