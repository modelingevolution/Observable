using FluentAssertions;

namespace ModelingEvolution.Observable.Tests.Live;

public class LiveWindowBoundaryTests
{
    private readonly Screen _screen = new();
    private readonly ItemTable _table = new(Enumerable.Range(1, 10).Select(i => new Item(i, "a", i * 10, i)).ToArray());
    private LiveWindow<int, Item, ItemView> Open(Action<Item>? apply = null)
        => new(_table.Feed, _ => new() { BeforeApply = apply }, 2);

    private void Run(Func<Task> work)
    {
        var task = _screen.Do(work);
        _screen.RunAll();
        task.IsCompleted.Should().BeTrue();
        task.GetAwaiter().GetResult();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheBoundaryLeavesAndAnInsertFollowsBeforeTheReaderMoves(bool before)
    {
        using var live = Open();
        var query = new ItemPages(_table);
        Run(() => before ? live.ShowEndAsync(query) : live.ShowStartAsync(query));
        _table.Store(Item.Gone(before ? 7 : 4, 11));
        _table.Store(new Item(11, "a", before ? 75 : 35, 12).Change);
        Run(() => live.ReaderMovedAsync(before ? new(7, 8, false) : new(3, 4, false)));
        live.Rows.Select(v => v.Id).Should().Equal(before ? new[] { 6, 11, 8, 9, 10 } : new[] { 1, 2, 3, 11, 5 });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFailedReadDuringTheSwitchLeavesTheOldQuestionLive(bool count)
    {
        using var live = Open();
        Run(() => live.ShowEndAsync(new ItemPages(_table)));
        var other = new ItemPages(_table);
        var failure = new IOException();
        if (count) other.Count = _ => throw failure;
        else other.ReadKeys = _ => throw failure;
        var show = _screen.Do(() => live.ShowStartAsync(other));
        if (!count) _table.Store(new Item(1, "b", 10, 11).Change);
        _screen.RunAll();
        show.Exception?.InnerException.Should().BeSameAs(failure);
        live.Error.Should().BeNull();
        _table.Store(new Item(10, "c", 100, 12).Change);
        _screen.RunAll();
        live.Rows.Last().Group.Should().Be("c");
        live.HoldsEnd.Should().BeTrue();
    }

    [Fact]
    public void TheReaderAtTheEndCanNeedAnOlderPage()
    {
        using var live = Open();
        Run(() => live.ShowEndAsync(new ItemPages(_table)));
        Run(() => live.ReaderMovedAsync(new(7, 10, true)));
        live.Rows.Select(v => v.Id).Should().Equal(5, 6, 7, 8, 9, 10);

        // A tall viewport can still reach both edges after the render.
        Run(() => live.ReaderMovedAsync(new(5, 10, true)));
        Run(() => live.ReaderMovedAsync(new(3, 10, true)));
        live.Rows.Select(v => v.Id).Should().Equal(3, 4, 5, 6, 7, 8, 9, 10);
    }

    [Fact]
    public void WhenTheFirstPageIsNeededArrivalsCannotGrowTheWindowForever()
    {
        using var live = Open();
        Run(() => live.ShowStartAsync(new ItemPages(_table)));
        Run(() => live.ReaderMovedAsync(new(3, 4, false)));
        Run(() => live.ReaderMovedAsync(new(5, 6, false)));
        Run(() => live.ReaderMovedAsync(new(7, 8, false)));
        live.HoldsEnd.Should().BeTrue();
        Run(() => live.ReaderMovedAsync(new(6, 7, false)));
        for (var i = 11; i <= 50; i++) _table.Store(new Item(i, "a", i * 10, i).Change);
        _screen.RunAll();
        live.Rows.Should().HaveCountLessThanOrEqualTo(8);
        live.Rows.First().Id.Should().Be(6);
        live.HoldsEnd.Should().BeFalse();
        live.NewRows.Should().Be(40);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LosingAllHeldRowsRefillsFromTheEnd(bool moveBeforeApplying)
    {
        using var live = Open();
        Run(() => live.ShowEndAsync(new ItemPages(_table)));
        _table.Store(Item.Gone(7, 11), Item.Gone(8, 12), Item.Gone(9, 13), Item.Gone(10, 14));
        if (moveBeforeApplying) Run(() => live.ReaderMovedAsync(new(7, 8, false)));
        else _screen.RunAll();
        live.Rows.Select(v => v.Id).Should().Equal(3, 4, 5, 6);
        _table.Store(new Item(11, "b", 110, 15).Change);
        _screen.RunAll();
        live.Rows.Last().Id.Should().Be(11);
    }

    [Fact]
    public void AFailedSwitchRefillsTheOldQuestionWhenItsRowsWereDeletedDuringTheRead()
    {
        using var live = Open();
        Run(() => live.ShowEndAsync(new ItemPages(_table)));
        var answer = new TaskCompletionSource<IReadOnlyList<Item>>();
        var other = new ItemPages(_table) { ReadPage = _ => answer.Task };
        var show = _screen.Do(() => live.ShowStartAsync(other));

        _table.Store(Item.Gone(7, 11), Item.Gone(8, 12), Item.Gone(9, 13), Item.Gone(10, 14));
        _screen.RunAll();
        live.Rows.Should().BeEmpty();
        var failure = new IOException();
        answer.SetException(failure);
        _screen.RunAll();

        show.Exception?.InnerException.Should().BeSameAs(failure);
        live.Rows.Select(v => v.Id).Should().Equal(3, 4, 5, 6);
        _table.Store(new Item(11, "b", 110, 15).Change);
        _screen.RunAll();
        live.Rows.Last().Id.Should().Be(11);
    }

    [Fact]
    public void AFailedOldCommitDoesNotDiscardANewQuestion()
    {
        using var live = Open(row => { if (row.Group == "bad") throw new IOException(); });
        var stopped = new Screen();
        var show = stopped.Do(() => live.ShowEndAsync(new ItemPages(_table)));
        stopped.RunAll();
        show.IsCompletedSuccessfully.Should().BeTrue();
        _table.Store(new Item(10, "bad", 100, 11).Change);
        Run(() => live.ShowStartAsync(new ItemPages(_table)));
        live.Error.Should().BeNull();
        live.Rows.Select(v => v.Id).Should().Equal(1, 2, 3, 4);
    }

    [Fact]
    public void LeavingAsTheReadIsAppliedStillCountsTheArrival()
    {
        LiveWindow<int, Item, ItemView> current = null!;
        Task? move = null;
        using var live = current = Open(row =>
        {
            if (row.Key == 11) move = current.ReaderMovedAsync(new(8, 9, false));
        });
        var answer = new TaskCompletionSource<IReadOnlyList<Item>>();
        var query = new ItemPages(_table) { ReadKeys = _ => answer.Task };
        Run(() => live.ShowEndAsync(query));
        var arrival = new Item(11, "a", 110, 11);
        _table.Store(arrival.Change);
        _screen.RunAll();
        answer.SetResult([arrival]);
        _screen.RunAll();
        move!.IsCompletedSuccessfully.Should().BeTrue();
        live.NewRows.Should().Be(1);
    }

    [Fact]
    public void AnUnrelatedCommitCostsNoCount()
    {
        using var live = Open();
        var query = new ItemPages(_table);
        Run(() => live.ShowStartAsync(query));
        query.CountedAfter.Clear();
        _table.Store(new Item(11, "out", 110, 11).Change, Item.Gone(15, 12));
        _screen.RunAll();
        query.CountedAfter.Should().BeEmpty();
        _table.Store(Item.Gone(1, 13));
        _screen.RunAll();
        query.CountedAfter.Should().Equal(10);
    }

    [Theory]
    [InlineData("live edit")]
    [InlineData("edit during move")]
    [InlineData("count during move")]
    public void ShowingAnotherQuestionDoesNotWaitForAnOldRead(string pending)
    {
        using var live = Open();
        var query = new ItemPages(_table);
        Run(() => live.ShowEndAsync(query));

        Task move = Task.CompletedTask;
        if (pending == "count during move")
        {
            query.Count = _ => new TaskCompletionSource<int>().Task;
            move = _screen.Do(() => live.ReaderMovedAsync(new(8, 9, false)));
        }
        else
        {
            query.ReadKeys = _ => new TaskCompletionSource<IReadOnlyList<Item>>().Task;
            _table.Store(new Item(10, "new", 100, 11).Change);
            if (pending == "edit during move")
                move = _screen.Do(() => live.ReaderMovedAsync(new(7, 8, false)));
        }
        _screen.RunAll();

        if (pending != "live edit") move.IsCompleted.Should().BeFalse();
        var show = _screen.Do(() => live.ShowStartAsync(new ItemPages(_table)));
        SpinWait.SpinUntil(() =>
        {
            _screen.RunAll();
            return show.IsCompleted && move.IsCompleted;
        }, TimeSpan.FromSeconds(5));

        show.IsCompletedSuccessfully.Should().BeTrue();
        move.IsCompletedSuccessfully.Should().BeTrue();
        live.Rows.Select(v => v.Id).Should().Equal(1, 2, 3, 4);
        live.Error.Should().BeNull();
    }
}
