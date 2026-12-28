using FluentAssertions;

namespace ModelingEvolution.Observable.Tests.Live;

public class LiveWindowTests
{
    private readonly Screen _screen = new();
    private readonly ItemTable _table = new(Enumerable.Range(1, 8).Select(i => new Item(i, "full", i * 10, i)).ToArray());

    private LiveWindow<int, Item, ItemView> Open(Action<Item>? apply = null)
        => new(_table.Feed, _ => new ItemView { BeforeApply = apply }, 2);

    private void Run(Func<Task> work)
    {
        var task = _screen.Do(work);
        _screen.RunAll();
        task.IsCompleted.Should().BeTrue();
        task.GetAwaiter().GetResult();
    }

    [Fact]
    public void TheLastTwoPagesAndThenOneFullReadPerCommit_OnTheScreen()
    {
        var query = new ItemPages(_table);
        var contexts = new List<SynchronizationContext?>();
        using var live = Open(_ => contexts.Add(SynchronizationContext.Current));
        var notices = 0;
        live.Rows.CollectionChanged += (_, _) => notices++;
        Run(() => live.ShowEndAsync(query));

        live.Rows.Select(v => v.Id).Should().Equal(5, 6, 7, 8);
        query.Pages.Select(p => p.From?.Key).Should().Equal(null, 7);
        query.Pages.Should().OnlyContain(p => p.Direction == PageDirection.Before && p.Timestamp == 8);
        var kept = live.Rows[1];
        var changes = new[] { new Item(9, "full", 55, 9), new Item(6, "full", 75, 10), new Item(10, "full", 10, 11) };
        _table.Commit(changes.Select(row => row.Change).ToArray());
        _table.Publish(changes.Select(row => (row with { Group = "" }).Change).ToArray());
        notices.Should().Be(1);
        _screen.RunAll();

        query.Batches.Should().ContainSingle().Which.Should().BeEquivalentTo(new[] { 9, 6 });
        live.Rows.Select(v => v.Id).Should().Equal(9, 7, 6, 8);
        live.Rows.Should().OnlyContain(v => v.Group == "full");
        live.Rows[2].Should().BeSameAs(kept);
        contexts.Should().HaveCount(6).And.OnlyContain(c => c == _screen);
        notices.Should().Be(2);

        _table.Store(Item.Gone(9, 12), new Item(6, "out", 75, 13).Change, new Item(8, "full", 20, 14).Change);
        _screen.RunAll();
        live.Rows.Select(v => v.Id).Should().Equal(7);
        query.Batches.Should().ContainSingle();
        notices.Should().Be(3);
    }

    [Fact]
    public void ANewerFullRowSkipsItsOwnNotice_AndAMissingOneWaitsForGone()
    {
        var query = new ItemPages(_table);
        using var live = Open();
        Run(() => live.ShowEndAsync(query));
        var view = live.Rows.Last();
        _table.Store(new Item(8, "", 81, 9).Change, new Item(7, "", 71, 10).Change);
        _table.Commit(new Item(8, "full", 82, 11).Change, Item.Gone(7, 12));
        _screen.RunAll();
        view.Applied.Should().Equal(8, 11);
        live.Rows.Should().Contain(v => v.Id == 7);

        _table.Publish(new Item(8, "", 82, 11).Change, Item.Gone(7, 12));
        _screen.RunAll();
        view.Applied.Should().Equal(8, 11);
        query.Batches.Should().ContainSingle();
        live.Rows.Should().NotContain(v => v.Id == 7);
    }

    [Fact]
    public void TheOpeningPagesShareOneCut_AndAChangeBetweenTheReadsIsSeenOnce()
    {
        var query = new ItemPages(_table);
        using var live = Open();
        var first = new TaskCompletionSource<IReadOnlyList<Item>>();
        query.ReadPage = page => page.From is null ? first.Task : Task.FromResult(query.Copy(page));
        var show = _screen.Do(() => live.ShowEndAsync(query));
        // A position reported before the first answer must not start another page.
        _screen.Do(() => live.ReaderMovedAsync(new(5, 6, false)));
        var copy = query.Copy(query.Pages.Single());
        _table.Store(Item.Gone(7, 9), new Item(8, "full", 85, 10).Change);
        first.SetResult(copy);
        _screen.RunAll();

        show.IsCompletedSuccessfully.Should().BeTrue();
        query.Pages.Select(page => page.Timestamp).Should().Equal(8, 8);
        live.Rows.Select(v => v.Id).Should().Equal(5, 6, 8);
        live.Rows.Last().Applied.Should().Equal(10);
    }

    [Fact]
    public void AFailedCopyLeavesTheOldQuestionLive()
    {
        var query = new ItemPages(_table);
        using var live = Open();
        Run(() => live.ShowEndAsync(query));
        var answer = new TaskCompletionSource<IReadOnlyList<Item>>();
        var other = new ItemPages(_table) { ReadPage = _ => answer.Task };
        var show = _screen.Do(() => live.ShowEndAsync(other));
        _table.Store(new Item(9, "full", 90, 9).Change);
        _screen.RunAll();
        live.Rows.Last().Id.Should().Be(9);
        var failure = new IOException();
        answer.SetException(failure);
        _screen.RunAll();
        show.Exception!.InnerException.Should().BeSameAs(failure);
        _table.Store(new Item(10, "full", 100, 10).Change);
        _screen.RunAll();
        live.Rows.Last().Id.Should().Be(10);
        live.Error.Should().BeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailureEndsTheView_EvenWithChangesAlreadyQueued(bool inRead)
    {
        var failure = new IOException();
        var query = new ItemPages(_table);
        using var live = Open(row => { if (row.Key == 9) throw failure; });
        Run(() => live.ShowEndAsync(query));
        if (inRead) query.ReadKeys = _ => throw failure;

        _table.Store(new Item(9, "full", 90, 9).Change);
        _table.Store(new Item(10, "full", 100, 10).Change);
        _screen.RunAll();
        _table.Store(new Item(11, "full", 110, 11).Change);
        _screen.RunAll();

        live.Error.Should().BeSameAs(failure);
        query.Batches.Should().ContainSingle();
        live.Rows.Last().Id.Should().Be(8);
    }

    [Fact]
    public void DisposalWhileReadingFullRowsReportsNothing()
    {
        var read = new TaskCompletionSource<IReadOnlyList<Item>>();
        var query = new ItemPages(_table) { ReadKeys = _ => read.Task };
        using var live = Open();
        Run(() => live.ShowEndAsync(query));
        var next = new Item(9, "full", 90, 9);
        _table.Store(next.Change);
        _screen.RunAll();
        live.Dispose();
        read.SetResult([next]);
        _screen.RunAll();
        live.Rows.Last().Id.Should().Be(8);
        live.Error.Should().BeNull();
    }
}
