using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using ModelingEvolution.Observable.Blazor;

namespace ModelingEvolution.Observable.Tests;

/// <summary>An item type that declares <c>Id</c> through an interface.</summary>
public interface IIdentifiedCard
{
    string Id { get; }
}

/// <summary>A card with a public <c>Id</c>: ObservableForEach keys its rows by it without a <c>Key</c>.</summary>
public class IdCard(string name, string text) : CardModel(name, text), IIdentifiedCard
{
    public string Id => Name;
}

/// <summary>Hides the inherited <c>Id</c> with <c>new</c> and another type.</summary>
public sealed class RenumberedCard(string name, string text, int id) : IdCard(name, text)
{
    public new int Id { get; } = id;
}

/// <summary>A value-type identity, as a record struct id of a read model is.</summary>
public readonly record struct CardNumber(int Value);

public sealed class NumberedCard(string name, string text, CardNumber id) : CardModel(name, text)
{
    public CardNumber Id { get; } = id;
}

/// <summary>
/// Identity by convention (owner 2026-12-19: "I'd use duck-typing - "Id""): with no <c>Key</c>, the rows
/// of a list whose item type has a public <c>Id</c> are keyed by it. Item types without <c>Id</c> are
/// pinned unkeyed by <see cref="ObservableForEachKeyTests"/> (its <see cref="CardModel"/> has no <c>Id</c>).
/// </summary>
[Collection(nameof(CardCounters))]
public class ObservableForEachIdTests
{
    public static TheoryData<bool> Branches => ObservableForEachKeyTests.Branches;

    private static IRenderedComponent<ObservableForEach<TItem>> RenderList<TItem>(
        BunitContext ctx,
        IReadOnlyList<TItem> source,
        bool inpc,
        ObservableForEachMode mode = ObservableForEachMode.All,
        Func<TItem, object?>? key = null,
        RenderFragment<TItem>? childContent = null)
        => ctx.Render<ObservableForEach<TItem>>(ps =>
        {
            ps.Add(p => p.ItemSource, source)
              .Add(p => p.Mode, mode)
              .Add(p => p.IsNotifyPropertyChangedEnabled, inpc)
              .Add(p => p.ChildContent, childContent ?? CardFragments.PlainOf<TItem>());
            if (key is not null) ps.Add(p => p.Key, key);
        });

    /// <summary>Card name -&gt; the Card component instance currently rendering it.</summary>
    private static Dictionary<string, string> InstanceByName<TItem>(IRenderedComponent<ObservableForEach<TItem>> cut)
        => cut.FindAll("div.card").ToDictionary(e => e.GetAttribute("data-id")!, e => e.GetAttribute("data-instance")!);

    private static List<string> Names<TItem>(IRenderedComponent<ObservableForEach<TItem>> cut)
        => cut.FindAll("div.card").Select(e => e.GetAttribute("data-id")!).ToList();

    private static ObservableCollection<TItem> Cards<TItem>(int count, Func<int, TItem> card)
    {
        var c = new ObservableCollection<TItem>();
        for (var i = 0; i < count; i++) c.Add(card(i));
        return c;
    }

    /// <summary>Inserts <paramref name="inserted"/> at 2 and asserts every earlier row kept its component instance.</summary>
    private static void InsertInMiddle_KeepsInstances<TItem>(IRenderedComponent<ObservableForEach<TItem>> cut,
        ObservableCollection<TItem> source, TItem inserted, string insertedName)
    {
        var before = InstanceByName(cut);
        cut.InvokeAsync(() => source.Insert(2, inserted)).GetAwaiter().GetResult();

        cut.WaitForAssertion(() => Names(cut).Should().HaveCount(before.Count + 1));
        Names(cut)[2].Should().Be(insertedName);
        var after = InstanceByName(cut);
        foreach (var name in before.Keys)
            after[name].Should().Be(before[name], $"{name} was only shifted by the insert");
    }

    // (a) an item type with Id and no Key: rows are keyed, in both modes

    [Theory]
    [MemberData(nameof(Branches))]
    public void ItemWithId_NoKey_InsertInMiddle_KeepsInstances(bool inpc)
    {
        using var ctx = new BunitContext();
        var source = Cards(5, i => new IdCard($"m{i}", $"message {i}"));
        var cut = RenderList(ctx, source, inpc);

        InsertInMiddle_KeepsInstances(cut, source, new IdCard("mX", "inserted"), "mX");
    }

    [Theory]
    [MemberData(nameof(Branches))]
    public void ItemWithId_NoKey_Virtualized_InsertInMiddle_KeepsInstances(bool inpc)
    {
        // bUnit's first render reports a huge viewport, so all 20 rows are in the window.
        using var ctx = new BunitContext();
        var source = Cards(20, i => new IdCard($"m{i}", $"message {i}"));
        var cut = RenderList(ctx, source, inpc, ObservableForEachMode.Virtualized);

        InsertInMiddle_KeepsInstances(cut, source, new IdCard("mX", "inserted"), "mX");
    }

    // (c) an explicit Key wins over Id

    [Theory]
    [MemberData(nameof(Branches))]
    public void ExplicitKey_WinsOverId(bool inpc)
    {
        // Both Ids are "dup": keyed by Id this throws; keyed by the explicit (unique) Key it renders.
        using var ctx = new BunitContext();
        var source = new ObservableCollection<IdCard> { new("dup", "a"), new("dup", "b") };

        var cut = RenderList(ctx, source, inpc, key: m => m.Text);

        Names(cut).Should().Equal("dup", "dup");
    }

    // (d) two items with the same Id: fail fast, as a duplicate Key does

    [Theory]
    [MemberData(nameof(Branches))]
    public void DuplicateId_NoKey_Throws(bool inpc)
    {
        using var ctx = new BunitContext();
        var source = new ObservableCollection<IdCard> { new("dup", "a"), new("dup", "b") };

        var act = () => RenderList(ctx, source, inpc);

        act.Should().Throw<InvalidOperationException>().WithMessage("*more than one sibling*same key*'dup'*");
    }

    [Theory]
    [MemberData(nameof(Branches))]
    public void DuplicateId_NoKey_Virtualized_ThrowsOnTheWindowsNextRender(bool inpc)
    {
        // As ObservableForEachVirtualizedTests.DuplicateKeys_InTheWindow_Throw pins: the first fill of the
        // window does not throw, the next render of the window does.
        using var ctx = new BunitContext();
        var source = new ObservableCollection<IdCard> { new("dup", "a"), new("dup", "b") };
        var cut = RenderList(ctx, source, inpc, ObservableForEachMode.Virtualized);
        Names(cut).Should().Equal("dup", "dup");

        var act = () =>
        {
            cut.InvokeAsync(() => source.Add(new IdCard("next", "c"))).GetAwaiter().GetResult();
            cut.WaitForState(() => ctx.Renderer.UnhandledException.IsCompleted);   // rethrows the render's exception
            throw ctx.Renderer.UnhandledException.Result;
        };

        act.Should().Throw<InvalidOperationException>().WithMessage("*more than one sibling*same key*'dup'*");
    }

    // (e) a null Id leaves that row unkeyed, as a null Key result does

    [Theory]
    [MemberData(nameof(Branches))]
    public void NullId_RowIsUnkeyed(bool inpc)
    {
        // Two null Ids would be a duplicate key if null were a key.
        using var ctx = new BunitContext();
        var source = new ObservableCollection<IdCard> { new(null!, "a"), new("m1", "b"), new(null!, "c") };

        var cut = RenderList(ctx, source, inpc);

        cut.FindAll("div.card").Select(e => e.TextContent).Should().Equal("a", "b", "c");
    }

    [Fact]
    public void NullItem_InAListOfAnIdType_RendersWithoutAnException()
    {
        // The tolerant index walk can hand a row a null item while another thread shifts the source
        // (ObservableForEachVirtualizedTests.SourceMutatedByAnotherThread_... renders such rows).
        using var ctx = new BunitContext();
        var source = new ObservableCollection<IdCard?> { new("m0", "a"), null, new("m2", "c") };
        RenderFragment<IdCard?> nullTolerant = item => b => b.AddMarkupContent(0, $"<p>{item?.Text ?? "null"}</p>");

        var cut = RenderList(ctx, source, inpc: false, childContent: nullTolerant);

        cut.FindAll("p").Select(e => e.TextContent).Should().Equal("a", "null", "c");
    }

    // (f) an Id hidden with `new`: the most-derived declaration is used

    [Theory]
    [MemberData(nameof(Branches))]
    public void IdHiddenWithNew_UsesTheMostDerivedId(bool inpc)
    {
        // Every inherited string Id is "dup" (it would throw); the int Ids that hide it are unique.
        using var ctx = new BunitContext();
        var source = Cards(5, i => new RenumberedCard("dup", $"message {i}", i));
        RenderFragment<RenumberedCard> byNumber = item => b =>
        {
            b.OpenComponent<Card>(0);
            b.AddComponentParameter(1, nameof(Card.Model), new IdCard($"m{item.Id}", item.Text));
            b.CloseComponent();
        };
        var cut = RenderList(ctx, source, inpc, childContent: byNumber);

        Names(cut).Should().Equal("m0", "m1", "m2", "m3", "m4");
        InsertInMiddle_KeepsInstances(cut, source, new RenumberedCard("dup", "inserted", 99), "m99");
    }

    // (g) Id declared by an interface or a base type that is the list's item type

    [Theory]
    [MemberData(nameof(Branches))]
    public void ItemTypeIsAnInterfaceDeclaringId_KeyedById(bool inpc)
    {
        using var ctx = new BunitContext();
        var source = Cards<IIdentifiedCard>(5, i => new IdCard($"m{i}", $"message {i}"));
        var cut = RenderList(ctx, source, inpc);

        InsertInMiddle_KeepsInstances(cut, source, new IdCard("mX", "inserted"), "mX");
    }

    [Theory]
    [MemberData(nameof(Branches))]
    public void ItemTypeIsABaseTypeDeclaringId_KeyedByItsId(bool inpc)
    {
        // The items are RenumberedCards with one int Id (7) each; the list's item type IdCard reads the string Id.
        using var ctx = new BunitContext();
        var source = Cards<IdCard>(5, i => new RenumberedCard($"m{i}", $"message {i}", 7));
        var cut = RenderList(ctx, source, inpc);

        InsertInMiddle_KeepsInstances(cut, source, new RenumberedCard("mX", "inserted", 7), "mX");
    }

    // (h) a value-type Id

    [Theory]
    [MemberData(nameof(Branches))]
    public void ValueTypeId_KeyedById(bool inpc)
    {
        using var ctx = new BunitContext();
        var source = Cards(5, i => new NumberedCard($"m{i}", $"message {i}", new CardNumber(i)));
        var cut = RenderList(ctx, source, inpc);

        InsertInMiddle_KeepsInstances(cut, source, new NumberedCard("mX", "inserted", new CardNumber(99)), "mX");
    }
}
