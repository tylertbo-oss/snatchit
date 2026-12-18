using SnatchIt.Core.Geometry;
using SnatchIt.Core.Imaging;

namespace SnatchIt.Core.Tests;

public class ImagingTests
{
    internal static PixelBuffer Noise(int w, int h, int seed)
    {
        var rnd = new Random(seed);
        var p = new PixelBuffer(w, h);
        rnd.NextBytes(p.Data);
        for (int i = 3; i < p.Data.Length; i += 4) p.Data[i] = 255;
        return p;
    }

    [Fact]
    public void Crop_takes_the_exact_region()
    {
        var img = Noise(50, 40, 1);
        var c = ImageOps.Crop(img, new RectI(10, 5, 20, 15));
        Assert.Equal(20, c.Width); Assert.Equal(15, c.Height);
        for (int y = 0; y < 15; y++) for (int x = 0; x < 20; x++) Assert.Equal(img.GetPixel(x + 10, y + 5), c.GetPixel(x, y));
    }

    [Fact]
    public void Rotate_four_times_clockwise_is_identity_and_maps_corners()
    {
        var img = Noise(7, 3, 2);
        var r = ImageOps.Rotate(img, RotateDirection.Clockwise90);
        Assert.Equal(3, r.Width); Assert.Equal(7, r.Height);
        // top-left of source lands at top-right after a clockwise turn
        Assert.Equal(img.GetPixel(0, 0), r.GetPixel(2, 0));
        Assert.Equal(img.GetPixel(0, 2), r.GetPixel(0, 0));
        var back = ImageOps.Rotate(ImageOps.Rotate(ImageOps.Rotate(r, RotateDirection.Clockwise90), RotateDirection.Clockwise90), RotateDirection.Clockwise90);
        Assert.True(back.ContentEquals(img));
        Assert.True(ImageOps.Rotate(ImageOps.Rotate(img, RotateDirection.CounterClockwise90), RotateDirection.Clockwise90).ContentEquals(img));
        Assert.True(ImageOps.Rotate(ImageOps.Rotate(img, RotateDirection.Rotate180), RotateDirection.Rotate180).ContentEquals(img));
        Assert.True(ImageOps.FlipHorizontal(ImageOps.FlipHorizontal(img)).ContentEquals(img));
        Assert.Equal(img.GetPixel(0, 0), ImageOps.FlipVertical(img).GetPixel(0, 2));
    }

    [Fact]
    public void Resize_keeps_solid_colors_and_dimensions()
    {
        var img = new PixelBuffer(64, 48);
        img.Fill(ArgbColor.FromRgb(10, 200, 30));
        foreach (var (w, h) in new[] { (32, 24), (17, 9), (200, 150), (1, 1) })
        {
            var r = ImageOps.Resize(img, w, h);
            Assert.Equal(w, r.Width); Assert.Equal(h, r.Height);
            var c = r.GetColor(w / 2, h / 2);
            Assert.InRange(c.R, 9, 11); Assert.InRange(c.G, 199, 201); Assert.InRange(c.B, 29, 31); Assert.Equal(255, c.A);
        }
    }

    [Fact]
    public void Resize_downscale_averages_a_checkerboard_to_grey()
    {
        var img = new PixelBuffer(64, 64);
        for (int y = 0; y < 64; y++) for (int x = 0; x < 64; x++)
            img.SetPixel(x, y, PixelBuffer.Pack(((x + y) & 1) == 0 ? ArgbColor.White : ArgbColor.Black));
        var r = ImageOps.Resize(img, 8, 8);
        var c = r.GetColor(4, 4);
        Assert.InRange((int)c.R, 120, 135);
    }

    [Fact]
    public void Pixelate_makes_uniform_blocks_and_leaves_outside_alone()
    {
        var img = Noise(40, 40, 3);
        var orig = img.Clone();
        ImageOps.Pixelate(img, new RectI(8, 8, 16, 16), 8);
        Assert.Equal(img.GetPixel(8, 8), img.GetPixel(15, 15));
        Assert.Equal(img.GetPixel(16, 16), img.GetPixel(23, 23));
        Assert.Equal(orig.GetPixel(0, 0), img.GetPixel(0, 0));
        Assert.Equal(orig.GetPixel(30, 30), img.GetPixel(30, 30));
    }

    [Fact]
    public void Blur_reduces_variance_inside_the_region_only()
    {
        var img = Noise(60, 60, 4);
        var orig = img.Clone();
        ImageOps.Blur(img, new RectI(10, 10, 30, 30), 6);
        double Var(PixelBuffer p)
        {
            var vals = new List<double>();
            for (int y = 15; y < 35; y++) for (int x = 15; x < 35; x++) vals.Add(p.GetColor(x, y).R);
            double m = vals.Average(); return vals.Average(v => (v - m) * (v - m));
        }
        Assert.True(Var(img) < Var(orig) / 10);
        Assert.Equal(orig.GetPixel(50, 50), img.GetPixel(50, 50));
        Assert.Equal(orig.GetPixel(5, 5), img.GetPixel(5, 5));
    }

    [Fact]
    public void Combine_vertical_places_images_with_padding_and_spacing()
    {
        var a = new PixelBuffer(100, 50); a.Fill(ArgbColor.FromRgb(255, 0, 0));
        var b = new PixelBuffer(60, 30); b.Fill(ArgbColor.FromRgb(0, 0, 255));
        var o = new CombineOptions { Layout = CombineLayout.Vertical, Padding = 10, Spacing = 5, Alignment = CombineAlignment.Start };
        var c = ImageOps.Combine(new[] { a, b }, o);
        Assert.Equal(120, c.Width); Assert.Equal(10 + 50 + 5 + 30 + 10, c.Height);
        Assert.Equal(255, c.GetColor(10, 10).R);
        Assert.Equal(255, c.GetColor(10, 65).B);
        Assert.Equal(ArgbColor.White, c.GetColor(100, 70));
        var grid = ImageOps.Combine(new[] { a, b, a }, o with { Layout = CombineLayout.Grid, GridColumns = 2 });
        Assert.True(grid.Width >= 10 + 100 + 5 + 100 + 10 - 40);
        var norm = ImageOps.Combine(new[] { a, b }, o with { NormalizeSize = true });
        Assert.Equal(120, norm.Width);
    }

    [Fact]
    public void Png_round_trips_opaque_and_transparent_images()
    {
        var opaque = Noise(33, 21, 5);
        var png = PngCodec.Encode(opaque);
        Assert.True(PngCodec.IsPng(png));
        Assert.Equal((33, 21), PngCodec.ReadSize(png));
        Assert.True(PngCodec.Decode(png).ContentEquals(opaque));

        var alpha = Noise(17, 9, 6);
        alpha.Data[3] = 0; alpha.Data[7] = 128;
        Assert.True(PngCodec.Decode(PngCodec.Encode(alpha)).ContentEquals(alpha));
    }

    [Fact]
    public void Png_output_is_readable_by_an_independent_decoder()
    {
        var img = Noise(40, 30, 7);
        var path = Path.Combine(Path.GetTempPath(), $"sd-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(path, PngCodec.Encode(img));
        try
        {
            var (ok, output) = Tools.Run("python3", $"-c \"from PIL import Image; im=Image.open(r'{path}'); im.load(); print(im.size, im.mode, im.getpixel((5,7)))\"");
            if (!ok && output.Contains("No module")) return;
            Assert.True(ok, output);
            var c = img.GetColor(5, 7);
            Assert.Contains($"(40, 30) RGB ({c.R}, {c.G}, {c.B})", output);
        }
        finally { File.Delete(path); }
    }

    private static PixelBuffer Page(int w, int h, int seed)
    {
        var p = Noise(w, h, seed);
        // a few uniform rows like blank lines between paragraphs
        for (int y = 0; y < h; y += 37) p.Row(y).Fill(255);
        return p;
    }

    private static PixelBuffer Viewport(PixelBuffer page, PixelBuffer header, PixelBuffer footer, int scroll, int viewH)
    {
        var v = new PixelBuffer(page.Width, viewH);
        v.Blit(ImageOps.Crop(page, new RectI(0, scroll, page.Width, viewH - header.Height - footer.Height)), 0, header.Height);
        v.Blit(header, 0, 0);
        v.Blit(footer, 0, viewH - footer.Height);
        return v;
    }

    [Fact]
    public void Stitcher_rebuilds_a_page_and_drops_sticky_header_and_footer()
    {
        int w = 120, viewH = 300, contentH = 300 - 40 - 20;
        var page = Page(w, 1000, 8);
        var header = Noise(w, 40, 9); var footer = Noise(w, 20, 10);
        var s = new ScrollStitcher();
        Assert.Equal(StitchOutcome.Started, s.AddFrame(Viewport(page, header, footer, 0, viewH)));
        int scroll = 0; StitchOutcome last;
        do
        {
            scroll = Math.Min(scroll + 110, 1000 - contentH);
            last = s.AddFrame(Viewport(page, header, footer, scroll, viewH));
        } while (scroll < 1000 - contentH && last == StitchOutcome.Appended);
        Assert.Equal(StitchOutcome.Appended, last);
        Assert.Equal(StitchOutcome.NoChange, s.AddFrame(Viewport(page, header, footer, scroll, viewH)));

        var result = s.Build();
        Assert.Equal(40 + 1000 + 20, result.Height);
        Assert.True(ImageOps.Crop(result, new RectI(0, 0, w, 40)).ContentEquals(header));
        Assert.True(ImageOps.Crop(result, new RectI(0, 40, w, 1000)).ContentEquals(page));
        Assert.True(ImageOps.Crop(result, new RectI(0, 1040, w, 20)).ContentEquals(footer));
    }

    [Fact]
    public void Stitcher_ignores_a_frame_with_no_overlap()
    {
        var s = new ScrollStitcher();
        s.AddFrame(Noise(100, 200, 11));
        Assert.Equal(StitchOutcome.NoOverlap, s.AddFrame(Noise(100, 200, 12)));
        Assert.Equal(200, s.Build().Height);
    }

    [Fact]
    public void Stitcher_stops_at_the_height_limit()
    {
        var page = Page(80, 2000, 13);
        var s = new ScrollStitcher { MaxHeight = 500 };
        s.AddFrame(ImageOps.Crop(page, new RectI(0, 0, 80, 200)));
        var outcomes = new List<StitchOutcome>();
        for (int y = 150; y <= 1800; y += 150) outcomes.Add(s.AddFrame(ImageOps.Crop(page, new RectI(0, y, 80, 200))));
        Assert.Contains(StitchOutcome.LimitReached, outcomes);
        Assert.True(s.Build().Height <= 500);
    }

    [Fact]
    public void Geometry_helpers()
    {
        Assert.Equal(new RectD(1, 2, 4, 6), RectD.FromPoints(new PointD(5, 8), new PointD(1, 2)));
        Assert.Equal(5, GeometryMath.DistanceToSegment(new PointD(5, 5), new PointD(0, 0), new PointD(10, 0)), 6);
        var snapped = GeometryMath.SnapAngle(new PointD(0, 0), new PointD(10, 1));
        Assert.Equal(0, snapped.Y, 6);
        var sq = GeometryMath.SnapSquare(new PointD(0, 0), new PointD(10, 4));
        Assert.Equal(Math.Abs(sq.X), Math.Abs(sq.Y), 6);
        var monitors = new[] { new RectI(0, 0, 1920, 1080), new RectI(1920, 0, 2560, 1440) };
        Assert.Equal(1, GeometryMath.IndexOfLargestOverlap(new RectI(1800, 100, 400, 300), monitors));
        Assert.Equal(new RectI(0, 0, 10, 6), new RectI(0, 0, 11, 7).EvenSize());
        Assert.Equal(ArgbColor.Parse("#80FF0000"), new ArgbColor(128, 255, 0, 0));
        Assert.Equal(ArgbColor.Parse("#00FF00"), ArgbColor.FromRgb(0, 255, 0));
        Assert.False(ArgbColor.TryParse("nope", out _));
    }

    [Fact]
    public void TrimTransparent_removes_invisible_border_only()
    {
        var img = new PixelBuffer(50, 40);           // all transparent
        var inner = Noise(30, 20, 7);                 // opaque content
        img.Blit(inner, 8, 11);
        var trimmed = ImageOps.TrimTransparent(img);
        Assert.Equal(30, trimmed.Width);
        Assert.Equal(20, trimmed.Height);
        Assert.True(trimmed.ContentEquals(inner));
        var opaque = Noise(10, 10, 1);
        Assert.Same(opaque, ImageOps.TrimTransparent(opaque));
    }

    [Fact]
    public void AddShadow_keeps_image_intact_and_adds_soft_alpha_around_it()
    {
        var src = new PixelBuffer(60, 40);
        src.Fill(ArgbColor.FromRgb(200, 30, 30));
        var r = ImageOps.AddShadow(src, blurRadius: 10, offsetY: 4, opacity: 0.5);
        Assert.Equal(60 + 40, r.Width);
        Assert.Equal(40 + 40 + 4, r.Height);
        // The image itself is unchanged and fully opaque at its new offset.
        var c = r.GetColor(20 + 30, 20 + 20);
        Assert.Equal((byte)255, c.A); Assert.Equal((byte)200, c.R);
        // Shadow below the image is partly transparent black; far corner is empty.
        var below = r.GetColor(20 + 30, 20 + 40 + 2);
        Assert.InRange(below.A, 20, 140);
        Assert.Equal((byte)0, below.R);
        Assert.Equal((byte)0, r.GetColor(0, 0).A);
    }
}
