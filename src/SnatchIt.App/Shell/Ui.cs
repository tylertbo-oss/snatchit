using System.Windows;
using SnatchIt.App.Editor;
using SnatchIt.Core.Util;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SnatchIt.App.Shell;

/// <summary>Small factories for the code-built windows, so every screen shares spacing, icons and theme brushes.</summary>
public static class Ui
{
    // Segoe Fluent Icons / MDL2 glyphs used across the app.
    public static class Glyph
    {
        public const string Select = "\uE7C9", Arrow = "\uE72A", Rectangle = "\uE739", Ellipse = "\uEA3A", Highlight = "\uE7E6",
            Text = "\uE8D2", Redact = "\uED1A", Pen = "\uE70F", Spotlight = "\uE706", Crop = "\uE7A8",
            Undo = "\uE7A7", Redo = "\uE7A6", Save = "\uE74E", SaveAs = "\uE792", Copy = "\uE8C8", Delete = "\uE74D",
            RotateLeft = "\uE7AD", RotateRight = "\uE7AD", Flip = "\uE8AB", Resize = "\uE740", Ocr = "\uE8C1", Combine = "\uE8A9",
            Folder = "\uE838", ZoomIn = "\uE8A3", ZoomOut = "\uE71F", Fit = "\uE9A6", Close = "\uE711", Add = "\uE710",
            More = "\uE712", Settings = "\uE713", Search = "\uE721", Star = "\uE734", StarFilled = "\uE735", Tag = "\uE8EC",
            Video = "\uE714", Camera = "\uE722", Window = "\uE737", FullScreen = "\uE740", Timer = "\uE916", Scroll = "\uE8CB",
            Microphone = "\uE720", Speaker = "\uE767", Record = "\uE7C8", Stop = "\uE71A", Pause = "\uE769", Play = "\uE768",
            Library = "\uE8F1", Gif = "\uF4A9", Steps = "\uE9D5", Pin = "\uE718", Drag = "\uE759", Check = "\uE73E",
            Up = "\uE70E", Down = "\uE70D", Duplicate = "\uE8C8", Front = "\uE746", Back = "\uE747", Export = "\uEDE1",
            Cut = "\uE8C6", Image = "\uE91B", Refresh = "\uE72C", Info = "\uE946", Collection = "\uE8B7", Cursor = "\uE8B0",
            Share = "\uE72D", Mail = "\uE715", Print = "\uE749", Slides = "\uE8A1";
    }

    public static FontFamily IconFont => (FontFamily)Application.Current.FindResource("IconFont");

    public static T Brush<T>(this T fe, DependencyProperty prop, string key) where T : FrameworkElement
    {
        fe.SetResourceReference(prop, key);
        return fe;
    }

    public static TextBlock Icon(string glyph, double size = 16) => new()
    {
        Text = glyph,
        FontFamily = IconFont,
        FontSize = size,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    public static TextBlock Label(string text, bool secondary = false, double size = Studio.Body, FontWeight? weight = null)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        if (weight is { } w) t.FontWeight = w;
        if (secondary) t.SetResourceReference(TextBlock.ForegroundProperty, "SD.TextSecondary");
        return t;
    }

    public static TextBlock Header(string text) => new TextBlock
    {
        Text = text, FontSize = Studio.Small, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, Studio.Inset, 0, Studio.Gap),
    }.Brush(TextBlock.ForegroundProperty, "SD.TextSecondary");

    private static object Content(string glyph, string? text, double size)
    {
        if (string.IsNullOrEmpty(text)) return Icon(glyph, size);
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        if (!string.IsNullOrEmpty(glyph)) sp.Children.Add(Icon(glyph, size).Also(i => i.Margin = new Thickness(0, 0, 8, 0)));
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    /// <summary>A flat toolbar button. Tooltips include the shortcut so every action is discoverable.</summary>
    public static Button IconButton(string glyph, string tooltip, Action onClick, string? text = null, double size = 16)
    {
        var b = new Button
        {
            Content = Content(glyph, text, size),
            ToolTip = tooltip,
            Padding = text == null ? new Thickness(8) : new Thickness(10, 6, 12, 6),
            Margin = new Thickness(2),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
        };
        AutomationName(b, tooltip);
        b.Click += (_, _) => onClick();
        return b;
    }

    public static Button Button(string text, Action onClick, bool primary = false, string? glyph = null)
    {
        var b = new Button { Content = glyph == null ? text : Content(glyph, text, 14), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(4, 0, 0, 0), MinWidth = 80 };
        if (primary) b.SetResourceReference(FrameworkElement.StyleProperty, "SD.Primary");
        if (glyph != null) AutomationName(b, text); // otherwise screen readers hear an unnamed button
        b.Click += (_, _) => onClick();
        return b;
    }

    public static ToggleButton Toggle(string glyph, string tooltip, double size = 18, UIElement? custom = null)
    {
        var t = new ToggleButton
        {
            Content = custom ?? Icon(glyph, size),
            ToolTip = tooltip,
            Padding = new Thickness(8),
            Margin = new Thickness(2),
            Width = 40,
            Height = 40,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
        };
        AutomationName(t, tooltip);
        return t;
    }

    public static void AutomationName(DependencyObject d, string name) => System.Windows.Automation.AutomationProperties.SetName(d, name);

    public static Separator VSeparator() => new() { Width = 1, Margin = new Thickness(6, 6, 6, 6), Style = (Style)Application.Current.FindResource(ToolBar.SeparatorStyleKey) };

    public static Border Divider() => new Border { Height = 1, Margin = new Thickness(0, Studio.Gap, 0, Studio.Gap) }.Brush(Border.BackgroundProperty, "SD.Stroke");

    /// <summary>A labelled slider with a live value read-out.</summary>
    public static FrameworkElement Slider(string label, double min, double max, double value, Action<double> changed, string format = "0", double step = 1)
    {
        var grid = new Grid { Margin = new Thickness(0, Studio.Tight, 0, Studio.Tight) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition());
        var title = Label(label, secondary: true, size: Studio.Small);
        var val = Label(value.ToString(format), secondary: true, size: Studio.Small);
        val.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(val, 1);
        var s = new System.Windows.Controls.Slider { Minimum = min, Maximum = max, Value = value, SmallChange = step, LargeChange = step * 5, IsSnapToTickEnabled = step > 0, TickFrequency = step, Margin = new Thickness(0, 2, 0, 0) };
        AutomationName(s, label);
        Grid.SetRow(s, 1);
        Grid.SetColumnSpan(s, 2);
        s.ValueChanged += (_, e) => { val.Text = e.NewValue.ToString(format); changed(e.NewValue); };
        grid.Children.Add(title);
        grid.Children.Add(val);
        grid.Children.Add(s);
        return grid;
    }

    public static CheckBox Check(string label, bool value, Action<bool> changed)
    {
        var c = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, Studio.Tight, 0, Studio.Tight) };
        c.Checked += (_, _) => changed(true);
        c.Unchecked += (_, _) => changed(false);
        return c;
    }

    public static ComboBox Combo<T>(IEnumerable<(T Value, string Text)> items, T selected, Action<T> changed)
    {
        var c = new ComboBox { Margin = new Thickness(0, 2, 0, 4), HorizontalAlignment = HorizontalAlignment.Stretch };
        int i = 0, sel = 0;
        foreach (var (v, text) in items)
        {
            c.Items.Add(new ComboBoxItem { Content = text, Tag = v });
            if (EqualityComparer<T>.Default.Equals(v, selected)) sel = i;
            i++;
        }
        c.SelectedIndex = sel;
        // Tag may be null for "Original"-style choices of a nullable type, so cast instead of pattern matching.
        c.SelectionChanged += (_, _) => { if (c.SelectedItem is ComboBoxItem item && (item.Tag is T || item.Tag == null && default(T) == null)) changed((T)item.Tag!); };
        return c;
    }

    public static FrameworkElement Labeled(string label, UIElement control)
    {
        var sp = new StackPanel { Margin = new Thickness(0, Studio.Tight, 0, Studio.Tight) };
        sp.Children.Add(Label(label, secondary: true, size: Studio.Small));
        AutomationName(control, label);
        sp.Children.Add(control);
        return sp;
    }

    /// <summary>Fills the width up to a limit, from the left. A left-aligned panel with a MaxWidth would instead shrink to its content.</summary>
    public static Grid Column(UIElement content, double maxWidth)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = maxWidth });
        g.Children.Add(content);
        return g;
    }

    public static TextBox TextBox(string text, Action<string>? changed = null, string? placeholder = null)
    {
        var t = new TextBox { Text = text, Margin = new Thickness(0, 2, 0, 4) };
        if (placeholder != null) AutomationName(t, placeholder);
        if (changed != null) t.TextChanged += (_, _) => changed(t.Text);
        return t;
    }

    /// <summary>A numeric entry that accepts only whole numbers within range.</summary>
    public static TextBox IntBox(int value, int min, int max, Action<int> changed, double width = 80)
    {
        var t = new TextBox { Text = value.ToString(), Width = width, Margin = new Thickness(0, 2, 6, 4) };
        t.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsDigit);
        t.TextChanged += (_, _) => { if (int.TryParse(t.Text, out var v) && v >= min && v <= max) changed(v); };
        t.LostFocus += (_, _) => { if (!int.TryParse(t.Text, out var v)) t.Text = min.ToString(); else t.Text = Math.Clamp(v, min, max).ToString(); };
        return t;
    }

    public static readonly Color[] Palette =
    {
        Color.FromRgb(0xE8, 0x2C, 0x2C), Color.FromRgb(0xF2, 0x7A, 0x1A), Color.FromRgb(0xFF, 0xD4, 0x00), Color.FromRgb(0x2E, 0xB8, 0x5C),
        Color.FromRgb(0x1E, 0x88, 0xE5), Color.FromRgb(0x7E, 0x57, 0xC2), Color.FromRgb(0xE9, 0x1E, 0x8C), Color.FromRgb(0x00, 0x00, 0x00),
        Color.FromRgb(0x60, 0x60, 0x60), Color.FromRgb(0xB0, 0xB0, 0xB0), Color.FromRgb(0xFF, 0xFF, 0xFF), Colors.Transparent,
    };

    /// <summary>Swatches plus a hex box. Transparent appears as a crossed square.</summary>
    public static FrameworkElement ColorPicker(string label, Color value, Action<Color> changed, bool allowTransparent = true)
    {
        var root = new StackPanel { MaxWidth = 300, Margin = new Thickness(0, Studio.Tight, 0, 0) };
        var grid = new UniformGrid { Columns = 6, Margin = new Thickness(-2, Studio.Tight, -2, Studio.Gap) };
        var hex = new TextBox { Width = 92, Margin = new Thickness(0, 2, 0, 0), Text = Hex(value) };
        AutomationName(hex, label + " hex");
        var swatches = new List<(ToolButton Button, Color Color)>();
        bool updating = false;

        void Mark(Color c)
        {
            foreach (var (b, col) in swatches)
                b.IsChecked = col == c;
        }

        void Set(Color c, bool fromHex = false)
        {
            if (updating) return;
            updating = true;
            if (!fromHex) hex.Text = Hex(c);
            Mark(c);
            updating = false;
            changed(c);
        }

        void AddSwatch(UniformGrid target, Color c)
        {
            string name = c.A == 0 ? "No color" : Hex(c);
            var chip = new Border
            {
                Background = new SolidColorBrush(c), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Studio.Tight),
            }.Brush(Border.BorderBrushProperty, "SD.StrokeStrong");
            if (c.A == 0)
                chip.Child = new Line
                {
                    X1 = 0, X2 = 1, Y1 = 1, Y2 = 0, Stretch = Stretch.Fill,
                    Margin = new Thickness(Studio.Tight), StrokeThickness = 2,
                }.Brush(Shape.StrokeProperty, "SD.Danger");

            var button = new ToolButton
            {
                Content = chip, Height = 34, MinWidth = 30, Margin = new Thickness(2),
                Style = (Style)Application.Current.FindResource("SD.Tile"),
                Cursor = Cursors.Hand, ToolTip = name,
            };
            AutomationName(button, $"{label}, {name}");
            button.Click += (_, _) => Set(c);
            swatches.Add((button, c));
            target.Children.Add(button);
        }

        // Keep both rows full when the annotation requires an opaque color.
        foreach (var c in Palette)
            AddSwatch(grid, !allowTransparent && c.A == 0 ? Colors.Teal : c);
        Mark(value);
        hex.TextChanged += (_, _) =>
        {
            if (updating) return;
            if (TryParseColor(hex.Text, out var c)) Set(c, fromHex: true);
        };
        var row = new DockPanel();
        DockPanel.SetDock(hex, Dock.Right);
        row.Children.Add(hex);
        var preview = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(Studio.Tight), Margin = new Thickness(Studio.Gap, 2, Studio.Gap, 0), BorderThickness = new Thickness(1) };
        preview.SetResourceReference(Border.BorderBrushProperty, "SD.StrokeStrong");
        preview.SetBinding(Border.BackgroundProperty, new Binding("Text") { Source = hex, Converter = new HexToBrush() });
        DockPanel.SetDock(preview, Dock.Right);
        row.Children.Add(preview);
        row.Children.Add(Label(label, size: Studio.Body, weight: FontWeights.SemiBold));
        root.Children.Add(row);
        root.Children.Add(grid);

        var heading = Label("Recent colors", secondary: true, size: Studio.Small);
        var recent = new UniformGrid { Columns = ColorSamples.Capacity, Margin = grid.Margin };
        root.Children.Add(heading);
        root.Children.Add(recent);
        void RefreshRecent()
        {
            swatches.RemoveRange(Palette.Length, recent.Children.Count);
            recent.Children.Clear();
            foreach (var sample in ColorSamples.Recent(AppServices.Settings.RecentColors))
                if (TryParseColor(sample, out var c)) AddSwatch(recent, c);
            heading.Visibility = recent.Visibility = recent.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (TryParseColor(hex.Text, out var selected)) Mark(selected);
        }
        root.Loaded += (_, _) =>
        {
            SampledColors.Changed += RefreshRecent;
            RefreshRecent();
        };
        root.Unloaded += (_, _) => SampledColors.Changed -= RefreshRecent;
        return root;
    }

    public static string Hex(Color c) => c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    public static bool TryParseColor(string? s, out Color c)
    {
        c = default;
        if (!Core.Geometry.ArgbColor.TryParse(s, out var a)) return false;
        c = Color.FromArgb(a.A, a.R, a.G, a.B);
        return true;
    }

    private sealed class HexToBrush : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            TryParseColor(value as string, out var c) ? new SolidColorBrush(c) : Brushes.Transparent;
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => Binding.DoNothing;
    }

    public static T Also<T>(this T o, Action<T> a) { a(o); return o; }

    /// <summary>Simple themed message box that respects dark mode (the Win32 one does not).</summary>
    public static MessageBoxResult Ask(Window? owner, string title, string message, MessageBoxButton buttons, string? yes = null, string? no = null)
    {
        var w = new ThemedWindow
        {
            Title = title,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = owner == null,
        };
        if (owner is { IsLoaded: true }) w.Owner = owner;
        var result = buttons is MessageBoxButton.YesNoCancel or MessageBoxButton.OKCancel ? MessageBoxResult.Cancel : MessageBoxResult.No;
        var root = new StackPanel { Margin = new Thickness(Studio.Inset + Studio.Gap) };
        root.Children.Add(Label(title, size: Studio.Heading, weight: FontWeights.SemiBold));
        root.Children.Add(new ScrollViewer
        {
            Content = Label(message), Focusable = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = Math.Max(120, SystemParameters.WorkArea.Height * 0.5),
            Margin = new Thickness(0, Studio.Gap, 0, Studio.Inset),
        });
        root.Children.Add(Divider());
        var bar = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        void Add(string text, MessageBoxResult r, bool primary)
        {
            var b = Button(text, () => { result = r; w.Close(); }, primary);
            b.Margin = new Thickness(Studio.Gap, Studio.Tight, 0, Studio.Tight);
            if (primary) b.IsDefault = true;
            if (r is MessageBoxResult.Cancel || (buttons == MessageBoxButton.YesNo && r == MessageBoxResult.No)) b.IsCancel = true;
            bar.Children.Add(b);
        }
        switch (buttons)
        {
            case MessageBoxButton.OK: Add("OK", MessageBoxResult.OK, true); break;
            case MessageBoxButton.OKCancel: Add(yes ?? "OK", MessageBoxResult.OK, true); Add("Cancel", MessageBoxResult.Cancel, false); break;
            case MessageBoxButton.YesNo: Add(yes ?? "Yes", MessageBoxResult.Yes, true); Add(no ?? "No", MessageBoxResult.No, false); break;
            case MessageBoxButton.YesNoCancel: Add(yes ?? "Yes", MessageBoxResult.Yes, true); Add(no ?? "No", MessageBoxResult.No, false); Add("Cancel", MessageBoxResult.Cancel, false); break;
        }
        root.Children.Add(bar);
        w.Content = root;
        w.ShowDialog();
        return result;
    }

    public static void Error(Window? owner, string title, string message) => Ask(owner, title, message, MessageBoxButton.OK);
}
