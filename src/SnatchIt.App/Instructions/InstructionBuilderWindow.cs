using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SnatchIt.App.Capture;
using SnatchIt.App.Editor;
using SnatchIt.App.Library;
using SnatchIt.App.Shell;
using SnatchIt.Core.Annotations;
using SnatchIt.Core.Docs;
using SnatchIt.Core.Imaging;
using SnatchIt.Core.Library;
using SnatchIt.Core.Settings;
using TextBlock = System.Windows.Controls.TextBlock;

namespace SnatchIt.App.Instructions;

/// <summary>
/// Edits a step-by-step procedure: reorder steps, write titles and descriptions, add notes, annotate
/// screenshots in the editor, pick a template and export to PDF, Word, HTML or Markdown.
/// </summary>
internal sealed class InstructionBuilderWindow : ThemedWindow
{
    private static readonly List<InstructionBuilderWindow> OpenWindows = new();

    private InstructionDocument _doc;
    private string? _path;
    private bool _dirty;
    private readonly ObservableCollection<object> _rows = new();
    private readonly ListBox _list;
    private readonly ContentControl _detail = new();
    private readonly ComboBox _templateCombo = new() { MinWidth = 220, Margin = new Thickness(4, 0, 0, 0) };
    private readonly TextBlock _status = Ui.Label("", secondary: true, size: 12);
    private readonly Button _undoDelete;
    private (InstructionStep Step, int Index)? _lastDeleted;
    private Point? _dragStart;
    private static readonly object DocumentRow = new();

    public InstructionDocument Document => _doc;
    public bool IsBusyRecording { get; set; }

    public static InstructionBuilderWindow ShowNew(InstructionDocument? doc = null)
    {
        doc ??= InstructionController.NewDocument();
        var w = new InstructionBuilderWindow(doc, null);
        w.Show();
        return w;
    }

    public static void OpenFile(string path)
    {
        var existing = OpenWindows.FirstOrDefault(w => string.Equals(w._path, path, StringComparison.OrdinalIgnoreCase));
        if (existing != null) { existing.Activate(); return; }
        try
        {
            var doc = InstructionFile.Load(path);
            new InstructionBuilderWindow(doc, path).Show();
        }
        catch (Exception ex)
        {
            Log.Error("Opening " + path, ex);
            Ui.Error(null, "Can't open these instructions", ex.Message);
        }
    }

    public static InstructionBuilderWindow? MostRecent => OpenWindows.LastOrDefault();

    private InstructionBuilderWindow(InstructionDocument doc, string? path)
    {
        _doc = doc;
        _path = path;
        OpenWindows.Add(this);
        Width = 1240; Height = 820; MinWidth = 900; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var root = new DockPanel();

        // Command bar
        var bar = new DockPanel { Margin = new Thickness(12, 10, 12, 6), LastChildFill = false };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(Ui.IconButton(Ui.Glyph.Add, "New procedure (Ctrl+N)", () => ShowNew(), "New"));
        left.Children.Add(Ui.IconButton(Ui.Glyph.Folder, "Open (Ctrl+O)", OpenDialog, "Open"));
        left.Children.Add(Ui.IconButton(Ui.Glyph.Save, "Save (Ctrl+S)", () => Save(), "Save"));
        left.Children.Add(Ui.VSeparator());
        left.Children.Add(Ui.IconButton(Ui.Glyph.Record, "Record more steps by clicking through the task", () => InstructionController.RecordInto(this), "Record steps"));
        var addBtn = Ui.IconButton(Ui.Glyph.Camera, "Add a step from a screenshot, an image file or the clipboard", () => { }, "Add step");
        addBtn.Click += (_, _) => ShowAddMenu(addBtn);
        left.Children.Add(addBtn);
        bar.Children.Add(left);

        var right = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(right, Dock.Right);
        right.Children.Add(Ui.Label("Template", secondary: true, size: 12));
        right.Children.Add(_templateCombo);
        right.Children.Add(Ui.IconButton(Ui.Glyph.Settings, "Edit templates", () => EditTemplates()));
        var export = Ui.Button("Export", () => { }, primary: true, glyph: Ui.Glyph.Export);
        export.Margin = new Thickness(8, 0, 0, 0);
        export.Click += (_, _) => ShowExportMenu(export);
        right.Children.Add(export);
        bar.Children.Add(right);
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);

        // Status bar
        var statusBar = new DockPanel { Margin = new Thickness(14, 4, 14, 8) };
        _undoDelete = Ui.Button("Undo delete", UndoDelete);
        _undoDelete.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_undoDelete, Dock.Right);
        statusBar.Children.Add(_undoDelete);
        statusBar.Children.Add(_status);
        DockPanel.SetDock(statusBar, Dock.Bottom);
        root.Children.Add(statusBar);

        // Body: step list + detail
        var body = new Grid { Margin = new Thickness(12, 0, 12, 0) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var listPanel = new DockPanel();
        var listButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        listButtons.Children.Add(Ui.IconButton(Ui.Glyph.Up, "Move up (Alt+Up)", () => MoveSelected(-1)));
        listButtons.Children.Add(Ui.IconButton(Ui.Glyph.Down, "Move down (Alt+Down)", () => MoveSelected(1)));
        listButtons.Children.Add(Ui.IconButton(Ui.Glyph.Duplicate, "Duplicate step", DuplicateSelected));
        listButtons.Children.Add(Ui.IconButton(Ui.Glyph.Delete, "Delete step (Del)", DeleteSelected));
        DockPanel.SetDock(listButtons, Dock.Bottom);
        listPanel.Children.Add(listButtons);
        _list = new ListBox
        {
            ItemsSource = _rows,
            ItemContainerStyle = (Style)FindResource("SD.NavItem"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            AllowDrop = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetScrollUnit(_list, ScrollUnit.Pixel);
        _list.ItemTemplateSelector = new RowTemplateSelector(this);
        _list.SelectionChanged += (_, _) => ShowDetail();
        _list.PreviewMouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(_list);
        _list.PreviewMouseMove += OnListMouseMove;
        _list.Drop += OnListDrop;
        _list.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(typeof(InstructionStep)) || e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete) { DeleteSelected(); e.Handled = true; }
        };
        listPanel.Children.Add(_list);
        body.Children.Add(listPanel);

        var detailScroll = new ScrollViewer { Content = _detail, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(20, 0, 8, 0) };
        Grid.SetColumn(detailScroll, 1);
        body.Children.Add(detailScroll);
        root.Children.Add(body);
        Content = root;

        LoadTemplates();
        _templateCombo.SelectionChanged += (_, _) =>
        {
            if (_templateCombo.SelectedItem is ComboBoxItem { Tag: DocumentTemplate t } && t.Id != _doc.TemplateId) { _doc.TemplateId = t.Id; MarkDirty(); RefreshRows(); }
        };

        RebuildRows();
        _list.SelectedIndex = _doc.Steps.Count > 0 ? 1 : 0;
        UpdateTitle();
        PreviewKeyDown += OnKey;
        Closing += OnClosing;
        Closed += (_, _) => OpenWindows.Remove(this);
    }

    // ---------------- rows ----------------

    private void RebuildRows()
    {
        var sel = _list.SelectedItem;
        _rows.Clear();
        _rows.Add(DocumentRow);
        foreach (var s in _doc.Steps) _rows.Add(s);
        if (sel != null && _rows.Contains(sel)) _list.SelectedItem = sel;
        UpdateStatus();
    }

    /// <summary>Re-renders the list items in place (numbers and titles), keeping the selection.</summary>
    private void RefreshRows()
    {
        var sel = _list.SelectedItem;
        _list.Items.Refresh();
        _list.SelectedItem = sel;
        UpdateStatus();
    }

    private DocumentTemplate CurrentTemplate => AppServices.Templates.Get(_doc.TemplateId);

    private sealed class RowTemplateSelector(InstructionBuilderWindow owner) : DataTemplateSelector
    {
        public override DataTemplate SelectTemplate(object item, DependencyObject container)
        {
            // A template factory can't hold a built element (WPF refuses), so bind to one built when the row is shown.
            var f = new FrameworkElementFactory(typeof(ContentPresenter));
            f.SetBinding(ContentPresenter.ContentProperty, new Binding { Converter = new RowConverter(owner) });
            return new DataTemplate { VisualTree = f };
        }
    }

    private sealed class RowConverter(InstructionBuilderWindow owner) : IValueConverter
    {
        public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is InstructionStep || ReferenceEquals(value, DocumentRow) ? owner.BuildRow(value) : null;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    private UIElement BuildRow(object item)
    {
        if (ReferenceEquals(item, DocumentRow))
        {
            var p = new StackPanel { Margin = new Thickness(4, 6, 4, 6) };
            p.Children.Add(Ui.Label(string.IsNullOrWhiteSpace(_doc.Title) ? "Untitled procedure" : _doc.Title, size: 14, weight: FontWeights.SemiBold));
            p.Children.Add(Ui.Label("Title, purpose, scope and other details", secondary: true, size: 12));
            return p;
        }
        var s = (InstructionStep)item;
        int n = _doc.Steps.IndexOf(s) + 1;
        var g = new Grid { Margin = new Thickness(2, 4, 2, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var num = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        num.SetResourceReference(Border.BackgroundProperty, "SD.Accent");
        num.Child = new TextBlock { Text = n.ToString(), Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(num);
        var img = s.ExportImage ?? s.BasePng;
        if (img != null)
        {
            var thumb = new Border { CornerRadius = new CornerRadius(4), ClipToBounds = true, Height = 56, Margin = new Thickness(0, 0, 8, 0), Opacity = s.IncludeImage ? 1 : 0.4 };
            thumb.Child = new Image { Source = Decode(img, 192), Stretch = Stretch.UniformToFill };
            Grid.SetColumn(thumb, 1);
            g.Children.Add(thumb);
        }
        var text = new StackPanel();
        text.Children.Add(Ui.Label(string.IsNullOrWhiteSpace(s.Title) ? StepTextGenerator.Title(s) : s.Title, size: 13).Also(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.MaxHeight = 38; }));
        if (s.CalloutKind != StepCalloutKind.None) text.Children.Add(Ui.Label(s.CalloutKind.ToString(), secondary: true, size: 11));
        Grid.SetColumn(text, 2);
        g.Children.Add(text);
        return g;
    }

    private static BitmapSource Decode(byte[] png, int width)
    {
        var b = new BitmapImage();
        b.BeginInit();
        b.CacheOption = BitmapCacheOption.OnLoad;
        b.DecodePixelWidth = width;
        b.StreamSource = new MemoryStream(png);
        b.EndInit();
        b.Freeze();
        return b;
    }

    // ---------------- detail panes ----------------

    private void ShowDetail()
    {
        if (_suppressDetail) return;
        if (_list.SelectedItem is InstructionStep s) _detail.Content = Ui.Column(BuildStepEditor(s), 900);
        else if (ReferenceEquals(_list.SelectedItem, DocumentRow)) _detail.Content = Ui.Column(BuildDocumentEditor(), 760);
        else _detail.Content = null;
    }

    private TextBox Field(string text, Action<string> changed, bool multiline = false, string? hint = null)
    {
        var t = Ui.TextBox(text, v => { changed(v); MarkDirty(); }, hint);
        if (multiline)
        {
            t.AcceptsReturn = true;
            t.TextWrapping = TextWrapping.Wrap;
            t.MinHeight = 72;
            t.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        return t;
    }

    private UIElement BuildStepEditor(InstructionStep s)
    {
        int n = _doc.Steps.IndexOf(s) + 1;
        var p = new StackPanel { Margin = new Thickness(0, 4, 0, 24) };
        p.Children.Add(Ui.Header(CurrentTemplate.FormatStepHeading(n, "").Trim() is { Length: > 0 } h ? h : "Step " + n));

        var title = Field(s.Title, v => { s.Title = v; RefreshRowsSoon(); }, hint: StepTextGenerator.Title(s));
        p.Children.Add(Ui.Labeled("Title", title));
        p.Children.Add(Ui.Labeled("What to do", Field(s.Description, v => s.Description = v, multiline: true, hint: "Describe the step. Use **bold** for buttons, menus and fields.")));

        var calloutText = Field(s.CalloutText, v => s.CalloutText = v, multiline: true, hint: "Text of the note");
        calloutText.Visibility = s.CalloutKind == StepCalloutKind.None ? Visibility.Collapsed : Visibility.Visible;
        p.Children.Add(Ui.Labeled("Note", Ui.Combo(new[]
        {
            (StepCalloutKind.None, "No note"), (StepCalloutKind.Note, "Note"), (StepCalloutKind.Tip, "Tip"), (StepCalloutKind.Warning, "Warning"),
        }, s.CalloutKind, k =>
        {
            s.CalloutKind = k;
            calloutText.Visibility = k == StepCalloutKind.None ? Visibility.Collapsed : Visibility.Visible;
            MarkDirty();
            RefreshRows();
        })));
        p.Children.Add(calloutText);

        p.Children.Add(Ui.Check("Include the screenshot", s.IncludeImage, on => { s.IncludeImage = on; MarkDirty(); RefreshRows(); }));

        var png = s.RenderedPng ?? s.BasePng;
        if (png != null)
        {
            var img = new Image { Source = Decode(png, 1400), Stretch = Stretch.Uniform, MaxHeight = 520, HorizontalAlignment = HorizontalAlignment.Left, Cursor = Cursors.Hand, ToolTip = "Double-click to annotate" };
            img.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) Annotate(s); };
            var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(4), Margin = new Thickness(0, 8, 0, 0), Child = img, HorizontalAlignment = HorizontalAlignment.Left };
            frame.SetResourceReference(Border.BorderBrushProperty, "SD.Stroke");
            p.Children.Add(frame);
        }
        var imgButtons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        if (s.BasePng != null) imgButtons.Children.Add(Ui.Button("Annotate…", () => Annotate(s), glyph: Ui.Glyph.Pen));
        imgButtons.Children.Add(Ui.Button(s.BasePng == null ? "Add screenshot…" : "Retake…", () => _ = ReplaceWithCaptureAsync(s), glyph: Ui.Glyph.Camera));
        imgButtons.Children.Add(Ui.Button("From file…", () => ReplaceFromFile(s), glyph: Ui.Glyph.Image));
        if (s.Annotations.Items.Count > 0)
            imgButtons.Children.Add(Ui.Button("Remove annotations", () =>
            {
                s.Annotations.Items.Clear();
                s.RenderedPng = null;
                MarkDirty();
                RefreshRows();
                ShowDetail();
            }));
        p.Children.Add(imgButtons);

        var ctx = string.Join(" — ", new[] { s.ApplicationName is { } a ? StepTextGenerator.FriendlyApp(a) : null, s.WindowTitle }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (ctx.Length > 0) p.Children.Add(Ui.Label("Captured in " + ctx + (s.ElementName != null ? " · clicked \u201C" + s.ElementName + "\u201D" : ""), secondary: true, size: 12).Also(t => t.Margin = new Thickness(0, 10, 0, 0)));
        return p;
    }

    private System.Windows.Threading.DispatcherTimer? _refreshTimer;
    private void RefreshRowsSoon()
    {
        _refreshTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(400), System.Windows.Threading.DispatcherPriority.Background, (_, _) => { _refreshTimer!.Stop(); RefreshRowKeepFocus(); }, Dispatcher);
        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    /// <summary>Refreshing the list re-selects the item and would rebuild the detail pane; keep typing focus where it is.</summary>
    private void RefreshRowKeepFocus()
    {
        var focused = Keyboard.FocusedElement as TextBox;
        int caret = focused?.CaretIndex ?? 0;
        _suppressDetail = true;
        try { RefreshRows(); } finally { _suppressDetail = false; }
        if (focused != null) { focused.Focus(); focused.CaretIndex = caret; }
    }

    private bool _suppressDetail;

    private UIElement BuildDocumentEditor()
    {
        var p = new StackPanel { Margin = new Thickness(0, 4, 0, 24) };
        p.Children.Add(Ui.Header("Document"));
        p.Children.Add(Ui.Labeled("Title", Field(_doc.Title, v => { _doc.Title = v; UpdateTitle(); RefreshRowsSoon(); })));
        p.Children.Add(Ui.Labeled("Subtitle", Field(_doc.Subtitle, v => _doc.Subtitle = v)));
        var grid = new UniformGrid { Columns = 2 };
        grid.Children.Add(Ui.Labeled("Document ID", Field(_doc.DocumentId, v => _doc.DocumentId = v, hint: "e.g. SOP-IT-014")).Also(e => ((FrameworkElement)e).Margin = new Thickness(0, 0, 8, 0)));
        grid.Children.Add(Ui.Labeled("Version", Field(_doc.Version, v => _doc.Version = v)));
        grid.Children.Add(Ui.Labeled("Author", Field(_doc.Author, v => _doc.Author = v)).Also(e => ((FrameworkElement)e).Margin = new Thickness(0, 0, 8, 0)));
        grid.Children.Add(Ui.Labeled("Company", Field(_doc.Company, v => _doc.Company = v)));
        p.Children.Add(grid);
        p.Children.Add(Ui.Labeled("Audience", Field(_doc.Audience, v => _doc.Audience = v, hint: "Who should follow this procedure")));
        var t = CurrentTemplate;
        p.Children.Add(Ui.Labeled(t.PurposeHeading, Field(_doc.Purpose, v => _doc.Purpose = v, multiline: true)));
        p.Children.Add(Ui.Labeled(t.ScopeHeading, Field(_doc.Scope, v => _doc.Scope = v, multiline: true)));
        p.Children.Add(Ui.Labeled(t.PrerequisitesHeading + " (one per line)", Field(string.Join("\n", _doc.Prerequisites), v =>
            _doc.Prerequisites = v.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList(), multiline: true)));
        p.Children.Add(Ui.Labeled("Introduction", Field(_doc.Introduction, v => _doc.Introduction = v, multiline: true, hint: "Shown before the steps")));
        p.Children.Add(Ui.Labeled("Closing notes", Field(_doc.Conclusion, v => _doc.Conclusion = v, multiline: true, hint: "Shown after the last step")));

        p.Children.Add(Ui.Divider());
        p.Children.Add(Ui.Header(t.RevisionHeading));
        var revs = new StackPanel();
        void BuildRevs()
        {
            revs.Children.Clear();
            foreach (var r in _doc.Revisions.ToList())
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var cells = new UIElement[]
                {
                    Field(r.Version, v => r.Version = v),
                    new DatePicker { SelectedDate = r.Date }.Also(d => d.SelectedDateChanged += (_, _) => { r.Date = d.SelectedDate ?? DateTime.Today; MarkDirty(); }),
                    Field(r.Author, v => r.Author = v, hint: "Author"),
                    Field(r.Changes, v => r.Changes = v, hint: "Changes"),
                    Ui.IconButton(Ui.Glyph.Delete, "Remove", () => { _doc.Revisions.Remove(r); MarkDirty(); BuildRevs(); }),
                };
                for (int i = 0; i < cells.Length; i++)
                {
                    Grid.SetColumn(cells[i], i);
                    if (cells[i] is FrameworkElement fe && i < 4) fe.Margin = new Thickness(0, 0, 6, 0);
                    row.Children.Add(cells[i]);
                }
                revs.Children.Add(row);
            }
        }
        BuildRevs();
        p.Children.Add(revs);
        p.Children.Add(Ui.Button("Add revision", () =>
        {
            _doc.Revisions.Add(new RevisionEntry { Version = _doc.Version, Date = DateTime.Today, Author = _doc.Author, Changes = _doc.Revisions.Count == 0 ? "Initial version" : "" });
            MarkDirty();
            BuildRevs();
        }, glyph: Ui.Glyph.Add).Also(b => b.HorizontalAlignment = HorizontalAlignment.Left));
        return p;
    }

    // ---------------- step operations ----------------

    private InstructionStep? SelectedStep => _list.SelectedItem as InstructionStep;

    private void MoveSelected(int delta)
    {
        if (SelectedStep is not { } s) return;
        int i = _doc.Steps.IndexOf(s), to = Math.Clamp(i + delta, 0, _doc.Steps.Count - 1);
        if (i == to) return;
        _doc.MoveStep(i, to);
        _rows.Move(i + 1, to + 1);
        _list.SelectedItem = s;
        _list.ScrollIntoView(s);
        RefreshRows();
        MarkDirty();
    }

    private void DuplicateSelected()
    {
        if (SelectedStep is not { } s) return;
        var c = new InstructionStep
        {
            Title = s.Title, Description = s.Description, CalloutKind = s.CalloutKind, CalloutText = s.CalloutText, IncludeImage = s.IncludeImage,
            ClickPoint = s.ClickPoint, ApplicationName = s.ApplicationName, WindowTitle = s.WindowTitle, ElementName = s.ElementName,
            Annotations = s.Annotations.Clone(), BasePng = s.BasePng, RenderedPng = s.RenderedPng,
        };
        int i = _doc.Steps.IndexOf(s) + 1;
        _doc.Steps.Insert(i, c);
        _rows.Insert(i + 1, c);
        _list.SelectedItem = c;
        RefreshRows();
        MarkDirty();
    }

    private void DeleteSelected()
    {
        if (SelectedStep is not { } s) return;
        int i = _doc.Steps.IndexOf(s);
        _doc.Steps.RemoveAt(i);
        _rows.Remove(s);
        _lastDeleted = (s, i);
        _undoDelete.Visibility = Visibility.Visible;
        _list.SelectedIndex = Math.Min(i + 1, _rows.Count - 1);
        RefreshRows();
        MarkDirty();
        _status.Text = $"Step {i + 1} deleted.";
    }

    private void UndoDelete()
    {
        if (_lastDeleted is not { } d) return;
        int i = Math.Min(d.Index, _doc.Steps.Count);
        _doc.Steps.Insert(i, d.Step);
        _rows.Insert(i + 1, d.Step);
        _list.SelectedItem = d.Step;
        _lastDeleted = null;
        _undoDelete.Visibility = Visibility.Collapsed;
        RefreshRows();
        MarkDirty();
    }

    /// <summary>Adds steps captured by the recorder (or anywhere else) and selects the first new one.</summary>
    public void StepsAdded(int firstNewIndex)
    {
        RebuildRows();
        if (firstNewIndex < _doc.Steps.Count)
        {
            _list.SelectedItem = _doc.Steps[firstNewIndex];
            _list.ScrollIntoView(_list.SelectedItem);
        }
        MarkDirty();
    }

    private void InsertStep(InstructionStep step)
    {
        int at = SelectedStep is { } s ? _doc.Steps.IndexOf(s) + 1 : _doc.Steps.Count;
        _doc.Steps.Insert(at, step);
        StepsAdded(at);
    }

    /// <summary>Adds a captured image as a step after the selected one.</summary>
    public void AddImageStep(PixelBuffer img, string title, string? app, string? window)
    {
        var step = StepFromImage(img, title);
        step.ApplicationName = app;
        step.WindowTitle = window;
        InsertStep(step);
    }

    private static InstructionStep StepFromImage(PixelBuffer img, string title) => new()
    {
        Title = title,
        BasePng = PngCodec.Encode(img, System.IO.Compression.CompressionLevel.Fastest),
        Annotations = new AnnotationDocument(img.Width, img.Height),
    };

    private void ShowAddMenu(FrameworkElement anchor)
    {
        var m = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        m.Items.Add(MenuItem("Capture a region or window…", () => _ = AddFromCaptureAsync()));
        m.Items.Add(MenuItem("From an image file…", AddFromFile));
        var paste = MenuItem("Paste image from the clipboard", AddFromClipboard);
        paste.IsEnabled = Clipboard.ContainsImage();
        m.Items.Add(paste);
        m.Items.Add(new Separator());
        m.Items.Add(MenuItem("Text-only step", () => InsertStep(new InstructionStep { Title = "New step", IncludeImage = false })));
        m.IsOpen = true;
    }

    private static MenuItem MenuItem(string header, Action a)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) => a();
        return mi;
    }

    private async Task<PixelBuffer?> CaptureRegionAsync()
    {
        var state = WindowState;
        WindowState = WindowState.Minimized;
        try
        {
            await Task.Delay(250);
            var r = await RegionSelector.SelectAsync(SelectionPurpose.Image);
            return r?.Crop();
        }
        finally
        {
            WindowState = state == WindowState.Minimized ? WindowState.Normal : state;
            Activate();
        }
    }

    private async Task AddFromCaptureAsync()
    {
        var img = await CaptureRegionAsync();
        if (img != null) InsertStep(StepFromImage(img, "New step"));
    }

    private void AddFromFile()
    {
        var dlg = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*", Multiselect = true };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var f in dlg.FileNames)
        {
            try { InsertStep(StepFromImage(Bitmaps.LoadFile(f).ToPixelBuffer(), Path.GetFileNameWithoutExtension(f))); }
            catch (Exception ex) { Ui.Error(this, "Can't add " + Path.GetFileName(f), ex.Message); }
        }
    }

    private void AddFromClipboard()
    {
        try
        {
            var bmp = Clipboard.GetImage();
            if (bmp != null) InsertStep(StepFromImage(bmp.ToPixelBuffer(), "New step"));
        }
        catch (Exception ex) { Ui.Error(this, "Can't paste the image", ex.Message); }
    }

    private async Task ReplaceWithCaptureAsync(InstructionStep s)
    {
        var img = await CaptureRegionAsync();
        if (img == null) return;
        SetImage(s, img);
    }

    private void ReplaceFromFile(InstructionStep s)
    {
        var dlg = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        try { SetImage(s, Bitmaps.LoadFile(dlg.FileName).ToPixelBuffer()); }
        catch (Exception ex) { Ui.Error(this, "Can't use this image", ex.Message); }
    }

    private void SetImage(InstructionStep s, PixelBuffer img)
    {
        s.BasePng = PngCodec.Encode(img, System.IO.Compression.CompressionLevel.Fastest);
        s.Annotations = new AnnotationDocument(img.Width, img.Height);
        s.RenderedPng = null;
        s.ClickPoint = null;
        s.IncludeImage = true;
        MarkDirty();
        RefreshRows();
        ShowDetail();
    }

    private void Annotate(InstructionStep s)
    {
        if (s.BasePng == null) return;
        int n = _doc.Steps.IndexOf(s) + 1;
        EditorWindow.OpenEmbedded(new EmbeddedEditRequest(PngCodec.Decode(s.BasePng), s.Annotations, $"Step {n} — {_doc.Title}", (basePx, doc, flat) =>
        {
            s.BasePng = PngCodec.Encode(basePx, System.IO.Compression.CompressionLevel.Fastest);
            s.Annotations = doc;
            s.RenderedPng = doc.Items.Count > 0 ? PngCodec.Encode(flat, System.IO.Compression.CompressionLevel.Fastest) : null;
            MarkDirty();
            RefreshRows();
            if (ReferenceEquals(SelectedStep, s)) ShowDetail();
        }, this));
    }

    // ---------------- drag and drop ----------------

    private void OnListMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragStart is not { } start) return;
        var pos = e.GetPosition(_list);
        if (Math.Abs(pos.X - start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(pos.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        if (SelectedStep is not { } s || e.OriginalSource is not DependencyObject src || ItemsControl.ContainerFromElement(_list, src) is not ListBoxItem) return;
        _dragStart = null;
        DragDrop.DoDragDrop(_list, new DataObject(typeof(InstructionStep), s), DragDropEffects.Move);
    }

    private void OnListDrop(object sender, DragEventArgs e)
    {
        int target = _doc.Steps.Count - 1;
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(_list, d) is ListBoxItem item)
        {
            var over = item.DataContext ?? item.Content;
            target = over is InstructionStep os ? _doc.Steps.IndexOf(os) : 0;
            // Dropping on the lower half of a row puts the step after it.
            if (over is InstructionStep && e.GetPosition(item).Y > item.ActualHeight / 2) target++;
        }
        if (e.Data.GetData(typeof(InstructionStep)) is InstructionStep s)
        {
            int from = _doc.Steps.IndexOf(s);
            if (from < 0) return;
            if (target > from) target--;
            target = Math.Clamp(target, 0, _doc.Steps.Count - 1);
            if (target == from) return;
            _doc.MoveStep(from, target);
            _rows.Move(from + 1, target + 1);
            _list.SelectedItem = s;
            RefreshRows();
            MarkDirty();
        }
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var f in files.Where(f => new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif" }.Contains(Path.GetExtension(f).ToLowerInvariant())))
            {
                try { InsertStep(StepFromImage(Bitmaps.LoadFile(f).ToPixelBuffer(), Path.GetFileNameWithoutExtension(f))); }
                catch (Exception ex) { Log.Error("Dropping " + f, ex); }
            }
        }
    }

    // ---------------- templates ----------------

    private void LoadTemplates()
    {
        _templateCombo.Items.Clear();
        foreach (var t in AppServices.Templates.LoadAll())
        {
            var item = new ComboBoxItem { Content = t.Name, Tag = t, ToolTip = t.Description };
            _templateCombo.Items.Add(item);
            if (t.Id == _doc.TemplateId) _templateCombo.SelectedItem = item;
        }
        if (_templateCombo.SelectedItem == null && _templateCombo.Items.Count > 0) _templateCombo.SelectedIndex = 0;
    }

    private void EditTemplates()
    {
        var dlg = new TemplateManagerWindow(_doc.TemplateId) { Owner = this };
        dlg.ShowDialog();
        if (dlg.ChosenTemplateId is { } id) { _doc.TemplateId = id; MarkDirty(); }
        LoadTemplates();
        ShowDetail();
    }

    // ---------------- export ----------------

    private void ShowExportMenu(FrameworkElement anchor)
    {
        var m = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        m.Items.Add(MenuItem("PDF document…", () => _ = ExportAsync(ExportFormat.Pdf)));
        m.Items.Add(MenuItem("Word document (.docx)…", () => _ = ExportAsync(ExportFormat.Word)));
        m.Items.Add(MenuItem("Web page (.html)…", () => _ = ExportAsync(ExportFormat.Html)));
        m.Items.Add(MenuItem("Markdown (.md + images)…", () => _ = ExportAsync(ExportFormat.Markdown)));
        m.IsOpen = true;
    }

    private async Task ExportAsync(ExportFormat format)
    {
        if (_doc.Steps.Count == 0) { Ui.Error(this, "No steps yet", "Record or add at least one step before exporting."); return; }
        var exporter = InstructionExporters.For(format);
        var name = FileNameSanitizer.Sanitize(string.IsNullOrWhiteSpace(_doc.Title) ? "Instructions" : _doc.Title);
        var dlg = new SaveFileDialog
        {
            Title = "Export instructions",
            FileName = name + exporter.Extension,
            InitialDirectory = _path != null ? Path.GetDirectoryName(_path) : AppServices.CurrentCaptureFolder(),
            Filter = format switch
            {
                ExportFormat.Pdf => "PDF document|*.pdf",
                ExportFormat.Word => "Word document|*.docx",
                ExportFormat.Html => "Web page|*.html",
                _ => "Markdown|*.md",
            },
            OverwritePrompt = true,
        };
        if (dlg.ShowDialog(this) != true) return;
        var template = CurrentTemplate;
        _doc.AutoTitleSteps();
        _status.Text = "Exporting…";
        IsEnabled = false;
        try
        {
            var output = dlg.FileName;
            await Task.Run(() => exporter.Export(_doc, template, output));
            _status.Text = "Exported " + Path.GetFileName(output);
            Notifier.Info("Instructions exported", Path.GetFileName(output));
            AppServices.OpenWithShell(output);
        }
        catch (Exception ex)
        {
            Log.Error("Exporting instructions", ex);
            _status.Text = "Export failed.";
            Ui.Error(this, "Export failed", ex.Message);
        }
        finally { IsEnabled = true; }
    }

    // ---------------- files ----------------

    private void OpenDialog()
    {
        var dlg = new OpenFileDialog { Filter = "SnatchIt instructions|*" + InstructionFile.Extension, InitialDirectory = AppServices.CurrentCaptureFolder() };
        if (dlg.ShowDialog(this) == true) OpenFile(dlg.FileName);
    }

    public bool Save()
    {
        try
        {
            _doc.AutoTitleSteps();
            bool isNew = _path == null;
            _path ??= FileNameSanitizer.MakeUnique(AppServices.CurrentCaptureFolder(),
                FileNameSanitizer.Sanitize(string.IsNullOrWhiteSpace(_doc.Title) ? "Instructions" : _doc.Title), InstructionFile.Extension);
            InstructionFile.Save(_doc, _path);
            _dirty = false;
            UpdateTitle();
            _status.Text = "Saved " + Path.GetFileName(_path);
            _ = UpdateLibraryAsync(isNew);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Saving instructions", ex);
            Ui.Error(this, "Couldn't save", ex.Message);
            return false;
        }
    }

    private async Task UpdateLibraryAsync(bool isNew)
    {
        if (_path == null) return;
        var item = AppServices.Library.GetByPath(_path);
        if (item == null)
        {
            item = new CaptureItem
            {
                Kind = CaptureKind.Instruction,
                FilePath = _path,
                ProjectPath = _path,
                Title = _doc.Title,
                CreatedUtc = DateTime.UtcNow,
            };
            item.Id = AppServices.Library.Add(item);
        }
        item.Title = _doc.Title;
        item.FileSize = new FileInfo(_path).Length;
        item.ModifiedUtc = DateTime.UtcNow;
        item.OcrText = string.Join("\n", _doc.Steps.Select(s => s.Title + " " + s.Description));
        try { await LibraryMaintenance.FillDetailsAsync(item); } catch (Exception ex) { Log.Error("Instruction thumbnail", ex); }
        AppServices.Library.Update(item);
        AppServices.Library.SetOcrText(item.Id, item.OcrText);
        _ = isNew;
    }

    private void MarkDirty()
    {
        if (_dirty) return;
        _dirty = true;
        UpdateTitle();
    }

    private void UpdateTitle() =>
        Title = (_dirty ? "● " : "") + (string.IsNullOrWhiteSpace(_doc.Title) ? "Untitled procedure" : _doc.Title) + " — SnatchIt Instructions";

    private void UpdateStatus()
    {
        if (_lastDeleted == null)
            _status.Text = $"{_doc.Steps.Count} step{(_doc.Steps.Count == 1 ? "" : "s")} · {CurrentTemplate.Name}" + (_path != null ? " · " + Path.GetFileName(_path) : " · not saved yet");
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.Control && e.Key == Key.S) { Save(); e.Handled = true; }
        else if (mods == ModifierKeys.Control && e.Key == Key.O) { OpenDialog(); e.Handled = true; }
        else if (mods == ModifierKeys.Control && e.Key == Key.N) { ShowNew(); e.Handled = true; }
        else if (mods == ModifierKeys.Control && e.Key == Key.Z && _lastDeleted != null && Keyboard.FocusedElement is not TextBox) { UndoDelete(); e.Handled = true; }
        else if (mods == ModifierKeys.Alt && e.SystemKey == Key.Up) { MoveSelected(-1); e.Handled = true; }
        else if (mods == ModifierKeys.Alt && e.SystemKey == Key.Down) { MoveSelected(1); e.Handled = true; }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (IsBusyRecording)
        {
            Ui.Error(this, "Recording steps", "Finish or cancel the step recording first.");
            e.Cancel = true;
            return;
        }
        if (!_dirty || _doc.Steps.Count == 0 && _path == null) return;
        var r = Ui.Ask(this, "Save these instructions?", "Your changes haven't been saved.", MessageBoxButton.YesNoCancel, "Save", "Don't save");
        if (r == MessageBoxResult.Cancel || r == MessageBoxResult.Yes && !Save()) e.Cancel = true;
    }
}
