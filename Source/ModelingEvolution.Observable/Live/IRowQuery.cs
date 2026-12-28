namespace ModelingEvolution.Observable;

/// <summary>A question that shows all its rows.</summary>
/// <typeparam name="TRow">The stored row.</typeparam>
public interface IRowQuery<TRow> : IRowSet<TRow> where TRow : class
{
    /// <summary>
    /// All rows of the question with a timestamp up to <paramref name="timestamp"/>, in any order, each once. They are read from
    /// the database that was written to, not from a replica that may lag behind.
    /// </summary>
    /// <param name="timestamp">T: what changed after it is delivered by the feed. -1 when nothing was stored yet.</param>
    /// <param name="ct">The token given to <see cref="LiveRows{TKey,TRow,TView}.ShowAsync"/>.</param>
    Task<IReadOnlyList<TRow>> ReadAsync(long timestamp, CancellationToken ct);
}
