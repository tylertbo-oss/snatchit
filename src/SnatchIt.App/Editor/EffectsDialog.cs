using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SnatchIt.App.Capture;
using SnatchIt.App.Shell;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;

namespace SnatchIt.App.Editor;

/// <summary>Torn and wavy edges, rounded corners, borders, shadows and color filters, with a live preview.</summary>
public sealed class EffectsDialog : ThemedWindow
{
    public EffectOptions Options { get; private set; }
    private readonly Func<EffectOptions, PixelBuffer> _preview;
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly StackPanel _settings = new();

    private static readonly (string Name, Func<EffectOptions> Make)[] Looks =
    {
        ("Torn bottom", () => new() { Edge = EdgeStyle.Torn, Sides = EdgeSides.Bottom, EdgeSize = 16, Shadow = true }),
        ("Torn all round", () => new() { Edge = EdgeStyle.Torn, Sides = EdgeSides.All, EdgeSize = 12, Shadow = true }),
        ("Wavy bottom", () => new() { Edge = EdgeStyle.Wave, Sides = EdgeSides.Bottom, EdgeSize = 14, Shadow = true }),
        ("Faded edges", () => new() { Edge = EdgeStyle.Fade, Sides = EdgeSides.All, EdgeSize = 40 }),
        ("Soft shadow", () => new() { Shadow = true, ShadowSize = 22 }),
        ("Rounded card", () => new() { CornerRadius = 16, Shadow = true, ShadowSize = 18 }),
        ("White frame", () => new() { BorderThickness = 16, CornerRadius = 12, Shadow = true }),
        ("Black and white", () => new() { Filter = ColorFilter.Grayscale }),
    };

    public EffectsDialog(EffectOptions start, Func<EffectOptions, PixelBuffer> preview)
    {
        Options = start.Clone();
        _preview = preview;
        Title = "Effects";
        Width = 920; Height = 640;
        MinWidth = 760; MinHeight = 520;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new DockPanel { Margin = new Thickness(24, 18, 24, 20) };
        var title = Ui.Label("Effects", size: 18, weight: FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 0, 0, 4));
        DockPanel.SetDock(title, Dock.Top); root.Children.Add(title);
        var hint = Ui.Label("Pick a look, then fine-tune it. Ctrl+Z takes it off again.", true, 12).Also(t => t.Margin = new Thickness(0, 0, 0, 14));
        DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);

        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        bar.Children.Add(Ui.Button("Apply effects", () => DialogResult = true, primary: true).Also(b => b.IsDefault = true));
        bar.Children.Add(Ui.Button("Cancel", () => DialogResult = false).Also(b => { b.IsCancel = true; b.Margin = new Thickness(8, 0, 0, 0); }));
        DockPanel.SetDock(bar, Dock.Bottom); root.Children.Add(bar);

        var left = new StackPanel { Width = 300, Margin = new Thickness(0, 0, 20, 0) };
        var looks = new WrapPanel();
        foreach (var (name, make) in Looks)
            looks.Children.Add(Ui.Button(name, () => { Options = make(); Rebuild(); }).Also(b => { b.Width = 144; b.Margin = new Thickness(0, 0, 6, 6); }));
        left.Children.Add(Ui.Label("Looks", true, 12, FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 0, 0, 6)));
        left.Children.Add(looks);
        left.Children.Add(Ui.Divider());
        left.Children.Add(_settings);
        var scroll = new ScrollViewer { Content = left, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        DockPanel.SetDock(scroll, Dock.Left); root.Children.Add(scroll);

        var stage = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(16), Child = _image, Background = Checker() };
        root.Children.Add(stage);
        Content = root;
        Rebuild();
    }

    private void Rebuild()
    {
        var o = Options;
        _settings.Children.Clear();
        _settings.Children.Add(Ui.Labeled("Edges", Ui.Combo(new[] { (EdgeStyle.None, "Straight"), (EdgeStyle.Torn, "Torn"), (EdgeStyle.Wave, "Wavy"), (EdgeStyle.Fade, "Faded") }, o.Edge, v => { o.Edge = v; Rebuild(); })));
        if (o.Edge != EdgeStyle.None)
        {
            var sides = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            foreach (var (side, name) in new[] { (EdgeSides.Top, "Top"), (EdgeSides.Bottom, "Bottom"), (EdgeSides.Left, "Left"), (EdgeSides.Right, "Right") })
                sides.Children.Add(Ui.Check(name, o.Sides.HasFlag(side), v => { o.Sides = v ? o.Sides | side : o.Sides & ~side; Refresh(); }).Also(c => c.Margin = new Thickness(0, 0, 14, 0)));
            _settings.Children.Add(sides);
            _settings.Children.Add(Ui.Slider("Edge size", 4, 80, o.EdgeSize, v => { o.EdgeSize = (int)v; Refresh(); }));
        }
        _settings.Children.Add(Ui.Slider("Rounded corners", 0, 60, o.CornerRadius, v => { o.CornerRadius = (int)v; Refresh(); }));
        _settings.Children.Add(Ui.Slider("Border", 0, 80, o.BorderThickness, v => { o.BorderThickness = (int)v; Refresh(); }));
        if (o.BorderThickness > 0)
            _settings.Children.Add(Ui.ColorPicker("Border color", AnnotationRenderer.ToColor(o.BorderColor), c => { o.BorderColor = AnnotationRenderer.ToArgb(c); Refresh(); }, allowTransparent: false));
        _settings.Children.Add(Ui.Check("Drop shadow", o.Shadow, v => { o.Shadow = v; Rebuild(); }).Also(c => c.Margin = new Thickness(0, 10, 0, 0)));
        if (o.Shadow) _settings.Children.Add(Ui.Slider("Shadow size", 4, 60, o.ShadowSize, v => { o.ShadowSize = (int)v; Refresh(); }));
        _settings.Children.Add(Ui.Labeled("Color", Ui.Combo(new[] { (ColorFilter.None, "Original"), (ColorFilter.Grayscale, "Black and white"), (ColorFilter.Sepia, "Sepia") }, o.Filter, v => { o.Filter = v; Refresh(); })));
        Refresh();
    }

    private void Refresh()
    {
        try { _image.Source = _preview(Options).ToBitmapSource(); }
        catch (Exception ex) { Log.Error("Effects preview", ex); }
    }

    private static Brush Checker()
    {
        var a = ThemeManager.IsDark ? Color.FromRgb(0x3A, 0x3A, 0x3A) : Colors.White;
        var b = ThemeManager.IsDark ? Color.FromRgb(0x2E, 0x2E, 0x2E) : Color.FromRgb(0xE6, 0xE6, 0xE6);
        var dg = new DrawingGroup();
        dg.Children.Add(new GeometryDrawing(new SolidColorBrush(a), null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        dg.Children.Add(new GeometryDrawing(new SolidColorBrush(b), null, new RectangleGeometry(new Rect(0, 0, 8, 8))));
        dg.Children.Add(new GeometryDrawing(new SolidColorBrush(b), null, new RectangleGeometry(new Rect(8, 8, 8, 8))));
        return new DrawingBrush(dg) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 16, 16), ViewportUnits = BrushMappingMode.Absolute };
    }
}
