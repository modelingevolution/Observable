namespace ModelingEvolution.Observable;

/// <summary>Which rows a question means, and their order: the same as in its SQL.</summary>
/// <typeparam name="TRow">The stored row.</typeparam>
public interface IRowSet<in TRow> where TRow : class
{
    /// <summary>Whether the row is one of those asked for: the condition of the SQL, for one row.</summary>
    bool Contains(TRow row);

    /// <summary>
    /// The order of the rows, as <see cref="IComparer{T}.Compare"/> says it. No two rows are equal in it, so it ends with the key.
    /// Text is compared as the database compares it (ordinal for collation "C").
    /// </summary>
    int Compare(TRow a, TRow b);
}
