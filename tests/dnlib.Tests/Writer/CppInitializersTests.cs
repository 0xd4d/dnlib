// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// The C++ startup code of a C++/CLI file runs all initializers in a table of fields that must be next to each other.
	/// <see cref="ModuleWriter"/> moves the fields, so the initializers don't run (checked with files of a compiler that
	/// supports /clr:pure: <c>int x = 5;</c> was 0).
	/// </summary>
	public class CppInitializersTests {
		sealed class WarningCollector : ILogger {
			public readonly List<string> Warnings = new List<string>();
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) => Warnings.Add(format);
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent != LoggerEvent.Warning;
		}

		static byte[] CreateModule(string fieldName) {
			var image = CSharpCompiler.Compile("public class C { }").Image;
			using (var module = ModuleDefMD.Load(image)) {
				var field = new FieldDefUser(fieldName, new FieldSig(module.CorLibTypes.Int32), FieldAttributes.Assembly | FieldAttributes.Static) {
					HasFieldRVA = true,
					InitialValue = new byte[4],
				};
				module.GlobalType!.Fields.Add(field);
				var stream = new MemoryStream();
				module.Write(stream);
				return stream.ToArray();
			}
		}

		// Fixed in this commit: there was no warning
		[Theory]
		[InlineData("__xc_ma_a", false, true)]
		[InlineData("__xc_ma_a", true, false)]
		[InlineData("other", false, false)]
		public void ModuleWriterLogsAWarning(string fieldName, bool nativeWrite, bool expected) {
			var logger = new WarningCollector();
			using (var module = ModuleDefMD.Load(CreateModule(fieldName))) {
				if (nativeWrite)
					module.NativeWrite(new MemoryStream(), new NativeModuleWriterOptions(module, optimizeImageSize: true) { Logger = logger });
				else
					module.Write(new MemoryStream(), new ModuleWriterOptions(module) { Logger = logger });
			}
			Assert.Equal(expected, logger.Warnings.Any(a => a.Contains("NativeWrite()")));
		}
	}
}
