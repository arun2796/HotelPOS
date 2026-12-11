using System.Windows;
using System.Windows.Controls;

namespace HotelPOS.Desktop.Modules.Orders;

public partial class OrderBuilderView : UserControl
{
    public OrderBuilderView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => ApplyLayout(e.NewSize);
    }

    // Client UAT 2026-12-11: on a small laptop (1024x768, 1366x768, or a high DPI scale) the menu keeps most of the room. The picture
    // area, card height, side columns and the chair panel's cap shrink; text sizes and touch targets stay. Only resources change, so
    // the cart, quantities and the chairs chosen are untouched by a resize.
    internal static LayoutSizes SizesFor(Size size) =>
        size.Height < 560 ? LayoutSizes.Tight
        : size.Width < 1180 || size.Height < 720 ? LayoutSizes.Compact
        : LayoutSizes.Regular;

    private LayoutSizes? _applied;

    private void ApplyLayout(Size size)
    {
        var sizes = SizesFor(size);
        if (_applied == sizes)
        {
            return;
        }

        _applied = sizes;
        Resources["OrderBuilder.MenuItemHeight"] = sizes.MenuItemHeight;
        Resources["OrderBuilder.MenuItemMinWidth"] = sizes.MenuItemMinWidth;
        Resources["OrderBuilder.MenuImageHeight"] = new GridLength(sizes.MenuImageHeight);
        Resources["OrderBuilder.CategoryWidth"] = new GridLength(sizes.CategoryWidth);
        Resources["OrderBuilder.CartWidth"] = new GridLength(sizes.CartWidth);
        Resources["OrderBuilder.ChairPanelMaxHeight"] = sizes.ChairPanelMaxHeight;
    }

    internal sealed record LayoutSizes(double MenuItemHeight, double MenuItemMinWidth, double MenuImageHeight, double CategoryWidth, double CartWidth, double ChairPanelMaxHeight)
    {
        public static readonly LayoutSizes Regular = new(232, 210, 140, 188, 360, 220);

        // 80 px of picture + name (two lines), price and the add key still fit the 168 px card above its 12 px gap.
        public static readonly LayoutSizes Compact = new(180, 176, 80, 150, 300, 150);

        // A short window (1366x768 at 125%: 1093x614 DIPs, the view itself about 540 tall): an open chair panel scrolls inside 104 px so
        // at least one full row of dishes stays in view.
        public static readonly LayoutSizes Tight = Compact with { ChairPanelMaxHeight = 104 };
    }
}
