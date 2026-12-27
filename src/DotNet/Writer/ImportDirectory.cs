// dnlib: See LICENSE.txt for more info

using System.Diagnostics.CodeAnalysis;
using System.Text;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Import directory chunk
	/// </summary>
	public sealed class ImportDirectory : IChunk {
		readonly bool is64bit;
		uint length;
		RVA importLookupTableRVA;
		RVA dllToImportRVA;
		int stringsPadding;

		/// <summary>
		/// Gets/sets the <see cref="ImportAddressTable"/>
		/// </summary>
		public ImportAddressTable ImportAddressTable { get; set; } = null!;

		/// <summary>
		/// Gets the RVA of _CorDllMain/_CorExeMain in the import lookup table
		/// </summary>
		public RVA CorXxxMainRVA { get; private set; }

		/// <summary>
		/// Gets RVA of _CorExeMain/_CorDllMain in the IAT
		/// </summary>
		public RVA IatCorXxxMainRVA => ImportAddressTable.RVA;

		/// <summary>
		/// Gets/sets a value indicating whether this is a EXE or a DLL file
		/// </summary>
		public bool IsExeFile { get; set; }

		/// <inheritdoc/>
		public FileOffset FileOffset { get; private set; }

		/// <inheritdoc/>
		public RVA RVA { get; private set; }

		internal bool Enable { get; set; }

		/// <summary>
		/// Gets/sets the name of the dll which should be imported.
		/// </summary>
		[AllowNull]
		public string DllToImport { get => field ?? "mscoree.dll"; set; }

		/// <summary>
		/// Gets/sets the name of the entry point of the imported dll.
		/// </summary>
		[AllowNull]
		public string EntryPointName { get => field ?? (IsExeFile ? "_CorExeMain" : "_CorDllMain"); set; }

		const uint STRINGS_ALIGNMENT = 16;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="is64bit">true if it's a 64-bit PE file, false if it's a 32-bit PE file</param>
		public ImportDirectory(bool is64bit) => this.is64bit = is64bit;

		/// <inheritdoc/>
		public void SetOffset(FileOffset offset, RVA rva) {
			FileOffset = offset;
			RVA = rva;

			length = 0x28;
			importLookupTableRVA = rva + length;
			length += is64bit ? 16U : 8;

			stringsPadding = (int)(rva.AlignUp(STRINGS_ALIGNMENT) - rva);
			length += (uint)stringsPadding;
			CorXxxMainRVA = rva + length;
			length += 2 + (uint)Encoding.UTF8.GetByteCount(EntryPointName) + 1;
			dllToImportRVA = rva + length;
			length += (uint)Encoding.UTF8.GetByteCount(DllToImport) + 1;
			length++;
		}

		/// <inheritdoc/>
		public uint GetFileLength() {
			if (!Enable)
				return 0;
			return length;
		}

		/// <inheritdoc/>
		public uint GetVirtualSize() => GetFileLength();

		/// <inheritdoc/>
		public uint CalculateAlignment() => 0;

		/// <inheritdoc/>
		public void WriteTo(DataWriter writer) {
			if (!Enable)
				return;
			writer.WriteUInt32((uint)importLookupTableRVA);
			writer.WriteInt32(0);   // DateTimeStamp
			writer.WriteInt32(0);   // ForwarderChain
			writer.WriteUInt32((uint)dllToImportRVA);   // Name
			writer.WriteUInt32((uint)ImportAddressTable.RVA);
			writer.WriteUInt64(0);
			writer.WriteUInt64(0);
			writer.WriteInt32(0);

			// ImportLookupTable
			if (is64bit) {
				writer.WriteUInt64((ulong)(uint)CorXxxMainRVA);
				writer.WriteUInt64(0);
			}
			else {
				writer.WriteUInt32((uint)CorXxxMainRVA);
				writer.WriteInt32(0);
			}

			writer.WriteZeros(stringsPadding);
			writer.WriteUInt16(0);
			writer.WriteBytes(Encoding.UTF8.GetBytes(EntryPointName + "\0"));
			writer.WriteBytes(Encoding.UTF8.GetBytes(DllToImport + "\0"));

			writer.WriteByte(0);
		}
	}
}
