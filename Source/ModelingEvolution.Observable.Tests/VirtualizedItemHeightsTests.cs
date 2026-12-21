using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using ModelingEvolution.Observable.Blazor;

namespace ModelingEvolution.Observable.Tests;

/// <summary>
/// OUR OWN virtualized list (the owner, 2026-12-21: "exactly this is the reason we wanted to have our own virtualization"): in
/// <see cref="ObservableForEachMode.Virtualized"/> over items that know their height (<see cref="IVirtualItem"/>), the items not drawn are laid
/// out by the EXACT sum of their heights (48 and 56 px here, the product stack's card and hidden-run line), the window follows the scroll position
/// exactly, <see cref="ObservableForEach{TItem}.ScrollToIndexAsync"/> brings an item into the page at its exact offset, and the sums are computed
/// again after ANY change (an add, a delete, a group folding: the owner). bUnit has no browser: these tests play the script's part by calling the
/// list's JS-invokable callbacks, as <see cref="ObservableForEachVirtualizedTests"/> does for the framework's component.
/// </summary>
public class VirtualizedItemHeightsTests
{
    private const string Module = "./_content/ModelingEvolution.Observable.Blazor/virtualization.js";
    private const float Viewport = 500f;
    private const int Overscan = 3;

    public sealed record Row(string Name, double Height) : IVirtualItem;

    private static Row Card(int i) => new($"r{i}", i % 5 == 4 ? 56 : 48);

    private static List<Row> Rows(int count)
    {
        var rows = new List<Row>(count);
        for (var i = 0; i < count; i++) rows.Add(Card(i));
        return rows;
    }

    private static double Before(IReadOnlyList<Row> rows, int index)
    {
        var sum = 0d;
        for (var i = 0; i < index; i++) sum += rows[i].Height;
        return sum;
    }

    private static int IndexAt(IReadOnlyList<Row> rows, double offset)
    {
        var sum = 0d;
        for (var i = 0; i < rows.Count; i++)
        {
            sum += rows[i].Height;
            if (sum > offset) return i;
        }
        return rows.Count - 1;
    }

    private static readonly RenderFragment<Row> Fragment = row => b =>
    {
        b.OpenElement(0, "div");
        b.AddAttribute(1, "class", "card");
        b.AddAttribute(2, "data-id", row.Name);
        b.CloseElement();
    };

    private static BunitContext Context(out BunitJSModuleInterop module)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        module = ctx.JSInterop.SetupModule(Module);
        module.Mode = JSRuntimeMode.Loose;
        return ctx;
    }

    private static IRenderedComponent<ObservableForEach<Row>> Render(BunitContext ctx, IReadOnlyList<Row> rows)
        => ctx.Render<ObservableForEach<Row>>(ps => ps
            .Add(p => p.ItemSource, rows)
            .Add(p => p.Mode, ObservableForEachMode.Virtualized)
            .Add(p => p.ChildContent, Fragment));

    private static List<string> Ids(IRenderedComponent<ObservableForEach<Row>> cut)
        => cut.FindAll("div.card").Select(e => e.GetAttribute("data-id")!).ToList();

    private static double SpacerHeight(IRenderedComponent<ObservableForEach<Row>> cut, int which)
    {
        var style = cut.FindAll("[aria-hidden=true]")[which].GetAttribute("style")!;
        var start = style.IndexOf("height:", StringComparison.Ordinal) + "height:".Length;
        var end = style.IndexOf("px", start, StringComparison.Ordinal);
        return double.Parse(style[start..end].Trim(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Plays the script: the before-spacer is visible with the viewport's top at <paramref name="top"/> px from the list's top.
    /// Our list's callbacks when its script was initialised; on the framework's component (the red), its own.</summary>
    private static void ScrollTo(BunitContext ctx, BunitJSModuleInterop module, IRenderedComponent<ObservableForEach<Row>> cut, double top)
    {
        object reference;
        var ours = module.Invocations.Where(i => i.Identifier == "init").ToList();
        if (ours.Count > 0) reference = ours[^1].Arguments[0]!;
        else reference = ctx.JSInterop.Invocations["Blazor._internal.Virtualize.init"].Last().Arguments[0]!;
        var interop = reference.GetType().GetProperty("Value")!.GetValue(reference)!;
        var callback = interop.GetType().GetMethod("OnSpacerBeforeVisible")!;
        var separation = cut.FindAll("div.card").Count * 48f;
        cut.InvokeAsync(() => callback.Invoke(interop, [(float)top, separation, Viewport])).GetAwaiter().GetResult();
    }

    [Fact]
    public void The_spacers_are_the_exact_sums_of_the_heights_before_and_after_the_window()
    {
        using var ctx = Context(out var module);
        var rows = Rows(1000);
        var cut = Render(ctx, rows);

        ScrollTo(ctx, module, cut, Before(rows, 500));

        var ids = Ids(cut);
        var first = int.Parse(ids[0][1..]);
        var last = int.Parse(ids[^1][1..]);
        SpacerHeight(cut, 0).Should().Be(Before(rows, first), "the items above the window: the exact sum of their heights (48 and 56 px)");
        SpacerHeight(cut, 1).Should().Be(Before(rows, rows.Count) - Before(rows, last + 1), "the items below the window: the exact sum of theirs");
    }

    [Fact]
    public void The_window_is_the_items_at_the_scroll_position()
    {
        using var ctx = Context(out var module);
        var rows = Rows(1000);
        var cut = Render(ctx, rows);

        var top = Before(rows, 500);
        ScrollTo(ctx, module, cut, top);

        var ids = Ids(cut);
        ids[0].Should().Be($"r{500 - Overscan}", "the item at the viewport's top, less the overscan");
        ids[^1].Should().Be($"r{IndexAt(rows, top + Viewport) + Overscan}", "the item at the viewport's bottom, plus the overscan");
    }

    [Fact]
    public async Task ScrollToIndexAsync_draws_the_item_and_scrolls_to_its_exact_offset()
    {
        using var ctx = Context(out var module);
        var rows = Rows(1000);
        var cut = Render(ctx, rows);

        await cut.InvokeAsync(() => cut.Instance.ScrollToIndexAsync(800, ScrollAlign.Nearest));

        Ids(cut).Should().Contain("r800", "when the call returns the item is in the page");
        var scroll = module.Invocations.Where(i => i.Identifier == "scrollToOffset").Should().ContainSingle().Subject;
        ((double)scroll.Arguments[1]!).Should().Be(Before(rows, 800), "the exact offset: the sum of the heights before the item");
        ((double)scroll.Arguments[2]!).Should().Be(rows[800].Height);
    }

    /// <summary>Calls ScrollToIndexAsync during a render batch, as a page does when two presses land before the list has drawn (in Blazor Server
    /// the after-render waits for the browser's acknowledgement of the batch, so a second call can come before it). bUnit renders synchronously
    /// outside a batch, so the calls are made from a child's parameter set, which runs INSIDE the host's render batch: the list's own render is
    /// then queued, and its after-render comes once, after both calls.</summary>
    private sealed class DuringABatch : ComponentBase
    {
        [Parameter] public IReadOnlyList<Row> Rows { get; set; } = [];
        [Parameter] public int[] Asks { get; set; } = [];
        [Parameter] public bool RemoveList { get; set; }

        public ObservableForEach<Row>? List;
        public readonly List<Task> Calls = [];

        private sealed class Trigger : ComponentBase
        {
            [Parameter] public Action Fire { get; set; } = () => { };
            protected override void OnParametersSet() => Fire();
        }

        private void Fire()
        {
            if (List is null) return;
            for (var i = 0; i < Asks.Length; i++) Calls.Add(List.ScrollToIndexAsync(Asks[i], ScrollAlign.Nearest));
        }

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder b)
        {
            b.OpenComponent<Trigger>(0);
            b.AddAttribute(1, nameof(Trigger.Fire), (Action)Fire);
            b.CloseComponent();
            if (RemoveList) return;
            b.OpenComponent<ObservableForEach<Row>>(2);
            b.AddAttribute(3, nameof(ObservableForEach<Row>.ItemSource), Rows);
            b.AddAttribute(4, nameof(ObservableForEach<Row>.Mode), ObservableForEachMode.Virtualized);
            b.AddAttribute(5, nameof(ObservableForEach<Row>.ChildContent), Fragment);
            b.AddComponentReferenceCapture(6, r => List = (ObservableForEach<Row>)r);
            b.CloseComponent();
        }
    }

    /// <summary>THE LAST ASKED WINS (the lead of leads, 2026-12-21): a second call before the first one's render COMPLETES the first one's task
    /// (it neither hangs nor throws) and only the last index is scrolled to.</summary>
    [Fact]
    public void A_second_scroll_call_before_the_render_completes_the_first_and_only_the_last_is_scrolled_to()
    {
        using var ctx = Context(out var module);
        var rows = Rows(1000);
        var host = ctx.Render<DuringABatch>(ps => ps.Add(p => p.Rows, rows));

        host.Render(ps => ps.Add(p => p.Rows, rows).Add(p => p.Asks, new[] { 100, 800 }));

        host.WaitForAssertion(() =>
        {
            host.Instance.Calls.Should().HaveCount(2);
            host.Instance.Calls.Should().OnlyContain(t => t.IsCompletedSuccessfully, "the first is completed by the second, the second by the render");
        }, TimeSpan.FromSeconds(5));
        var scrolls = module.Invocations.Where(i => i.Identifier == "scrollToOffset").ToList();
        scrolls.Should().ContainSingle("only the last asked is scrolled to");
        ((double)scrolls[0].Arguments[1]!).Should().Be(Before(rows, 800));
    }

    /// <summary>A dispose while a call waits for its render COMPLETES that call (the lead of leads: no caller sees an exception from a disposed
    /// call): the task completes successfully, nothing throws, nothing is scrolled.</summary>
    [Fact]
    public void A_dispose_while_a_scroll_call_waits_completes_it_quietly_and_scrolls_nothing()
    {
        using var ctx = Context(out var module);
        var rows = Rows(1000);
        var host = ctx.Render<DuringABatch>(ps => ps.Add(p => p.Rows, rows));

        // In ONE render: the call is made (its list render queued), then the list leaves the page and is disposed before that render.
        host.Render(ps => ps.Add(p => p.Rows, rows).Add(p => p.Asks, new[] { 800 }).Add(p => p.RemoveList, true));

        host.WaitForAssertion(() => host.Instance.Calls.Should().ContainSingle().Which.IsCompleted.Should().BeTrue(), TimeSpan.FromSeconds(5));
        host.Instance.Calls[0].IsCompletedSuccessfully.Should().BeTrue("a disposed call returns quietly, not cancelled, not faulted");
        module.Invocations.Where(i => i.Identifier == "scrollToOffset").Should().BeEmpty("nothing is scrolled after a dispose");
    }

    /// <summary>A call made AFTER the list was disposed returns (a disposed component queues no render, so a call that waited for one would never
    /// return): it completes successfully, throws nothing, scrolls nothing.</summary>
    [Fact]
    public async Task A_scroll_call_after_the_dispose_returns_at_once_and_scrolls_nothing()
    {
        using var ctx = Context(out var module);
        var rows = Rows(1000);
        var cut = Render(ctx, rows);
        var forEach = cut.Instance;
        await ctx.DisposeComponentsAsync();

        Task call = Task.CompletedTask;
        await ctx.Renderer.Dispatcher.InvokeAsync(() => { call = forEach.ScrollToIndexAsync(800); });

        (await Task.WhenAny(call, Task.Delay(TimeSpan.FromSeconds(5)))).Should().BeSameAs(call, "the call returns: it does not wait for a render");
        call.IsCompletedSuccessfully.Should().BeTrue("a call after the dispose returns quietly");
        module.Invocations.Where(i => i.Identifier == "scrollToOffset").Should().BeEmpty("nothing is scrolled after a dispose");
    }

    [Fact]
    public void A_change_between_renders_computes_the_sums_again()
    {
        using var ctx = Context(out var module);
        var rows = new ObservableCollection<Row>();
        for (var i = 0; i < 1000; i++) rows.Add(Card(i));
        var cut = Render(ctx, rows);
        ScrollTo(ctx, module, cut, Before(rows, 500));

        rows.Insert(10, new Row("added", 56));   // from the test thread, as a writer does

        cut.WaitForAssertion(() =>
        {
            var first = rows.IndexOf(rows.First(r => r.Name == Ids(cut)[0]));
            SpacerHeight(cut, 0).Should().Be(Before(rows, first), "an add moves every item below it by its height: the sum is computed again");
        });
    }

    [Fact]
    public void A_group_folding_computes_the_sums_again()
    {
        using var ctx = Context(out var module);
        var rows = Rows(1000);
        var cut = Render(ctx, rows);

        // A group of 20 cards folds into one hidden-run line (56 px): the product replaces its rows whole.
        var folded = new List<Row>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            if (i == 100) folded.Add(new Row("hidden-run", 56));
            if (i >= 100 && i < 120) continue;
            folded.Add(rows[i]);
        }
        cut.Render(ps => ps.Add(p => p.ItemSource, folded));
        ScrollTo(ctx, module, cut, Before(folded, 500));

        var ids = Ids(cut);
        var first = folded.FindIndex(r => r.Name == ids[0]);
        var last = folded.FindIndex(r => r.Name == ids[^1]);
        SpacerHeight(cut, 0).Should().Be(Before(folded, first));
        SpacerHeight(cut, 1).Should().Be(Before(folded, folded.Count) - Before(folded, last + 1));
    }
}
