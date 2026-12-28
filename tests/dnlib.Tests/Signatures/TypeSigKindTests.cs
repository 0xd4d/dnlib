// dnlib: See LICENSE.txt for more info

using System;
using System.Linq;
using dnlib.DotNet;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Signatures {
	/// <summary>
	/// A <see cref="TypeSig"/> has a property for every kind of signature (<c>IsPointer</c>, <c>IsSZArray</c>,
	/// ...): exactly the properties of its kind are true. A generic parameter in a signature (<c>!0</c>,
	/// <c>!!0</c>) only is a number: if the signature was read from a type or method, it also knows that owner.
	/// </summary>
	public class TypeSigKindTests {
		static readonly ModuleDefUser module = new("Test.dll");

		static readonly string[] kindProperties = [
			nameof(TypeSig.IsTypeDefOrRef), nameof(TypeSig.IsCorLibType), nameof(TypeSig.IsClassSig),
			nameof(TypeSig.IsValueTypeSig), nameof(TypeSig.IsGenericParameter), nameof(TypeSig.IsGenericTypeParameter),
			nameof(TypeSig.IsGenericMethodParameter), nameof(TypeSig.IsSentinel), nameof(TypeSig.IsFunctionPointer),
			nameof(TypeSig.IsGenericInstanceType), nameof(TypeSig.IsPointer), nameof(TypeSig.IsByRef),
			nameof(TypeSig.IsSingleOrMultiDimensionalArray), nameof(TypeSig.IsArray), nameof(TypeSig.IsSZArray),
			nameof(TypeSig.IsModifier), nameof(TypeSig.IsRequiredModifier), nameof(TypeSig.IsOptionalModifier),
			nameof(TypeSig.IsPinned), nameof(TypeSig.IsValueArray), nameof(TypeSig.IsModuleSig), nameof(TypeSig.IsVarZapSig),
			nameof(TypeSig.IsNativeValueTypeZapSig), nameof(TypeSig.IsCanonZapSig), nameof(TypeSig.IsInvalid),
		];

		static TypeSig Create(string kind) {
			var int32 = module.CorLibTypes.Int32;
			var typeRef = new TypeRefUser(module, "Ns", "Type", module.CorLibTypes.AssemblyRef);
			return kind switch {
				"core library type" => int32,
				"class" => new ClassSig(typeRef),
				"value type" => new ValueTypeSig(typeRef),
				"type parameter" => new GenericVar(0),
				"method parameter" => new GenericMVar(0),
				"sentinel" => new SentinelSig(),
				"function pointer" => new FnPtrSig(MethodSig.CreateStatic(module.CorLibTypes.Void)),
				"generic instance" => new GenericInstSig(new ClassSig(typeRef), int32),
				"pointer" => new PtrSig(int32),
				"reference" => new ByRefSig(int32),
				"array with bounds" => new ArraySig(int32, 2),
				"array" => new SZArraySig(int32),
				"required modifier" => new CModReqdSig(typeRef, int32),
				"optional modifier" => new CModOptSig(typeRef, int32),
				"pinned" => new PinnedSig(int32),
				"value array" => new ValueArraySig(int32, 4),
				"module" => new ModuleSig(1, int32),
				"generic parameter row" => new VarZapSig(1, module),
				"native view" => new NativeValueTypeZapSig(int32),
				"canonical type" => new CanonZapSig(module),
				// Users can't create it: it's the type of everything that got null instead of a type
				"invalid" => new PtrSig(null).Next,
				_ => throw new ArgumentException(kind),
			};
		}

		[Theory]
		[InlineData("core library type", nameof(TypeSig.IsTypeDefOrRef), nameof(TypeSig.IsCorLibType))]
		[InlineData("class", nameof(TypeSig.IsTypeDefOrRef), nameof(TypeSig.IsClassSig))]
		[InlineData("value type", nameof(TypeSig.IsTypeDefOrRef), nameof(TypeSig.IsValueTypeSig))]
		[InlineData("type parameter", nameof(TypeSig.IsGenericParameter), nameof(TypeSig.IsGenericTypeParameter))]
		[InlineData("method parameter", nameof(TypeSig.IsGenericParameter), nameof(TypeSig.IsGenericMethodParameter))]
		[InlineData("sentinel", nameof(TypeSig.IsSentinel))]
		[InlineData("function pointer", nameof(TypeSig.IsFunctionPointer))]
		[InlineData("generic instance", nameof(TypeSig.IsGenericInstanceType))]
		[InlineData("pointer", nameof(TypeSig.IsPointer))]
		[InlineData("reference", nameof(TypeSig.IsByRef))]
		[InlineData("array with bounds", nameof(TypeSig.IsSingleOrMultiDimensionalArray), nameof(TypeSig.IsArray))]
		[InlineData("array", nameof(TypeSig.IsSingleOrMultiDimensionalArray), nameof(TypeSig.IsSZArray))]
		[InlineData("required modifier", nameof(TypeSig.IsModifier), nameof(TypeSig.IsRequiredModifier))]
		[InlineData("optional modifier", nameof(TypeSig.IsModifier), nameof(TypeSig.IsOptionalModifier))]
		[InlineData("pinned", nameof(TypeSig.IsPinned))]
		[InlineData("value array", nameof(TypeSig.IsValueArray))]
		[InlineData("module", nameof(TypeSig.IsModuleSig))]
		// Fixed in this commit: the three kinds that the runtime uses in its own signatures and also reads in
		// a method signature of a file had no TypeSig class
		// The row isn't known here (the module wasn't read from a file): not known whether it's owned by a type or a method
		[InlineData("generic parameter row", nameof(TypeSig.IsGenericParameter), nameof(TypeSig.IsVarZapSig))]
		[InlineData("native view", nameof(TypeSig.IsNativeValueTypeZapSig))]
		[InlineData("canonical type", nameof(TypeSig.IsCanonZapSig))]
		[InlineData("invalid", nameof(TypeSig.IsInvalid))]
		public void OnlyThePropertiesOfTheKindAreTrue(string kind, params string[] expectedProperties) {
			var signature = Create(kind);

			var trueProperties = kindProperties.Where(name => (bool)typeof(TypeSig).GetProperty(name)!.GetValue(signature, null)!).ToArray();

			Assert.Equal(expectedProperties.OrderBy(a => a).ToArray(), trueProperties.OrderBy(a => a).ToArray());
		}

		// The list above has every property of TypeSig that says what kind of signature it is
		[Fact]
		public void EveryKindPropertyIsChecked() {
			var otherProperties = new[] { nameof(TypeSig.IsValueType), nameof(TypeSig.IsPrimitive) };
			var properties = typeof(TypeSig).GetProperties().Where(a => a.PropertyType == typeof(bool) && a.Name.StartsWith("Is", StringComparison.Ordinal)).Select(a => a.Name);

			Assert.Equal(kindProperties.OrderBy(a => a).ToArray(), properties.Except(otherProperties).OrderBy(a => a).ToArray());
		}

		[Fact]
		public void GenericParameterThatWasCreatedHasNoOwner() {
			var typeParameter = new GenericVar(2);
			var methodParameter = new GenericMVar(3);

			Assert.True(typeParameter.IsTypeVar);
			Assert.False(typeParameter.IsMethodVar);
			Assert.True(methodParameter.IsMethodVar);
			Assert.False(methodParameter.IsTypeVar);
			Assert.Equal(2U, typeParameter.Number);
			Assert.Equal(3U, methodParameter.Number);
			Assert.Equal("!2", typeParameter.FullName);
			Assert.Equal("!!3", methodParameter.FullName);
			foreach (var parameter in new GenericSig[] { typeParameter, methodParameter }) {
				Assert.False(parameter.HasOwner);
				Assert.False(parameter.HasOwnerType);
				Assert.False(parameter.HasOwnerMethod);
				Assert.Null(parameter.OwnerType);
				Assert.Null(parameter.OwnerMethod);
				Assert.Null(parameter.GenericParam);
			}
		}

		[Fact]
		public void GenericParameterOfAReadSignatureHasItsOwner() {
			const string source = @"
public class Generic<TFirst, TSecond> {
	public TSecond Field;
	public TMethod Method<TOther, TMethod>(TFirst first, TMethod second) => second;
}";
			using var compiled = ModuleDefMD.Load(CSharpCompiler.Compile(source).Image);
			var type = compiled.Find("Generic`2", isReflectionName: true)!;
			var method = type.FindMethod("Method")!;

			var fieldType = Assert.IsType<GenericVar>(type.FindField("Field")!.FieldType);
			Assert.Equal(1U, fieldType.Number);
			Assert.True(fieldType.HasOwner);
			Assert.True(fieldType.HasOwnerType);
			Assert.False(fieldType.HasOwnerMethod);
			Assert.Same(type, fieldType.OwnerType);
			Assert.Null(fieldType.OwnerMethod);
			Assert.Same(type.GenericParameters[1], fieldType.GenericParam);
			Assert.Equal("TSecond", fieldType.GenericParam!.Name);

			var firstParameter = Assert.IsType<GenericVar>(method.MethodSig.Params[0]);
			Assert.Same(type, firstParameter.OwnerType);
			Assert.Equal("TFirst", firstParameter.GenericParam!.Name);

			var returnType = Assert.IsType<GenericMVar>(method.MethodSig.RetType);
			Assert.Equal(1U, returnType.Number);
			Assert.True(returnType.HasOwner);
			Assert.True(returnType.HasOwnerMethod);
			Assert.False(returnType.HasOwnerType);
			Assert.Same(method, returnType.OwnerMethod);
			Assert.Same(method.GenericParameters[1], returnType.GenericParam);
			Assert.Equal("TMethod", returnType.GenericParam!.Name);

			// The owner isn't compared: it's the same parameter as one without an owner
			Assert.True(new SigComparer().Equals(returnType, new GenericMVar(1)));
			Assert.False(new SigComparer().Equals(returnType, new GenericMVar(0)));
			Assert.False(new SigComparer().Equals((TypeSig)fieldType, new GenericMVar(1)));
		}

		// A number that the owner has no parameter for
		[Fact]
		public void GenericParameterWithANumberThatTheOwnerDoesNotHave() {
			var type = new TypeDefUser("Ns", "Generic`1");
			type.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));

			Assert.Same(type.GenericParameters[0], new GenericVar(0, type).GenericParam);
			Assert.Null(new GenericVar(1, type).GenericParam);
			Assert.True(new GenericVar(1, type).HasOwnerType);
		}

		class GenericType<T1, T2, T3> where T2 : struct where T3 : Enum {
			public void Method<M1, M2, M3>() where M2 : struct where M3 : Enum { }
		}

		// System.Type.IsValueType is true if a generic parameter has the struct (or unmanaged) constraint or if its constraint is
		// System.Enum. TypeSig.IsValueType is false, and it's documented (IType.IsValueType).
		// Don't change it in a minor version, external code depends on it. Tested with dnSpyEx in December 2026: its C# and VB
		// decompilers remove casts that are needed, (int)((object)value) becomes (int)value. de4dot's MethodsRewriter expects an
		// object of the value type and would throw. It could be changed in the next major version (eg. 6.0.0).
		[Fact]
		public void GenericParameterIsNeverAValueType() {
			using var testModule = ModuleDefMD.Load(typeof(TypeSigKindTests).Assembly.Location);
			var type = testModule.Find(typeof(GenericType<,,>).FullName!, isReflectionName: true)!;
			var method = type.FindMethod("Method")!;
			var reflectionType = typeof(GenericType<,,>);
			bool[] expectedReflection = [false, true, true];

			Assert.Equal(expectedReflection, reflectionType.GetGenericArguments().Select(a => a.IsValueType));
			Assert.Equal(expectedReflection, reflectionType.GetMethod("Method")!.GetGenericArguments().Select(a => a.IsValueType));
			for (int i = 0; i < expectedReflection.Length; i++) {
				var typeParameter = new GenericVar(i, type);
				var methodParameter = new GenericMVar(i, method);
				// The owner is known, so the constraints are known too
				Assert.Equal(i == 1, typeParameter.GenericParam!.HasNotNullableValueTypeConstraint);
				Assert.Equal(i == 1, methodParameter.GenericParam!.HasNotNullableValueTypeConstraint);
				Assert.False(typeParameter.IsValueType);
				Assert.False(methodParameter.IsValueType);
				Assert.False(new TypeSpecUser(typeParameter).IsValueType);
				Assert.False(new TypeSpecUser(methodParameter).IsValueType);
			}
		}
	}
}
