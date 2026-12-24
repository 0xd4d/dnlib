// dnlib: See LICENSE.txt for more info

using System;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// A <see cref="StandAloneSig"/> that the test creates: its collections, and the properties that write
	/// one kind of signature
	/// </summary>
	public class StandAloneSigStateTests {
		static readonly ModuleDef module = new ModuleDefUser("Module.dll");

		// Found by mutation testing: a new StandAloneSig has no custom attributes and no custom debug infos
		[Fact]
		public void HasPropertiesTellIfTheCollectionsAreEmpty() {
			var standAloneSig = new StandAloneSigUser();

			Assert.False(standAloneSig.HasCustomAttributes);
			Assert.False(standAloneSig.HasCustomDebugInfos);

			standAloneSig.CustomAttributes.Add(new CustomAttribute(new MethodDefUser(".ctor")));
			standAloneSig.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(Guid.Empty, new byte[0]));

			Assert.True(standAloneSig.HasCustomAttributes);
			Assert.True(standAloneSig.HasCustomDebugInfos);
		}

		// Found by mutation testing: MethodSig and LocalSig replace a signature of any kind (also none) when
		// a signature is written
		[Fact]
		public void WritingAMethodSigOrALocalSigReplacesTheOtherKind() {
			var methodSig = MethodSig.CreateStatic(module.CorLibTypes.Void);
			var localSig = new LocalSig(module.CorLibTypes.Int32);

			var standAloneSig = new StandAloneSigUser(localSig);
			standAloneSig.MethodSig = methodSig;
			Assert.Same(methodSig, standAloneSig.Signature);
			Assert.Same(methodSig, standAloneSig.MethodSig);
			Assert.Null(standAloneSig.LocalSig);

			standAloneSig.LocalSig = localSig;
			Assert.Same(localSig, standAloneSig.Signature);
			Assert.Same(localSig, standAloneSig.LocalSig);
			Assert.Null(standAloneSig.MethodSig);

			standAloneSig = new StandAloneSigUser();
			standAloneSig.MethodSig = methodSig;
			Assert.Same(methodSig, standAloneSig.Signature);

			standAloneSig = new StandAloneSigUser();
			standAloneSig.LocalSig = localSig;
			Assert.Same(localSig, standAloneSig.Signature);
		}

		// Writing null only removes a signature of the property's kind
		[Fact]
		public void WritingNullOnlyRemovesTheSameKindOfSignature() {
			var methodSig = MethodSig.CreateStatic(module.CorLibTypes.Void);
			var localSig = new LocalSig(module.CorLibTypes.Int32);

			var standAloneSig = new StandAloneSigUser(localSig);
			standAloneSig.MethodSig = null;
			Assert.Same(localSig, standAloneSig.Signature);
			standAloneSig.LocalSig = null;
			Assert.NotSame(localSig, standAloneSig.Signature);
			Assert.True(standAloneSig.Signature.IsInvalid);

			standAloneSig = new StandAloneSigUser(methodSig);
			standAloneSig.LocalSig = null;
			Assert.Same(methodSig, standAloneSig.Signature);
			standAloneSig.MethodSig = null;
			Assert.True(standAloneSig.Signature.IsInvalid);
		}

		// Found by mutation testing: the exception says which signatures are allowed
		[Fact]
		public void WritingAnotherKindOfSignatureThrows() {
			var localSig = new LocalSig(module.CorLibTypes.Int32);
			var standAloneSig = new StandAloneSigUser(localSig);

			var exception = Assert.Throws<ArgumentException>(() => standAloneSig.Signature = PropertySig.CreateStatic(module.CorLibTypes.Int32));

			Assert.StartsWith("The signature of a StandAloneSig must be a LocalSig, a MethodSig or a FieldSig", exception.Message, StringComparison.Ordinal);
			Assert.Equal("value", exception.ParamName);
			Assert.Same(localSig, standAloneSig.Signature);
		}
	}
}
