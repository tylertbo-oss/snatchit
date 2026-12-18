using System.Runtime.InteropServices;

namespace SnatchIt.Core.Imaging;

public enum StitchOutcome
{
    /// <summary>First frame stored.</summary>
    Started,
    /// <summary>New content was found and appended.</summary>
    Appended,
    /// <summary>The frame is identical to the previous one: the end of the content was reached.</summary>
    NoChange,
    /// <summary>No reliable overlap was found; the frame was ignored.</summary>
    NoOverlap,
    /// <summary>The maximum output height was reached.</summary>
    LimitReached,
}

/// <summary>
/// Builds a tall image from successive captures of a scrolling region.
/// Detects fixed headers/footers (rows that do not move) and finds the scroll offset
/// by matching row hashes, so sticky toolbars are not repeated in the output.
/// </summary>
public sealed class ScrollStitcher
{
    private readonly List<byte[]> _rows = new();
    private PixelBuffer? _previous;
    private int _lastShift = -1;
    private int _width, _height;

    /// <summary>Columns on the right that are ignored when matching (scrollbars move while scrolling).</summary>
    public int IgnoreRightColumns { get; init; } = 24;

    /// <summary>Minimum fraction of compared rows that must match for an offset to be accepted.</summary>
    public double MatchThreshold { get; init; } = 0.92;

    /// <summary>Output height limit in pixels (protects memory on endless feeds).</summary>
    public int MaxHeight { get; init; } = 32000;

    public int FrameCount { get; private set; }
    public int CurrentHeight => _rows.Count;
    public int LastShift => _lastShift;

    public StitchOutcome AddFrame(PixelBuffer frame)
    {
        if (_previous == null)
        {
            _width = frame.Width; _height = frame.Height;
            for (int y = 0; y < frame.Height; y++) _rows.Add(frame.RowReadOnly(y).ToArray());
            _previous = frame;
            FrameCount = 1;
            return StitchOutcome.Started;
        }
        if (frame.Width != _width || frame.Height != _height)
            throw new ArgumentException("All frames must have the same size.", nameof(frame));
        if (_rows.Count >= MaxHeight) return StitchOutcome.LimitReached;

        var a = RowInfo(_previous);
        var b = RowInfo(frame);
        int h = _height;

        int top = 0;
        while (top < h && a.Hashes[top] == b.Hashes[top]) top++;
        if (top == h) return StitchOutcome.NoChange;
        int bottom = 0;
        while (bottom < h - top && a.Hashes[h - 1 - bottom] == b.Hashes[h - 1 - bottom]) bottom++;

        int n = h - top - bottom;
        int shift = FindShift(a, b, top, n);
        if (shift <= 0) return StitchOutcome.NoOverlap;

        // Remove the previous frame's footer from the output, append the newly revealed rows and the new footer.
        int remove = Math.Min(bottom, _rows.Count);
        _rows.RemoveRange(_rows.Count - remove, remove);
        for (int y = h - bottom - shift; y < h; y++) _rows.Add(frame.RowReadOnly(y).ToArray());

        _lastShift = shift;
        _previous = frame;
        FrameCount++;
        return _rows.Count >= MaxHeight ? StitchOutcome.LimitReached : StitchOutcome.Appended;
    }

    private int FindShift((ulong[] Hashes, bool[] Informative) a, (ulong[] Hashes, bool[] Informative) b, int top, int n)
    {
        int bestShift = -1;
        double bestScore = 0;
        int minOverlap = Math.Max(4, n / 20);
        for (int s = 1; s <= n - minOverlap; s++)
        {
            int overlap = n - s;
            int compared = 0, matched = 0, comparedAll = 0, matchedAll = 0;
            for (int k = 0; k < overlap; k++)
            {
                int ia = top + s + k, ib = top + k;
                bool eq = a.Hashes[ia] == b.Hashes[ib];
                comparedAll++; if (eq) matchedAll++;
                if (b.Informative[ib] || a.Informative[ia]) { compared++; if (eq) matched++; }
            }
            double score = compared >= 3 ? (double)matched / compared : (double)matchedAll / comparedAll;
            if (score < MatchThreshold) continue;
            // Prefer the best score; on ties prefer the shift closest to the previous scroll step,
            // or the largest overlap on the first step.
            bool better = score > bestScore + 1e-9 ||
                (Math.Abs(score - bestScore) <= 1e-9 && bestShift > 0 &&
                 (_lastShift > 0 ? Math.Abs(s - _lastShift) < Math.Abs(bestShift - _lastShift) : s < bestShift));
            if (better) { bestScore = score; bestShift = s; }
        }
        return bestShift;
    }

    private (ulong[] Hashes, bool[] Informative) RowInfo(PixelBuffer f)
    {
        int cols = Math.Max(1, f.Width - Math.Min(IgnoreRightColumns, f.Width - 1));
        var hashes = new ulong[f.Height];
        var info = new bool[f.Height];
        for (int y = 0; y < f.Height; y++)
        {
            var px = MemoryMarshal.Cast<byte, uint>(f.RowReadOnly(y))[..cols];
            ulong h = 14695981039346656037UL;
            bool varied = false;
            uint first = px[0];
            foreach (var p in px)
            {
                h = (h ^ p) * 1099511628211UL;
                if (p != first) varied = true;
            }
            hashes[y] = h;
            info[y] = varied;
        }
        return (hashes, info);
    }

    public PixelBuffer Build()
    {
        if (_rows.Count == 0) throw new InvalidOperationException("No frames were added.");
        var img = new PixelBuffer(_width, _rows.Count);
        for (int y = 0; y < _rows.Count; y++) _rows[y].CopyTo(img.Row(y));
        return img;
    }
}
