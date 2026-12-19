// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics.SymbolStore;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.Dss;
using dnlib.DotNet.Pdb.WindowsPdb;
using dnlib.DotNet.Writer;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The native PDB writer uses its documents when it's closed, but it doesn't keep them alive: if the garbage
	/// collector releases one before that, the native writer uses freed memory and the process usually crashes in
	/// <c>ISymUnmanagedWriter2.Close()</c>. <see cref="SymbolWriterImpl"/> must keep the documents alive, also if the
	/// caller has no reference to them. The test only runs on Windows, where the native writer exists.
	/// </summary>
	public class WindowsPdbWriterDocumentLifetimeTests {
		const int DocumentCount = 20;

		// Not inlined: no reference to a document may be left on the stack of the caller
		[MethodImpl(MethodImplOptions.NoInlining)]
		static WeakReference[] DefineDocuments(SymbolWriter symbolWriter, MDToken method) {
			var documents = new WeakReference[DocumentCount];
			symbolWriter.OpenMethod(method);
			symbolWriter.OpenScope(0);
			for (int i = 0; i < documents.Length; i++) {
				ISymbolDocumentWriter document = symbolWriter.DefineDocument($"test{i}.cs", PdbDocumentConstants.LanguageCSharp, PdbDocumentConstants.LanguageVendorMicrosoft, PdbDocumentConstants.DocumentTypeText)!;
				symbolWriter.DefineSequencePoints(document, 1, offsets: new[] { i }, lines: new[] { 1 }, columns: new[] { 1 }, endLines: new[] { 1 }, endColumns: new[] { 10 });
				documents[i] = new WeakReference(((SymbolDocumentWriter)document).SymUnmanagedDocumentWriter);
			}
			symbolWriter.CloseScope(DocumentCount);
			symbolWriter.CloseMethod();
			return documents;
		}

		// Fixed in this commit: nothing kept the documents alive, and closing the PDB crashed the process
		[Fact]
		public void DocumentsAreAliveUntilThePdbIsClosed() {
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "A Windows PDB can only be created on Windows");
			var module = new ModuleDefUser("test.dll");
			var type = new TypeDefUser("Type", module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(type);
			var method = new MethodDefUser("Method", MethodSig.CreateStatic(module.CorLibTypes.Void), MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.Abstract);
			type.Methods.Add(method);
			var pdb = new MemoryStream();
			int aliveCount = -1;

			var options = new ModuleWriterOptions(module);
			options.WriterEvent += (sender, e) => {
				if (e.Event != ModuleWriterEvent.EndWriteChunks)
					return;
				// The test skips itself if this isn't Windows
#pragma warning disable CA1416
				using (var symbolWriter = SymbolReaderWriterFactory.Create(PdbWriterOptions.None, pdb, "test.pdb")!) {
#pragma warning restore CA1416
					symbolWriter.Initialize(e.Writer.Metadata);
					var documents = DefineDocuments(symbolWriter, new MDToken(dnlib.DotNet.MD.Table.Method, e.Writer.Metadata.GetRid(method)));

					GC.Collect();
					GC.WaitForPendingFinalizers();
					GC.Collect();

					aliveCount = documents.Count(a => a.IsAlive);
					// It would crash the process
					if (aliveCount == DocumentCount)
						symbolWriter.Close();
				}
			};
			module.Write(new MemoryStream(), options);

			Assert.Equal(DocumentCount, aliveCount);
			Assert.NotEqual(0, pdb.Length);
		}
	}
}
