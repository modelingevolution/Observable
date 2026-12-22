using System.Collections.Specialized;
using FluentAssertions;

namespace ModelingEvolution.Observable.Tests;

/// <summary>
/// A list shown through a filter (folded groups, a search) while its source changes: every row stands at its own place, a row that stays is the
/// same object, and a screen bound to the view is told no more than what changed.
/// </summary>
public class ObservableCollectionViewUnderAFilterTests
{
    private sealed class Step(string name)
    {
        public string Name { get; } = name;
        public bool Folded { get; set; }
    }

    private sealed class StepRow(Step source) : IViewFor<Step>, IEquatable<StepRow>
    {
        public Step Source { get; } = source;
        public bool Equals(StepRow? other) => ReferenceEquals(Source, other?.Source);
    }

    private readonly ObservableCollection<Step> _program = new(new List<Step> { new("a"), new("b"), new("c"), new("d"), new("e") });
    private readonly ObservableCollectionView<StepRow, Step> _rows;
    private readonly List<string> _said = [];

    public ObservableCollectionViewUnderAFilterTests()
    {
        _program[1].Folded = true;
        _rows = new ObservableCollectionView<StepRow, Step>(s => new StepRow(s), _program) { Filter = r => !r.Source.Folded };
        ((INotifyCollectionChanged)_rows).CollectionChanged += (_, e) =>
            _said.Add($"{e.Action} {(e.Action == NotifyCollectionChangedAction.Remove ? e.OldStartingIndex : e.NewStartingIndex)}");
        Shown().Should().Be("a c d e", "b is folded away");
    }

    private string Shown() => string.Join(' ', _rows.Select(r => r.Source.Name));

    [Fact]
    public void A_step_added_between_two_shown_steps_stands_between_them()
    {
        var c = _rows[1];

        _program.Insert(3, new Step("new"));

        Shown().Should().Be("a c new d e");
        _rows[1].Should().BeSameAs(c);
        _said.Should().Equal("Add 2");
    }

    [Fact]
    public void A_step_added_inside_the_fold_changes_nothing_on_the_screen()
    {
        _program.Insert(2, new Step("hidden") { Folded = true });

        Shown().Should().Be("a c d e");
        _said.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, 3, "c d a e", "Move 2")]
    [InlineData(4, 0, "e a c d", "Move 0")]
    [InlineData(2, 3, "a d c e", "Move 2")]
    public void A_step_moved_moves_its_own_row_and_says_one_move(int from, int to, string shown, string said)
    {
        var moved = _rows.Single(r => ReferenceEquals(r.Source, _program[from]));

        _program.Move(from, to);

        Shown().Should().Be(shown);
        _rows.Should().ContainSingle(r => ReferenceEquals(r, moved), "the row is the same object at its new place");
        _said.Should().Equal(said);
    }

    [Fact]
    public void A_step_moved_inside_the_fold_or_past_a_folded_one_says_nothing()
    {
        _program.Move(1, 4);
        _program.Move(4, 1);
        _program.Move(0, 1);

        Shown().Should().Be("a c d e");
        _said.Should().BeEmpty();
    }

    [Fact]
    public void Another_steps_change_finds_its_place_by_what_is_shown_not_by_what_the_filter_would_say_now()
    {
        _program[0].Folded = true;   // the filter is not set again yet: a is still shown

        _program.RemoveAt(3);
        _program.Insert(3, new Step("D"));

        Shown().Should().Be("a c D e");
        _said.Should().Equal("Remove 2", "Add 2");
    }

    [Fact]
    public void The_last_shown_step_goes_while_folded_ones_remain_and_a_new_one_stands_alone()
    {
        for (var i = 0; i < 4; i++) _program.RemoveAt(i == 0 ? 0 : 1);
        Shown().Should().BeEmpty("only b is left, folded");

        _program.Add(new Step("f"));

        Shown().Should().Be("f");
        _program.Select(s => s.Name).Should().Equal("b", "f");
    }

    [Fact]
    public void A_screen_that_changes_the_program_while_it_is_told_of_a_fold_ends_with_the_program_as_it_is()
    {
        NotifyCollectionChangedEventHandler? once = null;
        once = (_, _) =>
        {
            ((INotifyCollectionChanged)_rows).CollectionChanged -= once;
            _program[4] = new Step("E");
        };
        ((INotifyCollectionChanged)_rows).CollectionChanged += once;

        _rows.Filter = r => r.Source.Name is not "c" and not "b";

        Shown().Should().Be("a d E");
    }

    /// <summary>Any mix of edits, folds and orders: the view is the program filtered and sorted, and a screen that only follows what it is told
    /// holds the same rows.</summary>
    [Theory]
    [InlineData(1), InlineData(2), InlineData(3), InlineData(4), InlineData(5), InlineData(6), InlineData(7), InlineData(8)]
    public void After_any_mix_of_changes_the_view_and_a_screen_that_follows_it_hold_the_right_rows(int seed)
    {
        var random = new Random(seed);
        var screen = _rows.ToList();
        var sorted = false;
        ((INotifyCollectionChanged)_rows).CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset) screen = _rows.ToList();
            if (e.OldItems is { } gone) screen.RemoveRange(e.OldStartingIndex, gone.Count);
            if (e.NewItems is { } come) screen.InsertRange(e.NewStartingIndex, come.Cast<StepRow>());
        };
        for (var i = 0; i < 1500; i++)
        {
            var count = _program.Count;
            var at = count == 0 ? 0 : random.Next(count);
            var step = new Step($"{(char)('a' + random.Next(6))}{i}") { Folded = random.Next(3) == 0 };
            switch (random.Next(count == 0 ? 1 : 10))
            {
                case 0 or 1 or 2: _program.Insert(random.Next(count + 1), step); break;
                case 3 or 4: _program.RemoveAt(at); break;
                case 5: _program.Move(at, random.Next(count)); break;
                case 6: _program[at] = step; break;
                case 7:
                    _program[at].Folded = !_program[at].Folded;
                    _program[at] = _program[at];
                    break;
                case 8:
                    for (var k = 0; k < count; k++) _program[k].Folded = random.Next(3) == 0;
                    _rows.Filter = r => !r.Source.Folded;
                    break;
                default:
                    if (random.Next(20) == 0) _program.Clear();
                    sorted = !sorted;
                    _rows.Comparer = sorted ? Comparer<StepRow>.Create((x, y) => x.Source.Name[0].CompareTo(y.Source.Name[0])) : null!;
                    break;
            }
            var right = _program.Where(s => !s.Folded);
            _rows.Select(r => r.Source).Should().Equal(sorted ? right.OrderBy(s => s.Name[0]) : right, "change {0}", i);
            screen.Should().Equal(_rows, ReferenceEquals, "what was said adds up to the view, change {0}", i);
        }
    }

    [Fact]
    public void A_step_replaced_is_replaced_at_its_place()
    {
        _program[3] = new Step("D");

        Shown().Should().Be("a c D e");
        _said.Should().Equal("Replace 2");
    }

    [Fact]
    public void Unfolding_brings_the_row_back_at_its_place()
    {
        _program[1].Folded = false;

        _rows.Filter = _rows.Filter;

        Shown().Should().Be("a b c d e");
        _said.Should().Equal("Add 1");
    }

    [Fact]
    public void A_step_the_source_replaces_by_itself_is_said_again()
    {
        var d = _rows[2];

        _program[3] = _program[3];

        _rows[2].Should().BeSameAs(d);
        _said.Should().Equal("Replace 2");
    }

    [Fact]
    public void A_row_said_again_is_the_same_row_at_its_place()
    {
        var d = _rows[2];

        _rows.Refresh(d);

        _rows[2].Should().BeSameAs(d);
        _said.Should().Equal("Replace 2");
    }

    [Fact]
    public void Another_program_loaded_into_the_source_is_shown_through_the_same_filter()
    {
        _program.Clear();
        _program.Add(new Step("x"));
        _program.Add(new Step("y") { Folded = true });
        _program.Add(new Step("z"));

        Shown().Should().Be("x z");
    }

    [Fact]
    public void A_step_that_stands_twice_and_loses_one_copy_keeps_the_other_and_its_neighbours()
    {
        _program.Insert(1, _program[0]);
        Shown().Should().Be("a a c d e");

        _program.RemoveAt(0);

        Shown().Should().Be("a c d e");
    }

    [Fact]
    public void One_step_added_to_a_thousand_asks_the_filter_once()
    {
        var program = new ObservableCollection<Step>(Enumerable.Range(0, 1000).Select(i => new Step($"s{i}")));
        var asked = 0;
        using var rows = new ObservableCollectionView<StepRow, Step>(s => new StepRow(s), program) { Filter = _ => ++asked > 0 };
        asked = 0;

        program.Insert(500, new Step("new"));

        asked.Should().Be(1, "only the new step is in question");
        rows[500].Source.Name.Should().Be("new");
    }

    [Fact]
    public void One_step_changed_allocates_nothing_that_grows_with_the_list()
    {
        static long BytesOfOneMove(int count)
        {
            var program = new ObservableCollection<Step>(Enumerable.Range(0, count).Select(i => new Step("s")));
            using var rows = new ObservableCollectionView<StepRow, Step>(s => new StepRow(s), program) { Filter = r => !r.Source.Folded };
            program.Move(1, count - 2);   // the first one compiles
            var before = GC.GetAllocatedBytesForCurrentThread();
            program.Move(1, count - 2);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        BytesOfOneMove(10_000).Should().BeLessThan(2 * BytesOfOneMove(1_000), "ten times the steps, the same notice; only the list's own tree is a little deeper");
    }

    [Fact]
    public void A_filter_that_fails_once_leaves_the_list_right_after_the_next_change()
    {
        var fails = false;
        _rows.Filter = r => fails ? throw new InvalidOperationException("the filter failed") : !r.Source.Folded;
        fails = true;
        _program.Invoking(p => p.Insert(1, new Step("x"))).Should().Throw<InvalidOperationException>();
        fails = false;

        _program.Add(new Step("y"));

        Shown().Should().Be("a x c d e y");
    }

    public static TheoryData<string, string, string> AfterAFailure()
    {
        var rows = new TheoryData<string, string, string>();
        foreach (var failing in (string[])["filter", "converter"])
        {
            rows.Add(failing, "add at the end", "a x c y");
            rows.Add(failing, "remove the last", "a x");
            rows.Add(failing, "another filter", "a x b");
            rows.Add(failing, "another filter, add at the end", "a x b y");
            rows.Add(failing, "clear, add at the end", "y");
        }
        return rows;
    }

    [Theory]
    [MemberData(nameof(AfterAFailure))]
    public void After_a_filter_or_a_converter_failed_on_an_added_step_the_next_change_shows_the_program_as_it_is(string failing, string then, string shown)
    {
        // Given: "x" is added, and the filter or the converter throws on it.
        var fails = true;
        var program = new ObservableCollection<Step>(new List<Step> { new("a"), new("b"), new("c") });
        StepRow Convert(Step s) => fails && failing == "converter" && s.Name == "x" ? throw new InvalidOperationException("no row") : new StepRow(s);
        using var rows = new ObservableCollectionView<StepRow, Step>(Convert, program);
        rows.Filter = r => fails && failing == "filter" && r.Source.Name == "x" ? throw new InvalidOperationException("no answer") : r.Source.Name != "b";
        program.Invoking(p => p.Insert(1, new Step("x"))).Should().Throw<InvalidOperationException>();
        fails = false;

        // When
        foreach (var change in then.Split(", "))
        {
            if (change == "add at the end") program.Add(new Step("y"));
            else if (change == "remove the last") program.RemoveAt(program.Count - 1);
            else if (change == "clear") program.Clear();
            else rows.Filter = r => r.Source.Name != "c";
        }

        // Then
        string.Join(' ', rows.Select(r => r.Source.Name)).Should().Be(shown);
    }

    private sealed class Said : System.Collections.ObjectModel.ObservableCollection<Step>
    {
        public void Reset() => OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));

        public void ResetInReverse()
        {
            ((List<Step>)Items).Reverse();
            Reset();
        }
    }

    [Fact]
    public void Each_reset_of_the_source_asks_the_filter_again_though_the_steps_are_the_same()
    {
        var program = new Said { new("a"), new("b"), new("c") };
        using var rows = new ObservableCollectionView<StepRow, Step>(s => new StepRow(s), program) { Filter = r => !r.Source.Folded };

        program[0].Folded = true;
        program.Reset();
        rows.Select(r => r.Source.Name).Should().Equal("b", "c");
        program[1].Folded = true;
        program.Reset();

        rows.Select(r => r.Source.Name).Should().Equal("c");
    }

    [Fact]
    public void A_filter_set_before_the_view_has_heard_of_a_change_shows_it_once()
    {
        ObservableCollectionView<StepRow, Step>? rows = null;
        var fails = true;
        var program = new ObservableCollection<Step>(new List<Step> { new("a"), new("b") });
        // Listens before the view does: the source has the step already, the view is told of it afterwards.
        ((INotifyCollectionChanged)program).CollectionChanged += (_, _) =>
        {
            if (!fails) rows!.Filter = r => r.Source.Name != "b";
        };
        rows = new ObservableCollectionView<StepRow, Step>(s => new StepRow(s), program);
        rows.Filter = r => fails && r.Source.Name == "x" ? throw new InvalidOperationException("no answer") : true;
        program.Invoking(p => p.Add(new Step("x"))).Should().Throw<InvalidOperationException>();
        fails = false;

        program.Add(new Step("y"));

        rows.Select(r => r.Source.Name).Should().Equal("a", "x", "y");
        rows.Dispose();
    }

    [Fact]
    public void An_order_set_or_removed_is_said_once_for_the_whole_list_and_keeps_the_rows()
    {
        var rows = _rows.ToList();

        _rows.SortBy(r => r.Source.Name, descending: true);

        _rows.Should().Equal(Enumerable.Reverse(rows), ReferenceEquals, "the same rows, in the order set, b still folded away");
        _said.Should().Equal("Reset -1");

        _said.Clear();
        _rows.Comparer = null!;

        _rows.Should().Equal(rows, ReferenceEquals, "the same rows, in the program's order");
        _said.Should().Equal("Reset -1");
    }

    [Fact]
    public void A_reset_of_the_source_is_said_once_for_the_whole_list_and_keeps_the_rows()
    {
        var program = new Said { new("a"), new("b") { Folded = true }, new("c"), new("d") };
        using var view = new ObservableCollectionView<StepRow, Step>(s => new StepRow(s), program) { Filter = r => !r.Source.Folded };
        var rows = view.ToList();
        var said = new List<NotifyCollectionChangedAction>();
        view.CollectionChanged += (_, e) => said.Add(e.Action);

        program.ResetInReverse();

        view.Should().Equal(Enumerable.Reverse(rows), ReferenceEquals, "the same rows, in the program's new order");
        said.Should().Equal(NotifyCollectionChangedAction.Reset);
    }

    [Fact]
    public void A_step_added_to_a_sorted_list_stands_after_its_equals_before_it_in_the_program()
    {
        _rows.SortBy(r => r.Source.Name[0]);

        _program.Insert(4, new Step("c2"));
        _program.Insert(0, new Step("c0"));

        Shown().Should().Be("a c0 c c2 d e");
    }

    [Fact]
    public void A_screen_that_folds_while_it_is_told_of_a_change_is_told_of_the_fold_after_it()
    {
        ((INotifyCollectionChanged)_rows).CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add) _rows.Filter = r => r.Source.Name is not "c" and not "b";
        };

        _program.Add(new Step("f"));

        Shown().Should().Be("a d e f");
        _said.Should().Equal("Add 4", "Remove 1");
    }

    /// <summary>A screen may take its time over a change; no other thread waits for it, and it is told of theirs afterwards.</summary>
    [Fact]
    public async Task While_a_screen_is_told_of_a_fold_another_thread_can_add_a_step()
    {
        using var told = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        ((INotifyCollectionChanged)_rows).CollectionChanged += (_, e) =>
        {
            if (e.Action != NotifyCollectionChangedAction.Remove) return;
            told.Set();
            go.Wait(TimeSpan.FromSeconds(20));
        };
        var folding = Task.Run(() => _rows.Filter = r => r.Source.Name is not "c" and not "b");
        told.Wait(TimeSpan.FromSeconds(20)).Should().BeTrue();

        var adding = Task.Run(() => _program.Add(new Step("f")));
        var added = await Task.WhenAny(adding, Task.Delay(TimeSpan.FromSeconds(10))) == adding;
        go.Set();
        await Task.WhenAll(folding, adding);

        added.Should().BeTrue("the screen is told with no lock of the list held");
        Shown().Should().Be("a d e f");
        _said.Should().Equal("Remove 1", "Add 3");
    }

    /// <summary>One listener of the program waits for the page's thread (it writes there); that thread is folding, or opening a second list.</summary>
    [Fact]
    public async Task A_listener_of_the_program_may_wait_for_the_thread_that_folds_or_opens_a_list()
    {
        var page = Task.CompletedTask;
        var done = false;
        ((INotifyCollectionChanged)_program).CollectionChanged += (_, _) =>
        {
            page = Task.Run(() =>
            {
                _rows.Filter = r => r.Source.Name is not "c" and not "b";
                using var second = new ObservableCollectionView<StepRow, Step>(s => new StepRow(s), _program);
                second.Select(r => r.Source.Name).Should().Equal("a", "b", "c", "d", "e", "f");
            });
            done = page.Wait(TimeSpan.FromSeconds(10));
        };

        await Task.Run(() => _program.Add(new Step("f")));
        await page;

        done.Should().BeTrue("neither takes the program's own lock, which its writer holds");
        Shown().Should().Be("a d e f");
    }

    [Fact]
    public async Task A_list_opened_while_another_thread_edits_shows_the_program_as_it_ends()
    {
        for (var round = 0; round < 200; round++)
        {
            var program = new ObservableCollection<Step>(Enumerable.Range(0, 50).Select(i => new Step($"s{i}")));
            var editing = Task.Run(() =>
            {
                for (var i = 0; i < 40; i++)
                {
                    program.Insert(i, new Step($"n{i}"));
                    program.Move(i, 0);
                    if (i % 2 == 0) program.RemoveAt(program.Count - 1);
                }
            });
            using var rows = new ObservableCollectionView<StepRow, Step>(s => new StepRow(s), program);
            await editing;

            rows.Select(r => r.Source).Should().Equal(program);
        }
    }

    [Fact]
    public void A_screen_that_starts_to_listen_while_a_change_is_being_told_is_not_told_of_what_it_read()
    {
        var late = new List<string>();
        NotifyCollectionChangedEventHandler? first = null;
        first = (_, _) =>
        {
            ((INotifyCollectionChanged)_rows).CollectionChanged -= first;
            _program.Add(new Step("g"));   // waits its turn: "f" is being told
            ((INotifyCollectionChanged)_rows).CollectionChanged += (_, e) => late.Add($"{e.Action} {e.NewStartingIndex}");
        };
        ((INotifyCollectionChanged)_rows).CollectionChanged += first;

        _program.Add(new Step("f"));
        _program.Add(new Step("h"));

        late.Should().Equal("Add 6");
    }

    [Fact]
    public async Task While_one_thread_edits_and_another_folds_no_row_is_ever_shown_twice_and_the_end_is_right()
    {
        var twice = 0;
        ((INotifyCollectionChanged)_rows).CollectionChanged += (_, _) =>
        {
            var shown = _rows.ToList();   // read once: the other thread goes on meanwhile
            if (shown.Distinct().Count() != shown.Count) Interlocked.Increment(ref twice);
        };
        var fold = _program[1];
        var editing = Task.Run(() =>
        {
            for (var i = 0; i < 400; i++)
            {
                _program.Insert(i % _program.Count, new Step($"n{i}"));
                if (i % 3 == 0) _program.Move(0, _program.Count - 1);
                if (i % 5 == 0 && !ReferenceEquals(_program[2], fold)) _program.RemoveAt(2);
            }
        });
        while (!editing.IsCompleted)
        {
            fold.Folded = !fold.Folded;
            _rows.Filter = r => !r.Source.Folded;
        }
        await editing;
        _rows.Filter = r => !r.Source.Folded;

        twice.Should().Be(0);
        _rows.Select(r => r.Source).Should().Equal(_program.Where(s => !s.Folded));
    }
}
