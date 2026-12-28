namespace ModelingEvolution.Observable;

/// <summary>The view-model of one row.</summary>
/// <typeparam name="TRow">The stored row.</typeparam>
public interface IRowView<in TRow>
{
    /// <summary>
    /// Copies every property, then raises what differs. It decides nothing: what a value means was decided when the row was
    /// written. If it throws, the rows are no longer in step and the view that holds them ends.
    /// </summary>
    void Apply(TRow row);
}
