using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SnatchIt.App.Capture;
using SnatchIt.App.Shell;
using SnatchIt.App.Video;
using SnatchIt.Core.Annotations;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;
using SnatchIt.Core.Library;
using SnatchIt.Core.Settings;

namespace SnatchIt.App.Editor;

/// <summary>What to open: a fresh capture, a library item, or a .snatchit project file.</summary>
public sealed record EditorRequest(PixelBuffer? Image, CaptureItem? Item, string? ProjectPath, CaptureContext? Context);

/// <summary>
/// Opens the editor for an image owned by something else (an instruction step). Saving hands the
/// editable base, the annotation layers and the flattened result back instead of writing to the library.
/// </summary>
public sealed record EmbeddedEditRequest(PixelBuffer Base, AnnotationDocument? Doc, string Title, Action<PixelBuffer, AnnotationDocument, PixelBuffer> Saved, Window? Owner = null);

public sealed class EditorWindow : ThemedWindow
{
    /// <summary>One capture being edited. Kept after switching away so its undo history is still there when you come back.</summary>
    private sealed class Session
    {
        public required EditorCanvas Canvas;
        public CaptureItem? Item;
        public string? ProjectPath;
        public CaptureContext? Context;
        public required PixelBuffer LoadedBase;
    }

    private const int MaxSessions = 6;
    private static EditorWindow? _main;
    private readonly List<Session> _sessions = new(); // most recent first
    private Session _s = null!;
    private EditorCanvas _canvas => _s.Canvas;
    private CaptureItem? _item { get => _s.Item; set => _s.Item = value; }
    private string? _projectPath { get => _s.ProjectPath; set => _s.ProjectPath = value; }
    private CaptureContext? _ctx => _s.Context;
    private readonly EmbeddedEditRequest? _embedded;
    private CaptureTray? _tray;
    private Border? _trayHost;
    private ImageEyedropper? _eyedropper;
    private ToolButton _pickButton = null!;
    private EditorTool _lastShape = EditorTool.Rectangle;

    private readonly ScrollViewer _scroller = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    private readonly Grid _stage = new();
    private readonly Canvas _editLayer = new() { IsHitTestVisible = true };
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly StackPanel _props = new() { Margin = new Thickness(Studio.Inset) };
    private readonly Dictionary<EditorTool, ToggleButton> _toolButtons = new();
    private readonly TextBlock _statusSize = Ui.Label("", true, 12), _statusPos = Ui.Label("", true, 12), _statusZoom = Ui.Label("", true, 12);
    private readonly Button _undoBtn, _redoBtn;
    private double _zoom = 1;
    private bool _fitMode = true;

    // in-place text editing
    private TextBox? _textBox;
    private Border? _textHost;
    private TextAnnotation? _editingText;
    private bool _editingIsNew;

    // OCR panel
    private Border? _ocrPanel;
    private readonly Border _rightPane = new() { Width = 296, BorderThickness = new Thickness(1, 0, 0, 0) };

    private readonly Border _checker = new() { IsHitTestVisible = false };

    // A video shown in place of the canvas, like Snagit: same window, same tray.
    private VideoWorkspace? _video;
    private readonly ContentControl _videoHost = new() { Visibility = Visibility.Collapsed, Focusable = false };
    private Grid _canvasHost = null!;
    private UIElement _toolsArea = null!, _shareArea = null!, _zoomArea = null!;
    private Point? _panStart;
    private Point _panOffset;

    public static void Open(EditorRequest request)
    {
        try
        {
            if (request.Item is { } again && _main?._sessions.FirstOrDefault(x => x.Item?.Id == again.Id) is { } open && (open == _main._s || !Stale(open, again)))
            {
                _main.SwitchTo(open);
                _main.BringForward();
                return;
            }
            PixelBuffer image;
            AnnotationDocument? doc = null;
            var project = request.ProjectPath ?? request.Item?.ProjectPath;
            if (project != null && File.Exists(project))
            {
                var (png, d, _) = SnapProjectFile.Load(project);
                image = PngCodec.Decode(png);
                doc = d;
            }
            else if (request.Image != null) { image = request.Image; project = null; }
            else if (request.Item != null && File.Exists(request.Item.FilePath)) { image = Bitmaps.LoadFile(request.Item.FilePath).ToPixelBuffer(); project = null; }
            else
            {
                Ui.Error(null, "Can't open this capture", "The image file is missing. It may have been moved or deleted outside SnatchIt.");
                return;
            }

            var session = NewSession(image, doc, request.Item, project, request.Context);
            if (_main == null) _main = new EditorWindow(session, null);
            else if (!_main.SwitchTo(session)) return;
            _main.BringForward();
        }
        catch (Exception ex)
        {
            Log.Error("Opening editor", ex);
            Ui.Error(null, "Can't open the editor", ex.Message);
        }
    }

    /// <summary>Shows a recording in the editor: player and trim bar where the picture goes, export options on the right.</summary>
    public static void OpenVideo(string path, CaptureItem? item)
    {
        try
        {
            if (!File.Exists(path)) { Ui.Error(null, "Video not found", Path.GetFileName(path) + " no longer exists."); return; }
            if (_main == null)
            {
                // The editor always has a picture underneath; use the newest one, or a blank page if there are none yet.
                var newest = AppServices.Library.Search(new SearchQuery { Kinds = { CaptureKind.Image } }, LibrarySort.Newest, 10).FirstOrDefault(i => File.Exists(i.FilePath));
                Session under;
                if (newest?.ProjectPath is { } pp && File.Exists(pp))
                {
                    var (png, d, _) = SnapProjectFile.Load(pp);
                    under = NewSession(PngCodec.Decode(png), d, newest, pp, null);
                }
                else if (newest != null) under = NewSession(Bitmaps.LoadFile(newest.FilePath).ToPixelBuffer(), null, newest, null, null);
                else under = NewSession(new PixelBuffer(800, 500), null, null, null, null);
                _main = new EditorWindow(under, null);
            }
            _main.ShowVideo(path, item ?? AppServices.Library.GetByPath(path));
            _main.BringForward();
        }
        catch (Exception ex)
        {
            Log.Error("Opening video", ex);
            Ui.Error(null, "Can't open this video", ex.Message);
        }
    }

    private void ShowVideo(string path, CaptureItem? item)
    {
        if (_video != null && string.Equals(_video.Path, path, StringComparison.OrdinalIgnoreCase)) { _video.Focus(); return; }
        if (_video == null && !KeepCurrent()) return;
        if (_video != null && !LeaveVideo()) return;
        EndTextEdit(true);
        CloseOcr(rebuild: false);
        if (_eyedropper != null) BuildProperties();
        var v = _video = new VideoWorkspace(path, item);
        _videoHost.Content = v.Player;
        _rightPane.Child = v.Side;
        _canvasHost.Visibility = Visibility.Collapsed;
        _videoHost.Visibility = Visibility.Visible;
        SetImageToolsEnabled(false);
        Title = (item?.Title ?? Path.GetFileNameWithoutExtension(path)) + " — SnatchIt";
        _statusSize.Text = "Video";
        _statusPos.Text = "";
        _tray?.SetCurrent(item?.Id);
        Motion.Enter(_videoHost, 0);
        Dispatcher.BeginInvoke(async () => { try { await v.StartAsync(); } catch (Exception ex) { Log.Error("Video preview", ex); } }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Puts the picture back. False if an export is running and the user wants to let it finish.</summary>
    private bool LeaveVideo()
    {
        if (_video == null) return true;
        if (!_video.TryClose()) return false;
        _video = null;
        _videoHost.Content = null;
        _videoHost.Visibility = Visibility.Collapsed;
        _canvasHost.Visibility = Visibility.Visible;
        _rightPane.Child = new ScrollViewer { Content = _props, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        SetImageToolsEnabled(true);
        UpdateTitle();
        UpdateStatus();
        _tray?.SetCurrent(_s.Item?.Id);
        return true;
    }

    private void SetImageToolsEnabled(bool on)
    {
        _toolsArea.IsEnabled = on;
        _toolsArea.Opacity = on ? 1 : 0.35;
        _shareArea.Visibility = _zoomArea.Visibility = on ? Visibility.Visible : Visibility.Hidden;
        _undoBtn.Visibility = _redoBtn.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Session NewSession(PixelBuffer image, AnnotationDocument? doc, CaptureItem? item, string? project, CaptureContext? ctx) =>
        new() { Canvas = new EditorCanvas(image, doc), Item = item, ProjectPath = project, Context = ctx, LoadedBase = image };

    /// <summary>True when the file was changed by something else since we loaded it.</summary>
    private static bool Stale(Session open, CaptureItem now) => !open.Canvas.IsDirty && now.ModifiedUtc > open.Item!.ModifiedUtc.AddSeconds(1);

    private WindowState _openState = WindowState.Normal; // Normal or Maximized, for coming back from minimized

    private void BringForward()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = _openState;
        Activate();
    }

    /// <summary>Opens the editor on the newest capture, or returns false when there isn't one yet.</summary>
    public static bool ShowMain()
    {
        if (_main != null) { _main.BringForward(); return true; }
        var newest = AppServices.Library.Search(new SearchQuery { Kinds = { CaptureKind.Image } }, LibrarySort.Newest, 10).FirstOrDefault(i => File.Exists(i.FilePath));
        if (newest == null) return false;
        Open(new EditorRequest(null, newest, null, null));
        return true;
    }

    /// <summary>Gets the editor out of the way while a capture it started is running.</summary>
    public static Action StepAside()
    {
        if (_main is not { IsVisible: true } w || w.WindowState == WindowState.Minimized) return () => { };
        w.WindowState = WindowState.Minimized;
        return () => { if (w.WindowState == WindowState.Minimized) w.BringForward(); };
    }

    /// <summary>Edits an instruction step's screenshot; the result goes back through <see cref="EmbeddedEditRequest.Saved"/>.</summary>
    public static void OpenEmbedded(EmbeddedEditRequest request)
    {
        var w = new EditorWindow(NewSession(request.Base, request.Doc?.Clone(), null, null, null), request);
        if (request.Owner != null) w.Owner = request.Owner;
        w.Show();
        w.Activate();
    }

    public static void OpenFile(string path)
    {
        if (SnapProjectFile.IsProject(path)) Open(new EditorRequest(null, null, path, null));
        else
        {
            var item = AppServices.Library.GetByPath(path);
            Open(new EditorRequest(item == null ? Bitmaps.LoadFile(path).ToPixelBuffer() : null, item, null, null));
        }
    }

    private EditorWindow(Session session, EmbeddedEditRequest? embedded)
    {
        _embedded = embedded;
        ExcludeFromCapture = false;
        Width = 1360; Height = 900; MinWidth = 900; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _undoBtn = Ui.IconButton(Ui.Glyph.Undo, "Undo (Ctrl+Z)", Undo);
        _redoBtn = Ui.IconButton(Ui.Glyph.Redo, "Redo (Ctrl+Y)", Redo);
        Content = BuildLayout();
        Attach(session, EditorTool.Arrow);

        Loaded += (_, _) => { Fit(); _canvas.Focus(); };
        _scroller.SizeChanged += (_, _) => { if (_fitMode) Fit(); };
        StateChanged += (_, _) => { if (WindowState != WindowState.Minimized) _openState = WindowState; };
        PreviewKeyDown += OnKey;
        Closing += OnClosing;
        Closed += (_, _) => { if (_main == this) _main = null; EditorStyles.Flush(); };
        DpiChanged += (_, _) => ApplyZoom(_zoom);
    }

    // ---------------- switching captures ----------------

    /// <summary>Saves what you were doing and puts another capture on the canvas. Returns false if the user chose to stay.</summary>
    private bool SwitchTo(Session next)
    {
        if (_video != null)
        {
            if (!LeaveVideo()) return false;
            if (next == _s) { if (IsLoaded) { UpdateLayout(); Fit(); _canvas.Focus(); } return true; }
        }
        if (next == _s) return true;
        if (!KeepCurrent()) return false;
        var tool = _canvas.Tool is EditorTool.Crop or EditorTool.CutOut ? EditorTool.Select : _canvas.Tool;
        CloseOcr(rebuild: false);
        Detach();
        Attach(next, tool);
        return true;
    }

    /// <summary>Everything in the library saves itself; only a capture you chose not to keep in the library asks.</summary>
    private bool KeepCurrent()
    {
        EndTextEdit(true);
        if (!_canvas.IsDirty) return true;
        if (_item != null || _embedded != null) return Save();
        return Ui.Ask(this, "Save your changes?", "This capture hasn't been saved to your library yet.", MessageBoxButton.YesNoCancel, "Save", "Don't save") switch
        {
            MessageBoxResult.Yes => Save(),
            MessageBoxResult.No => true,
            _ => false,
        };
    }

    private void Attach(Session s, EditorTool tool)
    {
        _s = s;
        _sessions.Remove(s);
        _sessions.Insert(0, s);
        while (_sessions.Count > MaxSessions) _sessions.RemoveAt(_sessions.Count - 1);

        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var t in s.Canvas.Doc.Items.OfType<TextAnnotation>()) AnnotationRenderer.Measure(t, ppd);
        _stage.Children.Insert(1, s.Canvas);
        s.Canvas.SelectionChanged += OnSelectionChanged;
        s.Canvas.ToolChanged += OnToolChanged;
        s.Canvas.ContentChanged += OnContentChanged;
        s.Canvas.TextEditRequested += BeginTextEdit;
        s.Canvas.PointerMoved += OnPointerMoved;
        s.Canvas.CutOutDone += OnCutOut;
        s.Canvas.CommitTextEdit = () => EndTextEdit(commit: true);
        s.Canvas.History.Changed += OnHistoryChanged;
        s.Canvas.SetTool(tool);
        UpdateTitle();
        UpdateStatus();
        UpdateUndoButtons();
        _tray?.SetCurrent(s.Item?.Id);
        if (IsLoaded) { UpdateLayout(); Fit(); s.Canvas.Focus(); }
    }

    private void Detach()
    {
        var c = _s.Canvas;
        c.SelectionChanged -= OnSelectionChanged;
        c.ToolChanged -= OnToolChanged;
        c.ContentChanged -= OnContentChanged;
        c.TextEditRequested -= BeginTextEdit;
        c.PointerMoved -= OnPointerMoved;
        c.CutOutDone -= OnCutOut;
        c.CommitTextEdit = null;
        c.History.Changed -= OnHistoryChanged;
        _stage.Children.Remove(c);
        if (_s.Item == null && c.IsDirty) _sessions.Remove(_s); // "Don't save" means gone
    }

    private void OnSelectionChanged(object? sender, EventArgs e) => BuildProperties();
    private void OnToolChanged(object? sender, EventArgs e) { SyncToolButtons(); BuildProperties(); }
    private void OnContentChanged(object? sender, EventArgs e)
    {
        if (_eyedropper != null) BuildProperties(); // discard the stale snapshot
        UpdateTitle();
        UpdateStatus();
    }
    private void OnCutOut() { UpdateStatus(); if (_fitMode) Fit(); Flash("Cut out. Ctrl+Z puts it back."); }
    private void OnHistoryChanged(object? sender, EventArgs e) => UpdateUndoButtons();
    private void OnPointerMoved(PointD p) => _statusPos.Text = p.X >= 0 && p.Y >= 0 && p.X < _canvas.Base.Width && p.Y < _canvas.Base.Height ? $"{(int)p.X}, {(int)p.Y} px" : "";

    /// <summary>The user is deleting captures from the tray; don't save over them and move on to the next one.</summary>
    private void OnTrayDeleting(IReadOnlyList<CaptureItem> gone)
    {
        var ids = gone.Select(i => i.Id).ToHashSet();
        if (_video?.Item is { } vi && ids.Contains(vi.Id)) LeaveVideo();
        _sessions.RemoveAll(x => x != _s && x.Item != null && ids.Contains(x.Item.Id));
        if (_item == null || !ids.Contains(_item.Id)) return;
        EndTextEdit(false);
        _canvas.IsDirty = false;
        var deleted = _s;
        var next = AppServices.Library.Search(new SearchQuery { Kinds = { CaptureKind.Image } }, LibrarySort.Newest, 20).FirstOrDefault(i => !ids.Contains(i.Id) && File.Exists(i.FilePath));
        if (next == null) { Close(); return; }
        Open(new EditorRequest(null, next, null, null));
        _sessions.Remove(deleted);
    }

    // ---------------- layout ----------------

    private static TextBlock Caption(string text) => new() { Text = text, FontSize = Studio.Small, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };

    private static UIElement IconOver(string icon, string text)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 2, 0, 6), HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(icon == Ui.Glyph.More ? Ui.Icon(icon, 25) : Icons.Get(icon, 25));
        sp.Children.Add(Caption(text));
        return sp;
    }

    private UIElement BuildLayout()
    {
        var root = new DockPanel();

        // ---- top: capture, the labelled tools, share ----
        var top = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(10, 8, 10, 8) }
            .Brush(Border.BorderBrushProperty, "SD.Stroke").Brush(Border.BackgroundProperty, "SD.Surface");
        var bar = new DockPanel();

        if (_embedded == null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(Icons.Mark(24));
            sp.Children.Add(new TextBlock { Text = "Capture", FontSize = 15, Margin = new Thickness(9, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center });
            var capture = new Button { Content = sp, Style = (Style)FindResource("SD.CaptureButton"), Tag = new CornerRadius(Studio.Radius, 0, 0, Studio.Radius), Padding = new Thickness(16, 0, 14, 0), Height = 56, ToolTip = "Take a new capture" };
            Ui.AutomationName(capture, "Capture");
            capture.Click += (_, _) => AppController.RunPreset(AppServices.Settings.CurrentCapture, fromEditor: true);
            var more = new Button { Content = Ui.Icon(Ui.Glyph.Down, 11), Style = (Style)FindResource("SD.CaptureButton"), Tag = new CornerRadius(0, Studio.Radius, Studio.Radius, 0), Padding = new Thickness(8, 0, 9, 0), Height = 56, Margin = new Thickness(1, 0, 0, 0), ToolTip = "Presets and capture options" };
            Ui.AutomationName(more, "Presets and capture options");
            more.Click += (_, _) => { var m = AppController.PresetMenu(fromEditor: true); m.PlacementTarget = capture; m.Placement = PlacementMode.Bottom; m.IsOpen = true; };
            var split = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 0) };
            split.Children.Add(capture);
            split.Children.Add(more);
            DockPanel.SetDock(split, Dock.Left);
            bar.Children.Add(split);
        }

        var share = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 0) };
        if (_embedded != null)
            share.Children.Add(Ui.Button("Use in step", () => { if (Save()) Close(); }, primary: true, glyph: Ui.Glyph.Check).Also(b => b.Height = 40));
        else
        {
            var drag = DragOutButton();
            share.Children.Add(drag);
            share.Children.Add(Ui.IconButton(Ui.Glyph.SaveAs, "Save a copy as… (Ctrl+Shift+S)", SaveAs));
            Button? shareBtn = null;
            shareBtn = Ui.IconButton(Ui.Glyph.Share, "Email, PowerPoint or print", () =>
            {
                var m = ShareMenu();
                m.PlacementTarget = shareBtn;
                m.Placement = PlacementMode.Bottom;
                m.IsOpen = true;
            });
            Ui.AutomationName(shareBtn, "Share");
            share.Children.Add(shareBtn);
            share.Children.Add(Ui.Button("Copy", CopyImage, primary: true, glyph: Ui.Glyph.Copy).Also(b => { b.Height = 40; b.Margin = new Thickness(6, 0, 0, 0); b.ToolTip = "Copy the finished image (Ctrl+Shift+C)"; }));
        }
        share.VerticalAlignment = VerticalAlignment.Center;
        _shareArea = share;
        DockPanel.SetDock(share, Dock.Right);
        bar.Children.Add(share);

        const int toolWidth = 68;
        var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var commands = new List<(ToolButton Button, string Icon, string Name, Action<UIElement> Run)>();
        ToolButton Add(string icon, string name, string tip, Action<UIElement> run)
        {
            var b = new ToolButton
            {
                Content = IconOver(icon, name), Width = toolWidth, Height = 56,
                Style = (Style)FindResource("SD.Tool"), ToolTip = tip,
            };
            Ui.AutomationName(b, name);
            b.Click += (_, _) => { b.IsChecked = false; run(b); };
            commands.Add((b, icon, name, run));
            tools.Children.Add(b);
            return b;
        }

        void Tool(EditorTool t, string icon, string name, string tip)
        {
            _toolButtons[t] = Add(icon, name, tip, _ =>
            {
                EndTextEdit(true);
                _canvas.Select(null);
                _canvas.SetTool(t == EditorTool.Rectangle ? _lastShape : t);
                SyncToolButtons();
                _canvas.Focus();
            });
        }
        Tool(EditorTool.Select, "Select", "Select", "Select and move (V)");
        Tool(EditorTool.Arrow, "Arrow", "Arrow", "Arrow (A). Shift snaps to 45°; drag the middle handle to curve it.");
        _pickButton = Add("Eyedropper", "Pick color", "Pick color (I). Click to copy HEX or Shift+click to copy RGB.", _ => PickColor());
        Tool(EditorTool.Text, "Text", "Text", "Text (T)");
        Tool(EditorTool.Callout, "Callout", "Callout", "Callout (O). Press where it should point, drag to where the words go.");
        Tool(EditorTool.Rectangle, "Shape", "Shape", "Boxes and ellipses (R, E)");
        Tool(EditorTool.Step, "Step", "Step", "Numbered steps (S)");
        Tool(EditorTool.Highlight, "Highlight", "Highlight", "Highlighter (H)");
        Tool(EditorTool.Redact, "Redact", "Blur", "Blur or pixelate something private (B)");
        Tool(EditorTool.Pen, "Pen", "Pen", "Draw freehand (P)");
        Tool(EditorTool.Spotlight, "Spotlight", "Spotlight", "Dim everything outside an area (L)");
        Tool(EditorTool.Magnify, "Magnify", "Magnify", "Enlarge a detail (M)");
        Tool(EditorTool.Stamp, "Stamp", "Stamp", "Check marks, crosses, stars and pointers (K)");
        Tool(EditorTool.Crop, "Crop", "Crop", "Crop (C)");
        Tool(EditorTool.CutOut, "CutOut", "Cut out", "Remove a strip from the middle and close the gap (X)");
        Add("Grab", "Grab text", "Read the text in the image (Ctrl+T)", b => { _ = ShowOcrAsync(); });
        Add("Effects", "Effects", "Torn edges, shadows, rounded corners", _ => ApplyEffects());
        Add("Image", "Image", "Resize, rotate, flip, border, combine", anchor =>
        {
            var menu = ImageMenu();
            menu.PlacementTarget = anchor;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        });

        // Reserve one full slot for More only when commands no longer fit beside Capture and Share.
        var host = new Grid { ClipToBounds = true };
        host.Children.Add(tools);
        var overflow = new ToolButton
        {
            Content = IconOver(Ui.Glyph.More, "More"), Width = toolWidth, Height = 56,
            Style = (Style)FindResource("SD.Tool"), ToolTip = "More tools",
        };
        Ui.AutomationName(overflow, "More tools");
        tools.Children.Add(overflow);
        host.SizeChanged += (_, _) =>
        {
            int slots = (int)(host.ActualWidth / toolWidth);
            int visible = slots >= commands.Count ? commands.Count : Math.Max(0, slots - 1);
            overflow.Visibility = visible == commands.Count ? Visibility.Collapsed : Visibility.Visible;
            for (int i = 0; i < commands.Count; i++)
                commands[i].Button.Visibility = i < visible ? Visibility.Visible : Visibility.Collapsed;
            UpdateOverflow();
        };
        void UpdateOverflow() => overflow.IsChecked = commands.Any(c => c.Button.Visibility == Visibility.Collapsed && c.Button.IsChecked == true);
        foreach (var command in commands)
        {
            command.Button.Checked += (_, _) => UpdateOverflow();
            command.Button.Unchecked += (_, _) => UpdateOverflow();
        }
        overflow.Click += (_, _) =>
        {
            UpdateOverflow();
            var menu = new ContextMenu { PlacementTarget = overflow, Placement = PlacementMode.Bottom };
            foreach (var command in commands.Where(c => c.Button.Visibility == Visibility.Collapsed))
            {
                var item = new MenuItem
                {
                    Header = command.Name, Icon = Icons.Get(command.Icon, 18),
                    IsChecked = command.Button.IsChecked == true, ToolTip = command.Button.ToolTip,
                };
                item.Click += (_, _) => Dispatcher.BeginInvoke(() => command.Run(overflow));
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        };
        _toolsArea = host;
        bar.Children.Add(host);
        top.Child = bar;
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        // ---- bottom: recent captures, then the slim status line above it ----
        if (_embedded == null)
        {
            _tray = new CaptureTray();
            _tray.Opened += item => { if (item.Id != _item?.Id || _video != null) AppController.OpenItem(item); };
            _tray.Deleting += OnTrayDeleting;
            _trayHost = new Border { Child = _tray, Visibility = AppServices.Settings.ShowTray ? Visibility.Visible : Visibility.Collapsed };
            DockPanel.SetDock(_trayHost, Dock.Bottom);
            root.Children.Add(_trayHost);
        }
        var status = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(8, 1, 8, 1) }
            .Brush(Border.BorderBrushProperty, "SD.Stroke").Brush(Border.BackgroundProperty, "SD.Surface");
        var line = new DockPanel();
        var zoom = new StackPanel { Orientation = Orientation.Horizontal };
        _statusPos.Margin = new Thickness(0, 0, 14, 0);
        zoom.Children.Add(_statusPos);
        zoom.Children.Add(Ui.IconButton(Ui.Glyph.ZoomOut, "Zoom out (Ctrl+-)", () => ZoomBy(1 / 1.25), size: 13));
        var pct = Ui.IconButton("", "Actual size (Ctrl+1)", () => SetZoom(1), "100%");
        pct.Content = _statusZoom;
        pct.Padding = new Thickness(4, 5, 4, 5);
        _statusZoom.MinWidth = 40;
        _statusZoom.TextAlignment = TextAlignment.Center;
        zoom.Children.Add(pct);
        zoom.Children.Add(Ui.IconButton(Ui.Glyph.ZoomIn, "Zoom in (Ctrl++)", () => ZoomBy(1.25), size: 13));
        zoom.Children.Add(Ui.IconButton(Ui.Glyph.Fit, "Fit to window (Ctrl+0)", Fit, size: 13));
        DockPanel.SetDock(zoom, Dock.Right);
        line.Children.Add(zoom);
        _zoomArea = zoom;
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(_undoBtn);
        left.Children.Add(_redoBtn);
        if (_embedded == null)
        {
            var toggle = Ui.IconButton(AppServices.Settings.ShowTray ? Ui.Glyph.Down : Ui.Glyph.Up, "Show or hide recent captures", () => { }, "Recent captures", 11);
            toggle.Click += (_, _) =>
            {
                bool on = _trayHost!.Visibility != Visibility.Visible;
                _trayHost.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                ((TextBlock)((StackPanel)toggle.Content).Children[0]).Text = on ? Ui.Glyph.Down : Ui.Glyph.Up;
                AppServices.Settings.ShowTray = on;
                AppServices.SaveSettings(raiseChanged: false);
            };
            left.Children.Add(toggle);
            left.Children.Add(Ui.IconButton(Ui.Glyph.Library, "Search every capture (Ctrl+Alt+O)", AppController.ShowLibrary, "Library", 13));
            left.Children.Add(Ui.IconButton(Ui.Glyph.Settings, "SnatchIt settings", () => AppController.ShowSettings(), "Settings", 13));
        }
        _statusSize.Margin = new Thickness(10, 0, 0, 0);
        left.Children.Add(_statusSize);
        line.Children.Add(left);
        status.Child = line;
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(status);

        // ---- right: quick styles, then fine tuning ----
        _rightPane.Brush(Border.BorderBrushProperty, "SD.Stroke").Brush(Border.BackgroundProperty, "SD.Surface");
        _rightPane.Child = new ScrollViewer { Content = _props, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        DockPanel.SetDock(_rightPane, Dock.Right);
        root.Children.Add(_rightPane);

        // ---- canvas ----
        _stage.LayoutTransform = _scale;
        _stage.Margin = new Thickness(24);
        _stage.HorizontalAlignment = HorizontalAlignment.Center;
        _stage.VerticalAlignment = VerticalAlignment.Center;
        _stage.Children.Add(_checker);
        _stage.Children.Add(_editLayer);
        _scroller.Content = _stage;
        var canvasHost = new Grid();
        // The pattern is behind the scroller so it never scales or appears in an export.
        void RefreshCanvas(object? sender, EventArgs args)
        {
            canvasHost.Background = CanvasPattern();
            _checker.Background = CanvasPattern(checker: true);
        }
        RefreshCanvas(null, EventArgs.Empty);
        ThemeManager.ThemeChanged += RefreshCanvas;
        Closed += (_, _) => ThemeManager.ThemeChanged -= RefreshCanvas;
        canvasHost.Children.Add(_scroller);
        _flash.Child = _flashText;
        _hideFlash.Tick += (_, _) => HideFlash();
        Closed += (_, _) => _hideFlash.Stop();
        canvasHost.Children.Add(_flash);
        canvasHost.PreviewMouseWheel += OnWheel;
        canvasHost.PreviewMouseDown += OnPanStart;
        canvasHost.PreviewMouseMove += OnPanMove;
        canvasHost.PreviewMouseUp += OnPanEnd;
        canvasHost.AllowDrop = true;
        canvasHost.Drop += OnDropFile;
        _canvasHost = canvasHost;
        var center = new Grid();
        center.SetResourceReference(Panel.BackgroundProperty, "SD.Canvas");
        center.Children.Add(canvasHost);
        center.Children.Add(_videoHost);
        root.Children.Add(center);
        return root;
    }

    private readonly TextBlock _flashText = Ui.Label("", size: Studio.Body, weight: FontWeights.SemiBold);
    private readonly Border _flash = new Border
    {
        CornerRadius = new CornerRadius(Studio.Radius),
        Padding = new Thickness(Studio.Inset, Studio.Gap, Studio.Inset, Studio.Gap),
        Margin = new Thickness(0, 0, 0, 24), BorderThickness = new Thickness(1),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
        IsHitTestVisible = false, Opacity = 0,
    }.Brush(Border.BackgroundProperty, "SD.Surface").Brush(Border.BorderBrushProperty, "SD.StrokeStrong");
    private readonly System.Windows.Threading.DispatcherTimer _hideFlash = new() { Interval = TimeSpan.FromMilliseconds(1200) };

    /// <summary>A short confirmation over the canvas. The timer still dismisses it with motion off.</summary>
    private void Flash(string text)
    {
        _hideFlash.Stop();
        _flashText.Text = text;
        _flash.BeginAnimation(OpacityProperty, null);
        _flash.Opacity = 1;
        _hideFlash.Start();
    }

    private void HideFlash()
    {
        _hideFlash.Stop();
        _flash.Opacity = 0;
        if (Motion.Enabled)
            _flash.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(
                1, 0, TimeSpan.FromMilliseconds(Studio.Transition)));
    }

    private ContextMenu ImageMenu()
    {
        var m = new ContextMenu();
        void Add(string text, Action a) { var i = new MenuItem { Header = text }; i.Click += (_, _) => a(); m.Items.Add(i); }
        Add("Effects…", ApplyEffects);
        Add("Resize…", ResizeImage);
        Add("Add a border…", AddBorder);
        Add("Trim empty edges", TrimEdges);
        m.Items.Add(new Separator());
        Add("Rotate left", () => Rotate(RotateDirection.CounterClockwise90));
        Add("Rotate right", () => Rotate(RotateDirection.Clockwise90));
        Add("Flip horizontally", () => Flip(false));
        Add("Flip vertically", () => Flip(true));
        if (_embedded == null)
        {
            m.Items.Add(new Separator());
            Add("Combine with other captures…", Combine);
            Add("Show in folder", ShowInFolder);
        }
        return m;
    }

    private Brush CanvasPattern(bool checker = false)
    {
        Brush ColorOf(string name) => (Brush)FindResource(name);
        if (!checker && SystemParameters.HighContrast) return ColorOf("SD.Canvas");

        const int size = 16, half = size / 2;
        var tile = new Rect(0, 0, size, size);
        var pattern = new DrawingGroup();
        using (var dc = pattern.Open())
        {
            dc.DrawRectangle(ColorOf(checker ? "SD.Checker1" : "SD.Canvas"), null, tile);
            if (checker)
            {
                dc.DrawRectangle(ColorOf("SD.Checker2"), null, new Rect(0, 0, half, half));
                dc.DrawRectangle(ColorOf("SD.Checker2"), null, new Rect(half, half, half, half));
            }
            else dc.DrawEllipse(ColorOf("SD.StrokeStrong"), null, new Point(half, half), 1, 1);
        }
        var brush = new DrawingBrush(pattern) { TileMode = TileMode.Tile, Viewport = tile, ViewportUnits = BrushMappingMode.Absolute };
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }

    private Button DragOutButton()
    {
        var b = Ui.IconButton(Ui.Glyph.Drag, "Drag the image into another app or press Enter to copy it", CopyImage);
        b.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            try
            {
                var path = Path.Combine(AppServices.TempDirectory, SafeName() + ".png");
                File.WriteAllBytes(path, PngCodec.Encode(_canvas.Flatten()));
                var data = new DataObject(DataFormats.FileDrop, new[] { path });
                data.SetImage(_canvas.Flatten().ToBitmapSource());
                DragDrop.DoDragDrop(b, data, DragDropEffects.Copy);
            }
            catch (Exception ex) { Log.Error("Drag out", ex); }
        };
        return b;
    }

    private string SafeName() => FileNameSanitizer.Sanitize(_item?.Title ?? _ctx?.SourceTitle ?? "SnatchIt capture");

    private void SyncToolButtons()
    {
        var tool = _canvas.Tool;
        if (tool is EditorTool.Rectangle or EditorTool.Ellipse) _lastShape = tool;
        foreach (var (t, b) in _toolButtons) b.IsChecked = t == tool || (t == EditorTool.Rectangle && tool == EditorTool.Ellipse);
    }

    private void UpdateTitle()
    {
        if (_embedded != null) { Title = (_canvas.IsDirty ? "● " : "") + _embedded.Title + " — SnatchIt"; return; }
        var name = _item?.Title ?? (_projectPath != null ? Path.GetFileNameWithoutExtension(_projectPath) : "New capture");
        Title = name + " — SnatchIt";
    }

    private void UpdateStatus()
    {
        if (_video != null) return; // the picture's size and zoom don't apply while a video is showing
        _checker.Width = _canvas.Base.Width;
        _checker.Height = _canvas.Base.Height;
        _statusSize.Text = $"{_canvas.Base.Width} × {_canvas.Base.Height} px" + (_canvas.Doc.Items.Count > 0 ? $"   ·   {_canvas.Doc.Items.Count} annotation{(_canvas.Doc.Items.Count == 1 ? "" : "s")}" : "");
        _statusZoom.Text = $"{Math.Round(_zoom * 100)}%";
    }

    private void UpdateUndoButtons()
    {
        _undoBtn.IsEnabled = _canvas.History.CanUndo;
        _redoBtn.IsEnabled = _canvas.History.CanRedo;
        _undoBtn.ToolTip = _canvas.History.UndoLabel is { } u ? $"Undo {u.ToLowerInvariant()} (Ctrl+Z)" : "Undo (Ctrl+Z)";
        _redoBtn.ToolTip = _canvas.History.RedoLabel is { } r ? $"Redo {r.ToLowerInvariant()} (Ctrl+Y)" : "Redo (Ctrl+Y)";
    }

    // ---------------- zoom & pan ----------------

    private double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    private void ApplyZoom(double zoom)
    {
        _zoom = Math.Clamp(zoom, 0.05, 16);
        double s = _zoom / DpiScale; // 100% = one image pixel per physical screen pixel
        _scale.ScaleX = _scale.ScaleY = s;
        _canvas.ScreenScale = _zoom;
        _eyedropper?.SetZoom(_zoom);
        RenderOptions.SetBitmapScalingMode(_canvas, _zoom >= 2 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        _canvas.RenderOverlay();
        UpdateStatus();
        PositionTextEditor();
    }

    private void SetZoom(double zoom, Point? anchorInViewport = null)
    {
        _fitMode = false;
        var anchor = anchorInViewport ?? new Point(_scroller.ViewportWidth / 2, _scroller.ViewportHeight / 2);
        var imgPt = _scroller.TranslatePoint(anchor, _canvas);
        ApplyZoom(zoom);
        _scroller.UpdateLayout();
        var newPt = _canvas.TranslatePoint(imgPt, _scroller);
        _scroller.ScrollToHorizontalOffset(_scroller.HorizontalOffset + newPt.X - anchor.X);
        _scroller.ScrollToVerticalOffset(_scroller.VerticalOffset + newPt.Y - anchor.Y);
    }

    private void ZoomBy(double factor, Point? anchor = null) => SetZoom(_zoom * factor, anchor);

    private void Fit()
    {
        _fitMode = true;
        double vw = _scroller.ActualWidth - 56, vh = _scroller.ActualHeight - 56;
        if (vw <= 0 || vh <= 0) return;
        double zx = vw * DpiScale / _canvas.Base.Width, zy = vh * DpiScale / _canvas.Base.Height;
        ApplyZoom(Math.Min(1, Math.Min(zx, zy)));
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        e.Handled = true;
        ZoomBy(e.Delta > 0 ? 1.15 : 1 / 1.15, e.GetPosition(_scroller));
    }

    private void OnPanStart(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle && !(e.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space))) return;
        _panStart = e.GetPosition(_scroller);
        _panOffset = new Point(_scroller.HorizontalOffset, _scroller.VerticalOffset);
        ((UIElement)sender).CaptureMouse();
        Cursor = Cursors.ScrollAll;
        e.Handled = true;
    }

    private void OnPanMove(object sender, MouseEventArgs e)
    {
        if (_panStart is not { } s) return;
        var p = e.GetPosition(_scroller);
        _scroller.ScrollToHorizontalOffset(_panOffset.X - (p.X - s.X));
        _scroller.ScrollToVerticalOffset(_panOffset.Y - (p.Y - s.Y));
        e.Handled = true;
    }

    private void OnPanEnd(object sender, MouseButtonEventArgs e)
    {
        if (_panStart == null) return;
        _panStart = null;
        ((UIElement)sender).ReleaseMouseCapture();
        Cursor = null;
        e.Handled = true;
    }

    // ---------------- keyboard ----------------

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_video != null) return; // Space, I, O and the arrows belong to the player
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        bool ctrl = mods.HasFlag(ModifierKeys.Control), shift = mods.HasFlag(ModifierKeys.Shift);

        if (_textBox != null && _textBox.IsKeyboardFocusWithin)
        {
            if (key == Key.Escape || (key == Key.Enter && ctrl)) { EndTextEdit(commit: true); e.Handled = true; }
            return;
        }
        if (Keyboard.FocusedElement is TextBox or ComboBox) // typing in the properties pane
        {
            if (key == Key.Escape) { _canvas.Focus(); e.Handled = true; }
            return;
        }

        // Let controls handle their own navigation and activation. Letter shortcuts stay global.
        if (Keyboard.FocusedElement is Slider or ButtonBase &&
            key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or
                Key.PageUp or Key.PageDown or Key.Enter or Key.Space) return;

        e.Handled = true;
        if (ctrl)
        {
            switch (key)
            {
                case Key.Z when shift: Redo(); return;
                case Key.Z: Undo(); return;
                case Key.Y: Redo(); return;
                case Key.S when shift: SaveAs(); return;
                case Key.P when _embedded == null: PrintImage(); return;
                case Key.S: Save(); return;
                case Key.C when shift: CopyImage(); return;
                case Key.C: if (_canvas.Selected == null) CopyImage(); else CopyAnnotation(); return;
                case Key.V: Paste(); return;
                case Key.D: _canvas.DuplicateSelected(); return;
                case Key.T: _ = ShowOcrAsync(); return;
                case Key.D0 or Key.NumPad0: Fit(); return;
                case Key.D1 or Key.NumPad1: SetZoom(1); return;
                case Key.OemPlus or Key.Add: ZoomBy(1.25); return;
                case Key.OemMinus or Key.Subtract: ZoomBy(1 / 1.25); return;
                case Key.W: Close(); return;
                case Key.OemCloseBrackets: _canvas.Arrange(true); return;
                case Key.OemOpenBrackets: _canvas.Arrange(false); return;
            }
            e.Handled = false;
            return;
        }

        if (_eyedropper != null)
        {
            if (key == Key.Escape) { BuildProperties(); _canvas.Focus(); return; }
            if (_eyedropper.HandleKey(key, shift)) return;
        }

        double step = shift ? 10 : 1;
        switch (key)
        {
            case Key.Delete or Key.Back: _canvas.DeleteSelected(); return;
            case Key.Escape:
                if (_canvas.Tool is EditorTool.Crop or EditorTool.CutOut) _canvas.SetTool(EditorTool.Select);
                else if (_canvas.Selected != null) _canvas.Select(null);
                else _canvas.SetTool(EditorTool.Select);
                return;
            case Key.Enter when _canvas.Tool == EditorTool.Crop: _canvas.ApplyCrop(); UpdateStatus(); Fit(); return;
            case Key.Enter when _canvas.Selected is TextAnnotation t: BeginTextEdit(t, false); return;
            case Key.Left when _canvas.Selected == null && _tray != null: OpenNeighbour(-1); return;
            case Key.Right when _canvas.Selected == null && _tray != null: OpenNeighbour(1); return;
            case Key.Left: _canvas.Nudge(-step, 0); return;
            case Key.Right: _canvas.Nudge(step, 0); return;
            case Key.Up: _canvas.Nudge(0, -step); return;
            case Key.Down: _canvas.Nudge(0, step); return;
            case Key.I when mods == ModifierKeys.None: if (!e.IsRepeat) PickColor(); return;
            case Key.V: _canvas.SetTool(EditorTool.Select); return;
            case Key.A: _canvas.SetTool(EditorTool.Arrow); return;
            case Key.R: _canvas.SetTool(EditorTool.Rectangle); return;
            case Key.E: _canvas.SetTool(EditorTool.Ellipse); return;
            case Key.H: _canvas.SetTool(EditorTool.Highlight); return;
            case Key.T: _canvas.SetTool(EditorTool.Text); return;
            case Key.S: _canvas.SetTool(EditorTool.Step); return;
            case Key.O: _canvas.SetTool(EditorTool.Callout); return;
            case Key.B: _canvas.SetTool(EditorTool.Redact); return;
            case Key.P: _canvas.SetTool(EditorTool.Pen); return;
            case Key.L: _canvas.SetTool(EditorTool.Spotlight); return;
            case Key.C: _canvas.SetTool(EditorTool.Crop); return;
            case Key.M: _canvas.SetTool(EditorTool.Magnify); return;
            case Key.K: _canvas.SetTool(EditorTool.Stamp); return;
            case Key.X: _canvas.SetTool(EditorTool.CutOut); return;
            case Key.Space: return; // held for panning
        }
        e.Handled = false;
    }

    private void Undo() { EndTextEdit(true); _canvas.Undo(); UpdateStatus(); }
    private void Redo() { EndTextEdit(true); _canvas.Redo(); UpdateStatus(); }

    // ---------------- text editing ----------------

    private void BeginTextEdit(TextAnnotation t, bool isNew)
    {
        EndTextEdit(commit: true);
        _editingText = t;
        _editingIsNew = isNew;
        _canvas.SetTextHidden(t, true);
        _textBox = new TextBox
        {
            Text = t.Text,
            AcceptsReturn = true,
            AcceptsTab = false,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            FontFamily = new FontFamily(t.FontFamily),
            FontSize = t.FontSize,
            FontWeight = t.Bold ? FontWeights.Bold : FontWeights.Normal,
            FontStyle = t.Italic ? FontStyles.Italic : FontStyles.Normal,
            Foreground = new SolidColorBrush(AnnotationRenderer.ToColor(t.Foreground)),
            CaretBrush = new SolidColorBrush(AnnotationRenderer.ToColor(t.Foreground.A == 0 ? ArgbColor.Black : t.Foreground)),
            TextWrapping = t.MaxWidth > 0 ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinWidth = t.FontSize * 2,
            Style = null,
            FocusVisualStyle = null,
        };
        if (t.MaxWidth > 0) _textBox.Width = t.MaxWidth;
        TextOptions.SetTextFormattingMode(_textBox, TextFormattingMode.Ideal);
        var fill = t.Fill.A == 0 ? Colors.Transparent : AnnotationRenderer.ToColor(t.Fill);
        _textHost = new Border
        {
            Child = _textBox,
            Background = new SolidColorBrush(fill.A == 0 ? Color.FromArgb(0x30, 0x80, 0x80, 0x80) : fill),
            CornerRadius = new CornerRadius(t.CornerRadius),
            Padding = new Thickness(t.Padding),
            BorderThickness = new Thickness(1.5 / _scale.ScaleX),
            BorderBrush = new SolidColorBrush(ThemeManager.Accent()),
        };
        _editLayer.Children.Add(_textHost);
        PositionTextEditor();
        _textBox.LostKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus is DependencyObject d && _rightPane.IsAncestorOf(d)) return; // editing font in the pane
            EndTextEdit(commit: true);
        };
        _textBox.Loaded += (_, _) => { _textBox?.Focus(); _textBox?.SelectAll(); };
    }

    private void PositionTextEditor()
    {
        if (_textHost == null || _editingText == null) return;
        Canvas.SetLeft(_textHost, _editingText.Position.X);
        Canvas.SetTop(_textHost, _editingText.Position.Y);
        _textHost.BorderThickness = new Thickness(1.5 / Math.Max(0.01, _scale.ScaleX));
    }

    /// <summary>Restyles the live text editor after a property change in the pane.</summary>
    private void RestyleTextEditor()
    {
        if (_textBox == null || _editingText is not { } t) return;
        _textBox.FontFamily = new FontFamily(t.FontFamily);
        _textBox.FontSize = t.FontSize;
        _textBox.FontWeight = t.Bold ? FontWeights.Bold : FontWeights.Normal;
        _textBox.FontStyle = t.Italic ? FontStyles.Italic : FontStyles.Normal;
        _textBox.Foreground = new SolidColorBrush(AnnotationRenderer.ToColor(t.Foreground));
        if (_textHost != null)
        {
            var fill = AnnotationRenderer.ToColor(t.Fill);
            _textHost.Background = new SolidColorBrush(fill.A == 0 ? Color.FromArgb(0x30, 0x80, 0x80, 0x80) : fill);
            _textHost.Padding = new Thickness(t.Padding);
            _textHost.CornerRadius = new CornerRadius(t.CornerRadius);
        }
    }

    private void EndTextEdit(bool commit)
    {
        if (_textBox == null || _editingText == null) return;
        var t = _editingText;
        var text = _textBox.Text;
        _editLayer.Children.Clear();
        _textBox = null; _textHost = null; _editingText = null;
        _canvas.SetTextHidden(t, false);
        if (commit) _canvas.FinishTextEdit(t, text, _editingIsNew);
        _canvas.Focus();
        BuildProperties();
    }

    private void PickColor()
    {
        if (_eyedropper != null) { BuildProperties(); _canvas.Focus(); return; }
        EndTextEdit(true);
        CloseOcr(rebuild: false);
        var start = _canvas.IsMouseOver ? Mouse.GetPosition(_canvas)
            : _scroller.TranslatePoint(new Point(_scroller.ViewportWidth / 2, _scroller.ViewportHeight / 2), _canvas);
        try
        {
            // Render once, including redactions and markup. Selection handles never enter the sample.
            _eyedropper = new ImageEyedropper(_canvas.Flatten(), start, _zoom);
        }
        catch (Exception ex)
        {
            Log.Error("Prepare editor color picker", ex);
            BuildProperties();
            Flash("Couldn't read the image color.");
            return;
        }
        _eyedropper.Accepted += CopyColor;
        _stage.Children.Add(_eyedropper);
        _props.Children.Clear();
        _eyedropper.BuildPanel(_props, () => { BuildProperties(); _canvas.Focus(); });
        if (_rightPane.Child is ScrollViewer pane) pane.ScrollToTop();
        foreach (var button in _toolButtons.Values) button.IsChecked = false;
        _pickButton.IsChecked = true;
        _canvas.Focus();
    }

    private void CopyColor(bool rgb)
    {
        if (_eyedropper == null) return;
        SampledColors.Copy(_eyedropper.Color, rgb);
        BuildProperties();
        _canvas.Focus();
    }

    private void StopPicking()
    {
        if (_eyedropper == null) return;
        _eyedropper.Accepted -= CopyColor;
        _stage.Children.Remove(_eyedropper);
        _eyedropper = null;
        _pickButton.IsChecked = false;
        SyncToolButtons();
    }

    // ---------------- properties pane ----------------

    private void BuildProperties()
    {
        StopPicking();
        _props.Children.Clear();
        if (_ocrPanel != null) return;

        if (_canvas.Tool == EditorTool.Crop) { BuildCropPanel(); return; }
        if (_canvas.Tool == EditorTool.CutOut)
        {
            _props.Children.Add(Ui.Label("Cut out", size: Studio.Heading, weight: FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 0, 0, Studio.Tight)));
            _props.Children.Add(Ui.Label("Drag down to take out a strip of rows, or sideways to take out a strip of columns. The two sides close up, and anything you drew moves with them.", true, 12));
            _props.Children.Add(Ui.Label("Ctrl+Z puts it back.", true, 12).Also(t => t.Margin = new Thickness(0, 8, 0, 0)));
            return;
        }

        var sel = _canvas.Selected;
        var target = sel ?? (_canvas.Tool == EditorTool.Select ? null : EditorStyles.Prototype(_canvas.Tool));
        var title = sel != null ? KindName(sel) : _canvas.Tool == EditorTool.Select ? "Selection" : _canvas.Tool == EditorTool.Callout ? "Callout style" : KindName(target!) + " style";
        _props.Children.Add(Ui.Label(title, size: Studio.Heading, weight: FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 0, 0, Studio.Tight)));

        if (target == null)
        {
            _props.Children.Add(Ui.Label("Click an annotation to change it, or pick a tool above. Drag to move, use the handles to resize.", true, 12).Also(t => t.Margin = new Thickness(0, 6, 0, 0)));
            BuildDocumentSection();
            return;
        }
        if (sel == null)
            _props.Children.Add(Ui.Label(_canvas.Tool == EditorTool.Callout ? "Press where it should point, then drag to where the words go." : "Applies to what you draw next.", true, 12));

        _props.Children.Add(QuickStylePanel.Build(sel != null ? EditorStyles.ToolFor(sel) : _canvas.Tool, target, PickStyle, BuildProperties));
        _props.Children.Add(Ui.Divider());

        void Change(string label, Action<Annotation> change)
        {
            if (sel != null)
            {
                _canvas.ModifySelected(label, change);
                EditorStyles.Remember(EditorStyles.ToolFor(sel), sel);
                if (sel is TextAnnotation) RestyleTextEditor();
            }
            else
            {
                change(target);
                EditorStyles.Remember(_canvas.Tool, target);
            }
        }
        Color C(ArgbColor c) => AnnotationRenderer.ToColor(c);
        ArgbColor A(Color c) => AnnotationRenderer.ToArgb(c);

        switch (target)
        {
            case ArrowAnnotation ar:
                _props.Children.Add(Ui.ColorPicker("Color", C(ar.Stroke), c => Change("Color", a => a.Stroke = A(c)), allowTransparent: false));
                _props.Children.Add(Ui.Slider("Thickness", 1, 30, ar.Thickness, v => Change("Thickness", a => a.Thickness = v)));
                var ends = new UniformGrid { Columns = 2 };
                ends.Children.Add(Ui.Labeled("Start", HeadCombo(ar.StartHead, h => Change("Arrow head", a => ((ArrowAnnotation)a).StartHead = h)))
                    .Also(x => x.Margin = new Thickness(0, Studio.Tight, Studio.Tight, Studio.Tight)));
                ends.Children.Add(Ui.Labeled("End", HeadCombo(ar.EndHead, h => Change("Arrow head", a => ((ArrowAnnotation)a).EndHead = h)))
                    .Also(x => x.Margin = new Thickness(Studio.Tight)));
                _props.Children.Add(ends);
                _props.Children.Add(Ui.Check("Dashed line", ar.Dashed, v => Change("Dashed", a => ((ArrowAnnotation)a).Dashed = v)));
                if (sel != null) _props.Children.Add(Ui.Check("Curved", ar.Curved, v => Change("Curve", a => ((ArrowAnnotation)a).Curved = v)));
                break;
            case HighlightAnnotation hl:
                _props.Children.Add(Ui.ColorPicker("Color", C(hl.Fill).Also(_ => { }) is var hc ? Color.FromRgb(hc.R, hc.G, hc.B) : default,
                    c => Change("Color", a => a.Fill = new ArgbColor(a.Fill.A == 0 ? (byte)110 : a.Fill.A, c.R, c.G, c.B)), allowTransparent: false));
                _props.Children.Add(Ui.Slider("Strength", 20, 100, Math.Round(hl.Fill.A / 2.55), v => Change("Strength", a => a.Fill = a.Fill.WithAlpha((byte)Math.Round(v * 2.55))), "0'%'"));
                break;
            case ShapeAnnotation sh:
                _props.Children.Add(Ui.ColorPicker("Outline", C(sh.Stroke), c => Change("Outline", a => a.Stroke = A(c))));
                _props.Children.Add(Ui.ColorPicker("Fill", C(sh.Fill), c => Change("Fill", a => a.Fill = A(c))));
                _props.Children.Add(Ui.Slider("Thickness", 0, 30, sh.Thickness, v => Change("Thickness", a => a.Thickness = v)));
                if (sh.Shape == ShapeKind.Rectangle)
                    _props.Children.Add(Ui.Slider("Corner radius", 0, 60, sh.CornerRadius, v => Change("Corners", a => ((ShapeAnnotation)a).CornerRadius = v)));
                _props.Children.Add(Ui.Check("Dashed outline", sh.Dashed, v => Change("Dashed", a => ((ShapeAnnotation)a).Dashed = v)));
                if (sel != null)
                    _props.Children.Add(Ui.Labeled("Shape", Ui.Combo(new[] { (ShapeKind.Rectangle, "Rectangle"), (ShapeKind.Ellipse, "Ellipse") }, sh.Shape,
                        k => { Change("Shape", a => ((ShapeAnnotation)a).Shape = k); BuildProperties(); })));
                break;
            case TextAnnotation tx:
                _props.Children.Add(Ui.ColorPicker("Text color", C(tx.Foreground), c => Change("Text color", a => ((TextAnnotation)a).Foreground = A(c)), allowTransparent: false));
                _props.Children.Add(Ui.ColorPicker("Background", C(tx.Fill), c => Change("Background", a => a.Fill = A(c))));
                _props.Children.Add(Ui.ColorPicker("Border", C(tx.Stroke), c => Change("Border", a => a.Stroke = A(c))));
                _props.Children.Add(Ui.Slider("Border thickness", 0, 12, tx.Thickness, v => Change("Border", a => a.Thickness = v)));
                InspectorSection("Typography");
                _props.Children.Add(Ui.Labeled("Font", Ui.Combo(Fonts().Select(f => (f, f)), tx.FontFamily, f => Change("Font", a => ((TextAnnotation)a).FontFamily = f))));
                _props.Children.Add(Ui.Slider("Size", 8, 120, tx.FontSize, v => Change("Font size", a => ((TextAnnotation)a).FontSize = v)));
                var style = new StackPanel { Orientation = Orientation.Horizontal };
                style.Children.Add(Ui.Check("Bold", tx.Bold, v => Change("Bold", a => ((TextAnnotation)a).Bold = v)).Also(c => c.Margin = new Thickness(0, 4, 16, 4)));
                style.Children.Add(Ui.Check("Italic", tx.Italic, v => Change("Italic", a => ((TextAnnotation)a).Italic = v)));
                _props.Children.Add(style);
                InspectorSection("Layout");
                _props.Children.Add(Ui.Slider("Padding", 0, 40, tx.Padding, v => Change("Padding", a => ((TextAnnotation)a).Padding = v)));
                _props.Children.Add(Ui.Slider("Corner radius", 0, 40, tx.CornerRadius, v => Change("Corners", a => ((TextAnnotation)a).CornerRadius = v)));
                if (sel is TextAnnotation st)
                {
                    _props.Children.Add(Ui.Check("Callout pointer", st.CalloutTarget != null, v => Change("Callout", a =>
                    {
                        var t = (TextAnnotation)a;
                        t.CalloutTarget = v ? new PointD(t.Box.X + t.Box.Width / 2, t.Box.Bottom + Math.Max(40, t.Box.Height)) : null;
                    })));
                    _props.Children.Add(Ui.Check("Wrap text", st.MaxWidth > 0, v => Change("Wrap", a =>
                    {
                        var t = (TextAnnotation)a;
                        t.MaxWidth = v ? Math.Max(120, t.MeasuredWidth) : 0;
                        AnnotationRenderer.Measure(t, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                    })));
                    _props.Children.Add(Ui.Button("Edit text", () => BeginTextEdit(st, false)).Also(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 6, 0, 0); }));
                }
                break;
            case StepMarkerAnnotation sm:
                _props.Children.Add(Ui.ColorPicker("Color", C(sm.Fill), c => Change("Color", a => a.Fill = A(c)), allowTransparent: false));
                _props.Children.Add(Ui.ColorPicker("Number color", C(sm.Foreground), c => Change("Number color", a => ((StepMarkerAnnotation)a).Foreground = A(c)), allowTransparent: false));
                _props.Children.Add(Ui.Slider("Size", 16, 160, sm.Size, v => Change("Size", a => ((StepMarkerAnnotation)a).Size = v)));
                _props.Children.Add(Ui.Labeled("Style", Ui.Combo(new[] { (StepMarkerStyle.Circle, "Circle"), (StepMarkerStyle.Square, "Rounded square"), (StepMarkerStyle.Teardrop, "Pin") }, sm.Style,
                    s => Change("Style", a => ((StepMarkerAnnotation)a).Style = s))));
                if (sel is StepMarkerAnnotation ssm)
                    _props.Children.Add(Ui.Labeled("Label beside the number", Ui.TextBox(ssm.Label ?? "", v => Change("Label", a => ((StepMarkerAnnotation)a).Label = string.IsNullOrWhiteSpace(v) ? null : v))));
                BuildNumberingSection();
                break;
            case StampAnnotation stp:
                _props.Children.Add(Ui.Labeled("Symbol", Ui.Combo(new[] { (StampKind.Check, "Check mark"), (StampKind.Cross, "Cross"), (StampKind.Exclamation, "Exclamation mark"), (StampKind.Question, "Question mark"), (StampKind.Info, "Info"), (StampKind.Star, "Star"), (StampKind.Heart, "Heart"), (StampKind.Pointer, "Mouse pointer") }, stp.Kind,
                    k => Change("Symbol", a => ((StampAnnotation)a).Kind = k))));
                _props.Children.Add(Ui.ColorPicker("Color", C(stp.Fill), c => Change("Color", a => a.Fill = A(c)), allowTransparent: false));
                _props.Children.Add(Ui.ColorPicker("Symbol and outline", C(stp.Stroke), c => Change("Outline", a => a.Stroke = A(c)), allowTransparent: false));
                _props.Children.Add(Ui.Slider("Size", 16, 300, stp.Size, v => Change("Size", a => ((StampAnnotation)a).Size = v)));
                break;
            case MagnifyAnnotation mg:
                _props.Children.Add(Ui.Slider("Zoom", 1.5, 6, mg.Zoom, v => Change("Zoom", a => ((MagnifyAnnotation)a).Zoom = v), "0.0'×'", 0.5));
                _props.Children.Add(Ui.Labeled("Shape", Ui.Combo(new[] { (ShapeKind.Ellipse, "Circle"), (ShapeKind.Rectangle, "Square") }, mg.Shape, k => Change("Shape", a => ((MagnifyAnnotation)a).Shape = k))));
                _props.Children.Add(Ui.Slider("Size", 60, 600, mg.Size, v => Change("Size", a => ((MagnifyAnnotation)a).Size = v)));
                _props.Children.Add(Ui.ColorPicker("Border", C(mg.Stroke), c => Change("Border", a => a.Stroke = A(c))));
                _props.Children.Add(Ui.Slider("Border thickness", 0, 16, mg.Thickness, v => Change("Border", a => a.Thickness = v)));
                break;
            case RedactionAnnotation rd:
                _props.Children.Add(Ui.Labeled("Effect", Ui.Combo(new[] { (RedactionMode.Pixelate, "Pixelate"), (RedactionMode.Blur, "Blur") }, rd.Mode,
                    m => Change("Effect", a => ((RedactionAnnotation)a).Mode = m))));
                _props.Children.Add(Ui.Slider("Strength", 2, 60, rd.Strength, v => Change("Strength", a => ((RedactionAnnotation)a).Strength = (int)v)));
                _props.Children.Add(Ui.Label("Blurred and pixelated areas are permanently baked into the saved image, so the original text can't be recovered from the file.", true, 11).Also(t => t.Margin = new Thickness(0, 8, 0, 0)));
                break;
            case FreehandAnnotation fh:
                _props.Children.Add(Ui.ColorPicker("Color", C(fh.Stroke), c => Change("Color", a => a.Stroke = A(c)), allowTransparent: false));
                _props.Children.Add(Ui.Slider("Thickness", 1, 40, fh.Thickness, v => Change("Thickness", a => a.Thickness = v)));
                _props.Children.Add(Ui.Check("Marker (see-through)", fh.IsMarker, v => Change("Marker", a => ((FreehandAnnotation)a).IsMarker = v)));
                break;
            case SpotlightAnnotation sp:
                _props.Children.Add(Ui.Labeled("Shape", Ui.Combo(new[] { (ShapeKind.Rectangle, "Rectangle"), (ShapeKind.Ellipse, "Ellipse") }, sp.Shape,
                    k => Change("Shape", a => ((SpotlightAnnotation)a).Shape = k))));
                _props.Children.Add(Ui.Slider("Dim outside", 20, 95, Math.Round(sp.DimAlpha / 2.55), v => Change("Dim", a => ((SpotlightAnnotation)a).DimAlpha = (byte)Math.Round(v * 2.55)), "0'%'"));
                break;
        }

        if (target is not (RedactionAnnotation or SpotlightAnnotation or HighlightAnnotation))
        {
            InspectorSection("Effects");
            _props.Children.Add(Ui.Slider("Opacity", 10, 100, Math.Round(target.Opacity * 100), v => Change("Opacity", a => a.Opacity = v / 100), "0'%'"));
            _props.Children.Add(Ui.Check("Drop shadow", target.Shadow, v => Change("Shadow", a => a.Shadow = v)));
        }

        if (sel != null)
        {
            InspectorSection("Arrange");
            var row = new WrapPanel();
            row.Children.Add(Ui.IconButton(Ui.Glyph.Front, "Bring to front (Ctrl+])", () => _canvas.Arrange(true)));
            row.Children.Add(Ui.IconButton(Ui.Glyph.Back, "Send to back (Ctrl+[)", () => _canvas.Arrange(false)));
            row.Children.Add(Ui.IconButton(Ui.Glyph.Duplicate, "Duplicate (Ctrl+D)", () => _canvas.DuplicateSelected()));
            row.Children.Add(Ui.IconButton(Ui.Glyph.Delete, "Delete (Del)", () => _canvas.DeleteSelected()));
            _props.Children.Add(row);
            _props.Children.Add(Ui.Check("Lock in place", sel.Locked, v => { _canvas.ModifySelected("Lock", a => a.Locked = v); if (v) _canvas.Select(null); }));
        }
    }

    /// <summary>A quick style was clicked: restyle the selected item, or set how the next one will look.</summary>
    private void PickStyle(Annotation look)
    {
        if (_canvas.Selected is { } sel)
        {
            _canvas.ModifySelected("Style", a => { QuickStyles.Apply(a, look); if (a is TextAnnotation t) AnnotationRenderer.Measure(t, VisualTreeHelper.GetDpi(this).PixelsPerDip); });
            EditorStyles.Remember(EditorStyles.ToolFor(sel), sel);
            if (sel is TextAnnotation) RestyleTextEditor();
            _canvas.RenderOverlay();
            BuildProperties();
            return;
        }
        // A shape's look decides whether you draw a box or an ellipse.
        var tool = look is ShapeAnnotation and not HighlightAnnotation ? EditorStyles.ToolFor(look) : _canvas.Tool;
        EditorStyles.Remember(tool, look);
        if (tool != _canvas.Tool) _canvas.SetTool(tool); else BuildProperties();
    }

    private void InspectorSection(string name)
    {
        _props.Children.Add(Ui.Divider());
        _props.Children.Add(Ui.Label(name, size: Studio.Body, weight: FontWeights.SemiBold)
            .Also(t => t.Margin = new Thickness(0, Studio.Tight, 0, Studio.Gap)));
    }

    private void BuildNumberingSection()
    {
        InspectorSection("Numbering");
        _props.Children.Add(Ui.Labeled("Format", Ui.Combo(new[] { (StepNumbering.Numbers, "1, 2, 3"), (StepNumbering.UpperLetters, "A, B, C"), (StepNumbering.LowerLetters, "a, b, c"), (StepNumbering.Roman, "I, II, III") },
            _canvas.Doc.Numbering, n => _canvas.ModifyDocument("Numbering", d => d.Numbering = n))));
        var start = Ui.IntBox(_canvas.Doc.StepStart, 0, 9999, v => { if (v != _canvas.Doc.StepStart) _canvas.ModifyDocument("Start number", d => d.StepStart = v); });
        _props.Children.Add(Ui.Labeled("Start at", start));
        _props.Children.Add(Ui.Label("Steps renumber themselves when you add, delete or reorder them (Bring to front / Send to back change the order).", true, 11));
    }

    private void BuildDocumentSection()
    {
        if (_canvas.Doc.Items.OfType<StepMarkerAnnotation>().Any()) BuildNumberingSection();
        InspectorSection("Image");
        _props.Children.Add(Ui.Label($"{_canvas.Base.Width} × {_canvas.Base.Height} pixels", true, 12));
        if (_item != null)
        {
            _props.Children.Add(Ui.Label(_item.FileName, true, 12).Also(t => t.Margin = new Thickness(0, 4, 0, 0)));
            if (_item.SourceApp != null) _props.Children.Add(Ui.Label("From " + _item.SourceApp, true, 12));
        }
        if (OriginalPath is { } orig && File.Exists(orig))
            _props.Children.Add(Ui.Button("Go back to the original capture", () => RestoreOriginal(orig)).Also(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 12, 0, 0); }));
        if (_canvas.Doc.Items.Count > 0)
            _props.Children.Add(Ui.Button("Remove all annotations", () =>
            {
                if (Ui.Ask(this, "Remove all annotations?", "Every arrow, shape, step and blur on this image will be removed. You can undo this.", MessageBoxButton.YesNo, "Remove all", "Keep") == MessageBoxResult.Yes)
                    _canvas.ModifyDocument("Remove all", d => d.Items.Clear());
            }).Also(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 12, 0, 0); }));
    }

    private void BuildCropPanel()
    {
        _props.Children.Add(Ui.Label("Crop", size: Studio.Heading, weight: FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 0, 0, Studio.Tight)));
        _props.Children.Add(Ui.Label("Drag the handles or draw a new area. Enter applies, Esc cancels.", true, 12));
        var cr = _canvas.CropRect ?? new RectD(0, 0, _canvas.Base.Width, _canvas.Base.Height);
        var r = cr.ToRectI();
        _props.Children.Add(Ui.Header("SIZE"));
        _props.Children.Add(Ui.Label($"{r.Width} × {r.Height} px at {r.X}, {r.Y}", true, 12));
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        bar.Children.Add(Ui.Button("Apply", () => { _canvas.ApplyCrop(); UpdateStatus(); Fit(); }, primary: true).Also(b => b.Margin = new Thickness(0)));
        bar.Children.Add(Ui.Button("Cancel", () => _canvas.SetTool(EditorTool.Select)));
        _props.Children.Add(bar);
        _props.Children.Add(Ui.Button("Trim empty edges", TrimEdges).Also(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 12, 0, 0); }));
    }

    private static IEnumerable<string> Fonts()
    {
        var preferred = new[] { "Segoe UI", "Segoe UI Variable Display", "Arial", "Calibri", "Consolas", "Georgia", "Segoe Print", "Cascadia Code", "Verdana", "Tahoma" };
        var installed = Fonts_ ??= System.Windows.Media.Fonts.SystemFontFamilies.Select(f => f.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return preferred.Where(installed.Contains).Concat(installed.Except(preferred, StringComparer.OrdinalIgnoreCase).OrderBy(x => x)).Distinct();
    }
    private static HashSet<string>? Fonts_;

    private static ComboBox HeadCombo(ArrowHead value, Action<ArrowHead> changed) =>
        Ui.Combo(new[] { (ArrowHead.None, "None"), (ArrowHead.Filled, "Filled"), (ArrowHead.Open, "Open") }, value, changed);

    private static string KindName(Annotation a) => a switch
    {
        ArrowAnnotation => "Arrow",
        HighlightAnnotation => "Highlighter",
        ShapeAnnotation s => s.Shape == ShapeKind.Ellipse ? "Ellipse" : "Rectangle",
        TextAnnotation t => t.CalloutTarget != null ? "Callout" : "Text",
        StepMarkerAnnotation => "Step",
        RedactionAnnotation => "Blur / pixelate",
        FreehandAnnotation => "Pen",
        SpotlightAnnotation => "Spotlight",
        StampAnnotation => "Stamp",
        MagnifyAnnotation => "Magnify",
        _ => "Annotation",
    };

    // ---------------- image operations ----------------

    private void Rotate(RotateDirection dir)
    {
        _canvas.ReplaceBase("Rotate", b => ImageOps.Rotate(b, dir), d => d.ApplyRotate(dir));
        UpdateStatus();
        if (_fitMode) Fit();
    }

    private void Flip(bool vertical)
    {
        _canvas.ReplaceBase("Flip", b => vertical ? ImageOps.FlipVertical(b) : ImageOps.FlipHorizontal(b), d => { if (vertical) d.ApplyFlipVertical(); else d.ApplyFlipHorizontal(); });
    }

    private void TrimEdges()
    {
        var b = _canvas.Base;
        var trimmed = ImageOps.TrimTransparent(b);
        RectI box;
        if (!ReferenceEquals(trimmed, b)) box = FindTrim(b, transparentOnly: true);
        else box = FindTrim(b, transparentOnly: false);
        if (box.Width == b.Width && box.Height == b.Height) { Notifier.Info("Nothing to trim", "The edges of this image aren't a single solid color."); return; }
        _canvas.ReplaceBase("Trim", img => ImageOps.Crop(img, box), d => d.ApplyCrop(box));
        UpdateStatus();
        Fit();
    }

    /// <summary>Finds the box inside uniform-coloured (or transparent) borders.</summary>
    private static RectI FindTrim(PixelBuffer img, bool transparentOnly)
    {
        var bg = img.GetColor(0, 0);
        bool Same(int x, int y)
        {
            var c = img.GetColor(x, y);
            return transparentOnly ? c.A == 0 : Math.Abs(c.R - bg.R) + Math.Abs(c.G - bg.G) + Math.Abs(c.B - bg.B) + Math.Abs(c.A - bg.A) <= 12;
        }
        bool RowSame(int y) { for (int x = 0; x < img.Width; x++) if (!Same(x, y)) return false; return true; }
        bool ColSame(int x, int t, int b) { for (int y = t; y < b; y++) if (!Same(x, y)) return false; return true; }
        int top = 0, bottom = img.Height;
        while (top < bottom - 1 && RowSame(top)) top++;
        while (bottom - 1 > top && RowSame(bottom - 1)) bottom--;
        int left = 0, right = img.Width;
        while (left < right - 1 && ColSame(left, top, bottom)) left++;
        while (right - 1 > left && ColSame(right - 1, top, bottom)) right--;
        return RectI.FromLTRB(left, top, right, bottom);
    }

    private void ResizeImage()
    {
        var dlg = new ResizeDialog(_canvas.Base.Width, _canvas.Base.Height) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        int w = dlg.NewWidth, h = dlg.NewHeight;
        if (w == _canvas.Base.Width && h == _canvas.Base.Height) return;
        _canvas.ReplaceBase("Resize", b => ImageOps.Resize(b, w, h), d => d.ApplyResize(w, h));
        UpdateStatus();
        Fit();
    }

    private void ApplyEffects()
    {
        _canvas.CommitTextEdit?.Invoke();
        var baseImg = _canvas.Base;
        double f = Math.Min(1, Math.Min(560.0 / baseImg.Width, 440.0 / baseImg.Height));
        int sw = Math.Max(1, (int)Math.Round(baseImg.Width * f)), sh = Math.Max(1, (int)Math.Round(baseImg.Height * f));
        var small = f < 1 ? ImageOps.Resize(baseImg, sw, sh) : baseImg;
        PixelBuffer Preview(EffectOptions o)
        {
            var img = ImageEffects.Apply(small, o.Scaled(f), out int px, out int py);
            var doc = _canvas.Doc.Clone();
            if (f < 1) doc.ApplyResize(sw, sh);
            doc.ApplyOffset(px, py, img.Width, img.Height);
            return AnnotationRenderer.Flatten(img, doc);
        }
        var dlg = new EffectsDialog(AppServices.Settings.Effects, Preview) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Options.IsEmpty) return;
        var opts = dlg.Options;
        AppServices.Settings.Effects = opts.Clone();
        AppServices.SaveSettings(raiseChanged: false);
        int dx = 0, dy = 0;
        _canvas.ReplaceBase("Effects", b => ImageEffects.Apply(b, opts, out dx, out dy), d => d.ApplyOffset(dx, dy, _canvas.Base.Width, _canvas.Base.Height));
        UpdateStatus();
        if (_fitMode) Fit();
    }

    private void AddBorder()
    {
        var dlg = new BorderDialog { Owner = this };
        if (dlg.ShowDialog() != true) return;
        int pad = dlg.Thickness;
        var color = dlg.Color;
        _canvas.ReplaceBase("Border", b => ImageOps.Pad(b, pad, color), d => d.ApplyOffset(pad, pad, _canvas.Base.Width + pad * 2, _canvas.Base.Height + pad * 2));
        UpdateStatus();
        if (_fitMode) Fit();
    }

    private void Combine()
    {
        var dlg = new CombineDialog(_canvas.Flatten(), _item?.Id) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.Result is { } combined)
            Open(new EditorRequest(combined, null, null, new CaptureContext("Combined", null, "Combined image")));
    }

    private void OnDropFile(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        foreach (var f in files.Where(IsImageFile)) OpenFile(f);
    }

    internal static bool IsImageFile(string f) =>
        new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff" }.Contains(Path.GetExtension(f).ToLowerInvariant()) || SnapProjectFile.IsProject(f);

    // ---------------- clipboard ----------------

    private ContextMenu ShareMenu()
    {
        var m = new ContextMenu();
        void Add(string text, string glyph, Action a)
        {
            var i = new MenuItem { Header = text, Icon = Ui.Icon(glyph, 14) };
            i.Click += (_, _) => a();
            m.Items.Add(i);
        }
        Add("Email with Outlook", Ui.Glyph.Mail, EmailImage);
        Add("Send to PowerPoint", Ui.Glyph.Slides, SendToPowerPoint);
        m.Items.Add(new Separator());
        Add("Print…  (Ctrl+P)", Ui.Glyph.Print, PrintImage);
        return m;
    }

    private string ShareTitle() => _item?.Title ?? _ctx?.SourceTitle ?? "SnatchIt capture";

    private async void EmailImage()
    {
        EndTextEdit(true);
        var flat = _canvas.Flatten();
        Flash("Opening email…");
        var result = await ShareTargets.EmailAsync(PngCodec.Encode(flat), flat.Width, ShareTitle());
        if (result == ShareTargets.EmailResult.PasteIntoNewEmail)
        {
            ClipboardHelper.SetImage(flat.ToBitmapSource(), flat);
            Notifier.Info("Capture copied", "Press Ctrl+V in the new email to paste it.");
        }
        else if (result == ShareTargets.EmailResult.NoMailApp)
        {
            ClipboardHelper.SetImage(flat.ToBitmapSource(), flat);
            Ui.Ask(this, "No email app found", "SnatchIt couldn't find Outlook or another email app it can open. The image is on the clipboard: paste it into your email.", MessageBoxButton.OK);
        }
    }

    private async void SendToPowerPoint()
    {
        EndTextEdit(true);
        var flat = _canvas.Flatten();
        Flash("Sending to PowerPoint…");
        var problem = await ShareTargets.PowerPointAsync(PngCodec.Encode(flat), flat.Width, flat.Height, ShareTitle());
        if (problem != null) Ui.Ask(this, "Send to PowerPoint", problem, MessageBoxButton.OK);
    }

    private void PrintImage()
    {
        EndTextEdit(true);
        try { ShareTargets.Print(_canvas.Flatten().ToBitmapSource(), ShareTitle()); }
        catch (Exception ex)
        {
            Log.Error("Print", ex);
            Ui.Ask(this, "Print", "The capture didn't print: " + ex.Message, MessageBoxButton.OK);
        }
    }

    private void CopyImage()
    {
        EndTextEdit(true);
        var flat = _canvas.Flatten();
        ClipboardHelper.SetImage(flat.ToBitmapSource(), flat);
        Flash("Copied");
    }

    private const string AnnotationClipboardFormat = "SnatchIt.Annotation";

    private void CopyAnnotation()
    {
        if (_canvas.Selected == null) return;
        try { Clipboard.SetData(AnnotationClipboardFormat, System.Text.Json.JsonSerializer.Serialize(_canvas.Selected, AnnotationJson.Options)); }
        catch (Exception ex) { Log.Error("Copy annotation", ex); Flash("Couldn't copy the annotation."); }
    }

    private void Paste()
    {
        try
        {
            if (Clipboard.ContainsData(AnnotationClipboardFormat) && Clipboard.GetData(AnnotationClipboardFormat) is string json
                && System.Text.Json.JsonSerializer.Deserialize<Annotation>(json, AnnotationJson.Options) is { } a)
            {
                var copy = a.CloneWithNewId();
                copy.Translate(16, 16);
                _canvas.ModifyDocument("Paste", d => d.Items.Add(copy));
                _canvas.Select(copy);
                return;
            }
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } img)
                Open(new EditorRequest(img.ToPixelBuffer(), null, null, new CaptureContext("Clipboard", null, "Pasted image")));
        }
        catch (Exception ex) { Log.Error("Paste", ex); Flash("Couldn't paste from the clipboard."); }
    }

    // ---------------- OCR ----------------

    private async Task ShowOcrAsync()
    {
        EndTextEdit(true);
        if (_eyedropper != null) BuildProperties();
        if (_ocrPanel != null) { CloseOcr(); return; }
        if (!OcrService.IsAvailable)
        {
            Ui.Error(this, "Text recognition isn't available", "Windows has no OCR language installed. Add a language with its \"Optical character recognition\" feature in Settings › Time & language › Language & region, then try again.");
            return;
        }
        var text = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsReadOnly = false, MinHeight = 200, FontSize = 13 };
        var status = Ui.Label("Reading text…", true, 12);
        var panel = new DockPanel { Margin = new Thickness(16, 12, 16, 16) };
        var head = new DockPanel();
        head.Children.Add(Ui.IconButton(Ui.Glyph.Close, "Close", CloseOcr).Also(b => DockPanel.SetDock(b, Dock.Right)));
        head.Children.Add(Ui.Label("Text in image", size: Studio.Heading, weight: FontWeights.SemiBold));
        DockPanel.SetDock(head, Dock.Top);
        panel.Children.Add(head);
        DockPanel.SetDock(status, Dock.Top);
        status.Margin = new Thickness(0, 4, 0, 8);
        panel.Children.Add(status);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        actions.Children.Add(Ui.Button("Copy all", () => ClipboardHelper.SetText(text.Text), primary: true).Also(b => b.Margin = new Thickness(0)));
        actions.Children.Add(Ui.Button("Copy selection", () => { if (text.SelectionLength > 0) ClipboardHelper.SetText(text.SelectedText); }));
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Add(actions);
        panel.Children.Add(text);
        _ocrPanel = new Border { Child = panel };
        _rightPane.Child = _ocrPanel;
        try
        {
            var panelNow = _ocrPanel;
            var result = await OcrService.RecognizeAsync(_canvas.Flatten());
            if (_ocrPanel != panelNow) return;
            text.Text = result.Text;
            status.Text = result.Lines.Count == 0 ? "No text found." : $"{result.Lines.Count} line{(result.Lines.Count == 1 ? "" : "s")} found{(result.Language is { } l ? $" ({l})" : "")}. You can edit before copying.";
        }
        catch (Exception ex)
        {
            Log.Error("OCR in editor", ex);
            status.Text = "Text recognition failed: " + ex.Message;
        }
    }

    private void CloseOcr() => CloseOcr(rebuild: true);

    private void CloseOcr(bool rebuild)
    {
        if (_ocrPanel == null) return;
        _ocrPanel = null;
        _rightPane.Child = new ScrollViewer { Content = _props, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        if (rebuild) BuildProperties();
    }

    // ---------------- saving ----------------

    /// <summary>Saves the flattened image to the library (overwriting this capture) and keeps an editable project beside it.</summary>
    public bool Save()
    {
        EndTextEdit(true);
        if (_embedded != null)
        {
            try
            {
                _embedded.Saved(_canvas.Base, _canvas.Doc.Clone(), _canvas.Flatten());
                _canvas.IsDirty = false;
                UpdateTitle();
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Saving a step image", ex);
                Ui.Error(this, "Couldn't update the step", ex.Message);
                return false;
            }
        }
        try
        {
            KeepOriginal();
            var flat = _canvas.Flatten();
            var bitmap = flat.ToBitmapSource();
            if (_item == null || !File.Exists(_item.FilePath))
            {
                _item = CaptureService.SaveNewImage(flat, bitmap, _ctx ?? new CaptureContext("Editor", null, _item?.Title));
            }
            else
            {
                var fmt = Path.GetExtension(_item.FilePath).ToLowerInvariant() switch { ".jpg" or ".jpeg" => ImageFileFormat.Jpeg, ".bmp" => ImageFileFormat.Bmp, _ => ImageFileFormat.Png };
                if (fmt == ImageFileFormat.Png) AtomicWrite(_item.FilePath, PngCodec.Encode(flat, System.IO.Compression.CompressionLevel.Fastest));
                else Bitmaps.Save(bitmap, _item.FilePath, fmt, AppServices.Settings.JpegQuality);
                _item.Width = flat.Width;
                _item.Height = flat.Height;
                _item.FileSize = new FileInfo(_item.FilePath).Length;
                _item.ModifiedUtc = DateTime.UtcNow;
                _item.ThumbnailPath = AppServices.ThumbnailPathFor(_item.FilePath);
                // A thumbnail can be redrawn any time, so it never gets in the way of saving your work.
                try { Bitmaps.SaveThumbnail(bitmap, _item.ThumbnailPath); } catch (Exception ex) { Log.Error("Updating the thumbnail", ex); }
                if (AppServices.Settings.Capture.AutoOcr) CaptureService.QueueOcr(_item.Id, flat);
            }

            // Keep the editable layers so annotations stay movable next time.
            if (_canvas.Doc.Items.Count > 0)
            {
                _projectPath ??= _item.ProjectPath ?? Path.Combine(AppServices.ProjectFolder(), $"{_item.Id}-{Guid.NewGuid():N}.snatchit");
                SnapProjectFile.Save(_projectPath, PngCodec.Encode(_canvas.Base, System.IO.Compression.CompressionLevel.Fastest), _canvas.Doc,
                    new SnapProjectFile.Meta(1, _item.CreatedUtc, _item.SourceApp, _item.SourceTitle));
                _item.ProjectPath = _projectPath;
            }
            else if (_item.ProjectPath != null)
            {
                // Everything was flattened away; the project is no longer needed.
                try { File.Delete(_item.ProjectPath); }
                catch (Exception ex)
                {
                    Log.Error("Removing the old editable project", ex);
                    Ui.Error(this, "The old project is still on disk",
                        "SnatchIt saved the image but couldn't remove the old editable project. It may still contain the original image.\n\n" + _item.ProjectPath);
                }
                _item.ProjectPath = null;
                _projectPath = null;
            }
            AppServices.Library.Update(_item);
            _canvas.IsDirty = false;
            UpdateTitle();
            _tray?.SetCurrent(_item.Id);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Saving from editor", ex);
            Ui.Error(this, "Couldn't save", ex.Message);
            return false;
        }
    }

    private string? OriginalPath => _item == null ? null : AppServices.OriginalPathFor(_item.FilePath);

    /// <summary>Cropping, resizing and so on change the picture itself, so the first time that's saved the untouched capture is set aside.</summary>
    private void KeepOriginal()
    {
        if (OriginalPath is not { } path || ReferenceEquals(_canvas.Base, _s.LoadedBase) || File.Exists(path)) return;
        AtomicWrite(path, PngCodec.Encode(_s.LoadedBase, System.IO.Compression.CompressionLevel.Fastest));
    }

    private void RestoreOriginal(string path)
    {
        var original = PngCodec.Decode(File.ReadAllBytes(path));
        _canvas.ReplaceBase("Restore original", _ => original, d => d.Items.Clear());
        UpdateStatus();
        Fit();
    }

    private void OpenNeighbour(int direction)
    {
        var images = AppServices.Library.Search(new SearchQuery { Kinds = { CaptureKind.Image } }, LibrarySort.Newest, 60);
        int i = images.FindIndex(x => x.Id == _item?.Id) + direction;
        if (i >= 0 && i < images.Count) Open(new EditorRequest(null, images[i], null, null));
    }

    private static void AtomicWrite(string path, byte[] data)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, path, overwrite: true);
    }

    private void SaveAs()
    {
        EndTextEdit(true);
        var dlg = new SaveFileDialog
        {
            FileName = SafeName(),
            Filter = "PNG image (*.png)|*.png|JPEG image (*.jpg)|*.jpg|Bitmap (*.bmp)|*.bmp|SnatchIt project, keeps annotations editable (*.snatchit)|*.snatchit",
            InitialDirectory = AppServices.Settings.StorageDirectory,
            AddExtension = true,
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
            if (ext == ".snatchit")
            {
                SnapProjectFile.Save(dlg.FileName, PngCodec.Encode(_canvas.Base), _canvas.Doc, new SnapProjectFile.Meta(1, DateTime.UtcNow, _item?.SourceApp, _item?.SourceTitle));
                return;
            }
            var flat = _canvas.Flatten();
            if (ext == ".png") File.WriteAllBytes(dlg.FileName, PngCodec.Encode(flat));
            else Bitmaps.Save(flat.ToBitmapSource(), dlg.FileName, ext == ".bmp" ? ImageFileFormat.Bmp : ImageFileFormat.Jpeg, AppServices.Settings.JpegQuality);
        }
        catch (Exception ex)
        {
            Log.Error("Save as", ex);
            Ui.Error(this, "Couldn't save the file", ex.Message);
        }
    }

    private void ShowInFolder()
    {
        if (_item != null && File.Exists(_item.FilePath)) AppServices.OpenInExplorer(_item.FilePath);
        else if (Save() && _item != null) AppServices.OpenInExplorer(_item.FilePath);
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_embedded == null)
        {
            if (!LeaveVideo() || !KeepCurrent()) e.Cancel = true;
            return;
        }
        EndTextEdit(true);
        if (!_canvas.IsDirty) return;
        var r = Ui.Ask(this, "Save your changes?", "Your annotations haven't been applied to the step yet.", MessageBoxButton.YesNoCancel, "Save", "Don't save");
        if (r == MessageBoxResult.Cancel) e.Cancel = true;
        else if (r == MessageBoxResult.Yes && !Save()) e.Cancel = true;
    }
}
