// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// If the members must keep their tokens (<see cref="MetadataFlags.PreserveRids"/>) and some members were
	/// removed, their rows can't be removed: the rows after them would get other numbers. The writer keeps the
	/// rows as unused members of a new type at the end of the TypeDef table, and writes pointer tables
	/// (FieldPtr, MethodPtr etc) so the other members are still found.
	/// </summary>
	public class DeletedMemberTokenTests {
		const string Source = @"
using System;

public class Program {
	public static int UnusedField;
	public static int UsedField = 5;
	public static void UnusedMethod(int firstUnusedParameter, int secondUnusedParameter) { }
	public static int UnusedProperty { get; set; }
	public static event Action UnusedEvent;

	public static int Main() {
		var after = new After { AfterField = UsedField, AfterProperty = 2 };
		after.AfterEvent += () => { };
		return after.AfterMethod(-7);
	}
}

public class After {
	public int AfterField;
	public int AfterProperty { get; set; }
	public event Action AfterEvent;
	public int AfterMethod(int value) { return AfterField + AfterProperty + value; }
}
";

		static readonly Lazy<byte[]> original = new(() =>
			CSharpCompiler.Compile(Source, new CSharpCompilerOptions { OutputKind = Microsoft.CodeAnalysis.OutputKind.ConsoleApplication }).Image);

		// Removes every member of Program whose name has "Unused" (with the accessors of the property and
		// the event) and writes the module
		static byte[] WriteWithoutTheUnusedMembers(MetadataFlags flags) {
			using var module = ModuleDefMD.Load(original.Value);
			var program = module.Find("Program", isReflectionName: true)!;
			RemoveUnused(program.Fields);
			RemoveUnused(program.Methods);
			RemoveUnused(program.Properties);
			RemoveUnused(program.Events);

			var options = new ModuleWriterOptions(module);
			options.MetadataOptions.Flags |= flags;
			var stream = new MemoryStream();
			module.Write(stream, options);
			return stream.ToArray();
		}

		static void RemoveUnused<T>(IList<T> members) where T : IFullName {
			for (int i = members.Count - 1; i >= 0; i--) {
				if (members[i].Name.Contains("Unused"))
					members.RemoveAt(i);
			}
		}

		// The tokens of the fields, methods, parameters, properties and events of a type. The key is the kind
		// of member and its name, eg. "FieldDef AfterField".
		static Dictionary<string, MDToken> GetMemberTokens(ModuleDef module, string typeName) {
			var type = module.Find(typeName, isReflectionName: true)!;
			var members = type.Fields.Cast<IMemberDef>().Concat(type.Methods).Concat(type.Properties).Concat(type.Events);
			var tokens = members.ToDictionary(a => a.MDToken.Table + " " + a.Name, a => a.MDToken);
			foreach (var method in type.Methods) {
				foreach (var parameter in method.ParamDefs)
					tokens.Add($"Param {method.Name}.{parameter.Name}", parameter.MDToken);
			}
			return tokens;
		}

		static int CountUnused(ModuleDef module, Table table) =>
			GetMemberTokens(module, "Program").Keys.Count(name => name.StartsWith(table + " ", StringComparison.Ordinal) && name.Contains("Unused"));

		static void RunUnlessMono(byte[] image) {
			// Mono doesn't load metadata with pointer tables
			if (!TestRuntime.IsMono)
				Assert.Equal(0, AssemblyRunner.RunEntryPoint(image));
		}

		// Fixed in this commit: a new or moved field was written at its position with a FieldPtr table. The CLR can't load a type
		// with an explicit layout if the tokens of its fields aren't sorted ("field 'X' was not given an explicit offset").
		[Theory]
		[InlineData("new field")]
		[InlineData("moved field")]
		public void FieldsOfATypeWithAnExplicitLayoutAreSortedByToken(string change) {
			const string source = @"
using System.Runtime.InteropServices;
[StructLayout(LayoutKind.Explicit)]
public struct Union {
	[FieldOffset(0)] public int First;
	[FieldOffset(4)] public int Second;
	[FieldOffset(0)] public long Both;
}
public class Other {
	public int OtherField;
}
public static class Program {
	public static int Main() {
		var union = new Union { First = 1, Second = 2 };
		return union.Both == 0x0000000200000001 ? 0 : 1;
	}
}
";
			var image = CSharpCompiler.Compile(source, new CSharpCompilerOptions { OutputKind = Microsoft.CodeAnalysis.OutputKind.ConsoleApplication }).Image;
			using var module = ModuleDefMD.Load(image);
			var fields = module.Find("Union", isReflectionName: true)!.Fields;
			if (change == "new field")
				fields.Insert(0, new FieldDefUser("New", new FieldSig(module.CorLibTypes.Int32), FieldAttributes.Public) { FieldOffset = 8 });
			else {
				var field = fields[2];
				fields.RemoveAt(2);
				fields.Insert(0, field);
			}
			var options = new ModuleWriterOptions(module);
			options.MetadataOptions.Flags |= MetadataFlags.PreserveRids;
			var stream = new MemoryStream();
			module.Write(stream, options);
			using (var written = ModuleDefMD.Load(stream.ToArray())) {
				var tokens = written.Find("Union", isReflectionName: true)!.Fields.Select(a => a.MDToken.Raw).ToArray();
				Assert.Equal(fields.Count, tokens.Length);
				Assert.Equal(tokens.OrderBy(a => a), tokens);
			}
			RunUnlessMono(stream.ToArray());
		}

		[Fact]
		public void OriginalRuns() {
			Assert.Equal(0, AssemblyRunner.RunEntryPoint(original.Value));
			using var module = ModuleDefMD.Load(original.Value);
			Assert.Contains("Field UnusedField", GetMemberTokens(module, "Program").Keys);
		}

		[Fact]
		public void MembersAfterTheRemovedOnesKeepTheirTokens() {
			var written = WriteWithoutTheUnusedMembers(MetadataFlags.PreserveRids);

			using (var originalModule = ModuleDefMD.Load(original.Value))
			using (var module = ModuleDefMD.Load(written)) {
				Assert.Equal(GetMemberTokens(originalModule, "After"), GetMemberTokens(module, "After"));

				var programMembers = GetMemberTokens(module, "Program");
				Assert.DoesNotContain(programMembers.Keys, name => name.Contains("Unused"));
				var originalProgramMembers = GetMemberTokens(originalModule, "Program");
				Assert.All(programMembers, member => Assert.Equal(originalProgramMembers[member.Key], member.Value));
			}
			RunUnlessMono(written);
		}

		[Fact]
		public void RowsOfTheRemovedMembersBelongToANewLastType() {
			var written = WriteWithoutTheUnusedMembers(MetadataFlags.PreserveRids);

			using var originalModule = ModuleDefMD.Load(original.Value);
			using var module = ModuleDefMD.Load(written);
			Assert.False(module.Metadata.IsCompressed);
			foreach (var table in new[] { Table.Field, Table.Param, Table.Property, Table.Event })
				Assert.Equal(originalModule.TablesStream.Get(table)!.Rows, module.TablesStream.Get(table)!.Rows);
			// An unused parameter row gets a new method
			Assert.True(module.TablesStream.MethodTable.Rows >= originalModule.TablesStream.MethodTable.Rows);
			Assert.Equal(originalModule.TablesStream.TypeDefTable.Rows + 1, module.TablesStream.TypeDefTable.Rows);

			var lastType = module.Types.Last();
			Assert.DoesNotContain(originalModule.Types, type => type.Name == lastType.Name);
			// The field, and the fields that the compiler created for the property and the event
			Assert.Equal(3, CountUnused(originalModule, Table.Field));
			Assert.Equal(3, lastType.Fields.Count);
			Assert.Single(lastType.Properties);
			Assert.Single(lastType.Events);
			Assert.True(lastType.Methods.Count >= CountUnused(originalModule, Table.Method));
		}

		// Without the flag, the rows are removed and the members after them get other tokens
		[Fact]
		public void RowsAreRemovedIfTheTokensAreNotPreserved() {
			var written = WriteWithoutTheUnusedMembers(0);

			using (var originalModule = ModuleDefMD.Load(original.Value))
			using (var module = ModuleDefMD.Load(written)) {
				Assert.True(module.Metadata.IsCompressed);
				Assert.Equal(originalModule.TablesStream.FieldTable.Rows - 3, module.TablesStream.FieldTable.Rows);
				Assert.Equal(originalModule.TablesStream.TypeDefTable.Rows, module.TablesStream.TypeDefTable.Rows);
				Assert.NotEqual(GetMemberTokens(originalModule, "After"), GetMemberTokens(module, "After"));
			}
			Assert.Equal(0, AssemblyRunner.RunEntryPoint(written));
		}

		// A member that was removed but that an instruction still uses has no row: that's an error, with and without
		// the option that keeps the tokens. (An instruction can't use a parameter, an event or a property in a valid
		// method, but the API allows it.)
		[Theory]
		[InlineData("type", 0)]
		[InlineData("field", 0)]
		[InlineData("method", 0)]
		[InlineData("parameter", 0)]
		[InlineData("event", 0)]
		[InlineData("property", 0)]
		[InlineData("type", MetadataFlags.PreserveAll)]
		[InlineData("field", MetadataFlags.PreserveAll)]
		[InlineData("method", MetadataFlags.PreserveAll)]
		[InlineData("parameter", MetadataFlags.PreserveAll)]
		[InlineData("event", MetadataFlags.PreserveAll)]
		[InlineData("property", MetadataFlags.PreserveAll)]
		public void ARemovedMemberThatIsStillUsedIsAnError(string what, MetadataFlags flags) {
			using var module = ModuleDefMD.Load(original.Value);
			var after = module.Find("After", isReflectionName: true)!;
			var main = module.Find("Program", isReflectionName: true)!.FindMethod("Main")!;
			var afterMethod = after.FindMethod("AfterMethod")!;
			IMDTokenProvider removed;
			switch (what) {
			case "type": removed = after; module.Types.Remove(after); break;
			case "field": removed = after.Fields[0]; after.Fields.RemoveAt(0); break;
			case "method": removed = afterMethod; after.Methods.Remove(afterMethod); break;
			case "parameter": removed = afterMethod.ParamDefs[0]; afterMethod.ParamDefs.RemoveAt(0); break;
			case "event": removed = after.Events[0]; after.Events.RemoveAt(0); break;
			case "property": removed = after.Properties[0]; after.Properties.RemoveAt(0); break;
			default: throw new ArgumentException(what);
			}
			main.Body!.Instructions.Insert(0, OpCodes.Pop.ToInstruction());
			main.Body.Instructions.Insert(0, new Instruction(OpCodes.Ldtoken, removed));

			var options = new ModuleWriterOptions(module);
			options.MetadataOptions.Flags |= flags;
			var exception = Assert.Throws<ModuleWriterException>(() => module.Write(new MemoryStream(), options));

			Assert.Contains("is not defined in this module", exception.Message, StringComparison.Ordinal);
		}

		sealed class WarningLogger : ILogger {
			public readonly List<string> Warnings = [];
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				var message = string.Format(System.Globalization.CultureInfo.InvariantCulture, format, args);
				Assert.True(loggerEvent != LoggerEvent.Error, message);
				if (loggerEvent == LoggerEvent.Warning)
					Warnings.Add(message);
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent > LoggerEvent.Warning;
		}

		// A type is removed together with the only method that uses it. The method's MemberRef, StandAloneSig, TypeSpec
		// and MethodSpec rows are kept (their rids are preserved), but they can't mention the type anymore.
		[Fact]
		public void RowsThatOnlyRemovedCodeUsedAreEmpty() {
			const string source = @"
using System.Collections.Generic;
public class Removed { public static void Generic<T>() { } }
public class Program {
	public static void User() {
		var list = new List<Removed>();
		foreach (var removed in list)
			Removed.Generic<Removed>();
	}
	public static int Kept() {
		var list = new List<string>();
		foreach (var s in list)
			return s.Length;
		return list.Count;
	}
}";
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile(source).Image);
			var program = module.Find("Program", isReflectionName: true)!;
			var tables = new[] { Table.MemberRef, Table.StandAloneSig, Table.TypeSpec, Table.MethodSpec };
			var rows = tables.Select(a => module.TablesStream.Get(a)!.Rows).ToArray();
			module.Types.Remove(module.Find("Removed", isReflectionName: true)!);
			program.Methods.Remove(program.FindMethod("User")!);

			var logger = new WarningLogger();
			var stream = new MemoryStream();
			module.Write(stream, new ModuleWriterOptions(module) { MetadataOptions = { Flags = MetadataFlags.PreserveRids }, Logger = logger, MetadataLogger = logger });
			using var written = ModuleDefMD.Load(stream.ToArray());

			Assert.Equal(rows, tables.Select(a => written.TablesStream.Get(a)!.Rows));
			Assert.All(tables, a => Assert.Contains(logger.Warnings, b => b.Contains("(" + a + ") isn't used", StringComparison.Ordinal)));
			Assert.All(logger.Warnings, a => Assert.DoesNotContain("..", a, StringComparison.Ordinal));
			// The other rows have their rids, and the kept method still uses them
			Assert.All(module.GetMemberRefs().Where(a => !a.DeclaringType!.FullName.Contains("Removed")), a => Assert.Equal(a.FullName, written.ResolveMemberRef(a.Rid)!.FullName));
			Assert.Equal(program.FindMethod("Kept")!.Body!.Instructions.Select(a => a.ToString()),
				written.Find("Program", isReflectionName: true)!.FindMethod("Kept")!.Body!.Instructions.Select(a => a.ToString()));

			// It's an error if something uses the row
			var body = program.FindMethod("Kept")!.Body!;
			var memberRef = module.GetMemberRefs().First(a => a.DeclaringType!.FullName.Contains("Removed"));
			foreach (var flags in new[] { MetadataFlags.PreserveRids, MetadataFlags.PreserveMemberRefRids, MetadataFlags.PreserveMethodSpecRids }) {
				foreach (var operand in new IMDTokenProvider[] { memberRef, (TypeSpec)memberRef.Class!, module.ResolveMethodSpec(1)! }) {
					body.Instructions.Insert(0, OpCodes.Pop.ToInstruction());
					body.Instructions.Insert(0, new Instruction(OpCodes.Ldtoken, operand));
					var exception = Assert.Throws<ModuleWriterException>(() => module.Write(new MemoryStream(), new ModuleWriterOptions(module) { MetadataOptions = { Flags = flags } }));
					Assert.Contains("was removed that is still referenced", exception.Message, StringComparison.Ordinal);
					body.Instructions.RemoveAt(0);
					body.Instructions.RemoveAt(0);
				}
			}
		}

		// Each instruction in a generic method has its own instance of a MemberRef, TypeSpec or MethodSpec row with a generic
		// parameter. If the original row can't be written, an instance that was changed can be written to it.
		[Theory]
		[InlineData(1)]
		[InlineData(2)]
		public void AnEmptyRowIsUsedIfAnotherInstanceOfItIsValid(int uses) {
			const string source = @"
public class Removed { }
public class G<T> {
	public static void F(Removed value) { }
	public static void F(string value) { }
}
public class Program<T> {
	public static void User() {
		G<T>.F((Removed)null);
		G<T>.F((Removed)null);
	}
}";
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile(source).Image);
			var removed = module.Find("Removed", isReflectionName: true)!;
			var type = module.Find("G`1", isReflectionName: true)!;
			type.Methods.Remove(type.Methods.First(a => a.MethodSig.Params.Count == 1 && a.MethodSig.Params[0].TypeName == "Removed"));
			module.Types.Remove(removed);
			var body = module.Find("Program`1", isReflectionName: true)!.FindMethod("User")!.Body!;
			var calls = body.Instructions.Where(a => a.OpCode == OpCodes.Call).ToArray();
			Assert.Equal(2, calls.Length);
			var memberRef = (MemberRef)calls[0].Operand!;
			uint rid = memberRef.Rid;
			Assert.NotSame(memberRef, calls[1].Operand);
			memberRef.MethodSig!.Params[0] = module.CorLibTypes.String;
			calls[1].Operand = memberRef;
			if (uses == 1) {
				body.Instructions.Remove(calls[1]);
				body.Instructions.RemoveAt(body.Instructions.IndexOf(calls[0]) + 1);
			}

			foreach (var nativeWrite in new[] { false, true }) {
				var logger = new WarningLogger();
				var stream = new MemoryStream();
				if (nativeWrite)
					module.NativeWrite(stream, new NativeModuleWriterOptions(module, optimizeImageSize: true) { MetadataOptions = { Flags = MetadataFlags.PreserveAll }, Logger = logger, MetadataLogger = logger });
				else
					module.Write(stream, new ModuleWriterOptions(module) { MetadataOptions = { Flags = MetadataFlags.PreserveAll }, Logger = logger, MetadataLogger = logger });
				Assert.Empty(logger.Warnings);
				using var written = ModuleDefMD.Load(stream.ToArray());
				var writtenCalls = written.Find("Program`1", isReflectionName: true)!.FindMethod("User")!.Body!.Instructions.Where(a => a.OpCode == OpCodes.Call).ToArray();
				Assert.Equal(uses, writtenCalls.Length);
				Assert.All(writtenCalls, a => {
					Assert.Equal(rid, ((MemberRef)a.Operand!).Rid);
					Assert.Equal("System.Void G`1<T>::F(System.String)", ((MemberRef)a.Operand).FullName);
				});
			}

			// It's still an error if an instance that can't be written is used too
			body.Instructions.Insert(0, OpCodes.Pop.ToInstruction());
			body.Instructions.Insert(0, new Instruction(OpCodes.Ldtoken, module.ResolveMemberRef(rid)));
			var exception = Assert.Throws<ModuleWriterException>(() => module.Write(new MemoryStream(), new ModuleWriterOptions(module) { MetadataOptions = { Flags = MetadataFlags.PreserveAll } }));
			Assert.Contains("was removed that is still referenced", exception.Message, StringComparison.Ordinal);
		}
	}
}
