// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Pdb;
using dnlib.DotNet.Writer;
using dnlib.Tests.Pdb;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// The writer reads all method bodies. The module doesn't keep those that nobody has used, unless
	/// <see cref="ModuleWriterOptionsBase.FreeMethodBodies"/> is <c>false</c>.
	/// </summary>
	public class FreeMethodBodiesTests {
		static byte[] Write(ModuleDefMD module, bool native, bool? freeMethodBodies = null, Action<ModuleWriterOptionsBase>? initialize = null) {
			ModuleWriterOptionsBase options = native ? new NativeModuleWriterOptions(module, optimizeImageSize: true) : new ModuleWriterOptions(module);
			if (freeMethodBodies is bool value)
				options.FreeMethodBodies = value;
			else
				Assert.True(options.FreeMethodBodies);
			options.PEHeadersOptions.TimeDateStamp = 0x12345678;
			initialize?.Invoke(options);
			var stream = new MemoryStream();
			if (native)
				module.NativeWrite(stream, (NativeModuleWriterOptions)options);
			else
				module.Write(stream, (ModuleWriterOptions)options);
			return stream.ToArray();
		}

		static MethodDef[] GetMethods(ModuleDef module) => [.. module.GetTypes().SelectMany(a => a.Methods).Where(a => a.RVA != 0)];

		// It's read again by each call if the method doesn't have it
		static bool HasReadBody(MethodDef method) => method.GetMethodBodyWithoutKeepingIt() == method.GetMethodBodyWithoutKeepingIt();

		static string GetCode(MethodDef method) => string.Join("\n", method.Body!.Instructions.Select(a => a.ToString()));

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void OnlyUsedBodiesAreKept(bool native) {
			using var module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			var methods = GetMethods(module);
			Assert.True(methods.Length > 20);
			var changed = methods[0];
			changed.Body!.Instructions.Insert(0, OpCodes.Nop.ToInstruction());
			changed.Body.UpdateInstructionOffsets();
			var used = methods[1];
			var usedBody = used.Body;

			var image = Write(module, native);

			Assert.Equal(Code.Nop, changed.Body.Instructions[0].OpCode.Code);
			Assert.Same(usedBody, used.Body);
			Assert.True(HasReadBody(changed));
			Assert.True(HasReadBody(used));
			Assert.All(methods.Skip(2), a => Assert.False(HasReadBody(a)));

			// They can be read again
			using var original = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			var originalMethods = GetMethods(original);
			for (int i = 1; i < methods.Length; i++)
				Assert.Equal(GetCode(originalMethods[i]), GetCode(methods[i]));
			using var written = ModuleDefMD.Load(image);
			Assert.Equal(methods.Select(GetCode), GetMethods(written).Select(GetCode));
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void AllBodiesAreKeptIfItIsDisabled(bool native) {
			var module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			var methods = GetMethods(module);
			Write(module, native, freeMethodBodies: false);
			Assert.All(methods, a => Assert.True(HasReadBody(a)));
			module.Dispose();
			Assert.All(methods, a => Assert.NotEmpty(a.Body!.Instructions));
		}

		// The same file is written, also if the module is written again and if a body is changed between two writes
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void TheSameFileIsWritten(bool native) {
			using var module1 = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			using var module2 = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			var image = Write(module1, native, freeMethodBodies: true);
			Assert.Equal(image, Write(module2, native, freeMethodBodies: false));
			Assert.Equal(image, Write(module1, native, freeMethodBodies: true));

			foreach (var module in new[] { module1, module2 })
				GetMethods(module)[3].Body!.Instructions.Insert(0, OpCodes.Nop.ToInstruction());
			var changedImage = Write(module1, native, freeMethodBodies: true);
			Assert.NotEqual(image, changedImage);
			Assert.Equal(changedImage, Write(module2, native, freeMethodBodies: false));
		}

		// The PDB writer uses the bodies. If no PDB is written, a body that's read again has its debug info.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void BodiesOfAModuleWithAPdb(bool writePdb) {
			using var module = DebugInfoSource.Load();
			var methods = GetMethods(module);
			Write(module, native: false, initialize: options => {
				options.WritePdb = writePdb;
				options.PdbStream = new MemoryStream();
				options.PdbFileName = "written.pdb";
			});
			Assert.All(methods, a => Assert.Equal(writePdb, HasReadBody(a)));

			using var original = DebugInfoSource.Load();
			var originalMethods = GetMethods(original);
			int infos = 0;
			for (int i = 0; i < methods.Length; i++) {
				Assert.Equal(originalMethods[i].CustomDebugInfos.Select(a => a.GetType()), methods[i].CustomDebugInfos.Select(a => a.GetType()));
				infos += methods[i].CustomDebugInfos.Count;
				Assert.Equal(GetLines(originalMethods[i].Body!), GetLines(methods[i].Body!));
				Assert.Equal(originalMethods[i].Body!.PdbMethod?.Scope?.Variables.Count, methods[i].Body!.PdbMethod?.Scope?.Variables.Count);
			}
			Assert.NotEqual(0, infos);
			Assert.Contains(methods, a => GetLines(a.Body!).Any(b => b is not null));
		}

		static int?[] GetLines(CilBody body) => [.. body.Instructions.Select(a => body.GetSequencePoint(a)?.StartLine)];

		// An event handler can get the tokens of the operands until the file has been written, also if the bodies weren't used before
		[Theory]
		[InlineData(false, "WriterEvent")]
		[InlineData(true, "WriterEvent")]
		[InlineData(false, "MetadataHeapsAdded")]
		[InlineData(true, "MetadataHeapsAdded")]
		[InlineData(false, "MetadataHeapsAdded and PreserveHeapOrder")]
		public void AnEventHandlerCanGetTheTokensOfTheOperands(bool native, string eventName) {
			using var module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			var methods = GetMethods(module);
			int count = 0;
			void GetTokens(Metadata metadata) {
				foreach (var operand in methods.SelectMany(a => a.Body!.Instructions).Select(a => a.Operand)) {
					if (operand is MemberRef or TypeSpec or MethodSpec) {
						Assert.NotEqual(0U, metadata.GetToken(operand).Rid);
						count++;
					}
				}
			}
			Write(module, native, initialize: options => {
				if (eventName == "WriterEvent") {
					options.WriterEvent += (sender, e) => {
						if (e.Event == ModuleWriterEvent.BeginWriteChunks)
							GetTokens(e.Writer.Metadata);
					};
				}
				else {
					if (eventName != "MetadataHeapsAdded")
						options.MetadataOptions.PreserveHeapOrder(module, addCustomHeaps: true);
					options.MetadataOptions.MetadataHeapsAdded += (sender, e) => GetTokens(e.Metadata);
				}
			});
			Assert.True(count > 20);
			Assert.All(methods, a => Assert.True(HasReadBody(a)));
		}

		// PreserveHeapOrder() adds a MetadataHeapsAdded handler, but it only sorts the heaps. A handler that was removed isn't used.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void TheBodiesAreNotKeptIfTheOrderOfTheHeapsIsPreserved(bool native) {
			using var module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			Write(module, native, initialize: options => {
				options.MetadataOptions.PreserveHeapOrder(module, addCustomHeaps: true);
				options.MetadataOptions.PreserveHeapOrder(module, addCustomHeaps: false);
				static void OnHeapsAdded(object? sender, MetadataHeapsAddedEventArgs e) { }
				options.MetadataOptions.MetadataHeapsAdded += OnHeapsAdded;
				options.MetadataOptions.MetadataHeapsAdded -= OnHeapsAdded;
			});
			Assert.All(GetMethods(module), a => Assert.False(HasReadBody(a)));
		}

		// The bodies of created methods can't be read again
		[Fact]
		public void BodiesOfCreatedMethodsAreKept() {
			var created = new CreatedModule();
			var method = created.AddMethod("Method", OpCodes.Ret.ToInstruction());
			var body = method.Body;
			for (int i = 0; i < 2; i++) {
				using var written = created.WriteAndRead();
				Assert.Same(body, method.Body);
				Assert.Single(CreatedModule.GetType(written).FindMethod("Method")!.Body!.Instructions);
			}
		}
	}
}
