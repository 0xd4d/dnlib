// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Importing {
	/// <summary>
	/// The CLR shows some types and methods of a Windows Runtime metadata file (.winmd) as .NET types and methods, see
	/// <see cref="WinMDHelpers"/>. It doesn't find them with their original names, so a reference in a normal module must
	/// use the .NET names, like the compilers do.
	/// </summary>
	public class WinMDImportTests {
		readonly ModuleDefUser winmd, target;
		readonly TypeDefUser client;

		public WinMDImportTests() {
			winmd = CreateWinMD("Windows");
			client = new TypeDefUser("Windows.Web.Http", "HttpClient", winmd.CorLibTypes.Object.TypeDefOrRef) { Attributes = TypeAttributes.Public | TypeAttributes.WindowsRuntime };
			winmd.Types.Add(client);
			target = new ModuleDefUser("Target.dll");
			new AssemblyDefUser("Target").Modules.Add(target);
		}

		static ModuleDefUser CreateWinMD(string name) {
			var module = new ModuleDefUser(name + ".winmd") { RuntimeVersion = "WindowsRuntime 1.4" };
			new AssemblyDefUser(name, new Version(255, 255, 255, 255)) { ContentType = AssemblyAttributes.ContentType_WindowsRuntime }.Modules.Add(module);
			Assert.True(module.IsWinMD);
			return module;
		}

		TypeRefUser Foundation(string name, string @namespace = "Windows.Foundation") =>
			new(winmd, @namespace, name, new AssemblyRefUser("Windows.Foundation", new Version(255, 255, 255, 255)) { ContentType = AssemblyAttributes.ContentType_WindowsRuntime });

		[Fact]
		public void ProjectedTypesAreImportedAsTheirNetTypes() {
			var importer = new Importer(target);

			var uri = Assert.IsType<TypeRef>(importer.Import(Foundation("Uri")), exactMatch: false);
			Assert.Equal("System.Uri", uri.FullName);
			Assert.Equal("System.Runtime", uri.DefinitionAssembly!.Name);
			Assert.False(uri.DefinitionAssembly.IsContentTypeWindowsRuntime);
			var uriDef = new TypeDefUser("Windows.Foundation", "Uri") { Attributes = TypeAttributes.Public | TypeAttributes.WindowsRuntime };
			winmd.Types.Add(uriDef);
			Assert.Equal("System.Uri", importer.Import(uriDef).FullName);
			// A type that isn't projected is still a Windows Runtime type
			var imported = importer.Import(client);
			Assert.Equal("Windows.Web.Http.HttpClient", imported.FullName);
			Assert.True(imported.DefinitionAssembly!.IsContentTypeWindowsRuntime);
		}

		[Fact]
		public void MethodHasTheNetTypesInItsSignature() {
			var reference = new GenericInstSig(new ClassSig(Foundation("IReference`1")), new ValueTypeSig(Foundation("EventRegistrationToken")));
			var vector = new GenericInstSig(new ClassSig(Foundation("IVector`1", "Windows.Foundation.Collections")), new ClassSig(Foundation("Uri")));
			var method = new MethodDefUser("Send", MethodSig.CreateInstance(reference, vector, new ValueTypeSig(Foundation("HResult")), new ClassSig(client)));
			client.Methods.Add(method);

			var signature = new Importer(target).Import((IMethod)method)!.MethodSig!;

			Assert.Equal("System.Nullable`1<System.Runtime.InteropServices.WindowsRuntime.EventRegistrationToken>", signature.RetType.FullName);
			Assert.IsType<ValueTypeSig>(((GenericInstSig)signature.RetType).GenericType);
			Assert.Equal("System.Collections.Generic.IList`1<System.Uri>", signature.Params[0].FullName);
			Assert.Equal("System.Exception", Assert.IsType<ClassSig>(signature.Params[1]).FullName);
			Assert.Equal("Windows.Web.Http.HttpClient", signature.Params[2].FullName);
		}

		[Fact]
		public void CloseIsImportedAsDispose() {
			var signature = MethodSig.CreateInstance(winmd.CorLibTypes.Void);
			var interfaceClose = new MemberRefUser(winmd, "Close", signature, Foundation("IClosable"));
			var close = new MethodDefUser("Close", signature, MethodAttributes.Public | MethodAttributes.Virtual);
			client.Methods.Add(close);
			close.Overrides.Add(new MethodOverride(close, interfaceClose));
			var importer = new Importer(target);

			Assert.Equal("System.Void Windows.Web.Http.HttpClient::Dispose()", importer.Import((IMethod)close).FullName);
			Assert.Equal("System.Void System.IDisposable::Dispose()", importer.Import((IMethod)interfaceClose).FullName);
		}

		// A WinMD file has the original names
		[Fact]
		public void NamesAreNotChangedInAnotherWinMDFile() {
			var importer = new Importer(CreateWinMD("Other"));

			Assert.Equal("Windows.Foundation.Uri", importer.Import(Foundation("Uri")).FullName);
			Assert.Equal("Windows.Foundation.IClosable", importer.Import(new ClassSig(Foundation("IClosable"))).FullName);
			var close = new MemberRefUser(winmd, "Close", MethodSig.CreateInstance(winmd.CorLibTypes.Void), Foundation("IClosable"));
			Assert.Equal("System.Void Windows.Foundation.IClosable::Close()", importer.Import((IMethod)close).FullName);
		}
	}
}
