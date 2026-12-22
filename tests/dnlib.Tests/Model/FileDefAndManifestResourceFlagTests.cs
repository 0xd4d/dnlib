// dnlib: See LICENSE.txt for more info

using dnlib.DotNet;
using Xunit;
using FileAttributes = dnlib.DotNet.FileAttributes;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The metadata flag of a <see cref="FileDef"/> and whether a <see cref="ManifestResource"/> has custom
	/// attributes
	/// </summary>
	public class FileDefAndManifestResourceFlagTests {
		// Found by mutation testing: setting a flag that is already set keeps it (it's not toggled).
		[Fact]
		public void FileDefFlagThatIsSetAgainStaysSet() {
			var file = new FileDefUser("Other.netmodule", FileAttributes.ContainsMetadata, null);

			file.ContainsNoMetadata = true;
			file.ContainsNoMetadata = true;
			Assert.True(file.ContainsNoMetadata);
			Assert.False(file.ContainsMetadata);
			Assert.Equal(FileAttributes.ContainsNoMetadata, file.Flags);

			file.ContainsMetadata = true;
			file.ContainsMetadata = true;
			Assert.True(file.ContainsMetadata);
			Assert.Equal(FileAttributes.ContainsMetadata, file.Flags);

			file.ContainsMetadata = false;
			file.ContainsMetadata = false;
			Assert.True(file.ContainsNoMetadata);
		}

		// Found by mutation testing: HasCustomAttributes is true if there's one.
		[Fact]
		public void ManifestResourceHasCustomAttributesIsTrueIfThereIsOne() {
			var resource = new ManifestResourceUser("Name", null);
			Assert.False(resource.HasCustomAttributes);

			resource.CustomAttributes.Add(new CustomAttribute(null));

			Assert.True(resource.HasCustomAttributes);
		}
	}
}
