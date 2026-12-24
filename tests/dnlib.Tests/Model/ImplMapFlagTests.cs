// dnlib: See LICENSE.txt for more info

using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Model {
	/// <summary>
	/// The char set and the calling convention are parts of <see cref="ImplMap.Attributes"/>: the properties
	/// read and write their bits only.
	/// </summary>
	public class ImplMapFlagTests {
		const PInvokeAttributes OtherFlags = PInvokeAttributes.NoMangle | PInvokeAttributes.SupportsLastError |
			PInvokeAttributes.BestFitEnabled | PInvokeAttributes.ThrowOnUnmappableCharDisabled;

		// Found by mutation testing: writing the char set replaces the old char set and keeps all the other flags
		[Fact]
		public void SettingTheCharSetReplacesOnlyTheCharSet() {
			var implMap = new ImplMapUser(null, "function", OtherFlags | PInvokeAttributes.CharSetAnsi | PInvokeAttributes.CallConvStdCall);

			implMap.CharSet = PInvokeAttributes.CharSetUnicode;

			Assert.Equal(OtherFlags | PInvokeAttributes.CharSetUnicode | PInvokeAttributes.CallConvStdCall, implMap.Attributes);
			Assert.Equal(PInvokeAttributes.CharSetUnicode, implMap.CharSet);
			Assert.True(implMap.IsCharSetUnicode);
			Assert.False(implMap.IsCharSetAnsi);
			Assert.False(implMap.IsCharSetAuto);

			// Bits of the written value that aren't char set bits are ignored
			implMap.CharSet = PInvokeAttributes.CharSetAnsi | PInvokeAttributes.CallConvFastcall;
			Assert.Equal(OtherFlags | PInvokeAttributes.CharSetAnsi | PInvokeAttributes.CallConvStdCall, implMap.Attributes);
		}

		// Found by mutation testing: the other flags don't matter when the char set is compared
		[Theory]
		[InlineData(PInvokeAttributes.CharSetNotSpec, true)]
		[InlineData(PInvokeAttributes.CharSetAnsi, false)]
		[InlineData(PInvokeAttributes.CharSetUnicode, false)]
		[InlineData(PInvokeAttributes.CharSetAuto, false)]
		public void IsCharSetNotSpecOnlyLooksAtTheCharSet(PInvokeAttributes charSet, bool expected) {
			Assert.Equal(expected, new ImplMapUser(null, "function", charSet).IsCharSetNotSpec);
			Assert.Equal(expected, new ImplMapUser(null, "function", charSet | OtherFlags | PInvokeAttributes.CallConvCdecl).IsCharSetNotSpec);
		}

		// Found by mutation testing: CallConv is only the calling convention, without the other flags
		[Fact]
		public void CallConvIsOnlyTheCallingConvention() {
			var implMap = new ImplMapUser(null, "function", OtherFlags | PInvokeAttributes.CharSetAuto | PInvokeAttributes.CallConvThiscall);

			Assert.Equal(PInvokeAttributes.CallConvThiscall, implMap.CallConv);

			implMap.CallConv = PInvokeAttributes.CallConvCdecl;

			Assert.Equal(PInvokeAttributes.CallConvCdecl, implMap.CallConv);
			Assert.Equal(OtherFlags | PInvokeAttributes.CharSetAuto | PInvokeAttributes.CallConvCdecl, implMap.Attributes);
			Assert.Equal((PInvokeAttributes)0, new ImplMapUser(null, "function", OtherFlags).CallConv);
		}
	}
}
