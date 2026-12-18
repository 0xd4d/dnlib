// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics;
using System.Text;
using dnlib.IO;

namespace dnlib.DotNet.MD {
	/// <summary>
	/// A metadata stream header
	/// </summary>
	[DebuggerDisplay("O:{Offset} L:{StreamSize} {Name}")]
	public sealed class StreamHeader : FileSection {
		/// <summary>
		/// The offset of the stream relative to the start of the metadata header
		/// </summary>
		public uint Offset { get; }

		/// <summary>
		/// The size of the stream
		/// </summary>
		public uint StreamSize { get; }

		/// <summary>
		/// The name of the stream
		/// </summary>
		public string Name { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="reader">PE file reader pointing to the start of this section</param>
		/// <param name="verify">Verify section</param>
		/// <exception cref="BadImageFormatException">Thrown if verification fails</exception>
		public StreamHeader(ref DataReader reader, bool verify)
			: this(ref reader, verify, verify, CLRRuntimeReaderKind.CLR, out _) {
		}

		internal StreamHeader(ref DataReader reader, bool throwOnError, bool verify, CLRRuntimeReaderKind runtime, out bool failedVerification) {
			failedVerification = false;
			SetStartOffset(ref reader);
			Offset = reader.ReadUInt32();
			StreamSize = reader.ReadUInt32();
			Name = ReadString(ref reader, 32, verify, ref failedVerification);
			SetEndoffset(ref reader);
			if (runtime == CLRRuntimeReaderKind.Mono) {
				if (Offset > reader.Length)
					Offset = reader.Length;
				// Mono ignores the size (eg. it can be 0 or max value) so set it to the max possible value
				StreamSize = reader.Length - Offset;
			}
			if (verify && unchecked(Offset + StreamSize) < Offset)
				failedVerification = true;
			if (throwOnError && failedVerification)
				throw new BadImageFormatException("Invalid stream header");
		}

		internal StreamHeader(uint offset, uint streamSize, string name) {
			Offset = offset;
			StreamSize = streamSize;
			Name = name ?? throw new ArgumentNullException(nameof(name));
		}

		// Max number of chars that are kept of a name that is longer than the CLR allows, read without verification.
		// The reader can read to the end of the file, so the whole name isn't kept. Real names have at most 31 bytes.
		const int MaxUnverifiedNameLength = 1024;

		// Like System.Reflection.Metadata (and Mono), the name ends at its NUL byte even if it's longer than maxLen,
		// and the next header starts after the NUL byte, aligned to 4. The CLR requires a NUL byte in the first maxLen
		// bytes, so a longer name fails verification.
		static string ReadString(ref DataReader reader, int maxLen, bool verify, ref bool failedVerification) {
			var origPos = reader.Position;
			// With verification, a longer name fails verification and isn't used
			int maxKeep = verify ? maxLen : MaxUnverifiedNameLength;
			var sb = new StringBuilder(maxLen);
			uint length = 0;
			bool foundNul = false;
			while (reader.BytesLeft > 0) {
				byte b = reader.ReadByte();
				if (b == 0) {
					foundNul = true;
					break;
				}
				if (sb.Length < maxKeep)
					sb.Append((char)b);
				length++;
			}
			if (verify && (!foundNul || length >= (uint)maxLen))
				failedVerification = true;
			if (foundNul)
				reader.Position = (uint)Math.Min((ulong)origPos + (((ulong)length + 1 + 3) & ~3UL), reader.Length);
			return sb.ToString();
		}
	}
}
