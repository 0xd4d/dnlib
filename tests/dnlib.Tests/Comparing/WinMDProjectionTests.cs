// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Comparing {
	/// <summary>
	/// The CLR shows some types of Windows Runtime metadata (.winmd files) as .NET types: a reference to
	/// <c>Windows.Foundation.Uri</c> in a Windows Runtime assembly is <c>System.Uri</c>, and the <c>Close</c>
	/// method of <c>Windows.Foundation.IClosable</c> is <c>IDisposable.Dispose</c> ("projection").
	/// <see cref="WinMDHelpers"/> converts a type or method to what the CLR shows, and
	/// <see cref="SigComparer"/> compares the converted types unless
	/// <see cref="SigComparerOptions.DontProjectWinMDRefs"/> is set.
	/// </summary>
	public class WinMDProjectionTests {
		readonly ModuleDefUser module = new("Test.dll");

		public WinMDProjectionTests() => new AssemblyDefUser("Test", new Version(1, 0, 0, 0)).Modules.Add(module);

		// A reference to an assembly that is Windows Runtime metadata
		static AssemblyRefUser WindowsRuntimeAssembly() =>
			new("Windows", new Version(255, 255, 255, 255)) { ContentType = AssemblyAttributes.ContentType_WindowsRuntime };

		TypeRefUser WindowsRuntimeType(string @namespace, string name) => new(module, @namespace, name, WindowsRuntimeAssembly());

		[Theory]
		[InlineData("Windows.Foundation", "Uri", "System.Uri", "System.Runtime", false)]
		[InlineData("Windows.Foundation", "IClosable", "System.IDisposable", "System.Runtime", false)]
		[InlineData("Windows.Foundation", "DateTime", "System.DateTimeOffset", "System.Runtime", true)]
		[InlineData("Windows.Foundation", "Point", "Windows.Foundation.Point", "System.Runtime.WindowsRuntime", true)]
		[InlineData("Windows.Foundation.Collections", "IVector`1", "System.Collections.Generic.IList`1", "System.Runtime", false)]
		// The other assemblies of projected types
		[InlineData("Windows.Foundation.Numerics", "Vector2", "System.Numerics.Vector2", "System.Numerics.Vectors", true)]
		[InlineData("Windows.UI.Xaml.Input", "ICommand", "System.Windows.Input.ICommand", "System.ObjectModel", false)]
		[InlineData("Windows.Foundation", "EventRegistrationToken", "System.Runtime.InteropServices.WindowsRuntime.EventRegistrationToken", "System.Runtime.InteropServices.WindowsRuntime", true)]
		[InlineData("Windows.UI.Xaml", "CornerRadius", "Windows.UI.Xaml.CornerRadius", "System.Runtime.WindowsRuntime.UI.Xaml", true)]
		public void TypeRefIsProjected(string @namespace, string name, string expectedFullName, string expectedAssembly, bool expectedIsValueType) {
			var projected = WinMDHelpers.ToCLR(module, WindowsRuntimeType(@namespace, name), out bool isValueType);

			Assert.NotNull(projected);
			Assert.Equal(expectedFullName, projected.FullName);
			Assert.Equal(expectedAssembly, projected.DefinitionAssembly!.Name);
			Assert.False(projected.DefinitionAssembly.IsContentTypeWindowsRuntime);
			Assert.Equal(expectedIsValueType, isValueType);
			Assert.Same(module, projected.Module);
		}

		[Fact]
		public void OtherTypeRefsAreNotProjected() {
			var notWindowsRuntime = new TypeRefUser(module, "Windows.Foundation", "Uri", new AssemblyRefUser("Windows", new Version(1, 0, 0, 0)));
			var nested = new TypeRefUser(module, "Windows.Foundation", "Uri", WindowsRuntimeType("Windows.Foundation", "Outer"));

			Assert.Null(WinMDHelpers.ToCLR(module, notWindowsRuntime));
			Assert.Null(WinMDHelpers.ToCLR(module, WindowsRuntimeType("Windows.Foundation", "NotAProjectedType")));
			Assert.Null(WinMDHelpers.ToCLR(module, nested));
			Assert.Null(WinMDHelpers.ToCLR(module, (TypeRef?)null));
		}

		// A module of a Windows Runtime assembly with the type Windows.Foundation.IClosable and its method Close
		static ModuleDefUser CreateWindowsRuntimeModule(out TypeDefUser closable, out MethodDefUser close) {
			var winmd = new ModuleDefUser("Windows.winmd");
			var assembly = new AssemblyDefUser("Windows", new Version(255, 255, 255, 255)) { ContentType = AssemblyAttributes.ContentType_WindowsRuntime };
			assembly.Modules.Add(winmd);
			closable = new TypeDefUser("Windows.Foundation", "IClosable") {
				Attributes = TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract | TypeAttributes.WindowsRuntime,
			};
			winmd.Types.Add(closable);
			close = new MethodDefUser("Close", MethodSig.CreateInstance(winmd.CorLibTypes.Void), MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual);
			closable.Methods.Add(close);
			return winmd;
		}

		[Fact]
		public void TypeDefOfAWindowsRuntimeAssemblyIsProjected() {
			var winmd = CreateWindowsRuntimeModule(out var closable, out _);

			var projected = WinMDHelpers.ToCLR(winmd, closable, out bool isValueType);

			Assert.Equal("System.IDisposable", projected!.FullName);
			Assert.False(isValueType);

			// Not without the WindowsRuntime flag of the type, and not in a normal assembly
			closable.Attributes &= ~TypeAttributes.WindowsRuntime;
			Assert.Null(WinMDHelpers.ToCLR(winmd, closable));
			closable.Attributes |= TypeAttributes.WindowsRuntime;
			winmd.Assembly!.ContentType = AssemblyAttributes.ContentType_Default;
			Assert.Null(WinMDHelpers.ToCLR(winmd, closable));
			Assert.Null(WinMDHelpers.ToCLR(winmd, (TypeDef?)null));
		}

		[Fact]
		public void ExportedTypeIsProjected() {
			var exported = new ExportedTypeUser(module, 0, "Windows.Foundation", "Uri", TypeAttributes.Public, WindowsRuntimeAssembly());
			var notProjected = new ExportedTypeUser(module, 0, "Windows.Foundation", "Other", TypeAttributes.Public, WindowsRuntimeAssembly());

			var projected = WinMDHelpers.ToCLR(module, exported);

			Assert.Equal("System.Uri", projected!.FullName);
			Assert.Equal("System.Runtime", Assert.IsType<AssemblyRef>(projected.Implementation, exactMatch: false).Name);
			Assert.Null(WinMDHelpers.ToCLR(module, notProjected));
			Assert.Null(WinMDHelpers.ToCLR(module, (ExportedType?)null));
		}

		// A signature becomes a class or a value type signature, whatever the .NET type is
		[Fact]
		public void TypeSigIsProjected() {
			var uri = WinMDHelpers.ToCLR(module, new ClassSig(WindowsRuntimeType("Windows.Foundation", "Uri")));
			var dateTime = WinMDHelpers.ToCLR(module, new ClassSig(WindowsRuntimeType("Windows.Foundation", "DateTime")));

			Assert.Equal("System.Uri", Assert.IsType<ClassSig>(uri).FullName);
			Assert.Equal("System.DateTimeOffset", Assert.IsType<ValueTypeSig>(dateTime).FullName);
			Assert.Null(WinMDHelpers.ToCLR(module, module.CorLibTypes.Int32));
			Assert.Null(WinMDHelpers.ToCLR(module, new SZArraySig(new ClassSig(WindowsRuntimeType("Windows.Foundation", "Uri")))));
			Assert.Null(WinMDHelpers.ToCLR(module, new ClassSig(WindowsRuntimeType("Windows.Foundation", "Other"))));
			Assert.Null(WinMDHelpers.ToCLR(module, (TypeSig?)null));
		}

		[Fact]
		public void CloseMethodOfIClosableIsDispose() {
			var signature = MethodSig.CreateInstance(module.CorLibTypes.Void);
			var closeRef = new MemberRefUser(module, "Close", signature, WindowsRuntimeType("Windows.Foundation", "IClosable"));
			var otherMethod = new MemberRefUser(module, "Open", signature, WindowsRuntimeType("Windows.Foundation", "IClosable"));
			var closeOfAnotherType = new MemberRefUser(module, "Close", signature, WindowsRuntimeType("Windows.Foundation", "Uri"));

			var projected = WinMDHelpers.ToCLR(module, closeRef);

			Assert.Equal("System.Void System.IDisposable::Dispose()", projected!.FullName);
			Assert.Null(WinMDHelpers.ToCLR(module, otherMethod));
			Assert.Null(WinMDHelpers.ToCLR(module, closeOfAnotherType));
			Assert.Null(WinMDHelpers.ToCLR(module, (MemberRef?)null));

			var winmd = CreateWindowsRuntimeModule(out _, out var close);
			Assert.Equal("System.Void System.IDisposable::Dispose()", WinMDHelpers.ToCLR(winmd, close)!.FullName);
			close.Name = "Open";
			Assert.Null(WinMDHelpers.ToCLR(winmd, close));
		}

		// A generic instance of IClosable (invalid metadata: it isn't generic) is projected too: Close is Dispose
		// of the same generic instance of IDisposable
		[Fact]
		public void CloseMethodOfAGenericInstanceOfIClosableIsDispose() {
			var signature = MethodSig.CreateInstance(module.CorLibTypes.Void);
			var instance = new TypeSpecUser(new GenericInstSig(new ClassSig(WindowsRuntimeType("Windows.Foundation", "IClosable")), module.CorLibTypes.Int32));

			var projected = WinMDHelpers.ToCLR(module, new MemberRefUser(module, "Close", signature, instance));

			Assert.Equal("System.Void System.IDisposable<System.Int32>::Dispose()", projected!.FullName);
			Assert.IsType<ClassSig>(((GenericInstSig)((TypeSpec)projected.Class).TypeSig).GenericType);
		}

		// The comparer sees the projected type: Windows.Foundation.Uri is System.Uri of System.Runtime
		[Fact]
		public void SigComparerComparesTheProjectedTypes() {
			var windowsUri = WindowsRuntimeType("Windows.Foundation", "Uri");
			var projected = WinMDHelpers.ToCLR(module, windowsUri)!;
			var systemUri = new TypeRefUser(module, "System", "Uri", (AssemblyRef)projected.ResolutionScope!);

			Assert.True(new SigComparer().Equals(windowsUri, systemUri));
			Assert.Equal(new SigComparer().GetHashCode(windowsUri), new SigComparer().GetHashCode(systemUri));
			Assert.True(new SigComparer().Equals(new ClassSig(windowsUri), new ClassSig(systemUri)));

			Assert.False(new SigComparer(SigComparerOptions.DontProjectWinMDRefs).Equals(windowsUri, systemUri));
			Assert.True(new SigComparer(SigComparerOptions.DontProjectWinMDRefs).Equals(windowsUri, WindowsRuntimeType("Windows.Foundation", "Uri")));
		}

		[Fact]
		public void SigComparerComparesCloseWithDispose() {
			var signature = MethodSig.CreateInstance(module.CorLibTypes.Void);
			var closeRef = new MemberRefUser(module, "Close", signature, WindowsRuntimeType("Windows.Foundation", "IClosable"));
			var disposable = WinMDHelpers.ToCLR(module, WindowsRuntimeType("Windows.Foundation", "IClosable"));
			var disposeRef = new MemberRefUser(module, "Dispose", signature, disposable);
			const SigComparerOptions options = SigComparerOptions.CompareMethodFieldDeclaringType;

			Assert.True(new SigComparer(options).Equals(closeRef, disposeRef));
			Assert.Equal(new SigComparer(options).GetHashCode(closeRef), new SigComparer(options).GetHashCode(disposeRef));
			Assert.False(new SigComparer(options | SigComparerOptions.DontProjectWinMDRefs).Equals(closeRef, disposeRef));
		}

		// The CLR also gives the method of a Windows Runtime class that implements IClosable.Close() the name Dispose. The C#
		// compiler references it as HttpClient::Dispose().
		[Fact]
		public void CloseMethodOfAClassThatImplementsIClosableIsDispose() {
			var winmd = CreateWindowsRuntimeModule(out var closable, out var close);
			var signature = MethodSig.CreateInstance(winmd.CorLibTypes.Void);
			MethodDefUser AddClass(string name, out TypeDefUser type) {
				type = new TypeDefUser("Windows.Web.Http", name, winmd.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public | TypeAttributes.WindowsRuntime };
				winmd.Types.Add(type);
				var method = new MethodDefUser("Close", signature, MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot);
				type.Methods.Add(method);
				return method;
			}
			// Real files use references to the interface, also if it's in the same file
			var closableRef = new TypeRefUser(winmd, "Windows.Foundation", "IClosable", WindowsRuntimeAssembly());
			var httpClose = AddClass("HttpClient", out var httpClient);
			httpClose.Overrides.Add(new MethodOverride(httpClose, new MemberRefUser(winmd, "Close", signature, closableRef)));
			var otherClose = AddClass("WithDefinition", out var withDefinition);
			otherClose.Overrides.Add(new MethodOverride(otherClose, close));
			// Not IClosable
			var ownClose = AddClass("OtherClass", out var otherClass);
			ownClose.Overrides.Add(new MethodOverride(ownClose, new MemberRefUser(winmd, "Close", signature, WindowsRuntimeType("Windows.Web.Http", "IOther"))));

			const SigComparerOptions options = SigComparerOptions.CompareMethodFieldDeclaringType;
			MemberRefUser Reference(string method, string type) => new(module, method, MethodSig.CreateInstance(module.CorLibTypes.Void), WindowsRuntimeType("Windows.Web.Http", type));
			foreach (var (method, type) in new[] { (httpClose, httpClient), (otherClose, withDefinition) }) {
				var dispose = Reference("Dispose", type.Name);
				Assert.Equal("Dispose", WinMDHelpers.ToCLR(winmd, method)!.Name);
				Assert.Same(method, type.Resolve(dispose));
				Assert.Null(type.Resolve(dispose, SigComparerOptions.DontProjectWinMDRefs));
				Assert.True(new SigComparer(options).Equals(method, dispose));
				Assert.True(new SigComparer(options).Equals(dispose, method));
				Assert.True(new SigComparer(options).Equals(method, method));
				Assert.Equal(new SigComparer(options).GetHashCode(method), new SigComparer(options).GetHashCode(dispose));
				Assert.False(new SigComparer(options).Equals(method, Reference("Close", type.Name)));
				Assert.True(new SigComparer(options | SigComparerOptions.DontProjectWinMDRefs).Equals(method, Reference("Close", type.Name)));
			}
			Assert.Null(WinMDHelpers.ToCLR(winmd, ownClose));
			Assert.Null(otherClass.Resolve(Reference("Dispose", "OtherClass")));
			Assert.Same(ownClose, otherClass.Resolve(Reference("Close", "OtherClass")));
			Assert.Equal("System.IDisposable", WinMDHelpers.ToCLR(winmd, closable)!.FullName);
		}

		sealed class SingleAssemblyResolver(AssemblyDef assembly) : IAssemblyResolver {
			public AssemblyDef? Resolve(IAssembly? asmRef, ModuleDef? sourceModule) => asmRef?.Name == assembly.Name ? assembly : null;
		}

		// WinMDExp writes two versions of the classes of a Windows Runtime component that is written in C#: Class1, whose methods
		// have no code, and the internal <CLR>Class1 with the code. The CLR swaps their names, so a reference to Class1 is the
		// class with the code.
		[Theory, InlineData(false), InlineData(true)]
		public void ReferenceToAClassOfAManagedWinMDFileIsItsImplementation(bool typeCache) {
			var component = new ModuleDefUser("Component.winmd") { RuntimeVersion = "WindowsRuntime 1.4;CLR v4.0.30319" };
			var assembly = new AssemblyDefUser("Component", new Version(255, 255, 255, 255)) { ContentType = AssemblyAttributes.ContentType_WindowsRuntime };
			assembly.Modules.Add(component);
			TypeDefUser AddType(string name, TypeAttributes attributes) {
				var type = new TypeDefUser("Ns", name, component.CorLibTypes.Object.TypeDefOrRef) { Attributes = attributes };
				component.Types.Add(type);
				return type;
			}
			const TypeAttributes implementationAttributes = TypeAttributes.NotPublic | TypeAttributes.SpecialName;
			var implementation = AddType("<CLR>Class1", implementationAttributes);
			var description = AddType("Class1", TypeAttributes.Public | TypeAttributes.WindowsRuntime);
			// The order of the rows doesn't matter
			var description2 = AddType("Class2", TypeAttributes.Public | TypeAttributes.WindowsRuntime);
			var implementation2 = AddType("<CLR>Class2", implementationAttributes);
			var single = AddType("Single", TypeAttributes.Public | TypeAttributes.WindowsRuntime);
			var method = new MethodDefUser("M", MethodSig.CreateInstance(new ClassSig(implementation2)));
			implementation.Methods.Add(method);
			component.EnableTypeDefFindCache = typeCache;
			module.Context = new ModuleContext(new SingleAssemblyResolver(assembly));

			TypeRefUser Reference(string name) => new(module, "Ns", name, new AssemblyRefUser(assembly));
			Assert.Same(implementation, Reference("Class1").Resolve());
			Assert.Same(implementation2, Reference("Class2").Resolve());
			Assert.Same(single, Reference("Single").Resolve());
			// A type forwarder is resolved like a reference
			ExportedTypeUser Forwarder(string name) => new(module, 0, "Ns", name, TypeAttributes.Forwarder, new AssemblyRefUser(assembly));
			Assert.Same(implementation, Forwarder("Class1").Resolve());
			Assert.Same(single, Forwarder("Single").Resolve());
			Assert.Same(method, new MemberRefUser(module, "M", MethodSig.CreateInstance(new ClassSig(Reference("Class2"))), Reference("Class1")).ResolveMethod());
			// Without the projection, it's the type with the name
			var resolver = new Resolver(module.Context.AssemblyResolver) { ProjectWinMDRefs = false };
			foreach (var type in component.Types) {
				if (type.IsGlobalModuleType)
					continue;
				Assert.Same(type, component.Find(Reference(type.Name)));
				Assert.Same(type, resolver.Resolve(Reference(type.Name), module));
			}
			module.Context.Resolver = resolver;
			Assert.Same(description, Forwarder("Class1").Resolve());
			module.Context.Resolver = new Resolver(module.Context.AssemblyResolver);
			Assert.Same(implementation, Reference("<CLR>Class1").Resolve());
			// The imported references are the implementation too
			foreach (var type in new[] { implementation2, description2 })
				Assert.Same(implementation2, new Importer(module).Import(type).ResolveTypeDef());

			Assert.Equal("Ns.Class1", WinMDHelpers.ToCLR(module, implementation)!.FullName);
			Assert.Equal("Ns.<WinRT>Class1", WinMDHelpers.ToCLR(module, description)!.FullName);
			Assert.Null(WinMDHelpers.ToCLR(module, single));
			Assert.True(new SigComparer().Equals(implementation, Reference("Class1")));
			Assert.Equal(new SigComparer().GetHashCode(implementation), new SigComparer().GetHashCode(Reference("Class1")));
			// They're different types, eg. in a dictionary
			Assert.False(new SigComparer().Equals(description, Reference("Class1")));
			Assert.False(new SigComparer().Equals(implementation, description));
			Assert.False(new SigComparer(SigComparerOptions.DontProjectWinMDRefs).Equals(implementation, description));
			Assert.Equal(component.Types.Count, new HashSet<TypeDef>(component.Types, TypeEqualityComparer.Instance).Count);
		}

		// A module that references System.Runtime 4.0.10.0 and 4.0.20.0, a Windows Runtime assembly that's also
		// called System.Runtime, and System.Runtime with another public key
		static byte[] CreateImageWithReferencesToTheContractAssembly() {
			var created = new ModuleDefUser("Test.dll");
			new AssemblyDefUser("Test", new Version(1, 0, 0, 0)).Modules.Add(created);
			var contractKey = new PublicKeyToken("b03f5f7f11d50a3a");
			var references = new[] {
				new AssemblyRefUser("System.Runtime", new Version(4, 0, 10, 0), contractKey),
				new AssemblyRefUser("System.Runtime", new Version(4, 0, 20, 0), contractKey),
				new AssemblyRefUser("System.Runtime", new Version(4, 9, 0, 0), contractKey) { ContentType = AssemblyAttributes.ContentType_WindowsRuntime },
				new AssemblyRefUser("System.Runtime", new Version(4, 8, 0, 0), new PublicKeyToken("0123456789abcdef")),
				new AssemblyRefUser("System.Runtime", new Version(6, 0, 0, 0), contractKey),
			};
			var type = new TypeDefUser("Ns", "Type", created.CorLibTypes.Object.TypeDefOrRef);
			created.Types.Add(type);
			for (int i = 0; i < references.Length; i++)
				type.Fields.Add(new FieldDefUser("field" + i, new FieldSig(new ClassSig(new TypeRefUser(created, "Ns", "Type" + i, references[i])))));
			var stream = new System.IO.MemoryStream();
			created.Write(stream);
			return stream.ToArray();
		}

		// The reference to the .NET assembly of a projected type gets the version that the module already uses
		// for that assembly: the highest one, but not a version above 5 (that's not a version of the contract
		// assemblies), a Windows Runtime assembly or an assembly with another public key
		[Fact]
		public void ProjectedAssemblyHasTheVersionOfTheModulesReferenceToIt() {
			using var read = ModuleDefMD.Load(CreateImageWithReferencesToTheContractAssembly());
			var uri = new TypeRefUser(read, "Windows.Foundation", "Uri", WindowsRuntimeAssembly());

			var projected = WinMDHelpers.ToCLR(read, uri)!;

			Assert.Equal("System.Runtime", projected.DefinitionAssembly!.Name);
			Assert.Equal(new Version(4, 0, 20, 0), projected.DefinitionAssembly.Version);
		}

		// If the module's core library is mscorlib, its version is used (.NET Framework 2.0 - 4.x)
		[Fact]
		public void ProjectedAssemblyHasTheVersionOfMscorlib() {
			var oldModule = new ModuleDefUser("Old.dll", null, new AssemblyRefUser("mscorlib", new Version(2, 0, 0, 0), new PublicKeyToken("b77a5c561934e089")));
			var uri = new TypeRefUser(oldModule, "Windows.Foundation", "Uri", WindowsRuntimeAssembly());

			Assert.Equal(new Version(2, 0, 0, 0), WinMDHelpers.ToCLR(oldModule, uri)!.DefinitionAssembly!.Version);
			// No module: the default version
			Assert.Equal(new Version(4, 0, 0, 0), WinMDHelpers.ToCLR(null, uri)!.DefinitionAssembly!.Version);
		}

		// The definition of a projected type in a Windows Runtime module is compared as the projected type: with a
		// reference, an exported type, a definition and a System.Type
		[Fact]
		public void SigComparerComparesTheProjectedDefinitions() {
			var winmd = CreateWindowsRuntimeModule(out var closable, out var close);
			var uri = new TypeDefUser("Windows.Foundation", "Uri") { Attributes = TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.WindowsRuntime };
			winmd.Types.Add(uri);
			var projectedUri = WinMDHelpers.ToCLR(module, WindowsRuntimeType("Windows.Foundation", "Uri"))!;
			var systemUri = new TypeRefUser(module, "System", "Uri", (AssemblyRef)projectedUri.ResolutionScope!);
			var exportedUri = new ExportedTypeUser(module, 0, "System", "Uri", TypeAttributes.Public, (AssemblyRef)projectedUri.ResolutionScope!);
			var comparer = new SigComparer();

			Assert.True(comparer.Equals(uri, systemUri));
			Assert.True(comparer.Equals(uri, exportedUri));
			Assert.True(comparer.Equals((IType)uri, systemUri));
			Assert.Equal(comparer.GetHashCode(systemUri), comparer.GetHashCode(uri));
			// Two projected definitions are equal, also if they're different objects
			var otherWinmd = CreateWindowsRuntimeModule(out _, out _);
			var otherUri = new TypeDefUser("Windows.Foundation", "Uri") { Attributes = uri.Attributes };
			otherWinmd.Types.Add(otherUri);
			Assert.True(comparer.Equals(uri, otherUri));
			Assert.False(new SigComparer(SigComparerOptions.DontProjectWinMDRefs).Equals(uri, systemUri));

			// IClosable.Close() is IDisposable.Dispose()
			const SigComparerOptions options = SigComparerOptions.CompareMethodFieldDeclaringType;
			var disposable = WinMDHelpers.ToCLR(module, WindowsRuntimeType("Windows.Foundation", "IClosable"));
			var disposeRef = new MemberRefUser(module, "Dispose", MethodSig.CreateInstance(module.CorLibTypes.Void), disposable);
			Assert.True(new SigComparer(options).Equals(close, disposeRef));
			Assert.True(new SigComparer(options).Equals((IMethod)close, disposeRef));
			Assert.Equal(new SigComparer(options).GetHashCode(disposeRef), new SigComparer(options).GetHashCode(close));
			var otherClose = CreateWindowsRuntimeModule(out _, out var otherCloseMethod);
			Assert.True(new SigComparer(options).Equals(close, otherCloseMethod));
		}

		// The projected definitions are compared with reflection's types and methods too
		[Fact]
		public void SigComparerComparesTheProjectedDefinitionsWithReflection() {
			var winmd = CreateWindowsRuntimeModule(out var closable, out var close);
			var uri = new TypeDefUser("Windows.Foundation", "Uri") { Attributes = TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.WindowsRuntime };
			winmd.Types.Add(uri);
			const SigComparerOptions options = SigComparerOptions.CompareMethodFieldDeclaringType | SigComparerOptions.DontCompareTypeScope;

			Assert.True(new SigComparer(options).Equals(uri, typeof(Uri)));
			Assert.True(new SigComparer(options).Equals(close, typeof(IDisposable).GetMethod(nameof(IDisposable.Dispose))));
		}

		// Only Close of IClosable is projected: a member of a generic instance (its class is a TypeSpec) is projected
		// only if the generic type is projected to IDisposable, which no generic type is
		[Fact]
		public void MembersOfGenericInstancesAreNotProjected() {
			var signature = MethodSig.CreateInstance(module.CorLibTypes.Void);
			var vectorOfInt = new TypeSpecUser(new GenericInstSig(new ClassSig(WindowsRuntimeType("Windows.Foundation.Collections", "IVector`1")), module.CorLibTypes.Int32));
			var notGeneric = new TypeSpecUser(new SZArraySig(module.CorLibTypes.Int32));
			var otherGeneric = new TypeSpecUser(new GenericInstSig(new ClassSig(WindowsRuntimeType("Windows.Foundation", "NotProjected`1")), module.CorLibTypes.Int32));

			Assert.Null(WinMDHelpers.ToCLR(module, new MemberRefUser(module, "Close", signature, vectorOfInt)));
			Assert.Null(WinMDHelpers.ToCLR(module, new MemberRefUser(module, "Close", signature, notGeneric)));
			Assert.Null(WinMDHelpers.ToCLR(module, new MemberRefUser(module, "Close", signature, otherGeneric)));
			Assert.Null(WinMDHelpers.ToCLR(module, (MemberRef?)null));
			Assert.Null(WinMDHelpers.ToCLR(module, (MethodDef?)null));
			Assert.Null(WinMDHelpers.ToCLR(module, (ExportedType?)null));
			Assert.Null(WinMDHelpers.ToCLR(module, (TypeDef?)null));
		}

		// Only the types in the CLR's list are projected, and only a type that isn't nested
		[Fact]
		public void TypesThatAreNotInTheListOrNestedAreNotProjected() {
			var winmd = CreateWindowsRuntimeModule(out var closable, out _);
			var other = new TypeDefUser("Windows.Foundation", "NotProjected") { Attributes = TypeAttributes.Public | TypeAttributes.WindowsRuntime };
			winmd.Types.Add(other);
			var outer = new ExportedTypeUser(module, 0, "Windows.Foundation", "Outer", TypeAttributes.Public, WindowsRuntimeAssembly());
			var nested = new ExportedTypeUser(module, 0, "Windows.Foundation", "Uri", TypeAttributes.NestedPublic, outer);

			Assert.Null(WinMDHelpers.ToCLR(winmd, other));
			Assert.Null(WinMDHelpers.ToCLR(winmd, new ClassSig(other)));
			Assert.Equal("System.IDisposable", WinMDHelpers.ToCLR(winmd, new ClassSig(closable))!.FullName);
			Assert.Null(WinMDHelpers.ToCLR(module, nested));
		}

		// Close is only projected if it's a method of a type: not a field named Close, not a global method
		[Fact]
		public void CloseThatIsNotAMethodOfIClosableIsNotProjected() {
			var signature = MethodSig.CreateInstance(module.CorLibTypes.Void);
			var closeField = new MemberRefUser(module, "Close", new FieldSig(module.CorLibTypes.Int32), WindowsRuntimeType("Windows.Foundation", "IClosable"));
			var globalClose = new MemberRefUser(module, "Close", signature, new ModuleRefUser(module, "Windows.winmd"));
			var closeOfADefinition = new MemberRefUser(module, "Close", signature,
				new TypeSpecUser(new GenericInstSig(new ClassSig(new TypeDefUser("Windows.Foundation", "IClosable`1")), module.CorLibTypes.Int32)));
			var methodWithoutAType = new MethodDefUser("Close", signature);

			Assert.Null(WinMDHelpers.ToCLR(module, closeField));
			Assert.Null(WinMDHelpers.ToCLR(module, globalClose));
			Assert.Null(WinMDHelpers.ToCLR(module, closeOfADefinition));
			Assert.Null(WinMDHelpers.ToCLR(module, methodWithoutAType));
		}
	}
}
