// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb.Symbols;

namespace dnlib.DotNet.Pdb.Portable {
	sealed class SymbolMethodImpl : SymbolMethod {
		readonly PortablePdbReader reader;
		readonly int token;
		readonly SymbolScope rootScope;
		readonly SymbolSequencePoint[] sequencePoints;

		public override int Token => token;
		public override SymbolScope RootScope => rootScope;
		public override IList<SymbolSequencePoint> SequencePoints => sequencePoints;
		public int KickoffMethod { get; }

		public SymbolMethodImpl(PortablePdbReader reader, int token, SymbolScope rootScope, SymbolSequencePoint[] sequencePoints, int kickoffMethod) {
			this.reader = reader;
			this.token = token;
			this.rootScope = rootScope;
			this.sequencePoints = sequencePoints;
			KickoffMethod = kickoffMethod;
		}

		public override void GetCustomDebugInfos(MethodDef method, CilBody body, IList<PdbCustomDebugInfo> result) =>
			TryGetCustomDebugInfos(method, body, true, result);

		internal override bool TryGetCustomDebugInfos(MethodDef method, CilBody? body, bool canReadOtherBodies, IList<PdbCustomDebugInfo> result) =>
			reader.TryGetCustomDebugInfos(this, method, body, canReadOtherBodies, result);
	}
}
