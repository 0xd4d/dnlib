// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Linq;
using dnlib.DotNet;
using dnlib.Utils;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// Chains of enclosing TypeDefs and exported types can be any length, but a corrupt file can make them a cycle. They
	/// used to stop after 50 or 1000 steps and return a wrong result for a longer valid chain. Enclosing TypeRefs stop
	/// after 1000 TypeRefs like the CLR, and the generic type of a TypeSpec can't be a TypeSpec.
	/// </summary>
	public class ChainCycleTests {
		readonly ModuleDefUser module = new("Test.dll");

		public ChainCycleTests() => new AssemblyDefUser("Test").Modules.Add(module);

		// No array[^1]: .NET Framework doesn't have System.Index
		static T Last<T>(T[] array) => array[array.Length - 1];

		// Each chain of 'tail' objects followed by a cycle of 'cycle' objects is found to be a cycle, within 3 times
		// the number of objects. A chain without a cycle is never one.
		[Fact]
		public void CycleDetectorFindsEachCycleAndNothingElse() {
			for (int tail = 0; tail <= 40; tail++) {
				for (int cycle = 1; cycle <= 40; cycle++) {
					var objects = Enumerable.Range(0, tail + cycle).Select(a => new object()).ToArray();
					int index = 0;
					var detector = new CycleDetector<object>(objects[index]);
					int steps = 0;
					while (true) {
						index = index + 1 < objects.Length ? index + 1 : tail;
						steps++;
						if (detector.IsCycle(objects[index]))
							break;
						Assert.True(steps <= 3 * (tail + cycle), $"tail {tail}, cycle {cycle}");
					}
				}
			}

			var noCycle = new CycleDetector<object>(new object());
			for (int i = 0; i < 100_000; i++)
				Assert.False(noCycle.IsCycle(new object()));
		}

		TypeRef[] NestedTypeRefs(int count) {
			var typeRefs = new TypeRef[count];
			typeRefs[0] = new TypeRefUser(module, "Ns", "T0", module.CorLibTypes.AssemblyRef);
			for (int i = 1; i < count; i++)
				typeRefs[i] = new TypeRefUser(module, "", "T" + i.ToString(CultureInfo.InvariantCulture), typeRefs[i - 1]);
			return typeRefs;
		}

		// GetNonNestedTypeRefScope() used to stop after 100 enclosing TypeRefs and return a nested TypeRef
		[Theory]
		[InlineData(150)]
		[InlineData(1000)]
		public void NonNestedTypeRefOfDeeplyNestedTypeRef(int count) {
			var typeRefs = NestedTypeRefs(count);

			Assert.Same(typeRefs[0], TypeRef.GetNonNestedTypeRef(Last(typeRefs)));
			Assert.Same(typeRefs[0], Last(typeRefs).GetNonNestedTypeRefScope());
			Assert.Same(typeRefs[0], new ClassSig(Last(typeRefs)).GetNonNestedTypeRefScope());
		}

		// Like the CLR (FindModuleByTypeRef()), a TypeRef with its enclosing TypeRefs can be 1000 TypeRefs, the CLR
		// fails to load a longer one
		[Theory]
		[InlineData(1001)]
		[InlineData(2000)]
		public void TooDeeplyNestedTypeRefHasNoNonNestedTypeRef(int count) {
			var typeRefs = NestedTypeRefs(count);

			Assert.Null(TypeRef.GetNonNestedTypeRef(Last(typeRefs)));
			Assert.Null(Last(typeRefs).GetNonNestedTypeRefScope());
		}

		// The type name parser finds the non-nested TypeRef itself. It used to get it with GetNonNestedTypeRef(),
		// which returns null after 1000 TypeRefs, and then it threw a NullReferenceException.
		[Fact]
		public void TypeNameWithMoreThan1000NestedTypes() {
			var name = "Ns.T0" + string.Concat(Enumerable.Range(1, 1500).Select(a => "+T" + a.ToString(CultureInfo.InvariantCulture))) + ", Lib";

			var typeRef = Assert.IsType<TypeRef>(TypeNameParser.ParseReflectionOrThrow(module, name, null), exactMatch: false);

			Assert.Equal("T1500", typeRef.Name);
			var nonNested = typeRef;
			for (int i = 0; i < 1500; i++)
				nonNested = Assert.IsType<TypeRef>(nonNested.ResolutionScope, exactMatch: false);
			Assert.Equal("T0", nonNested.Name);
			Assert.Equal("Lib", Assert.IsType<AssemblyRef>(nonNested.ResolutionScope, exactMatch: false).Name);
		}

		[Theory]
		[InlineData(1)]
		[InlineData(3)]
		[InlineData(50)]
		public void EnclosingTypeRefsThatFormACycleHaveNoNonNestedTypeRef(int cycleLength) {
			var typeRefs = NestedTypeRefs(cycleLength + 5);
			// T5 is nested in the last one
			typeRefs[5].ResolutionScope = Last(typeRefs);

			Assert.Null(TypeRef.GetNonNestedTypeRef(Last(typeRefs)));
			Assert.Null(Last(typeRefs).GetNonNestedTypeRefScope());
			// A TypeRef nested in the cycle leads to it, the ones that T5 used to be nested in don't
			Assert.Null(TypeRef.GetNonNestedTypeRef(new TypeRefUser(module, "", "InCycle", Last(typeRefs))));
			Assert.Same(typeRefs[0], TypeRef.GetNonNestedTypeRef(typeRefs[4]));
		}

		static CustomAttribute Attribute(ModuleDef module, string ns, string name, params string[] args) {
			var type = new TypeRefUser(module, ns, name, module.CorLibTypes.AssemblyRef);
			var ctor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, args.Select(a => (TypeSig)module.CorLibTypes.String).ToArray()), type);
			return new CustomAttribute(ctor, args.Select(a => new CAArgument(module.CorLibTypes.String, a)).ToArray());
		}

		// A COM interface of a type library assembly is equivalent if its enclosing types are too. It used to stop
		// after 1000 enclosing types and say it's not equivalent.
		[Fact]
		public void DeeplyNestedComInterfaceIsEquivalent() {
			module.Assembly!.CustomAttributes.Add(Attribute(module, "System.Runtime.InteropServices", "ImportedFromTypeLibAttribute", "Lib"));
			TypeDef type = new TypeDefUser("Ns", "I0") { Attributes = TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract | TypeAttributes.Import };
			module.Types.Add(type);
			for (int i = 1; i < 1500; i++) {
				var nested = new TypeDefUser("", "I" + i.ToString(CultureInfo.InvariantCulture)) { Attributes = TypeAttributes.NestedPublic | TypeAttributes.Interface | TypeAttributes.Abstract | TypeAttributes.Import };
				nested.CustomAttributes.Add(Attribute(module, "System.Runtime.InteropServices", "GuidAttribute", Guid.NewGuid().ToString()));
				type.NestedTypes.Add(nested);
				type = nested;
			}

			Assert.True(TIAHelper.IsTypeDefEquivalent(type));
		}

		ExportedType[] NestedExportedTypes(int count) {
			var exportedTypes = new ExportedType[count];
			exportedTypes[0] = new ExportedTypeUser(module, 0, "Ns", "T0", TypeAttributes.Public | TypeAttributes.Forwarder, module.CorLibTypes.AssemblyRef);
			for (int i = 1; i < count; i++)
				exportedTypes[i] = new ExportedTypeUser(module, 0, "", "T" + i.ToString(CultureInfo.InvariantCulture), TypeAttributes.NestedPublic, exportedTypes[i - 1]);
			return exportedTypes;
		}

		// They used to stop after 50 enclosing exported types: MovedToAnotherAssembly was false, and the outermost
		// TypeRef that ToTypeRef() created was the 50th one, without a scope
		[Fact]
		public void DeeplyNestedExportedTypeOfAForwarderIsMoved() {
			var exportedTypes = NestedExportedTypes(100);

			Assert.True(Last(exportedTypes).MovedToAnotherAssembly);
			var typeRef = Last(exportedTypes).ToTypeRef();
			Assert.Equal("T99", typeRef.Name);
			var nonNested = typeRef;
			for (int i = 0; i < 99; i++)
				nonNested = Assert.IsType<TypeRef>(nonNested.ResolutionScope, exactMatch: false);
			Assert.Equal("T0", nonNested.Name);
			Assert.Same(module.CorLibTypes.AssemblyRef, nonNested.ResolutionScope);
		}

		// The outermost TypeRef that ToTypeRef() creates has no scope
		[Fact]
		public void EnclosingExportedTypesThatFormACycleAreNotMoved() {
			var exportedTypes = NestedExportedTypes(10);
			exportedTypes[3].Implementation = Last(exportedTypes);

			Assert.False(Last(exportedTypes).MovedToAnotherAssembly);
			Assert.True(exportedTypes[2].MovedToAnotherAssembly);
			var nonNested = Last(exportedTypes).ToTypeRef();
			for (int i = 0; i < 100 && nonNested.ResolutionScope is TypeRef next; i++)
				nonNested = next;
			Assert.Null(nonNested.ResolutionScope);
		}

		sealed class TypeWithMethodImpls : TypeDefUser {
			public TypeWithMethodImpls() : base("Ns", "Type") { }
			public MethodDef? Find(IMethodDefOrRef method) => FindMethodImplMethod(method);
		}

		// The class of a method impl's MemberRef can be a TypeSpec of a generic instance. Its generic type can't be
		// another TypeSpec: the CLR rejects it and the signature reader doesn't read it.
		[Theory]
		[InlineData(1, true)]
		[InlineData(2, false)]
		public void MethodImplMethodThroughTypeSpecs(int count, bool found) {
			var type = new TypeWithMethodImpls();
			module.Types.Add(type);
			var sig = MethodSig.CreateInstance(module.CorLibTypes.Void);
			var method = new MethodDefUser("M", sig, MethodAttributes.Public);
			type.Methods.Add(method);
			ITypeDefOrRef parent = type;
			for (int i = 0; i < count; i++)
				parent = new TypeSpecUser(new GenericInstSig(new ClassSig(parent), module.CorLibTypes.Int32));

			Assert.Same(found ? method : null, type.Find(new MemberRefUser(module, "M", sig, parent)));
		}

		[Fact]
		public void MethodImplMethodThroughTypeSpecsThatFormACycle() {
			var type = new TypeWithMethodImpls();
			module.Types.Add(type);
			var sig = MethodSig.CreateInstance(module.CorLibTypes.Void);
			type.Methods.Add(new MethodDefUser("M", sig, MethodAttributes.Public));
			var first = new TypeSpecUser();
			var last = new TypeSpecUser(new GenericInstSig(new ClassSig(first), module.CorLibTypes.Int32));
			first.TypeSig = new GenericInstSig(new ClassSig(last), module.CorLibTypes.Int32);

			Assert.Null(type.Find(new MemberRefUser(module, "M", sig, last)));
		}
	}
}
