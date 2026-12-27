// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.PE;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// <see cref="ModuleWriter"/> creates a new file and can't keep some native data of the original file. It logs a warning
	/// if there's such data. It also warns about flags that the runtime rejects.
	/// </summary>
	public class LostNativeDataTests {
		sealed class LogCollector : ILogger {
			public readonly List<string> Errors = [];
			public readonly List<string> Warnings = [];
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				(loggerEvent == LoggerEvent.Error ? Errors : Warnings).Add(string.Format(CultureInfo.InvariantCulture, format, args));
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent > LoggerEvent.Warning;
		}

		const string Header = @"
.assembly extern mscorlib { .publickeytoken = (B7 7A 5C 56 19 34 E0 89) .ver 4:0:0:0 }
.assembly Native { }
.module Native.dll
";
		const string VTable = Header + @"
.corflags 0
.vtfixup [1] int64 fromunmanaged at VT
.data VT = int64(0)
.class public abstract sealed C extends [mscorlib]System.Object {
	.method public static int32 M(int32 a) cil managed { .vtentry 1 : 1 ldarg.0 ret }
}";
		const string Address = Header + @"
.corflags 0
.data VAL = int32(42)
.data PTR = &(VAL)
.class public abstract sealed C extends [mscorlib]System.Object {
	.field public static int64 F at PTR
	.field public static int32 V at VAL
}";
		// A and B are neighbors, S overlaps both of them
		const string Shared = Header + @"
.class public explicit sealed V8 extends [mscorlib]System.ValueType { .pack 1 .size 8 }
.class public abstract sealed C extends [mscorlib]System.Object {
	.field public static int32 A at D
	.field public static int32 B at D2
	.field public static valuetype V8 F at D
}
.data D = int32(5)
.data D2 = int32(6)";

		static ModuleDefMD Load(string source) {
			var options = new IlAssemblerOptions { Dll = true };
			options.ExtraArguments.Add("-PE64");
			options.ExtraArguments.Add("-X64");
			return ModuleDefMD.Load(IlAssembler.Assemble(source, options).Image);
		}

		static List<string> GetWarnings(ModuleDefMD module, bool nativeWrite = false, Action<ModuleWriterOptions>? changeOptions = null) {
			var logger = new LogCollector();
			if (nativeWrite)
				module.NativeWrite(new MemoryStream(), new NativeModuleWriterOptions(module, optimizeImageSize: true) { Logger = logger });
			else {
				var options = new ModuleWriterOptions(module) { Logger = logger };
				changeOptions?.Invoke(options);
				module.Write(new MemoryStream(), options);
			}
			Assert.Empty(logger.Errors);
			return logger.Warnings;
		}

		[Theory]
		[InlineData(VTable, "vtable fixups")]
		[InlineData(Address, "has the address of other data")]
		[InlineData(Shared, "share the same writable data")]
		public void ModuleWriterLogsAWarning(string source, string expectedWarning) {
			using var module = Load(source);
			var warning = Assert.Single(GetWarnings(module));
			Assert.Contains(expectedWarning, warning, StringComparison.Ordinal);
			Assert.Contains("NativeWrite()", warning, StringComparison.Ordinal);

			Assert.Empty(GetWarnings(module, nativeWrite: true));
		}

		[Fact]
		public void NoWarningIfTheMethodInTheVTableIsExportedOrRemoved() {
			using (var module = Load(VTable)) {
				module.Find("C", isReflectionName: true)!.FindMethod("M")!.ExportInfo = new MethodExportInfo("M");
				Assert.Empty(GetWarnings(module));
			}
			using (var module = Load(VTable)) {
				var type = module.Find("C", isReflectionName: true)!;
				type.Methods.Remove(type.FindMethod("M")!);
				// It's an error if the slot still has the method, there's no warning too
				var logger = new LogCollector();
				module.Write(new MemoryStream(), new ModuleWriterOptions(module) { Logger = logger });
				Assert.Contains("is not defined in this module", Assert.Single(logger.Errors), StringComparison.Ordinal);
				Assert.Empty(logger.Warnings);

				module.VTableFixups!.VTables.Clear();
				Assert.Empty(GetWarnings(module));
			}
		}

		// F has the address, or shares its data with the other fields
		[Theory]
		[InlineData(Address, false)]
		[InlineData(Address, true)]
		[InlineData(Shared, false)]
		public void NoWarningIfTheDataIsNotUsed(string source, bool replaceValue) {
			using var module = Load(source);
			var type = module.Find("C", isReflectionName: true)!;
			var field = type.FindField("F")!;
			if (replaceValue)
				field.InitialValue = [1, 2, 3, 4, 5, 6, 7, 8];
			else
				type.Fields.Remove(field);
			Assert.Empty(GetWarnings(module));
		}

		// .NET doesn't load the file, and .NET Framework crashes when the method is called
		[Theory, InlineData(false), InlineData(true)]
		public void ExportsInAnILOnlyFileAreAnError(bool isILOnly) {
			using var module = Load(Header + ".class public C { .method public static void M() cil managed { ret } }");
			module.Find("C", isReflectionName: true)!.FindMethod("M")!.ExportInfo = new MethodExportInfo("M");
			void Write(ILogger? logger) {
				var options = new ModuleWriterOptions(module) { Logger = logger };
				options.Cor20HeaderOptions.Flags = isILOnly ? ComImageFlags.ILOnly : 0;
				module.Write(new MemoryStream(), options);
			}

			var logger = new LogCollector();
			Write(logger);

			Assert.Empty(logger.Warnings);
			if (isILOnly) {
				Assert.Contains("exported methods", Assert.Single(logger.Errors), StringComparison.Ordinal);
				Assert.Throws<ModuleWriterException>(() => Write(null));
			}
			else {
				Assert.Empty(logger.Errors);
				Write(null);
			}
		}

		[Theory]
		[InlineData(Machine.AMD64, ComImageFlags.ILOnly | ComImageFlags.Bit32Required, true)]
		[InlineData(Machine.ARM64, ComImageFlags.ILOnly | ComImageFlags.Bit32Required, true)]
		[InlineData(Machine.AMD64, ComImageFlags.ILOnly | ComImageFlags.Bit32Required | ComImageFlags.Bit32Preferred, false)]
		[InlineData(Machine.AMD64, ComImageFlags.ILOnly, false)]
		[InlineData(Machine.I386, ComImageFlags.ILOnly | ComImageFlags.Bit32Required, false)]
		public void Bit32RequiredInA64BitFileIsAWarning(Machine machine, ComImageFlags flags, bool expected) {
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class C { }").Image);

			var warnings = GetWarnings(module, changeOptions: options => {
				options.PEHeadersOptions.Machine = machine;
				options.Cor20HeaderOptions.Flags = flags;
			});

			Assert.Equal(expected, warnings.Any(a => a.Contains("Bit32Required")));
			Assert.Equal(expected ? 1 : 0, warnings.Count);
		}

		// A method with native code
		static byte[] CreateNativeMethodImage() {
			var image = IlAssembler.Assemble(VTable).Image;
			using var module = ModuleDefMD.Load(image);
			var method = module.Find("C", isReflectionName: true)!.FindMethod("M")!;
			module.VTableFixups = null;
			method.MethodBody = new dnlib.DotNet.Emit.NativeMethodBody(method.RVA);
			method.ImplAttributes = MethodImplAttributes.Native | MethodImplAttributes.Unmanaged | MethodImplAttributes.PreserveSig;
			var stream = new MemoryStream();
			module.NativeWrite(stream);
			return stream.ToArray();
		}

		[Theory, InlineData(false), InlineData(true)]
		public void NativeBodyOfAnotherModuleIsAWarning(bool nativeWriter) {
			using var source = ModuleDefMD.Load(CreateNativeMethodImage());
			using var module = ModuleDefMD.Load(IlAssembler.Assemble(Address).Image);
			var method = source.Find("C", isReflectionName: true)!.FindMethod("M")!;
			Assert.NotNull(method.NativeBody);
			method.DeclaringType = null;
			method.MethodSig = MethodSig.CreateStatic(module.CorLibTypes.Int32, module.CorLibTypes.Int32);
			module.Find("C", isReflectionName: true)!.Methods.Add(method);

			LogCollector Write() {
				var logger = new LogCollector();
				if (nativeWriter)
					module.NativeWrite(new MemoryStream(), new(module, optimizeImageSize: true) { Logger = logger });
				else
					module.Write(new MemoryStream(), new ModuleWriterOptions(module) { Logger = logger });
				Assert.Empty(logger.Errors);
				return logger;
			}
			const string message = "native body that's in the file of another module";
			Assert.Single(Write().Warnings, a => a.Contains(message, StringComparison.Ordinal));
			// The user added the code
			method.MethodBody = new dnlib.DotNet.Emit.NativeMethodBody((RVA)0x12345);
			Assert.DoesNotContain(Write().Warnings, a => a.Contains(message, StringComparison.Ordinal));
		}

		[Fact]
		public void NativeCodeIsAWarning() {
			using var module = ModuleDefMD.Load(CreateNativeMethodImage());
			LogCollector Write() {
				var logger = new LogCollector();
				module.Write(new MemoryStream(), new ModuleWriterOptions(module) { Logger = logger });
				Assert.Empty(logger.Errors);
				return logger;
			}
			Assert.Contains("methods with native code", Assert.Single(Write().Warnings), StringComparison.Ordinal);
			// The user added the code
			module.Find("C", isReflectionName: true)!.FindMethod("M")!.MethodBody = new dnlib.DotNet.Emit.NativeMethodBody((RVA)0x12345);
			Assert.Empty(Write().Warnings);
		}
	}
}
