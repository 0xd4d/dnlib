// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using dnlib.Tests.Writer;
using Xunit;

namespace dnlib.Tests.Signatures {
	/// <summary>
	/// A type in a signature is never <c>null</c>. If it can't be read (invalid metadata) or if <c>null</c> is
	/// passed to a constructor or a property setter, it's the invalid type: <see cref="TypeSig.IsInvalid"/> is
	/// <c>true</c>. There's only one, users can't create it, it's only equal to itself and the writer reports
	/// an error when it finds it. It behaves like <c>null</c> did: it has no name and no <c>TypeDefOrRef</c>.
	/// </summary>
	public class InvalidTypeSigTests {
		static readonly ModuleDefUser module = new ModuleDefUser("Test.dll");
		static ICorLibTypes Types => module.CorLibTypes;

		// The only way to get it: pass null where a type is needed
		static TypeSig Invalid => new PtrSig(null).Next;

		sealed class Helper : ISignatureWriterHelper {
			public List<string> Errors { get; } = new List<string>();
			public void Error(string message) => Errors.Add(message);
			public uint ToEncodedToken(ITypeDefOrRef typeDefOrRef) => 0;
		}

		[Fact]
		public void ThereIsOnlyOneInvalidType() {
			var invalid = Invalid;

			Assert.True(invalid.IsInvalid);
			Assert.Same(invalid, Invalid);
			Assert.Same(invalid, new FieldSig().Type);
			Assert.Equal(ElementType.End, invalid.ElementType);
			Assert.Null(invalid.Next);
			Assert.False(invalid.IsValueType);
			Assert.False(invalid.IsPrimitive);
			Assert.False(invalid.ContainsGenericParameter);
			Assert.Null(invalid.Module);
			Assert.Null(invalid.ScopeType);
			Assert.Null(invalid.DefinitionAssembly);
			// Every module uses the same instance, so it can't be changed
			invalid.Rid = 123;
			Assert.Equal(0U, invalid.Rid);
		}

		// Only the type itself is checked, not the types it's made of
		[Fact]
		public void TypeMadeOfTheInvalidTypeIsNotInvalid() {
			Assert.False(Types.Int32.IsInvalid);
			Assert.False(new PtrSig(null).IsInvalid);
			Assert.False(new GenericInstSig(new ClassSig(Types.GetTypeRef("System", "List`1")), (TypeSig?)null).IsInvalid);
		}

		[Fact]
		public void NullPassedToAConstructorIsTheInvalidType() {
			Assert.True(new PtrSig(null).Next.IsInvalid);
			Assert.True(new ByRefSig(null).Next.IsInvalid);
			Assert.True(new SZArraySig(null).Next.IsInvalid);
			Assert.True(new ArraySig(null, 2).Next.IsInvalid);
			Assert.True(new PinnedSig(null).Next.IsInvalid);
			Assert.True(new CModReqdSig(null, null).Next.IsInvalid);
			Assert.True(new CModOptSig(null, null).Next.IsInvalid);
			Assert.True(new FieldSig(null).Type.IsInvalid);
			Assert.True(new FieldSig().Type.IsInvalid);
			Assert.True(new MethodSig().RetType.IsInvalid);
			Assert.True(new PropertySig().RetType.IsInvalid);
			Assert.True(new Local(null).Type.IsInvalid);
			Assert.True(new Parameter(0).Type.IsInvalid);
			Assert.True(new Parameter(0, null).Type.IsInvalid);
			Assert.True(new TypeSpecUser().TypeSig.IsInvalid);
			Assert.True(new TypeSpecUser(null).TypeSig.IsInvalid);

			var methodSig = MethodSig.CreateStatic(null, null, Types.Int32);
			Assert.True(methodSig.RetType.IsInvalid);
			Assert.True(methodSig.Params[0].IsInvalid);
			Assert.Same(Types.Int32, methodSig.Params[1]);
			Assert.True(new MethodSig(CallingConvention.Default, 0, Types.Void, new TypeSig?[] { null }.AsEnumerable()).Params[0].IsInvalid);
			Assert.True(PropertySig.CreateInstance(Types.Void, new TypeSig?[] { null }).Params[0].IsInvalid);
			Assert.True(new LocalSig(Types.Int32, null).Locals[1].IsInvalid);
			Assert.True(new LocalSig(new TypeSig?[] { null }).Locals[0].IsInvalid);
			Assert.True(new GenericInstMethodSig((TypeSig?)null).GenericArguments[0].IsInvalid);
			Assert.True(new GenericInstSig(null, Types.Int32, null).GenericArguments[1].IsInvalid);
			Assert.True(new GenericInstSig(null, new List<TypeSig?> { null }).GenericArguments[0].IsInvalid);
		}

		[Fact]
		public void NullPassedToAPropertySetterIsTheInvalidType() {
			var fieldSig = new FieldSig(Types.Int32) { Type = null };
			var methodSig = MethodSig.CreateStatic(Types.Void);
			methodSig.RetType = null;
			var local = new Local(Types.Int32) { Type = null };
			var parameter = new Parameter(0, Types.Int32) { Type = null };
			var typeSpec = new TypeSpecUser(Types.Int32) { TypeSig = null };

			// The compiler thinks that a property that was set to null is null
			Assert.True(fieldSig.Type!.IsInvalid);
			Assert.True(methodSig.RetType.IsInvalid);
			Assert.True(local.Type!.IsInvalid);
			Assert.True(parameter.Type!.IsInvalid);
			Assert.True(typeSpec.TypeSig!.IsInvalid);
		}

		// A custom attribute argument is a struct: its type is also the invalid type if it was never set
		[Fact]
		public void CustomAttributeArgumentWithoutATypeHasTheInvalidType() {
			Assert.True(default(CAArgument).Type.IsInvalid);
			Assert.True(new CAArgument(null).Type.IsInvalid);
			Assert.True(new CAArgument(null, 1).Type.IsInvalid);
			var argument = new CAArgument(Types.Int32, 1);
			argument.Type = null;
			Assert.True(argument.Type.IsInvalid);
			Assert.True(argument.Clone().Type.IsInvalid);

			Assert.True(new CANamedArgument().Type.IsInvalid);
			Assert.True(new CANamedArgument().ArgumentType.IsInvalid);
			Assert.True(new CANamedArgument(true).Type.IsInvalid);
			Assert.True(new CANamedArgument(true, null).Type.IsInvalid);
			Assert.True(new CANamedArgument(true, null, "Name").Type.IsInvalid);
			Assert.True(new CANamedArgument(true, null, "Name", new CAArgument(Types.Int32, 1)).Type.IsInvalid);
			var named = new CANamedArgument(true, Types.Int32, "Name", new CAArgument(Types.Int32, 1));
			named.Type = null;
			named.ArgumentType = null;
			Assert.True(named.Type.IsInvalid);
			Assert.True(named.ArgumentType.IsInvalid);
			Assert.True(named.Clone().Type.IsInvalid);
		}

		// A copy has the same invalid type, and a null that the user put in a list becomes the invalid type
		[Fact]
		public void CloneKeepsTheInvalidType() {
			var methodSig = MethodSig.CreateStatic(null, Types.Int32);
			methodSig.Params.Add(null!);

			var clone = methodSig.Clone();

			Assert.True(clone.RetType.IsInvalid);
			Assert.Same(Types.Int32, clone.Params[0]);
			Assert.True(clone.Params[1].IsInvalid);
			Assert.True(new FieldSig().Clone().Type.IsInvalid);
		}

		[Fact]
		public void ReaderReturnsTheInvalidTypeInsteadOfNull() {
			// An element type that doesn't exist, as a type and as the element type of an array
			Assert.True(SignatureReader.ReadTypeSig(module, Types, new byte[] { 0x7E }).IsInvalid);
			Assert.True(Assert.IsType<SZArraySig>(SignatureReader.ReadTypeSig(module, Types, new byte[] { (byte)ElementType.SZArray, 0x7E })).Next.IsInvalid);
			// No bytes at all
			Assert.True(SignatureReader.ReadTypeSig(module, Types, new byte[0]).IsInvalid);

			// static <bad>(int, <bad>)
			var methodSig = Assert.IsType<MethodSig>(SignatureReader.ReadSig(module, Types, new byte[] { 0, 2, 0x7E, (byte)ElementType.I4, 0x7E }));
			Assert.True(methodSig.RetType.IsInvalid);
			Assert.Equal(ElementType.I4, methodSig.Params[0].ElementType);
			Assert.True(methodSig.Params[1].IsInvalid);

			var fieldSig = Assert.IsType<FieldSig>(SignatureReader.ReadSig(module, Types, new byte[] { 6, 0x7E }));
			Assert.True(fieldSig.Type.IsInvalid);
			var localSig = Assert.IsType<LocalSig>(SignatureReader.ReadSig(module, Types, new byte[] { 7, 1, 0x7E }));
			Assert.True(localSig.Locals[0].IsInvalid);
			var genericInstMethodSig = Assert.IsType<GenericInstMethodSig>(SignatureReader.ReadSig(module, Types, new byte[] { 0x0A, 1, 0x7E }));
			Assert.True(genericInstMethodSig.GenericArguments[0].IsInvalid);
		}

		[Fact]
		public void InvalidTypeHasNoNameAndNoTypeDefOrRef() {
			var invalid = Invalid;

			Assert.Equal("<<<NULL>>>", invalid.FullName);
			Assert.Equal("<<<NULL>>>", invalid.ToString());
			Assert.Equal("<<<NULL>>>", invalid.TypeName);
			// Only the name says that it doesn't exist
			Assert.Equal("", invalid.Namespace);
			Assert.Equal("", new PtrSig(null).Namespace);
			Assert.Equal("<<<NULL>>>*", new PtrSig(null).FullName);
			// The invalid type is the invalid type reference, and the other way round
			Assert.True(invalid.ToTypeDefOrRef().IsInvalid());
			Assert.Same(invalid, invalid.ToTypeDefOrRef().ToTypeSig());
			Assert.Null(invalid.TryGetTypeDefOrRef());
			Assert.Same(invalid, invalid.RemovePinnedAndModifiers());
			Assert.Equal(ElementType.End, invalid.GetElementType());
			// The writers of type names (custom attributes, marshalling info) must know that the name isn't valid
			FullNameFactory.AssemblyQualifiedName(new SZArraySig(null), null, null, out bool hasError);
			Assert.True(hasError);
			FullNameFactory.AssemblyQualifiedName(new SZArraySig(Types.Int32), null, null, out hasError);
			Assert.False(hasError);
		}

		[Fact]
		public void InvalidTypeIsOnlyEqualToItself() {
			var comparer = new SigComparer();
			var invalid = Invalid;

			Assert.True(comparer.Equals(invalid, invalid));
			Assert.True(comparer.Equals(new PtrSig(null), new PtrSig(null)));
			Assert.False(comparer.Equals(invalid, Types.Void));
			Assert.False(comparer.Equals(Types.Boolean, invalid));
			Assert.False(comparer.Equals(invalid, (TypeSig?)null));
			Assert.False(comparer.Equals(new PtrSig(null), new PtrSig(Types.Void)));
			Assert.True(comparer.Equals(MethodSig.CreateStatic(null, (TypeSig?)null), MethodSig.CreateStatic(null, (TypeSig?)null)));
			Assert.False(comparer.Equals(MethodSig.CreateStatic(null, (TypeSig?)null), MethodSig.CreateStatic(Types.Void, (TypeSig?)null)));
			// The same hash code as null
			Assert.Equal(comparer.GetHashCode((TypeSig?)null), comparer.GetHashCode(invalid));
			Assert.Equal(comparer.GetHashCode(new PtrSig(null)), comparer.GetHashCode(new PtrSig(null)));
			Assert.False(comparer.Equals(invalid, typeof(void)));
		}

		[Fact]
		public void ImporterKeepsTheInvalidType() {
			var importer = new Importer(new ModuleDefUser("Target.dll"));
			var invalid = Invalid;

			Assert.Same(invalid, importer.ImportOrNull(invalid));
			Assert.Same(invalid, importer.Import(invalid));
			Assert.True(Assert.IsType<PtrSig>(importer.Import(new PtrSig(null))).Next.IsInvalid);
			var methodSig = importer.Import(MethodSig.CreateStatic(null, Types.Int32, null));
			Assert.True(methodSig.RetType.IsInvalid);
			Assert.Equal("System.Int32", methodSig.Params[0].FullName);
			Assert.True(methodSig.Params[1].IsInvalid);
			Assert.True(importer.Import(new FieldSig()).Type.IsInvalid);
			Assert.True(importer.Import(new LocalSig((TypeSig?)null)).Locals[0].IsInvalid);
			Assert.True(importer.Import(new GenericInstMethodSig((TypeSig?)null)).GenericArguments[0].IsInvalid);
			var genericInst = Assert.IsType<GenericInstSig>(importer.Import(new GenericInstSig(new ClassSig(Types.GetTypeRef("System", "List`1")), (TypeSig?)null)));
			Assert.True(genericInst.GenericArguments[0].IsInvalid);
			// A null that the user put in a list is imported as the invalid type
			var withNull = MethodSig.CreateStatic(Types.Void);
			withNull.Params.Add(null!);
			Assert.True(importer.Import(withNull).Params[0].IsInvalid);
		}

		// A generic argument that's invalid is like a generic argument that doesn't exist: the generic
		// parameter isn't replaced
		[Fact]
		public void InvalidGenericArgumentIsNotSubstituted() {
			var typeArgs = new List<TypeSig> { Invalid, Types.String };

			Assert.Equal("!0", GenericTypeArgsSubstitutor.Substitute(new GenericVar(0), typeArgs).FullName);
			Assert.Equal("System.String", GenericTypeArgsSubstitutor.Substitute(new GenericVar(1), typeArgs).FullName);
			Assert.Equal("!0[]", GenericTypeArgsSubstitutor.Substitute(new SZArraySig(new GenericVar(0)), typeArgs).FullName);

			var genericArguments = new GenericArguments();
			genericArguments.PushTypeArgs(typeArgs);
			var genericVar = new GenericVar(0);
			Assert.Same(genericVar, genericArguments.Resolve(genericVar));
			Assert.Same(Types.String, genericArguments.Resolve(new GenericVar(1)));
			// The name of a member of an instantiated type
			Assert.Equal("!0 Owner::Field", FullNameFactory.FieldFullName("Owner", "Field", new FieldSig(new GenericVar(0)), typeArgs));
		}

		[Fact]
		public void SignatureWriterReportsAnError() {
			var helper = new Helper();

			Assert.Equal(new byte[] { (byte)ElementType.Boolean }, SignatureWriter.Write(helper, Invalid));
			Assert.Equal(new[] { "TypeSig is invalid" }, helper.Errors);

			helper.Errors.Clear();
			// static <invalid>(int): a type is still written so that the blob is valid
			Assert.Equal(new byte[] { 0, 1, (byte)ElementType.Boolean, (byte)ElementType.I4 }, SignatureWriter.Write(helper, MethodSig.CreateStatic(null, Types.Int32)));
			Assert.Equal(new[] { "TypeSig is invalid" }, helper.Errors);
		}

		[Fact]
		public void ModuleWithAnInvalidFieldTypeCanNotBeWritten() {
			var created = new CreatedModule();
			created.AddField("Field", null!);

			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains("TypeSig is invalid", exception.Message, StringComparison.Ordinal);
		}

		[Fact]
		public void ModuleWithAnInvalidLocalTypeCanNotBeWritten() {
			var created = new CreatedModule();
			var method = created.AddMethod("Method", OpCodes.Ret.ToInstruction());
			method.Body!.Variables.Add(new Local(null));

			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains("TypeSig is invalid", exception.Message, StringComparison.Ordinal);
		}

		[Fact]
		public void ModuleWithAnInvalidTypeSpecCanNotBeWritten() {
			var created = new CreatedModule();
			var method = created.AddMethod("Method", OpCodes.Ldtoken.ToInstruction(new TypeSpecUser()), OpCodes.Pop.ToInstruction(), OpCodes.Ret.ToInstruction());
			Assert.NotNull(method);

			var exception = Assert.Throws<ModuleWriterException>(() => created.Write());
			Assert.Contains("TypeSig is invalid", exception.Message, StringComparison.Ordinal);
		}

		// 'this' of a method of a type that has no valid signature isn't known
		[Fact]
		public void ArgumentTypeOfThisIsUnknownIfTheDeclaringTypeIsInvalid() {
			var instanceSig = MethodSig.CreateInstance(Types.Void);

			Assert.Null(OpCodes.Ldarg_0.ToInstruction().GetArgumentType(instanceSig, new TypeSpecUser()));
		}
	}
}
