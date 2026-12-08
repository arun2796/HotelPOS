using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Presentation;

namespace HotelPOS.Desktop.Modules.Common;

/// <summary>Desktop words for order states; a thin delegate to <see cref="StatusPresentation"/> (the single status map).</summary>
public static class StatusLabels
{
    public static string For(OrderStatus status) => StatusPresentation.For(status).Label;

    public static string For(TableStatus status) => StatusPresentation.For(status).Label;

    public static string For(KitchenOrderStatus status) => StatusPresentation.For(status).Label;

    /// <summary>
    /// Resource keys of the tone brushes in Tokens.*.xaml: foreground text, soft background, solid colour. Billing is the owner's purple
    /// (same as Brush.Status.Billing and the web --billing). The default arm only catches an out-of-range cast.
    /// </summary>
    public static string TextBrushKey(StatusTone tone) => tone switch
    {
        StatusTone.Success => "Brush.SuccessText",
        StatusTone.Warning => "Brush.WarningText",
        StatusTone.Danger => "Brush.DangerText",
        StatusTone.Info => "Brush.InfoText",
        StatusTone.Billing => "Brush.BillingText",
        StatusTone.Neutral => "Brush.NeutralText",
        _ => "Brush.NeutralText",
    };

    public static string SoftBrushKey(StatusTone tone) => tone switch
    {
        StatusTone.Success => "Brush.SuccessSoft",
        StatusTone.Warning => "Brush.WarningSoft",
        StatusTone.Danger => "Brush.DangerSoft",
        StatusTone.Info => "Brush.InfoSoft",
        StatusTone.Billing => "Brush.BillingSoft",
        StatusTone.Neutral => "Brush.NeutralSoft",
        _ => "Brush.NeutralSoft",
    };

    public static string SolidBrushKey(StatusTone tone) => tone switch
    {
        StatusTone.Success => "Brush.Success",
        StatusTone.Warning => "Brush.Warning",
        StatusTone.Danger => "Brush.Danger",
        StatusTone.Info => "Brush.Info",
        StatusTone.Billing => "Brush.Billing",
        StatusTone.Neutral => "Brush.Neutral",
        _ => "Brush.Neutral",
    };

    /// <summary>
    /// The one status-to-colour map of the desktop (chips, chart series, legend dots, column headers): a status with a semantic state uses
    /// <c>Brush.Status.{State}</c> (Draft neutral, Preparing amber, Ready teal, Bill requested / Billing purple, Paid green, Occupied blue,
    /// Reserved indigo, Out of service red); any other status uses its tone's solid colour. StatusChip colours itself from the same keys.
    /// </summary>
    public static string AccentBrushKey(StatusDisplay display) =>
        StatusStates.Of(display) is { } state ? AccentBrushKey(state) : SolidBrushKey(display.Tone);

    public static string AccentBrushKey(StatusState state) => $"Brush.Status.{state}";
}
