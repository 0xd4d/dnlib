// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb.Symbols;
using dnlib.IO;

namespace dnlib.DotNet.Pdb.Managed {
	sealed class DbiFunction : SymbolMethod {
		public override int Token => token;
		internal int token;
		// true if there's a token map but it doesn't have the token
		internal bool isUnmapped;

		internal PdbReader reader = null!;

		public string Name { get; private set; } = null!;
		public PdbAddress Address { get; private set; }
		public uint Size { get; private set; }
		public DbiScope Root { get; private set; } = null!;
		public List<SymbolSequencePoint>? Lines { get; set; }

		public void Read(ref DataReader reader, uint recEnd) {
			reader.Position += 4;
			var end = reader.ReadUInt32();
			reader.Position += 4;
			var len = reader.ReadUInt32();
			reader.Position += 8;
			token = reader.ReadInt32();
			Address = PdbAddress.ReadAddress(ref reader);
			reader.Position += 1 + 2;
			Name = PdbReader.ReadCString(ref reader, recEnd);

			reader.Position = recEnd;
			Size = len;
			Root = new DbiScope(this, null, "", Address.Offset, len);
			Root.Read(0, ref reader, end);
			FixOffsets(Root);
		}

		// The depth of the scopes is limited by DbiScope.Read()
		void FixOffsets(DbiScope scope) {
			// Invalid offsets wrap around
			unchecked {
				scope.startOffset -= (int)Address.Offset;
				scope.endOffset -= (int)Address.Offset;
			}
			var children = scope.Children;
			int count = children.Count;
			for (int i = 0; i < count; i++)
				FixOffsets((DbiScope)children[i]);
		}

		public override SymbolScope RootScope => Root;

		public override IList<SymbolSequencePoint> SequencePoints {
			get {
				var l = Lines;
				if (l is null)
					return Array2.Empty<SymbolSequencePoint>();
				return l;
			}
		}

		const string asyncMethodInfoAttributeName = "asyncMethodInfo";
		public int AsyncKickoffMethod {
			get {
				var data = Root.GetSymAttribute(asyncMethodInfoAttributeName);
				if (data is null || data.Length < 4)
					return 0;
				return unchecked((int)reader.MapToken(Utils.ReadUInt32LittleEndian(data, 0)));
			}
		}

		public uint? AsyncCatchHandlerILOffset {
			get {
				var data = Root.GetSymAttribute(asyncMethodInfoAttributeName);
				if (data is null || data.Length < 8)
					return null;
				uint token = Utils.ReadUInt32LittleEndian(data, 4);
				return token == uint.MaxValue ? (uint?)null : token;
			}
		}

		public IList<SymbolAsyncStepInfo> AsyncStepInfos {
			get {
				asyncStepInfos ??= CreateSymbolAsyncStepInfos();
				return asyncStepInfos;
			}
		}
		volatile SymbolAsyncStepInfo[]? asyncStepInfos;

		SymbolAsyncStepInfo[] CreateSymbolAsyncStepInfos() {
			var data = Root.GetSymAttribute(asyncMethodInfoAttributeName);
			if (data is null || data.Length < 12)
				return Array2.Empty<SymbolAsyncStepInfo>();
			int pos = 8;
			int count = Utils.ReadInt32LittleEndian(data, pos);
			pos += 4;
			if (count <= 0 || pos + (long)count * 12 > data.Length)
				return Array2.Empty<SymbolAsyncStepInfo>();
			var res = new SymbolAsyncStepInfo[count];
			for (int i = 0; i < res.Length; i++) {
				res[i] = new SymbolAsyncStepInfo(Utils.ReadUInt32LittleEndian(data, pos), Utils.ReadUInt32LittleEndian(data, pos + 8), reader.MapToken(Utils.ReadUInt32LittleEndian(data, pos + 4)));
				pos += 12;
			}
			return res;
		}

		public override void GetCustomDebugInfos(MethodDef method, CilBody body, IList<PdbCustomDebugInfo> result) =>
			TryGetCustomDebugInfos(method, body, true, result);

		internal override bool TryGetCustomDebugInfos(MethodDef method, CilBody? body, bool canReadOtherBodies, IList<PdbCustomDebugInfo> result) =>
			PdbReader.TryGetCustomDebugInfos(this, method, body, canReadOtherBodies, result);
	}
}
