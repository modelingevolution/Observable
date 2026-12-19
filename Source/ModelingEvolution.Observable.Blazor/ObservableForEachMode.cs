namespace ModelingEvolution.Observable.Blazor;

/// <summary>How <see cref="ObservableForEach{TItem}"/> puts the items of its source into the render tree.</summary>
public enum ObservableForEachMode
{
    /// <summary>Every item (after the filter) is rendered.</summary>
    All,

    /// <summary>
    /// Only the items in and near the scroll viewport are rendered, through ASP.NET Core's
    /// <c>Virtualize</c> component; the rest is replaced by two spacers of the right height.
    /// </summary>
    Virtualized
}
