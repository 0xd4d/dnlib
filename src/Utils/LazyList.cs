// dnlib: See LICENSE.txt for more info

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using dnlib.Threading;

namespace dnlib.Utils {
	static class LazyListUtils {
		/// <summary>
		/// Finds the last element before <paramref name="index"/> that matches. A list can have thousands of elements (eg. the
		/// types of a module), so all elements that are checked by one call are read with one lock.
		/// </summary>
		/// <param name="list">Any list. It can have <c>null</c> elements if it's not a <see cref="LazyList{TValue}"/></param>
		/// <param name="index">Updated with the index of the returned element. <see cref="int.MaxValue"/> starts at the end.</param>
		/// <param name="match">It's called with the list's lock, so it must not do more than compare names</param>
		/// <returns>The element or <c>null</c> if there are no more</returns>
		public static T? FindPrevious<T>(IList<T> list, ref int index, Func<T, bool> match) where T : class {
			var lazyList = list as LazyList<T>;
			lazyList?.EnterLock();
			try {
				// Elements could have been removed since the last call
				for (index = Math.Min(index, list.Count) - 1; index >= 0; index--) {
					var element = lazyList is null ? list[index] : lazyList.Get_NoLock(index);
					if (element is not null && match(element))
						return element;
				}
			}
			finally {
				lazyList?.ExitLock();
			}
			return null;
		}
	}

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
		// The elements are stored in an array of this class (and not in a List<T> of element objects):
		// an empty list is one object, and most lists in a module are empty.
		static readonly TValue?[] emptyItems = [];
		// Only the first 'count' elements are used. An element is null if it's a lazy element that
		// hasn't been read yet (null can't be added to the list).
		private protected TValue?[] items;
		private protected int count;
		// Number of lazy elements that haven't been read yet
		private protected int uninitializedCount;
		// The original index of every element, only used by the lazy elements that haven't been read
		// yet. It's null if all of them are still at their original index, ie. no element has been
		// inserted or removed before one of them (almost all lists).
		private protected int[]? origIndexes;
		int id;
		private protected readonly IListListener<TValue>? listener;

		// The lock is this instance and not a NonRecursiveLock instance since that would use two more
		// objects per list, and most lists in a module are empty. The rules are the same as
		// NonRecursiveLock's: an exclusive lock and no recursive locks.
		bool isLocked;

		/// <inheritdoc/>
		// No lock: it reads one int. A lock wouldn't make the result
		// any more useful if another thread is changing the list, it can be the old or the new count
		// in both cases. Most lists in a module are empty and the callers (eg. the module writer) check
		// that first: this was more than half of all locks taken when a module is written.
		public int Count => count;

		/// <inheritdoc/>
		internal int Count_NoLock => count;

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

		/// <summary>
		/// It's another value after an element was added, removed or replaced
		/// </summary>
		internal int Version_NoLock => id;

		internal TValue Get_NoLock(int index) {
			if (unchecked((uint)index) >= (uint)count)
				throw new ArgumentOutOfRangeException(nameof(index));
			return items[index] ?? ReadLazyValue_NoLock(index);
		}

		/// <summary>
		/// Reads a lazy element that hasn't been read yet and stores it in <see cref="items"/>
		/// </summary>
		/// <param name="index">Index in the list</param>
		private protected virtual TValue ReadLazyValue_NoLock(int index) => throw new InvalidOperationException();

		// Called before an element is moved to another index
		void InitializeOrigIndexes_NoLock() {
			if (uninitializedCount == 0 || origIndexes is not null)
				return;
			var origIndexes2 = new int[items.Length];
			for (int i = 0; i < origIndexes2.Length; i++)
				origIndexes2[i] = i;
			origIndexes = origIndexes2;
		}

		void EnsureCapacity_NoLock() {
			if (count < items.Length)
				return;
			int newLength = items.Length == 0 ? 4 : items.Length * 2;
			Array.Resize(ref items, newLength);
			if (origIndexes is not null)
				Array.Resize(ref origIndexes, newLength);
		}

		void OnLazyElementRemoved_NoLock() {
			if (--uninitializedCount == 0)
				origIndexes = null;
		}

		/// <summary>
		/// Takes the list lock so that many elements can be read with <see cref="Get_NoLock(int)"/>,
		/// which is a lot faster than reading every element with the indexer (one lock per element).
		/// <see cref="ExitLock"/> must be called (in a finally block), and until then, only
		/// <c>_NoLock</c> members can be used and no code that could access this list can be called.
		/// </summary>
		internal void EnterLock() {
#pragma warning disable CA2002 // The list is its own lock: a lock object would be one more allocation per list
			Monitor.Enter(this);
#pragma warning restore CA2002
			if (isLocked) {
				Monitor.Exit(this);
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
			Monitor.Exit(this);
		}

		void Set_NoLock(int index, TValue value) {
			if (unchecked((uint)index) >= (uint)count)
				throw new ArgumentOutOfRangeException(nameof(index));
			if (listener is not null) {
				var oldValue = Get_NoLock(index);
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
			if (items[index] is null)
				OnLazyElementRemoved_NoLock();
			items[index] = value;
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
			items = emptyItems;
		}

		private protected LazyList(int length, IListListener<TValue>? listener) {
			this.listener = listener;
			items = length == 0 ? emptyItems : new TValue?[length];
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
			for (int i = 0; i < count; i++) {
				if (Get_NoLock(i) == item)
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
			if (unchecked((uint)index) > (uint)count)
				throw new ArgumentOutOfRangeException(nameof(index));
			listener?.OnAdd(index, item);
			if (index < count)
				InitializeOrigIndexes_NoLock();
			EnsureCapacity_NoLock();
			if (index < count) {
				Array.Copy(items, index, items, index + 1, count - index);
				if (origIndexes is not null)
					Array.Copy(origIndexes, index, origIndexes, index + 1, count - index);
			}
			items[index] = item;
			count++;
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
			if (unchecked((uint)index) >= (uint)count)
				throw new ArgumentOutOfRangeException(nameof(index));
			if (listener is not null)
				listener.OnRemove(index, Get_NoLock(index));
			if (items[index] is null)
				OnLazyElementRemoved_NoLock();
			if (index < count - 1) {
				InitializeOrigIndexes_NoLock();
				Array.Copy(items, index + 1, items, index, count - index - 1);
				if (origIndexes is not null)
					Array.Copy(origIndexes, index + 1, origIndexes, index, count - index - 1);
			}
			count--;
			items[count] = null;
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
			int index = count;
			listener?.OnAdd(index, item);
			EnsureCapacity_NoLock();
			items[index] = item;
			count++;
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
			items = emptyItems;
			count = 0;
			uninitializedCount = 0;
			origIndexes = null;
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
			for (int i = 0; i < count; i++)
				array[arrayIndex + i] = Get_NoLock(i);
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
						current = list.Get_NoLock(index);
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
			for (int i = 0; i < count; i++) {
				if (id != id2)
					throw new InvalidOperationException("List was modified");
				yield return Get_NoLock(i);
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
			count = length;
			uninitializedCount = length;
		}

		private protected override TValue ReadLazyValue_NoLock(int index) {
			var origIndexes = this.origIndexes;
			int origIndex = origIndexes is null ? index : origIndexes[index];
			var newValue = readOriginalValue!(context!, origIndex);
			listener?.OnLazyAdd(index, ref newValue);
			if (newValue is not null) {
				items[index] = newValue;
				if (--uninitializedCount == 0)
					this.origIndexes = null;
			}
			return newValue!;
		}
	}
}
