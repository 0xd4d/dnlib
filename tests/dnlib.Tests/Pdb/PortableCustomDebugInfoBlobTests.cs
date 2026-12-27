// dnlib: See LICENSE.txt for more info

using System;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// Custom debug info blobs of a portable PDB, written byte by byte: blobs that compilers don't write, eg.
	/// async stepping info with offsets in another method, or blobs that are cut off. A blob that can't be
	/// read is ignored, the rest of the PDB is read.
	/// </summary>
	public class PortableCustomDebugInfoBlobTests {
		const string Source = @"
public abstract class Code {
	public static int Method(int a) {
		int b = a + 1000;
		return b * 2;
	}

	public static int Other(int a) {
		return a + 3;
	}

	public abstract void NoBody();
}
";

		static readonly Lazy<CompiledAssembly> compiled = new(() =>
			CSharpCompiler.Compile(Source, new CSharpCompilerOptions { AssemblyName = "CustomDebugInfoBlobs", PdbKind = PdbKind.Portable }));

		static ModuleDefMD Load(Action<MetadataBuilder, MetadataReader> addRows) =>
			RoundTrip.LoadWithPdb(compiled.Value.Image, RawPortablePdb.Write(compiled.Value, addRows));

		static MethodDef GetMethod(ModuleDef module, string name) => module.Find("Code", isReflectionName: true)!.FindMethod(name)!;

		static void AddInfo(MetadataBuilder builder, EntityHandle parent, Guid kind, BlobBuilder blob) =>
			builder.AddCustomDebugInformation(parent, builder.GetOrAddGuid(kind), builder.GetOrAddBlob(blob));

		// The async stepping info: the catch handler offset + 1 (0: none), then for each await the offset of
		// the yield, the offset where it resumes and the method of that offset (the MoveNext method)
		static BlobBuilder AsyncSteppingInfo(int moveNextRid, uint resumeOffset) {
			var blob = new BlobBuilder();
			blob.WriteUInt32(0);
			blob.WriteUInt32(0); // yield offset
			blob.WriteUInt32(resumeOffset);
			blob.WriteCompressedInteger(moveNextRid);
			return blob;
		}

		// Fixed in this commit: it was the end of the method if it's inside an instruction. A normal local scope ends at the next
		// instruction.
		[Fact]
		public void EndOfAHoistedLocalScopeCanBeInsideAnInstruction() {
			uint endOffset = 0;
			int index;
			using (var module = Load((builder, metadata) => { })) {
				var instructions = GetMethod(module, "Method").Body!.Instructions;
				// The ldc.i4 1000
				index = instructions.IndexOf(instructions.First(a => a.GetSize() > 1));
				endOffset = instructions[index].Offset + 1;
			}
			using (var module = Load((builder, metadata) => {
				var blob = new BlobBuilder();
				blob.WriteUInt32(0);
				blob.WriteUInt32(endOffset);
				AddInfo(builder, RawPortablePdb.GetMethod(metadata, "Method"), CustomDebugInfoGuids.StateMachineHoistedLocalScopes, blob);
			})) {
				var method = GetMethod(module, "Method");
				var scope = Assert.Single(Assert.Single(method.CustomDebugInfos.OfType<PdbStateMachineHoistedLocalScopesCustomDebugInfo>()).Scopes);
				Assert.Same(method.Body!.Instructions[0], scope.Start);
				Assert.NotNull(scope.End);
				Assert.Same(method.Body.Instructions[index + 1], scope.End);
			}
		}

		// Fixed in this commit: all instructions were searched for each scope
		[Fact, Trait(TestCategories.Name, TestCategories.SlowOnEmulatedCpu)]
		public void ManyHoistedLocalScopesThatEndInsideAnInstructionAreFast() {
			const int count = 100000;
			var body = new CilBody();
			for (int i = 0; i < count; i++)
				body.Instructions.Add(OpCodes.Ldc_I4.ToInstruction(1));
			body.Instructions.Add(null!);
			body.Instructions.Add(OpCodes.Ret.ToInstruction());
			body.UpdateInstructionOffsets();
			int sorted = 0;
			var watch = System.Diagnostics.Stopwatch.StartNew();
			for (int i = 0; i < count; i++) {
				int index = count - 1 - i % 100;
				var expected = index + 1 == count ? body.Instructions[count + 1] : body.Instructions[index + 1];
				Assert.Same(expected, PdbUtils.GetEndInstruction(body.Instructions, (uint)index * 5 + 2, ref sorted));
			}
			// It took more than 20 seconds
			Assert.InRange(watch.Elapsed.TotalSeconds, 0, 10);
			Assert.Null(PdbUtils.GetEndInstruction(body.Instructions, count * 5 + 1, ref sorted));
		}

		// The async stepping info of a MoveNext method becomes an async method info that has the kickoff
		// method of the StateMachineMethod row. Here the resume offset is in another method.
		[Fact]
		public void AsyncSteppingInfoWithAResumeOffsetInAnotherMethod() {
			using (var module = Load((builder, metadata) => {
				var method = RawPortablePdb.GetMethod(metadata, "Method");
				var other = RawPortablePdb.GetMethod(metadata, "Other");
				builder.AddStateMachineMethod(other, method);
				AddInfo(builder, other, CustomDebugInfoGuids.AsyncMethodSteppingInformationBlob, AsyncSteppingInfo(MetadataTokens.GetRowNumber(method), 0));
			})) {
				var method = GetMethod(module, "Method");
				var other = GetMethod(module, "Other");
				var info = Assert.Single(other.CustomDebugInfos.OfType<PdbAsyncMethodCustomDebugInfo>());
				Assert.Same(method, info.KickoffMethod);
				Assert.Null(info.CatchHandlerInstruction);
				var step = Assert.Single(info.StepInfos);
				Assert.Same(other.Body!.Instructions[0], step.YieldInstruction);
				Assert.Same(method, step.BreakpointMethod);
				Assert.Same(method.Body!.Instructions[0], step.BreakpointInstruction);
			}
		}

		// The resume offset must be the offset of an instruction of a method with a body. A kickoff method that
		// isn't in the module, or no kickoff method at all, also gives no async method info.
		[Theory]
		[InlineData("resume offset in a method without a body")]
		[InlineData("resume offset isn't the offset of an instruction")]
		[InlineData("kickoff method isn't in the module")]
		[InlineData("no kickoff method")]
		public void InvalidAsyncSteppingInfoIsIgnored(string kind) {
			using (var module = Load((builder, metadata) => {
				var method = RawPortablePdb.GetMethod(metadata, "Method");
				var other = RawPortablePdb.GetMethod(metadata, "Other");
				var noBody = RawPortablePdb.GetMethod(metadata, "NoBody");
				if (kind == "kickoff method isn't in the module")
					builder.AddStateMachineMethod(other, MetadataTokens.MethodDefinitionHandle(999));
				else if (kind != "no kickoff method")
					builder.AddStateMachineMethod(other, method);
				int moveNext = MetadataTokens.GetRowNumber(kind == "resume offset in a method without a body" ? noBody : method);
				AddInfo(builder, other, CustomDebugInfoGuids.AsyncMethodSteppingInformationBlob, AsyncSteppingInfo(moveNext, kind == "resume offset isn't the offset of an instruction" ? 1000U : 0));
				AddInfo(builder, other, new Guid("0B8A4DF2-7E05-4D31-9A38-1C2B3D4E5F60"), new BlobBuilder());
			})) {
				var other = GetMethod(module, "Other");
				Assert.Empty(other.CustomDebugInfos.OfType<PdbAsyncMethodCustomDebugInfo>());
				// The other info of the method is read
				Assert.Single(other.CustomDebugInfos.OfType<PdbUnknownCustomDebugInfo>());
			}
		}

		// The kickoff method column is 4 bytes if the module has more than 0xFFFF methods. A value above 0x00FFFFFF
		// isn't a rid: System.Reflection.Metadata throws when it reads it, and dnlib reads no kickoff method.
		// e2cc92df made dnlib check the value: before, it added the value to 0x06000000, which gave a token that
		// was never a method's (so this test also passes without that commit).
		[Theory]
		[InlineData(0U, true)]
		[InlineData(0x01000000U, false)]
		[InlineData(0x7A000000U, false)]
		[InlineData(0xFA000000U, false)]
		[InlineData(0xFF000000U, false)]
		public void IteratorKickoffMethodThatIsNotARidIsNoKickoffMethod(uint addedToTheRid, bool valid) {
			int methodRid = 0;
			// The PDB says that the module has 0x10000 methods: its method rid columns are 4 bytes
			var pdb = RawPortablePdb.Write(compiled.Value, (builder, metadata) => {
				var method = RawPortablePdb.GetMethod(metadata, "Method");
				methodRid = MetadataTokens.GetRowNumber(method);
				builder.AddStateMachineMethod(RawPortablePdb.GetMethod(metadata, "Other"), method);
			}, methodRowCount: 0x10000);

			using (var provider = MetadataReaderProvider.FromPortablePdbImage(System.Collections.Immutable.ImmutableArray.Create(pdb))) {
				var reader = provider.GetMetadataReader();
				Assert.Equal(8, reader.GetTableRowSize(TableIndex.StateMachineMethod));
				// The row: the MoveNext method, the kickoff method. The PDB file is the metadata.
				int kickoffOffset = reader.GetTableMetadataOffset(TableIndex.StateMachineMethod) + 4;
				Assert.Equal((uint)methodRid, LittleEndian.ToUInt32(pdb, kickoffOffset));
				LittleEndian.GetBytes((uint)methodRid + addedToTheRid).CopyTo(pdb, kickoffOffset);
			}

			using (var module = RoundTrip.LoadWithPdb(compiled.Value.Image, pdb)) {
				var infos = GetMethod(module, "Other").CustomDebugInfos.OfType<PdbIteratorMethodCustomDebugInfo>().ToArray();
				if (valid)
					Assert.Same(GetMethod(module, "Method"), Assert.Single(infos).KickoffMethod);
				else
					Assert.Empty(infos);
			}

			using (var provider = MetadataReaderProvider.FromPortablePdbImage(System.Collections.Immutable.ImmutableArray.Create(pdb))) {
				var reader = provider.GetMetadataReader();
				var other = MetadataTokens.MethodDefinitionHandle(methodRid + 1);
				if (valid)
					Assert.Equal(methodRid, MetadataTokens.GetRowNumber(reader.GetMethodDebugInformation(other).GetStateMachineKickoffMethod()));
				else
					Assert.Throws<BadImageFormatException>(() => reader.GetMethodDebugInformation(other).GetStateMachineKickoffMethod());
			}
		}

		// A StateMachineMethod row without async stepping info is an iterator. Its kickoff method must be in
		// the module.
		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void IteratorKickoffMethodMustBeInTheModule(bool inTheModule) {
			using var module = Load((builder, metadata) => {
				var method = RawPortablePdb.GetMethod(metadata, "Method");
				builder.AddStateMachineMethod(RawPortablePdb.GetMethod(metadata, "Other"), inTheModule ? method : MetadataTokens.MethodDefinitionHandle(999));
			});
			var infos = GetMethod(module, "Other").CustomDebugInfos.OfType<PdbIteratorMethodCustomDebugInfo>().ToArray();
			if (inTheModule)
				Assert.Same(GetMethod(module, "Method"), Assert.Single(infos).KickoffMethod);
			else
				Assert.Empty(infos);
		}

		// Infos with offsets of instructions are only read for a method. A document can't have them.
		[Fact]
		public void InfosWithInstructionsOfADocumentAreIgnored() {
			using (var module = Load((builder, metadata) => {
				var document = builder.AddDocument(builder.GetOrAddDocumentName("a.cs"), default, default, default);
				builder.AddMethodDebugInformation(default, default);
				builder.AddMethodDebugInformation(default, default);
				builder.AddMethodDebugInformation(default, default);
				builder.AddMethodDebugInformation(default, default);
				AddInfo(builder, document, CustomDebugInfoGuids.AsyncMethodSteppingInformationBlob, AsyncSteppingInfo(1, 0));
				var scopes = new BlobBuilder();
				scopes.WriteUInt32(0);
				scopes.WriteUInt32(1);
				AddInfo(builder, document, CustomDebugInfoGuids.StateMachineHoistedLocalScopes, scopes);
				var sourceLink = new BlobBuilder();
				sourceLink.WriteUTF8("{}");
				AddInfo(builder, document, CustomDebugInfoGuids.SourceLink, sourceLink);
			})) {
				var document = Assert.Single(module.PdbState!.Documents);
				Assert.Equal("a.cs", document.Url);
				Assert.IsType<PdbSourceLinkCustomDebugInfo>(Assert.Single(document.CustomDebugInfos));
			}
		}

		// Blobs that end too early: tuple element names whose last name has no zero byte, async stepping info
		// that is cut off in the middle of an offset
		[Theory]
		[InlineData("tuple element names")]
		[InlineData("async stepping info")]
		public void InfoThatIsCutOffIsIgnored(string kind) {
			using var module = Load((builder, metadata) => {
				var method = RawPortablePdb.GetMethod(metadata, "Method");
				var blob = new BlobBuilder();
				if (kind == "tuple element names") {
					blob.WriteUTF8("first");
					blob.WriteByte(0);
					blob.WriteUTF8("second");
					AddInfo(builder, method, CustomDebugInfoGuids.TupleElementNames, blob);
				}
				else {
					blob.WriteUInt32(0);
					blob.WriteUInt16(0);
					builder.AddStateMachineMethod(method, RawPortablePdb.GetMethod(metadata, "Other"));
					AddInfo(builder, method, CustomDebugInfoGuids.AsyncMethodSteppingInformationBlob, blob);
				}
				AddInfo(builder, method, new Guid("0B8A4DF2-7E05-4D31-9A38-1C2B3D4E5F60"), new BlobBuilder());
			});
			var infos = GetMethod(module, "Method").CustomDebugInfos;
			Assert.Empty(infos.OfType<PortablePdbTupleElementNamesCustomDebugInfo>());
			Assert.Empty(infos.OfType<PdbAsyncMethodCustomDebugInfo>());
			Assert.Single(infos.OfType<PdbUnknownCustomDebugInfo>());
		}

		// A compressed number can have 29 bits, a rid only has 24 bits. The upper bits were ignored: it was another method or
		// document.
		[Fact]
		public void RidsWithMoreThan24BitsAreInvalid() {
			using var module = Load((builder, metadata) => {
				var method = RawPortablePdb.GetMethod(metadata, "Method");
				var other = RawPortablePdb.GetMethod(metadata, "Other");
				builder.AddStateMachineMethod(other, method);
				AddInfo(builder, other, CustomDebugInfoGuids.AsyncMethodSteppingInformationBlob, AsyncSteppingInfo(0x01000000 + MetadataTokens.GetRowNumber(method), 0));
				builder.AddDocument(builder.GetOrAddDocumentName("a.cs"), default, default, default);
				builder.AddDocument(builder.GetOrAddDocumentName("b.cs"), default, default, default);
				var documents = new BlobBuilder();
				documents.WriteCompressedInteger(0x01000001);
				documents.WriteCompressedInteger(2);
				AddInfo(builder, metadata.GetMethodDefinition(method).GetDeclaringType(), CustomDebugInfoGuids.TypeDefinitionDocuments, documents);
			});

			Assert.Empty(GetMethod(module, "Other").CustomDebugInfos.OfType<PdbAsyncMethodCustomDebugInfo>());
			var info = Assert.Single(module.Find("Code", isReflectionName: true)!.CustomDebugInfos.OfType<PdbTypeDefinitionDocumentsDebugInfo>());
			Assert.Equal("b.cs", Assert.Single(info.Documents).Url);
		}

		// The document of a method's sequence points is 4 bytes if there are more than 0xFFFF documents. A value with the high bit set
		// was an OverflowException in a checked build.
		[Fact]
		public void DocumentRidWithTheHighBitSetIsInvalid() {
			const int marker = 0xABCDEF;
			var pdb = RawPortablePdb.Write(compiled.Value, (builder, metadata) => {
				var name = builder.GetOrAddDocumentName("a.cs");
				for (int i = 0; i < 0x10000; i++)
					builder.AddDocument(name, default, default, default);
				var sequencePoints = new BlobBuilder();
				// No local signature. IL offset 0, 0 lines and 1 column, line 1 and column 1
				foreach (int value in new[] { 0, 0, 0, 1, 1, 1 })
					sequencePoints.WriteCompressedInteger(value);
				int invalidRow = MetadataTokens.GetRowNumber(RawPortablePdb.GetMethod(metadata, "Method"));
				for (int i = 1; i <= metadata.MethodDefinitions.Count; i++)
					builder.AddMethodDebugInformation(MetadataTokens.DocumentHandle(i == invalidRow ? marker : 1), builder.GetOrAddBlob(sequencePoints));
			});
			var markerBytes = LittleEndian.GetBytes(marker);
			int offset = Enumerable.Range(0, pdb.Length - 3).Single(i => pdb[i] == markerBytes[0] && pdb[i + 1] == markerBytes[1] && pdb[i + 2] == markerBytes[2] && pdb[i + 3] == 0);
			LittleEndian.GetBytes(0x80000001U).CopyTo(pdb, offset);

			using var module = RoundTrip.LoadWithPdb(compiled.Value.Image, pdb);
			Assert.Empty(GetMethod(module, "Method").Body!.GetSequencePoints());
			Assert.Equal("a.cs", Assert.Single(GetMethod(module, "Other").Body!.GetSequencePoints()).Value.Document.Url);
		}
	}
}
