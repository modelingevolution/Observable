using FluentAssertions;

namespace ModelingEvolution.Observable.Tests.Live;

public class LiveWindowCutTests
{
    [Fact]
    public void APageAndLiveChangesMeetAtTheCut()
    {
        for (var seed = 0; seed < 2000; seed++)
        {
            try { new Run(seed).Go(); }
            catch (Exception failure) { throw new Xunit.Sdk.XunitException($"seed {seed}: {failure}"); }
        }
    }

    [Fact]
    public void ChangesOfRankAndDeletedBoundariesDuringRepeatedShowsAndMoves()
    {
        for (var seed = 0; seed < 2000; seed++)
        {
            try { ChangeRank(seed); }
            catch (Exception failure) { throw new Xunit.Sdk.XunitException($"seed {seed}: {failure}"); }
        }
    }

    private static void ChangeRank(int seed)
    {
        var random = new Random(seed);
        var screen = new Screen();
        var table = new ItemTable(Enumerable.Range(1, 50).Select(i => new Item(i, "a", i * 10, i)).ToArray());
        var query = new ItemPages(table);
        var views = new List<ItemView>();
        using var live = new LiveWindow<int, Item, ItemView>(table.Feed, _ =>
        {
            var view = new ItemView();
            views.Add(view);
            return view;
        }, 4);
        var opening = screen.Do(() => live.ShowEndAsync(query));
        screen.RunAll();
        opening.IsCompletedSuccessfully.Should().BeTrue();
        long position = 50;
        var commits = new Queue<RowChange<int, Item>>();
        var pages = new List<(PageRequest<Item> Request, TaskCompletionSource<IReadOnlyList<Item>> Answer, IReadOnlyList<Item>? Copy)>();
        query.ReadPage = request =>
        {
            var answer = new TaskCompletionSource<IReadOnlyList<Item>>();
            pages.Add((request, answer, null));
            return answer.Task;
        };
        var calls = new List<Task>();
        for (var step = 0; step < 60; step++)
        {
            switch (random.Next(12))
            {
                case 0 or 1 or 2:
                    var key = random.Next(1, 51);
                    Store(new Item(key, "a", random.Next(1, 500), ++position).Change);
                    break;
                case 3 when live.Rows.Count > 0:
                    var edge = random.Next(2) == 0 ? live.Rows.First() : live.Rows.Last();
                    Store(Item.Gone(edge.Id, ++position));
                    break;
                case 4 or 5: Publish(); break;
                case 6 when live.Rows.Count > 0:
                    var id = random.Next(2) == 0 ? live.Rows.First().Id : live.Rows.Last().Id;
                    calls.Add(screen.Do(() => live.ReaderMovedAsync(new(id, id, false))));
                    break;
                case 7:
                    var row = table.Read(null).OrderBy(_ => random.Next()).FirstOrDefault();
                    calls.Add(screen.Do(() => row is null || random.Next(2) == 0 ?
                        live.ShowEndAsync(query) : live.ShowAroundAsync(query, row)));
                    break;
                case 8 or 9: ReadOrAnswer(); break;
                default: if (screen.HasWork) screen.RunOne(); break;
            }
        }
        while (commits.Count > 0) Publish();
        while (pages.Count > 0 || screen.HasWork)
        {
            ReadOrAnswer();
            screen.RunAll();
        }
        calls.Should().OnlyContain(call => call.IsCompletedSuccessfully);
        live.Error.Should().BeNull();
        foreach (var view in views) view.Applied.Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        var first = live.Rows.First();
        var last = live.Rows.Last();
        var expected = table.Read(null)
            .Where(r => (r.Rank, r.Key).CompareTo((first.Rank, first.Id)) >= 0
                && (live.HoldsEnd || (r.Rank, r.Key).CompareTo((last.Rank, last.Id)) <= 0))
            .OrderBy(r => (r.Rank, r.Key)).Select(r => (r.Key, r.Rank, r.Timestamp));
        live.Rows.Select(v => (v.Id, v.Rank, v.Applied.Last())).Should().Equal(expected);

        void Store(RowChange<int, Item> change)
        {
            table.Commit(change);
            commits.Enqueue(change);
        }

        void Publish()
        {
            if (commits.TryDequeue(out var commit)) table.Publish(commit);
        }

        void ReadOrAnswer()
        {
            if (pages.Count == 0) return;
            var at = random.Next(pages.Count);
            var (request, answer, rows) = pages[at];
            if (rows is null) pages[at] = (request, answer, query.Copy(request));
            else
            {
                pages.RemoveAt(at);
                answer.SetResult(rows);
            }
        }
    }

    private sealed class Run(int seed)
    {
        private readonly Random _random = new(seed);
        private readonly Screen _screen = new();
        private readonly ItemTable _table = new(Enumerable.Range(1, 40).Select(i => new Item(i, "a", 10 * i, i)).ToArray());
        private readonly Queue<RowChange<int, Item>> _stored = new();
        private readonly List<ItemView> _views = [];
        private readonly List<long> _expected = [];
        private readonly List<long> _seen = [];
        private long _position = 40;
        private PageRequest<Item>? _request;
        private TaskCompletionSource<IReadOnlyList<Item>>? _answer;
        private IReadOnlyList<Item>? _copy;
        private Task? _move;
        private ItemPages _query = null!;
        private LiveWindow<int, Item, ItemView> _live = null!;

        public void Go()
        {
            _query = new ItemPages(_table);
            using var live = _live = new(_table.Feed, _ =>
            {
                var view = new ItemView { BeforeApply = row => { if (row.Key >= 1000) _seen.Add(row.Timestamp); } };
                _views.Add(view);
                return view;
            }, 4);
            var show = _screen.Do(() => live.ShowAroundAsync(_query, new Item(20, "a", 200, 20)));
            _screen.RunAll();
            show.IsCompletedSuccessfully.Should().BeTrue();
            _screen.Do(() => live.ReaderMovedAsync(new(20, 21, false))).IsCompletedSuccessfully.Should().BeTrue();
            _query.ReadPage = request =>
            {
                _request = request;
                _answer = new();
                return _answer.Task;
            };
            for (var step = 0; step < 60; step++)
                switch (_random.Next(10))
                {
                    case 0 or 1 or 2: Commit(); break;
                    case 3 or 4: Publish(); break;
                    case 5: Move(); break;
                    case 6: Read(); break;
                    case 7: Answer(); break;
                    default: if (_screen.HasWork) _screen.RunOne(); break;
                }
            while (_stored.Count > 0) Publish();
            Read();
            Answer();
            _screen.RunAll();

            _move?.IsCompletedSuccessfully.Should().BeTrue();
            _live.Error.Should().BeNull();
            _live.Rows.Select(row => row.Id).Should().Contain(20).And.Contain(21);
            var first = _live.Rows.First();
            var last = _live.Rows.Last();
            var expected = _table.Read("a").Where(r => (r.Rank, r.Key).CompareTo((first.Rank, first.Id)) >= 0
                && (_live.HoldsEnd || (r.Rank, r.Key).CompareTo((last.Rank, last.Id)) <= 0))
                .OrderBy(r => (r.Rank, r.Key)).Select(r => (r.Key, r.Timestamp));
            _live.Rows.Select(v => (v.Id, v.Applied.Last())).Should().Equal(expected);
            foreach (var view in _views) view.Applied.Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
            _seen.Should().BeEquivalentTo(_expected);
        }

        private void Commit()
        {
            var key = _random.Next(1, 41);
            var at = ++_position;
            // Unique inserts stay between the two rows protected by every move. Updates elsewhere may be
            // superseded by a newer full read, so for those compare the final rows and each view's history.
            RowChange<int, Item> change;
            if (_random.Next(4) == 0)
            {
                change = new Item(1000 + (int)at, "a", 205, at).Change;
                _expected.Add(at);
            }
            else if (key is 20 or 21) change = new Item(key, "a", 10 * key, at).Change;
            else change = _random.Next(4) == 0 ? Item.Gone(key, at) : new Item(key, "a", 10 * key, at).Change;
            _table.Commit(change);
            _stored.Enqueue(change);
        }

        private void Publish()
        {
            if (_stored.TryDequeue(out var change)) _table.Publish(change);
        }

        private void Move()
        {
            if (_move is { IsCompleted: false }) return;
            var before = _random.Next(2) == 0;
            var first = before ? _live.Rows.First().Id : 20;
            var last = before ? 21 : _live.Rows.Last().Id;
            _move = _screen.Do(() => _live.ReaderMovedAsync(new(first, last, false)));
        }

        private void Read()
        {
            if (_request is { } page && _copy is null) _copy = _query.Copy(page);
        }

        private void Answer()
        {
            if (_copy is null) return;
            _answer!.SetResult(_copy);
            _request = null;
            _copy = null;
        }
    }
}
