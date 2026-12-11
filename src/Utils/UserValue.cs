// dnlib: See LICENSE.txt for more info

using System;
using System.Diagnostics;
using dnlib.Threading;

namespace dnlib.Utils {
	/// <summary>
	/// Lazily returns the original value if the user hasn't overwritten the value
	/// </summary>
	/// <typeparam name="TValue">Value type</typeparam>
	[DebuggerDisplay("{value}")]
	struct UserValue<TValue> {
		NonRecursiveLock? theLock;
		Func<TValue>? readOriginalValue;
		TValue value;
		bool isUserValue;
		bool isValueInitialized;

		/// <summary>
		/// Sets the lock that protects the data
		/// </summary>
		public NonRecursiveLock Lock {
			set => theLock = value;
		}

		/// <summary>
		/// Set a delegate instance that will return the original value
		/// </summary>
		public Func<TValue> ReadOriginalValue {
			set => readOriginalValue = value;
		}

		/// <summary>
		/// Gets/sets the value
		/// </summary>
		/// <remarks>The getter returns the original value if the value hasn't been initialized.</remarks>
		public TValue Value {
			get {
				theLock?.Enter();
				try {
					if (!isValueInitialized) {
						value = readOriginalValue!();
						readOriginalValue = null;
						isValueInitialized = true;
					}
					return value;
				}
				finally {
					theLock?.Exit();
				}
			}
			set {
				theLock?.Enter();
				try {
					this.value = value;
					readOriginalValue = null;
					isUserValue = true;
					isValueInitialized = true;
				}
				finally {
					theLock?.Exit();
				}
			}
		}

		/// <summary>
		/// Returns <c>true</c> if the value has been initialized
		/// </summary>
		public readonly bool IsValueInitialized {
			get {
				theLock?.Enter();
				try {
					return isValueInitialized;
				}
				finally {
					theLock?.Exit();
				}
			}
		}

		/// <summary>
		/// Returns <c>true</c> if the value was set by the user
		/// </summary>
		public readonly bool IsUserValue {
			get {
				theLock?.Enter();
				try {
					return isUserValue;
				}
				finally {
					theLock?.Exit();
				}
			}
		}
	}
}
