// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.DotNet;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The lists of the object model know their owner: adding a method to <see cref="TypeDef.Methods"/> sets
	/// <see cref="MethodDef.DeclaringType"/>, removing it resets it, and something that already has an owner
	/// can't be added to another list. A call that throws must not change anything.
	/// </summary>
	public class CollectionOwnerTests {
		static MethodDefUser CreateMethod(string name) => new MethodDefUser(name, MethodSig.CreateStatic(null));

		[Fact]
		public void AddSetsTheOwnerAndRemoveResetsIt() {
			var type = new TypeDefUser("Type");
			var method = CreateMethod("M");

			type.Methods.Add(method);
			Assert.Same(type, method.DeclaringType);

			Assert.True(type.Methods.Remove(method));
			Assert.Null(method.DeclaringType);
		}

		[Fact]
		public void SettingTheOwnerAddsToTheList() {
			var type = new TypeDefUser("Type");
			var method = CreateMethod("M");

			method.DeclaringType = type;
			Assert.Same(method, Assert.Single(type.Methods));

			method.DeclaringType = null;
			Assert.Empty(type.Methods);
		}

		// Setting the declaring type of a field moves it from the list of its type to the list of the new type
		[Fact]
		public void SettingTheDeclaringTypeOfAFieldMovesIt() {
			var first = new TypeDefUser("First");
			var second = new TypeDefUser("Second");
			var field = new FieldDefUser("F", new FieldSig(null));

			field.DeclaringType = first;
			Assert.Same(field, Assert.Single(first.Fields));
			field.DeclaringType = first;
			Assert.Single(first.Fields);

			field.DeclaringType = second;
			Assert.Empty(first.Fields);
			Assert.Same(field, Assert.Single(second.Fields));
			Assert.Same(second, field.DeclaringType);

			field.DeclaringType = null;
			Assert.Empty(second.Fields);
			Assert.Null(field.DeclaringType);
		}

		[Fact]
		public void ItemWithAnOwnerCanNotBeAddedToAnotherList() {
			var owner = new TypeDefUser("Owner");
			var other = new TypeDefUser("Other");
			var method = CreateMethod("M");
			owner.Methods.Add(method);

			Assert.Throws<InvalidOperationException>(() => other.Methods.Add(method));

			Assert.Same(owner, method.DeclaringType);
			Assert.Empty(other.Methods);
			Assert.Same(method, Assert.Single(owner.Methods));
		}

		[Fact]
		public void ClearResetsTheOwnerOfAllItems() {
			var type = new TypeDefUser("Type");
			var first = CreateMethod("First");
			var second = CreateMethod("Second");
			type.Methods.Add(first);
			type.Methods.Add(second);

			type.Methods.Clear();

			Assert.Null(first.DeclaringType);
			Assert.Null(second.DeclaringType);
		}

		// Fixed in 43005650: the item got an owner although it wasn't inserted
		[Theory, InlineData(-1), InlineData(2)]
		public void InsertWithAnInvalidIndexDoesNotSetTheOwner(int index) {
			var type = new TypeDefUser("Type");
			type.Methods.Add(CreateMethod("Existing"));
			var method = CreateMethod("M");

			Assert.Throws<ArgumentOutOfRangeException>(() => type.Methods.Insert(index, method));

			Assert.Null(method.DeclaringType);
			Assert.Single(type.Methods);
		}

		// Fixed in a9aeabdd: the old item lost its owner although it was still in the list
		[Fact]
		public void ReplacingAnItemWithOneThatHasAnOwnerChangesNothing() {
			var type = new TypeDefUser("Type");
			var oldMethod = CreateMethod("Old");
			type.Methods.Add(oldMethod);
			var other = new TypeDefUser("Other");
			var ownedMethod = CreateMethod("Owned");
			other.Methods.Add(ownedMethod);

			Assert.Throws<InvalidOperationException>(() => type.Methods[0] = ownedMethod);

			Assert.Same(oldMethod, type.Methods[0]);
			Assert.Same(type, oldMethod.DeclaringType);
			Assert.Same(other, ownedMethod.DeclaringType);
		}

		[Fact]
		public void ReplacingAnItemMovesTheOwner() {
			var type = new TypeDefUser("Type");
			var oldMethod = CreateMethod("Old");
			var newMethod = CreateMethod("New");
			type.Methods.Add(oldMethod);

			type.Methods[0] = newMethod;

			Assert.Null(oldMethod.DeclaringType);
			Assert.Same(type, newMethod.DeclaringType);
		}

		[Fact]
		public void ReplacingAnItemWithItselfKeepsTheOwner() {
			var type = new TypeDefUser("Type");
			var method = CreateMethod("M");
			type.Methods.Add(method);

			type.Methods[0] = method;

			Assert.Same(type, method.DeclaringType);
		}

		[Fact]
		public void TypeAddedToAModuleGetsTheModule() {
			var module = new ModuleDefUser("Module.dll");
			var type = new TypeDefUser("Type");
			var nested = new TypeDefUser("Nested");
			type.NestedTypes.Add(nested);

			module.Types.Add(type);
			Assert.Same(module, type.Module);
			Assert.Same(module, nested.Module);
			Assert.Same(type, nested.DeclaringType);

			module.Types.Remove(type);
			Assert.Null(type.Module);
			Assert.Null(nested.Module);
		}

		// Fixed in 44e1e969: a nested type that was read from a file still returned the file's module
		[Fact]
		public void ClearingNestedTypesResetsTheirModule() {
			var image = CSharpCompiler.Compile("public class Outer { public class Inner { } }").Image;
			using (var module = ModuleDefMD.Load(image)) {
				var outer = module.Find("Outer", isReflectionName: true)!;
				var inner = Assert.Single(outer.NestedTypes);

				outer.NestedTypes.Clear();

				Assert.Null(inner.DeclaringType);
				Assert.Null(inner.Module);
			}
		}

		[Fact]
		public void RemovingANestedTypeResetsItsModule() {
			var image = CSharpCompiler.Compile("public class Outer { public class Inner { } }").Image;
			using (var module = ModuleDefMD.Load(image)) {
				var outer = module.Find("Outer", isReflectionName: true)!;
				var inner = Assert.Single(outer.NestedTypes);

				outer.NestedTypes.Remove(inner);

				Assert.Null(inner.DeclaringType);
				Assert.Null(inner.Module);
			}
		}

		// Every list of a type that owns its items: an item that another type owns can't be added, and Clear()
		// resets the owner of all items
		public static TheoryData<string> TypeLists => new TheoryData<string> { "Fields", "Methods", "Events", "Properties", "GenericParameters", "NestedTypes" };

		static object CreateItem(string list, string name) => list switch {
			"Fields" => new FieldDefUser(name, new FieldSig(new ModuleDefUser().CorLibTypes.Int32)),
			"Methods" => CreateMethod(name),
			"Events" => new EventDefUser(name, null),
			"Properties" => new PropertyDefUser(name, null),
			"GenericParameters" => new GenericParamUser(0, GenericParamAttributes.NonVariant, name),
			"NestedTypes" => new TypeDefUser(name),
			_ => throw new ArgumentException(list),
		};

		// The lists have different item types: these are the operations that the tests need
		sealed class AnyList {
			public Action<object> Add = null!;
			public Action Clear = null!;
			public Func<int> Count = null!;
		}

		static AnyList Wrap<T>(IList<T> list) => new AnyList { Add = a => list.Add((T)a), Clear = list.Clear, Count = () => list.Count };

		static AnyList GetList(TypeDef type, string list) => list switch {
			"Fields" => Wrap(type.Fields),
			"Methods" => Wrap(type.Methods),
			"Events" => Wrap(type.Events),
			"Properties" => Wrap(type.Properties),
			"GenericParameters" => Wrap(type.GenericParameters),
			"NestedTypes" => Wrap(type.NestedTypes),
			_ => throw new ArgumentException(list),
		};

		static object? GetOwner(object item) => item switch {
			FieldDef a => a.DeclaringType,
			MethodDef a => a.DeclaringType,
			EventDef a => a.DeclaringType,
			PropertyDef a => a.DeclaringType,
			GenericParam a => a.Owner,
			TypeDef a => a.DeclaringType,
			_ => throw new ArgumentException(),
		};

		[Theory, MemberData(nameof(TypeLists))]
		public void AnItemOfAnotherTypeCanNotBeAdded(string list) {
			var owner = new TypeDefUser("Owner");
			var other = new TypeDefUser("Other");
			var item = CreateItem(list, "Item");
			GetList(owner, list).Add(item);

			Assert.Throws<InvalidOperationException>(() => GetList(other, list).Add(item));

			Assert.Same(owner, GetOwner(item));
			Assert.Equal(0, GetList(other, list).Count());
		}

		[Theory, MemberData(nameof(TypeLists))]
		public void ClearResetsTheOwnerOfTheItemsOfAType(string list) {
			var type = new TypeDefUser("Type");
			var first = CreateItem(list, "First");
			var second = CreateItem(list, "Second");
			GetList(type, list).Add(first);
			GetList(type, list).Add(second);

			GetList(type, list).Clear();

			Assert.Equal(0, GetList(type, list).Count());
			Assert.Null(GetOwner(first));
			Assert.Null(GetOwner(second));
		}

		// A type of a module can't be a nested type
		[Fact]
		public void ATypeOfAModuleCanNotBeANestedType() {
			var module = new ModuleDefUser("Module");
			var type = new TypeDefUser("Ns", "Type");
			module.Types.Add(type);

			Assert.Throws<InvalidOperationException>(() => new TypeDefUser("Outer").NestedTypes.Add(type));
			Assert.Same(module, type.Module);
		}

		// Setting DeclaringType adds the type to the nested types of its new declaring type and removes it from the
		// old one. Setting the same declaring type again changes nothing.
		[Fact]
		public void SettingTheDeclaringTypeMovesANestedType() {
			var first = new TypeDefUser("First");
			var second = new TypeDefUser("Second");
			var nested = new TypeDefUser("Nested");

			nested.DeclaringType = first;
			nested.DeclaringType = first;
			Assert.Same(nested, Assert.Single(first.NestedTypes));

			nested.DeclaringType = second;
			Assert.Empty(first.NestedTypes);
			Assert.Same(nested, Assert.Single(second.NestedTypes));
			Assert.Same(second, nested.DeclaringTypeOrThrow);
			Assert.Same(second, ((IMemberRef)nested).DeclaringType);
			Assert.Same(second, ((IMemberRef)nested).DeclaringTypeOrThrow);

			nested.DeclaringType = null;
			Assert.Empty(second.NestedTypes);
			Assert.ThrowsAny<InvalidOperationException>(() => nested.DeclaringTypeOrThrow);
		}

		// The lists of a method and of a generic parameter own their items too: an item of another owner can't be
		// added, Remove() and Clear() reset the owner
		public static TheoryData<string> OtherLists => new TheoryData<string> { "MethodGenericParameters", "ParamDefs", "GenericParamConstraints" };

		static object CreateOwner(string list) => list == "GenericParamConstraints" ? new GenericParamUser(0, GenericParamAttributes.NonVariant, "T") : CreateMethod("Owner");

		static object CreateOtherItem(string list) => list switch {
			"MethodGenericParameters" => new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"),
			"ParamDefs" => new ParamDefUser("p", 1),
			"GenericParamConstraints" => new GenericParamConstraintUser(new TypeRefUser(null, "Ns", "Constraint")),
			_ => throw new ArgumentException(list),
		};

		sealed class RemovableList {
			public Action<object> Add = null!;
			public Func<object, bool> Remove = null!;
			public Action Clear = null!;
			public Func<int> Count = null!;
		}

		static RemovableList WrapRemovable<T>(IList<T> list) => new RemovableList { Add = a => list.Add((T)a), Remove = a => list.Remove((T)a), Clear = list.Clear, Count = () => list.Count };

		static RemovableList GetOtherList(object owner, string list) => list switch {
			"MethodGenericParameters" => WrapRemovable(((MethodDef)owner).GenericParameters),
			"ParamDefs" => WrapRemovable(((MethodDef)owner).ParamDefs),
			"GenericParamConstraints" => WrapRemovable(((GenericParam)owner).GenericParamConstraints),
			_ => throw new ArgumentException(list),
		};

		static object? GetOtherOwner(object item) => item switch {
			GenericParam a => a.Owner,
			ParamDef a => a.DeclaringMethod,
			GenericParamConstraint a => a.Owner,
			_ => throw new ArgumentException(),
		};

		[Theory, MemberData(nameof(OtherLists))]
		public void AnItemOfAnotherMethodOrGenericParameterCanNotBeAdded(string list) {
			var owner = CreateOwner(list);
			var other = CreateOwner(list);
			var item = CreateOtherItem(list);
			GetOtherList(owner, list).Add(item);

			Assert.Throws<InvalidOperationException>(() => GetOtherList(other, list).Add(item));

			Assert.Same(owner, GetOtherOwner(item));
			Assert.Equal(0, GetOtherList(other, list).Count());
		}

		[Theory, MemberData(nameof(OtherLists))]
		public void RemoveAndClearResetTheOwnerOfTheItemsOfAMethodOrGenericParameter(string list) {
			var owner = CreateOwner(list);
			var first = CreateOtherItem(list);
			var second = CreateOtherItem(list);
			var items = GetOtherList(owner, list);
			items.Add(first);
			items.Add(second);

			Assert.True(items.Remove(first));
			Assert.Null(GetOtherOwner(first));
			Assert.Same(owner, GetOtherOwner(second));
			items.Clear();

			Assert.Equal(0, items.Count());
			Assert.Null(GetOtherOwner(second));
		}

		// Removing a generic parameter of a type resets its owner
		[Fact]
		public void RemovingAGenericParameterOfATypeResetsItsOwner() {
			var type = new TypeDefUser("Type");
			var genericParam = new GenericParamUser(0, GenericParamAttributes.NonVariant, "T");
			type.GenericParameters.Add(genericParam);

			Assert.True(type.GenericParameters.Remove(genericParam));

			Assert.Null(genericParam.Owner);
		}
	}
}
