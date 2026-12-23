// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// A table of the writer that can't be changed anymore, and the strings of the metadata header: the version
	/// string and the names of the heaps.
	/// </summary>
	public class MDTableAndMetadataHeaderTests {
		// Found by mutation testing: nothing checked that Add() throws when the table is read-only, or what the
		// messages of the three methods that change a table say.
		[Fact]
		public void ReadOnlyTableCanNotBeChanged() {
			var table = new MDTable<RawModuleRefRow>(Table.ModuleRef, RawRowEqualityComparer.Instance);
			Assert.Equal(1U, table.Add(new RawModuleRefRow(5)));
			table.SetReadOnly();
			const string expected = "Trying to modify table ModuleRef after it's been set to read-only";

			// Also a row that the table already has: Add() would just return its rid
			Assert.Equal(expected, Assert.Throws<ModuleWriterException>(() => table.Add(new RawModuleRefRow(5))).Message);
			Assert.Equal(expected, Assert.Throws<ModuleWriterException>(() => table.Add(new RawModuleRefRow(6))).Message);
			Assert.Equal(expected, Assert.Throws<ModuleWriterException>(() => table.Create(new RawModuleRefRow(5))).Message);
			Assert.Equal(expected, Assert.Throws<ModuleWriterException>(() => table.ReAddRows()).Message);
			Assert.Equal(expected, Assert.Throws<ModuleWriterException>(() => table.Reset()).Message);
			Assert.Equal(1, table.Rows);
			Assert.Equal(5U, table[1].Name);
		}

		// Found by mutation testing: the version string is written with its NUL byte, so a string with a multiple
		// of 4 chars needs 4 more bytes. The tested strings had other lengths, where the padding hides the NUL byte.
		[Theory]
		[InlineData("abcd", 8U)]
		[InlineData("v9.8.7", 8U)]
		[InlineData("abcdefg", 8U)]
		[InlineData("abcdefgh", 12U)]
		public void VersionStringIsWrittenWithItsNulByte(string version, uint expectedLength) {
			var created = new CreatedModule();
			var options = new ModuleWriterOptions(created.Module);
			options.MetadataOptions.MetadataHeaderOptions.VersionString = version;
			var stream = new MemoryStream();
			created.Module.Write(stream, options);

			using (var module = ModuleDefMD.Load(stream.ToArray())) {
				var header = module.Metadata.MetadataHeader;
				Assert.Equal(expectedLength, header.StringLength);
				Assert.Equal(version, header.VersionString);
			}
		}

		// Found by mutation testing: char 0xFF is the last one that is written as one byte, and a heap without a
		// name has an empty name.
		[Fact]
		public void HeapNameCharsUpTo0xFFAreWrittenAsOneByte() {
			Assert.Equal(new byte[] { 0xFF, 0 }, dnlib.DotNet.Writer.MetadataHeader.GetHeapNameBytes("\u00FF", out bool isValid));
			Assert.True(isValid);

			Assert.Equal(new byte[] { (byte)'?', 0 }, dnlib.DotNet.Writer.MetadataHeader.GetHeapNameBytes("\u0100", out isValid));
			Assert.False(isValid);

			Assert.Equal(new byte[] { 0 }, dnlib.DotNet.Writer.MetadataHeader.GetHeapNameBytes(null, out isValid));
			Assert.True(isValid);
		}
	}
}
