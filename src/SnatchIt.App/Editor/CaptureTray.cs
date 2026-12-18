using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnatchIt.App.Capture;
using SnatchIt.App.Library;
using SnatchIt.App.Shell;
using SnatchIt.Core.Library;

namespace SnatchIt.App.Editor;

/// <summary>The strip of recent captures along the bottom of the editor. Click to open, drag out to share.</summary>
public sealed class CaptureTray : Border
{
    private const int MaxItems = 60;
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 8, 8, 8) };
    private readonly ScrollViewer _scroll;
    private readonly Dictionary<long, (ToggleButton Tile, DateTime Modified, Image Picture)> _tiles = new();
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly TextBlock _empty = Ui.Label("Your captures will line up here.", true, 13);
    private long? _current;
    private Point? _press;

    public event Action<CaptureItem>? Opened;
    /// <summary>Raised after the user deletes captures, with the ids that went.</summary>
    public event Action<IReadOnlyList<CaptureItem>>? Deleting;

    public CaptureTray()
    {
        BorderThickness = new Thickness(0, 1, 0, 0);
        this.Brush(BorderBrushProperty, "SD.Stroke").Brush(BackgroundProperty, "SD.Sidebar");
        _scroll = new ScrollViewer { Content = _row, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        _scroll.PreviewMouseWheel += (_, e) => { _scroll.ScrollToHorizontalOffset(_scroll.HorizontalOffset - e.Delta); e.Handled = true; };
        _empty.Margin = new Thickness(16, 30, 16, 30);
        var g = new Grid { MinHeight = 108 };
        g.Children.Add(_empty);
        g.Children.Add(_scroll);
        Child = g;
        _refresh.Tick += (_, _) => { _refresh.Stop(); Reload(); };
        EventHandler changed = (_, _) => Dispatcher.BeginInvoke(() => { _refresh.Stop(); _refresh.Start(); });
        Loaded += (_, _) => { AppServices.Library.Changed -= changed; AppServices.Library.Changed += changed; Reload(); };
        Unloaded += (_, _) => AppServices.Library.Changed -= changed;
    }

    public void SetCurrent(long? id)
    {
        _current = id;
        foreach (var (k, t) in _tiles) t.Tile.IsChecked = k == id;
        if (id is { } i && _tiles.TryGetValue(i, out var cur)) cur.Tile.BringIntoView();
    }

    public void Reload()
    {
        var items = AppServices.Library.Search(new SearchQuery(), LibrarySort.Newest, MaxItems);
        _empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var keep = items.Select(i => i.Id).ToHashSet();
        foreach (var gone in _tiles.Keys.Where(k => !keep.Contains(k)).ToList()) _tiles.Remove(gone);
        _row.Children.Clear();
        foreach (var item in items)
        {
            if (!_tiles.TryGetValue(item.Id, out var t)) t = Make(item);
            if (t.Modified != item.ModifiedUtc) { _ = LoadAsync(item, t.Picture); t.Modified = item.ModifiedUtc; }
            t.Tile.Tag = item;
            t.Tile.ToolTip = $"{item.Title}\n{(item.Width > 0 ? $"{item.Width} × {item.Height}  ·  " : "")}{item.CreatedUtc.ToLocalTime():MMM d, h:mm tt}";
            t.Tile.IsChecked = item.Id == _current;
            _tiles[item.Id] = t;
            _row.Children.Add(t.Tile);
        }
    }

    private (ToggleButton, DateTime, Image) Make(CaptureItem item)
    {
        var pic = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(pic, BitmapScalingMode.HighQuality);
        var g = new Grid();
        g.Children.Add(pic);
        var glyph = item.Kind switch { CaptureKind.Video => Ui.Glyph.Play, CaptureKind.Gif => Ui.Glyph.Gif, CaptureKind.Instruction => Ui.Glyph.Steps, _ => null };
        if (glyph != null)
            g.Children.Add(new Border { Child = Ui.Icon(glyph, 12).Also(i => i.Foreground = Brushes.White), Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x18, 0x18, 0x18)), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 3, 6, 3), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4) });
        var b = new ToggleButton { Content = g, Width = 132, Height = 84, Margin = new Thickness(4, 0, 4, 0), Style = (Style)Application.Current.FindResource("SD.Tile") };
        Ui.AutomationName(b, item.Title);
        b.Click += (_, _) => { b.IsChecked = ((CaptureItem)b.Tag).Id == _current; Opened?.Invoke((CaptureItem)b.Tag); };
        b.PreviewMouseLeftButtonDown += (_, e) => _press = e.GetPosition(this);
        b.PreviewMouseMove += (_, e) =>
        {
            if (_press is not { } s || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - s.X) < 8 && Math.Abs(p.Y - s.Y) < 8) return;
            _press = null;
            b.ReleaseMouseCapture();
            var f = ((CaptureItem)b.Tag).FilePath;
            if (File.Exists(f)) DragDrop.DoDragDrop(b, new DataObject(DataFormats.FileDrop, new[] { f }), DragDropEffects.Copy);
        };
        b.ContextMenu = Menu(b);
        return (b, DateTime.MinValue, pic);
    }

    private ContextMenu Menu(ToggleButton b)
    {
        CaptureItem It() => (CaptureItem)b.Tag;
        var m = new ContextMenu();
        MenuItem Add(string text, Action a) { var i = new MenuItem { Header = text }; i.Click += (_, _) => a(); m.Items.Add(i); return i; }
        Add("Open", () => Opened?.Invoke(It()));
        Add("Copy", () =>
        {
            if (It().Kind == CaptureKind.Image) { var bmp = Bitmaps.LoadFile(It().FilePath); ClipboardHelper.SetImage(bmp); }
            else ClipboardHelper.SetFiles(new[] { It().FilePath });
        });
        var fav = Add("Favorite", () => AppServices.Library.SetFavorite(It().Id, !It().Favorite));
        Add("Show in folder", () => AppServices.OpenInExplorer(It().FilePath));
        m.Items.Add(new Separator());
        Add("Delete", () =>
        {
            bool recycle = AppServices.Settings.Cleanup.UseRecycleBin;
            if (Ui.Ask(Window.GetWindow(this), "Delete this capture?", $"\"{It().Title}\" will be {(recycle ? "moved to the Recycle Bin" : "deleted permanently")}.", MessageBoxButton.YesNo, "Delete", "Keep") != MessageBoxResult.Yes) return;
            var gone = new[] { It() };
            Deleting?.Invoke(gone);
            LibraryMaintenance.Delete(gone, recycle);
        });
        m.Opened += (_, _) => fav.Header = It().Favorite ? "Remove from favorites" : "Add to favorites";
        return m;
    }

    private async Task LoadAsync(CaptureItem item, Image into)
    {
        try
        {
            if (item.ThumbnailPath == null || !File.Exists(item.ThumbnailPath))
            {
                await LibraryMaintenance.FillDetailsAsync(item);
                if (item.ThumbnailPath != null) AppServices.Library.Update(item);
            }
            var path = item.ThumbnailPath;
            if (path == null || !File.Exists(path)) return;
            into.Source = await Task.Run(() => Bitmaps.LoadThumbnail(path));
        }
        catch (Exception ex) { Log.Error("Tray thumbnail", ex); }
    }
}
