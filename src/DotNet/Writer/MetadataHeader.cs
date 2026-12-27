// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Text;
using dnlib.IO;
using dnlib.PE;
using dnlib.DotNet.MD;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// <see cref="MetadataHeader"/> options
	/// </summary>
	public sealed class MetadataHeaderOptions {
		/// <summary>
		/// Default version string of a new module, see also <see cref="VersionString"/>
		/// </summary>
		public const string DEFAULT_VERSION_STRING = MDHeaderRuntimeVersion.MS_CLR_20;

		/// <summary>
		/// Default header signature
		/// </summary>
		public const uint DEFAULT_SIGNATURE = 0x424A5342;

		/// <summary>
		/// MD header signature. Default value is <see cref="DEFAULT_SIGNATURE"/>
		/// </summary>
		public uint? Signature;

		/// <summary>
		/// Major version. Default is 1. MS' CLR supports v0.x (x >= 19) and v1.1, nothing else.
		/// </summary>
		public ushort? MajorVersion;

		/// <summary>
		/// Minor version. Default is 1.
		/// </summary>
		public ushort? MinorVersion;

		/// <summary>
		/// Reserved and should be 0.
		/// </summary>
		public uint? Reserved1;

		/// <summary>
		/// Version string. If it's <c>null</c>, it's the module's <see cref="ModuleDef.RuntimeVersion"/>
		/// (<see cref="DEFAULT_VERSION_STRING"/> if it's a portable PDB). It's stored as a
		/// zero-terminated UTF-8 string. Length should be &lt;= 255 bytes.
		/// </summary>
		public string? VersionString;

		/// <summary>
		/// Storage flags should be 0
		/// </summary>
		public StorageFlags? StorageFlags;

		/// <summary>
		/// Reserved and should be 0
		/// </summary>
		public byte? Reserved2;

		/// <summary>
		/// Creates portable PDB v1.0 options
		/// </summary>
		/// <returns></returns>
		public static MetadataHeaderOptions CreatePortablePdbV1_0() =>
			new() {
				Signature = DEFAULT_SIGNATURE,
				MajorVersion = 1,
				MinorVersion = 1,
				Reserved1 = 0,
				VersionString = MDHeaderRuntimeVersion.PORTABLE_PDB_V1_0,
				StorageFlags = 0,
				Reserved2 = 0,
			};
	}

	/// <summary>
	/// Meta data header. IMAGE_COR20_HEADER.Metadata points to this header.
	/// </summary>
	public sealed class MetadataHeader : IChunk {
		readonly MetadataHeaderOptions options;
		uint length;

		/// <inheritdoc/>
		public FileOffset FileOffset { get; private set; }

		/// <inheritdoc/>
		public RVA RVA { get; private set; }

		/// <summary>
		/// Gets/sets the heaps
		/// </summary>
		public IList<IHeap> Heaps { get; set; } = null!;

		/// <summary>
		/// The version string if the options have none
		/// </summary>
		internal string? DefaultVersionString { get; set; }

		/// <summary>
		/// Default constructor
		/// </summary>
		public MetadataHeader()
			: this(null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="options">Options</param>
		public MetadataHeader(MetadataHeaderOptions? options) => this.options = options ?? new MetadataHeaderOptions();

		/// <inheritdoc/>
		public void SetOffset(FileOffset offset, RVA rva) {
			FileOffset = offset;
			RVA = rva;

			length = 16;
			length += (uint)GetVersionString().Length;
			length = Utils.AlignUp(length, 4);
			length += 4;
			var heaps = Heaps;
			int count = heaps.Count;
			for (int i = 0; i < count; i++) {
				var heap = heaps[i];
				length += 8;
				length += (uint)GetHeapNameBytes(heap.Name, out _).Length;
				length = Utils.AlignUp(length, 4);
			}
		}

		/// <inheritdoc/>
		public uint GetFileLength() => length;

		/// <inheritdoc/>
		public uint GetVirtualSize() => GetFileLength();

		/// <inheritdoc/>
		public uint CalculateAlignment() => 0;

		/// <inheritdoc/>
		public void WriteTo(DataWriter writer) {
			writer.WriteUInt32(options.Signature ?? MetadataHeaderOptions.DEFAULT_SIGNATURE);
			writer.WriteUInt16(options.MajorVersion ?? 1);
			writer.WriteUInt16(options.MinorVersion ?? 1);
			writer.WriteUInt32(options.Reserved1 ?? 0);
			var s = GetVersionString();
			writer.WriteInt32(Utils.AlignUp(s.Length, 4));
			writer.WriteBytes(s);
			writer.WriteZeros(Utils.AlignUp(s.Length, 4) - s.Length);
			writer.WriteByte((byte)(options.StorageFlags ?? 0));
			writer.WriteByte(options.Reserved2 ?? 0);
			var heaps = Heaps;
			writer.WriteUInt16((ushort)heaps.Count);
			int count = heaps.Count;
			for (int i = 0; i < count; i++) {
				var heap = heaps[i];
				writer.WriteUInt32((uint)(heap.FileOffset - FileOffset));
				writer.WriteUInt32(heap.GetFileLength());
				writer.WriteBytes(s = GetHeapNameBytes(heap.Name, out _));
				writer.WriteZeros(Utils.AlignUp(s.Length, 4) - s.Length);
			}
		}

		byte[] GetVersionString() => Encoding.UTF8.GetBytes((options.VersionString ?? DefaultVersionString ?? MetadataHeaderOptions.DEFAULT_VERSION_STRING) + "\0");

		/// <summary>
		/// Max length of a heap name in the metadata header, with its NUL byte
		/// </summary>
		internal const int MaxHeapNameLength = 32;

		/// <summary>
		/// Gets the bytes of a heap name with its NUL byte. The reader reads each byte as one char, so each
		/// char is written as one byte. A char &gt; 0xFF is written as '?', and a name with more than
		/// <see cref="MaxHeapNameLength"/> - 1 bytes is truncated.
		/// </summary>
		/// <param name="name">Heap name</param>
		/// <param name="isValid">Set to false if the name was changed</param>
		internal static byte[] GetHeapNameBytes(string? name, out bool isValid) {
			name ??= string.Empty;
			isValid = name.Length < MaxHeapNameLength;
			int length = Math.Min(name.Length, MaxHeapNameLength - 1);
			var bytes = new byte[length + 1];
			for (int i = 0; i < length; i++) {
				char c = name[i];
				if (c > 0xFF) {
					isValid = false;
					c = '?';
				}
				bytes[i] = (byte)c;
			}
			return bytes;
		}
	}
}
