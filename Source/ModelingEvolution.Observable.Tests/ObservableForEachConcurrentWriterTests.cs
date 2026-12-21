using System.Diagnostics;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using ModelingEvolution.Observable.Blazor;

namespace ModelingEvolution.Observable.Tests;

/// <summary>
/// A writer thread changes the source while the list renders. These tests measure overlap with the writer,
/// so they run alone: in parallel with other classes on a loaded host the overlap precondition failed.
/// </summary>
[Collection(nameof(ConcurrentWriters))]
public class ObservableForEachConcurrentWriterTests
{
    public static TheoryData<ObservableForEachMode, bool, bool> WriterCases => new()
    {
        // (mode, the library's collection, inpc)
        { ObservableForEachMode.All, false, false }, { ObservableForEachMode.All, true, false },
        { ObservableForEachMode.All, false, true }, { ObservableForEachMode.All, true, true },
        { ObservableForEachMode.Virtualized, false, false }, { ObservableForEachMode.Virtualized, true, false },
        { ObservableForEachMode.Virtualized, false, true }, { ObservableForEachMode.Virtualized, true, true },
    };

    [Theory]
    [MemberData(nameof(WriterCases))]
    public void WriterInsertsAndRemoves_RowsKeyedById_NeverThrow_QuietRenderShowsTheSource(
        ObservableForEachMode mode, bool libraryCollection, bool inpc)
    {
        // Measured by the PR #2 review: keyed by Id, 16 to 20 of 20 such runs threw a duplicate key.
        const int Size = 40, Mutations = 3000;
        using var ctx = ObservableForEachVirtualizedTests.NewContext();
        IList<IdCard> source = libraryCollection
            ? new ObservableCollection<IdCard>()
            : new System.Collections.ObjectModel.ObservableCollection<IdCard>();
        for (var i = 0; i < Size; i++) source.Add(new IdCard($"s{i}", "s"));
        var cut = ObservableForEachIdTests.RenderList(ctx, (IReadOnlyList<IdCard>)source, inpc, mode);

        // Every change renders (CollectionChanged), and the test thread renders as fast as it can meanwhile,
        // so walks run while the writer shifts the list.
        Exception? writerFailure = null;
        var writer = new Thread(() =>
        {
            var random = new Random(1);
            try
            {
                for (var n = 0; n < Mutations; n++)
                {
                    if (source.Count <= Size / 2 || (source.Count < Size * 2 && random.Next(2) == 0))
                        source.Insert(random.Next(source.Count + 1), new IdCard($"w{n}", "w"));
                    else
                        source.RemoveAt(random.Next(source.Count));
                    Thread.SpinWait(random.Next(200));
                }
            }
            catch (Exception e) { writerFailure = e; }
        });
        writer.Start();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (writer.IsAlive && watch.Elapsed < TimeSpan.FromSeconds(20))
            ObservableForEachIdTests.RenderAgain(cut);
        writer.Join();

        writerFailure.Should().BeNull();
        ctx.Renderer.UnhandledException.IsCompleted.Should().BeFalse(
            ctx.Renderer.UnhandledException.IsCompleted ? ctx.Renderer.UnhandledException.Result.Message : "");

        // Quiet: one more render shows exactly the source (at most 80 rows, all inside Virtualize's first window).
        ObservableForEachIdTests.RenderAgain(cut);
        cut.WaitForAssertion(() => ObservableForEachIdTests.Names(cut).Should().Equal(source.Select(m => m.Name)));
    }

    [Fact]
    public void SourceMutatedByAnotherThread_DuringManyRefreshes_NeverThrows()
    {
        // Rows keyed by Id (IdCard). A Move or an insert/remove ahead of the walk hands the window the SAME
        // item twice; it is drawn once (owner 2026-12-19, "1. Skip"), so no duplicate key is thrown.
        // System.Collections.ObjectModel.ObservableCollection is NOT safe to read while another thread
        // writes: its indexer throws ArgumentOutOfRangeException when the list shrank after Count was read,
        // and an item slot may be read mid-shift. This is the hostile source the tolerant walk is for.
        using var ctx = ObservableForEachVirtualizedTests.NewContext();
        var source = new System.Collections.ObjectModel.ObservableCollection<IdCard>();
        for (var i = 0; i < 1000; i++) source.Add(new IdCard($"m{i}", $"message {i}"));

        RenderFragment<IdCard> nullTolerant = item => b =>
        {
            b.OpenElement(0, "div");
            b.AddAttribute(1, "class", "card");
            b.AddAttribute(2, "data-id", item?.Name);
            b.AddContent(3, item?.Name);
            b.CloseElement();
        };
        var cut = ctx.Render<ObservableForEach<IdCard>>(ps => ps
            .Add(p => p.ItemSource, source)
            .Add(p => p.Mode, ObservableForEachMode.Virtualized)
            .Add(p => p.IsNotifyPropertyChangedEnabled, false)
            .Add(p => p.ChildContent, nullTolerant));

        // A burst of 3000 changes. Every change queues one refresh on the renderer (as in the All mode,
        // which queues one render per change); a writer at full speed for seconds only measures how long
        // bUnit takes to drain that queue.
        const int Burst = 3000;
        var writerMutations = 0;
        Exception? writerFailure = null;
        var writer = new Thread(() =>
        {
            var random = new Random(1);
            try
            {
                while (writerMutations < Burst)
                {
                    switch (random.Next(5))
                    {
                        case 3:
                        case 4: if (source.Count > 0) source[random.Next(source.Count)] = new IdCard($"w{writerMutations}", "w"); break;
                        case 0: source.Insert(random.Next(source.Count + 1), new IdCard($"w{writerMutations}", "w")); break;
                        case 1: if (source.Count > 1) source.RemoveAt(random.Next(source.Count)); break;
                        default: if (source.Count > 1) source.Move(random.Next(source.Count), random.Next(source.Count)); break;
                    }
                    // About one change per millisecond, so the spacer callbacks run between the changes.
                    if (++writerMutations % 2 == 0) Thread.Sleep(1);
                }
            }
            catch (Exception e) { writerFailure = e; }
        });
        writer.Start();

        var scrolls = 0;
        var seenMidBurst = new HashSet<int>();   // writer progress seen at each callback, strictly inside the burst
        var random = new Random(2);
        var watch = Stopwatch.StartNew();
        while (writer.IsAlive && watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            var progress = Volatile.Read(ref writerMutations);
            ObservableForEachVirtualizedTests.ScrollTo(ctx, cut, random.Next(900));
            scrolls++;
            var now = Volatile.Read(ref writerMutations);
            if (progress > 0 && now > progress && now < Burst) seenMidBurst.Add(progress);
        }
        writer.Join();
        Console.WriteLine($"STRESS mutations={writerMutations} scrolls={scrolls} overlapping={seenMidBurst.Count} elapsed={watch.ElapsedMilliseconds}ms");

        writerFailure.Should().BeNull();
        ctx.Renderer.UnhandledException.IsCompleted.Should().BeFalse(
            ctx.Renderer.UnhandledException.IsCompleted ? ctx.Renderer.UnhandledException.Result.ToString() : "no render failed");
        writerMutations.Should().Be(Burst);
        // The race is real: callbacks ran while the writer changed the source under them (the writer's
        // count moved during the callback), at 100 or more different points of the burst.
        seenMidBurst.Count.Should().BeGreaterThanOrEqualTo(100, "the spacer callbacks must overlap the writer's changes");

        // Quiet again: one more refresh shows exactly the source's window.
        source.Add(new IdCard("last", "last"));
        ObservableForEachVirtualizedTests.ScrollTo(ctx, cut, 0);
        cut.WaitForAssertion(() => ObservableForEachVirtualizedTests.RenderedIds(cut).Should().Equal(source.Take(ObservableForEachVirtualizedTests.WindowSize).Select(m => m.Name)));
    }
}

[CollectionDefinition(nameof(ConcurrentWriters), DisableParallelization = true)]
public class ConcurrentWriters;
