// dnlib: See LICENSE.txt for more info

using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// Whether an <see cref="InterfaceImpl"/> has custom attributes and custom debug infos
	/// </summary>
	public class InterfaceImplAttributeTests {
		// Found by mutation testing: both are false if there's none, also the first time, when the lists haven't
		// been created yet.
		[Fact]
		public void HasNoCustomAttributesAndDebugInfosAtFirst() {
			var interfaceImpl = new InterfaceImplUser();

			Assert.False(interfaceImpl.HasCustomAttributes);
			Assert.False(interfaceImpl.HasCustomDebugInfos);

			interfaceImpl.CustomAttributes.Add(new CustomAttribute(null));
			Assert.True(interfaceImpl.HasCustomAttributes);
		}

		sealed class InterfaceImplWithALazyAttribute : InterfaceImpl {
			protected override void InitializeCustomAttributes() =>
				customAttributes = new CustomAttributeCollection { new CustomAttribute(null) };
		}

		// Found by mutation testing: a subclass can create the list of custom attributes when it's needed, and
		// HasCustomAttributes then asks it for the list.
		[Fact]
		public void HasCustomAttributesCreatesTheListOfASubclass() {
			var interfaceImpl = new InterfaceImplWithALazyAttribute();

			Assert.True(interfaceImpl.HasCustomAttributes);
			Assert.Single(interfaceImpl.CustomAttributes);
		}
	}
}
