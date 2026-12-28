using System.Collections.Immutable;

namespace ModelingEvolution.Observable;

/// <summary>
/// Tells the open views of one read model what changed. The writer calls <see cref="Publish"/> after each commit.
/// A view starts following changes at the position it receives when it joins.
/// </summary>
/// <remarks>
/// The feed holds no rows. A view subscribes to the feed, never to a row, and decides itself which changes concern it.
/// All members can be called from any thread.
/// </remarks>
/// <typeparam name="TKey">What tells one row from another.</typeparam>
/// <typeparam name="TRow">The stored row.</typeparam>
/// <param name="timestamp">The stored position the read model starts at; <c>null</c> when nothing is stored.</param>
public sealed class RowFeed<TKey, TRow>(long? timestamp) where TRow : class
{
    // Below every position: a first change at 0 is after it.
    private const long NothingStored = -1;

    // The position and who is told of what follows it change under one lock, so a view is on exactly one side of every commit.
    private readonly Lock _gate = new();
    private long _timestamp = timestamp ?? NothingStored;
    private ImmutableList<Action<IReadOnlyList<RowChange<TKey, TRow>>>> _subscribers = [];

    /// <summary>
    /// Joins, and returns T in the same call. A commit is either up to T, and then it is stored and can be read, or it is
    /// delivered: never neither, never both.
    /// </summary>
    /// <param name="onCommit">
    /// Gets every later commit that changed rows, in order. It is called on the publisher's thread while the feed is locked, so
    /// it must only queue.
    /// </param>
    internal RowSubscription Subscribe(Action<IReadOnlyList<RowChange<TKey, TRow>>> onCommit)
    {
        lock (_gate)
        {
            _subscribers = _subscribers.Add(onCommit);
            return new RowSubscription(_timestamp, () =>
            {
                lock (_gate) _subscribers = _subscribers.Remove(onCommit);
            });
        }
    }

    /// <summary>
    /// The commit at this position is stored. Called after the commit, in the order of the commits, and also when a commit
    /// changed no row, for T moves with it. Never throws for a subscriber.
    /// </summary>
    /// <param name="timestamp">The position of the commit. No change in it has a higher one.</param>
    /// <param name="changes">One change per row touched. The views keep the list: it is not changed afterwards.</param>
    public void Publish(long timestamp, IReadOnlyList<RowChange<TKey, TRow>> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        lock (_gate)
        {
            _timestamp = timestamp;
            if (changes.Count == 0) return;
            foreach (var queue in _subscribers) queue(changes);
        }
    }
}
