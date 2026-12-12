// dnlib: See LICENSE.txt for more info

namespace dnlib.Utils {
	/// <summary>
	/// Finds a cycle in a chain of objects (eg. the declaring types in a corrupt file) without allocating and without
	/// limiting the length of a valid chain. It uses Brent's algorithm: the object that is compared with moves to the
	/// current object each time the number of steps since it last moved reaches a power of two. A cycle is found
	/// within about twice the number of objects in the chain.
	/// </summary>
	/// <typeparam name="T">Type of the objects</typeparam>
	struct CycleDetector<T> where T : class {
		T? saved;
		int power;
		int steps;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="first">The first object in the chain</param>
		public CycleDetector(T? first) {
			saved = first;
			power = 1;
			steps = 0;
		}

		/// <summary>
		/// Called with each next object in the chain. Returns <c>true</c> if the chain is a cycle.
		/// </summary>
		/// <param name="next">The next object</param>
		public bool IsCycle(T next) {
			if (ReferenceEquals(next, saved))
				return true;
			if (++steps == power) {
				saved = next;
				power <<= 1;
				steps = 0;
			}
			return false;
		}
	}
}
