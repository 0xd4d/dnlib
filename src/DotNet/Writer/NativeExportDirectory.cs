// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using dnlib.DotNet.MD;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// The new export directory of a file that is written by <see cref="NativeModuleWriter"/>. It's only created if the
	/// <see cref="MethodDef.ExportInfo"/> of a method that is exported by the original file was changed. The stubs, the vtables
	/// and the relocations of the original file are used, so nothing else can be exported.
	/// </summary>
	sealed class NativeExportDirectory : IChunk {
		const uint HeaderSize = 0x28;

		sealed class Function {
			public uint Rva;
			// Not null if it's a forwarder ("DLL.Function"). The RVA of a forwarder must be inside the export directory.
			public byte[]? Forwarder;
			// UTF-8, without the terminator
			public readonly List<byte[]> Names = [];
		}

		readonly struct Change {
			public readonly MethodDef Method;
			// Ordinal of the changed export
			public readonly int OrigOrdinal;
			public readonly int NewOrdinal;
			public readonly bool NameChanged;
			public readonly byte[]? NewName;
			public Change(MethodDef method, int origOrdinal, int newOrdinal, bool nameChanged, byte[]? newName) {
				Method = method;
				OrigOrdinal = origOrdinal;
				NewOrdinal = newOrdinal;
				NameChanged = nameChanged;
				NewName = newName;
			}
		}

		// Characteristics, TimeDateStamp, MajorVersion, MinorVersion
		readonly byte[] headerStart;
		readonly byte[] dllName;
		readonly SortedDictionary<int, Function> functions;
		int ordinalBase;
		uint length;

		/// <inheritdoc/>
		public FileOffset FileOffset { get; private set; }

		/// <inheritdoc/>
		public RVA RVA { get; private set; }

		/// <summary>
		/// <c>true</c> if nothing is exported
		/// </summary>
		public bool IsEmpty => functions.Count == 0;

		NativeExportDirectory(byte[] headerStart, byte[] dllName, int ordinalBase, SortedDictionary<int, Function> functions) {
			this.headerStart = headerStart;
			this.dllName = dllName;
			this.ordinalBase = ordinalBase;
			this.functions = functions;
		}

		/// <summary>
		/// Creates the new export directory or returns <c>null</c> if the original one must be used
		/// </summary>
		/// <param name="module">Module</param>
		/// <param name="exportedMethods">All methods in the module that have a <see cref="MethodDef.ExportInfo"/></param>
		/// <param name="error">Called if there's an error. No export is changed then.</param>
		/// <param name="warning">Called if a change isn't supported and is ignored</param>
		public static NativeExportDirectory? Create(ModuleDefMD module, List<MethodDef> exportedMethods, Action<string, object[]> error, Action<string, object[]> warning) {
			var origDir = module.Metadata.PEImage.ImageNTHeaders.OptionalHeader.DataDirectories[0];
			if (exportedMethods.Count == 0 && origDir.VirtualAddress == 0)
				return null;

			var provider = new MethodExportInfoProvider(module, keepFunctions: true);
			var origMethods = new HashSet<MethodDef>();
			var removedOrdinals = new List<int>();
			var changes = new List<Change>();
			bool hasError = false;
			foreach (var info in provider.Functions!) {
				if (module.ResolveToken(info.Token) is not MethodDef method)
					continue;
				origMethods.Add(method);
				var exportInfo = method.ExportInfo;
				if (exportInfo is null || method.DeclaringType?.Module != module) {
					// All exports of the method are removed
					removedOrdinals.AddRange(info.Ordinals);
					continue;
				}

				// If the method is exported more than once, ExportInfo is the last one
				var orig = provider.GetMethodExportInfo(info.Token)!;
				if (exportInfo.Options != orig.Options)
					warning("The options of an exported method can't be changed by NativeModuleWriter, they're the flags of the original vtable. Method: {0} (0x{1:X8})", [method, info.Token]);
				var name = exportInfo.Name;
				if (name is null && exportInfo.Ordinal is null)
					name = method.Name;
				ushort origOrdinal = orig.Ordinal!.Value;
				ushort ordinal = exportInfo.Ordinal ?? origOrdinal;
				bool nameChanged = exportInfo.Name is null ? name != orig.Name : !exportInfo.HasSameName(orig);
				if (!nameChanged && ordinal == origOrdinal)
					continue;
				if (nameChanged && name is not null && (name.Length == 0 || name.IndexOf('\0') >= 0)) {
					error("Exported method name is empty or contains a NUL char, method: {0} (0x{1:X8})", [method, info.Token]);
					hasError = true;
					continue;
				}
				changes.Add(new Change(method, origOrdinal, ordinal, nameChanged,
					exportInfo.Name is not null ? exportInfo.GetNameBytes() : name is null ? null : Encoding.UTF8.GetBytes(name)));
			}

			foreach (var method in exportedMethods) {
				if (!origMethods.Contains(method))
					warning("The method isn't exported: NativeModuleWriter can only change or remove the exported methods of the original file. Method: {0} (0x{1:X8})", [method, method.MDToken.Raw]);
			}

			if (hasError || (removedOrdinals.Count == 0 && changes.Count == 0))
				return null;

			NativeExportDirectory? directory;
			try {
				directory = Read(module.Metadata.PEImage, origDir);
			}
			catch (IOException) {
				directory = null;
			}
			if (directory is null) {
				error("Could not read the original export directory, no export was changed", []);
				return null;
			}
			foreach (int ordinal in removedOrdinals)
				directory.functions.Remove(ordinal);
			if (!directory.Apply(changes, error))
				return null;
			directory.InitializeLength();
			return directory;
		}

		static NativeExportDirectory? Read(IPEImage peImage, ImageDataDirectory origDir) {
			var reader = peImage.CreateReader();
			bool Seek(uint rva) {
				uint offset = rva == 0 ? 0 : (uint)peImage.ToFileOffset((RVA)rva);
				if (offset == 0 || offset >= reader.Length)
					return false;
				reader.Position = offset;
				return true;
			}
			// A valid file can't have more string bytes than the size of the file, see MethodExportInfoProvider
			ulong bytesLeft = reader.Length;
			byte[] ReadString(uint rva) {
				if (!Seek(rva))
					return [];
				var bytes = reader.TryReadBytesUntil(0);
				// With no terminator, the whole rest of the file was searched
				uint bytesRead = bytes is null ? reader.BytesLeft : (uint)bytes.Length;
				if (bytesRead > bytesLeft)
					throw new IOException("Too many string bytes");
				bytesLeft -= bytesRead;
				return bytes ?? [];
			}

			if (!Seek((uint)origDir.VirtualAddress))
				return null;
			var headerStart = reader.ReadBytes(12);
			uint dllNameRva = reader.ReadUInt32();
			uint ordinalBase = reader.ReadUInt32();
			uint numFuncs = reader.ReadUInt32();
			uint numNames = reader.ReadUInt32();
			uint funcsRva = reader.ReadUInt32();
			uint namesRva = reader.ReadUInt32();
			uint nameIndexesRva = reader.ReadUInt32();
			if (!Seek(funcsRva))
				return null;
			numFuncs = Math.Min(numFuncs, reader.BytesLeft / 4);
			// An ordinal is 16 bits
			if ((ulong)ordinalBase + numFuncs > 0x10000)
				return null;

			var rvas = new uint[numFuncs];
			for (int i = 0; i < rvas.Length; i++)
				rvas[i] = reader.ReadUInt32();
			var functions = new SortedDictionary<int, Function>();
			for (int i = 0; i < rvas.Length; i++) {
				uint rva = rvas[i];
				// It's an unused ordinal
				if (rva == 0)
					continue;
				var function = new Function { Rva = rva };
				if (rva >= (uint)origDir.VirtualAddress && rva - (uint)origDir.VirtualAddress < origDir.Size)
					function.Forwarder = ReadString(rva);
				functions.Add((int)ordinalBase + i, function);
			}

			if (Seek(nameIndexesRva)) {
				numNames = Math.Min(numNames, reader.BytesLeft / 2);
				var indexes = new ushort[numNames];
				for (int i = 0; i < indexes.Length; i++)
					indexes[i] = reader.ReadUInt16();
				if (Seek(namesRva)) {
					numNames = Math.Min(numNames, reader.BytesLeft / 4);
					var nameRvas = new uint[numNames];
					for (int i = 0; i < nameRvas.Length; i++)
						nameRvas[i] = reader.ReadUInt32();
					for (int i = 0; i < nameRvas.Length; i++) {
						if (functions.TryGetValue((int)ordinalBase + indexes[i], out var function))
							function.Names.Add(ReadString(nameRvas[i]));
					}
				}
			}
			return new NativeExportDirectory(headerStart, ReadString(dllNameRva), (int)ordinalBase, functions);
		}

		bool Apply(List<Change> changes, Action<string, object[]> error) {
			// Remove all of them first: two methods can swap their ordinals or names
			var changed = new List<Function>(changes.Count);
			foreach (var change in changes) {
				if (!functions.TryGetValue(change.OrigOrdinal, out var function)) {
					error("Could not find the export of method {0}, no export was changed", [change.Method]);
					return false;
				}
				functions.Remove(change.OrigOrdinal);
				// The reader uses the last name if it has more than one
				if (change.NameChanged && function.Names.Count > 0)
					function.Names.RemoveAt(function.Names.Count - 1);
				changed.Add(function);
			}
			for (int i = 0; i < changes.Count; i++) {
				var change = changes[i];
				if (functions.ContainsKey(change.NewOrdinal)) {
					error("Exported method ordinal {0} is already used, no export was changed. Method: {1}", [change.NewOrdinal, change.Method]);
					return false;
				}
				functions.Add(change.NewOrdinal, changed[i]);
			}

			var usedNames = new HashSet<byte[]>(ByteArrayEqualityComparer.Instance);
			foreach (var function in functions.Values) {
				foreach (var name in function.Names)
					usedNames.Add(name);
			}
			for (int i = 0; i < changes.Count; i++) {
				if (!changes[i].NameChanged || changes[i].NewName is not { } newName)
					continue;
				if (!usedNames.Add(newName)) {
					error("Exported method name {0} is already used, no export was changed. Method: {1}", [Encoding.UTF8.GetString(newName), changes[i].Method]);
					return false;
				}
				changed[i].Names.Add(newName);
			}
			return true;
		}

		int NumberOfFunctions => lastOrdinal - ordinalBase + 1;
		int lastOrdinal;
		// Name and ordinal. Sorted by name, the loader does a binary search
		readonly List<KeyValuePair<byte[], int>> names = [];

		void InitializeLength() {
			if (IsEmpty)
				return;
			ulong size = HeaderSize + (uint)dllName.Length + 1;
			bool isFirst = true;
			foreach (var kv in functions) {
				if (isFirst)
					ordinalBase = Math.Min(ordinalBase, kv.Key);
				isFirst = false;
				lastOrdinal = kv.Key;
				if (kv.Value.Forwarder is { } forwarder)
					size += (uint)forwarder.Length + 1;
				foreach (var name in kv.Value.Names) {
					size += (uint)name.Length + 1 + 4 + 2;
					names.Add(new KeyValuePair<byte[], int>(name, kv.Key));
				}
			}
			names.Sort((a, b) => {
				int c = ManagedExportsWriter.CompareTo(a.Key, b.Key);
				return c != 0 ? c : a.Value.CompareTo(b.Value);
			});
			size += (uint)NumberOfFunctions * 4;
			if (size > int.MaxValue)
				throw new ModuleWriterException("The export directory is too big");
			length = (uint)size;
		}

		/// <inheritdoc/>
		public void SetOffset(FileOffset offset, RVA rva) {
			FileOffset = offset;
			RVA = rva;
		}

		/// <inheritdoc/>
		public uint GetFileLength() => length;

		/// <inheritdoc/>
		public uint GetVirtualSize() => GetFileLength();

		/// <inheritdoc/>
		public uint CalculateAlignment() => 0;

		/// <inheritdoc/>
		public void WriteTo(DataWriter writer) {
			uint funcsRva = (uint)RVA + HeaderSize;
			uint namesRva = funcsRva + (uint)NumberOfFunctions * 4;
			uint nameIndexesRva = namesRva + (uint)names.Count * 4;
			uint stringRva = nameIndexesRva + (uint)names.Count * 2;
			var strings = new List<byte[]>();
			uint AddString(byte[] s) {
				uint rva = stringRva;
				strings.Add(s);
				stringRva += (uint)s.Length + 1;
				return rva;
			}

			writer.WriteBytes(headerStart);
			writer.WriteUInt32(AddString(dllName));
			writer.WriteInt32(ordinalBase);
			writer.WriteInt32(NumberOfFunctions);
			writer.WriteInt32(names.Count);
			writer.WriteUInt32(funcsRva);
			writer.WriteUInt32(names.Count == 0 ? 0 : namesRva);
			writer.WriteUInt32(names.Count == 0 ? 0 : nameIndexesRva);
			for (int ordinal = ordinalBase; ordinal <= lastOrdinal; ordinal++) {
				if (!functions.TryGetValue(ordinal, out var function))
					writer.WriteUInt32(0);
				else
					writer.WriteUInt32(function.Forwarder is { } forwarder ? AddString(forwarder) : function.Rva);
			}
			foreach (var info in names)
				writer.WriteUInt32(AddString(info.Key));
			foreach (var info in names)
				writer.WriteUInt16((ushort)(info.Value - ordinalBase));
			foreach (var s in strings) {
				writer.WriteBytes(s);
				writer.WriteByte(0);
			}
		}
	}
}
