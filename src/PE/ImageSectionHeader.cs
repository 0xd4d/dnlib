// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics;
using System.Text;
using dnlib.IO;

namespace dnlib.PE {
	/// <summary>
	/// Represents the IMAGE_SECTION_HEADER PE section
	/// </summary>
	[DebuggerDisplay("RVA:{VirtualAddress} VS:{VirtualSize} FO:{PointerToRawData} FS:{SizeOfRawData} {DisplayName}")]
	public sealed class ImageSectionHeader : FileSection {
		/// <summary>
		/// Returns the human readable section name, ignoring everything after
		/// the first nul byte
		/// </summary>
		public string DisplayName { get; }

		/// <summary>
		/// Returns the IMAGE_SECTION_HEADER.Name field
		/// </summary>
		public byte[] Name { get; }

		/// <summary>
		/// Returns the IMAGE_SECTION_HEADER.VirtualSize field
		/// </summary>
		public uint VirtualSize { get; }

		/// <summary>
		/// Gets the size of the section in memory. If <see cref="VirtualSize"/> is 0, the Windows loader
		/// uses <see cref="SizeOfRawData"/> instead (some linkers don't initialize VirtualSize).
		/// </summary>
		internal uint LoadedVirtualSize => VirtualSize != 0 ? VirtualSize : SizeOfRawData;

		/// <summary>
		/// Returns the IMAGE_SECTION_HEADER.VirtualAddress field
		/// </summary>
		public RVA VirtualAddress { get; }

		/// <summary>
		/// Returns the IMAGE_SECTION_HEADER.SizeOfRawData field
		/// </summary>
		public uint SizeOfRawData { get; }

		/// <summary>
		/// Returns the IMAGE_SECTION_HEADER.PointerToRawData field
		/// </summary>
		public uint PointerToRawData { get; }

		/// <summary>
		/// Returns the IMAGE_SECTION_HEADER.PointerToRelocations field
		/// </summary>
		public uint PointerToRelocations { get; }

		/// <summary>
		/// Returns the IMAGE_SECTION_HEADER.PointerToLinenumbers field
		/// </summary>
		public uint PointerToLinenumbers { get; }

		/// <summary>
		/// Returns the IMAGE_SECTION_HEADER.NumberOfRelocations field
		/// </summary>
		public ushort NumberOfRelocations { get; }

		/// <summary>
		/// Returns the IMAGE_SECTION_HEADER.NumberOfLinenumbers field
		/// </summary>
		public ushort NumberOfLinenumbers { get; }

		/// <summary>
		/// Returns the IMAGE_SECTION_HEADER.Characteristics field
		/// </summary>
		public uint Characteristics { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="reader">PE file reader pointing to the start of this section</param>
		/// <param name="verify">Verify section</param>
		/// <exception cref="BadImageFormatException">Thrown if verification fails</exception>
		public ImageSectionHeader(ref DataReader reader, bool verify) {
			SetStartOffset(ref reader);
			Name = reader.ReadBytes(8);
			VirtualSize = reader.ReadUInt32();
			VirtualAddress = (RVA)reader.ReadUInt32();
			SizeOfRawData = reader.ReadUInt32();
			PointerToRawData = reader.ReadUInt32();
			PointerToRelocations = reader.ReadUInt32();
			PointerToLinenumbers = reader.ReadUInt32();
			NumberOfRelocations = reader.ReadUInt16();
			NumberOfLinenumbers = reader.ReadUInt16();
			Characteristics = reader.ReadUInt32();
			SetEndoffset(ref reader);
			DisplayName = ToString(Name);
		}

		/// <summary>
		/// <see cref="SizeOfRawData"/> in a Webcil file. It can be bigger than the data that is in the file.
		/// </summary>
		internal readonly uint WebcilSizeOfRawData;

		/// <summary>
		/// End of the section's data in a Webcil file, relative to the start of the payload. It's 0 if it has no data.
		/// </summary>
		internal readonly ulong WebcilDataEnd;

		/// <summary>
		/// <c>true</c> if Mono never finds the section: it adds the address and the size (32 bits) and the result wraps around.
		/// See mono: metadata/image.c / mono_cli_rva_image_map()
		/// </summary>
		internal bool IsIgnoredByMono => (ulong)VirtualAddress + WebcilSizeOfRawData > uint.MaxValue;

		/// <summary>
		/// Constructor. Reads a section header of a Webcil file.
		/// </summary>
		/// <param name="reader">Reader pointing to the start of this section</param>
		/// <param name="payloadOffset">File offset of the Webcil payload</param>
		/// <param name="payloadLength">Length of the Webcil payload</param>
		internal ImageSectionHeader(ref DataReader reader, uint payloadOffset, uint payloadLength) {
			SetStartOffset(ref reader);
			Name = new byte[8];
			DisplayName = string.Empty;
			VirtualSize = reader.ReadUInt32();
			VirtualAddress = (RVA)reader.ReadUInt32();
			WebcilSizeOfRawData = reader.ReadUInt32();
			uint dataOffset = reader.ReadUInt32();
			SetEndoffset(ref reader);
			WebcilDataEnd = WebcilSizeOfRawData == 0 ? 0 : (ulong)dataOffset + WebcilSizeOfRawData;
			// It's relative to the start of the payload. The section doesn't have the data that isn't in the payload, eg. the
			// file is truncated.
			dataOffset = Math.Min(dataOffset, payloadLength);
			PointerToRawData = payloadOffset + dataOffset;
			SizeOfRawData = Math.Min(WebcilSizeOfRawData, payloadLength - dataOffset);
		}

		static string ToString(byte[] name) {
			var sb = new StringBuilder(name.Length);
			foreach (var b in name) {
				if (b == 0)
					break;
				sb.Append((char)b);
			}
			return sb.ToString();
		}
	}
}
