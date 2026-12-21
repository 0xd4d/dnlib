// dnlib: See LICENSE.txt for more info

using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using Xunit;
using SRM = System.Reflection.Metadata;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// System.Reflection.Metadata (with its default options) refuses to read a WinMD file ("WindowsRuntime" in the
	/// metadata version string) without an AssemblyRef named mscorlib ("Missing mscorlib reference in AssemblyRef
	/// table"), even if nothing references it. Roslyn writes one that nothing references. The writer keeps it.
	/// </summary>
	public class WinMDCorLibReferenceTests {
		// A module whose only type has a base type in System.Runtime: nothing references the mscorlib AssemblyRef of
		// its CorLibTypes
		static ModuleDefUser CreateModule(string runtimeVersion) {
			var module = new ModuleDefUser("Test.winmd") { RuntimeVersion = runtimeVersion, Kind = ModuleKind.Dll };
			var systemRuntime = new AssemblyRefUser("System.Runtime", new System.Version(4, 0, 0, 0));
			var type = new TypeDefUser("Ns", "C", new TypeRefUser(module, "System", "Object", systemRuntime)) {
				Attributes = TypeAttributes.Public,
			};
			module.Types.Add(type);
			return module;
		}

		static string[] GetAssemblyRefNames(byte[] image) {
			using var module = ModuleDefMD.Load(image);
			return module.GetAssemblyRefs().Select(a => a.Name.String).ToArray();
		}

		static byte[] Write(ModuleDef module, bool preserveAll) {
			var stream = new MemoryStream();
			var options = new ModuleWriterOptions(module);
			if (preserveAll)
				options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
			module.Write(stream, options);
			return stream.ToArray();
		}

		static void AssertSystemReflectionMetadataReadsIt(byte[] image) {
			using var peReader = new System.Reflection.PortableExecutable.PEReader(System.Collections.Immutable.ImmutableArray.Create(image));
			var reader = SRM.PEReaderExtensions.GetMetadataReader(peReader);
			Assert.NotEqual(SRM.MetadataKind.Ecma335, reader.MetadataKind);
			Assert.Single(reader.TypeDefinitions.Select(reader.GetTypeDefinition), a => reader.GetString(a.Name) == "C");
		}

		// Fixed in this commit: the unused mscorlib AssemblyRef wasn't written and System.Reflection.Metadata refused
		// the file
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void TheMscorlibReferenceOfAWinMDFileIsWritten(bool preserveAll) {
			var image = Write(CreateModule("WindowsRuntime 1.4"), preserveAll);
			Assert.Equal(new[] { "System.Runtime", "mscorlib" }, GetAssemblyRefNames(image));
			AssertSystemReflectionMetadataReadsIt(image);

			// It's still there after the file is read and written again
			using var module = ModuleDefMD.Load(image);
			var written = Write(module, preserveAll);
			Assert.Equal(new[] { "System.Runtime", "mscorlib" }, GetAssemblyRefNames(written));
			AssertSystemReflectionMetadataReadsIt(written);
		}

		// A WinMD file with managed code (Roslyn's .winmdobj)
		[Fact]
		public void TheMscorlibReferenceOfAManagedWinMDFileIsWritten() {
			var image = Write(CreateModule("WindowsRuntime 1.4;CLR v4.0.30319"), preserveAll: false);
			Assert.Equal(new[] { "System.Runtime", "mscorlib" }, GetAssemblyRefNames(image));
			AssertSystemReflectionMetadataReadsIt(image);
		}

		// An unused AssemblyRef of any other file isn't written
		[Fact]
		public void AnUnusedMscorlibReferenceOfAnotherFileIsNotWritten() {
			var image = Write(CreateModule("v4.0.30319"), preserveAll: false);
			Assert.Equal(new[] { "System.Runtime" }, GetAssemblyRefNames(image));
		}
	}
}
