using SnatchIt.Core.Geometry;

namespace SnatchIt.Core.Imaging;

public enum EdgeStyle { None, Torn, Wave, Fade }
public enum ColorFilter { None, Grayscale, Sepia }

[Flags]
public enum EdgeSides { None = 0, Top = 1, Right = 2, Bottom = 4, Left = 8, All = 15 }

/// <summary>Snagit-style finishing touches, applied to the picture in one go.</summary>
public sealed class EffectOptions
{
    public ColorFilter Filter { get; set; }
    public int BorderThickness { get; set; }
    public ArgbColor BorderColor { get; set; } = ArgbColor.White;
    public int CornerRadius { get; set; }
    public EdgeStyle Edge { get; set; }
    public EdgeSides Sides { get; set; } = EdgeSides.Bottom;
    public int EdgeSize { get; set; } = 16;
    public bool Shadow { get; set; }
    public int ShadowSize { get; set; } = 18;

    public bool IsEmpty => Filter == ColorFilter.None && BorderThickness <= 0 && CornerRadius <= 0 && (Edge == EdgeStyle.None || Sides == EdgeSides.None) && !Shadow;
    public EffectOptions Clone() => (EffectOptions)MemberwiseClone();

    /// <summary>The same look on a copy shrunk by <paramref name="f"/>, for previews.</summary>
    public EffectOptions Scaled(double f)
    {
        var o = Clone();
        int S(int v) => v <= 0 ? 0 : Math.Max(1, (int)Math.Round(v * f));
        o.BorderThickness = S(BorderThickness); o.CornerRadius = S(CornerRadius); o.EdgeSize = Math.Max(3, S(EdgeSize)); o.ShadowSize = Math.Max(2, S(ShadowSize));
        return o;
    }
}

public static class ImageEffects
{
    /// <summary>Applies the effects. <paramref name="dx"/>/<paramref name="dy"/> is where the old top-left pixel ended up.</summary>
    public static PixelBuffer Apply(PixelBuffer src, EffectOptions o, out int dx, out int dy)
    {
        dx = dy = 0;
        var img = src.Clone();
        if (o.Filter != ColorFilter.None) Filter(img, o.Filter);
        if (o.BorderThickness > 0) { img = ImageOps.Pad(img, o.BorderThickness, o.BorderColor); dx += o.BorderThickness; dy += o.BorderThickness; }
        if (o.CornerRadius > 0) RoundCorners(img, o.CornerRadius);
        if (o.Edge != EdgeStyle.None && o.Sides != EdgeSides.None) Edges(img, o.Edge, o.Sides, o.EdgeSize);
        if (o.Shadow)
        {
            int blur = Math.Max(2, o.ShadowSize), offset = Math.Max(1, blur / 3);
            img = ImageOps.AddShadow(img, blur, offset, 0.45);
            dx += blur * 2; dy += blur * 2;
        }
        return img;
    }

    private static void Filter(PixelBuffer img, ColorFilter f)
    {
        var d = img.Data;
        for (int i = 0; i < d.Length; i += 4)
        {
            double b = d[i], g = d[i + 1], r = d[i + 2];
            if (f == ColorFilter.Grayscale)
            {
                byte y = Clamp(0.299 * r + 0.587 * g + 0.114 * b);
                d[i] = d[i + 1] = d[i + 2] = y;
            }
            else
            {
                d[i + 2] = Clamp(0.393 * r + 0.769 * g + 0.189 * b);
                d[i + 1] = Clamp(0.349 * r + 0.686 * g + 0.168 * b);
                d[i] = Clamp(0.272 * r + 0.534 * g + 0.131 * b);
            }
        }
    }

    private static void RoundCorners(PixelBuffer img, int radius)
    {
        int w = img.Width, h = img.Height;
        double r = Math.Min(radius, Math.Min(w, h) / 2.0);
        for (int y = 0; y < h; y++)
        {
            double cy = y + 0.5 < r ? r : y + 0.5 > h - r ? h - r : -1;
            if (cy < 0) continue;
            for (int x = 0; x < w; x++)
            {
                double cx = x + 0.5 < r ? r : x + 0.5 > w - r ? w - r : -1;
                if (cx < 0) continue;
                double dist = Math.Sqrt((x + 0.5 - cx) * (x + 0.5 - cx) + (y + 0.5 - cy) * (y + 0.5 - cy));
                Mul(img, x, y, Math.Clamp(r - dist + 0.5, 0, 1));
            }
        }
    }

    /// <summary>Depth of the cut at each position along one side. Seeded, so the preview matches the result.</summary>
    internal static double[] Profile(EdgeStyle style, int length, int size, int seed)
    {
        var p = new double[length];
        if (style == EdgeStyle.Wave)
        {
            double period = Math.Max(12, size * 3.2);
            for (int i = 0; i < length; i++) p[i] = size / 2.0 * (1 - Math.Cos(2 * Math.PI * i / period));
            return p;
        }
        if (style == EdgeStyle.Fade) return p;
        // Torn: short straight runs at random depths, like paper ripped by hand.
        var rnd = new Random(seed);
        int x0 = 0; double d0 = size * (0.3 + 0.5 * rnd.NextDouble());
        while (x0 < length)
        {
            int step = 3 + rnd.Next(Math.Max(4, size / 2));
            double d1 = size * (0.15 + 0.85 * rnd.NextDouble());
            for (int i = x0; i < Math.Min(length, x0 + step); i++) p[i] = d0 + (d1 - d0) * (i - x0) / step;
            x0 += step; d0 = d1;
        }
        return p;
    }

    private static void Edges(PixelBuffer img, EdgeStyle style, EdgeSides sides, int size)
    {
        int w = img.Width, h = img.Height;
        size = Math.Clamp(size, 2, Math.Max(2, Math.Min(w, h) / 3));
        var top = sides.HasFlag(EdgeSides.Top) ? Profile(style, w, size, 11) : null;
        var bottom = sides.HasFlag(EdgeSides.Bottom) ? Profile(style, w, size, 23) : null;
        var left = sides.HasFlag(EdgeSides.Left) ? Profile(style, h, size, 37) : null;
        var right = sides.HasFlag(EdgeSides.Right) ? Profile(style, h, size, 41) : null;
        double Cover(double distance, double cut) => style == EdgeStyle.Fade
            ? Smooth(Math.Clamp(distance / size, 0, 1))
            : Math.Clamp(distance - cut + 0.5, 0, 1);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double a = 1;
                if (top != null) a *= Cover(y + 0.5, top[x]);
                if (bottom != null) a *= Cover(h - y - 0.5, bottom[x]);
                if (left != null) a *= Cover(x + 0.5, left[y]);
                if (right != null) a *= Cover(w - x - 0.5, right[y]);
                if (a < 1) Mul(img, x, y, a);
            }
    }

    private static double Smooth(double t) => t * t * (3 - 2 * t);
    private static void Mul(PixelBuffer img, int x, int y, double a) { int i = (y * img.Width + x) * 4 + 3; img.Data[i] = (byte)Math.Round(img.Data[i] * a); }
    private static byte Clamp(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);
}
