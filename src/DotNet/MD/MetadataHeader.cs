// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Text;
using dnlib.IO;

namespace dnlib.DotNet.MD {
	/// <summary>
	/// Represents the .NET metadata header
	/// </summary>
	/// <remarks><c>IMAGE_COR20_HEADER.Metadata</c> points to this header</remarks>
	public sealed class MetadataHeader : FileSection {
		/// <summary>
		/// Returns the signature (should be 0x424A5342)
		/// </summary>
		public uint Signature { get; }

		/// <summary>
		/// Returns the major version
		/// </summary>
		public ushort MajorVersion { get; }

		/// <summary>
		/// Returns the minor version
		/// </summary>
		public ushort MinorVersion { get; }

		/// <summary>
		/// Returns the reserved dword (pointer to extra header data)
		/// </summary>
		public uint Reserved1 { get; }

		/// <summary>
		/// Returns the version string length value
		/// </summary>
		public uint StringLength { get; }

		/// <summary>
		/// Returns the version string
		/// </summary>
		public string VersionString { get; }

		/// <summary>
		/// Returns the offset of <c>STORAGEHEADER</c>
		/// </summary>
		public FileOffset StorageHeaderOffset { get; }

		/// <summary>
		/// Returns the flags (reserved)
		/// </summary>
		public StorageFlags Flags { get; }

		/// <summary>
		/// Returns the reserved byte (padding)
		/// </summary>
		public byte Reserved2 { get; }

		/// <summary>
		/// Returns the number of streams
		/// </summary>
		public ushort Streams { get; }

		/// <summary>
		/// Returns all stream headers
		/// </summary>
		public IList<StreamHeader> StreamHeaders { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="reader">PE file reader pointing to the start of this section</param>
		/// <param name="verify">Verify section</param>
		/// <exception cref="BadImageFormatException">Thrown if verification fails</exception>
		public MetadataHeader(ref DataReader reader, bool verify)
			: this(ref reader, CLRRuntimeReaderKind.CLR, verify) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="reader">PE file reader pointing to the start of this section</param>
		/// <param name="runtime">Runtime reader kind</param>
		/// <param name="verify">Verify section</param>
		/// <exception cref="BadImageFormatException">Thrown if verification fails</exception>
		public MetadataHeader(ref DataReader reader, CLRRuntimeReaderKind runtime, bool verify) {
			SetStartOffset(ref reader);
			Signature = reader.ReadUInt32();
			if (verify && Signature != 0x424A5342)
				throw new BadImageFormatException("Invalid metadata header signature");
			MajorVersion = reader.ReadUInt16();
			MinorVersion = reader.ReadUInt16();
			Reserved1 = reader.ReadUInt32();
			StringLength = reader.ReadUInt32();
			VersionString = ReadString(ref reader, StringLength, runtime, (uint)startOffset);
			StorageHeaderOffset = (FileOffset)reader.CurrentOffset;
			Flags = (StorageFlags)reader.ReadByte();
			Reserved2 = reader.ReadByte();
			Streams = reader.ReadUInt16();
			StreamHeaders = new StreamHeader[Streams];
			for (int i = 0; i < StreamHeaders.Count; i++) {
				// Mono doesn't verify all of these so we can't either
				var sh = new StreamHeader(ref reader, throwOnError: false, verify, runtime, out bool failedVerification);
				// sh.Offset is relative to the start of this header but reader.EndOffset is an absolute offset,
				// so a stream can end up to startOffset bytes past the end of the file. That's what v4.5.0 and
				// earlier allowed, so keep it: the stream's reader only gets the bytes that are in the file.
				// The CLR doesn't load such a file, but Mono ignores the stream size.
				if (failedVerification || (ulong)sh.Offset + sh.StreamSize > reader.EndOffset)
					sh = new StreamHeader(0, 0, "<invalid>");
				StreamHeaders[i] = sh;
			}
			SetEndoffset(ref reader);
		}

		static string ReadString(ref DataReader reader, uint maxLength, CLRRuntimeReaderKind runtime, uint metadataOffset) {
			ulong endOffset = (ulong)reader.CurrentOffset + maxLength;
			// The padding is relative to the start of the metadata, which can be at any file offset
			// See mono: metadata/image.c / load_metadata_ptrs()
			if (runtime == CLRRuntimeReaderKind.Mono)
				endOffset = metadataOffset + (endOffset - metadataOffset + 3) / 4 * 4;
			if (endOffset > reader.EndOffset)
				throw new BadImageFormatException("Invalid MD version string");
			// maxLength can be much bigger than the string (eg. 1 GB), so find the end of the string first
			uint startOffset = reader.CurrentOffset;
			uint length = 0;
			while (length < maxLength && reader.ReadByte() != 0)
				length++;
			if (length > int.MaxValue)
				throw new BadImageFormatException("Invalid MD version string");
			reader.CurrentOffset = startOffset;
			var utf8Bytes = reader.ReadBytes((int)length);
			reader.CurrentOffset = (uint)endOffset;
			return Encoding.UTF8.GetString(utf8Bytes);
		}
	}
}
