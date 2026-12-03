// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using dnlib.DotNet;
using Xunit;
using FieldAttributes = dnlib.DotNet.FieldAttributes;
using MethodAttributes = dnlib.DotNet.MethodAttributes;
using MethodImplAttributes = dnlib.DotNet.MethodImplAttributes;
using TypeAttributes = dnlib.DotNet.TypeAttributes;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The model classes have a <c>bool</c> property for most bits of their flags (<c>MethodDef.IsStatic</c>,
	/// <c>TypeDef.IsSealed</c>, ...), and read-only properties for the values of a group of bits (the access
	/// of a member, the layout of a type, ...). There are a few hundred of them, so the properties that can
	/// be set are found with reflection.
	/// </summary>
	public class FlagPropertyTests {
		// An object of every class that has such properties, without flags where the constructor takes them
		static IEnumerable<object> CreateObjects() {
			var module = new ModuleDefUser("Test.dll");
			yield return module;
			yield return new AssemblyDefUser("Test");
			yield return new AssemblyRefUser("Test");
			yield return new TypeDefUser("Type") { Attributes = 0 };
			yield return new FieldDefUser("Field", new FieldSig(module.CorLibTypes.Int32), 0);
			yield return new MethodDefUser("Method", MethodSig.CreateStatic(module.CorLibTypes.Void), 0, 0);
			yield return new ParamDefUser("Parameter", 1, 0);
			yield return new PropertyDefUser("Property", PropertySig.CreateStatic(module.CorLibTypes.Int32), 0);
			yield return new EventDefUser("Event", null, 0);
			yield return new GenericParamUser(0, 0, "T");
			yield return new ExportedTypeUser(module, 0, "Ns", "Type", 0, null);
			yield return new ImplMapUser(null, "Name", 0);
			yield return new FileDefUser("File", 0, null);
		}

		public static IEnumerable<object[]> ObjectTypes() => CreateObjects().Select(a => new object[] { a.GetType() });

		// Every bool property that can be set
		static List<PropertyInfo> GetFlagProperties(Type type) =>
			type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
				.Where(a => a.PropertyType == typeof(bool) && a.CanWrite && a.GetIndexParameters().Length == 0)
				.OrderBy(a => a.Name, StringComparer.Ordinal).ToList();

		// The values of all bool properties, eg. "IsStatic=True IsFinal=False ..."
		static string GetValues(object obj, List<PropertyInfo> properties) =>
			string.Join(" ", properties.Select(a => $"{a.Name}={a.GetValue(obj)}"));

		// A property that's changed has its new value. Changing it back gives the object it was before: no
		// other property has another value. Most properties are false if no flag is set, but not all (eg.
		// MethodDef.IsManaged is true if the Unmanaged bit isn't set).
		[Theory]
		[MemberData(nameof(ObjectTypes))]
		public void FlagPropertyCanBeChangedAndChangedBack(Type type) {
			var properties = GetFlagProperties(type);
			Assert.NotEmpty(properties);
			foreach (var property in properties) {
				var obj = CreateObjects().Single(a => a.GetType() == type);
				string before = GetValues(obj, properties);
				bool original = (bool)property.GetValue(obj)!;

				property.SetValue(obj, !original);
				Assert.True((bool)property.GetValue(obj)! == !original, $"{type.Name}.{property.Name} is {original} after it was set to {!original}");

				property.SetValue(obj, original);
				Assert.True((bool)property.GetValue(obj)! == original, $"{type.Name}.{property.Name} is {!original} after it was set to {original}");
				Assert.Equal(before, GetValues(obj, properties));
			}
		}

		[Theory]
		[InlineData(MethodAttributes.PrivateScope, nameof(MethodDef.IsCompilerControlled), nameof(MethodDef.IsPrivateScope))]
		[InlineData(MethodAttributes.Private, nameof(MethodDef.IsPrivate))]
		[InlineData(MethodAttributes.FamANDAssem, nameof(MethodDef.IsFamilyAndAssembly))]
		[InlineData(MethodAttributes.Assembly, nameof(MethodDef.IsAssembly))]
		[InlineData(MethodAttributes.Family, nameof(MethodDef.IsFamily))]
		[InlineData(MethodAttributes.FamORAssem, nameof(MethodDef.IsFamilyOrAssembly))]
		[InlineData(MethodAttributes.Public, nameof(MethodDef.IsPublic))]
		public void MethodAccess(MethodAttributes access, params string[] expectedTrueProperties) {
			var method = new MethodDefUser("Method", null, MethodAttributes.Static | MethodAttributes.HideBySig) { Access = access };

			Assert.Equal(access, method.Access);
			Assert.Equal(access | MethodAttributes.Static | MethodAttributes.HideBySig, method.Attributes);
			AssertOnlyTheseAreTrue(method, expectedTrueProperties,
				nameof(MethodDef.IsCompilerControlled), nameof(MethodDef.IsPrivateScope), nameof(MethodDef.IsPrivate),
				nameof(MethodDef.IsFamilyAndAssembly), nameof(MethodDef.IsAssembly), nameof(MethodDef.IsFamily),
				nameof(MethodDef.IsFamilyOrAssembly), nameof(MethodDef.IsPublic));
		}

		[Theory]
		[InlineData(FieldAttributes.PrivateScope, nameof(FieldDef.IsCompilerControlled), nameof(FieldDef.IsPrivateScope))]
		[InlineData(FieldAttributes.Private, nameof(FieldDef.IsPrivate))]
		[InlineData(FieldAttributes.FamANDAssem, nameof(FieldDef.IsFamilyAndAssembly))]
		[InlineData(FieldAttributes.Assembly, nameof(FieldDef.IsAssembly))]
		[InlineData(FieldAttributes.Family, nameof(FieldDef.IsFamily))]
		[InlineData(FieldAttributes.FamORAssem, nameof(FieldDef.IsFamilyOrAssembly))]
		[InlineData(FieldAttributes.Public, nameof(FieldDef.IsPublic))]
		public void FieldAccess(FieldAttributes access, params string[] expectedTrueProperties) {
			var field = new FieldDefUser("Field", null, FieldAttributes.Static) { Access = access };

			Assert.Equal(access, field.Access);
			Assert.Equal(access | FieldAttributes.Static, field.Attributes);
			AssertOnlyTheseAreTrue(field, expectedTrueProperties,
				nameof(FieldDef.IsCompilerControlled), nameof(FieldDef.IsPrivateScope), nameof(FieldDef.IsPrivate),
				nameof(FieldDef.IsFamilyAndAssembly), nameof(FieldDef.IsAssembly), nameof(FieldDef.IsFamily),
				nameof(FieldDef.IsFamilyOrAssembly), nameof(FieldDef.IsPublic));
		}

		[Theory]
		[InlineData(TypeAttributes.NotPublic, nameof(TypeDef.IsNotPublic))]
		[InlineData(TypeAttributes.Public, nameof(TypeDef.IsPublic))]
		[InlineData(TypeAttributes.NestedPublic, nameof(TypeDef.IsNestedPublic))]
		[InlineData(TypeAttributes.NestedPrivate, nameof(TypeDef.IsNestedPrivate))]
		[InlineData(TypeAttributes.NestedFamily, nameof(TypeDef.IsNestedFamily))]
		[InlineData(TypeAttributes.NestedAssembly, nameof(TypeDef.IsNestedAssembly))]
		[InlineData(TypeAttributes.NestedFamANDAssem, nameof(TypeDef.IsNestedFamilyAndAssembly))]
		[InlineData(TypeAttributes.NestedFamORAssem, nameof(TypeDef.IsNestedFamilyOrAssembly))]
		public void TypeVisibility(TypeAttributes visibility, params string[] expectedTrueProperties) {
			var type = new TypeDefUser("Type") { Attributes = TypeAttributes.Sealed };
			type.Visibility = visibility;

			Assert.Equal(visibility, type.Visibility);
			Assert.Equal(visibility | TypeAttributes.Sealed, type.Attributes);
			AssertOnlyTheseAreTrue(type, expectedTrueProperties,
				nameof(TypeDef.IsNotPublic), nameof(TypeDef.IsPublic), nameof(TypeDef.IsNestedPublic),
				nameof(TypeDef.IsNestedPrivate), nameof(TypeDef.IsNestedFamily), nameof(TypeDef.IsNestedAssembly),
				nameof(TypeDef.IsNestedFamilyAndAssembly), nameof(TypeDef.IsNestedFamilyOrAssembly));
		}

		[Theory]
		[InlineData(TypeAttributes.AutoLayout, nameof(TypeDef.IsAutoLayout))]
		[InlineData(TypeAttributes.SequentialLayout, nameof(TypeDef.IsSequentialLayout))]
		[InlineData(TypeAttributes.ExplicitLayout, nameof(TypeDef.IsExplicitLayout))]
		public void TypeLayout(TypeAttributes layout, params string[] expectedTrueProperties) {
			var type = new TypeDefUser("Type") { Attributes = TypeAttributes.Public };
			type.Layout = layout;

			Assert.Equal(layout, type.Layout);
			AssertOnlyTheseAreTrue(type, expectedTrueProperties,
				nameof(TypeDef.IsAutoLayout), nameof(TypeDef.IsSequentialLayout), nameof(TypeDef.IsExplicitLayout));
		}

		[Theory]
		[InlineData(TypeAttributes.AnsiClass, nameof(TypeDef.IsAnsiClass))]
		[InlineData(TypeAttributes.UnicodeClass, nameof(TypeDef.IsUnicodeClass))]
		[InlineData(TypeAttributes.AutoClass, nameof(TypeDef.IsAutoClass))]
		[InlineData(TypeAttributes.CustomFormatClass, nameof(TypeDef.IsCustomFormatClass))]
		public void TypeStringFormat(TypeAttributes stringFormat, params string[] expectedTrueProperties) {
			var type = new TypeDefUser("Type") { Attributes = TypeAttributes.Public };
			type.StringFormat = stringFormat;

			Assert.Equal(stringFormat, type.StringFormat);
			AssertOnlyTheseAreTrue(type, expectedTrueProperties,
				nameof(TypeDef.IsAnsiClass), nameof(TypeDef.IsUnicodeClass), nameof(TypeDef.IsAutoClass),
				nameof(TypeDef.IsCustomFormatClass));
		}

		[Theory]
		[InlineData(MethodImplAttributes.IL, nameof(MethodDef.IsIL))]
		[InlineData(MethodImplAttributes.Native, nameof(MethodDef.IsNative))]
		[InlineData(MethodImplAttributes.OPTIL, nameof(MethodDef.IsOPTIL))]
		[InlineData(MethodImplAttributes.Runtime, nameof(MethodDef.IsRuntime))]
		public void MethodCodeType(MethodImplAttributes codeType, params string[] expectedTrueProperties) {
			var method = new MethodDefUser("Method", null, MethodImplAttributes.NoInlining, 0) { CodeType = codeType };

			Assert.Equal(codeType, method.CodeType);
			Assert.Equal(codeType | MethodImplAttributes.NoInlining, method.ImplAttributes);
			AssertOnlyTheseAreTrue(method, expectedTrueProperties,
				nameof(MethodDef.IsIL), nameof(MethodDef.IsNative), nameof(MethodDef.IsOPTIL), nameof(MethodDef.IsRuntime));
		}

		// Of the properties in 'all', only those in 'expectedTrue' are true
		static void AssertOnlyTheseAreTrue(object obj, string[] expectedTrue, params string[] all) {
			var trueProperties = all.Where(name => (bool)obj.GetType().GetProperty(name)!.GetValue(obj)!);
			Assert.Equal(expectedTrue, trueProperties.ToArray());
		}
	}
}
