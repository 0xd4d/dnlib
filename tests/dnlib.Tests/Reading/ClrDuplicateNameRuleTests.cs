// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// A file can have two resources or two types with the same name: a compiler doesn't write that, but a
	/// tool can rename one. These tests read "the" resource or type with that name with dnlib and with the
	/// runtime that runs the tests: dnlib should find the one that the CLR finds.
	/// </summary>
	public class ClrDuplicateNameRuleTests {
		// Gives the row 'row' of the table the name (and the namespace, if the table has one) of row 'nameOfRow'
		static byte[] SetSameName(byte[] image, Table table, uint row, uint nameOfRow) {
			var patcher = new MetadataPatcher(image);
			foreach (var column in patcher.GetColumnNames(table).Where(a => a is "Name" or "Namespace" or "TypeName" or "TypeNamespace"))
				patcher.SetCell(table, row, column, patcher.GetCell(table, nameOfRow, column));
			return patcher.ToArray();
		}

		// Resources R1 .. R5 whose content is their number. Row 'row' gets the name of row 'nameOfRow'.
		[Theory]
		[InlineData(2, 1)]
		[InlineData(1, 2)]
		[InlineData(5, 1)]
		[InlineData(1, 5)]
		[InlineData(3, 4)]
		[InlineData(4, 3)]
		public void ResourceWithANameThatTwoResourcesHave(uint row, uint nameOfRow) {
			var options = new CSharpCompilerOptions();
			for (int i = 1; i <= 5; i++)
				options.Resources.Add("R" + i, [(byte)i]);
			var original = CSharpCompiler.Compile("public class C { }", options).Image;
			string name;
			using (var module = ModuleDefMD.Load(original))
				name = module.Resources[(int)nameOfRow - 1].Name;
			var image = SetSameName(original, Table.ManifestResource, row, nameOfRow);

			string dnlib;
			using (var module = ModuleDefMD.Load(image))
				dnlib = ((EmbeddedResource)module.Resources.Find(name)!).CreateReader().ReadByte().ToString(CultureInfo.InvariantCulture);

			ClrReaderComparison.AssertSameAsTheRuntime(dnlib, () => {
				using var loaded = new LoadedAssembly(image);
				using var stream = loaded.Assembly.GetManifestResourceStream(name)!;
				return stream.ReadByte().ToString(CultureInfo.InvariantCulture);
			});
		}

		// Classes T1 .. T5 with a constant that is their number. Row 'row' of the TypeDef table gets the name
		// of row 'nameOfRow' (row 1 is <Module>, T1 is row 2). The CLR finds the LAST type with the name (it
		// adds every type to a hash table and a lookup finds the newest entry), and so does dnlib.
		[Theory]
		[InlineData(3, 2, "2")]
		[InlineData(2, 3, "2")]
		[InlineData(6, 2, "5")]
		[InlineData(2, 6, "5")]
		[InlineData(4, 5, "4")]
		[InlineData(5, 4, "4")]
		public void TypeWithANameThatTwoTypesHave(uint row, uint nameOfRow, string expected) {
			var source = string.Join("\n", Enumerable.Range(1, 5).Select(a => $"namespace Ns {{ public static class T{a} {{ public const int Number = {a}; }} }}"));
			var original = CompileOnlyNamespaceNs(source);
			string name;
			using (var module = ModuleDefMD.Load(original))
				name = module.ResolveTypeDef(nameOfRow)!.ReflectionFullName;
			var image = SetSameName(original, Table.TypeDef, row, nameOfRow);

			string dnlib = FindWithEveryWay(image, name);

			ClrReaderComparison.AssertRead(expected, dnlib, expected, () => {
				using var loaded = new LoadedAssembly(image);
				return loaded.Assembly.GetType(name, throwOnError: true)!.GetField("Number")!.GetRawConstantValue()!.ToString()!;
			});
		}

		// Found by mutation testing: three types with the same name (T3, T4 and T5, the last three rows of the
		// table): it's still the last one
		[Fact]
		public void TypeWithANameThatThreeTypesHave() {
			var source = string.Join("\n", Enumerable.Range(1, 5).Select(a => $"namespace Ns {{ public static class T{a} {{ public const int Number = {a}; }} }}"));
			var image = CompileOnlyNamespaceNs(source);
			Assert.Equal(6U, new MetadataPatcher(image).GetRowCount(Table.TypeDef));
			image = SetSameName(image, Table.TypeDef, 5, 4);
			image = SetSameName(image, Table.TypeDef, 6, 4);

			string dnlib = FindWithEveryWay(image, "Ns.T3");

			ClrReaderComparison.AssertRead("5", dnlib, "5", () => {
				using var loaded = new LoadedAssembly(image);
				return loaded.Assembly.GetType("Ns.T3", throwOnError: true)!.GetField("Number")!.GetRawConstantValue()!.ToString()!;
			});
		}

		// The CLR finds the types of its core library by name too (CoreLibBinder), so it's also the last one
		[Fact]
		public void CorLibTypesUsesTheLastTypeOfACoreLibrary() {
			var created = new ModuleDefUser("mscorlib.dll");
			new AssemblyDefUser("mscorlib", new Version(4, 0, 0, 0)).Modules.Add(created);
			foreach (string name in new[] { "Object", "Int32", "String", "Int32", "Other" })
				created.Types.Add(new TypeDefUser("System", name));
			created.Types.Add(new TypeDefUser("Other", "Int32"));
			var stream = new MemoryStream();
			created.Write(stream);

			using var module = ModuleDefMD.Load(stream.ToArray());

			Assert.Same(module.Types[4], module.CorLibTypes.Int32.TypeDefOrRef);
			Assert.Same(module.Types[1], module.CorLibTypes.Object.TypeDefOrRef);
			Assert.IsType<TypeRefUser>(module.CorLibTypes.Boolean.TypeDefOrRef);
		}

		// Nested classes Outer.N1 .. Outer.N5 with a constant that is their number. N'renamed' gets the name of
		// N'name'. The CLR finds the last nested type with the name too.
		[Theory]
		[InlineData(2, 1, "2")]
		[InlineData(1, 2, "2")]
		[InlineData(5, 1, "5")]
		[InlineData(1, 5, "5")]
		[InlineData(3, 4, "4")]
		[InlineData(4, 3, "4")]
		public void NestedTypeWithANameThatTwoNestedTypesHave(int renamed, int name, string expected) {
			var source = "namespace Ns { public static class Outer { " + string.Join(" ", Enumerable.Range(1, 5).Select(a => $"public static class N{a} {{ public const int Number = {a}; }}")) + " } }";
			var original = CompileOnlyNamespaceNs(source);
			var patcher = new MetadataPatcher(original);
			uint renamedRow = patcher.FindRow(Table.TypeDef, "Name", "N" + renamed);
			uint nameRow = patcher.FindRow(Table.TypeDef, "Name", "N" + name);
			// The rows are in the order of the numbers, so the last one is the one with the bigger number
			Assert.Equal(renamed < name, renamedRow < nameRow);
			var image = SetSameName(original, Table.TypeDef, renamedRow, nameRow);
			string reflectionName = "Ns.Outer+N" + name;

			string dnlib = FindWithEveryWay(image, reflectionName);

			ClrReaderComparison.AssertRead(expected, dnlib, expected, () => {
				using var loaded = new LoadedAssembly(image);
				return loaded.Assembly.GetType(reflectionName, throwOnError: true)!.GetField("Number")!.GetRawConstantValue()!.ToString()!;
			});
		}

		static byte[] CompileOnlyNamespaceNs(string source) {
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile(source).Image);
			// Only these classes: the compiler can add other types
			foreach (var type in module.Types.Where(a => !a.IsGlobalModuleType && a.Namespace != "Ns").ToArray())
				module.Types.Remove(type);
			module.CustomAttributes.Clear();
			var stream = new MemoryStream();
			module.Write(stream);
			return stream.ToArray();
		}

		// Finds the type in every way dnlib has: Find() with both kinds of names and with a TypeRef, with and
		// without the type cache, a type name with the assembly (custom attributes' typeof()), and the fast
		// search that a type name uses without the cache. All must find the same type. Returns its number.
		static string FindWithEveryWay(byte[] image, string reflectionName) {
			var numbers = new List<(string way, string number)>();
			using (var module = ModuleDefMD.Load(image)) {
				var names = reflectionName.Split('+');
				int dot = names[0].LastIndexOf('.');
				TypeRef typeRef = new TypeRefUser(module, names[0].Substring(0, dot), names[0].Substring(dot + 1), module);
				for (int i = 1; i < names.Length; i++)
					typeRef = new TypeRefUser(module, string.Empty, names[i], typeRef);
				string withAssembly = reflectionName + ", " + module.Assembly!.FullName;
				foreach (bool useCache in new[] { false, true }) {
					module.EnableTypeDefFindCache = useCache;
					numbers.Add(($"reflection name, cache {useCache}", Number(module.Find(reflectionName, isReflectionName: true))));
					numbers.Add(($"name, cache {useCache}", Number(module.Find(reflectionName.Replace('+', '/'), isReflectionName: false))));
					numbers.Add(($"TypeRef, cache {useCache}", Number(module.Find(typeRef))));
					numbers.Add(($"type name with assembly, cache {useCache}", Number(TypeNameParser.ParseReflection(module, withAssembly, null) as TypeDef)));
				}
				module.EnableTypeDefFindCache = false;
				numbers.Add(("FindTypeDefFast", Number(module.FindTypeDefFast(typeRef, module.Assembly))));
			}
			var first = numbers[0].number;
			Assert.True(numbers.All(a => a.number == first), string.Join(", ", numbers.Select(a => $"{a.way}: {a.number}")));
			return first;
		}

		static string Number(TypeDef? type) => type?.FindField("Number")?.Constant?.Value?.ToString() ?? "not found";

		// Methods Get1 .. Get5 that return their number, and fields F1 .. F5 with their number. CallMethod()
		// and ReadField() use Get1 and F1 with a reference that has the name and the signature of the member
		// (a MemberRef row), not with the row of the member like a compiler does: the CLR then has to find
		// the member with that name.
		const string MemberSource = @"
public static class Marker {
	public static int Get1() => 1;
	public static int Get2() => 2;
	public static int Get3() => 3;
	public static int Get4() => 4;
	public static int Get5() => 5;
	public static int F1 = 1, F2 = 2, F3 = 3, F4 = 4, F5 = 5;
	public static int CallMethod() => Get1();
	public static int ReadField() => F1;
}
";
		static readonly byte[] memberImage = CreateMemberImage();

		static byte[] CreateMemberImage() {
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile(MemberSource).Image);
			var type = module.Find("Marker", isReflectionName: true)!;
			foreach (var method in new[] { type.FindMethod("CallMethod")!, type.FindMethod("ReadField")! }) {
				foreach (var instruction in method.Body!.Instructions) {
					if (instruction.Operand is MethodDef target)
						instruction.Operand = new MemberRefUser(module, target.Name, target.MethodSig, type);
					else if (instruction.Operand is FieldDef field)
						instruction.Operand = new MemberRefUser(module, field.Name, field.FieldSig, type);
				}
			}
			var stream = new MemoryStream();
			module.Write(stream);
			return stream.ToArray();
		}

		// The member 'renamed' (2: Get2 or F2) gets the name of the member 'name', and the reference of
		// CallMethod() or ReadField() gets that name too. What is read is the number of the member that the
		// reference is.
		[Theory]
		[InlineData(Table.Method, 2, 1)]
		[InlineData(Table.Method, 1, 2)]
		[InlineData(Table.Method, 5, 1)]
		[InlineData(Table.Method, 1, 5)]
		[InlineData(Table.Method, 3, 4)]
		[InlineData(Table.Method, 4, 3)]
		[InlineData(Table.Field, 2, 1)]
		[InlineData(Table.Field, 1, 2)]
		[InlineData(Table.Field, 5, 1)]
		[InlineData(Table.Field, 1, 5)]
		[InlineData(Table.Field, 3, 4)]
		[InlineData(Table.Field, 4, 3)]
		public void MemberWithANameThatTwoMembersHave(Table table, int renamed, int name) {
			string prefix = table == Table.Method ? "Get" : "F";
			string caller = table == Table.Method ? "CallMethod" : "ReadField";
			var patcher = new MetadataPatcher(memberImage);
			uint nameOffset = patcher.GetCell(table, patcher.FindRow(table, "Name", prefix + name), "Name");
			// The numbers of the members by their rows, before one is renamed
			var numbers = Enumerable.Range(1, 5).ToDictionary(a => patcher.FindRow(table, "Name", prefix + a), a => a);
			patcher.SetCell(table, patcher.FindRow(table, "Name", prefix + renamed), "Name", nameOffset);
			patcher.SetCell(Table.MemberRef, patcher.FindRow(Table.MemberRef, "Name", prefix + 1), "Name", nameOffset);
			var image = patcher.ToArray();

			string dnlib;
			using (var module = ModuleDefMD.Load(image, ModuleDef.CreateModuleContext())) {
				var method = module.Find("Marker", isReflectionName: true)!.FindMethod(caller)!;
				var reference = (MemberRef)method.Body!.Instructions[0].Operand!;
				Assert.Equal(prefix + name, reference.Name);
				var resolved = table == Table.Method ? (IMemberDef?)reference.ResolveMethod() : reference.ResolveField();
				dnlib = resolved is null ? "not found" : numbers[resolved.Rid].ToString(CultureInfo.InvariantCulture);
			}

			ClrReaderComparison.AssertSameAsTheRuntime(dnlib, () => {
				using var loaded = new LoadedAssembly(image);
				return loaded.Assembly.GetType("Marker", throwOnError: true)!.GetMethod(caller)!.Invoke(null, null)!.ToString()!;
			});
		}
	}
}
