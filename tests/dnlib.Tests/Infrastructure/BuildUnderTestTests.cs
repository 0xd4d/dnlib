// dnlib: See LICENSE.txt for more info

using System;
using dnlib.TestUtils;
using Xunit;

namespace dnlib.Tests.Infrastructure {
	/// <summary>
	/// Makes sure the test run uses the dnlib build it was told to use. Without these tests, a mistake in the
	/// build files could silently test eg. the net45 build twice and never the net35 build.
	/// </summary>
	public class BuildUnderTestTests {
		[Fact]
		public void LoadedDnlibHasTheExpectedTargetFramework() =>
			Assert.Equal(BuildUnderTest.ExpectedTargetFramework, BuildUnderTest.ActualTargetFramework);

		[Fact]
		public void LoadedDnlibHasCheckedArithmeticIfItShould() =>
			Assert.Equal(BuildUnderTest.ExpectedChecked, BuildUnderTest.ActualChecked);

		// dnlib catches exceptions in many places (invalid input must not throw), which would also hide an
		// overflow of the checked build. CheckedArithmeticWatcher sees it anyway and fails the test.
		[Fact]
		public void OverflowInDnlibThatIsCaughtIsSeenInTheCheckedBuild() {
			Assert.SkipUnless(BuildUnderTest.ExpectedChecked, "Only the checked build throws on overflow");
			// A negative value can't be aligned: the conversion to uint overflows. It's called with reflection so
			// the JIT can't inline the method into this test (the watcher only looks at code in dnlib).
			var alignUp = typeof(dnlib.DotNet.Utils).GetMethod("AlignUp", [typeof(int), typeof(uint)])!;
			var overflows = CheckedArithmeticWatcher.Capture(() => {
				var ex = Assert.Throws<System.Reflection.TargetInvocationException>(() => alignUp.Invoke(null, [-1, 4U]));
				Assert.IsType<System.OverflowException>(ex.InnerException);
			});
			Assert.Contains("AlignUp", Assert.Single(overflows), StringComparison.Ordinal);
		}
	}
}
