using ModelingEvolution.Observable;

namespace ModelingEvolution.Observable.MudBlazorSample;

internal sealed record Message(int Key, bool Mine, string? Text, long Timestamp) : IStoredRow<int>;

internal sealed class MessageView : IRowView<Message>
{
    public int Id { get; private set; }
    public bool Mine { get; private set; }
    public string Text { get; private set; } = "";

    public void Apply(Message row)
    {
        Id = row.Key;
        Mine = row.Mine;
        Text = row.Text!;
    }
}

// One conversation per page. The page's events and reads run on the same context.
internal sealed class ConversationHistory : IPagedRowQuery<int, Message>
{
    private readonly Dictionary<int, Message> _messages = [];
    public RowFeed<int, Message> Feed { get; } = new(null);

    public ConversationHistory()
    {
        for (var day = 1; day <= 30; day++)
        {
            var subject = Subjects[(day - 1) % Subjects.Length];
            Add(false, $"Day {day} of the sketchbook challenge. How about drawing {subject}?");
            Add(true, "Before breakfast or after?");
            Add(false, "Before. The shadows will still be long enough to show the shapes. Leave a strip of white paper for the brightest part.");
            Add(true, "I’ll take the small notebook.");
            Add(false, "And just one pencil?");
            Add(true, "Yes. I want to try the same view twice, once in a minute and once in ten. Then we can compare the details that made it into both sketches.");
            Add(false, "Good idea. Meet at the gate?");
            Add(true, "See you there!");
        }
    }

    private static readonly string[] Subjects =
        ["a bridge", "a row of bicycles", "the old oak", "the pond", "our boots", "the market stalls", "the boats"];

    public Message Middle => _messages[_messages.Count / 2];

    public void Reply() => Add(false, $"I’ve got another idea. Let’s draw {Subjects[_messages.Count % Subjects.Length]} next.");

    private void Add(bool mine, string text)
    {
        var id = _messages.Count + 1;
        var message = new Message(id, mine, text, id);
        _messages.Add(id, message);
        // Only the key and ordering fields travel on the feed. A held message gets its text from the key read.
        Feed.Publish(id, [new(id, message with { Text = null }, id)]);
    }

    public bool Contains(Message row) => true;
    public int Compare(Message a, Message b) => a.Key.CompareTo(b.Key);

    public Task<IReadOnlyList<Message>> ReadAsync(PageRequest<Message> page, CancellationToken ct)
    {
        var rows = _messages.Values.Where(row => row.Timestamp <= page.Timestamp);
        var ordered = page.Direction == PageDirection.Before
            ? rows.Where(row => page.From is null || row.Key < page.From.Key).OrderByDescending(row => row.Key)
            : rows.Where(row => page.From is null || row.Key > page.From.Key).OrderBy(row => row.Key);
        return Task.FromResult<IReadOnlyList<Message>>(ordered.Take(page.Limit).ToArray());
    }

    public Task<IReadOnlyList<Message>> ReadAsync(IReadOnlyCollection<int> keys, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<Message>>(keys.Where(_messages.ContainsKey).Select(id => _messages[id]).ToArray());

    public Task<int> CountAfterAsync(Message row, CancellationToken ct)
        => Task.FromResult(_messages.Keys.Count(key => key > row.Key));
}
