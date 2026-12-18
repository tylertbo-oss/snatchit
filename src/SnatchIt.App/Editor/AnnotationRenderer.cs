using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using SnatchIt.Core.Annotations;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;
using SnatchIt.App.Capture;

namespace SnatchIt.App.Editor;

/// <summary>
/// Draws annotations with WPF in image-pixel coordinates. The same code renders the editor canvas
/// and the flattened export, so what you see is exactly what gets saved.
/// </summary>
public static class AnnotationRenderer
{
    public static Color ToColor(ArgbColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);
    public static ArgbColor ToArgb(Color c) => new(c.A, c.R, c.G, c.B);
    private static Point P(PointD p) => new(p.X, p.Y);
    private static Rect R(RectD r) => new(r.X, r.Y, Math.Max(0, r.Width), Math.Max(0, r.Height));

    private static Brush? BrushOf(ArgbColor c)
    {
        if (c.A == 0) return null;
        var b = new SolidColorBrush(ToColor(c));
        b.Freeze();
        return b;
    }

    private static Pen? PenOf(ArgbColor c, double thickness, bool dashed = false, PenLineCap cap = PenLineCap.Round)
    {
        if (c.A == 0 || thickness <= 0) return null;
        var pen = new Pen(BrushOf(c), thickness) { StartLineCap = cap, EndLineCap = cap, LineJoin = PenLineJoin.Round };
        if (dashed) pen.DashStyle = new DashStyle(new[] { 2.5, 2.0 }, 0) { };
        pen.DashCap = PenLineCap.Flat;
        pen.Freeze();
        return pen;
    }

    /// <summary>Draws one annotation. When <paramref name="shadowPass"/> is true only its silhouette is drawn (for the shadow layer).</summary>
    public static void Draw(DrawingContext dc, Annotation a, AnnotationDocument doc, double pixelsPerDip, bool shadowPass = false, ImageSource? under = null)
    {
        if (shadowPass && !a.Shadow) return;
        if (a.Opacity < 1) dc.PushOpacity(Math.Clamp(a.Opacity, 0.05, 1));
        switch (a)
        {
            case ArrowAnnotation arrow: DrawArrow(dc, arrow, shadowPass); break;
            case HighlightAnnotation h: DrawHighlight(dc, h); break;
            case ShapeAnnotation s: DrawShape(dc, s, shadowPass); break;
            case TextAnnotation t: DrawText(dc, t, pixelsPerDip, shadowPass); break;
            case StepMarkerAnnotation m: DrawStep(dc, m, doc, pixelsPerDip, shadowPass); break;
            case FreehandAnnotation f: DrawFreehand(dc, f, shadowPass); break;
            case SpotlightAnnotation sp when !shadowPass: DrawSpotlight(dc, sp, doc); break;
            case StampAnnotation st: DrawStamp(dc, st); break;
            case MagnifyAnnotation mg: DrawLens(dc, mg, doc, under); break;
            case RedactionAnnotation: break; // applied to the pixels underneath, see AnnotationDocument.ApplyRedactions
        }
        if (a.Opacity < 1) dc.Pop();
    }

    private static ArgbColor Silhouette(ArgbColor c) => c.A == 0 ? c : new ArgbColor(c.A, 0, 0, 0);

    // ---------- arrows ----------

    public static Geometry ArrowGeometry(ArrowAnnotation a, out Geometry? startHead, out Geometry? endHead, out bool startFilled, out bool endFilled)
    {
        var s = P(a.Start); var e = P(a.End);
        double t = Math.Max(1, a.Thickness);
        double headLen = Math.Max(10, t * 3.2), headWidth = Math.Max(8, t * 2.6);
        startHead = endHead = null;
        startFilled = a.StartHead == ArrowHead.Filled;
        endFilled = a.EndHead == ArrowHead.Filled;

        // Direction at each end (tangent of the curve when curved).
        Vector dirEnd = a.Curved ? e - P(a.Control) : e - s;
        Vector dirStart = a.Curved ? s - P(a.Control) : s - e;
        if (dirEnd.Length < 0.001) dirEnd = new Vector(1, 0);
        if (dirStart.Length < 0.001) dirStart = new Vector(-1, 0);
        dirEnd.Normalize(); dirStart.Normalize();

        // Shorten the shaft under filled heads so the line doesn't poke through the tip.
        Point shaftEnd = a.EndHead == ArrowHead.Filled ? e - dirEnd * headLen * 0.8 : e;
        Point shaftStart = a.StartHead == ArrowHead.Filled ? s - dirStart * headLen * 0.8 : s;

        Geometry shaft;
        if (a.Curved)
        {
            var fig = new PathFigure { StartPoint = shaftStart, IsFilled = false };
            fig.Segments.Add(new QuadraticBezierSegment(P(a.Control), shaftEnd, true));
            shaft = new PathGeometry(new[] { fig });
        }
        else shaft = new LineGeometry(shaftStart, shaftEnd);

        if (a.EndHead != ArrowHead.None) endHead = Head(e, dirEnd, headLen, headWidth, a.EndHead == ArrowHead.Filled);
        if (a.StartHead != ArrowHead.None) startHead = Head(s, dirStart, headLen, headWidth, a.StartHead == ArrowHead.Filled);
        return shaft;
    }

    private static Geometry Head(Point tip, Vector dir, double len, double width, bool filled)
    {
        var normal = new Vector(-dir.Y, dir.X);
        var back = tip - dir * len;
        var fig = new PathFigure { StartPoint = back + normal * width / 2, IsClosed = filled, IsFilled = filled };
        fig.Segments.Add(new LineSegment(tip, true));
        fig.Segments.Add(new LineSegment(back - normal * width / 2, true));
        if (filled) fig.Segments.Add(new LineSegment(tip - dir * len * 0.72, true));
        var g = new PathGeometry(new[] { fig });
        g.Freeze();
        return g;
    }

    private static void DrawArrow(DrawingContext dc, ArrowAnnotation a, bool shadow)
    {
        var color = shadow ? Silhouette(a.Stroke) : a.Stroke;
        var shaft = ArrowGeometry(a, out var sh, out var eh, out bool sf, out bool ef);
        dc.DrawGeometry(null, PenOf(color, a.Thickness, a.Dashed), shaft);
        var brush = BrushOf(color);
        var headPen = PenOf(color, Math.Max(1, a.Thickness * 0.9));
        var fillPen = PenOf(color, Math.Max(1, a.Thickness * 0.35));
        if (eh != null) dc.DrawGeometry(ef ? brush : null, ef ? fillPen : headPen, eh);
        if (sh != null) dc.DrawGeometry(sf ? brush : null, sf ? fillPen : headPen, sh);
    }

    // ---------- shapes ----------

    private static void DrawShape(DrawingContext dc, ShapeAnnotation s, bool shadow)
    {
        var r = R(s.Rect);
        var fill = BrushOf(shadow ? Silhouette(s.Fill) : s.Fill);
        var pen = PenOf(shadow ? Silhouette(s.Stroke) : s.Stroke, s.Thickness, s.Dashed);
        // Keep the stroke inside the rectangle the user drew.
        double inset = pen != null ? s.Thickness / 2 : 0;
        var ri = r.Width > 2 * inset && r.Height > 2 * inset ? new Rect(r.X + inset, r.Y + inset, r.Width - 2 * inset, r.Height - 2 * inset) : r;
        if (s.Shape == ShapeKind.Ellipse)
            dc.DrawEllipse(fill, pen, new Point(ri.X + ri.Width / 2, ri.Y + ri.Height / 2), ri.Width / 2, ri.Height / 2);
        else
            dc.DrawRoundedRectangle(fill, pen, ri, s.CornerRadius, s.CornerRadius);
    }

    private static void DrawHighlight(DrawingContext dc, HighlightAnnotation h)
    {
        // Multiply-like look: a translucent fill that keeps text legible.
        var r = R(h.Rect);
        dc.DrawRoundedRectangle(BrushOf(h.Fill), PenOf(h.Stroke, h.Thickness), r, h.CornerRadius, h.CornerRadius);
    }

    // ---------- text ----------

    public static FormattedText Format(TextAnnotation t, double pixelsPerDip, Brush? fg = null)
    {
        var ft = new FormattedText(
            string.IsNullOrEmpty(t.Text) ? " " : t.Text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily(t.FontFamily), t.Italic ? FontStyles.Italic : FontStyles.Normal, t.Bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
            Math.Max(4, t.FontSize),
            fg ?? BrushOf(t.Foreground) ?? Brushes.Transparent,
            pixelsPerDip);
        if (t.MaxWidth > 0) ft.MaxTextWidth = t.MaxWidth;
        ft.TextAlignment = TextAlignment.Left;
        return ft;
    }

    /// <summary>Updates the stored text size (needed for hit-testing and the selection box).</summary>
    public static void Measure(TextAnnotation t, double pixelsPerDip)
    {
        var ft = Format(t, pixelsPerDip);
        t.MeasuredWidth = Math.Ceiling(Math.Max(ft.WidthIncludingTrailingWhitespace, t.FontSize * 0.5));
        t.MeasuredHeight = Math.Ceiling(ft.Height);
    }

    private static void DrawText(DrawingContext dc, TextAnnotation t, double pixelsPerDip, bool shadow)
    {
        Measure(t, pixelsPerDip);
        var box = R(t.Box);
        var fillColor = shadow ? Silhouette(t.Fill) : t.Fill;
        var fill = BrushOf(fillColor);
        var pen = PenOf(shadow ? Silhouette(t.Stroke) : t.Stroke, t.Thickness);

        if (t.CalloutTarget is { } target && fill != null)
        {
            // Callout tail: a triangle from the box toward the target, drawn under the box.
            var c = new Point(box.X + box.Width / 2, box.Y + box.Height / 2);
            var tp = P(target);
            var dir = tp - c;
            if (dir.Length > 1)
            {
                dir.Normalize();
                var n = new Vector(-dir.Y, dir.X);
                double w = Math.Min(box.Width, box.Height) * 0.35;
                var fig = new PathFigure { StartPoint = c + n * w, IsClosed = true, IsFilled = true };
                fig.Segments.Add(new LineSegment(tp, true));
                fig.Segments.Add(new LineSegment(c - n * w, true));
                dc.DrawGeometry(fill, pen, new PathGeometry(new[] { fig }));
            }
        }
        if (fill != null || pen != null) dc.DrawRoundedRectangle(fill, pen, box, t.CornerRadius, t.CornerRadius);
        if (shadow)
        {
            if (fill == null) dc.DrawText(Format(t, pixelsPerDip, Brushes.Black), new Point(box.X + t.Padding, box.Y + t.Padding));
            return;
        }
        dc.DrawText(Format(t, pixelsPerDip), new Point(box.X + t.Padding, box.Y + t.Padding));
    }

    // ---------- step markers ----------

    private static void DrawStep(DrawingContext dc, StepMarkerAnnotation m, AnnotationDocument doc, double pixelsPerDip, bool shadow)
    {
        var fill = BrushOf(shadow ? Silhouette(m.Fill) : m.Fill) ?? Brushes.Black;
        var pen = PenOf(shadow ? Silhouette(m.Stroke) : m.Stroke, m.Thickness);
        var c = P(m.Center);
        double r = m.Size / 2;
        switch (m.Style)
        {
            case StepMarkerStyle.Square:
                dc.DrawRoundedRectangle(fill, pen, new Rect(c.X - r, c.Y - r, m.Size, m.Size), m.Size * 0.18, m.Size * 0.18);
                break;
            case StepMarkerStyle.Teardrop:
            {
                // A map-pin shape pointing down-left at the step's anchor.
                var fig = new PathFigure { StartPoint = new Point(c.X - r, c.Y + r), IsClosed = true, IsFilled = true };
                fig.Segments.Add(new LineSegment(new Point(c.X - r, c.Y), true));
                fig.Segments.Add(new ArcSegment(new Point(c.X, c.Y + r), new Size(r, r), 0, true, SweepDirection.Clockwise, true));
                dc.DrawGeometry(fill, pen, new PathGeometry(new[] { fig }));
                break;
            }
            default:
                dc.DrawEllipse(fill, pen, c, r, r);
                break;
        }
        if (shadow) return;
        string label = doc.FormatStep(m.Number);
        double fontSize = m.Size * (label.Length <= 1 ? 0.55 : label.Length == 2 ? 0.48 : 0.38);
        var ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), fontSize, BrushOf(m.Foreground) ?? Brushes.White, pixelsPerDip);
        dc.DrawText(ft, new Point(c.X - ft.Width / 2, c.Y - ft.Height / 2));
        if (!string.IsNullOrWhiteSpace(m.Label))
        {
            var lt = new FormattedText(m.Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), m.Size * 0.45, BrushOf(m.Foreground) ?? Brushes.White, pixelsPerDip);
            var box = new Rect(c.X + r + 4, c.Y - lt.Height / 2 - 4, lt.Width + 12, lt.Height + 8);
            dc.DrawRoundedRectangle(fill, null, box, 4, 4);
            dc.DrawText(lt, new Point(box.X + 6, box.Y + 4));
        }
    }

    // ---------- freehand ----------

    public static Geometry FreehandGeometry(FreehandAnnotation f)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            if (f.Points.Count > 0)
            {
                ctx.BeginFigure(P(f.Points[0]), false, false);
                if (f.Points.Count == 1) ctx.LineTo(P(f.Points[0]) + new Vector(0.01, 0), true, true);
                // Smooth with midpoint quadratic segments.
                for (int i = 1; i < f.Points.Count - 1; i++)
                {
                    var mid = new Point((f.Points[i].X + f.Points[i + 1].X) / 2, (f.Points[i].Y + f.Points[i + 1].Y) / 2);
                    ctx.QuadraticBezierTo(P(f.Points[i]), mid, true, true);
                }
                if (f.Points.Count > 1) ctx.LineTo(P(f.Points[^1]), true, true);
            }
        }
        g.Freeze();
        return g;
    }

    private static void DrawFreehand(DrawingContext dc, FreehandAnnotation f, bool shadow)
    {
        var color = shadow ? Silhouette(f.Stroke) : f.Stroke;
        if (f.IsMarker) color = color.WithAlpha((byte)Math.Min((int)color.A, 120));
        dc.DrawGeometry(null, PenOf(color, f.Thickness, cap: f.IsMarker ? PenLineCap.Square : PenLineCap.Round), FreehandGeometry(f));
    }

    // ---------- spotlight ----------

    private static void DrawSpotlight(DrawingContext dc, SpotlightAnnotation s, AnnotationDocument doc)
    {
        var all = new RectangleGeometry(new Rect(0, 0, doc.ImageWidth, doc.ImageHeight));
        Geometry hole = s.Shape == ShapeKind.Ellipse
            ? new EllipseGeometry(R(s.Rect))
            : new RectangleGeometry(R(s.Rect), 6, 6);
        var dim = s.Fill.WithAlpha(s.DimAlpha);
        dc.DrawGeometry(BrushOf(dim), null, new CombinedGeometry(GeometryCombineMode.Exclude, all, hole));
    }

    // ---------- stamps ----------

    // Symbols on a 24 × 24 grid. Open ones are stroked, closed ones filled.
    private static readonly Dictionary<StampKind, (string Data, bool Filled)> Symbols = new()
    {
        [StampKind.Check] = ("M6.8,12.6 L10.4,16.2 L17.4,8.4", false),
        [StampKind.Cross] = ("M8,8 L16,16 M16,8 L8,16", false),
        [StampKind.Question] = ("M8.9,9.4 A3.2,3.2 0 1 1 12.9,12.4 C12.2,12.8 12,13.2 12,14.2 M12,17.4 L12,17.45", false),
        [StampKind.Exclamation] = ("M12,6.6 L12,13.2 M12,17.2 L12,17.25", false),
        [StampKind.Info] = ("M12,11 L12,17.2 M12,7 L12,7.05", false),
        [StampKind.Star] = ("M12,2 L15,8.6 L22.2,9.4 L16.8,14.2 L18.3,21.3 L12,17.7 L5.7,21.3 L7.2,14.2 L1.8,9.4 L9,8.6 Z", true),
        [StampKind.Heart] = ("M12,21 C5,15.6 2,12.4 2,8.4 C2,5.2 4.4,3 7.2,3 C9.2,3 11,4.2 12,6 C13,4.2 14.8,3 16.8,3 C19.6,3 22,5.2 22,8.4 C22,12.4 19,15.6 12,21 Z", true),
        [StampKind.Pointer] = ("M6,2 L6,19.4 L10.3,15.5 L13.1,21.9 L16,20.6 L13.2,14.4 L18.8,14 Z", true),
    };

    private static void DrawStamp(DrawingContext dc, StampAnnotation s)
    {
        var (data, filled) = Symbols[s.Kind];
        var fill = BrushOf(s.Fill);
        dc.PushTransform(new MatrixTransform(s.Size / 24, 0, 0, s.Size / 24, s.Center.X - s.Size / 2, s.Center.Y - s.Size / 2));
        if (filled) dc.DrawGeometry(fill, PenOf(s.Stroke, 1.4), Geometry.Parse(data));
        else
        {
            dc.DrawEllipse(fill, PenOf(s.Stroke, 1.4), new Point(12, 12), 11.2, 11.2);
            dc.DrawGeometry(null, PenOf(s.Stroke, 2.6), Geometry.Parse(data));
        }
        dc.Pop();
    }

    // ---------- lens ----------

    private static void DrawLens(DrawingContext dc, MagnifyAnnotation m, AnnotationDocument doc, ImageSource? under)
    {
        var c = P(m.Center);
        double r = m.Size / 2;
        Geometry glass = m.Shape == ShapeKind.Ellipse ? new EllipseGeometry(c, r, r) : new RectangleGeometry(R(m.Bounds), 10, 10);
        dc.DrawGeometry(Brushes.DimGray, null, glass); // past the edge of the picture
        if (under != null)
        {
            dc.PushClip(glass);
            dc.PushTransform(new ScaleTransform(m.Zoom, m.Zoom, c.X, c.Y));
            dc.DrawImage(under, new Rect(0, 0, doc.ImageWidth, doc.ImageHeight));
            dc.Pop();
            dc.Pop();
        }
        dc.DrawGeometry(null, PenOf(m.Stroke, m.Thickness), glass);
    }

    // ---------- whole document ----------

    /// <summary>The shadow effect shared by the editor and export.</summary>
    public static Effect ShadowEffect() => new DropShadowEffect { BlurRadius = 8, ShadowDepth = 3, Direction = 315, Opacity = 0.45, Color = Colors.Black, RenderingBias = RenderingBias.Quality };

    /// <summary>Flattens the base image, redactions and annotations into one bitmap at full resolution.</summary>
    public static PixelBuffer Flatten(PixelBuffer baseImage, AnnotationDocument doc)
    {
        var redacted = doc.Items.OfType<RedactionAnnotation>().Any() ? doc.ApplyRedactions(baseImage) : baseImage;
        if (doc.Items.All(a => a is RedactionAnnotation)) return redacted;

        int w = baseImage.Width, h = baseImage.Height;
        var root = new ContainerVisual();
        var bg = new DrawingVisual();
        var under = redacted.ToBitmapSource();
        using (var dc = bg.RenderOpen()) dc.DrawImage(under, new Rect(0, 0, w, h));
        root.Children.Add(bg);

        // Each annotation renders its own shadow just beneath itself, preserving stacking order.
        foreach (var a in doc.Items)
        {
            if (a is RedactionAnnotation) continue;
            if (a.Shadow)
            {
                var sv = new DrawingVisual { Effect = ShadowEffect() };
                RenderOptions.SetBitmapScalingMode(sv, BitmapScalingMode.HighQuality);
                using (var dc = sv.RenderOpen()) Draw(dc, a, doc, 1.0, under: under);
                root.Children.Add(sv);
            }
            else
            {
                var v = new DrawingVisual();
                RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.HighQuality);
                using (var dc = v.RenderOpen()) Draw(dc, a, doc, 1.0, under: under);
                root.Children.Add(v);
            }
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(root);
        return new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0).ToPixelBuffer();
    }
}
