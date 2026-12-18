using System.Text.Json;
using SnatchIt.Core.Geometry;

namespace SnatchIt.Core.Annotations;

/// <summary>Ready-made looks for each tool, and how to put a look onto an existing annotation.</summary>
public static class QuickStyles
{
    public static readonly ArgbColor Red = ArgbColor.Parse("#F0342C"), Orange = ArgbColor.Parse("#FF8A00"), Yellow = ArgbColor.Parse("#FFD21F"),
        Green = ArgbColor.Parse("#1FA85B"), Blue = ArgbColor.Parse("#1877F2"), Purple = ArgbColor.Parse("#7A4BE0"), Pink = ArgbColor.Parse("#EC2A8B"),
        Ink = ArgbColor.Parse("#1E2430"), White = ArgbColor.White;

    public static IReadOnlyList<Annotation> Arrows() => new Annotation[]
    {
        new ArrowAnnotation { Stroke = Red, Thickness = 8 },
        new ArrowAnnotation { Stroke = Yellow, Thickness = 8 },
        new ArrowAnnotation { Stroke = Blue, Thickness = 8 },
        new ArrowAnnotation { Stroke = Red, Thickness = 4, EndHead = ArrowHead.Open },
        new ArrowAnnotation { Stroke = Ink, Thickness = 4 },
        new ArrowAnnotation { Stroke = White, Thickness = 8 },
        new ArrowAnnotation { Stroke = Red, Thickness = 5, Dashed = true },
        new ArrowAnnotation { Stroke = Blue, Thickness = 5, StartHead = ArrowHead.Filled },
        new ArrowAnnotation { Stroke = Green, Thickness = 8 },
    };

    private static TextAnnotation Box(ArgbColor fill, ArgbColor text, double corner = 8, ArgbColor? border = null, double borderWidth = 0) => new()
    {
        Fill = fill, Foreground = text, CornerRadius = corner, Stroke = border ?? ArgbColor.Transparent, Thickness = borderWidth, FontSize = 22, Padding = 12, Text = "",
    };

    public static IReadOnlyList<Annotation> Callouts() => new Annotation[]
    {
        Box(Red, White), Box(Yellow, Ink), Box(Blue, White),
        Box(White, Ink, border: Ink, borderWidth: 2), Box(Ink, White), Box(Green, White),
        Box(White, Red, 2, Red, 3), Box(Purple, White, 18), Box(Orange, Ink, 18),
    };

    private static TextAnnotation Plain(ArgbColor color, double size = 28, bool bold = true, string font = "Segoe UI") => new()
    {
        Fill = ArgbColor.Transparent, Stroke = ArgbColor.Transparent, Thickness = 0, Foreground = color, FontSize = size, Bold = bold, FontFamily = font, Padding = 4, Shadow = false, Text = "",
    };

    public static IReadOnlyList<Annotation> Texts() => new Annotation[]
    {
        Plain(Red), Plain(Ink), Plain(White).With(t => t.Shadow = true),
        Plain(Blue), Plain(Ink, 22, false), Plain(Ink, 20, false, "Consolas"),
        Box(Yellow, Ink, 4), Box(Ink, White, 4), Box(White, Ink, 4),
    };

    public static IReadOnlyList<Annotation> Steps() => new Annotation[]
    {
        new StepMarkerAnnotation { Fill = Red, Size = 44 },
        new StepMarkerAnnotation { Fill = Blue, Size = 44 },
        new StepMarkerAnnotation { Fill = Green, Size = 44 },
        new StepMarkerAnnotation { Fill = Yellow, Foreground = Ink, Stroke = Ink, Size = 44 },
        new StepMarkerAnnotation { Fill = Ink, Size = 44 },
        new StepMarkerAnnotation { Fill = White, Foreground = Red, Stroke = Red, Thickness = 3, Size = 44 },
        new StepMarkerAnnotation { Fill = Red, Style = StepMarkerStyle.Square, Size = 44 },
        new StepMarkerAnnotation { Fill = Blue, Style = StepMarkerStyle.Teardrop, Size = 44 },
        new StepMarkerAnnotation { Fill = Purple, Style = StepMarkerStyle.Teardrop, Size = 44 },
    };

    public static IReadOnlyList<Annotation> Shapes() => new Annotation[]
    {
        new ShapeAnnotation { Stroke = Red, Thickness = 5, CornerRadius = 6 },
        new ShapeAnnotation { Stroke = Yellow, Thickness = 5, CornerRadius = 6 },
        new ShapeAnnotation { Stroke = Blue, Thickness = 5, CornerRadius = 6 },
        new ShapeAnnotation { Shape = ShapeKind.Ellipse, Stroke = Red, Thickness = 5 },
        new ShapeAnnotation { Shape = ShapeKind.Ellipse, Stroke = Blue, Thickness = 5 },
        new ShapeAnnotation { Stroke = Red, Thickness = 4, Dashed = true, CornerRadius = 6 },
        new ShapeAnnotation { Stroke = Red, Thickness = 3, Fill = Red.WithAlpha(50), CornerRadius = 6, Shadow = false },
        new ShapeAnnotation { Stroke = ArgbColor.Transparent, Thickness = 0, Fill = Ink, CornerRadius = 2, Shadow = false },
        new ShapeAnnotation { Stroke = ArgbColor.Transparent, Thickness = 0, Fill = White, CornerRadius = 2, Shadow = false },
    };

    public static IReadOnlyList<Annotation> Highlights() => new[] { Yellow, ArgbColor.Parse("#5BE37D"), ArgbColor.Parse("#FF7AB8"), ArgbColor.Parse("#5CC8FF"), ArgbColor.Parse("#FFA94D"), ArgbColor.Parse("#B79BFF") }
        .Select(c => (Annotation)new HighlightAnnotation { Fill = c.WithAlpha(115) }).ToList();

    public static IReadOnlyList<Annotation> Redactions() => new Annotation[]
    {
        new RedactionAnnotation { Mode = RedactionMode.Pixelate, Strength = 8 },
        new RedactionAnnotation { Mode = RedactionMode.Pixelate, Strength = 16 },
        new RedactionAnnotation { Mode = RedactionMode.Pixelate, Strength = 28 },
        new RedactionAnnotation { Mode = RedactionMode.Blur, Strength = 8 },
        new RedactionAnnotation { Mode = RedactionMode.Blur, Strength = 16 },
        new RedactionAnnotation { Mode = RedactionMode.Blur, Strength = 30 },
    };

    public static IReadOnlyList<Annotation> Pens() => new Annotation[]
    {
        new FreehandAnnotation { Stroke = Red, Thickness = 5, Shadow = false },
        new FreehandAnnotation { Stroke = Blue, Thickness = 5, Shadow = false },
        new FreehandAnnotation { Stroke = Ink, Thickness = 3, Shadow = false },
        new FreehandAnnotation { Stroke = Yellow, Thickness = 20, IsMarker = true, Shadow = false },
        new FreehandAnnotation { Stroke = ArgbColor.Parse("#5BE37D"), Thickness = 20, IsMarker = true, Shadow = false },
        new FreehandAnnotation { Stroke = ArgbColor.Parse("#FF7AB8"), Thickness = 20, IsMarker = true, Shadow = false },
    };

    public static IReadOnlyList<Annotation> Spotlights() => new Annotation[]
    {
        new SpotlightAnnotation { DimAlpha = 110 }, new SpotlightAnnotation { DimAlpha = 160 }, new SpotlightAnnotation { DimAlpha = 210 },
        new SpotlightAnnotation { DimAlpha = 110, Shape = ShapeKind.Ellipse }, new SpotlightAnnotation { DimAlpha = 160, Shape = ShapeKind.Ellipse }, new SpotlightAnnotation { DimAlpha = 210, Shape = ShapeKind.Ellipse },
    };

    public static IReadOnlyList<Annotation> Stamps() => new Annotation[]
    {
        new StampAnnotation { Kind = StampKind.Check, Fill = Green }, new StampAnnotation { Kind = StampKind.Cross, Fill = Red }, new StampAnnotation { Kind = StampKind.Exclamation, Fill = Orange },
        new StampAnnotation { Kind = StampKind.Question, Fill = Blue }, new StampAnnotation { Kind = StampKind.Info, Fill = Ink }, new StampAnnotation { Kind = StampKind.Star, Fill = Yellow },
        new StampAnnotation { Kind = StampKind.Heart, Fill = Pink }, new StampAnnotation { Kind = StampKind.Pointer, Fill = White, Stroke = Ink }, new StampAnnotation { Kind = StampKind.Pointer, Fill = Yellow, Stroke = Ink },
    };

    public static IReadOnlyList<Annotation> Lenses() => new Annotation[]
    {
        new MagnifyAnnotation { Zoom = 2 }, new MagnifyAnnotation { Zoom = 3 }, new MagnifyAnnotation { Zoom = 2, Stroke = Red },
        new MagnifyAnnotation { Zoom = 2, Shape = ShapeKind.Rectangle }, new MagnifyAnnotation { Zoom = 3, Shape = ShapeKind.Rectangle }, new MagnifyAnnotation { Zoom = 2, Shape = ShapeKind.Rectangle, Stroke = Ink },
    };

    private static T With<T>(this T o, Action<T> a) { a(o); return o; }

    /// <summary>Copies only the look (never position, size on the page, text or numbering) onto an annotation of the same kind.</summary>
    public static bool Apply(Annotation target, Annotation style)
    {
        if (target.GetType() != style.GetType()) return false;
        target.Stroke = style.Stroke; target.Fill = style.Fill; target.Thickness = style.Thickness; target.Opacity = style.Opacity; target.Shadow = style.Shadow;
        switch (target, style)
        {
            case (ArrowAnnotation t, ArrowAnnotation s): t.StartHead = s.StartHead; t.EndHead = s.EndHead; t.Dashed = s.Dashed; break;
            case (HighlightAnnotation, HighlightAnnotation): break;
            case (ShapeAnnotation t, ShapeAnnotation s): t.Shape = s.Shape; t.CornerRadius = s.CornerRadius; t.Dashed = s.Dashed; break;
            case (TextAnnotation t, TextAnnotation s):
                t.FontFamily = s.FontFamily; t.FontSize = s.FontSize; t.Bold = s.Bold; t.Italic = s.Italic; t.Foreground = s.Foreground; t.Padding = s.Padding; t.CornerRadius = s.CornerRadius;
                break;
            case (StepMarkerAnnotation t, StepMarkerAnnotation s): t.Size = s.Size; t.Style = s.Style; t.Foreground = s.Foreground; break;
            case (RedactionAnnotation t, RedactionAnnotation s): t.Mode = s.Mode; t.Strength = s.Strength; break;
            case (FreehandAnnotation t, FreehandAnnotation s): t.IsMarker = s.IsMarker; break;
            case (StampAnnotation t, StampAnnotation s): t.Kind = s.Kind; break;
            case (MagnifyAnnotation t, MagnifyAnnotation s): t.Zoom = s.Zoom; t.Shape = s.Shape; break;
            case (SpotlightAnnotation t, SpotlightAnnotation s): t.Shape = s.Shape; t.DimAlpha = s.DimAlpha; break;
        }
        return true;
    }

    /// <summary>A new annotation that carries only the look, for saving as a favourite.</summary>
    public static Annotation Extract(Annotation a)
    {
        var blank = (Annotation)Activator.CreateInstance(a.GetType())!;
        Apply(blank, a);
        if (blank is TextAnnotation t) t.Text = "";
        blank.Id = Guid.Empty;
        return blank;
    }

    /// <summary>Two annotations share a key when they look the same.</summary>
    public static string Key(Annotation a) => JsonSerializer.Serialize(Extract(a), AnnotationJson.Options);
}
