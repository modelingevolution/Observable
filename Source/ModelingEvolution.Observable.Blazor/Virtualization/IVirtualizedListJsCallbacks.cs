namespace ModelingEvolution.Observable.Blazor.Virtualization;

/// <summary>A range of rows: the first row's index and how many (the script's ask, and the list's answer).</summary>
internal readonly record struct VirtualizedRange(int First, int Count);

/// <summary>What the list's script calls: render this range of rows; the answer is the range rendered.</summary>
internal interface IVirtualizedListJsCallbacks
{
    VirtualizedRange RenderRange(int first, int count);
}
