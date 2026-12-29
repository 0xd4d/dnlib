// dnlib: See LICENSE.txt for more info

using System;
using dnlib.IO;

namespace dnlib.PE {
	/// <summary>
	/// Reads a WebAssembly module (<c>.wasm</c>). Only its data segments are needed.
	/// </summary>
	static class WebAssemblyModule {
		/// <summary>
		/// <c>"\0asm"</c>
		/// </summary>
		public const uint Magic = 0x6D736100;

		const byte DataSectionId = 11;

		/// <summary>
		/// Finds the data of a data segment. It can be a passive or an active segment.
		/// </summary>
		/// <param name="reader">Reader of the whole module</param>
		/// <param name="index">Index of the segment</param>
		/// <param name="offset">Updated with the position of the data, relative to the start of <paramref name="reader"/></param>
		/// <param name="length">Updated with the length of the data that is in the file</param>
		/// <returns><c>false</c> if the module has no such segment</returns>
		public static bool TryFindDataSegment(DataReader reader, uint index, out uint offset, out uint length) {
			offset = 0;
			length = 0;
			reader.Position = 0;
			if (reader.ReadUInt32() != Magic)
				return false;
			uint version = reader.ReadUInt32();
			if (version != 1)
				throw new BadImageFormatException($"Unknown WebAssembly version: 0x{version:X8}");

			while (reader.CanRead(1U)) {
				byte id = reader.ReadByte();
				uint sectionSize = ReadUInt32(ref reader);
				if (id == DataSectionId)
					return TryFindDataSegmentInSection(ref reader, index, out offset, out length);
				Skip(ref reader, sectionSize);
			}
			return false;
		}

		static bool TryFindDataSegmentInSection(ref DataReader reader, uint index, out uint offset, out uint length) {
			offset = 0;
			length = 0;
			uint count = ReadUInt32(ref reader);
			if (index >= count)
				return false;
			for (uint i = 0; ; i++) {
				uint mode = ReadUInt32(ref reader);
				switch (mode) {
				case 0: // Active, memory 0
					SkipConstantExpression(ref reader);
					break;

				case 1: // Passive
					break;

				case 2: // Active with a memory index
					ReadUInt32(ref reader);
					SkipConstantExpression(ref reader);
					break;

				default:
					throw new BadImageFormatException($"Invalid WebAssembly data segment: mode {mode}");
				}

				uint size = ReadUInt32(ref reader);
				if (i == index) {
					offset = reader.Position;
					// The end of a truncated file is missing. It's not an error, like in a PE file.
					length = Math.Min(size, reader.BytesLeft);
					return true;
				}
				Skip(ref reader, size);
			}
		}

		// The address of an active segment. The opcodes are the same as in runtime:
		// src/tasks/Microsoft.NET.WebAssembly.Webcil/WebcilWasmPayloadAlignment.cs / TrySkipConstantExpression()
		// A 64-bit integer has at most 10 bytes.
		static void SkipConstantExpression(ref DataReader reader) {
			while (true) {
				byte opcode = reader.ReadByte();
				switch (opcode) {
				case 0x0B: // end
					return;

				case 0x23: // global.get
				case 0x41: // i32.const
				case 0x42: // i64.const
					ReadLeb128(ref reader, 10);
					break;

				case 0x6A: // i32.add
				case 0x6B: // i32.sub
				case 0x6C: // i32.mul
				case 0x7C: // i64.add
				case 0x7D: // i64.sub
				case 0x7E: // i64.mul
					break;

				default:
					throw new BadImageFormatException($"Invalid WebAssembly data segment: opcode 0x{opcode:X2}");
				}
			}
		}

		static void Skip(ref DataReader reader, uint size) {
			if (size > reader.BytesLeft)
				throw new BadImageFormatException("Invalid WebAssembly module: the data ends after the end of the file");
			reader.Position += size;
		}

		static uint ReadUInt32(ref DataReader reader) {
			ulong value = ReadLeb128(ref reader, 5);
			if (value > uint.MaxValue)
				throw new BadImageFormatException("Invalid WebAssembly integer");
			return (uint)value;
		}

		// Unsigned LEB128. The bits that don't fit in 64 bits are ignored: that's only possible if the value isn't used.
		static ulong ReadLeb128(ref DataReader reader, int maxBytes) {
			ulong value = 0;
			for (int i = 0; i < maxBytes; i++) {
				byte b = reader.ReadByte();
				value |= (ulong)(b & 0x7F) << (i * 7);
				if ((b & 0x80) == 0)
					return value;
			}
			throw new BadImageFormatException("Invalid WebAssembly integer");
		}
	}
}
