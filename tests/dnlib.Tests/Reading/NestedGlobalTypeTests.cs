// dnlib: See LICENSE.txt for more info

using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// A NestedClass row can make the global type (TypeDef rid 1, <c>&lt;Module&gt;</c>) a nested type. The CLR
	/// (.NET 10) accepts it if the type has a nested visibility: rid 1 is still the module type (its module
	/// initializer runs) and reflection lists it as a nested type. dnlib ignores that NestedClass row and clears
	/// the nested visibility: the global type is always the first top-level type.
	/// </summary>
	public class NestedGlobalTypeTests {
		// The NestedClass row of B is changed to make <Module> a nested type of A
		static byte[] CreateFileWithNestedGlobalType(TypeAttributes globalTypeVisibility) {
			byte[] image;
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class A { public class B { } }").Image)) {
				var stream = new MemoryStream();
				module.Write(stream);
				image = stream.ToArray();
			}
			var patcher = new MetadataPatcher(image);
			Assert.Equal(1U, patcher.GetRowCount(Table.NestedClass));
			patcher.SetCell(Table.NestedClass, 1, "NestedClass", 1);
			patcher.SetCell(Table.NestedClass, 1, "EnclosingClass", patcher.FindRow(Table.TypeDef, "Name", "A"));
			uint flags = patcher.GetCell(Table.TypeDef, 1, "Flags");
			patcher.SetCell(Table.TypeDef, 1, "Flags", (flags & ~(uint)TypeAttributes.VisibilityMask) | (uint)globalTypeVisibility);
			// B is now a top-level type
			uint ridOfB = patcher.FindRow(Table.TypeDef, "Name", "B");
			flags = patcher.GetCell(Table.TypeDef, ridOfB, "Flags");
			patcher.SetCell(Table.TypeDef, ridOfB, "Flags", (flags & ~(uint)TypeAttributes.VisibilityMask) | (uint)TypeAttributes.Public);
			return patcher.ToArray();
		}

		static void AssertGlobalTypeIsNotNested(ModuleDef module, TypeAttributes expectedVisibility) {
			var globalType = module.GlobalType!;
			Assert.Same(module.Types[0], globalType);
			Assert.Equal(1U, globalType.Rid);
			Assert.Equal("<Module>", globalType.Name.String);
			Assert.Null(globalType.DeclaringType);
			Assert.Equal(expectedVisibility, globalType.Visibility);
			Assert.Empty(module.Find("A", isReflectionName: false)!.NestedTypes);
		}

		// Fixed in this commit: <Module> was a nested type of A, the rid 2 type was the global type, and a write made
		// it the new rid 1 type (with PreserveTypeDefRids, no TypeDef rid was preserved)
		[Theory]
		[InlineData(TypeAttributes.NestedPrivate, TypeAttributes.NotPublic)]
		[InlineData(TypeAttributes.NestedAssembly, TypeAttributes.NotPublic)]
		[InlineData(TypeAttributes.NestedPublic, TypeAttributes.Public)]
		public void TheGlobalTypeIsNeverANestedType(TypeAttributes visibility, TypeAttributes expectedVisibility) {
			var image = CreateFileWithNestedGlobalType(visibility);
			using var module = ModuleDefMD.Load(image);
			AssertGlobalTypeIsNotNested(module, expectedVisibility);
			uint ridOfA = module.Find("A", isReflectionName: false)!.Rid;

			foreach (bool preserveAll in new[] { false, true }) {
				var stream = new MemoryStream();
				var options = new ModuleWriterOptions(module);
				if (preserveAll)
					options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
				module.Write(stream, options);
				using var written = ModuleDefMD.Load(stream.ToArray());
				AssertGlobalTypeIsNotNested(written, expectedVisibility);
				Assert.Equal(0U, written.Metadata.GetNestedClassRid(1));
				if (preserveAll)
					Assert.Equal(ridOfA, written.Find("A", isReflectionName: false)!.Rid);
			}
		}

		// A nested visibility without a NestedClass row isn't changed
		[Fact]
		public void ANestedVisibilityWithoutANestedClassRowIsKept() {
			byte[] image;
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class A { }").Image)) {
				var stream = new MemoryStream();
				module.Write(stream);
				image = stream.ToArray();
			}
			var patcher = new MetadataPatcher(image);
			uint flags = patcher.GetCell(Table.TypeDef, 1, "Flags");
			patcher.SetCell(Table.TypeDef, 1, "Flags", (flags & ~(uint)TypeAttributes.VisibilityMask) | (uint)TypeAttributes.NestedPrivate);
			using var read = ModuleDefMD.Load(patcher.ToArray());
			Assert.Equal(TypeAttributes.NestedPrivate, read.GlobalType!.Visibility);
			Assert.Null(read.GlobalType.DeclaringType);
		}
	}
}
