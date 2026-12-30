// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using Xunit;

namespace dnlib.Tests.Reading {
	/// <summary>
	/// Types and members that Mono finds in another way than the CLR (no compiler creates them). Mono's rules are only used if
	/// the module is read with <see cref="CLRRuntimeReaderKind.Mono"/>. The expected results are what Mono 6.12 and .NET 8 use
	/// when they run such a program.
	/// </summary>
	public class MonoTypeRuleTests {
		const MethodAttributes StaticMethod = MethodAttributes.Public | MethodAttributes.Static;
		const TypeAttributes Interface = TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract;

		readonly ModuleDefUser module = new("Test.dll") { Kind = ModuleKind.Dll };

		ICorLibTypes CorLib => module.CorLibTypes;

		TypeDefUser AddType(string name, ITypeDefOrRef? baseType) {
			var type = new TypeDefUser("", name, baseType) { Attributes = TypeAttributes.Public };
			module.Types.Add(type);
			return type;
		}

		static MethodDefUser AddMethod(TypeDef type, string name, MethodSig sig, MethodAttributes attributes) {
			var body = new CilBody();
			body.Instructions.Add(OpCodes.Ret.ToInstruction());
			var method = new MethodDefUser(name, sig, attributes) { Body = body };
			type.Methods.Add(method);
			return method;
		}

		// Adds a method that uses the member
		void AddUser(IMDTokenProvider member) =>
			AddMethod(AddType("User", CorLib.Object.TypeDefOrRef), "Use", MethodSig.CreateStatic(CorLib.Void), StaticMethod).Body!.Instructions.Insert(0, new Instruction(OpCodes.Ldtoken, member));

		static T GetUsed<T>(ModuleDef module) => (T)module.Find("User", isReflectionName: true)!.Methods[0].Body!.Instructions[0].Operand!;

		// Calls the method with the module that was read like the CLR reads it and like Mono reads it
		void Read(Action<ModuleDefMD, bool> check) {
			var stream = new MemoryStream();
			module.Write(stream);
			foreach (bool isMono in new[] { false, true }) {
				var context = ModuleDef.CreateModuleContext();
				((AssemblyResolver)context.AssemblyResolver).PreSearchPaths.Insert(0, Path.GetDirectoryName(typeof(object).Assembly.Location)!);
				using var read = ModuleDefMD.Load(stream.ToArray(), new ModuleCreationOptions(context) { Runtime = isMono ? CLRRuntimeReaderKind.Mono : CLRRuntimeReaderKind.CLR });
				check(read, isMono);
			}
		}

		[Fact]
		public void MonoUsesTheFirstStaticConstructorWithSpecialName() {
			var type = AddType("C", CorLib.Object.TypeDefOrRef);
			var sig = MethodSig.CreateStatic(CorLib.Void);
			AddMethod(type, ".cctor", sig, StaticMethod | MethodAttributes.RTSpecialName);
			AddMethod(type, ".cctor", sig, StaticMethod | MethodAttributes.SpecialName);
			AddMethod(type, ".cctor", sig, StaticMethod | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);
			AddMethod(type, ".cctor", sig, StaticMethod | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);

			Read((read, isMono) => {
				var readType = read.Find("C", isReflectionName: true)!;
				Assert.Same(readType.Methods[isMono ? 1 : 3], readType.FindStaticConstructor());
			});
		}

		[Fact]
		public void MonoFindsAFieldOfABaseType() {
			var a = AddType("A", CorLib.Object.TypeDefOrRef);
			a.Fields.Add(new FieldDefUser("F", new FieldSig(CorLib.Int32), FieldAttributes.Public | FieldAttributes.Static));
			AddType("C", AddType("B", a));
			AddUser(new MemberRefUser(module, "F", new FieldSig(CorLib.Int32), new TypeRefUser(module, "", "C", module)));

			Read((read, isMono) => {
				var field = GetUsed<MemberRef>(read).ResolveField();
				Assert.Equal(isMono ? "System.Int32 A::F" : null, field?.FullName);
			});
		}

		[Fact]
		public void MonoFindsAMethodOfObjectInAnInterface() {
			AddType("I", null).Attributes = Interface;
			AddUser(new MemberRefUser(module, "ToString", MethodSig.CreateInstance(CorLib.String), new TypeRefUser(module, "", "I", module)));

			Read((read, isMono) => {
				var method = GetUsed<MemberRef>(read).ResolveMethod();
				Assert.Equal(isMono ? "System.String System.Object::ToString()" : null, method?.FullName);
			});
		}

		[Fact]
		public void MonoUsesTheFirstMethodWithTheSameNameAndSignature() {
			var type = AddType("C", CorLib.Object.TypeDefOrRef);
			for (int i = 0; i < 3; i++)
				AddMethod(type, "M", MethodSig.CreateStatic(CorLib.Void), StaticMethod);
			AddUser(new MemberRefUser(module, "M", MethodSig.CreateStatic(CorLib.Void), new TypeRefUser(module, "", "C", module)));

			Read((read, isMono) => {
				var methods = read.Find("C", isReflectionName: true)!.Methods;
				Assert.Same(methods[isMono ? 0 : 2], GetUsed<MemberRef>(read).ResolveMethod());
			});
		}

		[Fact]
		public void MonoIgnoresTheNamespaceOfANestedType() {
			var nested = new TypeDefUser("", "Nested", CorLib.Object.TypeDefOrRef) { Attributes = TypeAttributes.NestedPublic };
			AddType("Outer", CorLib.Object.TypeDefOrRef).NestedTypes.Add(nested);
			nested.NestedTypes.Add(new TypeDefUser("Ns", "Nested2", CorLib.Object.TypeDefOrRef) { Attributes = TypeAttributes.NestedPublic });
			var nestedRef = new TypeRefUser(module, "Other", "Nested", new TypeRefUser(module, "", "Outer", module));
			AddUser(new TypeRefUser(module, "", "Nested2", nestedRef));

			Read((read, isMono) => {
				var type = GetUsed<TypeRef>(read).Resolve();
				Assert.Equal(isMono ? "Outer/Nested/Ns.Nested2" : null, type?.FullName);
			});
		}

		// Mono doesn't prefer the type with the same namespace
		[Fact]
		public void MonoUsesTheFirstNestedTypeWithTheName() {
			// Mono compares the namespace of the enclosing type if it's not nested
			foreach (var ns in new[] { "Other", "Ns" }) {
				var outer = AddType("Outer", CorLib.Object.TypeDefOrRef);
				outer.Namespace = ns;
				foreach (var nestedNs in new[] { "A", "B" })
					outer.NestedTypes.Add(new TypeDefUser(nestedNs, "Nested", CorLib.Object.TypeDefOrRef) { Attributes = TypeAttributes.NestedPublic });
			}
			AddUser(new TypeRefUser(module, "B", "Nested", new TypeRefUser(module, "Ns", "Outer", module)));

			Read((read, isMono) => {
				var type = GetUsed<TypeRef>(read).Resolve();
				Assert.Equal(isMono ? "Ns.Outer/A.Nested" : "Ns.Outer/B.Nested", type?.FullName);
			});
		}

		[Fact]
		public void MonoUsesALiteralInstanceFieldOfAnEnum() {
			var type = AddType("Enum", CorLib.GetTypeRef("System", "Enum"));
			type.Fields.Add(new FieldDefUser("A", new FieldSig(CorLib.Int64), FieldAttributes.Public | FieldAttributes.Literal) { Constant = new ConstantUser(1L) });
			type.Fields.Add(new FieldDefUser("value__", new FieldSig(CorLib.Byte), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName));

			Read((read, isMono) =>
				Assert.Equal(isMono ? ElementType.I8 : ElementType.U1, read.Find("Enum", isReflectionName: true)!.GetEnumUnderlyingType()!.ElementType));
		}

		// The CLR ignores the size, but Mono code can use all of the data
		[Fact]
		public void MonoUsesTheSizeOfAStructWithAutoLayout() {
			var type = AddType("Struct", CorLib.GetTypeRef("System", "ValueType"));
			type.Fields.Add(new FieldDefUser("Value", new FieldSig(CorLib.Int32), FieldAttributes.Public));
			type.ClassLayout = new ClassLayoutUser(0, 16);
			var data = Enumerable.Range(1, 16).Select(a => (byte)a).ToArray();
			AddType("C", CorLib.Object.TypeDefOrRef).Fields.Add(new FieldDefUser("Field", new FieldSig(new ValueTypeSig(type)), FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.HasFieldRVA) { InitialValue = data });

			Read((read, isMono) => {
				var field = read.Find("C", isReflectionName: true)!.FindField("Field")!;
				Assert.Equal(isMono ? 16U : 4U, field.GetFieldSize());
				Assert.Equal(data.Take(isMono ? 16 : 4), field.InitialValue);
			});
		}
	}
}
