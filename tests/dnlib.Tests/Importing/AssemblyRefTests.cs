// dnlib: See LICENSE.txt for more info

using System;
using System.Reflection;
using dnlib.DotNet;
using Xunit;
using AssemblyAttributes = dnlib.DotNet.AssemblyAttributes;

namespace dnlib.Tests.Importing {
	/// <summary>
	/// References to assemblies that are created from an assembly or from an <see cref="AssemblyName"/>
	/// </summary>
	public class AssemblyRefTests {
		[Fact]
		public void ReferenceToAnAssemblyHasItsNameVersionCultureAndPublicKeyToken() {
			var publicKey = new PublicKey(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 });
			var assembly = new AssemblyDefUser("Name", new Version(1, 2, 3, 4), publicKey, "fr");

			var reference = assembly.ToAssemblyRef();

			Assert.NotNull(reference);
			Assert.Equal("Name", reference.Name);
			Assert.Equal(new Version(1, 2, 3, 4), reference.Version);
			Assert.Equal("fr", reference.Culture);
			// A reference normally has the short token of the key, not the key
			Assert.Equal(publicKey.Token?.Data, reference.PublicKeyOrToken?.Token?.Data);
		}

		// Fixed in f7199526 (it threw). Changed in this commit: the version was 0.0.0.0, it's now "no version",
		// which is 65535 for every number in the metadata: a reference to any version of the assembly.
		[Fact]
		public void ReferenceToAnAssemblyWithoutAVersionHasNoVersion() {
			var assembly = new AssemblyNameInfo { Name = "Name" };
			Assert.Equal(new Version(65535, 65535, 65535, 65535), assembly.Version);

			Assert.Equal(new Version(65535, 65535, 65535, 65535), assembly.ToAssemblyRef()?.Version);
		}

		[Fact]
		public void NoAssemblyHasNoReference() => Assert.Null(((IAssembly?)null).ToAssemblyRef());

		// Fixed in dd7fe491: compilers write this flag in a reference to a retargetable assembly
		[Fact]
		public void ReferenceToARetargetableAssemblyIsRetargetable() {
			var assembly = new AssemblyDefUser("Name", new Version(1, 0, 0, 0));
			assembly.IsRetargetable = true;

			Assert.True(new AssemblyRefUser(assembly).IsRetargetable);
		}

		[Fact]
		public void ReferenceToANormalAssemblyIsNotRetargetable() =>
			Assert.False(new AssemblyRefUser(new AssemblyDefUser("Name", new Version(1, 0, 0, 0))).IsRetargetable);

		// The flags that describe the assembly itself (eg. its processor architecture) don't belong in a reference
		[Fact]
		public void ProcessorArchitectureIsNotCopiedToAReference() {
			var assembly = new AssemblyDefUser("Name", new Version(1, 0, 0, 0));
			assembly.Attributes |= AssemblyAttributes.PA_AMD64 | AssemblyAttributes.PA_Specified;

			var reference = new AssemblyRefUser(assembly);

			Assert.Equal((AssemblyAttributes)0, reference.Attributes & (AssemblyAttributes.PA_FullMask));
		}

		// Fixed in 1bf3a78f (#592)
		[Fact]
		public void ContentTypeOfAnAssemblyNameIsCopied() {
			var name = new AssemblyName("Name") { Version = new Version(1, 0, 0, 0), ContentType = AssemblyContentType.WindowsRuntime };

			Assert.True(new AssemblyRefUser(name).IsContentTypeWindowsRuntime);
			Assert.True(new AssemblyDefUser(name).IsContentTypeWindowsRuntime);
		}

		[Fact]
		public void ContentTypeOfAnAssemblyIsCopiedToAReference() {
			var assembly = new AssemblyDefUser("Name", new Version(1, 0, 0, 0));
			assembly.ContentType = AssemblyAttributes.ContentType_WindowsRuntime;

			Assert.True(new AssemblyRefUser(assembly).IsContentTypeWindowsRuntime);
		}

		[Fact]
		public void ReferenceCreatedFromAnAssemblyName() {
			var name = typeof(object).Assembly.GetName();

			var reference = new AssemblyRefUser(name);

			Assert.Equal(name.Name, reference.Name);
			Assert.Equal(name.Version, reference.Version);
			Assert.Equal(name.GetPublicKeyToken(), reference.PublicKeyOrToken?.Token?.Data);
		}

		// Fixed in this commit: a reference without a public key had an empty public key with the PublicKey flag. Its
		// full name has "PublicKeyToken=null", which is read without the flag, and compilers and the CLR's
		// AssemblyName don't set the flag for an assembly without a strong name.
		[Fact]
		public void ReferenceWithoutAPublicKeyHasNoPublicKeyFlag() {
			var assembly = new AssemblyDefUser("Name", new Version(1, 2, 3, 4));
			var references = new AssemblyRef[] {
				new AssemblyRefUser(),
				new AssemblyRefUser("Name"),
				new AssemblyRefUser("Name", new Version(1, 2, 3, 4)),
				new AssemblyRefUser("Name", new Version(1, 2, 3, 4), new PublicKey()),
				new AssemblyRefUser("Name", new Version(1, 2, 3, 4), new PublicKey(Array.Empty<byte>()), "fr"),
				new AssemblyRefUser(assembly),
				assembly.ToAssemblyRef(),
				new AssemblyRefUser(new AssemblyRefUser("Name", new Version(1, 2, 3, 4)) { PublicKeyOrToken = new PublicKey(), Attributes = AssemblyAttributes.PublicKey }),
				new AssemblyRefUser("Name", new Version(1, 2, 3, 4)) { PublicKeyOrToken = new PublicKey(), Attributes = AssemblyAttributes.PublicKey }.ToAssemblyRef(),
			};

			foreach (var reference in references) {
				Assert.False(reference.HasPublicKey);
				Assert.True(PublicKeyBase.IsNullOrEmpty2(Assert.IsType<PublicKeyToken>(reference.PublicKeyOrToken)));
			}
		}

		// The name of an assembly without a strong name (Assembly.GetName()) has the PublicKey flag and an empty public
		// key: the reference has an empty public key token, so it doesn't get the flag. The other flags are kept.
		[Fact]
		public void ReferenceFromAnAssemblyNameWithAnEmptyPublicKeyHasNoPublicKeyFlag() {
			var name = new AssemblyName("Name") { Version = new Version(1, 2, 3, 4) };
			name.SetPublicKey(Array.Empty<byte>());
			name.Flags = AssemblyNameFlags.PublicKey | AssemblyNameFlags.Retargetable;

			var reference = new AssemblyRefUser(name);

			Assert.False(reference.HasPublicKey);
			Assert.True(reference.IsRetargetable);
			Assert.True(PublicKeyBase.IsNullOrEmpty2(Assert.IsType<PublicKeyToken>(reference.PublicKeyOrToken)));
		}

		// The name of an assembly with a strong name: the reference has the public key and the PublicKey flag
		[Fact]
		public void ReferenceFromAnAssemblyNameWithAPublicKeyHasThePublicKeyFlag() {
			var publicKey = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 };
			var name = new AssemblyName("Name") { Version = new Version(1, 2, 3, 4) };
			name.SetPublicKey(publicKey);
			name.Flags = AssemblyNameFlags.PublicKey;

			var reference = new AssemblyRefUser(name);

			Assert.True(reference.HasPublicKey);
			Assert.Equal(publicKey, Assert.IsType<PublicKey>(reference.PublicKeyOrToken).Data);
		}

		// A reference with a public key still has the PublicKey flag
		[Fact]
		public void ReferenceWithAPublicKeyHasThePublicKeyFlag() {
			var publicKey = new PublicKey(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 });

			var reference = new AssemblyRefUser("Name", new Version(1, 2, 3, 4), publicKey);

			Assert.True(reference.HasPublicKey);
			Assert.Same(publicKey, reference.PublicKeyOrToken);
			Assert.True(new AssemblyRefUser(reference).HasPublicKey);
			Assert.True(reference.ToAssemblyRef().HasPublicKey);
		}
	}
}
