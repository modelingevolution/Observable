using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.ComponentModel;

namespace ModelingEvolution.Observable;

/// <summary>
/// Observable collection view that transforms items from <typeparamref name="TSrc"/> to <typeparamref name="TDst"/> with optional filtering.
/// Propagates collection change notifications from the source collection.
/// The view keeps ONE converted item per source item for as long as that source item is in the source:
/// filter changes, comparer changes and merges re-use it, so the converter runs once per source item added.
/// A source item is identified by reference; a value-type source item by value equality.
/// </summary>
/// <typeparam name="TDst">The destination (view-model) item type, must implement <see cref="IViewFor{TSrc}"/> and <see cref="IEquatable{TDst}"/>.</typeparam>
/// <typeparam name="TSrc">The source item type.</typeparam>
public class ObservableCollectionView<TDst, TSrc> :
    IObservableCollectionView<TDst, TSrc>,
    INotifyCollectionChanged,
    INotifyPropertyChanged,
    IList<TDst>,
    ICollection<TDst>,
    IEnumerable<TDst>,
    IEnumerable,
    IList,
    ICollection,
    IReadOnlyList<TDst>,
    IReadOnlyCollection<TDst>,
    IDisposable
    where TDst : IViewFor<TSrc>, IEquatable<TDst>
{
    private readonly Func<TSrc, TDst> _convertItem;
    private readonly IList<TSrc> _internal;
    private readonly ObservableCollection<TDst> _filtered;
    private readonly ConcurrentDictionary<SourceKey, TDst> _kept = new();
    private Predicate<TDst> _filter;
    private IComparer<TDst> _comparer;
    private static readonly Predicate<TDst> _trueFilter = (Predicate<TDst>)(x => true);

    /// <summary>Gets or sets the filter predicate. Returns <c>null</c> when no filter is active. Setting to <c>null</c> removes the filter.</summary>
    public Predicate<TDst> Filter
    {
        get => !(this._filter == ObservableCollectionView<TDst, TSrc>._trueFilter) ? this._filter : (Predicate<TDst>)null;
        set
        {
            this._filter = value == null ? ObservableCollectionView<TDst, TSrc>._trueFilter : value;
            this.Resort();
        }
    }

    /// <summary>Gets or sets the comparer used to keep the view sorted. Returns <c>null</c> when no sort is active. Setting to <c>null</c> restores source/insertion order.</summary>
    public IComparer<TDst> Comparer
    {
        get => this._comparer;
        set
        {
            this._comparer = value;
            this.Resort();
        }
    }

    /// <summary>Gets a value indicating whether a sort comparer is currently active.</summary>
    public bool IsSorted => this._comparer != null;

    /// <summary>Sorts the view by the given key.</summary>
    /// <param name="key">The key selector.</param>
    /// <param name="descending">When <c>true</c>, sorts descending; otherwise ascending.</param>
    public void SortBy<TKey>(Func<TDst, TKey> key, bool descending = false)
    {
        Comparer<TKey> keyComparer = Comparer<TKey>.Default;
        this.Comparer = Comparer<TDst>.Create((a, b) =>
            descending ? keyComparer.Compare(key(b), key(a)) : keyComparer.Compare(key(a), key(b)));
    }

    /// <summary>Adds a secondary sort key, applied when the primary (and any previously added) keys compare equal.</summary>
    /// <param name="key">The key selector.</param>
    /// <param name="descending">When <c>true</c>, sorts descending; otherwise ascending.</param>
    public void ThenBy<TKey>(Func<TDst, TKey> key, bool descending = false)
    {
        Comparer<TKey> keyComparer = Comparer<TKey>.Default;
        IComparer<TDst> next = Comparer<TDst>.Create((a, b) =>
            descending ? keyComparer.Compare(key(b), key(a)) : keyComparer.Compare(key(a), key(b)));
        IComparer<TDst> previous = this._comparer;
        this.Comparer = previous == null
            ? next
            : Comparer<TDst>.Create((a, b) =>
            {
                int result = previous.Compare(a, b);
                return result != 0 ? result : next.Compare(a, b);
            });
    }

    /// <summary>Identity of a source item: by reference for a reference type, by value for a value type.</summary>
    private readonly struct SourceKey(TSrc item) : IEquatable<SourceKey>
    {
        private TSrc Item { get; } = item;

        private static readonly IEqualityComparer<TSrc> Identity = typeof(TSrc).IsValueType
            ? EqualityComparer<TSrc>.Default
            : (IEqualityComparer<TSrc>)(object)ReferenceEqualityComparer.Instance;

        public bool Equals(SourceKey other) => Identity.Equals(Item, other.Item);
        public override bool Equals(object? obj) => obj is SourceKey other && Equals(other);
        public override int GetHashCode() => Item is null ? 0 : Identity.GetHashCode(Item);
    }

    /// <summary>The item kept for <paramref name="src"/>; the converter runs only when none is kept yet.</summary>
    private TDst Keep(TSrc src) => _kept.GetOrAdd(new SourceKey(src), _ => _convertItem(src));

    /// <summary>Drops the item kept for <paramref name="src"/> unless the source still holds it (it may be there twice).</summary>
    private void Release(TSrc src)
    {
        var key = new SourceKey(src);
        foreach (TSrc item in _internal)
            if (key.Equals(new SourceKey(item)))
                return;
        _kept.TryRemove(key, out _);
    }

    /// <summary>Drops every kept item whose source item is no longer in the source.</summary>
    private void ReleaseAllRemoved()
    {
        var present = new HashSet<SourceKey>(_internal.Select(x => new SourceKey(x)));
        foreach (SourceKey key in _kept.Keys)
            if (!present.Contains(key))
                _kept.TryRemove(key, out _);
    }

    private void Resort()
    {
        if (_comparer == null)
            Merge();
        else
            SyncFiltered(VisibleSorted().ToList());
        // A writer may have removed an item this walk still Kept from its snapshot: drop it now.
        ReleaseAllRemoved();
    }

    /// <summary>The kept items of the whole source that pass the filter, in comparer order.</summary>
    private IEnumerable<TDst> VisibleSorted() => _internal.Select(Keep).Where(x => _filter(x)).OrderBy(x => x, _comparer);

    private static bool IsSourceOf(TDst dst, TSrc src) => ReferenceEquals(dst.Source, src);

    private void SyncFiltered(List<TDst> target)
    {
        for (int i = 0; i < target.Count; ++i)
        {
            if (i < _filtered.Count && IsSourceOf(_filtered[i], target[i].Source))
                continue;
            int found = -1;
            for (int j = i + 1; j < _filtered.Count; ++j)
            {
                if (IsSourceOf(_filtered[j], target[i].Source))
                {
                    found = j;
                    break;
                }
            }
            if (found >= 0)
                _filtered.Move(found, i);
            else
                _filtered.Insert(i, target[i]);
        }
        while (_filtered.Count > target.Count)
            _filtered.RemoveAt(_filtered.Count - 1);
    }

    private void Merge()
    {
        int index = 0;
        foreach (TSrc src in _internal)
        {
            TDst dst = Keep(src);
            if (index < _filtered.Count)
            {
                if (_filter(dst))
                {
                    if (!IsSourceOf(_filtered[index], src))
                        _filtered.Insert(index, dst);
                    ++index;
                }
                else if (IsSourceOf(_filtered[index], src))
                    _filtered.RemoveAt(index);
            }
            else if (_filter(dst))
            {
                _filtered.Add(dst);
                ++index;
            }
        }
        while (index < _filtered.Count)
            _filtered.RemoveAt(index);
    }

    /// <summary>Initializes a new instance that projects and observes the given source list.</summary>
    /// <param name="convertItem">Function that converts a source item to a destination item.</param>
    /// <param name="src">The source list, which must implement <see cref="INotifyCollectionChanged"/>.</param>
    public ObservableCollectionView(Func<TSrc, TDst> convertItem, IList<TSrc> src)
    {
        _convertItem = convertItem;
        _internal = src;
        _filtered = new ObservableCollection<TDst>();
        _filtered.AddRange(_internal.Select(Keep));
        if (src is not INotifyCollectionChanged collectionChanged)
            throw new ArgumentException("src must implement INotifyCollectionChanged");
        collectionChanged.CollectionChanged += OnSrcCollectionChangesOnCollectionChanged;
        _filtered.CollectionChanged += (_, e) => ViewCollectionChanged(e);
        ((INotifyPropertyChanged)_filtered).PropertyChanged += (_, e) => ViewPropertyChanged(e);
        _filter = _trueFilter;
    }

    private void OnSrcCollectionChangesOnCollectionChanged(object? s, NotifyCollectionChangedEventArgs e) => SourceCollectionChanged(e);

    private void ViewPropertyChanged(PropertyChangedEventArgs propertyChangedEventArgs) => PropertyChanged?.Invoke(this, propertyChangedEventArgs);

    private void ViewCollectionChanged(NotifyCollectionChangedEventArgs args) => CollectionChanged?.Invoke(this, args);

    /// <summary>Gets a value indicating whether a filter is currently active.</summary>
    public bool IsFiltered => Filter != null;

    private void SourceCollectionChanged(NotifyCollectionChangedEventArgs args)
    {
        switch (args.Action)
        {
            case NotifyCollectionChangedAction.Add:
                SourceAdded(args.NewItems!.OfType<TSrc>().ToArray(), args.NewStartingIndex);
                break;
            case NotifyCollectionChangedAction.Remove:
                SourceRemoved(args.OldItems!.OfType<TSrc>());
                break;
            case NotifyCollectionChangedAction.Replace:
                SourceReplaced(args.OldItems!.Cast<TSrc>().ToArray(), args.NewItems!.Cast<TSrc>().ToArray(), args.OldStartingIndex);
                break;
            case NotifyCollectionChangedAction.Reset:
                SourceReset();
                break;
        }
    }

    private void SourceAdded(TSrc[] added, int sourceIndex)
    {
        TDst[] visible = added.Select(Keep).Where(x => _filter(x)).ToArray();
        if (_comparer != null)
        {
            foreach (TDst dst in visible)
                _filtered.InsertSorted(dst, _comparer);
        }
        else if (IsFiltered || sourceIndex == _filtered.Count)
            _filtered.AddRange(visible);
        else
        {
            foreach (TDst dst in visible.Reverse())
                _filtered.Insert(sourceIndex, dst);
        }
    }

    private void SourceRemoved(IEnumerable<TSrc> removed)
    {
        foreach (TSrc oldSrc in removed)
        {
            if (_kept.TryGetValue(new SourceKey(oldSrc), out TDst? dst))
                _filtered.Remove(dst);
            Release(oldSrc);
        }
    }

    private void SourceReplaced(TSrc[] oldItems, TSrc[] newItems, int sourceIndex)
    {
        if (_comparer != null)
        {
            for (int index = 0; index < newItems.Length; ++index)
            {
                TSrc oldSrc = oldItems[index];
                int oldIndex = -1;
                for (int j = 0; j < _filtered.Count; ++j)
                {
                    if (IsSourceOf(_filtered[j], oldSrc))
                    {
                        oldIndex = j;
                        break;
                    }
                }
                if (oldIndex >= 0)
                    _filtered.RemoveAt(oldIndex);
                Release(oldSrc);
                TDst newDst = Keep(newItems[index]);
                if (_filter(newDst))
                    _filtered.InsertSorted(newDst, _comparer);
            }
        }
        else if (IsFiltered)
            throw new NotSupportedException();
        else
        {
            for (int index = 0; index < newItems.Length; ++index)
            {
                _filtered[index + sourceIndex] = Keep(newItems[index]);
                Release(oldItems[index]);
            }
        }
    }

    private void SourceReset()
    {
        _filtered.Clear();
        ReleaseAllRemoved();
        _filtered.AddRange(_comparer != null ? VisibleSorted() : _internal.Select(Keep));
    }

    /// <summary>Copies the elements to an array, starting at the specified index.</summary>
    /// <param name="array">The destination array.</param>
    /// <param name="index">The zero-based index in <paramref name="array"/> at which copying begins.</param>
    public void CopyTo(Array array, int index) => ((ICollection)this._filtered).CopyTo(array, index);

    /// <summary>Gets a value indicating whether access to the collection is synchronized.</summary>
    public bool IsSynchronized => ((ICollection)this._filtered).IsSynchronized;

    /// <summary>Gets an object that can be used to synchronize access to the collection.</summary>
    public object SyncRoot => ((ICollection)this._filtered).SyncRoot;

    /// <summary>Adds an item to the collection.</summary>
    /// <param name="value">The item to add.</param>
    /// <returns>The index at which the item was added.</returns>
    public int Add(object value) => ((IList)this._filtered).Add(value);

    /// <summary>Determines whether the collection contains the specified value.</summary>
    /// <param name="value">The value to locate.</param>
    /// <returns><c>true</c> if the value is found; otherwise, <c>false</c>.</returns>
    public bool Contains(object value) => ((IList)this._filtered).Contains(value);

    /// <summary>Returns the index of the specified value in the collection.</summary>
    /// <param name="value">The value to locate.</param>
    /// <returns>The zero-based index, or -1 if not found.</returns>
    public int IndexOf(object value) => ((IList)this._filtered).IndexOf(value);

    /// <summary>Inserts an item at the specified index.</summary>
    /// <param name="index">The zero-based index at which to insert.</param>
    /// <param name="value">The item to insert.</param>
    public void Insert(int index, object value) => ((IList)this._filtered).Insert(index, value);

    /// <summary>Removes the first occurrence of the specified value.</summary>
    /// <param name="value">The value to remove.</param>
    public void Remove(object value) => ((IList)this._filtered).Remove(value);

    /// <summary>Gets a value indicating whether the collection has a fixed size.</summary>
    public bool IsFixedSize => ((IList)this._filtered).IsFixedSize;

    bool IList.IsReadOnly => false;

    object IList.this[int index]
    {
        get => (object)this[index];
        set => this[index] = (TDst)value;
    }

    /// <summary>Adds an item to the view.</summary>
    /// <param name="item">The item to add.</param>
    public void Add(TDst item) => this._filtered.Add(item);

    /// <summary>Removes all items from the view.</summary>
    public void Clear() => this._filtered.Clear();

    /// <summary>Determines whether the view contains the specified item.</summary>
    /// <param name="item">The item to locate.</param>
    /// <returns><c>true</c> if the item is found; otherwise, <c>false</c>.</returns>
    public bool Contains(TDst item) => this._filtered.Contains(item);

    /// <summary>Copies the elements to a typed array, starting at the specified index.</summary>
    /// <param name="array">The destination array.</param>
    /// <param name="index">The zero-based index in <paramref name="array"/> at which copying begins.</param>
    public void CopyTo(TDst[] array, int index) => this._filtered.CopyTo(array, index);

    /// <summary>Returns an enumerator that iterates through the view.</summary>
    /// <returns>An enumerator for the view items.</returns>
    public IEnumerator<TDst> GetEnumerator()
    {
        foreach (TDst dst in this._filtered)
            yield return dst;
    }

    /// <summary>Returns the index of the specified item.</summary>
    /// <param name="item">The item to locate.</param>
    /// <returns>The zero-based index, or -1 if not found.</returns>
    public int IndexOf(TDst item) => this._filtered.IndexOf(item);

    /// <summary>Inserts an item at the specified index.</summary>
    /// <param name="index">The zero-based index at which to insert.</param>
    /// <param name="item">The item to insert.</param>
    public void Insert(int index, TDst item) => this._filtered.Insert(index, item);

    /// <summary>Removes the first occurrence of the specified item.</summary>
    /// <param name="item">The item to remove.</param>
    /// <returns><c>true</c> if the item was removed; otherwise, <c>false</c>.</returns>
    public bool Remove(TDst item) => this._filtered.Remove(item);

    /// <summary>Removes the item at the specified index.</summary>
    /// <param name="index">The zero-based index of the item to remove.</param>
    public void RemoveAt(int index) => this._filtered.RemoveAt(index);

    /// <summary>Gets the number of elements in the view.</summary>
    public int Count => this._filtered.Count;

    bool ICollection<TDst>.IsReadOnly => false;

    /// <summary>Gets or sets the element at the specified index.</summary>
    public TDst this[int index]
    {
        get => this._filtered[index];
        set => this._filtered[index] = value;
    }

    /// <summary>Occurs when a property value changes.</summary>
    public event PropertyChangedEventHandler PropertyChanged;

    /// <summary>Moves an item from one index to another.</summary>
    /// <param name="oldIndex">The zero-based index of the item to move.</param>
    /// <param name="newIndex">The zero-based destination index.</param>
    public void Move(int oldIndex, int newIndex) => this._filtered.Move(oldIndex, newIndex);

    /// <summary>Occurs when the collection changes.</summary>
    public event NotifyCollectionChangedEventHandler CollectionChanged;

    IEnumerator IEnumerable.GetEnumerator() => (IEnumerator)this.GetEnumerator();

    /// <summary>Unsubscribes from source collection change notifications and drops the kept items.</summary>
    public void Dispose()
    {
        ((INotifyCollectionChanged)_internal).CollectionChanged -= OnSrcCollectionChangesOnCollectionChanged;
        _kept.Clear();
    }
}