using FluentAssertions;

namespace ModelingEvolution.Observable.Tests.Live;

/// <summary>
/// The cut at T: commits, publishing, joining, reading and applying happen in a random order, and every change is seen exactly
/// once. A failure names its seed; run that one alone with <c>Run(seed)</c>.
/// </summary>
public class LiveRowsCutTests
{
    private const int Seeds = 2_000;

    [Fact]
    public void InAnyOrder_EveryChangeIsSeenExactlyOnce()
    {
        for (var seed = 0; seed < Seeds; seed++)
        {
            try
            {
                new Run(seed).Go();
            }
            catch (Exception failure)
            {
                throw new Xunit.Sdk.XunitException($"seed {seed}: {failure}");
            }
        }
    }

    [Fact]
    public void OpeningDuringPublicationLeavesNoGapBetweenTheCopyAndTheLiveRows()
    {
        var feed = new RowFeed<int, Item>(null);
        var rows = Enumerable.Range(0, 500).Select(i => new Item(i, "a", i, i)).ToArray();
        var screen = new Screen();
        using var live = new LiveRows<int, Item, ItemView>(feed, _ => new());
        var query = new ItemQuery(null, t => Task.FromResult<IReadOnlyList<Item>>(rows.Where(row => row.Timestamp <= t).ToArray()));
        var writer = new Thread(() =>
        {
            foreach (var row in rows) feed.Publish(row.Timestamp, [row.Change]);
        });

        writer.Start();
        var opening = screen.Do(() => live.ShowAsync(query));
        writer.Join();
        screen.RunAll();

        opening.IsCompletedSuccessfully.Should().BeTrue();
        live.Rows.Select(view => view.Id).Should().Equal(rows.Select(row => row.Key));
        live.Rows.Should().OnlyContain(view => view.Applied.Count == 1);
    }

    private sealed class Run
    {
        private static readonly string?[] Groups = ["a", "b", null];

        private readonly Random _random;
        private readonly ItemTable _table = new();
        private readonly Screen _screen = new();
        private readonly LiveRows<int, Item, ItemView> _live;
        private readonly HashSet<ItemView> _views = [];
        private readonly Queue<(long At, RowChange<int, Item>[] Changes)> _committed = new();
        private long _published = -1;
        private readonly List<Read> _reads = [];
        private long _position = -1;
        private Read? _asked;
        private (string? Group, bool Any) _shown;

        public Run(int seed)
        {
            _random = new Random(seed);
            _live = new(_table.Feed, _ =>
            {
                var view = new ItemView();
                _views.Add(view);
                return view;
            });
        }

        public void Go()
        {
            for (var step = 0; step < 80; step++)
                switch (_random.Next(12))
                {
                    case 0 or 1 or 2: Commit(); break;
                    case 3 or 4: Publish(); break;
                    case 5 or 6: Ask(); break;
                    case 7: ReadCopy(); break;
                    case 8: Answer(); break;
                    case 9 or 10: if (_screen.HasWork) _screen.RunOne(); break;
                    default: if (_random.Next(4) == 0) Quiet(); break;
                }
            Quiet();
        }

        private void Commit()
        {
            var changes = new List<RowChange<int, Item>>();
            foreach (var key in Enumerable.Range(0, 6).OrderBy(_ => _random.Next()).Take(_random.Next(4)))   // none, now and then
            {
                _position += _random.Next(1, 3);
                changes.Add(_random.Next(4) == 0
                    ? Item.Gone(key, _position)
                    : new Item(key, _random.Next(2) == 0 ? "a" : "b", _random.Next(5), _position).Change);
            }
            if (_random.Next(3) == 0 || changes.Count == 0) _position++;   // the last event of a commit may change no row
            _table.Commit([.. changes]);
            _committed.Enqueue((_position, [.. changes]));
        }

        private void Publish()
        {
            if (!_committed.TryDequeue(out var commit)) return;
            _published = commit.At;
            _table.Feed.Publish(commit.At, commit.Changes);
        }

        private void Ask()
        {
            var read = new Read(Groups[_random.Next(Groups.Length)]);
            var query = new ItemQuery(read.Group, t =>
            {
                read.T = t;
                return read.Answer.Task;
            });
            _reads.Add(read);
            _asked = read;
            _screen.Do(async () =>
            {
                try
                {
                    await _live.ShowAsync(query);
                    if (_asked == read) _shown = (read.Group, true);
                }
                catch (IOException)
                {
                    // The copy failed: the question before stays.
                }
            });
            read.T.Should().Be(_published);
        }

        // The database is read now; the rows arrive later.
        private void ReadCopy()
        {
            if (Pick(_reads.Where(read => read.Rows is null)) is { } read) read.Rows = _table.Read(read.Group, read.T);
        }

        private void Answer()
        {
            if (Pick(_reads.Where(read => read.Rows is not null)) is not { } read) return;
            _reads.Remove(read);
            if (_random.Next(5) == 0) read.Answer.SetException(new IOException());
            else read.Answer.SetResult(read.Rows!);
        }

        // Everything under way arrives; then the rows are those stored, and nobody has seen a change twice.
        private void Quiet()
        {
            while (_committed.Count > 0) Publish();
            while (_reads.Exists(read => read.Rows is null)) ReadCopy();
            while (_reads.Count > 0) Answer();
            _screen.RunAll();

            _live.Error.Should().BeNull();
            var expected = _shown.Any
                ? _table.Read(_shown.Group).OrderBy(row => (row.Rank, row.Key)).Select(row => (row.Key, row.Group, row.Rank))
                : [];
            _live.Rows.Select(row => (row.Id, row.Group, row.Rank)).Should().Equal(expected);
            foreach (var view in _views) view.Applied.Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        }

        private T? Pick<T>(IEnumerable<T> from) where T : class
        {
            var all = from.ToList();
            return all.Count == 0 ? null : all[_random.Next(all.Count)];
        }

        private sealed class Read(string? group)
        {
            public string? Group { get; } = group;
            public long T { get; set; }
            public IReadOnlyList<Item>? Rows { get; set; }
            public TaskCompletionSource<IReadOnlyList<Item>> Answer { get; } = new();
        }
    }
}
