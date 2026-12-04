// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.Symbols;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// <see cref="SymbolScope.Method"/> is the method that the scope belongs to: the same <see cref="SymbolMethod"/>
	/// for the root scope and every nested scope. The portable PDB reader only stores it in the root scope, a
	/// nested scope finds it in its root scope.
	/// </summary>
	public class SymbolScopeMethodTests {
		// The COM reader only exists on Windows, and a Windows PDB can only be created on Windows
		static void SkipUnlessWindows() =>
			Assert.SkipUnless(RuntimeInformation.IsOSPlatform(OSPlatform.Windows), "A Windows PDB can only be created on Windows");

		static IEnumerable<SymbolScope> GetScopes(SymbolScope root) {
			var scopes = new Stack<SymbolScope>();
			scopes.Push(root);
			while (scopes.Count != 0) {
				var scope = scopes.Pop();
				yield return scope;
				foreach (var child in scope.Children)
					scopes.Push(child);
			}
		}

		static SymbolScope GetParent(SymbolScope scope) => scope.Parent!;

		static void CheckScopes(CompiledAssembly assembly, PdbReaderOptions options) {
			using (var module = ModuleDefMD.Load(assembly.Image))
			using (var reader = SymbolReaderFactory.Create(options, module.Metadata, assembly.Pdb!)!) {
				reader.Initialize(module);
				int maxDepth = 0;
				int methods = 0;
				foreach (var method in module.GetTypes().SelectMany(a => a.Methods)) {
					var symbolMethod = reader.GetMethod(method, 1);
					if (symbolMethod?.RootScope is not SymbolScope root)
						continue;
					Assert.Equal(method.MDToken.ToInt32(), symbolMethod.Token);
					// The managed readers only know version 1 of a method (Edit and Continue creates more versions)
					if ((options & PdbReaderOptions.MicrosoftComReader) == 0)
						Assert.Null(reader.GetMethod(method, 2));
					methods++;
					Assert.Null(root.Parent);
					foreach (var scope in GetScopes(root)) {
						// Twice: the second time, a nested scope of a portable PDB returns the method that it cached
						Assert.Same(symbolMethod, scope.Method);
						Assert.Same(symbolMethod, scope.Method);
						int depth = 0;
						for (var s = scope; s.Parent is not null; s = GetParent(s))
							depth++;
						if (depth > maxDepth)
							maxDepth = depth;
					}
				}
				Assert.True(methods > 5, $"Only {methods} methods have scopes");
				// A method that isn't in the module has no debug info
				if ((options & PdbReaderOptions.MicrosoftComReader) == 0)
					Assert.Null(reader.GetMethod(new MethodDefUser("NotInTheModule"), 1));
				// Code.Sum() has a scope in a scope (the for loop and its body), the loop that finds the root runs
				Assert.True(maxDepth >= 2, $"The deepest scope is at depth {maxDepth}");
			}
		}

		[Fact]
		public void EveryScopeOfAPortablePdbHasItsMethod() =>
			CheckScopes(DebugInfoSource.Compiled, PdbReaderOptions.None);

		// The managed reader
		[Fact]
		public void EveryScopeOfAWindowsPdbHasItsMethod() {
			SkipUnlessWindows();
			CheckScopes(DebugInfoSource.CompiledWithWindowsPdb, PdbReaderOptions.None);
		}

		[Fact]
		public void EveryScopeOfAWindowsPdbReadByTheComReaderHasItsMethod() {
			SkipUnlessWindows();
			CheckScopes(DebugInfoSource.CompiledWithWindowsPdb, PdbReaderOptions.MicrosoftComReader);
		}
	}
}
