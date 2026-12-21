// dnlib: See LICENSE.txt for more info

using System;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using dnlib.Tests.Writer;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// A reference that must exist is never <c>null</c>: the class of a <see cref="MemberRef"/>, the method of
	/// a <see cref="MethodSpec"/>, the constructor of a <see cref="CustomAttribute"/> and the implementation of
	/// an <see cref="ExportedType"/>. If its token can't be read (invalid metadata) or if it's set to
	/// <c>null</c>, it's an invalid object: <see cref="Extensions.IsInvalid(ICodedToken?)"/> returns
	/// <c>true</c>. There's one invalid object for each kind of reference, it's none of the classes the
	/// reference can be, it can't be changed and the writer reports an error when it finds it.
	/// </summary>
	public class InvalidReferenceTests {
		static readonly ModuleDefUser module = new ModuleDefUser("Test.dll");
		static ICorLibTypes Types => module.CorLibTypes;

		const string Source = @"
public class Attr : System.Attribute { }
public class C {
	public static T Generic<T>(T value) { return value; }
	[Attr]
	public static string Method(string a) { return string.Concat(a, Generic<int>(1).ToString()); }
}";

		[Fact]
		public void NewObjectsHaveInvalidReferences() {
			var memberRef = new MemberRefUser(module, "Member");
			var methodSpec = new MethodSpecUser();
			var attribute = new CustomAttribute(null);
			var exportedType = new ExportedTypeUser(module);

			Assert.True(memberRef.Class.IsInvalid());
			Assert.Null(memberRef.DeclaringType);
			Assert.True(methodSpec.Method.IsInvalid());
			Assert.Null(methodSpec.DeclaringType);
			Assert.True(attribute.Constructor.IsInvalid());
			Assert.Null(attribute.AttributeType);
			Assert.Equal("", attribute.TypeFullName);
			Assert.True(exportedType.Implementation.IsInvalid());
			// One object for each kind
			Assert.Same(methodSpec.Method, attribute.Constructor);
			Assert.Same(memberRef.Class, new ClassSig(null).TypeDefOrRef);
			Assert.Same(exportedType.Implementation, new ExportedTypeUser(module).Implementation);
		}

		[Fact]
		public void SettingAReferenceToNullMakesItInvalid() {
			var typeRef = new TypeRefUser(module, "Ns", "Type");
			var method = new MethodDefUser("Method", MethodSig.CreateStatic(Types.Void));
			var memberRef = new MemberRefUser(module, "Member", MethodSig.CreateStatic(Types.Void), typeRef);
			var methodSpec = new MethodSpecUser(method, new GenericInstMethodSig(Types.Int32));
			var attribute = new CustomAttribute(method);
			var exportedType = new ExportedTypeUser(module, 0, "Ns", "Type", TypeAttributes.Public, new AssemblyRefUser("Other"));
			Assert.False(memberRef.Class.IsInvalid() || methodSpec.Method.IsInvalid() || attribute.Constructor.IsInvalid() || exportedType.Implementation.IsInvalid());

			memberRef.Class = null;
			methodSpec.Method = null;
			attribute.Constructor = null;
			exportedType.Implementation = null;

			Assert.True(memberRef.Class.IsInvalid());
			Assert.True(methodSpec.Method.IsInvalid());
			Assert.True(attribute.Constructor.IsInvalid());
			Assert.True(exportedType.Implementation.IsInvalid());
		}

		// One method for every kind of invalid object: there's no ambiguity for an object that's more than one
		// kind of reference (a MethodDef is a MemberRef parent and a method), and it's also true for the invalid type
		[Fact]
		public void IsInvalidWorksForEveryKindOfObject() {
			var method = new MethodDefUser("Method");
			var type = new TypeDefUser("Type");

			Assert.False(method.IsInvalid());
			Assert.False(type.IsInvalid());
			Assert.False(new MemberRefUser(module, "Member").IsInvalid());
			Assert.False(((ICodedToken?)null).IsInvalid());
			Assert.False(((IMemberRefParent?)null).IsInvalid());
			Assert.False(Types.Int32.IsInvalid);
			Assert.True(new PtrSig(null).Next.IsInvalid);
			Assert.True(((ICodedToken)new PtrSig(null).Next).IsInvalid());
			Assert.False(((ICodedToken)Types.Int32).IsInvalid());
		}

		[Fact]
		public void InvalidMethodReferenceIsNotAMethodDefOrAMemberRef() {
			var invalid = new MethodSpecUser().Method;

			Assert.False(invalid is MethodDef || invalid is MemberRef);
			Assert.True(invalid.IsMethod);
			Assert.False(invalid.IsMethodDef || invalid.IsMemberRef || invalid.IsMethodSpec || invalid.IsType || invalid.IsField);
			Assert.Equal("<<<NULL>>>", invalid.FullName);
			Assert.Equal("<<<NULL>>>", invalid.Name.String);
			Assert.Same(invalid.Name, invalid.Name);
			Assert.Null(invalid.DeclaringType);
			Assert.Null(invalid.Module);
			Assert.Equal(0, invalid.NumberOfGenericParameters);
			Assert.Null(invalid.ResolveMethodDef());
			// Its signature is an invalid signature, a new one every time since a signature can be changed
			Assert.True(invalid.MethodSig!.IsInvalid);
			Assert.NotSame(invalid.MethodSig, invalid.MethodSig);
			Assert.True(invalid.MethodSigOrThrow.IsInvalid);
			// Its token can't be written
			Assert.True(invalid.MDToken.IsNull);
			Assert.False(CodedToken.MethodDefOrRef.Encode(invalid.MDToken, out _));
			Assert.False(CodedToken.CustomAttributeType.Encode(invalid.MDToken, out _));
			Assert.Equal(-1, invalid.MethodDefOrRefTag);
			Assert.Equal(-1, invalid.CustomAttributeTypeTag);
			Assert.Equal(-1, invalid.HasCustomAttributeTag);
			Assert.False(invalid.HasCustomAttributes);
			// It's no other kind of member and has no module or declaring type
			Assert.False(invalid.IsTypeSpec || invalid.IsTypeRef || invalid.IsTypeDef || invalid.IsFieldDef || invalid.IsPropertyDef || invalid.IsEventDef || invalid.IsGenericParam);
			Assert.Throws<NullValueException>(() => invalid.ModuleOrThrow);
			Assert.Throws<NullValueException>(() => invalid.DeclaringTypeOrThrow);
			Assert.Equal("<<<NULL>>>", invalid.ToString());
		}

		[Fact]
		public void InvalidObjectsCanNotBeChanged() {
			var method = new MethodSpecUser().Method;
			var implementation = new ExportedTypeUser(module).Implementation;

			method.Rid = 5;
			method.Name = "Name";
			method.MethodSig = MethodSig.CreateStatic(Types.Void);
			method.CustomAttributes.Add(new CustomAttribute(null));
			implementation.Rid = 5;
			implementation.Name = "Name";
			implementation.CustomAttributes.Add(new CustomAttribute(null));
			module.UpdateRowId(method);
			module.UpdateRowId(implementation);

			Assert.Equal(0U, method.Rid);
			Assert.Equal("<<<NULL>>>", method.Name.String);
			Assert.True(method.MethodSig.IsInvalid);
			Assert.Empty(method.CustomAttributes);
			Assert.Equal(0U, implementation.Rid);
			Assert.Equal("<<<NULL>>>", implementation.Name.String);
			Assert.Equal("<<<NULL>>>", implementation.FullName);
			Assert.Empty(implementation.CustomAttributes);
			Assert.True(implementation.MDToken.IsNull);
			Assert.False(CodedToken.Implementation.Encode(implementation.MDToken, out _));
			Assert.Equal(-1, implementation.ImplementationTag);
			Assert.False(implementation is FileDef || implementation is AssemblyRef || implementation is ExportedType);
			Assert.Equal(-1, implementation.HasCustomAttributeTag);
			Assert.False(implementation.HasCustomAttributes);
			Assert.Equal("<<<NULL>>>", implementation.ToString());
		}

		// A MethodSpec without a method has no name, its signature is the invalid signature of its method
		[Fact]
		public void MethodSpecWithoutAMethod() {
			var methodSpec = new MethodSpecUser(null, new GenericInstMethodSig(Types.Int32));
			IMethod method = methodSpec;

			Assert.Equal("<<<NULL>>>", methodSpec.FullName);
			Assert.Equal("<<<NULL>>>", methodSpec.Name.String);
			Assert.True(method.MethodSig!.IsInvalid);
			Assert.True(method.MethodSigOrThrow.IsInvalid);
			Assert.Null(methodSpec.Module);
			// The signature of a MethodSpec whose method is a field reference is null
			IMethod ofField = new MethodSpecUser(new MemberRefUser(module, "Field", new FieldSig(Types.Int32)));
			Assert.Null(ofField.MethodSig);
			Assert.Throws<NullValueException>(() => ofField.MethodSigOrThrow);
		}

		[Fact]
		public void ReaderCreatesInvalidReferencesIfATokenCanNotBeRead() {
			var compiled = CSharpCompiler.Compile(Source);
			var patcher = new MetadataPatcher(compiled.Image);
			uint concatRid = patcher.FindRow(Table.MemberRef, "Name", "Concat");
			// Rows that don't exist
			patcher.SetCell(Table.MemberRef, concatRid, "Class", (4000 << 3) | 1);
			patcher.SetCell(Table.MethodSpec, 1, "Method", (4000 << 1) | 1);
			uint attributeRid = 0;
			uint methodRid = patcher.FindRow(Table.Method, "Name", "Method");
			for (uint rid = 1; rid <= patcher.GetRowCount(Table.CustomAttribute); rid++) {
				// HasCustomAttribute: MethodDef has the tag 0
				if (patcher.GetCell(Table.CustomAttribute, rid, "Parent") == methodRid << 5)
					attributeRid = rid;
			}
			Assert.NotEqual(0U, attributeRid);
			patcher.SetCell(Table.CustomAttribute, attributeRid, "Type", (4000 << 3) | 2);

			using (var readModule = ModuleDefMD.Load(patcher.ToArray())) {
				var memberRef = readModule.ResolveMemberRef(concatRid)!;
				var methodSpec = readModule.ResolveMethodSpec(1)!;
				var method = readModule.Find("C", isReflectionName: true)!.FindMethod("Method")!;

				Assert.True(memberRef.Class.IsInvalid());
				Assert.Null(memberRef.DeclaringType);
				// The signature is still read
				Assert.True(memberRef.IsMethodRef);
				Assert.False(memberRef.Signature.IsInvalid);
				Assert.Equal("System.String Concat(System.String,System.String)", memberRef.FullName);
				Assert.True(methodSpec.Method.IsInvalid());
				Assert.False(methodSpec.GenericInstMethodSig.IsInvalid);
				var attribute = Assert.Single(method.CustomAttributes);
				Assert.True(attribute.Constructor.IsInvalid());
				Assert.True(attribute.IsRawBlob);
				Assert.Null(attribute.AttributeType);
				// The tokens are still not found
				Assert.Null(readModule.ResolveMemberRefParent((4000 << 3) | 1));
				Assert.Null(readModule.ResolveMethodDefOrRef((4000 << 1) | 1));
			}
		}

		[Fact]
		public void ComparerAndImporterTreatThemLikeNoReference() {
			var comparer = new SigComparer();
			var invalidMethod = new MethodSpecUser().Method;
			var method = new MethodDefUser("Method", MethodSig.CreateStatic(Types.Void));

			Assert.True(comparer.Equals((IMethod)invalidMethod, invalidMethod));
			Assert.False(comparer.Equals((IMethod)invalidMethod, method));
			Assert.False(comparer.Equals(method, (IMethod)invalidMethod));
			Assert.False(comparer.Equals((IMethod)invalidMethod, (IMethod?)null));
			Assert.Equal(comparer.GetHashCode((IMethod?)null), comparer.GetHashCode((IMethod)invalidMethod));
			// Two member references without a class
			Assert.True(comparer.Equals(new MemberRefUser(module, "M", MethodSig.CreateStatic(Types.Void)), new MemberRefUser(module, "M", MethodSig.CreateStatic(Types.Void))));

			var importer = new Importer(new ModuleDefUser("Target.dll"));
			Assert.Same(invalidMethod, importer.ImportOrNull((IMethod)invalidMethod));
			// A member reference without a class can't be imported
			Assert.Null(importer.ImportOrNull(new MemberRefUser(module, "M", MethodSig.CreateStatic(Types.Void))));
			// A MethodSpec without a method can't be imported either
			var specWithoutMethod = new MethodSpecUser(null, new GenericInstMethodSig(Types.Int32));
			Assert.Null(importer.ImportOrNull(specWithoutMethod));
			Assert.Throws<ImportException>(() => importer.Import(specWithoutMethod));
			Assert.Throws<ImportException>(() => importer.Import(new MemberRefUser(module, "M", MethodSig.CreateStatic(Types.Void))));
		}

		[Theory]
		[InlineData("member reference class", "MemberRefParent is invalid")]
		[InlineData("method spec method", "MethodDefOrRef is invalid")]
		[InlineData("custom attribute constructor", "Custom attribute ctor is invalid")]
		[InlineData("exported type implementation", "Implementation is invalid")]
		[InlineData("method operand", "MethodDefOrRef is invalid")]
		public void ModuleWithAnInvalidReferenceCanNotBeWritten(string what, string expectedError) {
			var created = new CreatedModule();
			var types = created.Module.CorLibTypes;
			switch (what) {
			case "member reference class":
				created.AddMethod("Caller", OpCodes.Call.ToInstruction(new MemberRefUser(created.Module, "Called", MethodSig.CreateStatic(types.Void))), OpCodes.Ret.ToInstruction());
				break;
			case "method spec method":
				created.AddMethod("Caller", OpCodes.Call.ToInstruction(new MethodSpecUser(null, new GenericInstMethodSig(types.Int32))), OpCodes.Ret.ToInstruction());
				break;
			case "custom attribute constructor":
				created.Type.CustomAttributes.Add(new CustomAttribute(null));
				break;
			case "exported type implementation":
				created.Module.ExportedTypes.Add(new ExportedTypeUser(created.Module, 0, "Ns", "Exported", TypeAttributes.Public, null));
				break;
			case "method operand":
				created.AddMethod("Caller", OpCodes.Call.ToInstruction(new MethodSpecUser().Method), OpCodes.Ret.ToInstruction());
				break;
			}

			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains(expectedError, exception.Message, StringComparison.Ordinal);
			// With a logger that doesn't throw, the module is written and can be read
			var stream = new System.IO.MemoryStream();
			created.Module.Write(stream, new ModuleWriterOptions(created.Module) { Logger = DummyLogger.NoThrowInstance });
			using (var readModule = ModuleDefMD.Load(stream.ToArray()))
				Assert.NotNull(CreatedModule.GetType(readModule));
		}

		// A MethodOverride is a struct: a method that was never set is also the invalid method reference, and two
		// instances without methods are equal
		[Fact]
		public void MethodOverrideWithoutMethodsHasInvalidMethodReferences() {
			var method = new MethodDefUser("Method", MethodSig.CreateStatic(Types.Void));
			var invalid = new MethodSpecUser().Method;
			var unset = default(MethodOverride);
			var fromNull = new MethodOverride(null, null);
			var fromInvalid = new MethodOverride(invalid, invalid);
			var withMethods = new MethodOverride(method, method);

			Assert.True(unset.MethodBody.IsInvalid());
			Assert.True(unset.MethodDeclaration.IsInvalid());
			Assert.Same(invalid, fromNull.MethodBody);
			Assert.Same(invalid, fromInvalid.MethodDeclaration);
			Assert.Equal(unset, fromNull);
			Assert.Equal(unset, fromInvalid);
			Assert.Equal(unset.GetHashCode(), fromInvalid.GetHashCode());
			Assert.NotEqual(unset, withMethods);
			Assert.Same(method, withMethods.MethodBody);
			Assert.Same(method, withMethods.MethodDeclaration);

			withMethods.MethodBody = null;
			withMethods.MethodDeclaration = invalid;
			Assert.True(withMethods.MethodBody.IsInvalid());
			Assert.Equal(unset, withMethods);
		}

		[Fact]
		public void ModuleWithAnOverrideWithoutAMethodCanNotBeWritten() {
			var created = new CreatedModule();
			var method = created.AddMethod("Method", OpCodes.Ret.ToInstruction());
			method.Overrides.Add(new MethodOverride(method, null));

			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains("MethodDefOrRef is invalid", exception.Message, StringComparison.Ordinal);
		}

		// Other libraries have their own subclasses that write the protected fields (eg. a debugger that reads
		// the metadata of a process). A field that's null is still an invalid object when it's read.
		sealed class OwnInterfaceImpl : InterfaceImpl {
			public OwnInterfaceImpl() => @interface = null;
		}
		sealed class OwnGenericParamConstraint : GenericParamConstraint {
			public OwnGenericParamConstraint() => constraint = null;
		}
		sealed class OwnMethodSpec : MethodSpec {
			public OwnMethodSpec() => method = null;
		}
		sealed class OwnMemberRef : MemberRef {
			public OwnMemberRef() {
				@class = null;
				signature = null;
			}
		}
		sealed class OwnExportedType : ExportedType {
			public OwnExportedType() {
				implementation = null;
				implementation_isInitialized = true;
			}
		}
		sealed class OwnTypeSpec : TypeSpec {
			public OwnTypeSpec() {
				typeSig = null;
				typeSigAndExtraData_isInitialized = true;
			}
		}
		sealed class OwnMethodBaseSig : MethodBaseSig {
			public OwnMethodBaseSig() {
				retType = null;
				parameters = new System.Collections.Generic.List<TypeSig>();
			}
		}

		[Fact]
		public void SubclassThatWritesNullToAFieldStillHasAnInvalidObject() {
			Assert.True(new OwnInterfaceImpl().Interface.IsInvalid());
			Assert.True(new OwnGenericParamConstraint().Constraint.IsInvalid());
			var methodSpec = new OwnMethodSpec();
			Assert.True(methodSpec.Method.IsInvalid());
			Assert.Equal("<<<NULL>>>", methodSpec.FullName);
			Assert.True(((IMethod)methodSpec).MethodSig!.IsInvalid);
			var memberRef = new OwnMemberRef();
			Assert.True(memberRef.Class.IsInvalid());
			Assert.Null(memberRef.DeclaringType);
			Assert.True(memberRef.Signature.IsInvalid);
			Assert.True(new OwnExportedType().Implementation.IsInvalid());
			Assert.True(new OwnTypeSpec().TypeSig.IsInvalid);
			Assert.True(new OwnMethodBaseSig().RetType.IsInvalid);
		}

		// The type of a security attribute and the type of a PDB import must exist too
		[Fact]
		public void SecurityAttributeAndPdbImportsWithoutATypeHaveTheInvalidTypeReference() {
			var typeRef = new TypeRefUser(module, "Ns", "Type");

			var securityAttribute = new SecurityAttribute(null);
			Assert.True(securityAttribute.AttributeType.IsInvalid());
			Assert.True(new SecurityAttribute().AttributeType.IsInvalid());
			// It has no name, like a custom attribute without a constructor
			Assert.Equal("", securityAttribute.TypeFullName);
			securityAttribute.AttributeType = typeRef;
			Assert.Same(typeRef, securityAttribute.AttributeType);
			Assert.Equal("Ns.Type", securityAttribute.TypeFullName);
			securityAttribute.AttributeType = null;
			Assert.True(securityAttribute.AttributeType.IsInvalid());

			Assert.True(new dnlib.DotNet.Pdb.PdbImportType().TargetType.IsInvalid());
			Assert.True(new dnlib.DotNet.Pdb.PdbImportType(null).TargetType.IsInvalid());
			Assert.True(new dnlib.DotNet.Pdb.PdbAliasType().TargetType.IsInvalid());
			Assert.True(new dnlib.DotNet.Pdb.PdbAliasType("Alias", null).TargetType.IsInvalid());
			var import = new dnlib.DotNet.Pdb.PdbImportType(typeRef) { TargetType = null };
			Assert.True(import.TargetType.IsInvalid());
		}

		// Values that are data and not references are empty, they're never null
		[Fact]
		public void HashesPublicKeyTokensAndConstantNamesAreNeverNull() {
			var assemblyRef = new AssemblyRefUser("Other");
			Assert.Empty(assemblyRef.Hash);
			Assert.NotNull(assemblyRef.PublicKeyOrToken);
			Assert.True(PublicKeyBase.IsNullOrEmpty2(assemblyRef.PublicKeyOrToken));
			Assert.Same(assemblyRef.PublicKeyOrToken, assemblyRef.PublicKeyOrToken);
			Assert.Throws<System.ArgumentNullException>(() => assemblyRef.PublicKeyOrToken = null!);
			assemblyRef.Hash = new byte[] { 1, 2 };
			Assert.Equal(new byte[] { 1, 2 }, assemblyRef.Hash);
			assemblyRef.Hash = null;
			Assert.Empty(assemblyRef.Hash);
			Assert.NotNull(new AssemblyRefUser("Other", new System.Version(1, 0, 0, 0), null).PublicKeyOrToken);

			var file = new FileDefUser("File.netmodule", FileAttributes.ContainsMetadata, null);
			Assert.Empty(file.HashValue);
			Assert.Empty(new LinkedResource("Resource", file, ManifestResourceAttributes.Public).Hash);
			file.HashValue = new byte[] { 3 };
			Assert.Equal(new byte[] { 3 }, file.HashValue);

			var constant = new dnlib.DotNet.Pdb.PdbConstant(null, Types.Int32, 1);
			Assert.Equal("", constant.Name);
			Assert.Equal("", new dnlib.DotNet.Pdb.PdbConstant().Name);
			constant.Name = "Name";
			constant.Name = null;
			Assert.Equal("", constant.Name);
			// The type of a variable is never null
			dnlib.DotNet.IVariable variable = new Local(null);
			Assert.True(variable.Type.IsInvalid);
		}

		// The hash of an assembly reference or of a file whose #Blob offset is invalid is an empty array too
		[Fact]
		public void HashWithAnInvalidBlobOffsetIsAnEmptyArray() {
			var created = new CreatedModule();
			var other = new AssemblyRefUser("Other", new System.Version(1, 0, 0, 0)) { Hash = new byte[] { 1, 2, 3 } };
			created.AddField("Field", new ClassSig(new TypeRefUser(created.Module, "Ns", "Type", other)));
			var file = new FileDefUser("Linked.bin", FileAttributes.ContainsNoMetadata, new byte[] { 4, 5, 6 });
			created.Module.Resources.Add(new LinkedResource("Linked", file, ManifestResourceAttributes.Public));
			var image = created.Write();
			var patcher = new MetadataPatcher(image);
			uint otherRid = patcher.FindRow(Table.AssemblyRef, "Name", "Other");
			using (var valid = ModuleDefMD.Load(image)) {
				Assert.Equal(new byte[] { 1, 2, 3 }, valid.ResolveAssemblyRef(otherRid)!.Hash);
				Assert.Equal(new byte[] { 4, 5, 6 }, valid.ResolveFile(1)!.HashValue);
			}
			// The biggest offset the column can have: it's after the end of the #Blob heap
			patcher.SetCell(Table.AssemblyRef, otherRid, "HashValue", patcher.GetMaxCellValue(Table.AssemblyRef, "HashValue"));
			patcher.SetCell(Table.File, 1, "HashValue", patcher.GetMaxCellValue(Table.File, "HashValue"));

			byte[] written;
			using (var readModule = ModuleDefMD.Load(patcher.ToArray())) {
				// The blob can't be read
				Assert.Null(readModule.ReadBlob(new MDToken(Table.File, 1).Raw));
				var assemblyRef = readModule.ResolveAssemblyRef(otherRid)!;
				Assert.NotNull(assemblyRef.Hash);
				Assert.Empty(assemblyRef.Hash);
				var readFile = readModule.ResolveFile(1)!;
				Assert.NotNull(readFile.HashValue);
				Assert.Empty(readFile.HashValue);
				var linked = Assert.IsType<LinkedResource>(readModule.Resources.Single(a => a.Name == "Linked"), exactMatch: false);
				Assert.Empty(linked.Hash);
				// It's written as no hash
				var stream = new System.IO.MemoryStream();
				readModule.Write(stream);
				written = stream.ToArray();
			}
			var writtenPatcher = new MetadataPatcher(written);
			Assert.Equal(0U, writtenPatcher.GetCell(Table.AssemblyRef, writtenPatcher.FindRow(Table.AssemblyRef, "Name", "Other"), "HashValue"));
			Assert.Equal(0U, writtenPatcher.GetCell(Table.File, 1, "HashValue"));
		}

		// These can be null in a valid module, so their OrThrow property throws a NullValueException
		[Fact]
		public void OptionalValuesThrowANullValueException() {
			var handler = new ExceptionHandler(ExceptionHandlerType.Finally);
			var typeRef = new TypeRefUser(module, "Ns", "Type");
			var emptyModule = new ModuleDefUser("Empty.dll");
			emptyModule.Types.Clear();

			Assert.Throws<NullValueException>(() => handler.CatchTypeOrThrow);
			Assert.Throws<NullValueException>(() => handler.FilterStartOrThrow);
			Assert.Throws<NullValueException>(() => typeRef.ResolutionScopeOrThrow);
			Assert.Throws<NullValueException>(() => new dnlib.DotNet.Pdb.PdbMethod().ScopeOrThrow);
			Assert.Throws<NullValueException>(() => new AssemblyDefUser("Asm").ManifestModuleOrThrow);
			Assert.Throws<NullValueException>(() => emptyModule.GlobalTypeOrThrow);
			// These must exist, they're only null if the metadata is invalid or the object isn't initialized
			Assert.Throws<InvalidMetadataException>(() => handler.TryStartOrThrow);
			Assert.Throws<InvalidMetadataException>(() => handler.HandlerStartOrThrow);
			Assert.Throws<InvalidMetadataException>(() => new ImplMapUser().ModuleOrThrow);
		}
	}
}
