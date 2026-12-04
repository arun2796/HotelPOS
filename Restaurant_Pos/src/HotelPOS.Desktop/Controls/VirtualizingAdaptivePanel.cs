using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace HotelPOS.Desktop.Controls;

/// <summary>
/// <see cref="AdaptivePanel"/> that only builds the cards that are on screen (PF4). Same layout: as many columns as fit at
/// <see cref="MinItemWidth"/>, cells stretched to share the width, every row <see cref="ItemHeight"/> tall (a fixed height is
/// what makes the visible range a sum, so it is required). A menu of a thousand dishes shows ~20 cards at a time.
/// It scrolls itself (IScrollInfo): host it in an ItemsControl whose template is a ScrollViewer with CanContentScroll=True.
/// </summary>
public sealed class VirtualizingAdaptivePanel : VirtualizingPanel, IScrollInfo
{
    public static readonly DependencyProperty MinItemWidthProperty = DependencyProperty.Register(
        nameof(MinItemWidth), typeof(double), typeof(VirtualizingAdaptivePanel),
        new FrameworkPropertyMetadata(200d, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public static readonly DependencyProperty ItemHeightProperty = DependencyProperty.Register(
        nameof(ItemHeight), typeof(double), typeof(VirtualizingAdaptivePanel),
        new FrameworkPropertyMetadata(200d, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    private const double LineStep = 48;
    private Size _extent;
    private Size _viewport;
    private double _offsetY;
    private int _columns = 1;
    private double _cellWidth = 200;

    public double MinItemWidth
    {
        get => (double)GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    public double ItemHeight
    {
        get => (double)GetValue(ItemHeightProperty);
        set => SetValue(ItemHeightProperty, value);
    }

    private double RowHeight => double.IsNaN(ItemHeight) || ItemHeight < 1 ? 200 : ItemHeight;

    protected override Size MeasureOverride(Size availableSize)
    {
        var owner = ItemsControl.GetItemsOwner(this);
        var count = owner?.Items.Count ?? 0;
        var width = double.IsInfinity(availableSize.Width) ? MinItemWidth : availableSize.Width;
        _columns = Math.Max(1, (int)Math.Floor(width / Math.Max(1, MinItemWidth)));
        _cellWidth = width / _columns;
        var rows = (count + _columns - 1) / _columns;
        var extent = new Size(width, rows * RowHeight);
        var viewport = new Size(width, double.IsInfinity(availableSize.Height) ? extent.Height : availableSize.Height);
        UpdateScrollInfo(extent, viewport);

        // Touch InternalChildren first: it connects the item container generator.
        var children = InternalChildren;
        if (count == 0 || viewport.Height <= 0)
        {
            RemoveRange(0, children.Count);
        }
        else
        {
            var firstRow = (int)Math.Floor(_offsetY / RowHeight);
            var lastRow = (int)Math.Ceiling((_offsetY + viewport.Height) / RowHeight) - 1;
            var first = Math.Clamp(firstRow * _columns, 0, count - 1);
            var last = Math.Clamp((lastRow + 1) * _columns - 1, first, count - 1);
            Realize(first, last);
            Cleanup(first, last);
        }

        var cell = new Size(_cellWidth, RowHeight);
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(cell);
        }

        return new Size(width, Math.Min(extent.Height, viewport.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var generator = ItemContainerGenerator;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var index = generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (index < 0)
            {
                continue;
            }

            var row = index / _columns;
            var column = index % _columns;
            InternalChildren[i].Arrange(new Rect(column * _cellWidth, row * RowHeight - _offsetY, _cellWidth, RowHeight));
        }

        return finalSize;
    }

    private void Realize(int first, int last)
    {
        var generator = ItemContainerGenerator;
        var start = generator.GeneratorPositionFromIndex(first);
        var childIndex = start.Offset == 0 ? start.Index : start.Index + 1;
        using (generator.StartAt(start, GeneratorDirection.Forward, true))
        {
            for (var item = first; item <= last; item++, childIndex++)
            {
                if (generator.GenerateNext(out var isNew) is not UIElement child)
                {
                    continue;
                }

                if (isNew)
                {
                    if (childIndex >= InternalChildren.Count)
                    {
                        AddInternalChild(child);
                    }
                    else
                    {
                        InsertInternalChild(childIndex, child);
                    }

                    generator.PrepareItemContainer(child);
                }
            }
        }
    }

    private void Cleanup(int first, int last)
    {
        var generator = ItemContainerGenerator;
        for (var i = InternalChildren.Count - 1; i >= 0; i--)
        {
            var position = new GeneratorPosition(i, 0);
            var index = generator.IndexFromGeneratorPosition(position);
            if (index < first || index > last)
            {
                generator.Remove(position, 1);
                RemoveInternalChildRange(i, 1);
            }
        }
    }

    private void RemoveRange(int index, int count)
    {
        if (count > 0)
        {
            ItemContainerGenerator.RemoveAll();
            RemoveInternalChildRange(index, count);
        }
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        switch (args.Action)
        {
            case NotifyCollectionChangedAction.Remove:
            case NotifyCollectionChangedAction.Replace:
                RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
                break;
            case NotifyCollectionChangedAction.Move:
                RemoveInternalChildRange(args.OldPosition.Index, args.ItemUICount);
                break;
            case NotifyCollectionChangedAction.Reset:
                if (InternalChildren.Count > 0)
                {
                    RemoveInternalChildRange(0, InternalChildren.Count);
                }

                _offsetY = 0;
                break;
        }

        InvalidateMeasure();
    }

    // ---- IScrollInfo -------------------------------------------------------------------------------------------

    public ScrollViewer? ScrollOwner { get; set; }

    public bool CanVerticallyScroll { get; set; } = true;

    public bool CanHorizontallyScroll { get; set; }

    public double ExtentWidth => _extent.Width;

    public double ExtentHeight => _extent.Height;

    public double ViewportWidth => _viewport.Width;

    public double ViewportHeight => _viewport.Height;

    public double HorizontalOffset => 0;

    public double VerticalOffset => _offsetY;

    private void UpdateScrollInfo(Size extent, Size viewport)
    {
        var changed = extent != _extent || viewport != _viewport;
        _extent = extent;
        _viewport = viewport;
        var max = Math.Max(0, extent.Height - viewport.Height);
        if (_offsetY > max)
        {
            _offsetY = max;
            changed = true;
        }

        if (changed)
        {
            ScrollOwner?.InvalidateScrollInfo();
        }
    }

    public void SetVerticalOffset(double offset)
    {
        offset = Math.Clamp(double.IsNaN(offset) ? 0 : offset, 0, Math.Max(0, _extent.Height - _viewport.Height));
        if (Math.Abs(offset - _offsetY) < 0.5)
        {
            return;
        }

        _offsetY = offset;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    public void SetHorizontalOffset(double offset)
    {
    }

    public void LineUp() => SetVerticalOffset(_offsetY - LineStep);

    public void LineDown() => SetVerticalOffset(_offsetY + LineStep);

    public void LineLeft()
    {
    }

    public void LineRight()
    {
    }

    public void PageUp() => SetVerticalOffset(_offsetY - _viewport.Height);

    public void PageDown() => SetVerticalOffset(_offsetY + _viewport.Height);

    public void PageLeft()
    {
    }

    public void PageRight()
    {
    }

    public void MouseWheelUp() => SetVerticalOffset(_offsetY - LineStep * 2);

    public void MouseWheelDown() => SetVerticalOffset(_offsetY + LineStep * 2);

    public void MouseWheelLeft()
    {
    }

    public void MouseWheelRight()
    {
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (visual is UIElement element && InternalChildren.IndexOf(element) is var child and >= 0)
        {
            var index = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(child, 0));
            if (index >= 0)
            {
                var top = index / _columns * RowHeight;
                if (top < _offsetY)
                {
                    SetVerticalOffset(top);
                }
                else if (top + RowHeight > _offsetY + _viewport.Height)
                {
                    SetVerticalOffset(top + RowHeight - _viewport.Height);
                }
            }
        }

        return rectangle;
    }
}
