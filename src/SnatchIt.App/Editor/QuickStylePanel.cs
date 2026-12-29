using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnatchIt.App.Capture;
using SnatchIt.App.Shell;
using SnatchIt.Core.Annotations;
using SnatchIt.Core.Geometry;

namespace SnatchIt.App.Editor;

/// <summary>Your saved looks, stored beside the settings.</summary>
public static class StyleFavorites
{
    private static Dictionary<string, List<Annotation>>? _all;
    private static string FilePath => Path.Combine(AppServices.DataDirectory, "quick-styles.json");

    public static List<Annotation> For(string group)
    {
        if (_all == null)
        {
            _all = new();
            try
            {
                if (File.Exists(FilePath)) _all = JsonSerializer.Deserialize<Dictionary<string, List<Annotation>>>(File.ReadAllText(FilePath), AnnotationJson.Options) ?? new();
            }
            catch (Exception ex) { Log.Error("Saved styles unreadable", ex); }
        }
        return _all.TryGetValue(group, out var l) ? l : _all[group] = new();
    }

    public static void Add(string group, Annotation look)
    {
        var l = For(group);
        var key = QuickStyles.Key(look);
        l.RemoveAll(a => QuickStyles.Key(a) == key);
        l.Insert(0, QuickStyles.Extract(look));
        Save();
    }

    public static void Remove(string group, Annotation look) { For(group).Remove(look); Save(); }

    private static void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(_all, AnnotationJson.Options)); }
        catch (Exception ex) { Log.Error("Saving styles", ex); }
    }
}

/// <summary>The grid of ready-made looks at the top of the editor's right-hand pane.</summary>
public static class QuickStylePanel
{
    private static readonly Dictionary<string, ImageSource> Previews = new();

    public static string GroupFor(EditorTool t) => t switch
    {
        EditorTool.Rectangle or EditorTool.Ellipse => "Shape",
        EditorTool.Redact => "Blur",
        _ => t.ToString(),
    };

    private static IReadOnlyList<Annotation> BuiltIn(string group) => group switch
    {
        "Arrow" => QuickStyles.Arrows(), "Callout" => QuickStyles.Callouts(), "Text" => QuickStyles.Texts(), "Step" => QuickStyles.Steps(), "Shape" => QuickStyles.Shapes(),
        "Highlight" => QuickStyles.Highlights(), "Blur" => QuickStyles.Redactions(), "Pen" => QuickStyles.Pens(), "Spotlight" => QuickStyles.Spotlights(), "Stamp" => QuickStyles.Stamps(), "Magnify" => QuickStyles.Lenses(), _ => Array.Empty<Annotation>(),
    };

    /// <param name="current">The look in use, so its tile is ringed and it can be saved.</param>
    public static FrameworkElement Build(EditorTool tool, Annotation current, Action<Annotation> pick, Action changed)
    {
        var group = GroupFor(tool);
        var root = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, Studio.Gap, 0, Studio.Gap) };
        var currentKey = QuickStyles.Key(current);
        var mine = StyleFavorites.For(group);
        bool saved = mine.Any(m => QuickStyles.Key(m) == currentKey);
        var save = Ui.IconButton(saved ? Ui.Glyph.StarFilled : Ui.Glyph.Star, saved ? "This style is in your favorites" : "Save the current style to your favorites", () => { StyleFavorites.Add(group, current); changed(); }, saved ? null : "Save style", 13);
        save.Margin = new Thickness(0);
        save.Padding = new Thickness(8, 4, 8, 4);
        DockPanel.SetDock(save, Dock.Right);
        head.Children.Add(save);
        head.Children.Add(Ui.Label("Quick styles", size: Studio.Body, weight: FontWeights.SemiBold));
        root.Children.Add(head);

        var grid = new UniformGrid { Columns = 3, Margin = new Thickness(-3, 0, -3, 4) };
        bool marked = false;
        void Tile(Annotation look, bool favorite)
        {
            var key = QuickStyles.Key(look);
            bool on = !marked && key == currentKey;
            marked |= on;
            var content = new Grid();
            content.Children.Add(new Image { Source = Preview(look, group), Stretch = Stretch.Uniform });
            if (favorite) content.Children.Add(Ui.Icon(Ui.Glyph.StarFilled, 9).Also(i => { i.HorizontalAlignment = HorizontalAlignment.Right; i.VerticalAlignment = VerticalAlignment.Top; i.Margin = new Thickness(0, 2, 2, 0); i.SetResourceReference(TextBlock.ForegroundProperty, "SD.Brand"); }));
            var b = new ToolButton { Content = content, Height = 48, Margin = new Thickness(3), IsChecked = on, Background = TileBrush(look), Style = (Style)Application.Current.FindResource("SD.Tile"), ToolTip = favorite ? "Your saved style. Right-click to remove it." : null };
            Ui.AutomationName(b, (favorite ? "Saved " : "") + group + $" style {grid.Children.Count + 1}");
            b.Click += (_, _) => pick(look);
            if (favorite)
            {
                var del = new MenuItem { Header = "Remove from favorites" };
                del.Click += (_, _) => { StyleFavorites.Remove(group, look); changed(); };
                b.ContextMenu = new ContextMenu { Items = { del } };
            }
            grid.Children.Add(b);
        }
        var mineKeys = mine.Select(QuickStyles.Key).ToHashSet();
        foreach (var m in mine.ToList()) Tile(m, true);
        foreach (var s in BuiltIn(group)) if (!mineKeys.Contains(QuickStyles.Key(s))) Tile(s, false);
        root.Children.Add(grid);
        return root;
    }

    private static readonly Brush Paper = new SolidColorBrush(Color.FromRgb(0xE9, 0xEC, 0xF1)), Slate = new SolidColorBrush(Color.FromRgb(0x3A, 0x3E, 0x46));

    /// <summary>Dark looks sit on a light tile and pale looks on a dark one, so every style can be seen in either theme.</summary>
    private static Brush TileBrush(Annotation a)
    {
        var c = a is TextAnnotation { Fill.A: 0 } t ? t.Foreground : a is TextAnnotation or StepMarkerAnnotation or StampAnnotation || a.Stroke.A == 0 ? a.Fill : a.Stroke;
        double light = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;
        return ThemeManager.IsDark ? (light < 0.3 ? Paper : Slate) : (light > 0.75 ? Slate : Paper);
    }

    /// <summary>Draws the look with the same renderer the canvas uses, so a tile shows exactly what you'll get.</summary>
    private static ImageSource Preview(Annotation look, string group)
    {
        const int W = 160, H = 104;
        var key = group + (ThemeManager.IsDark ? "d" : "l") + QuickStyles.Key(look);
        if (Previews.TryGetValue(key, out var hit)) return hit;
        var a = look.Clone();
        var doc = new AnnotationDocument(W, H);
        bool page = false; // looks that act on what is underneath need something underneath
        switch (a)
        {
            case ArrowAnnotation ar: ar.Start = new PointD(26, 82); ar.End = new PointD(134, 24); ar.Control = new PointD(80, 53); break;
            case HighlightAnnotation h: h.Rect = new RectD(22, 38, 96, 28); page = true; break;
            case ShapeAnnotation s: s.Rect = new RectD(28, 22, 104, 60); break;
            case TextAnnotation t:
                t.Text = group == "Callout" ? "Aa" : "Text";
                t.FontSize = Math.Min(t.FontSize, 34) * 1.25;
                AnnotationRenderer.Measure(t, 1);
                t.Position = new PointD((W - t.Box.Width) / 2, (H - t.Box.Height) / 2 - (group == "Callout" ? 14 : 0));
                if (group == "Callout") t.CalloutTarget = new PointD(34, 96);
                break;
            case StepMarkerAnnotation m: m.Center = new PointD(W / 2.0, H / 2.0); m.Size = 64; m.Number = 1; break;
            case StampAnnotation st: st.Center = new PointD(W / 2.0, H / 2.0); st.Size = 66; break;
            case MagnifyAnnotation mg: mg.Center = new PointD(W / 2.0, H / 2.0); mg.Size = 84; page = true; break;
            case RedactionAnnotation r: r.Rect = new RectD(44, 14, 100, 76); page = true; break;
            case FreehandAnnotation f: f.Points = Enumerable.Range(0, 25).Select(i => new PointD(26 + i * 4.5, 52 - Math.Sin(i / 24.0 * Math.PI * 2) * 24)).ToList(); break;
            case SpotlightAnnotation sp: sp.Rect = new RectD(46, 22, 70, 60); page = true; break;
        }
        doc.Items.Add(a);

        var root = new ContainerVisual();
        if (page)
        {
            var bg = new DrawingVisual();
            using (var dc = bg.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, W, H));
                var ink = new SolidColorBrush(Color.FromRgb(0x3A, 0x42, 0x52));
                foreach (var (y, w) in new[] { (16, 116), (47, 92), (78, 108) })
                    for (int x = 18; x < 18 + w; x += 17) dc.DrawRoundedRectangle(ink, null, new Rect(x, y, 13, 11), 2, 2);
            }
            root.Children.Add(bg);
            if (a is RedactionAnnotation)
            {
                var rb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
                rb.Render(root);
                var done = doc.ApplyRedactions(new FormatConvertedBitmap(rb, PixelFormats.Bgra32, null, 0).ToPixelBuffer()).ToBitmapSource();
                done.Freeze();
                return Previews[key] = done;
            }
        }
        ImageSource? under = null;
        if (a is MagnifyAnnotation)
        {
            var rb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
            rb.Render(root);
            under = rb;
        }
        var v = new DrawingVisual { Effect = a.Shadow ? AnnotationRenderer.ShadowEffect() : null };
        using (var dc = v.RenderOpen()) AnnotationRenderer.Draw(dc, a, doc, 1, under: under);
        root.Children.Add(v);
        var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(root);
        rtb.Freeze();
        return Previews[key] = rtb;
    }
}
