// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The Find methods of <see cref="TypeDef"/> with members that a compiler doesn't write: private scope
	/// members (no access flags: they can only be used by their token), members without a signature and a
	/// type with a base type chain that never ends. Also the constructors that are found or created.
	/// </summary>
	public class TypeDefFindEdgeCaseTests {
		readonly ModuleDefUser module;
		readonly ModuleDefUser otherModule;
		readonly TypeDefUser type;

		ICorLibTypes CorLib => module.CorLibTypes;

		public TypeDefFindEdgeCaseTests() {
			module = new ModuleDefUser("Created.dll") { Kind = ModuleKind.Dll };
			new AssemblyDefUser("Created", new Version(1, 0, 0, 0)).Modules.Add(module);
			otherModule = new ModuleDefUser("Other.dll") { Kind = ModuleKind.Dll };
			type = new TypeDefUser("", "Holder", CorLib.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public };
			module.Types.Add(type);
		}

		// Found by mutation testing: a private scope method is only found if the option says so or if the
		// module that looks for it is the module of the type. Same as the runtime's access check (only code of
		// the member's module can use a private scope member), see ClrMemberRefResolutionRuleTests.
		[Fact]
		public void PrivateScopeMethodIsFoundWithTheOptionOrByItsOwnModule() {
			var signature = MethodSig.CreateStatic(CorLib.Void);
			var method = new MethodDefUser("Method", signature, MethodImplAttributes.IL, MethodAttributes.PrivateScope | MethodAttributes.Static);
			type.Methods.Add(method);

			Assert.Null(type.FindMethod("Method", signature));
			Assert.Null(type.FindMethod("Method", signature, 0, otherModule));
			Assert.Null(type.FindMethod("Method", signature, SigComparerOptions.PrivateScopeFieldIsComparable));
			Assert.Same(method, type.FindMethod("Method", signature, SigComparerOptions.PrivateScopeMethodIsComparable));
			Assert.Same(method, type.FindMethod("Method", signature, SigComparerOptions.PrivateScopeMethodIsComparable, otherModule));
			Assert.Same(method, type.FindMethod("Method", signature, 0, module));

			// Any other method is found
			method.Access = MethodAttributes.Private;
			Assert.Same(method, type.FindMethod("Method", signature));
			Assert.Same(method, type.FindMethod("Method", signature, 0, otherModule));
		}

		// Found by mutation testing: the same for a private scope field
		[Fact]
		public void PrivateScopeFieldIsFoundWithTheOptionOrByItsOwnModule() {
			var signature = new FieldSig(CorLib.Int32);
			var field = new FieldDefUser("Field", signature, FieldAttributes.PrivateScope | FieldAttributes.Static);
			type.Fields.Add(field);

			Assert.Null(type.FindField("Field", signature));
			Assert.Null(type.FindField("Field", signature, 0, otherModule));
			Assert.Null(type.FindField("Field", signature, SigComparerOptions.PrivateScopeMethodIsComparable));
			Assert.Same(field, type.FindField("Field", signature, SigComparerOptions.PrivateScopeFieldIsComparable));
			Assert.Same(field, type.FindField("Field", signature, SigComparerOptions.PrivateScopeFieldIsComparable, otherModule));
			Assert.Same(field, type.FindField("Field", signature, 0, module));

			// Any other field is found
			field.Access = FieldAttributes.Private;
			Assert.Same(field, type.FindField("Field", signature));
			Assert.Same(field, type.FindField("Field", signature, 0, otherModule));
		}

		// Found by mutation testing: nothing is found if there's no name (null is otherwise the same as an
		// empty name) or no signature (or event type), not even a member that has none
		[Fact]
		public void MemberIsNotFoundWithoutANameOrWithoutASignature() {
			var fieldSig = new FieldSig(CorLib.Int32);
			var propertySig = PropertySig.CreateInstance(CorLib.Int32);
			var eventType = CorLib.GetTypeRef("System", "EventHandler");
			type.Fields.Add(new FieldDefUser("", fieldSig, FieldAttributes.Public));
			type.Events.Add(new EventDefUser("", eventType));
			type.Properties.Add(new PropertyDefUser("", propertySig));
			type.Events.Add(new EventDefUser("Event", null));

			Assert.Null(type.FindField(null, fieldSig));
			Assert.Null(type.FindEvent(null, eventType));
			Assert.Null(type.FindProperty(null, propertySig));
			Assert.Null(type.FindField(new UTF8String((byte[])null!), fieldSig));
			Assert.Null(type.FindEvent(new UTF8String((byte[])null!), eventType));
			Assert.Null(type.FindProperty(new UTF8String((byte[])null!), propertySig));
			Assert.Null(type.FindField("", null));
			Assert.Null(type.FindEvent("", null));
			Assert.Null(type.FindEvent("Event", null));
			Assert.Null(type.FindProperty("", null));
			// They are found by the empty name
			Assert.NotNull(type.FindField("", fieldSig));
			Assert.NotNull(type.FindEvent("", eventType));
			Assert.NotNull(type.FindProperty("", propertySig));
		}

		// Found by mutation testing: only a constructor is the default constructor, not a method without
		// parameters that is after it. Same as the runtime, see ClrMemberRefResolutionRuleTests.
		[Fact]
		public void DefaultConstructorIsAConstructor() {
			var constructor = new MethodDefUser(".ctor", MethodSig.CreateInstance(CorLib.Void), MethodImplAttributes.IL,
				MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);
			type.Methods.Add(constructor);
			type.Methods.Add(new MethodDefUser("Method", MethodSig.CreateInstance(CorLib.Void), MethodImplAttributes.IL, MethodAttributes.Public));

			Assert.Same(constructor, type.FindDefaultConstructor());
		}

		// Found by mutation testing: the locals of the created static constructor are initialized (the same
		// flag that a compiler writes), and the message if the type has no module
		[Fact]
		public void CreatedStaticConstructor() {
			var staticConstructor = type.FindOrCreateStaticConstructor();
			Assert.True(staticConstructor.Body!.InitLocals);
			Assert.Equal(MethodImplAttributes.IL | MethodImplAttributes.Managed, staticConstructor.ImplAttributes);
			Assert.Same(staticConstructor, type.FindOrCreateStaticConstructor());

			var typeWithoutModule = new TypeDefUser("NoModule");
			var exception = Assert.Throws<InvalidOperationException>(() => typeWithoutModule.FindOrCreateStaticConstructor());
			Assert.Equal("Can't create the .cctor: the type must be added to a module first", exception.Message);
		}

		// Resolves every type reference to a new type, whose base type is a type reference, and counts how often it's asked
		sealed class NewTypeResolver : IResolver {
			public int Count;

			public bool ProjectWinMDRefs { get; set; }
			public bool TypeRefCanReferenceGlobalType { get; set; }

			public TypeDef? Resolve(TypeRef? typeRef, ModuleDef? sourceModule) {
				// A lot more than the limit, see the test
				if (++Count > 3000)
					throw new InvalidOperationException("The base types were read too many times");
				return new TypeDefUser("", "Type" + Count, typeRef);
			}

			public IMemberForwarded? Resolve(MemberRef? memberRef) => null;
		}

		// Found by mutation testing: the methods that also search the base types stop after 1000 types. Every
		// base type is a new type, so the chain has no end and isn't a cycle (it's found sooner, see BaseTypeCycleTests).
		// The runtime has no limit for the number of base types.
		[Theory]
		[InlineData("method by name")]
		[InlineData("method by signature")]
		[InlineData("field by name")]
		[InlineData("field by signature")]
		[InlineData("event by name")]
		[InlineData("event by type")]
		[InlineData("property by name")]
		[InlineData("property by signature")]
		public void BaseTypeSearchStopsAfter1000Types(string search) {
			var resolver = new NewTypeResolver();
			module.Context = new ModuleContext(resolver);
			var derived = new TypeDefUser("", "Derived", new TypeRefUser(module, "", "Base", module));
			module.Types.Add(derived);
			object? found = search switch {
				"method by name" => derived.FindMethodCheckBaseType("Missing"),
				"method by signature" => derived.FindMethodCheckBaseType("Missing", MethodSig.CreateStatic(CorLib.Void)),
				"field by name" => derived.FindFieldCheckBaseType("Missing"),
				"field by signature" => derived.FindFieldCheckBaseType("Missing", new FieldSig(CorLib.Int32)),
				"event by name" => derived.FindEventCheckBaseType("Missing"),
				"event by type" => derived.FindEventCheckBaseType("Missing", CorLib.Object.TypeDefOrRef),
				"property by name" => derived.FindPropertyCheckBaseType("Missing"),
				"property by signature" => derived.FindPropertyCheckBaseType("Missing", PropertySig.CreateStatic(CorLib.Int32)),
				_ => throw new ArgumentOutOfRangeException(nameof(search)),
			};
			Assert.Null(found);
			// The base type of every type that was searched was read
			Assert.Equal(1000, resolver.Count);
		}
	}
}
