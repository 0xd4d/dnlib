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
using dnlib.DotNet.Pdb.Symbols;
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
		const string VisualBasicNestedScopeSource = @"
Public Class NestedScope
	Public Shared Function VbNested(a As Integer) As Integer
		Dim result As Integer = 0
		If a > 1 Then
			Dim inner As Integer = a * 2
			result = inner
		End If
		Return result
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
		static ModuleDefMD WriteAndLoad(ModuleDef module, params string[] expectedWarnings) => WriteAndLoad(module, out _, expectedWarnings);

		static ModuleDefMD WriteAndLoad(ModuleDef module, out CompiledAssembly written, params string[] expectedWarnings) {
			var logger = new WarningCollector();
			module.PdbState!.PdbFileKind = PdbFileKind.WindowsPDB;
			var pdb = new MemoryStream();
			var image = new MemoryStream();
			module.Write(image, new ModuleWriterOptions(module) { WritePdb = true, PdbStream = pdb, PdbFileName = "written.pdb", Logger = logger });
			Assert.Equal(expectedWarnings.Length, logger.Warnings.Count);
			for (int i = 0; i < expectedWarnings.Length; i++)
				Assert.Contains(expectedWarnings[i], logger.Warnings[i], StringComparison.Ordinal);
			written = new CompiledAssembly(image.ToArray(), pdb.ToArray());
			return Load(written);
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

		const string LostImports = "its debug info was removed, its module was disposed, or its namespaces don't match its PdbUsingGroupsCustomDebugInfo";

		// Fixed in this commit: it was an error, and all custom debug info of the other methods was lost if it was ignored
		[Theory]
		[InlineData("removed")]
		[InlineData("removed, not read before")]
		[InlineData("in another module")]
		[InlineData("in another module without the other methods")]
		public void CSharpImportsOfARemovedMethodAreWrittenToAnotherMethod(string what) {
			SkipUnlessWindows();
			using var module = Load(isVisualBasic: false);
			using var otherModule = Load(CompileCSharp("public class Q { public static int Fourth(int a) { int y = a; return y; } }", assemblyName: "Other"));
			var method = GetMethod(module, "First");
			ModuleDef writtenModule = module;
			switch (what) {
			case "removed":
				Assert.NotNull(method.Body!.PdbMethod);
				method.DeclaringType!.Methods.Remove(method);
				break;
			case "removed, not read before":
				method.DeclaringType!.Methods.Remove(method);
				break;
			case "in another module":
				method.DeclaringType!.Methods.Remove(method);
				otherModule.Types.Single(a => a.Name == "Q").Methods.Add(method);
				break;
			case "in another module without the other methods":
				foreach (var type in module.Types.Where(a => a.Name.String is "A" or "B").ToArray()) {
					module.Types.Remove(type);
					otherModule.Types.Add(type);
				}
				method.DeclaringType!.Methods.Remove(method);
				writtenModule = otherModule;
				break;
			default:
				throw new InvalidOperationException();
			}
			// Other custom debug info of the method is still written
			var second = GetMethod(writtenModule, "Second");
			second.CustomDebugInfos.Add(new PdbEditAndContinueLambdaMapCustomDebugInfo([1, 2, 3, 4]));
			using var written = WriteAndLoad(writtenModule);
			foreach (var name in new[] { "Second", "Third" })
				Assert.Equal(CSharpImports, GetCSharpImports(written, name));
			// Only one method has the strings
			Assert.Equal(new[] { true, false }, new[] { "Second", "Third" }.Select(a => GetStrings(GetMethod(written, a)).Count != 0));
			Assert.Single(GetMethod(written, "Second").CustomDebugInfos.OfType<PdbEditAndContinueLambdaMapCustomDebugInfo>());
		}

		// Fixed in this commit: the groups were written without the strings and the other methods referred to them, without a
		// message. Pdb2Pdb can't read such a file.
		[Theory]
		[InlineData("new body")]
		[InlineData("no body")]
		[InlineData("body in another method")]
		[InlineData("import added")]
		[InlineData("import removed")]
		public void CSharpImportsThatDoNotMatchTheGroupsAreNotWritten(string what) {
			SkipUnlessWindows();
			using var module = Load(isVisualBasic: false);
			var method = GetMethod(module, "First");
			var namespaces = GetStrings(method);
			var body = method.Body!;
			switch (what) {
			case "new body":
			case "body in another method":
				Assert.NotEmpty(method.CustomDebugInfos);
				method.Body = new CilBody();
				method.Body.Instructions.Add(OpCodes.Ldc_I4_0.ToInstruction());
				method.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
				if (what != "new body")
					method.DeclaringType!.Methods.Add(new MethodDefUser("Moved", method.MethodSig, method.ImplAttributes, method.Attributes) { Body = body });
				break;
			case "no body":
				Assert.NotEmpty(method.CustomDebugInfos);
				method.Body = null;
				break;
			case "import added":
				namespaces.Add("USystem.IO");
				break;
			case "import removed":
				namespaces.RemoveAt(0);
				break;
			default:
				throw new InvalidOperationException();
			}
			// One warning, not one for each method
			using var written = WriteAndLoad(module, LostImports);
			foreach (var name in new[] { "Second", "Third" }) {
				Assert.Equal(string.Empty, GetCSharpImports(written, name));
				Assert.Empty(GetMethod(written, name).CustomDebugInfos.OfType<PdbForwardMethodInfoCustomDebugInfo>());
				Assert.NotEmpty(GetMethod(written, name).Body!.GetSequencePoints());
			}
			if (method.Body is not null)
				Assert.Equal(string.Empty, GetCSharpImports(written, "First"));
		}

		// The user can change the imports if the groups match them
		[Fact]
		public void CSharpImportCanBeAdded() {
			SkipUnlessWindows();
			using var module = Load(isVisualBasic: false);
			var method = GetMethod(module, "First");
			GetStrings(method).Add("USystem.IO");
			method.CustomDebugInfos.OfType<PdbUsingGroupsCustomDebugInfo>().Single().UsingCounts[0]++;
			using var written = WriteAndLoad(module);
			Assert.Equal("[USystem|USystem.Text|USystem.IO]", GetCSharpImports(written, "Third"));
		}

		// Old C# compilers refer to the first method for the assembly aliases, also if there are none
		[Fact]
		public void ReferenceToAMethodWithoutAssemblyAliasesIsWritten() {
			SkipUnlessWindows();
			using var module = Load(isVisualBasic: false);
			GetMethod(module, "First").CustomDebugInfos.Add(new PdbForwardModuleInfoCustomDebugInfo(GetMethod(module, "Third")));
			using var written = WriteAndLoad(module);
			Assert.Equal("Third", GetMethod(written, "First").CustomDebugInfos.OfType<PdbForwardModuleInfoCustomDebugInfo>().Single().Method.Name);
			Assert.Equal(CSharpImports, GetCSharpImports(written, "First"));
		}

		static CompiledAssembly CompileWithAlias(string prefix, string aliasedAssembly, PdbKind kind) {
			var options = new CSharpCompilerOptions { AssemblyName = "Alias" + prefix, PdbKind = kind, Optimize = false };
			options.AliasedReferences.Add("L", CSharpCompiler.Compile("namespace Lib { public class LibType { } }", new CSharpCompilerOptions { AssemblyName = aliasedAssembly }).Image);
			return CSharpCompiler.Compile(@"
extern alias L;
using L::Lib;
public class @1 { public static int @First(int a) { int x = a; return x; } public static int @Second(int a) { int x = a; return x; } }
namespace N {
	using System;
	public class @2 { public static int @Third(int a) { int x = a; return x; } }
}
".Replace("@", prefix), options);
		}

		// The first method has the aliases of the assemblies, and the method of the namespace has other imports.
		// Fixed in this commit: it was an error if the method with the aliases was removed, and they were lost without a message
		// if it got a new body
		[Theory]
		[InlineData("nothing")]
		[InlineData("renumbered")]
		[InlineData("removed")]
		[InlineData("both methods with imports removed")]
		[InlineData("new body")]
		public void AssemblyAliasesOfAChangedMethodAreWritten(string what) {
			SkipUnlessWindows();
			using var module = Load(CompileWithAlias("P", "Lib1", PdbKind.Windows));
			const string inner = "[USystem][XL|ELib L]", outer = "[XL|ELib L]", aliases = "ZL Lib1";
			Assert.Contains(GetStrings(GetMethod(module, "PFirst")), IsAlias);
			Assert.Equal(outer + aliases, GetCSharpImports(module, "PSecond"));
			Assert.Equal(inner + aliases, GetCSharpImports(module, "PThird"));
			var first = GetMethod(module, "PFirst");
			var warnings = new List<string>();
			string secondImports = outer + aliases, thirdImports = inner + aliases;
			switch (what) {
			case "nothing":
				break;
			case "renumbered":
				var type = first.DeclaringType!;
				type.Methods.Remove(first);
				type.Methods.Add(first);
				break;
			case "removed":
				first.DeclaringType!.Methods.Remove(first);
				break;
			case "both methods with imports removed":
				first.DeclaringType!.Methods.Remove(first);
				var third = GetMethod(module, "PThird");
				// Another method that uses the imports
				var added = new MethodDefUser("PFourth", third.MethodSig, third.ImplAttributes, third.Attributes) { Body = new CilBody() };
				added.Body.Instructions.Add(OpCodes.Ldc_I4_0.ToInstruction());
				added.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
				added.CustomDebugInfos.Add(new PdbForwardMethodInfoCustomDebugInfo(third));
				third.DeclaringType!.Methods.Add(added);
				third.DeclaringType.Methods.Remove(third);
				break;
			case "new body":
				Assert.NotEmpty(first.CustomDebugInfos);
				first.Body = new CilBody();
				first.Body.Instructions.Add(OpCodes.Ldc_I4_0.ToInstruction());
				first.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
				warnings.Add(LostImports);
				warnings.Add("The assembly aliases (extern alias)");
				secondImports = string.Empty;
				thirdImports = inner;
				break;
			default:
				throw new InvalidOperationException();
			}
			using var written = WriteAndLoad(module, [.. warnings]);
			Assert.Equal(secondImports, GetCSharpImports(written, "PSecond"));
			Assert.Equal(thirdImports, GetCSharpImports(written, what == "both methods with imports removed" ? "PFourth" : "PThird"));
		}

		// Fixed in this commit: only the aliases of the first project were written. An import of another project was an error,
		// or it was an import of another assembly if both projects used the same alias.
		[Theory]
		[InlineData(PdbKind.Portable)]
		[InlineData(PdbKind.Windows)]
		public void EachMergedProjectHasItsAssemblyAliases(PdbKind kind) {
			SkipUnlessWindows();
			using var module = Load(CompileWithAlias("P", "Lib1", kind));
			using var otherModule = Load(CompileWithAlias("Q", "Lib2", kind));
			MoveTypes(otherModule, module);
			using var written = WriteAndLoad(module);
			foreach (var (prefix, assembly) in new[] { ("P", "Lib1"), ("Q", "Lib2") }) {
				Assert.Equal("[XL|ELib L]ZL " + assembly, GetCSharpImports(written, prefix + "First"));
				Assert.Equal("[XL|ELib L]ZL " + assembly, GetCSharpImports(written, prefix + "Second"));
				Assert.Equal("[USystem][XL|ELib L]ZL " + assembly, GetCSharpImports(written, prefix + "Third"));
			}
		}

		// Fixed in this commit: it was an error for all other methods if the first method had an import scope that the user created
		[Fact]
		public void MethodWithoutTheImportScopeOfTheProjectDoesNotHideTheAssemblyAliases() {
			SkipUnlessWindows();
			using var module = Load(CompileWithAlias("P", "Lib1", PdbKind.Portable));
			var scope = new PdbImportScope();
			scope.Imports.Add(new PdbImportNamespace("New"));
			GetMethod(module, "PFirst").Body!.PdbMethod!.Scope!.ImportScope = scope;
			using var written = WriteAndLoad(module);
			Assert.Equal("[UNew]", GetCSharpImports(written, "PFirst"));
			Assert.Equal("[XL|ELib L]ZL Lib1", GetCSharpImports(written, "PSecond"));
			Assert.Equal("[USystem][XL|ELib L]ZL Lib1", GetCSharpImports(written, "PThird"));
		}

		const string OtherVisualBasicSource = @"
Imports System.Collections
Public Class Q
	Public Shared Function Fourth(a As Integer) As Integer
		Dim x As Integer = a
		Return x
	End Function
	Public Shared Function Fifth(a As Integer) As Integer
		Dim y As Integer = a
		Return y
	End Function
End Class
";

		static void MoveTypes(ModuleDef from, ModuleDef to) {
			foreach (var type in from.Types.Where(a => !a.IsGlobalModuleType).ToArray()) {
				from.Types.Remove(type);
				to.Types.Add(type);
			}
		}

		// A VB method has the token of the method with the imports.
		// Fixed in this commit: it was the token of a method in the new module, so the method got the imports of another file
		[Theory]
		[InlineData("existing module")]
		[InlineData("new module")]
		[InlineData("without the method with the imports")]
		public void VisualBasicImportsOfAMethodInAnotherModuleAreFound(string what) {
			SkipUnlessWindows();
			using var module = Load(isVisualBasic: true);
			using var otherModule = Load(CompileVisualBasic(OtherVisualBasicSource, assemblyName: "Other"));
			ModuleDef target = otherModule;
			if (what == "new module") {
				target = new ModuleDefUser("New.dll", null, module.CorLibTypes.AssemblyRef);
				new AssemblyDefUser("New").Modules.Add(target);
				target.CreatePdbState(PdbFileKind.WindowsPDB);
				MoveTypes(otherModule, target);
			}
			var names = new List<string> { "First", "Second", "Third" };
			if (what == "without the method with the imports") {
				var method = names.Select(a => GetMethod(module, a)).Single(a => GetStrings(a).Count > 1);
				method.DeclaringType!.Methods.Remove(method);
				names.Remove(method.Name);
			}
			MoveTypes(module, target);
			using var written = WriteAndLoad(target);
			foreach (var name in names)
				Assert.Equal(VisualBasicImports, GetVisualBasicImports(written, name));
			foreach (var name in new[] { "Fourth", "Fifth" })
				Assert.Equal("@F:System.Collections|", GetVisualBasicImports(written, name));
		}

		const string StateMachineSource = @"
Public Class S
	Public Shared Iterator Function Numbers(n As Integer) As System.Collections.Generic.IEnumerable(Of Integer)
		Dim hoisted As Integer = n
		Yield hoisted
		Yield hoisted
	End Function
	Public Shared Function Nested(a As Integer) As Integer
		Dim x As Integer = a
		If a > 1 Then
			Dim inner As Integer = x
			x += inner
		End If
		Return x
	End Function
End Class
";

		const string CSharpStateMachineSource = @"
using System.Collections.Generic;
public class T {
	public static IEnumerable<int> CsNumbers(int n) { int hoisted = n; yield return hoisted; yield return hoisted; }
	public static int CsNested(int a) { int x = a; { int inner = x; x += inner; } return x; }
}
";

		// All scopes and their locals. A VB file's hoisted locals aren't locals of the body.
		static string GetScopes(ModuleDefMD module, CompiledAssembly assembly, string typeName) {
			using var reader = dnlib.DotNet.Pdb.SymbolReaderFactory.Create(PdbReaderOptions.None, module.Metadata, assembly.Pdb!)!;
			reader.Initialize(module);
			var text = new System.Text.StringBuilder();
			void Add(dnlib.DotNet.Pdb.Symbols.SymbolScope scope) {
				text.Append(FormattableString.Invariant($"({scope.StartOffset}-{scope.EndOffset}"));
				foreach (var local in scope.Locals)
					text.Append(' ').Append(local.Name);
				foreach (var child in scope.Children)
					Add(child);
				text.Append(')');
			}
			var type = module.Find(typeName, isReflectionName: true)!;
			foreach (var method in type.Methods.Concat(type.NestedTypes.SelectMany(a => a.Methods))) {
				if (reader.GetMethod(method, 1)?.RootScope is not { } root)
					continue;
				text.Append(method.Name).Append(' ');
				Add(root);
				foreach (var info in method.CustomDebugInfos.OfType<PdbStateMachineHoistedLocalScopesCustomDebugInfo>())
					text.Append(" hoisted ").Append(string.Join(",", info.Scopes.Select(a => a.Start?.Offset + "-" + a.End?.Offset)));
				text.AppendLine();
			}
			return text.ToString();
		}

		// C# and VB types are merged into one module.
		// Fixed in this commit: the module's language was used for all methods. The VB imports were written as C# imports and the
		// other way around, or they were an error. The locals of a VB state machine weren't converted.
		[Theory]
		[InlineData(PdbKind.Portable, "C#")]
		[InlineData(PdbKind.Portable, "VB")]
		[InlineData(PdbKind.Portable, "new")]
		[InlineData(PdbKind.Windows, "C#")]
		[InlineData(PdbKind.Windows, "VB")]
		[InlineData(PdbKind.Windows, "new")]
		public void EachMethodHasTheImportsOfItsLanguage(PdbKind kind, string what) {
			SkipUnlessWindows();
			static CompiledAssembly Compile(PdbKind kind) => CompileVisualBasic(VisualBasicSource + StateMachineSource, kind, rootNamespace: "Root");
			using var vbModule = Load(Compile(kind));
			using var csModule = Load(CompileCSharp(CSharpStateMachineSource, kind));
			ModuleDef target;
			if (what == "new") {
				target = new ModuleDefUser("New.dll", null, csModule.CorLibTypes.AssemblyRef);
				new AssemblyDefUser("New").Modules.Add(target);
				target.CreatePdbState(PdbFileKind.WindowsPDB);
				MoveTypes(csModule, target);
				MoveTypes(vbModule, target);
			}
			else {
				target = what == "C#" ? csModule : vbModule;
				MoveTypes(what == "C#" ? vbModule : csModule, target);
			}
			using var written = WriteAndLoad(target, out var assembly);
			Assert.Equal("@F:System|@F:System.Text|*Root|Root", GetVisualBasicImports(written, "Third"));
			Assert.Equal("[USystem.Collections.Generic]", GetCSharpImports(written, "CsNested"));
			Assert.Contains(GetScopes(written, assembly, "T").Split('\n'), a => a.StartsWith("MoveNext ", StringComparison.Ordinal) && a.Contains(" hoisted "));
			// The hoisted locals of a VB Windows PDB aren't read
			if (kind == PdbKind.Portable) {
				var expected = Compile(PdbKind.Windows);
				using var expectedModule = Load(expected);
				var expectedScopes = GetScopes(expectedModule, expected, "Root.S");
				Assert.Contains("$VB$ResumableLocal_hoisted$", expectedScopes, StringComparison.Ordinal);
				Assert.Equal(expectedScopes, GetScopes(written, assembly, "Root.S"));
			}
		}

		// The offsets of the scopes of a method as they are in the PDB file
		static string GetScopeOffsets(CompiledAssembly assembly, string name) {
			using var module = Load(assembly);
			using var reader = SymbolReaderFactory.Create(PdbReaderOptions.None, module.Metadata, assembly.Pdb!)!;
			reader.Initialize(module);
			static IEnumerable<SymbolScope> GetAll(SymbolScope scope) => scope.Children.SelectMany(GetAll).Prepend(scope);
			return string.Join(" ", GetAll(reader.GetMethod(GetMethod(module, name), 1)!.RootScope!).Select(a => FormattableString.Invariant($"{a.StartOffset}-{a.EndOffset}")));
		}

		// The end of a scope is inclusive if it's a VB method, and exclusive if it's a C# method.
		// A document of a moved method isn't in PdbState.Documents, but it must be checked too.
		// Changed in this commit: the ends of all methods were inclusive if the file had a VB document
		[Theory]
		[InlineData(PdbReaderOptions.None)]
		[InlineData(PdbReaderOptions.MicrosoftComReader)]
		public void ScopeEndsAreInclusiveIfItIsAVisualBasicMethod(PdbReaderOptions readerOptions) {
			SkipUnlessWindows();
			var csharp = CompileCSharp(CSharpStateMachineSource);
			var visualBasic = CompileVisualBasic(VisualBasicNestedScopeSource);
			using var module = Load(csharp);
			using var vbModule = Load(visualBasic);
			using var originalVb = Load(visualBasic);
			using var original = Load(csharp);
			MoveTypes(vbModule, module);
			WriteAndLoad(module, out var assembly).Dispose();
			using var written = ModuleDefMD.Load(assembly.Image, new ModuleCreationOptions { PdbFileOrData = assembly.Pdb, PdbOptions = readerOptions, TryToLoadPdbFromDisk = false });
			static string GetEnds(ModuleDef module, string name) {
				var root = GetMethod(module, name).Body!.PdbMethod!.Scope!;
				var inner = root.Scopes[0].Scopes[0];
				return FormattableString.Invariant($"{root.Scopes[0].End?.Offset} {inner.Start?.Offset}-{inner.End?.Offset}");
			}
			Assert.Equal(GetEnds(original, "CsNested"), GetEnds(written, "CsNested"));
			Assert.Equal(GetEnds(originalVb, "VbNested"), GetEnds(written, "VbNested"));
			Assert.Equal(GetScopeOffsets(csharp, "CsNested"), GetScopeOffsets(assembly, "CsNested"));
			Assert.Equal(GetScopeOffsets(visualBasic, "VbNested"), GetScopeOffsets(assembly, "VbNested"));
		}

		// Fixed in this commit: they were written as C# imports
		[Fact]
		public void ImportScopeOfAVisualBasicMethodInAWindowsPdbIsConverted() {
			SkipUnlessWindows();
			using var module = Load(isVisualBasic: true);
			foreach (var name in new[] { "First", "Second" }) {
				var scope = GetMethod(module, name).Body!.PdbMethod!.Scope!;
				scope.Scopes[0].Namespaces.Clear();
				scope.ImportScope = new PdbImportScope { Parent = new PdbImportScope() };
				scope.ImportScope.Imports.Add(new PdbImportNamespace("New"));
			}
			// Third has the imports of First or Second
			GetMethod(module, "Third").Body!.PdbMethod = null;
			using var written = WriteAndLoad(module);
			foreach (var name in new[] { "First", "Second" })
				Assert.Equal("@F:New|", GetVisualBasicImports(written, name));
			Assert.Empty(GetMethod(written, "First").CustomDebugInfos.OfType<PdbUsingGroupsCustomDebugInfo>());
		}

		static ModuleDefUser CreateModule(ModuleDef other) {
			var module = new ModuleDefUser("New.dll", null, other.CorLibTypes.AssemblyRef);
			new AssemblyDefUser("New").Modules.Add(module);
			module.CreatePdbState(PdbFileKind.WindowsPDB);
			return module;
		}

		static void ReadEverything(ModuleDef module) {
			module.LoadEverything();
			// It doesn't read the debug info
			foreach (var method in module.GetTypes().SelectMany(a => a.Methods))
				_ = method.CustomDebugInfos;
		}

		// The methods that were read are still in the new module if their module is disposed.
		// Fixed in this commit: the imports were lost
		[Theory]
		[InlineData(PdbKind.Portable)]
		[InlineData(PdbKind.Windows)]
		public void CSharpImportsOfADisposedModuleAreWritten(PdbKind kind) {
			SkipUnlessWindows();
			var source = Load(CompileCSharp(CSharpSource, kind));
			ReadEverything(source);
			var module = CreateModule(source);
			MoveTypes(source, module);
			source.Dispose();
			using var written = WriteAndLoad(module);
			foreach (var name in new[] { "First", "Second", "Third" })
				Assert.Equal(CSharpImports, GetCSharpImports(written, name));
		}

		// Nothing can be read if the method with the imports or aliases wasn't moved
		[Fact]
		public void LostCSharpImportsOfADisposedModuleAreAWarning() {
			SkipUnlessWindows();
			var source = Load(CompileWithAlias("P", "Lib1", PdbKind.Windows));
			ReadEverything(source);
			var module = CreateModule(source);
			var type = GetMethod(source, "PThird").DeclaringType!;
			source.Types.Remove(type);
			module.Types.Add(type);
			// It has its own imports, but not the aliases
			source.Dispose();
			using var written = WriteAndLoad(module, "The assembly aliases (extern alias)");
			Assert.Equal("[USystem][XL|ELib L]", GetCSharpImports(written, "PThird"));
		}

		// The user can change the parent of an import scope. The aliases of the first project were always used.
		[Theory]
		[InlineData("L2")]
		[InlineData("L")]
		public void ImportThatUsesAnAliasOfAnotherProjectIsWritten(string otherAlias) {
			SkipUnlessWindows();
			using var module = Load(CompileWithAlias("P", "Lib1", PdbKind.Portable));
			using var otherModule = Load(CompileWithAlias("Q", "Lib2", PdbKind.Portable));
			static PdbImportScope GetImportScope(ModuleDef module, string name) => GetMethod(module, name).Body!.PdbMethod!.Scope!.ImportScope!;
			var otherProject = GetImportScope(otherModule, "QFirst").Parent!;
			for (int i = 0; i < otherProject.Imports.Count; i++) {
				if (otherProject.Imports[i] is PdbAliasAssemblyReference alias)
					otherProject.Imports[i] = new PdbAliasAssemblyReference(otherAlias, alias.TargetAssembly);
			}
			var third = GetImportScope(module, "PThird");
			third.Parent = new PdbImportScope { Parent = otherProject };
			third.Imports.Add(new PdbImportAssemblyNamespace(GetImportScope(module, "PFirst").Imports.OfType<PdbImportAssemblyNamespace>().Single().TargetAssembly, "Lib"));
			// The other project has another assembly with this alias
			if (otherAlias == "L") {
				using var written = WriteAndLoad(module, "An import isn't written, the alias L of assembly");
				Assert.Equal("[USystem][]ZL Lib2", GetCSharpImports(written, "PThird"));
			}
			else {
				using var written = WriteAndLoad(module);
				Assert.Equal("[USystem|ELib L][]ZL2 Lib2|ZL Lib1", GetCSharpImports(written, "PThird"));
			}
		}

		// Fixed in this commit: the token of the disposed module was written
		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void VisualBasicImportsOfADisposedModuleAreFoundOrAWarning(bool moveMethodWithImports) {
			SkipUnlessWindows();
			var source = Load(isVisualBasic: true);
			ReadEverything(source);
			var module = CreateModule(source);
			var names = new[] { "First", "Second", "Third" };
			var withImports = names.Select(a => GetMethod(source, a)).Single(a => GetStrings(a).Count > 1);
			if (!moveMethodWithImports) {
				withImports.DeclaringType!.Methods.Remove(withImports);
				names = [.. names.Where(a => a != withImports.Name)];
			}
			MoveTypes(source, module);
			source.Dispose();
			const string lost = "they're the imports of a method in another module that can't be found";
			using var written = WriteAndLoad(module, moveMethodWithImports ? [] : [.. names.Select(a => lost)]);
			foreach (var name in names)
				Assert.Equal(moveMethodWithImports ? VisualBasicImports : string.Empty, GetVisualBasicImports(written, name));
		}

		static void RemoveSequencePoints(ModuleDef module) {
			foreach (var method in module.GetTypes().SelectMany(a => a.Methods)) {
				if (method.Body is not { } body)
					continue;
				Assert.NotNull(body.PdbMethod);
				foreach (var instr in body.Instructions)
					body.SetSequencePoint(instr, null);
			}
		}

		// The language of a method without sequence points is the language of the module that it was read from.
		// Fixed in this commit: the C# imports were an error if it was moved to a VB module, and the VB imports were written as C# imports
		[Theory]
		[InlineData(PdbKind.Portable, true)]
		[InlineData(PdbKind.Portable, false)]
		[InlineData(PdbKind.Windows, true)]
		[InlineData(PdbKind.Windows, false)]
		public void ImportsOfAMovedMethodWithoutSequencePointsAreWritten(PdbKind targetKind, bool moveCSharp) {
			SkipUnlessWindows();
			using var csModule = Load(CompileWithAlias("P", "Lib1", moveCSharp ? PdbKind.Portable : targetKind));
			using var vbModule = Load(CompileVisualBasic(VisualBasicSource, moveCSharp ? targetKind : PdbKind.Portable, rootNamespace: "Root"));
			var target = moveCSharp ? vbModule : csModule;
			var source = moveCSharp ? csModule : vbModule;
			RemoveSequencePoints(source);
			MoveTypes(source, target);
			using var written = WriteAndLoad(target);
			Assert.Equal("[XL|ELib L]ZL Lib1", GetCSharpImports(written, "PFirst"));
			Assert.Equal("[USystem][XL|ELib L]ZL Lib1", GetCSharpImports(written, "PThird"));
			Assert.Equal("@F:System|@F:System.Text|*Root|Root", GetVisualBasicImports(written, "Third"));
		}

		[Fact]
		public void DefaultNamespaceOfADisposedModuleIsAWarning() {
			SkipUnlessWindows();
			var source = Load(CompileVisualBasic(VisualBasicSource, PdbKind.Portable, rootNamespace: "Root"));
			ReadEverything(source);
			var module = CreateModule(source);
			MoveTypes(source, module);
			source.Dispose();
			using var written = WriteAndLoad(module, "The default namespace of a VB project isn't written");
			Assert.Equal("@F:System|@F:System.Text|Root", GetVisualBasicImports(written, "Third"));
		}

		// A Windows PDB of a VB file has no default namespace: C# imports were always written without an error
		[Fact]
		public void CSharpImportOfAVisualBasicMethodInAWindowsPdbIsAWarning() {
			SkipUnlessWindows();
			using var module = Load(isVisualBasic: true);
			var type = GetMethod(module, "Third").DeclaringType!;
			module.Types.Remove(GetMethod(module, "First").DeclaringType!);
			var root = type.FindMethod("Third")!.Body!.PdbMethod!.Scope!;
			root.Scopes[0].Namespaces.Clear();
			root.ImportScope = new PdbImportScope { Parent = new PdbImportScope() };
			root.ImportScope.Imports.Add(new PdbImportAssemblyReferenceAlias("L"));
			root.ImportScope.Imports.Add(new PdbImportNamespace("New"));
			using var written = WriteAndLoad(module, "VB import isn't supported by Windows PDB files");
			Assert.Equal("@F:New|", GetVisualBasicImports(written, "Third"));
		}

		// A new or C# module never failed if it had VB methods with long names
		[Theory]
		[InlineData("local", "Local name is too long")]
		[InlineData("namespace", "Namespace (using) is too long")]
		public void LongNameInAVisualBasicMethodInANewModuleIsAWarning(string what, string expectedWarning) {
			SkipUnlessWindows();
			using var source = Load(CompileVisualBasic(StateMachineSource, PdbKind.Portable));
			var type = source.Find("S", isReflectionName: true)!;
			if (what == "local") {
				var field = type.NestedTypes.SelectMany(a => a.Fields).Single(a => a.Name.String.StartsWith("$VB$ResumableLocal_hoisted$", StringComparison.Ordinal));
				field.Name = field.Name.Replace("hoisted", new string('a', 2100));
			}
			else
				type.Namespace = new string('a', 2100);
			var module = CreateModule(source);
			MoveTypes(source, module);
			using var written = WriteAndLoad(module, expectedWarning);
			Assert.NotEmpty(GetMethod(written, "Nested").Body!.GetSequencePoints());
		}

		// The hoisted local scopes of a VB module were never written, so an invalid scope of a C# method isn't an error
		[Fact]
		public void InvalidHoistedLocalScopeOfACSharpMethodInAVisualBasicModuleIsAWarning() {
			SkipUnlessWindows();
			using var module = Load(CompileVisualBasic(VisualBasicSource, PdbKind.Portable));
			using var source = Load(CompileCSharp(CSharpStateMachineSource, PdbKind.Portable));
			var moveNext = source.GetTypes().SelectMany(a => a.Methods).Single(a => a.Name == "MoveNext");
			moveNext.CustomDebugInfos.OfType<PdbStateMachineHoistedLocalScopesCustomDebugInfo>().Single().Scopes[0] = new StateMachineHoistedLocalScope(OpCodes.Nop.ToInstruction(), null);
			MoveTypes(source, module);
			using var written = WriteAndLoad(module, "The hoisted local scopes aren't written");
			Assert.Equal("[USystem.Collections.Generic]", GetCSharpImports(written, "CsNested"));
		}
	}
}
