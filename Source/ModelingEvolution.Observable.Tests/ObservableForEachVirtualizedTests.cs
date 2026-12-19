using System.Diagnostics;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using ModelingEvolution.Observable.Blazor;

namespace ModelingEvolution.Observable.Tests;

/// <summary>
/// <see cref="ObservableForEach{TItem}"/> with <c>Mode = Virtualized</c>.
///
/// bUnit has no browser, so there is no scroll and no IntersectionObserver. bUnit's built-in handler for
/// <c>Blazor._internal.Virtualize.init</c> answers the first render with a huge viewport; after that
/// these tests play the browser's part by calling the same JS-invokable callbacks Virtualize's script
/// calls (<c>OnSpacerBeforeVisible</c> / <c>OnSpacerAfterVisible</c>) with a viewport of 500 px.
/// </summary>
public class ObservableForEachVirtualizedTests
{
    private const float ItemHeight = 50f;          // Virtualize's default ItemSize
    private const float ViewportHeight = 500f;     // ten items
    private const int OverscanCount = 3;           // Virtualize's default
    private const int WindowSize = (int)(ViewportHeight / ItemHeight) + 2 * OverscanCount; // 16

    private static ObservableCollection<CardModel> Items(int count)
    {
        var c = new ObservableCollection<CardModel>();
        for (var i = 0; i < count; i++) c.Add(new CardModel($"m{i}", $"message {i}"));
        return c;
    }

    private static IRenderedComponent<ObservableForEach<CardModel>> RenderVirtualized(
        BunitContext ctx,
        IReadOnlyList<CardModel> source,
        bool inpc = true,
        Predicate<CardModel>? filter = null,
        Func<CardModel, object?>? key = null,
        RenderFragment? emptyContent = null)
        => ctx.Render<ObservableForEach<CardModel>>(ps =>
        {
            ps.Add(p => p.ItemSource, source)
              .Add(p => p.Mode, ObservableForEachMode.Virtualized)
              .Add(p => p.IsNotifyPropertyChangedEnabled, inpc)
              .Add(p => p.ChildContent, CardFragments.Plain);
            if (filter is not null) ps.Add(p => p.Filter, filter);
            if (key is not null) ps.Add(p => p.Key, key);
            if (emptyContent is not null) ps.Add(p => p.EmptyContent, emptyContent);
        });

    private static List<string> RenderedIds(IRenderedComponent<ObservableForEach<CardModel>> cut)
        => cut.FindAll("div.card").Select(e => e.GetAttribute("data-id")!).ToList();

    /// <summary>
    /// Plays the browser: the before-spacer is visible with <paramref name="itemsScrolledPast"/> items
    /// above the viewport (0 = top of the list).
    /// </summary>
    private static void ScrollTo(BunitContext ctx, IRenderedComponent<ObservableForEach<CardModel>> cut, int itemsScrolledPast)
        => Callback(ctx, cut, "OnSpacerBeforeVisible", (itemsScrolledPast + OverscanCount) * ItemHeight);

    /// <summary>Plays the browser: the after-spacer is visible, i.e. the viewport is at the end of the list.</summary>
    private static void ScrollToEnd(BunitContext ctx, IRenderedComponent<ObservableForEach<CardModel>> cut)
        => Callback(ctx, cut, "OnSpacerAfterVisible", 0f);

    private static void Callback(BunitContext ctx, IRenderedComponent<ObservableForEach<CardModel>> cut, string name, float spacerSize)
    {
        // The argument Virtualize passed to Blazor._internal.Virtualize.init is a
        // DotNetObjectReference<VirtualizeJsInterop> (internal type), the object its script calls back.
        var reference = ctx.JSInterop.Invocations["Blazor._internal.Virtualize.init"].Last().Arguments[0]!;
        var interop = reference.GetType().GetProperty("Value")!.GetValue(reference)!;
        var callback = interop.GetType().GetMethod(name)!;
        // spacerSeparation = the height of the items now rendered, so Virtualize keeps its 50 px item size.
        var separation = cut.FindAll("div.card").Count * ItemHeight;
        cut.InvokeAsync(() => callback.Invoke(interop, [spacerSize, separation, ViewportHeight])).GetAwaiter().GetResult();
    }

    [Fact]
    public void ThousandItems_RendersOnlyTheWindowAroundTheViewport()
    {
        using var ctx = new BunitContext();
        var source = Items(1000);

        var cut = RenderVirtualized(ctx, source);
        // bUnit's handler reports a huge viewport; Virtualize caps the window at MaxItemCount (100) + 2 x overscan.
        RenderedIds(cut).Should().HaveCount(100 + 2 * OverscanCount);

        ScrollTo(ctx, cut, 0);
        RenderedIds(cut).Should().Equal(source.Take(WindowSize).Select(m => m.Id));

        ScrollTo(ctx, cut, 500);
        RenderedIds(cut).Should().Equal(source.Skip(500).Take(WindowSize).Select(m => m.Id));
    }

    [Fact]
    public void ItemPropertyChanged_RedrawsOnlyThatItem()
    {
        // bUnit's RenderCount also counts the renders of a component's descendants, so it cannot tell
        // "this item was redrawn" from "the list was redrawn". Each card writes its own render count instead.
        using var ctx = new BunitContext();
        var source = Items(1000);
        var cut = ctx.Render<ObservableForEach<CardModel>>(ps => ps
            .Add(p => p.ItemSource, source)
            .Add(p => p.Mode, ObservableForEachMode.Virtualized)
            .Add(p => p.IsNotifyPropertyChangedEnabled, true)
            .Add(p => p.ChildContent, item => b =>
            {
                b.OpenComponent<RenderCountingCard>(0);
                b.AddComponentParameter(1, nameof(RenderCountingCard.Model), item);
                b.CloseComponent();
            }));
        ScrollTo(ctx, cut, 0);

        Dictionary<string, int> Renders() => cut.FindAll("div.card")
            .ToDictionary(e => e.GetAttribute("data-id")!, e => int.Parse(e.GetAttribute("data-renders")!));
        var before = Renders();
        before.Should().HaveCount(WindowSize);

        source[5].Text = "changed";   // from the test thread, not the renderer's
        cut.WaitForAssertion(() => cut.Find("div.card[data-id=m5]").TextContent.Should().Be("changed"));

        var after = Renders();
        after["m5"].Should().Be(before["m5"] + 1);
        after.Where(kv => kv.Key != "m5").Should().OnlyContain(kv => kv.Value == before[kv.Key],
            "only the item that changed is redrawn");
    }

    /// <summary>A card that writes how many times it has rendered into its own markup.</summary>
    private sealed class RenderCountingCard : ComponentBase
    {
        private int _renders;

        [Parameter] public CardModel Model { get; set; } = default!;

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "card");
            builder.AddAttribute(2, "data-id", Model.Id);
            builder.AddAttribute(3, "data-renders", ++_renders);
            builder.AddContent(4, Model.Text);
            builder.CloseElement();
        }
    }

    public static TheoryData<bool, bool> Shapes => new()
    {
        { true, false }, { true, true }, { false, false }, { false, true }  // (inpc, keyed)
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void AddRemoveMove_AreShownAfterTheChange(bool inpc, bool keyed)
    {
        using var ctx = new BunitContext();
        var source = Items(1000);
        var cut = RenderVirtualized(ctx, source, inpc, key: keyed ? m => m.Id : null);
        ScrollTo(ctx, cut, 0);

        // The test thread is not the renderer's: the source changes on another thread, as a read model does.
        void Expect() => cut.WaitForAssertion(() =>
            RenderedIds(cut).Should().Equal(source.Take(WindowSize).Select(m => m.Id)));

        source.Insert(0, new CardModel("new", "inserted"));
        Expect();
        RenderedIds(cut)[0].Should().Be("new");

        source.RemoveAt(3);
        Expect();

        source.Move(0, 7);
        Expect();
        RenderedIds(cut)[7].Should().Be("new");
    }

    public static TheoryData<ObservableForEachMode, bool> ModesAndShapes => new()
    {
        { ObservableForEachMode.All, true }, { ObservableForEachMode.All, false },
        { ObservableForEachMode.Virtualized, true }, { ObservableForEachMode.Virtualized, false }  // (mode, inpc)
    };

    /// <summary>
    /// The commonest change of a read model (owner 2026-12-19): REPLACE at an index (<c>list[i] = x</c>),
    /// made on a thread that is not the renderer's. The row at that index shows the new item; with a Key
    /// every other row keeps its component instance.
    /// </summary>
    [Theory]
    [MemberData(nameof(ModesAndShapes))]
    public void ReplaceAtIndex_ShowsTheNewItem_OtherRowsKeepTheirInstance(ObservableForEachMode mode, bool inpc)
    {
        using var ctx = new BunitContext();
        var source = Items(mode == ObservableForEachMode.All ? WindowSize : 1000);
        var cut = ctx.Render<ObservableForEach<CardModel>>(ps => ps
            .Add(p => p.ItemSource, source)
            .Add(p => p.Mode, mode)
            .Add(p => p.IsNotifyPropertyChangedEnabled, inpc)
            .Add(p => p.Key, m => m.Id)
            .Add(p => p.ChildContent, CardFragments.Plain));
        if (mode == ObservableForEachMode.Virtualized) ScrollTo(ctx, cut, 0);

        var before = cut.FindAll("div.card").ToDictionary(e => e.GetAttribute("data-id")!, e => e.GetAttribute("data-instance")!);

        source[4] = new CardModel("r4", "replaced");

        cut.WaitForAssertion(() => RenderedIds(cut)[4].Should().Be("r4"));
        RenderedIds(cut).Should().Equal(source.Take(WindowSize).Select(m => m.Id));
        var after = cut.FindAll("div.card").ToDictionary(e => e.GetAttribute("data-id")!, e => e.GetAttribute("data-instance")!);
        before.Keys.Where(id => id != "m4").Should().OnlyContain(id => after[id] == before[id],
            "a keyed row that was not replaced keeps its component instance");
    }

    [Fact]
    public void FilterChanged_ShowsOnlyTheNewMatches()
    {
        using var ctx = new BunitContext();
        var source = Items(20);
        var cut = RenderVirtualized(ctx, source);
        ScrollTo(ctx, cut, 0);
        RenderedIds(cut).Should().HaveCount(16);

        cut.Render(ps => ps.Add(p => p.Filter, m => m.Id == "m3"));

        RenderedIds(cut).Should().Equal("m3");
    }

    [Fact]
    public void ParentRerender_WithSameSourceAndFilter_DoesNotReadTheSourceAgain()
    {
        // The window is read through Filter, so its calls count the reads of the source.
        using var ctx = new BunitContext();
        var source = Items(1000);
        var reads = 0;
        Predicate<CardModel> counting = _ => { reads++; return true; };
        var cut = RenderVirtualized(ctx, source, filter: counting);
        ScrollTo(ctx, cut, 0);
        var before = reads;

        cut.Render(ps => ps.Add(p => p.ItemSource, source).Add(p => p.Filter, counting));
        cut.Render(ps => ps.Add(p => p.ItemSource, source).Add(p => p.Filter, counting));

        reads.Should().Be(before, "nothing the window depends on changed");
        RenderedIds(cut).Should().Equal(source.Take(WindowSize).Select(m => m.Id));
    }

    [Fact]
    public void ItemSourceReplacedByAnotherCollection_ShowsTheNewCollection()
    {
        using var ctx = new BunitContext();
        var a = new ObservableCollection<CardModel>();
        var b = new ObservableCollection<CardModel>();
        for (var i = 0; i < 20; i++) { a.Add(new CardModel($"a{i}", "a")); b.Add(new CardModel($"b{i}", "b")); }
        var cut = RenderVirtualized(ctx, a);
        ScrollTo(ctx, cut, 0);

        cut.Render(ps => ps.Add(p => p.ItemSource, b));

        RenderedIds(cut).Should().Equal(b.Take(WindowSize).Select(m => m.Id));
    }

    /// <summary>
    /// The owner's swap (2026-12-19): two set-index steps. The test makes them on the test thread, outside
    /// the renderer's dispatcher, so each step's notification renders before the next step, as it can when
    /// a read model changes on another thread. Between them the moved item is in the collection twice; a
    /// render there must not throw
    /// "more than one sibling has the same key", because in Blazor Server that kills the circuit and no
    /// later change could correct the screen.
    /// </summary>
    [Theory]
    [MemberData(nameof(ModesAndShapes))]
    public void SwapByTwoSetIndexSteps_WithKey_NeverThrows_AndShowsTheSwap(ObservableForEachMode mode, bool inpc)
    {
        using var ctx = new BunitContext();
        var source = Items(mode == ObservableForEachMode.All ? WindowSize : 1000);
        var cut = ctx.Render<ObservableForEach<CardModel>>(ps => ps
            .Add(p => p.ItemSource, source)
            .Add(p => p.Mode, mode)
            .Add(p => p.IsNotifyPropertyChangedEnabled, inpc)
            .Add(p => p.Key, m => m.Id)
            .Add(p => p.ChildContent, CardFragments.Plain));
        if (mode == ObservableForEachMode.Virtualized) ScrollTo(ctx, cut, 0);

        var (m2, m6) = (source[2], source[6]);
        source[2] = m6;   // m6 is now at 2 AND at 6: the render of this step sees a duplicate key
        source[6] = m2;

        ctx.Renderer.UnhandledException.IsCompleted.Should().BeFalse(
            ctx.Renderer.UnhandledException.IsCompleted ? ctx.Renderer.UnhandledException.Result.Message : "");
        cut.WaitForAssertion(() => RenderedIds(cut).Should().Equal(source.Take(WindowSize).Select(m => m.Id)));
        RenderedIds(cut)[2].Should().Be("m6");
        RenderedIds(cut)[6].Should().Be("m2");
    }

    [Fact]
    public void EmptyContent_ShownWhenSourceEmpties_ItemsBackWhenRefilled()
    {
        using var ctx = new BunitContext();
        var source = Items(30);
        RenderFragment empty = b => b.AddMarkupContent(0, "<p class=\"empty\">none</p>");
        var cut = RenderVirtualized(ctx, source, emptyContent: empty);

        source.Clear();
        cut.WaitForAssertion(() => cut.FindAll("p.empty").Should().HaveCount(1));
        RenderedIds(cut).Should().BeEmpty();

        source.Add(new CardModel("back", "back"));
        cut.WaitForAssertion(() => RenderedIds(cut).Should().Equal("back"));
        cut.FindAll("p.empty").Should().BeEmpty();
    }

    [Fact]
    public void Filter_IsHonoured_AndTotalCountsOnlyMatches()
    {
        using var ctx = new BunitContext();
        var source = Items(1000);
        var cut = RenderVirtualized(ctx, source, filter: m => int.Parse(m.Id[1..]) % 2 == 0);

        ScrollTo(ctx, cut, 0);
        RenderedIds(cut).Should().Equal(Enumerable.Range(0, WindowSize).Select(i => $"m{2 * i}"));

        // At the end of the list the window is the LAST 16 of 500 matches: m968..m998. Had the total been
        // the 1000 source items, Virtualize would have asked for matches 984..999 and got none.
        ScrollToEnd(ctx, cut);
        RenderedIds(cut).Should().Equal(Enumerable.Range(500 - WindowSize, WindowSize).Select(i => $"m{2 * i}"));
    }

    [Fact]
    public void SourceMutatedByAnotherThread_DuringManyRefreshes_NeverThrows()
    {
        // System.Collections.ObjectModel.ObservableCollection is NOT safe to read while another thread
        // writes: its indexer throws ArgumentOutOfRangeException when the list shrank after Count was read,
        // and an item slot may be read mid-shift. This is the hostile source the tolerant walk is for.
        using var ctx = new BunitContext();
        var source = new System.Collections.ObjectModel.ObservableCollection<CardModel>();
        for (var i = 0; i < 1000; i++) source.Add(new CardModel($"m{i}", $"message {i}"));

        RenderFragment<CardModel> nullTolerant = item => b =>
        {
            b.OpenElement(0, "div");
            b.AddAttribute(1, "class", "card");
            b.AddAttribute(2, "data-id", item?.Id);
            b.AddContent(3, item?.Id);
            b.CloseElement();
        };
        var cut = ctx.Render<ObservableForEach<CardModel>>(ps => ps
            .Add(p => p.ItemSource, source)
            .Add(p => p.Mode, ObservableForEachMode.Virtualized)
            .Add(p => p.IsNotifyPropertyChangedEnabled, false)
            .Add(p => p.Key, m => m?.Id)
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
                    switch (random.Next(6))
                    {
                        case 5:   // the owner's swap: two set-index steps
                            if (source.Count > 1)
                            {
                                int i = random.Next(source.Count), j = random.Next(source.Count);
                                var (x, y) = (source[i], source[j]);
                                source[i] = y;
                                source[j] = x;
                            }
                            break;
                        case 3:
                        case 4: if (source.Count > 0) source[random.Next(source.Count)] = new CardModel($"w{writerMutations}", "w"); break;
                        case 0: source.Insert(random.Next(source.Count + 1), new CardModel($"w{writerMutations}", "w")); break;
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
            ScrollTo(ctx, cut, random.Next(900));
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
        source.Add(new CardModel("last", "last"));
        ScrollTo(ctx, cut, 0);
        cut.WaitForAssertion(() => RenderedIds(cut).Should().Equal(source.Take(WindowSize).Select(m => m.Id)));
    }
}
