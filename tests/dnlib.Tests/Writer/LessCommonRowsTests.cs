// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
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
			var file = Assert.IsType<FileDef>(module.ManagedEntryPoint, exactMatch: false);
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
			read.InitialValue = [1, 2, 3, 4];
			stream = new MemoryStream();
			module.Write(stream);
			Assert.NotEqual(0U, GetFieldRva(stream.ToArray()));
			using var written = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(new byte[] { 1, 2, 3, 4 }, CreatedModule.GetType(written).FindField("__ImageBase")!.InitialValue);
		}

		// Fixed in this commit (test utilities): the round trip checks compared the value of a field at RVA 0 (the
		// headers of the file), but a written file has other headers. A pure C++/CLI assembly of .NET Framework
		// (Framework64\v4.0.30319) has such an __ImageBase field: the weekly framework round trip tests failed.
		[Fact]
		public void AFieldAtRva0OfAFileWithOtherHeadersSurvivesARoundTrip() {
			var created = new CreatedModule();
			var field = created.AddField("__ImageBase", created.Module.CorLibTypes.Int32);
			field.HasFieldRVA = true;
			var image = created.Write();
			// Other headers than the ones dnlib writes (e_cblp of the DOS header)
			image[3] = 0x01;
			using (var module = ModuleDefMD.Load(image))
				Assert.Equal(new byte[] { (byte)'M', (byte)'Z', 0x90, 0x01 }, CreatedModule.GetType(module).FindField("__ImageBase")!.InitialValue);

			RoundTrip.CheckWithPreservedMetadata(image);
			RoundTrip.CheckWithNewMetadata(image);
		}

		// Fixed in this commit: a field that was read with HasFieldRVA and without a FieldRVA row (the runtime doesn't
		// load the type of such a static field) got a FieldRVA row with RVA 0 when it was written (the runtime loads
		// the type then, the field's value is the headers)
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void AReadFieldWithoutAFieldRvaRowGetsNoRow(bool nativeWrite) {
			var created = new CreatedModule();
			created.AddField("NoRow", created.Module.CorLibTypes.Int32);
			var image = created.Write();
			// Set HasFieldRVA in the Field row: there's no FieldRVA row
			using (var original = ModuleDefMD.Load(image)) {
				var table = original.TablesStream.FieldTable;
				uint rid = CreatedModule.GetType(original).FindField("NoRow")!.Rid;
				int offset = (int)table.StartOffset + (int)((rid - 1) * table.RowSize);
				image[offset + 1] |= (byte)((int)dnlib.DotNet.FieldAttributes.HasFieldRVA >> 8);
			}

			using var module = ModuleDefMD.Load(image);
			var field = CreatedModule.GetType(module).FindField("NoRow")!;
			Assert.True(field.HasFieldRVA);
			Assert.Equal((dnlib.PE.RVA)0, field.RVA);
			Assert.Null(field.InitialValue);
			var stream = new MemoryStream();
			if (nativeWrite)
				module.NativeWrite(stream);
			else
				module.Write(stream);

			using var written = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(0U, written.TablesStream.FieldRVATable.Rows);
			var writtenField = CreatedModule.GetType(written).FindField("NoRow")!;
			Assert.True(writtenField.HasFieldRVA);
			Assert.Null(writtenField.InitialValue);
		}

		// The data of a read field whose type has no known size (a struct with a field of a type that can't be resolved)
		// can't be read, so InitialValue is null. The writer copies all data up to the next known address: without the
		// FieldRVA row, the runtime wouldn't load the type. .NET Framework's reference assembly ISymWrapper.dll has such
		// fields. The native writer keeps the RVA and the data.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void TheDataOfAReadFieldWhoseSizeIsNotKnownIsWritten(bool nativeWrite) {
			var created = new CreatedModule();
			var module = created.Module;
			var dataType = new TypeDefUser("Ns", "Data", module.CorLibTypes.GetTypeRef("System", "ValueType")) {
				Attributes = TypeAttributes.SequentialLayout | TypeAttributes.Sealed,
			};
			module.Types.Add(dataType);
			dataType.Fields.Add(new FieldDefUser("x", new FieldSig(module.CorLibTypes.Int32), FieldAttributes.Public));
			dataType.Fields.Add(new FieldDefUser("y", new FieldSig(new ValueTypeSig(new TypeRefUser(module, "Ns", "Missing", new AssemblyRefUser("Missing")))), FieldAttributes.Public));
			var field = created.AddField("Field", new ValueTypeSig(dataType));
			field.InitialValue = [1, 2, 3, 4, 5, 6, 7, 8];
			field.HasFieldRVA = true;
			// The next known address
			var nextField = created.AddField("NextField", module.CorLibTypes.Int64);
			nextField.InitialValue = [9, 10, 11, 12, 13, 14, 15, 16];
			nextField.HasFieldRVA = true;
			var original = new MemoryStream();
			module.Write(original);

			using var read = ModuleDefMD.Load(original.ToArray());
			var readField = CreatedModule.GetType(read).FindField("Field")!;
			Assert.NotEqual((dnlib.PE.RVA)0, readField.RVA);
			Assert.Null(readField.InitialValue);
			var stream = new MemoryStream();
			if (nativeWrite) {
				read.NativeWrite(stream);
				using var written = ModuleDefMD.Load(stream.ToArray());
				var writtenField = CreatedModule.GetType(written).FindField("Field")!;
				Assert.Equal(readField.RVA, writtenField.RVA);
				Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, written.Metadata.PEImage.CreateReader(writtenField.RVA).ReadBytes(8));
			}
			else {
				var logger = new CollectingLogger();
				read.Write(stream, new ModuleWriterOptions(read) { Logger = logger });
				Assert.Contains("the size of its type is unknown", Assert.Single(logger.Messages), StringComparison.Ordinal);
				using var written = ModuleDefMD.Load(stream.ToArray());
				var type = CreatedModule.GetType(written);
				Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, written.ReadDataAt(type.FindField("Field")!.RVA, 8));
				Assert.Equal(nextField.InitialValue, type.FindField("NextField")!.InitialValue);
				Assert.Equal((uint)original.Length, (uint)stream.Length);

				// There's no data
				var patcher = new MetadataPatcher(original.ToArray());
				patcher.SetCell(dnlib.DotNet.MD.Table.FieldRVA, 1, "RVA", 0x7FFFFFFF);
				using var invalid = ModuleDefMD.Load(patcher.ToArray());
				VerifyFieldIsWrittenWithoutAnRva(invalid);

				// The user removed the data
				var other = new CreatedModule();
				foreach (var name in new[] { "Field", "NextField" }) {
					var otherField = other.AddField(name, other.Module.CorLibTypes.Int32);
					otherField.HasFieldRVA = true;
					otherField.InitialValue = [1, 2, 3, 4];
				}
				using var otherModule = other.WriteAndRead();
				CreatedModule.GetType(otherModule).FindField("Field")!.InitialValue = null;
				VerifyFieldIsWrittenWithoutAnRva(otherModule);
			}

			static void VerifyFieldIsWrittenWithoutAnRva(ModuleDefMD module) {
				var logger = new CollectingLogger();
				var stream = new MemoryStream();
				module.Write(stream, new ModuleWriterOptions(module) { Logger = logger });
				var message = Assert.Single(logger.Messages);
				Assert.StartsWith("Warning: Field ", message, StringComparison.Ordinal);
				Assert.Contains("has an RVA but no initial value", message, StringComparison.Ordinal);
				using var written = ModuleDefMD.Load(stream.ToArray());
				Assert.Equal(1U, written.TablesStream.FieldRVATable.Rows);
				Assert.Equal((dnlib.PE.RVA)0, CreatedModule.GetType(written).FindField("Field")!.RVA);
			}
		}

		static byte[] CreateModuleWithAMissingType(byte[] data, int fieldCount = 1) {
			var created = new CreatedModule();
			var module = created.Module;
			var missing = new ValueTypeSig(new TypeRefUser(module, "Ns", "Missing", new AssemblyRefUser("Missing")));
			for (int i = 0; i < fieldCount; i++) {
				var field = created.AddField("Field" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), missing);
				field.InitialValue = data;
				field.HasFieldRVA = true;
			}
			var stream = new MemoryStream();
			module.Write(stream);
			return stream.ToArray();
		}

		// The address in the security directory is a file offset. Here it's also the address of a byte of the field.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void DataOfUnknownSizeInAFileWithACertificate(bool hasCertificate) {
			var data = Enumerable.Range(0, 0x6000).Select(a => (byte)(a * 7)).ToArray();
			var image = CreateModuleWithAMissingType(data);
			if (hasCertificate) {
				int offset = (image.Length + 7) & ~7;
				uint directoryOffset, fieldRva = GetFieldRva(image);
				using (var module = ModuleDefMD.Load(image))
					directoryOffset = (uint)module.Metadata.PEImage.ImageNTHeaders.OptionalHeader.DataDirectories[4].StartOffset;
				Assert.InRange((uint)offset, fieldRva + 1, fieldRva + (uint)data.Length - 1);
				Array.Resize(ref image, offset + 0x100);
				LittleEndian.GetBytes(offset).CopyTo(image, (int)directoryOffset);
				LittleEndian.GetBytes(0x100).CopyTo(image, (int)directoryOffset + 4);
			}

			using var read = ModuleDefMD.Load(image);
			var stream = new MemoryStream();
			read.Write(stream);
			using var written = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(data, written.ReadDataAt(CreatedModule.GetType(written).FindField("Field0")!.RVA, data.Length));
		}

		// The size is unknown when InitialValue is read, but the type can be resolved when the module is written
		[Fact]
		public void DataIsReadAgainIfTheTypeCanBeResolvedLater() {
			using var read = ModuleDefMD.Load(CreateModuleWithAMissingType([1, 2, 3, 4]));
			var field = CreatedModule.GetType(read).FindField("Field0")!;
			Assert.Null(field.InitialValue);

			var other = new ModuleDefUser("Missing.dll") { Kind = ModuleKind.Dll };
			var assembly = new AssemblyDefUser("Missing", new Version(0, 0, 0, 0));
			assembly.Modules.Add(other);
			var type = new TypeDefUser("Ns", "Missing", other.CorLibTypes.GetTypeRef("System", "ValueType")) { Attributes = TypeAttributes.Public | TypeAttributes.SequentialLayout };
			type.Fields.Add(new FieldDefUser("Field", new FieldSig(other.CorLibTypes.Int32), FieldAttributes.Public));
			other.Types.Add(type);
			var resolver = new AssemblyResolver();
			Assert.True(resolver.AddToCache(assembly));
			read.Context = new ModuleContext(resolver);
			Assert.Equal(4U, field.GetFieldSize());
			var stream = new MemoryStream();
			read.Write(stream);

			using var written = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(new byte[] { 1, 2, 3, 4 }, written.ReadDataAt(CreatedModule.GetType(written).FindField("Field0")!.RVA, 4));
		}

		// The data was copied for each field
		[Fact]
		public void FieldsOfUnknownSizeShareTheirData() {
			const int fieldCount = 300, size = 1000000;
			var image = CreateModuleWithAMissingType(new byte[size], fieldCount);
			// Data in a writable section isn't merged by its content
			using (var module = ModuleDefMD.Load(image)) {
				var section = module.Metadata.PEImage.ImageSectionHeaders[0];
				int offset = (int)section.EndOffset - 4;
				LittleEndian.GetBytes(section.Characteristics | 0x80000000).CopyTo(image, offset);
			}

			using var read = ModuleDefMD.Load(image);
			var stream = new MemoryStream();
			read.Write(stream);
			Assert.InRange(stream.Length, size, size * 2);
			using var written = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal((uint)fieldCount, written.TablesStream.FieldRVATable.Rows);
			Assert.Single(CreatedModule.GetType(written).Fields.Select(a => a.RVA).Distinct());
		}

		sealed class CollectingLogger : ILogger {
			public readonly System.Collections.Generic.List<string> Messages = [];

			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent > LoggerEvent.Warning;
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				if (!IgnoresEvent(loggerEvent))
					Messages.Add(loggerEvent + ": " + string.Format(System.Globalization.CultureInfo.InvariantCulture, format, args));
			}
		}

		static TypeSig AddStruct(ModuleDef module, TypeAttributes layout, params TypeSig[] fieldTypes) {
			var type = new TypeDefUser("Ns", "Data", module.CorLibTypes.GetTypeRef("System", "ValueType")) { Attributes = layout | TypeAttributes.Sealed };
			foreach (var fieldType in fieldTypes)
				type.Fields.Add(new FieldDefUser("Field", new FieldSig(fieldType), FieldAttributes.Public));
			module.Types.Add(type);
			return new ValueTypeSig(type);
		}

		// ilasm and C++/CLI (a global value struct) create structs without a ClassLayout. The data was null and the module
		// couldn't be written.
		[Theory]
		[InlineData("sequential", 16)]
		// A struct needs a multiple of the pointer size in .NET Framework: 16 bytes. .NET needs 12.
		[InlineData("auto", 16)]
		[InlineData("generic", 16)]
		[InlineData("size is too small", 24)]
		// .NET Framework uses auto layout if a field has auto layout: 24 bytes. .NET needs 16.
		[InlineData("sequential with a struct with auto layout", 24)]
		public void TheDataOfAStructWithoutASizeIsWritten(string kind, int expectedSize) {
			var created = new CreatedModule();
			var module = created.Module;
			var corLib = module.CorLibTypes;
			TypeSig type;
			switch (kind) {
			case "sequential":
				type = AddStruct(module, TypeAttributes.SequentialLayout, corLib.Byte, corLib.Int64);
				break;
			case "auto":
				type = AddStruct(module, TypeAttributes.AutoLayout, corLib.Int32, corLib.Int32, AddStruct(module, TypeAttributes.SequentialLayout, corLib.Int16, corLib.Byte));
				break;
			case "generic":
				type = new GenericInstSig((ValueTypeSig)AddStruct(module, TypeAttributes.SequentialLayout, new GenericVar(0), corLib.Byte), corLib.Int64);
				type.ToTypeDefOrRef()!.ResolveTypeDef()!.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
				break;
			case "size is too small":
				type = AddStruct(module, TypeAttributes.SequentialLayout, corLib.Byte, AddStruct(module, TypeAttributes.SequentialLayout, corLib.Int64, corLib.Int64));
				((ValueTypeSig)type).TypeDef!.ClassLayout = new ClassLayoutUser(0, 1);
				break;
			default:
				type = AddStruct(module, TypeAttributes.SequentialLayout, corLib.Int32, AddStruct(module, TypeAttributes.AutoLayout, corLib.Int16), corLib.Int64);
				break;
			}
			var data = Enumerable.Range(1, 30).Select(a => (byte)a).ToArray();
			var field = created.AddField("Field", type);
			field.HasFieldRVA = true;
			// More data than the runtime uses isn't an error
			field.InitialValue = data;
			var stream = new MemoryStream();
			module.Write(stream);

			for (int i = 0; i < 2; i++) {
				using var read = ModuleDefMD.Load(stream.ToArray());
				Assert.Equal(data.Take(expectedSize), CreatedModule.GetType(read).FindField("Field")!.InitialValue);
				stream = new MemoryStream();
				read.Write(stream);
			}

		}

		// The first version of dnlib that knew the size of all structs must accept what older versions accepted: they only
		// knew the size in the ClassLayout, or 0 if it was unknown, and a pointer had 4 bytes in an AnyCPU module
		[Theory]
		[InlineData("too small ClassSize", 1, "Warning")]
		[InlineData("too small ClassSize", 0, "Warning")]
		[InlineData("ClassSize", 11, "Error")]
		[InlineData("ClassSize", 12, "")]
		[InlineData("ClassSize", 13, "Warning")]
		[InlineData("no ClassSize", 0, "Warning")]
		[InlineData("no ClassSize", 16, "")]
		[InlineData("no ClassSize", 17, "Warning")]
		[InlineData("auto", 1, "Warning")]
		[InlineData("missing", 0, "")]
		[InlineData("missing", 5, "")]
		[InlineData("pointer", 3, "Error")]
		[InlineData("pointer", 4, "Warning")]
		[InlineData("pointer", 8, "")]
		[InlineData("int", 0, "Error")]
		[InlineData("int", 3, "Error")]
		[InlineData("int", 4, "")]
		[InlineData("int", 5, "Warning")]
		// The runtime doesn't load a type with such a field
		[InlineData("string", 0, "")]
		[InlineData("string", 8, "Error")]
		[InlineData("object", 8, "Error")]
		[InlineData("class", 8, "Error")]
		[InlineData("missing class", 8, "Error")]
		[InlineData("generic class", 8, "Error")]
		[InlineData("array", 8, "Error")]
		[InlineData("generic parameter", 8, "Error")]
		public void SizeOfAnInitialValueSetByTheUser(string kind, int size, string expected) {
			var created = new CreatedModule();
			var module = created.Module;
			var corLib = module.CorLibTypes;
			TypeSig WithSize(uint classSize) {
				var type = AddStruct(module, TypeAttributes.SequentialLayout, corLib.Byte, corLib.Int64);
				((ValueTypeSig)type).TypeDef!.ClassLayout = new ClassLayoutUser(0, classSize);
				return type;
			}
			var missing = new TypeRefUser(module, "Ns", "Missing", new AssemblyRefUser("Missing"));
			var field = created.AddField("Field", kind switch {
				"too small ClassSize" => WithSize(1),
				"ClassSize" => new ValueTypeSig(new TypeDefUser("Ns", "Data", corLib.GetTypeRef("System", "ValueType")) { Attributes = TypeAttributes.SequentialLayout, ClassLayout = new ClassLayoutUser(1, 12) }),
				"no ClassSize" => AddStruct(module, TypeAttributes.SequentialLayout, corLib.Byte, corLib.Int64),
				"auto" => AddStruct(module, TypeAttributes.AutoLayout, AddStruct(module, TypeAttributes.SequentialLayout, corLib.Byte, corLib.Int64)),
				"missing" => new ValueTypeSig(missing),
				"pointer" => new PtrSig(corLib.Int32),
				"int" => corLib.Int32,
				"string" => corLib.String,
				"object" => corLib.Object,
				"class" => new ClassSig(CreatedModule.GetType(module)),
				"missing class" => new ClassSig(missing),
				"generic class" => new GenericInstSig(new ClassSig(missing), corLib.Int32),
				"array" => new SZArraySig(corLib.Int32),
				_ => new GenericVar(0),
			});
			if (kind == "ClassSize")
				module.Types.Add(((ValueTypeSig)field.FieldType).TypeDef!);
			field.HasFieldRVA = true;
			field.InitialValue = new byte[size];

			var logger = new CollectingLogger();
			module.Write(new MemoryStream(), new ModuleWriterOptions(module) { Logger = logger });
			if (expected.Length == 0)
				Assert.Empty(logger.Messages);
			else
				Assert.StartsWith(expected + ": Field ", Assert.Single(logger.Messages), StringComparison.Ordinal);
		}

		static uint GetFieldRva(byte[] image) {
			using var module = ModuleDefMD.Load(image);
			Assert.Equal(1U, module.TablesStream.FieldRVATable.Rows);
			Assert.True(module.TablesStream.TryReadFieldRVARow(1, out var row));
			return row.RVA;
		}

		// A module of a multi-module assembly is found with the File table: the File row of a ModuleRef (eg. the scope
		// of a TypeRef) or of another module is written even if nothing else references it
		[Fact]
		public void TheFileOfAModuleRefIsWritten() {
			var created = new CreatedModule();
			var file = new FileDefUser("Other.netmodule", dnlib.DotNet.FileAttributes.ContainsMetadata, new byte[20]);
			created.Module.ExportedTypes.Add(new ExportedTypeUser(created.Module, 0, "Ns", "Exported", TypeAttributes.Public, file));
			var other = new TypeRefUser(created.Module, "Ns", "Other", new ModuleRefUser(created.Module, "other.NETMODULE"));
			var resource = new FileDefUser("Resource.txt", dnlib.DotNet.FileAttributes.ContainsNoMetadata, new byte[20]);
			created.Module.Resources.Add(new LinkedResource("Resource", resource, ManifestResourceAttributes.Public));
			created.AddField("Field", new ClassSig(other));
			var unused = new FileDefUser("Unused.netmodule", dnlib.DotNet.FileAttributes.ContainsMetadata, new byte[20]);
			created.Module.ExportedTypes.Add(new ExportedTypeUser(created.Module, 0, "Ns", "Exported2", TypeAttributes.Public, unused));

			using var module = created.WriteAndRead();
			Assert.Equal(3U, module.TablesStream.FileTable.Rows);
			// Nothing references the files now, only the files of modules are written (the name is case insensitive)
			module.ExportedTypes.Clear();
			module.Resources.Clear();
			foreach (var write in new System.Action<ModuleDefMD, Stream>[] { (m, s) => m.Write(s), (m, s) => m.NativeWrite(s) }) {
				var stream = new MemoryStream();
				write(module, stream);
				using var written = ModuleDefMD.Load(stream.ToArray());
				Assert.Equal(["Other.netmodule", "Unused.netmodule"], GetFileNames(written));
			}
		}

		static string[] GetFileNames(ModuleDefMD module) =>
			[.. Enumerable.Range(1, (int)module.TablesStream.FileTable.Rows).Select(a => module.ResolveFile((uint)a)!.Name.String).OrderBy(a => a, StringComparer.Ordinal)];

		// Nothing references a module without public types (csc -addmodule), and its types can still be found by name
		[Fact]
		public void TheFileOfAModuleIsWrittenUnlessTheModuleWasRemoved() {
			using var directory = new TempDirectory();
			var options = new CSharpCompilerOptions();
			foreach (var name in new[] { "First", "Second" }) {
				var netModule = CSharpCompiler.Compile($"class {name} {{ }} class {name}2 {{ }}", new CSharpCompilerOptions { AssemblyName = name, OutputKind = Microsoft.CodeAnalysis.OutputKind.NetModule }).Image;
				options.ModuleReferences.Add(netModule);
				File.WriteAllBytes(directory.GetPath(name + ".netmodule"), netModule);
			}
			var fileName = directory.GetPath("Main.dll");
			File.WriteAllBytes(fileName, CSharpCompiler.Compile("class Main { }", options).Image);

			string[] WriteAndGetFileNames(Action<ModuleDefMD> edit) {
				using var module = ModuleDefMD.Load(fileName);
				Assert.Equal(["First.netmodule", "Second.netmodule"], GetFileNames(module));
				edit(module);
				var stream = new MemoryStream();
				module.Write(stream);
				using var written = ModuleDefMD.Load(stream.ToArray());
				return GetFileNames(written);
			}

			Assert.Equal(["First.netmodule", "Second.netmodule"], WriteAndGetFileNames(m => { }));
			Assert.Equal(["Second.netmodule"], WriteAndGetFileNames(m => {
				var first = m.Assembly!.Modules[1];
				m.Assembly.Modules.RemoveAt(1);
				first.Dispose();
			}));
			// The types were moved into this module (a merged assembly), the netmodule isn't needed anymore
			Assert.Equal(["Second.netmodule"], WriteAndGetFileNames(m => {
				foreach (var type in m.Assembly!.Modules[1].Types.Where(a => !a.IsGlobalModuleType).ToArray()) {
					m.Assembly.Modules[1].Types.Remove(type);
					m.Types.Add(type);
				}
			}));
			// One type is left
			Assert.Equal(["First.netmodule", "Second.netmodule"], WriteAndGetFileNames(m => {
				var type = m.Assembly!.Modules[1].Find("First2", isReflectionName: true)!;
				type.Module!.Types.Remove(type);
			}));
			Assert.Equal(["First.netmodule", "Second.netmodule"], WriteAndGetFileNames(m => m.Assembly!.Modules.Add(new ModuleDefUser("New.netmodule"))));
		}

		// The compiler writes the attributes of the assembly on TypeRefs that nothing references
		[Fact]
		public void TheAssemblyAttributesOfANetModuleAreWritten() {
			const string source = "[assembly: System.Reflection.AssemblyProduct(\"Product\")] [assembly: System.Security.AllowPartiallyTrustedCallers] class C { }";
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile(source, new CSharpCompilerOptions { OutputKind = Microsoft.CodeAnalysis.OutputKind.NetModule }).Image);
			static string[] GetAttributes(ModuleDef module) =>
				[.. module.GetTypeRefs().Where(a => a.HasCustomAttributes).SelectMany(a => a.CustomAttributes, (a, b) => $"{a.FullName}: {b.TypeFullName}({string.Join(", ", b.ConstructorArguments.Select(c => c.Value))})").OrderBy(a => a, StringComparer.Ordinal)];
			var expected = GetAttributes(module);
			Assert.Contains(expected, a => a.Contains("AssemblyAttributesGoHere", StringComparison.Ordinal) && a.Contains("(Product)", StringComparison.Ordinal));

			var stream = new MemoryStream();
			module.Write(stream);
			using var written = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(expected, GetAttributes(written));
		}

		// It's not an error if an attribute of the assembly can't be written: nothing in the module uses it
		[Fact]
		public void AnAssemblyAttributeOfANetModuleIsLeftOutIfItsTypeWasRemoved() {
			const string source = "[assembly: A(1)] [assembly: A(2)] [assembly: System.Reflection.AssemblyProduct(\"Product\")] [System.AttributeUsage(System.AttributeTargets.All, AllowMultiple = true)] class A : System.Attribute { public A(int i) { } }";
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile(source, new CSharpCompilerOptions { OutputKind = Microsoft.CodeAnalysis.OutputKind.NetModule }).Image);
			module.Types.Remove(module.Find("A", isReflectionName: true)!);
			var stream = new MemoryStream();
			module.Write(stream);
			using var written = ModuleDefMD.Load(stream.ToArray());
			var attributes = written.GetTypeRefs().SelectMany(a => a.CustomAttributes).Select(a => a.TypeFullName).ToArray();
			Assert.Contains("System.Reflection.AssemblyProductAttribute", attributes);
			Assert.All(attributes, a => Assert.StartsWith("System.", a, StringComparison.Ordinal));
		}

		// Another module's row was added to the Module table if the logger doesn't throw, or if it was only a warning
		[Fact]
		public void AFileOnlyHasOneModuleRow() {
			var otherModule = new ModuleDefUser("Other.netmodule");

			// The attribute isn't written, but its type is
			const string source = "[assembly: System.Reflection.AssemblyProduct(\"Product\")] class C { }";
			using var netModule = ModuleDefMD.Load(CSharpCompiler.Compile(source, new CSharpCompilerOptions { OutputKind = Microsoft.CodeAnalysis.OutputKind.NetModule }).Image);
			var ctor = new MemberRefUser(netModule, ".ctor", MethodSig.CreateInstance(netModule.CorLibTypes.Void), new TypeRefUser(netModule, "Ns", "OtherAttribute", otherModule));
			netModule.GetTypeRefs().First(a => a.HasCustomAttributes).CustomAttributes.Add(new CustomAttribute(ctor));
			var stream = new MemoryStream();
			netModule.Write(stream);
			using (var written = ModuleDefMD.Load(stream.ToArray())) {
				Assert.Equal(1U, written.TablesStream.ModuleTable.Rows);
				Assert.DoesNotContain("Ns.OtherAttribute", written.GetTypeRefs().SelectMany(a => a.CustomAttributes).Select(a => a.TypeFullName));
				written.Write(new MemoryStream());
				written.NativeWrite(new MemoryStream());
			}

			var created = new CreatedModule();
			created.AddField("Field", new ClassSig(new TypeRefUser(created.Module, "Ns", "Other", otherModule)));
			var logger = new CollectingLogger();
			stream = new MemoryStream();
			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = logger, MetadataLogger = logger });
			Assert.Contains(logger.Messages, a => a.Contains("must be referenced with a ModuleRef", StringComparison.Ordinal));
			using var module = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(1U, module.TablesStream.ModuleTable.Rows);
			Assert.Same(module, module.GetTypeRefs().Single(a => a.Name == "Other").ResolutionScope);
		}

		// .NET Framework can't load the type if the module has no File row
		[Fact]
		public void ANewModuleRefThatIsTheScopeOfATypeHasAFileRow() {
			var created = new CreatedModule();
			created.AddField("Field1", new ClassSig(new TypeRefUser(created.Module, "Ns", "Other1", new ModuleRefUser(created.Module, "Other.netmodule"))));
			created.AddField("Field2", new ClassSig(new TypeRefUser(created.Module, "Ns", "Other2", new ModuleRefUser(created.Module, "other.netmodule"))));
			// Assembly.GetTypes() throws if there's a file without a name
			created.AddField("Field3", new ClassSig(new TypeRefUser(created.Module, "Ns", "Other3", new ModuleRefUser(created.Module))));
			var pinvoke = created.AddMethod("PInvoke");
			pinvoke.Body = null;
			pinvoke.Attributes |= MethodAttributes.PinvokeImpl;
			pinvoke.ImplMap = new ImplMapUser(new ModuleRefUser(created.Module, "native.dll"), "PInvoke", PInvokeAttributes.CallConvWinapi);

			using var module = created.WriteAndRead();
			Assert.Equal(["Other.netmodule"], GetFileNames(module));
			var file = module.ResolveFile(1)!;
			Assert.True(file.ContainsMetadata);
			Assert.True(file.HashValue is null or { Length: 0 });

			// Only the manifest module has files
			created.Module.Assembly!.Modules.Remove(created.Module);
			using var netModule = created.WriteAndRead();
			Assert.Empty(GetFileNames(netModule));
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

		// The same InterfaceImpl or DeclSecurity instance can be in the lists of two types: each type gets its own
		// row. Fixed in this commit: the custom attributes were written twice to the last of those rows and the
		// other row had none.
		[Fact]
		public void CustomAttributesOfAnInstanceThatIsInTwoRowsAreWrittenToBothRows() {
			var created = new CreatedModule();
			var module = created.Module;
			var types = module.CorLibTypes;
			CustomAttribute CreateAttribute(int value) {
				var ctor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(types.Void, types.Int32), types.GetTypeRef("System", "SomeAttribute"));
				var attribute = new CustomAttribute(ctor);
				attribute.ConstructorArguments.Add(new CAArgument(types.Int32, value));
				return attribute;
			}
			var interfaceType = new TypeDefUser("Ns", "IInterface") { Attributes = TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract };
			var other = new TypeDefUser("Ns", "Other", types.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public | TypeAttributes.Abstract };
			module.Types.Add(interfaceType);
			module.Types.Add(other);
			var interfaceImpl = new InterfaceImplUser(interfaceType);
			interfaceImpl.CustomAttributes.Add(CreateAttribute(1));
			var security = new DeclSecurityUser(SecurityAction.Demand, new[] { SecurityAttribute.CreateFromXml(module, "<PermissionSet/>") });
			security.CustomAttributes.Add(CreateAttribute(2));
			foreach (var type in new[] { created.Type, other }) {
				type.Interfaces.Add(interfaceImpl);
				type.DeclSecurities.Add(security);
			}

			using var written = created.WriteAndRead();
			foreach (var name in new[] { "Ns.Type", "Ns.Other" }) {
				var type = written.Find(name, isReflectionName: false)!;
				Assert.Equal(1, Assert.Single(Assert.Single(type.Interfaces).CustomAttributes).ConstructorArguments[0].Value);
				Assert.Equal(2, Assert.Single(Assert.Single(type.DeclSecurities).CustomAttributes).ConstructorArguments[0].Value);
			}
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
			created.Module.Resources.Add(new EmbeddedResource("Known", [1, 2, 3]));
			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains("Invalid resource type", exception.Message, StringComparison.Ordinal);
			Assert.Contains(nameof(UnknownResource), exception.Message, StringComparison.Ordinal);

			var stream = new MemoryStream();
			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = DummyLogger.NoThrowInstance });
			using var module = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal("Known", Assert.Single(module.Resources).Name);
		}
	}
}
