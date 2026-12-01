using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace HotelPOS.Desktop.Modules.Cash;

public partial class ShiftCountPanelView : UserControl
{
    public ShiftCountPanelView()
    {
        InitializeComponent();
    }

    private void DenominationQty_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = e.Text.Any(ch => !char.IsDigit(ch));
    }

    private void DenominationQty_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        if (!e.DataObject.GetDataPresent(DataFormats.Text) ||
            e.DataObject.GetData(DataFormats.Text) is not string text ||
            text.Any(ch => !char.IsDigit(ch)))
        {
            e.CancelCommand();
        }
    }

    private void DenominationQty_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox box)
        {
            box.Dispatcher.BeginInvoke(new Action(box.SelectAll));
        }
    }
}
