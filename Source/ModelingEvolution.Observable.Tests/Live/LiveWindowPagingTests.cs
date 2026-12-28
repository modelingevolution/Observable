using System.Runtime.CompilerServices;
using FluentAssertions;

namespace ModelingEvolution.Observable.Tests.Live;

public class LiveWindowPagingTests
{
    private readonly ItemTable _table = new(Enumerable.Range(1, 210).Select(i => new Item(i, "a", i, i)).ToArray());
    private readonly Screen _screen = new();

    private void Run(Func<Task> work)
    {
        var task = _screen.Do(work);
        _screen.RunAll();
        task.IsCompleted.Should().BeTrue();
        task.GetAwaiter().GetResult();
    }

    [Fact]
    public void TheReaderKeepsThePageAcrossABoundary_AndCanKeepAFourth()
    {
        var query = new ItemPages(_table);
        using var live = new LiveWindow<int, Item, ItemView>(_table.Feed, _ => new(), 2);
        Run(() => live.ShowEndAsync(query));
        live.HoldsEnd.Should().BeTrue();
        Run(() => live.ReaderMovedAsync(new(207, 208, false)));
        live.Rows.Select(v => v.Id).Should().Equal(205, 206, 207, 208, 209, 210);
        foreach (var key in new[] { 207, 206, 207, 206 })
            Run(() => live.ReaderMovedAsync(new(key, key + 1, false)));
        query.Pages.Should().HaveCount(3);

        Run(() => live.ReaderMovedAsync(new(205, 209, false)));
        live.Rows.Should().HaveCount(8);
        Run(() => live.ReaderMovedAsync(new(205, 206, false)));
        live.Rows.Select(v => v.Id).Should().Equal(203, 204, 205, 206, 207, 208);
        live.HoldsEnd.Should().BeFalse();
        query.Pages.Should().HaveCount(4);
    }

    [Fact]
    public void AReaderSeeingBothEdgesAtTheEndCanReadBackToTheStart()
    {
        var query = new ItemPages(_table);
        using var live = new LiveWindow<int, Item, ItemView>(_table.Feed, _ => new(), 10);
        Run(() => live.ShowEndAsync(query));

        ReadWhileBothEdgesAreVisible(live, query, atEnd: true);

        var reads = query.Pages.Count;
        _table.Store(new Item(211, "a", 211, 211).Change);
        _screen.RunAll();
        live.Rows.Select(v => v.Id).Should().Equal(Enumerable.Range(1, 211));
        query.Pages.Should().HaveCount(reads);

        Run(() => live.ReaderMovedAsync(new(202, 211, true)));
        live.Rows.Select(v => v.Id).Should().Equal(Enumerable.Range(192, 20));
        live.HoldsEnd.Should().BeTrue();
    }

    [Fact]
    public void AReaderSeeingBothEdgesInTheMiddleCanReadInBothDirections()
    {
        var query = new ItemPages(_table);
        using var live = new LiveWindow<int, Item, ItemView>(_table.Feed, _ => new(), 10);
        Run(() => live.ShowAroundAsync(query, new Item(101, "a", 101, 101)));

        ReadWhileBothEdgesAreVisible(live, query, atEnd: false);

        Run(() => live.ReaderMovedAsync(new(101, 110, false)));
        live.Rows.Should().HaveCount(30);
        live.Rows.Select(v => v.Id).Should().Contain(Enumerable.Range(101, 10));
        live.HoldsEnd.Should().BeFalse();
    }

    [Fact]
    public void OpeningALongRowKeepsBothNeighboursAndShowsTheNextArrival()
    {
        var query = new ItemPages(_table);
        using var live = new LiveWindow<int, Item, ItemView>(_table.Feed, _ => new(), 10);
        Run(() => live.ShowStartAsync(query));
        ReadWhileBothEdgesAreVisible(live, query, atEnd: false);

        Run(() => live.ReaderMovedAsync(new(2, 209, false)));
        live.Rows.Select(v => v.Id).Should().Equal(Enumerable.Range(1, 210));
        live.HoldsEnd.Should().BeTrue();

        _table.Store(new Item(211, "a", 211, 211).Change);
        _screen.RunAll();
        live.Rows.Last().Id.Should().Be(211);

        Run(() => live.ReaderMovedAsync(new(12, 199, false)));
        live.Rows.Select(v => v.Id).Should().Equal(Enumerable.Range(2, 208));
        live.HoldsEnd.Should().BeFalse();
    }

    private void ReadWhileBothEdgesAreVisible(LiveWindow<int, Item, ItemView> live, ItemPages query, bool atEnd)
    {
        for (var count = live.Rows.Count; count < 210; count += 10)
        {
            Run(() => live.ReaderMovedAsync(new(live.Rows.First().Id, live.Rows.Last().Id, atEnd)));
            live.Rows.Should().HaveCount(count + 10);
        }

        var reads = query.Pages.Count;
        Run(() => live.ReaderMovedAsync(new(1, 210, atEnd)));
        query.Pages.Should().HaveCount(reads);
        live.Rows.Select(v => v.Id).Should().Equal(Enumerable.Range(1, 210));
        live.HoldsEnd.Should().BeTrue();
    }

    [Fact]
    public void AnArrivalInTheMiddleIsCounted_AndIsThereOnReturning()
    {
        var query = new ItemPages(_table);
        using var live = new LiveWindow<int, Item, ItemView>(_table.Feed, _ => new(), 2);
        Run(() => live.ShowEndAsync(query));
        Run(() => live.ReaderMovedAsync(new(207, 208, false)));
        var notices = 0;
        live.Rows.CollectionChanged += (_, _) => notices++;
        Run(() => live.ReaderMovedAsync(new(205, 206, false)));
        notices.Should().Be(1);
        _table.Store(new Item(211, "a", 211, 211).Change);
        _screen.RunAll();
        live.Rows.Last().Id.Should().Be(208);
        query.Batches.Should().BeEmpty();
        query.CountedAfter.Last().Should().Be(210);
        live.NewRows.Should().Be(1);

        Run(() => live.ReaderMovedAsync(new(207, 208, false)));
        Run(() => live.ReaderMovedAsync(new(209, 210, false)));
        live.Rows.Last().Id.Should().Be(211);
        live.HoldsEnd.Should().BeTrue();
        Run(() => live.ReaderMovedAsync(new(210, 211, true)));
        live.NewRows.Should().Be(0);
        live.Rows.Should().HaveCount(4);
    }

    [Fact]
    public void StartAroundAndEndOpenOnlyTheirOwnEdges()
    {
        var query = new ItemPages(_table);
        using var live = new LiveWindow<int, Item, ItemView>(_table.Feed, _ => new(), 2);
        Run(() => live.ShowStartAsync(query));
        live.Rows.Select(v => v.Id).Should().Equal(1, 2, 3, 4);
        live.HoldsEnd.Should().BeFalse();
        _table.Store(new Item(0, "a", 0, 211).Change, new Item(9, "a", 9, 212).Change);
        _screen.RunAll();
        live.Rows.First().Id.Should().Be(0);
        live.Rows.Last().Id.Should().Be(4);

        Run(() => live.ShowAroundAsync(query, new Item(100, "", 100, 100)));
        live.Rows.Should().HaveCount(6);
        live.HoldsEnd.Should().BeFalse();
        live.Rows.Single(v => v.Id == 100).Group.Should().Be("a");
        live.Rows.First().Rank.Should().BeLessThan(100);
        live.Rows.Last().Rank.Should().BeGreaterThan(100);
        _table.Store(new Item(500, "a", 100, 213).Change, new Item(101, "a", 1000, 214).Change);
        _screen.RunAll();
        live.Rows.Should().Contain(v => v.Id == 500).And.NotContain(v => v.Id == 101);
    }

    [Fact]
    public void AFailedMoveCanBeRetried_AndTheOldRowsStayLive()
    {
        var query = new ItemPages(_table);
        using var live = new LiveWindow<int, Item, ItemView>(_table.Feed, _ => new(), 2);
        Run(() => live.ShowEndAsync(query));
        var answer = new TaskCompletionSource<IReadOnlyList<Item>>();
        query.ReadPage = _ => answer.Task;
        var move = _screen.Do(() => live.ReaderMovedAsync(new(207, 208, false)));
        _screen.Do(() => live.ReaderMovedAsync(new(207, 208, false)));
        query.Pages.Should().HaveCount(3);
        _table.Store(new Item(208, "b", 208, 211).Change);
        _screen.RunAll();
        live.Rows[1].Group.Should().Be("b");
        var failure = new IOException();
        answer.SetException(failure);
        _screen.RunAll();
        move.Exception!.InnerException.Should().BeSameAs(failure);
        _table.Store(new Item(208, "c", 208, 212).Change);
        _screen.RunAll();
        live.Rows[1].Group.Should().Be("c");
        query.ReadPage = null;
        Run(() => live.ReaderMovedAsync(new(207, 208, false)));
        live.Rows.First().Id.Should().Be(205);
        live.Error.Should().BeNull();
    }

    [Fact]
    public void AfterAHundredPagesOnlyHeldViewsRemain()
    {
        var views = new List<WeakReference>();
        using var live = Scroll(views);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        live.Rows.Should().HaveCount(6);
        views.Count(v => v.IsAlive).Should().Be(live.Rows.Count);
        GC.KeepAlive(live);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private LiveWindow<int, Item, ItemView> Scroll(List<WeakReference> views)
    {
        var live = new LiveWindow<int, Item, ItemView>(_table.Feed, _ =>
        {
            var view = new ItemView();
            views.Add(new(view));
            return view;
        }, 2);
        Run(() => live.ShowEndAsync(new ItemPages(_table)));
        for (var i = 0; i < 100; i++)
        {
            var first = live.Rows.First().Id;
            Run(() => live.ReaderMovedAsync(new(first, first + 1, false)));
            live.Rows.First().Id.Should().Be(first - 2);
        }
        return live;
    }

    [Fact]
    public void AReaderCallbackUsesTheContextThatShowedTheQuestion()
    {
        var query = new ItemPages(_table);
        var contexts = new List<SynchronizationContext?>();
        using var live = new LiveWindow<int, Item, ItemView>(_table.Feed,
            _ => new() { BeforeApply = _ => contexts.Add(SynchronizationContext.Current) }, 2);
        Run(() => live.ShowEndAsync(query));
        var move = live.ReaderMovedAsync(new(207, 208, false));
        _screen.RunAll();
        move.IsCompletedSuccessfully.Should().BeTrue();
        _table.Store(new Item(207, "changed", 207, 211).Change);
        _screen.RunAll();
        contexts.Should().HaveCount(7).And.OnlyContain(context => context == _screen);
    }

    [Fact]
    public void APageInFlightCannotRestartAFailedView()
    {
        var query = new ItemPages(_table);
        var failure = new IOException();
        using var live = new LiveWindow<int, Item, ItemView>(_table.Feed, _ => new()
        {
            BeforeApply = row => { if (row.Timestamp > 210) throw failure; }
        }, 2);
        Run(() => live.ShowEndAsync(query));
        var answer = new TaskCompletionSource<IReadOnlyList<Item>>();
        query.ReadPage = _ => answer.Task;
        var move = _screen.Do(() => live.ReaderMovedAsync(new(207, 208, false)));
        _table.Store(new Item(207, "b", 207, 211).Change);
        _screen.RunAll();
        answer.SetResult(query.Copy(query.Pages.Last()));
        _screen.RunAll();
        move.IsCompletedSuccessfully.Should().BeTrue();
        live.Error.Should().BeSameAs(failure);
        live.Rows.First().Id.Should().Be(207);
    }

    [Fact]
    public void FollowingTheEndStaysBounded()
    {
        var query = new ItemPages(_table);
        using var live = new LiveWindow<int, Item, ItemView>(_table.Feed, _ => new(), 2);
        Run(() => live.ShowEndAsync(query));
        for (var i = 211; i <= 230; i++) _table.Store(new Item(i, "a", i, i).Change);
        _screen.RunAll();
        live.Rows.Select(row => row.Id).Should().Equal(227, 228, 229, 230);
        live.NewRows.Should().Be(0);
    }
}
