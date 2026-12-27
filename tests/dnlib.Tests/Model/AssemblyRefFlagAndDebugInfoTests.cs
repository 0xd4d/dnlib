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
	/// The processor architecture flags of an <see cref="AssemblyRef"/>, its well-known instances and its custom
	/// debug infos
	/// </summary>
	public class AssemblyRefFlagAndDebugInfoTests {
		// Found by mutation testing: every Is* property is true for its own architecture only, whatever the other
		// flags are.
		[Theory]
		[InlineData(AssemblyAttributes.PA_None, "None")]
		[InlineData(AssemblyAttributes.PA_MSIL, "MSIL")]
		[InlineData(AssemblyAttributes.PA_x86, "X86")]
		[InlineData(AssemblyAttributes.PA_IA64, "IA64")]
		[InlineData(AssemblyAttributes.PA_AMD64, "X64")]
		[InlineData(AssemblyAttributes.PA_ARM, "ARM")]
		[InlineData(AssemblyAttributes.PA_ARM64, "")]
		[InlineData(AssemblyAttributes.PA_NoPlatform, "NoPlatform")]
		public void ProcessorArchitecturePropertiesCompareTheArchitectureBits(AssemblyAttributes architecture, string expected) {
			foreach (var otherFlags in new[] { AssemblyAttributes.None, AssemblyAttributes.PublicKey | AssemblyAttributes.PA_Specified | AssemblyAttributes.Retargetable }) {
				var assemblyRef = new AssemblyRefUser("Name") { Attributes = architecture | otherFlags };

				Assert.Equal(expected == "None", assemblyRef.IsProcessorArchitectureNone);
				Assert.Equal(expected == "MSIL", assemblyRef.IsProcessorArchitectureMSIL);
				Assert.Equal(expected == "X86", assemblyRef.IsProcessorArchitectureX86);
				Assert.Equal(expected == "IA64", assemblyRef.IsProcessorArchitectureIA64);
				Assert.Equal(expected == "X64", assemblyRef.IsProcessorArchitectureX64);
				Assert.Equal(expected == "ARM", assemblyRef.IsProcessorArchitectureARM);
				Assert.Equal(expected == "NoPlatform", assemblyRef.IsProcessorArchitectureNoPlatform);
				Assert.Equal(architecture, assemblyRef.ProcessorArchitecture);
			}
		}

		// Found by mutation testing: setting the architecture replaces the old one and keeps all other flags.
		[Fact]
		public void SettingTheProcessorArchitectureKeepsTheOtherFlags() {
			var assemblyRef = new AssemblyRefUser("Name") { Attributes = AssemblyAttributes.PublicKey | AssemblyAttributes.PA_Specified | AssemblyAttributes.PA_AMD64 };

			assemblyRef.ProcessorArchitecture = AssemblyAttributes.PA_MSIL;

			Assert.Equal(AssemblyAttributes.PublicKey | AssemblyAttributes.PA_Specified | AssemblyAttributes.PA_MSIL, assemblyRef.Attributes);
		}

		// Found by mutation testing: the name of the "current assembly" placeholder, and the public key token of the
		// mscorlib references (CLR 1.1 and 4.0 weren't checked).
		[Fact]
		public void WellKnownAssemblyRefs() {
			Assert.Equal("<<<CURRENT_ASSEMBLY>>>", AssemblyRef.CurrentAssembly.Name);

			Assert.Equal("mscorlib, Version=1.0.3300.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", AssemblyRefUser.CreateMscorlibReferenceCLR10().FullName);
			Assert.Equal("mscorlib, Version=1.0.5000.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", AssemblyRefUser.CreateMscorlibReferenceCLR11().FullName);
			Assert.Equal("mscorlib, Version=2.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", AssemblyRefUser.CreateMscorlibReferenceCLR20().FullName);
			Assert.Equal("mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", AssemblyRefUser.CreateMscorlibReferenceCLR40().FullName);
		}

		// Found by mutation testing: HasCustomDebugInfos is true if there's one.
		[Fact]
		public void HasCustomDebugInfosIsTrueIfThereIsOne() {
			var assemblyRef = new AssemblyRefUser("Name");
			Assert.False(assemblyRef.HasCustomDebugInfos);

			assemblyRef.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(Guid.NewGuid(), [1]));

			Assert.True(assemblyRef.HasCustomDebugInfos);
		}

		// Found by mutation testing: the custom debug infos of an AssemblyRef row are read from the portable PDB.
		[Fact]
		public void CustomDebugInfoOfAnAssemblyRefRowIsReadFromThePdb() {
			var created = new CreatedModule();
			created.Module.SetPdbState(new PdbState(created.Module, PdbFileKind.PortablePDB));
			var assemblyRef = new AssemblyRefUser("Other", new Version(1, 0, 0, 0));
			var guid = new Guid("A1B2C3D4-1111-2222-3333-445566778899");
			assemblyRef.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(guid, [1, 2, 3]));
			created.AddField("Field", new ClassSig(new TypeRefUser(created.Module, "Ns", "Other", assemblyRef)));

			var written = RoundTrip.WriteWithPortablePdb(created.Module);

			using var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!);
			var read = module.GetAssemblyRefs().Single(a => a.Name == "Other");
			Assert.True(read.HasCustomDebugInfos);
			var info = Assert.IsType<PdbUnknownCustomDebugInfo>(Assert.Single(read.CustomDebugInfos));
			Assert.Equal(guid, info.Guid);
			Assert.Equal(new byte[] { 1, 2, 3 }, info.Data);
		}

		// The runtime reads a key without the flag as a token, and a token with the flag as a key
		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void TheWrittenPublicKeyFlagIsTheKindOfTheKey(bool isKey) {
			var created = new dnlib.Tests.Writer.CreatedModule();
			PublicKeyBase key = isKey ? new PublicKey(new byte[160]) : new PublicKeyToken("0123456789abcdef");
			PublicKeyBase oldKey = isKey ? new PublicKeyToken("0123456789abcdef") : new PublicKey(new byte[160]);
			var asmRef = new AssemblyRefUser("Library", new Version(1, 0, 0, 0), oldKey) { PublicKeyOrToken = key };
			Assert.Equal(!isKey, asmRef.HasPublicKey);
			created.AddField("Field", new ClassSig(new TypeRefUser(created.Module, "Ns", "Other", asmRef)));

			using var module = created.WriteAndRead();
			var written = module.GetAssemblyRef("Library")!;
			Assert.Equal(isKey, written.HasPublicKey);
			Assert.Equal(key.GetType(), written.PublicKeyOrToken.GetType());
			Assert.Equal(key.Data, written.PublicKeyOrToken.Data);
		}
	}
}
