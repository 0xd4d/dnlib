// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// <see cref="TypeDef.Resolve(MemberRef)"/> finds the method that the CLR finds if a type has several
	/// methods with the same name and signature. These are the cases that depend on the kind of the type (a
	/// value type has an unboxed copy of every virtual method, and the CLR finds it first) and on whether a
	/// method is the default constructor (the CLR puts the last <c>instance void .ctor()</c> before the other
	/// methods, so it's found last).
	///
	/// <c>ClrMemberRefResolutionRuleTests</c> has the same cases and asks the runtime too: it finds the same
	/// methods, but it doesn't load an enum with a method, or a type with a constructor that has no
	/// <c>this</c> parameter or doesn't return <c>void</c>.
	/// </summary>
	public class TypeDefUnboxedAndDefaultCtorLookupTests {
		readonly ModuleDefUser module;

		ICorLibTypes CorLib => module.CorLibTypes;

		public TypeDefUnboxedAndDefaultCtorLookupTests() {
			module = new ModuleDefUser("Created.dll") { Kind = ModuleKind.Dll };
			new AssemblyDefUser("Created", new Version(1, 0, 0, 0)).Modules.Add(module);
		}

		TypeDefUser AddType(string baseTypeName) {
			var type = new TypeDefUser("", "Holder", CorLib.GetTypeRef("System", baseTypeName)) { Attributes = TypeAttributes.Public | TypeAttributes.Sealed };
			module.Types.Add(type);
			return type;
		}

		// Returns the index of the method that a reference by name and signature is resolved to
		int ResolveIndex(TypeDef type, string name, MethodSig signature) {
			var method = Assert.IsType<MethodDef>(type.Resolve(new MemberRefUser(module, name, signature, type)), exactMatch: false);
			return type.Methods.IndexOf(method);
		}

		// Found by mutation testing: a type whose base type is System.ValueType or System.Enum is a value type,
		// and the virtual method is then found before the non-virtual method (its unboxed copy is in the last
		// slot). In a class the non-virtual method is found first.
		[Theory]
		[InlineData("ValueType", 0)]
		[InlineData("Enum", 0)]
		[InlineData("Object", 1)]
		public void VirtualMethodOfAValueTypeIsFoundBeforeANonVirtualMethod(string baseTypeName, int expectedIndex) {
			var type = AddType(baseTypeName);
			var signature = MethodSig.CreateInstance(CorLib.Int32);
			type.Methods.Add(new MethodDefUser("Method", signature, MethodImplAttributes.IL,
				MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.HideBySig));
			type.Methods.Add(new MethodDefUser("Method", signature, MethodImplAttributes.IL, MethodAttributes.PrivateScope | MethodAttributes.HideBySig));

			Assert.Equal(expectedIndex, ResolveIndex(type, "Method", signature));
		}

		public enum CtorSig {
			Default,
			DefaultWithEmptySentinelList,
			OneParameter,
			NoThis,
			ReturnsInt32,
			GenericParameter,
		}

		MethodSig Create(CtorSig kind) {
			switch (kind) {
			case CtorSig.Default: return new MethodSig(CallingConvention.HasThis, 0, CorLib.Void);
			case CtorSig.DefaultWithEmptySentinelList: return new MethodSig(CallingConvention.HasThis, 0, CorLib.Void) { ParamsAfterSentinel = new List<TypeSig>() };
			case CtorSig.OneParameter: return new MethodSig(CallingConvention.HasThis, 0, CorLib.Void, CorLib.Int32);
			case CtorSig.NoThis: return new MethodSig(CallingConvention.Default, 0, CorLib.Void);
			case CtorSig.ReturnsInt32: return new MethodSig(CallingConvention.HasThis, 0, CorLib.Int32);
			case CtorSig.GenericParameter: return new MethodSig(CallingConvention.HasThis, 1, CorLib.Void);
			default: throw new ArgumentOutOfRangeException(nameof(kind));
			}
		}

		// Found by mutation testing: only a constructor whose signature is exactly 'instance void()' is the
		// default constructor. The last default constructor is found after every other method with that name,
		// so the first one of two is found. With any other signature the last one of two is found, like the
		// CLR does it with normal methods.
		[Theory]
		[InlineData(CtorSig.Default, 0)]
		[InlineData(CtorSig.DefaultWithEmptySentinelList, 0)]
		[InlineData(CtorSig.OneParameter, 1)]
		[InlineData(CtorSig.NoThis, 1)]
		[InlineData(CtorSig.ReturnsInt32, 1)]
		[InlineData(CtorSig.GenericParameter, 1)]
		public void OnlyTheLastConstructorWithTheDefaultCtorSigIsFoundLast(CtorSig kind, int expectedIndex) {
			var type = AddType("Object");
			var signature = Create(kind);
			var attributes = MethodAttributes.SpecialName | MethodAttributes.RTSpecialName | MethodAttributes.HideBySig;
			type.Methods.Add(new MethodDefUser(".ctor", signature, MethodImplAttributes.IL, attributes | MethodAttributes.PrivateScope));
			type.Methods.Add(new MethodDefUser(".ctor", signature, MethodImplAttributes.IL, attributes | MethodAttributes.Public));

			Assert.Equal(expectedIndex, ResolveIndex(type, ".ctor", signature));
		}
	}
}
