// dnlib: See LICENSE.txt for more info

namespace dnlib.DotNet {
	/// <summary>
	/// Resolves tokens. A class that implements this interface should also implement <see cref="ITokenResolver2"/>, but
	/// it's optional.
	/// </summary>
	public interface ITokenResolver {
		/// <summary>
		/// Resolves a token
		/// </summary>
		/// <param name="token">The metadata token</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>A <see cref="IMDTokenProvider"/> or <c>null</c> if <paramref name="token"/> is invalid</returns>
		IMDTokenProvider? ResolveToken(uint token, GenericParamContext gpContext);
	}

	/// <summary>
	/// Resolves tokens. This interface is optional: everything that uses an <see cref="ITokenResolver"/> also works
	/// without it, but can't read what the methods of this interface return.
	/// </summary>
	public interface ITokenResolver2 : ITokenResolver {
		/// <summary>
		/// Reads the signature of a row as the signature of a <c>calli</c> instruction: it's read as a method signature
		/// even if its calling convention isn't a method's.
		/// The token of a <c>calli</c> instruction is normally a StandAloneSig token, but the CLR also reads the signature
		/// of a TypeSpec, MethodDef or Field token. If this interface isn't implemented, the operand of such an
		/// instruction is <c>null</c>.
		/// </summary>
		/// <param name="token">A StandAloneSig, TypeSpec, MethodDef or Field token</param>
		/// <param name="gpContext">Generic parameter context</param>
		/// <returns>The signature or <c>null</c> if <paramref name="token"/> or the signature is invalid</returns>
		MethodSig? ReadCalliSig(uint token, GenericParamContext gpContext);
	}

	public static partial class Extensions {
		/// <summary>
		/// Resolves a token
		/// </summary>
		/// <param name="self">This</param>
		/// <param name="token">The metadata token</param>
		/// <returns>A <see cref="IMDTokenProvider"/> or <c>null</c> if <paramref name="token"/> is invalid</returns>
		public static IMDTokenProvider? ResolveToken(this ITokenResolver self, uint token) => self.ResolveToken(token, new GenericParamContext());
	}
}
