using System.Collections;
using System.Collections.Specialized;

namespace ModelingEvolution.Observable;

// These views mark every Add except a source append that also lands at the view's end.
internal interface IClassifiesAppends { }

// Keep the origin on each Add, including when a view queues it or feeds another view.
internal sealed class ViewOnlyAdd : NotifyCollectionChangedEventArgs
{
    internal ViewOnlyAdd(object? item, int index) : base(NotifyCollectionChangedAction.Add, item, index) { }
    internal ViewOnlyAdd(IList rows, int index) : base(NotifyCollectionChangedAction.Add, rows, index) { }
}

internal sealed class ViewRows<T> : ObservableCollection<T>
{
    // Rebuilding a view or making an existing row visible does not append to its source.
    protected override void InsertItem(int index, T item) => InsertCore(index, item, viewOnly: true);

    internal void InsertFromSource(int index, T item, bool appended)
        => InsertCore(index, item, viewOnly: !appended || index != Items.Count);

    internal void InsertRange(List<T> rows, bool appended = false, int? at = null)
        => InsertRangeCore(at, rows, viewOnly: !appended);

    internal void RevealTail(List<T> target, int first)
    {
        if (first < target.Count)
            InsertRange(first == 0 ? target : target.GetRange(first, target.Count - first));
    }

    internal void InsertSortedFromSource(T item, IComparer<T> comparer, bool appended)
    {
        lock (((ICollection)this).SyncRoot)
        {
            int index = BinarySearch(item, comparer);
            InsertFromSource(index < 0 ? ~index : index, item, appended);
        }
    }
}
