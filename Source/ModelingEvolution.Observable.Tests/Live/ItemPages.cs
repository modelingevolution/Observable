namespace ModelingEvolution.Observable.Tests.Live;

internal sealed class ItemPages(ItemTable table) : IPagedRowQuery<int, Item>
{
    public List<PageRequest<Item>> Pages { get; } = [];
    public List<int[]> Batches { get; } = [];
    public List<int> CountedAfter { get; } = [];
    public Func<PageRequest<Item>, Task<IReadOnlyList<Item>>>? ReadPage { get; set; }
    public Func<IReadOnlyCollection<int>, Task<IReadOnlyList<Item>>>? ReadKeys { get; set; }

    public Func<Item, Task<int>>? Count { get; set; }

    public bool Contains(Item row) => row.Group != "out";
    public int Compare(Item a, Item b) => (a.Rank, a.Key).CompareTo((b.Rank, b.Key));

    public Task<IReadOnlyList<Item>> ReadAsync(PageRequest<Item> page, CancellationToken ct)
    {
        Pages.Add(page);
        return (ReadPage?.Invoke(page) ?? Task.FromResult(Copy(page))).WaitAsync(ct);
    }

    public IReadOnlyList<Item> Copy(PageRequest<Item> page)
    {
        var rows = table.Read(null, page.Timestamp).Where(Contains).OrderBy(row => (row.Rank, row.Key));
        return page.Direction == PageDirection.Before
            ? rows.Reverse().Where(row => page.From is null || Compare(row, page.From) < 0).Take(page.Limit).ToList()
            : rows.Where(row => page.From is null || Compare(row, page.From) > 0).Take(page.Limit).ToList();
    }

    public Task<IReadOnlyList<Item>> ReadAsync(IReadOnlyCollection<int> keys, CancellationToken ct)
    {
        Batches.Add(keys.ToArray());
        return ReadKeys?.Invoke(keys).WaitAsync(ct) ?? Task.FromResult<IReadOnlyList<Item>>(table.Read(null).Where(row => keys.Contains(row.Key)).ToList());
    }

    public Task<int> CountAfterAsync(Item row, CancellationToken ct)
    {
        CountedAfter.Add(row.Key);
        return Count?.Invoke(row).WaitAsync(ct) ?? Task.FromResult(table.Read(null).Count(other => Contains(other) && Compare(other, row) > 0));
    }
}
