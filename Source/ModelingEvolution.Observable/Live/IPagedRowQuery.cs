namespace ModelingEvolution.Observable;

/// <summary>A question read a page at a time, in the same order as <see cref="IRowSet{TRow}.Compare"/>.</summary>
/// <typeparam name="TKey">The stable key that identifies one stored row.</typeparam>
/// <typeparam name="TRow">The immutable state of a row after a write.</typeparam>
/// <remarks>
/// Use the store the writer commits to. Apply the same membership test and total order to page reads,
/// counts and live changes. End the sort order with a unique key so the boundary is unambiguous.
/// </remarks>
public interface IPagedRowQuery<TKey, TRow> : IRowSet<TRow> where TRow : class
{
    /// <summary>Reads the nearest matching full rows on the requested side of an exclusive sort key.</summary>
    /// <param name="page">The sort key, direction, row limit and last included write position.</param>
    /// <param name="ct">Cancels this read.</param>
    /// <returns>
    /// The closest rows up to the requested limit, including any look-ahead row. With no boundary, read
    /// backwards from the last row for Before and forwards from the first row for After.
    /// </returns>
    Task<IReadOnlyList<TRow>> ReadAsync(PageRequest<TRow> page, CancellationToken ct);

    /// <summary>Reads the current full rows of these keys together.</summary>
    /// <param name="keys">Keys whose published rows may lack fields needed for display.</param>
    /// <param name="ct">Cancels this read when the question is superseded or disposed.</param>
    /// <returns>One current row per surviving key, in any order. Omit deleted keys.</returns>
    Task<IReadOnlyList<TRow>> ReadAsync(IReadOnlyCollection<TKey> keys, CancellationToken ct);

    /// <summary>Counts matching rows strictly after the supplied position in the question's order.</summary>
    /// <param name="row">A sort boundary that may already have left the window or the store.</param>
    /// <param name="ct">Cancels this count.</param>
    Task<int> CountAfterAsync(TRow row, CancellationToken ct);
}

/// <summary>One page by key, in either direction.</summary>
/// <typeparam name="TRow">The stored row that supplies the complete sort key.</typeparam>
/// <param name="From">Exclusive boundary. With no boundary, read backwards from the end or forwards from the start.</param>
/// <param name="Direction">Which side of the boundary to read.</param>
/// <param name="Limit">Maximum number of rows to return.</param>
/// <param name="Timestamp">Include only rows with a timestamp up to this position.</param>
public readonly record struct PageRequest<TRow>(TRow? From, PageDirection Direction, int Limit, long Timestamp)
    where TRow : class;

/// <summary>Which neighbours of a row to read.</summary>
public enum PageDirection
{
    /// <summary>The rows immediately preceding it.</summary>
    Before,
    /// <summary>The rows immediately following it.</summary>
    After
}

/// <summary>The rows the reader needs, including the distance set aside for prefetching.</summary>
/// <typeparam name="TKey">The key used by the stored rows and their views.</typeparam>
/// <param name="First">Key of the first such row.</param>
/// <param name="Last">Key of the last such row.</param>
/// <param name="AtEnd">Whether the reader is following the end of the question.</param>
public readonly record struct ReaderPlace<TKey>(TKey First, TKey Last, bool AtEnd);
