// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;
using Machine = dnlib.PE.Machine;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// <see cref="NativeModuleWriter"/> keeps the native stubs and vtables of the original file. Since this commit it can rename,
	/// renumber and remove the exported methods of the original file (<see cref="MethodDef.ExportInfo"/>). It used to ignore every
	/// change. A new exported method isn't supported, that's a warning.
	/// </summary>
	public class NativeWriterExportTests {
		const string Source = @"
public static class Functions {
	public static int A() => 1;
	public static int B() => 2;
	public static int C() => 3;
	public static int Native() => 4;
	public static int Forwarder() => 5;
	public static int NotExported() => 6;
}";
		const string ForwarderTarget = "KERNEL32.GetTickCount";
		// The original exports, ordinal and name
		static readonly string[] original = { "10 ExportA", "11 ExportB", "12", "13 NativeFunction", "15 " + ForwarderTarget };

		sealed class Logger : ILogger {
			public readonly List<string> Warnings = new List<string>();
			public readonly List<string> Errors = new List<string>();
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) =>
				(loggerEvent == LoggerEvent.Error ? Errors : Warnings).Add(string.Format(CultureInfo.InvariantCulture, format, args));
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent > LoggerEvent.Warning;
		}

		static int GetFunctionArrayOffset(PEReader peReader) {
			var headers = peReader.PEHeaders;
			Assert.True(headers.TryGetDirectoryOffset(headers.PEHeader!.ExportTableDirectory, out int directoryOffset));
			var image = peReader.GetEntireImage().GetContent();
			return ToOffset(peReader, LittleEndian.ToInt32(image.ToArray(), directoryOffset + 28));
		}

		static int ToOffset(PEReader peReader, int rva) {
			var section = peReader.PEHeaders.SectionHeaders[peReader.PEHeaders.GetContainingSectionIndex(rva)];
			return rva - section.VirtualAddress + section.PointerToRawData;
		}

		// A file with 3 exported methods, a native function (its code isn't a stub) and a forwarder
		static byte[] CreateImage(Machine machine) {
			byte[] image;
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image)) {
				var type = module.Find("Functions", isReflectionName: true)!;
				type.FindMethod("A")!.ExportInfo = new MethodExportInfo("ExportA", 10);
				type.FindMethod("B")!.ExportInfo = new MethodExportInfo("ExportB", 11);
				type.FindMethod("C")!.ExportInfo = new MethodExportInfo(12);
				type.FindMethod("Native")!.ExportInfo = new MethodExportInfo("NativeFunction", 13);
				type.FindMethod("Forwarder")!.ExportInfo = new MethodExportInfo(ForwarderTarget, 15);
				var options = new ModuleWriterOptions(module);
				options.PEHeadersOptions.Machine = machine;
				options.Cor20HeaderOptions.Flags = machine == Machine.I386 ? ComImageFlags.Bit32Required : 0;
				options.ModuleKind = ModuleKind.Dll;
				var stream = new MemoryStream();
				module.Write(stream, options);
				image = stream.ToArray();
			}
			using (var peReader = new PEReader(new MemoryStream(image))) {
				int functions = GetFunctionArrayOffset(peReader);
				// Native: the address of the .NET header. Forwarder: the address of its name, which is in the export directory
				LittleEndian.GetBytes(peReader.PEHeaders.PEHeader!.CorHeaderTableDirectory.RelativeVirtualAddress).CopyTo(image, functions + 3 * 4);
				var directory = peReader.PEHeaders.PEHeader.ExportTableDirectory;
				var name = Encoding.ASCII.GetBytes(ForwarderTarget + "\0");
				int start = ToOffset(peReader, directory.RelativeVirtualAddress);
				int nameOffset = Enumerable.Range(start, image.Length - start - name.Length).First(a => image.Skip(a).Take(name.Length).SequenceEqual(name));
				int nameRva = nameOffset - start + directory.RelativeVirtualAddress;
				LittleEndian.GetBytes(nameRva).CopyTo(image, functions + 5 * 4);
				// ModuleWriter's directory size doesn't have the names. A forwarder's address must be in the directory.
				int sizeOffset = peReader.PEHeaders.PEHeaderStartOffset + (peReader.PEHeaders.PEHeader.Magic == PEMagic.PE32 ? 96 : 112) + 4;
				LittleEndian.GetBytes(nameRva + name.Length - directory.RelativeVirtualAddress).CopyTo(image, sizeOffset);
			}
			return image;
		}

		static string[] GetExports(byte[] image) =>
			PEExports.GetFunctions(image).Select(a => a.Value is null ? a.Key.ToString(CultureInfo.InvariantCulture) : $"{a.Key} {a.Value}").ToArray();

		// The RVA of every exported function, or the string if it's a forwarder. Key = ordinal
		static Dictionary<int, string> GetTargets(byte[] image) {
			var targets = new Dictionary<int, string>();
			using (var peReader = new PEReader(new MemoryStream(image))) {
				var directory = peReader.PEHeaders.PEHeader!.ExportTableDirectory;
				int functions = GetFunctionArrayOffset(peReader);
				int directoryOffset = ToOffset(peReader, directory.RelativeVirtualAddress);
				int ordinalBase = LittleEndian.ToInt32(image, directoryOffset + 16);
				int count = LittleEndian.ToInt32(image, directoryOffset + 20);
				for (int i = 0; i < count; i++) {
					int rva = LittleEndian.ToInt32(image, functions + i * 4);
					if (rva == 0)
						continue;
					if (rva >= directory.RelativeVirtualAddress && rva < directory.RelativeVirtualAddress + directory.Size) {
						int offset = ToOffset(peReader, rva);
						targets.Add(ordinalBase + i, Encoding.ASCII.GetString(image, offset, Array.IndexOf(image, (byte)0, offset) - offset));
					}
					else
						targets.Add(ordinalBase + i, rva.ToString("X", CultureInfo.InvariantCulture));
				}
			}
			return targets;
		}

		static byte[] NativeWrite(byte[] image, Action<TypeDef> change, Logger logger) {
			using (var module = ModuleDefMD.Load(image)) {
				change(module.Find("Functions", isReflectionName: true)!);
				var stream = new MemoryStream();
				module.NativeWrite(stream, new NativeModuleWriterOptions(module, optimizeImageSize: true) { Logger = logger });
				return stream.ToArray();
			}
		}

		static MethodExportInfo? GetExportInfo(TypeDef type, string name) => type.FindMethod(name)!.ExportInfo;

		static void Check(byte[] image, byte[] written, string[] expected, Dictionary<int, int> newToOldOrdinal, string[] expectedExportInfos) {
			Assert.Equal(expected, GetExports(written));
			// Every export still has its function
			var oldTargets = GetTargets(image);
			var newTargets = GetTargets(written);
			Assert.Equal(expected.Length, newTargets.Count);
			foreach (var kv in newTargets)
				Assert.Equal(oldTargets[newToOldOrdinal.TryGetValue(kv.Key, out int oldOrdinal) ? oldOrdinal : kv.Key], kv.Value);
			// The loader does a binary search
			var names = PEExports.GetNames(written);
			Assert.Equal(names.OrderBy(a => a, StringComparer.Ordinal), names);
			using (var module = ModuleDefMD.Load(written)) {
				Assert.Equal(expectedExportInfos, module.Find("Functions", isReflectionName: true)!.Methods.Where(a => a.ExportInfo is not null)
					.Select(a => $"{a.Name} {a.ExportInfo!.Ordinal} {a.ExportInfo.Name}"));
			}
		}
		static readonly Dictionary<int, int> sameOrdinals = new Dictionary<int, int>();

		[Fact]
		public void CreatedFileHasAllKindsOfExports() {
			var image = CreateImage(Machine.AMD64);
			Assert.Equal(original, GetExports(image));
			Assert.Equal(ForwarderTarget, GetTargets(image)[15]);
			using (var module = ModuleDefMD.Load(image)) {
				var type = module.Find("Functions", isReflectionName: true)!;
				Assert.Equal(new[] { "A", "B", "C" }, type.Methods.Where(a => a.ExportInfo is not null).Select(a => a.Name.String));
			}
		}

		[Fact]
		public void ExportDirectoryIsNotChangedIfNoExportWasChanged() {
			var image = CreateImage(Machine.AMD64);
			var logger = new Logger();
			// Equal export info isn't a change
			var written = NativeWrite(image, type => type.FindMethod("A")!.ExportInfo = new MethodExportInfo("ExportA"), logger);
			using (var oldReader = new PEReader(new MemoryStream(image)))
			using (var newReader = new PEReader(new MemoryStream(written)))
				Assert.Equal(oldReader.PEHeaders.PEHeader!.ExportTableDirectory, newReader.PEHeaders.PEHeader!.ExportTableDirectory);
			Check(image, written, original, sameOrdinals, new[] { "A 10 ExportA", "B 11 ExportB", "C 12 " });
			Assert.Empty(logger.Warnings);
			Assert.Empty(logger.Errors);
		}

		static List<int> Find(byte[] data, byte[] pattern) =>
			Enumerable.Range(0, data.Length - pattern.Length + 1).Where(a => data[a] == pattern[0] && data.Skip(a).Take(pattern.Length).SequenceEqual(pattern)).ToList();

		// ilasm writes the name with the bytes of the source file, eg. in an ANSI code page. Both names here are "Export\uFFFD".
		// Fixed in this commit: ModuleWriter wrote U+FFFD, and reported an error since it's the same name.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ExportNamesThatAreNotValidUtf8AreKept(bool nativeWrite) {
			byte[] name1 = [.. Encoding.ASCII.GetBytes("Export"), 0xE9, 0], name2 = [.. Encoding.ASCII.GetBytes("Export"), 0xEA, 0];
			var image = CreateImage(Machine.AMD64);
			name1.CopyTo(image, Assert.Single(Find(image, Encoding.ASCII.GetBytes("ExportA\0"))));
			name2.CopyTo(image, Assert.Single(Find(image, Encoding.ASCII.GetBytes("ExportB\0"))));

			var logger = new Logger();
			byte[] written;
			using (var module = ModuleDefMD.Load(image)) {
				var type = module.Find("Functions", isReflectionName: true)!;
				Assert.Equal("Export\uFFFD", type.FindMethod("A")!.ExportInfo!.Name);
				Assert.Equal("Export\uFFFD", type.FindMethod("B")!.ExportInfo!.Name);
				// A name that's changed is written as UTF-8
				type.FindMethod("C")!.ExportInfo!.Name = "\u00E9";
				var stream = new MemoryStream();
				if (nativeWrite)
					module.NativeWrite(stream, new NativeModuleWriterOptions(module, optimizeImageSize: true) { Logger = logger });
				else
					module.Write(stream, new ModuleWriterOptions(module) { Logger = logger });
				written = stream.ToArray();
			}

			Assert.Empty(logger.Errors);
			var names = PEExports.GetFunctions(written);
			Assert.Equal("Export\uFFFD", names[10]);
			Assert.Equal("Export\uFFFD", names[11]);
			Assert.Equal("\u00E9", names[12]);
			// NativeModuleWriter can leave the old names in the file
			Assert.NotEmpty(Find(written, name1));
			Assert.NotEmpty(Find(written, name2));
			using (var module = ModuleDefMD.Load(written))
				Assert.Equal(new[] { "A 10", "B 11", "C 12" }, module.Find("Functions", isReflectionName: true)!.Methods.Where(a => a.ExportInfo is not null).Select(a => $"{a.Name} {a.ExportInfo!.Ordinal}"));
		}

		// The offsets of the RVAs of the names
		static int GetNamesOffset(PEReader peReader) {
			var directory = ToOffset(peReader, peReader.PEHeaders.PEHeader!.ExportTableDirectory.RelativeVirtualAddress);
			return ToOffset(peReader, LittleEndian.ToInt32(peReader.GetEntireImage().GetContent().ToArray(), directory + 32));
		}

		// Fixed in this commit: each export decoded the name again. A small file with many exports that use one long name
		// used many GBs.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ExportsWithTheSameNameShareTheString(bool isValidUtf8) {
			var image = CreateImage(Machine.AMD64);
			if (!isValidUtf8)
				image[Assert.Single(Find(image, Encoding.ASCII.GetBytes("ExportA\0"))) + 6] = 0xE9;
			using (var peReader = new PEReader(new MemoryStream(image))) {
				int names = GetNamesOffset(peReader);
				Array.Copy(image, names, image, names + 4, 4);
			}
			using (var module = ModuleDefMD.Load(image)) {
				var type = module.Find("Functions", isReflectionName: true)!;
				var name = type.FindMethod("A")!.ExportInfo!.Name;
				Assert.Equal(isValidUtf8 ? "ExportA" : "Export\uFFFD", name);
				Assert.Same(name, type.FindMethod("B")!.ExportInfo!.Name);
			}
		}

		// Fixed in this commit: the ordinals were added again for each table. N exports with the same slot and M tables with that
		// slot have N * M ordinals, a file of 1 MB could have billions.
		[Fact]
		public void OrdinalsOfOverlappingVtablesAreOnlyAddedOnce() {
			const int copies = 20;
			var image = CreateImage(Machine.AMD64);
			using (var peReader = new PEReader(new MemoryStream(image))) {
				var headers = peReader.PEHeaders;
				var fixups = headers.CorHeader!.VtableFixupsDirectory;
				var table = image.Skip(ToOffset(peReader, fixups.RelativeVirtualAddress)).Take(fixups.Size).ToArray();
				// Write the copies after the section's data
				var section = headers.SectionHeaders.First(a => a.SizeOfRawData - a.VirtualSize >= copies * table.Length + 8);
				int start = (section.VirtualSize + 7) & ~7;
				for (int i = 0; i < copies; i++)
					table.CopyTo(image, section.PointerToRawData + start + i * table.Length);
				// VTableFixups is at offset 48 in the .NET header
				LittleEndian.GetBytes(section.VirtualAddress + start).CopyTo(image, headers.CorHeaderStartOffset + 48);
				LittleEndian.GetBytes(copies * table.Length).CopyTo(image, headers.CorHeaderStartOffset + 52);
			}
			using (var module = ModuleDefMD.Load(image)) {
				var functions = new MethodExportInfoProvider(module, keepFunctions: true).Functions!;
				Assert.Equal(new[] { "A 10", "B 11", "C 12" }, functions.Select(a => $"{((MethodDef)module.ResolveToken(a.Token)!).Name} {string.Join(",", a.Ordinals)}"));
			}
		}

		// Fixed in this commit: the search for the end of a name without a terminator wasn't counted, so many names could search
		// the rest of the file again and again
		[Fact]
		public void ExportNamesWithoutATerminatorAreNotSearchedAgainAndAgain() {
			var image = CreateImage(Machine.ARM64);
			// Nothing after the start of this data is 0
			int end = image.Length;
			using (var peReader = new PEReader(new MemoryStream(image))) {
				int names = GetNamesOffset(peReader);
				var last = peReader.PEHeaders.SectionHeaders.OrderBy(a => a.PointerToRawData).Last();
				Assert.Equal(end, last.PointerToRawData + last.SizeOfRawData);
				const int extra = 0x10000;
				Array.Resize(ref image, end + extra);
				for (int i = end; i < image.Length; i++)
					image[i] = 0xFF;
				// The new data is in the last section
				int header = peReader.PEHeaders.PEHeaderStartOffset + peReader.PEHeaders.CoffHeader.SizeOfOptionalHeader + peReader.PEHeaders.SectionHeaders.IndexOf(last) * 40;
				LittleEndian.GetBytes(last.SizeOfRawData + extra).CopyTo(image, header + 8);
				LittleEndian.GetBytes(last.SizeOfRawData + extra).CopyTo(image, header + 16);
				// Both names have the same address: MethodExportInfoProvider only reads it once
				for (int i = 0; i < 2; i++)
					LittleEndian.GetBytes(last.VirtualAddress + last.SizeOfRawData).CopyTo(image, names + i * 4);
			}

			var logger = new Logger();
			NativeWrite(image, type => type.FindMethod("C")!.ExportInfo!.Ordinal = 20, logger);
			Assert.Equal(new[] { "Could not read the original export directory, no export was changed" }, logger.Errors);
		}

		[Theory, InlineData(Machine.I386), InlineData(Machine.AMD64), InlineData(Machine.ARM64)]
		public void ExportsCanBeRenamedRenumberedAndRemoved(Machine machine) {
			var image = CreateImage(machine);
			var logger = new Logger();
			var written = NativeWrite(image, type => {
				// The new name is sorted after the others, and the ordinal is kept
				GetExportInfo(type, "A")!.Name = "zNewName";
				GetExportInfo(type, "A")!.Ordinal = null;
				type.FindMethod("B")!.ExportInfo = null;
				// Lower than the lowest one, and it gets a name
				type.FindMethod("C")!.ExportInfo = new MethodExportInfo("ExportC", 3);
			}, logger);
			Check(image, written, new[] { "3 ExportC", "10 zNewName", "13 NativeFunction", "15 " + ForwarderTarget },
				new Dictionary<int, int> { [3] = 12 }, new[] { "A 10 zNewName", "C 3 ExportC" });
			Assert.Empty(logger.Warnings);
			Assert.Empty(logger.Errors);

			// It can be written again
			var again = NativeWrite(written, type => type.FindMethod("A")!.ExportInfo = new MethodExportInfo(10), logger);
			Check(written, again, new[] { "3 ExportC", "10", "13 NativeFunction", "15 " + ForwarderTarget }, sameOrdinals, new[] { "A 10 ", "C 3 ExportC" });
			Assert.Empty(logger.Errors);
		}

		[Fact]
		public void TwoMethodsCanSwapTheirNamesAndOrdinals() {
			var image = CreateImage(Machine.AMD64);
			var logger = new Logger();
			var written = NativeWrite(image, type => {
				var a = GetExportInfo(type, "A");
				type.FindMethod("A")!.ExportInfo = GetExportInfo(type, "B");
				type.FindMethod("B")!.ExportInfo = a;
			}, logger);
			Check(image, written, original, new Dictionary<int, int> { [10] = 11, [11] = 10 }, new[] { "A 11 ExportB", "B 10 ExportA", "C 12 " });
			Assert.Empty(logger.Errors);
		}

		[Fact]
		public void FileHasNoExportDirectoryIfAllExportsAreRemoved() {
			byte[] image;
			using (var module = ModuleDefMD.Load(Fixtures.Fixtures.Exports.Image)) {
				module.GetTypes().SelectMany(a => a.Methods).Single(a => a.ExportInfo is not null).ExportInfo = null;
				var stream = new MemoryStream();
				module.NativeWrite(stream, new NativeModuleWriterOptions(module, optimizeImageSize: true));
				image = stream.ToArray();
			}
			using (var peReader = new PEReader(new MemoryStream(image))) {
				Assert.Equal(0, peReader.PEHeaders.PEHeader!.ExportTableDirectory.RelativeVirtualAddress);
				Assert.Equal(0, peReader.PEHeaders.PEHeader.ExportTableDirectory.Size);
			}
		}

		[Theory]
		[InlineData("name of another method", "Exported method name ExportB is already used")]
		[InlineData("name of a native function", "Exported method name NativeFunction is already used")]
		[InlineData("ordinal of a native function", "Exported method ordinal 13 is already used")]
		[InlineData("empty name", "Exported method name is empty or contains a NUL char")]
		[InlineData("name with a NUL char", "Exported method name is empty or contains a NUL char")]
		public void InvalidChangeIsAnErrorAndNoExportIsChanged(string change, string expectedError) {
			var image = CreateImage(Machine.AMD64);
			var logger = new Logger();
			var written = NativeWrite(image, type => {
				type.FindMethod("A")!.ExportInfo = change switch {
					"name of another method" => new MethodExportInfo("ExportB"),
					"name of a native function" => new MethodExportInfo("NativeFunction"),
					"ordinal of a native function" => new MethodExportInfo("ExportA", 13),
					"empty name" => new MethodExportInfo(""),
					"name with a NUL char" => new MethodExportInfo("a\0b"),
					_ => throw new ArgumentException(change),
				};
				type.FindMethod("B")!.ExportInfo = change == "name of another method" ? GetExportInfo(type, "B") : null;
			}, logger);
			Assert.Contains(expectedError, Assert.Single(logger.Errors), StringComparison.Ordinal);
			Assert.Equal(original, GetExports(written));
		}

		[Fact]
		public void UnsupportedChangesAreWarnings() {
			var image = CreateImage(Machine.AMD64);
			var logger = new Logger();
			var written = NativeWrite(image, type => {
				type.FindMethod("NotExported")!.ExportInfo = new MethodExportInfo("New");
				GetExportInfo(type, "A")!.Options |= MethodExportInfoOptions.CallMostDerived;
				GetExportInfo(type, "A")!.Name = "Renamed";
			}, logger);
			Assert.Empty(logger.Errors);
			Assert.Equal(2, logger.Warnings.Count);
			Assert.Contains(logger.Warnings, a => a.Contains("The method isn't exported", StringComparison.Ordinal) && a.Contains("NotExported", StringComparison.Ordinal));
			Assert.Contains(logger.Warnings, a => a.Contains("options of an exported method can't be changed", StringComparison.Ordinal));
			// The supported change is written
			Check(image, written, new[] { "10 Renamed", "11 ExportB", "12", "13 NativeFunction", "15 " + ForwarderTarget }, sameOrdinals, new[] { "A 10 Renamed", "B 11 ExportB", "C 12 " });

			// Also a file without any exports
			logger = new Logger();
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image)) {
				module.Find("Functions", isReflectionName: true)!.FindMethod("A")!.ExportInfo = new MethodExportInfo("A");
				module.NativeWrite(new MemoryStream(), new NativeModuleWriterOptions(module, optimizeImageSize: true) { Logger = logger });
			}
			Assert.Contains("The method isn't exported", Assert.Single(logger.Warnings), StringComparison.Ordinal);
		}
	}
}
