using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SnatchIt.App.Shell;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;
using SnatchIt.Core.Util;

namespace SnatchIt.App.Editor;

/// <summary>Lives on the image stage so WPF converts pointer coordinates through zoom, DPI and scroll.</summary>
internal sealed class ImageEyedropper : FrameworkElement
{
    private readonly PixelBuffer _pixels;
    private readonly Border _swatch = new Border
    {
        Height = 72, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Studio.Radius),
        Margin = new Thickness(0, Studio.Inset, 0, Studio.Gap)
    }.Brush(Border.BorderBrushProperty, "SD.StrokeStrong");
    private readonly TextBlock _value = Ui.Label("", size: Studio.Heading, weight: FontWeights.SemiBold);
    private readonly TextBlock _position = Ui.Label("", true, Studio.Small);
    private int _x = -1, _y = -1;
    private double _zoom;

    public ArgbColor Color => _pixels.GetColor(_x, _y);
    public event Action<bool>? Accepted;

    public ImageEyedropper(PixelBuffer pixels, Point start, double zoom)
    {
        _pixels = pixels;
        _zoom = zoom;
        ClipToBounds = true;
        Cursor = Cursors.Cross;
        MoveTo(start);
    }

    public void BuildPanel(StackPanel panel, Action cancel)
    {
        panel.Children.Add(Ui.Label("Pick color", size: Studio.Heading, weight: FontWeights.SemiBold));
        panel.Children.Add(_swatch);
        panel.Children.Add(_value);
        panel.Children.Add(_position);
        panel.Children.Add(Ui.Divider());
        panel.Children.Add(Ui.Label("Click or press Enter to copy HEX. Hold Shift to copy RGB instead."));
        panel.Children.Add(Ui.Label("Use the arrow keys to move one pixel. Press Esc to cancel.", true)
            .Also(t => t.Margin = new Thickness(0, Studio.Gap, 0, Studio.Inset)));
        panel.Children.Add(Ui.Button("Cancel", cancel).Also(b => { b.Margin = new Thickness(0); b.HorizontalAlignment = HorizontalAlignment.Left; }));
    }

    public void SetZoom(double zoom)
    {
        _zoom = zoom;
        InvalidateVisual();
    }

    private void MoveTo(Point p)
    {
        int x = Math.Clamp((int)p.X, 0, _pixels.Width - 1);
        int y = Math.Clamp((int)p.Y, 0, _pixels.Height - 1);
        if (_x == x && _y == y) return;
        _x = x;
        _y = y;
        var c = Color;
        _swatch.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(c.R, c.G, c.B));
        _value.Text = c.ToRgbHex();
        _position.Text = $"{ColorSamples.ClipboardText(c, rgb: true)}  ·  {x}, {y} px";
        InvalidateVisual();
    }

    public bool HandleKey(Key key, bool rgb)
    {
        switch (key)
        {
            case Key.Enter: Accepted?.Invoke(rgb); return true;
            case Key.Left: MoveTo(new Point(_x - 1, _y)); break;
            case Key.Right: MoveTo(new Point(_x + 1, _y)); break;
            case Key.Up: MoveTo(new Point(_x, _y - 1)); break;
            case Key.Down: MoveTo(new Point(_x, _y + 1)); break;
            default: return false;
        }
        BringIntoView(new Rect(_x, _y, 1, 1));
        return true;
    }

    protected override void OnMouseMove(MouseEventArgs e) => MoveTo(e.GetPosition(this));

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        MoveTo(e.GetPosition(this));
        Accepted?.Invoke(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var center = new Point(_x + 0.5, _y + 0.5);
        double radius = Math.Max(0.8, 8 / _zoom);
        // Two contrasting edges stay visible over both dark and light photographs.
        dc.DrawEllipse(null, new Pen(Brushes.Black, 3 / _zoom), center, radius, radius);
        dc.DrawEllipse(null, new Pen(Brushes.White, 1 / _zoom), center, radius, radius);
    }
}
