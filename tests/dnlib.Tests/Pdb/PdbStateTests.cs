// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// <see cref="PdbState"/>: the debug info of a method that it gives the method's body when the body is read
	/// </summary>
	public class PdbStateTests {
		// A PdbState that the user created has no PDB file, so the methods read no debug info from it
		[Fact]
		public void MethodsHaveNoDebugInfoFromAPdbStateThatTheUserCreated() {
			using (var module = ModuleDefMD.Load(DebugInfoSource.Compiled.Image, new ModuleCreationOptions { TryToLoadPdbFromDisk = false })) {
				Assert.Null(module.PdbState);
				module.SetPdbState(new PdbState(module, PdbFileKind.PortablePDB));

				var method = DebugInfoSource.GetMethod(module, "Async");
				Assert.Null(method.Body!.PdbMethod);
				Assert.DoesNotContain(method.Body.Instructions, a => a.SequencePoint is not null);
				Assert.Empty(method.CustomDebugInfos);
			}
			// The PDB has debug info of the method
			using (var module = DebugInfoSource.Load()) {
				var method = DebugInfoSource.GetMethod(module, "Async");
				Assert.NotNull(method.Body!.PdbMethod);
				Assert.NotEmpty(method.CustomDebugInfos);
			}
		}

		// A scope can have custom debug info. It's written to a portable PDB and read again.
		[Fact]
		public void CustomDebugInfoOfAScopeIsRead() {
			var guid = new Guid("8D3D35CB-D5D0-4C8F-A3B0-9F3E6A5C1E27");
			CompiledAssembly written;
			using (var module = DebugInfoSource.Load()) {
				var scope = DebugInfoSource.GetRootScope(module, "Sum");
				Assert.Empty(scope.CustomDebugInfos);
				scope.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(guid, new byte[] { 1, 2, 3 }));
				written = RoundTrip.WriteWithPortablePdb(module);
			}

			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				var cdi = Assert.IsType<PdbUnknownCustomDebugInfo>(Assert.Single(DebugInfoSource.GetRootScope(module, "Sum").CustomDebugInfos));
				Assert.Equal(guid, cdi.Guid);
				Assert.Equal(new byte[] { 1, 2, 3 }, cdi.Data);
			}
		}
	}
}
