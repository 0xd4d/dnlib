// dnlib: See LICENSE.txt for more info

using System;
using System.Threading;

namespace dnlib.Threading {
	class LockException : Exception {
		public LockException(string msg)
			: base(msg) {
		}
	}

	/// <summary>
	/// An exclusive lock (<see cref="Monitor"/>) that throws if the thread that holds it tries to take it again
	/// </summary>
	sealed class NonRecursiveLock {
		// It locks itself to save one object per lock. That's safe since this class is internal
		// and instances are never given to code outside of dnlib.
		bool isLocked;

		/// <summary>
		/// Creates a new instance of this class
		/// </summary>
		/// <returns></returns>
		public static NonRecursiveLock Create() => new();

		/// <summary>
		/// Constructor
		/// </summary>
		NonRecursiveLock() {
		}

		/// <summary>
		/// Takes the lock
		/// </summary>
		public void Enter() {
#pragma warning disable CA2002 // The class is internal and nothing else locks on its instances
			Monitor.Enter(this);
#pragma warning restore CA2002
			if (isLocked) {
				Monitor.Exit(this);
				throw new LockException("Recursive locks aren't supported");
			}
			isLocked = true;
		}

		/// <summary>
		/// Releases the lock
		/// </summary>
		public void Exit() {
			if (!isLocked)
				throw new LockException("Too many exit lock method calls");
			isLocked = false;
			Monitor.Exit(this);
		}
	}
}
