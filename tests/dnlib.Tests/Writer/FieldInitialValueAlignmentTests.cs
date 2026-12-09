// dnlib: See LICENSE.txt for more info

using System.Linq;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// The initial value of a field is aligned to the packing size of the field's type, at most 128. The CLR
	/// (.NET 10 and .NET Framework 4.8) loads a sequential or explicit layout type only if its packing size is 0
	/// or a power of two up to 128, but it loads an auto layout type with any packing size (it ignores it), so
	/// a file can have a packing size up to 0xFFFF that must not make the write fail.
	/// </summary>
	public class FieldInitialValueAlignmentTests {
		static ModuleDefMD WriteFieldOfTypeWithPackingSize(TypeAttributes layout, ushort packingSize) {
			var created = new CreatedModule();
			var module = created.Module;
			var dataType = new TypeDefUser("Ns", "Data", module.CorLibTypes.GetTypeRef("System", "ValueType")) {
				Attributes = layout | TypeAttributes.Sealed,
				ClassLayout = new ClassLayoutUser(packingSize, 4),
			};
			module.Types.Add(dataType);
			dataType.Fields.Add(new FieldDefUser("x", new FieldSig(module.CorLibTypes.Int32), FieldAttributes.Public) {
				FieldOffset = layout == TypeAttributes.ExplicitLayout ? 0 : null,
			});
			// One small field first so the data of the second field doesn't start at an aligned offset by chance
			var first = created.AddField("First", new ValueTypeSig(dataType));
			first.InitialValue = new byte[] { 1, 2, 3, 4 };
			first.Attributes |= FieldAttributes.HasFieldRVA;
			var field = created.AddField("Field", new ValueTypeSig(dataType));
			field.InitialValue = new byte[] { 5, 6, 7, 8 };
			field.Attributes |= FieldAttributes.HasFieldRVA;
			return created.WriteAndRead();
		}

		[Theory]
		// Packing sizes the CLR loads in every layout
		[InlineData(TypeAttributes.SequentialLayout, 0, 8)]
		[InlineData(TypeAttributes.SequentialLayout, 1, 8)]
		[InlineData(TypeAttributes.SequentialLayout, 16, 16)]
		[InlineData(TypeAttributes.ExplicitLayout, 64, 64)]
		[InlineData(TypeAttributes.SequentialLayout, 128, 128)]
		// The CLR loads them only in an auto layout type
		[InlineData(TypeAttributes.AutoLayout, 3, 8)]
		[InlineData(TypeAttributes.AutoLayout, 100, 128)]
		[InlineData(TypeAttributes.AutoLayout, 129, 128)]
		[InlineData(TypeAttributes.AutoLayout, 0x400, 128)]
		[InlineData(TypeAttributes.AutoLayout, 0x8001, 128)]
		[InlineData(TypeAttributes.AutoLayout, 0xFFFF, 128)]
		// Invalid in a sequential or explicit layout type, but they're written too
		[InlineData(TypeAttributes.SequentialLayout, 0x400, 128)]
		[InlineData(TypeAttributes.ExplicitLayout, 0xFFFF, 128)]
		public void DataIsAlignedToThePackingSizeButAtMost128(TypeAttributes layout, ushort packingSize, uint expectedAlignment) {
			using var module = WriteFieldOfTypeWithPackingSize(layout, packingSize);
			var fields = CreatedModule.GetType(module).Fields;
			Assert.Equal(new byte[] { 1, 2, 3, 4 }, fields.Single(f => f.Name == "First").InitialValue);
			var field = fields.Single(f => f.Name == "Field");
			Assert.Equal(new byte[] { 5, 6, 7, 8 }, field.InitialValue);
			Assert.Equal(0U, (uint)field.RVA % expectedAlignment);
			Assert.Equal(packingSize, module.Find("Ns.Data", isReflectionName: true)!.ClassLayout!.PackingSize);
		}
	}
}
