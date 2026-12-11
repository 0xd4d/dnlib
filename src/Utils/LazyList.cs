// dnlib: See LICENSE.txt for more info

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using dnlib.Threading;

namespace dnlib.Utils {
	/// <summary>
	/// Gets notified of list events
	/// </summary>
	/// <typeparam name="TListValue">List value</typeparam>
	public interface IListListener<TListValue> {
		/// <summary>
		/// Called before a new value is lazily added to the list.
		/// </summary>
		/// <remarks>If you must access this list, you can only call <c>_NoLock()</c> methods
		/// since the list lock is now held by this thread.</remarks>
		/// <param name="index">Index where the value will be added</param>
		/// <param name="value">Value that will be added to the list. It can be modified by
		/// the callee.</param>
		void OnLazyAdd(int index, ref TListValue value);

		/// <summary>
		/// Called before a new value is added to the list.
		/// </summary>
		/// <remarks>If you must access this list, you can only call <c>_NoLock()</c> methods
		/// since the list lock is now held by this thread.</remarks>
		/// <param name="index">Index where the value will be added</param>
		/// <param name="value">Value that will be added to the list</param>
		void OnAdd(int index, TListValue value);

		/// <summary>
		/// Called before a value is removed from the list. If all elements are removed,
		/// <see cref="OnClear()"/> is called, and this method is not called.
		/// </summary>
		/// <remarks>If you must access this list, you can only call <c>_NoLock()</c> methods
		/// since the list lock is now held by this thread.</remarks>
		/// <param name="index">Index of value</param>
		/// <param name="value">The value that will be removed</param>
		void OnRemove(int index, TListValue value);

		/// <summary>
		/// Called after the list has been resized (eg. an element has been added/removed). It's not
		/// called when an element is replaced.
		/// </summary>
		/// <remarks>If you must access this list, you can only call <c>_NoLock()</c> methods
		/// since the list lock is now held by this thread.</remarks>
		/// <param name="index">Index where the change occurred.</param>
		void OnResize(int index);

		/// <summary>
		/// Called before the whole list is cleared.
		/// </summary>
		/// <remarks>If you must access this list, you can only call <c>_NoLock()</c> methods
		/// since the list lock is now held by this thread.</remarks>
		void OnClear();
	}

	/// <summary>
	/// Implements a <see cref="IList{T}"/> that is lazily initialized. <c>null</c> can't be added to the list,
	/// an <see cref="ArgumentNullException"/> is thrown.
	/// </summary>
	/// <typeparam name="TValue">Type to store in list</typeparam>
	[DebuggerDisplay("Count = {Count}")]
	[DebuggerTypeProxy(typeof(CollectionDebugView<>))]
	public class LazyList<TValue> : ILazyList<TValue> where TValue : class {
		private protected readonly List<Element> list;
		int id = 0;
		private protected readonly IListListener<TValue>? listener;

		// The lock is the private 'list' instance (it's never exposed) and not a NonRecursiveLock instance
		// since that would use two more objects per list, and most lists in a module are empty. The rules
		// are the same as NonRecursiveLock's: an exclusive lock and no recursive locks.
		bool isLocked;

		/// <summary>
		/// Stores a simple value
		/// </summary>
		private protected class Element {
			// null until a lazy element has been read
			protected TValue? value;

			/// <summary>
			/// <c>true</c> if it has been initialized, <c>false</c> otherwise
			/// </summary>
			public virtual bool IsInitialized_NoLock => true;

			/// <summary>
			/// Default constructor
			/// </summary>
			protected Element() {
			}

			/// <summary>
			/// Constructor that should be used when new elements are inserted into <see cref="LazyList{T}"/>
			/// </summary>
			/// <param name="data">User data</param>
			public Element(TValue data) => value = data;

			/// <summary>
			/// Gets the value
			/// </summary>
			/// <param name="index">Index in the list</param>
			public virtual TValue GetValue_NoLock(int index) => value!;

			/// <summary>
			/// Sets the value
			/// </summary>
			/// <param name="index">Index in the list</param>
			/// <param name="value">New value</param>
			public virtual void SetValue_NoLock(int index, TValue value) => this.value = value;

			/// <inheritdoc/>
			public override string? ToString() => value?.ToString() ?? string.Empty;
		}

		/// <inheritdoc/>
		// No lock: it reads one int (List<T>.Count is a field read). A lock wouldn't make the result
		// any more useful if another thread is changing the list, it can be the old or the new count
		// in both cases. Most lists in a module are empty and the callers (eg. the module writer) check
		// that first: this was more than half of all locks taken when a module is written.
		public int Count => list.Count;

		/// <inheritdoc/>
		internal int Count_NoLock => list.Count;

		/// <inheritdoc/>
		public bool IsReadOnly => false;

		/// <inheritdoc/>
		public TValue this[int index] {
			get {
				EnterLock();
				try {
					return Get_NoLock(index);
				}
				finally {
					ExitLock();
				}
			}
			set {
				if (value is null)
					throw new ArgumentNullException(nameof(value));
				EnterLock();
				try {
					Set_NoLock(index, value);
				}
				finally {
					ExitLock();
				}
			}
		}

		internal TValue Get_NoLock(int index) => list[index].GetValue_NoLock(index);

		/// <summary>
		/// Takes the list lock so that many elements can be read with <see cref="Get_NoLock(int)"/>,
		/// which is a lot faster than reading every element with the indexer (one lock per element).
		/// <see cref="ExitLock"/> must be called (in a finally block), and until then, only
		/// <c>_NoLock</c> members can be used and no code that could access this list can be called.
		/// </summary>
		internal void EnterLock() {
			Monitor.Enter(list);
			if (isLocked) {
				Monitor.Exit(list);
				throw new LockException("Recursive locks aren't supported");
			}
			isLocked = true;
		}

		/// <summary>
		/// Releases the lock taken by <see cref="EnterLock"/>
		/// </summary>
		internal void ExitLock() {
			if (!isLocked)
				throw new LockException("Too many exit lock method calls");
			isLocked = false;
			Monitor.Exit(list);
		}

		void Set_NoLock(int index, TValue value) {
			if (listener is not null) {
				var oldValue = list[index].GetValue_NoLock(index);
				if (oldValue == value) {
					listener.OnRemove(index, oldValue);
					listener.OnAdd(index, value);
				}
				else {
					// OnAdd() throws if the new value can't be added (eg. it already has an owner), so call
					// it first: the old value is still in the list if it throws and must keep its owner.
					listener.OnAdd(index, value);
					listener.OnRemove(index, oldValue);
				}
			}
			list[index].SetValue_NoLock(index, value);
			id++;
		}

		/// <summary>
		/// Default constructor
		/// </summary>
		public LazyList()
			: this(null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="listener">List listener</param>
		public LazyList(IListListener<TValue>? listener) {
			this.listener = listener;
			list = [];
		}

		private protected LazyList(int length, IListListener<TValue>? listener) {
			this.listener = listener;
			list = new List<Element>(length);
		}

		/// <inheritdoc/>
		public int IndexOf(TValue item) {
			EnterLock();
			try {
				return IndexOf_NoLock(item);
			}
			finally {
				ExitLock();
			}
		}

		int IndexOf_NoLock(TValue item) {
			for (int i = 0; i < list.Count; i++) {
				if (list[i].GetValue_NoLock(i) == item)
					return i;
			}
			return -1;
		}

		/// <inheritdoc/>
		public void Insert(int index, TValue item) {
			if (item is null)
				throw new ArgumentNullException(nameof(item));
			EnterLock();
			try {
				Insert_NoLock(index, item);
			}
			finally {
				ExitLock();
			}
		}

		void Insert_NoLock(int index, TValue item) {
			// Check it before the listener is called, or the item gets an owner without being in the list
			if ((uint)index > (uint)list.Count)
				throw new ArgumentOutOfRangeException(nameof(index));
			listener?.OnAdd(index, item);
			list.Insert(index, new Element(item));
			listener?.OnResize(index);
			id++;
		}

		/// <inheritdoc/>
		public void RemoveAt(int index) {
			EnterLock();
			try {
				RemoveAt_NoLock(index);
			}
			finally {
				ExitLock();
			}
		}

		void RemoveAt_NoLock(int index) {
			listener?.OnRemove(index, list[index].GetValue_NoLock(index));
			list.RemoveAt(index);
			listener?.OnResize(index);
			id++;
		}

		/// <inheritdoc/>
		public void Add(TValue item) {
			if (item is null)
				throw new ArgumentNullException(nameof(item));
			EnterLock();
			try {
				Add_NoLock(item);
			}
			finally {
				ExitLock();
			}
		}

		void Add_NoLock(TValue item) {
			int index = list.Count;
			listener?.OnAdd(index, item);
			list.Add(new Element(item));
			listener?.OnResize(index);
			id++;
		}

		/// <inheritdoc/>
		public void Clear() {
			EnterLock();
			try {
				Clear_NoLock();
			}
			finally {
				ExitLock();
			}
		}

		void Clear_NoLock() {
			listener?.OnClear();
			list.Clear();
			listener?.OnResize(0);
			id++;
		}

		/// <inheritdoc/>
		public bool Contains(TValue item) => IndexOf(item) >= 0;

		/// <inheritdoc/>
		public void CopyTo(TValue[] array, int arrayIndex) {
			EnterLock();
			try {
				CopyTo_NoLock(array, arrayIndex);
			}
			finally {
				ExitLock();
			}
		}

		void CopyTo_NoLock(TValue[] array, int arrayIndex) {
			for (int i = 0; i < list.Count; i++)
				array[arrayIndex + i] = list[i].GetValue_NoLock(i);
		}

		/// <inheritdoc/>
		public bool Remove(TValue item) {
			EnterLock();
			try {
				return Remove_NoLock(item);
			}
			finally {
				ExitLock();
			}
		}

		bool Remove_NoLock(TValue item) {
			int index = IndexOf_NoLock(item);
			if (index < 0)
				return false;
			RemoveAt_NoLock(index);
			return true;
		}

		internal bool IsInitialized(int index) {
			EnterLock();
			try {
				return IsInitialized_NoLock(index);
			}
			finally {
				ExitLock();
			}
		}

		bool IsInitialized_NoLock(int index) {
			if ((uint)index >= (uint)list.Count)
				return false;
			return list[index].IsInitialized_NoLock;
		}

		/// <summary>
		/// Enumerator
		/// </summary>
		public struct Enumerator : IEnumerator<TValue> {
			readonly LazyList<TValue> list;
			readonly int id;
			int index;
			TValue? current;

			internal Enumerator(LazyList<TValue> list) {
				this.list = list;
				index = 0;
				current = default;
				list.EnterLock();
				try {
					id = list.id;
				}
				finally {
					list.ExitLock();
				}
			}

			/// <summary>
			/// Gets the current value
			/// </summary>
			public readonly TValue Current => current!;
			readonly object IEnumerator.Current => current!;

			/// <summary>
			/// Moves to the next element in the collection
			/// </summary>
			/// <returns></returns>
			public bool MoveNext() {
				list.EnterLock();
				try {
					if (list.id == id && index < list.Count_NoLock) {
						current = list.list[index].GetValue_NoLock(index);
						index++;
						return true;
					}
					else
						return MoveNextDoneOrThrow_NoLock();
				}
				finally {
					list.ExitLock();
				}
			}

			bool MoveNextDoneOrThrow_NoLock() {
				if (list.id != id)
					throw new InvalidOperationException("List was modified");
				current = default;
				return false;
			}

			/// <summary>
			/// Disposes the enumerator
			/// </summary>
			public readonly void Dispose() { }

			void IEnumerator.Reset() => throw new NotSupportedException();
		}

		/// <summary>
		/// Gets the list enumerator
		/// </summary>
		/// <returns></returns>
		public Enumerator GetEnumerator() => new(this);

		IEnumerator<TValue> IEnumerable<TValue>.GetEnumerator() => GetEnumerator();

		internal IEnumerable<TValue> GetEnumerable_NoLock() {
			int id2 = id;
			for (int i = 0; i < list.Count; i++) {
				if (id != id2)
					throw new InvalidOperationException("List was modified");
				yield return list[i].GetValue_NoLock(i);
			}
		}

		/// <inheritdoc/>
		IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
	}

	/// <summary>
	/// Implements a <see cref="IList{T}"/> that is lazily initialized
	/// </summary>
	/// <typeparam name="TValue">Type to store in list</typeparam>
	/// <typeparam name="TContext">Type of the context passed to the read-value delegate</typeparam>
	[DebuggerDisplay("Count = {Count}")]
	[DebuggerTypeProxy(typeof(CollectionDebugView<,>))]
	public class LazyList<TValue, TContext> : LazyList<TValue>, ILazyList<TValue> where TValue : class {
		// These are only null if there are no lazy elements
		readonly TContext? context;
		readonly Func<TContext, int, TValue>? readOriginalValue;

		/// <summary>
		/// Stores data and keeps track of the original index and whether the data has been
		/// initialized or not.
		/// </summary>
		sealed class LazyElement : Element {
			internal readonly int origIndex;
			LazyList<TValue, TContext>? lazyList;

			/// <inheritdoc/>
			public override bool IsInitialized_NoLock => lazyList is null;

			/// <inheritdoc/>
			public override TValue GetValue_NoLock(int index) {
				if (lazyList is not null) {
					value = lazyList.ReadOriginalValue_NoLock(index, origIndex);
					lazyList = null;
				}
				return value!;
			}

			/// <inheritdoc/>
			public override void SetValue_NoLock(int index, TValue value) {
				this.value = value;
				lazyList = null;
			}

			/// <summary>
			/// Constructor that should only be called when <see cref="LazyList{TValue, TContext}"/> is initialized.
			/// </summary>
			/// <param name="origIndex">Original index of this element</param>
			/// <param name="lazyList">LazyList instance</param>
			public LazyElement(int origIndex, LazyList<TValue, TContext> lazyList) {
				this.origIndex = origIndex;
				this.lazyList = lazyList;
			}

			/// <inheritdoc/>
			public override string? ToString() {
				if (lazyList is not null) {
					value = lazyList.ReadOriginalValue_NoLock(this);
					lazyList = null;
				}
				return value is null ? string.Empty : value.ToString();
			}
		}

		/// <summary>
		/// Default constructor
		/// </summary>
		public LazyList() : this(null) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="listener">List listener</param>
		public LazyList(IListListener<TValue>? listener) : base(listener) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="length">Initial length of the list</param>
		/// <param name="context">Context passed to <paramref name="readOriginalValue"/></param>
		/// <param name="readOriginalValue">Delegate instance that returns original values. It must not return <c>null</c>:
		/// the list doesn't check the value it returns, but the list is annotated as never containing <c>null</c>.</param>
		public LazyList(int length, TContext context, Func<TContext, int, TValue> readOriginalValue)
			: this(length, null, context, readOriginalValue) {
		}

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="length">Initial length of the list</param>
		/// <param name="listener">List listener</param>
		/// <param name="context">Context passed to <paramref name="readOriginalValue"/></param>
		/// <param name="readOriginalValue">Delegate instance that returns original values. It must not return <c>null</c>:
		/// the list doesn't check the value it returns, but the list is annotated as never containing <c>null</c>.</param>
		public LazyList(int length, IListListener<TValue>? listener, TContext context, Func<TContext, int, TValue> readOriginalValue) : base(length, listener) {
			this.context = context;
			this.readOriginalValue = readOriginalValue;
			for (int i = 0; i < length; i++)
				list.Add(new LazyElement(i, this));
		}

		TValue ReadOriginalValue_NoLock(LazyElement elem) => ReadOriginalValue_NoLock(list.IndexOf(elem), elem.origIndex);

		TValue ReadOriginalValue_NoLock(int index, int origIndex) {
			var newValue = readOriginalValue!(context!, origIndex);
			listener?.OnLazyAdd(index, ref newValue);
			return newValue;
		}
	}
}
