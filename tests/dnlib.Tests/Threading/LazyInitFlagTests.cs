// dnlib: See LICENSE.txt for more info

using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System;
using dnlib.DotNet;
using Xunit;

namespace dnlib.Tests.Threading {
	/// <summary>
	/// A lazily read value (eg. <see cref="MethodDef.ImplMap"/>) is stored and then its <c>*_isInitialized</c> flag is set.
	/// The getters read the flag without taking the lock, so the flag must be volatile: its write is a release and
	/// its read an acquire. If it isn't, a thread on ARM64 (or another CPU with a weak memory model) can see the flag
	/// but not the value, eg. a null method body. x86-64 doesn't reorder these, so a test with threads can't show it
	/// there; this test checks the fields instead.
	/// </summary>
	public class LazyInitFlagTests {
		static bool IsLazyInitFlag(FieldInfo field) =>
			field.FieldType == typeof(bool) && (field.Name.EndsWith("_isInitialized", StringComparison.Ordinal) || field.Name.EndsWith("_initialized", StringComparison.Ordinal));

		[Fact]
		public void EveryLazyInitFlagIsVolatile() {
			var flags = typeof(ModuleDef).Assembly.GetTypes()
				.SelectMany(a => a.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
				.Where(IsLazyInitFlag)
				.ToArray();
			// MethodDef.implMap_isInitialized, FieldDef.rva_isInitialized etc.
			Assert.True(flags.Length >= 20, $"Only {flags.Length} flags found");
			var notVolatile = flags
				.Where(a => !a.GetRequiredCustomModifiers().Contains(typeof(IsVolatile)))
				.Select(a => $"{a.DeclaringType!.FullName}.{a.Name}")
				.ToArray();
			Assert.Empty(notVolatile);
		}
	}
}
