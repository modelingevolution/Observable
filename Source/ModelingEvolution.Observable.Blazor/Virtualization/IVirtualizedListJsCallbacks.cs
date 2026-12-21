// Copied from https://github.com/dotnet/aspnetcore, tag v10.0.16, src/Components/Web/src/Virtualization/IVirtualizeJsCallbacks.cs
// (our own virtualized list, the owner 2026-12-21). The framework's copyright and MIT permission notice: THIRD-PARTY-NOTICES.txt.
// WE keep this copy in step with the framework (the tag above names the version it was copied from).
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web.Virtualization;

namespace ModelingEvolution.Observable.Blazor.Virtualization;

internal interface IVirtualizedListJsCallbacks
{
    void OnBeforeSpacerVisible(float spacerSize, float spacerSeparation, float containerSize);
    void OnAfterSpacerVisible(float spacerSize, float spacerSeparation, float containerSize);
}
