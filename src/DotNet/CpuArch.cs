// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics.CodeAnalysis;
using dnlib.DotNet.Writer;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet {
	enum StubType {
		Export,
		EntryPoint,
	}

	abstract class CpuArch {
		// To support a new CPU arch, the easiest way is to check coreclr/src/ilasm/writer.cpp or
		// coreclr/src/dlls/mscorpe/stubs.h, eg. ExportStubAMD64Template, ExportStubX86Template,
		// ExportStubARMTemplate, ExportStubIA64Template, or use ilasm to generate a file with
		// exports and check the stub. ilasm has no ARM64 stub, see Arm64CpuArch.
		static readonly X86CpuArch x86CpuArch = new();
		static readonly X64CpuArch x64CpuArch = new();
		static readonly ItaniumCpuArch itaniumCpuArch = new();
		static readonly ArmCpuArch armCpuArch = new();
		static readonly Arm64CpuArch arm64CpuArch = new();

		/// <summary>
		/// Gets the required alignment for the stubs, must be a power of 2
		/// </summary>
		/// <param name="stubType">Stub type</param>
		/// <returns></returns>
		public abstract uint GetStubAlignment(StubType stubType);

		/// <summary>
		/// Gets the size of a stub, it doesn't have to be a multiple of <see cref="GetStubAlignment(StubType)"/>
		/// </summary>
		/// <param name="stubType">Stub type</param>
		/// <returns></returns>
		public abstract uint GetStubSize(StubType stubType);

		/// <summary>
		/// Gets the offset of the code (entry point) relative to the start of the stub
		/// </summary>
		/// <param name="stubType">Stub type</param>
		/// <returns></returns>
		public abstract uint GetStubCodeOffset(StubType stubType);

		public static bool TryGetCpuArch(Machine machine, [NotNullWhen(true)] out CpuArch? cpuArch) {
			switch (machine) {
			case Machine.I386:
			case Machine.I386_Native_Apple:
			case Machine.I386_Native_FreeBSD:
			case Machine.I386_Native_Linux:
			case Machine.I386_Native_NetBSD:
			case Machine.I386_Native_OpenBSD:
			case Machine.I386_Native_Sun:
				cpuArch = x86CpuArch;
				return true;

			case Machine.AMD64:
			case Machine.AMD64_Native_Apple:
			case Machine.AMD64_Native_FreeBSD:
			case Machine.AMD64_Native_Linux:
			case Machine.AMD64_Native_NetBSD:
			case Machine.AMD64_Native_OpenBSD:
			case Machine.AMD64_Native_Sun:
				cpuArch = x64CpuArch;
				return true;

			case Machine.IA64:
				cpuArch = itaniumCpuArch;
				return true;

			case Machine.ARMNT:
			case Machine.ARMNT_Native_Apple:
			case Machine.ARMNT_Native_FreeBSD:
			case Machine.ARMNT_Native_Linux:
			case Machine.ARMNT_Native_NetBSD:
			case Machine.ARMNT_Native_OpenBSD:
			case Machine.ARMNT_Native_Sun:
				cpuArch = armCpuArch;
				return true;

			case Machine.ARM64:
			case Machine.ARM64_Native_Apple:
			case Machine.ARM64_Native_FreeBSD:
			case Machine.ARM64_Native_Linux:
			case Machine.ARM64_Native_NetBSD:
			case Machine.ARM64_Native_OpenBSD:
			case Machine.ARM64_Native_Sun:
				cpuArch = arm64CpuArch;
				return true;

			default:
				cpuArch = null;
				return false;
			}
		}

		/// <summary>
		/// Gets the RVA of the func field that the stub jumps to
		/// </summary>
		/// <param name="reader">Reader, positioned at the stub func</param>
		/// <param name="peImage">PE image</param>
		/// <param name="funcRva">Updated with RVA of func field</param>
		/// <returns></returns>
		public bool TryGetExportedRvaFromStub(ref DataReader reader, IPEImage peImage, out uint funcRva) =>
			TryGetExportedRvaFromStubCore(ref reader, peImage, out funcRva);

		protected abstract bool TryGetExportedRvaFromStubCore(ref DataReader reader, IPEImage peImage, out uint funcRva);

		/// <summary>
		/// <c>true</c> if <see cref="WriteStubRelocs(StubType, RelocDirectory, IChunk, uint)"/> adds relocs
		/// </summary>
		public virtual bool HasStubRelocs => true;

		/// <summary>
		/// Writes stub relocs, if needed
		/// </summary>
		/// <param name="stubType">Stub type</param>
		/// <param name="relocDirectory">Reloc directory</param>
		/// <param name="chunk">The chunk where this stub will be written to</param>
		/// <param name="stubOffset">Offset of this stub in <paramref name="chunk"/></param>
		public abstract void WriteStubRelocs(StubType stubType, RelocDirectory relocDirectory, IChunk chunk, uint stubOffset);

		/// <summary>
		/// Writes the stub that jumps to the managed function
		/// </summary>
		/// <param name="stubType">Stub type</param>
		/// <param name="writer">Writer</param>
		/// <param name="imageBase">Image base</param>
		/// <param name="stubRva">RVA of this stub</param>
		/// <param name="managedFuncRva">RVA of a pointer-sized field that contains the absolute address of the managed function</param>
		public abstract void WriteStub(StubType stubType, DataWriter writer, ulong imageBase, uint stubRva, uint managedFuncRva);
	}

	sealed class X86CpuArch : CpuArch {
		public override uint GetStubAlignment(StubType stubType) => stubType switch {
			StubType.Export or StubType.EntryPoint => 4,
			_ => throw new ArgumentOutOfRangeException(nameof(stubType)),
		};

		public override uint GetStubSize(StubType stubType) => stubType switch {
			StubType.Export or StubType.EntryPoint => 2/*padding*/ + 6,
			_ => throw new ArgumentOutOfRangeException(nameof(stubType)),
		};

		public override uint GetStubCodeOffset(StubType stubType) => stubType switch {
			StubType.Export or StubType.EntryPoint => 2/*padding*/,
			_ => throw new ArgumentOutOfRangeException(nameof(stubType)),
		};

		protected override bool TryGetExportedRvaFromStubCore(ref DataReader reader, IPEImage peImage, out uint funcRva) {
			funcRva = 0;

			// FF25xxxxxxxx		jmp DWORD PTR [xxxxxxxx]
			if (!reader.CanRead(6U))
				return false;
			if (reader.ReadUInt16() != 0x25FF)
				return false;
			funcRva = unchecked(reader.ReadUInt32() - (uint)peImage.ImageNTHeaders.OptionalHeader.ImageBase);
			return true;
		}

		public override void WriteStubRelocs(StubType stubType, RelocDirectory relocDirectory, IChunk chunk, uint stubOffset) {
			switch (stubType) {
			case StubType.Export:
			case StubType.EntryPoint:
				relocDirectory.Add(chunk, stubOffset + 4);
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(stubType));
			}
		}

		public override void WriteStub(StubType stubType, DataWriter writer, ulong imageBase, uint stubRva, uint managedFuncRva) {
			switch (stubType) {
			case StubType.Export:
			case StubType.EntryPoint:
				writer.WriteUInt16(0);// padding
				writer.WriteUInt16(0x25FF);
				writer.WriteUInt32(unchecked((uint)imageBase + managedFuncRva));
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(stubType));
			}
		}
	}

	sealed class X64CpuArch : CpuArch {
		public override uint GetStubAlignment(StubType stubType) => stubType switch {
			StubType.Export or StubType.EntryPoint => 4,
			_ => throw new ArgumentOutOfRangeException(nameof(stubType)),
		};

		public override uint GetStubSize(StubType stubType) => stubType switch {
			StubType.Export or StubType.EntryPoint => 2/*padding*/ + 12,
			_ => throw new ArgumentOutOfRangeException(nameof(stubType)),
		};

		public override uint GetStubCodeOffset(StubType stubType) => stubType switch {
			StubType.Export or StubType.EntryPoint => 2/*padding*/,
			_ => throw new ArgumentOutOfRangeException(nameof(stubType)),
		};

		protected override bool TryGetExportedRvaFromStubCore(ref DataReader reader, IPEImage peImage, out uint funcRva) {
			funcRva = 0;

			// 48A1xxxxxxxxxxxxxxxx		movabs	rax,[xxxxxxxxxxxxxxxx]
			// FFE0						jmp		rax
			uint startPosition = reader.Position;
			if (reader.CanRead(12U) && reader.ReadUInt16() == 0xA148) {
				ulong absAddr = reader.ReadUInt64();
				if (reader.ReadUInt16() != 0xE0FF)
					return false;
				ulong rva = unchecked(absAddr - peImage.ImageNTHeaders.OptionalHeader.ImageBase);
				if (rva > uint.MaxValue)
					return false;
				funcRva = (uint)rva;
				return true;
			}
			reader.Position = startPosition;
			return TryGetExportedRvaFromMicrosoftCppStub(ref reader, peImage, out funcRva);
		}

		// The stub that Microsoft's C++ compiler writes (C++/CLI):
		//
		// EB08				jmp		short second
		// 0F0B				ud2
		// FF25xxxxxxxx		jmp		QWORD PTR [rip+xxxxxxxx]	; the slot without the flag "retain AppDomain"
		// second:
		// FF25xxxxxxxx		jmp		QWORD PTR [rip+xxxxxxxx]
		static bool TryGetExportedRvaFromMicrosoftCppStub(ref DataReader reader, IPEImage peImage, out uint funcRva) {
			funcRva = 0;
			if (!reader.CanRead(2U))
				return false;
			if (reader.ReadByte() == 0xEB) {
				long target = (long)reader.Position + 1 + reader.ReadSByte();
				if (target < 0 || target > reader.Length)
					return false;
				reader.Position = (uint)target;
			}
			else
				reader.Position--;
			if (!reader.CanRead(6U))
				return false;
			if (reader.ReadUInt16() != 0x25FF)
				return false;
			int displacement = reader.ReadInt32();
			// The address is relative to the address of the next instruction
			uint nextInstrRva = (uint)peImage.ToRVA((FileOffset)reader.CurrentOffset);
			if (nextInstrRva == 0)
				return false;
			long slotRva = (long)nextInstrRva + displacement;
			if (slotRva is <= 0 or > uint.MaxValue)
				return false;
			funcRva = (uint)slotRva;
			return true;
		}

		public override void WriteStubRelocs(StubType stubType, RelocDirectory relocDirectory, IChunk chunk, uint stubOffset) {
			switch (stubType) {
			case StubType.Export:
			case StubType.EntryPoint:
				relocDirectory.Add(chunk, stubOffset + 4);
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(stubType));
			}
		}

		public override void WriteStub(StubType stubType, DataWriter writer, ulong imageBase, uint stubRva, uint managedFuncRva) {
			switch (stubType) {
			case StubType.Export:
			case StubType.EntryPoint:
				writer.WriteUInt16(0);// padding
				writer.WriteUInt16(0xA148);
				writer.WriteUInt64(unchecked(imageBase + managedFuncRva));
				writer.WriteUInt16(0xE0FF);
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(stubType));
			}
		}
	}

	sealed class ItaniumCpuArch : CpuArch {
		public override uint GetStubAlignment(StubType stubType) => stubType switch {
			StubType.Export or StubType.EntryPoint => 16,
			_ => throw new ArgumentOutOfRangeException(nameof(stubType)),
		};

		public override uint GetStubSize(StubType stubType) => stubType switch {
			StubType.Export or StubType.EntryPoint => 0x30,
			_ => throw new ArgumentOutOfRangeException(nameof(stubType)),
		};

		public override uint GetStubCodeOffset(StubType stubType) => stubType switch {
			StubType.Export or StubType.EntryPoint => 0x20,
			_ => throw new ArgumentOutOfRangeException(nameof(stubType)),
		};

		protected override bool TryGetExportedRvaFromStubCore(ref DataReader reader, IPEImage peImage, out uint funcRva) {
			funcRva = 0;

			// From ExportStubIA64Template in coreclr/src/ilasm/writer.cpp
			//
			// ld8    r9  = [gp]    ;;
			// ld8    r10 = [r9],8
			// nop.i                ;;
			// ld8    gp  = [r9]
			// mov    b6  = r10
			// br.cond.sptk.few  b6
			//
			// 0x0B, 0x48, 0x00, 0x02, 0x18, 0x10, 0xA0, 0x40, 
			// 0x24, 0x30, 0x28, 0x00, 0x00, 0x00, 0x04, 0x00, 
			// 0x10, 0x08, 0x00, 0x12, 0x18, 0x10, 0x60, 0x50, 
			// 0x04, 0x80, 0x03, 0x00, 0x60, 0x00, 0x80, 0x00,
			// 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,//address of the template
			// 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 //address of VTFixup slot
			if (!reader.CanRead(16U))
				return false;
			ulong addrTemplate = reader.ReadUInt64();
			ulong absAddr = reader.ReadUInt64();
			var templateOffset = peImage.ToFileOffset(unchecked((RVA)(addrTemplate - peImage.ImageNTHeaders.OptionalHeader.ImageBase)));
			if (templateOffset == 0)
				return false;
			// The template is 4 qwords
			if ((uint)templateOffset > reader.Length || reader.Length - (uint)templateOffset < 32)
				return false;
			reader.Position = (uint)templateOffset;
			if (reader.ReadUInt64() != 0x40A010180200480BUL)
				return false;
			if (reader.ReadUInt64() != 0x0004000000283024UL)
				return false;
			if (reader.ReadUInt64() != 0x5060101812000810UL)
				return false;
			if (reader.ReadUInt64() != 0x0080006000038004UL)
				return false;

			ulong rva = unchecked(absAddr - peImage.ImageNTHeaders.OptionalHeader.ImageBase);
			if (rva > uint.MaxValue)
				return false;
			funcRva = (uint)rva;
			return true;
		}

		public override void WriteStubRelocs(StubType stubType, RelocDirectory relocDirectory, IChunk chunk, uint stubOffset) {
			switch (stubType) {
			case StubType.Export:
			case StubType.EntryPoint:
				relocDirectory.Add(chunk, stubOffset + 0x20);
				relocDirectory.Add(chunk, stubOffset + 0x28);
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(stubType));
			}
		}

		public override void WriteStub(StubType stubType, DataWriter writer, ulong imageBase, uint stubRva, uint managedFuncRva) {
			switch (stubType) {
			case StubType.Export:
			case StubType.EntryPoint:
				writer.WriteUInt64(0x40A010180200480BUL);
				writer.WriteUInt64(0x0004000000283024UL);
				writer.WriteUInt64(0x5060101812000810UL);
				writer.WriteUInt64(0x0080006000038004UL);
				writer.WriteUInt64(unchecked(imageBase + stubRva));
				writer.WriteUInt64(unchecked(imageBase + managedFuncRva));
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(stubType));
			}
		}
	}

	sealed class ArmCpuArch : CpuArch {
		public override uint GetStubAlignment(StubType stubType) => stubType switch {
			StubType.Export or StubType.EntryPoint => 4,
			_ => throw new ArgumentOutOfRangeException(nameof(stubType)),
		};

		public override uint GetStubSize(StubType stubType) => stubType switch {
			StubType.Export or StubType.EntryPoint => 8,
			_ => throw new ArgumentOutOfRangeException(nameof(stubType)),
		};

		public override uint GetStubCodeOffset(StubType stubType) => stubType switch {
			StubType.Export or StubType.EntryPoint => 0,
			_ => throw new ArgumentOutOfRangeException(nameof(stubType)),
		};

		protected override bool TryGetExportedRvaFromStubCore(ref DataReader reader, IPEImage peImage, out uint funcRva) {
			funcRva = 0;

			// DFF800F0		ldr.w	pc,[pc]
			// xxxxxxxx
			if (!reader.CanRead(8U))
				return false;
			if (reader.ReadUInt32() != 0xF000F8DF)
				return false;
			funcRva = unchecked(reader.ReadUInt32() - (uint)peImage.ImageNTHeaders.OptionalHeader.ImageBase);
			return true;
		}

		public override void WriteStubRelocs(StubType stubType, RelocDirectory relocDirectory, IChunk chunk, uint stubOffset) {
			switch (stubType) {
			case StubType.Export:
			case StubType.EntryPoint:
				relocDirectory.Add(chunk, stubOffset + 4);
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(stubType));
			}
		}

		public override void WriteStub(StubType stubType, DataWriter writer, ulong imageBase, uint stubRva, uint managedFuncRva) {
			switch (stubType) {
			case StubType.Export:
			case StubType.EntryPoint:
				writer.WriteUInt32(0xF000F8DF);
				writer.WriteUInt32(unchecked((uint)imageBase + managedFuncRva));
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(stubType));
			}
		}
	}

	// ilasm can't create ARM64 files with exported methods, so there's no stub to copy. This is the stub that
	// Microsoft's C++ compiler (C++/CLI) writes to jump to the address in a vtable fixup slot. The address of
	// the slot is relative to the address of the code, so there's nothing to relocate.
	sealed class Arm64CpuArch : CpuArch {
		const uint AdrpX9 = 0x90000009;
		const uint LdrX9X9 = 0xF9400129;
		const uint BrX9 = 0xD61F0120;

		public override bool HasStubRelocs => false;

		public override uint GetStubAlignment(StubType stubType) => stubType switch {
			StubType.Export or StubType.EntryPoint => 4,
			_ => throw new ArgumentOutOfRangeException(nameof(stubType)),
		};

		public override uint GetStubSize(StubType stubType) => stubType switch {
			StubType.Export or StubType.EntryPoint => 12,
			_ => throw new ArgumentOutOfRangeException(nameof(stubType)),
		};

		public override uint GetStubCodeOffset(StubType stubType) => stubType switch {
			StubType.Export or StubType.EntryPoint => 0,
			_ => throw new ArgumentOutOfRangeException(nameof(stubType)),
		};

		protected override bool TryGetExportedRvaFromStubCore(ref DataReader reader, IPEImage peImage, out uint funcRva) {
			funcRva = 0;

			// x9xxxxx0		adrp	x9,page of the slot
			// 29xx4xF9		ldr		x9,[x9,#offset of the slot in the page]
			// 20011FD6		br		x9
			//
			// Other tools can use other registers (linkers use x16 to jump to an imported function), and
			// the offset can be added by its own instruction:
			//
			// 29xxxx91		add		x9,x9,#offset of the slot in the page
			// 290140F9		ldr		x9,[x9]
			if (!reader.CanRead(12U))
				return false;
			uint stubRva = (uint)peImage.ToRVA((FileOffset)reader.CurrentOffset);
			if (stubRva == 0)
				return false;
			uint adrp = reader.ReadUInt32();
			if ((adrp & 0x9F000000) != 0x90000000)
				return false;
			uint addressReg = adrp & 0x1F;
			// A signed number of 4K pages: the high 19 bits are at bit 5, the low 2 bits are at bit 29
			long pages = unchecked((int)(((adrp >> 5 & 0x7FFFF) << 2 | adrp >> 29 & 3) << 11)) >> 11;
			long slotRva = (long)(stubRva & ~0xFFFU) + pages * 0x1000;

			uint instr = reader.ReadUInt32();
			if ((instr & 0xFFC003FF) == (0x91000000 | addressReg << 5 | addressReg)) {
				slotRva += instr >> 10 & 0xFFF;
				if (!reader.CanRead(8U))
					return false;
				instr = reader.ReadUInt32();
			}
			// 64-bit load, the offset is a number of 8 byte elements
			if ((instr & 0xFFC003E0) != (0xF9400000 | addressReg << 5))
				return false;
			slotRva += (instr >> 10 & 0xFFF) * 8;
			uint targetReg = instr & 0x1F;
			if (reader.ReadUInt32() != (0xD61F0000 | targetReg << 5))
				return false;

			if (slotRva is <= 0 or > uint.MaxValue)
				return false;
			funcRva = (uint)slotRva;
			return true;
		}

		public override void WriteStubRelocs(StubType stubType, RelocDirectory relocDirectory, IChunk chunk, uint stubOffset) {
			switch (stubType) {
			case StubType.Export:
			case StubType.EntryPoint:
				// The stub has no absolute address
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(stubType));
			}
		}

		public override void WriteStub(StubType stubType, DataWriter writer, ulong imageBase, uint stubRva, uint managedFuncRva) {
			switch (stubType) {
			case StubType.Export:
			case StubType.EntryPoint:
				// The load instruction can only read an 8 byte value at an address that's a multiple of 8
				if ((managedFuncRva & 7) != 0)
					throw new InvalidOperationException("The address that the ARM64 stub reads must be aligned");
				// The image base is a multiple of the page size, so the pages are the same at any address
				uint pages = unchecked((uint)((int)(managedFuncRva >> 12) - (int)(stubRva >> 12)));
				writer.WriteUInt32(AdrpX9 | (pages & 3) << 29 | (pages >> 2 & 0x7FFFF) << 5);
				writer.WriteUInt32(LdrX9X9 | (managedFuncRva & 0xFFF) / 8 << 10);
				writer.WriteUInt32(BrX9);
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(stubType));
			}
		}
	}
}
