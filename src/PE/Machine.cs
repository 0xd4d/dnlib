// dnlib: See LICENSE.txt for more info

namespace dnlib.PE {
	/// <summary>
	/// IMAGE_FILE_HEADER.Machine enum
	/// </summary>
	public enum Machine : ushort {
		/// <summary>Unknown machine</summary>
		Unknown     = 0,
		/// <summary>x86</summary>
		I386        = 0x014C,
		/// <summary>MIPS little-endian, 0x160 big-endian</summary>
		R3000       = 0x0162,
		/// <summary>MIPS little-endian</summary>
		R4000       = 0x0166,
		/// <summary>MIPS little-endian</summary>
		R10000      = 0x0168,
		/// <summary>MIPS little-endian WCE v2</summary>
		WCEMIPSV2   = 0x0169,
		/// <summary>Alpha_AXP</summary>
		ALPHA       = 0x0184,
		/// <summary>SH3 little-endian</summary>
		SH3         = 0x01A2,
		/// <summary></summary>
		SH3DSP      = 0x01A3,
		/// <summary>SH3E little-endian</summary>
		SH3E        = 0x01A4,
		/// <summary>SH4 little-endian</summary>
		SH4         = 0x01A6,
		/// <summary>SH5</summary>
		SH5         = 0x01A8,
		/// <summary>ARM Little-Endian</summary>
		ARM         = 0x01C0,
		/// <summary>ARM Thumb/Thumb-2 Little-Endian</summary>
		THUMB       = 0x01C2,
		/// <summary>ARM Thumb-2 Little-Endian</summary>
		ARMNT       = 0x01C4,
		/// <summary></summary>
		AM33        = 0x01D3,
		/// <summary>IBM PowerPC Little-Endian</summary>
		POWERPC     = 0x01F0,
		/// <summary></summary>
		POWERPCFP   = 0x01F1,
		/// <summary>IA-64</summary>
		IA64        = 0x0200,
		/// <summary></summary>
		MIPS16      = 0x0266,
		/// <summary></summary>
		ALPHA64     = 0x0284,
		/// <summary></summary>
		MIPSFPU     = 0x0366,
		/// <summary></summary>
		MIPSFPU16   = 0x0466,
		/// <summary>Infineon</summary>
		TRICORE     = 0x0520,
		/// <summary></summary>
		CEF         = 0x0CEF,
		/// <summary>EFI Byte Code</summary>
		EBC         = 0x0EBC,
		/// <summary>RISC-V 32-bit</summary>
		RISCV32     = 0x5032,
		/// <summary>RISC-V 64-bit</summary>
		RISCV64     = 0x5064,
		/// <summary>RISC-V 128-bit</summary>
		RISCV128    = 0x5128,
		/// <summary>LoongArch 32-bit</summary>
		LOONGARCH32 = 0x6232,
		/// <summary>LoongArch 64-bit</summary>
		LOONGARCH64 = 0x6264,
		/// <summary>x64</summary>
		AMD64       = 0x8664,
		/// <summary>M32R little-endian</summary>
		M32R        = 0x9041,
		/// <summary>ARM64EC (Emulation Compatible) object files. Linked ARM64EC images normally use <see cref="AMD64"/></summary>
		ARM64EC     = 0xA641,
		/// <summary>ARM64X (hybrid ARM64 and ARM64EC). Linked ARM64X images normally use <see cref="ARM64"/></summary>
		ARM64X      = 0xA64E,
		/// <summary></summary>
		ARM64       = 0xAA64,
		/// <summary></summary>
		CEE         = 0xC0EE,

		// Search for IMAGE_FILE_MACHINE_NATIVE and IMAGE_FILE_MACHINE_NATIVE_OS_OVERRIDE here:
		//		https://github.com/dotnet/runtime/blob/main/src/coreclr/inc/pedecoder.h
		// Note that IMAGE_FILE_MACHINE_NATIVE_OS_OVERRIDE == 0 if it's Windows
		// s390x and wasm both use IMAGE_FILE_MACHINE_UNKNOWN (0) so S390X_Native_* is also used by wasm
		// ppc64 uses IMAGE_FILE_MACHINE_POWERPC

#pragma warning disable 1591 // Missing XML comment for publicly visible type or member
		I386_Native_Apple = I386 ^ 0x4644,
		AMD64_Native_Apple = AMD64 ^ 0x4644,
		ARMNT_Native_Apple = ARMNT ^ 0x4644,
		ARM64_Native_Apple = ARM64 ^ 0x4644,
		S390X_Native_Apple = Unknown ^ 0x4644,
		LOONGARCH64_Native_Apple = LOONGARCH64 ^ 0x4644,
		RISCV64_Native_Apple = RISCV64 ^ 0x4644,
		POWERPC64_Native_Apple = POWERPC ^ 0x4644,

		I386_Native_FreeBSD = I386 ^ 0xADC4,
		AMD64_Native_FreeBSD = AMD64 ^ 0xADC4,
		ARMNT_Native_FreeBSD = ARMNT ^ 0xADC4,
		ARM64_Native_FreeBSD = ARM64 ^ 0xADC4,
		S390X_Native_FreeBSD = Unknown ^ 0xADC4,
		LOONGARCH64_Native_FreeBSD = LOONGARCH64 ^ 0xADC4,
		RISCV64_Native_FreeBSD = RISCV64 ^ 0xADC4,
		POWERPC64_Native_FreeBSD = POWERPC ^ 0xADC4,

		I386_Native_Linux = I386 ^ 0x7B79,
		AMD64_Native_Linux = AMD64 ^ 0x7B79,
		ARMNT_Native_Linux = ARMNT ^ 0x7B79,
		ARM64_Native_Linux = ARM64 ^ 0x7B79,
		S390X_Native_Linux = Unknown ^ 0x7B79,
		LOONGARCH64_Native_Linux = LOONGARCH64 ^ 0x7B79,
		RISCV64_Native_Linux = RISCV64 ^ 0x7B79,
		POWERPC64_Native_Linux = POWERPC ^ 0x7B79,

		I386_Native_NetBSD = I386 ^ 0x1993,
		AMD64_Native_NetBSD = AMD64 ^ 0x1993,
		ARMNT_Native_NetBSD = ARMNT ^ 0x1993,
		ARM64_Native_NetBSD = ARM64 ^ 0x1993,
		S390X_Native_NetBSD = Unknown ^ 0x1993,
		LOONGARCH64_Native_NetBSD = LOONGARCH64 ^ 0x1993,
		RISCV64_Native_NetBSD = RISCV64 ^ 0x1993,
		POWERPC64_Native_NetBSD = POWERPC ^ 0x1993,

		I386_Native_OpenBSD = I386 ^ 0xADC5,
		AMD64_Native_OpenBSD = AMD64 ^ 0xADC5,
		ARMNT_Native_OpenBSD = ARMNT ^ 0xADC5,
		ARM64_Native_OpenBSD = ARM64 ^ 0xADC5,
		S390X_Native_OpenBSD = Unknown ^ 0xADC5,
		LOONGARCH64_Native_OpenBSD = LOONGARCH64 ^ 0xADC5,
		RISCV64_Native_OpenBSD = RISCV64 ^ 0xADC5,
		POWERPC64_Native_OpenBSD = POWERPC ^ 0xADC5,

		I386_Native_Sun = I386 ^ 0x1992,
		AMD64_Native_Sun = AMD64 ^ 0x1992,
		ARMNT_Native_Sun = ARMNT ^ 0x1992,
		ARM64_Native_Sun = ARM64 ^ 0x1992,
		S390X_Native_Sun = Unknown ^ 0x1992,
		LOONGARCH64_Native_Sun = LOONGARCH64 ^ 0x1992,
		RISCV64_Native_Sun = RISCV64 ^ 0x1992,
		POWERPC64_Native_Sun = POWERPC ^ 0x1992,
#pragma warning restore 1591 // Missing XML comment for publicly visible type or member
	}

	/// <summary>
	/// Extensions
	/// </summary>
	public static class MachineExtensions {
		/// <summary>
		/// Gets the machine without the OS, eg. <see cref="Machine.AMD64"/> if it's <see cref="Machine.AMD64_Native_Linux"/>
		/// </summary>
		internal static Machine RemoveOS(this Machine machine) =>
			machine.IsI386() ? Machine.I386 :
			machine.IsAMD64() ? Machine.AMD64 :
			machine.IsARMNT() ? Machine.ARMNT :
			machine.IsARM64() ? Machine.ARM64 :
			machine.IsLoongArch64() ? Machine.LOONGARCH64 :
			machine.IsRISCV64() ? Machine.RISCV64 :
			machine;

		/// <summary>
		/// Checks if <paramref name="machine"/> is a 64-bit machine
		/// </summary>
		/// <param name="machine">Machine</param>
		/// <returns></returns>
		public static bool Is64Bit(this Machine machine) => machine switch {
			Machine.IA64 or Machine.AMD64 or Machine.AMD64_Native_Apple or Machine.AMD64_Native_FreeBSD or Machine.AMD64_Native_Linux or
				Machine.AMD64_Native_NetBSD or Machine.AMD64_Native_OpenBSD or Machine.AMD64_Native_Sun or
				Machine.ARM64EC or Machine.ARM64X or Machine.ARM64 or
				Machine.ARM64_Native_Apple or Machine.ARM64_Native_FreeBSD or Machine.ARM64_Native_Linux or Machine.ARM64_Native_NetBSD or
				Machine.ARM64_Native_OpenBSD or Machine.ARM64_Native_Sun or Machine.LOONGARCH64 or Machine.LOONGARCH64_Native_Apple or
				Machine.LOONGARCH64_Native_FreeBSD or Machine.LOONGARCH64_Native_Linux or Machine.LOONGARCH64_Native_NetBSD or
				Machine.LOONGARCH64_Native_OpenBSD or Machine.LOONGARCH64_Native_Sun or Machine.RISCV64 or Machine.RISCV64_Native_Apple or
				Machine.RISCV64_Native_FreeBSD or Machine.RISCV64_Native_Linux or Machine.RISCV64_Native_NetBSD or Machine.RISCV64_Native_OpenBSD or
				Machine.RISCV64_Native_Sun or Machine.POWERPC64_Native_Apple or Machine.POWERPC64_Native_FreeBSD or Machine.POWERPC64_Native_Linux or
				Machine.POWERPC64_Native_NetBSD or Machine.POWERPC64_Native_OpenBSD or Machine.POWERPC64_Native_Sun => true,
			// It uses value 0==Unknown but we can't assume it's always s390x
			//case Machine.Unknown:
			Machine.S390X_Native_Apple or Machine.S390X_Native_FreeBSD or Machine.S390X_Native_Linux or Machine.S390X_Native_NetBSD or
				Machine.S390X_Native_OpenBSD or Machine.S390X_Native_Sun => true,
			_ => false,
		};

		/// <summary>
		/// Checks if <paramref name="machine"/> is <see cref="Machine.I386"/>, <see cref="Machine.I386_Native_Apple"/>, etc...
		/// </summary>
		/// <param name="machine">Machine</param>
		/// <returns></returns>
		public static bool IsI386(this Machine machine) => machine switch {
			Machine.I386 or Machine.I386_Native_Apple or Machine.I386_Native_FreeBSD or Machine.I386_Native_Linux or Machine.I386_Native_NetBSD or
				Machine.I386_Native_OpenBSD or Machine.I386_Native_Sun => true,
			_ => false,
		};

		/// <summary>
		/// Checks if <paramref name="machine"/> is <see cref="Machine.AMD64"/>, <see cref="Machine.AMD64_Native_Apple"/>, etc...
		/// </summary>
		/// <param name="machine">Machine</param>
		/// <returns></returns>
		public static bool IsAMD64(this Machine machine) => machine switch {
			Machine.AMD64 or Machine.AMD64_Native_Apple or Machine.AMD64_Native_FreeBSD or Machine.AMD64_Native_Linux or
				Machine.AMD64_Native_NetBSD or Machine.AMD64_Native_OpenBSD or Machine.AMD64_Native_Sun => true,
			_ => false,
		};

		/// <summary>
		/// Checks if <paramref name="machine"/> is <see cref="Machine.ARMNT"/>, <see cref="Machine.ARMNT_Native_Apple"/>, etc...
		/// </summary>
		/// <param name="machine">Machine</param>
		/// <returns></returns>
		public static bool IsARMNT(this Machine machine) => machine switch {
			Machine.ARMNT or Machine.ARMNT_Native_Apple or Machine.ARMNT_Native_FreeBSD or Machine.ARMNT_Native_Linux or
				Machine.ARMNT_Native_NetBSD or Machine.ARMNT_Native_OpenBSD or Machine.ARMNT_Native_Sun => true,
			_ => false,
		};

		/// <summary>
		/// Checks if <paramref name="machine"/> is <see cref="Machine.ARM64"/>, <see cref="Machine.ARM64_Native_Apple"/>, etc...
		/// </summary>
		/// <param name="machine">Machine</param>
		/// <returns></returns>
		public static bool IsARM64(this Machine machine) => machine switch {
			Machine.ARM64 or Machine.ARM64_Native_Apple or Machine.ARM64_Native_FreeBSD or Machine.ARM64_Native_Linux or
				Machine.ARM64_Native_NetBSD or Machine.ARM64_Native_OpenBSD or Machine.ARM64_Native_Sun => true,
			_ => false,
		};

		/// <summary>
		/// Checks if <paramref name="machine"/> is s390x, <see cref="Machine.S390X_Native_Apple"/>, etc...
		/// </summary>
		/// <param name="machine">Machine</param>
		/// <returns></returns>
		public static bool IsS390x(this Machine machine) => machine switch {
			// It uses value 0==Unknown but we can't assume it's always s390x
			//case Machine.Unknown:
			Machine.S390X_Native_Apple or Machine.S390X_Native_FreeBSD or Machine.S390X_Native_Linux or Machine.S390X_Native_NetBSD or
				Machine.S390X_Native_OpenBSD or Machine.S390X_Native_Sun => true,
			_ => false,
		};

		/// <summary>
		/// Checks if <paramref name="machine"/> is <see cref="Machine.LOONGARCH64"/>, <see cref="Machine.LOONGARCH64_Native_Apple"/>, etc...
		/// </summary>
		/// <param name="machine">Machine</param>
		/// <returns></returns>
		public static bool IsLoongArch64(this Machine machine) => machine switch {
			Machine.LOONGARCH64 or Machine.LOONGARCH64_Native_Apple or Machine.LOONGARCH64_Native_FreeBSD or Machine.LOONGARCH64_Native_Linux or
				Machine.LOONGARCH64_Native_NetBSD or Machine.LOONGARCH64_Native_OpenBSD or Machine.LOONGARCH64_Native_Sun => true,
			_ => false,
		};

		/// <summary>
		/// Checks if <paramref name="machine"/> is <see cref="Machine.RISCV64"/>, <see cref="Machine.RISCV64_Native_Apple"/>, etc...
		/// </summary>
		/// <param name="machine">Machine</param>
		/// <returns></returns>
		public static bool IsRISCV64(this Machine machine) => machine switch {
			Machine.RISCV64 or Machine.RISCV64_Native_Apple or Machine.RISCV64_Native_FreeBSD or Machine.RISCV64_Native_Linux or
				Machine.RISCV64_Native_NetBSD or Machine.RISCV64_Native_OpenBSD or Machine.RISCV64_Native_Sun => true,
			_ => false,
		};

		/// <summary>
		/// Checks if <paramref name="machine"/> is ppc64, <see cref="Machine.POWERPC64_Native_Apple"/>, etc...
		/// </summary>
		/// <param name="machine">Machine</param>
		/// <returns></returns>
		public static bool IsPowerPC64(this Machine machine) => machine switch {
			// It uses value POWERPC but we can't assume it's always ppc64
			//case Machine.POWERPC:
			Machine.POWERPC64_Native_Apple or Machine.POWERPC64_Native_FreeBSD or Machine.POWERPC64_Native_Linux or Machine.POWERPC64_Native_NetBSD or
				Machine.POWERPC64_Native_OpenBSD or Machine.POWERPC64_Native_Sun => true,
			_ => false,
		};
	}
}
