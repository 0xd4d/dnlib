// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// Each number of an assembly's or an assembly reference's version is 16 bits in the metadata. A
	/// <see cref="Version"/> number can be bigger: that's an error, it used to be written with its low 16 bits
	/// without an error.
	/// </summary>
	public class AssemblyVersionLimitTests {
		sealed class RecordingLogger : ILogger {
			public readonly List<string> Errors = new List<string>();
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				if (loggerEvent == LoggerEvent.Error)
					Errors.Add(string.Format(CultureInfo.InvariantCulture, format, args));
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => false;
		}

		static CreatedModule CreateModuleWithAssemblyRef(Version version) {
			var created = new CreatedModule();
			var asmRef = new AssemblyRefUser("Other", version);
			created.AddField("F", new ClassSig(new TypeRefUser(created.Module, "Ns", "T", asmRef)));
			return created;
		}

		static Version GetAssemblyRefVersion(ModuleDefMD module) => module.GetAssemblyRefs().Single(a => a.Name == "Other").Version;

		public static TheoryData<Version> TooBigVersions() {
			var data = new TheoryData<Version>();
			data.Add(new Version(65536, 0, 0, 0));
			data.Add(new Version(1, 70000, 0, 0));
			data.Add(new Version(1, 2, 0x10000, 4));
			data.Add(new Version(1, 2, 3, int.MaxValue));
			return data;
		}

		[Theory]
		[MemberData(nameof(TooBigVersions))]
		public void AssemblyRefWithATooBigNumberIsAnError(Version version) {
			var created = CreateModuleWithAssemblyRef(version);
			var e = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains("AssemblyRef 'Other' has a version number that is bigger than 65535: " + version + ".", e.Message, StringComparison.Ordinal);
		}

		[Theory]
		[MemberData(nameof(TooBigVersions))]
		public void AssemblyWithATooBigNumberIsAnError(Version version) {
			var created = new CreatedModule();
			created.Module.Assembly!.Version = version;
			var e = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains("Assembly 'Created' has a version number that is bigger than 65535: " + version + ".", e.Message, StringComparison.Ordinal);
		}

		// If the logger doesn't throw, the low 16 bits are written, like System.Reflection.Metadata does
		[Fact]
		public void LowBitsAreWrittenAfterTheError() {
			var created = CreateModuleWithAssemblyRef(new Version(0x10001, 2, 0x20003, 4));
			created.Module.Assembly!.Version = new Version(1, 0x10002, 3, 0x10004);
			var logger = new RecordingLogger();
			var stream = new MemoryStream();
			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = logger });
			Assert.Equal(2, logger.Errors.Count);
			using var module = ModuleDefMD.Load(stream.ToArray());
			Assert.Equal(new Version(1, 2, 3, 4), GetAssemblyRefVersion(module));
			Assert.Equal(new Version(1, 2, 3, 4), module.Assembly!.Version);
		}

		// 65535 is the biggest number, and a number without a value (-1) is written as 65535
		[Theory]
		[InlineData(65535, 65535, 65535, 65535)]
		[InlineData(1, 2, -1, -1)]
		[InlineData(1, 2, 3, -1)]
		public void BiggestNumberAndNumbersWithoutAValueAreWritten(int major, int minor, int build, int revision) {
			var version = build < 0 ? new Version(major, minor) : revision < 0 ? new Version(major, minor, build) : new Version(major, minor, build, revision);
			var created = CreateModuleWithAssemblyRef(version);
			created.Module.Assembly!.Version = version;
			using var module = created.WriteAndRead();
			var expected = new Version(major, minor, build < 0 ? 65535 : build, revision < 0 ? 65535 : revision);
			Assert.Equal(expected, GetAssemblyRefVersion(module));
			Assert.Equal(expected, module.Assembly!.Version);
		}
	}
}
