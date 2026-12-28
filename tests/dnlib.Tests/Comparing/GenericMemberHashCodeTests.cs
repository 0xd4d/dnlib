// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Comparing {
	/// <summary>
	/// The hash codes of the members of generic instances: members of different instances (eg. <c>List&lt;int&gt;</c> and
	/// <c>List&lt;string&gt;</c>) should have different hash codes, else a dictionary with many of them is slow, but all
	/// members that <see cref="SigComparer"/> says are equal must have the same hash code. A member of a generic type
	/// instantiated with its own generic parameters is equal to the reflection member of the generic type definition.
	/// </summary>
	public sealed class GenericMemberHashCodeTests : IDisposable {
#pragma warning disable CS0649 // The field is never assigned to
		public class Generic<A, B> {
			public A? Field;
			public A Method(A value) => value;
			public C GenericMethod<C>(A value, C other) => other;

			public class Nested<C> {
				public C? Field;
				public C Method(C value) => value;
				public D GenericMethod<D>(A value, D other) => other;
			}
		}
#pragma warning restore CS0649

		public static class Other<X, Y> {
			public static void Method<V, W>(V value, W other) { }
		}

		const BindingFlags AllMembers = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
		readonly ModuleDefMD module = ModuleDefMD.Load(typeof(GenericMemberHashCodeTests).Module.FullyQualifiedName, ModuleDef.CreateModuleContext());

		public void Dispose() => module.Dispose();

		TypeDef Find(Type type) => module.Find(type.FullName!, isReflectionName: true)!;

		static int GetHashCode(SigComparer comparer, object member) => member switch {
			IMethod { IsMethod: true } a => comparer.GetHashCode(a),
			IField a => comparer.GetHashCode(a),
			MethodBase a => comparer.GetHashCode(a),
			FieldInfo a => comparer.GetHashCode(a),
			_ => throw new ArgumentException(),
		};

		static bool AreEqual(SigComparer comparer, object a, object b) => (a, b) switch {
			(IMethod { IsMethod: true } x, IMethod { IsMethod: true } y) => comparer.Equals(x, y),
			(IMethod { IsMethod: true } x, MethodBase y) => comparer.Equals(x, y),
			(IField { IsField: true } x, IField { IsField: true } y) => comparer.Equals(x, y),
			(IField { IsField: true } x, FieldInfo y) => comparer.Equals(x, y),
			_ => false,
		};

		[Fact]
		public void MembersOfDifferentInstancesHaveDifferentHashCodes() {
			var types = new[] { typeof(int), typeof(string), typeof(object), typeof(int[]), typeof(Other<,>).GetGenericArguments()[1], typeof(Uri), typeof(List<int>), typeof(List<string>) };
			var importer = new Importer(module);
			var comparer = new SigComparer(SigComparerOptions.CompareMethodFieldDeclaringType);
			var method = Find(typeof(Generic<,>)).FindMethod(nameof(Generic<,>.Method))!;
			var field = Find(typeof(Generic<,>)).FindField(nameof(Generic<,>.Field))!;
			var hashCodes = new HashSet<int>();
			foreach (var a in types) {
				foreach (var b in types) {
					var type = typeof(Generic<,>).MakeGenericType(a, b);
					var typeSpec = new TypeSpecUser(new GenericInstSig(new ClassSig(method.DeclaringType), importer.ImportAsTypeSig(a), importer.ImportAsTypeSig(b)));
					var methodRef = new MemberRefUser(module, method.Name, method.MethodSig, typeSpec);
					var fieldRef = new MemberRefUser(module, field.Name, field.FieldSig, typeSpec);
					hashCodes.Add(comparer.GetHashCode(methodRef));
					hashCodes.Add(comparer.GetHashCode(fieldRef));

					var reflectionMethod = type.GetMethod(nameof(Generic<,>.Method));
					var reflectionField = type.GetField(nameof(Generic<,>.Field));
					Assert.True(comparer.Equals(methodRef, reflectionMethod) && comparer.Equals(fieldRef, reflectionField));
					Assert.Equal(comparer.GetHashCode(methodRef), comparer.GetHashCode(reflectionMethod));
					Assert.Equal(comparer.GetHashCode(fieldRef), comparer.GetHashCode(reflectionField));
				}
			}

			Assert.Equal(2 * types.Length * types.Length, hashCodes.Count);
		}

		// Many forms of the same types, also ones that aren't valid
		IEnumerable<TypeSig> GetForms(TypeSig sig) {
			yield return sig;
			yield return new CModOptSig(module.CorLibTypes.Object.TypeDefOrRef, sig);
			yield return new CModReqdSig(module.CorLibTypes.Int32.TypeDefOrRef, new PinnedSig(sig));
			yield return new ClassSig(new TypeSpecUser(sig));
			yield return new PinnedSig(new ValueTypeSig(new TypeSpecUser(new CModOptSig(module.CorLibTypes.Object.TypeDefOrRef, sig))));
		}

		IEnumerable<TypeSig> GetForms(Type type) {
			if (!type.IsGenericParameter)
				return GetForms(new Importer(module).ImportAsTypeSig(type));
			int number = type.GenericParameterPosition;
			if (type.DeclaringMethod is not null)
				return GetForms(new GenericMVar(number));
			var owner = Find(type.DeclaringType!);
			return GetForms(new GenericVar(number)).Concat([new GenericVar(number, owner), new VarZapSig(owner.GenericParameters[number].Rid, module)]);
		}

		[Theory]
		[InlineData(SigComparerOptions.CompareMethodFieldDeclaringType)]
		[InlineData(SigComparerOptions.CompareMethodFieldDeclaringType | SigComparerOptions.IgnoreModifiers)]
		[InlineData(SigComparerOptions.CompareMethodFieldDeclaringType | SigComparerOptions.DontCompareTypeScope | SigComparerOptions.DontCheckTypeEquivalence)]
		[InlineData(SigComparerOptions.CompareMethodFieldDeclaringType | SigComparerOptions.RawSignatureCompare)]
		[InlineData(SigComparerOptions.None)]
		public void EqualMembersHaveTheSameHashCode(SigComparerOptions options) {
			int equalToDefinition = 0, equalToInstance = 0, equalReferences = 0;
			foreach (var type in new[] { typeof(Generic<,>), typeof(Generic<,>.Nested<>) }) {
				var own = type.GetGenericArguments();
				var other = typeof(Other<,>).GetGenericArguments();
				// Not the first one: it has another number than GenericMethod()'s generic parameter
				var methodParam = typeof(Other<,>).GetMethod("Method")!.GetGenericArguments()[1];
				var typeDef = Find(type);
				foreach (string name in new[] { "Field", "Method", "GenericMethod" }) {
					var def = name == "Field" ? (IMemberRef)typeDef.FindField(name)! : typeDef.FindMethod(name)!;
					var dnlibMembers = new List<object> { def };
					var reflectionMembers = new List<object> { type.GetMember(name, AllMembers).Single() };
					var parents = new List<IMemberRefParent> { typeDef, new Importer(module).Import(type) };
					// The type's own generic parameters, another type's with the same numbers, in another order, and other types
					foreach (var args in new[] { new[] { own[0], own[1] }, [other[0], other[1]], [own[1], own[0]], [own[0], typeof(int)], [methodParam, own[1]] }) {
						var allArgs = own.Length == 2 ? args : [.. args, own[2]];
						reflectionMembers.Add(type.MakeGenericType(allArgs).GetMember(name, AllMembers).Single());
						var otherArgs = allArgs.Skip(1).Select(a => GetForms(a).First()).ToList();
						foreach (var arg in GetForms(allArgs[0]))
							parents.Add(new TypeSpecUser(new GenericInstSig(new ClassSig(typeDef), [arg, .. otherArgs])));
						foreach (var form in GetForms(new GenericInstSig(new ClassSig(typeDef), [.. allArgs.Select(a => GetForms(a).Last())])))
							parents.Add(new TypeSpecUser(form));
					}
					foreach (var parent in parents) {
						var memberRef = def is FieldDef field ? new MemberRefUser(module, name, field.FieldSig, parent) : new MemberRefUser(module, name, ((MethodDef)def).MethodSig, parent);
						dnlibMembers.Add(memberRef);
						if (name == "GenericMethod") {
							foreach (var arg in GetForms(typeof(int)).Concat(GetForms(methodParam)))
								dnlibMembers.Add(new MethodSpecUser(memberRef, new GenericInstMethodSig(arg)));
						}
					}
					if (name == "GenericMethod") {
						foreach (var method in reflectionMembers.Cast<MethodInfo>().ToArray()) {
							reflectionMembers.Add(method.MakeGenericMethod(typeof(int)));
							reflectionMembers.Add(method.MakeGenericMethod(methodParam));
						}
					}

					foreach (var a in dnlibMembers) {
						foreach (var b in dnlibMembers.Concat(reflectionMembers)) {
							if (a == b || !AreEqual(new SigComparer(options), a, b))
								continue;
							Assert.True(GetHashCode(new SigComparer(options), a) == GetHashCode(new SigComparer(options), b), $"{a} and {b} are equal but have different hash codes");
							if (b is not MemberInfo member)
								equalReferences++;
							else if (member.DeclaringType!.IsGenericTypeDefinition)
								equalToDefinition++;
							else
								equalToInstance++;
						}
					}
				}
			}
			Assert.True(equalToDefinition > 50 && equalToInstance > 100 && equalReferences > 100, $"{equalToDefinition}, {equalToInstance}, {equalReferences}");
		}
	}
}
