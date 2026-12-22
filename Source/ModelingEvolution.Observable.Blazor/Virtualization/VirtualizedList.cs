// Parts copied from https://github.com/dotnet/aspnetcore, tag v10.0.16, src/Components/Web/src/Virtualization/Virtualize.cs
// (our own virtualized list). The framework's copyright and MIT permission notice: THIRD-PARTY-NOTICES.txt.
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
//
// COPIED: the shape of the render (a spacer, the drawn items in one region, a spacer) and the script's lifetime. EVERYTHING ELSE IS OURS
//  - every item KNOWS its height (IVirtualItem.Height); the list takes the IReadOnlyList it is given;
//  - the BROWSER holds the heights (a runs array, HeightRuns, handed at init), computes the window and the spacers itself, and asks for a RANGE of rows
//    (RenderRange); this list renders that range of the items AS THEY ARE when the ask is served and answers the range it rendered;
//  - a change of the items reaches the browser as the collection's OWN notice: its action, index and count are the splice (HeightChanges);
//  - every walk over the items is an index for (no enumerator that a writer on another thread could invalidate); a read that such a writer
//    made stale (the index past the end) STOPS QUIETLY: the writer's change brings the next render; no copy, no counter, no retry;
//  - no lock around a render. Two short ones for the heights: the items' own gate while the list starts on them (OnItems), and the list of
//    changes not sent yet (HeightChanges).

using System.Collections;
using System.Collections.Specialized;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.JSInterop;

namespace ModelingEvolution.Observable.Blazor.Virtualization;

/// <summary>
/// A virtualized list of items that know their own height (<see cref="IVirtualItem"/>): it draws the range of rows its script asks for (the
/// window the browser computes from the heights it holds) between two spacers whose heights the script sets. Used by
/// <see cref="ObservableForEach{TItem}"/> in <see cref="ObservableForEachMode.Virtualized"/>.
/// </summary>
/// <typeparam name="TItem">The item type; an item that is not an <see cref="IVirtualItem"/> counts 0 px.</typeparam>
public sealed class VirtualizedList<TItem> : ComponentBase, IVirtualizedListJsCallbacks, IAsyncDisposable
{
    private VirtualizedListJsInterop? _jsInterop;

    private ElementReference _spacerBefore;

    private ElementReference _spacerAfter;

    // The range drawn: items [_first, _first + _count) of the list, clamped when drawn. Until the script asks, the first paint's.
    private int _first;

    private int _count = -1;

    // The scroll call waiting for its range (THE LAST ASKED: a newer call completes and replaces it); null when none waits.
    private TaskCompletionSource? _scrolling;

    // Completed when the script is there, or when the list is gone: a scroll asked earlier waits for it.
    private readonly TaskCompletionSource _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private bool _disposed;

    // The items whose changes are followed, the heights the browser starts from, and the changes said since, sent after the next render.
    private IReadOnlyList<TItem>? _followed;

    private OnItems? _items;

    private double[] _heights = [];

    private readonly HeightChanges _changes = new();

    private int _startAgain;   // the items were reset: their heights are read again before the next send

    private int _sendAsked;   // a send of the changes is asked and has not begun

    // The item references drawn by the render in progress; empty between renders (it holds no item alive).
    private readonly HashSet<object> _drawn = new(ReferenceEqualityComparer.Instance);

    [Inject]
    private IJSRuntime JSRuntime { get; set; } = default!;

    /// <summary>Gets or sets the item template.</summary>
    [Parameter]
    public RenderFragment<TItem>? ChildContent { get; set; }

    /// <summary>Gets or sets the items. Another thread may change it while a render reads it (eventual consistency).</summary>
    [Parameter, EditorRequired]
    public IReadOnlyList<TItem> Items { get; set; } = default!;

    /// <summary>
    /// Gets or sets how many items are drawn beyond the viewport on EACH side (default 3), clamped at the list's ends. Measure it for
    /// your list. The browser's window takes it; so does the first paint.
    /// </summary>
    [Parameter]
    public int OverscanCount { get; set; } = 3;

    /// <summary>Scroll to appended items if any part of the previous last row was visible. Off by default.</summary>
    [Parameter]
    public bool FollowEnd { get; set; }

    // The spacers' tag and the first paint's items (beside the overscan), drawn before the script has asked anything: constants.
    private const string SpacerElement = "div";

    private const int FirstPaintCount = 100;

    /// <summary>
    /// Brings the item at <paramref name="index"/> into view: the script scrolls at once (the offset from the heights it holds) and asks for that
    /// window's rows. The task completes when that range is answered; a second call completes the first (the last asked wins); a dispose completes
    /// a waiting call quietly; a call after dispose, or for an index outside the list, returns at once. Asked before the script has loaded, it waits for it.
    /// </summary>
    public async Task ScrollToIndexAsync(int index, ScrollAlign align = ScrollAlign.Nearest)
    {
        if (_disposed || index < 0 || index >= (Items?.Count ?? 0)) return;
        _scrolling?.TrySetResult();
        var mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _scrolling = mine;
        if (_jsInterop is null) await Task.WhenAny(_loaded.Task, mine.Task);
        await SendChangesAsync();   // the script scrolls over the items as they are, not as they were
        if (_disposed || !ReferenceEquals(_scrolling, mine) || _jsInterop is not { } interop) return;
        var scrolled = interop.ScrollToIndexAsync(index, align).AsTask();
        await Task.WhenAny(scrolled, mine.Task).ConfigureAwait(false);
        // A circuit that is gone ends the call quietly, as a dispose does.
        if (scrolled.IsFaulted && scrolled.Exception?.InnerException is not (JSDisconnectedException or ObjectDisposedException))
            await scrolled;
        if (ReferenceEquals(_scrolling, mine)) _scrolling = null;
    }

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        // The first paint: the list's first items and the overscan, drawn with no request (the browser's window replaces it on its first ask).
        if (_count < 0) _count = FirstPaintCount + 2 * OverscanCount;
        if (!ReferenceEquals(Items, _followed)) Follow(Items);
    }

    // Reading the heights and listening are ONE step, inside the gate the collection changes under: a change is either in the heights read or in
    // a notice after them, never in both and never in neither. A notice said late, to an earlier start, is not counted.
    private void Follow(IReadOnlyList<TItem>? items)
    {
        if (_items is { } last && last.Collection is { } previous) previous.CollectionChanged -= last.OnChanged;
        var again = _items is not null;
        var start = new OnItems(this, items as INotifyCollectionChanged);
        _items = start;
        _followed = items;
        if (start.Collection is not { } collection) Start();
        else
            lock ((items as ICollection)?.SyncRoot ?? collection)
            {
                Start();
                collection.CollectionChanged += start.OnChanged;
            }

        void Start()
        {
            if (again) _changes.Start(start, HeightRuns.Of(items));
            else
            {
                _heights = HeightRuns.Of(items);
                _changes.Start(start);
            }
        }
    }

    // One start of the list on its items: the listener of that start.
    private sealed class OnItems(VirtualizedList<TItem> list, INotifyCollectionChanged? collection)
    {
        public INotifyCollectionChanged? Collection => collection;

        public void OnChanged(object? sender, NotifyCollectionChangedEventArgs e) => list.OnItemsChanged(this, e);
    }

    // Said on the thread that says the collection's changes, in their order. The component that shows the items renders for it, and that render sends
    // it; the render may have come before this notice was noted here (it hears the collection first), so a send is asked too.
    private void OnItemsChanged(OnItems start, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                // A filtered view also says Add when it reveals an existing row.
                _changes.Splice(start, e.NewStartingIndex, 0, HeightRuns.Of(e.NewItems!), FollowEnd && e is not ViewOnlyAdd);
                break;
            case NotifyCollectionChangedAction.Remove:
                _changes.Splice(start, e.OldStartingIndex, e.OldItems!.Count, []);
                break;
            case NotifyCollectionChangedAction.Replace:
                _changes.Splice(start, e.OldStartingIndex, e.OldItems!.Count, HeightRuns.Of(e.NewItems!));
                break;
            case NotifyCollectionChangedAction.Move:
                _changes.Splice(start, e.OldStartingIndex, e.OldItems!.Count, []);
                _changes.Splice(start, e.NewStartingIndex, 0, HeightRuns.Of(e.NewItems!));
                break;
            default:
                // The items as they are now may hold changes whose notices are still to come: the next send starts on them anew.
                if (ReferenceEquals(start, _items)) Volatile.Write(ref _startAgain, 1);
                break;
        }
        if (Interlocked.Exchange(ref _sendAsked, 1) == 1) return;
        _ = InvokeAsync(async () =>
        {
            await Task.Yield();   // after the render asked for the same notice
            Volatile.Write(ref _sendAsked, 0);
            try
            {
                await SendChangesAsync();
            }
            catch (Exception failed)
            {
                await DispatchExceptionAsync(failed);   // nobody awaits this: the renderer is told, as it is when the send after a render fails
            }
        });
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            var interop = new VirtualizedListJsInterop(this, JSRuntime);
            await interop.InitializeAsync(_spacerBefore, _spacerAfter, _heights, OverscanCount, new VirtualizedRange(_first, Drawn()));
            _jsInterop = interop;
            if (_disposed) await interop.DisposeAsync();   // disposed while the script loaded
        }
        await SendChangesAsync();
        if (firstRender) _loaded.TrySetResult();
    }

    // What the items said since the last send, in one call. Before the script is there nothing is taken: it stays for the send after the init.
    private async Task SendChangesAsync()
    {
        if (_jsInterop is not { } interop || _disposed) return;
        if (Interlocked.Exchange(ref _startAgain, 0) == 1) Follow(_followed);
        if (_changes.Take() is not { Length: > 0 } splices) return;
        try
        {
            await interop.DiffAsync(splices);
        }
        catch (Exception gone) when (gone is JSDisconnectedException or ObjectDisposedException or TaskCanceledException)
        {
            // The page is gone: there is no browser to keep in step.
        }
    }

    VirtualizedRange IVirtualizedListJsCallbacks.RenderRange(int first, int count)
    {
        _first = Math.Max(0, first);
        _count = Math.Max(0, count);
        StateHasChanged();
        return new VirtualizedRange(_first, Drawn());
    }

    // How many of the range [_first, _first + _count) the list holds now.
    private int Drawn() => Math.Max(0, Math.Min(_first + _count, Items?.Count ?? 0) - _first);

    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        // The spacers carry no style: the script sets their heights (from the heights it holds), and a render never writes over them.
        builder.OpenElement(0, SpacerElement);
        builder.AddAttribute(1, "aria-hidden", "true");
        builder.AddElementReferenceCapture(2, elementReference => _spacerBefore = elementReference);
        builder.CloseElement();

        builder.OpenRegion(3);
        if (ChildContent is { } template && Items is { } items)
        {
            try
            {
                var end = _first + Math.Max(0, _count);
                for (var i = _first; i < end; i++)
                {
                    TItem item;
                    try
                    {
                        item = items[i];
                    }
                    // A writer on another thread shrank the list under this render, or the range runs past its end: stop quietly.
                    catch (ArgumentOutOfRangeException) { break; }
                    catch (IndexOutOfRangeException) { break; }
                    // The same item read twice in one render (a writer inserted or removed ahead of the walk) is drawn once: a keyed
                    // repeat would be a duplicate key, which Blazor throws on. Value-type items have no identity to compare.
                    if (item is not null && !typeof(TItem).IsValueType && !_drawn.Add(item)) continue;
                    template(item)(builder);
                }
            }
            finally
            {
                _drawn.Clear();
            }
        }
        builder.CloseRegion();

        builder.OpenElement(4, SpacerElement);
        builder.AddAttribute(5, "aria-hidden", "true");
        builder.AddElementReferenceCapture(6, elementReference => _spacerAfter = elementReference);
        builder.CloseElement();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        // A dispose completes whatever waits (its caller must neither wait forever nor see an exception); it scrolls nothing.
        _disposed = true;
        if (_items is { Collection: { } collection } start) collection.CollectionChanged -= start.OnChanged;
        _scrolling?.TrySetResult();
        _loaded.TrySetResult();
        if (_jsInterop != null)
        {
            await _jsInterop.DisposeAsync();
        }
    }
}
