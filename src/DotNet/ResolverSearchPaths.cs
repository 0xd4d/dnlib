// dnlib: See LICENSE.txt for more info

using System.Collections.ObjectModel;

namespace dnlib.DotNet {
	/// <summary>
	/// The search paths of an assembly resolver that the user can change. The resolver remembers which assemblies it
	/// didn't find, and must search for them again if the paths are changed.
	/// </summary>
	sealed class ResolverSearchPaths : Collection<string> {
		volatile bool isChanged;

		/// <summary>
		/// Returns <c>true</c> if the paths were changed after the last call
		/// </summary>
		public bool ResetIsChanged() {
			if (!isChanged)
				return false;
			isChanged = false;
			return true;
		}

		protected override void InsertItem(int index, string item) {
			base.InsertItem(index, item);
			isChanged = true;
		}

		protected override void SetItem(int index, string item) {
			base.SetItem(index, item);
			isChanged = true;
		}

		protected override void RemoveItem(int index) {
			base.RemoveItem(index);
			isChanged = true;
		}

		protected override void ClearItems() {
			base.ClearItems();
			isChanged = true;
		}
	}
}
