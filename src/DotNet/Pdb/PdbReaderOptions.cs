// dnlib: See LICENSE.txt for more info

using System;

namespace dnlib.DotNet.Pdb {
	/// <summary>
	/// PDB reader options
	/// </summary>
	[Flags]
	public enum PdbReaderOptions {
		/// <summary>
		/// No bit is set
		/// </summary>
		None                    = 0,

		/// <summary>
		/// Use the COM Windows PDB reader instead of the managed Windows PDB reader.
		/// 
		/// This is NOT recommended since the COM reader can only be called on the same
		/// thread it was created on. It also requires a Windows OS.
		///
		/// Don't use it to read PDB files you don't trust: it's native code, and a corrupt PDB file can crash the
		/// process (an access violation can't be caught) or make the reader loop forever.
		///
		/// If this is not set, the managed PDB reader will be used. It's also used if the COM reader can't be
		/// created, eg. it's not a Windows OS, built-in COM interop is disabled (the default in trimmed and
		/// NativeAOT apps) or no symbol reader is installed.
		/// 
		/// This option is only used if it's a Windows PDB file, not if it's a Portable PDB file.
		/// </summary>
		MicrosoftComReader      = 0x00000001,

		/// <summary>
		/// Don't use Microsoft.DiaSymReader.Native. This is a NuGet package with an updated Windows PDB reader/writer implementation,
		/// and if it's available at runtime, dnlib will try to use it. If this option is set, dnlib won't use it.
		/// You have to add a reference to the NuGet package if you want to use it, dnlib has no reference to the NuGet package.
		/// 
		/// Only used if <see cref="MicrosoftComReader"/> is set and if it's a Windows PDB file
		/// </summary>
		NoDiaSymReader          = 0x00000002,

		/// <summary>
		/// Don't use diasymreader.dll's PDB reader that is shipped with .NET Framework.
		/// 
		/// Only used if <see cref="MicrosoftComReader"/> is set and if it's a Windows PDB file
		/// </summary>
		NoOldDiaSymReader       = 0x00000004,

		/// <summary>
		/// If the module has a PDB checksum debug directory entry, verify that the PDB's checksum matches it
		/// and don't use the PDB if it doesn't match. This is done for Portable PDB files, embedded Portable
		/// PDB files and Windows PDB files. It's ignored if the module has no PDB checksum debug directory entry
		/// with a supported hash algorithm.
		/// 
		/// The checksum is the checksum of the PDB file the compiler created. A converted PDB file (eg. a
		/// Portable PDB file converted to a Windows PDB file with Pdb2Pdb) won't match it and isn't used.
		/// 
		/// The whole PDB file is hashed so this could be slow if it's a big PDB file.
		/// 
		/// See https://github.com/dotnet/runtime/blob/main/docs/design/specs/PE-COFF.md#pdb-checksum-debug-directory-entry-type-19
		/// </summary>
		ValidatePdbChecksum     = 0x00000008,
	}
}
