using System.Runtime.CompilerServices;
using FluentAssertions;

namespace ModelingEvolution.Observable.Tests;

/// <summary>
/// The view keeps ONE converted item per source item for as long as that source item is in the source:
/// a filter change, a comparer change or a merge re-uses it, the converter runs once per source item added,
/// and the kept item is dropped when the source item leaves the source.
///
/// <para>The fault these pin (observed in rocket-welder2): the view re-ran its converter on every filter or
/// comparer change, so a row view-model holding state (a command in flight) was replaced by a fresh one after
/// a search keystroke.</para>
/// </summary>
public class ObservableCollectionViewKeepsConvertedItemsTests
{
    private sealed class Person(string name, int age)
    {
        public string Name { get; } = name;
        public int Age { get; } = age;
    }

    private sealed class PersonRow(Person source) : IViewFor<Person>, IEquatable<PersonRow>
    {
        public Person Source { get; } = source;
        /// <summary>State the row holds (a filter may read it).</summary>
        public bool Shown { get; set; } = true;
        public bool Equals(PersonRow? other) => other != null && ReferenceEquals(Source, other.Source);
        public override bool Equals(object? obj) => Equals(obj as PersonRow);
        public override int GetHashCode() => RuntimeHelpers.GetHashCode(Source);
    }

    /// <summary>Counts how many times the converter ran for each source item and tracks, weakly, the last row it made.</summary>
    private sealed class CountingConverter
    {
        private readonly Dictionary<Person, int> _runs = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Person, WeakReference> _lastRow = new(ReferenceEqualityComparer.Instance);
        public PersonRow Convert(Person p)
        {
            _runs[p] = RunsFor(p) + 1;
            var row = new PersonRow(p);
            _lastRow[p] = new WeakReference(row);
            return row;
        }
        public int RunsFor(Person p) => _runs.GetValueOrDefault(p);
        public WeakReference LastRowFor(Person p) => _lastRow[p];
    }

    private static PersonRow RowOf(IEnumerable<PersonRow> view, Person p) => view.Single(r => ReferenceEquals(r.Source, p));

    [Fact]
    public void A_filter_change_keeps_the_instance_of_an_item_that_stays_visible()
    {
        var anna = new Person("Anna", 30);
        var src = new ObservableCollection<Person>(new List<Person> { anna });
        using var view = new ObservableCollectionView<PersonRow, Person>(p => new PersonRow(p), src);
        view.Filter = p => p.Source.Age > 10;
        var bob = new Person("Bob", 40);
        src.Insert(0, bob); // a filtered view appends it: the view order is no longer the source order
        var annaRow = RowOf(view, anna);
        var bobRow = RowOf(view, bob);

        view.Filter = p => p.Source.Age > 20; // a search keystroke: both stay visible

        RowOf(view, anna).Should().BeSameAs(annaRow);
        RowOf(view, bob).Should().BeSameAs(bobRow, "the row holds state; a filter change must not replace it");
    }

    [Fact]
    public void An_item_filtered_out_and_back_in_gets_the_same_instance()
    {
        var anna = new Person("Anna", 30);
        var src = new ObservableCollection<Person>(new List<Person> { anna, new("Bob", 40) });
        using var view = new ObservableCollectionView<PersonRow, Person>(p => new PersonRow(p), src);
        var annaRow = RowOf(view, anna);

        view.Filter = p => p.Source.Name == "Bob";
        view.Select(r => r.Source.Name).Should().Equal("Bob");
        view.Filter = null;

        RowOf(view, anna).Should().BeSameAs(annaRow);
    }

    [Fact]
    public void A_comparer_change_keeps_the_instances()
    {
        var src = new ObservableCollection<Person>(new List<Person> { new("Carl", 30), new("Anna", 20), new("Bob", 25) });
        using var view = new ObservableCollectionView<PersonRow, Person>(p => new PersonRow(p), src);
        var before = view.ToDictionary(r => r.Source, r => r, ReferenceEqualityComparer.Instance);

        view.SortBy(r => r.Source.Age);
        view.SortBy(r => r.Source.Name, descending: true);
        view.Comparer = null;

        view.Select(r => r.Source.Name).Should().Equal("Carl", "Anna", "Bob");
        foreach (var row in view)
            row.Should().BeSameAs(before[row.Source], "sorting moves rows, it does not recreate them");
    }

    [Fact]
    public void A_source_item_removed_and_added_again_is_converted_again()
    {
        var converter = new CountingConverter();
        var anna = new Person("Anna", 30);
        var src = new ObservableCollection<Person>(new List<Person> { anna });
        using var view = new ObservableCollectionView<PersonRow, Person>(converter.Convert, src);
        var first = RowOf(view, anna);

        src.Remove(anna);
        src.Add(anna);

        RowOf(view, anna).Should().NotBeSameAs(first, "the kept item is dropped when its source item leaves the source");
        converter.RunsFor(anna).Should().Be(2, "once when it came, once when it came back; removing converts nothing");
    }

    [Fact]
    public void The_converter_runs_once_per_source_item_across_many_filter_changes()
    {
        var converter = new CountingConverter();
        var people = new List<Person> { new("Anna", 20), new("Bob", 30), new("Carl", 40) };
        var src = new ObservableCollection<Person>(people);
        using var view = new ObservableCollectionView<PersonRow, Person>(converter.Convert, src);

        for (int i = 0; i < 10; i++)
        {
            int minAge = 10 * (i % 4);
            view.Filter = p => p.Source.Age > minAge;
        }
        view.SortBy(r => r.Source.Age);
        view.Filter = null;

        people.Select(converter.RunsFor).Should().Equal(1, 1, 1);
    }

    [Fact]
    public void Clearing_the_source_drops_the_kept_items()
    {
        var (src, view, row) = ViewWithOneItemFilteredOut();
        using (view)
        {
            Collect();
            row.IsAlive.Should().BeTrue("a filtered-out row is kept while its source item is in the source");

            src.Clear();
            Collect();
            row.IsAlive.Should().BeFalse("a cleared source leaves nothing for the view to keep");
        }
    }

    [Fact]
    public void Removing_a_source_item_removes_its_row_even_when_the_row_no_longer_passes_the_filter()
    {
        var anna = new Person("Anna", 30);
        var src = new ObservableCollection<Person>(new List<Person> { anna, new("Bob", 40) });
        using var view = new ObservableCollectionView<PersonRow, Person>(p => new PersonRow(p), src) { Filter = r => r.Shown };
        RowOf(view, anna).Shown = false; // the row's state changes; nothing re-filters the view

        src.Remove(anna);

        view.Select(r => r.Source.Name).Should().Equal(new[] { "Bob" }, "a removed source item has no row, whatever the filter says now");
    }

    [Fact]
    public void A_row_kept_by_a_merge_racing_a_remove_is_dropped_when_that_merge_ends()
    {
        var (view, src, raceRow) = MergeThatRacesARemove();
        using (view)
        {
            Collect();
            raceRow.IsAlive.Should().BeFalse("the merge re-kept a removed item from its stale snapshot; nothing else would ever drop it");
            GC.KeepAlive(src);
        }
    }

    /// <summary>
    /// Deterministic replay of the race: Merge walks a snapshot of the source; the filter it calls for the
    /// first item removes the second item from the source (what a writer thread does at that moment), so the
    /// removal and its Release run before Merge reaches the removed item in its stale snapshot and Keeps it again.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (ObservableCollectionView<PersonRow, Person>, ObservableCollection<Person>, WeakReference) MergeThatRacesARemove()
    {
        var converter = new CountingConverter();
        var anna = new Person("Anna", 30);
        var bob = new Person("Bob", 40);
        var src = new ObservableCollection<Person>(new List<Person> { anna, bob, new("Carl", 50) });
        var view = new ObservableCollectionView<PersonRow, Person>(converter.Convert, src);
        bool removed = false;

        view.Filter = r =>
        {
            if (!removed && ReferenceEquals(r.Source, anna))
            {
                removed = true;
                src.Remove(bob);
            }
            return !ReferenceEquals(r.Source, bob);
        };

        view.Select(r => r.Source.Name).Should().Equal("Anna", "Carl");
        converter.RunsFor(bob).Should().Be(2, "the merge converted the removed item again: the race happened");
        return (view, src, converter.LastRowFor(bob));
    }

    [Fact]
    public void A_source_item_removed_while_filtered_out_leaves_no_row_behind()
    {
        var (src, view, row) = ViewWithOneItemFilteredOut();
        using (view)
        {
            src.RemoveAt(0);
            Collect();
            row.IsAlive.Should().BeFalse("the row of a removed source item is dropped even when it was not shown");
        }
    }

    [Fact]
    public void Replace_on_a_sorted_view_keeps_the_new_item_and_drops_the_old()
    {
        var converter = new CountingConverter();
        var anna = new Person("Anna", 30);
        var src = new ObservableCollection<Person>(new List<Person> { anna, new("Bob", 40) });
        using var view = new ObservableCollectionView<PersonRow, Person>(converter.Convert, src);
        view.SortBy(r => r.Source.Age);
        ReplacedItemIsKeptAndOldRowDropped(converter, src, view, anna);
    }

    [Fact]
    public void Replace_on_an_unsorted_view_keeps_the_new_item_and_drops_the_old()
    {
        var converter = new CountingConverter();
        var anna = new Person("Anna", 30);
        var src = new ObservableCollection<Person>(new List<Person> { anna, new("Bob", 40) });
        using var view = new ObservableCollectionView<PersonRow, Person>(converter.Convert, src);
        ReplacedItemIsKeptAndOldRowDropped(converter, src, view, anna);
    }

    private static void ReplacedItemIsKeptAndOldRowDropped(CountingConverter converter, ObservableCollection<Person> src,
        ObservableCollectionView<PersonRow, Person> view, Person replaced)
    {
        var dora = new Person("Dora", 20);
        src[src.IndexOf(replaced)] = dora;
        var doraRow = RowOf(view, dora);

        view.Filter = r => r.Source.Age < 100;

        RowOf(view, dora).Should().BeSameAs(doraRow);
        converter.RunsFor(dora).Should().Be(1);
        Collect();
        converter.LastRowFor(replaced).IsAlive.Should().BeFalse("the replaced source item's row is dropped");
    }

    [Fact]
    public void A_source_item_present_twice_shares_one_row_until_its_last_copy_leaves()
    {
        var converter = new CountingConverter();
        var anna = new Person("Anna", 30);
        var src = new ObservableCollection<Person>(new List<Person> { anna, anna });
        using var view = new ObservableCollectionView<PersonRow, Person>(converter.Convert, src);
        var row = view[0];
        view[1].Should().BeSameAs(row);

        src.RemoveAt(0);
        view.Filter = r => r.Source.Age < 100;
        view.Single().Should().BeSameAs(row, "the other copy is still in the source");

        src.RemoveAt(0);
        src.Add(anna);
        converter.RunsFor(anna).Should().Be(2, "converted once for both copies, again after the last copy left");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (ObservableCollection<Person>, ObservableCollectionView<PersonRow, Person>, WeakReference) ViewWithOneItemFilteredOut()
    {
        var src = new ObservableCollection<Person>(new List<Person> { new("Anna", 30) });
        var view = new ObservableCollectionView<PersonRow, Person>(p => new PersonRow(p), src);
        var row = new WeakReference(view[0]);
        view.Filter = _ => false;
        return (src, view, row);
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}
