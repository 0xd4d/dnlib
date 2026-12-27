// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using dnlib.DotNet;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// Security attributes (<c>[SecurityPermission(SecurityAction.Demand, ...)]</c>) aren't custom attributes
	/// in the metadata: all attributes of a type, method or assembly with the same action are one row of
	/// the DeclSecurity table, with a blob that has the attributes' types and properties. .NET Framework 1.x
	/// wrote the blob as the XML text of a permission set (UTF-16); dnlib reads that as one
	/// <c>PermissionSetAttribute</c> with the property <c>XML</c> and writes it as XML again. Compilers for later
	/// versions can write the same attribute in the binary format, and then it stays in that format.
	/// </summary>
	public class DeclSecurityTests {
		const string Source = @"
using System.Security.Permissions;
#pragma warning disable SYSLIB0003, CS0618 // obsolete
[SecurityPermission(SecurityAction.Demand, UnmanagedCode = true)]
public class WithDemand {
	[SecurityPermission(SecurityAction.Assert, UnmanagedCode = true, SkipVerification = true)]
	[SecurityPermission(SecurityAction.Assert, Flags = SecurityPermissionFlag.Execution)]
	[SecurityPermission(SecurityAction.LinkDemand, Unrestricted = true)]
	public void Method() { }
}
public class WithoutSecurity {
	public void Method() { }
}
";
		static readonly byte[] image = CSharpCompiler.Compile(Source).Image;

		const string PermissionSetXml = "<PermissionSet class=\"System.Security.PermissionSet\" version=\"1\" Unrestricted=\"true\"/>";

		[Fact]
		public void AttributesWithTheSameActionAreOneDeclSecurity() {
			using var module = ModuleDefMD.Load(image);
			var type = module.Find("WithDemand", isReflectionName: true)!;
			var method = type.FindMethod("Method")!;

			var demand = Assert.Single(type.DeclSecurities);
			Assert.Equal(SecurityAction.Demand, demand.Action);
			var attribute = Assert.Single(demand.SecurityAttributes);
			Assert.Equal("System.Security.Permissions.SecurityPermissionAttribute", attribute.TypeFullName);
			var property = Assert.Single(attribute.NamedArguments);
			Assert.True(property.IsProperty);
			Assert.Equal("UnmanagedCode", property.Name);
			Assert.Equal(true, property.Value);
			Assert.True(type.HasSecurity);
			Assert.True(type.HasDeclSecurities);
			Assert.True(demand.HasSecurityAttributes);

			Assert.Equal(2, method.DeclSecurities.Count);
			var assert = method.DeclSecurities.Single(a => a.Action == SecurityAction.Assert);
			Assert.Equal(2, assert.SecurityAttributes.Count);
			Assert.Equal(new[] { "UnmanagedCode", "SkipVerification" }, assert.SecurityAttributes[0].NamedArguments.Select(a => a.Name!.String).ToArray());
			Assert.Equal("Flags", assert.SecurityAttributes[1].NamedArguments.Single().Name);
			// An enum value is its number: Execution = 8
			Assert.Equal(8, assert.SecurityAttributes[1].NamedArguments.Single().Value);
			var linkDemand = method.DeclSecurities.Single(a => a.Action == SecurityAction.LinkDemand);
			Assert.Equal("Unrestricted", linkDemand.SecurityAttributes.Single().NamedArguments.Single().Name);

			var withoutSecurity = module.Find("WithoutSecurity", isReflectionName: true)!;
			Assert.Empty(withoutSecurity.DeclSecurities);
			Assert.False(withoutSecurity.HasDeclSecurities);
			Assert.False(withoutSecurity.HasSecurity);
			Assert.False(withoutSecurity.FindMethod("Method")!.HasDeclSecurities);
		}

		// The compiler adds [assembly: SecurityPermission(SecurityAction.RequestMinimum, SkipVerification = true)]
		// if unsafe code is allowed
		[Fact]
		public void AssemblyCanHaveSecurityAttributes() {
			using var module = ModuleDefMD.Load(image);
			var declSecurity = Assert.Single(module.Assembly!.DeclSecurities);

			Assert.Equal(SecurityAction.RequestMinimum, declSecurity.Action);
			var attribute = Assert.Single(declSecurity.SecurityAttributes);
			Assert.Equal("System.Security.Permissions.SecurityPermissionAttribute", attribute.TypeFullName);
			Assert.Equal("SkipVerification", Assert.Single(attribute.NamedArguments).Name);
			Assert.True(module.Assembly.HasDeclSecurities);
		}

		// The rows as System.Reflection.Metadata reads them
		[Fact]
		public void RowsHaveTheActionParentAndBlobOfTheFile() {
			using var module = ModuleDefMD.Load(image);
			using var peReader = new PEReader(new MemoryStream(image));
			var reader = peReader.GetMetadataReader();
			// The three in the source, and the one that the compiler adds to an assembly that allows unsafe code
			Assert.Equal(4, reader.DeclarativeSecurityAttributes.Count);
			Assert.Equal(4U, module.TablesStream.DeclSecurityTable.Rows);
			uint rid = 0;
			foreach (var handle in reader.DeclarativeSecurityAttributes) {
				var expected = reader.GetDeclarativeSecurityAttribute(handle);
				var declSecurity = module.ResolveDeclSecurity(++rid)!;

				Assert.Equal((int)expected.Action, (int)declSecurity.Action);
				Assert.Equal(reader.GetBlobBytes(expected.PermissionSet), declSecurity.GetBlob());
				// The binary format starts with a '.'
				Assert.Equal((byte)'.', declSecurity.GetBlob()![0]);
				Assert.Null(declSecurity.GetNet1xXmlString());
				var parent = (IHasDeclSecurity)module.ResolveToken((uint)MetadataTokens.GetToken(expected.Parent))!;
				Assert.Contains(declSecurity, parent.DeclSecurities);
			}
		}

		[Fact]
		public void ModuleWithSecurityAttributesSurvivesAWrite() {
			RoundTrip.CheckWithNewMetadata(image);
			RoundTrip.CheckWithPreservedMetadata(image);
		}

		static DeclSecurity AddXmlDeclSecurity(ModuleDef module, TypeDef type) {
			var declSecurity = new DeclSecurityUser(SecurityAction.Demand, [SecurityAttribute.CreateFromXml(module, PermissionSetXml)]);
			type.DeclSecurities.Add(declSecurity);
			return declSecurity;
		}

		// The XML text is the value of a PermissionSetAttribute's XML property of type string. A property of
		// another type isn't the XML text, even if its value is a string.
		// Fixed in this commit: the property's type wasn't checked (the value's type was checked twice).
		[Fact]
		public void AnXmlPropertyThatIsNotAStringIsNotTheXmlText() {
			var module = new ModuleDefUser("Test.dll");
			var attribute = SecurityAttribute.CreateFromXml(module, PermissionSetXml);
			var declSecurity = new DeclSecurityUser(SecurityAction.Demand, [attribute]);
			Assert.Equal(PermissionSetXml, declSecurity.GetNet1xXmlString());

			attribute.NamedArguments[0].Type = module.CorLibTypes.Int32;

			Assert.Null(declSecurity.GetNet1xXmlString());
		}

		[Fact]
		public void PermissionSetXmlIsWrittenAsUtf16Text() {
			byte[] written;
			using (var module = ModuleDefMD.Load(image)) {
				var declSecurity = AddXmlDeclSecurity(module, module.Find("WithoutSecurity", isReflectionName: true)!);
				Assert.Equal(PermissionSetXml, declSecurity.GetNet1xXmlString());
				Assert.Null(declSecurity.GetBlob());
				var stream = new MemoryStream();
				module.Write(stream);
				written = stream.ToArray();
			}

			using (var module = ModuleDefMD.Load(written))
			using (var peReader = new PEReader(new MemoryStream(written))) {
				var declSecurity = Assert.Single(module.Find("WithoutSecurity", isReflectionName: true)!.DeclSecurities);
				Assert.Equal(SecurityAction.Demand, declSecurity.Action);
				Assert.Equal(Encoding.Unicode.GetBytes(PermissionSetXml), declSecurity.GetBlob());
				Assert.Equal(PermissionSetXml, declSecurity.GetNet1xXmlString());

				// It's read as a PermissionSetAttribute of the core library with the text as its XML property
				var attribute = Assert.Single(declSecurity.SecurityAttributes);
				Assert.Equal("System.Security.Permissions.PermissionSetAttribute", attribute.TypeFullName);
				Assert.Same(module.CorLibTypes.AssemblyRef, attribute.AttributeType.DefinitionAssembly);
				var property = Assert.Single(attribute.NamedArguments);
				Assert.True(property.IsProperty);
				Assert.Equal("XML", property.Name);
				Assert.Equal(ElementType.String, property.Type.ElementType);
				Assert.Equal(PermissionSetXml, (UTF8String)property.Value!);

				var reader = peReader.GetMetadataReader();
				uint parentToken = module.Find("WithoutSecurity", isReflectionName: true)!.MDToken.Raw;
				var row = reader.DeclarativeSecurityAttributes.Select(reader.GetDeclarativeSecurityAttribute).Single(a => (uint)MetadataTokens.GetToken(a.Parent) == parentToken);
				Assert.Equal(PermissionSetXml, Encoding.Unicode.GetString(reader.GetBlobBytes(row.PermissionSet)));
			}
			RoundTrip.CheckWithNewMetadata(written);
		}

		// Fixed in this commit: XML text that the reader wouldn't read as XML was written as XML. An empty text was an
		// empty blob (read as no attributes), and a text whose first UTF-16 char has the low byte '.' was read as the
		// binary format. Such a text is written in the binary format.
		[Theory]
		[InlineData("")]
		[InlineData(".x")]
		[InlineData("\u012Ex")]
		public void PermissionSetXmlThatCantBeReadAsXmlIsWrittenInTheBinaryFormat(string xml) {
			xml = System.Text.RegularExpressions.Regex.Unescape(xml);
			byte[] written;
			using (var module = ModuleDefMD.Load(image)) {
				var declSecurity = new DeclSecurityUser(SecurityAction.Demand, [SecurityAttribute.CreateFromXml(module, xml)]);
				module.Find("WithoutSecurity", isReflectionName: true)!.DeclSecurities.Add(declSecurity);
				Assert.Equal(xml, declSecurity.GetNet1xXmlString());
				var stream = new MemoryStream();
				module.Write(stream);
				written = stream.ToArray();
			}

			using (var module = ModuleDefMD.Load(written)) {
				var declSecurity = Assert.Single(module.Find("WithoutSecurity", isReflectionName: true)!.DeclSecurities);
				Assert.Equal((byte)'.', declSecurity.GetBlob()![0]);
				Assert.Null(declSecurity.GetNet1xXmlString());
				var attribute = Assert.Single(declSecurity.SecurityAttributes);
				Assert.Equal("System.Security.Permissions.PermissionSetAttribute", attribute.TypeFullName);
				Assert.Equal(xml, (UTF8String)Assert.Single(attribute.NamedArguments).Value!);
			}
		}

		// Fixed in this commit: C# compilers write [PermissionSet(SecurityAction.Demand, XML = "...")] in the binary
		// format, but it was written as XML text because it has the same model. .NET Framework doesn't treat them the same way: it doesn't enforce a demand of a
		// permission that isn't a code access permission if it's XML text, and reflection doesn't return the attribute.
		[Theory]
		[InlineData(false, false)]
		[InlineData(true, false)]
		[InlineData(false, true)]
		[InlineData(true, true)]
		public void PermissionSetAttributeWithXmlStaysInTheFormatItWasReadFrom(bool isNet1x, bool editXml) {
			const string NewXml = "<PermissionSet class='System.Security.PermissionSet' version='1' Unrestricted='true'/>";
			byte[] original;
			using (var module = ModuleDefMD.Load(image)) {
				var attribute = SecurityAttribute.CreateFromXml(module, PermissionSetXml);
				if (!isNet1x)
					attribute = new SecurityAttribute(attribute.AttributeType, attribute.NamedArguments);
				module.Find("WithoutSecurity", isReflectionName: true)!.DeclSecurities.Add(new DeclSecurityUser(SecurityAction.Demand, [attribute]));
				var stream = new MemoryStream();
				module.Write(stream);
				original = stream.ToArray();
			}

			byte[] originalBlob, written;
			using (var module = ModuleDefMD.Load(original)) {
				var declSecurity = Assert.Single(module.Find("WithoutSecurity", isReflectionName: true)!.DeclSecurities);
				originalBlob = declSecurity.GetBlob()!;
				Assert.Equal(isNet1x ? (byte)'<' : (byte)'.', originalBlob[0]);
				Assert.Equal(isNet1x ? PermissionSetXml : null, declSecurity.GetNet1xXmlString());
				var attribute = Assert.Single(declSecurity.SecurityAttributes);
				Assert.Equal("System.Security.Permissions.PermissionSetAttribute", attribute.TypeFullName);
				if (editXml)
					Assert.Single(attribute.NamedArguments).Argument = new CAArgument(module.CorLibTypes.String, NewXml);
				var stream = new MemoryStream();
				module.Write(stream);
				written = stream.ToArray();
			}

			using (var module = ModuleDefMD.Load(written)) {
				var declSecurity = Assert.Single(module.Find("WithoutSecurity", isReflectionName: true)!.DeclSecurities);
				Assert.Equal(originalBlob[0], declSecurity.GetBlob()![0]);
				if (editXml) {
					Assert.Equal(isNet1x ? NewXml : null, declSecurity.GetNet1xXmlString());
					Assert.Equal(NewXml, (UTF8String)Assert.Single(Assert.Single(declSecurity.SecurityAttributes).NamedArguments).Value!);
				}
				else
					Assert.Equal(originalBlob, declSecurity.GetBlob());
			}
		}

		// The XML text of a .NET Framework 1.x permission set is only one attribute. If there's another one, or if it has
		// another property, it's written in the binary format.
		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void PermissionSetXmlWithMoreAttributesOrPropertiesIsWrittenInTheBinaryFormat(bool addAttribute) {
			using var module = ModuleDefMD.Load(image);
			var types = module.CorLibTypes;
			var xmlAttribute = SecurityAttribute.CreateFromXml(module, PermissionSetXml);
			var attributes = new List<SecurityAttribute> { xmlAttribute };
			if (addAttribute)
				attributes.Add(new SecurityAttribute(types.GetTypeRef("System.Security.Permissions", "SecurityPermissionAttribute")));
			else
				xmlAttribute.NamedArguments.Add(new CANamedArgument(false, types.Boolean, "Unrestricted", new CAArgument(types.Boolean, true)));

			var blob = dnlib.DotNet.Writer.DeclSecurityWriter.Write(module, attributes, new ThrowingWriterError());

			Assert.Equal((byte)'.', blob[0]);
			var read = DeclSecurityReader.Read(module, blob);
			Assert.Equal(attributes.Count, read.Count);
			Assert.Equal(xmlAttribute.NamedArguments.Count, read[0].NamedArguments.Count);
		}

		// CLR 1.x can't read the binary format, so an attribute that was created with a constructor is XML text if the module is
		// for CLR 1.x. An attribute that was read from the binary format isn't changed.
		[Theory]
		[InlineData(dnlib.DotNet.MD.MDHeaderRuntimeVersion.MS_CLR_10, '<')]
		[InlineData(dnlib.DotNet.MD.MDHeaderRuntimeVersion.MS_CLR_11, '<')]
		[InlineData(dnlib.DotNet.MD.MDHeaderRuntimeVersion.MS_CLR_20, '.')]
		[InlineData(dnlib.DotNet.MD.MDHeaderRuntimeVersion.MS_CLR_40, '.')]
		public void PermissionSetAttributeWithXmlIsXmlTextIfTheModuleIsForClr1x(string runtimeVersion, char firstBlobByte) {
			var module = new ModuleDefUser("Test.dll") { RuntimeVersion = runtimeVersion };
			var xmlAttribute = SecurityAttribute.CreateFromXml(module, PermissionSetXml);
			var attribute = new SecurityAttribute(xmlAttribute.AttributeType, xmlAttribute.NamedArguments);
			byte[] Write(IList<SecurityAttribute> attributes) => dnlib.DotNet.Writer.DeclSecurityWriter.Write(module, attributes, new ThrowingWriterError());

			var blob = Write([attribute]);
			Assert.Equal((byte)firstBlobByte, blob[0]);
			Assert.Equal(blob, Write(DeclSecurityReader.Read(module, blob)));

			module.RuntimeVersion = dnlib.DotNet.MD.MDHeaderRuntimeVersion.MS_CLR_40;
			var binaryBlob = Write([attribute]);
			Assert.Equal((byte)'.', binaryBlob[0]);
			var read = DeclSecurityReader.Read(module, binaryBlob);
			module.RuntimeVersion = runtimeVersion;
			Assert.Equal(binaryBlob, Write(read));
		}

		sealed class ThrowingWriterError : dnlib.DotNet.Writer.IWriterError {
			public void Error(string message) => throw new InvalidOperationException(message);
		}

		// The security attribute [PrincipalPermission(SecurityAction.Demand, Name = userName)]: the method can only be
		// called if the thread's user has that name. A null name is every user.
		static SecurityAttribute CreatePrincipalPermission(ModuleDef module, string? userName, bool asXml) {
			if (asXml) {
				string identity = userName is null ? "<Identity Authenticated=\"false\"/>" : $"<Identity Authenticated=\"true\" ID=\"{userName}\"/>";
				return SecurityAttribute.CreateFromXml(module, "<PermissionSet class=\"System.Security.PermissionSet\" version=\"1\">" +
					$"<IPermission class=\"System.Security.Permissions.PrincipalPermission, {module.CorLibTypes.AssemblyRef.FullName}\" version=\"1\">{identity}</IPermission></PermissionSet>");
			}
			var types = module.CorLibTypes;
			var arguments = new List<CANamedArgument>();
			if (userName is null)
				arguments.Add(new CANamedArgument(false, types.Boolean, "Authenticated", new CAArgument(types.Boolean, false)));
			else
				arguments.Add(new CANamedArgument(false, types.String, "Name", new CAArgument(types.String, new UTF8String(userName))));
			return new SecurityAttribute(types.GetTypeRef("System.Security.Permissions", "PrincipalPermissionAttribute"), arguments);
		}

		// The named arguments of a security attribute are fields or properties
		[Fact]
		public void NamedArgumentsOfASecurityAttributeAreFieldsOrProperties() {
			var types = new ModuleDefUser("Test.dll").CorLibTypes;
			var field = new CANamedArgument(true, types.Int32, "Field", new CAArgument(types.Int32, 1));
			var property = new CANamedArgument(false, types.Int32, "Property", new CAArgument(types.Int32, 2));
			var attribute = new SecurityAttribute(types.GetTypeRef("Ns", "MyPermissionAttribute"), [field, property]);

			Assert.Equal(new[] { field }, attribute.Fields);
			Assert.Equal(new[] { property }, attribute.Properties);
		}

		// .NET Framework reads the security attributes of a method when the method is called. Only .NET Framework
		// does that: .NET ignores them, and Mono only checks them if it's asked to.
		[Theory]
		[InlineData(false, "NoSuchUser", true, true)]
		[InlineData(false, null, true, false)]
		[InlineData(true, "NoSuchUser", true, true)]
		[InlineData(true, null, true, false)]
		// Without the flag "has security" of the method, the attributes aren't read
		[InlineData(false, "NoSuchUser", false, false)]
		[InlineData(true, "NoSuchUser", false, false)]
		public void NetFrameworkEnforcesAWrittenSecurityAttribute(bool asXml, string? userName, bool hasSecurityFlag, bool isDenied) {
			Assert.SkipWhen(Reading.ClrReaderComparison.IsDotNet || Reading.ClrReaderComparison.IsMono, "Only .NET Framework enforces security attributes");
			byte[] written;
			using (var module = ModuleDefMD.Load(image)) {
				var method = module.Find("WithoutSecurity", isReflectionName: true)!.FindMethod("Method")!;
				// A compiler for .NET Framework 1.x wrote two XML texts, one of them with the permissions that aren't
				// code access permissions (eg. this one), and that one had its own action. .NET Framework doesn't
				// enforce this XML text if the action is Demand.
				var action = asXml ? SecurityAction.NonCasDemand : SecurityAction.Demand;
				method.DeclSecurities.Add(new DeclSecurityUser(action, [CreatePrincipalPermission(module, userName, asXml)]));
				// The CLR only looks for security attributes if the method has this flag
				method.HasSecurity = hasSecurityFlag;
				var stream = new MemoryStream();
				module.Write(stream);
				written = stream.ToArray();
			}
			AssertMethodIsDenied(written, asXml ? '<' : '.', isDenied);
		}

		// The same XML in an attribute of the binary format is enforced with Demand
		[Theory]
		[InlineData("NoSuchUser", true)]
		[InlineData(null, false)]
		public void NetFrameworkEnforcesAWrittenPermissionSetAttributeWithXml(string? userName, bool isDenied) {
			Assert.SkipWhen(Reading.ClrReaderComparison.IsDotNet || Reading.ClrReaderComparison.IsMono, "Only .NET Framework enforces security attributes");
			byte[] written;
			using (var module = ModuleDefMD.Load(image)) {
				var method = module.Find("WithoutSecurity", isReflectionName: true)!.FindMethod("Method")!;
				var xmlAttribute = CreatePrincipalPermission(module, userName, asXml: true);
				var attribute = new SecurityAttribute(xmlAttribute.AttributeType, xmlAttribute.NamedArguments);
				method.DeclSecurities.Add(new DeclSecurityUser(SecurityAction.Demand, [attribute]));
				method.HasSecurity = true;
				var stream = new MemoryStream();
				module.Write(stream);
				written = stream.ToArray();
			}
			// Read and write it again
			using (var module = ModuleDefMD.Load(written)) {
				var stream = new MemoryStream();
				module.Write(stream);
				written = stream.ToArray();
			}
			AssertMethodIsDenied(written, '.', isDenied);
		}

		static void AssertMethodIsDenied(byte[] written, char firstBlobByte, bool isDenied) {
			using (var module = ModuleDefMD.Load(written)) {
				var blob = module.Find("WithoutSecurity", isReflectionName: true)!.FindMethod("Method")!.DeclSecurities.Single().GetBlob()!;
				Assert.Equal((byte)firstBlobByte, blob[0]);
			}

			using var loaded = new LoadedAssembly(written);
			var type = loaded.Assembly.GetType("WithoutSecurity", throwOnError: true)!;
			var instance = Activator.CreateInstance(type);
			Action call = () => type.GetMethod("Method")!.Invoke(instance, null);

			if (isDenied)
				Assert.IsType<System.Security.SecurityException>(Assert.Throws<System.Reflection.TargetInvocationException>(call).InnerException);
			else
				call();
		}

		// Only one PermissionSetAttribute with only the XML property is the old format
		[Fact]
		public void OtherAttributesAreNotPermissionSetXml() {
			var module = new ModuleDefUser("Test.dll");
			var types = module.CorLibTypes;
			var xmlAttribute = SecurityAttribute.CreateFromXml(module, PermissionSetXml);
			var name = new CANamedArgument(false, types.String, "Name", new CAArgument(types.String, new UTF8String("FullTrust")));
			var xmlField = new CANamedArgument(true, types.String, "XML", new CAArgument(types.String, new UTF8String(PermissionSetXml)));
			var permissionSetAttribute = types.GetTypeRef("System.Security.Permissions", "PermissionSetAttribute");
			var otherAttribute = types.GetTypeRef("System.Security.Permissions", "SecurityPermissionAttribute");

			static string? GetXml(params SecurityAttribute[] attributes) => new DeclSecurityUser(SecurityAction.Demand, [.. attributes]).GetNet1xXmlString();

			Assert.Equal(PermissionSetXml, GetXml(xmlAttribute));
			Assert.Null(GetXml());
			Assert.Null(GetXml(xmlAttribute, xmlAttribute));
			Assert.Null(GetXml(new SecurityAttribute(permissionSetAttribute, [name])));
			Assert.Null(GetXml(new SecurityAttribute(permissionSetAttribute, [xmlField])));
			Assert.Null(GetXml(new SecurityAttribute(permissionSetAttribute, [xmlAttribute.NamedArguments[0], name])));
			Assert.Null(GetXml(new SecurityAttribute(otherAttribute, [xmlAttribute.NamedArguments[0]])));
			Assert.Null(GetXml(new SecurityAttribute(permissionSetAttribute)));
			// The value must be a string
			Assert.Null(GetXml(new SecurityAttribute(permissionSetAttribute, [
				new(false, types.String, "XML", new CAArgument(types.Int32, 1)) ])));
			// The same attribute in the binary format, see PermissionSetAttributeWithXmlStaysInTheFormatItWasReadFrom()
			Assert.Null(GetXml(new SecurityAttribute(permissionSetAttribute, [xmlAttribute.NamedArguments[0]])));

			// An attribute that was XML text and that the user changed
			SecurityAttribute Edit(Action<SecurityAttribute> edit) {
				var attribute = SecurityAttribute.CreateFromXml(module, PermissionSetXml);
				edit(attribute);
				return attribute;
			}
			// The value can be a string too
			Assert.Equal(PermissionSetXml, GetXml(Edit(a => a.NamedArguments[0].Argument = new CAArgument(types.String, PermissionSetXml))));
			Assert.Null(GetXml(Edit(a => a.NamedArguments[0].Argument = new CAArgument(types.String, 123))));
			Assert.Null(GetXml(Edit(a => a.NamedArguments[0].Argument = new CAArgument(types.Int32, 1))));
			Assert.Null(GetXml(Edit(a => a.NamedArguments[0] = name)));
			Assert.Null(GetXml(Edit(a => a.NamedArguments[0] = xmlField)));
			Assert.Null(GetXml(Edit(a => a.NamedArguments.Add(name))));
			Assert.Null(GetXml(Edit(a => a.NamedArguments.Clear())));
			Assert.Null(GetXml(Edit(a => a.AttributeType = otherAttribute)));
		}

		// A blob that doesn't start with '.' is UTF-16 text. A binary blob that can't be read has no attributes.
		[Fact]
		public void BlobsThatAreNotValid() {
			var module = new ModuleDefUser("Test.dll");

			Assert.Empty(DeclSecurityReader.Read(module, []));
			Assert.Equal("AB", DeclSecurity.GetNet1xXmlStringInternal(DeclSecurityReader.Read(module, Encoding.Unicode.GetBytes("AB"))));
			// Half a character at the end isn't read
			Assert.Equal("A", DeclSecurity.GetNet1xXmlStringInternal(DeclSecurityReader.Read(module, [(byte)'A', 0, (byte)'B'])));
			// '.', then the number of attributes: there are none in the blob
			Assert.Empty(DeclSecurityReader.Read(module, [(byte)'.', 5]));
			Assert.Empty(DeclSecurityReader.Read(module, [(byte)'.']));
			Assert.Empty(DeclSecurityReader.Read(module, [(byte)'.', 0]));
			// One attribute with a name and nothing else
			Assert.Empty(DeclSecurityReader.Read(module, [(byte)'.', 1, 1, (byte)'A']));
		}

		// Found by mutation testing: nothing checked that no list is allocated for attributes that can't be there. The
		// number of attributes is the compressed integer 0x1FFFFFFF, and an attribute has at least 3 bytes.
		[Fact]
		public void NumberOfAttributesThatIsTooBigIsNotAllocated() {
			var module = new ModuleDefUser("Test.dll");
			var blob = new byte[] { (byte)'.', 0xDF, 0xFF, 0xFF, 0xFF, 1, (byte)'A', 1, 0 };

#if NET
			long before = GC.GetAllocatedBytesForCurrentThread();
#endif
			var attributes = DeclSecurityReader.Read(module, blob);
#if NET
			long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
			Assert.InRange(allocated, 0, 1024 * 1024);
#endif

			Assert.Empty(attributes);
		}
	}
}
