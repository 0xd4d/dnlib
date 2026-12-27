// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// What dnlib reads from a portable PDB: the special cases that <see cref="PortablePdbRoundTripTests"/>
	/// doesn't check, and PDB files that the C# compiler doesn't create.
	/// </summary>
	public class PortablePdbReaderTests {
		static Dictionary<string, PdbConstant> ReadConstants(ModuleDef module) =>
			DebugInfoSource.GetRootScope(module, "Constants").Constants.ToDictionary(a => a.Name);


		// A body from an IMethodDecrypter: the last instruction (the biggest offset) is moved to the start
		sealed class LastInstructionFirstDecrypter : IMethodDecrypter {
			readonly ModuleDefMD source;
			readonly uint rid;
			public LastInstructionFirstDecrypter(ModuleDefMD source, uint rid) {
				this.source = source;
				this.rid = rid;
			}

			public bool GetMethodBody(uint rid, dnlib.PE.RVA rva, IList<dnlib.DotNet.Parameter> parameters, GenericParamContext gpContext, out dnlib.DotNet.Emit.MethodBody methodBody) {
				methodBody = null!;
				if (rid != this.rid)
					return false;
				var body = ((MethodDef)source.ResolveToken(0x06000000 + rid)!).Body!;
				var last = body.Instructions[body.Instructions.Count - 1];
				body.Instructions.RemoveAt(body.Instructions.Count - 1);
				body.Instructions.Insert(0, last);
				methodBody = body;
				return true;
			}
		}

		// Fixed in this commit: the search for an instruction in a body whose offsets aren't sorted stopped at the first
		// instruction with a bigger offset, and it found nothing if the offset was bigger than the last instruction's
		// offset: such sequence points were lost.
		[Fact]
		public void SequencePointsOfADecryptedBodyWithUnsortedOffsetsAreFound() {
			static string[] GetSequencePoints(MethodDef method) =>
				[.. method.Body!.GetSequencePoints().Select(a => $"{a.Key.Offset:X4} {a.Value.StartLine}").OrderBy(a => a, StringComparer.Ordinal)];
			string[] expected;
			uint rid;
			using (var module = DebugInfoSource.Load()) {
				var method = DebugInfoSource.GetMethod(module, "Sum");
				rid = method.Rid;
				expected = GetSequencePoints(method);
			}
			Assert.True(expected.Length >= 3);

			using (var source = ModuleDefMD.Load(DebugInfoSource.Compiled.Image))
			using (var module = DebugInfoSource.Load()) {
				module.MethodDecrypter = new LastInstructionFirstDecrypter(source, rid);
				var method = DebugInfoSource.GetMethod(module, "Sum");
				Assert.True(method.Body!.Instructions[0].Offset > method.Body.Instructions[1].Offset);
				Assert.Equal(expected, GetSequencePoints(method));
			}
		}

		// The async method's MoveNext() has custom debug info with instruction offsets: where it awaits and resumes,
		// and the scopes of its hoisted locals. Fixed in this commit: those instructions were only looked for with
		// a binary search, so with unsorted offsets some weren't found and the custom debug info was lost.
		[Fact]
		public void CustomDebugInfosOfADecryptedBodyWithUnsortedOffsetsAreFound() {
			static MethodDef GetMoveNext(ModuleDef module) =>
				module.Find("Code", isReflectionName: true)!.NestedTypes.Single(a => a.Name.Contains("<Async>")).FindMethod("MoveNext")!;
			static string[] GetOffsets(MethodDef method) {
				var body = method.Body!;
				var result = new List<string>();
				foreach (var info in method.CustomDebugInfos) {
					if (info is PdbAsyncMethodCustomDebugInfo asyncInfo) {
						result.Add($"catch {asyncInfo.CatchHandlerInstruction?.Offset:X4}");
						result.AddRange(asyncInfo.StepInfos.Select(a => $"await {a.YieldInstruction.Offset:X4} {a.BreakpointInstruction.Offset:X4}"));
					}
					else if (info is PdbStateMachineHoistedLocalScopesCustomDebugInfo scopes)
						result.AddRange(scopes.Scopes.Select(a => $"scope {a.Start?.Offset:X4} {a.End?.Offset:X4}"));
				}
				return [.. result];
			}
			string[] expected;
			uint rid;
			using (var module = DebugInfoSource.Load()) {
				var method = GetMoveNext(module);
				rid = method.Rid;
				expected = GetOffsets(method);
			}
			Assert.Contains(expected, a => a.StartsWith("await ", StringComparison.Ordinal));
			Assert.Contains(expected, a => a.StartsWith("scope ", StringComparison.Ordinal));

			using (var source = ModuleDefMD.Load(DebugInfoSource.Compiled.Image))
			using (var module = DebugInfoSource.Load()) {
				module.MethodDecrypter = new LastInstructionFirstDecrypter(source, rid);
				var method = GetMoveNext(module);
				Assert.True(method.Body!.Instructions[0].Offset > method.Body.Instructions[1].Offset);
				Assert.Equal(expected, GetOffsets(method));
			}
		}

		[Fact]
		public void ConstantsHaveTheirValues() {
			using var module = DebugInfoSource.Load();
			var constants = ReadConstants(module);

			Assert.Null(constants["NoArray"].Value);
			Assert.Null(constants["NoList"].Value);
			Assert.Null(constants["NoString"].Value);
			Assert.Equal((byte)1, constants["NestedInGeneric"].Value);
			Assert.Equal(5, constants["FromAnotherAssembly"].Value);
			Assert.Equal(12.5m, constants["Price"].Value);
			Assert.Equal('x', constants["Letter"].Value);
		}

		[Fact]
		public void ConstantsHaveTheirTypes() {
			using var module = DebugInfoSource.Load();
			var constants = ReadConstants(module);

			// Fixed in e23ef7b1: the compiler stores an array type as a TypeSpec, and the constant's type
			// was a class with that TypeSpec as its "name"
			Assert.IsType<SZArraySig>(constants["NoArray"].Type);
			Assert.Equal("System.Int32[]", constants["NoArray"].Type!.FullName);
			Assert.IsType<GenericInstSig>(constants["NoList"].Type);
			Assert.Equal("System.Collections.Generic.List`1<System.String>", constants["NoList"].Type!.FullName);
			Assert.Equal(ElementType.String, constants["NoString"].Type!.ElementType);
			Assert.Equal("Generic`1/Kind<System.Int32>", constants["NestedInGeneric"].Type!.FullName);
			Assert.Equal("System.Decimal", constants["Price"].Type!.FullName);
			Assert.Equal(ElementType.Char, constants["Letter"].Type!.ElementType);
		}

		// Fixed in 2acb8ac1: the reader had to find the enum's assembly to know that it's an enum. The file only
		// says that the type is System.DayOfWeek and that the value is an Int32.
		[Fact]
		public void EnumConstantIsReadWithoutTheEnumsAssembly() {
			using var module = DebugInfoSource.Load();
			// Nothing can be resolved: there's no assembly resolver
			Assert.Null(module.Context.AssemblyResolver.Resolve(module.CorLibTypes.AssemblyRef, module));

			var constant = ReadConstants(module)["FromAnotherAssembly"];

			var type = Assert.IsType<ValueTypeSig>(constant.Type);
			Assert.Equal("System.DayOfWeek", type.FullName);
			Assert.Equal(5, constant.Value);
		}

		// The indexes of the flags that are true
		static int[] GetDynamicParts(PdbLocal local) {
			var flags = Assert.IsType<PdbDynamicLocalVariablesCustomDebugInfo>(Assert.Single(local.CustomDebugInfos)).Flags;
			return [.. Enumerable.Range(0, flags.Length).Where(a => flags[a])];
		}

		[Fact]
		public void DynamicLocalsAndTupleElementNamesAreRead() {
			using var module = DebugInfoSource.Load();
			var anything = DebugInfoSource.GetLocal(module, "SpecialLocals", "anything");
			var map = DebugInfoSource.GetLocal(module, "SpecialLocals", "map");
			var pair = DebugInfoSource.GetLocal(module, "SpecialLocals", "pair");

			// One flag for every part of the type: 'dynamic' is the type itself, or the third part of
			// Dictionary, String, Object. The flags are stored as bits, so there are 8 flags for every byte.
			Assert.Equal(new[] { 0 }, GetDynamicParts(anything));
			Assert.Equal(new[] { 2 }, GetDynamicParts(map));
			Assert.Equal(new[] { "first", "second" }, Assert.IsType<PortablePdbTupleElementNamesCustomDebugInfo>(Assert.Single(pair.CustomDebugInfos)).Names);
		}

		// The kinds of custom debug info of all methods of the module
		internal static HashSet<PdbCustomDebugInfoKind> GetMethodCustomDebugInfoKinds(ModuleDef module) =>
			[.. module.GetTypes().SelectMany(a => a.Methods).SelectMany(a => a.CustomDebugInfos).Select(a => a.Kind)];

		// The compiler writes this for a debug build, so the debugger can change the code of a running program
		[Fact]
		public void EditAndContinueDebugInfoIsRead() {
			using var module = DebugInfoSource.Load();
			var kinds = GetMethodCustomDebugInfoKinds(module);

			Assert.Contains(PdbCustomDebugInfoKind.EditAndContinueLocalSlotMap, kinds);
			Assert.Contains(PdbCustomDebugInfoKind.EditAndContinueLambdaMap, kinds);
			Assert.Contains(PdbCustomDebugInfoKind.EditAndContinueStateMachineStateMap, kinds);
			Assert.Contains(PdbCustomDebugInfoKind.AsyncMethod, kinds);
			Assert.Contains(PdbCustomDebugInfoKind.StateMachineHoistedLocalScopes, kinds);

			var lambda = DebugInfoSource.GetMethod(module, "Lambda");
			Assert.Contains(lambda.CustomDebugInfos, a => a is PdbEditAndContinueLambdaMapCustomDebugInfo info && info.Data.Length != 0);
			Assert.Contains(lambda.CustomDebugInfos, a => a is PdbEditAndContinueLocalSlotMapCustomDebugInfo info && info.Data.Length != 0);
		}

		// The rows of a LocalScope table for the SRM-created PDB files below
		sealed class ScopeRow {
			public string MethodName = string.Empty;
			public int StartOffset;
			public int Length;
			// The name of the scope's only local variable (its index is 0), or null if it has none
			public string? LocalName;
		}

		// Creates a portable PDB for DebugInfoSource's assembly that only has LocalScope and LocalVariable rows.
		// System.Reflection.Metadata writes it, so it can have what the C# compiler and dnlib's writer never write.
		static byte[] CreatePdbWithScopes(params ScopeRow[] scopes) {
			var compiled = DebugInfoSource.Compiled;
			var builder = new MetadataBuilder();
			ImmutableArray<int> moduleRowCounts;
			using (var peReader = new PEReader(ImmutableArray.Create(compiled.Image))) {
				var metadata = peReader.GetMetadataReader();
				moduleRowCounts = [.. Enumerable.Range(0, MetadataTokens.TableCount).Select(a => metadata.GetTableRowCount((TableIndex)a))];

				// The rows must be sorted by method, then by start offset, then by length (longest first)
				int nextLocal = 1;
				foreach (var scope in scopes) {
					var method = metadata.MethodDefinitions.Single(a => metadata.GetString(metadata.GetMethodDefinition(a).Name) == scope.MethodName);
					builder.AddLocalScope(method, default, MetadataTokens.LocalVariableHandle(nextLocal), MetadataTokens.LocalConstantHandle(1), scope.StartOffset, scope.Length);
					if (scope.LocalName is not null) {
						builder.AddLocalVariable(LocalVariableAttributes.None, index: 0, builder.GetOrAddString(scope.LocalName));
						nextLocal++;
					}
				}
			}

			// dnlib only uses a PDB that has the ID that's stored in the PE file
			BlobContentId pdbId;
			using (var originalPdb = MetadataReaderProvider.FromPortablePdbImage(ImmutableArray.Create(compiled.Pdb)))
				pdbId = new BlobContentId(originalPdb.GetMetadataReader().DebugMetadataHeader!.Id);

			var pdbBuilder = new PortablePdbBuilder(builder, moduleRowCounts, entryPoint: default, idProvider: _ => pdbId);
			var pdb = new BlobBuilder();
			pdbBuilder.Serialize(pdb);
			return pdb.ToArray();
		}

		static ModuleDefMD LoadWithPdb(byte[] pdb) => RoundTrip.LoadWithPdb(DebugInfoSource.Compiled.Image, pdb);

		// The data of a debug directory entry is read from its file offset, like the CLR and System.Reflection.Metadata do it. The RVA
		// is only used if there's no valid data at the file offset. Fixed in this commit: the RVA was used if it wasn't 0.
		[Theory]
		[InlineData(true, 0)]
		[InlineData(false, 0x7FFFFFFF)]
		// It's in the file, but the data there isn't valid (a tool moved the sections)
		[InlineData(false, 0x40)]
		public void PdbIsFoundIfTheRvaOrTheFileOffsetOfTheDebugDataIsWrong(bool wrongRva, int wrongOffset) {
			var image = (byte[])DebugInfoSource.Compiled.Image.Clone();
			using (var peImage = new dnlib.PE.PEImage(image)) {
				foreach (var directory in peImage.ImageDebugDirectories) {
					// AddressOfRawData, PointerToRawData
					if (wrongRva)
						LittleEndian.GetBytes((uint)peImage.ImageSectionHeaders[0].VirtualAddress).CopyTo(image, (int)directory.StartOffset + 20);
					if (wrongOffset != 0)
						LittleEndian.GetBytes(wrongOffset).CopyTo(image, (int)directory.StartOffset + 24);
				}
			}
			using var module = RoundTrip.LoadWithPdb(image, DebugInfoSource.Compiled.Pdb!);
			Assert.NotEmpty(module.PdbState!.Documents);
		}

		// Fixed in this commit: a scope that starts inside an instruction had no start instruction, and the file couldn't be
		// written. A scope after the last instruction has none, and it's not an error if it's written.
		[Fact]
		public void ScopeThatStartsInsideOrAfterAnInstruction() {
			Instruction inside, next;
			uint codeSize;
			using (var module = DebugInfoSource.Load()) {
				var instructions = DebugInfoSource.GetMethod(module, "Sum").Body!.Instructions;
				inside = instructions.First(a => a.GetSize() > 1);
				next = instructions[instructions.IndexOf(inside) + 1];
				var last = instructions[instructions.Count - 1];
				codeSize = last.Offset + (uint)last.GetSize();
			}
			var pdb = CreatePdbWithScopes(
				new ScopeRow { MethodName = "Sum", StartOffset = 0, Length = (int)codeSize + 10 },
				new ScopeRow { MethodName = "Sum", StartOffset = (int)inside.Offset + 1, Length = (int)(codeSize - inside.Offset) - 1, LocalName = "inside" },
				new ScopeRow { MethodName = "Sum", StartOffset = (int)codeSize, Length = 5, LocalName = "after" });

			using (var module = LoadWithPdb(pdb)) {
				var root = DebugInfoSource.GetRootScope(module, "Sum");
				Assert.Equal(next.Offset, root.Scopes[0].Start!.Offset);
				Assert.Null(root.Scopes[1].Start);
				var written = RoundTrip.WriteWithPortablePdb(module);
				using var writtenModule = RoundTrip.LoadWithPdb(written.Image, written.Pdb!);
				Assert.Equal(next.Offset, Assert.Single(DebugInfoSource.GetRootScope(writtenModule, "Sum").Scopes).Start!.Offset);
			}
		}

		// Fixed in 0e625737: the MethodDebugInformation table is empty if no method has sequence points. The
		// methods' scopes weren't read then.
		[Fact]
		public void ScopesAreReadIfNoMethodHasSequencePoints() {
			var pdb = CreatePdbWithScopes(new ScopeRow { MethodName = "Sum", StartOffset = 0, Length = 10, LocalName = "onlyLocal" });

			using var module = LoadWithPdb(pdb);
			var body = DebugInfoSource.GetMethod(module, "Sum").Body!;
			Assert.DoesNotContain(body.GetSequencePointOfEveryInstruction(), a => a is not null);
			var local = Assert.Single(body.PdbMethod!.Scope!.Variables);
			Assert.Equal("onlyLocal", local.Name);
			Assert.Same(body.Variables[0], local.Local);
		}

		// Fixed in 6cbf6d04: a method's first LocalScope row was its root scope, and the other rows were only
		// read if they were inside it. Now a root scope is added if the first row doesn't contain all others.
		[Fact]
		public void MethodWithSeveralTopLevelScopesGetsARootScope() {
			var pdb = CreatePdbWithScopes(
				new ScopeRow { MethodName = "Sum", StartOffset = 0, Length = 4, LocalName = "first" },
				new ScopeRow { MethodName = "Sum", StartOffset = 4, Length = 6, LocalName = "second" });

			using var module = LoadWithPdb(pdb);
			var body = DebugInfoSource.GetMethod(module, "Sum").Body!;
			var rootScope = body.PdbMethod!.Scope!;

			Assert.Empty(rootScope.Variables);
			Assert.Equal(0U, rootScope.Start!.Offset);
			Assert.Equal(10U, rootScope.End!.Offset);
			Assert.Equal(new[] { "first", "second" }, rootScope.Scopes.Select(a => Assert.Single(a.Variables).Name));
			Assert.Equal(new uint[] { 0, 4 }, rootScope.Scopes.Select(a => a.Start!.Offset));
			Assert.Equal(new uint[] { 4, 10 }, rootScope.Scopes.Select(a => a.End!.Offset));
		}

		[Fact]
		public void MethodWithOneTopLevelScopeGetsNoExtraRootScope() {
			var pdb = CreatePdbWithScopes(
				new ScopeRow { MethodName = "Sum", StartOffset = 0, Length = 10, LocalName = "outer" },
				new ScopeRow { MethodName = "Sum", StartOffset = 4, Length = 6, LocalName = "inner" });

			using var module = LoadWithPdb(pdb);
			var rootScope = DebugInfoSource.GetRootScope(module, "Sum");

			Assert.Equal("outer", Assert.Single(rootScope.Variables).Name);
			Assert.Equal("inner", Assert.Single(Assert.Single(rootScope.Scopes).Variables).Name);
		}

		static bool IsLoaded(byte[] image, byte[] pdb) {
			var options = new ModuleCreationOptions { PdbFileOrData = pdb, TryToLoadPdbFromDisk = false };
			using var module = ModuleDefMD.Load(image, options);
			return module.PdbState is not null;
		}

		// Many rows can use the same blob, and each row reads its own copy. The PDB isn't read if all rows
		// together use more than 16 MB (or twice the #Blob heap if it's bigger), so a small file can't use a
		// lot of memory. Here all rows use one blob of 1 MB.
		const int OneMB = 1024 * 1024;

		[Theory]
		[InlineData(16, true)]
		[InlineData(17, false)]
		public void PdbIsNotReadIfCustomDebugInfoRowsShareTooMuchBlobData(int rows, bool loaded) {
			var metadata = new MetadataBuilder();
			metadata.AddMethodDebugInformation(default, default);
			var blob = metadata.GetOrAddBlob(new byte[OneMB]);
			var kind = metadata.GetOrAddGuid(new Guid("4E2B9D8A-1C3F-4B6E-8A7D-5F0E1D2C3B4A"));
			for (int i = 0; i < rows; i++)
				metadata.AddCustomDebugInformation(MetadataTokens.MethodDefinitionHandle(1), kind, blob);

			Assert.Equal(loaded, IsLoaded(RawPortablePdb.Image, RawPortablePdb.Write(metadata)));
		}

		// The same for the imports of an ImportScope row: each import reads its own copy of its string blob
		[Theory]
		[InlineData(15, true)]
		[InlineData(17, false)]
		public void PdbIsNotReadIfImportsShareTooMuchBlobData(int imports, bool loaded) {
			var metadata = new MetadataBuilder();
			metadata.AddMethodDebugInformation(default, default);
			int name = MetadataTokens.GetHeapOffset(metadata.GetOrAddBlob(new byte[OneMB]));
			var blob = new BlobBuilder();
			for (int i = 0; i < imports; i++) {
				blob.WriteCompressedInteger(1); // imports a namespace
				blob.WriteCompressedInteger(name);
			}
			metadata.AddImportScope(default, metadata.GetOrAddBlob(blob));

			Assert.Equal(loaded, IsLoaded(RawPortablePdb.Image, RawPortablePdb.Write(metadata)));
		}

		// The same for the names of the documents: a name has parts that are other blobs, and its length is
		// at most 64K chars. Rows that use the same name blob share the name.
		[Theory]
		[InlineData(250, true)]
		[InlineData(270, false)]
		public void PdbIsNotReadIfDocumentNamesShareTooMuchBlobData(int documents, bool loaded) {
			var metadata = new MetadataBuilder();
			int part = MetadataTokens.GetHeapOffset(metadata.GetOrAddBlob(Enumerable.Repeat((byte)'a', 0x8000).ToArray()));
			DocumentHandle firstDocument = default;
			for (int i = 0; i < documents; i++) {
				var name = new BlobBuilder();
				name.WriteByte((byte)'/');
				name.WriteCompressedInteger(MetadataTokens.GetHeapOffset(metadata.GetOrAddBlobUTF8(i.ToString(CultureInfo.InvariantCulture))));
				name.WriteCompressedInteger(part);
				name.WriteCompressedInteger(part);
				var document = metadata.AddDocument(MetadataTokens.DocumentNameBlobHandle(MetadataTokens.GetHeapOffset(metadata.GetOrAddBlob(name))), default, default, default);
				if (i == 0)
					firstDocument = document;
			}
			metadata.AddMethodDebugInformation(firstDocument, default);

			Assert.Equal(loaded, IsLoaded(RawPortablePdb.Image, RawPortablePdb.Write(metadata)));
		}

		// The age in the CodeView entry of the PE file is always 1 for a portable PDB. A module with another
		// age doesn't use the PDB.
		[Theory]
		[InlineData(1, true)]
		[InlineData(2, false)]
		public void PdbIsOnlyReadIfTheAgeInTheCodeViewEntryIs1(int age, bool loaded) {
			var image = (byte[])RawPortablePdb.Image.Clone();
			using (var peReader = new PEReader(ImmutableArray.Create(RawPortablePdb.Image))) {
				var entry = peReader.ReadDebugDirectory().Single(a => a.Type == DebugDirectoryEntryType.CodeView);
				// "RSDS", the GUID and then the age
				Assert.Equal(1, LittleEndian.ToInt32(image, entry.DataPointer + 20));
				LittleEndian.GetBytes(age).CopyTo(image, entry.DataPointer + 20);
			}

			var metadata = new MetadataBuilder();
			metadata.AddMethodDebugInformation(default, default);
			Assert.Equal(loaded, IsLoaded(image, RawPortablePdb.Write(metadata)));
		}
	}
}
