using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using ModelingEvolution.Observable.Blazor;

namespace ModelingEvolution.Observable.Tests.Live;

/// <summary>A page binds the rows as it binds any view-model: <c>Observable</c> for the view, <c>ObservableForEach</c> for the rows.</summary>
public class ObservableLiveRowsTests
{
    [Fact]
    public async Task ThePageFollowsTheRows_AndShowsTheErrorInTheirPlace()
    {
        using var ctx = new BunitContext();
        var table = new ItemTable(new(1, "a", 1, 0), new(2, "a", 2, 1));
        using var live = new LiveRows<int, Item, ItemView>(table.Feed, _ => new ItemView
        {
            BeforeApply = row => { if (row.Rank < 0) throw new InvalidOperationException("not in step"); }
        });
        RenderFragment<ItemView> row = item => b => b.AddContent(0, $"{item.Id}:{item.Rank} ");
        RenderFragment<LiveRows<int, Item, ItemView>> view = rows => b =>
        {
            if (rows.Error is { } error)
            {
                b.AddContent(0, error.Message);
                return;
            }
            b.OpenComponent<ObservableForEach<ItemView>>(1);
            b.AddAttribute(2, "ItemSource", rows.Rows);
            b.AddAttribute(3, "IsNotifyPropertyChangedEnabled", true);
            b.AddAttribute(4, "ChildContent", row);
            b.CloseComponent();
        };
        var cut = ctx.Render<Observable<LiveRows<int, Item, ItemView>>>(ps => ps.Add(p => p.Source, live).Add(p => p.ChildContent, view));
        string Text() => string.Join(' ', cut.Markup.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        await cut.InvokeAsync(() => live.ShowAsync(new ItemQuery("a", table)));
        cut.WaitForAssertion(() => Text().Should().Be("1:1 2:2"), TimeSpan.FromSeconds(10));

        table.Store(new Item(1, "a", 9, 2).Change, new Item(3, "a", 3, 3).Change);
        cut.WaitForAssertion(() => Text().Should().Be("2:2 3:3 1:9"), TimeSpan.FromSeconds(10));

        table.Store(new Item(2, "a", -1, 4).Change);
        cut.WaitForAssertion(() => Text().Should().Be("not in step"), TimeSpan.FromSeconds(10));
    }
}
