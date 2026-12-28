// dnlib: See LICENSE.txt for more info

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using dnlib.Utils;
using dnlib.DotNet.Pdb;

namespace dnlib.DotNet.Emit {
	/// <summary>
	/// A collection of <see cref="Local"/>s
	/// </summary>
	[DebuggerDisplay("Count = {Count}")]
	[DebuggerTypeProxy(typeof(LocalList_CollectionDebugView))]
	public sealed class LocalList : IListListener<Local>, IList<Local> {
		readonly LazyList<Local> locals;

		/// <summary>
		/// Gets the number of locals
		/// </summary>
		public int Count => locals.Count;

		/// <summary>
		/// Gets the list of locals
		/// </summary>
		public IList<Local> Locals => locals;

		/// <summary>
		/// Gets the N'th local
		/// </summary>
		/// <param name="index">The local index</param>
		public Local this[int index] {
			get => locals[index];
			set => locals[index] = value;
		}

		/// <summary>
		/// Default constructor
		/// </summary>
		public LocalList() => locals = new LazyList<Local>(this);

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="locals">All locals that will be owned by this instance</param>
		public LocalList(IList<Local> locals) {
			this.locals = new LazyList<Local>(this);
			for (int i = 0; i < locals.Count; i++)
				this.locals.Add(locals[i]);
		}

		/// <summary>
		/// Adds a new local and then returns it
		/// </summary>
		/// <param name="local">The local that should be added to the list</param>
		/// <returns>The input is always returned</returns>
		public Local Add(Local local) {
			locals.Add(local);
			return local;
		}

		/// <inheritdoc/>
		void IListListener<Local>.OnLazyAdd(int index, ref Local value) {
		}

		/// <inheritdoc/>
		void IListListener<Local>.OnAdd(int index, Local value) {
			value.ListCount++;
			SetIndex(index, value);
		}

		/// <inheritdoc/>
		void IListListener<Local>.OnRemove(int index, Local value) {
			value.ListCount--;
			// It could've been added to another list (eg. of another method body) after it was added to this one: the
			// index is its position in that list
			if (value.IndexOwner != this)
				return;
			// If it's more than once in this list, it still has an index. Don't search the whole list for every local
			// that is removed, only if it's still in a list.
			if (value.ListCount > 0) {
				for (int i = locals.Count_NoLock - 1; i >= 0; i--) {
					if (i != index && locals.Get_NoLock(i) == value) {
						value.Index = i;
						return;
					}
				}
			}
			ClearIndex(value);
		}

		void SetIndex(int index, Local value) {
			value.Index = index;
			// PERF: writing a reference is slower than reading it
			if (value.IndexOwner != this)
				value.IndexOwner = this;
		}

		static void ClearIndex(Local value) {
			value.Index = -1;
			value.IndexOwner = null;
		}

		/// <inheritdoc/>
		void IListListener<Local>.OnResize(int index) {
			// The index is the one in the list that was edited last, also if the local was added to another list after it
			// was added to this one: a copy of the list doesn't change what happens when this list is edited. That's why
			// removing the first local (but not the last one, or Clear()) also changes the indexes of the locals after it
			// if they're in another list.
			for (int i = index; i < locals.Count_NoLock; i++)
				SetIndex(i, locals.Get_NoLock(i));
		}

		/// <inheritdoc/>
		void IListListener<Local>.OnClear() {
			foreach (var local in locals.GetEnumerable_NoLock()) {
				local.ListCount--;
				if (local.IndexOwner == this)
					ClearIndex(local);
			}
		}

		/// <inheritdoc/>
		public int IndexOf(Local item) => locals.IndexOf(item);

		/// <inheritdoc/>
		public void Insert(int index, Local item) => locals.Insert(index, item);

		/// <inheritdoc/>
		public void RemoveAt(int index) => locals.RemoveAt(index);

		void ICollection<Local>.Add(Local item) => locals.Add(item);

		/// <inheritdoc/>
		public void Clear() => locals.Clear();

		/// <inheritdoc/>
		public bool Contains(Local item) => locals.Contains(item);

		/// <inheritdoc/>
		public void CopyTo(Local[] array, int arrayIndex) => locals.CopyTo(array, arrayIndex);

		/// <inheritdoc/>
		public bool IsReadOnly => false;

		/// <inheritdoc/>
		public bool Remove(Local item) => locals.Remove(item);

		/// <inheritdoc/>
		public LazyList<Local>.Enumerator GetEnumerator() => locals.GetEnumerator();
		IEnumerator<Local> IEnumerable<Local>.GetEnumerator() => locals.GetEnumerator();
		System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => ((IEnumerable<Local>)this).GetEnumerator();
	}

	/// <summary>
	/// A method local
	/// </summary>
	public sealed class Local : IVariable {
		TypeSig typeSig;

		/// <summary>
		/// Gets/sets the type of the local. It's never <c>null</c>, it's the invalid type (see <see cref="TypeSig.IsInvalid"/>)
		/// if it couldn't be read or if it was set to <c>null</c>.
		/// </summary>
		[AllowNull]
		public TypeSig Type {
			get => typeSig;
			set => typeSig = InvalidTypeSig.IfNull(value);
		}

		/// <summary>
		/// Local index
		/// </summary>
		public int Index { get; internal set; }

		/// <summary>
		/// Number of times it's in a list, all lists are counted
		/// </summary>
		internal int ListCount { get; set; }

		/// <summary>
		/// The list that has set <see cref="Index"/> or <c>null</c> if it's not in a list
		/// </summary>
		internal LocalList? IndexOwner { get; set; }

		/// <summary>
		/// Gets the name. This property is obsolete, use <see cref="PdbLocal"/> to get/set the name stored in the PDB file.
		/// </summary>
		public string? Name { get; set; }

		/// <summary>
		/// Gets the attributes. This property is obsolete, use <see cref="PdbLocal"/> to get/set the attributes stored in the PDB file.
		/// </summary>
		public PdbLocalAttributes Attributes { get; set; }

		internal void SetName(string? name) => Name = name;
		internal void SetAttributes(PdbLocalAttributes attributes) => Attributes = attributes;

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="typeSig">The type</param>
		public Local(TypeSig? typeSig) => this.typeSig = InvalidTypeSig.IfNull(typeSig);

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="typeSig">The type</param>
		/// <param name="name">Name of local</param>
		public Local(TypeSig? typeSig, string? name) {
			this.typeSig = InvalidTypeSig.IfNull(typeSig);
			Name = name;
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="typeSig">The type</param>
		/// <param name="name">Name of local</param>
		/// <param name="index">Index, should only be used if you don't add it to the locals list</param>
		public Local(TypeSig? typeSig, string? name, int index) {
			this.typeSig = InvalidTypeSig.IfNull(typeSig);
			Name = name;
			Index = index;
		}

		/// <inheritdoc/>
		public override string ToString() {
			var n = Name;
			if (String2.IsNullOrEmpty(n))
				return $"V_{Index}";
			return n;
		}
	}
}
