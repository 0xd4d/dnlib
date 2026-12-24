// dnlib: See LICENSE.txt for more info

using System;
using System.Threading;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The values of a <see cref="MethodDef"/> that are read when they're first used (<see cref="MethodDef.ImplMap"/>,
	/// the semantics attributes, the collections) and the properties that are calculated from the signature
	/// and from the collections. The methods are created by the test or are a subclass of <see cref="MethodDef"/>:
	/// no file is read.
	/// </summary>
	public class MethodDefStateTests {
		// A method that gets its values the way a reader does: from the Get*_NoLock() and Initialize*() methods
		sealed class LazyMethodDef : MethodDef {
			public int GetImplMapCalls;
			public CustomAttribute? AttributeToRead;

			protected override ImplMap? GetImplMap_NoLock() {
				GetImplMapCalls++;
				return new ImplMapUser(null, "read", 0);
			}

			protected override void InitializeCustomAttributes() {
				var collection = new CustomAttributeCollection();
				if (AttributeToRead is not null)
					collection.Add(AttributeToRead);
				Interlocked.CompareExchange(ref customAttributes, collection, null);
			}

			public void CallResetImplMap() => ResetImplMap();
			public bool SemanticsAttributesAreInitialized => (semAttrs & SEMATTRS_INITD) != 0;
		}

		static readonly ModuleDef module = new ModuleDefUser("Module.dll");

		static MethodDefUser Create(MethodSig sig) => new MethodDefUser("Method", sig);

		// Found by mutation testing: an ImplMap that was written is the one that's read, it's not replaced by the
		// (missing) one of GetImplMap_NoLock(), and HasImplMap is true if there is one
		[Fact]
		public void TheImplMapThatWasSetIsKept() {
			var method = new MethodDefUser("Method");
			Assert.Null(method.ImplMap);
			Assert.False(method.HasImplMap);

			var implMap = new ImplMapUser(null, "function", 0);
			method.ImplMap = implMap;

			Assert.Same(implMap, method.ImplMap);
			Assert.True(method.HasImplMap);

			// The same for a method that hasn't read its ImplMap yet
			var lazyMethod = new LazyMethodDef();
			lazyMethod.ImplMap = implMap;
			Assert.Same(implMap, lazyMethod.ImplMap);
			Assert.Equal(0, lazyMethod.GetImplMapCalls);
		}

		// Found by mutation testing: the ImplMap is read once, and ResetImplMap() makes the next use read it again
		[Fact]
		public void TheImplMapIsReadOnceAndAgainAfterAReset() {
			var method = new LazyMethodDef();

			var implMap = method.ImplMap;
			Assert.NotNull(implMap);
			Assert.Same(implMap, method.ImplMap);
			Assert.True(method.HasImplMap);
			Assert.Equal(1, method.GetImplMapCalls);

			var written = new ImplMapUser(null, "written", 0);
			method.ImplMap = written;
			method.CallResetImplMap();

			Assert.NotSame(written, method.ImplMap);
			Assert.Equal("read", method.ImplMap!.Name);
			Assert.Equal(2, method.GetImplMapCalls);
		}

		// Found by mutation testing: a method of a subclass that doesn't read semantics attributes has none, and
		// that's remembered (the flag is set in the field that a subclass can see)
		[Fact]
		public void TheSemanticsAttributesOfASubclassAreInitializedOnce() {
			var method = new LazyMethodDef();
			Assert.False(method.SemanticsAttributesAreInitialized);

			Assert.Equal(MethodSemanticsAttributes.None, method.SemanticsAttributes);

			Assert.True(method.SemanticsAttributesAreInitialized);
			Assert.False(method.IsGetter);
		}

		// Found by mutation testing: the Has*() properties of a method that has no collections yet are false, and
		// true once something was added
		[Fact]
		public void HasPropertiesTellIfTheCollectionsAreEmpty() {
			var method = new MethodDefUser("Method");

			Assert.False(method.HasCustomAttributes);
			Assert.False(method.HasCustomDebugInfos);
			Assert.False(method.HasDeclSecurities);
			Assert.False(method.HasParamDefs);

			// Another method: the collections above now exist, these Has*() properties are the first use
			method = new MethodDefUser("Method");
			method.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(Guid.Empty, new byte[0]));
			method.ParamDefs.Add(new ParamDefUser("arg", 1));
			Assert.True(method.HasCustomDebugInfos);
			Assert.True(method.HasParamDefs);
		}

		// Found by mutation testing: HasCustomAttributes creates the collection if there's none yet, and the
		// collection that a subclass creates can have attributes
		[Fact]
		public void HasCustomAttributesReadsTheCollectionOfASubclass() {
			var withAttribute = new LazyMethodDef { AttributeToRead = new CustomAttribute(new MethodDefUser(".ctor")) };
			var withoutAttribute = new LazyMethodDef();

			Assert.True(withAttribute.HasCustomAttributes);
			Assert.False(withoutAttribute.HasCustomAttributes);
			Assert.Same(withAttribute.AttributeToRead, Assert.Single(withAttribute.CustomAttributes));
		}

		// Found by mutation testing: writing the type that already is the declaring type does nothing, the method
		// isn't removed and added again at the end of the type's methods
		[Fact]
		public void SettingTheSameDeclaringTypeKeepsTheMethodInPlace() {
			var type = new TypeDefUser("Type");
			var first = new MethodDefUser("First");
			var second = new MethodDefUser("Second");
			type.Methods.Add(first);
			type.Methods.Add(second);

			first.DeclaringType = type;

			Assert.Equal(new MethodDef[] { first, second }, type.Methods);
			Assert.Same(type, first.DeclaringType);
		}

		// Found by mutation testing: these properties are parts of the method's signature
		[Fact]
		public void SignaturePropertiesComeFromTheMethodSig() {
			var staticMethod = Create(MethodSig.CreateStatic(module.CorLibTypes.Void));
			var instanceMethod = Create(MethodSig.CreateInstance(module.CorLibTypes.Void));
			var genericMethod = Create(MethodSig.CreateStaticGeneric(2, module.CorLibTypes.Void));
			var explicitThisVarArgMethod = Create(new MethodSig(CallingConvention.VarArg | CallingConvention.HasThis | CallingConvention.ExplicitThis, 0, module.CorLibTypes.Void));

			Assert.False(staticMethod.HasThis);
			Assert.True(instanceMethod.HasThis);
			Assert.True(explicitThisVarArgMethod.HasThis);

			Assert.False(staticMethod.ExplicitThis);
			Assert.False(instanceMethod.ExplicitThis);
			Assert.True(explicitThisVarArgMethod.ExplicitThis);

			// Only the kind of call, without the flags
			Assert.Equal(CallingConvention.Default, instanceMethod.CallingConvention);
			Assert.Equal(CallingConvention.VarArg, explicitThisVarArgMethod.CallingConvention);

			Assert.Equal(0, ((IGenericParameterProvider)staticMethod).NumberOfGenericParameters);
			Assert.Equal(2, ((IGenericParameterProvider)genericMethod).NumberOfGenericParameters);
		}

		// A method without a signature has an invalid one, which is a static method without generic parameters
		[Fact]
		public void AMethodWithoutASignatureIsStaticAndNotGeneric() {
			var method = new MethodDefUser("Method");

			Assert.False(method.HasThis);
			Assert.False(method.ExplicitThis);
			Assert.Equal(CallingConvention.Default, method.CallingConvention);
			Assert.Equal(0, ((IGenericParameterProvider)method).NumberOfGenericParameters);
		}

		// Found by mutation testing: the exception says why the generic parameter can't be added
		[Fact]
		public void AddingAGenericParamOfAnotherOwnerThrows() {
			var owner = new MethodDefUser("Owner");
			var other = new MethodDefUser("Other");
			var genericParam = new GenericParamUser(0, GenericParamAttributes.NonVariant, "T");
			owner.GenericParameters.Add(genericParam);

			var exception = Assert.Throws<InvalidOperationException>(() => other.GenericParameters.Add(genericParam));

			Assert.Equal("Generic param is already owned by another type/method. Set Owner to null first.", exception.Message);
			Assert.Same(owner, genericParam.Owner);
			Assert.Empty(other.GenericParameters);
		}
	}
}
