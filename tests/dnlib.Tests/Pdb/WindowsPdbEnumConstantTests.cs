// dnlib: See LICENSE.txt for more info

using System.Linq;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.TestUtils;
using dnlib.Tests.Writer;
using Xunit;
using static dnlib.Tests.Pdb.CraftedWindowsPdb;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// A Windows PDB stores an SByte or Byte constant, also of an enum, as a 16-bit number. The number can be too big for
	/// the type (an invalid PDB): the low 8 bits are used.
	/// </summary>
	public class WindowsPdbEnumConstantTests {
		// A S_MANCONSTANT record. A value less than 0x8000 is stored without a kind.
		static byte[] Constant(uint signatureToken, ushort value, string name) {
			var record = Concat(LittleEndian.GetBytes((ushort)0x112D), LittleEndian.GetBytes(signatureToken), LittleEndian.GetBytes(value), Encoding.ASCII.GetBytes(name + "\0"));
			return Concat(LittleEndian.GetBytes((ushort)record.Length), record);
		}

		static object? ReadConstant(bool isEnum, bool isSigned, ushort value) {
			var created = new CreatedModule();
			var corLibTypes = created.Module.CorLibTypes;
			TypeSig type = isSigned ? corLibTypes.SByte : corLibTypes.Byte;
			if (isEnum) {
				var enumType = new TypeDefUser("Ns", "Enum", corLibTypes.GetTypeRef("System", "Enum")) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed };
				enumType.Fields.Add(new FieldDefUser("value__", new FieldSig(type), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName));
				created.Module.Types.Add(enumType);
				type = new ValueTypeSig(enumType);
			}
			created.AddMethod("M1", OpCodes.Nop.ToInstruction(), OpCodes.Ret.ToInstruction());
			// The constant's type is a StandAloneSig row: an instruction that uses it, so it's written
			var other = created.AddMethod("M2", new Instruction(OpCodes.Calli, new StandAloneSigUser { Signature = new FieldSig(type) }), OpCodes.Ret.ToInstruction());
			other.Body!.KeepOldMaxStack = true;

			var strings = new Strings();
			var lines = OneMethodLines(strings);
			var pdb = Create(Encoding.ASCII.GetBytes("/names\0"), [new NamedStream(0, StringTableStream)], strings.ToTable(),
				Function(0x06000001, 0, 2, 4, Constant(0x11000001, value, "C")), lines);

			using var module = ModuleDefMD.Load(created.Write());
			module.LoadPdb(Read(pdb));
			var constant = CreatedModule.GetType(module).FindMethod("M1")!.Body!.PdbMethod!.Scope!.Constants.Single();
			Assert.Equal("C", constant.Name);
			Assert.Equal(isEnum ? "Ns.Enum" : isSigned ? "System.SByte" : "System.Byte", constant.Type!.FullName);
			return constant.Value;
		}

		[Theory]
		[InlineData(true, 5, 5)]
		[InlineData(false, 5, 5)]
		// Found by the fuzzer: an OverflowException in a checked build if it's an enum
		[InlineData(true, 200, -56)]
		[InlineData(true, 0x1234, 0x34)]
		[InlineData(false, 200, 200)]
		[InlineData(false, 0x1234, 0x34)]
		public void ValueThatIsTooBigIsTruncated(bool isSigned, int value, int expected) {
			object expectedValue = isSigned ? (sbyte)expected : (byte)expected;

			Assert.Equal(expectedValue, ReadConstant(isEnum: true, isSigned, (ushort)value));
			Assert.Equal(expectedValue, ReadConstant(isEnum: false, isSigned, (ushort)value));
		}
	}
}
