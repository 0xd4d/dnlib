// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using Xunit;
using FileAttributes = dnlib.DotNet.FileAttributes;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The flag properties of an <see cref="ExportedType"/>, its reflection name and a few other small members
	/// </summary>
	public class ExportedTypeFlagAndNameTests {
		static ExportedTypeUser Create(TypeAttributes flags, string name = "Type", ModuleDef? module = null) =>
			new ExportedTypeUser(module, 0, "Ns", name, flags, new AssemblyRefUser("Other", new Version(1, 0, 0, 0)));

		// Found by mutation testing: every visibility property is true for its own visibility only, whatever the
		// other flags are.
		[Theory]
		[InlineData(TypeAttributes.NotPublic, "NotPublic")]
		[InlineData(TypeAttributes.Public, "Public")]
		[InlineData(TypeAttributes.NestedPublic, "NestedPublic")]
		[InlineData(TypeAttributes.NestedPrivate, "NestedPrivate")]
		[InlineData(TypeAttributes.NestedFamily, "NestedFamily")]
		[InlineData(TypeAttributes.NestedAssembly, "NestedAssembly")]
		[InlineData(TypeAttributes.NestedFamANDAssem, "NestedFamilyAndAssembly")]
		[InlineData(TypeAttributes.NestedFamORAssem, "NestedFamilyOrAssembly")]
		public void VisibilityPropertiesCompareTheVisibilityBits(TypeAttributes visibility, string expected) {
			foreach (var otherFlags in new[] { (TypeAttributes)0, TypeAttributes.Abstract | TypeAttributes.Forwarder | TypeAttributes.ExplicitLayout | TypeAttributes.AutoClass }) {
				var type = Create(visibility | otherFlags);

				Assert.Equal(expected == "NotPublic", type.IsNotPublic);
				Assert.Equal(expected == "Public", type.IsPublic);
				Assert.Equal(expected == "NestedPublic", type.IsNestedPublic);
				Assert.Equal(expected == "NestedPrivate", type.IsNestedPrivate);
				Assert.Equal(expected == "NestedFamily", type.IsNestedFamily);
				Assert.Equal(expected == "NestedAssembly", type.IsNestedAssembly);
				Assert.Equal(expected == "NestedFamilyAndAssembly", type.IsNestedFamilyAndAssembly);
				Assert.Equal(expected == "NestedFamilyOrAssembly", type.IsNestedFamilyOrAssembly);
				Assert.Equal(visibility, type.Visibility);
			}
		}

		// Found by mutation testing: the same for the layout and the string format.
		[Theory]
		[InlineData(TypeAttributes.AutoLayout, "Auto")]
		[InlineData(TypeAttributes.SequentialLayout, "Sequential")]
		[InlineData(TypeAttributes.ExplicitLayout, "Explicit")]
		public void LayoutPropertiesCompareTheLayoutBits(TypeAttributes layout, string expected) {
			foreach (var otherFlags in new[] { (TypeAttributes)0, TypeAttributes.NestedFamORAssem | TypeAttributes.Abstract | TypeAttributes.UnicodeClass }) {
				var type = Create(layout | otherFlags);

				Assert.Equal(expected == "Auto", type.IsAutoLayout);
				Assert.Equal(expected == "Sequential", type.IsSequentialLayout);
				Assert.Equal(expected == "Explicit", type.IsExplicitLayout);
				Assert.Equal(layout, type.Layout);
			}
		}

		[Theory]
		[InlineData(TypeAttributes.AnsiClass, "Ansi")]
		[InlineData(TypeAttributes.UnicodeClass, "Unicode")]
		[InlineData(TypeAttributes.AutoClass, "Auto")]
		[InlineData(TypeAttributes.CustomFormatClass, "Custom")]
		public void StringFormatPropertiesCompareTheStringFormatBits(TypeAttributes stringFormat, string expected) {
			foreach (var otherFlags in new[] { (TypeAttributes)0, TypeAttributes.NestedFamORAssem | TypeAttributes.Abstract | TypeAttributes.ExplicitLayout }) {
				var type = Create(stringFormat | otherFlags);

				Assert.Equal(expected == "Ansi", type.IsAnsiClass);
				Assert.Equal(expected == "Unicode", type.IsUnicodeClass);
				Assert.Equal(expected == "Auto", type.IsAutoClass);
				Assert.Equal(expected == "Custom", type.IsCustomFormatClass);
				Assert.Equal(stringFormat, type.StringFormat);
			}
		}

		// Found by mutation testing: setting the visibility replaces the old one and keeps all other flags.
		[Fact]
		public void SettingTheVisibilityKeepsTheOtherFlags() {
			var type = Create(TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Forwarder);

			type.Visibility = TypeAttributes.NestedPublic;

			Assert.Equal(TypeAttributes.NestedPublic | TypeAttributes.Abstract | TypeAttributes.Forwarder, type.Attributes);
		}

		// Found by mutation testing: ReflectionName escapes the chars that have a meaning in a reflection type name.
		[Fact]
		public void ReflectionNameIsEscaped() {
			var type = Create(TypeAttributes.Public, "A+B");

			Assert.Equal("A+B", type.Name);
			Assert.Equal(@"A\+B", type.ReflectionName);
		}

		// Found by mutation testing: an exported type has no generic parameters and it's a type, not a method.
		[Fact]
		public void ExportedTypeIsATypeWithoutGenericParameters() {
			var type = Create(TypeAttributes.Public);

			Assert.False(type.ContainsGenericParameter);
			Assert.False(((IIsTypeOrMethod)type).IsMethod);
			Assert.True(((IIsTypeOrMethod)type).IsType);
		}

		// Found by mutation testing: HasCustomAttributes is true if there's one.
		[Fact]
		public void HasCustomAttributesIsTrueIfThereIsOne() {
			var type = Create(TypeAttributes.Public);
			Assert.False(type.HasCustomAttributes);

			type.CustomAttributes.Add(new CustomAttribute(null));

			Assert.True(type.HasCustomAttributes);
		}

		// Found by mutation testing: the setter of Implementation releases its lock, so it can be set again.
		[Fact]
		public void ImplementationCanBeSetMoreThanOnce() {
			var type = Create(TypeAttributes.Public);
			var first = new AssemblyRefUser("First");
			var second = new AssemblyRefUser("Second");

			type.Implementation = first;
			Assert.Same(first, type.Implementation);
			type.Implementation = second;
			Assert.Same(second, type.Implementation);
		}

		// Found by mutation testing: the exception of ResolveOrThrow() has the name of the type and of its assembly.
		[Fact]
		public void ResolveOrThrowSaysWhichTypeWasNotResolved() {
			var module = new ModuleDefUser("Main.dll");
			var type = Create(TypeAttributes.Public | TypeAttributes.Forwarder, module: module);

			var exception = Assert.Throws<TypeResolveException>(() => type.ResolveOrThrow());

			Assert.Equal("Could not resolve type: Ns.Type (Other, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null)", exception.Message);
		}

		// Found by mutation testing: a type in another file whose row has no module becomes a TypeRef without a scope.
		[Fact]
		public void ExportedTypeInAFileWithoutAModuleAsATypeRef() {
			var type = new ExportedTypeUser(null, 0, "Ns", "InFile", TypeAttributes.Public, new FileDefUser("Other.netmodule", FileAttributes.ContainsMetadata, null));

			var typeRef = type.ToTypeRef();

			Assert.Equal("Ns.InFile", typeRef.FullName);
			Assert.Null(typeRef.ResolutionScope);
			Assert.Null(typeRef.Module);
		}
	}
}
