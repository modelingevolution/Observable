using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace ModelingEvolution.Observable.Tests;

/// <summary>
/// An item that a consumer would put in an <see cref="ObservableCollection{T}"/>. It implements
/// INotifyPropertyChanged so it can be used with ObservableForEach's IsNotifyPropertyChangedEnabled
/// branch, and it counts its live PropertyChanged subscribers so tests can prove unsubscription.
/// It has no property named <c>Id</c>, so ObservableForEach keys it only when a <c>Key</c> is given;
/// the types below add an <c>Id</c> to test keying by convention.
/// </summary>
public class CardModel : INotifyPropertyChanged, ModelingEvolution.Observable.Blazor.IVirtualItem
{
    /// <summary>Virtualized mode lays out the cards it does not draw by their height: every card is 50 px here.</summary>
    public double Height => 50;

    private string _text;

    private static int _nextSeq;

    public CardModel(string name, string text)
    {
        Name = name;
        _text = text;
        Seq = Interlocked.Increment(ref _nextSeq);
    }

    /// <summary>What the card shows as <c>data-id</c>; unique in a test unless the test says otherwise.</summary>
    public string Name { get; }

    /// <summary>A value-type identity, for measuring what a boxed key costs.</summary>
    public int Seq { get; }

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Number of live PropertyChanged handlers — proves subscribe/unsubscribe symmetry.</summary>
    public int SubscriberCount => _propertyChanged?.GetInvocationList().Length ?? 0;

    private PropertyChangedEventHandler? _propertyChanged;

    public event PropertyChangedEventHandler? PropertyChanged
    {
        add => _propertyChanged += value;
        remove => _propertyChanged -= value;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => _propertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public override string ToString() => Name;
}

/// <summary>
/// The component a consumer renders per item. It records how many times it was constructed and
/// initialised, and it stamps its own instance id into the DOM so a test can tell "same instance,
/// moved" from "torn down and rebuilt".
/// </summary>
public sealed class Card : ComponentBase, IDisposable
{
    private static int _nextInstanceId;

    // Counted per test: ResetCounters starts a count that flows with the test's own calls, so Cards that
    // test classes running in parallel render are not counted.
    private sealed class Counts { public int Initialized, Disposed; }
    private static readonly AsyncLocal<Counts?> _counts = new();

    public static int TotalInitialized => _counts.Value?.Initialized ?? 0;
    public static int TotalDisposed => _counts.Value?.Disposed ?? 0;

    public static void ResetCounters() => _counts.Value = new Counts();

    public int InstanceId { get; } = Interlocked.Increment(ref _nextInstanceId);

    [Parameter] public CardModel Model { get; set; } = default!;

    protected override void OnInitialized()
    {
        if (_counts.Value is { } counts) Interlocked.Increment(ref counts.Initialized);
    }

    public void Dispose()
    {
        if (_counts.Value is { } counts) Interlocked.Increment(ref counts.Disposed);
    }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "div");
        builder.AddAttribute(1, "class", "card");
        builder.AddAttribute(2, "data-id", Model.Name);
        builder.AddAttribute(3, "data-instance", InstanceId.ToString());
        builder.AddContent(4, Model.Text);
        builder.CloseElement();
    }
}

/// <summary>Shapes of consumer ChildContent used across the keying tests.</summary>
public static class CardFragments
{
    /// <summary>A plain, unkeyed consumer fragment — one Card component per item.</summary>
    public static RenderFragment<CardModel> Plain { get; } = PlainOf<CardModel>();

    /// <summary>
    /// <see cref="Plain"/> for a list whose item type is a <see cref="CardModel"/> subtype, or an
    /// interface every item's <see cref="CardModel"/> implements.
    /// </summary>
    public static RenderFragment<TItem> PlainOf<TItem>() => item => builder =>
    {
        builder.OpenComponent<Card>(0);
        builder.AddComponentParameter(1, nameof(Card.Model), (CardModel)(object)item!);
        builder.CloseComponent();
    };

    /// <summary>
    /// A consumer fragment that puts its OWN @key on its component — the thing a consumer would try
    /// first, and which the router measured does not preserve anything across a slide.
    /// </summary>
    public static RenderFragment<CardModel> WithConsumerKey { get; } = item => builder =>
    {
        builder.OpenComponent<Card>(0);
        builder.SetKey(item.Name);
        builder.AddComponentParameter(1, nameof(Card.Model), item);
        builder.CloseComponent();
    };
}

/// <summary>
/// CONTROL. Renders the same Cards in a bare keyed @foreach — no ObservableForEach, no
/// RenderFragment indirection, the key sits on the loop's direct child. If the test harness can
/// see identity preservation at all, it sees it here. Without this control, a "0 survivors
/// preserved" result could just mean the harness cannot observe preservation.
/// </summary>
public sealed class KeyedLoopControl : ComponentBase
{
    [Parameter] public IReadOnlyList<CardModel> Items { get; set; } = Array.Empty<CardModel>();

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        foreach (var item in Items)
        {
            builder.OpenComponent<Card>(0);
            builder.SetKey(item.Name);
            builder.AddComponentParameter(1, nameof(Card.Model), item);
            builder.CloseComponent();
        }
    }
}
