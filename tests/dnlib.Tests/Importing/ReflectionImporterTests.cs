// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.Tests.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Importing {
	/// <summary>
	/// <see cref="Importer"/> creates references (TypeRef, MemberRef, MethodSpec, signatures) from the types,
	/// methods and fields of System.Reflection. <c>Reflection/ReflectionComparisonTests</c> imports every
	/// member of the core library and compares it with its definition, these tests check single cases.
	/// </summary>
	public class ReflectionImporterTests {
		// A module whose core library is the core library of the runtime that runs the tests
		static ModuleDefUser CreateModule() {
			var coreLibrary = new AssemblyRefUser(typeof(object).Assembly.GetName());
			var module = new ModuleDefUser("Test.dll", null, coreLibrary);
			new AssemblyDefUser("Test").Modules.Add(module);
			return module;
		}

		static Importer CreateImporter() => new(CreateModule());

		public class Generic<T> {
			public T Value = default!;
			public Generic<T>? Self;
			public volatile int Counter;
			public volatile Generic<T>? VolatileSelf;
			public T Echo(T value) => value;
			public TResult Convert<TResult>(T value) where TResult : new() => new();
			public static Generic<T> Create() => new();
		}

		// The test assembly read by dnlib: the reflection types and members of this assembly are its definitions
		static readonly Lazy<ModuleDefMD> thisModule = new(() => ModuleDefMD.Load(typeof(ReflectionImporterTests).Module.FullyQualifiedName));

		[Fact]
		public void TypesAndMembersOfTheModuleItselfAreItsDefinitionsWithTheOption() {
			var module = thisModule.Value;
			var importer = new Importer(module, ImporterOptions.TryToUseDefs);

			var type = Assert.IsType<TypeDef>(importer.Import(typeof(Generic<>)), exactMatch: false);
			Assert.Same(module.Find(typeof(Generic<>).FullName!, isReflectionName: true), type);
			Assert.IsType<FieldDef>(importer.Import(typeof(Generic<>).GetField(nameof(Generic<>.Value))), exactMatch: false);
			Assert.IsType<MethodDef>(importer.Import(typeof(Generic<>).GetMethod(nameof(Generic<>.Create))), exactMatch: false);
			// Also the members of a type that isn't generic
			Assert.IsType<MethodDef>(importer.Import(typeof(ReflectionImporterTests).GetMethod(nameof(CreateImporter), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)), exactMatch: false);
			Assert.IsType<FieldDef>(importer.Import(typeof(ReflectionImporterTests).GetField(nameof(thisModule), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)), exactMatch: false);
			// Without the option, they're references to the module itself
			var typeRef = Assert.IsType<TypeRef>(new Importer(module).Import(typeof(ReflectionImporterTests)), exactMatch: false);
			Assert.Same(module, typeRef.ResolutionScope);
		}

		// A type of another module of the target module's assembly is in a ModuleRef. An assembly reference that the
		// target module has is used with the option.
		[Fact]
		public void TheScopeOfAnImportedTypeIsAModuleRefOrAnExistingAssemblyRef() {
			var thisAssemblyName = typeof(ReflectionImporterTests).Assembly.GetName().Name!;
			var sameAssemblyOtherModule = new ModuleDefUser("Other.netmodule");
			new AssemblyDefUser(thisAssemblyName).Modules.Add(sameAssemblyOtherModule);
			var typeRef = Assert.IsType<TypeRef>(new Importer(sameAssemblyOtherModule).Import(typeof(ReflectionImporterTests)), exactMatch: false);
			Assert.Equal(typeof(ReflectionImporterTests).Module.ScopeName, Assert.IsType<ModuleRef>(typeRef.ResolutionScope, exactMatch: false).Name);

			var target = CreateModule();
			var existing = new AssemblyRefUser(typeof(Uri).Assembly.GetName());
			target.UpdateRowId(existing);
			var importedUri = Assert.IsType<TypeRef>(new Importer(target, ImporterOptions.TryToUseExistingAssemblyRefs).Import(typeof(Uri)), exactMatch: false);
			Assert.Equal(typeof(Uri).Assembly.GetName().Name, ((AssemblyRef)importedUri.ResolutionScope!).Name);
		}

		[Fact]
		public void TypeIsATypeRefToItsAssembly() {
			var imported = CreateImporter().Import(typeof(Uri));

			var typeRef = Assert.IsType<TypeRef>(imported, exactMatch: false);
			Assert.Equal("System.Uri", typeRef.FullName);
			Assert.Equal(typeof(Uri).Assembly.GetName().Name, typeRef.DefinitionAssembly!.Name.String);
			Assert.Equal(typeof(Uri).Assembly.GetName().Version, typeRef.DefinitionAssembly.Version);
		}

		[Fact]
		public void NestedTypeIsATypeRefInATypeRef() {
			var typeRef = Assert.IsType<TypeRef>(CreateImporter().Import(typeof(Environment.SpecialFolder)), exactMatch: false);

			Assert.Equal("SpecialFolder", typeRef.Name);
			Assert.Equal("System.Environment", Assert.IsType<TypeRef>(typeRef.ResolutionScope, exactMatch: false).FullName);
		}

		[Fact]
		public void CoreLibraryTypesAreTheModulesCorLibTypes() {
			var module = CreateModule();
			var importer = new Importer(module);

			Assert.Same(module.CorLibTypes.Int32, importer.ImportAsTypeSig(typeof(int)));
			Assert.Same(module.CorLibTypes.String, importer.ImportAsTypeSig(typeof(string)));
			Assert.Same(module.CorLibTypes.Object, importer.ImportAsTypeSig(typeof(object)));
		}

		[Fact]
		public void GenericInstanceIsATypeSpec() {
			var imported = CreateImporter().Import(typeof(Dictionary<string, int[]>));

			var typeSpec = Assert.IsType<TypeSpec>(imported, exactMatch: false);
			Assert.Equal("System.Collections.Generic.Dictionary`2<System.String,System.Int32[]>", typeSpec.FullName);
		}

		[Fact]
		public void GenericTypeDefinitionIsATypeRef() {
			var imported = CreateImporter().Import(typeof(Dictionary<,>));

			Assert.Equal("System.Collections.Generic.Dictionary`2", Assert.IsType<TypeRef>(imported, exactMatch: false).FullName);
		}

		// The signature of a method of a generic type uses the type's parameters (!0), also if the type is
		// instantiated: 'instance !0 Generic`1<int32>::Echo(!0)'
		[Fact]
		public void MethodOfAGenericType() {
			var imported = CreateImporter().Import(typeof(Generic<int>).GetMethod(nameof(Generic<>.Echo)));

			var memberRef = Assert.IsType<MemberRef>(imported, exactMatch: false);
			Assert.Equal("dnlib.Tests.Importing.ReflectionImporterTests/Generic`1<System.Int32>", Assert.IsType<TypeSpec>(memberRef.Class, exactMatch: false).FullName);
			var signature = memberRef.MethodSig!;
			Assert.True(signature.HasThis);
			Assert.Equal(ElementType.Var, signature.RetType.ElementType);
			Assert.Equal(ElementType.Var, Assert.Single(signature.Params).ElementType);
		}

		// The method of the generic type definition (typeof(Generic<>)) is referenced through a TypeRef, not
		// through 'Generic`1<!0>'
		[Fact]
		public void MethodOfAGenericTypeDefinition() {
			var imported = CreateImporter().Import(typeof(Generic<>).GetMethod(nameof(Generic<>.Echo)));

			var memberRef = Assert.IsType<MemberRef>(imported, exactMatch: false);
			Assert.Equal("dnlib.Tests.Importing.ReflectionImporterTests/Generic`1", Assert.IsType<TypeRef>(memberRef.Class, exactMatch: false).FullName);
			Assert.Equal(ElementType.Var, memberRef.MethodSig!.RetType.ElementType);
		}

		// Code inside a generic type uses the type with its own parameters: in Generic<T>, the operand of
		// "ldtoken Generic<T>" or of a call of another method of Generic<T> is the instance Generic<!0>.
		// ImportAsOperand() creates that for a generic type definition.
		[Fact]
		public void GenericTypeDefinitionAsAnOperandIsAnInstanceWithItsOwnParameters() {
			var importer = CreateImporter();

			var typeSpec = Assert.IsType<TypeSpec>(importer.ImportAsOperand(typeof(Generic<>)), exactMatch: false);
			var instance = Assert.IsType<GenericInstSig>(typeSpec.TypeSig);
			Assert.Equal("dnlib.Tests.Importing.ReflectionImporterTests/Generic`1", instance.GenericType.FullName);
			var argument = Assert.IsType<GenericVar>(Assert.Single(instance.GenericArguments));
			Assert.Equal(0U, argument.Number);

			// Import() returns the definition
			Assert.IsType<TypeRef>(importer.Import(typeof(Generic<>)), exactMatch: false);
			// Other types are the same as an operand
			Assert.IsType<TypeRef>(importer.ImportAsOperand(typeof(Uri)), exactMatch: false);
			Assert.Equal("dnlib.Tests.Importing.ReflectionImporterTests/Generic`1<System.Int32>", importer.ImportAsOperand(typeof(Generic<int>)).FullName);
			Assert.Null(importer.ImportAsOperand((Type?)null));
			Assert.Null(importer.ImportAsOperandOrNull((Type?)null));
		}

		// A signature can't have an uninstantiated generic type: if a generic type definition is an element type or a
		// generic argument, it's the type instantiated with its own generic parameters. Only the type itself can be the
		// definition.
		[Fact]
		public void GenericTypeDefinitionInsideAnotherTypeIsAnInstanceWithItsOwnParameters() {
			const string instance = "dnlib.Tests.Importing.ReflectionImporterTests/Generic`1<!0>";
			var type = typeof(Generic<>);
			var types = new Dictionary<Type, string> {
				[type.MakeArrayType()] = instance + "[]",
				[type.MakeArrayType(2)] = instance + "[0...,0...]",
				[type.MakeByRefType()] = instance + "&",
				[typeof(List<>).MakeGenericType(type)] = $"System.Collections.Generic.List`1<{instance}>",
				[typeof(List<>).MakeGenericType(type.MakeArrayType())] = $"System.Collections.Generic.List`1<{instance}[]>",
			};
			var importer = CreateImporter();
			var comparer = new SigComparer();

			foreach (var kv in types) {
				var imported = importer.ImportAsTypeSig(kv.Key);
				Assert.Equal(kv.Value, imported.FullName);
				Assert.Equal(kv.Value, importer.ImportAsOperand(kv.Key).FullName);
				Assert.True(comparer.Equals(imported, kv.Key));
				Assert.Equal(comparer.GetHashCode(imported), comparer.GetHashCode(kv.Key));
			}
			// Also the generic argument of a method
			var empty = importer.Import(typeof(Array).GetMethod(nameof(Array.Empty))!.MakeGenericMethod(type));
			Assert.Equal($"{instance}[] System.Array::Empty<{instance}>()", empty.FullName);
		}

		// It's the same for a generic method definition: inside M<T>(), a call of M<T>() is M<!!0>(). Reflection
		// returns the definition for it.
		[Fact]
		public void GenericMethodDefinitionAsAnOperandIsAnInstanceWithItsOwnParameters() {
			var importer = CreateImporter();
			var empty = typeof(Array).GetMethod(nameof(Array.Empty))!;
			var convert = typeof(Generic<>).GetMethod(nameof(Generic<>.Convert))!;

			var methodSpec = Assert.IsType<MethodSpec>(importer.ImportAsOperand(empty), exactMatch: false);
			Assert.Equal("System.Array::Empty", methodSpec.Method!.DeclaringType!.FullName + "::" + methodSpec.Method.Name);
			Assert.Equal(0U, Assert.IsType<GenericMVar>(Assert.Single(methodSpec.GenericInstMethodSig!.GenericArguments)).Number);
			Assert.True(methodSpec.Method.MethodSig!.Generic);

			// Generic<T>.Convert<TResult>() inside Generic<T>: Generic<!0>::Convert<!!0>()
			methodSpec = Assert.IsType<MethodSpec>(importer.ImportAsOperand(convert), exactMatch: false);
			Assert.Equal("dnlib.Tests.Importing.ReflectionImporterTests/Generic`1<!0>", Assert.IsType<MemberRef>(methodSpec.Method, exactMatch: false).Class.FullName);
			Assert.IsType<GenericMVar>(Assert.Single(methodSpec.GenericInstMethodSig!.GenericArguments));

			// Import() returns the definition, and an instantiated method is the same as an operand
			Assert.IsType<MemberRef>(importer.Import(empty), exactMatch: false);
			Assert.Equal("System.Int32[] System.Array::Empty<System.Int32>()", importer.ImportAsOperand(empty.MakeGenericMethod(typeof(int)))!.FullName);
		}

		[Fact]
		public void MemberOfAGenericTypeDefinitionAsAnOperandIsAMemberOfTheInstance() {
			var importer = CreateImporter();
			var method = typeof(Generic<>).GetMethod(nameof(Generic<>.Echo));
			var field = typeof(KeyValuePairHolder<>).GetField(nameof(KeyValuePairHolder<>.Value));

			var methodRef = Assert.IsType<MemberRef>(importer.ImportAsOperand(method), exactMatch: false);
			var methodOwner = Assert.IsType<TypeSpec>(methodRef.Class, exactMatch: false);
			Assert.Equal("dnlib.Tests.Importing.ReflectionImporterTests/Generic`1<!0>", methodOwner.FullName);
			Assert.Equal(ElementType.Var, methodRef.MethodSig!.RetType.ElementType);

			var fieldRef = Assert.IsType<MemberRef>(importer.ImportAsOperand(field), exactMatch: false);
			Assert.Equal("dnlib.Tests.Importing.ReflectionImporterTests/KeyValuePairHolder`1<!0>", Assert.IsType<TypeSpec>(fieldRef.Class, exactMatch: false).FullName);
			Assert.Equal(ElementType.Var, fieldRef.FieldSig!.Type.ElementType);
			// Without "as an operand", the member is in the definition
			Assert.IsType<TypeRef>(Assert.IsType<MemberRef>(importer.Import(field), exactMatch: false).Class, exactMatch: false);

			Assert.Null(importer.ImportAsOperand((System.Reflection.MethodBase?)null));
			Assert.Null(importer.ImportAsOperand((System.Reflection.FieldInfo?)null));
			Assert.Null(importer.ImportAsOperandOrNull((System.Reflection.MethodBase?)null));
			Assert.Null(importer.ImportAsOperandOrNull((System.Reflection.FieldInfo?)null));
		}

#if NET
		// The types that Type.GetMethod() takes to find a method by the types of its parameters
		[Fact]
		public void SignatureTypes() {
			var importer = CreateImporter();
			var comparer = new SigComparer();
			var parameter = Type.MakeGenericMethodParameter(1);

			foreach (var (type, name) in new[] {
				(parameter, "!!1"),
				(parameter.MakeArrayType(), "!!1[]"),
				(parameter.MakeByRefType(), "!!1&"),
				(Type.MakeGenericSignatureType(typeof(List<>), parameter), "System.Collections.Generic.List`1<!!1>"),
			}) {
				var imported = importer.ImportAsTypeSig(type);
				Assert.Equal(name, imported.FullName);
				Assert.True(comparer.Equals(imported, type));
				Assert.Equal(comparer.GetHashCode(imported), comparer.GetHashCode(type));
			}
			Assert.False(comparer.Equals(new GenericVar(1), parameter));
		}
#endif

		public class KeyValuePairHolder<T> {
			public T? Value;
		}

		[Fact]
		public void InstantiatedGenericMethodIsAMethodSpec() {
			var method = typeof(Generic<int>).GetMethod(nameof(Generic<>.Convert))!.MakeGenericMethod(typeof(List<string>));

			var methodSpec = Assert.IsType<MethodSpec>(CreateImporter().Import(method), exactMatch: false);

			Assert.Equal("System.Collections.Generic.List`1<System.String>", Assert.Single(methodSpec.GenericInstMethodSig.GenericArguments).FullName);
			var memberRef = Assert.IsType<MemberRef>(methodSpec.Method, exactMatch: false);
			Assert.Equal("Convert", memberRef.Name);
			Assert.Equal(1U, memberRef.MethodSig!.GenParamCount);
			Assert.Equal(ElementType.MVar, memberRef.MethodSig.RetType.ElementType);
			Assert.Equal(ElementType.Var, memberRef.MethodSig.Params[0].ElementType);
		}

		// Fixed in 2f7b7afd and 46e58086: the type of a member that's its own declaring type is 'Generic`1<!0>'
		// in the signature. Reflection returns the generic type definition for it, which was imported as
		// 'Generic`1' without generic arguments.
		[Fact]
		public void DeclaringTypeInASignatureOfItsOwnMemberIsAGenericInstance() {
			var importer = CreateImporter();

			var create = Assert.IsType<MemberRef>(importer.Import(typeof(Generic<>).GetMethod(nameof(Generic<>.Create))), exactMatch: false);
			var returnType = Assert.IsType<GenericInstSig>(create.MethodSig!.RetType);
			Assert.Equal(ElementType.Var, Assert.Single(returnType.GenericArguments).ElementType);

			var self = importer.Import(typeof(Generic<>).GetField(nameof(Generic<>.Self))!);
			var fieldType = Assert.IsType<GenericInstSig>(self.FieldSig!.Type);
			Assert.Equal(ElementType.Var, Assert.Single(fieldType.GenericArguments).ElementType);
		}

		[Fact]
		public void FieldOfAGenericType() {
			var imported = CreateImporter().Import(typeof(Generic<string>).GetField(nameof(Generic<>.Value))!);

			Assert.Equal("Value", imported.Name);
			Assert.Equal(ElementType.Var, imported.FieldSig!.Type.ElementType);
			Assert.Equal("dnlib.Tests.Importing.ReflectionImporterTests/Generic`1<System.String>", imported.DeclaringType!.FullName);
		}

		[Fact]
		public void Constructor() {
			var imported = CreateImporter().Import(typeof(Uri).GetConstructor([typeof(string)]));

			var memberRef = Assert.IsType<MemberRef>(imported, exactMatch: false);
			Assert.Equal(".ctor", memberRef.Name);
			Assert.Equal("System.Void System.Uri::.ctor(System.String)", memberRef.FullName);
			Assert.True(memberRef.MethodSig!.HasThis);
		}

		// Fixed in 0cedd4d2: the runtime creates the methods of a multi-dimensional array, they have no
		// metadata token
		[Fact]
		public void MethodOfAMultiDimensionalArray() {
			var imported = CreateImporter().Import(typeof(int[,]).GetMethod("Get"));

			var memberRef = Assert.IsType<MemberRef>(imported, exactMatch: false);
			Assert.Equal("System.Int32 System.Int32[0...,0...]::Get(System.Int32,System.Int32)", memberRef.FullName);
		}

		[Fact]
		public void ByRefPointerAndArrayParameters() {
			var method = typeof(Methods).GetMethod(nameof(Methods.ManyKindsOfParameters))!;

			var imported = CreateImporter().Import(method);

			Assert.Equal(new[] { "System.Int32&", "System.Byte*", "System.String[]", "System.Int64[0...,0...]" }, imported.MethodSig!.Params.Select(a => a.FullName));
			Assert.False(imported.MethodSig.HasThis);
		}

		public static unsafe class Methods {
			public static void ManyKindsOfParameters(ref int byRef, byte* pointer, string[] array, long[,] matrix) { }
		}

#if NET
		// Fixed in 0c77e621: FieldInfo.FieldType doesn't have the custom modifiers of the field's type.
		// FieldInfo.GetModifiedFieldType() (.NET 8) does, and the importer uses it.
		[Fact]
		public void VolatileFieldHasItsRequiredModifier() {
			var imported = CreateImporter().Import(typeof(Generic<int>).GetField(nameof(Generic<>.Counter))!);

			var modifier = Assert.IsType<CModReqdSig>(imported.FieldSig!.Type);
			Assert.Equal("System.Runtime.CompilerServices.IsVolatile", modifier.Modifier.FullName);
			Assert.Equal(ElementType.I4, modifier.Next.ElementType);
		}

		// A modified type is imported with its modifiers, unless other modifiers are passed in
		[Fact]
		public void ModifiedTypeIsImportedWithItsModifiers() {
			var importer = CreateImporter();
			var modifiedType = typeof(Generic<int>).GetField(nameof(Generic<>.Counter))!.GetModifiedFieldType();

			Assert.Equal("System.Int32 modreq(System.Runtime.CompilerServices.IsVolatile)", importer.ImportAsTypeSig(modifiedType).FullName);
			Assert.Equal("System.Int32 modopt(System.Runtime.CompilerServices.IsConst)",
				importer.ImportAsTypeSig(modifiedType, null, new[] { typeof(System.Runtime.CompilerServices.IsConst) }).FullName);
		}

		// The C++ compiler writes 'const char*' and 'long*' as a pointer to a type with a modifier. The parameter's own modifiers
		// (ParameterInfo.GetOptionalCustomModifiers()) don't have it, and the runtime didn't find the imported method.
		[Fact]
		public void ModifiersInsideOtherTypesAreImported() {
			var created = new CreatedModule();
			var types = created.Module.CorLibTypes;
			var isConst = types.GetTypeRef("System.Runtime.CompilerServices", "IsConst");
			var isLong = types.GetTypeRef("System.Runtime.CompilerServices", "IsLong");
			var constInt = new CModOptSig(isConst, types.Int32);
			var genericType = new TypeDefUser("Ns", "Generic`1", types.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public };
			genericType.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			created.Module.Types.Add(genericType);
			var signatures = new TypeSig[] {
				new PtrSig(constInt),
				new ByRefSig(new CModOptSig(isConst, new CModReqdSig(isLong, types.Int32))),
				new SZArraySig(constInt),
				new ArraySig(constInt, 2U, Array.Empty<uint>(), new int[2]),
				new CModOptSig(isLong, new PtrSig(new CModOptSig(isConst, new PtrSig(constInt)))),
				new GenericInstSig(new ClassSig(genericType), constInt),
				new SZArraySig(new GenericInstSig(new ClassSig(genericType), new SZArraySig(constInt))),
			};
			for (int i = 0; i < signatures.Length; i++) {
				var method = created.AddMethod("Method" + i, OpCodes.Ldnull.ToInstruction(), OpCodes.Throw.ToInstruction());
				method.MethodSig!.Params.Add(signatures[i]);
				method.MethodSig.RetType = signatures[i];
				if (signatures[i] is not ByRefSig)
					created.AddField("Field" + i, signatures[i]);
			}
			using var loaded = new LoadedAssembly(created.Write());
			var type = loaded.Assembly.GetType("Ns.Type")!;
			var importer = CreateImporter();

			for (int i = 0; i < signatures.Length; i++) {
				var expected = signatures[i].FullName;
				if (TestRuntime.IsMonoDotNet) {
					// It returns the modifiers inside a by-ref type as the modifiers of the by-ref type
					if (signatures[i] is ByRefSig)
						continue;
					// This runtime only has the modifiers of the type itself
					bool isModified = signatures[i] is ModifierSig;
					expected = expected.Replace(" modopt(System.Runtime.CompilerServices.IsConst)", "").Replace(" modreq(System.Runtime.CompilerServices.IsLong)", "");
					Assert.Equal(isModified, expected.Contains("IsLong", StringComparison.Ordinal));
				}
				var method = importer.Import(type.GetMethod("Method" + i)!);
				Assert.Equal(expected, method.MethodSig!.RetType.FullName);
				Assert.Equal(expected, method.MethodSig.Params[0].FullName);
				if (type.GetField("Field" + i) is { } field)
					Assert.Equal(expected, importer.Import(field).FieldSig!.Type.FullName);
			}
		}

		public unsafe class NestedGenericArguments {
			public List<Dictionary<int, string>>? Field;
			public volatile List<Dictionary<int, string>[]>[]? VolatileField;
			public List<delegate* unmanaged[Cdecl]<Dictionary<int, string>, int*, void>[]>? FunctionPointer;
			public delegate*<int, delegate* unmanaged[Stdcall]<int, int, void>, delegate*<int*, void>>[]? FunctionPointers;
			public List<Dictionary<int, string>> Method(ref List<Dictionary<int, string>> byRef, in KeyValuePair<int, List<KeyValuePair<int, int>>> pair) => byRef;
		}

		// .NET's Mono VM stops the process if the modifiers of a generic argument are read, and the outermost generic type has
		// fewer generic arguments
		[Fact]
		public void GenericArgumentsInsideGenericArguments() {
			var importer = CreateImporter();
			var comparer = new SigComparer();
			var type = typeof(NestedGenericArguments);
			const string list = "System.Collections.Generic.List`1<System.Collections.Generic.Dictionary`2<System.Int32,System.String>";

			foreach (var (name, expected) in new[] {
				(nameof(NestedGenericArguments.Field), list + ">"),
				(nameof(NestedGenericArguments.VolatileField), list + "[]>[] modreq(System.Runtime.CompilerServices.IsVolatile)"),
				(nameof(NestedGenericArguments.FunctionPointer), "System.Collections.Generic.List`1<System.Void (System.Collections.Generic.Dictionary`2<System.Int32,System.String>,System.Int32*)[]>"),
				(nameof(NestedGenericArguments.FunctionPointers), "System.Void (System.Int32*) (System.Int32,System.Void (System.Int32,System.Int32))[]"),
			}) {
				var field = type.GetField(name)!;
				var imported = importer.Import(field);
				Assert.Equal(expected, imported.FieldSig!.Type.FullName);
				Assert.True(comparer.Equals(imported, field));
				Assert.Equal(comparer.GetHashCode(imported), comparer.GetHashCode(field));
				// The modified type of the field
				Assert.Equal(expected, importer.ImportAsTypeSig(field.GetModifiedFieldType()).FullName);
			}
			var method = type.GetMethod(nameof(NestedGenericArguments.Method))!;
			var importedMethod = importer.Import(method)!;
			Assert.Equal(list + ">&", importedMethod.MethodSig!.Params[0].FullName);
			Assert.Equal(list + ">", importedMethod.MethodSig.RetType.FullName);
			Assert.True(comparer.Equals(importedMethod, method));
		}

		public unsafe class FunctionPointers {
			public delegate*<int, string, void> Managed;
			public delegate* unmanaged[Cdecl]<byte, long> Unmanaged;
			public List<delegate*<int, void>[]>? InGenericArgument;
			public delegate* unmanaged[Stdcall]<void> Stdcall;
			public delegate* unmanaged[Thiscall]<void> Thiscall;
			public delegate* unmanaged[Fastcall]<void> Fastcall;
			public delegate* unmanaged<void> PlatformDefault;
			public delegate* unmanaged[Stdcall, SuppressGCTransition]<void> StdcallWithoutGCTransition;
			public delegate* unmanaged[MemberFunction]<void> MemberFunction;
		}

		// The calling convention of an unmanaged function pointer: one of the four that the signature can have
		// (C, StdCall, ThisCall, FastCall), or 'unmanaged' with the CallConv* types as modifiers of the return type
		[Theory]
		[InlineData(nameof(FunctionPointers.Stdcall), CallingConvention.StdCall)]
		[InlineData(nameof(FunctionPointers.Thiscall), CallingConvention.ThisCall)]
		[InlineData(nameof(FunctionPointers.Fastcall), CallingConvention.FastCall)]
		[InlineData(nameof(FunctionPointers.PlatformDefault), CallingConvention.Unmanaged)]
		[InlineData(nameof(FunctionPointers.StdcallWithoutGCTransition), CallingConvention.Unmanaged)]
		[InlineData(nameof(FunctionPointers.MemberFunction), CallingConvention.Unmanaged)]
		public void CallingConventionsOfUnmanagedFunctionPointers(string field, CallingConvention expected) {
			var fieldInfo = typeof(FunctionPointers).GetField(field)!;
			var imported = CreateImporter().Import(fieldInfo);

			var signature = Assert.IsType<FnPtrSig>(imported.FieldSig!.Type).MethodSig;
			Assert.Equal(expected, signature.CallingConvention);
			// The imported field is the field of the type
			Assert.True(new SigComparer().Equals(imported, fieldInfo));
		}

		// Fixed in e9d791e4: function pointer types (.NET 8) weren't supported
		[Fact]
		public void FunctionPointerType() {
			var imported = CreateImporter().Import(typeof(FunctionPointers).GetField(nameof(FunctionPointers.Managed))!);

			var signature = Assert.IsType<FnPtrSig>(imported.FieldSig!.Type).MethodSig;
			Assert.Equal("System.Void", signature.RetType.FullName);
			Assert.Equal(new[] { "System.Int32", "System.String" }, signature.Params.Select(a => a.FullName));
			Assert.Equal(CallingConvention.Default, signature.CallingConvention);
		}

		// The calling convention is only in the modified type
		[Fact]
		public void UnmanagedFunctionPointerTypeHasItsCallingConvention() {
			var imported = CreateImporter().Import(typeof(FunctionPointers).GetField(nameof(FunctionPointers.Unmanaged))!);

			var signature = Assert.IsType<FnPtrSig>(imported.FieldSig!.Type).MethodSig;
			Assert.Equal(CallingConvention.C, signature.CallingConvention);
			Assert.Equal("System.Int64", signature.RetType.FullName);
		}

		// A field whose type is a function pointer is the reflection field only if the function pointer has the same
		// kind (managed or unmanaged), calling convention, return type and parameters
		[Fact]
		public void FunctionPointerFieldsAreComparedWithReflectionFields() {
			var module = CreateModule();
			var types = module.CorLibTypes;
			// The FunctionPointers class is nested in this class
			var outer = new TypeRefUser(module, typeof(ReflectionImporterTests).Namespace, nameof(ReflectionImporterTests), new AssemblyRefUser(typeof(ReflectionImporterTests).Assembly.GetName()));
			var owner = new TypeRefUser(module, "", nameof(FunctionPointers), outer);
			MemberRef Field(string name, MethodSig sig) => new MemberRefUser(module, name, new FieldSig(new FnPtrSig(sig)), owner);
			var comparer = new SigComparer(SigComparerOptions.CompareMethodFieldDeclaringType);
			var managed = typeof(FunctionPointers).GetField(nameof(FunctionPointers.Managed));
			var unmanaged = typeof(FunctionPointers).GetField(nameof(FunctionPointers.Unmanaged));
			var managedSig = MethodSig.CreateStatic(types.Void, types.Int32, types.String);
			var cdeclSig = new MethodSig(CallingConvention.C, 0, types.Int64, types.Byte);

			Assert.True(comparer.Equals(Field("Managed", managedSig), managed));
			Assert.True(comparer.Equals(Field("Unmanaged", cdeclSig), unmanaged));
			// Another kind or calling convention
			Assert.False(comparer.Equals(Field("Managed", new MethodSig(CallingConvention.C, 0, types.Void, types.Int32, types.String)), managed));
			Assert.False(comparer.Equals(Field("Unmanaged", new MethodSig(CallingConvention.StdCall, 0, types.Int64, types.Byte)), unmanaged));
			// Another return type, other parameters, and parameters after a sentinel (reflection doesn't have them)
			Assert.False(comparer.Equals(Field("Managed", MethodSig.CreateStatic(types.Int32, types.Int32, types.String)), managed));
			Assert.False(comparer.Equals(Field("Managed", MethodSig.CreateStatic(types.Void, types.Int32)), managed));
			var varArg = new MethodSig(CallingConvention.VarArg, 0, types.Void, types.Int32, types.String) { ParamsAfterSentinel = [types.Int32] };
			Assert.False(comparer.Equals(Field("Managed", varArg), managed));
		}

		// Fixed in 9d66dba3
		[Fact]
		public void FunctionPointerInAGenericArgument() {
			var imported = CreateImporter().Import(typeof(FunctionPointers).GetField(nameof(FunctionPointers.InGenericArgument))!);

			var list = Assert.IsType<GenericInstSig>(imported.FieldSig!.Type);
			var array = Assert.IsType<SZArraySig>(Assert.Single(list.GenericArguments));
			var signature = Assert.IsType<FnPtrSig>(array.Next).MethodSig;
			Assert.Equal(new[] { "System.Int32" }, signature.Params.Select(a => a.FullName));
		}

		// Fixed in efdc8f31: same as DeclaringTypeInASignatureOfItsOwnMemberIsAGenericInstance, for a type with
		// a custom modifier
		[Fact]
		public void DeclaringTypeWithAModifierInASignatureOfItsOwnMemberIsAGenericInstance() {
			var imported = CreateImporter().Import(typeof(Generic<>).GetField(nameof(Generic<>.VolatileSelf))!);

			var modifier = Assert.IsType<CModReqdSig>(imported.FieldSig!.Type);
			var fieldType = Assert.IsType<GenericInstSig>(modifier.Next);
			Assert.Equal(ElementType.Var, Assert.Single(fieldType.GenericArguments).ElementType);
		}

		// A function pointer type that isn't a modified type (the type of a field, not its modified type) is
		// imported without modifiers and with the default calling convention
		[Fact]
		public void FunctionPointerTypeWithoutItsModifiedType() {
			var type = typeof(FunctionPointers).GetField(nameof(FunctionPointers.Managed))!.FieldType;

			var imported = Assert.IsType<FnPtrSig>(CreateImporter().ImportAsTypeSig(type));

			Assert.Equal("System.Void (System.Int32,System.String)", imported.FullName);
			Assert.Equal(CallingConvention.Default, imported.MethodSig.CallingConvention);
		}
#endif

		// A module with a method that's outside of all classes (C# can't create one)
		static byte[] CreateImageWithGlobalMethod() {
			var created = new CreatedModule();
			var globalMethod = new MethodDefUser("GlobalMethod", MethodSig.CreateStatic(created.Module.CorLibTypes.Int32), MethodImplAttributes.IL, MethodAttributes.Public | MethodAttributes.Static);
			globalMethod.Body = new CilBody();
			globalMethod.Body.Instructions.Add(OpCodes.Ldc_I4_5.ToInstruction());
			globalMethod.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
			created.Module.GlobalType!.Methods.Add(globalMethod);

			// static T GenericGlobalMethod<T>(T value) => value;
			var typeParameter = new GenericMVar(0);
			var genericMethod = new MethodDefUser("GenericGlobalMethod", MethodSig.CreateStaticGeneric(1, typeParameter, typeParameter), MethodImplAttributes.IL, MethodAttributes.Public | MethodAttributes.Static);
			genericMethod.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			genericMethod.Body = new CilBody();
			genericMethod.Body.Instructions.Add(OpCodes.Ldarg_0.ToInstruction());
			genericMethod.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
			created.Module.GlobalType.Methods.Add(genericMethod);
			return created.Write();
		}

		// In .NET and .NET Framework, a global method has no declaring type. In Mono it's the <Module> type.
		static void SkipOnMono() =>
			Assert.SkipWhen(TestRuntime.IsMono, "Mono's global methods have a declaring type");

		// Fixed in 03fc7b49: a global method is referenced through the name of its module (a ModuleRef), which
		// must be a module of the same assembly. The importer used the name of the module it imports into.
		[Fact]
		public void GlobalMethodIsReferencedThroughItsModule() {
			SkipOnMono();
			using var loaded = new LoadedAssembly(CreateImageWithGlobalMethod());
			var reflectionMethod = loaded.Assembly.ManifestModule.GetMethod("GlobalMethod")!;
			Assert.Equal(5, reflectionMethod.Invoke(null, null));
			// Another module of the same assembly
			var otherModule = new ModuleDefUser("Other.netmodule");
			new AssemblyDefUser("Created").Modules.Add(otherModule);

			var imported = Assert.IsType<MemberRef>(new Importer(otherModule).Import(reflectionMethod), exactMatch: false);

			Assert.Equal("GlobalMethod", imported.Name);
			var moduleRef = Assert.IsType<ModuleRef>(imported.Class, exactMatch: false);
			Assert.Equal("Created.dll", moduleRef.Name);
		}

		// Fixed in 60e384cc: an instantiated generic method has no declaring type either, which wasn't expected
		[Fact]
		public void InstantiatedGenericGlobalMethodIsAMethodSpecOfAReferenceThroughItsModule() {
			SkipOnMono();
			using var loaded = new LoadedAssembly(CreateImageWithGlobalMethod());
			var reflectionMethod = loaded.Assembly.ManifestModule.GetMethod("GenericGlobalMethod")!.MakeGenericMethod(typeof(string));
			Assert.Equal("text", reflectionMethod.Invoke(null, ["text"]));
			var otherModule = new ModuleDefUser("Other.netmodule");
			new AssemblyDefUser("Created").Modules.Add(otherModule);

			var imported = Assert.IsType<MethodSpec>(new Importer(otherModule).Import(reflectionMethod), exactMatch: false);

			var genericMethod = Assert.IsType<MemberRef>(imported.Method, exactMatch: false);
			Assert.Equal("GenericGlobalMethod", genericMethod.Name);
			Assert.Equal("Created.dll", Assert.IsType<ModuleRef>(genericMethod.Class, exactMatch: false).Name);
			Assert.Equal(new[] { "System.String" }, imported.GenericInstMethodSig.GenericArguments.Select(a => a.FullName));

			Assert.Throws<ImportException>(() => CreateImporter().Import(reflectionMethod));
		}

		// A global method of another assembly can't be referenced: there's no way to name its "class"
		[Fact]
		public void GlobalMethodOfAnotherAssemblyCanNotBeImported() {
			SkipOnMono();
			using var loaded = new LoadedAssembly(CreateImageWithGlobalMethod());
			var reflectionMethod = loaded.Assembly.ManifestModule.GetMethod("GlobalMethod");

			Assert.Throws<ImportException>(() => CreateImporter().Import(reflectionMethod));
		}

		// .NET's reflection escapes the characters of type names that have a meaning in a type name ('A\,B'), and the
		// full name of a nested type that has its own namespace is 'Ns.Type+InnerNs.Inner'. Mono also escapes the
		// namespace, .NET and .NET Framework don't. The importer uses the
		// names of the metadata.
		[Fact]
		public void TypeNamesAreTheNamesOfTheMetadata() {
			var created = new CreatedModule();
			var withComma = new TypeDefUser("N,s", "A,B", created.Module.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public };
			created.Module.Types.Add(withComma);
			var nested = new TypeDefUser("InnerNs", "Inner", created.Module.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.NestedPublic };
			created.Type.NestedTypes.Add(nested);
			using var loaded = new LoadedAssembly(created.Write());
			var reflectionWithComma = loaded.Assembly.GetTypes().Single(a => a.Name.StartsWith("A", StringComparison.Ordinal));
			var reflectionNested = loaded.Assembly.GetTypes().Single(a => a.IsNested);
			// Mono doesn't escape the name
			Assert.Equal(!TestRuntime.IsMono ? "A\\,B" : "A,B", reflectionWithComma.Name);

			var importer = CreateImporter();
			var importedWithComma = Assert.IsType<TypeRef>(importer.Import(reflectionWithComma), exactMatch: false);
			var importedNested = Assert.IsType<TypeRef>(importer.Import(reflectionNested), exactMatch: false);

			Assert.Equal("N,s", importedWithComma.Namespace);
			Assert.Equal("A,B", importedWithComma.Name);
			Assert.True(new SigComparer().Equals(withComma, reflectionWithComma));
			Assert.True(new SigComparer().Equals(importedWithComma, reflectionWithComma));
			Assert.Equal(new SigComparer().GetHashCode(withComma), new SigComparer().GetHashCode(reflectionWithComma));
			Assert.Equal("Inner", importedNested.Name);
			Assert.Equal("Ns.Type", importedNested.DeclaringType!.FullName);
			// Mono's full name of the nested type has no namespace
			if (!TestRuntime.IsMono)
				Assert.Equal("InnerNs", importedNested.Namespace);
		}

		// A type in more arrays than the importer's recursion limit: the part that's too deep isn't imported, it's
		// the invalid type
		[Fact]
		public void PartOfATypeThatIsTooDeepIsNotImported() {
			var importer = CreateImporter();
			static Type Arrays(int depth) {
				var type = typeof(int);
				for (int i = 0; i < depth; i++)
					type = type.MakeArrayType();
				return type;
			}

			Assert.Equal("System.Int32[][][]", importer.ImportAsTypeSigOrNull(Arrays(3))!.FullName);
			Assert.StartsWith("<<<NULL>>>[][]", importer.ImportAsTypeSigOrNull(Arrays(RecursionCounter.MAX_RECURSION_COUNT + 5))!.FullName, StringComparison.Ordinal);
			Assert.Null(importer.ImportAsTypeSigOrNull(null));
		}

		public static class GenericMethodOwner {
			public static T Identity<T>(T value) => value;
		}

		// With TryToUseDefs, an instantiation of a generic method of the module itself is a MethodSpec of the
		// method's definition
		[Fact]
		public void InstantiatedGenericMethodOfTheModuleItselfIsAMethodSpecOfTheDefinition() {
			var module = thisModule.Value;
			var importer = new Importer(module, ImporterOptions.TryToUseDefs);

			var imported = Assert.IsType<MethodSpec>(importer.Import(typeof(GenericMethodOwner).GetMethod(nameof(GenericMethodOwner.Identity))!.MakeGenericMethod(typeof(int))), exactMatch: false);

			var definition = Assert.IsType<MethodDef>(imported.Method, exactMatch: false);
			Assert.Same(module.Find(typeof(GenericMethodOwner).FullName!, isReflectionName: true), definition.DeclaringType);
			Assert.Equal("System.Int32", Assert.Single(imported.GenericInstMethodSig!.GenericArguments).FullName);
		}

		// Obfuscators give several members of a type the same name and signature. The metadata token says which one it is. It
		// was only used if neither the type nor the method was generic, else the first member with the name was returned.
		[Fact]
		public void MembersWithTheSameNameAndSignatureAreFoundByTheirToken() {
			var created = new CreatedModule();
			var types = created.Module.CorLibTypes;
			var genericType = new TypeDefUser("Ns", "Generic`1", types.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public };
			genericType.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			created.Module.Types.Add(genericType);
			foreach (var type in new[] { created.Type, genericType }) {
				for (int i = 0; i < 3; i++) {
					var generic = new MethodDefUser("Same", MethodSig.CreateStaticGeneric(1, types.Void, new GenericMVar(0)), MethodImplAttributes.IL, MethodAttributes.Public | MethodAttributes.Static) { Body = new CilBody() };
					generic.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "U"));
					generic.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
					type.Methods.Add(generic);
					var method = new MethodDefUser("Same", MethodSig.CreateStatic(types.Void), MethodImplAttributes.IL, MethodAttributes.Public | MethodAttributes.Static) { Body = new CilBody() };
					method.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
					type.Methods.Add(method);
					type.Fields.Add(new FieldDefUser("Same", new FieldSig(types.Int32), FieldAttributes.Public | FieldAttributes.Static));
				}
			}
			var image = created.Write();
			using var loaded = new LoadedAssembly(image);
			using var module = ModuleDefMD.Load(image);
			var importer = new Importer(module, ImporterOptions.TryToUseDefs);
			const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly;

			foreach (var name in new[] { "Ns.Type", "Ns.Generic`1" }) {
				var type = loaded.Assembly.GetType(name)!;
				var methods = type.GetMethods(flags);
				Assert.Equal(6, methods.Length);
				foreach (var method in methods) {
					Assert.Equal(method.MetadataToken, Assert.IsType<MethodDef>(importer.Import(method), exactMatch: false).MDToken.ToInt32());
					if (method.IsGenericMethod) {
						var instance = Assert.IsType<MethodSpec>(importer.Import(method.MakeGenericMethod(typeof(int))), exactMatch: false);
						Assert.Equal(method.MetadataToken, Assert.IsType<MethodDef>(instance.Method, exactMatch: false).MDToken.ToInt32());
					}
				}
				var fields = type.GetFields(flags);
				Assert.Equal(3, fields.Length);
				foreach (var field in fields)
					Assert.Equal(field.MetadataToken, Assert.IsType<FieldDef>(importer.Import(field), exactMatch: false).MDToken.ToInt32());
			}
			// A method of a generic instance type, or of a generic type as an operand, isn't the definition
			var genericMethod = loaded.Assembly.GetType("Ns.Generic`1")!.GetMethods(flags).First(a => !a.IsGenericMethod);
			Assert.IsType<MemberRef>(importer.ImportAsOperand(genericMethod), exactMatch: false);
			Assert.IsType<MemberRef>(importer.Import(loaded.Assembly.GetType("Ns.Generic`1")!.MakeGenericType(typeof(int)).GetMethods(flags).First(a => !a.IsGenericMethod)), exactMatch: false);
		}

		// With TryToUseExistingAssemblyRefs, the AssemblyRef that the module already has for the type's assembly
		// is the scope of the imported type
		[Fact]
		public void ExistingAssemblyRefOfTheModuleIsTheScopeOfTheImportedType() {
			var module = thisModule.Value;
			var existing = module.GetAssemblyRef(typeof(Assert).Assembly.GetName().Name);
			Assert.NotNull(existing);

			var imported = Assert.IsType<TypeRef>(new Importer(module, ImporterOptions.TryToUseExistingAssemblyRefs).Import(typeof(Assert)), exactMatch: false);

			Assert.Same(existing, imported.ResolutionScope);
			Assert.NotSame(existing, Assert.IsType<TypeRef>(new Importer(module).Import(typeof(Assert)), exactMatch: false).ResolutionScope);
		}
	}
}
