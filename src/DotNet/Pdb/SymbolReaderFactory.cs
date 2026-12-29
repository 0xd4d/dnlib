// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using dnlib.DotNet.MD;
using dnlib.DotNet.Pdb.Symbols;
using dnlib.IO;
using dnlib.PE;

namespace dnlib.DotNet.Pdb {
	static class SymbolReaderFactory {
		public static SymbolReader? CreateFromAssemblyFile(PdbReaderOptions options, Metadata metadata, string assemblyFileName) {
			var pdbContext = new PdbReaderContext(metadata.PEImage, options);
			if (TryGetPdbFileName(pdbContext, assemblyFileName) is not { } pdbFileName)
				return TryCreateEmbeddedPortablePdbReader(pdbContext, metadata);
			var symReader = Create(options, metadata, pdbFileName, isFoundFile: true);
			if (symReader is null && metadata.PEImage is PEImage { IsWebcil: true })
				symReader = CreateFromFilesWithFingerprint(options, metadata, pdbContext, assemblyFileName);
			return symReader;
		}

		// The .NET SDK adds a fingerprint to the names of a WebAssembly app's files, and a PDB file has its own: App.<fingerprint>.wasm
		// and App.<another fingerprint>.pdb. The build output has them (bin/Debug/net10.0/wwwroot/_framework), a published app only if
		// CopyOutputSymbolsToPublishDirectory is true. The PDB ID is checked, so an old build's PDB file isn't used.
		static SymbolReader? CreateFromFilesWithFingerprint(PdbReaderOptions options, Metadata metadata, PdbReaderContext pdbContext, string assemblyFileName) {
			if (assemblyFileName.Length == 0 || !pdbContext.TryGetCodeViewData(out _, out _, out var pdbPath))
				return null;
			var name = pdbPath.Substring(pdbPath.LastIndexOfAny(windowsNameSepChars) + 1);
			const string extension = ".pdb";
			if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
				return null;
			string dir;
			try {
				dir = Path.GetDirectoryName(Path.GetFullPath(assemblyFileName))!;
			}
			catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) {
				return null;
			}
			if (WebcilFiles.GetFilesWithFingerprint(dir, extension).TryGetValue(name.Substring(0, name.Length - extension.Length), out var files)) {
				foreach (var file in files) {
					if (Create(options, metadata, file, isFoundFile: true) is { } reader)
						return reader;
				}
			}
			return null;
		}

		static string? TryGetPdbFileName(PdbReaderContext pdbContext, string assemblyFileName) {
			if (!pdbContext.TryGetCodeViewData(out _, out _, out var pdbWindowsFilename))
				return null;

			// Windows: a ':' isn't a name char ("C:x.pdb" is x.pdb in the current directory of drive C:)
			string pdbFilename;
			int index = pdbWindowsFilename.LastIndexOfAny(Path.DirectorySeparatorChar == '\\' ? windowsNameSepChars : windowsPathSepChars);
			if (index >= 0)
				pdbFilename = pdbWindowsFilename.Substring(index + 1);
			else
				pdbFilename = pdbWindowsFilename;

			string fileToCheck;
			try {
				fileToCheck = assemblyFileName.Length == 0 ? pdbFilename : Path.Combine(Path.GetDirectoryName(assemblyFileName)!, pdbFilename);
				if (!File2.Exists(fileToCheck)) {
					var ext = Path.GetExtension(pdbFilename);
					if (String2.IsNullOrEmpty(ext))
						ext = "pdb";
					fileToCheck = Path.ChangeExtension(assemblyFileName, ext);
				}
			}
			catch (ArgumentException) {
				return null;// Invalid filename
			}
			return fileToCheck;
		}
		static readonly char[] windowsPathSepChars = ['\\', '/'];
		static readonly char[] windowsNameSepChars = ['\\', '/', ':'];

		public static SymbolReader? Create(PdbReaderOptions options, Metadata metadata, string pdbFileName) =>
			Create(options, metadata, pdbFileName, isFoundFile: false);

		static SymbolReader? Create(PdbReaderOptions options, Metadata metadata, string pdbFileName, bool isFoundFile) {
			var pdbContext = new PdbReaderContext(metadata.PEImage, options);
			// The file can't be the module's PDB if there's no CodeView entry
			if (!pdbContext.HasDebugInfo)
				return TryCreateEmbeddedPortablePdbReader(pdbContext, metadata);
			return CreateCore(pdbContext, metadata, DataReaderFactoryUtils.TryCreateDataReaderFactory(pdbFileName, isFoundFile));
		}

		public static SymbolReader? Create(PdbReaderOptions options, Metadata metadata, byte[] pdbData) {
			var pdbContext = new PdbReaderContext(metadata.PEImage, options);
			if (!pdbContext.HasDebugInfo)
				return TryCreateEmbeddedPortablePdbReader(pdbContext, metadata);
			return CreateCore(pdbContext, metadata, ByteArrayDataReaderFactory.Create(pdbData, filename: null));
		}

		public static SymbolReader? Create(PdbReaderOptions options, Metadata metadata, DataReaderFactory? pdbStream) {
			PdbReaderContext pdbContext;
			try {
				pdbContext = new PdbReaderContext(metadata.PEImage, options);
			}
			catch {
				// The caller's stream is owned by us from the start
				pdbStream?.Dispose();
				throw;
			}
			return CreateCore(pdbContext, metadata, pdbStream);
		}

		static SymbolReader? CreateCore(PdbReaderContext pdbContext, Metadata metadata, DataReaderFactory? pdbStream) {
			SymbolReader? symReader = null;
			bool error = true;
			try {
#if NETSTANDARD || NETCOREAPP
				var isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
#else
				var isWindows = true;
#endif

				if ((pdbContext.Options & PdbReaderOptions.MicrosoftComReader) != 0 && isWindows && pdbStream is not null && IsWindowsPdb(pdbStream.CreateReader())) {
					symReader = Dss.SymbolReaderWriterFactory.Create(pdbContext, metadata, pdbStream, out bool noComReader);
					// Use the managed reader if there's no COM reader, eg. built-in COM interop is disabled (the
					// default in trimmed and NativeAOT apps) or no symbol reader is installed
					if (symReader is null && noComReader)
						symReader = CreateManagedCore(pdbContext, pdbStream);
				}
				else
					symReader = CreateManagedCore(pdbContext, pdbStream);

				// The PDB file has priority, like in System.Reflection.Metadata. The embedded PDB is used if
				// there's no PDB file or if it can't be read (eg. it's the PDB of another module).
				if (symReader is null) {
					// The readers own the stream and have disposed it
					pdbStream = null;
					symReader = TryCreateEmbeddedPortablePdbReader(pdbContext, metadata);
				}

				if (symReader is not null) {
					error = false;
					return symReader;
				}
			}
			catch (IOException) {
			}
			finally {
				if (error) {
					pdbStream?.Dispose();
					symReader?.Dispose();
				}
			}
			return null;
		}

		static bool IsWindowsPdb(DataReader reader) {
			const string SIG = "Microsoft C/C++ MSF 7.00\r\n\u001ADS\0";
			if (!reader.CanRead(SIG.Length))
				return false;
			return reader.ReadString(SIG.Length, Encoding.ASCII) == SIG;
		}

		public static SymbolReader? TryCreateEmbeddedPdbReader(PdbReaderOptions options, Metadata metadata) {
			var pdbContext = new PdbReaderContext(metadata.PEImage, options);
			return TryCreateEmbeddedPortablePdbReader(pdbContext, metadata);
		}

		static SymbolReader? CreateManagedCore(PdbReaderContext pdbContext, DataReaderFactory? pdbStream) {
			if (pdbStream is null)
				return null;
			try {
				var reader = pdbStream.CreateReader();
				if (reader.Length >= 4) {
					uint sig = reader.ReadUInt32();
					if (sig == 0x424A5342)
						return Portable.SymbolReaderFactory.TryCreate(pdbContext, pdbStream, isEmbeddedPortablePdb: false);
					return Managed.SymbolReaderFactory.Create(pdbContext, pdbStream);
				}
			}
			catch (IOException) {
			}
			pdbStream?.Dispose();
			return null;
		}

		static SymbolReader? TryCreateEmbeddedPortablePdbReader(PdbReaderContext pdbContext, Metadata metadata) =>
			Portable.SymbolReaderFactory.TryCreateEmbeddedPortablePdbReader(pdbContext, metadata);
	}
}
