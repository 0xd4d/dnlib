// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Security.Cryptography;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.StrongNames {
	/// <summary>
	/// Strong name keys and signing an assembly when it's written. The signature of a written file is checked
	/// without dnlib, see <see cref="StrongNameVerifier"/>.
	/// </summary>
	public class StrongNameTests {
		// A new key pair in the format of an .snk file
		internal static byte[] CreateKeyPair(int bits = 2048) {
			using var rsa = new RSACryptoServiceProvider(bits);
			var blob = rsa.ExportCspBlob(includePrivateParameters: true);
			// The key's algorithm id is at offset 4. .NET exports a "key exchange" key (CALG_RSA_KEYX, 0xA400),
			// strong name keys (sn.exe -k) are signature keys (CALG_RSA_SIGN, 0x2400). The key is the same.
			blob[4] = 0x00;
			blob[5] = 0x24;
			return blob;
		}

		static readonly byte[] keyPair = CreateKeyPair();
		const string Source = "public class C { public static int M() => 123; }";

		static byte[] WriteSigned(byte[] image, StrongNameKey key) {
			using var module = ModuleDefMD.Load(image);
			var options = new ModuleWriterOptions(module);
			options.InitializeStrongNameSigning(module, key);
			var stream = new MemoryStream();
			module.Write(stream, options);
			return stream.ToArray();
		}

		[Fact]
		public void KeyPairHasAPublicKey() {
			var key = new StrongNameKey(keyPair);

			// The public key blob: 12 bytes header + 20 bytes key header + the modulus
			Assert.Equal(12 + 20 + 2048 / 8, key.PublicKey.Length);
			var publicKey = new StrongNamePublicKey(key.PublicKey);
			Assert.Equal(key.Modulus, publicKey.Modulus);
			Assert.Equal(key.PublicExponent, publicKey.PublicExponent);
		}

		[Theory, InlineData(1024), InlineData(2048), InlineData(4096)]
		public void SignedAssemblyHasAValidSignature(int bits) {
			var key = new StrongNameKey(CreateKeyPair(bits));

			var signed = WriteSigned(CSharpCompiler.Compile(Source).Image, key);

			Assert.True(StrongNameVerifier.IsValid(signed));
			using var module = ModuleDefMD.Load(signed);
			Assert.Equal(key.PublicKey, module.Assembly!.PublicKey.Data);
			Assert.True(module.Assembly.HasPublicKey);
			Assert.NotEqual((ComImageFlags)0, module.Cor20HeaderFlags & ComImageFlags.StrongNameSigned);
		}

		// The native writer signs the file too
		[Fact]
		public void NativeWriteOfASignedAssemblyHasAValidSignature() {
			var key = new StrongNameKey(keyPair);
			byte[] signed;
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image)) {
				var options = new NativeModuleWriterOptions(module, optimizeImageSize: true);
				options.InitializeStrongNameSigning(module, key);
				var stream = new MemoryStream();
				module.NativeWrite(stream, options);
				signed = stream.ToArray();
			}

			Assert.True(StrongNameVerifier.IsValid(signed));
			using (var module = ModuleDefMD.Load(signed))
				Assert.Equal(key.PublicKey, module.Assembly!.PublicKey.Data);
		}

		// A file can be signed again with StrongNameSigner: it writes the signature at the offset of the strong name
		// signature directory of the file
		[Fact]
		public void SignerWritesTheSignatureIntoAFile() {
			var key = new StrongNameKey(keyPair);
			var signed = WriteSigned(CSharpCompiler.Compile(Source).Image, key);
			long offset;
			int size;
			using (var module = ModuleDefMD.Load(signed)) {
				var directory = module.Metadata.ImageCor20Header.StrongNameSignature;
				offset = (long)module.Metadata.PEImage.ToFileOffset(directory.VirtualAddress);
				size = (int)directory.Size;
			}
			var unsigned = (byte[])signed.Clone();
			Array.Clear(unsigned, (int)offset, size);
			Assert.False(StrongNameVerifier.IsValid(unsigned));

			var stream = new MemoryStream();
			stream.Write(unsigned, 0, unsigned.Length);
			var signature = new StrongNameSigner(stream).WriteSignature(key, offset);

			Assert.Equal(size, signature.Length);
			Assert.True(StrongNameVerifier.IsValid(stream.ToArray()));
		}

		// Makes sure the verifier isn't the reason the tests above pass
		[Fact]
		public void ChangedFileHasAnInvalidSignature() {
			var signed = WriteSigned(CSharpCompiler.Compile(Source).Image, new StrongNameKey(keyPair));
			// The MVID is somewhere in the metadata: change one byte of it
			Guid mvid;
			using (var module = ModuleDefMD.Load(signed))
				mvid = module.Mvid!.Value;
			int offset = IndexOf(signed, mvid.ToByteArray());
			Assert.True(offset > 0);
			signed[offset] ^= 0xFF;

			Assert.False(StrongNameVerifier.IsValid(signed));
		}

		static int IndexOf(byte[] data, byte[] pattern) {
			for (int i = 0; i + pattern.Length <= data.Length; i++) {
				int j = 0;
				while (j < pattern.Length && data[i + j] == pattern[j])
					j++;
				if (j == pattern.Length)
					return i;
			}
			return -1;
		}

		[Fact]
		public void SignedAssemblyStillHasAValidSignatureAfterSigningItAgain() {
			var key = new StrongNameKey(keyPair);
			var signedOnce = WriteSigned(CSharpCompiler.Compile(Source).Image, key);

			var signedTwice = WriteSigned(signedOnce, key);

			Assert.True(StrongNameVerifier.IsValid(signedTwice));
		}

		// Fixed in 1de7f4c6: the flag says the file has a signature
		[Fact]
		public void AssemblyWithAPublicKeyThatIsNotSignedDoesNotHaveTheSignedFlag() {
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image);
			module.Assembly!.PublicKey = new PublicKey(new StrongNameKey(keyPair).PublicKey);
			var stream = new MemoryStream();
			module.Write(stream);

			using (var written = ModuleDefMD.Load(stream.ToArray())) {
				Assert.False(PublicKeyBase.IsNullOrEmpty2(written.Assembly!.PublicKey));
				Assert.Equal(ComImageFlags.None, written.Cor20HeaderFlags & ComImageFlags.StrongNameSigned);
			}
			Assert.False(StrongNameVerifier.IsValid(stream.ToArray()));
		}

		[Fact]
		public void UnsignedAssemblyHasNoValidSignature() =>
			Assert.False(StrongNameVerifier.IsValid(CSharpCompiler.Compile(Source).Image));

		// Fixed in efc6384a: the bit length in the key was used as the size of an array before it was checked
		[Fact]
		public void KeyWithAnInvalidBitLengthIsRejectedWithoutAllocatingItsSize() {
			var invalidKey = (byte[])keyPair.Clone();
			// PRIVATEKEYBLOB: BLOBHEADER (8 bytes), "RSA2", bit length
			const int bitLengthOffset = 12;
			invalidKey[bitLengthOffset] = 0xFF;
			invalidKey[bitLengthOffset + 1] = 0xFF;
			invalidKey[bitLengthOffset + 2] = 0xFF;
			invalidKey[bitLengthOffset + 3] = 0xFF;

			Assert.Throws<InvalidKeyException>(() => new StrongNameKey(invalidKey));
		}

		[Theory, InlineData(0), InlineData(7), InlineData(20), InlineData(100)]
		public void TruncatedKeyIsRejected(int length) {
			var truncated = new byte[length];
			Array.Copy(keyPair, truncated, length);

			Assert.Throws<InvalidKeyException>(() => new StrongNameKey(truncated));
		}

		[Fact]
		public void PublicKeyIsNotAKeyPair() =>
			Assert.Throws<InvalidKeyException>(() => new StrongNameKey(new StrongNameKey(keyPair).PublicKey));

		// Fixed in 14ea7853
		[Fact]
		public void PublicKeyWithoutDataIsRejected() =>
			Assert.Throws<ArgumentNullException>(() => new StrongNamePublicKey(new PublicKey((byte[]?)null)));

		// Writes an assembly with the delay sign option: it gets the public key and room for the signature,
		// and someone who has the private key signs it later
		static byte[] WriteDelaySigned(Action<ModuleWriterOptions> changeOptions, ILogger? logger = null) {
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image);
			var options = new ModuleWriterOptions(module) { DelaySign = true, Logger = logger };
			changeOptions(options);
			var stream = new MemoryStream();
			module.Write(stream, options);
			return stream.ToArray();
		}

		static StrongNamePublicKey CreatePublicKey() => new(new StrongNameKey(keyPair).PublicKey);

		[Fact]
		public void DelaySignedAssemblyHasThePublicKeyAndRoomForTheSignature() {
			var written = WriteDelaySigned(options => options.StrongNamePublicKey = CreatePublicKey());

			using (var module = ModuleDefMD.Load(written)) {
				Assert.Equal(new StrongNameKey(keyPair).PublicKey, module.Assembly!.PublicKey.Data);
				Assert.True(module.Assembly.HasPublicKey);
				Assert.Equal(ComImageFlags.None, module.Cor20HeaderFlags & ComImageFlags.StrongNameSigned);
				// A 2048-bit key has a signature of 256 bytes
				Assert.Equal(256U, module.Metadata.ImageCor20Header.StrongNameSignature.Size);
			}
			Assert.False(StrongNameVerifier.IsValid(written));
		}

		// Fixed in 1c9eec70: these were only checked by Debug.Assert()
		[Fact]
		public void DelaySigningWithoutAPublicKeyIsAnError() =>
			Assert.Throws<ModuleWriterException>(() => WriteDelaySigned(options => { }));

		[Fact]
		public void DelaySigningWithAKeyPairIsAnError() =>
			Assert.Throws<ModuleWriterException>(() => WriteDelaySigned(options => {
				options.StrongNamePublicKey = CreatePublicKey();
				options.StrongNameKey = new StrongNameKey(keyPair);
			}));

		// Fixed in 1c9eec70: the file got a signature, but the header said it has none
		[Fact]
		public void AssemblyIsSignedIfDelaySigningWithAKeyPairIsNotStoppedByTheLogger() {
			var written = WriteDelaySigned(options => {
				options.StrongNamePublicKey = CreatePublicKey();
				options.StrongNameKey = new StrongNameKey(keyPair);
			}, DummyLogger.NoThrowInstance);

			Assert.True(StrongNameVerifier.IsValid(written));
			using var module = ModuleDefMD.Load(written);
			Assert.Equal(ComImageFlags.StrongNameSigned, module.Cor20HeaderFlags & ComImageFlags.StrongNameSigned);
		}

		static uint GetSignatureSize(byte[] image) {
			using var module = ModuleDefMD.Load(image);
			return module.Metadata.ImageCor20Header.StrongNameSignature.Size;
		}

		static byte[] Write(ModuleDefMD module, bool nativeWriter, Action<ModuleWriterOptionsBase> changeOptions) {
			var stream = new MemoryStream();
			if (nativeWriter) {
				var options = new NativeModuleWriterOptions(module, optimizeImageSize: true);
				changeOptions(options);
				module.NativeWrite(stream, options);
			}
			else {
				var options = new ModuleWriterOptions(module);
				changeOptions(options);
				module.Write(stream, options);
			}
			return stream.ToArray();
		}

		// An assembly with a 1024-bit key that was migrated to a 2048-bit key. It isn't signed yet.
		static byte[] CreateUnsignedMigratedAssembly(StrongNamePublicKey identityPublicKey, StrongNameKey identityKey, string? keyInAttribute = null) {
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image);
			module.Assembly!.PublicKey = new PublicKey(identityPublicKey.CreatePublicKey());
			module.Assembly.CreateAssemblySignatureKeyAttribute(identityPublicKey, identityKey, CreatePublicKey());
			if (keyInAttribute is not null)
				Assert.Single(module.Assembly.CustomAttributes, a => a.TypeFullName == "System.Reflection.AssemblySignatureKeyAttribute")
					.ConstructorArguments[0] = new CAArgument(module.CorLibTypes.String, new UTF8String(keyInAttribute));
			return Write(module, nativeWriter: false, options => { });
		}

		// The file is signed with the key in the attribute, so the room for the signature must have the size of that key
		[Theory]
		[InlineData(false, false)]
		[InlineData(false, true)]
		[InlineData(true, false)]
		[InlineData(true, true)]
		public void MigratedAssemblyThatIsNotSignedHasRoomForTheSignatureOfTheNewKey(bool nativeWriter, bool delaySign) {
			var identityKey = new StrongNameKey(CreateKeyPair(1024));
			var identityPublicKey = new StrongNamePublicKey(identityKey.PublicKey);
			using var module = ModuleDefMD.Load(CreateUnsignedMigratedAssembly(identityPublicKey, identityKey));

			var written = Write(module, nativeWriter, options => {
				if (delaySign) {
					options.DelaySign = true;
					options.StrongNamePublicKey = identityPublicKey;
				}
			});

			Assert.Equal(256U, GetSignatureSize(written));
		}

		[Theory, InlineData(""), InlineData("0"), InlineData("xyz!"), InlineData("00240000")]
		public void InvalidKeyInTheSignatureKeyAttributeIsIgnored(string keyInAttribute) {
			var identityKey = new StrongNameKey(CreateKeyPair(1024));

			var written = CreateUnsignedMigratedAssembly(new StrongNamePublicKey(identityKey.PublicKey), identityKey, keyInAttribute);

			Assert.Equal(128U, GetSignatureSize(written));
		}

		// The new public key is also written if DelaySign is false
		[Theory]
		[InlineData(false, false)]
		[InlineData(false, true)]
		[InlineData(true, false)]
		[InlineData(true, true)]
		public void NewPublicKeyWithoutDelaySignHasRoomForItsSignature(bool nativeWriter, bool hasOldKey) {
			using var module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image);
			if (hasOldKey)
				module.Assembly!.PublicKey = new PublicKey(new StrongNameKey(CreateKeyPair(1024)).PublicKey);

			var written = Write(module, nativeWriter, options => options.StrongNamePublicKey = CreatePublicKey());

			Assert.Equal(256U, GetSignatureSize(written));
			using var writtenModule = ModuleDefMD.Load(written);
			Assert.Equal(new StrongNameKey(keyPair).PublicKey, writtenModule.Assembly!.PublicKey.Data);
			Assert.Equal(ComImageFlags.None, writtenModule.Cor20HeaderFlags & ComImageFlags.StrongNameSigned);
		}

		static byte[] HexToBytes(string hex) {
			var bytes = new byte[hex.Length / 2];
			for (int i = 0; i < bytes.Length; i++)
				bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
			return bytes;
		}

		// "Enhanced strong naming" (.NET Framework 4.5): the key's hash algorithm is SHA-256 or more
		[Theory]
		[InlineData(AssemblyHashAlgorithm.SHA_256)]
		[InlineData(AssemblyHashAlgorithm.SHA_384)]
		[InlineData(AssemblyHashAlgorithm.SHA_512)]
		public void AssemblySignedWithAnotherHashAlgorithmHasAValidSignature(AssemblyHashAlgorithm hashAlgorithm) {
			var signatureKey = new StrongNameKey(keyPair).WithHashAlgorithm(hashAlgorithm);
			var signaturePublicKey = new StrongNamePublicKey(signatureKey.PublicKey);
			Assert.Equal(hashAlgorithm, signaturePublicKey.HashAlgorithm);

			byte[] signed;
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image)) {
				var options = new ModuleWriterOptions(module);
				options.InitializeEnhancedStrongNameSigning(module, signatureKey, signaturePublicKey);
				var stream = new MemoryStream();
				module.Write(stream, options);
				signed = stream.ToArray();
			}

			Assert.True(StrongNameVerifier.IsValid(signed));
			using (var module = ModuleDefMD.Load(signed)) {
				Assert.Equal(signatureKey.PublicKey, module.Assembly!.PublicKey.Data);
				Assert.Equal(hashAlgorithm, new StrongNamePublicKey(module.Assembly.PublicKey).HashAlgorithm);
			}
			signed[signed.Length / 2] ^= 1;
			Assert.False(StrongNameVerifier.IsValid(signed));
		}

		// "Key migration": the assembly keeps the public key of its old key (the identity key), but the file is
		// signed with a new key. An AssemblySignatureKeyAttribute has the new key's public key and a counter
		// signature: the new public key signed with the old key.
		[Fact]
		public void AssemblySignedWithAMigratedKeyHasTheAttributeAndValidSignatures() {
			var identityKey = new StrongNameKey(keyPair);
			var identityPublicKey = new StrongNamePublicKey(identityKey.PublicKey);
			var signatureKey = new StrongNameKey(CreateKeyPair(2048)).WithHashAlgorithm(AssemblyHashAlgorithm.SHA_256);
			var signaturePublicKey = new StrongNamePublicKey(signatureKey.PublicKey);

			byte[] signed;
			using (var module = ModuleDefMD.Load(CSharpCompiler.Compile(Source).Image)) {
				var options = new ModuleWriterOptions(module);
				options.InitializeEnhancedStrongNameSigning(module, signatureKey, signaturePublicKey, identityKey, identityPublicKey);
				var stream = new MemoryStream();
				module.Write(stream, options);
				signed = stream.ToArray();
			}

			using (var module = ModuleDefMD.Load(signed)) {
				Assert.Equal(identityKey.PublicKey, module.Assembly!.PublicKey.Data);
				var attribute = module.Assembly.CustomAttributes.Find("System.Reflection.AssemblySignatureKeyAttribute");
				Assert.NotNull(attribute);
				var publicKeyInAttribute = HexToBytes(attribute.ConstructorArguments[0].Value!.ToString()!);
				var counterSignature = HexToBytes(attribute.ConstructorArguments[1].Value!.ToString()!);
				Assert.Equal(signatureKey.PublicKey, publicKeyInAttribute);
				Assert.True(StrongNameVerifier.IsValidCounterSignature(identityKey.PublicKey, publicKeyInAttribute, counterSignature));
				// Fixed in 0e863900: the counter signature can be created if the identity key's hash algorithm
				// has no name (SHA-1 is used, like for the file's signature)
				Assert.Equal(counterSignature, StrongNameKey.CreateCounterSignature(identityPublicKey, identityKey, signaturePublicKey));
			}
			// The file is signed with the new key, not with the identity key
			Assert.True(StrongNameVerifier.IsValid(signed, signatureKey.PublicKey));
			Assert.False(StrongNameVerifier.IsValid(signed));
		}

		// An assembly that already has the attribute (it was signed with a migrated key before) gets one attribute
		// with the new key, not a second one
		[Fact]
		public void SigningAgainWithAnotherMigratedKeyReplacesTheAttribute() {
			var identityKey = new StrongNameKey(keyPair);
			var identityPublicKey = new StrongNamePublicKey(identityKey.PublicKey);

			byte[] Sign(byte[] image, StrongNameKey signatureKey) {
				using var module = ModuleDefMD.Load(image);
				var options = new ModuleWriterOptions(module);
				options.InitializeEnhancedStrongNameSigning(module, signatureKey, new StrongNamePublicKey(signatureKey.PublicKey), identityKey, identityPublicKey);
				var stream = new MemoryStream();
				module.Write(stream, options);
				return stream.ToArray();
			}
			var firstKey = new StrongNameKey(CreateKeyPair(2048)).WithHashAlgorithm(AssemblyHashAlgorithm.SHA_256);
			var secondKey = new StrongNameKey(CreateKeyPair(2048)).WithHashAlgorithm(AssemblyHashAlgorithm.SHA_256);

			var signedTwice = Sign(Sign(CSharpCompiler.Compile(Source).Image, firstKey), secondKey);

			using (var module = ModuleDefMD.Load(signedTwice)) {
				var attribute = Assert.Single(module.Assembly!.CustomAttributes, a => a.TypeFullName == "System.Reflection.AssemblySignatureKeyAttribute");
				Assert.Equal(secondKey.PublicKey, HexToBytes(attribute.ConstructorArguments[0].Value!.ToString()!));
				Assert.Empty(attribute.NamedArguments);
				Assert.Equal(identityKey.PublicKey, module.Assembly.PublicKey.Data);
			}
			Assert.True(StrongNameVerifier.IsValid(signedTwice, secondKey.PublicKey));
			Assert.False(StrongNameVerifier.IsValid(signedTwice, firstKey.PublicKey));
		}

		// Fixed in 0e863900: a hash algorithm that has no name (eg. None) threw
		[Fact]
		public void CounterSignatureUsesSha1IfTheHashAlgorithmHasNoName() {
			var identityKey = new StrongNameKey(keyPair);
			var signaturePublicKey = new StrongNamePublicKey(new StrongNameKey(CreateKeyPair()).PublicKey);
			var sha1Identity = new StrongNamePublicKey(identityKey.PublicKey);
			var unnamedIdentity = new StrongNamePublicKey(sha1Identity.Modulus, sha1Identity.PublicExponent, AssemblyHashAlgorithm.None);

			var counterSignature = StrongNameKey.CreateCounterSignature(unnamedIdentity, identityKey, signaturePublicKey);

			Assert.Equal(StrongNameKey.CreateCounterSignature(sha1Identity, identityKey, signaturePublicKey), counterSignature);
			Assert.True(StrongNameVerifier.IsValidCounterSignature(identityKey.PublicKey, signaturePublicKey.CreatePublicKey(), counterSignature));
		}
	}
}
