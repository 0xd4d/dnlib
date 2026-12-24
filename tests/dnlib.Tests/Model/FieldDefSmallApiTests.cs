// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using dnlib.PE;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// Small members of <see cref="FieldDef"/> that no other test checked: the <c>Has*</c> properties, the
	/// values a subclass gives with the protected <c>Get*_NoLock()</c> methods, the custom debug infos of a
	/// field in a portable PDB and when the writer writes a <c>FieldRVA</c> row with RVA 0.
	/// </summary>
	public class FieldDefSmallApiTests {
		sealed class FieldWithRva : FieldDef {
			public int GetRvaCalls;

			protected override RVA GetRVA_NoLock() {
				GetRvaCalls++;
				return (RVA)0x1234;
			}

			public void CallResetRVA() => ResetRVA();
		}

		// Found by mutation testing: a field without custom debug infos, an ImplMap, an offset or a constant says so,
		// and a value that is set is the value that is read (the ImplMap was read again and lost)
		[Fact]
		public void HasPropertiesFollowTheValues() {
			var field = new FieldDefUser("Field", new FieldSig(new CorLibTypeSig(new TypeRefUser(null, "System", "Int32"), ElementType.I4)));

			Assert.False(field.HasCustomDebugInfos);
			Assert.False(field.HasImplMap);
			Assert.False(field.HasLayoutInfo);
			Assert.Equal(ElementType.End, field.ElementType);

			field.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(Guid.NewGuid(), new byte[] { 1 }));
			var implMap = new ImplMapUser(new ModuleRefUser(null, "native"), "Name", PInvokeAttributes.NoMangle);
			field.ImplMap = implMap;
			field.FieldOffset = 8;
			field.Constant = new ConstantUser(123L);

			Assert.True(field.HasCustomDebugInfos);
			Assert.True(field.HasImplMap);
			Assert.Same(implMap, field.ImplMap);
			Assert.True(field.HasLayoutInfo);
			Assert.Equal(ElementType.I8, field.ElementType);
		}

		// Found by mutation testing: a subclass is asked once for the RVA, and again after ResetRVA()
		[Fact]
		public void SubclassIsAskedOnceForTheRvaUntilItIsReset() {
			var field = new FieldWithRva();

			Assert.Equal((RVA)0x1234, field.RVA);
			Assert.Equal((RVA)0x1234, field.RVA);
			Assert.Equal(1, field.GetRvaCalls);

			field.RVA = (RVA)0x10;
			Assert.Equal((RVA)0x10, field.RVA);
			field.CallResetRVA();
			Assert.Equal((RVA)0x1234, field.RVA);
			Assert.Equal(2, field.GetRvaCalls);
		}

		// Found by mutation testing: the custom debug infos of a field are read from the portable PDB
		[Fact]
		public void CustomDebugInfosAreReadFromThePortablePdb() {
			var guid = new Guid("AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE");
			CompiledAssembly written;
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile("public class Holder { public int First; public int Second; }").Image)) {
				module.SetPdbState(new PdbState(module, PdbFileKind.PortablePDB));
				var second = module.Find("Holder", isReflectionName: true)!.FindField("Second")!;
				second.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(guid, new byte[] { 1, 2, 3 }));
				written = RoundTrip.WriteWithPortablePdb(module);
			}

			using (var module = RoundTrip.LoadWithPdb(written.Image, written.Pdb!)) {
				var type = module.Find("Holder", isReflectionName: true)!;
				Assert.False(type.FindField("First")!.HasCustomDebugInfos);
				var second = type.FindField("Second")!;
				Assert.True(second.HasCustomDebugInfos);
				var info = Assert.IsType<PdbUnknownCustomDebugInfo>(Assert.Single(second.CustomDebugInfos));
				Assert.Equal(guid, info.Guid);
				Assert.Equal(new byte[] { 1, 2, 3 }, info.Data);
			}
		}

		// Found by mutation testing: a field with the HasFieldRVA flag, RVA 0 and no value is written with a FieldRVA
		// row (RVA 0), whether it was read with a row (its value was then removed) or without the flag (it was then set)
		[Fact]
		public void FieldWithTheRvaFlagAndNoValueGetsAFieldRvaRow() {
			const string source = @"
public class Holder {
	public static int Plain;
	public static int Other;
	public static readonly int[] Data = new int[] { 1, 2, 3, 4, 5, 6, 7, 8 };
}";
			byte[] written;
			string dataFieldName;
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile(source).Image)) {
				// The compiler stores the numbers of the array in a field with an RVA
				var withData = Assert.Single(module.GetTypes().SelectMany(a => a.Fields), a => a.HasFieldRVA);
				dataFieldName = withData.Name;
				Assert.NotEqual((RVA)0, withData.RVA);
				Assert.NotNull(withData.InitialValue);
				withData.RVA = 0;
				withData.InitialValue = null;

				var plain = module.Find("Holder", isReflectionName: true)!.FindField("Plain")!;
				plain.HasFieldRVA = true;

				var stream = new MemoryStream();
				module.Write(stream);
				written = stream.ToArray();
			}

			using (var module = ModuleDefMD.Load(written)) {
				var withData = Assert.Single(module.GetTypes().SelectMany(a => a.Fields), a => a.Name == dataFieldName);
				var plain = module.Find("Holder", isReflectionName: true)!.FindField("Plain")!;
				var other = module.Find("Holder", isReflectionName: true)!.FindField("Other")!;
				Assert.NotEqual(0U, module.Metadata.GetFieldRVARid(withData.Rid));
				Assert.NotEqual(0U, module.Metadata.GetFieldRVARid(plain.Rid));
				Assert.Equal(0U, module.Metadata.GetFieldRVARid(other.Rid));
				Assert.Equal(2U, module.TablesStream.FieldRVATable.Rows);
				Assert.True(withData.HasFieldRVA);
				Assert.True(plain.HasFieldRVA);
				Assert.Equal((RVA)0, withData.RVA);
				Assert.Equal((RVA)0, plain.RVA);
			}
		}
	}
}
