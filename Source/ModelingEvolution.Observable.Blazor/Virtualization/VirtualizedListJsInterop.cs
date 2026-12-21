// Copied from https://github.com/dotnet/aspnetcore, tag v10.0.16, src/Components/Web/src/Virtualization/VirtualizeJsInterop.cs
// (our own virtualized list, the owner 2026-12-21). The framework's copyright and MIT permission notice: THIRD-PARTY-NOTICES.txt.
// WE keep this copy in step with the framework (the tag above names the version it was copied from).
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics.CodeAnalysis;
using Microsoft.JSInterop;

using Microsoft.AspNetCore.Components;

namespace ModelingEvolution.Observable.Blazor.Virtualization;

// CHANGED from the copy: our own script is a JS module of this library (Scripts/virtualization.ts, built to
// wwwroot/virtualization.js), imported on first use, not the framework's global Blazor._internal.Virtualize; and scrollToOffset is new.
internal sealed class VirtualizedListJsInterop : IAsyncDisposable
{
    private const string ModulePath = "./_content/ModelingEvolution.Observable.Blazor/virtualization.js";

    private readonly IVirtualizedListJsCallbacks _owner;

    private readonly IJSRuntime _jsRuntime;

    private IJSObjectReference? _module;

    private DotNetObjectReference<VirtualizedListJsInterop>? _selfReference;

    [DynamicDependency(nameof(OnSpacerBeforeVisible))]
    [DynamicDependency(nameof(OnSpacerAfterVisible))]
    public VirtualizedListJsInterop(IVirtualizedListJsCallbacks owner, IJSRuntime jsRuntime)
    {
        _owner = owner;
        _jsRuntime = jsRuntime;
    }

    public async ValueTask InitializeAsync(ElementReference spacerBefore, ElementReference spacerAfter)
    {
        _module = await _jsRuntime.InvokeAsync<IJSObjectReference>("import", ModulePath);
        _selfReference = DotNetObjectReference.Create(this);
        await _module.InvokeVoidAsync("init", _selfReference, spacerBefore, spacerAfter);
    }

    /// <summary>Scrolls the list's scroll container so the item at <paramref name="offset"/> px from the list's top is in view.</summary>
    public async ValueTask ScrollToOffsetAsync(ElementReference spacerBefore, double offset, double height, ScrollAlign align)
    {
        if (_module is not null)
            await _module.InvokeVoidAsync("scrollToOffset", spacerBefore, offset, height, align == ScrollAlign.Center ? "center" : "nearest");
    }

    [JSInvokable]
    public void OnSpacerBeforeVisible(float spacerSize, float spacerSeparation, float containerSize)
    {
        _owner.OnBeforeSpacerVisible(spacerSize, spacerSeparation, containerSize);
    }

    [JSInvokable]
    public void OnSpacerAfterVisible(float spacerSize, float spacerSeparation, float containerSize)
    {
        _owner.OnAfterSpacerVisible(spacerSize, spacerSeparation, containerSize);
    }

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
