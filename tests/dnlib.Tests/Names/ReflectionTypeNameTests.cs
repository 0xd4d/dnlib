// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Names {
	/// <summary>
	/// dnlib creates the same type names as System.Reflection (<c>ReflectionFullName</c>,
	/// <c>AssemblyQualifiedName</c>, ...) and can parse them (<see cref="TypeNameParser"/>). These names are
	/// stored in metadata, eg. a <c>typeof()</c> argument of a custom attribute, so they must be exact.
	/// The expected names come from <see cref="Type"/>.
	/// </summary>
	public unsafe class ReflectionTypeNameTests {
		public static TheoryData<Type> Types => [
			typeof(int),
			typeof(string),
			typeof(object),
			typeof(void),
			typeof(IntPtr),
			typeof(TypedReference),
			// Arrays, pointers and references
			typeof(int[]),
			typeof(int[,]),
			typeof(int[,,][]),
			typeof(string[][]),
			typeof(int*),
			typeof(void**),
			typeof(int*[]),
			typeof(int).MakeByRefType(),
			typeof(string[]).MakeByRefType(),
			// An array with one dimension that isn't a vector (it can have a lower bound)
			typeof(int).MakeArrayType(1),
			// Nested types
			typeof(Environment.SpecialFolder),
			typeof(Environment.SpecialFolder[]),
			// Generic types
			typeof(List<int>),
			typeof(List<string>[]),
			typeof(Dictionary<string, int>),
			typeof(Dictionary<string, List<int[]>>),
			typeof(KeyValuePair<int, string>[,]),
			typeof(int?),
			typeof(Action<int>),
			typeof(Func<int[], Dictionary<string, object>, string>),
			typeof(IEnumerable<IEnumerable<int>>),
			// Generic type definitions
			typeof(List<>),
			typeof(Dictionary<,>),
			// Types nested in generic types have the generic arguments of their declaring types
			typeof(List<int>.Enumerator),
			typeof(Dictionary<int, string>.KeyCollection),
			typeof(Dictionary<int, string>.KeyCollection.Enumerator),
			typeof(Dictionary<,>.KeyCollection),
			typeof(Dictionary<List<int>, string[]>.ValueCollection[]),
			// Types of this assembly
			typeof(ReflectionTypeNameTests),
			typeof(Outer<int>.Inner<string>),
			typeof(Outer<>.Inner<>),
			typeof(Outer<int[]>.Inner<List<string>>.Innermost),
			typeof(Outer<int>.NotGeneric),
		];

		// System.Type.Assembly of a type made of a function pointer is the core library. The name had <<<NULL>>> instead
		// of the assembly.
		[Fact]
		public void AssemblyOfAFunctionPointerIsTheCoreLibrary() {
			var module = new ModuleDefUser("Test.dll");
			var types = module.CorLibTypes;
			string coreLibrary = types.AssemblyRef.FullName;
			var owner = new TypeDefUser("Ns", "Generic`1");
			module.Types.Add(owner);
			var signatures = new[] {
				MethodSig.CreateStatic(types.Int32, types.String),
				MethodSig.CreateStatic(new FnPtrSig(MethodSig.CreateStatic(new PtrSig(types.Void)))),
				// Only the last type has a module
				MethodSig.CreateStatic(new GenericVar(0), new GenericMVar(0), new SZArraySig(types.Int32)),
				MethodSig.CreateStatic(new GenericVar(0, owner)),
			};
			var list = new TypeRefUser(module, "System.Collections.Generic", "List`1", types.AssemblyRef);

			foreach (var signature in signatures) {
				var functionPointer = new FnPtrSig(signature);
				Assert.Equal(coreLibrary, functionPointer.DefinitionAssembly?.FullName);
				Assert.Equal("(fnptr), " + coreLibrary, functionPointer.AssemblyQualifiedName);
				Assert.Equal("(fnptr)[], " + coreLibrary, new SZArraySig(functionPointer).AssemblyQualifiedName);
				Assert.Equal("(fnptr)*, " + coreLibrary, new TypeSpecUser(new PtrSig(functionPointer)).AssemblyQualifiedName);
				Assert.Equal($"System.Collections.Generic.List`1[[(fnptr)[], {coreLibrary}]], {coreLibrary}",
					new GenericInstSig(new ClassSig(list), new SZArraySig(functionPointer)).AssemblyQualifiedName);
			}
		}

		public class Outer<T> {
			public class Inner<U> {
				public class Innermost { }
			}
			public class NotGeneric { }
		}

		// A module whose core library is the core library of the runtime that runs the tests, so the assembly
		// names of types like System.Int32 are the ones reflection returns
		static ModuleDefUser CreateModule() {
			var coreLibrary = new AssemblyRefUser(typeof(object).Assembly.GetName());
			var module = new ModuleDefUser("Test.dll", null, coreLibrary);
			new AssemblyDefUser("Test").Modules.Add(module);
			return module;
		}

		static TypeSig Import(Type type) {
			var imported = new Importer(CreateModule()).ImportAsTypeSigOrNull(type);
			Assert.NotNull(imported);
			return imported;
		}

		[Theory, MemberData(nameof(Types))]
		public void ReflectionFullNameIsTypeFullName(Type type) =>
			Assert.Equal(type.FullName, Import(type).ReflectionFullName);

		[Theory, MemberData(nameof(Types))]
		public void ReflectionNameIsTypeName(Type type) =>
			Assert.Equal(type.Name, Import(type).ReflectionName);

		// Type.Namespace of a nested type is the namespace of its outermost declaring type, and null if there's
		// no namespace. dnlib returns an empty string then.
		[Theory, MemberData(nameof(Types))]
		public void ReflectionNamespaceIsTypeNamespace(Type type) {
			// The namespace of an array, pointer or reference type is the namespace of the type it's made of.
			// Mono returns null for an array of a nested type, so ask that type.
			var elementType = type;
			while (elementType.HasElementType)
				elementType = elementType.GetElementType()!;
			Assert.Equal(elementType.Namespace ?? string.Empty, Import(type).ReflectionNamespace);
		}

		static void GenericMethod<U>() { }

		// Types made of a generic parameter (a method's, so that List<U> isn't a generic type definition)
		public static TheoryData<Type> TypesWithAGenericParameter {
			get {
				var u = typeof(ReflectionTypeNameTests).GetMethod(nameof(GenericMethod), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetGenericArguments()[0];
				return [
					u,
					u.MakeArrayType(),
					u.MakePointerType().MakeByRefType(),
					typeof(List<>).MakeGenericType(u),
					typeof(List<>).MakeGenericType(u.MakeArrayType()),
					typeof(Dictionary<,>).MakeGenericType(typeof(int), typeof(List<>).MakeGenericType(u)),
					typeof(List<>).MakeGenericType(u).MakeArrayType(),
					typeof(Outer<>.Inner<>).MakeGenericType(typeof(int), u),
				];
			}
		}

		// Fixed in this commit: Type.FullName and Type.AssemblyQualifiedName are null for a type with a generic
		// parameter, also in a generic argument (eg. List<U>), and dnlib's names are empty strings. dnlib only checked
		// arrays, pointers and by-refs of a generic parameter, and AssemblyQualifiedName was eg. "U, <<<NULL>>>".
		[Theory, MemberData(nameof(TypesWithAGenericParameter))]
		public void NamesOfATypeWithAGenericParameterAreEmpty(Type type) {
			Assert.Null(type.FullName);
			// Mono's AssemblyQualifiedName isn't null (eg. "U[], <assembly>"): dnlib follows .NET
			if (!Reading.ClrReaderComparison.IsMono)
				Assert.Null(type.AssemblyQualifiedName);
			var imported = Import(type);
			Assert.Equal(string.Empty, imported.ReflectionFullName);
			Assert.Equal(string.Empty, imported.AssemblyQualifiedName);
			Assert.Equal(string.Empty, new TypeSpecUser(imported).ReflectionFullName);
			Assert.Equal(string.Empty, new TypeSpecUser(imported).AssemblyQualifiedName);
			// A type that's a TypeSpec has the TypeSpec's name
			Assert.Equal(string.Empty, new ClassSig(new TypeSpecUser(imported)).ReflectionFullName);
			Assert.Equal(string.Empty, new SZArraySig(new ClassSig(new TypeSpecUser(imported))).AssemblyQualifiedName);
			// Its own name (FullName) isn't empty
			Assert.NotEqual(string.Empty, imported.FullName);
		}

		const string GenericTypesSource = @"
using System.Collections.Generic;
namespace Ns {
	public class G<T> {
		public static G<T> Self;
		public static G<T>[] Array;
		public static List<G<T>> InList;
		public static G<int> Closed;
		public static T Param;
		public static G<G<T>> Nested;
		public class Inner<U> {
			public static Inner<U> Self;
			public static G<T>.Inner<int> Partial;
			public static G<U>.Inner<T> Swapped;
			public static G<T> Outer;
		}
	}
	public class H<T> {
		public static G<T> OtherOwner;
	}
	public class Two<A, B> {
		public static Two<A, B> Self;
		public static Two<B, A> Swapped;
		public static Two<A, A> Same;
	}
}
";

		// Inside G<T>, the signature G<!0> is G<T> itself: reflection's type is the generic type definition, whose
		// FullName is "G`1". Fixed in this commit: dnlib's names were empty strings (and before that, names with the
		// generic parameters, eg. "G`1[[T, <<<NULL>>>]]").
		[Fact]
		public void GenericTypeWithItsOwnTypeParametersIsTheGenericTypeDefinition() {
			var image = CSharpCompiler.Compile(GenericTypesSource, new CSharpCompilerOptions { AssemblyName = "GenericTypes" + Guid.NewGuid().ToString("N") }).Image;
			var assembly = System.Reflection.Assembly.Load(image);
			using var module = ModuleDefMD.Load(image);
			int checkedFields = 0;
			// Not the attributes that the compiler adds if the core library doesn't have them (eg. Mono's)
			foreach (var type in module.GetTypes().Where(a => a.ReflectionFullName.StartsWith("Ns.", StringComparison.Ordinal))) {
				foreach (var field in type.Fields) {
					var reflectionType = assembly.GetType(type.ReflectionFullName, true)!.GetField(field.Name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!.FieldType;
					var sig = field.FieldSig!.Type;
					var where = type.ReflectionFullName + "." + field.Name;
					Assert.True((reflectionType.FullName ?? string.Empty) == sig.ReflectionFullName, where + ": " + reflectionType.FullName + " != " + sig.ReflectionFullName);
					Assert.Equal(sig.ReflectionFullName, new TypeSpecUser(sig).ReflectionFullName);
					// Mono's AssemblyQualifiedName isn't null if FullName is
					if (reflectionType.FullName is not null || !Reading.ClrReaderComparison.IsMono) {
						Assert.True((reflectionType.AssemblyQualifiedName ?? string.Empty) == sig.AssemblyQualifiedName, where + ": " + reflectionType.AssemblyQualifiedName + " != " + sig.AssemblyQualifiedName);
						Assert.Equal(sig.AssemblyQualifiedName, new TypeSpecUser(sig).AssemblyQualifiedName);
					}
					checkedFields++;
				}
			}
			Assert.Equal(14, checkedFields);
			var self = module.Find("Ns.G`1", isReflectionName: true)!.FindField("Self")!.FieldSig!.Type;
			Assert.Equal("Ns.G`1", self.ReflectionFullName);
			// Its own name (FullName) has the generic arguments
			Assert.Equal("Ns.G`1<T>", self.FullName);
		}

		// System.Type.Name of a generic parameter is its name, Type.Namespace is the namespace of the type that
		// declares it (or that declares its method) and Type.FullName is null. dnlib only knows the name and the
		// namespace if the signature has an owner. ReflectionFullName is never null, it's an empty string.
		[Fact]
		public void ReflectionNamesOfGenericParameters() {
			var module = CreateModule();
			var outer = new TypeDefUser("Ns", "Outer");
			var inner = new TypeDefUser("Inner`1");
			inner.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "TType"));
			var method = new MethodDefUser("Method", MethodSig.CreateStaticGeneric(1, module.CorLibTypes.Void));
			method.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "TMethod"));
			module.Types.Add(outer);
			outer.NestedTypes.Add(inner);
			inner.Methods.Add(method);

			var typeParameter = new GenericVar(0, inner);
			Assert.Equal("TType", typeParameter.ReflectionName);
			Assert.Equal("Ns", typeParameter.ReflectionNamespace);
			Assert.Equal(string.Empty, typeParameter.ReflectionFullName);
			Assert.Equal(string.Empty, new TypeSpecUser(typeParameter).ReflectionFullName);
			Assert.Equal(string.Empty, new SZArraySig(typeParameter).ReflectionFullName);
			Assert.Equal(string.Empty, new PtrSig(new ByRefSig(typeParameter)).ReflectionFullName);
			// FullName is dnlib's own name and has no such rule
			Assert.Equal("TType", typeParameter.FullName);
			Assert.Equal("Ns", new SZArraySig(typeParameter).ReflectionNamespace);

			var methodParameter = new GenericMVar(0, method);
			Assert.Equal("TMethod", methodParameter.ReflectionName);
			Assert.Equal("Ns", methodParameter.ReflectionNamespace);
			Assert.Equal(string.Empty, methodParameter.ReflectionFullName);

			var withoutOwner = new GenericVar(1);
			Assert.Equal("!1", withoutOwner.ReflectionName);
			Assert.Equal(string.Empty, withoutOwner.ReflectionNamespace);
			Assert.Equal(string.Empty, withoutOwner.ReflectionFullName);
			Assert.Equal("!!0", new GenericMVar(0).ReflectionName);
		}

		// The same as above, compared with reflection
		[Fact]
		public void ReflectionNamespaceOfAGenericParameterIsTypeNamespace() {
			Assert.SkipWhen(TestRuntime.IsMono, "Mono's Type.Namespace of a generic parameter is null");
			var typeParameter = typeof(Outer<>.Inner<>).GetGenericArguments()[1];
			Assert.Equal("U", typeParameter.Name);
			Assert.Equal(typeof(Outer<>).Namespace, typeParameter.Namespace);
			Assert.Null(typeParameter.FullName);
			Assert.Null(typeParameter.MakeArrayType().FullName);
			Assert.Null(typeParameter.MakePointerType().FullName);

			var methodParameter = typeof(Array).GetMethod(nameof(Array.Empty))!.GetGenericArguments()[0];
			Assert.Equal("System", methodParameter.Namespace);
		}

		// The namespace in the metadata row of a nested type is empty, and that's what Namespace returns
		[Fact]
		public void NamespaceOfANestedTypeIsEmpty() {
			var nested = Import(typeof(Outer<int>.Inner<string>.Innermost));

			Assert.Equal(string.Empty, nested.Namespace);
			Assert.Equal(typeof(Outer<>).Namespace, nested.ReflectionNamespace);
		}

		[Fact]
		public void ReflectionNamespaceOfANestedTypeDefTypeRefAndExportedType() {
			var module = CreateModule();
			var outerDef = new TypeDefUser("Ns", "Outer");
			var innerDef = new TypeDefUser("Inner");
			var innermostDef = new TypeDefUser("Innermost");
			module.Types.Add(outerDef);
			outerDef.NestedTypes.Add(innerDef);
			innerDef.NestedTypes.Add(innermostDef);
			Assert.Equal("Ns", innermostDef.ReflectionNamespace);
			Assert.Equal("Ns", outerDef.ReflectionNamespace);
			Assert.Equal(string.Empty, innermostDef.Namespace);

			var outerRef = new TypeRefUser(module, "Ns", "Outer", module.CorLibTypes.AssemblyRef);
			var innerRef = new TypeRefUser(module, string.Empty, "Inner", outerRef);
			var innermostRef = new TypeRefUser(module, string.Empty, "Innermost", innerRef);
			Assert.Equal("Ns", innermostRef.ReflectionNamespace);
			Assert.Equal("Ns", outerRef.ReflectionNamespace);
			Assert.Equal(string.Empty, innermostRef.Namespace);

			var outerExported = new ExportedTypeUser(module, 0, "Ns", "Outer", TypeAttributes.Public, module.CorLibTypes.AssemblyRef);
			var innerExported = new ExportedTypeUser(module, 0, string.Empty, "Inner", TypeAttributes.NestedPublic, outerExported);
			var innermostExported = new ExportedTypeUser(module, 0, string.Empty, "Innermost", TypeAttributes.NestedPublic, innerExported);
			Assert.Equal("Ns", innermostExported.ReflectionNamespace);
			Assert.Equal("Ns", outerExported.ReflectionNamespace);
			Assert.Equal(string.Empty, innermostExported.Namespace);
		}

		[Theory, MemberData(nameof(Types))]
		public void AssemblyQualifiedNameIsTypeAssemblyQualifiedName(Type type) =>
			Assert.Equal(type.AssemblyQualifiedName, Import(type).AssemblyQualifiedName);

		[Theory, MemberData(nameof(Types))]
		public void ParsedAssemblyQualifiedNameIsTheSameType(Type type) {
			var module = CreateModule();

			var parsed = TypeNameParser.ParseAsTypeSigReflection(module, type.AssemblyQualifiedName!, null);

			Assert.NotNull(parsed);
			Assert.Equal(type.AssemblyQualifiedName, parsed.AssemblyQualifiedName);
			Assert.True(new SigComparer().Equals(parsed, type), $"The parsed type {parsed.FullName} doesn't equal the Type");
		}

		[Theory, MemberData(nameof(Types))]
		public void FullNameWithoutAssemblyCanBeParsed(Type type) {
			// The name without the assembly can be parsed too. Which assembly the type is then in isn't checked.
			if (type.Assembly != typeof(object).Assembly)
				return;
			var module = CreateModule();

			var parsed = TypeNameParser.ParseAsTypeSigReflection(module, type.FullName!, null);

			Assert.NotNull(parsed);
			Assert.Equal(type.FullName, parsed.ReflectionFullName);
		}
	}
}
