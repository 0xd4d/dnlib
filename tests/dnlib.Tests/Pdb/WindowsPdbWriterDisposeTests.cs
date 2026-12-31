// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics.SymbolStore;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.WindowsPdb;
using dnlib.DotNet.Writer;
using dnlib.PE;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// <see cref="WindowsPdbWriter"/> owns the symbol writer it's given: a COM object, and the PDB file if dnlib
	/// created it. It must dispose it when its constructor fails and when the PDB can't be closed, or the file stays
	/// open (and can't be deleted) until the garbage collector finalizes the stream. The tests use a symbol writer
	/// that isn't a COM object, so they run on every OS.
	/// </summary>
	public class WindowsPdbWriterDisposeTests {
		sealed class TestException : Exception {
		}

		internal class FakeSymbolWriter : SymbolWriter {
			public bool InitializeThrows;
			public bool CloseThrows;
			public int CloseCount;
			public int DisposeCount;

			public override bool IsDeterministic => false;
			public override bool SupportsAsyncMethods => false;

			public override void Initialize(Metadata metadata) {
				if (InitializeThrows)
					throw new TestException();
			}

			public override void Close() {
				CloseCount++;
				if (CloseThrows)
					throw new TestException();
			}

			public override void Dispose() => DisposeCount++;

			public override byte[]? GetPdbChecksum(ChecksumAlgorithm pdbChecksumAlgorithm) => null;
			public override bool GetDebugInfo(ChecksumAlgorithm pdbChecksumAlgorithm, ref uint pdbAge, out Guid guid, out uint stamp, out IMAGE_DEBUG_DIRECTORY pIDD, out byte[]? codeViewData) {
				guid = default;
				stamp = 0;
				pIDD = default;
				codeViewData = null;
				return false;
			}
			public override void SetUserEntryPoint(MDToken entryMethod) { }
			public override ISymbolDocumentWriter? DefineDocument(string? url, Guid language, Guid languageVendor, Guid documentType) => null;
			public override void SetSourceServerData(byte[] data) { }
			public override void SetSourceLinkData(byte[] data) { }
			public override void OpenMethod(MDToken method) { }
			public override void CloseMethod() { }
			public override int OpenScope(int startOffset) => 0;
			public override void CloseScope(int endOffset) { }
			public override void SetSymAttribute(MDToken parent, string name, byte[] data) { }
			public override void UsingNamespace(string fullName) { }
			public override void DefineSequencePoints(ISymbolDocumentWriter document, uint arraySize, int[] offsets, int[] lines, int[] columns, int[] endLines, int[] endColumns) { }
			public override void DefineLocalVariable(string name, uint attributes, uint sigToken, uint addrKind, uint addr1, uint addr2, uint addr3, uint startOffset, uint endOffset) { }
			public override void DefineConstant(string? name, object value, uint sigToken) { }
			public override void DefineKickoffMethod(uint kickoffMethod) { }
			public override void DefineCatchHandlerILOffset(uint catchHandlerOffset) { }
			public override void DefineAsyncStepInfo(uint[] yieldOffsets, uint[] breakpointOffset, uint[] breakpointMethod) { }
		}

		static WindowsPdbWriter Create(FakeSymbolWriter symbolWriter) {
			var module = new ModuleDefUser("test.dll");
			var metadata = Metadata.Create(module, new UniqueChunkList<ByteArrayChunk>(), new MethodBodyChunks(false), new NetResources(4));
			return new WindowsPdbWriter(symbolWriter, new PdbState(module, PdbFileKind.WindowsPDB), metadata);
		}

		[Fact]
		public void SymbolWriterIsClosedAndDisposed() {
			var symbolWriter = new FakeSymbolWriter();

			Create(symbolWriter).Dispose();

			Assert.Equal(1, symbolWriter.CloseCount);
			Assert.Equal(1, symbolWriter.DisposeCount);
		}

		[Fact]
		public void SymbolWriterIsDisposedIfTheConstructorThrows() {
			var symbolWriter = new FakeSymbolWriter { InitializeThrows = true };

			Assert.Throws<TestException>(() => Create(symbolWriter));

			Assert.Equal(1, symbolWriter.DisposeCount);
		}

		[Fact]
		public void SymbolWriterIsDisposedIfThePdbCanNotBeClosed() {
			var symbolWriter = new FakeSymbolWriter { CloseThrows = true };
			var writer = Create(symbolWriter);

			Assert.Throws<TestException>(() => writer.Dispose());

			Assert.Equal(1, symbolWriter.DisposeCount);
			// A second Dispose() does nothing
			writer.Dispose();
			Assert.Equal(1, symbolWriter.CloseCount);
			Assert.Equal(1, symbolWriter.DisposeCount);
		}
	}
}
