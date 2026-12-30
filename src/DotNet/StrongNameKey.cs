// dnlib: See LICENSE.txt for more info

using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using dnlib.IO;

namespace dnlib.DotNet {
	/// <summary>
	/// Thrown if the strong name key or public key is invalid
	/// </summary>
	public class InvalidKeyException : Exception {
		/// <summary>
		/// Default constructor
		/// </summary>
		public InvalidKeyException() {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="message">Error message</param>
		public InvalidKeyException(string message)
			: base(message) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="message">Error message</param>
		/// <param name="innerException">Other exception</param>
		public InvalidKeyException(string message, Exception? innerException)
			: base(message, innerException) {
		}
	}

	/// <summary>
	/// Type of signature algorithm. See WinCrypt.h in the Windows SDK
	/// </summary>
	public enum SignatureAlgorithm : uint {
		/// <summary>
		/// RSA signature algorithm
		/// </summary>
		CALG_RSA_SIGN = 0x00002400,

		/// <summary>
		/// RSA key exchange algorithm. .NET's <c>RSACryptoServiceProvider.ExportCspBlob()</c> writes it, and the C# compiler
		/// accepts it in a strong name key.
		/// </summary>
		CALG_RSA_KEYX = 0x0000A400,
	}

	static class StrongNameUtils {
		public static bool IsRSA(SignatureAlgorithm algorithm) => algorithm is SignatureAlgorithm.CALG_RSA_SIGN or SignatureAlgorithm.CALG_RSA_KEYX;

		public static byte[] ReadBytesReverse(this BinaryReader reader, int len) {
			// ReadBytes() allocates len bytes before reading so check it first (eg. a corrupt bit length)
			var stream = reader.BaseStream;
			if (len < 0 || (stream.CanSeek && len > stream.Length - stream.Position))
				throw new InvalidKeyException("Can't read more bytes");
			var data = reader.ReadBytes(len);
			if (data.Length != len)
				throw new InvalidKeyException("Can't read more bytes");
			Array.Reverse(data);
			return data;
		}

		public static void WriteReverse(this BinaryWriter writer, byte[] data) {
			var d = (byte[])data.Clone();
			Array.Reverse(d);
			writer.Write(d);
		}

		// It's always 4 bytes in a key blob, but it's usually 3 bytes in RSAParameters (01 00 01)
		public static void WritePublicExponent(this BinaryWriter writer, byte[] publicExponent) {
			uint value = 0;
			foreach (var b in publicExponent) {
				if (value > 0x00FFFFFF)
					throw new InvalidKeyException("The public exponent doesn't fit in 4 bytes");
				value = (value << 8) | b;
			}
			writer.Write(value);
		}
	}

	/// <summary>
	/// A public key
	/// </summary>
	public sealed class StrongNamePublicKey {
		const uint RSA1_SIG = 0x31415352;
		// PUBLICKEYSTRUC: bType = 6, bVersion = 2, reserved = 0
		const uint PUBLIC_KEY_HEADER = 0x00000206;

		// The algorithm of the key (aiKeyAlg) if it was read from a public key, else 0. It's part of the public key and its token.
		readonly SignatureAlgorithm keyAlgorithm;

		/// <summary>
		/// Gets/sets the signature algorithm
		/// </summary>
		public SignatureAlgorithm SignatureAlgorithm { get; }

		/// <summary>
		/// Gets/sets the hash algorithm
		/// </summary>
		public AssemblyHashAlgorithm HashAlgorithm { get; }

		/// <summary>
		/// Gets/sets the modulus
		/// </summary>
		public byte[] Modulus { get; }

		/// <summary>
		/// Gets/sets the public exponent
		/// </summary>
		public byte[] PublicExponent { get; }

		/// <summary>
		/// Default constructor. <see cref="Modulus"/> and <see cref="PublicExponent"/> are empty arrays.
		/// </summary>
		public StrongNamePublicKey() {
			Modulus = Array2.Empty<byte>();
			PublicExponent = Array2.Empty<byte>();
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="modulus">Modulus</param>
		/// <param name="publicExponent">Public exponent</param>
		public StrongNamePublicKey(byte[] modulus, byte[] publicExponent)
			: this(modulus, publicExponent, AssemblyHashAlgorithm.SHA1, SignatureAlgorithm.CALG_RSA_SIGN) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="modulus">Modulus</param>
		/// <param name="publicExponent">Public exponent</param>
		/// <param name="hashAlgorithm">Hash algorithm</param>
		public StrongNamePublicKey(byte[] modulus, byte[] publicExponent, AssemblyHashAlgorithm hashAlgorithm)
			: this(modulus, publicExponent, hashAlgorithm, SignatureAlgorithm.CALG_RSA_SIGN) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="modulus">Modulus</param>
		/// <param name="publicExponent">Public exponent</param>
		/// <param name="hashAlgorithm">Hash algorithm</param>
		/// <param name="signatureAlgorithm">Signature algorithm</param>
		public StrongNamePublicKey(byte[] modulus, byte[] publicExponent, AssemblyHashAlgorithm hashAlgorithm, SignatureAlgorithm signatureAlgorithm) {
			SignatureAlgorithm = signatureAlgorithm;
			HashAlgorithm = hashAlgorithm;
			Modulus = modulus;
			PublicExponent = publicExponent;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="pk">Public key</param>
		/// <exception cref="ArgumentNullException"><paramref name="pk"/> has no data</exception>
		/// <exception cref="InvalidKeyException">Strong name key is invalid</exception>
		public StrongNamePublicKey(PublicKey pk)
			: this(pk.Data ?? throw new ArgumentNullException(nameof(pk), "The public key has no data")) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="pk">Public key data</param>
		/// <exception cref="InvalidKeyException">Strong name key is invalid</exception>
		public StrongNamePublicKey(byte[] pk) : this(new BinaryReader(new MemoryStream(pk))) { }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="filename">Public key file</param>
		/// <exception cref="InvalidKeyException">Strong name key is invalid</exception>
		public StrongNamePublicKey(string filename) : this(RegularFile.ReadAllBytes(filename)) { }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="stream">Public key stream</param>
		/// <exception cref="InvalidKeyException">Strong name key is invalid</exception>
		public StrongNamePublicKey(Stream stream) : this(new BinaryReader(stream)) { }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="reader">Public key reader</param>
		/// <exception cref="InvalidKeyException">Strong name key is invalid</exception>
		public StrongNamePublicKey(BinaryReader reader) {
			try {
				uint firstValue = reader.ReadUInt32();
				uint secondValue = reader.ReadUInt32();
				if (firstValue == PUBLIC_KEY_HEADER && StrongNameUtils.IsRSA((SignatureAlgorithm)secondValue)) {
					// There's no PublicKeyBlob, eg. it was created by RSACryptoServiceProvider.ExportCspBlob(false). Like the
					// C# compiler, use the default algorithms.
					SignatureAlgorithm = SignatureAlgorithm.CALG_RSA_SIGN;
					HashAlgorithm = AssemblyHashAlgorithm.SHA1;
					keyAlgorithm = (SignatureAlgorithm)secondValue;
				}
				else {
					// Read PublicKeyBlob
					SignatureAlgorithm = (SignatureAlgorithm)firstValue;
					HashAlgorithm = (AssemblyHashAlgorithm)secondValue;
					/*int pkLen = */
					reader.ReadInt32();

					// Read PUBLICKEYSTRUC
					if (reader.ReadByte() != 6)
						throw new InvalidKeyException("Not a public key");
					if (reader.ReadByte() != 2)
						throw new InvalidKeyException("Invalid version");
					reader.ReadUInt16();    // reserved
					keyAlgorithm = (SignatureAlgorithm)reader.ReadUInt32();
					if (!StrongNameUtils.IsRSA(keyAlgorithm))
						throw new InvalidKeyException("Not RSA sign");
				}

				// Read RSAPUBKEY
				if (reader.ReadUInt32() != RSA1_SIG)    // magic = RSA1
					throw new InvalidKeyException("Invalid RSA1 magic");
				uint bitLength = reader.ReadUInt32();
				PublicExponent = reader.ReadBytesReverse(4);

				Modulus = reader.ReadBytesReverse((int)(bitLength / 8));
			}
			catch (IOException ex) {
				throw new InvalidKeyException("Invalid public key", ex);
			}
		}

		/// <summary>
		/// Creates a public key blob
		/// </summary>
		public byte[] CreatePublicKey() {
			// If it was read from a public key, the same bytes are created
			if (keyAlgorithm == 0 && SignatureAlgorithm != SignatureAlgorithm.CALG_RSA_SIGN)
				throw new ArgumentException("Signature algorithm must be RSA");
			return CreatePublicKey(SignatureAlgorithm, HashAlgorithm, keyAlgorithm == 0 ? SignatureAlgorithm : keyAlgorithm, Modulus, PublicExponent);
		}

		internal static byte[] CreatePublicKey(SignatureAlgorithm sigAlg, AssemblyHashAlgorithm hashAlg, SignatureAlgorithm keyAlg, byte[] modulus, byte[] publicExponent) {
			var outStream = new MemoryStream();
			var writer = new BinaryWriter(outStream);
			writer.Write((uint)sigAlg);     // SigAlgID
			writer.Write((uint)hashAlg);    // HashAlgID
			writer.Write(0x14 + modulus.Length);// cbPublicKey
			writer.Write((byte)6);          // bType (public key)
			writer.Write((byte)2);          // bVersion
			writer.Write((ushort)0);        // reserved
			writer.Write((uint)keyAlg);     // aiKeyAlg
			writer.Write(RSA1_SIG);         // magic (RSA1)
			writer.Write((uint)modulus.Length * 8);   // bitlen
			writer.WritePublicExponent(publicExponent);// pubexp
			writer.WriteReverse(modulus);   // modulus
			return outStream.ToArray();
		}

		/// <inheritdoc/>
		public override string ToString() => Utils.ToHex(CreatePublicKey(), false);
	}

	/// <summary>
	/// Stores a strong name key pair
	/// </summary>
	public sealed class StrongNameKey {
		const uint RSA2_SIG = 0x32415352;

		/// <summary>
		/// Gets the public key
		/// </summary>
		public byte[] PublicKey {
			get {
				if (field is null)
					Interlocked.CompareExchange(ref field, CreatePublicKey(), null);
				return field;
			}
		}

		/// <summary>
		/// Gets the strong name signature size in bytes
		/// </summary>
		public int SignatureSize => Modulus.Length;

		/// <summary>
		/// Gets the public key hash algorithm. It's usually <see cref="AssemblyHashAlgorithm.SHA1"/>
		/// </summary>
		public AssemblyHashAlgorithm HashAlgorithm { get; }

		/// <summary>
		/// Gets the public exponent
		/// </summary>
		public byte[] PublicExponent { get; }

		/// <summary>
		/// Gets the modulus
		/// </summary>
		public byte[] Modulus { get; }

		/// <summary>
		/// Gets prime1
		/// </summary>
		public byte[] Prime1 { get; }

		/// <summary>
		/// Gets prime2
		/// </summary>
		public byte[] Prime2 { get; }

		/// <summary>
		/// Gets exponent1
		/// </summary>
		public byte[] Exponent1 { get; }

		/// <summary>
		/// Gets exponent2
		/// </summary>
		public byte[] Exponent2 { get; }

		/// <summary>
		/// Gets the coefficient
		/// </summary>
		public byte[] Coefficient { get; }

		/// <summary>
		/// Gets the private exponent
		/// </summary>
		public byte[] PrivateExponent { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="keyData">Strong name key data</param>
		/// <exception cref="InvalidKeyException">Strong name key is invalid</exception>
		public StrongNameKey(byte[] keyData) : this(new BinaryReader(new MemoryStream(keyData))) { }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="filename">Strong name key file</param>
		/// <exception cref="InvalidKeyException">Strong name key is invalid</exception>
		public StrongNameKey(string filename) : this(RegularFile.ReadAllBytes(filename)) { }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="stream">Strong name key stream</param>
		/// <exception cref="InvalidKeyException">Strong name key is invalid</exception>
		public StrongNameKey(Stream stream) : this(new BinaryReader(stream)) { }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="reader">Strong name key reader</param>
		/// <exception cref="InvalidKeyException">Strong name key is invalid</exception>
		public StrongNameKey(BinaryReader reader) {
			/*
			 * Links:
			 *	https://msdn.microsoft.com/en-us/library/cc250013%28v=prot.20%29.aspx
			 *	https://docs.microsoft.com/en-us/windows/desktop/SecCrypto/rsa-schannel-key-blobs
			 *
			 *	struct PublicKeyBlob {
			 *	  unsigned int SigAlgID;	// sig algorithm used to create the sig (00002400 = CALG_RSA_SIGN)
			 *	  unsigned int HashAlgID;	// hash alg used to create the sig (usually 00008004 = CALG_SHA1)
			 *	  ULONG        cbPublicKey;	// Size of the data that follows
			 *	  // the rest is here
			 *	}
			 *
			 *	typedef struct _PUBLICKEYSTRUC {
			 *	  BYTE   bType;
			 *	  BYTE   bVersion;
			 *	  WORD   reserved;
			 *	  ALG_ID aiKeyAlg;
			 *	} BLOBHEADER, PUBLICKEYSTRUC;
			 *
			 *	typedef struct _RSAPUBKEY {
			 *	  DWORD magic;
			 *	  DWORD bitlen;
			 *	  DWORD pubexp;
			 *	} RSAPUBKEY;
			 *
			 * Format of public key
			 *	PublicKeyBlob
			 *	PUBLICKEYSTRUC	publickeystruc;
			 *	RSAPUBKEY		rsapubkey;
			 *	BYTE			modulus[rsapubkey.bitlen/8]
			 *
			 * Format of public/private key pair
			 *	PUBLICKEYSTRUC	publickeystruc;
			 *	RSAPUBKEY		rsapubkey;
			 *	BYTE			modulus[rsapubkey.bitlen/8];
			 *	BYTE			prime1[(rsapubkey.bitlen/8+1)/2];		// aka P
			 *	BYTE			prime2[(rsapubkey.bitlen/8+1)/2];		// aka Q
			 *	BYTE			exponent1[(rsapubkey.bitlen/8+1)/2];		// aka DP
			 *	BYTE			exponent2[(rsapubkey.bitlen/8+1)/2];		// aka DQ
			 *	BYTE			coefficient[(rsapubkey.bitlen/8+1)/2];	// aka IQ
			 *	BYTE			privateExponent[rsapubkey.bitlen/8];// aka D
			 */

			try {
				PublicKey = null;

				// Read PUBLICKEYSTRUC
				if (reader.ReadByte() != 7)
					throw new InvalidKeyException("Not a public/private key pair");
				if (reader.ReadByte() != 2)
					throw new InvalidKeyException("Invalid version");
				reader.ReadUInt16();    // reserved
				if (!StrongNameUtils.IsRSA((SignatureAlgorithm)reader.ReadUInt32()))
					throw new InvalidKeyException("Not RSA sign");

				// Read RSAPUBKEY
				if (reader.ReadUInt32() != RSA2_SIG)    // magic = RSA2
					throw new InvalidKeyException("Invalid RSA2 magic");
				uint bitLength = reader.ReadUInt32();
				PublicExponent = reader.ReadBytesReverse(4);

				int len8 = (int)(bitLength / 8);
				// The modulus can have an odd number of bytes, eg. 1032 bits
				int len16 = (len8 + 1) / 2;

				// Read the rest
				Modulus = reader.ReadBytesReverse(len8);
				Prime1 = reader.ReadBytesReverse(len16);
				Prime2 = reader.ReadBytesReverse(len16);
				Exponent1 = reader.ReadBytesReverse(len16);
				Exponent2 = reader.ReadBytesReverse(len16);
				Coefficient = reader.ReadBytesReverse(len16);
				PrivateExponent = reader.ReadBytesReverse(len8);
			}
			catch (IOException ex) {
				throw new InvalidKeyException("Couldn't read strong name key", ex);
			}
		}

		StrongNameKey(AssemblyHashAlgorithm hashAlg, byte[] publicExponent, byte[] modulus, byte[] prime1, byte[] prime2, byte[] exponent1, byte[] exponent2, byte[] coefficient, byte[] privateExponent) {
			HashAlgorithm = hashAlg;
			PublicExponent = publicExponent;
			Modulus = modulus;
			Prime1 = prime1;
			Prime2 = prime2;
			Exponent1 = exponent1;
			Exponent2 = exponent2;
			Coefficient = coefficient;
			PrivateExponent = privateExponent;
		}

		/// <summary>
		/// Creates a strong name key with a new hash algorithm
		/// </summary>
		/// <param name="hashAlgorithm">Algorithm</param>
		/// <returns></returns>
		public StrongNameKey WithHashAlgorithm(AssemblyHashAlgorithm hashAlgorithm) {
			if (HashAlgorithm == hashAlgorithm)
				return this;
			return new StrongNameKey(hashAlgorithm, PublicExponent, Modulus, Prime1, Prime2, Exponent1, Exponent2, Coefficient, PrivateExponent);
		}

		byte[] CreatePublicKey() {
			var halg = HashAlgorithm == 0 ? AssemblyHashAlgorithm.SHA1 : HashAlgorithm;
			return StrongNamePublicKey.CreatePublicKey(SignatureAlgorithm.CALG_RSA_SIGN, halg, SignatureAlgorithm.CALG_RSA_SIGN, Modulus, PublicExponent);
		}

		/// <summary>
		/// Creates an <see cref="RSA"/> instance
		/// </summary>
		public RSA CreateRSA() {
			RSAParameters rsaParams;
			rsaParams = new RSAParameters {
				Exponent = PublicExponent,
				Modulus = Modulus,
				P = Prime1,
				Q = Prime2,
				DP = Exponent1,
				DQ = Exponent2,
				InverseQ = Coefficient,
				D = PrivateExponent,
			};
			var rsa = RSA.Create();
			try {
				rsa.ImportParameters(rsaParams);
				return rsa;
			}
			catch {
				((IDisposable)rsa).Dispose();
				throw;
			}
		}

		/// <summary>
		/// Creates a strong name blob
		/// </summary>
		public byte[] CreateStrongName() {
			var outStream = new MemoryStream();
			var writer = new BinaryWriter(outStream);
			writer.Write((byte)7);          // bType (public/private key)
			writer.Write((byte)2);          // bVersion
			writer.Write((ushort)0);        // reserved
			writer.Write((uint)SignatureAlgorithm.CALG_RSA_SIGN);   // aiKeyAlg
			writer.Write(RSA2_SIG);         // magic (RSA2)
			writer.Write((uint)Modulus.Length * 8);   // bitlen
			writer.WritePublicExponent(PublicExponent);
			writer.WriteReverse(Modulus);
			writer.WriteReverse(Prime1);
			writer.WriteReverse(Prime2);
			writer.WriteReverse(Exponent1);
			writer.WriteReverse(Exponent2);
			writer.WriteReverse(Coefficient);
			writer.WriteReverse(PrivateExponent);
			return outStream.ToArray();
		}

		/// <summary>
		/// Creates a counter signature, just like
		/// <c>sn -a IdentityPubKey.snk IdentityKey.snk SignaturePubKey.snk</c> can do.
		/// The public key <c>sn</c> prints is <paramref name="signaturePubKey"/>'s value.
		/// </summary>
		/// <param name="identityPubKey">Identity public key</param>
		/// <param name="identityKey">Identity strong name key pair</param>
		/// <param name="signaturePubKey">Signature public key</param>
		/// <returns>The counter signature as a hex string</returns>
		public static string CreateCounterSignatureAsString(StrongNamePublicKey identityPubKey, StrongNameKey identityKey, StrongNamePublicKey signaturePubKey) {
			var counterSignature = CreateCounterSignature(identityPubKey, identityKey, signaturePubKey);
			return Utils.ToHex(counterSignature, false);
		}

		/// <summary>
		/// Creates a counter signature, just like
		/// <c>sn -a IdentityPubKey.snk IdentityKey.snk SignaturePubKey.snk</c> can do.
		/// The public key <c>sn</c> prints is <paramref name="signaturePubKey"/>'s value.
		/// </summary>
		/// <param name="identityPubKey">Identity public key</param>
		/// <param name="identityKey">Identity strong name key pair</param>
		/// <param name="signaturePubKey">Signature public key</param>
		/// <returns>The counter signature</returns>
		public static byte[] CreateCounterSignature(StrongNamePublicKey identityPubKey, StrongNameKey identityKey, StrongNamePublicKey signaturePubKey) {
			var hash = AssemblyHash.Hash(signaturePubKey.CreatePublicKey(), identityPubKey.HashAlgorithm);
			using var rsa = identityKey.CreateRSA();
			var rsaFmt = new RSAPKCS1SignatureFormatter(rsa);
			string hashName = identityPubKey.HashAlgorithm.GetName() ?? "SHA1";
			rsaFmt.SetHashAlgorithm(hashName);
			var snSig = rsaFmt.CreateSignature(hash);
			Array.Reverse(snSig);
			return snSig;
		}
	}
}
