// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// Base types that form a cycle (a corrupt file), eg. <c>A : [B]B</c> and <c>B : [A]A</c>. Each step calls the assembly
	/// resolver and searches the types of an assembly. The methods that look for a member in all base types stopped after
	/// 1000 steps.
	/// </summary>
	public class BaseTypeCycleTests {
		sealed class CountingResolver : IAssemblyResolver {
			public readonly Dictionary<string, Func<AssemblyDef>> Creators = [];
			public int Calls;

			public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) {
				Calls++;
				return assembly is not null && Creators.TryGetValue(assembly.Name, out var create) ? create() : null;
			}
		}

		// The type Ns.T of assembly A0. Its base type is Ns.T of A1, etc. The base type of the last one is Ns.T of A0.
		static TypeDef CreateCycle(int length, bool cached, bool generic, out CountingResolver resolver) {
			var res = resolver = new CountingResolver();
			var context = new ModuleContext(res);
			context.Resolver = new Resolver(res);
			for (int i = 0; i < length; i++) {
				string name = "A" + i, next = "A" + (i + 1) % length, methodName = "In" + i;
				AssemblyDef Create() {
					var module = new ModuleDefUser(name + ".dll") { Context = context };
					new AssemblyDefUser(name, new Version(1, 0, 0, 0)).Modules.Add(module);
					ITypeDefOrRef baseType = new TypeRefUser(module, "Ns", "T", new AssemblyRefUser(next, new Version(1, 0, 0, 0)));
					// T<U> : T<U[]>
					if (generic)
						baseType = new TypeSpecUser(new GenericInstSig(new ClassSig(baseType), new SZArraySig(new GenericVar(0))));
					var type = new TypeDefUser("Ns", "T", baseType);
					if (generic)
						type.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "U"));
					type.Methods.Add(new MethodDefUser(methodName, MethodSig.CreateInstance(module.CorLibTypes.Void), MethodAttributes.Public | MethodAttributes.Virtual));
					module.Types.Add(type);
					return module.Assembly!;
				}
				var cachedAssembly = Create();
				res.Creators.Add(name, cached ? () => cachedAssembly : Create);
			}
			return res.Creators["A0"]().ManifestModule!.Find("Ns.T", isReflectionName: true)!;
		}

		public static TheoryData<int, bool, bool> Cycles() {
			var data = new TheoryData<int, bool, bool>();
			foreach (int length in new[] { 1, 2, 7 }) {
				foreach (bool cached in new[] { false, true }) {
					data.Add(length, cached, false);
					data.Add(length, cached, true);
				}
			}
			return data;
		}

		[Theory]
		[MemberData(nameof(Cycles))]
		public void AMemberThatDoesNotExistIsNotSearchedForLong(int length, bool cached, bool generic) {
			var type = CreateCycle(length, cached, generic, out var resolver);
			var corLibTypes = type.Module!.CorLibTypes;
			var methodSig = MethodSig.CreateInstance(corLibTypes.Void);

			void Check(string what, Func<object?> find) {
				resolver.Calls = 0;
				Assert.Null(find());
				Assert.True(resolver.Calls <= 3 * length + 2, $"{what}: {resolver.Calls} calls");
			}
			Check("Resolve", () => type.Resolve(new MemberRefUser(type.Module, "None", methodSig, type)));
			Check("method", () => type.FindMethodCheckBaseType("None"));
			Check("method + sig", () => type.FindMethodCheckBaseType("None", methodSig));
			Check("field", () => type.FindFieldCheckBaseType("None"));
			Check("field + sig", () => type.FindFieldCheckBaseType("None", new FieldSig(corLibTypes.Int32)));
			Check("event", () => type.FindEventCheckBaseType("None"));
			Check("event + type", () => type.FindEventCheckBaseType("None", corLibTypes.Object.TypeDefOrRef));
			Check("property", () => type.FindPropertyCheckBaseType("None"));
			Check("property + sig", () => type.FindPropertyCheckBaseType("None", PropertySig.CreateInstance(corLibTypes.Int32)));
		}

		// All types of the cycle are searched
		[Theory]
		[MemberData(nameof(Cycles))]
		public void MembersOfAllTypesOfTheCycleAreFound(int length, bool cached, bool generic) {
			var type = CreateCycle(length, cached, generic, out _);
			var methodSig = MethodSig.CreateInstance(type.Module!.CorLibTypes.Void);

			for (int i = 0; i < length; i++) {
				string name = "In" + i;
				Assert.Equal(name, type.FindMethodCheckBaseType(name)?.Name.String);
				Assert.Equal(name, type.FindMethodCheckBaseType(name, methodSig)?.Name.String);
				Assert.Equal(name, (type.Resolve(new MemberRefUser(type.Module, name, methodSig, type)) as MethodDef)?.Name.String);
			}
		}

		// Two methods with the same name and signature: the base types are searched to find out which one is an override
		[Theory]
		[MemberData(nameof(Cycles))]
		public void VirtualMethodsWithTheSameSignatureAreFoundQuickly(int length, bool cached, bool generic) {
			var type = CreateCycle(length, cached, generic, out var resolver);
			var methodSig = MethodSig.CreateInstance(type.Module!.CorLibTypes.Void);
			for (int i = 0; i < 2; i++)
				type.Methods.Add(new MethodDefUser("Twice", methodSig, MethodAttributes.Public | MethodAttributes.Virtual));
			resolver.Calls = 0;

			Assert.NotNull(type.Resolve(new MemberRefUser(type.Module, "Twice", methodSig, type)));

			Assert.InRange(resolver.Calls, 1, 2 * (3 * length + 2));
		}

		// The same type name in other versions of an assembly isn't a cycle
		[Fact]
		public void ALongChainOfBaseTypesWithTheSameNameIsNotACycle() {
			const int Length = 100;
			var assemblies = new List<AssemblyDef>();
			var context = new ModuleContext(new VersionResolver(assemblies));
			context.Resolver = new Resolver(context.AssemblyResolver);
			for (int i = 0; i < Length; i++) {
				var module = new ModuleDefUser("A.dll") { Context = context };
				var assembly = new AssemblyDefUser("A", new Version(i, 0, 0, 0));
				assembly.Modules.Add(module);
				assemblies.Add(assembly);
				module.Types.Add(new TypeDefUser("Ns", "T", new TypeRefUser(module, "Ns", "T", new AssemblyRefUser("A", new Version(i + 1, 0, 0, 0)))));
			}
			var last = assemblies[Length - 1].ManifestModule!.Find("Ns.T", isReflectionName: true)!;
			var method = new MethodDefUser("M", MethodSig.CreateInstance(last.Module!.CorLibTypes.Void), MethodAttributes.Public);
			last.Methods.Add(method);

			Assert.Same(method, assemblies[0].ManifestModule!.Find("Ns.T", isReflectionName: true)!.FindMethodCheckBaseType("M"));
		}

		sealed class VersionResolver : IAssemblyResolver {
			readonly List<AssemblyDef> assemblies;
			public VersionResolver(List<AssemblyDef> assemblies) => this.assemblies = assemblies;

			public AssemblyDef? Resolve(IAssembly? assembly, ModuleDef? sourceModule) =>
				assembly is not null && assembly.Version.Major < assemblies.Count ? assemblies[assembly.Version.Major] : null;
		}
	}
}
