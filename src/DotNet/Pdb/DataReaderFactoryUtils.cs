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
				return ByteArrayDataReaderFactory.Create(ReadAllBytes(filename), filename);
			}
			catch (IOException) {
			}
			catch (NotSupportedException) {
			}
			catch (UnauthorizedAccessException) {
			}
			catch (SecurityException) {
			}
			return null;
		}

		// A pipe can't seek (Mono's File.ReadAllBytes() throws), it's read to the end
		static byte[] ReadAllBytes(string filename) {
			using (var stream = new FileStream(filename, FileMode.Open, FileAccess.Read, FileShare.Read)) {
				if (stream.CanSeek)
					return File.ReadAllBytes(filename);
				var memory = new MemoryStream();
				var buffer = new byte[0x10000];
				int read;
				while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
					memory.Write(buffer, 0, read);
				return memory.ToArray();
			}
		}
	}
}
