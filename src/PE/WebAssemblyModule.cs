// dnlib: See LICENSE.txt for more info

using System;
using dnlib.IO;

namespace dnlib.PE {
	/// <summary>
	/// Reads a WebAssembly module (<c>.wasm</c>). Only its data segments and the type of its memory are needed.
	/// </summary>
	static class WebAssemblyModule {
		/// <summary>
		/// <c>"\0asm"</c>
		/// </summary>
		public const uint Magic = 0x6D736100;

		const byte ImportSectionId = 2;
		const byte MemorySectionId = 5;
		const byte DataSectionId = 11;

		/// <summary>
		/// Finds the data section
		/// </summary>
		/// <param name="reader">Reader of the whole module</param>
		/// <param name="segments">Updated with the data segments</param>
		/// <returns><c>false</c> if the module has no data section</returns>
		public static bool TryFindDataSegments(DataReader reader, out DataSegments segments) {
			segments = default;
			reader.Position = 0;
			if (reader.ReadUInt32() != Magic)
				return false;
			uint version = reader.ReadUInt32();
			if (version != 1)
				throw new BadImageFormatException($"Unknown WebAssembly version: 0x{version:X8}");

			while (reader.CanRead(1U)) {
				byte id = reader.ReadByte();
				uint sectionSize = ReadUInt32(ref reader);
				if (id == DataSectionId) {
					segments = new(reader, (ulong)reader.Position + sectionSize);
					return true;
				}
				if (sectionSize > reader.BytesLeft)
					throw new BadImageFormatException("Invalid WebAssembly module: the data ends after the end of the file");
				reader.Position += sectionSize;
			}
			return false;
		}

		/// <summary>
		/// Checks if the addresses of the module's memory (the first one if there's more than one) have 64 bits (memory64). It's
		/// <c>false</c> if the module has no memory or if it can't be read.
		/// </summary>
		/// <param name="reader">Reader of the whole module</param>
		public static bool HasMemory64(DataReader reader) {
			try {
				reader.Position = 0;
				if (reader.ReadUInt32() != Magic)
					return false;
				reader.ReadUInt32();    // Version
				while (true) {
					byte id = reader.ReadByte();
					uint sectionSize = ReadUInt32(ref reader);
					// The import and memory sections are before it. The rest of the file isn't read, it could be damaged.
					if (id == DataSectionId || sectionSize > reader.BytesLeft)
						return false;
					// It ends where the section ends. If there are many import sections, they can't all read the same data after them.
					var section = reader.Slice(reader.Position, sectionSize);
					reader.Position += sectionSize;
					// An imported memory is before the module's own memories. All tools of .NET import it.
					if (id == ImportSectionId && TryFindImportedMemory(ref section))
						return IsMemory64(ref section);
					if (id == MemorySectionId)
						return ReadUInt32(ref section) != 0 && IsMemory64(ref section);
				}
			}
			catch (Exception ex) when (ex is DataReaderException or BadImageFormatException) {
				return false;
			}
		}

		// Reads the import section. The position of the reader is then the first memory's limits.
		static bool TryFindImportedMemory(ref DataReader reader) {
			for (uint count = ReadUInt32(ref reader); count > 0; count--) {
				// The names of the module and the import
				SkipName(ref reader);
				SkipName(ref reader);
				byte kind = reader.ReadByte();
				switch (kind) {
				case 0: // Function: type index
					ReadUInt32(ref reader);
					break;

				case 1: // Table: element type and limits
					reader.ReadByte();
					SkipLimits(ref reader);
					break;

				case 2: // Memory: limits
					return true;

				case 3: // Global: type and mutability. Not Position += 2: it could wrap around (4 GB file), ReadByte() throws at the end.
					reader.ReadByte();
					reader.ReadByte();
					break;

				case 4: // Tag: attribute and type index
					reader.ReadByte();
					ReadUInt32(ref reader);
					break;

				default:
					throw new BadImageFormatException($"Invalid WebAssembly import: kind {kind}");
				}
			}
			return false;
		}

		static void SkipName(ref DataReader reader) {
			uint size = ReadUInt32(ref reader);
			if (size > reader.BytesLeft)
				throw new BadImageFormatException("Invalid WebAssembly name");
			reader.Position += size;
		}

		// The first byte of the limits has the flags
		static bool IsMemory64(ref DataReader reader) => (reader.ReadByte() & 4) != 0;

		// Flags, minimum and an optional maximum
		static void SkipLimits(ref DataReader reader) {
			byte flags = reader.ReadByte();
			ReadLeb128(ref reader, 10);
			if ((flags & 1) != 0)
				ReadLeb128(ref reader, 10);
		}

		/// <summary>
		/// Reads the data segments, one after the other
		/// </summary>
		public struct DataSegments {
			DataReader reader;
			uint index;

			/// <summary>
			/// Number of segments
			/// </summary>
			public readonly uint Count;

			/// <summary>
			/// <c>true</c> if the current segment is passive, <c>false</c> if it's active
			/// </summary>
			public bool IsPassive { get; private set; }

			/// <summary>
			/// The address of the current segment's data: the memory index (if the segment has one) and a constant expression. It's
			/// empty if the segment is passive.
			/// </summary>
			public DataReader Address { get; private set; }

			/// <summary>
			/// Position of the current segment's data, relative to the start of the module
			/// </summary>
			public uint Offset { get; private set; }

			/// <summary>
			/// Size of the current segment's data. The end of it can be after the end of the file.
			/// </summary>
			public uint Size { get; private set; }

			/// <summary>
			/// Position of the end of the data section. An engine (but not Mono, which doesn't use an engine to load the file) only
			/// accepts the module if the last segment ends there.
			/// </summary>
			public readonly ulong SectionEnd;

			internal DataSegments(DataReader reader, ulong sectionEnd) {
				this = default;
				SectionEnd = sectionEnd;
				Count = ReadUInt32(ref reader);
				this.reader = reader;
			}

			/// <summary>
			/// Reads the next segment
			/// </summary>
			/// <returns><c>false</c> if there are no more segments</returns>
			/// <exception cref="DataReaderException">The file ends before the segment's data</exception>
			/// <exception cref="BadImageFormatException">It's an invalid segment</exception>
			public bool MoveNext() {
				if (index >= Count)
					return false;
				index++;
				// The data of the previous segment
				reader.Position += Math.Min(Size, reader.BytesLeft);
				uint mode = ReadUInt32(ref reader);
				uint addressOffset = reader.Position;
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
				IsPassive = mode == 1;
				Address = reader.Slice(addressOffset, reader.Position - addressOffset);
				Size = ReadUInt32(ref reader);
				Offset = reader.Position;
				return true;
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

		// Mono ignores the bits of the 5th byte that don't fit in 32 bits, see mono: utils/wasm-module-reader.c / bc_read_uleb128()
		static uint ReadUInt32(ref DataReader reader) => unchecked((uint)ReadLeb128(ref reader, 5));

		// Unsigned LEB128. The bits that don't fit in 64 bits are ignored.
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
