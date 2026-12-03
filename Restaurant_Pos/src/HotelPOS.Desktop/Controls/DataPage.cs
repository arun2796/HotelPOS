using System.Windows;
using System.Windows.Controls;

namespace HotelPOS.Desktop.Controls;

// UIX-008 / UIX-010: the one loading / empty / error wrapper for a list. Put the grid (or list) inside it:
//   <controls:DataPage ItemCount="{Binding Rows.Count}" IsBusy="{Binding IsBusy}" ErrorMessage="{Binding ErrorMessage}"
//                      EmptyTitle="No bills" EmptyMessage="...">
//     <DataGrid .../>
//   </controls:DataPage>
// While IsBusy a translucent layer with a progress bar covers the content (BusyOverlay); when the list is empty (ItemCount = 0, not busy) an
// EmptyState is shown over it; an ErrorMessage is shown as an error banner above. ItemCount stays at -1 (unknown, never empty) when not bound.
public sealed class DataPage : ContentControl
{
    public static readonly DependencyProperty ItemCountProperty =
        DependencyProperty.Register(nameof(ItemCount), typeof(int), typeof(DataPage), new PropertyMetadata(-1, (d, _) => ((DataPage)d).Recompute()));

    public static readonly DependencyProperty IsBusyProperty =
        DependencyProperty.Register(nameof(IsBusy), typeof(bool), typeof(DataPage), new PropertyMetadata(false, (d, _) => ((DataPage)d).Recompute()));

    public static readonly DependencyProperty ErrorMessageProperty =
        DependencyProperty.Register(nameof(ErrorMessage), typeof(string), typeof(DataPage), new PropertyMetadata(null, (d, _) => ((DataPage)d).Recompute()));

    public static readonly DependencyProperty BusyMessageProperty =
        DependencyProperty.Register(nameof(BusyMessage), typeof(string), typeof(DataPage), new PropertyMetadata("Loading…"));

    public static readonly DependencyProperty EmptyTitleProperty =
        DependencyProperty.Register(nameof(EmptyTitle), typeof(string), typeof(DataPage), new PropertyMetadata("Nothing here yet"));

    public static readonly DependencyProperty EmptyMessageProperty =
        DependencyProperty.Register(nameof(EmptyMessage), typeof(string), typeof(DataPage), new PropertyMetadata("Entries appear here as soon as there are some."));

    public static readonly DependencyProperty EmptyIconProperty =
        DependencyProperty.Register(nameof(EmptyIcon), typeof(string), typeof(DataPage), new PropertyMetadata("receipt"));

    private static readonly DependencyPropertyKey ShowEmptyPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(ShowEmpty), typeof(bool), typeof(DataPage), new PropertyMetadata(false));

    public static readonly DependencyProperty ShowEmptyProperty = ShowEmptyPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey HasErrorPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(HasError), typeof(bool), typeof(DataPage), new PropertyMetadata(false));

    public static readonly DependencyProperty HasErrorProperty = HasErrorPropertyKey.DependencyProperty;

    public int ItemCount
    {
        get => (int)GetValue(ItemCountProperty);
        set => SetValue(ItemCountProperty, value);
    }

    public bool IsBusy
    {
        get => (bool)GetValue(IsBusyProperty);
        set => SetValue(IsBusyProperty, value);
    }

    public string? ErrorMessage
    {
        get => (string?)GetValue(ErrorMessageProperty);
        set => SetValue(ErrorMessageProperty, value);
    }

    public string BusyMessage
    {
        get => (string)GetValue(BusyMessageProperty);
        set => SetValue(BusyMessageProperty, value);
    }

    public string EmptyTitle
    {
        get => (string)GetValue(EmptyTitleProperty);
        set => SetValue(EmptyTitleProperty, value);
    }

    public string EmptyMessage
    {
        get => (string)GetValue(EmptyMessageProperty);
        set => SetValue(EmptyMessageProperty, value);
    }

    public string EmptyIcon
    {
        get => (string)GetValue(EmptyIconProperty);
        set => SetValue(EmptyIconProperty, value);
    }

    /// <summary>True when the list is loaded, has no rows and no error is showing.</summary>
    public bool ShowEmpty => (bool)GetValue(ShowEmptyProperty);

    public bool HasError => (bool)GetValue(HasErrorProperty);

    /// <summary>The empty-state rule (pure, for tests): known to be empty, not loading, no error.</summary>
    public static bool IsEmptyShown(int itemCount, bool isBusy, string? errorMessage) =>
        itemCount == 0 && !isBusy && string.IsNullOrEmpty(errorMessage);

    private void Recompute()
    {
        SetValue(ShowEmptyPropertyKey, IsEmptyShown(ItemCount, IsBusy, ErrorMessage));
        SetValue(HasErrorPropertyKey, !string.IsNullOrEmpty(ErrorMessage));
    }
}
