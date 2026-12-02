// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Linq;
using System.Text;
using dnlib.DotNet;
using dnlib.Tests.Reading;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.CustomAttributes {
	/// <summary>
	/// A <see cref="Type"/> argument of a custom attribute is stored as the name of the type, with or without the
	/// name of its assembly. These tests write names with the name of the attribute's own assembly ("Test", version
	/// 1.2.3.4) and other versions and public key tokens of it. dnlib (<see cref="TypeNameParser"/>) must read the
	/// type of the module itself where the runtime finds that type: the CLR doesn't check the version of an assembly
	/// without a strong name. .NET Framework is asked for the same if it runs the tests: it reads the attribute
	/// (reflection) in an AppDomain.
	/// </summary>
	public sealed class ClrAttributeTypeNameAssemblyRuleTests : IDisposable {
		// An instance of Program stores the type of the attribute's argument, or the exception, where the code that
		// created it finds it
		const string Source = @"
using System;
[assembly: System.Reflection.AssemblyVersion(""1.2.3.4"")]
namespace Ns { public class MyType { } }
public class MyAttribute : Attribute {
	public Type Type;
	public MyAttribute(Type type) => Type = type;
}
[My(typeof(Ns.MyType))]
public class Holder { }
public class Program {
	public Program() {
		string result;
		try {
			var type = ((MyAttribute)typeof(Holder).GetCustomAttributes(typeof(MyAttribute), false)[0]).Type;
			result = type == null ? ""null"" : type == typeof(Ns.MyType) ? ""own type"" : type.Assembly == typeof(object).Assembly ? ""type of the corlib"" : ""another type"";
		}
		catch (Exception ex) {
			result = ""throws "" + ex.GetType().Name;
		}
		AppDomain.CurrentDomain.SetData(""result"", result);
	}
}
";
		static readonly byte[] image = CSharpCompiler.Compile(Source, new CSharpCompilerOptions { AssemblyName = "Test" }).Image;
		static readonly StrongNameKey key = CreateKey();
		static readonly string token = new PublicKey(key.PublicKey).Token!.ToString();

		// A new key pair in the format of an .snk file
		static StrongNameKey CreateKey() {
			using (var rsa = new System.Security.Cryptography.RSACryptoServiceProvider(2048)) {
				var blob = rsa.ExportCspBlob(includePrivateParameters: true);
				// The key's algorithm id is at offset 4. .NET exports a "key exchange" key (CALG_RSA_KEYX, 0xA400),
				// strong name keys (sn.exe -k) are signature keys (CALG_RSA_SIGN, 0x2400). The key is the same.
				blob[4] = 0x00;
				blob[5] = 0x24;
				return new StrongNameKey(blob);
			}
		}

		readonly TempDirectory directory = new TempDirectory();

		public void Dispose() => directory.Dispose();

		// Writes the assembly with the type name in the blob of Holder's attribute. {T} is the public key token of
		// the assembly with a strong name.
		string WriteFile(string typeName, bool signed) {
			var name = Encoding.UTF8.GetBytes(typeName.Replace("{T}", token));
			Assert.True(name.Length < 0x80);
			// Prolog, the string (its length and its UTF-8 bytes), no named arguments
			var blob = new byte[] { 1, 0, (byte)name.Length }.Concat(name).Concat(new byte[] { 0, 0 }).ToArray();
			var file = directory.GetPath("Test.dll");
			using (var module = ModuleDefMD.Load(image)) {
				var holder = module.Find("Holder", isReflectionName: true)!;
				var constructor = holder.CustomAttributes[0].Constructor;
				holder.CustomAttributes.Clear();
				holder.CustomAttributes.Add(new CustomAttribute(constructor, blob));
				var options = new dnlib.DotNet.Writer.ModuleWriterOptions(module);
				if (signed)
					options.InitializeStrongNameSigning(module, key);
				module.Write(file, options);
			}
			return file;
		}

		static string ReadWithDnlib(string file) {
			using (var module = ModuleDefMD.Load(file)) {
				var attribute = module.Find("Holder", isReflectionName: true)!.CustomAttributes[0];
				if (attribute.IsRawBlob)
					return "raw blob";
				switch (attribute.ConstructorArguments[0].Value) {
				case null:
					return "null";
				case CorLibTypeSig:
					return "type of the corlib";
				case TypeDefOrRefSig sig when sig.TypeDefOrRef is TypeDef type && type.Module == module:
					return type.FullName == "Ns.MyType" ? "own type" : "another type";
				case TypeDefOrRefSig sig when sig.TypeDefOrRef is TypeRef typeRef:
					return "reference to " + typeRef.DefinitionAssembly?.Name;
				default:
					return "another type";
				}
			}
		}

		// Reads the attribute in an AppDomain whose directory is the directory of the file
		string ReadWithTheRuntime(string file) {
#if NETFRAMEWORK
			var domain = AppDomain.CreateDomain(nameof(ClrAttributeTypeNameAssemblyRuleTests), null, new AppDomainSetup { ApplicationBase = Path.GetDirectoryName(file) });
			try {
				// The object stays in the AppDomain
				domain.CreateInstance("Test", "Program");
				return (string)domain.GetData("result");
			}
			finally {
				AppDomain.Unload(domain);
			}
#else
			throw new NotSupportedException();
#endif
		}

		void Check(bool signed, string typeName, string expectedDnlib, string expectedNetFramework) {
			var file = WriteFile(typeName, signed);

			ClrReaderComparison.AssertReadOnNetFramework(expectedDnlib, ReadWithDnlib(file), expectedNetFramework, () => ReadWithTheRuntime(file));
		}

		// The assembly has no strong name: every version of it is the assembly.
		// Changed in the commit that added these tests: dnlib read a name with another version as a type of another assembly.
		[Theory]
		[InlineData("Ns.MyType", "own type", "own type")]
		[InlineData("Ns.MyType, Test", "own type", "own type")]
		[InlineData("Ns.MyType, test", "own type", "own type")]
		[InlineData("Ns.MyType, Test, Version=1.2.3.4", "own type", "own type")]
		[InlineData("Ns.MyType, Test, Version=1.2.3.5", "own type", "own type")]
		[InlineData("Ns.MyType, Test, Version=1.3", "own type", "own type")]
		[InlineData("Ns.MyType, Test, Version=0.0.0.0", "own type", "own type")]
		[InlineData("Ns.MyType, Test, Version=9.9.9.9, Culture=neutral, PublicKeyToken=null", "own type", "own type")]
		[InlineData("Ns.MyType, Test, Version=9.9.9.9, Culture=neutral", "own type", "own type")]
		[InlineData("Ns.MyType, Test, Version=1.2.3.4, Culture=de", "reference to Test", "throws FileNotFoundException")]
		[InlineData("Ns.MyType, Test, Version=1.2.3.4, PublicKeyToken=0123456789abcdef", "reference to Test", "throws FileLoadException")]
		[InlineData("Ns.MyType, Test, PublicKeyToken=0123456789abcdef", "reference to Test", "throws FileLoadException")]
		[InlineData("Ns.MyType, Other, Version=1.2.3.4", "reference to Other", "throws FileNotFoundException")]
		[InlineData("Ns.Missing, Test, Version=1.2.3.5", "reference to Test", "throws TypeLoadException")]
		[InlineData("System.String, mscorlib, Version=1.0.0.0", "type of the corlib", "type of the corlib")]
		public void AssemblyWithoutAStrongName(string typeName, string expectedDnlib, string expectedNetFramework) =>
			Check(signed: false, typeName, expectedDnlib, expectedNetFramework);

		// The assembly has a strong name: only its version and its public key token are the assembly
		[Theory]
		[InlineData("Ns.MyType", "own type", "own type")]
		[InlineData("Ns.MyType, Test", "own type", "own type")]
		[InlineData("Ns.MyType, Test, Version=1.2.3.4", "own type", "own type")]
		[InlineData("Ns.MyType, Test, Version=1.2.3.5", "reference to Test", "throws FileLoadException")]
		[InlineData("Ns.MyType, Test, Version=1.2.3.4, PublicKeyToken=null", "reference to Test", "throws FileLoadException")]
		[InlineData("Ns.MyType, Test, Version=1.2", "own type", "own type")]
		[InlineData("Ns.MyType, Test, Culture=neutral", "own type", "own type")]
		[InlineData("Ns.MyType, Test, Version=1.2.3.4, Culture=de", "reference to Test", "throws FileNotFoundException")]
		// .NET Framework finds the type although the name says that the assembly has no public key token, but not if
		// the name also has a version or a culture
		[InlineData("Ns.MyType, Test, PublicKeyToken=null", "own type", "own type")]
		[InlineData("Ns.MyType, Test, PublicKeyToken={T}", "own type", "own type")]
		[InlineData("Ns.MyType, Test, Version=1.2.3.4, PublicKeyToken={T}", "own type", "own type")]
		[InlineData("Ns.MyType, Test, Version=1.2.3.4, Culture=neutral, PublicKeyToken={T}", "own type", "own type")]
		[InlineData("Ns.MyType, Test, Version=1.2, PublicKeyToken={T}", "own type", "own type")]
		[InlineData("Ns.MyType, Test, Version=1.2.3.5, PublicKeyToken={T}", "reference to Test", "throws FileLoadException")]
		[InlineData("Ns.MyType, Test, Version=1.3, PublicKeyToken={T}", "reference to Test", "throws FileLoadException")]
		[InlineData("Ns.MyType, Test, Version=0.0.0.0, PublicKeyToken={T}", "reference to Test", "throws FileLoadException")]
		[InlineData("Ns.MyType, Test, Version=1.2.3.4, PublicKeyToken=0123456789abcdef", "reference to Test", "throws FileLoadException")]
		[InlineData("Ns.MyType, Test, Version=1.2.3.4, Culture=de, PublicKeyToken={T}", "reference to Test", "throws FileNotFoundException")]
		[InlineData("Ns.MyType, Test, Culture=neutral, PublicKeyToken=null", "reference to Test", "throws FileLoadException")]
		[InlineData("Ns.MyType, Test, Version=1.2, PublicKeyToken=null", "reference to Test", "throws FileLoadException")]
		[InlineData("Ns.MyType, Test, Version=1.2.3.4, Culture=neutral, PublicKeyToken=null", "reference to Test", "throws FileLoadException")]
		[InlineData("Ns.MyType, Test, PublicKey=null", "reference to Test", "throws FileLoadException")]
		[InlineData("Ns.MyType, Test, PublicKeyToken=0123456789abcdef", "reference to Test", "throws FileLoadException")]
		[InlineData("Ns.MyType, Test, Culture=de, PublicKeyToken=null", "reference to Test", "throws FileNotFoundException")]
		[InlineData("Ns.MyType, Test, PublicKeyToken=NULL", "own type", "own type")]
		[InlineData("Ns.MyType, Test, PublicKeyToken=neutral", "own type", "own type")]
		public void AssemblyWithAStrongName(string typeName, string expectedDnlib, string expectedNetFramework) =>
			Check(signed: true, typeName, expectedDnlib, expectedNetFramework);
	}
}
