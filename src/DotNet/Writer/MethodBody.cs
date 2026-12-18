// dnlib: See LICENSE.txt for more info

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.Writer {
	/// <summary>
	/// Method body chunk
	/// </summary>
	public sealed class MethodBody : IChunk {
		const uint EXTRA_SECTIONS_ALIGNMENT = 4;
		readonly byte[]? extraSections;
		uint length;

		/// <inheritdoc/>
		public FileOffset FileOffset { get; private set; }

		/// <inheritdoc/>
		public RVA RVA { get; private set; }

		/// <summary>
		/// Gets the code
		/// </summary>
		public byte[] Code { get; }

		/// <summary>
		/// Gets the extra sections (exception handlers) or <c>null</c>
		/// </summary>
		public byte[]? ExtraSections => extraSections;

		/// <summary>
		/// Gets the token of the locals
		/// </summary>
		public uint LocalVarSigTok { get; }

		/// <summary>
		/// <c>true</c> if it's a fat body
		/// </summary>
		public bool IsFat => !IsTiny;

		/// <summary>
		/// <c>true</c> if it's a tiny body
		/// </summary>
		public bool IsTiny { get; }

		/// <summary>
		/// <c>true</c> if there's an extra section
		/// </summary>
		[MemberNotNullWhen(true, nameof(extraSections))]
		public bool HasExtraSections => extraSections is not null && extraSections.Length > 0;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="code">Code</param>
		public MethodBody(byte[] code)
			: this(code, null, 0) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="code">Code</param>
		/// <param name="extraSections">Extra sections or <c>null</c></param>
		public MethodBody(byte[] code, byte[]? extraSections)
			: this(code, extraSections, 0) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="code">Code</param>
		/// <param name="extraSections">Extra sections or <c>null</c></param>
		/// <param name="localVarSigTok">Token of locals</param>
		public MethodBody(byte[] code, byte[]? extraSections, uint localVarSigTok) {
			IsTiny = (code[0] & 3) == 2;
			Code = code;
			this.extraSections = extraSections;
			LocalVarSigTok = localVarSigTok;
		}

		/// <summary>
		/// Gets the approximate size of the method body (code + exception handlers)
		/// </summary>
		public int GetApproximateSizeOfMethodBody() {
			int len = Code.Length;
			if (extraSections is not null) {
				len = Utils.AlignUp(len, EXTRA_SECTIONS_ALIGNMENT);
				len += extraSections.Length;
				len = Utils.AlignUp(len, EXTRA_SECTIONS_ALIGNMENT);
			}
			return len;
		}

		internal bool CanReuse(RVA origRva, uint origSize) => GetLengthAt(origRva) <= origSize;

		/// <summary>
		/// Gets the number of bytes that are written if the body is written at <paramref name="rva"/>
		/// </summary>
		/// <param name="rva">RVA</param>
		internal uint GetLengthAt(RVA rva) {
			if (HasExtraSections) {
				var rva2 = rva + (uint)Code.Length;
				rva2 = rva2.AlignUp(EXTRA_SECTIONS_ALIGNMENT);
				rva2 += (uint)extraSections.Length;
				return (uint)rva2 - (uint)rva;
			}
			return (uint)Code.Length;
		}

		/// <inheritdoc/>
		public void SetOffset(FileOffset offset, RVA rva) {
			Debug2.Assert(RVA == 0);
			FileOffset = offset;
			RVA = rva;
			if (HasExtraSections) {
				var rva2 = rva + (uint)Code.Length;
				rva2 = rva2.AlignUp(EXTRA_SECTIONS_ALIGNMENT);
				rva2 += (uint)extraSections.Length;
				length = (uint)rva2 - (uint)rva;
			}
			else
				length = (uint)Code.Length;
		}

		/// <inheritdoc/>
		public uint GetFileLength() => length;

		/// <inheritdoc/>
		public uint GetVirtualSize() => GetFileLength();

		/// <inheritdoc/>
		public uint CalculateAlignment() => 0;

		/// <inheritdoc/>
		public void WriteTo(DataWriter writer) {
			writer.WriteBytes(Code);
			if (HasExtraSections) {
				var rva2 = RVA + (uint)Code.Length;
				writer.WriteZeros(unchecked((int)rva2.AlignUp(EXTRA_SECTIONS_ALIGNMENT) - (int)rva2));
				writer.WriteBytes(extraSections);
			}
		}

		/// <inheritdoc/>
		public override int GetHashCode() => unchecked(Utils.GetHashCode(Code) + Utils.GetHashCode(extraSections));

		/// <inheritdoc/>
		public override bool Equals(object? obj) {
			if (obj is not MethodBody other)
				return false;
			return Utils.Equals(Code, other.Code) &&
				Utils.Equals(extraSections, other.extraSections);
		}
	}
}
