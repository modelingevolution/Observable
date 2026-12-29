using System.Collections.Specialized;

namespace ModelingEvolution.Observable.Tests;

/// <summary>
/// A view opened while another thread changes the source ends with exactly the source's items: none missing, none doubled.
/// </summary>
[Collection(nameof(ConcurrentWriters))]
public class ViewOpenedWhileSourceChangesTests
{
    private const int Rounds = 100, ViewsPerRound = 20, SourceSize = 50;

    private sealed record Row(int Source) : IViewFor<int>;

    public static TheoryData<string> Views => new() { "plain", "plain, sorted", "plain, filtered", "row per item" };

    private static (IDisposable View, Func<IEnumerable<int>> Shown) Open(string kind, ObservableCollection<int> source)
    {
        if (kind == "row per item")
        {
            var rows = new ObservableCollectionView<Row, int>(item => new Row(item), source);
            return (rows, () => rows.Select(row => row.Source));
        }
        var view = new ObservableCollectionView<int>(source);
        // Set after the view is made, as a screen does: that reads the whole source once more.
        if (kind == "plain, sorted") view.Comparer = Comparer<int>.Default;
        if (kind == "plain, filtered") view.Filter = item => item % 2 == 0;
        return (view, () => view);
    }

    private static IEnumerable<int> Expected(string kind, IEnumerable<int> source) => kind switch
    {
        "plain, sorted" => source.Order(),
        "plain, filtered" => source.Where(item => item % 2 == 0),
        _ => source,
    };

    [Theory]
    [MemberData(nameof(Views))]
    public void The_view_has_every_item_once(string kind)
    {
        int wrong = 0, thrown = 0;
        Exception? first = null;
        void Threw(Exception e)
        {
            Interlocked.Increment(ref thrown);
            Interlocked.CompareExchange(ref first, e, null);
        }
        for (int round = 0; round < Rounds; round++)
        {
            var source = new ObservableCollection<int>(Enumerable.Range(0, SourceSize));
            using var writing = new ManualResetEventSlim();
            bool opened = false;
            // It writes until every view is open, so every view is opened while it writes. Each item comes once.
            var writer = new Thread(() =>
            {
                for (int next = SourceSize; !Volatile.Read(ref opened); next++)
                {
                    try
                    {
                        source.Add(next);
                        source.RemoveAt(0);
                    }
                    catch (Exception e) { Threw(e); }   // from a view that listens
                    writing.Set();
                }
            });
            writer.Start();
            writing.Wait();
            var views = new List<(IDisposable View, Func<IEnumerable<int>> Shown)>();
            for (int i = 0; i < ViewsPerRound; i++)
            {
                try { views.Add(Open(kind, source)); }
                catch (Exception e) { Threw(e); }
            }
            Volatile.Write(ref opened, true);
            writer.Join();

            var expected = Expected(kind, source).ToList();
            wrong += views.Count(view => !view.Shown().SequenceEqual(expected));
            views.ForEach(view => view.View.Dispose());
        }

        Assert.True(wrong == 0 && thrown == 0,
            $"{kind}: of {Rounds * ViewsPerRound} views {wrong} differ from their source; {thrown} exceptions, the first: {first}");
    }

    /// <summary>
    /// The change that is in the copy already and whose notice comes after it. The source starts it while it is copied, so it happens every time.
    /// </summary>
    [Theory]
    [InlineData(NotifyCollectionChangedAction.Add)]
    [InlineData(NotifyCollectionChangedAction.Remove)]
    [InlineData(NotifyCollectionChangedAction.Replace)]
    public void A_change_that_was_copied_is_not_applied_again(NotifyCollectionChangedAction action)
    {
        var source = new ChangesWhileCopied([1, 1, 2], list =>
        {
            if (action == NotifyCollectionChangedAction.Add) list.Add(3);
            else if (action == NotifyCollectionChangedAction.Remove) list.RemoveAt(0);
            else list[2] = 3;
        });

        using var view = new ObservableCollectionView<int>(source);
        source.Writer!.Join();
        Assert.Equal(source, view);

        source.Add(4);
        Assert.Equal(source, view);
    }

    [Fact]
    public void An_item_replaced_by_itself_is_said_by_a_view_just_opened()
    {
        var item = new object();
        var source = new ObservableCollection<object> { item };
        using var view = new ObservableCollectionView<object>(source);
        var said = new List<NotifyCollectionChangedAction>();
        view.CollectionChanged += (_, e) => said.Add(e.Action);

        source[0] = item;

        Assert.Equal([NotifyCollectionChangedAction.Replace], said);
    }

    /// <summary>When it is copied for the first time, another thread changes it, and the copy waits for that change but not for its notice.</summary>
    private sealed class ChangesWhileCopied(int[] items, Action<IList<int>> change) : IList<int>, INotifyCollectionChanged
    {
        private readonly ObservableCollection<int> _list = new(items);

        public Thread? Writer { get; private set; }

        public event NotifyCollectionChangedEventHandler? CollectionChanged
        {
            add => _list.CollectionChanged += value;
            remove => _list.CollectionChanged -= value;
        }

        private void Change()
        {
            if (Writer is not null) return;
            Writer = new Thread(() => change(_list));
            Writer.Start();
            SpinWait.SpinUntil(() => !_list.SequenceEqual(items));
        }

        public int Count { get { Change(); return _list.Count; } }
        public void CopyTo(int[] array, int arrayIndex) { Change(); _list.CopyTo(array, arrayIndex); }
        public IEnumerator<int> GetEnumerator() { Change(); return ((IEnumerable<int>)_list).GetEnumerator(); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public int this[int index] { get => _list[index]; set => _list[index] = value; }
        public bool IsReadOnly => false;
        public void Add(int item) => _list.Add(item);
        public void Clear() => _list.Clear();
        public bool Contains(int item) => _list.Contains(item);
        public int IndexOf(int item) => _list.IndexOf(item);
        public void Insert(int index, int item) => _list.Insert(index, item);
        public bool Remove(int item) => _list.Remove(item);
        public void RemoveAt(int index) => _list.RemoveAt(index);
    }
}
