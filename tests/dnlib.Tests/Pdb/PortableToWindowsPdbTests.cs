// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.Symbols;
using dnlib.DotNet.Pdb.WindowsPdb;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// A module with a portable PDB that's written with a Windows PDB (<see cref="PdbState.PdbFileKind"/>): some debug info is
	/// stored in another way. The compiler can create both kinds of PDBs, so the expected result is its own Windows PDB.
	/// Fixed in this commit: imports, dynamic and tuple names of locals and the VB locals of iterators were lost without an error.
	/// </summary>
	public class PortableToWindowsPdbTests {
		static void SkipUnlessWindows() =>
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "A Windows PDB can only be created on Windows");

		const string CSharpSource = @"
extern alias First;
extern alias Second;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using IO = System.IO;
using Map = System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<int[]>>;
using Nested = Outer.Inner;
using Int = System.Int32;
using static System.Math;
using First::Lib;
using SecondLib = Second::Lib;
using FirstType = First::Lib.LibType;

public class Outer { public class Inner { } public static int NoFileImports() { int x = 1; return x + 1; } }

namespace A {
	using System.Text;
	using B = System.Text.StringBuilder;
	namespace Deep {
		using System.Linq;
		public class C {
			public static int Imports(int a) { int b = Abs(a); return b; }
			public static int SameImports(int a) { int c = Abs(a); return c; }
			public static void Dynamic() {
				dynamic a = 1;
				Dictionary<object, dynamic> b = null;
				const dynamic c = null;
				{
					dynamic dynamicWithAVeryLongNameThatHasMoreThanSixtyThreeCharactersInItsName = 2;
					dynamic inner = 3;
					Console.WriteLine(inner + dynamicWithAVeryLongNameThatHasMoreThanSixtyThreeCharactersInItsName);
				}
				Dictionary<dynamic, object> trailing = null;
				Console.WriteLine(a + b?.Count + c + trailing);
			}
			public static void Tuples(int count) {
				(int first, string second) a = (1, null);
				(int, (int x, int), string last) b = (1, (2, 3), null);
				for (int i = 0; i < count; i++) {
					(int one, dynamic two) inner = (i, null);
					const (int q, int r)[] constant = null;
					Console.WriteLine(inner.one + (constant == null ? 1 : 0));
				}
				Console.WriteLine(a.first + b.last);
			}
			public static IEnumerable<int> Iterator(int n) { for (int i = 0; i < n; i++) { (int a, int b) t = (i, n); yield return t.a; } }
			public static async Task<int> Async(int n) { dynamic d = n; await Task.Delay(1); (int a, int b) t = (n, n); await Task.Delay(t.a); return d; }
			public static Func<int, int> Lambda(int z) => a => { int b = a + z; return b; };
		}
	}
}
namespace Other {
	public class D { public static int Method() { int d = 4; return d; } }
}
";
		const string AliasedSource = "namespace Lib { public class LibType { } }";

		const string VisualBasicSource = @"
Imports System
Imports System.Collections.Generic
Imports Txt = System.Text
Imports Builder = System.Text.StringBuilder
Imports System.Math
Imports Nested = Root.Outer.Inner
Imports <xmlns:db=""http://example.org/database"">
Public Class Outer
	Public Class Inner
	End Class
	Public Shared Function First() As Integer
		Dim a As Integer = 1
		Return a + Abs(-1)
	End Function
	Public Shared Function Second() As (x As Integer, y As Integer)
		Dim b As (one As Integer, two As Integer) = (1, 2)
		Return b
	End Function
	Public Shared Iterator Function Numbers(n As Integer) As IEnumerable(Of Integer)
		Dim outside As Integer = 1
		For i As Integer = 0 To n
			Dim inside As Integer = i * 2
			Yield inside + outside
			If inside > 3 Then
				Dim deep As Integer = inside
				Yield deep
			End If
		Next
		For j As Integer = 0 To n
			Dim again As Integer = j
			Yield again
		Next
	End Function
	Public Shared Iterator Function My_Numbers(n As Integer) As IEnumerable(Of Integer)
		Dim value As Integer = n
		Yield value
	End Function
	Public Shared Async Function Wait(n As Integer) As System.Threading.Tasks.Task(Of Integer)
		Dim before As Integer = n
		Await System.Threading.Tasks.Task.Delay(1)
		Dim after As Integer = before
		Await System.Threading.Tasks.Task.Delay(1)
		Return after
	End Function
End Class
Namespace Inside
	Public Class Other
		Public Shared Function Third() As Integer
			Dim c As Integer = 1
			Return c
		End Function
	End Class
End Namespace
";

		static CompiledAssembly CompileCSharp(PdbKind kind, bool optimize, bool aliases) {
			var options = new CSharpCompilerOptions { AssemblyName = "Converted", PdbKind = kind, Optimize = optimize };
#if NETFRAMEWORK
			// Needed by dynamic, it's not one of the default references
			options.References.Add(File.ReadAllBytes(System.Reflection.Assembly.Load("Microsoft.CSharp, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a").Location));
#endif
			if (aliases) {
				foreach (var alias in new[] { "First", "Second" })
					options.AliasedReferences.Add(alias, CSharpCompiler.Compile(AliasedSource, new CSharpCompilerOptions { AssemblyName = "Lib" + alias }).Image);
				return CSharpCompiler.Compile(CSharpSource, options);
			}
			return CSharpCompiler.Compile(string.Join("\n", CSharpSource.Split('\n').Where(a => !a.Contains("First") && !a.Contains("Second"))), options);
		}

		internal static CompiledAssembly CompileVisualBasic(PdbKind kind, bool optimize, string rootNamespace) {
			var options = new VisualBasicCompilerOptions { AssemblyName = "Converted", PdbKind = kind, Optimize = optimize, RootNamespace = rootNamespace };
			options.GlobalImports.Add("System.Linq");
			options.GlobalImports.Add("IO=System.IO");
			options.GlobalImports.Add("System.Console");
			return VisualBasicCompiler.Compile(rootNamespace.Length != 0 ? VisualBasicSource : VisualBasicSource.Replace("Root.", string.Empty), options);
		}

		internal static CompiledAssembly Write(ModuleDefMD module, ILogger? logger = null, MetadataFlags flags = MetadataFlags.None) {
			module.PdbState!.PdbFileKind = PdbFileKind.WindowsPDB;
			var pdb = new MemoryStream();
			var options = new ModuleWriterOptions(module) { WritePdb = true, PdbStream = pdb, PdbFileName = "written.pdb" };
			options.MetadataOptions.Flags |= flags;
			if (logger is not null)
				options.Logger = logger;
			var image = new MemoryStream();
			module.Write(image, options);
			return new CompiledAssembly(image.ToArray(), pdb.ToArray());
		}

		static CompiledAssembly Convert(CompiledAssembly portable) {
			using var module = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!);
			Assert.Equal(PdbFileKind.PortablePDB, module.PdbState!.PdbFileKind);
			return Write(module);
		}

		static string Quote(IEnumerable<string> strings) => string.Join(",", strings.Select(a => "'" + a + "'"));

		// The scopes, locals, constants, imports and custom debug info that are in the file. The symbol reader is used because
		// the PDB has VB locals that aren't locals of the method body.
		internal static string Dump(CompiledAssembly assembly) => Dump(assembly, out _);

		static string Dump(CompiledAssembly assembly, out int visualBasicForwards) {
			int forwards = 0;
			var text = new StringBuilder();
			using (var module = RoundTrip.LoadWithPdb(assembly.Image, assembly.Pdb!))
			using (var reader = SymbolReaderFactory.Create(PdbReaderOptions.None, module.Metadata, assembly.Pdb!)!) {
				reader.Initialize(module);
				// VB: "@<token>" = the same imports as another method. The VB compiler sometimes writes the same imports to more
				// than one method.
				IEnumerable<string> GetImports(SymbolScope scope) {
					var strings = scope.Namespaces.Select(a => a.Name).ToList();
					if (strings.Count == 1 && strings[0].Length > 1 && strings[0][0] == '@' && strings[0][1] is >= '0' and <= '9') {
						forwards++;
						var method = (MethodDef)module.ResolveToken(uint.Parse(strings[0].Substring(1), CultureInfo.InvariantCulture))!;
						strings = [.. reader.GetMethod(method, 1)!.RootScope!.Children[0].Namespaces.Select(a => a.Name)];
						Assert.True(strings.Count > 1);
					}
					return strings;
				}
				void Scope(SymbolScope scope, string indent) {
					text.AppendLine(FormattableString.Invariant($"{indent}scope {scope.StartOffset}-{scope.EndOffset}"));
					foreach (var ns in GetImports(scope))
						text.AppendLine(indent + " import '" + ns + "'");
					foreach (var local in scope.Locals.OrderBy(a => a.Index).ThenBy(a => a.Name, StringComparer.Ordinal))
						text.AppendLine(FormattableString.Invariant($"{indent} local {local.Index} {local.Name}"));
					foreach (var constant in scope.GetConstants(module, default))
						text.AppendLine(indent + " const " + constant.Name);
					foreach (var child in scope.Children)
						Scope(child, indent + "  ");
				}
				foreach (var method in module.GetTypes().SelectMany(a => a.Methods)) {
					if (reader.GetMethod(method, 1) is not SymbolMethod symMethod)
						continue;
					text.AppendLine(method.FullName);
					Scope(symMethod.RootScope!, " ");
					var infos = new List<string>();
					foreach (var info in method.CustomDebugInfos) {
						switch (info) {
						case PdbUsingGroupsCustomDebugInfo groups:
							infos.Add("groups " + string.Join(",", groups.UsingCounts));
							break;
						case PdbForwardMethodInfoCustomDebugInfo forward:
							infos.Add("forward " + forward.Method);
							break;
						case PdbForwardModuleInfoCustomDebugInfo forward:
							infos.Add("module " + forward.Method);
							break;
						case PdbStateMachineTypeNameCustomDebugInfo stateMachine:
							infos.Add("state machine " + stateMachine.Type);
							break;
						case PdbStateMachineHoistedLocalScopesCustomDebugInfo hoisted:
							infos.Add("hoisted " + string.Join(",", hoisted.Scopes.Select(a => a.Start?.Offset + "-" + a.End?.Offset)));
							break;
						case PdbDynamicLocalsCustomDebugInfo dynamicLocals:
							// A portable PDB has a multiple of 8 flags
							infos.Add("dynamic " + string.Join(";", dynamicLocals.Locals.Select(a => a.Name + "=" + a.Local?.Index + ":" + string.Join("", a.Flags).TrimEnd('0')).OrderBy(a => a, StringComparer.Ordinal)));
							break;
						case PdbTupleElementNamesCustomDebugInfo tuples:
							infos.Add("tuples " + string.Join(";", tuples.Names.Select(a => a.Name + "=" + a.Local?.Index + ":" + a.ScopeStart?.Offset + "-" + a.ScopeEnd?.Offset + Quote(a.TupleElementNames.Select(b => b ?? string.Empty))).OrderBy(a => a, StringComparer.Ordinal)));
							break;
						}
					}
					foreach (var info in infos.OrderBy(a => a, StringComparer.Ordinal))
						text.AppendLine("  " + info);
				}
			}
			visualBasicForwards = forwards;
			return text.ToString();
		}

		[Theory]
		[InlineData(false, false)]
		[InlineData(true, false)]
		[InlineData(false, true)]
		[InlineData(true, true)]
		public void CSharpDebugInfoIsTheSameAsTheCompilersWindowsPdb(bool optimize, bool aliases) {
			SkipUnlessWindows();
			var expected = Dump(CompileCSharp(PdbKind.Windows, optimize, aliases));
			Assert.Contains("import 'AIO USystem.IO'", expected, StringComparison.Ordinal);
			Assert.Contains("import 'TSystem.Math, ", expected, StringComparison.Ordinal);
			Assert.Contains("  forward ", expected, StringComparison.Ordinal);
			Assert.Contains("  groups ", expected, StringComparison.Ordinal);
			Assert.Contains("  dynamic ", expected, StringComparison.Ordinal);
			Assert.Contains("  tuples ", expected, StringComparison.Ordinal);
			if (aliases) {
				Assert.Contains("import 'XFirst'", expected, StringComparison.Ordinal);
				Assert.Contains("import 'ELib First'", expected, StringComparison.Ordinal);
				Assert.Contains("import 'ZFirst LibFirst, ", expected, StringComparison.Ordinal);
				Assert.Contains("  module ", expected, StringComparison.Ordinal);
			}

			Assert.Equal(expected, Dump(Convert(CompileCSharp(PdbKind.Portable, optimize, aliases))));
		}

		[Theory]
		[InlineData(false, "Root")]
		[InlineData(true, "Root")]
		[InlineData(false, "")]
		[InlineData(true, "")]
		public void VisualBasicDebugInfoIsTheSameAsTheCompilersWindowsPdb(bool optimize, string rootNamespace) {
			SkipUnlessWindows();
			var expected = Dump(CompileVisualBasic(PdbKind.Windows, optimize, rootNamespace));
			Assert.Equal(rootNamespace.Length != 0, expected.Contains("import '*Root'"));
			Assert.Contains("import '@P:System.Linq'", expected, StringComparison.Ordinal);
			Assert.Contains("import '@FX:db=http://example.org/database'", expected, StringComparison.Ordinal);
			Assert.Contains("$VB$ResumableLocal_inside$", expected, StringComparison.Ordinal);

			Assert.Equal(expected, Dump(Convert(CompileVisualBasic(PdbKind.Portable, optimize, rootNamespace)), out int forwards));
			Assert.True(forwards >= 2);
		}

		sealed class ErrorCollector : ILogger {
			public readonly List<string> Errors = [];
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) => Errors.Add(string.Format(CultureInfo.InvariantCulture, format, args));
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent != LoggerEvent.Error;
		}

		// An import that can't be written is an error. If it's ignored, the other imports are written.
		[Theory]
		[InlineData("null import", "PDB import is null")]
		[InlineData("import scope loop", "infinite Parent loop")]
		[InlineData("NUL char", "Import contains a NUL char: Ua\\0b")]
		[InlineData("long name", "Import is too long for a Windows PDB")]
		[InlineData("null type", "has no name")]
		[InlineData("assembly without an alias", "has no alias")]
		// Fixed in this commit: the name of the type's assembly was <<<NULL>>>. It's a warning.
		[InlineData("removed type", "its type was removed from the module")]
		[InlineData("removed type alias", "its type was removed from the module")]
		[InlineData("removed type in a generic type", "its type was removed from the module")]
		public void ImportThatCanNotBeWrittenIsSkippedIfTheErrorIsIgnored(string what, string expectedError) {
			SkipUnlessWindows();
			var portable = CompileCSharp(PdbKind.Portable, optimize: false, aliases: false);
			var logger = new ErrorCollector();
			CompiledAssembly written;
			using (var module = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!)) {
				var scope = module.Find("Other.D", isReflectionName: true)!.FindMethod("Method")!.Body!.PdbMethod!.Scope!.ImportScope!;
				switch (what) {
				case "null import":
					scope.Imports.Add(null!);
					break;
				case "import scope loop":
					scope.Parent = scope;
					break;
				case "NUL char":
					scope.Imports.Add(new PdbImportNamespace("a\0b"));
					break;
				case "long name":
					scope.Imports.Add(new PdbImportNamespace(new string('a', 2046)));
					break;
				case "null type":
					scope.Imports.Add(new PdbImportType(null));
					break;
				case "assembly without an alias":
					scope.Imports.Add(new PdbImportAssemblyNamespace(new AssemblyRefUser("Unknown"), "Ns"));
					break;
				case "removed type":
				case "removed type alias":
				case "removed type in a generic type":
					var type = module.Find("Outer", isReflectionName: true)!;
					module.Types.Remove(type);
					if (what == "removed type")
						scope.Imports.Add(new PdbImportType(type));
					else if (what == "removed type alias")
						scope.Imports.Add(new PdbAliasType("Alias", type));
					else {
						var list = new TypeRefUser(module, "System.Collections.Generic", "List`1", module.CorLibTypes.AssemblyRef);
						scope.Imports.Add(new PdbAliasType("Alias", new TypeSpecUser(new GenericInstSig(new ClassSig(list), new SZArraySig(new ClassSig(type))))));
					}
					break;
				default:
					throw new InvalidOperationException();
				}
				scope.Imports.Add(new PdbImportNamespace("Last"));
				written = Write(module, logger);
				// The default logger throws if it's an error
				if (what.StartsWith("removed type", StringComparison.Ordinal))
					Write(module);
			}

			Assert.Contains(logger.Errors, a => a.Contains(expectedError));
			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				var method = module.Find("Other.D", isReflectionName: true)!.FindMethod("Method")!;
				var namespaces = method.Body!.PdbMethod!.Scope!.Scopes[0].Namespaces;
				Assert.Contains("ULast", namespaces);
				Assert.Equal(namespaces.Count, method.CustomDebugInfos.OfType<PdbUsingGroupsCustomDebugInfo>().Single().UsingCounts.Sum(a => a));
			}
		}

		// A method without debug info isn't written, but its custom debug info isn't lost without an error
		[Fact]
		public void UnsupportedInfoOfAMethodWithoutDebugInfoIsAnError() {
			SkipUnlessWindows();
			var portable = CompileCSharp(PdbKind.Portable, optimize: false, aliases: false);
			using var module = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!);
			var method = module.Find("Outer", isReflectionName: true)!.FindInstanceConstructors().Single();
			Assert.Empty(method.Body!.GetSequencePoints());
			method.CustomDebugInfos.Add(new PdbDefaultNamespaceCustomDebugInfo("Namespace"));
			var logger = new ErrorCollector();
			Write(module, logger);
			Assert.Equal(new[] { "Custom debug info DefaultNamespace isn't supported by Windows PDB files" }, logger.Errors);
		}

		// Debuggers need a flag for each part of the type, also if the last ones are 0
		[Fact]
		public void AllDynamicFlagsAreWritten() {
			SkipUnlessWindows();
			var written = Convert(CompileCSharp(PdbKind.Portable, optimize: false, aliases: false));
			using var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!);
			var info = module.Find("A.Deep.C", isReflectionName: true)!.FindMethod("Dynamic")!.CustomDebugInfos.OfType<PdbDynamicLocalsCustomDebugInfo>().Single();
			// Dictionary<dynamic, object>
			Assert.Equal(new byte[] { 0, 1, 0, 0, 0, 0, 0, 0 }, info.Locals.Single(a => a.Name == "trailing").Flags);
		}

		// Portable PDBs of older compilers don't have the kickoff method of iterators. It's found with the attribute, or with the
		// name of the state machine type if the target framework doesn't have the attribute.
		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void KickoffMethodThatIsNotInThePortablePdbIsFound(bool hasAttribute) {
			SkipUnlessWindows();
			var expected = CompileCSharp(PdbKind.Windows, optimize: true, aliases: false);
			var portable = CompileCSharp(PdbKind.Portable, optimize: true, aliases: false);
			CompiledAssembly written;
			using (var module = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!)) {
				var type = module.Find("A.Deep.C", isReflectionName: true)!;
				var moveNext = type.NestedTypes.Single(a => a.Name.String.StartsWith("<Iterator>", StringComparison.Ordinal)).FindMethod("MoveNext")!;
				Assert.True(moveNext.CustomDebugInfos.Remove(moveNext.CustomDebugInfos.OfType<PdbIteratorMethodCustomDebugInfo>().Single()));
				var attributes = type.FindMethod("Iterator")!.CustomAttributes;
				Assert.Equal("IteratorStateMachineAttribute", attributes.Single().AttributeType!.Name);
				if (!hasAttribute)
					attributes.Clear();
				written = Write(module);
			}

			Assert.Equal(Dump(expected), Dump(written));
		}

		// Fixed in this commit: the methods without an attribute and with the name of an iterator or async method were also
		// kickoff methods. Their imports weren't written.
		[Theory]
		[InlineData(true, true, true)]
		[InlineData(true, true, false)]
		[InlineData(true, false, true)]
		[InlineData(true, false, false)]
		[InlineData(false, true, true)]
		[InlineData(false, true, false)]
		[InlineData(false, false, true)]
		[InlineData(false, false, false)]
		public void OverloadOfAStateMachineMethodIsNotAKickoffMethod(bool hasKickoffRows, bool hasAttributes, bool optimize) {
			SkipUnlessWindows();
			const string source = @"
using System.Collections.Generic;
using System.Threading.Tasks;
public class C {
	public static Task<int> Async(int a) { int local = a; return Async(local, true); }
	public static async Task<int> Async(int a, bool b) { int q = a; await Task.Delay(q); return q; }
	public static int Iterator(int n) { int s = 0; foreach (var x in Iterator()) s += x; return s; }
	public static IEnumerable<int> Iterator() { int z = 1; yield return z; }
	public static async Task<T> TwoTypes<T>(T a, string b) { await Task.Delay(1); return a; }
	public static IEnumerable<T> TwoTypes<T>(T value) { yield return value; }
	public static int TwoTypes(int a) { int p = a; return p; }
	public static int Normal(int a) { int p = a; return p; }
}
";
			CompiledAssembly Compile(PdbKind kind) =>
				CSharpCompiler.Compile(source, new CSharpCompilerOptions { AssemblyName = "Overloads", PdbKind = kind, Optimize = optimize });
			var portable = Compile(PdbKind.Portable);
			CompiledAssembly written;
			using (var module = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!)) {
				var type = module.Find("C", isReflectionName: true)!;
				if (!hasAttributes) {
					foreach (var method in type.Methods)
						method.CustomAttributes.Clear();
				}
				if (!hasKickoffRows) {
					foreach (var moveNext in type.NestedTypes.Select(a => a.FindMethod("MoveNext")).Where(a => a is not null)) {
						foreach (var info in moveNext!.CustomDebugInfos.Where(a => a is PdbIteratorMethodCustomDebugInfo or PdbAsyncMethodCustomDebugInfo).ToArray())
							moveNext.CustomDebugInfos.Remove(info);
					}
				}
				written = Write(module);
			}
			Assert.Equal(Dump(Compile(PdbKind.Windows)), Dump(written));
		}

		// Fixed in this commit: the body of a method was read again for each type with its name
		[Fact, Trait(TestCategories.Name, TestCategories.SlowOnEmulatedCpu)]
		public void ManyStateMachineTypesWithTheSameMethodNameAreFast() {
			SkipUnlessWindows();
			var portable = CSharpCompiler.Compile("public class C { public static int Method(int a) { return a; } }", new CSharpCompilerOptions { AssemblyName = "Many", PdbKind = PdbKind.Portable });
			using var module = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!);
			var type = module.Find("C", isReflectionName: true)!;
			var body = new CilBody();
			for (int i = 0; i < 500; i++)
				body.Instructions.Add(OpCodes.Nop.ToInstruction());
			body.Instructions.Add(OpCodes.Ret.ToInstruction());
			for (int i = 0; i < 10000; i++) {
				var stateMachine = new TypeDefUser("", "<Z>d__" + i.ToString(CultureInfo.InvariantCulture), module.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.NestedPrivate };
				stateMachine.Methods.Add(new MethodDefUser("MoveNext", MethodSig.CreateInstance(module.CorLibTypes.Void)));
				type.NestedTypes.Add(stateMachine);
				// Methods can share a body, so a small file can have many big bodies
				type.Methods.Add(new MethodDefUser("Z", MethodSig.CreateStatic(module.CorLibTypes.Void), MethodAttributes.Static) { Body = body });
			}
			var watch = System.Diagnostics.Stopwatch.StartNew();
			Write(module);
			// It takes 2-4 seconds, and it took more than 50 seconds
			Assert.InRange(watch.Elapsed.TotalSeconds, 0, 30);
		}

		// Tools that merge assemblies can create types with the same name. The PDB only has the name of the type.
		[Fact]
		public void StateMachineTypeOfTheAttributeIsFoundIfTwoTypesHaveItsName() {
			SkipUnlessWindows();
			var portable = CompileCSharp(PdbKind.Portable, optimize: true, aliases: false);
			CompiledAssembly written;
			string typeName;
			using (var module = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!)) {
				var type = module.Find("A.Deep.C", isReflectionName: true)!;
				var stateMachine = type.NestedTypes.Single(a => a.Name.String.StartsWith("<Iterator>", StringComparison.Ordinal));
				typeName = stateMachine.Name;
				var infos = stateMachine.FindMethod("MoveNext")!.CustomDebugInfos;
				infos.Remove(infos.OfType<PdbIteratorMethodCustomDebugInfo>().Single());
				var other = new TypeDefUser(typeName, module.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.NestedPrivate };
				other.Methods.Add(new MethodDefUser("MoveNext", MethodSig.CreateInstance(module.CorLibTypes.Boolean), MethodAttributes.Private) { Body = new CilBody() });
				other.Methods[0].Body!.Instructions.Add(OpCodes.Ldc_I4_0.ToInstruction());
				other.Methods[0].Body!.Instructions.Add(OpCodes.Ret.ToInstruction());
				type.NestedTypes.Add(other);
				written = Write(module);
			}
			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				var kickoffMethod = module.Find("A.Deep.C", isReflectionName: true)!.FindMethod("Iterator")!;
				Assert.Equal(typeName, kickoffMethod.CustomDebugInfos.OfType<PdbStateMachineTypeNameCustomDebugInfo>().Single().Type.Name);
			}
		}

		// The type of My_Numbers also ends with _Numbers
		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void VisualBasicKickoffMethodThatIsNotInThePortablePdbIsFound(bool hasAttribute) {
			SkipUnlessWindows();
			var expected = CompileVisualBasic(PdbKind.Windows, optimize: true, "");
			var portable = CompileVisualBasic(PdbKind.Portable, optimize: true, "");
			CompiledAssembly written;
			using (var module = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!)) {
				var type = module.Find("Outer", isReflectionName: true)!;
				int count = 0;
				foreach (var moveNext in type.NestedTypes.Select(a => a.FindMethod("MoveNext")).Where(a => a is not null)) {
					foreach (var info in moveNext!.CustomDebugInfos.OfType<PdbIteratorMethodCustomDebugInfo>().ToArray()) {
						moveNext.CustomDebugInfos.Remove(info);
						count++;
					}
				}
				Assert.Equal(2, count);
				if (!hasAttribute) {
					type.FindMethod("Numbers")!.CustomAttributes.Clear();
					type.FindMethod("My_Numbers")!.CustomAttributes.Clear();
				}
				written = Write(module);
			}

			Assert.Equal(Dump(expected), Dump(written));
		}

		// Fixed in this commit: the name wasn't checked, so it was cut or the native writer threw an exception
		[Theory]
		[InlineData("q\0b", "Local name contains a NUL char")]
		[InlineData(null, "Local name is too long for a Windows PDB")]
		public void InvalidNameOfAHoistedVisualBasicLocalIsAnError(string? name, string expectedError) {
			SkipUnlessWindows();
			var portable = CompileVisualBasic(PdbKind.Portable, optimize: true, "");
			var logger = new ErrorCollector();
			CompiledAssembly written;
			using (var module = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!)) {
				var field = module.GetTypes().SelectMany(a => a.Fields).Single(a => a.Name.String.StartsWith("$VB$ResumableLocal_outside$", StringComparison.Ordinal));
				field.Name = field.Name.Replace("outside", name ?? new string('q', 2100));
				written = Write(module, logger);
			}
			Assert.Contains(logger.Errors, a => a.Contains(expectedError));
			var dump = Dump(written);
			Assert.Contains("$VB$ResumableLocal_inside$", dump, StringComparison.Ordinal);
			Assert.DoesNotContain("$VB$ResumableLocal_q", dump, StringComparison.Ordinal);
			Assert.DoesNotContain("$VB$ResumableLocal_outside", dump, StringComparison.Ordinal);
		}

		static MethodDef GetNumbersMoveNext(ModuleDef module) =>
			module.Find("Outer", isReflectionName: true)!.NestedTypes.Single(a => a.Name.String.EndsWith("_Numbers", StringComparison.Ordinal) && !a.Name.String.Contains("My")).FindMethod("MoveNext")!;

		// Fixed in this commit: the root scope wasn't written if it only had hoisted locals and one scope that covers the method
		[Fact]
		public void HoistedVisualBasicLocalOfTheRootScopeIsWritten() {
			SkipUnlessWindows();
			var portable = CompileVisualBasic(PdbKind.Portable, optimize: false, "");
			CompiledAssembly written;
			using (var module = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!)) {
				var method = GetNumbersMoveNext(module);
				var root = method.Body!.PdbMethod!.Scope!;
				var child = new PdbScope { Start = method.Body.Instructions[0] };
				foreach (var local in root.Variables)
					child.Variables.Add(local);
				foreach (var scope in root.Scopes)
					child.Scopes.Add(scope);
				root.Variables.Clear();
				root.Scopes.Clear();
				root.Scopes.Add(child);
				var hoisted = method.CustomDebugInfos.OfType<PdbStateMachineHoistedLocalScopesCustomDebugInfo>().Single();
				for (int i = 0; i < hoisted.Scopes.Count; i++) {
					if (!hoisted.Scopes[i].IsSynthesizedLocal)
						hoisted.Scopes[i] = new StateMachineHoistedLocalScope(child.Start, null);
				}
				written = Write(module);
			}
			var dump = Dump(written);
			foreach (var name in new[] { "outside", "inside", "deep", "again" })
				Assert.Contains("$VB$ResumableLocal_" + name + "$", dump, StringComparison.Ordinal);
		}

		// Fixed in this commit: it was left out without a message
		[Fact]
		public void HoistedVisualBasicLocalWhoseScopeHasARemovedInstructionIsAWarning() {
			var portable = CompileVisualBasic(PdbKind.Portable, optimize: false, "");
			using var module = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!);
			var method = GetNumbersMoveNext(module);
			var hoisted = method.CustomDebugInfos.OfType<PdbStateMachineHoistedLocalScopesCustomDebugInfo>().Single();
			int count = hoisted.Scopes.Count(a => !a.IsSynthesizedLocal);
			for (int i = 0; i < hoisted.Scopes.Count; i++) {
				if (!hoisted.Scopes[i].IsSynthesizedLocal)
					hoisted.Scopes[i] = new StateMachineHoistedLocalScope(OpCodes.Nop.ToInstruction(), null);
			}
			var root = method.Body!.PdbMethod!.Scope!;
			long steps = 0;
			var warnings = new List<string>();
			Assert.NotNull(VisualBasicHoistedLocals.Create(method, hoisted, method.Body, ref root, ref steps, (format, args) => throw new InvalidOperationException(format),
				(format, args) => warnings.Add(string.Format(CultureInfo.InvariantCulture, format, args))));
			Assert.True(count > 1);
			Assert.StartsWith(FormattableString.Invariant($"The scopes of {count} hoisted locals (eg. $VB$ResumableLocal_"), Assert.Single(warnings), StringComparison.Ordinal);
		}

		// All locals can be fields of the state machine type.
		// Fixed in this commit: ArgumentException from the native writer
		[Theory]
		[InlineData(MetadataFlags.None)]
		[InlineData(MetadataFlags.PreserveAll)]
		public void HoistedVisualBasicLocalOfAMethodWithoutOtherLocalsIsWritten(MetadataFlags flags) {
			SkipUnlessWindows();
			var portable = CompileVisualBasic(PdbKind.Portable, optimize: false, "");
			CompiledAssembly written;
			using (var module = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!)) {
				var body = GetNumbersMoveNext(module).Body!;
				body.PdbMethod!.Scope!.Variables.Clear();
				foreach (var instr in body.Instructions) {
					if (instr.GetLocal(body.Variables) is Local local) {
						instr.OpCode = instr.IsLdloc() ? OpCodes.Ldc_I4_0 : OpCodes.Pop;
						instr.Operand = null;
					}
				}
				body.Variables.Clear();
				written = Write(module, flags: flags);
			}
			Assert.Contains("$VB$ResumableLocal_inside$", Dump(written), StringComparison.Ordinal);
		}

		// Fixed in this commit: each method with locals was an error, or an exception if it had hoisted VB locals. The portable
		// PDB writer has no error.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void PdbCanBeWrittenWithoutMethodBodies(bool isVisualBasic) {
			SkipUnlessWindows();
			var portable = isVisualBasic ? CompileVisualBasic(PdbKind.Portable, optimize: false, "") : CompileCSharp(PdbKind.Portable, optimize: false, aliases: false);
			using var module = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!);
			var written = Write(module, flags: MetadataFlags.NoMethodBodies);
			Assert.NotEmpty(written.Pdb!);
		}

		// All messages are passed to log
		static ImportScopeConverter CreateConverter(ModuleDef module, Action<string, object?[]> log, long? maxTotalSize = null) {
			var converter = new ImportScopeConverter(module, log, log, log);
			if (maxTotalSize is not null)
				converter.MaxTotalSize = maxTotalSize.Value;
			return converter;
		}

		// It's only a warning: more methods have converted imports than before, so the limit can be reached by a file that was written before
		[Fact]
		public void TooManyImportsAreAWarning() {
			var module = new ModuleDefUser("m");
			var type = new TypeDefUser("Type");
			module.Types.Add(type);
			var method = new MethodDefUser("Method", MethodSig.CreateStatic(module.CorLibTypes.Void));
			type.Methods.Add(method);
			var scope = new PdbImportScope();
			for (int i = 0; i < 10; i++)
				scope.Imports.Add(new PdbImportNamespace("Namespace"));
			Action<string, object?[]> throwError = (format, args) => throw new InvalidOperationException(format);
			var warnings = new List<string>();
			var converter = new ImportScopeConverter(module, throwError, (format, args) => warnings.Add(format), throwError) { MaxTotalSize = 50 };
			Assert.Null(converter.Convert(method, scope));
			Assert.StartsWith("Too many imports", Assert.Single(warnings), StringComparison.Ordinal);
		}

		// A Windows PDB has the imports of all parent scopes in each method with other imports.
		// Fixed in this commit: imports that can't be written weren't counted
		[Theory]
		[InlineData(1000)]
		[InlineData(3000)]
		public void TooManyImportsAreAnError(int nameLength) {
			var portable = CompileCSharp(PdbKind.Portable, optimize: false, aliases: false);
			var logger = new ErrorCollector();
			using (var module = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!)) {
				var methods = module.GetTypes().SelectMany(a => a.Methods).Where(a => a.Body?.PdbMethod?.Scope?.ImportScope is not null).ToArray();
				PdbImportScope? parent = null;
				for (int i = 0; i < 10; i++) {
					parent = new PdbImportScope { Parent = parent };
					parent.Imports.Add(new PdbImportNamespace(new string('a', nameLength)));
				}
				for (int i = 0; i < 4; i++) {
					var scope = new PdbImportScope { Parent = parent };
					scope.Imports.Add(new PdbImportNamespace("N" + i));
					methods[i].Body!.PdbMethod!.Scope!.ImportScope = scope;
				}
				var converter = CreateConverter(module, (format, args) => logger.Log(null, LoggerEvent.Error, format, args), 25 * nameLength);
				Assert.Equal(new[] { true, true, false, false }, methods.Take(4).Select(a => converter.Convert(a, a.Body!.PdbMethod!.Scope!.ImportScope!) is not null));
			}
			// The third method stops when it reaches the limit
			int count = logger.Errors.RemoveAll(a => a.StartsWith("Import is too long", StringComparison.Ordinal));
			if (nameLength > 2046)
				Assert.InRange(count, 2 * 10, 2 * 10 + 5);
			else
				Assert.Equal(0, count);
			Assert.Equal(new[] { "Too many imports for a Windows PDB, the imports of some methods aren't written" }, logger.Errors);
		}

		// Each import that uses an assembly searches all aliases
		// Fixed in this commit: the limit was only checked before a method, so one method could take very long
		[Theory]
		[InlineData(2_000_000, true)]
		[InlineData(500_000, false)]
		public void SearchedAssemblyAliasesAreCounted(int maxTotalSize, bool expected) {
			const int count = 1000;
			var module = new ModuleDefUser("m");
			var type = new TypeDefUser("Type");
			module.Types.Add(type);
			var method = new MethodDefUser("Method", MethodSig.CreateStatic(module.CorLibTypes.Void));
			type.Methods.Add(method);
			var project = new PdbImportScope();
			var assembly = new AssemblyRefUser("Lib");
			for (int i = 0; i < count; i++)
				project.Imports.Add(new PdbAliasAssemblyReference("A" + i, assembly));
			var scope = new PdbImportScope { Parent = project };
			for (int i = 0; i < count; i++)
				scope.Imports.Add(new PdbImportAssemblyNamespace(assembly, "N"));
			// An assembly without an alias is an error: the number of errors is the number of imports that were converted
			var unknown = new AssemblyRefUser("Unknown");
			for (int i = 0; i < count; i += 10)
				scope.Imports[i] = new PdbImportAssemblyNamespace(unknown, "N");

			var errors = new List<string>();
			var converter = CreateConverter(module, (format, args) => errors.Add(format), maxTotalSize);
			Assert.Equal(expected, converter.Convert(method, scope) is not null);
			int converted = errors.RemoveAll(a => a.EndsWith("has no alias", StringComparison.Ordinal));
			if (expected) {
				Assert.Equal(count / 10, converted);
				Assert.Empty(errors);
			}
			else {
				Assert.InRange(converted, 40, 50);
				Assert.Null(converter.Convert(method, new PdbImportScope { Parent = scope }));
				Assert.Equal(new[] { "Too many imports for a Windows PDB, the imports of some methods aren't written" }, errors);
			}
		}

		// The VB compiler doesn't write aliases.
		// Fixed in this commit: every method got the strings of all aliases if a VB file had them
		[Fact]
		public void VisualBasicMethodsDoNotGetAssemblyAliases() {
			SkipUnlessWindows();
			var portable = CompileVisualBasic(PdbKind.Portable, optimize: true, "");
			CompiledAssembly written;
			using (var module = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!)) {
				var scope = module.GetTypes().SelectMany(a => a.Methods).Select(a => a.Body?.PdbMethod?.Scope?.ImportScope).First(a => a is not null)!;
				while (scope.Parent is not null)
					scope = scope.Parent;
				scope.Imports.Add(new PdbAliasAssemblyReference("Alias", module.GetAssemblyRefs().First()));
				written = Write(module, DummyLogger.NoThrowInstance);
			}
			Assert.Equal(Dump(CompileVisualBasic(PdbKind.Windows, optimize: true, "")), Dump(written));
		}

		// Methods with other imports don't share them. Two unpaired surrogates aren't the same char.
		[Fact]
		public void MethodsOnlyShareTheSameImports() {
			var module = new ModuleDefUser("m");
			var type = new TypeDefUser("Type");
			module.Types.Add(type);
			var method = new MethodDefUser("Method", MethodSig.CreateStatic(module.CorLibTypes.Void));
			type.Methods.Add(method);
			var converter = CreateConverter(module, (format, args) => throw new InvalidOperationException(format));
			WindowsPdbImports Convert(params string[] namespaces) {
				var scope = new PdbImportScope { Parent = new PdbImportScope() };
				foreach (var ns in namespaces)
					scope.Imports.Add(new PdbImportNamespace(ns));
				return converter.Convert(method, scope)!;
			}
			var imports = Convert("A", "B");
			Assert.Same(imports, Convert("A", "B"));
			Assert.NotSame(imports, Convert("AB"));
			Assert.NotSame(Convert("\uD800"), Convert("\uD801"));
		}

		// The C# compiler doesn't write an assembly if it's a type of another module of the assembly.
		// Fixed in this commit: the assembly's name was <<<NULL>>> if the file is a netmodule
		[Fact]
		public void ImportOfATypeInAnotherNetModuleHasNoAssembly() {
			var module = new ModuleDefUser("m.netmodule");
			var type = new TypeDefUser("Type");
			module.Types.Add(type);
			var method = new MethodDefUser("Method", MethodSig.CreateStatic(module.CorLibTypes.Void));
			type.Methods.Add(method);
			var other = new TypeRefUser(module, "N", "Other", new ModuleRefUser(module, "other.netmodule"));
			var nested = new TypeRefUser(module, "", "Nested", other);
			var list = new ClassSig(new TypeRefUser(module, "System", "List`1", new AssemblyRefUser("Lib")));
			var scope = new PdbImportScope { Parent = new PdbImportScope() };
			scope.Imports.Add(new PdbAliasType("A1", other));
			scope.Imports.Add(new PdbAliasType("A2", nested));
			scope.Imports.Add(new PdbImportType(new TypeSpecUser(new GenericInstSig(list, new ClassSig(nested)))));
			var converter = CreateConverter(module, (format, args) => throw new InvalidOperationException(format));
			Assert.Equal(new[] {
				"AA1 TN.Other",
				"AA2 TN.Other+Nested",
				"TSystem.List`1[N.Other+Nested], Lib, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null",
			}, converter.Convert(method, scope)!.Strings);
		}

		// The scope of a hoisted local is added to the innermost scope that contains it, and the scopes that it contains are moved to it
		[Fact]
		public void ScopeOfAHoistedVisualBasicLocalIsAddedToTheScopes() {
			var module = new ModuleDefUser("m");
			var type = new TypeDefUser("StateMachine");
			module.Types.Add(type);
			for (int i = 0; i < 3; i++)
				type.Fields.Add(new FieldDefUser("$VB$ResumableLocal_x$" + i, new FieldSig(module.CorLibTypes.Int32)));
			var method = new MethodDefUser("MoveNext", MethodSig.CreateInstance(module.CorLibTypes.Void)) { Body = new CilBody() };
			type.Methods.Add(method);
			var instructions = method.Body.Instructions;
			for (int i = 0; i < 10; i++)
				instructions.Add(OpCodes.Nop.ToInstruction());
			var root = new PdbScope();
			foreach (int start in new[] { 0, 1, 3, 4, 6, 8 })
				root.Scopes.Add(new PdbScope { Start = instructions[start], End = instructions[start + 1] });
			var info = new PdbStateMachineHoistedLocalScopesCustomDebugInfo();
			info.Scopes.Add(new StateMachineHoistedLocalScope(instructions[1], instructions[5]));
			info.Scopes.Add(new StateMachineHoistedLocalScope(instructions[5], instructions[6]));
			info.Scopes.Add(new StateMachineHoistedLocalScope(instructions[8], null));
			method.CustomDebugInfos.Add(info);

			var newRoot = root;
			long steps = 0;
			Action<string, object?[]> throwError = (format, args) => throw new InvalidOperationException(format);
			var hoistedLocals = VisualBasicHoistedLocals.Create(method, info, method.Body, ref newRoot, ref steps, throwError, throwError)!;
			string Dump(PdbScope scope) {
				string locals = hoistedLocals.TryGetLocals(scope, out var list) ? "=" + string.Join(",", list.Select(a => a.Name)) : "";
				string children = scope.Scopes.Count == 0 ? "" : "(" + string.Join(" ", scope.Scopes.Select(Dump)) + ")";
				return FormattableString.Invariant($"{(scope.Start is null ? 0 : instructions.IndexOf(scope.Start))}-{(scope.End is null ? 10 : instructions.IndexOf(scope.End))}{locals}{children}");
			}
			Assert.Equal("0-10(0-1 1-5=$VB$ResumableLocal_x$0(1-2 3-4 4-5) 5-6=$VB$ResumableLocal_x$1 6-7 8-10=$VB$ResumableLocal_x$2(8-9))", Dump(newRoot));
			// The user's scopes aren't changed
			Assert.Equal("0-10(0-1 1-2 3-4 4-5 6-7 8-9)", Dump(root));
		}

		// The imports of a Windows PDB that the user added are written, and not the converted imports
		[Fact]
		public void WindowsPdbImportsThatTheUserAddedAreWritten() {
			SkipUnlessWindows();
			var portable = CompileCSharp(PdbKind.Portable, optimize: false, aliases: false);
			CompiledAssembly written;
			using (var module = RoundTrip.LoadWithPdb(portable.Image, portable.Pdb!)) {
				var method = module.Find("Other.D", isReflectionName: true)!.FindMethod("Method")!;
				Assert.NotNull(method.Body!.PdbMethod!.Scope!.ImportScope);
				method.Body.PdbMethod.Scope.Namespaces.Add("UMine");
				var groups = new PdbUsingGroupsCustomDebugInfo();
				groups.UsingCounts.Add(1);
				method.CustomDebugInfos.Add(groups);
				written = Write(module);
			}

			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				var method = module.Find("Other.D", isReflectionName: true)!.FindMethod("Method")!;
				Assert.Equal(new[] { "UMine" }, method.Body!.PdbMethod!.Scope!.Scopes[0].Namespaces);
				Assert.Equal(new ushort[] { 1 }, method.CustomDebugInfos.OfType<PdbUsingGroupsCustomDebugInfo>().Single().UsingCounts);
				Assert.Empty(method.CustomDebugInfos.OfType<PdbForwardMethodInfoCustomDebugInfo>());
			}
		}
	}
}
