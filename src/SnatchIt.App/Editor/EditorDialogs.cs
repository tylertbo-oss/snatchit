using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SnatchIt.App.Capture;
using SnatchIt.App.Shell;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;
using SnatchIt.Core.Library;

namespace SnatchIt.App.Editor;

/// <summary>Base for small modal dialogs: title, body, OK/Cancel.</summary>
public abstract class DialogBase : ThemedWindow
{
    protected readonly StackPanel Body = new();
    private readonly Button _ok;

    protected DialogBase(string title, string okText, double width = 380)
    {
        Title = title;
        Width = width;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MaxHeight = SystemParameters.WorkArea.Height;
        var root = new StackPanel { Margin = new Thickness(Studio.Inset + Studio.Gap) };
        root.Children.Add(Ui.Label(title, size: Studio.Heading, weight: FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 0, 0, 12)));
        root.Children.Add(Body);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        _ok = Ui.Button(okText, () => { if (Validate()) { DialogResult = true; } }, primary: true);
        _ok.IsDefault = true;
        bar.Children.Add(_ok);
        bar.Children.Add(Ui.Button("Cancel", () => DialogResult = false).Also(b => b.IsCancel = true));
        root.Children.Add(bar);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Loaded += (_, _) => Motion.FadeIn(root);
    }

    protected virtual bool Validate() => true;
    protected bool OkEnabled { set => _ok.IsEnabled = value; }
}

public sealed class ResizeDialog : DialogBase
{
    public int NewWidth { get; private set; }
    public int NewHeight { get; private set; }

    private readonly int _w, _h;
    private bool _syncing;

    public ResizeDialog(int width, int height) : base("Resize image", "Resize")
    {
        _w = width; _h = height;
        NewWidth = width; NewHeight = height;
        bool lockAspect = true;
        TextBox wBox = null!, hBox = null!, pBox = null!;

        void Update(int? w, int? h, int? pct)
        {
            if (_syncing) return;
            _syncing = true;
            if (pct is { } p) { NewWidth = Math.Max(1, _w * p / 100); NewHeight = Math.Max(1, _h * p / 100); wBox.Text = NewWidth.ToString(); hBox.Text = NewHeight.ToString(); }
            else if (w is { } ww)
            {
                NewWidth = ww;
                if (lockAspect) { NewHeight = Math.Max(1, (int)Math.Round(ww * (double)_h / _w)); hBox.Text = NewHeight.ToString(); }
                pBox.Text = Math.Round(100.0 * NewWidth / _w).ToString();
            }
            else if (h is { } hh)
            {
                NewHeight = hh;
                if (lockAspect) { NewWidth = Math.Max(1, (int)Math.Round(hh * (double)_w / _h)); wBox.Text = NewWidth.ToString(); }
                pBox.Text = Math.Round(100.0 * NewHeight / _h).ToString();
            }
            _syncing = false;
        }

        wBox = Ui.IntBox(width, 1, 20000, v => Update(v, null, null));
        hBox = Ui.IntBox(height, 1, 20000, v => Update(null, v, null));
        pBox = Ui.IntBox(100, 1, 1000, v => Update(null, null, v), 60);
        var row = new WrapPanel();
        row.Children.Add(Ui.Labeled("Width (px)", wBox));
        row.Children.Add(Ui.Labeled("Height (px)", hBox));
        row.Children.Add(Ui.Labeled("Percent", pBox));
        Body.Children.Add(Ui.Label($"Currently {width} × {height} pixels. Annotations scale with the image.", true, 12).Also(t => t.Margin = new Thickness(0, 0, 0, 10)));
        Body.Children.Add(row);
        Body.Children.Add(Ui.Check("Keep proportions", true, v => lockAspect = v));
        Loaded += (_, _) => { wBox.Focus(); wBox.SelectAll(); };
    }
}

public sealed class BorderDialog : DialogBase
{
    public int Thickness { get; private set; } = 12;
    public ArgbColor Color { get; private set; } = ArgbColor.White;

    public BorderDialog() : base("Add a border", "Add border")
    {
        Body.Children.Add(Ui.Slider("Thickness (px)", 1, 200, Thickness, v => Thickness = (int)v));
        Body.Children.Add(Ui.ColorPicker("Color", Colors.White, c => Color = AnnotationRenderer.ToArgb(c)));
    }
}

/// <summary>Picks several captures (from the library or from files) and lays them out into one image.</summary>
public sealed class CombineDialog : DialogBase
{
    public PixelBuffer? Result { get; private set; }

    private sealed class Entry
    {
        public required string Name { get; init; }
        public required Func<PixelBuffer> Load { get; init; }
        public BitmapSource? Thumb { get; init; }
    }

    private readonly ObservableCollection<Entry> _chosen = new();
    private readonly ListBox _list = new() { Height = 180, Margin = new Thickness(0, 4, 0, 4) };
    private readonly Image _preview = new() { Stretch = Stretch.Uniform, Height = 220 };
    private readonly TextBlock _previewInfo = Ui.Label("", true, 12);
    private CombineLayout _layout = CombineLayout.Vertical;
    private CombineAlignment _align = CombineAlignment.Center;
    private int _spacing = 16, _padding = 16, _columns = 2;
    private bool _normalize;
    private ArgbColor _bg = ArgbColor.White;

    public CombineDialog(PixelBuffer current, long? currentId) : base("Combine images", "Combine", 760)
    {
        _chosen.Add(new Entry { Name = "This image", Load = () => current, Thumb = current.ToBitmapSource() });
        _list.ItemsSource = _chosen;
        _list.ItemTemplate = ItemTemplate();

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new StackPanel();
        left.Children.Add(Ui.Label("Images, in order", true, 12));
        left.Children.Add(_list);
        var listBar = new WrapPanel();
        listBar.Children.Add(Ui.IconButton(Ui.Glyph.Library, "Add recent captures from your library", () => AddFromLibrary(currentId), "Library"));
        listBar.Children.Add(Ui.IconButton(Ui.Glyph.Folder, "Add image files", AddFiles, "Files"));
        listBar.Children.Add(Ui.IconButton(Ui.Glyph.Up, "Move up", () => Move(-1)));
        listBar.Children.Add(Ui.IconButton(Ui.Glyph.Down, "Move down", () => Move(1)));
        listBar.Children.Add(Ui.IconButton(Ui.Glyph.Delete, "Remove", () => { if (_list.SelectedItem is Entry e) { _chosen.Remove(e); Refresh(); } }));
        left.Children.Add(listBar);
        left.Children.Add(Ui.Labeled("Layout", Ui.Combo(new[] { (CombineLayout.Vertical, "Stacked (top to bottom)"), (CombineLayout.Horizontal, "Side by side"), (CombineLayout.Grid, "Grid") }, _layout, v => { _layout = v; Refresh(); })));
        left.Children.Add(Ui.Labeled("Alignment", Ui.Combo(new[] { (CombineAlignment.Start, "Start"), (CombineAlignment.Center, "Centre"), (CombineAlignment.End, "End") }, _align, v => { _align = v; Refresh(); })));
        left.Children.Add(Ui.Slider("Grid columns", 2, 6, _columns, v => { _columns = (int)v; Refresh(); }));
        left.Children.Add(Ui.Slider("Spacing (px)", 0, 120, _spacing, v => { _spacing = (int)v; Refresh(); }));
        left.Children.Add(Ui.Slider("Outer margin (px)", 0, 120, _padding, v => { _padding = (int)v; Refresh(); }));
        left.Children.Add(Ui.Check("Make images the same width / height", false, v => { _normalize = v; Refresh(); }));
        left.Children.Add(Ui.ColorPicker("Background", Colors.White, c => { _bg = AnnotationRenderer.ToArgb(c); Refresh(); }));
        grid.Children.Add(left);

        var right = new StackPanel();
        right.Children.Add(Ui.Label("Preview", true, 12));
        right.Children.Add(new Border { Child = _preview, Padding = new Thickness(8), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 4, 0, 6) }.Brush(Border.BackgroundProperty, "SD.Canvas"));
        right.Children.Add(_previewInfo);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        Body.Children.Add(grid);
        Refresh();
    }

    private static DataTemplate ItemTemplate()
    {
        var f = new FrameworkElementFactory(typeof(StackPanel));
        f.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var img = new FrameworkElementFactory(typeof(Image));
        img.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding(nameof(Entry.Thumb)));
        img.SetValue(WidthProperty, 48.0);
        img.SetValue(HeightProperty, 32.0);
        img.SetValue(Image.StretchProperty, Stretch.Uniform);
        img.SetValue(MarginProperty, new Thickness(0, 2, 8, 2));
        var txt = new FrameworkElementFactory(typeof(TextBlock));
        txt.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Entry.Name)));
        txt.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        txt.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        f.AppendChild(img);
        f.AppendChild(txt);
        return new DataTemplate { VisualTree = f };
    }

    private void Move(int delta)
    {
        if (_list.SelectedItem is not Entry e) return;
        int i = _chosen.IndexOf(e), j = i + delta;
        if (j < 0 || j >= _chosen.Count) return;
        _chosen.Move(i, j);
        _list.SelectedItem = e;
        Refresh();
    }

    private void AddFiles()
    {
        var dlg = new OpenFileDialog { Multiselect = true, Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff" };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var f in dlg.FileNames)
        {
            try
            {
                var bmp = Bitmaps.LoadFile(f);
                _chosen.Add(new Entry { Name = Path.GetFileName(f), Load = () => bmp.ToPixelBuffer(), Thumb = bmp });
            }
            catch (Exception ex) { Log.Error("Combine: loading " + f, ex); }
        }
        Refresh();
    }

    private void AddFromLibrary(long? exclude)
    {
        var picker = new LibraryPicker(exclude) { Owner = this };
        if (picker.ShowDialog() != true) return;
        foreach (var item in picker.Selected)
        {
            BitmapSource? thumb = null;
            try { if (item.ThumbnailPath != null && File.Exists(item.ThumbnailPath)) thumb = Bitmaps.LoadFile(item.ThumbnailPath); }
            catch (Exception ex) { Log.Error("Loading a library thumbnail", ex); }
            var path = item.FilePath;
            _chosen.Add(new Entry { Name = item.Title, Load = () => Bitmaps.LoadFile(path).ToPixelBuffer(), Thumb = thumb });
        }
        Refresh();
    }

    private List<PixelBuffer>? _cache;

    private CombineOptions Options => new()
    {
        Layout = _layout, Alignment = _align, Spacing = _spacing, Padding = _padding, GridColumns = _columns, Background = _bg, NormalizeSize = _normalize,
    };

    private void Refresh()
    {
        _cache = null;
        OkEnabled = _chosen.Count >= 2;
        if (_chosen.Count < 2) { _preview.Source = null; _previewInfo.Text = "Add at least one more image."; return; }
        try
        {
            var sizes = Images().Select(i => (i.Width, i.Height)).ToList();
            ImageOps.Layout(sizes, Options, out int w, out int h);
            _previewInfo.Text = $"Result: {w} × {h} pixels";
            // Preview from small versions so it stays quick with big screenshots.
            double scale = Math.Min(1, 700.0 / Math.Max(w, h));
            var small = Images().Select(i => scale < 1 ? ImageOps.Resize(i, Math.Max(1, (int)(i.Width * scale)), Math.Max(1, (int)(i.Height * scale))) : i).ToList();
            var o = Options with { Spacing = (int)Math.Round(_spacing * scale), Padding = (int)Math.Round(_padding * scale) };
            _preview.Source = ImageOps.Combine(small, o).ToBitmapSource();
        }
        catch (Exception ex) { _previewInfo.Text = "Couldn't build a preview: " + ex.Message; }
    }

    private List<PixelBuffer> Images() => _cache ??= _chosen.Select(e => e.Load()).ToList();

    protected override bool Validate()
    {
        try
        {
            Result = ImageOps.Combine(Images(), Options);
            return true;
        }
        catch (Exception ex)
        {
            Ui.Error(this, "Couldn't combine", ex.Message);
            return false;
        }
    }
}

/// <summary>Grid of recent image captures to choose from.</summary>
public sealed class LibraryPicker : DialogBase
{
    public List<CaptureItem> Selected { get; } = new();

    public LibraryPicker(long? exclude) : base("Choose captures", "Add", 640)
    {
        var list = new ListBox { Height = 380, SelectionMode = SelectionMode.Extended };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        var items = AppServices.Library.Search(SearchQuery.Parse("kind:image"), LibrarySort.Newest, 200).Where(i => i.Id != exclude && File.Exists(i.FilePath)).ToList();
        foreach (var it in items)
        {
            var sp = new StackPanel { Width = 132, Margin = new Thickness(4) };
            var img = new Image { Height = 80, Stretch = Stretch.Uniform };
            try { if (it.ThumbnailPath != null && File.Exists(it.ThumbnailPath)) img.Source = Bitmaps.LoadFile(it.ThumbnailPath); }
            catch (Exception ex) { Log.Error("Loading a library thumbnail", ex); }
            sp.Children.Add(img);
            sp.Children.Add(new TextBlock { Text = it.Title, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) });
            list.Items.Add(new ListBoxItem { Content = sp, Tag = it });
        }
        list.SelectionChanged += (_, _) => { Selected.Clear(); Selected.AddRange(list.SelectedItems.Cast<ListBoxItem>().Select(i => (CaptureItem)i.Tag)); };
        list.MouseDoubleClick += (_, _) => { if (Selected.Count > 0) DialogResult = true; };
        Body.Children.Add(Ui.Label(items.Count == 0 ? "No other image captures yet." : "Ctrl-click or Shift-click to choose several.", true, 12).Also(t => t.Margin = new Thickness(0, 0, 0, 8)));
        Body.Children.Add(list);
    }

    protected override bool Validate() => Selected.Count > 0;
}
