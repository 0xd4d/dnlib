// dnlib: See LICENSE.txt for more info

using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// Parts of a module that few files have and that the writer must still write: an entry point in another
	/// file of the assembly, custom attributes on a <c>DeclSecurity</c> row, and resources of a kind the
	/// writer doesn't know.
	/// </summary>
	public class LessCommonRowsTests {
		static CreatedModule CreateModuleWithAFileEntryPoint() {
			var created = new CreatedModule();
			created.Module.Kind = ModuleKind.Console;
			created.Module.ManagedEntryPoint = new FileDefUser("Other.netmodule", dnlib.DotNet.FileAttributes.ContainsMetadata, new byte[20]);
			return created;
		}

		static void AssertTheEntryPointIsTheFile(byte[] image) {
			using var module = ModuleDefMD.Load(image);
			Assert.Equal(0x26000001U, module.Metadata.ImageCor20Header.EntryPointToken_or_RVA);
			var file = Assert.IsAssignableFrom<FileDef>(module.ManagedEntryPoint);
			Assert.Equal("Other.netmodule", file.Name);
			Assert.Equal(1U, module.TablesStream.FileTable.Rows);
		}

		// The entry point of a multi-file assembly can be in another file: the entry point token is a row of
		// the File table, which is written even if nothing else uses it
		[Fact]
		public void AnEntryPointInAnotherFileIsARowOfTheFileTable() {
			var created = CreateModuleWithAFileEntryPoint();
			var image = created.Write();
			AssertTheEntryPointIsTheFile(image);

			// The native writer (which keeps the parts of the original file) writes it too
			using var module = ModuleDefMD.Load(image);
			var stream = new MemoryStream();
			module.NativeWrite(stream);
			AssertTheEntryPointIsTheFile(stream.ToArray());
		}

		// A DeclSecurity row can have custom attributes (HasCustomAttribute coded index)
		[Fact]
		public void CustomAttributesOfADeclSecurityRowAreWritten() {
			var created = new CreatedModule();
			var security = new DeclSecurityUser(SecurityAction.Demand, new[] { SecurityAttribute.CreateFromXml(created.Module, "<PermissionSet/>") });
			var types = created.Module.CorLibTypes;
			var ctor = new MemberRefUser(created.Module, ".ctor", MethodSig.CreateInstance(types.Void, types.Int32), types.GetTypeRef("System", "SomeAttribute"));
			var attribute = new CustomAttribute(ctor);
			attribute.ConstructorArguments.Add(new CAArgument(types.Int32, 42));
			security.CustomAttributes.Add(attribute);
			created.Type.DeclSecurities.Add(security);

			using var module = created.WriteAndRead();
			var read = Assert.Single(CreatedModule.GetType(module).DeclSecurities);
			var readAttribute = Assert.Single(read.CustomAttributes);
			Assert.Equal("System.SomeAttribute", readAttribute.TypeFullName);
			Assert.Equal(42, readAttribute.ConstructorArguments[0].Value);
		}

		// A resource that is none of the known kinds (embedded, linked, in another assembly)
		sealed class UnknownResource : Resource {
			public UnknownResource() : base("Unknown", ManifestResourceAttributes.Public) { }
			public override ResourceType ResourceType => (ResourceType)99;
		}

		// A resource of an unknown kind can't be written: it's an error, and it's left out if errors are ignored
		[Fact]
		public void AResourceOfAnUnknownKindIsAnError() {
			var created = new CreatedModule();
			created.Module.Resources.Add(new UnknownResource());
			created.Module.Resources.Add(new EmbeddedResource("Known", new byte[] { 1, 2, 3 }));
			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains("Invalid resource type", exception.Message);
			Assert.Contains(nameof(UnknownResource), exception.Message);

			var stream = new MemoryStream();
			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = DummyLogger.NoThrowInstance });
			using var module = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal("Known", Assert.Single(module.Resources).Name);
		}
	}
}
