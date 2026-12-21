// dnlib: See LICENSE.txt for more info

using System.Globalization;

namespace dnlib.DotNet {
	/// <summary>
	/// Recursion counter
	/// </summary>
	struct RecursionCounter {
		/// <summary>
		/// Max recursion count. If this is reached, we won't continue, and will use a default value.
		/// </summary>
		public const int MAX_RECURSION_COUNT = 100;
		int counter;

		/// <summary>
		/// Gets the recursion counter
		/// </summary>
		public readonly int Counter => counter;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="counter">Initial value of the recursion counter</param>
		public RecursionCounter(int counter) => this.counter = counter;

		/// <summary>
		/// Increments <see cref="counter"/> if it's not too high. <c>ALL</c> instance methods
		/// that can be called recursively must call this method and <see cref="Decrement"/>
		/// (if this method returns <c>true</c>)
		/// </summary>
		/// <returns><c>true</c> if it was incremented and caller can continue, <c>false</c> if
		/// it was <c>not</c> incremented and the caller must return to its caller.</returns>
		public bool Increment() {
			if (counter >= MAX_RECURSION_COUNT)
				return false;
			counter++;
			return true;
		}

		/// <summary>
		/// Must be called before returning to caller if <see cref="Increment"/>
		/// returned <c>true</c>.
		/// </summary>
		public void Decrement() {
#if DEBUG
			if (counter <= 0)
				throw new System.InvalidOperationException("recursionCounter <= 0");
#endif
			counter--;
		}

		/// <inheritdoc/>
		public override readonly string ToString() => counter.ToString(CultureInfo.InvariantCulture);
	}
}
