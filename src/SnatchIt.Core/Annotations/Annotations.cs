using System.Text.Json;
using System.Text.Json.Serialization;
using SnatchIt.Core.Geometry;

namespace SnatchIt.Core.Annotations;

public enum ArrowHead { None, Filled, Open }

public enum ShapeKind { Rectangle, Ellipse }

public enum RedactionMode { Pixelate, Blur }

public enum StepMarkerStyle { Circle, Square, Teardrop }

public enum StepNumbering { Numbers, UpperLetters, LowerLetters, Roman }

/// <summary>Base class for every editable annotation on a capture. Coordinates are image pixels.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ArrowAnnotation), "arrow")]
[JsonDerivedType(typeof(ShapeAnnotation), "shape")]
[JsonDerivedType(typeof(HighlightAnnotation), "highlight")]
[JsonDerivedType(typeof(TextAnnotation), "text")]
[JsonDerivedType(typeof(StepMarkerAnnotation), "step")]
[JsonDerivedType(typeof(RedactionAnnotation), "redact")]
[JsonDerivedType(typeof(FreehandAnnotation), "freehand")]
[JsonDerivedType(typeof(SpotlightAnnotation), "spotlight")]
[JsonDerivedType(typeof(StampAnnotation), "stamp")]
[JsonDerivedType(typeof(MagnifyAnnotation), "magnify")]
public abstract class Annotation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public ArgbColor Stroke { get; set; } = ArgbColor.Red;
    public ArgbColor Fill { get; set; } = ArgbColor.Transparent;
    public double Thickness { get; set; } = 4;
    public double Opacity { get; set; } = 1;
    public bool Shadow { get; set; } = true;
    public bool Locked { get; set; }

    [JsonIgnore] public abstract RectD Bounds { get; }

    /// <summary>Returns true when the point is on (or inside, for filled items) the annotation.</summary>
    public abstract bool HitTest(PointD p, double tolerance);

    public abstract void Translate(double dx, double dy);

    /// <summary>Maps every coordinate through f (used for crop, scale and rotate).</summary>
    public abstract void Transform(Func<PointD, PointD> f, double scale);

    public Annotation Clone()
    {
        var json = JsonSerializer.Serialize(this, AnnotationJson.Options);
        var copy = JsonSerializer.Deserialize<Annotation>(json, AnnotationJson.Options)!;
        return copy;
    }

    public Annotation CloneWithNewId()
    {
        var c = Clone();
        c.Id = Guid.NewGuid();
        return c;
    }

    protected static RectD TransformRect(RectD r, Func<PointD, PointD> f)
        => RectD.FromPoints(f(new PointD(r.Left, r.Top)), f(new PointD(r.Right, r.Bottom)));
}

public sealed class ArrowAnnotation : Annotation
{
    public PointD Start { get; set; }
    public PointD End { get; set; }
    public ArrowHead StartHead { get; set; } = ArrowHead.None;
    public ArrowHead EndHead { get; set; } = ArrowHead.Filled;
    /// <summary>When true the arrow is drawn as a quadratic curve bending through <see cref="Control"/>.</summary>
    public bool Curved { get; set; }
    public PointD Control { get; set; }
    public bool Dashed { get; set; }

    public override RectD Bounds
    {
        get
        {
            var r = RectD.FromPoints(Start, End);
            if (Curved) r = r.Union(new RectD(Control.X, Control.Y, 0, 0));
            return r.Inflate(Thickness * 2);
        }
    }

    public override bool HitTest(PointD p, double tolerance)
    {
        double tol = tolerance + Thickness / 2;
        if (!Curved) return GeometryMath.DistanceToSegment(p, Start, End) <= tol;
        // sample the curve
        PointD prev = Start;
        for (int i = 1; i <= 24; i++)
        {
            double t = i / 24.0;
            var pt = QuadPoint(t);
            if (GeometryMath.DistanceToSegment(p, prev, pt) <= tol) return true;
            prev = pt;
        }
        return false;
    }

    public PointD QuadPoint(double t)
    {
        double u = 1 - t;
        return new PointD(u * u * Start.X + 2 * u * t * Control.X + t * t * End.X, u * u * Start.Y + 2 * u * t * Control.Y + t * t * End.Y);
    }

    public override void Translate(double dx, double dy) { Start = Start.Offset(dx, dy); End = End.Offset(dx, dy); Control = Control.Offset(dx, dy); }

    public override void Transform(Func<PointD, PointD> f, double scale) { Start = f(Start); End = f(End); Control = f(Control); Thickness *= scale; }
}

public class ShapeAnnotation : Annotation
{
    public ShapeKind Shape { get; set; } = ShapeKind.Rectangle;
    public RectD Rect { get; set; }
    public double CornerRadius { get; set; }
    public bool Dashed { get; set; }

    public override RectD Bounds => Rect.Inflate(Thickness);

    public override bool HitTest(PointD p, double tolerance)
    {
        double tol = tolerance + Thickness / 2;
        bool filled = Fill.A > 0;
        if (Shape == ShapeKind.Rectangle)
        {
            if (!Rect.Inflate(tol).Contains(p)) return false;
            if (filled) return true;
            return !Rect.Inflate(-tol).Contains(p) || Rect.Width < tol * 2 || Rect.Height < tol * 2;
        }
        double rx = Rect.Width / 2, ry = Rect.Height / 2;
        if (rx < 1 || ry < 1) return Rect.Inflate(tol).Contains(p);
        var c = Rect.Center;
        double nx = (p.X - c.X) / rx, ny = (p.Y - c.Y) / ry;
        double d = Math.Sqrt(nx * nx + ny * ny);
        if (filled) return d <= 1 + tol / Math.Min(rx, ry);
        return Math.Abs(d - 1) * Math.Min(rx, ry) <= tol;
    }

    public override void Translate(double dx, double dy) => Rect = Rect.Offset(dx, dy);

    public override void Transform(Func<PointD, PointD> f, double scale) { Rect = TransformRect(Rect, f); Thickness *= scale; CornerRadius *= scale; }
}

/// <summary>Semi-transparent marker-pen rectangle that keeps text underneath readable.</summary>
public sealed class HighlightAnnotation : ShapeAnnotation
{
    public HighlightAnnotation()
    {
        Fill = ArgbColor.Yellow.WithAlpha(110);
        Stroke = ArgbColor.Transparent;
        Thickness = 0;
        Shadow = false;
    }

    public override bool HitTest(PointD p, double tolerance) => Rect.Inflate(tolerance).Contains(p);
}

public sealed class TextAnnotation : Annotation
{
    public PointD Position { get; set; }
    public string Text { get; set; } = "Text";
    public string FontFamily { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 20;
    public bool Bold { get; set; } = true;
    public bool Italic { get; set; }
    public ArgbColor Foreground { get; set; } = ArgbColor.White;
    public double Padding { get; set; } = 8;
    public double CornerRadius { get; set; } = 6;
    /// <summary>Optional wrap width; 0 = no wrap.</summary>
    public double MaxWidth { get; set; }
    /// <summary>Size measured by the renderer (stored so hit-testing works without a text engine).</summary>
    public double MeasuredWidth { get; set; } = 80;
    public double MeasuredHeight { get; set; } = 30;
    /// <summary>Optional callout tail target; when set a pointer is drawn from the box to this point.</summary>
    public PointD? CalloutTarget { get; set; }

    public TextAnnotation()
    {
        Fill = ArgbColor.Red;
        Stroke = ArgbColor.Transparent;
        Thickness = 0;
    }

    [JsonIgnore] public RectD Box => new(Position.X, Position.Y, MeasuredWidth + Padding * 2, MeasuredHeight + Padding * 2);

    public override RectD Bounds => CalloutTarget is { } t ? Box.Union(new RectD(t.X, t.Y, 0, 0)) : Box;

    public override bool HitTest(PointD p, double tolerance) => Box.Inflate(tolerance).Contains(p) ||
        (CalloutTarget is { } t && GeometryMath.DistanceToSegment(p, Box.Center, t) <= tolerance + 4);

    public override void Translate(double dx, double dy)
    {
        Position = Position.Offset(dx, dy);
        if (CalloutTarget is { } t) CalloutTarget = t.Offset(dx, dy);
    }

    public override void Transform(Func<PointD, PointD> f, double scale)
    {
        // Text is never rotated: keep the box centred on the transformed centre and scale its size.
        var center = f(Box.Center);
        if (CalloutTarget is { } t) CalloutTarget = f(t);
        FontSize *= scale; Padding *= scale; CornerRadius *= scale; MeasuredWidth *= scale; MeasuredHeight *= scale; MaxWidth *= scale;
        var box = Box;
        Position = new PointD(center.X - box.Width / 2, center.Y - box.Height / 2);
    }
}

/// <summary>A numbered badge. Numbers are assigned automatically by <see cref="AnnotationDocument.RenumberSteps"/>.</summary>
public sealed class StepMarkerAnnotation : Annotation
{
    public PointD Center { get; set; }
    public double Size { get; set; } = 36;
    public int Number { get; set; } = 1;
    public StepMarkerStyle Style { get; set; } = StepMarkerStyle.Circle;
    public ArgbColor Foreground { get; set; } = ArgbColor.White;
    /// <summary>Optional short label drawn next to the badge.</summary>
    public string? Label { get; set; }

    public StepMarkerAnnotation()
    {
        Fill = ArgbColor.Red;
        Stroke = ArgbColor.White;
        Thickness = 2;
    }

    public override RectD Bounds => new(Center.X - Size / 2, Center.Y - Size / 2, Size, Size);

    public override bool HitTest(PointD p, double tolerance) => p.DistanceTo(Center) <= Size / 2 + tolerance;

    public override void Translate(double dx, double dy) => Center = Center.Offset(dx, dy);

    public override void Transform(Func<PointD, PointD> f, double scale) { Center = f(Center); Size *= scale; Thickness *= scale; }
}

/// <summary>Obscures sensitive content. Applied to pixels at render/flatten time.</summary>
public sealed class RedactionAnnotation : Annotation
{
    public RectD Rect { get; set; }
    public RedactionMode Mode { get; set; } = RedactionMode.Pixelate;
    /// <summary>Block size for pixelate, radius for blur (image pixels).</summary>
    public int Strength { get; set; } = 12;

    public RedactionAnnotation()
    {
        Stroke = ArgbColor.Transparent;
        Thickness = 0;
        Shadow = false;
    }

    public override RectD Bounds => Rect;

    public override bool HitTest(PointD p, double tolerance) => Rect.Inflate(tolerance).Contains(p);

    public override void Translate(double dx, double dy) => Rect = Rect.Offset(dx, dy);

    public override void Transform(Func<PointD, PointD> f, double scale) { Rect = TransformRect(Rect, f); Strength = Math.Max(2, (int)Math.Round(Strength * scale)); }
}

public sealed class FreehandAnnotation : Annotation
{
    public List<PointD> Points { get; set; } = new();
    public bool IsMarker { get; set; }

    public override RectD Bounds
    {
        get
        {
            if (Points.Count == 0) return default;
            double l = Points.Min(p => p.X), t = Points.Min(p => p.Y), r = Points.Max(p => p.X), b = Points.Max(p => p.Y);
            return RectD.FromLTRB(l, t, r, b).Inflate(Thickness);
        }
    }

    public override bool HitTest(PointD p, double tolerance)
    {
        double tol = tolerance + Thickness / 2;
        for (int i = 1; i < Points.Count; i++)
            if (GeometryMath.DistanceToSegment(p, Points[i - 1], Points[i]) <= tol) return true;
        return Points.Count == 1 && p.DistanceTo(Points[0]) <= tol;
    }

    public override void Translate(double dx, double dy) => Points = Points.Select(p => p.Offset(dx, dy)).ToList();

    public override void Transform(Func<PointD, PointD> f, double scale) { Points = Points.Select(f).ToList(); Thickness *= scale; }
}

/// <summary>Dims everything outside the rectangle to draw attention to it.</summary>
public sealed class SpotlightAnnotation : Annotation
{
    public RectD Rect { get; set; }
    public ShapeKind Shape { get; set; } = ShapeKind.Rectangle;
    public byte DimAlpha { get; set; } = 140;

    public SpotlightAnnotation()
    {
        Stroke = ArgbColor.Transparent;
        Fill = ArgbColor.Black;
        Thickness = 0;
        Shadow = false;
    }

    public override RectD Bounds => Rect;

    public override bool HitTest(PointD p, double tolerance)
    {
        var outer = Rect.Inflate(tolerance);
        var inner = Rect.Inflate(-tolerance);
        return outer.Contains(p) && !inner.Contains(p);
    }

    public override void Translate(double dx, double dy) => Rect = Rect.Offset(dx, dy);

    public override void Transform(Func<PointD, PointD> f, double scale) => Rect = TransformRect(Rect, f);
}

public enum StampKind { Check, Cross, Question, Exclamation, Star, Heart, Pointer, Info }

/// <summary>A ready-made symbol: a coloured badge (or a mouse pointer) dropped onto the capture.</summary>
public sealed class StampAnnotation : Annotation
{
    public PointD Center { get; set; }
    public double Size { get; set; } = 64;
    public StampKind Kind { get; set; } = StampKind.Check;

    public StampAnnotation() { Fill = ArgbColor.FromRgb(0x1F, 0xA8, 0x5B); Stroke = ArgbColor.White; Thickness = 3; }

    public override RectD Bounds => new(Center.X - Size / 2, Center.Y - Size / 2, Size, Size);
    public override bool HitTest(PointD p, double tolerance) => Bounds.Inflate(tolerance).Contains(p);
    public override void Translate(double dx, double dy) => Center = Center.Offset(dx, dy);
    public override void Transform(Func<PointD, PointD> f, double scale) { Center = f(Center); Size *= scale; Thickness *= scale; }
}

/// <summary>A lens that enlarges whatever is underneath it. It shows the image after any blur, so it can't reveal hidden content.</summary>
public sealed class MagnifyAnnotation : Annotation
{
    public PointD Center { get; set; }
    public double Size { get; set; } = 180;
    public double Zoom { get; set; } = 2;
    public ShapeKind Shape { get; set; } = ShapeKind.Ellipse;

    public MagnifyAnnotation() { Stroke = ArgbColor.White; Thickness = 5; }

    public override RectD Bounds => new(Center.X - Size / 2, Center.Y - Size / 2, Size, Size);
    public override bool HitTest(PointD p, double tolerance) => Shape == ShapeKind.Ellipse ? p.DistanceTo(Center) <= Size / 2 + tolerance : Bounds.Inflate(tolerance).Contains(p);
    public override void Translate(double dx, double dy) => Center = Center.Offset(dx, dy);
    public override void Transform(Func<PointD, PointD> f, double scale) { Center = f(Center); Size *= scale; Thickness *= scale; }
}

public static class AnnotationJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
