// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using dnlib.DotNet;
using dnlib.IO;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// A <see cref="DataReaderFactory"/> with PDB data that is given to a module (in
	/// <see cref="ModuleCreationOptions.PdbFileOrData"/> or with <c>LoadPdb()</c>) is owned by the module from the
	/// start. It can be a memory mapped file, and the caller can't know whether it must dispose it after an
	/// exception, so it's disposed exactly once whatever happens.
	/// </summary>
	public class PdbDataOwnershipTests {
		sealed class TrackingFactory : DataReaderFactory {
			readonly DataReaderFactory factory = ByteArrayDataReaderFactory.Create(new byte[] { 1, 2, 3, 4 }, filename: null);
			public int DisposeCount;

			public override string? Filename => null;
			public override uint Length => factory.Length;
			public override DataReader CreateReader(uint offset, uint length) => factory.CreateReader(offset, length);
			public override void Dispose() => DisposeCount++;
		}

		static byte[] CreateModuleImage() {
			var module = new ModuleDefUser("test.dll");
			var stream = new MemoryStream();
			module.Write(stream);
			return stream.ToArray();
		}

		static ModuleCreationOptions Options(TrackingFactory pdbData) => new ModuleCreationOptions { PdbFileOrData = pdbData };

		[Fact]
		public void DisposedIfTheDataIsNotAModule() {
			var pdbData = new TrackingFactory();

			Assert.Throws<BadImageFormatException>(() => ModuleDefMD.Load(new byte[100], Options(pdbData)));

			Assert.Equal(1, pdbData.DisposeCount);
		}

		[Fact]
		public void DisposedIfTheFileDoesNotExist() {
			var pdbData = new TrackingFactory();
			var fileName = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".dll");

			Assert.ThrowsAny<IOException>(() => ModuleDefMD.Load(fileName, Options(pdbData)));

			Assert.Equal(1, pdbData.DisposeCount);
		}

		[Fact]
		public void DisposedIfTheStreamIsNull() {
			var pdbData = new TrackingFactory();

			Assert.Throws<ArgumentNullException>(() => ModuleDefMD.Load((Stream)null!, Options(pdbData)));

			Assert.Equal(1, pdbData.DisposeCount);
		}

		[Fact]
		public void DisposedIfTheAssemblyCanNotBeLoaded() {
			var pdbData = new TrackingFactory();

			Assert.Throws<BadImageFormatException>(() => AssemblyDef.Load(new byte[100], Options(pdbData)));

			Assert.Equal(1, pdbData.DisposeCount);
		}

		// The module is created, the data isn't a PDB: it's disposed when it's rejected, not again later
		[Fact]
		public void DisposedOnceIfTheDataIsNotAPdb() {
			var pdbData = new TrackingFactory();

			using (var module = ModuleDefMD.Load(CreateModuleImage(), Options(pdbData))) {
				Assert.Null(module.PdbState);
				Assert.Equal(1, pdbData.DisposeCount);
			}

			Assert.Equal(1, pdbData.DisposeCount);
		}

		[Fact]
		public void LoadPdbDisposesItIfTheModuleIsDisposed() {
			var pdbData = new TrackingFactory();
			var module = ModuleDefMD.Load(CreateModuleImage());
			module.Dispose();

			Assert.ThrowsAny<Exception>(() => module.LoadPdb(pdbData));

			Assert.Equal(1, pdbData.DisposeCount);
		}
	}
}
