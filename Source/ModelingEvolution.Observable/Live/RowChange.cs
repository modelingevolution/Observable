namespace ModelingEvolution.Observable;

/// <summary>What one commit made of one row: its new state, or <c>null</c> when it is gone.</summary>
/// <typeparam name="TKey">What tells one row from another.</typeparam>
/// <typeparam name="TRow">The stored row.</typeparam>
/// <param name="Key">Who the row is.</param>
/// <param name="Row">The whole row as it is after the commit, or <c>null</c> when the commit removed it.</param>
/// <param name="Timestamp">The position of the change, equal to the row's own timestamp when there is a row.</param>
public readonly record struct RowChange<TKey, TRow>(TKey Key, TRow? Row, long Timestamp) where TRow : class;
