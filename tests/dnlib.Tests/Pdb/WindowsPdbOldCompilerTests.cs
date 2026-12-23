// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.Symbols;
using dnlib.TestUtils;
using Xunit;
using static dnlib.Tests.Pdb.CraftedWindowsPdb;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// Things that compilers older than Roslyn write to Windows PDBs (found with the PDBs of old NuGet packages). Only the managed
	/// reader is used, so the tests don't need Windows.
	/// </summary>
	public class WindowsPdbOldCompilerTests {
		const string Source = @"
public class C {
	public static object M(object a) {
		object b = a;
		System.Console.WriteLine(b);
		return b;
	}
	public class N { }
}
";
		static readonly byte[] image = CSharpCompiler.Compile(Source, new CSharpCompilerOptions { Optimize = false }).Image;

		static MethodDef GetMethod(ModuleDef module) => module.Find("C", isReflectionName: true)!.FindMethod("M")!;

		static uint GetCodeSize(CilBody body) => body.Instructions.Last().Offset + (uint)body.Instructions.Last().GetSize();

		// A PDB with method M. records: gets the offset of the first record in the module stream
		static byte[] CreatePdb(ModuleDef module, Func<int, byte[]> records, bool isCSharp) {
			var method = GetMethod(module);
			var strings = new Strings();
			uint codeSize = GetCodeSize(method.Body!);
			// The function's record is 2 + 41 bytes and is at offset 4
			var function = Function(method.MDToken.Raw, 0, codeSize, 4, records(4 + 2 + 41));
			var lines = Concat(FileInfo(new[] { strings.Add("a.cs") }), Lines(0, codeSize, new[] { (0U, 0U, 1U) }));
			if (!isCSharp)
				return Create(Encoding.ASCII.GetBytes("/names\0"), new[] { new NamedStream(0, StringTableStream) }, strings.ToTable(), function, lines);
			// Language, vendor, type and checksum algorithm, no checksum and no source code
			var document = Concat(PdbDocumentConstants.LanguageCSharp.ToByteArray(), PdbDocumentConstants.LanguageVendorMicrosoft.ToByteArray(), new byte[16 + 16 + 4 + 4]);
			return Create(Encoding.ASCII.GetBytes("/names\0/src/files/a.cs\0"), new[] { new NamedStream(0, StringTableStream), new NamedStream(7, 6) }, strings.ToTable(), function, lines, document);
		}

		static void ReadPdb(Func<ModuleDef, Func<int, byte[]>> records, Action<MethodDef> check, Action<ModuleDef>? change = null, bool isCSharp = false) {
			using (var module = ModuleDefMD.Load(image, new ModuleCreationOptions { TryToLoadPdbFromDisk = false })) {
				change?.Invoke(module);
				byte[] pdb;
				using (var other = ModuleDefMD.Load(image, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
					pdb = CreatePdb(other, records(other), isCSharp);
				module.LoadPdb(Read(pdb));
				var method = GetMethod(module);
				_ = method.Body;
				check(method);
			}
		}

		// The custom debug info of a method: version 4, the number of records, and a record of version 4
		static byte[] CustomDebugInfo(byte kind, byte[] payload) =>
			Attribute("MD2", Concat(new byte[] { 4, 1, 0, 0 }, new byte[] { 4, kind, 0, 0 }, LittleEndian.GetBytes(8 + payload.Length), payload));
	}
}
