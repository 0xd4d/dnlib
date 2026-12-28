// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;
using System.Diagnostics.SymbolStore;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb.Portable;
using dnlib.DotNet.Writer;

namespace dnlib.DotNet.Pdb.WindowsPdb {
	sealed class WindowsPdbWriter : IDisposable {
		SymbolWriter writer;
		readonly PdbState pdbState;
		readonly ModuleDef module;
		readonly Metadata metadata;
		readonly Dictionary<PdbDocument, ISymbolDocumentWriter> pdbDocs = [];
		readonly Dictionary<string, SharedDocumentInfo> urlToDocumentInfo = new(StringComparer.OrdinalIgnoreCase);
		readonly SequencePointHelper seqPointsHelper = new();
		readonly Dictionary<Instruction, uint> instrToOffset;
		readonly HashSet<PdbScope> visitedScopes;
		InstructionOffsetCache? externalInstructionOffsets;
		readonly PdbCustomDebugInfoWriterContext customDebugInfoWriterContext;
		// 1 if the end of the current method's scopes is inclusive, else 0
		int localsEndScopeIncValue;
		Compiler moduleCompiler;
		// The state machine type of a kickoff method of an iterator or async method (see GetStateMachineTypes())
		Dictionary<MethodDef, TypeDef>? stateMachineTypes;
		// Debug info of a portable PDB that's stored in another way in a Windows PDB
		readonly ImportScopeConverter importScopeConverter;
		readonly CSharpImportForwards importForwards;
		readonly Action<string, object?[]> error;
		readonly Action<string, object?[]> warning;
		// The methods that were moved from a disposed module. The key is the original rid.
		readonly Dictionary<ModuleDef, Dictionary<uint, MethodDef>> disposedModuleToMethods = [];
		// Problems with VB debug info. The methods of a module without a default namespace were always written like C# methods,
		// so the write must not fail if they're VB methods.
		readonly Action<string, object?[]> vbError;
		// Only the VB compiler writes the default namespace, but not to a Windows PDB
		readonly bool hasDefaultNamespace;
		// The language of the methods without sequence points
		readonly Dictionary<ModuleDef, bool> moduleToIsVisualBasic = [];
		readonly Dictionary<ModuleDef, string> moduleToDefaultNamespace = [];
		long hoistedLocalsSteps;
		bool hasCloseMethodError;
		// The dynamic locals and tuple element names of the current method's locals and constants
		readonly PdbDynamicLocalsCustomDebugInfo dynamicLocals = new();
		readonly PdbTupleElementNamesCustomDebugInfo tupleElementNames = new();
		readonly StandAloneSig emptyLocalSig = new StandAloneSigUser(new LocalSig());

		public ILogger? Logger { get; set; }

		public WindowsPdbWriter(SymbolWriter writer, PdbState pdbState, Metadata metadata) {
			this.writer = writer ?? throw new ArgumentNullException(nameof(writer));
			this.pdbState = pdbState ?? throw new ArgumentNullException(nameof(pdbState));
			this.metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
			module = metadata.Module;
			instrToOffset = [];
			visitedScopes = [];
			customDebugInfoWriterContext = new PdbCustomDebugInfoWriterContext();
			error = Error;
			warning = Warning;
			hasDefaultNamespace = TryGetCustomDebugInfo(module, out PdbDefaultNamespaceCustomDebugInfo? _);
			vbError = hasDefaultNamespace ? error : warning;
			importScopeConverter = new ImportScopeConverter(module, error, warning, vbError);
			importForwards = new CSharpImportForwards(IsWritten, static scope => GetNamespaces(scope, out _), Warning);
			// This instance owns the writer, and it isn't disposed by the caller if the constructor throws
			try {
				writer.Initialize(metadata);
			}
			catch {
				writer.Dispose();
				throw;
			}
		}

		// The language of a module, according to the PDB that was read
		bool IsVisualBasicModule(ModuleDef methodModule) {
			// It's not known if the module was disposed: use the language of the written module
			if (methodModule is ModuleDefMD { Metadata: null } || methodModule.PdbState is not PdbState methodPdbState)
				return hasDefaultNamespace;
			if (TryGetCustomDebugInfo(methodModule, out PdbDefaultNamespaceCustomDebugInfo? _))
				return true;
			bool result = false;
			foreach (var doc in methodPdbState.Documents) {
				if (doc.Language != PdbDocumentConstants.LanguageVisualBasic)
					return false;
				result = true;
			}
			return result;
		}

		// A module can have both C# and VB methods if types were moved to it from another module
		bool IsVisualBasic(MethodDef method, CilBody body) {
			var language = PdbUtils.GetLanguage(body);
			if (language != Guid.Empty)
				return language == PdbDocumentConstants.LanguageVisualBasic;
			var methodModule = PdbUtils.GetOriginalModule(method);
			if (!moduleToIsVisualBasic.TryGetValue(methodModule, out bool isVisualBasic))
				moduleToIsVisualBasic.Add(methodModule, isVisualBasic = IsVisualBasicModule(methodModule));
			return isVisualBasic;
		}

		// Gets the default namespace of the VB project that the method is from
		string GetDefaultNamespace(MethodDef method) {
			var methodModule = PdbUtils.GetOriginalModule(method);
			if (!moduleToDefaultNamespace.TryGetValue(methodModule, out var result)) {
				PdbDefaultNamespaceCustomDebugInfo? defaultNamespace = null;
				if (methodModule is ModuleDefMD { Metadata: null })
					Warning("The default namespace of a VB project isn't written: module {0} was disposed. Method {1} ({2:X8}) and maybe others need it.", methodModule, method, method.MDToken.Raw);
				else
					TryGetCustomDebugInfo(methodModule, out defaultNamespace);
				moduleToDefaultNamespace.Add(methodModule, result = defaultNamespace?.Namespace ?? string.Empty);
			}
			return result;
		}

		// The user can add sequence points with documents that aren't in PdbState.Documents, eg. if the method is from another module
		IEnumerable<PdbDocument> GetWrittenDocuments() {
			foreach (var doc in pdbState.Documents)
				yield return doc;
			PdbDocument? lastDoc = null;
			foreach (var type in module.GetTypes()) {
				if (type is null)
					continue;
				foreach (var method in type.Methods) {
					if (method?.Body is not CilBody body)
						continue;
					var instrs = body.Instructions;
					for (int i = 0; i < instrs.Count; i++) {
						if (body.GetSequencePoint(instrs[i])?.Document is PdbDocument doc && (object)doc != lastDoc)
							yield return lastDoc = doc;
					}
				}
			}
		}

		// The info that the documents have in common whose URLs only differ in case
		sealed class SharedDocumentInfo {
			public readonly PdbDocument FirstDocument;
			// The first document with a checksum, or null
			public PdbDocument? CheckSumDocument;
			// The first source code, or null
			public byte[]? SourceCode;
			public SharedDocumentInfo(PdbDocument firstDocument) => FirstDocument = firstDocument;
		}

		ISymbolDocumentWriter Add(PdbDocument pdbDoc) {
			if (pdbDocs.TryGetValue(pdbDoc, out var docWriter))
				return docWriter;
			// The native writer ignores the case of the URL: it keeps both URLs but there's only one language, checksum and source
			// code. DefineDocument() overwrites them, so the info of the first document must be written again.
			var url = pdbDoc.Url ?? string.Empty;
			if (!urlToDocumentInfo.TryGetValue(url, out var info))
				urlToDocumentInfo.Add(url, info = new SharedDocumentInfo(pdbDoc));
			else
				CheckSharedInfo(info, pdbDoc);
			if (info.CheckSumDocument is null && HasCheckSum(pdbDoc))
				info.CheckSumDocument = pdbDoc;
			if (TryGetCustomDebugInfo(pdbDoc, out PdbEmbeddedSourceCustomDebugInfo? sourceCdi)) {
				if (sourceCdi.SourceCodeBlob is null)
					Error("Source code blob is null. Document: {0}", pdbDoc.Url);
				else
					info.SourceCode ??= sourceCdi.SourceCodeBlob;
			}

			var firstDoc = info.FirstDocument;
			docWriter = writer.DefineDocument(GetDocumentUrl(pdbDoc), firstDoc.Language, firstDoc.LanguageVendor, firstDoc.DocumentType)!;
			if (info.CheckSumDocument is PdbDocument checkSumDoc)
				docWriter.SetCheckSum(checkSumDoc.CheckSumAlgorithmId, checkSumDoc.CheckSum);
			if (info.SourceCode is not null)
				docWriter.SetSource(info.SourceCode);
			pdbDocs.Add(pdbDoc, docWriter);
			return docWriter;
		}

		// The native writer needs both
		static bool HasCheckSum(PdbDocument pdbDoc) => pdbDoc.CheckSum is { Length: > 0 } && pdbDoc.CheckSumAlgorithmId != Guid.Empty;

		// Nothing is lost if only one of them has a checksum
		void CheckSharedInfo(SharedDocumentInfo info, PdbDocument pdbDoc) {
			if (info.CheckSumDocument is not PdbDocument otherDoc || !HasCheckSum(pdbDoc) ||
				(Utils.Equals(pdbDoc.CheckSum, otherDoc.CheckSum) && pdbDoc.CheckSumAlgorithmId == otherDoc.CheckSumAlgorithmId))
				return;
			Warning("Two documents have the same name in a Windows PDB (it ignores the case): {0} and {1}. Both have the checksum and source code of the first one.", otherDoc.Url, pdbDoc.Url);
		}

		string GetDocumentUrl(PdbDocument pdbDoc) {
			var url = pdbDoc.Url;
			if (url is null) {
				Error("Document name is null");
				return string.Empty;
			}
			int index = url.IndexOf('\0');
			if (index < 0)
				return url;
			Error("Document name contains a NUL char: {0}", url.Replace("\0", "\\0"));
			// It can't be left out, the sequence points need it
			return url.Substring(0, index);
		}

		static bool TryGetCustomDebugInfo<TCDI>(IHasCustomDebugInformation hci, [NotNullWhen(true)] out TCDI? cdi) where TCDI : PdbCustomDebugInfo {
			var cdis = hci.CustomDebugInfos;
			int count = cdis.Count;
			for (int i = 0; i < count; i++) {
				if (cdis[i] is TCDI cdi2) {
					cdi = cdi2;
					return true;
				}
			}
			cdi = null;
			return false;
		}

		public void Write() {
			writer.SetUserEntryPoint(GetUserEntryPointToken());

			moduleCompiler = PdbState.GetCompilerOfDocuments(module, GetWrittenDocuments());

			// Define all documents first, like the compilers do: also those that no sequence point uses (eg. a file
			// with only enums or interfaces). They have a checksum and can have embedded source code. This is also
			// the order in which the readers return them.
			foreach (var doc in pdbState.Documents)
				Add(doc);

			stateMachineTypes = GetStateMachineTypes();
			var cdiBuilder = new List<PdbCustomDebugInfo>();
			foreach (var type in module.GetTypes()) {
				if (type is null)
					continue;
				var typeMethods = type.Methods;
				int count = typeMethods.Count;
				for (int i = 0; i < count; i++) {
					var method = typeMethods[i];
					if (method is null)
						continue;
					if (!ShouldAddMethod(method, out var body))
						continue;
					Write(method, body, cdiBuilder);
				}
			}

			if (TryGetCustomDebugInfo(module, out PdbSourceLinkCustomDebugInfo? sourceLinkCdi))
				writer.SetSourceLinkData(sourceLinkCdi.FileBlob);
			if (HasMoreThanOneSourceLink())
				Warning("The module has more than one source link custom debug info. Only the first one is written.");
			if (TryGetCustomDebugInfo(module, out PdbSourceServerCustomDebugInfo? sourceServerCdi))
				writer.SetSourceServerData(sourceServerCdi.FileBlob);
		}

		// The PDB of a C++/CLI file can have more than one, but the native writer can only write one
		bool HasMoreThanOneSourceLink() {
			int count = 0;
			foreach (var cdi in module.CustomDebugInfos) {
				if (cdi is PdbSourceLinkCustomDebugInfo)
					count++;
			}
			return count > 1;
		}

		bool ShouldAddMethod(MethodDef method, [NotNullWhen(true)] out CilBody? body) {
			body = method.Body;
			if (body is null)
				return false;

			// A portable PDB has a row for every method, also if it has no debug info. Its scope is empty.
			if (body.PdbMethod?.Scope is PdbScope scope && (scope.ImportScope is not null || scope.Scopes.Count != 0 ||
				scope.Variables.Count != 0 || scope.Constants.Count != 0 || scope.Namespaces.Count != 0))
				return true;
			// The native writer needs the entry point's method (Roslyn writes it too), else the PDB has no entry point
			if (method == pdbState.UserEntryPoint)
				return true;
			// The state machine type of a kickoff method is written from the info of its MoveNext method
			if (stateMachineTypes is not null && stateMachineTypes.ContainsKey(method))
				return true;
			// Custom debug info of the method itself, eg. the state machine type of an iterator's kickoff method read
			// from a Windows PDB (its MoveNext method has no iterator info then) or the async info of a MoveNext method
			if (method.HasCustomDebugInfos) {
				var cdis = method.CustomDebugInfos;
				int cdiCount = cdis.Count;
				for (int i = 0; i < cdiCount; i++) {
					var cdi = cdis[i];
					// These two are left out without an error, all others are written or reported as an error
					if (cdi?.Kind is not (PdbCustomDebugInfoKind.IteratorMethod or PdbCustomDebugInfoKind.PrimaryConstructorInformationBlob))
						return true;
				}
			}

			var bodyVariables = body.Variables;
			int count = bodyVariables.Count;
			for (int i = 0; i < count; i++) {
				var local = bodyVariables[i];
				// Don't check whether it's the empty string. Only check for null.
				if (local.Name is not null)
					return true;
				if (local.Attributes != 0)
					return true;
			}

			var bodyInstructions = body.Instructions;
			count = bodyInstructions.Count;
			for (int i = 0; i < count; i++) {
				if (body.GetSequencePoint(bodyInstructions[i]) is not null)
					return true;
			}

			return false;
		}

		// Returns true if the method is in the module and ShouldAddMethod() returns true
		bool IsWritten(MethodDef method) => method.Module == module && metadata.GetRid(method) != 0 && ShouldAddMethod(method, out _);

		sealed class SequencePointHelper {
			// Documents in the order they're first used. Equal PdbDocument instances (Equals()) share an index
			// and are written with the first instance.
			readonly List<PdbDocument> docs = [];
			readonly Dictionary<PdbDocument, int> docToIndex = [];
			int[] docStarts = Array2.Empty<int>();
			// Document index of each sequence point
			int[] seqPointDocs = Array2.Empty<int>();
			int[] instrOffsets = Array2.Empty<int>();
			int[] startLines = Array2.Empty<int>();
			int[] startColumns = Array2.Empty<int>();
			int[] endLines = Array2.Empty<int>();
			int[] endColumns = Array2.Empty<int>();
			// Sequence points sorted by document, only used if a method uses more than one document
			int[] sortedInstrOffsets = Array2.Empty<int>();
			int[] sortedStartLines = Array2.Empty<int>();
			int[] sortedStartColumns = Array2.Empty<int>();
			int[] sortedEndLines = Array2.Empty<int>();
			int[] sortedEndColumns = Array2.Empty<int>();

			// A line has 24 bits and a column 16 bits. The native writer ignores the other bits.
			const int MaxLine = 0x00FFFFFF;
			const int MaxColumn = ushort.MaxValue;

			// The portable PDB writer changes invalid values in the same way
			static int FixValue(int value, int maxValue) => value < 0 ? 0 : Math.Min(value, maxValue);

			public void Write(WindowsPdbWriter pdbWriter, MethodDef method, CilBody body) {
				try {
					Write2(pdbWriter, method, body);
				}
				finally {
					// Don't keep the method's documents alive
					docs.Clear();
					docToIndex.Clear();
				}
			}

			void Write2(WindowsPdbWriter pdbWriter, MethodDef method, CilBody body) {
				var instrs = body.Instructions;
				// One pass over the instructions. The points are saved in instruction order.
				int count = 0, instrOffset = 0;
				PdbDocument? lastDoc = null;
				int lastDocIndex = -1;
				bool hasNullDocument = false;
				Instruction? instr;
				// A null instruction isn't written by the method body writer
				for (int i = 0; i < instrs.Count; i++, instrOffset += instr?.GetSize() ?? 0) {
					instr = instrs[i];
					var seqp = body.GetSequencePoint(instr);
					if (seqp is null)
						continue;
					var doc = seqp.Document;
					if (doc is null) {
						// One warning per method
						if (!hasNullDocument)
							pdbWriter.Warning("One or more sequence points aren't written, their document is null. Method {0} ({1:X8})", method, method.MDToken.Raw);
						hasNullDocument = true;
						continue;
					}

					int docIndex;
					if ((object)doc == lastDoc)
						docIndex = lastDocIndex;
					else {
						if (!docToIndex.TryGetValue(doc, out docIndex)) {
							docIndex = docs.Count;
							docs.Add(doc);
							docToIndex.Add(doc, docIndex);
						}
						lastDoc = doc;
						lastDocIndex = docIndex;
					}

					if (count >= instrOffsets.Length) {
						int newSize = count * 2;
						if (newSize < 64)
							newSize = 64;
						Array.Resize(ref seqPointDocs, newSize);
						Array.Resize(ref instrOffsets, newSize);
						Array.Resize(ref startLines, newSize);
						Array.Resize(ref startColumns, newSize);
						Array.Resize(ref endLines, newSize);
						Array.Resize(ref endColumns, newSize);
					}

					seqPointDocs[count] = docIndex;
					instrOffsets[count] = instrOffset;
					if (unchecked((uint)seqp.StartLine) > MaxLine || unchecked((uint)seqp.EndLine) > MaxLine ||
						unchecked((uint)seqp.StartColumn) > MaxColumn || unchecked((uint)seqp.EndColumn) > MaxColumn) {
						pdbWriter.Error("Invalid sequence point: start line {0}, start column {1}, end line {2}, end column {3}. Method {4} ({5:X8})",
							seqp.StartLine, seqp.StartColumn, seqp.EndLine, seqp.EndColumn, method, method.MDToken.Raw);
					}
					startLines[count] = FixValue(seqp.StartLine, MaxLine);
					startColumns[count] = FixValue(seqp.StartColumn, MaxColumn);
					endLines[count] = FixValue(seqp.EndLine, MaxLine);
					endColumns[count] = FixValue(seqp.EndColumn, MaxColumn);
					count++;
				}

				if (docs.Count == 0)
					return;
				if (docs.Count == 1) {
					pdbWriter.writer.DefineSequencePoints(pdbWriter.Add(docs[0]), (uint)count, instrOffsets, startLines, startColumns, endLines, endColumns);
					return;
				}

				// Stable counting sort by document
				int docCount = docs.Count;
				if (docStarts.Length < docCount)
					docStarts = new int[Math.Max(docCount, docStarts.Length * 2)];
				Array.Clear(docStarts, 0, docCount);
				for (int i = 0; i < count; i++)
					docStarts[seqPointDocs[i]]++;
				int start = 0;
				for (int d = 0; d < docCount; d++) {
					int n = docStarts[d];
					docStarts[d] = start;
					start += n;
				}
				if (sortedInstrOffsets.Length < count) {
					int newSize = instrOffsets.Length;
					sortedInstrOffsets = new int[newSize];
					sortedStartLines = new int[newSize];
					sortedStartColumns = new int[newSize];
					sortedEndLines = new int[newSize];
					sortedEndColumns = new int[newSize];
				}
				for (int i = 0; i < count; i++) {
					int j = docStarts[seqPointDocs[i]]++;
					sortedInstrOffsets[j] = instrOffsets[i];
					sortedStartLines[j] = startLines[i];
					sortedStartColumns[j] = startColumns[i];
					sortedEndLines[j] = endLines[i];
					sortedEndColumns[j] = endColumns[i];
				}

				// docStarts[d] is now the end of document d's points. The arrays must start at index 0, so
				// copy each document's points to the start of the unsorted arrays.
				int begin = 0;
				for (int d = 0; d < docCount; d++) {
					int end = docStarts[d];
					int n = end - begin;
					Array.Copy(sortedInstrOffsets, begin, instrOffsets, 0, n);
					Array.Copy(sortedStartLines, begin, startLines, 0, n);
					Array.Copy(sortedStartColumns, begin, startColumns, 0, n);
					Array.Copy(sortedEndLines, begin, endLines, 0, n);
					Array.Copy(sortedEndColumns, begin, endColumns, 0, n);
					pdbWriter.writer.DefineSequencePoints(pdbWriter.Add(docs[d]), (uint)n, instrOffsets, startLines, startColumns, endLines, endColumns);
					begin = end;
				}
			}
		}

		readonly struct CurrentMethod {
			readonly WindowsPdbWriter pdbWriter;
			public readonly MethodDef Method;
			readonly Dictionary<Instruction, uint> toOffset;
			public readonly uint BodySize;

			public CurrentMethod(WindowsPdbWriter pdbWriter, MethodDef method, CilBody body, Dictionary<Instruction, uint> toOffset) {
				this.pdbWriter = pdbWriter;
				Method = method;
				this.toOffset = toOffset;
				toOffset.Clear();
				uint offset = 0;
				var instructions = body.Instructions;
				int count = instructions.Count;
				for (int i = 0; i < count; i++) {
					var instr = instructions[i];
					// The method body writer doesn't write it either
					if (instr is null)
						continue;
					toOffset[instr] = offset;
					offset += (uint)instr.GetSize();
				}
				BodySize = offset;
			}

			/// <summary>
			/// Returns <c>true</c> if <paramref name="instr"/>'s offset is <paramref name="offset"/> (<c>null</c> = end of body).
			/// Doesn't log an error if the instruction isn't in the body.
			/// </summary>
			public readonly bool IsOffset(Instruction? instr, uint offset) {
				if (instr is null)
					return offset == BodySize;
				return toOffset.TryGetValue(instr, out uint instrOffset) && instrOffset == offset;
			}

			/// <summary>
			/// Gets the start of the scope. A scope without a valid start instruction is last, like in <see cref="GetOffset"/>.
			/// </summary>
			public readonly uint GetSortOffset(PdbScope? scope) =>
				scope?.Start is Instruction instr && toOffset.TryGetValue(instr, out uint offset) ? offset : BodySize;

			public readonly int GetOffset(Instruction? instr) {
				if (instr is null)
					return (int)BodySize;
				if (toOffset.TryGetValue(instr, out uint offset))
					return (int)offset;
				pdbWriter.Error("Instruction was removed from the body but is referenced from PdbScope: {0}", instr);
				return (int)BodySize;
			}
		}

		void Write(MethodDef method, CilBody body, List<PdbCustomDebugInfo> cdiBuilder) {
			uint rid = metadata.GetRid(method);
			if (rid == 0) {
				Error("Method {0} ({1:X8}) is not defined in this module ({2})", method, method.MDToken.Raw, module);
				return;
			}

			localsEndScopeIncValue = PdbUtils.IsEndInclusive(PdbFileKind.WindowsPDB, PdbState.GetCompiler(body, module.IsClr1x, moduleCompiler)) ? 1 : 0;
			var info = new CurrentMethod(this, method, body, instrToOffset);
			var symbolToken = new MDToken(MD.Table.Method, rid);
			writer.OpenMethod(symbolToken);
			seqPointsHelper.Write(this, method, body);

			// Don't modify the module: it may be read by another thread while it's being written
			var scope = body.PdbMethod?.Scope;
			// A scope can be reached twice only if the user's Scopes lists have a loop or share a
			// scope. Write it once so a loop ends.
			visitedScopes.Clear();
			dynamicLocals.Locals.Clear();
			tupleElementNames.Names.Clear();
			bool isVisualBasic = IsVisualBasic(method, body);
			var imports = scope?.ImportScope is PdbImportScope importScope && MustConvertImports(method, scope) ?
				importScopeConverter.Convert(method, importScope, isVisualBasic ? GetDefaultNamespace(method) : null) : null;
			var importStrings = GetImportStrings(method, imports, isVisualBasic, out bool isForwarded);
			VisualBasicHoistedLocals? hoistedLocals = null;
			TryGetCustomDebugInfo(method, out PdbStateMachineHoistedLocalScopesCustomDebugInfo? hoistedLocalScopes);
			bool hasVisualBasicHoistedLocals = hoistedLocalScopes is not null && (isVisualBasic || hoistedLocalScopes.VisualBasicLocals is not null);
			if (hasVisualBasicHoistedLocals) {
				// The user could've removed the scopes or replaced the body
				scope ??= new PdbScope();
				hoistedLocals = VisualBasicHoistedLocals.Create(method, hoistedLocalScopes!, body, ref scope, ref hoistedLocalsSteps, vbError, warning);
			}
			// Readers and debuggers only read the namespaces of the top-level scope that's written
			PdbScope? namespacesScope = null;
			var namespaces = scope is null ? null : GetNamespaces(scope, out namespacesScope);
			GetPseudoCustomDebugInfos(method, method.CustomDebugInfos, cdiBuilder, out var asyncMethod);
			importForwards.Update(method, ref namespaces, cdiBuilder);
			if (hasVisualBasicHoistedLocals)
				cdiBuilder.RemoveAll(static a => a.Kind == PdbCustomDebugInfoKind.StateMachineHoistedLocalScopes);
			else if (hasDefaultNamespace && !isVisualBasic)
				RemoveInvalidHoistedLocalScopes(method, cdiBuilder);
			FixLocals(method, body, scope, cdiBuilder);
			if (scope is null && namespaces?.Count > 0)
				scope = new PdbScope();
			// The native writer needs exactly one top-level scope and it must cover the whole method
			// (Roslyn does the same). A second top-level scope fails with E_FAIL and sequence points
			// after the end of the top-level scope are lost.
			if (scope is null)
				WriteEmptyRootScope(ref info);
			else if (IsEmptyRootWithOneScopeCoveringBody(ref info, scope) && hoistedLocals?.TryGetLocals(scope, out _) != true) {
				// The Windows PDB reader returns the method as the root scope with one child scope
				// that covers the whole method. Write it as is so a Windows PDB is written back unchanged.
				visitedScopes.Add(scope);
				if (!WriteScope(ref info, scope.Scopes[0], 0, 0, (int)info.BodySize, importStrings: importStrings, namespaces: namespaces, namespacesScope: namespacesScope, hoistedLocals: hoistedLocals))
					WriteEmptyRootScope(ref info);
			}
			else
				WriteScope(ref info, scope, 0, 0, (int)info.BodySize, isRoot: true, importStrings: importStrings, namespaces: namespaces, namespacesScope: namespacesScope, hoistedLocals: hoistedLocals);

			if (imports is not null && !isVisualBasic)
				AddImportInfos(method, imports, isForwarded, cdiBuilder);
			// If the user added the info of a Windows PDB, it's written and not the info of the locals
			if (dynamicLocals.Locals.Count != 0 && !cdiBuilder.Exists(static a => a.Kind == PdbCustomDebugInfoKind.DynamicLocals))
				cdiBuilder.Add(dynamicLocals);
			if (tupleElementNames.Names.Count != 0 && !cdiBuilder.Exists(static a => a.Kind == PdbCustomDebugInfoKind.TupleElementNames))
				cdiBuilder.Add(tupleElementNames);
			if (cdiBuilder.Count != 0) {
				customDebugInfoWriterContext.Logger = GetLogger();
				var cdiData = PdbCustomDebugInfoWriter.Write(metadata, method, customDebugInfoWriterContext, cdiBuilder);
				if (cdiData is not null) {
					if (cdiData.Length > MaxCustomDebugInfoSize) {
						Error("Method {0} ({1:X8}) has too much custom debug info for a Windows PDB: {2} bytes, the maximum is {3}",
							method, method.MDToken.Raw, cdiData.Length, MaxCustomDebugInfoSize);
					}
					else
						writer.SetSymAttribute(symbolToken, "MD2", cdiData);
				}
			}

			if (asyncMethod is not null) {
				if (!writer.SupportsAsyncMethods)
					Error("PDB symbol writer doesn't support writing async methods");
				else
					WriteAsyncMethod(ref info, asyncMethod);
			}

			try {
				writer.CloseMethod();
			}
			// An ArgumentException is E_INVALIDARG
			catch (Exception ex) when (ex is COMException or ArgumentException) {
				// Eg. a Windows PDB can only have about 65,500 types with debug info. All other types fail too, but one error is enough.
				if (!hasCloseMethodError)
					Error("The debug info of method {0} ({1:X8}) and maybe of others can't be written, the PDB could be too big: {2}", method, method.MDToken.Raw, ex.Message);
				hasCloseMethodError = true;
			}
		}

		// It's an error if they're written. A VB module's hoisted local scopes were always left out if there were no VB locals, so
		// it can't be an error if it's a C# method that was moved to a VB module.
		void RemoveInvalidHoistedLocalScopes(MethodDef method, List<PdbCustomDebugInfo> infos) {
			int index = infos.FindIndex(static a => a is PdbStateMachineHoistedLocalScopesCustomDebugInfo);
			if (index < 0)
				return;
			foreach (var scope in ((PdbStateMachineHoistedLocalScopesCustomDebugInfo)infos[index]).Scopes) {
				if (scope.IsSynthesizedLocal || (scope.Start is not null && instrToOffset.ContainsKey(scope.Start) && (scope.End is null || instrToOffset.ContainsKey(scope.End))))
					continue;
				Warning("The hoisted local scopes aren't written, maybe an instruction was removed from the body. Method {0} ({1:X8})", method, method.MDToken.Raw);
				infos.RemoveAt(index);
				return;
			}
		}

		// Gets the namespaces of the method. The Windows PDB reader returns the method as the root scope, and the namespaces are
		// in its child scope (childScope). The child can't be written as the top-level scope if the body or the root scope was
		// changed (eg. an instruction was inserted at the start), so its namespaces are written to the root scope.
		static IList<string> GetNamespaces(PdbScope rootScope, out PdbScope? childScope) {
			childScope = null;
			var scopes = rootScope.Scopes;
			int count = scopes.Count;
			for (int i = 0; i < count; i++) {
				if (scopes[i]?.Namespaces.Count > 0) {
					childScope = scopes[i];
					break;
				}
			}
			if (childScope is null || childScope == rootScope)
				return rootScope.Namespaces;
			if (rootScope.Namespaces.Count == 0)
				return childScope.Namespaces;
			var result = new List<string>(childScope.Namespaces);
			result.AddRange(rootScope.Namespaces);
			return result;
		}

		// The imports of a portable PDB are converted, unless the user added the imports of a Windows PDB
		bool MustConvertImports(MethodDef method, PdbScope scope) {
			// The compilers don't write the imports of a kickoff method: the MoveNext method has them
			if (stateMachineTypes is not null && stateMachineTypes.ContainsKey(method))
				return false;
			foreach (var cdi in method.CustomDebugInfos) {
				if (cdi?.Kind == PdbCustomDebugInfoKind.StateMachineTypeName)
					return false;
			}
			bool hasImports = GetNamespaces(scope, out _).Count != 0;
			foreach (var cdi in method.CustomDebugInfos) {
				hasImports |= cdi?.Kind is PdbCustomDebugInfoKind.UsingGroups or PdbCustomDebugInfoKind.ForwardMethodInfo or
					PdbCustomDebugInfoKind.ForwardModuleInfo;
			}
			if (!hasImports)
				return true;
			Warning("PdbScope.ImportScope isn't written: the method already has the imports of a Windows PDB (PdbScope.Namespaces or custom debug info). Method {0} ({1:X8})",
				method, method.MDToken.Raw);
			return false;
		}

		// The first method with the imports gets the strings and the others refer to it: a VB method with a string and
		// a C# method with custom debug info
		List<string>? GetImportStrings(MethodDef method, WindowsPdbImports? imports, bool isVisualBasic, out bool isForwarded) {
			isForwarded = false;
			if (imports is null)
				return null;
			var result = new List<string>();
			if (imports.Method is null) {
				imports.Method = method;
				result.AddRange(imports.Strings);
				// No other method needs them
				imports.Strings.Clear();
				imports.Strings.TrimExcess();
			}
			else {
				isForwarded = true;
				if (isVisualBasic)
					result.Add("@" + new MDToken(MD.Table.Method, metadata.GetRid(imports.Method)).Raw.ToString(CultureInfo.InvariantCulture));
			}
			if (imports.Aliases.Method is null)
				result.AddRange(imports.Aliases.Strings);
			return result;
		}

		static void AddImportInfos(MethodDef method, WindowsPdbImports imports, bool isForwarded, List<PdbCustomDebugInfo> cdiBuilder) {
			var aliasesMethod = imports.Aliases.Method;
			if (isForwarded)
				cdiBuilder.Add(new PdbForwardMethodInfoCustomDebugInfo(imports.Method!));
			else {
				if (imports.Groups.Count != 0) {
					var usingGroups = new PdbUsingGroupsCustomDebugInfo(imports.Groups.Count);
					foreach (var group in imports.Groups)
						usingGroups.UsingCounts.Add(group);
					cdiBuilder.Add(usingGroups);
				}
				if (aliasesMethod is not null)
					cdiBuilder.Add(new PdbForwardModuleInfoCustomDebugInfo(aliasesMethod));
			}
			if (aliasesMethod is null && imports.Aliases.Strings.Count != 0)
				imports.Aliases.Method = method;
		}

		// The infos of a Windows PDB have the locals of the method. They're infos of the method and not of its body, so they can
		// have locals that were removed, eg. if the method has a new body.
		void FixLocals(MethodDef method, CilBody body, PdbScope? rootScope, List<PdbCustomDebugInfo> infos) {
			Dictionary<Local, List<string>>? localToNames = null;
			for (int i = infos.Count - 1; i >= 0; i--) {
				switch (infos[i]) {
				case PdbDynamicLocalsCustomDebugInfo { Locals.Count: > 0 } oldInfo:
					var newInfo = new PdbDynamicLocalsCustomDebugInfo(oldInfo.Locals.Count);
					foreach (var local in oldInfo.Locals) {
						// It's an error if it's written
						if (local is null) {
							newInfo.Locals.Add(null!);
							continue;
						}
						if (!TryGetName(method, body, localToNames ??= GetPdbLocalNames(rootScope), local.Local, local.Name, out var name))
							continue;
						if (name.Length > 64 || local.Flags.Count > 64) {
							Warning("The dynamic flags of local {0} aren't written: a Windows PDB can only have 64 flags and names with 64 chars. Method {1} ({2:X8})",
								name, method, method.MDToken.Raw);
							continue;
						}
						if (name == local.Name)
							newInfo.Locals.Add(local);
						else {
							var newLocal = new PdbDynamicLocal(local.Flags.Count) { Name = name, Local = local.Local };
							foreach (byte flag in local.Flags)
								newLocal.Flags.Add(flag);
							newInfo.Locals.Add(newLocal);
						}
					}
					if (newInfo.Locals.Count == 0)
						infos.RemoveAt(i);
					else
						infos[i] = newInfo;
					break;

				case PdbTupleElementNamesCustomDebugInfo { Names.Count: > 0 } oldInfo:
					var newTuples = new PdbTupleElementNamesCustomDebugInfo(oldInfo.Names.Count);
					foreach (var names in oldInfo.Names) {
						if (names is null) {
							newTuples.Names.Add(null!);
							continue;
						}
						if (!TryGetName(method, body, localToNames ??= GetPdbLocalNames(rootScope), names.Local, names.Name, out var name))
							continue;
						if (name == names.Name)
							newTuples.Names.Add(names);
						else {
							var newNames = new PdbTupleElementNames(names.TupleElementNames.Count) { Name = name, Local = names.Local };
							foreach (var elementName in names.TupleElementNames)
								newNames.TupleElementNames.Add(elementName);
							newTuples.Names.Add(newNames);
						}
					}
					if (newTuples.Names.Count == 0)
						infos.RemoveAt(i);
					else
						infos[i] = newTuples;
					break;
				}
			}
		}

		// Returns false if the local isn't in the body. The name must be the name of the PDB local, or debuggers don't find the
		// local (they check the name if it's the first local). It's another name if the user only renamed one of them.
		bool TryGetName(MethodDef method, CilBody body, Dictionary<Local, List<string>> localToNames, Local? local, string name, [NotNullWhen(true)] out string? result) {
			result = name;
			// It's a constant
			if (local is null)
				return true;
			if (unchecked((uint)local.Index) >= (uint)body.Variables.Count || body.Variables[local.Index] != local) {
				Warning("The dynamic flags or tuple element names of local {0} aren't written, it was removed from the body. Method {1} ({2:X8})",
					name, method, method.MDToken.Raw);
				result = null;
				return false;
			}
			// More than one PDB local can use the same local
			if (localToNames.TryGetValue(local, out var names) && !names.Contains(name) && names[0].Length != 0)
				result = names[0];
			return true;
		}

		static Dictionary<Local, List<string>> GetPdbLocalNames(PdbScope? rootScope) {
			var result = new Dictionary<Local, List<string>>();
			var visited = new HashSet<PdbScope>();
			var stack = new Stack<PdbScope?>();
			stack.Push(rootScope);
			while (stack.Count != 0) {
				var scope = stack.Pop();
				if (scope is null || !visited.Add(scope))
					continue;
				foreach (var pdbLocal in scope.Variables) {
					// The Local of a VB hoisted local is an unrelated local
					if (pdbLocal?.Local is not Local local || VisualBasicHoistedLocals.TryGetIndex(pdbLocal.Name, out _))
						continue;
					if (!result.TryGetValue(local, out var names))
						result.Add(local, names = []);
					names.Add(pdbLocal.Name);
				}
				foreach (var child in scope.Scopes)
					stack.Push(child);
			}
			return result;
		}

		// Like the C# compiler and Pdb2Pdb, a dynamic local with too many flags or a too long name is ignored
		void AddCustomDebugInfosOfLocal(string? name, Local? local, IList<PdbCustomDebugInfo> customDebugInfos, Instruction? scopeStart, Instruction? scopeEnd) {
			int count = customDebugInfos.Count;
			for (int i = 0; i < count; i++) {
				if (name is null)
					continue;
				switch (customDebugInfos[i]) {
				case PdbDynamicLocalVariablesCustomDebugInfo { Flags: { Length: > 0 and <= 64 } flags } when name.Length < 64:
					// A portable PDB has a multiple of 8 flags. The extra flags are ignored by debuggers, but it's an error if there
					// are too few of them, so the last ones can't be removed.
					var dynamicLocal = new PdbDynamicLocal(flags.Length) { Name = name, Local = local };
					foreach (bool flag in flags)
						dynamicLocal.Flags.Add(flag ? (byte)1 : (byte)0);
					dynamicLocals.Locals.Add(dynamicLocal);
					break;

				case PortablePdbTupleElementNamesCustomDebugInfo { Names.Count: > 0 } tupleInfo:
					var names = new PdbTupleElementNames { Name = name, Local = local };
					// Only a constant has a scope
					if (local is null) {
						names.ScopeStart = scopeStart;
						names.ScopeEnd = scopeEnd;
					}
					foreach (var elementName in tupleInfo.Names)
						names.TupleElementNames.Add(elementName ?? string.Empty);
					tupleElementNames.Names.Add(names);
					break;
				}
			}
		}

		// A portable PDB has the kickoff method of an iterator's MoveNext method (PdbIteratorMethodCustomDebugInfo), a
		// Windows PDB has the state machine type of the kickoff method (PdbStateMachineTypeNameCustomDebugInfo, the
		// compilers write it for iterator and async kickoff methods). The state machine type of an iterator or async
		// kickoff method is the type of its MoveNext method.
		Dictionary<MethodDef, TypeDef>? GetStateMachineTypes() {
			Dictionary<MethodDef, TypeDef>? dict = null;
			foreach (var type in module.GetTypes()) {
				if (type is null)
					continue;
				foreach (var method in type.Methods) {
					if (method is null || !method.HasCustomDebugInfos)
						continue;
					foreach (var cdi in method.CustomDebugInfos) {
						var kickoffMethod = cdi switch {
							PdbIteratorMethodCustomDebugInfo iterator => iterator.KickoffMethod,
							PdbAsyncMethodCustomDebugInfo async => async.KickoffMethod,
							_ => null,
						};
						if (kickoffMethod is not null && kickoffMethod != method) {
							dict ??= [];
							if (!dict.ContainsKey(kickoffMethod))
								dict[kickoffMethod] = type;
						}
					}
				}
			}
			// Portable PDBs of older compilers don't have the kickoff methods of iterators. They're found with their attribute,
			// or the name of the state machine type if the kickoff method's body uses it.
			if (pdbState.OriginalPdbFileKind != PdbFileKind.WindowsPDB) {
				// A state machine type only has one kickoff method
				var usedTypes = new HashSet<TypeDef>();
				if (dict is not null)
					usedTypes.UnionWith(dict.Values);
				foreach (var type in module.GetTypes()) {
					if (type is not null && type.HasNestedTypes)
						AddStateMachineTypes(type, usedTypes, ref dict);
				}
			}
			return dict;
		}

		static void AddStateMachineTypes(TypeDef type, HashSet<TypeDef> usedTypes, ref Dictionary<MethodDef, TypeDef>? dict) {
			Dictionary<string, TypeDef>? typeNameToType = null;
			// Overloaded methods: more than one type can have the method's name
			Dictionary<string, List<TypeDef>>? methodNameToTypes = null;
			foreach (var nestedType in type.NestedTypes) {
				if (nestedType is null || usedTypes.Contains(nestedType))
					continue;
				var name = nestedType.Name.String;
				if (!TryGetStateMachineMethodName(name, out var methodName) || nestedType.FindMethod("MoveNext") is null)
					continue;
				typeNameToType ??= new(StringComparer.Ordinal);
				methodNameToTypes ??= new(StringComparer.Ordinal);
				// Merged files can have more than one type with the same name. The PDB only has the name, so it can be any of them.
				if (!typeNameToType.ContainsKey(name))
					typeNameToType.Add(name, nestedType);
				if (!methodNameToTypes.TryGetValue(methodName, out var types))
					methodNameToTypes.Add(methodName, types = []);
				types.Add(nestedType);
			}
			if (typeNameToType is null)
				return;
			List<MethodDef>? methodsWithoutAttribute = null;
			foreach (var method in type.Methods) {
				if (method is null || (dict is not null && dict.ContainsKey(method)))
					continue;
				if (TryGetStateMachineAttribute(method, out var typeName)) {
					if (typeName is not null && typeNameToType.TryGetValue(typeName, out var stateMachineType) && usedTypes.Add(stateMachineType))
						(dict ??= [])[method] = stateMachineType;
				}
				// The attribute is only used if the target framework has it
				else if (methodNameToTypes!.ContainsKey(method.Name.String.Replace('.', '-')))
					(methodsWithoutAttribute ??= []).Add(method);
			}
			if (methodsWithoutAttribute is null)
				return;
			var methodTypes = new HashSet<ITypeDefOrRef>();
			foreach (var method in methodsWithoutAttribute) {
				methodTypes.Clear();
				AddUsedTypes(method.Body, methodTypes);
				if (methodTypes.Count == 0)
					continue;
				// It can also be a normal method with the same name as the kickoff method
				foreach (var stateMachineType in methodNameToTypes![method.Name.String.Replace('.', '-')]) {
					if (!usedTypes.Contains(stateMachineType) && methodTypes.Contains(stateMachineType)) {
						usedTypes.Add(stateMachineType);
						(dict ??= [])[method] = stateMachineType;
						break;
					}
				}
			}
		}

		// A kickoff method creates an instance of the class, or has a local if it's a struct
		static void AddUsedTypes(CilBody? body, HashSet<ITypeDefOrRef> types) {
			if (body is null)
				return;
			foreach (var local in body.Variables) {
				if (local?.Type.RemovePinnedAndModifiers() is { } localType && localType.ToTypeDefOrRef()?.ScopeType is TypeDef type)
					types.Add(type);
			}
			foreach (var instr in body.Instructions) {
				if (instr?.OpCode.Code == Code.Newobj && instr.Operand is IMethod method && method.DeclaringType?.ScopeType is TypeDef type)
					types.Add(type);
			}
		}

		// C#: <method>d__1. VB: VB$StateMachine_1_method. There's a '-' instead of a '.' in the method's name.
		static bool TryGetStateMachineMethodName(string typeName, [NotNullWhen(true)] out string? methodName) {
			methodName = null;
			if (typeName.Length != 0 && typeName[0] == '<') {
				// The method's name can have a '>' too, eg. if it's a lambda
				int index = typeName.LastIndexOf(">d", StringComparison.Ordinal);
				if (index < 0)
					return false;
				methodName = typeName.Substring(1, index - 1);
				return true;
			}
			const string visualBasicPrefix = "VB$StateMachine_";
			if (typeName.StartsWith(visualBasicPrefix, StringComparison.Ordinal)) {
				int index = typeName.IndexOf('_', visualBasicPrefix.Length);
				if (index < 0)
					return false;
				methodName = typeName.Substring(index + 1);
				return true;
			}
			return false;
		}

		static bool TryGetStateMachineAttribute(MethodDef method, out string? typeName) {
			typeName = null;
			foreach (var ca in method.CustomAttributes) {
				if (ca?.TypeFullName is not ("System.Runtime.CompilerServices.IteratorStateMachineAttribute" or
					"System.Runtime.CompilerServices.AsyncStateMachineAttribute" or "System.Runtime.CompilerServices.AsyncIteratorStateMachineAttribute"))
					continue;
				if (ca.ConstructorArguments.Count == 1 && ca.ConstructorArguments[0].Value is TypeDefOrRefSig attributeType)
					typeName = attributeType.TypeDefOrRef.Name;
				return true;
			}
			return false;
		}

		void GetPseudoCustomDebugInfos(MethodDef method, IList<PdbCustomDebugInfo> customDebugInfos, List<PdbCustomDebugInfo> cdiBuilder, out PdbAsyncMethodCustomDebugInfo? asyncMethod) {
			cdiBuilder.Clear();
			asyncMethod = null;
			if (stateMachineTypes is not null && stateMachineTypes.TryGetValue(method, out var stateMachineType) && !HasStateMachineTypeName(customDebugInfos))
				cdiBuilder.Add(new PdbStateMachineTypeNameCustomDebugInfo(stateMachineType));
			int count = customDebugInfos.Count;
			for (int i = 0; i < count; i++) {
				var cdi = customDebugInfos[i];
				if (cdi is null) {
					Error("Custom debug info is null. Method {0} ({1:X8})", method, method.MDToken.Raw);
					continue;
				}
				switch (cdi.Kind) {
				case PdbCustomDebugInfoKind.AsyncMethod:
					if (asyncMethod is not null)
						Error("Duplicate async method custom debug info");
					else
						asyncMethod = (PdbAsyncMethodCustomDebugInfo)cdi;
					break;

				case PdbCustomDebugInfoKind.IteratorMethod:
					// Written as the kickoff method's state machine type, see GetStateMachineTypes()
					break;

				case PdbCustomDebugInfoKind.PrimaryConstructorInformationBlob:
					// A Windows PDB can't store it. Roslyn only writes it to portable PDBs and pdb2pdb drops it too:
					// it's left out without an error so the rest of the PDB is written.
					break;

				default:
					if (unchecked((uint)cdi.Kind) > byte.MaxValue)
						Error("Custom debug info {0} isn't supported by Windows PDB files", cdi.Kind);
					else
						cdiBuilder.Add(cdi);
					break;
				}
			}
		}

		static bool HasStateMachineTypeName(IList<PdbCustomDebugInfo> customDebugInfos) {
			foreach (var cdi in customDebugInfos) {
				if (cdi?.Kind == PdbCustomDebugInfoKind.StateMachineTypeName)
					return true;
			}
			return false;
		}

		uint GetMethodToken(MethodDef method) {
			uint rid = metadata.GetRid(method);
			if (rid == 0)
				Error("Method {0} ({1:X8}) is not defined in this module ({2})", method, method.MDToken.Raw, module);
			return new MDToken(MD.Table.Method, rid).Raw;
		}

		void WriteAsyncMethod(ref CurrentMethod info, PdbAsyncMethodCustomDebugInfo asyncMethod) {
			if (asyncMethod.KickoffMethod is null) {
				Error("KickoffMethod is null");
				return;
			}

			uint kickoffMethod = GetMethodToken(asyncMethod.KickoffMethod);
			writer.DefineKickoffMethod(kickoffMethod);

			if (asyncMethod.CatchHandlerInstruction is not null) {
				int catchHandlerILOffset = info.GetOffset(asyncMethod.CatchHandlerInstruction);
				writer.DefineCatchHandlerILOffset((uint)catchHandlerILOffset);
			}

			var stepInfos = asyncMethod.StepInfos;
			if (stepInfos.Count > MaxAsyncSteps) {
				Error("Async method {0} ({1:X8}) has too many steps for a Windows PDB: {2}, the maximum is {3}",
					info.Method, info.Method.MDToken.Raw, stepInfos.Count, MaxAsyncSteps);
				return;
			}
			var yieldOffsets = new uint[stepInfos.Count];
			var breakpointOffset = new uint[stepInfos.Count];
			var breakpointMethods = new uint[stepInfos.Count];
			for (int i = 0; i < yieldOffsets.Length; i++) {
				var stepInfo = stepInfos[i];
				if (stepInfo.YieldInstruction is null) {
					Error("YieldInstruction is null");
					return;
				}
				if (stepInfo.BreakpointMethod is null) {
					Error("BreakpointMethod is null");
					return;
				}
				if (stepInfo.BreakpointInstruction is null) {
					Error("BreakpointInstruction is null");
					return;
				}
				yieldOffsets[i] = (uint)info.GetOffset(stepInfo.YieldInstruction);
				breakpointOffset[i] = (uint)GetExternalInstructionOffset(ref info, stepInfo.BreakpointMethod, stepInfo.BreakpointInstruction);
				breakpointMethods[i] = GetMethodToken(stepInfo.BreakpointMethod);
			}
			// The native writer only accepts steps whose yield offsets get bigger (else it fails with E_INVALIDARG).
			// They can be in another order if the code of the method was moved.
			if (!IsStrictlyIncreasing(yieldOffsets)) {
				var order = new int[yieldOffsets.Length];
				for (int i = 0; i < order.Length; i++)
					order[i] = i;
				// The index makes the sort stable
				Array.Sort(order, (a, b) => yieldOffsets[a] != yieldOffsets[b] ? yieldOffsets[a].CompareTo(yieldOffsets[b]) : a.CompareTo(b));
				yieldOffsets = Reorder(yieldOffsets, order);
				breakpointOffset = Reorder(breakpointOffset, order);
				breakpointMethods = Reorder(breakpointMethods, order);
				if (!IsStrictlyIncreasing(yieldOffsets)) {
					Error("Two steps of an async method have the same yield instruction. Method {0} ({1:X8})", info.Method, info.Method.MDToken.Raw);
					return;
				}
			}
			writer.DefineAsyncStepInfo(yieldOffsets, breakpointOffset, breakpointMethods);
		}

		// The size of a symbol record is a 16-bit integer. The native writer fails (a COMException, or an OutOfMemoryException
		// from CloseMethod() on .NET Framework) if there's more data. The custom debug info's size is a multiple of 4 and a
		// step has 12 bytes.
		const int MaxCustomDebugInfoSize = 65504;
		const int MaxAsyncSteps = 5455;

		static bool IsStrictlyIncreasing(uint[] values) {
			for (int i = 1; i < values.Length; i++) {
				if (values[i] <= values[i - 1])
					return false;
			}
			return true;
		}

		static uint[] Reorder(uint[] values, int[] order) {
			var result = new uint[values.Length];
			for (int i = 0; i < result.Length; i++)
				result[i] = values[order[i]];
			return result;
		}

		int GetExternalInstructionOffset(ref CurrentMethod info, MethodDef method, Instruction instr) {
			if (info.Method == method)
				return info.GetOffset(instr);
			var body = method.Body;
			if (body is null) {
				Error("Method body is null");
				return 0;
			}
			externalInstructionOffsets ??= new InstructionOffsetCache();
			if (externalInstructionOffsets.TryGetOffset(method, body, instr, out uint offset))
				return (int)offset;
			Error("Async method instruction has been removed but it's still being referenced by PDB info: BP Instruction: {0}, BP Method: {1} (0x{2:X8}), Current Method: {3} (0x{4:X8})", instr, method, method.MDToken.Raw, info.Method, info.Method.MDToken.Raw);
			return 0;
		}

		static bool IsEmptyRootWithOneScopeCoveringBody(ref CurrentMethod info, PdbScope scope) {
			if (scope.Namespaces.Count != 0 || scope.Variables.Count != 0 || scope.Constants.Count != 0)
				return false;
			var scopes = scope.Scopes;
			if (scopes.Count != 1)
				return false;
			var child = scopes[0];
			return child is not null && info.IsOffset(child.Start, 0) && info.IsOffset(child.End, info.BodySize);
		}

		void WriteEmptyRootScope(ref CurrentMethod info) {
			writer.OpenScope(0);
			writer.CloseScope((int)info.BodySize);
		}

		// Microsoft.DiaSymReader.Native needs about 1.5 KB of native stack for each nested scope and crashes the
		// process (stack overflow) at about 680 levels on a 1.5 MB thread stack. The F# compiler's PDBs have up to 278 levels.
		internal const int MaxScopeDepth = 350;

		// namespaces: the namespaces of the top-level scope, null if it's not the top-level scope
		// namespacesScope: the scope whose namespaces are already in the top-level scope
		bool WriteScope(ref CurrentMethod info, PdbScope scope, int recursionCounter, int parentStartOffset, int parentEndOffset, bool isRoot = false,
			List<string>? importStrings = null, IList<string>? namespaces = null, PdbScope? namespacesScope = null, VisualBasicHoistedLocals? hoistedLocals = null) {
			if (recursionCounter >= MaxScopeDepth) {
				Error("Too many PdbScopes");
				return false;
			}
			if (scope is null) {
				Error("PDB scope is null. Method {0} ({1:X8})", info.Method, info.Method.MDToken.Raw);
				return false;
			}
			if (!visitedScopes.Add(scope)) {
				Error("PDB scope is used more than once in the method (Scopes loop?). Method {0} ({1:X8})", info.Method, info.Method.MDToken.Raw);
				return false;
			}

			int startOffset, endOffset;
			if (isRoot) {
				// Ignore the root's Start/End, see the caller
				startOffset = 0;
				endOffset = (int)info.BodySize;
			}
			else {
				// null is the end of the method. The reader also returns it if an empty scope is at the end.
				if (scope.IsLostWithoutStart) {
					Warning("PdbScope.Start is null: it's an empty scope at the end of the method and its locals can't be used. Method {0} ({1:X8})",
						info.Method, info.Method.MDToken.Raw);
				}
				startOffset = info.GetOffset(scope.Start);
				endOffset = info.GetOffset(scope.End);
			}
			if (endOffset < startOffset) {
				Error("PDB scope's end instruction is before its start instruction. Method {0} ({1:X8})", info.Method, info.Method.MDToken.Raw);
				endOffset = startOffset;
			}
			if (startOffset < parentStartOffset || endOffset > parentEndOffset) {
				// The native writer fails if a scope starts before its parent and a debugger can't use a
				// scope that ends after its parent
				Error("PDB scope isn't inside its parent scope. Method {0} ({1:X8})", info.Method, info.Method.MDToken.Raw);
				startOffset = Math.Min(Math.Max(startOffset, parentStartOffset), parentEndOffset);
				endOffset = Math.Min(Math.Max(endOffset, startOffset), parentEndOffset);
			}
			writer.OpenScope(startOffset);
			AddLocals(info.Method, scope.Variables, (uint)startOffset, (uint)endOffset, hoistedLocals);
			if (hoistedLocals is not null && hoistedLocals.TryGetLocals(scope, out var scopeHoistedLocals)) {
				uint localsToken = metadata.GetLocalVarSigToken(info.Method);
				// The native writer needs a signature, but the body has no locals if all of them are fields
				if (localsToken == 0 && !metadata.NoMethodBodies)
					localsToken = metadata.GetToken(emptyLocalSig).Raw;
				foreach (var hoistedLocal in scopeHoistedLocals) {
					if (localsToken != 0 && IsValidLocalName(info.Method, hoistedLocal.Name, vbError))
						writer.DefineLocalVariable(hoistedLocal.Name, 0, localsToken, 1, (uint)hoistedLocal.Slot, 0, 0, (uint)startOffset, (uint)endOffset);
				}
			}
			if (scope.Constants.Count > 0) {
				var constants = scope.Constants;
				var sig = new FieldSig();
				for (int i = 0; i < constants.Count; i++) {
					var constant = constants[i];
					if (constant is null) {
						Error("PDB constant is null. Method {0} ({1:X8})", info.Method, info.Method.MDToken.Raw);
						continue;
					}
					if (HasNulChar(constant.Name)) {
						Error("Constant name contains a NUL char: {0}. Method {1} ({2:X8})", constant.Name.Replace("\0", "\\0"), info.Method, info.Method.MDToken.Raw);
						continue;
					}
					if (IsTooLongForWindowsPdb(constant.Name, out int nameSize)) {
						Error("Constant name is too long for a Windows PDB: {0} bytes in UTF-8, the maximum is {1}. Method {2} ({3:X8})",
							nameSize, MaxNameSize, info.Method, info.Method.MDToken.Raw);
						continue;
					}
					// A Windows PDB constant's signature token can be 0 (eg. Pdb2Pdb if there's no StandAloneSig
					// with the constant's type), and then the constant has no type
					uint token;
					if (constant.Type is null)
						token = 0;
					else {
						sig.Type = constant.Type;
						token = metadata.GetToken(sig).Raw;
					}
					// Nothing is reported if it was read from a file and wasn't changed
					if (!constant.IsOriginal && LocalConstantSigBlobWriter.IsNullPrimitiveConstant(constant.Type, constant.Value)) {
						Warning("PDB constant '{0}': {1}. Method {2} ({3:X8})", constant.Name, LocalConstantSigBlobWriter.GetNullPrimitiveConstantMessage(constant.Type!),
							info.Method, info.Method.MDToken.Raw);
					}
					var value = constant.Value ?? boxedZeroInt32;
					if (!IsSupportedConstant(value)) {
						Error("Constant {0} has an unsupported type: {1}. Method {2} ({3:X8})", constant.Name, value.GetType(), info.Method, info.Method.MDToken.Raw);
						continue;
					}
					if (!FitsInInt32(value)) {
						Error("Constant {0} is too big for a Windows PDB: a {1} can only have 32 bits. Method {2} ({3:X8})",
							constant.Name, value.GetType(), info.Method, info.Method.MDToken.Raw);
						continue;
					}
					if (value is string text) {
						text = ReplaceUnpairedSurrogates(text);
						// Like Roslyn, the size is checked before the native writer is called: it throws if the string is
						// too long (an ArgumentException, or a COMException), and it doesn't count a NUL char correctly
						int size = Encoding.UTF8.GetByteCount(text) + 1;
						if (size > MaxStringConstantSize) {
							Error("String constant {0} is too long for a Windows PDB: {1} bytes in UTF-8 (with the terminating NUL), the maximum is {2}. Method {3} ({4:X8})",
								constant.Name, size, MaxStringConstantSize, info.Method, info.Method.MDToken.Raw);
							continue;
						}
						value = text;
					}
					writer.DefineConstant(constant.Name, value, token);
					if (constant.HasCustomDebugInfos) {
						// The first instruction and null (the end) are the root scope's instructions
						var instrs = info.Method.Body!.Instructions;
						AddCustomDebugInfosOfLocal(constant.Name, null, constant.CustomDebugInfos,
							isRoot ? instrs.Count == 0 ? null : instrs[0] : scope.Start, isRoot ? null : scope.End);
					}
				}
			}
			if (importStrings is not null) {
				bool isVisualBasic = IsVisualBasic(info.Method, info.Method.Body!);
				foreach (var importString in importStrings)
					WriteNamespace(ref info, importString, isVisualBasic ? vbError : error);
			}
			var scopeNamespaces = namespaces ?? (scope == namespacesScope ? Array2.Empty<string>() : scope.Namespaces);
			int count = scopeNamespaces.Count;
			for (int i = 0; i < count; i++) {
				var ns = scopeNamespaces[i];
				if (!TryGetMethodRid(ns, out uint rid))
					WriteNamespace(ref info, ns, error);
				else if (TryGetMethodWithNamespaces(info.Method, rid, out var otherMethod))
					WriteNamespacesOfMethod(ref info, otherMethod);
				else if (PdbUtils.GetOriginalModule(info.Method) == module)
					WriteNamespace(ref info, ns, error);
				// It would be the token of another method
				else {
					Warning("The imports of method {0} ({1:X8}) aren't written: they're the imports of a method in another module that can't be found, maybe the module was disposed",
						info.Method, info.Method.MDToken.Raw);
				}
			}
			var scopes = GetSortedScopes(ref info, scope.Scopes);
			count = scopes.Count;
			for (int i = 0; i < count; i++)
				WriteScope(ref info, scopes[i], recursionCounter + 1, startOffset, endOffset, namespacesScope: namespacesScope, hoistedLocals: hoistedLocals);
			writer.CloseScope(startOffset == 0 && endOffset == info.BodySize ? endOffset : endOffset - localsEndScopeIncValue);
			return true;
		}

		// Pdb2Pdb ignores a scope that starts before the previous scope, and all scopes after it
		static IList<PdbScope> GetSortedScopes(ref CurrentMethod info, IList<PdbScope> scopes) {
			int count = scopes.Count;
			if (count <= 1)
				return scopes;
			uint prevOffset = 0;
			int index = 0;
			while (index < count && info.GetSortOffset(scopes[index]) is uint offset && offset >= prevOffset) {
				prevOffset = offset;
				index++;
			}
			if (index == count)
				return scopes;
			var offsets = new uint[count];
			var order = new int[count];
			for (int i = 0; i < count; i++) {
				offsets[i] = info.GetSortOffset(scopes[i]);
				order[i] = i;
			}
			// The index makes the sort stable
			Array.Sort(order, (a, b) => offsets[a] != offsets[b] ? offsets[a].CompareTo(offsets[b]) : a.CompareTo(b));
			var result = new PdbScope[count];
			for (int i = 0; i < count; i++)
				result[i] = scopes[order[i]];
			return result;
		}

		/// <summary>
		/// Returns <c>false</c> if it's an error to write it, see WriteNamespace()
		/// </summary>
		internal static bool IsValidNamespace([NotNullWhen(true)] string? ns) => ns is not null && !HasNulChar(ns) && !IsTooLongForWindowsPdb(ns, out _);

		void WriteNamespace(ref CurrentMethod info, string ns, Action<string, object?[]> report) {
			if (ns is null) {
				report("Namespace (using) is null. Method {0} ({1:X8})", [info.Method, info.Method.MDToken.Raw]);
				return;
			}
			if (HasNulChar(ns)) {
				report("Namespace (using) contains a NUL char: {0}. Method {1} ({2:X8})", [ns.Replace("\0", "\\0"), info.Method, info.Method.MDToken.Raw]);
				return;
			}
			// Like Roslyn (MetadataWriter.IsUsingStringTooLong), the same limit as a local's name
			if (IsTooLongForWindowsPdb(ns, out int nsSize)) {
				report("Namespace (using) is too long for a Windows PDB: {0} bytes in UTF-8, the maximum is {1}. Method {2} ({3:X8})",
					[nsSize, MaxNameSize, info.Method, info.Method.MDToken.Raw]);
				return;
			}
			writer.UsingNamespace(ns);
		}

		// The VB compiler only writes the imports of a file to one of its methods. The other methods have the string
		// "@<token>", eg. "@100663297": they have the same imports as the method with that (decimal) token.
		static bool TryGetMethodRid(string? ns, out uint rid) {
			rid = 0;
			if (ns is null || ns.Length < 2 || ns[0] != '@')
				return false;
			ulong token = 0;
			for (int i = 1; i < ns.Length; i++) {
				if (ns[i] is < '0' or > '9')
					return false;
				token = token * 10 + (uint)(ns[i] - '0');
				if (token > uint.MaxValue)
					return false;
			}
			var mdToken = new MDToken((uint)token);
			rid = mdToken.Rid;
			return mdToken.Table == MD.Table.Method;
		}

		// The rid is the method's rid in the file that owner was read from, owner could've been moved to another module
		bool TryGetMethodWithNamespaces(MethodDef owner, uint rid, [NotNullWhen(true)] out MethodDef? method) {
			method = null;
			if (PdbUtils.GetOriginalModule(owner) is not ModuleDefMD md)
				return false;
			// The metadata is null if the module was disposed
			if (md.Metadata is not null)
				method = md.ResolveMethod(rid);
			else {
				if (!disposedModuleToMethods.TryGetValue(md, out var methods)) {
					disposedModuleToMethods.Add(md, methods = []);
					foreach (var type in module.GetTypes()) {
						if (type is null)
							continue;
						foreach (var movedMethod in type.Methods) {
							if (movedMethod is MethodDefMD mdMethod && mdMethod.ReaderModule == md)
								methods[mdMethod.OrigRid] = mdMethod;
						}
					}
				}
				methods.TryGetValue(rid, out method);
			}
			return method is not null;
		}

		// Writes "@<token>" with the new token of the method, or its namespaces if the method was removed
		void WriteNamespacesOfMethod(ref CurrentMethod info, MethodDef method) {
			var scope = method.Body?.PdbMethod?.Scope;
			// A removed method has no module. GetRid() logs an error if the method isn't in the module.
			if (scope is not null && method.Module == module) {
				uint rid = metadata.GetRid(method);
				if (rid != 0)
					writer.UsingNamespace("@" + new MDToken(MD.Table.Method, rid).Raw.ToString(CultureInfo.InvariantCulture));
				return;
			}

			var namespaces = scope is null ? null : GetNamespaces(scope, out _);
			if (namespaces is null || namespaces.Count == 0) {
				Warning("The imports of method {0} ({1:X8}) aren't written: they're the imports of method {2} ({3:X8}) whose debug info was removed",
					info.Method, info.Method.MDToken.Raw, method, method.MDToken.Raw);
				return;
			}
			int count = namespaces.Count;
			for (int i = 0; i < count; i++) {
				// Debuggers only follow one "@<token>" string
				if (!TryGetMethodRid(namespaces[i], out _))
					WriteNamespace(ref info, namespaces[i], PdbUtils.GetOriginalModule(method) == module ? error : warning);
			}
		}

		static readonly object boxedZeroInt32 = 0;
		// The size of the longest string constant (UTF-8 with the terminating NUL) the native writer can store (Roslyn's limit)
		const int MaxStringConstantSize = 2032;
		// The size of the longest name (UTF-8) of a local or a constant (or a namespace of a scope) that the native writer
		// can store. A longer name can make it throw (an OutOfMemoryException from 2047 chars). Roslyn's limit
		// (MetadataWriter.PdbLengthLimit).
		internal const int MaxNameSize = 2046;

		// A name is a zero terminated string in the PDB: it would end at the NUL char
		static bool HasNulChar(string? name) => name is not null && name.IndexOf('\0') >= 0;

		// The native writer or .NET's COM marshaler throws if it's another type
		static bool IsSupportedConstant(object value) =>
			Type.GetTypeCode(value.GetType()) is >= TypeCode.Boolean and <= TypeCode.String || value is IntPtr or UIntPtr;

		// .NET's COM marshaler passes an IntPtr as a 32-bit integer (VT_INT, VT_UINT) and ignores the upper bits
		static bool FitsInInt32(object value) => value switch {
			IntPtr i => i.ToInt64() is >= int.MinValue and <= int.MaxValue,
			UIntPtr u => u.ToUInt64() <= uint.MaxValue,
			_ => true,
		};

		internal static bool IsTooLongForWindowsPdb(string? name, out int size) {
			size = 0;
			// UTF-8 uses at most 3 bytes per char
			if (name is null || name.Length <= MaxNameSize / 3)
				return false;
			size = Encoding.UTF8.GetByteCount(name);
			return size > MaxNameSize;
		}

		// The native writer stores a string constant as UTF-8, and an unpaired surrogate is written as invalid UTF-8:
		// the managed reader reads U+FFFD for each of its bytes, the native reader the surrogate, and a high surrogate
		// at the end is lost. Like Roslyn (Microsoft.DiaSymReader's SymUnmanagedWriterImpl), each unpaired surrogate
		// is replaced with U+FFFD (what the UTF-8 encoder does).
		static string ReplaceUnpairedSurrogates(string text) {
			for (int i = 0; i < text.Length; i++) {
				char c = text[i];
				if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
					i++;
				else if (char.IsSurrogate(c)) {
					var bytes = Encoding.UTF8.GetBytes(text);
					return Encoding.UTF8.GetString(bytes, 0, bytes.Length);
				}
			}
			return text;
		}

		void AddLocals(MethodDef method, IList<PdbLocal> locals, uint startOffset, uint endOffset, VisualBasicHoistedLocals? hoistedLocals) {
			uint token = 0;
			int count = locals.Count;
			for (int i = 0; i < count; i++) {
				var local = locals[i];
				// It isn't an IL local, and it's written with the other hoisted locals
				if (local is not null && hoistedLocals is not null && hoistedLocals.HasLocal(local.Name))
					continue;
				if (token == 0) {
					token = metadata.GetLocalVarSigToken(method);
					if (token == 0) {
						// The user doesn't want the method bodies, so there are no locals either
						if (metadata.NoMethodBodies)
							return;
						Error("Method {0} ({1:X8}) has no local signature token", method, method.MDToken.Raw);
						return;
					}
				}
				if (local is null) {
					Error("PDB local is null. Method {0} ({1:X8})", method, method.MDToken.Raw);
					continue;
				}
				if (!PdbUtils.IsValidLocal(local, method.Body, out var errorMessage)) {
					Error(errorMessage + ". Method {1} ({2:X8})", local.Name, method, method.MDToken.Raw);
					continue;
				}
				uint attrs = GetPdbLocalFlags(local.Attributes);
				// A local without a name and without attributes isn't written
				if (attrs == 0 && local.Name.Length == 0)
					continue;
				if (!IsValidLocalName(method, local.Name, error))
					continue;
				writer.DefineLocalVariable(local.Name, attrs,
								token, 1, (uint)local.Index, 0, 0, startOffset, endOffset);
				if (local.HasCustomDebugInfos)
					AddCustomDebugInfosOfLocal(local.Name, local.Local, local.CustomDebugInfos, null, null);
			}
		}

		static bool IsValidLocalName(MethodDef method, string name, Action<string, object?[]> report) {
			if (HasNulChar(name)) {
				report("Local name contains a NUL char: {0}. Method {1} ({2:X8})", [name.Replace("\0", "\\0"), method, method.MDToken.Raw]);
				return false;
			}
			if (IsTooLongForWindowsPdb(name, out int size)) {
				report("Local name is too long for a Windows PDB: {0} bytes in UTF-8, the maximum is {1}. Method {2} ({3:X8})",
					[size, MaxNameSize, method, method.MDToken.Raw]);
				return false;
			}
			return true;
		}

		static uint GetPdbLocalFlags(PdbLocalAttributes attributes) {
			if ((attributes & PdbLocalAttributes.DebuggerHidden) != 0)
				return (uint)CorSymVarFlag.VAR_IS_COMP_GEN;
			return 0;
		}

		MDToken GetUserEntryPointToken() {
			var ep = pdbState.UserEntryPoint;
			if (ep is null)
				return default;
			uint rid = metadata.GetRid(ep);
			if (rid == 0) {
				Error("PDB user entry point method {0} ({1:X8}) is not defined in this module ({2})", ep, ep.MDToken.Raw, module);
				return default;
			}
			if (ep.Body is null) {
				Warning("PDB user entry point method {0} ({1:X8}) isn't written: it has no method body", ep, ep.MDToken.Raw);
				return default;
			}
			return new MDToken(MD.Table.Method, rid);
		}

		public bool GetDebugInfo(ChecksumAlgorithm pdbChecksumAlgorithm, ref uint pdbAge, out Guid guid, out uint stamp, out IMAGE_DEBUG_DIRECTORY idd, out byte[]? codeViewData) =>
			writer.GetDebugInfo(pdbChecksumAlgorithm, ref pdbAge, out guid, out stamp, out idd, out codeViewData);

		public void Close() => writer.Close();

		/// <summary>
		/// Closes the PDB and returns its checksum for a PDB checksum debug directory entry, or <c>null</c> if
		/// it can't be calculated
		/// </summary>
		public byte[]? CloseAndGetPdbChecksum(ChecksumAlgorithm pdbChecksumAlgorithm) {
			Close();
			return writer.GetPdbChecksum(pdbChecksumAlgorithm);
		}
		ILogger GetLogger() => Logger ?? DummyLogger.ThrowModuleWriterExceptionOnErrorInstance;
		void Warning(string message, params object?[] args) => GetLogger().Log(this, LoggerEvent.Warning, message, args);
		void Error(string message, params object?[] args) => GetLogger().Log(this, LoggerEvent.Error, message, args);

		/// <inheritdoc/>
		public void Dispose() {
			var writer = this.writer;
			if (writer is null)
				return;
			this.writer = null!;
			// The writer (a COM object and perhaps the PDB file) is released even if the PDB can't be closed
			try {
				writer.Close();
			}
			finally {
				writer.Dispose();
			}
		}
	}
}
