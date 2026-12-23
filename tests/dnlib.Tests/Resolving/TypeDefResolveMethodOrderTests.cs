// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// <see cref="TypeDef.Resolve(MemberRef, SigComparerOptions)"/> with a method reference: how the name is
	/// compared, and which method is found if several methods of the type and its base types match. dnlib
	/// uses the order of the CLR's method lookup: the methods of a type are searched from the last one to the
	/// first one, but the class constructor, the default constructor and generic methods are found last, a
	/// value type's virtual methods first, and the virtual methods of a base type before its other methods.
	///
	/// The types are created by the tests and nothing is loaded by the runtime, so these tests show what dnlib
	/// does. <see cref="ClrMemberRefResolutionRuleTests"/> has the same cases and asks the runtime too: it finds
	/// the same methods, except where a comment here says something else. Some of the types aren't loaded by
	/// the runtime (an interface with a base type or as a base type, a class with a static virtual method, a
	/// method without a signature).
	/// </summary>
	public class TypeDefResolveMethodOrderTests {
		const MethodAttributes NonVirtual = MethodAttributes.Public | MethodAttributes.HideBySig;
		const MethodAttributes Override = MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.Virtual;
		const MethodAttributes NewVirtual = Override | MethodAttributes.NewSlot;
		const MethodAttributes Constructor = MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName;

		// The longest chain of base types that is searched (the type itself is the first one)
		const int MaxBaseTypeDepth = 1000;

		readonly ModuleDefUser module;

		ICorLibTypes CorLib => module.CorLibTypes;

		public TypeDefResolveMethodOrderTests() {
			module = new ModuleDefUser("Created.dll") { Kind = ModuleKind.Dll };
			new AssemblyDefUser("Created", new Version(1, 0, 0, 0)).Modules.Add(module);
		}

		// 'instance int32 ()'
		MethodSig IntSig => MethodSig.CreateInstance(CorLib.Int32);

		TypeDefUser AddClass(string name, ITypeDefOrRef? baseType = null) {
			var type = new TypeDefUser("", name, baseType) { Attributes = TypeAttributes.Public };
			module.Types.Add(type);
			return type;
		}

		TypeDefUser AddStruct(string name) {
			var type = AddClass(name, CorLib.GetTypeRef("System", "ValueType"));
			Assert.True(type.IsValueType);
			return type;
		}

		static MethodDefUser AddMethod(TypeDef owner, string name, MethodSig? signature, MethodAttributes attributes) {
			var method = new MethodDefUser(name, signature, MethodImplAttributes.IL, attributes);
			owner.Methods.Add(method);
			return method;
		}

		IMemberForwarded? Resolve(TypeDef type, string name, MethodSig signature, SigComparerOptions options = 0) =>
			type.Resolve(new MemberRefUser(module, name, signature, type), options);

		// Creates the types "T0" (returned), "T1", ... Every type's base type is the next one. The last type
		// has the number MaxBaseTypeDepth: it's the first one that is too far away from T0.
		static TypeDefUser[] CreateLongChain() {
			var types = new TypeDefUser[MaxBaseTypeDepth + 1];
			for (int i = MaxBaseTypeDepth; i >= 0; i--)
				types[i] = new TypeDefUser("", "T" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), i == MaxBaseTypeDepth ? null : types[i + 1]);
			return types;
		}

		// Found by mutation testing: the caller's options are used, eg. names can be compared without case
		[Fact]
		public void MethodNamesAreCaseSensitiveUnlessTheOptionIsUsed() {
			var type = AddClass("Holder");
			var method = AddMethod(type, "Method", IntSig, NonVirtual);

			Assert.Same(method, Resolve(type, "Method", IntSig));
			Assert.Null(Resolve(type, "METHOD", IntSig));
			Assert.Null(Resolve(type, "method", IntSig));
			Assert.Same(method, Resolve(type, "METHOD", IntSig, SigComparerOptions.CaseInsensitiveMethodFieldNames));
			Assert.Same(method, Resolve(type, "method", IntSig, SigComparerOptions.CaseInsensitiveMethodFieldNames | SigComparerOptions.PrivateScopeIsComparable));
		}

		// Found by mutation testing: a virtual method with the same name and another signature isn't found
		[Fact]
		public void VirtualMethodWithAnotherSignatureIsNotFound() {
			var type = AddClass("Holder");
			AddMethod(type, "Method", MethodSig.CreateInstance(CorLib.Int32, CorLib.Int32), NewVirtual);

			Assert.Null(Resolve(type, "Method", IntSig));
		}

		// A method without a signature has the invalid signature, which no reference matches
		[Theory]
		[InlineData(NonVirtual)]
		[InlineData(NewVirtual)]
		[InlineData(Constructor)]
		public void MethodWithoutASignatureIsNotFound(MethodAttributes attributes) {
			var type = AddClass("Holder");
			AddMethod(type, "Method", null, attributes);

			Assert.Null(Resolve(type, "Method", IntSig));
		}

		// Found by mutation testing: only the type and the 999 base types after it are searched. The runtime has
		// no limit: it finds the method of the 1000th base type.
		[Theory]
		[InlineData(MaxBaseTypeDepth - 1, true)]
		[InlineData(MaxBaseTypeDepth, false)]
		public void BaseTypesAreSearchedUpToTheMaxDepth(int depth, bool found) {
			var types = CreateLongChain();
			var method = AddMethod(types[depth], "Method", IntSig, NonVirtual);

			Assert.Same(found ? method : null, Resolve(types[0], "Method", IntSig));
		}

		// Found by mutation testing: a value type doesn't inherit the non-virtual methods of its base types.
		// The types are in the core library so that the base type of the struct is a TypeDef.
		[Fact]
		public void ValueTypeDoesNotInheritNonVirtualMethods() {
			var coreModule = new ModuleDefUser("mscorlib.dll") { Kind = ModuleKind.Dll };
			new AssemblyDefUser("mscorlib", new Version(4, 0, 0, 0)).Modules.Add(coreModule);
			var objectType = new TypeDefUser("System", "Object");
			var valueType = new TypeDefUser("System", "ValueType", objectType);
			var structType = new TypeDefUser("System", "Int32", valueType);
			var classType = new TypeDefUser("System", "String", objectType);
			foreach (var type in new[] { objectType, valueType, structType, classType })
				coreModule.Types.Add(type);
			Assert.True(structType.IsValueType);
			var signature = MethodSig.CreateInstance(coreModule.CorLibTypes.Int32);
			var objectMethod = AddMethod(objectType, "Method", signature, NonVirtual);
			AddMethod(valueType, "Other", signature, NonVirtual);
			var objectVirtual = AddMethod(objectType, "Virtual", signature, NewVirtual);

			Assert.Null(structType.Resolve(new MemberRefUser(coreModule, "Method", signature, structType)));
			Assert.Null(structType.Resolve(new MemberRefUser(coreModule, "Other", signature, structType)));
			// It inherits virtual methods, and a class inherits both
			Assert.Same(objectVirtual, structType.Resolve(new MemberRefUser(coreModule, "Virtual", signature, structType)));
			Assert.Same(objectMethod, classType.Resolve(new MemberRefUser(coreModule, "Method", signature, classType)));
		}

		// Found by mutation testing: nothing is searched after an interface. An interface with a base type
		// isn't valid.
		[Fact]
		public void BaseTypeOfAnInterfaceIsNotSearched() {
			var baseType = AddClass("Base");
			AddMethod(baseType, "Method", IntSig, NewVirtual);
			var type = AddClass("IHolder", baseType);
			type.Attributes |= TypeAttributes.Interface | TypeAttributes.Abstract;

			Assert.Null(Resolve(type, "Method", IntSig));
		}

		// Found by mutation testing: a value type's virtual method (its unboxed copy) is found before its
		// non-virtual methods, in any order
		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void VirtualMethodOfAValueTypeIsFoundBeforeANonVirtualMethod(bool virtualIsFirst) {
			var type = AddStruct("Holder");
			MethodDefUser virtualMethod;
			if (virtualIsFirst) {
				virtualMethod = AddMethod(type, "Method", IntSig, NewVirtual);
				AddMethod(type, "Method", IntSig, NonVirtual);
			}
			else {
				AddMethod(type, "Method", IntSig, NonVirtual);
				virtualMethod = AddMethod(type, "Method", IntSig, NewVirtual);
			}

			Assert.Same(virtualMethod, Resolve(type, "Method", IntSig));
		}

		// Found by mutation testing: the last of a value type's matching virtual methods is found
		[Fact]
		public void LastOfTwoVirtualMethodsOfAValueTypeIsFound() {
			var type = AddStruct("Holder");
			AddMethod(type, "Method", IntSig, NewVirtual);
			var last = AddMethod(type, "Method", IntSig, NewVirtual);

			Assert.Same(last, Resolve(type, "Method", IntSig));
		}

		// Found by mutation testing: the last of a value type's matching non-virtual methods is found (a value
		// type is searched to the end since a virtual method would be found first)
		[Fact]
		public void LastOfTwoNonVirtualMethodsOfAValueTypeIsFound() {
			var type = AddStruct("Holder");
			AddMethod(type, "Method", IntSig, NonVirtual);
			var last = AddMethod(type, "Method", IntSig, NonVirtual);

			Assert.Same(last, Resolve(type, "Method", IntSig));
		}

		// Found by mutation testing: the last of a base type's matching non-virtual methods is found
		[Fact]
		public void LastOfTwoNonVirtualMethodsOfABaseTypeIsFound() {
			var baseType = AddClass("Base");
			AddMethod(baseType, "Method", IntSig, NonVirtual);
			var last = AddMethod(baseType, "Method", IntSig, NonVirtual);
			var type = AddClass("Derived", baseType);

			Assert.Same(last, Resolve(type, "Method", IntSig));
		}

		// Found by mutation testing: a base type's virtual method is found before its non-virtual methods
		[Fact]
		public void VirtualMethodOfABaseTypeIsFoundBeforeItsNonVirtualMethod() {
			var baseType = AddClass("Base");
			var virtualMethod = AddMethod(baseType, "Method", IntSig, NewVirtual);
			var nonVirtualMethod = AddMethod(baseType, "Method", IntSig, NonVirtual);
			var type = AddClass("Derived", baseType);

			Assert.Same(virtualMethod, Resolve(type, "Method", IntSig));
			// The type's own non-virtual method is found before its virtual method
			Assert.Same(nonVirtualMethod, Resolve(baseType, "Method", IntSig));
		}

		// Found by mutation testing: the last of several class constructors is the one the CLR uses as the class
		// constructor, and that one is found after all other methods
		[Fact]
		public void FirstOfTwoClassConstructorsIsFound() {
			var type = AddClass("Holder");
			var signature = MethodSig.CreateStatic(CorLib.Void);
			var attributes = MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName;
			var first = AddMethod(type, ".cctor", signature, attributes);
			AddMethod(type, ".cctor", signature, attributes);

			Assert.Same(first, Resolve(type, ".cctor", signature));
		}

		// Found by mutation testing: the same for the default constructor
		[Fact]
		public void FirstOfTwoDefaultConstructorsIsFound() {
			var type = AddClass("Holder");
			var signature = MethodSig.CreateInstance(CorLib.Void);
			var first = AddMethod(type, ".ctor", signature, Constructor);
			AddMethod(type, ".ctor", signature, Constructor);

			Assert.Same(first, Resolve(type, ".ctor", signature));
		}

		// Found by mutation testing: a constructor with parameters is a method like any other, the last one is found
		[Fact]
		public void LastOfTwoConstructorsWithParametersIsFound() {
			var type = AddClass("Holder");
			var signature = MethodSig.CreateInstance(CorLib.Void, CorLib.Int32);
			AddMethod(type, ".ctor", signature, Constructor);
			var last = AddMethod(type, ".ctor", signature, Constructor);

			Assert.Same(last, Resolve(type, ".ctor", signature));
		}

		// Adds a method with a generic parameter whose signature isn't generic. That isn't valid, but it's the
		// only way a generic method and another method can match the same reference. The runtime (.NET) loads
		// the type, and for it a method is generic if its signature is generic: this one is a method like any
		// other.
		MethodDefUser AddGenericMethodWithNormalSignature(TypeDef owner) {
			var method = AddMethod(owner, "Method", IntSig, NonVirtual);
			method.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			return method;
		}

		// Fixed in this commit: a method was a generic method if it had generic parameters, and the generic methods
		// of a type that isn't generic are found after its other non-virtual methods. So the first method was found
		// here. For the runtime a method is generic if its signature is generic, see
		// AddGenericMethodWithNormalSignature: it finds the last method.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void MethodWithAGenericParameterAndANormalSignatureIsFoundLikeAnyOtherMethod(bool searchFromDerivedType) {
			var holder = AddClass("Holder");
			AddMethod(holder, "Method", IntSig, NonVirtual);
			var lastMethod = AddGenericMethodWithNormalSignature(holder);
			var type = searchFromDerivedType ? AddClass("Derived", holder) : holder;

			Assert.Same(lastMethod, Resolve(type, "Method", IntSig));
		}

		// Found by mutation testing: in a generic type they're in declaration order like all other methods
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void GenericMethodOfAGenericTypeIsFoundInDeclarationOrder(bool searchFromDerivedType) {
			var holder = AddClass("Holder`1");
			holder.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			AddMethod(holder, "Method", IntSig, NonVirtual);
			var genericMethod = AddGenericMethodWithNormalSignature(holder);
			var type = searchFromDerivedType ? AddClass("Derived", holder) : holder;

			Assert.Same(genericMethod, Resolve(type, "Method", IntSig));
		}

		// Found by mutation testing: if several virtual methods match, the methods that aren't virtual and the
		// methods with another signature aren't checked again
		[Fact]
		public void OnlyMatchingVirtualMethodsAreCheckedIfSeveralMatch() {
			var baseType = AddClass("Base");
			AddMethod(baseType, "Method", IntSig, Override);
			var lastVirtual = AddMethod(baseType, "Method", IntSig, Override);
			AddMethod(baseType, "Method", MethodSig.CreateInstance(CorLib.Int32, CorLib.Int32), Override);
			AddMethod(baseType, "Method", IntSig, NonVirtual);
			var type = AddClass("Derived", baseType);

			Assert.Same(lastVirtual, Resolve(type, "Method", IntSig));
		}

		// Two virtual methods that don't create a new slot: the last one is found unless a base type has a
		// virtual method they override, then it's the first one
		TypeDefUser AddTypeWithTwoOverrides(ITypeDefOrRef? baseType, out MethodDefUser first, out MethodDefUser last) {
			var type = AddClass("Holder", baseType);
			first = AddMethod(type, "Method", IntSig, Override);
			last = AddMethod(type, "Method", IntSig, Override);
			return type;
		}

		[Fact]
		public void FirstOfTwoOverridesIsFound() {
			var baseType = AddClass("Base");
			AddMethod(baseType, "Method", IntSig, NewVirtual);
			var type = AddTypeWithTwoOverrides(baseType, out var first, out _);

			Assert.Same(first, Resolve(type, "Method", IntSig));
		}

		// Found by mutation testing: only a virtual instance method with the same name can be overridden
		[Theory]
		[InlineData("Method", NonVirtual)]
		[InlineData("Method", NewVirtual | MethodAttributes.Static)]
		[InlineData("Other", NewVirtual)]
		public void BaseMethodThatIsNotOverridden(string baseMethodName, MethodAttributes baseMethodAttributes) {
			var baseType = AddClass("Base");
			AddMethod(baseType, baseMethodName, IntSig, baseMethodAttributes);
			var type = AddTypeWithTwoOverrides(baseType, out _, out var last);

			Assert.Same(last, Resolve(type, "Method", IntSig));
		}

		// Found by mutation testing: no method of a type after an interface is overridden. An interface that is
		// a base type or has a base type isn't valid.
		[Fact]
		public void MethodOfTheBaseTypeOfAnInterfaceIsNotOverridden() {
			var baseType = AddClass("Base");
			AddMethod(baseType, "Method", IntSig, NewVirtual);
			var interfaceType = AddClass("IBase", baseType);
			interfaceType.Attributes |= TypeAttributes.Interface | TypeAttributes.Abstract;
			var type = AddTypeWithTwoOverrides(interfaceType, out _, out var last);

			Assert.Same(last, Resolve(type, "Method", IntSig));
		}

		// Found by mutation testing: an overridden method is searched for in the 999 base types after the type.
		// The runtime has no limit: the first method is found in both cases.
		[Theory]
		[InlineData(MaxBaseTypeDepth - 1, true)]
		[InlineData(MaxBaseTypeDepth, false)]
		public void OverriddenMethodIsSearchedUpToTheMaxDepth(int depth, bool isOverride) {
			var types = CreateLongChain();
			var first = AddMethod(types[0], "Method", IntSig, Override);
			var last = AddMethod(types[0], "Method", IntSig, Override);
			AddMethod(types[depth], "Method", IntSig, NewVirtual);

			Assert.Same(isOverride ? first : last, Resolve(types[0], "Method", IntSig));
		}
	}
}
