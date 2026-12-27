// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Pdb.Symbols;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Pdb {
	/// <summary>
	/// <see cref="PdbState"/>: the debug info of a method that it gives the method's body when the body is read
	/// </summary>
	public class PdbStateTests {
		// A PdbState that the user created has no PDB file, so the methods read no debug info from it
		[Fact]
		public void MethodsHaveNoDebugInfoFromAPdbStateThatTheUserCreated() {
			using (var module = ModuleDefMD.Load(DebugInfoSource.Compiled.Image, new ModuleCreationOptions { TryToLoadPdbFromDisk = false })) {
				Assert.Null(module.PdbState);
				module.SetPdbState(new PdbState(module, PdbFileKind.PortablePDB));

				var method = DebugInfoSource.GetMethod(module, "Async");
				Assert.Null(method.Body!.PdbMethod);
				Assert.DoesNotContain(method.Body.GetSequencePointOfEveryInstruction(), a => a is not null);
				Assert.Empty(method.CustomDebugInfos);
			}
			// The PDB has debug info of the method
			using (var module = DebugInfoSource.Load()) {
				var method = DebugInfoSource.GetMethod(module, "Async");
				Assert.NotNull(method.Body!.PdbMethod);
				Assert.NotEmpty(method.CustomDebugInfos);
			}
		}

		// AUD-21: an error of the reader (eg. a failing HRESULT of the COM reader, which is thrown as a COMException)
		// escaped from reading a method body or debug info. The module then has no debug info for it.
		sealed class FailingReader : SymbolReader {
			public string Fail = "";
			readonly Exception exception;
			public FailingReader(Exception exception) => this.exception = exception;
			Exception Throw() => exception;
			public override void Initialize(ModuleDef module) { }
			public override PdbFileKind PdbFileKind => PdbFileKind.WindowsPDB;
			public override int UserEntryPoint => 0;
			public override IList<SymbolDocument> Documents => Fail == "documents" ? throw Throw() : Array.Empty<SymbolDocument>();
			public override SymbolMethod? GetMethod(MethodDef method, int version) => Fail == "method" ? throw Throw() : new FailingMethod(this);
			public override void GetCustomDebugInfos(int token, GenericParamContext gpContext, IList<PdbCustomDebugInfo> result) {
				if (Fail == "module") {
					result.Add(new PdbUnknownCustomDebugInfo(Guid.NewGuid(), new byte[1]));
					throw Throw();
				}
			}
			internal override bool IsReadError(Exception ex) => ex is COMException;

			sealed class FailingMethod : SymbolMethod {
				readonly FailingReader reader;
				public FailingMethod(FailingReader reader) => this.reader = reader;
				public override int Token => 0;
				public override SymbolScope? RootScope => null;
				public override IList<SymbolSequencePoint> SequencePoints => reader.Fail == "sequencepoints" ? throw reader.Throw() : Array.Empty<SymbolSequencePoint>();
				public override void GetCustomDebugInfos(MethodDef method, CilBody body, IList<PdbCustomDebugInfo> result) {
					if (reader.Fail == "cdi") {
						result.Add(new PdbUnknownCustomDebugInfo(Guid.NewGuid(), new byte[1]));
						throw reader.Throw();
					}
				}
			}
		}

		static ModuleDefMD LoadWithReader(SymbolReader reader) {
			var module = ModuleDefMD.Load(DebugInfoSource.Compiled.Image, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			module.LoadPdb(reader);
			return module;
		}

		[Theory]
		[InlineData("method")]
		[InlineData("sequencepoints")]
		[InlineData("cdi")]
		public void ReadErrorOfAMethodGivesNoDebugInfo(string fail) {
			using var module = LoadWithReader(new FailingReader(new COMException("PDB error", unchecked((int)0x806D0005))) { Fail = fail });
			Assert.NotNull(module.PdbState);
			var method = DebugInfoSource.GetMethod(module, "Sum");

			Assert.NotNull(method.Body);
			if (fail != "cdi")
				Assert.Null(method.Body.PdbMethod);
			Assert.DoesNotContain(method.Body.GetSequencePointOfEveryInstruction(), a => a is not null);
			Assert.Empty(method.CustomDebugInfos);
		}

		[Fact]
		public void ReadErrorOfTheModulesDebugInfoGivesNoDebugInfo() {
			using var module = LoadWithReader(new FailingReader(new COMException()) { Fail = "module" });
			Assert.Empty(module.CustomDebugInfos);
		}

		[Fact]
		public void ReadErrorOfTheDocumentsGivesNoPdb() {
			using var module = LoadWithReader(new FailingReader(new COMException()) { Fail = "documents" });
			Assert.Null(module.PdbState);
		}

		// Only the errors of the reader are caught: a bug is still seen
		[Fact]
		public void OtherExceptionsAreNotCaught() {
			using var module = LoadWithReader(new FailingReader(new InvalidOperationException()) { Fail = "method" });
			Assert.Throws<InvalidOperationException>(() => DebugInfoSource.GetMethod(module, "Sum").Body);
		}

		sealed class DisposableReader : SymbolReader {
			public int DisposeCount;
			public Action<ModuleDef>? OnInitialize;
			public override void Initialize(ModuleDef module) => OnInitialize?.Invoke(module);
			public override PdbFileKind PdbFileKind => PdbFileKind.PortablePDB;
			public override int UserEntryPoint => 0;
			public override IList<SymbolDocument> Documents => Array.Empty<SymbolDocument>();
			public override SymbolMethod? GetMethod(MethodDef method, int version) => null;
			public override void GetCustomDebugInfos(int token, GenericParamContext gpContext, IList<PdbCustomDebugInfo> result) { }
			public override void Dispose() => DisposeCount++;
		}

		// Fixed in this commit: the reader wasn't disposed if LoadPdb() threw, so its PDB file stayed memory mapped
		[Theory]
		[InlineData("already loaded")]
		[InlineData("loaded by another thread")]
		[InlineData("not a read error")]
		public void ReaderIsDisposedIfLoadPdbThrows(string what) {
			var first = new DisposableReader();
			var reader = new DisposableReader();
			using (var module = ModuleDefMD.Load(DebugInfoSource.Compiled.Image, new ModuleCreationOptions { TryToLoadPdbFromDisk = false })) {
				switch (what) {
				case "already loaded":
					module.LoadPdb(first);
					break;
				case "loaded by another thread":
					// The module gets its PDB after LoadPdb() has checked that it has none
					reader.OnInitialize = _ => module.LoadPdb(first);
					break;
				case "not a read error":
					reader.OnInitialize = _ => throw new InvalidOperationException();
					break;
				}
				Assert.Throws<InvalidOperationException>(() => module.LoadPdb(reader));
				Assert.Equal(1, reader.DisposeCount);
				// The module's PDB is still used
				Assert.Equal(0, first.DisposeCount);
				Assert.Equal(what != "not a read error", module.PdbState is not null);
			}
			Assert.Equal(1, reader.DisposeCount);
			Assert.Equal(what != "not a read error" ? 1 : 0, first.DisposeCount);
		}

		[Fact]
		public void ReaderThatTheModuleUsesIsNotDisposedIfItIsLoadedAgain() {
			var reader = new DisposableReader();
			using (var module = LoadWithReader(reader)) {
				Assert.Throws<InvalidOperationException>(() => module.LoadPdb(reader));
				Assert.Equal(0, reader.DisposeCount);
			}
			Assert.Equal(1, reader.DisposeCount);
		}

		// Every row has a custom debug info
		sealed class InfoReader : SymbolReader {
			public int ReadCount;
			public override void Initialize(ModuleDef module) { }
			public override PdbFileKind PdbFileKind => PdbFileKind.PortablePDB;
			public override int UserEntryPoint => 0;
			public override IList<SymbolDocument> Documents => Array.Empty<SymbolDocument>();
			public override SymbolMethod? GetMethod(MethodDef method, int version) => new InfoMethod(this);
			public override void GetCustomDebugInfos(int token, GenericParamContext gpContext, IList<PdbCustomDebugInfo> result) => Add(result);

			void Add(IList<PdbCustomDebugInfo> result) {
				ReadCount++;
				result.Add(new PdbUnknownCustomDebugInfo(Guid.Empty, []));
			}

			sealed class InfoMethod(InfoReader reader) : SymbolMethod {
				public override int Token => 0;
				public override SymbolScope? RootScope => null;
				public override IList<SymbolSequencePoint> SequencePoints => Array.Empty<SymbolSequencePoint>();
				public override void GetCustomDebugInfos(MethodDef method, CilBody body, IList<PdbCustomDebugInfo> result) => reader.Add(result);
			}
		}

		// Fixed in this commit: LoadEverything() didn't read the custom debug infos
		[Fact]
		public void LoadEverythingReadsTheCustomDebugInfos() {
			var reader = new InfoReader();
			using var module = LoadWithReader(reader);
			module.LoadEverything();
			int count = reader.ReadCount;

			var objects = new List<IHasCustomDebugInformation> { module, module.Assembly! };
			objects.AddRange(module.GetAssemblyRefs());
			objects.AddRange(module.GetTypeRefs());
			objects.AddRange(module.GetMemberRefs());
			foreach (var type in module.GetTypes()) {
				objects.Add(type);
				objects.AddRange(type.Fields);
				objects.AddRange(type.Properties);
				objects.AddRange(type.Interfaces);
				objects.AddRange(type.GenericParameters);
				foreach (var method in type.Methods) {
					if (method.HasBody)
						objects.Add(method);
					objects.AddRange(method.ParamDefs);
				}
			}
			Assert.All(objects, a => Assert.Single(a.CustomDebugInfos));
			Assert.Equal(count, reader.ReadCount);
			Assert.True(count >= objects.Count);
		}

		// A scope can have custom debug info. It's written to a portable PDB and read again.
		[Fact]
		public void CustomDebugInfoOfAScopeIsRead() {
			var guid = new Guid("8D3D35CB-D5D0-4C8F-A3B0-9F3E6A5C1E27");
			CompiledAssembly written;
			using (var module = DebugInfoSource.Load()) {
				var scope = DebugInfoSource.GetRootScope(module, "Sum");
				Assert.Empty(scope.CustomDebugInfos);
				scope.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(guid, [1, 2, 3]));
				written = RoundTrip.WriteWithPortablePdb(module);
			}

			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				var cdi = Assert.IsType<PdbUnknownCustomDebugInfo>(Assert.Single(DebugInfoSource.GetRootScope(module, "Sum").CustomDebugInfos));
				Assert.Equal(guid, cdi.Guid);
				Assert.Equal(new byte[] { 1, 2, 3 }, cdi.Data);
			}
		}

		// The debug info of a method is read when it's needed. The method could've been removed, moved to another module or got
		// another rid before that: its token in the PDB is still the token it has in the file, and the tokens in its debug info are
		// tokens of its original module.
		[Theory]
		[InlineData("removed")]
		[InlineData("moved")]
		[InlineData("new rid")]
		public void DebugInfoOfAMethodThatWasChangedBeforeItIsRead(string what) {
			string[] expectedLines;
			using (var module = DebugInfoSource.Load())
				expectedLines = GetLines(GetMoveNext(module));
			Assert.NotEmpty(expectedLines);

			using (var module = DebugInfoSource.Load()) {
				var moveNext = GetMoveNext(module);
				var kickoffMethod = DebugInfoSource.GetMethod(module, "Async");
				switch (what) {
				case "removed":
					moveNext.DeclaringType!.Methods.Remove(moveNext);
					break;
				case "moved":
					var type = moveNext.DeclaringType!;
					type.DeclaringType!.NestedTypes.Remove(type);
					new ModuleDefUser("Other.dll").Types.Add(type);
					break;
				case "new rid":
					moveNext.Rid = 1;
					break;
				}

				Assert.Equal(expectedLines, GetLines(moveNext));
				var info = Assert.Single(System.Linq.Enumerable.OfType<PdbAsyncMethodCustomDebugInfo>(moveNext.CustomDebugInfos));
				Assert.Same(kickoffMethod, info.KickoffMethod);
				Assert.All(info.StepInfos, a => Assert.Same(moveNext, a.BreakpointMethod));
				Assert.NotEmpty(info.StepInfos);
			}

			static MethodDef GetMoveNext(ModuleDef module) =>
				System.Linq.Enumerable.Single(module.Find("Code", isReflectionName: true)!.NestedTypes, a => a.Name.StartsWith("<Async>")).FindMethod("MoveNext")!;
			static string[] GetLines(MethodDef method) =>
				[.. System.Linq.Enumerable.Select(method.Body!.GetSequencePoints(), a => $"{a.Key.Offset:X4} {a.Value.StartLine}")];
		}
	}
}
