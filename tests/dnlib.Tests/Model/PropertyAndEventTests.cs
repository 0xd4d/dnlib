// dnlib: See LICENSE.txt for more info

using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// A property or an event is a name with a list of methods: the getter and the setter, or the add, remove and
	/// raise methods, and any number of "other" methods. In a file, the MethodSemantics table connects them. The
	/// tests create properties and events with the API, in ways that a C# compiler doesn't (two getters, other
	/// methods, a property with a constant), write them and read them again.
	/// </summary>
	public class PropertyAndEventTests {
		readonly ModuleDefUser module = new("Test.dll");
		readonly TypeDefUser type;

		public PropertyAndEventTests() {
			new AssemblyDefUser("Test").Modules.Add(module);
			type = new TypeDefUser("Ns", "Type", module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(type);
		}

		MethodDefUser AddMethod(string name) {
			var method = new MethodDefUser(name, MethodSig.CreateStatic(module.CorLibTypes.Void), MethodAttributes.Static | MethodAttributes.Public);
			method.Body = new CilBody();
			method.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
			type.Methods.Add(method);
			return method;
		}

		PropertyDefUser AddProperty(string name) {
			var property = new PropertyDefUser(name, PropertySig.CreateStatic(module.CorLibTypes.Int32));
			type.Properties.Add(property);
			return property;
		}

		ModuleDefMD WriteAndRead() {
			var stream = new MemoryStream();
			module.Write(stream);
			return ModuleDefMD.Load(stream.ToArray());
		}

		static TypeDef GetType(ModuleDef readModule) => readModule.Find("Ns.Type", isReflectionName: true)!;

		[Fact]
		public void GetterAndSetterAreTheLastOfTheirLists() {
			var property = AddProperty("Property");
			var getter = AddMethod("get_Property");
			var otherGetter = AddMethod("get_Other");
			var setter = AddMethod("set_Property");
			Assert.Null(property.GetMethod);
			Assert.Null(property.SetMethod);
			Assert.False(property.HasOtherMethods);

			property.GetMethod = getter;
			property.SetMethod = setter;
			Assert.Equal(new[] { getter }, property.GetMethods);
			Assert.Equal(new[] { setter }, property.SetMethods);

			// Setting it again replaces the last one, null removes all of them. The last one is the getter:
			// it's the one that System.Reflection returns.
			property.GetMethod = otherGetter;
			Assert.Equal(new[] { otherGetter }, property.GetMethods);
			property.GetMethods.Add(getter);
			Assert.Same(getter, property.GetMethod);
			property.GetMethod = null;
			Assert.Empty(property.GetMethods);
			property.SetMethod = null;
			Assert.Empty(property.SetMethods);
		}

		[Fact]
		public void PropertyWithSeveralAccessorsAndOtherMethodsIsWritten() {
			var property = AddProperty("Property");
			property.GetMethods.Add(AddMethod("get_First"));
			property.GetMethods.Add(AddMethod("get_Second"));
			property.SetMethod = AddMethod("set_Property");
			property.OtherMethods.Add(AddMethod("other_1"));
			property.OtherMethods.Add(AddMethod("other_2"));

			using var read = WriteAndRead();
			var readProperty = GetType(read).FindProperty("Property")!;

			Assert.Equal(new[] { "get_First", "get_Second" }, readProperty.GetMethods.Select(a => a.Name.String));
			Assert.Equal("get_Second", readProperty.GetMethod!.Name);
			Assert.Equal("set_Property", readProperty.SetMethod!.Name);
			Assert.Equal(new[] { "other_1", "other_2" }, readProperty.OtherMethods.Select(a => a.Name.String));
			Assert.True(readProperty.HasOtherMethods);
		}

		// C# has no constants for properties, but the metadata has (the Constant table can have a property)
		[Fact]
		public void PropertyCanHaveAConstant() {
			var property = AddProperty("Property");
			property.Constant = new ConstantUser(123);
			property.Attributes |= PropertyAttributes.HasDefault;

			using var read = WriteAndRead();
			var readProperty = GetType(read).FindProperty("Property")!;

			Assert.True(readProperty.HasConstant);
			Assert.Equal(123, readProperty.Constant.Value);
			Assert.Equal(ElementType.I4, readProperty.ElementType);
			// A new constant replaces the one that was read
			readProperty.Constant = new ConstantUser("text");
			Assert.Equal("text", readProperty.Constant.Value);
			readProperty.Constant = null;
			Assert.False(readProperty.HasConstant);
		}

		[Fact]
		public void EventMethodsAreWritten() {
			var eventDef = new EventDefUser("Changed", module.CorLibTypes.GetTypeRef("System", "EventHandler"));
			type.Events.Add(eventDef);
			Assert.Null(eventDef.AddMethod);
			Assert.Null(eventDef.RemoveMethod);
			Assert.Null(eventDef.InvokeMethod);
			eventDef.AddMethod = AddMethod("add_Changed");
			eventDef.RemoveMethod = AddMethod("remove_Changed");
			eventDef.InvokeMethod = AddMethod("raise_Changed");
			eventDef.OtherMethods.Add(AddMethod("other_Changed"));

			using var read = WriteAndRead();
			var readEvent = GetType(read).FindEvent("Changed")!;

			Assert.Equal("add_Changed", readEvent.AddMethod!.Name);
			Assert.Equal("remove_Changed", readEvent.RemoveMethod!.Name);
			Assert.Equal("raise_Changed", readEvent.InvokeMethod!.Name);
			Assert.Equal("other_Changed", readEvent.OtherMethods.Single().Name);
			Assert.True(readEvent.HasOtherMethods);
			Assert.Equal("System.EventHandler", readEvent.EventType!.FullName);
			// The methods of an event that was read can be replaced
			readEvent.AddMethod = null;
			readEvent.InvokeMethod = readEvent.RemoveMethod;
			Assert.Null(readEvent.AddMethod);
			Assert.Same(readEvent.RemoveMethod, readEvent.InvokeMethod);
		}

		// Setting the declaring type moves the member from the list of its old type to the list of the new one
		[Fact]
		public void PropertyAndEventMoveToTheTypeThatIsSetAsTheirDeclaringType() {
			var otherType = new TypeDefUser("Ns", "Other", module.CorLibTypes.Object.TypeDefOrRef);
			module.Types.Add(otherType);
			var property = AddProperty("Property");
			var eventDef = new EventDefUser("Changed", module.CorLibTypes.GetTypeRef("System", "EventHandler"));
			type.Events.Add(eventDef);

			property.DeclaringType = otherType;
			eventDef.DeclaringType = otherType;

			Assert.Empty(type.Properties);
			Assert.Empty(type.Events);
			Assert.Same(property, otherType.Properties.Single());
			Assert.Same(eventDef, otherType.Events.Single());
			Assert.Same(module, property.Module);
			Assert.Equal("System.Int32 Ns.Other::Property()", property.FullName);

			// The same type again changes nothing, and null removes the member from its type
			property.DeclaringType = otherType;
			Assert.Single(otherType.Properties);
			property.DeclaringType = null;
			eventDef.DeclaringType = null;
			Assert.Empty(otherType.Properties);
			Assert.Empty(otherType.Events);
			Assert.Null(property.Module);
			Assert.Null(eventDef.Module);
		}

		EventDefUser AddEvent(string name) {
			var eventDef = new EventDefUser(name, module.CorLibTypes.GetTypeRef("System", "EventHandler"));
			type.Events.Add(eventDef);
			eventDef.AddMethod = AddMethod("add_" + name);
			eventDef.RemoveMethod = AddMethod("remove_" + name);
			eventDef.InvokeMethod = AddMethod("raise_" + name);
			eventDef.OtherMethods.Add(AddMethod("other_" + name));
			return eventDef;
		}

		// Any method of an event or a property that was read can be the first one that's used
		[Fact]
		public void AnyMethodOfAReadEventOrPropertyCanBeReadFirst() {
			AddEvent("InvokeFirst");
			AddEvent("RemoveFirst");
			var property = AddProperty("SetterFirst");
			property.GetMethod = AddMethod("get_SetterFirst");
			property.SetMethod = AddMethod("set_SetterFirst");

			using var read = WriteAndRead();
			var readType = GetType(read);
			Assert.Equal("raise_InvokeFirst", readType.FindEvent("InvokeFirst")!.InvokeMethod!.Name);
			Assert.Equal("remove_RemoveFirst", readType.FindEvent("RemoveFirst")!.RemoveMethod!.Name);
			Assert.Equal("set_SetterFirst", readType.FindProperty("SetterFirst")!.SetMethod!.Name);
		}

		// The methods of an event or a property that was read are read when one of them is first used, also if
		// it's first set: the others are still there
		[Fact]
		public void MethodsOfAReadEventOrPropertyCanBeSetFirst() {
			foreach (var name in new[] { "SetAdd", "SetInvoke", "SetRemove", "Other" })
				AddEvent(name);
			foreach (var name in new[] { "SetSetter", "Setters" }) {
				var property = AddProperty(name);
				property.GetMethod = AddMethod("get_" + name);
				property.SetMethod = AddMethod("set_" + name);
			}

			using var read = WriteAndRead();
			var readType = GetType(read);
			var replacement = readType.FindMethod("other_Other");
			var setAdd = readType.FindEvent("SetAdd")!;
			setAdd.AddMethod = replacement;
			Assert.Same(replacement, setAdd.AddMethod);
			Assert.Equal("remove_SetAdd", setAdd.RemoveMethod!.Name);
			var setInvoke = readType.FindEvent("SetInvoke")!;
			setInvoke.InvokeMethod = replacement;
			Assert.Equal("add_SetInvoke", setInvoke.AddMethod!.Name);
			var setRemove = readType.FindEvent("SetRemove")!;
			setRemove.RemoveMethod = replacement;
			Assert.Equal("raise_SetRemove", setRemove.InvokeMethod!.Name);
			Assert.Equal("other_Other", readType.FindEvent("Other")!.OtherMethods.Single().Name);

			var setSetter = readType.FindProperty("SetSetter")!;
			setSetter.SetMethod = replacement;
			Assert.Same(replacement, setSetter.SetMethod);
			Assert.Equal("get_SetSetter", setSetter.GetMethod!.Name);
			Assert.Equal("set_Setters", readType.FindProperty("Setters")!.SetMethods.Single().Name);
		}

		// An event or a property that's removed from its type before its methods are read still has its methods (they're
		// needed to remove them too), and an accessor that was removed still knows that it's an accessor
		[Fact]
		public void ReadEventOrPropertyRemovedFromItsTypeHasItsMethods() {
			AddEvent("Changed");
			var property = AddProperty("Property");
			property.GetMethod = AddMethod("get_Property");

			using var read = WriteAndRead();
			var readType = GetType(read);
			var readEvent = readType.FindEvent("Changed")!;
			var readProperty = readType.FindProperty("Property")!;
			readEvent.DeclaringType = null;
			readProperty.DeclaringType = null;
			var getter = readType.FindMethod("get_Property")!;
			getter.DeclaringType = null;

			Assert.True(getter.IsGetter);
			Assert.Equal("add_Changed", readEvent.AddMethod!.Name);
			Assert.Equal("other_Changed", Assert.Single(readEvent.OtherMethods).Name);
			Assert.Same(getter, readProperty.GetMethod);
			Assert.Empty(readProperty.SetMethods);
		}

		// The semantics flags of a method that was read are read from the MethodSemantics table, also when a flag
		// is first changed
		[Fact]
		public void SemanticsFlagsOfAReadMethodCanBeChangedFirst() {
			var property = AddProperty("Property");
			property.GetMethod = AddMethod("get_Property");
			property.SetMethod = AddMethod("set_Property");

			using var read = WriteAndRead();
			var getter = GetType(read).FindMethod("get_Property")!;
			var setter = GetType(read).FindMethod("set_Property")!;

			getter.IsOther = true;
			setter.IsSetter = false;

			Assert.Equal(MethodSemanticsAttributes.Getter | MethodSemanticsAttributes.Other, getter.SemanticsAttributes);
			Assert.Equal(MethodSemanticsAttributes.None, setter.SemanticsAttributes);
		}

		// A derived class that only initializes otherMethods (the only one its MemberNotNull attribute names)
		sealed class PropertyWithOnlyOtherMethods : PropertyDef {
			public int InitializeCount;
			protected override void InitializePropertyMethods_NoLock() {
				InitializeCount++;
				otherMethods = [];
			}
			public void Reset() => ResetMethods();
		}

		sealed class EventWithOnlyOtherMethods : EventDef {
			public int InitializeCount;
			protected override void InitializeEventMethods_NoLock() {
				InitializeCount++;
				otherMethods = [];
			}
			public void Reset() => ResetMethods();
		}

		[Fact]
		public void PropertyListsAreNotNullIfADerivedClassOnlyInitializesOtherMethods() {
			var property = new PropertyWithOnlyOtherMethods();
			Assert.Empty(property.GetMethods);
			Assert.Empty(property.SetMethods);
			Assert.Empty(property.OtherMethods);
			Assert.Null(property.GetMethod);
			Assert.True(property.IsEmpty);
			Assert.Equal(1, property.InitializeCount);
		}

		[Fact]
		public void PropertyMethodsAreInitializedAgainAfterResetMethods() {
			var property = new PropertyWithOnlyOtherMethods();
			var getter = AddMethod("get_P");
			property.GetMethod = getter;
			Assert.Same(getter, property.GetMethod);

			property.Reset();
			// The derived class doesn't set getMethods, the old list is kept
			Assert.Same(getter, property.GetMethod);
			Assert.Empty(property.OtherMethods);
			Assert.Equal(2, property.InitializeCount);
		}

		[Fact]
		public void EventMethodsAreInitializedAgainAfterResetMethods() {
			var @event = new EventWithOnlyOtherMethods();
			Assert.Empty(@event.OtherMethods);
			Assert.True(@event.IsEmpty);
			var adder = AddMethod("add_E");
			@event.AddMethod = adder;
			Assert.Same(adder, @event.AddMethod);
			Assert.Equal(1, @event.InitializeCount);

			@event.Reset();
			// The derived class doesn't set addMethod, the old value is kept
			Assert.Same(adder, @event.AddMethod);
			Assert.Empty(@event.OtherMethods);
			Assert.Equal(2, @event.InitializeCount);
		}
	}
}
