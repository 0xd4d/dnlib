// dnlib: See LICENSE.txt for more info

using System;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.TestUtils;
using dnlib.Tests.Writer;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The custom attributes and the custom debug infos of a <see cref="ModuleRef"/>
	/// </summary>
	public class ModuleRefAttributeAndDebugInfoTests {
		// Found by mutation testing: HasCustomAttributes and HasCustomDebugInfos are false if there's none and true
		// if there's one.
		[Fact]
		public void HasCustomAttributesAndDebugInfosAreTrueIfThereIsOne() {
			var moduleRef = new ModuleRefUser(null, "Other.netmodule");
			Assert.False(moduleRef.HasCustomAttributes);
			Assert.False(moduleRef.HasCustomDebugInfos);

			moduleRef.CustomAttributes.Add(new CustomAttribute(null));
			moduleRef.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(Guid.NewGuid(), new byte[] { 1 }));

			Assert.True(moduleRef.HasCustomAttributes);
			Assert.True(moduleRef.HasCustomDebugInfos);
		}

		// Found by mutation testing: the custom debug infos of a ModuleRef row are read from the portable PDB.
		[Fact]
		public void CustomDebugInfoOfAModuleRefRowIsReadFromThePdb() {
			var created = new CreatedModule();
			created.Module.SetPdbState(new PdbState(created.Module, PdbFileKind.PortablePDB));
			var moduleRef = new ModuleRefUser(created.Module, "Other.netmodule");
			var guid = new Guid("5B2C0F6E-33C4-4E8A-9C0B-0C7C0E1B1E0D");
			moduleRef.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(guid, new byte[] { 1, 2, 3 }));
			created.AddField("Field", new ClassSig(new TypeRefUser(created.Module, "Ns", "Other", moduleRef)));

			var written = RoundTrip.WriteWithPortablePdb(created.Module);

			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				var read = module.GetModuleRefs().Single();
				Assert.Equal("Other.netmodule", read.Name);
				Assert.True(read.HasCustomDebugInfos);
				var info = Assert.IsType<PdbUnknownCustomDebugInfo>(Assert.Single(read.CustomDebugInfos));
				Assert.Equal(guid, info.Guid);
				Assert.Equal(new byte[] { 1, 2, 3 }, info.Data);
			}
		}
	}
}
