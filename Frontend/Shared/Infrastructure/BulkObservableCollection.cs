using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Frontend.Shared.Infrastructure;

/// <summary>Replaces all items with one Reset notification; per-item Adds freeze large bound lists.</summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        CheckReentrancy();
        Items.Clear();

        foreach (var item in items)
        {
            Items.Add(item);
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <summary>
    /// Makes the list equal to <paramref name="items"/> (compared by reference) changing as little as possible: nothing
    /// when equal; a small change item by item, so a bound dropdown keeps its selection and stays open; a large one as
    /// one Reset. False when nothing changed.
    /// </summary>
    public bool SyncTo(IReadOnlyList<T> items, int incrementalLimit = 64)
    {
        if (Count == items.Count && this.Zip(items).All(p => ReferenceEquals(p.First, p.Second)))
        {
            return false;
        }

        var prefix = 0;

        while (prefix < Count && prefix < items.Count && ReferenceEquals(this[prefix], items[prefix]))
        {
            prefix++;
        }

        var suffix = 0;

        while (suffix < Count - prefix && suffix < items.Count - prefix &&
               ReferenceEquals(this[Count - 1 - suffix], items[items.Count - 1 - suffix]))
        {
            suffix++;
        }

        var removed = Count - prefix - suffix;
        var added = items.Count - prefix - suffix;

        if (removed + added > incrementalLimit)
        {
            ReplaceAll(items);
            return true;
        }

        for (var i = 0; i < removed; i++)
        {
            RemoveAt(prefix);
        }

        for (var i = 0; i < added; i++)
        {
            Insert(prefix + i, items[prefix + i]);
        }

        return true;
    }
}
