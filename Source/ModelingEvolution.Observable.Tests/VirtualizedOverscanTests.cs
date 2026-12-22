using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using ModelingEvolution.Observable.Blazor;

namespace ModelingEvolution.Observable.Tests;

/// <summary>
/// The OVERSCAN of our virtualized list is the caller's (venus 2026-12-22: three items beyond the viewport are far too few over a server
/// round trip: a fast scroll showed the whole list blank in the product): with <c>OverscanCount</c> N the drawn window is the viewport plus N
/// items on BOTH sides, clamped at the list's ends. Unset, it stays 3 (every test of <see cref="VirtualizedItemHeightsTests"/> pins that).
/// bUnit has no browser: the script's report is played by the list's JS-invokable callback, as in <see cref="VirtualizedItemHeightsTests"/>.
/// </summary>
public class VirtualizedOverscanTests
{
    private const string Module = "./_content/ModelingEvolution.Observable.Blazor/virtualization.js";
    private const float Viewport = 500f;
    private const int Overscan = 20;

    public sealed record Row(string Name, double Height) : IVirtualItem;

    private static List<Row> Rows(int count)
    {
        var rows = new List<Row>(count);
        for (var i = 0; i < count; i++) rows.Add(new Row($"r{i}", i % 5 == 4 ? 56 : 48));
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

    // The overscan is handed BY NAME: on a list without the parameter the render refuses it ("does not have a property matching the name").
    private static IRenderedComponent<ObservableForEach<Row>> Render(BunitContext ctx, IReadOnlyList<Row> rows, int overscan)
        => ctx.Render<ObservableForEach<Row>>(b =>
        {
            b.OpenComponent<ObservableForEach<Row>>(0);
            b.AddAttribute(1, nameof(ObservableForEach<Row>.ItemSource), rows);
            b.AddAttribute(2, nameof(ObservableForEach<Row>.Mode), ObservableForEachMode.Virtualized);
            b.AddAttribute(3, nameof(ObservableForEach<Row>.ChildContent), Fragment);
            b.AddAttribute(4, "OverscanCount", overscan);
            b.CloseComponent();
        });

    private static List<string> Ids(IRenderedComponent<ObservableForEach<Row>> cut)
        => cut.FindAll("div.card").Select(e => e.GetAttribute("data-id")!).ToList();

    /// <summary>Plays the script: the before-spacer is visible with the viewport's top at <paramref name="top"/> px from the list's top.</summary>
    private static void ScrollTo(BunitJSModuleInterop module, IRenderedComponent<ObservableForEach<Row>> cut, double top)
    {
        var reference = module.Invocations.Where(i => i.Identifier == "init").Last().Arguments[0]!;
        var interop = reference.GetType().GetProperty("Value")!.GetValue(reference)!;
        var callback = interop.GetType().GetMethod("OnSpacerBeforeVisible")!;
        var separation = cut.FindAll("div.card").Count * 48f;
        cut.InvokeAsync(() => callback.Invoke(interop, [(float)top, separation, Viewport])).GetAwaiter().GetResult();
    }

    [Fact]
    public void The_window_is_the_viewport_and_the_overscan_on_both_sides()
    {
        using var ctx = Context(out var module);
        var rows = Rows(1000);
        var cut = Render(ctx, rows, Overscan);

        var top = Before(rows, 500);
        ScrollTo(module, cut, top);

        var ids = Ids(cut);
        ids[0].Should().Be($"r{500 - Overscan}", "the item at the viewport's top, less the overscan asked");
        ids[^1].Should().Be($"r{IndexAt(rows, top + Viewport) + Overscan}", "the item at the viewport's bottom, plus the overscan asked");
    }

    [Fact]
    public void The_overscan_is_clamped_at_the_lists_ends()
    {
        using var ctx = Context(out var module);
        var rows = Rows(1000);
        var cut = Render(ctx, rows, Overscan);

        ScrollTo(module, cut, 0);
        var atTop = Ids(cut);
        atTop[0].Should().Be("r0", "nothing exists above the first item");
        atTop[^1].Should().Be($"r{IndexAt(rows, Viewport) + Overscan}", "below the viewport: the overscan asked");

        var bottom = Before(rows, rows.Count) - Viewport;
        ScrollTo(module, cut, bottom);
        var atEnd = Ids(cut);
        atEnd[0].Should().Be($"r{IndexAt(rows, bottom) - Overscan}", "above the viewport: the overscan asked");
        atEnd[^1].Should().Be("r999", "nothing exists below the last item");
    }
}
