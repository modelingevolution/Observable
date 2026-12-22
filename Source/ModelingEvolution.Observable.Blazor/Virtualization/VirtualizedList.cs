// Copied from https://github.com/dotnet/aspnetcore, tag v10.0.16, src/Components/Web/src/Virtualization/Virtualize.cs
// (our own virtualized list). The framework's copyright and MIT permission notice: THIRD-PARTY-NOTICES.txt.
// WE keep this copy in step with the framework (the tag above names the version it was copied from).
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
//
// CHANGED from the copy, so that a list of items of different heights scrolls exactly:
//  - every item KNOWS its height (IVirtualItem.Height); the measured average item size, the ItemSize parameter, the placeholders and the
//    async ItemsProvider are gone: the list takes the IReadOnlyList it is given;
//  - the spacers are EXACT: a running sum of the heights, computed again after ANY change (an add, a delete, a group folding) and on
//    every parameter set, never held as a snapshot of the items; the window for a scroll position is a binary search on that sum;
//  - ScrollToIndexAsync: the item's exact offset; the window is set around it here, rendered, and only then the script scrolls;
//  - every walk over the items is an index for (no enumerator that a writer on another thread could invalidate); a read that such a writer
//    made stale (the index past the end) STOPS QUIETLY: the writer's change brings the next render, which reads the list as it is then;
//    no lock, no copy, no counter, no retry.

using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.JSInterop;

namespace ModelingEvolution.Observable.Blazor.Virtualization;

/// <summary>
/// A virtualized list of items that know their own height (<see cref="IVirtualItem"/>): it draws only the window around the viewport and lays out
/// the items it does not draw by the exact sum of their heights, so the scroll range is exact and <see cref="ScrollToIndexAsync"/> lands exactly.
/// Used by <see cref="ObservableForEach{TItem}"/> in <see cref="ObservableForEachMode.Virtualized"/>.
/// </summary>
/// <typeparam name="TItem">The item type; an item that is not an <see cref="IVirtualItem"/> counts 0 px.</typeparam>
public sealed class VirtualizedList<TItem> : ComponentBase, IVirtualizedListJsCallbacks, IAsyncDisposable
{
    private VirtualizedListJsInterop? _jsInterop;

    private ElementReference _spacerBefore;

    private ElementReference _spacerAfter;

    // The window: items [_first, _last).
    private int _first;

    private int _last;

    // _prefix[i] = the sum of the heights of items 0 .. i-1; _prefix[_count] = the whole list's height.
    private double[] _prefix = [0d];

    private int _count;

    // The viewport the script last reported (its top in px from the list's top, its height); height 0 until it has.
    private double _viewportTop;

    private float _containerSize;

    // The scroll call waiting for its render (THE LAST ASKED: a newer call completes and replaces it); null when none waits.
    private TaskCompletionSource? _rendered;

    private bool _disposed;

    // The source of the last call asked (kept after its render, so a superseded caller can tell it is not the last).
    private TaskCompletionSource? _lastAsked;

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
    /// Gets or sets how many items are drawn beyond the viewport on EACH side (default 3), clamped at the list's ends. Over a server round
    /// trip a fast scroll outruns a small overscan and shows the spacer's empty space until the next window arrives: a long list on a
    /// Blazor Server circuit sets about one viewport of items.
    /// </summary>
    [Parameter]
    public int OverscanCount { get; set; } = 3;

    // The spacers' tag and the most items drawn (beside the overscan) whatever height the viewport reports: constants, no caller sets them.
    private const string SpacerElement = "div";

    private const int MaxItemCount = 100;

    /// <summary>
    /// Brings the item at <paramref name="index"/> into the page and into view: the window is set around it and drawn, then the script scrolls
    /// the list's scroll container to the item's exact offset (the sum of the heights before it). When the returned task completes, the item is
    /// in the page and in view. An index outside the list does nothing.
    /// </summary>
    public async Task ScrollToIndexAsync(int index, ScrollAlign align = ScrollAlign.Nearest)
    {
        // A disposed list renders no more: a call that waited for its render would never return.
        if (_disposed) return;
        ComputeSums();
        if (index < 0 || index >= _count) return;
        var offset = _prefix[index];
        var height = _prefix[index + 1] - offset;
        var viewport = _containerSize > 0 ? _containerSize : (float)(height * MaxItemCount);
        // The window around the item is the viewport from now on (a parameter set before the script's next report keeps it there).
        _viewportTop = offset + height / 2 - viewport / 2;
        if (_containerSize <= 0) _containerSize = viewport;
        SetWindow(_viewportTop, viewport);
        // The last asked wins: a call still waiting for its render is completed now (its caller must not wait forever), and it will not scroll.
        _rendered?.TrySetResult();
        // The render may run inside StateHasChanged (and its after-render complete this source) before the await: hold it in a local.
        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _rendered = rendered;
        _lastAsked = rendered;
        StateHasChanged();
        await rendered.Task;
        // Superseded by a newer call (its source is the current one now) or disposed: return quietly, no scroll. An identity compare: no counter.
        if (_disposed || !ReferenceEquals(_lastAsked, rendered)) return;
        if (_jsInterop is not null)
            await _jsInterop.ScrollToOffsetAsync(_spacerBefore, offset, height, align);
    }

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        // Every parameter set (the items handed again: an add, a delete, a fold): the running sum is computed again and the window follows the
        // last reported viewport over the new sums; before the script has reported one, the first MaxItemCount items (and the overscan).
        ComputeSums();
        if (_containerSize > 0) SetWindow(_viewportTop, _containerSize);
        else
        {
            _first = 0;
            _last = Math.Min(_count, MaxItemCount + 2 * OverscanCount);
        }
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _jsInterop = new VirtualizedListJsInterop(this, JSRuntime);
            await _jsInterop.InitializeAsync(_spacerBefore, _spacerAfter);
        }

        if (_rendered is { } rendered)
        {
            _rendered = null;
            rendered.TrySetResult();
        }
    }

    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        var prefix = _prefix;
        var count = Math.Min(_count, prefix.Length - 1);
        var first = Math.Min(_first, count);
        var last = Math.Min(_last, count);

        builder.OpenElement(0, SpacerElement);
        builder.AddAttribute(1, "style", SpacerStyle(prefix[first]));
        builder.AddAttribute(2, "aria-hidden", "true");
        builder.AddElementReferenceCapture(3, elementReference => _spacerBefore = elementReference);
        builder.CloseElement();

        builder.OpenRegion(4);
        if (ChildContent is { } template)
        {
            var items = Items;
            try
            {
                for (var i = first; i < last; i++)
                {
                    TItem item;
                    try
                    {
                        item = items[i];
                    }
                    // A writer on another thread shrank the list under this render: stop quietly; its change brings the next render.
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

        builder.OpenElement(5, SpacerElement);
        builder.AddAttribute(6, "aria-hidden", "true");
        builder.AddAttribute(7, "style", SpacerStyle(prefix[count] - prefix[last]));
        builder.AddElementReferenceCapture(8, elementReference => _spacerAfter = elementReference);
        builder.CloseElement();
    }

    private static string SpacerStyle(double height)
        => $"height: {height.ToString(CultureInfo.InvariantCulture)}px; flex-shrink: 0;";

    void IVirtualizedListJsCallbacks.OnBeforeSpacerVisible(float spacerSize, float spacerSeparation, float containerSize)
    {
        // The viewport's top is spacerSize px into the before-spacer, which starts at the list's top.
        _containerSize = containerSize;
        _viewportTop = spacerSize;
        if (SetWindow(spacerSize, containerSize)) StateHasChanged();
    }

    void IVirtualizedListJsCallbacks.OnAfterSpacerVisible(float spacerSize, float spacerSeparation, float containerSize)
    {
        // The viewport's bottom is spacerSize px above the after-spacer's bottom, which is the list's bottom.
        _containerSize = containerSize;
        var bottom = _prefix[Math.Min(_count, _prefix.Length - 1)] - spacerSize;
        _viewportTop = bottom - containerSize;
        if (SetWindow(_viewportTop, containerSize)) StateHasChanged();
    }

    // The running sum of the heights, by an index for (no enumerator a writer could invalidate); a stale index ends the walk quietly.
    private void ComputeSums()
    {
        var items = Items;
        var n = items?.Count ?? 0;
        var prefix = new double[n + 1];
        var count = 0;
        for (var i = 0; i < n; i++)
        {
            TItem item;
            try
            {
                item = items![i];
            }
            catch (ArgumentOutOfRangeException) { break; }
            catch (IndexOutOfRangeException) { break; }
            prefix[i + 1] = prefix[i] + (item is IVirtualItem virtualItem ? virtualItem.Height : 0d);
            count = i + 1;
        }
        _prefix = prefix;
        _count = count;
    }

    // The window for a viewport from top to top + height (px from the list's top), with the overscan. True when it changed.
    private bool SetWindow(double top, double height)
    {
        if (_count == 0)
        {
            var changed = _first != 0 || _last != 0;
            _first = _last = 0;
            return changed;
        }
        var first = Math.Max(0, IndexAt(top) - OverscanCount);
        var last = Math.Min(_count, IndexBefore(top + height) + 1 + OverscanCount);
        var cap = MaxItemCount + 2 * OverscanCount;
        if (last - first > cap) last = first + cap;
        if (first == _first && last == _last) return false;
        _first = first;
        _last = last;
        return true;
    }

    // The item that holds the offset: the largest i with _prefix[i] <= offset (binary search on the running sum), within the list.
    private int IndexAt(double offset)
    {
        int lo = 0, hi = _count - 1;
        if (offset <= 0) return 0;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (_prefix[mid] <= offset) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }

    // The last item that starts ABOVE the offset (the largest i with _prefix[i] < offset): the viewport's bottom edge is exclusive, so an item
    // starting exactly at it is not counted as visible.
    private int IndexBefore(double offset)
    {
        int lo = 0, hi = _count - 1;
        if (offset <= 0) return 0;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (_prefix[mid] < offset) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        // A dispose completes whatever waits (its caller must neither wait forever nor see an exception); it scrolls nothing.
        _disposed = true;
        _rendered?.TrySetResult();
        if (_jsInterop != null)
        {
            await _jsInterop.DisposeAsync();
        }
    }
}
