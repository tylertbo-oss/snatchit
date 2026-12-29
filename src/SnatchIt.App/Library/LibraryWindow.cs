using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnatchIt.App.Capture;
using SnatchIt.App.Editor;
using SnatchIt.App.Recording;
using SnatchIt.App.Shell;
using SnatchIt.Core.Library;

namespace SnatchIt.App.Library;

/// <summary>One tile in the library grid. The thumbnail loads lazily off the UI thread.</summary>
public sealed class TileVm : INotifyPropertyChanged
{
    public CaptureItem Item { get; private set; }
    public TileVm(CaptureItem item) => Item = item;
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title => Item.Title;
    /// <summary>The name screen readers give the tile.</summary>
    public override string ToString() => $"{Title}, {Subtitle}";
    public string Subtitle => Item.Kind switch
    {
        CaptureKind.Video => $"{FormatDuration(Item.DurationMs)} · {Item.CreatedUtc.ToLocalTime():MMM d, h:mm tt}",
        CaptureKind.Gif => $"GIF · {Item.CreatedUtc.ToLocalTime():MMM d, h:mm tt}",
        CaptureKind.Instruction => $"Instructions · {Item.CreatedUtc.ToLocalTime():MMM d}",
        _ => $"{Item.Width}×{Item.Height} · {Item.CreatedUtc.ToLocalTime():MMM d, h:mm tt}",
    };
    public string KindGlyph => Item.Kind switch { CaptureKind.Video => Ui.Glyph.Video, CaptureKind.Gif => Ui.Glyph.Gif, CaptureKind.Instruction => Ui.Glyph.Steps, _ => "" };
    public Visibility FavoriteVisibility => Item.Favorite ? Visibility.Visible : Visibility.Collapsed;
    public Visibility KindVisibility => Item.Kind == CaptureKind.Image ? Visibility.Collapsed : Visibility.Visible;

    // The visible Image keeps its bitmap alive. Scrolling through thousands of captures
    // must not pin every decoded thumbnail for the lifetime of the library window.
    private static readonly SemaphoreSlim DecodeSlots = new(4);
    private WeakReference<BitmapSource>? _thumb;
    private bool _loading, _failed;
    private int _generation;
    public string Placeholder => _failed ? "No preview" : "Loading…";

    public BitmapSource? Thumb
    {
        get
        {
            if (_thumb != null && _thumb.TryGetTarget(out var image)) return image;
            if (!_loading && !_failed)
            {
                _loading = true;
                _ = LoadAsync(Item, _generation);
            }
            return null;
        }
    }

    private async Task LoadAsync(CaptureItem item, int generation)
    {
        await DecodeSlots.WaitAsync();
        try
        {
            if (generation != _generation) return;
            var path = item.ThumbnailPath;
            if (!await Task.Run(() => File.Exists(path)))
            {
                await LibraryMaintenance.FillDetailsAsync(item);
                if (generation != _generation) return;
                path = item.ThumbnailPath;
                if (path != null && ReferenceEquals(Item, item)) AppServices.Library.Update(item);
            }
            var image = path == null ? null : await Task.Run(() => Bitmaps.LoadThumbnail(path));
            if (generation != _generation) return;
            if (image != null) _thumb = new(image);
            else _failed = true;
        }
        catch (Exception ex)
        {
            if (generation == _generation) _failed = true;
            Log.Error("Load library preview", ex);
        }
        finally
        {
            DecodeSlots.Release();
            if (generation == _generation)
            {
                _loading = false;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Placeholder)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumb)));
            }
        }
    }

    public void Refresh(CaptureItem updated)
    {
        bool thumbChanged = updated.ThumbnailPath != Item.ThumbnailPath || updated.ModifiedUtc != Item.ModifiedUtc;
        Item = updated;
        if (thumbChanged) { _generation++; _thumb = null; _failed = _loading = false; }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public static string FormatDuration(long ms)
    {
        var t = TimeSpan.FromMilliseconds(ms);
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }
}

public sealed class LibraryWindow : ThemedWindow
{
    private const int PageSize = 300;

    private ObservableCollection<TileVm> _tiles = new();
    private readonly ListBox _grid = new() { SelectionMode = SelectionMode.Extended, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly TextBox _search = new() { MinWidth = 120, Padding = new Thickness(30, 6, 8, 6), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly StackPanel _sidebar = new();
    private readonly Border _details = new() { Width = 300, BorderThickness = new Thickness(1, 0, 0, 0) };
    private readonly TextBlock _count = Ui.Label("", size: Studio.Body, weight: FontWeights.SemiBold);
    private readonly StackPanel _empty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 380 };
    private readonly Button _retry;
    private readonly Button _more;
    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly DispatcherTimer _refreshDelay = new() { Interval = TimeSpan.FromMilliseconds(400) };

    private string _scope = "";          // filter from the sidebar (e.g. "type:video", "is:fav", "in:\"x\"")
    private string _scopeName = "All captures";
    private long? _scopeCollectionId;
    private LibrarySort _sort = LibrarySort.Newest;
    private int _limit = PageSize;

    public LibraryWindow()
    {
        Title = "SnatchIt Library";
        Width = 1240; Height = 800; MinWidth = 820; MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _more = Ui.Button("Show more", () => { _limit += PageSize; Reload(keepSelection: true); });
        _retry = Ui.Button("Retry", () => Reload(keepSelection: true), glyph: Ui.Glyph.Refresh);
        _retry.Visibility = Visibility.Collapsed;
        Content = BuildLayout();

        _searchDelay.Tick += (_, _) => { _searchDelay.Stop(); _limit = PageSize; Reload(); };
        _refreshDelay.Tick += (_, _) => { _refreshDelay.Stop(); Reload(keepSelection: true); BuildSidebar(); };
        _search.TextChanged += (_, _) => { _searchDelay.Stop(); _searchDelay.Start(); };
        EventHandler onChanged = (_, _) => Dispatcher.BeginInvoke(() => { _refreshDelay.Stop(); _refreshDelay.Start(); });
        AppServices.Library.Changed += onChanged;
        Closed += (_, _) => AppServices.Library.Changed -= onChanged;
        PreviewKeyDown += OnKey;

        BuildSidebar();
        Reload();
        Loaded += (_, _) => _search.Focus();
    }

    private UIElement BuildLayout()
    {
        var root = new DockPanel();

        // Sidebar
        var side = new Border { Width = 230, BorderThickness = new Thickness(0, 0, 1, 0) }
            .Brush(Border.BorderBrushProperty, "SD.Stroke").Brush(Border.BackgroundProperty, "SD.Sidebar");
        var sideDock = new DockPanel();
        var sideBottom = new StackPanel { Margin = new Thickness(12, 8, 12, 12) };
        sideBottom.Children.Add(Ui.IconButton(Ui.Glyph.Folder, "Open the storage folder", () => AppServices.OpenInExplorer(AppServices.Settings.StorageDirectory), "Storage folder").Also(b => b.HorizontalAlignment = HorizontalAlignment.Left));
        sideBottom.Children.Add(Ui.IconButton(Ui.Glyph.Delete, "Preview and run the cleanup policy", () => _ = CleanupAsync(), "Clean up…").Also(b => b.HorizontalAlignment = HorizontalAlignment.Left));
        sideBottom.Children.Add(Ui.IconButton(Ui.Glyph.Refresh, "Find files added to the storage folder outside SnatchIt", () => _ = RescanAsync(), "Rescan folder").Also(b => b.HorizontalAlignment = HorizontalAlignment.Left));
        DockPanel.SetDock(sideBottom, Dock.Bottom);
        sideDock.Children.Add(sideBottom);
        sideDock.Children.Add(new ScrollViewer { Content = _sidebar, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8, 12, 8, 4) });
        side.Child = sideDock;
        DockPanel.SetDock(side, Dock.Left);
        root.Children.Add(side);

        // Details pane
        _details.Brush(Border.BorderBrushProperty, "SD.Stroke").Brush(Border.BackgroundProperty, "SD.Surface");
        _details.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_details, Dock.Right);

        // Top bar
        var top = new DockPanel { Margin = new Thickness(20, 14, 20, 8) };
        var searchHost = new Grid();
        searchHost.Children.Add(_search);
        searchHost.Children.Add(Ui.Icon(Ui.Glyph.Search, 14).Also(i => { i.HorizontalAlignment = HorizontalAlignment.Left; i.Margin = new Thickness(10, 0, 0, 0); i.IsHitTestVisible = false; i.SetResourceReference(TextBlock.ForegroundProperty, "SD.TextSecondary"); }));
        _search.ToolTip = "Try tag:work, type:video, is:fav, or date:week";
        var hint = Ui.Label("Search text, tags, or filenames", true, Studio.Body);
        hint.TextWrapping = TextWrapping.NoWrap;
        hint.TextTrimming = TextTrimming.CharacterEllipsis;
        hint.IsHitTestVisible = false; hint.Margin = new Thickness(32, 0, 0, 0);
        hint.SetBinding(VisibilityProperty, new Binding("Text") { Source = _search, Converter = new EmptyToVisible() });
        searchHost.Children.Add(hint);
        Ui.AutomationName(_search, "Search captures");

        var right = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0) };
        right.Children.Add(Ui.Combo(new[] { (LibrarySort.Newest, "Newest first"), (LibrarySort.Oldest, "Oldest first"), (LibrarySort.Largest, "Largest first"), (LibrarySort.Name, "Name"), (LibrarySort.Relevance, "Best match") },
            _sort, s => { _sort = s; Reload(); }).Also(c => { c.Width = 150; c.Margin = new Thickness(0); }));
        var size = new Slider { Minimum = 140, Maximum = 380, Value = 220, Width = 110, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Thumbnail size" };
        Ui.AutomationName(size, "Thumbnail size");
        right.Children.Add(size);
        var capture = Ui.Button("Capture", () => AppController.TogglePanel(forceShow: true), primary: true, glyph: Ui.Glyph.Add);
        capture.Margin = new Thickness(Studio.Inset, 0, 0, 0);
        DockPanel.SetDock(capture, Dock.Right);
        top.Children.Add(capture);
        top.Children.Add(searchHost);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var status = new DockPanel { Margin = new Thickness(22, 0, 20, 6) };
        DockPanel.SetDock(right, Dock.Right);
        status.Children.Add(right);
        DockPanel.SetDock(_retry, Dock.Right);
        status.Children.Add(_retry);
        status.Children.Add(_count);
        DockPanel.SetDock(status, Dock.Top);
        root.Children.Add(status);
        root.Children.Add(_details);

        // Grid
        _grid.ItemsSource = _tiles;
        _grid.ItemTemplate = TileTemplate();
        var panel = new FrameworkElementFactory(typeof(CaptureGridPanel));
        panel.SetBinding(CaptureGridPanel.TileWidthProperty, new Binding(nameof(Slider.Value)) { Source = size });
        _grid.ItemsPanel = new ItemsPanelTemplate(panel);
        VirtualizingPanel.SetIsVirtualizing(_grid, true);
        VirtualizingPanel.SetVirtualizationMode(_grid, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(_grid, true);
        var tileStyle = new Style(typeof(ListBoxItem), TryFindResource(typeof(ListBoxItem)) as Style);
        tileStyle.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        tileStyle.Setters.Add(new Setter(VerticalContentAlignmentProperty, VerticalAlignment.Stretch));
        tileStyle.Setters.Add(new Setter(PaddingProperty, new Thickness(6)));
        tileStyle.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(2)));
        var focus = new Trigger { Property = IsKeyboardFocusWithinProperty, Value = true };
        focus.Setters.Add(new Setter(BorderBrushProperty, new DynamicResourceExtension("SD.Accent")));
        tileStyle.Triggers.Add(focus);
        _grid.ItemContainerStyle = tileStyle;
        Ui.AutomationName(_grid, "Captures");
        ScrollViewer.SetHorizontalScrollBarVisibility(_grid, ScrollBarVisibility.Disabled);
        _grid.Padding = new Thickness(12, 0, 12, 12);
        _grid.SelectionChanged += (_, _) => ShowDetails();
        _grid.MouseDoubleClick += (_, e) => { if (!FromAction(e) && ItemUnder(e) is { } t) AppController.OpenItem(t.Item); };
        _grid.ContextMenuOpening += (_, e) => { if (Selection().Count == 0) e.Handled = true; else _grid.ContextMenu = ItemMenu(); };
        _grid.ContextMenu = new ContextMenu();
        _grid.PreviewMouseMove += OnDragOut;
        _grid.PreviewMouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(_grid);
        _grid.AllowDrop = true;
        _grid.Drop += OnDropIn;

        var gridHost = new Grid();
        gridHost.Children.Add(new DockPanel().Also(d =>
        {
            var morePanel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 12) };
            morePanel.Children.Add(_more);
            DockPanel.SetDock(morePanel, Dock.Bottom);
            d.Children.Add(morePanel);
            d.Children.Add(_grid);
        }));
        _empty.AllowDrop = true;
        _empty.Drop += OnDropIn;
        gridHost.Children.Add(_empty);
        root.Children.Add(gridHost);
        return root;
    }

    private sealed class EmptyToVisible : IValueConverter
    {
        public object Convert(object value, Type t, object p, System.Globalization.CultureInfo c) => string.IsNullOrEmpty(value as string) ? Visibility.Visible : Visibility.Collapsed;
        public object ConvertBack(object value, Type t, object p, System.Globalization.CultureInfo c) => Binding.DoNothing;
    }

    private DataTemplate TileTemplate()
    {
        var root = new FrameworkElementFactory(typeof(DockPanel));

        var frame = new FrameworkElementFactory(typeof(Grid));
        var bg = new FrameworkElementFactory(typeof(Border));
        bg.SetValue(Border.CornerRadiusProperty, new CornerRadius(Studio.Radius));
        bg.SetResourceReference(Border.BackgroundProperty, "SD.Canvas");
        frame.AppendChild(bg);
        var img = new FrameworkElementFactory(typeof(Image));
        img.SetBinding(Image.SourceProperty, new Binding(nameof(TileVm.Thumb)));
        img.SetValue(Image.StretchProperty, Stretch.Uniform);
        img.SetValue(MarginProperty, new Thickness(6));
        img.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.Linear);
        frame.AppendChild(img);

        var placeholder = new FrameworkElementFactory(typeof(TextBlock));
        placeholder.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        placeholder.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        placeholder.SetResourceReference(TextBlock.ForegroundProperty, "SD.TextSecondary");
        placeholder.SetBinding(TextBlock.TextProperty, new Binding(nameof(TileVm.Placeholder)));
        var loading = new Style(typeof(TextBlock));
        loading.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed));
        var missing = new DataTrigger { Binding = new Binding(nameof(TileVm.Thumb)), Value = null };
        missing.Setters.Add(new Setter(VisibilityProperty, Visibility.Visible));
        loading.Triggers.Add(missing);
        placeholder.SetValue(StyleProperty, loading);
        frame.AppendChild(placeholder);

        var badge = new FrameworkElementFactory(typeof(Border));
        badge.SetValue(Border.CornerRadiusProperty, new CornerRadius(Studio.Tight));
        badge.SetResourceReference(Border.BackgroundProperty, "SD.Toolbar");
        badge.SetValue(Border.PaddingProperty, new Thickness(5, 2, 5, 2));
        badge.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Left);
        badge.SetValue(VerticalAlignmentProperty, VerticalAlignment.Bottom);
        badge.SetValue(MarginProperty, new Thickness(10));
        badge.SetBinding(VisibilityProperty, new Binding(nameof(TileVm.KindVisibility)));
        var badgeIcon = new FrameworkElementFactory(typeof(TextBlock));
        badgeIcon.SetBinding(TextBlock.TextProperty, new Binding(nameof(TileVm.KindGlyph)));
        badgeIcon.SetValue(TextBlock.FontFamilyProperty, Ui.IconFont);
        badgeIcon.SetResourceReference(TextBlock.ForegroundProperty, "SD.Text");
        badgeIcon.SetValue(TextBlock.FontSizeProperty, 12.0);
        badge.AppendChild(badgeIcon);
        frame.AppendChild(badge);

        var star = new FrameworkElementFactory(typeof(TextBlock));
        star.SetValue(TextBlock.TextProperty, Ui.Glyph.StarFilled);
        star.SetValue(TextBlock.FontFamilyProperty, Ui.IconFont);
        star.SetValue(TextBlock.FontSizeProperty, 14.0);
        star.SetResourceReference(TextBlock.ForegroundProperty, "SD.Accent");
        star.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Right);
        star.SetValue(VerticalAlignmentProperty, VerticalAlignment.Top);
        star.SetValue(MarginProperty, new Thickness(10));
        star.SetBinding(VisibilityProperty, new Binding(nameof(TileVm.FavoriteVisibility)));
        frame.AppendChild(star);
        var actions = new FrameworkElementFactory(typeof(TileActions));
        var showActions = new Style(typeof(TileActions));
        showActions.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed));
        foreach (string property in new[] { nameof(IsMouseOver), nameof(IsKeyboardFocusWithin) })
        {
            var trigger = new DataTrigger
            {
                Binding = new Binding(property) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ListBoxItem), 1) },
                Value = true,
            };
            trigger.Setters.Add(new Setter(VisibilityProperty, Visibility.Visible));
            showActions.Triggers.Add(trigger);
        }
        actions.SetValue(StyleProperty, showActions);
        frame.AppendChild(actions);

        var title = new FrameworkElementFactory(typeof(TextBlock));
        title.SetBinding(TextBlock.TextProperty, new Binding(nameof(TileVm.Title)));
        title.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        title.SetValue(TextBlock.FontSizeProperty, (double)Studio.Body);
        title.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        title.SetValue(MarginProperty, new Thickness(2, 6, 2, 0));
        var caption = new FrameworkElementFactory(typeof(StackPanel));
        caption.SetValue(DockPanel.DockProperty, Dock.Bottom);
        caption.AppendChild(title);
        var sub = new FrameworkElementFactory(typeof(TextBlock));
        sub.SetBinding(TextBlock.TextProperty, new Binding(nameof(TileVm.Subtitle)));
        sub.SetValue(TextBlock.FontSizeProperty, (double)Studio.Small);
        sub.SetResourceReference(TextBlock.ForegroundProperty, "SD.TextSecondary");
        sub.SetValue(MarginProperty, new Thickness(2, 1, 2, 2));
        sub.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        caption.AppendChild(sub);
        root.AppendChild(caption);
        root.AppendChild(frame);
        return new DataTemplate { VisualTree = root };
    }

    // Read DataContext at click time. A recycled tile may now show a different capture.
    public sealed class TileActions : Border
    {
        public TileActions()
        {
            HorizontalAlignment = HorizontalAlignment.Right;
            VerticalAlignment = VerticalAlignment.Top;
            Margin = new Thickness(Studio.Tight);
            CornerRadius = new CornerRadius(Studio.Radius);
            SetResourceReference(BackgroundProperty, "SD.SurfaceAlt");
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            Child = row;
            void Add(string glyph, string label, Action<CaptureItem> action)
            {
                var button = Ui.IconButton(glyph, label, () =>
                {
                    if (DataContext is TileVm vm) action(vm.Item);
                }, size: Studio.Body);
                button.Focusable = true;
                row.Children.Add(button);
            }
            Add(Ui.Glyph.Copy, "Copy", item => Copy([item]));
            Add(Ui.Glyph.Folder, "Show in folder", item => AppServices.OpenInExplorer(item.FilePath));
        }
    }

    // ---------------- sidebar ----------------

    private void BuildSidebar()
    {
        bool restoreFocus = _sidebar.IsKeyboardFocusWithin;
        _sidebar.Children.Clear();
        var stats = AppServices.Library.Stats();
        void Nav(string glyph, string text, string scope, int? count = null, long? collectionId = null)
        {
            bool active = scope == _scope;
            var row = new DockPanel();
            if (count is { } c) row.Children.Add(Ui.Label(c.ToString(), true, 12).Also(t => { DockPanel.SetDock(t, Dock.Right); t.Margin = new Thickness(6, 0, 4, 0); }));
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(Ui.Icon(string.IsNullOrEmpty(glyph) ? Ui.Glyph.Collection : glyph, 14).Also(i => i.Margin = new Thickness(4, 0, 10, 0)));
            sp.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 140 });
            row.Children.Add(sp);
            var b = new Button
            {
                Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 7, 8, 7), Margin = new Thickness(0, 1, 0, 1), BorderThickness = new Thickness(0),
            };
            Ui.AutomationName(b, count is { } n ? $"{text}, {n}" : text);
            if (active) b.SetResourceReference(BackgroundProperty, "SD.Selected"); else b.Background = Brushes.Transparent;
            b.Click += (_, _) => { _scope = scope; _scopeName = text; _scopeCollectionId = collectionId; _limit = PageSize; BuildSidebar(); Reload(); };
            if (collectionId is { } id)
            {
                b.ContextMenu = new ContextMenu();
                b.ContextMenu.Items.Add(new MenuItem { Header = "Rename…" }.Also(m => m.Click += (_, _) => RenameCollection(id, text)));
                b.ContextMenu.Items.Add(new MenuItem { Header = "Delete collection" }.Also(m => m.Click += (_, _) =>
                {
                    if (Ui.Ask(this, $"Delete \"{text}\"?", "The collection is removed. The captures in it stay in your library.", MessageBoxButton.YesNo, "Delete", "Keep") == MessageBoxResult.Yes)
                    {
                        AppServices.Library.DeleteCollection(id);
                        if (_scopeCollectionId == id) { _scope = ""; _scopeCollectionId = null; }
                    }
                }));
                b.AllowDrop = true;
                b.Drop += (_, e) => { if (e.Data.GetData(typeof(long[])) is long[] ids) foreach (var i in ids) AppServices.Library.AddToCollection(id, i); };
            }
            _sidebar.Children.Add(b);
            if (restoreFocus && active) b.Focus();
        }

        Nav(Ui.Glyph.Library, "All captures", "", stats.Count);
        Nav(Ui.Glyph.Star, "Favorites", "is:fav");
        Nav(Ui.Glyph.Timer, "This week", "date:week");
        _sidebar.Children.Add(Ui.Header("TYPE").Also(h => h.Margin = new Thickness(8, 14, 0, 4)));
        Nav(Ui.Glyph.Image, "Screenshots", "type:image", stats.Images);
        Nav(Ui.Glyph.Video, "Videos", "type:video", stats.Videos);
        Nav(Ui.Glyph.Gif, "GIFs", "type:gif", stats.Gifs);
        Nav(Ui.Glyph.Steps, "Instructions", "type:instruction", stats.Instructions);

        var colHeader = new DockPanel { Margin = new Thickness(8, 14, 0, 4) };
        colHeader.Children.Add(Ui.IconButton(Ui.Glyph.Add, "New collection", NewCollection, size: 12).Also(b => { DockPanel.SetDock(b, Dock.Right); b.Padding = new Thickness(4); b.Margin = new Thickness(0); }));
        colHeader.Children.Add(Ui.Header("COLLECTIONS").Also(h => h.Margin = new Thickness(0, 4, 0, 0)));
        _sidebar.Children.Add(colHeader);
        var cols = AppServices.Library.Collections();
        if (cols.Count == 0) _sidebar.Children.Add(Ui.Label("Group captures for a project or a ticket. Drag captures onto a collection to add them.", true, 11).Also(t => t.Margin = new Thickness(8, 0, 8, 4)));
        foreach (var c in cols) Nav("", c.Name, $"in:\"{c.Name}\"", c.ItemCount, c.Id);

        var tags = AppServices.Library.AllTags();
        if (tags.Count > 0)
        {
            _sidebar.Children.Add(Ui.Header("TAGS").Also(h => h.Margin = new Thickness(8, 14, 0, 4)));
            foreach (var (tag, count) in tags.Take(40)) Nav(Ui.Glyph.Tag, tag, $"tag:\"{tag}\"", count);
        }

        _sidebar.Children.Add(Ui.Label($"{stats.Count} captures · {CleanupPlanner.FormatBytes(stats.TotalBytes)}", true, 11).Also(t => t.Margin = new Thickness(8, 16, 8, 0)));
    }

    private void NewCollection()
    {
        var name = Prompt("New collection", "Name", "");
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            var id = AppServices.Library.CreateCollection(name);
            foreach (var t in Selection()) AppServices.Library.AddToCollection(id, t.Item.Id);
        }
        catch (Exception ex) { Ui.Error(this, "Couldn't create the collection", ex.Message); }
    }

    private void RenameCollection(long id, string current)
    {
        var name = Prompt("Rename collection", "Name", current);
        if (string.IsNullOrWhiteSpace(name) || name == current) return;
        try
        {
            AppServices.Library.RenameCollection(id, name);
            if (_scopeCollectionId == id) _scope = $"in:\"{name.Trim()}\"";
        }
        catch (Exception ex) { Ui.Error(this, "Couldn't rename", ex.Message); }
    }

    private string? Prompt(string title, string label, string value)
    {
        var dlg = new PromptDialog(title, label, value) { Owner = this };
        return dlg.ShowDialog() == true ? dlg.Value : null;
    }

    // ---------------- loading ----------------

    private void Reload(bool keepSelection = false)
    {
        var selectedIds = keepSelection ? Selection().Select(t => t.Item.Id).ToHashSet() : new HashSet<long>();
        var query = SearchQuery.Parse((_scope + " " + _search.Text).Trim());
        List<CaptureItem> items;
        try { items = AppServices.Library.Search(query, query.HasTextQuery && _sort == LibrarySort.Newest ? LibrarySort.Relevance : _sort, _limit + 1); }
        catch (Exception ex)
        {
            Log.Error("Library search", ex);
            _empty.Visibility = _more.Visibility = Visibility.Collapsed;
            _count.Text = _tiles.Count == 0 ? "Couldn't load captures." : "Couldn't refresh the library. Showing previous results.";
            _retry.Visibility = Visibility.Visible;
            return;
        }
        _retry.Visibility = Visibility.Collapsed;
        bool hasMore = items.Count > _limit;
        if (hasMore) items.RemoveAt(items.Count - 1);

        // Update in place where possible so thumbnails don't flicker.
        var existing = _tiles.ToDictionary(t => t.Item.Id);
        var next = new List<TileVm>(items.Count);
        foreach (var it in items)
        {
            if (existing.TryGetValue(it.Id, out var vm)) { vm.Refresh(it); next.Add(vm); }
            else next.Add(new TileVm(it));
        }
        if (next.Count >= _tiles.Count && next.Take(_tiles.Count).SequenceEqual(_tiles))
        {
            // Keep the current viewport and keyboard focus when Show more adds another page.
            for (int i = _tiles.Count; i < next.Count; i++) _tiles.Add(next[i]);
        }
        else
        {
            _tiles = new ObservableCollection<TileVm>(next);
            _grid.ItemsSource = _tiles;
            foreach (var t in _tiles.Where(t => selectedIds.Contains(t.Item.Id))) _grid.SelectedItems.Add(t);
        }

        _more.Visibility = hasMore ? Visibility.Visible : Visibility.Collapsed;
        _count.Text = $"{_scopeName} · {(_tiles.Count == 1 ? "1 capture" : $"{_tiles.Count}{(hasMore ? "+" : "")} captures")}" + (string.IsNullOrWhiteSpace(_search.Text) ? "" : " matching your search");
        ShowEmptyState();
        ShowDetails();
    }

    private void ShowEmptyState()
    {
        _empty.Children.Clear();
        _empty.Visibility = _tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_tiles.Count > 0) return;

        bool searching = !string.IsNullOrWhiteSpace(_search.Text);
        bool filtered = searching || _scope.Length > 0;
        string title = searching ? "No matches" : filtered ? "No captures in this view" : "Your library is ready";
        string hint = searching ? "Try a different word or clear your search."
            : _scopeCollectionId != null ? "Drag captures from All captures onto this collection to add them."
            : filtered ? "Choose another view or see all your captures."
            : "Take a screenshot or drag files here to add them to your library.";
        _empty.Children.Add(Ui.Icon(filtered ? Ui.Glyph.Search : Ui.Glyph.Camera, 36)
            .Brush(TextBlock.ForegroundProperty, "SD.Accent"));
        _empty.Children.Add(Ui.Label(title, size: Studio.Heading, weight: FontWeights.SemiBold)
            .Also(t => { t.TextAlignment = TextAlignment.Center; t.Margin = new Thickness(0, Studio.Inset, 0, Studio.Gap); }));
        _empty.Children.Add(Ui.Label(hint, true, Studio.Body).Also(t => t.TextAlignment = TextAlignment.Center));
        var action = Ui.Button(searching ? "Clear search" : filtered ? "Show all captures" : "Open capture window", () =>
        {
            if (searching) { _search.Clear(); _search.Focus(); }
            else if (filtered)
            {
                _scope = "";
                _scopeName = "All captures";
                _scopeCollectionId = null;
                _limit = PageSize;
                BuildSidebar();
                Reload();
                _search.Focus();
            }
            else AppController.TogglePanel(forceShow: true);
        }, primary: true);
        action.HorizontalAlignment = HorizontalAlignment.Center;
        action.Margin = new Thickness(0, Studio.Inset, 0, 0);
        _empty.Children.Add(action);
    }

    private List<TileVm> Selection() => _grid.SelectedItems.Cast<TileVm>().ToList();

    private static TileVm? ItemUnder(MouseEventArgs e) =>
        (e.OriginalSource as DependencyObject) is { } d && ItemsControl.ContainerFromElement(null, d) is ListBoxItem li ? li.DataContext as TileVm
        : (e.OriginalSource as FrameworkElement)?.DataContext as TileVm;

    // ---------------- details ----------------

    private void ShowDetails()
    {
        var sel = Selection();
        if (sel.Count != 1) { _details.Visibility = sel.Count > 1 ? Visibility.Visible : Visibility.Collapsed; if (sel.Count > 1) _details.Child = MultiDetails(sel); return; }
        var item = sel[0].Item;
        _details.Visibility = Visibility.Visible;
        var sp = new StackPanel { Margin = new Thickness(16) };

        var preview = new Image { Stretch = Stretch.Uniform, MaxHeight = 180, Margin = new Thickness(0, 0, 0, 12) };
        preview.SetBinding(Image.SourceProperty, new Binding(nameof(TileVm.Thumb)) { Source = sel[0] });
        sp.Children.Add(preview);

        var title = Ui.TextBox(item.Title);
        Ui.AutomationName(title, "Title");
        title.LostFocus += (_, _) => Rename(item, title.Text);
        title.KeyDown += (_, e) => { if (e.Key == Key.Enter) Rename(item, title.Text); };
        sp.Children.Add(title);
        _titleBox = title;

        var actions = new WrapPanel { Margin = new Thickness(-4, 4, 0, 4) };
        actions.Children.Add(Ui.IconButton(item.Kind == CaptureKind.Image ? Ui.Glyph.Pen : Ui.Glyph.Play, item.Kind == CaptureKind.Image ? "Edit" : "Open", () => AppController.OpenItem(item)));
        actions.Children.Add(Ui.IconButton(Ui.Glyph.Copy, "Copy", () => Copy(new[] { item })));
        actions.Children.Add(Ui.IconButton(Ui.Glyph.Folder, "Show in folder", () => AppServices.OpenInExplorer(item.FilePath)));
        actions.Children.Add(Ui.IconButton(item.Favorite ? Ui.Glyph.StarFilled : Ui.Glyph.Star, item.Favorite ? "Remove from favorites" : "Add to favorites", () => AppServices.Library.SetFavorite(item.Id, !item.Favorite)));
        if (item.Kind == CaptureKind.Video) actions.Children.Add(Ui.IconButton(Ui.Glyph.Gif, "Make a GIF", () => GifController.ShowCreator(item.FilePath)));
        actions.Children.Add(Ui.IconButton(Ui.Glyph.Delete, "Delete", () => DeleteSelected()));
        sp.Children.Add(actions);

        sp.Children.Add(Ui.Header("TAGS"));
        var tags = Ui.TextBox(string.Join(", ", item.Tags));
        Ui.AutomationName(tags, "Tags, separated by commas");
        void SaveTags()
        {
            var list = tags.Text.Split(',', ';').Select(CaptureLibrary.NormalizeTag).Where(t => t.Length > 0).ToList();
            if (!list.SequenceEqual(item.Tags)) AppServices.Library.SetTags(item.Id, list);
        }
        tags.LostFocus += (_, _) => SaveTags();
        tags.KeyDown += (_, e) => { if (e.Key == Key.Enter) SaveTags(); };
        sp.Children.Add(tags);
        sp.Children.Add(Ui.Label("Separate tags with commas.", true, 11));

        var cols = AppServices.Library.Collections();
        if (cols.Count > 0)
        {
            sp.Children.Add(Ui.Header("COLLECTIONS"));
            var mine = AppServices.Library.CollectionIdsFor(item.Id);
            foreach (var c in cols)
                sp.Children.Add(Ui.Check(c.Name, mine.Contains(c.Id), v => { if (v) AppServices.Library.AddToCollection(c.Id, item.Id); else AppServices.Library.RemoveFromCollection(c.Id, item.Id); }));
        }

        sp.Children.Add(Ui.Header("NOTES"));
        var notes = new TextBox { Text = item.Notes ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60 };
        Ui.AutomationName(notes, "Notes");
        notes.LostFocus += (_, _) =>
        {
            var v = string.IsNullOrWhiteSpace(notes.Text) ? null : notes.Text;
            if (v == item.Notes) return;
            item.Notes = v;
            AppServices.Library.Update(item);
        };
        sp.Children.Add(notes);

        sp.Children.Add(Ui.Header("DETAILS"));
        void Row(string k, string? v) { if (!string.IsNullOrEmpty(v)) sp.Children.Add(Ui.Label($"{k}: {v}", true, 12).Also(t => t.Margin = new Thickness(0, 1, 0, 1))); }
        Row("Created", item.CreatedUtc.ToLocalTime().ToString("f"));
        if (item.Width > 0) Row("Size", $"{item.Width} × {item.Height} px");
        if (item.DurationMs > 0) Row("Length", TileVm.FormatDuration(item.DurationMs));
        Row("File", $"{item.FileName} ({CleanupPlanner.FormatBytes(item.FileSize)})");
        Row("From", item.SourceApp is { } a ? item.SourceTitle is { } t ? $"{a} — {t}" : a : item.SourceTitle);

        if (item.Kind == CaptureKind.Image)
        {
            sp.Children.Add(Ui.Header("TEXT IN IMAGE"));
            if (string.IsNullOrWhiteSpace(item.OcrText))
                sp.Children.Add(Ui.Button("Read text now", () => _ = ReadTextAsync(item)).Also(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0); }));
            else
            {
                sp.Children.Add(new TextBox { Text = item.OcrText, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 160, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 12 });
                sp.Children.Add(Ui.Button("Copy text", () => ClipboardHelper.SetText(item.OcrText!)).Also(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 6, 0, 0); }));
            }
        }
        _details.Child = new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private UIElement MultiDetails(List<TileVm> sel)
    {
        var sp = new StackPanel { Margin = new Thickness(16) };
        sp.Children.Add(Ui.Label($"{sel.Count} captures selected", size: 16, weight: FontWeights.SemiBold));
        sp.Children.Add(Ui.Label(CleanupPlanner.FormatBytes(sel.Sum(s => s.Item.FileSize)), true, 12));
        var actions = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        actions.Children.Add(Ui.IconButton(Ui.Glyph.Copy, "Copy the files", () => Copy(sel.Select(s => s.Item)), "Copy files").Also(b => b.HorizontalAlignment = HorizontalAlignment.Left));
        actions.Children.Add(Ui.IconButton(Ui.Glyph.Star, "Add to favorites", () => { foreach (var s in sel) AppServices.Library.SetFavorite(s.Item.Id, true); }, "Add to favorites").Also(b => b.HorizontalAlignment = HorizontalAlignment.Left));
        if (sel.All(s => s.Item.Kind == CaptureKind.Image) && sel.Count <= 12)
            actions.Children.Add(Ui.IconButton(Ui.Glyph.Combine, "Combine into one image", () => CombineSelected(sel), "Combine into one image").Also(b => b.HorizontalAlignment = HorizontalAlignment.Left));
        actions.Children.Add(Ui.IconButton(Ui.Glyph.Delete, "Delete", () => DeleteSelected(), "Delete").Also(b => b.HorizontalAlignment = HorizontalAlignment.Left));
        sp.Children.Add(actions);
        sp.Children.Add(Ui.Header("ADD TAG TO ALL"));
        var tag = Ui.TextBox("");
        tag.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(tag.Text)) return;
            foreach (var s in sel) AppServices.Library.SetTags(s.Item.Id, s.Item.Tags.Append(tag.Text));
            tag.Clear();
        };
        sp.Children.Add(tag);
        sp.Children.Add(Ui.Label("Type a tag and press Enter.", true, 11));
        return sp;
    }

    private static void CombineSelected(List<TileVm> sel)
    {
        try
        {
            var images = sel.Select(s => Bitmaps.LoadFile(s.Item.FilePath).ToPixelBuffer()).ToList();
            var combined = Core.Imaging.ImageOps.Combine(images, new Core.Imaging.CombineOptions());
            EditorWindow.Open(new EditorRequest(combined, null, null, new CaptureContext("Combined", null, "Combined image")));
        }
        catch (Exception ex) { Log.Error("Combine from library", ex); Notifier.Error("Couldn't combine", ex.Message); }
    }

    private async Task ReadTextAsync(CaptureItem item)
    {
        if (!OcrService.IsAvailable) { Ui.Error(this, "Text recognition isn't available", "Add an OCR-capable language in Windows Settings › Time & language › Language & region."); return; }
        try
        {
            var px = Bitmaps.LoadFile(item.FilePath).ToPixelBuffer();
            var o = await OcrService.RecognizeAsync(px);
            AppServices.Library.SetOcrText(item.Id, OcrService.ToSearchText(o));
            if (o.Lines.Count == 0) Notifier.Info("No text found", "SnatchIt didn't find any readable text in this capture.");
        }
        catch (Exception ex) { Log.Error("OCR from library", ex); Ui.Error(this, "Couldn't read text", ex.Message); }
    }

    private TextBox? _titleBox;

    private void StartRename()
    {
        ShowDetails();
        // The details pane was just rebuilt, so focus the title once it is on screen.
        Dispatcher.BeginInvoke(() => { _titleBox?.Focus(); _titleBox?.SelectAll(); }, DispatcherPriority.Input);
    }

    private void Rename(CaptureItem item, string newTitle)
    {
        newTitle = newTitle.Trim();
        if (newTitle.Length == 0 || newTitle == item.Title) return;
        try
        {
            // Rename the file too, so the name matches in Explorer.
            var dir = Path.GetDirectoryName(item.FilePath)!;
            var ext = Path.GetExtension(item.FilePath);
            var name = Core.Settings.FileNameSanitizer.Sanitize(newTitle);
            // A change of capitals only is the same file to Windows, so don't number it as a second copy.
            var newPath = string.Equals(name, Path.GetFileNameWithoutExtension(item.FilePath), StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(dir, name + ext)
                : Core.Settings.FileNameSanitizer.MakeUnique(dir, name, ext);
            if (File.Exists(item.FilePath) && !string.Equals(newPath, item.FilePath, StringComparison.Ordinal))
            {
                var original = AppServices.OriginalPathFor(item.FilePath);
                File.Move(item.FilePath, newPath);
                var oldThumb = item.ThumbnailPath;
                // Instructions are their own project file, and the kept uncropped original is found by the file's path.
                if (string.Equals(item.ProjectPath, item.FilePath, StringComparison.OrdinalIgnoreCase)) item.ProjectPath = newPath;
                var movedOriginal = AppServices.OriginalPathFor(newPath);
                if (File.Exists(original) && movedOriginal != original) File.Move(original, movedOriginal, overwrite: true);
                item.FilePath = newPath;
                if (oldThumb != null && File.Exists(oldThumb))
                {
                    var t = AppServices.ThumbnailPathFor(newPath);
                    File.Move(oldThumb, t, overwrite: true);
                    item.ThumbnailPath = t;
                }
            }
            item.Title = newTitle;
            AppServices.Library.Update(item);
        }
        catch (Exception ex) { Log.Error("Rename", ex); Ui.Error(this, "Couldn't rename", ex.Message); }
    }

    // ---------------- commands ----------------

    private ContextMenu ItemMenu()
    {
        var sel = Selection();
        var m = new ContextMenu();
        MenuItem Add(string text, Action a, string? glyph = null, string? gesture = null)
        {
            var mi = new MenuItem { Header = text, InputGestureText = gesture ?? "" };
            if (glyph != null) mi.Icon = Ui.Icon(glyph, 14);
            mi.Click += (_, _) => a();
            m.Items.Add(mi);
            return mi;
        }
        if (sel.Count == 1)
        {
            var it = sel[0].Item;
            Add(it.Kind == CaptureKind.Image ? "Edit" : "Open", () => AppController.OpenItem(it), it.Kind == CaptureKind.Image ? Ui.Glyph.Pen : Ui.Glyph.Play, "Enter");
            if (it.Kind == CaptureKind.Video) Add("Make a GIF…", () => GifController.ShowCreator(it.FilePath), Ui.Glyph.Gif);
            Add("Open with the default app", () => AppServices.OpenWithShell(it.FilePath));
            Add("Show in folder", () => AppServices.OpenInExplorer(it.FilePath), Ui.Glyph.Folder);
        }
        Add(sel.Count == 1 && sel[0].Item.Kind == CaptureKind.Image ? "Copy image" : "Copy", () => Copy(sel.Select(s => s.Item)), Ui.Glyph.Copy, "Ctrl+C");
        m.Items.Add(new Separator());
        bool allFav = sel.All(s => s.Item.Favorite);
        Add(allFav ? "Remove from favorites" : "Add to favorites", () => { foreach (var s in sel) AppServices.Library.SetFavorite(s.Item.Id, !allFav); }, Ui.Glyph.Star);
        var colMenu = new MenuItem { Header = "Add to collection" };
        foreach (var c in AppServices.Library.Collections())
        {
            var mi = new MenuItem { Header = c.Name };
            mi.Click += (_, _) => { foreach (var s in sel) AppServices.Library.AddToCollection(c.Id, s.Item.Id); };
            colMenu.Items.Add(mi);
        }
        colMenu.Items.Add(new MenuItem { Header = "New collection…" }.Also(mi => mi.Click += (_, _) => NewCollection()));
        m.Items.Add(colMenu);
        if (_scopeCollectionId is { } cid)
            Add("Remove from this collection", () => { foreach (var s in sel) AppServices.Library.RemoveFromCollection(cid, s.Item.Id); });
        if (sel.Count == 1) Add("Rename", StartRename, null, "F2");
        m.Items.Add(new Separator());
        Add(sel.Count == 1 ? "Delete" : $"Delete {sel.Count} captures", () => DeleteSelected(), Ui.Glyph.Delete, "Del");
        return m;
    }

    private static void Copy(IEnumerable<CaptureItem> items)
    {
        var list = items.Where(i => File.Exists(i.FilePath)).ToList();
        if (list.Count == 1 && list[0].Kind == CaptureKind.Image)
        {
            var bmp = Bitmaps.LoadFile(list[0].FilePath);
            var data = new DataObject();
            data.SetImage(bmp);
            data.SetFileDropList(new System.Collections.Specialized.StringCollection { list[0].FilePath });
            try { Clipboard.SetDataObject(data, true); } catch (Exception ex) { Log.Error("Copy", ex); }
            return;
        }
        ClipboardHelper.SetFiles(list.Select(i => i.FilePath));
    }

    private void DeleteSelected()
    {
        var sel = Selection().Select(s => s.Item).ToList();
        if (sel.Count == 0) return;
        bool recycle = AppServices.Settings.Cleanup.UseRecycleBin;
        var msg = (sel.Count == 1 ? $"\"{sel[0].Title}\" will be " : $"{sel.Count} captures will be ") + (recycle ? "moved to the Recycle Bin." : "deleted permanently.");
        if (Ui.Ask(this, sel.Count == 1 ? "Delete this capture?" : $"Delete {sel.Count} captures?", msg, MessageBoxButton.YesNo, "Delete", "Cancel") != MessageBoxResult.Yes) return;
        LibraryMaintenance.Delete(sel, recycle);
    }

    private async Task CleanupAsync()
    {
        var plan = await LibraryMaintenance.RunCleanupAsync(dryRun: true);
        if (plan == null) return;
        var policy = AppServices.Settings.Cleanup;
        var rules = $"Rules: older than {policy.MaxAgeDays} days, or beyond {policy.MaxLibrarySizeGb:0.#} GB in total" +
                    (policy.KeepFavorites ? "; favorites are kept" : "") + (policy.KeepTagged ? "; tagged captures are kept" : "") + (policy.KeepInCollections ? "; captures in collections are kept" : "") + ".";
        if (plan.ToDelete.Count == 0)
        {
            var r0 = Ui.Ask(this, "Nothing to clean up", rules + "\n\nNo captures match these rules right now.", MessageBoxButton.YesNo, "Change rules", "OK");
            if (r0 == MessageBoxResult.Yes) AppController.ShowSettings("Library");
            return;
        }
        var r = Ui.Ask(this, $"Delete {plan.ToDelete.Count} old captures?", plan.Summary + "\n\n" + rules + (policy.UseRecycleBin ? "\n\nFiles go to the Recycle Bin." : "\n\nFiles are deleted permanently."),
            MessageBoxButton.YesNoCancel, $"Delete {plan.ToDelete.Count}", "Change rules");
        if (r == MessageBoxResult.Yes) LibraryMaintenance.Delete(plan.ToDelete, policy.UseRecycleBin);
        else if (r == MessageBoxResult.No) AppController.ShowSettings("Library");
    }

    private async Task RescanAsync()
    {
        var res = await LibraryMaintenance.ReconcileAsync();
        Notifier.Info("Library updated", res.Added + res.Removed == 0 ? "Everything was already up to date." : $"{res.Added} added, {res.Removed} removed (files no longer on disk).");
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox tb && tb != _search) return;
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.F when ctrl: _search.Focus(); _search.SelectAll(); e.Handled = true; break;
            case Key.Escape when Keyboard.FocusedElement == _search && _search.Text.Length > 0: _search.Clear(); e.Handled = true; break;
            case Key.Delete when Keyboard.FocusedElement != _search: DeleteSelected(); e.Handled = true; break;
            case Key.Enter when Keyboard.FocusedElement is ListBoxItem && Selection().Count == 1: AppController.OpenItem(Selection()[0].Item); e.Handled = true; break;
            case Key.C when ctrl && Keyboard.FocusedElement != _search && Selection().Count > 0: Copy(Selection().Select(s => s.Item)); e.Handled = true; break;
            case Key.A when ctrl && Keyboard.FocusedElement != _search: _grid.SelectAll(); e.Handled = true; break;
            case Key.F2 when Selection().Count == 1: StartRename(); e.Handled = true; break;
            case Key.Down when Keyboard.FocusedElement == _search && _tiles.Count > 0:
                _grid.SelectedIndex = 0;
                _grid.ScrollIntoView(_tiles[0]);
                _grid.UpdateLayout();
                (_grid.ItemContainerGenerator.ContainerFromIndex(0) as UIElement)?.Focus();
                e.Handled = true;
                break;
        }
    }

    // ---------------- drag and drop ----------------

    private Point _dragStart;

    private static bool FromAction(MouseEventArgs e)
    {
        for (var d = e.OriginalSource as Visual; d != null && d is not ListBoxItem; d = VisualTreeHelper.GetParent(d) as Visual)
            if (d is ButtonBase) return true;
        return false;
    }

    private void OnDragOut(object sender, MouseEventArgs e)
    {
        if (FromAction(e)) return;
        if (e.LeftButton != MouseButtonState.Pressed || Selection().Count == 0) return;
        var p = e.GetPosition(_grid);
        if (Math.Abs(p.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        if (ItemUnder(e) == null) return;
        var sel = Selection();
        var data = new DataObject(DataFormats.FileDrop, sel.Select(s => s.Item.FilePath).Where(File.Exists).ToArray());
        data.SetData(typeof(long[]), sel.Select(s => s.Item.Id).ToArray());
        DragDrop.DoDragDrop(_grid, data, DragDropEffects.Copy | DragDropEffects.Link);
    }

    private void OnDropIn(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(typeof(long[]))) return; // our own tiles
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        _ = ImportAsync(files);
    }

    /// <summary>Copies dropped files into the storage folder and adds them to the library.</summary>
    private static async Task ImportAsync(string[] files)
    {
        int n = 0;
        foreach (var f in files)
        {
            var kind = LibraryReconciler.KindFromExtension(Path.GetExtension(f));
            if (kind == null || !File.Exists(f)) continue;
            try
            {
                var dest = Core.Settings.FileNameSanitizer.MakeUnique(AppServices.CurrentCaptureFolder(), Path.GetFileNameWithoutExtension(f), Path.GetExtension(f));
                File.Copy(f, dest);
                var info = new FileInfo(dest);
                var item = new CaptureItem { Kind = kind.Value, FilePath = dest, Title = Path.GetFileNameWithoutExtension(dest), FileSize = info.Length, CreatedUtc = DateTime.UtcNow, ModifiedUtc = DateTime.UtcNow };
                await LibraryMaintenance.FillDetailsAsync(item);
                item.Id = AppServices.Library.Add(item);
                if (kind == CaptureKind.Image && AppServices.Settings.Capture.AutoOcr)
                    CaptureService.QueueOcr(item.Id, Bitmaps.LoadFile(dest).ToPixelBuffer());
                n++;
            }
            catch (Exception ex) { Log.Error("Import " + f, ex); }
        }
        if (n > 0) Notifier.Info("Added to your library", n == 1 ? "1 file was copied into your storage folder." : $"{n} files were copied into your storage folder.");
    }
}

public sealed class PromptDialog : DialogBase
{
    public string Value => _box.Text.Trim();
    private readonly TextBox _box;

    public PromptDialog(string title, string label, string value) : base(title, "OK")
    {
        _box = Ui.TextBox(value);
        Body.Children.Add(Ui.Labeled(label, _box));
        Loaded += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }

    protected override bool Validate() => Value.Length > 0;
}
