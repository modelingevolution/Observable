using System.ComponentModel;
using System.Threading.Channels;

namespace ModelingEvolution.Observable;

/// <summary>A live view that keeps the pages near one reader, in the order of the question.</summary>
/// <typeparam name="TKey">The key that identifies a stored row across changes.</typeparam>
/// <typeparam name="TRow">The immutable stored row.</typeparam>
/// <typeparam name="TView">The view-model kept for as long as its row is held.</typeparam>
/// <remarks>
/// <para>
/// The opening pages share the position T returned by one subscription. Each later page joins at a fresh T.
/// The old rows stay live during the page read. The last show request wins. A failed page read reaches the
/// caller and leaves the previous question live.
/// </para>
/// <para>
/// A row belongs between the outer held rows. The range is open at each end the window holds. A published
/// row needs only the fields used for membership and ordering. The window reads the relevant full rows of
/// a commit together before applying them. A newer full row takes precedence over its later notice.
/// </para>
/// <para>
/// The window applies one commit at a time on the <see cref="SynchronizationContext"/> of the show request,
/// or on the thread pool when there is none. Bind to <see cref="Rows"/> and dispose the window with the screen.
/// </para>
/// </remarks>
public sealed class LiveWindow<TKey, TRow, TView> : INotifyPropertyChanged, IDisposable
    where TKey : notnull
    where TRow : class, IStoredRow<TKey>
    where TView : class, IRowView<TRow>
{
    private readonly RowFeed<TKey, TRow> _feed;
    private readonly Func<TRow, TView> _create;
    private readonly int _pageSize;
    // A full read and its application are one step. A page read may run beside it, but its merge waits.
    private readonly SemaphoreSlim _turn = new(1);
    private readonly Lock _gate = new();
    private Dictionary<TKey, Entry> _held = [];
    private List<TRow> _order = [];
    private Question? _asked;
    private Question? _shown;
    private CancellationTokenSource? _reading;
    private bool _disposed;
    private ReaderPlace<TKey>? _place;
    private TRow? _seen;
    private PageDirection _lastLoad;
    private bool _atEnd;

    /// <summary>Makes an empty window. Each new view receives its row through Apply immediately after creation.</summary>
    /// <param name="feed">The feed published after each write to the store.</param>
    /// <param name="create">Makes a view for a row entering the window.</param>
    /// <param name="pageSize">Rows per page, independent of the screen's prefetch distance in pixels.</param>
    public LiveWindow(RowFeed<TKey, TRow> feed, Func<TRow, TView> create, int pageSize)
    {
        _feed = feed;
        _create = create;
        _pageSize = pageSize;
    }

    /// <summary>Reports changes to the live end, the arrival count and the live error.</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    // An in-place update need not change the collection or raise a view property. The list still draws it.
    internal event Action? Applied;

    // Both collections are replaced together. Keep the matching pair for the duration of a render.
    internal IEnumerable<(TKey Key, TView View)> KeyedRows
    {
        get
        {
            lock (_gate)
            {
                var held = _held;
                return _order.Select(row => (row.Key, held[row.Key].View));
            }
        }
    }

    internal (long Version, bool End, bool Around, TKey Key) Landing { get; private set; }

    /// <summary>
    /// The held views in query order. Bind to this collection and leave its contents to the window.
    /// A page arrival and eviction together raise at most one collection change, as does each commit.
    /// </summary>
    public ObservableCollection<TView> Rows { get; } = [];

    /// <summary>
    /// The live read or application failure that stopped updates. Display it in place of the rows.
    /// Showing another question successfully clears the failure.
    /// </summary>
    public Exception? Error { get; private set; }

    /// <summary>Whether the first row of the question is held.</summary>
    internal bool HoldsStart { get; private set; }

    /// <summary>Whether the last row of the question is held.</summary>
    public bool HoldsEnd { get; private set; }

    /// <summary>
    /// How many matching rows follow the last row seen at the end. Opening elsewhere uses the end at
    /// the opening position as the baseline. Returning to the live end clears the count.
    /// </summary>
    public int NewRows { get; private set; }

    /// <summary>Shows the last two pages. A failed page read leaves the previous question live. The last call wins.</summary>
    /// <param name="query">The rows to show and their order.</param>
    /// <param name="ct">Cancels the opening reads. Later live changes have their own lifetime.</param>
    /// <returns>Completes when the rows are shown or the request is overtaken.</returns>
    public Task ShowEndAsync(IPagedRowQuery<TKey, TRow> query, CancellationToken ct = default)
        => ShowAsync(query, PageDirection.Before, null, ct);

    /// <summary>Shows the first two pages.</summary>
    /// <param name="query">The rows to show and their order.</param>
    /// <param name="ct">Cancels the opening reads. Later live changes have their own lifetime.</param>
    /// <returns>Completes when the rows are shown or the request is overtaken.</returns>
    public Task ShowStartAsync(IPagedRowQuery<TKey, TRow> query, CancellationToken ct = default)
        => ShowAsync(query, PageDirection.After, null, ct);

    /// <summary>Shows the rows on either side of this row, including the row if it still belongs.</summary>
    /// <param name="query">The rows to show and their order.</param>
    /// <param name="row">The key to locate and the sort position to use if the row has gone.</param>
    /// <param name="ct">Cancels the opening reads. Later live changes have their own lifetime.</param>
    /// <returns>Completes when the rows are shown or the request is overtaken.</returns>
    public Task ShowAroundAsync(IPagedRowQuery<TKey, TRow> query, TRow row, CancellationToken ct = default)
        => ShowAsync(query, PageDirection.Before, row, ct);

    private Task ShowAsync(IPagedRowQuery<TKey, TRow> query, PageDirection direction, TRow? around, CancellationToken ct)
    {
        Question next;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var previous = _asked;
            _asked = next = new Question(query, _feed);
            // Cancellation can resume an overtaken call synchronously.
            if (previous != _shown) previous?.End();
        }
        return LoadAsync(next, new Copy { Direction = direction }, around, ct);
    }

    /// <summary>
    /// Protects the reader's rows and loads a neighbour when the reader reaches an outer row.
    /// The window normally holds two pages at the live end and three in the middle.
    /// When the reader's range exceeds that limit, it keeps up to one page on each side of the range.
    /// </summary>
    /// <param name="place">The inclusive span of held keys inside the viewport and its prefetch margin.</param>
    /// <param name="ct">Cancels a page read requested by this move.</param>
    /// <returns>Completes after any page loaded by this move has been merged.</returns>
    public Task ReaderMovedAsync(ReaderPlace<TKey> place, CancellationToken ct = default)
    {
        SynchronizationContext? context;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_shown is null) return Task.CompletedTask;
            context = _shown.Context;
        }
        if (context == SynchronizationContext.Current) return MoveAsync(place, ct);
        if (context is null) return Task.Run(() => MoveAsync(place, ct), ct);
        var posted = new TaskCompletionSource<Task>();
        context.Post(_ => posted.SetResult(MoveAsync(place, ct)), null);
        return posted.Task.Unwrap();
    }

    private async Task MoveAsync(ReaderPlace<TKey> place, CancellationToken ct)
    {
        Question current;
        PageDirection? direction = null;
        bool leftEnd;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_shown is null || Error is not null || !_held.ContainsKey(place.First) || !_held.ContainsKey(place.Last)) return;
            current = _shown;
            _place = place;
            leftEnd = _atEnd && !place.AtEnd;
            _atEnd = place.AtEnd && HoldsEnd;
            if (_atEnd)
            {
                _seen = _order[^1];
                SetNewRows(0);
            }
            if (_asked != current) return;
            if (!HoldsStart && _order[0].Key.Equals(place.First)) direction = PageDirection.Before;
            else if (!HoldsEnd && _order[^1].Key.Equals(place.Last)) direction = PageDirection.After;
        }

        await _turn.WaitAsync(ct);
        Question? next = null;
        TRow? from = null;
        try
        {
            lock (_gate)
            {
                if (_asked != current || Error is not null) return;
                if (direction is not null)
                {
                    _asked = next = new Question(current.Query, _feed);
                    next.Loading = direction;
                }
            }
            if (next is not null)
            {
                // Pick the key only after the old range has caught up. Its outer row may already be gone.
                await DrainAsync(current, next);
                lock (_gate)
                {
                    if (_asked != next) return;
                    if (Error is not null || _order.Count == 0)
                    {
                        next.End();
                        _asked = current;
                        return;
                    }
                    from = direction == PageDirection.Before ? _order[0] : _order[^1];
                }
            }
            else
            {
                var copy = CurrentCopy();
                if (leftEnd && _seen is { } seen)
                {
                    using var read = CancellationTokenSource.CreateLinkedTokenSource(ct, current.Ended);
                    lock (_gate)
                    {
                        if (_asked != current) return;
                        _reading = read;
                    }
                    try { copy.Count = await current.Query.CountAfterAsync(seen, read.Token); }
                    catch (OperationCanceledException) when (read.IsCancellationRequested && !ct.IsCancellationRequested) { return; }
                    finally { lock (_gate) _reading = null; }
                }
                lock (_gate)
                {
                    if (_shown != current || Error is not null) return;
                    var order = _order.ToList();
                    Trim(copy, order);
                    if (order.Count != _order.Count) Report(current, copy, order.ToDictionary(row => row.Key));
                    else SetNewRows(_atEnd ? 0 : copy.Count);
                }
            }
        }
        finally { _turn.Release(); }

        if (next is not null)
            await LoadAsync(next, new Copy { Direction = direction!.Value, Extend = true }, from, ct);
    }

    private async Task LoadAsync(Question next, Copy copy, TRow? from, CancellationToken ct)
    {
        try
        {
            using var loading = CancellationTokenSource.CreateLinkedTokenSource(ct, next.Ended);
            ct = loading.Token;
            if (!copy.Extend) copy.Around = from;
            copy.FollowEnd = !copy.Extend && from is null && copy.Direction == PageDirection.Before;
            await ReadCopyAsync(next, copy, from, ct)
                .ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.ForceYielding);
            if (!copy.Extend && !copy.FollowEnd)
            {
                // A question opened away from its end needs a baseline for arrivals during the page reads.
                copy.Seen = copy.End ? copy.Rows.LastOrDefault() :
                    (await next.Query.ReadAsync(new PageRequest<TRow>(null, PageDirection.Before, 1, next.Timestamp), ct)).FirstOrDefault();
            }
            Task turn;
            bool interrupted;
            lock (_gate)
            {
                if (_asked != next) return;
                next.WaitingToShow = !copy.Extend;
                turn = _turn.WaitAsync();
                interrupted = !copy.Extend && _reading is not null;
                if (interrupted) _reading!.Cancel();
            }
            await turn;
            try
            {
                if (!await SwitchAsync(next, copy, ct, interrupted)) return;
            }
            finally { _turn.Release(); }
        }
        catch
        {
            next.End();
            lock (_gate)
            {
                if (_asked != next) return;
                _asked = _shown;
                if (Error is null && _shown is { RefillFrom: { } fromRow } shown)
                {
                    shown.RefillFrom = null;
                    _ = RefillAsync(shown, fromRow);
                }
            }
            throw;
        }
        _ = FollowAsync(next);
    }

    /// <summary>Ends both the live subscription and any pending copy. Nothing more is reported.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            var asked = _asked;
            var shown = _shown;
            _asked = _shown = null;
            asked?.End();
            if (shown != asked) shown?.End();
        }
    }

    private async Task ReadCopyAsync(Question next, Copy copy, TRow? from, CancellationToken ct)
    {
        if (copy.Extend)
        {
            await ReadPageAsync(next, copy, from, copy.Direction, _pageSize, ct);
            return;
        }

        if (from is not null)
        {
            var pivot = (await next.Query.ReadAsync(new[] { from.Key }, ct)).SingleOrDefault();
            var middle = _pageSize;
            if (pivot is not null && next.Query.Contains(pivot))
            {
                from = pivot;
                copy.Rows.Add(pivot);
                middle--;
            }
            await ReadPageAsync(next, copy, from, PageDirection.Before, _pageSize, ct);
            if (middle > 0)
            {
                await ReadPageAsync(next, copy, from, PageDirection.After, middle, ct);
                if (copy.End) return;
                from = copy.Rows[^1];
            }
            await ReadPageAsync(next, copy, from, PageDirection.After, _pageSize, ct);
        }
        else
        {
            copy.End = copy.Direction == PageDirection.Before;
            copy.Start = !copy.End;
            await ReadPageAsync(next, copy, null, copy.Direction, _pageSize, ct);
            if (copy.Start && copy.End) return;
            await ReadPageAsync(next, copy, copy.End ? copy.Rows[0] : copy.Rows[^1], copy.Direction, _pageSize, ct);
        }
    }

    private async Task ReadPageAsync(Question next, Copy copy, TRow? from, PageDirection direction, int size, CancellationToken ct)
    {
        // One look-ahead row distinguishes a full last page from a page with a neighbour.
        var request = new PageRequest<TRow>(from, direction, size + 1, next.Timestamp);
        var page = await next.Query.ReadAsync(request, ct);
        var before = direction == PageDirection.Before;
        var ordered = page.ToList();
        ordered.Sort(next.Query.Compare);
        if (before) copy.Start = page.Count <= size;
        else copy.End = page.Count <= size;
        if (page.Count > size) ordered.RemoveAt(before ? 0 : ordered.Count - 1);
        if (before) copy.Rows.InsertRange(0, ordered);
        else copy.Rows.AddRange(ordered);
    }

    private async Task DrainAsync(Question question, Question next)
    {
        while (!next.Ended.IsCancellationRequested && question.Commits.TryPeek(out var commit) && commit[0].Timestamp <= next.Timestamp)
            if (!await TakeAsync(question, commit)) return;
    }

    private async Task<bool> SwitchAsync(Question next, Copy copy, CancellationToken ct, bool interrupted)
    {
        Question? old;
        lock (_gate)
        {
            next.WaitingToShow = false;
            if (_asked != next) return false;
            if (copy.Extend && Error is not null)
            {
                next.End();
                _asked = _shown;
                return false;
            }
            old = _shown;
        }

        if (old is not null && !copy.Extend && Error is null && !interrupted)
            await DrainAsync(old, next);

        var rows = new Dictionary<TKey, TRow>();
        foreach (var row in copy.Rows) rows[row.Key] = row;
        if (copy.Extend)
        {
            if (copy.Direction == PageDirection.Before) copy.End = HoldsEnd;
            else copy.Start = HoldsStart;
        }
        // A held row rewritten but not yet published is absent from the copy. A cancelled old read, on
        // the other hand, may still have deletions waiting, so its rows cannot fill holes in a fresh copy.
        if (Error is null && !interrupted)
            foreach (var row in _order)
                if ((copy.Extend || InRange(next.Query, copy, row)) &&
                    (!rows.TryGetValue(row.Key, out var other) || other.Timestamp < row.Timestamp))
                    rows[row.Key] = row;

        if (copy.Extend)
        {
            copy.Rows = rows.Values.ToList();
            copy.Rows.Sort(next.Query.Compare);
        }

        // Reconcile only the backlog at the time of the merge. A busy feed must not postpone showing the page.
        for (var n = next.Commits.Count; n > 0 && next.Commits.TryRead(out var commit); n--)
            await ChangeAsync(next.Query, copy, rows, commit, ct);

        var seen = copy.Extend ? _seen : copy.Seen;
        if (seen is not null && !(copy.Extend ? _atEnd : copy.FollowEnd))
            copy.Count = await next.Query.CountAfterAsync(seen, ct);
        lock (_gate)
        {
            if (_asked != next) return false;
            ct.ThrowIfCancellationRequested();
            old?.End();
            _shown = next;
            next.Loading = null;
            if (!copy.Extend)
            {
                Landing = (Landing.Version + 1, copy.FollowEnd, copy.Around is not null,
                    copy.Around is { } around ? around.Key : default!);
                _atEnd = copy.FollowEnd;
                _seen = copy.Seen;
                _place = null;
            }
            _lastLoad = copy.Direction;
            try
            {
                Report(next, copy, rows);
                if (_shown == next) SetError(null);
                return _shown == next;
            }
            catch (Exception failure)
            {
                Fail(next, failure);
                return false;
            }
        }
    }

    private async Task FollowAsync(Question question)
    {
        try
        {
            while (await question.Commits.WaitToReadAsync())
            {
                await _turn.WaitAsync();
                try
                {
                    lock (_gate)
                        if (_shown != question || Error is not null) return;
                    if (question.Commits.TryPeek(out var commit) && !await TakeAsync(question, commit)) return;
                }
                finally { _turn.Release(); }
            }
        }
        catch (Exception failure) { Fail(question, failure); }
    }

    private async Task<bool> TakeAsync(Question question, IReadOnlyList<RowChange<TKey, TRow>> commit)
    {
        using var read = CancellationTokenSource.CreateLinkedTokenSource(question.Ended);
        lock (_gate)
        {
            // The follower may already be ahead of the replacement in the queue for this turn.
            // Yield without consuming the commit so a failed replacement can still resume it.
            if (_asked?.WaitingToShow == true) return true;
            _reading = read;
        }
        try
        {
            var copy = CurrentCopy();
            var rows = _order.ToDictionary(row => row.Key);
            var relevant = await ChangeAsync(question.Query, copy, rows, commit, read.Token);
            if (relevant && !_atEnd && _seen is { } seen)
                copy.Count = await question.Query.CountAfterAsync(seen, read.Token);
            lock (_gate)
            {
                if (_shown != question) return false;
                read.Token.ThrowIfCancellationRequested();
                question.Commits.TryRead(out _);
                if (relevant) Report(question, copy, rows);
                return _shown == question;
            }
        }
        catch (OperationCanceledException) when (read.IsCancellationRequested)
        {
            // The replacement is waiting for this turn. Leave the commit queued in case its copy fails.
            return !question.Ended.IsCancellationRequested;
        }
        catch (Exception failure)
        {
            Fail(question, failure);
            return false;
        }
        finally
        {
            lock (_gate) _reading = null;
        }
    }

    private Copy CurrentCopy() => new() { Start = HoldsStart, End = HoldsEnd, Rows = _order, Count = NewRows };

    private static bool InRange(IPagedRowQuery<TKey, TRow> query, Copy copy, TRow row)
        => query.Contains(row) && WithinBounds(query, copy, row);

    private static bool WithinBounds(IPagedRowQuery<TKey, TRow> query, Copy copy, TRow row)
        => (copy.Start || copy.Rows.Count > 0 && query.Compare(row, copy.Rows[0]) >= 0)
            && (copy.End || copy.Rows.Count > 0 && query.Compare(row, copy.Rows[^1]) <= 0);

    private static async Task<bool> ChangeAsync(IPagedRowQuery<TKey, TRow> query, Copy copy,
        Dictionary<TKey, TRow> rows, IReadOnlyList<RowChange<TKey, TRow>> commit, CancellationToken ct)
    {
        var relevant = false;
        var keys = new List<TKey>();
        foreach (var change in commit)
        {
            if (rows.TryGetValue(change.Key, out var known) && change.Timestamp <= known.Timestamp) continue;
            var belongs = change.Row is { } row && query.Contains(row);
            relevant |= belongs || known is not null;
            if (belongs && WithinBounds(query, copy, change.Row!)) keys.Add(change.Key);
            else rows.Remove(change.Key);
        }
        if (keys.Count == 0) return relevant;

        // Missing keys wait for their deletion notice. A newer full row can already have left the range.
        foreach (var row in await query.ReadAsync(keys, ct))
        {
            if (InRange(query, copy, row)) rows[row.Key] = row;
            else rows.Remove(row.Key);
        }
        return relevant;
    }

    private void Report(Question question, Copy copy, Dictionary<TKey, TRow> rows)
    {
        var order = rows.Values.ToList();
        order.Sort(question.Query.Compare);
        if (_place is { } place)
        {
            var holdsFirst = rows.ContainsKey(place.First);
            if (_atEnd)
                _place = holdsFirst ? place with { Last = order[^1].Key } : null;
            else if (!holdsFirst || !rows.ContainsKey(place.Last))
            {
                // If an endpoint leaves, the remaining rows of the reader's interval are still protected.
                var first = _order.FindIndex(row => row.Key.Equals(place.First));
                var last = _order.FindLastIndex(row => row.Key.Equals(place.Last));
                if (first > last) (first, last) = (last, first);
                while (first <= last && !rows.ContainsKey(_order[first].Key)) first++;
                while (last >= first && !rows.ContainsKey(_order[last].Key)) last--;
                _place = first > last ? null : new(_order[first].Key, _order[last].Key, place.AtEnd);
            }
        }
        Trim(copy, order);
        var held = new Dictionary<TKey, Entry>();
        var views = new List<TView>(order.Count);
        foreach (var row in order)
        {
            var entry = _held.GetValueOrDefault(row.Key);
            if (entry is null || entry.Row.Timestamp < row.Timestamp)
            {
                var view = entry?.View ?? _create(row);
                view.Apply(row);
                if (_shown != question) return;
                entry = new Entry(row, view);
            }
            held.Add(row.Key, entry);
            views.Add(entry.View);
        }
        var previous = _order.FirstOrDefault();
        _held = held;
        _order = order;
        var endChanged = HoldsEnd != copy.End;
        HoldsStart = copy.Start;
        HoldsEnd = copy.End;
        if (_atEnd) _seen = order.LastOrDefault();
        Rows.SetItems(views);
        if (endChanged) Changed(nameof(HoldsEnd));
        SetNewRows(_atEnd ? 0 : copy.Count);
        if (!_disposed) Applied?.Invoke();
        // A neighbour has no boundary left. A different question may still fail, so remember where to resume.
        if (order.Count != 0 || HoldsStart && HoldsEnd) question.RefillFrom = null;
        else if (_asked == question || _asked?.Loading is not null) _ = RefillAsync(question, previous);
        else question.RefillFrom ??= previous;
    }

    private async Task RefillAsync(Question question, TRow? previous)
    {
        try
        {
            if (HoldsEnd) await ShowEndAsync(question.Query);
            else if (HoldsStart || previous is null) await ShowStartAsync(question.Query);
            else await ShowAroundAsync(question.Query, previous);
        }
        catch (Exception failure) { Fail(question, failure); }
    }

    private void Trim(Copy copy, List<TRow> order)
    {
        var limit = (_atEnd ? 2 : 3) * _pageSize;
        var excess = order.Count - limit;
        if (excess <= 0) return;
        var loading = _asked?.Loading;
        var above = order.Count;
        var below = order.Count;
        var rangeSize = 0;
        if (_place is { } place)
        {
            var first = order.FindIndex(row => row.Key.Equals(place.First));
            var last = order.FindLastIndex(row => row.Key.Equals(place.Last));
            if (_atEnd && first == excess && order.Count <= 3 * _pageSize) return;
            above = Math.Min(first, last);
            below = order.Count - Math.Max(first, last) - 1;
            rangeSize = order.Count - above - below;
        }
        // While the neighbour is being read, trimming its side would leave a hole at the join.
        if (loading == PageDirection.Before) above = 0;
        if (loading == PageDirection.After) below = 0;

        if (rangeSize > limit)
        {
            RemoveEdges(copy, order, Math.Max(0, above - _pageSize), Math.Max(0, below - _pageSize));
            return;
        }

        var dropFirst = _atEnd || (loading ?? _lastLoad) == PageDirection.After;
        if ((dropFirst ? above : below) < excess)
        {
            // Switching sides could discard the page just read or the live end.
            if (copy.Extend || _atEnd) return;
            dropFirst = !dropFirst;
        }
        var head = Math.Min(above, dropFirst ? excess : Math.Max(0, excess - below));
        var tail = Math.Min(below, excess - head);
        RemoveEdges(copy, order, head, tail);
    }

    private static void RemoveEdges(Copy copy, List<TRow> order, int head, int tail)
    {
        if (tail > 0)
        {
            order.RemoveRange(order.Count - tail, tail);
            copy.End = false;
        }
        if (head > 0)
        {
            order.RemoveRange(0, head);
            copy.Start = false;
        }
    }

    private void SetNewRows(int value)
    {
        if (NewRows == value) return;
        NewRows = value;
        Changed(nameof(NewRows));
    }

    private void Changed(string name)
    {
        if (!_disposed) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private void Fail(Question question, Exception failure)
    {
        lock (_gate)
        {
            question.End();
            if (_shown == question) SetError(failure);
        }
    }

    private void SetError(Exception? error)
    {
        if (Error == error) return;
        Error = error;
        Changed(nameof(Error));
    }

    private sealed record Entry(TRow Row, TView View);

    private sealed class Copy
    {
        public List<TRow> Rows { get; set; } = [];
        public PageDirection Direction { get; init; }
        public bool Extend { get; init; }
        public bool FollowEnd { get; set; }
        public TRow? Around { get; set; }
        public TRow? Seen { get; set; }
        public int Count { get; set; }
        public bool Start { get; set; }
        public bool End { get; set; }
    }

    private sealed class Question
    {
        private readonly Channel<IReadOnlyList<RowChange<TKey, TRow>>> _queue =
            Channel.CreateUnbounded<IReadOnlyList<RowChange<TKey, TRow>>>();
        private readonly RowSubscription _subscription;
        private readonly CancellationTokenSource _end = new();

        public Question(IPagedRowQuery<TKey, TRow> query, RowFeed<TKey, TRow> feed)
        {
            Query = query;
            _subscription = feed.Subscribe(commit => _queue.Writer.TryWrite(commit));
        }

        public PageDirection? Loading { get; set; }
        public bool WaitingToShow { get; set; }
        public TRow? RefillFrom { get; set; }
        public SynchronizationContext? Context { get; } = SynchronizationContext.Current;
        public IPagedRowQuery<TKey, TRow> Query { get; }
        public CancellationToken Ended => _end.Token;
        public long Timestamp => _subscription.Timestamp;
        public ChannelReader<IReadOnlyList<RowChange<TKey, TRow>>> Commits => _queue.Reader;

        public void End()
        {
            _subscription.Dispose();
            _queue.Writer.TryComplete();
            _end.Cancel();
        }
    }
}
