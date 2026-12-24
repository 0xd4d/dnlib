// dnlib: See LICENSE.txt for more info

using System;
using System.Threading;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// Small members of <see cref="PropertyDef"/> that no other test checked: <see cref="PropertyDef.IsEmpty"/>,
	/// the <c>Has*</c> properties, the flags, and setting the declaring type it already has.
	/// </summary>
	public class PropertyDefSmallApiTests {
		// A subclass can create the custom attributes when they're needed, like dnlib's own class for a property of a file
		sealed class PropertyWithLazyAttribute : PropertyDef {
			protected override void InitializeCustomAttributes() {
				var attributes = new CustomAttributeCollection();
				attributes.Add(new CustomAttribute(null));
				Interlocked.CompareExchange(ref customAttributes, attributes, null);
			}
		}

		static TypeSig Int32 => new CorLibTypeSig(new TypeRefUser(null, "System", "Int32"), ElementType.I4);

		static MethodDefUser CreateMethod(string name) => new MethodDefUser(name, MethodSig.CreateStatic(Int32));

		// Found by mutation testing: a property with one method (any kind) isn't empty
		[Theory, InlineData("get"), InlineData("set"), InlineData("other")]
		public void PropertyWithOneMethodIsNotEmpty(string kind) {
			var property = new PropertyDefUser("Property", PropertySig.CreateStatic(Int32));
			Assert.True(property.IsEmpty);

			var method = CreateMethod("Method");
			switch (kind) {
			case "get": property.GetMethod = method; break;
			case "set": property.SetMethod = method; break;
			default: property.OtherMethods.Add(method); break;
			}

			Assert.False(property.IsEmpty);
		}

		// Found by mutation testing: a property has custom debug infos when one was added
		[Fact]
		public void PropertyWithACustomDebugInfoHasCustomDebugInfos() {
			var property = new PropertyDefUser("Property");
			Assert.False(property.HasCustomDebugInfos);

			property.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(Guid.NewGuid(), new byte[] { 1 }));

			Assert.True(property.HasCustomDebugInfos);
		}

		// Found by mutation testing: HasCustomAttributes of a subclass that creates its custom attributes when they're
		// needed is true if it creates one, also when it's the first thing that is asked
		[Fact]
		public void HasCustomAttributesCreatesTheCollectionOfASubclass() {
			Assert.True(new PropertyWithLazyAttribute().HasCustomAttributes);
			Assert.False(new PropertyDefUser("Property").HasCustomAttributes);
		}

		// Found by mutation testing: setting the declaring type that the property already has changes nothing: it
		// isn't removed from the type and added again at the end
		[Fact]
		public void SettingTheSameDeclaringTypeKeepsTheOrderOfTheProperties() {
			var type = new TypeDefUser("Ns", "Type");
			var first = new PropertyDefUser("First");
			var second = new PropertyDefUser("Second");
			type.Properties.Add(first);
			type.Properties.Add(second);

			first.DeclaringType = type;

			Assert.Equal(new PropertyDef[] { first, second }, type.Properties);
			Assert.Same(type, first.DeclaringType);
		}

		// Found by mutation testing: setting a flag that is already set keeps it
		[Fact]
		public void SettingAFlagTwiceKeepsIt() {
			var property = new PropertyDefUser("Property");

			property.IsSpecialName = true;
			property.IsSpecialName = true;
			property.IsRuntimeSpecialName = true;
			property.IsRuntimeSpecialName = true;
			property.HasDefault = true;
			property.HasDefault = true;

			Assert.True(property.IsSpecialName);
			Assert.True(property.IsRuntimeSpecialName);
			Assert.True(property.HasDefault);
			Assert.Equal(PropertyAttributes.SpecialName | PropertyAttributes.RTSpecialName | PropertyAttributes.HasDefault, property.Attributes);
		}
	}
}
