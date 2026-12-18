using SnatchIt.Core.Geometry;

namespace SnatchIt.Core.Imaging;

/// <summary>
/// A 32-bit BGRA image held in managed memory (the native layout of Windows bitmaps and WPF Bgra32/Pbgra32).
/// Stride is always Width * 4.
/// </summary>
public sealed class PixelBuffer
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Data { get; }
    public int Stride => Width * 4;

    public PixelBuffer(int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Image must be at least 1x1.");
        Width = width;
        Height = height;
        Data = new byte[checked(width * height * 4)];
    }

    public PixelBuffer(int width, int height, byte[] data)
    {
        if (data.Length < width * height * 4) throw new ArgumentException("Buffer too small for the given size.", nameof(data));
        Width = width;
        Height = height;
        Data = data;
    }

    /// <summary>Creates a buffer from rows that may have padding (e.g. a mapped GPU texture or GDI DIB).</summary>
    public static PixelBuffer FromStrided(int width, int height, ReadOnlySpan<byte> source, int sourceStride)
    {
        var pb = new PixelBuffer(width, height);
        for (int y = 0; y < height; y++)
            source.Slice(y * sourceStride, width * 4).CopyTo(pb.Data.AsSpan(y * width * 4, width * 4));
        return pb;
    }

    public RectI Bounds => new(0, 0, Width, Height);

    public Span<byte> Row(int y) => Data.AsSpan(y * Stride, Stride);

    public ReadOnlySpan<byte> RowReadOnly(int y) => Data.AsSpan(y * Stride, Stride);

    public uint GetPixel(int x, int y) => BitConverter.ToUInt32(Data, (y * Width + x) * 4);

    public void SetPixel(int x, int y, uint bgra) => BitConverter.TryWriteBytes(Data.AsSpan((y * Width + x) * 4, 4), bgra);

    public ArgbColor GetColor(int x, int y)
    {
        int i = (y * Width + x) * 4;
        return new ArgbColor(Data[i + 3], Data[i + 2], Data[i + 1], Data[i]);
    }

    public void Fill(ArgbColor c)
    {
        uint v = Pack(c);
        var span = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(Data.AsSpan());
        span.Fill(v);
    }

    public static uint Pack(ArgbColor c) => (uint)(c.B | (c.G << 8) | (c.R << 16) | (c.A << 24));

    public PixelBuffer Clone() => new(Width, Height, (byte[])Data.Clone());

    /// <summary>Copies src into this buffer at (dx, dy), clipping to bounds. Straight copy, no blending.</summary>
    public void Blit(PixelBuffer src, int dx, int dy)
    {
        var dst = Bounds.Intersect(new RectI(dx, dy, src.Width, src.Height));
        if (dst.IsEmpty) return;
        int sx = dst.X - dx, sy = dst.Y - dy;
        for (int y = 0; y < dst.Height; y++)
        {
            src.Data.AsSpan(((sy + y) * src.Width + sx) * 4, dst.Width * 4)
                .CopyTo(Data.AsSpan(((dst.Y + y) * Width + dst.X) * 4, dst.Width * 4));
        }
    }

    /// <summary>Compares pixel data exactly.</summary>
    public bool ContentEquals(PixelBuffer other) =>
        other.Width == Width && other.Height == Height && Data.AsSpan(0, Width * Height * 4).SequenceEqual(other.Data.AsSpan(0, Width * Height * 4));
}
