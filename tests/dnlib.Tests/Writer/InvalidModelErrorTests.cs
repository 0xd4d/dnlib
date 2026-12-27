// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// The API accepts modules that can't be written as they are (a constant whose value doesn't have the
	/// constant's type, a loop of exported types, ...). The writer reports each of these as an error
	/// (a <see cref="ModuleWriterException"/> by default), and if the logger ignores the error, it still writes a
	/// file that can be read.
	/// </summary>
	public class InvalidModelErrorTests {
		readonly CreatedModule created = new();

		ICorLibTypes Types => created.Module.CorLibTypes;

		// A method body of a kind that the writer doesn't know
		sealed class UnknownMethodBody : dnlib.DotNet.Emit.MethodBody {
		}

		// Changes the module so that it can't be written
		void MakeInvalid(string what) {
			var module = created.Module;
			switch (what) {
			case "constant whose value is not of its type":
				created.AddField("Field", Types.Int32).Constant = new ConstantUser("text", ElementType.I4);
				break;
			case "constant of a type that can't be a constant":
				created.AddField("Field", Types.Object).Constant = new ConstantUser(1.5m, ElementType.Class);
				break;
			case "initial value that is smaller than the field": {
				var field = created.AddField("Field", Types.Int32);
				field.InitialValue = [1, 2, 3];
				field.Attributes |= FieldAttributes.HasFieldRVA;
				break;
			}
			case "initial value of a field without a signature": {
				var field = created.AddField("Field", Types.Int32);
				field.InitialValue = [1, 2, 3, 4];
				field.Attributes |= FieldAttributes.HasFieldRVA;
				field.FieldSig = null;
				break;
			}
			case "exported types that are nested in each other": {
				var first = new ExportedTypeUser(module, 0, "Ns", "First", TypeAttributes.NestedPublic, null);
				var second = new ExportedTypeUser(module, 0, "Ns", "Second", TypeAttributes.NestedPublic, first);
				first.Implementation = second;
				module.ExportedTypes.Add(first);
				break;
			}
			case "instruction with an operand that has no token":
				created.AddMethod("Method", new Instruction(OpCodes.Ldtoken, new object()), OpCodes.Pop.ToInstruction(), OpCodes.Ret.ToInstruction());
				break;
			case "instruction with a token of a row that isn't a type or a member":
				created.AddMethod("Method", new Instruction(OpCodes.Ldtoken, new InterfaceImplUser(Types.Object.TypeDefOrRef)), OpCodes.Pop.ToInstruction(), OpCodes.Ret.ToInstruction());
				break;
			case "type spec without a signature":
				created.AddMethod("Method", new Instruction(OpCodes.Ldtoken, new TypeSpecUser(null)), OpCodes.Pop.ToInstruction(), OpCodes.Ret.ToInstruction());
				break;
			case "constant without a value":
				created.AddField("Field", Types.Int32).Constant = new ConstantUser(null, ElementType.I4);
				break;
			case "method body of an unknown kind":
				created.AddMethod("Method").MethodBody = new UnknownMethodBody();
				break;
			case "method without a signature":
				created.AddMethod("Method", OpCodes.Ret.ToInstruction()).MethodSig = null;
				break;
			case "method with 65536 locals": {
				var body = created.AddMethod("Method", OpCodes.Ret.ToInstruction()).Body!;
				for (int i = 0; i < 0x10000; i++)
					body.Variables.Add(new Local(Types.Int32));
				break;
			}
			case "marshal type with an unknown native type":
				created.AddField("Field", Types.Int32).MarshalType = new MarshalType((NativeType)0x12345);
				break;
			case "custom marshaler without its values":
				created.AddField("Field", Types.Int32).MarshalType = new MarshalType(NativeType.CustomMarshaler);
				break;
			case "raw marshal blob without its data":
				created.AddField("Field", Types.Int32).MarshalType = new MarshalType(NativeType.RawBlob);
				break;
			case "safe array with a type name but no variant type":
				created.AddField("Field", Types.Int32).MarshalType = new SafeArrayMarshalType(VariantType.NotInitialized, created.Type);
				break;
			case "security attribute without a type": {
				var declSecurity = new DeclSecurityUser { Action = SecurityAction.Demand };
				declSecurity.SecurityAttributes.Add(new SecurityAttribute(null));
				created.Type.DeclSecurities.Add(declSecurity);
				break;
			}
			case "property whose getter is in no type": {
				var property = new PropertyDefUser("Property", PropertySig.CreateStatic(Types.Int32));
				property.GetMethod = new MethodDefUser("get_Property", MethodSig.CreateStatic(Types.Int32));
				created.Type.Properties.Add(property);
				break;
			}
			case "type references that are nested in each other": {
				// More than a few of them: the writer then finds the loop with a hash set
				var first = new TypeRefUser(module, "Ns", "Nested0");
				TypeRef last = first;
				for (int i = 1; i < 20; i++)
					last = new TypeRefUser(module, "Ns", "Nested" + i, last);
				first.ResolutionScope = last;
				created.AddField("Field", new ClassSig(first));
				break;
			}
			case "two type references that are nested in each other": {
				var first = new TypeRefUser(module, "Ns", "First");
				first.ResolutionScope = new TypeRefUser(module, "Ns", "Second", first);
				created.AddField("Field", new ClassSig(first));
				break;
			}
			case "type reference nested in a short loop of type references": {
				var first = new TypeRefUser(module, "Ns", "First");
				first.ResolutionScope = new TypeRefUser(module, "Ns", "Second", first);
				created.AddField("Field", new ClassSig(new TypeRefUser(module, "Ns", "Nested", first)));
				break;
			}
			case "type reference nested in a long loop of type references": {
				var first = new TypeRefUser(module, "Ns", "Loop0");
				TypeRef last = first;
				for (int i = 1; i < 20; i++)
					last = new TypeRefUser(module, "Ns", "Loop" + i, last);
				first.ResolutionScope = last;
				created.AddField("Field", new ClassSig(new TypeRefUser(module, "Ns", "Nested", first)));
				break;
			}
			case "type reference that is nested in itself": {
				var typeRef = new TypeRefUser(module, "Ns", "Nested");
				typeRef.ResolutionScope = typeRef;
				created.AddField("Field", new ClassSig(typeRef));
				break;
			}
			case "instruction without an opcode in a tiny body": {
				// No locals and no exception handlers, so the writer checks for localloc before it picks a tiny header
				var method = created.AddMethod("Method", OpCodes.Nop.ToInstruction(), OpCodes.Ret.ToInstruction());
				method.Body!.InitLocals = true;
				method.Body.Instructions[0].OpCode = null!;
				break;
			}
			default:
				throw new ArgumentException(what);
			}
		}

		[Theory]
		[InlineData("constant whose value is not of its type", "Constant value's type is the wrong type")]
		[InlineData("constant of a type that can't be a constant", "Invalid constant type")]
		[InlineData("initial value that is smaller than the field", "initial value is smaller than the size of the field type")]
		[InlineData("initial value of a field without a signature", "CallingConventionSig is invalid")]
		[InlineData("exported types that are nested in each other", "infinite Implementation loop")]
		[InlineData("instruction with an operand that has no token", "Invalid instruction operand")]
		[InlineData("instruction with a token of a row that isn't a type or a member", "Invalid IMDTokenProvider")]
		[InlineData("constant without a value", "Constant is null")]
		[InlineData("type spec without a signature", "TypeSig is invalid")]
		[InlineData("method body of an unknown kind", "Unsupported method body")]
		[InlineData("method without a signature", "CallingConventionSig is invalid")]
		[InlineData("method with 65536 locals", "Too many locals")]
		[InlineData("marshal type with an unknown native type", "Invalid MarshalType.NativeType")]
		[InlineData("custom marshaler without its values", "a custom marshaler must be a CustomMarshalType")]
		[InlineData("raw marshal blob without its data", "a raw blob must be a RawMarshalType")]
		[InlineData("safe array with a type name but no variant type", "is valid even though a previous field was invalid")]
		[InlineData("security attribute without a type", "SecurityAttribute attribute type is invalid")]
		[InlineData("property whose getter is in no type", "is not defined in this module")]
		[InlineData("type references that are nested in each other", "infinite ResolutionScope loop")]
		[InlineData("type reference that is nested in itself", "infinite ResolutionScope loop")]
		[InlineData("two type references that are nested in each other", "infinite ResolutionScope loop")]
		[InlineData("type reference nested in a short loop of type references", "infinite ResolutionScope loop")]
		[InlineData("type reference nested in a long loop of type references", "infinite ResolutionScope loop")]
		[InlineData("instruction without an opcode in a tiny body", "Instruction has no opcode")]
		public void ModuleThatCanNotBeWrittenAsItIsIsAnError(string what, string expectedError) {
			MakeInvalid(what);

			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains(expectedError, exception.Message, StringComparison.Ordinal);

			// With a logger that doesn't throw, a file is written and can be read
			var stream = new MemoryStream();
			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = DummyLogger.NoThrowInstance });
			using var module = ModuleDefMD.Load(stream.ToArray());
			var type = CreatedModule.GetType(module);
			Assert.Equal(created.Type.Fields.Count, type.Fields.Count);
			Assert.Equal(created.Type.Methods.Count, type.Methods.Count);
		}

		// Most lists of a module can't have null: adding it throws
		[Fact]
		public void NullCanNotBeAddedToTheListsOfAModule() {
			var module = created.Module;
			var method = created.AddMethod("Method", OpCodes.Ret.ToInstruction());
			var parameter = new GenericParamUser(0, GenericParamAttributes.NonVariant, "T");

			Assert.Throws<ArgumentNullException>(() => module.Types.Add(null!));
			Assert.Throws<ArgumentNullException>(() => created.Type.NestedTypes.Add(null!));
			Assert.Throws<ArgumentNullException>(() => created.Type.Fields.Add(null!));
			Assert.Throws<ArgumentNullException>(() => created.Type.Methods.Add(null!));
			Assert.Throws<ArgumentNullException>(() => created.Type.Events.Add(null!));
			Assert.Throws<ArgumentNullException>(() => created.Type.Properties.Add(null!));
			Assert.Throws<ArgumentNullException>(() => created.Type.GenericParameters.Add(null!));
			Assert.Throws<ArgumentNullException>(() => created.Type.CustomAttributes.Add(null!));
			Assert.Throws<ArgumentNullException>(() => created.Type.Fields.Insert(0, null!));
			Assert.Throws<ArgumentNullException>(() => method.ParamDefs.Add(null!));
			Assert.Throws<ArgumentNullException>(() => method.Body!.Variables.Add(null!));
			Assert.Throws<ArgumentNullException>(() => parameter.GenericParamConstraints.Add(null!));
			Assert.Throws<ArgumentNullException>(() => module.ExportedTypes.Add(null!));
			Assert.Throws<ArgumentNullException>(() => module.Resources.Add(null!));
		}

		// The other lists can have null. The writer reports an error or leaves the null out, it never throws
		// another exception (eg. a NullReferenceException), and with a logger that doesn't throw the file can be read.
		// Fixed in this commit: null in the list of exception handlers threw a NullReferenceException.
		[Theory]
		[InlineData("exception handler", "Exception handler is null")]
		[InlineData("method override", "MethodDefOrRef is invalid")]
		[InlineData("custom attribute argument", "Custom attribute arguments count != method sig arguments count")]
		[InlineData("instruction", null)]
		[InlineData("security declaration", null)]
		[InlineData("interface", null)]
		[InlineData("vtable", "VTable is null")]
		[InlineData("other method of a property", null)]
		public void NullInAListIsAnErrorOrIsLeftOut(string what, string? expectedError) {
			var module = created.Module;
			var method = created.AddMethod("Method", OpCodes.Nop.ToInstruction(), OpCodes.Ret.ToInstruction());
			switch (what) {
			case "exception handler": method.Body!.ExceptionHandlers.Add(null!); break;
			case "method override": method.Overrides.Add(new MethodOverride(null, null)); break;
			case "custom attribute argument": {
				var constructor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(Types.Void, Types.String), Types.GetTypeRef("System", "ObsoleteAttribute"));
				var attribute = new CustomAttribute(constructor);
				attribute.NamedArguments.Add(null!);
				created.Type.CustomAttributes.Add(attribute);
				break;
			}
			case "instruction": method.Body!.Instructions.Insert(0, null!); break;
			case "security declaration": created.Type.DeclSecurities.Add(null!); break;
			case "interface": created.Type.Interfaces.Add(null!); break;
			case "vtable":
				module.VTableFixups = new VTableFixups();
				module.VTableFixups.VTables.Add(null!);
				break;
			case "other method of a property": {
				var property = new PropertyDefUser("Property", PropertySig.CreateStatic(Types.Int32));
				created.Type.Properties.Add(property);
				property.OtherMethods.Add(null!);
				break;
			}
			default: throw new ArgumentException(what);
			}

			if (expectedError is null)
				created.Write();
			else
				Assert.Contains(expectedError, Assert.Throws<ModuleWriterException>(() => created.Write()).Message, StringComparison.Ordinal);

			var stream = new MemoryStream();
			module.Write(stream, new ModuleWriterOptions(module) { Logger = DummyLogger.NoThrowInstance });
			using var written = ModuleDefMD.Load(stream.ToArray());
			var writtenMethod = CreatedModule.GetType(written).FindMethod("Method")!;
			Assert.Equal(2, writtenMethod.Body!.Instructions.Count);
			Assert.Empty(writtenMethod.Body.ExceptionHandlers);
		}

		// A module where almost everything is missing: the writer reports the errors, and with a logger
		// that doesn't throw it still writes a file that dnlib reads
		[Fact]
		public void ModuleWithManyMissingPartsIsWrittenIfTheErrorsAreIgnored() {
			var module = dnlib.Tests.Model.ModuleWithMissingParts.Create();

			Assert.Throws<ModuleWriterException>(() => module.Write(new MemoryStream()));

			var errors = new System.Collections.Generic.List<string>();
			var logger = new ErrorCollector(errors);
			var stream = new MemoryStream();
			module.Write(stream, new ModuleWriterOptions(module) { Logger = logger, MetadataLogger = logger });
			Assert.True(errors.Count >= 5, string.Join("\n", errors));
			using var written = ModuleDefMD.Load(stream.ToArray());
			var type = written.Find("Ns.Type", isReflectionName: true)!;
			Assert.Equal(2, type.Fields.Count);
			Assert.Equal(3, type.Methods.Count);
			Assert.Equal(3, written.Resources.Count);
			written.LoadEverything();
		}

		// Fixed in this commit: a module without types (not even the global <Module> type) threw even if the logger
		// ignores errors, and with preserved tokens an ArgumentOutOfRangeException
		[Theory, InlineData(false), InlineData(true)]
		public void ModuleWithoutTypesIsAnError(bool preserveTokens) {
			using var module = ModuleDefMD.Load(created.Write());
			module.Types.Clear();
			ModuleWriterOptions CreateOptions(ILogger? logger) {
				var options = new ModuleWriterOptions(module) { Logger = logger };
				if (preserveTokens)
					options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
				return options;
			}

			var exception = Assert.Throws<ModuleWriterException>(() => module.Write(new MemoryStream(), CreateOptions(null)));
			Assert.Contains("Missing global <Module> type", exception.Message, StringComparison.Ordinal);

			var stream = new MemoryStream();
			module.Write(stream, CreateOptions(DummyLogger.NoThrowInstance));
			using var written = ModuleDefMD.Load(stream.ToArray());
			Assert.Empty(written.Types);
			Assert.Equal(module.Name, written.Name);
		}

		// An offset in #US has 24 bits (it's in a token). Fixed in this commit: more strings threw even if the logger
		// ignores errors. The error is reported once and the strings that don't fit are empty strings.
		[Fact]
		public void StringsThatDoNotFitInTheUSHeapAreAnError() {
			// Each string is 8 MB in the heap (UTF-16), so the 3rd string starts past 16 MB
			var strings = new[] { new string('a', 0x400000), new string('b', 0x400000), new string('c', 0x400000), "d" };
			var instructions = new System.Collections.Generic.List<Instruction>();
			foreach (var s in strings) {
				instructions.Add(OpCodes.Ldstr.ToInstruction(s));
				instructions.Add(OpCodes.Pop.ToInstruction());
			}
			instructions.Add(OpCodes.Ret.ToInstruction());
			created.AddMethod("Method", [.. instructions]);

			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains("#US heap is too big", exception.Message, StringComparison.Ordinal);

			var errors = new System.Collections.Generic.List<string>();
			var logger = new ErrorCollector(errors);
			var stream = new MemoryStream();
			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = logger, MetadataLogger = logger });
			Assert.Single(errors);
			using var module = ModuleDefMD.Load(stream.ToArray());
			var loaded = CreatedModule.GetType(module).FindMethod("Method")!.Body!.Instructions
					.Where(a => a.OpCode == OpCodes.Ldstr).Select(a => (string)a.Operand!).ToArray();
			Assert.Equal(new[] { strings[0], strings[1], string.Empty, string.Empty }, loaded);
		}

		// The CustomAttribute table is sorted when the tables are created. A new row that is first used after that
		// (eg. by the Windows PDB writer, or by a GetToken() call like here) can't get its custom attributes.
		// Fixed in this commit: it threw "Adding a row after it's been sorted" even if the logger ignores errors.
		[Fact]
		public void CustomAttributeOfARowThatIsAddedAfterTheTablesAreCreatedIsAnError() {
			var module = created.Module;
			var typeRef = new TypeRefUser(module, "Ns", "AddedLater", module.CorLibTypes.AssemblyRef);
			var constructor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(Types.Void), Types.GetTypeRef("System", "ObsoleteAttribute"));
			typeRef.CustomAttributes.Add(new CustomAttribute(constructor));
			MDToken token = default;
			ModuleWriterOptions CreateOptions(ILogger? logger) {
				var options = new ModuleWriterOptions(module) { Logger = logger, MetadataLogger = logger };
				options.WriterEvent += (s, e) => {
					if (e.Event == ModuleWriterEvent.MDEndCreateTables)
						token = e.Writer.Metadata.GetToken(typeRef);
				};
				return options;
			}

			var exception = Assert.Throws<ModuleWriterException>(() => module.Write(new MemoryStream(), CreateOptions(null)));
			Assert.Contains("Custom attribute System.ObsoleteAttribute of row 0x01", exception.Message, StringComparison.Ordinal);
			Assert.Contains("the CustomAttribute table has already been created", exception.Message, StringComparison.Ordinal);

			var errors = new System.Collections.Generic.List<string>();
			var stream = new MemoryStream();
			module.Write(stream, CreateOptions(new ErrorCollector(errors)));
			Assert.Single(errors);
			using var written = ModuleDefMD.Load(stream.ToArray());
			var writtenTypeRef = (TypeRef)written.ResolveToken(token)!;
			Assert.Equal("Ns.AddedLater", writtenTypeRef.FullName);
			Assert.Empty(writtenTypeRef.CustomAttributes);
		}

		// The writer that keeps the tokens of a module that was read from a file finds a loop of type references too
		[Fact]
		public void TypeReferencesNestedInEachOtherAreAnErrorWhenTheTokensArePreserved() {
			using var module = ModuleDefMD.Load(created.Write());
			var first = new TypeRefUser(module, "Ns", "First");
			first.ResolutionScope = new TypeRefUser(module, "Ns", "Second", first);
			var type = CreatedModule.GetType(module);
			type.Fields.Add(new FieldDefUser("Field", new FieldSig(new ClassSig(first)), FieldAttributes.Public | FieldAttributes.Static));
			var options = new ModuleWriterOptions(module);
			options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;

			var exception = Assert.Throws<ModuleWriterException>(() => module.Write(new MemoryStream(), options));
			Assert.Contains("infinite ResolutionScope loop", exception.Message, StringComparison.Ordinal);

			options.Logger = DummyLogger.NoThrowInstance;
			var stream = new MemoryStream();
			module.Write(stream, options);
			using var written = ModuleDefMD.Load(stream.ToArray());
			Assert.NotNull(CreatedModule.GetType(written).FindField("Field"));
		}

		sealed class ErrorCollector : ILogger {
			readonly System.Collections.Generic.List<string> errors;
			readonly LoggerEvent collectedEvent;
			public ErrorCollector(System.Collections.Generic.List<string> errors, LoggerEvent collectedEvent = LoggerEvent.Error) {
				this.errors = errors;
				this.collectedEvent = collectedEvent;
			}
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				if (loggerEvent == collectedEvent)
					errors.Add(string.Format(CultureInfo.InvariantCulture, format, args));
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent != collectedEvent;
		}

		// The first type is the global type, whatever its name is
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void AnotherTypeBeforeTheGlobalTypeIsAWarning(bool read) {
			using var readModule = created.WriteAndRead();
			ModuleDef module = read ? readModule : created.Module;
			module.GlobalType!.Name = "Renamed";
			module.Write(new MemoryStream());

			module.GlobalType.Name = "<Module>";
			var type = new TypeDefUser("Ns", "First", module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Insert(0, type);
			var warnings = new System.Collections.Generic.List<string>();
			module.Write(new MemoryStream(), new ModuleWriterOptions(module) { MetadataLogger = new ErrorCollector(warnings, LoggerEvent.Warning) });
			Assert.Contains("Ns.First", Assert.Single(warnings), StringComparison.Ordinal);

			module.Types.Remove(type);
			module.Types.Add(type);
			module.Write(new MemoryStream());
		}

		static string[] GetWarnings(ModuleDef module) {
			var logger = new WarningCollector();
			module.Write(new MemoryStream(), new ModuleWriterOptions(module) { Logger = logger, MetadataLogger = logger });
			return [.. logger.Warnings];
		}

		sealed class WarningCollector : ILogger {
			public readonly System.Collections.Generic.List<string> Warnings = [];
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				var message = string.Format(CultureInfo.InvariantCulture, format, args);
				Assert.True(loggerEvent != LoggerEvent.Error, message);
				if (loggerEvent == LoggerEvent.Warning)
					Warnings.Add(message);
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent > LoggerEvent.Warning;
		}

		// The runtime needs the flag to find the data. Setting one doesn't change the other.
		[Fact]
		public void AFlagWithoutItsDataAndDataWithoutItsFlagAreWarnings() {
			var type = created.Type;
			var field = created.AddField("Field", Types.Int32);
			var method = created.AddMethod("Method", OpCodes.Ret.ToInstruction());
			var param = new ParamDefUser("param", 1);
			method.MethodSig.Params.Add(Types.Int32);
			method.ParamDefs.Add(param);
			var pinvoke = created.AddMethod("PInvoke");
			pinvoke.Body = null;
			var property = new PropertyDefUser("Property", PropertySig.CreateStatic(Types.Int32));
			type.Properties.Add(property);
			Assert.Empty(GetWarnings(created.Module));

			var security = new DeclSecurityUser(SecurityAction.Demand, new[] { SecurityAttribute.CreateFromXml(created.Module, "<PermissionSet/>") });
			var changes = new (string flag, string data, Action<bool> setFlag, Action<bool> setData)[] {
				("HasSecurity", "DeclSecurities", a => type.HasSecurity = a, a => { type.DeclSecurities.Clear(); if (a) type.DeclSecurities.Add(security); }),
				("HasSecurity", "DeclSecurities", a => method.HasSecurity = a, a => { method.DeclSecurities.Clear(); if (a) method.DeclSecurities.Add(security); }),
				("HasFieldMarshal", "MarshalType", a => field.HasFieldMarshal = a, a => field.MarshalType = a ? new MarshalType(NativeType.I4) : null),
				("HasDefault", "Constant", a => field.HasDefault = a, a => field.Constant = a ? new ConstantUser(1) : null),
				("HasFieldRVA", "InitialValue", a => field.HasFieldRVA = a, a => field.InitialValue = a ? new byte[4] : null),
				("HasFieldMarshal", "MarshalType", a => param.HasFieldMarshal = a, a => param.MarshalType = a ? new MarshalType(NativeType.I4) : null),
				("HasDefault", "Constant", a => param.HasDefault = a, a => param.Constant = a ? new ConstantUser(1) : null),
				("PinvokeImpl", "ImplMap", a => pinvoke.IsPinvokeImpl = a, a => pinvoke.ImplMap = a ? new ImplMapUser(new ModuleRefUser(created.Module, "native.dll"), "PInvoke", PInvokeAttributes.CallConvWinapi) : null),
				("HasDefault", "Constant", a => property.HasDefault = a, a => property.Constant = a ? new ConstantUser(1) : null),
			};
			foreach (var (flag, data, setFlag, setData) in changes) {
				setData(true);
				Assert.Contains($"has {data} but not the {flag} flag", Assert.Single(GetWarnings(created.Module)), StringComparison.Ordinal);
				using (var read = created.WriteAndRead()) {
					// Not if the file was already like that
					Assert.Empty(GetWarnings(read));
				}
				setFlag(true);
				Assert.Empty(GetWarnings(created.Module));
				setData(false);
				if (flag is not "HasSecurity" and not "HasFieldRVA") {
					Assert.Contains($"has the {flag} flag but no {data}", Assert.Single(GetWarnings(created.Module)), StringComparison.Ordinal);
					using var read = created.WriteAndRead();
					Assert.Empty(GetWarnings(read));
				}
				setFlag(false);
			}
		}

		// CoreCLR can't load a type that was moved if its visibility wasn't changed too
		[Fact]
		public void AMovedTypeWithTheWrongVisibilityIsAWarning() {
			var type = new TypeDefUser("Ns", "Moved", Types.Object.TypeDefOrRef) { Visibility = TypeAttributes.Public };
			created.Module.Types.Add(type);
			Assert.Empty(GetWarnings(created.Module));

			created.Module.Types.Remove(type);
			created.Type.NestedTypes.Add(type);
			Assert.Contains("is nested", Assert.Single(GetWarnings(created.Module)), StringComparison.Ordinal);
			using (var read = created.WriteAndRead())
				Assert.Empty(GetWarnings(read));
			type.Visibility = TypeAttributes.NestedPublic;
			Assert.Empty(GetWarnings(created.Module));

			created.Type.NestedTypes.Remove(type);
			created.Module.Types.Add(type);
			Assert.Contains("is not nested", Assert.Single(GetWarnings(created.Module)), StringComparison.Ordinal);
		}

		// A field that was read had both
		[Fact]
		public void RemovingTheDataOfAReadMemberIsAWarning() {
			var field = created.AddField("Field", Types.Int32);
			field.HasFieldMarshal = true;
			field.MarshalType = new MarshalType(NativeType.I4);
			using var module = created.WriteAndRead();
			CreatedModule.GetType(module).FindField("Field")!.MarshalType = null;
			Assert.Contains("Ns.Type::Field", Assert.Single(GetWarnings(module)), StringComparison.Ordinal);
		}

		// The token of an instruction can be the row of a signature or of the assembly. A reader only returns
		// types and members, so the tokens are read from the method's code.
		[Fact]
		public void TokensOfASignatureAndOfTheAssemblyAreWritten() {
			var signature = new StandAloneSigUser(new LocalSig(Types.Int32));
			created.AddMethod("Method",
				new Instruction(OpCodes.Ldtoken, signature), OpCodes.Pop.ToInstruction(),
				new Instruction(OpCodes.Ldtoken, created.Module.Assembly), OpCodes.Pop.ToInstruction(),
				OpCodes.Ret.ToInstruction());

			using var module = created.WriteAndRead();
			var method = CreatedModule.GetType(module).FindMethod("Method")!;
			// A tiny header (1 byte), then ldtoken (0xD0) and its token
			var code = module.Metadata.PEImage.CreateReader(method.RVA);
			code.ReadByte();
			Assert.Equal(0xD0, code.ReadByte());
			Assert.Equal(Table.StandAloneSig, new MDToken(code.ReadUInt32()).Table);
			code.ReadByte();
			Assert.Equal(0xD0, code.ReadByte());
			Assert.Equal(new MDToken(Table.Assembly, 1), new MDToken(code.ReadUInt32()));
		}

		// The same resource object twice in the list of resources has one row
		[Fact]
		public void AResourceThatIsTwiceInTheListHasOneRow() {
			var embedded = new EmbeddedResource("Embedded", [1]);
			var inAssembly = new AssemblyLinkedResource("InAssembly", new AssemblyRefUser("Other"), ManifestResourceAttributes.Public);
			var file = new FileDefUser("data.bin", dnlib.DotNet.FileAttributes.ContainsNoMetadata, []);
			var inFile = new LinkedResource("InFile", file, ManifestResourceAttributes.Public);
			// Another resource in the same file
			var alsoInFile = new LinkedResource("AlsoInFile", file, ManifestResourceAttributes.Public);
			foreach (var resource in new Resource[] { embedded, inAssembly, inFile, alsoInFile, embedded, inAssembly, inFile })
				created.Module.Resources.Add(resource);

			using var module = created.WriteAndRead();
			Assert.Equal(4U, module.TablesStream.ManifestResourceTable.Rows);
			Assert.Equal(1U, module.TablesStream.FileTable.Rows);
		}
	}
}
