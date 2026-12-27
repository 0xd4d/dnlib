// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using dnlib.Tests.Writer;
using Xunit;

namespace dnlib.Tests.Signatures {
	/// <summary>
	/// Where a type must exist (the type of a class or value type signature, a custom modifier, the generic
	/// type of a generic instance, an implemented interface, the constraint of a generic parameter), the
	/// <see cref="ITypeDefOrRef"/> is never <c>null</c>. If it can't be read (invalid metadata) or if <c>null</c>
	/// is passed to a constructor or a property setter, it's the invalid type reference:
	/// <see cref="Extensions.IsInvalid(ICodedToken?)"/> is <c>true</c>. There's only one, it's not a
	/// <see cref="TypeDef"/>, <see cref="TypeRef"/> or <see cref="TypeSpec"/>, it can't be changed, it's only
	/// equal to itself and the writer reports an error when it finds it. A type that's optional (a base type,
	/// the type of an event, the catch type of an exception handler) is still <c>null</c> if there's none.
	/// </summary>
	public class InvalidTypeDefOrRefTests {
		static readonly ModuleDefUser module = new("Test.dll");
		static ICorLibTypes Types => module.CorLibTypes;

		// The only way to get it: pass null where a type is needed
		static ITypeDefOrRef Invalid => new ClassSig(null).TypeDefOrRef;

		sealed class Helper : ISignatureWriterHelper {
			public List<string> Errors { get; } = [];
			public void Error(string message) => Errors.Add(message);
			public uint ToEncodedToken(ITypeDefOrRef typeDefOrRef) => 0x1234;
		}

		[Fact]
		public void ThereIsOnlyOneAndItIsNoneOfTheThreeKinds() {
			var invalid = Invalid;

			Assert.True(invalid.IsInvalid());
			Assert.Same(invalid, Invalid);
			Assert.Same(invalid, new ValueTypeSig(null).TypeDefOrRef);
			Assert.False(invalid is TypeDef or TypeRef or TypeSpec);
			Assert.False(invalid.IsTypeDef || invalid.IsTypeRef || invalid.IsTypeSpec);
			Assert.True(invalid.IsType);
			Assert.False(invalid.IsMethod || invalid.IsField || invalid.IsMemberRef);
			// null and real types aren't invalid
			Assert.False(((ITypeDefOrRef?)null).IsInvalid());
			Assert.False(Types.Int32.TypeDefOrRef.IsInvalid());
			Assert.False(new TypeRefUser(module, "Ns", "Type").IsInvalid());
			Assert.False(new TypeSpecUser().IsInvalid());
		}

		[Fact]
		public void ItHasNoNameModuleOrScope() {
			var invalid = Invalid;

			Assert.Equal("<<<NULL>>>", invalid.FullName);
			Assert.Equal("<<<NULL>>>", invalid.ToString());
			Assert.Equal("<<<NULL>>>", invalid.ReflectionFullName);
			Assert.Equal("<<<NULL>>>", invalid.Name.String);
			Assert.Equal("<<<NULL>>>", invalid.TypeName);
			// Only the name says that it doesn't exist: the full name is the marker once
			Assert.Equal("", invalid.Namespace);
			Assert.Equal("", invalid.ReflectionNamespace);
			Assert.Equal("", FullNameFactory.Namespace(invalid, false, null));
			Assert.Equal("<<<NULL>>>", new ClassSig(null).FullName);
			Assert.Equal("", new ClassSig(null).Namespace);
			Assert.Equal("<<<NULL>>>", new ClassSig(null).TypeName);
			Assert.Null(invalid.Module);
			Assert.Null(invalid.DefinitionAssembly);
			Assert.Null(invalid.Scope);
			Assert.Null(invalid.ScopeType);
			Assert.Null(invalid.DeclaringType);
			Assert.Throws<NullValueException>(() => invalid.ModuleOrThrow);
			Assert.Throws<NullValueException>(() => invalid.DeclaringTypeOrThrow);
			Assert.False(invalid.IsValueType);
			Assert.False(invalid.IsPrimitive);
			Assert.False(invalid.ContainsGenericParameter);
			Assert.Equal(0, invalid.NumberOfGenericParameters);
			Assert.Null(invalid.ResolveTypeDef());
			Assert.Null(invalid.GetBaseType());
			// The writers of type names (custom attributes, marshalling info) must know that the name isn't valid
			FullNameFactory.AssemblyQualifiedName(invalid, null, null, out bool hasError);
			Assert.True(hasError);
		}

		// Its token has no row and its table doesn't exist, so it can't be a coded token
		[Fact]
		public void ItsTokenCanNotBeWritten() {
			var invalid = Invalid;

			Assert.True(invalid.MDToken.IsNull);
			Assert.Equal(0U, invalid.Rid);
			Assert.False(System.Enum.IsDefined(typeof(Table), invalid.MDToken.Table));
			Assert.False(CodedToken.TypeDefOrRef.Encode(invalid.MDToken, out _));
			Assert.False(CodedToken.MemberRefParent.Encode(invalid.MDToken, out _));
			Assert.False(CodedToken.HasCustomAttribute.Encode(invalid.MDToken, out _));
			Assert.Equal(-1, invalid.TypeDefOrRefTag);
			Assert.Equal(-1, invalid.HasCustomAttributeTag);
			Assert.Equal(-1, invalid.MemberRefParentTag);
		}

		// Every module uses the same object, so nothing can be changed
		[Fact]
		public void ItCanNotBeChanged() {
			var invalid = Invalid;

			invalid.Rid = 5;
			invalid.Name = "Name";
			invalid.CustomAttributes.Add(new CustomAttribute(null));
			module.UpdateRowId(invalid);
			module.ForceUpdateRowId(invalid);

			Assert.Equal(0U, invalid.Rid);
			Assert.Equal("<<<NULL>>>", invalid.Name.String);
			Assert.Empty(invalid.CustomAttributes);
			Assert.False(invalid.HasCustomAttributes);
		}

		[Fact]
		public void NullPassedToAConstructorOrSetterIsTheInvalidTypeReference() {
			Assert.True(new ClassSig(null).TypeDefOrRef.IsInvalid());
			Assert.True(new ValueTypeSig(null).TypeDefOrRef.IsInvalid());
			Assert.True(new CModReqdSig(null, Types.Int32).Modifier.IsInvalid());
			Assert.True(new CModOptSig(null, Types.Int32).Modifier.IsInvalid());
			Assert.True(new InterfaceImplUser().Interface.IsInvalid());
			Assert.True(new InterfaceImplUser(null).Interface.IsInvalid());
			Assert.True(new GenericParamConstraintUser().Constraint.IsInvalid());
			Assert.True(new GenericParamConstraintUser(null).Constraint.IsInvalid());
			Assert.True(new GenericInstSig().GenericType.TypeDefOrRef.IsInvalid());
			Assert.True(new GenericInstSig(null, Types.Int32).GenericType.TypeDefOrRef.IsInvalid());

			var typeRef = new TypeRefUser(module, "Ns", "Type");
			var interfaceImpl = new InterfaceImplUser(typeRef) { Interface = null };
			var constraint = new GenericParamConstraintUser(typeRef) { Constraint = null };
			var genericInst = new GenericInstSig(new ClassSig(typeRef)) { GenericType = null };
			Assert.True(interfaceImpl.Interface.IsInvalid());
			Assert.True(constraint.Constraint.IsInvalid());
			Assert.True(genericInst.GenericType!.TypeDefOrRef.IsInvalid());
		}

		// The invalid type reference and the invalid type are the same thing in two type systems
		[Fact]
		public void ItIsConvertedToAndFromTheInvalidType() {
			var invalid = Invalid;

			var typeSig = invalid.ToTypeSig();
			Assert.NotNull(typeSig);
			Assert.True(typeSig.IsInvalid);
			Assert.Same(invalid, typeSig.ToTypeDefOrRef());
			Assert.Null(((ITypeDefOrRef?)null).ToTypeSig());
			Assert.Null(((TypeSig?)null).ToTypeDefOrRef());
		}

		[Fact]
		public void ReaderCreatesItIfATypeTokenCanNotBeRead() {
			// CLASS without a token, VALUETYPE with a token of a row that doesn't exist
			Assert.True(Assert.IsType<ClassSig>(SignatureReader.ReadTypeSig(module, Types, [0x12])).TypeDefOrRef.IsInvalid());
			Assert.True(Assert.IsType<ValueTypeSig>(SignatureReader.ReadTypeSig(module, Types, [0x11, 0x83, 0xFC])).TypeDefOrRef.IsInvalid());
			// A required modifier without a token, of an int
			var modifier = Assert.IsType<CModReqdSig>(SignatureReader.ReadTypeSig(module, Types, [0x1F, 0xFF, 0x08]));
			Assert.True(modifier.Modifier.IsInvalid());
			// A generic instance of a class whose row doesn't exist, with one generic argument (int)
			var genericInst = Assert.IsType<GenericInstSig>(SignatureReader.ReadTypeSig(module, Types, [0x15, 0x12, 0x83, 0xFC, 0x01, 0x08]));
			Assert.True(genericInst.GenericType.TypeDefOrRef.IsInvalid());
			Assert.Equal(ElementType.I4, genericInst.GenericArguments[0].ElementType);
		}

		[Fact]
		public void ReaderCreatesItForAnInterfaceOrConstraintThatDoesNotExist() {
			var compiled = CSharpCompiler.Compile(@"
public interface I { }
public class C<T> : I where T : I { }");
			var patcher = new MetadataPatcher(compiled.Image);
			// A TypeRef row that doesn't exist
			patcher.SetCell(Table.InterfaceImpl, 1, "Interface", (1000 << 2) | 1);
			patcher.SetCell(Table.GenericParamConstraint, 1, "Constraint", (1000 << 2) | 1);

			using var readModule = ModuleDefMD.Load(patcher.ToArray());
			var type = readModule.Find("C`1", isReflectionName: true)!;

			Assert.True(Assert.Single(type.Interfaces).Interface.IsInvalid());
			Assert.True(Assert.Single(type.GenericParameters[0].GenericParamConstraints).Constraint.IsInvalid());
			// The token is still not found
			Assert.Null(readModule.ResolveTypeDefOrRef((1000 << 2) | 1));
		}

		// A type that's optional is still null if its token can't be read
		[Fact]
		public void OptionalTypesAreStillNull() {
			var compiled = CSharpCompiler.Compile(@"
public class Base { }
public class C : Base { public event System.Action E; }");
			var patcher = new MetadataPatcher(compiled.Image);
			patcher.SetCell(Table.TypeDef, patcher.FindRow(Table.TypeDef, "Name", "C"), "Extends", (1000 << 2) | 1);
			patcher.SetCell(Table.Event, 1, "EventType", (1000 << 2) | 1);

			using var readModule = ModuleDefMD.Load(patcher.ToArray());
			var type = readModule.Find("C", isReflectionName: true)!;

			Assert.Null(type.BaseType);
			Assert.Null(type.Events[0].EventType);
			Assert.Throws<NullValueException>(() => type.Events[0].EventTypeOrThrow);
		}

		[Fact]
		public void ItIsOnlyEqualToItselfAndTheInvalidType() {
			var comparer = new SigComparer();
			var invalid = Invalid;
			var typeRef = new TypeRefUser(module, "Ns", "Type");

			Assert.True(comparer.Equals(invalid, invalid));
			Assert.True(comparer.Equals((IType)invalid, new PtrSig(null).Next));
			Assert.True(comparer.Equals(new ClassSig(null), new ClassSig(null)));
			Assert.True(comparer.Equals(new GenericInstSig(null, Types.Int32), new GenericInstSig(null, Types.Int32)));
			Assert.False(comparer.Equals(invalid, typeRef));
			Assert.False(comparer.Equals(typeRef, invalid));
			Assert.False(comparer.Equals(invalid, (ITypeDefOrRef?)null));
			Assert.False(comparer.Equals(invalid, new TypeSpecUser()));
			Assert.False(comparer.Equals(new ClassSig(null), new ClassSig(typeRef)));
			Assert.False(comparer.Equals(new ClassSig(null), new ValueTypeSig(null)));
			Assert.False(comparer.Equals(invalid, typeof(object)));
			// The hash code of null
			Assert.Equal(comparer.GetHashCode((ITypeDefOrRef?)null), comparer.GetHashCode(invalid));
			Assert.Equal(comparer.GetHashCode(new ClassSig(null)), comparer.GetHashCode(new ClassSig(null)));
		}

		[Fact]
		public void ImporterKeepsIt() {
			var importer = new Importer(new ModuleDefUser("Target.dll"));
			var invalid = Invalid;

			Assert.Same(invalid, importer.ImportOrNull(invalid));
			Assert.Same(invalid, importer.Import(invalid));
			Assert.Same(invalid, Assert.IsType<ClassSig>(importer.Import(new ClassSig(null))).TypeDefOrRef);
			Assert.Same(invalid, Assert.IsType<CModOptSig>(importer.Import(new CModOptSig(null, Types.Int32))).Modifier);
			Assert.Same(invalid, Assert.IsType<GenericInstSig>(importer.Import(new GenericInstSig(null, Types.Int32))).GenericType.TypeDefOrRef);
		}

		[Fact]
		public void SignatureWriterReportsAnError() {
			var helper = new Helper();

			// CLASS and the token 0: the helper isn't asked for a token
			Assert.Equal(new byte[] { 0x12, 0 }, SignatureWriter.Write(helper, new ClassSig(null)));
			Assert.Equal(new[] { "TypeDefOrRef is invalid" }, helper.Errors);
		}

		// The runtime skips the modifiers of most signatures: a method whose signature has one with a token that doesn't
		// exist can be called. The module couldn't be written.
		// A helper that isn't dnlib's can't be warned: it gets an error.
		[Fact]
		public void InvalidModifierIsWrittenAsToken0() {
			var helper = new Helper();

			Assert.Equal(new byte[] { 0x20, 0, 8 }, SignatureWriter.Write(helper, new CModOptSig(null, Types.Int32)));
			Assert.Equal(new byte[] { 0x1F, 0, 8 }, SignatureWriter.Write(helper, new CModReqdSig(null, Types.Int32)));
			Assert.Equal(new[] { "TypeDefOrRef is invalid", "TypeDefOrRef is invalid" }, helper.Errors);
		}

		// The CLR reads the modifiers of a field: the field can't be used if one is invalid
		[Fact]
		public void FieldWithAnInvalidModifierCanNotBeWritten() {
			var created = new CreatedModule();
			created.AddField("Field", new CModReqdSig(null, created.Module.CorLibTypes.Int32));

			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());

			Assert.Contains("TypeDefOrRef is invalid", exception.Message, StringComparison.Ordinal);
		}

		sealed class WarningLogger : ILogger {
			public List<string> Warnings { get; } = [];
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				Assert.NotEqual(LoggerEvent.Error, loggerEvent);
				if (loggerEvent == LoggerEvent.Warning)
					Warnings.Add(format);
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => false;
		}

		[Fact]
		public void ModuleWithAnInvalidModifierCanBeWritten() {
			var created = new CreatedModule();
			created.AddMethod("Method", OpCodes.Ret.ToInstruction()).MethodSig.Params.Add(new CModOptSig(null, created.Module.CorLibTypes.Int32));
			var logger = new WarningLogger();
			var stream = new System.IO.MemoryStream();

			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = logger });

			Assert.Contains("custom modifier is invalid", Assert.Single(logger.Warnings), StringComparison.Ordinal);
			using var readModule = ModuleDefMD.Load(stream.ToArray());
			var modifier = Assert.IsType<CModOptSig>(CreatedModule.GetType(readModule).FindMethod("Method")!.MethodSig.Params[0]);
			Assert.True(modifier.Modifier.IsInvalid());
			Assert.Equal(ElementType.I4, modifier.Next.ElementType);
		}

		[Theory]
		[InlineData("field type")]
		[InlineData("interface")]
		[InlineData("constraint")]
		[InlineData("base type")]
		[InlineData("operand")]
		public void ModuleWithTheInvalidTypeReferenceCanNotBeWritten(string what) {
			var created = new CreatedModule();
			switch (what) {
			case "field type":
				created.AddField("Field", new ClassSig(null));
				break;
			case "interface":
				created.Type.Interfaces.Add(new InterfaceImplUser());
				break;
			case "constraint":
				var genericParam = new GenericParamUser(0, GenericParamAttributes.NonVariant, "T");
				genericParam.GenericParamConstraints.Add(new GenericParamConstraintUser());
				created.Type.GenericParameters.Add(genericParam);
				break;
			case "base type":
				// Users can put it anywhere a type is allowed
				created.Type.BaseType = Invalid;
				break;
			case "operand":
				created.AddMethod("Method", OpCodes.Ldtoken.ToInstruction(Invalid), OpCodes.Pop.ToInstruction(), OpCodes.Ret.ToInstruction());
				break;
			}

			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains("TypeDefOrRef is invalid", exception.Message, StringComparison.Ordinal);
			// With a logger that doesn't throw, the module is written and can be read
			var stream = new System.IO.MemoryStream();
			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = DummyLogger.NoThrowInstance });
			using var readModule = ModuleDefMD.Load(stream.ToArray());
			Assert.NotNull(CreatedModule.GetType(readModule));
		}

		// Code that has a type that isn't a TypeDef, TypeRef or TypeSpec does what it does with null
		[Fact]
		public void CodeThatUsesTypesTreatsItLikeNoType() {
			var invalid = Invalid;
			var type = new TypeDefUser("Ns", "Type") { BaseType = invalid };

			Assert.False(type.IsValueType);
			Assert.False(type.IsEnum);
			Assert.False(type.IsDelegate);
			Assert.Null(invalid.GetBaseType());
			Assert.Null(Types.GetCorLibTypeSig(invalid));
			Assert.Empty(new MemberFinder().FindAll(new ModuleDefUser("Empty.dll")).TypeRefs);
			Assert.Equal("<<<NULL>>>", new FieldSig(new ClassSig(null)).ToString());
			Assert.False(TypeHelper.ContainsGenericParameter(new ClassSig(null)));
			Assert.False(new ClassSig(null).IsValueType);
		}
	}
}
