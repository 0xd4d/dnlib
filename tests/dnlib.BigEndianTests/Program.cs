// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Writer;
using dnlib.TestUtils.Dumping;

namespace dnlib.BigEndianTests {
	/// <summary>
	/// Reads every module in the directories with dnlib and prints one line per module: its name and hashes of
	/// the file itself, of the text dump of everything dnlib read, of the file written with new metadata, of the
	/// file written with preserved metadata, and of the file and portable PDB written if the module has a
	/// portable PDB. A step that throws prints the exception's type instead, and the program fails (also if a
	/// file isn't a .NET module): every file can be read and written, and an exception that both machines throw
	/// would otherwise be the same output.
	///
	/// The hash of the file itself shows that both machines read the same files: the same directories are
	/// given to both, not each machine's own .NET runtime (whose assemblies are built for its CPU).
	///
	/// A module is a little-endian file, and dnlib must read and write the same bytes on a big-endian CPU: the
	/// output of this program is the same on every machine. <c>../test-big-endian.sh</c> compares the output of a
	/// little-endian and a big-endian machine.
	///
	/// Usage: [--big-endian] [--part=i/n] directory...
	/// --big-endian: fail if this isn't a big-endian machine.
	/// --part=i/n: only check part i (0 to n - 1) of n parts of the modules, so that n processes can check all
	/// of them at the same time (an emulated CPU is slow). The parts have about the same number of bytes.
	/// </summary>
	static class Program {
		static readonly List<string> failures = new List<string>();
		static string currentFile = string.Empty;

		static int Main(string[] args) {
			var directories = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
			int part = 0, parts = 1;
			var partArg = args.FirstOrDefault(a => a.StartsWith("--part=", StringComparison.Ordinal));
			if (partArg is not null) {
				var numbers = partArg.Substring("--part=".Length).Split('/');
				if (numbers.Length != 2 || !int.TryParse(numbers[0], out part) || !int.TryParse(numbers[1], out parts) || parts < 1 || part < 0 || part >= parts) {
					Console.Error.WriteLine("Invalid " + partArg);
					return 2;
				}
			}
			if (args.Contains("--big-endian") && BitConverter.IsLittleEndian) {
				Console.Error.WriteLine("This isn't a big-endian machine");
				return 2;
			}
			if (directories.Count == 0) {
				Console.Error.WriteLine("Usage: [--big-endian] [--part=i/n] directory...");
				return 2;
			}

			// The name that is printed (the number of the directory and the path in it) and the file
			var modules = new List<KeyValuePair<string, string>>();
			for (int i = 0; i < directories.Count; i++) {
				var directory = Path.GetFullPath(directories[i]);
				var files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
					.Where(a => a.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
					.OrderBy(a => a, StringComparer.Ordinal);
				foreach (var file in files)
					modules.Add(new KeyValuePair<string, string>(i + file.Substring(directory.Length).Replace('\\', '/'), file));
			}
			if (parts > 1) {
				// The biggest files are dealt out first, one to each part
				var bySize = modules.OrderByDescending(a => new FileInfo(a.Value).Length).ThenBy(a => a.Key, StringComparer.Ordinal).ToList();
				var mine = new HashSet<string>(bySize.Where((a, index) => index % parts == part).Select(a => a.Key), StringComparer.Ordinal);
				modules.RemoveAll(a => !mine.Contains(a.Key));
			}

			int count = 0;
			foreach (var module in modules) {
				currentFile = module.Key;
				Console.WriteLine($"{module.Key} {string.Join(" ", Check(module.Value))}");
				count++;
			}
			Console.Error.WriteLine($"{count} files, {(BitConverter.IsLittleEndian ? "little" : "big")}-endian, {IntPtr.Size * 8} bits");
			if (failures.Count != 0) {
				Console.Error.WriteLine($"{failures.Count} failures:");
				foreach (var failure in failures)
					Console.Error.WriteLine(failure);
				return 1;
			}
			return count == 0 ? 2 : 0;
		}

		static IEnumerable<string> Check(string file) {
			var image = File.ReadAllBytes(file);
			var pdbFile = Path.ChangeExtension(file, ".pdb");
			var pdb = File.Exists(pdbFile) ? File.ReadAllBytes(pdbFile) : null;
			yield return "file:" + Hash(image) + (pdb is null ? "" : "+" + Hash(pdb));

			// No assembly resolver: the assemblies that are found depend on the machine
			ModuleDefMD? Load() {
				try {
					return ModuleDefMD.Load(image, new ModuleCreationOptions(new ModuleContext(NullResolver.Instance, NullResolver.Instance)) {
						TryToLoadPdbFromDisk = false,
						PdbFileOrData = pdb,
					});
				}
				catch (BadImageFormatException) {
					// Not a .NET module
					return null;
				}
			}

			using (var module = Load()) {
				if (module is null) {
					// The directories only have .NET modules
					failures.Add($"{currentFile}: not a .NET module");
					yield return "not-a-module";
					yield break;
				}
				yield return Try(() => Hash(Encoding.UTF8.GetBytes(ModuleDumper.Dump(module, new ModuleDumpOptions { MaxStack = true, Pdb = true }))));
			}

			foreach (var flags in new[] { (MetadataFlags)0, MetadataFlags.PreserveAll }) {
				using (var module = Load()!) {
					yield return Try(() => {
						var stream = new MemoryStream();
						module.Write(stream, new ModuleWriterOptions(module) { MetadataOptions = { Flags = flags }, Logger = DummyLogger.NoThrowInstance });
						return Hash(stream.ToArray());
					});
				}
			}

			using (var module = Load()!) {
				if (module.PdbState is not null && module.PdbState.PdbFileKind != PdbFileKind.WindowsPDB) {
					yield return Try(() => {
						var stream = new MemoryStream();
						var pdbStream = new MemoryStream();
						module.Write(stream, new ModuleWriterOptions(module) {
							Logger = DummyLogger.NoThrowInstance,
							WritePdb = true,
							PdbStream = pdbStream,
							PdbFileName = "written.pdb",
						});
						return Hash(stream.ToArray()) + "+" + Hash(pdbStream.ToArray());
					});
				}
			}
		}

		static string Try(Func<string> func) {
			try {
				return func();
			}
			catch (Exception ex) {
				failures.Add($"{currentFile}: {ex.GetType().FullName}: {ex.Message}");
				return ex.GetType().Name;
			}
		}

		static string Hash(byte[] data) {
			using (var sha256 = SHA256.Create())
				return BitConverter.ToString(sha256.ComputeHash(data), 0, 8).Replace("-", "");
		}
	}
}
