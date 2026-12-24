// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.Threading;
using dnlib.DotNet;
using dnlib.Utils;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// A <see cref="TypeDef"/> subclass gives its values to the base class when they're needed the first time: it
	/// overrides the protected <c>Get*_NoLock()</c> methods (module, base type, declaring type) and the
	/// <c>Initialize*()</c> methods that create the lists.
	/// </summary>
	public class TypeDefSubclassHookTests {
		// Every Get*_NoLock() call returns a new object, so a second call is noticed
		sealed class LazyTypeDef : TypeDef {
			readonly bool isNested;

			public LazyTypeDef(bool isNested) => this.isNested = isNested;

			protected override ModuleDef? GetModule2_NoLock() => new ModuleDefUser("Lazy.dll");
			protected override ITypeDefOrRef? GetBaseType_NoLock() => new TypeRefUser(null, "System", "Object");
			protected override TypeDef? GetDeclaringType2_NoLock() => isNested ? new TypeDefUser("Outer") : null;

			protected override void InitializeDeclSecurities() =>
				Interlocked.CompareExchange(ref declSecurities, new List<DeclSecurity> { new DeclSecurityUser() }, null);

			protected override void InitializeCustomAttributes() {
				var attributes = new CustomAttributeCollection();
				attributes.Add(new CustomAttribute(null));
				Interlocked.CompareExchange(ref customAttributes, attributes, null);
			}

			protected override void InitializeGenericParameters() {
				var parameters = new LazyList<GenericParam>(this);
				parameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
				Interlocked.CompareExchange(ref genericParameters, parameters, null);
			}
		}

		// Overrides nothing
		sealed class BareTypeDef : TypeDef {
		}

		// Found by mutation testing: the module and the base type are read once from the subclass and then kept
		[Fact]
		public void ModuleAndBaseTypeAreReadOnce() {
			var type = new LazyTypeDef(isNested: false);

			var module = type.Module;
			Assert.NotNull(module);
			Assert.Same(module, type.Module);

			var baseType = type.BaseType;
			Assert.NotNull(baseType);
			Assert.Same(baseType, type.BaseType);
		}

		// Found by mutation testing: DeclaringType2 reads the declaring type from the subclass if nothing else
		// (eg. DeclaringType) has read it yet, and it's read once
		[Fact]
		public void DeclaringType2ReadsTheDeclaringTypeOnce() {
			var type = new LazyTypeDef(isNested: true);

			var declaringType = type.DeclaringType2;

			Assert.NotNull(declaringType);
			Assert.Equal("Outer", declaringType.Name);
			Assert.Same(declaringType, type.DeclaringType2);
			Assert.Same(declaringType, type.DeclaringType);
		}

		// Found by mutation testing: the Has* properties that don't need the list (a type read from a file knows
		// the answer without it) create the list if the subclass doesn't override them, and see what's in it
		[Fact]
		public void HasPropertiesSeeTheListsTheSubclassCreates() {
			Assert.True(new LazyTypeDef(isNested: false).HasDeclSecurities);
			Assert.True(new LazyTypeDef(isNested: false).HasCustomAttributes);
			Assert.True(new LazyTypeDef(isNested: false).HasGenericParameters);
		}

		// Found by mutation testing: the lists the base class creates are empty
		[Fact]
		public void HasPropertiesOfASubclassThatCreatesNoLists() {
			Assert.False(new BareTypeDef().HasDeclSecurities);
			Assert.False(new BareTypeDef().HasCustomAttributes);
			Assert.False(new BareTypeDef().HasGenericParameters);
		}
	}
}
