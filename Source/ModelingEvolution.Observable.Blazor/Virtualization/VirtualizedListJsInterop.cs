// Copied from https://github.com/dotnet/aspnetcore, tag v10.0.16, src/Components/Web/src/Virtualization/VirtualizeJsInterop.cs
// (our own virtualized list). The framework's copyright and MIT permission notice: THIRD-PARTY-NOTICES.txt.
// WE keep this copy in step with the framework (the tag above names the version it was copied from).
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics.CodeAnalysis;
using Microsoft.JSInterop;

using Microsoft.AspNetCore.Components;

namespace ModelingEvolution.Observable.Blazor.Virtualization;

// CHANGED from the copy: our own script is a JS module of this library (Scripts/virtualization.ts, built to wwwroot/virtualization.js), imported on
// first use, not the framework's global Blazor._internal.Virtualize. init hands the script the rows' heights (a
// runs array), the overscan and the first paint's range; the script computes the window and calls RenderRange; scrollToIndex is the script's.
internal sealed class VirtualizedListJsInterop : IAsyncDisposable
{
    private const string ModulePath = "./_content/ModelingEvolution.Observable.Blazor/virtualization.js";

    private readonly IVirtualizedListJsCallbacks _owner;

    private readonly IJSRuntime _jsRuntime;

    private IJSObjectReference? _module;

    private DotNetObjectReference<VirtualizedListJsInterop>? _selfReference;

    [DynamicDependency(nameof(RenderRange))]
    public VirtualizedListJsInterop(IVirtualizedListJsCallbacks owner, IJSRuntime jsRuntime)
    {
        _owner = owner;
        _jsRuntime = jsRuntime;
    }

    public async ValueTask InitializeAsync(ElementReference spacerBefore, ElementReference spacerAfter, double[] heights, int overscan,
        VirtualizedRange rendered)
    {
        _module = await _jsRuntime.InvokeAsync<IJSObjectReference>("import", ModulePath);
        _selfReference = DotNetObjectReference.Create(this);
        await _module.InvokeVoidAsync("init", _selfReference, spacerBefore, spacerAfter, heights, overscan, rendered);
    }

    /// <summary>The script scrolls the row at <paramref name="index"/> into view and asks for its window; completes when that range is answered.</summary>
    public async ValueTask ScrollToIndexAsync(int index, ScrollAlign align)
    {
        if (_module is not null && _selfReference is not null)
            await _module.InvokeVoidAsync("scrollToIndex", _selfReference, index, align == ScrollAlign.Center ? "center" : "nearest");
    }

    /// <summary>The rows changed: the script applies the splices, in order, to the heights it holds.</summary>
    public async ValueTask DiffAsync(HeightSplice[] splices)
    {
        if (_module is not null && _selfReference is not null)
            await _module.InvokeVoidAsync("diff", _selfReference, splices);
    }

    [JSInvokable]
    public VirtualizedRange RenderRange(int first, int count) => _owner.RenderRange(first, count);

    public async ValueTask DisposeAsync()
    {
        if (_selfReference != null && _module != null)
        {
            try
            {
                await _module.InvokeVoidAsync("dispose", _selfReference);
                await _module.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
                // If the browser is gone, we don't need it to clean up any browser-side state
            }
        }
    }
}
