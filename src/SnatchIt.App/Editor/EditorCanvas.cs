using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SnatchIt.App.Capture;
using SnatchIt.App.Shell;
using SnatchIt.Core.Annotations;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;
using SnatchIt.Core.Util;

namespace SnatchIt.App.Editor;

public enum EditorTool { Select, Arrow, Rectangle, Ellipse, Highlight, Text, Callout, Step, Redact, Pen, Spotlight, Crop, Magnify, Stamp, CutOut }

/// <summary>An undoable snapshot: the base pixels (never mutated in place) and the annotations as JSON.</summary>
public sealed record EditorSnapshot(PixelBuffer Base, string Json);

/// <summary>
/// The editing surface. Works in image-pixel coordinates (1 unit = 1 image pixel); zoom is applied by
/// the parent's LayoutTransform. Owns the model (base image + annotations) and its undo history.
/// </summary>
public sealed class EditorCanvas : FrameworkElement
{
    private readonly DrawingVisual _background = new();
    private readonly ContainerVisual _items = new();
    private readonly DrawingVisual _overlay = new();
    private readonly VisualCollection _children;
    private readonly Dictionary<Guid, DrawingVisual> _itemVisuals = new();
    private readonly UndoHistory<EditorSnapshot> _history = new(150);

    public PixelBuffer Base { get; private set; }
    public AnnotationDocument Doc { get; private set; }
    public Annotation? Selected { get; private set; }
    public EditorTool Tool { get; private set; } = EditorTool.Arrow;
    public bool IsDirty { get; set; }
    public RectD? CropRect { get; private set; }
    private ImageSource? _under; // the picture as shown, blur included: what a lens enlarges
    private (bool Rows, double From, double To)? _cut;

    /// <summary>A strip was cut out, so the picture has a new size.</summary>
    public event Action? CutOutDone;

    /// <summary>Markup that is dropped in one click and moved, rather than drawn by dragging.</summary>
    private static bool IsDropped(Annotation? a) => a is StepMarkerAnnotation or StampAnnotation or MagnifyAnnotation;

    /// <summary>Screen pixels per image pixel (set by the window when zooming); keeps handles a constant size.</summary>
    public double ScreenScale { get; set; } = 1;

    public event EventHandler? SelectionChanged;
    public event EventHandler? ContentChanged;
    public event EventHandler? ToolChanged;
    public event Action<TextAnnotation, bool>? TextEditRequested;
    public event Action<PointD>? PointerMoved;

    public UndoHistory<EditorSnapshot> History => _history;

    // Drag state
    private enum DragKind { None, Create, Move, Handle, Crop, Cut }
    private DragKind _drag;
    private PointD _dragStart, _last;
    private string? _handle;
    private bool _recordedForDrag;
    private string _lastLabel = ""; private DateTime _lastRecord;

    public EditorCanvas(PixelBuffer image, AnnotationDocument? doc)
    {
        Base = image;
        Doc = doc ?? new AnnotationDocument(image.Width, image.Height);
        Doc.ImageWidth = image.Width; Doc.ImageHeight = image.Height;
        _children = new VisualCollection(this) { _background, _items, _overlay };
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        RebuildAll();
    }

    protected override int VisualChildrenCount => _children.Count;
    protected override Visual GetVisualChild(int index) => _children[index];
    protected override Size MeasureOverride(Size availableSize) => new(Base.Width, Base.Height);
    protected override Size ArrangeOverride(Size finalSize) => new(Base.Width, Base.Height);

    protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);

    private double Ppd => VisualTreeHelper.GetDpi(this).PixelsPerDip;
    private double Tol => 6 / Math.Max(0.05, ScreenScale);
    private double HandleSize => 9 / Math.Max(0.05, ScreenScale);

    // ---------------- rendering ----------------

    public void RebuildAll()
    {
        RebuildBackground();
        _items.Children.Clear();
        _itemVisuals.Clear();
        foreach (var a in Doc.Items) AddVisual(a);
        RenderOverlay();
        InvalidateMeasure();
    }

    private void RebuildBackground()
    {
        _items.Clip = new RectangleGeometry(new Rect(0, 0, Base.Width, Base.Height)); // what's outside the picture isn't exported, so don't show it
        var img = Doc.Items.OfType<RedactionAnnotation>().Any() ? Doc.ApplyRedactions(Base) : Base;
        using var dc = _background.RenderOpen();
        _under = img.ToBitmapSource();
        dc.DrawImage(_under, new Rect(0, 0, Base.Width, Base.Height));
        foreach (var lens in Doc.Items.OfType<MagnifyAnnotation>()) RenderItem(lens);
    }

    private void AddVisual(Annotation a)
    {
        if (a is RedactionAnnotation) return;
        var v = new DrawingVisual();
        if (a is MagnifyAnnotation) RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.HighQuality);
        _itemVisuals[a.Id] = v;
        _items.Children.Add(v);
        RenderItem(a);
    }

    private void RenderItem(Annotation a)
    {
        if (!_itemVisuals.TryGetValue(a.Id, out var v)) return;
        v.Effect = a.Shadow ? AnnotationRenderer.ShadowEffect() : null;
        using var dc = v.RenderOpen();
        AnnotationRenderer.Draw(dc, a, Doc, Ppd, under: _under);
    }

    /// <summary>Re-draws one item (fast path while dragging) or everything when z-order/redactions changed.</summary>
    public void Refresh(Annotation? a = null, bool background = false)
    {
        if (background) RebuildBackground();
        if (a != null && _itemVisuals.ContainsKey(a.Id)) RenderItem(a);
        else if (a == null || a is not RedactionAnnotation) RebuildItems();
        RenderOverlay();
    }

    private void RebuildItems()
    {
        _items.Children.Clear();
        _itemVisuals.Clear();
        foreach (var a in Doc.Items) AddVisual(a);
    }

    public void RenderOverlay()
    {
        using var dc = _overlay.RenderOpen();
        var accent = new SolidColorBrush(ThemeManager.Accent());
        double px = 1 / Math.Max(0.05, ScreenScale);
        var accentPen = new Pen(accent, 1.5 * px);
        var dashPen = new Pen(accent, 1 * px) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) };

        if (Tool == EditorTool.CutOut && _cut is { } cut)
        {
            double lo = Math.Min(cut.From, cut.To), len = Math.Abs(cut.To - cut.From);
            var band = cut.Rows ? new Rect(0, lo, Base.Width, len) : new Rect(lo, 0, len, Base.Height);
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x70, 0xF0, 0x44, 0x2A)), null, band);
            var edge = new Pen(new SolidColorBrush(Color.FromRgb(0xF0, 0x44, 0x2A)), 2 * px) { DashStyle = DashStyles.Dash };
            if (cut.Rows) { dc.DrawLine(edge, band.TopLeft, band.TopRight); dc.DrawLine(edge, band.BottomLeft, band.BottomRight); }
            else { dc.DrawLine(edge, band.TopLeft, band.BottomLeft); dc.DrawLine(edge, band.TopRight, band.BottomRight); }
            return;
        }

        if (Tool == EditorTool.Crop && CropRect is { } cr)
        {
            var all = new RectangleGeometry(new Rect(0, 0, Base.Width, Base.Height));
            var r = new Rect(cr.X, cr.Y, cr.Width, cr.Height);
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)), null, new CombinedGeometry(GeometryCombineMode.Exclude, all, new RectangleGeometry(r)));
            dc.DrawRectangle(null, new Pen(Brushes.White, 1.5 * px), r);
            // rule-of-thirds guides
            var guide = new Pen(new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF)), px);
            for (int i = 1; i < 3; i++)
            {
                dc.DrawLine(guide, new Point(r.X + r.Width * i / 3, r.Y), new Point(r.X + r.Width * i / 3, r.Bottom));
                dc.DrawLine(guide, new Point(r.X, r.Y + r.Height * i / 3), new Point(r.Right, r.Y + r.Height * i / 3));
            }
            foreach (var (_, p) in RectHandles(cr)) DrawHandle(dc, p, accentPen);
            return;
        }

        if (_drag == DragKind.Create && Selected is RedactionAnnotation red)
        {
            // Preview while dragging; the real blur/pixelate is applied when the mouse is released.
            var r = new Rect(red.Rect.X, red.Rect.Y, Math.Max(0, red.Rect.Width), Math.Max(0, red.Rect.Height));
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x60, 0x80, 0x80, 0x80)), dashPen, r);
        }

        if (Selected == null) return;
        if (Selected is RedactionAnnotation or SpotlightAnnotation or ShapeAnnotation)
        {
            var rect = Selected switch { RedactionAnnotation rr => rr.Rect, SpotlightAnnotation s => s.Rect, ShapeAnnotation s => s.Rect, _ => default };
            dc.DrawRectangle(null, dashPen, ToRect(rect));
            foreach (var (_, p) in RectHandles(rect)) DrawHandle(dc, p, accentPen);
        }
        else if (Selected is ArrowAnnotation a)
        {
            DrawHandle(dc, a.Start, accentPen);
            DrawHandle(dc, a.End, accentPen);
            DrawHandle(dc, ArrowMid(a), accentPen, round: true);
        }
        else
        {
            var b = Selected.Bounds;
            if (Selected is TextAnnotation t) b = t.Box;
            dc.DrawRectangle(null, dashPen, ToRect(b.Inflate(2 * px)));
            if (Selected is TextAnnotation ta)
            {
                DrawHandle(dc, new PointD(ta.Box.Right, ta.Box.Center.Y), accentPen);           // wrap width
                if (ta.CalloutTarget is { } ct) DrawHandle(dc, ct, accentPen, round: true);
            }
            if (IsDropped(Selected)) DrawHandle(dc, new PointD(b.Right, b.Bottom), accentPen);
        }
    }

    private static Rect ToRect(RectD r) => new(r.X, r.Y, Math.Max(0, r.Width), Math.Max(0, r.Height));

    private void DrawHandle(DrawingContext dc, PointD p, Pen pen, bool round = false)
    {
        double s = HandleSize;
        if (round) dc.DrawEllipse(Brushes.White, pen, new Point(p.X, p.Y), s / 2, s / 2);
        else dc.DrawRectangle(Brushes.White, pen, new Rect(p.X - s / 2, p.Y - s / 2, s, s));
    }

    private static PointD ArrowMid(ArrowAnnotation a) => a.Curved ? a.QuadPoint(0.5) : new PointD((a.Start.X + a.End.X) / 2, (a.Start.Y + a.End.Y) / 2);

    private static IEnumerable<(string, PointD)> RectHandles(RectD r)
    {
        double cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
        yield return ("nw", new PointD(r.Left, r.Top)); yield return ("n", new PointD(cx, r.Top)); yield return ("ne", new PointD(r.Right, r.Top));
        yield return ("w", new PointD(r.Left, cy)); yield return ("e", new PointD(r.Right, cy));
        yield return ("sw", new PointD(r.Left, r.Bottom)); yield return ("s", new PointD(cx, r.Bottom)); yield return ("se", new PointD(r.Right, r.Bottom));
    }

    private string? HandleAt(PointD p)
    {
        double s = HandleSize;
        bool Near(PointD h) => Math.Abs(p.X - h.X) <= s && Math.Abs(p.Y - h.Y) <= s;
        if (Tool == EditorTool.Crop && CropRect is { } cr)
        {
            foreach (var (n, h) in RectHandles(cr)) if (Near(h)) return n;
            return cr.Contains(p) ? "move" : null;
        }
        switch (Selected)
        {
            case ArrowAnnotation a:
                if (Near(a.Start)) return "start";
                if (Near(a.End)) return "end";
                if (Near(ArrowMid(a))) return "mid";
                break;
            case TextAnnotation t:
                if (t.CalloutTarget is { } ct && Near(ct)) return "target";
                if (Near(new PointD(t.Box.Right, t.Box.Center.Y))) return "wrap";
                break;
            case StepMarkerAnnotation or StampAnnotation or MagnifyAnnotation:
                if (Near(new PointD(Selected.Bounds.Right, Selected.Bounds.Bottom))) return "size";
                break;
            case RedactionAnnotation r: foreach (var (n, h) in RectHandles(r.Rect)) if (Near(h)) return n; break;
            case SpotlightAnnotation sp: foreach (var (n, h) in RectHandles(sp.Rect)) if (Near(h)) return n; break;
            case ShapeAnnotation sh: foreach (var (n, h) in RectHandles(sh.Rect)) if (Near(h)) return n; break;
        }
        return null;
    }

    // ---------------- model operations ----------------

    public EditorSnapshot Snapshot() => new(Base, Doc.ToJson());

    /// <summary>Records the current state before a change. Rapid repeats of the same change (slider drags) are merged.</summary>
    public void RecordUndo(string label, bool merge = false)
    {
        if (merge && label == _lastLabel && (DateTime.UtcNow - _lastRecord).TotalMilliseconds < 1200) { _lastRecord = DateTime.UtcNow; return; }
        _history.Record(Snapshot(), label);
        _lastLabel = label;
        _lastRecord = DateTime.UtcNow;
    }

    private void Restore(EditorSnapshot s)
    {
        var selectedId = Selected?.Id;
        Base = s.Base;
        Doc = AnnotationDocument.FromJson(s.Json);
        Selected = selectedId is { } id ? Doc.Items.FirstOrDefault(a => a.Id == id) : null;
        RebuildAll();
        MarkChanged();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Undo() { if (_history.CanUndo) { CommitTextEdit?.Invoke(); Restore(_history.Undo(Snapshot())); _lastLabel = ""; } }
    public void Redo() { if (_history.CanRedo) { Restore(_history.Redo(Snapshot())); _lastLabel = ""; } }

    /// <summary>Set by the window so undo/redo can finish an in-place text edit first.</summary>
    public Action? CommitTextEdit { get; set; }

    public void MarkChanged()
    {
        IsDirty = true;
        ContentChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Select(Annotation? a)
    {
        if (ReferenceEquals(a, Selected)) return;
        Selected = a;
        RenderOverlay();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetTool(EditorTool tool)
    {
        if (Tool == EditorTool.Crop && tool != EditorTool.Crop) CropRect = null;
        // Picking another tool means you're done with the selected item; otherwise the next click would move it.
        if (tool != Tool && tool != EditorTool.Select && Selected != null) Select(null);
        Tool = tool;
        _cut = null;
        if (tool == EditorTool.CutOut) Select(null);
        if (tool == EditorTool.Crop) { Select(null); CropRect ??= new RectD(0, 0, Base.Width, Base.Height); }
        Cursor = tool switch { EditorTool.Select => Cursors.Arrow, EditorTool.Text => Cursors.IBeam, _ => Cursors.Cross };
        RenderOverlay();
        ToolChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Applies a property change to the selected annotation with undo, re-rendering as needed.</summary>
    public void ModifySelected(string label, Action<Annotation> change)
    {
        if (Selected == null) return;
        RecordUndo(label, merge: true);
        change(Selected);
        if (Selected is StepMarkerAnnotation) { Doc.RenumberSteps(); RebuildItems(); }
        Refresh(Selected, background: Selected is RedactionAnnotation);
        MarkChanged();
    }

    public void ModifyDocument(string label, Action<AnnotationDocument> change)
    {
        RecordUndo(label);
        change(Doc);
        Doc.RenumberSteps();
        RebuildAll();
        MarkChanged();
    }

    public void DeleteSelected()
    {
        if (Selected == null) return;
        RecordUndo("Delete");
        var wasRedaction = Selected is RedactionAnnotation;
        Doc.Items.Remove(Selected);
        Doc.RenumberSteps();
        Selected = null;
        if (wasRedaction) RebuildBackground();
        RebuildItems();
        RenderOverlay();
        MarkChanged();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void DuplicateSelected()
    {
        if (Selected == null) return;
        RecordUndo("Duplicate");
        var c = Selected.CloneWithNewId();
        c.Translate(16, 16);
        Doc.Items.Add(c);
        Doc.RenumberSteps();
        Refresh(background: c is RedactionAnnotation);
        Select(c);
        MarkChanged();
    }

    public void Arrange(bool toFront)
    {
        if (Selected == null) return;
        RecordUndo(toFront ? "Bring to front" : "Send to back");
        if (toFront) Doc.BringToFront(Selected); else Doc.SendToBack(Selected);
        Doc.RenumberSteps();
        RebuildItems();
        RenderOverlay();
        MarkChanged();
    }

    /// <summary>Replaces the base image (crop/resize/rotate/flip) after recording undo; the caller transforms the annotations.</summary>
    public void ReplaceBase(string label, Func<PixelBuffer, PixelBuffer> imageOp, Action<AnnotationDocument> docOp)
    {
        CommitTextEdit?.Invoke();
        RecordUndo(label);
        Base = imageOp(Base);
        docOp(Doc);
        Doc.ImageWidth = Base.Width; Doc.ImageHeight = Base.Height;
        foreach (var t in Doc.Items.OfType<TextAnnotation>()) AnnotationRenderer.Measure(t, Ppd);
        Selected = null;
        CropRect = null;
        RebuildAll();
        MarkChanged();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ApplyCrop()
    {
        if (CropRect is not { } cr) return;
        var r = cr.ToRectI().Intersect(new RectI(0, 0, Base.Width, Base.Height));
        if (r.IsEmpty || (r.Width == Base.Width && r.Height == Base.Height)) { SetTool(EditorTool.Select); return; }
        ReplaceBase("Crop", b => ImageOps.Crop(b, r), d => d.ApplyCrop(r));
        SetTool(EditorTool.Select);
    }

    public PixelBuffer Flatten() => AnnotationRenderer.Flatten(Base, Doc);

    // ---------------- input ----------------

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        CaptureMouse();
        var p = Pos(e);
        _dragStart = _last = p;
        _recordedForDrag = false;
        CommitTextEdit?.Invoke();

        if (Tool == EditorTool.Crop)
        {
            _handle = HandleAt(p);
            // Before an area is chosen the box covers the whole picture, so a drag inside it draws one rather than moving the box.
            if (_handle == "move" && CropRect is { } all && all.Width >= Base!.Width && all.Height >= Base.Height) _handle = null;
            _drag = DragKind.Crop;
            if (_handle == null) { _handle = "new"; CropRect = new RectD(p.X, p.Y, 0, 0); }
            e.Handled = true;
            return;
        }

        if (Tool == EditorTool.CutOut)
        {
            _drag = DragKind.Cut;
            e.Handled = true;
            return;
        }

        // Handles of the selected item work with every tool.
        if (Selected != null && HandleAt(p) is { } h)
        {
            _drag = DragKind.Handle;
            _handle = h;
            e.Handled = true;
            return;
        }

        var hit = Doc.HitTest(p, Tol);
        if (Tool == EditorTool.Select || (hit != null && hit == Selected) || (hit != null && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)))
        {
            Select(hit);
            if (hit != null)
            {
                if (e.ClickCount == 2 && hit is TextAnnotation t) { TextEditRequested?.Invoke(t, false); ReleaseMouseCapture(); return; }
                _drag = DragKind.Move;
            }
            else _drag = DragKind.None;
            e.Handled = true;
            return;
        }

        if (Tool is EditorTool.Text or EditorTool.Callout && hit is TextAnnotation existing)
        {
            Select(existing);
            TextEditRequested?.Invoke(existing, false);
            ReleaseMouseCapture();
            return;
        }

        // Create a new annotation from the tool's style.
        var a = EditorStyles.Create(Tool, p);
        if (a == null) return;
        RecordUndo("Add " + Tool.ToString().ToLowerInvariant());
        _recordedForDrag = true;
        Doc.Items.Add(a);
        if (a is StepMarkerAnnotation) Doc.RenumberSteps();
        if (a is TextAnnotation { CalloutTarget: null } ta) AnnotationRenderer.Measure(ta, Ppd);
        AddVisual(a);
        if (a is StepMarkerAnnotation) RebuildItems();
        Selected = a;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        _drag = IsDropped(a) || a is TextAnnotation { CalloutTarget: null } ? DragKind.Move : DragKind.Create;
        if (a is TextAnnotation { CalloutTarget: null } newText)
        {
            _drag = DragKind.None;
            ReleaseMouseCapture();
            RenderOverlay();
            MarkChanged();
            TextEditRequested?.Invoke(newText, true);
            return;
        }
        RenderOverlay();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = Pos(e);
        PointerMoved?.Invoke(p);
        if (_drag == DragKind.None || e.LeftButton != MouseButtonState.Pressed)
        {
            UpdateHoverCursor(p);
            return;
        }
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        double dx = p.X - _last.X, dy = p.Y - _last.Y;
        _last = p;

        switch (_drag)
        {
            case DragKind.Crop:
                CropRect = DragRect(CropRect ?? default, _handle!, p, dx, dy, shift, clamp: true);
                // A moved box keeps its size and stops at the edges.
                if (_handle == "move" && CropRect is { } m)
                    CropRect = new RectD(Math.Clamp(m.X, 0, Math.Max(0, Base!.Width - m.Width)), Math.Clamp(m.Y, 0, Math.Max(0, Base.Height - m.Height)), m.Width, m.Height);
                RenderOverlay();
                return;
            case DragKind.Cut:
                // The way you drag decides: down takes out a band across the picture, sideways a column.
                bool rows = Math.Abs(p.Y - _dragStart.Y) >= Math.Abs(p.X - _dragStart.X);
                double limit = rows ? Base.Height : Base.Width;
                _cut = (rows, Math.Clamp(rows ? _dragStart.Y : _dragStart.X, 0, limit), Math.Clamp(rows ? p.Y : p.X, 0, limit));
                RenderOverlay();
                return;
            case DragKind.Create when Selected != null:
                ShapeFromDrag(Selected, _dragStart, p, shift);
                Refresh(Selected);
                return;
            case DragKind.Move when Selected != null:
                if (!_recordedForDrag) { RecordUndo("Move"); _recordedForDrag = true; }
                Selected.Translate(dx, dy);
                Refresh(Selected);
                return;
            case DragKind.Handle when Selected != null:
                if (!_recordedForDrag) { RecordUndo("Resize"); _recordedForDrag = true; }
                DragHandle(Selected, _handle!, p, dx, dy, shift);
                Refresh(Selected);
                return;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
        var drag = _drag;
        _drag = DragKind.None;
        if (drag == DragKind.Crop)
        {
            if (CropRect is { } cr) CropRect = Normalize(cr).Intersect(new RectD(0, 0, Base.Width, Base.Height));
            if (CropRect is { } c2 && (c2.Width < 2 || c2.Height < 2)) CropRect = new RectD(0, 0, Base.Width, Base.Height);
            RenderOverlay();
            ToolChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (drag == DragKind.Cut)
        {
            var c = _cut;
            _cut = null;
            if (c is { } cut)
            {
                int from = (int)Math.Round(Math.Min(cut.From, cut.To)), length = (int)Math.Round(Math.Abs(cut.To - cut.From)), total = cut.Rows ? Base.Height : Base.Width;
                if (length >= 3 && total - length >= 8)
                {
                    ReplaceBase("Cut out", b => ImageOps.CutOut(b, cut.Rows, from, length), d => d.ApplyCutOut(cut.Rows, from, length));
                    CutOutDone?.Invoke();
                    return;
                }
            }
            RenderOverlay();
            return;
        }
        if (drag == DragKind.Create && Selected is TextAnnotation callout)
        {
            // Pressed where it points, dragged to where the words go. A plain click puts the box just above.
            if (callout.CalloutTarget is { } at && at.DistanceTo(Pos(e)) < 12 / Math.Max(0.05, ScreenScale))
                PlaceCallout(callout, at.Offset(callout.Box.Width * 0.6, -callout.Box.Height * 1.6));
            Refresh(callout);
            MarkChanged();
            TextEditRequested?.Invoke(callout, true);
            return;
        }
        if (drag == DragKind.Create && Selected != null)
        {
            // A click without a drag: give shapes a sensible default size instead of discarding them.
            var b = Selected is ArrowAnnotation ar ? RectD.FromPoints(ar.Start, ar.End) : Selected.Bounds;
            if (b.Width < 3 && b.Height < 3)
            {
                if (Selected is ArrowAnnotation or FreehandAnnotation) { Doc.Items.Remove(Selected); _history.DiscardLast(); Selected = null; RebuildItems(); RenderOverlay(); SelectionChanged?.Invoke(this, EventArgs.Empty); return; }
                ShapeFromDrag(Selected, _dragStart, _dragStart.Offset(160, 90), false);
            }
            if (Selected is RedactionAnnotation or SpotlightAnnotation or ShapeAnnotation) NormalizeRect(Selected);
            Refresh(Selected, background: Selected is RedactionAnnotation);
            if (Selected is RedactionAnnotation) RebuildItems();
        }
        else if (drag == DragKind.Handle && Selected != null)
        {
            if (Selected is RedactionAnnotation or SpotlightAnnotation or ShapeAnnotation) NormalizeRect(Selected);
            Refresh(Selected, background: Selected is RedactionAnnotation);
        }
        else if (drag == DragKind.Move && Selected is RedactionAnnotation)
            Refresh(Selected, background: true);
        if (drag != DragKind.None && _recordedForDrag) MarkChanged();
        RenderOverlay();
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        var hit = Doc.HitTest(Pos(e), Tol);
        if (hit != null) Select(hit);
    }

    private PointD Pos(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        return new PointD(p.X, p.Y);
    }

    private void UpdateHoverCursor(PointD p)
    {
        var h = (Selected != null || Tool == EditorTool.Crop) ? HandleAt(p) : null;
        Cursor = h switch
        {
            "n" or "s" => Cursors.SizeNS,
            "e" or "w" or "wrap" => Cursors.SizeWE,
            "nw" or "se" or "size" => Cursors.SizeNWSE,
            "ne" or "sw" => Cursors.SizeNESW,
            "move" => Cursors.SizeAll,
            "start" or "end" or "mid" or "target" => Cursors.Hand,
            _ => Tool == EditorTool.Select ? (Doc.HitTest(p, Tol) != null ? Cursors.SizeAll : Cursors.Arrow)
                : Tool == EditorTool.Text ? Cursors.IBeam : Cursors.Cross,
        };
    }

    private static RectD Normalize(RectD r) => RectD.FromPoints(new PointD(r.Left, r.Top), new PointD(r.Right, r.Bottom));

    private static void NormalizeRect(Annotation a)
    {
        switch (a)
        {
            case RedactionAnnotation r: r.Rect = Normalize(r.Rect); break;
            case SpotlightAnnotation s: s.Rect = Normalize(s.Rect); break;
            case ShapeAnnotation s: s.Rect = Normalize(s.Rect); break;
        }
    }

    private static RectD DragRect(RectD r, string handle, PointD p, double dx, double dy, bool shift, bool clamp)
    {
        if (handle == "new") return shift ? SquareFrom(r.X, r.Y, p) : new RectD(r.X, r.Y, p.X - r.X, p.Y - r.Y);
        if (handle == "move") return r.Offset(dx, dy);
        double l = r.Left, t = r.Top, rt = r.Right, b = r.Bottom;
        if (handle.Contains('w')) l += dx;
        if (handle.Contains('e')) rt += dx;
        if (handle.Contains('n')) t += dy;
        if (handle.Contains('s')) b += dy;
        return RectD.FromLTRB(l, t, rt, b);
    }

    private static RectD SquareFrom(double x, double y, PointD p)
    {
        var q = GeometryMath.SnapSquare(new PointD(x, y), p);
        return new RectD(x, y, q.X - x, q.Y - y);
    }

    private static void PlaceCallout(TextAnnotation t, PointD centre) =>
        t.Position = new PointD(centre.X - t.Box.Width / 2, centre.Y - t.Box.Height / 2);

    private static void ShapeFromDrag(Annotation a, PointD start, PointD p, bool shift)
    {
        switch (a)
        {
            case ArrowAnnotation ar:
                ar.Start = start;
                ar.End = shift ? GeometryMath.SnapAngle(start, p) : p;
                ar.Control = new PointD((ar.Start.X + ar.End.X) / 2, (ar.Start.Y + ar.End.Y) / 2);
                break;
            case FreehandAnnotation f:
                if (f.Points.Count == 0 || f.Points[^1].DistanceTo(p) >= 1.5) f.Points.Add(p);
                break;
            case TextAnnotation t: PlaceCallout(t, p); break;
            case RedactionAnnotation r: r.Rect = RectD.FromPoints(start, p); break;
            case SpotlightAnnotation s: s.Rect = RectD.FromPoints(start, shift ? GeometryMath.SnapSquare(start, p) : p); break;
            case ShapeAnnotation s: s.Rect = RectD.FromPoints(start, shift ? GeometryMath.SnapSquare(start, p) : p); break;
        }
    }

    private void DragHandle(Annotation a, string handle, PointD p, double dx, double dy, bool shift)
    {
        switch (a)
        {
            case ArrowAnnotation ar:
                if (handle == "start") ar.Start = shift ? GeometryMath.SnapAngle(ar.End, p) : p;
                else if (handle == "end") ar.End = shift ? GeometryMath.SnapAngle(ar.Start, p) : p;
                else
                {
                    // Dragging the middle bends the arrow; the curve passes through the handle.
                    ar.Curved = true;
                    ar.Control = new PointD(2 * p.X - (ar.Start.X + ar.End.X) / 2, 2 * p.Y - (ar.Start.Y + ar.End.Y) / 2);
                    var straightMid = new PointD((ar.Start.X + ar.End.X) / 2, (ar.Start.Y + ar.End.Y) / 2);
                    if (p.DistanceTo(straightMid) < 4 / Math.Max(0.05, ScreenScale)) ar.Curved = false;
                }
                break;
            case TextAnnotation t:
                if (handle == "target") t.CalloutTarget = p;
                else if (handle == "wrap") { t.MaxWidth = Math.Max(t.FontSize * 2, p.X - t.Position.X - t.Padding * 2); AnnotationRenderer.Measure(t, Ppd); }
                break;
            case StepMarkerAnnotation m:
                m.Size = Math.Clamp(Math.Max(p.X - m.Center.X, p.Y - m.Center.Y) * 2, 14, 400);
                break;
            case StampAnnotation st: st.Size = Math.Clamp(Math.Max(p.X - st.Center.X, p.Y - st.Center.Y) * 2, 14, 800); break;
            case MagnifyAnnotation mg: mg.Size = Math.Clamp(Math.Max(p.X - mg.Center.X, p.Y - mg.Center.Y) * 2, 40, 1600); break;
            case RedactionAnnotation r: r.Rect = DragRect(r.Rect, handle, p, dx, dy, shift, false); break;
            case SpotlightAnnotation s: s.Rect = DragRect(s.Rect, handle, p, dx, dy, shift, false); break;
            case ShapeAnnotation s: s.Rect = DragRect(s.Rect, handle, p, dx, dy, shift, false); break;
        }
    }

    public void Nudge(double dx, double dy)
    {
        if (Selected == null) return;
        RecordUndo("Nudge", merge: true);
        Selected.Translate(dx, dy);
        Refresh(Selected, background: Selected is RedactionAnnotation);
        MarkChanged();
    }

    /// <summary>Called by the window when in-place text editing finishes.</summary>
    public void FinishTextEdit(TextAnnotation t, string text, bool isNew)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            if (Doc.Items.Contains(t))
            {
                if (!isNew) RecordUndo("Delete text");
                Doc.Items.Remove(t);
                if (isNew) _history.DiscardLast(); // drop the "add" step for an empty new box
                if (ReferenceEquals(Selected, t)) { Selected = null; SelectionChanged?.Invoke(this, EventArgs.Empty); }
                RebuildItems();
                RenderOverlay();
            }
            return;
        }
        if (t.Text == text && !isNew) return;
        if (!isNew) RecordUndo("Edit text");
        t.Text = text;
        AnnotationRenderer.Measure(t, Ppd);
        Refresh(t);
        MarkChanged();
    }

    public void SetTextHidden(TextAnnotation t, bool hidden)
    {
        if (_itemVisuals.TryGetValue(t.Id, out var v)) v.Opacity = hidden ? 0 : 1;
    }
}

/// <summary>Default styles for each tool, remembered between sessions.</summary>
public static class EditorStyles
{
    private static Dictionary<EditorTool, Annotation>? _styles;
    private static string FilePath => Path.Combine(AppServices.DataDirectory, "editor-styles.json");

    public static Annotation Prototype(EditorTool tool)
    {
        Load();
        return _styles!.TryGetValue(tool, out var a) ? a : _styles[tool] = Default(tool)!;
    }

    private static Annotation? Default(EditorTool tool) => tool switch
    {
        EditorTool.Arrow => QuickStyles.Arrows()[0].Clone(),
        EditorTool.Rectangle => QuickStyles.Shapes()[0].Clone(),
        EditorTool.Ellipse => QuickStyles.Shapes()[3].Clone(),
        EditorTool.Highlight => QuickStyles.Highlights()[0].Clone(),
        EditorTool.Text => QuickStyles.Texts()[0].Clone(),
        EditorTool.Callout => QuickStyles.Callouts()[0].Clone(),
        EditorTool.Step => QuickStyles.Steps()[0].Clone(),
        EditorTool.Redact => QuickStyles.Redactions()[1].Clone(),
        EditorTool.Pen => QuickStyles.Pens()[0].Clone(),
        EditorTool.Spotlight => QuickStyles.Spotlights()[1].Clone(),
        EditorTool.Stamp => QuickStyles.Stamps()[0].Clone(),
        EditorTool.Magnify => QuickStyles.Lenses()[0].Clone(),
        _ => null,
    };

    public static Annotation? Create(EditorTool tool, PointD p)
    {
        var proto = tool is EditorTool.Select or EditorTool.Crop or EditorTool.CutOut ? null : Prototype(tool);
        if (proto == null) return null;
        var a = proto.CloneWithNewId();
        switch (a)
        {
            case ArrowAnnotation ar: ar.Start = ar.End = ar.Control = p; ar.Curved = false; break;
            case FreehandAnnotation f: f.Points = new List<PointD> { p }; break;
            case ShapeAnnotation s: s.Rect = new RectD(p.X, p.Y, 0, 0); break;
            case RedactionAnnotation r: r.Rect = new RectD(p.X, p.Y, 0, 0); break;
            case SpotlightAnnotation sp: sp.Rect = new RectD(p.X, p.Y, 0, 0); break;
            case StepMarkerAnnotation m: m.Center = p; m.Label = null; break;
            case StampAnnotation st: st.Center = p; break;
            case MagnifyAnnotation mg: mg.Center = p; break;
            case TextAnnotation t when tool == EditorTool.Callout:
                t.Text = ""; t.MaxWidth = 0; t.CalloutTarget = p;
                t.MeasuredWidth = t.FontSize * 5; t.MeasuredHeight = t.FontSize * 1.35; // size of the empty box while you drag
                PlaceAt(t, p);
                break;
            case TextAnnotation t: t.Position = new PointD(p.X, p.Y - t.FontSize * 0.8); t.Text = ""; t.CalloutTarget = null; t.MaxWidth = 0; break;
        }
        return a;
    }

    private static void PlaceAt(TextAnnotation t, PointD c) => t.Position = new PointD(c.X - t.Box.Width / 2, c.Y - t.Box.Height / 2);

    /// <summary>Copies style properties from an edited annotation back into its tool's defaults.</summary>
    public static void Remember(EditorTool tool, Annotation styled)
    {
        Load();
        _styles![tool] = QuickStyles.Extract(styled);
        _dirty = true;
    }

    private static bool _dirty;

    /// <summary>Writes remembered styles to disk (called when an editor closes).</summary>
    public static void Flush()
    {
        if (!_dirty) return;
        _dirty = false;
        Save();
    }

    public static EditorTool ToolFor(Annotation a) => a switch
    {
        ArrowAnnotation => EditorTool.Arrow,
        HighlightAnnotation => EditorTool.Highlight,
        ShapeAnnotation s => s.Shape == ShapeKind.Ellipse ? EditorTool.Ellipse : EditorTool.Rectangle,
        TextAnnotation t => t.CalloutTarget != null ? EditorTool.Callout : EditorTool.Text,
        StepMarkerAnnotation => EditorTool.Step,
        RedactionAnnotation => EditorTool.Redact,
        FreehandAnnotation => EditorTool.Pen,
        SpotlightAnnotation => EditorTool.Spotlight,
        StampAnnotation => EditorTool.Stamp,
        MagnifyAnnotation => EditorTool.Magnify,
        _ => EditorTool.Select,
    };

    private static void Load()
    {
        if (_styles != null) return;
        _styles = new Dictionary<EditorTool, Annotation>();
        try
        {
            if (File.Exists(FilePath))
            {
                var map = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(FilePath));
                if (map != null)
                    foreach (var (k, v) in map)
                        if (Enum.TryParse<EditorTool>(k, out var tool) && v.Deserialize<Annotation>(AnnotationJson.Options) is { } a)
                            _styles[tool] = a;
            }
        }
        catch (Exception ex) { Log.Error("Editor styles unreadable; using defaults", ex); _styles.Clear(); }
    }

    private static void Save()
    {
        try
        {
            var map = _styles!.ToDictionary(kv => kv.Key.ToString(), kv => JsonSerializer.SerializeToElement(kv.Value, AnnotationJson.Options));
            File.WriteAllText(FilePath, JsonSerializer.Serialize(map));
        }
        catch (Exception ex) { Log.Error("Saving editor styles", ex); }
    }
}
