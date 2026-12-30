// dnlib: See LICENSE.txt for more info

using System;
using System.IO;

namespace dnlib.IO {
	static class DataReaderFactoryFactory {
#if NET35
		static readonly bool isUnix;

		static DataReaderFactoryFactory() {
			// See http://mono-project.com/FAQ:_Technical#Mono_Platforms for platform detection.
			int p = (int)Environment.OSVersion.Platform;
			if (p is 4 or 6 or 128)
				isUnix = true;
		}
#endif

		public static DataReaderFactory Create(string fileName) {
			// A FIFO (its size is 0) would block the open: it's read like an empty file
			if (RegularFile.IsEmpty(fileName))
				return ByteArrayDataReaderFactory.Create(Array2.Empty<byte>(), fileName);
			var creator = CreateDataReaderFactory(fileName);
			if (creator is not null)
				return creator;

			return ByteArrayDataReaderFactory.Create(RegularFile.ReadAllBytes(fileName), fileName);
		}

		static MemoryMappedDataReaderFactory? CreateDataReaderFactory(string fileName) {
#if NET35
			if (!isUnix)
				return MemoryMappedDataReaderFactory.CreateWindows(fileName);
			else
				return MemoryMappedDataReaderFactory.CreateUnix(fileName);
#else
			return MemoryMappedDataReaderFactory.Create(fileName);
#endif
		}
	}
}
