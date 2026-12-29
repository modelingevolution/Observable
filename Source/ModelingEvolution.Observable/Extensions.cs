using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace ModelingEvolution.Observable
{
    /// <summary>
    /// A filtered, observable view over an <see cref="IList{T}"/> that implements <see cref="INotifyCollectionChanged"/>.
    /// Setting the <see cref="Filter"/> predicate automatically re-evaluates which items are visible.
    /// </summary>
    /// <typeparam name="T">The type of elements in the collection.</typeparam>
    public class ObservableCollectionView<T> :
    IClassifiesAppends,
    INotifyCollectionChanged,
    INotifyPropertyChanged,
    IList<T>,
    ICollection<T>,
    IEnumerable<T>,
    IEnumerable,
    IList,
    ICollection,
    IReadOnlyList<T>,
    IReadOnlyCollection<T>,
    IDisposable
    {
        private readonly IList<T> _internal;
        private readonly ViewRows<T> _filtered;
        private Predicate<T> _filter;
        private IComparer<T> _comparer;

        // One at a time: reading the whole source, or applying one of its notices.
        private readonly object _gate = new();
        private List<T>? _read;   // the source as it was last read whole, until a notice says something newer

        /// <summary>
        /// Gets or sets the filter predicate. Setting a new value automatically calls <see cref="Merge"/> to update the view.
        /// A <c>null</c> value resets the filter to accept all items.
        /// </summary>
        public Predicate<T> Filter
        {
            get => this._filter;
            set
            {
                lock (this._gate)
                {
                    this._filter = value == null ? (Predicate<T>)(x => true) : value;
                    this.Resort();
                }
            }
        }

        /// <summary>
        /// Gets or sets the comparer used to keep the view sorted. Returns <c>null</c> when no sort is active.
        /// Setting to <c>null</c> restores source/insertion order.
        /// </summary>
        public IComparer<T> Comparer
        {
            get => this._comparer;
            set
            {
                lock (this._gate)
                {
                    this._comparer = value;
                    this.Resort();
                }
            }
        }

        /// <summary>Gets a value indicating whether a sort comparer is currently active.</summary>
        public bool IsSorted => this._comparer != null;

        /// <summary>Sorts the view by the given key.</summary>
        /// <param name="key">The key selector.</param>
        /// <param name="descending">When <c>true</c>, sorts descending; otherwise ascending.</param>
        public void SortBy<TKey>(Func<T, TKey> key, bool descending = false)
        {
            Comparer<TKey> keyComparer = Comparer<TKey>.Default;
            this.Comparer = Comparer<T>.Create((a, b) =>
                descending ? keyComparer.Compare(key(b), key(a)) : keyComparer.Compare(key(a), key(b)));
        }

        /// <summary>Adds a secondary sort key, applied when the primary (and any previously added) keys compare equal.</summary>
        /// <param name="key">The key selector.</param>
        /// <param name="descending">When <c>true</c>, sorts descending; otherwise ascending.</param>
        public void ThenBy<TKey>(Func<T, TKey> key, bool descending = false)
        {
            Comparer<TKey> keyComparer = Comparer<TKey>.Default;
            IComparer<T> next = Comparer<T>.Create((a, b) =>
                descending ? keyComparer.Compare(key(b), key(a)) : keyComparer.Compare(key(a), key(b)));
            IComparer<T> previous = this._comparer;
            this.Comparer = previous == null
                ? next
                : Comparer<T>.Create((a, b) =>
                {
                    int result = previous.Compare(a, b);
                    return result != 0 ? result : next.Compare(a, b);
                });
        }

        private void Resort()
        {
            if (this._comparer == null)
            {
                this.Merge();
                return;
            }
            List<T> target = this.ReadSource()
                .Where<T>((Func<T, bool>)(x => this._filter(x)))
                .OrderBy<T, T>(x => x, this._comparer)
                .ToList<T>();
            this.SyncFiltered(target);
        }

        private void SyncFiltered(List<T> target)
        {
            for (int i = 0; i < target.Count; ++i)
            {
                if (i == this._filtered.Count)
                {
                    this._filtered.RevealTail(target, i);
                    return;
                }
                if ((object)this._filtered[i] == (object)target[i])
                    continue;
                int found = -1;
                for (int j = i + 1; j < this._filtered.Count; ++j)
                {
                    if ((object)this._filtered[j] == (object)target[i])
                    {
                        found = j;
                        break;
                    }
                }
                if (found >= 0)
                    this._filtered.Move(found, i);
                else
                    this._filtered.Insert(i, target[i]);
            }
            while (this._filtered.Count > target.Count)
                this._filtered.RemoveAt(this._filtered.Count - 1);
        }

        private void Merge()
        {
            int index = 0;
            List<T>? tail = null;
            foreach (T obj in this.ReadSource())
            {
                if (index < this._filtered.Count)
                {
                    if (this._filter(obj))
                    {
                        if ((object)obj != (object)this._filtered[index])
                            this._filtered.Insert(index, obj);
                        ++index;
                    }
                    else if ((object)obj == (object)this._filtered[index])
                        this._filtered.RemoveAt(index);
                }
                else if (this._filter(obj))
                {
                    (tail ??= []).Add(obj);
                    ++index;
                }
            }
            if (tail != null) this._filtered.InsertRange(tail);
            while (index < this._filtered.Count)
                this._filtered.RemoveAt(index);
        }

        /// <summary>
        /// Gets the underlying source collection.
        /// </summary>
        public IList<T> Source => this._internal;

        /// <summary>
        /// Initializes a new instance of <see cref="ObservableCollectionView{T}"/> with the specified source collection.
        /// </summary>
        /// <param name="src">The source list to wrap. Must implement <see cref="INotifyCollectionChanged"/>. If <c>null</c>, a new <see cref="ObservableCollection{T}"/> is created.</param>
        /// <exception cref="ArgumentException">Thrown when <paramref name="src"/> does not implement <see cref="INotifyCollectionChanged"/>.</exception>
        public ObservableCollectionView(IList<T> src = null)
        {
            this._internal = src ?? (IList<T>)new ObservableCollection<T>();
            this._filtered = new ViewRows<T>();
            this._filter = (Predicate<T>)(x => true);
            if (!(this._internal is INotifyCollectionChanged collectionChanged))
                throw new ArgumentException("Source collection must implement INotifyCollectionChanged");
            lock (this._gate)
            {
                // Listens first and reads then: a change made in between is read, and its notice, which waits at the gate, is known.
                collectionChanged.CollectionChanged += new NotifyCollectionChangedEventHandler(this.SourceCollectionChanged);
                this._filtered.InsertRange(this.ReadSource());
            }
            this._filtered.CollectionChanged += new NotifyCollectionChangedEventHandler(this.ViewCollectionChanged);
            ((INotifyPropertyChanged)this._filtered).PropertyChanged += new PropertyChangedEventHandler(this.ViewPropertyChanged);
        }

        private List<T> ReadSource() => this._read = [.. this._internal];

        // A notice may come after the source was read with its change in it. An item replaced by itself says it changed inside: that is always news.
        private bool IsRead(NotifyCollectionChangedEventArgs args)
        {
            if (this._read is not { } read || args.Action == NotifyCollectionChangedAction.Reset) return false;
            if (args.Action == NotifyCollectionChangedAction.Replace
                && args.OldItems!.Cast<T>().SequenceEqual(args.NewItems!.Cast<T>(), Identity)) return false;
            return read.SequenceEqual(this._internal, Identity);
        }

        private static readonly IEqualityComparer<T> Identity = typeof(T).IsValueType
            ? EqualityComparer<T>.Default
            : (IEqualityComparer<T>)(object)ReferenceEqualityComparer.Instance;

        private void ViewPropertyChanged(object s, PropertyChangedEventArgs propertyChangedEventArgs)
        {
            PropertyChangedEventHandler propertyChanged = this.PropertyChanged;
            if (propertyChanged == null)
                return;
            propertyChanged((object)this, propertyChangedEventArgs);
        }

        private void ViewCollectionChanged(object s, NotifyCollectionChangedEventArgs args)
        {
            NotifyCollectionChangedEventHandler collectionChanged = this.CollectionChanged;
            if (collectionChanged == null)
                return;
            collectionChanged((object)this, args);
        }

        private void SourceCollectionChanged(object s, NotifyCollectionChangedEventArgs args)
        {
            lock (this._gate)
            {
                if (this.IsRead(args)) return;
                this._read = null;
                this.Apply(args);
            }
        }

        private void Apply(NotifyCollectionChangedEventArgs args)
        {
            if (args.Action == NotifyCollectionChangedAction.Add)
            {
                var rows = args.NewItems!.OfType<T>().Where(x => this._filter(x)).ToList();
                // A view can be ahead of its queued notices. Trust its decision at insertion.
                bool appended = args is not ViewOnlyAdd && (this._internal is IClassifiesAppends
                    || args.NewStartingIndex >= 0 && args.NewStartingIndex + args.NewItems!.Count == this._internal.Count);
                if (this._comparer == null)
                    this._filtered.InsertRange(rows, appended);
                else
                    foreach (T item in rows)
                        this._filtered.InsertSortedFromSource(item, this._comparer, appended);
            }
            else if (args.Action == NotifyCollectionChangedAction.Remove)
            {
                foreach (T obj in args.OldItems.OfType<T>().Where<T>((Func<T, bool>)(x => this._filter(x))))
                    this._filtered.Remove(obj);
            }
            else if (args.Action == NotifyCollectionChangedAction.Replace)
            {
                if (this._comparer != null)
                {
                    for (int index = 0; index < args.NewItems.Count; ++index)
                    {
                        T oldItem = (T)args.OldItems[index];
                        int oldIndex = this._filtered.IndexOf(oldItem);
                        if (oldIndex >= 0)
                            this._filtered.RemoveAt(oldIndex);
                        T newItem = (T)args.NewItems[index];
                        if (this._filter(newItem))
                            this._filtered.InsertSorted(newItem, this._comparer);
                    }
                }
                else
                {
                    // Locate the row by the OLD value, exactly as the sorted branch above does. Looking it up by the
                    // NEW value cannot work: the new value is by construction not in the view yet, so the lookup
                    // missed and every in-place update to a record-shaped row was silently dropped — the view kept
                    // rendering the stale row and nothing was raised to tell a bound page otherwise.
                    for (int index1 = 0; index1 < args.NewItems.Count; ++index1)
                    {
                        T oldItem = (T)args.OldItems[index1];
                        int oldIndex = this._filtered.IndexOf(oldItem);
                        T newItem = (T)args.NewItems[index1];
                        if (this._filter(newItem))
                        {
                            // In place when the row is already on screen — an unsorted view must not reorder, and
                            // assigning through the indexer raises Replace, which is what re-renders the binding.
                            if (oldIndex >= 0)
                                this._filtered[oldIndex] = newItem;
                            else
                                this._filtered.Add(newItem);
                        }
                        else if (oldIndex >= 0)
                        {
                            // It no longer matches: leaving it visible is the same staleness as dropping the update.
                            this._filtered.RemoveAt(oldIndex);
                        }
                    }
                }
            }
            else
            {
                if (args.Action != NotifyCollectionChangedAction.Reset)
                    return;
                this._filtered.Clear();
                IEnumerable<T> filtered = this._internal.Where<T>((Func<T, bool>)(x => this._filter(x)));
                if (this._comparer != null) filtered = filtered.OrderBy(x => x, this._comparer);
                this._filtered.InsertRange(filtered.ToList());
            }
        }

        /// <summary>
        /// Copies the elements of the collection to an <see cref="Array"/>, starting at a particular index.
        /// </summary>
        /// <param name="array">The destination array.</param>
        /// <param name="index">The zero-based index in <paramref name="array"/> at which copying begins.</param>
        public void CopyTo(Array array, int index) => ((ICollection)this._filtered).CopyTo(array, index);

        /// <summary>
        /// Gets a value indicating whether access to the collection is synchronized (thread safe).
        /// </summary>
        public bool IsSynchronized => ((ICollection)this._filtered).IsSynchronized;

        /// <summary>
        /// Gets an object that can be used to synchronize access to the collection.
        /// </summary>
        public object SyncRoot => ((ICollection)this._filtered).SyncRoot;

        /// <summary>
        /// Adds an item to the collection.
        /// </summary>
        /// <param name="value">The object to add.</param>
        /// <returns>The position into which the new element was inserted.</returns>
        public int Add(object value) => ((IList)this._filtered).Add(value);

        /// <summary>
        /// Determines whether the collection contains a specific value.
        /// </summary>
        /// <param name="value">The object to locate.</param>
        /// <returns><c>true</c> if <paramref name="value"/> is found; otherwise, <c>false</c>.</returns>
        public bool Contains(object value) => ((IList)this._filtered).Contains(value);

        /// <summary>
        /// Determines the index of a specific value in the collection.
        /// </summary>
        /// <param name="value">The object to locate.</param>
        /// <returns>The index of <paramref name="value"/> if found; otherwise, -1.</returns>
        public int IndexOf(object value) => ((IList)this._filtered).IndexOf(value);

        /// <summary>
        /// Inserts an item at the specified index.
        /// </summary>
        /// <param name="index">The zero-based index at which <paramref name="value"/> should be inserted.</param>
        /// <param name="value">The object to insert.</param>
        public void Insert(int index, object value) => ((IList)this._filtered).Insert(index, value);

        /// <summary>
        /// Removes the first occurrence of a specific object from the collection.
        /// </summary>
        /// <param name="value">The object to remove.</param>
        public void Remove(object value) => ((IList)this._filtered).Remove(value);

        /// <summary>
        /// Gets a value indicating whether the collection has a fixed size.
        /// </summary>
        public bool IsFixedSize => ((IList)this._filtered).IsFixedSize;

        bool IList.IsReadOnly => false;

        object IList.this[int index]
        {
            get => (object)this[index];
            set => this[index] = (T)value;
        }

        /// <summary>
        /// Adds an item to the filtered collection.
        /// </summary>
        /// <param name="item">The item to add.</param>
        public void Add(T item) => this._filtered.Add(item);

        /// <summary>
        /// Removes all items from the filtered collection.
        /// </summary>
        public void Clear() => this._filtered.Clear();

        /// <summary>
        /// Determines whether the filtered collection contains a specific item.
        /// </summary>
        /// <param name="item">The item to locate.</param>
        /// <returns><c>true</c> if <paramref name="item"/> is found; otherwise, <c>false</c>.</returns>
        public bool Contains(T item) => this._filtered.Contains(item);

        /// <summary>
        /// Copies the elements of the filtered collection to an array, starting at a particular index.
        /// </summary>
        /// <param name="array">The destination array.</param>
        /// <param name="index">The zero-based index in <paramref name="array"/> at which copying begins.</param>
        public void CopyTo(T[] array, int index) => this._filtered.CopyTo(array, index);

        /// <summary>
        /// Returns an enumerator that iterates through the filtered collection.
        /// </summary>
        /// <returns>An enumerator for the filtered collection.</returns>
        public IEnumerator<T> GetEnumerator()
        {
            foreach (T obj in this._filtered)
                yield return obj;
        }

        /// <summary>
        /// Determines the index of a specific item in the filtered collection.
        /// </summary>
        /// <param name="item">The item to locate.</param>
        /// <returns>The index of <paramref name="item"/> if found; otherwise, -1.</returns>
        public int IndexOf(T item) => this._filtered.IndexOf(item);

        /// <summary>
        /// Inserts an item at the specified index in the filtered collection.
        /// </summary>
        /// <param name="index">The zero-based index at which <paramref name="item"/> should be inserted.</param>
        /// <param name="item">The item to insert.</param>
        public void Insert(int index, T item) => this._filtered.Insert(index, item);

        /// <summary>
        /// Removes the first occurrence of a specific item from the filtered collection.
        /// </summary>
        /// <param name="item">The item to remove.</param>
        /// <returns><c>true</c> if the item was successfully removed; otherwise, <c>false</c>.</returns>
        public bool Remove(T item) => this._filtered.Remove(item);

        /// <summary>
        /// Removes the item at the specified index from the filtered collection.
        /// </summary>
        /// <param name="index">The zero-based index of the item to remove.</param>
        public void RemoveAt(int index) => this._filtered.RemoveAt(index);

        /// <summary>
        /// Gets the number of elements in the filtered collection.
        /// </summary>
        public int Count => this._filtered.Count;

        bool ICollection<T>.IsReadOnly => false;

        /// <summary>
        /// Gets or sets the element at the specified index in the filtered collection.
        /// </summary>
        /// <param name="index">The zero-based index of the element to get or set.</param>
        /// <returns>The element at the specified index.</returns>
        public T this[int index]
        {
            get => this._filtered[index];
            set => this._filtered[index] = value;
        }

        /// <summary>
        /// Occurs when a property value changes.
        /// </summary>
        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>
        /// Moves the item at the specified old index to the specified new index.
        /// </summary>
        /// <param name="oldIndex">The zero-based index of the item to move.</param>
        /// <param name="newIndex">The zero-based index to move the item to.</param>
        public void Move(int oldIndex, int newIndex) => this._filtered.Move(oldIndex, newIndex);

        /// <summary>
        /// Occurs when the collection changes.
        /// </summary>
        public event NotifyCollectionChangedEventHandler CollectionChanged;

        IEnumerator IEnumerable.GetEnumerator() => (IEnumerator)this.GetEnumerator();

        /// <summary>
        /// Unsubscribes from the source collection's change notifications.
        /// </summary>
        public void Dispose()
        {
            if (!(this._internal is INotifyCollectionChanged collectionChanged))
                return;
            collectionChanged.CollectionChanged -= new NotifyCollectionChangedEventHandler(this.SourceCollectionChanged);
        }
    }

    /// <summary>
    /// Provides extension methods for collections and string formatting utilities.
    /// </summary>
    public static class Extensions
    {
        /// <summary>
        /// Adds all elements from <paramref name="other"/> to the end of the list.
        /// </summary>
        /// <typeparam name="T">The type of elements in the list.</typeparam>
        /// <param name="list">The target list to add elements to.</param>
        /// <param name="other">The elements to add.</param>
        public static void AddRange<T>(this IList<T> list, IEnumerable<T> other)
        {
            if (list is List<T> objList)
            {
                objList.AddRange(other);
            }
            else
            {
                foreach (T obj in other)
                    list.Add(obj);
            }
        }

        /// <summary>
        /// Enumerates the list by index, gracefully stopping on index-out-of-range or concurrent modification errors.
        /// </summary>
        /// <typeparam name="T">The type of elements in the list.</typeparam>
        /// <param name="list">The list to enumerate.</param>
        /// <returns>An enumerable sequence of elements from the list.</returns>
        public static IEnumerable<T> For<T>(this IReadOnlyList<T> list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    T item = default(T);
                    bool isOk = true;
                    try
                    {
                        item = list[i];
                    }
                    catch
                    {
                        isOk = false;
                    }

                    if (isOk)
                        yield return item;
                    else yield break;
                }
            }

        /// <summary>
        /// Enumerates the list by index with an optional filter, gracefully stopping on index-out-of-range or concurrent modification errors.
        /// </summary>
        /// <typeparam name="T">The type of elements in the list.</typeparam>
        /// <param name="list">The list to enumerate.</param>
        /// <param name="filter">An optional predicate to filter elements. If <c>null</c>, all elements are returned.</param>
        /// <returns>An enumerable sequence of elements from the list that match the filter.</returns>
        public static IEnumerable<T> For<T>(this IReadOnlyList<T> list, Predicate<T>? filter)
        {
            for (int i = 0; i < list.Count; i++)
            {
                T item = default(T);
                bool isOk = true;
                try
                {
                    item = list[i];
                }
                // ONLY the index race a concurrent shrink causes — the documented "graceful stop".
                // The previous bare catch swallowed EVERY exception (a throwing indexer, OOM, anything)
                // and silently truncated the render — 2026-08-11 UI review, F5.2.
                catch (ArgumentOutOfRangeException)
                {
                    isOk = false;
                }
                catch (IndexOutOfRangeException)
                {
                    isOk = false;
                }

                if (isOk && (filter == null || filter(item)))
                    yield return item;
                else if (!isOk)
                    yield break;
            }
        }

        private static readonly CultureInfo EN_US = new CultureInfo("en-US");

        /// <summary>
        /// Returns a debug-friendly representation of the string with escaped newlines and tabs, or "null" if the string is <c>null</c>.
        /// </summary>
        /// <param name="s">The string to format.</param>
        /// <returns>A debug-friendly string representation.</returns>
        public static string ToDebugString(this string s)
        {
            return s == null ? "null" : s.Replace("\n", "\\n").Replace("\t", "\\t");
        }

        /// <summary>
        /// Formats the double value as a JavaScript-compatible string using en-US culture.
        /// </summary>
        /// <param name="value">The value to format.</param>
        /// <returns>The formatted string.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string AsJs(this double value)
        {
            return $"{value.ToString(EN_US)}";
        }

        /// <summary>
        /// Formats the integer value as a CSS pixel string (e.g., "42px").
        /// </summary>
        /// <param name="value">The value to format.</param>
        /// <returns>The formatted pixel string.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string AsPx(this int value)
        {
            return $"{value}px";
        }

        /// <summary>
        /// Formats the double value as a CSS pixel string using en-US culture (e.g., "3.14px").
        /// </summary>
        /// <param name="value">The value to format.</param>
        /// <returns>The formatted pixel string.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string AsPx(this double value)
        {
            return $"{value.ToString(EN_US)}px";
        }

        /// <summary>
        /// Formats the nullable double value as a CSS pixel string using en-US culture, defaulting to 0 if <c>null</c>.
        /// </summary>
        /// <param name="value">The value to format.</param>
        /// <returns>The formatted pixel string.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string AsPx(this double? value)
        {
            return $"{(value??0).ToString(EN_US)}px";
        }
    }
}
