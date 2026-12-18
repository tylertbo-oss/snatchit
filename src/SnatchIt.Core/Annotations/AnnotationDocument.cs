using System.IO.Compression;
using System.Text.Json;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;

namespace SnatchIt.Core.Annotations;

/// <summary>
/// The editable state of a capture: image size plus an ordered list (z-order) of annotations.
/// Raster edits (crop, rotate, resize) are applied to the base image by the editor and mirrored
/// onto annotations through the transform helpers here.
/// </summary>
public sealed class AnnotationDocument
{
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public List<Annotation> Items { get; set; } = new();
    public StepNumbering Numbering { get; set; } = StepNumbering.Numbers;
    public int StepStart { get; set; } = 1;

    public AnnotationDocument() { }

    public AnnotationDocument(int width, int height) { ImageWidth = width; ImageHeight = height; }

    /// <summary>Renumbers step markers in creation (z) order. Returns the next number to use.</summary>
    public int RenumberSteps()
    {
        int n = StepStart;
        foreach (var s in Items.OfType<StepMarkerAnnotation>()) s.Number = n++;
        return n;
    }

    public string FormatStep(int number) => FormatStepNumber(number, Numbering);

    public static string FormatStepNumber(int number, StepNumbering numbering) => numbering switch
    {
        StepNumbering.UpperLetters => ToLetters(number),
        StepNumbering.LowerLetters => ToLetters(number).ToLowerInvariant(),
        StepNumbering.Roman => ToRoman(number),
        _ => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    private static string ToLetters(int n)
    {
        if (n <= 0) return n.ToString();
        var s = "";
        while (n > 0) { n--; s = (char)('A' + n % 26) + s; n /= 26; }
        return s;
    }

    private static string ToRoman(int n)
    {
        if (n <= 0 || n > 3999) return n.ToString();
        var map = new (int, string)[] { (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I") };
        var sb = new System.Text.StringBuilder();
        foreach (var (v, s) in map) while (n >= v) { sb.Append(s); n -= v; }
        return sb.ToString();
    }

    /// <summary>Topmost annotation under the point, or null.</summary>
    public Annotation? HitTest(PointD p, double tolerance)
    {
        for (int i = Items.Count - 1; i >= 0; i--)
            if (!Items[i].Locked && Items[i].HitTest(p, tolerance)) return Items[i];
        return null;
    }

    public void BringToFront(Annotation a) { if (Items.Remove(a)) Items.Add(a); }
    public void SendToBack(Annotation a) { if (Items.Remove(a)) Items.Insert(0, a); }

    public AnnotationDocument Clone() => FromJson(ToJson());

    public string ToJson() => JsonSerializer.Serialize(this, AnnotationJson.Options);

    public static AnnotationDocument FromJson(string json) =>
        JsonSerializer.Deserialize<AnnotationDocument>(json, AnnotationJson.Options) ?? new AnnotationDocument();

    // ---- Transforms that keep annotations aligned with raster edits ----

    public void ApplyCrop(RectI crop)
    {
        foreach (var a in Items) a.Transform(p => new PointD(p.X - crop.X, p.Y - crop.Y), 1);
        ImageWidth = crop.Width; ImageHeight = crop.Height;
    }

    /// <summary>Follows <see cref="ImageOps.CutOut"/>: what was past the strip moves up (or left), what was inside lands on the join.</summary>
    public void ApplyCutOut(bool rows, int start, int length)
    {
        double Map(double v) => v <= start ? v : v >= start + length ? v - length : start;
        Items.RemoveAll(a => rows ? a.Bounds.Top >= start && a.Bounds.Bottom <= start + length : a.Bounds.Left >= start && a.Bounds.Right <= start + length);
        foreach (var a in Items) a.Transform(p => rows ? new PointD(p.X, Map(p.Y)) : new PointD(Map(p.X), p.Y), 1);
        RenumberSteps();
        if (rows) ImageHeight -= length; else ImageWidth -= length;
    }

    public void ApplyResize(int newWidth, int newHeight)
    {
        double sx = (double)newWidth / ImageWidth, sy = (double)newHeight / ImageHeight;
        double s = Math.Sqrt(sx * sy);
        foreach (var a in Items) a.Transform(p => new PointD(p.X * sx, p.Y * sy), s);
        ImageWidth = newWidth; ImageHeight = newHeight;
    }

    public void ApplyRotate(RotateDirection dir)
    {
        int w = ImageWidth, h = ImageHeight;
        Func<PointD, PointD> f = dir switch
        {
            RotateDirection.Clockwise90 => p => new PointD(h - p.Y, p.X),
            RotateDirection.CounterClockwise90 => p => new PointD(p.Y, w - p.X),
            _ => p => new PointD(w - p.X, h - p.Y),
        };
        foreach (var a in Items) a.Transform(f, 1);
        if (dir != RotateDirection.Rotate180) { ImageWidth = h; ImageHeight = w; }
    }

    public void ApplyFlipHorizontal()
    {
        int w = ImageWidth;
        foreach (var a in Items) a.Transform(p => new PointD(w - p.X, p.Y), 1);
    }

    public void ApplyFlipVertical()
    {
        int h = ImageHeight;
        foreach (var a in Items) a.Transform(p => new PointD(p.X, h - p.Y), 1);
    }

    /// <summary>Moves annotations when the canvas grows (e.g. adding padding/combining).</summary>
    public void ApplyOffset(int dx, int dy, int newWidth, int newHeight)
    {
        foreach (var a in Items) a.Translate(dx, dy);
        ImageWidth = newWidth; ImageHeight = newHeight;
    }

    /// <summary>Applies pixelate/blur redactions to a copy of the base image (non-destructive to the source).</summary>
    public PixelBuffer ApplyRedactions(PixelBuffer baseImage)
    {
        var img = baseImage.Clone();
        foreach (var r in Items.OfType<RedactionAnnotation>())
        {
            var rect = r.Rect.ToRectI();
            if (r.Mode == RedactionMode.Pixelate) ImageOps.Pixelate(img, rect, r.Strength);
            else ImageOps.Blur(img, rect, r.Strength);
        }
        return img;
    }
}

/// <summary>
/// .snatchit project file: a zip holding the original image and the annotation JSON,
/// so captures stay editable after they are saved.
/// </summary>
public static class SnapProjectFile
{
    public const string Extension = ".snatchit";

    /// <summary>Also true for projects saved when the app was called SnapDesk; the format is the same.</summary>
    public static bool IsProject(string path) =>
        path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) || path.EndsWith(Settings.LegacyData.OldProjectExtension, StringComparison.OrdinalIgnoreCase);
    private const string ImageEntry = "image.png";
    private const string DocEntry = "annotations.json";
    private const string MetaEntry = "meta.json";

    public sealed record Meta(int Version, DateTime CreatedUtc, string? SourceApp, string? SourceTitle);

    public static void Save(string path, byte[] basePng, AnnotationDocument doc, Meta? meta = null)
    {
        string tmp = path + ".tmp";
        using (var fs = File.Create(tmp))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var img = zip.CreateEntry(ImageEntry, CompressionLevel.NoCompression);
            using (var s = img.Open()) s.Write(basePng);
            var d = zip.CreateEntry(DocEntry, CompressionLevel.Optimal);
            using (var s = new StreamWriter(d.Open())) s.Write(doc.ToJson());
            var m = zip.CreateEntry(MetaEntry, CompressionLevel.Optimal);
            using (var s = new StreamWriter(m.Open())) s.Write(JsonSerializer.Serialize(meta ?? new Meta(1, DateTime.UtcNow, null, null), AnnotationJson.Options));
        }
        File.Move(tmp, path, overwrite: true);
    }

    public static (byte[] BasePng, AnnotationDocument Doc, Meta? Meta) Load(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var imgEntry = zip.GetEntry(ImageEntry) ?? throw new InvalidDataException("Project has no image.");
        byte[] png;
        using (var s = imgEntry.Open()) using (var ms = new MemoryStream()) { s.CopyTo(ms); png = ms.ToArray(); }
        var doc = new AnnotationDocument();
        var docEntry = zip.GetEntry(DocEntry);
        if (docEntry != null) using (var r = new StreamReader(docEntry.Open())) doc = AnnotationDocument.FromJson(r.ReadToEnd());
        Meta? meta = null;
        var metaEntry = zip.GetEntry(MetaEntry);
        if (metaEntry != null) using (var r = new StreamReader(metaEntry.Open())) meta = JsonSerializer.Deserialize<Meta>(r.ReadToEnd(), AnnotationJson.Options);
        if (doc.ImageWidth == 0) { var (w, h) = PngCodec.ReadSize(png); doc.ImageWidth = w; doc.ImageHeight = h; }
        return (png, doc, meta);
    }
}
