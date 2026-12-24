// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// What happens to the members of a <see cref="TypeDef"/> when a method is removed with
	/// <see cref="TypeDef.Remove(MethodDef)"/>, and the errors when a member that already has an owner is added
	/// to a type
	/// </summary>
	public class TypeDefMemberOwnershipTests {
		readonly ModuleDefUser module;
		readonly TypeDefUser type;

		ICorLibTypes CorLib => module.CorLibTypes;

		public TypeDefMemberOwnershipTests() {
			module = new ModuleDefUser("Created.dll") { Kind = ModuleKind.Dll };
			new AssemblyDefUser("Created", new Version(1, 0, 0, 0)).Modules.Add(module);
			type = new TypeDefUser("", "Holder", CorLib.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public };
			module.Types.Add(type);
		}

		MethodDefUser AddMethod(string name) {
			var method = new MethodDefUser(name, MethodSig.CreateInstance(CorLib.Void), MethodImplAttributes.IL, MethodAttributes.Public);
			type.Methods.Add(method);
			return method;
		}

		PropertyDefUser AddProperty(string name) {
			var property = new PropertyDefUser(name, PropertySig.CreateInstance(CorLib.Int32));
			type.Properties.Add(property);
			return property;
		}

		EventDefUser AddEvent(string name) {
			var eventDef = new EventDefUser(name, CorLib.GetTypeRef("System", "EventHandler"));
			type.Events.Add(eventDef);
			return eventDef;
		}

		// Found by mutation testing: Remove(method) keeps a property and an event that have no method left,
		// Remove(method, true) removes them
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void EmptyPropertiesAndEventsAreOnlyRemovedIfAsked(bool removeEmptyPropertiesEvents) {
			var getter = AddMethod("get_Property");
			var adder = AddMethod("add_Event");
			var property = AddProperty("Property");
			property.GetMethod = getter;
			var eventDef = AddEvent("Event");
			eventDef.AddMethod = adder;

			if (removeEmptyPropertiesEvents) {
				type.Remove(getter, true);
				type.Remove(adder, true);
			}
			else {
				type.Remove(getter);
				type.Remove(adder);
			}

			Assert.Empty(type.Methods);
			Assert.Null(property.GetMethod);
			Assert.Null(eventDef.AddMethod);
			if (removeEmptyPropertiesEvents) {
				Assert.Empty(type.Properties);
				Assert.Empty(type.Events);
			}
			else {
				Assert.Same(property, Assert.Single(type.Properties));
				Assert.Same(eventDef, Assert.Single(type.Events));
			}
		}

		// Found by mutation testing: nothing is removed if there's no method, not even a property or an event
		// that is already empty
		[Fact]
		public void RemovingNoMethodRemovesNothing() {
			AddMethod("Method");
			AddProperty("Property");
			AddEvent("Event");

			type.Remove(null, true);
			type.Remove(null);

			Assert.Single(type.Methods);
			Assert.Single(type.Properties);
			Assert.Single(type.Events);
		}

		// Found by mutation testing: a removed method is no longer an "other" method of a property or an
		// event, and the other accessors of an event are kept
		[Fact]
		public void RemovedMethodIsRemovedFromItsPropertyOrEventOnly() {
			var property = AddProperty("Property");
			property.GetMethod = AddMethod("get_Property");
			var otherOfProperty = AddMethod("other_Property");
			property.OtherMethods.Add(otherOfProperty);
			var eventDef = AddEvent("Event");
			var adder = AddMethod("add_Event");
			var remover = AddMethod("remove_Event");
			var raiser = AddMethod("raise_Event");
			var otherOfEvent = AddMethod("other_Event");
			eventDef.AddMethod = adder;
			eventDef.RemoveMethod = remover;
			eventDef.InvokeMethod = raiser;
			eventDef.OtherMethods.Add(otherOfEvent);

			type.Remove(otherOfProperty);
			Assert.Empty(property.OtherMethods);
			Assert.NotNull(property.GetMethod);

			type.Remove(otherOfEvent);
			Assert.Empty(eventDef.OtherMethods);
			Assert.Same(adder, eventDef.AddMethod);
			Assert.Same(remover, eventDef.RemoveMethod);
			Assert.Same(raiser, eventDef.InvokeMethod);

			type.Remove(remover);
			Assert.Same(adder, eventDef.AddMethod);
			Assert.Null(eventDef.RemoveMethod);
			Assert.Same(raiser, eventDef.InvokeMethod);

			type.Remove(adder);
			Assert.Null(eventDef.AddMethod);
			Assert.Same(raiser, eventDef.InvokeMethod);
		}

		// Found by mutation testing: the hidden 'this' parameter of a method has the type of the declaring
		// type, and no type (the invalid type) once the method was removed from it
		[Fact]
		public void ThisParameterHasNoTypeAfterTheMethodWasRemoved() {
			var method = AddMethod("Method");
			var thisParameter = method.Parameters[0];
			Assert.True(thisParameter.IsHiddenThisParameter);
			Assert.Same(type, Assert.IsType<ClassSig>(thisParameter.Type).TypeDef);

			type.Methods.Remove(method);

			Assert.Null(method.DeclaringType);
			Assert.True(method.Parameters[0].Type.IsInvalid);
		}

		// Found by mutation testing: the messages of the exceptions that say why a member can't be added
		[Fact]
		public void MemberOfAnotherTypeCanNotBeAdded() {
			var other = new TypeDefUser("", "Other", CorLib.Object.TypeDefOrRef);
			module.Types.Add(other);
			var nested = new TypeDefUser("Nested");
			type.NestedTypes.Add(nested);
			var genericParam = new GenericParamUser(0, GenericParamAttributes.NonVariant, "T");
			type.GenericParameters.Add(genericParam);

			AssertMessage("Field is already owned by another type. Set DeclaringType to null first.", () => {
				var field = new FieldDefUser("Field", new FieldSig(CorLib.Int32), FieldAttributes.Public);
				type.Fields.Add(field);
				other.Fields.Add(field);
			});
			AssertMessage("Method is already owned by another type. Set DeclaringType to null first.", () => other.Methods.Add(AddMethod("Method")));
			AssertMessage("Nested type is already owned by another type. Set DeclaringType to null first.", () => other.NestedTypes.Add(nested));
			AssertMessage("Type is already owned by another module. Remove it from that module's type list.", () => other.NestedTypes.Add(type));
			AssertMessage("Event is already owned by another type. Set DeclaringType to null first.", () => other.Events.Add(AddEvent("Event")));
			AssertMessage("Property is already owned by another type. Set DeclaringType to null first.", () => other.Properties.Add(AddProperty("Property")));
			AssertMessage("Generic param is already owned by another type/method. Set Owner to null first.", () => other.GenericParameters.Add(genericParam));

			// Nothing was added
			Assert.Empty(other.Fields);
			Assert.Empty(other.Methods);
			Assert.Empty(other.NestedTypes);
			Assert.Empty(other.Events);
			Assert.Empty(other.Properties);
			Assert.Empty(other.GenericParameters);
		}

		static void AssertMessage(string expected, Action action) =>
			Assert.Equal(expected, Assert.Throws<InvalidOperationException>(action).Message);
	}
}
