// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Comparing {
	/// <summary>
	/// Type equivalence ("embedded interop types", ECMA-335 doesn't have it, see the CLR's siginfo.cpp): two
	/// types in different assemblies are the same type for the CLR if both have a TypeIdentifierAttribute (or
	/// are COM interfaces with the same GUID) and the same members. <see cref="SigComparer"/> does the same
	/// unless <see cref="SigComparerOptions.DontCheckTypeEquivalence"/> is set.
	/// </summary>
	public sealed class TypeEquivalenceTests : IDisposable {
		// {0} is replaced by the type of Point's second field and of the delegate's parameter
		const string SourceFormat = @"
using System.Runtime.InteropServices;

namespace Interop {{
	[ComImport, Guid(""11111111-2222-3333-4444-555555555555""), InterfaceType(ComInterfaceType.InterfaceIsIUnknown), TypeIdentifier]
	public interface IThing {{
		void Do();
	}}

	[TypeIdentifier(""scope"", ""Interop.Point"")]
	public struct Point {{
		public int X;
		public {0} Y;
	}}

	[TypeIdentifier(""scope"", ""Interop.Color"")]
	public enum Color {{ Red, Green }}

	[TypeIdentifier(""scope"", ""Interop.Callback"")]
	public delegate int Callback({0} value);

	// No TypeIdentifierAttribute
	public struct Plain {{
		public int X;
	}}
}}";

		readonly ModuleDefMD first;
		readonly ModuleDefMD second;
		readonly ModuleDefMD different;
		// Modules that a test created
		readonly List<ModuleDefMD> otherModules = new List<ModuleDefMD>();

		public TypeEquivalenceTests() {
			first = Compile("First", "int");
			second = Compile("Second", "int");
			different = Compile("Different", "long");
		}

		static ModuleDefMD Compile(string assemblyName, string memberType) =>
			ModuleDefMD.Load(CSharpCompiler.Compile(string.Format(CultureInfo.InvariantCulture, SourceFormat, memberType), new CSharpCompilerOptions { AssemblyName = assemblyName }).Image);

		public void Dispose() {
			foreach (var module in otherModules)
				module.Dispose();
			first.Dispose();
			second.Dispose();
			different.Dispose();
		}

		static TypeDef Find(ModuleDef module, string name) => module.Find("Interop." + name, isReflectionName: true)!;

		static bool AreEqual(TypeDef a, TypeDef b, SigComparerOptions options = SigComparerOptions.None) => new SigComparer(options).Equals(a, b);

		[Theory]
		[InlineData("IThing")]
		[InlineData("Point")]
		[InlineData("Color")]
		[InlineData("Callback")]
		public void TypesWithTheSameIdentityAndMembersAreEqual(string typeName) {
			var a = Find(first, typeName);
			var b = Find(second, typeName);

			Assert.True(AreEqual(a, b));
			Assert.True(AreEqual(b, a));
			Assert.Equal(new SigComparer().GetHashCode(a), new SigComparer().GetHashCode(b));
			Assert.True(new SigComparer().Equals(a.ToTypeSig(), b.ToTypeSig()));
		}

		[Theory]
		[InlineData("IThing")]
		[InlineData("Point")]
		[InlineData("Color")]
		[InlineData("Callback")]
		public void TypesAreNotEqualIfTypeEquivalenceIsNotChecked(string typeName) =>
			Assert.False(AreEqual(Find(first, typeName), Find(second, typeName), SigComparerOptions.DontCheckTypeEquivalence));

		[Fact]
		public void TypesWithoutTheAttributeAreNotEqual() =>
			Assert.False(AreEqual(Find(first, "Plain"), Find(second, "Plain")));

		// Fixed in 5207f81a: the fields of structs and the Invoke methods of delegates weren't compared
		[Theory]
		[InlineData("Point")]
		[InlineData("Callback")]
		public void TypesWithOtherMembersAreNotEqual(string typeName) {
			Assert.False(AreEqual(Find(first, typeName), Find(different, typeName)));
			Assert.False(AreEqual(Find(different, typeName), Find(first, typeName)));
		}

		// The source with 'int' in a new assembly with its own name: the tests change the types, and two types
		// with the same name in assemblies with the same name are the same type without any type equivalence
		ModuleDefMD CompileAnother() {
			var module = Compile("Other" + otherModules.Count, "int");
			otherModules.Add(module);
			return module;
		}

		// Structs must also have the same layout: the CLR's CompareTypeLayout()
		[Fact]
		public void StructsWithAnotherLayoutAreNotEqual() {
			var point = Find(first, "Point");
			TypeDef OtherPoint(Action<TypeDef> change) {
				var type = Find(CompileAnother(), "Point");
				change(type);
				return type;
			}

			Assert.True(AreEqual(point, OtherPoint(type => { })));
			Assert.False(AreEqual(point, OtherPoint(type => type.ClassLayout = new ClassLayoutUser(4, 0))));
			Assert.False(AreEqual(point, OtherPoint(type => type.ClassLayout = new ClassLayoutUser(0, 64))));
			// No layout info is the same as a packing size and a size of 0
			Assert.True(AreEqual(point, OtherPoint(type => type.ClassLayout = new ClassLayoutUser(0, 0))));
			Assert.False(AreEqual(point, OtherPoint(type => type.Attributes |= TypeAttributes.UnicodeClass)));
			Assert.False(AreEqual(point, OtherPoint(type => type.Layout = TypeAttributes.ExplicitLayout)));
			Assert.False(AreEqual(OtherPoint(type => type.Layout = TypeAttributes.ExplicitLayout), point));
			// The CLR's layout is its own choice: such structs are never equivalent
			Assert.False(AreEqual(OtherPoint(type => type.Layout = TypeAttributes.AutoLayout), OtherPoint(type => type.Layout = TypeAttributes.AutoLayout)));
		}

		// Equivalent structs have the same public instance fields and nothing else: the CLR's
		// CompareStructuresForEquivalence()
		[Theory]
		[InlineData("a method")]
		[InlineData("a private field")]
		[InlineData("a static field")]
		[InlineData("one more field")]
		[InlineData("one field less")]
		public void StructsWithOtherMembersAreNotEqual(string change) {
			var point = Find(first, "Point");
			var other = Find(CompileAnother(), "Point");
			var int32 = other.Module!.CorLibTypes.Int32;
			switch (change) {
			case "a method":
				other.Methods.Add(new MethodDefUser("Method", MethodSig.CreateInstance(other.Module.CorLibTypes.Void), MethodAttributes.Public));
				break;
			case "a private field":
				other.FindField("Y")!.Access = FieldAttributes.Private;
				break;
			case "a static field":
				other.Fields.Insert(0, new FieldDefUser("Shared", new FieldSig(int32), FieldAttributes.Public | FieldAttributes.Static));
				break;
			case "one more field":
				other.Fields.Add(new FieldDefUser("Z", new FieldSig(int32), FieldAttributes.Public));
				break;
			case "one field less":
				other.Fields.RemoveAt(1);
				break;
			default:
				throw new ArgumentException(change);
			}

			Assert.False(AreEqual(point, other));
			Assert.False(AreEqual(other, point));
		}

		// The values of an enum are constants: they aren't compared. The type of the values is.
		[Fact]
		public void EnumsAreComparedByTheirUnderlyingType() {
			var color = Find(first, "Color");
			var withOtherValues = Find(CompileAnother(), "Color");
			withOtherValues.Fields.Remove(withOtherValues.FindField("Green")!);
			var withOtherType = Find(CompileAnother(), "Color");
			withOtherType.FindField("value__")!.FieldSig.Type = withOtherType.Module!.CorLibTypes.Int64;

			Assert.True(AreEqual(color, withOtherValues));
			Assert.False(AreEqual(color, withOtherType));
			// An enum and a struct with the same name aren't the same kind of type
			var structNamedColor = Find(CompileAnother(), "Point");
			structNamedColor.Name = "Color";
			structNamedColor.CustomAttributes.Clear();
			foreach (var attribute in color.CustomAttributes)
				structNamedColor.CustomAttributes.Add(new CustomAttribute(attribute.Constructor, attribute.ConstructorArguments.Select(a => a.Clone())));
			Assert.False(AreEqual(color, structNamedColor));
		}

		[Fact]
		public void DelegateWithoutAnInvokeMethodIsNotEqual() {
			var callback = Find(first, "Callback");
			var other = Find(CompileAnother(), "Callback");
			Assert.True(AreEqual(callback, other));

			other.Methods.Remove(other.FindMethod("Invoke")!);

			Assert.False(AreEqual(callback, other));
			Assert.False(AreEqual(other, callback));
		}

		[Fact]
		public void StructsWithExplicitLayoutMustHaveTheSameFieldOffsets() {
			TypeDef PointWithOffsets(uint? x, uint? y) {
				var type = Find(CompileAnother(), "Point");
				type.Layout = TypeAttributes.ExplicitLayout;
				type.FindField("X")!.FieldOffset = x;
				type.FindField("Y")!.FieldOffset = y;
				return type;
			}

			Assert.True(AreEqual(PointWithOffsets(0, 4), PointWithOffsets(0, 4)));
			Assert.False(AreEqual(PointWithOffsets(0, 4), PointWithOffsets(0, 8)));
			Assert.False(AreEqual(PointWithOffsets(0, 4), PointWithOffsets(4, 4)));
			// A field without an offset: the CLR would compare whatever is in its memory
			Assert.False(AreEqual(PointWithOffsets(0, null), PointWithOffsets(0, null)));
		}

		[Fact]
		public void FieldsOfStructsMustBeMarshaledInTheSameWay() {
			TypeDef PointWithMarshalType(MarshalType? marshalType) {
				var type = Find(CompileAnother(), "Point");
				type.FindField("Y")!.MarshalType = marshalType;
				return type;
			}

			Assert.True(AreEqual(PointWithMarshalType(new MarshalType(NativeType.I4)), PointWithMarshalType(new MarshalType(NativeType.I4))));
			Assert.False(AreEqual(PointWithMarshalType(new MarshalType(NativeType.I4)), PointWithMarshalType(new MarshalType(NativeType.U4))));
			Assert.False(AreEqual(PointWithMarshalType(new MarshalType(NativeType.I4)), PointWithMarshalType(null)));
			Assert.False(AreEqual(PointWithMarshalType(null), PointWithMarshalType(new MarshalType(NativeType.I4))));
			// The same kind with other values
			Assert.False(AreEqual(PointWithMarshalType(new FixedArrayMarshalType(4)), PointWithMarshalType(new FixedArrayMarshalType(8))));
			Assert.True(AreEqual(PointWithMarshalType(new FixedArrayMarshalType(4)), PointWithMarshalType(new FixedArrayMarshalType(4))));
			// Another kind with a longer blob
			Assert.False(AreEqual(PointWithMarshalType(new MarshalType(NativeType.I4)), PointWithMarshalType(new FixedArrayMarshalType(4))));
		}

		// Structs that contain pointers to each other and the same struct more than once: the comparison of
		// Node needs the comparison of Other, which needs the comparison of Node again
		const string RecursiveSourceFormat = @"
using System.Runtime.InteropServices;

namespace Interop {{
	[TypeIdentifier(""scope"", ""Interop.Node"")]
	public unsafe struct Node {{
		public Node* Next;
		public Leaf First;
		public Leaf Second;
		public Other* Other;
		public Leaf Third;
	}}

	[TypeIdentifier(""scope"", ""Interop.Other"")]
	public unsafe struct Other {{
		public Node* Back;
		public Leaf Value;
		public Other* Self;
	}}

	[TypeIdentifier(""scope"", ""Interop.Leaf"")]
	public struct Leaf {{
		public {0} Value;
	}}
}}";

		ModuleDefMD CompileRecursive(string assemblyName, string leafType) {
			var module = ModuleDefMD.Load(CSharpCompiler.Compile(string.Format(CultureInfo.InvariantCulture, RecursiveSourceFormat, leafType), new CSharpCompilerOptions { AssemblyName = assemblyName }).Image);
			otherModules.Add(module);
			return module;
		}

		[Fact]
		public void StructsThatReferenceEachOtherAreEqual() {
			var firstModule = CompileRecursive("RecursiveFirst", "int");
			var secondModule = CompileRecursive("RecursiveSecond", "int");

			foreach (var name in new[] { "Node", "Other", "Leaf" }) {
				Assert.True(AreEqual(Find(firstModule, name), Find(secondModule, name)), name);
				Assert.True(AreEqual(Find(secondModule, name), Find(firstModule, name)), name);
				Assert.False(AreEqual(Find(firstModule, name), Find(secondModule, name), SigComparerOptions.DontCheckTypeEquivalence), name);
			}
			Assert.False(AreEqual(Find(firstModule, "Node"), Find(secondModule, "Other")));
		}

		// Only the struct at the end of the chain is different: none of the structs that contain it are equal
		[Fact]
		public void StructsThatReferenceEachOtherAreNotEqualIfAStructInThemIsDifferent() {
			var firstModule = CompileRecursive("RecursiveFirst", "int");
			var differentModule = CompileRecursive("RecursiveDifferent", "long");

			foreach (var name in new[] { "Node", "Other", "Leaf" }) {
				Assert.False(AreEqual(Find(firstModule, name), Find(differentModule, name)), name);
				Assert.False(AreEqual(Find(differentModule, name), Find(firstModule, name)), name);
			}
			// One comparer that's used for more than one comparison gives the same answers
			var comparer = new SigComparer();
			Assert.False(comparer.Equals(Find(firstModule, "Node"), Find(differentModule, "Node")));
			Assert.False(comparer.Equals(Find(firstModule, "Other"), Find(differentModule, "Other")));
			Assert.True(comparer.Equals(Find(firstModule, "Node"), Find(firstModule, "Node")));
		}

		[Fact]
		public void TypesWithOtherNamesAreNotEqual() =>
			Assert.False(AreEqual(Find(first, "Point"), Find(second, "Color")));

		// A signature that uses the types: 'Point Method(Color)'
		[Fact]
		public void MethodSignaturesWithEquivalentTypesAreEqual() {
			MethodSig CreateSignature(ModuleDef module) =>
				MethodSig.CreateStatic(Find(module, "Point").ToTypeSig(), Find(module, "Color").ToTypeSig());

			Assert.True(new SigComparer().Equals(CreateSignature(first), CreateSignature(second)));
			Assert.False(new SigComparer().Equals(CreateSignature(first), CreateSignature(different)));
			Assert.False(new SigComparer(SigComparerOptions.DontCheckTypeEquivalence).Equals(CreateSignature(first), CreateSignature(second)));
		}

		// If an equivalent type is found in a generic instance type or after a function pointer, the signature is
		// compared again and then every type is compared in full, also the same instance of a type. The invalid
		// type (a type that couldn't be read) must still be equal to itself: 'IFace<Point, invalid>'.
		[Fact]
		public void InvalidTypeIsEqualToItselfWhenTheSignatureIsComparedAgain() {
			var module = new ModuleDefUser("Module.dll");
			var iface = new TypeDefUser("Ns", "IFace`2") { Attributes = TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract };
			module.Types.Add(iface);
			TypeSig CreateSignature(ModuleDef pointModule) =>
				new GenericInstSig(new ClassSig(iface), Find(pointModule, "Point").ToTypeSig(), null);

			Assert.True(new SigComparer().Equals(CreateSignature(first), CreateSignature(second)));
			Assert.False(new SigComparer().Equals(CreateSignature(first), CreateSignature(different)));
		}

		// A struct with a TypeIdentifierAttribute in a new assembly. 'scope' and 'identifier' are the attribute's
		// arguments (their types can be wrong).
		static TypeDefUser CreateStruct(string assemblyName, CAArgument[] arguments, string @namespace = "Interop", string name = "Point") {
			var module = new ModuleDefUser(assemblyName + ".dll");
			new AssemblyDefUser(assemblyName, new System.Version(1, 0, 0, 0)).Modules.Add(module);
			var types = module.CorLibTypes;
			var type = new TypeDefUser(@namespace, name, types.GetTypeRef("System", "ValueType")) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.SequentialLayout };
			module.Types.Add(type);
			var attributeType = types.GetTypeRef("System.Runtime.InteropServices", "TypeIdentifierAttribute");
			var ctor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(types.Void, arguments.Select(a => a.Type).ToArray()), attributeType);
			var attribute = new CustomAttribute(ctor);
			foreach (var argument in arguments)
				attribute.ConstructorArguments.Add(argument);
			type.CustomAttributes.Add(attribute);
			return type;
		}

		static CAArgument[] StringArguments(ModuleDef module, string scope, string identifier) =>
			new[] { new CAArgument(module.CorLibTypes.String, new UTF8String(scope)), new CAArgument(module.CorLibTypes.String, identifier) };

		// The identifier can be a UTF8String or a string
		[Fact]
		public void TheArgumentsOfTheAttributeCanBeUTF8StringsOrStrings() {
			var types = new ModuleDefUser().CorLibTypes;
			var a = CreateStruct("A", StringArguments(new ModuleDefUser(), "scope", "Interop.Point"));
			var b = CreateStruct("B", StringArguments(new ModuleDefUser(), "scope", "Interop.Point"));

			Assert.True(new SigComparer().Equals(a, b));
		}

		// The scope and the identifier must be strings
		[Theory, InlineData(0), InlineData(1)]
		public void ArgumentsOfAnotherTypeAreNotAnIdentity(int intArgument) {
			var module = new ModuleDefUser();
			CAArgument[] Arguments() {
				var arguments = StringArguments(module, "scope", "Interop.Point");
				arguments[intArgument] = new CAArgument(module.CorLibTypes.Int32, 1);
				return arguments;
			}
			var a = CreateStruct("A", Arguments());
			var b = CreateStruct("B", Arguments());

			Assert.False(new SigComparer().Equals(a, b));
		}

		// Without arguments, the identity is the GUID of the assembly and the name of the type: a type without a
		// namespace or without a name is identified too
		[Theory]
		[InlineData("Interop", "Point")]
		[InlineData("", "Point")]
		[InlineData("Interop", "")]
		public void WithoutArgumentsTheIdentityIsTheGuidOfTheAssemblyAndTheName(string @namespace, string name) {
			TypeDefUser Create(string assemblyName) {
				var type = CreateStruct(assemblyName, new CAArgument[0], @namespace, name);
				var module = type.Module!;
				var guidAttribute = new CustomAttribute(new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String),
					module.CorLibTypes.GetTypeRef("System.Runtime.InteropServices", "GuidAttribute")));
				guidAttribute.ConstructorArguments.Add(new CAArgument(module.CorLibTypes.String, "11111111-2222-3333-4444-555555555555"));
				module.Assembly!.CustomAttributes.Add(guidAttribute);
				return type;
			}

			Assert.True(new SigComparer().Equals(Create("A"), Create("B")));
		}

		// The GuidAttribute of the assembly must have a string argument
		[Theory, InlineData(false), InlineData(true)]
		public void GuidAttributeWithoutAStringIsNoIdentity(bool hasIntArgument) {
			TypeDefUser Create(string assemblyName) {
				var type = CreateStruct(assemblyName, new CAArgument[0]);
				var module = type.Module!;
				var types = hasIntArgument ? new[] { module.CorLibTypes.Int32 } : new TypeSig[0];
				var guidAttribute = new CustomAttribute(new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, types),
					module.CorLibTypes.GetTypeRef("System.Runtime.InteropServices", "GuidAttribute")));
				if (hasIntArgument)
					guidAttribute.ConstructorArguments.Add(new CAArgument(module.CorLibTypes.Int32, 1));
				module.Assembly!.CustomAttributes.Add(guidAttribute);
				return type;
			}

			Assert.False(new SigComparer().Equals(Create("A"), Create("B")));
		}

		// Only interfaces, structs, enums and delegates can be equivalent, and both must be the same kind
		[Fact]
		public void ClassesAndTypesOfAnotherKindAreNotEqual() {
			var module = new ModuleDefUser();
			TypeDefUser Create(string assemblyName, string baseTypeName, TypeAttributes attributes) {
				var type = CreateStruct(assemblyName, StringArguments(module, "scope", "Interop.Point"));
				type.BaseType = baseTypeName.Length == 0 ? null : type.Module!.CorLibTypes.GetTypeRef("System", baseTypeName);
				type.Attributes = TypeAttributes.Public | attributes;
				return type;
			}

			Assert.False(new SigComparer().Equals(Create("A", "Object", 0), Create("B", "Object", 0)));
			Assert.False(new SigComparer().Equals(Create("A", "MulticastDelegate", TypeAttributes.Sealed), Create("B", "", TypeAttributes.Interface | TypeAttributes.Abstract)));
		}

		// A struct whose field has no signature can't be compared
		[Fact]
		public void StructWithAFieldWithoutASignatureIsNotEqual() {
			var module = new ModuleDefUser();
			TypeDefUser Create(string assemblyName) {
				var type = CreateStruct(assemblyName, StringArguments(module, "scope", "Interop.Point"));
				type.Fields.Add(new FieldDefUser("X", null, FieldAttributes.Public));
				return type;
			}

			Assert.False(new SigComparer().Equals(Create("A"), Create("B")));
		}

		// Without arguments and without a GUID of the assembly there's no identity
		[Fact]
		public void WithoutArgumentsAndWithoutAGuidThereIsNoIdentity() {
			var a = CreateStruct("A", new CAArgument[0]);
			var b = CreateStruct("B", new CAArgument[0]);

			Assert.False(new SigComparer().Equals(a, b));
			// A type without a module has no assembly
			var noModule = new TypeDefUser("Interop", "Point");
			noModule.CustomAttributes.Add(a.CustomAttributes[0]);
			Assert.False(new SigComparer().Equals(noModule, b));
		}

		// A Windows Runtime type is never equivalent
		[Fact]
		public void AWindowsRuntimeTypeIsNotEquivalent() {
			var module = new ModuleDefUser();
			var a = CreateStruct("A", StringArguments(module, "scope", "Interop.Point"));
			var b = CreateStruct("B", StringArguments(module, "scope", "Interop.Point"));
			a.Attributes |= TypeAttributes.WindowsRuntime;

			Assert.False(new SigComparer().Equals(a, b));
		}

		// References to equivalent types in two assemblies (TypeRefs and ExportedTypes of a third module) are
		// equal: they're resolved and the type definitions are compared
		[Fact]
		public void ReferencesToEquivalentTypesAreEqual() {
			var resolver = new AssemblyResolver { UseGAC = false };
			resolver.AddToCache(first);
			resolver.AddToCache(second);
			var app = new ModuleDefUser("App.dll") { Context = new ModuleContext(resolver) };
			new AssemblyDefUser("App", new Version(1, 0, 0, 0)).Modules.Add(app);
			TypeRef Reference(ModuleDef module) => new TypeRefUser(app, "Interop", "Point", module.Assembly.ToAssemblyRef());
			ExportedType Exported(ModuleDef module) => new ExportedTypeUser(app, 0, "Interop", "Point", TypeAttributes.Public, module.Assembly.ToAssemblyRef());

			Assert.True(new SigComparer().Equals(Reference(first), Reference(second)));
			Assert.True(new SigComparer().Equals(Exported(first), Exported(second)));
			Assert.True(new SigComparer().Equals(Reference(first), Exported(second)));
			Assert.True(new SigComparer().Equals(Exported(first), Reference(second)));
			Assert.False(new SigComparer().Equals(Reference(first), Reference(different)));
			Assert.False(new SigComparer(SigComparerOptions.DontCheckTypeEquivalence).Equals(Reference(first), Reference(second)));
			Assert.False(new SigComparer(SigComparerOptions.DontCheckTypeEquivalence).Equals(Exported(first), Reference(second)));
		}

		// A nested type in an equivalent type is only the same type if it's equivalent too. The enclosing types
		// are equal because they're equivalent, then the nested types must be compared for type equivalence.
		[Fact]
		public void NestedTypesOfEquivalentTypesMustAlsoBeEquivalent() {
			const string source = @"
using System.Runtime.InteropServices;

namespace Interop {
	[TypeIdentifier(""scope"", ""Interop.Outer"")]
	public struct Outer {
		public int X;

		[TypeIdentifier(""scope"", ""Interop.Outer.Inner"")]
		public struct Inner {
			public int Y;
		}

		public struct Plain {
			public int Z;
		}
	}
}";
			var modules = new[] { "NestedA", "NestedB" }.Select(name =>
				ModuleDefMD.Load(CSharpCompiler.Compile(source, new CSharpCompilerOptions { AssemblyName = name }).Image)).ToArray();
			otherModules.AddRange(modules);
			var resolver = new AssemblyResolver { UseGAC = false };
			foreach (var module in modules)
				resolver.AddToCache(module);
			var app = new ModuleDefUser("App.dll") { Context = new ModuleContext(resolver) };
			new AssemblyDefUser("App", new Version(1, 0, 0, 0)).Modules.Add(app);
			TypeRef Reference(ModuleDef module, string name) =>
				new TypeRefUser(app, "", name, new TypeRefUser(app, "Interop", "Outer", module.Assembly.ToAssemblyRef()));
			ExportedType Exported(ModuleDef module, string name) =>
				new ExportedTypeUser(app, 0, "", name, TypeAttributes.NestedPublic,
					new ExportedTypeUser(app, 0, "Interop", "Outer", TypeAttributes.Public, module.Assembly.ToAssemblyRef()));

			Assert.True(new SigComparer().Equals(Reference(modules[0], "Inner"), Reference(modules[1], "Inner")));
			Assert.True(new SigComparer().Equals(Exported(modules[0], "Inner"), Exported(modules[1], "Inner")));
			Assert.True(new SigComparer().Equals(Reference(modules[0], "Inner"), Exported(modules[1], "Inner")));
			Assert.False(new SigComparer().Equals(Reference(modules[0], "Plain"), Reference(modules[1], "Plain")));
			Assert.False(new SigComparer().Equals(Exported(modules[0], "Plain"), Exported(modules[1], "Plain")));
			Assert.False(new SigComparer().Equals(Reference(modules[0], "Plain"), Exported(modules[1], "Plain")));
			// A nested type that doesn't exist
			Assert.False(new SigComparer().Equals(Reference(modules[0], "Missing"), Reference(modules[1], "Missing")));
		}

		// Equivalent types are compared up to the comparer's recursion limit: inside too many arrays, their
		// members aren't compared and they're not equal
		[Theory]
		[InlineData("IThing")]
		[InlineData("Point")]
		[InlineData("Color")]
		[InlineData("Callback")]
		public void EquivalentTypesInsideTooManyArraysAreNotEqual(string typeName) {
			TypeSig Wrap(TypeDef type, int depth) {
				TypeSig sig = type.ToTypeSig()!;
				for (int i = 0; i < depth; i++)
					sig = new SZArraySig(sig);
				return sig;
			}
			var a = Find(first, typeName);
			var b = Find(second, typeName);
			var comparer = new SigComparer();

			Assert.True(comparer.Equals(Wrap(a, 3), Wrap(b, 3)));
			for (int depth = RecursionCounter.MAX_RECURSION_COUNT - 8; depth <= RecursionCounter.MAX_RECURSION_COUNT; depth++)
				comparer.Equals(Wrap(a, depth), Wrap(b, depth));
			Assert.False(comparer.Equals(Wrap(a, RecursionCounter.MAX_RECURSION_COUNT + 5), Wrap(b, RecursionCounter.MAX_RECURSION_COUNT + 5)));
		}
	}
}
