// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The parent of a <see cref="MemberRef"/> (<see cref="MemberRef.Class"/>) is a type, a method of the module
	/// (a call of a method with a variable number of arguments) or a ModuleRef (a global method or field of
	/// another module of the assembly). <see cref="MemberRef.DeclaringType"/> and the names must work for all.
	/// </summary>
	public class MemberRefParentTests {
		readonly ModuleDefUser module = new ModuleDefUser("Asm.dll");
		readonly ModuleDefUser otherModule = new ModuleDefUser("other.netmodule");
		readonly MethodSig signature;

		public MemberRefParentTests() {
			var assembly = new AssemblyDefUser("Asm", new Version(1, 0, 0, 0));
			assembly.Modules.Add(module);
			assembly.Modules.Add(otherModule);
			signature = MethodSig.CreateStatic(module.CorLibTypes.Void);
		}

		[Fact]
		public void ParentIsAType() {
			var type = new TypeRefUser(module, "Ns", "Type", module);
			var method = new MemberRefUser(module, "Method", signature, type);

			Assert.Same(type, method.DeclaringType);
			Assert.Equal("System.Void Ns.Type::Method()", method.FullName);
		}

		[Fact]
		public void ParentIsAMethod() {
			var type = new TypeDefUser("Ns", "Type", module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(type);
			var definition = new MethodDefUser("Method", signature, MethodAttributes.Static);
			type.Methods.Add(definition);
			var method = new MemberRefUser(module, "Method", signature, definition);

			Assert.Same(type, method.DeclaringType);
			Assert.Equal("System.Void Ns.Type::Method()", method.FullName);
			// A method that isn't in a type yet
			var inNoType = new MemberRefUser(module, "Method", signature, new MethodDefUser("Method", signature));
			Assert.Null(inNoType.DeclaringType);
		}

		// The declaring type is a reference to the global type of the module that the ModuleRef names
		[Theory]
		[InlineData("Asm.dll")]
		[InlineData("other.netmodule")]
		[InlineData("missing.netmodule")]
		public void ParentIsAModuleRef(string moduleName) {
			var moduleRef = new ModuleRefUser(module, moduleName);
			var method = new MemberRefUser(module, "Global", signature, moduleRef);
			var field = new MemberRefUser(module, "GlobalField", new FieldSig(module.CorLibTypes.Int32), moduleRef);

			var declaringType = Assert.IsType<TypeRef>(method.DeclaringType, exactMatch: false);

			Assert.Equal("<Module>", declaringType.Name);
			Assert.Same(moduleRef, declaringType.ResolutionScope);
			// The full name has the name of the module
			Assert.Equal($"System.Void [module:{moduleName}]<Module>::Global()", method.FullName);
			Assert.Equal($"System.Int32 [module:{moduleName}]<Module>::GlobalField", field.FullName);
			Assert.True(method.IsMethodRef && field.IsFieldRef);
		}

		// The global type of a module can have another name than <Module>: it's the module's first type
		[Fact]
		public void GlobalTypeOfTheReferencedModuleHasItsRealName() {
			otherModule.GlobalType!.Name = "Renamed";
			var method = new MemberRefUser(module, "Global", signature, new ModuleRefUser(module, "other.netmodule"));

			Assert.Equal("Renamed", method.DeclaringType!.Name);
			// The name in FullName is always <Module>
			Assert.Equal("System.Void [module:other.netmodule]<Module>::Global()", method.FullName);
		}

		[Fact]
		public void NoParent() {
			var method = new MemberRefUser(module, "Method", signature);

			Assert.Null(method.DeclaringType);
			Assert.Equal("System.Void Method()", method.FullName);
			Assert.Throws<NullValueException>(() => method.DeclaringTypeOrThrow);
		}

		// The name of the declaring type and the assembly it's defined in, for every kind of parent
		[Fact]
		public void DeclaringTypeNameAndAssemblyOfEveryKindOfParent() {
			var type = new TypeDefUser("Ns", "Type", module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(type);
			var definition = new MethodDefUser("Method", signature, MethodAttributes.Static);
			type.Methods.Add(definition);
			var ofMethod = new MemberRefUser(module, "Method", signature, definition);
			var ofModuleRef = new MemberRefUser(module, "Global", signature, new ModuleRefUser(module, "other.netmodule"));
			var ofType = new MemberRefUser(module, "Method", signature, new TypeRefUser(module, "Ns", "Type", new AssemblyRefUser("Other")));
			var noParent = new MemberRefUser(module, "Method", signature);

			Assert.Equal("Type", ofMethod.GetDeclaringTypeName());
			Assert.Equal("<Module>", ofModuleRef.GetDeclaringTypeName());
			Assert.Equal("Type", ofType.GetDeclaringTypeName());
			Assert.Null(noParent.GetDeclaringTypeName());
			Assert.Equal("Ns.Type", ofMethod.GetDeclaringTypeFullName());
			Assert.Null(noParent.GetDeclaringTypeFullName());
			Assert.Equal("Asm", ofMethod.GetDefinitionAssembly()!.Name);
			Assert.Equal("Asm", ofModuleRef.GetDefinitionAssembly()!.Name);
			Assert.Equal("Other", ofType.GetDefinitionAssembly()!.Name);
			Assert.Null(noParent.GetDefinitionAssembly());
		}

		// A reference that isn't in a module, or whose module has no assembly or no module with that name, has the
		// global type <Module> of the module that the ModuleRef names
		[Fact]
		public void TheGlobalTypeOfAModuleThatIsNotFoundIsModule() {
			var noAssembly = new ModuleDefUser("NoAssembly.dll");
			var inNoModule = new MemberRefUser(null, "Global", signature, new ModuleRefUser(null, "other.netmodule"));
			var inModuleWithoutAssembly = new MemberRefUser(noAssembly, "Global", signature, new ModuleRefUser(noAssembly, "other.netmodule"));
			var otherWithoutGlobalType = new ModuleDefUser("empty.netmodule");
			module.Assembly!.Modules.Add(otherWithoutGlobalType);
			otherWithoutGlobalType.Types.Clear();
			var inModuleWithoutGlobalType = new MemberRefUser(module, "Global", signature, new ModuleRefUser(module, "empty.netmodule"));

			Assert.Equal("<Module>", inNoModule.DeclaringType!.Name);
			Assert.Equal("<Module>", inModuleWithoutAssembly.DeclaringType!.Name);
			Assert.Equal("<Module>", inModuleWithoutGlobalType.DeclaringType!.Name);
		}

		// A field reference without a parent, and a reference without a signature: it's a method reference with
		// an invalid signature, which has no name. Setting its return type makes the signature valid.
		[Fact]
		public void FieldWithoutAParentAndMemberWithoutASignature() {
			var field = new MemberRefUser(module, "Field", new FieldSig(module.CorLibTypes.Int32));
			var noSignature = new MemberRefUser(module, "Member");

			Assert.Null(field.DeclaringType);
			Assert.Equal("System.Int32 Field", field.FullName);
			Assert.True(noSignature.IsMethodRef);
			Assert.True(noSignature.Signature.IsInvalid);
			Assert.Equal("<<<NULL>>>", noSignature.FullName);
			noSignature.ReturnType = module.CorLibTypes.Int32;
			Assert.Same(module.CorLibTypes.Int32, noSignature.ReturnType);
			Assert.False(noSignature.Signature.IsInvalid);
			Assert.Equal("System.Int32 Member()", noSignature.FullName);
		}

		// The return type of a method reference is the one of its signature
		[Fact]
		public void ReturnTypeIsTheReturnTypeOfTheSignature() {
			var method = new MemberRefUser(module, "Method", MethodSig.CreateStatic(module.CorLibTypes.Void));

			method.ReturnType = module.CorLibTypes.Int32;

			Assert.Same(module.CorLibTypes.Int32, method.MethodSig!.RetType);
			Assert.Same(module.CorLibTypes.Int32, method.ReturnType);
		}

		// A reference without a module has nothing to resolve it with; one that isn't found throws with OrThrow
		[Fact]
		public void ReferenceWithoutAModuleOrADefinitionDoesNotResolve() {
			var type = new TypeRefUser(module, "Ns", "Missing", module);
			var withoutModule = new MemberRefUser(null, "Method", signature, type);
			var missing = new MemberRefUser(module, "Method", signature, type);

			Assert.Null(withoutModule.Resolve());
			Assert.Null(missing.Resolve());
			Assert.Throws<MemberRefResolveException>(() => missing.ResolveOrThrow());
		}
	}
}
