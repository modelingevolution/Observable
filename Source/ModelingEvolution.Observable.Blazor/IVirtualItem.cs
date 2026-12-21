namespace ModelingEvolution.Observable.Blazor;

/// <summary>
/// An item of a virtualized list that KNOWS its own height in pixels (the owner, 2026-12-21: our own virtualization, "it needs to know each
/// item's height"). <see cref="ObservableForEach{TItem}"/> in <see cref="ObservableForEachMode.Virtualized"/> lays out the items it does not
/// draw by the exact sum of these heights, so a scroll to an item lands exactly.
/// </summary>
public interface IVirtualItem
{
    /// <summary>The item's height in CSS pixels, as it is drawn.</summary>
    double Height { get; }
}
