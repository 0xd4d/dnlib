// dnlib: See LICENSE.txt for more info

using dnlib.IO;

namespace dnlib.DotNet.Pdb.Managed {
	static class CStringReader {
		/// <summary>
		/// Reads a zero terminated UTF-8 string
		/// </summary>
		public static string Read(ref DataReader reader) => reader.TryReadZeroTerminatedUtf8StringKeepUnpairedSurrogates() ?? string.Empty;

		/// <summary>
		/// Reads a name that must end before <paramref name="end"/>, the end of its symbol record, so it can't come from later records
		/// </summary>
		public static string Read(ref DataReader reader, uint end) {
			var pos = reader.Position;
			if (end > reader.Length)
				end = reader.Length;
			if (pos >= end)
				return string.Empty;
			var nameReader = reader.Slice(pos, end - pos);
			var name = nameReader.TryReadZeroTerminatedUtf8StringKeepUnpairedSurrogates();
			if (name is null) {
				reader.Position = end;
				return string.Empty;
			}
			reader.Position = pos + nameReader.Position;
			return name;
		}
	}
}
