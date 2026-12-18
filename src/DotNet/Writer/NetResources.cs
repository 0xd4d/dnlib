// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// .NET resources
	/// </summary>
	public sealed class NetResources : IReuseChunk {
		readonly List<DataReaderChunk> resources = [];
		readonly uint alignment;
		uint length;
		bool setOffsetCalled;

		internal bool IsEmpty => resources.Count == 0;

		/// <inheritdoc/>
		public FileOffset FileOffset { get; private set; }

		/// <inheritdoc/>
		public RVA RVA { get; private set; }

		/// <summary>
		/// Gets offset of next resource. This offset is relative to the start of
		/// the .NET resources and is always aligned.
		/// </summary>
		public uint NextOffset => OffsetUtils.AlignUp(length, alignment);

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="alignment">Alignment of all resources</param>
		public NetResources(uint alignment) => this.alignment = alignment;

		/// <summary>
		/// Adds a resource
		/// </summary>
		/// <param name="reader">The resource data</param>
		/// <returns>The resource data</returns>
		public DataReaderChunk Add(DataReader reader) {
			if (setOffsetCalled)
				throw new InvalidOperationException("SetOffset() has already been called");
			length = OffsetUtils.Add(NextOffset, 4, reader.Length);
			var data = new DataReaderChunk(ref reader);
			resources.Add(data);
			return data;
		}

		bool IReuseChunk.CanReuse(RVA origRva, uint origSize) => length <= origSize;

		/// <inheritdoc/>
		public void SetOffset(FileOffset offset, RVA rva) {
			setOffsetCalled = true;
			FileOffset = offset;
			RVA = rva;
			foreach (var resource in resources) {
				// Same padding as WriteTo(), the file offset can be aligned differently than the RVA
				uint padding = (uint)OffsetUtils.AlignUp(rva, alignment) - (uint)rva;
				offset = OffsetUtils.Add(offset, padding);
				rva = OffsetUtils.Add(rva, padding);
				resource.SetOffset(OffsetUtils.Add(offset, 4), OffsetUtils.Add(rva, 4));
				uint len = OffsetUtils.Add(4, resource.GetFileLength());
				offset = OffsetUtils.Add(offset, len);
				rva = OffsetUtils.Add(rva, len);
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
			var rva2 = RVA;
			foreach (var resourceData in resources) {
				int padding = unchecked((int)rva2.AlignUp(alignment) - (int)rva2);
				writer.WriteZeros(padding);
				rva2 += (uint)padding;
				writer.WriteUInt32(resourceData.GetFileLength());
				resourceData.VerifyWriteTo(writer);
				rva2 += 4 + resourceData.GetFileLength();
			}
		}
	}
}
