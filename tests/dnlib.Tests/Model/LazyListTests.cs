// dnlib: See LICENSE.txt for more info

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using dnlib.DotNet;
using dnlib.Utils;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The lists of the object model (<c>LazyList</c>) read their items from the file the first time they're used.
	/// A list can't be changed while it's enumerated.
	/// </summary>
	public class LazyListTests {
		static readonly Lazy<ModuleDefMD> module = new(() => ModuleDefMD.Load(Fixtures.Fixtures.Features.Image));

		[Fact]
		public void AListThatIsChangedWhileItIsEnumeratedThrows() {
			var type = new TypeDefUser("Type");
			type.Fields.Add(new FieldDefUser("First"));
			type.Fields.Add(new FieldDefUser("Second"));

			Assert.Throws<InvalidOperationException>(() => {
				foreach (var field in type.Fields)
					type.Fields.Add(new FieldDefUser("Added"));
			});
		}

		[Fact]
		public void TheEnumeratorCanNotBeReset() {
			var type = new TypeDefUser("Type");
			type.Fields.Add(new FieldDefUser("Field"));
			IEnumerator enumerator = type.Fields.GetEnumerator();

			Assert.True(enumerator.MoveNext());
			Assert.Same(type.Fields[0], enumerator.Current);
			Assert.Throws<NotSupportedException>(() => enumerator.Reset());
		}

		// The items of a list of a module that was read are read when they're first used: the list has them all
		// and in the order of the file
		[Fact]
		public void TheItemsOfAReadListAreReadWhenTheyAreUsed() {
			var type = module.Value.GetTypes().First(a => a.Methods.Count > 3);
			var methods = type.Methods;

			var last = methods[methods.Count - 1];
			Assert.Equal(methods.Count - 1, methods.IndexOf(last));
			Assert.Contains(last, methods);
			var methodsCopy = methods.ToList();
			Assert.Equal([.. methods.OrderBy(a => a.Rid)], methodsCopy);
			var copy = new MethodDef[methods.Count + 1];
			methods.CopyTo(copy, 1);
			Assert.Same(methods[0], copy[1]);
		}

		// A list with lazy items ("item0", "item1", ...) that counts how many times each item is read. The
		// strings are interned: the list finds an item by reference, like the lists of a module.
		static LazyList<string, string> CreateLazyList(int length, int[] readCounts) =>
			new(length, "item", (context, index) => {
				readCounts[index]++;
				return string.Intern(context + index);
			});

		[Fact]
		public void ALazyItemIsReadOnceAndOnlyWhenItIsUsed() {
			var readCounts = new int[4];
			var list = CreateLazyList(4, readCounts);

			Assert.Equal(4, list.Count);
			Assert.Equal(new[] { 0, 0, 0, 0 }, readCounts);
			Assert.Equal("item2", list[2]);
			Assert.Equal("item2", list[2]);
			Assert.Equal(new[] { 0, 0, 1, 0 }, readCounts);
			Assert.Equal(new[] { "item0", "item1", "item2", "item3" }, list.ToArray());
			Assert.Equal(new[] { "item0", "item1", "item2", "item3" }, list.ToArray());
			Assert.Equal(new[] { 1, 1, 1, 1 }, readCounts);
		}

		[Fact]
		public void ALazyItemThatIsReplacedOrRemovedIsNotRead() {
			var readCounts = new int[5];
			var list = CreateLazyList(5, readCounts);

			list[1] = "new";
			list.RemoveAt(3);
			list.RemoveAt(3);
			Assert.Equal(new[] { 0, 0, 0, 0, 0 }, readCounts);
			Assert.Equal(new[] { "item0", "new", "item2" }, list.ToArray());
			Assert.Equal(new[] { 1, 0, 1, 0, 0 }, readCounts);

			list = CreateLazyList(5, readCounts);
			list.Clear();
			Assert.Empty(list);
			list.Add("added");
			Assert.Equal(new[] { "added" }, list.ToArray());
			Assert.Equal(new[] { 1, 0, 1, 0, 0 }, readCounts);
		}

		// A lazy item is the same item of the file wherever it is in the list when it's read
		[Fact]
		public void ALazyItemThatWasMovedIsStillTheSameItem() {
			var readCounts = new int[4];
			var list = CreateLazyList(4, readCounts);

			list.Insert(0, "first");
			list.RemoveAt(2);
			list.Insert(2, "middle");
			list.Add("last");
			Assert.Equal(new[] { 0, 0, 0, 0 }, readCounts);
			Assert.Equal(3, list.IndexOf(string.Intern("item" + 2)));
			Assert.Equal(new[] { "first", "item0", "middle", "item2", "item3", "last" }, list.ToArray());
			Assert.Equal(new[] { 1, 0, 1, 1 }, readCounts);
		}

		[Fact]
		public void AnIndexThatIsNotInTheListThrows() {
			var list = CreateLazyList(2, new int[2]);
			var empty = new LazyList<string>();

			Assert.Throws<ArgumentOutOfRangeException>(() => list[2]);
			Assert.Throws<ArgumentOutOfRangeException>(() => list[-1]);
			Assert.Throws<ArgumentOutOfRangeException>(() => list[2] = "a");
			Assert.Throws<ArgumentOutOfRangeException>(() => list.RemoveAt(2));
			Assert.Throws<ArgumentOutOfRangeException>(() => list.Insert(3, "a"));
			Assert.Throws<ArgumentOutOfRangeException>(() => empty[0]);
			Assert.Throws<ArgumentOutOfRangeException>(() => empty.RemoveAt(0));
			Assert.Throws<ArgumentNullException>(() => empty.Add(null!));
			Assert.Throws<ArgumentNullException>(() => list[0] = null!);
			Assert.Equal(new[] { "item0", "item1" }, list.ToArray());
		}

		// Every operation gives the same result as a List<T> with the items of the file, whatever
		// the order of the operations is and whether a lazy item has been read or not
		[Theory]
		[InlineData(1)]
		[InlineData(2)]
		[InlineData(3)]
		[InlineData(4)]
		[InlineData(5)]
		public void ALazyListIsTheSameAsAListWithAllItems(int seed) {
			var random = new Random(seed);
			for (int round = 0; round < 200; round++) {
				int length = random.Next(0, 12);
				var readCounts = new int[length];
				var list = CreateLazyList(length, readCounts);
				var expected = Enumerable.Range(0, length).Select(a => "item" + a).ToList();
				int added = 0;
				for (int step = 0; step < 30; step++) {
					int index = random.Next(0, expected.Count + 1);
					switch (random.Next(0, 10)) {
					case 0:
						list.Insert(index, string.Intern("new" + added));
						expected.Insert(index, "new" + added++);
						break;
					case 1:
						list.Add(string.Intern("new" + added));
						expected.Add("new" + added++);
						break;
					case 2:
					case 3:
						if (index < expected.Count) {
							list.RemoveAt(index);
							expected.RemoveAt(index);
						}
						break;
					case 4:
						if (index < expected.Count) {
							list[index] = string.Intern("new" + added);
							expected[index] = "new" + added++;
						}
						break;
					case 5:
					case 6:
						if (index < expected.Count)
							Assert.Equal(expected[index], list[index]);
						break;
					case 7: {
						string item = string.Intern(random.Next(0, 2) == 0 ? "item" + random.Next(0, 12) : "new" + random.Next(0, added + 1));
						Assert.Equal(expected.IndexOf(item), list.IndexOf(item));
						if (random.Next(0, 3) == 0)
							Assert.Equal(expected.Remove(item), list.Remove(item));
						break;
					}
					case 8:
						if (random.Next(0, 8) == 0) {
							list.Clear();
							expected.Clear();
						}
						break;
					default:
						if (random.Next(0, 4) == 0) {
							var listCopy = list.ToList();
							Assert.Equal(expected, listCopy);
						}
						break;
					}
					Assert.Equal(expected.Count, list.Count);
				}
				var copy = new string[expected.Count];
				list.CopyTo(copy, 0);
				Assert.Equal(expected, copy);
				var listCopy2 = new List<string>(list);
				Assert.Equal(expected, listCopy2);
				Assert.All(readCounts, a => Assert.InRange(a, 0, 1));
			}
		}

		// HasCustomAttributes doesn't create the collection of a row that was read from a file (most
		// rows have no custom attributes). It's the same answer as the collection's, before and after
		// the collection is created or changed.
		[Fact]
		public void HasCustomAttributesIsTheSameWithAndWithoutTheCollection() {
			using var module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			var all = new List<IHasCustomAttribute>();
			foreach (var type in module.GetTypes()) {
				all.Add(type);
				all.AddRange(type.Fields);
				all.AddRange(type.Methods);
				all.AddRange(type.Properties);
				all.AddRange(type.Events);
				all.AddRange(type.Interfaces);
				all.AddRange(type.GenericParameters);
				all.AddRange(type.GenericParameters.SelectMany(a => a.GenericParamConstraints));
				all.AddRange(type.DeclSecurities);
				foreach (var method in type.Methods) {
					all.AddRange(method.ParamDefs);
					all.AddRange(method.GenericParameters);
					all.AddRange(method.DeclSecurities);
				}
			}
			var before = all.Select(a => a.HasCustomAttributes).ToArray();
			Assert.Contains(true, before);
			Assert.Contains(false, before);
			Assert.Equal(all.Select(a => a.CustomAttributes.Count > 0), before);
			Assert.Equal(before, all.Select(a => a.HasCustomAttributes));
			foreach (var kind in all.GroupBy(a => a.GetType()))
				Assert.Contains(kind, a => !a.HasCustomAttributes || a is TypeDef || a is MethodDef || a is FieldDef);

			// A row without custom attributes that gets one, with or without having read the collection
			using var module2 = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			var ctor = module2.GetTypes().SelectMany(a => a.Methods).First(a => a.IsInstanceConstructor && a.MethodSig!.Params.Count == 0);
			var method2 = module2.GetTypes().SelectMany(a => a.Methods).First(a => !a.HasCustomAttributes);
			method2.CustomAttributes.Add(new CustomAttribute(ctor));
			Assert.True(method2.HasCustomAttributes);
			method2.CustomAttributes.Clear();
			Assert.False(method2.HasCustomAttributes);
			var method3 = module2.GetTypes().SelectMany(a => a.Methods).First(a => a.HasCustomAttributes);
			method3.CustomAttributes.Clear();
			Assert.False(method3.HasCustomAttributes);
		}

		// HasGenericParameters and HasDeclSecurities of a type or method that was read from a file don't
		// create the list if the file has no rows for it. Same answer as the list's, before and after
		// the list is created or changed, and when they're asked again.
		[Fact]
		public void HasGenericParametersAndHasDeclSecuritiesAreTheSameWithAndWithoutTheList() {
			using var module = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			var types = module.GetTypes().ToList();
			var methods = types.SelectMany(a => a.Methods).ToList();
			for (int i = 0; i < 2; i++) {
				Assert.Contains(types, a => a.HasGenericParameters);
				Assert.Contains(types, a => !a.HasGenericParameters);
				Assert.Contains(methods, a => a.HasGenericParameters);
				Assert.Contains(methods, a => !a.HasGenericParameters);
			}
			var typeAnswers = types.Select(a => (a.HasGenericParameters, a.HasDeclSecurities)).ToArray();
			var methodAnswers = methods.Select(a => (a.HasGenericParameters, a.HasDeclSecurities)).ToArray();
			Assert.Equal(types.Select(a => (a.GenericParameters.Count > 0, a.DeclSecurities.Count > 0)), typeAnswers);
			Assert.Equal(methods.Select(a => (a.GenericParameters.Count > 0, a.DeclSecurities.Count > 0)), methodAnswers);
			Assert.Equal(typeAnswers, types.Select(a => (a.HasGenericParameters, a.HasDeclSecurities)));
			Assert.Equal(methodAnswers, methods.Select(a => (a.HasGenericParameters, a.HasDeclSecurities)));

			// A row without any that gets one, after the answer was "no" and without reading the list first
			using var module2 = ModuleDefMD.Load(Fixtures.Fixtures.Features.Image);
			var method = module2.GetTypes().SelectMany(a => a.Methods).First(a => !a.HasGenericParameters && !a.HasDeclSecurities && !a.HasCustomAttributes);
			Assert.False(method.HasGenericParameters);
			method.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			Assert.True(method.HasGenericParameters);
			method.GenericParameters.Clear();
			Assert.False(method.HasGenericParameters);
			method.DeclSecurities.Add(new DeclSecurityUser());
			Assert.True(method.HasDeclSecurities);
			var ctor = module2.GetTypes().SelectMany(a => a.Methods).First(a => a.IsInstanceConstructor && a.MethodSig!.Params.Count == 0);
			method.CustomAttributes.Add(new CustomAttribute(ctor));
			Assert.True(method.HasCustomAttributes);
			var type = module2.GetTypes().First(a => !a.HasGenericParameters && !a.HasDeclSecurities);
			type.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			type.DeclSecurities.Add(new DeclSecurityUser());
			Assert.True(type.HasGenericParameters);
			Assert.True(type.HasDeclSecurities);
		}
	}
}
