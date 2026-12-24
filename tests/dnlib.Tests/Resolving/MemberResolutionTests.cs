// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// Finding the method or field that a reference (<see cref="MemberRef"/>) refers to, and finding members by
	/// name and signature in a type and its base types. dnlib follows the CLR's rules (MemberLoader::FindMethod()
	/// and FindField() in the runtime's memberload.cpp).
	/// </summary>
	public class MemberResolutionTests : IDisposable {
		const string Source = @"
public class Base<T> {
	public int Field;
	public T GenericField;
	public T Property { get; set; }
	public event System.Action<T> Changed;
	public Base() { }
	public Base(T value) { }
	public void Method(T value) { }
	public unsafe void Shapes(T[] a, T[,] b, System.Collections.Generic.List<T> c, ref T d, delegate*<T, T[]> e, System.Func<T[], T> f) { }
	public virtual void Virtual() { }
	public static void Static() { }
}
public class Derived : Base<int> {
	public void OwnMethod() { }
}
public class MostDerived : Derived { }
public struct Struct {
	public override string ToString() => null;
}
public class WithStaticConstructor {
	public static int Value;
	static WithStaticConstructor() { Value = 1; }
}
";
		readonly ModuleDefMD module;
		readonly TypeDef baseType, derived, mostDerived;

		public MemberResolutionTests() {
			module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image);
			baseType = module.Find("Base`1", isReflectionName: true)!;
			derived = module.Find("Derived", isReflectionName: true)!;
			mostDerived = module.Find("MostDerived", isReflectionName: true)!;
		}

		public void Dispose() => module.Dispose();

		ICorLibTypes CorLib => module.CorLibTypes;

		[Fact]
		public void MethodIsFoundInTheTypeItself() {
			var found = derived.FindMethodCheckBaseType("OwnMethod", MethodSig.CreateInstance(CorLib.Void));

			Assert.Same(derived.FindMethod("OwnMethod"), found);
		}

		[Fact]
		public void MethodIsFoundInABaseType() {
			var found = mostDerived.FindMethodCheckBaseType("Virtual", MethodSig.CreateInstance(CorLib.Void));

			Assert.Same(baseType.FindMethod("Virtual"), found);
		}

		[Fact]
		public void MethodWithAnotherSignatureIsNotFound() {
			Assert.Null(derived.FindMethodCheckBaseType("OwnMethod", MethodSig.CreateInstance(CorLib.Int32)));
			Assert.Null(derived.FindMethodCheckBaseType("NoSuchMethod", MethodSig.CreateInstance(CorLib.Void)));
		}

		// Fixed in 9abb86f2: Derived's base type is Base<int>, so Base<T>.Method(T) is Method(int) in Derived.
		// It was only found with the signature Method(!0), which is what the CLR doesn't find.
		[Fact]
		public void MethodOfAGenericBaseTypeIsFoundWithTheGenericArgumentsOfTheBaseType() {
			var expected = baseType.FindMethod("Method");

			Assert.Same(expected, derived.FindMethodCheckBaseType("Method", MethodSig.CreateInstance(CorLib.Void, CorLib.Int32)));
			Assert.Same(expected, mostDerived.FindMethodCheckBaseType("Method", MethodSig.CreateInstance(CorLib.Void, CorLib.Int32)));
			Assert.Null(derived.FindMethodCheckBaseType("Method", MethodSig.CreateInstance(CorLib.Void, new GenericVar(0))));
			Assert.Null(derived.FindMethodCheckBaseType("Method", MethodSig.CreateInstance(CorLib.Void, CorLib.String)));
		}

		// T can be anywhere in a signature: in arrays, generic instances, by reference types and function pointers.
		// Shapes(T[], T[,], List<T>, ref T, delegate*<T, T[]>, Func<T[], T>) is found with int in every place.
		[Fact]
		public void GenericArgumentIsUsedInEveryPartOfASignature() {
			var expected = baseType.FindMethod("Shapes")!;
			var original = expected.MethodSig.Params;

			// The same signature with another type instead of T
			MethodSig CreateSignature(TypeSig t) {
				var array = (ArraySig)original[1];
				var list = ((GenericInstSig)original[2]).GenericType;
				var functionPointer = ((FnPtrSig)original[4]).MethodSig;
				var func = ((GenericInstSig)original[5]).GenericType;
				return MethodSig.CreateInstance(CorLib.Void,
					new SZArraySig(t),
					new ArraySig(t, array.Rank, array.Sizes, array.LowerBounds),
					new GenericInstSig(list, t),
					new ByRefSig(t),
					new FnPtrSig(new MethodSig(functionPointer.CallingConvention, 0, new SZArraySig(t), t)),
					new GenericInstSig(func, new SZArraySig(t), t));
			}

			// The signature that the test creates is the method's own signature if nothing is replaced
			Assert.Same(expected, baseType.FindMethod("Shapes", CreateSignature(new GenericVar(0))));
			Assert.Same(expected, mostDerived.FindMethodCheckBaseType("Shapes", CreateSignature(CorLib.Int32)));
			Assert.Null(mostDerived.FindMethodCheckBaseType("Shapes", CreateSignature(new GenericVar(0))));
			Assert.Null(mostDerived.FindMethodCheckBaseType("Shapes", CreateSignature(CorLib.String)));
		}

		[Fact]
		public void MethodOfTheGenericTypeItselfIsFoundWithItsGenericParameter() =>
			Assert.Same(baseType.FindMethod("Method"), baseType.FindMethodCheckBaseType("Method", MethodSig.CreateInstance(CorLib.Void, new GenericVar(0))));

		[Fact]
		public void FieldIsFoundInABaseType() =>
			Assert.Same(baseType.FindField("Field"), mostDerived.FindFieldCheckBaseType("Field", new FieldSig(CorLib.Int32)));

		// The same for fields, properties and events: T is int in Derived and MostDerived
		[Fact]
		public void OtherMembersOfAGenericBaseTypeAreFoundWithTheGenericArgumentsOfTheBaseType() {
			var genericParameter = new GenericVar(0);
			TypeSpec ActionOf(TypeSig argument) => new TypeSpecUser(new GenericInstSig(new ClassSig(CorLib.GetTypeRef("System", "Action`1")), argument));

			Assert.Same(baseType.FindField("GenericField"), mostDerived.FindFieldCheckBaseType("GenericField", new FieldSig(CorLib.Int32)));
			Assert.Null(mostDerived.FindFieldCheckBaseType("GenericField", new FieldSig(genericParameter)));
			Assert.Null(mostDerived.FindFieldCheckBaseType("GenericField", new FieldSig(CorLib.String)));

			Assert.Same(baseType.FindProperty("Property"), mostDerived.FindPropertyCheckBaseType("Property", PropertySig.CreateInstance(CorLib.Int32)));
			Assert.Null(mostDerived.FindPropertyCheckBaseType("Property", PropertySig.CreateInstance(genericParameter)));
			Assert.Null(mostDerived.FindPropertyCheckBaseType("Property", PropertySig.CreateInstance(CorLib.String)));
			Assert.Null(mostDerived.FindProperty("Property", PropertySig.CreateInstance(CorLib.Int32)));

			Assert.Same(baseType.FindEvent("Changed"), mostDerived.FindEventCheckBaseType("Changed", ActionOf(CorLib.Int32)));
			Assert.Null(mostDerived.FindEventCheckBaseType("Changed", ActionOf(genericParameter)));
			Assert.Null(mostDerived.FindEventCheckBaseType("Changed", ActionOf(CorLib.String)));
			Assert.Null(mostDerived.FindEvent("Changed", ActionOf(CorLib.Int32)));

			// In the generic type itself, T is its generic parameter
			Assert.Same(baseType.FindProperty("Property"), baseType.FindPropertyCheckBaseType("Property", PropertySig.CreateInstance(genericParameter)));
			Assert.Same(baseType.FindEvent("Changed"), baseType.FindEventCheckBaseType("Changed", ActionOf(genericParameter)));
		}

		// Fixed in ff3b620f
		[Fact]
		public void BaseTypesThatFormACycleDoNotHang() {
			var a = new TypeDefUser("A");
			var b = new TypeDefUser("B", a);
			a.BaseType = b;
			var cycleModule = new ModuleDefUser("Cycle.dll");
			cycleModule.Types.Add(a);
			cycleModule.Types.Add(b);

			Assert.Null(a.FindMethodCheckBaseType("M", MethodSig.CreateInstance(cycleModule.CorLibTypes.Void)));
			Assert.Null(a.FindFieldCheckBaseType("F", new FieldSig(cycleModule.CorLibTypes.Int32)));
			Assert.Null(a.FindMethodCheckBaseType("M"));
		}

		MemberRefUser CreateMethodRef(TypeDef type, string name, MethodSig signature) => new MemberRefUser(module, name, signature, type);

		[Fact]
		public void MemberRefResolvesToAMethodOfItsType() {
			var reference = CreateMethodRef(derived, "OwnMethod", MethodSig.CreateInstance(CorLib.Void));

			Assert.Same(derived.FindMethod("OwnMethod"), derived.Resolve(reference));
		}

		[Fact]
		public void MemberRefResolvesToAnInheritedMethod() {
			var reference = CreateMethodRef(mostDerived, "Virtual", MethodSig.CreateInstance(CorLib.Void));

			Assert.Same(baseType.FindMethod("Virtual"), mostDerived.Resolve(reference));
		}

		[Fact]
		public void MemberRefResolvesToAnInheritedStaticMethod() {
			var reference = CreateMethodRef(derived, "Static", MethodSig.CreateStatic(CorLib.Void));

			Assert.Same(baseType.FindMethod("Static"), derived.Resolve(reference));
		}

		// Fixed in this commit: a member of an array, a pointer or a byref (a TypeSpec) was looked for in its element type
		// (the TypeSpec's ScopeType). The CLR looks for it in the array type: System.Array's members and the methods that
		// only the runtime has (Get, Set, Address, the constructors). Byrefs have no members.
		[Fact]
		public void MemberRefOfAnArrayOrAByrefIsNotAMemberOfTheElementType() {
			var resolver = new Resolver(new AssemblyResolver());
			var elementType = derived.ToTypeSig()!;
			IMemberForwarded? Resolve(TypeSig parent, string name, MethodSig sig) => resolver.Resolve(new MemberRefUser(module, name, sig, new TypeSpecUser(parent)));

			// The type itself (a TypeSpec with a ClassSig) and a generic instance are found
			Assert.Same(derived.FindMethod("OwnMethod"), Resolve(elementType, "OwnMethod", MethodSig.CreateInstance(CorLib.Void)));
			Assert.Same(baseType.FindMethod("Virtual"), Resolve(new GenericInstSig((ClassSig)baseType.ToTypeSig()!, CorLib.Int32), "Virtual", MethodSig.CreateInstance(CorLib.Void)));

			Assert.Null(Resolve(new ArraySig(elementType, 2), ".ctor", MethodSig.CreateInstance(CorLib.Void, CorLib.Int32, CorLib.Int32)));
			Assert.Null(Resolve(new SZArraySig(elementType), "OwnMethod", MethodSig.CreateInstance(CorLib.Void)));
			Assert.Null(Resolve(new ByRefSig(elementType), "OwnMethod", MethodSig.CreateInstance(CorLib.Void)));
			Assert.Null(Resolve(new PtrSig(elementType), "OwnMethod", MethodSig.CreateInstance(CorLib.Void)));
			// System.Array's (inherited) methods, if the resolver finds the core library's System.Array
			var toString = Resolve(new SZArraySig(elementType), "ToString", MethodSig.CreateInstance(CorLib.String)) as MethodDef;
			if (resolver.Resolve(CorLib.GetTypeRef("System", "Array"), module) is not null)
				Assert.Equal("System.Object", toString?.DeclaringType?.FullName);
			else
				Assert.Null(toString);
		}

		// The CLR looks for the members of a pointer or a function pointer in System.UIntPtr: a call of `int32 int32*::get_Size()`
		// returns 8.
		// Fixed in this commit: they were never found
		[Fact]
		public void MembersOfAPointerAreTheMembersOfUIntPtr() {
			var resolver = new AssemblyResolver();
			resolver.PostSearchPaths.Add(System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location)!);
			var context = new ModuleContext(resolver);
			context.Resolver = new Resolver(resolver);
			module.Context = context;
			IMemberForwarded? Resolve(TypeSig parent, string name, CallingConventionSig sig) =>
				context.Resolver.Resolve(new MemberRefUser(module, name) { Signature = sig, Class = new TypeSpecUser(parent) });

			foreach (var parent in new TypeSig[] { new PtrSig(CorLib.Int32), new FnPtrSig(MethodSig.CreateStatic(CorLib.Void)) }) {
				Assert.Equal("System.Int32 System.UIntPtr::get_Size()", Resolve(parent, "get_Size", MethodSig.CreateStatic(CorLib.Int32))?.FullName);
				Assert.Equal("System.UIntPtr System.UIntPtr::Zero", Resolve(parent, "Zero", new FieldSig(CorLib.UIntPtr))?.FullName);
			}
			Assert.Null(Resolve(new ByRefSig(CorLib.Int32), "get_Size", MethodSig.CreateStatic(CorLib.Int32)));
		}

		// Fixed in this commit: a generic parameter in the type of a modifier wasn't replaced when a base type's methods were
		// searched
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void GenericParameterInAModifierIsReplaced(bool isParameterItself) {
			ITypeDefOrRef CreateModifier(TypeSig argument) =>
				isParameterItself ? new TypeSpecUser(argument) : new TypeSpecUser(new GenericInstSig(new ClassSig(CorLib.GetTypeRef("System", "Action`1")), argument));
			var method = new MethodDefUser("WithModifier", MethodSig.CreateStatic(CorLib.Void, new CModOptSig(CreateModifier(new GenericVar(0)), CorLib.Int32)),
				MethodAttributes.Public | MethodAttributes.Static);
			baseType.Methods.Add(method);

			var argument = isParameterItself ? CorLib.Int32.TypeDefOrRef : CreateModifier(CorLib.Int32);
			Assert.Same(method, derived.Resolve(CreateMethodRef(derived, "WithModifier", MethodSig.CreateStatic(CorLib.Void, new CModOptSig(argument, CorLib.Int32)))));
			var wrongArgument = isParameterItself ? CorLib.String.TypeDefOrRef : CreateModifier(CorLib.String);
			Assert.Null(derived.Resolve(CreateMethodRef(derived, "WithModifier", MethodSig.CreateStatic(CorLib.Void, new CModOptSig(wrongArgument, CorLib.Int32)))));
		}

		// Fixed in this commit: exponential time. Every TypeSpec has two modifiers that are the next TypeSpec.
		[Theory]
		[InlineData(30, false)]
		[InlineData(15, false)]
		[InlineData(30, true)]
		[InlineData(200, false)]
		[InlineData(200, true)]
		public void ModifiersThatShareTypeSpecsAreReplacedQuickly(int count, bool isRead) {
			MethodSig CreateSig(TypeSig last) {
				ITypeDefOrRef type = new TypeSpecUser(new SZArraySig(last));
				for (int i = 0; i < count; i++)
					type = new TypeSpecUser(new CModOptSig(type, new CModOptSig(type, CorLib.Int32)));
				return MethodSig.CreateStatic(CorLib.Void, new CModOptSig(type, CorLib.Int32));
			}
			baseType.Methods.Add(new MethodDefUser("WithModifiers", CreateSig(new GenericVar(0)), MethodAttributes.Public | MethodAttributes.Static));
			var sig = CreateSig(CorLib.Int32);
			var wrongSig = CreateSig(CorLib.String);

			if (isRead) {
				var stream = new System.IO.MemoryStream();
				module.Write(stream);
				using (var readModule = ModuleDefMD.Load(stream.ToArray())) {
					var type = readModule.Find("Derived", isReflectionName: true)!;
					type.FindMethodCheckBaseType("WithModifiers", sig);
					Assert.Null(type.FindMethodCheckBaseType("WithModifiers", MethodSig.CreateStatic(CorLib.Void)));
				}
			}
			else {
				var found = derived.FindMethodCheckBaseType("WithModifiers", sig);
				var wrong = derived.FindMethodCheckBaseType("WithModifiers", wrongSig);
				// Longer chains are too deep for the recursion limit
				if (count == 15) {
					Assert.NotNull(found);
					Assert.Null(wrong);
				}
			}
		}

		// Fixed in a6e6c94d: the CLR doesn't look for instance constructors in base types
		[Fact]
		public void MemberRefDoesNotResolveToAnInheritedConstructor() {
			// Base<int> has .ctor(int), Derived doesn't
			var reference = CreateMethodRef(derived, ".ctor", MethodSig.CreateInstance(CorLib.Void, CorLib.Int32));

			Assert.Null(derived.Resolve(reference));
		}

		[Fact]
		public void MemberRefResolvesToTheTypesOwnConstructor() {
			var reference = CreateMethodRef(derived, ".ctor", MethodSig.CreateInstance(CorLib.Void));

			Assert.Same(derived.FindDefaultConstructor(), derived.Resolve(reference));
		}

		// Fixed in c5d308de: the CLR also finds a method without access flags. Using it fails later, with an
		// access check, if the reference is in another module.
		[Fact]
		public void MemberRefResolvesToAPrivateScopeMethod() {
			var method = derived.FindMethod("OwnMethod")!;
			method.Access = MethodAttributes.PrivateScope;
			var reference = CreateMethodRef(derived, "OwnMethod", MethodSig.CreateInstance(CorLib.Void));

			Assert.Same(method, derived.Resolve(reference));
		}

		[Fact]
		public void MemberRefWithAnotherSignatureDoesNotResolve() {
			var reference = CreateMethodRef(derived, "OwnMethod", MethodSig.CreateInstance(CorLib.Int32));

			Assert.Null(derived.Resolve(reference));
		}

		[Fact]
		public void FieldMemberRefResolvesToAFieldOfItsType() {
			var reference = new MemberRefUser(module, "Field", new FieldSig(CorLib.Int32), baseType);

			Assert.Same(baseType.FindField("Field"), baseType.Resolve(reference));
		}

		// The names are compared exactly unless the options say that the case of a name doesn't matter
		[Fact]
		public void MembersAreFoundWithoutCaseIfTheOptionsSaySo() {
			const SigComparerOptions methodsAndFields = SigComparerOptions.CaseInsensitiveMethodFieldNames;
			var methodSig = MethodSig.CreateInstance(CorLib.Void);
			var fieldSig = new FieldSig(CorLib.Int32);
			var propertySig = PropertySig.CreateInstance(new GenericVar(0));
			var eventType = baseType.FindEvent("Changed")!.EventType;

			Assert.Null(baseType.FindMethod("VIRTUAL", methodSig));
			Assert.Null(baseType.FindMethod("VIRTUAL", methodSig, SigComparerOptions.CaseInsensitivePropertyNames));
			Assert.Same(baseType.FindMethod("Virtual"), baseType.FindMethod("VIRTUAL", methodSig, methodsAndFields));
			Assert.Same(baseType.FindMethod("Virtual"), baseType.FindMethod("VIRTUAL", methodSig, methodsAndFields, module));

			Assert.Null(baseType.FindField("FIELD", fieldSig));
			Assert.Same(baseType.FindField("Field"), baseType.FindField("FIELD", fieldSig, methodsAndFields));
			Assert.Same(baseType.FindField("Field"), baseType.FindField("FIELD", fieldSig, methodsAndFields, module));

			Assert.Null(baseType.FindProperty("PROPERTY", propertySig));
			Assert.Null(baseType.FindProperty("PROPERTY", propertySig, methodsAndFields));
			Assert.Same(baseType.FindProperty("Property"), baseType.FindProperty("PROPERTY", propertySig, SigComparerOptions.CaseInsensitivePropertyNames));
			Assert.Same(baseType.FindProperty("Property"), baseType.FindProperty("PROPERTY", propertySig, SigComparerOptions.CaseInsensitivePropertyNames, module));

			Assert.Null(baseType.FindEvent("CHANGED", eventType));
			Assert.Same(baseType.FindEvent("Changed"), baseType.FindEvent("Changed", eventType));
			Assert.Same(baseType.FindEvent("Changed"), baseType.FindEvent("CHANGED", eventType, SigComparerOptions.CaseInsensitiveEventNames));
			Assert.Same(baseType.FindEvent("Changed"), baseType.FindEvent("CHANGED", eventType, SigComparerOptions.CaseInsensitiveEventNames, module));
		}

		[Fact]
		public void MembersOfABaseTypeAreFoundWithoutCaseIfTheOptionsSaySo() {
			const SigComparerOptions methodsAndFields = SigComparerOptions.CaseInsensitiveMethodFieldNames;
			var methodSig = MethodSig.CreateInstance(CorLib.Void);
			var fieldSig = new FieldSig(CorLib.Int32);
			// Derived is a Base<int>: the type of the property is int there
			var propertySig = PropertySig.CreateInstance(CorLib.Int32);

			Assert.Null(mostDerived.FindMethodCheckBaseType("VIRTUAL", methodSig));
			Assert.Same(baseType.FindMethod("Virtual"), mostDerived.FindMethodCheckBaseType("VIRTUAL", methodSig, methodsAndFields));
			Assert.Same(derived.FindMethod("OwnMethod"), mostDerived.FindMethodCheckBaseType("ownmethod", methodSig, methodsAndFields, module));

			Assert.Null(mostDerived.FindFieldCheckBaseType("FIELD", fieldSig));
			Assert.Same(baseType.FindField("Field"), mostDerived.FindFieldCheckBaseType("FIELD", fieldSig, methodsAndFields));
			Assert.Same(baseType.FindField("Field"), mostDerived.FindFieldCheckBaseType("FIELD", fieldSig, methodsAndFields, module));

			Assert.Null(mostDerived.FindPropertyCheckBaseType("PROPERTY", propertySig));
			Assert.Same(baseType.FindProperty("Property"), mostDerived.FindPropertyCheckBaseType("Property", propertySig));
			Assert.Same(baseType.FindProperty("Property"), mostDerived.FindPropertyCheckBaseType("PROPERTY", propertySig, SigComparerOptions.CaseInsensitivePropertyNames));
			Assert.Same(baseType.FindProperty("Property"), mostDerived.FindPropertyCheckBaseType("PROPERTY", propertySig, SigComparerOptions.CaseInsensitivePropertyNames, module));

			Assert.Same(baseType.FindEvent("Changed"), mostDerived.FindEventCheckBaseType("Changed"));
			Assert.Null(mostDerived.FindEventCheckBaseType("CHANGED"));
		}

		// The virtual method of a struct is found in the struct's own methods (the CLR's unboxed copy of it)
		[Fact]
		public void MemberRefResolvesToAVirtualMethodOfAStruct() {
			var structType = module.Find("Struct", isReflectionName: true)!;
			var reference = CreateMethodRef(structType, "ToString", MethodSig.CreateInstance(CorLib.String));

			Assert.Same(structType.FindMethod("ToString"), structType.Resolve(reference));
			// A method that the struct doesn't have isn't found in a base type: a struct inherits nothing
			Assert.Null(structType.Resolve(CreateMethodRef(structType, "Missing", MethodSig.CreateInstance(CorLib.Void))));
		}

		[Fact]
		public void MemberRefResolvesToAStaticConstructor() {
			var type = module.Find("WithStaticConstructor", isReflectionName: true)!;
			var reference = CreateMethodRef(type, ".cctor", MethodSig.CreateStatic(CorLib.Void));

			Assert.Same(type.FindStaticConstructor(), type.Resolve(reference));
			// A .cctor with another signature
			Assert.Null(type.Resolve(CreateMethodRef(type, ".cctor", MethodSig.CreateStatic(CorLib.Int32))));
		}

		// Several virtual methods with the same name and signature in one type (only possible in IL): the CLR
		// uses the last one that creates a new slot, or else the first one that overrides a base type's method
		[Theory, InlineData(false), InlineData(true)]
		public void MemberRefResolvesToTheVirtualMethodTheCLRUses(bool lastIsNewSlot) {
			var user = new ModuleDefUser("User.dll");
			var types = user.CorLibTypes;
			var baseUser = new TypeDefUser("Ns", "Base", types.Object.TypeDefOrRef);
			var derivedUser = new TypeDefUser("Ns", "Derived", baseUser);
			user.Types.Add(baseUser);
			user.Types.Add(derivedUser);
			var sig = MethodSig.CreateInstance(types.Void);
			const MethodAttributes virtualMethod = MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig;
			baseUser.Methods.Add(new MethodDefUser("M", sig, virtualMethod | MethodAttributes.NewSlot));
			var first = new MethodDefUser("M", sig, virtualMethod);
			var last = new MethodDefUser("M", sig, virtualMethod | (lastIsNewSlot ? MethodAttributes.NewSlot : 0));
			derivedUser.Methods.Add(first);
			derivedUser.Methods.Add(last);

			var resolved = derivedUser.Resolve(new MemberRefUser(user, "M", sig, derivedUser));

			Assert.Same(lastIsNewSlot ? last : first, resolved);
		}

		// A reference without a class, or with a module reference but no module of its own, has no type to
		// search
		[Fact]
		public void MemberRefWithoutAClassOrModuleDoesNotResolve() {
			var resolver = new Resolver(new AssemblyResolver());
			var noClass = new MemberRefUser(module, "OwnMethod", MethodSig.CreateInstance(CorLib.Void));
			var noModule = new MemberRefUser(null, "Global", MethodSig.CreateStatic(CorLib.Void), new ModuleRefUser(null, "Other.dll"));

			Assert.Null(resolver.Resolve(noClass));
			Assert.Null(resolver.Resolve(noModule));
		}

		// The class of a member of a generic type instance is a TypeSpec. The member is searched in the generic type.
		[Fact]
		public void MemberRefOfAGenericInstanceResolvesToTheMemberOfTheGenericType() {
			var instance = new TypeSpecUser(new GenericInstSig(new ClassSig(baseType), CorLib.Int32));
			var reference = new MemberRefUser(module, "Method", MethodSig.CreateInstance(CorLib.Void, new GenericVar(0)), instance);

			Assert.Same(baseType.FindMethod("Method"), new Resolver(new AssemblyResolver()).Resolve(reference));
		}

		// The reference can have the same name object as the member
		[Fact]
		public void MemberRefWithTheNameOfTheMemberResolves() {
			var field = baseType.FindField("Field")!;
			var method = derived.FindMethod("OwnMethod")!;

			Assert.Same(field, baseType.Resolve(new MemberRefUser(module, field.Name, new FieldSig(CorLib.Int32), baseType)));
			Assert.Same(method, derived.Resolve(new MemberRefUser(module, method.Name, MethodSig.CreateInstance(CorLib.Void), derived)));
		}
	}
}
