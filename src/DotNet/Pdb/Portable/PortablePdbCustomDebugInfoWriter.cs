// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;

namespace dnlib.DotNet.Pdb.Portable {
	interface IPortablePdbCustomDebugInfoWriterHelper : IWriterError {
	}

	readonly struct PortablePdbCustomDebugInfoWriter {
		readonly IPortablePdbCustomDebugInfoWriterHelper helper;
		readonly SerializerMethodContext methodContext;
		readonly Metadata systemMetadata;
		readonly MemoryStream outStream;
		readonly DataWriter writer;

		public static byte[]? Write(IPortablePdbCustomDebugInfoWriterHelper helper, SerializerMethodContext methodContext, Metadata systemMetadata, PdbCustomDebugInfo cdi, DataWriterContext context) {
			var writer = new PortablePdbCustomDebugInfoWriter(helper, methodContext, systemMetadata, context);
			return writer.Write(cdi);
		}

		PortablePdbCustomDebugInfoWriter(IPortablePdbCustomDebugInfoWriterHelper helper, SerializerMethodContext methodContext, Metadata systemMetadata, DataWriterContext context) {
			this.helper = helper;
			this.methodContext = methodContext;
			this.systemMetadata = systemMetadata;
			outStream = context.OutStream;
			writer = context.Writer;
			outStream.SetLength(0);
			outStream.Position = 0;
		}

		byte[]? Write(PdbCustomDebugInfo cdi) {
			switch (cdi.Kind) {
			case PdbCustomDebugInfoKind.UsingGroups:
			case PdbCustomDebugInfoKind.ForwardMethodInfo:
			case PdbCustomDebugInfoKind.ForwardModuleInfo:
			case PdbCustomDebugInfoKind.StateMachineTypeName:
			case PdbCustomDebugInfoKind.DynamicLocals:
			case PdbCustomDebugInfoKind.TupleElementNames:
			case PdbCustomDebugInfoKind.IteratorMethod:
			case PdbCustomDebugInfoKind.SourceServer:
			default:
				helper.Error("Unreachable code, caller should filter these out");
				return null;

			case PdbCustomDebugInfoKind.StateMachineHoistedLocalScopes:
				WriteStateMachineHoistedLocalScopes((PdbStateMachineHoistedLocalScopesCustomDebugInfo)cdi);
				break;

			case PdbCustomDebugInfoKind.EditAndContinueLocalSlotMap:
				WriteEditAndContinueLocalSlotMap((PdbEditAndContinueLocalSlotMapCustomDebugInfo)cdi);
				break;

			case PdbCustomDebugInfoKind.EditAndContinueLambdaMap:
				WriteEditAndContinueLambdaMap((PdbEditAndContinueLambdaMapCustomDebugInfo)cdi);
				break;

			case PdbCustomDebugInfoKind.Unknown:
				WriteUnknown((PdbUnknownCustomDebugInfo)cdi);
				break;

			case PdbCustomDebugInfoKind.TupleElementNames_PortablePdb:
				WriteTupleElementNames((PortablePdbTupleElementNamesCustomDebugInfo)cdi);
				break;

			case PdbCustomDebugInfoKind.DefaultNamespace:
				WriteDefaultNamespace((PdbDefaultNamespaceCustomDebugInfo)cdi);
				break;

			case PdbCustomDebugInfoKind.DynamicLocalVariables:
				WriteDynamicLocalVariables((PdbDynamicLocalVariablesCustomDebugInfo)cdi);
				break;

			case PdbCustomDebugInfoKind.EmbeddedSource:
				WriteEmbeddedSource((PdbEmbeddedSourceCustomDebugInfo)cdi);
				break;

			case PdbCustomDebugInfoKind.SourceLink:
				WriteSourceLink((PdbSourceLinkCustomDebugInfo)cdi);
				break;

			case PdbCustomDebugInfoKind.AsyncMethod:
				WriteAsyncMethodSteppingInformation((PdbAsyncMethodCustomDebugInfo)cdi);
				break;

			case PdbCustomDebugInfoKind.CompilationMetadataReferences:
				WriteCompilationMetadataReferences((PdbCompilationMetadataReferencesCustomDebugInfo)cdi);
				break;

			case PdbCustomDebugInfoKind.CompilationOptions:
				WriteCompilationOptions((PdbCompilationOptionsCustomDebugInfo)cdi);
				break;

			case PdbCustomDebugInfoKind.TypeDefinitionDocuments:
				WriteTypeDefinitionDocuments((PdbTypeDefinitionDocumentsDebugInfo)cdi);
				break;

			case PdbCustomDebugInfoKind.EditAndContinueStateMachineStateMap:
				if (!WriteEditAndContinueStateMachineStateMap(writer, (PdbEditAndContinueStateMachineStateMapDebugInfo)cdi))
					helper.Error("Edit and continue state machine state map has a state or syntax offset that can't be encoded");
				break;

			case PdbCustomDebugInfoKind.PrimaryConstructorInformationBlob:
				WritePrimaryConstructorInformationBlob((PrimaryConstructorInformationBlobDebugInfo)cdi);
				break;
			}
			return outStream.ToArray();
		}

		void WriteUTF8Z(string s) {
			if (s.IndexOf('\0') >= 0)
				helper.Error("String must not contain any NUL bytes");
			var bytes = WriterUtils.GetUTF8BytesKeepUnpairedSurrogates(s);
			writer.WriteBytes(bytes);
			writer.WriteByte(0);
		}

		void WriteStateMachineHoistedLocalScopes(PdbStateMachineHoistedLocalScopesCustomDebugInfo cdi) {
			if (!methodContext.HasBody) {
				helper.Error2("Method has no body, can't write custom debug info: {0}.", cdi.Kind);
				return;
			}
			var cdiScopes = cdi.Scopes;
			int count = cdiScopes.Count;
			for (int i = 0; i < count; i++) {
				var scope = cdiScopes[i];
				uint startOffset, endOffset;
				if (scope.IsSynthesizedLocal) {
					startOffset = 0;
					endOffset = 0;
				}
				else {
					var startInstr = scope.Start;
					if (startInstr is null) {
						helper.Error("Instruction is null");
						return;
					}
					startOffset = methodContext.GetOffset(startInstr);
					endOffset = methodContext.GetOffset(scope.End);
				}
				if (startOffset > endOffset) {
					helper.Error("End instruction is before start instruction");
					return;
				}
				writer.WriteUInt32(startOffset);
				writer.WriteUInt32(endOffset - startOffset);
			}
		}

		void WriteEditAndContinueLocalSlotMap(PdbEditAndContinueLocalSlotMapCustomDebugInfo cdi) {
			var d = cdi.Data;
			if (d is null) {
				helper.Error("Data blob is null");
				return;
			}
			writer.WriteBytes(d);
		}

		void WriteEditAndContinueLambdaMap(PdbEditAndContinueLambdaMapCustomDebugInfo cdi) {
			var d = cdi.Data;
			if (d is null) {
				helper.Error("Data blob is null");
				return;
			}
			writer.WriteBytes(d);
		}

		void WriteUnknown(PdbUnknownCustomDebugInfo cdi) {
			var d = cdi.Data;
			if (d is null) {
				helper.Error("Data blob is null");
				return;
			}
			writer.WriteBytes(d);
		}

		void WriteTupleElementNames(PortablePdbTupleElementNamesCustomDebugInfo cdi) {
			var cdiNames = cdi.Names;
			int count = cdiNames.Count;
			for (int i = 0; i < count; i++) {
				// Like Roslyn, an unnamed element (null) is an empty string
				WriteUTF8Z(cdiNames[i] ?? string.Empty);
			}
		}

		void WriteDefaultNamespace(PdbDefaultNamespaceCustomDebugInfo cdi) {
			var ns = cdi.Namespace;
			if (ns is null) {
				helper.Error("Default namespace is null");
				return;
			}
			var bytes = WriterUtils.GetUTF8BytesKeepUnpairedSurrogates(ns);
			writer.WriteBytes(bytes);
		}

		void WriteDynamicLocalVariables(PdbDynamicLocalVariablesCustomDebugInfo cdi) {
			var flags = cdi.Flags;
			if (flags is null) {
				helper.Error("Dynamic flags is null");
				return;
			}
			// Like Roslyn, don't write trailing zero bytes. The reader's missing flags are false.
			int length = flags.Length;
			while (length > 0 && !flags[length - 1])
				length--;
			for (int i = 0; i < length; i += 8)
				writer.WriteByte(ToByte(flags, i, length));
			// Roslyn never writes all false flags (it doesn't write the custom debug info then). Its reader
			// can't use an empty blob (the local's type becomes an unsupported type) so write one byte.
			if (length == 0)
				writer.WriteByte(0);
		}

		static byte ToByte(bool[] flags, int index, int length) {
			int res = 0;
			int bit = 1;
			int end = Math.Min(length, index + 8);
			for (int i = index; i < end; i++, bit <<= 1) {
				if (flags[i])
					res |= bit;
			}
			return (byte)res;
		}

		void WriteEmbeddedSource(PdbEmbeddedSourceCustomDebugInfo cdi) {
			var d = cdi.SourceCodeBlob;
			if (d is null) {
				helper.Error("Source code blob is null");
				return;
			}
			writer.WriteBytes(d);
		}

		void WriteSourceLink(PdbSourceLinkCustomDebugInfo cdi) {
			var d = cdi.FileBlob;
			if (d is null) {
				helper.Error("Source link blob is null");
				return;
			}
			writer.WriteBytes(d);
		}

		void WriteAsyncMethodSteppingInformation(PdbAsyncMethodCustomDebugInfo cdi) {
			if (!methodContext.HasBody) {
				helper.Error2("Method has no body, can't write custom debug info: {0}.", cdi.Kind);
				return;
			}

			uint catchHandlerOffset;
			if (cdi.CatchHandlerInstruction is null)
				catchHandlerOffset = 0;
			else
				catchHandlerOffset = methodContext.GetOffset(cdi.CatchHandlerInstruction) + 1;
			writer.WriteUInt32(catchHandlerOffset);

			var cdiStepInfos = cdi.StepInfos;
			int count = cdiStepInfos.Count;
			for (int i = 0; i < count; i++) {
				var info = cdiStepInfos[i];
				if (info.YieldInstruction is null) {
					helper.Error("YieldInstruction is null");
					return;
				}
				if (info.BreakpointMethod is null) {
					helper.Error("BreakpointMethod is null");
					return;
				}
				if (info.BreakpointInstruction is null) {
					helper.Error("BreakpointInstruction is null");
					return;
				}
				uint yieldOffset = methodContext.GetOffset(info.YieldInstruction);
				uint resumeOffset;
				if (methodContext.IsSameMethod(info.BreakpointMethod))
					resumeOffset = methodContext.GetOffset(info.BreakpointInstruction);
				else
					resumeOffset = GetExternalOffset(info.BreakpointMethod, info.BreakpointInstruction);
				uint resumeMethodRid = systemMetadata.GetRid(info.BreakpointMethod);
				writer.WriteUInt32(yieldOffset);
				writer.WriteUInt32(resumeOffset);
				writer.WriteCompressedUInt32(resumeMethodRid);
			}
		}

		uint GetExternalOffset(MethodDef method, Instruction instr) {
			var body = method.Body;
			if (body is null) {
				helper.Error("Method has no body");
				return uint.MaxValue;
			}
			if (systemMetadata.ExternalInstructionOffsets.TryGetOffset(method, body, instr, out uint offset))
				return offset;
			helper.Error("Couldn't find an instruction, maybe it was removed. It's still being referenced by some code or by the PDB");
			return uint.MaxValue;
		}

		void WriteCompilationMetadataReferences(PdbCompilationMetadataReferencesCustomDebugInfo cdi) {
			foreach (var mdRef in cdi.References) {
				if (mdRef is null) {
					helper.Error("Metadata reference is null");
					continue;
				}
				var name = mdRef.Name;
				if (name is null) {
					helper.Error("Metadata reference name is null");
					return;
				}
				WriteUTF8Z(name);

				var aliases = mdRef.Aliases;
				if (aliases is null) {
					helper.Error("Metadata reference aliases is null");
					return;
				}
				WriteUTF8Z(aliases);

				writer.WriteByte((byte)mdRef.Flags);
				writer.WriteUInt32(mdRef.Timestamp);
				writer.WriteUInt32(mdRef.SizeOfImage);
				writer.WriteBytes(mdRef.Mvid.ToByteArray());
			}
		}

		void WriteCompilationOptions(PdbCompilationOptionsCustomDebugInfo cdi) {
			foreach (var kv in cdi.Options) {
				if (kv.Key is null) {
					helper.Error("Compiler option `key` is null");
					return;
				}
				if (kv.Value is null) {
					helper.Error("Compiler option `value` is null");
					return;
				}
				WriteUTF8Z(kv.Key);
				WriteUTF8Z(kv.Value);
			}
		}

		void WriteTypeDefinitionDocuments(PdbTypeDefinitionDocumentsDebugInfo cdi) {
			foreach (var document in cdi.Documents) {
				if (document is null) {
					helper.Error("PDB document is null");
					continue;
				}
				writer.WriteCompressedUInt32(systemMetadata.GetRid(document));
			}
		}

		// Also used by the Windows PDB CDI writer, both formats use the same blob format
		// Returns false if a value can't be encoded. An empty map is written then.
		internal static bool WriteEditAndContinueStateMachineStateMap(DataWriter writer, PdbEditAndContinueStateMachineStateMapDebugInfo cdi) {
			var states = cdi.StateMachineStates;
			if (states.Count <= 0) {
				writer.WriteCompressedUInt32(0);
				return true;
			}

			// The offsets are written relative to the baseline as compressed uints and the states as compressed ints
			const int MaxCompressedUInt32 = 0x1FFFFFFF;
			int minOffset = int.MaxValue, maxOffset = int.MinValue;
			bool badState = false;
			foreach (var state in states) {
				minOffset = Math.Min(minOffset, state.SyntaxOffset);
				maxOffset = Math.Max(maxOffset, state.SyntaxOffset);
				int stateValue = (int)state.State;
				if (stateValue < -0x10000000 || stateValue > 0x0FFFFFFF)
					badState = true;
			}
			long syntaxOffsetBaseline = Math.Min(minOffset, 0);
			if (badState || states.Count > MaxCompressedUInt32 || -syntaxOffsetBaseline > MaxCompressedUInt32 || maxOffset - syntaxOffsetBaseline > MaxCompressedUInt32) {
				writer.WriteCompressedUInt32(0);
				return false;
			}

			writer.WriteCompressedUInt32((uint)states.Count);
			writer.WriteCompressedUInt32((uint)-syntaxOffsetBaseline);
			// Like Roslyn, sort by syntax offset. Roslyn's reader fails if they're not sorted. The sort is stable
			// since states with the same syntax offset are in await order.
			foreach (var state in states.OrderBy(a => a.SyntaxOffset)) {
				writer.WriteCompressedInt32((int)state.State);
				writer.WriteCompressedUInt32((uint)(state.SyntaxOffset - syntaxOffsetBaseline));
			}
			return true;
		}

		void WritePrimaryConstructorInformationBlob(PrimaryConstructorInformationBlobDebugInfo cdi) {
			var d = cdi.Blob;
			if (d is null) {
				helper.Error("Primary constructor information blob is null");
				return;
			}
			writer.WriteBytes(d);
		}
	}
}
