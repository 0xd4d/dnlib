// dnlib: See LICENSE.txt for more info

using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// <see cref="TypeDef"/>, <see cref="ModuleDef"/> and <see cref="AssemblyDef"/> can be subclassed outside
	/// dnlib. A subclass that doesn't override the protected <c>Initialize*()</c> and <c>Get*_NoLock()</c>
	/// methods gets empty lists that can be changed, and no base type.
	/// </summary>
	public class MinimalSubclassTests {
		sealed class MinimalTypeDef : TypeDef {
			public void CallResetBaseType() => ResetBaseType();
		}

		sealed class MinimalModuleDef : ModuleDef {
			public static bool CallIsGreaterAssemblyRefVersion(AssemblyRef? found, AssemblyRef newOne) => IsGreaterAssemblyRefVersion(found, newOne);
		}

		sealed class MinimalAssemblyDef : AssemblyDef {
		}

		[Fact]
		public void TypeDefSubclassHasEmptyListsAndNoBaseType() {
			var type = new MinimalTypeDef();

			Assert.Null(type.BaseType);
			Assert.Empty(type.Fields);
			Assert.Empty(type.Methods);
			Assert.Empty(type.GenericParameters);
			Assert.Empty(type.NestedTypes);
			Assert.Empty(type.Events);
			Assert.Empty(type.Properties);

			// The lists can be changed and the added members get the type as their declaring type
			var field = new FieldDefUser("Field");
			type.Fields.Add(field);
			var nested = new TypeDefUser("Nested");
			type.NestedTypes.Add(nested);
			Assert.Same(type, field.DeclaringType);
			Assert.Same(type, nested.DeclaringType);
		}

		// ResetBaseType() makes the next read of BaseType get it again from GetBaseType_NoLock()
		[Fact]
		public void ResetBaseTypeGetsTheBaseTypeAgain() {
			var type = new MinimalTypeDef();
			type.BaseType = new TypeRefUser(null, "System", "Object");
			Assert.NotNull(type.BaseType);

			type.CallResetBaseType();

			Assert.Null(type.BaseType);
		}

		[Fact]
		public void ModuleDefAndAssemblyDefSubclassesHaveEmptyLists() {
			var module = new MinimalModuleDef();
			var assembly = new MinimalAssemblyDef();

			Assert.Empty(module.Types);
			Assert.Empty(module.ExportedTypes);
			Assert.Empty(module.Resources);
			Assert.Empty(assembly.Modules);

			// The lists can be changed
			var type = new TypeDefUser("Ns", "Type");
			module.Types.Add(type);
			assembly.Modules.Add(module);
			Assert.Same(module, type.Module);
			Assert.Same(assembly, module.Assembly);
		}

		// The helper for subclasses that pick the newest of several AssemblyRefs: any reference is newer than none
		[Fact]
		public void AnyAssemblyRefIsGreaterThanNone() {
			var version1 = new AssemblyRefUser("A", new System.Version(1, 0, 0, 0));
			var version2 = new AssemblyRefUser("A", new System.Version(2, 0, 0, 0));

			Assert.True(MinimalModuleDef.CallIsGreaterAssemblyRefVersion(null, version1));
			Assert.True(MinimalModuleDef.CallIsGreaterAssemblyRefVersion(version1, version2));
			Assert.False(MinimalModuleDef.CallIsGreaterAssemblyRefVersion(version2, version1));
		}
	}
}
