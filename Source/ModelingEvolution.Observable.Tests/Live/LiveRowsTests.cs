using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using FluentAssertions;

namespace ModelingEvolution.Observable.Tests.Live;

public class LiveRowsTests
{
    private readonly Screen _screen = new();

    private static LiveRows<int, Item, ItemView> Open(ItemTable table, Action<Item>? beforeApply = null)
        => new(table.Feed, _ => new ItemView { BeforeApply = beforeApply });

    private static IEnumerable<int> Ids(LiveRows<int, Item, ItemView> live) => live.Rows.Select(row => row.Id);

    private static List<NotifyCollectionChangedEventArgs> Notices(LiveRows<int, Item, ItemView> live)
    {
        var notices = new List<NotifyCollectionChangedEventArgs>();
        live.Rows.CollectionChanged += (_, e) => notices.Add(e);
        return notices;
    }

    // ── one question ────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Show_TheRowsOfTheQuestion_InItsOrder_WithOneNotice()
    {
        var table = new ItemTable(new(1, "a", 30, 0), new(2, "b", 10, 1), new(3, "a", 20, 2), new(4, "a", 10, 3));
        using var live = Open(table);
        var notices = Notices(live);

        _screen.Show(live, new ItemQuery("a", table));

        Ids(live).Should().Equal(4, 3, 1);
        notices.Should().ContainSingle().Which.Action.Should().Be(NotifyCollectionChangedAction.Add);
    }

    [Fact]
    public void AFirstRowAtPosition0_OfAnEmptyReadModel_Appears()
    {
        var table = new ItemTable();
        using var live = Open(table);
        _screen.Show(live, new ItemQuery("a", table));

        table.Store(new Item(1, "a", 1, 0).Change);
        _screen.RunAll();

        Ids(live).Should().Equal(1);
        live.Rows[0].Applied.Should().Equal(0);
    }

    [Fact]
    public void AChangeDuringTheCopy_IsInTheViewOnce()
    {
        var table = new ItemTable(new Item(1, "a", 1, 0));
        using var live = Open(table);
        var copy = new TaskCompletionSource<IReadOnlyList<Item>>();
        var shown = _screen.Do(() => live.ShowAsync(new ItemQuery("a", t =>
        {
            t.Should().Be(0);
            return copy.Task;
        })));

        table.Store(new Item(1, "a", 5, 1).Change, new Item(2, "a", 2, 2).Change);
        copy.SetResult(table.Read("a"));   // read late: it holds the change as well, though it is after T
        _screen.RunAll();

        shown.IsCompletedSuccessfully.Should().BeTrue();
        Ids(live).Should().Equal(2, 1);
        live.Rows[1].Applied.Should().Equal(1);
        live.Rows[0].Applied.Should().Equal(2);
    }

    [Fact]
    public void ARowOutsideTheQuestion_IsDropped_AndCostsNoNotice()
    {
        var table = new ItemTable(new Item(1, "a", 1, 0));
        using var live = Open(table);
        _screen.Show(live, new ItemQuery("a", table));
        var notices = Notices(live);

        table.Store(new Item(2, "b", 1, 1).Change);
        _screen.RunAll();

        Ids(live).Should().Equal(1);
        notices.Should().BeEmpty();
    }

    [Fact]
    public void ARowThatNoLongerBelongs_AndOneThatIsGone_Leave()
    {
        var table = new ItemTable(new(1, "a", 1, 0), new(2, "a", 2, 1), new(3, "a", 3, 2));
        using var live = Open(table);
        _screen.Show(live, new ItemQuery("a", table));

        table.Store(new Item(1, "b", 1, 3).Change, Item.Gone(3, 4));
        _screen.RunAll();

        Ids(live).Should().Equal(2);
    }

    [Fact]
    public void ARowThatChanges_KeepsItsViewModel_AndMovesToItsPlace()
    {
        var table = new ItemTable(new(1, "a", 1, 0), new(2, "a", 2, 1), new(3, "a", 3, 2));
        using var live = Open(table);
        _screen.Show(live, new ItemQuery("a", table));
        var (first, notices) = (live.Rows[0], Notices(live));

        table.Store(new Item(1, "a", 9, 3).Change);
        _screen.RunAll();

        Ids(live).Should().Equal(2, 3, 1);
        live.Rows[2].Should().BeSameAs(first);
        notices.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { Action = NotifyCollectionChangedAction.Move, OldStartingIndex = 0, NewStartingIndex = 2 });

        table.Store(new Item(1, "a", 0, 4).Change);
        _screen.RunAll();

        Ids(live).Should().Equal(1, 2, 3);
        notices.Should().HaveCount(2).And.Subject.Last().Should().BeEquivalentTo(
            new { Action = NotifyCollectionChangedAction.Move, OldStartingIndex = 2, NewStartingIndex = 0 });
    }

    [Fact]
    public void ARowThatChangesInItsPlace_RaisesOnlyItsProperties()
    {
        var table = new ItemTable(new(1, "a", 10, 0), new(2, "a", 20, 1));
        using var live = Open(table);
        _screen.Show(live, new ItemQuery(null, table));
        var notices = Notices(live);
        var raised = new List<string?>();
        live.Rows[0].PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        table.Store(new Item(1, "a", 11, 2).Change);
        _screen.RunAll();

        raised.Should().Equal(nameof(ItemView.Rank));
        notices.Should().BeEmpty();
    }

    [Fact]
    public void ACommitOfManyRows_RaisesOneNotice()
    {
        var table = new ItemTable(Enumerable.Range(0, 10).Select(n => new Item(n, "a", n, n)).ToArray());
        using var live = Open(table);
        _screen.Show(live, new ItemQuery("a", table));
        var notices = Notices(live);

        table.Store(new Item(20, "a", 20, 20).Change, new Item(21, "a", 21, 21).Change);
        _screen.RunAll();
        table.Store(Item.Gone(4, 22), Item.Gone(5, 23), Item.Gone(6, 24));
        _screen.RunAll();
        table.Store(new Item(0, "a", 30, 25).Change, Item.Gone(8, 26), new Item(27, "a", 5, 27).Change);
        _screen.RunAll();

        notices.Select(notice => notice.Action).Should().Equal(
            NotifyCollectionChangedAction.Add, NotifyCollectionChangedAction.Remove, NotifyCollectionChangedAction.Reset);
        notices[0].NewItems!.Count.Should().Be(2);
        notices[1].OldItems!.Count.Should().Be(3);
        notices[1].OldStartingIndex.Should().Be(4);
        Ids(live).Should().Equal(1, 2, 3, 27, 7, 9, 20, 21, 0);
    }

    // ── threads ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void WithAContext_RowsAreAppliedOnlyThere()
    {
        var table = new ItemTable(new Item(1, "a", 1, 0));
        var on = new List<SynchronizationContext?>();
        using var live = Open(table, _ => on.Add(SynchronizationContext.Current));
        _screen.Show(live, new ItemQuery("a", table));

        table.Store(new Item(2, "a", 2, 1).Change);

        Ids(live).Should().Equal([1], "the publisher only queues");
        _screen.RunAll();
        Ids(live).Should().Equal(1, 2);
        on.Should().HaveCount(2).And.OnlyContain(context => context == _screen);
    }

    [Fact]
    public async Task WithoutAContext_RowsAreAppliedOnThePool_OneCommitAtATime_InOrder()
    {
        const int Commits = 500;
        var table = new ItemTable(new Item(1, "a", 1, 0));
        int publisherId = 0, inside = 0, overlaps = 0, elsewhere = 0;
        var done = new TaskCompletionSource();
        using var live = Open(table, row =>
        {
            if (Interlocked.Increment(ref inside) > 1) Interlocked.Increment(ref overlaps);
            if (!Thread.CurrentThread.IsThreadPoolThread || Environment.CurrentManagedThreadId == Volatile.Read(ref publisherId))
                Interlocked.Increment(ref elsewhere);
            Thread.SpinWait(500);
            Interlocked.Decrement(ref inside);
            if (row.Timestamp == Commits) done.SetResult();
        });
        await Task.Run(() => live.ShowAsync(new ItemQuery("a", table)));

        // A second question arrives while the commits do.
        var publisher = new Thread(() =>
        {
            Volatile.Write(ref publisherId, Environment.CurrentManagedThreadId);
            for (var at = 1; at <= Commits; at++) table.Feed.Publish(at, [new Item(1, "a", 1, at).Change]);
        });
        publisher.Start();
        await Task.Run(() => live.ShowAsync(new ItemQuery(null, _ => Task.FromResult<IReadOnlyList<Item>>([new(1, "a", 1, 0)]))));
        publisher.Join();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20));

        overlaps.Should().Be(0);
        elsewhere.Should().Be(0);
        live.Rows[0].Applied.Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task ASlowScreen_HoldsUpNeitherThePublisherNorAnotherScreen()
    {
        var table = new ItemTable(new Item(1, "a", 1, 0));
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource();
        using var slow = Open(table, row =>
        {
            if (row.Timestamp == 0) return;
            entered.TrySetResult();
            release.Wait();
        });
        using var other = Open(table);
        await Task.Run(() => slow.ShowAsync(new ItemQuery("a", table)));
        _screen.Show(other, new ItemQuery("a", table));
        try
        {
            table.Store(new Item(1, "a", 2, 1).Change);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));

            await Task.Run(() => table.Store(new Item(2, "a", 3, 2).Change)).WaitAsync(TimeSpan.FromSeconds(20));
            _screen.RunAll();

            Ids(other).Should().Equal(1, 2);
            Ids(slow).Should().Equal(1);
        }
        finally
        {
            release.Set();
        }
    }

    // ── a failure while applying ────────────────────────────────────────────────────────────

    [Fact]
    public void ARowThatCannotBeApplied_EndsThisViewOnly_AndIsNotTriedAgain()
    {
        var table = new ItemTable(new Item(1, "a", 1, 0));
        var failure = new InvalidOperationException("no");
        var tries = 0;
        using var live = Open(table, row =>
        {
            if (row.Timestamp != 1) return;
            tries++;
            throw failure;
        });
        using var other = Open(table);
        var raised = new List<string?>();
        live.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        _screen.Show(live, new ItemQuery("a", table));
        _screen.Show(other, new ItemQuery("a", table));

        table.Store(new Item(2, "a", 2, 1).Change);
        table.Store(new Item(3, "a", 3, 2).Change);
        _screen.RunAll();

        live.Error.Should().BeSameAs(failure);
        raised.Should().Equal(nameof(live.Error));
        tries.Should().Be(1);
        Ids(live).Should().Equal([1], "after a lost change no later one is shown");
        other.Error.Should().BeNull();
        Ids(other).Should().Equal(1, 2, 3);
    }

    [Fact]
    public void AfterAnError_TheNextQuestionShowsItsRows_AndClearsIt()
    {
        var table = new ItemTable(new(1, "a", 1, 0), new(2, "a", 2, 1));
        var broken = true;
        using var live = Open(table, row =>
        {
            if (broken && row.Timestamp == 3) throw new InvalidOperationException("no");
        });
        _screen.Show(live, new ItemQuery("a", table));
        table.Store(Item.Gone(2, 2), new Item(1, "a", 7, 3).Change);
        _screen.RunAll();
        live.Error.Should().NotBeNull();

        broken = false;
        _screen.Show(live, new ItemQuery("a", table));

        live.Error.Should().BeNull();
        Ids(live).Should().Equal(1);
        live.Rows[0].Applied.Should().Equal([0, 3], "a row its view-model broke off in is applied again");
    }

    [Fact]
    public void ACopyThatCannotBeApplied_SetsTheError_AndDoesNotThrowToTheCaller()
    {
        var table = new ItemTable(new Item(1, "a", 1, 0));
        var failure = new InvalidOperationException("no");
        using var live = Open(table, _ => throw failure);

        _screen.Show(live, new ItemQuery("a", table));

        live.Error.Should().BeSameAs(failure);
        live.Rows.Should().BeEmpty();
    }

    // ── a second question ───────────────────────────────────────────────────────────────────

    [Fact]
    public void UntilTheNewRowsAreThere_TheOldQuestionStaysLive()
    {
        var table = new ItemTable(new(1, "a", 1, 0), new(2, "b", 2, 1));
        using var live = Open(table);
        _screen.Show(live, new ItemQuery("a", table));
        var copy = new TaskCompletionSource<IReadOnlyList<Item>>();

        _screen.Do(() => live.ShowAsync(new ItemQuery("b", _ => copy.Task)));
        table.Store(new Item(3, "a", 3, 2).Change, new Item(4, "b", 4, 3).Change);
        _screen.RunAll();
        Ids(live).Should().Equal(1, 3);

        var notices = Notices(live);
        copy.SetResult([new(2, "b", 2, 1)]);
        _screen.RunAll();
        Ids(live).Should().Equal(2, 4);
        notices.Should().ContainSingle();

        table.Store(new Item(5, "a", 5, 4).Change, new Item(6, "b", 6, 5).Change);
        _screen.RunAll();
        Ids(live).Should().Equal(2, 4, 6);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARowThatWentWhileTheRowsWereRead_DoesNotComeBack(bool oldQueueApplied)
    {
        var table = new ItemTable(new(1, "a", 1, 0), new(2, "a", 2, 1));
        using var live = Open(table);
        _screen.Show(live, new ItemQuery("a", table));
        var copy = new TaskCompletionSource<IReadOnlyList<Item>>();
        _screen.Do(() => live.ShowAsync(new ItemQuery(null, _ => copy.Task)));
        var read = table.Read(null);

        table.Store(Item.Gone(2, 2));
        if (oldQueueApplied) _screen.RunAll();
        copy.SetResult(read);
        _screen.RunAll();

        Ids(live).Should().Equal(1);
    }

    [Fact]
    public void ARowThatWentUpToT_AndStillWaitsInTheOldQueue_DoesNotStay()
    {
        // The new rows are shown before the old queue has been applied: a screen without a context can come to that, and
        // here the commit is taken in on a second screen that does not run.
        var table = new ItemTable(new(1, "a", 1, 0), new(2, "a", 2, 1));
        using var live = Open(table);
        var stopped = new Screen();
        stopped.Show(live, new ItemQuery("a", table));

        table.Store(Item.Gone(2, 2));
        table.Store(new Item(3, "a", 3, 3).Change);
        _screen.Show(live, new ItemQuery(null, table));

        Ids(live).Should().Equal(1, 3);
        stopped.RunAll();
        Ids(live).Should().Equal(1, 3);
        live.Rows.Should().OnlyContain(row => row.Applied.Count == 1);
    }

    [Fact]
    public void ARowStoredButNotYetPublished_StaysWhenTheQuestionChanges()
    {
        var table = new ItemTable(new(1, "a", 1, 0), new(2, "a", 2, 1));
        using var live = Open(table);
        _screen.Show(live, new ItemQuery("a", table));
        var view = live.Rows[0];
        var change = new Item(1, "a", 3, 2).Change;

        table.Commit(change);
        _screen.Show(live, new ItemQuery(null, table));   // the copy leaves row 1 out: it is after T
        Ids(live).Should().Equal(1, 2);

        table.Publish(change);
        _screen.RunAll();
        Ids(live).Should().Equal(2, 1);
        live.Rows[1].Should().BeSameAs(view);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhenTheNewQuestionFails_TheCallerGetsTheException_AndTheOldRowsStayLive(bool inTheQuestionItself)
    {
        var table = new ItemTable(new Item(1, "a", 1, 0));
        using var live = Open(table);
        _screen.Show(live, new ItemQuery("a", table));
        var failure = new InvalidOperationException("no database");
        var query = inTheQuestionItself
            ? new ItemQuery(null, table) { BeforeContains = _ => throw failure }
            : new ItemQuery(null, _ => Task.FromException<IReadOnlyList<Item>>(failure));

        table.Store(new Item(2, "a", 2, 1).Change);
        var shown = _screen.Do(() => live.ShowAsync(query));
        _screen.RunAll();
        table.Store(new Item(3, "a", 3, 2).Change);
        _screen.RunAll();

        shown.Exception!.InnerException.Should().BeSameAs(failure);
        live.Error.Should().BeNull();
        Ids(live).Should().Equal(1, 2, 3);
    }

    [Fact]
    public void ACancelledRead_ThrowsToTheCaller_AndTheOldRowsStayLive()
    {
        var table = new ItemTable(new Item(1, "a", 1, 0));
        using var live = Open(table);
        _screen.Show(live, new ItemQuery("a", table));
        using var cancel = new CancellationTokenSource();
        var never = new TaskCompletionSource<IReadOnlyList<Item>>();

        var shown = _screen.Do(() => live.ShowAsync(new ItemQuery(null, _ => never.Task), cancel.Token));
        cancel.Cancel();
        SpinWait.SpinUntil(() => _screen.HasWork, TimeSpan.FromSeconds(20));
        table.Store(new Item(2, "a", 2, 1).Change);
        _screen.RunAll();

        shown.IsCanceled.Should().BeTrue();
        Ids(live).Should().Equal(1, 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheLastCallWins_WhateverComesOfTheOneBefore(bool earlierFails)
    {
        var table = new ItemTable(new(1, "a", 1, 0), new(2, "b", 2, 1));
        using var live = Open(table);
        var slow = new TaskCompletionSource<IReadOnlyList<Item>>();
        var first = _screen.Do(() => live.ShowAsync(new ItemQuery("a", _ => slow.Task)));

        _screen.Show(live, new ItemQuery("b", table));
        if (earlierFails) slow.SetException(new InvalidOperationException("late"));
        else slow.SetResult(table.Read("a"));
        _screen.RunAll();
        table.Store(new Item(3, "a", 3, 2).Change, new Item(4, "b", 4, 3).Change);
        _screen.RunAll();

        first.IsCompletedSuccessfully.Should().BeTrue("an overtaken call has nothing to say");
        Ids(live).Should().Equal(2, 4);
    }

    [Fact]
    public void AQuestionAskedByAListener_IsShownAfterTheCommitIsApplied()
    {
        var table = new ItemTable(new(1, "a", 1, 0), new(2, "b", 2, 1));
        using var live = Open(table);
        _screen.Show(live, new ItemQuery("a", table));
        var atReturn = new List<int>();
        var asked = false;
        live.Rows.CollectionChanged += (_, _) =>
        {
            if (asked) return;
            asked = true;
            _ = live.ShowAsync(new ItemQuery("b", table));
            atReturn.AddRange(Ids(live));
        };

        table.Store(new Item(3, "a", 3, 2).Change);
        _screen.RunAll();

        atReturn.Should().Equal(1, 3);
        Ids(live).Should().Equal(2);
        live.Error.Should().BeNull();
    }

    // ── the end ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void AfterDispose_NothingIsReported_NotEvenWhatWaits()
    {
        var table = new ItemTable(new Item(1, "a", 1, 0));
        var live = Open(table);
        _screen.Show(live, new ItemQuery("a", table));
        var notices = Notices(live);
        var properties = 0;
        live.PropertyChanged += (_, _) => properties++;
        live.Rows[0].PropertyChanged += (_, _) => properties++;
        var copy = new TaskCompletionSource<IReadOnlyList<Item>>();
        var pending = _screen.Do(() => live.ShowAsync(new ItemQuery(null, _ => copy.Task)));

        table.Store(new Item(1, "a", 2, 1).Change, new Item(2, "a", 3, 2).Change);
        live.Dispose();
        live.Dispose();
        table.Store(new Item(3, "a", 4, 3).Change);
        copy.SetException(new InvalidOperationException("late"));
        _screen.RunAll();

        pending.IsCompletedSuccessfully.Should().BeTrue();
        notices.Should().BeEmpty();
        properties.Should().Be(0);
        live.Error.Should().BeNull();
        FluentActions.Awaiting(() => live.ShowAsync(new ItemQuery("a", table))).Should().ThrowAsync<ObjectDisposedException>();
    }

    [Fact]
    public void DisposedByAListener_TheRestOfTheCommitIsNotReported()
    {
        var table = new ItemTable(new(1, "a", 1, 0), new(2, "a", 2, 1));
        var live = Open(table);
        _screen.Show(live, new ItemQuery("a", table));
        var notices = Notices(live);
        live.Rows[0].PropertyChanged += (_, _) => live.Dispose();

        table.Store(new Item(1, "a", 9, 2).Change, new Item(2, "a", 8, 3).Change);
        _screen.RunAll();

        notices.Should().BeEmpty();
        live.Rows[1].Applied.Should().Equal(1);
    }

    [Fact]
    public async Task DisposedFromAnotherThread_NothingIsReportedOnceDisposeHasReturned()
    {
        for (var round = 0; round < 200; round++)
        {
            var table = new ItemTable(new Item(1, "a", 1, 0));
            var applied = 0;
            var live = Open(table, _ => Interlocked.Increment(ref applied));
            await Task.Run(() => live.ShowAsync(new ItemQuery("a", table)));
            var publisher = Task.Run(() =>
            {
                for (var at = 1; at <= 300; at++) table.Feed.Publish(at, [new Item(1, "a", 1, at).Change]);
            });
            SpinWait.SpinUntil(() => Volatile.Read(ref applied) > 5 || publisher.IsCompleted);

            live.Dispose();
            var atDispose = Volatile.Read(ref applied);
            await publisher;
            await Task.Yield();

            Volatile.Read(ref applied).Should().Be(atDispose, $"round {round}");
        }
    }

    [Fact]
    public void AfterDispose_TheFeedHoldsNoReferenceToTheView_ThoughAReadIsStillPending()
    {
        var table = new ItemTable(new Item(1, "a", 1, 0));
        var view = OpenAndDispose(table);

        for (var n = 0; n < 5 && view.IsAlive; n++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        view.IsAlive.Should().BeFalse();
        GC.KeepAlive(table);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference OpenAndDispose(ItemTable table)
    {
        var live = Open(table);
        _screen.Show(live, new ItemQuery("a", table));
        // Two reads that never end: one overtaken, one by the last call.
        for (var n = 0; n < 2; n++)
            _screen.Do(() => live.ShowAsync(new ItemQuery("a", _ => new TaskCompletionSource<IReadOnlyList<Item>>().Task)));
        live.Dispose();
        _screen.RunAll();
        return new WeakReference(live);
    }

    [Fact]
    public void ALateCopyWithANewerRowIsNotOverwrittenByTheQueue()
    {
        var table = new ItemTable();
        using var live = Open(table);
        var copy = new TaskCompletionSource<IReadOnlyList<Item>>();
        _screen.Do(() => live.ShowAsync(new ItemQuery(null, _ => copy.Task)));
        table.Store(new Item(1, "a", 1, 0).Change);
        copy.SetResult([new Item(1, "a", 2, 1)]);
        _screen.RunAll();
        live.Rows.Single().Applied.Should().Equal(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFailedOrOvertakenQuestionDoesNotRetainLaterCommits(bool failed)
    {
        var table = new ItemTable();
        using var live = Open(table, _ => throw new IOException());
        if (!failed)
            _screen.Do(() => live.ShowAsync(new ItemQuery(null, _ => new TaskCompletionSource<IReadOnlyList<Item>>().Task)));
        _screen.Show(live, new ItemQuery(null, table));
        if (failed)
        {
            table.Store(new Item(1, "a", 1, 0).Change);
            _screen.RunAll();
            live.Error.Should().NotBeNull();
        }
        else live.Dispose();

        var commit = Publish(table);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        commit.IsAlive.Should().BeFalse();
        GC.KeepAlive(table);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Publish(ItemTable table)
    {
        var changes = new[] { new Item(2, "a", 2, 1).Change };
        table.Publish(changes);
        return new WeakReference(changes);
    }

    [Fact]
    public void DisposeWaitsForAnApplyAlreadyUnderWay()
    {
        var table = new ItemTable();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var live = Open(table, _ =>
        {
            entered.Set();
            release.Wait();
        });
        _screen.Show(live, new ItemQuery(null, table));
        table.Store(new Item(1, "a", 1, 0).Change);
        var applying = new Thread(_screen.RunAll);
        applying.Start();
        using var started = new ManualResetEventSlim();
        var disposing = new Thread(() =>
        {
            started.Set();
            live.Dispose();
        });
        try
        {
            entered.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
            disposing.Start();
            started.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
            disposing.Join(TimeSpan.FromMilliseconds(250)).Should().BeFalse();
        }
        finally
        {
            release.Set();
            applying.Join();
            if (disposing.IsAlive) disposing.Join();
        }
    }
}
