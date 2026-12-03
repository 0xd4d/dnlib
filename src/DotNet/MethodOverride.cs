// dnlib: See LICENSE.txt for more info

using System.Diagnostics.CodeAnalysis;

namespace dnlib.DotNet {
	/// <summary>
	/// Describes which method some method implements
	/// </summary>
	public struct MethodOverride {
		// null if there's no method: the properties then return the invalid method reference. It's never stored,
		// so two instances without a method are equal.
		IMethodDefOrRef? methodBody;
		IMethodDefOrRef? methodDeclaration;

		/// <summary>
		/// The method body. Usually a <see cref="MethodDef"/> but could be a <see cref="MemberRef"/>.
		/// It's never <c>null</c>, it's the invalid method reference
		/// (see <see cref="Extensions.IsInvalid(ICodedToken?)"/>) if it couldn't be read, if it was set to
		/// <c>null</c> or if it was never set.
		/// </summary>
		[AllowNull]
		public IMethodDefOrRef MethodBody {
			readonly get => InvalidMethodDefOrRef.IfNull(methodBody);
			set => methodBody = value is InvalidMethodDefOrRef ? null : value;
		}

		/// <summary>
		/// The method <see cref="MethodBody"/> implements.
		/// It's never <c>null</c>, it's the invalid method reference
		/// (see <see cref="Extensions.IsInvalid(ICodedToken?)"/>) if it couldn't be read, if it was set to
		/// <c>null</c> or if it was never set.
		/// </summary>
		[AllowNull]
		public IMethodDefOrRef MethodDeclaration {
			readonly get => InvalidMethodDefOrRef.IfNull(methodDeclaration);
			set => methodDeclaration = value is InvalidMethodDefOrRef ? null : value;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="methodBody">Method body, <c>null</c> is the invalid method reference</param>
		/// <param name="methodDeclaration">The method <paramref name="methodBody"/> implements, <c>null</c> is
		/// the invalid method reference</param>
		public MethodOverride(IMethodDefOrRef? methodBody, IMethodDefOrRef? methodDeclaration) {
			this.methodBody = methodBody is InvalidMethodDefOrRef ? null : methodBody;
			this.methodDeclaration = methodDeclaration is InvalidMethodDefOrRef ? null : methodDeclaration;
		}
	}
}
