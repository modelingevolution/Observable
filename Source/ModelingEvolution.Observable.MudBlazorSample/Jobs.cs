using System.ComponentModel;
using System.Runtime.CompilerServices;
using ModelingEvolution.Observable;

namespace ModelingEvolution.Observable.MudBlazorSample;

/// <summary>A stored row. It is replaced as a whole and never changed.</summary>
public sealed record Job(int Key, string Queue, int Priority, int Progress, long Timestamp) : IStoredRow<int>;

/// <summary>
/// The jobs, and the feed of what each commit changed. A dictionary stands in for the database: everything else is as with one.
/// </summary>
public sealed class JobStore
{
    private readonly Lock _database = new();
    private readonly Dictionary<int, Job> _rows = [];

    public static readonly string[] Queues = ["cutting", "painting", "packing"];

    public RowFeed<int, Job> Feed { get; } = new(null);

    /// <summary>One transaction, then its notice. Only one writer calls it, so the notices come in the order of the commits.</summary>
    public void Commit(long position, IReadOnlyList<RowChange<int, Job>> changes)
    {
        lock (_database)
            foreach (var change in changes)
                if (change.Row is { } row) _rows[change.Key] = row;
                else _rows.Remove(change.Key);
        Feed.Publish(position, changes);
    }

    /// <summary>select * from jobs where timestamp &lt;= @timestamp and (@queue is null or queue = @queue)</summary>
    public async Task<IReadOnlyList<Job>> ReadAsync(string? queue, long timestamp, CancellationToken ct)
    {
        await Task.Delay(300, ct);   // a slow query: the rows before stay live meanwhile
        lock (_database)
            return _rows.Values.Where(row => row.Timestamp <= timestamp && (queue is null || row.Queue == queue)).ToList();
    }
}

/// <summary>The jobs of one queue, or of all: the most urgent first.</summary>
public sealed class JobsOfQueue(JobStore store, string? queue) : IRowQuery<Job>
{
    public bool Contains(Job row) => queue is null || row.Queue == queue;

    public int Compare(Job a, Job b) => (a.Priority, a.Key).CompareTo((b.Priority, b.Key));

    public Task<IReadOnlyList<Job>> ReadAsync(long timestamp, CancellationToken ct) => store.ReadAsync(queue, timestamp, ct);
}

/// <summary>The view-model of one job. It copies and decides nothing.</summary>
public sealed class JobView : INotifyPropertyChanged, IRowView<Job>
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public int Id { get; private set => Set(ref field, value); }
    public string Queue { get; private set => Set(ref field, value); } = "";
    public int Priority { get; private set => Set(ref field, value); }
    public int Progress { get; private set => Set(ref field, value); }

    public void Apply(Job row)
    {
        Id = row.Key;
        Queue = row.Queue;
        Priority = row.Priority;
        Progress = row.Progress;
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}

/// <summary>The writer: jobs come, progress, change their queue or priority, and go.</summary>
public sealed class JobWriter(JobStore store) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var random = new Random(1);
        var jobs = new Dictionary<int, Job>();
        long position = -1;
        var next = 1;
        while (!ct.IsCancellationRequested)
        {
            List<RowChange<int, Job>> changes = [];
            if (jobs.Count < 12) Write(new(next++, JobStore.Queues[random.Next(JobStore.Queues.Length)], random.Next(1, 6), 0, 0));
            foreach (var job in jobs.Values.OrderBy(_ => random.Next()).Take(3).ToList())
            {
                if (job.Progress >= 100) Remove(job.Key);
                else if (random.Next(10) == 0) Write(job with { Queue = JobStore.Queues[random.Next(JobStore.Queues.Length)] });
                else if (random.Next(10) == 0) Write(job with { Priority = random.Next(1, 6) });
                else Write(job with { Progress = Math.Min(100, job.Progress + random.Next(5, 20)) });
            }
            store.Commit(position, changes);
            await Task.Delay(200, ct);

            void Write(Job job)
            {
                jobs[job.Key] = job with { Timestamp = ++position };
                changes.RemoveAll(change => change.Key == job.Key);
                changes.Add(new(job.Key, jobs[job.Key], position));
            }

            void Remove(int key)
            {
                jobs.Remove(key);
                changes.Add(new(key, null, ++position));
            }
        }
    }
}
