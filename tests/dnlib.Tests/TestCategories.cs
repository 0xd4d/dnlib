// dnlib: See LICENSE.txt for more info

namespace dnlib.Tests {
	/// <summary>
	/// Values of the <c>Category</c> trait. Usage: <c>[Trait(TestCategories.Name, TestCategories.Slow)]</c>
	/// </summary>
	static class TestCategories {
		public const string Name = "Category";

		/// <summary>
		/// Tests that take too long to run on every change, eg. tests that use every assembly of the runtime.
		/// tests/test.sh only runs them if it's started with --slow.
		/// </summary>
		public const string Slow = "Slow";

		/// <summary>
		/// Tests that only run on Windows and skip everywhere else. tests/test-mono-resolver.sh fails if a test it
		/// runs is skipped, so it doesn't run them.
		/// </summary>
		public const string WindowsOnly = "WindowsOnly";
	}
}
