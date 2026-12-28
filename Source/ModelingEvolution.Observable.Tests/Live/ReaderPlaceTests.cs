using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using ModelingEvolution.Observable.Blazor;

namespace ModelingEvolution.Observable.Tests.Live;

public class ReaderPlaceTests
{
    private static void Script(BunitContext context)
    {
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var script = context.JSInterop.SetupModule("./_content/ModelingEvolution.Observable.Blazor/live/list.js");
        script.Mode = JSRuntimeMode.Loose;
    }

    private static IRenderedComponent<LiveList<int, Item, ItemView>> Render(BunitContext context, LiveWindow<int, Item, ItemView> live)
    {
        RenderFragment<ItemView> template = item => builder =>
        {
            builder.OpenElement(0, "p");
            builder.AddContent(1, $"{item.Id} {item.Group}");
            builder.CloseElement();
        };
        return context.Render<LiveList<int, Item, ItemView>>(parameters => parameters
            .Add(p => p.Window, live).Add(p => p.ChildContent, template));
    }

    [Fact]
    public async Task TheReaderSeesTheLoadedPageAndAnEditInPlace()
    {
        await using var context = new BunitContext();
        Script(context);
        var table = new ItemTable(Enumerable.Range(1, 10).Select(i => new Item(i, "a", i, i)).ToArray());
        var live = new LiveWindow<int, Item, ItemView>(table.Feed, _ => new(), 2);
        var page = Render(context, live);
        string[] Rows() => page.FindAll("p").Select(element => element.TextContent.Trim()).ToArray();

        await page.InvokeAsync(() => live.ShowEndAsync(new ItemPages(table)));
        page.WaitForAssertion(() => Rows().Should().Equal("7 a", "8 a", "9 a", "10 a"), TimeSpan.FromSeconds(10));
        page.Instance.PrefetchDistance.Should().Be(2000);
        await page.InvokeAsync(() => live.ReaderMovedAsync(new(7, 8, false)));
        table.Store(new Item(7, "edited", 7, 11).Change);
        page.WaitForAssertion(() => Rows().Should().Equal("5 a", "6 a", "7 edited", "8 a", "9 a", "10 a"), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task AnErrorReplacesTheRows_AndClosingTheListEndsTheWindow()
    {
        var table = new ItemTable(new Item(1, "a", 1, 1));
        var live = new LiveWindow<int, Item, ItemView>(table.Feed, _ => new()
        {
            BeforeApply = item => { if (item.Rank < 0) throw new IOException("lost the update"); }
        }, 2);
        await using (var context = new BunitContext())
        {
            Script(context);
            var page = Render(context, live);
            await page.InvokeAsync(() => live.ShowEndAsync(new ItemPages(table)));
            table.Store(new Item(1, "b", -1, 2).Change);
            page.WaitForAssertion(() =>
            {
                page.Find("[role=alert]").TextContent.Should().Be("lost the update");
                page.FindAll("p").Should().BeEmpty();
            }, TimeSpan.FromSeconds(10));
        }
        await FluentActions.Awaiting(() => live.ShowEndAsync(new ItemPages(table))).Should().ThrowAsync<ObjectDisposedException>();
    }
}
