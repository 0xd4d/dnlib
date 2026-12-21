// dnlib: See LICENSE.txt for more info

using System.Globalization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using Xunit;

namespace dnlib.Tests.Writer {
	/// <summary>
	/// The writer adds a TypeRef, MemberRef, TypeSpec or MethodSpec row when it's first used, and then its custom
	/// attributes. Adding a custom attribute adds its constructor, usually a MemberRef, and its declaring type,
	/// which can have custom attributes too. In the test inputs such rows are chained by their attributes, eg.
	/// each TypeRef has an attribute whose constructor is declared in the next TypeRef:
	/// <code>
	/// [T1]  // reference to Ns.T0
	/// [T2]  // reference to Ns.T1
	/// ...
	/// </code>
	/// The writer added such a chain recursively, a few stack frames per row, and a long chain overflowed the
	/// stack. The tests write it on a thread with a 1 MB stack, which the old code overflowed after a few
	/// hundred rows. Now the nested owners are added in a loop, after the owner whose attributes added them,
	/// so the rows can be in another order than before, but each row keeps its attributes in the same order.
	/// </summary>
	public class CustomAttributeChainTests {
		const int ChainLength = 20000;
		const int StackSize = 1024 * 1024;

		static ModuleDefUser CreateModule(out AssemblyRefUser library) {
			var module = new ModuleDefUser("Test.dll");
			new AssemblyDefUser("Test", new Version(1, 0, 0, 0)).Modules.Add(module);
			library = new AssemblyRefUser("Library", new Version(1, 0, 0, 0));
			return module;
		}

		static MemberRefUser CreateConstructor(ModuleDef module, IMemberRefParent declaringType) =>
			new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(module.CorLibTypes.Void), declaringType);

		// Ns.T0 .. Ns.T{n-1}, each Ti has an attribute whose constructor is declared in Ti+1
		static TypeRefUser[] CreateTypeRefChain(ModuleDef module, AssemblyRef library, int length) {
			var typeRefs = new TypeRefUser[length];
			for (int i = 0; i < typeRefs.Length; i++)
				typeRefs[i] = new TypeRefUser(module, "Ns", "T" + i.ToString(CultureInfo.InvariantCulture), library);
			for (int i = 0; i + 1 < typeRefs.Length; i++)
				typeRefs[i].CustomAttributes.Add(new CustomAttribute(CreateConstructor(module, typeRefs[i + 1])));
			return typeRefs;
		}

		sealed class ErrorCollector : ILogger {
			public readonly List<string> Errors = new List<string>();
			public void Log(object? sender, LoggerEvent loggerEvent, string format, params object?[] args) {
				if (loggerEvent == LoggerEvent.Error)
					Errors.Add(string.Format(CultureInfo.InvariantCulture, format, args));
			}
			public bool IgnoresEvent(LoggerEvent loggerEvent) => loggerEvent != LoggerEvent.Error;
		}

		// Writes the module on a thread with a small stack and checks that there are no errors
		static byte[] Write(ModuleDef module, bool preserveTokens = false) {
			byte[]? image = null;
			Exception? exception = null;
			var logger = new ErrorCollector();
			var thread = new Thread(() => {
				try {
					var options = new ModuleWriterOptions(module) { Logger = logger };
					if (preserveTokens)
						options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
					var stream = new MemoryStream();
					module.Write(stream, options);
					image = stream.ToArray();
				}
				catch (Exception ex) {
					exception = ex;
				}
			}, StackSize);
			thread.Start();
			thread.Join();
			if (exception is not null)
				throw new Exception("Writing the module failed", exception);
			Assert.Empty(logger.Errors);
			return image!;
		}

		// Writes it with the normal writer, then reads the result and writes it again: with the normal writer
		// (the rows are added as they're used, not in rid order) and with the one that keeps the tokens
		static IEnumerable<byte[]> WriteAllWays(ModuleDef module) {
			var image = Write(module);
			yield return image;
			using (var read = ModuleDefMD.Load(image))
				yield return Write(read);
			using (var read = ModuleDefMD.Load(image))
				yield return Write(read, preserveTokens: true);
		}

		static Dictionary<string, TypeRef> GetTypeRefsByName(ModuleDefMD module) {
			var result = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
			foreach (var typeRef in module.GetTypeRefs()) {
				if (typeRef.Namespace == "Ns")
					result.Add(typeRef.Name, typeRef);
			}
			return result;
		}

		static IEnumerable<T> GetRows<T>(ModuleDefMD module, Table table) where T : class {
			uint rows = module.TablesStream.Get(table)!.Rows;
			for (uint rid = 1; rid <= rows; rid++)
				yield return (T)module.ResolveToken(new MDToken(table, rid))!;
		}

		static void AssertTypeRefChain(ModuleDefMD module, int length) {
			var typeRefsByName = GetTypeRefsByName(module);
			for (int i = 0; i < length; i++) {
				var typeRef = typeRefsByName["T" + i.ToString(CultureInfo.InvariantCulture)];
				if (i + 1 == length) {
					Assert.Empty(typeRef.CustomAttributes);
					continue;
				}
				var attribute = Assert.Single(typeRef.CustomAttributes);
				Assert.Equal(".ctor", attribute.Constructor.Name);
				Assert.Same(typeRefsByName["T" + (i + 1).ToString(CultureInfo.InvariantCulture)], attribute.Constructor.DeclaringType);
			}
		}

		// Fixed: AUD-4, the writer overflowed the stack
		[Fact]
		public void LongChainOfTypeRefAttributesIsWritten() {
			var module = CreateModule(out var library);
			var typeRefs = CreateTypeRefChain(module, library, ChainLength);
			module.Types.Add(new TypeDefUser("Ns", "Derived", typeRefs[0]));

			foreach (var image in WriteAllWays(module)) {
				using (var read = ModuleDefMD.Load(image)) {
					Assert.Equal((uint)ChainLength - 1, read.TablesStream.CustomAttributeTable.Rows);
					AssertTypeRefChain(read, ChainLength);
				}
			}
		}

		// Each TypeRef has two attributes, one for each TypeRef of the next level, so the TypeRefs are a DAG with
		// many paths through it. The attributes of a TypeRef must stay in the same order.
		[Fact]
		public void TypeRefAttributesThatFanOutAreWritten() {
			const int Levels = ChainLength / 2;
			var module = CreateModule(out var library);
			var typeRefs = new TypeRefUser[Levels, 2];
			var constructors = new MemberRefUser[Levels, 2];
			for (int i = 0; i < Levels; i++) {
				for (int j = 0; j < 2; j++) {
					typeRefs[i, j] = new TypeRefUser(module, "Ns", "T" + i.ToString(CultureInfo.InvariantCulture) + "_" + j.ToString(CultureInfo.InvariantCulture), library);
					constructors[i, j] = CreateConstructor(module, typeRefs[i, j]);
				}
			}
			// The second TypeRef of a level uses the next level's TypeRefs in the other order
			for (int i = 0; i + 1 < Levels; i++) {
				for (int j = 0; j < 2; j++) {
					typeRefs[i, j].CustomAttributes.Add(new CustomAttribute(constructors[i + 1, j]));
					typeRefs[i, j].CustomAttributes.Add(new CustomAttribute(constructors[i + 1, 1 - j]));
				}
			}
			module.Types.Add(new TypeDefUser("Ns", "Derived", typeRefs[0, 0]));
			module.Types.Add(new TypeDefUser("Ns", "Derived2", typeRefs[0, 1]));

			foreach (var image in WriteAllWays(module)) {
				using (var read = ModuleDefMD.Load(image)) {
					var typeRefsByName = GetTypeRefsByName(read);
					Assert.Equal(Levels * 2, typeRefsByName.Count);
					Assert.Equal(((uint)Levels - 1) * 4, read.TablesStream.CustomAttributeTable.Rows);
					// One MemberRef per constructor, not one per attribute
					Assert.Equal(((uint)Levels - 1) * 2, read.TablesStream.MemberRefTable.Rows);
					for (int i = 0; i + 1 < Levels; i++) {
						for (int j = 0; j < 2; j++) {
							var attributes = typeRefsByName["T" + i.ToString(CultureInfo.InvariantCulture) + "_" + j.ToString(CultureInfo.InvariantCulture)].CustomAttributes;
							Assert.Equal(2, attributes.Count);
							string next = "T" + (i + 1).ToString(CultureInfo.InvariantCulture) + "_";
							Assert.Same(typeRefsByName[next + j.ToString(CultureInfo.InvariantCulture)], attributes[0].Constructor.DeclaringType);
							Assert.Same(typeRefsByName[next + (1 - j).ToString(CultureInfo.InvariantCulture)], attributes[1].Constructor.DeclaringType);
						}
					}
				}
			}
		}

		// Each constructor (a MemberRef of Ns.Ci) has an attribute whose constructor is the next one
		[Fact]
		public void LongChainOfMemberRefAttributesIsWritten() {
			var module = CreateModule(out var library);
			var constructors = new MemberRefUser[ChainLength];
			for (int i = 0; i < constructors.Length; i++)
				constructors[i] = CreateConstructor(module, new TypeRefUser(module, "Ns", "C" + i.ToString(CultureInfo.InvariantCulture), library));
			for (int i = 0; i + 1 < constructors.Length; i++)
				constructors[i].CustomAttributes.Add(new CustomAttribute(constructors[i + 1]));
			var type = new TypeDefUser("Ns", "Attributed", module.CorLibTypes.Object.TypeDefOrRef);
			type.CustomAttributes.Add(new CustomAttribute(constructors[0]));
			module.Types.Add(type);

			foreach (var image in WriteAllWays(module)) {
				using (var read = ModuleDefMD.Load(image)) {
					var byName = GetRows<MemberRef>(read, Table.MemberRef).ToDictionary(a => a.DeclaringType!.Name.String, StringComparer.Ordinal);
					Assert.Equal(ChainLength, byName.Count);
					for (int i = 0; i < ChainLength; i++) {
						var attributes = byName["C" + i.ToString(CultureInfo.InvariantCulture)].CustomAttributes;
						if (i + 1 == ChainLength) {
							Assert.Empty(attributes);
							continue;
						}
						Assert.Same(byName["C" + (i + 1).ToString(CultureInfo.InvariantCulture)], Assert.Single(attributes).Constructor);
					}
				}
			}
		}

		// Each TypeSpec (Ns.Gi`1<int>) has an attribute whose constructor is declared in the next TypeSpec
		[Fact]
		public void LongChainOfTypeSpecAttributesIsWritten() {
			var module = CreateModule(out var library);
			var typeSpecs = new TypeSpecUser[ChainLength];
			for (int i = 0; i < typeSpecs.Length; i++) {
				var genericType = new TypeRefUser(module, "Ns", "G" + i.ToString(CultureInfo.InvariantCulture) + "`1", library);
				typeSpecs[i] = new TypeSpecUser(new GenericInstSig(new ClassSig(genericType), module.CorLibTypes.Int32));
			}
			for (int i = 0; i + 1 < typeSpecs.Length; i++)
				typeSpecs[i].CustomAttributes.Add(new CustomAttribute(CreateConstructor(module, typeSpecs[i + 1])));
			module.Types.Add(new TypeDefUser("Ns", "Derived", typeSpecs[0]));

			foreach (var image in WriteAllWays(module)) {
				using (var read = ModuleDefMD.Load(image)) {
					static string GenericTypeName(TypeSpec typeSpec) => ((GenericInstSig)typeSpec.TypeSig!).GenericType.TypeDefOrRef.Name;
					var byName = GetRows<TypeSpec>(read, Table.TypeSpec).ToDictionary(GenericTypeName, StringComparer.Ordinal);
					Assert.Equal(ChainLength, byName.Count);
					for (int i = 0; i < ChainLength; i++) {
						var attributes = byName["G" + i.ToString(CultureInfo.InvariantCulture) + "`1"].CustomAttributes;
						if (i + 1 == ChainLength) {
							Assert.Empty(attributes);
							continue;
						}
						Assert.Same(byName["G" + (i + 1).ToString(CultureInfo.InvariantCulture) + "`1"], Assert.Single(attributes).Constructor.DeclaringType);
					}
				}
			}
		}

		// A MethodSpec is only used by code, and its attributes start a chain of TypeRefs
		[Fact]
		public void ChainFromTheAttributesOfAMethodSpecIsWritten() {
			var module = CreateModule(out var library);
			var typeRefs = CreateTypeRefChain(module, library, ChainLength);
			var genericMethod = new MemberRefUser(module, "M", MethodSig.CreateStaticGeneric(1, module.CorLibTypes.Void),
				new TypeRefUser(module, "Lib", "Methods", library));
			var methodSpec = new MethodSpecUser(genericMethod, new GenericInstMethodSig(module.CorLibTypes.Int32));
			methodSpec.CustomAttributes.Add(new CustomAttribute(CreateConstructor(module, typeRefs[0])));
			var type = new TypeDefUser("Ns", "Code", module.CorLibTypes.Object.TypeDefOrRef);
			var method = new MethodDefUser("Run", MethodSig.CreateStatic(module.CorLibTypes.Void), MethodAttributes.Public | MethodAttributes.Static);
			method.Body = new CilBody();
			method.Body.Instructions.Add(OpCodes.Call.ToInstruction(methodSpec));
			method.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
			type.Methods.Add(method);
			module.Types.Add(type);

			foreach (var image in WriteAllWays(module)) {
				using (var read = ModuleDefMD.Load(image)) {
					var readMethodSpec = Assert.Single(GetRows<MethodSpec>(read, Table.MethodSpec));
					var attribute = Assert.Single(readMethodSpec.CustomAttributes);
					Assert.Equal("T0", attribute.Constructor.DeclaringType!.Name);
					AssertTypeRefChain(read, ChainLength);
				}
			}
		}
	}
}
