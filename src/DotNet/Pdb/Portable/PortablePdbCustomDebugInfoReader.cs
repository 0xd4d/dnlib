// dnlib: See LICENSE.txt for more info

// See Roslyn files: MethodDebugInfo.Portable.cs, MetadataWriter.PortablePdb.cs

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.IO;

namespace dnlib.DotNet.Pdb.Portable {
	struct PortablePdbCustomDebugInfoReader {
		public static PdbCustomDebugInfo? Read(ModuleDef module, CilBody? bodyOpt, GenericParamContext gpContext, Guid kind, ref DataReader reader, bool canReadOtherBodies, out bool needsOtherBody) {
			needsOtherBody = false;
			try {
				var cdiReader = new PortablePdbCustomDebugInfoReader(module, bodyOpt, gpContext, ref reader, canReadOtherBodies);
				var cdi = cdiReader.Read(kind);
				needsOtherBody = cdiReader.needsOtherBody;
				Debug2.AssertInput(needsOtherBody || cdiReader.reader.Position == cdiReader.reader.Length);
				return cdi;
			}
			catch (Exception ex) when (ex is ArgumentException or OutOfMemoryException or IOException) {
			}
			return null;
		}

		readonly ModuleDef module;
		readonly CilBody? bodyOpt;
		// See PdbUtils.GetInstruction()
		int bodyOffsetsSorted;
		CilBody? otherBody;
		int otherBodyOffsetsSorted;
		// See SymbolMethod.TryGetCustomDebugInfos()
		readonly bool canReadOtherBodies;
		bool needsOtherBody;
		readonly GenericParamContext gpContext;
		DataReader reader;

		PortablePdbCustomDebugInfoReader(ModuleDef module, CilBody? bodyOpt, GenericParamContext gpContext, ref DataReader reader, bool canReadOtherBodies) {
			this.canReadOtherBodies = canReadOtherBodies;
			this.module = module;
			this.bodyOpt = bodyOpt;
			this.gpContext = gpContext;
			this.reader = reader;
		}

		PdbCustomDebugInfo? Read(Guid kind) {
			if (kind == CustomDebugInfoGuids.AsyncMethodSteppingInformationBlob)
				return ReadAsyncMethodSteppingInformationBlob();
			if (kind == CustomDebugInfoGuids.DefaultNamespace)
				return ReadDefaultNamespace();
			if (kind == CustomDebugInfoGuids.DynamicLocalVariables)
				return ReadDynamicLocalVariables();
			if (kind == CustomDebugInfoGuids.EmbeddedSource)
				return ReadEmbeddedSource();
			if (kind == CustomDebugInfoGuids.EncLambdaAndClosureMap)
				return ReadEncLambdaAndClosureMap(reader.Length);
			if (kind == CustomDebugInfoGuids.EncLocalSlotMap)
				return ReadEncLocalSlotMap(reader.Length);
			if (kind == CustomDebugInfoGuids.SourceLink)
				return ReadSourceLink();
			if (kind == CustomDebugInfoGuids.StateMachineHoistedLocalScopes)
				return ReadStateMachineHoistedLocalScopes();
			if (kind == CustomDebugInfoGuids.TupleElementNames)
				return ReadTupleElementNames();
			if (kind == CustomDebugInfoGuids.CompilationMetadataReferences)
				return ReadCompilationMetadataReferences();
			if (kind == CustomDebugInfoGuids.CompilationOptions)
				return ReadCompilationOptions();
			if (kind == CustomDebugInfoGuids.TypeDefinitionDocuments)
				return ReadTypeDefinitionDocuments();
			if (kind == CustomDebugInfoGuids.EncStateMachineStateMap)
				return ReadEncStateMachineStateMap(ref reader);
			if (kind == CustomDebugInfoGuids.PrimaryConstructorInformationBlob)
				return ReadPrimaryConstructorInformationBlob();
			Debug2.FailInput($"Unknown custom debug info guid: {kind}");
			return new PdbUnknownCustomDebugInfo(kind, reader.ReadRemainingBytes());
		}

		PdbAsyncMethodSteppingInformationCustomDebugInfo? ReadAsyncMethodSteppingInformationBlob() {
			if (bodyOpt is null)
				return null;
			uint catchHandlerOffset = unchecked(reader.ReadUInt32() - 1);
			Instruction? catchHandler;
			if (catchHandlerOffset == uint.MaxValue)
				catchHandler = null;
			else {
				catchHandler = GetInstruction(catchHandlerOffset);
				Debug2.AssertInput(catchHandler is not null);
				if (catchHandler is null)
					return null;
			}
			var asyncInfo = new PdbAsyncMethodSteppingInformationCustomDebugInfo();
			asyncInfo.CatchHandler = catchHandler;
			while (reader.Position < reader.Length) {
				var yieldInstr = GetInstruction(reader.ReadUInt32());
				Debug2.AssertInput(yieldInstr is not null);
				if (yieldInstr is null)
					return null;
				uint resumeOffset = reader.ReadUInt32();
				var moveNextRid = reader.ReadCompressedUInt32();
				if (moveNextRid > MDToken.RID_MAX)
					return null;
				var moveNextToken = new MDToken(Table.Method, moveNextRid);
				MethodDef? moveNextMethod;
				Instruction? resumeInstr;
				if (gpContext.Method is not null && moveNextToken == PdbUtils.GetOriginalToken(gpContext.Method)) {
					moveNextMethod = gpContext.Method;
					resumeInstr = GetInstruction(resumeOffset);
				}
				else {
					moveNextMethod = module.ResolveToken(moveNextToken, gpContext) as MethodDef;
					Debug2.AssertInput(moveNextMethod is not null);
					if (moveNextMethod is null)
						return null;
					if (!canReadOtherBodies) {
						needsOtherBody = true;
						return null;
					}
					resumeInstr = GetInstruction(moveNextMethod, resumeOffset);
				}
				Debug2.AssertInput(resumeInstr is not null);
				if (resumeInstr is null)
					return null;
				asyncInfo.AsyncStepInfos.Add(new PdbAsyncStepInfo(yieldInstr, moveNextMethod, resumeInstr));
			}
			return asyncInfo;
		}

		PdbDefaultNamespaceCustomDebugInfo ReadDefaultNamespace() {
			var defaultNs = reader.ReadUtf8StringKeepUnpairedSurrogates((int)reader.BytesLeft);
			return new PdbDefaultNamespaceCustomDebugInfo(defaultNs);
		}

		PdbDynamicLocalVariablesCustomDebugInfo? ReadDynamicLocalVariables() {
			// Each byte is 8 flags, and the array size must fit in an int
			if (reader.Length > int.MaxValue / 8)
				return null;
			var flags = new bool[(int)reader.Length * 8];
			int w = 0;
			while (reader.Position < reader.Length) {
				int b = reader.ReadByte();
				for (int i = 1; i < 0x100; i <<= 1)
					flags[w++] = (b & i) != 0;
			}
			return new PdbDynamicLocalVariablesCustomDebugInfo(flags);
		}

		PdbEmbeddedSourceCustomDebugInfo ReadEmbeddedSource() => new(reader.ReadRemainingBytes());

		PdbEditAndContinueLambdaMapCustomDebugInfo ReadEncLambdaAndClosureMap(long recPosEnd) {
			var data = reader.ReadBytes((int)(recPosEnd - reader.Position));
			return new PdbEditAndContinueLambdaMapCustomDebugInfo(data);
		}

		PdbEditAndContinueLocalSlotMapCustomDebugInfo ReadEncLocalSlotMap(long recPosEnd) {
			var data = reader.ReadBytes((int)(recPosEnd - reader.Position));
			return new PdbEditAndContinueLocalSlotMapCustomDebugInfo(data);
		}

		PdbSourceLinkCustomDebugInfo ReadSourceLink() => new(reader.ReadRemainingBytes());

		PdbStateMachineHoistedLocalScopesCustomDebugInfo? ReadStateMachineHoistedLocalScopes() {
			if (bodyOpt is null)
				return null;
			int count = (int)(reader.Length / 8);
			var smScope = new PdbStateMachineHoistedLocalScopesCustomDebugInfo(count);
			for (int i = 0; i < count; i++) {
				uint startOffset = reader.ReadUInt32();
				uint length = reader.ReadUInt32();
				if (startOffset == 0 && length == 0)
					smScope.Scopes.Add(new StateMachineHoistedLocalScope());
				else if ((ulong)startOffset + length > int.MaxValue) {
					// The start and the end of a scope are in [0, 0x80000000)
					return null;
				}
				else {
					var start = GetInstruction(startOffset);
					var end = PdbUtils.GetEndInstruction(bodyOpt.Instructions, startOffset + length, ref bodyOffsetsSorted);
					Debug2.AssertInput(start is not null);
					if (start is null)
						return null;
					smScope.Scopes.Add(new StateMachineHoistedLocalScope(start, end));
				}
			}
			return smScope;
		}

		PortablePdbTupleElementNamesCustomDebugInfo? ReadTupleElementNames() {
			var tupleListRec = new PortablePdbTupleElementNamesCustomDebugInfo();
			while (reader.Position < reader.Length) {
				var name = ReadUTF8Z(reader.Length);
				Debug2.AssertInput(name is not null);
				// The reader doesn't move if the name has no terminator
				if (name is null)
					return null;
				tupleListRec.Names.Add(name);
			}
			return tupleListRec;
		}

		string? ReadUTF8Z(long recPosEnd) {
			if (reader.Position > recPosEnd)
				return null;
			return reader.TryReadZeroTerminatedUtf8StringKeepUnpairedSurrogates();
		}

		PdbCompilationMetadataReferencesCustomDebugInfo ReadCompilationMetadataReferences() {
			var cdi = new PdbCompilationMetadataReferencesCustomDebugInfo();

			while (reader.BytesLeft > 0) {
				var name = reader.TryReadZeroTerminatedUtf8StringKeepUnpairedSurrogates();
				Debug2.AssertInput(name is not null);
				if (name is null)
					break;
				var aliases = reader.TryReadZeroTerminatedUtf8StringKeepUnpairedSurrogates();
				Debug2.AssertInput(aliases is not null);
				if (aliases is null)
					break;

				const uint RequiredBytes = 1 + 4 + 4 + 16;
				Debug2.AssertInput(reader.BytesLeft >= RequiredBytes);
				if (reader.BytesLeft < RequiredBytes)
					break;

				var flags = (PdbCompilationMetadataReferenceFlags)reader.ReadByte();
				uint timestamp = reader.ReadUInt32();
				uint sizeOfImage = reader.ReadUInt32();
				var mvid = reader.ReadGuid();

				var mdRef = new PdbCompilationMetadataReference(name, aliases, flags, timestamp, sizeOfImage, mvid);
				cdi.References.Add(mdRef);
			}

			return cdi;
		}

		PdbCompilationOptionsCustomDebugInfo ReadCompilationOptions() {
			var cdi = new PdbCompilationOptionsCustomDebugInfo();

			while (reader.BytesLeft > 0) {
				var key = reader.TryReadZeroTerminatedUtf8StringKeepUnpairedSurrogates();
				Debug2.AssertInput(key is not null);
				if (key is null)
					break;
				var value = reader.TryReadZeroTerminatedUtf8StringKeepUnpairedSurrogates();
				Debug2.AssertInput(value is not null);
				if (value is null)
					break;
				cdi.Options.Add(new KeyValuePair<string, string>(key, value));
			}

			return cdi;
		}

		PdbTypeDefinitionDocumentsDebugInfoMD ReadTypeDefinitionDocuments() {
			var docList = new List<MDToken>();
			while (reader.BytesLeft > 0) {
				uint rid = reader.ReadCompressedUInt32();
				// MDToken only keeps the low 24 bits, it would be another document
				if (rid <= MDToken.RID_MAX)
					docList.Add(new MDToken(Table.Document, rid));
			}

			return new PdbTypeDefinitionDocumentsDebugInfoMD(module, docList);
		}

		// Also used by the Windows PDB CDI reader, both formats use the same blob format
		internal static PdbEditAndContinueStateMachineStateMapDebugInfo ReadEncStateMachineStateMap(ref DataReader reader) {
			var cdi = new PdbEditAndContinueStateMachineStateMapDebugInfo();

			var count = reader.ReadCompressedUInt32();
			if (count > 0) {
				long syntaxOffsetBaseline = -reader.ReadCompressedUInt32();

				while (count > 0) {
					int stateNumber = reader.ReadCompressedInt32();
					int syntaxOffset = (int)(syntaxOffsetBaseline + reader.ReadCompressedUInt32());

					cdi.StateMachineStates.Add(new StateMachineStateInfo(syntaxOffset, (StateMachineState)stateNumber));

					count--;
				}
			}

			return cdi;
		}

		PrimaryConstructorInformationBlobDebugInfo ReadPrimaryConstructorInformationBlob() =>
			new(reader.ReadRemainingBytes());

		Instruction? GetInstruction(uint offset) {
			return PdbUtils.GetInstruction(bodyOpt!.Instructions, offset, ref bodyOffsetsSorted);
		}

		Instruction? GetInstruction(MethodDef method, uint offset) {
			if (method is null)
				return null;
			var body = method.Body;
			if (body is null)
				return null;
			if (body != otherBody) {
				otherBody = body;
				otherBodyOffsetsSorted = 0;
			}
			return PdbUtils.GetInstruction(body.Instructions, offset, ref otherBodyOffsetsSorted);
		}
	}
}
