using System.Windows;
using System.Windows.Media;

namespace HotelPOS.Desktop.Services.Ui;

/// <summary>
/// The one place that decides whether the desktop app may animate (AND-008 twin of the web <c>prefers-reduced-motion</c> rule).
/// Motion is off when Windows has "Animation effects" switched off (Settings > Accessibility > Visual effects, which sets
/// <see cref="SystemParameters.ClientAreaAnimation"/>) or when the machine renders in software (remote sessions, weak tablets). The
/// value is read on every call, so a change in Windows applies without restarting. Animations only ever dress a change: when motion is
/// off the change simply happens, so no animation can delay work.
/// </summary>
public static class MotionPolicy
{
    public static bool AnimationsAllowed =>
        SystemParameters.ClientAreaAnimation && RenderCapability.Tier >> 16 >= 1;

    /// <summary>The duration to animate over: the requested length, or zero when motion is off.</summary>
    public static Duration DurationFor(TimeSpan requested) =>
        new(AnimationsAllowed ? requested : TimeSpan.Zero);
}
