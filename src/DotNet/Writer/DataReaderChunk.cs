// dnlib: See LICENSE.txt for more info

using System;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// A <see cref="DataReader"/> chunk
	/// </summary>
	public class DataReaderChunk : IChunk {
		DataReader data;
		// null if it's the length of the data
		readonly uint? virtualSize;
		// Number of zeros that are written after the data
		uint paddingSize;
		bool setOffsetCalled;

		/// <inheritdoc/>
		public FileOffset FileOffset { get; private set; }

		/// <inheritdoc/>
		public RVA RVA { get; private set; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="data">The data</param>
		public DataReaderChunk(DataReader data)
			: this(ref data) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="data">The data</param>
		/// <param name="virtualSize">Virtual size of <paramref name="data"/></param>
		public DataReaderChunk(DataReader data, uint virtualSize)
			: this(ref data, virtualSize) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="data">The data</param>
		internal DataReaderChunk(ref DataReader data) => this.data = data;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="data">The data</param>
		/// <param name="virtualSize">Virtual size of <paramref name="data"/></param>
		internal DataReaderChunk(ref DataReader data, uint virtualSize) {
			this.data = data;
			this.virtualSize = virtualSize;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="data">The data</param>
		/// <param name="virtualSize">Virtual size of <paramref name="data"/></param>
		/// <param name="paddingSize">Number of zeros to write after the data. They're part of the file length but
		/// <see cref="CreateReader"/> doesn't return them.</param>
		internal DataReaderChunk(ref DataReader data, uint virtualSize, uint paddingSize)
			: this(ref data, virtualSize) => this.paddingSize = paddingSize;

		/// <summary>
		/// Gets the data reader
		/// </summary>
		public DataReader CreateReader() => data;

		/// <summary>
		/// Replaces the old data with new data. The new data must be the same size as the old data if
		/// <see cref="SetOffset(FileOffset, RVA)"/> has been called. That method gets called after
		/// event <see cref="ModuleWriterEvent.BeginCalculateRvasAndFileOffsets"/>
		/// </summary>
		/// <param name="newData"></param>
		public void SetData(DataReader newData) {
			if (setOffsetCalled && newData.Length != data.Length)
				throw new InvalidOperationException("New data must be the same size as the old data after SetOffset() has been called");
			// The padding aligned the size of the old data
			if (newData.Length != data.Length)
				paddingSize = 0;
			data = newData;
		}

		/// <inheritdoc/>
		public void SetOffset(FileOffset offset, RVA rva) {
			FileOffset = offset;
			RVA = rva;
			setOffsetCalled = true;
		}

		/// <inheritdoc/>
		public uint GetFileLength() => data.Length + paddingSize;

		/// <inheritdoc/>
		public uint GetVirtualSize() => virtualSize ?? data.Length;

		/// <inheritdoc/>
		public uint CalculateAlignment() => 0;

		/// <inheritdoc/>
		public void WriteTo(DataWriter writer) {
			data.Position = 0;
			data.CopyTo(writer);
			writer.WriteZeros((int)paddingSize);
		}
	}
}
