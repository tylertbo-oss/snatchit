using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SnatchIt.App.Shell;

/// <summary>Small, quick animations so things ease into place instead of snapping.</summary>
public static class Motion
{
    private static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };

    /// <summary>Fades an element in while it rises a few pixels.</summary>
    public static void Enter(UIElement e, double rise = 8, int ms = 180)
    {
        var t = e.RenderTransform as TranslateTransform ?? new TranslateTransform();
        e.RenderTransform = t;
        e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Out });
        t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(rise, 0, TimeSpan.FromMilliseconds(ms + 40)) { EasingFunction = Out });
    }

    /// <summary>Glides a transform sideways to <paramref name="x"/>.</summary>
    public static void SlideTo(TranslateTransform t, double x, bool animate = true) =>
        t.BeginAnimation(TranslateTransform.XProperty, animate ? new DoubleAnimation(x, TimeSpan.FromMilliseconds(240)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } } : new DoubleAnimation(x, TimeSpan.Zero));
}
