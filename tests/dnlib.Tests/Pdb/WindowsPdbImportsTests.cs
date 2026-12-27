// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// The imports (usings) in a Windows PDB after the module was changed. The compilers only write the imports of a file to
	/// one method and the other methods refer to it, so they can all be lost if that method is changed.
	/// </summary>
	public class WindowsPdbImportsTests {
		static void SkipUnlessWindows() =>
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "A Windows PDB can only be created on Windows");

		const string CSharpSource = @"
using System;
using System.Text;
public class A {
	public static int First(int a) { int x = a; return x; }
	public static int Second(int a) { int y = a; return y; }
}
public class B { public static int Third(int a) { int z = a; return z; } }
";
		const string CSharpImports = "[USystem|USystem.Text]";

		const string VisualBasicSource = @"
Imports System
Imports System.Text
Public Class A
	Public Shared Function First(a As Integer) As Integer
		Dim x As Integer = a
		Return x
	End Function
	Public Shared Function Second(a As Integer) As Integer
		Dim y As Integer = a
		Return y
	End Function
End Class
Public Class B
	Public Shared Function Third(a As Integer) As Integer
		Dim z As Integer = a
		Return z
	End Function
End Class
";
		const string VisualBasicImports = "@F:System|@F:System.Text|";

		static CompiledAssembly CompileCSharp(string source, PdbKind kind = PdbKind.Windows, string assemblyName = "Imports") =>
			CSharpCompiler.Compile(source, new CSharpCompilerOptions { AssemblyName = assemblyName, PdbKind = kind, Optimize = false });

		static CompiledAssembly CompileVisualBasic(string source, PdbKind kind = PdbKind.Windows, string assemblyName = "VbImports", string rootNamespace = "") =>
			VisualBasicCompiler.Compile(source, new VisualBasicCompilerOptions { AssemblyName = assemblyName, PdbKind = kind, Optimize = false, RootNamespace = rootNamespace });

		static ModuleDefMD Load(CompiledAssembly assembly) => RoundTrip.LoadWithPdb(assembly.Image, assembly.Pdb!);

		static ModuleDefMD Load(bool isVisualBasic) => Load(isVisualBasic ? CompileVisualBasic(VisualBasicSource) : CompileCSharp(CSharpSource));

		static MethodDef GetMethod(ModuleDef module, string name) => module.GetTypes().SelectMany(a => a.Methods).Single(a => a.Name == name);

		sealed class WarningCollector : ILogger {
			public readonly List<string> Warnings = [];
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				var message = string.Format(CultureInfo.InvariantCulture, format, args);
				if (loggerEvent == LoggerEvent.Warning)
					Warnings.Add(message);
				else
					Assert.Fail(message);
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent is not (LoggerEvent.Error or LoggerEvent.Warning);
		}

		// Writes a Windows PDB and reads it. An error fails the test.
		static ModuleDefMD WriteAndLoad(ModuleDef module, params string[] expectedWarnings) {
			var logger = new WarningCollector();
			module.PdbState!.PdbFileKind = PdbFileKind.WindowsPDB;
			var pdb = new MemoryStream();
			var image = new MemoryStream();
			module.Write(image, new ModuleWriterOptions(module) { WritePdb = true, PdbStream = pdb, PdbFileName = "written.pdb", Logger = logger });
			Assert.Equal(expectedWarnings.Length, logger.Warnings.Count);
			for (int i = 0; i < expectedWarnings.Length; i++)
				Assert.Contains(expectedWarnings[i], logger.Warnings[i], StringComparison.Ordinal);
			return RoundTrip.LoadWithPdb(image.ToArray(), pdb.ToArray());
		}

		// Debuggers and Pdb2Pdb only read the strings of the first scope in the method's root scope
		static IList<string> GetStrings(MethodDef? method) {
			var root = method?.Body?.PdbMethod?.Scope;
			Assert.NotNull(root);
			return root.Scopes[0].Namespaces;
		}

		static bool IsAlias(string s) => s.StartsWith("Z", StringComparison.Ordinal);

		// Gets the imports of a C# method like Roslyn's debugger code does (CustomDebugInfoReader.GetCSharpGroupedImportStrings()),
		// it fails if that method throws. Each scope is in brackets and the assembly aliases are at the end.
		static string GetCSharpImports(ModuleDef module, string name) {
			var method = GetMethod(module, name);
			if (method.CustomDebugInfos.OfType<PdbForwardMethodInfoCustomDebugInfo>().SingleOrDefault() is { } forward) {
				Assert.Empty(method.CustomDebugInfos.OfType<PdbUsingGroupsCustomDebugInfo>());
				method = Assert.IsType<MethodDef>(forward.Method, exactMatch: false);
				Assert.Empty(method.CustomDebugInfos.OfType<PdbForwardMethodInfoCustomDebugInfo>());
			}
			if (method.CustomDebugInfos.OfType<PdbUsingGroupsCustomDebugInfo>().SingleOrDefault() is not { } groups)
				return string.Empty;
			var strings = GetStrings(method);
			var result = string.Empty;
			int index = 0;
			foreach (var count in groups.UsingCounts) {
				var group = strings.Skip(index).Take(count).ToArray();
				Assert.Equal(count, group.Length);
				Assert.DoesNotContain(group, IsAlias);
				result += "[" + string.Join("|", group) + "]";
				index += count;
			}
			var aliases = strings.Skip(index).ToArray();
			Assert.All(aliases, a => Assert.True(IsAlias(a)));
			if (method.CustomDebugInfos.OfType<PdbForwardModuleInfoCustomDebugInfo>().SingleOrDefault() is { } moduleForward)
				aliases = [.. GetStrings(Assert.IsType<MethodDef>(moduleForward.Method, exactMatch: false)).Where(IsAlias)];
			return result + string.Join("|", aliases.Select(a => a.Substring(0, a.IndexOf(',') is >= 0 and int i ? i : a.Length)));
		}

		static string GetVisualBasicImports(ModuleDef module, string name) {
			var strings = GetStrings(GetMethod(module, name));
			if (strings.Count == 1 && strings[0].Length > 1 && strings[0][0] == '@' && strings[0][1] is >= '0' and <= '9')
				strings = GetStrings((MethodDef)((ModuleDefMD)module).ResolveToken(uint.Parse(strings[0].Substring(1), CultureInfo.InvariantCulture))!);
			return string.Join("|", strings);
		}

		static string GetImports(ModuleDef module, string name, bool isVisualBasic) =>
			isVisualBasic ? GetVisualBasicImports(module, name) : GetCSharpImports(module, name);

		// Fixed in this commit: the imports were written to a nested scope, where no debugger finds them. All methods of the
		// file lost their imports.
		[Theory]
		[InlineData(false, "nothing")]
		[InlineData(false, "nop")]
		[InlineData(false, "local")]
		[InlineData(false, "scope")]
		[InlineData(false, "scope before the others")]
		[InlineData(true, "nothing")]
		[InlineData(true, "nop")]
		[InlineData(true, "local")]
		[InlineData(true, "scope")]
		[InlineData(true, "scope before the others")]
		public void ImportsAreFoundIfTheMethodWithTheImportsIsChanged(bool isVisualBasic, string what) {
			SkipUnlessWindows();
			using var module = Load(isVisualBasic);
			var body = GetMethod(module, "First").Body!;
			var root = body.PdbMethod!.Scope!;
			var instructions = body.Instructions;
			switch (what) {
			case "nothing":
				break;
			case "nop":
				instructions.Insert(0, OpCodes.Nop.ToInstruction());
				break;
			case "local":
				root.Variables.Add(new PdbLocal(body.Variables.Add(new Local(module.CorLibTypes.Int32)), "added", PdbLocalAttributes.None));
				break;
			case "scope":
			case "scope before the others":
				var scope = new PdbScope { Start = instructions[0], End = instructions[1] };
				scope.Constants.Add(new PdbConstant("added", module.CorLibTypes.Int32, 1));
				root.Scopes.Insert(what == "scope" ? root.Scopes.Count : 0, scope);
				break;
			default:
				throw new InvalidOperationException();
			}
			using var written = WriteAndLoad(module);
			foreach (var name in new[] { "First", "Second", "Third" })
				Assert.Equal(isVisualBasic ? VisualBasicImports : CSharpImports, GetImports(written, name, isVisualBasic));
			// They're not written twice
			var scopes = new Stack<PdbScope>(GetMethod(written, "First").Body!.PdbMethod!.Scope!.Scopes[0].Scopes);
			while (scopes.Count != 0) {
				var scope = scopes.Pop();
				Assert.Empty(scope.Namespaces);
				foreach (var child in scope.Scopes)
					scopes.Push(child);
			}
		}

		// The user can add imports to the root scope
		[Fact]
		public void VisualBasicImportOfTheRootScopeIsAddedToTheOthers() {
			SkipUnlessWindows();
			using var module = Load(isVisualBasic: true);
			GetMethod(module, "First").Body!.PdbMethod!.Scope!.Namespaces.Add("@F:System.IO");
			using var written = WriteAndLoad(module);
			Assert.Equal(VisualBasicImports + "|@F:System.IO", GetVisualBasicImports(written, "Third"));
		}
	}
}
