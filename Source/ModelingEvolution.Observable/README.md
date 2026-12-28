# ModelingEvolution.Observable

Minimal MVVM primitives for .NET.

## ObservableCollection\<T\> with Subscriber Tracking

`ModelingEvolution.Observable.ObservableCollection<T>` is a drop-in replacement for
`System.Collections.ObjectModel.ObservableCollection<T>` that tracks how many handlers
are attached to `CollectionChanged` and raises a `SubscribersAvailable` event on
transitions:

- **0 to 1** subscriber: `SubscribersAvailable(true)` — someone started watching
- **1 to 0** subscribers: `SubscribersAvailable(false)` — nobody is watching anymore

### The Problem

Read models in event-sourced systems often back expensive background services:
ping monitors, streaming status trackers, polling loops. These services should
only run while a UI is actually displaying the data. Without subscriber tracking,
every page must manually call `Subscribe()` / `Unsubscribe()` in its lifecycle
methods, coupling the view to service management:

```csharp
// Every page that shows devices must do this:
protected override void OnInitialized()
{
    _pingMonitor.Subscribe();
    _cameraStatus.Subscribe();
}

public void Dispose()
{
    _pingMonitor.Unsubscribe();
    _cameraStatus.Unsubscribe();
}
```

This is error-prone (forget to unsubscribe = resource leak) and forces the view
to know about services it shouldn't care about.

### The Solution

The read model uses `ModelingEvolution.Observable.ObservableCollection<T>` for its
`Items` collection and wires `SubscribersAvailable` in the constructor:

```csharp
public class DevicesReadModel
{
    private readonly PingMonitor _pingMonitor;

    public ObservableCollection<DeviceItem> Items { get; }

    public DevicesReadModel(PingMonitor pingMonitor)
    {
        _pingMonitor = pingMonitor;
        Items = new ObservableCollection<DeviceItem>();
        Items.SubscribersAvailable += OnSubscribersAvailable;
    }

    private void OnSubscribersAvailable(bool available)
    {
        if (available)
            _pingMonitor.Subscribe();
        else
            _pingMonitor.Unsubscribe();
    }
}
```

The Blazor view simply binds to the collection. When `<ObservableForEach>` (or
`<Observable>`) subscribes to `Items.CollectionChanged`, the read model detects it
and starts its services. When the component disposes, it unsubscribes, and the
read model stops its services. The view has zero knowledge of the background
services:

```razor
@* No OnInitialized, no Dispose, no IDisposable. *@
@* ObservableForEach subscribes to CollectionChanged => services start automatically. *@

<ObservableForEach ItemSource="@ReadModel.Items"
                   IsNotifyPropertyChangedEnabled="true"
                   Context="device">
    <tr>
        <td>@device.Name</td>
        <td>@device.PingMs ms</td>
    </tr>
</ObservableForEach>
```

### When to Use

Use `ModelingEvolution.Observable.ObservableCollection<T>` instead of the system
`ObservableCollection<T>` when:

- A collection backs expensive background work (polling, pinging, event hooks)
  that should only run while the data is being displayed
- You want the read model to own its service lifecycle instead of leaking it to
  every consuming view
- Multiple views may observe the same collection and the services should
  ref-count correctly (start on first viewer, stop when last viewer leaves)

### API

```csharp
namespace ModelingEvolution.Observable;

public class ObservableCollection<T> : Collection<T>, INotifyCollectionChanged, INotifyPropertyChanged
{
    // Raised on 0->1 (true) and 1->0 (false) CollectionChanged subscriber transitions.
    public event Action<bool>? SubscribersAvailable;

    // Everything else is identical to System.Collections.ObjectModel.ObservableCollection<T>.
}
```

### Sorted Insertion

`ObservableCollection<T>` supports maintaining sorted order via binary search:

```csharp
// Insert maintaining sorted order — uses IComparable<T> by default.
var items = new ObservableCollection<DeviceTypeInfo>();
items.InsertSorted(newItem);

// Or provide a custom comparer.
items.InsertSorted(newItem, Comparer<DeviceTypeInfo>.Create((a, b) => a.Name.CompareTo(b.Name)));
```

`BinarySearch` follows the same convention as `List<T>.BinarySearch`: it returns
the zero-based index of the item if found, or the bitwise complement (`~index`)
of the insertion point if not found.

```csharp
int index = items.BinarySearch(target);
if (index < 0)
{
    int insertionPoint = ~index;
    // target not found — insertionPoint is where it would go
}
```

```csharp
// Full signatures
public int BinarySearch(T item, IComparer<T>? comparer = null)
public void InsertSorted(T item, IComparer<T>? comparer = null)
```

## ObservableCollectionView\<T\>

Filtered view over an `IList<T>` that implements `INotifyCollectionChanged`.
Supports dynamic `Filter` predicate with automatic `Merge()` on filter change.

### Release note

One Add can now carry several rows; a handler that reads only the first new item misses rows.

Both view types can report a newly visible suffix or an unsorted source range in one `Add` notification.
Read all entries in `NewItems` starting at `NewStartingIndex`. Forward the original event arguments when
wrapping a view so listeners can distinguish a source append from rows revealed by a filter.

## ObservableCollectionView\<TDst, TSrc\>

Transforming + filtering view. Maps `TSrc` to `TDst` (via `IViewFor<TSrc>`)
with optional filtering. Propagates collection change notifications.
It follows its source in place, under a filter too: an item added, moved or replaced in the source stands at its own place among the shown ones.
One item's change runs the filter once, for that item; a filter change, a comparer change and a source reset compare the whole list.
Listeners are told after the view has left its own lock, one change at a time and in order. The view may already be ahead of the change a listener is told of.
`Refresh(item)` says a shown item again when something a list reads of it (its height) changed.

## Live rows of a query

`RowFeed` and `LiveRows` keep the rows a screen shows in step with a table that others write to. The rows stay in the
database; memory holds only what an open screen shows. There is no dependency on a database, an ORM or Blazor.

**1. A stored row** knows its key and the position of its last change. The position is a number that only goes up (the
position in an event stream, a sequence), written in the same transaction as the row. It is not a clock.

```csharp
public sealed record Job(int Key, string Queue, int Priority, long Timestamp) : IStoredRow<int>;
```

**2. The writer publishes** each commit after it is stored: one change per row touched, with the whole new row or `null` when
it is gone. One feed belongs to one read model and lives as long as the writer.

```csharp
var feed = new RowFeed<int, Job>(storedPosition);          // null when nothing is stored yet

await transaction.CommitAsync();
feed.Publish(position, [new(job.Key, job, job.Timestamp), new(goneKey, null, position)]);
```

**3. A question** says which rows it means and in what order, once in SQL and once in C#:

```csharp
public sealed class JobsOfQueue(Database db, string queue) : IRowQuery<Job>
{
    public bool Contains(Job row) => row.Queue == queue;
    public int Compare(Job a, Job b) => (a.Priority, a.Key).CompareTo((b.Priority, b.Key));
    public Task<IReadOnlyList<Job>> ReadAsync(long timestamp, CancellationToken ct)
        => db.QueryAsync<Job>("select * from jobs where queue = @queue and timestamp <= @timestamp", new { queue, timestamp }, ct);
}
```

**4. The view-model of a row** copies what it is given and raises what differs:

```csharp
public sealed class JobView : INotifyPropertyChanged, IRowView<Job>
{
    public int Id { get; private set => Set(ref field, value); }
    public int Priority { get; private set => Set(ref field, value); }
    public void Apply(Job row) { Id = row.Key; Priority = row.Priority; }
    // Set: assign, and raise PropertyChanged when the value differs
}
```

**5. The screen** makes one `LiveRows`, shows a question and disposes it:

```razor
@implements IDisposable

<Observable Source="_jobs" Context="jobs">
    @if (jobs!.Error is { } error)
    {
        <p>@error.Message</p>
    }
    else
    {
        <ObservableForEach ItemSource="jobs.Rows" IsNotifyPropertyChangedEnabled="true" Context="job">
            <p>@job.Id: @job.Priority</p>
        </ObservableForEach>
    }
</Observable>

@code {
    private LiveRows<int, Job, JobView> _jobs = default!;

    protected override Task OnInitializedAsync()
    {
        _jobs = new(Feed, _ => new JobView());
        return _jobs.ShowAsync(new JobsOfQueue(Db, "painting"));
    }

    public void Dispose() => _jobs.Dispose();
}
```

The sample project has this page (`/live-query`), with a dictionary in place of the database.

### What the writer and the question have to keep

- **Publish after the commit, in the order of the commits**, also for a commit that changed no row. A commit published before
  it is stored can be missed.
- **Read from the database written to**, not from a replica that lags behind.
- **`Contains` and `Compare` say the same as the SQL.** No two rows are equal in `Compare`, so it ends with the key. Text sorted
  by the database with collation "C" is compared by ordinal here.
- **A published row equals the row as read back.** Mind types the database rounds, such as times.
- **A row is not changed after it is published or read.** All views share it.

### What a screen gets

- **Every change once.** `ShowAsync` subscribes and gets a position T in the same call, holds what comes, reads the rows up
  to T and applies the rest. A commit is either in the rows read or delivered, never neither and never both.
- **Its own thread.** Rows are applied on the `SynchronizationContext` that is current when `ShowAsync` is called, or on the
  thread pool when there is none, one commit at a time. `Publish` only queues, so a slow screen holds up nobody else.
- **One notice per commit.** `Rows` raises at most one `CollectionChanged` for a commit or a copy: `Add` or `Remove` of adjacent
  rows, `Move`, or `Reset`. An `Add` or `Remove` can carry several rows. A row that changes in its place raises only its own
  properties, and keeps its view-model as long as it is shown.
- **Another question at any time.** The rows before stay, and stay live, until the new ones can be shown. If the question
  throws, the caller gets the exception and nothing else changes. The last call of `ShowAsync` wins; one that was overtaken
  completes quietly.
- **`Error` when it is out of step.** If a view-model throws, no later change is applied and `Error` says why. Show it in place
  of the rows. Another `ShowAsync` starts anew. Other screens are not affected.
- **Nothing after `Dispose`.** The feed then holds no reference to the view.

## A window of live rows

Use `LiveWindow<TKey, TRow, TView>` when a reader needs only the pages around a position. It uses the
same feed, stored rows, view-models and ordering contract as `LiveRows`. A view keeps its identity while
its key stays in the window.

```csharp
var history = new ConversationHistory();
using var window = new LiveWindow<int, Message, MessageView>(history.Feed, _ => new MessageView(), pageSize: 48);
await window.ShowEndAsync(history);
// Report the keys at the edges of the screen's prefetch margin.
await window.ReaderMovedAsync(new ReaderPlace<int>(firstNeeded, lastNeeded, AtEnd: false));
```

`ShowStartAsync(history)` opens the beginning. `ShowAroundAsync(history, message)` opens the pages
around a stored message. Each opening subscribes before reading and uses one timestamp T for its
pages. A move that needs a neighbour takes a fresh T. The window catches up through T before choosing
the boundary key, so a deletion there cannot hide an insertion just inside the next page.

Implement `IPagedRowQuery<TKey, TRow>` on the same store the writer updates.

- For `ReadAsync(PageRequest<TRow>, ct)`, apply the question and `Timestamp <= page.Timestamp`.
  Use the complete sort key as an exclusive boundary. For `Before`, read the nearest smaller rows
  in descending order. For `After`, read the nearest larger rows in ascending order. With a null
  boundary start at the corresponding end. Take at most `page.Limit`, including any look-ahead
  row requested by the window. Never skip by offset.
- For `ReadAsync(keys, ct)`, return the full current rows for those keys. The feed can omit large
  text if the remaining fields suffice for `Contains` and `Compare`. In-range changes share one
  key read per commit. A newer full row takes precedence over its later notice. A missing key waits
  for its deletion notice.
- For `CountAfterAsync(row, ct)`, count matching rows strictly after the row in the same order.
  `NewRows` counts arrivals beyond the last end the reader saw and clears on returning there.

The first and last needed keys include the prefetch margin. A move touching an outer row requests
another page. The window normally keeps two pages at the live end and three in the middle. It can
keep a fourth while the reader needs it. Changes between held rows enter the window. The range is
open at the start while the first page is held and at the end while `HoldsEnd` is true. A row that
leaves the range or the question disappears.

A failed page read goes back to the caller and the previous rows stay live. If a live read or
`Apply` fails, display `Error` in place of the rows. Dispose the window when the reader leaves.
The `LiveList` component handles reader movement, the error display and disposal for you.
