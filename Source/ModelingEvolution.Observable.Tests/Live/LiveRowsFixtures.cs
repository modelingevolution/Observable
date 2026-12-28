using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ModelingEvolution.Observable.Tests.Live;

/// <summary>A stored row: ordered by rank, asked for by group.</summary>
public sealed record Item(int Key, string Group, int Rank, long Timestamp) : IStoredRow<int>
{
    public RowChange<int, Item> Change => new(Key, this, Timestamp);

    public static RowChange<int, Item> Gone(int key, long timestamp) => new(key, null, timestamp);
}

/// <summary>The view-model of an item. It remembers the timestamps it was given.</summary>
public sealed class ItemView : IRowView<Item>, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public int Id { get; private set => Set(ref field, value); }
    public string Group { get; private set => Set(ref field, value); } = "";
    public int Rank { get; private set => Set(ref field, value); }
    public List<long> Applied { get; } = [];
    public Action<Item>? BeforeApply { get; init; }

    public void Apply(Item row)
    {
        BeforeApply?.Invoke(row);
        Applied.Add(row.Timestamp);
        Id = row.Key;
        Group = row.Group;
        Rank = row.Rank;
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}

/// <summary>The items of one group, or all of them, by rank and key.</summary>
public sealed class ItemQuery(string? group, Func<long, Task<IReadOnlyList<Item>>> read) : IRowQuery<Item>
{
    /// <summary>Reads what is in the table when it is asked.</summary>
    public ItemQuery(string? group, ItemTable table) : this(group, t => Task.FromResult(table.Read(group, t))) { }

    public Action<Item>? BeforeContains { get; init; }

    public bool Contains(Item row)
    {
        BeforeContains?.Invoke(row);
        return group is null || row.Group == group;
    }

    public int Compare(Item a, Item b) => (a.Rank, a.Key).CompareTo((b.Rank, b.Key));

    public Task<IReadOnlyList<Item>> ReadAsync(long timestamp, CancellationToken ct) => read(timestamp).WaitAsync(ct);
}

/// <summary>The table the items are stored in, and the feed of its changes. To commit and to publish are two steps.</summary>
public sealed class ItemTable
{
    private readonly Dictionary<int, Item> _rows = [];

    public ItemTable(params Item[] stored)
    {
        foreach (var row in stored) _rows.Add(row.Key, row);
        Feed = new RowFeed<int, Item>(stored.Length == 0 ? null : stored.Max(row => row.Timestamp));
    }

    public RowFeed<int, Item> Feed { get; }

    public void Commit(params RowChange<int, Item>[] changes)
    {
        foreach (var change in changes)
            if (change.Row is { } row) _rows[change.Key] = row;
            else _rows.Remove(change.Key);
    }

    public void Publish(params RowChange<int, Item>[] changes) => Feed.Publish(changes.Max(change => change.Timestamp), changes);

    public void Store(params RowChange<int, Item>[] changes)
    {
        Commit(changes);
        Publish(changes);
    }

    public IReadOnlyList<Item> Read(string? group, long timestamp = long.MaxValue)
        => _rows.Values.Where(row => row.Timestamp <= timestamp && (group is null || row.Group == group)).ToList();
}

/// <summary>The thread of a screen, by hand: what is posted waits until the test runs it.</summary>
public sealed class Screen : SynchronizationContext
{
    private readonly Queue<(SendOrPostCallback Call, object? State)> _posted = new();

    public bool HasWork { get { lock (_posted) return _posted.Count > 0; } }

    public override void Post(SendOrPostCallback d, object? state)
    {
        lock (_posted) _posted.Enqueue((d, state));
    }

    public T Do<T>(Func<T> work)
    {
        var before = Current;
        SetSynchronizationContext(this);
        try { return work(); }
        finally { SetSynchronizationContext(before); }
    }

    public void RunOne()
    {
        (SendOrPostCallback Call, object? State) next;
        lock (_posted) next = _posted.Dequeue();
        Do(() => { next.Call(next.State); return true; });
    }

    public void RunAll()
    {
        while (HasWork) RunOne();
    }

    /// <summary>Shows a question whose rows are there at once.</summary>
    public void Show<TView>(LiveRows<int, Item, TView> live, IRowQuery<Item> query) where TView : class, IRowView<Item>
    {
        var shown = Do(() => live.ShowAsync(query));
        RunAll();
        Assert.True(shown.IsCompleted);
        shown.GetAwaiter().GetResult();
    }
}
