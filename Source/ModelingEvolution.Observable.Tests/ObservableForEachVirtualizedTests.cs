using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using ModelingEvolution.Observable.Blazor;

namespace ModelingEvolution.Observable.Tests;

/// <summary>
/// <see cref="ObservableForEach{TItem}"/> with <c>Mode = Virtualized</c>.
///
/// Since our own virtualized list (2026-12-21) the mode is <see cref="Blazor.Virtualization.VirtualizedList{TItem}"/> over items that know
/// their height (the cards are 50 px). bUnit has no browser, so there is no scroll and no IntersectionObserver: the first render draws
/// MaxItemCount (100) + 2 x overscan items; after that these tests play the script's part by calling the list's JS-invokable callbacks
/// (<c>OnSpacerBeforeVisible</c> / <c>OnSpacerAfterVisible</c>) with a viewport of 500 px.
/// </summary>
public class ObservableForEachVirtualizedTests
{
    private const float ItemHeight = 50f;          // CardModel.Height
    private const float ViewportHeight = 500f;     // ten items
    private const int OverscanCount = 3;           // the list's overscan
    private const string Module = "./_content/ModelingEvolution.Observable.Blazor/virtualization.js";

    // The list's script module of each context (set up once: a second SetupModule would be another handler with no calls recorded).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BunitContext, BunitJSModuleInterop> Modules = new();

    // A context whose JS runtime answers the list's script module (loose: every call is recorded, none answers anything).
    internal static BunitContext NewContext()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var module = ctx.JSInterop.SetupModule(Module);
        module.Mode = JSRuntimeMode.Loose;
        Modules.Add(ctx, module);
        return ctx;
    }
    internal const int WindowSize = (int)(ViewportHeight / ItemHeight) + 2 * OverscanCount; // 16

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

    internal static List<string> RenderedIds<TItem>(IRenderedComponent<ObservableForEach<TItem>> cut)
        => cut.FindAll("div.card").Select(e => e.GetAttribute("data-id")!).ToList();

    /// <summary>
    /// Plays the browser: the before-spacer is visible with <paramref name="itemsScrolledPast"/> items
    /// above the viewport (0 = top of the list).
    /// </summary>
    internal static void ScrollTo<TItem>(BunitContext ctx, IRenderedComponent<ObservableForEach<TItem>> cut, int itemsScrolledPast)
        => Callback(ctx, cut, "OnSpacerBeforeVisible", (itemsScrolledPast + OverscanCount) * ItemHeight);

    /// <summary>Plays the browser: the after-spacer is visible, i.e. the viewport is at the end of the list.</summary>
    private static void ScrollToEnd<TItem>(BunitContext ctx, IRenderedComponent<ObservableForEach<TItem>> cut)
        => Callback(ctx, cut, "OnSpacerAfterVisible", 0f);

    private static void Callback<TItem>(BunitContext ctx, IRenderedComponent<ObservableForEach<TItem>> cut, string name, float spacerSize)
    {
        // The argument the list passed to its module's init is a DotNetObjectReference<VirtualizedListJsInterop> (internal type), the object
        // its script calls back.
        var module = Modules.TryGetValue(ctx, out var m) ? m : throw new InvalidOperationException("make the context with NewContext()");
        var reference = module.Invocations.Where(i => i.Identifier == "init").Last().Arguments[0]!;
        var interop = reference.GetType().GetProperty("Value")!.GetValue(reference)!;
        var callback = interop.GetType().GetMethod(name)!;
        // spacerSeparation is passed as the script passes it; the list does not use it (it knows every item's height).
        var separation = cut.FindAll("div.card").Count * ItemHeight;
        cut.InvokeAsync(() => callback.Invoke(interop, [spacerSize, separation, ViewportHeight])).GetAwaiter().GetResult();
    }

    [Fact]
    public void ThousandItems_RendersOnlyTheWindowAroundTheViewport()
    {
        using var ctx = NewContext();
        var source = Items(1000);

        var cut = RenderVirtualized(ctx, source);
        // Before the script reports a viewport the list draws MaxItemCount (100) + 2 x overscan.
        RenderedIds(cut).Should().HaveCount(100 + 2 * OverscanCount);

        ScrollTo(ctx, cut, 0);
        RenderedIds(cut).Should().Equal(source.Take(WindowSize).Select(m => m.Name));

        ScrollTo(ctx, cut, 500);
        RenderedIds(cut).Should().Equal(source.Skip(500).Take(WindowSize).Select(m => m.Name));
    }

    [Fact]
    public void ItemPropertyChanged_RedrawsOnlyThatItem()
    {
        // bUnit's RenderCount also counts the renders of a component's descendants, so it cannot tell
        // "this item was redrawn" from "the list was redrawn". Each card writes its own render count instead.
        using var ctx = NewContext();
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
            builder.AddAttribute(2, "data-id", Model.Name);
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
        using var ctx = NewContext();
        var source = Items(1000);
        var cut = RenderVirtualized(ctx, source, inpc, key: keyed ? m => m.Name : null);
        ScrollTo(ctx, cut, 0);

        // The test thread is not the renderer's: the source changes on another thread, as a read model does.
        void Expect() => cut.WaitForAssertion(() =>
            RenderedIds(cut).Should().Equal(source.Take(WindowSize).Select(m => m.Name)));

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
        using var ctx = NewContext();
        var source = Items(mode == ObservableForEachMode.All ? WindowSize : 1000);
        var cut = ctx.Render<ObservableForEach<CardModel>>(ps => ps
            .Add(p => p.ItemSource, source)
            .Add(p => p.Mode, mode)
            .Add(p => p.IsNotifyPropertyChangedEnabled, inpc)
            .Add(p => p.Key, m => m.Name)
            .Add(p => p.ChildContent, CardFragments.Plain));
        if (mode == ObservableForEachMode.Virtualized) ScrollTo(ctx, cut, 0);

        var before = cut.FindAll("div.card").ToDictionary(e => e.GetAttribute("data-id")!, e => e.GetAttribute("data-instance")!);

        source[4] = new CardModel("r4", "replaced");

        cut.WaitForAssertion(() => RenderedIds(cut)[4].Should().Be("r4"));
        RenderedIds(cut).Should().Equal(source.Take(WindowSize).Select(m => m.Name));
        var after = cut.FindAll("div.card").ToDictionary(e => e.GetAttribute("data-id")!, e => e.GetAttribute("data-instance")!);
        before.Keys.Where(id => id != "m4").Should().OnlyContain(id => after[id] == before[id],
            "a keyed row that was not replaced keeps its component instance");
    }

    [Fact]
    public void ItemSourceReplacedByAnotherCollection_ShowsTheNewCollection()
    {
        using var ctx = NewContext();
        var a = new ObservableCollection<CardModel>();
        var b = new ObservableCollection<CardModel>();
        for (var i = 0; i < 20; i++) { a.Add(new CardModel($"a{i}", "a")); b.Add(new CardModel($"b{i}", "b")); }
        var cut = RenderVirtualized(ctx, a);
        ScrollTo(ctx, cut, 0);

        cut.Render(ps => ps.Add(p => p.ItemSource, b));

        RenderedIds(cut).Should().Equal(b.Take(WindowSize).Select(m => m.Name));
    }

    /// <summary>
    /// Fail fast, as in the All mode (owner 2026-12-19: "throw as before - fail fast"): two items with one
    /// key in the window throw Blazor's duplicate-key InvalidOperationException.
    /// </summary>
    [Theory]
    [MemberData(nameof(Branches))]
    public void DuplicateKeys_InTheWindow_Throw(bool inpc)
    {
        using var ctx = NewContext();
        var source = new ObservableCollection<CardModel> { new("dup", "a"), new("dup", "b") };

        // Measured: the window's FIRST fill (into the list's empty item region) renders "dup,dup" without an
        // exception: Blazor checks sibling keys when it diffs against earlier rows, and there are none.
        // The next render of the window throws.
        var cut = RenderVirtualized(ctx, source, inpc, key: m => m.Name);
        RenderedIds(cut).Should().Equal("dup", "dup");
        var act = () =>
        {
            cut.Render(ps => ps.Add(p => p.ItemSource, source));   // the next render of the window (a parent render)
            if (ctx.Renderer.UnhandledException.IsCompleted) throw ctx.Renderer.UnhandledException.Result;
        };

        act.Should().Throw<InvalidOperationException>().WithMessage("*more than one sibling*same key*'dup'*");
    }

    public static TheoryData<bool> Branches => new() { true, false };

    /// <summary>Virtualized mode takes no Filter (a filtered walk would need a copy of the items; the owner 2026-12-19: no snapshot copies):
    /// it says so and what to do, instead of drawing a wrong list.</summary>
    [Fact]
    public void A_filter_in_virtualized_mode_is_refused_with_what_to_do()
    {
        using var ctx = NewContext();
        var act = () => RenderVirtualized(ctx, Items(10), filter: m => m.Name == "m3");
        act.Should().Throw<NotSupportedException>().WithMessage("*takes no Filter*give it the filtered list*");
    }

    public sealed record Plain(string Name);

    /// <summary>Virtualized mode lays out by the items' heights: an item type that does not know its height is refused at the first render.</summary>
    [Fact]
    public void An_item_type_that_does_not_know_its_height_is_refused()
    {
        using var ctx = NewContext();
        var act = () => ctx.Render<ObservableForEach<Plain>>(ps => ps
            .Add(p => p.ItemSource, new List<Plain> { new("a") })
            .Add(p => p.Mode, ObservableForEachMode.Virtualized)
            .Add(p => p.ChildContent, _ => _ => { }));
        act.Should().Throw<NotSupportedException>().WithMessage("*cannot place an item whose height it does not know*Plain is not an IVirtualItem*");
    }

    [Fact]
    public void EmptyContent_ShownWhenSourceEmpties_ItemsBackWhenRefilled()
    {
        using var ctx = NewContext();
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

}
