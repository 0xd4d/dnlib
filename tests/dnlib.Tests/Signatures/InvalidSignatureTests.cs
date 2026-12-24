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
	/// The signature of a method, field, property, generic method instantiation, member reference or stand-alone
	/// signature is never <c>null</c>. If it can't be read (invalid metadata), if it's not the kind of signature
	/// that's needed, or if it's set to <c>null</c>, it's an invalid signature:
	/// <see cref="CallingConventionSig.IsInvalid"/> is <c>true</c>. It has no types, it's only equal to another
	/// invalid signature and the writer reports an error when it finds it.
	/// </summary>
	public class InvalidSignatureTests {
		static readonly ModuleDefUser module = new ModuleDefUser("Test.dll");
		static ICorLibTypes Types => module.CorLibTypes;

		sealed class Helper : ISignatureWriterHelper {
			public List<string> Errors { get; } = new List<string>();
			public void Error(string message) => Errors.Add(message);
			public uint ToEncodedToken(ITypeDefOrRef typeDefOrRef) => 0;
		}

		[Fact]
		public void NewObjectsHaveAnInvalidSignature() {
			var method = new MethodDefUser("Method");
			var field = new FieldDefUser("Field");
			var property = new PropertyDefUser("Property");
			var methodSpec = new MethodSpecUser();
			var memberRef = new MemberRefUser(module, "Member");
			var standAloneSig = new StandAloneSigUser();

			Assert.True(method.MethodSig.IsInvalid);
			Assert.True(method.ReturnType.IsInvalid);
			Assert.Empty(method.MethodSig.Params);
			Assert.True(field.FieldSig.IsInvalid);
			Assert.True(field.FieldType.IsInvalid);
			Assert.True(property.PropertySig.IsInvalid);
			Assert.True(methodSpec.GenericInstMethodSig.IsInvalid);
			Assert.Empty(methodSpec.GenericInstMethodSig.GenericArguments);
			// The same object every time
			Assert.Same(method.MethodSig, method.MethodSig);
			Assert.Same(field.FieldSig, field.FieldSig);
			Assert.Same(property.PropertySig, property.PropertySig);
			Assert.Same(methodSpec.GenericInstMethodSig, methodSpec.GenericInstMethodSig);
			Assert.Same(memberRef.Signature, memberRef.Signature);
			Assert.Same(standAloneSig.Signature, standAloneSig.Signature);
		}

		// Most member references are method references, and most stand-alone signatures are the locals of a method
		[Fact]
		public void MemberRefWithoutASignatureIsAMethodRefAndAStandAloneSigHasLocals() {
			var memberRef = new MemberRefUser(module, "Member");
			var standAloneSig = new StandAloneSigUser();

			Assert.True(memberRef.Signature.IsInvalid);
			Assert.IsType<MethodSig>(memberRef.Signature);
			Assert.True(memberRef.IsMethodRef);
			Assert.False(memberRef.IsFieldRef);
			Assert.NotNull(memberRef.MethodSig);
			Assert.Null(memberRef.FieldSig);
			Assert.Throws<NullValueException>(() => memberRef.FieldSigOrThrow);
			Assert.Same(memberRef.Signature, memberRef.MethodSigOrThrow);

			Assert.True(standAloneSig.Signature.IsInvalid);
			var localSig = Assert.IsType<LocalSig>(standAloneSig.Signature);
			Assert.Same(localSig, standAloneSig.LocalSig);
			Assert.Null(standAloneSig.MethodSig);
			Assert.Empty(localSig.Locals);
		}

		[Fact]
		public void SettingASignatureToNullMakesItInvalid() {
			var method = new MethodDefUser("Method", MethodSig.CreateStatic(Types.Void));
			var field = new FieldDefUser("Field", new FieldSig(Types.Int32));
			var property = new PropertyDefUser("Property", PropertySig.CreateStatic(Types.Int32));
			var methodSpec = new MethodSpecUser(method, new GenericInstMethodSig(Types.Int32));
			var memberRef = new MemberRefUser(module, "Field", new FieldSig(Types.Int32));
			var standAloneSig = new StandAloneSigUser(MethodSig.CreateStatic(Types.Void));
			Assert.False(method.MethodSig.IsInvalid || field.FieldSig.IsInvalid || property.PropertySig.IsInvalid);
			Assert.False(methodSpec.GenericInstMethodSig.IsInvalid || memberRef.Signature.IsInvalid || standAloneSig.Signature.IsInvalid);

			method.MethodSig = null;
			field.FieldSig = null;
			property.PropertySig = null;
			methodSpec.GenericInstMethodSig = null;
			memberRef.Signature = null;
			standAloneSig.Signature = null;

			Assert.True(method.MethodSig.IsInvalid);
			Assert.True(field.FieldSig.IsInvalid);
			Assert.True(property.PropertySig.IsInvalid);
			Assert.True(methodSpec.GenericInstMethodSig.IsInvalid);
			Assert.True(memberRef.Signature.IsInvalid);
			Assert.True(memberRef.IsMethodRef);
			Assert.True(standAloneSig.Signature.IsInvalid);
			Assert.NotNull(standAloneSig.LocalSig);
		}

		// A member reference is a method or a field reference, a stand-alone signature has locals, a method
		// signature (calli) or a field signature. Another kind of signature can't be set.
		[Fact]
		public void SettingASignatureOfAnotherKindThrows() {
			var memberRef = new MemberRefUser(module, "Member", MethodSig.CreateStatic(Types.Void));
			var standAloneSig = new StandAloneSigUser(new LocalSig(Types.Int32));
			var oldMemberRefSig = memberRef.Signature;
			var oldStandAloneSig = standAloneSig.Signature;

			Assert.Throws<System.ArgumentException>(() => memberRef.Signature = new LocalSig(Types.Int32));
			Assert.Throws<System.ArgumentException>(() => memberRef.Signature = PropertySig.CreateStatic(Types.Int32));
			Assert.Throws<System.ArgumentException>(() => memberRef.Signature = new GenericInstMethodSig(Types.Int32));
			Assert.Throws<System.ArgumentException>(() => standAloneSig.Signature = PropertySig.CreateStatic(Types.Int32));
			Assert.Throws<System.ArgumentException>(() => standAloneSig.Signature = new GenericInstMethodSig(Types.Int32));
			// Nothing was changed
			Assert.Same(oldMemberRefSig, memberRef.Signature);
			Assert.Same(oldStandAloneSig, standAloneSig.Signature);

			var fieldSig = new FieldSig(Types.Int32);
			memberRef.Signature = fieldSig;
			standAloneSig.Signature = fieldSig;
			Assert.Same(fieldSig, memberRef.Signature);
			Assert.Same(fieldSig, standAloneSig.Signature);
		}

		// Setting the method signature of a field reference to null doesn't remove its field signature
		[Fact]
		public void SettingTheOtherKindToNullKeepsTheSignature() {
			var fieldSig = new FieldSig(Types.Int32);
			var methodSig = MethodSig.CreateStatic(Types.Void);
			var localSig = new LocalSig(Types.Int32);
			var fieldRef = new MemberRefUser(module, "Field", fieldSig);
			var methodRef = new MemberRefUser(module, "Method", methodSig);
			var locals = new StandAloneSigUser(localSig);
			var calli = new StandAloneSigUser(methodSig);

			fieldRef.MethodSig = null;
			methodRef.FieldSig = null;
			locals.MethodSig = null;
			calli.LocalSig = null;

			Assert.Same(fieldSig, fieldRef.Signature);
			Assert.Same(methodSig, methodRef.Signature);
			Assert.Same(localSig, locals.Signature);
			Assert.Same(methodSig, calli.Signature);

			fieldRef.FieldSig = null;
			Assert.True(fieldRef.Signature.IsInvalid);
			fieldRef.MethodSig = methodSig;
			Assert.Same(methodSig, fieldRef.Signature);
		}

		// An invalid signature that gets a type (or a local or generic argument) is a valid signature
		[Fact]
		public void InvalidSignatureIsValidOnceItHasATypeOrAnElement() {
			var method = new MethodDefUser("Method");
			var field = new FieldDefUser("Field");
			var property = new PropertyDefUser("Property");
			var methodSpec = new MethodSpecUser();
			var standAloneSig = new StandAloneSigUser();

			method.MethodSig.RetType = Types.Void;
			field.FieldType = Types.Int32;
			property.PropertySig.RetType = Types.Int32;
			methodSpec.GenericInstMethodSig.GenericArguments.Add(Types.Int32);
			standAloneSig.LocalSig!.Locals.Add(Types.Int32);

			Assert.False(method.MethodSig.IsInvalid);
			Assert.False(field.FieldSig.IsInvalid);
			Assert.Same(Types.Int32, field.FieldSig.Type);
			Assert.False(property.PropertySig.IsInvalid);
			Assert.False(methodSpec.GenericInstMethodSig.IsInvalid);
			Assert.False(standAloneSig.Signature.IsInvalid);
		}

		// The return type of a method without a valid signature can be set: the signature is then valid
		[Fact]
		public void SettingTheReturnTypeOfAMethodMakesItsSignatureValid() {
			var method = new MethodDefUser("Method");
			Assert.True(method.MethodSig.IsInvalid);

			method.ReturnType = Types.Int32;

			Assert.False(method.MethodSig.IsInvalid);
			Assert.Same(Types.Int32, method.MethodSig.RetType);
			Assert.Same(Types.Int32, method.ReturnType);
		}

		// An invalid signature isn't equal to a method, field or property of the runtime, also if the return
		// type isn't compared: it has no parameters, like a method without parameters
		[Fact]
		public void InvalidSignatureIsNotEqualToAReflectionMember() {
			var comparer = new SigComparer(SigComparerOptions.DontCompareReturnType);
			var staticMethod = typeof(System.GC).GetMethod(nameof(System.GC.Collect), System.Type.EmptyTypes);
			var field = typeof(string).GetField(nameof(string.Empty));
			var invalidMethodSig = new MethodDefUser("Method").MethodSig;
			var invalidFieldSig = new FieldDefUser("Field").FieldSig;

			Assert.False(comparer.Equals(invalidMethodSig, staticMethod));
			Assert.False(comparer.Equals(new MethodDefUser("Collect"), staticMethod));
			Assert.False(comparer.Equals(new FieldDefUser("Empty"), field));
			Assert.False(comparer.Equals(new MemberRefUser(module, "Collect"), staticMethod));
			// A signature of the user with the same content is compared
			Assert.True(comparer.Equals(new MethodSig(), staticMethod));
			Assert.True(invalidFieldSig.IsInvalid);
		}

		// The underlying type of an enum is the type of its first instance field with a valid signature
		[Fact]
		public void EnumFieldWithoutAValidSignatureIsIgnored() {
			var enumType = new TypeDefUser("Ns", "Enum", Types.GetTypeRef("System", "Enum"));
			enumType.Fields.Add(new FieldDefUser("bad") { Attributes = FieldAttributes.Public });
			Assert.Null(enumType.GetEnumUnderlyingType());

			enumType.Fields.Add(new FieldDefUser("value__", new FieldSig(Types.Int16)) { Attributes = FieldAttributes.Public });
			Assert.Same(Types.Int16, enumType.GetEnumUnderlyingType());
		}

		// A signature the user created is never invalid, also without types. Its types are the invalid type.
		[Fact]
		public void SignatureCreatedByTheUserIsNotInvalid() {
			Assert.False(new MethodSig().IsInvalid);
			Assert.True(new MethodSig().RetType.IsInvalid);
			Assert.False(new FieldSig().IsInvalid);
			Assert.False(new PropertySig().IsInvalid);
			Assert.False(new LocalSig().IsInvalid);
			Assert.False(new GenericInstMethodSig().IsInvalid);
			Assert.False(MethodSig.CreateStatic(null).IsInvalid);
		}

		[Fact]
		public void CloneOfAnInvalidSignatureIsInvalid() {
			Assert.True(new MethodDefUser("Method").MethodSig.Clone().IsInvalid);
			Assert.True(new FieldDefUser("Field").FieldSig.Clone().IsInvalid);
			Assert.True(new PropertyDefUser("Property").PropertySig.Clone().IsInvalid);
			Assert.True(new MethodSpecUser().GenericInstMethodSig.Clone().IsInvalid);
			Assert.True(new StandAloneSigUser().LocalSig!.Clone().IsInvalid);
			Assert.False(MethodSig.CreateStatic(Types.Void).Clone().IsInvalid);
		}

		// A function pointer has a method signature
		[Fact]
		public void FunctionPointerWithoutASignatureHasAnInvalidSignature() {
			Assert.True(new FnPtrSig(null).MethodSig.IsInvalid);
			// Another kind of signature can't be the signature of a function pointer
			Assert.Throws<System.ArgumentException>(() => new FnPtrSig(new FieldSig(Types.Int32)));
			Assert.Throws<System.ArgumentException>(() => new FnPtrSig(new LocalSig(Types.Int32)));
			var methodSig = MethodSig.CreateStatic(Types.Void);
			Assert.Same(methodSig, new FnPtrSig(methodSig).MethodSig);
			// The function pointer itself is a type that exists
			Assert.False(new FnPtrSig(null).IsInvalid);
		}

		[Fact]
		public void InvalidSignatureIsOnlyEqualToAnInvalidSignature() {
			var comparer = new SigComparer();
			var invalidMethod = new MethodDefUser("Method").MethodSig;
			var invalidField = new FieldDefUser("Field").FieldSig;
			var invalidLocals = new StandAloneSigUser().LocalSig;
			var invalidInstantiation = new MethodSpecUser().GenericInstMethodSig;

			Assert.True(comparer.Equals(invalidMethod, new MethodDefUser("Other").MethodSig));
			Assert.True(comparer.Equals(invalidField, new FieldDefUser("Other").FieldSig));
			Assert.True(comparer.Equals(invalidLocals, new StandAloneSigUser().LocalSig));
			Assert.True(comparer.Equals(invalidInstantiation, new MethodSpecUser().GenericInstMethodSig));
			Assert.True(comparer.Equals((CallingConventionSig)invalidMethod, invalidField));
			// A signature of the user with the same content isn't invalid
			Assert.False(comparer.Equals(invalidMethod, new MethodSig()));
			Assert.False(comparer.Equals(new MethodSig(), invalidMethod));
			Assert.False(comparer.Equals(invalidField, new FieldSig()));
			Assert.False(comparer.Equals(invalidLocals, new LocalSig()));
			Assert.False(comparer.Equals(invalidInstantiation, new GenericInstMethodSig()));
			Assert.False(comparer.Equals(invalidMethod, MethodSig.CreateStatic(Types.Void)));
			Assert.False(comparer.Equals(invalidMethod, (MethodSig?)null));
			// The hash code of null
			Assert.Equal(0, comparer.GetHashCode(invalidMethod));
			Assert.Equal(0, comparer.GetHashCode(invalidField));
			Assert.Equal(0, comparer.GetHashCode(invalidLocals));
			Assert.Equal(0, comparer.GetHashCode(invalidInstantiation));
			Assert.Equal(0, comparer.GetHashCode((CallingConventionSig)invalidMethod));
		}

		[Fact]
		public void ImporterKeepsAnInvalidSignature() {
			var importer = new Importer(new ModuleDefUser("Target.dll"));

			Assert.True(importer.Import(new MethodDefUser("Method").MethodSig).IsInvalid);
			Assert.True(importer.Import(new FieldDefUser("Field").FieldSig).IsInvalid);
			Assert.True(importer.Import(new PropertyDefUser("Property").PropertySig).IsInvalid);
			Assert.True(importer.Import(new MethodSpecUser().GenericInstMethodSig).IsInvalid);
			Assert.True(importer.Import(new StandAloneSigUser().LocalSig)!.IsInvalid);
			Assert.True(importer.Import(new MemberRefUser(module, "Member").Signature).IsInvalid);
			Assert.False(importer.Import(MethodSig.CreateStatic(Types.Void)).IsInvalid);
			var fnPtr = Assert.IsType<FnPtrSig>(importer.Import(new FnPtrSig(null)));
			Assert.True(fnPtr.MethodSig.IsInvalid);
		}

		// A field or method without a valid signature is imported as a reference with an invalid signature
		// of the same kind
		[Fact]
		public void ImportedMemberWithoutAValidSignatureKeepsItsKind() {
			var source = new ModuleDefUser("Source.dll");
			var type = new TypeDefUser("Ns", "Type", source.CorLibTypes.Object.TypeDefOrRef);
			source.Types.Add(type);
			var field = new FieldDefUser("Field");
			var method = new MethodDefUser("Method");
			type.Fields.Add(field);
			type.Methods.Add(method);
			var importer = new Importer(new ModuleDefUser("Target.dll"));

			var fieldRef = Assert.IsType<MemberRef>(importer.Import(field), exactMatch: false);
			var methodRef = Assert.IsType<MemberRef>(importer.Import(method), exactMatch: false);

			Assert.True(fieldRef.IsFieldRef);
			Assert.True(fieldRef.Signature.IsInvalid);
			Assert.True(methodRef.IsMethodRef);
			Assert.True(methodRef.Signature.IsInvalid);
		}

		[Fact]
		public void GenericSubstitutionKeepsAnInvalidSignature() {
			var typeArgs = new List<TypeSig> { Types.Int32 };

			Assert.True(GenericTypeArgsSubstitutor.Substitute(new MethodDefUser("Method").MethodSig, typeArgs).IsInvalid);
			Assert.True(GenericTypeArgsSubstitutor.Substitute(new FieldDefUser("Field").FieldSig, typeArgs).IsInvalid);
			Assert.True(GenericTypeArgsSubstitutor.Substitute(new PropertyDefUser("Property").PropertySig, typeArgs).IsInvalid);
			Assert.False(GenericTypeArgsSubstitutor.Substitute(new FieldSig(new GenericVar(0)), typeArgs).IsInvalid);
		}

		[Fact]
		public void ReaderCreatesAnInvalidSignatureIfTheBlobIsNotValid() {
			var compiled = CSharpCompiler.Compile(@"
public class C {
	public int Field;
	public int Property { get { return Field; } }
	public static T Generic<T>(T value) { return value; }
	public static string Method(string a) { int local = a.Length; return string.Concat(a, Generic<int>(local).ToString()); }
}");
			var patcher = new MetadataPatcher(compiled.Image);
			// A signature at offset 0 is the empty blob
			patcher.SetCell(Table.Field, patcher.FindRow(Table.Field, "Name", "Field"), "Signature", 0);
			patcher.SetCell(Table.Method, patcher.FindRow(Table.Method, "Name", "Method"), "Signature", 0);
			patcher.SetCell(Table.Property, patcher.FindRow(Table.Property, "Name", "Property"), "Type", 0);
			patcher.SetCell(Table.MethodSpec, 1, "Instantiation", 0);
			patcher.SetCell(Table.StandAloneSig, 1, "Signature", 0);
			uint concatRid = patcher.FindRow(Table.MemberRef, "Name", "Concat");
			patcher.SetCell(Table.MemberRef, concatRid, "Signature", 0);

			using (var readModule = ModuleDefMD.Load(patcher.ToArray())) {
				var type = readModule.Find("C", isReflectionName: true)!;
				var field = type.FindField("Field")!;
				var method = type.FindMethod("Method")!;
				var property = type.FindProperty("Property")!;
				var methodSpec = readModule.ResolveMethodSpec(1)!;
				var standAloneSig = readModule.ResolveStandAloneSig(1)!;
				var memberRef = readModule.ResolveMemberRef(concatRid)!;

				Assert.True(field.FieldSig.IsInvalid);
				Assert.True(field.FieldType.IsInvalid);
				Assert.True(method.MethodSig.IsInvalid);
				Assert.True(method.ReturnType.IsInvalid);
				Assert.Empty(method.Parameters);
				Assert.True(property.PropertySig.IsInvalid);
				Assert.True(methodSpec.GenericInstMethodSig.IsInvalid);
				Assert.True(standAloneSig.Signature.IsInvalid);
				Assert.IsType<LocalSig>(standAloneSig.Signature);
				Assert.True(memberRef.Signature.IsInvalid);
				Assert.True(memberRef.IsMethodRef);
				// A valid signature isn't invalid
				Assert.False(type.FindMethod("Generic")!.MethodSig.IsInvalid);
				// The method whose locals can't be read has no locals
				Assert.Empty(method.Body!.Variables);
			}
		}

		// The signature of a field must be a field signature, etc. The signature of another kind isn't used.
		[Fact]
		public void ReaderCreatesAnInvalidSignatureIfTheBlobIsAnotherKindOfSignature() {
			var compiled = CSharpCompiler.Compile(@"
public class C {
	public int Field;
	public int Property { get { return Field; } }
	public static T Generic<T>(T value) { return value; }
	public static string Method(string a) { int local = a.Length; return string.Concat(a, Generic<int>(local).ToString()); }
}");
			var patcher = new MetadataPatcher(compiled.Image);
			uint fieldRid = patcher.FindRow(Table.Field, "Name", "Field");
			uint methodRid = patcher.FindRow(Table.Method, "Name", "Method");
			uint propertyRid = patcher.FindRow(Table.Property, "Name", "Property");
			uint fieldSig = patcher.GetCell(Table.Field, fieldRid, "Signature");
			uint methodSig = patcher.GetCell(Table.Method, methodRid, "Signature");
			uint localSig = patcher.GetCell(Table.StandAloneSig, 1, "Signature");
			patcher.SetCell(Table.Field, fieldRid, "Signature", methodSig);
			patcher.SetCell(Table.Method, methodRid, "Signature", fieldSig);
			patcher.SetCell(Table.Property, propertyRid, "Type", fieldSig);
			patcher.SetCell(Table.MethodSpec, 1, "Instantiation", methodSig);
			uint concatRid = patcher.FindRow(Table.MemberRef, "Name", "Concat");
			patcher.SetCell(Table.MemberRef, concatRid, "Signature", localSig);

			using (var readModule = ModuleDefMD.Load(patcher.ToArray())) {
				var type = readModule.Find("C", isReflectionName: true)!;

				Assert.True(type.FindField("Field")!.FieldSig.IsInvalid);
				Assert.True(type.FindMethod("Method")!.MethodSig.IsInvalid);
				// Except this one, the CLR reads a property with a field signature
				Assert.Equal("System.Int32", type.FindProperty("Property")!.PropertySig.RetType.FullName);
				Assert.True(readModule.ResolveMethodSpec(1)!.GenericInstMethodSig.IsInvalid);
				var memberRef = readModule.ResolveMemberRef(concatRid)!;
				Assert.True(memberRef.Signature.IsInvalid);
				Assert.True(memberRef.IsMethodRef);
				// The locals signature is still valid
				Assert.False(readModule.ResolveStandAloneSig(1)!.Signature.IsInvalid);
			}
		}

		[Fact]
		public void InvalidSignatureHasNoName() {
			var type = new TypeDefUser("Ns", "Type");
			var method = new MethodDefUser("Method");
			var field = new FieldDefUser("Field");
			type.Methods.Add(method);
			type.Fields.Add(field);

			Assert.Equal("<<<NULL>>>", method.FullName);
			Assert.Equal("<<<NULL>>> Ns.Type::Field", field.FullName);
			Assert.Equal("<<<NULL>>>", new MemberRefUser(module, "Member").FullName);
		}

		[Fact]
		public void SignatureWriterReportsAnError() {
			var invalid = new CallingConventionSig[] {
				new MethodDefUser("Method").MethodSig,
				new FieldDefUser("Field").FieldSig,
				new PropertyDefUser("Property").PropertySig,
				new MethodSpecUser().GenericInstMethodSig,
				new StandAloneSigUser().Signature,
			};

			foreach (var sig in invalid) {
				var helper = new Helper();
				Assert.Empty(SignatureWriter.Write(helper, sig));
				Assert.Equal(new[] { "sig is invalid" }, helper.Errors);
			}
			// A function pointer without a valid method signature
			var fnPtrHelper = new Helper();
			SignatureWriter.Write(fnPtrHelper, new FnPtrSig(null));
			Assert.Equal(new[] { "sig is invalid" }, fnPtrHelper.Errors);
		}

		[Theory]
		[InlineData("method")]
		[InlineData("field")]
		[InlineData("property")]
		[InlineData("method reference")]
		[InlineData("generic method instantiation")]
		public void ModuleWithAnInvalidSignatureCanNotBeWritten(string what) {
			var created = new CreatedModule();
			var types = created.Module.CorLibTypes;
			var called = new MemberRefUser(created.Module, "Called", MethodSig.CreateStaticGeneric(1, types.Void), types.GetTypeRef("System", "Console"));
			switch (what) {
			case "method":
				created.Type.Methods.Add(new MethodDefUser("NoSignature") { Attributes = MethodAttributes.Static | MethodAttributes.Abstract });
				break;
			case "field":
				created.Type.Fields.Add(new FieldDefUser("NoSignature"));
				break;
			case "property":
				created.Type.Properties.Add(new PropertyDefUser("NoSignature"));
				break;
			case "method reference":
				created.AddMethod("Caller", OpCodes.Call.ToInstruction(new MemberRefUser(created.Module, "NoSignature", (MethodSig?)null, types.GetTypeRef("System", "Console"))), OpCodes.Ret.ToInstruction());
				break;
			case "generic method instantiation":
				created.AddMethod("Caller", OpCodes.Call.ToInstruction(new MethodSpecUser(called, null)), OpCodes.Ret.ToInstruction());
				break;
			}

			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains("CallingConventionSig is invalid", exception.Message, StringComparison.Ordinal);
		}

		// The names that the properties had before they had the type of their signature still exist. They're
		// obsolete and are the same as the new properties.
		[Fact]
		public void ObsoleteSignaturePropertiesAreTheNewProperties() {
#pragma warning disable CS0618 // Type or member is obsolete
			var method = new MethodDefUser("Method", MethodSig.CreateStatic(Types.Void));
			var field = new FieldDefUser("Field", new FieldSig(Types.Int32));
			var property = new PropertyDefUser("Property", PropertySig.CreateStatic(Types.Int32));
			var methodSpec = new MethodSpecUser(method, new GenericInstMethodSig(Types.Int32));
			var fnPtr = new FnPtrSig(MethodSig.CreateStatic(Types.Void));

			Assert.Same(method.MethodSig, method.Signature);
			Assert.Same(field.FieldSig, field.Signature);
			Assert.Same(property.PropertySig, property.Type);
			Assert.Same(methodSpec.GenericInstMethodSig, methodSpec.Instantiation);
			Assert.Same(fnPtr.MethodSig, fnPtr.Signature);

			var newMethodSig = MethodSig.CreateStatic(Types.Int32);
			method.Signature = newMethodSig;
			Assert.Same(newMethodSig, method.MethodSig);
			var newFieldSig = new FieldSig(Types.String);
			field.Signature = newFieldSig;
			Assert.Same(newFieldSig, field.FieldSig);
			var newPropertySig = PropertySig.CreateStatic(Types.String);
			property.Type = newPropertySig;
			Assert.Same(newPropertySig, property.PropertySig);
			var newInstantiation = new GenericInstMethodSig(Types.String);
			methodSpec.Instantiation = newInstantiation;
			Assert.Same(newInstantiation, methodSpec.GenericInstMethodSig);
#pragma warning restore CS0618
		}

		// Code that stops if there's no signature also stops if the signature is invalid
		[Fact]
		public void MembersWithoutAValidSignatureAreNotUsed() {
			var type = new TypeDefUser("Ns", "Type", Types.Object.TypeDefOrRef);
			module.Types.Add(type);
			try {
				var ctor = new MethodDefUser(".ctor") { Attributes = MethodAttributes.RTSpecialName | MethodAttributes.SpecialName };
				type.Methods.Add(ctor);
				var method = new MethodDefUser("Method");
				type.Methods.Add(method);

				// It's not known whether it has parameters
				Assert.Null(type.FindDefaultConstructor());
				Assert.Empty(method.Parameters);
				// A reference without a valid signature isn't resolved to the method without a valid signature
				Assert.Null(type.Resolve(new MemberRefUser(module, "Method", (MethodSig?)null, type)));
				// The stack isn't changed by a call to it
				int stack = 5;
				OpCodes.Call.ToInstruction(method).UpdateStack(ref stack);
				Assert.Equal(5, stack);
			}
			finally {
				module.Types.Remove(type);
			}
		}
	}
}
