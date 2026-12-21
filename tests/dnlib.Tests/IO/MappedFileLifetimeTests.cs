// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using dnlib.DotNet;
using dnlib.IO;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.IO {
	/// <summary>
	/// A module that's loaded from a file is memory mapped, and the finalizer of the object that mapped the file unmaps
	/// it. A <see cref="DataReader"/> reads the mapped memory, so the file must stay mapped while there's a reader, also
	/// if nothing has a reference to the module any more.
	/// </summary>
	public class MappedFileLifetimeTests {
		static readonly byte[] resourceData = Enumerable.Range(0, 5000).Select(a => (byte)(a * 7)).ToArray();

		static string CreateFile(TempDirectory dir) {
			var module = new ModuleDefUser("test.dll");
			module.Resources.Add(new EmbeddedResource("data", resourceData));
			var fileName = dir.GetPath("test.dll");
			module.Write(fileName);
			return fileName;
		}

		static bool IsMapped(string fileName) => MemoryMappedDataReaderFactory.GetMappedFilenames().Contains(Path.GetFullPath(fileName));

		static void Collect() {
			for (int i = 0; i < 2; i++) {
				GC.Collect();
				GC.WaitForPendingFinalizers();
			}
			GC.Collect();
		}

		// Not inlined: no reference to the module may be left on the stack of the caller
		[MethodImpl(MethodImplOptions.NoInlining)]
		static DataReader GetReader(string fileName) {
			var module = ModuleDefMD.Load(fileName);
			Assert.True(IsMapped(fileName));
			return ((EmbeddedResource)module.Resources.Single()).CreateReader();
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		static Stream GetStream(string fileName) => GetReader(fileName).AsStream();

		[MethodImpl(MethodImplOptions.NoInlining)]
		static byte[] ReadAfterCollection(string fileName) {
			var reader = GetReader(fileName);
			Collect();
			// Reading unmapped memory would crash the process
			Assert.True(IsMapped(fileName));
			return reader.ToArray();
		}

		// Fixed in this commit: the file was unmapped when the module was garbage collected
		[Fact]
		public void FileIsMappedWhileThereIsAReader() {
			using (var dir = new TempDirectory())
				Assert.Equal(resourceData, ReadAfterCollection(CreateFile(dir)));
		}

		// Fixed in this commit: the file was unmapped when the module was garbage collected
		[Fact]
		public void FileIsMappedWhileThereIsAStream() {
			using (var dir = new TempDirectory()) {
				var fileName = CreateFile(dir);
				var stream = GetStream(fileName);
				Collect();
				// Reading unmapped memory would crash the process
				Assert.True(IsMapped(fileName));
				var data = new MemoryStream();
				stream.CopyTo(data);
				Assert.Equal(resourceData, data.ToArray());
			}
		}

		// A reader mustn't keep the file mapped for ever
		[Fact]
		public void FileIsUnmappedAfterTheLastReader() {
			Assert.SkipWhen(TestRuntime.IsMono, "Mono's garbage collector can find old references on the stack");
			using (var dir = new TempDirectory()) {
				var fileName = CreateFile(dir);
				Assert.Equal(resourceData, ReadAfterCollection(fileName));
				Collect();
				Assert.False(IsMapped(fileName));
			}
		}
	}
}
