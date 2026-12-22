using System.Collections.Specialized;
using System.Text.Json;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using ModelingEvolution.Observable.Blazor;

namespace ModelingEvolution.Observable.Tests;

/// <summary>
/// The browser holds the rows' heights and computes its own window; the list
/// renders the RANGE the script asks for (<c>RenderRange(first, count)</c>), by an index walk over the items as they are when the request is served,
/// clamped, and answers the range it rendered. The first paint needs no request. The script gets the heights as a runs array (a negative number
/// -c: the next height repeated c times). <see cref="VirtualizedList{TItem}.ScrollToIndexAsync"/> is one script call, completed when its range is
/// answered, with the list's three existing rules. bUnit has no browser: the script's calls are played on the list's JS-invokable object.
/// </summary>
public class VirtualizedRangeTests
{
    private const string Module = "./_content/ModelingEvolution.Observable.Blazor/virtualization.js";
    private const int Overscan = 15;

    public sealed record Row(string Name, double Height) : IVirtualItem, IViewFor<string>
    {
        string IViewFor<string>.Source => Name;
    }

    private static List<Row> Rows(int count, double height = 48) => [.. Enumerable.Range(0, count).Select(i => new Row($"r{i}", height))];

    private static readonly RenderFragment<Row> Fragment = row => b =>
    {
        b.OpenElement(0, "div");
        b.AddAttribute(1, "class", "card");
        b.AddAttribute(2, "data-id", row.Name);
        b.CloseElement();
    };

    private static BunitContext Context(out BunitJSModuleInterop module)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        module = ctx.JSInterop.SetupModule(Module);
        module.Mode = JSRuntimeMode.Loose;
        return ctx;
    }

    private static IRenderedComponent<ObservableForEach<Row>> Render(BunitContext ctx, IReadOnlyList<Row> rows)
        => ctx.Render<ObservableForEach<Row>>(b =>
        {
            b.OpenComponent<ObservableForEach<Row>>(0);
            b.AddAttribute(1, nameof(ObservableForEach<Row>.ItemSource), rows);
            b.AddAttribute(2, nameof(ObservableForEach<Row>.Mode), ObservableForEachMode.Virtualized);
            b.AddAttribute(3, nameof(ObservableForEach<Row>.ChildContent), Fragment);
            b.AddAttribute(4, "OverscanCount", Overscan);
            b.CloseComponent();
        });

    private static List<string> Ids(IRenderedComponent<ObservableForEach<Row>> cut)
        => cut.FindAll("div.card").Select(e => e.GetAttribute("data-id")!).ToList();

    private static JSRuntimeInvocation Init(BunitJSModuleInterop module) => module.Invocations.Where(i => i.Identifier == "init").Last();

    // Plays the script's ask: the list's JS-invokable RenderRange(first, count); returns its answer.
    private static object? RenderRange(BunitJSModuleInterop module, IRenderedComponent<ObservableForEach<Row>> cut, int first, int count)
    {
        var reference = Init(module).Arguments[0]!;
        var interop = reference.GetType().GetProperty("Value")!.GetValue(reference)!;
        var method = interop.GetType().GetMethod("RenderRange")!;
        return cut.InvokeAsync(() => method.Invoke(interop, [first, count])).GetAwaiter().GetResult();
    }

    private static (int First, int Count) FirstAndCount(object? answer)
    {
        var t = answer!.GetType();
        return ((int)t.GetProperty("First")!.GetValue(answer)!, (int)t.GetProperty("Count")!.GetValue(answer)!);
    }

    [Fact]
    public void The_first_paint_draws_the_first_range_with_no_request_and_hands_the_script_the_heights_the_overscan_and_that_range()
    {
        using var ctx = Context(out var module);
        var cut = Render(ctx, Rows(1001));

        Ids(cut).Should().HaveCount(100 + 2 * Overscan, "the first paint, as today: 100 items and the overscan on each side");
        var init = Init(module);
        init.Arguments[3].Should().BeEquivalentTo(new double[] { -1001, 48 }, "the heights as a runs array: 1001 rows of 48");
        init.Arguments[4].Should().Be(Overscan);
        FirstAndCount(init.Arguments[5]).Should().Be((0, 100 + 2 * Overscan), "the range the first paint drew");
    }

    [Fact]
    public void The_heights_reach_the_script_as_a_runs_array()
    {
        using var ctx = Context(out var module);
        var rows = new List<Row>();
        rows.AddRange(Rows(1000, 40));
        rows.Add(new Row("odd", 41));
        rows.AddRange(Rows(1000, 40).Select(r => r with { Name = "b" + r.Name }));
        Render(ctx, rows);

        Init(module).Arguments[3].Should().BeEquivalentTo(new double[] { -1000, 40, 41, -1000, 40 }, o => o.WithStrictOrdering(),
            "a thousand rows of 40, one of 41, a thousand of 40");
    }

    [Fact]
    public void A_range_asked_is_drawn_and_answered()
    {
        using var ctx = Context(out var module);
        var cut = Render(ctx, Rows(1001));

        var answer = RenderRange(module, cut, 485, 41);

        Ids(cut).Should().Equal(Enumerable.Range(485, 41).Select(i => $"r{i}"), "exactly the range asked");
        FirstAndCount(answer).Should().Be((485, 41), "the answer names the range it rendered");
    }

    [Fact]
    public void A_range_past_the_end_is_clamped_and_the_answer_says_so()
    {
        using var ctx = Context(out var module);
        var cut = Render(ctx, Rows(1001));

        var answer = RenderRange(module, cut, 990, 41);

        Ids(cut).Should().HaveCount(11);
        FirstAndCount(answer).Should().Be((990, 11), "clamped to the list's length");
    }

    [Fact]
    public async Task ScrollToIndex_is_one_script_call_completed_when_it_completes()
    {
        using var ctx = Context(out var module);
        var scroll = module.SetupVoid("scrollToIndex", _ => true);
        var cut = Render(ctx, Rows(1001));
        var list = cut.FindComponent<ModelingEvolution.Observable.Blazor.Virtualization.VirtualizedList<Row>>().Instance;

        var task = cut.InvokeAsync(() => list.ScrollToIndexAsync(600, ModelingEvolution.Observable.Blazor.ScrollAlign.Center));
        module.Invocations.Where(i => i.Identifier == "scrollToIndex").Should().ContainSingle()
            .Which.Arguments.Skip(1).Should().Equal([600, "center"]);
        task.IsCompleted.Should().BeFalse("not before the script says its range is answered");
        scroll.SetVoidResult();
        await task;
    }

    [Fact]
    public async Task A_scroll_asked_before_the_script_has_loaded_is_done_when_it_has()
    {
        using var ctx = Context(out var module);
        var init = module.SetupVoid("init", _ => true);   // left unanswered: the script is still loading
        var cut = Render(ctx, Rows(1001));
        var list = cut.FindComponent<ModelingEvolution.Observable.Blazor.Virtualization.VirtualizedList<Row>>().Instance;

        var early = cut.InvokeAsync(() => list.ScrollToIndexAsync(500));
        var last = cut.InvokeAsync(() => list.ScrollToIndexAsync(600));
        await early.WaitAsync(TimeSpan.FromSeconds(5));
        last.IsCompleted.Should().BeFalse("the row is not in view yet");
        init.SetVoidResult();
        await last.WaitAsync(TimeSpan.FromSeconds(5));

        module.Invocations.Where(i => i.Identifier == "scrollToIndex").Should().ContainSingle("the last asked wins")
            .Which.Arguments.Skip(1).Should().Equal([600, "nearest"]);
    }

    // An unanswered bUnit SetupVoid expires on a timer. Keep both scrolls pending until the test answers.
    private sealed class ScrollModule : IJSRuntime, IJSObjectReference
    {
        private readonly TaskCompletionSource _reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<int> Calls { get; } = [];
        public void Answer() => _reply.SetResult();

        public async ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args)
        {
            if (identifier == "import") return (T)(object)this;
            if (identifier == "scrollToIndex")
            {
                Calls.Add((int)args![1]!);
                await _reply.Task;
            }
            return default!;
        }

        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args)
            => InvokeAsync<T>(identifier, args);

        public ValueTask DisposeAsync() => default;
    }

    [Fact]
    public async Task ScrollToIndex_a_second_call_completes_the_first_the_last_asked_wins()
    {
        using var ctx = new BunitContext();
        var module = new ScrollModule();
        ctx.Services.AddSingleton<IJSRuntime>(module);
        var cut = Render(ctx, Rows(1001));
        var list = cut.FindComponent<ModelingEvolution.Observable.Blazor.Virtualization.VirtualizedList<Row>>().Instance;

        var first = cut.InvokeAsync(() => list.ScrollToIndexAsync(600));
        first.IsCompleted.Should().BeFalse();
        var second = cut.InvokeAsync(() => list.ScrollToIndexAsync(700));

        await first;
        await cut.InvokeAsync(() => module.Calls.Should().Equal(600, 700));
        second.IsCompleted.Should().BeFalse("the last asked waits for its own answer");
        module.Answer();
        await second;
    }

    [Fact]
    public async Task ScrollToIndex_a_dispose_completes_a_waiting_call_quietly_and_a_call_after_dispose_returns_at_once()
    {
        using var ctx = Context(out var module);
        module.SetupVoid("scrollToIndex", _ => true);   // left unanswered
        var cut = Render(ctx, Rows(1001));
        var list = cut.FindComponent<ModelingEvolution.Observable.Blazor.Virtualization.VirtualizedList<Row>>().Instance;
        var waiting = cut.InvokeAsync(() => list.ScrollToIndexAsync(600));

        await cut.InvokeAsync(() => list.DisposeAsync().AsTask());

        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        await list.ScrollToIndexAsync(10).WaitAsync(TimeSpan.FromSeconds(5));
    }

    // ---- a change of the rows reaches the script as the collection's own notice ----

    private static List<string> Diffs(BunitJSModuleInterop module) => [.. module.Invocations.Where(i => i.Identifier == "diff").Select(i =>
        string.Join(" | ", ((System.Collections.IEnumerable)i.Arguments[1]!).Cast<object>().Select(d =>
        {
            object Of(string name) => d.GetType().GetProperty(name)!.GetValue(d)!;
            return $"at {Of("At")} remove {Of("Remove")} insert [{string.Join(",", (double[])Of("Insert"))}]";
        })))];

    // The gesture, and what it asked the page to do after it (the render, the send), done.
    private static async Task Gesture(IRenderedComponent<ObservableForEach<Row>> cut, Action gesture)
    {
        await cut.InvokeAsync(gesture);
        await cut.InvokeAsync(() => { });
    }

    [Fact]
    public async Task A_row_inserted_is_told_to_the_script_where_it_stands()
    {
        using var ctx = Context(out var module);
        var rows = new ObservableCollection<Row>(Rows(1001));
        var cut = Render(ctx, rows);

        await Gesture(cut, () => rows.Insert(5, new Row("new", 56)));

        Diffs(module).Should().Equal("at 5 remove 0 insert [56]");
        Ids(cut)[5].Should().Be("new");
    }

    [Fact]
    public async Task FollowEnd_marks_only_adds_even_when_a_move_inserts_at_the_end()
    {
        using var ctx = Context(out var module);
        var rows = new ObservableCollection<Row>(Rows(1001));
        var cut = Render(ctx, rows);
        cut.Render(p => p.Add(x => x.FollowEnd, true));

        await Gesture(cut, () =>
        {
            rows.Move(0, rows.Count - 1);
            rows.Add(new Row("new", 56));
        });

        var diff = module.Invocations.Single(i => i.Identifier == "diff");
        var splices = JsonSerializer.SerializeToElement(diff.Arguments[1], JsonSerializerOptions.Web);
        splices.EnumerateArray().Select(s => s.TryGetProperty("followEnd", out var follow) && follow.GetBoolean())
            .Should().Equal(false, false, true);
    }

    [Fact]
    public async Task FollowEnd_ignores_an_insert_before_a_hidden_tail_and_the_tail_becoming_visible()
    {
        using var ctx = Context(out var module);
        var source = new ObservableCollection<Row>(Rows(3));
        using var view = new ObservableCollectionView<Row>(source) { Filter = row => row.Name != "r2" };
        var cut = Render(ctx, view);
        cut.Render(p => p.Add(x => x.FollowEnd, true));

        await Gesture(cut, () =>
        {
            source.Insert(2, new Row("inserted", 56));
            view.Filter = null!;
        });

        var splices = module.Invocations.Where(i => i.Identifier == "diff")
            .SelectMany(i => JsonSerializer.SerializeToElement(i.Arguments[1], JsonSerializerOptions.Web).EnumerateArray())
            .ToArray();
        splices.Select(s => s.GetProperty("at").GetInt32()).Should().Equal(2, 3);
        splices.Any(s => s.TryGetProperty("followEnd", out _)).Should().BeFalse();
    }

    [Fact]
    public async Task FollowEnd_keeps_both_appends_when_the_source_is_ahead_of_its_notices()
    {
        using var ctx = Context(out var module);
        var source = new ObservableCollection<string> { "a" };
        using var projection = new ObservableCollectionView<Row, string>(name => new Row(name, 48), source);
        // Count is delivered while the first Add is still queued. Queue the second Add behind it.
        projection.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(projection.Count) && projection.Count == 2) source.Add("c");
        };
        var deliveries = new List<(int At, int Count)>();
        projection.CollectionChanged += (_, e) => deliveries.Add((e.NewStartingIndex, projection.Count));
        using var view = new ObservableCollectionView<Row>(projection);
        var cut = Render(ctx, view);
        cut.Render(p => p.Add(x => x.FollowEnd, true));

        await Gesture(cut, () => source.Add("b"));

        deliveries.Should().Equal((1, 3), (2, 3));
        var splices = module.Invocations.Where(i => i.Identifier == "diff")
            .SelectMany(i => JsonSerializer.SerializeToElement(i.Arguments[1], JsonSerializerOptions.Web).EnumerateArray())
            .ToArray();
        splices.Select(s => s.GetProperty("at").GetInt32()).Should().Equal(1, 2);
        splices.Select(s => s.TryGetProperty("followEnd", out var follow) && follow.GetBoolean()).Should().Equal(true, true);
    }

    private sealed class RangeSource : List<string>, INotifyCollectionChanged
    {
        public event NotifyCollectionChangedEventHandler? CollectionChanged;

        public void AppendRows(params string[] rows)
        {
            int at = Count;
            AddRange(rows);
            CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, rows, at));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Nested_views_keep_one_range_and_its_origin_when_rows_appear_at_the_end(bool filterProjection)
    {
        using var ctx = Context(out var module);
        var source = new RangeSource { "a", "b", "c" };
        using var first = new ObservableCollectionView<string>(source);
        using var projection = new ObservableCollectionView<Row, string>(name => new Row(name, 48), first);
        if (filterProjection) projection.Filter = row => row.Name == "a";
        else first.Filter = name => name == "a";
        using var last = new ObservableCollectionView<Row>(projection);
        var cut = Render(ctx, last);
        cut.Render(p => p.Add(x => x.FollowEnd, true));

        await Gesture(cut, () =>
        {
            if (filterProjection) projection.Filter = null!;
            else first.Filter = null!;
        });
        await Gesture(cut, () => source.AppendRows("d", "e"));

        var splices = module.Invocations.Where(i => i.Identifier == "diff")
            .SelectMany(i => JsonSerializer.SerializeToElement(i.Arguments[1], JsonSerializerOptions.Web).EnumerateArray())
            .ToArray();
        splices.Select(s => s.GetProperty("at").GetInt32()).Should().Equal(1, 3);
        splices.Select(s => s.GetProperty("insert").GetRawText()).Should().Equal("[-2,48]", "[-2,48]");
        splices.Select(s => s.TryGetProperty("followEnd", out var follow) && follow.GetBoolean()).Should().Equal(false, true);
        Ids(cut).Should().Equal("a", "b", "c", "d", "e");
    }

    [Fact]
    public async Task A_fold_of_many_rows_is_one_render_and_one_message()
    {
        using var ctx = Context(out var module);
        var rows = new ObservableCollection<Row>(Rows(1001));
        var cut = Render(ctx, rows);

        async Task<int> RendersOf(Action gesture)
        {
            var before = cut.RenderCount;
            await Gesture(cut, gesture);
            return cut.RenderCount - before;
        }

        var one = await RendersOf(() => rows.RemoveAt(100));
        var many = await RendersOf(() => { for (var i = 0; i < 499; i++) rows.RemoveAt(100); });
        await Gesture(cut, () => { for (var i = 0; i < 500; i++) rows.Insert(100 + i, new Row($"b{i}", 48)); });

        many.Should().Be(one, "a gesture that takes many rows is drawn as often as one that takes one");
        Diffs(module).Should().Equal("at 100 remove 1 insert []", string.Join(" | ", Enumerable.Repeat("at 100 remove 1 insert []", 499)),
            string.Join(" | ", Enumerable.Range(100, 500).Select(i => $"at {i} remove 0 insert [48]")));
    }

    [Fact]
    public async Task A_row_said_again_with_another_height_changes_its_height_and_keeps_its_place()
    {
        using var ctx = Context(out var module);
        var rows = new ObservableCollection<Row>(Rows(1001));
        var cut = Render(ctx, rows);

        await Gesture(cut, () => rows[7] = rows[7] with { Height = 56 });

        Diffs(module).Should().Equal("at 7 remove 1 insert [56]");
    }

    /// <summary>A list emptied and filled again in one gesture: the heights are what the list holds at the end, each row counted once.</summary>
    [Fact]
    public async Task A_list_emptied_and_filled_again_leaves_the_script_with_the_new_rows_each_once()
    {
        using var ctx = Context(out var module);
        var rows = new ObservableCollection<Row>(Rows(1001));
        var cut = Render(ctx, rows);

        await Gesture(cut, () =>
        {
            rows.Clear();
            for (var i = 0; i < 3; i++) rows.Add(new Row($"n{i}", 56));
        });
        await Gesture(cut, () => rows.Add(new Row("n3", 48)));

        Diffs(module).Should().Equal($"at 0 remove {int.MaxValue} insert [-3,56]", "at 3 remove 0 insert [48]");
        Ids(cut).Should().Equal("n0", "n1", "n2", "n3");
    }

    /// <summary>The list alone, with nothing around it that renders for the change: only its own send can meet the script's error.</summary>
    [Fact]
    public async Task A_script_error_in_a_change_reaches_the_renderer()
    {
        using var ctx = Context(out var module);
        module.SetupVoid("diff", _ => true).SetException(new Microsoft.JSInterop.JSException("the script failed"));
        var rows = new ObservableCollection<Row>(Rows(1001));
        var cut = ctx.Render<ModelingEvolution.Observable.Blazor.Virtualization.VirtualizedList<Row>>(p => p
            .Add(x => x.Items, rows).Add(x => x.ChildContent, Fragment));

        await cut.InvokeAsync(() => rows.RemoveAt(0));

        var met = await ctx.Renderer.UnhandledException.WaitAsync(TimeSpan.FromSeconds(5));
        met.Message.Should().Be("the script failed");
    }

    [Fact]
    public void A_null_source_starts_empty_and_accepts_a_full_list()
    {
        using var ctx = Context(out var module);
        var cut = Render(ctx, null!);
        Init(module).Arguments[3].Should().BeEquivalentTo(Array.Empty<double>());

        cut.Render(p => p.Add(x => x.ItemSource, Rows(400)));

        Ids(cut).Take(2).Should().Equal("r0", "r1");
        Diffs(module).Should().Equal($"at 0 remove {int.MaxValue} insert [-400,48]");
    }

    [Fact]
    public void Another_list_handed_in_replaces_every_height()
    {
        using var ctx = Context(out var module);
        var cut = Render(ctx, Rows(1001));

        cut.Render(p => p.Add(x => x.ItemSource, Rows(400)));

        Diffs(module).Should().Equal($"at 0 remove {int.MaxValue} insert [-400,48]");
    }
}
