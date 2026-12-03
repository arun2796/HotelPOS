using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace HotelPOS.Desktop.Controls;

/// <summary>
/// An <see cref="ObservableCollection{T}"/> that can be replaced in one step: one Reset notification instead of one per
/// item, so a list of a thousand tiles is laid out once, not a thousand times (PF4). Still an ObservableCollection, so every
/// existing binding and test keeps working.
/// </summary>
public sealed class RangeObservableCollection<T> : ObservableCollection<T>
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
}
