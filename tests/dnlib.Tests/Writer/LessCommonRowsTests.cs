// dnlib: See LICENSE.txt for more info

using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// Parts of a module that few files have and that the writer must still write: an entry point in another
	/// file of the assembly, custom attributes on a <c>DeclSecurity</c> row, resources of a kind the
	/// writer doesn't know, a field at RVA 0 and the file of a <c>ModuleRef</c>.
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

		// C++/CLI's __ImageBase: its FieldRVA row has RVA 0, the field's address is the image base. Its value (the
		// headers at RVA 0, like the runtime reads it) was written as data (the field had another address).
		[Fact]
		public void AFieldAtRva0KeepsRva0() {
			var created = new CreatedModule();
			var field = created.AddField("__ImageBase", created.Module.CorLibTypes.Int32);
			// A field without a value is at RVA 0 too
			field.HasFieldRVA = true;
			var image = created.Write();
			Assert.Equal(0U, GetFieldRva(image));

			using var module = ModuleDefMD.Load(image);
			var read = CreatedModule.GetType(module).FindField("__ImageBase")!;
			Assert.True(read.HasFieldRVA);
			Assert.Equal((dnlib.PE.RVA)0, read.RVA);
			Assert.Equal(new byte[] { (byte)'M', (byte)'Z', 0x90, 0 }, read.InitialValue);
			var stream = new MemoryStream();
			module.Write(stream);
			Assert.Equal(0U, GetFieldRva(stream.ToArray()));
			stream = new MemoryStream();
			module.NativeWrite(stream);
			Assert.Equal(0U, GetFieldRva(stream.ToArray()));

			// A new value is data
			read.InitialValue = new byte[] { 1, 2, 3, 4 };
			stream = new MemoryStream();
			module.Write(stream);
			Assert.NotEqual(0U, GetFieldRva(stream.ToArray()));
			using var written = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(new byte[] { 1, 2, 3, 4 }, CreatedModule.GetType(written).FindField("__ImageBase")!.InitialValue);
		}

		static uint GetFieldRva(byte[] image) {
			using var module = ModuleDefMD.Load(image);
			Assert.Equal(1U, module.TablesStream.FieldRVATable.Rows);
			Assert.True(module.TablesStream.TryReadFieldRVARow(1, out var row));
			return row.RVA;
		}

		// A module of a multi-module assembly is found with the File table: the File row of a ModuleRef (eg. the scope
		// of a TypeRef) is written even if nothing else references it
		[Fact]
		public void TheFileOfAModuleRefIsWritten() {
			var created = new CreatedModule();
			var file = new FileDefUser("Other.netmodule", dnlib.DotNet.FileAttributes.ContainsMetadata, new byte[20]);
			created.Module.ExportedTypes.Add(new ExportedTypeUser(created.Module, 0, "Ns", "Exported", TypeAttributes.Public, file));
			var other = new TypeRefUser(created.Module, "Ns", "Other", new ModuleRefUser(created.Module, "other.NETMODULE"));
			created.AddField("Field", new ClassSig(other));
			var unused = new FileDefUser("Unused.netmodule", dnlib.DotNet.FileAttributes.ContainsMetadata, new byte[20]);
			created.Module.ExportedTypes.Add(new ExportedTypeUser(created.Module, 0, "Ns", "Exported2", TypeAttributes.Public, unused));

			using var module = created.WriteAndRead();
			Assert.Equal(2U, module.TablesStream.FileTable.Rows);
			// Nothing references the files now, only the ModuleRef's file (the name is case insensitive) is written
			module.ExportedTypes.Clear();
			foreach (var write in new System.Action<ModuleDefMD, Stream>[] { (m, s) => m.Write(s), (m, s) => m.NativeWrite(s) }) {
				var stream = new MemoryStream();
				write(module, stream);
				using var written = ModuleDefMD.Load(stream.ToArray());
				Assert.Equal(1U, written.TablesStream.FileTable.Rows);
				Assert.Equal("Other.netmodule", written.ResolveFile(1)!.Name);
			}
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
