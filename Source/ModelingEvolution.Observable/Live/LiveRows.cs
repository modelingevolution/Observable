using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;

namespace ModelingEvolution.Observable;

/// <summary>
/// The rows one screen shows, in step with their read model. It holds the rows of one question and goes when the screen goes.
/// </summary>
/// <remarks>
/// <para>
/// <b>How it stays in step.</b> It subscribes to the feed and gets a position T in the same call, holds what comes, reads the
/// rows up to T, applies what it held and goes on with each commit. A further question takes the same steps with a T of its
/// own; until its rows can be shown, the rows of the question before it stay, and stay live.
/// </para>
/// <para>
/// <b>Threads.</b> Rows are applied on the <see cref="SynchronizationContext"/> that is current when <see cref="ShowAsync"/> is
/// called, as a screen has one. Without one they are applied on the thread pool. In both cases one commit is applied at a time,
/// and never on the publisher's thread: a slow screen holds up neither the publisher nor another screen.
/// </para>
/// </remarks>
/// <typeparam name="TKey">What tells one row from another.</typeparam>
/// <typeparam name="TRow">The stored row.</typeparam>
/// <typeparam name="TView">The view-model of one row. A row keeps its view-model for as long as it is shown.</typeparam>
public sealed class LiveRows<TKey, TRow, TView> : INotifyPropertyChanged, IDisposable
    where TKey : notnull
    where TRow : class, IStoredRow<TKey>
    where TView : class, IRowView<TRow>
{
    private readonly RowFeed<TKey, TRow> _feed;
    private readonly Func<TRow, TView> _create;

    // Held while one commit or one copy is applied and reported, and by Dispose: after it nothing is reported. It is needed for
    // a screen without a context, and for a Dispose from another thread; on a screen's own thread it is always free.
    private readonly Lock _gate = new();
    private Dictionary<TKey, Entry> _held = [];
    private List<Entry> _order = [];
    private Question? _asked;    // by the last call of ShowAsync
    private Question? _shown;    // the one Rows answers
    private bool _disposed;

    /// <summary>Makes an empty view. It subscribes when a question is shown.</summary>
    /// <param name="feed">Tells what changes in the read model the questions are put to.</param>
    /// <param name="create">
    /// Makes the view-model of a row that comes in. <see cref="IRowView{TRow}.Apply"/> always follows create, so create need not
    /// copy the row.
    /// </param>
    public LiveRows(RowFeed<TKey, TRow> feed, Func<TRow, TView> create)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(create);
        _feed = feed;
        _create = create;
    }

    /// <summary>Raised when <see cref="Error"/> changes. What happens to the rows is told by <see cref="Rows"/>.</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// The rows, in the order of the question. Bind to it, and do not change it. It is the same collection for the life of the
    /// view. A commit and a copy each raise at most one <see cref="ObservableCollection{T}.CollectionChanged"/>, however many
    /// rows they bring, move or take: an Add or a Remove (of one or several adjacent rows) or a Move where that says all, else a
    /// Reset. A row that changes and keeps its place raises only its own properties.
    /// </summary>
    public ObservableCollection<TView> Rows { get; } = [];

    /// <summary>
    /// Set when the rows are no longer in step, because a change could not be applied. The screen shows it in their place. The
    /// failed step is not run again and no further change is applied; <c>null</c> again once <see cref="ShowAsync"/> has shown
    /// a question.
    /// </summary>
    public Exception? Error { get; private set; }

    /// <summary>
    /// Shows a question in place of the one before. The last call wins: a call that another call or <see cref="Dispose"/>
    /// overtook changes nothing and completes without an exception.
    /// </summary>
    /// <param name="query">The rows to show, and their order.</param>
    /// <param name="ct">Cancels the reading of the rows, not the live changes after it.</param>
    /// <returns>Completes when the rows are shown.</returns>
    /// <exception cref="Exception">
    /// What the question threw. The rows shown before stay, and stay live. A view-model that throws does not throw here: it
    /// sets <see cref="Error"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The view was disposed before the call.</exception>
    public async Task ShowAsync(IRowQuery<TRow> query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var question = Ask(query);
        try
        {
            // Yields also when the copy is there at once: a listener may ask while a commit is being applied.
            var copy = await query.ReadAsync(question.Timestamp, ct)
                .ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.ForceYielding);
            lock (_gate) SwitchTo(question, copy);
        }
        catch (Exception)
        {
            question.End();
            lock (_gate)
                if (_asked != question) return;
            throw;
        }
        _ = FollowAsync(question);
    }

    /// <summary>
    /// Ends the view: when it returns, nothing more is reported and the feed holds no reference to the view. Called from another
    /// thread it waits for the commit that is being applied.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _asked?.End();
            _shown?.End();
            _asked = _shown = null;
        }
    }

    private Question Ask(IRowQuery<TRow> query)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_asked != _shown) _asked?.End();   // overtaken while it was read
            return _asked = new Question(query, _feed);
        }
    }

    private async Task FollowAsync(Question question)
    {
        while (await question.HasCommitAsync())
            lock (_gate)
            {
                // Taken out under the lock, so that SwitchTo finds every commit either applied or waiting.
                if (_shown != question || Error is not null) return;
                if (question.TryTake(out var commit)) Take(question, commit);
            }
    }

    private void SwitchTo(Question next, IReadOnlyList<TRow> copy)
    {
        // First the rows shown are brought to T as well: a row that went by then must not stay. What waits after T comes again
        // in the queue of the new question.
        while (_shown is { } old && Error is null && old.TryTake(next.Timestamp, out var commit)) Take(old, commit);
        if (_asked != next) return;

        var rows = Merge(next, copy);   // if the question throws here, the one shown has lost nothing
        _shown?.End();
        _shown = next;
        try
        {
            Show(next, rows);
            if (_shown == next) SetError(null);
        }
        catch (Exception failure)
        {
            Fail(next, failure);
        }
    }

    // The rows of the question as of the last commit published: the copy, what has come since, and the rows already shown. Those
    // are needed for a row that is stored anew and not published yet: the copy leaves it out, for it is after T.
    private List<TRow> Merge(Question question, IReadOnlyList<TRow> copy)
    {
        var rows = new Dictionary<TKey, TRow>();
        if (Error is null)
            foreach (var entry in _order)
                if (question.Query.Contains(entry.Row)) rows.Add(entry.Row.Key, entry.Row);

        foreach (var row in copy) rows[row.Key] = row;   // a newer one shown already comes again with the queue

        while (question.TryTake(out var commit))
            foreach (var change in commit)
            {
                if (rows.TryGetValue(change.Key, out var known) && change.Timestamp <= known.Timestamp) continue;
                if (change.Row is { } row && question.Query.Contains(row)) rows[change.Key] = row;
                else rows.Remove(change.Key);
            }

        var ordered = rows.Values.ToList();
        ordered.Sort(question.Query.Compare);
        return ordered;
    }

    private void Show(Question question, List<TRow> rows)
    {
        var order = new List<Entry>(rows.Count);
        foreach (var row in rows)
        {
            var entry = _held.GetValueOrDefault(row.Key);
            order.Add(entry is null || row.Timestamp > entry.Row.Timestamp ? Apply(entry, row) : entry);
            if (_shown != question) return;   // a listener disposed the view
        }
        _order = order;
        _held = order.ToDictionary(entry => entry.Row.Key);
        ReportOrder();
    }

    private void Take(Question question, IReadOnlyList<RowChange<TKey, TRow>> commit)
    {
        try
        {
            var moved = false;
            foreach (var change in commit)
            {
                var entry = _held.GetValueOrDefault(change.Key);
                if (entry is not null && change.Timestamp <= entry.Row.Timestamp) continue;
                if (change.Row is { } row && question.Query.Contains(row)) moved |= Put(question, entry, row);
                else if (entry is not null) moved |= Drop(entry);
                if (_shown != question) return;   // a listener disposed the view
            }
            if (moved) ReportOrder();
        }
        catch (Exception failure)
        {
            Fail(question, failure);
        }
    }

    // True when the row came or moved.
    private bool Put(Question question, Entry? entry, TRow row)
    {
        var from = entry is null ? -1 : _order.IndexOf(entry);
        var applied = Apply(entry, row);
        if (from >= 0) _order.RemoveAt(from);
        var to = _order.BinarySearch(applied, question.Order);
        if (to < 0) to = ~to;
        _order.Insert(to, applied);
        _held[row.Key] = applied;
        return from != to;
    }

    private bool Drop(Entry entry)
    {
        _held.Remove(entry.Row.Key);
        return _order.Remove(entry);
    }

    // The row is noted after Apply has returned: a view-model it broke off in gets the row again from the next question.
    private Entry Apply(Entry? entry, TRow row)
    {
        var view = entry?.View ?? _create(row);
        view.Apply(row);
        if (entry is null) return new Entry(view, row);
        entry.Row = row;
        return entry;
    }

    private void ReportOrder() => Rows.SetItems(_order.ConvertAll(entry => entry.View));

    private void Fail(Question question, Exception failure)
    {
        question.End();
        if (_shown == question) SetError(failure);
    }

    private void SetError(Exception? error)
    {
        if (Error == error) return;
        Error = error;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Error)));
    }

    // One row shown: its view-model and the row it was given last.
    private sealed class Entry(TView view, TRow row)
    {
        public TView View { get; } = view;
        public TRow Row { get; set; } = row;
    }

    // One call of ShowAsync: its subscription and the commits that wait to be applied.
    private sealed class Question
    {
        private readonly Channel<IReadOnlyList<RowChange<TKey, TRow>>> _commits =
            Channel.CreateUnbounded<IReadOnlyList<RowChange<TKey, TRow>>>();
        private readonly RowSubscription _subscription;

        public Question(IRowQuery<TRow> query, RowFeed<TKey, TRow> feed)
        {
            Query = query;
            Order = Comparer<Entry>.Create((a, b) => query.Compare(a.Row, b.Row));
            _subscription = feed.Subscribe(commit => _commits.Writer.TryWrite(commit));
        }

        public IRowQuery<TRow> Query { get; }
        public IComparer<Entry> Order { get; }
        public long Timestamp => _subscription.Timestamp;

        // False once the question has ended. The channel resumes its reader on the context of the reader, or on the thread pool.
        public ValueTask<bool> HasCommitAsync() => _commits.Reader.WaitToReadAsync();

        public bool TryTake([MaybeNullWhen(false)] out IReadOnlyList<RowChange<TKey, TRow>> commit)
            => _commits.Reader.TryRead(out commit);

        // The next commit if it is up to this position. T is the position of a commit, so a commit is on one side of it as a whole.
        public bool TryTake(long upTo, [MaybeNullWhen(false)] out IReadOnlyList<RowChange<TKey, TRow>> commit)
        {
            if (_commits.Reader.TryPeek(out commit) && commit[0].Timestamp <= upTo) return TryTake(out commit);
            commit = null;
            return false;
        }

        public void End()
        {
            _subscription.Dispose();
            _commits.Writer.TryComplete();
        }
    }
}
