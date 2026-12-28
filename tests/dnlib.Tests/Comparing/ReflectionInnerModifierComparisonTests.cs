// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.TestUtils;
using dnlib.Tests.Writer;
using Xunit;
using FieldAttributes = dnlib.DotNet.FieldAttributes;
using GenericParamAttributes = dnlib.DotNet.GenericParamAttributes;
using MethodAttributes = dnlib.DotNet.MethodAttributes;
using MethodImplAttributes = dnlib.DotNet.MethodImplAttributes;
using TypeAttributes = dnlib.DotNet.TypeAttributes;

namespace dnlib.Tests.Comparing {
	/// <summary>
	/// Members can differ only in a custom modifier inside a pointer, by-ref, array or generic type, eg. the C++/CLI
	/// overloads <c>void F(char*)</c> and <c>void F(const char*)</c>. <see cref="SigComparer"/> compares the modifiers with
	/// the ones of the reflection member if the runtime has them: .NET 8 and later, but not .NET's Mono VM. All these
	/// overloads are equal on other runtimes.
	/// </summary>
	public sealed class ReflectionInnerModifierComparisonTests : IDisposable {
		static readonly bool hasInnerModifiers = TestRuntime.IsCoreClr;

		readonly ModuleDefMD module;
		readonly LoadedAssembly loaded;
		// The members that only differ in the modifiers inside their types. All members of a list have the same name.
		readonly List<List<(IMemberDef definition, MemberInfo reflection)>> groups = [];

		public ReflectionInnerModifierComparisonTests() {
			var created = new CreatedModule();
			var types = created.Module.CorLibTypes;
			var isConst = types.GetTypeRef("System.Runtime.CompilerServices", "IsConst");
			var isVolatile = types.GetTypeRef("System.Runtime.CompilerServices", "IsVolatile");
			var generic = new TypeDefUser("Ns", "Generic`2", types.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public };
			for (ushort i = 0; i < 2; i++)
				generic.GenericParameters.Add(new GenericParamUser(i, GenericParamAttributes.NonVariant, "T" + i));
			created.Module.Types.Add(generic);
			created.Type.Attributes = TypeAttributes.Public;

			TypeSig Const(TypeSig type) => new CModOptSig(isConst, type);
			TypeSig ConstReqd(TypeSig type) => new CModReqdSig(isConst, type);
			TypeSig Volatile(TypeSig type) => new CModOptSig(isVolatile, type);
			TypeSig Instance(TypeSig arg0, TypeSig arg1) => new GenericInstSig(new ClassSig(generic), arg0, arg1);
			TypeSig FnPtr(TypeSig returnType, TypeSig param) => new FnPtrSig(MethodSig.CreateStatic(returnType, param));
			ArraySig Matrix(TypeSig type) => new(type, 2U, Array.Empty<uint>(), new int[2]);
			var int32 = types.Int32;
			var typeParameter = new GenericVar(0);

			AddGroup(created.Type, "Pointer", new PtrSig(int32), new PtrSig(Const(int32)), new PtrSig(ConstReqd(int32)), new PtrSig(Volatile(int32)), new PtrSig(Const(Volatile(int32))));
			// Mono returns the modifiers inside a by-ref type as the modifiers of the by-ref type
			if (!TestRuntime.IsMono)
				AddGroup(created.Type, "ByRef", new ByRefSig(int32), new ByRefSig(Const(int32)), new ByRefSig(ConstReqd(int32)));
			AddGroup(created.Type, "Array", new SZArraySig(int32), new SZArraySig(Const(int32)), new SZArraySig(ConstReqd(int32)));
			AddGroup(created.Type, "Matrix", Matrix(int32), Matrix(Const(int32)), Matrix(ConstReqd(int32)));
			AddGroup(created.Type, "Instance", Instance(int32, int32), Instance(Const(int32), int32), Instance(int32, Const(int32)), Instance(int32, ConstReqd(int32)));
			AddGroup(created.Type, "Nested", new PtrSig(new PtrSig(int32)), new PtrSig(new PtrSig(Const(int32))), new PtrSig(Const(new PtrSig(int32))));
			AddGroup(created.Type, "Mixed", new SZArraySig(Instance(int32, new SZArraySig(int32))), new SZArraySig(Instance(int32, new SZArraySig(Const(int32)))), new SZArraySig(Const(Instance(int32, new SZArraySig(int32)))));
			// All of them have the same modifier outside
			AddGroup(created.Type, "Outer", Volatile(new PtrSig(int32)), Volatile(new PtrSig(Const(int32))));
			if (hasInnerModifiers) {
				// Older runtimes and Mono have no function pointer types
				AddGroup(created.Type, "FunctionPointer", FnPtr(new PtrSig(int32), new PtrSig(int32)), FnPtr(new PtrSig(Const(int32)), new PtrSig(int32)), FnPtr(new PtrSig(int32), new PtrSig(Const(int32))));
			}
			AddGroup(generic, "Parameter", new PtrSig(int32), new PtrSig(Const(int32)));
			AddGroup(generic, "OwnParameter", new SZArraySig(typeParameter), new SZArraySig(Const(typeParameter)));
			AddGroup(generic, "InstanceOfParameter", Instance(typeParameter, int32), Instance(typeParameter, Const(int32)), Instance(Const(typeParameter), int32));

			var image = created.Write();
			module = ModuleDefMD.Load(image);
			loaded = new LoadedAssembly(image);
			var reflectionModule = loaded.Assembly.ManifestModule;
			const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
			foreach (var type in module.Types.Skip(1)) {
				var reflectionType = loaded.Assembly.GetType(type.ReflectionFullName, throwOnError: true)!;
				var properties = reflectionType.GetProperties(flags);
				groups.AddRange(type.Methods.GroupBy(a => a.Name.String).Select(a => a.Select(b => ((IMemberDef)b, (MemberInfo)reflectionModule.ResolveMethod(b.MDToken.ToInt32())!)).ToList()));
				groups.AddRange(type.Fields.GroupBy(a => a.Name.String).Select(a => a.Select(b => ((IMemberDef)b, (MemberInfo)reflectionModule.ResolveField(b.MDToken.ToInt32())!)).ToList()));
				foreach (var group in type.Properties.GroupBy(a => a.Name.String)) {
					var list = group.Select(a => ((IMemberDef)a, (MemberInfo)properties.FirstOrDefault(b => b.MetadataToken == a.MDToken.ToInt32())!)).ToList();
					// Mono doesn't return all properties with the same name and type
					if (TestRuntime.IsMono)
						list.RemoveAll(a => a.Item2 is null);
					groups.Add(list);
				}
			}
		}

		public void Dispose() {
			module.Dispose();
			loaded.Dispose();
		}

		// Adds methods with the types as parameter type and as return type, constructors, fields, properties and indexers
		static void AddGroup(TypeDefUser owner, string name, params TypeSig[] signatures) {
			var types = owner.Module!.CorLibTypes;
			// Every group has its own constructors: they have one more parameter than the previous group's
			int extraParams = owner.Methods.Select(a => a.Name.String).Count(a => a == ".ctor") == 0 ? 0 : owner.Methods.Where(a => a.Name == ".ctor").Max(a => a.MethodSig!.Params.Count);
			MethodDefUser AddMethod(string methodName, MethodSig signature, MethodAttributes attributes) {
				var method = new MethodDefUser(methodName, signature, MethodImplAttributes.IL, MethodAttributes.Public | MethodAttributes.HideBySig | attributes) { Body = new CilBody() };
				method.Body.Instructions.Add(OpCodes.Ldnull.ToInstruction());
				method.Body.Instructions.Add(OpCodes.Throw.ToInstruction());
				owner.Methods.Add(method);
				return method;
			}
			foreach (var signature in signatures) {
				AddMethod(name, MethodSig.CreateStatic(types.Void, types.String, signature), MethodAttributes.Static);
				AddMethod(name + "Return", MethodSig.CreateStatic(signature), MethodAttributes.Static);
				var constructorParams = Enumerable.Repeat<TypeSig>(types.Int32, extraParams).Concat([signature]).ToArray();
				AddMethod(".ctor", MethodSig.CreateInstance(types.Void, constructorParams), MethodAttributes.SpecialName | MethodAttributes.RTSpecialName);
				if (signature is ByRefSig)
					continue;
				owner.Fields.Add(new FieldDefUser(name, new FieldSig(signature), FieldAttributes.Public));
				var property = new PropertyDefUser(name, PropertySig.CreateInstance(signature)) { GetMethod = AddMethod("get_" + name, MethodSig.CreateInstance(signature), MethodAttributes.SpecialName) };
				owner.Properties.Add(property);
				var indexer = new PropertyDefUser(name + "Item", PropertySig.CreateInstance(types.Int32, signature)) { GetMethod = AddMethod($"get_{name}Item", MethodSig.CreateInstance(types.Int32, signature), MethodAttributes.SpecialName) };
				owner.Properties.Add(indexer);
			}
		}

		static bool AreEqual(SigComparerOptions options, object a, MemberInfo b) {
			var (result, otherOrder) = (a, b) switch {
				(MethodDef x, MethodBase y) => (new SigComparer(options).Equals(x, y), new SigComparer(options).Equals(y, x)),
				(MemberRef x, MethodBase y) => (new SigComparer(options).Equals(x, y), new SigComparer(options).Equals(y, x)),
				(FieldDef x, FieldInfo y) => (new SigComparer(options).Equals(x, y), new SigComparer(options).Equals(y, x)),
				(MemberRef x, FieldInfo y) => (new SigComparer(options).Equals(x, y), new SigComparer(options).Equals(y, x)),
				(PropertyDef x, PropertyInfo y) => (new SigComparer(options).Equals(x, y), new SigComparer(options).Equals(x, y)),
				_ => throw new ArgumentException(),
			};
			Assert.Equal(result, otherOrder);
			if (result)
				Assert.Equal(GetHashCode(options, a), GetHashCode(options, b));
			return result;
		}

		static int GetHashCode(SigComparerOptions options, object value) => value switch {
			MethodDef a => new SigComparer(options).GetHashCode(a),
			FieldDef a => new SigComparer(options).GetHashCode(a),
			PropertyDef a => new SigComparer(options).GetHashCode(a),
			MemberRef a => new SigComparer(options).GetHashCode(a),
			MethodBase a => new SigComparer(options).GetHashCode(a),
			FieldInfo a => new SigComparer(options).GetHashCode(a),
			PropertyInfo a => new SigComparer(options).GetHashCode(a),
			_ => throw new ArgumentException(),
		};

		MemberRefUser CreateReference(IMemberDef definition, IMemberRefParent? parent) =>
			definition is MethodDef method ?
				new MemberRefUser(module, method.Name, method.MethodSig, parent) :
				new MemberRefUser(module, definition.Name, ((FieldDef)definition).FieldSig, parent);

		// .ctor has the overloads of all groups: they have another number of parameters
		static bool HasSameNumberOfParams(IMemberDef a, IMemberDef b) =>
			a is not MethodDef x || x.MethodSig.Params.Count == ((MethodDef)b).MethodSig.Params.Count;

		[Theory]
		[InlineData(SigComparerOptions.None)]
		[InlineData(SigComparerOptions.CompareDeclaringTypes)]
		[InlineData(SigComparerOptions.IgnoreModifiers)]
		public void OnlyTheMemberWithTheSameModifiersIsEqual(SigComparerOptions options) {
			bool isCompared = hasInnerModifiers && options != SigComparerOptions.IgnoreModifiers;
			Assert.True(groups.Count > 60, $"Only {groups.Count} groups");
			foreach (var group in groups) {
				Assert.True(group.Count > 1 || (TestRuntime.IsMono && group[0].definition is PropertyDef));
				foreach (var (definition, _) in group) {
					var values = new List<object> { definition };
					if (definition is not PropertyDef)
						values.Add(CreateReference(definition, definition.DeclaringType));
					foreach (var (other, reflection) in group) {
						bool expected = definition == other || (!isCompared && HasSameNumberOfParams(definition, other));
						foreach (var value in values)
							Assert.True(expected == AreEqual(options, value, reflection), $"{value.GetType().Name} {definition.FullName} == {other.FullName}: expected {expected}");
					}
				}
			}
		}

		// The declaring type is instantiated: its generic parameters are replaced in the reflection member's types
		[Theory]
		[InlineData(SigComparerOptions.None)]
		[InlineData(SigComparerOptions.CompareDeclaringTypes)]
		public void MembersOfAGenericInstance(SigComparerOptions options) {
			var genericType = module.Find("Ns.Generic`2", isReflectionName: true)!;
			const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
			int count = 0;
			foreach (var (argument, reflectionArgument) in new (TypeSig, Type)[] {
				(module.CorLibTypes.String, typeof(string)),
				(new SZArraySig(new SZArraySig(module.CorLibTypes.Int32)), typeof(int[][])),
			}) {
				var instance = new TypeSpecUser(new GenericInstSig(new ClassSig(genericType), argument, argument));
				var members = loaded.Assembly.GetType("Ns.Generic`2")!.MakeGenericType(reflectionArgument, reflectionArgument).GetMembers(flags).Where(a => a is MethodBase or FieldInfo).ToDictionary(a => a.MetadataToken);
				foreach (var group in groups.Where(a => a[0].definition.DeclaringType == genericType && a[0].definition is not PropertyDef)) {
					foreach (var (definition, _) in group) {
						var reference = CreateReference(definition, instance);
						foreach (var (other, _) in group) {
							bool expected = definition == other || (!hasInnerModifiers && HasSameNumberOfParams(definition, other));
							Assert.True(expected == AreEqual(options, reference, members[other.MDToken.ToInt32()]), $"{reference.FullName} == {other.FullName}: expected {expected}");
							count++;
						}
					}
				}
			}
			Assert.True(count > 100, $"Only {count} comparisons");
		}

#if NET
		// A modified type can also be compared with a signature
		[Fact]
		public void ModifiedTypes() {
			foreach (var group in groups.Where(a => a[0].definition is FieldDef)) {
				foreach (var (definition, _) in group) {
					foreach (var (other, reflection) in group) {
						var type = ((FieldDef)definition).FieldType;
						var modifiedType = ((FieldInfo)reflection).GetModifiedFieldType();
						Assert.Equal(definition == other || !hasInnerModifiers, new SigComparer().Equals(type, modifiedType));
						Assert.True(new SigComparer(SigComparerOptions.IgnoreModifiers).Equals(modifiedType, type));
						Assert.Equal(new SigComparer().GetHashCode(type), new SigComparer().GetHashCode(modifiedType));
					}
				}
			}
		}
#endif

		// Reading the modifiers throws if the runtime can't load the type of a modifier: nothing is known about them, so the
		// members are equal, like on a runtime that doesn't have them
		[Fact]
		public void ModifierThatCanNotBeLoaded() {
			var created = new CreatedModule();
			var types = created.Module.CorLibTypes;
			var missingType = types.GetTypeRef("Ns", "NoSuchModifier");
			var missingAssembly = new TypeRefUser(created.Module, "Ns", "Modifier", new AssemblyRefUser("NoSuchAssembly", new Version(1, 0, 0, 0)));
			var signatures = new TypeSig[] {
				new PtrSig(new CModOptSig(missingType, types.Int32)),
				new PtrSig(new PtrSig(new CModOptSig(missingAssembly, types.Int32))),
				new SZArraySig(new CModOptSig(missingAssembly, types.Int32)),
			};
			for (int i = 0; i < signatures.Length; i++) {
				created.AddMethod("Method" + i, OpCodes.Ret.ToInstruction()).MethodSig!.Params.Add(signatures[i]);
				created.AddField("Field" + i, signatures[i]);
			}
			using var loadedAssembly = new LoadedAssembly(created.Write());
			var type = loadedAssembly.Assembly.GetType("Ns.Type")!;

			for (int i = 0; i < signatures.Length; i++) {
				var comparer = new SigComparer(SigComparerOptions.CompareDeclaringTypes);
				// The same comparer is used again after the exception
				for (int j = 0; j < 2; j++) {
					Assert.True(comparer.Equals(created.Type.FindMethod("Method" + i), type.GetMethod("Method" + i)));
					Assert.True(comparer.Equals(created.Type.FindField("Field" + i), type.GetField("Field" + i)));
				}
				Assert.False(comparer.Equals(created.Type.FindMethod("Method" + i), type.GetMethod("Method" + (i + 1) % signatures.Length)));
			}
		}
	}
}
