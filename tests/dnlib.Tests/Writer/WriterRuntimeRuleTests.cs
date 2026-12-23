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
			using (var peReader = new PEReader(new MemoryStream(image)))
				return peReader.GetSectionData((int)rva).GetContent(0, size).ToArray();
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
			using (var module = ModuleDefMD.Load(image)) {
				var type = module.Find("C", isReflectionName: true)!;
				var changed = type.FindMethod("Small")!;
				changed.Body = type.FindMethod("Big")!.Body;
				uint oldRva = (uint)changed.RVA;
				Assert.NotEqual(0U, oldRva);
				var written = NativeWrite(module);
				// Nothing else was written there
				Assert.Equal(ReadAt(image, oldRva, 16), ReadAt(written, oldRva, 16));
				using (var loaded = new LoadedAssembly(written)) {
					var c = loaded.Assembly.GetType("C")!;
					Assert.Equal(2, c.GetMethod("Next")!.Invoke(null, null));
					Assert.Equal(1234567 + 2 * 12351, c.GetMethod("Big")!.Invoke(null, new object[] { 2 }));
				}
			}
		}

		[Fact]
		public void NativeWriterDoesNotReuseTheLocationOfAMethodOfAnotherModule() {
			var values = string.Join(", ", Enumerable.Range(0, 0x4000).Select(a => ((a * 7 + 1) & 0xFF).ToString(System.Globalization.CultureInfo.InvariantCulture)));
			var image = CSharpCompiler.Compile("public class C { public static byte[] Data = new byte[] { " + values + " }; }").Image;
			var methods = string.Concat(Enumerable.Range(0, 1000).Select(a => $"public static int M{a}(int a) {{ int b = a * {a}; if (b > 100) b -= 7; else b += {a}; return b * a + 1234567; }} "));
			using (var other = ModuleDefMD.Load(CSharpCompiler.Compile("public class Other { " + methods + " }").Image))
			using (var module = ModuleDefMD.Load(image)) {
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

				using (var loaded = new LoadedAssembly(NativeWrite(module))) {
					var c = loaded.Assembly.GetType("C")!;
					Assert.Equal(data, c.GetField("Data")!.GetValue(null));
					Assert.NotNull(c.GetMethod(moved.Name)!.Invoke(null, new object[] { 1 }));
				}
			}
		}

		// Fixed in this commit: the native writer keeps the RVAs of the fields, also of a field from another module: the field had
		// other data, or its RVA wasn't in the file
		[Fact]
		public void NativeWriterWritesTheDataOfAFieldOfAnotherModule() {
			const string source = "public class C { public static int M(int i) { return new int[] { 10, 11, 12, 13, 14, 15, 16, 17, 18 }[i]; } }";
			using (var other = ModuleDefMD.Load(CSharpCompiler.Compile(source).Image))
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class D { }").Image)) {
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

				using (var written = ModuleDefMD.Load(NativeWrite(module)))
					Assert.Equal(data, written.Find("D", isReflectionName: true)!.Fields.Single().InitialValue);
			}
		}
	}
}
