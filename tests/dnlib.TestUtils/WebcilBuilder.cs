// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace dnlib.TestUtils {
	/// <summary>
	/// The WebAssembly module that has the Webcil payload
	/// </summary>
	public enum WebcilWrapper {
		/// <summary>
		/// No WebAssembly module (<c>.webcil</c> files, .NET 8 previews)
		/// </summary>
		None,

		/// <summary>
		/// .NET 8 - 11: the payload is a passive data segment
		/// </summary>
		Version0,

		/// <summary>
		/// ReadyToRun files (crossgen2) of .NET 11: like version 0, but the integers in front of the payload have a fixed size and
		/// data segment 0 also has the size of the function table. Only the parts that a reader of the file needs are created.
		/// </summary>
		Version1,

		/// <summary>
		/// .NET 12: the payload is an active data segment
		/// </summary>
		Version2,

		/// <summary>
		/// .NET 12: version 2 with 64-bit addresses
		/// </summary>
		Version2Memory64,
	}

	/// <summary>
	/// Converts a PE file to a Webcil file, so the tests need no binary files. The result is the same as that of the converters of
	/// the .NET SDK, see runtime: src/tasks/Microsoft.NET.WebAssembly.Webcil.
	/// </summary>
	public static class WebcilBuilder {
		/// <summary>
		/// Creates a Webcil payload
		/// </summary>
		/// <param name="image">A PE file</param>
		/// <param name="version">Major version of the payload: 0 or 1</param>
		/// <param name="alignSections"><c>true</c> to align the data of the sections to 16 bytes, like .NET 11 and later</param>
		/// <param name="addRelocations"><c>true</c> to add a section with base relocations, like crossgen2</param>
		public static byte[] CreatePayload(byte[] image, int version, bool alignSections = true, bool addRelocations = false) {
			int ntHeaders = LittleEndian.ToInt32(image, 0x3C);
			int sectionCount = LittleEndian.ToUInt16(image, ntHeaders + 6);
			int optionalHeader = ntHeaders + 0x18;
			int dataDirectories = optionalHeader + (LittleEndian.ToUInt16(image, optionalHeader) == 0x010B ? 0x60 : 0x70);
			int sectionHeaders = optionalHeader + LittleEndian.ToUInt16(image, ntHeaders + 0x14);

			var sections = new List<Section>();
			for (int i = 0; i < sectionCount; i++) {
				int offset = sectionHeaders + i * 0x28;
				var data = new byte[LittleEndian.ToInt32(image, offset + 0x10)];
				int dataOffset = LittleEndian.ToInt32(image, offset + 0x14);
				Array.Copy(image, dataOffset, data, 0, data.Length);
				sections.Add(new Section(LittleEndian.ToInt32(image, offset + 8), LittleEndian.ToInt32(image, offset + 0x0C), data) { OriginalOffset = dataOffset });
			}
			if (addRelocations) {
				var last = sections[sections.Count - 1];
				// One block: page RVA, block size, one IMAGE_REL_BASED_WASM32_TABLE (12) relocation and padding
				byte[] data = [.. LittleEndian.GetBytes(sections[0].Rva), .. LittleEndian.GetBytes(12), .. LittleEndian.GetBytes((ushort)0xC010), 0, 0];
				sections.Add(new Section(data.Length, (last.Rva + last.VirtualSize + 0x1FFF) & ~0x1FFF, data));
			}

			int position = (version == 0 ? 28 : 32) + sections.Count * 16;
			foreach (var section in sections) {
				if (alignSections)
					position = (position + 15) & ~15;
				section.Offset = position;
				position += section.Data.Length;
			}

			var stream = new MemoryStream();
			Write(stream, Encoding.ASCII.GetBytes("WbIL"));
			Write(stream, LittleEndian.GetBytes((ushort)version));
			Write(stream, LittleEndian.GetBytes((ushort)0));
			Write(stream, LittleEndian.GetBytes((ushort)sections.Count));
			Write(stream, LittleEndian.GetBytes((ushort)(addRelocations ? sections.Count : 0)));
			// The .NET header and the debug directory
			stream.Write(image, dataDirectories + 14 * 8, 8);
			stream.Write(image, dataDirectories + 6 * 8, 8);
			if (version >= 1)
				Write(stream, LittleEndian.GetBytes(uint.MaxValue));
			foreach (var section in sections) {
				Write(stream, LittleEndian.GetBytes(section.VirtualSize));
				Write(stream, LittleEndian.GetBytes(section.Rva));
				Write(stream, LittleEndian.GetBytes(section.Data.Length));
				Write(stream, LittleEndian.GetBytes(section.Offset));
			}
			foreach (var section in sections) {
				Write(stream, new byte[section.Offset - (int)stream.Position]);
				Write(stream, section.Data);
			}

			var payload = stream.ToArray();
			UpdateDebugDirectory(payload, sections, LittleEndian.ToInt32(image, dataDirectories + 6 * 8), LittleEndian.ToInt32(image, dataDirectories + 6 * 8 + 4));
			return payload;
		}

		// The file offsets of the debug data are relative to the start of the payload
		static void UpdateDebugDirectory(byte[] payload, List<Section> sections, int rva, int size) {
			if (rva == 0)
				return;
			var directorySection = sections.Find(a => rva >= a.Rva && rva - a.Rva < a.Data.Length)!;
			for (int i = 0; i < size / 0x1C; i++) {
				int pointer = directorySection.Offset + (rva - directorySection.Rva) + i * 0x1C + 0x18;
				int offset = LittleEndian.ToInt32(payload, pointer);
				if (offset == 0)
					continue;
				var section = sections.Find(a => offset >= a.OriginalOffset && offset - a.OriginalOffset < a.Data.Length)!;
				LittleEndian.GetBytes(offset - section.OriginalOffset + section.Offset).CopyTo(payload, pointer);
			}
		}

		sealed class Section {
			public readonly int VirtualSize;
			public readonly int Rva;
			public readonly byte[] Data;
			public int OriginalOffset;
			public int Offset;

			public Section(int virtualSize, int rva, byte[] data) {
				VirtualSize = virtualSize;
				Rva = rva;
				Data = data;
			}
		}

		/// <summary>
		/// Creates a WebAssembly module with a payload
		/// </summary>
		public static byte[] Wrap(byte[] payload, WebcilWrapper wrapper) =>
			wrapper switch {
				WebcilWrapper.None => payload,
				WebcilWrapper.Version0 => [.. Wrap(payload, prefix0, []), .. suffix0],
				WebcilWrapper.Version1 => WrapVersion1(payload),
				WebcilWrapper.Version2 => Wrap(payload, prefix2, activeSegmentAddress),
				WebcilWrapper.Version2Memory64 => Wrap(payload, prefix2Memory64, activeSegmentAddress),
				_ => throw new ArgumentOutOfRangeException(nameof(wrapper)),
			};

		static byte[] Wrap(byte[] payload, byte[] prefix, byte[] address) {
			var payloadSize = GetLeb128((uint)payload.Length);
			// The payload is aligned to 4 bytes, the padding is in segment 0
			for (int padding = 0; ; padding++) {
				byte[] section = [
					2,
					1, (byte)(4 + padding), .. LittleEndian.GetBytes(payload.Length), .. new byte[padding],
					address.Length == 0 ? (byte)1 : (byte)0, .. address, .. payloadSize,
				];
				byte[] start = [.. prefix, 11, .. GetLeb128((uint)(section.Length + payload.Length)), .. section];
				if (start.Length % 4 == 0)
					return [.. start, .. payload];
			}
		}

		// The size of the integers is always 5 bytes, and the payload is aligned to 16 bytes
		static byte[] WrapVersion1(byte[] payload) {
			for (int padding = 0; ; padding++) {
				byte[] section = [
					.. GetLeb128(2, 5),
					1, .. GetLeb128((uint)(8 + padding), 5), .. LittleEndian.GetBytes(payload.Length), .. LittleEndian.GetBytes(1), .. new byte[padding],
					1, .. GetLeb128((uint)payload.Length, 5),
				];
				byte[] start = [.. header, .. globalSection1, 11, .. GetLeb128((uint)(section.Length + payload.Length), 5), .. section];
				if (start.Length % 16 == 0)
					return [.. start, .. payload, .. CreateCustomSection("name", [])];
			}
		}

		/// <summary>
		/// Creates a custom section of a WebAssembly module
		/// </summary>
		public static byte[] CreateCustomSection(string name, byte[] data) {
			byte[] content = [(byte)name.Length, .. Encoding.ASCII.GetBytes(name), .. data];
			return [0, .. GetLeb128((uint)content.Length), .. content];
		}

		/// <summary>
		/// Creates a payload with the payloads of several assemblies (.NET 12). It's in a <see cref="WebcilWrapper.Version2"/> module.
		/// See runtime: src/coreclr/tools/Common/Compiler/ObjectWriter/WebcilBundleWriter.cs
		/// </summary>
		public static byte[] CreateBundlePayload(params KeyValuePair<string, byte[]>[] payloads) {
			var directory = new MemoryStream();
			var names = new MemoryStream();
			var images = new MemoryStream();
			int stringTable = 20 + payloads.Length * 16;
			int totalNamesLength = 0;
			foreach (var kv in payloads)
				totalNamesLength += kv.Key.Length;
			int firstImage = (stringTable + totalNamesLength + 15) & ~15;
			foreach (var kv in payloads) {
				Write(images, new byte[-(int)images.Length & 15]);
				Write(directory, LittleEndian.GetBytes((int)names.Length));
				Write(directory, LittleEndian.GetBytes(kv.Key.Length));
				Write(directory, LittleEndian.GetBytes(firstImage + (int)images.Length));
				Write(directory, LittleEndian.GetBytes(kv.Value.Length));
				Write(names, Encoding.ASCII.GetBytes(kv.Key));
				Write(images, kv.Value);
			}
			return [
				.. Encoding.ASCII.GetBytes("WbIB"), .. LittleEndian.GetBytes((ushort)1), .. LittleEndian.GetBytes((ushort)0),
				.. LittleEndian.GetBytes(payloads.Length), .. LittleEndian.GetBytes(stringTable), .. LittleEndian.GetBytes(totalNamesLength),
				.. directory.ToArray(), .. names.ToArray(), .. new byte[firstImage - stringTable - totalNamesLength], .. images.ToArray(),
			];
		}

		static void Write(Stream stream, byte[] data) => stream.Write(data, 0, data.Length);

		/// <summary>
		/// Gets an unsigned LEB128 integer
		/// </summary>
		/// <param name="value">Value</param>
		/// <param name="minLength">Minimum number of bytes</param>
		public static byte[] GetLeb128(uint value, int minLength = 1) {
			var bytes = new List<byte>();
			do {
				bytes.Add((byte)((value & 0x7F) | 0x80));
				value >>= 7;
			} while (value != 0 || bytes.Count < minLength);
			bytes[bytes.Count - 1] &= 0x7F;
			return [.. bytes];
		}

		// "\0asm", version 1
		static readonly byte[] header = [0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00];

		// The wrapper version: an i32 global with the value 1
		static readonly byte[] globalSection1 = [0x06, 0x06, 0x01, 0x7F, 0x00, 0x41, 0x01, 0x0B];

		// global.get 0 (__memory_base), end
		static readonly byte[] activeSegmentAddress = [0x23, 0x00, 0x0B];

		// These are copied from runtime: src/tasks/Microsoft.NET.WebAssembly.Webcil/WebcilWasmWrapper.cs
		static readonly byte[] prefix0 = [
			0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00, 0x01, 0x0A, 0x02, 0x60, 0x01, 0x7F, 0x00, 0x60, 0x02, 0x7F, 0x7F, 0x00, 0x02, 0x12, 0x01, 0x06, 0x77, 0x65, 0x62, 0x63, 0x69, 0x6C, 0x06, 0x6D,
			0x65, 0x6D, 0x6F, 0x72, 0x79, 0x02, 0x00, 0x01, 0x03, 0x03, 0x02, 0x00, 0x01, 0x06, 0x0B, 0x02, 0x7F, 0x00, 0x41, 0x00, 0x0B, 0x7F, 0x00, 0x41, 0x00, 0x0B, 0x07, 0x41, 0x04, 0x0D, 0x77, 0x65,
			0x62, 0x63, 0x69, 0x6C, 0x56, 0x65, 0x72, 0x73, 0x69, 0x6F, 0x6E, 0x03, 0x00, 0x0A, 0x77, 0x65, 0x62, 0x63, 0x69, 0x6C, 0x53, 0x69, 0x7A, 0x65, 0x03, 0x01, 0x0D, 0x67, 0x65, 0x74, 0x57, 0x65,
			0x62, 0x63, 0x69, 0x6C, 0x53, 0x69, 0x7A, 0x65, 0x00, 0x00, 0x10, 0x67, 0x65, 0x74, 0x57, 0x65, 0x62, 0x63, 0x69, 0x6C, 0x50, 0x61, 0x79, 0x6C, 0x6F, 0x61, 0x64, 0x00, 0x01, 0x0C, 0x01, 0x02,
			0x0A, 0x1B, 0x02, 0x0C, 0x00, 0x20, 0x00, 0x41, 0x00, 0x41, 0x04, 0xFC, 0x08, 0x00, 0x00, 0x0B, 0x0C, 0x00, 0x20, 0x00, 0x41, 0x00, 0x20, 0x01, 0xFC, 0x08, 0x01, 0x00, 0x0B,
		];
		static readonly byte[] suffix0 = [
			0x00, 0x1B, 0x04, 0x6E, 0x61, 0x6D, 0x65, 0x02, 0x14, 0x02, 0x00, 0x01, 0x00, 0x07, 0x64, 0x65, 0x73, 0x74, 0x50, 0x74, 0x72, 0x01, 0x02, 0x00, 0x01, 0x64, 0x01, 0x01, 0x6E,
		];
		static readonly byte[] prefix2 = [
			0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00, 0x01, 0x05, 0x01, 0x60, 0x01, 0x7F, 0x00, 0x02, 0x2A, 0x02, 0x06, 0x77, 0x65, 0x62, 0x63, 0x69, 0x6C, 0x06, 0x6D, 0x65, 0x6D, 0x6F, 0x72, 0x79,
			0x02, 0x00, 0x01, 0x06, 0x77, 0x65, 0x62, 0x63, 0x69, 0x6C, 0x0D, 0x5F, 0x5F, 0x6D, 0x65, 0x6D, 0x6F, 0x72, 0x79, 0x5F, 0x62, 0x61, 0x73, 0x65, 0x03, 0x7F, 0x00, 0x03, 0x02, 0x01, 0x00, 0x06,
			0x06, 0x01, 0x7F, 0x00, 0x41, 0x02, 0x0B, 0x07, 0x21, 0x02, 0x0D, 0x77, 0x65, 0x62, 0x63, 0x69, 0x6C, 0x56, 0x65, 0x72, 0x73, 0x69, 0x6F, 0x6E, 0x03, 0x01, 0x0D, 0x67, 0x65, 0x74, 0x57, 0x65,
			0x62, 0x63, 0x69, 0x6C, 0x53, 0x69, 0x7A, 0x65, 0x00, 0x00, 0x0C, 0x01, 0x02, 0x0A, 0x0E, 0x01, 0x0C, 0x00, 0x20, 0x00, 0x41, 0x00, 0x41, 0x04, 0xFC, 0x08, 0x00, 0x00, 0x0B,
		];
		static readonly byte[] prefix2Memory64 = [
			0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00, 0x01, 0x05, 0x01, 0x60, 0x01, 0x7E, 0x00, 0x02, 0x2A, 0x02, 0x06, 0x77, 0x65, 0x62, 0x63, 0x69, 0x6C, 0x06, 0x6D, 0x65, 0x6D, 0x6F, 0x72, 0x79,
			0x02, 0x04, 0x01, 0x06, 0x77, 0x65, 0x62, 0x63, 0x69, 0x6C, 0x0D, 0x5F, 0x5F, 0x6D, 0x65, 0x6D, 0x6F, 0x72, 0x79, 0x5F, 0x62, 0x61, 0x73, 0x65, 0x03, 0x7E, 0x00, 0x03, 0x02, 0x01, 0x00, 0x06,
			0x06, 0x01, 0x7F, 0x00, 0x41, 0x02, 0x0B, 0x07, 0x21, 0x02, 0x0D, 0x77, 0x65, 0x62, 0x63, 0x69, 0x6C, 0x56, 0x65, 0x72, 0x73, 0x69, 0x6F, 0x6E, 0x03, 0x01, 0x0D, 0x67, 0x65, 0x74, 0x57, 0x65,
			0x62, 0x63, 0x69, 0x6C, 0x53, 0x69, 0x7A, 0x65, 0x00, 0x00, 0x0C, 0x01, 0x02, 0x0A, 0x0E, 0x01, 0x0C, 0x00, 0x20, 0x00, 0x41, 0x00, 0x41, 0x04, 0xFC, 0x08, 0x00, 0x00, 0x0B,
		];
	}
}
