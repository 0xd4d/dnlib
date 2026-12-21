// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using dnlib.TestUtils;
using Xunit;
using Xunit.v3;

[assembly: dnlib.Tests.Infrastructure.CheckedArithmeticWatcher]

namespace dnlib.Tests.Infrastructure {
	/// <summary>
	/// Fails a test if dnlib's checked build (<c>tests/test.sh checked</c>) threw an <see cref="OverflowException"/>
	/// or failed an assert, also if something caught it. dnlib catches exceptions in many places since invalid input must not throw, and
	/// tests catch the exceptions they expect, so an overflow would otherwise only be seen if it changed a result.
	/// It does nothing when another build is tested.
	/// </summary>
	[AttributeUsage(AttributeTargets.Assembly)]
	public sealed class CheckedArithmeticWatcher : BeforeAfterTestAttribute {
		static readonly object lockObj = new object();
		static List<string> overflows = new List<string>();
		[ThreadStatic]
		static bool isInHandler;
		[ThreadStatic]
		static List<string>? capturedOverflows;

		static CheckedArithmeticWatcher() {
			if (BuildUnderTest.ExpectedChecked)
				AppDomain.CurrentDomain.FirstChanceException += (s, e) => OnFirstChanceException(e.Exception);
		}

		static void OnFirstChanceException(Exception exception) {
			if (isInHandler)
				return;
			// The checked build also has dnlib's asserts. xunit throws this exception when an assert fails.
			bool isAssert = exception.GetType().FullName == "Xunit.Sdk.TraceAssertException";
			if (!isAssert && exception is not OverflowException)
				return;
			isInHandler = true;
			try {
				var stack = new StackTrace(1, true);
				// Only code in dnlib: the runtime's own overflows (eg. a decimal that is too big) are normal exceptions
				if (!isAssert && GetThrower(exception, stack)?.Module.Assembly != typeof(Settings).Assembly)
					return;
				var stackTrace = (isAssert ? "Assert: " + exception.Message : "OverflowException") + Environment.NewLine + stack;
				if (capturedOverflows is not null)
					capturedOverflows.Add(stackTrace);
				else {
					lock (lockObj)
						overflows.Add(stackTrace);
				}
			}
			finally {
				isInHandler = false;
			}
		}

		// The method whose arithmetic overflowed. .NET's JIT calls a helper that throws the exception: the method is
		// the helper's caller. Other runtimes throw in the method itself (a first-chance exception's own stack
		// trace only has the frame that threw it).
		static MethodBase? GetThrower(Exception exception, StackTrace currentStack) {
			var thrower = new StackTrace(exception).GetFrame(0)?.GetMethod();
			if (thrower?.Name != "ThrowOverflowException")
				return thrower;
			for (int i = 0; i + 1 < currentStack.FrameCount; i++) {
				if (currentStack.GetFrame(i)?.GetMethod() == thrower)
					return currentStack.GetFrame(i + 1)?.GetMethod();
			}
			return null;
		}

		/// <summary>
		/// Runs <paramref name="action"/> and returns the stack traces of the overflows in dnlib that this thread
		/// threw and of its failed asserts. They don't fail a test.
		/// </summary>
		internal static List<string> Capture(Action action) {
			var captured = new List<string>();
			capturedOverflows = captured;
			try {
				action();
			}
			finally {
				capturedOverflows = null;
			}
			return captured;
		}

		static List<string> TakeOverflows() {
			lock (lockObj) {
				var result = overflows;
				overflows = new List<string>();
				return result;
			}
		}

		/// <inheritdoc/>
		public override void After(MethodInfo methodUnderTest, IXunitTest test) {
			// Tests run in parallel, so this can be the overflow of another test that is still running: the stack trace
			// says which one it was
			var seen = TakeOverflows();
			if (seen.Count != 0)
				Assert.Fail($"dnlib's checked build had {seen.Count} overflow(s) or failed assert(s), caught or not. An overflow: use unchecked() in dnlib if the wrap-around or truncation is intended, else it's a bug. An assert about the input is Debug2.AssertInput(). The first one:" + Environment.NewLine + seen[0]);
		}
	}
}
