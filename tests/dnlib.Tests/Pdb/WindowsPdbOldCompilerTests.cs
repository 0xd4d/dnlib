// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.Symbols;
using dnlib.TestUtils;
using Xunit;
using static dnlib.Tests.Pdb.CraftedWindowsPdb;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// Things that compilers older than Roslyn write to Windows PDBs (found with the PDBs of old NuGet packages). Only the managed
	/// reader is used, so the tests don't need Windows.
	/// </summary>
	public class WindowsPdbOldCompilerTests {
		const string Source = @"
public class C {
	public static object M(object a) {
		object b = a;
		System.Console.WriteLine(b);
		return b;
	}
	public class N { }
}
";
		static readonly byte[] image = CSharpCompiler.Compile(Source, new CSharpCompilerOptions { Optimize = false }).Image;

		static MethodDef GetMethod(ModuleDef module) => module.Find("C", isReflectionName: true)!.FindMethod("M")!;

		static uint GetCodeSize(CilBody body) => body.Instructions.Last().Offset + (uint)body.Instructions.Last().GetSize();

		// A PDB with method M. records: gets the offset of the first record in the module stream
		static byte[] CreatePdb(ModuleDef module, Func<int, byte[]> records, bool isCSharp) {
			var method = GetMethod(module);
			var strings = new Strings();
			uint codeSize = GetCodeSize(method.Body!);
			// The function's record is 2 + 41 bytes and is at offset 4
			var function = Function(method.MDToken.Raw, 0, codeSize, 4, records(4 + 2 + 41));
			var lines = Concat(FileInfo(new[] { strings.Add("a.cs") }), Lines(0, codeSize, new[] { (0U, 0U, 1U) }));
			if (!isCSharp)
				return Create(Encoding.ASCII.GetBytes("/names\0"), [new NamedStream(0, StringTableStream)], strings.ToTable(), function, lines);
			// Language, vendor, type and checksum algorithm, no checksum and no source code
			var document = Concat(PdbDocumentConstants.LanguageCSharp.ToByteArray(), PdbDocumentConstants.LanguageVendorMicrosoft.ToByteArray(), new byte[16 + 16 + 4 + 4]);
			return Create(Encoding.ASCII.GetBytes("/names\0/src/files/a.cs\0"), [new NamedStream(0, StringTableStream), new NamedStream(7, 6)], strings.ToTable(), function, lines, document);
		}

		static void ReadPdb(Func<ModuleDef, Func<int, byte[]>> records, Action<MethodDef> check, Action<ModuleDef>? change = null, bool isCSharp = false, byte[]? image = null) {
			image ??= WindowsPdbOldCompilerTests.image;
			using var module = ModuleDefMD.Load(image, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			change?.Invoke(module);
			byte[] pdb;
			using (var other = ModuleDefMD.Load(image, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
				pdb = CreatePdb(other, records(other), isCSharp);
			module.LoadPdb(Read(pdb));
			var method = GetMethod(module);
			_ = method.Body;
			check(method);
		}

		// The custom debug info of a method: version 4, the number of records, and a record of version 4
		static byte[] CustomDebugInfo(byte kind, byte[] payload) =>
			Attribute("MD2", Concat([4, 1, 0, 0], [4, kind, 0, 0], LittleEndian.GetBytes(8 + payload.Length), payload));

		// Fixed in this commit: a name without a zero char at the end and a type name with a namespace weren't found
		[Theory]
		[InlineData("", "N", "N", true)]
		[InlineData("", "N", "N", false)]
		[InlineData("", "N`1", "N", false)]
		[InlineData("<System.Collections.IEnumerable", "GetEnumerator>d__0", "<System.Collections.IEnumerable.GetEnumerator>d__0", true)]
		[InlineData("<A.B", "M>d__0`2", "<A.B.M>d__0", false)]
		public void StateMachineTypeIsFound(string typeNamespace, string typeName, string name, bool zeroChar) {
			ReadPdb(module => start => {
				var data = Encoding.Unicode.GetBytes(name + (zeroChar ? "\0" : ""));
				// The size of a record is a multiple of 4. If there's no zero char, there's also no padding.
				return CustomDebugInfo(4, zeroChar && data.Length % 4 != 0 ? Concat(data, new byte[2]) : data);
			}, method => {
				var info = Assert.IsType<PdbStateMachineTypeNameCustomDebugInfo>(Assert.Single(method.CustomDebugInfos));
				Assert.Same(method.DeclaringType!.NestedTypes.Single(), info.Type);
			}, image: CreateImage(typeNamespace, typeName));
		}

		static byte[] CreateImage(string typeNamespace, string typeName) {
			using var module = ModuleDefMD.Load(image, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			var type = module.Find("C", isReflectionName: true)!.NestedTypes.Single();
			type.Namespace = typeNamespace;
			type.Name = typeName;
			var stream = new MemoryStream();
			module.Write(stream);
			return stream.ToArray();
		}

		// The PDB has the name of the state machine type in the file. Fixed in this commit: it was looked up with the current
		// names and the current declaring type of the method.
		[Theory, InlineData("rename the type"), InlineData("swap the names"), InlineData("move the method"), InlineData("move the type")]
		public void StateMachineTypeIsFoundIfItWasRenamedOrMoved(string what) {
			TypeDef? expected = null;
			ReadPdb(module => start => CustomDebugInfo(4, Encoding.Unicode.GetBytes("N\0")), method =>
				Assert.Same(expected, Assert.IsType<PdbStateMachineTypeNameCustomDebugInfo>(Assert.Single(method.CustomDebugInfos)).Type),
			module => {
				var declaringType = module.Find("C", isReflectionName: true)!;
				expected = declaringType.NestedTypes.Single();
				switch (what) {
				case "rename the type":
					expected.Name = "Renamed";
					break;
				case "swap the names":
					expected.Name = "Renamed";
					declaringType.NestedTypes.Insert(0, new TypeDefUser("N"));
					break;
				case "move the method":
					// GetMethod() searches the type that's called C
					var method = GetMethod(module);
					declaringType.Methods.Remove(method);
					declaringType.Name = "Old";
					var newType = new TypeDefUser("C");
					newType.Methods.Add(method);
					module.Types.Add(newType);
					break;
				case "move the type":
					declaringType.NestedTypes.Remove(expected);
					module.Types.Add(expected);
					break;
				}
			});
		}

		// Fixed in this commit: the record was ignored if a scope was empty
		[Fact]
		public void HoistedLocalScopeCanBeEmpty() {
			ReadPdb(module => start => {
				var body = GetMethod(module).Body!;
				uint first = body.Instructions[1].Offset, second = body.Instructions[2].Offset, codeSize = GetCodeSize(body);
				return CustomDebugInfo(3, Concat([.. new uint[] { 4, first, second - 1, 0, 0, second, second - 1, codeSize, codeSize - 1 }.Select(a => LittleEndian.GetBytes(a))]));
			}, method => {
				var scopes = Assert.IsType<PdbStateMachineHoistedLocalScopesCustomDebugInfo>(Assert.Single(method.CustomDebugInfos)).Scopes;
				var instructions = method.Body!.Instructions;
				Assert.Equal(4, scopes.Count);
				Assert.Same(instructions[1], scopes[0].Start);
				Assert.Same(instructions[2], scopes[0].End);
				Assert.True(scopes[1].IsSynthesizedLocal);
				Assert.Same(instructions[2], scopes[2].Start);
				Assert.Same(instructions[2], scopes[2].End);
				Assert.Same(instructions.Last(), scopes[3].Start);
				Assert.Same(instructions.Last(), scopes[3].End);
			});
		}

		// Fixed in this commit: the record was ignored if a local had index -1
		[Fact]
		public void DynamicLocalCanHaveNoIndex() {
			static byte[] Local(int index, string name) => Concat([1], new byte[63], LittleEndian.GetBytes(1), LittleEndian.GetBytes(index),
				Encoding.Unicode.GetBytes(name.PadRight(64, '\0')));
			ReadPdb(module => start => CustomDebugInfo(5, Concat(LittleEndian.GetBytes(2), Local(-1, "x"), Local(1, "y"))), method => {
				var locals = Assert.IsType<PdbDynamicLocalsCustomDebugInfo>(Assert.Single(method.CustomDebugInfos)).Locals;
				Assert.Equal(new[] { "x", "y" }, locals.Select(a => a.Name));
				Assert.Null(locals[0].Local);
				Assert.Same(method.Body!.Variables[1], locals[1].Local);
			});
		}

		// Fixed in this commit: only 256 nested scopes were read, the F# compiler writes more
		[Theory, InlineData(300, 300), InlineData(1000, 1000), InlineData(1200, 1000)]
		public void ScopesCanBeNested(int depth, int expected) {
			ReadPdb(module => start => {
				uint codeSize = GetCodeSize(GetMethod(module).Body!);
				// All scopes end at the end of the last one
				return Concat([.. Enumerable.Range(0, depth).Select(a => Block(start + depth * BlockSize, 0, codeSize))]);
			}, method => {
				int count = -1;
				for (var scope = method.Body!.PdbMethod!.Scope; scope is not null; scope = scope.Scopes.SingleOrDefault())
					count++;
				Assert.Equal(expected, count);
			});
		}

		// Fixed in this commit: the C# compiler of .NET Framework 1.1 writes the last offset of a scope, like the Visual Basic compiler. The
		// scope ended one instruction too early, or at the end of the method.
		[Theory, InlineData("v1.1.4322"), InlineData("v2.0.50727")]
		public void ScopeEndOfNet11IsInclusive(string runtimeVersion) {
			bool isInclusive = runtimeVersion[1] == '1';
			ReadPdb(module => start => {
				var instructions = GetMethod(module).Body!.Instructions;
				return Block(start + BlockSize, 0, instructions[2].Offset - (isInclusive ? 1U : 0));
			}, method => {
				Assert.Same(method.Body!.Instructions[2], method.Body.PdbMethod!.Scope!.Scopes.Single().End);
			}, module => module.RuntimeVersion = runtimeVersion, isCSharp: true);
		}

		// Fixed in this commit: Visual Basic compilers older than Roslyn write the offset of the scope's last instruction (the end is
		// inclusive). If it has more than one byte, the scope ended at the end of the method. It could then be bigger than its
		// parent scope, which is an error when the PDB is written.
		[Fact]
		public void ScopeEndCanBeInTheLastInstruction() {
			static bool isCall(Instruction a) => a.OpCode.Code == Code.Call;
			ReadPdb(module => start => {
				var call = GetMethod(module).Body!.Instructions.Single(isCall);
				Assert.Equal(5, call.GetSize());
				return Block(start + BlockSize, 0, call.Offset + 1);
			}, method => {
				var instructions = method.Body!.Instructions;
				Assert.Same(instructions[instructions.IndexOf(instructions.Single(isCall)) + 1], method.Body.PdbMethod!.Scope!.Scopes.Single().End);
			}, isCSharp: true);
		}

		// Fixed in this commit: ilasm writes a method without code (eg. an abstract method) with size 0 and the address of the next
		// method. The next method's sequence points were the ones of the method without code.
		[Theory, InlineData(true), InlineData(false)]
		public void MethodWithoutCodeHasTheAddressOfTheNextMethod(bool emptyMethodIsFirst) {
			const int recordSize = 2 + 41;
			var strings = new Strings();
			var functions = new[] { (token: 0x06000002U, size: 0U), (token: 0x06000001U, size: 2U) };
			if (!emptyMethodIsFirst)
				Array.Reverse(functions);
			var symbols = Concat([.. functions.Select((a, i) => Function(a.token, 0, a.size, 4 + i * recordSize))]);
			var lines = OneMethodLines(strings);
			var pdb = Create(Encoding.ASCII.GetBytes("/names\0"), [new NamedStream(0, StringTableStream)], strings.ToTable(), symbols, lines);

			using var module = LoadOneMethodModule(pdb);
			Assert.Equal(OneMethodLine, GetOneMethodSequencePoint(module)?.StartLine);
		}

		// Fixed in this commit: if there's one block too many, it was the block of a function with another size
		[Fact]
		public void DuplicateLineBlockIsNotTheBlockOfAnotherFunction() {
			var strings = new Strings();
			// The method with the token of M1 has another size than the line blocks
			var symbols = Concat(Function(0x06000001, 0, 0, 4), Function(0x06000002, 0, 2, 4 + 2 + 41));
			var block = Lines(0, 2, new[] { (0U, 0U, (uint)OneMethodLine) });
			var lines = Concat(OneMethodLines(strings), block);

			AssertMethodHasNoSequencePoint(Create(Encoding.ASCII.GetBytes("/names\0"), [new NamedStream(0, StringTableStream)], strings.ToTable(), symbols, lines));
		}

		// Fixed in this commit: JScript's compiler sets the entry point twice. The first one was used.
		[Fact]
		public void TheLastEntryPointIsUsed() {
			static byte[] PublicSymbol(uint token, string name) {
				var data = Concat(LittleEndian.GetBytes((ushort)0x110E), new byte[4], LittleEndian.GetBytes(token), new byte[2], Encoding.ASCII.GetBytes(name + "\0"));
				return Concat(LittleEndian.GetBytes((ushort)data.Length), data);
			}
			var records = Concat(PublicSymbol(0x06000003, "COM+_Entry_Point"), PublicSymbol(0x06000002, "COM+_Entry_Point"), PublicSymbol(0x06000001, "Other"));

			Assert.Equal(0x06000002, Read(CreateWithSymbolRecords(records)).UserEntryPoint);
		}

		// Fixed in this commit: an overflow in a checked build. The scope's end is inclusive and there's no offset after it.
		[Fact]
		public void InclusiveScopeEndCanBeTheMaxOffset() {
			ReadPdb(module => start => Block(start + BlockSize, 0, int.MaxValue),
				method => Assert.Null(method.Body!.PdbMethod!.Scope!.Scopes.Single().End), module => module.RuntimeVersion = "v1.1.4322", isCSharp: true);
		}

		// Fixed in this commit: they were empty. The native reader returns C++ if the file has no document info.
		[Fact]
		public void FileWithoutDocumentInfoIsACppFile() {
			ReadPdb(module => start => Array.Empty<byte>(), method => {
				var document = method.Body!.GetSequencePoint(method.Body.Instructions[0])!.Document;
				Assert.Equal(new Guid("3A12D0B7-C26C-11D0-B442-00A0244A1DD2"), document.Language);
				Assert.Equal(PdbDocumentConstants.LanguageVendorMicrosoft, document.LanguageVendor);
			});
		}
	}
}
