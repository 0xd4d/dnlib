// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet.Pdb.Managed;
using dnlib.IO;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// A Windows PDB has two ages: the age of the PDB info stream is incremented every time the PDB is opened for
	/// writing (eg. by a tool that adds a source server stream after the build), the age of the DBI stream is
	/// only changed when the compiler or linker writes the PDB. The module's CodeView entry has the DBI age. The
	/// native reader (microsoft-pdb: PDB1::OpenValidate4()) uses a PDB if the GUID is the same, the PDB age isn't
	/// lower than the module's age and the DBI age is the module's age. A DBI age of 0 (old PDBs) isn't compared.
	/// Fixed in this commit: dnlib's managed reader only used a PDB whose PDB age was the module's age.
	/// </summary>
	public class WindowsPdbAgeTests {
		const int PdbAgeOffset = 8;
		const int DbiAgeOffset = 8;

		static bool MatchesModule(byte[] pdb, Guid moduleGuid, uint moduleAge) {
			using (var reader = new PdbReader(moduleGuid, moduleAge)) {
				reader.Read(ByteArrayDataReaderFactory.CreateReader(pdb));
				return reader.MatchesModule;
			}
		}

		static byte[] CreatePdb(uint pdbAge, uint dbiAge) {
			var file = new WindowsPdbFile(CraftedWindowsPdb.CreateWithOneMethod());
			WindowsPdbFile.WriteUInt32(file.Streams[WindowsPdbFile.PdbInfoStream]!, PdbAgeOffset, pdbAge);
			WindowsPdbFile.WriteUInt32(file.Streams[WindowsPdbFile.DbiStream]!, DbiAgeOffset, dbiAge);
			return file.ToArray();
		}

		[Theory]
		[InlineData(1, 1, 1, true)]
		[InlineData(5, 5, 5, true)]
		// The PDB was changed after the build
		[InlineData(2, 1, 1, true)]
		[InlineData(9, 5, 5, true)]
		// The DBI age isn't compared if it's 0
		[InlineData(1, 0, 1, true)]
		[InlineData(9, 0, 5, true)]
		// Another DBI age: the PDB of another build
		[InlineData(2, 2, 1, false)]
		[InlineData(9, 4, 5, false)]
		[InlineData(9, 6, 5, false)]
		// The PDB age is lower than the module's age
		[InlineData(1, 2, 2, false)]
		[InlineData(4, 5, 5, false)]
		[InlineData(4, 0, 5, false)]
		public void PdbAgeCanBeHigherButDbiAgeMustBeTheModuleAge(int pdbAge, int dbiAge, int moduleAge, bool matches) {
			var pdb = CreatePdb((uint)pdbAge, (uint)dbiAge);
			Assert.Equal(matches, MatchesModule(pdb, CraftedWindowsPdb.Guid, (uint)moduleAge));
		}

		[Fact]
		public void PdbWithAnotherGuidIsNotUsed() {
			var pdb = CreatePdb(1, 1);
			Assert.True(MatchesModule(pdb, CraftedWindowsPdb.Guid, 1));
			Assert.False(MatchesModule(pdb, new Guid("11111111-2222-3333-4444-555555555556"), 1));
		}

		// There's no DBI age if the DBI stream is empty
		[Fact]
		public void EmptyDbiStreamHasNoAge() {
			var file = new WindowsPdbFile(CreatePdb(3, 1));
			file.Streams[WindowsPdbFile.DbiStream] = Array.Empty<byte>();
			var pdb = file.ToArray();
			Assert.True(MatchesModule(pdb, CraftedWindowsPdb.Guid, 2));
			Assert.False(MatchesModule(pdb, CraftedWindowsPdb.Guid, 4));
		}

		// A PDB that was changed after the build is read like any other PDB
		[Fact]
		public void PdbWithAHigherPdbAgeIsRead() {
			using (var module = CraftedWindowsPdb.LoadOneMethodModule(CreatePdb(CraftedWindowsPdb.Age + 1, CraftedWindowsPdb.Age)))
				Assert.Equal(CraftedWindowsPdb.OneMethodLine, CraftedWindowsPdb.GetOneMethodSequencePoint(module)!.StartLine);
		}
	}
}
