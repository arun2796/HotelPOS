using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using HotelPOS.Contracts.Presentation;

namespace HotelPOS.Desktop.Controls;

// The status chip of the design system (Phase 13, UX9 / UIX-012): a StatusBadge that colours itself with one of the twelve semantic
// states (Brush.Status.<State>, Brush.StatusSoft.<State>, Brush.StatusText.<State> in Tokens.*.xaml; the web twin is StatusChip.razor).
// Give it any of: Status (a domain enum value: TableStatus, ChairStatus, OrderStatus, KitchenOrderStatus, PaymentStatus, ...), a
// StatusDisplay (Display, as for StatusBadge; the state is looked up from it) or a State on its own. A status without a semantic state
// (Draft, Cancelled, ...) keeps the tone colours of StatusBadge. Icon + label are always shown, so no state is colour-only.
public sealed class StatusChip : StatusBadge
{
    public static readonly DependencyProperty StatusProperty =
        DependencyProperty.Register(nameof(Status), typeof(object), typeof(StatusChip),
            new PropertyMetadata(null, (d, e) => ((StatusChip)d).OnStatusChanged(e.NewValue)));

    public static readonly DependencyProperty StateProperty =
        DependencyProperty.Register(nameof(State), typeof(StatusState?), typeof(StatusChip),
            new PropertyMetadata(null, (d, e) => ((StatusChip)d).OnStateChanged((StatusState?)e.NewValue)));

    static StatusChip()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(StatusChip), new FrameworkPropertyMetadata(typeof(StatusChip)));
    }

    /// <summary>A domain status enum value; sets Display and State from <see cref="StatusStates.Resolve"/>.</summary>
    public object? Status
    {
        get => GetValue(StatusProperty);
        set => SetValue(StatusProperty, value);
    }

    /// <summary>Forces the semantic state. With no Status and no Display it also supplies the default label and icon.</summary>
    public StatusState? State
    {
        get => (StatusState?)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    // The state the chip is coloured with: the explicit one, else the one its Status or its displayed words belong to.
    private StatusState? CurrentState => State ?? (StatusStates.Resolve(Status) is { } r ? r.State : StatusStates.Of(Display));

    private void OnStatusChanged(object? status)
    {
        if (StatusStates.Resolve(status) is { } resolved)
        {
            Display = resolved.Display;
        }

        Refresh();
    }

    private void OnStateChanged(StatusState? state)
    {
        if (state is { } value && string.IsNullOrEmpty(Label))
        {
            Display = StatusStates.Display(value);
        }

        Refresh();
    }

    protected override void Refresh()
    {
        var state = CurrentState;
        if (state is not { } value)
        {
            base.Refresh();
            return;
        }

        var name = value.ToString();
        var accent = $"Brush.Status.{name}";
        SetResourceReference(BadgeAccentProperty, accent);

        if (OnDark && Fill != StatusFill.Solid)
        {
            // Outline on a dark surface: no fill, the state's accent for border, dot and word.
            SetValue(BadgeBackgroundProperty, Brushes.Transparent);
            SetResourceReference(ForegroundProperty, accent);
            return;
        }

        if (Fill == StatusFill.Solid)
        {
            SetResourceReference(BadgeBackgroundProperty, accent);
            SetResourceReference(ForegroundProperty, "Brush.PrimaryText");
            return;
        }

        SetResourceReference(BadgeBackgroundProperty, $"Brush.StatusSoft.{name}");
        SetResourceReference(ForegroundProperty, $"Brush.StatusText.{name}");
    }
}

// A DataGrid column that shows a status as a StatusChip: <controls:StatusChipColumn Header="Status" Binding="{Binding Display}" />.
// Bind it to a StatusDisplay (view models expose these) or to a domain enum value; both go to the chip's Status. Rows keep the grid's height; the chip is centred.
public sealed class StatusChipColumn : DataGridBoundColumn
{
    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem) => Build();

    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem) => Build();

    private StatusChip Build()
    {
        var chip = new StatusChip { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        if (Binding is not null)
        {
            BindingOperations.SetBinding(chip, StatusChip.StatusProperty, Binding);
        }

        return chip;
    }
}
