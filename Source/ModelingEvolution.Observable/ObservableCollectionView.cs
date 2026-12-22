using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;

namespace ModelingEvolution.Observable;

/// <summary>
/// Observable collection view that transforms items from <typeparamref name="TSrc"/> to <typeparamref name="TDst"/> with optional filtering.
/// Propagates collection change notifications from the source collection.
/// The view keeps ONE converted item per source item for as long as that source item is in the source:
/// filter changes, comparer changes and merges re-use it, so the converter runs once per source item added.
/// A source item is identified by reference; a value-type source item by value equality.
/// The view shows the source's order under a filter too: an item inserted, moved or replaced in the source stands at its own place among the
/// visible items, and a source reset keeps the filter.
/// A source notice is applied as it is said: one item's notice runs the filter for that item and says one change. Only a filter, a comparer and a
/// source reset compare the whole list.
/// </summary>
/// <typeparam name="TDst">The destination (view-model) item type, must implement <see cref="IViewFor{TSrc}"/> and <see cref="IEquatable{TDst}"/>.</typeparam>
/// <typeparam name="TSrc">The source item type.</typeparam>
public class ObservableCollectionView<TDst, TSrc> :
    IClassifiesAppends,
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
    private readonly ViewRows<TDst> _filtered;
    private Predicate<TDst>? _filter;
    private IComparer<TDst>? _comparer;

    // The source as its notices said it: each item's row, and whether the view shows it. And the one row of each source item.
    private readonly List<Slot> _slots = [];
    private readonly Dictionary<SourceKey, Kept> _kept = [];
    private bool _nothingHeard;       // no notice since the source was read
    private bool _outOfStep = true;   // the slots or the visible rows may be wrong: the next change or filter reads the source

    // The view's own gate: one change at a time. What a change says waits in _toSay and is said after the gate is left, in the order the changes
    // were made, by one thread at a time. Readers take nothing. The source's gate is never taken: a listener of the source may wait, on the
    // writer's thread, for the very thread that changes the filter or makes a view.
    private readonly object _gate = new();
    private readonly Queue<Notice> _toSay = new();
    private readonly Action<NotifyCollectionChangedEventArgs> _hear;
    private bool _saying;

    /// <summary>Initializes a new instance that projects and observes the given source list.</summary>
    /// <param name="convertItem">Function that converts a source item to a destination item.</param>
    /// <param name="src">The source list, which must implement <see cref="INotifyCollectionChanged"/>.</param>
    public ObservableCollectionView(Func<TSrc, TDst> convertItem, IList<TSrc> src)
    {
        if (src is not INotifyCollectionChanged source)
            throw new ArgumentException("src must implement INotifyCollectionChanged");
        _convertItem = convertItem;
        _internal = src;
        _filtered = new ViewRows<TDst>();
        _hear = Hear;
        lock (_gate)
        {
            // Listens first and reads then: a change made in between is read, and its notice, which waits at the gate, is known.
            source.CollectionChanged += OnSourceChanged;
            CompareAll();
        }
        _filtered.CollectionChanged += (_, e) =>
        {
            if (CollectionChanged is { } listeners) _toSay.Enqueue(new Notice(listeners, null, e));
        };
        ((INotifyPropertyChanged)_filtered).PropertyChanged += (_, e) =>
        {
            if (PropertyChanged is { } listeners) _toSay.Enqueue(new Notice(null, listeners, e));
        };
    }

    // ── the filter and the order

    /// <summary>Gets or sets the filter predicate. Returns <c>null</c> when no filter is active. Setting to <c>null</c> removes the filter.</summary>
    public Predicate<TDst> Filter
    {
        get => _filter!;
        set => Change(() =>
        {
            _filter = value;
            CompareAll();
        });
    }

    /// <summary>Gets a value indicating whether a filter is currently active.</summary>
    public bool IsFiltered => _filter != null;

    /// <summary>Gets or sets the comparer used to keep the view sorted. Returns <c>null</c> when no sort is active. Setting to <c>null</c> restores source/insertion order.</summary>
    public IComparer<TDst> Comparer
    {
        get => _comparer!;
        set => Change(() =>
        {
            _comparer = value;
            CompareAll();
        });
    }

    /// <summary>Gets a value indicating whether a sort comparer is currently active.</summary>
    public bool IsSorted => _comparer != null;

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

    /// <summary>
    /// Says <paramref name="item"/> again where it stands (a Replace of the item by itself): something a screen lays it out by changed, its height
    /// for one. Nothing when the view does not show it.
    /// </summary>
    public void Refresh(TDst item) => Change(() =>
    {
        int at = ShownAt(KeyOf(item));
        if (at >= 0) _filtered[at] = item;
    });

    // ── what the source says

    private void OnSourceChanged(object? sender, NotifyCollectionChangedEventArgs e) => Change(_hear, e);

    private void Hear(NotifyCollectionChangedEventArgs e)
    {
        // The first notice after the source was read may be of a change made just before: then the slots have it. An item replaced says itself again,
        // and a reset reads the source again.
        bool known = _nothingHeard && !_outOfStep
            && e.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Move
            && SlotsAreTheSource();
        _nothingHeard = false;
        if (known) return;
        bool whole = _outOfStep;
        _outOfStep = true;   // until the notice is through: a filter or a converter may throw
        if (whole || !Apply(e)) CompareAll();
        _outOfStep = false;
    }

    // A source range stays contiguous through filtering unless a comparer reorders it.
    private bool Apply(NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add when e.NewStartingIndex >= 0:
                bool appended = e is not ViewOnlyAdd && e.NewStartingIndex == _slots.Count;
                Added(e.NewStartingIndex, e.NewItems!, appended);
                return true;
            case NotifyCollectionChangedAction.Remove when e.OldStartingIndex >= 0:
                for (int i = 0; i < e.OldItems!.Count; i++) Removed(e.OldStartingIndex);
                return true;
            case NotifyCollectionChangedAction.Replace when e.NewStartingIndex >= 0 && e.NewItems!.Count == e.OldItems!.Count:
                for (int i = 0; i < e.NewItems.Count; i++) Replaced(e.NewStartingIndex + i, (TSrc)e.NewItems[i]!);
                return true;
            case NotifyCollectionChangedAction.Move when e.NewItems!.Count == 1:
                Moved(e.OldStartingIndex, e.NewStartingIndex);
                return true;
            default:
                return false;
        }
    }

    private void Added(int at, IList items, bool appended)
    {
        var range = _comparer is null && items.Count > 1 ? new List<TDst>(items.Count) : null;
        for (int i = 0; i < items.Count; i++)
        {
            Kept kept = Come((TSrc)items[i]!);
            bool shown = Passes(kept.Row);
            _slots.Insert(at + i, new Slot(kept, shown));
            if (!shown) continue;
            if (range is null) _filtered.InsertFromSource(PlaceOf(at + i), kept.Row, appended);
            else range.Add(kept.Row);
        }
        if (range is { Count: > 0 }) _filtered.InsertRange(range, appended, PlaceOf(at));
    }

    private void Removed(int at)
    {
        Slot slot = _slots[at];
        if (slot.Shown) _filtered.RemoveAt(StandsAt(at));
        _slots.RemoveAt(at);
        Go(slot.Kept);
    }

    // An item replaced by itself says it changed inside: its row is said again.
    private void Replaced(int at, TSrc src)
    {
        Slot was = _slots[at];
        int stood = was.Shown ? StandsAt(at) : -1;
        Kept kept = Come(src);
        Go(was.Kept);
        bool shown = Passes(kept.Row);
        _slots[at] = new Slot(kept, shown);
        switch (was.Shown, shown)
        {
            case (true, false):
                _filtered.RemoveAt(stood);
                break;
            case (false, true):
                _filtered.Insert(PlaceOf(at), kept.Row);
                break;
            case (true, true):
                _filtered[stood] = kept.Row;
                Shift(stood, PlaceOf(at));
                break;
        }
    }

    private void Moved(int from, int to)
    {
        Slot slot = _slots[from];
        int stood = slot.Shown ? StandsAt(from) : -1;
        _slots.RemoveAt(from);
        _slots.Insert(to, slot);
        if (slot.Shown) Shift(stood, PlaceOf(to));
    }

    private void Shift(int from, int to)
    {
        if (from != to) _filtered.Move(from, to);
    }

    private bool Passes(TDst row) => _filter is null || _filter(row);

    // The place among the visible rows that belongs to the row of the slot: as many as stand before it. In the source's order a count of the marks
    // up to the slot; with a comparer a comparison with every visible row, where equal rows stand in the source's order.
    private int PlaceOf(int at)
    {
        int place = 0;
        if (_comparer is null)
        {
            for (int i = 0; i < at; i++)
                if (_slots[i].Shown) place++;
            return place;
        }
        TDst row = _slots[at].Kept.Row;
        for (int i = 0; i < _slots.Count; i++)
        {
            if (i == at || !_slots[i].Shown) continue;
            int order = _comparer.Compare(_slots[i].Kept.Row, row);
            if (order < 0 || (order == 0 && i < at)) place++;
        }
        return place;
    }

    // Where the row of the slot stands now. Under a comparer it is looked for: what it is sorted by may have changed since.
    private int StandsAt(int at) => _comparer is null ? PlaceOf(at) : ShownAt(KeyOf(_slots[at].Kept.Row));

    private int ShownAt(SourceKey key)
    {
        for (int i = 0; i < ShownCount; i++)
            if (KeyOf(_filtered[i]).Equals(key)) return i;
        return -1;
    }

    // Not the collection's own Count: that remembers, for the thread, the list it counted, and so keeps rows alive that have gone.
    private int ShownCount => _filtered.Items.Count;

    // ── the whole list: at the start, at a reset, for another filter or order

    private bool SlotsAreTheSource()
    {
        if (_slots.Count != _internal.Count) return false;
        for (int i = 0; i < _slots.Count; i++)
            if (!KeyOf(_slots[i].Kept.Row).Equals(new SourceKey(_internal[i]))) return false;
        return true;
    }

    // The library's own collection is read as the one immutable list it published last, whatever a writer does meanwhile. A row whose item is still
    // there is kept.
    private void ReadSource()
    {
        List<Slot> before = [.. _slots];
        _slots.Clear();
        IList<TSrc> now = _internal is ObservableCollection<TSrc> own ? own.Items : _internal;
        for (int i = 0; i < now.Count; i++) _slots.Add(new Slot(Come(now[i]), false));
        for (int i = 0; i < before.Count; i++) Go(before[i].Kept);
        _nothingHeard = true;
    }

    // The filter is asked for every row, and the view is brought to the rows that pass, in the source's order (the comparer's when one is set), in
    // place. A row that stays is not touched. A newly visible suffix is one notice.
    private void CompareAll()
    {
        if (_outOfStep) ReadSource();
        _outOfStep = true;   // until it is through
        var target = new List<TDst>(_slots.Count);
        for (int i = 0; i < _slots.Count; i++)
        {
            Slot slot = _slots[i] with { Shown = Passes(_slots[i].Kept.Row) };
            _slots[i] = slot;
            if (slot.Shown) target.Add(slot.Kept.Row);
        }
        if (_comparer != null) target = target.OrderBy(x => x, _comparer).ToList();
        if (target.Count > 0) SyncFiltered(target);
        else if (ShownCount > 0) _filtered.Clear();
        _outOfStep = false;
    }

    private void SyncFiltered(List<TDst> target)
    {
        // A newly visible suffix needs one insert, even when the entire view was hidden.
        int first = 0;
        while (first < ShownCount && first < target.Count && KeyOf(_filtered[first]).Equals(KeyOf(target[first]))) first++;
        if (first == ShownCount)
        {
            _filtered.RevealTail(target, first);
            return;
        }

        var wanted = new Dictionary<SourceKey, int>(target.Count);
        for (int i = 0; i < target.Count; i++) wanted[KeyOf(target[i])] = i;
        var shown = new HashSet<SourceKey>(ShownCount);
        for (int i = 0; i < ShownCount; i++) shown.Add(KeyOf(_filtered[i]));

        for (int i = first; i < target.Count; i++)
        {
            SourceKey want = KeyOf(target[i]);
            // What stands here and is wanted neither here nor further down goes: replaced by the wanted item when that is new, else removed.
            while (i < ShownCount && !(wanted.TryGetValue(KeyOf(_filtered[i]), out int last) && last >= i))
            {
                if (shown.Add(want)) _filtered[i] = target[i];
                else _filtered.RemoveAt(i);
            }
            if (i < ShownCount && KeyOf(_filtered[i]).Equals(want)) continue;
            if (i >= ShownCount)
            {
                _filtered.RevealTail(target, i);
                return;
            }
            if (shown.Add(want))
            {
                _filtered.Insert(i, target[i]);
                continue;
            }
            // The wanted item is next: the one here moved down, to its own place. Else the wanted one moved up, to here.
            if (i + 1 < ShownCount && KeyOf(_filtered[i + 1]).Equals(want))
            {
                _filtered.Move(i, Math.Min(wanted[KeyOf(_filtered[i])], ShownCount - 1));
                continue;
            }
            int found = -1;
            for (int j = i + 2; j < ShownCount && found < 0; j++)
                if (KeyOf(_filtered[j]).Equals(want)) found = j;
            if (found >= 0) _filtered.Move(found, i);
            else _filtered.Insert(i, target[i]);
        }
        while (ShownCount > target.Count)
            _filtered.RemoveAt(ShownCount - 1);
    }

    // ── one row for each source item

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

    /// <summary>The one row of a source item, and how many times the item stands in the source.</summary>
    private sealed class Kept(TDst row)
    {
        public TDst Row { get; } = row;
        public int Copies { get; set; }
    }

    private readonly record struct Slot(Kept Kept, bool Shown);

    private static SourceKey KeyOf(TDst dst) => new(dst.Source);

    /// <summary>The row of a source item that comes; the converter runs only when the item does not stand in the source already.</summary>
    private Kept Come(TSrc src)
    {
        var key = new SourceKey(src);
        if (!_kept.TryGetValue(key, out Kept? kept)) _kept.Add(key, kept = new Kept(_convertItem(src)));
        kept.Copies++;
        return kept;
    }

    private void Go(Kept kept)
    {
        if (--kept.Copies == 0) _kept.Remove(KeyOf(kept.Row));
    }

    // ── one change at a time, said after the gate is left

    /// <summary>Something to say, and those who listened when it happened: one who starts to listen later has read the view with the change in it.</summary>
    private readonly record struct Notice(NotifyCollectionChangedEventHandler? Collection, PropertyChangedEventHandler? Property, EventArgs Args);

    private void Change(Action change) => Change(static act => act(), change);

    // The view changed by its own members: the next notice of the source brings it back.
    private void Edit(Action edit) => Change(() =>
    {
        _outOfStep = true;
        edit();
    });

    private void Change<T>(Action<T> change, T with)
    {
        lock (_gate) change(with);
        Say();
    }

    // A thread that finds another one saying leaves its own to it; so does a listener that changes the view.
    private void Say()
    {
        while (true)
        {
            Notice next;
            lock (_gate)
            {
                if (_saying || _toSay.Count == 0) return;
                next = _toSay.Dequeue();
                _saying = true;
            }
            try
            {
                if (next.Args is NotifyCollectionChangedEventArgs change) next.Collection?.Invoke(this, change);
                else next.Property?.Invoke(this, (PropertyChangedEventArgs)next.Args);
            }
            finally
            {
                lock (_gate) _saying = false;
            }
        }
    }

    // ── the list itself, read and edited by its own members

    /// <summary>Copies the elements to an array, starting at the specified index.</summary>
    /// <param name="array">The destination array.</param>
    /// <param name="index">The zero-based index in <paramref name="array"/> at which copying begins.</param>
    public void CopyTo(Array array, int index) => ((ICollection)this._filtered).CopyTo(array, index);

    /// <summary>Gets a value indicating whether access to the collection is synchronized.</summary>
    public bool IsSynchronized => ((ICollection)this._filtered).IsSynchronized;

    /// <summary>The gate the view changes under. Who reads the view and starts to listen while holding it is told of every later change and of none
    /// that is in what it read.</summary>
    public object SyncRoot => this._gate;

    /// <summary>Adds an item to the collection.</summary>
    /// <param name="value">The item to add.</param>
    /// <returns>The index at which the item was added.</returns>
    public int Add(object value)
    {
        int at = -1;
        this.Edit(() => at = ((IList)this._filtered).Add(value));
        return at;
    }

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
    public void Insert(int index, object value) => this.Edit(() => ((IList)this._filtered).Insert(index, value));

    /// <summary>Removes the first occurrence of the specified value.</summary>
    /// <param name="value">The value to remove.</param>
    public void Remove(object value) => this.Edit(() => ((IList)this._filtered).Remove(value));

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
    public void Add(TDst item) => this.Edit(() => this._filtered.Add(item));

    /// <summary>Removes all items from the view.</summary>
    public void Clear() => this.Edit(this._filtered.Clear);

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
    public void Insert(int index, TDst item) => this.Edit(() => this._filtered.Insert(index, item));

    /// <summary>Removes the first occurrence of the specified item.</summary>
    /// <param name="item">The item to remove.</param>
    /// <returns><c>true</c> if the item was removed; otherwise, <c>false</c>.</returns>
    public bool Remove(TDst item)
    {
        bool removed = false;
        this.Edit(() => removed = this._filtered.Remove(item));
        return removed;
    }

    /// <summary>Removes the item at the specified index.</summary>
    /// <param name="index">The zero-based index of the item to remove.</param>
    public void RemoveAt(int index) => this.Edit(() => this._filtered.RemoveAt(index));

    /// <summary>Gets the number of elements in the view.</summary>
    public int Count => this._filtered.Count;

    bool ICollection<TDst>.IsReadOnly => false;

    /// <summary>Gets or sets the element at the specified index.</summary>
    public TDst this[int index]
    {
        get => this._filtered[index];
        set => this.Edit(() => this._filtered[index] = value);
    }

    /// <summary>Occurs when a property value changes.</summary>
    public event PropertyChangedEventHandler PropertyChanged;

    /// <summary>Moves an item from one index to another.</summary>
    /// <param name="oldIndex">The zero-based index of the item to move.</param>
    /// <param name="newIndex">The zero-based destination index.</param>
    public void Move(int oldIndex, int newIndex) => this.Edit(() => this._filtered.Move(oldIndex, newIndex));

    /// <summary>Occurs when the collection changes.</summary>
    public event NotifyCollectionChangedEventHandler CollectionChanged;

    IEnumerator IEnumerable.GetEnumerator() => (IEnumerator)this.GetEnumerator();

    /// <summary>Unsubscribes from source collection change notifications.</summary>
    public void Dispose() => ((INotifyCollectionChanged)_internal).CollectionChanged -= OnSourceChanged;
}
