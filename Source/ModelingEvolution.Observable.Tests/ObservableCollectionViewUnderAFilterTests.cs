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
    public async Task While_one_thread_edits_and_another_folds_no_row_is_ever_shown_twice_and_the_end_is_right()
    {
        var twice = 0;
        ((INotifyCollectionChanged)_rows).CollectionChanged += (_, _) =>
        {
            if (_rows.Distinct().Count() != _rows.Count) Interlocked.Increment(ref twice);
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
