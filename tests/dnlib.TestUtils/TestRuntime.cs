// dnlib: See LICENSE.txt for more info

using System;

namespace dnlib.TestUtils {
	/// <summary>
	/// What runs the tests. Mono's metadata loader and reflection aren't the CLR's: tests that compare dnlib with
	/// the runtime, or that give the runtime invalid metadata (Mono stops the process), are skipped on Mono.
	/// </summary>
	public static class TestRuntime {
		/// <summary>
		/// <c>true</c> if it's the Mono runtime that implements .NET Framework (the <c>mono</c> command)
		/// </summary>
		public static bool IsMonoFramework => Type.GetType("Mono.Runtime") is not null;

		/// <summary>
		/// <c>true</c> if it's .NET with the Mono VM instead of CoreCLR. That's what .NET is on the CPUs that
		/// CoreCLR's JIT doesn't support (s390x, ppc64le), and it has no <c>Mono.Runtime</c> class.
		/// </summary>
		public static bool IsMonoDotNet => !IsMonoFramework && typeof(object).Assembly.GetType("Mono.RuntimeStructs") is not null;

		/// <summary>
		/// <c>true</c> if it's .NET with CoreCLR: the runtime whose metadata loader dnlib's reader follows. Tests
		/// that compare dnlib with ".NET" mean this runtime, not <see cref="IsMonoDotNet"/>.
		/// </summary>
		public static bool IsCoreClr => !IsMono && typeof(object).Assembly.GetName().Name == "System.Private.CoreLib";

		/// <summary>
		/// <c>true</c> if it's a Mono runtime: <see cref="IsMonoFramework"/> or <see cref="IsMonoDotNet"/>
		/// </summary>
		public static bool IsMono => IsMonoFramework || IsMonoDotNet;
	}
}
