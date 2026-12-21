// dnlib: See LICENSE.txt for more info

using System;
using System.Linq;
using System.Text;
using dnlib.TestUtils;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb.Managed;
using dnlib.Tests.Writer;
using Xunit;
using static dnlib.Tests.Pdb.CraftedWindowsPdb;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The DBI stream of a Windows PDB has a header with the sizes of six substreams. An optional debug header
	/// follows the substreams: an array of stream indexes, index 6 is the token map stream (the token of a method
	/// in the PDB is the index in the map of the method's real row).
	/// </summary>
	public class WindowsPdbTokenMapTests {
		const int TokenMapStream = 6;
		// Offsets in the DBI header of the sizes of the substreams that follow the module info substream: section
		// contributions, section map, file info, type server map and EC info
		static readonly int[] SubstreamSizeOffsets = new[] { 28, 32, 36, 40, 52 };
		const int DebugHeaderSizeOffset = 48;

		// Two methods (tokens 0x06000001 and 0x06000002, both 'nop; ret'). The first one is at line 1 and the
		// second one at line 1000. The token map swaps them. The substreams after the module info are empty but
		// get the sizes 'substreamSizes'.
		static byte[] CreatePdb(params uint[] substreamSizes) {
			var strings = new Strings();
			uint id = strings.Add("a.cs");
			var function1 = Function(0x06000001, 0, 2, 4);
			var function2 = Function(0x06000002, 0x10, 2, 4 + function1.Length);
			var lines = Concat(FileInfo(new[] { id }), Lines(0, 2, new[] { (0U, 0U, 1U) }), Lines(0x10, 2, new[] { (0U, 0U, 1000U) }));
			var map = Concat(LittleEndian.GetBytes(0), LittleEndian.GetBytes(2), LittleEndian.GetBytes(1));
			var names = new[] { new CraftedWindowsPdb.NamedStream(0, StringTableStream) };
			var pdb = Create(Encoding.ASCII.GetBytes("/names\0"), names, strings.ToTable(), Concat(function1, function2), lines, map);

			var file = new WindowsPdbFile(pdb);
			var debugHeader = Enumerable.Repeat((byte)0xFF, 11 * 2).ToArray();
			WindowsPdbFile.WriteUInt16(debugHeader, 6 * 2, TokenMapStream);
			var dbi = Concat(file.Streams[WindowsPdbFile.DbiStream]!, debugHeader);
			WindowsPdbFile.WriteUInt32(dbi, DebugHeaderSizeOffset, (uint)debugHeader.Length);
			Assert.Equal(SubstreamSizeOffsets.Length, substreamSizes.Length);
			for (int i = 0; i < substreamSizes.Length; i++)
				WindowsPdbFile.WriteUInt32(dbi, SubstreamSizeOffsets[i], substreamSizes[i]);
			file.Streams[WindowsPdbFile.DbiStream] = dbi;
			return file.ToArray();
		}

		static int GetLine(ModuleDef module, string name) {
			var body = CreatedModule.GetType(module).FindMethod(name)!.Body!;
			return body.GetSequencePoint(body.Instructions[0])!.StartLine;
		}

		[Fact]
		public void TokenMapStreamOfTheDebugHeaderIsUsed() {
			var created = new CreatedModule();
			created.AddMethod("M1", OpCodes.Nop.ToInstruction(), OpCodes.Ret.ToInstruction());
			created.AddMethod("M2", OpCodes.Nop.ToInstruction(), OpCodes.Ret.ToInstruction());
			using (var module = ModuleDefMD.Load(created.Write())) {
				module.LoadPdb(Read(CreatePdb(0, 0, 0, 0, 0)));
				Assert.Equal(1000, GetLine(module, "M1"));
				Assert.Equal(1, GetLine(module, "M2"));
			}
		}

		// The sum of the sizes is 0x2_0000_0000: the 32-bit sum is 0, the offset of the debug header if all
		// substreams were empty. The debug header is not there, the substreams don't fit in the stream.
		[Fact]
		public void SubstreamSizesWhoseSumIsBiggerThan32BitsAreInvalid() {
			var pdb = CreatePdb(0x7FFFFFFF, 0x7FFFFFFF, 0x7FFFFFFF, 0x7FFFFFFF, 4);
			Assert.Throws<PdbException>(() => Read(pdb));
		}
	}
}
