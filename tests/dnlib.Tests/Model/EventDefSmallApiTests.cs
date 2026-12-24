// dnlib: See LICENSE.txt for more info

using System.Linq;
using dnlib.DotNet;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// Small members of <see cref="EventDef"/> that no other test checked: <see cref="EventDef.IsEmpty"/>, the
	/// <c>Has*</c> properties, the flags, and a raise method that is set before the methods of the event were read.
	/// </summary>
	public class EventDefSmallApiTests {
		static MethodDefUser CreateMethod(string name) => new MethodDefUser(name, MethodSig.CreateStatic(new CorLibTypeSig(new TypeRefUser(null, "System", "Void"), ElementType.Void)));

		// Found by mutation testing: an event with one method (any kind) isn't empty
		[Theory, InlineData("add"), InlineData("remove"), InlineData("raise"), InlineData("other")]
		public void EventWithOneMethodIsNotEmpty(string kind) {
			var @event = new EventDefUser("Event");
			Assert.True(@event.IsEmpty);
			Assert.False(@event.HasOtherMethods);

			var method = CreateMethod("Method");
			switch (kind) {
			case "add": @event.AddMethod = method; break;
			case "remove": @event.RemoveMethod = method; break;
			case "raise": @event.InvokeMethod = method; break;
			default: @event.OtherMethods.Add(method); break;
			}

			Assert.False(@event.IsEmpty);
			Assert.Equal(kind == "other", @event.HasOtherMethods);
		}

		// Found by mutation testing: a new event has no custom attributes, also when the question is asked before
		// the collection is created
		[Fact]
		public void NewEventHasNoCustomAttributes() {
			var @event = new EventDefUser("Event");

			Assert.False(@event.HasCustomAttributes);
			@event.CustomAttributes.Add(new CustomAttribute(null));
			Assert.True(@event.HasCustomAttributes);
		}

		// Found by mutation testing: setting a flag that is already set keeps it
		[Fact]
		public void SettingAFlagTwiceKeepsIt() {
			var @event = new EventDefUser("Event");

			@event.IsSpecialName = true;
			@event.IsSpecialName = true;
			@event.IsRuntimeSpecialName = true;
			@event.IsRuntimeSpecialName = true;

			Assert.True(@event.IsSpecialName);
			Assert.True(@event.IsRuntimeSpecialName);
			Assert.Equal(EventAttributes.SpecialName | EventAttributes.RTSpecialName, @event.Attributes);
		}

		// Found by mutation testing: the raise method of an event that was read can be set before any other method
		// of the event is read: reading the methods of the file later doesn't replace it (a C# event has no raise method)
		[Fact]
		public void RaiseMethodSetBeforeTheMethodsAreReadIsKept() {
			const string source = "public class Holder { public event System.Action Event; public void Raise() { Event(); } }";
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile(source).Image)) {
				var type = module.Find("Holder", isReflectionName: true)!;
				var raise = type.FindMethod("Raise")!;
				var @event = type.Events.Single();

				@event.InvokeMethod = raise;

				Assert.Same(raise, @event.InvokeMethod);
				Assert.Equal("add_Event", @event.AddMethod!.Name);
				Assert.Equal("remove_Event", @event.RemoveMethod!.Name);
				Assert.Same(raise, @event.InvokeMethod);
			}
		}
	}
}
