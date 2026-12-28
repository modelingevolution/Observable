namespace ModelingEvolution.Observable;

/// <summary>
/// A stored row: who it is, and the position of its last change. A row is never changed once it is published or read: every
/// view gets the same object.
/// </summary>
/// <typeparam name="TKey">What tells one row from another.</typeparam>
public interface IStoredRow<out TKey>
{
    /// <summary>Who the row is. It stays the same through every change.</summary>
    TKey Key { get; }

    /// <summary>
    /// The position of the change that last wrote the row. It is not a clock: it is a number that only goes up within one read
    /// model, starts at 0 or above, and is stored in the same transaction as the row.
    /// </summary>
    long Timestamp { get; }
}
