// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Threading;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb.Symbols;

namespace dnlib.DotNet.Pdb.Dss {
#if NETCOREAPP
	[SupportedOSPlatform("windows")]
#endif
	sealed class SymbolMethodImpl : SymbolMethod {
		readonly SymbolReaderImpl reader;
		readonly ISymUnmanagedMethod method;
		readonly ISymUnmanagedAsyncMethod? asyncMethod;

		public SymbolMethodImpl(SymbolReaderImpl reader, ISymUnmanagedMethod method) {
			this.reader = reader;
			this.method = method;
			asyncMethod = method as ISymUnmanagedAsyncMethod;
		}

		public override int Token {
			get {
				method.GetToken(out uint result);
				return unchecked((int)result);
			}
		}

		public override SymbolScope? RootScope {
			get {
				if (rootScope is null) {
					method.GetRootScope(out var scope);
					Interlocked.CompareExchange(ref rootScope, scope is null ? null : new SymbolScopeImpl(scope, this, null), null);
				}
				return rootScope;
			}
		}
		volatile SymbolScope? rootScope;

		public override IList<SymbolSequencePoint> SequencePoints {
			get {
				if (sequencePoints is null) {
					// Both calls fail if the PDB is invalid (eg. all methods have a code size of 0): the method has
					// no sequence points then
					if (method.GetSequencePointCount(out uint seqPointCount) < 0)
						seqPointCount = 0;
					var seqPoints = new SymbolSequencePoint[seqPointCount];

					var offsets = new int[seqPoints.Length];
					var lines = new int[seqPoints.Length];
					var columns = new int[seqPoints.Length];
					var endLines = new int[seqPoints.Length];
					var endColumns = new int[seqPoints.Length];
					var unDocs = new ISymUnmanagedDocument[seqPoints.Length];
					if (seqPoints.Length != 0 && method.GetSequencePoints((uint)seqPoints.Length, out uint _, offsets, unDocs, lines, columns, endLines, endColumns) < 0)
						seqPoints = Array2.Empty<SymbolSequencePoint>();
					// The sequence points of a method usually have the same document: use one instance for it, so the
					// caller can see that it's the same document as the previous one
					SymbolDocumentImpl? lastDoc = null;
					for (int i = 0; i < seqPoints.Length; i++) {
						var unDoc = unDocs[i];
						if (lastDoc is null || lastDoc.SymUnmanagedDocument != unDoc)
							lastDoc = reader.GetDocument(unDoc);
						seqPoints[i] = new SymbolSequencePoint {
							Offset = offsets[i],
							Document = lastDoc,
							Line = lines[i],
							Column = columns[i],
							EndLine = endLines[i],
							EndColumn = endColumns[i],
						};
					}
					sequencePoints = seqPoints;
				}
				return sequencePoints;
			}
		}
		volatile SymbolSequencePoint[]? sequencePoints;

		public int AsyncKickoffMethod {
			get {
				if (asyncMethod is null || !asyncMethod.IsAsyncMethod())
					return 0;
				return unchecked((int)asyncMethod.GetKickoffMethod());
			}
		}

		public uint? AsyncCatchHandlerILOffset {
			get {
				if (asyncMethod is null || !asyncMethod.IsAsyncMethod())
					return null;
				if (!asyncMethod.HasCatchHandlerILOffset())
					return null;
				return asyncMethod.GetCatchHandlerILOffset();
			}
		}

		public IList<SymbolAsyncStepInfo>? AsyncStepInfos {
			get {
				if (asyncMethod is null || !asyncMethod.IsAsyncMethod())
					return null;
				if (asyncStepInfos is null) {
					var stepInfoCount = asyncMethod.GetAsyncStepInfoCount();
					var yieldOffsets = new uint[stepInfoCount];
					var breakpointOffsets = new uint[stepInfoCount];
					var breakpointMethods = new uint[stepInfoCount];
					asyncMethod.GetAsyncStepInfo(stepInfoCount, out stepInfoCount, yieldOffsets, breakpointOffsets, breakpointMethods);
					var res = new SymbolAsyncStepInfo[stepInfoCount];
					for (int i = 0; i < res.Length; i++)
						res[i] = new SymbolAsyncStepInfo(yieldOffsets[i], breakpointOffsets[i], breakpointMethods[i]);
					asyncStepInfos = res;
				}
				return asyncStepInfos;
			}
		}
		volatile SymbolAsyncStepInfo[]? asyncStepInfos;

		public override void GetCustomDebugInfos(MethodDef method, CilBody body, IList<PdbCustomDebugInfo> result) =>
			TryGetCustomDebugInfos(method, body, true, result);

		internal override bool TryGetCustomDebugInfos(MethodDef method, CilBody? body, bool canReadOtherBodies, IList<PdbCustomDebugInfo> result) =>
			reader.TryGetCustomDebugInfos(this, method, body, canReadOtherBodies, result);
	}
}
