// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Collections.Generic;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Comparing {
	/// <summary>
	/// <see cref="SigComparer"/> and <see cref="Importer"/> call themselves for every part of a type or a
	/// signature. They stop after <see cref="RecursionCounter.MAX_RECURSION_COUNT"/> levels instead of running out
	/// of stack (an invalid file can have a signature that contains itself): two things that are too deep are
	/// then not equal, and a part that is too deep isn't imported.
	///
	/// The tests put the same kind of thing at every depth near the limit, so the limit is reached in each
	/// method that compares, hashes or imports that kind of thing.
	/// </summary>
	public class SigComparerDepthTests {
		const int Limit = RecursionCounter.MAX_RECURSION_COUNT;

		static readonly ModuleDefUser module = CreateModule("Module");
		static readonly ModuleDefUser library = CreateModule("Library");
		static readonly TypeDefUser outer;
		static readonly TypeDefUser nested;
		static readonly TypeDefUser genericMethodOwner;
		static readonly MethodDefUser genericMethod;

		static ModuleDefUser CreateModule(string name) {
			var module = new ModuleDefUser(name + ".dll");
			new AssemblyDefUser(name, new Version(1, 0, 0, 0)).Modules.Add(module);
			return module;
		}

		static SigComparerDepthTests() {
			outer = new TypeDefUser("Ns", "Outer", library.CorLibTypes.Object.TypeDefOrRef);
			library.Types.Add(outer);
			nested = new TypeDefUser("", "Nested", library.CorLibTypes.Object.TypeDefOrRef);
			outer.NestedTypes.Add(nested);
			genericMethodOwner = new TypeDefUser("Ns", "Owner", library.CorLibTypes.Object.TypeDefOrRef);
			library.Types.Add(genericMethodOwner);
			genericMethod = new MethodDefUser("M", MethodSig.CreateStaticGeneric(1, library.CorLibTypes.Void), MethodAttributes.Public | MethodAttributes.Static);
			genericMethod.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			genericMethodOwner.Methods.Add(genericMethod);
		}

		static TypeRefUser NestedRef() =>
			new TypeRefUser(module, "", "Nested", new TypeRefUser(module, "Ns", "Outer", new AssemblyRefUser(library.Assembly!)));

		// The kinds of types at the bottom of the nested signatures. Each pair is the same type: once as it's
		// defined, once as a reference, so that every kind of comparison is used.
		public static TheoryData<string> Leaves => new TheoryData<string> {
			"TypeDef/TypeRef", "TypeRef/TypeRef", "TypeDef/TypeDef", "TypeSpec/TypeSpec", "TypeDef/TypeSpec", "TypeRef/TypeSpec",
			"function pointer", "generic instance", "generic method instance", "modifier", "array",
		};

		static (TypeSig, TypeSig) CreateLeaves(string leaf) {
			TypeSig Def() => new ClassSig(nested);
			TypeSig Ref() => new ClassSig(NestedRef());
			TypeSig Spec(TypeSig sig) => new ClassSig(new TypeSpecUser(sig));
			switch (leaf) {
			case "TypeDef/TypeRef": return (Def(), Ref());
			case "TypeRef/TypeRef": return (Ref(), Ref());
			case "TypeDef/TypeDef": return (Def(), Def());
			case "TypeSpec/TypeSpec": return (Spec(Ref()), Spec(Ref()));
			case "TypeDef/TypeSpec": return (Def(), Spec(Ref()));
			case "TypeRef/TypeSpec": return (Ref(), Spec(Def()));
			case "function pointer":
				return (new FnPtrSig(MethodSig.CreateStatic(Def(), Ref())), new FnPtrSig(MethodSig.CreateStatic(Ref(), Def())));
			case "generic instance":
				return (new GenericInstSig((ClassSig)Def(), Ref()), new GenericInstSig((ClassSig)Ref(), Def()));
			case "generic method instance":
				return (new GenericMVar(0, genericMethod), new GenericMVar(0, genericMethod));
			case "modifier":
				return (new CModReqdSig(nested, Ref()), new CModReqdSig(NestedRef(), Def()));
			case "array":
				return (new ArraySig(Def(), 2), new ArraySig(Ref(), 2));
			default:
				throw new ArgumentException(leaf);
			}
		}

		// 'depth' levels of arrays around the type
		static TypeSig Wrap(TypeSig sig, int depth) {
			for (int i = 0; i < depth; i++)
				sig = i % 2 == 0 ? new SZArraySig(sig) : new PtrSig(sig);
			return sig;
		}

		static IEnumerable<int> DepthsNearTheLimit() {
			for (int depth = Limit - 8; depth <= Limit + 2; depth++)
				yield return depth;
		}

		// Shallow: equal, and the hash codes are equal. Too deep: not equal, and nothing throws.
		[Theory, MemberData(nameof(Leaves))]
		public void TypesAreComparedUpToTheLimit(string leaf) {
			var comparer = new SigComparer();
			var (a, b) = CreateLeaves(leaf);
			Assert.True(comparer.Equals(Wrap(a, 3), Wrap(b, 3)), leaf);
			Assert.Equal(comparer.GetHashCode(Wrap(a, 3)), comparer.GetHashCode(Wrap(b, 3)));

			foreach (int depth in DepthsNearTheLimit()) {
				var deepA = Wrap(a, depth);
				var deepB = Wrap(b, depth);
				comparer.Equals(deepA, deepB);
				comparer.GetHashCode(deepA);
				comparer.GetHashCode(deepB);
				// The same types in TypeSpecs, in a list, in a field signature, in a method signature, a local
				// signature, a generic method signature and a property signature
				comparer.Equals(new TypeSpecUser(deepA), new TypeSpecUser(deepB));
				comparer.Equals((IType)new TypeSpecUser(deepA), new TypeSpecUser(deepB));
				comparer.GetHashCode((IType)new TypeSpecUser(deepA));
				comparer.Equals(new List<TypeSig> { deepA }, new List<TypeSig> { deepB });
				comparer.Equals(new FieldSig(deepA), new FieldSig(deepB));
				comparer.GetHashCode(new FieldSig(deepA));
				comparer.Equals(MethodSig.CreateStatic(deepA), MethodSig.CreateStatic(deepB));
				comparer.GetHashCode(MethodSig.CreateStatic(deepA));
				comparer.Equals(new LocalSig(deepA), new LocalSig(deepB));
				comparer.GetHashCode(new LocalSig(deepA));
				comparer.Equals(new GenericInstMethodSig(deepA), new GenericInstMethodSig(deepB));
				comparer.GetHashCode(new GenericInstMethodSig(deepA));
				comparer.Equals(PropertySig.CreateStatic(deepA), PropertySig.CreateStatic(deepB));
				comparer.GetHashCode((CallingConventionSig)PropertySig.CreateStatic(deepA));
			}

			// Far below the limit everything is not equal: the comparer gave up
			Assert.False(comparer.Equals(Wrap(a, Limit + 10), Wrap(b, Limit + 10)));
		}

		// Members whose declaring type is a TypeSpec with a deep signature
		[Theory, MemberData(nameof(Leaves))]
		public void MembersOfDeepTypesAreComparedUpToTheLimit(string leaf) {
			var comparer = new SigComparer();
			var (a, b) = CreateLeaves(leaf);

			foreach (int depth in DepthsNearTheLimit()) {
				var parentA = new TypeSpecUser(Wrap(a, depth));
				var parentB = new TypeSpecUser(Wrap(b, depth));
				var methodA = new MemberRefUser(module, "M", MethodSig.CreateStatic(Wrap(a, depth)), parentA);
				var methodB = new MemberRefUser(module, "M", MethodSig.CreateStatic(Wrap(b, depth)), parentB);
				var fieldA = new MemberRefUser(module, "F", new FieldSig(Wrap(a, depth)), parentA);
				var fieldB = new MemberRefUser(module, "F", new FieldSig(Wrap(b, depth)), parentB);
				comparer.Equals((IMethod)methodA, methodB);
				comparer.GetHashCode((IMethod)methodA);
				comparer.Equals((IField)fieldA, fieldB);
				comparer.GetHashCode((IField)fieldA);
				comparer.Equals((IMemberRef)methodA, methodB);
				comparer.GetHashCode((IMemberRef)fieldA);
				var specA = new MethodSpecUser(methodA, new GenericInstMethodSig(Wrap(a, depth)));
				var specB = new MethodSpecUser(methodB, new GenericInstMethodSig(Wrap(b, depth)));
				comparer.Equals(specA, specB);
				comparer.GetHashCode(specA);
			}
		}

		// A deep part of a signature is left out (null) when it's imported
		[Theory, MemberData(nameof(Leaves))]
		public void TypesAreImportedUpToTheLimit(string leaf) {
			var (a, _) = CreateLeaves(leaf);
			var importer = new Importer(CreateModule("Target"));
			Assert.True(new SigComparer().Equals(Wrap(a, 3), importer.Import(Wrap(a, 3))));

			foreach (int depth in DepthsNearTheLimit()) {
				var deep = Wrap(a, depth);
				importer.Import(deep);
				importer.Import(new TypeSpecUser(deep));
				importer.Import(new FieldSig(deep));
				importer.Import(MethodSig.CreateStatic(deep, deep));
				importer.Import((CallingConventionSig)PropertySig.CreateStatic(deep));
				importer.Import((CallingConventionSig)new LocalSig(deep));
				importer.Import((CallingConventionSig)new GenericInstMethodSig(deep));
				importer.Import(new MemberRefUser(module, "F", new FieldSig(deep), new TypeSpecUser(deep)));
				importer.Import(new MemberRefUser(module, "M", MethodSig.CreateStatic(deep), new TypeSpecUser(deep)));
			}

			var tooDeep = importer.Import(Wrap(a, Limit + 10));
			Assert.NotNull(tooDeep);
			Assert.False(new SigComparer().Equals(Wrap(a, Limit + 10), tooDeep));
		}

		// A chain of nested types: each type is nested in the next one. An invalid file can have a longer chain
		// than the limit (or a loop).
		static (TypeDef Def, TypeRef Ref, ExportedType Exported) CreateNestedChain(ModuleDefUser defModule, int depth) {
			var def = new TypeDefUser("Ns", "Type0", defModule.CorLibTypes.Object.TypeDefOrRef);
			defModule.Types.Add(def);
			var asmRef = new AssemblyRefUser(defModule.Assembly!);
			TypeRef typeRef = new TypeRefUser(module, "Ns", "Type0", asmRef);
			ExportedType exported = new ExportedTypeUser(module, 0, "Ns", "Type0", TypeAttributes.Public, asmRef);
			for (int i = 1; i < depth; i++) {
				var nestedDef = new TypeDefUser("", "Type" + i.ToString(CultureInfo.InvariantCulture), defModule.CorLibTypes.Object.TypeDefOrRef);
				def.NestedTypes.Add(nestedDef);
				def = nestedDef;
				typeRef = new TypeRefUser(module, "", "Type" + i.ToString(CultureInfo.InvariantCulture), typeRef);
				exported = new ExportedTypeUser(module, 0, "", "Type" + i.ToString(CultureInfo.InvariantCulture), TypeAttributes.NestedPublic, exported);
			}
			return (def, typeRef, exported);
		}

		// Nested types are compared up to the limit: the most nested types of two chains that are too long are
		// not equal, and hashing them and getting their names doesn't throw
		[Fact]
		public void NestedTypesAreComparedUpToTheLimit() {
			var comparer = new SigComparer();
			var (shallowDef, shallowRef, shallowExported) = CreateNestedChain(CreateModule("Shallow"), 3);
			var (shallowDef2, _, _) = CreateNestedChain(CreateModule("Shallow"), 3);
			Assert.True(comparer.Equals(shallowDef, shallowDef2));
			Assert.True(comparer.Equals(shallowDef, shallowRef));
			Assert.True(comparer.Equals(shallowDef, shallowExported));
			Assert.True(comparer.Equals(shallowRef, shallowExported));
			Assert.Equal(comparer.GetHashCode(shallowDef), comparer.GetHashCode(shallowExported));

			foreach (int depth in DepthsNearTheLimit()) {
				var (def, typeRef, exported) = CreateNestedChain(CreateModule("Deep"), depth);
				var (def2, typeRef2, exported2) = CreateNestedChain(CreateModule("Deep"), depth);
				comparer.Equals(def, def2);
				comparer.Equals(def, typeRef2);
				comparer.Equals(def, exported2);
				comparer.Equals(typeRef, typeRef2);
				comparer.Equals(typeRef, exported2);
				comparer.Equals(exported, exported2);
				comparer.GetHashCode(def);
				comparer.GetHashCode(typeRef);
				comparer.GetHashCode(exported);
				Assert.NotNull(def.FullName);
				Assert.NotNull(def.AssemblyQualifiedName);
				Assert.NotNull(typeRef.AssemblyQualifiedName);
				Assert.NotNull(exported.FullName);
				Assert.NotNull(new ClassSig(typeRef).AssemblyQualifiedName);
			}

			var (tooDeepDef, tooDeepRef, tooDeepExported) = CreateNestedChain(CreateModule("Deep"), Limit + 10);
			var (tooDeepDef2, tooDeepRef2, tooDeepExported2) = CreateNestedChain(CreateModule("Deep"), Limit + 10);
			Assert.False(comparer.Equals(tooDeepDef, tooDeepDef2));
			Assert.False(comparer.Equals(tooDeepDef, tooDeepRef2));
			Assert.False(comparer.Equals(tooDeepDef, tooDeepExported2));
			Assert.False(comparer.Equals(tooDeepRef, tooDeepRef2));
			Assert.False(comparer.Equals(tooDeepRef, tooDeepExported2));
			Assert.False(comparer.Equals(tooDeepExported, tooDeepExported2));
			Assert.Contains("<<<INFRECURSION>>>", tooDeepDef.FullName, StringComparison.Ordinal);
			Assert.Contains("<<<INFRECURSION>>>", tooDeepExported.FullName, StringComparison.Ordinal);
		}

		static readonly Lazy<ModuleDefMD> testModule = new Lazy<ModuleDefMD>(() => ModuleDefMD.Load(typeof(SigComparerDepthTests).Module.FullyQualifiedName));

		// The kinds of types at the bottom of the nested signatures and the reflection types that they are
		public static TheoryData<string> ReflectionLeaves => new TheoryData<string> {
			"TypeDef", "TypeRef", "TypeSpec", "generic instance", "corlib type",
		};


		static (TypeSig, Type) CreateReflectionLeaves(string leaf) {
			var types = module.CorLibTypes;
			var uriRef = new TypeRefUser(module, "System", "Uri", new AssemblyRefUser(typeof(Uri).Assembly.GetName()));
			switch (leaf) {
			case "TypeDef": return (new ClassSig(testModule.Value.Find(typeof(SigComparerDepthTests).FullName!, isReflectionName: true)!), typeof(SigComparerDepthTests));
			case "TypeRef": return (new ClassSig(uriRef), typeof(Uri));
			case "TypeSpec": return (new ClassSig(new TypeSpecUser(new SZArraySig(new ClassSig(uriRef)))), typeof(Uri[]));
			case "generic instance":
				var listRef = new TypeRefUser(module, "System.Collections.Generic", "List`1", new AssemblyRefUser(typeof(List<>).Assembly.GetName()));
				return (new GenericInstSig(new ClassSig(listRef), types.Int32), typeof(List<int>));
			case "corlib type": return (types.Int32, typeof(int));
			default:
				throw new ArgumentException(leaf);
			}
		}

		// The reflection type with 'depth' levels of arrays around it, like Wrap()
		static Type WrapReflection(Type type, int depth) {
			for (int i = 0; i < depth; i++)
				type = i % 2 == 0 ? type.MakeArrayType() : type.MakePointerType();
			return type;
		}

		// Types are compared with reflection types and hashed like them up to the limit
		[Theory, MemberData(nameof(ReflectionLeaves))]
		public void TypesAreComparedWithReflectionTypesUpToTheLimit(string leaf) {
			var comparer = new SigComparer();
			var (sig, type) = CreateReflectionLeaves(leaf);
			Assert.True(comparer.Equals(Wrap(sig, 3), WrapReflection(type, 3)), leaf);
			Assert.Equal(comparer.GetHashCode(Wrap(sig, 3)), comparer.GetHashCode(WrapReflection(type, 3)));

			foreach (int depth in DepthsNearTheLimit()) {
				comparer.Equals(Wrap(sig, depth), WrapReflection(type, depth));
				comparer.Equals(new TypeSpecUser(Wrap(sig, depth)), WrapReflection(type, depth));
				comparer.GetHashCode(WrapReflection(type, depth));
			}

			Assert.False(comparer.Equals(Wrap(sig, Limit + 10), WrapReflection(type, Limit + 10)));
		}
	}
}
