using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using SnatchIt.App.Shell;
using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace SnatchIt.App.Capture;

public sealed record OcrWord(string Text, RectD Bounds);

public sealed record OcrLine(string Text, RectD Bounds, IReadOnlyList<OcrWord> Words);

public sealed record OcrOutcome(IReadOnlyList<OcrLine> Lines, string? Language)
{
    public string Text => string.Join(Environment.NewLine, Lines.Select(l => l.Text));
    public static readonly OcrOutcome Empty = new(Array.Empty<OcrLine>(), null);
}

/// <summary>
/// Text recognition with the OCR engine built into Windows (Windows.Media.Ocr): offline, no downloads,
/// uses the language packs already on the PC.
/// </summary>
public static class OcrService
{
    private static OcrEngine? _engine;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static bool IsAvailable => Engine() != null;

    private static OcrEngine? Engine()
    {
        if (_engine != null) return _engine;
        try { _engine = OcrEngine.TryCreateFromUserProfileLanguages(); }
        catch (Exception ex) { Log.Error("OCR engine unavailable", ex); }
        return _engine;
    }

    public static async Task<OcrOutcome> RecognizeAsync(PixelBuffer image, CancellationToken ct = default)
    {
        var engine = Engine();
        if (engine == null || image.Width < 4 || image.Height < 4) return OcrOutcome.Empty;
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Small text recognizes far better when enlarged; very large images are processed in strips.
            double scale = Math.Max(image.Width, image.Height) < 1200 ? 2.0 : 1.0;
            var work = scale > 1 ? ImageOps.Resize(image, (int)(image.Width * scale), (int)(image.Height * scale)) : image;
            int max = (int)OcrEngine.MaxImageDimension;
            if (work.Width > max)
            {
                double s = (double)max / work.Width;
                work = ImageOps.Resize(work, max, Math.Max(1, (int)(work.Height * s)));
                scale *= s;
            }

            var lines = new List<OcrLine>();
            const int overlap = 80;
            int stripHeight = Math.Min(max, 4000);
            for (int top = 0; top < work.Height; top += stripHeight - overlap)
            {
                ct.ThrowIfCancellationRequested();
                int h = Math.Min(stripHeight, work.Height - top);
                var strip = top == 0 && h == work.Height ? work : ImageOps.Crop(work, new RectI(0, top, work.Width, h));
                using var bmp = SoftwareBitmap.CreateCopyFromBuffer(strip.Data.AsBuffer(), BitmapPixelFormat.Bgra8, strip.Width, strip.Height, BitmapAlphaMode.Premultiplied);
                var result = await engine.RecognizeAsync(bmp).AsTask(ct).ConfigureAwait(false);
                foreach (var line in result.Lines)
                {
                    var words = line.Words.Select(w => new OcrWord(w.Text, new RectD(w.BoundingRect.X / scale, (w.BoundingRect.Y + top) / scale, w.BoundingRect.Width / scale, w.BoundingRect.Height / scale))).ToList();
                    if (words.Count == 0) continue;
                    var b = words.Select(w => w.Bounds).Aggregate((a, c) => a.Union(c));
                    // Skip lines already read in the previous strip's overlap.
                    if (top > 0 && (b.Y + b.Height / 2) * scale < top + overlap / 2.0) continue;
                    if (top + h < work.Height && (b.Y + b.Height / 2) * scale >= top + h - overlap / 2.0) continue;
                    lines.Add(new OcrLine(line.Text, b, words));
                }
                if (top + h >= work.Height) break;
            }
            // Rows that recognition split at wide gaps go back together, left to right.
            var merged = ReadingOrder.Rows(lines.Select(l => l.Bounds).ToList()).Select(row =>
            {
                var parts = row.Select(i => lines[i]).ToList();
                return parts.Count == 1 ? parts[0] : new OcrLine(string.Join(" ", parts.Select(p => p.Text)), parts.Select(p => p.Bounds).Aggregate((a, c) => a.Union(c)), parts.SelectMany(p => p.Words).ToList());
            }).ToList();
            return new OcrOutcome(merged, engine.RecognizerLanguage?.DisplayName);
        }
        finally { Gate.Release(); }
    }

    /// <summary>Text for searching: words joined by spaces, lines by new lines.</summary>
    public static string ToSearchText(OcrOutcome o)
    {
        var sb = new StringBuilder();
        foreach (var l in o.Lines) sb.AppendLine(l.Text);
        return sb.ToString().Trim();
    }
}
