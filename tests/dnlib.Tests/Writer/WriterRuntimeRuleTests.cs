// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.Tests.Loading;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// Changes modules in ways that need something special from the writer, or else the runtime can't load the new file
	/// or reads other data.
	/// </summary>
	public class WriterRuntimeRuleTests {
		static byte[] Write(ModuleDef module, MetadataFlags flags = 0, ILogger? logger = null) {
			var options = new ModuleWriterOptions(module) { Logger = logger };
			options.MetadataOptions.Flags |= flags;
			var stream = new MemoryStream();
			module.Write(stream, options);
			return stream.ToArray();
		}

		static byte[] NativeWrite(ModuleDefMD module, ILogger? logger = null) {
			var stream = new MemoryStream();
			module.NativeWrite(stream, new NativeModuleWriterOptions(module, optimizeImageSize: true) { Logger = logger });
			return stream.ToArray();
		}

		static byte[] ReadAt(byte[] image, uint rva, int size) {
			using var peReader = new PEReader(new MemoryStream(image));
			return [.. peReader.GetSectionData((int)rva).GetContent(0, size)];
		}

		// Fixed in this commit: the native writer reuses the location of the original method body. It used the RVA of the method and the
		// size of the body, also if the body was from another method or the method from another module. Other data
		// at that address was overwritten.
		[Fact]
		public void NativeWriterOnlyReusesTheLocationOfAMethodsOwnBody() {
			const string source = @"
public class C {
	public static int Small() { return 1; }
	public static int Next() { return 2; }
	public static int Big(int a) { int b = a * 3; if (b > 100) b -= 7; else b += 12345; return b * a + 1234567; }
}
";
			var image = CSharpCompiler.Compile(source).Image;
			using var module = ModuleDefMD.Load(image);
			var type = module.Find("C", isReflectionName: true)!;
			var changed = type.FindMethod("Small")!;
			changed.Body = type.FindMethod("Big")!.Body;
			uint oldRva = (uint)changed.RVA;
			Assert.NotEqual(0U, oldRva);
			var written = NativeWrite(module);
			// Nothing else was written there
			Assert.Equal(ReadAt(image, oldRva, 16), ReadAt(written, oldRva, 16));
			using var loaded = new LoadedAssembly(written);
			var c = loaded.Assembly.GetType("C")!;
			Assert.Equal(2, c.GetMethod("Next")!.Invoke(null, null));
			Assert.Equal(1234567 + 2 * 12351, c.GetMethod("Big")!.Invoke(null, [2]));
		}

		[Fact]
		public void NativeWriterDoesNotReuseTheLocationOfAMethodOfAnotherModule() {
			var values = string.Join(", ", Enumerable.Range(0, 0x4000).Select(a => ((a * 7 + 1) & 0xFF).ToString(System.Globalization.CultureInfo.InvariantCulture)));
			var image = CSharpCompiler.Compile("public class C { public static byte[] Data = new byte[] { " + values + " }; }").Image;
			var methods = string.Concat(Enumerable.Range(0, 1000).Select(a => $"public static int M{a}(int a) {{ int b = a * {a}; if (b > 100) b -= 7; else b += {a}; return b * a + 1234567; }} "));
			using var other = ModuleDefMD.Load(CSharpCompiler.Compile("public class Other { " + methods + " }").Image);
			using var module = ModuleDefMD.Load(image);
			var field = module.GetTypes().SelectMany(a => a.Fields).Single(a => a.HasFieldRVA);
			var data = field.InitialValue!;
			Assert.Equal(0x4000, data.Length);
			// A method whose RVA is inside the data of this module
			uint dataRva = (uint)field.RVA;
			var moved = other.Find("Other", isReflectionName: true)!.Methods.First(a => (uint)a.RVA > dataRva + 0x100 && (uint)a.RVA < dataRva + 0x3000);
			moved.DeclaringType = null;
			moved.MethodSig = MethodSig.CreateStatic(module.CorLibTypes.Int32, module.CorLibTypes.Int32);
			foreach (var local in moved.Body!.Variables)
				local.Type = module.CorLibTypes.Int32;
			module.Find("C", isReflectionName: true)!.Methods.Add(moved);

			using var loaded = new LoadedAssembly(NativeWrite(module));
			var c = loaded.Assembly.GetType("C")!;
			Assert.Equal(data, c.GetField("Data")!.GetValue(null));
			Assert.NotNull(c.GetMethod(moved.Name)!.Invoke(null, [1]));
		}

		// Fixed in this commit: the native writer keeps the RVAs of the fields, also of a field from another module: the field had
		// other data, or its RVA wasn't in the file
		[Fact]
		public void NativeWriterWritesTheDataOfAFieldOfAnotherModule() {
			const string source = "public class C { public static int M(int i) { return new int[] { 10, 11, 12, 13, 14, 15, 16, 17, 18 }[i]; } }";
			using var other = ModuleDefMD.Load(CSharpCompiler.Compile(source).Image);
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class D { }").Image);
			var field = other.GetTypes().SelectMany(a => a.Fields).Single(a => a.HasFieldRVA);
			Assert.NotEqual(0U, (uint)field.RVA);
			var data = field.InitialValue!;
			var dataType = field.FieldType!.ToTypeDefOrRef().ResolveTypeDef()!;
			dataType.DeclaringType = null;
			dataType.BaseType = new TypeRefUser(module, "System", "ValueType", module.CorLibTypes.AssemblyRef);
			dataType.CustomAttributes.Clear();
			module.Types.Add(dataType);
			field.DeclaringType = null;
			field.CustomAttributes.Clear();
			module.Find("D", isReflectionName: true)!.Fields.Add(field);

			using var written = ModuleDefMD.Load(NativeWrite(module));
			Assert.Equal(data, written.Find("D", isReflectionName: true)!.Fields.Single().InitialValue);
		}

		// Fixed in this commit: the data of all fields was written to the read-only .text section, and fields with the same data had the
		// same address. The runtime crashed if the program stored a new value in such a field (ilasm's .data).
		[Theory]
		[InlineData(false, false)]
		[InlineData(true, false)]
		// A Webcil file doesn't have the characteristics of the sections
		[InlineData(false, true)]
		public void WritableFieldDataStaysWritableAndIsNotShared(bool nativeWriter, bool isWebcil) {
			var image = IlAssembler.Assemble(@"
.assembly extern mscorlib { .publickeytoken = (B7 7A 5C 56 19 34 E0 89) .ver 4:0:0:0 }
.assembly Data { }
.module Data.dll
.data D1 = int32(5)
.data D2 = int32(5)
.class public C {
	.field public static int32 X at D1
	.field public static int32 Y at D2
	.method public static int32 Set() cil managed {
		ldc.i4.7 stsfld int32 C::X
		ldsfld int32 C::X ldc.i4 100 mul ldsfld int32 C::Y add ret
	}
}
").Image;
			if (isWebcil)
				image = WebcilTests.Convert(image, "v0-0");
			byte[] written;
			using (var module = ModuleDefMD.Load(image)) {
				if (nativeWriter) {
					// Write the data to a new location
					foreach (var field in module.Find("C", isReflectionName: true)!.Fields) {
						Assert.NotNull(field.InitialValue);
						field.RVA = 0;
					}
				}
				if (nativeWriter)
					written = NativeWrite(module);
				else {
					// .NET sets the protection of one section after the other. macOS arm64 has 16 KB pages: with the default section alignment
					// (8 KB), .sdata is in the same page as .reloc, which makes it read-only, and the runtime crashes when Set() writes to X.
					var options = new ModuleWriterOptions(module);
					options.PEHeadersOptions.SectionAlignment = (uint)Math.Max(0x2000, Environment.SystemPageSize);
					var stream = new MemoryStream();
					module.Write(stream, options);
					written = stream.ToArray();
				}
			}
			using (var module = ModuleDefMD.Load(written)) {
				var peImage = module.Metadata.PEImage;
				var fields = module.Find("C", isReflectionName: true)!.Fields;
				Assert.NotEqual(fields[0].RVA, fields[1].RVA);
				foreach (var field in fields) {
					Assert.Equal(new byte[] { 5, 0, 0, 0 }, field.InitialValue);
					var section = peImage.ImageSectionHeaders.Single(a => a.VirtualAddress <= field.RVA && field.RVA < a.VirtualAddress + a.VirtualSize);
					Assert.NotEqual(0U, section.Characteristics & 0x80000000);
				}
			}
			using var loaded = new LoadedAssembly(written);
			// ldsfld reads the bytes in the file with the byte order of the CPU, so Y isn't 5 on a big-endian CPU
			Assert.Equal(700 + BitConverter.ToInt32([5, 0, 0, 0], 0), loaded.Assembly.GetType("C")!.GetMethod("Set")!.Invoke(null, null));
		}

		// Fixed in this commit: the RVA of a field was 0 if its data was after the metadata
		[Fact]
		public void ConstantsCanBeAfterTheMetadata() {
			var image = CSharpCompiler.Compile("public class C { public static int M(int i) { return new int[] { 10, 11, 12, 13, 14, 15, 16, 17, 18 }[i]; } }").Image;
			using var module = ModuleDefMD.Load(image);
			var options = new ModuleWriterOptions(module);
			options.WriterEvent += (sender, e) => {
				if (e.Event != ModuleWriterEvent.ChunksAddedToSections)
					return;
				var writer = (ModuleWriter)e.Writer;
				var section = new PESection(".const", 0x40000040);
				writer.AddSection(section);
				var alignment = writer.TextSection.Remove(writer.Constants)!.Value;
				section.Add(writer.Constants, alignment);
			};
			var stream = new MemoryStream();
			module.Write(stream, options);
			using var loaded = new LoadedAssembly(stream.ToArray());
			Assert.Equal(14, loaded.Assembly.GetType("C")!.GetMethod("M")!.Invoke(null, [4]));
		}

		// Fixed in this commit: a type that is nested in a new type or in a type with a higher rid kept its rid. .NET 9 and later can't load
		// an assembly with a nested type that is before its enclosing type.
		[Theory]
		[InlineData("later type")]
		[InlineData("new type")]
		public void MovedTypeIsAfterItsEnclosingType(string newOwner) {
			var image = CSharpCompiler.Compile("public class A { public class N { public class M { } } } public class B { } public class C { public class D { } }").Image;
			using var module = ModuleDefMD.Load(image);
			var moved = module.Find("A", isReflectionName: true)!;
			TypeDef owner;
			if (newOwner == "new type") {
				owner = new TypeDefUser("New", module.CorLibTypes.Object.TypeDefOrRef) { Attributes = dnlib.DotNet.TypeAttributes.Public };
				module.Types.Add(owner);
			}
			else
				owner = module.Find("C", isReflectionName: true)!;
			module.Types.Remove(moved);
			moved.Visibility = dnlib.DotNet.TypeAttributes.NestedPublic;
			owner.NestedTypes.Add(moved);

			var written = Write(module, MetadataFlags.PreserveRids);
			using (var writtenModule = ModuleDefMD.Load(written)) {
				foreach (var type in writtenModule.GetTypes().Where(a => a.DeclaringType is not null))
					Assert.True(type.DeclaringType!.Rid < type.Rid, type.FullName);
				// The other types keep their rids
				foreach (var name in new[] { "B", "C", "C+D" })
					Assert.Equal(module.Find(name, isReflectionName: true)!.Rid, writtenModule.Find(name, isReflectionName: true)!.Rid);
			}
			using var loaded = new LoadedAssembly(written);
			Assert.NotNull(loaded.Assembly.GetType($"{owner.Name}+A+N+M", throwOnError: true));
		}

		// Fixed in this commit: it was an error, but the type of an event is optional
		[Fact]
		public void EventWithoutATypeIsWritten() {
			var image = CSharpCompiler.Compile("public class C { public event System.Action E { add { } remove { } } }").Image;
			using var module = ModuleDefMD.Load(image);
			module.Find("C", isReflectionName: true)!.Events[0].EventType = null;
			using var written = ModuleDefMD.Load(Write(module));
			var evt = Assert.Single(written.Find("C", isReflectionName: true)!.Events);
			Assert.Null(evt.EventType);
			Assert.Equal("E", evt.Name);
			// It's not only that dnlib can't read it
			Assert.True(written.TablesStream.TryReadEventRow(evt.Rid, out var row));
			Assert.Equal(0U, row.EventType);
		}

		// Fixed in this commit: it threw an InvalidCastException
		[Fact]
		public void TypeSigOperandIsAnError() {
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class C { public static void M() { } }").Image);
			var instructions = module.Find("C", isReflectionName: true)!.FindMethod("M")!.Body!.Instructions;
			instructions.Insert(0, OpCodes.Pop.ToInstruction());
			instructions.Insert(0, new Instruction(OpCodes.Ldtoken, new SZArraySig(module.CorLibTypes.Int32)));
			var exception = Assert.Throws<ModuleWriterException>(() => Write(module));
			Assert.Contains("ToTypeDefOrRef()", exception.Message, StringComparison.Ordinal);
			Write(module, logger: DummyLogger.NoThrowInstance);
		}

		// Fixed in this commit: the locals of a method from another module used the row of its token in the other module, so the module's own
		// method with that token got another one
		[Fact]
		public void LocalsOfAMethodOfAnotherModuleDoNotUseARowOfThisModule() {
			static byte[] Compile(string name, string type) =>
				CSharpCompiler.Compile($"public class {name} {{ public static {type} M({type} a) {{ {type} b = a; System.GC.KeepAlive(b); return b; }} }}", new CSharpCompilerOptions { Optimize = false }).Image;
			using var other = ModuleDefMD.Load(Compile("Other", "long"));
			using var module = ModuleDefMD.Load(Compile("C", "int"));
			var moved = other.Find("Other", isReflectionName: true)!.FindMethod("M")!;
			var c = module.Find("C", isReflectionName: true)!;
			var own = c.FindMethod("M")!;
			uint token = own.Body!.LocalVarSigTok;
			Assert.Equal(token, moved.Body!.LocalVarSigTok);
			moved.DeclaringType = null;
			moved.Name = "Moved";
			moved.MethodSig = MethodSig.CreateStatic(module.CorLibTypes.Int64, module.CorLibTypes.Int64);
			moved.Body.Instructions.Clear();
			moved.Body.Instructions.Add(OpCodes.Ldarg_0.ToInstruction());
			moved.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
			foreach (var local in moved.Body.Variables)
				local.Type = module.CorLibTypes.Int64;
			// Before the module's own method
			c.Methods.Insert(0, moved);
			using var written = ModuleDefMD.Load(Write(module, MetadataFlags.PreserveRids, DummyLogger.NoThrowInstance));
			var writtenC = written.Find("C", isReflectionName: true)!;
			Assert.Equal(token, writtenC.FindMethod("M")!.Body!.LocalVarSigTok);
			Assert.NotEqual(token, writtenC.FindMethod("Moved")!.Body!.LocalVarSigTok);
		}

		// Fixed in this commit: the flag was kept but the file has a .reloc section. The CLR rejects such a file.
		[Fact]
		public void FileWithARelocSectionHasNoRelocsStrippedFlag() {
			var image = CSharpCompiler.Compile("public class C { }").Image;
			using var module = ModuleDefMD.Load(image);
			module.Characteristics |= dnlib.PE.Characteristics.RelocsStripped;
			var written = Write(module);
			using (var peReader = new PEReader(new MemoryStream(written))) {
				Assert.Contains(peReader.PEHeaders.SectionHeaders, a => a.Name == ".reloc");
				Assert.Equal((System.Reflection.PortableExecutable.Characteristics)0, peReader.PEHeaders.CoffHeader.Characteristics & System.Reflection.PortableExecutable.Characteristics.RelocsStripped);
			}
			using var loaded = new LoadedAssembly(written);
			Assert.NotNull(loaded.Assembly.GetType("C"));
		}

		// Fixed in this commit: the offset of an empty heap at the end was the size of the metadata, and the CLR rejects that
		[Fact]
		public void EmptyLastHeapIsInsideTheMetadata() {
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class C { }").Image);
			var options = new ModuleWriterOptions(module);
			options.MetadataOptions.CustomHeaps.Add(new DataReaderHeap("#Empty", dnlib.IO.ByteArrayDataReaderFactory.CreateReader([])));
			var stream = new MemoryStream();
			module.Write(stream, options);
			using (var written = ModuleDefMD.Load(stream.ToArray())) {
				var last = written.Metadata.MetadataHeader.StreamHeaders.Last();
				Assert.Equal("#Empty", last.Name);
				Assert.True(last.Offset < written.Metadata.ImageCor20Header.Metadata.Size);
			}
			using var loaded = new LoadedAssembly(stream.ToArray());
			Assert.NotNull(loaded.Assembly.GetType("C"));
		}

		// Fixed in this commit: the writer used the default stack and heap sizes, and the CUI or GUI subsystem
		[Theory]
		[InlineData(false, false)]
		[InlineData(false, true)]
		[InlineData(true, false)]
		[InlineData(true, true)]
		public void StackAndHeapSizesAndSubsystemOfTheFileAreKept(bool is64Bit, bool nativeWriter) {
			var image = CSharpCompiler.Compile("public static class C { public static int Main() { return 0; } }", new CSharpCompilerOptions {
				OutputKind = Microsoft.CodeAnalysis.OutputKind.ConsoleApplication,
				Platform = is64Bit ? Microsoft.CodeAnalysis.Platform.X64 : Microsoft.CodeAnalysis.Platform.AnyCpu,
			}).Image;
			int optionalHeader = LittleEndian.ToInt32(image, 0x3C) + 4 + 20;
			// IMAGE_OPTIONAL_HEADER: Subsystem is at offset 68, and SizeOfStackReserve, SizeOfStackCommit, SizeOfHeapReserve and SizeOfHeapCommit at offset 72
			image[optionalHeader + 68] = (byte)dnlib.PE.Subsystem.WindowsCeGui;
			LittleEndian.GetBytes(0x01230000).CopyTo(image, optionalHeader + 72);
			int size = is64Bit ? 8 : 4;
			LittleEndian.GetBytes(0x00020000).CopyTo(image, optionalHeader + 72 + size);
			LittleEndian.GetBytes(0x04560000).CopyTo(image, optionalHeader + 72 + size * 2);
			LittleEndian.GetBytes(0x00030000).CopyTo(image, optionalHeader + 72 + size * 3);
			using (var module = ModuleDefMD.Load(image)) {
				Check(nativeWriter ? NativeWrite(module) : Write(module), dnlib.PE.Subsystem.WindowsCeGui);
				// A new kind is used
				module.Kind = ModuleKind.Console;
				Check(nativeWriter ? NativeWrite(module) : Write(module), dnlib.PE.Subsystem.WindowsCui);
			}
			static void Check(byte[] written, dnlib.PE.Subsystem subsystem) {
				using var module = ModuleDefMD.Load(written);
				var header = module.Metadata.PEImage.ImageNTHeaders.OptionalHeader;
				Assert.Equal(subsystem, header.Subsystem);
				Assert.Equal(0x01230000UL, header.SizeOfStackReserve);
				Assert.Equal(0x00020000UL, header.SizeOfStackCommit);
				Assert.Equal(0x04560000UL, header.SizeOfHeapReserve);
				Assert.Equal(0x00030000UL, header.SizeOfHeapCommit);
			}
		}

		// The kind of a DLL says nothing about its subsystem
		[Theory, InlineData(false), InlineData(true)]
		public void GuiSubsystemOfADllIsKept(bool nativeWriter) {
			var image = CSharpCompiler.Compile("public class C { }").Image;
			// IMAGE_OPTIONAL_HEADER.Subsystem
			image[LittleEndian.ToInt32(image, 0x3C) + 4 + 20 + 68] = (byte)dnlib.PE.Subsystem.WindowsGui;
			using var module = ModuleDefMD.Load(image);
			using var written = ModuleDefMD.Load(nativeWriter ? NativeWrite(module) : Write(module));
			Assert.Equal(dnlib.PE.Subsystem.WindowsGui, written.Metadata.PEImage.ImageNTHeaders.OptionalHeader.Subsystem);
			Assert.Equal(ModuleKind.Dll, written.Kind);

			module.Kind = ModuleKind.Console;
			using var writtenExe = ModuleDefMD.Load(Write(module));
			Assert.Equal(dnlib.PE.Subsystem.WindowsCui, writtenExe.Metadata.PEImage.ImageNTHeaders.OptionalHeader.Subsystem);
		}

		// The default sizes of a 32-bit file aren't the defaults of a 64-bit file
		[Fact]
		public void DefaultStackAndHeapSizesAreTheOnesOfTheNewMachine() {
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class C { }").Image);
			Assert.Equal(0x00100000UL, module.Metadata.PEImage.ImageNTHeaders.OptionalHeader.SizeOfStackReserve);
			module.Machine = dnlib.PE.Machine.AMD64;
			using var written = ModuleDefMD.Load(Write(module));
			var header = written.Metadata.PEImage.ImageNTHeaders.OptionalHeader;
			Assert.Equal(0x00400000UL, header.SizeOfStackReserve);
			Assert.Equal(0x00004000UL, header.SizeOfStackCommit);
			Assert.Equal(0x00100000UL, header.SizeOfHeapReserve);
			Assert.Equal(0x00002000UL, header.SizeOfHeapCommit);
		}

#if NET
		// Fixed in this commit: the header flags and the machine of a ReadyToRun file (eg. .NET's own assemblies) were kept, but not the native
		// code. The runtime couldn't load most of these files.
		[Theory]
		[InlineData("System.Linq")]
		[InlineData("System.Collections")]
		[InlineData("System.Text.Json")]
		public void ReadyToRunFileIsWrittenAsAnILOnlyFile(string name) {
			var image = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, name + ".dll"));
			using var module = ModuleDefMD.Load(image);
			if (module.IsILOnly)
				Assert.Skip("Not a ReadyToRun file");
			int typeCount = module.GetTypes().Count();
			var written = Write(module);
			using (var writtenModule = ModuleDefMD.Load(written)) {
				Assert.True(writtenModule.IsILOnly);
				Assert.Equal((ComImageFlags)0, writtenModule.Cor20HeaderFlags & ComImageFlags.ILLibrary);
				Assert.DoesNotContain("_", writtenModule.Machine.ToString(), StringComparison.Ordinal);
			}
			using var loaded = new LoadedAssembly(written);
			// All but <Module>
			Assert.Equal(typeCount - 1, loaded.Assembly.GetTypes().Length);
		}

		sealed class WarningLogger : ILogger {
			public readonly System.Collections.Generic.List<string> Warnings = [];
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				if (loggerEvent == LoggerEvent.Error)
					throw new ModuleWriterException(string.Format(System.Globalization.CultureInfo.InvariantCulture, format, args));
				if (loggerEvent == LoggerEvent.Warning)
					Warnings.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, format, args));
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent > LoggerEvent.Warning;
		}

		// The native writer keeps the native code, so the runtime doesn't use the IL code of a changed method
		[Fact]
		public void NativeWriterWarnsIfItIsAReadyToRunFile() {
			var image = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System.Linq.dll"));
			using (var module = ModuleDefMD.Load(image)) {
				if (module.IsILOnly)
					Assert.Skip("Not a ReadyToRun file");
				var logger = new WarningLogger();
				NativeWrite(module, logger);
				Assert.Contains("ReadyToRun", Assert.Single(logger.Warnings), StringComparison.Ordinal);
				// It's not an error
				NativeWrite(module);
			}
			var ilOnlyLogger = new WarningLogger();
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class C { }").Image))
				NativeWrite(module, ilOnlyLogger);
			Assert.Empty(ilOnlyLogger.Warnings);
		}
#endif
	}
}
