using SnatchIt.Core.Geometry;

namespace SnatchIt.Core.Imaging;

public enum RotateDirection { Clockwise90, CounterClockwise90, Rotate180 }

public enum CombineLayout { Vertical, Horizontal, Grid }

public enum CombineAlignment { Start, Center, End }

public sealed record CombineOptions
{
    public CombineLayout Layout { get; init; } = CombineLayout.Vertical;
    public CombineAlignment Alignment { get; init; } = CombineAlignment.Center;
    public int Spacing { get; init; } = 16;
    public int Padding { get; init; } = 16;
    public int GridColumns { get; init; } = 2;
    public ArgbColor Background { get; init; } = ArgbColor.White;
    /// <summary>When true, every image is scaled to the same width (vertical) or height (horizontal).</summary>
    public bool NormalizeSize { get; init; }
}

/// <summary>Pure raster operations on BGRA buffers. Used by the editor and unit-tested off Windows.</summary>
public static class ImageOps
{
    public static PixelBuffer Crop(PixelBuffer src, RectI rect)
    {
        var r = src.Bounds.Intersect(rect);
        if (r.IsEmpty) throw new ArgumentException("Crop rectangle is outside the image.", nameof(rect));
        var dst = new PixelBuffer(r.Width, r.Height);
        for (int y = 0; y < r.Height; y++)
            src.Data.AsSpan(((r.Y + y) * src.Width + r.X) * 4, r.Width * 4).CopyTo(dst.Row(y));
        return dst;
    }

    /// <summary>Removes a full-width band of rows (or a full-height band of columns) and closes the gap.</summary>
    public static PixelBuffer CutOut(PixelBuffer src, bool rows, int start, int length)
    {
        int total = rows ? src.Height : src.Width;
        start = Math.Clamp(start, 0, total);
        length = Math.Clamp(length, 0, total - start);
        if (length == 0) return src;
        if (length == total) throw new ArgumentException("Cutting out everything would leave no image.", nameof(length));
        var dst = rows ? new PixelBuffer(src.Width, total - length) : new PixelBuffer(total - length, src.Height);
        if (rows)
        {
            src.Data.AsSpan(0, start * src.Stride).CopyTo(dst.Data);
            src.Data.AsSpan((start + length) * src.Stride, (total - start - length) * src.Stride).CopyTo(dst.Data.AsSpan(start * src.Stride));
        }
        else
            for (int y = 0; y < src.Height; y++)
            {
                var from = src.Data.AsSpan(y * src.Stride, src.Stride);
                var to = dst.Data.AsSpan(y * dst.Stride, dst.Stride);
                from[..(start * 4)].CopyTo(to);
                from[((start + length) * 4)..].CopyTo(to[(start * 4)..]);
            }
        return dst;
    }

    public static PixelBuffer Rotate(PixelBuffer src, RotateDirection dir)
    {
        int w = src.Width, h = src.Height;
        var s = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(src.Data.AsSpan(0, w * h * 4));
        PixelBuffer dst = dir == RotateDirection.Rotate180 ? new PixelBuffer(w, h) : new PixelBuffer(h, w);
        var d = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(dst.Data.AsSpan());
        switch (dir)
        {
            case RotateDirection.Clockwise90:
                // dst(x', y') with x' = h-1-y, y' = x
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        d[x * h + (h - 1 - y)] = s[y * w + x];
                break;
            case RotateDirection.CounterClockwise90:
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        d[(w - 1 - x) * h + y] = s[y * w + x];
                break;
            case RotateDirection.Rotate180:
                for (int i = 0, n = w * h; i < n; i++) d[n - 1 - i] = s[i];
                break;
        }
        return dst;
    }

    public static PixelBuffer FlipHorizontal(PixelBuffer src)
    {
        var dst = new PixelBuffer(src.Width, src.Height);
        for (int y = 0; y < src.Height; y++)
        {
            var s = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(src.RowReadOnly(y));
            var d = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(dst.Row(y));
            for (int x = 0; x < src.Width; x++) d[src.Width - 1 - x] = s[x];
        }
        return dst;
    }

    public static PixelBuffer FlipVertical(PixelBuffer src)
    {
        var dst = new PixelBuffer(src.Width, src.Height);
        for (int y = 0; y < src.Height; y++) src.RowReadOnly(y).CopyTo(dst.Row(src.Height - 1 - y));
        return dst;
    }

    /// <summary>
    /// High quality resize: area averaging when shrinking (no aliasing on UI text), bilinear when enlarging.
    /// </summary>
    public static PixelBuffer Resize(PixelBuffer src, int newWidth, int newHeight)
    {
        if (newWidth <= 0 || newHeight <= 0) throw new ArgumentOutOfRangeException(nameof(newWidth));
        if (newWidth == src.Width && newHeight == src.Height) return src.Clone();
        // Separable: resize horizontally then vertically.
        var tmp = ResizeAxis(src, newWidth, src.Height, horizontal: true);
        return ResizeAxis(tmp, newWidth, newHeight, horizontal: false);
    }

    private static PixelBuffer ResizeAxis(PixelBuffer src, int w, int h, bool horizontal)
    {
        if (horizontal && w == src.Width) return src;
        if (!horizontal && h == src.Height) return src;
        var dst = new PixelBuffer(w, h);
        int srcLen = horizontal ? src.Width : src.Height;
        int dstLen = horizontal ? w : h;
        var weights = BuildWeights(srcLen, dstLen);
        int lines = horizontal ? h : w;
        byte[] s = src.Data, d = dst.Data;
        Parallel.For(0, lines, line =>
        {
            for (int i = 0; i < dstLen; i++)
            {
                var (start, ws) = weights[i];
                double b = 0, g = 0, r = 0, a = 0;
                for (int k = 0; k < ws.Length; k++)
                {
                    int sp = start + k;
                    int idx = horizontal ? (line * src.Width + sp) * 4 : (sp * src.Width + line) * 4;
                    double wgt = ws[k];
                    double alpha = s[idx + 3];
                    // premultiply to avoid dark fringes around transparent edges
                    b += s[idx] * alpha * wgt; g += s[idx + 1] * alpha * wgt; r += s[idx + 2] * alpha * wgt; a += alpha * wgt;
                }
                int o = horizontal ? (line * w + i) * 4 : (i * w + line) * 4;
                if (a > 0.0001)
                {
                    d[o] = ClampByte(b / a); d[o + 1] = ClampByte(g / a); d[o + 2] = ClampByte(r / a);
                }
                d[o + 3] = ClampByte(a);
            }
        });
        return dst;
    }

    private static (int start, double[] weights)[] BuildWeights(int srcLen, int dstLen)
    {
        var result = new (int, double[])[dstLen];
        double scale = (double)srcLen / dstLen;
        for (int i = 0; i < dstLen; i++)
        {
            if (scale >= 1)
            {
                // area average over [i*scale, (i+1)*scale)
                double s0 = i * scale, s1 = (i + 1) * scale;
                int start = (int)Math.Floor(s0), end = Math.Min(srcLen, (int)Math.Ceiling(s1));
                var w = new double[end - start];
                double total = 0;
                for (int k = start; k < end; k++)
                {
                    double cover = Math.Min(s1, k + 1) - Math.Max(s0, k);
                    w[k - start] = cover; total += cover;
                }
                for (int k = 0; k < w.Length; k++) w[k] /= total;
                result[i] = (start, w);
            }
            else
            {
                double center = (i + 0.5) * scale - 0.5;
                int x0 = (int)Math.Floor(center);
                double f = center - x0;
                int a = Math.Clamp(x0, 0, srcLen - 1), b = Math.Clamp(x0 + 1, 0, srcLen - 1);
                result[i] = a == b ? (a, new[] { 1.0 }) : (a, new[] { 1 - f, f });
            }
        }
        return result;
    }

    /// <summary>Replaces the region with flat blocks; irreversible, unlike a blur.</summary>
    public static void Pixelate(PixelBuffer img, RectI region, int blockSize)
    {
        blockSize = Math.Max(2, blockSize);
        var r = img.Bounds.Intersect(region);
        if (r.IsEmpty) return;
        for (int by = r.Top; by < r.Bottom; by += blockSize)
        {
            for (int bx = r.Left; bx < r.Right; bx += blockSize)
            {
                int ex = Math.Min(bx + blockSize, r.Right), ey = Math.Min(by + blockSize, r.Bottom);
                long sb = 0, sg = 0, sr = 0, sa = 0; int n = 0;
                for (int y = by; y < ey; y++)
                {
                    int i = (y * img.Width + bx) * 4;
                    for (int x = bx; x < ex; x++, i += 4)
                    { sb += img.Data[i]; sg += img.Data[i + 1]; sr += img.Data[i + 2]; sa += img.Data[i + 3]; n++; }
                }
                byte b = (byte)(sb / n), g = (byte)(sg / n), rr = (byte)(sr / n), a = (byte)(sa / n);
                for (int y = by; y < ey; y++)
                {
                    int i = (y * img.Width + bx) * 4;
                    for (int x = bx; x < ex; x++, i += 4)
                    { img.Data[i] = b; img.Data[i + 1] = g; img.Data[i + 2] = rr; img.Data[i + 3] = a; }
                }
            }
        }
    }

    /// <summary>
    /// Strong blur for redaction: three box-blur passes (≈ Gaussian) inside the region only.
    /// Radius is clamped so tiny regions still get fully obscured.
    /// </summary>
    public static void Blur(PixelBuffer img, RectI region, int radius)
    {
        var r = img.Bounds.Intersect(region);
        if (r.IsEmpty) return;
        radius = Math.Clamp(radius, 1, Math.Max(1, Math.Max(r.Width, r.Height)));
        var sub = Crop(img, r);
        for (int pass = 0; pass < 3; pass++)
        {
            BoxBlurAxis(sub, radius, horizontal: true);
            BoxBlurAxis(sub, radius, horizontal: false);
        }
        img.Blit(sub, r.X, r.Y);
    }

    private static void BoxBlurAxis(PixelBuffer img, int radius, bool horizontal)
    {
        int w = img.Width, h = img.Height;
        int len = horizontal ? w : h, lines = horizontal ? h : w;
        byte[] data = img.Data;
        Parallel.For(0, lines, line =>
        {
            var tmp = new byte[len * 4];
            int Idx(int p) => horizontal ? (line * w + p) * 4 : (p * w + line) * 4;
            int window = radius * 2 + 1;
            int[] sum = new int[4];
            for (int k = -radius; k <= radius; k++)
            {
                int i = Idx(Math.Clamp(k, 0, len - 1));
                for (int c = 0; c < 4; c++) sum[c] += data[i + c];
            }
            for (int p = 0; p < len; p++)
            {
                for (int c = 0; c < 4; c++) tmp[p * 4 + c] = (byte)(sum[c] / window);
                int add = Idx(Math.Min(p + radius + 1, len - 1));
                int rem = Idx(Math.Max(p - radius, 0));
                for (int c = 0; c < 4; c++) sum[c] += data[add + c] - data[rem + c];
            }
            for (int p = 0; p < len; p++)
            {
                int i = Idx(p);
                for (int c = 0; c < 4; c++) data[i + c] = tmp[p * 4 + c];
            }
        });
    }

    /// <summary>Combines several images into one canvas.</summary>
    public static PixelBuffer Combine(IReadOnlyList<PixelBuffer> images, CombineOptions options)
    {
        if (images.Count == 0) throw new ArgumentException("No images to combine.", nameof(images));
        var imgs = images.ToList();
        if (options.NormalizeSize && options.Layout != CombineLayout.Grid)
        {
            if (options.Layout == CombineLayout.Vertical)
            {
                int target = imgs.Max(i => i.Width);
                imgs = imgs.Select(i => i.Width == target ? i : Resize(i, target, Math.Max(1, (int)Math.Round(i.Height * (double)target / i.Width)))).ToList();
            }
            else
            {
                int target = imgs.Max(i => i.Height);
                imgs = imgs.Select(i => i.Height == target ? i : Resize(i, Math.Max(1, (int)Math.Round(i.Width * (double)target / i.Height)), target)).ToList();
            }
        }

        var places = Layout(imgs.Select(i => (i.Width, i.Height)).ToList(), options, out int cw, out int ch);
        var canvas = new PixelBuffer(cw, ch);
        canvas.Fill(options.Background);
        for (int i = 0; i < imgs.Count; i++) canvas.Blit(imgs[i], places[i].X, places[i].Y);
        return canvas;
    }

    /// <summary>Computes placement of each image for <see cref="Combine"/>. Exposed for preview UI.</summary>
    public static List<RectI> Layout(IReadOnlyList<(int Width, int Height)> sizes, CombineOptions o, out int canvasWidth, out int canvasHeight)
    {
        var result = new List<RectI>(sizes.Count);
        int pad = Math.Max(0, o.Padding), gap = Math.Max(0, o.Spacing);
        int Align(int avail, int size) => o.Alignment switch
        {
            CombineAlignment.Start => 0,
            CombineAlignment.End => avail - size,
            _ => (avail - size) / 2,
        };

        switch (o.Layout)
        {
            case CombineLayout.Vertical:
            {
                int maxW = sizes.Max(s => s.Width);
                int y = pad;
                foreach (var s in sizes) { result.Add(new RectI(pad + Align(maxW, s.Width), y, s.Width, s.Height)); y += s.Height + gap; }
                canvasWidth = maxW + 2 * pad;
                canvasHeight = y - gap + pad;
                break;
            }
            case CombineLayout.Horizontal:
            {
                int maxH = sizes.Max(s => s.Height);
                int x = pad;
                foreach (var s in sizes) { result.Add(new RectI(x, pad + Align(maxH, s.Height), s.Width, s.Height)); x += s.Width + gap; }
                canvasWidth = x - gap + pad;
                canvasHeight = maxH + 2 * pad;
                break;
            }
            default:
            {
                int cols = Math.Clamp(o.GridColumns, 1, sizes.Count);
                int rows = (sizes.Count + cols - 1) / cols;
                int cellW = sizes.Max(s => s.Width), cellH = sizes.Max(s => s.Height);
                for (int i = 0; i < sizes.Count; i++)
                {
                    int c = i % cols, r = i / cols;
                    var s = sizes[i];
                    result.Add(new RectI(pad + c * (cellW + gap) + Align(cellW, s.Width), pad + r * (cellH + gap) + Align(cellH, s.Height), s.Width, s.Height));
                }
                canvasWidth = 2 * pad + cols * cellW + (cols - 1) * gap;
                canvasHeight = 2 * pad + rows * cellH + (rows - 1) * gap;
                break;
            }
        }
        return result;
    }

    /// <summary>Adds a solid border/padding around an image.</summary>
    public static PixelBuffer Pad(PixelBuffer src, int padding, ArgbColor color)
    {
        var dst = new PixelBuffer(src.Width + padding * 2, src.Height + padding * 2);
        dst.Fill(color);
        dst.Blit(src, padding, padding);
        return dst;
    }

    /// <summary>
    /// Removes fully transparent rows and columns at the edges (window captures on Windows 11
    /// can carry an invisible border). Returns the original buffer if nothing needs trimming.
    /// </summary>
    public static PixelBuffer TrimTransparent(PixelBuffer src)
    {
        int w = src.Width, h = src.Height;
        bool RowClear(int y) { var r = src.RowReadOnly(y); for (int x = 3; x < r.Length; x += 4) if (r[x] != 0) return false; return true; }
        bool ColClear(int x, int top, int bottom) { for (int y = top; y < bottom; y++) if (src.Data[(y * w + x) * 4 + 3] != 0) return false; return true; }
        int t = 0; while (t < h && RowClear(t)) t++;
        if (t == h) return src;
        int b = h; while (b > t && RowClear(b - 1)) b--;
        int l = 0; while (l < w && ColClear(l, t, b)) l++;
        int r = w; while (r > l && ColClear(r - 1, t, b)) r--;
        return t == 0 && l == 0 && r == w && b == h ? src : Crop(src, RectI.FromLTRB(l, t, r, b));
    }

    /// <summary>
    /// Places the image on a transparent canvas with a soft drop shadow (used for window captures).
    /// Pixel data is straight (non-premultiplied) BGRA.
    /// </summary>
    public static PixelBuffer AddShadow(PixelBuffer src, int blurRadius = 18, int offsetY = 6, double opacity = 0.38)
    {
        blurRadius = Math.Max(1, blurRadius);
        int pad = blurRadius * 2;
        int w = src.Width + pad * 2, h = src.Height + pad * 2 + Math.Abs(offsetY);
        int ox = pad, oy = pad + Math.Max(0, -offsetY);
        // Shadow mask: the source alpha, shifted down, as black, then blurred.
        var shadow = new PixelBuffer(w, h);
        for (int y = 0; y < src.Height; y++)
        {
            var row = src.RowReadOnly(y);
            int dy = oy + offsetY + y;
            if (dy < 0 || dy >= h) continue;
            for (int x = 0; x < src.Width; x++)
                shadow.Data[(dy * w + ox + x) * 4 + 3] = (byte)(row[x * 4 + 3] * opacity);
        }
        Blur(shadow, shadow.Bounds, blurRadius / 2);
        // Composite the source over the shadow (straight alpha "over").
        for (int y = 0; y < src.Height; y++)
        {
            var row = src.RowReadOnly(y);
            for (int x = 0; x < src.Width; x++)
            {
                int si = x * 4, di = ((oy + y) * w + ox + x) * 4;
                double sa = row[si + 3] / 255.0;
                if (sa <= 0) continue;
                double da = shadow.Data[di + 3] / 255.0;
                double outA = sa + da * (1 - sa);
                for (int c = 0; c < 3; c++)
                {
                    double sc = row[si + c], dc = shadow.Data[di + c];
                    shadow.Data[di + c] = ClampByte((sc * sa + dc * da * (1 - sa)) / outA);
                }
                shadow.Data[di + 3] = ClampByte(outA * 255);
            }
        }
        return shadow;
    }

    /// <summary>Fraction of pixels that differ between two equally-sized buffers (0..1).</summary>
    public static double DifferenceRatio(PixelBuffer a, PixelBuffer b, int tolerance = 0)
    {
        if (a.Width != b.Width || a.Height != b.Height) return 1;
        long diff = 0;
        var x = a.Data; var y = b.Data;
        int n = a.Width * a.Height;
        for (int i = 0; i < n; i++)
        {
            int o = i * 4;
            if (Math.Abs(x[o] - y[o]) > tolerance || Math.Abs(x[o + 1] - y[o + 1]) > tolerance || Math.Abs(x[o + 2] - y[o + 2]) > tolerance) diff++;
        }
        return (double)diff / n;
    }

    private static byte ClampByte(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);
}
