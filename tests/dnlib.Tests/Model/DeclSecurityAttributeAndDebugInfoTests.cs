// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.TestUtils;
using dnlib.Tests.Writer;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The custom attributes and the custom debug infos of a <see cref="DeclSecurity"/>
	/// </summary>
	public class DeclSecurityAttributeAndDebugInfoTests {
		// Found by mutation testing: HasCustomAttributes and HasCustomDebugInfos are false if there's none (also the
		// first time, when the lists haven't been created yet) and true if there's one.
		[Fact]
		public void HasCustomAttributesAndDebugInfosAreTrueIfThereIsOne() {
			var declSecurity = new DeclSecurityUser();
			Assert.False(declSecurity.HasCustomAttributes);
			Assert.False(declSecurity.HasCustomDebugInfos);

			declSecurity.CustomAttributes.Add(new CustomAttribute(null));
			declSecurity.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(Guid.NewGuid(), new byte[] { 1 }));

			Assert.True(declSecurity.HasCustomAttributes);
			Assert.True(declSecurity.HasCustomDebugInfos);
		}

		// Found by mutation testing: a DeclSecurity row that was read and has no custom attribute says so (it doesn't
		// create the list for that), and its custom debug infos are read from the portable PDB.
		[Fact]
		public void RowWithoutCustomAttributesAndWithACustomDebugInfoIsRead() {
			var created = new CreatedModule();
			created.Module.SetPdbState(new PdbState(created.Module, PdbFileKind.PortablePDB));
			var attributeType = new TypeRefUser(created.Module, "System.Security.Permissions", "SecurityPermissionAttribute", created.Module.CorLibTypes.AssemblyRef);
			var declSecurity = new DeclSecurityUser(SecurityAction.Demand, new List<SecurityAttribute> { new SecurityAttribute(attributeType) });
			var guid = new Guid("B1B5A1F5-97B5-4E0C-A1E7-1F0C7C1D4B6A");
			declSecurity.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(guid, new byte[] { 1, 2, 3 }));
			created.Type.DeclSecurities.Add(declSecurity);

			var written = RoundTrip.WriteWithPortablePdb(created.Module);

			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				var read = Assert.Single(CreatedModule.GetType(module).DeclSecurities);
				Assert.Equal(SecurityAction.Demand, read.Action);
				Assert.False(read.HasCustomAttributes);
				Assert.Empty(read.CustomAttributes);
				Assert.False(read.HasCustomAttributes);

				Assert.True(read.HasCustomDebugInfos);
				var info = Assert.IsType<PdbUnknownCustomDebugInfo>(Assert.Single(read.CustomDebugInfos));
				Assert.Equal(guid, info.Guid);
				Assert.Equal(new byte[] { 1, 2, 3 }, info.Data);
			}
		}
	}
}
