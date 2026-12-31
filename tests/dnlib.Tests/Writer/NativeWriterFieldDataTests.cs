// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.PE;
using dnlib.TestUtils;
using dnlib.Tests.IO;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// <see cref="NativeModuleWriter"/> keeps the data of the fields where it was since native code can use it. If a field
	/// gets a new <see cref="FieldDef.InitialValue"/> that isn't bigger, it's written over the old value, else to a new address.
	/// It was ignored.
	/// </summary>
	public class NativeWriterFieldDataTests {
		// SharedA and SharedB have the same data. The data without "cil" is writable, and PartOfVariable is a part of Variable.
		const string Source = @"
.assembly extern mscorlib { .publickeytoken = (B7 7A 5C 56 19 34 E0 89) .ver 4:0:0:0 }
.assembly FieldData { }
.module FieldData.dll
.class public explicit sealed Size8 extends [mscorlib]System.ValueType { .pack 1 .size 8 }
.class public explicit sealed Bytes8 extends [mscorlib]System.ValueType { .pack 1 .size 8 }
.class public abstract sealed C extends [mscorlib]System.Object {
	.field public static int32 First at D1
	.field public static valuetype Size8 Middle at D2
	.field public static int32 Last at D3
	.field public static valuetype Size8 SharedA at D4
	.field public static valuetype Size8 SharedB at D4
	.field public static valuetype Bytes8 Unaligned at D6
	.field public static int64 Variable at D5
	.field public static int32 PartOfVariable at D5
	.field public static int64 OwnVariable at D7
	.field public static int32 AfterOwnVariable at D8
}
.data cil D1 = int32(0x11111111)
.data cil D2 = int64(0x2222222222222222)
.data cil D3 = int32(0x33333333)
.data cil D4 = int64(0x4444444444444444)
.data cil PAD = int8(1)
.data cil D6 = int64(0x6666666666666666)
.data D5 = int64(0x5555555555555555)
.data D7 = int64(0x7777777777777777)
.data D8 = int32(0x08080808)";
		static readonly Lazy<byte[]> image = new(() => IlAssembler.Assemble(Source).Image);

		sealed class LogCollector : ILogger {
			public readonly List<string> Messages = [];
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) =>
				Messages.Add(loggerEvent + ": " + string.Format(CultureInfo.InvariantCulture, format, args));
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent > LoggerEvent.Warning;
		}

		static FieldDef GetField(ModuleDef module, string name) => module.Find("C", isReflectionName: true)!.FindField(name)!;

		static byte[] NativeWrite(ModuleDefMD module, bool optimizeImageSize, ILogger? logger = null) {
			var stream = new MemoryStream();
			module.NativeWrite(stream, new(module, optimizeImageSize) { Logger = logger });
			return stream.ToArray();
		}

		static (string, string, uint)[] GetFields(byte[] image) {
			using var module = ModuleDefMD.Load(image);
			return [.. module.Find("C", isReflectionName: true)!.Fields.Select(a => (a.Name.String, BitConverter.ToString(a.InitialValue!), (uint)a.RVA))];
		}

		// Changes the initial value of one field and returns the names of the fields with another value or RVA
		static void Change(string fieldName, byte[] newValue, bool optimizeImageSize, out string changedValues, out string changedRvas, Action<ModuleDefMD>? change = null, bool useReadValue = false) {
			byte[] written;
			using (var module = ModuleDefMD.Load(image.Value)) {
				change?.Invoke(module);
				var field = GetField(module, fieldName);
				if (useReadValue)
					newValue.CopyTo(field.InitialValue!, 0);
				else
					field.InitialValue = newValue;
				written = NativeWrite(module, optimizeImageSize);
			}
			var before = GetFields(image.Value);
			var after = GetFields(written);
			Assert.Equal(BitConverter.ToString(newValue), after.Single(a => a.Item1 == fieldName).Item2);
			changedValues = string.Join(",", before.Where((a, i) => a.Item2 != after[i].Item2).Select(a => a.Item1));
			changedRvas = string.Join(",", before.Where((a, i) => a.Item3 != after[i].Item3).Select(a => a.Item1));
		}

		[Theory]
		[InlineData(false, false)]
		[InlineData(false, true)]
		[InlineData(true, false)]
		[InlineData(true, true)]
		public void ValueWithTheSameSizeIsWrittenOverTheOldValue(bool useReadValue, bool optimizeImageSize) {
			Change("Middle", [1, 2, 3, 4, 5, 6, 7, 8], optimizeImageSize, out var changedValues, out var changedRvas, useReadValue: useReadValue);

			Assert.Equal("Middle", changedValues);
			Assert.Equal("", changedRvas);
		}

		static byte[] CreateValue(int size) => [.. Enumerable.Range(1, size).Select(a => (byte)a)];

		static void SetSize(ModuleDefMD module, string typeName, int size) =>
			module.Find(typeName, isReflectionName: true)!.ClassLayout!.ClassSize = (uint)size;

		[Theory]
		[InlineData(4, false)]
		[InlineData(4, true)]
		[InlineData(7, true)]
		public void SmallerValueIsWrittenOverTheOldValue(int size, bool optimizeImageSize) {
			byte[] written;
			using (var module = ModuleDefMD.Load(image.Value)) {
				SetSize(module, "Size8", size);
				GetField(module, "Middle").InitialValue = CreateValue(size);
				written = NativeWrite(module, optimizeImageSize);
			}

			using var original = ModuleDefMD.Load(image.Value);
			using var writtenModule = ModuleDefMD.Load(written);
			var field = GetField(writtenModule, "Middle");
			Assert.Equal(GetField(original, "Middle").RVA, field.RVA);
			Assert.Equal(CreateValue(size), field.InitialValue);
			// The rest of the old value is gone, the next field isn't changed
			Assert.Equal([.. CreateValue(size), .. new byte[8 - size]], writtenModule.ReadDataAt(field.RVA, 8)!);
			Assert.Equal(new byte[] { 0x33, 0x33, 0x33, 0x33 }, GetField(writtenModule, "Last").InitialValue);
		}

		[Theory, InlineData(false), InlineData(true)]
		public void BiggerValueGetsANewRva(bool optimizeImageSize) {
			Change("Middle", CreateValue(12), optimizeImageSize, out var changedValues, out var changedRvas, module => {
				// SharedA and SharedB have the same type
				GetField(module, "Middle").FieldSig = new FieldSig(new ValueTypeSig(module.Find("Bytes8", isReflectionName: true)));
				SetSize(module, "Bytes8", 12);
				GetField(module, "Unaligned").FieldSig = new FieldSig(module.CorLibTypes.Int64);
			});

			Assert.Equal("Middle", changedValues);
			Assert.Contains("Middle", changedRvas.Split(','));
			Assert.DoesNotContain("Last", changedRvas.Split(','));
		}

		[Theory]
		[InlineData("SharedA", 8)]
		[InlineData("SharedA", 4)]
		[InlineData("Variable", 8)]
		[InlineData("Variable", 4)]
		public void DataOfAnotherFieldIsNotChanged(string fieldName, int size) {
			Change(fieldName, CreateValue(size), optimizeImageSize: true, out var changedValues, out var changedRvas,
				module => {
					if (size == 4)
						GetField(module, fieldName).FieldSig = new FieldSig(module.CorLibTypes.Int32);
				});

			Assert.Equal(fieldName, changedValues);
			Assert.Equal(fieldName, changedRvas);
		}

		[Theory]
		[InlineData(8, false)]
		[InlineData(8, true)]
		[InlineData(4, false)]
		[InlineData(4, true)]
		public void WritableDataIsWrittenOverTheOldValue(int size, bool optimizeImageSize) {
			Change("OwnVariable", CreateValue(size), optimizeImageSize, out var changedValues, out var changedRvas,
				module => {
					if (size == 4)
						GetField(module, "OwnVariable").FieldSig = new FieldSig(module.CorLibTypes.Int32);
				});

			Assert.Equal("OwnVariable", changedValues);
			Assert.Equal("", changedRvas);
		}

		[Fact]
		public void NewWritableDataIsWritable() {
			byte[] written;
			using (var module = ModuleDefMD.Load(image.Value)) {
				GetField(module, "Variable").InitialValue = CreateValue(8);
				written = NativeWrite(module, optimizeImageSize: true);
			}
			using var writtenModule = ModuleDefMD.Load(written);
			var section = ((dnlib.PE.PEImage)writtenModule.Metadata.PEImage).ToImageSectionHeader(GetField(writtenModule, "Variable").RVA)!;
			Assert.NotEqual(0U, section.Characteristics & 0x80000000);
		}

		// The old address was only aligned for the old type. It's unaligned if the new type has 8-byte elements, eg. the data
		// of a ReadOnlySpan<long>.
		[Theory]
		[InlineData(false, false)]
		[InlineData(false, true)]
		[InlineData(true, false)]
		[InlineData(true, true)]
		public void ValueThatNeedsABiggerAlignmentGetsANewRva(bool changePackingSize, bool sameValue) {
			using (var module = ModuleDefMD.Load(image.Value))
				Assert.NotEqual(0U, (uint)GetField(module, "Unaligned").RVA & 7);
			byte[] value = sameValue ? [0x66, 0x66, 0x66, 0x66, 0x66, 0x66, 0x66, 0x66] : CreateValue(8);

			// The same type: the old alignment is enough
			Change("Unaligned", value, optimizeImageSize: true, out var changedValues, out var changedRvas);
			Assert.Equal(sameValue ? "" : "Unaligned", changedValues);
			Assert.Equal("", changedRvas);

			Change("Unaligned", value, optimizeImageSize: true, out changedValues, out changedRvas, module => {
				if (changePackingSize)
					module.Find("Bytes8", isReflectionName: true)!.ClassLayout!.PackingSize = 8;
				else
					GetField(module, "Unaligned").FieldSig = new FieldSig(module.CorLibTypes.Int64);
			});
			Assert.Equal(sameValue ? "" : "Unaligned", changedValues);
			Assert.Equal("Unaligned", changedRvas);
		}

		[Theory]
		[InlineData(1, 8U)]
		[InlineData(16, 16U)]
		[InlineData(64, 64U)]
		public void NewRvasHaveTheSameAlignmentInBothWriters(int packingSize, uint expectedAlignment) {
			foreach (bool nativeWriter in new[] { false, true }) {
				using var module = ModuleDefMD.Load(image.Value);
				var type = module.Find("Bytes8", isReflectionName: true)!;
				type.ClassLayout!.PackingSize = (ushort)packingSize;
				// More than one field: one of them could be aligned by accident
				for (int i = 0; i < 5; i++) {
					module.Find("C", isReflectionName: true)!.Fields.Add(new FieldDefUser("New" + i.ToString(CultureInfo.InvariantCulture),
						new FieldSig(new ValueTypeSig(type)), FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.HasFieldRVA) {
						InitialValue = [(byte)i, 2, 3, 4, 5, 6, 7, 8],
					});
				}
				var stream = new MemoryStream();
				if (nativeWriter)
					module.NativeWrite(stream);
				else
					module.Write(stream);
				Assert.All(GetFields(stream.ToArray()).Where(a => a.Item1.StartsWith("New", StringComparison.Ordinal)), a => Assert.Equal(0U, a.Item3 & (expectedAlignment - 1)));
			}
		}

		// Write() throws. The old value was always kept here.
		[Fact]
		public void RemovedValueIsAWarning() {
			using var module = ModuleDefMD.Load(image.Value);
			GetField(module, "Middle").InitialValue = null;
			var logger = new LogCollector();
			var written = NativeWrite(module, optimizeImageSize: true, logger);
			Assert.StartsWith("Warning: ", Assert.Single(logger.Messages), StringComparison.Ordinal);
			Assert.Equal(GetFields(image.Value), GetFields(written));

			GetField(module, "Middle").HasFieldRVA = false;
			using var writtenModule = ModuleDefMD.Load(NativeWrite(module, optimizeImageSize: true));
			Assert.Equal(module.TablesStream.FieldRVATable.Rows - 1, writtenModule.TablesStream.FieldRVATable.Rows);
		}

		[Theory]
		[InlineData(5)]
		// The runtime ignores the extra bytes
		[InlineData(12)]
		public void ValueWithAnotherSizeThanTheType(int size) {
			using var module = ModuleDefMD.Load(image.Value);
			GetField(module, "Middle").InitialValue = CreateValue(size);
			var logger = new LogCollector();
			using var written = ModuleDefMD.Load(NativeWrite(module, optimizeImageSize: true, logger));

			Assert.StartsWith("Warning: ", Assert.Single(logger.Messages), StringComparison.Ordinal);
			Assert.Equal(CreateValue(size), written.ReadDataAt(GetField(written, "Middle").RVA, size));
			Assert.Equal(new byte[] { 0x33, 0x33, 0x33, 0x33 }, GetField(written, "Last").InitialValue);
		}

		[Fact]
		public void ReadingOrSettingTheSameValueChangesNothing() {
			byte[] written;
			using (var module = ModuleDefMD.Load(image.Value)) {
				foreach (var field in module.Find("C", isReflectionName: true)!.Fields)
					field.InitialValue = (byte[])field.InitialValue!.Clone();
				var logger = new LogCollector();
				written = NativeWrite(module, optimizeImageSize: true, logger);
				Assert.Empty(logger.Messages);
			}
			Assert.Equal(GetFields(image.Value), GetFields(written));
		}

		[Fact]
		public void NewAddressIsAWarningIfThereIsNativeCode() {
			using var module = ModuleDefMD.Load(Fixtures.Fixtures.Exports.Image);
			Assert.False(module.IsILOnly);
			var field = module.Find("Exports.Functions", isReflectionName: true)!.FindField("Data")!;
			var logger = new LogCollector();

			field.InitialValue = [1, 2, 3, 4, 5, 6, 7, 8];
			NativeWrite(module, optimizeImageSize: true, logger);
			Assert.Empty(logger.Messages);

			field.FieldSig = new FieldSig(new ValueTypeSig(new TypeDefUser("Size16", module.CorLibTypes.GetTypeRef("System", "ValueType")) {
				Attributes = TypeAttributes.ExplicitLayout | TypeAttributes.Sealed,
				ClassLayout = new ClassLayoutUser(1, 16),
			}));
			module.Types.Add(((ValueTypeSig)field.FieldSig.Type).TypeDef!);
			field.InitialValue = CreateValue(16);
			NativeWrite(module, optimizeImageSize: true, logger);
			Assert.Contains("Native code still uses the old address", Assert.Single(logger.Messages), StringComparison.Ordinal);
		}

		// The RVA of a new field is used, but it's not the address of the initial value
		[Fact]
		public void NewFieldWithAnRvaAndAnotherValueIsAWarning() {
			using var module = ModuleDefMD.Load(image.Value);
			var field = new FieldDefUser("New", new FieldSig(module.CorLibTypes.Int32), FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.HasFieldRVA) {
				RVA = GetField(module, "Last").RVA,
				InitialValue = [0x33, 0x33, 0x33, 0x33],
			};
			module.Find("C", isReflectionName: true)!.Fields.Add(field);
			var logger = new LogCollector();
			NativeWrite(module, optimizeImageSize: true, logger);
			Assert.Empty(logger.Messages);

			field.InitialValue = [1, 2, 3, 4];
			NativeWrite(module, optimizeImageSize: true, logger);
			Assert.Contains("Set its RVA to 0", Assert.Single(logger.Messages), StringComparison.Ordinal);
		}

		// The field is a new view of the old data: the bytes that aren't a part of the field anymore are still used by native code
		[Theory]
		[InlineData(false, false, false)]
		[InlineData(false, false, true)]
		[InlineData(true, false, false)]
		[InlineData(true, false, true)]
		// It's read when the type is smaller, and then the type is changed back
		[InlineData(true, true, false)]
		public void DataIsKeptIfOnlyTheTypeIsChanged(bool readValue, bool restoreType, bool optimizeImageSize) {
			foreach (var fieldName in new[] { "Middle", "OwnVariable", "Unaligned" }) {
				using var module = ModuleDefMD.Load(image.Value);
				var field = GetField(module, fieldName);
				var originalSig = field.FieldSig;
				var expected = module.ReadDataAt(field.RVA, 8);
				// Int64 also needs a bigger alignment than Unaligned has
				field.FieldSig = new FieldSig(fieldName == "Unaligned" ? module.CorLibTypes.Int64 : module.CorLibTypes.Byte);
				if (readValue)
					Assert.Equal(expected!.Take(fieldName == "Unaligned" ? 8 : 1), field.InitialValue);
				if (restoreType)
					field.FieldSig = originalSig;
				var logger = new LogCollector();
				using var written = ModuleDefMD.Load(NativeWrite(module, optimizeImageSize, logger));

				Assert.Empty(logger.Messages);
				Assert.Equal(field.RVA, GetField(written, fieldName).RVA);
				Assert.Equal(expected, written.ReadDataAt(field.RVA, 8));
			}
		}

		[Fact]
		public void BytesThatTheUserRemovedAreZero() {
			using var module = ModuleDefMD.Load(image.Value);
			var field = GetField(module, "Middle");
			field.InitialValue = [0x22, 0x22, 0x22];
			using var written = ModuleDefMD.Load(NativeWrite(module, optimizeImageSize: true, new LogCollector()));

			Assert.Equal(new byte[] { 0x22, 0x22, 0x22, 0, 0, 0, 0, 0 }, written.ReadDataAt(field.RVA, 8));
		}

		[Fact]
		public void DataOfAnotherFieldWithAnRvaOfTheUserIsNotChanged() {
			using var module = ModuleDefMD.Load(image.Value);
			var rva = GetField(module, "Middle").RVA;
			GetField(module, "Last").RVA = rva;
			GetField(module, "Middle").InitialValue = CreateValue(8);
			using var written = ModuleDefMD.Load(NativeWrite(module, optimizeImageSize: true));

			Assert.Equal(CreateValue(8), GetField(written, "Middle").InitialValue);
			Assert.Equal(rva, GetField(written, "Last").RVA);
			Assert.Equal(new byte[] { 0x22, 0x22, 0x22, 0x22 }, GetField(written, "Last").InitialValue);
		}

		[Fact]
		public void NewValueOfAVTableSlotIsAWarning() {
			using var module = ModuleDefMD.Load(IlAssembler.Assemble(@"
.assembly extern mscorlib { }
.assembly Slot { }
.module Slot.dll
.corflags 0x00000002
.vtfixup [1] int32 fromunmanaged at VT
.data VT = int32(0)
.class public abstract sealed C extends [mscorlib]System.Object {
	.field public static int32 Slot at VT
	.method public static void M() cil managed { .vtentry 1 : 1 ret }
}").Image);
			var logger = new LogCollector();
			NativeWrite(module, optimizeImageSize: true, logger);
			Assert.Empty(logger.Messages);

			GetField(module, "Slot").InitialValue = [1, 2, 3, 4];
			using var written = ModuleDefMD.Load(NativeWrite(module, optimizeImageSize: true, logger));
			Assert.Contains("overwritten by a vtable", Assert.Single(logger.Messages), StringComparison.Ordinal);
			Assert.Equal("M", Assert.Single(written.VTableFixups!.VTables[0].Methods)!.Name);
		}

		// The initial value that was read can have more bytes than the field (.NET Framework can use a bigger size)
		[Theory, InlineData(false), InlineData(true)]
		public void ExtraBytesAfterTheValueAreNotWritten(bool changeExtraBytes) {
			using var module = ModuleDefMD.Load(image.Value);
			var field = GetField(module, "OwnVariable");
			var value = module.ReadDataAt(field.RVA, 10)!;
			value[0] = 1;
			if (changeExtraBytes)
				value[9] ^= 0xFF;
			field.InitialValue = value;
			using var written = ModuleDefMD.Load(NativeWrite(module, optimizeImageSize: true));

			Assert.Equal(!changeExtraBytes, field.RVA == GetField(written, "OwnVariable").RVA);
			Assert.Equal(value, written.ReadDataAt(GetField(written, "OwnVariable").RVA, 10)!);
			Assert.Equal(GetField(module, "AfterOwnVariable").InitialValue, GetField(written, "AfterOwnVariable").InitialValue);
		}

		sealed class StopWritingException : Exception {
		}

		// The old value would be too big for an array: it was an OverflowException or an OutOfMemoryException
		[Theory]
		[InlineData(0x7FFFFFC8U)]
		[InlineData(0xA0000000U)]
		public void NewValueOfAFieldWithMoreThan2GBOfDataGetsANewRva(uint size) {
			const uint rva = 0x100000, offset = 0x10000;
			var created = new CreatedModule();
			var type = new TypeDefUser("S", created.Module.CorLibTypes.GetTypeRef("System", "ValueType")) {
				Attributes = TypeAttributes.ExplicitLayout | TypeAttributes.Sealed,
				ClassLayout = new ClassLayoutUser(1, 4),
			};
			created.Module.Types.Add(type);
			var field = created.AddField("Field", new ValueTypeSig(type));
			field.Attributes |= FieldAttributes.HasFieldRVA;
			field.InitialValue = [1, 2, 3, 4];
			var image = created.Write();
			using (var module = ModuleDefMD.Load(image)) {
				var tables = module.TablesStream;
				LittleEndian.GetBytes(rva).CopyTo(image, (int)tables.FieldRVATable.StartOffset);
				LittleEndian.GetBytes(size).CopyTo(image, (int)tables.ClassLayoutTable.StartOffset + 2);
				// One more section that only has the data
				var peImage = module.Metadata.PEImage;
				int header = (int)peImage.ImageSectionHeaders[peImage.ImageSectionHeaders.Count - 1].EndOffset;
				image[(int)peImage.ImageNTHeaders.FileHeader.StartOffset + 2]++;
				image[header] = (byte)'x';
				LittleEndian.GetBytes(size).CopyTo(image, header + 8);
				LittleEndian.GetBytes(rva).CopyTo(image, header + 12);
				LittleEndian.GetBytes(size).CopyTo(image, header + 16);
				LittleEndian.GetBytes(offset).CopyTo(image, header + 20);
				LittleEndian.GetBytes(0xC0000040).CopyTo(image, header + 36);
			}

			using var hugeModule = ModuleDefMD.Load(new PEImage(new HugeDataReaderFactory(offset + size, 0, (0, image)), ImageLayout.File, verify: true));
			var hugeField = CreatedModule.GetType(hugeModule).FindField("Field")!;
			Assert.Equal((rva, size), ((uint)hugeField.RVA, hugeField.GetFieldSize()));
			hugeField.InitialValue = [5, 6, 7, 8];
			var options = new NativeModuleWriterOptions(hugeModule, optimizeImageSize: true);
			int updatedFields = -1;
			options.WriterEvent += (_, e) => {
				if (e.Event == ModuleWriterEvent.MDEndCreateTables) {
					updatedFields = e.Writer.Metadata.UpdatedFieldData.Count;
					// It would write more than 2 GB
					throw new StopWritingException();
				}
			};
			Assert.Throws<StopWritingException>(() => hugeModule.NativeWrite(new MemoryStream(), options));
			Assert.Equal(0, updatedFields);
		}

		[Theory]
		[InlineData(8)]
		[InlineData(12)]
		public void NewValueWithoutTheFlagIsOneWarning(int size) {
			using var module = ModuleDefMD.Load(image.Value);
			var field = GetField(module, "Middle");
			field.InitialValue = CreateValue(size);
			field.HasFieldRVA = false;
			var logger = new LogCollector();
			NativeWrite(module, optimizeImageSize: true, logger);

			Assert.Single(logger.Messages, a => a.Contains("HasFieldRVA", StringComparison.Ordinal));
			// The value is too big for the type
			Assert.Equal(size == 8 ? 1 : 2, logger.Messages.Count);
		}
	}
}
