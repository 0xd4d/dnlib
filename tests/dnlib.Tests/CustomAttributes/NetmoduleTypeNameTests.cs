// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using Xunit;

namespace dnlib.Tests.CustomAttributes {
	/// <summary>
	/// The compilers write a type of the assembly without the assembly's name in a custom attribute, a security attribute and
	/// marshal info. If a netmodule is loaded without its manifest module, dnlib doesn't know the assembly: the name must
	/// still have no assembly after the netmodule is written again, or the runtime can't find the type.
	///
	/// It was written with an assembly called <c>&lt;&lt;&lt;CURRENT_ASSEMBLY&gt;&gt;&gt;</c>, <c>&lt;&lt;&lt;NULL&gt;&gt;&gt;</c> or
	/// <c>mscorlib</c> (a type of another module of the assembly).
	/// </summary>
	public class NetmoduleTypeNameTests {
		readonly ModuleDefUser module = new("Test.netmodule") { Kind = ModuleKind.NetModule };
		readonly TypeDefUser own, nested, ownEnum;

		public NetmoduleTypeNameTests() {
			own = new TypeDefUser("Ns", "Own", module.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public };
			module.Types.Add(own);
			nested = new TypeDefUser("", "Nested", module.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.NestedPublic };
			own.NestedTypes.Add(nested);
			ownEnum = new TypeDefUser("", "Enum", module.CorLibTypes.GetTypeRef("System", "Enum")) { Attributes = TypeAttributes.NestedPublic | TypeAttributes.Sealed };
			ownEnum.Fields.Add(new FieldDefUser("value__", new FieldSig(module.CorLibTypes.Int32), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName));
			own.NestedTypes.Add(ownEnum);
		}

		ModuleRefUser OtherModule => new(module, "Other.netmodule");

		// The types that the module itself or another module of its assembly has: the type and its reflection name
		List<(ITypeDefOrRef type, string name)> GetTypes() {
			var other = new TypeRefUser(module, "Ns", "Other", OtherModule);
			var current = new TypeRefUser(module, "Ns", "Own", AssemblyRef.CurrentAssembly);
			return [
				(own, "Ns.Own"),
				(nested, "Ns.Own+Nested"),
				(other, "Ns.Other"),
				(new TypeRefUser(module, "", "Nested", other), "Ns.Other+Nested"),
				(new TypeRefUser(module, "Ns", "Own", module), "Ns.Own"),
				(new TypeRefUser(module, "Ns", "Own", null), "Ns.Own"),
				(current, "Ns.Own"),
				(new TypeRefUser(module, "", "Nested", current), "Ns.Own+Nested"),
				(new TypeSpecUser(new SZArraySig(nested.ToTypeSig())), "Ns.Own+Nested[]"),
				(new TypeSpecUser(new GenericInstSig(new ClassSig(other), nested.ToTypeSig(), other.ToTypeSig())), "Ns.Other[Ns.Own+Nested,Ns.Other]"),
			];
		}

		[Fact]
		public void NameOfATypeWithoutAnAssemblyHasNoAssembly() {
			foreach (var (type, name) in GetTypes()) {
				Assert.Equal(name, FullNameFactory.AssemblyQualifiedName(type));
				Assert.Equal(name, type.AssemblyQualifiedName);
				if (type is not TypeSpec) {
					Assert.False(FullNameFactory.MustUseAssemblyName(module, type));
					Assert.False(FullNameFactory.MustUseAssemblyName(module, type, allowCorlib: false));
				}
			}
			// A type of an assembly has it, and a type that was removed from its module isn't in the assembly
			Assert.StartsWith("System.Object, mscorlib, ", FullNameFactory.AssemblyQualifiedName(module.CorLibTypes.Object), System.StringComparison.Ordinal);
			module.Types.Remove(own);
			Assert.Equal("Ns.Own, <<<NULL>>>", FullNameFactory.AssemblyQualifiedName(own));
		}

		static ModuleDefMD WriteAndRead(ModuleDef module, out string text) {
			var stream = new MemoryStream();
			// It throws if there's an error
			module.Write(stream);
			var image = stream.ToArray();
			text = Encoding.ASCII.GetString(image);
			return ModuleDefMD.Load(image);
		}

		[Fact]
		public void NamesInBlobsHaveNoAssembly() {
			var types = GetTypes();
			var systemType = new ClassSig(module.CorLibTypes.GetTypeRef("System", "Type"));
			var attributeType = new TypeRefUser(module, "", "Attribute", new TypeRefUser(module, "Ns", "Other", OtherModule));
			var typeConstructor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, systemType), attributeType);
			var objectConstructor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.Object), attributeType);
			foreach (var (type, _) in types)
				own.CustomAttributes.Add(new CustomAttribute(typeConstructor, new[] { new CAArgument(systemType, type.ToTypeSig()) }));
			own.CustomAttributes.Add(new CustomAttribute(objectConstructor, new[] { new CAArgument(module.CorLibTypes.Object, new CAArgument(new ValueTypeSig(ownEnum), 1)) }));
			foreach (var type in new ITypeDefOrRef[] { own, nested, attributeType }) {
				var security = new SecurityAttribute(type);
				security.NamedArguments.Add(new CANamedArgument(false, new ValueTypeSig(ownEnum), "Property", new CAArgument(new ValueTypeSig(ownEnum), 2)));
				var declSecurity = new DeclSecurityUser(SecurityAction.Demand, new[] { security });
				own.DeclSecurities.Add(declSecurity);
			}
			foreach (var (type, name) in types.Take(4)) {
				own.Fields.Add(new FieldDefUser("SafeArray" + name, new FieldSig(module.CorLibTypes.Object), FieldAttributes.Public | FieldAttributes.HasFieldMarshal) { MarshalType = new SafeArrayMarshalType(VariantType.Record, type) });
				own.Fields.Add(new FieldDefUser("Custom" + name, new FieldSig(module.CorLibTypes.Object), FieldAttributes.Public | FieldAttributes.HasFieldMarshal) { MarshalType = new CustomMarshalType("", "", type, "") });
			}

			using var first = WriteAndRead(module, out var firstText);
			// A module that was only read
			using var second = WriteAndRead(first, out var secondText);

			foreach (var text in new[] { firstText, secondText }) {
				Assert.DoesNotContain("<<<", text, System.StringComparison.Ordinal);
				Assert.DoesNotContain("Own, ", text, System.StringComparison.Ordinal);
				Assert.DoesNotContain("Other, ", text, System.StringComparison.Ordinal);
				Assert.DoesNotContain("Nested, ", text, System.StringComparison.Ordinal);
				Assert.DoesNotContain("Attribute, ", text, System.StringComparison.Ordinal);
			}
			foreach (var read in new[] { first, second }) {
				var readOwn = read.Find("Ns.Own", isReflectionName: true)!;
				Assert.Equal(types.Select(a => a.name), readOwn.CustomAttributes.Take(types.Count).Select(a => ((TypeSig)a.ConstructorArguments[0].Value!).AssemblyQualifiedName));
				var boxedEnum = (CAArgument)readOwn.CustomAttributes[types.Count].ConstructorArguments[0].Value!;
				Assert.Equal("Ns.Own/Enum", boxedEnum.Type!.FullName);
				Assert.Equal(1, boxedEnum.Value);
				Assert.Equal(new[] { "Ns.Own", "Ns.Own/Nested", "Ns.Other/Attribute" }, readOwn.DeclSecurities.Select(a => a.SecurityAttributes[0].TypeFullName));
				Assert.All(readOwn.DeclSecurities, a => Assert.Equal(2, a.SecurityAttributes[0].NamedArguments[0].Value));
				foreach (var (_, name) in types.Take(4)) {
					Assert.Equal(name, Assert.IsType<SafeArrayMarshalType>(readOwn.FindField("SafeArray" + name)!.MarshalType).UserDefinedSubType!.AssemblyQualifiedName);
					Assert.Equal(name, Assert.IsType<CustomMarshalType>(readOwn.FindField("Custom" + name)!.MarshalType).CustomMarshaler!.AssemblyQualifiedName);
				}
			}
		}

		// The assembly in the types that are read isn't a real assembly: it must not become an AssemblyRef
		[Fact]
		public void CurrentAssemblyIsNeverAnAssemblyRef() {
			var ownRef = new TypeRefUser(module, "", "Nested", new TypeRefUser(module, "Ns", "Own", AssemblyRef.CurrentAssembly));
			var otherRef = new TypeRefUser(module, "Ns", "Other", AssemblyRef.CurrentAssembly);
			var target = new ModuleDefUser("Target.dll");
			new AssemblyDefUser("Target").Modules.Add(target);

			var imported = Assert.IsType<TypeRef>(new Importer(target).Import(ownRef), exactMatch: false);
			Assert.Equal("Test.netmodule", Assert.IsType<ModuleRef>(imported.DeclaringType!.ResolutionScope, exactMatch: false).Name);
			Assert.Null(Assert.IsType<TypeRef>(new Importer(target).Import(otherRef), exactMatch: false).ResolutionScope);
			imported = Assert.IsType<TypeRef>(new Importer(module).Import(ownRef), exactMatch: false);
			Assert.Same(module, imported.DeclaringType!.ResolutionScope);
			Assert.Null(Assert.IsType<TypeRef>(new Importer(module).Import(otherRef), exactMatch: false).ResolutionScope);

			// Also if it isn't imported
			own.Fields.Add(new FieldDefUser("Field", new FieldSig(new ClassSig(otherRef)), FieldAttributes.Public));
			using var written = WriteAndRead(module, out var text);
			Assert.DoesNotContain("<<<", text, System.StringComparison.Ordinal);
			Assert.Equal("Ns.Other", written.Find("Ns.Own", isReflectionName: true)!.FindField("Field")!.FieldType.FullName);
		}

		// The core library can't be resolved here: the CLR searches it if no module of the assembly has the type, but its
		// primitive types can't be in the assembly
		[Fact]
		public void TypeThatTheNetmoduleDoesNotHaveIsNotAssumedToBeInTheCoreLibrary() {
			var systemType = new ClassSig(module.CorLibTypes.GetTypeRef("System", "Type"));
			var constructor = new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void, systemType), new TypeRefUser(module, "", "Attribute", OtherModule));

			AssemblyRef GetScope(string name) {
				var blob = new List<byte> { 1, 0, (byte)name.Length };
				blob.AddRange(Encoding.ASCII.GetBytes(name));
				blob.AddRange(new byte[] { 0, 0 });
				var attribute = CustomAttributeReader.Read(module, [.. blob], constructor);
				return (AssemblyRef)((TypeSig)attribute.ConstructorArguments[0].Value!).DefinitionAssembly!;
			}

			Assert.Same(AssemblyRef.CurrentAssembly, GetScope("Ns.Own"));
			Assert.Same(AssemblyRef.CurrentAssembly, GetScope("Ns.Other+Nested"));
			Assert.Equal("mscorlib", GetScope("System.String").Name);
		}
	}
}
