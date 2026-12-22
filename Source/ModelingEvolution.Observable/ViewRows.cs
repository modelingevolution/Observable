using System.Collections;
using System.Collections.Specialized;

namespace ModelingEvolution.Observable;

// Keep the origin on each Add, including when a view queues it or feeds another view.
internal sealed class ViewOnlyAdd(object? item, int index)
    : NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, item, index) { }

internal sealed class ViewRows<T> : ObservableCollection<T>
{
    // Rebuilding a view or making an existing row visible does not append to its source.
    protected override void InsertItem(int index, T item) => InsertCore(index, item, viewOnly: true);

    internal void InsertFromSource(int index, T item, bool appended)
        => InsertCore(index, item, viewOnly: !appended);

    internal void AddFromSource(T item, IComparer<T>? comparer, bool appended)
    {
        lock (((ICollection)this).SyncRoot)
        {
            int index = comparer is null ? Items.Count : BinarySearch(item, comparer);
            InsertFromSource(index < 0 ? ~index : index, item, appended);
        }
    }
}
