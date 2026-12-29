using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SnatchIt.App.Shell;

/// <summary>Small, quick animations so things ease into place instead of snapping.</summary>
public static class Motion
{
    public static bool Enabled => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    private static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };

    /// <summary>Fades an element in while it rises a few pixels.</summary>
    public static void Enter(UIElement e, double rise = Studio.Tight, int ms = Studio.Transition)
    {
        if (!Enabled) return;
        var t = e.RenderTransform as TranslateTransform ?? new TranslateTransform();
        e.RenderTransform = t;
        e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Out });
        t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(rise, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Out });
    }

    /// <summary>Glides a transform sideways to <paramref name="x"/>.</summary>
    public static void SlideTo(TranslateTransform t, double x, bool animate = true)
    {
        var start = t.X;
        t.BeginAnimation(TranslateTransform.XProperty, null);
        t.X = x;
        if (animate && Enabled)
            t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(start, x,
                TimeSpan.FromMilliseconds(Studio.Transition)) { EasingFunction = Out, FillBehavior = FillBehavior.Stop });
    }

    public static void FadeIn(UIElement element)
    {
        if (!Enabled) return;
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, element.Opacity,
            TimeSpan.FromMilliseconds(Studio.Quick)) { EasingFunction = Out, FillBehavior = FillBehavior.Stop });
    }
}
