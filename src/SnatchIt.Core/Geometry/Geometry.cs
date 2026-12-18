using System.Text.Json.Serialization;

namespace SnatchIt.Core.Geometry;

/// <summary>A point in image pixel space.</summary>
public readonly record struct PointD(double X, double Y)
{
    public static PointD operator +(PointD a, PointD b) => new(a.X + b.X, a.Y + b.Y);
    public static PointD operator -(PointD a, PointD b) => new(a.X - b.X, a.Y - b.Y);
    public static PointD operator *(PointD a, double s) => new(a.X * s, a.Y * s);
    public double Length => Math.Sqrt(X * X + Y * Y);
    public double DistanceTo(PointD other) => (this - other).Length;
    public PointD Offset(double dx, double dy) => new(X + dx, Y + dy);
}

/// <summary>An axis-aligned rectangle in image pixel space.</summary>
public readonly record struct RectD(double X, double Y, double Width, double Height)
{
    [JsonIgnore] public double Left => X;
    [JsonIgnore] public double Top => Y;
    [JsonIgnore] public double Right => X + Width;
    [JsonIgnore] public double Bottom => Y + Height;
    [JsonIgnore] public PointD Center => new(X + Width / 2, Y + Height / 2);
    [JsonIgnore] public bool IsEmpty => Width <= 0 || Height <= 0;

    public static RectD FromPoints(PointD a, PointD b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    public static RectD FromLTRB(double l, double t, double r, double b) => new(l, t, r - l, b - t);

    public bool Contains(PointD p) => p.X >= Left && p.X <= Right && p.Y >= Top && p.Y <= Bottom;

    public RectD Inflate(double d) => new(X - d, Y - d, Width + 2 * d, Height + 2 * d);

    public RectD Offset(double dx, double dy) => new(X + dx, Y + dy, Width, Height);

    public RectD Intersect(RectD other)
    {
        double l = Math.Max(Left, other.Left), t = Math.Max(Top, other.Top);
        double r = Math.Min(Right, other.Right), b = Math.Min(Bottom, other.Bottom);
        return r <= l || b <= t ? new RectD(l, t, 0, 0) : FromLTRB(l, t, r, b);
    }

    public bool IntersectsWith(RectD other) => !Intersect(other).IsEmpty;

    public RectD Union(RectD other) =>
        FromLTRB(Math.Min(Left, other.Left), Math.Min(Top, other.Top), Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));

    public RectI ToRectI() =>
        RectI.FromLTRB((int)Math.Floor(Left), (int)Math.Floor(Top), (int)Math.Ceiling(Right), (int)Math.Ceiling(Bottom));
}

/// <summary>An integer rectangle in physical pixels.</summary>
public readonly record struct RectI(int X, int Y, int Width, int Height)
{
    [JsonIgnore] public int Left => X;
    [JsonIgnore] public int Top => Y;
    [JsonIgnore] public int Right => X + Width;
    [JsonIgnore] public int Bottom => Y + Height;
    [JsonIgnore] public bool IsEmpty => Width <= 0 || Height <= 0;
    [JsonIgnore] public long Area => (long)Math.Max(0, Width) * Math.Max(0, Height);

    public static RectI FromLTRB(int l, int t, int r, int b) => new(l, t, r - l, b - t);

    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;

    public RectI Intersect(RectI o)
    {
        int l = Math.Max(Left, o.Left), t = Math.Max(Top, o.Top);
        int r = Math.Min(Right, o.Right), b = Math.Min(Bottom, o.Bottom);
        return r <= l || b <= t ? new RectI(l, t, 0, 0) : FromLTRB(l, t, r, b);
    }

    public bool IntersectsWith(RectI o) => !Intersect(o).IsEmpty;

    public RectI Union(RectI o) =>
        FromLTRB(Math.Min(Left, o.Left), Math.Min(Top, o.Top), Math.Max(Right, o.Right), Math.Max(Bottom, o.Bottom));

    public RectI Offset(int dx, int dy) => new(X + dx, Y + dy, Width, Height);

    /// <summary>Rounds width and height down to even numbers (required by most video encoders).</summary>
    public RectI EvenSize() => new(X, Y, Width & ~1, Height & ~1);

    public RectD ToRectD() => new(X, Y, Width, Height);

    public override string ToString() => $"{X},{Y} {Width}x{Height}";
}

public static class GeometryMath
{
    /// <summary>Shortest distance from point p to segment ab.</summary>
    public static double DistanceToSegment(PointD p, PointD a, PointD b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-9) return p.DistanceTo(a);
        double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0, 1);
        return p.DistanceTo(new PointD(a.X + t * dx, a.Y + t * dy));
    }

    /// <summary>Snaps the vector a→b to the nearest 45° increment (Shift-drag behaviour).</summary>
    public static PointD SnapAngle(PointD a, PointD b, double stepDegrees = 45)
    {
        var v = b - a;
        double len = v.Length;
        if (len < 1e-9) return b;
        double angle = Math.Atan2(v.Y, v.X);
        double step = stepDegrees * Math.PI / 180;
        double snapped = Math.Round(angle / step) * step;
        return new PointD(a.X + Math.Cos(snapped) * len, a.Y + Math.Sin(snapped) * len);
    }

    /// <summary>Constrains the rectangle defined by anchor and current point to a square.</summary>
    public static PointD SnapSquare(PointD anchor, PointD current)
    {
        double dx = current.X - anchor.X, dy = current.Y - anchor.Y;
        double size = Math.Max(Math.Abs(dx), Math.Abs(dy));
        return new PointD(anchor.X + Math.Sign(dx == 0 ? 1 : dx) * size, anchor.Y + Math.Sign(dy == 0 ? 1 : dy) * size);
    }

    /// <summary>Returns the monitor-local rectangle that contains most of r.</summary>
    public static int IndexOfLargestOverlap(RectI r, IReadOnlyList<RectI> candidates)
    {
        int best = -1; long bestArea = 0;
        for (int i = 0; i < candidates.Count; i++)
        {
            long a = r.Intersect(candidates[i]).Area;
            if (a > bestArea) { bestArea = a; best = i; }
        }
        return best;
    }
}

/// <summary>32-bit ARGB color, serialized as "#AARRGGBB".</summary>
[JsonConverter(typeof(ArgbColorJsonConverter))]
public readonly record struct ArgbColor(byte A, byte R, byte G, byte B)
{
    public static ArgbColor FromRgb(byte r, byte g, byte b) => new(255, r, g, b);
    public static readonly ArgbColor Transparent = new(0, 0, 0, 0);
    public static readonly ArgbColor Black = FromRgb(0, 0, 0);
    public static readonly ArgbColor White = FromRgb(255, 255, 255);
    public static readonly ArgbColor Red = FromRgb(0xE8, 0x2E, 0x2E);
    public static readonly ArgbColor Yellow = FromRgb(0xFF, 0xE0, 0x3D);

    public ArgbColor WithAlpha(byte a) => this with { A = a };

    public string ToHex() => $"#{A:X2}{R:X2}{G:X2}{B:X2}";
    public string ToRgbHex() => $"#{R:X2}{G:X2}{B:X2}";

    public static ArgbColor Parse(string s)
    {
        s = s.Trim().TrimStart('#');
        if (s.Length == 6) s = "FF" + s;
        if (s.Length != 8) throw new FormatException($"Invalid color '{s}'");
        uint v = Convert.ToUInt32(s, 16);
        return new ArgbColor((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    public static bool TryParse(string? s, out ArgbColor color)
    {
        try { color = Parse(s ?? ""); return true; }
        catch { color = default; return false; }
    }

    /// <summary>Relative luminance (0..1), used to choose readable text on a fill.</summary>
    public double Luminance => (0.2126 * R + 0.7152 * G + 0.0722 * B) / 255.0;

    public override string ToString() => ToHex();
}

public sealed class ArgbColorJsonConverter : JsonConverter<ArgbColor>
{
    public override ArgbColor Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
        => ArgbColor.Parse(reader.GetString() ?? "#FF000000");

    public override void Write(System.Text.Json.Utf8JsonWriter writer, ArgbColor value, System.Text.Json.JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToHex());
}
