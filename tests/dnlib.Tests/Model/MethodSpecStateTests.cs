// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// A <see cref="MethodSpec"/> that the test creates: its collections and what it gets from its method
	/// </summary>
	public class MethodSpecStateTests {
		static readonly ModuleDef module = new ModuleDefUser("Module.dll");

		// Found by mutation testing: a new MethodSpec has no custom attributes and no custom debug infos
		[Fact]
		public void HasPropertiesTellIfTheCollectionsAreEmpty() {
			var methodSpec = new MethodSpecUser();

			Assert.False(methodSpec.HasCustomAttributes);
			Assert.False(methodSpec.HasCustomDebugInfos);

			methodSpec.CustomAttributes.Add(new CustomAttribute(new MethodDefUser(".ctor")));
			methodSpec.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(Guid.Empty, new byte[0]));

			Assert.True(methodSpec.HasCustomAttributes);
			Assert.True(methodSpec.HasCustomDebugInfos);
		}

		// Found by mutation testing: a MemberRef with a field signature isn't a method, the MethodSpec then has
		// no full name. Its name is still the name of the MemberRef.
		[Fact]
		public void AMethodSpecOfAFieldReferenceHasNoFullName() {
			var type = new TypeRefUser(module, "Ns", "Type");
			var fieldRef = new MemberRefUser(module, "Field", new FieldSig(module.CorLibTypes.Int32), type);
			var methodSpec = new MethodSpecUser(fieldRef, new GenericInstMethodSig(module.CorLibTypes.String));

			Assert.Equal("", methodSpec.FullName);
			Assert.Equal("", methodSpec.ToString());
			Assert.Equal("Field", methodSpec.Name);
		}
	}
}
