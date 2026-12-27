// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using dnlib.PE;
using dnlib.IO;
using System.Diagnostics;

namespace dnlib.DotNet {
	sealed class MethodExportInfoProvider {
		readonly Dictionary<uint, MethodExportInfo> toInfo;

		// The exports of a method in the original file
		internal sealed class ExportedFunctions {
			public readonly uint Token;
			// The ordinals of all exports of the method
			public readonly List<int> Ordinals = [];
			public ExportedFunctions(uint token) => Token = token;
		}

		/// <summary>
		/// All exported methods, sorted by position of the slot, or <c>null</c> if they weren't kept
		/// </summary>
		internal List<ExportedFunctions>? Functions { get; }
		readonly Dictionary<uint, ExportedFunctions>? tokenToFunctions;
		readonly Dictionary<uint, List<int>>? slotOffsetToOrdinals;

		public MethodExportInfoProvider(ModuleDefMD module, bool keepFunctions = false) {
			toInfo = [];
			if (keepFunctions) {
				Functions = [];
				tokenToFunctions = [];
				slotOffsetToOrdinals = [];
			}
			try {
				Initialize(module);
			}
			catch (Exception ex) when (ex is OutOfMemoryException or IOException) {
			}
		}

		void Initialize(ModuleDefMD module) {
			var vtblHdr = module.Metadata.ImageCor20Header.VTableFixups;
			if (vtblHdr.VirtualAddress == 0 || vtblHdr.Size == 0)
				return;

			var peImage = module.Metadata.PEImage;
			var exportHdr = peImage.ImageNTHeaders.OptionalHeader.DataDirectories[0];
			// Windows ignores the size
			if (exportHdr.VirtualAddress == 0)
				return;

			if (!CpuArch.TryGetCpuArch(peImage.ImageNTHeaders.FileHeader.Machine, out var cpuArch)) {
				Debug2.FailInput($"Exported methods: Unsupported machine: {peImage.ImageNTHeaders.FileHeader.Machine}");
				return;
			}

			var reader = peImage.CreateReader();
			var offsetToInfo = GetOffsetToExportInfoDictionary(ref reader, peImage, exportHdr, cpuArch);
			// ToFileOffset() returns 0 if the RVA is invalid (the RVAs here are never 0)
			var vtblOffset = peImage.ToFileOffset(vtblHdr.VirtualAddress);
			if (vtblOffset == 0)
				return;
			reader.Position = VTableFixups.ToPosition(vtblOffset, reader.Length);
			ulong endPos = (ulong)reader.Position + vtblHdr.Size;
			// Only overlapping tables, which aren't valid, can have more slots than fit in the file.
			// A small file could otherwise loop billions of times since all tables could use the same data.
			uint slotsLeft = reader.Length / 4;
			while ((ulong)reader.Position + 8 <= endPos && reader.CanRead(8U)) {
				var tableRva = (RVA)reader.ReadUInt32();
				int numSlots = reader.ReadUInt16();
				var flags = (VTableFlags)reader.ReadUInt16();
				bool is64bit = (flags & VTableFlags.Bit64) != 0;
				var exportOptions = ToMethodExportInfoOptions(flags);

				var tableOffset = peImage.ToFileOffset(tableRva);
				if (tableOffset == 0)
					continue;
				var pos = reader.Position;
				// A table past the end of the file has no slots, the other tables can still be read
				reader.Position = VTableFixups.ToPosition(tableOffset, reader.Length);
				uint slotSize = is64bit ? 8U : 4;
				numSlots = (int)Math.Min(Math.Min((uint)numSlots, reader.BytesLeft / slotSize), slotsLeft);
				slotsLeft -= (uint)numSlots;
				while (numSlots-- > 0) {
					var tokenPos = reader.Position;
					uint token = reader.ReadUInt32();
					if (offsetToInfo.TryGetValue(tokenPos, out var exportInfo)) {
						var info = new MethodExportInfo(null, exportInfo.Ordinal, exportOptions);
						info.CopyName(exportInfo);
						toInfo[token] = info;
						if (Functions is not null) {
							if (!tokenToFunctions!.TryGetValue(token, out var functions)) {
								tokenToFunctions.Add(token, functions = new ExportedFunctions(token));
								Functions.Add(functions);
							}
							// Overlapping tables, which aren't valid, can have the same slot
							if (slotOffsetToOrdinals!.TryGetValue(tokenPos, out var ordinals)) {
								functions.Ordinals.AddRange(ordinals);
								slotOffsetToOrdinals.Remove(tokenPos);
							}
						}
					}
					if (slotSize == 8)
						reader.ReadUInt32();
				}
				reader.Position = pos;
			}
		}

		static MethodExportInfoOptions ToMethodExportInfoOptions(VTableFlags flags) {
			var res = MethodExportInfoOptions.None;
			if ((flags & VTableFlags.FromUnmanaged) != 0)
				res |= MethodExportInfoOptions.FromUnmanaged;
			if ((flags & VTableFlags.FromUnmanagedRetainAppDomain) != 0)
				res |= MethodExportInfoOptions.FromUnmanagedRetainAppDomain;
			if ((flags & VTableFlags.CallMostDerived) != 0)
				res |= MethodExportInfoOptions.CallMostDerived;
			return res;
		}

		Dictionary<uint, MethodExportInfo> GetOffsetToExportInfoDictionary(ref DataReader reader, IPEImage peImage, ImageDataDirectory exportHdr, CpuArch cpuArch) {
			// ToFileOffset() returns 0 if the RVA is invalid. None of the RVAs in the export directory can be 0.
			var exportDirOffset = peImage.ToFileOffset(exportHdr.VirtualAddress);
			if (exportDirOffset == 0)
				return [];
			reader.Position = (uint)exportDirOffset;
			if (reader.BytesLeft < 16)
				return [];
			// Skip Characteristics(4), TimeDateStamp(4), MajorVersion(2), MinorVersion(2), Name(4)
			reader.Position += 16;
			uint ordinalBase = reader.ReadUInt32();
			uint numFuncs = reader.ReadUInt32();
			uint numNames = reader.ReadUInt32();
			uint offsetOfFuncs = (uint)peImage.ToFileOffset((RVA)reader.ReadUInt32());
			uint offsetOfNames = (uint)peImage.ToFileOffset((RVA)reader.ReadUInt32());
			uint offsetOfNameIndexes = (uint)peImage.ToFileOffset((RVA)reader.ReadUInt32());
			if (offsetOfFuncs == 0)
				return [];
			if (offsetOfNames == 0 || offsetOfNameIndexes == 0)
				numNames = 0;

			var names = ReadNames(ref reader, peImage, numNames, offsetOfNames, offsetOfNameIndexes);
			reader.Position = offsetOfFuncs;
			// If the table runs past the end of the file, only the functions that fit can be read. Names
			// with larger indexes are ignored below.
			numFuncs = Math.Min(numFuncs, reader.BytesLeft / 4);
			var allInfos = new MethodExportInfo[numFuncs];
			var dict = new Dictionary<uint, MethodExportInfo>((int)numFuncs);
			for (int i = 0; i < allInfos.Length; i++) {
				var nextOffset = reader.Position + 4;
				uint funcRva = 0;
				var rva = (RVA)reader.ReadUInt32();
				var stubOffset = peImage.ToFileOffset(rva);
				bool rvaValid = stubOffset != 0 && TryGetExportedRvaFromStub(ref reader, peImage, cpuArch, stubOffset, out funcRva);
				uint funcOffset = rvaValid ? (uint)peImage.ToFileOffset((RVA)funcRva) : 0;
				var exportInfo = new MethodExportInfo(unchecked((ushort)(ordinalBase + (uint)i)));
				if (funcOffset != 0) {
					dict[funcOffset] = exportInfo;
					if (slotOffsetToOrdinals is not null) {
						if (!slotOffsetToOrdinals.TryGetValue(funcOffset, out var ordinals))
							slotOffsetToOrdinals.Add(funcOffset, ordinals = []);
						ordinals.Add(exportInfo.Ordinal!.Value);
					}
				}
				allInfos[i] = exportInfo;
				reader.Position = nextOffset;
			}

			foreach (var info in names) {
				int index = info.Index;
				if (unchecked((uint)index) >= numFuncs)
					continue;
				allInfos[index].SetName(info.Name);
			}

			return dict;
		}

		// A stub past the end of the file, or one that runs past it, doesn't make the other exports invalid
		static bool TryGetExportedRvaFromStub(ref DataReader reader, IPEImage peImage, CpuArch cpuArch, FileOffset stubOffset, out uint funcRva) {
			funcRva = 0;
			if ((uint)stubOffset >= reader.Length)
				return false;
			reader.Position = (uint)stubOffset;
			try {
				return cpuArch.TryGetExportedRvaFromStub(ref reader, peImage, out funcRva);
			}
			catch (IOException) {
				funcRva = 0;
				return false;
			}
		}

		static NameAndIndex[] ReadNames(ref DataReader reader, IPEImage peImage, uint numNames, uint offsetOfNames, uint offsetOfNameIndexes) {
			// If a table is past the end of the file or runs past it, only the names that fit can be
			// read. The other exports can still be read, and the count stays below the file size.
			uint length = reader.Length;
			uint indexesPos = VTableFixups.ToPosition((FileOffset)offsetOfNameIndexes, length);
			uint namesPos = VTableFixups.ToPosition((FileOffset)offsetOfNames, length);
			numNames = Math.Min(numNames, (length - indexesPos) / 2);
			numNames = Math.Min(numNames, (length - namesPos) / 4);
			reader.Position = indexesPos;
			var names = new NameAndIndex[numNames];

			for (int i = 0; i < names.Length; i++)
				names[i].Index = reader.ReadUInt16();

			// Names that use the same offset share one string. Names at different offsets can still
			// overlap, which isn't valid, so stop once more bytes have been read than the file has.
			// Otherwise a small file could allocate gigabytes, or read one long string over and over.
			var offsetToName = new Dictionary<uint, MethodExportInfo.OriginalName>();
			var emptyName = new MethodExportInfo.OriginalName(Array2.Empty<byte>());
			ulong bytesLeft = reader.Length;
			var currentOffset = offsetOfNames;
			for (int i = 0; i < names.Length; i++, currentOffset += 4) {
				reader.Position = currentOffset;
				uint offsetOfName = (uint)peImage.ToFileOffset((RVA)reader.ReadUInt32());
				if (offsetOfName == 0) {
					names[i].Name = emptyName;
					continue;
				}
				if (!offsetToName.TryGetValue(offsetOfName, out var name)) {
					var nameBytes = ReadMethodNameASCIIZ(ref reader, offsetOfName, out uint bytesRead);
					if (bytesRead > bytesLeft)
						throw new IOException("Exported names use more bytes than the file has");
					bytesLeft -= bytesRead;
					offsetToName.Add(offsetOfName, name = new MethodExportInfo.OriginalName(nameBytes));
				}
				names[i].Name = name;
			}

			return names;
		}

		struct NameAndIndex {
			public MethodExportInfo.OriginalName Name;
			public int Index;
		}

		// If this method gets updated, also update the writer (ManagedExportsWriter)
		static byte[] ReadMethodNameASCIIZ(ref DataReader reader, uint offset, out uint bytesRead) {
			// A name past the end of the file reads nothing and is an empty name
			offset = VTableFixups.ToPosition((FileOffset)offset, reader.Length);
			reader.Position = offset;
			var name = reader.TryReadBytesUntil(0);
			// With no terminator, the whole rest of the file was searched
			bytesRead = name is null ? reader.BytesLeft : (uint)name.Length + 1;
			return name ?? Array2.Empty<byte>();
		}

		public MethodExportInfo? GetMethodExportInfo(uint token) {
			if (toInfo.Count == 0)
				return null;
			if (toInfo.TryGetValue(token, out var info)) {
				var result = new MethodExportInfo(null, info.Ordinal, info.Options);
				result.CopyName(info);
				return result;
			}
			return null;
		}
	}
}
