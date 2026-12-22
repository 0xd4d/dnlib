// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// Small members of <see cref="MemberRef"/> that no other test checked: the <c>Has*</c> properties, the
	/// calling convention, replacing a field signature with a method signature, and the messages of its exceptions.
	/// </summary>
	public class MemberRefSmallApiTests {
		static TypeSig Int32 => new CorLibTypeSig(new TypeRefUser(null, "System", "Int32"), ElementType.I4);

		// Found by mutation testing: a new reference has no custom attributes and no custom debug infos, it has them
		// when one was added
		[Fact]
		public void HasPropertiesFollowTheLists() {
			var memberRef = new MemberRefUser(null, "Field", new FieldSig(Int32));
			Assert.False(memberRef.HasCustomAttributes);
			Assert.False(memberRef.HasCustomDebugInfos);

			memberRef.CustomAttributes.Add(new CustomAttribute(null));
			memberRef.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(Guid.NewGuid(), new byte[] { 1 }));

			Assert.True(memberRef.HasCustomAttributes);
			Assert.True(memberRef.HasCustomDebugInfos);
		}

		// Found by mutation testing: MethodSig replaces a field signature (only null is ignored then)
		[Fact]
		public void MethodSigReplacesAFieldSig() {
			var memberRef = new MemberRefUser(null, "Member", new FieldSig(Int32));
			var methodSig = MethodSig.CreateStatic(Int32);

			memberRef.MethodSig = null;
			Assert.True(memberRef.IsFieldRef);

			memberRef.MethodSig = methodSig;

			Assert.Same(methodSig, memberRef.MethodSig);
			Assert.Same(methodSig, memberRef.Signature);
			Assert.True(memberRef.IsMethodRef);
			Assert.False(memberRef.IsFieldRef);
		}

		// Found by mutation testing: the calling convention of a method reference is the one of its signature,
		// without the flags (HasThis, ExplicitThis, Generic)
		[Fact]
		public void CallingConventionIsTheOneOfTheMethodSigWithoutFlags() {
			var methodSig = new MethodSig(CallingConvention.VarArg | CallingConvention.HasThis, 0, Int32);
			Assert.Equal(CallingConvention.VarArg, new MemberRefUser(null, "Method", methodSig).CallingConvention);
			Assert.Equal(CallingConvention.Default, new MemberRefUser(null, "Field", new FieldSig(Int32)).CallingConvention);
		}

		// Found by mutation testing: the exception says what is wrong
		[Fact]
		public void SignatureThatIsNotAMethodOrFieldSigIsRejectedWithAMessage() {
			var memberRef = new MemberRefUser(null, "Member", new FieldSig(Int32));

			var exception = Assert.Throws<ArgumentException>(() => memberRef.Signature = new LocalSig());

			Assert.Contains("The signature of a MemberRef must be a MethodSig or a FieldSig", exception.Message, StringComparison.Ordinal);
			Assert.True(memberRef.IsFieldRef);
		}

		// Found by mutation testing: the exception has the name of the member that wasn't found
		[Fact]
		public void ResolveOrThrowSaysWhichMemberWasNotFound() {
			var module = new ModuleDefUser("Test.dll");
			var parent = new TypeRefUser(module, "Ns", "Missing", new AssemblyRefUser("MissingAssembly", new Version(1, 2, 3, 4)));
			var memberRef = new MemberRefUser(module, "Method", MethodSig.CreateStatic(module.CorLibTypes.Void), parent);

			var exception = Assert.Throws<MemberRefResolveException>(() => memberRef.ResolveOrThrow());

			Assert.Contains("Could not resolve method/field: System.Void Ns.Missing::Method() (MissingAssembly, Version=1.2.3.4", exception.Message, StringComparison.Ordinal);
		}
	}
}
