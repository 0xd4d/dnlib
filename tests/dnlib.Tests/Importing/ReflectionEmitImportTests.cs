// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using dnlib.DotNet;
using Xunit;
using RFieldAttributes = System.Reflection.FieldAttributes;
using RMethodAttributes = System.Reflection.MethodAttributes;
using RTypeAttributes = System.Reflection.TypeAttributes;

namespace dnlib.Tests.Importing {
	/// <summary>
	/// The types of System.Reflection.Emit (eg. <see cref="TypeBuilder"/>) are a <see cref="Type"/> but not the runtime's
	/// own class: many of their members throw. They can be imported and compared, before and after they're created.
	/// </summary>
	public class ReflectionEmitImportTests {
		sealed class DynamicTypes {
			public readonly ModuleBuilder Module;
			public readonly TypeBuilder Class, Nested, ValueType, Generic;
			public readonly EnumBuilder Enum;
			public readonly GenericTypeParameterBuilder TypeParameter, MethodParameter;
			public readonly MethodBuilder GenericMethod;

			public DynamicTypes() {
				Module = AssemblyBuilder.DefineDynamicAssembly(new System.Reflection.AssemblyName("Dynamic"), AssemblyBuilderAccess.Run).DefineDynamicModule("Dynamic");
				Class = Module.DefineType("Ns.Class", RTypeAttributes.Public);
				Nested = Class.DefineNestedType("Nested", RTypeAttributes.NestedPublic);
				ValueType = Module.DefineType("Ns.ValueType", RTypeAttributes.Public | RTypeAttributes.Sealed, typeof(ValueType));
				Enum = Module.DefineEnum("Ns.Enum", RTypeAttributes.Public, typeof(int));
				Generic = Module.DefineType("Ns.Generic`1", RTypeAttributes.Public);
				TypeParameter = Generic.DefineGenericParameters("T")[0];
				Generic.DefineField("Self", Generic.MakeGenericType(TypeParameter), RFieldAttributes.Public);
				GenericMethod = Class.DefineMethod("Method", RMethodAttributes.Public | RMethodAttributes.Static);
				MethodParameter = GenericMethod.DefineGenericParameters("U")[0];
				GenericMethod.SetReturnType(typeof(void));
				GenericMethod.SetParameters(MethodParameter);
				GenericMethod.GetILGenerator().Emit(OpCodes.Ret);
			}
		}

		static ModuleDefUser CreateModule() {
			var module = new ModuleDefUser("Test.dll", null, new AssemblyRefUser(typeof(object).Assembly.GetName()));
			new AssemblyDefUser("Test").Modules.Add(module);
			return module;
		}

		static void Check(string expected, ElementType elementType, Type type) {
			var importer = new Importer(CreateModule());
			var imported = importer.ImportAsTypeSig(type);

			Assert.Equal(expected, imported.FullName);
			Assert.Equal(elementType, imported.ElementType);
			Assert.Equal(expected, importer.Import(type).FullName);
			var comparer = new SigComparer();
			Assert.True(comparer.Equals(imported, type));
			Assert.True(comparer.Equals(imported.ToTypeDefOrRef(), type));
			Assert.False(comparer.Equals(importer.ImportAsTypeSig(typeof(Uri)), type));
			Assert.Equal(comparer.GetHashCode(imported), comparer.GetHashCode(type));
		}

		[Fact]
		public void TypesThatAreNotCreated() {
			var types = new DynamicTypes();

			Check("Ns.Class", ElementType.Class, types.Class);
			Check("Ns.Class/Nested", ElementType.Class, types.Nested);
			Check("Ns.ValueType", ElementType.ValueType, types.ValueType);
			Check("Ns.Enum", ElementType.ValueType, types.Enum);
			Check("Ns.Generic`1", ElementType.Class, types.Generic);
			Check("!0", ElementType.Var, types.TypeParameter);
			Check("!!0", ElementType.MVar, types.MethodParameter);
		}

		[Fact]
		public void TypesMadeOfTypesThatAreNotCreated() {
			var types = new DynamicTypes();

			Check("Ns.Class[]", ElementType.SZArray, types.Class.MakeArrayType());
			Check("Ns.Enum[0...,0...]", ElementType.Array, types.Enum.MakeArrayType(2));
			Check("Ns.ValueType*", ElementType.Ptr, types.ValueType.MakePointerType());
			Check("Ns.Class&", ElementType.ByRef, types.Class.MakeByRefType());
			Check("Ns.Generic`1<System.Int32>", ElementType.GenericInst, types.Generic.MakeGenericType(typeof(int)));
			Check("Ns.Generic`1<!0>", ElementType.GenericInst, types.Generic.MakeGenericType(types.TypeParameter));
			Check("System.Collections.Generic.List`1<Ns.Class>", ElementType.GenericInst, typeof(List<>).MakeGenericType(types.Class));
			Check("!!0[]", ElementType.SZArray, types.MethodParameter.MakeArrayType());
		}

#if NET
		// The assembly has no version until it's saved
		[Fact]
		public void TypeOfAPersistedAssembly() {
			var assembly = new PersistedAssemblyBuilder(new System.Reflection.AssemblyName("Persisted"), typeof(object).Assembly);
			var type = assembly.DefineDynamicModule("Persisted").DefineType("Ns.Class", RTypeAttributes.Public);

			Check("Ns.Class", ElementType.Class, type);
			var imported = new Importer(CreateModule()).Import(type)!;
			Assert.Equal(new Version(0, 0, 0, 0), imported.DefinitionAssembly!.Version);
			Assert.True(new SigComparer(SigComparerOptions.CompareAssemblyVersion).Equals(imported, type));
		}
#endif

		[Fact]
		public void CreatedTypes() {
			var types = new DynamicTypes();
			var createdClass = types.Class.CreateType()!;
			types.Nested.CreateType();
			var createdGeneric = types.Generic.CreateType()!;

			// The builder of a type that's created, and the created type
			Check("Ns.Class", ElementType.Class, types.Class);
			Check("Ns.Class", ElementType.Class, createdClass);
			Check("Ns.Class/Nested", ElementType.Class, createdClass.GetNestedType("Nested")!);
			Check("Ns.Generic`1<Ns.Class>", ElementType.GenericInst, createdGeneric.MakeGenericType(createdClass));

			var importer = new Importer(CreateModule());
			Assert.Equal("System.Void Ns.Class::Method<!!0>(!!0)", importer.ImportAsOperand(createdClass.GetMethod("Method"))!.FullName);
			var self = importer.Import(createdGeneric.MakeGenericType(typeof(int)).GetField("Self"))!;
			Assert.Equal("Ns.Generic`1<!0>", self.FieldSig!.Type.FullName);
			Assert.Equal("Ns.Generic`1<System.Int32>", self.DeclaringType!.FullName);
		}
	}
}
