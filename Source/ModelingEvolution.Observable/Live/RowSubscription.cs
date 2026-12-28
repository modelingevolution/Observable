namespace ModelingEvolution.Observable;

/// <summary>One view's subscription to a <see cref="RowFeed{TKey,TRow}"/>. Dispose ends it.</summary>
internal sealed class RowSubscription : IDisposable
{
    private readonly Action _end;

    internal RowSubscription(long timestamp, Action end)
    {
        Timestamp = timestamp;
        _end = end;
    }

    /// <summary>
    /// T, the position the subscription starts after. What was committed up to T is stored and can be read; every later commit
    /// that changed rows is delivered. -1 when nothing was stored yet.
    /// </summary>
    public long Timestamp { get; }

    /// <summary>Ends the subscription: when it returns, no further commit is delivered. A second call does nothing.</summary>
    public void Dispose() => _end();
}
