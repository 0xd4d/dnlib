// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Microsoft.CodeAnalysis;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// dnlib's own (managed) Windows PDB reader, the default reader of a Windows PDB: what it reads from a PDB
	/// that the compiler or dnlib's writer created, and what it does with PDBs that were changed with
	/// <see cref="WindowsPdbFile"/>. Only Windows can create a Windows PDB, so most tests only run on Windows.
	/// </summary>
	public class ManagedWindowsPdbReaderTests {
		static void SkipUnlessWindows() =>
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "A Windows PDB can only be created on Windows");

		const string Source = @"
public enum SmallEnum : sbyte { Five = 5 }

public static class Program {
	public static int Main() {
		const sbyte PositiveSByte = 5;
		const byte Byte = 200;
		const uint BigUInt = 3000000000;
		const SmallEnum Enum = SmallEnum.Five;
		const int Big = 100000;
		const int Zero = 0;
		const decimal Price = 12.5m;
		const string Text = ""a###bc"";
		int local = Other();
		return local + PositiveSByte + Byte + (int)(BigUInt / 1000000000) + (int)Enum + Big + Zero + (int)Price;
	}

	public static int Other() {
		int value = 1;
		return value + 1;
	}

	public static int TwoFiles(int a) {
		int b = a + 1;
#line 100 ""second.cs""
		b = b * 2;
		b = b * 3;
#line 10 ""first.cs""
		b = b * 4;
		return b;
	}
}";

		static readonly Lazy<CompiledAssembly> compiled = new Lazy<CompiledAssembly>(() =>
			CSharpCompiler.Compile(Source, new CSharpCompilerOptions {
				AssemblyName = "ManagedWindowsPdbReaderTests",
				OutputKind = OutputKind.ConsoleApplication,
				PdbKind = PdbKind.Windows,
				Optimize = false,
				SourcePath = "first.cs",
			}));
		static CompiledAssembly Compiled => compiled.Value;

		static ModuleDefMD Load(byte[] image, byte[] pdb, PdbReaderOptions options = PdbReaderOptions.None) =>
			ModuleDefMD.Load(image, new ModuleCreationOptions {
				PdbFileOrData = pdb,
				PdbOptions = options,
				TryToLoadPdbFromDisk = false,
			});

		static ModuleDefMD Load(byte[] pdb) => Load(Compiled.Image, pdb);

		static MethodDef GetMethod(ModuleDef module, string name) => module.Find("Program", isReflectionName: true)!.FindMethod(name)!;

		static IEnumerable<PdbScope> GetScopes(PdbScope scope) {
			yield return scope;
			foreach (var child in scope.Scopes) {
				foreach (var nested in GetScopes(child))
					yield return nested;
			}
		}

		static Dictionary<string, object?> GetConstants(ModuleDef module, string method = "Main") =>
			GetScopes(GetMethod(module, method).Body!.PdbMethod!.Scope!).SelectMany(a => a.Constants).ToDictionary(a => a.Name, a => a.Value);

		// The sequence points of all methods: method, IL offset, document and line
		static List<string> GetSequencePoints(ModuleDef module) =>
			module.GetTypes().SelectMany(a => a.Methods).Where(a => a.Body is not null)
				.SelectMany(method => method.Body!.GetSequencePoints()
					.Select(a => $"{method.Name} {a.Key.Offset:X4} {Path.GetFileName(a.Value.Document.Url)} {a.Value.StartLine}"))
				.ToList();

		static bool IsLoaded(byte[] image, byte[] pdb, PdbReaderOptions options = PdbReaderOptions.None) {
			using (var module = Load(image, pdb, options))
				return module.PdbState is not null;
		}

		// Changes the compiler's PDB and returns the new file
		static byte[] Change(Action<WindowsPdbFile> change) => Change(Compiled.Pdb!, change);

		static byte[] Change(byte[] pdb, Action<WindowsPdbFile> change) {
			var file = new WindowsPdbFile(pdb);
			change(file);
			return file.ToArray();
		}

		static byte[] CodeModuleStream(WindowsPdbFile file) => file.Streams[file.GetCodeModule().Stream]!;

		// A record type that the reader skips
		const ushort UnknownRecord = 0xFFFF;

		// Makes a symbol record end newEnd bytes after its start. The rest of the record becomes a record that the
		// reader skips, so the records after it are read as before.
		static void CutRecord(byte[] stream, WindowsPdbFile.SymbolRecord record, int newEnd) {
			int rest = record.Size - newEnd;
			Assert.True(rest >= 4);
			WindowsPdbFile.WriteUInt16(stream, record.Offset, (ushort)(newEnd - 2));
			WindowsPdbFile.WriteUInt16(stream, record.Offset + newEnd, (ushort)(rest - 2));
			WindowsPdbFile.WriteUInt16(stream, record.Offset + newEnd + 2, UnknownRecord);
		}

		static byte[] Insert(byte[] data, int offset, byte[] bytes) {
			var result = new byte[data.Length + bytes.Length];
			Array.Copy(data, 0, result, 0, offset);
			Array.Copy(bytes, 0, result, offset, bytes.Length);
			Array.Copy(data, offset, result, offset + bytes.Length, data.Length - offset);
			return result;
		}

		// The line number subsections of the code module: their offsets (of the signature) and their sizes
		// (with the signature and the size). A Lines subsection (0xF2) starts with the offset of its function.
		static List<(int offset, int size, uint signature)> GetLineSubsections(WindowsPdbFile file) {
			var module = file.GetCodeModule();
			var stream = file.Streams[module.Stream]!;
			var result = new List<(int, int, uint)>();
			for (int pos = module.SymbolsSize; pos < module.SymbolsSize + module.LinesSize;) {
				int size = 8 + (int)WindowsPdbFile.ReadUInt32(stream, pos + 4);
				result.Add((pos, size, WindowsPdbFile.ReadUInt32(stream, pos)));
				pos += (size + 3) & ~3;
			}
			return result;
		}

		// The Lines subsection of a method, found by the address of its S_GMANPROC record
		static (int offset, int size) GetLines(WindowsPdbFile file, uint token) {
			var stream = CodeModuleStream(file);
			uint address = WindowsPdbFile.ReadUInt32(stream, file.GetFunctions()[token].Offset + 32);
			var (offset, size, _) = GetLineSubsections(file).Single(a => a.signature == 0xF2 && WindowsPdbFile.ReadUInt32(stream, a.offset + 8) == address);
			return (offset, size);
		}

		// The compiler can add other methods (eg. on .NET Framework), so the tokens aren't always the same
		static uint GetToken(string method) {
			using (var module = ModuleDefMD.Load(Compiled.Image))
				return GetMethod(module, method).MDToken.Raw;
		}
		static uint MainToken => GetToken("Main");
		static uint OtherToken => GetToken("Other");
		static uint TwoFilesToken => GetToken("TwoFiles");
		static int MethodCount {
			get {
				using (var module = ModuleDefMD.Load(Compiled.Image))
					return (int)module.TablesStream.MethodTable.Rows;
			}
		}

		// Constants of types that a Windows PDB doesn't have are stored as other types: an SByte or Byte that
		// fits in 15 bits is stored as a 16-bit number, and a UInt32 that doesn't fit in 31 bits as an unsigned
		// 32-bit number. The reader gives them their types again, also an enum's underlying type.
		[Fact]
		public void ConstantsHaveTheTypesOfTheirSignatures() {
			SkipUnlessWindows();
			using (var module = Load(Compiled.Pdb!)) {
				var constants = GetConstants(module);
				Assert.Equal((sbyte)5, constants["PositiveSByte"]);
				Assert.Equal((byte)200, constants["Byte"]);
				Assert.Equal(3000000000U, constants["BigUInt"]);
				Assert.Equal((sbyte)5, constants["Enum"]);
				Assert.Equal(100000, constants["Big"]);
				Assert.Equal(12.5m, constants["Price"]);
			}
		}

		static CompiledAssembly Write(ModuleDefMD module, PdbWriterOptions pdbOptions = PdbWriterOptions.None) {
			var options = new ModuleWriterOptions(module) {
				WritePdb = true,
				PdbStream = new MemoryStream(),
				PdbFileName = "written.pdb",
				PdbChecksumAlgorithm = ChecksumAlgorithm.SHA256,
			};
			options.PdbOptions = pdbOptions;
			var image = new MemoryStream();
			module.Write(image, options);
			return new CompiledAssembly(image.ToArray(), ((MemoryStream)options.PdbStream).ToArray());
		}

		static TypeDef AddEnum(ModuleDef module, string name, TypeSig underlyingType) {
			var type = new TypeDefUser("", name, module.CorLibTypes.GetTypeRef("System", "Enum")) {
				Attributes = TypeAttributes.Public | TypeAttributes.Sealed,
			};
			type.Fields.Add(new FieldDefUser("value__", new FieldSig(underlyingType), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName));
			module.Types.Add(type);
			return type;
		}

		// The constants of enums whose underlying type is Boolean or Char (C# has no such enums, but IL has)
		// are stored as 16-bit numbers. dnlib's writer writes them, and the reader gives them the underlying type again.
		[Fact]
		public void EnumConstantsWithABooleanOrCharUnderlyingTypeHaveThatType() {
			SkipUnlessWindows();
			CompiledAssembly written;
			using (var module = Load(Compiled.Pdb!)) {
				var scope = GetMethod(module, "Main").Body!.PdbMethod!.Scope!;
				scope.Constants.Add(new PdbConstant("BoolValue", new ValueTypeSig(AddEnum(module, "BoolEnum", module.CorLibTypes.Boolean)), true));
				scope.Constants.Add(new PdbConstant("CharValue", new ValueTypeSig(AddEnum(module, "CharEnum", module.CorLibTypes.Char)), 'x'));
				written = Write(module);
			}

			using (var module = Load(written.Image, written.Pdb!)) {
				var constants = GetConstants(module);
				Assert.Equal(true, constants["BoolValue"]);
				Assert.Equal('x', constants["CharValue"]);
			}
		}

		// A local that the debugger doesn't show (eg. one the compiler created) has the DebuggerHidden attribute
		[Fact]
		public void HiddenLocalHasTheDebuggerHiddenAttribute() {
			SkipUnlessWindows();
			CompiledAssembly written;
			using (var module = Load(Compiled.Pdb!)) {
				var local = GetScopes(GetMethod(module, "Other").Body!.PdbMethod!.Scope!).SelectMany(a => a.Variables).Single(a => a.Name == "value");
				Assert.Equal((PdbLocalAttributes)0, local.Attributes);
				local.Attributes = PdbLocalAttributes.DebuggerHidden;
				written = Write(module);
			}

			using (var module = Load(written.Image, written.Pdb!)) {
				var local = GetScopes(GetMethod(module, "Other").Body!.PdbMethod!.Scope!).SelectMany(a => a.Variables).Single(a => a.Name == "value");
				Assert.Equal(PdbLocalAttributes.DebuggerHidden, local.Attributes);
			}
		}

		// The source link data and the source server data are named streams of the PDB, and the source code
		// of a document (embedded source) is in the document's stream. If a stream is deleted (its size is
		// 0xFFFFFFFF), its data isn't read.
		[Fact]
		public void SourceLinkSourceServerAndEmbeddedSourceAreRead() {
			SkipUnlessWindows();
			var sourceLink = Encoding.UTF8.GetBytes("{\"documents\":{\"/_/*\":\"https://example.com/*\"}}");
			var sourceServer = Encoding.UTF8.GetBytes("SRCSRV: ini ------------------------------------------------\r\nVERSION=2\r\nSRCSRV: end ------------------------------------------------\r\n");
			var sourceCode = new byte[] { 0, 0, 0, 0 }.Concat(Encoding.UTF8.GetBytes("class C { }")).ToArray();
			CompiledAssembly written;
			using (var module = Load(Compiled.Pdb!)) {
				module.CustomDebugInfos.Add(new PdbSourceLinkCustomDebugInfo(sourceLink));
				module.CustomDebugInfos.Add(new PdbSourceServerCustomDebugInfo(sourceServer));
				module.PdbState!.Documents.Single(a => a.Url.EndsWith("second.cs", StringComparison.Ordinal)).CustomDebugInfos.Add(new PdbEmbeddedSourceCustomDebugInfo(sourceCode));
				written = Write(module);
			}

			using (var module = Load(written.Image, written.Pdb!)) {
				Assert.Equal(sourceLink, Assert.Single(module.CustomDebugInfos.OfType<PdbSourceLinkCustomDebugInfo>()).FileBlob);
				Assert.Equal(sourceServer, Assert.Single(module.CustomDebugInfos.OfType<PdbSourceServerCustomDebugInfo>()).FileBlob);
				var documents = module.PdbState!.Documents.ToList();
				Assert.Equal(sourceCode, Assert.Single(documents.Single(a => a.Url.EndsWith("second.cs", StringComparison.Ordinal)).CustomDebugInfos.OfType<PdbEmbeddedSourceCustomDebugInfo>()).SourceCodeBlob);
				Assert.Empty(documents.Single(a => a.Url.EndsWith("first.cs", StringComparison.Ordinal)).CustomDebugInfos);
			}

			var withoutSourceLink = Change(written.Pdb!, file => file.Streams[file.GetNamedStream("sourcelink")] = null);
			using (var module = Load(written.Image, withoutSourceLink)) {
				Assert.Empty(module.CustomDebugInfos.OfType<PdbSourceLinkCustomDebugInfo>());
				Assert.Equal(sourceServer, Assert.Single(module.CustomDebugInfos.OfType<PdbSourceServerCustomDebugInfo>()).FileBlob);
			}
		}

		// The GUID and the age in the PDB must be the ones in the module's debug directory
		[Fact]
		public void PdbOfAnotherModuleIsNotUsed() {
			SkipUnlessWindows();
			Assert.True(IsLoaded(Fixtures.Fixtures.FeaturesWithWindowsPdb.Image, Fixtures.Fixtures.FeaturesWithWindowsPdb.Pdb!));
			Assert.False(IsLoaded(Fixtures.Fixtures.FeaturesWithWindowsPdb.Image, Compiled.Pdb!));
		}

		// The PDB checksum doesn't include the timestamp of the PDB, so the timestamp must also be the one in
		// the module's debug directory if the checksum is validated
		[Fact]
		public void PdbWithAnotherTimestampIsNotUsedIfTheChecksumIsValidated() {
			SkipUnlessWindows();
			CompiledAssembly written;
			using (var module = Load(Compiled.Pdb!))
				written = Write(module, PdbWriterOptions.PdbChecksum | PdbWriterOptions.Deterministic);
			var image = (byte[])written.Image.Clone();
			using (var peImage = new dnlib.PE.PEImage(written.Image)) {
				var codeView = peImage.ImageDebugDirectories.Single(a => a.Type == dnlib.PE.ImageDebugType.CodeView);
				image[(int)codeView.StartOffset + 4] ^= 1;
			}

			Assert.True(IsLoaded(written.Image, written.Pdb!, PdbReaderOptions.ValidatePdbChecksum));
			Assert.False(IsLoaded(image, written.Pdb!, PdbReaderOptions.ValidatePdbChecksum));
			// The managed reader doesn't compare the timestamps if the checksum isn't validated
			Assert.True(IsLoaded(image, written.Pdb!));
		}

		// The COM reader reads a PDB without its last page (the readers don't need it). The checksum can't be
		// validated if the file is shorter than its header says, and the PDB isn't used.
		[Fact]
		public void TruncatedPdbWithAChecksumIsNotUsedByTheComReader() {
			SkipUnlessWindows();
			CompiledAssembly written;
			using (var module = Load(Compiled.Pdb!))
				written = Write(module, PdbWriterOptions.PdbChecksum | PdbWriterOptions.Deterministic);
			var pdb = new byte[written.Pdb!.Length - (int)new WindowsPdbFile(written.Pdb).PageSize];
			Array.Copy(written.Pdb, pdb, pdb.Length);
			Assert.True(IsLoaded(written.Image, pdb, PdbReaderOptions.MicrosoftComReader));
			Assert.False(IsLoaded(written.Image, pdb, PdbReaderOptions.MicrosoftComReader | PdbReaderOptions.ValidatePdbChecksum));
		}

		// The custom debug info of a method is in an S_OEM record with the name "MD2" (a UTF-16 string). If the
		// name doesn't end in the record, the record is ignored.
		[Fact]
		public void CustomDebugInfoRecordWithoutTheEndOfItsNameIsIgnored() {
			SkipUnlessWindows();
			using (var module = Load(Compiled.Pdb!))
				Assert.NotEmpty(GetMethod(module, "Other").CustomDebugInfos);

			var pdb = Change(file => {
				var stream = CodeModuleStream(file);
				var other = file.GetFunctions()[OtherToken];
				var oem = file.GetCodeModuleSymbols().First(a => a.Offset > other.Offset && a.Type == S_OEM);
				// size, type, GUID, type index, name
				Assert.Equal("MD2", Encoding.Unicode.GetString(stream, oem.Offset + 24, 6));
				for (int i = 24; i < oem.Size; i++)
					stream[oem.Offset + i] = (byte)'A';
			});
			using (var module = Load(pdb))
				Assert.Empty(GetMethod(module, "Other").CustomDebugInfos);
		}

		const ushort S_OEM = 0x0404;

		// The CodeView entry of the debug directory has the GUID and the age of the PDB. If its data isn't
		// valid (it doesn't start with "RSDS"), a PDB that's passed to the module isn't read.
		[Fact]
		public void PdbIsNotUsedIfTheCodeViewDataIsInvalid() {
			SkipUnlessWindows();
			var image = (byte[])Compiled.Image.Clone();
			using (var peImage = new dnlib.PE.PEImage(Compiled.Image)) {
				var codeView = peImage.ImageDebugDirectories.Single(a => a.Type == dnlib.PE.ImageDebugType.CodeView);
				Assert.Equal((byte)'R', image[(int)codeView.PointerToRawData]);
				image[(int)codeView.PointerToRawData] = (byte)'X';
			}

			Assert.False(IsLoaded(image, Compiled.Pdb!));
		}

		// The COM reader only reads a file that starts with the signature of a Windows PDB. Any other file is
		// given to the managed readers, which don't read a file that's too short to be a PDB.
		[Fact]
		public void FileShorterThanTheSignatureIsNotReadByTheComReader() {
			SkipUnlessWindows();
			Assert.False(IsLoaded(Compiled.Image, new byte[] { 0x4D, 0x69, 0x63, 0x72, 0x6F }, PdbReaderOptions.MicrosoftComReader));
		}

		// A PDB that a tool (eg. an obfuscator) wrote for a module whose methods it gave other tokens can have a
		// token map stream (in the DBI debug header): the token of a method in the PDB is the index in the map
		// of the method's real row. The entry point's token isn't mapped.
		[Fact]
		public void TokensOfThePdbAreMappedByTheTokenMapStream() {
			SkipUnlessWindows();
			List<string> original;
			using (var module = Load(Compiled.Pdb!))
				original = GetSequencePoints(module);

			// The PDB says that Main is Other and that Other is Main
			void SwapMainAndOther(WindowsPdbFile file) {
				var stream = CodeModuleStream(file);
				var functions = file.GetFunctions();
				WindowsPdbFile.WriteUInt32(stream, functions[MainToken].Offset + WindowsPdbFile.FunctionTokenOffset, OtherToken);
				WindowsPdbFile.WriteUInt32(stream, functions[OtherToken].Offset + WindowsPdbFile.FunctionTokenOffset, MainToken);
			}

			var swapped = Change(SwapMainAndOther);
			using (var module = Load(swapped)) {
				Assert.NotEqual(original, GetSequencePoints(module));
				Assert.Equal("Main", module.PdbState!.UserEntryPoint!.Name);
			}

			var mapped = Change(file => {
				SwapMainAndOther(file);
				// The real row of the PDB's row of every method, at index 0 is row 0
				var map = new byte[(MethodCount + 1) * 4];
				for (int rid = 1; rid <= MethodCount; rid++)
					WindowsPdbFile.WriteUInt32(map, rid * 4, (uint)rid);
				WindowsPdbFile.WriteUInt32(map, (int)(MainToken & 0x00FFFFFF) * 4, OtherToken & 0x00FFFFFF);
				WindowsPdbFile.WriteUInt32(map, (int)(OtherToken & 0x00FFFFFF) * 4, MainToken & 0x00FFFFFF);
				int mapStream = file.AddStream(map);
				WindowsPdbFile.WriteUInt16(file.Streams[WindowsPdbFile.DbiStream]!, file.GetDbiDebugHeaderOffset() + 6 * 2, (ushort)mapStream);
			});
			using (var module = Load(mapped)) {
				Assert.Equal(original, GetSequencePoints(module));
				Assert.Equal("Main", module.PdbState!.UserEntryPoint!.Name);
			}
		}

		// A constant's value is a numeric leaf: a 16-bit number, or a 16-bit kind and the value. If the value
		// doesn't fit in the rest of the record, the constant is ignored and the other constants are read.
		[Theory]
		[InlineData(-1)]// No room for the kind
		[InlineData(0x8000)]// LF_CHAR
		[InlineData(0x8001)]// LF_SHORT
		[InlineData(0x8002)]// LF_USHORT
		[InlineData(0x8003)]// LF_LONG
		[InlineData(0x8004)]// LF_ULONG
		[InlineData(0x8005)]// LF_REAL32
		[InlineData(0x8006)]// LF_REAL64
		[InlineData(0x8009)]// LF_QUADWORD
		[InlineData(0x800A)]// LF_UQUADWORD
		[InlineData(0x8019)]// LF_DECIMAL
		[InlineData(0x801A)]// LF_DATE
		[InlineData(0x8010)]// LF_VARSTRING, no room for the length
		[InlineData(0x18010)]// LF_VARSTRING, no room for the string
		public void ConstantWhoseValueDoesNotFitInItsRecordIsIgnored(int kind) {
			SkipUnlessWindows();
			var pdb = Change(file => {
				var stream = CodeModuleStream(file);
				var record = file.GetConstant("Big");
				// size, type, signature token, numeric leaf at offset 8
				if (kind < 0)
					CutRecord(stream, record, 8);
				else if (kind > 0xFFFF) {
					WindowsPdbFile.WriteUInt16(stream, record.Offset + 8, (ushort)kind);
					WindowsPdbFile.WriteUInt16(stream, record.Offset + 10, 1);
					CutRecord(stream, record, 12);
				}
				else {
					WindowsPdbFile.WriteUInt16(stream, record.Offset + 8, (ushort)kind);
					CutRecord(stream, record, 10);
				}
			});

			using (var module = Load(pdb)) {
				var constants = GetConstants(module);
				Assert.False(constants.ContainsKey("Big"));
				Assert.Equal((byte)200, constants["Byte"]);
				Assert.Equal(12.5m, constants["Price"]);
			}
		}

		// Fixed in this commit: the managed reader read each byte of an unpaired surrogate (U+D800 is ED A0 80 in the file) as
		// U+FFFD. The native reader keeps it.
		[Theory]
		[InlineData(PdbReaderOptions.None, false)]
		[InlineData(PdbReaderOptions.MicrosoftComReader, false)]
		[InlineData(PdbReaderOptions.None, true)]
		[InlineData(PdbReaderOptions.MicrosoftComReader, true)]
		public void UnpairedSurrogateInAStringConstantIsKept(PdbReaderOptions options, bool zeroTerminated) {
			SkipUnlessWindows();
			// The native reader doesn't read a file that was created by WindowsPdbFile
			var pdb = (byte[])Compiled.Pdb!.Clone();
			// LF_VARSTRING: 16-bit length and the string
			byte[] pattern = [0x10, 0x80, 6, 0, .. Encoding.ASCII.GetBytes("a###bc")];
			int offset = Enumerable.Range(0, pdb.Length - pattern.Length).Single(a => pdb[a] == pattern[0] && pdb.Skip(a).Take(pattern.Length).SequenceEqual(pattern));
			if (zeroTerminated) {
				WindowsPdbFile.WriteUInt16(pdb, offset, 0x801B);// LF_UTF8STRING
				Encoding.ASCII.GetBytes("a###bcd\0").CopyTo(pdb, offset + 2);
				offset -= 2;
			}
			new byte[] { 0xED, 0xA0, 0x80 }.CopyTo(pdb, offset + 5);

			using (var module = Load(Compiled.Image, pdb, options))
				// The native reader also returns the terminating zero of LF_UTF8STRING
				Assert.Equal(zeroTerminated ? "a\uD800bcd" + (options == PdbReaderOptions.None ? "" : "\0") : "a\uD800bc", GetConstants(module)["Text"]);
		}

		// A decimal is stored as a DECIMAL. A scale (the number of digits after the point) above 28 isn't
		// valid, and the constant has no value.
		[Fact]
		public void DecimalConstantWithAnInvalidScaleHasNoValue() {
			SkipUnlessWindows();
			var pdb = Change(file => {
				var stream = CodeModuleStream(file);
				var record = file.GetConstant("Price");
				Assert.Equal(0x8019, WindowsPdbFile.ReadUInt16(stream, record.Offset + 8));
				// The scale is the 3rd byte of the DECIMAL's 1st int
				Assert.Equal(1, stream[record.Offset + 12]);
				stream[record.Offset + 12] = 29;
			});

			using (var module = Load(pdb)) {
				var constants = GetConstants(module);
				Assert.True(constants.ContainsKey("Price"));
				Assert.Null(constants["Price"]);
			}
		}

		// The name of a constant ends at its zero byte or at the end of its record. If there's no zero byte in
		// the record or no room for the name, the name is empty.
		[Theory, InlineData(true), InlineData(false)]
		public void NameOfAConstantEndsInItsRecord(bool noZeroByte) {
			SkipUnlessWindows();
			var pdb = Change(file => {
				var stream = CodeModuleStream(file);
				var record = file.GetConstant("Zero");
				// size, type, signature token, the value, the name
				int nameOffset = WindowsPdbFile.GetConstantNameOffset(stream, record);
				if (noZeroByte) {
					for (int i = nameOffset; i < record.Size; i++)
						stream[record.Offset + i] = (byte)'Z';
				}
				else
					CutRecord(stream, record, nameOffset);
			});

			using (var module = Load(pdb)) {
				var constants = GetConstants(module);
				Assert.False(constants.ContainsKey("Zero"));
				Assert.Equal(0, constants[""]);
				Assert.Equal(100000, constants["Big"]);
			}
		}

		// If the lines of a method are stored twice, the first ones are used
		[Fact]
		public void SecondLinesOfAMethodAreIgnored() {
			SkipUnlessWindows();
			List<string> original;
			using (var module = Load(Compiled.Pdb!))
				original = GetSequencePoints(module);

			var pdb = Change(file => {
				var module = file.GetCodeModule();
				var stream = file.Streams[module.Stream]!;
				var (offset, size) = GetLines(file, OtherToken);
				var copy = new byte[(size + 3) & ~3];
				Array.Copy(stream, offset, copy, 0, size);
				// signature, size, offset, segment, flags, code size, then the 1st file block: file, count, size,
				// and the lines: IL offset and line
				uint line = WindowsPdbFile.ReadUInt32(copy, 8 + 12 + 12 + 4);
				WindowsPdbFile.WriteUInt32(copy, 8 + 12 + 12 + 4, (line & 0xFF000000) | 999);
				file.Streams[module.Stream] = Insert(stream, module.SymbolsSize + module.LinesSize, copy);
				WindowsPdbFile.WriteUInt32(file.Streams[WindowsPdbFile.DbiStream]!, module.EntryOffset + WindowsPdbFile.DbiModule.LinesSizeOffset, (uint)(module.LinesSize + copy.Length));
			});

			using (var module = Load(pdb))
				Assert.Equal(original, GetSequencePoints(module));
		}

		// Adds a function with nested scopes at the end of the symbols. It's Other's function: Other's old
		// function gets the token of a method that doesn't exist. Both have Other's address, and the 1st function
		// with an address gets the 1st lines with that address, so Other has no sequence points.
		static byte[] AddFunctionWithNestedScopes(int depth) => Change(file => {
			var module = file.GetCodeModule();
			var stream = file.Streams[module.Stream]!;
			var other = file.GetFunctions()[OtherToken];
			int start = module.SymbolsSize;
			const int FunctionSize = 48, BlockSize = 24, EndSize = 4;
			var symbols = new byte[FunctionSize + depth * BlockSize + (depth + 1) * EndSize];
			Assert.Equal(FunctionSize, other.Size);
			Array.Copy(stream, other.Offset, symbols, 0, FunctionSize);
			int endsOffset = FunctionSize + depth * BlockSize;
			// S_GMANPROC: parent, end, next, ..., token
			WindowsPdbFile.WriteUInt32(symbols, 4, 0);
			WindowsPdbFile.WriteUInt32(symbols, 8, (uint)(start + endsOffset + depth * EndSize));
			WindowsPdbFile.WriteUInt32(symbols, 12, 0);
			WindowsPdbFile.WriteUInt32(stream, other.Offset + WindowsPdbFile.FunctionTokenOffset, (uint)(0x06000000 + MethodCount + 10));
			uint codeSize = WindowsPdbFile.ReadUInt32(stream, other.Offset + 16);
			uint address = WindowsPdbFile.ReadUInt32(stream, other.Offset + 32);
			ushort section = WindowsPdbFile.ReadUInt16(stream, other.Offset + 36);
			for (int i = 0; i < depth; i++) {
				// S_BLOCK32: parent, end, length, offset, section, name
				int pos = FunctionSize + i * BlockSize;
				WindowsPdbFile.WriteUInt16(symbols, pos, BlockSize - 2);
				WindowsPdbFile.WriteUInt16(symbols, pos + 2, WindowsPdbFile.S_BLOCK32);
				// The innermost scope ends first
				WindowsPdbFile.WriteUInt32(symbols, pos + 8, (uint)(start + endsOffset + (depth - 1 - i) * EndSize));
				WindowsPdbFile.WriteUInt32(symbols, pos + 12, codeSize);
				WindowsPdbFile.WriteUInt32(symbols, pos + 16, address);
				WindowsPdbFile.WriteUInt16(symbols, pos + 20, section);
			}
			for (int i = 0; i <= depth; i++) {
				WindowsPdbFile.WriteUInt16(symbols, endsOffset + i * EndSize, 2);
				WindowsPdbFile.WriteUInt16(symbols, endsOffset + i * EndSize + 2, WindowsPdbFile.S_END);
			}
			file.Streams[module.Stream] = Insert(stream, start, symbols);
			WindowsPdbFile.WriteUInt32(file.Streams[WindowsPdbFile.DbiStream]!, module.EntryOffset + WindowsPdbFile.DbiModule.SymbolsSizeOffset, (uint)(module.SymbolsSize + symbols.Length));
		});

		// The scopes in a function can be nested 1000 deep. Deeper scopes are ignored, the
		// rest of the PDB is read.
		// Fixed in this commit: a PDB with scopes more than 100 deep wasn't used at all.
		[Theory, InlineData(50), InlineData(300), InlineData(1000), InlineData(1001), InlineData(1500)]
		public void ScopesDeeperThanTheLimitAreIgnored(int depth) {
			SkipUnlessWindows();
			List<string> original;
			using (var module = Load(Compiled.Pdb!))
				original = GetSequencePoints(module).Where(a => !a.StartsWith("Other ", StringComparison.Ordinal)).ToList();

			using (var module = Load(AddFunctionWithNestedScopes(depth))) {
				Assert.NotNull(module.PdbState);
				Assert.Equal(original, GetSequencePoints(module));
				var method = GetMethod(module, "Other");
				// The function's scope has the nested scopes
				var scope = method.Body!.PdbMethod!.Scope!;
				int nested = 0;
				for (; scope.Scopes.Count != 0; nested++) {
					scope = Assert.Single(scope.Scopes);
					Assert.Same(method.Body.Instructions[0], scope.Start);
					Assert.Null(scope.End);
				}
				Assert.Equal(Math.Min(depth, 1000), nested);
			}
		}

		// A body that a method decrypter returns can have instructions whose offsets aren't sorted. The
		// sequence points and scopes are then found by a search from the last instruction that was found.
		sealed class MethodDecrypter : IMethodDecrypter {
			readonly ModuleDefMD source;
			readonly uint rid;
			public MethodDecrypter(ModuleDefMD source, uint rid) {
				this.source = source;
				this.rid = rid;
			}

			public bool GetMethodBody(uint rid, dnlib.PE.RVA rva, IList<Parameter> parameters, GenericParamContext gpContext, out dnlib.DotNet.Emit.MethodBody methodBody) {
				methodBody = null!;
				if (rid != this.rid)
					return false;
				var body = ((MethodDef)source.ResolveToken(0x06000000 + rid)!).Body!;
				// The instruction at offset 9 is missing, and there's a nop with the offset of the 1st instruction
				body.Instructions.Remove(body.Instructions.Single(a => a.Offset == 9));
				body.Instructions.Insert(1, new Instruction(OpCodes.Nop) { Offset = body.Instructions[0].Offset });
				methodBody = body;
				return true;
			}
		}

		[Fact]
		public void SequencePointsOfADecryptedBodyWithUnsortedOffsetsAreFound() {
			SkipUnlessWindows();
			// The lines of TwoFiles are in 3 blocks: first.cs, second.cs, first.cs. The 2nd block becomes the
			// last one, so the search finds the lines of second.cs before the last line that it found.
			var pdb = Change(file => {
				var stream = CodeModuleStream(file);
				var (offset, size) = GetLines(file, TwoFilesToken);
				var blocks = new List<byte[]>();
				for (int pos = offset + 8 + 12; pos < offset + size;) {
					int blockSize = (int)WindowsPdbFile.ReadUInt32(stream, pos + 8);
					var block = new byte[blockSize];
					Array.Copy(stream, pos, block, 0, blockSize);
					blocks.Add(block);
					pos += blockSize;
				}
				Assert.Equal(3, blocks.Count);
				int to = offset + 8 + 12;
				foreach (var block in new[] { blocks[0], blocks[2], blocks[1] }) {
					Array.Copy(block, 0, stream, to, block.Length);
					to += block.Length;
				}
			});

			List<string> expected;
			using (var module = Load(pdb))
				expected = GetSequencePoints(module).Where(a => a.StartsWith("TwoFiles ", StringComparison.Ordinal) && !a.StartsWith("TwoFiles 0009 ", StringComparison.Ordinal)).ToList();
			Assert.Equal(6, expected.Count);
			Assert.Contains("TwoFiles 0005 second.cs 100", expected);

			using (var source = ModuleDefMD.Load(Compiled.Image))
			using (var module = Load(pdb)) {
				module.MethodDecrypter = new MethodDecrypter(source, TwoFilesToken & 0x00FFFFFF);
				var method = GetMethod(module, "TwoFiles");
				Assert.Equal(expected, GetSequencePoints(module).Where(a => a.StartsWith("TwoFiles ", StringComparison.Ordinal)).ToList());
				var scope = method.Body!.PdbMethod!.Scope!;
				Assert.Same(method.Body.Instructions[0], scope.Start);
				Assert.Null(scope.End);
			}
		}

		// The old line numbers aren't read, and a negative size of them means that there are none. A negative
		// size of the symbols means that the module has no symbols: its methods have no debug info.
		[Theory]
		[InlineData(WindowsPdbFile.DbiModule.OldLinesSizeOffset, true)]
		[InlineData(WindowsPdbFile.DbiModule.SymbolsSizeOffset, false)]
		public void NegativeSizeInAModule(int sizeOffset, bool hasSequencePoints) {
			SkipUnlessWindows();
			List<string> original;
			using (var module = Load(Compiled.Pdb!))
				original = GetSequencePoints(module);
			Assert.NotEmpty(original);

			var pdb = Change(file => WindowsPdbFile.WriteUInt32(file.Streams[WindowsPdbFile.DbiStream]!, file.GetCodeModule().EntryOffset + sizeOffset, 0x80000000));
			using (var module = Load(pdb)) {
				Assert.NotNull(module.PdbState);
				if (hasSequencePoints)
					Assert.Equal(original, GetSequencePoints(module));
				else
					Assert.Empty(GetSequencePoints(module));
			}
		}

		// A document's language, checksum and source code are in its stream (/src/files/ and the name). If the
		// stream is deleted or its index isn't valid, the document has no stream: it only has its name.
		// Fixed in this commit: the PDB wasn't used.
		[Theory, InlineData(-1), InlineData(0x7FFF), InlineData(0x10000)]
		public void DocumentWithoutAStreamOnlyHasItsName(int streamIndex) {
			SkipUnlessWindows();
			List<string> original;
			using (var module = Load(Compiled.Pdb!))
				original = GetSequencePoints(module);

			var pdb = Change(file => {
				if (streamIndex < 0)
					file.Streams[file.GetNamedStream("/src/files/second.cs")] = null;
				else
					file.SetNamedStream("/src/files/second.cs", (uint)streamIndex);
			});
			using (var module = Load(pdb)) {
				Assert.Equal(original, GetSequencePoints(module));
				var documents = module.PdbState!.Documents.ToList();
				var first = documents.Single(a => a.Url.EndsWith("first.cs", StringComparison.Ordinal));
				Assert.Equal(PdbDocumentConstants.LanguageCSharp, first.Language);
				Assert.NotEmpty(first.CheckSum);
				var second = documents.Single(a => a.Url.EndsWith("second.cs", StringComparison.Ordinal));
				// The native reader returns C++ too
				Assert.Equal(new Guid("3A12D0B7-C26C-11D0-B442-00A0244A1DD2"), second.Language);
				Assert.Equal(Guid.Empty, second.CheckSumAlgorithmId);
				Assert.Empty(second.CheckSum);
				Assert.Empty(second.CustomDebugInfos);
			}
		}

		static List<string> GetDocuments(ModuleDef module) =>
			module.PdbState!.Documents.Select(a => $"{Path.GetFileName(a.Url)} {a.Language} {a.LanguageVendor} {a.DocumentType} {a.CheckSumAlgorithmId} {BitConverter.ToString(a.CheckSum)} {a.CustomDebugInfos.Count}").ToList();

		static CompiledAssembly WriteWithUnusedDocument(byte[] checkSum, byte[] sourceCode) {
			using (var module = Load(Compiled.Pdb!)) {
				var unused = new PdbDocument(@"C:\dir\Unused.cs", PdbDocumentConstants.LanguageCSharp, PdbDocumentConstants.LanguageVendorMicrosoft,
					PdbDocumentConstants.DocumentTypeText, PdbDocumentConstants.HashSHA256, checkSum);
				unused.CustomDebugInfos.Add(new PdbEmbeddedSourceCustomDebugInfo(sourceCode));
				module.PdbState!.Add(unused);
				return Write(module);
			}
		}

		// A document that no sequence point uses (eg. a file with only enums or interfaces) is written, and it's
		// read like the native reader reads it: the documents are in the source header stream. They're returned
		// in the order in which they were defined.
		[Fact]
		public void DocumentWithoutSequencePointsIsWrittenAndRead() {
			SkipUnlessWindows();
			var checkSum = Enumerable.Range(1, 32).Select(a => (byte)a).ToArray();
			var sourceCode = new byte[] { 0, 0, 0, 0 }.Concat(Encoding.UTF8.GetBytes("enum E { }")).ToArray();
			var written = WriteWithUnusedDocument(checkSum, sourceCode);

			List<string> managed;
			using (var module = Load(written.Image, written.Pdb!)) {
				var documents = module.PdbState!.Documents.ToList();
				Assert.Equal(new[] { "first.cs", "second.cs", "Unused.cs" }, documents.Select(a => Path.GetFileName(a.Url)));
				var unused = documents[2];
				Assert.Equal(@"C:\dir\Unused.cs", unused.Url);
				Assert.Equal(PdbDocumentConstants.LanguageCSharp, unused.Language);
				Assert.Equal(PdbDocumentConstants.HashSHA256, unused.CheckSumAlgorithmId);
				Assert.Equal(checkSum, unused.CheckSum);
				Assert.Equal(sourceCode, Assert.Single(unused.CustomDebugInfos.OfType<PdbEmbeddedSourceCustomDebugInfo>()).SourceCodeBlob);
				managed = GetDocuments(module);
			}
			using (var module = Load(written.Image, written.Pdb!, PdbReaderOptions.MicrosoftComReader))
				Assert.Equal(GetDocuments(module), managed);
		}

		// The source header stream is optional and it isn't needed to read the documents of the sequence points:
		// if it's deleted or if it's too short, the other documents aren't returned
		[Theory]
		[InlineData(-1)]
		[InlineData(0)]
		[InlineData(63)]
		[InlineData(64)]
		[InlineData(75)]
		[InlineData(76)]
		[InlineData(100)]
		public void DeletedOrTruncatedSourceHeaderStreamIsNotAnError(int size) {
			SkipUnlessWindows();
			var written = WriteWithUnusedDocument(new byte[32], new byte[] { 0, 0, 0, 0, (byte)'x' });
			List<string> original;
			using (var module = Load(written.Image, written.Pdb!))
				original = GetSequencePoints(module);
			var pdb = Change(written.Pdb!, file => {
				int index = file.GetNamedStream("/src/headerblock");
				file.Streams[index] = size < 0 ? null : file.Streams[index]!.Take(size).ToArray();
			});
			using (var module = Load(written.Image, pdb)) {
				Assert.Equal(original, GetSequencePoints(module));
				var urls = module.PdbState!.Documents.Select(a => Path.GetFileName(a.Url)).ToList();
				Assert.Contains("first.cs", urls);
				Assert.Contains("second.cs", urls);
				Assert.True(urls.Count is 2 or 3, $"{urls.Count} documents");
			}
		}

		// An empty DBI stream has no modules, so the PDB has no debug info of any method
		[Fact]
		public void EmptyDbiStreamHasNoModules() {
			SkipUnlessWindows();
			var pdb = Change(file => file.Streams[WindowsPdbFile.DbiStream] = Array.Empty<byte>());
			using (var module = Load(pdb)) {
				Assert.NotNull(module.PdbState);
				Assert.Empty(GetSequencePoints(module));
				// The documents aren't in the DBI stream
				Assert.Equal(new[] { "first.cs", "second.cs" }, module.PdbState.Documents.Select(a => Path.GetFileName(a.Url)));
			}
		}

		// Invalid PDBs that aren't used: a stream that must exist doesn't, or the name map can't be read
		[Theory]
		[InlineData("DBI stream deleted")]
		[InlineData("name map bit vector too big")]
		[InlineData("name map deleted bit vector too big")]
		[InlineData("too many streams")]
		public void InvalidPdbIsNotUsed(string change) {
			SkipUnlessWindows();
			Assert.True(IsLoaded(Compiled.Image, Change(file => { })));

			byte[] pdb;
			if (change == "too many streams") {
				pdb = Change(file => { });
				WindowsPdbFile.SetStreamCount(pdb, 0x10000000);
			}
			else {
				pdb = Change(file => {
					var info = file.Streams[WindowsPdbFile.PdbInfoStream]!;
					switch (change) {
					case "DBI stream deleted":
						file.Streams[WindowsPdbFile.DbiStream] = null;
						break;
					case "name map bit vector too big":
						WindowsPdbFile.WriteUInt32(info, file.GetPresentWordsOffset(), 0x10000000);
						break;
					case "name map deleted bit vector too big": {
						int pos = file.GetPresentWordsOffset();
						pos += 4 + (int)WindowsPdbFile.ReadUInt32(info, pos) * 4;
						Assert.Equal(0U, WindowsPdbFile.ReadUInt32(info, pos));
						WindowsPdbFile.WriteUInt32(info, pos, 0x10000000);
						break;
					}
					default:
						throw new InvalidOperationException();
					}
				});
			}

			Assert.False(IsLoaded(Compiled.Image, pdb));
		}

		// Fixed in this commit: the whole PDB was rejected, and the native reader only loses the invalid part
		[Theory]
		[InlineData("no string table")]
		[InlineData("documents share a stream")]
		[InlineData("document with an invalid checksum size")]
		public void OnlyTheInvalidPartOfAPdbIsLost(string change) {
			SkipUnlessWindows();
			var pdb = Change(file => {
				switch (change) {
				case "no string table": {
					var info = file.Streams[WindowsPdbFile.PdbInfoStream]!;
					int names = WindowsPdbFile.NamesSizeOffset + 4;
					int pos = Encoding.ASCII.GetString(info, names, (int)WindowsPdbFile.ReadUInt32(info, WindowsPdbFile.NamesSizeOffset)).IndexOf("/names\0", StringComparison.Ordinal);
					Assert.True(pos >= 0);
					info[names + pos + 5] = (byte)'z';
					break;
				}
				case "documents share a stream":
					file.SetNamedStream("/src/files/second.cs", (uint)file.GetNamedStream("/src/files/first.cs"));
					break;
				case "document with an invalid checksum size":
					// Four GUIDs, then the size of the checksum
					WindowsPdbFile.WriteUInt32(file.Streams[file.GetNamedStream("/src/files/second.cs")]!, 4 * 16, 0x7FFFFFFF);
					break;
				default:
					throw new InvalidOperationException();
				}
			});
			using (var module = Load(Compiled.Image, pdb)) {
				Assert.NotNull(module.PdbState);
				var bodies = module.GetTypes().SelectMany(a => a.Methods).Select(a => a.Body).Where(a => a is not null).ToList();
				Assert.Contains(bodies, a => a!.PdbMethod is not null);
				bool hasSequencePoints = bodies.Any(a => a!.GetSequencePointOfEveryInstruction().Any(b => b is not null));
				Assert.Equal(change != "no string table", hasSequencePoints);
				if (change != "no string table") {
					// Only one of them has a checksum
					Assert.Equal(new[] { "first.cs", "second.cs" }, module.PdbState.Documents.Select(a => Path.GetFileName(a.Url)).OrderBy(a => a, StringComparer.Ordinal));
					Assert.Single(module.PdbState.Documents, a => a.CheckSum.Length != 0);
				}
			}
		}
	}
}
