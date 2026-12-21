// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Comparing {
	/// <summary>
	/// <see cref="SigComparer"/> compares dnlib's types and members with the ones of System.Reflection. These
	/// tests compare references (<see cref="TypeRef"/>, <see cref="ExportedType"/>, <see cref="MemberRef"/>):
	/// <c>Reflection/ReflectionComparisonTests</c> compares the definitions of whole assemblies.
	/// </summary>
	public class ReflectionFormComparisonTests {
		// A module whose core library is the core library of the runtime that runs the tests
		static ModuleDefUser CreateModule() {
			var coreLibrary = new AssemblyRefUser(typeof(object).Assembly.GetName());
			var module = new ModuleDefUser("Test.dll", null, coreLibrary);
			new AssemblyDefUser("Test").Modules.Add(module);
			return module;
		}

		static readonly ModuleDefUser module = CreateModule();

		static AssemblyRefUser AssemblyOf(Type type) => new AssemblyRefUser(type.Assembly.GetName());

		// References to a type that isn't nested and isn't generic
		static TypeRef CreateTypeRef(Type type) => new TypeRefUser(module, type.Namespace, type.Name, AssemblyOf(type));
		static ExportedType CreateExportedType(Type type) => new ExportedTypeUser(module, 0, type.Namespace, type.Name, TypeAttributes.Public, AssemblyOf(type));

		public static TheoryData<Type> SimpleTypes => new TheoryData<Type> { typeof(Uri), typeof(Version), typeof(List<>), typeof(IDisposable), typeof(DayOfWeek) };

		[Theory, MemberData(nameof(SimpleTypes))]
		public void ReferencesEqualTheReflectionType(Type type) {
			var comparer = new SigComparer();
			var typeRef = CreateTypeRef(type);
			var exported = CreateExportedType(type);
			TypeSig typeSig = type.IsValueType ? new ValueTypeSig(typeRef) : new ClassSig(typeRef);
			var typeSpec = new TypeSpecUser(typeSig);

			Assert.True(comparer.Equals(typeRef, type));
			Assert.True(comparer.Equals(type, typeRef));
			Assert.True(comparer.Equals(exported, type));
			Assert.True(comparer.Equals(type, exported));
			Assert.True(comparer.Equals(typeSig, type));
			Assert.True(comparer.Equals(type, typeSig));
			Assert.True(comparer.Equals(typeSpec, type));
			Assert.True(comparer.Equals(type, typeSpec));
			Assert.True(comparer.Equals((IType)typeRef, type));
			Assert.True(comparer.Equals(type, (ITypeDefOrRef)typeRef));

			int hash = comparer.GetHashCode(type);
			Assert.Equal(hash, comparer.GetHashCode(typeRef));
			Assert.Equal(hash, comparer.GetHashCode(exported));
			Assert.Equal(hash, comparer.GetHashCode(typeSig));
			Assert.Equal(hash, comparer.GetHashCode(typeSpec));
		}

		[Theory, MemberData(nameof(SimpleTypes))]
		public void ReferencesDoNotEqualAnotherReflectionType(Type type) {
			var comparer = new SigComparer();
			var other = typeof(Random);

			Assert.False(comparer.Equals(CreateTypeRef(type), other));
			Assert.False(comparer.Equals(other, CreateExportedType(type)));
			Assert.False(comparer.Equals(new TypeSpecUser(new ClassSig(CreateTypeRef(type))), other));
			// The same name in another namespace or assembly
			Assert.False(comparer.Equals(new TypeRefUser(module, "Other", type.Name, AssemblyOf(type)), type));
			Assert.False(comparer.Equals(new TypeRefUser(module, type.Namespace, type.Name, new AssemblyRefUser("AnotherAssembly")), type));
			Assert.True(new SigComparer(SigComparerOptions.DontCompareTypeScope).Equals(new TypeRefUser(module, type.Namespace, type.Name, new AssemblyRefUser("AnotherAssembly")), type));
		}

		[Fact]
		public void NestedTypeReferenceEqualsTheNestedReflectionType() {
			var comparer = new SigComparer();
			var nested = typeof(Environment.SpecialFolder);
			var outerRef = CreateTypeRef(typeof(Environment));
			var nestedRef = new TypeRefUser(module, string.Empty, "SpecialFolder", outerRef);
			var outerExported = CreateExportedType(typeof(Environment));
			var nestedExported = new ExportedTypeUser(module, 0, string.Empty, "SpecialFolder", TypeAttributes.NestedPublic, outerExported);

			Assert.True(comparer.Equals(nestedRef, nested));
			Assert.True(comparer.Equals(nested, nestedExported));
			Assert.Equal(comparer.GetHashCode(nested), comparer.GetHashCode(nestedRef));
			Assert.Equal(comparer.GetHashCode(nested), comparer.GetHashCode(nestedExported));
			Assert.False(comparer.Equals(nestedRef, typeof(Environment)));
			Assert.False(comparer.Equals(outerRef, nested));
			// Nested in another type
			Assert.False(comparer.Equals(new TypeRefUser(module, string.Empty, "SpecialFolder", CreateTypeRef(typeof(Uri))), nested));
			// Not nested: a reference to an assembly, or without a scope
			Assert.False(comparer.Equals(new TypeRefUser(module, "System", "SpecialFolder", AssemblyOf(nested)), nested));
			Assert.False(comparer.Equals(new TypeRefUser(module, "System", "Environment", null), typeof(Environment)));
		}

		[Fact]
		public void SignaturesEqualConstructedReflectionTypes() {
			var comparer = new SigComparer();
			var int32 = module.CorLibTypes.Int32;
			var listRef = CreateTypeRef(typeof(List<>));

			Assert.True(comparer.Equals(new SZArraySig(int32), typeof(int[])));
			Assert.True(comparer.Equals(new ArraySig(int32, 2), typeof(int[,])));
			Assert.True(comparer.Equals(new PtrSig(int32), typeof(int*)));
			Assert.True(comparer.Equals(new ByRefSig(int32), typeof(int).MakeByRefType()));
			Assert.True(comparer.Equals(new GenericInstSig(new ClassSig(listRef), module.CorLibTypes.String), typeof(List<string>)));
			Assert.True(comparer.Equals(typeof(List<int[]>), new GenericInstSig(new ClassSig(listRef), new SZArraySig(int32))));

			Assert.False(comparer.Equals(new SZArraySig(int32), typeof(long[])));
			Assert.False(comparer.Equals(new SZArraySig(int32), typeof(int[,])));
			Assert.False(comparer.Equals(new ArraySig(int32, 3), typeof(int[,])));
			Assert.False(comparer.Equals(new GenericInstSig(new ClassSig(listRef), int32), typeof(List<string>)));
			Assert.False(comparer.Equals(new GenericInstSig(new ClassSig(listRef), int32), typeof(List<>)));

			Assert.Equal(comparer.GetHashCode(typeof(int[])), comparer.GetHashCode(new SZArraySig(int32)));
			Assert.Equal(comparer.GetHashCode(typeof(List<string>)), comparer.GetHashCode(new GenericInstSig(new ClassSig(listRef), module.CorLibTypes.String)));
		}

		[Fact]
		public void MemberRefEqualsTheReflectionMember() {
			var comparer = new SigComparer();
			var uriRef = CreateTypeRef(typeof(Uri));
			var toString = new MemberRefUser(module, "ToString", MethodSig.CreateInstance(module.CorLibTypes.String), uriRef);
			var isFile = new MemberRefUser(module, "get_IsFile", MethodSig.CreateInstance(module.CorLibTypes.Boolean), uriRef);
			var schemeDelimiter = new MemberRefUser(module, "SchemeDelimiter", new FieldSig(module.CorLibTypes.String), uriRef);
			var constructor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String), uriRef);

			Assert.True(comparer.Equals(toString, typeof(Uri).GetMethod(nameof(Uri.ToString), Type.EmptyTypes)));
			Assert.True(comparer.Equals(typeof(Uri).GetMethod("get_IsFile"), isFile));
			Assert.True(comparer.Equals((IMethod)isFile, typeof(Uri).GetMethod("get_IsFile")));
			Assert.True(comparer.Equals(constructor, typeof(Uri).GetConstructor(new[] { typeof(string) })));
			Assert.True(comparer.Equals(schemeDelimiter, typeof(Uri).GetField(nameof(Uri.SchemeDelimiter))));
			Assert.True(comparer.Equals(typeof(Uri).GetField(nameof(Uri.SchemeDelimiter)), (IField)schemeDelimiter));
			Assert.Equal(comparer.GetHashCode(typeof(Uri).GetMethod("get_IsFile")), comparer.GetHashCode(isFile));
			Assert.Equal(comparer.GetHashCode(typeof(Uri).GetField(nameof(Uri.SchemeDelimiter))), comparer.GetHashCode(schemeDelimiter));

			// Another name, another signature
			Assert.False(comparer.Equals(isFile, typeof(Uri).GetMethod("get_IsUnc")));
			Assert.False(comparer.Equals(constructor, typeof(Uri).GetConstructor(new[] { typeof(string), typeof(UriKind) })));
			Assert.False(comparer.Equals(schemeDelimiter, typeof(Uri).GetField(nameof(Uri.UriSchemeFile))));
			// The declaring type is only compared with the option
			var inAnotherType = new MemberRefUser(module, "ToString", MethodSig.CreateInstance(module.CorLibTypes.String), CreateTypeRef(typeof(Version)));
			Assert.True(comparer.Equals(inAnotherType, typeof(Uri).GetMethod(nameof(Uri.ToString), Type.EmptyTypes)));
			Assert.False(new SigComparer(SigComparerOptions.CompareMethodFieldDeclaringType).Equals(inAnotherType, typeof(Uri).GetMethod(nameof(Uri.ToString), Type.EmptyTypes)));
			Assert.True(new SigComparer(SigComparerOptions.CompareMethodFieldDeclaringType).Equals(toString, typeof(Uri).GetMethod(nameof(Uri.ToString), Type.EmptyTypes)));
		}

		// A method can be a MethodDef, a MemberRef or a MethodSpec (a generic method with type arguments). The
		// methods that take any IMethod or IField find out what they got. The option also compares the types
		// that the members are in.
		[Fact]
		public void EveryFormOfAMemberEqualsTheReflectionMemberOfTheSameType() {
			var comparer = new SigComparer(SigComparerOptions.CompareMethodFieldDeclaringType);
			var isFile = typeof(Uri).GetMethod("get_IsFile");
			var schemeDelimiter = typeof(Uri).GetField(nameof(Uri.SchemeDelimiter));
			// T Interlocked.Exchange<T>(ref T, T), called with a string
			var exchange = typeof(System.Threading.Interlocked).GetMethods().Single(a => a.Name == nameof(System.Threading.Interlocked.Exchange) && a.IsGenericMethodDefinition).MakeGenericMethod(typeof(string));

			using (var uriModule = ModuleDefMD.Load(typeof(Uri).Module)) {
				var uriDef = uriModule.Find(typeof(Uri).FullName!, isReflectionName: true)!;
				IMethod isFileDef = uriDef.FindMethod("get_IsFile")!;
				IMethod isFileRef = new MemberRefUser(module, "get_IsFile", MethodSig.CreateInstance(module.CorLibTypes.Boolean), CreateTypeRef(typeof(Uri)));
				IMethod isFileRefInAnotherType = new MemberRefUser(module, "get_IsFile", MethodSig.CreateInstance(module.CorLibTypes.Boolean), CreateTypeRef(typeof(Version)));
				IField fieldDef = uriDef.FindField("SchemeDelimiter")!;
				IField fieldRefInAnotherType = new MemberRefUser(module, "SchemeDelimiter", new FieldSig(module.CorLibTypes.String), CreateTypeRef(typeof(Version)));
				var genericParameter = new GenericMVar(0);
				var exchangeRef = new MemberRefUser(module, "Exchange", MethodSig.CreateStaticGeneric(1, genericParameter, new ByRefSig(genericParameter), genericParameter), CreateTypeRef(typeof(System.Threading.Interlocked)));
				IMethod exchangeSpec = new MethodSpecUser(exchangeRef, new GenericInstMethodSig(module.CorLibTypes.String));
				IMethod exchangeSpecWithInt = new MethodSpecUser(exchangeRef, new GenericInstMethodSig(module.CorLibTypes.Int32));

				Assert.True(comparer.Equals(isFileDef, isFile));
				Assert.True(comparer.Equals(isFile, isFileDef));
				Assert.True(comparer.Equals(isFileRef, isFile));
				Assert.True(comparer.Equals(exchangeSpec, exchange));
				Assert.True(comparer.Equals(exchange, exchangeSpec));
				Assert.True(comparer.Equals(fieldDef, schemeDelimiter));
				Assert.True(comparer.Equals(schemeDelimiter, fieldDef));

				Assert.False(comparer.Equals(isFileRefInAnotherType, isFile));
				Assert.False(comparer.Equals(isFileDef, typeof(Uri).GetMethod("get_IsUnc")));
				Assert.False(comparer.Equals(exchangeSpecWithInt, exchange));
				Assert.False(comparer.Equals(exchangeSpec, isFile));
				Assert.False(comparer.Equals(isFileDef, exchange));
				Assert.False(comparer.Equals(fieldRefInAnotherType, schemeDelimiter));
				Assert.False(comparer.Equals(fieldDef, typeof(Uri).GetField(nameof(Uri.UriSchemeFile))));
			}
		}

		// A generic class of the test assembly: its members' types use the type parameter
		public class Holder<T> {
			public T? Value { get; set; }
			public T? this[int index] => Value;
			public event Action<T>? Changed;
			public void Raise(T value) => Changed?.Invoke(value);
		}

		// Reflection returns the members of Holder<int> with int in their types (Int32 Value), the definitions
		// in the file have the type parameter (!0 Value). They're the same members.
		[Fact]
		public void PropertyAndEventOfAGenericTypeEqualTheReflectionMembersOfAnInstantiation() {
			var comparer = new SigComparer();
			using (var testModule = ModuleDefMD.Load(typeof(Holder<>).Module)) {
				var holder = testModule.Find(typeof(Holder<>).FullName!, isReflectionName: true)!;
				var value = holder.FindProperty(nameof(Holder<int>.Value));
				var indexer = holder.FindProperty("Item");
				var changed = holder.FindEvent(nameof(Holder<int>.Changed));

				foreach (var type in new[] { typeof(Holder<>), typeof(Holder<int>), typeof(Holder<string[]>) }) {
					Assert.True(comparer.Equals(value, type.GetProperty(nameof(Holder<int>.Value))), type.ToString());
					Assert.Equal(comparer.GetHashCode(value), comparer.GetHashCode(type.GetProperty(nameof(Holder<int>.Value))));
					Assert.True(comparer.Equals(indexer, type.GetProperty("Item")), type.ToString());
					Assert.True(comparer.Equals(changed, type.GetEvent(nameof(Holder<int>.Changed))), type.ToString());
					Assert.Equal(comparer.GetHashCode(changed), comparer.GetHashCode(type.GetEvent(nameof(Holder<int>.Changed))));

					// Other members
					Assert.False(comparer.Equals(value, type.GetProperty("Item")), type.ToString());
					Assert.False(comparer.Equals(indexer, type.GetProperty(nameof(Holder<int>.Value))), type.ToString());
				}
				Assert.False(comparer.Equals(value, typeof(Uri).GetProperty(nameof(Uri.Host))));
				Assert.False(comparer.Equals(changed, typeof(AppDomain).GetEvent(nameof(AppDomain.ProcessExit))));
			}
		}

		[Fact]
		public void NullIsOnlyEqualToNull() {
			var comparer = new SigComparer();

			Assert.False(comparer.Equals(CreateTypeRef(typeof(Uri)), (Type?)null));
			Assert.False(comparer.Equals((Type?)null, CreateExportedType(typeof(Uri))));
			Assert.False(comparer.Equals((TypeRef?)null, typeof(Uri)));
			Assert.False(comparer.Equals((MemberRef?)null, typeof(Uri).GetMethod("get_IsFile")));
		}

		// A type signature and an exported type as an IType, and other kinds of ITypes that are never a reflection type
		[Fact]
		public void EveryKindOfITypeIsComparedWithAReflectionType() {
			var comparer = new SigComparer();
			var typeRef = CreateTypeRef(typeof(Uri));

			Assert.True(comparer.Equals((IType)new ClassSig(typeRef), typeof(Uri)));
			Assert.True(comparer.Equals((IType)CreateExportedType(typeof(Uri)), typeof(Uri)));
			Assert.False(comparer.Equals((IType)new ClassSig(typeRef), typeof(Version)));
		}

		// A property without accessors is static or not as its signature says
		[Fact]
		public void PropertyWithoutAccessorsIsComparedByItsSignature() {
			var comparer = new SigComparer();
			var major = typeof(Version).GetProperty(nameof(Version.Major));
			var instanceProperty = new PropertyDefUser("Major", PropertySig.CreateInstance(module.CorLibTypes.Int32));
			var staticProperty = new PropertyDefUser("Major", PropertySig.CreateStatic(module.CorLibTypes.Int32));

			Assert.True(comparer.Equals(instanceProperty, major));
			Assert.False(comparer.Equals(staticProperty, major));
		}

		public static class SetOnlyProperties {
			public static int Static { set { } }
		}

		// A property is static if its accessors are static: the getter, or the setter if there's no getter
		[Fact]
		public void PropertyIsStaticIfItsAccessorIsStatic() {
			var comparer = new SigComparer();
			var types = module.CorLibTypes;
			var major = typeof(Version).GetProperty(nameof(Version.Major))!;
			var staticProperty = typeof(Environment).GetProperty(nameof(Environment.ExitCode))!;
			PropertyDef Property(string name, bool isStatic, bool hasGetter, bool hasSetter) {
				var attributes = MethodAttributes.Public | (isStatic ? MethodAttributes.Static : 0);
				// The signature is always an instance property so only the accessors say whether it's static
				var property = new PropertyDefUser(name, PropertySig.CreateInstance(types.Int32));
				if (hasGetter)
					property.GetMethod = new MethodDefUser("get_" + name, isStatic ? MethodSig.CreateStatic(types.Int32) : MethodSig.CreateInstance(types.Int32), attributes);
				if (hasSetter)
					property.SetMethod = new MethodDefUser("set_" + name, isStatic ? MethodSig.CreateStatic(types.Void, types.Int32) : MethodSig.CreateInstance(types.Void, types.Int32), attributes);
				return property;
			}

			Assert.True(comparer.Equals(Property("Major", false, true, false), major));
			Assert.False(comparer.Equals(Property("Major", true, true, false), major));
			Assert.False(comparer.Equals(Property("Major", true, false, true), major));
			Assert.True(comparer.Equals(Property("ExitCode", true, true, true), staticProperty));
			Assert.True(comparer.Equals(Property("ExitCode", true, false, true), staticProperty));
			Assert.False(comparer.Equals(Property("ExitCode", false, true, true), staticProperty));
			Assert.False(comparer.Equals(Property("ExitCode", false, false, true), staticProperty));
			var setOnly = typeof(SetOnlyProperties).GetProperty(nameof(SetOnlyProperties.Static))!;
			Assert.True(comparer.Equals(Property("Static", true, false, true), setOnly));
			Assert.False(comparer.Equals(Property("Static", false, false, true), setOnly));
		}

		// The names of properties and events are compared, ignoring case only if the options say so
		[Fact]
		public void NamesOfPropertiesAndEventsAreCompared() {
			var types = module.CorLibTypes;
			var major = typeof(Version).GetProperty(nameof(Version.Major))!;
			var processExit = typeof(AppDomain).GetEvent(nameof(AppDomain.ProcessExit))!;
			var eventHandler = CreateTypeRef(typeof(EventHandler));
			PropertyDef Property(string name) => new PropertyDefUser(name, PropertySig.CreateInstance(types.Int32));
			EventDef Event(string name) => new EventDefUser(name, eventHandler);
			var comparer = new SigComparer();
			var caseInsensitive = new SigComparer(SigComparerOptions.CaseInsensitivePropertyNames | SigComparerOptions.CaseInsensitiveEventNames);

			Assert.True(comparer.Equals(Property("Major"), major));
			Assert.False(comparer.Equals(Property("Minor"), major));
			Assert.False(comparer.Equals(Property("MAJOR"), major));
			Assert.True(caseInsensitive.Equals(Property("MAJOR"), major));
			Assert.False(caseInsensitive.Equals(Property("Minor"), major));
			Assert.False(new SigComparer(SigComparerOptions.CaseInsensitiveEventNames).Equals(Property("MAJOR"), major));

			Assert.True(comparer.Equals(Event("ProcessExit"), processExit));
			Assert.False(comparer.Equals(Event("DomainUnload"), processExit));
			Assert.False(comparer.Equals(Event("PROCESSEXIT"), processExit));
			Assert.True(caseInsensitive.Equals(Event("PROCESSEXIT"), processExit));
			Assert.False(caseInsensitive.Equals(Event("DomainUnload"), processExit));
			Assert.False(new SigComparer(SigComparerOptions.CaseInsensitivePropertyNames).Equals(Event("PROCESSEXIT"), processExit));
		}

		// A nested exported type isn't a type that isn't nested, and the other way around
		[Fact]
		public void ANestedExportedTypeIsOnlyANestedReflectionType() {
			var comparer = new SigComparer();
			var nestedExported = new ExportedTypeUser(module, 0, string.Empty, "SpecialFolder", TypeAttributes.NestedPublic, CreateExportedType(typeof(Environment)));
			var notNested = new ExportedTypeUser(module, 0, "System", "SpecialFolder", TypeAttributes.Public, AssemblyOf(typeof(Environment)));

			Assert.False(comparer.Equals(nestedExported, typeof(Environment)));
			Assert.False(comparer.Equals(notNested, typeof(Environment.SpecialFolder)));
			Assert.False(comparer.Equals(nestedExported, typeof(Uri)));
		}

		public static class GenericMethods {
			public static T Identity<T>(T value) => value;
		}

		// A reflection method instantiated with its own generic parameters is the generic method definition: a
		// MemberRef to the generic method. A MethodSpec is compared with the instantiation.
		[Fact]
		public void AGenericMethodInstantiatedWithItsOwnParametersIsTheDefinition() {
			var comparer = new SigComparer(SigComparerOptions.CompareMethodFieldDeclaringType);
			var definition = typeof(GenericMethods).GetMethod(nameof(GenericMethods.Identity))!;
			var withOwnParameters = definition.MakeGenericMethod(definition.GetGenericArguments());
			// GenericMethods is nested in this class
			var methodsRef = new TypeRefUser(module, "", nameof(GenericMethods), CreateTypeRef(typeof(ReflectionFormComparisonTests)));
			var memberRef = new MemberRefUser(module, nameof(GenericMethods.Identity), MethodSig.CreateStaticGeneric(1, new GenericMVar(0), new GenericMVar(0)), methodsRef);
			var methodSpec = new MethodSpecUser(memberRef, new GenericInstMethodSig(module.CorLibTypes.Int32));

			Assert.True(comparer.Equals(memberRef, withOwnParameters));
			Assert.True(comparer.Equals((IMethod)methodSpec, definition.MakeGenericMethod(typeof(int))));
			Assert.False(comparer.Equals((IMethod)methodSpec, definition.MakeGenericMethod(typeof(long))));
			Assert.False(comparer.Equals(memberRef, definition.MakeGenericMethod(typeof(int))));
		}

		// Pinned and modifiers of a signature have no reflection type (Type.GetType() can't create them): they're
		// ignored when a signature is compared with a type that isn't a modified type. Types that only the
		// runtime uses never equal a reflection type.
		[Fact]
		public void PinnedAndModifiersAreIgnoredWhenComparedWithAReflectionType() {
			var types = module.CorLibTypes;
			var comparer = new SigComparer();
			var modifier = CreateTypeRef(typeof(System.Runtime.CompilerServices.IsVolatile));

			Assert.True(comparer.Equals(new PinnedSig(types.Int32), typeof(int)));
			Assert.True(comparer.Equals(new CModReqdSig(modifier, types.Int32), typeof(int)));
			Assert.True(comparer.Equals(new CModOptSig(modifier, types.Int32), typeof(int)));
			Assert.False(comparer.Equals(new CModOptSig(modifier, types.Int32), typeof(long)));
			Assert.False(comparer.Equals(new ValueArraySig(types.Int32, 2), typeof(int)));
			Assert.False(comparer.Equals(new ModuleSig(1, types.Int32), typeof(int)));
		}

		// An exported type in another file of the assembly is the reflection type if the file is the type's module
		// (by its file name) and the exported type's assembly is the type's assembly. It's never a constructed
		// type (an array, ...) and without a scope it's only equal with DontCompareTypeScope.
		[Fact]
		public void ExportedTypeInAFileOfTheAssemblyEqualsTheReflectionType() {
			var type = typeof(ReflectionFormComparisonTests);
			var manifest = new ModuleDefUser("Manifest.dll");
			new AssemblyDefUser(type.Assembly.GetName()).Modules.Add(manifest);
			ExportedType InFile(string fileName) =>
				new ExportedTypeUser(manifest, 0, type.Namespace, type.Name, TypeAttributes.Public, new FileDefUser(fileName, dnlib.DotNet.FileAttributes.ContainsMetadata, null));
			var withoutAScope = new ExportedTypeUser(manifest, 0, type.Namespace, type.Name, TypeAttributes.Public, null);
			var comparer = new SigComparer();

			Assert.True(comparer.Equals(InFile(type.Module.Name), type));
			Assert.False(comparer.Equals(InFile("Other.netmodule"), type));
			Assert.False(comparer.Equals(InFile(type.Module.Name), typeof(ReflectionFormComparisonTests[])));
			Assert.False(comparer.Equals(withoutAScope, type));
			Assert.True(new SigComparer(SigComparerOptions.DontCompareTypeScope).Equals(withoutAScope, type));
			Assert.True(new SigComparer(SigComparerOptions.DontCompareTypeScope).Equals(InFile("Other.netmodule"), type));
		}

		// A generic instance with another number of generic arguments, and a method with another number of
		// parameters, aren't the reflection type and method
		[Fact]
		public void OtherNumbersOfGenericArgumentsOrParametersAreNotEqual() {
			var types = module.CorLibTypes;
			var comparer = new SigComparer();
			var list = new GenericInstSig(new ClassSig(CreateTypeRef(typeof(List<>))), types.Int32, types.Int32);
			var uriRef = CreateTypeRef(typeof(Uri));
			var method = typeof(Uri).GetMethod(nameof(Uri.IsBaseOf));
			MemberRef IsBaseOf(params TypeSig[] parameters) =>
				new MemberRefUser(module, nameof(Uri.IsBaseOf), MethodSig.CreateInstance(types.Boolean, parameters), uriRef);

			Assert.False(comparer.Equals(list, typeof(List<int>)));
			Assert.True(comparer.Equals(IsBaseOf(new ClassSig(uriRef)), method));
			Assert.False(comparer.Equals(IsBaseOf(new ClassSig(uriRef), types.Int32), method));
			Assert.False(comparer.Equals(IsBaseOf(), method));
		}

#if NET
		public unsafe class FunctionPointers {
			public delegate*<void>* PointerToAFunctionPointer;
			public delegate*<void>[]? ArrayOfFunctionPointers;
			public volatile int Volatile;
			public static void ByRef(ref delegate*<void> value) { }
		}

		// A pointer to, a reference to and an array of a function pointer: the element type of the reflection type
		// is a function pointer type
		[Fact]
		public void TypesThatContainAFunctionPointerEqualTheReflectionTypes() {
			var types = module.CorLibTypes;
			var comparer = new SigComparer();
			var functionPointer = new FnPtrSig(MethodSig.CreateStatic(types.Void));
			var pointer = typeof(FunctionPointers).GetField(nameof(FunctionPointers.PointerToAFunctionPointer))!.FieldType;
			var array = typeof(FunctionPointers).GetField(nameof(FunctionPointers.ArrayOfFunctionPointers))!.FieldType;
			var byRef = typeof(FunctionPointers).GetMethod(nameof(FunctionPointers.ByRef))!.GetParameters()[0].ParameterType;

			Assert.True(comparer.Equals(new PtrSig(functionPointer), pointer));
			Assert.True(comparer.Equals(new SZArraySig(functionPointer), array));
			Assert.True(comparer.Equals(new ByRefSig(functionPointer), byRef));
			Assert.False(comparer.Equals(new PtrSig(types.IntPtr), pointer));
			Assert.False(comparer.Equals(new SZArraySig(types.IntPtr), array));
			Assert.False(comparer.Equals(new ByRefSig(types.IntPtr), byRef));
			Assert.False(comparer.Equals(new PtrSig(functionPointer), array));
		}

		// A modified type (.NET 8, eg. FieldInfo.GetModifiedFieldType()) has the modifiers of the field's type.
		// They're compared with the signature's modifiers, but they aren't part of the hash code.
		[Fact]
		public void ModifiersOfAModifiedTypeAreCompared() {
			var types = module.CorLibTypes;
			var comparer = new SigComparer();
			var isVolatile = CreateTypeRef(typeof(System.Runtime.CompilerServices.IsVolatile));
			var modifiedType = typeof(FunctionPointers).GetField(nameof(FunctionPointers.Volatile))!.GetModifiedFieldType();

			Assert.True(comparer.Equals(new CModReqdSig(isVolatile, types.Int32), modifiedType));
			Assert.False(comparer.Equals(new CModOptSig(isVolatile, types.Int32), modifiedType));
			Assert.False(comparer.Equals(types.Int32, modifiedType));
			Assert.False(comparer.Equals(new CModReqdSig(isVolatile, types.Int64), modifiedType));
			// Hash codes don't include modifiers
			Assert.Equal(comparer.GetHashCode(types.Int32), comparer.GetHashCode(modifiedType));
		}

		public unsafe class FunctionPointerFields {
			public delegate*<int, void> TakesInt;
		}

		// A function pointer type is compared by its signature: an invalid signature (a function pointer
		// without a signature) or other parameter types aren't the reflection type
		[Fact]
		public void FunctionPointerWithAnInvalidSignatureOrOtherParametersIsNotTheReflectionType() {
			var types = module.CorLibTypes;
			var comparer = new SigComparer();
			var takesInt = typeof(FunctionPointerFields).GetField(nameof(FunctionPointerFields.TakesInt))!.FieldType;

			Assert.True(comparer.Equals(new FnPtrSig(MethodSig.CreateStatic(types.Void, types.Int32)), takesInt));
			Assert.False(comparer.Equals(new FnPtrSig(MethodSig.CreateStatic(types.Void, types.String)), takesInt));
			Assert.False(comparer.Equals(new FnPtrSig(null), takesInt));
		}

		public unsafe class UnmanagedFunctionPointerFields {
			public delegate* unmanaged[Cdecl]<int, void> Cdecl;
			public delegate* unmanaged[Stdcall]<void> Stdcall;
			public delegate* unmanaged<void> Unmanaged;
		}

		static MemberRef FieldRef(string name, CallingConvention callingConvention, params TypeSig[] parameters) {
			var sig = new MethodSig(callingConvention, 0, module.CorLibTypes.Void, parameters);
			var declaringType = new TypeRefUser(module, "", nameof(UnmanagedFunctionPointerFields), new TypeRefUser(module, typeof(ReflectionFormComparisonTests).Namespace, nameof(ReflectionFormComparisonTests), AssemblyOf(typeof(ReflectionFormComparisonTests))));
			return new MemberRefUser(module, name, new FieldSig(new FnPtrSig(sig)), declaringType);
		}

		// The type of a field has a modified type (.NET 8) with the calling convention of an unmanaged function
		// pointer. It's compared, unless modifiers are ignored. A managed function pointer or one with
		// other params isn't the reflection type.
		[Fact]
		public void CallingConventionOfAnUnmanagedFunctionPointerFieldIsCompared() {
			var int32 = module.CorLibTypes.Int32;
			var type = typeof(UnmanagedFunctionPointerFields);
			var cdecl = type.GetField(nameof(UnmanagedFunctionPointerFields.Cdecl))!;
			var stdcall = type.GetField(nameof(UnmanagedFunctionPointerFields.Stdcall))!;
			var unmanaged = type.GetField(nameof(UnmanagedFunctionPointerFields.Unmanaged))!;
			var comparer = new SigComparer();
			var ignoreModifiers = new SigComparer(SigComparerOptions.IgnoreModifiers);

			Assert.True(comparer.Equals(FieldRef(cdecl.Name, CallingConvention.C, int32), cdecl));
			Assert.False(comparer.Equals(FieldRef(cdecl.Name, CallingConvention.StdCall, int32), cdecl));
			Assert.False(comparer.Equals(FieldRef(cdecl.Name, CallingConvention.Default, int32), cdecl));
			Assert.False(comparer.Equals(FieldRef(cdecl.Name, CallingConvention.C), cdecl));
			Assert.True(ignoreModifiers.Equals(FieldRef(cdecl.Name, CallingConvention.StdCall, int32), cdecl));
			Assert.True(comparer.Equals(FieldRef(stdcall.Name, CallingConvention.StdCall), stdcall));
			Assert.False(comparer.Equals(FieldRef(stdcall.Name, CallingConvention.C), stdcall));
			Assert.True(comparer.Equals(FieldRef(unmanaged.Name, CallingConvention.Unmanaged), unmanaged));
			Assert.False(comparer.Equals(FieldRef(unmanaged.Name, CallingConvention.StdCall), unmanaged));

			var varArg = FieldRef(cdecl.Name, CallingConvention.C, int32);
			((FnPtrSig)((FieldSig)varArg.Signature).Type).MethodSig.ParamsAfterSentinel = new List<TypeSig> { int32 };
			Assert.False(comparer.Equals(varArg, cdecl));
			Assert.False(comparer.Equals(varArg, cdecl));

			// Fixed in this commit: the CLR ignores a sentinel in the signature of a function pointer, so the params
			// after it are params of the type it creates. A signature with params after a sentinel was never equal.
			var sentinel = FieldRef(cdecl.Name, CallingConvention.C);
			((FnPtrSig)((FieldSig)sentinel.Signature).Type).MethodSig.ParamsAfterSentinel = new List<TypeSig> { int32 };
			Assert.True(comparer.Equals(sentinel, cdecl));
		}
#endif

		public class Node<T> {
			public Link<T>? Next;
		}

		public class Link<X> {
			public Node<X>? Back;
		}

		// Link<T>.Back, where T is Node's own generic parameter: its type is Node<T>, which reflection returns as
		// the generic type definition Node<>. It's still a generic instance in the signature, Node`1<!0> (in
		// Link's context), also when the declaring type of the field is compared and the field isn't the
		// definition.
		[Fact]
		public void FieldWhoseTypeIsAGenericInstanceWithTheParametersOfItsOwnTypeDefinition() {
			var field = typeof(Node<>).GetField(nameof(Node<int>.Next))!.FieldType.GetField(nameof(Link<int>.Back))!;
			Assert.True(field.FieldType.IsGenericTypeDefinition);
			var node = new TypeRefUser(module, "", "Node`1", new TypeRefUser(module, typeof(ReflectionFormComparisonTests).Namespace, nameof(ReflectionFormComparisonTests), AssemblyOf(typeof(ReflectionFormComparisonTests))));
			var link = new TypeRefUser(module, "", "Link`1", node.ResolutionScope);
			// Link`1<!0>, the !0 is Node's T
			var declaringType = new TypeSpecUser(new GenericInstSig(new ClassSig(link), new GenericVar(0)));
			var genericInstance = new MemberRefUser(module, nameof(Link<int>.Back), new FieldSig(new GenericInstSig(new ClassSig(node), new GenericVar(0))), declaringType);
			var comparer = new SigComparer(SigComparerOptions.CompareMethodFieldDeclaringType);

			Assert.True(comparer.Equals(genericInstance, field));
			Assert.True(comparer.Equals(field, genericInstance));
		}

		internal static void OtherGenericMethod<U>() { }

		// A MethodSpec whose generic argument is a method generic parameter, also with a modifier or in a
		// TypeSpec, equals the reflection method instantiated with that generic parameter and has its hash code.
		// Fixed in this commit: the generic parameter in the TypeSpec was replaced again when it was hashed, so
		// the hash code was another one.
		[Fact]
		public void MethodSpecInstantiatedWithAGenericParameterHasTheHashCodeOfTheReflectionMethod() {
			var comparer = new SigComparer();
			var generic = typeof(CallingConventions).GetMethod(nameof(CallingConventions.Generic))!;
			var parameter = typeof(ReflectionFormComparisonTests).GetMethod(nameof(OtherGenericMethod), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetGenericArguments();
			var instantiation = generic.MakeGenericMethod(parameter);
			var ownerRef = new TypeRefUser(module, "", nameof(CallingConventions), CreateTypeRef(typeof(ReflectionFormComparisonTests)));
			var memberRef = new MemberRefUser(module, nameof(CallingConventions.Generic), MethodSig.CreateStaticGeneric(1, new GenericMVar(0), new GenericMVar(0)), ownerRef);
			var arguments = new TypeSig[] {
				new GenericMVar(0),
				new CModReqdSig(ownerRef, new GenericMVar(0)),
				new ClassSig(new TypeSpecUser(new GenericMVar(0))),
			};

			foreach (var argument in arguments) {
				var spec = new MethodSpecUser(memberRef, new GenericInstMethodSig(argument));
				Assert.True(comparer.Equals(spec, instantiation));
				Assert.Equal(comparer.GetHashCode(instantiation), comparer.GetHashCode(spec));
			}
			// The reference to the generic method is that instantiation too, but not one with another type
			Assert.True(comparer.Equals(memberRef, instantiation));
			Assert.False(comparer.Equals(memberRef, generic.MakeGenericMethod(typeof(int))));
		}

		public class GenericType<T> {
			public TResult Convert<TResult>(T value) => default!;
		}

		// A method signature is compared with the generic method definition of a reflection method of a generic
		// type instance: the generic parameters of the type and of the method are compared, not their arguments
		[Fact]
		public void MethodSignatureIsComparedWithTheDefinitionOfAMethodOfAGenericInstance() {
			var comparer = new SigComparer();
			var convert = typeof(GenericType<int>).GetMethod(nameof(GenericType<int>.Convert))!.MakeGenericMethod(typeof(string));

			Assert.True(comparer.Equals(MethodSig.CreateInstanceGeneric(1, new GenericMVar(0), new GenericVar(0)), convert));
			Assert.False(comparer.Equals(MethodSig.CreateInstanceGeneric(1, module.CorLibTypes.String, module.CorLibTypes.Int32), convert));
		}

		public class CallingConventions {
			public void Instance() { }
			public static void Static() { }
			public static void VarArgs(__arglist) { }
			public static T Generic<T>(T value) => value;
		}

		// The calling convention of a method signature must be the reflection method's: generic or not, an
		// explicit 'this' parameter or not, vararg or not
		[Fact]
		public void MethodSignatureWithAnotherCallingConventionIsNotTheReflectionMethod() {
			var types = module.CorLibTypes;
			var comparer = new SigComparer();
			var instance = typeof(CallingConventions).GetMethod(nameof(CallingConventions.Instance))!;
			var @static = typeof(CallingConventions).GetMethod(nameof(CallingConventions.Static))!;
			var varArgs = typeof(CallingConventions).GetMethod(nameof(CallingConventions.VarArgs))!;
			var explicitThis = MethodSig.CreateInstance(types.Void);
			explicitThis.ExplicitThis = true;
			var varArgSig = MethodSig.CreateStatic(types.Void);
			varArgSig.CallingConvention |= CallingConvention.VarArg;

			Assert.True(comparer.Equals(MethodSig.CreateInstance(types.Void), instance));
			Assert.True(comparer.Equals(MethodSig.CreateStatic(types.Void), @static));
			Assert.True(comparer.Equals(varArgSig, varArgs));
			Assert.False(comparer.Equals(MethodSig.CreateStaticGeneric(1, types.Void), @static));
			Assert.False(comparer.Equals(explicitThis, instance));
			Assert.False(comparer.Equals(varArgSig, @static));
			Assert.False(comparer.Equals(MethodSig.CreateStatic(types.Void), varArgs));
		}

		// A MethodSpec is the reflection instantiation of its generic method, whether its method is a definition
		// or a reference. Without CompareMethodFieldDeclaringType, the declaring type isn't compared.
		[Fact]
		public void MethodSpecOfADefinitionOrAReferenceIsTheReflectionInstantiation() {
			var types = module.CorLibTypes;
			var generic = typeof(CallingConventions).GetMethod(nameof(CallingConventions.Generic))!;
			var ownerRef = new TypeRefUser(module, "", nameof(CallingConventions), CreateTypeRef(typeof(ReflectionFormComparisonTests)));
			var memberRef = new MemberRefUser(module, nameof(CallingConventions.Generic), MethodSig.CreateStaticGeneric(1, new GenericMVar(0), new GenericMVar(0)), ownerRef);
			var otherType = new TypeDefUser("Ns", "Other", types.Object.TypeDefOrRef);
			module.Types.Add(otherType);
			var methodDef = new MethodDefUser(nameof(CallingConventions.Generic), MethodSig.CreateStaticGeneric(1, new GenericMVar(0), new GenericMVar(0)), dnlib.DotNet.MethodAttributes.Public | dnlib.DotNet.MethodAttributes.Static);
			methodDef.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			otherType.Methods.Add(methodDef);

			foreach (var method in new IMethodDefOrRef[] { memberRef, methodDef }) {
				var spec = new MethodSpecUser(method, new GenericInstMethodSig(types.Int32));
				Assert.True(new SigComparer().Equals(spec, generic.MakeGenericMethod(typeof(int))));
				Assert.False(new SigComparer().Equals(spec, generic.MakeGenericMethod(typeof(long))));
				Assert.Equal(new SigComparer().GetHashCode(spec), new SigComparer().GetHashCode(generic.MakeGenericMethod(typeof(int))));
			}
			// The definition is in another type
			Assert.False(new SigComparer(SigComparerOptions.CompareMethodFieldDeclaringType).Equals(new MethodSpecUser(methodDef, new GenericInstMethodSig(types.Int32)), generic.MakeGenericMethod(typeof(int))));
			Assert.True(new SigComparer(SigComparerOptions.CompareMethodFieldDeclaringType).Equals(new MethodSpecUser(memberRef, new GenericInstMethodSig(types.Int32)), generic.MakeGenericMethod(typeof(int))));
		}

		// The invalid method (a MethodSpec without a method) isn't a reflection method, and a property with an
		// invalid signature isn't a reflection property
		[Fact]
		public void InvalidMethodAndPropertySignatureAreNotTheReflectionMembers() {
			var comparer = new SigComparer();
			var invalidMethod = new MethodSpecUser().Method;
			var property = new PropertyDefUser(nameof(Uri.Host), null);

			Assert.False(comparer.Equals((IMethod)invalidMethod, typeof(Uri).GetMethod(nameof(Uri.IsBaseOf))));
			Assert.True(property.PropertySig!.IsInvalid);
			Assert.False(comparer.Equals(property, typeof(Uri).GetProperty(nameof(Uri.Host))));
		}

		// A type reference without a place (no scope and no module), a type that isn't in a module and a type of
		// a corlib module compared with reflection types
		[Fact]
		public void ScopeOfAReferenceOrDefinitionIsComparedWithTheReflectionTypesModule() {
			var withoutAPlace = new TypeRefUser(null, "System", "Uri");
			var withoutAModule = new TypeDefUser("System", "Uri");
			// Not the runtime's corlib name (mscorlib on .NET Framework and Mono), so only the corlib rule makes it equal
			var corLib = new ModuleDefUser("OtherCorLib.dll") { IsCoreLibraryModule = true };
			new AssemblyDefUser("OtherCorLib", new Version(4, 0, 0, 0)).Modules.Add(corLib);
			var inACorLibModule = new TypeRefUser(corLib, "System", "Object", corLib);
			var corLibType = new TypeDefUser("System", "Object");
			corLib.Types.Add(corLibType);

			Assert.False(new SigComparer().Equals(withoutAPlace, typeof(Uri)));
			Assert.True(new SigComparer(SigComparerOptions.DontCompareTypeScope).Equals(withoutAPlace, typeof(Uri)));
			Assert.False(new SigComparer().Equals(withoutAModule, typeof(Uri)));
			// A reference to another assembly that doesn't resolve
			Assert.False(new SigComparer().Equals(new ExportedTypeUser(module, 0, "System", "Uri", TypeAttributes.Public, new AssemblyRefUser("Other")), typeof(Uri)));
			// All corlibs are the same
			Assert.True(new SigComparer().Equals(inACorLibModule, typeof(object)));
			Assert.True(new SigComparer().Equals(corLibType, typeof(object)));
			Assert.False(new SigComparer(SigComparerOptions.MscorlibIsNotSpecial).Equals(inACorLibModule, typeof(object)));
		}
	}
}
