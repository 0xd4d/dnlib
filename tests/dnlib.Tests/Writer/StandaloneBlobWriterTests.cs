// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// The writers of the blobs in the metadata can be used without writing a module: <see cref="SignatureWriter"/>,
	/// <see cref="CustomAttributeWriter"/>, <see cref="MarshalBlobWriter"/> and <see cref="DeclSecurityWriter"/>
	/// return the bytes of one blob. Every blob of a compiled module is read and written again: the bytes
	/// must be the bytes the compiler wrote.
	/// </summary>
	public class StandaloneBlobWriterTests {
		static readonly ModuleDefMD module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);

		// What a blob writer needs to know: the token of a type in the module that the blob is written for,
		// and whether a type name in a custom attribute needs its assembly
		sealed class Helper : ICustomAttributeWriterHelper, ISignatureWriterHelper {
			public List<string> Errors { get; } = new List<string>();

			public void Error(string message) => Errors.Add(message);

			// The compiler writes the assembly of every type that isn't in the module. If this is true, a type
			// of the core library has no assembly either (the runtime looks for a type there too).
			public bool ShortNamesOfCoreLibraryTypes { get; set; }

			public bool MustUseAssemblyName(IType? type) => FullNameFactory.MustUseAssemblyName(module, type, allowCorlib: ShortNamesOfCoreLibraryTypes);

			public uint ToEncodedToken(ITypeDefOrRef typeDefOrRef) {
				Assert.True(CodedToken.TypeDefOrRef.Encode(typeDefOrRef.MDToken, out uint encodedToken));
				return encodedToken;
			}
		}

		public static TheoryData<Table, string> SignatureColumns => new TheoryData<Table, string> {
			{ Table.Field, "Signature" },
			{ Table.Method, "Signature" },
			{ Table.MemberRef, "Signature" },
			{ Table.StandAloneSig, "Signature" },
			{ Table.Property, "Type" },
			{ Table.MethodSpec, "Instantiation" },
		};

		static uint ReadCell(Table table, uint rid, string columnName) {
			var mdTable = module.TablesStream.Get(table)!;
			for (int i = 0; i < mdTable.Columns.Count; i++) {
				if (mdTable.Columns[i].Name == columnName) {
					Assert.True(module.TablesStream.TryReadColumn(mdTable, rid, i, out uint value));
					return value;
				}
			}
			Assert.Fail($"{table} has no column {columnName}");
			return 0;
		}

		[Theory, MemberData(nameof(SignatureColumns))]
		public void SignatureIsWrittenAsItWasRead(Table table, string column) {
			uint rows = module.TablesStream.Get(table)!.Rows;
			Assert.True(rows > 0);
			for (uint rid = 1; rid <= rows; rid++) {
				uint offset = ReadCell(table, rid, column);
				var signature = module.ReadSignature(offset);
				Assert.NotNull(signature);
				var helper = new Helper();

				var written = SignatureWriter.Write(helper, signature);

				Assert.Empty(helper.Errors);
				Assert.True(module.BlobStream.Read(offset).SequenceEqual(written), $"{table} row {rid}: {signature}");
			}
		}

		[Fact]
		public void TypeSignatureIsWrittenAsItWasRead() {
			uint rows = module.TablesStream.TypeSpecTable.Rows;
			Assert.True(rows > 0);
			for (uint rid = 1; rid <= rows; rid++) {
				uint offset = ReadCell(Table.TypeSpec, rid, "Signature");
				var signature = module.ReadTypeSignature(offset);
				Assert.NotNull(signature);
				var helper = new Helper();

				var written = SignatureWriter.Write(helper, signature);

				Assert.Empty(helper.Errors);
				Assert.True(module.BlobStream.Read(offset).SequenceEqual(written), $"TypeSpec row {rid}: {signature}");
			}
		}

		// The writer reports the error and writes a type so that the blob is valid
		[Fact]
		public void SignatureThatIsNullIsAnError() {
			var helper = new Helper();

			Assert.Equal(new byte[] { (byte)ElementType.Boolean }, SignatureWriter.Write(helper, (TypeSig?)null));
			Assert.Equal(new[] { "TypeSig is null" }, helper.Errors);
			SignatureWriter.Write(helper, (CallingConventionSig?)null);
			Assert.Equal(2, helper.Errors.Count);
		}

		// Fixed in this commit: a sentinel after the last param (a vararg call site without extra arguments) was read as
		// extra data, not as an empty ParamsAfterSentinel, and an empty ParamsAfterSentinel was written like null (no
		// sentinel). The reader and the writer now agree: a sentinel <=> ParamsAfterSentinel isn't null.
		[Fact]
		public void SentinelWithoutParamsAfterItIsAnEmptyListAndIsWrittenAgain() {
			// vararg void(int32, ...)
			var blob = new byte[] { (byte)CallingConvention.VarArg, 1, (byte)ElementType.Void, (byte)ElementType.I4, (byte)ElementType.Sentinel };
			var helper = new Helper();

			var signature = Assert.IsType<MethodSig>(SignatureReader.ReadSig(module, blob));

			Assert.NotNull(signature.ParamsAfterSentinel);
			Assert.Empty(signature.ParamsAfterSentinel);
			Assert.Null(signature.ExtraData);
			Assert.Equal(blob, SignatureWriter.Write(helper, signature));

			var created = new MethodSig(CallingConvention.VarArg, 0, module.CorLibTypes.Void, new TypeSig[] { module.CorLibTypes.Int32 }, Array.Empty<TypeSig>());
			Assert.Equal(blob, SignatureWriter.Write(helper, created));
			Assert.Empty(helper.Errors);
		}

		// A function pointer's signature ends after its last param, like in the CLR (SigParser::SkipSignature()): a
		// sentinel after it is the sentinel of the signature that has the function pointer, not a sentinel without
		// params of the function pointer's signature.
		[Theory]
		// vararg void(method void *(), ..., int32)
		[InlineData(new byte[] { 0x05, 2, 0x01, 0x1B, 0x00, 0, 0x01, 0x41, 0x08 }, 1, 1)]
		// vararg void(int32, method void *(int32), ..., int32)
		[InlineData(new byte[] { 0x05, 3, 0x01, 0x08, 0x1B, 0x00, 1, 0x01, 0x08, 0x41, 0x08 }, 2, 1)]
		// vararg void(method vararg void *(int32), ...): the sentinel after the last param
		[InlineData(new byte[] { 0x05, 1, 0x01, 0x1B, 0x05, 1, 0x01, 0x08, 0x41 }, 1, 0)]
		public void SentinelAfterAFunctionPointerIsTheSentinelOfTheOuterSignature(byte[] blob, int paramCount, int paramsAfterSentinelCount) {
			var helper = new Helper();

			var signature = Assert.IsType<MethodSig>(SignatureReader.ReadSig(module, blob));

			Assert.Equal(paramCount, signature.Params.Count);
			Assert.NotNull(signature.ParamsAfterSentinel);
			Assert.Equal(paramsAfterSentinelCount, signature.ParamsAfterSentinel.Count);
			var fnPtr = Assert.IsType<FnPtrSig>(signature.Params[paramCount - 1]);
			Assert.Null(fnPtr.MethodSig!.ParamsAfterSentinel);
			Assert.Null(signature.ExtraData);
			Assert.Equal(blob, SignatureWriter.Write(helper, signature));
			Assert.Empty(helper.Errors);
		}

		// A sentinel in a function pointer's signature is still read: it's before one of its params
		[Fact]
		public void SentinelInAFunctionPointersSignatureIsItsSentinel() {
			// void(method vararg void *(int32, ..., int64))
			var blob = new byte[] { 0x00, 1, 0x01, 0x1B, 0x05, 2, 0x01, 0x08, 0x41, 0x0A };
			var helper = new Helper();

			var signature = Assert.IsType<MethodSig>(SignatureReader.ReadSig(module, blob));

			Assert.Null(signature.ParamsAfterSentinel);
			var fnPtrSig = Assert.IsType<FnPtrSig>(Assert.Single(signature.Params)).MethodSig!;
			Assert.Single(fnPtrSig.Params);
			Assert.Equal(ElementType.I8, Assert.Single(fnPtrSig.ParamsAfterSentinel!).ElementType);
			Assert.Equal(blob, SignatureWriter.Write(helper, signature));
			Assert.Empty(helper.Errors);
		}

		// The types of the runtime's own signatures: a fixed size array (ValueArray, type, size) and a type of another
		// module (Module, module number, type). They're read again.
		[Fact]
		public void ValueArrayAndModuleSignaturesAreWritten() {
			var helper = new Helper();
			var valueArray = new ValueArraySig(module.CorLibTypes.Int32, 3);
			var moduleSig = new ModuleSig(2, module.CorLibTypes.String);

			var valueArrayBytes = SignatureWriter.Write(helper, valueArray);
			var moduleBytes = SignatureWriter.Write(helper, moduleSig);

			Assert.Empty(helper.Errors);
			Assert.Equal(new byte[] { (byte)ElementType.ValueArray, (byte)ElementType.I4, 3 }, valueArrayBytes);
			Assert.Equal(new byte[] { (byte)ElementType.Module, 2, (byte)ElementType.String }, moduleBytes);
			Assert.Equal(3U, Assert.IsType<ValueArraySig>(SignatureReader.ReadTypeSig(module, valueArrayBytes)).Size);
			Assert.Equal(2U, Assert.IsType<ModuleSig>(SignatureReader.ReadTypeSig(module, moduleBytes)).Index);
		}

		// A helper that returns a coded token that doesn't fit in a compressed number (29 bits)
		sealed class TooBigTokenHelper : ISignatureWriterHelper {
			public List<string> Errors { get; } = new List<string>();
			public void Error(string message) => Errors.Add(message);
			public bool MustUseAssemblyName(IType? type) => false;
			public uint ToEncodedToken(ITypeDefOrRef typeDefOrRef) => 0x20000000;
		}

		// A token that the helper returns is written as a compressed number. A token that's too big is an error, 0
		// is written.
		[Fact]
		public void TokenThatIsTooBigIsAnError() {
			var helper = new TooBigTokenHelper();

			var written = SignatureWriter.Write(helper, new ClassSig(module.CorLibTypes.Object.TypeDefOrRef));

			Assert.Equal(new byte[] { (byte)ElementType.Class, 0 }, written);
			Assert.Equal(new[] { "Encoded token doesn't fit in 29 bits" }, helper.Errors);
		}

		// A signature of a class that isn't a method, field, property, local or generic instance signature
		sealed class OtherSig : CallingConventionSig {
			public OtherSig() : base((CallingConvention)0x0E) { }
		}

		// A signature that isn't one of dnlib's signature classes is an error: only its calling convention is written
		[Fact]
		public void SignatureOfAnotherClassIsAnError() {
			var helper = new Helper();

			Assert.Equal(new byte[] { 0x0E }, SignatureWriter.Write(helper, new OtherSig()));
			Assert.Equal(new[] { "Unknown calling convention sig" }, helper.Errors);
		}

		// The sizes and lower bounds of an array are compressed numbers: a size has 29 bits, a lower bound is
		// between -2^28 and 2^28-1. A value that doesn't fit is an error, the biggest (or smallest) value is written.
		[Theory]
		[InlineData(0x20000000U, 0, "UInt32 value is too big and can't be compressed")]
		[InlineData(1U, -0x10000001, "Int32 value is too small and can't be compressed.")]
		[InlineData(1U, 0x10000000, "Int32 value is too big and can't be compressed.")]
		public void ArraySizeOrLowerBoundThatCanNotBeCompressedIsAnError(uint size, int lowerBound, string expectedError) {
			var helper = new Helper();

			var written = SignatureWriter.Write(helper, new ArraySig(module.CorLibTypes.Int32, 1U, new[] { size }, new[] { lowerBound }));

			Assert.Equal(new[] { expectedError }, helper.Errors);
			var array = Assert.IsType<ArraySig>(SignatureReader.ReadTypeSig(module, written));
			Assert.Equal(Math.Min(size, 0x1FFFFFFFU), array.Sizes.Single());
			Assert.Equal(Math.Max(Math.Min(lowerBound, 0x0FFFFFFF), -0x10000000), array.LowerBounds.Single());
		}

		// A type whose element type is the address of a runtime type: dnlib has no class for it
		sealed class InternalSig : LeafSig {
			public override ElementType ElementType => ElementType.Internal;
		}

		// Signatures that can't be written: the writer reports an error and writes something in their place
		[Fact]
		public void SignaturesThatCanNotBeWrittenAreErrors() {
			void AssertError(Func<Helper, byte[]> write, string expectedError) {
				var helper = new Helper();
				write(helper);
				Assert.Contains(helper.Errors, a => a.Contains(expectedError));
			}
			var types = module.CorLibTypes;
			TypeSig deep = types.Int32;
			for (int i = 0; i < 200; i++)
				deep = new SZArraySig(deep);

			// A type of the runtime that can't be in a file (an address)
			AssertError(a => SignatureWriter.Write(a, new InternalSig()), "Unknown or unsupported element type");
			AssertError(a => SignatureWriter.Write(a, deep), "Infinite recursion");
			// A method, field and local signature in a signature too deep
			AssertError(a => SignatureWriter.Write(a, new FieldSig(deep)), "Infinite recursion");
			AssertError(a => SignatureWriter.Write(a, MethodSig.CreateStatic(deep)), "Infinite recursion");
			AssertError(a => SignatureWriter.Write(a, new LocalSig(deep)), "Infinite recursion");
			AssertError(a => SignatureWriter.Write(a, new GenericInstMethodSig(deep)), "Infinite recursion");
			// A method signature with function pointers in function pointers
			TypeSig deepFnPtr = types.Int32;
			for (int i = 0; i < 200; i++)
				deepFnPtr = new FnPtrSig(MethodSig.CreateStatic(deepFnPtr));
			AssertError(a => SignatureWriter.Write(a, MethodSig.CreateStatic(deepFnPtr)), "Infinite recursion");
			// A class without a type
			var helper = new Helper();
			Assert.Equal(new byte[] { (byte)ElementType.Class, 0 }, SignatureWriter.Write(helper, new ClassSig(null)));
		}

		// Found by mutation testing: what's written in the place of something that can't be written, and that there's
		// one error with the right text
		[Fact]
		public void TypeThatCanNotBeWrittenIsWrittenAsBoolean() {
			var types = module.CorLibTypes;
			var helper = new Helper();
			Assert.Equal(new byte[] { (byte)ElementType.Boolean }, SignatureWriter.Write(helper, new InternalSig()));
			Assert.Equal(new[] { "Unknown or unsupported element type" }, helper.Errors);

			// The types before the one that's nested too deeply are written
			TypeSig deep = types.Int32;
			for (int i = 0; i < 200; i++)
				deep = new SZArraySig(deep);
			helper = new Helper();
			var written = SignatureWriter.Write(helper, deep);
			Assert.Equal(new[] { "Infinite recursion" }, helper.Errors);
			Assert.InRange(written.Length, 2, 200);
			Assert.All(written.Take(written.Length - 1), a => Assert.Equal((byte)ElementType.SZArray, a));
			Assert.Equal((byte)ElementType.Boolean, written[written.Length - 1]);

			helper = new Helper();
			Assert.Equal(new byte[] { (byte)ElementType.Class, 0 }, SignatureWriter.Write(helper, new ClassSig(null)));
			Assert.Equal(new[] { "TypeDefOrRef is invalid" }, helper.Errors);
		}

		// Nothing is written for the signature of a function pointer that has no valid signature
		[Fact]
		public void FunctionPointerWithoutAValidSignatureIsOnlyItsElementType() {
			var helper = new Helper();
			var fnPtr = new FnPtrSig(null);
			Assert.True(fnPtr.MethodSig.IsInvalid);

			Assert.Equal(new byte[] { (byte)ElementType.FnPtr }, SignatureWriter.Write(helper, fnPtr));
			Assert.Equal(new[] { "sig is invalid" }, helper.Errors);
		}

		// Only the nesting is limited, not the number of signatures in a signature
		[Fact]
		public void SignatureCanHaveManyFunctionPointers() {
			var types = module.CorLibTypes;
			var signature = MethodSig.CreateStatic(types.Void);
			for (int i = 0; i < 300; i++)
				signature.Params.Add(new FnPtrSig(MethodSig.CreateStatic(types.Void)));
			var helper = new Helper();

			var written = SignatureWriter.Write(helper, signature);

			Assert.Empty(helper.Errors);
			// The calling convention, 300 as a compressed integer, void, then 300 x 'method void *()'
			var expected = new List<byte> { 0, 0x81, 0x2C, (byte)ElementType.Void };
			for (int i = 0; i < 300; i++)
				expected.AddRange(new byte[] { (byte)ElementType.FnPtr, 0, 0, (byte)ElementType.Void });
			Assert.Equal(expected.ToArray(), written);
		}

		[Fact]
		public void CustomAttributeIsWrittenAsItWasRead() {
			uint rows = module.TablesStream.CustomAttributeTable.Rows;
			Assert.True(rows > 20);
			for (uint rid = 1; rid <= rows; rid++) {
				var attribute = module.ReadCustomAttribute(rid);
				Assert.NotNull(attribute);
				var helper = new Helper();

				var written = CustomAttributeWriter.Write(helper, attribute);

				Assert.Empty(helper.Errors);
				var original = module.ReadBlob(new MDToken(Table.CustomAttribute, rid).Raw);
				Assert.True(original.SequenceEqual(written), $"CustomAttribute row {rid}: {attribute.TypeFullName}");
			}
		}

		// An attribute whose argument is typeof(List<>): a type argument is written as the name of the type
		[Fact]
		public void TypeNameInACustomAttributeHasItsAssemblyIfTheHelperSaysSo() {
			var attribute = module.GetTypes().SelectMany(a => a.CustomAttributes).First(a =>
				a.ConstructorArguments.Count == 1 && a.ConstructorArguments[0].Value is TypeSig type && type.TypeName == "List`1");
			string coreLibrary = module.CorLibTypes.AssemblyRef.FullName;

			string withAssembly = System.Text.Encoding.UTF8.GetString(CustomAttributeWriter.Write(new Helper(), attribute));
			string withoutAssembly = System.Text.Encoding.UTF8.GetString(CustomAttributeWriter.Write(new Helper { ShortNamesOfCoreLibraryTypes = true }, attribute));

			Assert.Contains("System.Collections.Generic.List`1, " + coreLibrary, withAssembly, StringComparison.Ordinal);
			Assert.Contains("System.Collections.Generic.List`1", withoutAssembly, StringComparison.Ordinal);
			Assert.DoesNotContain(coreLibrary, withoutAssembly, StringComparison.Ordinal);
		}

		// A string argument that's a System.String is UTF-8, but half a surrogate pair is kept (3 bytes) as the
		// compiler writes it
		[Fact]
		public void StringArgumentWithHalfASurrogatePairIsUtf8() {
			var helper = new Helper();
			var types = module.CorLibTypes;
			var constructor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(types.Void, types.String), types.GetTypeRef("System", "SomeAttribute"));
			var attribute = new CustomAttribute(constructor);
			attribute.ConstructorArguments.Add(new CAArgument(types.String, "\u00e9\uD800"));

			var written = CustomAttributeWriter.Write(helper, attribute);

			Assert.Empty(helper.Errors);
			// The prolog, the string's length and its bytes, and no named arguments
			Assert.Equal(new byte[] { 1, 0, 5, 0xC3, 0xA9, 0xED, 0xA0, 0x80, 0, 0 }, written);
		}

		[Fact]
		public void CustomAttributeThatIsNullIsAnEmptyBlob() {
			var helper = new Helper();

			Assert.Empty(CustomAttributeWriter.Write(helper, (CustomAttribute?)null));
		}

		// The owner of a FieldMarshal row is a field or a parameter
		[Fact]
		public void MarshalTypeIsWrittenAsItWasRead() {
			uint rows = module.TablesStream.FieldMarshalTable.Rows;
			Assert.True(rows > 0);
			for (uint rid = 1; rid <= rows; rid++) {
				Assert.True(module.TablesStream.TryReadFieldMarshalRow(rid, out var row));
				Assert.True(CodedToken.HasFieldMarshal.Decode(row.Parent, out MDToken parent));
				var owner = Assert.IsType<IHasFieldMarshal>(module.ResolveToken(parent), exactMatch: false);
				Assert.NotNull(owner.MarshalType);
				var helper = new Helper();

				var written = MarshalBlobWriter.Write(module, owner.MarshalType, helper);

				Assert.Empty(helper.Errors);
				Assert.True(module.BlobStream.Read(row.NativeType).SequenceEqual(written), $"FieldMarshal row {rid}: {owner.MarshalType}");
			}
			Assert.Null(MarshalBlobWriter.Write(module, null, new Helper()));
		}

		[Fact]
		public void SecurityAttributesAreWrittenAsTheyWereRead() {
			uint rows = module.TablesStream.DeclSecurityTable.Rows;
			Assert.True(rows > 0);
			for (uint rid = 1; rid <= rows; rid++) {
				var declSecurity = module.ResolveDeclSecurity(rid)!;
				Assert.NotEmpty(declSecurity.SecurityAttributes);
				var helper = new Helper();

				var written = DeclSecurityWriter.Write(module, declSecurity.SecurityAttributes, helper);

				Assert.Empty(helper.Errors);
				Assert.True(module.ReadBlob(declSecurity.MDToken.Raw).SequenceEqual(written), $"DeclSecurity row {rid}");
			}
		}

		// Security attributes in the binary format: '.', the number of attributes, and for each its type and named
		// arguments. Null is no attributes. A null attribute is an error, an attribute without a name and without
		// named arguments is written. An error in a named argument is reported.
		[Fact]
		public void SecurityAttributesThatAreNullAreErrors() {
			var helper = new Helper();
			Assert.Equal(new byte[] { (byte)'.', 0 }, DeclSecurityWriter.Write(module, null, helper));
			Assert.Empty(helper.Errors);

			var written = DeclSecurityWriter.Write(module, new SecurityAttribute[] { null! }, helper);
			Assert.Equal(new byte[] { (byte)'.', 1, 0, 1, 0 }, written);
			Assert.Equal(new[] { "SecurityAttribute is null" }, helper.Errors);

			helper.Errors.Clear();
			var attribute = new SecurityAttribute(module.CorLibTypes.GetTypeRef("System.Security.Permissions", "SecurityPermissionAttribute"));
			attribute.NamedArguments.Add(null!);
			DeclSecurityWriter.Write(module, new[] { attribute }, helper);
			Assert.Equal(new[] { "Custom attribute named arg is null" }, helper.Errors);
		}

		// The bytes before and after the arguments of an attribute without named arguments
		static readonly byte[] prolog = { 1, 0 };
		static readonly byte[] noNamedArguments = { 0, 0 };

		static byte[] Concat(params byte[][] parts) => parts.SelectMany(a => a).ToArray();

		// A reference to a constructor of an attribute class that doesn't exist: only its signature is needed
		static MemberRef CreateConstructor(params TypeSig[] parameters) {
			var types = module.CorLibTypes;
			return new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(types.Void, parameters), types.GetTypeRef("System", "SomeAttribute"));
		}

		static CustomAttribute CreateAttribute(TypeSig parameter, CAArgument argument) {
			var attribute = new CustomAttribute(CreateConstructor(parameter));
			attribute.ConstructorArguments.Add(argument);
			return attribute;
		}

		// Found by mutation testing: the error of a null custom attribute wasn't checked
		[Fact]
		public void CustomAttributeThatIsNullIsAnError() {
			var helper = new Helper();

			CustomAttributeWriter.Write(helper, (CustomAttribute?)null);

			Assert.Equal(new[] { "The custom attribute is null" }, helper.Errors);
		}

		// Found by mutation testing: a raw attribute with named arguments (and no constructor arguments) wasn't tested.
		// It's an error, and only the raw bytes are written.
		[Fact]
		public void RawAttributeWithNamedArgumentsIsAnError() {
			var types = module.CorLibTypes;
			var rawData = new byte[] { 1, 0, 0, 0 };
			var attribute = new CustomAttribute(CreateConstructor(), rawData);
			attribute.NamedArguments.Add(new CANamedArgument(isField: true, types.Int32, "Field", new CAArgument(types.Int32, 5)));
			var helper = new Helper();

			Assert.Equal(rawData, CustomAttributeWriter.Write(helper, attribute));
			Assert.Equal(new[] { "Raw custom attribute contains arguments and/or named arguments" }, helper.Errors);
		}

		// Found by mutation testing: a constructor signature with a null parameter (in its list) wasn't tested. It's
		// an error and nothing is written for the argument.
		[Fact]
		public void ConstructorParameterThatIsNullIsAnError() {
			var types = module.CorLibTypes;
			var constructor = CreateConstructor();
			constructor.MethodSig!.Params.Add(null!);
			var attribute = new CustomAttribute(constructor);
			attribute.ConstructorArguments.Add(new CAArgument(types.Int32, 5));
			var helper = new Helper();

			Assert.Equal(Concat(prolog, noNamedArguments), CustomAttributeWriter.Write(helper, attribute));
			Assert.Equal(new[] { "Custom attribute argument type is null" }, helper.Errors);
		}

		// Found by mutation testing: an array of arrays of arrays ... nested too deeply wasn't tested. It's one error,
		// and the arrays before it are written (each has 1 element).
		[Fact]
		public void ArrayArgumentNestedTooDeeplyIsOneError() {
			var types = module.CorLibTypes;
			TypeSig type = types.Int32;
			var value = new CAArgument(types.Int32, 1);
			for (int i = 0; i < 150; i++) {
				type = new SZArraySig(type);
				value = new CAArgument(type, new List<CAArgument> { value });
			}
			var helper = new Helper();

			var written = CustomAttributeWriter.Write(helper, CreateAttribute(type, value));

			Assert.Equal(new[] { "Infinite recursion" }, helper.Errors);
			int arrays = (written.Length - prolog.Length - noNamedArguments.Length) / 4;
			Assert.InRange(arrays, 50, 149);
			Assert.Equal(Concat(prolog, Enumerable.Repeat(new byte[] { 1, 0, 0, 0 }, arrays).SelectMany(a => a).ToArray(), noNamedArguments), written);
		}

		// Found by mutation testing: a value false for a number argument wasn't tested. It's an error, and false is
		// written as 0 (true as 1).
		[Theory]
		[InlineData(false, 0)]
		[InlineData(true, 1)]
		public void BoolValueOfANumberArgumentIsAnErrorAndIsWrittenAsZeroOrOne(bool value, int expected) {
			var types = module.CorLibTypes;

			var helper = new Helper();
			var written = CustomAttributeWriter.Write(helper, CreateAttribute(types.Int32, new CAArgument(types.Int32, value)));
			Assert.Equal(Concat(prolog, LittleEndian.GetBytes(expected), noNamedArguments), written);
			Assert.Equal(new[] { "Custom attribute value.Value's type != value.Type" }, helper.Errors);

			helper = new Helper();
			written = CustomAttributeWriter.Write(helper, CreateAttribute(types.Double, new CAArgument(types.Double, value)));
			Assert.Equal(Concat(prolog, LittleEndian.GetBytes((double)expected), noNamedArguments), written);
			Assert.Equal(new[] { "Custom attribute value.Value's type != value.Type" }, helper.Errors);
		}

		// Found by mutation testing: an argument of a generic struct that isn't an enum wasn't tested. A boxed value
		// can't be written for it (only for a generic class): it's an error, and nothing is written.
		[Fact]
		public void ArgumentOfAGenericStructIsAnError() {
			var types = module.CorLibTypes;
			var structType = new TypeDefUser("Ns", "Struct`1", types.GetTypeRef("System", "ValueType"));
			structType.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			var instance = new GenericInstSig(new ValueTypeSig(structType), types.Int32);
			var helper = new Helper();

			var written = CustomAttributeWriter.Write(helper, CreateAttribute(instance, new CAArgument(types.Int32, 5)));

			Assert.Equal(Concat(prolog, noNamedArguments), written);
			Assert.Equal(new[] { "Invalid or unsupported element type in custom attribute" }, helper.Errors);
		}

		// Found by mutation testing: the bytes written for a string parameter with an argument of another type weren't
		// checked: an empty string
		[Fact]
		public void StringParameterWithAnArgumentOfAnotherTypeIsAnEmptyString() {
			var types = module.CorLibTypes;
			var helper = new Helper();

			var written = CustomAttributeWriter.Write(helper, CreateAttribute(types.String, new CAArgument(types.Int32, "text")));

			Assert.Equal(Concat(prolog, new byte[] { 0 }, noNamedArguments), written);
			Assert.Equal(new[] { "Custom attribute arg type != value.Type" }, helper.Errors);
		}

		// Found by mutation testing: the bytes written for a System.Object argument without a boxed value weren't
		// checked: a null string (its type, then 0xFF)
		[Fact]
		public void ObjectArgumentWithoutABoxedValueIsANullString() {
			var types = module.CorLibTypes;
			var helper = new Helper();

			var written = CustomAttributeWriter.Write(helper, CreateAttribute(types.Object, new CAArgument(types.Object, null)));

			Assert.Equal(Concat(prolog, new byte[] { (byte)SerializationType.String, 0xFF }, noNamedArguments), written);
			Assert.Single(helper.Errors);
		}

		public static TheoryData<Type, byte> BoxedTypes => new TheoryData<Type, byte> {
			{ typeof(bool), (byte)SerializationType.Boolean },
			{ typeof(char), (byte)SerializationType.Char },
			{ typeof(sbyte), (byte)SerializationType.I1 },
			{ typeof(byte), (byte)SerializationType.U1 },
			{ typeof(short), (byte)SerializationType.I2 },
			{ typeof(ushort), (byte)SerializationType.U2 },
			{ typeof(int), (byte)SerializationType.I4 },
			{ typeof(uint), (byte)SerializationType.U4 },
			{ typeof(long), (byte)SerializationType.I8 },
			{ typeof(ulong), (byte)SerializationType.U8 },
			{ typeof(float), (byte)SerializationType.R4 },
			{ typeof(double), (byte)SerializationType.R8 },
		};

		// Found by mutation testing: the type byte of a boxed UInt32 wasn't checked. A System.Object argument is the
		// type of the boxed value and then the value.
		[Theory, MemberData(nameof(BoxedTypes))]
		public void BoxedValueIsItsTypeAndItsValue(Type type, byte serializationType) {
			var types = module.CorLibTypes;
			var valueType = module.ImportAsTypeSig(type);
			object value = type == typeof(bool) ? true : type == typeof(char) ? 'A' : Convert.ChangeType(65, type, System.Globalization.CultureInfo.InvariantCulture);
			var helper = new Helper();

			var written = CustomAttributeWriter.Write(helper, CreateAttribute(types.Object, new CAArgument(valueType, value)));

			Assert.Empty(helper.Errors);
			Assert.Equal(serializationType, written[prolog.Length]);
			// The reader returns the boxed value with its type
			var readValue = CustomAttributeReader.Read(module, written, CreateConstructor(types.Object)).ConstructorArguments.Single();
			Assert.Equal(value, readValue.Value);
			Assert.Equal(valueType.ElementType, readValue.Type.ElementType);
		}

		// A struct of the module that isn't an enum
		static TypeDef Struct => module.Types.First(a => a.IsValueType && !a.IsEnum && !a.HasGenericParameters);

		static byte[] SerString(string s) {
			var bytes = System.Text.Encoding.UTF8.GetBytes(s);
			return Concat(new[] { (byte)bytes.Length }, bytes);
		}

		// Found by mutation testing: the bytes written for a named argument of a struct that isn't an enum weren't
		// checked. It's written like an enum (Enum and the name of the type) and nothing is written for its value.
		[Fact]
		public void NamedArgumentOfAStructIsWrittenLikeAnEnumWithoutAValue() {
			var structSig = new ValueTypeSig(Struct);
			var attribute = new CustomAttribute(CreateConstructor());
			attribute.NamedArguments.Add(new CANamedArgument(isField: true, structSig, "F", new CAArgument(structSig, 5)));
			var helper = new Helper();

			var written = CustomAttributeWriter.Write(helper, attribute);

			Assert.Equal(Concat(prolog, new byte[] { 1, 0, (byte)SerializationType.Field, (byte)SerializationType.Enum }, SerString(Struct.FullName), SerString("F")), written);
			Assert.Equal(new[] { "Custom attribute type doesn't seem to be an enum.", "Custom attribute value is not an enum" }, helper.Errors);
		}

		// Found by mutation testing: the bytes written for a named argument of a type that can't be an argument's type
		// weren't checked: 0xFF is the type, and nothing is written for its value
		[Fact]
		public void NamedArgumentOfAPointerTypeHasType0xFF() {
			var pointer = new PtrSig(module.CorLibTypes.Int32);
			var attribute = new CustomAttribute(CreateConstructor());
			attribute.NamedArguments.Add(new CANamedArgument(isField: false, pointer, "P", new CAArgument(pointer, 5)));
			var helper = new Helper();

			var written = CustomAttributeWriter.Write(helper, attribute);

			Assert.Equal(Concat(prolog, new byte[] { 1, 0, (byte)SerializationType.Property, 0xFF }, SerString("P")), written);
			Assert.Equal(new[] { "Custom attribute: Invalid type", "Invalid or unsupported element type in custom attribute" }, helper.Errors);
		}

		// A list of named arguments that says it has a number of arguments but has none
		sealed class ListWithACount : IList<CANamedArgument> {
			public ListWithACount(int count) => Count = count;
			public int Count { get; }
			public CANamedArgument this[int index] {
				get => throw new ArgumentsAreReadException();
				set => throw new NotSupportedException();
			}
			public bool IsReadOnly => true;
			public int IndexOf(CANamedArgument item) => throw new NotSupportedException();
			public void Insert(int index, CANamedArgument item) => throw new NotSupportedException();
			public void RemoveAt(int index) => throw new NotSupportedException();
			public void Add(CANamedArgument item) => throw new NotSupportedException();
			public void Clear() => throw new NotSupportedException();
			public bool Contains(CANamedArgument item) => throw new NotSupportedException();
			public void CopyTo(CANamedArgument[] array, int arrayIndex) => throw new NotSupportedException();
			public bool Remove(CANamedArgument item) => throw new NotSupportedException();
			public IEnumerator<CANamedArgument> GetEnumerator() => throw new NotSupportedException();
			System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
		}

		sealed class ArgumentsAreReadException : Exception {
		}

		static SecurityAttribute CreateSecurityAttribute(IList<CANamedArgument>? namedArguments) =>
			new SecurityAttribute(module.CorLibTypes.GetTypeRef("System.Security.Permissions", "SecurityPermissionAttribute"), namedArguments);

		// Found by mutation testing: the limit of the number of named arguments of a security attribute wasn't tested.
		// The number is a compressed integer: up to 0x1FFFFFFF arguments are written (the writer reads them), more is
		// an error and no arguments are written.
		[Fact]
		public void SecurityAttributeWithTooManyNamedArgumentsIsAnError() {
			var helper = new Helper();
			Assert.Throws<ArgumentsAreReadException>(() => DeclSecurityWriter.Write(module, new[] { CreateSecurityAttribute(new ListWithACount(0x1FFFFFFF)) }, helper));
			Assert.Empty(helper.Errors);

			var tooMany = DeclSecurityWriter.Write(module, new[] { CreateSecurityAttribute(new ListWithACount(0x20000000)) }, helper);
			var noArguments = DeclSecurityWriter.Write(module, new[] { CreateSecurityAttribute(null) }, new Helper());
			Assert.Equal(noArguments, tooMany);
			Assert.Equal(new[] { "Too many custom attribute named arguments" }, helper.Errors);
		}

		// Found by mutation testing: the bytes written for a security attribute without a type weren't checked: an
		// empty name
		[Fact]
		public void SecurityAttributeWithoutATypeHasAnEmptyName() {
			var helper = new Helper();

			var written = DeclSecurityWriter.Write(module, new[] { new SecurityAttribute(null) }, helper);

			// '.', 1 attribute, its empty name, and its 1 byte of named arguments: 0 arguments
			Assert.Equal(new byte[] { (byte)'.', 1, 0, 1, 0 }, written);
			Assert.Equal(new[] { "SecurityAttribute attribute type is invalid" }, helper.Errors);
		}

		// A type whose signature is nested too deeply: its name can't be written
		static TypeSpec CreateDeepTypeSpec() {
			TypeSig deep = module.CorLibTypes.Int32;
			for (int i = 0; i < 200; i++)
				deep = new SZArraySig(deep);
			return new TypeSpecUser(deep);
		}

		// Found by mutation testing: a security attribute whose type's name can't be written wasn't tested
		[Fact]
		public void SecurityAttributeWhoseTypeIsNestedTooDeeplyIsAnError() {
			var helper = new Helper();

			DeclSecurityWriter.Write(module, new[] { new SecurityAttribute(CreateDeepTypeSpec()) }, helper);

			Assert.Equal(new[] { "SecurityAttribute attribute type has a null value or is too deeply nested" }, helper.Errors);
		}

		// Found by mutation testing: the default of OptimizeCustomAttributeSerializedTypeNames in DeclSecurityWriter
		// wasn't tested. By default, the name of a core library type in a named argument has its assembly.
		[Fact]
		public void TypeNameInASecurityAttributeHasItsAssemblyByDefault() {
			var types = module.CorLibTypes;
			var systemType = new ClassSig(types.GetTypeRef("System", "Type"));
			var attribute = CreateSecurityAttribute(new List<CANamedArgument> {
				new CANamedArgument(isField: false, systemType, "Type", new CAArgument(systemType, types.Int32)),
			});
			var attributes = new[] { attribute };
			string coreLibrary = types.AssemblyRef.FullName;
			var helper = new Helper();

			var byDefault = DeclSecurityWriter.Write(module, attributes, helper);
			var notOptimized = DeclSecurityWriter.Write(module, attributes, helper, false);
			var optimized = DeclSecurityWriter.Write(module, attributes, helper, true);

			Assert.Empty(helper.Errors);
			Assert.Equal(notOptimized, byDefault);
			Assert.Contains("System.Int32, " + coreLibrary, System.Text.Encoding.UTF8.GetString(byDefault), StringComparison.Ordinal);
			Assert.DoesNotContain("System.Int32, ", System.Text.Encoding.UTF8.GetString(optimized), StringComparison.Ordinal);
		}
	}
}
