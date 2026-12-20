// dnlib: See LICENSE.txt for more info

using System;
using System.Globalization;
using Xunit;

namespace dnlib.Tests.Infrastructure {
	/// <summary>
	/// The culture legs of <c>tests/test.sh</c> (tr-TR, sv-SE, th-TH, invariant) run the tests with another
	/// culture. They set DNLIB_TEST_CULTURE so that this test can check that the tests really run with it: a
	/// runtime that doesn't have the culture would silently use another one.
	/// </summary>
	public class TestCultureTests {
		[Fact]
		public void TestsRunWithTheCultureOfTheLeg() {
			var expected = Environment.GetEnvironmentVariable("DNLIB_TEST_CULTURE");
			if (string.IsNullOrEmpty(expected))
				return;

			if (expected == "invariant") {
				// Globalization-invariant mode: every culture has the invariant culture's data
				Assert.Equal("", CultureInfo.CurrentCulture.Name);
				Assert.Equal("I", new CultureInfo("tr-TR").TextInfo.ToUpper("i"));
				return;
			}

			Assert.Equal(expected, CultureInfo.CurrentCulture.Name);
			// The culture's data is there
			switch (expected) {
			case "tr-TR": Assert.Equal("\u0130", "i".ToUpper(CultureInfo.CurrentCulture)); break;
			case "sv-SE": Assert.Equal("\u22121,5", (-1.5).ToString(CultureInfo.CurrentCulture)); break;
			case "th-TH": Assert.Equal("\u0E3F", CultureInfo.CurrentCulture.NumberFormat.CurrencySymbol); break;
			default: Assert.Fail("Unknown culture: " + expected); break;
			}
		}
	}
}
