// dnlib: See LICENSE.txt for more info

using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.StrongNames {
	/// <summary>
	/// A <see cref="PublicKey"/> and a <see cref="PublicKeyToken"/> (the last 8 bytes of the SHA-1 hash of a key,
	/// reversed) are equal if their bytes are equal. <see cref="PublicKeyBase"/> has helpers that compare tokens,
	/// <see cref="AssemblyHash"/> creates the hashes.
	/// </summary>
	public class PublicKeyTests {
		const string KeyHex = "0024000004800000940000000602000000240000525341310004000001000100";

		[Fact]
		public void AKeyIsCreatedFromAHexString() {
			var key = new PublicKey(KeyHex);

			Assert.Equal(32, key.Data!.Length);
			Assert.Equal(0x24, key.Data[1]);
			Assert.Null(new PublicKey((string?)null).Data);
		}

		// A string that isn't hex digits is no key
		[Theory, InlineData("0g"), InlineData("g0"), InlineData("012")]
		public void AStringThatIsNotHexIsNoKey(string hex) {
			var key = new PublicKey(hex);

			Assert.Null(key.Data);
			Assert.Equal("null", key.ToString());
			Assert.False(key.Equals(new PublicKey(KeyHex)));
		}

		// The hash of null is null, and the token of no key has no bytes
		[Fact]
		public void HashOfNullIsNull() {
			Assert.Null(AssemblyHash.Hash(null, AssemblyHashAlgorithm.SHA1));
			Assert.Null(AssemblyHash.CreatePublicKeyToken(null).Data);
		}

		// The hash algorithms of an assembly: MD5, SHA-1 and SHA-2. Any other algorithm is SHA-1.
		[Theory]
		[InlineData(AssemblyHashAlgorithm.MD5, 16)]
		[InlineData(AssemblyHashAlgorithm.SHA1, 20)]
		[InlineData(AssemblyHashAlgorithm.SHA_256, 32)]
		[InlineData(AssemblyHashAlgorithm.SHA_384, 48)]
		[InlineData(AssemblyHashAlgorithm.SHA_512, 64)]
		[InlineData(AssemblyHashAlgorithm.MD4, 20)]
		public void HashHasTheSizeOfTheAlgorithmsHash(AssemblyHashAlgorithm algorithm, int expectedSize) {
			var data = new byte[] { 1, 2, 3 };
			var hash = AssemblyHash.Hash(data, algorithm);

			Assert.Equal(expectedSize, hash.Length);
			using (var hasher = new AssemblyHash(algorithm)) {
				hasher.Hash(data, 0, 1);
				hasher.Hash(data, 1, 2);
				Assert.Equal(hash, hasher.ComputeHash());
			}
		}

		[Fact]
		public void KeysWithTheSameBytesAreEqual() {
			var key = new PublicKey(KeyHex);
			var same = new PublicKey(KeyHex);
			var other = new PublicKey("0024");

			Assert.True(key.Equals(key));
			Assert.True(key.Equals(same));
			Assert.Equal(key.GetHashCode(), same.GetHashCode());
			Assert.False(key.Equals(other));
			Assert.False(key.Equals(new PublicKeyToken(KeyHex)));
			Assert.False(key.Equals(null));
		}

		[Fact]
		public void TokensWithTheSameBytesAreEqual() {
			var token = new PublicKeyToken("b77a5c561934e089");
			var same = new PublicKeyToken("B77A5C561934E089");

			Assert.True(token.Equals(token));
			Assert.True(token.Equals(same));
			Assert.Equal(token.GetHashCode(), same.GetHashCode());
			Assert.False(token.Equals(new PublicKeyToken("b03f5f7f11d50a3a")));
			Assert.False(token.Equals((object?)null));
		}

		// A key is compared by its token
		[Fact]
		public void TokensOfKeysAreCompared() {
			var key = new PublicKey(KeyHex);
			var token = key.Token;

			Assert.True(PublicKeyBase.TokenEquals(key, token));
			Assert.True(PublicKeyBase.TokenEquals(token, new PublicKeyToken(token!.Data)));
			Assert.False(PublicKeyBase.TokenEquals(token, new PublicKeyToken("b77a5c561934e089")));
			Assert.True(PublicKeyBase.TokenEquals((PublicKeyToken?)null, null));
			Assert.False(PublicKeyBase.TokenEquals(token, null));
			Assert.Equal(PublicKeyBase.GetHashCode(token), PublicKeyBase.GetHashCodeToken(key));
			Assert.Equal(0, PublicKeyBase.GetHashCode((PublicKeyToken?)null));
			Assert.Same(key.Data, PublicKeyBase.GetRawData(key));
			Assert.Null(PublicKeyBase.GetRawData(null));
		}
	}
}
