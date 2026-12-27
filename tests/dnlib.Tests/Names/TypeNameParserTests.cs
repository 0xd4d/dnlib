// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Linq;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Names {
	/// <summary>
	/// <see cref="TypeNameParser"/> parses type names in the format of <see cref="Type.AssemblyQualifiedName"/>.
	/// Such names are stored as strings in metadata (eg. a <c>typeof()</c> argument of a custom attribute), so
	/// obfuscated files can have any string there. See also <see cref="ReflectionTypeNameTests"/>.
	/// </summary>
	public class TypeNameParserTests {
		static ModuleDefUser CreateModule() {
			var module = new ModuleDefUser("Test.dll");
			new AssemblyDefUser("Test").Modules.Add(module);
			return module;
		}

		static TypeSig? Parse(string name) => TypeNameParser.ParseAsTypeSigReflection(CreateModule(), name, null);

		static TypeRef ParseTypeRef(string name) {
			var type = TypeNameParser.ParseReflection(CreateModule(), name, null);
			return Assert.IsType<TypeRef>(type, exactMatch: false);
		}

		static AssemblyRef GetAssembly(TypeRef type) => Assert.IsType<AssemblyRef>(type.ResolutionScope, exactMatch: false);

		[Fact]
		public void NamespaceAndName() {
			var type = ParseTypeRef("My.Name.Space.MyType, MyAssembly");

			Assert.Equal("My.Name.Space", type.Namespace);
			Assert.Equal("MyType", type.Name);
			Assert.Equal("MyAssembly", GetAssembly(type).Name);
		}

		[Fact]
		public void TypeWithoutNamespace() {
			var type = ParseTypeRef("MyType, MyAssembly");

			Assert.Equal("", type.Namespace);
			Assert.Equal("MyType", type.Name);
		}

		[Fact]
		public void AssemblyNameAttributes() {
			var assembly = GetAssembly(ParseTypeRef("Ns.MyType, MyAssembly, Version=1.2.3.4, Culture=en-US, PublicKeyToken=0123456789abcdef"));

			Assert.Equal("MyAssembly", assembly.Name);
			Assert.Equal(new Version(1, 2, 3, 4), assembly.Version);
			Assert.Equal("en-US", assembly.Culture);
			Assert.Equal(new byte[] { 0x01, 0x23, 0x45, 0x67, 0x89, 0xAB, 0xCD, 0xEF }, assembly.PublicKeyOrToken?.Data);
		}

		[Fact]
		public void NeutralCultureAndNullPublicKeyToken() {
			var assembly = GetAssembly(ParseTypeRef("Ns.MyType, MyAssembly, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null"));

			Assert.Equal("", assembly.Culture);
			Assert.True(PublicKeyBase.IsNullOrEmpty2(assembly.PublicKeyOrToken));
		}

		// Fixed in this commit: an assembly name without a public key (token) was read as an empty public key with the
		// PublicKey flag. Its full name has "PublicKeyToken=null", which is read without the flag, so a type name in a
		// custom attribute changed when the module was written again.
		// Like the CLR (ns::FindSep()): if there are two dots, the type's name starts with the second one. The name of a
		// nested type can also start with a dot, but the CLR doesn't find a type that isn't nested by such a name.
		[Theory]
		[InlineData("A.B", "A", "B")]
		[InlineData("A..B", "A", ".B")]
		[InlineData("A...B", "A.", ".B")]
		[InlineData("A.B..C", "A.B", ".C")]
		[InlineData("..B", "", ".B")]
		[InlineData(".B", "", "B")]
		[InlineData("Outer+.B", "", ".B")]
		[InlineData("Outer+A..B", "A", ".B")]
		[InlineData("Outer+..B", "", ".B")]
		public void TheNamespaceEndsAtTheLastDotOrTheOneBeforeIt(string fullName, string expectedNamespace, string expectedName) {
			var type = ParseTypeRef(fullName + ", MyAssembly");

			Assert.Equal(expectedNamespace, type.Namespace);
			Assert.Equal(expectedName, type.Name);
		}

		// .NET Framework ignores a dot before the namespace. In .NET it's a part of the namespace, that type is preferred.
		// Fixed in this commit: the type that only .NET Framework finds wasn't found
		[Theory]
		[InlineData(".A.B", "A.B")]
		[InlineData(".A.B, Test", "A.B")]
		[InlineData(".A.B.C", "A.B.C")]
		[InlineData(".A.B+Nested", "A.B/Nested")]
		[InlineData(".A.Both", ".A.Both")]
		[InlineData(".A.Missing", null)]
		[InlineData("..A.B", null)]
		public void ADotBeforeTheNamespaceIsIgnoredIfThereIsNoSuchType(string name, string? expected) {
			var module = new ModuleDefUser("Test.dll");
			new AssemblyDefUser("Test", new Version(1, 0, 0, 0)).Modules.Add(module);
			TypeDefUser AddType(string ns, string typeName) {
				var type = new TypeDefUser(ns, typeName, module.CorLibTypes.Object.TypeDefOrRef);
				module.Types.Add(type);
				return type;
			}
			AddType("A", "B").NestedTypes.Add(new TypeDefUser("", "Nested"));
			AddType("A.B", "C");
			AddType("A", "Both");
			AddType(".A", "Both");

			var type = TypeNameParser.ParseReflection(module, name, null);

			if (expected is null) {
				var typeRef = Assert.IsType<TypeRef>(type, exactMatch: false);
				Assert.Equal(name, typeRef.FullName);
			}
			else
				Assert.Equal(expected, Assert.IsType<TypeDef>(type, exactMatch: false).FullName);
		}

		// A type can have a name that starts with a digit or '-' (obfuscators use such names). It's a generic argument if it
		// isn't a bound of an array. The attribute couldn't be read.
		[Theory]
		[InlineData("G`1[0]", new[] { "0" })]
		[InlineData("G`2[0,12]", new[] { "0", "12" })]
		[InlineData("G`2[ 0, X]", new[] { "0", "X" })]
		[InlineData("G`1[-]", new[] { "-" })]
		[InlineData("G`1[-1]", new[] { "-1" })]
		[InlineData("G`1[0a]", new[] { "0a" })]
		[InlineData("G`1[0.4]", new[] { "0.4" })]
		[InlineData("G`1[0.X]", new[] { "0.X" })]
		public void GenericArgumentThatStartsWithADigitIsNotAnArrayBound(string name, string[] expectedArguments) {
			var type = Assert.IsType<GenericInstSig>(Parse(name));

			Assert.Equal(expectedArguments, type.GenericArguments.Select(a => a.FullName));
		}

		// The CLR reads an empty culture if it's in quotes
		[Theory]
		[InlineData("Ns.MyType, MyAssembly, Culture=\"\"", true)]
		[InlineData("Ns.MyType, MyAssembly, Culture=''", true)]
		[InlineData("Ns.MyType, MyAssembly, Culture=", false)]
		public void EmptyCultureMustBeInQuotes(string name, bool isValid) {
			if (isValid)
				Assert.Equal("", GetAssembly(ParseTypeRef(name)).Culture);
			else
				Assert.Null(Parse(name));
		}

		// The CLR reads other empty values too if they're in quotes: no public key (token), and unknown keys are ignored
		[Theory]
		[InlineData("Ns.MyType, MyAssembly, Unknown=\"\"", true)]
		[InlineData("Ns.MyType, MyAssembly, PublicKeyToken=\"\"", true)]
		[InlineData("Ns.MyType, MyAssembly, PublicKey=''", true)]
		[InlineData("Ns.MyType, MyAssembly, Version=\"\"", false)]
		[InlineData("Ns.MyType, MyAssembly, Unknown=", false)]
		public void OtherEmptyValuesMustBeInQuotes(string name, bool isValid) {
			if (isValid)
				Assert.True(PublicKeyBase.IsNullOrEmpty2(GetAssembly(ParseTypeRef(name)).PublicKeyOrToken));
			else
				Assert.Null(Parse(name));
		}

		[Theory]
		[InlineData("Ns.MyType, MyAssembly, \"Version\"=1.2.3.4")]
		[InlineData("Ns.MyType, MyAssembly, 'version' = '1.2.3.4'")]
		public void AttributeKeyCanBeInQuotes(string name) =>
			Assert.Equal(new Version(1, 2, 3, 4), GetAssembly(ParseTypeRef(name)).Version);

		[Theory]
		[InlineData("Ns.MyType, MyAssembly")]
		[InlineData("Ns.MyType, MyAssembly, Version=1.2.3.4")]
		[InlineData("Ns.MyType, MyAssembly, Culture=neutral")]
		public void AssemblyNameWithoutPublicKeyHasNoPublicKeyFlag(string name) {
			var assembly = GetAssembly(ParseTypeRef(name));

			Assert.False(assembly.HasPublicKey);
			Assert.True(PublicKeyBase.IsNullOrEmpty2(Assert.IsType<PublicKeyToken>(assembly.PublicKeyOrToken)));

			var assembly2 = GetAssembly(ParseTypeRef("Ns.MyType, " + assembly.FullName));
			Assert.Equal(assembly.Attributes, assembly2.Attributes);
			Assert.Equal(assembly.FullName, assembly2.FullName);
		}

		// Fixed in this commit: a type name without an assembly name in a module whose assembly has no public key was
		// a reference to that assembly with an empty public key and the PublicKey flag
		[Fact]
		public void TypeNameWithoutAssemblyNameInUnsignedAssemblyHasNoPublicKeyFlag() {
			var assembly = GetAssembly(ParseTypeRef("Ns.MyType"));

			Assert.Equal("Test", assembly.Name);
			Assert.False(assembly.HasPublicKey);
			Assert.True(PublicKeyBase.IsNullOrEmpty2(Assert.IsType<PublicKeyToken>(assembly.PublicKeyOrToken)));

			var assembly2 = GetAssembly(ParseTypeRef("Ns.MyType, " + assembly.FullName));
			Assert.Equal(assembly.Attributes, assembly2.Attributes);
		}

		// White space after the '+' is part of the nested type's name, like in .NET 9 and later: "Ns.Outer+ Inner" is
		// the nested type " Inner". .NET Framework and .NET 8 and earlier skip it (the nested type "Inner").
		[Fact]
		public void WhiteSpaceAfterThePlusIsPartOfTheNestedTypesName() {
			var inner = ParseTypeRef("Ns.Outer+ Inner+  Innermost , MyAssembly");

			Assert.Equal("  Innermost ", inner.Name);
			Assert.Equal(" Inner", Assert.IsType<TypeRef>(inner.ResolutionScope, exactMatch: false).Name);
			Assert.Equal("MyAssembly", GetAssembly(TypeRef.GetNonNestedTypeRef(inner)!).Name);
		}

		[Fact]
		public void NestedTypes() {
			var innermost = ParseTypeRef("Ns.Outer+Inner+Innermost, MyAssembly");

			Assert.Equal("Innermost", innermost.Name);
			var inner = Assert.IsType<TypeRef>(innermost.ResolutionScope, exactMatch: false);
			Assert.Equal("Inner", inner.Name);
			var outer = Assert.IsType<TypeRef>(inner.ResolutionScope, exactMatch: false);
			Assert.Equal("Ns", outer.Namespace);
			Assert.Equal("Outer", outer.Name);
			Assert.Equal("MyAssembly", GetAssembly(outer).Name);
		}

		[Theory]
		[InlineData("Ns.T[], A", typeof(SZArraySig))]
		[InlineData("Ns.T[,], A", typeof(ArraySig))]
		[InlineData("Ns.T[*], A", typeof(ArraySig))]
		[InlineData("Ns.T*, A", typeof(PtrSig))]
		[InlineData("Ns.T&, A", typeof(ByRefSig))]
		public void ArraysPointersAndReferences(string name, Type expectedSigType) {
			var type = Parse(name);

			Assert.NotNull(type);
			Assert.IsType(expectedSigType, type);
			Assert.Equal("Ns.T", type.Next?.FullName);
		}

		[Fact]
		public void GenericInstanceWithAssemblyQualifiedArguments() {
			var type = Assert.IsType<GenericInstSig>(Parse("Ns.G`2[[Ns.A, AsmA],[Ns.B[], AsmB]], AsmG"));

			Assert.Equal("Ns.G`2", type.GenericType?.FullName);
			Assert.Equal(2, type.GenericArguments.Count);
			Assert.Equal("Ns.A", type.GenericArguments[0]?.FullName);
			Assert.Equal("AsmA", type.GenericArguments[0]?.DefinitionAssembly?.Name);
			Assert.Equal("Ns.B[]", type.GenericArguments[1]?.FullName);
			Assert.Equal("AsmB", type.GenericArguments[1]?.DefinitionAssembly?.Name);
			Assert.Equal("AsmG", type.GenericType?.DefinitionAssembly?.Name);
		}

		[Fact]
		public void EscapedCharsAreAPartOfTheName() {
			// These chars have a meaning in a type name, so they're escaped with '\' if they're in a name
			var type = ParseTypeRef(@"Ns.A\+B\,C\[D\]E\*F\&G\\H, MyAssembly");

			Assert.Equal(@"A+B,C[D]E*F&G\H", type.Name);
		}

		// Fixed in 0d09ff0c: the CLR's parser gets a null-terminated string
		[Fact]
		public void NameEndsAtTheFirstNullChar() {
			var type = ParseTypeRef("Ns.MyType\0xyz, Other");

			Assert.Equal("Ns", type.Namespace);
			Assert.Equal("MyType", type.Name);
		}

		// Fixed in d8a11f00: the CLR ignores attributes it doesn't know
		[Fact]
		public void AssemblyNameAttributeThatCanNotBeParsedIsIgnored() {
			var assembly = GetAssembly(ParseTypeRef("Ns.MyType, MyAssembly, Version=1.2.3.4, Publi*KeyToken=0123456789abcdef, Culture=fr"));

			Assert.Equal("MyAssembly", assembly.Name);
			Assert.Equal(new Version(1, 2, 3, 4), assembly.Version);
			Assert.Equal("fr", assembly.Culture);
			Assert.True(PublicKeyBase.IsNullOrEmpty2(assembly.PublicKeyOrToken));
		}

		[Fact]
		public void UnknownAssemblyNameAttributeIsIgnored() {
			var assembly = GetAssembly(ParseTypeRef("Ns.MyType, MyAssembly, Unknown=value, Version=1.2.3.4"));

			Assert.Equal(new Version(1, 2, 3, 4), assembly.Version);
		}

		// Fixed in b84dcd42: values were read like type names and ended at a space or '+'
		[Fact]
		public void AssemblyNameAttributeValueEndsAtTheNextComma() {
			var assembly = GetAssembly(ParseTypeRef("Ns.MyType, MyAssembly, Culture=a b+c, Version=1.2.3.4"));

			Assert.Equal("a b+c", assembly.Culture);
			Assert.Equal(new Version(1, 2, 3, 4), assembly.Version);
		}

		// Fixed in eac95c2e: ']' ended the assembly name everywhere
		[Fact]
		public void ClosingBracketIsAPartOfAnAssemblyNameThatIsNotInAGenericArgument() {
			var assembly = GetAssembly(ParseTypeRef("Ns.MyType, My]Assembly"));

			Assert.Equal("My]Assembly", assembly.Name);
		}

		[Fact]
		public void ClosingBracketEndsAnAssemblyNameInAGenericArgument() {
			var type = Assert.IsType<GenericInstSig>(Parse("Ns.G`1[[Ns.A, AsmA]], AsmG"));

			Assert.Equal("AsmA", type.GenericArguments[0]?.DefinitionAssembly?.Name);
		}

		// Fixed in 4f409c31: this created a generic instance without a generic type
		[Theory]
		[InlineData("Ns.G`1&[[Ns.A, AsmA]], AsmG")]
		[InlineData("Ns.G`1[][[Ns.A, AsmA]], AsmG")]
		[InlineData("Ns.G`1*[[Ns.A, AsmA]], AsmG")]
		public void GenericArgumentsThatDoNotFollowAGenericTypeAreInvalid(string name) =>
			Assert.Null(Parse(name));

		// Names that look wrong but are names: a space is a character of a name, and a name in brackets is a
		// generic argument that's in the same assembly
		[Fact]
		public void UnusualNamesThatAreValid() {
			Assert.Equal("Ns.T extra", Parse("Ns.T extra")!.FullName);
			var instance = Assert.IsType<GenericInstSig>(Parse("Ns.T[x]"));
			Assert.Equal("Ns.T<x>", instance.FullName);
			Assert.Equal("x", Assert.Single(instance.GenericArguments).TypeName);
		}

		[Theory]
		[InlineData("")]
		[InlineData(",")]
		[InlineData("Ns.T[")]
		[InlineData("Ns.G`1[[")]
		[InlineData("Ns.G`1[[Ns.A, AsmA")]
		[InlineData("+")]
		[InlineData("!")]
		[InlineData("!x")]
		[InlineData("!!")]
		[InlineData("!!x")]
		[InlineData("!99999999999")]
		[InlineData("!!4294967296")]
		[InlineData("Ns.T[*")]
		[InlineData("Ns.T[,")]
		[InlineData("Ns.T[1..")]
		[InlineData("Ns.T[1..2")]
		[InlineData("Ns.T[1...")]
		[InlineData("Ns.T[0..0x10]")]
		[InlineData("Ns.T[-2147483649..0]")]
		[InlineData("Ns.T[0..536870912]")]
		[InlineData("Ns.G`1[[Ns.A, AsmA]")]
		[InlineData("Ns.G`1[[Ns.A, AsmA],")]
		[InlineData("Ns.G`1[[Ns.A, AsmA],[")]
		[InlineData("Ns.G`1[Ns.A,")]
		[InlineData("Ns.T, ")]
		[InlineData("Ns.T,")]
		[InlineData("Ns.T+")]
		[InlineData("Ns.T&&x")]
		public void InvalidNameReturnsNull(string name) =>
			Assert.Null(Parse(name));

		[Fact]
		public void OrThrowMethodsThrowTypeNameParserException() {
			var module = CreateModule();

			Assert.Throws<TypeNameParserException>(() => TypeNameParser.ParseAsTypeSigReflectionOrThrow(module, "Ns.T[", null));
			Assert.Throws<TypeNameParserException>(() => TypeNameParser.ParseReflectionOrThrow(module, "Ns.T[", null));
		}

		// Fixed in a322e707: these chars weren't escaped, so the name couldn't be parsed again
		[Theory]
		[InlineData(@"My\Assembly", "")]
		[InlineData("MyAssembly", "a,b")]
		[InlineData("MyAssembly", "a=b")]
		[InlineData("MyAssembly", @"a\b")]
		[InlineData("My,Assembly", "")]
		[InlineData("My=Assembly", "")]
		public void AssemblyQualifiedNameWithSpecialCharsCanBeParsedAgain(string assemblyName, string culture) {
			var module = CreateModule();
			var assembly = new AssemblyRefUser(assemblyName, new Version(1, 2, 3, 4), null, culture);
			var type = new TypeRefUser(module, "Ns", "MyType", assembly);

			var parsed = Assert.IsType<TypeRef>(TypeNameParser.ParseReflection(module, type.AssemblyQualifiedName, null), exactMatch: false);

			var parsedAssembly = GetAssembly(parsed);
			Assert.Equal(assemblyName, parsedAssembly.Name);
			Assert.Equal(culture, parsedAssembly.Culture);
			Assert.Equal(new Version(1, 2, 3, 4), parsedAssembly.Version);
		}

		[Fact]
		public void TypeWithoutAssemblyIsFoundInTheModule() {
			var module = CreateModule();
			var typeDef = new TypeDefUser("Ns", "InModule", module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(typeDef);

			Assert.Same(typeDef, TypeNameParser.ParseReflection(module, "Ns.InModule", null));
		}

		// The CLR looks for such a type in the assembly that has the name, then in the core library. dnlib can
		// only tell that it's in the core library if it can load the core library. Here it can't (the module has
		// no assembly resolver), so the type is a reference to the module's own assembly.
		[Fact]
		public void TypeWithoutAssemblyThatIsNotFoundIsAReferenceToTheModulesAssembly() {
			var module = CreateModule();

			var type = Assert.IsType<TypeRef>(TypeNameParser.ParseReflection(module, "Ns.NotInModule", null), exactMatch: false);

			Assert.Equal("Test", GetAssembly(type).Name);
		}

		// The bounds of an array dimension: "lower..upper", or "lower..." if it has no size. The runtime's type
		// names don't have bounds (such an array is "T[*]" or "T[,]"), this is dnlib's own syntax.
		[Theory]
		[InlineData("Ns.T[0..4], A", 1, new[] { 0 }, new uint[] { 5 })]
		[InlineData("Ns.T[1..5,-2..2], A", 2, new[] { 1, -2 }, new uint[] { 5, 5 })]
		[InlineData("Ns.T[-5..-3], A", 1, new[] { -5 }, new uint[] { 3 })]
		[InlineData("Ns.T[3...], A", 1, new[] { 3 }, new uint[0])]
		[InlineData("Ns.T[-2147483648...], A", 1, new[] { int.MinValue }, new uint[0])]
		[InlineData("Ns.T[2147483647...], A", 1, new[] { int.MaxValue }, new uint[0])]
		[InlineData("Ns.T[0..536870910], A", 1, new[] { 0 }, new uint[] { 0x1FFFFFFF })]
		[InlineData("Ns.T[ 0 .. 9 , 1..1 ], A", 2, new[] { 0, 1 }, new uint[] { 10, 1 })]
		[InlineData("Ns.T[*,*], A", 2, new int[0], new uint[0])]
		public void ArrayBounds(string name, uint expectedRank, int[] expectedLowerBounds, uint[] expectedSizes) {
			var array = Assert.IsType<ArraySig>(Parse(name));

			Assert.Equal(expectedRank, array.Rank);
			Assert.Equal(expectedLowerBounds, array.LowerBounds);
			Assert.Equal(expectedSizes, array.Sizes);
			Assert.Equal("Ns.T", array.Next.FullName);
		}

		// Only 0-9 are the digits of a bound. Another Unicode digit is the first char of a generic argument's
		// name, like any other char that isn't ',', '*' or ']' (the runtime's parser reads it like that too).
		[Theory]
		[InlineData("Ns.T[\u0663]", "\u0663")]// Arabic-Indic digit 3
		[InlineData("Ns.T[\uFF13]", "\uFF13")]// Fullwidth digit 3
		[InlineData("Ns.T[\u0663..\u0665]", "\u0663..\u0665")]
		public void ADigitThatIsNotAnAsciiDigitIsNotAnArrayBound(string name, string expectedArgumentName) {
			var instance = Assert.IsType<GenericInstSig>(Parse(name));

			Assert.Equal("Ns.T", instance.GenericType.FullName);
			var argument = Assert.Single(instance.GenericArguments);
			Assert.Equal(expectedArgumentName, argument.FullName);
		}

		[Theory]
		[InlineData("Ns.T[5..4], A")]               // upper < lower
		[InlineData("Ns.T[0..99999999999], A")]     // too big for an integer
		[InlineData("Ns.T[0..4772186000], A")]      // too big for an integer, 477218704 after a 32-bit overflow
		[InlineData("Ns.T[0..4294967296], A")]      // uint.MaxValue + 1
		[InlineData("Ns.T[-2147483649..0], A")]     // int.MinValue - 1
		[InlineData("Ns.T[2147483648...], A")]      // int.MaxValue + 1
		[InlineData("Ns.T[0...4], A")]              // three dots and a size
		public void InvalidArrayBoundsReturnNull(string name) =>
			Assert.Null(Parse(name));

		[Fact]
		public void AssemblyNameWithAPublicKeyAndFlags() {
			var publicKey = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 };
			string publicKeyText = string.Concat(publicKey.Select(a => a.ToString("X2", CultureInfo.InvariantCulture)));

			var assembly = GetAssembly(ParseTypeRef($"Ns.T, Lib, Version=1.2.3.4, Culture=en-US, PublicKey={publicKeyText}, Retargetable=Yes, ContentType=WindowsRuntime"));

			Assert.Equal("Lib", assembly.Name);
			Assert.Equal(new Version(1, 2, 3, 4), assembly.Version);
			Assert.Equal("en-US", assembly.Culture);
			Assert.True(assembly.HasPublicKey);
			Assert.Equal(publicKey, Assert.IsType<PublicKey>(assembly.PublicKeyOrToken).Data);
			Assert.True(assembly.IsRetargetable);
			Assert.True(assembly.IsContentTypeWindowsRuntime);
		}

		[Fact]
		public void AssemblyNameWithANullPublicKeyAndFlagsThatAreOff() {
			var assembly = GetAssembly(ParseTypeRef("Ns.T, Lib, PublicKey=null, Retargetable=No, ContentType=Default"));

			Assert.True(assembly.HasPublicKey);
			Assert.True(PublicKeyBase.IsNullOrEmpty2(Assert.IsType<PublicKey>(assembly.PublicKeyOrToken)));
			Assert.False(assembly.IsRetargetable);
			Assert.True(assembly.IsContentTypeDefault);
		}

		sealed class FixedAssemblyFinder : IAssemblyRefFinder {
			public TypeRef? AskedFor;
			public AssemblyRef? FindAssemblyRef(TypeRef nonNestedTypeRef) {
				AskedFor = nonNestedTypeRef;
				return new AssemblyRefUser("FoundByTheHelper", new Version(7, 0, 0, 0));
			}
		}

		// The CLR finds the type forwarders of the assembly before the types of the core library.
		// Fixed in this commit: the type of the core library was found first
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void TypeNameWithoutAnAssemblyCanBeAForwardedType(bool isForwarded) {
			var created = new ModuleDefUser("Created.dll");
			new AssemblyDefUser("Created", new Version(1, 0, 0, 0)).Modules.Add(created);
			if (isForwarded)
				created.ExportedTypes.Add(new ExportedTypeUser(created, 0, "System", "DayOfWeek", TypeAttributes.Forwarder, new AssemblyRefUser("Other", new Version(1, 0, 0, 0))));

			var type = TypeNameParser.ParseReflection(created, "System.DayOfWeek", new CAAssemblyRefFinder(created))!;

			Assert.Equal(isForwarded ? "Created" : created.CorLibTypes.AssemblyRef.Name.String, type.DefinitionAssembly!.Name);
		}

		// A helper can say in which assembly a type without an assembly name is. It's asked for the
		// outermost type, and not if the name has an assembly.
		[Fact]
		public void HelperFindsTheAssemblyOfATypeWithoutAnAssemblyName() {
			var module = CreateModule();
			var finder = new FixedAssemblyFinder();

			var nested = Assert.IsType<TypeRef>(TypeNameParser.ParseReflection(module, "Ns.Outer+Nested", finder), exactMatch: false);

			Assert.Equal("Ns.Outer", finder.AskedFor!.FullName);
			Assert.Equal("FoundByTheHelper", nested.DefinitionAssembly!.Name);

			finder.AskedFor = null;
			var withAssembly = Assert.IsType<TypeRef>(TypeNameParser.ParseReflection(module, "Ns.Outer, Other", finder), exactMatch: false);
			Assert.Null(finder.AskedFor);
			Assert.Equal("Other", withAssembly.DefinitionAssembly!.Name);
		}

		sealed class ThrowingAssemblyFinder : IAssemblyRefFinder {
			public AssemblyRef? FindAssemblyRef(TypeRef nonNestedTypeRef) => throw new InvalidOperationException("The finder failed");
		}

		// An exception of the helper is the inner exception of a TypeNameParserException
		[Fact]
		public void ExceptionOfTheHelperIsATypeNameParserException() {
			var module = CreateModule();

			var exception = Assert.Throws<TypeNameParserException>(() => TypeNameParser.ParseReflectionOrThrow(module, "Ns.Type", new ThrowingAssemblyFinder()));

			Assert.Equal("The finder failed", Assert.IsType<InvalidOperationException>(exception.InnerException).Message);
			Assert.Null(TypeNameParser.ParseReflection(module, "Ns.Type", new ThrowingAssemblyFinder()));
		}

		// Generic arguments are parsed up to a depth of RecursionCounter.MAX_RECURSION_COUNT
		[Fact]
		public void TooDeeplyNestedGenericArgumentsAreInvalid() {
			static string Nest(int depth) => string.Concat(Enumerable.Repeat("Ns.G`1[", depth)) + "Ns.T" + new string(']', depth);

			Assert.IsType<GenericInstSig>(Parse(Nest(10)));
			Assert.Null(Parse(Nest(RecursionCounter.MAX_RECURSION_COUNT + 1)));
			var exception = Assert.Throws<TypeNameParserException>(() => TypeNameParser.ParseAsTypeSigReflectionOrThrow(CreateModule(), Nest(RecursionCounter.MAX_RECURSION_COUNT + 1), null));
			Assert.Equal("Stack overflow", exception.Message);
		}

		// A generic parameter (!0, !!0) in a name gets its owner from the context
		[Fact]
		public void ParseWithAGenericParameterContext() {
			var module = CreateModule();
			var type = new TypeDefUser("Ns", "Generic`1", module.CorLibTypes.Object.TypeDefOrRef);
			type.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			module.Types.Add(type);
			var context = new GenericParamContext(type);

			var list = Assert.IsType<GenericInstSig>(TypeNameParser.ParseAsTypeSigReflection(module, "Ns.List`1[[System.String, mscorlib]], A", null, context));
			Assert.Equal("Ns.List`1<System.String>", list.FullName);
			var asType = TypeNameParser.ParseReflectionOrThrow(module, "Ns.List`1[[System.String, mscorlib]], A", null, context);
			Assert.Equal("Ns.List`1<System.String>", Assert.IsType<TypeSpec>(asType, exactMatch: false).FullName);
			Assert.Equal("Ns.T[]", TypeNameParser.ParseAsTypeSigReflectionOrThrow(module, "Ns.T[], A", null, context).FullName);
		}

		// Not a real key: only the public key token is compared
		static readonly PublicKey TestKey = new(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(System.Linq.Enumerable.Range(0, 160), i => (byte)i)));

		static ModuleDefUser CreateModuleWithAType(Version assemblyVersion, bool strongName = false) {
			var module = new ModuleDefUser("Test.dll");
			new AssemblyDefUser("Test", assemblyVersion, strongName ? TestKey : null).Modules.Add(module);
			module.Types.Add(new TypeDefUser("Ns", "MyType", module.CorLibTypes.Object.TypeDefOrRef));
			return module;
		}

		// Fixed in this commit: a version number that isn't in the name (or is 65535) has no value, and the CLR
		// then accepts any number there and after it. Such a name of the module's own assembly was a reference
		// to another assembly, so a type of a module whose assembly version has a 65535 number wasn't the same
		// type any more when the module was written and read again.
		[Theory]
		[InlineData("1.2.3.4", "Ns.MyType, Test, Version=1.2.3.4")]
		[InlineData("1.2.3.4", "Ns.MyType, Test, Version=1.2.3")]
		[InlineData("1.2.3.4", "Ns.MyType, Test, Version=1.2")]
		[InlineData("1.2.3.4", "Ns.MyType, Test, Version=1.2.65535.4")]
		[InlineData("1.2.3.4", "Ns.MyType, Test")]
		[InlineData("1.2.65535.4", "Ns.MyType, Test, Version=1.2")]
		[InlineData("65535.2.3.4", "Ns.MyType, Test")]
		public void NameWithVersionNumbersWithoutAValueIsTheTypeOfTheModule(string assemblyVersion, string name) {
			var module = CreateModuleWithAType(Version.Parse(assemblyVersion));

			var type = TypeNameParser.ParseReflection(module, name, null);

			Assert.Same(module.Types[1], type);
		}

		// The CLR doesn't check the version of an assembly without a strong name: .NET Framework 4.8 finds the
		// type of the assembly itself with all these names (Type.GetType() in an assembly "Test" 1.2.3.4).
		// Changed in this commit: a name with another version was a reference to another assembly.
		[Theory]
		[InlineData("Ns.MyType, Test, Version=1.2.3.5")]
		[InlineData("Ns.MyType, Test, Version=1.3")]
		[InlineData("Ns.MyType, Test, Version=9.9.9.9, Culture=neutral, PublicKeyToken=null")]
		public void NameWithAnotherVersionIsTheTypeOfTheModuleIfItHasNoStrongName(string name) {
			var module = CreateModuleWithAType(new Version(1, 2, 3, 4));

			Assert.Same(module.Types[1], TypeNameParser.ParseReflection(module, name, null));
		}

		[Theory]
		[InlineData("Ns.MyType, Test, Version=1.2, Culture=de")]
		[InlineData("Ns.MyType, Test, Version=1.2.3.4, PublicKeyToken=0123456789abcdef")]
		[InlineData("Ns.MyType, Other")]
		public void NameOfAnotherAssemblyIsNotTheTypeOfTheModule(string name) {
			var module = CreateModuleWithAType(new Version(1, 2, 3, 4));

			Assert.IsType<TypeRef>(TypeNameParser.ParseReflection(module, name, null), exactMatch: false);
		}

		// The version of an assembly with a strong name is checked
		[Theory]
		[InlineData("1.2.3.4", true)]
		[InlineData("1.2", true)]
		[InlineData("1.2.3.5", false)]
		[InlineData("1.3", false)]
		public void NameWithAnotherVersionIsNotTheTypeOfTheModuleIfItHasAStrongName(string version, bool expectedIsTheType) {
			var module = CreateModuleWithAType(new Version(1, 2, 3, 4), strongName: true);

			var type = TypeNameParser.ParseReflection(module, $"Ns.MyType, Test, Version={version}, PublicKeyToken={TestKey.Token}", null);

			if (expectedIsTheType)
				Assert.Same(module.Types[1], type);
			else
				Assert.IsType<TypeRef>(type, exactMatch: false);
			// A name without a public key token is a partial name: like in the CLR, it's the assembly too if the version
			// is the assembly's. Fixed in this commit: it was a reference to another assembly.
			var partial = TypeNameParser.ParseReflection(module, $"Ns.MyType, Test, Version={version}", null);
			if (expectedIsTheType)
				Assert.Same(module.Types[1], partial);
			else
				Assert.IsType<TypeRef>(partial, exactMatch: false);
			Assert.Same(module.Types[1], TypeNameParser.ParseReflection(module, "Ns.MyType, Test", null));
			// "No public key token" isn't a partial name if the name has a version or a culture, but it is one
			// without them (.NET Framework finds the type with such a name)
			Assert.IsType<TypeRef>(TypeNameParser.ParseReflection(module, $"Ns.MyType, Test, Version={version}, PublicKeyToken=null", null), exactMatch: false);
			Assert.IsType<TypeRef>(TypeNameParser.ParseReflection(module, "Ns.MyType, Test, Culture=neutral, PublicKeyToken=null", null), exactMatch: false);
			Assert.IsType<TypeRef>(TypeNameParser.ParseReflection(module, "Ns.MyType, Test, PublicKey=null", null), exactMatch: false);
			Assert.IsType<TypeRef>(TypeNameParser.ParseReflection(module, "Ns.MyType, Test, PublicKeyToken=0123456789abcdef", null), exactMatch: false);
			Assert.Same(module.Types[1], TypeNameParser.ParseReflection(module, "Ns.MyType, Test, PublicKeyToken=null", null));
			Assert.Same(module.Types[1], TypeNameParser.ParseReflection(module, "Ns.MyType, Test, publickeytoken=NEUTRAL", null));
		}

		// Fixed in this commit: the full name of an assembly ends its version before the first number that is
		// 65535 (like AssemblyName.FullName), which can leave one number. Nothing can read that version, not
		// System.Reflection either, so the assembly in the name of a type has no version then: a type of such
		// an assembly was null when its name was read from a custom attribute that dnlib had written.
		[Theory]
		[InlineData("1.2.3.4", "Ns.MyType, Test, Version=1.2.3.4, Culture=neutral, PublicKeyToken=null")]
		[InlineData("1.2.3.65535", "Ns.MyType, Test, Version=1.2.3, Culture=neutral, PublicKeyToken=null")]
		[InlineData("1.2.65535.4", "Ns.MyType, Test, Version=1.2, Culture=neutral, PublicKeyToken=null")]
		[InlineData("1.65535.3.4", "Ns.MyType, Test, Culture=neutral, PublicKeyToken=null")]
		[InlineData("65535.2.3.4", "Ns.MyType, Test, Culture=neutral, PublicKeyToken=null")]
		public void AssemblyQualifiedNameOfATypeOfTheModuleIsReadBack(string assemblyVersion, string expectedName) {
			var module = CreateModuleWithAType(Version.Parse(assemblyVersion));

			string name = module.Types[1].AssemblyQualifiedName;

			Assert.Equal(expectedName, name);
			Assert.Same(module.Types[1], TypeNameParser.ParseReflection(module, name, null));
			// The name of the assembly itself is the one of System.Reflection
			if (assemblyVersion == "1.65535.3.4")
				Assert.Equal("Test, Version=1, Culture=neutral, PublicKeyToken=null", module.Assembly!.FullName);
		}

		// Fixed in this commit: every Unicode white space char was removed from the start and the end of the
		// name and of a value. System.Reflection only removes these four, and a name with another one (which
		// isn't written in quotes) couldn't be read back.
		[Theory]
		[InlineData(" ", true)]
		[InlineData("\t", true)]
		[InlineData("\r", true)]
		[InlineData("\n", true)]
		[InlineData("\f", false)]
		[InlineData("\v", false)]
		[InlineData("\u00A0", false)]
		[InlineData("\u2028", false)]
		public void OnlyFourCharsAreWhiteSpaceInAnAssemblyName(string whiteSpace, bool isRemoved) {
			var assembly = GetAssembly(ParseTypeRef($"Ns.MyType,{whiteSpace}My{whiteSpace}, Culture={whiteSpace}de{whiteSpace}"));

			string kept = isRemoved ? "" : whiteSpace;
			Assert.Equal(kept + "My" + kept, assembly.Name);
			Assert.Equal(kept + "de" + kept, assembly.Culture);

			var readBack = GetAssembly(ParseTypeRef("Ns.MyType, " + assembly.FullName));
			Assert.Equal(assembly.Name, readBack.Name);
			Assert.Equal(assembly.Culture, readBack.Culture);
		}

		// The old names of the OrThrow methods still work
		[Fact]
		public void TheObsoleteThrowMethodsAreTheOrThrowMethods() {
			var module = CreateModule();
#pragma warning disable CS0618 // Obsolete
			Assert.Equal("System.String", TypeNameParser.ParseReflectionThrow(module, "System.String", null).FullName);
			Assert.Equal("System.String", TypeNameParser.ParseReflectionThrow(module, "System.String", null, new GenericParamContext()).FullName);
			Assert.Equal("System.String[]", TypeNameParser.ParseAsTypeSigReflectionThrow(module, "System.String[]", null).FullName);
			Assert.Equal("System.String[]", TypeNameParser.ParseAsTypeSigReflectionThrow(module, "System.String[]", null, new GenericParamContext()).FullName);
			Assert.ThrowsAny<Exception>(() => TypeNameParser.ParseReflectionThrow(module, "[", null));
			var typeDef = new TypeDefUser("Ns", "Type", module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(typeDef);
			// A reference to a type of its own module, resolved with the module's context
			module.Context = ModuleDef.CreateModuleContext();
			var typeRef = new TypeRefUser(module, "Ns", "Type", module);
			Assert.Same(typeDef, typeRef.ResolveThrow());
			Assert.Same(typeDef, typeRef.ResolveThrow(module));
#pragma warning restore CS0618
		}

		// A name can start with a generic parameter of the context (!0 of the type, !!0 of the method), followed
		// by array, pointer and reference chars. An assembly name after it is ignored.
		[Fact]
		public void NameThatStartsWithAGenericParameter() {
			var module = CreateModule();
			var type = new TypeDefUser("Ns", "Generic`1", module.CorLibTypes.Object.TypeDefOrRef);
			type.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			module.Types.Add(type);
			var context = new GenericParamContext(type);

			var array = Assert.IsType<SZArraySig>(TypeNameParser.ParseAsTypeSigReflectionOrThrow(module, "!0[]", null, context));
			var var = Assert.IsType<GenericVar>(array.Next);
			Assert.Equal(0U, var.Number);
			Assert.Same(type, var.OwnerType);
			var byRef = Assert.IsType<ByRefSig>(TypeNameParser.ParseAsTypeSigReflectionOrThrow(module, "!!1*&, A", null, context));
			Assert.Equal(1U, Assert.IsType<GenericMVar>(Assert.IsType<PtrSig>(byRef.Next).Next).Number);
		}

		// A ']' in the attributes of an assembly name that isn't in a generic argument is ignored
		[Fact]
		public void ClosingBracketBetweenTheAttributesOfAnAssemblyNameIsIgnored() {
			var module = CreateModule();
			var typeRef = Assert.IsType<TypeRef>(TypeNameParser.ParseReflectionOrThrow(module, "Ns.Type, Asm, ], Version=1.2.3.4", null), exactMatch: false);

			var asmRef = Assert.IsType<AssemblyRef>(typeRef.ResolutionScope, exactMatch: false);
			Assert.Equal("Asm", asmRef.Name);
			Assert.Equal(new Version(1, 2, 3, 4), asmRef.Version);
		}

		// Found by mutation testing: these cases weren't tested

		// An array dimension with a negative upper bound: upper >= lower, and the size is checked
		[Theory]
		[InlineData("Ns.T[-5..-5], A", true)]
		[InlineData("Ns.T[-2147483648..-1], A", false)]             // 0x80000000 elements
		[InlineData("Ns.T[-536870911..-1], A", true)]               // 0x1FFFFFFF elements
		[InlineData("Ns.T[-536870912..-1], A", false)]
		[InlineData("Ns.T[-2147483649...], A", false)]              // int.MinValue - 1 without a size
		public void ArrayDimensionWithANegativeUpperBound(string name, bool isValid) {
			var sig = Parse(name);
			if (!isValid) {
				Assert.Null(sig);
				return;
			}
			var array = Assert.IsType<ArraySig>(sig);
			Assert.True(array.LowerBounds[0] <= 0);
		}

		// The number of a generic parameter is a 32-bit unsigned integer
		[Theory]
		[InlineData("!4294967295", 4294967295U)]
		[InlineData("!!4294967295", 4294967295U)]
		[InlineData("!4294967296", null)]
		[InlineData("!42949672950", null)]
		public void GenericParameterNumber(string name, uint? number) {
			var sig = Parse(name);
			if (number is null)
				Assert.Null(sig);
			else
				Assert.Equal(number.Value, Assert.IsType<GenericSig>(sig, exactMatch: false).Number);
		}

		// A null name is an empty name (an error), not a name
		[Fact]
		public void NullNameIsAnError() {
			Assert.Null(TypeNameParser.ParseReflection(CreateModule(), null!, null));
			Assert.Null(Parse(null!));
			Assert.Throws<TypeNameParserException>(() => TypeNameParser.ParseReflectionOrThrow(CreateModule(), null!, null));
		}

		// White space inside a name is part of the name
		[Fact]
		public void NameWithWhiteSpace() {
			var type = ParseTypeRef("My Ns.My Type, A");
			Assert.Equal("My Ns", type.Namespace);
			Assert.Equal("My Type", type.Name);
		}

		// The CLR's type names (custom attributes, marshal blobs, ...) have no generic parameters ("!0" is a type's name)
		// and end at the first null char (so a name that starts with one is empty)
		[Theory]
		[InlineData("!0", "!0")]
		[InlineData("!!0", "!!0")]
		[InlineData("Ns.T\0xyz", "Ns.T")]
		[InlineData("\0Ns.T", null)]
		public void CustomMarshalerTypeName(string name, string? expected) {
			var module = CreateModule();
			var blob = new byte[] { (byte)NativeType.CustomMarshaler, 0, 0, (byte)name.Length }.Concat(System.Text.Encoding.UTF8.GetBytes(name)).Concat(new byte[] { 0 }).ToArray();
			var marshalType = Assert.IsType<CustomMarshalType>(MarshalBlobReader.Read(module, blob));
			if (expected is null)
				Assert.Null(marshalType.CustomMarshaler);
			else
				Assert.Equal(expected, Assert.IsType<TypeRefUser>(marshalType.CustomMarshaler).FullName);
		}

		// A type of another module of the assembly isn't a type of this module: it's a TypeRef
		[Fact]
		public void TypeOfAnotherModuleOfTheAssemblyIsATypeRef() {
			var module = CreateModule();
			var other = new ModuleDefUser("Other.netmodule");
			module.Assembly!.Modules.Add(other);
			other.Types.Add(new TypeDefUser("Ns", "InOther", other.CorLibTypes.Object.TypeDefOrRef));
			module.Types.Add(new TypeDefUser("Ns", "InThis", module.CorLibTypes.Object.TypeDefOrRef));

			var inOther = Assert.IsType<ClassSig>(TypeNameParser.ParseAsTypeSigReflection(module, "Ns.InOther", null));
			Assert.IsType<TypeRefUser>(inOther.TypeDefOrRef);
			var inThis = Assert.IsType<ClassSig>(TypeNameParser.ParseAsTypeSigReflection(module, "Ns.InThis", null));
			Assert.IsType<TypeDefUser>(inThis.TypeDefOrRef);
		}

		// A TypeRef of a value type in another assembly is a ValueTypeSig
		[Fact]
		public void ValueTypeInAnotherAssembly() {
			var context = new ModuleContext();
			var resolver = new AssemblyResolver(context);
			context.AssemblyResolver = resolver;
			context.Resolver = new Resolver(resolver);
			var otherModule = new ModuleDefUser("Other.dll") { Context = context };
			new AssemblyDefUser("Other").Modules.Add(otherModule);
			var valueType = new TypeRefUser(otherModule, "System", "ValueType", otherModule.CorLibTypes.AssemblyRef);
			otherModule.Types.Add(new TypeDefUser("Ns", "Struct", valueType) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed });
			otherModule.Types.Add(new TypeDefUser("Ns", "Class", otherModule.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public });
			resolver.AddToCache(otherModule);
			var module = new ModuleDefUser("Test.dll") { Context = context };
			new AssemblyDefUser("Test").Modules.Add(module);

			var structSig = TypeNameParser.ParseAsTypeSigReflection(module, "Ns.Struct, Other", null);
			Assert.IsType<TypeRefUser>(Assert.IsType<ValueTypeSig>(structSig).TypeDefOrRef);
			Assert.IsType<ClassSig>(TypeNameParser.ParseAsTypeSigReflection(module, "Ns.Class, Other", null));
		}

		// The recursion counter counts nested types, not the types that were read before: a generic type can have
		// more generic arguments than the recursion limit
		[Fact]
		public void ManyGenericArguments() {
			const int count = 150;
			var name = "Ns.G`" + count + "[" + string.Join(",", Enumerable.Repeat("[Ns.A, A]", count)) + "], A";
			var sig = Assert.IsType<GenericInstSig>(Parse(name));
			Assert.Equal(count, sig.GenericArguments.Count);
		}

		// Generic arguments after a corlib type (a CorLibTypeSig): its reflection name is parsed like the one of
		// any other type, eg. System.Object<System.Int32> in a TypeSpec. Without the corlib's name it's a TypeRef
		// to a type of this assembly, which always worked.
		// Fixed in this commit: the parser returned null if the corlib's name was there.
		[Fact]
		public void GenericArgumentsOfACorLibType() {
			var module = CreateModule();
			var corLib = module.CorLibTypes;
			var objectOfInt32 = new GenericInstSig(new ClassSig(corLib.Object.TypeDefOrRef), corLib.Int32);
			var int32OfString = new GenericInstSig(new ValueTypeSig(corLib.Int32.TypeDefOrRef), corLib.String);
			var holder = new GenericInstSig(new ClassSig(new TypeRefUser(module, "Ns", "G`2")), corLib.String, objectOfInt32);

			foreach (var sig in new TypeSig[] { objectOfInt32, int32OfString, holder }) {
				var parsed = TypeNameParser.ParseAsTypeSigReflection(module, sig.AssemblyQualifiedName, null);
				Assert.NotNull(parsed);
				Assert.Equal(sig.FullName, parsed.FullName);
				Assert.True(new SigComparer().Equals(sig, parsed));
			}
			var parsedObject = Assert.IsType<GenericInstSig>(TypeNameParser.ParseAsTypeSigReflection(module, objectOfInt32.AssemblyQualifiedName, null));
			Assert.IsType<ClassSig>(parsedObject.GenericType);
			var parsedInt32 = Assert.IsType<GenericInstSig>(TypeNameParser.ParseAsTypeSigReflection(module, int32OfString.AssemblyQualifiedName, null));
			Assert.IsType<ValueTypeSig>(parsedInt32.GenericType);
		}

		// The upper bound was calculated with 32 bits: it was an OverflowException in a checked build, and a negative number in a
		// release build if it's more than int.MaxValue
		[Theory]
		[InlineData("System.Int32[0..1,2147483646..2147483647]")]
		[InlineData("System.Int32[0..1,2147483647..2147483648]")]
		[InlineData("System.Int32[0..1,-2147483647..-2147483646]")]
		public void ArrayWithABigUpperBound(string name) {
			var parsed = Assert.IsType<ArraySig>(Parse(name));
			Assert.Equal(new uint[] { 2, 2 }, parsed.Sizes);
			Assert.Equal(name, parsed.FullName);
		}
	}
}
