// dnlib: See LICENSE.txt for more info

using System.IO;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// A <see cref="TypeDef"/> that was read from a file reads most of its rows when they're needed. These
	/// tests ask for one thing first, before anything else of the type was read.
	/// </summary>
	public class TypeDefLazyReadTests {
		const string Source = @"
public class Outer {
	public class Nested { }
	public event System.Action Changed { add { } remove { } }
}
public class Other {
	public static void Method() { }
}
";
		static readonly byte[] image = CSharpCompiler.Compile(Source).Image;

		// Found by mutation testing: the answer is the same the second time (the first time the type
		// remembers that the file has no DeclSecurity rows for it)
		[Fact]
		public void HasDeclSecuritiesIsFalseEveryTime() {
			using var module = ModuleDefMD.Load(image);
			var type = module.Find("Outer", isReflectionName: true)!;

			Assert.False(type.HasDeclSecurities);
			Assert.False(type.HasDeclSecurities);
			Assert.Empty(type.DeclSecurities);
			Assert.False(type.HasDeclSecurities);
		}

		// Found by mutation testing: only a top-level type has a module of its own (Module2), a nested type
		// gets it from its declaring type. Both orders: the module is read before and after the declaring type.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void NestedTypeHasNoModuleOfItsOwn(bool readDeclaringTypeFirst) {
			using var module = ModuleDefMD.Load(image);
			uint rid = new MetadataPatcher(image).FindRow(Table.TypeDef, "Name", "Nested");
			var nested = module.ResolveTypeDef(rid)!;
			if (readDeclaringTypeFirst)
				Assert.Equal("Outer", nested.DeclaringType!.Name.String);

			Assert.Null(nested.Module2);
			Assert.Same(module, nested.Module);
			Assert.Same(module, nested.DeclaringType!.Module2);
		}

		// Found by mutation testing: an accessor of an event knows what it is before the events of its
		// type were read
		[Fact]
		public void EventAccessorHasItsSemanticsAttributesBeforeTheEventIsRead() {
			using (var module = ModuleDefMD.Load(image)) {
				var type = module.Find("Outer", isReflectionName: true)!;
				Assert.Equal(MethodSemanticsAttributes.AddOn, type.FindMethod("add_Changed")!.SemanticsAttributes);
				Assert.Equal(MethodSemanticsAttributes.RemoveOn, type.FindMethod("remove_Changed")!.SemanticsAttributes);
			}
			using (var module = ModuleDefMD.Load(image)) {
				var type = module.Find("Outer", isReflectionName: true)!;
				Assert.True(type.FindMethod("remove_Changed")!.IsRemoveOn);
				Assert.True(type.FindMethod("add_Changed")!.IsAddOn);
				Assert.Equal(MethodSemanticsAttributes.None, type.FindMethod(".ctor")!.SemanticsAttributes);
			}
		}

		// A method of another type is an accessor of an event (the same rule as for a property): it can be a method of a base
		// type, see ClrMethodSemanticsRuleTests. The MethodSemantics row of add_Changed is changed to Other.Method.
		// Fixed in this commit: it was ignored, and the row wasn't written
		[Fact]
		public void MethodOfAnotherTypeIsAnAccessorOfAnEvent() {
			uint ridOfAdd, ridOfOtherMethod;
			using (var module = ModuleDefMD.Load(image)) {
				ridOfAdd = module.Find("Outer", isReflectionName: true)!.FindMethod("add_Changed")!.Rid;
				ridOfOtherMethod = module.Find("Other", isReflectionName: true)!.FindMethod("Method")!.Rid;
			}
			var patcher = new MetadataPatcher(image);
			uint row = 1;
			while (patcher.GetCell(Table.MethodSemantics, row, "Method") != ridOfAdd)
				row++;
			patcher.SetCell(Table.MethodSemantics, row, "Method", ridOfOtherMethod);

			using (var module = ModuleDefMD.Load(patcher.ToArray())) {
				var eventDef = module.Find("Outer", isReflectionName: true)!.FindEvent("Changed")!;
				Assert.Equal(ridOfOtherMethod, eventDef.AddMethod!.Rid);
				Assert.Equal("remove_Changed", eventDef.RemoveMethod!.Name.String);
				Assert.Null(eventDef.InvokeMethod);
				Assert.Empty(eventDef.OtherMethods);
			}
		}

		// Found by mutation testing: the NestedClass row of the global type (TypeDef rid 1) is ignored, and
		// a visibility that isn't a nested visibility is kept. (NestedGlobalTypeTests has the nested ones.)
		// The NestedClass row of Nested is changed to make <Module> a nested type of Outer.
		[Theory]
		[InlineData(TypeAttributes.NotPublic)]
		[InlineData(TypeAttributes.Public)]
		public void GlobalTypeWithANestedClassRowKeepsItsVisibility(TypeAttributes visibility) {
			byte[] written;
			using (var module = ModuleDefMD.Load(image)) {
				var stream = new MemoryStream();
				module.Write(stream);
				written = stream.ToArray();
			}
			var patcher = new MetadataPatcher(written);
			Assert.Equal(1U, patcher.GetRowCount(Table.NestedClass));
			patcher.SetCell(Table.NestedClass, 1, "NestedClass", 1);
			patcher.SetCell(Table.NestedClass, 1, "EnclosingClass", patcher.FindRow(Table.TypeDef, "Name", "Outer"));
			uint flags = patcher.GetCell(Table.TypeDef, 1, "Flags");
			patcher.SetCell(Table.TypeDef, 1, "Flags", (flags & ~(uint)TypeAttributes.VisibilityMask) | (uint)visibility);

			using (var module = ModuleDefMD.Load(patcher.ToArray())) {
				var globalType = module.GlobalType!;
				Assert.Equal(1U, globalType.Rid);
				Assert.Null(globalType.DeclaringType);
				Assert.Equal(visibility, globalType.Visibility);
			}
		}
	}
}
