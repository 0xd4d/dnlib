// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// <see cref="MetadataFlags.PreserveStandAloneSigRids"/>: a <c>calli</c> signature keeps the row of the
	/// <c>StandAloneSig</c> table it was read from (<see cref="CallingConventionSig.OriginalToken"/>) if the
	/// signature is the same; a row that nothing uses is kept too.
	/// </summary>
	public class PreservedStandAloneSigTests {
		// Each method has a calli signature row (and maybe a locals row)
		const string Source = @"
public static unsafe class C {
	public static T Generic<T>(delegate*<T, T> f, T x) => f(x);
	public static int NotGeneric(delegate*<int, int> f) => f(1);
}";

		sealed class RecordingLogger : ILogger {
			public readonly List<string> Warnings = new List<string>();

			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				if (loggerEvent == LoggerEvent.Error)
					throw new ModuleWriterException(string.Format(CultureInfo.InvariantCulture, format, args));
				if (loggerEvent == LoggerEvent.Warning)
					Warnings.Add(string.Format(CultureInfo.InvariantCulture, format, args));
			}

			public bool IgnoresEvent(LoggerEvent loggerEvent) => false;
		}

		static ModuleDefMD Load(out uint genericSigToken, out uint notGenericSigToken) {
			var module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image);
			genericSigToken = CalliToken(GetMethod(module, "Generic"));
			notGenericSigToken = CalliToken(GetMethod(module, "NotGeneric"));
			Assert.NotEqual(genericSigToken, notGenericSigToken);
			return module;
		}

		static uint NewRowToken(ModuleDefMD module) => 0x11000000 + module.TablesStream.StandAloneSigTable.Rows + 1;

		static MethodDef GetMethod(ModuleDef module, string name) => module.Find("C", false)!.FindMethod(name)!;

		static ModuleDefMD WritePreservingTokens(ModuleDefMD module, RecordingLogger? logger = null) {
			var options = new ModuleWriterOptions(module) { Logger = logger };
			options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
			var stream = new MemoryStream();
			module.Write(stream, options);
			return ModuleDefMD.Load(stream.ToArray());
		}

		static uint CalliToken(MethodDef method) =>
			((MethodSig)method.Body!.Instructions.Single(a => a.OpCode.Code == Code.Calli).Operand!).OriginalToken;

		// A row that no calli uses anymore is still written at its rid
		[Fact]
		public void ARowThatIsNotUsedIsKept() {
			using var module = Load(out uint genericSigToken, out uint notGenericSigToken);
			var body = GetMethod(module, "NotGeneric").Body!;
			body.Instructions.Clear();
			body.Instructions.Add(OpCodes.Ldc_I4_0.ToInstruction());
			body.Instructions.Add(OpCodes.Ret.ToInstruction());

			uint rows = module.TablesStream.StandAloneSigTable.Rows;
			using var written = WritePreservingTokens(module);
			Assert.Equal(rows, written.TablesStream.StandAloneSigTable.Rows);
			var sig = Assert.IsType<MethodSig>(written.ResolveStandAloneSig(notGenericSigToken & 0xFFFFFF)!.Signature);
			Assert.Equal("System.Int32 (System.Int32)", sig.ToString());
		}

		// A calli whose signature says it's from the row of NotGeneric's calli but isn't its signature (that
		// calli already used the row) gets a new row, with a warning
		[Fact]
		public void ACalliWithAnotherSignatureThanItsOriginalRowGetsANewRow() {
			using var module = Load(out uint genericSigToken, out uint notGenericSigToken);
			var types = module.CorLibTypes;
			var other = new MethodDefUser("Other", MethodSig.CreateStatic(types.Void), MethodAttributes.Public | MethodAttributes.Static);
			other.Body = new CilBody();
			var otherSig = MethodSig.CreateStatic(types.Int32, types.String);
			otherSig.OriginalToken = notGenericSigToken;
			uint newToken = NewRowToken(module);
			other.Body.Instructions.Add(OpCodes.Ldstr.ToInstruction("a"));
			other.Body.Instructions.Add(OpCodes.Ldnull.ToInstruction());
			other.Body.Instructions.Add(new Instruction(OpCodes.Calli, otherSig));
			other.Body.Instructions.Add(OpCodes.Pop.ToInstruction());
			other.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
			module.Find("C", false)!.Methods.Add(other);

			var logger = new RecordingLogger();
			using var written = WritePreservingTokens(module, logger);
			Assert.Equal(notGenericSigToken, CalliToken(GetMethod(written, "NotGeneric")));
			Assert.Equal(newToken, CalliToken(GetMethod(written, "Other")));
			Assert.Equal("System.Int32 (System.String)", written.ResolveStandAloneSig(newToken & 0xFFFFFF)!.Signature.ToString());
			Assert.Contains(logger.Warnings, a => a.StartsWith($"Could not preserve StandAloneSig token 0x{notGenericSigToken:X8}", StringComparison.Ordinal));
		}

		// The StandAloneSig row itself can be an operand (ldtoken, it's only seen in obfuscated code). If it's
		// written before the calli that uses the same row, the calli gets a new row with the same signature.
		[Fact]
		public void ACalliAfterItsRowWasUsedAsAnOperandGetsANewRow() {
			using var module = Load(out uint genericSigToken, out uint notGenericSigToken);
			var body = GetMethod(module, "NotGeneric").Body!;
			body.Instructions.Insert(0, new Instruction(OpCodes.Ldtoken, module.ResolveStandAloneSig(notGenericSigToken & 0xFFFFFF)));
			uint newToken = NewRowToken(module);
			body.Instructions.Insert(1, OpCodes.Pop.ToInstruction());

			var logger = new RecordingLogger();
			using var written = WritePreservingTokens(module, logger);
			Assert.Equal(newToken, CalliToken(GetMethod(written, "NotGeneric")));
			Assert.Equal(written.ResolveStandAloneSig(notGenericSigToken & 0xFFFFFF)!.Signature.ToString(), written.ResolveStandAloneSig(newToken & 0xFFFFFF)!.Signature.ToString());
			Assert.Contains(logger.Warnings, a => a.StartsWith($"StandAloneSig 0x{notGenericSigToken:X8} already exists", StringComparison.Ordinal));
		}

		// A field signature can be an operand too: it gets a new StandAloneSig row
		[Fact]
		public void AFieldSignatureOperandGetsANewRow() {
			using var module = Load(out _, out _);
			var body = GetMethod(module, "NotGeneric").Body!;
			body.Instructions.Insert(0, new Instruction(OpCodes.Ldtoken, new FieldSig(module.CorLibTypes.String)));
			body.Instructions.Insert(1, OpCodes.Pop.ToInstruction());
			uint newToken = NewRowToken(module);

			using var written = WritePreservingTokens(module);
			var ldtoken = GetMethod(written, "NotGeneric").Body!.Instructions[0];
			Assert.Equal(Code.Ldtoken, ldtoken.OpCode.Code);
			var row = written.ResolveStandAloneSig(newToken & 0xFFFFFF)!;
			Assert.Equal("System.String", Assert.IsType<FieldSig>(row.Signature).Type.FullName);
		}

		// A row with generic parameters is read as a new instance for each generic context. A calli can share
		// the row that was written for another instance if the signature is the same.
		[Fact]
		public void ACalliSharesTheRowOfAnotherInstanceOfTheSameGenericRow() {
			using var module = Load(out uint genericSigToken, out uint notGenericSigToken);
			var method = GetMethod(module, "Generic");
			uint genericRid = genericSigToken & 0xFFFFFF;
			var instance = module.ResolveStandAloneSig(genericRid, new GenericParamContext(method));
			Assert.NotSame(module.ResolveStandAloneSig(genericRid), instance);
			uint rows = module.TablesStream.StandAloneSigTable.Rows;
			method.Body!.Instructions.Insert(0, new Instruction(OpCodes.Ldtoken, instance));
			method.Body.Instructions.Insert(1, OpCodes.Pop.ToInstruction());

			var logger = new RecordingLogger();
			using var written = WritePreservingTokens(module, logger);
			Assert.Equal(rows, written.TablesStream.StandAloneSigTable.Rows);
			Assert.Equal(genericSigToken, CalliToken(GetMethod(written, "Generic")));
			Assert.Empty(logger.Warnings);
		}
	}
}
