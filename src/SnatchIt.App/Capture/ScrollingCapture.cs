using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SnatchIt.App.Interop;
using SnatchIt.App.Shell;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;
using SnatchIt.Core.Settings;

namespace SnatchIt.App.Capture;

/// <summary>
/// Scrolling capture: scrolls the window under the selected area with mouse-wheel input and
/// stitches the frames (fixed headers and footers are detected and kept once).
/// </summary>
public static class ScrollingCapture
{
    private const int VK_ESCAPE = 0x1B;

    public static async Task<PixelBuffer?> RunAsync(RectI area, CaptureSettings settings)
    {
        Native.GetCursorPos(out var originalCursor);
        var indicator = new ScrollIndicator(area);
        indicator.Show();
        try
        {
            var centre = new Native.POINT(area.X + area.Width / 2, area.Y + area.Height / 2);
            Native.SetCursorPos(centre.X, centre.Y);
            var root = Native.GetAncestor(Native.WindowFromPoint(centre), Native.GA_ROOT);
            if (root != IntPtr.Zero) Native.SetForegroundWindow(root);
            await Task.Delay(150);

            int delay = Math.Clamp(settings.ScrollStepDelayMs, 100, 3000);
            // 1) Scroll to the top so the capture starts at the beginning of the content.
            indicator.SetStatus("Scrolling to the top…");
            PixelBuffer? prev = null;
            for (int i = 0; i < 80 && !indicator.StopRequested; i++)
            {
                Wheel(+10);
                await Task.Delay(Math.Min(delay, 200));
                var f = ScreenGrabber.Grab(area);
                if (prev != null && ImageOps.DifferenceRatio(prev, f, 2) < 0.0005) break;
                prev = f;
            }
            await Task.Delay(delay);

            // 2) Scroll down step by step and stitch.
            var stitcher = new ScrollStitcher { MaxHeight = settings.ScrollMaxHeight };
            int notches = Math.Clamp(settings.ScrollWheelNotchesPerStep, 1, 20);
            stitcher.AddFrame(ScreenGrabber.Grab(area));
            int stillFrames = 0, failures = 0;
            while (!indicator.StopRequested && !Native.IsKeyDown(VK_ESCAPE))
            {
                Wheel(-notches);
                await Task.Delay(delay);
                var frame = ScreenGrabber.Grab(area);
                var outcome = stitcher.AddFrame(frame);
                indicator.SetStatus($"Captured {stitcher.CurrentHeight:N0} px · Esc or Stop to finish");
                if (outcome == StitchOutcome.LimitReached) break;
                if (outcome == StitchOutcome.NoChange)
                {
                    // Some pages animate scrolling; wait once more before deciding we're at the end.
                    if (++stillFrames >= 2) break;
                    await Task.Delay(delay);
                    continue;
                }
                stillFrames = 0;
                if (outcome == StitchOutcome.NoOverlap)
                {
                    // Scrolled further than one screen: step back and use smaller steps.
                    Wheel(+notches);
                    await Task.Delay(delay);
                    notches = Math.Max(1, notches / 2);
                    if (++failures > 6) break;
                }
            }
            return stitcher.FrameCount > 0 ? stitcher.Build() : null;
        }
        finally
        {
            indicator.Close();
            Native.SetCursorPos(originalCursor.X, originalCursor.Y);
        }
    }

    private static void Wheel(int notches)
    {
        var input = new Native.INPUT
        {
            type = Native.INPUT_MOUSE,
            u = new Native.InputUnion { mi = new Native.MOUSEINPUT { mouseData = notches * 120, dwFlags = Native.MOUSEEVENTF_WHEEL } },
        };
        Native.SendInput(1, new[] { input }, Marshal.SizeOf<Native.INPUT>());
    }

    private sealed class ScrollIndicator : Window
    {
        private readonly TextBlock _status;
        public bool StopRequested { get; private set; }

        public ScrollIndicator(RectI area)
        {
            FloatingWindow.Configure(this);
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            _status = new TextBlock { Text = "Starting…", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), MinWidth = 260 };
            panel.Children.Add(new TextBlock { Text = "\uE74B", FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            panel.Children.Add(_status);
            var stop = new Button { Content = "Stop", Padding = new Thickness(12, 4, 12, 4), Focusable = false };
            stop.Click += (_, _) => StopRequested = true;
            panel.Children.Add(stop);
            var card = FloatingWindow.Card(panel);
            card.Padding = new Thickness(12, 8, 12, 8);
            Content = card;
            // Above the area if there is room, otherwise below it, otherwise inside its top edge.
            FloatingWindow.PlaceOnCursorMonitor(this, (work, size) =>
            {
                double x = Math.Clamp(area.X + (area.Width - size.Width) / 2, work.Left, work.Right - size.Width);
                double y = area.Y - size.Height - 4 >= work.Top ? area.Y - size.Height - 4
                    : area.Bottom + size.Height + 4 <= work.Bottom ? area.Bottom + 4
                    : area.Y + 4;
                return new Point(x, y);
            });
            KeyDown += (_, e) => { if (e.Key == Key.Escape) StopRequested = true; };
        }

        public void SetStatus(string text) => _status.Text = text;
    }
}
