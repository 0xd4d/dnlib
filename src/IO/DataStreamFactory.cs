// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics;
using dnlib.PE;

namespace dnlib.IO {
	/// <summary>
	/// Creates <see cref="DataStream"/>s
	/// </summary>
	public static unsafe class DataStreamFactory {
		static readonly bool supportsUnalignedAccesses = CalculateSupportsUnalignedAccesses();

		static bool CalculateSupportsUnalignedAccesses() {
			// The unaligned streams read a value with the byte order of the CPU, but the files are little endian.
			// The aligned streams read byte by byte and work with any byte order (eg. s390x is big endian).
			if (!BitConverter.IsLittleEndian)
				return false;
			// It could be an ARM CPU (eg. an old Mono without RuntimeInformation). The aligned streams work on any CPU.
			if (ProcessorArchUtils.IsProcessCpuArchitectureGuessed)
				return false;
			var machine = ProcessorArchUtils.GetProcessCpuArchitecture();
			switch (machine) {
			case Machine.I386:
			case Machine.AMD64:
			case Machine.LOONGARCH64:
			case Machine.POWERPC:
			case Machine.Unknown: // wasm
				return true;
			case Machine.ARMNT:
			case Machine.ARM64:
			case Machine.RISCV64: // misaligned accesses may trap or be emulated (slow)
				return false;
			default:
				Debug.Fail($"Unknown CPU arch: {machine}");
				return false;
			}
		}

		/// <summary>
		/// Creates a <see cref="DataStream"/> that reads from native memory
		/// </summary>
		/// <param name="data">Pointer to data</param>
		/// <returns></returns>
		public static DataStream Create(byte* data) => Create(data, owner: null);

		/// <summary>
		/// Creates a <see cref="DataStream"/> that reads from native memory
		/// </summary>
		/// <param name="data">Pointer to data</param>
		/// <param name="owner">The object that frees the memory when it's finalized, or <c>null</c>. It isn't garbage
		/// collected while a <see cref="DataReader"/> uses the stream.</param>
		/// <returns></returns>
		internal static DataStream Create(byte* data, object? owner) {
			if (data is null)
				throw new ArgumentNullException(nameof(data));
			if (supportsUnalignedAccesses)
				return new UnalignedNativeMemoryDataStream(data, owner);
			return new AlignedNativeMemoryDataStream(data, owner);
		}

		/// <summary>
		/// Creates a <see cref="DataStream"/> that reads from a byte array
		/// </summary>
		/// <param name="data">Data</param>
		/// <returns></returns>
		public static DataStream Create(byte[] data) {
			if (data is null)
				throw new ArgumentNullException(nameof(data));
			if (supportsUnalignedAccesses)
				return new UnalignedByteArrayDataStream(data);
			return new AlignedByteArrayDataStream(data);
		}
	}
}
