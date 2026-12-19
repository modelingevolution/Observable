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

/// <summary>An interface item type that inherits <c>Id</c> from its parent interface.</summary>
public interface IChildCard : IIdentifiedCard;

/// <summary>A card with a public <c>Id</c>: ObservableForEach keys its rows by it without a <c>Key</c>.</summary>
public class IdCard(string name, string text) : CardModel(name, text), IChildCard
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

/// <summary>An <c>Id</c> nobody outside can read: a setter only.</summary>
public sealed class SetterOnlyIdCard(string name, string text) : CardModel(name, text)
{
    public string Id { set { } }
}

/// <summary>An <c>Id</c> nobody outside can read: a private getter.</summary>
public sealed class PrivateGetterIdCard(string name, string text, string id) : CardModel(name, text)
{
    public string Id { private get; set; } = id;
}

/// <summary>An <c>Id</c> returned by reference.</summary>
public sealed class RefIdCard(string name, string text, string id) : CardModel(name, text)
{
    private string _id = id;
    public ref string Id => ref _id;
}

/// <summary>An <c>Id</c> of a ref struct type, which cannot be boxed into a key.</summary>
public sealed class SpanIdCard(string name, string text, string id) : CardModel(name, text)
{
    private readonly string _id = id;
    public ReadOnlySpan<char> Id => _id;
}

public interface IStringIdCard { string Id { get; } }
public interface IIntIdCard { int Id { get; } }

/// <summary>Two parent interfaces each declare an <c>Id</c>: <c>item.Id</c> is ambiguous in C#.</summary>
public interface ITwoIdsCard : IStringIdCard, IIntIdCard;

public sealed class TwoIdsCard(string name, string text) : CardModel(name, text), ITwoIdsCard
{
    string IStringIdCard.Id => "dup";
    int IIntIdCard.Id => 1;
}

/// <summary>
/// Identity by convention (owner 2026-12-19: "I'd use duck-typing - "Id""): with no <c>Key</c>, the rows
/// of a list whose item type has a public <c>Id</c> are keyed by it. Item types without <c>Id</c> are
/// pinned unkeyed by <see cref="ObservableForEachKeyTests"/> (its <see cref="CardModel"/> has no <c>Id</c>).
/// </summary>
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
    public void ItemTypeIsAnInterfaceInheritingId_KeyedById(bool inpc)
    {
        using var ctx = new BunitContext();
        var source = Cards<IChildCard>(5, i => new IdCard($"m{i}", $"message {i}"));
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

    // The same item read twice in one walk (owner 2026-12-19, "1. Skip"): an insert or a remove by another
    // thread shifts the list under the index walk, which then reads one item twice. Keyed, it is drawn once.

    /// <summary>A source whose contents a test swaps, to hand the walk the same item twice.</summary>
    private sealed class SwappableList<T>(List<T> items) : IReadOnlyList<T>
    {
        public List<T> Items { get; set; } = items;
        public T this[int index] => Items[index];
        public int Count => Items.Count;
        public IEnumerator<T> GetEnumerator() => Items.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Renders again and, in Virtualized, reads the window again: a new Filter does both.</summary>
    private static void RenderAgain<TItem>(IRenderedComponent<ObservableForEach<TItem>> cut)
    {
        var pass = new object();
        cut.Render(ps => ps.Add(p => p.Filter, _ => pass is not null));
    }

    public static TheoryData<ObservableForEachMode, bool> ModesAndBranches => new()
    {
        { ObservableForEachMode.All, true }, { ObservableForEachMode.All, false },
        { ObservableForEachMode.Virtualized, true }, { ObservableForEachMode.Virtualized, false }
    };

    [Theory]
    [MemberData(nameof(ModesAndBranches))]
    public void SameItemTwiceInOneWalk_Keyed_IsDrawnOnce(ObservableForEachMode mode, bool inpc)
    {
        using var ctx = new BunitContext();
        IdCard a = new("a", "a"), b = new("b", "b"), c = new("c", "c");
        var source = new SwappableList<IdCard>([a, b, c]);
        var cut = RenderList(ctx, source, inpc, mode);

        source.Items = [a, b, b, c];
        RenderAgain(cut);

        ctx.Renderer.UnhandledException.IsCompleted.Should().BeFalse();
        Names(cut).Should().Equal("a", "b", "c");
    }

    [Theory]
    [MemberData(nameof(Branches))]
    public void SameItemTwiceInOneWalk_Unkeyed_IsDrawnTwice_AsBefore(bool inpc)
    {
        using var ctx = new BunitContext();
        CardModel a = new("a", "a"), b = new("b", "b"), c = new("c", "c");
        var source = new SwappableList<CardModel>([a, b, c]);
        var cut = RenderList(ctx, source, inpc);

        source.Items = [a, b, b, c];
        RenderAgain(cut);

        Names(cut).Should().Equal("a", "b", "b", "c");
    }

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
        using var ctx = new BunitContext();
        IList<IdCard> source = libraryCollection
            ? new ObservableCollection<IdCard>()
            : new System.Collections.ObjectModel.ObservableCollection<IdCard>();
        for (var i = 0; i < Size; i++) source.Add(new IdCard($"s{i}", "s"));
        var cut = RenderList(ctx, (IReadOnlyList<IdCard>)source, inpc, mode);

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
            RenderAgain(cut);
        writer.Join();

        writerFailure.Should().BeNull();
        ctx.Renderer.UnhandledException.IsCompleted.Should().BeFalse(
            ctx.Renderer.UnhandledException.IsCompleted ? ctx.Renderer.UnhandledException.Result.Message : "");

        // Quiet: one more render shows exactly the source (at most 80 rows, all inside Virtualize's first window).
        RenderAgain(cut);
        cut.WaitForAssertion(() => Names(cut).Should().Equal(source.Select(m => m.Name)));
    }

    // No readable Id: the list is unkeyed, as an item type without Id is. Every Id below is "dup", so a keyed
    // list would throw a duplicate key; an unkeyed one renders both rows.

    private static void RendersUnkeyed<TItem>(Func<string, TItem> card, bool inpc)
    {
        using var ctx = new BunitContext();
        var source = new ObservableCollection<TItem> { card("a"), card("b") };

        var cut = RenderList(ctx, source, inpc);

        Names(cut).Should().Equal("a", "b");
    }

    [Theory]
    [MemberData(nameof(Branches))]
    public void SetterOnlyId_RendersUnkeyed(bool inpc) => RendersUnkeyed(n => new SetterOnlyIdCard(n, n), inpc);

    [Theory]
    [MemberData(nameof(Branches))]
    public void PrivateGetterId_RendersUnkeyed(bool inpc) => RendersUnkeyed(n => new PrivateGetterIdCard(n, n, "dup"), inpc);

    [Theory]
    [MemberData(nameof(Branches))]
    public void RefReturnedId_RendersUnkeyed(bool inpc) => RendersUnkeyed(n => new RefIdCard(n, n, "dup"), inpc);

    [Theory]
    [MemberData(nameof(Branches))]
    public void RefStructId_RendersUnkeyed(bool inpc) => RendersUnkeyed(n => new SpanIdCard(n, n, "dup"), inpc);

    [Theory]
    [MemberData(nameof(Branches))]
    public void IdFromTwoParentInterfaces_RendersUnkeyed(bool inpc) => RendersUnkeyed<ITwoIdsCard>(n => new TwoIdsCard(n, n), inpc);
}
