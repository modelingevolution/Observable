namespace ModelingEvolution.Observable.Blazor;

/// <summary>Where <see cref="ObservableForEach{TItem}.ScrollToIndexAsync"/> brings the item in its scroll container.</summary>
public enum ScrollAlign
{
    /// <summary>An item already fully in view stays where it is; one above or below is brought just inside the nearest edge.</summary>
    Nearest,

    /// <summary>The item is centred in the scroll container.</summary>
    Center,
}
