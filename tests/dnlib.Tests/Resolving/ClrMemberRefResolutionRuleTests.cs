// dnlib: See LICENSE.txt for more info

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.Tests.Reading;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Resolving {
	/// <summary>
	/// Which method or field a reference by name and signature (a MemberRef) is, in dnlib
	/// (<see cref="TypeDef.Resolve(MemberRef)"/>) and in the runtime that runs the tests (a method:
	/// <c>Module.ResolveMethod</c>, which uses the lookup that the JIT compiler uses,
	/// <c>MemberLoader::GetDescFromMemberRef</c>; a field: a method with an <c>ldtoken</c> instruction is
	/// called). These are the cases of
	/// <see cref="TypeDefResolveMethodOrderTests"/>, <see cref="TypeDefResolveFieldTests"/>,
	/// <c>TypeDefFindEdgeCaseTests</c> and <c>TypeDefUnboxedAndDefaultCtorLookupTests</c>, which only show what
	/// dnlib does.
	///
	/// Every test creates types and a reference to a member of one of them, and writes the file. A found member
	/// is described as "Holder method 2" (the second method of the type Holder), a member of the core library as
	/// "System.Object::ToString". The runtime throws a MissingMethodException or MissingFieldException if it
	/// doesn't find the member: that's "not found", as in dnlib. It can also refuse to load a type that dnlib
	/// reads: that's "throws" and the exception.
	/// </summary>
	public class ClrMemberRefResolutionRuleTests {
		const MethodAttributes NonVirtual = MethodAttributes.Public | MethodAttributes.HideBySig;
		const MethodAttributes Override = MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.Virtual;
		const MethodAttributes NewVirtual = Override | MethodAttributes.NewSlot;
		const MethodAttributes Constructor = MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName;
		const MethodAttributes ClassConstructor = MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName;

		const string NotFound = "not found";

		// dnlib searches a type and the 999 base types after it
		const int MaxBaseTypeDepth = 1000;

		readonly ModuleDefUser module;

		ICorLibTypes CorLib => module.CorLibTypes;

		public ClrMemberRefResolutionRuleTests() => module = CreateModule("Created");

		// The module references the core library of the runtime that runs the tests, so that dnlib finds the base
		// types that the runtime uses
		static ModuleDefUser CreateModule(string assemblyName) {
			var coreLibrary = typeof(object).Assembly.GetName();
			var coreLibraryRef = new AssemblyRefUser(coreLibrary.Name!, coreLibrary.Version!, new PublicKeyToken(coreLibrary.GetPublicKeyToken()));
			var module = new ModuleDefUser(assemblyName + ".dll", null, coreLibraryRef) { Kind = ModuleKind.Dll };
			new AssemblyDefUser(assemblyName, new Version(1, 0, 0, 0)).Modules.Add(module);
			return module;
		}

		static ModuleContext CreateContextWithTheCoreLibrary() {
			var context = ModuleDef.CreateModuleContext();
			var coreLibrary = ModuleDefMD.Load(typeof(object).Assembly.Location, context);
			Assert.True(((AssemblyResolver)context.AssemblyResolver).AddToCache(coreLibrary));
			return context;
		}

		// 'instance int32 ()'
		MethodSig IntSig => MethodSig.CreateInstance(CorLib.Int32);

		TypeDefUser AddClass(string name, ITypeDefOrRef? baseType = null) {
			var type = new TypeDefUser("", name, baseType ?? CorLib.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public };
			module.Types.Add(type);
			return type;
		}

		TypeDefUser AddStruct(string name, string baseTypeName = "ValueType") {
			var type = AddClass(name, CorLib.GetTypeRef("System", baseTypeName));
			type.Attributes |= TypeAttributes.Sealed;
			Assert.True(type.IsValueType);
			return type;
		}

		// Adds a method with a body that returns nothing or 0. The tests never call it.
		static MethodDefUser AddMethod(TypeDef owner, string name, MethodSig? signature, MethodAttributes attributes) {
			var method = new MethodDefUser(name, signature, MethodImplAttributes.IL, attributes) { Body = new CilBody() };
			if (signature is not null && signature.RetType.RemovePinnedAndModifiers().GetElementType() != ElementType.Void)
				method.Body.Instructions.Add(OpCodes.Ldc_I4_0.ToInstruction());
			method.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
			owner.Methods.Add(method);
			return method;
		}

		static FieldDefUser AddField(TypeDef owner, string name, TypeSig fieldType, FieldAttributes attributes) {
			var field = new FieldDefUser(name, new FieldSig(fieldType), attributes);
			owner.Fields.Add(field);
			return field;
		}

		MemberRefUser MethodRef(ITypeDefOrRef type, string name, MethodSig signature) => new MemberRefUser(module, name, signature, type);
		MemberRefUser FieldRef(ITypeDefOrRef type, string name, TypeSig fieldType) => new MemberRefUser(module, name, new FieldSig(fieldType), type);

		// Adds the type "References" with a method that uses the reference. A method reference: 'static void Use()',
		// which is never called. A field reference: 'static RuntimeFieldHandle Use()', which returns the field.
		static TypeDef AddReferences(ModuleDef module, MemberRef reference) {
			var type = new TypeDefUser("", "References", module.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public };
			module.Types.Add(type);
			var returnType = reference.IsFieldRef ? new ValueTypeSig(module.CorLibTypes.GetTypeRef("System", "RuntimeFieldHandle")) : (TypeSig)module.CorLibTypes.Void;
			var use = new MethodDefUser("Use", MethodSig.CreateStatic(returnType), MethodImplAttributes.IL, MethodAttributes.Public | MethodAttributes.Static) { Body = new CilBody() };
			use.Body.Instructions.Add(OpCodes.Ldtoken.ToInstruction(reference));
			if (!reference.IsFieldRef)
				use.Body.Instructions.Add(OpCodes.Pop.ToInstruction());
			use.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
			type.Methods.Add(use);
			return type;
		}

		static byte[] Write(ModuleDef module) {
			var stream = new MemoryStream();
			module.Write(stream);
			return stream.ToArray();
		}

		static MemberRef GetReference(ModuleDef written) =>
			written.Find("References", isReflectionName: true)!.FindMethod("Use")!.Body!.Instructions.Select(a => a.Operand).OfType<MemberRef>().Single();

		// "Holder method 2": the second method of Holder
		static string Describe(ModuleDef written, IMemberDef? member) {
			if (member is null)
				return NotFound;
			var type = member.DeclaringType!;
			if (member.Module != written)
				return type.FullName + "::" + member.Name;
			if (member is MethodDef method)
				return type.Name + " method " + (type.Methods.IndexOf(method) + 1).ToString(CultureInfo.InvariantCulture);
			return type.Name + " field " + (type.Fields.IndexOf((FieldDef)member) + 1).ToString(CultureInfo.InvariantCulture);
		}

		// 'written' is the module of the member, read by dnlib
		static string Describe(ModuleDef written, System.Reflection.Module runtimeModule, System.Reflection.MemberInfo member) {
			if (member.Module != runtimeModule)
				return member.DeclaringType!.FullName + "::" + member.Name;
			return Describe(written, Assert.IsType<IMemberDef>(written.ResolveToken(member.MetadataToken), exactMatch: false));
		}

		// Calls a static method without parameters, the exception is the one that the method or the JIT compiler threw
		static object? Call(System.Reflection.Assembly assembly, string typeName, string methodName) {
			try {
				return assembly.GetType(typeName, throwOnError: true)!.GetMethod(methodName)!.Invoke(null, null);
			}
			catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is not null) {
				System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
				throw;
			}
		}

		// A method is found with Module.ResolveMethod. A field is found by the JIT compiler when Use() is called:
		// Module.ResolveField doesn't say that the field is missing (it then looks for a literal field with a
		// token that must be a Field token).
		static string ResolveWithTheRuntime(ModuleDef writtenTarget, System.Reflection.Module target, System.Reflection.Module moduleOfReference, MemberRef reference) {
			try {
				if (reference.IsFieldRef) {
					var handle = (RuntimeFieldHandle)Call(moduleOfReference.Assembly, "References", "Use")!;
					return Describe(writtenTarget, target, System.Reflection.FieldInfo.GetFieldFromHandle(handle));
				}
				return Describe(writtenTarget, target, moduleOfReference.ResolveMethod(reference.MDToken.ToInt32())!);
			}
			catch (MissingMemberException) {
				return NotFound;
			}
		}

		// Writes the module and asks dnlib and the runtime which member the reference is. 'longChain': the types
		// of AddLongChain() are used. 'askOnlyDotNet' (always with a long chain): .NET Framework isn't asked.
		// These cases weren't tried with it, and a runtime that has no stack left or reads memory that isn't
		// there stops the tests.
		void AssertResolved(string expectedDnlib, string expectedRuntime, MemberRef reference, bool longChain = false, bool askOnlyDotNet = false, Func<byte[], byte[]>? patch = null) {
			AddReferences(module, reference);
			var image = Write(module);
			if (patch is not null)
				image = patch(image);
			using (var written = ModuleDefMD.Load(image, CreateContextWithTheCoreLibrary())) {
				var writtenReference = GetReference(written);
				string dnlib = Describe(written, writtenReference.DeclaringType.ResolveTypeDef()?.Resolve(writtenReference) as IMemberDef);
				Func<string> askRuntime = () => {
					using (var loaded = new LoadedAssembly(image)) {
						var runtimeModule = loaded.Assembly.ManifestModule;
						Func<string> resolve = () => ResolveWithTheRuntime(written, runtimeModule, runtimeModule, writtenReference);
						return longChain ? AskWithLoadedLongChain(loaded.Assembly, resolve) : resolve();
					}
				};
				if (longChain || askOnlyDotNet)
					ClrReaderComparison.AssertReadAskOnlyDotNet(expectedDnlib, dnlib, expectedRuntime, askRuntime);
				else
					ClrReaderComparison.AssertRead(expectedDnlib, dnlib, expectedRuntime, askRuntime);
			}
		}

		// Method names

		[Theory]
		[InlineData("Method", "Holder method 1", "Holder method 1")]
		[InlineData("METHOD", "not found", "not found")]
		[InlineData("method", "not found", "not found")]
		public void MethodNamesAreCaseSensitive(string name, string expectedDnlib, string expectedRuntime) {
			var type = AddClass("Holder");
			AddMethod(type, "Method", IntSig, NonVirtual);

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(type, name, IntSig));
		}

		[Theory]
		[InlineData("not found", "not found")]
		public void VirtualMethodWithAnotherSignatureIsNotFound(string expectedDnlib, string expectedRuntime) {
			var type = AddClass("Holder");
			AddMethod(type, "Method", MethodSig.CreateInstance(CorLib.Int32, CorLib.Int32), NewVirtual);

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(type, "Method", IntSig));
		}

		// A method without a signature (the Signature column is 0, an empty blob)
		[Theory]
		[InlineData(NonVirtual, "not found", "throws TypeLoadException")]
		[InlineData(NewVirtual, "not found", "throws TypeLoadException")]
		[InlineData(Constructor, "not found", "throws TypeLoadException")]
		public void MethodWithoutASignature(MethodAttributes attributes, string expectedDnlib, string expectedRuntime) {
			var type = AddClass("Holder");
			AddMethod(type, "Method", IntSig, attributes);

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(type, "Method", IntSig), askOnlyDotNet: true, patch: image => {
				var patcher = new MetadataPatcher(image);
				patcher.SetCell(Table.Method, patcher.FindRow(Table.Method, "Name", "Method"), "Signature", 0);
				return patcher.ToArray();
			});
		}

		// Base types

		// Adds the types "T0" (returned), "T1", ... Every type's base type is the next one. The last type has the
		// number MaxBaseTypeDepth: it's the first one that dnlib doesn't search.
		TypeDefUser[] AddLongChain() {
			var types = new TypeDefUser[MaxBaseTypeDepth + 1];
			for (int i = MaxBaseTypeDepth; i >= 0; i--)
				types[i] = AddClass("T" + i.ToString(CultureInfo.InvariantCulture), i == MaxBaseTypeDepth ? null : types[i + 1]);
			return types;
		}

		// The runtime loads the base type of a type before the type, and the base type of that type before it, and
		// it searches the base types in the same way: with 1000 base types that could need more stack than the
		// thread has. So the runtime is asked by a thread with a big stack, which first loads the types one by one
		// from the last base type to the first type.
		static string AskWithLoadedLongChain(System.Reflection.Assembly assembly, Func<string> askRuntime) {
			string? result = null;
			Exception? exception = null;
			var thread = new Thread(() => {
				try {
					for (int i = MaxBaseTypeDepth; i >= 0; i--)
						assembly.GetType("T" + i.ToString(CultureInfo.InvariantCulture), throwOnError: true);
					result = askRuntime();
				}
				catch (Exception ex) {
					exception = ex;
				}
			}, 64 * 1024 * 1024);
			thread.Start();
			thread.Join();
			if (exception is not null)
				System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception).Throw();
			return result!;
		}

		// The runtime has no limit: it finds a method of the 1000th base type, dnlib doesn't
		[Theory]
		[InlineData(MaxBaseTypeDepth - 1, "T999 method 1", "T999 method 1")]
		[InlineData(MaxBaseTypeDepth, "not found", "T1000 method 1")]
		public void BaseTypesAreSearchedUpToTheMaxDepthByDnlib(int depth, string expectedDnlib, string expectedRuntime) {
			var types = AddLongChain();
			AddMethod(types[depth], "Method", IntSig, NonVirtual);

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(types[0], "Method", IntSig), longChain: true);
		}

		// Two virtual methods that don't create a new slot: the first one is found if a base type has a virtual
		// method that they override, else the last one. dnlib doesn't see the method of the 1000th base type.
		[Theory]
		[InlineData(MaxBaseTypeDepth - 1, "T0 method 1", "T0 method 1")]
		[InlineData(MaxBaseTypeDepth, "T0 method 2", "T0 method 1")]
		public void OverriddenMethodIsSearchedUpToTheMaxDepthByDnlib(int depth, string expectedDnlib, string expectedRuntime) {
			var types = AddLongChain();
			AddMethod(types[0], "Method", IntSig, Override);
			AddMethod(types[0], "Method", IntSig, Override);
			AddMethod(types[depth], "Method", IntSig, NewVirtual);

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(types[0], "Method", IntSig), longChain: true);
		}

		// A type that is its own base type: dnlib stops after 1000 types, the runtime doesn't load the type
		[Theory]
		[InlineData("not found", "throws TypeLoadException")]
		public void TypeThatIsItsOwnBaseType(string expectedDnlib, string expectedRuntime) {
			var type = AddClass("Holder");
			type.BaseType = type;

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(type, "Method", IntSig), askOnlyDotNet: true);
		}

		// A value type has the virtual methods of its base types but not their other methods, a class has both.
		// MemberwiseClone isn't virtual.
		[Theory]
		[InlineData("ValueType", "MemberwiseClone", "not found", "not found")]
		[InlineData("ValueType", "ToString", "System.ValueType::ToString", "System.ValueType::ToString")]
		[InlineData("ValueType", "Finalize", "System.Object::Finalize", "System.Object::Finalize")]
		[InlineData("Enum", "MemberwiseClone", "not found", "not found")]
		[InlineData("Enum", "ToString", "System.Enum::ToString", "System.Enum::ToString")]
		[InlineData("Object", "MemberwiseClone", "System.Object::MemberwiseClone", "System.Object::MemberwiseClone")]
		[InlineData("Object", "ToString", "System.Object::ToString", "System.Object::ToString")]
		public void ValueTypeDoesNotInheritNonVirtualMethods(string baseTypeName, string name, string expectedDnlib, string expectedRuntime) {
			var type = baseTypeName == "Object" ? AddClass("Holder") : AddStruct("Holder", baseTypeName);
			if (baseTypeName == "Enum")
				AddField(type, "value__", CorLib.Int32, FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName);
			var returnType = name == "MemberwiseClone" ? CorLib.Object : name == "ToString" ? CorLib.String : (TypeSig)CorLib.Void;

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(type, name, MethodSig.CreateInstance(returnType)));
		}

		// An interface with a base type
		[Theory]
		[InlineData("not found", "throws TypeLoadException")]
		public void BaseTypeOfAnInterfaceIsNotSearched(string expectedDnlib, string expectedRuntime) {
			var baseType = AddClass("Base");
			AddMethod(baseType, "Method", IntSig, NewVirtual);
			var type = AddClass("IHolder", baseType);
			type.Attributes |= TypeAttributes.Interface | TypeAttributes.Abstract;

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(type, "Method", IntSig));
		}

		// Several methods with the same name and signature

		// A value type's virtual method is found before its other methods, a class's virtual method after them.
		// A type whose base type is System.Enum is a value type too, but the runtime doesn't load an enum that
		// has a method (with or without a value__ field).
		[Theory]
		[InlineData("ValueType", true, MethodAttributes.Public, "Holder method 1", "Holder method 1")]
		[InlineData("ValueType", false, MethodAttributes.Public, "Holder method 2", "Holder method 2")]
		[InlineData("ValueType", true, MethodAttributes.PrivateScope, "Holder method 1", "Holder method 1")]
		[InlineData("Enum", true, MethodAttributes.Public, "Holder method 1", "throws TypeLoadException")]
		[InlineData("Enum", false, MethodAttributes.Public, "Holder method 2", "throws TypeLoadException")]
		[InlineData("EnumWithoutField", true, MethodAttributes.PrivateScope, "Holder method 1", "throws TypeLoadException")]
		[InlineData("Object", true, MethodAttributes.Public, "Holder method 2", "Holder method 2")]
		[InlineData("Object", false, MethodAttributes.Public, "Holder method 1", "Holder method 1")]
		[InlineData("Object", true, MethodAttributes.PrivateScope, "Holder method 2", "Holder method 2")]
		public void VirtualMethodOfAValueTypeIsFoundBeforeANonVirtualMethod(string baseTypeName, bool virtualIsFirst, MethodAttributes nonVirtualAccess, string expectedDnlib, string expectedRuntime) {
			var type = baseTypeName == "Object" ? AddClass("Holder") : AddStruct("Holder", baseTypeName == "EnumWithoutField" ? "Enum" : baseTypeName);
			if (baseTypeName == "Enum")
				AddField(type, "value__", CorLib.Int32, FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName);
			if (virtualIsFirst)
				AddMethod(type, "Method", IntSig, NewVirtual);
			AddMethod(type, "Method", IntSig, nonVirtualAccess | MethodAttributes.HideBySig);
			if (!virtualIsFirst)
				AddMethod(type, "Method", IntSig, NewVirtual);

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(type, "Method", IntSig));
		}

		[Theory]
		[InlineData(NewVirtual, "Holder method 2", "Holder method 2")]
		[InlineData(NonVirtual, "Holder method 2", "Holder method 2")]
		public void LastOfTwoMethodsOfAValueTypeIsFound(MethodAttributes attributes, string expectedDnlib, string expectedRuntime) {
			var type = AddStruct("Holder");
			AddMethod(type, "Method", IntSig, attributes);
			AddMethod(type, "Method", IntSig, attributes);

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(type, "Method", IntSig));
		}

		[Theory]
		[InlineData("Base method 2", "Base method 2")]
		public void LastOfTwoNonVirtualMethodsOfABaseTypeIsFound(string expectedDnlib, string expectedRuntime) {
			var baseType = AddClass("Base");
			AddMethod(baseType, "Method", IntSig, NonVirtual);
			AddMethod(baseType, "Method", IntSig, NonVirtual);
			var type = AddClass("Derived", baseType);

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(type, "Method", IntSig));
		}

		// A base type's virtual method is found before its other methods, the type's own virtual method after them
		[Theory]
		[InlineData("Derived", "Base method 1", "Base method 1")]
		[InlineData("Base", "Base method 2", "Base method 2")]
		public void VirtualMethodOfABaseTypeIsFoundBeforeItsNonVirtualMethod(string referencedType, string expectedDnlib, string expectedRuntime) {
			var baseType = AddClass("Base");
			AddMethod(baseType, "Method", IntSig, NewVirtual);
			AddMethod(baseType, "Method", IntSig, NonVirtual);
			var type = AddClass("Derived", baseType);

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(referencedType == "Base" ? baseType : type, "Method", IntSig));
		}

		// If several virtual methods of a base type match, the last one is found
		[Theory]
		[InlineData("Base method 2", "Base method 2")]
		public void LastOfTwoVirtualMethodsOfABaseTypeIsFound(string expectedDnlib, string expectedRuntime) {
			var baseType = AddClass("Base");
			AddMethod(baseType, "Method", IntSig, Override);
			AddMethod(baseType, "Method", IntSig, Override);
			AddMethod(baseType, "Method", MethodSig.CreateInstance(CorLib.Int32, CorLib.Int32), Override);
			AddMethod(baseType, "Method", IntSig, NonVirtual);
			var type = AddClass("Derived", baseType);

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(type, "Method", IntSig));
		}

		// Two virtual methods that don't create a new slot

		TypeDefUser AddTypeWithTwoOverrides(ITypeDefOrRef? baseType) {
			var type = AddClass("Holder", baseType);
			AddMethod(type, "Method", IntSig, Override);
			AddMethod(type, "Method", IntSig, Override);
			return type;
		}

		// The first one is found if a base type has a virtual instance method with the same name that they
		// override, else the last one. The runtime doesn't load a class with a static virtual method.
		[Theory]
		[InlineData("Method", NewVirtual, "Holder method 1", "Holder method 1")]
		[InlineData("Method", NonVirtual, "Holder method 2", "Holder method 2")]
		[InlineData("Method", NewVirtual | MethodAttributes.Static, "Holder method 2", "throws TypeLoadException")]
		[InlineData("Other", NewVirtual, "Holder method 2", "Holder method 2")]
		public void FirstOfTwoOverridesIsFoundIfABaseMethodIsOverridden(string baseMethodName, MethodAttributes baseMethodAttributes, string expectedDnlib, string expectedRuntime) {
			var baseType = AddClass("Base");
			var signature = (baseMethodAttributes & MethodAttributes.Static) != 0 ? MethodSig.CreateStatic(CorLib.Int32) : IntSig;
			AddMethod(baseType, baseMethodName, signature, baseMethodAttributes);
			var type = AddTypeWithTwoOverrides(baseType);

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(type, "Method", IntSig));
		}

		// The base type is an interface that has a base type
		[Theory]
		[InlineData("Holder method 2", "throws TypeLoadException")]
		public void MethodOfTheBaseTypeOfAnInterfaceIsNotOverridden(string expectedDnlib, string expectedRuntime) {
			var baseType = AddClass("Base");
			AddMethod(baseType, "Method", IntSig, NewVirtual);
			var interfaceType = AddClass("IBase", baseType);
			interfaceType.Attributes |= TypeAttributes.Interface | TypeAttributes.Abstract;
			var type = AddTypeWithTwoOverrides(interfaceType);

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(type, "Method", IntSig));
		}

		// Constructors

		[Theory]
		[InlineData("Holder method 1", "Holder method 1")]
		public void FirstOfTwoClassConstructorsIsFound(string expectedDnlib, string expectedRuntime) {
			var type = AddClass("Holder");
			var signature = MethodSig.CreateStatic(CorLib.Void);
			AddMethod(type, ".cctor", signature, ClassConstructor);
			AddMethod(type, ".cctor", signature, ClassConstructor);

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(type, ".cctor", signature));
		}

		public enum CtorSig {
			Default,
			OneParameter,
			NoThis,
			ReturnsInt32,
			GenericParameter,
		}

		MethodSig Create(CtorSig kind) {
			switch (kind) {
			case CtorSig.Default: return new MethodSig(CallingConvention.HasThis, 0, CorLib.Void);
			case CtorSig.OneParameter: return new MethodSig(CallingConvention.HasThis, 0, CorLib.Void, CorLib.Int32);
			case CtorSig.NoThis: return new MethodSig(CallingConvention.Default, 0, CorLib.Void);
			case CtorSig.ReturnsInt32: return new MethodSig(CallingConvention.HasThis, 0, CorLib.Int32);
			case CtorSig.GenericParameter: return new MethodSig(CallingConvention.HasThis | CallingConvention.Generic, 1, CorLib.Void);
			default: throw new ArgumentOutOfRangeException(nameof(kind));
			}
		}

		// The first of two default constructors is found: the runtime has the last 'instance void .ctor()' before
		// the type's other methods. With any other signature the last of two constructors is found.
		[Theory]
		[InlineData(CtorSig.Default, MethodAttributes.Public, "Holder method 1", "Holder method 1")]
		[InlineData(CtorSig.Default, MethodAttributes.PrivateScope, "Holder method 1", "Holder method 1")]
		[InlineData(CtorSig.OneParameter, MethodAttributes.Public, "Holder method 2", "Holder method 2")]
		[InlineData(CtorSig.OneParameter, MethodAttributes.PrivateScope, "Holder method 2", "Holder method 2")]
		[InlineData(CtorSig.NoThis, MethodAttributes.PrivateScope, "Holder method 2", "throws TypeLoadException")]
		[InlineData(CtorSig.ReturnsInt32, MethodAttributes.PrivateScope, "Holder method 2", "throws TypeLoadException")]
		[InlineData(CtorSig.GenericParameter, MethodAttributes.PrivateScope, "Holder method 2", "Holder method 2")]
		public void OnlyTheLastDefaultConstructorIsFoundLast(CtorSig kind, MethodAttributes firstAccess, string expectedDnlib, string expectedRuntime) {
			var type = AddClass("Holder");
			var signature = Create(kind);
			var attributes = MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName;
			var first = AddMethod(type, ".ctor", signature, attributes | firstAccess);
			var last = AddMethod(type, ".ctor", signature, attributes | MethodAttributes.Public);
			if (kind == CtorSig.GenericParameter) {
				first.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
				last.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			}

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(type, ".ctor", signature));
		}

		// Generic methods

		// A method with a generic parameter (a GenericParam row) whose signature isn't generic. That isn't valid,
		// but it's the only way a generic method and another method can match the same reference.
		MethodDefUser AddGenericMethodWithNormalSignature(TypeDef owner) {
			var method = AddMethod(owner, "Method", IntSig, NonVirtual);
			method.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			return method;
		}

		// dnlib and .NET find different methods if the type isn't generic. The runtime has the generic methods
		// of such a type before its other methods, so they're found last, and dnlib does the same. But for the
		// runtime a method is generic if its signature is generic (MethodTableBuilder::EnumerateClassMethods:
		// "Only read the generic parameter table if the method signature is generic"), and for dnlib if it has
		// generic parameters. So the runtime finds the last method here, and dnlib the method without generic
		// parameters. In a generic type all methods are in declaration order.
		[Theory]
		[InlineData(false, false, "Holder method 1", "Holder method 2")]
		[InlineData(false, true, "Holder method 1", "Holder method 2")]
		[InlineData(true, false, "Holder`1 method 2", "Holder`1 method 2")]
		[InlineData(true, true, "Holder`1 method 2", "Holder`1 method 2")]
		public void GenericMethodWithANormalSignature(bool genericType, bool referenceDerivedType, string expectedDnlib, string expectedRuntime) {
			var holder = AddClass(genericType ? "Holder`1" : "Holder");
			if (genericType)
				holder.GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));
			AddMethod(holder, "Method", IntSig, NonVirtual);
			AddGenericMethodWithNormalSignature(holder);
			ITypeDefOrRef holderOfInt32 = genericType ? new TypeSpecUser(new GenericInstSig(new ClassSig(holder), CorLib.Int32)) : holder;
			var type = referenceDerivedType ? AddClass("Derived", holderOfInt32) : holderOfInt32;

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(type, "Method", IntSig));
		}

		// The same difference with two methods that have a generic signature, if only one of them has a generic
		// parameter: for the runtime both are generic methods and it finds the last one, dnlib finds the one
		// without a generic parameter
		[Theory]
		[InlineData(true, "Holder method 2", "Holder method 2")]
		[InlineData(false, "Holder method 1", "Holder method 2")]
		public void GenericSignatureWithoutAGenericParameter(bool firstHasGenericParameter, string expectedDnlib, string expectedRuntime) {
			var type = AddClass("Holder");
			var signature = MethodSig.CreateInstanceGeneric(1, CorLib.Int32);
			var first = AddMethod(type, "Method", signature, NonVirtual);
			var last = AddMethod(type, "Method", signature, NonVirtual);
			(firstHasGenericParameter ? first : last).GenericParameters.Add(new GenericParamUser(0, GenericParamAttributes.NonVariant, "T"));

			AssertResolved(expectedDnlib, expectedRuntime, MethodRef(type, "Method", signature));
		}

		// Fields

		[Theory]
		[InlineData("Field", "Holder field 1", "Holder field 1")]
		[InlineData("FIELD", "not found", "not found")]
		[InlineData("field", "not found", "not found")]
		public void FieldNamesAreCaseSensitive(string name, string expectedDnlib, string expectedRuntime) {
			var type = AddClass("Holder");
			AddField(type, "Field", CorLib.Int32, FieldAttributes.Public);

			AssertResolved(expectedDnlib, expectedRuntime, FieldRef(type, name, CorLib.Int32));
		}

		// A literal field (a constant) is never found
		[Theory]
		[InlineData("not found", "not found")]
		public void LiteralFieldIsNotFound(string expectedDnlib, string expectedRuntime) {
			var type = AddClass("Holder");
			AddField(type, "Field", CorLib.Int32, FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal).Constant = new ConstantUser(1);

			AssertResolved(expectedDnlib, expectedRuntime, FieldRef(type, "Field", CorLib.Int32));
		}

		[Theory]
		[InlineData("Holder field 2", "Holder field 2")]
		public void LiteralFieldIsSkippedIfSeveralStaticFieldsMatch(string expectedDnlib, string expectedRuntime) {
			var type = AddClass("Holder");
			AddField(type, "Field", CorLib.Int32, FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal).Constant = new ConstantUser(1);
			AddField(type, "Field", CorLib.Int32, FieldAttributes.Public | FieldAttributes.Static);
			AddField(type, "Field", CorLib.Int32, FieldAttributes.PrivateScope | FieldAttributes.Static);

			AssertResolved(expectedDnlib, expectedRuntime, FieldRef(type, "Field", CorLib.Int32));
		}

		[Theory]
		[InlineData("Holder field 2", "Holder field 2")]
		public void FieldWithAnotherTypeIsSkippedIfSeveralStaticFieldsMatch(string expectedDnlib, string expectedRuntime) {
			var type = AddClass("Holder");
			AddField(type, "Field", CorLib.String, FieldAttributes.Public | FieldAttributes.Static);
			AddField(type, "Field", CorLib.Int32, FieldAttributes.Public | FieldAttributes.Static);
			AddField(type, "Field", CorLib.Int32, FieldAttributes.PrivateScope | FieldAttributes.Static);

			AssertResolved(expectedDnlib, expectedRuntime, FieldRef(type, "Field", CorLib.Int32));
		}

		// A field of a base type isn't found by a reference to the derived type
		[Theory]
		[InlineData(FieldAttributes.Public, "not found", "not found")]
		[InlineData(FieldAttributes.Public | FieldAttributes.Static, "not found", "not found")]
		public void FieldOfABaseTypeIsNotFound(FieldAttributes attributes, string expectedDnlib, string expectedRuntime) {
			var baseType = AddClass("Base");
			AddField(baseType, "Field", CorLib.Int32, attributes);
			var type = AddClass("Derived", baseType);

			AssertResolved(expectedDnlib, expectedRuntime, FieldRef(type, "Field", CorLib.Int32));
		}

		// A field whose name is the empty string is found by a reference with that name
		[Theory]
		[InlineData("Holder field 2", "Holder field 2")]
		public void FieldWithAnEmptyNameIsFound(string expectedDnlib, string expectedRuntime) {
			var type = AddClass("Holder");
			AddField(type, "Field", CorLib.Int32, FieldAttributes.Public);
			AddField(type, "", CorLib.Int32, FieldAttributes.Public);

			AssertResolved(expectedDnlib, expectedRuntime, FieldRef(type, "", CorLib.Int32));
		}

		// Private scope members and references in another assembly

		// Two assemblies: a type with a private scope member (or a public one), and a reference to the member in
		// each of them. The lookup finds the member for both references. Using it is another thing: the runtime
		// lets only code of the member's module use a private scope member (ClassLoader::CheckAccessMember), and
		// dnlib's FindMethod and FindField only return one to the member's module (or with the
		// PrivateScopeIsComparable option).
		[Theory]
		[InlineData(true, true, "Holder field 1", "Holder field 1", "not found", "no access", "Holder field 1", "used")]
		[InlineData(true, false, "Holder field 1", "Holder field 1", "Holder field 1", "used", "Holder field 1", "used")]
		[InlineData(false, true, "Holder method 1", "Holder method 1", "not found", "no access", "Holder method 1", "used")]
		[InlineData(false, false, "Holder method 1", "Holder method 1", "Holder method 1", "used", "Holder method 1", "used")]
		public void PrivateScopeMemberAndAReferenceInAnotherAssembly(bool isField, bool privateScope, string expectedDnlib, string expectedRuntime,
				string expectedDnlibFind, string expectedRuntimeUse, string expectedDnlibFindFromOwnModule, string expectedRuntimeUseFromOwnModule) {
			// Every case has its own assembly names: the runtime finds the first assembly by its name
			string targetName = "PrivateScopeTarget" + (isField ? "F" : "M") + (privateScope ? "1" : "2");
			var target = CreateModule(targetName);
			var holder = new TypeDefUser("", "Holder", target.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public };
			target.Types.Add(holder);
			var other = CreateModule(targetName + "User");
			var holderRef = new TypeRefUser(other, "", "Holder", new AssemblyRefUser(target.Assembly!));
			var int32 = target.CorLibTypes.Int32;
			CallingConventionSig signature;
			if (isField) {
				AddField(holder, "Member", int32, FieldAttributes.Static | (privateScope ? FieldAttributes.PrivateScope : FieldAttributes.Public));
				signature = new FieldSig(int32);
			}
			else {
				AddMethod(holder, "Member", MethodSig.CreateStatic(int32), MethodAttributes.Static | (privateScope ? MethodAttributes.PrivateScope : MethodAttributes.Public));
				signature = MethodSig.CreateStatic(int32);
			}
			// 'static int32 Get()' returns the field or calls the method
			void AddReferencesAndGet(ModuleDef moduleOfReference, MemberRef reference) {
				var type = AddReferences(moduleOfReference, reference);
				var get = new MethodDefUser("Get", MethodSig.CreateStatic(moduleOfReference.CorLibTypes.Int32), MethodImplAttributes.IL, MethodAttributes.Public | MethodAttributes.Static) { Body = new CilBody() };
				get.Body.Instructions.Add((isField ? OpCodes.Ldsfld : OpCodes.Call).ToInstruction(reference));
				get.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
				type.Methods.Add(get);
			}
			MemberRefUser CreateReference(ModuleDef moduleOfReference, ITypeDefOrRef type) =>
				isField ? new MemberRefUser(moduleOfReference, "Member", (FieldSig)signature, type) : new MemberRefUser(moduleOfReference, "Member", (MethodSig)signature, type);
			AddReferencesAndGet(target, CreateReference(target, holder));
			AddReferencesAndGet(other, CreateReference(other, holderRef));
			var targetImage = Write(target);
			var otherImage = Write(other);

			using (var writtenTarget = ModuleDefMD.Load(targetImage))
			using (var writtenOther = ModuleDefMD.Load(otherImage)) {
				var writtenHolder = writtenTarget.Find("Holder", isReflectionName: true)!;
				var writtenOwnReference = GetReference(writtenTarget);
				var writtenOtherReference = GetReference(writtenOther);
				Assert.Same(writtenOther, writtenOtherReference.Module);
				string Find(ModuleDef sourceModule) => Describe(writtenTarget, isField ?
					writtenHolder.FindField("Member", (FieldSig)writtenOtherReference.Signature!, 0, sourceModule) :
					writtenHolder.FindMethod("Member", (MethodSig)writtenOtherReference.Signature!, 0, sourceModule));
				string dnlib = Describe(writtenTarget, writtenHolder.Resolve(writtenOtherReference) as IMemberDef);
				Assert.Equal(dnlib, Describe(writtenTarget, writtenHolder.Resolve(writtenOwnReference) as IMemberDef));

				// The assemblies stay loaded: an assembly that can be unloaded can only be used by one that can be unloaded too
				LoadedAssembly? loadedTarget = null, loadedOther = null;
				ResolveEventHandler resolve = (sender, e) => new System.Reflection.AssemblyName(e.Name).Name == targetName ? loadedTarget?.Assembly : null;
				void Load() {
					loadedTarget ??= new LoadedAssembly(targetImage, canBeUnloaded: false);
					loadedOther ??= new LoadedAssembly(otherImage, canBeUnloaded: false);
				}
				string Use(bool fromOwnModule) {
					Load();
					try {
						Call((fromOwnModule ? loadedTarget : loadedOther)!.Assembly, "References", "Get");
						return "used";
					}
					catch (MemberAccessException) {
						return "no access";
					}
				}
				string Resolve() {
					Load();
					return ResolveWithTheRuntime(writtenTarget, loadedTarget!.Assembly.ManifestModule, loadedOther!.Assembly.ManifestModule, writtenOtherReference);
				}
				AppDomain.CurrentDomain.AssemblyResolve += resolve;
				try {
					ClrReaderComparison.AssertRead(expectedDnlib, dnlib, expectedRuntime, Resolve);
					ClrReaderComparison.AssertRead(expectedDnlibFind, Find(writtenOther), expectedRuntimeUse, () => Use(fromOwnModule: false));
					ClrReaderComparison.AssertRead(expectedDnlibFindFromOwnModule, Find(writtenTarget), expectedRuntimeUseFromOwnModule, () => Use(fromOwnModule: true));
				}
				finally {
					AppDomain.CurrentDomain.AssemblyResolve -= resolve;
				}
			}
		}

		// The constructor that the runtime uses

		// The last of several class constructors or default constructors is the one that the runtime runs, and
		// the one that dnlib's FindStaticConstructor and FindDefaultConstructor return. A method named Method
		// isn't a constructor. Every method stores its number in the field Ran.
		[Theory]
		[InlineData(".cctor", ".cctor", "Holder method 2", "Holder method 2")]
		[InlineData(".ctor", ".ctor", "Holder method 2", "Holder method 2")]
		[InlineData(".ctor", "Method", "Holder method 1", "Holder method 1")]
		public void LastConstructorIsTheOneThatRuns(string firstName, string lastName, string expectedDnlib, string expectedRuntime) {
			var type = AddClass("Holder");
			var ran = AddField(type, "Ran", CorLib.Int32, FieldAttributes.Public | FieldAttributes.Static);
			bool isStatic = firstName == ".cctor";
			foreach (var name in new[] { firstName, lastName }) {
				var signature = isStatic ? MethodSig.CreateStatic(CorLib.Void) : MethodSig.CreateInstance(CorLib.Void);
				var method = AddMethod(type, name, signature, name == "Method" ? NonVirtual : isStatic ? ClassConstructor : Constructor);
				var instructions = method.Body!.Instructions;
				instructions.Clear();
				if (name == ".ctor") {
					instructions.Add(OpCodes.Ldarg_0.ToInstruction());
					instructions.Add(OpCodes.Call.ToInstruction(MethodRef(CorLib.Object.TypeDefOrRef, ".ctor", MethodSig.CreateInstance(CorLib.Void))));
				}
				instructions.Add(Instruction.CreateLdcI4(type.Methods.Count));
				instructions.Add(OpCodes.Stsfld.ToInstruction(ran));
				instructions.Add(OpCodes.Ret.ToInstruction());
			}
			var image = Write(module);

			using (var written = ModuleDefMD.Load(image)) {
				var writtenType = written.Find("Holder", isReflectionName: true)!;
				string dnlib = Describe(written, isStatic ? writtenType.FindStaticConstructor() : writtenType.FindDefaultConstructor());
				Func<string> askRuntime = () => {
					using (var loaded = new LoadedAssembly(image)) {
						var runtimeType = loaded.Assembly.GetType("Holder", throwOnError: true)!;
						if (!isStatic)
							Activator.CreateInstance(runtimeType);
						// Reading the field runs the class constructor
						int number = (int)runtimeType.GetField("Ran")!.GetValue(null)!;
						return "Holder method " + number.ToString(CultureInfo.InvariantCulture);
					}
				};
				ClrReaderComparison.AssertRead(expectedDnlib, dnlib, expectedRuntime, askRuntime);
			}
		}
	}
}
