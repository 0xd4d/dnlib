// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Base class of chunk list types
	/// </summary>
	/// <typeparam name="T">Chunk type</typeparam>
	public abstract class ChunkListBase<T> : IChunk where T : IChunk {
		/// <summary>All chunks</summary>
		protected List<Elem> chunks = null!;
		uint length;
		uint virtualSize;
		/// <summary><c>true</c> if <see cref="SetOffset"/> has been called</summary>
		protected bool setOffsetCalled;

		internal bool IsEmpty => chunks.Count == 0;

		/// <summary>
		/// Helper struct
		/// </summary>
		protected readonly struct Elem {
			/// <summary>Data</summary>
			public readonly T chunk;
			/// <summary>Alignment</summary>
			public readonly uint alignment;

			/// <summary>
			/// Constructor
			/// </summary>
			/// <param name="chunk">Chunk</param>
			/// <param name="alignment">Alignment</param>
			public Elem(T chunk, uint alignment) {
				this.chunk = chunk;
				this.alignment = alignment;
			}
		}

		/// <summary>
		/// Equality comparer for <see cref="Elem"/>
		/// </summary>
		protected sealed class ElemEqualityComparer : IEqualityComparer<Elem> {
			readonly IEqualityComparer<T> chunkComparer;

			/// <summary>
			/// Constructor
			/// </summary>
			/// <param name="chunkComparer">Compares the chunk type</param>
			public ElemEqualityComparer(IEqualityComparer<T> chunkComparer) => this.chunkComparer = chunkComparer;

			/// <inheritdoc/>
			public bool Equals(Elem x, Elem y) =>
				x.alignment == y.alignment &&
				chunkComparer.Equals(x.chunk, y.chunk);

			/// <inheritdoc/>
			public int GetHashCode(Elem obj) => unchecked((int)obj.alignment + chunkComparer.GetHashCode(obj.chunk));
		}

		/// <inheritdoc/>
		public FileOffset FileOffset { get; private set; }

		/// <inheritdoc/>
		public RVA RVA { get; private set; }

		/// <inheritdoc/>
		public virtual void SetOffset(FileOffset offset, RVA rva) {
			setOffsetCalled = true;
			FileOffset = offset;
			RVA = rva;
			length = 0;
			virtualSize = 0;
			foreach (var elem in chunks) {
				// The chunks are aligned by RVA and the file offset gets the same padding. The file offset can't be
				// aligned on its own: if it isn't aligned like the RVA (eg. FileAlignment is 1), the RVA of a chunk
				// wouldn't be where its data is.
				uint padding = (uint)OffsetUtils.AlignUp(rva, elem.alignment) - (uint)rva;
				offset = OffsetUtils.Add(offset, padding);
				rva = OffsetUtils.Add(rva, padding);
				elem.chunk.SetOffset(offset, rva);
				if (elem.chunk.GetVirtualSize() == 0) {
					offset -= padding;
					rva -= padding;
				}
				else {
					uint chunkLenF = elem.chunk.GetFileLength();
					uint chunkLenV = elem.chunk.GetVirtualSize();
					offset = OffsetUtils.Add(offset, chunkLenF);
					rva = OffsetUtils.Add(rva, chunkLenV);
					length = OffsetUtils.Add(length, padding, chunkLenF);
					virtualSize = OffsetUtils.Add(virtualSize, padding, chunkLenV);
				}
			}
		}

		/// <inheritdoc/>
		public uint GetFileLength() => length;

		/// <inheritdoc/>
		public uint GetVirtualSize() => virtualSize;

		/// <inheritdoc/>
		public void WriteTo(DataWriter writer) {
			var rva2 = RVA;
			foreach (var elem in chunks) {
				if (elem.chunk.GetVirtualSize() == 0)
					continue;
				// Must use the same alignment code as SetOffset() (eg. alignment 0)
				uint padding = (uint)OffsetUtils.AlignUp(rva2, elem.alignment) - (uint)rva2;
				writer.WriteZeros((int)padding);
				elem.chunk.VerifyWriteTo(writer);
				rva2 += padding + elem.chunk.GetVirtualSize();
			}
		}

		/// <inheritdoc/>
		public virtual uint CalculateAlignment() {
			uint alignment = 0;
			for (int i = 0; i < chunks.Count; i++) {
				var elem = chunks[i];
				uint newAlignment = Math.Max(elem.alignment, elem.chunk.CalculateAlignment());
				chunks[i] = new Elem(elem.chunk, newAlignment);

				alignment = Math.Max(alignment, newAlignment);
			}

			return alignment;
		}
	}
}
