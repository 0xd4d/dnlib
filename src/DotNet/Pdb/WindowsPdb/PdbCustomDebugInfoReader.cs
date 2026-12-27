// dnlib: See LICENSE.txt for more info

// C# & Visual Basic compiler's Custom Debug Info is "documented" in source code only, see Roslyn classes:
//	CustomDebugInfoReader, CustomDebugInfoWriter, CustomDebugInfoEncoder

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using dnlib.DotNet.Emit;
using dnlib.IO;

namespace dnlib.DotNet.Pdb.WindowsPdb {
	/// <summary>
	/// Reads custom debug infos produced by the C# and Visual Basic compilers. They're stored in PDB files
	/// as PDB method custom attributes with the name "MD2".
	/// </summary>
	struct PdbCustomDebugInfoReader {
		/// <summary>
		/// Reads custom debug info
		/// </summary>
		/// <param name="method">Method</param>
		/// <param name="body">The method's body. Needs to be provided by the caller since we're called from
		/// PDB-init code when the Body property hasn't been initialized yet. <c>null</c> if it has no CIL body.</param>
		/// <param name="result">Place all custom debug info in this list</param>
		/// <param name="data">Custom debug info from the PDB file</param>
		/// <param name="pdbReader">Maps the method tokens or <c>null</c> if it's the COM reader, which has no method that returns the
		/// token map</param>
		public static void Read(MethodDef method, CilBody? body, IList<PdbCustomDebugInfo> result, byte[] data, Managed.PdbReader? pdbReader = null) {
			try {
				var reader = ByteArrayDataReaderFactory.CreateReader(data);
				var cdiReader = new PdbCustomDebugInfoReader(method, body, ref reader, pdbReader);
				cdiReader.Read(result);
			}
			catch (Exception ex) when (ex is ArgumentException or OutOfMemoryException or IOException) {
			}
		}

		readonly Managed.PdbReader? pdbReader;
		readonly ModuleDef module;
		// null if the method wasn't read from a file
		readonly MethodDefMD? methodOpt;
		readonly TypeDef? typeOpt;
		readonly CilBody? bodyOpt;
		// See PdbUtils.GetInstruction()
		int bodyOffsetsSorted;
		readonly GenericParamContext gpContext;
		DataReader reader;

		PdbCustomDebugInfoReader(MethodDef method, CilBody? body, ref DataReader reader, Managed.PdbReader? pdbReader) {
			this.pdbReader = pdbReader;
			module = PdbUtils.GetOriginalModule(method);
			methodOpt = method as MethodDefMD;
			typeOpt = method.DeclaringType;
			bodyOpt = body;
			gpContext = GenericParamContext.Create(method);
			this.reader = reader;
		}

		uint ReadMethodToken() {
			uint token = reader.ReadUInt32();
			return pdbReader?.MapToken(token) ?? token;
		}

		void Read(IList<PdbCustomDebugInfo> result) {
			if (reader.Length < 4)
				return;
			int version = reader.ReadByte();
			Debug2.AssertInput(version == CustomDebugInfoConstants.Version);
			if (version != CustomDebugInfoConstants.Version)
				return;
			_ = reader.ReadByte(); // count
			reader.Position += 2;

			while (reader.CanRead(8U)) {
				int recVersion = reader.ReadByte();
				Debug2.AssertInput(recVersion == CustomDebugInfoConstants.RecordVersion);
				var recKind = (PdbCustomDebugInfoKind)reader.ReadByte();
				reader.Position++;
				int alignmentSize = reader.ReadByte();
				int recSize = reader.ReadInt32();
				if (recSize < 8 || (ulong)reader.Position - 8 + (uint)recSize > reader.Length)
					return;
				if (recKind <= PdbCustomDebugInfoKind.DynamicLocals)
					alignmentSize = 0;
				if (alignmentSize > 3)
					return;
				var nextRecPos = reader.Position - 8 + (uint)recSize;

				if (recVersion == CustomDebugInfoConstants.RecordVersion) {
					ulong recPosEnd = (ulong)reader.Position - 8 + (uint)recSize - (uint)alignmentSize;
					// The padding can't be bigger than the record's data
					if (recPosEnd < reader.Position)
						return;
					var cdi = ReadRecord(recKind, recPosEnd);
					Debug2.AssertInput(cdi is not null);
					Debug2.AssertInput(reader.Position <= recPosEnd);
					if (reader.Position > recPosEnd)
						return;
					if (cdi is not null) {
						Debug2.AssertInput(cdi.Kind == recKind);
						result.Add(cdi);
					}
				}

				reader.Position = nextRecPos;
			}
		}

		PdbCustomDebugInfo? ReadRecord(PdbCustomDebugInfoKind recKind, ulong recPosEnd) {
			IMethodDefOrRef? method;
			byte[] data;
			Local? local;
			int count;
			int localIndex;
			switch (recKind) {
			case PdbCustomDebugInfoKind.UsingGroups:
				count = reader.ReadUInt16();
				if (count < 0)
					return null;
				var usingCountRec = new PdbUsingGroupsCustomDebugInfo(count);
				for (int i = 0; i < count; i++)
					usingCountRec.UsingCounts.Add(reader.ReadUInt16());
				return usingCountRec;

			case PdbCustomDebugInfoKind.ForwardMethodInfo:
				method = module.ResolveToken(ReadMethodToken(), gpContext) as IMethodDefOrRef;
				if (method is null)
					return null;
				return new PdbForwardMethodInfoCustomDebugInfo(method);

			case PdbCustomDebugInfoKind.ForwardModuleInfo:
				method = module.ResolveToken(ReadMethodToken(), gpContext) as IMethodDefOrRef;
				if (method is null)
					return null;
				return new PdbForwardModuleInfoCustomDebugInfo(method);

			case PdbCustomDebugInfoKind.StateMachineHoistedLocalScopes:
				if (bodyOpt is null)
					return null;
				count = reader.ReadInt32();
				if (count < 0)
					return null;
				var smScope = new PdbStateMachineHoistedLocalScopesCustomDebugInfo();
				for (int i = 0; i < count; i++) {
					uint startOffset = reader.ReadUInt32();
					uint endOffset = reader.ReadUInt32();
					// Old compilers write an empty scope, the end is then before the start since it's inclusive
					bool isEmpty = startOffset == (ulong)endOffset + 1;
					if (startOffset > endOffset && !isEmpty)
						return null;
					// Try to detect synthesized locals, whose start==end==0. The problem is that endOffset
					// read from the PDB is inclusive (add 1 to get 'end'), so a synthesized local and a
					// local at [0, 1) will be encoded the same {0, 0}.
					if (endOffset == 0 && !isEmpty)
						smScope.Scopes.Add(new StateMachineHoistedLocalScope());
					else {
						var start = GetInstruction(startOffset);
						var end = PdbUtils.GetEndInstruction(bodyOpt.Instructions, unchecked(endOffset + 1), ref bodyOffsetsSorted);
						// It can be at the end of the method
						if (isEmpty)
							end = start ??= bodyOpt.Instructions.Count == 0 ? null : bodyOpt.Instructions[bodyOpt.Instructions.Count - 1];
						if (start is null)
							return null;
						smScope.Scopes.Add(new StateMachineHoistedLocalScope(start, end));
					}
				}
				return smScope;

			case PdbCustomDebugInfoKind.StateMachineTypeName:
				// There's no zero char at the end if an older compiler wrote it, see Roslyn's CustomDebugInfoReader
				var name = ReadUnicodeZ(recPosEnd, needZeroChar: false);
				if (name is null)
					return null;
				var type = GetNestedType(name);
				if (type is null)
					return null;
				return new PdbStateMachineTypeNameCustomDebugInfo(type);

			case PdbCustomDebugInfoKind.DynamicLocals:
				if (bodyOpt is null)
					return null;
				count = reader.ReadInt32();
				const int dynLocalRecSize = 64 + 4 + 4 + 2 * 64;
				if (reader.Position + (ulong)unchecked((uint)count) * dynLocalRecSize > recPosEnd)
					return null;
				var dynLocListRec = new PdbDynamicLocalsCustomDebugInfo(count);
				for (int i = 0; i < count; i++) {
					reader.Position += 64;
					int flagsCount = reader.ReadInt32();
					if (unchecked((uint)flagsCount) > 64)
						return null;
					var dynLocRec = new PdbDynamicLocal(flagsCount);
					var afterPos = reader.Position;

					reader.Position -= 64 + 4;
					for (int j = 0; j < flagsCount; j++)
						dynLocRec.Flags.Add(reader.ReadByte());
					reader.Position = afterPos;

					localIndex = reader.ReadInt32();
					// 'const' locals have index -1 but they're encoded as 0 by Roslyn
					// and older compilers write -1 for some locals
					if (localIndex != 0 && localIndex != -1 && unchecked((uint)localIndex) >= (uint)bodyOpt.Variables.Count)
						return null;

					var nameEndPos = reader.Position + 2 * 64;
					name = ReadUnicodeZ(nameEndPos, needZeroChar: false);
					reader.Position = nameEndPos;

					local = unchecked((uint)localIndex) < (uint)bodyOpt.Variables.Count ? bodyOpt.Variables[localIndex] : null;
					// Roslyn writes 0 to localIndex if it's a 'const' local, try to undo that now
					if (localIndex == 0 && local is not null && local.Name != name)
						local = null;
					if (local is not null && local.Name == name)
						name = null;
					dynLocRec.Name = name;
					dynLocRec.Local = local;
					dynLocListRec.Locals.Add(dynLocRec);
				}
				return dynLocListRec;

			case PdbCustomDebugInfoKind.EditAndContinueLocalSlotMap:
				data = reader.ReadBytes((int)(recPosEnd - reader.Position));
				return new PdbEditAndContinueLocalSlotMapCustomDebugInfo(data);

			case PdbCustomDebugInfoKind.EditAndContinueLambdaMap:
				data = reader.ReadBytes((int)(recPosEnd - reader.Position));
				return new PdbEditAndContinueLambdaMapCustomDebugInfo(data);

			case PdbCustomDebugInfoKind.TupleElementNames:
				if (bodyOpt is null)
					return null;
				count = reader.ReadInt32();
				if (count < 0)
					return null;
				var tupleListRec = new PdbTupleElementNamesCustomDebugInfo();
				for (int i = 0; i < count; i++) {
					int nameCount = reader.ReadInt32();
					if (unchecked((uint)nameCount) >= 10000)
						return null;
					var tupleInfo = new PdbTupleElementNames();

					for (int j = 0; j < nameCount; j++) {
						var s = ReadUTF8Z(recPosEnd);
						if (s is null)
							return null;
						tupleInfo.TupleElementNames.Add(s);
					}

					localIndex = reader.ReadInt32();
					uint scopeStart = reader.ReadUInt32();
					uint scopeEnd = reader.ReadUInt32();
					name = ReadUTF8Z(recPosEnd);
					if (name is null)
						return null;
					Debug2.AssertInput(localIndex >= -1);
					// -1 = 'const' local. Only 'const' locals have a scope
					Debug2.AssertInput((localIndex == -1) ^ (scopeStart == 0 && scopeEnd == 0));

					if (localIndex == -1) {
						local = null;
						tupleInfo.ScopeStart = GetInstruction(scopeStart);
						tupleInfo.ScopeEnd = GetInstruction(scopeEnd);
						if (tupleInfo.ScopeStart is null)
							return null;
					}
					else {
						if (unchecked((uint)localIndex) >= (uint)bodyOpt.Variables.Count)
							return null;
						local = bodyOpt.Variables[localIndex];
					}

					if (local is not null && local.Name == name)
						name = null;
					tupleInfo.Local = local;
					tupleInfo.Name = name;

					tupleListRec.Names.Add(tupleInfo);
				}
				return tupleListRec;

			case PdbCustomDebugInfoKind.EditAndContinueStateMachineStateMap:
				return Portable.PortablePdbCustomDebugInfoReader.ReadEncStateMachineStateMap(ref reader);

			default:
				Debug2.FailInput($"Unknown custom debug info kind: 0x{(int)recKind:X}");
				data = reader.ReadBytes((int)(recPosEnd - reader.Position));
				return new PdbUnknownCustomDebugInfo(recKind, data);
			}
		}

		readonly TypeDef? GetNestedType(string name) {
			if (methodOpt is not null) {
				// The PDB has the name that the type has in the file. The user could've renamed or moved the type or the method.
				var readerModule = methodOpt.ReaderModule;
				var metadata = readerModule.Metadata;
				var rids = metadata.GetNestedClassRidList(metadata.GetOwnerTypeOfMethod(methodOpt.OrigRid));
				for (int i = 0; i < rids.Count; i++) {
					if (readerModule.TablesStream.TryReadTypeDefRow(rids[i], out var row) &&
						IsTypeName(readerModule.StringsStream.ReadNoNull(row.Namespace), readerModule.StringsStream.ReadNoNull(row.Name), name))
						return readerModule.ResolveTypeDef(rids[i]);
				}
				return null;
			}

			if (typeOpt is null)
				return null;
			var nestedTypes = typeOpt.NestedTypes;
			int count = nestedTypes.Count;
			for (int i = 0; i < count; i++) {
				var type = nestedTypes[i];
				if (IsTypeName(type.Namespace, type.Name, name))
					return type;
			}
			return null;
		}

		// name has no generic parameter count (eg. `1)
		static bool IsTypeName(UTF8String? typeNamespace, UTF8String typeName, string name) {
			// The name of the state machine of an explicitly implemented method can have dots, eg.
			// <System.Collections.IEnumerable.GetEnumerator>d__0. Old compilers split it into a namespace and a name.
			var fullName = UTF8String.IsNullOrEmpty(typeNamespace) ? typeName.String : typeNamespace.String + "." + typeName.String;
			if (fullName == name)
				return true;
			if (!fullName.StartsWith(name, StringComparison.Ordinal) || fullName.Length < name.Length + 2 || fullName[name.Length] != '`')
				return false;
			for (int i = name.Length + 1; i < fullName.Length; i++) {
				if (fullName[i] is < '0' or > '9')
					return false;
			}
			return true;
		}

		string? ReadUnicodeZ(ulong recPosEnd, bool needZeroChar) {
			var sb = new StringBuilder();

			for (; ; ) {
				if (reader.Position >= recPosEnd)
					return needZeroChar ? null : sb.ToString();
				var c = reader.ReadChar();
				if (c == 0)
					return sb.ToString();
				sb.Append(c);
			}
		}

		string? ReadUTF8Z(ulong recPosEnd) {
			if (reader.Position > recPosEnd)
				return null;
			return reader.TryReadZeroTerminatedUtf8StringKeepUnpairedSurrogates();
		}

		Instruction? GetInstruction(uint offset) {
			return PdbUtils.GetInstruction(bodyOpt!.Instructions, offset, ref bodyOffsetsSorted);
		}
	}
}
