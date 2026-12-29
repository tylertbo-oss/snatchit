using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnatchIt.App.Interop;
using SnatchIt.App.Shell;
using SnatchIt.Core.Imaging;
using SnatchIt.Core.Library;

namespace SnatchIt.App.Capture;

/// <summary>Helpers for SnatchIt's small floating, non-activating windows.</summary>
internal static class FloatingWindow
{
    public static void Configure(Window w, bool noActivate = true)
    {
        w.WindowStyle = WindowStyle.None;
        w.AllowsTransparency = true;
        w.Background = Brushes.Transparent;
        w.ResizeMode = ResizeMode.NoResize;
        w.ShowInTaskbar = false;
        w.Topmost = true;
        w.SizeToContent = SizeToContent.WidthAndHeight;
        w.ShowActivated = !noActivate;
        w.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            Native.MakeToolWindow(hwnd, noActivate);
            Native.ExcludeFromCapture(hwnd);
        };
    }

    /// <summary>
    /// Positions a window inside the work area of the monitor under the cursor. The placer works in
    /// physical pixels (work area and window size), so mixed scaling between monitors is handled.
    /// </summary>
    public static void PlaceOnCursorMonitor(Window w, Func<Rect, Size, Point> place)
    {
        var mon = Screens.AtCursor();
        void Apply()
        {
            var work = new Rect(mon.WorkArea.X, mon.WorkArea.Y, mon.WorkArea.Width, mon.WorkArea.Height);
            var size = new Size(w.ActualWidth * mon.Scale, w.ActualHeight * mon.Scale);
            var p = place(work, size);
            var hwnd = new WindowInteropHelper(w).Handle;
            Native.SetWindowPos(hwnd, IntPtr.Zero, (int)Math.Round(p.X), (int)Math.Round(p.Y), 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }
        w.Loaded += (_, _) => Apply();
    }

    public static Border Card(UIElement child, double radius = Studio.Radius) => new Border
    {
        Child = child,
        CornerRadius = new CornerRadius(radius),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(Studio.Inset),
        Margin = new Thickness(Studio.Inset),
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.28, Direction = 270 },
    }.Also(b =>
    {
        b.SetResourceReference(Border.BackgroundProperty, "SD.Toolbar");
        b.SetResourceReference(Border.BorderBrushProperty, "SD.StrokeStrong");
        b.SetResourceReference(TextElement.ForegroundProperty, "SD.Text");
    });

}

/// <summary>Big countdown before delayed captures and recordings. Esc or a click cancels.</summary>
public sealed class CountdownWindow : Window
{
    private readonly TaskCompletionSource<bool> _tcs = new();
    private int _remaining;
    private readonly TextBlock _number;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    private CountdownWindow(int seconds, string caption)
    {
        FloatingWindow.Configure(this, noActivate: false);
        _remaining = seconds;
        Title = caption;
        _number = new TextBlock
        {
            FontSize = 64, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
            Text = seconds.ToString(),
        }.Brush(TextBlock.ForegroundProperty, "SD.Accent");
        _number.SetValue(Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
        var panel = new StackPanel { Width = 224 };
        panel.Children.Add(Ui.Label(caption, size: Studio.Body, weight: FontWeights.SemiBold)
            .Also(t => t.TextAlignment = TextAlignment.Center));
        panel.Children.Add(_number);
        var progress = new Border
        {
            Height = Studio.Tight, CornerRadius = new CornerRadius(Studio.Tight),
            HorizontalAlignment = HorizontalAlignment.Left, Width = panel.Width,
        }.Brush(Border.BackgroundProperty, "SD.Accent");
        panel.Children.Add(new Border
        {
            Child = progress, CornerRadius = progress.CornerRadius,
            Margin = new Thickness(0, Studio.Gap, 0, Studio.Inset),
        }.Brush(Border.BackgroundProperty, "SD.Stroke"));
        panel.Children.Add(Ui.Label("Click or press Esc to cancel", true, Studio.Small)
            .Also(t => t.TextAlignment = TextAlignment.Center));
        Content = FloatingWindow.Card(panel);
        FloatingWindow.PlaceOnCursorMonitor(this, (work, size) => new Point(work.X + (work.Width - size.Width) / 2, work.Y + (work.Height - size.Height) / 2));
        _timer.Tick += (_, _) =>
        {
            _remaining--;
            if (_remaining <= 0) Done(true);
            else
            {
                _number.Text = _remaining.ToString();
                progress.Width = panel.Width * _remaining / seconds;
            }
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Done(false); };
        MouseLeftButtonDown += (_, _) => Done(false);
        Loaded += (_, _) => { _timer.Start(); Activate(); };
        Closed += (_, _) =>
        {
            _timer.Stop();
            // The title bar shortcut (Alt+F4) also cancels the pending capture.
            if (_remaining > 0) _tcs.TrySetResult(false);
        };
    }

    private void Done(bool ok)
    {
        _timer.Stop();
        if (!IsVisible && _tcs.Task.IsCompleted) return;
        Close();
        // Let the window disappear from the screen before the capture runs.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => _ = Task.Delay(120).ContinueWith(_ => _tcs.TrySetResult(ok)));
    }

    public static Task<bool> RunAsync(int seconds, string caption)
    {
        if (seconds <= 0) return Task.FromResult(true);
        var w = new CountdownWindow(seconds, caption);
        w.Show();
        return w._tcs.Task;
    }
}

/// <summary>A small confirmation in the corner after a capture that doesn't open the editor.</summary>
public sealed class CaptureToast : Window
{
    private static CaptureToast? _current;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };

    private CaptureToast(BitmapSource thumb, CaptureItem? item, PixelBuffer pixels, CaptureContext ctx, string message)
    {
        FloatingWindow.Configure(this);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Title = message;
        var img = new Image { Source = thumb, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        grid.Children.Add(new Border
        {
            Width = 112, Height = 84, Child = img, Padding = new Thickness(Studio.Tight),
            CornerRadius = new CornerRadius(Studio.Radius), Margin = new Thickness(0, 0, Studio.Inset, 0),
        }.Brush(Border.BackgroundProperty, "SD.Canvas"));
        var right = new StackPanel { MinWidth = 216, MaxWidth = 288 };
        Grid.SetColumn(right, 1);
        var title = new DockPanel();
        var dismiss = Ui.IconButton(Ui.Glyph.Close, "Dismiss", Close, size: Studio.Small);
        dismiss.Style = (Style)FindResource("SD.Ghost");
        dismiss.Padding = new Thickness(Studio.Tight);
        DockPanel.SetDock(dismiss, Dock.Right);
        title.Children.Add(dismiss);
        title.Children.Add(Ui.Label(message, size: Studio.Body, weight: FontWeights.SemiBold));
        right.Children.Add(title);
        right.Children.Add(new TextBlock
        {
            Text = $"{pixels.Width} × {pixels.Height}" + (ctx.SourceApp != null ? " · " + ctx.SourceApp : ""),
            TextTrimming = TextTrimming.CharacterEllipsis, FontSize = Studio.Small,
            Margin = new Thickness(0, 0, 0, Studio.Gap),
        }.Brush(TextBlock.ForegroundProperty, "SD.TextSecondary"));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        Button B(string text, Action a)
        {
            var b = new Button
            {
                Content = text, Style = (Style)FindResource(buttons.Children.Count == 0 ? "SD.Primary" : "SD.Chip"),
                Margin = new Thickness(0, 0, Studio.Gap, 0), Padding = new Thickness(10, Studio.Tight, 10, Studio.Tight),
            };
            b.Click += (_, _) => { a(); Close(); };
            return b;
        }
        buttons.Children.Add(B("Edit", () => Editor.EditorWindow.Open(new Editor.EditorRequest(pixels, item, null, ctx))));
        buttons.Children.Add(B("Copy", () => ClipboardHelper.SetImage(thumb.PixelWidth == pixels.Width ? thumb : pixels.ToBitmapSource(), pixels)));
        if (item != null) buttons.Children.Add(B("Show in folder", () => AppServices.OpenInExplorer(item.FilePath)));
        right.Children.Add(buttons);
        grid.Children.Add(right);
        Content = FloatingWindow.Card(grid);
        FloatingWindow.PlaceOnCursorMonitor(this, (work, size) => new Point(work.Right - size.Width, work.Bottom - size.Height));
        _timer.Tick += (_, _) => { if (!IsMouseOver) Close(); };
        Loaded += (_, _) => { _timer.Start(); Motion.Enter(grid); };
        Closed += (_, _) => { _timer.Stop(); if (_current == this) _current = null; };
    }

    public static void Show(BitmapSource bitmap, CaptureItem? item, PixelBuffer pixels, CaptureContext ctx, string message)
    {
        _current?.Close();
        _current = new CaptureToast(bitmap, item, pixels, ctx, message);
        _current.Show();
    }
}
