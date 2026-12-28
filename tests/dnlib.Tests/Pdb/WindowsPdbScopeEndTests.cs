// dnlib: See LICENSE.txt for more info

using System;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.Tests.Writer;
using Xunit;
using static dnlib.Tests.Pdb.CraftedWindowsPdb;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The end of a scope is the last offset in the scope if the VB compiler wrote it, else the first offset after it. A file can
	/// have methods from several compilers: link.exe can link a VB netmodule into a C++/CLI file.
	/// Fixed in this commit: if there was a VB document, the scopes of all methods were read like VB scopes.
	/// </summary>
	public class WindowsPdbScopeEndTests {
		const byte VisualBasic = 11, CSharp = 10, CPlusPlus = 1;

		// Creates a PDB module with a method that has a scope with offsets 2 and 3 (size 2, without the +1 or -1) and a sequence point
		static (byte[]? symbols, byte[] lines) CreateModule(uint rid, byte language, uint fileNameId, bool hasLines) {
			var symbols = Compiler(0x113C, language);
			int offset = 4 + symbols.Length;
			uint address = rid * 100;
			symbols = Concat(symbols, Function(0x06000000 + rid, address, 6, offset, Block(offset + 43 + BlockSize, address + 2, 2)));
			var files = FileInfo([fileNameId]);
			return (symbols, hasLines ? Concat(files, Lines(address, 6, [(0U, 0U, (uint)OneMethodLine)])) : files);
		}

		static string ReadScopes(string frameworkVersion, params (byte language, bool hasLines)[] methods) {
			var created = new CreatedModule();
			created.Module.RuntimeVersion = frameworkVersion;
			if (frameworkVersion == "v1.1.4322")
				created.Module.TablesHeaderVersion = 0x0100;
			for (int i = 0; i < methods.Length; i++)
				created.AddMethod("M" + i, [.. Enumerable.Range(0, 5).Select(a => OpCodes.Nop.ToInstruction()), OpCodes.Ret.ToInstruction()]);
			using var module = ModuleDefMD.Load(created.Write());
			Assert.Equal(frameworkVersion == "v1.1.4322", module.IsClr1x);
			var strings = new Strings();
			module.LoadPdb(Read(CreateWithModuleStreams(strings, [.. methods.Select((a, i) => CreateModule((uint)i + 1, a.language, strings.Add("file" + a.language), a.hasLines))])));
			return string.Join(" ", CreatedModule.GetType(module).Methods.Select(a => {
				var scope = a.Body!.PdbMethod!.Scope!.Scopes[0];
				return FormattableString.Invariant($"{scope.Start!.Offset}-{scope.End!.Offset}");
			}));
		}

		[Fact]
		public void EndDependsOnTheLanguageOfTheMethod() =>
			Assert.Equal("2-4 2-5 2-4", ReadScopes("v4.0.30319", (CPlusPlus, true), (VisualBasic, true), (CSharp, true)));

		// It isn't known which compiler created it
		[Fact]
		public void EndDependsOnTheLanguagesOfTheModuleIfTheMethodHasNoSequencePoints() {
			Assert.Equal("2-5 2-5", ReadScopes("v4.0.30319", (CPlusPlus, false), (VisualBasic, true)));
			Assert.Equal("2-4 2-4", ReadScopes("v4.0.30319", (CPlusPlus, false), (CSharp, true)));
		}

		// The end is also inclusive if it's a C# 1.x method
		[Fact]
		public void CSharp1MethodInAFileWithOtherMethods() {
			Assert.Equal("2-5 2-4", ReadScopes("v1.1.4322", (CSharp, true), (CPlusPlus, true)));
			Assert.Equal("2-5 2-5 2-4", ReadScopes("v1.1.4322", (CSharp, true), (VisualBasic, true), (CPlusPlus, true)));
		}
	}
}
