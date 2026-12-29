// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics;
using dnlib.IO;

namespace dnlib.PE {
	/// <summary>
	/// A <c>IMAGE_DEBUG_DIRECTORY</c>
	/// </summary>
	[DebuggerDisplay("{Type}: TS:{TimeDateStamp,h} V:{MajorVersion,d}.{MinorVersion,d} SZ:{SizeOfData} RVA:{addressOfRawData,h} FO:{pointerToRawData,h}")]
	public sealed class ImageDebugDirectory : FileSection {
		readonly uint addressOfRawData;
		readonly uint pointerToRawData;

		/// <summary>
		/// Gets the characteristics (reserved)
		/// </summary>
		public uint Characteristics { get; }

		/// <summary>
		/// Gets the timestamp
		/// </summary>
		public uint TimeDateStamp { get; }

		/// <summary>
		/// Gets the major version
		/// </summary>
		public ushort MajorVersion { get; }

		/// <summary>
		/// Gets the minor version
		/// </summary>
		public ushort MinorVersion { get; }

		/// <summary>
		/// Gets the type
		/// </summary>
		public ImageDebugType Type { get; }

		/// <summary>
		/// Gets the size of data
		/// </summary>
		public uint SizeOfData { get; }

		/// <summary>
		/// RVA of the data
		/// </summary>
		public RVA AddressOfRawData => (RVA)addressOfRawData;

		/// <summary>
		/// File offset of the data
		/// </summary>
		public FileOffset PointerToRawData => (FileOffset)pointerToRawData;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="reader">PE file reader pointing to the start of this section</param>
		/// <param name="verify">Verify section</param>
		/// <exception cref="BadImageFormatException">Thrown if verification fails</exception>
		public ImageDebugDirectory(ref DataReader reader, bool verify) {
			SetStartOffset(ref reader);
			Characteristics = reader.ReadUInt32();
			TimeDateStamp = reader.ReadUInt32();
			MajorVersion = reader.ReadUInt16();
			MinorVersion = reader.ReadUInt16();
			Type = (ImageDebugType)reader.ReadUInt32();
			SizeOfData = reader.ReadUInt32();
			addressOfRawData = reader.ReadUInt32();
			pointerToRawData = reader.ReadUInt32();
			SetEndoffset(ref reader);
		}

		/// <summary>
		/// Constructor. Reads an entry of a Webcil file.
		/// </summary>
		/// <param name="reader">PE file reader pointing to the start of this section</param>
		/// <param name="payloadOffset">File offset of the Webcil payload</param>
		/// <param name="payloadLength">Length of the Webcil payload</param>
		internal ImageDebugDirectory(ref DataReader reader, uint payloadOffset, uint payloadLength)
			: this(ref reader, true) {
			// The offset in the file is relative to the start of the payload. It's not used if the data isn't in the payload.
			if (pointerToRawData != 0)
				pointerToRawData = (ulong)pointerToRawData + SizeOfData <= payloadLength ? payloadOffset + pointerToRawData : 0;
		}
	}
}
