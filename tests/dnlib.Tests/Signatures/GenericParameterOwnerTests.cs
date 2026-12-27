// dnlib: See LICENSE.txt for more info

using System;
using System.Linq;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.Tests.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Signatures {
	/// <summary>
	/// A generic parameter in a signature (<c>!0</c>, <c>!!0</c>) only is a number. dnlib also stores its owner. If the
	/// signature is part of the code of a method, it's that method or its type. If it's the signature of a member
	/// reference (ECMA-335 II.23.2.2), it's the type of the referenced member, never the method that uses it.
	/// </summary>
	public sealed class GenericParameterOwnerTests : IDisposable {
		const string source = @"
public class Holder<TItem> {
	public static TItem Field;
	public static void NoParameters<TOther>() { }
	public static TValue Echo<TValue>(TItem item, TValue value) => value;
}
public class First<TFirst> {
	public void InstanceOfHolder() => Holder<TFirst>.NoParameters<int>();
	public TFirst Get(TFirst[,] array) => array[0, 1];
	public void Set(TFirst[,] array, TFirst value) => array[0, 1] = value;
	public ref TFirst Address(TFirst[,] array) => ref array[0, 1];
}
public class Second<TSecond> {
	public void InstanceOfHolder() => Holder<TSecond>.NoParameters<int>();
}
public class Caller {
	public TCaller Get<TCaller>(TCaller[,] array) => array[0, 1];
	public void InstanceOfHolder1<TCaller1>() => Holder<TCaller1>.NoParameters<int>();
	public void InstanceOfHolder2<TCaller2>() => Holder<TCaller2>.NoParameters<int>();
	public void Echo<TCaller>(TCaller value) => Holder<int>.Echo<TCaller>(1, value);
	public string EchoString() => Holder<int>.Echo<string>(1, """");
	public int Load() => Holder<int>.Field;
}";
		static readonly byte[] image = CSharpCompiler.Compile(source).Image;
		readonly ModuleDefMD module = ModuleDefMD.Load(image, ModuleDef.CreateModuleContext());

		public void Dispose() => module.Dispose();

		MethodDef GetMethod(string type, string method) => module.Find(type, isReflectionName: true)!.FindMethod(method)!;

		static T GetOperand<T>(MethodDef method) where T : class => method.Body!.Instructions.Select(a => a.Operand).OfType<T>().Single();

		static TypeSig GetArgumentOfClass(MemberRef memberRef) =>
			Assert.IsType<GenericInstSig>(Assert.IsType<TypeSpec>(memberRef.Class, exactMatch: false).TypeSig).GenericArguments[0];

		[Theory]
		[InlineData("Echo")]
		[InlineData("EchoString")]
		public void MethodParameterOfAMemberReferenceIsNotAParameterOfTheCaller(string caller) {
			var methodSpec = GetOperand<MethodSpec>(GetMethod("Caller", caller));
			var memberRef = Assert.IsType<MemberRef>(methodSpec.Method, exactMatch: false);

			// !!0 Holder<int>::Echo<!!0>(!0, !!0)
			var item = Assert.IsType<GenericVar>(memberRef.MethodSig!.Params[0]);
			Assert.Same(module.Find("Holder`1", isReflectionName: true), item.OwnerType);
			foreach (var type in new[] { memberRef.MethodSig.RetType, memberRef.MethodSig.Params[1] }) {
				var value = Assert.IsType<GenericMVar>(type);
				Assert.Null(value.OwnerMethod);
				Assert.Equal("!!0", value.FullName);
			}
			Assert.Equal("!!0 Holder`1<System.Int32>::Echo<!!0>(System.Int32,!!0)", memberRef.FullName);
		}

		[Fact]
		public void GenericArgumentOfAMethodSpecIsAParameterOfTheCaller() {
			var method = GetMethod("Caller", "Echo");

			var argument = Assert.IsType<GenericMVar>(GetOperand<MethodSpec>(method).GenericInstMethodSig.GenericArguments[0]);

			Assert.Same(method, argument.OwnerMethod);
			Assert.Equal("TCaller Holder`1<System.Int32>::Echo<TCaller>(System.Int32,TCaller)", GetOperand<MethodSpec>(method).FullName);
		}

		// The runtime creates the methods of an array type. They use the generic parameters of the array type.
		[Theory]
		[InlineData("Get", 0)]
		[InlineData("Set", 3)]
		[InlineData("Address", 0)]
		public void TypeParameterOfAnArrayMethodIsAParameterOfTheCaller(string name, int parameter) {
			var method = GetMethod("First`1", name);

			var sig = GetOperand<MemberRef>(method).MethodSig!;
			var type = parameter == 0 ? sig.RetType : sig.Params[parameter - 1];

			var typeParameter = Assert.IsType<GenericVar>(type is ByRefSig ? type.Next : type);
			Assert.Same(method.DeclaringType, typeParameter.OwnerType);
		}

		[Fact]
		public void MethodParameterOfAnArrayMethodIsAParameterOfTheCaller() {
			var method = GetMethod("Caller", "Get");

			Assert.Same(method, Assert.IsType<GenericMVar>(GetOperand<MemberRef>(method).MethodSig!.RetType).OwnerMethod);
		}

		// The class of a member reference can be a TypeSpec that isn't a generic instance or an array: CLASS and a token.
		// The compilers don't write it but the CLR accepts it.
		[Fact]
		public void MethodParameterOfAMemberReferenceWithATypeSpecOfAClassIsNotAParameterOfTheCaller() {
			var created = new CreatedModule();
			var int32 = created.Module.CorLibTypes.Int32;
			var memberRef = new MemberRefUser(created.Module, "Echo", MethodSig.CreateStaticGeneric(1, new GenericMVar(0), new GenericMVar(0)),
				new TypeSpecUser(new ClassSig(created.Type)));
			var methodSpec = new MethodSpecUser(memberRef, new GenericInstMethodSig(int32));
			foreach (var name in new[] { "Caller0", "Caller1" }) {
				var method = created.AddMethod(name, OpCodes.Ldc_I4_0.ToInstruction(), OpCodes.Call.ToInstruction(methodSpec), OpCodes.Pop.ToInstruction(), OpCodes.Ret.ToInstruction());
				method.MethodSig = MethodSig.CreateStaticGeneric(1, created.Module.CorLibTypes.Void);
				method.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T" + name));
			}
			using var readModule = created.WriteAndRead();

			foreach (var name in new[] { "Caller0", "Caller1" }) {
				var read = (MemberRef)GetOperand<MethodSpec>(CreatedModule.GetType(readModule).FindMethod(name)!).Method;
				Assert.IsType<ClassSig>(Assert.IsType<TypeSpec>(read.Class, exactMatch: false).TypeSig);
				Assert.Null(Assert.IsType<GenericMVar>(read.MethodSig!.RetType).OwnerMethod);
				Assert.Equal("!!0 Ns.Type::Echo<!!0>(!!0)", read.FullName);
			}
		}

		[Fact]
		public void FieldReferenceHasTheParametersOfItsType() {
			var memberRef = GetOperand<MemberRef>(GetMethod("Caller", "Load"));

			Assert.Same(module.Find("Holder`1", isReflectionName: true), Assert.IsType<GenericVar>(memberRef.FieldSig!.Type).OwnerType);
		}

		// The compiler writes one MethodSpec row for Holder<!0>::NoParameters<int> in First`1 and Second`1, and one for
		// Holder<!!0>::NoParameters<int> in the two generic methods. The owner didn't depend on the method that was read,
		// but on the one that was read first.
		[Theory]
		[InlineData("First`1", "InstanceOfHolder", "Second`1", "InstanceOfHolder")]
		[InlineData("Second`1", "InstanceOfHolder", "First`1", "InstanceOfHolder")]
		[InlineData("Caller", "InstanceOfHolder1", "Caller", "InstanceOfHolder2")]
		[InlineData("Caller", "InstanceOfHolder2", "Caller", "InstanceOfHolder1")]
		public void SharedMethodSpecHasTheParametersOfEachCaller(string type1, string method1, string type2, string method2) {
			var callers = new[] { GetMethod(type1, method1), GetMethod(type2, method2) };
			var methodSpecs = callers.Select(GetOperand<MethodSpec>).ToArray();

			Assert.Equal(methodSpecs[0].MDToken, methodSpecs[1].MDToken);
			for (int i = 0; i < callers.Length; i++) {
				var parameter = Assert.IsType<GenericSig>(GetArgumentOfClass((MemberRef)methodSpecs[i].Method), exactMatch: false);
				if (parameter is GenericVar)
					Assert.Same(callers[i].DeclaringType, parameter.OwnerType);
				else
					Assert.Same(callers[i], parameter.OwnerMethod);
			}
		}

		[Fact]
		public void MethodSpecWithoutParametersOfTheCallerIsShared() {
			// The generic parameters in the signature of Echo() aren't the caller's
			var methodSpec = GetOperand<MethodSpec>(GetMethod("Caller", "EchoString"));

			Assert.Same(methodSpec, module.ResolveMethodSpec(methodSpec.Rid));
		}

		// An importer whose context is First`1 and Caller::Echo(), and a target module that can resolve the types
		Importer CreateImporter() {
			Assert.True(((AssemblyResolver)module.Context.AssemblyResolver).AddToCache(module));
			var target = new ModuleDefUser("Target.dll", null, module.CorLibTypes.AssemblyRef) { Context = module.Context };
			new AssemblyDefUser("Target").Modules.Add(target);
			return new Importer(target, new GenericParamContext(module.Find("First`1", isReflectionName: true), GetMethod("Caller", "Echo")));
		}

		[Fact]
		public void ImportedMemberReferenceHasTheParametersOfItsType() {
			var importer = CreateImporter();

			var method = importer.Import((MemberRef)GetOperand<MethodSpec>(GetMethod("Caller", "EchoString")).Method)!;
			var field = importer.Import(GetOperand<MemberRef>(GetMethod("Caller", "Load")))!;

			var holder = module.Find("Holder`1", isReflectionName: true);
			Assert.Same(holder, Assert.IsType<GenericVar>(method.MethodSig!.Params[0]).OwnerType);
			Assert.Null(Assert.IsType<GenericMVar>(method.MethodSig.RetType).OwnerMethod);
			Assert.Equal("!!0 Holder`1<System.Int32>::Echo<!!0>(System.Int32,!!0)", method.FullName);
			Assert.Same(holder, Assert.IsType<GenericVar>(field.FieldSig!.Type).OwnerType);
		}

		[Fact]
		public void ReferenceToAnImportedDefinitionHasNoParametersOfTheContext() {
			var importer = CreateImporter();
			var holder = module.Find("Holder`1", isReflectionName: true)!;

			var method = importer.Import(holder.FindMethod("Echo"))!;
			var field = importer.Import(holder.FindField("Field"))!;

			Assert.False(Assert.IsType<GenericVar>(method.MethodSig!.Params[0]).HasOwner);
			Assert.False(Assert.IsType<GenericMVar>(method.MethodSig.RetType).HasOwner);
			Assert.False(Assert.IsType<GenericVar>(field.FieldSig!.Type).HasOwner);
		}

		[Fact]
		public void ImportedReflectionMembersHaveNoParametersOfTheContext() {
			var importer = CreateImporter();
			var context = importer.Import(new GenericVar(0)) is GenericVar var ? var.OwnerType : null;
			Assert.NotNull(context);

			var generic = importer.Import(typeof(ReflectionHolder<int>).GetMethod(nameof(ReflectionHolder<>.Echo)))!;
			var instance = importer.Import(typeof(ReflectionHolder<int>).GetMethod(nameof(ReflectionHolder<>.Echo))!.MakeGenericMethod(typeof(string)))!;
			var field = importer.Import(typeof(ReflectionHolder<int>).GetField(nameof(ReflectionHolder<>.Field)))!;

			foreach (var method in new[] { generic, ((MethodSpec)instance).Method }) {
				Assert.NotSame(context, Assert.IsType<GenericVar>(method.MethodSig!.Params[0]).OwnerType);
				Assert.Null(Assert.IsType<GenericMVar>(method.MethodSig.RetType).OwnerMethod);
			}
			Assert.NotSame(context, Assert.IsType<GenericVar>(field.FieldSig!.Type).OwnerType);
		}

		public class ReflectionHolder<TItem> {
			public TItem Field = default!;
			public TValue Echo<TValue>(TItem item, TValue value) => item is null ? value : value;
		}

		// Everything else that is imported is a part of the code of the context's method
		[Fact]
		public void OtherImportedSignaturesHaveTheParametersOfTheContext() {
			var importer = CreateImporter();
			var type = module.Find("First`1", isReflectionName: true);
			var method = GetMethod("Caller", "Echo");

			var methodSpec = importer.Import(GetOperand<MethodSpec>(method));
			Assert.Same(method, Assert.IsType<GenericMVar>(methodSpec!.GenericInstMethodSig.GenericArguments[0]).OwnerMethod);
			var classOfMethod = importer.Import((MemberRef)GetOperand<MethodSpec>(GetMethod("First`1", "InstanceOfHolder")).Method);
			Assert.Same(type, Assert.IsType<GenericVar>(GetArgumentOfClass(classOfMethod!)).OwnerType);
			var arrayMethod = importer.Import(GetOperand<MemberRef>(GetMethod("First`1", "Get")));
			Assert.Same(type, Assert.IsType<GenericVar>(arrayMethod!.MethodSig!.RetType).OwnerType);
			// Importing a member reference doesn't change the context
			Assert.Same(type, Assert.IsType<GenericVar>(importer.Import(new GenericVar(0))).OwnerType);
		}
	}
}
