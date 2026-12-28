// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// If the TypeDef rids are preserved and a type was removed, the writer adds a dummy type in its row (namespace
	/// "dummy"). If members were removed, it adds a type in the namespace "dummy_ptr" that owns their rows. Their
	/// names are GUIDs ("{...}"), so they can't be the names of real types.
	/// </summary>
	public class DummyTypeNameTests {
		const string Source = @"
public class First { public void Removed() { } public void Kept() { } }
public class Second { }
public class Third { }
";

		static readonly Lazy<byte[]> original = new(() => CSharpCompiler.Compile(Source).Image);

		// Removes Second and First.Removed() and writes the module with PreserveAll
		static byte[] WriteWithoutSecond(Guid? mvid = null) {
			using var module = ModuleDefMD.Load(original.Value);
			if (mvid is not null)
				module.Mvid = mvid;
			module.Types.Remove(module.Find("Second", isReflectionName: true)!);
			var first = module.Find("First", isReflectionName: true)!;
			first.Methods.Remove(first.FindMethod("Removed")!);
			var options = new ModuleWriterOptions(module);
			options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
			var stream = new MemoryStream();
			module.Write(stream, options);
			return stream.ToArray();
		}

		static string[] GetDummyTypeNames(byte[] image) {
			using var module = ModuleDefMD.Load(image);
			// The name of the dummy ptr type's namespace is "dummy_ptr"
			return [.. module.Types.Where(a => UTF8String.ToSystemString(a.Namespace) is "dummy" or "dummy_ptr").Select(a => a.Name.String)];
		}

		// Fixed in this commit: the names were Guid.NewGuid(), so the same module was written to other bytes every time
		[Fact]
		public void AModuleWithDummyTypesIsWrittenToTheSameBytesEveryTime() {
			var image = WriteWithoutSecond();
			var names = GetDummyTypeNames(image);
			Assert.Equal(2, names.Length);
			// "{xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx}" (new Guid() throws if it isn't a GUID)
			Assert.All(names, a => Assert.Equal(a, new Guid(a).ToString("B")));
			Assert.NotEqual(names[0], names[1]);
			using (var module = ModuleDefMD.Load(image)) {
				// The dummy type has the rid of the removed type
				Assert.Equal("dummy", module.ResolveTypeDef(GetRid("Second"))!.Namespace);
				Assert.Equal(GetRid("Third"), module.Find("Third", isReflectionName: true)!.Rid);
			}

			Assert.Equal(image, WriteWithoutSecond());
		}

		// The names depend on the module's MVID, so the dummy types of two modules aren't the same types
		[Fact]
		public void ModulesWithOtherMvidsGetOtherNames() {
			var a = GetDummyTypeNames(WriteWithoutSecond(new Guid("11111111-2222-3333-4444-555555555555")));
			var b = GetDummyTypeNames(WriteWithoutSecond(new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa")));
			Assert.Empty(a.Intersect(b));
		}

		static byte[] Write(byte[] image, bool preserve, Action<ModuleDefMD> edit) {
			using var module = ModuleDefMD.Load(image);
			edit(module);
			var options = new ModuleWriterOptions(module);
			if (preserve)
				options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
			var stream = new MemoryStream();
			module.Write(stream, options);
			return stream.ToArray();
		}

		// Fixed in this commit: the name only depended on the MVID and the rid, so a module with dummy types that was
		// changed and written again got another dummy type with the same name
		[Fact]
		public void DummyPtrTypesOfTwoWritesHaveDifferentNames() {
			var image = WriteWithoutSecond();
			Action<ModuleDefMD> edit = module => {
				var first = module.Find("First", isReflectionName: true)!;
				first.Methods.Remove(first.FindMethod("Kept")!);
			};
			var image2 = Write(image, preserve: true, edit);
			using (var module = ModuleDefMD.Load(image2))
				Assert.Equal(2, module.Types.Count(a => a.Namespace == "dummy_ptr"));
			var names = GetDummyTypeNames(image2);
			Assert.Equal(3, names.Length);
			Assert.Equal(names.Length, names.Distinct().Count());
			Assert.All(GetDummyTypeNames(image), a => Assert.Contains(a, names));
			// Still deterministic
			Assert.Equal(image2, Write(image, preserve: true, edit));
		}

		// A write that doesn't preserve the rids can move a dummy type to another rid, and then the type that gets its
		// old rid is removed
		[Fact]
		public void DummyTypeThatWasMovedToAnotherRidKeepsItsNameForItself() {
			var image = WriteWithoutSecond();
			uint rid = GetRid("Second");
			image = Write(image, preserve: false, module => module.Types.Remove(module.Find("First", isReflectionName: true)!));
			image = Write(image, preserve: true, module => {
				Assert.Equal("dummy", module.ResolveTypeDef(rid - 1)!.Namespace);
				module.Types.Remove(module.ResolveTypeDef(rid)!);
			});
			using (var module = ModuleDefMD.Load(image))
				Assert.Equal(2, module.Types.Count(a => a.Namespace == "dummy"));
			var names = GetDummyTypeNames(image);
			Assert.Equal(names.Length, names.Distinct().Count());
		}

		// The rid is hashed, 4 bytes: a rid of more than 255 was an OverflowException in a checked build (found by the
		// fuzzer)
		[Fact]
		public void DummyTypeWithABigRid() {
			var image = Write(original.Value, preserve: false, module => {
				for (int i = 0; i < 0x400; i++)
					module.Types.Add(new TypeDefUser("Many", "Type" + i, module.CorLibTypes.Object.TypeDefOrRef));
			});
			uint[] rids = [0x100, 0x1FF, 0x3FF];

			image = Write(image, preserve: true, module => {
				foreach (var type in rids.Select(module.ResolveTypeDef).ToArray())
					module.Types.Remove(type!);
			});

			using (var module = ModuleDefMD.Load(image))
				Assert.All(rids, rid => Assert.Equal("dummy", module.ResolveTypeDef(rid)!.Namespace));
			Assert.Equal(rids.Length, GetDummyTypeNames(image).Distinct().Count());
		}

		static uint GetRid(string typeName) {
			using var module = ModuleDefMD.Load(original.Value);
			return module.Find(typeName, isReflectionName: true)!.Rid;
		}
	}
}
