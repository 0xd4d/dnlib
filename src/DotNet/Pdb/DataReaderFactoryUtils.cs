// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Security;
using dnlib.IO;

namespace dnlib.DotNet.Pdb {
	static class DataReaderFactoryUtils {
		/// <param name="filename">The PDB file</param>
		/// <param name="isFoundFile"><c>true</c> if dnlib found it (eg. next to the module): a link to a pipe isn't
		/// read. A file the user gives can be one (eg. bash's process substitution).</param>
		public static DataReaderFactory? TryCreateDataReaderFactory(string filename, bool isFoundFile) {
			try {
				// An empty file isn't a PDB file, and a FIFO (its size is 0) or a link to a pipe would block the open
				if (isFoundFile ? !RegularFile.HasData(filename) : !File2.Exists(filename) || RegularFile.IsEmpty(filename))
					return null;
				// Don't use memory mapped I/O
				return ByteArrayDataReaderFactory.Create(RegularFile.ReadAllBytes(filename), filename);
			}
			catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or SecurityException) {
			}
			return null;
		}
	}
}
