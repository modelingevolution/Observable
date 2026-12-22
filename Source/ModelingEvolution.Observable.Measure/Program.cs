// What ONE change of the source costs a converting view: the time and the bytes allocated on the thread that makes the change. The same change of a
// source nobody views is taken off, so a number is the view's own. Medians of many changes; one listener; every second item passes the filter.
using System.Collections.Specialized;
using System.Diagnostics;
using ModelingEvolution.Observable;

Console.WriteLine("| items | filter | change | us | bytes |");
Console.WriteLine("|---|---|---|---|---|");
foreach (int count in (int[])[1_000, 10_000])
foreach (bool filtered in (bool[])[false, true])
{
    int middle = count / 2, quarter = count / 4;
    Source alone = Source.Of(count), viewed = Source.Of(count);
    var view = new ObservableCollectionView<Row, Item>(item => new Row(item), viewed);
    if (filtered) view.Filter = Even;
    view.CollectionChanged += (_, _) => { };

    var added = new Item(0);
    Measure("insert in the middle", s => s.Insert(middle, added), s => s.RemoveAt(middle));
    Measure("remove", s => s.RemoveAt(middle), s => s.Insert(middle, added));
    Measure("move", s => s.Move(quarter, 3 * quarter), s => s.Move(3 * quarter, quarter));
    Measure("replace", s => s[middle] = new Item(0), _ => { });
    Measure("reset, one item new", s => s.ResetWith(middle, new Item(0)), _ => { }, 60);
    Report("another filter, half goes and half comes", Cost(() => view.Filter = Odd, () => view.Filter = Even, 60));

    void Measure(string change, Action<Source> act, Action<Source> back, int times = 2000)
    {
        try
        {
            act(viewed);
            back(viewed);
        }
        catch (NotSupportedException)
        {
            Console.WriteLine($"| {count} | {(filtered ? "yes" : "no")} | {change} | throws | |");
            viewed.ResetWith(middle, added);
            return;
        }
        var (time, bytes) = Cost(() => act(viewed), () => back(viewed), times);
        var (own, ownBytes) = Cost(() => act(alone), () => back(alone), times);
        Report(change, (time - own, bytes - ownBytes));
    }

    void Report(string change, (double Microseconds, long Bytes) cost) =>
        Console.WriteLine($"| {count} | {(filtered ? "yes" : "no")} | {change} | {cost.Microseconds:0.0} | {cost.Bytes} |");
}

static bool Even(Row row) => row.Source.Number % 2 == 0;
static bool Odd(Row row) => row.Source.Number % 2 != 0;

static (double Microseconds, long Bytes) Cost(Action act, Action back, int times)
{
    var took = new double[times];
    var bytes = new long[times];
    for (int i = -times / 10; i < times; i++)   // a tenth of them first, not counted
    {
        long allocated = GC.GetAllocatedBytesForCurrentThread(), started = Stopwatch.GetTimestamp();
        act();
        long ended = Stopwatch.GetTimestamp(), then = GC.GetAllocatedBytesForCurrentThread();
        back();
        if (i < 0) continue;
        took[i] = Stopwatch.GetElapsedTime(started, ended).TotalMicroseconds;
        bytes[i] = then - allocated;
    }
    Array.Sort(took);
    Array.Sort(bytes);
    return (took[times / 2], bytes[times / 2]);
}

internal sealed record Item(int Number);

internal sealed class Row(Item source) : IViewFor<Item>, IEquatable<Row>
{
    public Item Source { get; } = source;
    public bool Equals(Row? other) => ReferenceEquals(Source, other?.Source);
    public override bool Equals(object? obj) => Equals(obj as Row);
    public override int GetHashCode() => Source.GetHashCode();
}

/// <summary>The framework's collection: its own cost is small beside the view's, and it can say a reset with its items in it.</summary>
internal sealed class Source(IEnumerable<Item> items) : System.Collections.ObjectModel.ObservableCollection<Item>(items)
{
    public static Source Of(int count) => new(Enumerable.Range(0, count).Select(i => new Item(i)));

    public void ResetWith(int at, Item item)
    {
        Items[at] = item;
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
