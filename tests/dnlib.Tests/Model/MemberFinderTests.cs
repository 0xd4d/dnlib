// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// <see cref="MemberFinder"/> starts at a module and collects everything it can reach: the definitions,
	/// and the references and signatures they use (base types, member types, method bodies, custom attributes)
	/// </summary>
	public class MemberFinderTests {
		static readonly ModuleDefMD module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
		static readonly MemberFinder finder = new MemberFinder().FindAll(module);

		static void AssertSameItems<T>(IEnumerable<T> expected, Dictionary<T, bool> actual) where T : class {
			var expectedSet = new HashSet<T>(expected);
			Assert.NotEmpty(expectedSet);
			var missing = expectedSet.Where(a => !actual.ContainsKey(a)).ToList();
			Assert.True(missing.Count == 0, $"Not found: {string.Join(", ", missing.Take(5))}");
			var extra = actual.Keys.Where(a => !expectedSet.Contains(a)).ToList();
			Assert.True(extra.Count == 0, $"Found but not in the module: {string.Join(", ", extra.Take(5))}");
		}

		static IEnumerable<TypeDef> AllTypes => module.GetTypes();

		[Fact]
		public void AllDefinitionsAreFound() {
			AssertSameItems(AllTypes, finder.TypeDefs);
			AssertSameItems(AllTypes.SelectMany(a => a.Methods), finder.MethodDefs);
			AssertSameItems(AllTypes.SelectMany(a => a.Fields), finder.FieldDefs);
			AssertSameItems(AllTypes.SelectMany(a => a.Properties), finder.PropertyDefs);
			AssertSameItems(AllTypes.SelectMany(a => a.Events), finder.EventDefs);
			AssertSameItems(AllTypes.SelectMany(a => a.GenericParameters).Concat(AllTypes.SelectMany(a => a.Methods).SelectMany(a => a.GenericParameters)), finder.GenericParams);
		}

		[Fact]
		public void ExportedTypesAreFound() => AssertSameItems(module.ExportedTypes, finder.ExportedTypes);

		static IEnumerable<object> GetOperands() =>
			AllTypes.SelectMany(a => a.Methods).Where(a => a.Body is not null).SelectMany(a => a.Body!.Instructions).Select(a => a.Operand).OfType<object>();

		[Fact]
		public void ReferencesInMethodBodiesAreFound() {
			var memberRefs = GetOperands().OfType<MemberRef>().ToList();
			var methodSpecs = GetOperands().OfType<MethodSpec>().ToList();
			var typeRefs = GetOperands().OfType<TypeRef>().ToList();
			var typeSpecs = GetOperands().OfType<TypeSpec>().ToList();
			Assert.NotEmpty(memberRefs);
			Assert.NotEmpty(methodSpecs);
			Assert.NotEmpty(typeRefs);
			Assert.NotEmpty(typeSpecs);

			Assert.All(memberRefs, a => Assert.True(finder.MemberRefs.ContainsKey(a), a.FullName));
			Assert.All(methodSpecs, a => Assert.True(finder.MethodSpecs.ContainsKey(a), a.FullName));
			Assert.All(typeRefs, a => Assert.True(finder.TypeRefs.ContainsKey(a), a.FullName));
			Assert.All(typeSpecs, a => Assert.True(finder.TypeSpecs.ContainsKey(a), a.FullName));
		}

		[Fact]
		public void BaseTypesInterfacesAndSignatureTypesAreFound() {
			foreach (var type in AllTypes) {
				if (type.BaseType is TypeRef baseType)
					Assert.True(finder.TypeRefs.ContainsKey(baseType), baseType.FullName);
				foreach (var interfaceType in type.Interfaces.Select(a => a.Interface).OfType<TypeRef>())
					Assert.True(finder.TypeRefs.ContainsKey(interfaceType), interfaceType.FullName);
				foreach (var field in type.Fields)
					Assert.True(finder.TypeSigs.ContainsKey(field.FieldSig.Type), field.FullName);
				foreach (var method in type.Methods)
					Assert.True(finder.TypeSigs.ContainsKey(method.MethodSig.RetType), method.FullName);
			}
		}

		[Fact]
		public void CustomAttributesAndTheirConstructorsAreFound() {
			var attributes = AllTypes.SelectMany(a => a.CustomAttributes)
				.Concat(AllTypes.SelectMany(a => a.Methods).SelectMany(a => a.CustomAttributes))
				.Concat(module.CustomAttributes)
				.Concat(module.Assembly!.CustomAttributes)
				.ToList();
			Assert.NotEmpty(attributes);

			foreach (var attribute in attributes) {
				Assert.True(finder.CustomAttributes.ContainsKey(attribute), attribute.TypeFullName);
				if (attribute.Constructor is MemberRef constructor)
					Assert.True(finder.MemberRefs.ContainsKey(constructor), constructor.FullName);
			}
		}

		// Fixed in this commit: the custom attributes of these references weren't found
		[Fact]
		public void CustomAttributesOfReferencesAreFound() {
			var module = new ModuleDefUser("Test.dll");
			new AssemblyDefUser("Test").Modules.Add(module);
			var type = new TypeDefUser("Ns", "C", module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(type);
			var attributes = new List<CustomAttribute>();
			T AddAttribute<T>(T owner) where T : IHasCustomAttribute {
				var attributeType = new TypeRefUser(module, "Ns", "Attribute" + attributes.Count, new AssemblyRefUser("Attributes"));
				var attribute = new CustomAttribute(new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void), attributeType));
				attributes.Add(attribute);
				owner.CustomAttributes.Add(attribute);
				return owner;
			}

			type.Interfaces.Add(new InterfaceImplUser(new TypeRefUser(module, "Ns", "I", AddAttribute(new AssemblyRefUser("Library")))));
			type.Interfaces.Add(new InterfaceImplUser(new TypeRefUser(module, "Ns", "J", AddAttribute(new ModuleRefUser(module, "other.netmodule")))));
			var method = new MethodDefUser("M", MethodSig.CreateStatic(module.CorLibTypes.Void), MethodAttributes.Static | MethodAttributes.PinvokeImpl) {
				ImplMap = new ImplMapUser(AddAttribute(new ModuleRefUser(module, "native")), "M", 0),
			};
			type.Methods.Add(method);
			module.ExportedTypes.Add(new ExportedTypeUser(module, 0, "Ns", "D", TypeAttributes.Public, AddAttribute(new FileDefUser("other.netmodule", FileAttributes.ContainsMetadata, null))));
			module.ExportedTypes.Add(new ExportedTypeUser(module, 0, "Ns", "E", TypeAttributes.Forwarder, AddAttribute(new AssemblyRefUser("Forwarded"))));
			module.Resources.Add(new LinkedResource("Linked", AddAttribute(new FileDefUser("data.bin", FileAttributes.ContainsNoMetadata, null)), ManifestResourceAttributes.Public));
			module.Resources.Add(new AssemblyLinkedResource("InAssembly", AddAttribute(new AssemblyRefUser("Resources")), ManifestResourceAttributes.Public));

			var finder = new MemberFinder().FindAll(module);

			Assert.Equal(7, attributes.Count);
			AssertSameItems(attributes, finder.CustomAttributes);
			Assert.All(attributes, a => Assert.True(finder.TypeRefs.ContainsKey((TypeRef)a.AttributeType!), a.TypeFullName));
		}

		// Members without a signature, attributes without a constructor, instructions without an operand:
		// what's there is found, what isn't there is skipped
		[Fact]
		public void ModuleWithMissingPartsIsSearched() {
			var incomplete = ModuleWithMissingParts.Create();
			var type = incomplete.Find("Ns.Type", isReflectionName: true)!;

			var found = new MemberFinder().FindAll(incomplete);

			Assert.Contains(type, found.TypeDefs.Keys);
			Assert.Equal(type.Fields.Count, found.FieldDefs.Count);
			Assert.Equal(type.Methods.Count, found.MethodDefs.Count);
			Assert.Contains(type.Properties[0], found.PropertyDefs.Keys);
			Assert.Contains(type.Events[0], found.EventDefs.Keys);
			Assert.Contains(type.GenericParameters[0], found.GenericParams.Keys);
			Assert.Equal(2, found.CustomAttributes.Count);
			Assert.Equal(2, found.ExportedTypes.Count);
			// The constructor of the attribute that has one, and its class
			Assert.Equal(".ctor", Assert.Single(found.MemberRefs.Keys).Name);
			Assert.Contains(found.TypeRefs.Keys, a => a.FullName == "Ns.Attr");
		}

		[Fact]
		public void NothingIsFoundInAnEmptyModule() {
			var emptyModule = new ModuleDefUser("Empty.dll");

			var emptyFinder = new MemberFinder().FindAll(emptyModule);

			// Only the <Module> type that every module has
			Assert.Same(emptyModule.GlobalType, Assert.Single(emptyFinder.TypeDefs.Keys));
			Assert.Empty(emptyFinder.MethodDefs);
			Assert.Empty(emptyFinder.MemberRefs);
			Assert.Empty(emptyFinder.TypeRefs);
		}

		// A type that's only used inside another signature must be found too
		[Fact]
		public void TypeRefsInsideFunctionPointersAndModifiersAreFound() {
			var created = new dnlib.Tests.Writer.CreatedModule();
			var testModule = created.Module;
			var library = new AssemblyRefUser("Library", new System.Version(1, 0, 0, 0));
			var inFunctionPointer = new TypeRefUser(testModule, "Library", "InFunctionPointer", library);
			var inModifier = new TypeRefUser(testModule, "Library", "InModifier", library);
			var inModifierOfGenericParameter = new TypeRefUser(testModule, "Library", "InModifierOfGenericParameter", library);
			created.Type.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			created.AddField("FunctionPointer", new FnPtrSig(MethodSig.CreateStatic(testModule.CorLibTypes.Void, new ClassSig(inFunctionPointer))));
			created.AddField("Modifier", new CModOptSig(inModifier, testModule.CorLibTypes.Int32));
			created.AddField("ModifierOfGenericParameter", new CModOptSig(inModifierOfGenericParameter, new GenericVar(0, created.Type)));

			var found = new MemberFinder().FindAll(testModule);
			Assert.Contains(inFunctionPointer, found.TypeRefs.Keys);
			Assert.Contains(inModifier, found.TypeRefs.Keys);
			Assert.Contains(inModifierOfGenericParameter, found.TypeRefs.Keys);

			using var read = created.WriteAndRead();
			var names = read.GetTypeRefs().Select(a => a.Name.String).ToList();
			Assert.Contains("InFunctionPointer", names);
			Assert.Contains("InModifier", names);
			Assert.Contains("InModifierOfGenericParameter", names);
		}

		// The writer reports a null exception handler and skips it: the other handlers are still searched
		[Fact]
		public void NullExceptionHandlerIsSkipped() {
			var created = new dnlib.Tests.Writer.CreatedModule();
			var testModule = created.Module;
			var catchType = new TypeRefUser(testModule, "Library", "CaughtException", new AssemblyRefUser("Library", new System.Version(1, 0, 0, 0)));
			var method = created.AddMethod("M", OpCodes.Ret.ToInstruction());
			method.Body!.ExceptionHandlers.Add(null!);
			method.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch) { CatchType = catchType });

			var found = new MemberFinder().FindAll(testModule);

			Assert.Contains(catchType, found.TypeRefs.Keys);
		}

		// The methods in the table of exported methods (vtable fixups) are found
		[Fact]
		public void MethodsOfVTableFixupsAreFound() {
			using var exports = ModuleDefMD.Load(Fixtures.Fixtures.Exports.Image);
			var exported = Assert.Single(Assert.Single(exports.VTableFixups!.VTables).Methods)!;

			var found = new MemberFinder().FindAll(exports);

			Assert.True(found.MethodDefs.ContainsKey((MethodDef)exported));
		}

		// A type that's only named in the marshalling info of a parameter or a field
		[Fact]
		public void TypesInMarshallingInfoAreFound() {
			const string source = @"
using System;
using System.Runtime.InteropServices;

public class Interop {
	[MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_RECORD, SafeArrayUserDefinedSubType = typeof(System.Globalization.Calendar))]
	public object[] Records;

	public static void Call([MarshalAs(UnmanagedType.CustomMarshaler, MarshalTypeRef = typeof(System.Text.StringBuilder))] object value) { }
}";
			using var interop = ModuleDefMD.Load(dnlib.TestUtils.CSharpCompiler.Compile(source).Image);
			var found = new MemberFinder().FindAll(interop);

			var typeNames = found.TypeRefs.Keys.Select(a => a.FullName).ToList();
			Assert.Contains("System.Globalization.Calendar", typeNames);
			Assert.Contains("System.Text.StringBuilder", typeNames);
		}

		// The arguments of a custom attribute can have types that nothing else in the module uses: typeof() values,
		// values of an enum, and both of them in an object parameter or in an array
		[Fact]
		public void TypesInCustomAttributeArgumentsAreFound() {
			const string source = @"
using System;
public class InfoAttribute : Attribute {
	public InfoAttribute(object value, Type[] types, object[] values) { }
	public object Named { get; set; }
	public Type[] NamedTypes;
}
[Info(typeof(System.Text.StringBuilder), new[] { typeof(System.IO.Stream), typeof(Uri[]) }, new object[] { DayOfWeek.Monday, typeof(System.Threading.Thread), new object[] { ConsoleColor.Red, typeof(Version) } },
	Named = AttributeTargets.Class, NamedTypes = new[] { typeof(System.Collections.Generic.Dictionary<TimeSpan, Guid>) })]
public class Marked { }
";
			using var compiled = ModuleDefMD.Load(dnlib.TestUtils.CSharpCompiler.Compile(source).Image);
			var found = new MemberFinder().FindAll(compiled);

			var typeNames = found.TypeRefs.Keys.Select(a => a.FullName).ToList();
			foreach (var name in new[] {
					"System.Text.StringBuilder", "System.IO.Stream", "System.Uri", "System.DayOfWeek", "System.Threading.Thread", "System.ConsoleColor",
					"System.Version", "System.AttributeTargets", "System.Collections.Generic.Dictionary`2", "System.TimeSpan", "System.Guid",
				})
				Assert.Contains(name, typeNames);
			Assert.Contains(found.CustomAttributes.Keys, a => a.TypeFullName == "InfoAttribute");
		}

		// The operand of an instruction with a token or a signature can be any object; the ones that the finder
		// knows are found. Only an invalid method has eg. an event or a generic parameter as an operand, but it can
		// be created with the API.
		[Fact]
		public void OperandsOfEveryKindAreFound() {
			var created = new dnlib.Tests.Writer.CreatedModule();
			var testModule = created.Module;
			var library = new AssemblyRefUser("Library", new System.Version(1, 0, 0, 0));
			var inTypeSig = new TypeRefUser(testModule, "Library", "InTypeSig", library);
			var inLocal = new TypeRefUser(testModule, "Library", "InLocal", library);
			var inTypeSpec = new TypeRefUser(testModule, "Library", "InTypeSpec", library);
			var eventDef = new EventDefUser("Event", testModule.CorLibTypes.Object.TypeDefOrRef);
			var propertyDef = new PropertyDefUser("Property", PropertySig.CreateStatic(testModule.CorLibTypes.Int32));
			var genericParam = new GenericParamUser(0, GenericParamAttributes.NonVariant, "T");
			created.Type.Events.Add(eventDef);
			created.Type.Properties.Add(propertyDef);
			created.Type.GenericParameters.Add(genericParam);
			var typeSpec = new TypeSpecUser(new SZArraySig(new ClassSig(inTypeSpec)));
			var method = created.AddMethod("Method",
				new dnlib.DotNet.Emit.Instruction(dnlib.DotNet.Emit.OpCodes.Ldtoken, eventDef),
				new dnlib.DotNet.Emit.Instruction(dnlib.DotNet.Emit.OpCodes.Ldtoken, propertyDef),
				new dnlib.DotNet.Emit.Instruction(dnlib.DotNet.Emit.OpCodes.Ldtoken, genericParam),
				new dnlib.DotNet.Emit.Instruction(dnlib.DotNet.Emit.OpCodes.Ldtoken, new ClassSig(inTypeSig)),
				new dnlib.DotNet.Emit.Instruction(dnlib.DotNet.Emit.OpCodes.Calli, new LocalSig(new ClassSig(inLocal))),
				new dnlib.DotNet.Emit.Instruction(dnlib.DotNet.Emit.OpCodes.Ldtoken, typeSpec),
				new dnlib.DotNet.Emit.Instruction(dnlib.DotNet.Emit.OpCodes.Ldtoken, created.Type),
				new dnlib.DotNet.Emit.Instruction(dnlib.DotNet.Emit.OpCodes.Ldtoken, "not a member"),
				dnlib.DotNet.Emit.OpCodes.Ret.ToInstruction());

			var found = new MemberFinder().FindAll(testModule);

			Assert.Contains(eventDef, found.EventDefs.Keys);
			Assert.Contains(propertyDef, found.PropertyDefs.Keys);
			Assert.Contains(genericParam, found.GenericParams.Keys);
			Assert.Contains(inTypeSig, found.TypeRefs.Keys);
			Assert.Contains(inLocal, found.TypeRefs.Keys);
			Assert.Contains(typeSpec, found.TypeSpecs.Keys);
			Assert.Contains(inTypeSpec, found.TypeRefs.Keys);
			Assert.Contains(created.Type, found.TypeDefs.Keys);
			Assert.Contains(method, found.MethodDefs.Keys);
		}

		// The types in any kind of signature operand are found, also in a generic method instantiation; an
		// operand that's missing or of another kind is skipped
		[Fact]
		public void TypesInSignatureOperandsOfEveryKindAreFound() {
			var created = new dnlib.Tests.Writer.CreatedModule();
			var testModule = created.Module;
			var library = new AssemblyRefUser("Library", new System.Version(1, 0, 0, 0));
			var inGenericArgument = new TypeRefUser(testModule, "Library", "InGenericArgument", library);
			var inFieldSig = new TypeRefUser(testModule, "Library", "InFieldSig", library);
			var method = created.AddMethod("Method",
				new dnlib.DotNet.Emit.Instruction(dnlib.DotNet.Emit.OpCodes.Calli, new GenericInstMethodSig(new ClassSig(inGenericArgument))),
				new dnlib.DotNet.Emit.Instruction(dnlib.DotNet.Emit.OpCodes.Calli, new FieldSig(new ClassSig(inFieldSig))),
				new dnlib.DotNet.Emit.Instruction(dnlib.DotNet.Emit.OpCodes.Calli, null),
				new dnlib.DotNet.Emit.Instruction(dnlib.DotNet.Emit.OpCodes.Ldloc, null),
				dnlib.DotNet.Emit.OpCodes.Ret.ToInstruction());

			var found = new MemberFinder().FindAll(testModule);

			Assert.Contains(inGenericArgument, found.TypeRefs.Keys);
			Assert.Contains(inFieldSig, found.TypeRefs.Keys);
			Assert.Contains(method, found.MethodDefs.Keys);
		}

		// Operands that are members of another module aren't collected: the finder only collects what belongs
		// to the module that it searches
		[Fact]
		public void MembersOfAnotherModuleAreNotFound() {
			var other = new dnlib.Tests.Writer.CreatedModule();
			var otherField = other.AddField("Field", other.Module.CorLibTypes.Int32);
			var otherMethod = other.AddMethod("Method", dnlib.DotNet.Emit.OpCodes.Ret.ToInstruction());
			var otherEvent = new EventDefUser("Event", other.Module.CorLibTypes.Object.TypeDefOrRef);
			other.Type.Events.Add(otherEvent);
			var otherProperty = new PropertyDefUser("Property", PropertySig.CreateStatic(other.Module.CorLibTypes.Int32));
			other.Type.Properties.Add(otherProperty);
			var otherTypeRef = new TypeRefUser(other.Module, "Library", "Ref", new AssemblyRefUser("Library"));
			var otherMemberRef = new MemberRefUser(other.Module, "M", MethodSig.CreateStatic(other.Module.CorLibTypes.Void), otherTypeRef);
			var otherMethodSpec = new MethodSpecUser(otherMethod, new GenericInstMethodSig(other.Module.CorLibTypes.Int32));
			var otherExportedType = new ExportedTypeUser(other.Module, 0, "Library", "Exported", TypeAttributes.Public, new AssemblyRefUser("Library"));
			var otherTypeSig = new ClassSig(other.Type);
			var otherTypeSpec = new TypeSpecUser(new SZArraySig(new ClassSig(other.Type)));
			other.Module.UpdateRowId(otherTypeSpec);
			Assert.Same(other.Module, otherTypeSpec.Module);

			var created = new dnlib.Tests.Writer.CreatedModule();
			var operands = new object[] { other.Type, otherField, otherMethod, otherEvent, otherProperty, otherTypeRef, otherMemberRef, otherMethodSpec, otherExportedType, otherTypeSig, otherTypeSpec };
			var method = created.AddMethod("Method", [.. operands.Select(a => new dnlib.DotNet.Emit.Instruction(dnlib.DotNet.Emit.OpCodes.Ldtoken, a))]);
			// TypeSpecs of the module itself and TypeSpecs without a module are found
			Assert.Same(created.Module, created.Module.UpdateRowId(new TypeSpecUser(new SZArraySig(created.Module.CorLibTypes.Int32))).Module);

			var found = new MemberFinder().FindAll(created.Module);

			Assert.Contains(method, found.MethodDefs.Keys);
			Assert.DoesNotContain(other.Type, found.TypeDefs.Keys);
			Assert.DoesNotContain(otherField, found.FieldDefs.Keys);
			Assert.DoesNotContain(otherMethod, found.MethodDefs.Keys);
			Assert.DoesNotContain(otherEvent, found.EventDefs.Keys);
			Assert.DoesNotContain(otherProperty, found.PropertyDefs.Keys);
			Assert.DoesNotContain(otherTypeRef, found.TypeRefs.Keys);
			Assert.DoesNotContain(otherMemberRef, found.MemberRefs.Keys);
			Assert.DoesNotContain(otherMethodSpec, found.MethodSpecs.Keys);
			Assert.DoesNotContain(otherExportedType, found.ExportedTypes.Keys);
			Assert.DoesNotContain(otherTypeSig, found.TypeSigs.Keys);
			Assert.DoesNotContain(otherTypeSpec, found.TypeSpecs.Keys);
		}

		sealed class UnknownSig : CallingConventionSig {
			public UnknownSig() : base(CallingConvention.Unmanaged) { }
		}

		// The attribute type of a security attribute can be a TypeDef or a TypeSpec, and they're found. A signature
		// that the finder doesn't know is skipped.
		[Fact]
		public void SecurityAttributeTypesOfEveryKindAreFound() {
			var created = new dnlib.Tests.Writer.CreatedModule();
			var attributeTypeDef = new TypeDefUser("Ns", "Attr", created.Module.CorLibTypes.Object.TypeDefOrRef);
			created.Module.Types.Add(attributeTypeDef);
			var attributeTypeSpec = new TypeSpecUser(new GenericInstSig(new ClassSig(new TypeRefUser(created.Module, "Ns", "Generic`1")), created.Module.CorLibTypes.Int32));
			var decl = new DeclSecurityUser(SecurityAction.Demand, new[] {
				new SecurityAttribute { AttributeType = attributeTypeDef },
				new SecurityAttribute(attributeTypeSpec),
			});
			created.Type.DeclSecurities.Add(decl);
			var unknownSig = new UnknownSig();
			Assert.Equal(CallingConvention.Unmanaged, unknownSig.GetCallingConvention());
			created.AddMethod("Method", new dnlib.DotNet.Emit.Instruction(dnlib.DotNet.Emit.OpCodes.Calli, unknownSig), dnlib.DotNet.Emit.OpCodes.Ret.ToInstruction());

			var found = new MemberFinder().FindAll(created.Module);

			Assert.Contains(attributeTypeDef, found.TypeDefs.Keys);
			Assert.Contains(attributeTypeSpec, found.TypeSpecs.Keys);
			Assert.Contains(found.TypeRefs.Keys, a => a.FullName == "Ns.Generic`1");
		}
	}
}
