// dnlib: See LICENSE.txt for more info

using System;
using System.Linq;
using dnlib.DotNet.Pdb;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// A portable PDB can have custom debug info rows for a <c>Param</c> row. No compiler writes one, so the
	/// test adds it and dnlib writes the file.
	/// </summary>
	public class ParamDefCustomDebugInfoTests {
		// Found by mutation testing: the custom debug infos of a param are read from the PDB
		[Fact]
		public void TheCustomDebugInfosOfAParamAreWrittenAndRead() {
			var guid = new Guid("11112222-3333-4444-5555-666677778888");
			var data = new byte[] { 1, 2, 3 };
			CompiledAssembly written;
			using (var module = DebugInfoSource.Load()) {
				var param = DebugInfoSource.GetMethod(module, "Sum").ParamDefs.Single(a => a.Name == "count");
				Assert.False(param.HasCustomDebugInfos);
				param.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(guid, data));
				written = RoundTrip.WriteWithPortablePdb(module, preserveMetadata: true);
			}

			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				var param = DebugInfoSource.GetMethod(module, "Sum").ParamDefs.Single(a => a.Name == "count");
				Assert.True(param.HasCustomDebugInfos);
				var info = Assert.IsType<PdbUnknownCustomDebugInfo>(Assert.Single(param.CustomDebugInfos));
				Assert.Equal(guid, info.Guid);
				Assert.Equal(data, info.Data);

				// Only that param has one
				var otherParam = DebugInfoSource.GetMethod(module, "Lambda").ParamDefs.Single(a => a.Name == "add");
				Assert.False(otherParam.HasCustomDebugInfos);
				Assert.Empty(otherParam.CustomDebugInfos);
			}
		}
	}
}
