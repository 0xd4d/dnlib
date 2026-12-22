// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The visibility of a <see cref="Resource"/>, whether it has custom attributes and custom debug infos, and
	/// the file name of a <see cref="LinkedResource"/> without a file
	/// </summary>
	public class ResourceVisibilityAndAttributeTests {
		// A flag that isn't a visibility. No such flag is defined, but the column has 32 bits.
		const ManifestResourceAttributes OtherFlag = (ManifestResourceAttributes)0x100;

		// Found by mutation testing: Visibility only has the visibility bits, and setting it keeps the other bits.
		[Fact]
		public void VisibilityIsThreeBitsOfTheAttributes() {
			var resource = new EmbeddedResource("Name", new byte[] { 1 }, ManifestResourceAttributes.Public | OtherFlag);
			Assert.Equal(ManifestResourceAttributes.Public, resource.Visibility);
			Assert.True(resource.IsPublic);

			resource.Visibility = ManifestResourceAttributes.Private;

			Assert.Equal(ManifestResourceAttributes.Private, resource.Visibility);
			Assert.Equal(ManifestResourceAttributes.Private | OtherFlag, resource.Attributes);
			Assert.True(resource.IsPrivate);

			// Only the visibility bits of the new value are used
			resource.Visibility = ManifestResourceAttributes.Public | (ManifestResourceAttributes)0x200;
			Assert.Equal(ManifestResourceAttributes.Public | OtherFlag, resource.Attributes);
		}

		// Found by mutation testing: HasCustomAttributes and HasCustomDebugInfos are false if there's none and true
		// if there's one.
		[Fact]
		public void HasCustomAttributesAndDebugInfosAreTrueIfThereIsOne() {
			var resource = new EmbeddedResource("Name", new byte[] { 1 });
			Assert.False(resource.HasCustomAttributes);
			Assert.False(resource.HasCustomDebugInfos);

			resource.CustomAttributes.Add(new CustomAttribute(null));
			resource.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(Guid.NewGuid(), new byte[] { 1 }));

			Assert.True(resource.HasCustomAttributes);
			Assert.True(resource.HasCustomDebugInfos);
		}

		// Found by mutation testing: the constructor doesn't check the file, and FileName is then an empty name.
		[Fact]
		public void FileNameOfALinkedResourceWithoutAFileIsEmpty() {
			var resource = new LinkedResource("Name", null!, ManifestResourceAttributes.Public);

			Assert.Null(resource.File);
			Assert.Same(UTF8String.Empty, resource.FileName);
			Assert.Equal("Name - file: ", resource.ToString());
		}
	}
}
