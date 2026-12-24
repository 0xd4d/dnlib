// dnlib: See LICENSE.txt for more info

using System;
using System.Threading;
using dnlib.DotNet;
using dnlib.DotNet.Pdb;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The values of a <see cref="ParamDef"/> that are read when they're first used (the constant, the marshal
	/// type, the collections) and the properties that are calculated from them. The params are created by the
	/// test or are a subclass of <see cref="ParamDef"/>: no file is read.
	/// </summary>
	public class ParamDefStateTests {
		// A param that gets its values the way a reader does: from the Get*_NoLock() and Initialize*() methods
		sealed class LazyParamDef : ParamDef {
			public int GetConstantCalls;
			public int GetMarshalTypeCalls;
			public CustomAttribute? AttributeToRead;

			protected override Constant? GetConstant_NoLock() {
				GetConstantCalls++;
				return new ConstantUser(123);
			}

			protected override MarshalType? GetMarshalType_NoLock() {
				GetMarshalTypeCalls++;
				return new MarshalType(NativeType.Boolean);
			}

			protected override void InitializeCustomAttributes() {
				var collection = new CustomAttributeCollection();
				if (AttributeToRead is not null)
					collection.Add(AttributeToRead);
				Interlocked.CompareExchange(ref customAttributes, collection, null);
			}

			public void CallResetConstant() => ResetConstant();
			public void CallResetMarshalType() => ResetMarshalType();
		}

		// Found by mutation testing: ResetConstant() and ResetMarshalType() make the next use read the value
		// again, a written value is then gone
		[Fact]
		public void ResetMakesTheNextUseReadTheValueAgain() {
			var param = new LazyParamDef();
			var constant = new ConstantUser("written");
			var marshalType = new MarshalType(NativeType.I4);
			param.Constant = constant;
			param.MarshalType = marshalType;
			Assert.Same(constant, param.Constant);
			Assert.Same(marshalType, param.MarshalType);
			Assert.Equal(0, param.GetConstantCalls);
			Assert.Equal(0, param.GetMarshalTypeCalls);

			param.CallResetConstant();
			Assert.Equal(123, param.Constant!.Value);
			Assert.Same(marshalType, param.MarshalType);

			param.CallResetMarshalType();
			Assert.Equal(NativeType.Boolean, param.MarshalType!.NativeType);

			// They're read once
			Assert.Same(param.Constant, param.Constant);
			Assert.Same(param.MarshalType, param.MarshalType);
			Assert.Equal(1, param.GetConstantCalls);
			Assert.Equal(1, param.GetMarshalTypeCalls);
		}

		// Found by mutation testing: HasConstant, HasMarshalType and HasCustomDebugInfos
		[Fact]
		public void HasPropertiesTellIfThereIsAValue() {
			var param = new ParamDefUser("arg", 1);

			Assert.False(param.HasConstant);
			Assert.False(param.HasMarshalType);
			Assert.False(param.HasCustomAttributes);
			Assert.False(param.HasCustomDebugInfos);
			Assert.Equal(ElementType.End, param.ElementType);

			param.Constant = new ConstantUser(1);
			param.MarshalType = new MarshalType(NativeType.I4);
			param.CustomDebugInfos.Add(new PdbUnknownCustomDebugInfo(Guid.Empty, new byte[0]));

			Assert.True(param.HasConstant);
			Assert.True(param.HasMarshalType);
			Assert.True(param.HasCustomDebugInfos);
			Assert.Equal(ElementType.I4, param.ElementType);
		}

		// Found by mutation testing: HasCustomAttributes creates the collection if there's none yet, and the
		// collection that a subclass creates can have attributes
		[Fact]
		public void HasCustomAttributesReadsTheCollectionOfASubclass() {
			var withAttribute = new LazyParamDef { AttributeToRead = new CustomAttribute(new MethodDefUser(".ctor")) };
			var withoutAttribute = new LazyParamDef();

			Assert.True(withAttribute.HasCustomAttributes);
			Assert.False(withoutAttribute.HasCustomAttributes);
			Assert.Same(withAttribute.AttributeToRead, Assert.Single(withAttribute.CustomAttributes));
		}

		// Found by mutation testing: the full name is the name, a param without a name gets one from its sequence
		[Theory]
		[InlineData("arg", 2, "arg")]
		[InlineData("", 2, "A_2")]
		[InlineData(null, 0, "A_0")]
		[InlineData("", 65535, "A_65535")]
		public void FullNameIsTheNameOrIsMadeFromTheSequence(string? name, int sequence, string expected) {
			var param = new ParamDefUser(name, (ushort)sequence);

			Assert.Equal(expected, param.FullName);
		}
	}
}
